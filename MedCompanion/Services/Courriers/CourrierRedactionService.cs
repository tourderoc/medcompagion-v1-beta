using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using MedCompanion.Models;
using MedCompanion.Services.LLM;

namespace MedCompanion.Services.Courriers
{
    /// <summary>
    /// Un appel au modèle par courrier, avec le texte affiché au fur et à mesure
    /// (PLAN_COURRIERS_CONSULTATION.md). Étape 1 : le courrier type, sur Gemma.
    /// </summary>
    public class CourrierRedactionService
    {
        private readonly ILLMService _llm;
        private readonly EtapeModeleService? _etapes;

        public CourrierRedactionService(ILLMService llm, EtapeModeleService? etapes)
        {
            _llm = llm;
            _etapes = etapes;
        }

        private const string ConsigneCourrierType =
            "Tu es la secrétaire d'un pédopsychiatre. Tu reçois un courrier médical déjà rédigé et validé par le médecin.\n" +
            "Ta tâche, et rien d'autre :\n" +
            "1. Accorder le texte au sexe du patient (il/elle, suivi/suivie, scolarisé/scolarisée…).\n" +
            "2. Intégrer les précisions du médecin s'il y en a : un examen supplémentaire s'ajoute à la liste des examens, " +
            "sous la même forme que les autres lignes ; une information devient une phrase courte placée là où elle a du sens.\n" +
            "3. Rendre correctes les phrases où un motif a été inséré (articles, prépositions, ponctuation). " +
            "Exemple : « suivi dans le cadre de trouble d'opposition » devient « suivie dans le cadre d'un trouble d'opposition » pour une fille. " +
            "Garder les mots du médecin : ne pas reformuler le motif ni le nom du médicament.\n" +
            "{ANTECEDENTS}" +
            "Interdit : retirer ou reformuler un examen de la liste ; changer la formule d'appel ou la formule finale ; " +
            "changer le prénom, l'âge, la classe ou le médicament ; ajouter une information qui n'est ni dans le courrier ni dans les précisions.\n" +
            "Réponds uniquement par le texte du courrier, sans titre, sans commentaire, sans balises.";

        /// <summary>
        /// Faut-il le modèle ? Non quand il n'y a rien à accorder ni à intégrer : garçon (le texte
        /// de base est écrit au masculin), aucun motif, aucune précision. Le courrier est alors
        /// prêt tel quel, instantanément, et rien ne peut l'abîmer.
        /// </summary>
        public static bool ModeleUtile(FaitsPatient faits, SaisieCourrierType saisie)
            => !faits.EstUnGarcon
            || !string.IsNullOrWhiteSpace(saisie.Motif)
            || !string.IsNullOrWhiteSpace(saisie.Precisions)
            || !string.IsNullOrWhiteSpace(saisie.Antecedents);

