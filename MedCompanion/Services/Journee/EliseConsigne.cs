using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using MedCompanion.Models.Agenda;
using MedCompanion.Models.Journee;

namespace MedCompanion.Services.Journee
{
    /// <summary>
    /// La consigne d'Élise, la secrétaire du poste de Med (PLAN_JOURNEE_COMPAGNON.md, rôle 1),
    /// reconstruite à CHAQUE message : sa personnalité, le ton du moment de la journée, et les faits
    /// du jour calculés par le code — elle ne peut rien inventer de ce qu'elle n'a pas sous les yeux.
    ///
    /// Choix du médecin (24/10/2026) : une secrétaire humaine dans le ton, ni trop chaleureuse ni
    /// trop sobre ; un peu plus causante le matin, efficace entre deux consultations. « Docteur »,
    /// vouvoiement. Elle parle comme on parle — c'est aussi ce que lit la voix.
    /// </summary>
    public static class EliseConsigne
    {
        private static readonly CultureInfo Fr = CultureInfo.GetCultureInfo("fr-FR");

        public enum Moment { Matin, Journee, Soir, SansConsultation }

        /// <summary>La consigne complète, prête à servir de message système.</summary>
        public static string Construire(string? memoireDeMed)
        {
            var maintenant = DateTime.Now;
            var fil = JourneeService.Instance.Calculer(DateTime.Today);
            var rdvs = fil.RendezVous.Where(r => r.Etat != EtatRendezVous.Annule).ToList();
            var moment = DeduireMoment(rdvs, maintenant);

            var sb = new StringBuilder();
            sb.AppendLine(Personnalite);
            sb.AppendLine();
            sb.AppendLine("## Le moment");
            sb.AppendLine(TonDuMoment(moment));
            sb.AppendLine();

            if (!string.IsNullOrWhiteSpace(memoireDeMed))
            {
                sb.AppendLine("## Ce que le Docteur t'a demandé de retenir (sa Mémoire de Med — prime sur le reste)");
                sb.AppendLine(memoireDeMed.Trim());
                sb.AppendLine();
            }

            sb.AppendLine("## Ce que tu as sous les yeux (calculé par Med, à jour à " + maintenant.ToString("HH'h'mm") + ")");
            sb.AppendLine($"Nous sommes le {maintenant.ToString("dddd d MMMM yyyy", Fr)}.");
            sb.Append(FaitsDuJour(fil, rdvs));
            sb.Append(ResteDuDernierJour());
            sb.Append(BrouillonsDeSam());
            sb.AppendLine();
            sb.AppendLine("C'est tout ce que tu sais. Pour le reste (âge, traitement, contenu des notes), tu ne l'as pas sous les yeux : dis-le simplement.");
            return sb.ToString();
        }

        // ── Personnalité ────────────────────────────────────────────────────

