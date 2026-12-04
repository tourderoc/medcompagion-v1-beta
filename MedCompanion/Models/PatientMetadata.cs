using System;

namespace MedCompanion.Models
{
    /// <summary>
    /// Métadonnées d'un patient stockées dans patient.json
    /// </summary>
    public class PatientMetadata
    {
        // === Numéro de dossier ===
        public string? NumeroDossier { get; set; }  // Format: "2025-0042"

        // === Identité ===
        public string Prenom { get; set; } = string.Empty;
        public string Nom { get; set; } = string.Empty;
        public string? Dob { get; set; }  // Format: YYYY-MM-DD
        public string? Sexe { get; set; }  // H, F, ou NB
        /// <summary>D'où vient le sexe : « doctolib » (civilité lue sur la liste du jour). Vide = saisi à la main ou ancien dossier.</summary>
        public string? SexeSource { get; set; }
        public string? LieuNaissance { get; set; }  // Ville de naissance
        
        // === Photo ===
        public string? PhotoFileName { get; set; } // Nom du fichier de la photo dans le dossier patient (ex: photo.jpg)
        public bool ConsentementPhoto { get; set; } // Accord du représentant légal


        // === Scolarité ===
        public string? Ecole { get; set; }  // École/Établissement
        public string? Classe { get; set; }  // Classe/Niveau

        /// <summary>
        /// Date à laquelle le médecin a CONFIRMÉ l'école et la classe — pas celle du dernier
        /// changement.
        ///
        /// La nuance est voulue : ce qu'on veut savoir, c'est quand il a regardé. Un enfant qui
        /// redouble garde la même classe, et pourtant l'information a bien été vérifiée. Détecter
        /// un « changement » aurait fait redemander toute l'année dans ce cas.
        ///
        /// Posée à chaque enregistrement de la fiche administrative et à chaque réponse à la
        /// question de rentrée. Nulle sur les dossiers antérieurs — ils seront questionnés une
        /// fois, à leur prochaine séance.
        /// </summary>
        public DateTime? DateConfirmationScolarite { get; set; }

        // === Coordonnées de l'école (Annuaire Éducation Nationale) ===
        public string? EcoleCommune { get; set; }     // Ville/commune de l'école
        public string? EcoleAdresse { get; set; }      // Adresse postale
        public string? EcoleCodePostal { get; set; }
        public string? EcoleTelephone { get; set; }
        public string? EcoleEmail { get; set; }
        public string? EcoleUai { get; set; }          // Code UAI (identifiant officiel)

        /// <summary>
        /// Situation parentale validée par le médecin : <c>ensemble</c>,
        /// <c>separes_garde_principale</c> ou <c>separes_garde_alternee</c>. Null = non renseignée.
        ///
        /// Persistée ici et non gardée en mémoire de session : le formulaire de complétion peut être
        /// réimprimé des semaines après la consultation où la situation a été validée.
        /// </summary>
        public string? SituationParentale { get; set; }

        // === Adresse ===
        public string? AdresseRue { get; set; }
        public string? AdresseCodePostal { get; set; }
        public string? AdresseVille { get; set; }
        public string? AdressePays { get; set; } = "France";

        // === Sécurité sociale ===
        public string? NumeroSecuriteSociale { get; set; }  // NIR (15 chiffres)
        public string? NumeroINS { get; set; }  // Si différent du NIR

        // === Accompagnant ===
        public string? AccompagnantNom { get; set; }
        public string? AccompagnantPrenom { get; set; }
        public string? AccompagnantLien { get; set; }  // Mère, Père, Éducateur, Tuteur, Famille d'accueil, Autre
        public string? AccompagnantTelephone { get; set; }
        public string? AccompagnantEmail { get; set; }

        // === Contacts parents (issus du formulaire de complétion) ===
        public string? PerePrenom { get; set; }
        public string? PereNom { get; set; }
        public string? PereTelephone { get; set; }
        public string? PereEmail { get; set; }
        public string? MerePrenom { get; set; }
        public string? MereNom { get; set; }
        public string? MereTelephone { get; set; }
        public string? MereEmail { get; set; }

        // === Autorisations (formulaire de complétion) ===
        public bool? AutorisationUsageInfos { get; set; } // Utiliser les infos du formulaire pour le suivi
        public bool? AutorisationSms { get; set; }         // Envoi de SMS
        public bool? AutorisationEmail { get; set; }        // Envoi d'emails