        public async Task<(bool success, string texte, string? error)> AccorderCourrierTypeAsync(
            CourrierTypeRempli rempli, FaitsPatient faits, SaisieCourrierType saisie,
            Action<string> onToken, Action<string>? statut, CancellationToken ct)
        {
            try
            {
                if (_etapes?.Affectation(EtapesConsultation.EtapeCourrierType) is { } cible)
                {
                    statut?.Invoke($"⏳ Passage sur {cible.Model}...");
                    var (bascule, message) = await _etapes.AssurerModeleAsync(EtapesConsultation.EtapeCourrierType);
                    if (bascule && message != null) statut?.Invoke(message);
                }

                var sexe = faits.EstUneFille ? "fille" : faits.EstUnGarcon ? "garçon" : "non précisé (garder le masculin)";
                var precisions = string.IsNullOrWhiteSpace(saisie.Precisions) ? "(aucune)" : saisie.Precisions!.Trim();
                var demande =
                    $"Sexe du patient : {sexe}\n" +
                    $"Précisions du médecin : {precisions}\n\n" +
                    $"Courrier :\n<<<\n{rempli.Corps}\n>>>";

                // La règle sur les antécédents n'est donnée que s'il y en a : présente sans objet,
                // elle poussait le modèle à en parler quand même (« on note ras »).
                var consigne = ConsigneCourrierType.Replace("{ANTECEDENTS}",
                    rempli.Corps.Contains("\nAntécédents : ")
                        ? "4. La ligne « Antécédents : … » devient une phrase claire et courte. " +
                          "Garder chaque antécédent, n'en ajouter aucun.\n"
                    : rempli.Corps.Contains(CourrierTypeRemplissage.PhraseSansAntecedent)
                        ? $"4. Garder telle quelle la phrase « {CourrierTypeRemplissage.PhraseSansAntecedent} ».\n"
                        : "4. Ne rien écrire sur les antécédents : le médecin n'en a pas indiqué.\n");

                statut?.Invoke("✍ Rédaction...");
                var (ok, texte, erreur) = await _llm.ChatStreamAsync(
                    consigne,
                    new List<(string role, string content)> { ("user", demande) },
                    onToken, maxTokens: 1200, cancellationToken: ct);

                if (!ok) return (false, "", erreur ?? "Le modèle n'a pas répondu.");
                texte = Nettoyer(texte);
                return texte.Length == 0
                    ? (false, "", "Le modèle a rendu un texte vide.")
                    : (true, texte, null);
            }
            catch (OperationCanceledException)
            {
                return (false, "", "Rédaction annulée.");
            }
            catch (Exception ex)
            {
                return (false, "", ex.Message);
            }
        }

        // ── Courrier personnalisé (étape 3) ───────────────────────────────────

        private const string ConsignePersonnalise =
            "Tu rédiges un courrier médical pour un pédopsychiatre, à sa place et en son nom (« je »).\n" +
            "Règles :\n" +
            "1. Les FAITS DU JOUR (prénom, âge, classe, école, sexe) sont les seuls justes : ils priment sur tout âge, " +
            "toute classe ou toute école écrits dans le dossier, qui datent d'avant. Ne mentionne l'âge, la classe ou l'école " +
            "que s'ils sont utiles, et alors tels que donnés dans les faits du jour.\n" +
            "2. N'utilise que ce qui figure dans le dossier fourni et dans ce que le médecin veut dire. N'invente rien : " +
            "ni symptôme, ni diagnostic, ni traitement, ni date. En cas de désaccord entre deux éléments du dossier, " +
            "le plus récent l'emporte (chaque élément est daté).\n" +
            "3. Ce que le médecin veut dire est le cœur du courrier : il fixe le but et ce qui doit y figurer. " +
            "Le dossier sert à l'étayer, pas à tout raconter : ne garde que ce qui sert ce but et ce destinataire.\n" +
            "4. Respecte le ton indiqué pour le destinataire, et les options du médecin s'il y en a : elles priment.\n" +
            "5. Une page au plus (sauf si l'option Longueur « Exhaustif » est choisie). Pas d'en-tête, pas de date, pas de signature, pas de nom du médecin : ils sont ajoutés ensuite.\n" +
            "Forme de la réponse, et rien d'autre :\n" +
            "Objet : <objet court, sans le nom du patient>\n" +
            "À l'attention de : <la ligne « À L'ATTENTION DE » de la demande, orthographe et accents corrigés, rien d'autre ; " +
            "les noms propres (personnes, établissements, villes) recopiés exactement>\n" +
            "<ligne vide>\n" +
            "<formule d'appel>\n" +
            "<corps du courrier>\n" +
            "<formule finale>";

        /// <summary>
        /// Le courrier rédigé : son objet et son destinataire corrigé (à part, pour l'en-tête),
        /// et son corps. ALAttention est null si le modèle ne l'a pas rendu.
        /// </summary>
        public record CourrierRedige(string Objet, string? ALAttention, string Corps);

