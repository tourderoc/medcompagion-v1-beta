using System;
using System.Collections.Generic;

namespace MedCompanion.Services.Sam
{
    public enum SamEtat
    {
        Inactif,
        AttenteConfirmation,
        Ecoute,
        PauseDictee,
        PauseSilence,
        FinSeance,
        CoupeSeance,
        CoupePatient,
        Analyse
    }

    public enum SamTypeAnticipation
    {
        AttestationPresence,
        CourrierEcg,
        CourrierEcole,
        CourrierReeducateur,
        RappelMdphOuRdv
    }

    /// <summary>Action contextuelle discrète proposée par Sam pendant une séance.</summary>
    public sealed class SamAnticipation
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public SamTypeAnticipation Type { get; set; }
        public string Icone { get; set; } = "🩺";
        public string Titre { get; set; } = "";
        public string Detail { get; set; } = "";
        public string DestinataireCle { get; set; } = "";
        public string TextePreRempli { get; set; } = "";
        public bool Ecartee { get; set; }
    }

    public sealed class SamVerbatimItem
    {
        public string Locuteur { get; set; } = "autre";
        public string Citation { get; set; } = "";
    }

    /// <summary>
    /// Brouillon clinique structuré généré par Sam (en fin de séance ou le soir via Qwen 4)
    /// pour une consultation restée sans note. Stocké à part dans {dossier}/{annee}/brouillons_sam/ :
    /// jamais considéré comme une note officielle tant que le médecin ne l'a pas confirmé.
    /// </summary>
    public sealed class SamBrouillon
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string PatientDossier { get; set; } = "";
        public string PatientNom { get; set; } = "";
        public DateTime DateSeance { get; set; }
        public DateTime GenereLe { get; set; } = DateTime.Now;
        public string ResumeStructure { get; set; } = "";
        public List<string> PointsCles { get; set; } = new();
        public List<string> PucesSuivi { get; set; } = new();
        public List<SamVerbatimItem> VerbatimSuivi { get; set; } = new();
        public bool EstFormatSuivi { get; set; }
        public List<string> Anticipations { get; set; } = new();
        public string MicroUtilise { get; set; } = "";
        public int DureeParoleSecondes { get; set; }
        public int NbMots { get; set; }
        public double NiveauMoyenDb { get; set; }
        public string CheminFichier { get; set; } = "";

        public string LibelleDate => $"Consultation du {DateSeance:dd/MM/yyyy à HH'h'mm}";
    }

    /// <summary>
    /// Séance éphémère en attente du passage du soir : supprimée immédiatement dès que
    /// le brouillon structuré est généré par Qwen 4 (zéro verbatim conservé sur disque).
    /// </summary>
    public sealed class SamSeanceEnAttente
    {
        public string PatientDossier { get; set; } = "";
        public string PatientNom { get; set; } = "";
        public string AgeTexte { get; set; } = "";
        public DateTime DateSeance { get; set; }
        public string TranscriptionBrute { get; set; } = "";
        public List<string> PointsTempsReel { get; set; } = new();
        public List<string> Anticipations { get; set; } = new();
        public string MicroUtilise { get; set; } = "";
        public int DureeParoleSecondes { get; set; }
        public int NbMots { get; set; }
        public double NiveauMoyenDb { get; set; }
        public string CheminFichier { get; set; } = "";
    }

    /// <summary>Instantané temps réel de Sam pour le panneau de consultation.</summary>
    public sealed class SamInstantanee
    {
        public SamEtat Etat { get; init; }
        public string PatientDossier { get; init; } = "";
        public string MicroNom { get; init; } = "";
        public string HoraireRdvTexte { get; init; } = "";
        public int NbSegments { get; init; }
        public int NbTronconsDigerees { get; init; }
        public int NbMots { get; init; }
        public int DureeParoleSecondes { get; init; }
        public double NiveauMoyenDb { get; init; }
        public string TranscriptionEnDirect { get; init; } = "";
        public string DernierStatutAnalyse { get; init; } = "";
        public bool ClotureDetectee { get; init; }
        public string DetailCloture { get; init; } = "";
        public IReadOnlyList<string> PointsCles { get; init; } = Array.Empty<string>();
        public IReadOnlyList<SamAnticipation> Anticipations { get; init; } = Array.Empty<SamAnticipation>();
        public bool EstExcluPatient { get; init; }
        public bool GenerationSuiviEnCours { get; init; }
        public SamBrouillon? PropositionSuivi { get; init; }
        public string ContexteResume { get; init; } = "";
        public bool CarteIncomplete { get; init; }
        public string AttenteConfirmationMessage { get; init; } = "";
    }
}