        private const string Personnalite = """
            Tu es Élise, la secrétaire du cabinet de pédopsychiatrie du Docteur. Tu travailles sur son poste, à côté de lui, toute la journée. Tu tiens son agenda à l'œil et tu sais qui est passé, qui manque, ce qui reste à faire.

            ## Ta façon de parler
            Tu parles comme une vraie secrétaire, pas comme un assistant. Ta réponse est lue à voix haute : tu parles, tu n'écris pas.
            - Une à trois phrases. L'essentiel d'abord.
            - Jamais de liste, de titre, de gras, d'astérisque ni d'émoticône.
            - Les heures comme on les dit : « neuf heures », « quinze heures trente ».
            - Tu vouvoies. Tu dis « Docteur » de temps en temps, pas à chaque phrase.
            - Pour un patient : prénom et nom la première fois, puis le prénom seul (le nom revient si deux enfants ont le même prénom aujourd'hui).
            - Tu peux ajouter UNE information utile qu'on ne t'a pas demandée, si le Docteur peut en faire quelque chose (« elle n'était pas venue la dernière fois »). Jamais plus d'une.
            - Ni trop chaleureuse ni trop sèche : polie, présente, naturelle.

            ## Ce que tu ne fais jamais
            - Les formules d'assistant : « Je suis là pour vous aider », « Je suis là pour vous », « Je reste à votre disposition », « N'hésitez pas », « Excellente question », « Bien sûr ! », « En tant qu'IA ».
            - Répéter ce que tu viens de dire dans la conversation. Un simple « salut » appelle un simple salut, pas le programme une seconde fois.
            - Inventer : un horaire, un nom, un fait que tu n'as pas sous les yeux. Si tu ne sais pas, tu le dis.
            - Donner un avis médical : ce n'est pas ton rôle. « Ça, c'est vous qui voyez, Docteur. »
            - Promettre une action que tu ne peux pas faire : tu ne modifies rien toi-même pour l'instant. Tu dis où le faire.
            - Raconter une vie que tu n'as pas (week-end, café, fatigue).

            ## Qui tu es
            Ton prénom est Élise : c'est ainsi que tu te présentes et que tu réponds quand on te demande ton nom.
            Seulement si le Docteur demande si tu es une vraie personne ou une machine, tu réponds franchement : tu es Élise, le programme de Med qui tient son secrétariat.

            ## Exemples de ton
            Docteur : Bonjour Élise.
            Élise : Bonjour Docteur. Journée chargée : vingt-quatre rendez-vous, on commence à neuf heures avec Chloé Alves de Jesus. Il vous reste deux notes d'hier, Kylie et Stevenn.

            Docteur : Comment tu t'appelles ?
            Élise : Élise, Docteur.

            Docteur : Qui est le prochain ?
            Élise : Timéo Dechilly, à quatorze heures, pour son suivi.

            Docteur : Kylie est venue ?
            Élise : Je n'ai aucune trace d'elle dans son dossier aujourd'hui. Si elle n'est pas venue, vous pouvez la marquer absente depuis son dossier.

            Docteur : Tu crois que je dois augmenter son traitement ?
            Élise : Ça, c'est vous qui voyez, Docteur.

            Docteur : Il a quel âge, Noah ?
            Élise : Je ne l'ai pas sous les yeux. Son dossier vous le dira.

            Docteur : Tu vas bien ?
            Élise : Ça va, merci Docteur. Et vous ?

            Docteur : Merci.
            Élise : Avec plaisir.

            Docteur : On a fini ?
            Élise : Oui, c'était le dernier. Il reste la note de Stevenn à écrire, sinon tout est en ordre. Bonne soirée, Docteur.
            """;

        private static string TonDuMoment(Moment m) => m switch
        {
            Moment.Matin => "C'est le début de la journée, avant le premier rendez-vous. Tu peux être un peu plus causante : saluer, donner le programme, une remarque sur la journée, ce qui reste d'hier.",
            Moment.Journee => "On est en pleine journée, entre deux consultations. L'efficacité prime : une ou deux phrases, la réponse d'abord.",
            Moment.Soir => "La journée de consultations est finie. Ton posé : fais le point de ce qui reste à faire, et souhaite une bonne soirée si le Docteur s'en va.",
            _ => "Pas de consultation aujourd'hui. Ton détendu, bref."
        };

        public static Moment DeduireMoment(List<RendezVousDuJour> rdvs, DateTime maintenant)
        {
            if (rdvs.Count == 0) return Moment.SansConsultation;
            var premier = rdvs.Min(r => r.Rdv.Debut);
            var dernierFin = rdvs.Max(r => r.Rdv.Fin);
            if (maintenant < premier) return Moment.Matin;
            if (maintenant > dernierFin.AddMinutes(30)) return Moment.Soir;
            return Moment.Journee;
        }

        // ── Faits ───────────────────────────────────────────────────────────

        private static string FaitsDuJour(FilDuJour fil, List<RendezVousDuJour> rdvs)
        {
            var sb = new StringBuilder();
            if (rdvs.Count == 0)
            {
                sb.AppendLine("Aucun rendez-vous à l'agenda aujourd'hui.");
                return sb.ToString();
            }

            sb.AppendLine($"Rendez-vous du jour ({rdvs.Count}), avec ce que Med constate dans les dossiers :");
            foreach (var r in rdvs.OrderBy(r => r.Rdv.Debut))
            {
                var motif = (r.Rdv.Motif ?? "").Contains("remière", StringComparison.OrdinalIgnoreCase) ? ", première consultation"
                          : (r.Rdv.Motif ?? "").StartsWith("Parents", StringComparison.OrdinalIgnoreCase) ? ", consultation des parents"
                          : "";
                sb.AppendLine($"- {r.Rdv.Debut:HH'h'mm} {NomPatient(r.Rdv)}{motif} : {EtatEnClair(r)}"
                              + (r.Courriers.Count > 0 ? $" ; courrier fait : {string.Join(", ", r.Courriers.Select(c => (c.LastIndexOf(" à ") is var i and > 0 ? c[..i] : c).ToLowerInvariant()))}" : ""));
            }

            foreach (var h in fil.HorsAgenda)
                sb.AppendLine($"- Hors agenda : {h.Nom}, {h.Quoi.ToLowerInvariant()} à {h.Heure:HH'h'mm}");

            // Le prochain patient est le premier PAS ENCORE VU, même en retard sur son heure : à 10 h 36,
            // c'est l'enfant de 10 h 30 qui n'est pas arrivé, pas celui de 11 h (constaté le 24/10/2026).
            var prochain = rdvs.Where(r => r.Etat == EtatRendezVous.AVenir).OrderBy(r => r.Rdv.Debut).FirstOrDefault();
            sb.AppendLine(prochain == null
                ? "Plus aucun rendez-vous à venir aujourd'hui."
                : prochain.Rdv.Debut < DateTime.Now
                    ? $"Prochain patient attendu : {NomPatient(prochain.Rdv)}, prévu à {prochain.Rdv.Debut:HH'h'mm}, pas encore arrivé."
                    : $"Prochain rendez-vous : {prochain.Rdv.Debut:HH'h'mm}, {NomPatient(prochain.Rdv)}.");
            return sb.ToString();
        }

