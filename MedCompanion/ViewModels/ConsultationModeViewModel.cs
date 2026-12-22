using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Documents;
using System.Windows.Input;
using MedCompanion.Commands;
using MedCompanion.Models;
using MedCompanion.Models.Urgences;
using MedCompanion.Models.Restitutions;
using MedCompanion.Services;
using MedCompanion.Services.Consultation;
using MedCompanion.Services.Evaluations;
using MedCompanion.Services.Synthesis;
using MedCompanion.Services.Therapeutique;
using MedCompanion.Models.Evaluations;
using MedCompanion.Services.LLM;
using MedCompanion.Services.Urgence;
using MedCompanion.ViewModels.Restitutions;
using MedCompanion.Services.Restitutions;

namespace MedCompanion.ViewModels
{
    /// <summary>
    /// ViewModel pour le Mode Consultation
    /// Gère l'état de l'interface adaptative (travail/dossier) et Med assistant
    /// </summary>
    public partial class ConsultationModeViewModel : INotifyPropertyChanged
    {
        /// <summary>
        /// Émis dès qu'une note est sauvegardée dans le dossier patient depuis le mode Consultation
        /// (1ère consult, observations, suivi). Permet au mode Console de rafraîchir sa liste de notes.
        /// </summary>
        public event EventHandler? NoteSavedToPatient;
        private void RaiseNoteSavedToPatient()
            => NoteSavedToPatient?.Invoke(this, EventArgs.Empty);

        /// <summary>
        /// Émis après qu'un PDF de restitution 1er entretien a été sauvegardé.
        /// MainWindow s'abonne pour l'enregistrer dans le panel DOCUMENTS (dossier bleu).
        /// </summary>
        public event EventHandler<string>? RestitutionPdfSavedToPatient;

        /// <summary>
        /// Émis quand l'utilisateur choisit un patient dans le drawer « Consultations récentes ».
        /// MainWindow s'abonne pour exécuter son flux COMPLET de sélection (en-tête patient +
        /// tous les panneaux), pas seulement le dossier consultation — sinon l'en-tête du haut
        /// resterait figé sur le patient précédent.
        /// </summary>
        public event EventHandler<PatientIndexEntry>? PatientSwitchRequested;


        #region INotifyPropertyChanged

        public event PropertyChangedEventHandler? PropertyChanged;

        protected void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
        {
            if (Equals(field, value)) return false;
            field = value;
            OnPropertyChanged(propertyName);
            return true;
        }

        #endregion

        #region Layout State

        private ConsultationViewState _currentState = ConsultationViewState.Consultation;
        /// <summary>
        /// État actuel de l'affichage (FocusTravail, Consultation, FocusDossier, FocusMed)
        /// </summary>
        public ConsultationViewState CurrentState
        {
            get => _currentState;
            set
            {
                if (SetProperty(ref _currentState, value))
                {
                    if (value == ConsultationViewState.FocusMed && !_isMedExpanded)
                        IsMedExpanded = true;
                    UpdateLayoutProportions();
                    OnPropertyChanged(nameof(IsFocusTravail));
                    OnPropertyChanged(nameof(IsConsultation));
                    OnPropertyChanged(nameof(IsFocusDossier));
                    OnPropertyChanged(nameof(IsFocusMed));
                }
            }
        }

        public bool IsFocusTravail => CurrentState == ConsultationViewState.FocusTravail;
        public bool IsConsultation => CurrentState == ConsultationViewState.Consultation;
        public bool IsFocusDossier => CurrentState == ConsultationViewState.FocusDossier;
        public bool IsFocusMed => CurrentState == ConsultationViewState.FocusMed;

        private double _workspaceWidth = 0.67;
        /// <summary>
        /// Proportion de l'espace de travail (0 à 1)
        /// </summary>
        public double WorkspaceWidth
        {
            get => _workspaceWidth;
            set => SetProperty(ref _workspaceWidth, value);
        }

        private double _dossierWidth = 0.33;
        /// <summary>
        /// Proportion du dossier patient (0 à 1)
        /// </summary>
        public double DossierWidth
        {
            get => _dossierWidth;
            set => SetProperty(ref _dossierWidth, value);
        }

        /// <summary>
        /// Met à jour les proportions selon l'état actuel
        /// </summary>
        private void UpdateLayoutProportions()
        {
            switch (CurrentState)
            {
                case ConsultationViewState.FocusTravail:
                    WorkspaceWidth = 1.0;
                    DossierWidth = 0.0;
                    break;
                case ConsultationViewState.Consultation:
                    WorkspaceWidth = 0.67;
                    DossierWidth = 0.33;
                    break;
                case ConsultationViewState.FocusDossier:
                    WorkspaceWidth = 0.0;
                    DossierWidth = 1.0;
                    break;
                case ConsultationViewState.FocusMed:
                    WorkspaceWidth = 1.0;
                    DossierWidth = 0.0;
                    break;
            }
        }

        #endregion

        #region Med Assistant State

        private MedConsultationMode _medMode = MedConsultationMode.Suggestions;
        /// <summary>
        /// Mode de comportement de Med (Silencieux, Suggestions, Checklist)
        /// </summary>
        public MedConsultationMode MedMode
        {
            get => _medMode;
            set
            {
                if (SetProperty(ref _medMode, value))
                {
                    OnPropertyChanged(nameof(IsMedSilencieux));
                    OnPropertyChanged(nameof(IsMedSuggestions));
                    OnPropertyChanged(nameof(IsMedChecklist));
                }
            }
        }

        public bool IsMedSilencieux => MedMode == MedConsultationMode.Silencieux;
        public bool IsMedSuggestions => MedMode == MedConsultationMode.Suggestions;
        public bool IsMedChecklist => MedMode == MedConsultationMode.Checklist;

        // Toggle indépendant pour la voix de Med (UI seulement pour l'instant — pas d'effet sur le mode)
        private bool _isMedVoiceOn = false;
        public bool IsMedVoiceOn
        {
            get => _isMedVoiceOn;
            set => SetProperty(ref _isMedVoiceOn, value);
        }

        private bool _isMedExpanded = true;
        /// <summary>
        /// Indique si le panneau Med est étendu ou réduit
        /// </summary>
        public bool IsMedExpanded
        {
            get => _isMedExpanded;
            set
            {
                if (SetProperty(ref _isMedExpanded, value))
                {
                    OnPropertyChanged(nameof(IsMedCollapsed));
                }
            }
        }

        /// <summary>
        /// Inverse de IsMedExpanded pour le binding
        /// </summary>
        public bool IsMedCollapsed => !IsMedExpanded;

        /// <summary>
        /// Suggestions contextuelles de Med
        /// </summary>
        public ObservableCollection<MedSuggestion> Suggestions { get; } = new();

        /// <summary>
        /// Items de la checklist
        /// </summary>
        public ObservableCollection<ChecklistItem> ChecklistItems { get; } = new();

        // ─── Cockpit & Écoute d'ambiance Med ──────────────────────────────────────────
        private MedEcouteEtat _medEcouteStatut = MedEcouteEtat.Veille;
        private bool _wasEcouteAmbianceActiveBeforeDictee = false;

        /// <summary>
        /// État de l'écoute de Med (Veille, Écoute d'ambiance, Dictée prioritaire en cours, Réflexion)
        /// </summary>
        public MedEcouteEtat MedEcouteStatut
        {
            get => _medEcouteStatut;
            set
            {
                if (SetProperty(ref _medEcouteStatut, value))
                {
                    OnPropertyChanged(nameof(IsMedEcouteAmbianceActive));
                    OnPropertyChanged(nameof(MedEcouteStatutText));
                    OnPropertyChanged(nameof(MedEcouteStatutColor));
                    OnPropertyChanged(nameof(MedEcouteStatutBg));
                }
            }
        }

        public bool IsMedEcouteAmbianceActive => MedEcouteStatut == MedEcouteEtat.EcouteAmbiance;

        public string MedEcouteStatutText => MedEcouteStatut switch
        {
            MedEcouteEtat.EcouteAmbiance => "🟢 À l'écoute",
            MedEcouteEtat.DicteeEnCours => "🔴 Dictée active (Med en pause)",
            MedEcouteEtat.Reflexion => "🟡 Analyse...",
            _ => "⚪ En veille"
        };

        public string MedEcouteStatutColor => MedEcouteStatut switch
        {
            MedEcouteEtat.EcouteAmbiance => "#15803D",
            MedEcouteEtat.DicteeEnCours => "#B91C1C",
            MedEcouteEtat.Reflexion => "#B45309",
            _ => "#64748B"
        };

        public string MedEcouteStatutBg => MedEcouteStatut switch
        {
            MedEcouteEtat.EcouteAmbiance => "#DCFCE7",
            MedEcouteEtat.DicteeEnCours => "#FEE2E2",
            MedEcouteEtat.Reflexion => "#FEF3C7",
            _ => "#F1F5F9"
        };

        /// <summary>
        /// Fil de discussion interactif de la zone centrale Med (Secrétaire, Interne, Confrère, Praticien)
        /// </summary>
        public ObservableCollection<MedCockpitMessage> CockpitMessages { get; } = new();

        private string _cockpitInputText = "";
        /// <summary>
        /// Texte saisi dans la boîte de dialogue rapide de Med
        /// </summary>
        public string CockpitInputText
        {
            get => _cockpitInputText;
            set => SetProperty(ref _cockpitInputText, value);
        }

        #endregion

        #region Dossier Patient State

        private DossierTab _activeDossierTab = DossierTab.Synthese;
        /// <summary>
        /// Intercalaire actif du dossier
        /// </summary>
        public DossierTab ActiveDossierTab
        {
            get => _activeDossierTab;
            set
            {
                if (SetProperty(ref _activeDossierTab, value))
                {
                    OnPropertyChanged(nameof(IsCouvertureActive));
                    OnPropertyChanged(nameof(IsSyntheseActive));
                    OnPropertyChanged(nameof(IsAdminActive));
                    OnPropertyChanged(nameof(IsConsultationsActive));
                    OnPropertyChanged(nameof(IsProjetActive));
                    OnPropertyChanged(nameof(IsBilansActive));
                    OnPropertyChanged(nameof(IsDocumentsActive));

                    if (value == DossierTab.Administratif || value == DossierTab.Consultations)
                        RefreshAdminInfo();
                }
            }
        }

        public bool IsCouvertureActive => ActiveDossierTab == DossierTab.Couverture;
        public bool IsSyntheseActive => ActiveDossierTab == DossierTab.Synthese;
        public bool IsAdminActive => ActiveDossierTab == DossierTab.Administratif;
        public bool IsConsultationsActive => ActiveDossierTab == DossierTab.Consultations;
        public bool IsProjetActive => ActiveDossierTab == DossierTab.ProjetTherapeutique;
        public bool IsBilansActive => ActiveDossierTab == DossierTab.Bilans;
        public bool IsDocumentsActive => ActiveDossierTab == DossierTab.Documents;

        // ── Page Administratif du dossier (infos réelles depuis patient.json) ────

        private string _adminInfoText = "Aucune information administrative.";
        public string AdminInfoText { get => _adminInfoText; private set => SetProperty(ref _adminInfoText, value); }

        private string _ecoleContactText = "";
        public string EcoleContactText { get => _ecoleContactText; private set => SetProperty(ref _ecoleContactText, value); }

        private bool _hasEcoleContact;
        public bool HasEcoleContact { get => _hasEcoleContact; private set => SetProperty(ref _hasEcoleContact, value); }

        // ── Contacts parents (formulaire_data.json) ──
        private bool _hasParentsContact;
        public bool HasParentsContact { get => _hasParentsContact; private set => SetProperty(ref _hasParentsContact, value); }
        private string _contactParentsPereText = "";
        public string ContactParentsPereText { get => _contactParentsPereText; private set => SetProperty(ref _contactParentsPereText, value); }
        private string _contactParentsMereText = "";
        public string ContactParentsMereText { get => _contactParentsMereText; private set => SetProperty(ref _contactParentsMereText, value); }

        // ── Adresse lieu de vie (formulaire_data.json) ──
        private bool _hasAdresseLieuVie;
        public bool HasAdresseLieuVie { get => _hasAdresseLieuVie; private set => SetProperty(ref _hasAdresseLieuVie, value); }
        private string _adresseLieuVieText = "";
        public string AdresseLieuVieText { get => _adresseLieuVieText; private set => SetProperty(ref _adresseLieuVieText, value); }

        // ── Autorisations (formulaire_data.json) ──
        private bool _hasAutorisations;
        public bool HasAutorisations { get => _hasAutorisations; private set => SetProperty(ref _hasAutorisations, value); }
        private string _autorisationsText = "";
        public string AutorisationsText { get => _autorisationsText; private set => SetProperty(ref _autorisationsText, value); }

        // ── Antécédents familiaux (formulaire_data.json) ──
        private bool _hasAntecedentsFamiliaux;
        public bool HasAntecedentsFamiliaux { get => _hasAntecedentsFamiliaux; private set => SetProperty(ref _hasAntecedentsFamiliaux, value); }
        private string _antecedentsFamiliauxText = "";
        public string AntecedentsFamiliauxText { get => _antecedentsFamiliauxText; private set => SetProperty(ref _antecedentsFamiliauxText, value); }

        // ── Intervenants (praticiens auteurs de bilans/documents, extraits automatiquement) ──
        private bool _hasIntervenants;
        public bool HasIntervenants { get => _hasIntervenants; private set => SetProperty(ref _hasIntervenants, value); }
        private string _intervenantsText = "";
        public string IntervenantsText { get => _intervenantsText; private set => SetProperty(ref _intervenantsText, value); }

        /// <summary>
        /// Permet au code-behind (import/scan de document) de rafraîchir l'onglet Administratif
        /// après extraction d'un nouvel intervenant, sans exposer RefreshAdminInfo() en interne.
        /// </summary>
        public void RefreshAdminInfoPublic() => RefreshAdminInfo();

        /// <summary>
        /// Recharge les infos de la page Administratif depuis patient.json
        /// (appelé à l'ouverture de l'intercalaire et après mise à jour des métadonnées).
        /// </summary>
        private void RefreshAdminInfo()
        {
            if (_patientIndex == null || CurrentPatient == null)
            {
                AdminInfoText = "Aucun patient sélectionné.";
                EcoleContactText = "";
                HasEcoleContact = false;
                return;
            }

            var m = _patientIndex.GetMetadata(CurrentPatient.Id);
            if (m == null)
            {
                AdminInfoText = "Aucune information administrative enregistrée.";
                EcoleContactText = "";
                HasEcoleContact = false;
                return;
            }

            var sb = new System.Text.StringBuilder();
            void Add(string label, string? val) { if (!string.IsNullOrWhiteSpace(val)) sb.AppendLine($"{label} : {val.Trim()}"); }

            Add("Nom", m.NomComplet);
            Add("Date de naissance", m.DobFormatted);
            Add("Sexe", m.Sexe);
            Add("N° dossier", m.NumeroDossier);
            Add("Adresse", string.Join(" ", new[] { m.AdresseRue, m.AdresseCodePostal, m.AdresseVille }
                                                .Where(s => !string.IsNullOrWhiteSpace(s))));
            Add("Sécurité sociale", m.NumeroSecuriteSociale);

            var acc = $"{m.AccompagnantPrenom} {m.AccompagnantNom}".Trim();
            if (!string.IsNullOrWhiteSpace(m.AccompagnantLien))
                acc = string.IsNullOrWhiteSpace(acc) ? m.AccompagnantLien : $"{acc} ({m.AccompagnantLien})";
            Add("Accompagnant", acc);
            Add("Tél. accompagnant", m.AccompagnantTelephone);
            Add("Email accompagnant", m.AccompagnantEmail);
            Add("Médecin traitant", $"{m.MedecinTraitantPrenom} {m.MedecinTraitantNom}".Trim());
            Add("École", m.Ecole);
            Add("Classe", m.Classe);

            AdminInfoText = sb.Length > 0 ? sb.ToString().TrimEnd() : "Aucune information administrative enregistrée.";

            // Zone contact école
            var esb = new System.Text.StringBuilder();
            void AddE(string label, string? val) { if (!string.IsNullOrWhiteSpace(val)) esb.AppendLine($"{label} : {val.Trim()}"); }
            AddE("Établissement", m.Ecole);
            AddE("Adresse", string.Join(" ", new[] { m.EcoleAdresse, m.EcoleCodePostal, m.EcoleCommune }
                                              .Where(s => !string.IsNullOrWhiteSpace(s))));
            AddE("Téléphone", m.EcoleTelephone);
            AddE("Email", m.EcoleEmail);
            AddE("Code UAI", m.EcoleUai);

            EcoleContactText = esb.ToString().TrimEnd();
            HasEcoleContact = esb.Length > 0;

            // ── Formulaire parents (formulaire_data.json) ──
            var fds = new MedCompanion.Services.Consultation.FormulaireDataService();
            var fd  = fds.Load(CurrentPatient.DirectoryPath);
            bool hasFormData = fds.HasData(CurrentPatient.DirectoryPath);

            // Contacts père
            var pereNom = $"{fd.PerePrenom} {fd.PereNom}".Trim();
            var pereLines = new System.Collections.Generic.List<string>();
            if (!string.IsNullOrWhiteSpace(pereNom))  pereLines.Add(pereNom);
            if (!string.IsNullOrWhiteSpace(fd.PereTel))   pereLines.Add($"📞 {fd.PereTel}");
            if (!string.IsNullOrWhiteSpace(fd.PereEmail)) pereLines.Add($"✉ {fd.PereEmail}");
            ContactParentsPereText = string.Join("\n", pereLines);

            // Contacts mère
            var mereNom = $"{fd.MerePrenom} {fd.MereNom}".Trim();
            var mereLines = new System.Collections.Generic.List<string>();
            if (!string.IsNullOrWhiteSpace(mereNom))  mereLines.Add(mereNom);
            if (!string.IsNullOrWhiteSpace(fd.MereTel))   mereLines.Add($"📞 {fd.MereTel}");
            if (!string.IsNullOrWhiteSpace(fd.MereEmail)) mereLines.Add($"✉ {fd.MereEmail}");
            ContactParentsMereText = string.Join("\n", mereLines);

            HasParentsContact = pereLines.Count > 0 || mereLines.Count > 0;

            // Adresse lieu de vie
            var adLignes = new System.Collections.Generic.List<string>();

            static string GardeLabel(string g) => g switch {
                "mere"  => "chez la mère",
                "pere"  => "chez le père",
                "autre" => "autre",
                _       => "" };

            var adr1 = string.Join(", ", new[] { fd.Adresse, $"{fd.CodePostal} {fd.Ville}".Trim() }
                                         .Where(s => !string.IsNullOrWhiteSpace(s)));
            if (!string.IsNullOrWhiteSpace(adr1))
            {
                var g1 = GardeLabel(fd.GardeAdresse1);
                adLignes.Add("Adresse 1" + (g1.Length > 0 ? $" ({g1})" : "") + " : " + adr1);
            }

            var adr2 = string.Join(", ", new[] { fd.Adresse2, $"{fd.CodePostal2} {fd.Ville2}".Trim() }
                                         .Where(s => !string.IsNullOrWhiteSpace(s)));
            if (!string.IsNullOrWhiteSpace(adr2))
            {
                var g2 = GardeLabel(fd.GardeAdresse2);
                adLignes.Add("Adresse 2" + (g2.Length > 0 ? $" ({g2})" : "") + " : " + adr2);
            }

            if (!string.IsNullOrWhiteSpace(fd.SituationFamiliale))
                adLignes.Add("Situation : " + fd.SituationFamiliale switch {
                    "ensemble"       => "Parents ensemble",
                    "separes"        => "Séparés",
                    "divorces"       => "Divorcés",
                    "garde_alternee" => "Garde alternée",
                    "recomposee"     => "Famille recomposée",
                    _                => fd.SituationFamiliale });
            if (!string.IsNullOrWhiteSpace(fd.GardePrincipale))
                adLignes.Add("Garde principale : " + fd.GardePrincipale switch {
                    "parents" => "Les deux parents",
                    "mere"    => "Mère",
                    "pere"    => "Père",
                    _         => fd.GardePrincipale });
            AdresseLieuVieText = string.Join("\n", adLignes);
            HasAdresseLieuVie  = adLignes.Count > 0;

            // Autorisations (formulaire de complétion)
            var autor = new System.Collections.Generic.List<string>();
            void AddAutor(string label, string val)
            {
                if (val == "oui") autor.Add($"✅ {label}");
                else if (val == "non") autor.Add($"❌ {label}");
            }
            AddAutor("Photographie clinique", fd.PhotoAutorise);
            AddAutor("Utilisation des informations pour le suivi", fd.AutorUsageInfos);
            AddAutor("Envoi de SMS", fd.AutorSms);
            AddAutor("Envoi d'emails", fd.AutorEmail);
            AutorisationsText = string.Join("\n", autor);
            HasAutorisations  = autor.Count > 0;

            // Antécédents familiaux — on affiche seulement OUI et NSP
            var antec = new System.Collections.Generic.List<string>();
            void AddA(string label, string val)
            {
                if (val == "oui") antec.Add($"• {label} : OUI");
                else if (val == "nsp") antec.Add($"• {label} : NSP");
            }
            AddA("TDAH / Troubles de l'attention", fd.Tdah);
            AddA("Dyslexie / Troubles des apprentissages", fd.Dyslexie);
            AddA("TSA", fd.Tsa);
            AddA("Troubles anxieux", fd.TroublesAnxieux);
            AddA("Dépression", fd.Depression);
            AddA("Bipolarité", fd.Bipolarite);
            AddA("Addictions", fd.Addictions);
            AddA("Tentative de suicide", fd.TentativeSuicide);
            AntecedentsFamiliauxText = antec.Count > 0
                ? string.Join("\n", antec)
                : hasFormData ? "Aucun antécédent familial signalé." : "";
            HasAntecedentsFamiliaux = hasFormData;

            // ── Intervenants (praticiens auteurs de bilans/documents importés ou scannés) ──
            var infoPatientDir = System.IO.Path.Combine(CurrentPatient.DirectoryPath, "info_patient");
            var intervenants = new MedCompanion.Services.IntervenantService().Load(infoPatientDir);
            if (intervenants.Count > 0)
            {
                var isb = new System.Text.StringBuilder();
                foreach (var iv in intervenants.OrderByDescending(i => i.DateAjout))
                {
                    var ligne = iv.Nom;
                    if (!string.IsNullOrWhiteSpace(iv.Profession)) ligne += $" — {iv.Profession}";
                    isb.AppendLine(ligne);

                    var adr = string.Join(" ", new[] { iv.Adresse, iv.CodePostal, iv.Ville }
                                                .Where(s => !string.IsNullOrWhiteSpace(s)));
                    if (!string.IsNullOrWhiteSpace(adr)) isb.AppendLine(adr);
                    if (!string.IsNullOrWhiteSpace(iv.Telephone)) isb.AppendLine($"📞 {iv.Telephone}");
                    if (!string.IsNullOrWhiteSpace(iv.Email)) isb.AppendLine($"✉ {iv.Email}");
                    if (!string.IsNullOrWhiteSpace(iv.SourceDocument)) isb.AppendLine($"(source : {iv.SourceDocument})");
                    isb.AppendLine();
                }
                IntervenantsText = isb.ToString().TrimEnd();
                HasIntervenants = true;
            }
            else
            {
                IntervenantsText = "";
                HasIntervenants = false;
            }
        }

        private PatientIndexEntry? _currentPatient;
        /// <summary>
        /// Patient actuellement en consultation
        /// </summary>
        public PatientIndexEntry? CurrentPatient
        {
            get => _currentPatient;
            set
            {
                if (SetProperty(ref _currentPatient, value))
                {
                    OnPropertyChanged(nameof(HasPatient));
                    OnPropertyChanged(nameof(PatientDisplayName));
                    OnPropertyChanged(nameof(PatientAge));
                    _contextCompletionChecked = false;

                    // Une séance de cartographie appartient à UN enfant. Sans cette remise à
                    // zéro, les cotations posées sur un patient restaient affichées sous le
                    // suivant — et la carte du dossier bleu montrait encore l'ancien.
                    ResetCartographieV2ForPatientChange();

                    // Initialise le flux interactif du cockpit Med avec le patient actif
                    InitializeCockpitFlow();
                }
            }
        }

        public bool HasPatient => CurrentPatient != null;
        public string PatientDisplayName => CurrentPatient != null
            ? $"{CurrentPatient.Nom} {CurrentPatient.Prenom}"
            : "Aucun patient";
        public string PatientAge => !string.IsNullOrEmpty(CurrentPatient?.Dob)
            ? $"Né(e) le {CurrentPatient.Dob}"
            : "";

        #endregion

        #region Note de Consultation

        private string _noteContent = "";
        /// <summary>
        /// Contenu de la note de consultation en cours
        /// </summary>
        public string NoteContent
        {
            get => _noteContent;
            set
            {
                if (SetProperty(ref _noteContent, value))
                {
                    OnPropertyChanged(nameof(HasNoteContent));
                    // Auto-save trigger pourrait être ajouté ici
                }
            }
        }

        public bool HasNoteContent => !string.IsNullOrWhiteSpace(NoteContent);

        // ── Note finale : relecture/correction par cartouches éditables (V0d) ────

        /// <summary>
        /// Sections affichées à l'étape de relecture : uniquement les blocs remplis et non masqués.
        /// Snapshot pris à l'entrée en mode FinalNote ; l'utilisateur édite les FreeText en place
        /// (mêmes instances que <see cref="InterrogatoireBlocks"/>, donc aucune divergence).
        /// </summary>
        public ObservableCollection<ConsultationBlockViewModel> FinalNoteBlocks { get; } = new();

        /// <summary>Blocs disponibles à l'ajout manuel (vides ou masqués, pas encore affichés).</summary>
        public IEnumerable<ConsultationBlockViewModel> AvailableSectionsToAdd =>
            InterrogatoireBlocks.Where(b => !FinalNoteBlocks.Contains(b));

        /// <summary>Y a-t-il des sections ajoutables ? (pilote la visibilité du bouton « + Ajouter »)</summary>
        public bool HasSectionsToAdd => AvailableSectionsToAdd.Any();

        private void PopulateFinalNoteBlocks()
        {
            FinalNoteBlocks.Clear();
            foreach (var b in InterrogatoireBlocks.Where(b => !b.IsHidden && b.IsNotEmpty))
                FinalNoteBlocks.Add(b);
            OnPropertyChanged(nameof(AvailableSectionsToAdd));
            OnPropertyChanged(nameof(HasSectionsToAdd));
        }

        /// <summary>Ajoute manuellement une section (vide) à la relecture — bouton « + Ajouter une section ».</summary>
        private void AddFinalNoteSection(ConsultationBlockViewModel? block)
        {
            if (block == null || FinalNoteBlocks.Contains(block)) return;
            block.IsHidden = false;
            FinalNoteBlocks.Add(block);
            OnPropertyChanged(nameof(AvailableSectionsToAdd));
            OnPropertyChanged(nameof(HasSectionsToAdd));
        }

        /// <summary>
        /// Reconstruit <see cref="NoteContent"/> (markdown) depuis les FreeText des blocs.
        /// Appelé avant la sauvegarde : les cartouches sont l'unique source de vérité.
        /// </summary>
        private void RebuildNoteContentFromBlocks()
        {
            var blocks = InterrogatoireBlocks.Select(vm => new ConsultationBlock
            {
                Key = vm.Key, Title = vm.Title, FreeText = vm.FreeText,
                ExpectedThemes = vm.ExpectedThemes, CoveredThemes = vm.CoveredThemes
            }).ToList();
            NoteContent = InterrogatoireExtractorService.BuildFinalNote(blocks, ConsultationDate, VerbatimQuotes);
        }

        private DateTime _consultationDate = DateTime.Now;
        /// <summary>
        /// Date de la consultation en cours
        /// </summary>
        public DateTime ConsultationDate
        {
            get => _consultationDate;
            set => SetProperty(ref _consultationDate, value);
        }

        #endregion

        #region Interrogatoire V0b (Blocs Adaptatifs)

        private bool _contextCompletionChecked = false;
        private ILLMService? _llmService;
        private StorageService? _storageService;
        private readonly InterrogatoireExtractorService  _extractor            = new();
        private readonly QualityCheckService             _qualityChecker       = new();
        private WhisperStreamingService? _whisperService;

        // ── V0b : services adaptatifs ──────────────────────────────────────────
        private readonly BlockSetResolver            _blockSetResolver     = new();
        private readonly MotifPrincipalDetector       _motifDetector        = new();
        private readonly ContextualBlockSuggester     _blockSuggester;
        private readonly BlockPrefiller               _blockPrefiller       = new();

        // ── Brouillon 1ère consultation (persistance multi-session) ───────────
        private readonly MedCompanion.Services.Consultation.PremiereConsultationDraftService _draftSvc = new();
        private System.Threading.CancellationTokenSource? _draftSaveCts;

        /// <summary>Âge confirmé du patient (null si pas encore confirmé)</summary>
        private int? _confirmedAge;
        private int? _ageFromInterrogatoire;   // âge dit pendant l'interrogatoire (extrait du bloc "age")
        public int? ConfirmedAge
        {
            get => _confirmedAge;
            set
            {
                if (SetProperty(ref _confirmedAge, value))
                {
                    OnPropertyChanged(nameof(HasConfirmedAge));
                    if (value.HasValue)
                        OnAgeConfirmed(value.Value);
                }
            }
        }

        private bool _isAgeConfirmed;
        public bool HasConfirmedAge => _isAgeConfirmed && _confirmedAge.HasValue;

        /// <summary>Motif principal détecté</summary>
        private string _detectedMotif = "";
        public string DetectedMotif
        {
            get => _detectedMotif;
            set
            {
                if (SetProperty(ref _detectedMotif, value))
                    OnPropertyChanged(nameof(HasDetectedMotif));
            }
        }
        public bool HasDetectedMotif => !string.IsNullOrWhiteSpace(_detectedMotif);

        /// <summary>Suggestions de blocs supplémentaires (chips)</summary>
        public ObservableCollection<BlockSuggestionViewModel> BlockSuggestions { get; } = new();
        public bool HasBlockSuggestions => BlockSuggestions.Count > 0;

        /// <summary>Indique si la structure est gelée (après ~90s)</summary>
        private bool _isStructureFrozen;
        public bool IsStructureFrozen
        {
            get => _isStructureFrozen;
            set => SetProperty(ref _isStructureFrozen, value);
        }

        private PatientIndexService? _patientIndex;

        /// <summary>
        /// Injecte le service d'index patients (partagé avec le mode Console).
        /// Utilisé par le drawer "Patients récents" (bord gauche).
        /// </summary>
        public void InjectPatientIndex(PatientIndexService patientIndex)
        {
            _patientIndex = patientIndex;
        }

        private UrgenceDispatcher? _urgenceDispatcher;
        private UrgenceLogService? _urgenceLogService;

        private EvaluationPhaseService? _evaluationPhaseService;

        /// <summary>
        /// Service de lecture des fiches d'évaluation V1. L'écran V1 a été retiré ; les fiches
        /// existantes restent lues par le dossier bleu, la Synthèse, le Projet et la Restitution.
        /// </summary>
        public void InjectEvaluationServices(EvaluationPhaseService phaseService)
        {
            _evaluationPhaseService = phaseService;
        }

        // ── Cartographie de l'enfant (V2) ─────────────────────────────────────────
        // Bloc neuf, construit À CÔTÉ de la Phase d'évaluation sans y toucher
        // (cf. PLAN_CARTOGRAPHIE_ENFANT_V2.md). On branchera les deux quand la partie
        // sera finie et testée.

        private bool _isCartographieMode;
        /// <summary>
        /// True quand le médecin a ouvert le bloc « Cartographie de l'enfant » depuis la frise.
        /// </summary>
        public bool IsCartographieMode
        {
            get => _isCartographieMode;
            set => SetProperty(ref _isCartographieMode, value);
        }

        private string _cartographieStatusMessage = "";
        public string CartographieStatusMessage
        {
            get => _cartographieStatusMessage;
            set => SetProperty(ref _cartographieStatusMessage, value);
        }

        private int _cartographieStep = 1;
        /// <summary>
        /// Étape courante de la Cartographie de l'enfant (1: Questionnaire parents, 2: Profils observés, 3: Feuille remplie, 4: Synthèse).
        /// </summary>
        public int CartographieStep
        {
            get => _cartographieStep;
            set
            {
                if (SetProperty(ref _cartographieStep, value))
                {
                    OnPropertyChanged(nameof(IsCartoStep1));
                    OnPropertyChanged(nameof(IsCartoStep2));
                    OnPropertyChanged(nameof(IsCartoStep3));
                    OnPropertyChanged(nameof(IsCartoStep4));
                }
            }
        }

        public bool IsCartoStep1 => CartographieStep == 1;
        public bool IsCartoStep2 => CartographieStep == 2;
        public bool IsCartoStep3 => CartographieStep == 3;
        public bool IsCartoStep4 => CartographieStep == 4;

        /// <summary>Tranche d'âge applicable, affichée avant impression (« 7-9 ans »).</summary>
        public string CartographieTrancheLabel
        {
            get
            {
                var bande = Models.Evaluations.CartographieItemsV2.Bande(_confirmedAge);
                return bande.HasValue
                    ? Models.Evaluations.CartographieItemsV2.BandeLabel(bande.Value)
                    : "hors 3-11 ans";
            }
        }

        /// <summary>
        /// Écran « Profils observés » : les 3 profils remplis par le médecin en observant
        /// l'enfant. Instancié une seule fois — les cotations survivent à un aller-retour vers
        /// l'accueil du bloc pendant la séance.
        /// </summary>
        public ProfilsObservesViewModel ProfilsObserves { get; } = new();

        private bool _showProfilsObserves;
        /// <summary>
        /// Sous-vue du bloc Cartographie : false = accueil (impression du questionnaire),
        /// true = les 3 profils. Les profils prennent toute la zone de travail — dix-huit
        /// lignes ne tiennent pas sous la carte d'impression, et la saisie se fait en séance.
        /// </summary>
        public bool ShowProfilsObserves
        {
            get => _showProfilsObserves;
            set => SetProperty(ref _showProfilsObserves, value);
        }

        private readonly Services.Evaluations.CartographieV2Service _cartoV2 = new();

        /// <summary>Fiche de la séance du jour. Chargée à l'ouverture du bloc, créée au 1er enregistrement.</summary>
        private Services.Evaluations.CartographieV2? _cartoV2Courante;

        private string _profilsStatusMessage = "";
        public string ProfilsStatusMessage
        {
            get => _profilsStatusMessage;
            set => SetProperty(ref _profilsStatusMessage, value);
        }

        /// <summary>True quand la fiche du jour a déjà été versée au dossier bleu.</summary>
        private bool _cartoV2Versee;
        public bool CartoV2Versee
        {
            get => _cartoV2Versee;
            set => SetProperty(ref _cartoV2Versee, value);
        }

        private bool _cartoV2Cloturee;
        /// <summary>Séance clôturée : tout le bloc passe en lecture seule.</summary>
        public bool CartoV2Cloturee
        {
            get => _cartoV2Cloturee;
            set
            {
                if (SetProperty(ref _cartoV2Cloturee, value))
                {
                    OnPropertyChanged(nameof(CartoV2Modifiable));
                    ProfilsObserves.IsReadOnly = value;
                }
            }
        }

        public bool CartoV2Modifiable => !_cartoV2Cloturee;

        /// <summary>
        /// Clôture la séance : ce qui a été observé ce jour-là cesse de bouger. Irréversible —
        /// une cartographie indéfiniment modifiable ne serait plus le témoin d'une séance.
        /// </summary>
        private void CloturerSeanceCarto()
        {
            if (_cartoV2Courante == null)
            {
                CartographieStatusMessage = "❌ Rien à clôturer — la cartographie n'a pas encore été enregistrée.";
                return;
            }
            if (_cartoV2Courante.EstCloturee) return;

            var r = System.Windows.MessageBox.Show(
                "Clôturer la séance de cartographie ?\n\n"
                + $"{_cartoV2Courante.EtatLisible}.\n\n"
                + "La fiche passera en lecture seule et ne pourra plus être modifiée.",
                "Clôturer la séance",
                System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Question);
            if (r != System.Windows.MessageBoxResult.Yes) return;

            // La date est posée APRÈS l'écriture : la garde d'EcrireCartoV2 refuserait une fiche
            // déjà marquée close.
            if (!EcrireCartoV2(verser: true, out var err))
            {
                CartographieStatusMessage = $"❌ {err}";
                return;
            }

            _cartoV2Courante.DateCloture = DateTime.Now;
            var dir = CurrentPatient?.DirectoryPath;
            if (!string.IsNullOrEmpty(dir)) _cartoV2.Save(dir, _cartoV2Courante);

            CartoV2Cloturee = true;
            LoadCartographieV2Bilans();
            RefreshFriseStages();
            CartographieStatusMessage = "🔒 Séance clôturée — la cartographie est en lecture seule.";
        }

        private void ReopenCartographie()
        {
            if (_cartoV2Courante == null) return;
            var dir = CurrentPatient?.DirectoryPath;
            if (string.IsNullOrEmpty(dir)) return;

            _cartoV2Courante.DateCloture = null;
            _cartoV2.Save(dir, _cartoV2Courante);
            CartoV2Cloturee = false;
            LoadCartographieV2Bilans();
            RefreshFriseStages();
            CartographieStatusMessage = "🔓 Séance réouverte pour modifications.";
        }

        /// <summary>Ouvre le bloc Cartographie dans la zone de travail.</summary>
        private void EnterCartographieMode()
        {
            // Question de rentrée AVANT d'entrer dans la séance : le parent est là, et la classe
            // alimentera la couverture du dossier de restitution.
            Services.ScolariteRentreeService.DemanderSiNecessaire(CurrentPatient?.DirectoryPath);

            ResetWorkspaceModes();
            IsCartographieMode = true;
            ShowProfilsObserves = false;
            CartographieStatusMessage = "";
            ProfilsStatusMessage = "";
            CartographieStep = 1;
            OnPropertyChanged(nameof(CartographieTrancheLabel));

            // Reprise de la séance du jour si elle existe, ou de la plus récente
            _cartoV2Courante = null;
            CartoV2Versee    = false;
            CartoV2Cloturee  = false;
            ProfilsObserves.Reset();
            SyntheseCarto.Charger(null);

            var dir = CurrentPatient?.DirectoryPath;
            if (string.IsNullOrEmpty(dir)) return;

            var fiche = _cartoV2.LoadForDate(dir, DateTime.Today);
            if (fiche == null)
            {
                var toutes = _cartoV2.LoadAll(dir);
                if (toutes.Count > 0)
                {
                    fiche = toutes.OrderByDescending(f => f.Date).FirstOrDefault();
                }
            }
            if (fiche == null) return;

            _cartoV2Courante = fiche;
            CartoV2Versee    = fiche.VerseeAuDossier;
            CartoV2Cloturee  = fiche.EstCloturee;
            ProfilsObserves.LoadFrom(fiche.Axes);
            SyntheseCarto.Charger(fiche);
            ProfilsStatusMessage = $"Séance du {fiche.Date:dd/MM/yyyy}.";
            OnPropertyChanged(nameof(CartographieEtatFeuille));
            OnPropertyChanged(nameof(PeutDepouiller));
        }

        /// <summary>
        /// Construit ou met à jour la fiche du jour depuis l'écran des profils, et l'écrit.
        /// </summary>
        /// <summary>
        /// Écrit la fiche du jour et la rend visible dans l'onglet BILANS.
        ///
        /// Toute sauvegarde verse au dossier — il n'y a plus d'attente de fin de séance. La carte
        /// porte son état de complétude ; c'est lui, et non un moment de publication, qui dit ce
        /// qui a été recueilli et ce qui manque. Une cartographie en cours a sa place au dossier
        /// dès lors qu'elle dit qu'elle est en cours.
        /// </summary>
        private bool EcrireCartoV2(bool verser, out string? erreur)
        {
            erreur = null;
            var dir = CurrentPatient?.DirectoryPath;
            if (string.IsNullOrEmpty(dir)) { erreur = "Aucun patient sélectionné."; return false; }

            // Garde unique : une séance clôturée n'accepte plus AUCUNE écriture, par aucun
            // chemin. Le poser ici plutôt que sur chaque bouton évite qu'un chemin oublié
            // — le crayon du dossier bleu, par exemple — passe à travers.
            if (_cartoV2Courante?.EstCloturee == true)
            {
                erreur = "Séance clôturée — la cartographie est en lecture seule.";
                return false;
            }

            var bande = Models.Evaluations.CartographieItemsV2.Bande(_confirmedAge);

            _cartoV2Courante ??= new Services.Evaluations.CartographieV2 { Date = DateTime.Today };

            // Le nom est réécrit à CHAQUE écriture, jamais figé à la création de l'objet : une
            // fiche créée sous un patient puis écrite sous un autre porterait sinon le mauvais
            // nom dans le bon dossier. C'est arrivé en test — la garde reste, en plus de la
            // remise à zéro au changement de patient.
            _cartoV2Courante.PatientNom = PatientDisplayName;
            _cartoV2Courante.Age       = _confirmedAge;
            _cartoV2Courante.BandeCode = bande.HasValue
                ? Models.Evaluations.CartographieItemsV2.BandeCode(bande.Value) : "";
            _cartoV2Courante.Axes      = ProfilsObserves.ToDictionary();
            _cartoV2Courante.VerseeAuDossier = true;

            var (ok, _, err) = _cartoV2.Save(dir, _cartoV2Courante);
            if (!ok) { erreur = err; return false; }

            CartoV2Versee = true;
            LoadCartographieV2Bilans();
            return true;
        }

        /// <summary>
        /// Enregistre l'observation sans rien verser au dossier. Le médecin sauvegarde quand il
        /// veut ; la carte n'apparaît dans BILANS qu'à la fin de la séance.
        /// </summary>
        private void SaveProfilsObserves()
        {
            if (!EcrireCartoV2(verser: false, out var err))
            {
                ProfilsStatusMessage = $"❌ {err}";
                return;
            }
            ProfilsStatusMessage =
                $"💾 Enregistré à {DateTime.Now:HH:mm} — {_cartoV2Courante!.EtatLisible}. "
                + "Visible dans l'onglet BILANS du dossier.";
        }

        // ── Cartographies V2 dans l'onglet BILANS du dossier bleu ─────────────────

        public ObservableCollection<CartographieV2CardViewModel> CartographieV2Bilans { get; } = new();
        public bool HasCartographieV2Bilans => CartographieV2Bilans.Count > 0;

        /// <summary>
        /// Les synthèses de cartographie, pour l'onglet SYNTHESE — à la suite de la Synthèse
        /// Initiale. Seules celles qui ont un texte y figurent : une cartographie sans synthèse
        /// n'a rien à dire à cet endroit, elle vit dans BILANS.
        /// </summary>
        public ObservableCollection<CartographieSyntheseBlocViewModel> CartographieSyntheseBlocs { get; } = new();
        public bool HasCartographieSyntheseBlocs => CartographieSyntheseBlocs.Count > 0;

        /// <summary>
        /// Recharge les cartographies V2 versées au dossier. Les fiches non versées (séance en
        /// cours) restent invisibles : le dossier ne se remplit pas de travaux en cours.
        /// </summary>
        /// <summary>État de la feuille parent pour la séance du jour, en clair.</summary>
        public string CartographieEtatFeuille =>
            _cartoV2Courante?.EtatQuestionnaire switch
            {
                Services.Evaluations.EtatQuestionnaireParent.Scanne when _cartoV2Courante.QuestionnaireLu
                    => "Feuille scannée et lue",
                Services.Evaluations.EtatQuestionnaireParent.Scanne
                    => "Feuille scannée — lecture des réponses à faire",
                Services.Evaluations.EtatQuestionnaireParent.Remis
                    => "Feuille remise au parent — en attente de retour",
                _   => "Feuille non encore remise"
            };

        /// <summary>
        /// Enregistre la feuille remplie : l'image est copiée dans le dossier patient, à côté de
        /// la fiche de séance, et l'état passe à « scannée ».
        ///
        /// PENDANT LA SÉANCE, RIEN N'EST AFFICHÉ DU RÉSULTAT — la famille est dans la pièce.
        /// Le message est un accusé de lecture, pas un résultat : il dit que la feuille est
        /// arrivée, rien de ce qu'elle contient.
        /// </summary>
        public void EnregistrerScanQuestionnaire(string sourceImagePath)
        {
            var dir = CurrentPatient?.DirectoryPath;
            if (string.IsNullOrEmpty(dir))
            {
                CartographieStatusMessage = "❌ Aucun patient sélectionné.";
                return;
            }

            try
            {
                var jour   = DateTime.Today;
                var destDir = Services.Evaluations.CartographieV2Service.GetDirectory(dir, jour.Year);
                System.IO.Directory.CreateDirectory(destDir);

                var ext  = System.IO.Path.GetExtension(sourceImagePath);
                var dest = System.IO.Path.Combine(destDir, $"{jour:yyyy-MM-dd}_questionnaire_scan{ext}");
                System.IO.File.Copy(sourceImagePath, dest, overwrite: true);

                _cartoV2Courante ??= new Services.Evaluations.CartographieV2 { Date = jour };
                _cartoV2Courante.ScanImagePath     = dest;
                _cartoV2Courante.EtatQuestionnaire = Services.Evaluations.EtatQuestionnaireParent.Scanne;

                if (!EcrireCartoV2(verser: false, out var err))
                {
                    CartographieStatusMessage = $"❌ {err}";
                    return;
                }

                OnPropertyChanged(nameof(CartographieEtatFeuille));
                OnPropertyChanged(nameof(PeutDepouiller));
                CartographieStatusMessage =
                    "✅ Feuille reçue et archivée.";
            }
            catch (Exception ex)
            {
                CartographieStatusMessage = $"❌ Impossible d'archiver la feuille : {ex.Message}";
            }
        }

        /// <summary>Éléments nécessaires au dépouillement : l'image, la tranche, les scores déjà saisis.</summary>
        public (string? imagePath, BandeAgeCarto? bande, IReadOnlyDictionary<string, string[]>? reponses)
            GetDepouillementContexte()
        {
            // La tranche vient de la fiche quand elle y est : c'est la version RÉELLEMENT
            // imprimée. L'âge courant n'est qu'un repli — un enfant qui passe de 9 à 10 ans
            // entre l'impression et le dépouillement ne doit pas faire changer de questionnaire.
            var bande = !string.IsNullOrEmpty(_cartoV2Courante?.BandeCode)
                ? _cartoV2Courante!.BandeCode switch
                {
                    "3-4"  => BandeAgeCarto.TroisQuatre,
                    "5-6"  => BandeAgeCarto.CinqSix,
                    "7-9"  => BandeAgeCarto.SeptNeuf,
                    "10-11" => BandeAgeCarto.DixOnze,
                    _      => (BandeAgeCarto?)null
                }
                : CartographieItemsV2.Bande(_confirmedAge);

            var reponses = _cartoV2Courante != null && _cartoV2Courante.ReponsesQuestionnaire.Count > 0
                ? _cartoV2Courante.ReponsesQuestionnaire
                : null;

            var imagePath = _cartoV2Courante?.ScanImagePath;
            if (string.IsNullOrEmpty(imagePath) || !System.IO.File.Exists(imagePath))
            {
                var dir = CurrentPatient?.DirectoryPath;
                if (!string.IsNullOrEmpty(dir))
                {
                    var jour = _cartoV2Courante?.Date ?? DateTime.Today;
                    var destDir = Services.Evaluations.CartographieV2Service.GetDirectory(dir, jour.Year);
                    if (System.IO.Directory.Exists(destDir))
                    {
                        var scanFiles = System.IO.Directory.GetFiles(destDir, $"{jour:yyyy-MM-dd}_questionnaire_scan*");
                        if (scanFiles.Length > 0)
                        {
                            imagePath = scanFiles[0];
                            if (_cartoV2Courante != null) _cartoV2Courante.ScanImagePath = imagePath;
                        }
                    }
                }
            }

            return (imagePath, bande, reponses);
        }

        /// <summary>
        /// Écrit les 5 scores dans la fiche de séance. C'est ce geste — et pas le scan — qui rend
        /// la cartographie complète : une feuille archivée mais non dépouillée n'apporte aucun score.
        /// </summary>
        public void EnregistrerScoresQuestionnaire(
            Dictionary<string, int> scores,
            Dictionary<string, string[]>? reponses = null,
            string? imageUtilisee = null,
            string? informateur = null,
            string? informateurNom = null)
        {
            _cartoV2Courante ??= new Services.Evaluations.CartographieV2 { Date = DateTime.Today };
            _cartoV2Courante.ScoresQuestionnaire = scores;
            if (reponses != null) _cartoV2Courante.ReponsesQuestionnaire = reponses;
            _cartoV2Courante.Informateur    = informateur;
            _cartoV2Courante.InformateurNom = informateurNom;
            _cartoV2Courante.EtatQuestionnaire   = Services.Evaluations.EtatQuestionnaireParent.Scanne;
            if (string.IsNullOrEmpty(_cartoV2Courante.ScanImagePath) && !string.IsNullOrEmpty(imageUtilisee))
                _cartoV2Courante.ScanImagePath = imageUtilisee;

            if (!EcrireCartoV2(verser: false, out var err))
            {
                CartographieStatusMessage = $"❌ {err}";
                return;
            }

            OnPropertyChanged(nameof(CartographieEtatFeuille));
            OnPropertyChanged(nameof(PeutDepouiller));
            LoadCartographieV2Bilans();

            var lus = scores.Count;
            CartographieStatusMessage =
                $"✅ Questionnaire dépouillé — {lus} axes cotés. La cartographie est complète.";
        }

        /// <summary>Vrai dès qu'une feuille a été scannée : le dépouillement devient possible.</summary>
        public bool PeutDepouiller
        {
            get
            {
                if (!string.IsNullOrEmpty(_cartoV2Courante?.ScanImagePath)) return true;
                var dir = CurrentPatient?.DirectoryPath;
                if (string.IsNullOrEmpty(dir)) return false;
                var jour = _cartoV2Courante?.Date ?? DateTime.Today;
                var destDir = Services.Evaluations.CartographieV2Service.GetDirectory(dir, jour.Year);
                return System.IO.Directory.Exists(destDir) &&
                       System.IO.Directory.GetFiles(destDir, $"{jour:yyyy-MM-dd}_questionnaire_scan*").Length > 0;
            }
        }

        // ── Séance 3 : Cartographie de l'environnement ────────────────────────
        // Construite à côté, comme la séance 2 : le bloc Évaluation V1 n'est pas touché, bien
        // qu'il contienne déjà une préparation et une évaluation ciblée. On branchera plus tard.

        private bool _isCartoEnvMode;
        public bool IsCartoEnvMode
        {
            get => _isCartoEnvMode;
            set => SetProperty(ref _isCartoEnvMode, value);
        }

        private int _cartoEnvStep = 1;
        /// <summary>
        /// Étape courante de la Cartographie de l'environnement &amp; évaluation ciblée (1: Questionnaire parents, 2: Orientation, 3: Évaluation ciblée, 4: Environnement médecin, 5: Feuille parents, 6: Synthèse).
        /// </summary>
        public int CartoEnvStep
        {
            get => _cartoEnvStep;
            set
            {
                if (SetProperty(ref _cartoEnvStep, value))
                {
                    OnPropertyChanged(nameof(IsCartoEnvStep1));
                    OnPropertyChanged(nameof(IsCartoEnvStep2));
                    OnPropertyChanged(nameof(IsCartoEnvStep3));
                    OnPropertyChanged(nameof(IsCartoEnvStep4));
                    OnPropertyChanged(nameof(IsCartoEnvStep5));
                    OnPropertyChanged(nameof(IsCartoEnvStep6));
                }
            }
        }

        public bool IsCartoEnvStep1 => CartoEnvStep == 1;
        public bool IsCartoEnvStep2 => CartoEnvStep == 2;
        public bool IsCartoEnvStep3 => CartoEnvStep == 3;
        public bool IsCartoEnvStep4 => CartoEnvStep == 4;
        public bool IsCartoEnvStep5 => CartoEnvStep == 5;
        public bool IsCartoEnvStep6 => CartoEnvStep == 6;

        private string _cartoEnvStatusMessage = "";
        public string CartoEnvStatusMessage
        {
            get => _cartoEnvStatusMessage;
            set => SetProperty(ref _cartoEnvStatusMessage, value);
        }

        /// <summary>« 22 questions — 4 feuilles » : ce que le parent va réellement recevoir.</summary>
        public string CartoEnvVolumeText =>
            $"{Models.Evaluations.CartographieEnvironnementV2.NbItemsParent} questions — "
            + $"{Models.Evaluations.CartographieEnvironnementV2.Feuilles.Length} feuilles";

        private readonly Services.Evaluations.SeanceEnvironnementService _seanceEnv = new();
        private Services.Evaluations.SeanceEnvironnement? _seanceEnvCourante;

        public OrientationDiagnostiqueViewModel Orientation { get; } = new();

        private bool _showOrientation;
        public bool ShowOrientation
        {
            get => _showOrientation;
            set => SetProperty(ref _showOrientation, value);
        }

        private void EnterCartoEnvMode()
        {
            Services.ScolariteRentreeService.DemanderSiNecessaire(CurrentPatient?.DirectoryPath);

            ResetWorkspaceModes();
            IsCartoEnvMode = true;
            ShowOrientation = false;
            ShowEvaluationCiblee = false;
            ShowCartoEnvMedecin = false;
            ShowSyntheseSeance3 = false;
            CartoEnvStatusMessage = "";
            CartoEnvStep = 1;

            // Reprise de la séance du jour si elle existe, ou de la plus récente
            _seanceEnvCourante = null;
            Orientation.Charger(null);
            EvaluationCiblee.Charger(null);
            CartoEnvMedecin.Charger(null);
            SyntheseSeance3.Charger(null);
            SeanceEnvCloturee = false;
            SeanceEnvClotureStatus = "";

            var dir = CurrentPatient?.DirectoryPath;
            if (string.IsNullOrEmpty(dir)) return;

            var fiche = _seanceEnv.LoadForDate(dir, DateTime.Today);
            if (fiche == null)
            {
                var toutes = _seanceEnv.LoadAll(dir);
                if (toutes.Count > 0)
                {
                    fiche = toutes.OrderByDescending(f => f.Date).FirstOrDefault();
                }
            }

            _seanceEnvCourante = fiche;
            Orientation.Charger(_seanceEnvCourante);
            EvaluationCiblee.Charger(_seanceEnvCourante);
            CartoEnvMedecin.Charger(_seanceEnvCourante);
            if (_seanceEnvCourante != null)
            {
                SyntheseSeance3.Charger(_seanceEnvCourante);
            }
            FeuilleEnvStatus = "";
            OnPropertyChanged(nameof(FeuilleEnvEtatText));
            OnPropertyChanged(nameof(SyntheseSeance3EtatText));
            SeanceEnvCloturee = _seanceEnvCourante?.EstCloturee == true;
            SeanceEnvClotureStatus = SeanceEnvCloturee
                ? "🔒 Séance clôturée — la fiche est en lecture seule."
                : "";
        }

        private void OuvrirOrientation()
        {
            Orientation.Status = "";
            CartoEnvStep = 2;
            // La vue par étapes (IsCartoEnvStepN) n'existe pas dans le XAML : c'est ce drapeau qui ouvre l'écran
            ShowOrientation = true;
        }

        // ── Évaluation ciblée (carte 3 de la séance 3) ────────────────────────

        public EvaluationCibleeV2ViewModel EvaluationCiblee { get; } = new();

        private bool _showEvaluationCiblee;
        public bool ShowEvaluationCiblee
        {
            get => _showEvaluationCiblee;
            set => SetProperty(ref _showEvaluationCiblee, value);
        }

        private void OuvrirEvaluationCiblee()
        {
            EvaluationCiblee.Status = "";
            CartoEnvStep = 3;
            ShowEvaluationCiblee = true;
        }

        /// <summary>
        /// Demande à Med les axes d'observation, dérivés de l'orientation TELLE QU'ELLE EST À
        /// L'ÉCRAN — pas de celle enregistrée. Le médecin vient souvent d'affiner ses hypothèses
        /// sans avoir cliqué Enregistrer, et lui construire des axes sur une version périmée serait
        /// le meilleur moyen de lui faire observer ce qu'il ne pense déjà plus.
        /// </summary>
        private async System.Threading.Tasks.Task SuggererAxesCiblesAsync()
        {
            if (CurrentPatient == null || _llmService == null)
            {
                EvaluationCiblee.Status = "❌ Aucun patient sélectionné, ou LLM indisponible.";
                return;
            }

            // On n'écrase jamais un travail en cours : les axes déjà cochés resteraient sans leurs
            // réponses si on les remplaçait.
            if (EvaluationCiblee.HasAxes)
            {
                EvaluationCiblee.Status =
                    "Des axes sont déjà en place — supprimez-les pour en faire construire d'autres.";
                return;
            }

            EvaluationCiblee.IsSuggesting = true;
            EvaluationCiblee.Status = "⏳ Lecture de l'orientation…";
            try
            {
                await PreparerModeleAsync("evaluation_ciblee", s => EvaluationCiblee.Status = s);

                var orientation = new Services.Evaluations.AxesCiblesSuggesterService.Orientation
                {
                    Hypotheses    = Orientation.Hypotheses.ToList(),
                    Differentiels = Orientation.Differentiels.ToList(),
                    AEliminer     = Orientation.AEliminer.ToList(),
                    Vigilance     = Orientation.Vigilance.ToList(),
                    Questions     = Orientation.Questions.ToList()
                };

                var svc = new Services.Evaluations.AxesCiblesSuggesterService(_llmService);
                var (ok, axes, err) = await svc.SuggestAsync(
                    _confirmedAge, _detectedMotif ?? "", orientation,
                    LireCartographieEnfantPourPrompt(),
                    onAxe:     a   => Dispatch(() => EvaluationCiblee.AjouterSuggestion(a)),
                    onProgres: msg => Dispatch(() => EvaluationCiblee.Status = msg));

                if (!ok || axes == null)
                {
                    EvaluationCiblee.Status = $"❌ {err}";
                    return;
                }

                EvaluationCiblee.Status = err == null
                    ? "✨ Axes construits — à affiner, puis à cocher pendant la séance."
                    : $"✨ Axes construits — {err}";
            }
            catch (Exception ex) { EvaluationCiblee.Status = $"❌ {ex.Message}"; }
            finally { EvaluationCiblee.IsSuggesting = false; }
        }

        // ── Cartographie de l'environnement, versant médecin (carte 4) ───────

        public CartographieEnvMedecinViewModel CartoEnvMedecin { get; } = new();

        private bool _showCartoEnvMedecin;
        public bool ShowCartoEnvMedecin
        {
            get => _showCartoEnvMedecin;
            set => SetProperty(ref _showCartoEnvMedecin, value);
        }

        private void OuvrirCartoEnvMedecin()
        {
            CartoEnvMedecin.Status = "";
            ShowCartoEnvMedecin = true;
        }

        private void EnregistrerCotationEnv()
        {
            var dir = CurrentPatient?.DirectoryPath;
            if (string.IsNullOrEmpty(dir))
            {
                CartoEnvMedecin.Status = "❌ Aucun patient sélectionné.";
                return;
            }

            var (ok, err) = SauverSeanceEnv(dir, cotationEnv: true);
            CartoEnvMedecin.Status = ok
                ? $"💾 Enregistré — {_seanceEnvCourante!.EtatCotationEnvLisible}."
                : $"❌ {err}";
        }

        // ── Terminer la séance 3 (carte 7) ───────────────────────────────────

        private bool _seanceEnvCloturee;
        public bool SeanceEnvCloturee
        {
            get => _seanceEnvCloturee;
            set => SetProperty(ref _seanceEnvCloturee, value);
        }

        private string _seanceEnvClotureStatus = "";
        public string SeanceEnvClotureStatus
        {
            get => _seanceEnvClotureStatus;
            set => SetProperty(ref _seanceEnvClotureStatus, value);
        }

        /// <summary>
        /// Enregistre TOUT, puis fige la séance. Irréversible — une séance indéfiniment
        /// modifiable ne serait plus le témoin d'un jour donné.
        ///
        /// L'enregistrement précède la clôture et non l'inverse : la garde d'écriture refuse une
        /// fiche déjà marquée close, et poser la date d'abord empêcherait d'enregistrer le travail
        /// qu'on est justement en train de clore.
        /// </summary>
        private void TerminerSeanceEnv()
        {
            var dir = CurrentPatient?.DirectoryPath;
            if (string.IsNullOrEmpty(dir))
            {
                SeanceEnvClotureStatus = "❌ Aucun patient sélectionné.";
                return;
            }

            if (_seanceEnvCourante?.EstCloturee == true)
            {
                SeanceEnvClotureStatus = "🔒 Cette séance est déjà clôturée.";
                return;
            }

            var (okSave, errSave) = SauverSeanceEnv(dir);
            if (!okSave)
            {
                SeanceEnvClotureStatus = $"❌ {errSave}";
                return;
            }

            // Le garde-fou porte sur ce qui vient d'être ÉCRIT, pas sur ce qui était affiché.
            var manquants = _seanceEnvCourante!.PartiesManquantes();

            var message = new System.Text.StringBuilder();
            message.AppendLine("Terminer la séance ?");
            message.AppendLine();
            if (manquants.Count > 0)
            {
                message.AppendLine("Ces parties ne sont pas complètes :");
                message.AppendLine();
                foreach (var x in manquants) message.AppendLine($"   •  {x}");
                message.AppendLine();
                message.AppendLine("Ce qui manque sera consigné tel quel — un retour partiel est une");
                message.AppendLine("information clinique, pas une erreur.");
                message.AppendLine();
            }
            else
            {
                message.AppendLine("Toutes les parties sont renseignées.");
                message.AppendLine();
            }
            message.Append("La fiche passera en lecture seule et ne pourra plus être modifiée.");

            var r = System.Windows.MessageBox.Show(
                message.ToString(), "Terminer la séance",
                System.Windows.MessageBoxButton.YesNo,
                manquants.Count > 0 ? System.Windows.MessageBoxImage.Warning
                                    : System.Windows.MessageBoxImage.Question);
            if (r != System.Windows.MessageBoxResult.Yes) return;

            _seanceEnvCourante!.DateCloture = DateTime.Now;
            var (okC, _, errC) = _seanceEnv.Save(dir, _seanceEnvCourante);
            if (!okC)
            {
                _seanceEnvCourante.DateCloture = null;   // la clôture n'a pas eu lieu
                SeanceEnvClotureStatus = $"❌ {errC}";
                return;
            }

            SeanceEnvCloturee = true;
            LoadSeanceEnvBilans();
            RefreshFriseStages();   // l'étape passe en « Clôturée » sur la frise

            SeanceEnvClotureStatus = manquants.Count == 0
                ? "🔒 Séance terminée et enregistrée — la fiche est en lecture seule."
                : $"🔒 Séance terminée — {manquants.Count} partie(s) restée(s) incomplète(s), consignée(s) comme telles.";
        }

        private void ReopenSeanceEnv()
        {
            if (_seanceEnvCourante == null) return;
            var dir = CurrentPatient?.DirectoryPath;
            if (string.IsNullOrEmpty(dir)) return;

            _seanceEnvCourante.DateCloture = null;
            _seanceEnv.Save(dir, _seanceEnvCourante);
            SeanceEnvCloturee = false;
            SeanceEnvClotureStatus = "🔓 Séance réouverte pour modifications.";
            LoadSeanceEnvBilans();
            RefreshFriseStages();
        }

        // ── Synthèse de la séance 3 (carte 6) ────────────────────────────────

        public SyntheseSeance3ViewModel SyntheseSeance3 { get; } = new();

        private bool _showSyntheseSeance3;
        public bool ShowSyntheseSeance3
        {
            get => _showSyntheseSeance3;
            set => SetProperty(ref _showSyntheseSeance3, value);
        }

        /// <summary>
        /// Ouvre la synthèse en RECONSTRUISANT la lecture depuis la fiche à l'instant.
        ///
        /// C'est le seul écran de la séance qui n'a pas d'état propre : tout ce qu'il montre est
        /// dérivé des quatre cartes précédentes. Le recharger à l'ouverture évite d'afficher une
        /// réunion périmée après un dépouillement ou une cotation faits entre-temps.
        /// </summary>
        private void OuvrirSyntheseSeance3()
        {
            var dir = CurrentPatient?.DirectoryPath;
            if (!string.IsNullOrEmpty(dir))
                _seanceEnvCourante ??= _seanceEnv.LoadForDate(dir, DateTime.Today);

            // Les deux moitiés telles qu'elles sont À L'ÉCRAN, et non telles qu'elles ont été
            // enregistrées : le médecin vient peut-être de coter sans cliquer Enregistrer.
            if (_seanceEnvCourante != null)
            {
                _seanceEnvCourante.CotationsEnv = CartoEnvMedecin.ToDictionary();
                _seanceEnvCourante.Axes         = EvaluationCiblee.ToList();
            }

            SyntheseSeance3.Charger(_seanceEnvCourante);
            SyntheseSeance3.Status = "";
            ShowSyntheseSeance3 = true;
        }

        private async System.Threading.Tasks.Task RedigerSyntheseSeance3Async()
        {
            if (CurrentPatient == null || _llmService == null)
            {
                SyntheseSeance3.Status = "❌ Aucun patient sélectionné, ou LLM indisponible.";
                return;
            }

            SyntheseSeance3.IsRedaction = true;
            SyntheseSeance3.Status = "⏳ Lecture des deux blocs…";
            try
            {
                await PreparerModeleAsync("seance3_synthese", s => SyntheseSeance3.Status = s);

                var entree = new Services.Evaluations.SyntheseSeance3Service.Entree
                {
                    PatientNom     = PatientDisplayName,
                    Age            = _confirmedAge,
                    Environnement  = SyntheseSeance3.Feuilles.ToList(),
                    Axes           = SyntheseSeance3.Axes.ToList(),
                    FiabiliteEnv   = SyntheseSeance3.FiabiliteEnv.Selection,
                    FiabiliteAxes  = SyntheseSeance3.FiabiliteAxes.Selection,
                    Informateur    = _seanceEnvCourante?.InformateurEnv,
                    InformateurNom = _seanceEnvCourante?.InformateurEnvNom
                };

                var svc = new Services.Evaluations.SyntheseSeance3Service(_llmService);
                var (ok, texte, err) = await svc.RedigerAsync(
                    entree, msg => Dispatch(() => SyntheseSeance3.Status = msg));

                if (!ok || texte == null)
                {
                    SyntheseSeance3.Status = $"❌ {err}";
                    return;
                }

                SyntheseSeance3.Texte = texte;
                SyntheseSeance3.Status = "✨ Synthèse rédigée — relisez-la, elle est modifiable avant d'être enregistrée.";
            }
            catch (Exception ex) { SyntheseSeance3.Status = $"❌ {ex.Message}"; }
            finally { SyntheseSeance3.IsRedaction = false; }
        }

        private void EnregistrerSyntheseSeance3()
        {
            var dir = CurrentPatient?.DirectoryPath;
            if (string.IsNullOrEmpty(dir))
            {
                SyntheseSeance3.Status = "❌ Aucun patient sélectionné.";
                return;
            }

            _seanceEnvCourante ??= new Services.Evaluations.SeanceEnvironnement { Date = DateTime.Today };
            _seanceEnvCourante.FiabiliteEnv  = SyntheseSeance3.FiabiliteEnv.Selection;
            _seanceEnvCourante.FiabiliteAxes = SyntheseSeance3.FiabiliteAxes.Selection;
            _seanceEnvCourante.SyntheseTexte = SyntheseSeance3.Texte;
            _seanceEnvCourante.SyntheseDate  = DateTime.Now;

            var (ok, err) = SauverSeanceEnv(dir);
            SyntheseSeance3.Status = ok
                ? "💾 Synthèse enregistrée dans la fiche de la séance."
                : $"❌ {err}";

            OnPropertyChanged(nameof(SyntheseSeance3EtatText));
        }

        public string SyntheseSeance3EtatText =>
            _seanceEnvCourante?.EtatSyntheseLisible ?? "synthèse non rédigée";

        // ── Feuille parents : scan et dépouillement (carte 5) ────────────────

        private string _feuilleEnvStatus = "";
        public string FeuilleEnvStatus
        {
            get => _feuilleEnvStatus;
            set => SetProperty(ref _feuilleEnvStatus, value);
        }

        public string FeuilleEnvEtatText =>
            _seanceEnvCourante?.EtatFeuilleParentLisible ?? "feuille parents non revenue";

        /// <summary>
        /// Archive la feuille scannée à côté de la fiche de séance. On retient le CHEMIN dans la
        /// fiche : sans lui, « reprendre le dépouillement » n'aurait aucune image à montrer, et
        /// vérifier une lecture deviendrait impossible.
        /// </summary>
        public void EnregistrerScanFeuilleEnv(string scanPath)
        {
            var dir = CurrentPatient?.DirectoryPath;
            if (string.IsNullOrEmpty(dir))
            {
                FeuilleEnvStatus = "❌ Aucun patient sélectionné.";
                return;
            }

            _seanceEnvCourante ??= new Services.Evaluations.SeanceEnvironnement { Date = DateTime.Today };
            _seanceEnvCourante.ScanEnvImage = scanPath;

            var (ok, err) = SauverSeanceEnv(dir);
            FeuilleEnvStatus = ok
                ? "📄 Feuille archivée — dépouillez-la quand vous voulez, la séance peut se terminer."
                : $"❌ {err}";

            OnPropertyChanged(nameof(FeuilleEnvEtatText));
        }

        /// <summary>
        /// Ouvre le dépouillement de la feuille parents, sur une image donnée ou sur celle que la
        /// fiche a retenue. Rien n'est enregistré sans que le médecin ait vérifié : c'est la
        /// contrepartie de la règle « rien ne s'affiche pendant la séance ».
        /// </summary>
        public void OuvrirDepouillementEnv(string? imagePath = null)
        {
            var dir = CurrentPatient?.DirectoryPath;
            if (string.IsNullOrEmpty(dir))
            {
                FeuilleEnvStatus = "❌ Aucun patient sélectionné.";
                return;
            }

            var utilisee = imagePath ?? _seanceEnvCourante?.ScanEnvImage;

            var dlg = new MedCompanion.Dialogs.EnvSaisieDialog(
                utilisee,
                _seanceEnvCourante?.ReponsesParent,
                _seanceEnvCourante?.InformateurEnv,
                _seanceEnvCourante?.InformateurEnvNom);

            if (dlg.ShowDialog() != true) return;

            _seanceEnvCourante ??= new Services.Evaluations.SeanceEnvironnement { Date = DateTime.Today };
            _seanceEnvCourante.ReponsesParent     = dlg.Reponses;
            _seanceEnvCourante.InformateurEnv     = dlg.Informateur;
            _seanceEnvCourante.InformateurEnvNom  = dlg.InformateurNom;
            _seanceEnvCourante.ReponsesParentDate = DateTime.Now;

            // La feuille réellement dépouillée est retenue : un dépouillement lancé depuis le
            // dossier bleu porte sur un fichier que la fiche ne connaissait pas encore.
            if (utilisee != null) _seanceEnvCourante.ScanEnvImage = utilisee;

            var (ok, err) = SauverSeanceEnv(dir);
            FeuilleEnvStatus = ok
                ? $"💾 {_seanceEnvCourante.EtatFeuilleParentLisible}."
                : $"❌ {err}";

            OnPropertyChanged(nameof(FeuilleEnvEtatText));
        }

        private void EnregistrerEvaluationCiblee()
        {
            var dir = CurrentPatient?.DirectoryPath;
            if (string.IsNullOrEmpty(dir))
            {
                EvaluationCiblee.Status = "❌ Aucun patient sélectionné.";
                return;
            }

            var (ok, err) = SauverSeanceEnv(dir, evaluation: true);
            EvaluationCiblee.Status = ok
                ? $"💾 Évaluation enregistrée — {_seanceEnvCourante!.EtatEvaluationLisible}."
                : $"❌ {err}";
        }

        /// <summary>
        /// Demande à Med une proposition d'orientation, à partir du dossier bleu : synthèse,
        /// dernière note, synthèses des bilans, et la cartographie de l'enfant avec ses fiabilités.
        /// </summary>
        private async System.Threading.Tasks.Task SuggererOrientationAsync()
        {
            if (CurrentPatient == null || _llmService == null)
            {
                Orientation.Status = "❌ Aucun patient sélectionné, ou LLM indisponible.";
                return;
            }

            Orientation.IsSuggesting = true;
            Orientation.Status = "⏳ Lecture du dossier…";
            try
            {
                await PreparerModeleAsync("orientation_diagnostique", s => Orientation.Status = s);

                var svc = new Services.Evaluations.PreparationSuggesterService(_llmService);

                // Les rubriques arrivent une par une : chaque bloc se remplit dès qu'il est prêt,
                // au lieu que l'écran reste figé jusqu'à la dernière. L'état courant part avec la
                // demande — ce que le médecin a déjà écrit n'est ni régénéré ni ignoré, il nourrit
                // les rubriques suivantes.
                var (ok, sug, err) = await svc.SuggestAsync(
                    PatientDisplayName, _confirmedAge, _detectedMotif ?? "",
                    LireSyntheseDossier(), LireDerniereNote(),
                    LireSynthesesBilans(), LireCartographieEnfantPourPrompt(),
                    dejaPosees: Orientation.EtatCourant(),
                    onRubrique: (cle, items) => Dispatch(() => Orientation.Poser(cle, items)),
                    onProgres:  msg          => Dispatch(() => Orientation.Status = msg));

                if (!ok || sug == null)
                {
                    Orientation.Status = $"❌ {err}";
                    return;
                }

                Orientation.Status = sug.Echecs.Count == 0
                    ? "✨ Proposition posée — à affiner : modifiez, supprimez, ajoutez."
                    : $"✨ Proposition posée — {string.Join(", ", sug.Echecs)} n'a pas abouti, à renseigner à la main.";
            }
            catch (Exception ex) { Orientation.Status = $"❌ {ex.Message}"; }
            finally { Orientation.IsSuggesting = false; }
        }

        private string LireSyntheseDossier()
        {
            try
            {
                var dir = CurrentPatient?.DirectoryPath;
                if (string.IsNullOrEmpty(dir)) return "";
                var sd = System.IO.Path.Combine(dir, "synthese");
                if (!System.IO.Directory.Exists(sd)) return "";
                var f = System.IO.Directory.GetFiles(sd, "*.md").FirstOrDefault();
                return f == null ? "" : System.IO.File.ReadAllText(f, System.Text.Encoding.UTF8);
            }
            catch { return ""; }
        }

        private string LireDerniereNote()
        {
            try
            {
                var dir = CurrentPatient?.DirectoryPath;
                if (string.IsNullOrEmpty(dir)) return "";
                var nd = System.IO.Path.Combine(dir, DateTime.Now.Year.ToString(), "notes");
                if (!System.IO.Directory.Exists(nd)) return "";
                var f = System.IO.Directory.GetFiles(nd, "*.md")
                    .Where(p => !System.IO.Path.GetFileName(p).Contains("signal"))
                    .OrderByDescending(p => p).FirstOrDefault();
                return f == null ? "" : System.IO.File.ReadAllText(f, System.Text.Encoding.UTF8);
            }
            catch { return ""; }
        }

        /// <summary>
        /// Les bilans du dossier — leur SYNTHÈSE seulement, jamais le rapport entier : c'est ce
        /// que le médecin lit lui-même quand il prépare, et un rapport complet noierait le reste.
        /// </summary>
        private string LireSynthesesBilans()
        {
            try
            {
                var dir = CurrentPatient?.DirectoryPath;
                if (string.IsNullOrEmpty(dir)) return "";
                var sd = System.IO.Path.Combine(dir, DateTime.Now.Year.ToString(),
                                                "documents", "syntheses_documents");
                if (!System.IO.Directory.Exists(sd)) return "";

                var sb = new StringBuilder();
                foreach (var f in System.IO.Directory.GetFiles(sd, "*.md").OrderBy(p => p))
                {
                    sb.AppendLine($"— {System.IO.Path.GetFileNameWithoutExtension(f)}");
                    sb.AppendLine(System.IO.File.ReadAllText(f, System.Text.Encoding.UTF8).Trim());
                    sb.AppendLine();
                }
                return sb.ToString();
            }
            catch { return ""; }
        }

        /// <summary>
        /// La cartographie de l'enfant la plus récente, AVEC ses fiabilités déclarées : c'est la
        /// source la plus fraîche du dossier, mais sa portée dépend de ce que le médecin a jugé
        /// de ses deux moitiés.
        /// </summary>
        private string LireCartographieEnfantPourPrompt()
        {
            try
            {
                var dir = CurrentPatient?.DirectoryPath;
                if (string.IsNullOrEmpty(dir)) return "";
                var fiche = _cartoV2.LoadAll(dir).FirstOrDefault(c => c.VerseeAuDossier);
                if (fiche == null) return "";

                var sb = new StringBuilder();
                sb.AppendLine($"Cartographie du {fiche.Date:dd/MM/yyyy} — {fiche.EtatLisible}");
                sb.AppendLine($"Rempli par : {fiche.InformateurLisible}");
                sb.AppendLine($"FIABILITÉ questionnaire parent : "
                    + Models.Evaluations.FiabiliteCartographie.LabelDe(fiche.FiabiliteQuestionnaire));
                sb.AppendLine($"FIABILITÉ profils observés : "
                    + Models.Evaluations.FiabiliteCartographie.LabelDe(fiche.FiabiliteObservation));
                sb.AppendLine();

                foreach (var axe in Models.Evaluations.CartographieItemsV2.AxeKeys)
                    if (fiche.ScoresQuestionnaire.TryGetValue(axe, out var sc))
                        sb.AppendLine($"{Models.Evaluations.CartographieItemsV2.AxeLabel(axe)} : {sc}/6");

                foreach (var profil in Models.Evaluations.ProfilsObservesV2.Profils)
                    foreach (var ax in profil.Axes)
                        if (fiche.Axes.TryGetValue($"{profil.Key}.{ax.Key}", out var v) && v > 0)
                            sb.AppendLine($"{profil.Label} · {ax.Label} : {v}/5");

                if (!string.IsNullOrWhiteSpace(fiche.SyntheseTexte))
                {
                    sb.AppendLine();
                    sb.AppendLine("Synthèse de la cartographie :");
                    sb.AppendLine(fiche.SyntheseTexte.Trim());
                }
                return sb.ToString();
            }
            catch { return ""; }
        }

        private void EnregistrerOrientation()
        {
            var dir = CurrentPatient?.DirectoryPath;
            if (string.IsNullOrEmpty(dir))
            {
                Orientation.Status = "❌ Aucun patient sélectionné.";
                return;
            }

            var (ok, err) = SauverSeanceEnv(dir, orientation: true);
            Orientation.Status = ok
                ? $"💾 Orientation enregistrée — {_seanceEnvCourante!.NbOrientation} éléments."
                : $"❌ {err}";
        }

        /// <summary>
        /// Écrit la fiche de séance 3 depuis les DEUX écrans, quel que soit le bouton cliqué.
        ///
        /// La séance a une seule fiche pour deux rubriques éditées dans deux écrans. Si chaque
        /// bouton n'écrivait que sa moitié, enregistrer l'orientation après avoir coché des
        /// constats réécrirait la fiche avec les axes tels qu'ils étaient au dernier enregistrement
        /// de l'évaluation — donc effacerait les coches, sans rien dire.
        ///
        /// <paramref name="orientation"/> et <paramref name="evaluation"/> ne disent pas QUOI
        /// écrire — tout est écrit — mais quelle date d'étape horodater.
        /// </summary>
        private (bool ok, string? err) SauverSeanceEnv(string dir, bool orientation = false,
                                                      bool evaluation = false, bool cotationEnv = false)
        {
            _seanceEnvCourante ??= new Services.Evaluations.SeanceEnvironnement { Date = DateTime.Today };
            _seanceEnvCourante.PatientNom = PatientDisplayName;
            _seanceEnvCourante.Age        = _confirmedAge;

            _seanceEnvCourante.HypothesesPrincipales = Orientation.Hypotheses.ToList();
            _seanceEnvCourante.Differentiels         = Orientation.Differentiels.ToList();
            _seanceEnvCourante.AEliminer             = Orientation.AEliminer.ToList();
            _seanceEnvCourante.PointsVigilance       = Orientation.Vigilance.ToList();
            _seanceEnvCourante.QuestionsCliniques    = Orientation.Questions.ToList();
            _seanceEnvCourante.Axes                  = EvaluationCiblee.ToList();
            _seanceEnvCourante.CotationsEnv          = CartoEnvMedecin.ToDictionary();

            // La synthèse n'est reprise de l'écran que s'il en porte une. Sans cette garde,
            // enregistrer depuis une autre carte — l'orientation, une cotation — effacerait une
            // synthèse déjà rédigée, simplement parce que l'écran de synthèse n'a pas été ouvert.
            if (SyntheseSeance3.HasTexte)
            {
                _seanceEnvCourante.SyntheseTexte = SyntheseSeance3.Texte;
                _seanceEnvCourante.SyntheseDate ??= DateTime.Now;
            }
            if (SyntheseSeance3.FiabiliteEnv.Selection  != null) _seanceEnvCourante.FiabiliteEnv  = SyntheseSeance3.FiabiliteEnv.Selection;
            if (SyntheseSeance3.FiabiliteAxes.Selection != null) _seanceEnvCourante.FiabiliteAxes = SyntheseSeance3.FiabiliteAxes.Selection;

            if (orientation) _seanceEnvCourante.OrientationDate = DateTime.Now;
            if (evaluation)  _seanceEnvCourante.EvaluationDate  = DateTime.Now;
            if (cotationEnv) _seanceEnvCourante.CotationEnvDate = DateTime.Now;

            var (ok, _, err) = _seanceEnv.Save(dir, _seanceEnvCourante);

            // Le dossier bleu suit CHAQUE enregistrement, sans attendre la fin de la séance :
            // c'est l'état porté par la carte qui dit où en est le travail, pas le moment où elle
            // apparaît. Règle posée à la séance 2, et qui vaut ici pour les mêmes raisons.
            if (ok) LoadSeanceEnvBilans();

            return (ok, err);
        }

        /// <summary>
        /// Génère la feuille environnement — les 22 items destinés au parent seulement. Les 14
        /// autres seront cotés par le médecin depuis l'entretien.
        ///
        /// Feuille VIERGE : générée en temporaire, pas versée au dossier. C'est le scan de la
        /// feuille remplie qui sera archivé.
        /// </summary>
        private async System.Threading.Tasks.Task PrintQuestionnaireEnvAsync()
        {
            if (CurrentPatient == null)
            {
                CartoEnvStatusMessage = "❌ Aucun patient sélectionné.";
                return;
            }

            var meta = _patientIndex?.GetMetadata(CurrentPatient.Id);
            if (meta == null)
            {
                CartoEnvStatusMessage = "❌ Métadonnées patient introuvables.";
                return;
            }

            var svc = new Services.Evaluations.QuestionnaireEnvironnementService();
            if (!svc.TemplateExists)
            {
                CartoEnvStatusMessage = "❌ Template absent (Resources/Formulaires/questionnaire_environnement.html).";
                return;
            }

            CartoEnvStatusMessage = "⏳ Génération du questionnaire…";

            var outputDir = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(), "MedCompanion", "questionnaires");

            var (ok, pdfPath, error) = await svc.GenerateAsync(meta, _confirmedAge, outputDir);

            if (ok && !string.IsNullOrEmpty(pdfPath))
            {
                CartoEnvStatusMessage = "✅ Questionnaire environnement généré — à imprimer et remettre au parent.";
                try
                {
                    System.Diagnostics.Process.Start(
                        new System.Diagnostics.ProcessStartInfo(pdfPath) { UseShellExecute = true });
                }
                catch { /* ouverture best-effort */ }
            }
            else
            {
                CartoEnvStatusMessage = $"❌ {error}";
            }
        }

        // ── Carte 4 : synthèse de la cartographie ─────────────────────────────

        public CartographieSyntheseViewModel SyntheseCarto { get; } = new();

        private bool _showSyntheseCarto;
        public bool ShowSyntheseCarto
        {
            get => _showSyntheseCarto;
            set => SetProperty(ref _showSyntheseCarto, value);
        }

        private void OuvrirSyntheseCarto()
        {
            SyntheseCarto.Charger(_cartoV2Courante);
            ShowSyntheseCarto = true;
        }

        /// <summary>
        /// Produit la synthèse de la cartographie. Elle PRÉSENTE et QUALIFIE les deux moitiés ;
        /// elle ne conclut pas — le diagnostic appartient aux étapes suivantes, et deux endroits
        /// où s'écrirait la même conclusion finiraient par diverger.
        /// </summary>
        private async System.Threading.Tasks.Task GenererSyntheseCartoAsync()
        {
            if (_cartoV2Courante == null || _llmService == null)
            {
                SyntheseCarto.Status = "❌ Aucune cartographie enregistrée, ou LLM indisponible.";
                return;
            }

            SyntheseCarto.IsGenerating = true;
            SyntheseCarto.Status = "⏳ Rédaction de la synthèse…";
            try
            {
                // Bascule sur le modèle affecté à cette étape, comme les autres étapes de
                // raisonnement du parcours.
                await PreparerModeleAsync("cartographie_synthese", s => SyntheseCarto.Status = s);

                var (ok, texte, err) = await _llmService.GenerateTextAsync(
                    ConstruirePromptSyntheseCarto(_cartoV2Courante), maxTokens: 1200);

                if (!ok || string.IsNullOrWhiteSpace(texte))
                {
                    SyntheseCarto.Status = $"❌ {err ?? "réponse vide"}";
                    return;
                }

                SyntheseCarto.Texte  = texte.Trim();
                SyntheseCarto.Status = "✅ Synthèse rédigée — relisez-la et corrigez avant d'enregistrer.";
            }
            catch (Exception ex)
            {
                SyntheseCarto.Status = $"❌ {ex.Message}";
            }
            finally { SyntheseCarto.IsGenerating = false; }
        }

        private string ConstruirePromptSyntheseCarto(Services.Evaluations.CartographieV2 c)
        {
            var fq = Models.Evaluations.FiabiliteCartographie.Par(SyntheseCarto.Questionnaire.Selection);
            var fo = Models.Evaluations.FiabiliteCartographie.Par(SyntheseCarto.Observation.Selection);

            var sb = new StringBuilder();
            sb.AppendLine("Tu es pédopsychiatre. Voici la cartographie d'un enfant, en deux moitiés recueillies séparément.");
            sb.AppendLine();
            sb.AppendLine($"ENFANT : {c.Age} ans — questionnaire version {c.BandeCode} ans.");
            sb.AppendLine();

            sb.AppendLine("── MOITIÉ PARENT — questionnaire rempli en salle d'attente ──");
            sb.AppendLine($"Rempli par : {c.InformateurLisible}");
            sb.AppendLine($"Fiabilité déclarée par le médecin : {fq?.Label ?? "non renseignée"}"
                        + (fq?.Poids is double pq ? $" (poids {pq:0.00})" : " — À ÉCARTER du raisonnement"));
            sb.AppendLine();
            foreach (var axe in Models.Evaluations.CartographieItemsV2.AxeKeys)
            {
                if (!c.ScoresQuestionnaire.TryGetValue(axe, out var score)) continue;
                var niveau = Models.Evaluations.CartographieItemsV2.NiveauPourScore(score);
                sb.AppendLine($"{Models.Evaluations.CartographieItemsV2.AxeLabel(axe)} : {score}/6 — {Models.Evaluations.CartographieContent.NiveauLabel(niveau)}");

                // Ce qui ACCROCHE, pas seulement combien : un 4/6 ne dit pas la même chose
                // selon les items manqués. C'est toute la raison d'être des 6 dimensions stables.
                var enonces = Models.Evaluations.CartographieItemsV2.Items(axe, ParseBande(c.BandeCode));
                if (c.ReponsesQuestionnaire.TryGetValue(axe, out var reps))
                {
                    for (int i = 0; i < enonces.Count && i < reps.Length; i++)
                    {
                        if (reps[i] == "non")  sb.AppendLine($"   NON — {enonces[i]}");
                        if (reps[i] != "oui" && reps[i] != "non") sb.AppendLine($"   SANS RÉPONSE — {enonces[i]}");
                    }
                }
            }

            sb.AppendLine();
            sb.AppendLine("── MOITIÉ MÉDECIN — profils observés pendant la séance ──");
            sb.AppendLine($"Fiabilité déclarée par le médecin : {fo?.Label ?? "non renseignée"}"
                        + (fo?.Poids is double po ? $" (poids {po:0.00})" : " — À ÉCARTER du raisonnement"));
            sb.AppendLine();
            foreach (var profil in Models.Evaluations.ProfilsObservesV2.Profils)
            {
                var lignes = profil.Axes
                    .Select(ax => (ax, val: c.Axes.TryGetValue($"{profil.Key}.{ax.Key}", out var v) ? v : 0))
                    .Where(t => t.val > 0).ToList();
                if (lignes.Count == 0) continue;

                var nature = profil.Nature == Models.Evaluations.ProfilNature.Portrait
                    ? "portrait — aucun pôle n'est meilleur que l'autre"
                    : "compétence — 5 est le bon côté";
                sb.AppendLine($"{profil.Label} ({nature}) :");
                foreach (var (ax, val) in lignes)
                    sb.AppendLine($"   {ax.Label} : {val}/5 — {(val >= 3 ? ax.Pole5 : ax.Pole1)}");
            }

            sb.AppendLine();
            sb.AppendLine("── CE QUE TU DOIS ÉCRIRE ──");
            sb.AppendLine("Une synthèse de 15 à 25 lignes, en français, ton clinique sobre, qui :");
            sb.AppendLine("1. décrit ce que chaque moitié montre, sans les mélanger ;");
            sb.AppendLine("2. signale où elles CONVERGENT et où elles DIVERGENT — la divergence est le matériau le plus utile ;");
            sb.AppendLine("3. tient compte des fiabilités déclarées : ce qui vient d'une source peu fiable se dit avec réserve, et une source à écarter n'est pas utilisée ;");
            sb.AppendLine("4. nomme ce qui reste à explorer.");
            sb.AppendLine();
            sb.AppendLine("INTERDITS ABSOLUS :");
            sb.AppendLine("- ne pose AUCUN diagnostic, même sous forme d'hypothèse nommée ;");
            sb.AppendLine("- ne recommande AUCUN bilan ni orientation ;");
            sb.AppendLine("- n'invente rien qui ne soit pas dans les données ci-dessus ;");
            sb.AppendLine("- ne recalcule aucun score : les chiffres donnés sont définitifs.");
            sb.AppendLine();
            sb.AppendLine("Cette synthèse sera ensuite croisée avec l'interrogatoire et les bilans par une autre étape.");
            sb.AppendLine("Ton rôle ici est de PRÉSENTER et QUALIFIER, pas de conclure.");
            sb.AppendLine("Écris le texte seul, sans titre ni préambule.");
            return sb.ToString();
        }

        private static Models.Evaluations.BandeAgeCarto ParseBande(string? code) => code switch
        {
            "3-4"  => Models.Evaluations.BandeAgeCarto.TroisQuatre,
            "5-6"  => Models.Evaluations.BandeAgeCarto.CinqSix,
            "7-9"  => Models.Evaluations.BandeAgeCarto.SeptNeuf,
            _      => Models.Evaluations.BandeAgeCarto.DixOnze
        };

        private void EnregistrerSyntheseCarto()
        {
            if (_cartoV2Courante == null) return;

            _cartoV2Courante.FiabiliteQuestionnaire = SyntheseCarto.Questionnaire.Selection;
            _cartoV2Courante.FiabiliteObservation   = SyntheseCarto.Observation.Selection;
            _cartoV2Courante.SyntheseTexte          = SyntheseCarto.Texte;
            _cartoV2Courante.SyntheseDate           = DateTime.Now;

            if (!EcrireCartoV2(verser: true, out var err))
            {
                SyntheseCarto.Status = $"❌ {err}";
                return;
            }
            SyntheseCarto.Status = "💾 Synthèse enregistrée — visible dans l'onglet BILANS.";
        }

        /// <summary>
        /// Purge tout ce qui appartient à la séance de cartographie du patient précédent, et
        /// recharge les cartes du nouveau. Appelé depuis le setter de <see cref="CurrentPatient"/>,
        /// donc toujours APRÈS que le patient courant a changé — l'ordre compte, une purge faite
        /// avant rechargerait l'ancien dossier.
        /// </summary>
        private void ResetCartographieV2ForPatientChange()
        {
            _cartoV2Courante = null;
            CartoV2Versee    = false;
            CartoV2Cloturee  = false;
            ProfilsObserves.Reset();
            ProfilsStatusMessage      = "";
            CartographieStatusMessage = "";
            // Le bloc se referme : rester ouvert sur un enfant en affichant l'écran d'un autre
            // est précisément le risque qu'on veut supprimer.
            ShowProfilsObserves = false;
            ShowSyntheseCarto   = false;
            IsCartographieMode  = false;
            LoadCartographieV2Bilans();
        }

        /// <summary>
        /// Supprime une cartographie du dossier, après confirmation. Si c'est celle de la séance
        /// en cours, l'écran des profils est remis à zéro : laisser des cotations à l'écran dont
        /// le fichier vient d'être supprimé donnerait à croire qu'elles sont encore enregistrées.
        /// </summary>
        private void DeleteCartographieV2(CartographieV2CardViewModel card)
        {
            var r = System.Windows.MessageBox.Show(
                $"Supprimer définitivement cette cartographie ?\n\n{card.TitreCard}\n\nCette action est irréversible.",
                "Supprimer la cartographie",
                System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Warning);
            if (r != System.Windows.MessageBoxResult.Yes) return;

            if (!_cartoV2.Delete(card.FilePath))
            {
                System.Windows.MessageBox.Show(
                    "Le fichier n'a pas pu être supprimé.",
                    "Erreur", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
                return;
            }

            if (_cartoV2Courante != null
                && string.Equals(_cartoV2Courante.FilePath, card.FilePath, StringComparison.OrdinalIgnoreCase))
            {
                _cartoV2Courante = null;
                CartoV2Versee    = false;
                ProfilsObserves.Reset();
                ProfilsStatusMessage = "Cartographie supprimée — l'écran a été remis à zéro.";
            }

            LoadCartographieV2Bilans();
        }

        // ── Séance 3 dans le dossier bleu ────────────────────────────────────
        //
        // Trois entrées, et non une : la cartographie de l'environnement et l'évaluation ciblée
        // sont deux cartes distinctes de l'onglet BILANS, la synthèse est un bloc de l'onglet
        // SYNTHÈSE. Les fondre laisserait croire qu'un même regard les a produites — alors que
        // l'une repose pour moitié sur une feuille de salle d'attente et l'autre sur ce que le
        // médecin a vu de ses yeux, et qu'elles portent chacune leur fiabilité.

        public ObservableCollection<SeanceEnvCardViewModel>        SeanceEnvBilans      { get; } = new();
        public ObservableCollection<EvaluationCibleeCardViewModel> EvaluationCibleeBilans { get; } = new();
        public ObservableCollection<SeanceEnvSyntheseBlocViewModel> SeanceEnvSyntheseBlocs { get; } = new();

        public bool HasSeanceEnvBilans        => SeanceEnvBilans.Count > 0;
        public bool HasEvaluationCibleeBilans => EvaluationCibleeBilans.Count > 0;
        public bool HasSeanceEnvSyntheseBlocs => SeanceEnvSyntheseBlocs.Count > 0;

        private void LoadCartographieV2Bilans()
        {
            CartographieV2Bilans.Clear();
            CartographieSyntheseBlocs.Clear();
            var dir = CurrentPatient?.DirectoryPath;
            if (!string.IsNullOrEmpty(dir))
            {
                foreach (var c in _cartoV2.LoadAll(dir).Where(c => c.VerseeAuDossier))
                {
                    CartographieV2Bilans.Add(new CartographieV2CardViewModel(c));
                    if (!string.IsNullOrWhiteSpace(c.SyntheseTexte))
                        CartographieSyntheseBlocs.Add(new CartographieSyntheseBlocViewModel(c));
                }
            }
            OnPropertyChanged(nameof(HasCartographieV2Bilans));
            OnPropertyChanged(nameof(HasCartographieSyntheseBlocs));

            LoadSeanceEnvBilans();
            RefreshFriseStages();
        }

        /// <summary>
        /// Verse au dossier ce que la 3ᵉ séance a produit. Chaque partie apparaît DÈS QU'ELLE
        /// EXISTE, sans attendre que la séance soit terminée — la carte porte son propre état
        /// d'avancement, c'est lui qui dit où en est le travail, pas sa présence ou son absence.
        /// </summary>
        private void LoadSeanceEnvBilans()
        {
            SeanceEnvBilans.Clear();
            EvaluationCibleeBilans.Clear();
            SeanceEnvSyntheseBlocs.Clear();

            var dir = CurrentPatient?.DirectoryPath;
            if (!string.IsNullOrEmpty(dir))
            {
                foreach (var s in _seanceEnv.LoadAll(dir))
                {
                    if (s.HasReponsesParent || s.HasCotationEnv) SeanceEnvBilans.Add(new SeanceEnvCardViewModel(s));
                    if (s.HasEvaluation)  EvaluationCibleeBilans.Add(new EvaluationCibleeCardViewModel(s));
                    if (s.HasSynthese)    SeanceEnvSyntheseBlocs.Add(new SeanceEnvSyntheseBlocViewModel(s));
                }
            }

            OnPropertyChanged(nameof(HasSeanceEnvBilans));
            OnPropertyChanged(nameof(HasEvaluationCibleeBilans));
            OnPropertyChanged(nameof(HasSeanceEnvSyntheseBlocs));
        }

        /// <summary>
        /// Génère le PDF du questionnaire parent pour la tranche d'âge de l'enfant, et l'ouvre
        /// pour impression. Feuille VIERGE → générée en temporaire, pas versée au dossier : c'est
        /// le scan de la feuille REMPLIE qui sera archivé.
        /// </summary>
        private async System.Threading.Tasks.Task PrintQuestionnaireCartographieAsync()
        {
            if (CurrentPatient == null)
            {
                CartographieStatusMessage = "❌ Aucun patient sélectionné.";
                return;
            }

            var meta = _patientIndex?.GetMetadata(CurrentPatient.Id);
            if (meta == null)
            {
                CartographieStatusMessage = "❌ Métadonnées patient introuvables.";
                return;
            }

            var svc = new Services.Evaluations.QuestionnaireCartographieService();
            if (!svc.TemplateExists)
            {
                CartographieStatusMessage = "❌ Template absent (Resources/Formulaires/questionnaire_cartographie.html).";
                return;
            }

            CartographieStatusMessage = "⏳ Génération du questionnaire…";

            var outputDir = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(), "MedCompanion", "questionnaires");

            var (ok, pdfPath, error) = await svc.GenerateAsync(meta, _confirmedAge, outputDir);

            if (ok && !string.IsNullOrEmpty(pdfPath))
            {
                // Imprimer, dans ce flux, c'est pour remettre : l'état passe donc à « remise »
                // sans clic supplémentaire — et reste corrigeable depuis la carte 3.
                _cartoV2Courante ??= new Services.Evaluations.CartographieV2 { Date = DateTime.Today };
                if (_cartoV2Courante.EtatQuestionnaire == Services.Evaluations.EtatQuestionnaireParent.NonRecueilli)
                {
                    _cartoV2Courante.EtatQuestionnaire = Services.Evaluations.EtatQuestionnaireParent.Remis;
                    EcrireCartoV2(verser: false, out _);
                    OnPropertyChanged(nameof(CartographieEtatFeuille));
                }

                CartographieStatusMessage = $"✅ Questionnaire {CartographieTrancheLabel} généré — à imprimer et remettre au parent.";
                try
                {
                    System.Diagnostics.Process.Start(
                        new System.Diagnostics.ProcessStartInfo(pdfPath) { UseShellExecute = true });
                }
                catch { /* ouverture best-effort */ }
            }
            else
            {
                CartographieStatusMessage = $"❌ {error}";
            }
        }

        private bool _isSyntheseGlobaleMode;
        /// <summary>
        /// True quand le médecin a ouvert le panneau "Synthèse Globale" via le combo "+".
        /// </summary>
        public bool IsSyntheseGlobaleMode
        {
            get => _isSyntheseGlobaleMode;
            set => SetProperty(ref _isSyntheseGlobaleMode, value);
        }

        private bool _isReadingPastConsultationMode;
        /// <summary>True quand le médecin consulte une note passée sur le plan de travail.</summary>
        public bool IsReadingPastConsultationMode
        {
            get => _isReadingPastConsultationMode;
            set => SetProperty(ref _isReadingPastConsultationMode, value);
        }

        private bool _isReadingPastPremiereConsultationMode;
        /// <summary>True quand le médecin consulte une 1ère consultation passée (avec étapes).</summary>
        public bool IsReadingPastPremiereConsultationMode
        {
            get => _isReadingPastPremiereConsultationMode;
            set => SetProperty(ref _isReadingPastPremiereConsultationMode, value);
        }

        private string? _pastPremiereFilePath;

        private bool _isEditingPastPremiere;
        /// <summary>True quand l'utilisateur modifie le contenu d'une 1ère consultation passée.</summary>
        public bool IsEditingPastPremiere
        {
            get => _isEditingPastPremiere;
            set => SetProperty(ref _isEditingPastPremiere, value);
        }

        private int _pastPremiereStep = 1;
        public int PastPremiereStep
        {
            get => _pastPremiereStep;
            set
            {
                if (SetProperty(ref _pastPremiereStep, value))
                {
                    OnPropertyChanged(nameof(IsPastPremiereStep1));
                    OnPropertyChanged(nameof(IsPastPremiereStep2));
                    OnPropertyChanged(nameof(IsPastPremiereStep3));
                    OnPropertyChanged(nameof(IsPastPremiereStep4));
                    OnPropertyChanged(nameof(IsPastPremiereStep5));
                }
            }
        }

        public bool IsPastPremiereStep1 => PastPremiereStep == 1;
        public bool IsPastPremiereStep2 => PastPremiereStep == 2;
        public bool IsPastPremiereStep3 => PastPremiereStep == 3;
        public bool IsPastPremiereStep4 => PastPremiereStep == 4;
        public bool IsPastPremiereStep5 => PastPremiereStep == 5;

        private string _pastRestitutionPdfPath = "";
        public string PastRestitutionPdfPath
        {
            get => _pastRestitutionPdfPath;
            set
            {
                if (SetProperty(ref _pastRestitutionPdfPath, value))
                {
                    OnPropertyChanged(nameof(HasPastRestitution));
                    OnPropertyChanged(nameof(HasNoPastRestitution));
                }
            }
        }

        private string _pastRestitutionHtmlPath = "";
        public string PastRestitutionHtmlPath
        {
            get => _pastRestitutionHtmlPath;
            set => SetProperty(ref _pastRestitutionHtmlPath, value);
        }

        public bool HasPastRestitution => !string.IsNullOrEmpty(PastRestitutionPdfPath) && File.Exists(PastRestitutionPdfPath);
        public bool HasNoPastRestitution => !HasPastRestitution;

        private string _pastRestitutionDateText = "";
        public string PastRestitutionDateText
        {
            get => _pastRestitutionDateText;
            set => SetProperty(ref _pastRestitutionDateText, value);
        }

        private string _pastRestitutionStatus = "";
        public string PastRestitutionStatus
        {
            get => _pastRestitutionStatus;
            set => SetProperty(ref _pastRestitutionStatus, value);
        }

        private string _pastFormulaireFilePath = "";
        public string PastFormulaireFilePath
        {
            get => _pastFormulaireFilePath;
            set
            {
                if (SetProperty(ref _pastFormulaireFilePath, value))
                {
                    OnPropertyChanged(nameof(HasPastFormulaire));
                    OnPropertyChanged(nameof(HasNoPastFormulaire));
                }
            }
        }

        public bool HasPastFormulaire => !string.IsNullOrEmpty(PastFormulaireFilePath) && File.Exists(PastFormulaireFilePath);
        public bool HasNoPastFormulaire => !HasPastFormulaire;

        private string _pastFormulaireStatus = "";
        public string PastFormulaireStatus
        {
            get => _pastFormulaireStatus;
            set => SetProperty(ref _pastFormulaireStatus, value);
        }

        private string _pastInterrogatoireText = "";
        public string PastInterrogatoireText
        {
            get => _pastInterrogatoireText;
            set => SetProperty(ref _pastInterrogatoireText, value);
        }

        private string _pastObservationsNarrative = "";
        public string PastObservationsNarrative
        {
            get => _pastObservationsNarrative;
            set => SetProperty(ref _pastObservationsNarrative, value);
        }

        private string _pastSynthesisContent = "";
        public string PastSynthesisContent
        {
            get => _pastSynthesisContent;
            set => SetProperty(ref _pastSynthesisContent, value);
        }

        private double _pastInterrogatoireWeight = 0.5;
        public double PastInterrogatoireWeight
        {
            get => _pastInterrogatoireWeight;
            set => SetProperty(ref _pastInterrogatoireWeight, value);
        }

        private double _pastObservationsWeight = 0.8;
        public double PastObservationsWeight
        {
            get => _pastObservationsWeight;
            set => SetProperty(ref _pastObservationsWeight, value);
        }

        private double _pastAverageWeight = 0.65;
        public double PastAverageWeight
        {
            get => _pastAverageWeight;
            set => SetProperty(ref _pastAverageWeight, value);
        }

        private string _pastLLMJustification = "";
        public string PastLLMJustification
        {
            get => _pastLLMJustification;
            set => SetProperty(ref _pastLLMJustification, value);
        }

        public ObservableCollection<PastInterrogatoireBlock> PastInterrogatoireBlocks { get; } = new();
        public ObservableCollection<PastClinicalCard> PastClinicalCards { get; } = new();

        /// <summary>
        /// Les cartes d'observation relues sont modifiables.
        ///
        /// Toujours vrai en relecture : un bouton « Modifier » de plus n'apportait rien, puisque
        /// revenir sur une consultation, c'est déjà vouloir la corriger. L'enregistrement, lui,
        /// reste un geste explicite.
        /// </summary>
        private bool _isPastObservationsEditing = true;
        public bool IsPastObservationsEditing
        {
            get => _isPastObservationsEditing;
            set
            {
                if (SetProperty(ref _isPastObservationsEditing, value))
                {
                    OnPropertyChanged(nameof(IsPastObservationsReadOnly));
                    CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        public bool IsPastObservationsReadOnly => !IsPastObservationsEditing;

        private bool _isRegeneratingPast;
        /// <summary>Une régénération est en cours — verrouille les boutons concernés.</summary>
        public bool IsRegeneratingPast
        {
            get => _isRegeneratingPast;
            set
            {
                if (SetProperty(ref _isRegeneratingPast, value))
                    CommandManager.InvalidateRequerySuggested();
            }
        }

        private string _pastRegenStatus = "";
        public string PastRegenStatus
        {
            get => _pastRegenStatus;
            set => SetProperty(ref _pastRegenStatus, value);
        }

        private ConsultationNoteViewModel? _selectedPastConsultation;
        /// <summary>La note de consultation passée actuellement affichée en lecture seule.</summary>
        public ConsultationNoteViewModel? SelectedPastConsultation
        {
            get => _selectedPastConsultation;
            set { if (SetProperty(ref _selectedPastConsultation, value)) OnPropertyChanged(nameof(IsViewingPastNote)); }
        }

        public bool IsViewingPastNote => SelectedPastConsultation != null;

        private ProjetTherapeutiqueService? _projetTherapeutiqueService;

        /// <summary>
        /// Service de lecture des projets thérapeutiques. L'écran d'édition a été retiré ; les
        /// projets existants restent affichés dans l'onglet PROJET et lus par la Restitution.
        /// </summary>
        public void InjectProjetTherapeutiqueService(ProjetTherapeutiqueService service)
        {
            _projetTherapeutiqueService = service;
        }

        private void DeleteSyntheseGlobaleCard(SyntheseGlobaleCardViewModel card)
        {
            if (string.IsNullOrEmpty(card.FilePath)) return;

            var label = card.IsActive
                ? $"le brouillon de synthèse (Version {card.Version})"
                : $"la synthèse validée v{card.Version} du {card.DateValidation:dd/MM/yyyy}";

            var r = System.Windows.MessageBox.Show(
                $"Supprimer définitivement {label} ?\n\nCette action est irréversible.",
                "Supprimer la synthèse globale",
                System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Warning);
            if (r != System.Windows.MessageBoxResult.Yes) return;

            try
            {
                if (System.IO.File.Exists(card.FilePath))
                {
                    System.IO.File.Delete(card.FilePath);
                }

                if (IsSyntheseGlobaleMode && SyntheseGlobaleVM?.Synthese?.FilePath == card.FilePath)
                {
                    ResetWorkspaceModes();
                }

                LoadSyntheseGlobaleCards();
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show(
                    $"Le fichier de synthèse n'a pas pu être supprimé : {ex.Message}",
                    "Erreur",
                    System.Windows.MessageBoxButton.OK,
                    System.Windows.MessageBoxImage.Error);
            }
        }

        private void LoadProjetTherapeutiqueCards()
        {
            ProjetTherapeutiqueCards.Clear();
            ProjetTherapeutiqueBlocks.Clear();

            if (_projetTherapeutiqueService == null || _currentPatient == null
                || string.IsNullOrEmpty(_currentPatient.NomComplet)) return;

            var versions = _projetTherapeutiqueService.ListVersions(_currentPatient.NomComplet);

            // Frise : toutes versions, ordre chronologique ancien → récent
            foreach (var v in versions.OrderBy(x => x.DateRedaction))
                ProjetTherapeutiqueCards.Add(new ProjetTherapeutiqueCardViewModel(v));

            // Onglet PROJET du dossier bleu : versions validées, plus récente d'abord
            foreach (var v in versions.Where(x => x.IsValidee).OrderByDescending(x => x.Version))
            {
                var full = _projetTherapeutiqueService.Load(v.FilePath);
                if (full != null)
                    ProjetTherapeutiqueBlocks.Add(new ProjetTherapeutiqueBilanCardViewModel(full));
            }

            OnPropertyChanged(nameof(HasNoTimelineCards));
            OnPropertyChanged(nameof(HasProjetTherapeutiqueBlocks));
            RefreshFriseStages();
        }

        private SyntheseGlobaleViewModel? _syntheseGlobaleVM;
        /// <summary>
        /// ViewModel d'édition de la Synthèse Globale (V0.1).
        /// Instancié à l'injection du SyntheseGlobaleService.
        /// </summary>
        public SyntheseGlobaleViewModel? SyntheseGlobaleVM
        {
            get => _syntheseGlobaleVM;
            private set => SetProperty(ref _syntheseGlobaleVM, value);
        }

        private SyntheseGlobaleService? _syntheseGlobaleService;
        private SynthesisWeightTracker? _synthesisWeightTracker;

        /// <summary>
        /// Injecte les services Synthèse Globale (V0.1 + V0.2 + V0.3). Construit le
        /// ViewModel d'édition, branche le rafraîchissement à la fermeture, et abonne
        /// le tracker incrémental pour mettre à jour le badge 🔔.
        /// </summary>
        public void InjectSyntheseGlobaleService(SyntheseGlobaleService service,
                                                 SyntheseGlobaleSuggesterService? suggester = null,
                                                 SynthesisWeightTracker? weightTracker = null,
                                                 SyntheseGlobaleRelectureService? relecteur = null)
        {
            _syntheseGlobaleService  = service;
            _synthesisWeightTracker  = weightTracker;
            SyntheseGlobaleVM = new SyntheseGlobaleViewModel(service, suggester, relecteur);
            SyntheseGlobaleVM.Closed += () =>
            {
                IsSyntheseGlobaleMode = false;
                LoadSyntheseGlobaleCards();   // rafraîchit frise + blocs SYNTHESE
                RefreshSyntheseUpdateBadge();
            };
            SyntheseGlobaleVM.BrouillonCreated += LoadSyntheseGlobaleCards;
            SyntheseGlobaleVM.SyntheseValidated += OnSyntheseValidated;

            if (_synthesisWeightTracker != null)
                _synthesisWeightTracker.WeightUpdated += (_, patient) =>
                {
                    if (_currentPatient != null
                        && string.Equals(patient, _currentPatient.NomComplet, StringComparison.OrdinalIgnoreCase))
                    {
                        System.Windows.Application.Current?.Dispatcher.InvokeAsync(RefreshSyntheseUpdateBadge);
                    }
                };
        }

        /// <summary>
        /// Réévalue le badge 🔔 en lisant le tracker pour le patient courant.
        /// Appelé : ouverture patient, ajout d'un élément avec poids, validation d'une
        /// nouvelle synthèse (reset → badge éteint).
        /// </summary>
        public void RefreshSyntheseUpdateBadge()
        {
            if (_synthesisWeightTracker == null || _currentPatient == null
                || string.IsNullOrEmpty(_currentPatient.NomComplet))
            {
                SyntheseUpdateRecommandee = false;
                _syntheseUpdateBadgeText = "";
                OnPropertyChanged(nameof(SyntheseUpdateBadge));
                return;
            }
            var (shouldUpdate, weight, items) =
                _synthesisWeightTracker.CheckUpdateNeeded(_currentPatient.NomComplet, 1.0);
            SyntheseUpdateRecommandee = shouldUpdate;
            _syntheseUpdateBadgeText  = shouldUpdate
                ? $"{items.Count} nouvel(s) élément(s) depuis la dernière synthèse (poids {weight:F1}/1.0)"
                : "";
            OnPropertyChanged(nameof(SyntheseUpdateBadge));
        }

        private void OnSyntheseValidated(string patientNomComplet)
        {
            // Reset du tracker à chaque synthèse validée : nouvelle source de vérité.
            if (_synthesisWeightTracker != null && !string.IsNullOrWhiteSpace(patientNomComplet))
                _synthesisWeightTracker.ResetAfterSynthesisUpdate(patientNomComplet);
            RefreshSyntheseUpdateBadge();
        }

        /// <summary>
        /// Ouvre une carte de Synthèse Globale au clic depuis la frise. Charge le fichier
        /// (brouillon → édition libre, validée → lecture seule pour l'instant).
        /// </summary>
        private void OpenSyntheseGlobaleCard(SyntheseGlobaleCardViewModel card)
        {
            if (_syntheseGlobaleService == null || SyntheseGlobaleVM == null || _currentPatient == null) return;
            var full = _syntheseGlobaleService.Load(card.FilePath);
            if (full == null)
            {
                System.Windows.MessageBox.Show("Impossible de charger cette synthèse (fichier introuvable).",
                    "Synthèse Globale",
                    System.Windows.MessageBoxButton.OK,
                    System.Windows.MessageBoxImage.Warning);
                return;
            }

            Suivi.Reset();
            ConsultationType = ConsultationType.Normal;
            IsEditingConsultation = false;
            ResetWorkspaceModes();

            SyntheseGlobaleVM.Synthese = full;
            SyntheseGlobaleVM.StatusMessage = full.IsValidee
                ? $"Lecture seule : v{full.Version} validée le {full.DateValidation:dd/MM/yyyy}."
                : $"Brouillon v{full.Version} repris.";
            IsSyntheseGlobaleMode = true;
        }

        private void OuvrirSyntheseGlobale()
        {
            if (_syntheseGlobaleService == null || SyntheseGlobaleVM == null)
            {
                System.Windows.MessageBox.Show(
                    "Service Synthèse Globale non initialisé.",
                    "Synthèse Globale",
                    System.Windows.MessageBoxButton.OK,
                    System.Windows.MessageBoxImage.Warning);
                return;
            }
            if (_currentPatient == null)
            {
                System.Windows.MessageBox.Show(
                    "Sélectionnez d'abord un patient.",
                    "Synthèse Globale",
                    System.Windows.MessageBoxButton.OK,
                    System.Windows.MessageBoxImage.Information);
                return;
            }

            Suivi.Reset();
            ConsultationType = ConsultationType.Normal;
            IsEditingConsultation = false;
            ResetWorkspaceModes();

            SyntheseGlobaleVM.OuvrirBrouillonOuCreer(
                _currentPatient.NomComplet,
                psychiatre: "",
                patientDirectoryPath: _currentPatient.DirectoryPath ?? "");
            IsSyntheseGlobaleMode = true;
        }

        /// <summary>
        /// Injecte le dispatcher d'urgences cliniques + le log service (Mode Urgence V0).
        /// S'abonne à SignalDetected pour faire apparaître le chip.
        /// </summary>
        public void InjectUrgenceDispatcher(UrgenceDispatcher dispatcher, UrgenceLogService logService)
        {
            _urgenceDispatcher = dispatcher;
            _urgenceLogService = logService;
            dispatcher.SignalDetected += OnUrgenceSignalDetected;
        }

        private UrgenceChipViewModel? _currentUrgenceChip;
        /// <summary>
        /// Chip d'urgence actuellement affiché en haut de la zone Note. Null = rien à afficher.
        /// </summary>
        public UrgenceChipViewModel? CurrentUrgenceChip
        {
            get => _currentUrgenceChip;
            private set => SetProperty(ref _currentUrgenceChip, value);
        }

        private void OnUrgenceSignalDetected(UrgenceSignal signal)
        {
            // Dispatcher peut fire depuis un thread arrière → marshalling UI obligatoire
            System.Windows.Application.Current?.Dispatcher.Invoke(() =>
            {
                CurrentUrgenceChip = new UrgenceChipViewModel(
                    signal,
                    onOpenEvaluation: () => OnChipOpenEvaluation(signal),
                    onDismiss:        motif => OnChipDismiss(signal, motif));

                // Le fichier _signal_*.md vient d'être créé → rafraîchir la liste pour le voir apparaître
                _ = RefreshConsultationNotesAsync();
            });
        }

        private UrgenceEvaluationViewModel? _currentUrgenceEvaluation;
        /// <summary>
        /// Évaluation actuellement ouverte dans le panneau Mode Urgence (Étape 4). Null = panneau fermé.
        /// </summary>
        public UrgenceEvaluationViewModel? CurrentUrgenceEvaluation
        {
            get => _currentUrgenceEvaluation;
            private set
            {
                if (SetProperty(ref _currentUrgenceEvaluation, value))
                    OnPropertyChanged(nameof(IsUrgenceEvaluationOpen));
            }
        }
        public bool IsUrgenceEvaluationOpen => CurrentUrgenceEvaluation != null;

        private void OnChipOpenEvaluation(UrgenceSignal signal)
        {
            if (_urgenceLogService == null) return;

            _urgenceLogService.UpdateMedecinAction(signal.SignalFilePath, UrgenceUserAction.OuvertEvaluation);

            var consultLabel = $"Consultation du {ConsultationDate:dd/MM/yyyy}";
            CurrentUrgenceEvaluation = new UrgenceEvaluationViewModel(
                signal,
                _confirmedAge,
                consultLabel,
                medecin: Environment.UserName,
                _urgenceLogService,
                onSaved:  path =>
                {
                    // NB: ne PAS fermer le panneau ici — l'évaluation bascule en mode restitution
                    _ = RefreshConsultationNotesAsync();
                },
                onCancel: ()   => CurrentUrgenceEvaluation = null,
                llmService: _llmService);
        }

        private void OnChipDismiss(UrgenceSignal signal, string motif)
        {
            _urgenceLogService?.UpdateMedecinAction(signal.SignalFilePath, UrgenceUserAction.Ecarte, motif);
        }

        /// <summary>
        /// Déclenche l'analyse d'urgence sur une note fraîchement sauvegardée.
        /// Async fire-and-forget : ne bloque jamais la sauvegarde de la note.
        /// </summary>
        private void TriggerUrgenceAnalysis(string noteFilePath, string noteContent, string consultationType)
        {
            if (_urgenceDispatcher == null) return;
            if (_currentPatient == null) return;
            if (string.IsNullOrWhiteSpace(noteContent)) return;

            var ctx = new UrgenceNoteContext
            {
                PatientNomComplet = _currentPatient.NomComplet,
                PatientAge        = _confirmedAge,
                ConsultationType  = consultationType,
                ConsultationDate  = ConsultationDate,
                NoteContent       = StripYamlHeader(noteContent),
                NoteFilePath      = noteFilePath,
                MotifConsultation = DetectedMotif ?? ""
            };

            _ = Task.Run(async () =>
            {
                try { await _urgenceDispatcher.AnalyzeAsync(ctx); }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[Urgence] Analyse échouée : {ex.Message}"); }
            });
        }

        private static string StripYamlHeader(string content)
        {
            if (string.IsNullOrEmpty(content) || !content.TrimStart().StartsWith("---")) return content;
            var first  = content.IndexOf("---", StringComparison.Ordinal);
            var second = content.IndexOf("---", first + 3, StringComparison.Ordinal);
            if (second < 0) return content;
            return content.Substring(second + 3).TrimStart('\r', '\n');
        }

        /// <summary>
        /// Affectation d'un modèle par étape. Null = pas de bascule automatique, tout se fait sur le
        /// modèle choisi dans l'en-tête.
        /// </summary>
        private MedCompanion.Services.LLM.EtapeModeleService? _etapeModeles;

        public void InjectEtapeModeles(MedCompanion.Services.LLM.EtapeModeleService service)
            => _etapeModeles = service;

        /// <summary>
        /// Met le moteur sur le modèle prévu pour l'étape avant de l'exécuter, et le dit dans le
        /// bandeau de statut : une attente de 6 à 10 secondes sans explication passe pour un
        /// blocage de l'application.
        /// </summary>
        /// <param name="statut">
        /// Où écrire l'avancement. Chaque étape a son propre bandeau (extraction, synthèse,
        /// restitution, suivi) : passer l'accesseur évite d'écrire dans celui d'une autre étape,
        /// où le message serait invisible.
        /// </param>
        private async Task PreparerModeleAsync(string etapeId, Action<string>? statut = null)
        {
            if (_etapeModeles == null) return;

            var affectation = _etapeModeles.Affectation(etapeId);
            if (affectation == null) return;

            statut?.Invoke($"⏳ Passage sur {affectation.Model}...");

            var (bascule, message) = await _etapeModeles.AssurerModeleAsync(etapeId);

            // Pas de bascule = le bon modèle était déjà chargé, rien à annoncer.
            if (bascule && message != null) statut?.Invoke(message);
        }

        public void InjectServices(ILLMService llmService, StorageService storageService,
                                   WhisperStreamingService? whisperService = null)
        {
            _llmService     = llmService;
            _storageService = storageService;

            if (whisperService != null)
            {
                _whisperService = whisperService;
                _whisperService.StatusChanged         += msg  => Dispatch(() => ExtractionStatus = msg);
                // Le Whisper est partagé avec le poste de Med (WhisperVoiceInputService) : seul ce
                // que la consultation a elle-même lancé entre dans sa transcription.
                _whisperService.TextAppended          += text => Dispatch(() =>
                {
                    if (!IsRecording) return;
                    if (IsSuiviMode) Suivi.Transcription += text;
                    else             TranscriptionInput  += text;
                });
                _whisperService.SessionResetRequested += ()   => Dispatch(() => { if (IsRecording) ResetDictationSession(); });
                _whisperService.EngineStateChanged    += st   => Dispatch(() => WhisperState = st);
                _whisperService.AudioLevelChanged     += lvl  => Dispatch(() => MicLevelPct = Math.Min(100, (int)(lvl * 600)));
                _whisperService.BatchProgressChanged  += pct  => Dispatch(() =>
                {
                    bool wasNearEnd = BatchProgressPct >= 90;
                    BatchProgressPct = pct;
                    if (wasNearEnd && pct < 10)
                        _ = FlashBatchSentAsync();
                });

                RefreshAvailableMicrophones();
            }
        }

        /// <summary>
        /// Réinitialise complètement la session de dictée :
        /// - vide la transcription
        /// - réinitialise les blocs (texte + thèmes)
        /// </summary>
        private void ResetDictationSession()
        {
            TranscriptionInput = "";

            foreach (var block in InterrogatoireBlocks)
                block.Reset();

            // V0b : réinitialiser les détecteurs
            _motifDetector.Reset();
            DetectedMotif = "";
            _isAgeConfirmed = false;
            OnPropertyChanged(nameof(HasConfirmedAge));
            BlockSuggestions.Clear();
            OnPropertyChanged(nameof(HasBlockSuggestions));
            IsStructureFrozen = false;

            // Repasse en mode Saisie si on était dans un autre état
            if (IsInterrogatoireMode)
                InterrogatoireState = InterrogatoireState.Saisie;
        }

        private static void Dispatch(Action a)
            => System.Windows.Application.Current?.Dispatcher.Invoke(a);

        // Type de consultation
        private ConsultationType _consultationType = ConsultationType.Normal;
        public ConsultationType ConsultationType
        {
            get => _consultationType;
            set
            {
                if (SetProperty(ref _consultationType, value))
                {
                    OnPropertyChanged(nameof(IsInterrogatoireMode));
                    OnPropertyChanged(nameof(IsSuiviMode));
                    OnPropertyChanged(nameof(IsNormalMode));
                    OnPropertyChanged(nameof(PeutTerminerPremiere));
                    OnPropertyChanged(nameof(IsAccueilSeanceVisible));
                    OnPropertyChanged(nameof(IsTextBoxNormalVisible));
                    if (value == ConsultationType.PremiereConsultation)
                        InitInterrogatoireBlocks();
                    // Forcer la notification même si InterrogatoireState n'a pas changé de valeur
                    OnPropertyChanged(nameof(IsInSaisieMode));
                    OnPropertyChanged(nameof(IsInExtractionMode));
                    OnPropertyChanged(nameof(IsInFinalNoteMode));
                    OnPropertyChanged(nameof(CanExtract));
                }
            }
        }

        public bool IsInterrogatoireMode => ConsultationType == ConsultationType.PremiereConsultation;
        public bool IsSuiviMode => ConsultationType == ConsultationType.Suivi;
        public bool IsNormalMode => !IsInterrogatoireMode && !IsSuiviMode;

        // Hub : true = une consultation est en cours d'édition (frise réduite en bandeau)
        //       false = vue frise pleine
        private bool _isEditingConsultation;
        public bool IsEditingConsultation
        {
            get => _isEditingConsultation;
            set
            {
                if (SetProperty(ref _isEditingConsultation, value))
                {
                    OnPropertyChanged(nameof(IsNotEditingConsultation));
                    OnPropertyChanged(nameof(PeutTerminerPremiere));
                    OnPropertyChanged(nameof(IsAccueilSeanceVisible));
                    OnPropertyChanged(nameof(IsTextBoxNormalVisible));
                }
            }
        }
        public bool IsNotEditingConsultation => !_isEditingConsultation;

        private bool _isForceNoteLibre;
        public bool IsForceNoteLibre
        {
            get => _isForceNoteLibre;
            set
            {
                if (SetProperty(ref _isForceNoteLibre, value))
                {
                    OnPropertyChanged(nameof(IsAccueilSeanceVisible));
                    OnPropertyChanged(nameof(IsTextBoxNormalVisible));
                }
            }
        }

        public bool IsAccueilSeanceVisible =>
            !_isForceNoteLibre &&
            !IsEditingConsultation &&
            IsNormalMode &&
            !IsChoixPremiereMode &&
            !IsRestitutionMode &&
            !IsSyntheseGlobaleMode &&
            !IsCartographieMode;

        public bool IsTextBoxNormalVisible =>
            (_isForceNoteLibre || IsEditingConsultation) &&
            IsNormalMode &&
            !IsChoixPremiereMode &&
            !IsRestitutionMode &&
            !IsSyntheseGlobaleMode &&
            !IsCartographieMode;

        public string DebuterSeanceButtonTitle => TotalConsultationsCount == 0
            ? "🩺 DÉBUTER LA 1ÈRE CONSULTATION"
            : "🩺 DÉBUTER LA CONSULTATION DE SUIVI";

        public string DebuterSeanceButtonSubtitle => TotalConsultationsCount == 0
            ? "Anamnèse, interrogatoire structuré & antécédents"
            : "Évaluation clinique, traitement & point de suivi";

        public string SeanceContexteBadge => TotalConsultationsCount == 0
            ? "🆕 Nouveau patient — Aucune consultation enregistrée"
            : $"📋 Patient en suivi • {TotalConsultationsText} • Dernière le {LastConsultDateText}";

        // ── Carte du patient (PLAN_CARTE_PATIENT.md) ──────────────────────────
        // Affichée à la place du dossier bleu par le bouton « Carte » du bandeau patient.

        private readonly Services.Carte.CartePatientService _carteService = new();

        private bool _isCarteVisible;
        public bool IsCarteVisible
        {
            get => _isCarteVisible;
            private set
            {
                if (SetProperty(ref _isCarteVisible, value))
                    OnPropertyChanged(nameof(IsDossierBleuVisible));
            }
        }

        public bool IsDossierBleuVisible => !IsCarteVisible;

        private Models.Carte.CartePatient? _carte;
        public Models.Carte.CartePatient? Carte
        {
            get => _carte;
            private set => SetProperty(ref _carte, value);
        }

        public ICommand FermerCarteCommand => new RelayCommand(_ => IsCarteVisible = false);

        // Étape 2 : compléter depuis les notes ce que ni l'admin ni la 1ère consultation ne disent.

        private string _carteStatut = "";
        /// <summary>« Med relit les notes… », ou l'erreur : affiché dans l'en-tête de la carte.</summary>
        public string CarteStatut
        {
            get => _carteStatut;
            private set => SetProperty(ref _carteStatut, value);
        }

        private bool _completionEnCours;

        public ICommand CompleterCarteCommand => new RelayCommand(
            async _ => await CompleterCarteAsync(),
            _ => !_completionEnCours && Carte?.PeutCompleter == true && _llmService != null);

        private async Task CompleterCarteAsync()
        {
            var patient = CurrentPatient;
            var dir = patient?.DirectoryPath;
            var manquants = Carte?.ChampsManquants.ToList();
            if (string.IsNullOrEmpty(dir) || _llmService == null || manquants == null || manquants.Count == 0) return;

            _completionEnCours = true;
            CarteStatut = "⏳ Med relit les notes du dossier…";
            try
            {
                var (ok, extraits, err) = await new Services.Carte.CarteExtractionService(_llmService).ExtraireAsync(dir);
                if (CurrentPatient != patient) return;   // patient changé pendant la lecture
                if (!ok)
                {
                    CarteStatut = $"❌ {err}";
                    return;
                }
                CarteStatut = "";

                var dlg = new Dialogs.CarteCompletionDialog(patient!.NomComplet, manquants, extraits)
                {
                    Owner = System.Windows.Application.Current?.MainWindow
                };
                if (dlg.ShowDialog() != true || dlg.Valides == null) return;

                Services.Carte.CartePatientService.EnregistrerCompletion(dir, dlg.Valides);
                await RafraichirCarteAsync();
            }
            catch (Exception ex)
            {
                CarteStatut = $"❌ {ex.Message}";
            }
            finally
            {
                _completionEnCours = false;
                System.Windows.Input.CommandManager.InvalidateRequerySuggested();
            }
        }

        /// <summary>Le bouton du bandeau : ouvre la carte, ou revient au dossier si elle est ouverte.</summary>
        public async Task BasculerCarteAsync()
        {
            if (IsCarteVisible) { IsCarteVisible = false; return; }
            await RafraichirCarteAsync();
            IsCarteVisible = Carte != null;
        }

        /// <summary>Relit le dossier et reconstruit la carte. Rapide (fichiers seulement), mais hors
        /// du fil de l'interface : un dossier chargé de documents ne doit pas figer l'écran.</summary>
        private async Task RafraichirCarteAsync()
        {
            var patient = CurrentPatient;
            var dir = patient?.DirectoryPath;
            if (string.IsNullOrEmpty(dir)) { Carte = null; return; }

            var suivi = new Services.Carte.CartePatientService.Suivi(
                TotalConsultationsCount > 0 ? TotalConsultationsText : "",
                FirstConsultDateText ?? "", LastConsultDateText ?? "",
                FriseStages.Select(s => (s.Label, (int)s.Status, s.Date)).ToList());
            try
            {
                var carte = await Task.Run(() => _carteService.Construire(dir, suivi));
                if (CurrentPatient == patient) Carte = carte;   // patient changé pendant la lecture
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Carte] {ex.Message}");
                Carte = null;
            }
        }

        // ── Séance du jour déjà faite ─────────────────────────────────────────
        // Une note datée d'aujourd'hui, ou une séance (cartographie de l'enfant, environnement)
        // clôturée aujourd'hui : le rendez-vous du jour est consigné, « Débuter » et les boutons
        // absent / excusé / déplacé n'ont plus lieu d'être à l'accueil.

        private string _seanceDuJourResume = "";
        public string SeanceDuJourResume
        {
            get => _seanceDuJourResume;
            private set
            {
                if (SetProperty(ref _seanceDuJourResume, value))
                {
                    OnPropertyChanged(nameof(HasSeanceDuJourFaite));
                    OnPropertyChanged(nameof(IsSeanceDuJourAFaire));
                }
            }
        }

        public bool HasSeanceDuJourFaite => !string.IsNullOrEmpty(SeanceDuJourResume);
        public bool IsSeanceDuJourAFaire => !HasSeanceDuJourFaite;

        /// <summary>Le type d'une note tel que le YAML l'écrit (« consultation-suivi ») → en clair.</summary>
        private static string LibelleTypeNote(string type) => ConsultationNoteViewModel.LibelleType(type);

        private void RafraichirSeanceDuJour()
        {
            var lignes = new List<string>();
            var today = DateTime.Today;

            foreach (var n in ConsultationNotes.Where(n => n.Date.Date == today))
                lignes.Add($"{n.Icon} {LibelleTypeNote(n.Type)}");

            var dir = CurrentPatient?.DirectoryPath;
            if (!string.IsNullOrEmpty(dir))
            {
                try
                {
                    foreach (var c in _cartoV2.LoadAll(dir).Where(c => c.DateCloture?.Date == today))
                        lignes.Add($"🧩 Cartographie de l'enfant — clôturée à {c.DateCloture:HH\\hmm}");
                    foreach (var s in _seanceEnv.LoadAll(dir).Where(s => s.DateCloture?.Date == today))
                        lignes.Add($"🌳 Environnement & évaluation ciblée — clôturée à {s.DateCloture:HH\\hmm}");
                }
                catch { /* un fichier illisible ne doit pas bloquer l'accueil */ }
            }

            SeanceDuJourResume = string.Join("\n", lignes.Distinct());
        }

        public string SeanceDateFullText => ConsultationDate == DateTime.MinValue
            ? DateTime.Now.ToString("dddd d MMMM yyyy", System.Globalization.CultureInfo.GetCultureInfo("fr-FR"))
            : ConsultationDate.ToString("dddd d MMMM yyyy", System.Globalization.CultureInfo.GetCultureInfo("fr-FR"));

        /// <summary>
        /// Une 1ère consultation est ouverte : le bouton « Terminer » de la frise est proposé, à
        /// toute étape — la même condition que la rangée des étapes, et pas l'édition de la note.
        /// Enregistrer la note de l'interrogatoire fait sortir de l'édition alors que la séance
        /// continue (observations, synthèse, restitution) : le bouton disparaissait en plein
        /// milieu (signalé le 28/09/2026).
        /// </summary>
        public bool PeutTerminerPremiere => IsInterrogatoireMode;

        // État interne de l'interrogatoire
        private InterrogatoireState _interrogatoireState = InterrogatoireState.Saisie;
        public InterrogatoireState InterrogatoireState
        {
            get => _interrogatoireState;
            set
            {
                if (SetProperty(ref _interrogatoireState, value))
                {
                    OnPropertyChanged(nameof(IsInSaisieMode));
                    OnPropertyChanged(nameof(IsInExtractionMode));
                    OnPropertyChanged(nameof(IsInFinalNoteMode));
                    if (value == InterrogatoireState.FinalNote)
                        PopulateFinalNoteBlocks();
                }
            }
        }

        public bool IsInSaisieMode    => IsInterrogatoireMode && InterrogatoireState == InterrogatoireState.Saisie && !IsInClinicalMode && !IsSynthesisMode && !IsInObservationsReviewMode && !IsRestitutionMode && !IsFormulaireMode;
        public bool IsInExtractionMode => IsInterrogatoireMode && InterrogatoireState == InterrogatoireState.Extraction && !IsInClinicalMode && !IsSynthesisMode && !IsInObservationsReviewMode && !IsRestitutionMode && !IsFormulaireMode;
        public bool IsInFinalNoteMode  => IsInterrogatoireMode && InterrogatoireState == InterrogatoireState.FinalNote && !IsInClinicalMode && !IsSynthesisMode && !IsInObservationsReviewMode && !IsRestitutionMode && !IsFormulaireMode;

        // Transcription
        private string _transcriptionInput = "";
        public string TranscriptionInput
        {
            get => _transcriptionInput;
            set
            {
                if (SetProperty(ref _transcriptionInput, value))
                    OnPropertyChanged(nameof(CanExtract));
            }
        }

        private string _manualNotes = "";
        public string ManualNotes
        {
            get => _manualNotes;
            set
            {
                if (SetProperty(ref _manualNotes, value))
                {
                    OnPropertyChanged(nameof(CanExtract));
                    ScheduleDraftSave();
                }
            }
        }

        public bool CanExtract => IsInSaisieMode
            && (!string.IsNullOrWhiteSpace(TranscriptionInput) || !string.IsNullOrWhiteSpace(ManualNotes))
            && _llmService != null;

        // Mode de dictée (Batch recommandé pour consultation, Streaming en option pour test)
        private bool _useBatchMode = true;
        public bool UseBatchMode
        {
            get => _useBatchMode;
            set => SetProperty(ref _useBatchMode, value);
        }

        // Durée visée du chunk en mode Batch. 15 s par défaut : sur RTX 3050 (inférence en ~1.4s),
        // le texte apparaît deux fois plus vite qu'à 30 s sans aucune dégradation du contexte.
        private int _batchDurationSeconds = 15;
        public int BatchDurationSeconds
        {
            get => _batchDurationSeconds;
            set => SetProperty(ref _batchDurationSeconds, value);
        }

        // Enregistrement continu
        private bool _isRecording;
        public bool IsRecording
        {
            get => _isRecording;
            set
            {
                if (SetProperty(ref _isRecording, value))
                {
                    OnPropertyChanged(nameof(IsNotRecording));
                    OnPropertyChanged(nameof(RecordingStatusColor));
                    System.Windows.Application.Current?.Dispatcher.InvokeAsync(
                        System.Windows.Input.CommandManager.InvalidateRequerySuggested);
                }
            }
        }
        public bool IsNotRecording => !_isRecording;

        public string RecordingStatusColor => IsRecording ? "#27AE60" : "#AAAAAA";

        // ── Modèle Whisper sélectionné ────────────────────────────────────────

        private WhisperModelSize _selectedWhisperModel;
        public WhisperModelSize SelectedWhisperModel
        {
            get => _selectedWhisperModel;
            set
            {
                if (SetProperty(ref _selectedWhisperModel, value))
                    OnPropertyChanged(nameof(WhisperModelLabel));
            }
        }
        /// <summary>
        /// Vrai quand la dictée tourne sur le modèle spécialisé français (réglage WhisperModelPath).
        /// Il n'appartient pas au catalogue des tailles standard, d'où cet état à part.
        /// </summary>
        private bool _modeleFrancais;
        public bool ModeleFrancais
        {
            get => _modeleFrancais;
            set { if (SetProperty(ref _modeleFrancais, value)) OnPropertyChanged(nameof(WhisperModelLabel)); }
        }

        public string WhisperModelLabel => _modeleFrancais
            ? "🔊 Français"
            : _selectedWhisperModel switch
            {
                WhisperModelSize.LargeV3Turbo => "🔊 Turbo",
                WhisperModelSize.LargeV3      => "🔊 Large-v3",
                _                             => "🔊 Medium"
            };

        // ── État du moteur Whisper (indicateur visuel) ──────────────────────────
        // Objectif : ne jamais commencer à parler avant que le micro soit réellement ouvert.
        // Pendant "Chargement"/"Vérification", rien n'est capturé — l'indicateur doit être sans ambiguïté.

        private WhisperEngineState _whisperState = WhisperEngineState.Unloaded;
        public WhisperEngineState WhisperState
        {
            get => _whisperState;
            set
            {
                if (SetProperty(ref _whisperState, value))
                {
                    OnPropertyChanged(nameof(WhisperStateLabel));
                    OnPropertyChanged(nameof(WhisperStateColor));
                    OnPropertyChanged(nameof(WhisperStateTooltip));
                }
            }
        }

        public string WhisperStateLabel => _whisperState switch
        {
            WhisperEngineState.Unloaded  => "Micro en veille",
            WhisperEngineState.Loading   => "Chargement du modèle…",
            WhisperEngineState.Warmup    => "Vérification du moteur…",
            WhisperEngineState.Ready     => "Moteur prêt",
            WhisperEngineState.Recording => "À l'écoute",
            _                            => "Moteur en erreur"
        };

        /// <summary>Couleur du voyant : gris = veille, orange = en préparation (ne pas parler),
        /// vert = capture réelle, rouge = erreur.</summary>
        public string WhisperStateColor => _whisperState switch
        {
            WhisperEngineState.Unloaded  => "#95A5A6",
            WhisperEngineState.Loading   => "#F39C12",
            WhisperEngineState.Warmup    => "#F39C12",
            WhisperEngineState.Ready     => "#27AE60",
            WhisperEngineState.Recording => "#E74C3C",
            _                            => "#C0392B"
        };

        public string WhisperStateTooltip => _whisperState switch
        {
            WhisperEngineState.Unloaded  => "Modèle déchargé de la carte graphique. Il se recharge au clic sur Dicter (1-2 s).",
            WhisperEngineState.Loading   => "Chargement en cours — le micro n'est pas encore ouvert, attendez avant de parler.",
            WhisperEngineState.Warmup    => "Test du moteur GPU — le micro n'est pas encore ouvert, attendez avant de parler.",
            WhisperEngineState.Ready     => "Modèle chargé et vérifié. Le micro s'ouvrira immédiatement au clic sur Dicter.",
            WhisperEngineState.Recording => "Micro ouvert, transcription en cours. Vous pouvez parler.",
            _                            => "Le moteur n'a pas démarré correctement — consultez le message de statut."
        };

        // ── Micro sélectionné pour la dictée ────────────────────────────────────

        private System.Collections.ObjectModel.ObservableCollection<string> _availableMicrophones = new();
        public System.Collections.ObjectModel.ObservableCollection<string> AvailableMicrophones
        {
            get => _availableMicrophones;
            set => SetProperty(ref _availableMicrophones, value);
        }

        private string? _selectedMicrophoneName;
        public string? SelectedMicrophoneName
        {
            get => _selectedMicrophoneName;
            set
            {
                if (SetProperty(ref _selectedMicrophoneName, value))
                {
                    ApplySelectedMicrophoneToService();
                    var settings = AppSettings.Load();
                    settings.MicrophoneDeviceName = value ?? "";
                    settings.Save();
                }
            }
        }

        /// <summary>
        /// Rafraîchit la liste des micros détectés (les périphériques USB peuvent changer
        /// entre deux sessions) — à appeler à l'ouverture du sélecteur.
        /// </summary>
        public void RefreshAvailableMicrophones()
        {
            var mics = WhisperStreamingService.GetAvailableMicrophones();
            AvailableMicrophones = new System.Collections.ObjectModel.ObservableCollection<string>(
                mics.Select(m => m.Name));

            // Le micro retenu est reconnu par son nom RÉEL, sans le numéro que Windows y glisse :
            // « Microphone (5- Amazon USB Strea » enregistré, « Microphone (2- Amazon USB Streaming
            // Mic) » aujourd'hui — l'égalité stricte échouait, et Med retombait sur le premier micro de
            // la liste, la caméra CZUR (232 sessions sur ~310 dans les journaux, constaté le 24/10/2026).
            var voulu = _selectedMicrophoneName;
            if (string.IsNullOrEmpty(voulu)) voulu = AppSettings.Load().MicrophoneDeviceName;

            var trouve = TrouverMicro(AvailableMicrophones, voulu);
            if (trouve == null)
            {
                // Le micro retenu n'est pas branché : défaut système, sans écraser le réglage
                // (il peut être rebranché plus tard).
                if (string.IsNullOrEmpty(voulu) && AvailableMicrophones.Count > 0)
                {
                    _selectedMicrophoneName = AvailableMicrophones[0];
                    OnPropertyChanged(nameof(SelectedMicrophoneName));
                }
            }
            else if (trouve != _selectedMicrophoneName)
            {
                _selectedMicrophoneName = trouve;   // nom du jour, numéro compris, pour la liste
                OnPropertyChanged(nameof(SelectedMicrophoneName));
            }
            ApplySelectedMicrophoneToService();
        }

        private static string? TrouverMicro(IEnumerable<string> disponibles, string? voulu) =>
            WhisperStreamingService.TrouverMicro(disponibles, voulu);

        private void ApplySelectedMicrophoneToService()
        {
            if (_whisperService == null || string.IsNullOrEmpty(_selectedMicrophoneName)) return;
            _whisperService.DeviceNumber = WhisperStreamingService.ResoudreMicro(_selectedMicrophoneName).Index;
        }

        // ── Indicateurs visuels enregistrement ────────────────────────────────

        private int _micLevelPct;
        public int MicLevelPct
        {
            get => _micLevelPct;
            set => SetProperty(ref _micLevelPct, value);
        }

        private int _batchProgressPct;
        public int BatchProgressPct
        {
            get => _batchProgressPct;
            set => SetProperty(ref _batchProgressPct, value);
        }

        private bool _isBatchSent;
        public bool IsBatchSent
        {
            get => _isBatchSent;
            set => SetProperty(ref _isBatchSent, value);
        }

        private async Task FlashBatchSentAsync()
        {
            IsBatchSent = true;
            await Task.Delay(2000);
            IsBatchSent = false;
        }

        // Blocs interrogatoire
        public ObservableCollection<ConsultationBlockViewModel> InterrogatoireBlocks { get; } = new();

        /// <summary>
        /// Phrases gardées telles quelles pendant la consultation (voir <see cref="VerbatimQuote"/>).
        /// Au niveau de la consultation et non du bloc : elles sont rendues en une section unique en
        /// fin de note.
        /// </summary>
        public ObservableCollection<VerbatimQuote> VerbatimQuotes { get; } = new();

        // V0c : Blocs séparés (actifs vs complétés)
        private ObservableCollection<ConsultationBlockViewModel> _activeBlocks = new();
        public IReadOnlyList<ConsultationBlockViewModel> ActiveBlocks => _activeBlocks;

        private ObservableCollection<ConsultationBlockViewModel> _completedBlocks = new();
        public IReadOnlyList<ConsultationBlockViewModel> CompletedBlocks => _completedBlocks;

        private void InitInterrogatoireBlocks()
        {
            _contextCompletionChecked = false;
            InterrogatoireBlocks.Clear();
            BlockSuggestions.Clear();
            OnPropertyChanged(nameof(HasBlockSuggestions));

            // Tous les blocs sont présents dès le départ (logique « soustraction »).
            // L'âge et le motif permettront un auto-masquage ultérieur (puberté, adolescence…).
            foreach (var d in _blockSetResolver.ResolveWithoutAge())
            {
                var bloc = ConsultationBlockViewModel.FromDefinition(d);
                bloc.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(ConsultationBlockViewModel.FreeText))
                        ScheduleDraftSave();
                };
                InterrogatoireBlocks.Add(bloc);
            }

            // Auto-masquage uniquement si l'âge a été CONFIRMÉ en consultation
            // (la DOB du profil patient seule ne suffit pas — elle peut être erronée).
            if (HasConfirmedAge && _confirmedAge.HasValue)
                ApplyAutoHideRules(_confirmedAge.Value);

            _motifDetector.Reset();
            DetectedMotif = "";
            IsStructureFrozen = false;

            InterrogatoireState = InterrogatoireState.Saisie;
            TranscriptionInput = "";
            ManualNotes = "";
            NoteContent = "";
            _noteSaved = false;
            IsInClinicalMode = false;
            IsSynthesisMode = false;

            UpdateBlockCollections();
        }

        // ── Hub de consultations ───────────────────────────────────────────────

        /// <summary>
        /// Helper pour réinitialiser tous les modes d'affichage de l'espace de travail principal.
        /// </summary>
        private void ResetWorkspaceModes()
        {
            IsInClinicalMode = false;
            IsInObservationsReviewMode = false;
            IsSynthesisMode = false;
            IsFormulaireMode = false;
            IsRestitutionMode = false;
            IsRestitutionReviewMode = false;
            IsCartographieMode = false;
            IsCartoEnvMode = false;
            IsSyntheseGlobaleMode = false;
            IsSelectingRestitutionTypeMode = false;
            IsDossierRestitutionCliniqueMode = false;
            IsChoixPremiereMode = false;
            IsReadingPastConsultationMode = false;
            IsReadingPastPremiereConsultationMode = false;
            SelectedPastConsultation = null;
            _isForceNoteLibre = false;
            OnPropertyChanged(nameof(IsForceNoteLibre));
            OnPropertyChanged(nameof(IsAccueilSeanceVisible));
            OnPropertyChanged(nameof(IsTextBoxNormalVisible));
            // Ne touche pas à IsEditingConsultation qui a une sémantique légèrement différente,
            // bien qu'il soit souvent basculé en même temps.
        }

        // ── Brouillon 1ère consultation ───────────────────────────────────────

        /// <summary>Déclenche une sauvegarde différée (2 s) du brouillon en cours.</summary>
        private void ScheduleDraftSave()
        {
            if (!IsInterrogatoireMode || _currentPatient == null) return;
            _draftSaveCts?.Cancel();
            _draftSaveCts = new System.Threading.CancellationTokenSource();
            var cts = _draftSaveCts;
            _ = System.Threading.Tasks.Task.Delay(2000, cts.Token).ContinueWith(t =>
            {
                if (t.IsCanceled) return;
                _draftSvc.Save(_currentPatient?.DirectoryPath, BuildDraft());
            }, System.Threading.Tasks.TaskScheduler.Default);
        }

        /// <summary>Prend un snapshot de l'état courant pour persistance.</summary>
        private MedCompanion.Models.PremiereConsultationDraft BuildDraft() => new()
        {
            DateConsultation  = ConsultationDate,
            MotifDetecte      = _detectedMotif,
            AgeConfirme       = _confirmedAge,
            IsStructureFrozen = IsStructureFrozen,
            InterrogatoireState = _interrogatoireState.ToString(),
            EtapeActive       = IsInClinicalMode ? "clinical" : IsSynthesisMode ? "synthesis" : IsRestitutionMode ? "restitution" : IsFormulaireMode ? "formulaire" : "saisie",
            TranscriptionInput    = TranscriptionInput,
            ManualNotes           = ManualNotes,
            NoteContent           = NoteContent,
            ObservationsNarrative = ObservationsNarrative,
            SynthesisContent      = SynthesisContent,
            Blocs = InterrogatoireBlocks.Select(b => new MedCompanion.Models.BlocDraft
            {
                Key          = b.Key,
                FreeText     = b.FreeText,
                CoveredThemes = b.CoveredThemes.ToList(),
                IsHidden     = b.IsHidden,
            }).ToList(),
        };

        /// <summary>
        /// Restaure l'état de la 1ère consultation depuis un brouillon sauvegardé.
        /// Appelé depuis StartNewConsultation quand l'utilisateur choisit "Reprendre".
        /// </summary>
        private void RestoreFromDraft(MedCompanion.Models.PremiereConsultationDraft draft)
        {
            ConsultationDate             = draft.DateConsultation;
            _premiereConsultationFilePath = null;
            if (_currentPatient != null && !string.IsNullOrEmpty(_currentPatient.DirectoryPath))
            {
                var notesDir = Path.Combine(_currentPatient.DirectoryPath, ConsultationDate.Year.ToString(), "notes");
                var stamp = ConsultationDate.ToString("yyyy-MM-dd_HHmm");
                var potentialPath = Path.Combine(notesDir, $"{stamp}_consultation.md");
                if (File.Exists(potentialPath))
                    _premiereConsultationFilePath = potentialPath;
            }

            _noteSaved                   = !string.IsNullOrWhiteSpace(draft.NoteContent);
            _observationsNoteSaved       = !string.IsNullOrWhiteSpace(draft.ObservationsNarrative);
            IsEditingConsultation        = true;
            ExtractionStatus             = "";

            // Crée les blocs vierges (via InitInterrogatoireBlocks), puis on écrase leur contenu
            ConsultationType = ConsultationType.PremiereConsultation;

            // Restaurer le contenu des blocs
            foreach (var bd in draft.Blocs)
            {
                var block = InterrogatoireBlocks.FirstOrDefault(b => b.Key == bd.Key);
                if (block == null) continue;
                block.FreeText      = bd.FreeText;
                block.CoveredThemes = new System.Collections.Generic.List<string>(bd.CoveredThemes);
                block.IsHidden      = bd.IsHidden;
            }

            // Restaurer motif / âge sans repasser par les détecteurs
            if (!string.IsNullOrEmpty(draft.MotifDetecte))
                DetectedMotif = draft.MotifDetecte;
            if (draft.AgeConfirme.HasValue)
            {
                _isAgeConfirmed = true;
                _confirmedAge   = draft.AgeConfirme.Value;
                OnPropertyChanged(nameof(ConfirmedAge));
                OnPropertyChanged(nameof(HasConfirmedAge));
            }
            IsStructureFrozen = draft.IsStructureFrozen;

            // Restaurer textes
            TranscriptionInput    = draft.TranscriptionInput    ?? "";
            ManualNotes           = draft.ManualNotes           ?? "";
            NoteContent           = draft.NoteContent           ?? "";
            ObservationsNarrative = draft.ObservationsNarrative ?? "";
            SynthesisContent      = draft.SynthesisContent      ?? "";

            if (string.IsNullOrWhiteSpace(SynthesisContent) && _currentPatient != null && !string.IsNullOrEmpty(_currentPatient.DirectoryPath))
            {
                var synPath = Path.Combine(_currentPatient.DirectoryPath, "synthese", "synthese.md");
                if (File.Exists(synPath))
                {
                    try
                    {
                        var synRaw = File.ReadAllText(synPath, System.Text.Encoding.UTF8);
                        if (synRaw.StartsWith("---"))
                        {
                            int end = synRaw.IndexOf("---", 3);
                            if (end > 0) synRaw = synRaw.Substring(end + 3).TrimStart();
                        }
                        SynthesisContent = synRaw;
                    }
                    catch { }
                }
            }

            // Restaurer l'état de l'étape interrogatoire
            if (System.Enum.TryParse<InterrogatoireState>(draft.InterrogatoireState, out var iState))
            {
                _interrogatoireState = iState;
                if (iState == InterrogatoireState.FinalNote)
                    PopulateFinalNoteBlocks();
                OnPropertyChanged(nameof(IsInSaisieMode));
                OnPropertyChanged(nameof(IsInExtractionMode));
                OnPropertyChanged(nameof(IsInFinalNoteMode));
                OnPropertyChanged(nameof(CanExtract));
            }

            // Restaurer l'étape active (clinical / synthesis / restitution / formulaire / saisie)
            switch (draft.EtapeActive)
            {
                case "clinical":
                    if (_clinicalObservations.Cards.Count == 0)
                        InitializeClinicalObservations();
                    ResetWorkspaceModes();
                    IsInClinicalMode = true;
                    break;
                case "synthesis":
                    ResetWorkspaceModes();
                    IsSynthesisMode = true;
                    break;
                case "restitution":
                    ResetWorkspaceModes();
                    IsRestitutionMode = true;
                    break;
                case "formulaire":
                    ResetWorkspaceModes();
                    IsFormulaireMode = true;
                    break;
                default:
                    ResetWorkspaceModes();
                    break;
            }

            UpdateBlockCollections();
        }

        // ── Écran de choix de la 1ère consultation ─────────────────────────────
        //
        // Demandé le 28/09/2026 : cliquer « 1ère consultation » ne doit pas jeter directement
        // dans les étapes. On passe d'abord par un écran, dans la zone de travail, qui propose
        // ce qui a du sens : Commencer s'il n'y a rien en cours ; Poursuivre ou Recommencer
        // s'il y a une consultation commencée et pas terminée. Remplace une fenêtre Oui/Non
        // (« OUI reprendre, NON nouvelle ») où une erreur de bouton effaçait le brouillon.

        private bool _isChoixPremiereMode;
        public bool IsChoixPremiereMode
        {
            get => _isChoixPremiereMode;
            set
            {
                if (SetProperty(ref _isChoixPremiereMode, value))
                {
                    OnPropertyChanged(nameof(IsAccueilSeanceVisible));
                    OnPropertyChanged(nameof(IsTextBoxNormalVisible));
                }
            }
        }

        private bool _premiereEnCours;
        /// <summary>Une 1ère consultation commencée et non terminée existe (brouillon).</summary>
        public bool PremiereEnCours
        {
            get => _premiereEnCours;
            private set { if (SetProperty(ref _premiereEnCours, value)) OnPropertyChanged(nameof(PremiereAucune)); }
        }
        public bool PremiereAucune => !PremiereEnCours;

        private string _premiereEnCoursResume = "";
        /// <summary>« Commencée le 28/09/2026 — dernière étape : Observations cliniques ».</summary>
        public string PremiereEnCoursResume
        {
            get => _premiereEnCoursResume;
            private set => SetProperty(ref _premiereEnCoursResume, value);
        }

        private void OuvrirChoixPremiereConsultation()
        {
            var dir = _currentPatient?.DirectoryPath;

            // Une consultation ouverte à l'écran est d'abord mise à l'abri : sans ça, un clic sur
            // la frise en pleine séance perdait jusqu'aux 2 dernières secondes de saisie (la
            // sauvegarde du brouillon est différée) — et « Poursuivre » repartirait de plus loin.
            if (IsInterrogatoireMode && IsEditingConsultation && dir != null)
            {
                _draftSaveCts?.Cancel();
                _draftSvc.Save(dir, BuildDraft());
            }

            var draft = _draftSvc.HasDraft(dir) ? _draftSvc.Load(dir) : null;
            PremiereEnCours = draft != null;
            PremiereEnCoursResume = draft == null ? "" :
                $"Commencée le {draft.DateConsultation:dd/MM/yyyy} — dernière étape : {LibelleEtape(draft.EtapeActive)}";

            // Le type « Normal » masque la rangée des étapes et la saisie : on choisit AVANT.
            ResetWorkspaceModes();
            ConsultationType = ConsultationType.Normal;
            IsEditingConsultation = true;
            IsChoixPremiereMode = true;
        }

        private static string LibelleEtape(string? etape) => etape switch
        {
            "clinical"  => "Observations cliniques",
            "synthesis" => "Synthèse initiale",
            _           => "Interrogatoire"
        };

        private void CommencerPremiereConsultation()
        {
            IsChoixPremiereMode = false;
            DemarrerNouvellePremiereConsultation();
        }

        private void PoursuivrePremiereConsultation()
        {
            IsChoixPremiereMode = false;
            var draft = _draftSvc.Load(_currentPatient?.DirectoryPath);
            if (draft != null)
            {
                RestoreFromDraft(draft);
            }
            else
            {
                var premiereCard = ConsultationCards.FirstOrDefault(c => c.Type == "1ère consultation");
                if (premiereCard != null && File.Exists(premiereCard.FilePath))
                {
                    RestoreFromPremiereNoteFile(premiereCard.FilePath);
                }
                else
                {
                    DemarrerNouvellePremiereConsultation();
                }
            }
        }

        private void RestoreFromPremiereNoteFile(string filePath)
        {
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
            {
                DemarrerNouvellePremiereConsultation();
                return;
            }

            try
            {
                var content = File.ReadAllText(filePath, System.Text.Encoding.UTF8);
                ConsultationDate = ConsultationCardViewModel.ParseDate(Path.GetFileName(filePath));
                if (ConsultationDate == DateTime.MinValue)
                    ConsultationDate = File.GetLastWriteTime(filePath);

                _premiereConsultationFilePath = filePath;
                IsEditingConsultation = true;
                ConsultationType = ConsultationType.PremiereConsultation;

                string yaml = "";
                string body = content;
                if (content.StartsWith("---"))
                {
                    int end = content.IndexOf("---", 3);
                    if (end > 0)
                    {
                        yaml = content.Substring(3, end - 3);
                        body = content.Substring(end + 3).TrimStart();
                    }
                }

                var lines = body.Split('\n');
                var sbInt = new System.Text.StringBuilder();
                var sbObs = new System.Text.StringBuilder();
                string currentSection = "";

                foreach (var rawLine in lines)
                {
                    var line = rawLine.TrimEnd('\r');
                    if (line.Trim().Equals("## Interrogatoire", StringComparison.OrdinalIgnoreCase))
                    {
                        currentSection = "int";
                        continue;
                    }
                    if (line.Trim().Equals("## Observations cliniques", StringComparison.OrdinalIgnoreCase))
                    {
                        currentSection = "obs";
                        continue;
                    }
                    if (line.Trim().StartsWith("## "))
                    {
                        currentSection = "";
                    }

                    if (currentSection == "int") sbInt.AppendLine(line);
                    else if (currentSection == "obs") sbObs.AppendLine(line);
                }

                NoteContent = sbInt.ToString().Trim();
                ObservationsNarrative = sbObs.ToString().Trim();
                _noteSaved = !string.IsNullOrWhiteSpace(NoteContent);
                _observationsNoteSaved = !string.IsNullOrWhiteSpace(ObservationsNarrative);

                var blocksBlock = ExtractSubBlock(yaml, "interrogatoire_blocks_json: |");
                if (!string.IsNullOrEmpty(blocksBlock))
                {
                    try
                    {
                        var cleanJson = UnindentYamlBlock(blocksBlock);
                        var blocksData = System.Text.Json.JsonSerializer.Deserialize<List<PastBlockData>>(cleanJson);
                        if (blocksData != null)
                        {
                            foreach (var b in blocksData)
                            {
                                var block = InterrogatoireBlocks.FirstOrDefault(x => x.Key == b.Key || x.Title == b.Title);
                                if (block != null && !string.IsNullOrWhiteSpace(b.FreeText))
                                    block.FreeText = b.FreeText;
                            }
                        }
                    }
                    catch { }
                }

                var obsBlock = ExtractSubBlock(yaml, "clinical_observations_json: |");
                if (!string.IsNullOrEmpty(obsBlock))
                {
                    try
                    {
                        if (_clinicalObservations.Cards.Count == 0)
                            InitializeClinicalObservations();

                        var cleanJson = UnindentYamlBlock(obsBlock);
                        var obsData = System.Text.Json.JsonSerializer.Deserialize<List<PastObsCardData>>(cleanJson);
                        if (obsData != null)
                        {
                            foreach (var od in obsData)
                            {
                                var card = _clinicalObservations.Cards.FirstOrDefault(c => c.Title == od.Title);
                                if (card != null)
                                {
                                    if (!string.IsNullOrWhiteSpace(od.FreeText))
                                        card.FreeText = od.FreeText;
                                    if (od.SelectedOptions != null)
                                    {
                                        foreach (var opt in card.OptionItems)
                                            opt.IsSelected = od.SelectedOptions.Contains(opt.Label);
                                    }
                                }
                            }
                        }
                    }
                    catch { }
                }

                if (_currentPatient != null && !string.IsNullOrEmpty(_currentPatient.DirectoryPath))
                {
                    var synPath = Path.Combine(_currentPatient.DirectoryPath, "synthese", "synthese.md");
                    if (File.Exists(synPath))
                    {
                        try
                        {
                            var synRaw = File.ReadAllText(synPath, System.Text.Encoding.UTF8);
                            if (synRaw.StartsWith("---"))
                            {
                                int end = synRaw.IndexOf("---", 3);
                                if (end > 0) synRaw = synRaw.Substring(end + 3).TrimStart();
                            }
                            SynthesisContent = synRaw;
                        }
                        catch { }
                    }
                }

                UpdateBlockCollections();
            }
            catch
            {
                DemarrerNouvellePremiereConsultation();
            }
        }

        private void RecommencerPremiereConsultation()
        {
            // Recommencer efface ce qui a été saisi : c'est le seul choix irréversible de
            // l'écran, il est donc le seul à demander confirmation.
            var r = System.Windows.MessageBox.Show(
                "Recommencer efface la consultation en cours : interrogatoire, observations et " +
                "synthèse saisis jusqu'ici.\n\nRecommencer quand même ?",
                "Recommencer la 1ère consultation",
                System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Warning);
            if (r != System.Windows.MessageBoxResult.Yes) return;

            _draftSvc.Delete(_currentPatient?.DirectoryPath);
            IsChoixPremiereMode = false;
            DemarrerNouvellePremiereConsultation();
        }

        private void DemarrerNouvellePremiereConsultation()
        {
            _premiereConsultationFilePath = null;
            NoteContent = "";
            ObservationsNarrative = "";
            _noteSaved = false;
            _observationsNoteSaved = false;
            ConsultationType = ConsultationType.PremiereConsultation; // déclenche InitInterrogatoireBlocks
            ConsultationDate = DateTime.Now;
            IsEditingConsultation = true;
            // Nouvelle consultation : la restitution repart à blanc, même patient compris.
            ReinitialiserRestitution();
            ExtractionStatus = "";
        }

        /// <summary>
        /// Démarre une nouvelle consultation selon le type choisi dans le menu "+".
        /// </summary>
        private void StartNewConsultation(string type)
        {
            switch (type)
            {
                case "premiere":
                    // Plus de question Oui/Non en fenêtre : un écran de choix dans la zone de
                    // travail — Commencer, Poursuivre ou Recommencer (voir OuvrirChoixPremiere).
                    OuvrirChoixPremiereConsultation();
                    break;

                case "synthese_globale":
                    // Bascule en mode "Synthèse Globale" : ouvre le brouillon courant
                    // ou crée un nouveau brouillon v(N+1).
                    OuvrirSyntheseGlobale();
                    break;

                case "absent":
                case "absent_excuse":
                case "deplace":
                case "annule":
                case "liaison":
                case "note_liaison":
                    _ = CreerEvenementDossierAsync(type);
                    break;

                case "suivi":
                    // Question de rentrée : une consultation de suivi suppose quelqu'un en face,
                    // donc quelqu'un à qui demander la classe de cette année.
                    Services.ScolariteRentreeService.DemanderSiNecessaire(CurrentPatient?.DirectoryPath);

                    // Si une consultation de suivi est déjà en cours, proposer de la reprendre
                    if (HasSuiviInProgress)
                    {
                        var r = System.Windows.MessageBox.Show(
                            "Une consultation de suivi est déjà en cours avec du contenu non sauvegardé.\n\n" +
                            "OUI = Reprendre la consultation en cours\n" +
                            "NON = Démarrer une NOUVELLE consultation (le contenu en cours sera perdu)",
                            "Consultation en cours",
                            System.Windows.MessageBoxButton.YesNo,
                            System.Windows.MessageBoxImage.Question);
                        if (r == System.Windows.MessageBoxResult.Yes)
                        {
                            ResumeSuivi();
                            return;
                        }
                    }
                    Suivi.Reset();
                    // Reset des autres modes pour éviter toute superposition
                    ConsultationType = ConsultationType.Suivi;
                    ResetWorkspaceModes();
                    ConsultationType = ConsultationType.Suivi;
                    ConsultationDate = DateTime.Now;
                    IsEditingConsultation = true;
                    SuiviStatusMessage = "";
                    break;
            }
        }

        /// <summary>
        /// Détermine s'il y a une consultation en cours avec du contenu non sauvegardé.
        /// </summary>
        private bool HasUnsavedConsultation()
        {
            if (!IsInterrogatoireMode) return false;
            if (_noteSaved) return false;
            // Du contenu existe si transcription saisie ou au moins un bloc rempli
            return !string.IsNullOrWhiteSpace(TranscriptionInput)
                   || InterrogatoireBlocks.Any(b => !string.IsNullOrWhiteSpace(b.FreeText));
        }

        /// <summary>
        /// Supprime définitivement une évaluation après confirmation.
        /// Si c'était l'évaluation active, recharge l'état de l'EvaluationPhase pour libérer le slot.
        /// </summary>
        private void DeleteEvaluationCard(EvaluationCardViewModel card)
        {
            if (_evaluationPhaseService == null) return;

            var label = card.IsActive
                ? $"l'évaluation en cours (Étape {(int)card.EtapeCourante})"
                : $"l'évaluation clôturée le {card.DateCloture:dd/MM/yyyy}";

            var r = System.Windows.MessageBox.Show(
                $"Supprimer définitivement {label} ?\n\nCette action est irréversible.",
                "Supprimer l'évaluation",
                System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Warning);
            if (r != System.Windows.MessageBoxResult.Yes) return;

            if (!_evaluationPhaseService.Delete(card.FilePath))
            {
                System.Windows.MessageBox.Show(
                    "Le fichier d'évaluation n'a pas pu être supprimé.",
                    "Erreur",
                    System.Windows.MessageBoxButton.OK,
                    System.Windows.MessageBoxImage.Error);
                return;
            }

            // Recharge à la fois les cards de la frise ET les blocs de synthèse du dossier bleu
            // (si on a supprimé une éval clôturée, son bloc disparaît aussi).
            LoadEvaluationCards();
        }

        /// <summary>
        /// Ouvre une consultation passée (lecture). Bascule sur l'onglet Consultations du dossier.
        /// (La carte mentale viendra plus tard.)
        /// </summary>
        private void OpenPastConsultation(ConsultationCardViewModel card)
        {
            ResetWorkspaceModes();
            // Sort du mode édition pour revenir au hub
            IsEditingConsultation = false;

            OpenConsultationFileForReading(card.FilePath);

            // Affiche le dossier sur l'onglet Consultations dans le panneau de droite
            ActiveDossierTab = DossierTab.Consultations;
        }

        /// <summary>
        /// Positionne la pagination du dossier sur la note désignée et bascule en mode lecture
        /// (1ère consultation ou consultation classique selon le type YAML). Facteur commun entre
        /// <see cref="OpenPastConsultation"/> (clic sur la frise) et la clôture de la synthèse
        /// (Étape 3), qui doit rouvrir directement la même vue lecture — avec le bouton
        /// « Restitution 1er entretien » — au lieu de renvoyer sur un hub vide.
        /// </summary>
        private void OpenConsultationFileForReading(string? filePath)
        {
            if (string.IsNullOrEmpty(filePath)) return;

            var idx = -1;
            for (int i = 0; i < ConsultationNotes.Count; i++)
            {
                if (string.Equals(ConsultationNotes[i].FilePath, filePath, StringComparison.OrdinalIgnoreCase))
                {
                    idx = i;
                    break;
                }
            }
            if (idx < 0) return;

            _singlePageIndex = idx;
            _spreadIndex     = idx / 2;
            NotifyPageChange();
            NotifySpreadChange();

            SelectedPastConsultation = ConsultationNotes[idx];

            // Check if this is a first consultation
            try
            {
                var content = File.ReadAllText(filePath, System.Text.Encoding.UTF8);
                var yamlHeader = ExtractYamlHeader(content) ?? "";
                var yamlType = ParseYamlField(yamlHeader, "type");
                if (string.Equals(yamlType, "consultation-premiere", StringComparison.OrdinalIgnoreCase))
                {
                    var (_, body) = SplitFrontmatter(content);
                    IsReadingPastPremiereConsultationMode = true;
                    PastPremiereStep = 1;
                    LoadPastPremiereConsultationData(yamlHeader, body, filePath);
                }
                else
                {
                    IsReadingPastConsultationMode = true;
                }
            }
            catch
            {
                IsReadingPastConsultationMode = true;
            }
        }

        private static string? ExtractYamlHeader(string raw)
        {
            if (!raw.TrimStart().StartsWith("---")) return null;
            var first = raw.IndexOf("---", StringComparison.Ordinal);
            var second = raw.IndexOf("---", first + 3, StringComparison.Ordinal);
            if (second < 0) return null;
            return raw.Substring(first + 3, second - first - 3);
        }

        private static (string yaml, string body) SplitFrontmatter(string raw)
        {
            if (!raw.TrimStart().StartsWith("---")) return ("", raw);
            var firstEnd = raw.IndexOf('\n');
            if (firstEnd < 0) return ("", raw);
            var secondMarker = raw.IndexOf("---", firstEnd + 1, StringComparison.Ordinal);
            if (secondMarker < 0) return ("", raw);
            var yaml = raw.Substring(firstEnd + 1, secondMarker - firstEnd - 1);
            var body = raw.Substring(secondMarker + 3).TrimStart('\r', '\n');
            return (yaml, body);
        }

        private string? ParseYamlField(string yaml, string key)
        {
            if (string.IsNullOrEmpty(yaml)) return null;
            var m = System.Text.RegularExpressions.Regex.Match(yaml, $@"^\s*{System.Text.RegularExpressions.Regex.Escape(key)}\s*:\s*(.+?)\s*$", System.Text.RegularExpressions.RegexOptions.Multiline);
            if (!m.Success) return null;
            var val = m.Groups[1].Value.Trim();
            if (val.StartsWith("\"") && val.EndsWith("\"") && val.Length >= 2)
                val = val.Substring(1, val.Length - 2).Replace("\\\"", "\"");
            return val;
        }

        private double? ParseDoubleField(string yaml, string key)
        {
            var val = ParseYamlField(yaml, key);
            if (val != null && double.TryParse(val, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var d))
                return d;
            return null;
        }

        private string? ExtractSubBlock(string yaml, string sectionPrefix)
        {
            var lines = yaml.Replace("\r\n", "\n").Split('\n').ToList();
            int start = lines.FindIndex(l => l.TrimEnd() == sectionPrefix || l.TrimEnd().StartsWith(sectionPrefix));
            if (start < 0) return null;
            var sb = new StringBuilder();
            for (int i = start + 1; i < lines.Count; i++)
            {
                if (lines[i].Length > 0 && !char.IsWhiteSpace(lines[i][0])) break;
                sb.AppendLine(lines[i]);
            }
            return sb.ToString();
        }

        private string UnindentYamlBlock(string block)
        {
            var lines = block.Replace("\r\n", "\n").Split('\n');
            var sb = new StringBuilder();
            foreach (var line in lines)
            {
                var trimmed = line;
                if (trimmed.StartsWith("  "))
                    trimmed = trimmed.Substring(2);
                sb.AppendLine(trimmed);
            }
            return sb.ToString().Trim();
        }

        private void LoadPastPremiereConsultationData(string yaml, string body, string filePath)
        {
            _pastPremiereFilePath = filePath;
            IsEditingPastPremiere = false;

            string interrogatoireText = "";
            string observationsText = "";

            var lines = body.Replace("\r\n", "\n").Split('\n');
            string currentSection = "";
            var sbInt = new StringBuilder();
            var sbObs = new StringBuilder();

            foreach (var line in lines)
            {
                if (line.Trim().StartsWith("## Interrogatoire"))
                {
                    currentSection = "int";
                    continue;
                }
                else if (line.Trim().StartsWith("## Observations cliniques"))
                {
                    currentSection = "obs";
                    continue;
                }
                else if (line.Trim().StartsWith("## "))
                {
                    currentSection = "";
                }

                if (currentSection == "int")
                {
                    sbInt.AppendLine(line);
                }
                else if (currentSection == "obs")
                {
                    sbObs.AppendLine(line);
                }
            }

            interrogatoireText = sbInt.ToString().Trim();
            observationsText = sbObs.ToString().Trim();

            PastInterrogatoireText = interrogatoireText;
            PastObservationsNarrative = observationsText;

            PastInterrogatoireBlocks.Clear();
            PastClinicalCards.Clear();

            bool loadedBlocks = false;
            var blocksBlock = ExtractSubBlock(yaml, "interrogatoire_blocks_json: |");
            if (!string.IsNullOrEmpty(blocksBlock))
            {
                try
                {
                    var cleanJson = UnindentYamlBlock(blocksBlock);
                    var blocksData = System.Text.Json.JsonSerializer.Deserialize<List<PastBlockData>>(cleanJson);
                    if (blocksData != null)
                    {
                        foreach (var b in blocksData)
                        {
                            if (!string.IsNullOrWhiteSpace(b.FreeText))
                            {
                                PastInterrogatoireBlocks.Add(new PastInterrogatoireBlock
                                {
                                    Title = b.Title ?? b.Key,
                                    FreeText = b.FreeText
                                });
                            }
                        }
                        loadedBlocks = PastInterrogatoireBlocks.Count > 0;
                    }
                }
                catch { }
            }

            if (!loadedBlocks && !string.IsNullOrWhiteSpace(interrogatoireText))
            {
                PastInterrogatoireBlocks.Add(new PastInterrogatoireBlock
                {
                    Title = "Notes d'interrogatoire",
                    FreeText = interrogatoireText
                });
            }

            // Le corps du fichier découpe l'interrogatoire en sous-titres de même niveau
            // (## Âge, ## Motif de consultation…). Le balayage ci-dessus les prend pour la fin de
            // la section, si bien que le texte récupéré est vide dès qu'une note est réellement
            // remplie. Les blocs structurés sont la source fiable : on recompose à partir d'eux.
            if (PastInterrogatoireBlocks.Count > 0)
            {
                var sbRecompose = new StringBuilder();
                foreach (var bloc in PastInterrogatoireBlocks)
                {
                    if (string.IsNullOrWhiteSpace(bloc.FreeText)) continue;
                    sbRecompose.AppendLine($"## {bloc.Title}");
                    sbRecompose.AppendLine(bloc.FreeText.Trim());
                    sbRecompose.AppendLine();
                }
                var recompose = sbRecompose.ToString().Trim();
                if (!string.IsNullOrWhiteSpace(recompose))
                    PastInterrogatoireText = recompose;
            }

            bool loadedObs = false;
            var obsBlock = ExtractSubBlock(yaml, "clinical_observations_json: |");
            if (!string.IsNullOrEmpty(obsBlock))
            {
                try
                {
                    var cleanJson = UnindentYamlBlock(obsBlock);
                    var obsData = System.Text.Json.JsonSerializer.Deserialize<List<PastObsCardData>>(cleanJson);
                    if (obsData != null)
                    {
                        foreach (var c in obsData)
                        {
                            // Compat : nouveau format SelectedOptions[] prioritaire, sinon ancien SelectedOption
                            var selectedOpts = c.SelectedOptions?.Where(s => !string.IsNullOrWhiteSpace(s)).ToList()
                                ?? (string.IsNullOrEmpty(c.SelectedOption)
                                    ? new List<string>()
                                    : new List<string> { c.SelectedOption });
                            var carte = new PastClinicalCard
                            {
                                Title = c.Title ?? c.Branch,
                                SelectedOptions = selectedOpts,
                                FreeText = c.FreeText ?? ""
                            };
                            RemplirOptions(carte, c.Options);
                            PastClinicalCards.Add(carte);
                        }
                        loadedObs = PastClinicalCards.Count > 0;
                    }
                }
                catch { }
            }

            if (!loadedObs)
            {
                var standardBranches = new[]
                {
                    "Contact/Rapport", "Langage", "Compréhension", "Psychomotricité",
                    "Mimique & Regard", "Profil Cognitif estimé", "Humeur / Anxiété",
                    "Imaginaire / Jeu", "Rapport au cadre", "Vigilance protection"
                };
                foreach (var title in standardBranches)
                {
                    var carte = new PastClinicalCard
                    {
                        Title = title,
                        SelectedOptions = new List<string>(),
                        FreeText = ""
                    };
                    RemplirOptions(carte, null);
                    PastClinicalCards.Add(carte);
                }
            }

            if (CurrentPatient != null && !string.IsNullOrEmpty(CurrentPatient.DirectoryPath))
            {
                LoadPastSynthesisData(CurrentPatient.DirectoryPath);
                LoadPastRestitutionData(CurrentPatient.DirectoryPath);
                LoadPastFormulaireData(CurrentPatient.DirectoryPath);
            }
        }

        private void LoadPastRestitutionData(string patientDir)
        {
            PastRestitutionPdfPath = "";
            PastRestitutionHtmlPath = "";
            PastRestitutionDateText = "";
            PastRestitutionStatus = "";

            try
            {
                var baseDir = new DirectoryInfo(patientDir);
                var pdfFiles = baseDir.GetFiles("restitution_PremierEntretien*.pdf", SearchOption.AllDirectories)
                    .OrderByDescending(f => f.LastWriteTime)
                    .ToList();

                if (pdfFiles.Count > 0)
                {
                    var pdf = pdfFiles.First();
                    PastRestitutionPdfPath = pdf.FullName;
                    PastRestitutionDateText = $"Document généré le {pdf.LastWriteTime:dd/MM/yyyy à HH:mm}";
                    var html = Path.ChangeExtension(pdf.FullName, ".html");
                    if (File.Exists(html))
                    {
                        PastRestitutionHtmlPath = html;
                        TryExtractReviewFieldsFromHtml(html);
                    }
                    PastRestitutionStatus = "✅ Document de restitution prêt dans le dossier";
                }
                else
                {
                    PastRestitutionStatus = "Aucune restitution aux parents n'a encore été générée pour ce 1er entretien.";
                }
            }
            catch (Exception ex)
            {
                PastRestitutionStatus = $"Erreur : {ex.Message}";
            }
        }

        private void TryExtractReviewFieldsFromHtml(string htmlPath)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(ReviewIntro) && string.IsNullOrWhiteSpace(ReviewMotif))
                {
                    var raw = File.ReadAllText(htmlPath, System.Text.Encoding.UTF8);

                    var introMatch = System.Text.RegularExpressions.Regex.Match(raw, @"<div class=""intro-block"">\s*<p>(.*?)</p>", System.Text.RegularExpressions.RegexOptions.Singleline);
                    if (introMatch.Success)
                        ReviewIntro = System.Net.WebUtility.HtmlDecode(introMatch.Groups[1].Value.Trim());

                    var motifMatch = System.Text.RegularExpressions.Regex.Match(raw, @"<div class=""card-title"">Motif de consultation</div>\s*<div class=""card-body"">(.*?)</div>", System.Text.RegularExpressions.RegexOptions.Singleline);
                    if (motifMatch.Success)
                        ReviewMotif = System.Net.WebUtility.HtmlDecode(motifMatch.Groups[1].Value.Replace("<br/>", "\n").Replace("<p>", "").Replace("</p>", "\n").Trim());

                    var forcesMatch = System.Text.RegularExpressions.Regex.Match(raw, @"<div class=""card-title"">Ce qui fait sa force</div>\s*<div class=""card-body"">(.*?)</div>", System.Text.RegularExpressions.RegexOptions.Singleline);
                    if (forcesMatch.Success)
                    {
                        var lis = System.Text.RegularExpressions.Regex.Matches(forcesMatch.Groups[1].Value, @"<li>(.*?)</li>");
                        if (lis.Count > 0)
                            ReviewForces = string.Join("\n", lis.Cast<System.Text.RegularExpressions.Match>().Select(m => System.Net.WebUtility.HtmlDecode(m.Groups[1].Value.Trim())));
                    }

                    var defisMatch = System.Text.RegularExpressions.Regex.Match(raw, @"<div class=""card-title"">Ce que nous allons travailler</div>\s*<div class=""card-body"">(.*?)</div>", System.Text.RegularExpressions.RegexOptions.Singleline);
                    if (defisMatch.Success)
                    {
                        var lis = System.Text.RegularExpressions.Regex.Matches(defisMatch.Groups[1].Value, @"<li>(.*?)</li>");
                        if (lis.Count > 0)
                            ReviewDefis = string.Join("\n", lis.Cast<System.Text.RegularExpressions.Match>().Select(m => System.Net.WebUtility.HtmlDecode(m.Groups[1].Value.Trim())));
                    }
                }
            }
            catch { }
        }

        private void LoadPastFormulaireData(string patientDir)
        {
            PastFormulaireFilePath = "";
            PastFormulaireStatus = "";

            try
            {
                var baseDir = new DirectoryInfo(patientDir);
                var formFiles = baseDir.GetFiles("*formulaire*", SearchOption.AllDirectories)
                    .Where(f => f.Extension.ToLower() is ".pdf" or ".jpg" or ".jpeg" or ".png")
                    .OrderByDescending(f => f.LastWriteTime)
                    .ToList();

                if (formFiles.Count > 0)
                {
                    var form = formFiles.First();
                    PastFormulaireFilePath = form.FullName;
                    PastFormulaireStatus = $"Document : {form.Name} (archivé le {form.LastWriteTime:dd/MM/yyyy})";
                }
                else
                {
                    PastFormulaireStatus = "Aucun formulaire parents archivé dans ce dossier.";
                }
            }
            catch (Exception ex)
            {
                PastFormulaireStatus = $"Erreur : {ex.Message}";
            }
        }

        private void ReopenPastPremiereConsultation()
        {
            if (SelectedPastConsultation == null) return;

            var result = System.Windows.MessageBox.Show(
                "Voulez-vous rouvrir cette 1ère consultation en séance active ?\n\n" +
                "Vous retrouverez tous les outils de travail en direct (dictée vocale, extraction IA, questionnaire parents, restitution directe).\n\n" +
                "Lorsque vos modifications seront terminées, cliquez simplement sur « Terminer la séance » pour sauvegarder ou clôturer à nouveau.",
                "Rouvrir la 1ère consultation",
                System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Question);

            if (result != System.Windows.MessageBoxResult.Yes) return;

            var filePath = SelectedPastConsultation.FilePath;

            // Passer le statut du fichier à en_cours
            if (!string.IsNullOrEmpty(filePath) && File.Exists(filePath))
            {
                try
                {
                    var raw = File.ReadAllText(filePath, System.Text.Encoding.UTF8);
                    if (raw.Contains("statut: \"cloturee\""))
                    {
                        raw = raw.Replace("statut: \"cloturee\"", "statut: \"en_cours\"");
                        File.WriteAllText(filePath, raw, System.Text.Encoding.UTF8);
                    }
                }
                catch { }
            }

            var card = ConsultationCards.FirstOrDefault(c => string.Equals(c.FilePath, filePath, StringComparison.OrdinalIgnoreCase));
            if (card != null) card.IsCloturee = false;

            // Fermer le mode lecture passée
            IsReadingPastPremiereConsultationMode = false;
            IsReadingPastConsultationMode = false;
            IsEditingPastPremiere = false;
            SelectedPastConsultation = null;

            // Restaurer dans le plan de travail actif
            RestoreFromPremiereNoteFile(filePath);

            IsEditingConsultation = true;
            ConsultationType = ConsultationType.PremiereConsultation;
            InterrogatoireState = InterrogatoireState.Saisie;

            // Mettre à jour la frise
            RefreshFriseStages();
        }

        private async Task RegeneratePastRestitutionAsync()
        {
            try
            {
                IsRegeneratingPast = true;
                PastRestitutionStatus = "⏳ Régénération IA de la restitution en cours...";
                await GenerateRestitutionAsync();
                PastRestitutionStatus = "✏️ Restitution régénérée. Vous pouvez vérifier ou modifier les champs ci-dessous puis enregistrer le PDF.";
            }
            catch (Exception ex)
            {
                PastRestitutionStatus = $"❌ Erreur : {ex.Message}";
            }
            finally
            {
                IsRegeneratingPast = false;
            }
        }

        private async Task ConfirmPastRestitutionAsync()
        {
            try
            {
                PastRestitutionStatus = "⏳ Enregistrement et génération du PDF...";
                await ConfirmRestitutionAsync();
                if (_currentPatient != null && !string.IsNullOrEmpty(_currentPatient.DirectoryPath))
                {
                    LoadPastRestitutionData(_currentPatient.DirectoryPath);
                }
                PastRestitutionStatus = "✅ Nouveau PDF de restitution généré et enregistré dans le dossier patient.";
            }
            catch (Exception ex)
            {
                PastRestitutionStatus = $"❌ Erreur : {ex.Message}";
            }
        }

        private void LoadPastSynthesisData(string patientDir)
        {
            var synthesePath = Path.Combine(patientDir, "synthese", "synthese.md");
            if (File.Exists(synthesePath))
            {
                try
                {
                    var content = File.ReadAllText(synthesePath, System.Text.Encoding.UTF8);
                    var (yaml, body) = SplitFrontmatter(content);
                    PastSynthesisContent = body.Trim();
                    
                    PastInterrogatoireWeight = ParseDoubleField(yaml, "interrogatoire:") ?? 0.5;
                    PastObservationsWeight = ParseDoubleField(yaml, "observations:") ?? 0.8;
                    PastAverageWeight = ParseDoubleField(yaml, "moyenne:") ?? 0.65;
                    PastLLMJustification = ParseYamlField(yaml, "justification") ?? "";
                }
                catch
                {
                    PastSynthesisContent = "";
                }
            }
        }

        private async System.Threading.Tasks.Task SavePastPremiereAsync()
        {
            if (string.IsNullOrEmpty(_pastPremiereFilePath) || !File.Exists(_pastPremiereFilePath))
            {
                System.Windows.MessageBox.Show("Fichier de consultation introuvable.", "Erreur", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
                return;
            }

            try
            {
                // Lire le fichier original pour récupérer le YAML existant
                var originalContent = File.ReadAllText(_pastPremiereFilePath, System.Text.Encoding.UTF8);
                var origYaml = ExtractYamlHeader(originalContent) ?? "";

                var patientField = ParseYamlField(origYaml, "patient") ?? (CurrentPatient?.NomComplet ?? "");
                var dateField    = ParseYamlField(origYaml, "date")    ?? "";
                var titleField   = ParseYamlField(origYaml, "title")   ?? "1ère consultation";

                // Sérialiser les blocs interrogatoire édités
                var blocksDto = PastInterrogatoireBlocks.Select(b => new { key = b.Title, title = b.Title, freeText = b.FreeText }).ToList();
                var jsonBlocks = System.Text.Json.JsonSerializer.Serialize(blocksDto, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
                var jsonBlocksIndented = string.Join("\n  ", jsonBlocks.Split('\n'));

                // Sérialiser les cartes d'observations éditées
                // `options` en plus des retenues : c'est ce qui rendra la consultation corrigeable
                // la prochaine fois qu'on l'ouvrira, sans dépendre du catalogue par défaut.
                var obsDto = PastClinicalCards.Select(c => new
                {
                    title           = c.Title,
                    branch          = c.Title,
                    selectedOptions = c.SelectedOptions,
                    freeText        = c.FreeText,
                    options         = c.Options.Select(o => o.Label).ToList()
                }).ToList();
                var jsonObs = System.Text.Json.JsonSerializer.Serialize(obsDto, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
                var jsonObsIndented = string.Join("\n  ", jsonObs.Split('\n'));

                // Reconstruire le body markdown
                var body = new StringBuilder();
                body.AppendLine("## Interrogatoire");
                foreach (var b in PastInterrogatoireBlocks)
                {
                    if (!string.IsNullOrWhiteSpace(b.FreeText))
                    {
                        body.AppendLine($"### {b.Title}");
                        body.AppendLine(b.FreeText);
                        body.AppendLine();
                    }
                }
                body.AppendLine();
                body.AppendLine("## Observations cliniques");
                if (!string.IsNullOrWhiteSpace(PastObservationsNarrative))
                    body.AppendLine(PastObservationsNarrative);

                var newContent = $"---\npatient: \"{patientField}\"\ndate: \"{dateField}\"\ntype: \"consultation-premiere\"\nsource: \"MedCompanion\"\ntitle: \"{titleField}\"\ninterrogatoire_blocks_json: |\n  {jsonBlocksIndented}\nclinical_observations_json: |\n  {jsonObsIndented}\n---\n\n{body.ToString().TrimEnd()}\n";

                await File.WriteAllTextAsync(_pastPremiereFilePath, newContent, System.Text.Encoding.UTF8);

                // Sauvegarder la synthèse si modifiée
                if (CurrentPatient != null && !string.IsNullOrEmpty(PastSynthesisContent))
                {
                    var synthesePath = Path.Combine(CurrentPatient.DirectoryPath, "synthese", "synthese.md");
                    if (File.Exists(synthesePath))
                    {
                        var synContent = File.ReadAllText(synthesePath, System.Text.Encoding.UTF8);
                        var (synYaml, _) = SplitFrontmatter(synContent);
                        var newSynContent = $"---\n{synYaml.Trim()}\n---\n\n{PastSynthesisContent.Trim()}\n";
                        await File.WriteAllTextAsync(synthesePath, newSynContent, System.Text.Encoding.UTF8);
                    }
                }

                IsEditingPastPremiere = false;
                System.Windows.MessageBox.Show("Consultation sauvegardée.", "Enregistrement", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show($"Erreur lors de la sauvegarde : {ex.Message}", "Erreur", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
            }
        }

        private class PastBlockData
        {
            public string Key { get; set; } = "";
            public string Title { get; set; } = "";
            public string FreeText { get; set; } = "";
        }

        /// <summary>
        /// Catalogue par défaut des qualificatifs, par axe. Sert de repli pour les consultations
        /// enregistrées avant que la liste des options proposables ne soit persistée — sans quoi
        /// leurs cartes ne seraient pas corrigeables, seulement relisibles.
        /// Volontairement aligné sur <see cref="InitializeClinicalObservations"/>.
        /// </summary>
        /// <summary>
        /// Axes standards, dans l'ordre, avec la branche que le générateur de suggestions utilise
        /// pour se repérer dans sa réponse JSON. Vigilance est exclue : elle reste toujours à la
        /// main du médecin et n'est jamais proposée par le modèle.
        /// </summary>
        private static readonly (ClinicalObservationBranch Branche, string Titre)[] AxesStandard =
        {
            (ClinicalObservationBranch.Contact,        "Contact/Rapport"),
            (ClinicalObservationBranch.Langage,        "Langage"),
            (ClinicalObservationBranch.Comprehension,  "Compréhension"),
            (ClinicalObservationBranch.Psychomotricite,"Psychomotricité"),
            (ClinicalObservationBranch.MimiquRegard,   "Mimique & Regard"),
            (ClinicalObservationBranch.ProfilCognitif, "Profil Cognitif estimé"),
            (ClinicalObservationBranch.HumeurAnxiete,  "Humeur / Anxiété"),
            (ClinicalObservationBranch.ImaginaireJeu,  "Imaginaire / Jeu"),
            (ClinicalObservationBranch.RapportCadre,   "Rapport au cadre"),
        };

        private static readonly Dictionary<string, string[]> OptionsParDefaut = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Contact/Rapport"]        = new[] { "Bon", "Distant", "Fuyant", "Adhésif", "Instable" },
            ["Langage"]                = new[] { "Adapté", "Riche", "Pauvre/Immaturité", "Inexistant" },
            ["Compréhension"]          = new[] { "Adaptée", "Limitée", "Consignes simples uniquement" },
            ["Psychomotricité"]        = new[] { "Harmonieuse", "Instabilité motrice", "Inhibition", "Maladresse" },
            ["Mimique & Regard"]       = new[] { "Riche", "Pauvre", "Fuyant", "Soutenu" },
            ["Profil Cognitif estimé"] = new[] { "Adapté à l'âge", "Immaturité", "Décalage net" },
            ["Humeur / Anxiété"]       = new[] { "Stable", "Anxieuse", "Triste", "Irritable", "Labile" },
            ["Imaginaire / Jeu"]       = new[] { "Riche", "Pauvre", "Répétitif", "Absent" },
            ["Rapport au cadre"]       = new[] { "Bien intégré", "Testé", "Opposition", "Refus" },
            ["Vigilance protection"]   = new[] { "Pas de signe inquiétant", "Signe à surveiller", "Signalement à envisager" },
        };

        /// <summary>
        /// Catalogue de repli pour un axe, tolérant sur l'écriture du titre : les notes déjà
        /// enregistrées portent « Contact / Rapport » là où le catalogue dit « Contact/Rapport »,
        /// et une comparaison stricte renverrait une liste vide — donc un mode correction sans
        /// rien à cocher.
        /// </summary>
        private static IReadOnlyList<string> CatalogueParDefaut(string titre)
        {
            if (string.IsNullOrWhiteSpace(titre)) return Array.Empty<string>();

            var cible = new string(titre.Where(c => !char.IsWhiteSpace(c)).ToArray());
            foreach (var paire in OptionsParDefaut)
            {
                var cle = new string(paire.Key.Where(c => !char.IsWhiteSpace(c)).ToArray());
                if (string.Equals(cle, cible, StringComparison.OrdinalIgnoreCase))
                    return paire.Value;
            }
            return Array.Empty<string>();
        }

        /// <summary>
        /// Alimente les options cochables d'une carte relue. Une option retenue mais absente de la
        /// liste proposable y est réinjectée : le modèle renomme parfois les qualificatifs d'une
        /// consultation à l'autre, et une case cochée ne doit jamais disparaître de l'écran au
        /// prétexte qu'elle n'est plus au catalogue.
        /// </summary>
        private static void RemplirOptions(PastClinicalCard carte, List<string>? optionsEnregistrees)
        {
            var proposables = optionsEnregistrees?.Where(o => !string.IsNullOrWhiteSpace(o)).ToList();

            if (proposables == null || proposables.Count == 0)
                proposables = CatalogueParDefaut(carte.Title).ToList();

            foreach (var retenue in carte.SelectedOptions)
                if (!proposables.Contains(retenue, StringComparer.OrdinalIgnoreCase))
                    proposables.Add(retenue);

            carte.Options.Clear();
            foreach (var label in proposables)
            {
                var option = new PastClinicalOption
                {
                    Label = label,
                    IsSelected = carte.SelectedOptions.Contains(label, StringComparer.OrdinalIgnoreCase)
                };
                option.Change = carte.SyncSelectionDepuisOptions;
                carte.Options.Add(option);
            }
        }

        private class PastObsCardData
        {
            public string Branch { get; set; } = "";
            public string Title { get; set; } = "";
            public List<string>? SelectedOptions { get; set; }   // nouveau format multi-select
            public string? SelectedOption { get; set; }           // ancien format (compat lecture)
            public string FreeText { get; set; } = "";

            /// <summary>
            /// Qualificatifs PROPOSABLES de l'axe, et non seulement les retenus. Nécessaire pour
            /// pouvoir corriger une consultation relue : sans cette liste, on ne peut rien rendre
            /// cliquable. Absent des notes antérieures, qui retombent sur le catalogue par défaut.
            /// </summary>
            public List<string>? Options { get; set; }
        }

        private void DeleteConsultationCard(ConsultationCardViewModel card)
        {
            var r = System.Windows.MessageBox.Show(
                $"Supprimer définitivement la consultation/note \"{card.Title}\" ?\n\nCette action est irréversible.",
                "Supprimer la consultation",
                System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Warning);
            if (r != System.Windows.MessageBoxResult.Yes) return;

            try
            {
                if (File.Exists(card.FilePath))
                {
                    File.Delete(card.FilePath);
                }
                
                // Si la note supprimée est celle qu'on était en train de lire, fermer le mode lecture
                if (SelectedPastConsultation != null && string.Equals(SelectedPastConsultation.FilePath, card.FilePath, StringComparison.OrdinalIgnoreCase))
                {
                    ResetWorkspaceModes();
                }

                // Rafraîchir les notes et les cartes
                _ = RefreshConsultationNotesAsync();
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show(
                    $"Erreur lors de la suppression de la note : {ex.Message}",
                    "Erreur",
                    System.Windows.MessageBoxButton.OK,
                    System.Windows.MessageBoxImage.Error);
            }
        }

        private void DeleteSelectedPastConsultation()
        {
            if (SelectedPastConsultation == null) return;
            
            var r = System.Windows.MessageBox.Show(
                $"Supprimer définitivement la consultation/note \"{SelectedPastConsultation.Title}\" ?\n\nCette action est irréversible.",
                "Supprimer la consultation",
                System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Warning);
            if (r != System.Windows.MessageBoxResult.Yes) return;

            try
            {
                var path = SelectedPastConsultation.FilePath;
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
                
                ResetWorkspaceModes();
                _ = RefreshConsultationNotesAsync();
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show(
                    $"Erreur lors de la suppression de la note : {ex.Message}",
                    "Erreur",
                    System.Windows.MessageBoxButton.OK,
                    System.Windows.MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// V0c : Met à jour les collections Active/Completed
        /// appelée après chaque changement de bloc (progression, masquage)
        /// </summary>
        private void UpdateBlockCollections()
        {
            _activeBlocks.Clear();
            _completedBlocks.Clear();

            foreach (var block in InterrogatoireBlocks.Where(b => !b.IsHidden))
            {
                if (block.IsCompleted)
                    _completedBlocks.Add(block);
                else
                    _activeBlocks.Add(block);
            }

            OnPropertyChanged(nameof(ActiveBlocks));
            OnPropertyChanged(nameof(CompletedBlocks));

            // V0c : Geler structure quand age ET motif à 100%
            CheckAndFreezeStructureIfReady();
        }

        /// <summary>
        /// V0c : Gèle la structure dès que les deux blocs clés (age + motif) sont à 100%
        /// plutôt que d'attendre un timer arbitraire.
        /// </summary>
        private void CheckAndFreezeStructureIfReady()
        {
            if (IsStructureFrozen) return;

            var ageBlock = InterrogatoireBlocks.FirstOrDefault(b => b.Key == "age");
            var motifBlock = InterrogatoireBlocks.FirstOrDefault(b => b.Key == "motif");

            if (ageBlock?.IsCompleted == true && motifBlock?.IsCompleted == true)
            {
                IsStructureFrozen = true;
                System.Diagnostics.Debug.WriteLine("[V0c] Structure gelée : age + motif à 100%");
            }
        }

        // ── Gestion de l'âge confirmé ────────────────────────────────────────

        /// <summary>
        /// Appelé quand l'âge du patient est confirmé.
        /// Logique « soustraction » : tous les blocs sont déjà présents — on masque
        /// uniquement ceux dont la tranche d'âge ne correspond pas (puberté, adolescence…).
        /// </summary>
        private void OnAgeConfirmed(int ageYears)
        {
            ApplyAutoHideRules(ageYears);
            System.Diagnostics.Debug.WriteLine($"[Blocks] Âge confirmé ({ageYears}) — règles d'auto-masquage appliquées.");
        }

        // ── Gestion du motif détecté ──────────────────────────────────────────

        /// <summary>
        /// Appelé quand le motif principal est détecté (one-shot).
        /// Logique « soustraction » : tous les blocs sont déjà visibles dès le départ.
        /// On masque automatiquement ceux incompatibles avec l'âge (ex. puberté si &lt; 9 ans).
        /// Le médecin peut toujours réafficher manuellement via le bouton 👁.
        /// </summary>
        private void OnMotifDetected(string motif)
        {
            Dispatch(() =>
            {
                DetectedMotif = motif;

                if (_confirmedAge.HasValue)
                    ApplyAutoHideRules(_confirmedAge.Value);

                BlockSuggestions.Clear();
                OnPropertyChanged(nameof(HasBlockSuggestions));
                IsStructureFrozen = true;
                System.Diagnostics.Debug.WriteLine("[Blocks] Motif détecté, structure gelée.");
            });
        }

        /// <summary>
        /// Masque les blocs incompatibles avec l'âge du patient (règles conservatrices).
        /// </summary>
        private void ApplyAutoHideRules(int ageYears)
        {
            var hideKeys = _blockSetResolver.GetAutoHideKeys(ageYears);
            foreach (var block in InterrogatoireBlocks)
            {
                if (hideKeys.Contains(block.Key) && !block.IsHidden)
                    block.IsHidden = true;
            }
            UpdateBlockCollections();
        }

        // ── V0b : Accept/Dismiss chips ────────────────────────────────────────

        /// <summary>
        /// Accepte un chip : ajoute le bloc et pré-remplit avec le contexte existant.
        /// </summary>
        internal async Task AcceptBlockSuggestionAsync(BlockSuggestion suggestion)
        {
            var definition = _blockSetResolver.GetByKey(suggestion.BlockKey);
            if (definition == null) return;

            suggestion.IsAccepted = true;

            // Ajouter le bloc
            var newBlock = ConsultationBlockViewModel.FromDefinition(definition);
            InterrogatoireBlocks.Add(newBlock);

            // Pré-remplir si un LLM est disponible
            if (_llmService != null)
            {
                ExtractionStatus = $"⟳ Pré-remplissage {definition.Title}...";
                var (ok, prefillText, themes) = await _blockPrefiller.PrefillAsync(
                    _llmService, definition, InterrogatoireBlocks.Where(b => b.Key != definition.Key));

                if (ok && !string.IsNullOrWhiteSpace(prefillText))
                {
                    Dispatch(() =>
                    {
                        newBlock.AppendText(prefillText);
                        foreach (var theme in themes)
                            newBlock.AddTheme(theme);
                        ExtractionStatus = $"✓ {definition.Title} pré-rempli.";
                    });
                }
                else
                {
                    Dispatch(() => ExtractionStatus = $"✓ {definition.Title} ajouté.");
                }
            }

            // Retirer le chip de la liste
            var chipVm = BlockSuggestions.FirstOrDefault(c => c.Suggestion.BlockKey == suggestion.BlockKey);
            if (chipVm != null)
                BlockSuggestions.Remove(chipVm);
            OnPropertyChanged(nameof(HasBlockSuggestions));
        }

        /// <summary>
        /// Rejette un chip : le retire de la liste sans ajouter le bloc.
        /// </summary>
        internal void DismissBlockSuggestion(BlockSuggestion suggestion)
        {
            suggestion.IsDismissed = true;
            var chipVm = BlockSuggestions.FirstOrDefault(c => c.Suggestion.BlockKey == suggestion.BlockKey);
            if (chipVm != null)
                BlockSuggestions.Remove(chipVm);
            OnPropertyChanged(nameof(HasBlockSuggestions));
        }

        private bool _noteSaved = false;

        /// <summary>
        /// Chemin du fichier de la 1ère consultation en cours. Null tant qu'aucune sauvegarde n'a eu lieu.
        /// Réutilisé entre Interrogatoire et Observations pour produire UNE SEULE note avec 2 sections.
        /// </summary>
        private string? _premiereConsultationFilePath;

        /// <summary>
        /// Écrit (ou réécrit) le fichier unique de la 1ère consultation avec les sections
        /// Interrogatoire et Observations actuellement remplies.
        /// </summary>
        /// <summary>
        /// Réécrit le fichier unifié de la 1ère consultation (Interrogatoire + Observations,
        /// selon ce qui est déjà rempli au moment de l'appel).
        ///
        /// Ne déclenche PAS l'analyse d'urgence elle-même : cette méthode est appelée à la fois
        /// après l'Interrogatoire (Observations encore vides) et après les Observations — la
        /// déclencher ici l'aurait fait tourner deux fois, une première fois sur un texte partiel.
        /// Le contenu écrit est renvoyé pour que l'appelant décide, au bon moment, avec le dossier
        /// complet.
        /// </summary>
        private async Task<(bool ok, string? err, string? content)> WritePremiereConsultationFileAsync(bool isCloturee = false)
        {
            if (CurrentPatient == null || string.IsNullOrEmpty(CurrentPatient.DirectoryPath))
                return (false, "Patient non disponible", null);

            try
            {
                var notesDir = Path.Combine(CurrentPatient.DirectoryPath,
                    ConsultationDate.Year.ToString(), "notes");
                Directory.CreateDirectory(notesDir);

                // Créer le chemin une seule fois (basé sur ConsultationDate)
                if (string.IsNullOrEmpty(_premiereConsultationFilePath))
                {
                    var stamp = ConsultationDate.ToString("yyyy-MM-dd_HHmm");
                    _premiereConsultationFilePath = Path.Combine(notesDir, $"{stamp}_consultation.md");
                }

                // Construire le contenu unifié
                var body = new System.Text.StringBuilder();
                body.AppendLine($"# 1ère consultation — {ConsultationDate:dd/MM/yyyy}");
                body.AppendLine();

                if (!string.IsNullOrWhiteSpace(NoteContent))
                {
                    body.AppendLine("## Interrogatoire");
                    body.AppendLine();
                    body.AppendLine(NoteContent.Trim());
                    body.AppendLine();
                }

                if (!string.IsNullOrWhiteSpace(ObservationsNarrative))
                {
                    body.AppendLine("## Observations cliniques");
                    body.AppendLine();
                    body.AppendLine(ObservationsNarrative.Trim());
                }

                var jsonBlocks = System.Text.Json.JsonSerializer.Serialize(InterrogatoireBlocks.Select(b => new { b.Key, b.FreeText, b.Title }));
                var jsonObs = System.Text.Json.JsonSerializer.Serialize(ClinicalObservations.Cards.Select(c => new
                {
                    Branch = c.Branch.ToString(),
                    c.Title,
                    SelectedOptions = c.OptionItems.Where(o => o.IsSelected).Select(o => o.Label).ToList(),
                    // Le catalogue proposé, pas seulement ce qui a été retenu : sans lui, la
                    // relecture n'a plus rien à recocher et le mode correction est vide.
                    Options = c.OptionItems.Select(o => o.Label).ToList(),
                    c.FreeText
                }));
                var jsonBlocksIndented = string.Join("\n  ", jsonBlocks.Split('\n'));
                var jsonObsIndented = string.Join("\n  ", jsonObs.Split('\n'));

                var statutStr = isCloturee ? "cloturee" : "en_cours";
                var content = $@"---
patient: ""{CurrentPatient.NomComplet}""
date: ""{ConsultationDate:yyyy-MM-ddTHH:mm}""
type: ""consultation-premiere""
source: ""MedCompanion""
title: ""1ère consultation""
statut: ""{statutStr}""
cloturee: {isCloturee.ToString().ToLowerInvariant()}
interrogatoire_blocks_json: |
  {jsonBlocksIndented}
clinical_observations_json: |
  {jsonObsIndented}
---

{body.ToString().TrimEnd()}
";
                File.WriteAllText(_premiereConsultationFilePath, content, System.Text.Encoding.UTF8);
                await RefreshConsultationNotesAsync();
                RaiseNoteSavedToPatient();
                return (true, null, content);
            }
            catch (Exception ex)
            {
                return (false, ex.Message, null);
            }
        }

        // Extraction
        private string _extractionStatus = "";
        public string ExtractionStatus
        {
            get => _extractionStatus;
            set => SetProperty(ref _extractionStatus, value);
        }

        private async Task ExtractInterrogatoireAsync()
        {
            if (_llmService == null || (string.IsNullOrWhiteSpace(TranscriptionInput) && string.IsNullOrWhiteSpace(ManualNotes)))
                return;

            InterrogatoireState = InterrogatoireState.Extraction;

            await PreparerModeleAsync("interrogatoire_extraction", s => ExtractionStatus = s);

            ExtractionStatus = "Extraction en cours...";

            // Les clés des blocs affichés ferment la liste des valeurs possibles côté schéma : une
            // clé inventée par le modèle serait sinon ignorée sans bruit par la boucle ci-dessous.
            var (ok, result, err) = await _extractor.ExtractAsync(
                _llmService, TranscriptionInput, ManualNotes,
                InterrogatoireBlocks.Select(b => b.Key));

            if (!ok || result == null)
            {
                ExtractionStatus = $"Erreur : {err}";
                InterrogatoireState = InterrogatoireState.Saisie;
                return;
            }

            // Reset complet des blocs avant d'appliquer.
            foreach (var block in InterrogatoireBlocks)
                block.Reset();

            // Les citations suivent le même reset : une extraction relancée remplace la précédente,
            // elle ne s'y ajoute pas — sinon la même phrase apparaîtrait en double à chaque essai.
            VerbatimQuotes.Clear();
            foreach (var q in result.Verbatim.Take(InterrogatoireExtractorService.MaxVerbatim))
                if (!string.IsNullOrWhiteSpace(q.Citation)) VerbatimQuotes.Add(q);

            // Appliquer les mises à jour aux ViewModels des blocs
            foreach (var update in result.Updates)
            {
                var blockVm = InterrogatoireBlocks.FirstOrDefault(b => b.Key == update.BlockKey);
                if (blockVm == null) continue;

                if (!string.IsNullOrWhiteSpace(update.AppendText))
                    blockVm.AppendText(update.AppendText);

                foreach (var theme in update.NewThemes)
                    blockVm.AddTheme(theme);
            }
            UpdateBlockCollections(); // V0c : mettre à jour Active/Completed

            // Confirmation de l'âge via le bloc "age" dédié (thème "age" extrait par le LLM).
            // Tant que ce n'est pas confirmé, les règles d'auto-masquage basées sur l'âge ne
            // s'appliquent pas (la DOB du profil peut être erronée). Auparavant vérifié après
            // chaque segment pendant la dictée ; maintenant une seule fois à la fin, l'extraction
            // par segment ayant été retirée pour que Gemma ne se dispute plus la VRAM avec
            // Whisper pendant l'enregistrement.
            if (!_isAgeConfirmed)
            {
                var ageBlock = InterrogatoireBlocks.FirstOrDefault(b => b.Key == "age");
                if (ageBlock != null && ageBlock.CoveredThemes.Contains("age"))
                {
                    _isAgeConfirmed = true;

                    // Extraire l'âge numérique mentionné ("10 ans", "âgé de 7 ans", etc.)
                    var ageText = ageBlock.FreeText ?? "";
                    var m = System.Text.RegularExpressions.Regex.Match(
                        ageText, @"\b(\d+)\s*ans?\b",
                        System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    if (m.Success && int.TryParse(m.Groups[1].Value, out var ag))
                        _ageFromInterrogatoire = ag;

                    OnPropertyChanged(nameof(HasConfirmedAge));
                    if (_confirmedAge.HasValue) ApplyAutoHideRules(_confirmedAge.Value);
                    System.Diagnostics.Debug.WriteLine($"[Blocks] Âge confirmé via interrogatoire ({_ageFromInterrogatoire} ans mentionnés, {_confirmedAge} ans DDN).");
                }
            }

            // V0b : vérifier si le motif principal est détecté
            _motifDetector.CheckForMotif(InterrogatoireBlocks);

            // Construire la note finale
            var blocks = InterrogatoireBlocks.Select(vm => new ConsultationBlock
            {
                Key = vm.Key, Title = vm.Title, FreeText = vm.FreeText,
                ExpectedThemes = vm.ExpectedThemes, CoveredThemes = vm.CoveredThemes
            }).ToList();

            NoteContent = InterrogatoireExtractorService.BuildFinalNote(blocks, ConsultationDate, VerbatimQuotes);
            ExtractionStatus = "Extraction terminée.";
            InterrogatoireState = InterrogatoireState.FinalNote;
            ScheduleDraftSave();
            System.Windows.Application.Current?.Dispatcher.InvokeAsync(
                System.Windows.Input.CommandManager.InvalidateRequerySuggested);

            // Déclencher automatiquement l'assistant de complétude du contexte à la fin de l'extraction
            await TriggerContextCompletionAssistantAsync();

            // Passe qualité en arrière-plan (non bloquante)
            _ = RunQualityCheckAsync(NoteContent);
        }

        // ── Contrôle qualité ─────────────────────────────────────────────────

        public ObservableCollection<QualityIssueViewModel> QualityIssues { get; } = new();

        private bool _isRunningQualityCheck;
        public bool IsRunningQualityCheck
        {
            get => _isRunningQualityCheck;
            set { if (SetProperty(ref _isRunningQualityCheck, value)) OnPropertyChanged(nameof(HasQualityIssues)); }
        }

        public bool HasQualityIssues => QualityIssues.Count > 0 || IsRunningQualityCheck;

        private async Task RunQualityCheckAsync(string noteContent)
        {
            if (_llmService == null) return;
            Dispatch(() => { IsRunningQualityCheck = true; QualityIssues.Clear(); });

            var issues = await _qualityChecker.CheckAsync(_llmService, noteContent);

            Dispatch(() =>
            {
                IsRunningQualityCheck = false;
                QualityIssues.Clear();
                foreach (var issue in issues)
                    QualityIssues.Add(new QualityIssueViewModel(issue, this));
                OnPropertyChanged(nameof(HasQualityIssues));
            });
        }

        internal void ApplyQualityIssue(QualityIssue issue)
        {
            // La note finale est désormais éditée par cartouches : on applique la correction
            // directement dans le FreeText du (des) bloc(s) qui contient le texte d'origine,
            // puis on régénère NoteContent pour rester cohérent (contrôle qualité, sauvegarde).
            if (!string.IsNullOrEmpty(issue.Original))
            {
                foreach (var block in InterrogatoireBlocks)
                {
                    if (!string.IsNullOrEmpty(block.FreeText) &&
                        block.FreeText.Contains(issue.Original, System.StringComparison.OrdinalIgnoreCase))
                    {
                        block.FreeText = block.FreeText.Replace(issue.Original, issue.Suggestion,
                            System.StringComparison.OrdinalIgnoreCase);
                    }
                }
            }
            RebuildNoteContentFromBlocks();
        }

        internal void DismissQualityIssue(QualityIssueViewModel vm)
        {
            QualityIssues.Remove(vm);
            OnPropertyChanged(nameof(HasQualityIssues));
        }

        // Helper commun pour l'assistant de complétude
        private async Task TriggerContextCompletionAssistantAsync()
        {
            if (_contextCompletionChecked)
                return;

            var age = _confirmedAge ?? CurrentPatient?.Age;
            var needsFullContext = age.HasValue && age.Value >= 3 && age.Value <= 11;

            // Discordance âge : DDN absente OU âge interrogatoire ≠ âge calculé DDN
            var hasDob = !string.IsNullOrEmpty(CurrentPatient?.Dob);
            var ageDiscrepancy = _ageFromInterrogatoire.HasValue
                                 && _ageFromInterrogatoire.Value != (_confirmedAge ?? -999);
            var needsAgeCheck = !hasDob || ageDiscrepancy;

            if (!needsAgeCheck && !needsFullContext)
                return;

            // Couvre toute la fenêtre à risque : appel LLM d'audit (avant l'ouverture de la
            // popup), la popup elle-même, et la fusion des faits vérifiés dans les blocs après
            // sa fermeture. Le bouton Sauvegarder reste désactivé sur tout ce trajet.
            IsFinalNoteBusy = true;
            System.Windows.Input.CommandManager.InvalidateRequerySuggested();
            try
            {
                var oldStatus = ExtractionStatus;
                ExtractionStatus = "Vérification de la complétude du contexte patient...";

                MedCompanion.Services.Restitutions.PatientContextDetails prefilled;

                // Extraction LLM complète uniquement pour les 3-11 ans
                if (needsFullContext && _llmService != null)
                {
                    var auditor = new MedCompanion.Services.Restitutions.PatientContextAuditService();
                    prefilled = await auditor.ExtractContextAsync(_llmService, NoteContent);

                    // Fusionner avec les données existantes de patient.json s'il y en a
                    if (_patientIndex != null && CurrentPatient != null)
                    {
                        var adminMeta = _patientIndex.GetMetadata(CurrentPatient.Id);
                        if (adminMeta != null)
                        {
                            if (string.IsNullOrEmpty(prefilled.Ecole) && !string.IsNullOrEmpty(adminMeta.Ecole))
                                prefilled.Ecole = adminMeta.Ecole;
                            if (string.IsNullOrEmpty(prefilled.Classe) && !string.IsNullOrEmpty(adminMeta.Classe))
                                prefilled.Classe = adminMeta.Classe;
                        }
                    }
                }
                else
                {
                    prefilled = new MedCompanion.Services.Restitutions.PatientContextDetails();
                }

                // Renseigner la section vérification d'âge
                prefilled.ShowFullContext    = needsFullContext;
                prefilled.AgeCalcule        = _confirmedAge;
                prefilled.AgeInterrogatoire = _ageFromInterrogatoire;
                prefilled.DateNaissanceActuelle = CurrentPatient?.Dob;
                prefilled.HasAgeDiscrepancy = ageDiscrepancy;
                prefilled.NeedsDobEntry     = !hasDob;

                // Ouvrir la boîte de dialogue WPF modale sur le thread UI principal
                var dialogResult = false;
                MedCompanion.Views.Consultation.ContextCompletionWindow? completionDialog = null;

                await System.Windows.Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    var activeWindow = System.Windows.Application.Current.MainWindow;
                    completionDialog = new MedCompanion.Views.Consultation.ContextCompletionWindow(prefilled)
                    {
                        Owner = activeWindow
                    };
                    dialogResult = completionDialog.ShowDialog() == true;
                });

                // Indiquer qu'on a fait la vérification (sauvegardé ou ignoré)
                _contextCompletionChecked = true;

                // Si validé et enregistré, appliquer les modifications
                if (dialogResult && completionDialog != null && completionDialog.IsSaved)
                {
                    var result = completionDialog.CompletedDetails;

                    // 0. Mettre à jour la DDN si corrigée
                    if (!string.IsNullOrWhiteSpace(result.DateNaissanceCorrigee) && CurrentPatient != null)
                    {
                        // Normaliser en YYYY-MM-DD
                        string? dobNorm = null;
                        if (DateTime.TryParse(result.DateNaissanceCorrigee,
                                System.Globalization.CultureInfo.CurrentCulture,
                                System.Globalization.DateTimeStyles.None, out var parsedDob))
                            dobNorm = parsedDob.ToString("yyyy-MM-dd");

                        if (dobNorm != null)
                        {
                            // Mettre à jour dans patient.json
                            if (_patientIndex != null)
                            {
                                var adminMeta = _patientIndex.GetMetadata(CurrentPatient.Id);
                                if (adminMeta != null)
                                {
                                    adminMeta.Dob = dobNorm;
                                    _patientIndex.Upsert(adminMeta);
                                }
                            }
                            // Mettre à jour en mémoire
                            CurrentPatient.Dob = dobNorm;
                            var newAge = DateTime.Now.Year - parsedDob.Year;
                            if (DateTime.Now.DayOfYear < parsedDob.DayOfYear) newAge--;
                            ConfirmedAge = newAge;  // passe par le setter → OnAgeConfirmed → ApplyAutoHideRules
                            OnPropertyChanged(nameof(PatientAge));
                        }
                    }

                    // Sections 1-3 : uniquement pour 3-11 ans (données extraites par LLM)
                    if (needsFullContext)
                    {
                        // 1. Enregistrer école, classe et coordonnées dans patient.json (panneau admin)
                        if (_patientIndex != null && CurrentPatient != null)
                        {
                            var adminMeta = _patientIndex.GetMetadata(CurrentPatient.Id);
                            if (adminMeta != null)
                            {
                                adminMeta.Ecole = result.Ecole;
                                adminMeta.Classe = result.Classe;

                                // Uniquement si le médecin a coché : ne pas effacer une situation
                                // déjà validée parce qu'il a laissé le groupe vide cette fois-ci.
                                if (!string.IsNullOrWhiteSpace(result.SituationParentale))
                                    adminMeta.SituationParentale = result.SituationParentale;

                                // Coordonnées de l'école (annuaire EN) — n'écraser que si renseigné
                                if (!string.IsNullOrWhiteSpace(result.EcoleLieu))       adminMeta.EcoleCommune    = result.EcoleLieu;
                                if (!string.IsNullOrWhiteSpace(result.EcoleAdresse))    adminMeta.EcoleAdresse    = result.EcoleAdresse;
                                if (!string.IsNullOrWhiteSpace(result.EcoleCodePostal)) adminMeta.EcoleCodePostal = result.EcoleCodePostal;
                                if (!string.IsNullOrWhiteSpace(result.EcoleTelephone))  adminMeta.EcoleTelephone  = result.EcoleTelephone;
                                if (!string.IsNullOrWhiteSpace(result.EcoleEmail))      adminMeta.EcoleEmail      = result.EcoleEmail;
                                if (!string.IsNullOrWhiteSpace(result.EcoleUai))        adminMeta.EcoleUai        = result.EcoleUai;

                                _patientIndex.Upsert(adminMeta);
                                RefreshAdminInfo();   // rafraîchir la page Administratif du dossier
                            }
                        }

                        // 2. Injecter chaque complément vérifié dans SON bloc respectif (fusion LLM).
                        //    On utilise les vraies clés de block_library.json — chaque info atterrit
                        //    dans le bon bloc, même s'il était vide (il réapparaîtra en cartouche).

                        // Famille & contexte social : parents
                        var familleBlock = InterrogatoireBlocks.FirstOrDefault(b => b.Key == "famille");
                        if (familleBlock != null)
                        {
                            var mereText = "";
                            if (!string.IsNullOrEmpty(result.MereNom)) mereText += result.MereNom;
                            if (!string.IsNullOrEmpty(result.MereAge)) mereText += $" ({result.MereAge})";
                            if (!string.IsNullOrEmpty(result.MereJob)) mereText += $", {result.MereJob}";

                            var pereText = "";
                            if (!string.IsNullOrEmpty(result.PereNom)) pereText += result.PereNom;
                            if (!string.IsNullOrEmpty(result.PereAge)) pereText += $" ({result.PereAge})";
                            if (!string.IsNullOrEmpty(result.PereJob)) pereText += $", {result.PereJob}";

                            var familyLines = new System.Collections.Generic.List<string>();
                            if (!string.IsNullOrEmpty(mereText)) familyLines.Add($"- Mère : {mereText}");
                            if (!string.IsNullOrEmpty(pereText)) familyLines.Add($"- Père : {pereText}");

                            if (familyLines.Count > 0)
                            {
                                ExtractionStatus = "Intégration des informations vérifiées (famille)...";
                                await MergeVerifiedFactsIntoBlockAsync(familleBlock, familyLines);
                            }
                        }

                        // Fratrie : bloc dédié
                        var fratrieBlock = InterrogatoireBlocks.FirstOrDefault(b => b.Key == "fratrie");
                        if (fratrieBlock != null && !string.IsNullOrEmpty(result.Fratrie))
                        {
                            ExtractionStatus = "Intégration des informations vérifiées (fratrie)...";
                            await MergeVerifiedFactsIntoBlockAsync(fratrieBlock,
                                new System.Collections.Generic.List<string> { $"- Fratrie : {result.Fratrie}" });
                        }

                        // Développement psychomoteur : marche / langage / propreté
                        var devBlock = InterrogatoireBlocks.FirstOrDefault(b => b.Key == "developpement");
                        if (devBlock != null)
                        {
                            var devLines = new System.Collections.Generic.List<string>();
                            if (!string.IsNullOrEmpty(result.MarcheAge))   devLines.Add($"- Âge de la marche : {result.MarcheAge}");
                            if (!string.IsNullOrEmpty(result.LangageAcq))  devLines.Add($"- Acquisition du langage : {result.LangageAcq}");
                            if (!string.IsNullOrEmpty(result.PropreteAcq)) devLines.Add($"- Statut propreté : {result.PropreteAcq}");

                            if (devLines.Count > 0)
                            {
                                ExtractionStatus = "Intégration des informations vérifiées (développement psychomoteur)...";
                                await MergeVerifiedFactsIntoBlockAsync(devBlock, devLines);
                            }
                        }

                        // Identité : école (+ ville) / classe — c'est ici que vit l'école
                        // (le bloc "identite" attend les thèmes accompagnant/classe/ecole).
                        var identiteBlock = InterrogatoireBlocks.FirstOrDefault(b => b.Key == "identite");
                        if (identiteBlock != null)
                        {
                            var ecoleText = result.Ecole ?? "";
                            if (!string.IsNullOrEmpty(result.EcoleLieu))
                                ecoleText = string.IsNullOrEmpty(ecoleText)
                                    ? result.EcoleLieu
                                    : $"{ecoleText} ({result.EcoleLieu})";

                            var idLines = new System.Collections.Generic.List<string>();
                            if (!string.IsNullOrEmpty(ecoleText))     idLines.Add($"- École : {ecoleText}");
                            if (!string.IsNullOrEmpty(result.Classe)) idLines.Add($"- Classe : {result.Classe}");

                            if (idLines.Count > 0)
                            {
                                ExtractionStatus = "Intégration des informations vérifiées (identité / scolarité)...";
                                await MergeVerifiedFactsIntoBlockAsync(identiteBlock, idLines);
                            }
                        }

                        // 3. Reconstruire la note finale unifiée
                        var blocksList = InterrogatoireBlocks.Select(vm => new ConsultationBlock
                        {
                            Key = vm.Key,
                            Title = vm.Title,
                            FreeText = vm.FreeText,
                            ExpectedThemes = vm.ExpectedThemes,
                            CoveredThemes = vm.CoveredThemes
                        }).ToList();

                        NoteContent = InterrogatoireExtractorService.BuildFinalNote(blocksList, ConsultationDate, VerbatimQuotes);
                        UpdateBlockCollections();
                    }

                    // Les compléments (DDN, famille, antécédents…) viennent d'être injectés dans
                    // les blocs APRÈS la prise du snapshot des cartouches : on rafraîchit la liste
                    // pour que ces sections (même celles auparavant vides) apparaissent à la
                    // relecture finale et soient corrigeables par l'utilisateur.
                    PopulateFinalNoteBlocks();
                }
                ExtractionStatus = oldStatus;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[PatientContextAssistant] Erreur assistant complétude : {ex.Message}");
            }
            finally
            {
                IsFinalNoteBusy = false;
                System.Windows.Input.CommandManager.InvalidateRequerySuggested();
            }
        }

        /// <summary>
        /// Fusionne des faits vérifiés par le médecin (pop-up de complétude) dans le texte d'un bloc.
        /// Plutôt que d'empiler un « complément » redondant, on demande au LLM de RÉÉCRIRE proprement
        /// le bloc : intégration des faits (prioritaires), conservation du reste, suppression des
        /// doublons, aucune invention. En cas d'échec LLM, repli sur un ajout simple (info jamais perdue).
        /// </summary>
        private async Task MergeVerifiedFactsIntoBlockAsync(ConsultationBlockViewModel block, List<string> verifiedFacts)
        {
            // Le médecin a fourni des infos pour ce bloc → on le démasque pour qu'il
            // apparaisse en relecture, même s'il avait été auto-masqué ou laissé vide.
            block.IsHidden = false;

            var existing  = (block.FreeText ?? "").Trim();
            var factsText = string.Join("\n", verifiedFacts);

            if (_llmService != null)
            {
                var prompt = $@"Tu es pédopsychiatre. Voici la section « {block.Title} » d'un interrogatoire, extraite automatiquement :

--- TEXTE ACTUEL ---
{(string.IsNullOrEmpty(existing) ? "(vide)" : existing)}
--- FIN ---

Le médecin a vérifié et corrigé les informations suivantes (elles font foi) :
{factsText}

Réécris cette section en un seul texte propre qui :
- intègre les informations vérifiées ci-dessus (elles priment en cas de contradiction) ;
- conserve toutes les autres informations du texte actuel ;
- supprime les redondances et les doublons ;
- n'invente rien qui ne figure pas dans les sources ;
- reste factuel et concis, en français.

Retourne UNIQUEMENT le texte de la section, sans titre ni préambule ni balises de code.";

                try
                {
                    var (ok, raw, _) = await _llmService.GenerateTextAsync(prompt, maxTokens: 800);
                    if (ok && !string.IsNullOrWhiteSpace(raw))
                    {
                        block.FreeText = StripMarkdownFences(raw);
                        return;
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"[ContextMerge] Échec LLM ({block.Key}) : {ex.Message}");
                }
            }

            // Repli : ajout simple (ancien comportement) pour ne jamais perdre l'info vérifiée.
            block.FreeText = string.IsNullOrEmpty(existing) ? factsText : existing + "\n\n" + factsText;
        }

        private bool _isReformulatingAll;
        /// <summary>Vrai pendant la reformulation globale (désactive le bouton « Reformuler »).</summary>
        public bool IsReformulatingAll
        {
            get => _isReformulatingAll;
            private set => SetProperty(ref _isReformulatingAll, value);
        }

        private bool _isFinalNoteBusy;
        /// <summary>
        /// Vrai pendant l'assistant de vérification de complétude (popup de contexte patient +
        /// fusion des faits vérifiés dans les cartouches). Désactive « Sauvegarder dossier » et
        /// « Reformuler » : les blocs sont réécrits progressivement à ce moment-là, donc une
        /// sauvegarde déclenchée pendant cette fenêtre figerait un mélange d'ancien et de nouveau
        /// contenu — et un second déclenchement de l'assistant pourrait ouvrir une seconde popup.
        /// </summary>
        public bool IsFinalNoteBusy
        {
            get => _isFinalNoteBusy;
            private set => SetProperty(ref _isFinalNoteBusy, value);
        }

        /// <summary>
        /// Reformule TOUTES les sections remplies avant sauvegarde (un seul bouton).
        /// Traite chaque bloc indépendamment pour préserver la structure et éviter toute
        /// contamination entre sections. Le texte reste éditable après coup.
        /// </summary>
        private async Task ReformulateAllAsync()
        {
            if (IsReformulatingAll || _llmService == null) return;

            IsReformulatingAll = true;
            System.Windows.Input.CommandManager.InvalidateRequerySuggested();
            try
            {
                foreach (var block in FinalNoteBlocks.ToList())
                {
                    if (string.IsNullOrWhiteSpace(block.FreeText)) continue;
                    await ReformulateBlockAsync(block);
                }
                ExtractionStatus = "✓ Reformulation terminée — relisez avant de sauvegarder.";
            }
            finally
            {
                IsReformulatingAll = false;
                System.Windows.Input.CommandManager.InvalidateRequerySuggested();
            }
        }

        /// <summary>
        /// Reformule un bloc via le LLM : correction orthographe/grammaire/ponctuation et mise au
        /// propre, SANS modifier le sens ni inventer/supprimer d'information clinique. Le texte reste éditable.
        /// </summary>
        private async Task ReformulateBlockAsync(ConsultationBlockViewModel? block)
        {
            if (block == null || block.IsBusy || _llmService == null) return;

            var text = (block.FreeText ?? "").Trim();
            if (string.IsNullOrEmpty(text)) return;

            block.IsBusy = true;
            System.Windows.Input.CommandManager.InvalidateRequerySuggested();
            var previousStatus = ExtractionStatus;
            ExtractionStatus = $"Reformulation : {block.Title}...";

            try
            {
                var prompt = $@"Tu es secrétaire médicale en pédopsychiatrie. Corrige et mets au propre le texte ci-dessous :
- corrige l'orthographe, la grammaire, la ponctuation et la casse ;
- améliore légèrement la lisibilité si nécessaire, sans changer le sens ;
- NE MODIFIE PAS, n'ajoute, ne supprime et n'invente AUCUNE information clinique ;
- conserve les chiffres, noms propres, dates, abréviations médicales et la structure (puces, retours à la ligne).

Retourne UNIQUEMENT le texte corrigé, sans préambule ni balises de code.

Texte :
{text}";

                var (ok, raw, _) = await _llmService.GenerateTextAsync(prompt, maxTokens: 1000);
                if (ok && !string.IsNullOrWhiteSpace(raw))
                    block.FreeText = StripMarkdownFences(raw);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Reformulate] échec ({block.Key}) : {ex.Message}");
            }
            finally
            {
                block.IsBusy = false;
                ExtractionStatus = previousStatus;
                System.Windows.Input.CommandManager.InvalidateRequerySuggested();
            }
        }

        /// <summary>Retire les éventuelles balises ```…``` autour d'une réponse LLM.</summary>
        private static string StripMarkdownFences(string raw)
        {
            var text = raw.Trim();
            if (!text.StartsWith("```")) return text;

            var lines = text.Split('\n').ToList();
            if (lines.Count > 0) lines.RemoveAt(0);                                   // ouverture ```
            if (lines.Count > 0 && lines[^1].Trim() == "```") lines.RemoveAt(lines.Count - 1); // fermeture ```
            return string.Join("\n", lines).Trim();
        }

        /// <summary>
        /// Génère le « Formulaire de complétion » pré-rempli à remettre aux parents
        /// (bouton après l'Interrogatoire). HTML → Edge headless → PDF, puis ouverture.
        /// </summary>
        private async Task GenerateFormulaireParentsAsync()
        {
            if (_patientIndex == null || CurrentPatient == null || string.IsNullOrEmpty(CurrentPatient.DirectoryPath))
            {
                ExtractionStatus = "Aucun patient sélectionné.";
                return;
            }

            var meta = _patientIndex.GetMetadata(CurrentPatient.Id);
            if (meta == null)
            {
                ExtractionStatus = "Métadonnées patient introuvables.";
                return;
            }

            var svc = new MedCompanion.Services.FormulaireCompletionService();
            if (!svc.TemplateExists)
            {
                ExtractionStatus = "Template du formulaire non installé (Resources/Formulaires/formulaire_completion.html).";
                return;
            }

            // Extraire les prénoms des parents depuis le bloc famille de l'interrogatoire
            string? perePrenom = null;
            string? merePrenom = null;

            var familleBloc = InterrogatoireBlocks.FirstOrDefault(b => b.Key == "famille");
            var familleText = familleBloc?.FreeText?.Trim();

            if (!string.IsNullOrWhiteSpace(familleText) && _llmService != null)
            {
                FormulaireStatusMessage = "⏳ Extraction des prénoms parents...";

                var prompt =
                    $"Voici le texte du bloc Famille d'un interrogatoire pédopsychiatrique :\n\n{familleText}\n\n" +
                    "Extrait uniquement le prénom du père et le prénom de la mère. " +
                    "Réponds UNIQUEMENT avec ce format JSON strict, sans rien d'autre :\n" +
                    "{\"pere_prenom\": \"Prénom\", \"mere_prenom\": \"Prénom\"}\n" +
                    "Si un prénom est inconnu ou absent, utilise une chaîne vide.";

                var (llmOk, raw, _) = await _llmService.GenerateTextAsync(prompt, maxTokens: 100);
                if (llmOk && !string.IsNullOrWhiteSpace(raw))
                {
                    try
                    {
                        var start = raw.IndexOf('{');
                        var end   = raw.LastIndexOf('}');
                        if (start >= 0 && end > start)
                        {
                            var json = raw[start..(end + 1)];
                            using var doc = System.Text.Json.JsonDocument.Parse(json);
                            perePrenom = doc.RootElement.GetProperty("pere_prenom").GetString()?.Trim();
                            merePrenom = doc.RootElement.GetProperty("mere_prenom").GetString()?.Trim();
                        }
                    }
                    catch { /* extraction best-effort, on laisse les prénoms vides */ }
                }
            }

            // Formulaire vierge à remettre aux parents : généré en temp, pas dans le dossier patient
            var outputDir = Path.Combine(Path.GetTempPath(), "MedCompanion", "formulaires");

            FormulaireStatusMessage = "⏳ Génération du formulaire...";
            var (ok, pdfPath, error) = await svc.GenerateAsync(
                meta, outputDir, perePrenom, merePrenom, meta.SituationParentale);

            if (ok && !string.IsNullOrEmpty(pdfPath))
            {
                FormulaireStatusMessage = "✅ Formulaire généré.";
                try
                {
                    System.Diagnostics.Process.Start(
                        new System.Diagnostics.ProcessStartInfo(pdfPath) { UseShellExecute = true });
                }
                catch { /* ouverture best-effort */ }
                // Refermer le panneau après un court délai puis enchaîner sur l'étape suivante
                // (Observations Cliniques) — le formulaire est la 2e étape du fil.
                await Task.Delay(1200);
                FormulaireStatusMessage = "";
                EnterObservationsMode();
            }
            else
            {
                FormulaireStatusMessage = $"❌ {error}";
            }
        }

        /// <summary>
        /// Envoie l'image du formulaire au LLM (vision) pour extraction OCR des champs remplis.
        /// Même flux que la photo portrait : OpenFileDialog ou Camera Roll.
        /// </summary>
        private async Task ScanFormulaireAsync(string imagePath)
        {
            if (_llmService == null)
            {
                FormulaireStatusMessage = "❌ Service LLM non disponible.";
                return;
            }

            IsFormulaireOcrProcessing = true;
            FormulaireStatusMessage   = "⏳ Analyse du formulaire en cours...";
            FormulaireOcrResult       = "";

            try
            {
                var imageBytes = await Task.Run(() => ChargerPageImage(imagePath));

                const string prompt =
                    "Tu es assistant médical. Voici une photo du formulaire de complétion de première consultation " +
                    "pédopsychiatrique, rempli à la main par les parents.\n\n" +
                    "Ce formulaire comporte exactement 7 blocs numérotés. Pour chaque bloc, lis ce qui est écrit " +
                    "(manuscrit) ou coché, et restitue uniquement les informations REMPLIES. " +
                    "Ignore les cases vides ou non cochées. Si un mot est illisible, écris [illisible].\n\n" +
                    "BLOC 1 — COORDONNÉES DU PÈRE\n" +
                    "  Champs : Prénom, Nom de famille, Téléphone portable, Email\n\n" +
                    "BLOC 2 — COORDONNÉES DE LA MÈRE\n" +
                    "  Champs : Prénom, Nom de famille, Téléphone portable, Email\n\n" +
                    "BLOC 3 — ADRESSE DU MILIEU PRINCIPAL DE VIE\n" +
                    "  Champs : Adresse (rue, code postal, ville)\n\n" +
                    "BLOC 4 — SITUATION FAMILIALE\n" +
                    "  Cases à cocher : Parents ensemble / Parents séparés / Divorcés / Garde alternée / " +
                    "Famille recomposée / Autre\n" +
                    "  Mode de garde principal : Parents / Mère / Père / Autre\n\n" +
                    "BLOC 5 — ANTÉCÉDENTS FAMILIAUX (dans la famille proche)\n" +
                    "  Tableau avec colonnes OUI / NON / Ne sait pas pour chaque ligne :\n" +
                    "  TDAH / Troubles de l'attention, Dyslexie / Troubles des apprentissages, " +
                    "Troubles du spectre de l'autisme (TSA), Troubles anxieux, Dépression, " +
                    "Bipolarité, Addictions (alcool, etc.), Tentative de suicide\n\n" +
                    "BLOC 6 — PHOTO DE L'ENFANT\n" +
                    "  (zone photo collée par les parents, pas de texte à extraire)\n\n" +
                    "BLOC 7 — AUTORISATIONS ET COMMUNICATION\n" +
                    "  Trois autorisations avec cases OUI / NON à cocher par les parents.\n" +
                    "  Indique quelle case est cochée pour chacune.\n\n" +
                    "Présente le résultat bloc par bloc, en ne mentionnant que ce qui est effectivement rempli. " +
                    "Réponds en français.";

                var (ok, result, error) = await _llmService.AnalyzeImageAsync(prompt, imageBytes);

                if (ok && !string.IsNullOrWhiteSpace(result))
                {
                    FormulaireOcrResult   = result;
                    FormulaireStatusMessage = "✅ Formulaire analysé.";
                    OnPropertyChanged(nameof(HasFormulaireOcrResult));
                }
                else
                {
                    FormulaireStatusMessage = $"❌ Analyse impossible : {error ?? "réponse vide"}";
                }
            }
            catch (Exception ex)
            {
                FormulaireStatusMessage = $"❌ Erreur : {ex.Message}";
            }
            finally
            {
                IsFormulaireOcrProcessing = false;
            }
        }

        private async Task SaveInterrogatoireNoteAsync()
        {
            if (CurrentPatient == null) return;

            // Déclencher l'assistant de complétude AVANT de figer la note : il peut encore
            // injecter des compléments (DDN, famille, antécédents) dans les blocs.
            // (no-op si déjà effectué à l'extraction.)
            await TriggerContextCompletionAssistantAsync();

            // Les cartouches éditables sont la source de vérité : on régénère la note APRÈS
            // l'assistant, pour que les compléments injectés soient bien écrits dans le .md.
            RebuildNoteContentFromBlocks();

            if (string.IsNullOrWhiteSpace(NoteContent))
                return;

            var (ok, err, _) = await WritePremiereConsultationFileAsync(isCloturee: false);
            if (ok)
            {
                _noteSaved = true;
                ExtractionStatus = "Note sauvegardée dans le dossier patient.";
                IsEditingConsultation = true;
                System.Windows.Application.Current?.Dispatcher.InvokeAsync(
                    System.Windows.Input.CommandManager.InvalidateRequerySuggested);

                // Enchaîne automatiquement sur l'étape suivante (Formulaire parents) — un
                // bouton « ← Retour Interrogatoire » reste disponible sur l'étape Observations
                // pour revenir jusqu'ici si besoin.
                EnterFormulaireMode();
            }
            else
            {
                ExtractionStatus = $"Erreur sauvegarde : {err}";
            }
        }

        /// <summary>Bascule vers l'étape « Formulaire parents » — appelé au clic sur le bouton
        /// dédié ET automatiquement après la sauvegarde de l'Interrogatoire (Étape 1).</summary>
        /// <summary>
        /// Fin de consultation : la feuille remplie par les parents est scannée, et Med enchaîne
        /// DIRECTEMENT sur le dépouillement.
        ///
        /// Ailleurs dans Med, le scan et la lecture sont volontairement séparés — on ne montre
        /// rien devant la famille. Ici la consultation est finie, la famille est partie : séparer
        /// les deux gestes ne protège plus personne et coûte trois clics.
        /// </summary>
        public async Task DepouillerFormulaireScanneAsync(string chemin)
        {
            EnterFormulaireMode();
            await Task.Yield();
            var saisie = new MedCompanion.Dialogs.FormulaireSaisieDialog(
                chemin,
                _currentPatient?.DirectoryPath,
                formulaireId: "COMPLETION",
                version: 2,
                autoFill: true);
            saisie.ShowDialog();
            RefreshAdminInfoPublic();
            LoadPatientDocumentsFromDisk();
        }

        /// <summary>
        /// Le scanner rend un PDF, l'appareil photo une image ; le modèle de vision ne lit que des
        /// images. On convertit la première page quand il le faut.
        /// </summary>
        private static byte[] ChargerPageImage(string chemin)
        {
            if (!chemin.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
                return File.ReadAllBytes(chemin);

            var pdf = File.ReadAllBytes(chemin);
            using var bitmap = PDFtoImage.Conversion.ToImage(pdf, 0);
            using var data   = bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            return data.ToArray();
        }

        private void EnterFormulaireMode()
        {
            ScheduleDraftSave();
            ResetWorkspaceModes();
            FormulaireStatusMessage = "";
            IsFormulaireMode = true;
        }

        /// <summary>Bascule vers l'étape « Observations Cliniques » — appelé au clic sur le bouton
        /// dédié ET automatiquement une fois le Formulaire parents généré (Étape 2).</summary>
        private void EnterObservationsMode()
        {
            if (_clinicalObservations.Cards.Count == 0)
                InitializeClinicalObservations();
            ScheduleDraftSave();
            ResetWorkspaceModes();
            IsInClinicalMode = true;
        }

        #endregion

        #region Observations Cliniques V0c

        private ClinicalObservationsSession _clinicalObservations = new();
        public ClinicalObservationsSession ClinicalObservations
        {
            get => _clinicalObservations;
            set => SetProperty(ref _clinicalObservations, value);
        }

        private bool _isInClinicalMode = false;
        public bool IsInClinicalMode
        {
            get => _isInClinicalMode;
            set
            {
                if (SetProperty(ref _isInClinicalMode, value))
                {
                    OnPropertyChanged(nameof(IsInSaisieMode));
                    OnPropertyChanged(nameof(IsInExtractionMode));
                    OnPropertyChanged(nameof(IsInFinalNoteMode));
                    // Génère les suggestions IA au 1er passage en Étape 2
                    if (value && !_suggestionsGenerated && !string.IsNullOrWhiteSpace(NoteContent))
                        _ = GenerateObservationSuggestionsAsync();
                }
            }
        }

        // ── Mode Formulaire parents (choix Générer / Scanner OCR) ────────────

        private bool _isFormulaireMode;
        public bool IsFormulaireMode
        {
            get => _isFormulaireMode;
            set
            {
                if (SetProperty(ref _isFormulaireMode, value))
                {
                    OnPropertyChanged(nameof(IsInSaisieMode));
                    OnPropertyChanged(nameof(IsInExtractionMode));
                    OnPropertyChanged(nameof(IsInFinalNoteMode));
                }
            }
        }

        private bool _isFormulaireOcrProcessing;
        public bool IsFormulaireOcrProcessing
        {
            get => _isFormulaireOcrProcessing;
            set => SetProperty(ref _isFormulaireOcrProcessing, value);
        }

        private string _formulaireStatusMessage = "";
        public string FormulaireStatusMessage
        {
            get => _formulaireStatusMessage;
            set => SetProperty(ref _formulaireStatusMessage, value);
        }

        private string _formulaireOcrResult = "";
        public string FormulaireOcrResult
        {
            get => _formulaireOcrResult;
            set => SetProperty(ref _formulaireOcrResult, value);
        }

        public bool HasFormulaireOcrResult => !string.IsNullOrWhiteSpace(_formulaireOcrResult);

        private bool _suggestionsGenerated = false;

        /// <summary>
        /// Une terminaison des observations est en cours. Empêche les clics répétés sur
        /// « Terminer Observations » : la rédaction clinique est un appel LLM de plusieurs secondes
        /// pendant lesquelles le bouton restait actif, et chaque clic relançait une génération
        /// concurrente sur les mêmes cartes.
        /// </summary>
        private bool _terminaisonEnCours;

        private bool _isGeneratingSuggestions;
        public bool IsGeneratingSuggestions
        {
            get => _isGeneratingSuggestions;
            set
            {
                if (!SetProperty(ref _isGeneratingSuggestions, value)) return;

                // Les boutons dont l'activation dépend de cet état changent à la FIN d'un appel LLM,
                // sans que l'utilisateur ait touché à quoi que ce soit. RequerySuggested, qui se
                // déclenche sur les interactions, ne suffit donc pas : sans cette invalidation,
                // « Terminer Observations » resterait grisé jusqu'au prochain clic ailleurs.
                CommandManager.InvalidateRequerySuggested();
            }
        }

        private string _suggestionsStatus = "";
        public string SuggestionsStatus
        {
            get => _suggestionsStatus;
            set => SetProperty(ref _suggestionsStatus, value);
        }

        public ICommand GenerateSuggestionsCommand { get; private set; } = null!;

        /// <summary>
        /// Initialise les 10 cartes d'observation clinique avec leurs options génériques (fallback).
        /// Les suggestions IA seront générées dès l'entrée en Étape 2.
        /// </summary>
        private void InitializeClinicalObservations()
        {
            _clinicalObservations.Cards.Clear();
            _clinicalObservations.CreatedAt = DateTime.Now;
            _suggestionsGenerated = false;
            SuggestionsStatus = "";

            AddClinicalCard(ClinicalObservationBranch.Contact, "Contact/Rapport",
                new[] { "Bon", "Distant", "Fuyant", "Adhésif", "Instable" });

            AddClinicalCard(ClinicalObservationBranch.Langage, "Langage",
                new[] { "Adapté", "Riche", "Pauvre/Immaturité", "Inexistant" });

            AddClinicalCard(ClinicalObservationBranch.Comprehension, "Compréhension",
                new[] { "Adaptée", "Limitée", "Consignes simples uniquement" });

            AddClinicalCard(ClinicalObservationBranch.Psychomotricite, "Psychomotricité",
                new[] { "Harmonieuse", "Instabilité motrice", "Inhibition", "Maladresse" });

            AddClinicalCard(ClinicalObservationBranch.MimiquRegard, "Mimique & Regard",
                new[] { "Expressive", "Faciès figé", "Regard fuyant", "Pauvreté des mimiques" });

            AddClinicalCard(ClinicalObservationBranch.ProfilCognitif, "Profil Cognitif estimé",
                new[] { "Harmonieux", "Dysharmonieux", "Supérieur", "Retard suspecté" });

            AddClinicalCard(ClinicalObservationBranch.HumeurAnxiete, "Humeur / Anxiété",
                new[] { "Stable", "Triste", "Irritable", "Angoissé" });

            AddClinicalCard(ClinicalObservationBranch.ImaginaireJeu, "Imaginaire / Jeu",
                new[] { "Riche", "Pauvre", "Bizarre", "Stéréotypé" });

            AddClinicalCard(ClinicalObservationBranch.RapportCadre, "Rapport au cadre",
                new[] { "Respecté", "Opposition", "Désinhibé", "Passif" });

            AddClinicalCard(ClinicalObservationBranch.Vigilance, "Vigilance protection",
                new[] { "Pas de signe inquiétant", "Signes de négligence suspectés", "Suspicion maltraitance physique", "Suspicion maltraitance psychologique" });

            OnPropertyChanged(nameof(ClinicalObservations));
        }

        private void AddClinicalCard(ClinicalObservationBranch branch, string title, string[] options)
        {
            var card = new ClinicalObservationCard { Branch = branch, Title = title };
            card.SetOptions(options);
            _clinicalObservations.Cards.Add(card);
        }

        public void SelectObservationOption(ClinicalObservationCard card, string option)
        {
            // Compat : coche la première option correspondante dans OptionItems
            var item = card.OptionItems.FirstOrDefault(o => o.Label == option);
            if (item != null) item.IsSelected = !item.IsSelected;
            OnPropertyChanged(nameof(ClinicalObservations));
        }

        public void ToggleCardExpand(ClinicalObservationCard card)
        {
            card.IsExpanded = !card.IsExpanded;
            OnPropertyChanged(nameof(ClinicalObservations));
        }

        public async Task TerminateClinicalObservationsAsync()
        {
            if (_llmService == null)
            {
                // Fallback sans LLM : enchaîne les options brutes
                ObservationsNarrative = BuildFallbackNarrative(_clinicalObservations);
            }
            else
            {
                ObservationsStatusMessage = "⏳ Génération de la rédaction clinique...";
                var narrative = await GenerateClinicalNarrativeAsync(_clinicalObservations);
                ObservationsNarrative = string.IsNullOrWhiteSpace(narrative)
                    ? BuildFallbackNarrative(_clinicalObservations)
                    : narrative;
                ObservationsStatusMessage = "Vérifiez/modifiez puis cliquez Valider.";
            }

            _clinicalObservations.GeneratedClinicalNarrative = ObservationsNarrative;
            OnPropertyChanged(nameof(ClinicalObservations));

            // Bascule vers la zone de relecture/édition
            IsInClinicalMode = false;
            IsInObservationsReviewMode = true;
            _observationsNoteSaved = false;
            ScheduleDraftSave();
        }

        private static string BuildFallbackNarrative(ClinicalObservationsSession obs)
        {
            var sb = new System.Text.StringBuilder();
            foreach (var card in obs.Cards)
            {
                if (!card.HasAnySelection) continue;
                sb.Append("• ").Append(card.Title).Append(" : ").Append(card.SelectedOptionsText);
                if (!string.IsNullOrWhiteSpace(card.FreeText))
                    sb.Append(" (").Append(card.FreeText.Trim()).Append(')');
                sb.AppendLine();
            }
            var result = sb.ToString().TrimEnd();
            return string.IsNullOrWhiteSpace(result)
                ? "Aucune observation clinique renseignée pour cette consultation."
                : result;
        }

        // ── Relecture/édition rédaction Observations ────────────────────────

        private bool _isInObservationsReviewMode;
        public bool IsInObservationsReviewMode
        {
            get => _isInObservationsReviewMode;
            set
            {
                if (SetProperty(ref _isInObservationsReviewMode, value))
                {
                    OnPropertyChanged(nameof(IsInSaisieMode));
                    OnPropertyChanged(nameof(IsInExtractionMode));
                    OnPropertyChanged(nameof(IsInFinalNoteMode));
                }
            }
        }

        private string _observationsNarrative = "";
        public string ObservationsNarrative
        {
            get => _observationsNarrative;
            set => SetProperty(ref _observationsNarrative, value);
        }

        private string _observationsStatusMessage = "";
        public string ObservationsStatusMessage
        {
            get => _observationsStatusMessage;
            set => SetProperty(ref _observationsStatusMessage, value);
        }

        private bool _observationsNoteSaved;

        public async Task SaveObservationsNoteAsync()
        {
            if (CurrentPatient == null ||
                string.IsNullOrWhiteSpace(ObservationsNarrative))
            {
                ObservationsStatusMessage = "❌ Patient ou contenu manquant.";
                return;
            }

            // Réécrit le fichier UNIQUE de la 1ère consultation (avec Interrogatoire + Observations).
            var (ok, err, content) = await WritePremiereConsultationFileAsync(isCloturee: false);

            if (ok)
            {
                _observationsNoteSaved = true;
                ObservationsStatusMessage = "✅ Observations ajoutées à la note de 1ère consultation.";
                System.Windows.Application.Current?.Dispatcher.InvokeAsync(
                    System.Windows.Input.CommandManager.InvalidateRequerySuggested);

                // Seul point de déclenchement de l'analyse d'urgence pour la 1ère consultation :
                // le dossier est maintenant complet (Interrogatoire + Observations). La déclencher
                // aussi après l'Interrogatoire seul la ferait tourner deux fois, une première sur
                // un texte partiel — c'est ce qui produisait le double signal observé en pratique.
                if (!string.IsNullOrEmpty(_premiereConsultationFilePath) && content != null)
                    TriggerUrgenceAnalysis(_premiereConsultationFilePath, content, "consultation-premiere");

                // Enchaîne automatiquement sur l'étape suivante (Synthèse Initiale) — le bouton
                // « ← Retour Observations » de cette étape permet de revenir en arrière.
                SwitchToSynthesis();
            }
            else
            {
                ObservationsStatusMessage = $"❌ Erreur sauvegarde : {err}";
            }
        }

        public void BackToObservationsCards()
        {
            IsInObservationsReviewMode = false;
            IsInClinicalMode = true;
        }

        /// <summary>
        /// Génère des suggestions d'observation contextuelles (LLM) à partir de l'interrogatoire.
        /// Remplace les options génériques par des items pertinents au tableau clinique.
        /// </summary>
        /// <param name="interrogatoire">
        /// Texte servant de contexte. Null = l'interrogatoire en cours de saisie.
        /// </param>
        /// <param name="cible">
        /// Session dont les cartes reçoivent les intitulés et options proposés. Null = la session
        /// en cours. Paramétré pour que la relecture d'une consultation enregistrée puisse
        /// régénérer ses propres axes SANS écraser la consultation en cours — et surtout sans
        /// dupliquer ce prompt, qui divergerait de celui-ci à la première retouche.
        /// </param>
        private async Task GenerateObservationSuggestionsAsync(
            string? interrogatoire = null,
            ClinicalObservationsSession? cible = null)
        {
            var texteContexte = interrogatoire ?? NoteContent;
            var session       = cible ?? ClinicalObservations;
            var modeCourant   = cible == null;   // n'écrire l'état d'écran que pour la session vivante

            if (_llmService == null || string.IsNullOrWhiteSpace(texteContexte))
            {
                if (modeCourant) SuggestionsStatus = "";
                return;
            }

            if (modeCourant) IsGeneratingSuggestions = true;

            // Sans affectation propre, cette étape héritait de n'importe quel modèle laissé actif
            // par l'étape précédente — y compris un modèle trop petit (gemma3:1b) pour tenir le
            // format JSON à 9 axes demandé, d'où des échecs intermittents observés en pratique.
            await PreparerModeleAsync("observations_suggestions", s => { if (modeCourant) SuggestionsStatus = s; });

            if (modeCourant) SuggestionsStatus = "⏳ Génération des suggestions en cours…";

            try
            {
                var sb = new System.Text.StringBuilder();
                sb.AppendLine("Tu es un clinicien en pédopsychiatrie. Lis l'interrogatoire ci-dessous pour comprendre le tableau clinique global (âge, motif, antécédents). Pour chaque axe d'observation ci-dessous, choisis un INTITULÉ adapté à l'âge et au contexte de cet enfant, puis propose 3 à 4 qualificatifs cochables pour cet axe ainsi renommé.");
                sb.AppendLine();
                sb.AppendLine("RÈGLES IMPÉRATIVES :");
                sb.AppendLine("✅ L'intitulé doit rester quelque chose d'OBSERVABLE pendant la consultation, dans le même esprit clinique que l'axe d'origine (ex: pour un adolescent, \"Imaginaire / Jeu\" peut devenir \"Centres d'intérêt\" ; pour un tout-petit, garde \"Imaginaire / Jeu\"). Ne change pas la nature clinique de l'axe (ex: \"Contact\" reste une observation de la relation).");
                sb.AppendLine("✅ Si l'intitulé d'origine convient déjà à cet âge/contexte, garde-le tel quel.");
                sb.AppendLine("✅ Chaque item = qualificatif qui décrit la QUALITÉ ou l'INTENSITÉ d'une observation clinique (ex: \"Bon contact\", \"Contact médiocre\", \"Retrait relationnel\", \"Contact adhésif\").");
                sb.AppendLine("✅ 3 à 4 items par axe, du plus favorable au moins favorable ou du plus fréquent au plus spécifique.");
                sb.AppendLine("❌ NE JAMAIS reprendre ou paraphraser un élément de l'interrogatoire (ex: \"Réaction à l'interrogatoire\" ou \"Établissement du lien\" sont INTERDITS).");
                sb.AppendLine("❌ NE PAS nommer une activité, une situation ou une observation faite à l'interrogatoire.");
                sb.AppendLine("❌ Pas de diagnostic, pas d'interprétation.");
                sb.AppendLine();
                sb.AppendLine("AXES D'ORIGINE (intitulé par défaut — à garder ou remplacer selon l'âge/contexte) :");
                sb.AppendLine("Contact : \"Contact/Rapport\" — relation à l'examinateur.");
                sb.AppendLine("Langage : \"Langage\".");
                sb.AppendLine("Comprehension : \"Compréhension\".");
                sb.AppendLine("Psychomotricite : \"Psychomotricité\".");
                sb.AppendLine("MimiquRegard : \"Mimique & Regard\".");
                sb.AppendLine("ProfilCognitif : \"Profil Cognitif estimé\".");
                sb.AppendLine("HumeurAnxiete : \"Humeur / Anxiété\".");
                sb.AppendLine("ImaginaireJeu : \"Imaginaire / Jeu\" — chez un ado, peut devenir \"Centres d'intérêt\".");
                sb.AppendLine("RapportCadre : \"Rapport au cadre\".");
                sb.AppendLine();
                sb.AppendLine("EXEMPLE DE FORMAT ATTENDU (un axe, âge 14 ans) :");
                sb.AppendLine("\"ImaginaireJeu\": {\"titre\": \"Centres d'intérêt\", \"options\": [\"Investissement riche\", \"Centres d'intérêt pauvres\", \"Usage excessif des écrans\", \"Repli sur intérêt restreint\"]}");
                sb.AppendLine();
                sb.AppendLine("⚠ AXE \"Vigilance\" — NE L'INCLUS PAS dans ta réponse : cet axe (repère de maltraitance/danger) reste toujours strictement inchangé, intitulé et options compris, et n'est jamais déterminé par toi.");
                sb.AppendLine();
                sb.AppendLine("INTERROGATOIRE (contexte clinique uniquement) :");
                sb.AppendLine(texteContexte.Trim());
                sb.AppendLine();
                sb.AppendLine("Réponds UNIQUEMENT en JSON valide, sans markdown ni commentaire, avec cette forme pour CHAQUE axe listé ci-dessus (Vigilance exclu) :");
                sb.AppendLine("{\"Contact\":{\"titre\":\"\",\"options\":[]},\"Langage\":{\"titre\":\"\",\"options\":[]},\"Comprehension\":{\"titre\":\"\",\"options\":[]},\"Psychomotricite\":{\"titre\":\"\",\"options\":[]},\"MimiquRegard\":{\"titre\":\"\",\"options\":[]},\"ProfilCognitif\":{\"titre\":\"\",\"options\":[]},\"HumeurAnxiete\":{\"titre\":\"\",\"options\":[]},\"ImaginaireJeu\":{\"titre\":\"\",\"options\":[]},\"RapportCadre\":{\"titre\":\"\",\"options\":[]}}");

                var (ok, json, callError) = await _llmService.ChatAsync(sb.ToString(), new(), maxTokens: 1200);
                if (!ok || string.IsNullOrWhiteSpace(json))
                    throw new InvalidOperationException(
                        string.IsNullOrWhiteSpace(callError) ? "Réponse vide du modèle." : callError);

                // Extrait le JSON brut (ignore texte éventuel avant/après)
                var start = json.IndexOf('{');
                var end   = json.LastIndexOf('}');
                if (start < 0 || end <= start) throw new FormatException("JSON introuvable");
                var cleanJson = json[start..(end + 1)];

                using var doc = System.Text.Json.JsonDocument.Parse(cleanJson);

                var branchMap = new Dictionary<string, Models.ClinicalObservationBranch>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Contact"]          = Models.ClinicalObservationBranch.Contact,
                    ["Langage"]          = Models.ClinicalObservationBranch.Langage,
                    ["Comprehension"]    = Models.ClinicalObservationBranch.Comprehension,
                    ["Psychomotricite"]  = Models.ClinicalObservationBranch.Psychomotricite,
                    ["MimiquRegard"]     = Models.ClinicalObservationBranch.MimiquRegard,
                    ["ProfilCognitif"]   = Models.ClinicalObservationBranch.ProfilCognitif,
                    ["HumeurAnxiete"]    = Models.ClinicalObservationBranch.HumeurAnxiete,
                    ["ImaginaireJeu"]    = Models.ClinicalObservationBranch.ImaginaireJeu,
                    ["RapportCadre"]     = Models.ClinicalObservationBranch.RapportCadre,
                    ["Vigilance"]        = Models.ClinicalObservationBranch.Vigilance,
                };

                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (!branchMap.TryGetValue(prop.Name, out var branch)) continue;

                    // Vigilance (repère de maltraitance/danger) n'est jamais déterminée par le LLM,
                    // même s'il l'inclut dans sa réponse malgré la consigne.
                    if (branch == Models.ClinicalObservationBranch.Vigilance) continue;

                    var card = session.Cards.FirstOrDefault(c => c.Branch == branch);
                    if (card == null) continue;

                    // Nouveau format {"titre": "...", "options": [...]}. Repli sur l'ancien format
                    // (tableau direct d'options) si jamais le modèle répond dans l'ancienne forme.
                    System.Text.Json.JsonElement optionsElement = prop.Value;
                    if (prop.Value.ValueKind == System.Text.Json.JsonValueKind.Object)
                    {
                        if (prop.Value.TryGetProperty("titre", out var titreEl) &&
                            titreEl.ValueKind == System.Text.Json.JsonValueKind.String)
                        {
                            var titre = titreEl.GetString();
                            if (!string.IsNullOrWhiteSpace(titre))
                                card.Title = titre.Trim();
                        }
                        if (!prop.Value.TryGetProperty("options", out optionsElement))
                            continue;
                    }

                    if (optionsElement.ValueKind != System.Text.Json.JsonValueKind.Array) continue;

                    var suggestions = optionsElement.EnumerateArray()
                        .Select(e => e.GetString() ?? "")
                        .Where(s => !string.IsNullOrWhiteSpace(s))
                        .Take(4)
                        .ToList();

                    if (suggestions.Count > 0)
                        card.SetOptions(suggestions);
                }

                if (modeCourant) _suggestionsGenerated = true;
                if (modeCourant) SuggestionsStatus = "✨ Suggestions IA — basées sur l'interrogatoire";
            }
            // Ici, l'interrogatoire n'est JAMAIS vide : le garde-fou en tête de méthode
            // (NoteContent vide → retour anticipé, sans exception) l'a déjà écarté. Un message
            // qui l'évoquerait comme cause possible induirait le médecin en erreur — d'où deux
            // messages distincts selon la cause réelle, plutôt qu'un message générique.
            catch (InvalidOperationException ex)
            {
                // ex.Message porte la raison réelle renvoyée par le provider (ex. "Erreur 401:
                // Unauthorized" pour un modèle Ollama Cloud sans authentification configurée) —
                // "service LLM indisponible" était trompeur quand un modèle est bien sélectionné
                // et actif : l'appel a échoué pour une raison précise, pas par absence de modèle.
                System.Diagnostics.Debug.WriteLine($"[ObservationSuggestions] Échec de l'appel LLM : {ex.Message}");
                if (modeCourant) SuggestionsStatus = $"ℹ️ Options génériques — échec de l'appel au modèle : {ex.Message}";
            }
            catch (Exception ex) when (ex is FormatException or System.Text.Json.JsonException)
            {
                System.Diagnostics.Debug.WriteLine($"[ObservationSuggestions] Réponse LLM non exploitable : {ex.Message}");
                if (modeCourant) SuggestionsStatus = "ℹ️ Options génériques — réponse du modèle non exploitable (modèle probablement trop petit pour ce format ; essayez-en un plus grand).";
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[ObservationSuggestions] Erreur inattendue : {ex.Message}");
                if (modeCourant) SuggestionsStatus = "ℹ️ Options génériques — échec de la génération IA.";
            }
            finally
            {
                if (modeCourant) IsGeneratingSuggestions = false;
            }
        }

        // ── Correction d'une consultation déjà enregistrée ──────────────────────

        /// <summary>
        /// Convertit les cartes relues en session d'observations, pour réutiliser les générateurs
        /// existants plutôt que d'en écrire des variantes qui divergeraient avec le temps.
        /// </summary>
        private ClinicalObservationsSession SessionDepuisCartesPassees()
        {
            var session = new ClinicalObservationsSession { CreatedAt = DateTime.Now };
            foreach (var c in PastClinicalCards)
            {
                var carte = new ClinicalObservationCard
                {
                    Title    = c.Title,
                    FreeText = c.FreeText
                };
                carte.SetOptions(
                    c.Options.Select(o => o.Label),
                    c.Options.Where(o => o.IsSelected).Select(o => o.Label));
                session.Cards.Add(carte);
            }
            return session;
        }

        /// <summary>
        /// Refait proposer par le modèle les intitulés d'axes et leurs qualificatifs, à partir de
        /// l'interrogatoire de CETTE consultation.
        ///
        /// Efface les cases cochées, et le dit avant : le modèle réinvente les intitulés, si bien
        /// que les choix précédents ne se rattachent plus à rien. D'où la confirmation préalable.
        /// </summary>
        private async Task RegenererSuggestionsPassees()
        {
            if (_llmService == null || string.IsNullOrWhiteSpace(PastInterrogatoireText))
            {
                PastRegenStatus = "Interrogatoire absent : rien à partir de quoi proposer des axes.";
                return;
            }

            var coches = PastClinicalCards.Count(c => c.HasSelection);
            var avertissement = coches > 0
                ? $"\n\n{coches} axe(s) comportent déjà des éléments cochés : ils seront effacés."
                : "";

            var reponse = System.Windows.MessageBox.Show(
                "Refaire proposer les axes et les qualificatifs par l'IA, à partir de l'interrogatoire ?" + avertissement,
                "Régénérer les suggestions",
                System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Question);
            if (reponse != System.Windows.MessageBoxResult.Yes) return;

            IsRegeneratingPast = true;
            PastRegenStatus = "⏳ Nouvelles suggestions en cours…";
            try
            {
                // Session jetable, remplie par le MÊME générateur que la consultation en cours :
                // un second prompt aurait divergé de celui-ci à la première retouche.
                var session = new ClinicalObservationsSession { CreatedAt = DateTime.Now };
                foreach (var (branche, titre) in AxesStandard)
                {
                    var carte = new ClinicalObservationCard { Branch = branche, Title = titre };
                    carte.SetOptions(CatalogueParDefaut(titre));
                    session.Cards.Add(carte);
                }

                await GenerateObservationSuggestionsAsync(PastInterrogatoireText, session);

                PastClinicalCards.Clear();
                foreach (var carte in session.Cards)
                {
                    var passee = new PastClinicalCard
                    {
                        Title = carte.Title,
                        SelectedOptions = new List<string>(),
                        FreeText = ""
                    };
                    RemplirOptions(passee, carte.OptionItems.Select(o => o.Label).ToList());
                    PastClinicalCards.Add(passee);
                }

                PastRegenStatus = $"✅ {PastClinicalCards.Count} axes proposés — cochez, puis « Rédiger et enregistrer ».";
            }
            catch (Exception ex)
            {
                PastRegenStatus = $"❌ Erreur : {ex.Message}";
            }
            finally { IsRegeneratingPast = false; }
        }

        /// <summary>
        /// Réécrit la rédaction clinique à partir des cartes telles qu'elles sont maintenant.
        /// Remplace le texte précédent — c'est le but : la correction doit se substituer à l'ancienne
        /// version, pas s'y ajouter.
        /// </summary>
        private async Task RegenererRedactionPassee()
        {
            if (_llmService == null) return;

            if (!PastClinicalCards.Any(c => c.HasSelection))
            {
                PastRegenStatus = "Aucun élément coché : il n'y a rien à rédiger.";
                return;
            }

            IsRegeneratingPast = true;
            PastRegenStatus = "⏳ Nouvelle rédaction clinique…";
            try
            {
                var session   = SessionDepuisCartesPassees();
                var narratif  = await GenerateClinicalNarrativeAsync(session);

                PastObservationsNarrative = string.IsNullOrWhiteSpace(narratif)
                    ? BuildFallbackNarrative(session)
                    : narratif;

                PastRegenStatus = "✅ Rédaction remplacée — enregistrement en cours…";
            }
            catch (Exception ex)
            {
                PastRegenStatus = $"❌ Erreur : {ex.Message}";
            }
            finally { IsRegeneratingPast = false; }
        }

        /// <summary>
        /// Refait la synthèse initiale de cette consultation. Demande confirmation quand un texte
        /// est déjà présent : il a pu être retouché à la main, et la régénération l'écrase.
        /// </summary>
        private async Task RegenererSynthesePassee()
        {
            if (_llmService == null) return;

            // Sans matière, le modèle rédige une synthèse qui constate l'absence de matière : mieux
            // vaut le dire ici que de laisser ce texte remplacer une synthèse valable.
            if (string.IsNullOrWhiteSpace(PastInterrogatoireText) &&
                string.IsNullOrWhiteSpace(PastObservationsNarrative))
            {
                PastRegenStatus = "Interrogatoire et observations vides : rien à synthétiser.";
                return;
            }

            if (!string.IsNullOrWhiteSpace(PastSynthesisContent))
            {
                var reponse = System.Windows.MessageBox.Show(
                    "Régénérer la synthèse remplacera le texte actuel, y compris vos éventuelles retouches.\n\nContinuer ?",
                    "Régénérer la synthèse",
                    System.Windows.MessageBoxButton.YesNo,
                    System.Windows.MessageBoxImage.Warning);
                if (reponse != System.Windows.MessageBoxResult.Yes) return;
            }

            IsRegeneratingPast = true;
            PastRegenStatus = "⏳ Nouvelle synthèse…";
            try
            {
                await PreparerModeleAsync("synthese_initiale", s => PastRegenStatus = s);

                var prompt = new System.Text.StringBuilder();
                prompt.AppendLine("Rédige la synthèse initiale d'une première consultation en pédopsychiatrie, à partir de l'interrogatoire et des observations cliniques ci-dessous.");
                prompt.AppendLine("Style clinique sobre, structuré par sous-titres markdown. Aucune invention : uniquement ce qui figure ci-dessous.");
                prompt.AppendLine();
                prompt.AppendLine("## Interrogatoire");
                prompt.AppendLine(PastInterrogatoireText);
                prompt.AppendLine();
                prompt.AppendLine("## Observations cliniques");
                prompt.AppendLine(PastObservationsNarrative);

                var (ok, resultat, err) = await _llmService.ChatAsync(prompt.ToString(), new(), maxTokens: 2000);

                if (!ok || string.IsNullOrWhiteSpace(resultat))
                {
                    PastRegenStatus = $"❌ Échec : {err ?? "réponse vide"} — synthèse inchangée.";
                    return;
                }

                PastSynthesisContent = resultat.Trim();
                PastRegenStatus = "✅ Synthèse remplacée — pensez à enregistrer.";
            }
            catch (Exception ex)
            {
                PastRegenStatus = $"❌ Erreur : {ex.Message}";
            }
            finally { IsRegeneratingPast = false; }
        }

        private async Task<string> GenerateClinicalNarrativeAsync(ClinicalObservationsSession obs)
        {
            if (_llmService == null) return "";
            if (!obs.Cards.Any(c => c.HasAnySelection)) return "";

            var prompt = new System.Text.StringBuilder();
            prompt.AppendLine("Rédige un paragraphe descriptif d'observations cliniques pédopsychiatriques à partir des éléments ci-dessous.");
            prompt.AppendLine();
            prompt.AppendLine("RÈGLES STRICTES — À RESPECTER ABSOLUMENT :");
            prompt.AppendLine("❌ AUCUN diagnostic, AUCUNE hypothèse diagnostique, AUCUNE étiquette pathologique.");
            prompt.AppendLine("❌ AUCUNE suggestion de prise en charge, d'examen complémentaire, de bilan, de traitement.");
            prompt.AppendLine("❌ AUCUNE recommandation, AUCUN \"justifiant\", AUCUN \"évoquant\", AUCUN \"pouvant suggérer\".");
            prompt.AppendLine("❌ NE PAS interpréter, NE PAS inférer, NE PAS conclure.");
            prompt.AppendLine("✅ UNIQUEMENT décrire factuellement ce qui a été observé pendant l'entretien.");
            prompt.AppendLine("✅ Style médical neutre, télégraphique, à l'imparfait/présent descriptif.");
            prompt.AppendLine("✅ Un seul paragraphe, 4-8 phrases maximum.");
            prompt.AppendLine();
            prompt.AppendLine("ÉLÉMENTS OBSERVÉS :");
            foreach (var card in obs.Cards)
            {
                if (!card.HasAnySelection) continue;
                prompt.Append("- ").Append(card.Title).Append(" : ").Append(card.SelectedOptionsText);
                if (!string.IsNullOrWhiteSpace(card.FreeText))
                    prompt.Append(" — ").Append(card.FreeText.Trim());
                prompt.AppendLine();
            }
            prompt.AppendLine();
            prompt.AppendLine("Rends UNIQUEMENT le paragraphe, sans titre, sans préambule, sans formule de clôture.");

            var (ok, result, _) = await _llmService.ChatAsync(prompt.ToString(), new(), maxTokens: 400);
            return ok ? result.Trim() : "";
        }

        #endregion

        #region Synthèse Initiale V0d

        private InitialSynthesisWeights _synthesisWeights = new();
        public InitialSynthesisWeights SynthesisWeights
        {
            get => _synthesisWeights;
            set => SetProperty(ref _synthesisWeights, value);
        }

        private bool _isSynthesisMode = false;
        public bool IsSynthesisMode
        {
            get => _isSynthesisMode;
            set
            {
                if (SetProperty(ref _isSynthesisMode, value))
                {
                    OnPropertyChanged(nameof(IsInSaisieMode));
                    OnPropertyChanged(nameof(IsInExtractionMode));
                    OnPropertyChanged(nameof(IsInFinalNoteMode));
                }
            }
        }

        private string _synthesisContent = "";
        public string SynthesisContent
        {
            get => _synthesisContent;
            set => SetProperty(ref _synthesisContent, value);
        }

        private bool _areWeightsLoading = false;
        public bool AreWeightsLoading
        {
            get => _areWeightsLoading;
            set => SetProperty(ref _areWeightsLoading, value);
        }

        private bool _isGeneratingSynthesis = false;
        public bool IsGeneratingSynthesis
        {
            get => _isGeneratingSynthesis;
            set => SetProperty(ref _isGeneratingSynthesis, value);
        }

        private string _synthesisStatusMessage = "";
        public string SynthesisStatusMessage
        {
            get => _synthesisStatusMessage;
            set => SetProperty(ref _synthesisStatusMessage, value);
        }

        // V0d : Documents importés
        public ObservableCollection<ImportedConsultationDocument> ImportedDocuments { get; } = new();

        private bool _isImportingDocument = false;
        public bool IsImportingDocument
        {
            get => _isImportingDocument;
            set => SetProperty(ref _isImportingDocument, value);
        }

        // Statut de l'action "Documents" globale (depuis la zone Med Suggestions)
        private string _medDocumentStatus = "";
        public string MedDocumentStatus
        {
            get => _medDocumentStatus;
            set => SetProperty(ref _medDocumentStatus, value);
        }

        private void SwitchToSynthesis()
        {
            // Filet de sécurité : la Restitution 1er entretien ne quitte plus le type 1ère
            // consultation (depuis le 28/09/2026), mais d'autres chemins peuvent y arriver en
            // « Normal » — sans cette ligne, toute la barre des étapes resterait masquée.
            ConsultationType = ConsultationType.PremiereConsultation;
            ResetWorkspaceModes();
            IsSynthesisMode = true;
        }

        private async Task ProposeWeightsAsync()
        {
            AreWeightsLoading = true;
            SynthesisStatusMessage = "⏳ Analyse des données...";

            try
            {
                if (_llmService == null) return;

                // Construire le prompt pour proposer les poids
                var prompt = BuildWeightProposalPrompt();
                var (success, response, _) = await _llmService.ChatAsync(prompt, new(), maxTokens: 500);

                if (success)
                {
                    // Parser la réponse JSON pour extraire les poids proposés
                    var weights = ExtractWeightsFromResponse(response);

                    SynthesisWeights.InterrogatoireWeight = weights.ContainsKey("interrogatoire")
                        ? weights["interrogatoire"]
                        : 0.5;

                    SynthesisWeights.ObservationsWeight = weights.ContainsKey("observations")
                        ? weights["observations"]
                        : 0.8;

                    SynthesisWeights.DocumentWeights = weights
                        .Where(kv => !kv.Key.StartsWith("interrogatoire") && !kv.Key.StartsWith("observations"))
                        .ToDictionary(kv => kv.Key, kv => kv.Value);

                    SynthesisWeights.LLMJustification = ExtractJustificationFromResponse(response);

                    SynthesisStatusMessage = "✅ Poids proposés (ajustable via sliders)";
                }
                else
                {
                    SynthesisStatusMessage = "❌ Erreur: " + response;
                }
            }
            catch (Exception ex)
            {
                SynthesisStatusMessage = $"❌ Erreur: {ex.Message}";
            }
            finally
            {
                AreWeightsLoading = false;
            }
        }

        private async Task GenerateSynthesisAsync()
        {
            IsGeneratingSynthesis = true;

            await PreparerModeleAsync("synthese_initiale", s => SynthesisStatusMessage = s);

            SynthesisStatusMessage = "⏳ Génération synthèse pondérée...";

            try
            {
                if (_llmService == null) return;

                // Construire le JSON structuré avec données + poids validés
                var synthesisJSON = BuildInitialSynthesisJSON(SynthesisWeights);

                var prompt = BuildSynthesisGenerationPrompt(synthesisJSON);

                var (success, synthesis, _) = await _llmService.ChatAsync(prompt, new(), maxTokens: 2000);

                if (success)
                {
                    SynthesisContent = synthesis;
                    SynthesisStatusMessage = "✅ Synthèse générée avec succès";
                }
                else
                {
                    SynthesisStatusMessage = "❌ Erreur génération: " + synthesis;
                }
            }
            catch (Exception ex)
            {
                SynthesisStatusMessage = $"❌ Erreur: {ex.Message}";
            }
            finally
            {
                IsGeneratingSynthesis = false;
                ScheduleDraftSave();
            }
        }

        private Task SaveSynthesisAsync()
        {
            if (string.IsNullOrEmpty(SynthesisContent))
            {
                SynthesisStatusMessage = "❌ Aucune synthèse à sauvegarder";
                return Task.CompletedTask;
            }

            if (_currentPatient == null || string.IsNullOrEmpty(_currentPatient.DirectoryPath))
            {
                SynthesisStatusMessage = "❌ Patient non disponible";
                return Task.CompletedTask;
            }

            try
            {
                var now = DateTime.Now;
                var synthesisWithMetadata = $@"---
date_synthese: {now:yyyy-MM-ddTHH:mm:ss}
type: initial_consultation
weights:
  interrogatoire: {SynthesisWeights.InterrogatoireWeight:F1}
  observations: {SynthesisWeights.ObservationsWeight:F1}
  moyenne: {SynthesisWeights.AverageWeight:F1}
justification: {SynthesisWeights.LLMJustification ?? ""}
---

{SynthesisContent}";

                // Sauvegarder dans {patientDir}/synthese/synthese.md (lu par le dossier patient)
                var syntheseDir  = Path.Combine(_currentPatient.DirectoryPath, "synthese");
                Directory.CreateDirectory(syntheseDir);
                var synthesePath = Path.Combine(syntheseDir, "synthese.md");

                // Backup de l'ancienne synthèse si elle existe
                if (File.Exists(synthesePath))
                {
                    var backupPath = Path.Combine(syntheseDir, $"synthese_backup_{now:yyyyMMdd_HHmmss}.md");
                    try { File.Copy(synthesePath, backupPath, true); } catch { }
                }

                File.WriteAllText(synthesePath, synthesisWithMetadata, System.Text.Encoding.UTF8);

                SynthesisStatusMessage = $"✅ Synthèse sauvegardée";

                // Recharge la synthèse dans le dossier bleu pour qu'elle soit immédiatement visible
                LoadPatientSynthesisFromDisk();

                // Enchaîne automatiquement sur l'étape suivante (Restitution 1er entretien) — le
                // bouton « ← Retour Synthèse » de cette étape permet de revenir en arrière.
                IsSynthesisMode = false;
                EnterRestitutionMode();
            }
            catch (Exception ex)
            {
                SynthesisStatusMessage = $"❌ Erreur sauvegarde: {ex.Message}";
            }

            return Task.CompletedTask;
        }

        // Import géré par ConsultationModeControl.xaml.cs (code-behind)
        // car nécessite OpenFileDialog / ScanDocumentDialog (UI)
        private Task ImportDocumentAsync() => Task.CompletedTask;

        // Helpers

        private string BuildWeightProposalPrompt()
        {
            var interrogatoireData = BuildInterrogatoireJSON();
            var observationsData = BuildObservationsJSON();
            var documentsSection = "";

            if (ImportedDocuments.Count > 0)
            {
                documentsSection = @"

DOCUMENTS IMPORTÉS (bilans, rapports, etc.):
" + string.Join("\n", ImportedDocuments.Select(d =>
    $@"- {d.FileName} (Catégorie: {d.Category})
  Synthèse: {d.DocumentSynthesis}"));
            }

            return $@"Tu es un clinicien expérimenté en pédopsychiatrie évaluant la qualité des données d'une 1ère consultation.

DONNÉES COLLECTÉES:

INTERROGATOIRE (anamnèse parentale):
{interrogatoireData}

OBSERVATIONS CLINIQUES DIRECTES (examen enfant):
{observationsData}
{documentsSection}

TÂCHE: Évalue la FIABILITÉ et PERTINENCE diagnostique de chaque source de données pour cette synthèse initiale.

Critères d'évaluation:
- COMPLÉTUDE: Toutes les zones ont-elles été explorées?
- COHÉRENCE: Les informations sont-elles cohérentes/compatibles?
- CLARTÉ: Le contenu est-il précis et non ambigu?
- RELEVANCE: Les informations sont-elles pertinentes au motif?
- DÉTAIL CLINIQUE: Suffisant pour une première évaluation?

Échelle de poids (0.1-1.0):
- 0.9-1.0: Très complet, cohérent, cliniquement riche
- 0.7-0.8: Bon coverage, fiable, quelques détails manquants
- 0.5-0.6: Moyen, partiellement complet
- 0.3-0.4: Limité, incomplet
- 0.1-0.2: Très partiel, peu fiable pour synthèse

Réponds en JSON valide:" + (ImportedDocuments.Count > 0 ? @"
{{
  ""weights"": {{
    ""interrogatoire"": 0.X,
    ""observations"": 0.X,
    ""documents"": {{
      // Pour chaque document: ""document_id"": 0.X
    }}
  }},
  ""justification"": ""Courte analyse de la fiabilité de chaque composant""
}}" : @"
{{
  ""weights"": {{
    ""interrogatoire"": 0.X,
    ""observations"": 0.X
  }},
  ""justification"": ""Courte analyse de la fiabilité de chaque composant""
}}");
        }

        private string BuildInterrogatoireJSON()
        {
            return System.Text.Json.JsonSerializer.Serialize(new
            {
                transcription = TranscriptionInput ?? "",
                blocks_count = InterrogatoireBlocks?.Count ?? 0,
                blocks_filled = InterrogatoireBlocks?.Count(b => b.ProgressPct > 0) ?? 0
            }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        }

        private string BuildObservationsJSON()
        {
            return System.Text.Json.JsonSerializer.Serialize(new
            {
                total_cards = _clinicalObservations.Cards.Count,
                filled_cards = _clinicalObservations.Cards.Count(c => c.SelectedOption != null),
                observations = _clinicalObservations.Cards.Select(c => new
                {
                    branch = c.Branch.ToString(),
                    title = c.Title,
                    selected = c.SelectedOption
                }).ToList()
            }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        }

        private Dictionary<string, double> ExtractWeightsFromResponse(string response)
        {
            try
            {
                var json = System.Text.Json.JsonDocument.Parse(response);
                var weights = new Dictionary<string, double>();

                if (json.RootElement.TryGetProperty("weights", out var weightsObj))
                {
                    foreach (var prop in weightsObj.EnumerateObject())
                    {
                        if (double.TryParse(prop.Value.ToString(), out var weight))
                        {
                            weights[prop.Name] = Math.Clamp(weight, 0.1, 1.0);
                        }
                    }
                }

                return weights;
            }
            catch
            {
                return new Dictionary<string, double>();
            }
        }

        private string ExtractJustificationFromResponse(string response)
        {
            try
            {
                var json = System.Text.Json.JsonDocument.Parse(response);
                if (json.RootElement.TryGetProperty("justification", out var justif))
                {
                    return justif.GetString() ?? "";
                }
            }
            catch { }

            return "";
        }

        private string BuildInitialSynthesisJSON(InitialSynthesisWeights weights)
        {
            var data = new
            {
                interrogatoire = BuildInterrogatoireJSON(),
                observations = BuildObservationsJSON()
            };

            // Inclure les documents importés s'il y en a
            var documentsList = ImportedDocuments.Select(d => new
            {
                document_id = d.DocumentId,
                file_name = d.FileName,
                category = d.Category,
                synthesis = d.DocumentSynthesis
            }).ToList();

            return System.Text.Json.JsonSerializer.Serialize(new
            {
                consultation_type = "premiere_consultation",
                weights = new
                {
                    interrogatoire = weights.InterrogatoireWeight,
                    observations = weights.ObservationsWeight,
                    documents = ImportedDocuments.ToDictionary(d => d.DocumentId, d => d.Weight),
                    moyenne = weights.AverageWeight
                },
                data = new
                {
                    interrogatoire = BuildInterrogatoireJSON(),
                    observations = BuildObservationsJSON(),
                    documents = documentsList
                }
            }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        }

        private string BuildSynthesisGenerationPrompt(string synthesisJSON)
        {
            return $@"Tu es un pédopsychiatre rédigeant la synthèse d'une première consultation. Voici les données recueillies :

{synthesisJSON}

RÈGLES ABSOLUES :
❌ Aucun diagnostic, hypothèse diagnostique ou étiquette pathologique.
❌ Aucune recommandation thérapeutique, bilan ou projet de soin.
❌ Aucune mention de poids, fiabilité, source ou méthode de collecte.
❌ Aucune interprétation spéculative.
✅ Style médical direct, factuel, à l'imparfait ou au présent descriptif.
✅ Intègre naturellement les données parentales ET les observations cliniques sans les distinguer en sections séparées.

STRUCTURE OBLIGATOIRE (Markdown, sections courtes et épurées) :

# Synthèse Initiale – Première Consultation

## Contexte
[2-3 lignes : prénom/âge, motif de consultation, mode de venue]

## Profil clinique
[3-5 lignes : description de l'enfant tel qu'observé — contact, langage, psychomotricité, mimiques, rapport au cadre]

## État émotionnel et comportement
[3-5 lignes : humeur, anxiété, comportement rapporté à la maison et observé en séance]

## Développement et parcours
[3-5 lignes : éléments développementaux, scolarité, bilans antérieurs, prises en charge en cours]

Rédige uniquement le document. Pas de préambule, pas de conclusion, pas de commentaire sur les données.";
        }

        #endregion

        #region Restitution aux Parents V0e

        private RestitutionAuxParents _restitution = new();
        public RestitutionAuxParents Restitution
        {
            get => _restitution;
            set => SetProperty(ref _restitution, value);
        }

        /// <summary>
        /// Remet le formulaire de restitution à blanc — accompagnant, suite recommandée, séances,
        /// notes. Les deux listes déroulantes lisent leur valeur par un INDEX : recréer l'objet ne
        /// suffit pas, il faut aussi prévenir ces index, sinon l'écran garde le choix de la
        /// consultation précédente (signalé le 28/09/2026 : « Mère » restait coché d'un patient
        /// à l'autre).
        /// </summary>
        private void ReinitialiserRestitution()
        {
            _restitution = new RestitutionAuxParents();
            OnPropertyChanged(nameof(Restitution));
            OnPropertyChanged(nameof(RestitutionAccompagnantIndex));
            OnPropertyChanged(nameof(RestitutionTypeSuiviIndex));
            RestitutionStatusMessage = "";
        }

        // Index ComboBox (0=LesDeux,1=Mere,2=Pere,3=GrandParents,4=Educateur,5=Autre)
        public int RestitutionAccompagnantIndex
        {
            get => (int)_restitution.TypeAccompagnant;
            set
            {
                _restitution.TypeAccompagnant = (TypeAccompagnant)value;
                OnPropertyChanged(nameof(RestitutionAccompagnantIndex));
                OnPropertyChanged(nameof(Restitution));
            }
        }

        // Index ComboBox (0=SuiviPedopsychiatrique,1=AucunSuiviNecessaire,2=AutreSuiviRecommande,3=OrientationStructureSpecialisee)
        public int RestitutionTypeSuiviIndex
        {
            get => (int)_restitution.TypeSuivi;
            set
            {
                _restitution.TypeSuivi = (TypeSuiviRecommande)value;
                OnPropertyChanged(nameof(RestitutionTypeSuiviIndex));
                OnPropertyChanged(nameof(Restitution));
            }
        }

        private bool _isSelectingRestitutionTypeMode = false;
        public bool IsSelectingRestitutionTypeMode
        {
            get => _isSelectingRestitutionTypeMode;
            set => SetProperty(ref _isSelectingRestitutionTypeMode, value);
        }

        private bool _isDossierRestitutionCliniqueMode = false;
        public bool IsDossierRestitutionCliniqueMode
        {
            get => _isDossierRestitutionCliniqueMode;
            set => SetProperty(ref _isDossierRestitutionCliniqueMode, value);
        }

        private ViewModels.Restitutions.RestitutionEditorViewModel? _restitutionEditor;
        public ViewModels.Restitutions.RestitutionEditorViewModel? RestitutionEditor
        {
            get => _restitutionEditor;
            set => SetProperty(ref _restitutionEditor, value);
        }

        private bool _isRestitutionMode = false;
        public bool IsRestitutionMode
        {
            get => _isRestitutionMode;
            set
            {
                if (SetProperty(ref _isRestitutionMode, value))
                {
                    OnPropertyChanged(nameof(IsInSaisieMode));
                    OnPropertyChanged(nameof(IsInExtractionMode));
                    OnPropertyChanged(nameof(IsInFinalNoteMode));
                    OnPropertyChanged(nameof(IsRestitutionFormMode));
                }
            }
        }

        private bool _isRestitutionReviewMode = false;
        public bool IsRestitutionReviewMode
        {
            get => _isRestitutionReviewMode;
            set
            {
                if (SetProperty(ref _isRestitutionReviewMode, value))
                    OnPropertyChanged(nameof(IsRestitutionFormMode));
            }
        }

        public bool IsRestitutionFormMode => IsRestitutionMode && !IsRestitutionReviewMode;

        // Champs éditables après génération LLM
        private string _reviewIntro = "";
        public string ReviewIntro { get => _reviewIntro; set => SetProperty(ref _reviewIntro, value); }

        private string _reviewMotif = "";
        public string ReviewMotif { get => _reviewMotif; set => SetProperty(ref _reviewMotif, value); }

        private string _reviewForces = "";
        public string ReviewForces { get => _reviewForces; set => SetProperty(ref _reviewForces, value); }

        private string _reviewDefis = "";
        public string ReviewDefis { get => _reviewDefis; set => SetProperty(ref _reviewDefis, value); }

        private string _reviewBilansSynthese = "";
        public string ReviewBilansSynthese { get => _reviewBilansSynthese; set => SetProperty(ref _reviewBilansSynthese, value); }

        private bool _isGeneratingRestitution = false;
        public bool IsGeneratingRestitution
        {
            get => _isGeneratingRestitution;
            set => SetProperty(ref _isGeneratingRestitution, value);
        }

        private string _restitutionStatusMessage = "";
        public string RestitutionStatusMessage
        {
            get => _restitutionStatusMessage;
            set => SetProperty(ref _restitutionStatusMessage, value);
        }

        /// <summary>Depuis le panneau latéral "Dossiers de Restitution" — seul choix restant : le dossier clinique complet.</summary>
        private void SwitchToRestitution()
        {
            if (!ConfirmAbandonConsultationEnCoursSiBesoin()) return;
            ConsultationType = ConsultationType.Normal;
            IsEditingConsultation = false;
            ResetWorkspaceModes();
            StartRestitution("DossierClinique");
        }

        /// <summary>Depuis le fil de la 1ère consultation — bouton "Restitution 1er entretien" à côté de Synthèse Initiale.</summary>
        private void SwitchToRestitutionPremiereConsultation()
        {
            if (!ConfirmAbandonConsultationEnCoursSiBesoin()) return;
            EnterRestitutionMode();
        }

        /// <summary>Bascule vers l'étape « Restitution 1er entretien » — appelé au clic sur le
        /// bouton dédié ET automatiquement après la sauvegarde de la Synthèse (Étape 3). Pas de
        /// vérification d'abandon ici : on vient de sauvegarder, rien n'est perdu.</summary>
        private void EnterRestitutionMode()
        {
            // La Restitution 1er entretien est une ÉTAPE de la 1ère consultation, comme les
            // Observations ou la Synthèse : on reste dans son fil. Ce code avait été repris de la
            // restitution du dossier clinique, qui, elle, quitte la 1ère consultation — d'où un
            // passage en type « Normal » qui faisait disparaître la rangée des étapes, seule de
            // toutes les étapes (signalé le 28/09/2026). C'est « Terminer » qui referme le fil.
            ResetWorkspaceModes();
            StartRestitution("PremiereConsultation");
        }

        private bool ConfirmAbandonConsultationEnCoursSiBesoin()
        {
            if (!IsEditingConsultation || !HasUnsavedConsultation()) return true;

            var r = System.Windows.MessageBox.Show(
                "Une consultation est en cours et n'a pas été sauvegardée.\n\nAbandonner la consultation en cours pour créer la restitution ?",
                "Consultation en cours",
                System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Warning);
            return r == System.Windows.MessageBoxResult.Yes;
        }

        private void StartRestitution(string type)
        {
            IsSelectingRestitutionTypeMode = false;
            if (type == "PremiereConsultation")
            {
                IsRestitutionMode = true;
                if (string.IsNullOrWhiteSpace(_restitution.NomAccompagnant) && CurrentPatient != null)
                    _restitution.NomAccompagnant = "";
                RestitutionStatusMessage = "";
            }
            else if (type == "DossierClinique")
            {
                var dossier = new DossierRestitutionInitial
                {
                    PatientNomComplet = CurrentPatient?.NomComplet ?? "Inconnu"
                };
                var pathService    = new PathService();
                var syntheseSvc    = new MedCompanion.Services.Synthesis.SyntheseGlobaleService(pathService);
                var projetSvc      = new MedCompanion.Services.Therapeutique.ProjetTherapeutiqueService(pathService);
                var dossierReader  = new MedCompanion.Services.Restitutions.DossierReaderService(pathService, syntheseSvc, projetSvc, _evaluationPhaseService);
                var suggesterService = new RestitutionSuggesterService(
                    _llmService!,
                    dossierReader,
                    syntheseSvc,
                    projetSvc,
                    new MedCompanion.Services.PatientContextService(
                        _storageService ?? new MedCompanion.StorageService(pathService),
                        new MedCompanion.Services.PatientIndexService(pathService)
                    )
                );
                
                var previewService = new MedCompanion.Services.Restitutions.RestitutionHtmlPreviewService(pathService, _evaluationPhaseService);

                Func<int, Task<bool>> editSphereAsync = (sphereNum) =>
                {
                    if (_currentPatient == null) return Task.FromResult(false);

                    // ── Cartographie V2 prioritaire. Compléter édite soit les six réponses de
                    // la feuille parents (axes 1/2/3/6/7 — le score est recalculé), soit les
                    // six cotations 0-5 d'un profil observé (4/5/8). La fiche V2 est réécrite —
                    // même liberté de correction qu'en V1.
                    string? axeV2 = sphereNum switch
                    {
                        1 => "attachement",
                        2 => "emotions",
                        3 => "langage",
                        6 => "imaginaire",
                        7 => "pensee",
                        _ => null
                    };
                    string? profilV2 = sphereNum switch
                    {
                        4 => "temperament",
                        5 => "psychomotricite",
                        8 => "attention",
                        _ => null
                    };
                    if (axeV2 != null || profilV2 != null)
                    {
                        var cartoSvc = new MedCompanion.Services.Evaluations.CartographieV2Service();
                        var cartoV2 = cartoSvc.LoadAll(_currentPatient.DirectoryPath)
                            .Where(c => c.VerseeAuDossier)
                            .OrderByDescending(c => c.Date)
                            .FirstOrDefault();
                        if (cartoV2 != null)
                        {
                            if (axeV2 != null)
                            {
                                var dlgV2 = new MedCompanion.Dialogs.AxeV2EvaluationDialog(cartoV2, axeV2)
                                {
                                    Owner = System.Windows.Application.Current?.MainWindow
                                };
                                if (dlgV2.ShowDialog() == true)
                                {
                                    cartoSvc.Save(_currentPatient.DirectoryPath, cartoV2);
                                    return Task.FromResult(true);
                                }
                                return Task.FromResult(false);
                            }

                            // Profil observé : réutilise le dialogue à curseurs (0 = non renseigné),
                            // avec les axes V2 du profil — jamais les anciens axes V1.
                            var defV2 = System.Array.Find(
                                MedCompanion.Models.Evaluations.ProfilsObservesV2.Profils,
                                p => p.Key == profilV2);
                            if (defV2 == null) return Task.FromResult(false);

                            var itemsV2 = new System.Collections.Generic.List<(string, int)>();
                            foreach (var ax in defV2.Axes)
                            {
                                cartoV2.Axes.TryGetValue($"{profilV2}.{ax.Key}", out var v);
                                itemsV2.Add((ax.Label, v));
                            }

                            var profilVm2 = new ProfileEvaluationViewModel(
                                $"{defV2.Icon} {defV2.Label}",
                                itemsV2,
                                values =>
                                {
                                    for (int i = 0; i < defV2.Axes.Length && i < values.Count; i++)
                                        cartoV2.Axes[$"{profilV2}.{defV2.Axes[i].Key}"] = values[i];
                                });
                            var dlgProfil = new MedCompanion.Dialogs.ProfileEvaluationDialog(profilVm2)
                            {
                                Owner = System.Windows.Application.Current?.MainWindow
                            };
                            if (dlgProfil.ShowDialog() == true)
                            {
                                cartoSvc.Save(_currentPatient.DirectoryPath, cartoV2);
                                return Task.FromResult(true);
                            }
                            return Task.FromResult(false);
                        }
                    }

                    var phase = _evaluationPhaseService?.LoadActive(_currentPatient.DirectoryPath);
                    if (phase == null)
                    {
                        // Fallback : dernière phase clôturée (modification directe du fichier)
                        var allPhases = _evaluationPhaseService?.LoadAll(_currentPatient.DirectoryPath)
                                        ?? new System.Collections.Generic.List<MedCompanion.Models.Evaluations.EvaluationPhase>();
                        phase = allPhases
                            .Where(p => !p.IsActive)
                            .OrderByDescending(p => p.DateCloture ?? p.DateDerniereModif)
                            .FirstOrDefault();
                    }

                    if (phase == null)
                    {
                        System.Windows.MessageBox.Show(
                            "Aucune évaluation trouvée pour ce patient.",
                            "Sphère non disponible");
                        return Task.FromResult(false);
                    }

                    MedCompanion.Models.Evaluations.ChenilleSegment? segment = sphereNum switch
                    {
                        1 => phase.CartographieEnfant.Attachement,
                        2 => phase.CartographieEnfant.Emotions,
                        3 => phase.CartographieEnfant.Langage,
                        6 => phase.CartographieEnfant.Imaginaire,
                        7 => phase.CartographieEnfant.Pensee,
                        _ => null
                    };

                    if (segment == null)
                    {
                        // Profils (4=Tempérament, 5=Psychomotricité, 8=Attention) — sliders 0-5
                        ProfileEvaluationViewModel? profileVm = sphereNum switch
                        {
                            4 => new ProfileEvaluationViewModel(
                                "🌡️ Tempérament",
                                new System.Collections.Generic.List<(string, int)>
                                {
                                    ("Niveau d'activité",        phase.CartographieEnfant.Temperament.NiveauActivite),
                                    ("Régularité",               phase.CartographieEnfant.Temperament.Regularite),
                                    ("Réactivité sensorielle",   phase.CartographieEnfant.Temperament.ReactiviteSensorielle),
                                    ("Intensité émotionnelle",   phase.CartographieEnfant.Temperament.IntensiteEmotionnelle),
                                    ("Adaptabilité",             phase.CartographieEnfant.Temperament.Adaptabilite),
                                    ("Temps de réaction",        phase.CartographieEnfant.Temperament.TempsDeReaction),
                                },
                                values =>
                                {
                                    phase.CartographieEnfant.Temperament.NiveauActivite        = values[0];
                                    phase.CartographieEnfant.Temperament.Regularite            = values[1];
                                    phase.CartographieEnfant.Temperament.ReactiviteSensorielle = values[2];
                                    phase.CartographieEnfant.Temperament.IntensiteEmotionnelle = values[3];
                                    phase.CartographieEnfant.Temperament.Adaptabilite          = values[4];
                                    phase.CartographieEnfant.Temperament.TempsDeReaction       = values[5];
                                }),
                            5 => new ProfileEvaluationViewModel(
                                "🏃 Psychomotricité",
                                new System.Collections.Generic.List<(string, int)>
                                {
                                    ("Motricité globale",    phase.CartographieEnfant.Psychomotricite.MotriciteGlobale),
                                    ("Motricité fine",       phase.CartographieEnfant.Psychomotricite.MotriciteFine),
                                    ("Tonus",                phase.CartographieEnfant.Psychomotricite.Tonus),
                                    ("Dextérité",            phase.CartographieEnfant.Psychomotricite.Dexterite),
                                    ("Coordination",         phase.CartographieEnfant.Psychomotricite.Coordination),
                                    ("Impulsivité motrice",  phase.CartographieEnfant.Psychomotricite.ImpulsiviteMotrice),
                                },
                                values =>
                                {
                                    phase.CartographieEnfant.Psychomotricite.MotriciteGlobale   = values[0];
                                    phase.CartographieEnfant.Psychomotricite.MotriciteFine      = values[1];
                                    phase.CartographieEnfant.Psychomotricite.Tonus              = values[2];
                                    phase.CartographieEnfant.Psychomotricite.Dexterite          = values[3];
                                    phase.CartographieEnfant.Psychomotricite.Coordination       = values[4];
                                    phase.CartographieEnfant.Psychomotricite.ImpulsiviteMotrice = values[5];
                                }),
                            8 => new ProfileEvaluationViewModel(
                                "🧠 Attention & Fonctions exécutives",
                                new System.Collections.Generic.List<(string, int)>
                                {
                                    ("Attention soutenue",          phase.CartographieEnfant.Attention.AttentionSoutenue),
                                    ("Attention sélective",         phase.CartographieEnfant.Attention.AttentionSelective),
                                    ("Attention divisée",           phase.CartographieEnfant.Attention.AttentionDivisee),
                                    ("Inhibition",                  phase.CartographieEnfant.Attention.Inhibition),
                                    ("Planification",               phase.CartographieEnfant.Attention.Planification),
                                    ("Flexibilité attentionnelle",  phase.CartographieEnfant.Attention.FlexibiliteAttentionnelle),
                                },
                                values =>
                                {
                                    phase.CartographieEnfant.Attention.AttentionSoutenue          = values[0];
                                    phase.CartographieEnfant.Attention.AttentionSelective         = values[1];
                                    phase.CartographieEnfant.Attention.AttentionDivisee           = values[2];
                                    phase.CartographieEnfant.Attention.Inhibition                 = values[3];
                                    phase.CartographieEnfant.Attention.Planification              = values[4];
                                    phase.CartographieEnfant.Attention.FlexibiliteAttentionnelle  = values[5];
                                }),
                            _ => null
                        };

                        if (profileVm == null) return Task.FromResult(false);

                        var profileDlg = new MedCompanion.Dialogs.ProfileEvaluationDialog(profileVm)
                        {
                            Owner = System.Windows.Application.Current?.MainWindow
                        };
                        bool? profileResult = profileDlg.ShowDialog();
                        if (profileResult == true)
                        {
                            _evaluationPhaseService?.Save(phase);
                            return Task.FromResult(true);
                        }
                        return Task.FromResult(false);
                    }

                    int? age = _currentPatient.Age;
                    var segVm = new CartographieSegmentViewModel(segment, () => age);
                    var dlg = new MedCompanion.Dialogs.SphereEvaluationDialog(segVm)
                    {
                        Owner = System.Windows.Application.Current?.MainWindow
                    };
                    bool? result = dlg.ShowDialog();
                    if (result == true)
                    {
                        _evaluationPhaseService?.Save(phase);
                        return Task.FromResult(true);
                    }
                    return Task.FromResult(false);
                };

                Func<int, Task<bool>> editFeuilleAsync = (feuilleIdx) =>
                {
                    if (_currentPatient == null) return Task.FromResult(false);

                    // ── Cartographie de l'environnement V2 prioritaire. Compléter édite les
                    // items des deux sources (feuille parents + cotations d'entretien) ; la
                    // fiche de séance 3 est réécrite — même liberté de correction qu'en V1.
                    // La feuille 5 (Cadre Éducatif) n'a pas d'équivalent V2 : elle est fusionnée
                    // dans « Cadre & repères » (feuille 4), et reste éditable en V1 seulement.
                    string? feuilleKeyV2 = feuilleIdx switch
                    {
                        1 => "famille",
                        2 => "ecole_pairs",
                        3 => "ecrans",
                        4 => "cadre_reperes",
                        _ => null
                    };
                    if (feuilleKeyV2 != null)
                    {
                        var envSvc = new MedCompanion.Services.Evaluations.SeanceEnvironnementService();
                        var seanceV2 = envSvc.LoadAll(_currentPatient.DirectoryPath)
                            .Where(s => s.HasCotationEnv || s.HasReponsesParent)
                            .OrderByDescending(s => s.Date)
                            .FirstOrDefault();
                        if (seanceV2 != null)
                        {
                            var dlgEnvV2 = new MedCompanion.Dialogs.FeuilleEnvV2EvaluationDialog(seanceV2, feuilleKeyV2)
                            {
                                Owner = System.Windows.Application.Current?.MainWindow
                            };
                            if (dlgEnvV2.ShowDialog() == true)
                            {
                                envSvc.Save(_currentPatient.DirectoryPath, seanceV2);
                                return Task.FromResult(true);
                            }
                            return Task.FromResult(false);
                        }
                    }

                    var phase = _evaluationPhaseService?.LoadActive(_currentPatient.DirectoryPath);
                    if (phase == null)
                    {
                        var allPhases = _evaluationPhaseService?.LoadAll(_currentPatient.DirectoryPath)
                                        ?? new System.Collections.Generic.List<MedCompanion.Models.Evaluations.EvaluationPhase>();
                        phase = allPhases
                            .Where(p => !p.IsActive)
                            .OrderByDescending(p => p.DateCloture ?? p.DateDerniereModif)
                            .FirstOrDefault();
                    }

                    if (phase == null)
                    {
                        System.Windows.MessageBox.Show(
                            "Aucune évaluation trouvée pour ce patient.",
                            "Feuille non disponible");
                        return Task.FromResult(false);
                    }

                    MedCompanion.Models.Evaluations.FeuilleEnvironnement? feuille = feuilleIdx switch
                    {
                        1 => phase.CartographieEnvironnement.Famille,
                        2 => phase.CartographieEnvironnement.EcolePairs,
                        3 => phase.CartographieEnvironnement.EcransMedias,
                        4 => phase.CartographieEnvironnement.ValeursSocietales,
                        5 => phase.CartographieEnvironnement.CadreEducatif,
                        _ => null
                    };

                    if (feuille == null) return Task.FromResult(false);

                    var feuilleVm = new FeuilleEvaluationViewModel(feuille);
                    var feuilleDialog = new MedCompanion.Dialogs.FeuilleEvaluationDialog(feuilleVm)
                    {
                        Owner = System.Windows.Application.Current?.MainWindow
                    };
                    bool? feuilleResult = feuilleDialog.ShowDialog();
                    if (feuilleResult == true)
                    {
                        _evaluationPhaseService?.Save(phase);
                        return Task.FromResult(true);
                    }
                    return Task.FromResult(false);
                };

                var editorVm = new ViewModels.Restitutions.RestitutionEditorViewModel(
                    dossier,
                    CurrentPatient?.NomComplet ?? "Inconnu",
                    new RestitutionService(pathService),
                    suggesterService,
                    dossierReader,
                    previewService,
                    editSphereAsync,
                    editFeuilleAsync
                );

                // Ouverture dans une fenêtre indépendante redimensionnable. L'utilisateur peut
                // la maximiser ou la déplacer sur un second écran sans perdre la consultation.
                var win = new MedCompanion.Views.Restitutions.RestitutionEditorWindow(editorVm)
                {
                    Owner = System.Windows.Application.Current?.MainWindow
                };
                win.Show();

                RestitutionEditor = editorVm;
                editorVm.RequestClose += () => { RestitutionEditor = null; };
                editorVm.PdfExported += pdfPath =>
                {
                    var patient = CurrentPatient;
                    if (patient != null)
                        System.Windows.Application.Current?.Dispatcher.InvokeAsync(
                            async () => await RestitutionsHub.LoadForPatientAsync(patient));
                };
            }
        }

        // Étape 1 : LLM génère les champs → mode révision
        private async Task GenerateRestitutionAsync()
        {
            if (_llmService == null) return;

            IsGeneratingRestitution = true;

            await PreparerModeleAsync("restitution", s => RestitutionStatusMessage = s);

            RestitutionStatusMessage = "⏳ Génération IA en cours...";

            try
            {
                var prompt = BuildRestitutionPrompt();
                var (ok, jsonRaw, err) = await _llmService.ChatAsync(prompt, new(), maxTokens: 1500);

                if (!ok || string.IsNullOrWhiteSpace(jsonRaw))
                {
                    RestitutionStatusMessage = $"❌ Erreur LLM : {err}";
                    return;
                }

                // Extraction par balises ===SECTION=== : insensible aux caractères spéciaux
                // dans le texte généré (pas de JSON à parser → plus d'erreurs de guillemets).
                static string ExtractSection(string text, string startTag, string endTag)
                {
                    var s = text.IndexOf(startTag, StringComparison.Ordinal);
                    if (s < 0) return "";
                    s += startTag.Length;
                    var e = text.IndexOf(endTag, s, StringComparison.Ordinal);
                    if (e < 0) e = text.Length;
                    return text.Substring(s, e - s).Trim();
                }

                static string ExtractBullets(string section)
                {
                    if (string.IsNullOrWhiteSpace(section))
                        return "Aucun élément identifié lors de cette première rencontre.";
                    var items = section
                        .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Select(l => l.TrimStart('-', '*', '•', ' ').Trim())
                        .Where(l => !string.IsNullOrWhiteSpace(l))
                        .ToList();
                    return items.Count == 0
                        ? "Aucun élément identifié lors de cette première rencontre."
                        : string.Join("\n", items);
                }

                var raw = jsonRaw;

                // Remplir les champs éditables
                var hasBilansTag = raw.Contains("===BILANS===");
                var defisEndTag  = hasBilansTag ? "===BILANS===" : "===FIN===";
                ReviewIntro   = ExtractSection(raw, "===INTRO===",   "===MOTIF===");
                ReviewMotif   = ExtractSection(raw, "===MOTIF===",   "===FORCES===");
                ReviewForces  = ExtractBullets(ExtractSection(raw, "===FORCES===", "===DEFIS==="));
                ReviewDefis   = ExtractBullets(ExtractSection(raw, "===DEFIS===",  defisEndTag));
                ReviewBilansSynthese = hasBilansTag ? ExtractSection(raw, "===BILANS===", "===FIN===") : "";

                // Fallback si le LLM n'a pas respecté les balises
                if (string.IsNullOrWhiteSpace(ReviewIntro) && string.IsNullOrWhiteSpace(ReviewMotif))
                {
                    RestitutionStatusMessage = "❌ Le LLM n'a pas respecté le format attendu. Réessaie.";
                    return;
                }

                // Basculer en mode révision
                IsRestitutionReviewMode = true;
                RestitutionStatusMessage = "✏️ Vérifiez et modifiez si besoin, puis confirmez pour générer le PDF.";

                System.Windows.Application.Current?.Dispatcher.InvokeAsync(
                    System.Windows.Input.CommandManager.InvalidateRequerySuggested);
            }
            catch (Exception ex)
            {
                RestitutionStatusMessage = $"❌ Erreur : {ex.Message}";
            }
            finally
            {
                IsGeneratingRestitution = false;
            }
        }

        // Étape 2 : Confirmer les champs édités → générer le PDF
        private async Task ConfirmRestitutionAsync()
        {
            IsGeneratingRestitution = true;
            RestitutionStatusMessage = "⏳ Génération du PDF...";

            try
            {
                // Template HTML
                var appDir = AppDomain.CurrentDomain.BaseDirectory;
                var templatePath = Path.Combine(appDir, "Resources", "Consultation", "restitution_template.html");
                if (!File.Exists(templatePath))
                {
                    RestitutionStatusMessage = "❌ Template introuvable.";
                    return;
                }
                var template = File.ReadAllText(templatePath, System.Text.Encoding.UTF8);

                // Convertir les champs multi-lignes en <ul>
                string BuildListFromLines(string text)
                {
                    var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    if (lines.Length == 0)
                        return "<p><em>Aucun élément identifié lors de cette première rencontre.</em></p>";
                    return "<ul>" + string.Join("", lines.Select(l =>
                        $"<li>{System.Net.WebUtility.HtmlEncode(l)}</li>")) + "</ul>";
                }

                // Bilans fournis (C#, jamais LLM)
                var bilansFournis = ImportedDocuments.Count == 0
                    ? "<p><em>Aucun document fourni lors de cette consultation.</em></p>"
                    : "<ul>" + string.Join("", ImportedDocuments.Select(d =>
                        $"<li>{System.Net.WebUtility.HtmlEncode(d.FileName)}</li>")) + "</ul>";

                // Synthèse accessible des bilans pour les parents (bloc optionnel, seulement si des bilans ont été fournis)
                var bilansSyntheseHtml = string.IsNullOrWhiteSpace(ReviewBilansSynthese) ? "" : $@"
<div class=""timeline-section"">
  <div class=""timeline-title"">Vos bilans en résumé</div>
  <div class=""timeline-note"">{System.Net.WebUtility.HtmlEncode(ReviewBilansSynthese).Replace("\n", "<br/>")}</div>
</div>";

                // Parcours / suite recommandée + conclusion — dépend du choix explicite du clinicien
                // (jamais laissé à l'appréciation du LLM). Cas par défaut = comportement historique inchangé.
                var precisionSuiviValue = _restitution.TypeSuivi switch
                {
                    TypeSuiviRecommande.AutreSuiviRecommande => _restitution.SuiviAutreLabelsText,
                    TypeSuiviRecommande.OrientationStructureSpecialisee => _restitution.OrientationLabelsText,
                    _ => ""
                };
                var precisionSuiviHtml = System.Net.WebUtility.HtmlEncode(precisionSuiviValue);
                string parcoursSuite;
                string conclusionText;
                switch (_restitution.TypeSuivi)
                {
                    case TypeSuiviRecommande.AucunSuiviNecessaire:
                        parcoursSuite = @"
<div class=""timeline-section"">
  <div class=""timeline-title"">Conclusion de l'évaluation</div>
  <div class=""timeline-note"">Aucun bilan ni suivi pédopsychiatrique n'est nécessaire à ce jour.</div>
</div>";
                        conclusionText = "N'hésitez pas à me recontacter si vous ressentez le besoin d'un nouvel avis.";
                        break;
                    case TypeSuiviRecommande.AutreSuiviRecommande:
                        parcoursSuite = $@"
<div class=""timeline-section"">
  <div class=""timeline-title"">Conclusion de l'évaluation</div>
  <div class=""timeline-note"">Un suivi pédopsychiatrique ne semble pas nécessaire à ce jour. Un accompagnement en {precisionSuiviHtml} est en revanche recommandé.</div>
</div>";
                        conclusionText = "N'hésitez pas à me recontacter si vous ressentez le besoin d'un nouvel avis pédopsychiatrique.";
                        break;
                    case TypeSuiviRecommande.OrientationStructureSpecialisee:
                        parcoursSuite = $@"
<div class=""timeline-section"">
  <div class=""timeline-title"">Conclusion de l'évaluation</div>
  <div class=""timeline-note"">Je vous oriente vers {precisionSuiviHtml} pour la suite de l'accompagnement.</div>
</div>";
                        conclusionText = "N'hésitez pas à me recontacter si besoin.";
                        break;
                    default: // SuiviPedopsychiatrique — comportement historique
                        parcoursSuite = $@"
<div class=""timeline-section"">
  <div class=""timeline-title"">Parcours d'Évaluation</div>
  <div class=""timeline-note"">Le nombre de séances est mentionné à titre purement indicatif et peut être amené à varier selon le rythme et les besoins de l'enfant.</div>
  <div class=""timeline-track"">
    <div class=""timeline-step"">
      <div class=""step-dot"">1</div>
      <div class=""step-name"">Première Rencontre</div>
      <div class=""step-desc"">Entretien initial et pose des bases d'observation.</div>
    </div>
    <div class=""timeline-step"">
      <div class=""step-dot"">2</div>
      <div class=""step-name"">{_restitution.NombreSeances} Séance(s) d'Évaluation</div>
      <div class=""step-desc"">Observations cliniques ludiques complémentaires.</div>
    </div>
    <div class=""timeline-step"">
      <div class=""step-dot"">3</div>
      <div class=""step-name"">Projet de Soin</div>
      <div class=""step-desc"">Bilan partagé et plan de soin personnalisé.</div>
    </div>
  </div>
</div>";
                        conclusionText = "À l'issue de ces étapes d'évaluation, un projet de soin personnalisé adapté sera proposé en fonction des constats.";
                        break;
                }

                // Données fixes C#
                var doctorName    = AppSettings.Load().Medecin;
                var mentionLegale = _restitution.MentionLegale;
                var mentionBlock  = string.IsNullOrWhiteSpace(mentionLegale) ? "" :
                    $"<div class=\"legal\">⚖️ {mentionLegale}</div>";

                // Page Parent'aile (QR site + QR accès personnel) : provisionne automatiquement le
                // token du patient (réutilise le token actif existant s'il y en a déjà un, n'en crée
                // jamais un doublon). Best-effort : une erreur ici (réseau, VPS injoignable...) ne doit
                // jamais empêcher la génération du reste de la restitution.
                var parentailePageHtml = "";
                if (_currentPatient != null)
                {
                    try
                    {
                        var tokenService = new TokenService();
                        var qrService    = new QRCodeService();
                        var (token, _, _) = await tokenService.GetOrCreateTokenAsync(_currentPatient.Id, _currentPatient.NomComplet);

                        var siteQrBase64  = Convert.ToBase64String(qrService.GetQrPngBytes("https://www.parentaile.fr"));
                        var accesQrBase64 = Convert.ToBase64String(qrService.GetQrPngBytes(qrService.GetTokenUrl(token.TokenId)));

                        // Page volontairement explicite, alignée sur la fiche « Générer Token ».
                        // Deux manques de la version précédente :
                        //  • l'identifiant n'était NULLE PART en clair — un parent dont le téléphone
                        //    ne lit pas les QR codes, ou qui préfère son ordinateur, n'avait aucune
                        //    porte d'entrée ;
                        //  • rien n'indiquait ce qui mérite un message, ni ce qui relève du 15.
                        var tokenAffiche = System.Net.WebUtility.HtmlEncode(token.TokenId);

                        parentailePageHtml = $@"
<div class=""parentaile-page"">
  <div class=""parentaile-title"">🦋 Parent'aile</div>
  <div class=""parentaile-subtitle"">Parfois, il suffit d'en parler.</div>
  <p class=""parentaile-intro"">Parent'aile est un espace de soutien entre parents, et un moyen simple de rester en contact avec le cabinet entre deux consultations. Vous pouvez y écrire ou dicter votre message.</p>

  <div class=""parentaile-qr-grid"">
    <div class=""qr-card"">
      <img class=""qr-img"" src=""data:image/png;base64,{siteQrBase64}""/>
      <div class=""qr-caption"">Découvrir Parent'aile<br/><span>www.parentaile.fr</span></div>
    </div>
    <div class=""qr-card"">
      <img class=""qr-img"" src=""data:image/png;base64,{accesQrBase64}""/>
      <div class=""qr-caption"">Votre accès personnel<br/><span>Messagerie avec le cabinet</span></div>
    </div>
  </div>

  <div class=""token-box"">
    <div class=""token-label"">Votre Identifiant Famille</div>
    <div class=""token-value"">{tokenAffiche}</div>
    <div class=""token-hint"">À saisir sur www.parentaile.fr si vous ne pouvez pas scanner le QR code.</div>
  </div>

  <div class=""pa-steps"">
    <h3>Comment créer votre accès</h3>
    <div class=""pa-step""><span class=""pa-num"">1</span><div>Rendez-vous sur <b>www.parentaile.fr</b>, depuis un ordinateur, une tablette ou un téléphone.</div></div>
    <div class=""pa-step""><span class=""pa-num"">2</span><div>Créez votre compte, puis connectez-vous à votre espace personnel.</div></div>
    <div class=""pa-step""><span class=""pa-num"">3</span><div>Ouvrez l'onglet <b>Enfant</b> dans les paramètres.</div></div>
    <div class=""pa-step""><span class=""pa-num"">4</span><div>Cliquez sur <b>Ajouter un enfant</b> et saisissez l'Identifiant Famille ci-dessus.</div></div>
  </div>

  <div class=""pa-priorites"">
    <h3>Ce qui justifie un message</h3>
    <div class=""pa-prio p1""><b>Effet indésirable ou réaction</b> — effet secondaire inhabituel ou réaction à un traitement en cours.</div>
    <div class=""pa-prio p2""><b>Situation préoccupante</b> — changement brutal de comportement, inquiétude majeure.</div>
    <div class=""pa-prio p3""><b>Erreur sur un document</b> — nom, dosage ou date sur une ordonnance, un courrier ou un compte-rendu.</div>
    <div class=""pa-prio p4""><b>Demande administrative ou rendez-vous</b> — attestation, justificatif, report ou annulation.</div>
    <p class=""token-hint"" style=""text-align:center; margin-top:8px;"">Chaque message reçoit une réponse ; le délai dépend de la priorité clinique et de la charge du cabinet.</p>
  </div>

  <div class=""pa-urgence"">En cas d'urgence vitale : composez le 15 ou le 112.</div>
</div>";
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"[Restitution] Erreur génération page Parent'aile : {ex.Message}");
                    }
                }

                var html = template
                    .Replace("{{DOCTOR_NAME}}",    System.Net.WebUtility.HtmlEncode(doctorName))
                    .Replace("{{INTRO}}",          ReviewIntro)
                    .Replace("{{MOTIF}}",          ReviewMotif)
                    .Replace("{{BILANS_FOURNIS}}", bilansFournis)
                    .Replace("{{FORCES}}",         BuildListFromLines(ReviewForces))
                    .Replace("{{DEFIS}}",          BuildListFromLines(ReviewDefis))
                    .Replace("{{BILANS_SYNTHESE}}", bilansSyntheseHtml)
                    .Replace("{{PARCOURS_SUITE}}", parcoursSuite)
                    .Replace("{{CONCLUSION_TEXT}}", conclusionText)
                    .Replace("{{MENTION_LEGALE}}", mentionBlock)
                    .Replace("{{PARENTAILE_PAGE}}", parentailePageHtml);

                if (_currentPatient == null || string.IsNullOrEmpty(_currentPatient.DirectoryPath))
                {
                    RestitutionStatusMessage = "❌ Impossible de sauvegarder : dossier patient introuvable.";
                    return;
                }

                var restitutionsDir = Path.Combine(_currentPatient.DirectoryPath, DateTime.Now.Year.ToString(), "restitutions");
                Directory.CreateDirectory(restitutionsDir);
                
                var stamp    = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                var htmlPath = Path.Combine(restitutionsDir, $"restitution_PremierEntretien_v1_{stamp}.html");
                var pdfPath  = Path.Combine(restitutionsDir, $"restitution_PremierEntretien_v1_{stamp}.pdf");
                var mdPath   = Path.Combine(restitutionsDir, $"restitution_PremierEntretien_v1_{stamp}.md");
                File.WriteAllText(htmlPath, html, System.Text.Encoding.UTF8);

                _restitution.GeneratedHtmlPath = htmlPath;
                OnPropertyChanged(nameof(Restitution));

                var edgeSvc  = new MedCompanion.Services.EdgeHeadlessPdfService();
                var savedPdf = string.Empty;
                if (edgeSvc.IsAvailable)
                {
                    var pdfOk = await edgeSvc.ConvertAsync(htmlPath, pdfPath);
                    if (pdfOk)
                    {
                        savedPdf = pdfPath;
                        _restitution.GeneratedPdfPath = pdfPath;
                        OnPropertyChanged(nameof(Restitution));
                        RestitutionStatusMessage = "✅ PDF sauvegardé dans le dossier patient";
                    }
                    else
                    {
                        RestitutionStatusMessage = "⚠️ Conversion PDF échouée — HTML disponible";
                    }
                }
                else
                {
                    RestitutionStatusMessage = "⚠️ Microsoft Edge introuvable — HTML disponible";
                }

                // Manifest Markdown — écrit après le PDF pour inclure le chemin réel
                var now = DateTime.Now;
                var mdContent = $@"---
type: PremierEntretien
version: 1
statut: Validee
patient: ""{_currentPatient.NomComplet}""
date_creation: ""{now:O}""
date_validation: ""{now:O}""
pdf_path: ""{savedPdf.Replace("\\", "\\\\")}""
---
";
                File.WriteAllText(mdPath, mdContent, System.Text.Encoding.UTF8);

                // Rafraîchir le panel DOCS (dossier bleu) avec le nouveau PDF
                if (!string.IsNullOrEmpty(savedPdf))
                    LoadPatientDocumentsFromDisk();

                // Rafraîchir « Dossiers de Restitution » (Med + dossier bleu) : sans ça, le PDF
                // tout juste sauvegardé n'apparaît qu'au rechargement suivant du patient.
                if (_currentPatient != null && !string.IsNullOrEmpty(savedPdf))
                    await RestitutionsHub.LoadForPatientAsync(_currentPatient);

                // Notifier MainWindow (enregistrement optionnel dans l'index Documents du panel IA)
                if (_currentPatient != null && !string.IsNullOrEmpty(savedPdf))
                    RestitutionPdfSavedToPatient?.Invoke(this, savedPdf);

                System.Windows.Application.Current?.Dispatcher.InvokeAsync(
                    System.Windows.Input.CommandManager.InvalidateRequerySuggested);
            }
            catch (Exception ex)
            {
                RestitutionStatusMessage = $"❌ Erreur : {ex.Message}";
            }
            finally
            {
                IsGeneratingRestitution = false;
            }
        }

        /// <summary>
        /// Bouton « Terminer » — n'apparaît qu'une fois le PDF de restitution sauvegardé
        /// (<c>_restitution.GeneratedPdfPath</c> renseigné). Referme explicitement le fil de la
        /// 1ère consultation et revient à la frise, maintenant que la Synthèse et la Restitution
        /// n'y renvoient plus automatiquement (l'utilisateur enchaîne librement entre les étapes ;
        /// c'est lui qui décide quand c'est fini).
        /// </summary>
        /// <summary>
        /// « Terminer » de la frise, disponible à toute étape (demandé le 28/09/2026) : le médecin
        /// peut finir la séance même si tout n'est pas rempli. Règle : terminer ne perd JAMAIS
        /// rien.
        ///  • Note d'interrogatoire pas encore enregistrée → la consultation ne peut pas être
        ///    close ; elle reste EN COURS dans son brouillon, et « 1ère consultation » sur la frise
        ///    propose ensuite de la poursuivre.
        ///  • Option A : Boîte de dialogue permettant de choisir entre Suspendre (Garder en cours)
        ///    et Clôturer définitivement la séance.
        /// </summary>
        private async Task TerminerSeancePremiereAsync()
        {
            var dir = _currentPatient?.DirectoryPath;
            if (string.IsNullOrEmpty(dir)) return;

            // 1. Mise à l'abri immédiate dans le brouillon avant tout
            _draftSaveCts?.Cancel();
            _draftSvc.Save(dir, BuildDraft());

            // 2. Déterminer les étapes manquantes
            var manquants = GetEtapesManquantesPremiere();

            // 3. Ouvrir le dialogue de décision (Option A)
            var dlg = new MedCompanion.Dialogs.TerminerPremiereSeanceDialog(
                _currentPatient?.NomComplet ?? "",
                manquants)
            {
                Owner = System.Windows.Application.Current?.MainWindow
            };

            var res = dlg.ShowDialog();
            if (res != true || dlg.ActionChoisie == MedCompanion.Dialogs.TerminerPremiereAction.Annuler)
            {
                return; // Rester sur l'écran
            }

            if (dlg.ActionChoisie == MedCompanion.Dialogs.TerminerPremiereAction.Suspendre)
            {
                // Suspendre la séance : sauvegarder la note en mode non clôturé (en cours)
                if (!string.IsNullOrWhiteSpace(NoteContent) || !string.IsNullOrWhiteSpace(ObservationsNarrative) || InterrogatoireBlocks.Any(b => !string.IsNullOrWhiteSpace(b.FreeText)))
                {
                    await WritePremiereConsultationFileAsync(isCloturee: false);
                }
                // Quitter sans supprimer le brouillon -> statut reste En cours sur la frise
                QuitterSeancePremiere(supprimerBrouillon: false);
            }
            else if (dlg.ActionChoisie == MedCompanion.Dialogs.TerminerPremiereAction.Cloturer)
            {
                // Clôturer définitivement la 1ère consultation
                await WritePremiereConsultationFileAsync(isCloturee: true);
                // Quitter en supprimant le brouillon temporaire -> statut devient Clôturée sur la frise
                QuitterSeancePremiere(supprimerBrouillon: true);
            }
        }

        private List<string> GetEtapesManquantesPremiere()
        {
            var manquants = new List<string>();
            var dir = _currentPatient?.DirectoryPath;

            // 1. Interrogatoire
            bool interrogatoireFait = _noteSaved || !string.IsNullOrWhiteSpace(NoteContent) || InterrogatoireBlocks.Any(b => !string.IsNullOrWhiteSpace(b.FreeText));
            if (!interrogatoireFait)
                manquants.Add("Interrogatoire (note clinique non rédigée)");

            // 2. Observations cliniques
            bool observationsFaites = _observationsNoteSaved || !string.IsNullOrWhiteSpace(ObservationsNarrative) || (_clinicalObservations?.Cards.Any(c => c.OptionItems.Any(o => o.IsSelected) || !string.IsNullOrWhiteSpace(c.FreeText)) ?? false);
            if (!observationsFaites)
                manquants.Add("Observations cliniques (non renseignées)");

            // 3. Synthèse initiale
            bool syntheseFaite = !string.IsNullOrWhiteSpace(SynthesisContent) || (!string.IsNullOrEmpty(dir) && File.Exists(Path.Combine(dir, "synthese", "synthese.md")));
            if (!syntheseFaite)
                manquants.Add("Synthèse Initiale (non rédigée / non sauvegardée)");

            // 4. Restitution aux parents
            bool restitutionFaite = !string.IsNullOrEmpty(_restitution.GeneratedPdfPath);
            if (!restitutionFaite && !string.IsNullOrEmpty(dir))
            {
                try
                {
                    var restDir = Path.Combine(dir, DateTime.Now.Year.ToString(), "restitutions");
                    if (Directory.Exists(restDir) && Directory.GetFiles(restDir, "*.pdf").Length > 0)
                        restitutionFaite = true;
                }
                catch { }
            }
            if (!restitutionFaite)
                manquants.Add("Restitution aux parents (PDF non généré)");

            return manquants;
        }

        private void FinishPremiereConsultation() => QuitterSeancePremiere(supprimerBrouillon: true);

        private void QuitterSeancePremiere(bool supprimerBrouillon)
        {
            _draftSaveCts?.Cancel();
            ConsultationType = ConsultationType.Normal;
            IsEditingConsultation = false;
            ResetWorkspaceModes();

            NoteContent = "";
            ManualNotes = "";
            ObservationsNarrative = "";
            TranscriptionInput = "";
            InterrogatoireBlocks.Clear();
            _premiereConsultationFilePath = null;
            _noteSaved = false;
            _observationsNoteSaved = false;
            if (supprimerBrouillon) _draftSvc.Delete(_currentPatient?.DirectoryPath);

            RefreshFriseStages();
        }

        private string BuildRestitutionPrompt()
        {
            var patient     = CurrentPatient;
            var prenom      = patient?.Prenom ?? "";
            var patientName = $"{prenom} {patient?.Nom}".Trim();
            var dateStr     = DateTime.Now.ToString("dd/MM/yyyy");

            // Ton et salutation selon l'accompagnant
            var accomp = _restitution.NomAccompagnant?.Trim() ?? "";
            var tonInstruction = _restitution.TypeAccompagnant switch
            {
                TypeAccompagnant.LesDeuParents =>
                    $"Salutation : \"Chers parents,\" — ton chaleureux et bienveillant, adressez-vous directement aux parents.",
                TypeAccompagnant.MereSeule =>
                    $"Salutation : \"Chère maman,\" — ton chaleureux, adressez-vous directement à la mère.",
                TypeAccompagnant.PereSeul =>
                    $"Salutation : \"Cher papa,\" — ton chaleureux, adressez-vous directement au père.",
                TypeAccompagnant.GrandParents =>
                    $"Salutation : \"Chers grands-parents,\" — ton chaleureux mais légèrement formel. " +
                    (string.IsNullOrWhiteSpace(accomp) ? "" : $"Accompagnant présent : {accomp}."),
                TypeAccompagnant.Educateur =>
                    $"Salutation formelle : \"Vous avez accompagné {prenom} lors de cette consultation.\" " +
                    $"— vouvoiement strict, ton institutionnel et respectueux. " +
                    (string.IsNullOrWhiteSpace(accomp) ? "" : $"Accompagnant : {accomp}."),
                TypeAccompagnant.Autre =>
                    $"Salutation formelle : \"Vous avez accompagné {prenom} lors de cette consultation.\" " +
                    $"— vouvoiement strict, ton institutionnel. " +
                    (string.IsNullOrWhiteSpace(accomp) ? "" : $"Accompagnant : {accomp}."),
                _ =>
                    "Salutation : \"Chers parents,\" — ton chaleureux."
            };

            var precisionSuivi = _restitution.TypeSuivi switch
            {
                TypeSuiviRecommande.AutreSuiviRecommande => _restitution.SuiviAutreLabelsText,
                TypeSuiviRecommande.OrientationStructureSpecialisee => _restitution.OrientationLabelsText,
                _ => ""
            };
            var suiviInstruction = _restitution.TypeSuivi switch
            {
                TypeSuiviRecommande.AucunSuiviNecessaire =>
                    "IMPORTANT : aucun suivi ni bilan pédopsychiatrique n'est prévu à l'issue de cette évaluation. " +
                    "Ne mentionne AUCUNE poursuite de séances ni prochain rendez-vous dans l'intro ou le motif.",
                TypeSuiviRecommande.AutreSuiviRecommande =>
                    $"IMPORTANT : aucun suivi pédopsychiatrique n'est prévu. Un accompagnement en {(string.IsNullOrWhiteSpace(precisionSuivi) ? "un autre domaine" : precisionSuivi)} est recommandé à la place. " +
                    "Ne mentionne AUCUNE poursuite de séances pédopsychiatriques dans l'intro ou le motif.",
                TypeSuiviRecommande.OrientationStructureSpecialisee =>
                    $"IMPORTANT : le suivi va être orienté vers {(string.IsNullOrWhiteSpace(precisionSuivi) ? "une structure spécialisée" : precisionSuivi)}, pas de poursuite en cabinet. " +
                    "Ne mentionne AUCUNE poursuite de séances pédopsychiatriques dans l'intro ou le motif.",
                _ => ""
            };

            var donnees = new System.Text.StringBuilder();

            // Deux sources possibles : la consultation active en cours de saisie (InterrogatoireBlocks,
            // _synthesisContent...), ou une 1ère consultation déjà clôturée rouverte en lecture seule
            // (PastInterrogatoireBlocks, PastSynthesisContent...) via le bouton "Restitution 1er entretien"
            // de l'écran "Mode Lecture Seule". On préfère la source active si elle est renseignée.
            var interrogatoireRempli = InterrogatoireBlocks
                .Where(b => !string.IsNullOrWhiteSpace(b.FreeText))
                .Select(b => (b.Title, b.FreeText))
                .ToList();
            if (interrogatoireRempli.Count == 0)
                interrogatoireRempli = PastInterrogatoireBlocks
                    .Where(b => !string.IsNullOrWhiteSpace(b.FreeText))
                    .Select(b => (b.Title, b.FreeText))
                    .ToList();
            if (interrogatoireRempli.Count > 0)
            {
                donnees.AppendLine("=== INTERROGATOIRE ===");
                foreach (var block in interrogatoireRempli)
                    donnees.AppendLine($"[{block.Title}] {block.FreeText}");
            }

            var observationsNarrative = !string.IsNullOrWhiteSpace(_clinicalObservations.GeneratedClinicalNarrative)
                ? _clinicalObservations.GeneratedClinicalNarrative
                : PastObservationsNarrative;
            if (!string.IsNullOrWhiteSpace(observationsNarrative))
            {
                donnees.AppendLine("=== OBSERVATIONS CLINIQUES ===");
                donnees.AppendLine(observationsNarrative);
            }

            var syntheseSource = !string.IsNullOrWhiteSpace(_synthesisContent) ? _synthesisContent : PastSynthesisContent;
            if (!string.IsNullOrWhiteSpace(syntheseSource))
            {
                donnees.AppendLine("=== SYNTHÈSE ===");
                donnees.AppendLine(syntheseSource);
            }
            foreach (var d in ImportedDocuments.Where(d => !string.IsNullOrWhiteSpace(d.DocumentSynthesis)))
            {
                donnees.AppendLine($"=== BILAN FOURNI : {d.FileName} ===");
                donnees.AppendLine(d.DocumentSynthesis);
            }
            if (!string.IsNullOrWhiteSpace(_restitution.NotesLibres))
            {
                donnees.AppendLine("=== NOTES CLINICIEN ===");
                donnees.AppendLine(_restitution.NotesLibres);
            }

            var hasDonnees = donnees.Length > 0;
            var hasBilans  = ImportedDocuments.Any(d => !string.IsNullOrWhiteSpace(d.DocumentSynthesis));

            var bilansInstruction = hasBilans
                ? "- BILANS : rédige une synthèse accessible (5-8 lignes) de ce que disent ensemble les bilans fournis " +
                  "(sans jargon technique, sans réciter chaque bilan séparément), puis une conclusion simple d'1-2 phrases pour les parents. "
                : "";
            var bilansSection = hasBilans
                ? "===BILANS===\n[Synthèse accessible des bilans fournis + conclusion simple pour les parents]\n"
                : "";

            return $@"Tu es un pédopsychiatre. Rédige le document de restitution pour {patientName} (consultation du {dateStr}).

TON ET SALUTATION : {tonInstruction}

{(string.IsNullOrEmpty(suiviInstruction) ? "" : suiviInstruction + "\n")}
{(hasDonnees ? $"DONNÉES CLINIQUES :\n{donnees}" : "AUCUNE DONNÉE CLINIQUE DISPONIBLE.")}

RÈGLES ABSOLUES :
- Aucun diagnostic, étiquette pathologique ou terme médical incompréhensible.
- Si les données sont insuffisantes : écris exactement ""Aucun élément identifié lors de cette première rencontre."" — ne jamais inventer.
- FORCES et DEFIS : 2 à 3 éléments maximum, phrases courtes (débuter chaque élément par un tiret -).
- L'intro cite la date {dateStr} et respecte strictement le ton indiqué.
{bilansInstruction}

RETOURNE UNIQUEMENT ce texte structuré (copie exactement les balises ===) :
===INTRO===
[Salutation adaptée + 2 phrases — contexte du {dateStr} et objectif bienveillant]
===MOTIF===
[Résumé du motif en 2-3 lignes accessibles]
===FORCES===
- [Point fort 1]
- [Point fort 2]
===DEFIS===
- [Défi 1]
- [Défi 2]
{bilansSection}===FIN===";
        }

        private void OpenRestitutionFile()
        {
            var path = _restitution.GeneratedPdfPath ?? _restitution.GeneratedHtmlPath;
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                RestitutionStatusMessage = "❌ Aucun fichier généré.";
                return;
            }
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = path,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                RestitutionStatusMessage = $"❌ Impossible d'ouvrir : {ex.Message}";
            }
        }

        #endregion

        #region Consultation de Suivi V0

        private ConsultationSuivi _suivi = new();

        // Dictionnaire de brouillons de Suivi par patient (en mémoire seulement, perdu à la fermeture de l'app)
        // Clé = NomComplet du patient. Permet de garder un brouillon par patient quand on navigue ailleurs.
        private readonly Dictionary<string, ConsultationSuivi> _suiviDraftsByPatient = new();

        /// <summary>
        /// Stash le Suivi en cours pour le patient passé en paramètre dans le dictionnaire de brouillons,
        /// SI il a du contenu. Sinon retire l'entrée du dictionnaire.
        /// Auto-pause Whisper si en cours d'enregistrement.
        /// </summary>
        private void StashCurrentSuiviDraftFor(string? patientKey)
        {
            if (string.IsNullOrEmpty(patientKey)) return;

            // Auto-pause si recording (fire-and-forget pour éviter tout risque de deadlock UI)
            if (IsRecording && _whisperService != null)
            {
                _ = _whisperService.StopAsync();
                IsRecording = false;
            }

            if (HasSuiviInProgress)
                _suiviDraftsByPatient[patientKey] = _suivi;
            else
                _suiviDraftsByPatient.Remove(patientKey);
        }

        /// <summary>
        /// Restaure le brouillon de Suivi du patient passé en paramètre, ou crée une instance vierge.
        /// </summary>
        private void RestoreSuiviDraftFor(string? patientKey)
        {
            if (!string.IsNullOrEmpty(patientKey) && _suiviDraftsByPatient.TryGetValue(patientKey, out var draft))
                Suivi = draft;
            else
                Suivi = new ConsultationSuivi();
        }

        public ConsultationSuivi Suivi
        {
            get => _suivi;
            set
            {
                value ??= new ConsultationSuivi();
                if (_suivi != null) _suivi.PropertyChanged -= OnSuiviInnerPropertyChanged;
#pragma warning disable CS8601
                if (SetProperty(ref _suivi, value!))
#pragma warning restore CS8601
                {
                    if (_suivi != null) _suivi.PropertyChanged += OnSuiviInnerPropertyChanged;
                    OnPropertyChanged(nameof(HasSuiviInProgress));
                }
            }
        }

        private void OnSuiviInnerPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            // Toute modification interne (case cochée, transcription, extraction) → réévaluer HasSuiviInProgress
            OnPropertyChanged(nameof(HasSuiviInProgress));
            System.Windows.Application.Current?.Dispatcher.InvokeAsync(
                System.Windows.Input.CommandManager.InvalidateRequerySuggested);
        }

        private bool _isExtractingSuivi;
        public bool IsExtractingSuivi
        {
            get => _isExtractingSuivi;
            set => SetProperty(ref _isExtractingSuivi, value);
        }

        private string _suiviStatusMessage = "";
        public string SuiviStatusMessage
        {
            get => _suiviStatusMessage;
            set => SetProperty(ref _suiviStatusMessage, value);
        }

        /// <summary>
        /// Construit la note finale à partir des cases cochées + extraction IA.
        /// Si RAS : la note se limite à "RAS, va bien" (autres cases et transcription ignorées).
        /// </summary>
        private string BuildSuiviNote()
        {
            var dateStr = ConsultationDate.ToString("dd/MM/yyyy");
            var sb = new System.Text.StringBuilder();
            sb.AppendLine($"# Consultation de suivi — {dateStr}");
            sb.AppendLine();

            if (Suivi.RAS)
            {
                sb.AppendLine("- RAS, va bien.");
                return sb.ToString().TrimEnd();
            }

            // Cases cochées en puces
            if (Suivi.Renouvellement)       sb.AppendLine("- Renouvellement du traitement.");
            if (Suivi.PasEffetsSecondaires) sb.AppendLine("- Pas d'effets secondaires signalés.");
            if (Suivi.AdhesionOk)           sb.AppendLine("- Adhésion thérapeutique satisfaisante.");
            if (Suivi.EvolutionScolaire)    sb.AppendLine("- Évolution scolaire favorable.");
            if (Suivi.SommeilCorrect)       sb.AppendLine("- Sommeil correct.");
            if (Suivi.ARevoir)              sb.AppendLine("- À revoir dans 1 mois.");

            // Extraction IA en bonus
            if (!string.IsNullOrWhiteSpace(Suivi.AIExtraction))
            {
                sb.AppendLine();
                sb.AppendLine(Suivi.AIExtraction.Trim());
            }

            // Même rendu qu'en 1ère consultation : une section unique en fin de note, pour qu'une
            // relecture avant le rendez-vous suivant retrouve les phrases d'un coup d'œil.
            sb.AppendLine();
            InterrogatoireExtractorService.AppendVerbatimSection(sb, Suivi.Verbatim);

            return sb.ToString().TrimEnd();
        }

        /// <summary>
        /// Extrait la transcription brute actuelle en puces cliniques compactes.
        /// Append le résultat à Suivi.AIExtraction (cumulatif sur plusieurs pauses).
        /// Vide Suivi.Transcription en cas de succès pour la prochaine dictée.
        /// </summary>
        private async Task ExtractSuiviAsync()
        {
            if (_llmService == null) return;
            if (string.IsNullOrWhiteSpace(Suivi.Transcription))
            {
                SuiviStatusMessage = "❌ Aucune transcription à analyser.";
                return;
            }

            IsExtractingSuivi = true;

            await PreparerModeleAsync("suivi_extraction", s => SuiviStatusMessage = s);

            SuiviStatusMessage = "⏳ Extraction IA en cours...";

            try
            {
                // Le prompt vit dans Resources/Consultation/prompt_suivi.txt et non plus en dur ici :
                // c'est le réglage qui demande le plus d'itérations cliniques, et le garder dans le
                // code imposait une recompilation à chaque essai.
                var promptPath = Path.Combine(
                    AppDomain.CurrentDomain.BaseDirectory,
                    "Resources", "Consultation", "prompt_suivi.txt");

                string template;
                try { template = File.ReadAllText(promptPath, Encoding.UTF8); }
                catch
                {
                    SuiviStatusMessage = "❌ prompt_suivi.txt introuvable — extraction impossible.";
                    return;
                }

                var prompt = template.Replace("{SEGMENT}", Suivi.Transcription);

                // Deux tableaux indépendants : les puces filtrent sur la portée clinique, le verbatim
                // sur l'affect. Les mêler ferait perdre les phrases sans intérêt symptomatique, qui
                // sont précisément celles qu'on veut garder ici.
                const string schema = """
                {
                  "type": "object",
                  "properties": {
                    "puces": { "type": "array", "maxItems": 5, "items": { "type": "string" } },
                    "verbatim": {
                      "type": "array",
                      "maxItems": 3,
                      "items": {
                        "type": "object",
                        "properties": {
                          "locuteur": { "type": "string", "enum": ["enfant", "mère", "père", "autre"] },
                          "citation": { "type": "string" }
                        },
                        "required": ["locuteur", "citation"],
                        "additionalProperties": false
                      }
                    }
                  },
                  "required": ["puces", "verbatim"],
                  "additionalProperties": false
                }
                """;

                string raw;
                string? err;

                // Chemin contraint quand le moteur le permet : il garantit le JSON et coupe la
                // réflexion du modèle. Sans cette coupure, Gemma remplit `reasoning_content` et
                // renvoie un contenu VIDE — c'est l'origine des « réponses vides » constatées ici.
                if (_llmService is MedCompanion.Services.LLM.IStructuredOutputService structured
                    && structured.SupportsStructuredOutput)
                {
                    var r = await structured.GenerateJsonAsync(prompt, "extraction_suivi", schema, 900);
                    if (!r.success)
                    {
                        SuiviStatusMessage = $"❌ Erreur LLM : {r.error} (transcription conservée)";
                        return;
                    }
                    raw = r.result;
                    err = null;
                }
                else
                {
                    var r = await _llmService.ChatAsync(prompt, new(), maxTokens: 900);
                    if (!r.success || string.IsNullOrWhiteSpace(r.result))
                    {
                        err = !string.IsNullOrWhiteSpace(r.error) ? r.error : "réponse vide — réessayez";
                        SuiviStatusMessage = $"❌ Erreur LLM : {err} (transcription conservée)";
                        return;
                    }
                    raw = r.result;
                }

                SuiviExtraction? extraction;
                try
                {
                    var start = raw.IndexOf('{');
                    var end   = raw.LastIndexOf('}');
                    if (start < 0 || end < start) throw new InvalidOperationException("aucun objet JSON dans la réponse");
                    extraction = System.Text.Json.JsonSerializer.Deserialize<SuiviExtraction>(
                        raw[start..(end + 1)],
                        new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                }
                catch (Exception jx)
                {
                    SuiviStatusMessage = $"❌ Réponse illisible : {jx.Message} (transcription conservée)";
                    return;
                }

                if (extraction == null)
                {
                    SuiviStatusMessage = "❌ Réponse vide (transcription conservée)";
                    return;
                }

                var newBullets = string.Join("\n", extraction.Puces
                    .Where(p => !string.IsNullOrWhiteSpace(p))
                    .Select(p => "- " + p.Trim().TrimStart('-', ' ')));

                // Cumul sans doublon : une dictée découpée en plusieurs pauses peut faire revenir la
                // même phrase dans deux segments consécutifs.
                var nouvellesCitations = 0;
                foreach (var q in extraction.Verbatim)
                {
                    if (string.IsNullOrWhiteSpace(q.Citation)) continue;
                    if (Suivi.Verbatim.Any(v => string.Equals(v.Citation.Trim(), q.Citation.Trim(),
                                                              StringComparison.OrdinalIgnoreCase))) continue;
                    Suivi.Verbatim.Add(q);
                    nouvellesCitations++;
                }

                // RAS seulement si RIEN sur AUCUN des deux axes : un segment peut n'apporter aucune
                // puce clinique tout en contenant une phrase qui compte.
                if (string.IsNullOrWhiteSpace(newBullets) && nouvellesCitations == 0)
                {
                    Suivi.Transcription = "";
                    SuiviStatusMessage = "✅ Segment sans élément clinique (RAS).";
                    return;
                }

                if (!string.IsNullOrWhiteSpace(newBullets))
                {
                    if (string.IsNullOrWhiteSpace(Suivi.AIExtraction))
                        Suivi.AIExtraction = newBullets;
                    else
                        Suivi.AIExtraction = Suivi.AIExtraction.TrimEnd() + "\n" + newBullets;
                }

                // Vider la transcription brute — la valeur est maintenant dans les puces
                Suivi.Transcription = "";
                SuiviStatusMessage = nouvellesCitations > 0
                    ? $"✅ Segment extrait, {nouvellesCitations} phrase(s) gardée(s)."
                    : "✅ Segment extrait, puces cumulées.";
            }
            catch (Exception ex)
            {
                SuiviStatusMessage = $"❌ Erreur : {ex.Message} (transcription conservée)";
            }
            finally
            {
                IsExtractingSuivi = false;
            }
        }

        private async Task SaveSuiviNoteAsync()
        {
            if (_currentPatient == null || string.IsNullOrEmpty(_currentPatient.DirectoryPath))
            {
                SuiviStatusMessage = "❌ Patient non disponible.";
                return;
            }

            try
            {
                var notesDir = Path.Combine(_currentPatient.DirectoryPath, ConsultationDate.Year.ToString(), "notes");
                Directory.CreateDirectory(notesDir);

                var stamp    = ConsultationDate.ToString("yyyy-MM-dd_HHmm");
                var filePath = Path.Combine(notesDir, $"{stamp}_suivi.md");

                var noteContent = $@"---
patient: ""{_currentPatient.NomComplet}""
date: ""{ConsultationDate:yyyy-MM-ddTHH:mm}""
type: ""consultation-suivi""
source: ""MedCompanion""
---

{BuildSuiviNote()}
";

                File.WriteAllText(filePath, noteContent, System.Text.Encoding.UTF8);
                SuiviStatusMessage = $"✅ Note sauvegardée : {Path.GetFileName(filePath)}";

                // Rafraîchir le dossier patient (et la Carte si visible) immédiatement
                await RefreshConsultationNotesAsync();
                if (IsCarteVisible) await RafraichirCarteAsync();

                // Sortir du mode édition et retourner au hub
                IsEditingConsultation = false;
                ConsultationType = ConsultationType.Normal;
                Suivi.Reset();  // nettoyage après finalisation
                OnPropertyChanged(nameof(HasSuiviInProgress));
                RaiseNoteSavedToPatient();
                TriggerUrgenceAnalysis(filePath, noteContent, "consultation-suivi");
            }
            catch (Exception ex)
            {
                SuiviStatusMessage = $"❌ Erreur sauvegarde : {ex.Message}";
            }
        }

        /// <summary>
        /// True dès qu'une consultation de suivi a du contenu non sauvegardé
        /// (case cochée, transcription brute en cours, ou puces déjà extraites).
        /// Utilisé pour afficher une carte "Reprendre" sur le hub.
        /// </summary>
        public bool HasSuiviInProgress =>
            Suivi.RAS || Suivi.Renouvellement || Suivi.PasEffetsSecondaires ||
            Suivi.AdhesionOk || Suivi.EvolutionScolaire || Suivi.SommeilCorrect ||
            Suivi.ARevoir ||
            !string.IsNullOrWhiteSpace(Suivi.Transcription) ||
            !string.IsNullOrWhiteSpace(Suivi.AIExtraction);

        /// <summary>
        /// Reprend la consultation de suivi en cours sans réinitialiser son contenu.
        /// </summary>
        private void ResumeSuivi()
        {
            ResetWorkspaceModes();
            ConsultationType = ConsultationType.Suivi;
            IsEditingConsultation = true;
            SuiviStatusMessage = "▶ Reprise de la consultation en cours.";
        }

        /// <summary>
        /// Injecte une proposition de note de suivi rédigée par Sam (Qwen 4) dans l'éditeur
        /// Consultation de suivi SANS écraser ce que le médecin a déjà coché ou saisi.
        /// </summary>
        public void InjecterPropositionSamDansSuivi(
            System.Collections.Generic.IReadOnlyList<string> puces,
            System.Collections.Generic.IReadOnlyList<(string locuteur, string citation)> verbatim,
            string fallbackTexte)
        {
            ResetWorkspaceModes();
            ConsultationType = ConsultationType.Suivi;
            IsEditingConsultation = true;

            var nouvellesPuces = puces
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Select(p => "- " + p.Trim().TrimStart('-', '•', ' '))
                .ToList();

            string blocPuces = nouvellesPuces.Count > 0
                ? string.Join("\n", nouvellesPuces)
                : (fallbackTexte ?? "").Trim();

            if (!string.IsNullOrWhiteSpace(blocPuces))
            {
                if (string.IsNullOrWhiteSpace(Suivi.AIExtraction))
                    Suivi.AIExtraction = blocPuces;
                else
                    Suivi.AIExtraction = Suivi.AIExtraction.TrimEnd() + "\n" + blocPuces;
            }

            foreach (var (locuteur, citation) in verbatim)
            {
                if (string.IsNullOrWhiteSpace(citation)) continue;
                if (Suivi.Verbatim.Any(v => string.Equals(v.Citation.Trim(), citation.Trim(), StringComparison.OrdinalIgnoreCase)))
                    continue;
                Suivi.Verbatim.Add(new VerbatimQuote
                {
                    Locuteur = string.IsNullOrWhiteSpace(locuteur) ? "autre" : locuteur,
                    Citation = citation.Trim()
                });
            }

            SuiviStatusMessage = "🩺 Proposition de Sam importée — relisez, ajustez si besoin puis sauvegardez.";
            OnPropertyChanged(nameof(HasSuiviInProgress));
        }

        /// <summary>
        /// Abandonne le brouillon de suivi en cours (perd les puces et cases).
        /// </summary>
        private void DiscardSuivi()
        {
            var r = System.Windows.MessageBox.Show(
                "Abandonner la consultation de suivi en cours ?\n\nToutes les puces extraites et les cases cochées seront perdues.",
                "Abandonner",
                System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Warning);
            if (r != System.Windows.MessageBoxResult.Yes) return;

            Suivi.Reset();
            SuiviStatusMessage = "";
            OnPropertyChanged(nameof(HasSuiviInProgress));
            System.Windows.Application.Current?.Dispatcher.InvokeAsync(
                System.Windows.Input.CommandManager.InvalidateRequerySuggested);
        }

        #endregion

        #region Commands

        public ICommand SwitchToFocusTravailCommand { get; }
        public ICommand SwitchToConsultationCommand { get; }
        public ICommand SwitchToFocusMedCommand { get; }
        public ICommand SwitchToDossierCommand { get; }

        public ICommand SetMedSilencieuxCommand { get; }
        public ICommand SetMedSuggestionsCommand { get; }
        public ICommand SetMedChecklistCommand { get; }
        public ICommand ToggleMedVoiceCommand { get; }
        public ICommand ToggleMedExpandedCommand { get; }
        public ICommand ToggleMedEcouteAmbianceCommand { get; }
        public ICommand ExecuteCockpitActionCommand { get; }
        public ICommand SendCockpitMessageCommand { get; }
        public ICommand ClearCockpitMessagesCommand { get; }

        public ICommand SelectDossierTabCommand { get; }

        public ICommand SaveNoteCommand { get; }

        public ICommand ExtractInterrogatoireCommand { get; }
        public ICommand SaveInterrogatoireNoteCommand { get; }
        public ICommand AddFinalNoteSectionCommand { get; }   // param : ConsultationBlockViewModel
        public ICommand ReformulateAllCommand { get; }        // reformule toutes les sections
        public ICommand BackToSaisieCommand { get; }
        public ICommand SwitchWhisperModelCommand { get; private set; }
        public ICommand StartRecordingCommand { get; }
        public ICommand StopRecordingCommand { get; }

        // Hub de consultations (frise + bouton +)
        public ICommand NewConsultationCommand { get; }       // param : "premiere" | "suivi"
        public ICommand TerminerSeancePremiereCommand { get; }
        public ICommand CommencerPremiereCommand { get; }
        public ICommand PoursuivrePremiereCommand { get; }
        public ICommand RecommencerPremiereCommand { get; }
        public ICommand OpenCardCommand { get; }              // param : ConsultationCardViewModel
        public ICommand DeleteConsultationCardCommand { get; } // param : ConsultationCardViewModel
        public ICommand ClosePastConsultationCommand { get; }
        public ICommand DeleteSelectedPastConsultationCommand { get; }
        public ICommand ViewPastPremiereStepCommand { get; }
        public ICommand DebuterSeanceAutomatiqueCommand { get; }
        public ICommand BasculerVersNoteLibreCommand { get; }
        public ICommand RetourAccueilSeanceCommand { get; }

        /// <summary>Refait proposer les axes et qualificatifs par le modèle. Efface les choix.</summary>
        public ICommand RegeneratePastSuggestionsCommand { get; private set; } = null!;

        /// <summary>Réécrit la rédaction clinique à partir des cartes, puis enregistre.</summary>
        public ICommand SavePastNarrativeCommand { get; private set; } = null!;

        /// <summary>Refait la synthèse initiale à partir de l'interrogatoire et des observations.</summary>
        public ICommand RegeneratePastSynthesisCommand { get; private set; } = null!;

        /// <summary>Enregistre la synthèse relue, régénérée ou retouchée à la main.</summary>
        public ICommand SavePastSynthesisCommand { get; private set; } = null!;
        public ICommand ClosePastPremiereConsultationCommand { get; }
        public ICommand EditPastPremiereCommand { get; private set; } = null!;
        public ICommand SavePastPremiereCommand { get; private set; } = null!;
        public ICommand CancelPastPremiereEditCommand { get; private set; } = null!;
        public ICommand ReopenPastPremiereConsultationCommand { get; private set; } = null!;
        public ICommand OpenPastRestitutionPdfCommand { get; private set; } = null!;
        public ICommand RegeneratePastRestitutionCommand { get; private set; } = null!;
        public ICommand ConfirmPastRestitutionCommand { get; private set; } = null!;
        public ICommand OpenPastFormulaireCommand { get; private set; } = null!;
        public ICommand PrintQuestionnaireCartographieCommand { get; private set; } = null!;
        public ICommand PrintQuestionnaireEnvCommand { get; private set; } = null!;
        public ICommand CloseCartoEnvCommand { get; private set; } = null!;
        public ICommand OpenOrientationCommand { get; private set; } = null!;
        public ICommand CloseOrientationCommand { get; private set; } = null!;
        public ICommand SuggererOrientationCommand { get; private set; } = null!;
        public ICommand EnregistrerOrientationCommand { get; private set; } = null!;
        public ICommand OpenEvaluationCibleeCommand { get; private set; } = null!;
        public ICommand CloseEvaluationCibleeCommand { get; private set; } = null!;
        public ICommand SuggererAxesCiblesCommand { get; private set; } = null!;
        public ICommand EnregistrerEvaluationCibleeCommand { get; private set; } = null!;
        public ICommand OpenCartoEnvMedecinCommand { get; private set; } = null!;
        public ICommand CloseCartoEnvMedecinCommand { get; private set; } = null!;
        public ICommand EnregistrerCotationEnvCommand { get; private set; } = null!;
        public ICommand OpenSyntheseSeance3Command { get; private set; } = null!;
        public ICommand CloseSyntheseSeance3Command { get; private set; } = null!;
        public ICommand RedigerSyntheseSeance3Command { get; private set; } = null!;
        public ICommand EnregistrerSyntheseSeance3Command { get; private set; } = null!;
        public ICommand TerminerSeanceEnvCommand { get; private set; } = null!;
        public ICommand SetCartoEnvStepCommand { get; private set; } = null!;
        public ICommand ReopenSeanceEnvCommand { get; private set; } = null!;
        public ICommand SetCartographieStepCommand { get; private set; } = null!;
        public ICommand ReopenCartographieCommand { get; private set; } = null!;
        public ICommand CloseCartographieCommand { get; private set; } = null!;
        public ICommand OpenProfilsObservesCommand { get; private set; } = null!;
        public ICommand CloseProfilsObservesCommand { get; private set; } = null!;
        public ICommand SaveProfilsObservesCommand { get; private set; } = null!;
        public ICommand DeleteCartographieV2Command { get; private set; } = null!;  // param : CartographieV2CardViewModel
        public ICommand CloturerSeanceCartoCommand { get; private set; } = null!;
        public ICommand OpenSyntheseCartoCommand { get; private set; } = null!;
        public ICommand CloseSyntheseCartoCommand { get; private set; } = null!;
        public ICommand GenererSyntheseCartoCommand { get; private set; } = null!;
        public ICommand EnregistrerSyntheseCartoCommand { get; private set; } = null!;
        public ICommand DeleteEvaluationCardCommand { get; }  // param : EvaluationCardViewModel
        public ICommand OpenSyntheseGlobaleCardCommand { get; private set; } = null!;  // param : SyntheseGlobaleCardViewModel
        public ICommand DeleteSyntheseGlobaleCardCommand { get; } // param : SyntheseGlobaleCardViewModel

        // V0b : Commande pour confirmer l'âge manuellement
        public ICommand ConfirmAgeCommand { get; }

        // V0b : Commande pour saisir le motif manuellement
        public ICommand SetMotifManuallyCommand { get; }

        // V0c : Commande pour basculer la visibilité d'un bloc
        public ICommand ToggleBlockVisibilityCommand { get; }

        // V0c : Commandes Observations Cliniques
        public ICommand SwitchToInterrogatoireCommand { get; }
        public ICommand SwitchToClinicalCommand { get; }
        public ICommand OpenFormulaireParentsCommand { get; }
        public ICommand GenererFormulaireCommand     { get; }
        public ICommand ImportFormulaireImageCommand { get; }
        public ICommand CameraFormulaireCommand      { get; }
        public ICommand CloseFormulaireCommand       { get; }
        public ICommand SelectObservationCommand { get; }
        public ICommand ToggleCardExpandCommand { get; }
        public ICommand TerminateClinicalObservationsCommand { get; }
        public ICommand SaveObservationsNoteCommand { get; }
        public ICommand BackToObservationsCardsCommand { get; }

        // V0d : Commandes Synthèse Initiale
        public ICommand SwitchToSynthesisCommand { get; }
        public ICommand ProposeWeightsCommand { get; }
        public ICommand GenerateSynthesisCommand { get; }
        public ICommand SaveSynthesisCommand { get; }

        // V0d : Commandes Documents Importés
        public ICommand ImportDocumentCommand { get; }
        public ICommand RemoveDocumentCommand { get; }

        // V0e : Commandes Restitution
        public ICommand StartRestitutionCommand { get; }
        public ICommand SwitchToRestitutionCommand { get; }
        public ICommand SwitchToRestitutionPremiereConsultationCommand { get; }
        public ICommand GenerateRestitutionCommand { get; }
        public ICommand ConfirmRestitutionCommand { get; }
        public ICommand BackToRestitutionFormCommand { get; }
        public ICommand OpenRestitutionCommand { get; }
        public ICommand FinishPremiereConsultationCommand { get; }

        public ICommand ExtractSuiviCommand { get; }
        public ICommand SaveSuiviCommand { get; }
        public ICommand ResumeSuiviCommand { get; }
        public ICommand DiscardSuiviCommand { get; }

        #endregion

        #region Constructor

        public ConsultationModeViewModel()
        {
            // Charger le modèle Whisper persisté
            var savedSettings = AppSettings.Load();
            _selectedWhisperModel = savedSettings.WhisperModel switch
            {
                "LargeV3Turbo" => WhisperModelSize.LargeV3Turbo,
                "LargeV3"      => WhisperModelSize.LargeV3,
                _              => WhisperModelSize.Medium
            };
            // Un modèle imposé (le français) prime sur la taille : l'étiquette doit le dire.
            _modeleFrancais = !string.IsNullOrWhiteSpace(savedSettings.WhisperModelPath);

            // V0b : initialiser le suggester avec le resolver
            _blockSuggester = new ContextualBlockSuggester(_blockSetResolver);
            _motifDetector.MotifDetected += OnMotifDetected;
            // Par défaut, ouvrir sur la couverture
            _activeDossierTab = DossierTab.Couverture;

            RestitutionsHub = new RestitutionsHubViewModel(new RestitutionService(new PathService()));
            RestitutionsHub.RequestCreateNew += () => {
                // La séance de restitution est celle où la couverture s'imprime : sans cette
                // question, la classe de l'an dernier partirait sur le document que la famille
                // emporte et transmet à l'école.
                Services.ScolariteRentreeService.DemanderSiNecessaire(CurrentPatient?.DirectoryPath);

                if (SwitchToRestitutionCommand?.CanExecute(null) == true)
                    SwitchToRestitutionCommand.Execute(null);
            };

            // Commands Layout
            SwitchToFocusTravailCommand = new RelayCommand(_ => CurrentState = ConsultationViewState.FocusTravail);
            SwitchToConsultationCommand = new RelayCommand(_ => CurrentState = ConsultationViewState.Consultation);
            SwitchToFocusMedCommand = new RelayCommand(_ => CurrentState = ConsultationViewState.FocusMed);
            SwitchToDossierCommand = new RelayCommand(_ => CurrentState = ConsultationViewState.FocusDossier);

            // Commands Med
            SetMedSilencieuxCommand = new RelayCommand(_ => MedMode = MedConsultationMode.Silencieux);
            SetMedSuggestionsCommand = new RelayCommand(_ => MedMode = MedConsultationMode.Suggestions);
            SetMedChecklistCommand = new RelayCommand(_ => MedMode = MedConsultationMode.Checklist);
            ToggleMedVoiceCommand   = new RelayCommand(_ => IsMedVoiceOn = !IsMedVoiceOn);
            ToggleMedExpandedCommand = new RelayCommand(_ => IsMedExpanded = !IsMedExpanded);

            ToggleMedEcouteAmbianceCommand = new RelayCommand(_ =>
            {
                if (MedEcouteStatut == MedEcouteEtat.EcouteAmbiance)
                {
                    MedEcouteStatut = MedEcouteEtat.Veille;
                    _wasEcouteAmbianceActiveBeforeDictee = false;
                }
                else
                {
                    MedEcouteStatut = MedEcouteEtat.EcouteAmbiance;
                }
            });

            ExecuteCockpitActionCommand = new RelayCommand(param =>
            {
                if (param is MedCockpitAction action)
                {
                    ExecuteCockpitAction(action);
                }
                else if (param is string actionKey)
                {
                    ExecuteCockpitAction(new MedCockpitAction { ActionKey = actionKey });
                }
            });

            SendCockpitMessageCommand = new RelayCommand(_ =>
            {
                SendCockpitMessage();
            }, _ => !string.IsNullOrWhiteSpace(CockpitInputText));

            ClearCockpitMessagesCommand = new RelayCommand(_ =>
            {
                InitializeCockpitFlow();
            });

            // Command Dossier Tab
            SelectDossierTabCommand = new RelayCommand(param =>
            {
                // La carte occupe la place du dossier : cliquer un intercalaire (SYNTHESE, ADMIN.…)
                // la referme et ouvre directement l'onglet demandé, sans passer par « ✕ Dossier ».
                if (IsCarteVisible) IsCarteVisible = false;

                if (param is DossierTab tab)
                    ActiveDossierTab = tab;
                else if (param is string tabName && Enum.TryParse<DossierTab>(tabName, out var parsedTab))
                    ActiveDossierTab = parsedTab;
            });

            // Command Save Note
            SaveNoteCommand = new RelayCommand(async _ => await SaveNoteAsync(), _ => HasPatient && HasNoteContent);

            // Commands interrogatoire
            ExtractInterrogatoireCommand   = new RelayCommand(async _ => await ExtractInterrogatoireAsync(), _ => CanExtract);
            // !IsReformulatingAll && !IsFinalNoteBusy : tant que les cartouches sont en cours de
            // réécriture (reformulation globale ou fusion des faits vérifiés post-popup), la note
            // n'est pas dans un état stable à figer — sauvegarder à ce moment-là mélangerait ancien
            // et nouveau contenu selon l'avancement bloc par bloc.
            SaveInterrogatoireNoteCommand  = new RelayCommand(async _ => await SaveInterrogatoireNoteAsync(),
                                                              _ => IsInFinalNoteMode && HasPatient && HasNoteContent && !_noteSaved
                                                                   && !IsReformulatingAll && !IsFinalNoteBusy);
            AddFinalNoteSectionCommand     = new RelayCommand(p => AddFinalNoteSection(p as ConsultationBlockViewModel), p => p is ConsultationBlockViewModel);
            ReformulateAllCommand          = new RelayCommand(async _ => await ReformulateAllAsync(),
                                                              _ => !IsReformulatingAll && !IsFinalNoteBusy
                                                                   && FinalNoteBlocks.Any(b => !string.IsNullOrWhiteSpace(b.FreeText)));
            BackToSaisieCommand = new RelayCommand(_ =>
            {
                // Retour en saisie sans effacer les blocs (le contenu est précieux)
                NoteContent = "";
                _noteSaved = false;
                InterrogatoireState = InterrogatoireState.Saisie;
            });

            // Le bouton fait défiler les modèles RÉELLEMENT présents sur le disque :
            // Français → Large-v3 → Medium → Français… Il ne basculait qu'entre Medium et Large-v3,
            // et restait donc muet sur le modèle français imposé par le réglage WhisperModelPath :
            // l'étiquette annonçait « Large-v3 » alors que Med chargeait le français.
            SwitchWhisperModelCommand = new RelayCommand(
                async _ =>
                {
                    if (_whisperService == null) return;

                    bool francaisDispo = WhisperModelManager.ModeleFrancaisDisponible;

                    bool versFrancais  = false;
                    var  versTaille    = _selectedWhisperModel;

                    if (_modeleFrancais)
                    {
                        versTaille = WhisperModelSize.LargeV3Turbo;
                    }
                    else if (_selectedWhisperModel == WhisperModelSize.LargeV3Turbo)
                    {
                        versTaille = WhisperModelSize.LargeV3;
                    }
                    else if (_selectedWhisperModel == WhisperModelSize.LargeV3)
                    {
                        versTaille = WhisperModelSize.Medium;
                    }
                    else if (francaisDispo)
                    {
                        versFrancais = true;
                    }
                    else
                    {
                        versTaille = WhisperModelSize.LargeV3Turbo;
                    }

                    await _whisperService.UnloadModelAsync();

                    var settings = AppSettings.Load();
                    settings.WhisperModelPath = versFrancais ? WhisperModelManager.CheminModeleFrancais : "";
                    if (!versFrancais)
                        settings.WhisperModel = versTaille == WhisperModelSize.LargeV3Turbo ? "LargeV3Turbo"
                                              : versTaille == WhisperModelSize.LargeV3      ? "LargeV3"
                                              : "Medium";
                    settings.Save();

                    ModeleFrancais = versFrancais;
                    if (!versFrancais) SelectedWhisperModel = versTaille;
                    OnPropertyChanged(nameof(WhisperModelLabel));

                    ExtractionStatus = $"Modèle Whisper : {WhisperModelLabel} (chargement au prochain démarrage de dictée)";
                },
                _ => !IsRecording && _whisperService != null);

            StartRecordingCommand = new RelayCommand(
                async _ =>
                {
                    if (_whisperService == null) return;

                    // Le poste de Med écoute encore (Whisper partagé) : on ne lui coupe pas la parole.
                    if (_whisperService.IsActive)
                    {
                        ExtractionStatus = "Le micro est occupé par le poste de Med — arrêtez-le d'abord.";
                        return;
                    }

                    // Suspendre immédiatement l'écoute d'ambiance de Med au profit de la dictée
                    if (MedEcouteStatut == MedEcouteEtat.EcouteAmbiance)
                    {
                        _wasEcouteAmbianceActiveBeforeDictee = true;
                        MedEcouteStatut = MedEcouteEtat.DicteeEnCours;
                    }

                    // Le LLM n'est PLUS déchargé avant la dictée. Il l'était quand Whisper et le
                    // modèle de langage partageaient la même carte et se disputaient sa VRAM.
                    // Depuis le 11/09/2026, Whisper a la 3050 et le LLM la 5060 Ti : le décharger ne
                    // libérait plus rien pour Whisper, et faisait payer un rechargement complet à
                    // l'extraction qui suit la dictée — exactement quand le médecin attend.
                    // Vérifié le 14/09/2026 : dictée sur la 3050, 5060 Ti inchangée.

                    _whisperService.Mode                 = UseBatchMode ? RecordingMode.Batch : RecordingMode.Streaming;
                    _whisperService.BatchDurationSeconds = BatchDurationSeconds;
                    ApplySelectedMicrophoneToService();
                    var modelManager = new WhisperModelManager { ModelSize = _selectedWhisperModel };
                    await _whisperService.StartAsync(modelManager);
                    IsRecording = true;

                    // Fil de la journée : une dictée ne laisse pas de fichier avant l'extraction,
                    // c'est pourtant la preuve la plus nette que le patient est là.
                    Services.Journee.JourneeService.Instance.SignalerActivite(CurrentPatient?.DirectoryPath);
                },
                _ => (IsInSaisieMode || IsSuiviMode) && !IsRecording && _whisperService != null);

            StopRecordingCommand = new RelayCommand(
                async _ =>
                {
                    if (_whisperService == null) return;
                    await _whisperService.StopAsync();
                    IsRecording = false;

                    // Rétablir l'écoute d'ambiance si elle était active avant la dictée
                    if (_wasEcouteAmbianceActiveBeforeDictee)
                    {
                        _wasEcouteAmbianceActiveBeforeDictee = false;
                        MedEcouteStatut = MedEcouteEtat.EcouteAmbiance;
                    }
                    else if (MedEcouteStatut == MedEcouteEtat.DicteeEnCours)
                    {
                        MedEcouteStatut = MedEcouteEtat.Veille;
                    }

                    // En mode Suivi : la "pause" déclenche automatiquement l'extraction IA
                    // → les puces sont cumulées et la transcription brute est vidée
                    if (IsSuiviMode && !string.IsNullOrWhiteSpace(Suivi.Transcription))
                    {
                        await ExtractSuiviAsync();
                    }
                },
                _ => IsRecording);

            // Hub : créer une nouvelle consultation (param "premiere" | "suivi")
            NewConsultationCommand = new RelayCommand(param =>
            {
                var type = param?.ToString() ?? "premiere";

                // Confirmation si une consultation est en cours non sauvegardée. Pas pour une 1ère
                // consultation qu'on rouvre : l'écran de choix met la séance en cours à l'abri
                // dans son brouillon, rien n'est perdu — « Abandonner ? » serait faux.
                bool rouvrePremiere = type == "premiere" && IsInterrogatoireMode;
                if (!rouvrePremiere && IsEditingConsultation && HasUnsavedConsultation())
                {
                    var r = System.Windows.MessageBox.Show(
                        "Une consultation est en cours et n'a pas été sauvegardée.\n\nAbandonner la consultation en cours ?",
                        "Consultation en cours",
                        System.Windows.MessageBoxButton.YesNo,
                        System.Windows.MessageBoxImage.Warning);
                    if (r != System.Windows.MessageBoxResult.Yes) return;
                }

                StartNewConsultation(type);
            });

            TerminerSeancePremiereCommand = new RelayCommand(async _ => await TerminerSeancePremiereAsync(), _ => PeutTerminerPremiere);
            CommencerPremiereCommand   = new RelayCommand(_ => CommencerPremiereConsultation(),   _ => CurrentPatient != null);
            PoursuivrePremiereCommand  = new RelayCommand(_ => PoursuivrePremiereConsultation(),  _ => CurrentPatient != null);
            RecommencerPremiereCommand = new RelayCommand(_ => RecommencerPremiereConsultation(), _ => CurrentPatient != null);

            DebuterSeanceAutomatiqueCommand = new RelayCommand(_ =>
            {
                if (CurrentPatient == null) return;
                if (TotalConsultationsCount == 0)
                {
                    StartNewConsultation("premiere");
                }
                else
                {
                    StartNewConsultation("suivi");
                }
            });

            BasculerVersNoteLibreCommand = new RelayCommand(_ =>
            {
                IsForceNoteLibre = true;
            });

            RetourAccueilSeanceCommand = new RelayCommand(_ =>
            {
                IsForceNoteLibre = false;
            });

            // Hub : ouvrir une carte passée (lecture)
            OpenCardCommand = new RelayCommand(param =>
            {
                if (param is ConsultationCardViewModel card)
                    OpenPastConsultation(card);
            });

            DeleteConsultationCardCommand = new RelayCommand(param =>
            {
                if (param is ConsultationCardViewModel card)
                    DeleteConsultationCard(card);
            });

            ClosePastConsultationCommand = new RelayCommand(_ =>
            {
                ResetWorkspaceModes();
            });

            DeleteSelectedPastConsultationCommand = new RelayCommand(_ =>
            {
                DeleteSelectedPastConsultation();
            });

            RegeneratePastSuggestionsCommand = new RelayCommand(
                async _ => await RegenererSuggestionsPassees(),
                _ => IsReadingPastPremiereConsultationMode && !IsRegeneratingPast);

            // Un seul geste : rédiger, puis écrire sur le disque. Les séparer laissait la
            // rédaction régénérée à l'écran sans aucun moyen de la conserver.
            SavePastNarrativeCommand = new RelayCommand(
                async _ =>
                {
                    await RegenererRedactionPassee();
                    if (!string.IsNullOrWhiteSpace(PastObservationsNarrative))
                        await SavePastPremiereAsync();
                },
                _ => IsReadingPastPremiereConsultationMode && !IsRegeneratingPast);

            RegeneratePastSynthesisCommand = new RelayCommand(
                async _ => await RegenererSynthesePassee(),
                _ => IsReadingPastPremiereConsultationMode && !IsRegeneratingPast);

            SavePastSynthesisCommand = new RelayCommand(
                async _ => await SavePastPremiereAsync(),
                _ => IsReadingPastPremiereConsultationMode && !IsRegeneratingPast
                     && !string.IsNullOrWhiteSpace(PastSynthesisContent));

            ViewPastPremiereStepCommand = new RelayCommand(param =>
            {
                if (param is string s && int.TryParse(s, out var step))
                {
                    PastPremiereStep = step;
                }
                else if (param is int stepInt)
                {
                    PastPremiereStep = stepInt;
                }
            });

            ClosePastPremiereConsultationCommand = new RelayCommand(_ =>
            {
                IsReadingPastPremiereConsultationMode = false;
                IsEditingPastPremiere = false;
                ResetWorkspaceModes();
            });

            EditPastPremiereCommand = new RelayCommand(_ =>
            {
                IsEditingPastPremiere = true;
            });

            SavePastPremiereCommand = new RelayCommand(async _ => await SavePastPremiereAsync());

            CancelPastPremiereEditCommand = new RelayCommand(_ =>
            {
                // Recharger depuis le fichier pour annuler les modifications
                if (!string.IsNullOrEmpty(_pastPremiereFilePath) && File.Exists(_pastPremiereFilePath))
                {
                    var content = File.ReadAllText(_pastPremiereFilePath, System.Text.Encoding.UTF8);
                    var yamlHeader = ExtractYamlHeader(content) ?? "";
                    var (_, body) = SplitFrontmatter(content);
                    LoadPastPremiereConsultationData(yamlHeader, body, _pastPremiereFilePath);
                }
                IsEditingPastPremiere = false;
            });

            ReopenPastPremiereConsultationCommand = new RelayCommand(_ => ReopenPastPremiereConsultation());

            OpenPastRestitutionPdfCommand = new RelayCommand(_ =>
            {
                if (!string.IsNullOrEmpty(PastRestitutionPdfPath) && File.Exists(PastRestitutionPdfPath))
                {
                    try
                    {
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(PastRestitutionPdfPath) { UseShellExecute = true });
                    }
                    catch (Exception ex)
                    {
                        System.Windows.MessageBox.Show($"Impossible d'ouvrir le fichier PDF : {ex.Message}", "Erreur", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
                    }
                }
            }, _ => HasPastRestitution);

            RegeneratePastRestitutionCommand = new RelayCommand(async _ => await RegeneratePastRestitutionAsync());

            ConfirmPastRestitutionCommand = new RelayCommand(async _ => await ConfirmPastRestitutionAsync());

            OpenPastFormulaireCommand = new RelayCommand(_ =>
            {
                if (!string.IsNullOrEmpty(PastFormulaireFilePath) && File.Exists(PastFormulaireFilePath))
                {
                    try
                    {
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(PastFormulaireFilePath) { UseShellExecute = true });
                    }
                    catch (Exception ex)
                    {
                        System.Windows.MessageBox.Show($"Impossible d'ouvrir le document : {ex.Message}", "Erreur", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
                    }
                }
            }, _ => HasPastFormulaire);

            // Cartographie de l'enfant : générer et ouvrir le questionnaire parent à imprimer.
            PrintQuestionnaireCartographieCommand = new RelayCommand(
                async _ => await PrintQuestionnaireCartographieAsync(),
                _ => CurrentPatient != null && Models.Evaluations.CartographieItemsV2.IsApplicable(_confirmedAge));

            PrintQuestionnaireEnvCommand = new RelayCommand(
                async _ => await PrintQuestionnaireEnvAsync(),
                _ => CurrentPatient != null);

            CloseCartoEnvCommand = new RelayCommand(_ => { ShowOrientation = false; ShowEvaluationCiblee = false; ShowCartoEnvMedecin = false; ShowSyntheseSeance3 = false; IsCartoEnvMode = false; });

            OpenOrientationCommand  = new RelayCommand(_ => OuvrirOrientation());
            CloseOrientationCommand = new RelayCommand(_ => ShowOrientation = false);
            SuggererOrientationCommand = new RelayCommand(
                async _ => await SuggererOrientationAsync(),
                _ => CurrentPatient != null && !Orientation.IsSuggesting);
            EnregistrerOrientationCommand = new RelayCommand(
                _ => EnregistrerOrientation(),
                _ => CurrentPatient != null);

            OpenEvaluationCibleeCommand  = new RelayCommand(_ => OuvrirEvaluationCiblee());
            CloseEvaluationCibleeCommand = new RelayCommand(_ => ShowEvaluationCiblee = false);
            SuggererAxesCiblesCommand = new RelayCommand(
                async _ => await SuggererAxesCiblesAsync(),
                _ => CurrentPatient != null && !EvaluationCiblee.IsSuggesting);
            EnregistrerEvaluationCibleeCommand = new RelayCommand(
                _ => EnregistrerEvaluationCiblee(),
                _ => CurrentPatient != null);

            OpenCartoEnvMedecinCommand  = new RelayCommand(_ =>
            {
                CartoEnvStep = 4;
                OuvrirCartoEnvMedecin();
            });
            CloseCartoEnvMedecinCommand = new RelayCommand(_ => ShowCartoEnvMedecin = false);
            EnregistrerCotationEnvCommand = new RelayCommand(
                _ => EnregistrerCotationEnv(),
                _ => CurrentPatient != null);

            OpenSyntheseSeance3Command  = new RelayCommand(_ =>
            {
                CartoEnvStep = 6;
                OuvrirSyntheseSeance3();
            });
            CloseSyntheseSeance3Command = new RelayCommand(_ => ShowSyntheseSeance3 = false);
            RedigerSyntheseSeance3Command = new RelayCommand(
                async _ => await RedigerSyntheseSeance3Async(),
                _ => CurrentPatient != null && !SyntheseSeance3.IsRedaction && SyntheseSeance3.PeutRediger);
            EnregistrerSyntheseSeance3Command = new RelayCommand(
                _ => EnregistrerSyntheseSeance3(),
                _ => CurrentPatient != null);

            TerminerSeanceEnvCommand = new RelayCommand(
                _ => TerminerSeanceEnv(),
                _ => CurrentPatient != null && !SeanceEnvCloturee);

            SetCartoEnvStepCommand = new RelayCommand(param =>
            {
                if (param != null && int.TryParse(param.ToString(), out int s))
                {
                    CartoEnvStep = s;
                    if (s == 6)
                    {
                        if (_seanceEnvCourante != null)
                        {
                            _seanceEnvCourante.CotationsEnv = CartoEnvMedecin.ToDictionary();
                            _seanceEnvCourante.Axes         = EvaluationCiblee.ToList();
                        }
                        SyntheseSeance3.Charger(_seanceEnvCourante);
                    }
                }
            });

            ReopenSeanceEnvCommand = new RelayCommand(
                _ => ReopenSeanceEnv(),
                _ => _seanceEnvCourante != null && SeanceEnvCloturee);

            CloseCartographieCommand = new RelayCommand(_ =>
            {
                ShowProfilsObserves = false;
                IsCartographieMode  = false;
            });

            SetCartographieStepCommand = new RelayCommand(param =>
            {
                if (param != null && int.TryParse(param.ToString(), out int s))
                {
                    CartographieStep = s;
                    if (s == 2)
                    {
                        ShowProfilsObserves = true;
                        ShowSyntheseCarto = false;
                    }
                    else if (s == 4)
                    {
                        SyntheseCarto.Charger(_cartoV2Courante);
                        ShowSyntheseCarto = true;
                        ShowProfilsObserves = false;
                    }
                    else
                    {
                        ShowProfilsObserves = false;
                        ShowSyntheseCarto = false;
                    }
                }
            });

            ReopenCartographieCommand = new RelayCommand(
                _ => ReopenCartographie(),
                _ => _cartoV2Courante != null && CartoV2Cloturee);

            OpenProfilsObservesCommand  = new RelayCommand(_ =>
            {
                CartographieStep = 2;
                ShowProfilsObserves = true;
                ShowSyntheseCarto = false;
            });
            CloseProfilsObservesCommand = new RelayCommand(_ =>
            {
                ShowProfilsObserves = false;
                CartographieStep = 1;
            });

            SaveProfilsObservesCommand = new RelayCommand(
                _ => SaveProfilsObserves(),
                _ => CurrentPatient != null && ProfilsObserves.NbRenseignes > 0);


            CloturerSeanceCartoCommand = new RelayCommand(
                _ => CloturerSeanceCarto(),
                _ => _cartoV2Courante != null && !CartoV2Cloturee);

            OpenSyntheseCartoCommand  = new RelayCommand(_ =>
            {
                SyntheseCarto.Charger(_cartoV2Courante);
                CartographieStep = 4;
                ShowSyntheseCarto = true;
                ShowProfilsObserves = false;
            });
            CloseSyntheseCartoCommand = new RelayCommand(_ =>
            {
                ShowSyntheseCarto = false;
                CartographieStep = 1;
            });
            GenererSyntheseCartoCommand = new RelayCommand(
                async _ => await GenererSyntheseCartoAsync(),
                _ => SyntheseCarto.PeutGenerer);
            EnregistrerSyntheseCartoCommand = new RelayCommand(
                _ => EnregistrerSyntheseCarto(),
                _ => _cartoV2Courante != null);

            DeleteCartographieV2Command = new RelayCommand(param =>
            {
                if (param is CartographieV2CardViewModel c) DeleteCartographieV2(c);
            });

            // Hub : supprimer une card évaluation (utile pour nettoyer les tests)
            DeleteEvaluationCardCommand = new RelayCommand(param =>
            {
                if (param is EvaluationCardViewModel ecard)
                    DeleteEvaluationCard(ecard);
            });

            // Hub : ouvrir une carte de Synthèse Globale (brouillon = édition, validée = lecture seule)
            OpenSyntheseGlobaleCardCommand = new RelayCommand(param =>
            {
                if (param is SyntheseGlobaleCardViewModel sc)
                    OpenSyntheseGlobaleCard(sc);
            });

            // Hub : supprimer une carte de Synthèse Globale
            DeleteSyntheseGlobaleCardCommand = new RelayCommand(param =>
            {
                if (param is SyntheseGlobaleCardViewModel sc)
                    DeleteSyntheseGlobaleCard(sc);
            });

            // V0b : Commande confirmation âge
            ConfirmAgeCommand = new RelayCommand(param =>
            {
                if (param is int age)
                    ConfirmedAge = age;
                else if (param is string ageStr && int.TryParse(ageStr, out var parsedAge))
                    ConfirmedAge = parsedAge;
            }, _ => IsInterrogatoireMode);

            // V0b : Commande motif manuel
            SetMotifManuallyCommand = new RelayCommand(param =>
            {
                if (param is string motif && !string.IsNullOrWhiteSpace(motif))
                    _motifDetector.SetMotifManually(motif);
            }, _ => IsInterrogatoireMode && !HasDetectedMotif);

            // V0c : Commande basculer visibilité bloc
            ToggleBlockVisibilityCommand = new RelayCommand(param =>
            {
                if (param is ConsultationBlockViewModel vm)
                {
                    vm.ToggleHidden();
                    UpdateBlockCollections();
                }
            }, _ => IsInterrogatoireMode);

            // V0c : Commandes Observations Cliniques
            SwitchToInterrogatoireCommand = new RelayCommand(_ =>
            {
                ScheduleDraftSave();
                ResetWorkspaceModes();
            }, _ => IsInterrogatoireMode);

            SwitchToClinicalCommand = new RelayCommand(_ => EnterObservationsMode(), _ => IsInterrogatoireMode);

            OpenFormulaireParentsCommand = new RelayCommand(_ => EnterFormulaireMode(), _ => IsInterrogatoireMode && HasPatient);

            GenererFormulaireCommand = new RelayCommand(
                async _ => await GenerateFormulaireParentsAsync(),
                _ => IsFormulaireMode && !IsFormulaireOcrProcessing);

            ImportFormulaireImageCommand = new RelayCommand(_ =>
            {
                var dlg = new Microsoft.Win32.OpenFileDialog
                {
                    Title  = "Sélectionner la photo du formulaire",
                    Filter = "Images (*.jpg;*.jpeg;*.png)|*.jpg;*.jpeg;*.png",
                    InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures)
                };
                if (dlg.ShowDialog() == true)
                    _ = ScanFormulaireAsync(dlg.FileName);
            }, _ => IsFormulaireMode && !IsFormulaireOcrProcessing);

            CameraFormulaireCommand = new RelayCommand(_ =>
            {
                try
                {
                    var cameraRoll = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Camera Roll");
                    var beforeCapture = DateTime.Now.AddSeconds(-5);
                    System.Diagnostics.Process.Start(
                        new System.Diagnostics.ProcessStartInfo("microsoft.windows.camera:") { UseShellExecute = true });
                    System.Windows.MessageBox.Show(
                        "Photographiez le formulaire rempli par les parents.\n\n" +
                        "1. Prenez la photo.\n2. Fermez l'application Caméra.\n3. Cliquez OK.",
                        "Scanner le formulaire",
                        System.Windows.MessageBoxButton.OK,
                        System.Windows.MessageBoxImage.Information);
                    if (Directory.Exists(cameraRoll))
                    {
                        var newest = new System.IO.DirectoryInfo(cameraRoll)
                            .GetFiles("*.*")
                            .Where(f => f.Extension.ToLower() is ".jpg" or ".jpeg" or ".png")
                            .OrderByDescending(f => f.CreationTime)
                            .FirstOrDefault();
                        if (newest != null && newest.CreationTime >= beforeCapture)
                            _ = ScanFormulaireAsync(newest.FullName);
                        else
                            System.Windows.MessageBox.Show(
                                "Aucune nouvelle photo détectée dans la Pellicule.\nAssurez-vous d'avoir pris la photo.",
                                "Photo non trouvée",
                                System.Windows.MessageBoxButton.OK,
                                System.Windows.MessageBoxImage.Warning);
                    }
                }
                catch (Exception ex)
                {
                    FormulaireStatusMessage = $"❌ Caméra indisponible : {ex.Message}";
                }
            }, _ => IsFormulaireMode && !IsFormulaireOcrProcessing);

            CloseFormulaireCommand = new RelayCommand(_ =>
            {
                IsFormulaireMode = false;
                FormulaireOcrResult = "";
                FormulaireStatusMessage = "";
            }, _ => IsFormulaireMode);

            SelectObservationCommand = new RelayCommand(param =>
            {
                // Format attendu du paramètre depuis le XAML : object[] avec [card, option]
                // Ou directement un tuple ValueTuple<ClinicalObservationCard, string>
                if (param is object[] arr && arr.Length >= 2)
                {
                    if (arr[0] is ClinicalObservationCard card && arr[1] is string option)
                        SelectObservationOption(card, option);
                }
                else if (param is ValueTuple<ClinicalObservationCard, string> tuple)
                {
                    SelectObservationOption(tuple.Item1, tuple.Item2);
                }
            }, _ => IsInClinicalMode);

            ToggleCardExpandCommand = new RelayCommand(param =>
            {
                if (param is ClinicalObservationCard card)
                    ToggleCardExpand(card);
            }, _ => IsInClinicalMode);

            // Bloqué pendant la génération des suggestions — terminer à ce moment-là abandonnait un
            // travail en cours — et pendant la terminaison elle-même, contre les clics répétés.
            //
            // Volontairement PAS conditionné à « les suggestions ont abouti » : la génération ne se
            // déclenche pas si l'interrogatoire est vide, et échoue parfois. Exiger sa réussite
            // enfermerait le médecin dans une étape dont il ne pourrait plus sortir.
            TerminateClinicalObservationsCommand = new RelayCommand(async _ =>
            {
                if (_terminaisonEnCours) return;
                _terminaisonEnCours = true;
                CommandManager.InvalidateRequerySuggested();
                try { await TerminateClinicalObservationsAsync(); }
                finally
                {
                    _terminaisonEnCours = false;
                    CommandManager.InvalidateRequerySuggested();
                }
            }, _ => IsInClinicalMode && !IsGeneratingSuggestions && !_terminaisonEnCours);

            GenerateSuggestionsCommand = new RelayCommand(
                async _ => await GenerateObservationSuggestionsAsync(),
                _ => IsInClinicalMode && !IsGeneratingSuggestions && !string.IsNullOrWhiteSpace(NoteContent));

            SaveObservationsNoteCommand = new RelayCommand(
                async _ => await SaveObservationsNoteAsync(),
                _ => IsInObservationsReviewMode && HasPatient
                     && !string.IsNullOrWhiteSpace(ObservationsNarrative) && !_observationsNoteSaved);

            BackToObservationsCardsCommand = new RelayCommand(
                _ => BackToObservationsCards(),
                _ => IsInObservationsReviewMode);

            // Commands Synthèse Initiale V0d
            // TODO: Phase D — retourner à: IsInterrogatoireMode && IsStructureFrozen
            // Pour tests: juste IsInterrogatoireMode
            SwitchToSynthesisCommand = new RelayCommand(_ =>
            {
                ScheduleDraftSave();
                SwitchToSynthesis();
            }, _ => IsInterrogatoireMode || IsRestitutionMode);

            ProposeWeightsCommand = new RelayCommand(async _ =>
            {
                await ProposeWeightsAsync();
            }, _ => IsSynthesisMode && !AreWeightsLoading);

            GenerateSynthesisCommand = new RelayCommand(async _ =>
            {
                await GenerateSynthesisAsync();
            }, _ => IsSynthesisMode && !IsGeneratingSynthesis);

            SaveSynthesisCommand = new RelayCommand(async _ =>
            {
                await SaveSynthesisAsync();
            }, _ => IsSynthesisMode && !string.IsNullOrEmpty(SynthesisContent));

            // V0d : Commands Documents Importés
            ImportDocumentCommand = new RelayCommand(async _ =>
            {
                await ImportDocumentAsync();
            }, _ => IsSynthesisMode && !IsImportingDocument);

            RemoveDocumentCommand = new RelayCommand(param =>
            {
                if (param is ImportedConsultationDocument doc)
                {
                    ImportedDocuments.Remove(doc);
                }
            });

            // V0e : Commands Restitution
            SwitchToRestitutionCommand = new RelayCommand(
                _ => SwitchToRestitution(),
                _ => CurrentPatient != null);

            SwitchToRestitutionPremiereConsultationCommand = new RelayCommand(
                _ => SwitchToRestitutionPremiereConsultation(),
                _ => CurrentPatient != null);

            StartRestitutionCommand = new RelayCommand(
                param => StartRestitution(param as string ?? ""),
                param => !string.IsNullOrEmpty(param as string));

            GenerateRestitutionCommand = new RelayCommand(
                async _ => await GenerateRestitutionAsync(),
                _ => IsRestitutionFormMode && !IsGeneratingRestitution);

            ConfirmRestitutionCommand = new RelayCommand(
                async _ => await ConfirmRestitutionAsync(),
                _ => IsRestitutionReviewMode && !IsGeneratingRestitution);

            BackToRestitutionFormCommand = new RelayCommand(
                _ => { IsRestitutionReviewMode = false; RestitutionStatusMessage = ""; },
                _ => IsRestitutionReviewMode);

            OpenRestitutionCommand = new RelayCommand(
                _ => OpenRestitutionFile(),
                _ => IsRestitutionMode &&
                     (!string.IsNullOrEmpty(_restitution.GeneratedPdfPath) || !string.IsNullOrEmpty(_restitution.GeneratedHtmlPath)));

            FinishPremiereConsultationCommand = new RelayCommand(
                _ => FinishPremiereConsultation(),
                _ => !string.IsNullOrEmpty(_restitution.GeneratedPdfPath));

            // Commands Consultation de Suivi
            ExtractSuiviCommand = new RelayCommand(
                async _ => await ExtractSuiviAsync(),
                _ => IsSuiviMode && !IsExtractingSuivi && !Suivi.RAS && !string.IsNullOrWhiteSpace(Suivi.Transcription));

            SaveSuiviCommand = new RelayCommand(
                async _ => await SaveSuiviNoteAsync(),
                _ => IsSuiviMode && (Suivi.RAS || Suivi.Renouvellement || Suivi.PasEffetsSecondaires ||
                                     Suivi.AdhesionOk || Suivi.EvolutionScolaire || Suivi.SommeilCorrect ||
                                     Suivi.ARevoir || !string.IsNullOrWhiteSpace(Suivi.AIExtraction)));

            ResumeSuiviCommand  = new RelayCommand(_ => ResumeSuivi(),  _ => HasSuiviInProgress && !IsEditingConsultation);

            // Édition de la synthèse globale (dossier bleu)
            StartEditSynthesisCommand  = new RelayCommand(_ => StartEditSynthesis(),  _ => !IsSynthesisEditing);
            CancelEditSynthesisCommand = new RelayCommand(_ => CancelEditSynthesis(), _ => IsSynthesisEditing);
            SaveEditSynthesisCommand   = new RelayCommand(_ => SaveEditSynthesis(),   _ => IsSynthesisEditing);
            OpenDocumentDetailCommand        = new RelayCommand(OpenDocumentDetail);
            OpenPdfFileCommand               = new RelayCommand(OpenPdfFile);
            DeletePatientDocumentCommand     = new RelayCommand(DeletePatientDocument);
            SaisirFormulaireCommand          = new RelayCommand(SaisirFormulaire);

            // Drawer "Patients récents" (bord gauche)
            ToggleRecentDrawerCommand  = new RelayCommand(_ => ToggleRecentDrawer());
            CloseRecentDrawerCommand   = new RelayCommand(_ => IsRecentDrawerOpen = false);
            SelectRecentPatientCommand = new RelayCommand(SelectRecentPatient);
            DiscardSuiviCommand = new RelayCommand(_ => DiscardSuivi(), _ => HasSuiviInProgress);

            // S'abonner aux changements internes du Suivi pour réévaluer HasSuiviInProgress
            _suivi.PropertyChanged += OnSuiviInnerPropertyChanged;

            // Commands pagination dossier
            InitPaginationCommands();

            // Charger des données placeholder pour tester l'UI
            LoadPlaceholderData();
        }

        #endregion

        #region Methods

        public void SetDossierDataService(DossierDataService service)
        {
            _dossierDataService = service;
        }

        private DossierDataService _dossierDataService = new DossierDataService(new PathService());

        public RestitutionsHubViewModel RestitutionsHub { get; private set; }

        public ObservableCollection<ConsultationNoteViewModel> ConsultationNotes { get; } = new();

        // Frise chronologique (hub de consultations)
        public ObservableCollection<ConsultationCardViewModel> ConsultationCards { get; } = new();

        // Ligne fixe : étapes séquentielles du parcours patient (3-11 ans)
        public ObservableCollection<FriseStageViewModel> FriseStages { get; } = new();

        // Frise chronologique (cards d'évaluation — active + clôturées, en parallèle des consultations)
        public ObservableCollection<EvaluationCardViewModel> EvaluationCards { get; } = new();

        // Frise chronologique (cards de Synthèse Globale — brouillon courant + versions validées)
        public ObservableCollection<SyntheseGlobaleCardViewModel> SyntheseGlobaleCards { get; } = new();

        // Frise chronologique (cards de Projet Thérapeutique)
        public ObservableCollection<ProjetTherapeutiqueCardViewModel> ProjetTherapeutiqueCards { get; } = new();

        // Blocs d'affichage Projet Thérapeutique (versions validées) — onglet PROJET du dossier bleu.
        // Trié du plus récent au plus ancien.
        public ObservableCollection<ProjetTherapeutiqueBilanCardViewModel> ProjetTherapeutiqueBlocks { get; } = new();
        public bool HasProjetTherapeutiqueBlocks => ProjetTherapeutiqueBlocks.Count > 0;

        // Blocs de Synthèse Globale (versions validées) affichés EN PREMIER dans l'onglet
        // SYNTHESE du dossier bleu, AVANT les blocs Bilan Final des évaluations.
        // Trié du plus récent au plus ancien (version la plus récente d'abord).
        public ObservableCollection<SyntheseGlobaleBilanCardViewModel> SyntheseGlobaleBlocks { get; } = new();
        public bool HasSyntheseGlobaleBlocks => SyntheseGlobaleBlocks.Count > 0;

        // V0.3 — Tracker incrémental : indique si une mise à jour de la Synthèse Globale
        // est recommandée (poids accumulé ≥ 1.0 depuis la dernière synthèse validée).
        private bool _syntheseUpdateRecommandee;
        public bool SyntheseUpdateRecommandee
        {
            get => _syntheseUpdateRecommandee;
            private set
            {
                if (_syntheseUpdateRecommandee != value)
                {
                    _syntheseUpdateRecommandee = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(SyntheseUpdateBadge));
                }
            }
        }
        /// <summary>Texte du tooltip / badge sur le bouton + indiquant le nombre d'éléments en attente.</summary>
        public string SyntheseUpdateBadge => _syntheseUpdateBadgeText;
        private string _syntheseUpdateBadgeText = "";

        // Blocs de synthèse diagnostique (issus des évaluations clôturées) affichés
        // dans l'onglet SYNTHESE du dossier bleu, SOUS la synthèse rédigée manuellement.
        // Trié du plus récent au plus ancien.
        public ObservableCollection<DiagnosticSyntheseCardViewModel> DiagnosticSyntheseBlocks { get; } = new();
        public bool HasDiagnosticSyntheseBlocks => DiagnosticSyntheseBlocks.Count > 0;

        // Cartographies (étape 4) issues des évaluations clôturées, affichées dans l'onglet
        // BILANS du dossier bleu. La cartographie de l'enfant EST un bilan d'évaluation.
        // Trié du plus récent au plus ancien.
        public ObservableCollection<CartographieBilanCardViewModel> CartographieBilans { get; } = new();
        public bool HasCartographieBilans => CartographieBilans.Count > 0;

        // Cartographies de l'environnement (étape 5) issues des évaluations clôturées.
        public ObservableCollection<CartographieEnvironnementBilanCardViewModel> CartographieEnvironnementBilans { get; } = new();
        public bool HasCartographieEnvironnementBilans => CartographieEnvironnementBilans.Count > 0;

        // ── Statistiques du dossier (Couverture) ──────────────────────────────
        private string _firstConsultDateText = "-";
        public string FirstConsultDateText
        {
            get => _firstConsultDateText;
            private set => SetProperty(ref _firstConsultDateText, value);
        }

        private int _totalConsultationsCount = 0;
        public int TotalConsultationsCount
        {
            get => _totalConsultationsCount;
            private set => SetProperty(ref _totalConsultationsCount, value);
        }

        private string _totalConsultationsText = "-";
        public string TotalConsultationsText
        {
            get => _totalConsultationsText;
            private set => SetProperty(ref _totalConsultationsText, value);
        }

        private string _lastConsultDateText = "-";
        public string LastConsultDateText
        {
            get => _lastConsultDateText;
            private set => SetProperty(ref _lastConsultDateText, value);
        }

        // ── Cartouches & Détail (Onglet CONSULT.) ─────────────────────────────
        private ConsultationNoteViewModel? _selectedConsultationNote;
        public ConsultationNoteViewModel? SelectedConsultationNote
        {
            get => _selectedConsultationNote;
            set
            {
                if (SetProperty(ref _selectedConsultationNote, value))
                {
                    OnPropertyChanged(nameof(IsViewingConsultationDetail));
                    OnPropertyChanged(nameof(IsNotViewingConsultationDetail));
                    OnPropertyChanged(nameof(SinglePageNote));
                    OnPropertyChanged(nameof(RightPageNote));
                    if (value != null)
                    {
                        var idx = ConsultationNotes.IndexOf(value);
                        if (idx >= 0)
                        {
                            _singlePageIndex = idx;
                            NotifyPageChange();
                        }
                    }
                }
            }
        }

        public bool IsViewingConsultationDetail => SelectedConsultationNote != null;
        public bool IsNotViewingConsultationDetail => SelectedConsultationNote == null;

        public ObservableCollection<ConsultationNoteViewModel> ConsultationNotesChronological { get; } = new();

        public ICommand SelectConsultationNoteCommand => new RelayCommand(param =>
        {
            if (param is ConsultationNoteViewModel note)
            {
                SelectedConsultationNote = note;
            }
        });

        public ICommand BackToConsultationListCommand => new RelayCommand(_ =>
        {
            SelectedConsultationNote = null;
        });

        public ICommand CreerEvenementDossierCommand => new RelayCommand(async param =>
        {
            if (param is string type)
                await CreerEvenementDossierAsync(type);
        });

        public async Task CreerEvenementDossierAsync(string type, string? observation = null)
        {
            if (_currentPatient == null || string.IsNullOrEmpty(_currentPatient.DirectoryPath))
                return;

            try
            {
                var now = DateTime.Now;
                var notesDir = Path.Combine(_currentPatient.DirectoryPath, now.Year.ToString(), "notes");
                Directory.CreateDirectory(notesDir);

                string fileNameSuffix;
                string title;
                string yamlType;
                string yamlStatut;
                string mdContent;

                switch (type.ToLowerInvariant())
                {
                    case "absent":
                        fileNameSuffix = "absence";
                        title = $"Absence du {now:dd/MM/yyyy}";
                        yamlType = "Absence";
                        yamlStatut = "Absent";
                        mdContent = $@"# Rendez-vous non honoré
- **Statut** : Patient absent (non excusé)
- **Date & Heure** : {now:dd MMMM yyyy à HH:mm}
- **Observations** : {observation ?? "Le patient ne s'est pas présenté au rendez-vous sans prévenir le cabinet."}";
                        break;

                    case "absent_excuse":
                        fileNameSuffix = "absence_excusee";
                        title = $"Absence excusée du {now:dd/MM/yyyy}";
                        yamlType = "Absence excusée";
                        yamlStatut = "Absent excusé";
                        mdContent = $@"# Rendez-vous non honoré
- **Statut** : Absence excusée
- **Date & Heure** : {now:dd MMMM yyyy à HH:mm}
- **Motif / Observations** : {observation ?? "Absence signalée par les parents / la famille."}";
                        break;

                    case "deplace":
                    case "annule":
                        fileNameSuffix = "rdv_deplace";
                        title = $"RDV reporté / annulé du {now:dd/MM/yyyy}";
                        yamlType = "Déplacé / Annulé";
                        yamlStatut = "Déplacé / Annulé";
                        mdContent = $@"# Rendez-vous déplacé / reporté
- **Statut** : Déplacé / Reporté
- **Date d'origine** : {now:dd MMMM yyyy à HH:mm}
- **Observations** : {observation ?? "Rendez-vous déplacé à la demande de la famille ou réorganisé."}";
                        break;

                    case "liaison":
                    case "note_liaison":
                    default:
                        fileNameSuffix = "liaison";
                        title = $"Note de liaison du {now:dd/MM/yyyy}";
                        yamlType = "Note de liaison";
                        yamlStatut = "Note de liaison";
                        mdContent = $@"# Note de liaison / coordination
- **Type** : Échange téléphonique / liaison extérieure
- **Date & Heure** : {now:dd MMMM yyyy à HH:mm}
- **Interlocuteur** : {observation ?? "École / Professionnel de santé / Famille"}
- **Contenu de l'échange** : 
";
                        break;
                }

                var stamp = now.ToString("yyyy-MM-dd_HHmm");
                var filePath = Path.Combine(notesDir, $"{stamp}_{fileNameSuffix}.md");

                var noteFullText = $@"---
patient: ""{_currentPatient.NomComplet}""
date: ""{now:yyyy-MM-ddTHH:mm:ss}""
title: ""{title}""
type: ""{yamlType}""
statut: ""{yamlStatut}""
source: ""MedCompanion""
---

{mdContent}
";

                await File.WriteAllTextAsync(filePath, noteFullText, System.Text.Encoding.UTF8);
                await RefreshConsultationNotesAsync();

                var nouvelleNote = ConsultationNotesChronological.FirstOrDefault(n => n.FilePath == filePath)
                                   ?? ConsultationNotes.FirstOrDefault(n => n.FilePath == filePath);
                if (nouvelleNote != null)
                {
                    SelectedConsultationNote = nouvelleNote;
                }

                ActiveDossierTab = DossierTab.Consultations;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[CreerEvenementDossierAsync] Erreur : {ex.Message}");
            }
        }

        public bool HasNoConsultationNotes => ConsultationNotes.Count == 0;
        public bool HasConsultationNotes   => ConsultationNotes.Count > 0;

        private async Task RefreshConsultationNotesAsync()
        {
            if (CurrentPatient == null) return;
            var patientSnapshot = CurrentPatient;
            var pages = await _dossierDataService.LoadConsultationsAsync(patientSnapshot.NomComplet);
            if (CurrentPatient != patientSnapshot) return; // patient changé pendant l'attente IO
            var selectedFilePath = SelectedConsultationNote?.FilePath;
            ConsultationNotes.Clear();
            ConsultationNotesChronological.Clear();
            foreach (var p in pages)
            {
                var noteVm = new ConsultationNoteViewModel(p.Title, p.FilePath ?? "", p.Content ?? "", p.Date, p.DocumentType, p.Statut);
                noteVm.DeleteRequested += vm =>
                {
                    ConsultationNotes.Remove(vm);
                    ConsultationNotesChronological.Remove(vm);
                    if (SelectedConsultationNote == vm)
                        SelectedConsultationNote = null;
                    OnPropertyChanged(nameof(HasNoConsultationNotes));
                    OnPropertyChanged(nameof(HasConsultationNotes));
                    _singlePageIndex = Math.Max(0, Math.Min(_singlePageIndex, ConsultationNotes.Count - 1));
                    _spreadIndex     = Math.Max(0, Math.Min(_spreadIndex,     SpreadCount - 1));
                    NotifyPageChange();
                    NotifySpreadChange();
                    RecalculerStatistiquesConsultations();
                };
                ConsultationNotes.Add(noteVm);
            }

            // Tri antéchronologique (les plus récentes en haut) pour l'affichage en cartouches
            var sortedDesc = ConsultationNotes
                .OrderByDescending(n => n.Date > DateTime.MinValue ? n.Date : DateTime.MinValue)
                .ThenByDescending(n => n.Title)
                .ToList();
            foreach (var n in sortedDesc)
                ConsultationNotesChronological.Add(n);

            RecalculerStatistiquesConsultations();

            OnPropertyChanged(nameof(HasNoConsultationNotes));
            OnPropertyChanged(nameof(HasConsultationNotes));
            ResetPagination();

            // Les ViewModels viennent d'être recréés : rattacher le détail ouvert à sa nouvelle instance, ou le fermer
            SelectedConsultationNote = string.IsNullOrEmpty(selectedFilePath)
                ? null
                : ConsultationNotes.FirstOrDefault(n => n.FilePath == selectedFilePath);

            LoadConsultationCards();
            LoadEvaluationCards();
            LoadSyntheseGlobaleCards();
            LoadProjetTherapeutiqueCards();
            RefreshSyntheseUpdateBadge();

            // La carte reste ouverte d'un patient à l'autre : elle se reconstruit une fois les
            // consultations et la frise du nouveau patient en place.
            if (IsCarteVisible) await RafraichirCarteAsync();
        }

        private void RecalculerStatistiquesConsultations()
        {
            var consultsReelles = ConsultationNotes
                .Where(n => n.IsConsultationMedicale && n.Date > DateTime.MinValue)
                .OrderBy(n => n.Date)
                .ToList();

            if (consultsReelles.Count > 0)
            {
                FirstConsultDateText = consultsReelles.First().DateShortText;
                LastConsultDateText  = consultsReelles.Last().DateShortText;
                TotalConsultationsCount = consultsReelles.Count;
                TotalConsultationsText = TotalConsultationsCount == 1 ? "1 consultation" : $"{TotalConsultationsCount} consultations";
            }
            else if (ConsultationNotes.Count > 0)
            {
                var notesDatees = ConsultationNotes.Where(n => n.Date > DateTime.MinValue).OrderBy(n => n.Date).ToList();
                if (notesDatees.Count > 0)
                {
                    FirstConsultDateText = notesDatees.First().DateShortText;
                    LastConsultDateText  = notesDatees.Last().DateShortText;
                    TotalConsultationsCount = notesDatees.Count;
                    TotalConsultationsText = TotalConsultationsCount == 1 ? "1 consultation" : $"{TotalConsultationsCount} consultations";
                }
                else
                {
                    FirstConsultDateText = "-";
                    LastConsultDateText  = "-";
                    TotalConsultationsCount = ConsultationNotes.Count;
                    TotalConsultationsText = TotalConsultationsCount == 1 ? "1 consultation" : $"{TotalConsultationsCount} consultations";
                }
            }
            else
            {
                FirstConsultDateText = "-";
                LastConsultDateText  = "-";
                TotalConsultationsCount = 0;
                TotalConsultationsText = "0 consultation";
            }

            if (CurrentPatient != null)
            {
                CurrentPatient.FirstConsultDate = FirstConsultDateText;
                CurrentPatient.TotalConsultations = TotalConsultationsCount;
                CurrentPatient.TotalConsultationsText = TotalConsultationsText;
                CurrentPatient.LastConsultDate = LastConsultDateText;
                OnPropertyChanged(nameof(CurrentPatient));
            }

            OnPropertyChanged(nameof(FirstConsultDateText));
            OnPropertyChanged(nameof(TotalConsultationsCount));
            OnPropertyChanged(nameof(TotalConsultationsText));
            OnPropertyChanged(nameof(LastConsultDateText));
            OnPropertyChanged(nameof(DebuterSeanceButtonTitle));
            OnPropertyChanged(nameof(DebuterSeanceButtonSubtitle));
            OnPropertyChanged(nameof(SeanceContexteBadge));
            OnPropertyChanged(nameof(SeanceDateFullText));
            OnPropertyChanged(nameof(IsAccueilSeanceVisible));
            OnPropertyChanged(nameof(IsTextBoxNormalVisible));
        }

        /// <summary>
        /// Alimente la frise chronologique à partir des notes chargées,
        /// triées de la plus ancienne à la plus récente.
        /// </summary>
        private void LoadConsultationCards()
        {
            ConsultationCards.Clear();
            var cards = ConsultationNotes
                .Select(n => new ConsultationCardViewModel(n.Title, n.FilePath))
                .OrderBy(c => c.Date)
                .ToList();
            foreach (var c in cards)
                ConsultationCards.Add(c);

            OnPropertyChanged(nameof(HasNoConsultationCards));
            OnPropertyChanged(nameof(SuiviCards));
            OnPropertyChanged(nameof(HasNoSuiviCards));
            RefreshFriseStages();
        }

        /// <summary>
        /// Reconstruit la ligne fixe du parcours patient (3-11 ans) à partir de l'état actuel
        /// des collections (consultations, évaluations, synthèses, projets, documents).
        /// Appelé après chaque LoadXxx() pour maintenir la frise à jour.
        /// </summary>
        private void RefreshFriseStages()
        {
            RafraichirSeanceDuJour();   // mêmes déclencheurs : clôture d'une séance, note enregistrée
            FriseStages.Clear();

            // ── Étape 1 : 1ère consultation ────────────────────────────────────────────
            var premiereCard = ConsultationCards.FirstOrDefault(c => c.Type == "1ère consultation");
            bool hasDraft = _draftSvc.HasDraft(_currentPatient?.DirectoryPath);
            bool isEnCours = hasDraft || (premiereCard != null && !premiereCard.IsCloturee) || (IsInterrogatoireMode && IsEditingConsultation);
            bool premiereCompleted = !isEnCours && premiereCard != null && premiereCard.IsCloturee;

            FriseStageStatus premiereStatus;
            System.Windows.Input.ICommand premiereCmd;

            if (premiereCompleted && premiereCard != null)
            {
                premiereStatus = FriseStageStatus.Completed;
                premiereCmd = new Commands.RelayCommand(_ => OpenPastConsultation(premiereCard));
            }
            else if (isEnCours)
            {
                premiereStatus = FriseStageStatus.InProgress;
                premiereCmd = new Commands.RelayCommand(_ => PoursuivrePremiereConsultation());
            }
            else
            {
                premiereStatus = FriseStageStatus.Available;
                premiereCmd = (System.Windows.Input.ICommand)NewConsultationCommand;
            }

            DateTime? premiereDate = premiereCard?.Date;
            if (!premiereDate.HasValue && hasDraft)
            {
                var d = _draftSvc.Load(_currentPatient?.DirectoryPath);
                if (d != null && d.DateConsultation != default)
                    premiereDate = d.DateConsultation;
            }

            FriseStages.Add(new FriseStageViewModel
            {
                Key    = "premiere",
                Label  = "1ère consultation",
                Icon   = "🩺",
                Status = premiereStatus,
                Date   = premiereDate,
                ActivateCommand = premiereCmd
            });

            // Pour l'instant seul le parcours 3-11 ans est défini
            bool age3to11 = _confirmedAge.HasValue && _confirmedAge >= 3 && _confirmedAge <= 11;
            if (!premiereCompleted || !age3to11)
            {
                FriseStages[0].ShowArrow = false;
                OnPropertyChanged(nameof(FriseStages));
                return;
            }

            // ── Étape 2 : Cartographie de l'enfant ──────────────────────────────────────
            // Bloc de séance : la feuille parent est remise à l'accueil et remplie en salle
            // d'attente pendant que le médecin voit l'enfant et remplit les 3 profils.
            // Disponible dès que la 1ère consultation est clôturée (le questionnaire tire ses
            // illustrations de cet entretien) et que l'âge est dans la fourchette 3-11.
            bool cartoCompleted = false;
            bool cartoInProgress = false;
            DateTime? cartoDate = null;

            if (_cartoV2Courante != null)
            {
                cartoDate = _cartoV2Courante.Date;
                if (_cartoV2Courante.EstCloturee || CartoV2Cloturee)
                    cartoCompleted = true;
                else if (_cartoV2Courante.NbAxesRenseignes > 0 || _cartoV2Courante.QuestionnaireLu || !string.IsNullOrEmpty(_cartoV2Courante.ScanImagePath))
                    cartoInProgress = true;
            }

            if (!cartoCompleted && CurrentPatient != null && !string.IsNullOrEmpty(CurrentPatient.DirectoryPath))
            {
                try
                {
                    var fiches = _cartoV2.LoadAll(CurrentPatient.DirectoryPath);
                    var closed = fiches.FirstOrDefault(f => f.EstCloturee);
                    if (closed != null)
                    {
                        cartoCompleted = true;
                        cartoDate = closed.Date;
                    }
                    else if (fiches.Count > 0 && !cartoInProgress)
                    {
                        var anyFiche = fiches.OrderByDescending(f => f.Date).First();
                        cartoDate = anyFiche.Date;
                        if (anyFiche.NbAxesRenseignes > 0 || anyFiche.QuestionnaireLu || !string.IsNullOrEmpty(anyFiche.ScanImagePath))
                            cartoInProgress = true;
                    }
                }
                catch { }
            }

            FriseStageStatus cartoStatus;
            if (cartoCompleted)
                cartoStatus = FriseStageStatus.Completed;
            else if (cartoInProgress || IsCartographieMode)
                cartoStatus = FriseStageStatus.InProgress;
            else
                cartoStatus = FriseStageStatus.Available;

            FriseStages.Add(new FriseStageViewModel
            {
                Key    = "cartographie",
                Label  = "Cartographie de l'enfant",
                Icon   = "🧩",
                Status = cartoStatus,
                Date   = cartoDate,
                ActivateCommand = new Commands.RelayCommand(_ => EnterCartographieMode())
            });

            // ── Étape 3 : Cartographie de l'environnement + évaluation ciblée ───────────
            // 3ᵉ séance. Même forme que la cartographie de l'enfant : la feuille part en salle
            // d'attente pendant que le médecin travaille avec l'enfant et la famille.
            // Statut lu comme pour la cartographie de l'enfant : une fiche close l'emporte.
            bool envCompleted = false;
            bool envInProgress = IsCartoEnvMode;
            DateTime? envDate = null;

            if (CurrentPatient != null && !string.IsNullOrEmpty(CurrentPatient.DirectoryPath))
            {
                try
                {
                    var seances = _seanceEnv.LoadAll(CurrentPatient.DirectoryPath);
                    var close = seances.FirstOrDefault(s => s.EstCloturee);
                    if (close != null)
                    {
                        envCompleted = true;
                        envDate = close.Date;
                    }
                    else if (seances.Count > 0)
                    {
                        var derniere = seances[0];   // LoadAll trie de la plus récente à la plus ancienne
                        envDate = derniere.Date;
                        if (derniere.HasOrientation || derniere.HasEvaluation || derniere.HasCotationEnv
                            || derniere.HasReponsesParent || derniere.HasSynthese)
                            envInProgress = true;
                    }
                }
                catch { }
            }

            FriseStages.Add(new FriseStageViewModel
            {
                Key    = "cartographie_env",
                Label  = "Environnement & évaluation",
                Icon   = "🌳",
                Status = envCompleted  ? FriseStageStatus.Completed
                       : envInProgress ? FriseStageStatus.InProgress
                       : FriseStageStatus.Available,
                Date   = envDate,
                ActivateCommand = new Commands.RelayCommand(_ => EnterCartoEnvMode())
            });

            // ── Étape 4 : Restitution ────────────────────────────────────────────────────
            // Suit directement les deux cartographies : les anciennes étapes Évaluation,
            // Synthèse et Projet thérapeutique ne font plus partie du parcours. Le clic ouvre
            // le Dossier de Restitution — même chemin que l'ancien bouton du panneau Med.
            // Seul le Dossier de Restitution V2 (type DossierInitial) compte : les anciennes
            // restitutions de 1er entretien (restitution_PremierEntretien_*.pdf) sont dans le même
            // dossier et faisaient passer l'étape en « Clôturée » à tort.
            bool restitutionCompleted = false;
            bool restitutionInProgress = false;
            if (CurrentPatient != null && !string.IsNullOrEmpty(CurrentPatient.DirectoryPath))
            {
                try
                {
                    foreach (var yearDir in System.IO.Directory.GetDirectories(CurrentPatient.DirectoryPath))
                    {
                        var rDir = System.IO.Path.Combine(yearDir, "restitutions");
                        if (!System.IO.Directory.Exists(rDir)) continue;
                        foreach (var md in System.IO.Directory.GetFiles(rDir, "restitution_DossierInitial_*.md"))
                        {
                            restitutionInProgress = true;
                            // Clôturée = validée, ou PDF exporté (l'export pose pdf_path dans le .md)
                            foreach (var ligne in System.IO.File.ReadLines(md))
                            {
                                var l = ligne.Trim();
                                if (l.StartsWith("statut:") && l.EndsWith("Validee", StringComparison.OrdinalIgnoreCase)
                                    || l.StartsWith("pdf_path:") && l.Length > "pdf_path:".Length)
                                { restitutionCompleted = true; break; }
                            }
                            if (restitutionCompleted) break;
                        }
                        if (restitutionCompleted) break;
                    }
                }
                catch { }
            }

            FriseStages.Add(new FriseStageViewModel
            {
                Key    = "restitution",
                Label  = "Restitution",
                Icon   = "📝",
                Status = restitutionCompleted  ? FriseStageStatus.Completed
                       : restitutionInProgress ? FriseStageStatus.InProgress
                       : FriseStageStatus.Available,
                ActivateCommand = RestitutionsHub.CreateNewCommand
            });

            // ── Étape 5 : Bilan semestriel ───────────────────────────────────────────────
            FriseStages.Add(new FriseStageViewModel
            {
                Key    = "bilan_s",
                Label  = "Bilan semestriel",
                Icon   = "📅",
                Status = restitutionCompleted ? FriseStageStatus.Available : FriseStageStatus.Locked,
                ActivateCommand = new Commands.RelayCommand(_ => { }, _ => false)
            });

            // ── Étape 6 : Bilan annuel ────────────────────────────────────────────────────
            FriseStages.Add(new FriseStageViewModel
            {
                Key       = "bilan_a",
                Label     = "Bilan annuel",
                Icon      = "🗓",
                Status    = FriseStageStatus.Locked,
                ShowArrow = false,
                ActivateCommand = new Commands.RelayCommand(_ => { }, _ => false)
            });

            OnPropertyChanged(nameof(FriseStages));
            OnPropertyChanged(nameof(HasFriseStages));
        }

        /// <summary>
        /// Alimente la frise des évaluations (actives + clôturées) ET les blocs de synthèse
        /// diagnostique du dossier SYNTHESE, à partir du dossier patient.
        /// Cards triées par DateDebut (ancienne → récente). Blocs de synthèse triés du plus
        /// récent au plus ancien (les dernières conclusions d'abord).
        /// </summary>
        private void LoadEvaluationCards()
        {
            EvaluationCards.Clear();
            DiagnosticSyntheseBlocks.Clear();
            CartographieBilans.Clear();
            CartographieEnvironnementBilans.Clear();
            // Le bloc Cartographie V2 vit dans ses propres fichiers, hors des évaluations —
            // mais ses cartes s'affichent dans le même onglet BILANS.
            LoadCartographieV2Bilans();
            if (_evaluationPhaseService == null || CurrentPatient == null
                || string.IsNullOrEmpty(CurrentPatient.DirectoryPath)) return;

            var phases = _evaluationPhaseService.LoadAll(CurrentPatient.DirectoryPath);
            foreach (var p in phases)
                EvaluationCards.Add(new EvaluationCardViewModel(p));

            // Synthèses : uniquement les évaluations clôturées avec au moins un diagnostic
            // retenu OU une certitude renseignée OU un élément en faveur OU un écarté.
            // (Pas de bruit pour les évaluations abandonnées sans synthèse.)
            var blocks = phases
                .Where(p => !p.IsActive)
                .Where(p => p.BilanFinal.DiagnosticsRetenus.Any(s => !string.IsNullOrWhiteSpace(s?.Value))
                         || p.BilanFinal.ElementsEnFaveur.Any(s => !string.IsNullOrWhiteSpace(s?.Value))
                         || p.BilanFinal.DiagnosticsEcartes.Any(e => !string.IsNullOrWhiteSpace(e?.Label))
                         || p.BilanFinal.Certitude != NiveauCertitude.NonRenseigne)
                .OrderByDescending(p => p.DateCloture ?? p.DateDerniereModif)
                .Select(p => new DiagnosticSyntheseCardViewModel(p))
                .ToList();
            foreach (var b in blocks)
                DiagnosticSyntheseBlocks.Add(b);

            // Cartographies : évaluations clôturées avec l'étape 4 validée OU au moins du contenu
            // (score > 0 sur un segment ou tempérament renseigné). Affichées dans l'onglet BILANS.
            var cartoBlocks = phases
                .Where(p => !p.IsActive)
                .Where(p => p.CartographieEnfant.IsValidated
                         || p.CartographieEnfant.Attachement.Score > 0
                         || p.CartographieEnfant.Psychomotricite.IsRenseigne
                         || p.CartographieEnfant.Langage.Score > 0
                         || p.CartographieEnfant.Emotions.Score > 0
                         || p.CartographieEnfant.Imaginaire.Score > 0
                         || p.CartographieEnfant.Pensee.Score > 0
                         || p.CartographieEnfant.Temperament.IsRenseigne
                         || p.CartographieEnfant.Attention.IsRenseigne)
                .OrderByDescending(p => p.DateCloture ?? p.DateDerniereModif)
                .Select(p => new CartographieBilanCardViewModel(p))
                .ToList();
            foreach (var b in cartoBlocks)
                CartographieBilans.Add(b);

            // Cartographies de l'environnement (étape 5) : évaluations clôturées avec étape 5
            // validée OU au moins une nervure avec score > 0.
            var envBlocks = phases
                .Where(p => !p.IsActive)
                .Where(p => p.CartographieEnvironnement.IsValidated || HasAnyEnvironnementScore(p.CartographieEnvironnement))
                .OrderByDescending(p => p.DateCloture ?? p.DateDerniereModif)
                .Select(p => new CartographieEnvironnementBilanCardViewModel(p))
                .ToList();
            foreach (var b in envBlocks)
                CartographieEnvironnementBilans.Add(b);

            OnPropertyChanged(nameof(HasNoTimelineCards));
            OnPropertyChanged(nameof(HasDiagnosticSyntheseBlocks));
            OnPropertyChanged(nameof(HasCartographieBilans));
            OnPropertyChanged(nameof(HasCartographieEnvironnementBilans));
            RefreshFriseStages();
        }

        /// <summary>
        /// Alimente la frise des Synthèses Globales (brouillon courant + versions validées)
        /// ET les blocs de l'onglet SYNTHESE du dossier bleu (versions validées seulement).
        /// Cards triées par date de rédaction (ancienne → récente).
        /// Blocs triés du plus récent au plus ancien (version la plus récente en haut).
        /// </summary>
        private void LoadSyntheseGlobaleCards()
        {
            SyntheseGlobaleCards.Clear();
            SyntheseGlobaleBlocks.Clear();

            if (_syntheseGlobaleService == null || CurrentPatient == null
                || string.IsNullOrEmpty(CurrentPatient.NomComplet)) return;

            var versions = _syntheseGlobaleService.ListVersions(CurrentPatient.NomComplet);

            // Frise : toutes les versions, ancienne → récente
            foreach (var v in versions.OrderBy(x => x.DateRedaction))
                SyntheseGlobaleCards.Add(new SyntheseGlobaleCardViewModel(v));

            // Blocs SYNTHESE : versions validées, plus récente d'abord
            foreach (var v in versions.Where(x => x.IsValidee).OrderByDescending(x => x.Version))
            {
                var full = _syntheseGlobaleService.Load(v.FilePath);
                if (full != null)
                    SyntheseGlobaleBlocks.Add(new SyntheseGlobaleBilanCardViewModel(full));
            }

            OnPropertyChanged(nameof(HasSyntheseGlobaleBlocks));
            OnPropertyChanged(nameof(HasNoTimelineCards));
            RefreshFriseStages();
        }

        private static bool HasAnyEnvironnementScore(MedCompanion.Models.Evaluations.CartographieEnvironnement carto)
        {
            if (FeuilleHasAnyScore(carto.Famille))           return true;
            if (FeuilleHasAnyScore(carto.EcolePairs))        return true;
            if (FeuilleHasAnyScore(carto.EcransMedias))      return true;
            if (FeuilleHasAnyScore(carto.ValeursSocietales)) return true;
            if (FeuilleHasAnyScore(carto.CadreEducatif))     return true;
            return false;
        }

        private static bool FeuilleHasAnyScore(MedCompanion.Models.Evaluations.FeuilleEnvironnement f)
        {
            if (f.NervureCentrale.Score > 0) return true;
            foreach (var s in f.NervuresSecondaires) if (s.Score > 0) return true;
            return false;
        }

        public bool HasNoConsultationCards => ConsultationCards.Count == 0;
        public bool HasNoTimelineCards     => ConsultationCards.Count == 0 && EvaluationCards.Count == 0 && SyntheseGlobaleCards.Count == 0 && ProjetTherapeutiqueCards.Count == 0;

        // Ligne libre : notes de suivi uniquement (exclut la 1ère consultation)
        public IEnumerable<ConsultationCardViewModel> SuiviCards =>
            ConsultationCards.Where(c => c.Type != "1ère consultation");
        public bool HasNoSuiviCards  => !SuiviCards.Any();
        // Vrai dès qu'il y a au moins 1 jalon dans la ligne fixe (pour afficher le connecteur)
        public bool HasFriseStages   => FriseStages.Count > 0;

        #endregion

        #region Pagination CONSULT

        private int _singlePageIndex = 0;
        private int _spreadIndex     = 0;

        private int SpreadCount =>
            ConsultationNotes.Count == 0 ? 0 : (int)Math.Ceiling(ConsultationNotes.Count / 2.0);

        public ConsultationNoteViewModel? SinglePageNote =>
            SelectedConsultationNote ?? (ConsultationNotes.Count > 0 ? ConsultationNotes[Math.Clamp(_singlePageIndex, 0, ConsultationNotes.Count - 1)] : null);

        public ConsultationNoteViewModel? LeftPageNote  =>
            ConsultationNotes.ElementAtOrDefault(_spreadIndex * 2);

        public ConsultationNoteViewModel? RightPageNote =>
            SelectedConsultationNote ?? (ConsultationNotes.ElementAtOrDefault(_spreadIndex * 2 + 1) ?? ConsultationNotes.FirstOrDefault());

        public bool   HasPrevSingle  => _singlePageIndex > 0;
        public bool   HasNextSingle  => _singlePageIndex < ConsultationNotes.Count - 1;
        public string SinglePageText => ConsultationNotes.Count == 0 ? "–" : $"{_singlePageIndex + 1}/{ConsultationNotes.Count}";

        public bool   HasPrevSpread  => _spreadIndex > 0;
        public bool   HasNextSpread  => _spreadIndex < SpreadCount - 1;
        public string SpreadText
        {
            get
            {
                if (ConsultationNotes.Count == 0) return "–";
                int l = _spreadIndex * 2 + 1;
                int r = Math.Min(l + 1, ConsultationNotes.Count);
                return r == l ? $"{l}/{ConsultationNotes.Count}" : $"{l}–{r}/{ConsultationNotes.Count}";
            }
        }

        public ICommand NextSinglePageCommand  { get; private set; } = null!;
        public ICommand PrevSinglePageCommand  { get; private set; } = null!;
        public ICommand NextSpreadCommand      { get; private set; } = null!;
        public ICommand PrevSpreadCommand      { get; private set; } = null!;
        public ICommand IncreaseFontSizeCommand { get; private set; } = null!;
        public ICommand DecreaseFontSizeCommand { get; private set; } = null!;

        private double _noteFontSize = 12;
        public double NoteFontSize
        {
            get => _noteFontSize;
            set => SetProperty(ref _noteFontSize, Math.Clamp(value, 10, 28));
        }

        private void InitPaginationCommands()
        {
            NextSinglePageCommand   = new RelayCommand(_ => { _singlePageIndex++; NotifyPageChange(); },   _ => HasNextSingle);
            PrevSinglePageCommand   = new RelayCommand(_ => { _singlePageIndex--; NotifyPageChange(); },   _ => HasPrevSingle);
            NextSpreadCommand       = new RelayCommand(_ => { _spreadIndex++;     NotifySpreadChange(); }, _ => HasNextSpread);
            PrevSpreadCommand       = new RelayCommand(_ => { _spreadIndex--;     NotifySpreadChange(); }, _ => HasPrevSpread);
            IncreaseFontSizeCommand = new RelayCommand(_ => NoteFontSize += 2, _ => NoteFontSize < 28);
            DecreaseFontSizeCommand = new RelayCommand(_ => NoteFontSize -= 2, _ => NoteFontSize > 10);
        }

        private void NotifyPageChange()
        {
            OnPropertyChanged(nameof(SinglePageNote));
            OnPropertyChanged(nameof(SinglePageText));
            OnPropertyChanged(nameof(HasPrevSingle));
            OnPropertyChanged(nameof(HasNextSingle));
            System.Windows.Application.Current?.Dispatcher.InvokeAsync(
                System.Windows.Input.CommandManager.InvalidateRequerySuggested);
        }

        public bool HasRightPageNote => RightPageNote != null;

        private void NotifySpreadChange()
        {
            OnPropertyChanged(nameof(LeftPageNote));
            OnPropertyChanged(nameof(RightPageNote));
            OnPropertyChanged(nameof(HasRightPageNote));
            OnPropertyChanged(nameof(SpreadText));
            OnPropertyChanged(nameof(HasPrevSpread));
            OnPropertyChanged(nameof(HasNextSpread));
            System.Windows.Application.Current?.Dispatcher.InvokeAsync(
                System.Windows.Input.CommandManager.InvalidateRequerySuggested);
        }

        private void ResetPagination()
        {
            _singlePageIndex = 0;
            _spreadIndex     = 0;
            NotifyPageChange();
            NotifySpreadChange();
        }

        #endregion

        #region Methods

        /// <summary>
        /// Charge le patient pour la consultation
        /// </summary>
        public void LoadPatient(PatientIndexEntry patient)
        {
            if (patient is null) return;
            // Annuler toute sauvegarde de brouillon en cours pour le patient précédent
            _draftSaveCts?.Cancel();
            // Stash le brouillon de Suivi du patient PRÉCÉDENT avant le swap
            StashCurrentSuiviDraftFor(_currentPatient?.NomComplet);

            CurrentPatient = patient;
            _ = RestitutionsHub.LoadForPatientAsync(patient);
            ConsultationDate = DateTime.Now;

            // Restaurer le brouillon de Suivi du NOUVEAU patient (ou créer une instance vierge)
            RestoreSuiviDraftFor(patient?.NomComplet);

            // Réinitialiser l'interrogatoire (blocs, état, textes)
            ConsultationType = ConsultationType.Normal;   // remet les flags IsInterrogatoireMode etc.
            IsEditingConsultation = false;                // retour à la vue frise

            // Referme tout panneau de lecture/mode spécial resté ouvert (ex. « Mode Lecture Seule »
            // d'une 1ère consultation passée) : sans ça, il restait affiché — avec le contenu du
            // patient PRÉCÉDENT — par-dessus le nouveau patient après changement.
            ResetWorkspaceModes();
            _pastPremiereFilePath     = null;
            PastPremiereStep          = 1;
            PastInterrogatoireText    = "";
            PastObservationsNarrative = "";
            PastSynthesisContent      = "";
            IsEditingPastPremiere     = false;

            InterrogatoireBlocks.Clear();
            _interrogatoireState = InterrogatoireState.Saisie;
            _noteSaved = false;
            _observationsNoteSaved = false;
            _premiereConsultationFilePath = null;
            TranscriptionInput = "";
            ManualNotes = "";
            NoteContent = "";
            ObservationsNarrative = "";
            ExtractionStatus = "";

            // Reset état Synthèse Initiale pour éviter la persistance entre patients
            // (flags de mode déjà remis par ResetWorkspaceModes() ci-dessus)
            SynthesisContent = "";
            SynthesisStatusMessage = "";
            ObservationsStatusMessage = "";

            // Reset zone Documents Med pour éviter d'afficher un import du patient précédent
            MedDocumentStatus = "";
            ImportedDocuments.Clear();

            // V0b : réinitialiser l'état adaptatif
            _confirmedAge = null;
            _ageFromInterrogatoire = null;
            OnPropertyChanged(nameof(ConfirmedAge));
            OnPropertyChanged(nameof(HasConfirmedAge));
            _motifDetector.Reset();
            DetectedMotif = "";
            _isAgeConfirmed = false;
            OnPropertyChanged(nameof(HasConfirmedAge));
            BlockSuggestions.Clear();
            OnPropertyChanged(nameof(HasBlockSuggestions));
            IsStructureFrozen = false;

            // Pré-calculer l'âge si DOB disponible (servira de valeur par défaut),
            // mais on EXIGE confirmation via l'interrogatoire — parfois la DOB enregistrée
            // est fausse ou pas du tout mentionnée. Bloc "age" dédié à cette confirmation.
#pragma warning disable CS8602
            if (!string.IsNullOrEmpty(patient.Dob) &&
                DateTime.TryParse(patient.Dob, out var dob))
#pragma warning restore CS8602
            {
                var age = DateTime.Now.Year - dob.Year;
                if (DateTime.Now.DayOfYear < dob.DayOfYear) age--;
                _confirmedAge = age;
                OnPropertyChanged(nameof(ConfirmedAge));
                OnPropertyChanged(nameof(HasConfirmedAge));
            }

            // V0e : réinitialiser la restitution (flag de mode déjà remis par ResetWorkspaceModes())
            ReinitialiserRestitution();

            // V0c : réinitialiser les observations cliniques (flags de mode déjà remis ci-dessus)
            ObservationsNarrative = "";
            ObservationsStatusMessage = "";
            _observationsNoteSaved = false;
            _clinicalObservations.Cards.Clear();
            _clinicalObservations.GeneratedClinicalNarrative = null;

            // Vider immédiatement pour ne pas afficher les notes du patient précédent
            ConsultationNotes.Clear();
            ConsultationNotesChronological.Clear();
            SelectedConsultationNote = null; // sinon le détail du patient précédent reste ouvert dans CONSULT.
            SeanceDuJourResume = "";         // recalculé au chargement des notes du nouveau patient
            Carte = null;                    // celle du patient précédent ne doit pas rester affichée
            OnPropertyChanged(nameof(HasNoConsultationNotes));
            OnPropertyChanged(nameof(HasConsultationNotes));
            ResetPagination();

            ActiveDossierTab = DossierTab.Couverture;
            LoadSuggestionsForPatient(patient);
            _ = RefreshConsultationNotesAsync();
            LoadPatientSynthesisFromDisk();
            LoadPatientBilansFromDisk();
            LoadPatientDocumentsFromDisk();

            // Reset du mode évaluation au changement de patient (sinon l'UI précédente reste affichée)

            // Recharger l'état de la phase d'évaluation pour ce patient
        }

        // ── Synthèse globale du patient (dossier bleu, onglet SYNTHESE) ───────

        private string _patientSynthesisText = "";
        /// <summary>
        /// Contenu Markdown de {patient}/synthese/synthese.md (sans le YAML header).
        /// Chargé à chaque LoadPatient et affiché dans le dossier bleu.
        /// </summary>
        public string PatientSynthesisText
        {
            get => _patientSynthesisText;
            set
            {
                if (SetProperty(ref _patientSynthesisText, value))
                {
                    PatientSynthesisDocument = MarkdownFlowDocumentConverter.MarkdownToFlowDocument(value ?? "");
                    OnPropertyChanged(nameof(HasPatientSynthesis));
                    OnPropertyChanged(nameof(HasNoPatientSynthesis));
                }
            }
        }

        private FlowDocument _patientSynthesisDocument = new FlowDocument();
        public FlowDocument PatientSynthesisDocument
        {
            get => _patientSynthesisDocument;
            set => SetProperty(ref _patientSynthesisDocument, value);
        }

        public bool HasPatientSynthesis   => !string.IsNullOrWhiteSpace(_patientSynthesisText);
        public bool HasNoPatientSynthesis => !HasPatientSynthesis;

        // ── Édition de la SYNTHESE ──────────────────────────────────────────
        private bool _isSynthesisEditing;
        public bool IsSynthesisEditing
        {
            get => _isSynthesisEditing;
            set
            {
                if (SetProperty(ref _isSynthesisEditing, value))
                    OnPropertyChanged(nameof(IsSynthesisNotEditing));
            }
        }
        public bool IsSynthesisNotEditing => !_isSynthesisEditing;

        private string _patientSynthesisEditText = "";
        public string PatientSynthesisEditText
        {
            get => _patientSynthesisEditText;
            set => SetProperty(ref _patientSynthesisEditText, value);
        }

        private void StartEditSynthesis()
        {
            // Copie le contenu actuel dans le buffer d'édition (sans YAML)
            PatientSynthesisEditText = _patientSynthesisText;
            IsSynthesisEditing = true;
        }

        private void CancelEditSynthesis()
        {
            IsSynthesisEditing = false;
            PatientSynthesisEditText = "";
        }

        private void SaveEditSynthesis()
        {
            if (_currentPatient == null || string.IsNullOrEmpty(_currentPatient.DirectoryPath)) return;

            try
            {
                var syntheseDir  = Path.Combine(_currentPatient.DirectoryPath, "synthese");
                Directory.CreateDirectory(syntheseDir);
                var synthesePath = Path.Combine(syntheseDir, "synthese.md");

                // Backup avant écrasement
                if (File.Exists(synthesePath))
                {
                    var backup = Path.Combine(syntheseDir, $"synthese_backup_{DateTime.Now:yyyyMMdd_HHmmss}.md");
                    try { File.Copy(synthesePath, backup, true); } catch { }
                }

                // Préserver le YAML header existant si présent, sinon en créer un
                string yamlHeader;
                if (File.Exists(synthesePath))
                {
                    var existing = File.ReadAllText(synthesePath, System.Text.Encoding.UTF8);
                    if (existing.TrimStart().StartsWith("---"))
                    {
                        var first  = existing.IndexOf("---", StringComparison.Ordinal);
                        var second = existing.IndexOf("---", first + 3, StringComparison.Ordinal);
                        yamlHeader = second > 0
                            ? existing.Substring(0, second + 3) + "\n\n"
                            : $"---\ndate_synthese: {DateTime.Now:yyyy-MM-ddTHH:mm:ss}\ntype: edited_manual\n---\n\n";
                    }
                    else
                    {
                        yamlHeader = $"---\ndate_synthese: {DateTime.Now:yyyy-MM-ddTHH:mm:ss}\ntype: edited_manual\n---\n\n";
                    }
                }
                else
                {
                    yamlHeader = $"---\ndate_synthese: {DateTime.Now:yyyy-MM-ddTHH:mm:ss}\ntype: edited_manual\n---\n\n";
                }

                File.WriteAllText(synthesePath, yamlHeader + _patientSynthesisEditText, System.Text.Encoding.UTF8);

                // Recharge la synthèse depuis le disque (regénère aussi le FlowDocument)
                LoadPatientSynthesisFromDisk();
                IsSynthesisEditing = false;
                PatientSynthesisEditText = "";
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[SaveEditSynthesis] Erreur : {ex.Message}");
            }
        }

        public ICommand StartEditSynthesisCommand  { get; }
        public ICommand CancelEditSynthesisCommand { get; }
        public ICommand SaveEditSynthesisCommand   { get; }

        public ICommand OpenDocumentDetailCommand       { get; private set; } = null!;
        public ICommand OpenPdfFileCommand              { get; private set; } = null!;
        public ICommand DeletePatientDocumentCommand    { get; private set; } = null!;
        public ICommand SaisirFormulaireCommand         { get; private set; } = null!;

        private void OpenDocumentDetail(object? param)
        {
            if (param is not PatientDocumentItem item) return;
            try
            {
                var dlg = new MedCompanion.Dialogs.DocumentDetailDialog(item)
                {
                    Owner = System.Windows.Application.Current?.MainWindow
                };
                dlg.ShowDialog();
                // Si modifié → la dialog a déjà sauvegardé, on rafraîchit la liste
                LoadPatientBilansFromDisk();
                LoadPatientDocumentsFromDisk();
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[OpenDocumentDetail] {ex.Message}"); }
        }

        // ── Drawer "Patients récents" (bord gauche, style Doctolib) ──────────

        public ObservableCollection<RecentPatientItem> RecentPatientsForDrawer { get; } = new();

        private bool _isRecentDrawerOpen;
        public bool IsRecentDrawerOpen
        {
            get => _isRecentDrawerOpen;
            set => SetProperty(ref _isRecentDrawerOpen, value);
        }

        public ICommand ToggleRecentDrawerCommand  { get; private set; } = null!;
        public ICommand CloseRecentDrawerCommand   { get; private set; } = null!;
        public ICommand SelectRecentPatientCommand { get; private set; } = null!;

        private void ToggleRecentDrawer()
        {
            if (!IsRecentDrawerOpen)
                RefreshRecentPatientsDrawer();
            IsRecentDrawerOpen = !IsRecentDrawerOpen;
        }

        /// <summary>
        /// Recharge la liste depuis PatientIndexService.GetRecentPatients() (max 20, ordre MRU).
        /// </summary>
        public void RefreshRecentPatientsDrawer()
        {
            RecentPatientsForDrawer.Clear();
            if (_patientIndex == null) return;

            foreach (var p in _patientIndex.GetRecentPatients())
            {
                var last = _patientIndex.GetLastConsultationDate(p.Id);
                RecentPatientsForDrawer.Add(new RecentPatientItem
                {
                    Patient            = p,
                    NomComplet         = p.NomComplet,
                    Initials           = RecentPatientItem.InitialsFor(p.Nom, p.Prenom),
                    AgeDisplay         = p.Age.HasValue ? $"{p.Age} ans" : "",
                    LastConsultDisplay = last.HasValue ? last.Value.ToString("dd/MM/yyyy") : "Jamais",
                    AvatarBrush        = RecentPatientItem.AvatarBrushForName(p.NomComplet)
                });
            }
        }

        private void SelectRecentPatient(object? param)
        {
            if (param is not RecentPatientItem item) return;
            IsRecentDrawerOpen = false;

            // Router via MainWindow pour que TOUT se mette à jour (en-tête patient du haut +
            // tous les panneaux), pas seulement le dossier consultation. MainWindow.LoadPatientAsync
            // appelle déjà LoadPatient + AddRecentPatient. Fallback direct si personne n'écoute.
            if (PatientSwitchRequested != null)
            {
                PatientSwitchRequested.Invoke(this, item.Patient);
            }
            else
            {
                LoadPatient(item.Patient);
                _patientIndex?.AddRecentPatient(item.Patient.Id);  // MRU : remet ce patient en tête
            }
        }

        private void OpenPdfFile(object? param)
        {
            if (param is not PatientDocumentItem item) return;
            if (string.IsNullOrWhiteSpace(item.FilePath))
            {
                System.Windows.MessageBox.Show(
                    "Fichier introuvable :\n" + item.FilePath,
                    "Document",
                    System.Windows.MessageBoxButton.OK,
                    System.Windows.MessageBoxImage.Warning);
                return;
            }

            var pathToOpen = item.FilePath;

            // Cas restitution : le fichier suivi est le .md source. Le bouton « PDF » doit ouvrir le
            // PDF exporté — pas le markdown brut, qui s'ouvre dans LibreOffice et s'affiche en YAML
            // illisible. Si le PDF n'a pas encore été généré (brouillon), on guide l'utilisateur.
            if (pathToOpen.EndsWith(".md", StringComparison.OrdinalIgnoreCase))
            {
                var pdfPath = Path.ChangeExtension(pathToOpen, ".pdf");
                if (File.Exists(pdfPath))
                {
                    pathToOpen = pdfPath;
                }
                else
                {
                    System.Windows.MessageBox.Show(
                        "Le PDF de ce dossier de restitution n'a pas encore été généré.\n\n" +
                        "Ouvrez le dossier dans l'éditeur de restitution puis exportez-le en PDF " +
                        "(bouton « 💾 Sauvegarder PDF »).",
                        "PDF non disponible",
                        System.Windows.MessageBoxButton.OK,
                        System.Windows.MessageBoxImage.Information);
                    return;
                }
            }

            if (!File.Exists(pathToOpen))
            {
                System.Windows.MessageBox.Show(
                    "Fichier introuvable :\n" + pathToOpen,
                    "Document",
                    System.Windows.MessageBoxButton.OK,
                    System.Windows.MessageBoxImage.Warning);
                return;
            }

            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName        = pathToOpen,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show(
                    "Impossible d'ouvrir le fichier :\n" + ex.Message,
                    "Document",
                    System.Windows.MessageBoxButton.OK,
                    System.Windows.MessageBoxImage.Error);
            }
        }

        private void DeletePatientDocument(object? param)
        {
            if (param is not PatientDocumentItem item) return;

            var result = System.Windows.MessageBox.Show(
                $"Supprimer ce document ?\n\n{item.FileName}",
                "Confirmer la suppression",
                System.Windows.MessageBoxButton.YesNo,
                System.Windows.MessageBoxImage.Warning);

            if (result != System.Windows.MessageBoxResult.Yes) return;

            try
            {
                // Pour les restitutions : supprimer le PDF + MD + HTML associés (même base de nom)
                var basePath = Path.Combine(
                    Path.GetDirectoryName(item.FilePath) ?? "",
                    Path.GetFileNameWithoutExtension(item.FilePath));
                foreach (var ext in new[] { ".pdf", ".md", ".html" })
                {
                    var linked = basePath + ext;
                    if (File.Exists(linked))
                        try { File.Delete(linked); } catch { /* meilleur effort */ }
                }
                // Fichier principal s'il n'est pas couvert ci-dessus
                if (File.Exists(item.FilePath))
                    try { File.Delete(item.FilePath); } catch { }

                LoadPatientDocumentsFromDisk();
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show(
                    "Erreur lors de la suppression :\n" + ex.Message,
                    "Erreur",
                    System.Windows.MessageBoxButton.OK,
                    System.Windows.MessageBoxImage.Error);
            }
        }

        private void SaisirFormulaire(object? param)
        {
            if (param is not PatientDocumentItem item) return;

            // Trois feuilles, trois lectures. La cartographie de l'enfant se dépouille par trente
            // cases réparties en axes ; celle de l'environnement par vingt-deux, en blocs de
            // tailles inégales ; le formulaire de complétion se lit champ par champ sur sa
            // géométrie. Ouvrir l'une avec la fenêtre d'une autre n'affiche que des lignes qui
            // n'existent pas sur la page posée à côté.
            if (item.IsQuestionnaireEnvironnement)
            {
                OuvrirDepouillementEnv(item.FilePath);
                return;
            }

            if (item.IsQuestionnaireCartographie)
            {
                OuvrirDepouillementCartographie(item.FilePath);
                return;
            }

            var dialog = new MedCompanion.Dialogs.FormulaireSaisieDialog(
                item.FilePath,
                _currentPatient?.DirectoryPath);
            dialog.ShowDialog();
        }

        /// <summary>
        /// Ouvre le dépouillement sur une image donnée — depuis le crayon du dossier bleu, ou
        /// juste après un scan. Les scores enregistrés rejoignent la fiche de la séance.
        /// </summary>
        public void OuvrirDepouillementCartographie(string? imagePath = null)
        {
            var (imageFiche, bande, reponses) = GetDepouillementContexte();
            if (bande == null)
            {
                System.Windows.MessageBox.Show(
                    "La Cartographie de l'enfant couvre 3 à 11 ans. Impossible de savoir quelle version du questionnaire a été remplie.",
                    "Dépouillement", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
                return;
            }

            var utilisee = imagePath ?? imageFiche;
            var saisie = new MedCompanion.Dialogs.CartographieSaisieDialog(
                utilisee, bande.Value, reponses,
                _cartoV2Courante?.Informateur, _cartoV2Courante?.InformateurNom)
            {
                Owner = System.Windows.Application.Current?.MainWindow
            };

            // La feuille utilisée pour dépouiller est retenue dans la fiche. Sans ça, un
            // dépouillement lancé depuis le crayon du dossier — donc sur un fichier que la fiche
            // ne connaissait pas — laissait « Reprendre le dépouillement » sans image à montrer.
            if (saisie.ShowDialog() == true)
                EnregistrerScoresQuestionnaire(
                    saisie.Scores, saisie.Reponses, utilisee,
                    saisie.Informateur, saisie.InformateurNom);
        }

        // ── BILANS du dossier bleu (cartes cliquables, une par bilan) ──
        public ObservableCollection<PatientDocumentItem> PatientBilans { get; } = new();
        public bool HasPatientBilans   => PatientBilans.Count > 0;
        public bool HasNoPatientBilans => !HasPatientBilans;

        public void LoadPatientBilansFromDisk()
        {
            PatientBilans.Clear();
            if (_currentPatient == null || string.IsNullOrEmpty(_currentPatient.DirectoryPath))
            {
                OnPropertyChanged(nameof(HasPatientBilans));
                OnPropertyChanged(nameof(HasNoPatientBilans));
                return;
            }

            try
            {
                var year = DateTime.Now.Year;
                var documentsRoot = Path.Combine(_currentPatient.DirectoryPath, year.ToString(), "documents");
                var bilansDir     = Path.Combine(documentsRoot, "bilans");
                var synthesesDir  = Path.Combine(documentsRoot, "syntheses_documents");

                if (!Directory.Exists(bilansDir))
                {
                    OnPropertyChanged(nameof(HasPatientBilans));
                    OnPropertyChanged(nameof(HasNoPatientBilans));
                    return;
                }

                var bilanFiles = Directory.GetFiles(bilansDir).OrderByDescending(f => File.GetCreationTime(f)).ToList();
                foreach (var bilanPath in bilanFiles)
                {
                    var item = BuildDocumentItem(bilanPath, "bilans", synthesesDir);
                    PatientBilans.Add(item);
                }
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[LoadBilans] {ex.Message}"); }

            OnPropertyChanged(nameof(HasPatientBilans));
            OnPropertyChanged(nameof(HasNoPatientBilans));
        }

        /// <summary>
        /// Construit un PatientDocumentItem en lisant le fichier original + sa synthèse IA associée.
        /// </summary>
        private PatientDocumentItem BuildDocumentItem(string filePath, string category, string synthesesDir)
        {
            var item = new PatientDocumentItem
            {
                FilePath  = filePath,
                FileName  = Path.GetFileName(filePath),
                Category  = category,
                DateAdded = File.GetCreationTime(filePath)
            };

            var baseName = Path.GetFileNameWithoutExtension(filePath);
            if (Directory.Exists(synthesesDir))
            {
                var matchingSynth = Directory.GetFiles(synthesesDir, $"{baseName}_synthese_*.md")
                                             .OrderByDescending(f => File.GetCreationTime(f))
                                             .FirstOrDefault();
                if (matchingSynth != null)
                {
                    item.SynthesisFilePath = matchingSynth;
                    try
                    {
                        var content = File.ReadAllText(matchingSynth, System.Text.Encoding.UTF8);
                        // Retirer YAML front matter pour la lecture
                        if (content.TrimStart().StartsWith("---"))
                        {
                            var first  = content.IndexOf("---", StringComparison.Ordinal);
                            var second = content.IndexOf("---", first + 3, StringComparison.Ordinal);
                            if (second > 0) content = content.Substring(second + 3).TrimStart();
                        }
                        item.SynthesisContent = content;
                    }
                    catch { }
                }
            }
            return item;
        }

        // ── DOCS du dossier bleu (cartes cliquables, hors bilans) ──
        public ObservableCollection<PatientDocumentItem> PatientDocumentsList { get; } = new();
        public bool HasPatientDocuments   => PatientDocumentsList.Count > 0;
        public bool HasNoPatientDocuments => !HasPatientDocuments;

        public void LoadPatientDocumentsFromDisk()
        {
            PatientDocumentsList.Clear();
            LoadCourriersDossier(); // intercalaire Courriers du même onglet DOCS
            if (_currentPatient == null || string.IsNullOrEmpty(_currentPatient.DirectoryPath))
            {
                OnPropertyChanged(nameof(HasPatientDocuments));
                OnPropertyChanged(nameof(HasNoPatientDocuments));
                return;
            }

            try
            {
                var year          = DateTime.Now.Year;
                var documentsRoot = Path.Combine(_currentPatient.DirectoryPath, year.ToString(), "documents");
                var synthesesDir  = Path.Combine(documentsRoot, "syntheses_documents");

                if (!Directory.Exists(documentsRoot))
                {
                    OnPropertyChanged(nameof(HasPatientDocuments));
                    OnPropertyChanged(nameof(HasNoPatientDocuments));
                    return;
                }

                // Toutes les catégories sauf "bilans" (onglet dédié) et les sous-dossiers techniques
                var excluded = new[] { "bilans", "syntheses_documents", "syntheses" };
                var categoryDirs = Directory.GetDirectories(documentsRoot)
                    .Where(d => !excluded.Contains(Path.GetFileName(d)?.ToLowerInvariant() ?? ""))
                    .OrderBy(d => d)
                    .ToList();

                foreach (var catDir in categoryDirs)
                {
                    var catName = Path.GetFileName(catDir);
                    var files = Directory.GetFiles(catDir).OrderByDescending(f => File.GetCreationTime(f)).ToList();
                    foreach (var docPath in files)
                    {
                        var item = BuildDocumentItem(docPath, catName, synthesesDir);
                        PatientDocumentsList.Add(item);
                    }
                }

                // Restitutions du patient (1er entretien, dossier initial…)
                var restitutionsDir = Path.Combine(_currentPatient.DirectoryPath, year.ToString(), "restitutions");
                if (Directory.Exists(restitutionsDir))
                {
                    var restFiles = Directory.GetFiles(restitutionsDir, "*.md", SearchOption.TopDirectoryOnly)
                        .OrderByDescending(f => File.GetCreationTime(f))
                        .ToList();
                    foreach (var docPath in restFiles)
                    {
                        var pdfPath = Path.ChangeExtension(docPath, ".pdf");
                        var finalPath = File.Exists(pdfPath) ? pdfPath : docPath;
                        var item = BuildDocumentItem(finalPath, "Restitutions", synthesesDir);
                        PatientDocumentsList.Add(item);
                    }
                }

            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"[LoadDocuments] {ex.Message}"); }

            OnPropertyChanged(nameof(HasPatientDocuments));
            OnPropertyChanged(nameof(HasNoPatientDocuments));
            RefreshFriseStages();   // met à jour l'état "Restitution" sur la ligne fixe
        }

        private void LoadPatientSynthesisFromDisk()
        {
            if (_currentPatient == null || string.IsNullOrEmpty(_currentPatient.DirectoryPath))
            {
                PatientSynthesisText = "";
                return;
            }

            var path = Path.Combine(_currentPatient.DirectoryPath, "synthese", "synthese.md");
            if (!File.Exists(path))
            {
                PatientSynthesisText = "";
                return;
            }

            try
            {
                var content = File.ReadAllText(path, System.Text.Encoding.UTF8);

                // Retirer le YAML front matter "--- ... ---" s'il existe
                if (content.TrimStart().StartsWith("---"))
                {
                    var firstDashes = content.IndexOf("---", StringComparison.Ordinal);
                    var secondDashes = content.IndexOf("---", firstDashes + 3, StringComparison.Ordinal);
                    if (secondDashes > 0)
                        content = content.Substring(secondDashes + 3).TrimStart();
                }

                PatientSynthesisText = content;
            }
            catch
            {
                PatientSynthesisText = "";
            }
        }

        /// <summary>
        /// Charge les suggestions de Med pour le patient
        /// </summary>
        private void LoadSuggestionsForPatient(PatientIndexEntry patient)
        {
            // Aucune suggestion tant que le service Med n'est pas branché : la carte
            // « Points à évoquer » affichait un texte fictif, retirée le 22/09/2026.
            Suggestions.Clear();
        }

        /// <summary>
        /// Sauvegarde la note de consultation
        /// </summary>
        private System.Threading.Tasks.Task SaveNoteAsync()
        {
            if (CurrentPatient == null || string.IsNullOrWhiteSpace(NoteContent))
                return System.Threading.Tasks.Task.CompletedTask;

            // TODO: Connecter au service de stockage
            System.Diagnostics.Debug.WriteLine($"[ConsultationMode] Sauvegarde note pour {PatientDisplayName}");
            return System.Threading.Tasks.Task.CompletedTask;
        }

        /// <summary>
        /// Données placeholder pour tester l'UI
        /// </summary>
        private void LoadPlaceholderData()
        {
            // Checklist de test
            ChecklistItems.Add(new ChecklistItem { Text = "Évolution depuis dernier RDV", Source = "auto" });
            ChecklistItems.Add(new ChecklistItem { Text = "Tolérance traitement", Source = "auto" });
            ChecklistItems.Add(new ChecklistItem { Text = "Situation scolaire", Source = "auto" });
            ChecklistItems.Add(new ChecklistItem { Text = "Qualité du sommeil", Source = "auto" });

            // Initialiser le Cockpit conversationnel Med
            InitializeCockpitFlow();
        }

        #region Cockpit Med Interaction Logic

        /// <summary>
        /// Initialise le flux de conversation du cockpit selon le patient actif
        /// </summary>
        public void InitializeCockpitFlow()
        {
            CockpitMessages.Clear();

            string nomPatient = CurrentPatient != null 
                ? $"{CurrentPatient.Nom} {CurrentPatient.Prenom}".Trim() 
                : "Tao DALMAU";

            var msgSecretaire = new MedCockpitMessage
            {
                Role = MedRole.Secretaire,
                Content = $"{nomPatient} (09h00) est annoncé en salle d'attente.\nSouhaitez-vous faire entrer le patient en consultation ?",
                Timestamp = DateTime.Now
            };

            msgSecretaire.Actions.Add(new MedCockpitAction
            {
                Label = "✅ Présent / Entré",
                ActionKey = "patient_present",
                StyleVariant = "Success"
            });
            msgSecretaire.Actions.Add(new MedCockpitAction
            {
                Label = "❌ Absent",
                ActionKey = "patient_absent",
                StyleVariant = "Danger"
            });
            msgSecretaire.Actions.Add(new MedCockpitAction
            {
                Label = "⏱️ En retard (10 min)",
                ActionKey = "patient_retard",
                StyleVariant = "Warning"
            });
            msgSecretaire.NotifyActionsChanged();

            CockpitMessages.Add(msgSecretaire);
        }

        /// <summary>
        /// Exécute une action rapide du cockpit Med (clic sur un chip Oui/Non, Présent/Absent, etc.)
        /// </summary>
        private void ExecuteCockpitAction(MedCockpitAction action)
        {
            if (action == null) return;
            action.IsEnabled = false;

            string nomPatient = CurrentPatient != null 
                ? $"{CurrentPatient.Nom} {CurrentPatient.Prenom}".Trim() 
                : "Tao DALMAU";

            switch (action.ActionKey)
            {
                case "patient_present":
                {
                    CockpitMessages.Add(new MedCockpitMessage
                    {
                        Role = MedRole.Praticien,
                        Content = $"✅ {nomPatient} est présent et installé.",
                        Timestamp = DateTime.Now
                    });

                    CockpitMessages.Add(new MedCockpitMessage
                    {
                        Role = MedRole.Secretaire,
                        Content = $"Rendez-vous validé. Dossier de {nomPatient} actif et verrouillé.",
                        Timestamp = DateTime.Now
                    });

                    var msgInterne = new MedCockpitMessage
                    {
                        Role = MedRole.Interne,
                        Content = $"📋 Dossier {nomPatient} (6 ans) :\n• Motif : Suivi TDAH & réévaluation posologique.\n• Antécédent : Ritaline LP 20mg le matin depuis 3 mois.\n• Points clés : Contrôler appétit/poids, sommeil (heure d'endormissement) et retour de l'école.",
                        Timestamp = DateTime.Now
                    };
                    msgInterne.Actions.Add(new MedCockpitAction
                    {
                        Label = "📂 Consulter note précédente",
                        ActionKey = "view_last_note",
                        StyleVariant = "Primary"
                    });
                    msgInterne.Actions.Add(new MedCockpitAction
                    {
                        Label = "⚖️ Constantes (Poids/Taille/TA)",
                        ActionKey = "suggest_constantes",
                        StyleVariant = "Secondary"
                    });
                    msgInterne.Actions.Add(new MedCockpitAction
                    {
                        Label = "🩺 Débuter la consultation",
                        ActionKey = "start_consultation",
                        StyleVariant = "Success"
                    });
                    msgInterne.NotifyActionsChanged();
                    CockpitMessages.Add(msgInterne);
                    break;
                }

                case "start_consultation":
                {
                    DebuterSeanceAutomatiqueCommand?.Execute(null);
                    CockpitMessages.Add(new MedCockpitMessage
                    {
                        Role = MedRole.Confrere,
                        Content = "Entretien démarré. Dès que vous activez la dictée au micro, l'écoute d'ambiance se coupe automatiquement pour libérer 100% de la puissance pour Whisper.",
                        Timestamp = DateTime.Now
                    });
                    break;
                }

                case "patient_absent":
                {
                    CockpitMessages.Add(new MedCockpitMessage
                    {
                        Role = MedRole.Praticien,
                        Content = $"❌ {nomPatient} ne s'est pas présenté au rendez-vous.",
                        Timestamp = DateTime.Now
                    });

                    _ = CreerEvenementDossierAsync("absent", $"Le patient {nomPatient} ne s'est pas présenté au rendez-vous.");

                    var msgSecr = new MedCockpitMessage
                    {
                        Role = MedRole.Secretaire,
                        Content = $"Créneau de {nomPatient} marqué non honoré et enregistré dans le dossier patient (sans impacter le nombre de consultations). Que souhaitez-vous faire ?",
                        Timestamp = DateTime.Now
                    };
                    msgSecr.Actions.Add(new MedCockpitAction
                    {
                        Label = "📅 Reprogrammer sur l'agenda",
                        ActionKey = "reschedule_rdv",
                        StyleVariant = "Primary"
                    });
                    msgSecr.Actions.Add(new MedCockpitAction
                    {
                        Label = "✉️ Archiver sans relance",
                        ActionKey = "close_absent",
                        StyleVariant = "Secondary"
                    });
                    msgSecr.NotifyActionsChanged();
                    CockpitMessages.Add(msgSecr);
                    break;
                }

                case "patient_retard":
                {
                    CockpitMessages.Add(new MedCockpitMessage
                    {
                        Role = MedRole.Praticien,
                        Content = "⏱️ Le patient est signalé en retard de 10 minutes.",
                        Timestamp = DateTime.Now
                    });

                    CockpitMessages.Add(new MedCockpitMessage
                    {
                        Role = MedRole.Secretaire,
                        Content = "Créneau maintenu en attente. Dossier prêt dès son entrée.",
                        Timestamp = DateTime.Now
                    });
                    break;
                }

                case "view_last_note":
                {
                    ActiveDossierTab = DossierTab.Synthese;
                    CockpitMessages.Add(new MedCockpitMessage
                    {
                        Role = MedRole.Interne,
                        Content = "Synthèse et historique du patient affichés dans le dossier à droite.",
                        Timestamp = DateTime.Now
                    });
                    break;
                }

                case "suggest_constantes":
                {
                    CockpitMessages.Add(new MedCockpitMessage
                    {
                        Role = MedRole.Interne,
                        Content = "Dernières constantes enregistrées (12/06) : Poids = 21.4 kg (M+0.5 DS), FC = 84 bpm, TA = 100/65 mmHg.",
                        Timestamp = DateTime.Now
                    });
                    break;
                }

                case "ack_ready":
                {
                    CockpitMessages.Add(new MedCockpitMessage
                    {
                        Role = MedRole.Confrere,
                        Content = "Entretien démarré. Dès que vous activez la dictée au micro, l'écoute d'ambiance se coupe automatiquement pour libérer 100% de la puissance pour Whisper.",
                        Timestamp = DateTime.Now
                    });
                    break;
                }

                case "reschedule_rdv":
                {
                    CockpitMessages.Add(new MedCockpitMessage
                    {
                        Role = MedRole.Secretaire,
                        Content = "Demande de reprogrammation enregistrée pour transmission au secrétariat.",
                        Timestamp = DateTime.Now
                    });
                    break;
                }

                case "close_absent":
                {
                    CockpitMessages.Add(new MedCockpitMessage
                    {
                        Role = MedRole.Secretaire,
                        Content = "Absence archivée dans le dossier administratif.",
                        Timestamp = DateTime.Now
                    });
                    break;
                }

                case "copy_to_note":
                {
                    if (!string.IsNullOrWhiteSpace(action.Payload as string))
                    {
                        NoteContent += (string.IsNullOrWhiteSpace(NoteContent) ? "" : "\n") + action.Payload;
                    }
                    CockpitMessages.Add(new MedCockpitMessage
                    {
                        Role = MedRole.Med,
                        Content = "Éléments ajoutés à la note en cours.",
                        Timestamp = DateTime.Now
                    });
                    break;
                }

                case "draft_letter_medecin":
                {
                    MedMode = MedConsultationMode.Suggestions;

                    CockpitMessages.Add(new MedCockpitMessage
                    {
                        Role = MedRole.Praticien,
                        Content = "Préparer un courrier pour le médecin traitant.",
                        Timestamp = DateTime.Now
                    });

                    var msgLtr = new MedCockpitMessage
                    {
                        Role = MedRole.Interne,
                        Content = $"✉️ Courrier médecin traitant généré pour {nomPatient} :\n« Cher confrère, j'ai revu ce jour {nomPatient}. L'examen clinique et les échelles confirment une bonne réponse thérapeutique. Conduite à tenir : poursuite du traitement et bilan psychomoteur en cours. »",
                        Timestamp = DateTime.Now
                    };
                    msgLtr.Actions.Add(new MedCockpitAction
                    {
                        Label = "📋 Insérer dans la note",
                        ActionKey = "copy_to_note",
                        Payload = $"Courrier médecin traitant : suivi {nomPatient}, réponse clinique favorable, poursuite de la prise en charge.",
                        StyleVariant = "Primary"
                    });
                    msgLtr.Actions.Add(new MedCockpitAction
                    {
                        Label = "📂 Voir onglet Documents",
                        ActionKey = "view_docs",
                        StyleVariant = "Secondary"
                    });
                    msgLtr.NotifyActionsChanged();
                    CockpitMessages.Add(msgLtr);
                    break;
                }

                case "draft_amenagements_ecole":
                {
                    MedMode = MedConsultationMode.Suggestions;

                    CockpitMessages.Add(new MedCockpitMessage
                    {
                        Role = MedRole.Praticien,
                        Content = "Générer les préconisations d'aménagements scolaires (PAP/PPS).",
                        Timestamp = DateTime.Now
                    });

                    var msgPap = new MedCockpitMessage
                    {
                        Role = MedRole.Interne,
                        Content = $"🏫 Préconisations pédagogiques et scolaires pour {nomPatient} :\n• Tiers-temps pour les évaluations écrites\n• Fractionnement des consignes et vérification de la compréhension\n• Place devant, proche de l'enseignant et loin des distractions\n• Clémence pour le soin et valorisation de l'engagement",
                        Timestamp = DateTime.Now
                    };
                    msgPap.Actions.Add(new MedCockpitAction
                    {
                        Label = "📋 Insérer dans la note",
                        ActionKey = "copy_to_note",
                        Payload = "Aménagements scolaires (PAP/PPS) : Tiers-temps, consignes fractionnées, placement stratégique, clémence soin.",
                        StyleVariant = "Primary"
                    });
                    msgPap.NotifyActionsChanged();
                    CockpitMessages.Add(msgPap);
                    break;
                }

                case "open_demarche_mdph":
                {
                    MedMode = MedConsultationMode.Suggestions;

                    CockpitMessages.Add(new MedCockpitMessage
                    {
                        Role = MedRole.Praticien,
                        Content = "Initier le dossier MDPH (CERFA 15695*01).",
                        Timestamp = DateTime.Now
                    });

                    var msgMdph = new MedCockpitMessage
                    {
                        Role = MedRole.Secretaire,
                        Content = $"📋 Volet médical MDPH préparé pour {nomPatient} : retentissement sur les apprentissages et l'autonomie documenté.",
                        Timestamp = DateTime.Now
                    };
                    msgMdph.Actions.Add(new MedCockpitAction
                    {
                        Label = "📂 Ouvrir onglet Administratif",
                        ActionKey = "view_admin",
                        StyleVariant = "Primary"
                    });
                    msgMdph.NotifyActionsChanged();
                    CockpitMessages.Add(msgMdph);
                    break;
                }

                case "view_docs":
                {
                    ActiveDossierTab = DossierTab.Documents;
                    break;
                }

                case "view_admin":
                {
                    ActiveDossierTab = DossierTab.Administratif;
                    break;
                }

                default:
                {
                    CockpitMessages.Add(new MedCockpitMessage
                    {
                        Role = MedRole.Med,
                        Content = $"Option \"{action.Label}\" enregistrée.",
                        Timestamp = DateTime.Now
                    });
                    break;
                }
            }
        }

        /// <summary>
        /// Traite l'envoi d'une question ou réponse libre posée à Med dans le cockpit
        /// </summary>
        private void SendCockpitMessage()
        {
            if (string.IsNullOrWhiteSpace(CockpitInputText)) return;

            string question = CockpitInputText.Trim();
            CockpitInputText = "";

            CockpitMessages.Add(new MedCockpitMessage
            {
                Role = MedRole.Praticien,
                Content = question,
                Timestamp = DateTime.Now
            });

            string qLower = question.ToLowerInvariant();
            if (qLower.Contains("posologie") || qLower.Contains("dose") || qLower.Contains("mg"))
            {
                var rep = new MedCockpitMessage
                {
                    Role = MedRole.Confrere,
                    Content = "Méthylphénidate LP : initiation 10-20 mg/jour le matin. Titration hebdomadaire par paliers de 10 mg. Dose max recommandée : 1 mg/kg/j (ou 60 mg/j). Surveillance : tension artérielle, fréquence cardiaque, courbe de poids.",
                    Timestamp = DateTime.Now
                };
                rep.Actions.Add(new MedCockpitAction
                {
                    Label = "📋 Insérer dans la note",
                    ActionKey = "copy_to_note",
                    Payload = "Posologie MPH : initiation 10-20 mg/j matin, palier hebdo 10 mg. Max 1 mg/kg/j. Contrôle TA/FC/Poids.",
                    StyleVariant = "Primary"
                });
                rep.NotifyActionsChanged();
                CockpitMessages.Add(rep);
            }
            else if (qLower.Contains("sommeil") || qLower.Contains("dort") || qLower.Contains("reveil") || qLower.Contains("coucher"))
            {
                CockpitMessages.Add(new MedCockpitMessage
                {
                    Role = MedRole.Interne,
                    Content = "Si difficultés d'endormissement sous MPH : avancer la prise à 7h30-8h00. Éviter toute prise après 14h. Vérifier l'arrêt des écrans 1h avant le coucher. Si insomnie rebelle : réévaluer durée d'action (libération 8h vs 12h) ou mélatonine LP 1-2 mg.",
                    Timestamp = DateTime.Now
                });
            }
            else if (qLower.Contains("poids") || qLower.Contains("appetit") || qLower.Contains("mange") || qLower.Contains("repas"))
            {
                CockpitMessages.Add(new MedCockpitMessage
                {
                    Role = MedRole.Interne,
                    Content = "Anorexie induite au déjeuner fréquente. Conseils hygiéno-diététiques : solide petit-déjeuner protéiné avant la prise du comprimé, collation dense au goûter (fruits secs, laitage) et dîner normal.",
                    Timestamp = DateTime.Now
                });
            }
            else
            {
                var rep = new MedCockpitMessage
                {
                    Role = MedRole.Med,
                    Content = $"Message bien reçu : \"{question}\". Je le garde en mémoire pour la synthèse de cette consultation.",
                    Timestamp = DateTime.Now
                };
                rep.Actions.Add(new MedCockpitAction
                {
                    Label = "👍 Parfait",
                    ActionKey = "ack_general",
                    StyleVariant = "Secondary"
                });
                rep.NotifyActionsChanged();
                CockpitMessages.Add(rep);
            }
        }

        #endregion

        #endregion
    }

    public class QualityIssueViewModel : INotifyPropertyChanged
    {
#pragma warning disable CS0067
        public event PropertyChangedEventHandler? PropertyChanged;
#pragma warning restore CS0067

        private readonly ConsultationModeViewModel _parent;
        public QualityIssue Issue { get; }

        public string Original   => Issue.Original;
        public string Suggestion => Issue.Suggestion;
        public string Reason     => Issue.Reason;
        public string BlockTitle => Issue.BlockTitle;

        public string TypeIcon => Issue.Type switch
        {
            QualityIssueType.Medication => "💊",
            QualityIssueType.Coherence  => "⚠",
            _                           => "❓"
        };

        public ICommand AcceptCommand  { get; }
        public ICommand DismissCommand { get; }

        public QualityIssueViewModel(QualityIssue issue, ConsultationModeViewModel parent)
        {
            Issue   = issue;
            _parent = parent;

            AcceptCommand = new RelayCommand(_ =>
            {
                _parent.ApplyQualityIssue(Issue);
                _parent.DismissQualityIssue(this);
            });

            DismissCommand = new RelayCommand(_ => _parent.DismissQualityIssue(this));
        }
    }

    public class PastInterrogatoireBlock
    {
        public string Title { get; set; } = "";
        public string FreeText { get; set; } = "";
    }

    /// <summary>
    /// Carte d'observation d'une consultation déjà enregistrée, relue puis éventuellement corrigée.
    /// </summary>
    public class PastClinicalCard : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;
        private void Notify(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));

        public string Title { get; set; } = "";

        private List<string> _selectedOptions = new();
        public List<string> SelectedOptions
        {
            get => _selectedOptions;
            set { _selectedOptions = value; Notify(nameof(SelectedOptions)); Notify(nameof(SelectedOption)); Notify(nameof(HasSelection)); }
        }

        public string SelectedOption => SelectedOptions.FirstOrDefault() ?? ""; // compat lecture

        private string _freeText = "";
        public string FreeText
        {
            get => _freeText;
            set { _freeText = value; Notify(nameof(FreeText)); }
        }

        public bool HasSelection => SelectedOptions.Count > 0;

        /// <summary>
        /// Qualificatifs proposables pour cet axe.
        ///
        /// Nouveau champ : jusqu'ici seules les options COCHÉES étaient enregistrées, ce qui suffit
        /// à relire une consultation mais pas à la corriger — on ne peut pas rendre cliquable une
        /// liste qu'on n'a pas. Les notes antérieures n'en ont donc pas, et retombent sur le
        /// catalogue par défaut de l'axe correspondant.
        /// </summary>
        public ObservableCollection<PastClinicalOption> Options { get; } = new();

        /// <summary>Rafraîchit <see cref="SelectedOptions"/> depuis l'état coché des options.</summary>
        public void SyncSelectionDepuisOptions()
        {
            SelectedOptions = Options.Where(o => o.IsSelected).Select(o => o.Label).ToList();
        }
    }

    /// <summary>Un qualificatif proposable, cochable en mode correction.</summary>
    public class PastClinicalOption : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler? PropertyChanged;

        public required string Label { get; init; }

        private bool _isSelected;
        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected == value) return;
                _isSelected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
                Change?.Invoke();
            }
        }

        /// <summary>Prévient la carte porteuse pour qu'elle recalcule sa sélection.</summary>
        public Action? Change { get; set; }
    }
}
