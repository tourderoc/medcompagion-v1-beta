using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace MedCompanion.Services.Courriers
{
    /// <summary>Ce que le médecin saisit pour un courrier type.</summary>
    public record SaisieCourrierType(string? Motif, string? Medicament, string? Precisions, bool ExplorationTnd,
                                     string? Antecedents = null);

    /// <summary>Un courrier type rempli, avant passage par le modèle.</summary>
    public record CourrierTypeRempli(
        string Destinataire,
        string Objet,
        string Corps,
        IReadOnlyList<string> Examens,
        bool Personnalise = false);

    /// <summary>
    /// Remplit un texte de base SANS IA : identité, âge, classe, motif, médicament, et les lignes
    /// conditionnelles. Le modèle ne reçoit ensuite qu'un texte déjà juste sur les faits, qu'il
    /// n'a plus qu'à accorder.
    /// </summary>
    public static class CourrierTypeRemplissage
    {
        public const string MarqueTnd = "⟨TND⟩";
        public const string MarqueMotif = "⟨motif⟩";

        public static CourrierTypeRempli Remplir(CourrierType type, FaitsPatient faits, SaisieCourrierType saisie, DateTime aujourdhui)
        {
            var motif = Nettoyer(saisie.Motif);
            var medicament = Nettoyer(saisie.Medicament);
            var age = faits.AgeTexte(aujourdhui);

            var corps = type.Corps.Replace("\r", "");

            // Sans date de naissance, l'âge disparaît plutôt que d'être deviné.
            corps = age != null
                ? corps.Replace("[âge] ans", age)
                : Regex.Replace(corps, @",\s*\[âge\] ans", "");

            corps = string.IsNullOrWhiteSpace(faits.Classe)
                ? Regex.Replace(corps, @",\s*scolarisée? en \[classe\]", "")
                : corps.Replace("[classe]", faits.Classe!.Trim());

            corps = corps.Replace("[Prénom]", faits.Prenom.Trim());

            corps = Conditionner(corps, MarqueMotif, motif.Length > 0);
            corps = Conditionner(corps, MarqueTnd, saisie.ExplorationTnd);

            corps = corps.Replace("{motif}", motif)
                         .Replace("{médicament envisagé}", medicament);

            corps = AjouterAntecedents(corps, type.DemandeAntecedents ? Nettoyer(saisie.Antecedents) : "");

            // Les lignes retirées laissent des blancs en trop.
            corps = Regex.Replace(corps, @"\n{3,}", "\n\n").Trim();

            var examens = corps.Split('\n')
                .Where(l => l.TrimStart().StartsWith("- "))
                .Select(l => l.TrimStart()[2..].Trim())
                .ToList();

            var identite = $"{faits.Prenom.Trim()} {faits.Nom.Trim().ToUpperInvariant()}".Trim();
            var objet = $"{type.Objet} – {identite}" + (age != null ? $", {age}" : "");

            return new CourrierTypeRempli(type.Destinataire, objet, corps, examens);
        }

        /// <summary>
        /// Marque en début de ligne : la ligne entière dépend de la condition. Marque au milieu
        /// d'une phrase : le morceau qui suit, jusqu'au point, en dépend (virgule d'avant comprise).
        /// </summary>
        private static string Conditionner(string corps, string marque, bool condition)
        {
            var lignes = new List<string>();
            foreach (var ligne in corps.Split('\n'))
            {
                if (!ligne.Contains(marque)) { lignes.Add(ligne); continue; }

                if (condition) { lignes.Add(ligne.Replace(marque, "")); continue; }

                if (ligne.TrimStart().StartsWith(marque)) continue;

                lignes.Add(Regex.Replace(ligne, @",?\s*" + Regex.Escape(marque) + @"[^.]*", ""));
            }
            return string.Join("\n", lignes);
        }

        /// <summary>
        /// Les antécédents relus par le médecin, en paragraphe après « Je vous adresse… ». Les
        /// textes de base n'ont pas de marque pour eux (ils datent d'avant) : la place est trouvée
        /// ici, sauf si un texte corrigé porte {antécédents}. Gemma en fait ensuite une phrase.
        /// </summary>
        private static string AjouterAntecedents(string corps, string antecedents)
        {
            if (corps.Contains("{antécédents}"))
                return antecedents.Length > 0
                    ? corps.Replace("{antécédents}", antecedents)
                    : Regex.Replace(corps, @"[^\n]*\{antécédents\}[^\n]*\n?", "");

            if (antecedents.Length == 0) return corps;

            // « RAS » ne se recopie pas tel quel : le modèle en faisait « on note ras ». La phrase
            // est posée ici, et le modèle la garde telle quelle.
            var paragraphe = SansAntecedent(antecedents)
                ? PhraseSansAntecedent
                : $"Antécédents : {Regex.Replace(antecedents, @"\s*[\r\n]+\s*", " ; ")}.";
            var paragraphes = corps.Split("\n\n").ToList();
            var i = paragraphes.FindIndex(p => p.TrimStart().StartsWith("Je vous adresse"));
            paragraphes.Insert(i >= 0 ? i + 1 : Math.Min(1, paragraphes.Count), paragraphe);
            return string.Join("\n\n", paragraphes);
        }

        public const string PhraseSansAntecedent = "Pas d'antécédent médical notable.";

        /// <summary>« RAS », « R.A.S. », « néant », « aucun », « rien », « pas d'antécédent… ».</summary>
        public static bool SansAntecedent(string texte)
            => Regex.IsMatch(texte.Trim(), @"^(r\.?\s*a\.?\s*s\.?|n[ée]ant|aucun\w*|rien\w*(\s+de\s+particulier|\s+à\s+signaler)?|pas\s+d'?\s*ant[ée]c[ée]dents?.*)$",
                             RegexOptions.IgnoreCase);

        private static string Nettoyer(string? texte)
            => (texte ?? "").Trim().TrimEnd('.').Trim();
    }

    /// <summary>
    /// Contrôle sans IA d'un courrier avant impression (PLAN_COURRIERS_CONSULTATION.md §9) :
    /// ce que le modèle n'avait pas le droit de changer a-t-il changé ?
    /// </summary>
    public static class CourrierVerification
    {
        public static List<string> Verifier(string texte, FaitsPatient faits, CourrierTypeRempli attendu,
                                            string? medicament, DateTime aujourdhui)
        {
            var alertes = new List<string>();
            var normal = Normaliser(texte);

            if (faits.Prenom.Trim().Length > 0 && !normal.Contains(Normaliser(faits.Prenom)))
                alertes.Add($"Le prénom « {faits.Prenom.Trim()} » n'apparaît plus dans le courrier.");

            if (faits.AgeAnnees(aujourdhui) is { } age && age >= 2)
            {
                foreach (Match m in Regex.Matches(texte, @"\b(\d{1,2})\s*ans\b"))
                    if (int.Parse(m.Groups[1].Value) != age)
                    {
                        alertes.Add($"Le courrier parle de « {m.Value} » ; la fiche donne {age} ans.");
                        break;
                    }
            }

            if (!string.IsNullOrWhiteSpace(faits.Classe) && Normaliser(attendu.Corps).Contains(Normaliser(faits.Classe))
                && !normal.Contains(Normaliser(faits.Classe)))
                alertes.Add($"La classe « {faits.Classe!.Trim()} » n'apparaît plus.");

            // Une classe citée qui n'est pas celle de la fiche : c'est l'erreur que faisaient les
            // courriers rédigés depuis des notes anciennes.
            if (!string.IsNullOrWhiteSpace(faits.Classe))
            {
                static string Niveau(string s) => Normaliser(s).Replace("ème", "e").Replace("eme", "e");
                var fiche = Niveau(faits.Classe);
                foreach (Match m in Regex.Matches(texte, @"(?<![\p{L}\d])(CP|CE1|CE2|CM1|CM2|GS|MS|PS|[3-6](?:e|ème))(?![\p{L}\d])"))
                    if (!fiche.Contains(Niveau(m.Value)))
                    {
                        alertes.Add($"Le courrier cite la classe « {m.Value} » ; la fiche dit « {faits.Classe!.Trim()} ».");
                        break;
                    }
            }

            if (!string.IsNullOrWhiteSpace(medicament) && !normal.Contains(Normaliser(medicament)))
                alertes.Add($"Le médicament « {medicament.Trim()} » n'apparaît plus.");

            // Ajouter un examen (précisions) est permis ; en retirer un ne l'est pas.
            foreach (var examen in attendu.Examens)
                if (!normal.Contains(Normaliser(examen)))
                    alertes.Add($"Examen modifié ou retiré : « {examen.TrimEnd(';', '.', ' ')} ».");

            var antecedentsDonnes = attendu.Corps.Contains("Antécédents : ")
                                    || attendu.Corps.Contains(CourrierTypeRemplissage.PhraseSansAntecedent);
            // Courrier personnalisé : les antécédents viennent du dossier, c'est permis.
            if (!attendu.Personnalise && !antecedentsDonnes && Regex.IsMatch(texte, @"ant[ée]c[ée]dent", RegexOptions.IgnoreCase))
                alertes.Add("Le courrier parle d'antécédents alors qu'aucun n'a été indiqué.");

            if (Regex.IsMatch(texte, @"\[(Prénom|âge|classe)\]|\{(motif|médicament envisagé)\}|⟨"))
                alertes.Add("Une marque du texte de base n'a pas été remplie.");

            return alertes;
        }

        /// <summary>Minuscules, lettres et chiffres seulement : la ponctuation et les espaces ne comptent pas.</summary>
        private static string Normaliser(string texte)
            => new string(texte.ToLowerInvariant().Replace('’', '\'').Where(char.IsLetterOrDigit).ToArray());
    }
}