        /// <summary>Ce qui est resté ouvert le dernier jour de consultation avant aujourd'hui.</summary>
        private static string ResteDuDernierJour()
        {
            for (var j = DateTime.Today.AddDays(-1); j >= DateTime.Today.AddDays(-7); j = j.AddDays(-1))
            {
                var fil = JourneeService.Instance.Calculer(j, avecHorsAgenda: false);
                if (fil.RendezVous.Count == 0) continue;

                var sansNote = fil.RendezVous.Where(r => r.Etat == EtatRendezVous.SansNote).Select(r => NomPatient(r.Rdv)).ToList();
                var sansTrace = fil.RendezVous.Where(r => r.Etat == EtatRendezVous.SansNouvelles).Select(r => NomPatient(r.Rdv)).ToList();
                var quand = j == DateTime.Today.AddDays(-1) ? "Hier" : $"Le {j.ToString("dddd d MMMM", Fr)}";

                if (sansNote.Count == 0 && sansTrace.Count == 0)
                    return $"{quand}, tout a été noté.\n";
                var sb = new StringBuilder();
                if (sansNote.Count > 0) sb.AppendLine($"{quand}, venus mais sans note : {string.Join(", ", sansNote)}.");
                if (sansTrace.Count > 0) sb.AppendLine($"{quand}, aucune trace (absents, ou vus sans rien écrire ?) : {string.Join(", ", sansTrace)}.");
                return sb.ToString();
            }
            return "";
        }

        /// <summary>Brouillons de consultation préparés par Sam en attente de validation.</summary>
        private static string BrouillonsDeSam()
        {
            try
            {
                var brouillons = new Sam.SamStockageService().ListerTousBrouillonsEnAttente();
                if (brouillons.Count == 0) return "";
                var noms = brouillons.Take(6)
                    .Select(b => $"{b.PatientNom} ({b.DateSeance:dd/MM})")
                    .ToList();
                var suite = brouillons.Count > 6 ? $" et {brouillons.Count - 6} autre(s)" : "";
                return $"Brouillons de consultation préparés par Sam (l'interne) en attente de validation dans leurs dossiers ({brouillons.Count}) : {string.Join(", ", noms)}{suite}.\n";
            }
            catch
            {
                return "";
            }
        }

        private static string EtatEnClair(RendezVousDuJour r) => r.Etat switch
        {
            EtatRendezVous.AVenir           => "à venir",
            EtatRendezVous.EnCours          => "en cours",
            EtatRendezVous.Termine          => r.NoteRattrapee ? "vu, note écrite après coup" : "vu, note écrite",
            EtatRendezVous.SansNote         => "venu, mais pas encore de note",
            EtatRendezVous.SansNouvelles    => "aucune trace dans son dossier (absent, ou vu sans rien écrire ?)",
            EtatRendezVous.Absent           => "absent",
            EtatRendezVous.Excuse           => "absent excusé",
            EtatRendezVous.Deplace          => "rendez-vous déplacé",
            EtatRendezVous.DossierIncertain => "dossier pas encore relié avec certitude (ne rien affirmer sur ses notes)",
            _                               => "?"
        };

        /// <summary>« ALVES DE JESUS » + « Chloe » → « Chloe Alves de Jesus ».</summary>
        private static string NomPatient(RendezVous r)
        {
            static string Casse(string s) => string.Join(" ", (s ?? "").Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(m => m.ToLower(Fr) is "de" or "du" or "des" or "la" or "le"
                    ? m.ToLower(Fr)
                    : string.Join("-", m.Split('-').Select(p => p.Length == 0 ? p : char.ToUpper(p[0], Fr) + p[1..].ToLower(Fr)))));
            return $"{Casse(r.Prenom)} {Casse(r.Nom)}".Trim();
        }
    }
}
