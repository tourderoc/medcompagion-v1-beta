using System.Collections.Generic;

namespace MedCompanion.Services.Courriers
{
    /// <summary>
    /// Un destinataire de courrier personnalisé (PLAN_COURRIERS_CONSULTATION.md §3), avec le ton
    /// à tenir. Le ton est un point de départ : la mémoire courrier (étape 5) l'affinera à partir
    /// des courriers que le médecin note.
    /// </summary>
    public record Destinataire(string Cle, string Libelle, string Ton, bool ParleDeLEcole = false);

    public static class Destinataires
    {
        public static readonly IReadOnlyList<Destinataire> Tous = new[]
        {
            new Destinataire("ecole", "École / établissement",
                "Équipe éducative : langage accessible, sans jargon médical. Centré sur les besoins de l'enfant en classe " +
                "et sur les aménagements concrets. Ne transmettre que ce qui est utile à l'école (secret médical).", ParleDeLEcole: true),
            new Destinataire("inspection", "Inspection, Éducation nationale",
                "Ton institutionnel et factuel. Besoins de l'enfant, retentissement scolaire, aménagements demandés. " +
                "Pas de détail médical au-delà du nécessaire.", ParleDeLEcole: true),
            new Destinataire("confrere", "Confrère spécialiste",
                "Langage médical précis et synthétique. Formule d'appel « Cher confrère, », formule finale « Bien confraternellement, »."),
            new Destinataire("reeducateur", "Rééducateur",
                "Orthophoniste, kinésithérapeute, ergothérapeute ou psychomotricien : langage clinique accessible. " +
                "Motif de la demande et éléments utiles à son bilan ou à sa prise en charge."),
            new Destinataire("structure", "Structure de soin",
                "CMP, CMPP, CAMSP, SESSAD, IME : langage clinique. Motif d'orientation, parcours, ce qui est attendu de la structure."),
            new Destinataire("social", "Services sociaux, ASE, juge",
                "Factuel et mesuré. Distinguer ce qui a été observé de ce qui a été rapporté, et par qui. " +
                "Aucune interprétation au-delà des constats. Ne transmettre que le nécessaire."),
            new Destinataire("parents", "Parents / famille",
                "Langage simple et chaleureux, vouvoiement, sans jargon. Expliquer plutôt que nommer."),
            new Destinataire("mdph", "MDPH",
                "Factuel. Diagnostic, retentissement fonctionnel au quotidien et à l'école, besoins de compensation.", ParleDeLEcole: true),
            new Destinataire("medecin_traitant", "Médecin traitant",
                "Langage médical synthétique. Formule d'appel « Cher confrère, », formule finale « Bien confraternellement, »."),
            // Tout destinataire hors liste (avocat, employeur, club de sport…) : saisi par le médecin.
            new Destinataire(CleAutre, "Autre…",
                "Adapter le ton au destinataire précisé par le médecin."),
        };

        public const string CleAutre = "autre";
    }

    /// <summary>
    /// Les options du courrier personnalisé, reprises du mode Console (sans la bibliothèque MCC).
    /// « Automatique » n'est pas envoyé au modèle : la consigne reste courte. Une option choisie
    /// est une règle à respecter, et le ton choisi remplace celui du destinataire.
    /// </summary>
    public record OptionsCourrier(string Ton, string Longueur, string Format, string Prudence, string Urgence)
    {
        public const string Auto = "Automatique";

        public const string LongueurExhaustive = "Exhaustif (plus de 30 lignes)";

        public static readonly string[] Tons = { Auto, "Bienveillant et empathique", "Professionnel neutre",
            "Administratif formel", "Juridique prudent", "Familial et accessible", "Médical technique" };
        public static readonly string[] Longueurs = { Auto, "Court (10 lignes au plus)", "Moyen (10 à 20 lignes)",
            "Détaillé (20 à 30 lignes)", LongueurExhaustive };
        public static readonly string[] Formats = { Auto, "Paragraphes", "Liste à puces",
            "Mixte (introduction, liste, conclusion)" };
        public static readonly string[] Prudences = { Auto, "Standard (langage direct)",
            "Prudent (formulations nuancées)", "Très prudent (contexte juridique : constats seulement, conditionnel, aucune affirmation non étayée)" };
        public static readonly string[] Urgences = { Auto, "Urgent (demander une action rapide)",
            "Important (à traiter rapidement)", "Standard (délai normal)" };

        public bool TonChoisi => Ton != Auto;
        public bool EstExhaustif => Longueur == LongueurExhaustive;

        /// <summary>Les seules options choisies, en règles ; vide si tout est automatique.</summary>
        public string EnRegles()
        {
            var r = new List<string>();
            if (Ton != Auto) r.Add($"- Ton : {Ton} (remplace le ton du destinataire).");
            if (Longueur != Auto)
                r.Add(EstExhaustif
                    ? $"- Longueur : {Longueur} — développer de manière complète et approfondie, sans se limiter à une seule page."
                    : $"- Longueur : {Longueur}.");
            if (Format != Auto) r.Add($"- Forme : {Format}.");
            if (Prudence != Auto) r.Add($"- Prudence : {Prudence}.");
            if (Urgence != Auto) r.Add($"- Urgence : {Urgence}. Le dire clairement dans le courrier.");
            return string.Join("\n", r);
        }
    }
}