        // === Situation ===
        public string? SituationAccueil { get; set; }  // Domicile, Foyer, Famille d'accueil, Autre

        // === Médecins / Professionnels ===
        public string? MedecinTraitantNom { get; set; }
        public string? MedecinTraitantPrenom { get; set; }
        public string? MedecinTraitantAdresse { get; set; }
        public string? MedecinTraitantCodePostal { get; set; }
        public string? MedecinTraitantVille { get; set; }
        public string? MedecinTraitantTelephone { get; set; }
        public string? MedecinTraitantAdeli { get; set; }

        public string? MedecinReferentNom { get; set; }
        public string? MedecinReferentPrenom { get; set; }
        public string? MedecinReferentSpecialite { get; set; }
        
        // Propriétés calculées (non sérialisées)
        public string NomComplet => $"{Prenom} {Nom}";
        
        public string? DobFormatted
        {
            get
            {
                if (string.IsNullOrEmpty(Dob) || !DateTime.TryParse(Dob, out var date))
                    return null;
                return date.ToString("dd/MM/yyyy");
            }
        }
        
        public int? Age
        {
            get
            {
                if (string.IsNullOrEmpty(Dob) || !DateTime.TryParse(Dob, out var dob))
                    return null;
                
                var today = DateTime.Today;
                var age = today.Year - dob.Year;
                if (dob.Date > today.AddYears(-age))
                    age--;
                
                return age;
            }
        }
        
        public string DisplayLabel
        {
            get
            {
                var label = NomComplet;
                if (!string.IsNullOrEmpty(DobFormatted))
                {
                    label += $" – {DobFormatted}";
                    if (Age.HasValue)
                        label += $" ({Age} ans)";
                }
                return label;
            }
        }
    }
    
    /// <summary>
    /// Entrée d'index pour la recherche rapide
    /// </summary>
    public class PatientIndexEntry
    {
        public string Id { get; set; } = string.Empty;  // Nom_Prenom
        public string? NumeroDossier { get; set; }  // Format: "2025-0042"
        public string Prenom { get; set; } = string.Empty;
        public string Nom { get; set; } = string.Empty;
        public string? Dob { get; set; }
        public string? Sexe { get; set; }
        public string DirectoryPath { get; set; } = string.Empty;

        /// <summary>
        /// Clé de recherche pré-normalisée (sans accents, minuscules).
        /// Contient "nom prenom prenom nom" pour matcher dans les deux ordres.
        /// Calculé une seule fois par PatientIndexService à la construction de l'index.
        /// </summary>
        public string SearchKey { get; set; } = string.Empty;

        /// <summary>
        /// Mots du nom pré-normalisés pour la détection de doublons (sans Normalize() à la volée).
        /// </summary>
        public string[] NormNomParts { get; set; } = Array.Empty<string>();

        /// <summary>
        /// Mots du prénom pré-normalisés pour la détection de doublons.
        /// </summary>
        public string[] NormPrenomParts { get; set; } = Array.Empty<string>();

        public string NomComplet => $"{Prenom} {Nom}";
        
        public int? Age
        {
            get
            {
                if (string.IsNullOrEmpty(Dob) || !DateTime.TryParse(Dob, out var dob))
                    return null;
                
                var today = DateTime.Today;
                var age = today.Year - dob.Year;
                if (dob.Date > today.AddYears(-age))
                    age--;
                
                return age;
            }
        }
        
        public string? DobFormatted
        {
            get
            {
                if (string.IsNullOrEmpty(Dob) || !DateTime.TryParse(Dob, out var date))
                    return null;
                return date.ToString("dd/MM/yyyy");
            }
        }
        
        public string DisplayLabel
        {
            get
            {
                var label = $"{Nom} {Prenom}";
                if (!string.IsNullOrEmpty(DobFormatted))
                {
                    label += $" – {DobFormatted}";
                    if (Age.HasValue)
                        label += $" ({Age} ans)";
                }
                return label;
            }
        }

        // === Statistiques de suivi (Couverture du dossier bleu) ===
        public string? FirstConsultDate { get; set; }
        public int? TotalConsultations { get; set; }
        public string? TotalConsultationsText { get; set; }
        public string? LastConsultDate { get; set; }
    }
}