        public async Task<(bool success, CourrierRedige? courrier, string? error)> RedigerPersonnaliseAsync(
            FaitsPatient faits, Destinataire destinataire, string libelleDestinataire, string? nomDestinataire,
            string ceQueJeVeuxDire, OptionsCourrier options,
            string contexte, Action<string> onToken, Action<string>? statut, CancellationToken ct,
            string? memoire = null)
        {
            var aujourdhui = DateTime.Today;
            var faitsTexte = new StringBuilder();
            faitsTexte.AppendLine($"- Prénom : {faits.Prenom}");
            if (faits.AgeTexte(aujourdhui) is { } age) faitsTexte.AppendLine($"- Âge : {age}");
            faitsTexte.AppendLine($"- Sexe : {(faits.EstUneFille ? "fille" : faits.EstUnGarcon ? "garçon" : "non précisé")}");
            if (!string.IsNullOrWhiteSpace(faits.Classe)) faitsTexte.AppendLine($"- Classe : {faits.Classe!.Trim()}");
            if (!string.IsNullOrWhiteSpace(faits.Ecole)) faitsTexte.AppendLine($"- École : {faits.Ecole!.Trim()}");

            var regles = options.EnRegles();
            var enTete = string.IsNullOrWhiteSpace(nomDestinataire) ? libelleDestinataire : nomDestinataire!.Trim();
            var demande =
                $"À L'ATTENTION DE (à recopier corrigé) : {enTete}\n\n" +
                $"FAITS DU JOUR ({aujourdhui:dd/MM/yyyy}) :\n{faitsTexte}\n" +
                $"DESTINATAIRE : {libelleDestinataire}" +
                (string.IsNullOrWhiteSpace(nomDestinataire) ? "" : $" — {nomDestinataire!.Trim()}") + "\n" +
                (options.TonChoisi ? "" : $"TON : {destinataire.Ton}\n") +
                (regles.Length > 0 ? $"\nOPTIONS DU MÉDECIN (à respecter) :\n{regles}\n" : "") +
                (string.IsNullOrWhiteSpace(memoire) ? "" :
                    $"\nCOMMENT LE MÉDECIN ÉCRIT À CE DESTINATAIRE (tiré des courriers qu'il a notés ; " +
                    $"à suivre, sauf si ses options ou ce qu'il veut dire demandent autre chose) :\n{memoire!.Trim()}\n") + "\n" +
                $"CE QUE LE MÉDECIN VEUT DIRE :\n{ceQueJeVeuxDire.Trim()}\n\n" +
                $"DOSSIER DU PATIENT :\n<<<\n{(string.IsNullOrWhiteSpace(contexte) ? "(rien)" : contexte)}\n>>>";

            var maxTokens = options.EstExhaustif ? 3200 : 1800;
            var (ok, texte, erreur) = await AppelerAsync(EtapesConsultation.EtapeCourrierPersonnalise,
                ConsignePersonnalise, demande, maxTokens, onToken, statut, ct);
            if (!ok) return (false, null, erreur);

            // « Objet : … » et « À l'attention de : … » en tête, à part : l'en-tête est posé par le programme.
            var lignes = texte.Split('\n').ToList();
            string objet = "", aLAttention = "";
            for (var n = 0; n < 2; n++)
            {
                var i = lignes.FindIndex(l => l.Trim().Length > 0);
                if (i < 0) break;
                var ligne = lignes[i].Trim();
                var mo = System.Text.RegularExpressions.Regex.Match(ligne, @"^\**\s*#*\s*Objet\s*:\s*\**\s*(.+?)\**$",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                var ma = System.Text.RegularExpressions.Regex.Match(ligne, @"^\**\s*[ÀA] l['’]attention de\s*:\s*\**\s*(.+?)\**$",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                if (mo.Success && objet.Length == 0) objet = mo.Groups[1].Value.Trim();
                else if (ma.Success && aLAttention.Length == 0) aLAttention = ma.Groups[1].Value.Trim();
                else break;
                lignes.RemoveAt(i);
            }

            var original = string.IsNullOrWhiteSpace(nomDestinataire) ? libelleDestinataire : nomDestinataire!.Trim();
            var corps = string.Join("\n", lignes).Trim();
            return corps.Length == 0
                ? (false, null, "Le modèle a rendu un courrier vide.")
                : (true, new CourrierRedige(objet.Length > 0 ? objet : "Courrier",
                                            DestinataireCorrige(original, aLAttention), corps), null);
        }

        /// <summary>
        /// La correction du destinataire n'est retenue que si chaque nom propre de la saisie
        /// (mot à majuscule, hors premier mot) s'y retrouve tel quel : on corrige « psychlogue de
        /// l'ecole », on ne touche pas à « Mme Dupond ». Sinon, la saisie du médecin est gardée.
        /// </summary>
        public static string? DestinataireCorrige(string original, string corrige)
        {
            if (string.IsNullOrWhiteSpace(corrige)) return null;
            var mots = System.Text.RegularExpressions.Regex.Matches(original, @"[\p{L}][\p{L}'’-]*")
                .Select(m => m.Value).ToList();
            foreach (var mot in mots.Skip(1))
                if (char.IsUpper(mot[0]) && !corrige.Contains(mot, StringComparison.Ordinal))
                    return null;
            return corrige.Trim();
        }

        // ── Retouche ──────────────────────────────────────────────────────────

        private const string ConsigneRetouche =
            "Tu retouches un courrier médical selon la consigne du médecin.\n" +
            "Applique la consigne, et seulement elle : tout ce qu'elle ne vise pas reste tel quel, mot pour mot. " +
            "Ne change ni le prénom, ni l'âge, ni la classe, ni les examens demandés, ni les médicaments, sauf si la consigne le demande. " +
            "N'ajoute aucune information qui n'est pas déjà dans le courrier ou dans la consigne.\n" +
            "Réponds uniquement par le courrier retouché, de la formule d'appel à la formule finale, sans commentaire.";

        /// <summary>
        /// Retravaille le texte existant au lieu de tout refaire : avec un modèle local, une
        /// consigne courte (« plus court », « enlève le diagnostic ») coûte bien moins qu'une rédaction.
        /// </summary>
        public Task<(bool success, string texte, string? error)> RetoucherAsync(
            string etapeId, string texte, string consigne, Action<string> onToken, Action<string>? statut, CancellationToken ct)
            => AppelerAsync(etapeId, ConsigneRetouche,
                            $"CONSIGNE DU MÉDECIN : {consigne.Trim()}\n\nCOURRIER :\n<<<\n{texte.Trim()}\n>>>",
                            1800, onToken, statut, ct);

        /// <summary>Bascule sur le modèle de l'étape, puis un appel avec le texte au fur et à mesure.</summary>
        private async Task<(bool success, string texte, string? error)> AppelerAsync(
            string etapeId, string consigne, string demande, int maxTokens,
            Action<string> onToken, Action<string>? statut, CancellationToken ct)
        {
            try
            {
                if (_etapes?.Affectation(etapeId) is { } cible)
                {
                    statut?.Invoke($"⏳ Passage sur {cible.Model}...");
                    var (bascule, message) = await _etapes.AssurerModeleAsync(etapeId);
                    if (bascule && message != null) statut?.Invoke(message);
                }

                statut?.Invoke("✍ Rédaction...");
                var (ok, texte, erreur) = await _llm.ChatStreamAsync(
                    consigne, new List<(string role, string content)> { ("user", demande) },
                    onToken, maxTokens: maxTokens, cancellationToken: ct);

                if (!ok) return (false, "", erreur ?? "Le modèle n'a pas répondu.");
                texte = Nettoyer(texte);
                return texte.Length == 0 ? (false, "", "Le modèle a rendu un texte vide.") : (true, texte, null);
            }
            catch (OperationCanceledException)
            {
                return (false, "", "Rédaction annulée.");
            }
            catch (Exception ex)
            {
                return (false, "", ex.Message);
            }
        }

        /// <summary>Retire ce que le modèle ajoute parfois autour du texte : délimiteurs, clôtures de code.</summary>
        private static string Nettoyer(string texte)
        {
            var t = texte.Replace("\r", "").Trim();
            if (t.StartsWith("```")) t = t[(t.IndexOf('\n') + 1)..];
            if (t.EndsWith("```")) t = t[..t.LastIndexOf("```")];
            t = t.Replace("<<<", "").Replace(">>>", "");
            return t.Trim();
        }
    }
}
