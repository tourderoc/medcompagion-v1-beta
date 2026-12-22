using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using MedCompanion.Dialogs;
using MedCompanion.Models;
using MedCompanion.Services;
using MedCompanion.Services.Consultation;
using MedCompanion.Services.Evaluations;
using MedCompanion.Services.Synthesis;
using MedCompanion.Services.Therapeutique;
using MedCompanion.Services.LLM;
using MedCompanion.Services.Urgence;
using MedCompanion.ViewModels;
using Microsoft.Win32;

namespace MedCompanion.Views.Consultation
{
    public partial class ConsultationModeControl : UserControl
    {
        private ConsultationModeViewModel? _viewModel;

        /// <summary>
        /// Affectation modèle-par-étape, posée avant ou après Initialize selon l'ordre de
        /// construction de MainWindow. Conservée ici pour être transmise au ViewModel dès qu'il
        /// existe, plutôt que d'allonger encore la signature d'Initialize.
        /// </summary>
        private Services.LLM.EtapeModeleService? _etapeModelesEnAttente;

        public void SetEtapeModeles(Services.LLM.EtapeModeleService service)
        {
            _etapeModelesEnAttente = service;
            _viewModel ??= DataContext as ConsultationModeViewModel;
            _viewModel?.InjectEtapeModeles(service);
        }
        private DocumentService? _documentService;
        private ScannerService? _scannerService;
        private Services.Sam.SamEcouteService? _samEcoute;
        private Services.Sam.SamStockageService? _samStockage;
        private AttestationService? _attestationService;
        private Services.Sam.SamBrouillon? _propositionSamActive;
        private int _samNbAnticipationsActives;
        private int _samNbBrouillonsPatient;

        /// <summary>
        /// Émis dès qu'une note du mode Consultation est sauvegardée dans le dossier patient.
        /// MainWindow s'abonne pour rafraîchir la liste de notes du mode Console.
        /// </summary>
        public event EventHandler? NoteSavedToPatient;

        /// <summary>
        /// Émis après qu'un PDF de restitution 1er entretien est sauvegardé.
        /// Payload : chemin complet du PDF. MainWindow l'enregistre dans le panel DOCUMENTS.
        /// </summary>
        public event EventHandler<string>? RestitutionPdfSavedToPatient;

        /// <summary>
        /// Émis quand un patient est choisi dans le drawer « Consultations récentes ».
        /// MainWindow s'abonne pour exécuter sa sélection patient complète (en-tête + panneaux).
        /// </summary>
        public event EventHandler<PatientIndexEntry>? PatientSwitchRequested;

        public ConsultationModeControl()
        {
            InitializeComponent();
            _viewModel = DataContext as ConsultationModeViewModel;
            DataContextChanged += (_, _) => WireViewModelEvents();
            IsVisibleChanged += (_, _) => _samEcoute?.DefinirModeConsultationVisible(IsVisible);
            WireViewModelEvents();
        }

        private void WireViewModelEvents()
        {
            var vm = DataContext as ConsultationModeViewModel;
            if (vm == null) return;
            vm.NoteSavedToPatient -= OnViewModelNoteSaved;
            vm.NoteSavedToPatient += OnViewModelNoteSaved;
            vm.RestitutionPdfSavedToPatient -= OnRestitutionPdfSaved;
            vm.RestitutionPdfSavedToPatient += OnRestitutionPdfSaved;
            vm.PatientSwitchRequested -= OnPatientSwitchRequested;
            vm.PatientSwitchRequested += OnPatientSwitchRequested;
            if (vm.CockpitMessages != null)
            {
                vm.CockpitMessages.CollectionChanged -= OnCockpitMessagesChanged;
                vm.CockpitMessages.CollectionChanged += OnCockpitMessagesChanged;
            }
        }

        private void OnCockpitMessagesChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Add)
            {
                Dispatcher.BeginInvoke(() => CockpitScrollViewer?.ScrollToBottom());
            }
        }

        private void OnViewModelNoteSaved(object? sender, EventArgs e)
        {
            _samEcoute?.SignalerNoteEnregistree();
            NoteSavedToPatient?.Invoke(this, EventArgs.Empty);
        }

        private void OnRestitutionPdfSaved(object? sender, string pdfPath)
            => RestitutionPdfSavedToPatient?.Invoke(this, pdfPath);

        private void OnPatientSwitchRequested(object? sender, PatientIndexEntry patient)
            => PatientSwitchRequested?.Invoke(this, patient);

        /// <summary>
        /// Note finale : referme le popup « + Ajouter une section » après le choix.
        /// L'ajout proprement dit est réalisé par AddFinalNoteSectionCommand (binding).
        /// </summary>
        private void AddSection_Click(object sender, RoutedEventArgs e)
        {
            if (AddSectionToggle != null) AddSectionToggle.IsChecked = false;
        }

        public void Initialize(ILLMService llmService, StorageService storageService,
                               WhisperStreamingService? whisperService = null,
                               DocumentService? documentService = null,
                               ScannerService? scannerService = null,
                               PatientIndexService? patientIndex = null,
                               UrgenceDispatcher? urgenceDispatcher = null,
                               UrgenceLogService? urgenceLogService = null,
                               EvaluationPhaseService? evaluationPhaseService = null,
                               SyntheseGlobaleService? syntheseGlobaleService = null,
                               SyntheseGlobaleSuggesterService? syntheseGlobaleSuggester = null,
                               SynthesisWeightTracker? synthesisWeightTracker = null,
                               SyntheseGlobaleRelectureService? syntheseGlobaleRelecteur = null,
                               ProjetTherapeutiqueService? projetTherapeutiqueService = null)
        {
            _viewModel ??= DataContext as ConsultationModeViewModel;
            _viewModel?.InjectServices(llmService, storageService, whisperService);
            if (_etapeModelesEnAttente != null)
                _viewModel?.InjectEtapeModeles(_etapeModelesEnAttente);
            if (patientIndex != null)
                _viewModel?.InjectPatientIndex(patientIndex);
            if (urgenceDispatcher != null && urgenceLogService != null)
                _viewModel?.InjectUrgenceDispatcher(urgenceDispatcher, urgenceLogService);
            if (evaluationPhaseService != null)
                _viewModel?.InjectEvaluationServices(evaluationPhaseService);
            if (syntheseGlobaleService != null)
                _viewModel?.InjectSyntheseGlobaleService(syntheseGlobaleService, syntheseGlobaleSuggester, synthesisWeightTracker, syntheseGlobaleRelecteur);
            if (projetTherapeutiqueService != null)
                _viewModel?.InjectProjetTherapeutiqueService(projetTherapeutiqueService);
            _documentService = documentService;
            _scannerService = scannerService;
        }

        public void LoadPatient(PatientIndexEntry patient)
        {
            _viewModel ??= DataContext as ConsultationModeViewModel;
            _viewModel?.LoadPatient(patient);
            _samEcoute?.OuvrirPatient(patient);
            RafraichirBrouillonsSam(patient);
        }

        public void SetViewState(ConsultationViewState state)
        {
            _viewModel ??= DataContext as ConsultationModeViewModel;
            if (_viewModel != null)
                _viewModel.CurrentState = state;
        }

        public ConsultationModeViewModel? GetViewModel() => _viewModel;

        // ── Handlers ─────────────────────────────────────────────────────────

        private void NewConsultationBtn_Click(object sender, RoutedEventArgs e)
        {
            _viewModel ??= DataContext as ConsultationModeViewModel;
            if (_viewModel == null) return;

            var menu = new ContextMenu();

            // Menu épuré :
            //  - Nouveau dossier (0 consultation dans Med) : 1ère consultation ET consultation de suivi
            //    (pour les patients déjà suivis avant Med).
            //  - Sinon : consultation de suivi uniquement.
            if (_viewModel.TotalConsultationsCount == 0)
            {
                var premiere = new MenuItem { Header = "🩺  Débuter 1ère consultation" };
                premiere.Click += (_, _) => _viewModel.NewConsultationCommand.Execute("premiere");
                menu.Items.Add(premiere);
            }

            var suivi = new MenuItem { Header = "🔄  Débuter consultation de suivi" };
            suivi.Click += (_, _) => _viewModel.NewConsultationCommand.Execute("suivi");
            menu.Items.Add(suivi);

            menu.PlacementTarget = sender as UIElement;
            menu.Placement       = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.IsOpen          = true;
        }

        private void ImportTxtBtn_Click(object sender, RoutedEventArgs e)
        {
            _viewModel ??= DataContext as ConsultationModeViewModel;
            if (_viewModel == null) return;

            var dlg = new OpenFileDialog
            {
                Title       = "Importer une transcription",
                Filter      = "Fichiers texte (*.txt)|*.txt|Tous les fichiers (*.*)|*.*",
                Multiselect = false
            };

            if (dlg.ShowDialog() != true) return;

            try
            {
                _viewModel.TranscriptionInput = File.ReadAllText(dlg.FileName, System.Text.Encoding.UTF8);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Erreur lecture fichier : {ex.Message}", "Erreur",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void ImportSuiviTxtBtn_Click(object sender, RoutedEventArgs e)
        {
            _viewModel ??= DataContext as ConsultationModeViewModel;
            if (_viewModel == null) return;

            var dlg = new OpenFileDialog
            {
                Title       = "Importer une transcription",
                Filter      = "Fichiers texte (*.txt)|*.txt|Tous les fichiers (*.*)|*.*",
                Multiselect = false
            };

            if (dlg.ShowDialog() != true) return;

            try
            {
                _viewModel.Suivi.Transcription = File.ReadAllText(dlg.FileName, System.Text.Encoding.UTF8);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Erreur lecture fichier : {ex.Message}", "Erreur",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void VocabBtn_Click(object sender, RoutedEventArgs e)
        {
            var vocabService = new WhisperVocabService();
            var dialog = new WhisperVocabDialog(vocabService)
            {
                Owner = Window.GetWindow(this)
            };
            dialog.ShowDialog();
        }

        // Rafraîchit la liste des micros détectés à l'ouverture du menu (un micro USB
        // peut avoir été branché/débranché depuis le dernier rafraîchissement).
        private void MicrophoneComboBox_DropDownOpened(object sender, EventArgs e)
        {
            _viewModel ??= DataContext as ConsultationModeViewModel;
            _viewModel?.RefreshAvailableMicrophones();
        }

        // ── Documents Importés (V0d) ──────────────────────────────────────────

        private async void ImportDocBtn_Click(object sender, RoutedEventArgs e)
        {
            _viewModel ??= DataContext as ConsultationModeViewModel;
            if (_viewModel == null || _documentService == null || _viewModel.CurrentPatient == null)
            {
                MessageBox.Show("Services non disponibles ou aucun patient sélectionné.", "Information",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var dlg = new OpenFileDialog
            {
                Title = "Importer un document (bilan, rapport...)",
                Filter = "Tous les documents|*.pdf;*.docx;*.doc;*.jpg;*.jpeg;*.png;*.txt|" +
                         "PDF|*.pdf|Word|*.docx;*.doc|Images|*.jpg;*.jpeg;*.png|Texte|*.txt",
                Multiselect = false
            };

            if (dlg.ShowDialog() != true) return;

            _viewModel.SynthesisStatusMessage = "⏳ Import et analyse du document...";
            _viewModel.IsImportingDocument = true;

            try
            {
                var (success, document, message) = await _documentService.ImportDocumentAsync(
                    dlg.FileName,
                    _viewModel.CurrentPatient.NomComplet);

                if (success && document != null)
                {
                    var importedDoc = new ImportedConsultationDocument
                    {
                        FileName = document.FileName,
                        FilePath = document.FilePath ?? dlg.FileName,
                        DocumentSynthesis = document.Summary ?? "",
                        Category = document.Category ?? "Documents",
                        Weight = 0.6
                    };

                    _viewModel.ImportedDocuments.Add(importedDoc);
                    _viewModel.SynthesisStatusMessage = $"✅ Document importé: {document.FileName}";
                }
                else
                {
                    _viewModel.SynthesisStatusMessage = $"❌ Erreur import: {message}";
                }
            }
            catch (Exception ex)
            {
                _viewModel.SynthesisStatusMessage = $"❌ Erreur: {ex.Message}";
            }
            finally
            {
                _viewModel.IsImportingDocument = false;
            }
        }

        private async void ScannerBtn_Click(object sender, RoutedEventArgs e)
        {
            _viewModel ??= DataContext as ConsultationModeViewModel;
            if (_viewModel == null || _scannerService == null || _documentService == null || _viewModel.CurrentPatient == null)
            {
                MessageBox.Show("Services de scan non disponibles ou aucun patient sélectionné.", "Information",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var scanDialog = new ScanDocumentDialog(_scannerService)
            {
                Owner = Window.GetWindow(this)
            };

            if (scanDialog.ShowDialog() != true || string.IsNullOrEmpty(scanDialog.ScannedFilePath))
                return;

            _viewModel.SynthesisStatusMessage = "⏳ Analyse du document scanné...";
            _viewModel.IsImportingDocument = true;

            try
            {
                var (success, document, message) = await _documentService.ImportDocumentAsync(
                    scanDialog.ScannedFilePath,
                    _viewModel.CurrentPatient.NomComplet);

                if (success && document != null)
                {
                    var importedDoc = new ImportedConsultationDocument
                    {
                        FileName = document.FileName,
                        FilePath = document.FilePath ?? scanDialog.ScannedFilePath,
                        DocumentSynthesis = document.Summary ?? "",
                        Category = document.Category ?? "Documents",
                        Weight = 0.7
                    };

                    _viewModel.ImportedDocuments.Add(importedDoc);
                    _viewModel.SynthesisStatusMessage = $"✅ Document scanné: {document.FileName}";

                    // Nettoyer le fichier temporaire de scan
                    try
                    {
                        var tempFolder = Path.GetDirectoryName(scanDialog.ScannedFilePath);
                        if (tempFolder != null && tempFolder.Contains("MedCompanion_Scans"))
                            Directory.Delete(tempFolder, true);
                    }
                    catch { }
                }
                else
                {
                    _viewModel.SynthesisStatusMessage = $"❌ Erreur scan: {message}";
                }
            }
            catch (Exception ex)
            {
                _viewModel.SynthesisStatusMessage = $"❌ Erreur: {ex.Message}";
            }
            finally
            {
                _viewModel.IsImportingDocument = false;
            }
        }

        // Clinical Observations : sélection des chips gérée par MVVM via SelectOptionCommand
        // sur ClinicalObservationCard. Plus de code-behind fragile basé sur le visual tree.

        // ── Documents globaux via la zone Med (Suggestions) ──────────────────
        // Action transverse : disponible quel que soit le mode (1ère consult, suivi, hub).
        // L'IA classe automatiquement le document (Bilan vs Document) et le range
        // dans le bon sous-dossier patient.

        /// <summary>
        /// Auto-sauvegarde la synthèse du document importé sous forme de fichier markdown.
        /// Format identique à celui du mode Console (documents/syntheses_documents/{nom}_synthese_{stamp}.md)
        /// pour que les deux modes voient la même donnée.
        /// </summary>
        private static void SaveDocumentSynthesisToDisk(string nomComplet, MedCompanion.Models.PatientDocument document, string synthesisText)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(synthesisText)) return;

                var pathService = new MedCompanion.Services.PathService();
                var documentsDir = pathService.GetDocumentsDirectory(nomComplet);
                var syntheseDir = Path.Combine(documentsDir, "syntheses_documents");
                Directory.CreateDirectory(syntheseDir);

                var originalFileName = Path.GetFileNameWithoutExtension(document.FileName);
                var timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                var syntheseFileName = $"{originalFileName}_synthese_{timestamp}.md";
                var synthesePath = Path.Combine(syntheseDir, syntheseFileName);

                var syntheseContent = $@"---
document_original: {document.FileName}
date_synthese: {DateTime.Now:dd/MM/yyyy HH:mm:ss}
patient: {nomComplet}
categorie: {document.Category ?? "Documents"}
---

{synthesisText}
";
                File.WriteAllText(synthesePath, syntheseContent, System.Text.Encoding.UTF8);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[MedDocSynthesis] Erreur sauvegarde synthèse: {ex.Message}");
            }
        }

        /// <summary>
        /// Génère la synthèse détaillée d'un document (même méthode que le bouton "Générer synthèse"
        /// du mode Console : GenerateSingleDocumentSynthesisAsync) afin que la synthèse produite
        /// automatiquement en mode Consultation soit de la même qualité qu'en mode Console.
        /// En cas d'échec, retombe sur le résumé court (document.Summary).
        /// </summary>
        /// <summary>
        /// Poids retenu quand le modèle n'a pas rendu d'évaluation exploitable. Valeur historique,
        /// qui était jusqu'ici appliquée à TOUS les documents.
        /// </summary>
        private const double PoidsDocumentParDefaut = 0.7;

        /// <returns>
        /// La synthèse ET le poids que le modèle lui a attribué (0,0 à 1,0).
        ///
        /// Ce poids était calculé puis jeté : le prompt demande explicitement une évaluation
        /// d'importance — 0,9 pour un bilan psychologique complet, 0,2 pour une pièce administrative
        /// — le service la parsait et la retournait, et l'appelant écrivait 0,7 en dur pour tout le
        /// monde. Un bilan neuropsychologique pesait donc autant qu'un courrier de rappel dans la
        /// Synthèse Initiale.
        /// </returns>
        private async Task<(string synthese, double poids)> GenerateRichDocumentSynthesisAsync(
            MedCompanion.Models.PatientDocument document)
        {
            try
            {
                MedCompanion.Models.PatientMetadata? patientData = _viewModel?.CurrentPatient == null ? null
                    : new MedCompanion.Models.PatientMetadata
                    {
                        Prenom = _viewModel.CurrentPatient.Prenom,
                        Nom = _viewModel.CurrentPatient.Nom
                    };

                var (synthesis, poids) = await _documentService!.GenerateSingleDocumentSynthesisAsync(document, patientData);

                // Un poids nul ou hors bornes signale une évaluation absente ou mal formée, pas un
                // document sans intérêt : on retombe alors sur la valeur par défaut plutôt que
                // d'annuler silencieusement l'influence du document.
                var poidsRetenu = poids > 0 && poids <= 1.0 ? poids : PoidsDocumentParDefaut;

                return (string.IsNullOrWhiteSpace(synthesis) ? (document.Summary ?? "") : synthesis, poidsRetenu);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[MedDocSynthesis] Erreur génération synthèse détaillée: {ex.Message}");
                return (document.Summary ?? "", PoidsDocumentParDefaut);
            }
        }

        // ── Courriers (PLAN_COURRIERS_CONSULTATION.md) ──────────────────────

        private CourrierViewModel? _courrier;

        /// <summary>Un courrier vient d'être enregistré : MainWindow rafraîchit l'onglet Courriers de la Console.</summary>
        public event EventHandler? CourrierSavedToPatient;

        /// <summary>Un courrier (.docx) est à ajouter aux pièces jointes de Pilotage.</summary>
        public event EventHandler<string>? CourrierPilotageRequested;

        public void InitializeCourriers(LetterService letterService, ILLMService llm, DocxToPdfService docxToPdf, PathService pathService,
                                        WhisperStreamingService? whisper = null, LetterRatingService? notes = null)
        {
            // La dictée du courrier : le Whisper partagé, comme le poste de Med. Il refuse s'il
            // sert déjà à la dictée de la consultation.
            _courrier = new CourrierViewModel(
                new Services.Courriers.CourriersTypesService(pathService),
                new Services.Courriers.CourrierRedactionService(llm, _etapeModelesEnAttente),
                letterService, docxToPdf,
                whisper != null ? new Services.Voice.WhisperVoiceInputService(whisper) : null,
                notes);
            _courrier.CourrierNote += (_, _) => _ = _viewModel?.ActualiserCourriersANoterAsync();

            // La mémoire courrier (étape 5) : lue à chaque rédaction personnalisée, mise à jour le soir.
            if (notes != null)
            {
                var racineDocuments = Path.GetDirectoryName(pathService.GetBasePatientsDirectory()) ?? pathService.GetBasePatientsDirectory();
                MemoireCourrier = new Services.Courriers.MemoireCourrierService(racineDocuments, notes, llm, _etapeModelesEnAttente);
                _courrier.Memoire = MemoireCourrier;
            }
            _courrier.CourrierEnregistre += (_, _) =>
            {
                _viewModel?.LoadCourriersDossier(); // l'intercalaire Courriers du dossier bleu
                CourrierSavedToPatient?.Invoke(this, EventArgs.Empty);
            };
            _viewModel ??= DataContext as ConsultationModeViewModel;
            _viewModel?.InjectCourrierServices(letterService, docxToPdf, notes);
            if (_viewModel != null)
            {
                _viewModel.CourrierSupprime += (_, _) => CourrierSavedToPatient?.Invoke(this, EventArgs.Empty);
                _viewModel.ModifierCourrierDemande += (_, item) =>
                {
                    if (_viewModel.CurrentPatient is not { } patient || _courrier == null) return;
                    if (!_courrier.Ouvrir(patient)) return;
                    _courrier.OuvrirExistant(item);
                    CourrierOverlay.Visibility = Visibility.Visible;
                    CourrierOverlay.Focus();
                };
            }
            _courrier.EnvoiPilotageDemande += (_, docx) => CourrierPilotageRequested?.Invoke(this, docx);
            _courrier.FermetureDemandee += (_, _) => CourrierOverlay.Visibility = Visibility.Collapsed;
            CourrierOverlay.DataContext = _courrier;
        }

        /// <summary>La mémoire courrier, créée par InitializeCourriers ; MainWindow y branche le déclencheur du soir.</summary>
        public Services.Courriers.MemoireCourrierService? MemoireCourrier { get; private set; }

        /// <summary>Le déclencheur du soir (posé par MainWindow) : sert aussi à « Apprendre maintenant ».</summary>
        public Services.Courriers.PlanificateurApprentissage? PlanificateurApprentissage { get; set; }

        /// <summary>Une rédaction de courrier est en cours : l'apprentissage du soir attend.</summary>
        public bool CourrierOccupe => _courrier?.IsBusy == true;

        private void MedMemoireCourrierBtn_Click(object sender, RoutedEventArgs e)
        {
            if (MemoireCourrier == null) return;
            var planificateur = PlanificateurApprentissage;
            new Courrier.MemoireCourrierWindow(MemoireCourrier,
                planificateur == null ? null : () => planificateur.LancerAsync("à la demande du médecin"))
            {
                Owner = Window.GetWindow(this)
            }.Show();
        }

        private void MedCourrierBtn_Click(object sender, RoutedEventArgs e)
        {
            _viewModel ??= DataContext as ConsultationModeViewModel;
            var patient = _viewModel?.CurrentPatient;
            if (patient == null || _courrier == null)
            {
                MessageBox.Show(patient == null ? "Veuillez d'abord sélectionner un patient." : "Les courriers ne sont pas prêts.",
                    "Courrier", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (!_courrier.Ouvrir(patient)) return;
            CourrierOverlay.Visibility = Visibility.Visible;
            CourrierOverlay.Focus();
        }

        private void MedInfographiesBtn_Click(object sender, RoutedEventArgs e)
        {
            _viewModel ??= DataContext as ConsultationModeViewModel;
            var patient = _viewModel?.CurrentPatient;
            var fenetre = new Views.Infographies.InfographiesBibliothequeWindow(
                patient?.DirectoryPath, patient?.NomComplet)
            {
                Owner = Window.GetWindow(this)
            };
            fenetre.ShowDialog();
        }

        /// <summary>
        /// Texte illisible à l'import ou au scan : la fenêtre « lire par vision / ranger sans
        /// lecture ». Ouverte sur le fil de l'interface, d'où qu'arrive la question.
        /// </summary>
        private Func<Task<(DocumentService.ChoixIllisible, string)>> QuestionIllisible(string nomFichier)
            => () => Dispatcher.InvokeAsync(() =>
               {
                   if (_viewModel != null) _viewModel.MedDocumentStatus = "Texte illisible : que faire du document ?";
                   var fenetre = new DocumentIllisibleWindow(nomFichier) { Owner = Window.GetWindow(this) };
                   fenetre.ShowDialog();
                   return (fenetre.Choix, fenetre.Categorie);
               }).Task;

        private void StatutImport(string message)
            => Dispatcher.BeginInvoke(() => { if (_viewModel != null) _viewModel.MedDocumentStatus = message; });

        private async void MedImportDocBtn_Click(object sender, RoutedEventArgs e)
        {
            _viewModel ??= DataContext as ConsultationModeViewModel;
            if (_viewModel == null || _documentService == null || _viewModel.CurrentPatient == null)
            {
                MessageBox.Show("Veuillez sélectionner un patient avant d'importer un document.",
                    "Information", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var dlg = new OpenFileDialog
            {
                Title  = "Importer un document du patient (bilan, rapport, courrier…)",
                Filter = "Tous les documents|*.pdf;*.docx;*.doc;*.jpg;*.jpeg;*.png;*.txt|" +
                         "PDF|*.pdf|Word|*.docx;*.doc|Images|*.jpg;*.jpeg;*.png|Texte|*.txt",
                Multiselect = false
            };
            if (dlg.ShowDialog() != true) return;

            _viewModel.MedDocumentStatus = "⏳ Analyse du document en cours…";
            _viewModel.IsImportingDocument = true;
            try
            {
                var (success, document, message) = await _documentService.ImportDocumentAsync(
                    dlg.FileName, _viewModel.CurrentPatient.NomComplet,
                    QuestionIllisible(Path.GetFileName(dlg.FileName)), StatutImport);

                if (success && document != null && document.IsFormulaireCompletion)
                {
                    TraiterFormulaireCompletion(document);
                }
                else if (success && document != null && string.IsNullOrEmpty(document.ExtractedText))
                {
                    // Rangé sans lecture : rien à synthétiser, il ne pèse pas dans les synthèses.
                    _viewModel.LoadPatientBilansFromDisk();
                    _viewModel.LoadPatientDocumentsFromDisk();
                    _viewModel.MedDocumentStatus = $"📁 {document.FileName} → {document.Category} (sans lecture)";
                }
                else if (success && document != null)
                {
                    _viewModel.MedDocumentStatus = "⏳ Génération de la synthèse détaillée…";
                    var (richSynthesis, poidsDocument) = await GenerateRichDocumentSynthesisAsync(document);

                    // Auto-sauvegarde la synthèse du document (compatibilité Console)
                    SaveDocumentSynthesisToDisk(_viewModel.CurrentPatient.NomComplet, document, richSynthesis);

                    // Ajoute aussi à la liste in-memory utile si on entre en Synthèse Initiale après
                    _viewModel.ImportedDocuments.Add(new ImportedConsultationDocument
                    {
                        FileName = document.FileName,
                        FilePath = document.FilePath ?? dlg.FileName,
                        DocumentSynthesis = richSynthesis,
                        Category = document.Category ?? "Documents",
                        // Même évaluation par document que sur le chemin scanner : le mode d'entrée
                        // — import ou scan — ne dit rien de l'importance clinique de la pièce.
                        Weight = poidsDocument
                    });

                    // Rafraîchit les onglets BILANS et DOCS du dossier bleu
                    _viewModel.LoadPatientBilansFromDisk();
                    _viewModel.LoadPatientDocumentsFromDisk();
                    _viewModel.RefreshAdminInfoPublic();

                    _viewModel.MedDocumentStatus = $"✅ {document.FileName} → {document.Category ?? "Documents"} (synthèse auto)";
                }
                else
                {
                    _viewModel.MedDocumentStatus = $"❌ Erreur : {message}";
                }
            }
            catch (Exception ex)
            {
                _viewModel.MedDocumentStatus = $"❌ Erreur : {ex.Message}";
            }
            finally
            {
                _viewModel.IsImportingDocument = false;
            }
        }

        /// <summary>
        /// Le formulaire de complétion revient rempli : on l'archive et on enchaîne sur la lecture
        /// champ par champ, sans synthèse et sans l'ajouter aux documents pondérés.
        ///
        /// Les deux exclusions comptent autant l'une que l'autre. La synthèse ne pourrait décrire
        /// que le gabarit vierge, le manuscrit étant absent de la couche texte. Et la pondération à
        /// 0,7 faisait entrer une pièce purement administrative — téléphones, courriels,
        /// autorisations — dans le calcul de la Synthèse Initiale.
        /// </summary>
        private void TraiterFormulaireCompletion(PatientDocument document, bool autoFill = false)
        {
            if (_viewModel?.CurrentPatient == null) return;

            // Deux feuilles portent le même préfixe de jeton et sont donc reconnues par la même
            // machinerie — mais elles ne se lisent pas pareil. Le questionnaire de cartographie
            // se dépouille par cases cochées ; l'ouvrir avec la saisie champ par champ du
            // formulaire de complétion ne rendrait rien.
            if (string.Equals(document.FormulaireId, "CARTO", StringComparison.OrdinalIgnoreCase))
            {
                _viewModel.MedDocumentStatus = "✅ Questionnaire de cartographie reconnu.";
                _viewModel.LoadPatientDocumentsFromDisk();
                _viewModel.OuvrirDepouillementCartographie(document.FilePath);
                return;
            }

            _viewModel.MedDocumentStatus = "✅ Formulaire reconnu — lecture des champs…";
            _viewModel.LoadPatientDocumentsFromDisk();

            // Le type ET la version viennent du jeton lu à l'import : c'est la version imprimée,
            // pas celle du gabarit courant, qui désigne la géométrie de lecture.
            var saisie = new MedCompanion.Dialogs.FormulaireSaisieDialog(
                document.FilePath, _viewModel.CurrentPatient.DirectoryPath,
                document.FormulaireId, document.FormulaireVersion, document.ExtractedText,
                autoFill: autoFill)
            {
                Owner = Window.GetWindow(this)
            };
            saisie.ShowDialog();

            _viewModel.RefreshAdminInfoPublic();
            _viewModel.MedDocumentStatus = "✅ Formulaire de complétion traité.";
        }

        private async void MedScannerBtn_Click(object sender, RoutedEventArgs e)
        {
            _viewModel ??= DataContext as ConsultationModeViewModel;
            if (_viewModel == null || _scannerService == null || _documentService == null || _viewModel.CurrentPatient == null)
            {
                MessageBox.Show("Scanner non disponible ou patient non sélectionné.",
                    "Information", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var scanDialog = new ScanDocumentDialog(_scannerService) { Owner = Window.GetWindow(this) };
            if (scanDialog.ShowDialog() != true || string.IsNullOrEmpty(scanDialog.ScannedFilePath))
                return;

            _viewModel.MedDocumentStatus = "⏳ Analyse du document scanné…";
            _viewModel.IsImportingDocument = true;
            try
            {
                var (success, document, message) = await _documentService.ImportDocumentAsync(
                    scanDialog.ScannedFilePath, _viewModel.CurrentPatient.NomComplet,
                    QuestionIllisible("le document scanné"), StatutImport);

                if (success && document != null && document.IsFormulaireCompletion)
                {
                    TraiterFormulaireCompletion(document, autoFill: true);
                }
                else if (success && document != null && string.IsNullOrEmpty(document.ExtractedText))
                {
                    // Rangé sans lecture : rien à synthétiser, il ne pèse pas dans les synthèses.
                    _viewModel.LoadPatientBilansFromDisk();
                    _viewModel.LoadPatientDocumentsFromDisk();
                    _viewModel.MedDocumentStatus = $"📁 {document.FileName} → {document.Category} (sans lecture)";
                }
                else if (success && document != null)
                {
                    _viewModel.MedDocumentStatus = "⏳ Génération de la synthèse détaillée…";
                    var (richSynthesis, poidsDocument) = await GenerateRichDocumentSynthesisAsync(document);

                    // Auto-sauvegarde la synthèse du document (compatibilité Console)
                    SaveDocumentSynthesisToDisk(_viewModel.CurrentPatient.NomComplet, document, richSynthesis);

                    _viewModel.ImportedDocuments.Add(new ImportedConsultationDocument
                    {
                        FileName = document.FileName,
                        FilePath = document.FilePath ?? scanDialog.ScannedFilePath,
                        DocumentSynthesis = richSynthesis,
                        Category = document.Category ?? "Documents",
                        // Poids évalué par le modèle sur ce document précis, plutôt qu'un 0,7
                        // uniforme : un bilan psychologique complet et un courrier de rappel ne
                        // doivent pas peser pareil dans la Synthèse Initiale.
                        Weight = poidsDocument
                    });

                    // Rafraîchit les onglets BILANS et DOCS du dossier bleu
                    _viewModel.LoadPatientBilansFromDisk();
                    _viewModel.LoadPatientDocumentsFromDisk();
                    _viewModel.RefreshAdminInfoPublic();

                    _viewModel.MedDocumentStatus = $"✅ {document.FileName} → {document.Category ?? "Documents"} (synthèse auto)";

                    // Nettoyer le fichier temporaire de scan
                    try
                    {
                        var tempFolder = Path.GetDirectoryName(scanDialog.ScannedFilePath);
                        if (tempFolder != null && tempFolder.Contains("MedCompanion_Scans"))
                            Directory.Delete(tempFolder, true);
                    }
                    catch { }
                }
                else
                {
                    _viewModel.MedDocumentStatus = $"❌ Erreur scan : {message}";
                }
            }
            catch (Exception ex)
            {
                _viewModel.MedDocumentStatus = $"❌ Erreur : {ex.Message}";
            }
            finally
            {
                _viewModel.IsImportingDocument = false;
            }
        }

        /// <summary>
        /// Carte 3 du bloc Cartographie : récupérer la feuille remplie par le parent.
        /// Reprend exactement le procédé du formulaire de complétion — <see cref="ScanDocumentDialog"/>,
        /// qui offre le scanner, l'import d'un fichier et la photo.
        ///
        /// Le geste s'accomplit avec la famille dans la pièce : aucun résultat n'est affiché,
        /// aucune analyse n'est lancée. On archive la feuille, on le dit, et c'est tout.
        /// La lecture des réponses viendra après la séance.
        /// </summary>
        private void CartoScanBtn_Click(object sender, RoutedEventArgs e)
        {
            _viewModel ??= DataContext as ConsultationModeViewModel;
            if (_viewModel == null || _scannerService == null || _viewModel.CurrentPatient == null)
            {
                MessageBox.Show("Scanner non disponible ou patient non sélectionné.",
                    "Information", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var dlg = new ScanDocumentDialog(_scannerService) { Owner = Window.GetWindow(this) };
            if (dlg.ShowDialog() != true || string.IsNullOrEmpty(dlg.ScannedFilePath)) return;

            // 1. La feuille est archivée à côté de la fiche de séance…
            _viewModel.EnregistrerScanQuestionnaire(dlg.ScannedFilePath);

            // 2. …et versée aux Documents du dossier bleu, comme le formulaire de complétion.
            //    Elle y devient consultable, et son crayon rouvre le dépouillement.
            _ = ImporterQuestionnaireDansDocumentsAsync(dlg.ScannedFilePath);

            // 3. Ouvre immédiatement la boîte de lecture IA et dépouillement des réponses
            _viewModel.OuvrirDepouillementCartographie(dlg.ScannedFilePath);
        }

        /// <summary>
        /// Verse la feuille scannée dans les Documents du patient, catégorie « Formulaires ».
        ///
        /// Le formulaire est DÉCLARÉ, pas reconnu : l'utilisateur vient de cliquer « Scanner la
        /// feuille remplie » sur la carte Cartographie, il n'y a aucune ambiguïté. Passer par la
        /// reconnaissance de contenu la ferait échouer — une feuille manuscrite scannée n'a pas de
        /// couche texte — et le document finirait classé « bilans », sans son crayon de saisie.
        /// </summary>
        private async System.Threading.Tasks.Task ImporterQuestionnaireDansDocumentsAsync(string scannedPath)
        {
            if (_viewModel?.CurrentPatient == null || _documentService == null) return;

            var def = MedCompanion.Models.FormulairesConnus.Par("CARTO");
            if (def == null) return;

            var (ok, _, message) = await _documentService.ImportFormulaireConnuAsync(
                scannedPath, _viewModel.CurrentPatient.NomComplet, def, def.VersionCourante);

            if (ok) _viewModel.LoadPatientDocumentsFromDisk();
            else    _viewModel.CartographieStatusMessage =
                        $"⚠ Feuille archivée, mais non ajoutée aux Documents : {message}";
        }

        private void CartoDepouillerBtn_Click(object sender, RoutedEventArgs e)
        {
            _viewModel ??= DataContext as ConsultationModeViewModel;
            _viewModel?.OuvrirDepouillementCartographie();
        }

        // ── Séance 3 : feuille environnement ─────────────────────────────────
        // Même enchaînement que la feuille de l'enfant — archivage à côté de la fiche, puis
        // versement aux Documents du dossier bleu.

        private void EnvScanBtn_Click(object sender, RoutedEventArgs e)
        {
            _viewModel ??= DataContext as ConsultationModeViewModel;
            if (_viewModel == null || _scannerService == null || _viewModel.CurrentPatient == null)
            {
                MessageBox.Show("Scanner non disponible ou patient non sélectionné.",
                    "Information", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var dlg = new ScanDocumentDialog(_scannerService) { Owner = Window.GetWindow(this) };
            if (dlg.ShowDialog() != true || string.IsNullOrEmpty(dlg.ScannedFilePath)) return;

            _viewModel.EnregistrerScanFeuilleEnv(dlg.ScannedFilePath);
            _ = ImporterFeuilleEnvDansDocumentsAsync(dlg.ScannedFilePath);
        }

        /// <summary>
        /// Verse la feuille environnement dans les Documents du patient.
        ///
        /// Le formulaire est DÉCLARÉ, pas reconnu : l'utilisateur vient de cliquer « Scanner la
        /// feuille » sur cette carte précise, il n'y a aucune ambiguïté. Passer par la
        /// reconnaissance de contenu échouerait — une feuille manuscrite scannée n'a pas de couche
        /// texte — et le document finirait classé « bilans », sans son crayon de saisie.
        /// </summary>
        private async System.Threading.Tasks.Task ImporterFeuilleEnvDansDocumentsAsync(string scannedPath)
        {
            if (_viewModel?.CurrentPatient == null || _documentService == null) return;

            var def = MedCompanion.Models.FormulairesConnus.Par("CARTOENV");
            if (def == null) return;

            var (ok, _, message) = await _documentService.ImportFormulaireConnuAsync(
                scannedPath, _viewModel.CurrentPatient.NomComplet, def, def.VersionCourante);

            if (ok) _viewModel.LoadPatientDocumentsFromDisk();
            else    _viewModel.FeuilleEnvStatus =
                        $"⚠ Feuille archivée, mais non ajoutée aux Documents : {message}";
        }

        /// <summary>
        /// Étape de numérisation du formulaire parents : le scanner démarre,
        /// la feuille est archivée dans les documents du patient, et la fenêtre de saisie
        /// s'ouvre avec l'auto-remplissage par vision lancé automatiquement.
        /// </summary>
        private async void ScannerFormulaireBtn_Click(object sender, RoutedEventArgs e)
        {
            _viewModel ??= DataContext as ConsultationModeViewModel;

            if (_viewModel?.CurrentPatient == null)
            {
                MessageBox.Show("Aucun patient sélectionné.", "Information",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            if (_scannerService == null)
            {
                MessageBox.Show("Scanner non disponible.", "Information",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var dlg = new ScanDocumentDialog(_scannerService) { Owner = Window.GetWindow(this) };
            if (dlg.ShowDialog() != true || string.IsNullOrEmpty(dlg.ScannedFilePath)) return;

            await ScannerEtDepouillerFormulaireAsync(dlg.ScannedFilePath);
        }

        private async Task ScannerEtDepouillerFormulaireAsync(string scannedPath)
        {
            if (_viewModel?.CurrentPatient == null) return;

            _viewModel.MedDocumentStatus = "⏳ Enregistrement du formulaire scanné…";
            string filePath = scannedPath;

            if (_documentService != null)
            {
                var def = MedCompanion.Models.FormulairesConnus.Par("COMPLETION");
                if (def != null)
                {
                    var (ok, doc, message) = await _documentService.ImportFormulaireConnuAsync(
                        scannedPath, _viewModel.CurrentPatient.NomComplet, def, def.VersionCourante);
                    if (ok && doc != null && !string.IsNullOrEmpty(doc.FilePath))
                    {
                        filePath = doc.FilePath;
                        _viewModel.LoadPatientDocumentsFromDisk();
                    }
                }
            }

            var saisie = new MedCompanion.Dialogs.FormulaireSaisieDialog(
                filePath,
                _viewModel.CurrentPatient.DirectoryPath,
                formulaireId: "COMPLETION",
                version: 2,
                texteExtrait: null,
                autoFill: true)
            {
                Owner = Window.GetWindow(this)
            };

            saisie.ShowDialog();

            _viewModel.LoadPatientDocumentsFromDisk();
            _viewModel.RefreshAdminInfoPublic();
            _viewModel.MedDocumentStatus = "✅ Formulaire parents numérisé et traité.";
        }

        private void EnvDepouillerBtn_Click(object sender, RoutedEventArgs e)
        {
            _viewModel ??= DataContext as ConsultationModeViewModel;
            _viewModel?.OuvrirDepouillementEnv();
        }

        // ── Onglets centraux : Med · Élise · Sam · Actions ────────────────────

        private bool _medExpertInitEnCours;
        private bool _medExpertCharge;

        private void TabMedBtn_Click(object sender, RoutedEventArgs e)
            => SelectionnerOngletCentral("Med");

        private void TabEliseBtn_Click(object sender, RoutedEventArgs e)
            => SelectionnerOngletCentral("Elise");

        private void TabSamBtn_Click(object sender, RoutedEventArgs e)
            => SelectionnerOngletCentral("Sam");

        private void TabActionsBtn_Click(object sender, RoutedEventArgs e)
            => SelectionnerOngletCentral("Actions");

        private void SelectionnerOngletCentral(string onglet)
        {
            if (ActionsTabPanel == null || SamTabPanel == null || EliseTabPanel == null) return;

            bool estMed = onglet == "Med";
            bool estActions = onglet == "Actions";
            bool estSam = onglet == "Sam";
            bool estElise = onglet == "Elise";

            if (CockpitScrollViewer != null)
                CockpitScrollViewer.Visibility = estMed ? Visibility.Collapsed : Visibility.Visible;
            if (MedExpertPanel != null)
                MedExpertPanel.Visibility = estMed ? Visibility.Visible : Visibility.Collapsed;

            ActionsTabPanel.Visibility = estActions ? Visibility.Visible : Visibility.Collapsed;
            ActionsModeSwitchesPanel.Visibility = estActions ? Visibility.Visible : Visibility.Collapsed;
            SamTabPanel.Visibility = estSam ? Visibility.Visible : Visibility.Collapsed;
            EliseTabPanel.Visibility = estElise ? Visibility.Visible : Visibility.Collapsed;

            AppliquerStyleOnglet(TabMedBtn, estMed, "#1E3A8A", "#93C5FD");
            AppliquerStyleOnglet(TabActionsBtn, estActions, "#1976D2", "#90CAF9");
            AppliquerStyleOnglet(TabSamBtn, estSam, "#6B21A8", "#C084FC");
            AppliquerStyleOnglet(TabEliseBtn, estElise, "#047857", "#6EE7B7");

            if (estMed)
                _ = AssurerMedExpertPretAsync(forcerRedemarrage: false);
            else if (estElise)
                RafraichirPanneauElise();
            else if (estSam && SamWhisperTextBox != null)
                SamWhisperTextBox.ScrollToEnd();
        }

        private async void MedExpertReloadBtn_Click(object sender, RoutedEventArgs e)
        {
            await AssurerMedExpertPretAsync(forcerRedemarrage: true);
        }

        private void MedExpertOpenBrowserBtn_Click(object sender, RoutedEventArgs e)
        {
            var url = Services.Med.MedAgentService.Instance.Url;
            if (string.IsNullOrEmpty(url)) return;
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch { }
        }

        private async Task AssurerMedExpertPretAsync(bool forcerRedemarrage)
        {
            if (_medExpertInitEnCours) return;
            if (!forcerRedemarrage && _medExpertCharge && Services.Med.MedAgentService.Instance.Etat == Services.Med.EtatMedAgent.Pret)
                return;

            _medExpertInitEnCours = true;
            try
            {
                MettreAJourUiMedExpert(Services.Med.EtatMedAgent.Demarrage,
                    forcerRedemarrage ? "Relance de Med…" : "Med se prépare…",
                    "Démarrage de DeepSeek Harness en local sur Qwen 4 (5060 Ti). Web uniquement sur demande explicite.");

                var svc = Services.Med.MedAgentService.Instance;
                var (ok, url, erreur) = forcerRedemarrage
                    ? await svc.RedemarrerAsync()
                    : await svc.DemarrerOuRecupererAsync();

                if (!ok || string.IsNullOrEmpty(url))
                {
                    MettreAJourUiMedExpert(Services.Med.EtatMedAgent.Erreur,
                        "Impossible de démarrer Med",
                        erreur ?? "Vérifie que DeepSeek Harness est bien installé dans N:\\StationIA\\dsh.");
                    return;
                }

                await MedExpertWebView.EnsureCoreWebView2Async();
                MedExpertWebView.Source = new Uri(url);
                _medExpertCharge = true;

                MettreAJourUiMedExpert(Services.Med.EtatMedAgent.Pret,
                    "Med (local · Qwen 4)",
                    "");
            }
            catch (Exception ex)
            {
                MettreAJourUiMedExpert(Services.Med.EtatMedAgent.Erreur,
                    "Erreur WebView2",
                    ex.Message);
            }
            finally
            {
                _medExpertInitEnCours = false;
            }
        }

        private void MettreAJourUiMedExpert(Services.Med.EtatMedAgent etat, string titre, string detail)
        {
            if (MedExpertStatusText == null || MedExpertDot == null || MedExpertLoadingOverlay == null) return;

            var conv = new System.Windows.Media.BrushConverter();
            switch (etat)
            {
                case Services.Med.EtatMedAgent.Pret:
                    MedExpertDot.Fill = (System.Windows.Media.Brush)conv.ConvertFromString("#16A34A")!;
                    MedExpertStatusText.Text = titre;
                    MedExpertLoadingOverlay.Visibility = Visibility.Collapsed;
                    if (MedExpertWebView != null) MedExpertWebView.Visibility = Visibility.Visible;
                    if (MedExpertRetryBtn != null) MedExpertRetryBtn.Visibility = Visibility.Collapsed;
                    break;
                case Services.Med.EtatMedAgent.Demarrage:
                    MedExpertDot.Fill = (System.Windows.Media.Brush)conv.ConvertFromString("#F59E0B")!;
                    MedExpertStatusText.Text = titre;
                    if (MedExpertWebView != null) MedExpertWebView.Visibility = Visibility.Collapsed;
                    MedExpertLoadingOverlay.Visibility = Visibility.Visible;
                    if (MedExpertOverlayTitle != null) MedExpertOverlayTitle.Text = titre;
                    if (MedExpertOverlayText != null) MedExpertOverlayText.Text = detail;
                    if (MedExpertRetryBtn != null) MedExpertRetryBtn.Visibility = Visibility.Collapsed;
                    break;
                default:
                    MedExpertDot.Fill = (System.Windows.Media.Brush)conv.ConvertFromString("#DC2626")!;
                    MedExpertStatusText.Text = titre;
                    if (MedExpertWebView != null) MedExpertWebView.Visibility = Visibility.Collapsed;
                    MedExpertLoadingOverlay.Visibility = Visibility.Visible;
                    if (MedExpertOverlayTitle != null) MedExpertOverlayTitle.Text = titre;
                    if (MedExpertOverlayText != null) MedExpertOverlayText.Text = detail;
                    if (MedExpertRetryBtn != null) MedExpertRetryBtn.Visibility = Visibility.Visible;
                    break;
            }
        }

        private static void AppliquerStyleOnglet(Button? btn, bool actif, string fgHex, string borderHex)
        {
            if (btn == null) return;
            var conv = new System.Windows.Media.BrushConverter();
            btn.Background = actif ? System.Windows.Media.Brushes.White : System.Windows.Media.Brushes.Transparent;
            btn.Foreground = (System.Windows.Media.Brush)conv.ConvertFromString(fgHex)!;
            btn.BorderBrush = actif ? (System.Windows.Media.Brush)conv.ConvertFromString(borderHex)! : System.Windows.Media.Brushes.Transparent;
            btn.BorderThickness = actif ? new Thickness(1) : new Thickness(0);
        }

        private void EliseRafraichirBtn_Click(object sender, RoutedEventArgs e)
            => RafraichirPanneauElise();

        private void RafraichirPanneauElise()
        {
            if (EliseProchainText == null || EliseSansNoteText == null || EliseBrouillonsSamText == null) return;

            try
            {
                var fil = Services.Journee.JourneeService.Instance.Calculer(DateTime.Today, avecHorsAgenda: false);
                var maintenant = DateTime.Now;

                var aVenir = System.Linq.Enumerable.ToList(
                    System.Linq.Enumerable.OrderBy(
                        System.Linq.Enumerable.Where(fil.RendezVous,
                            r => r.Etat == Models.Journee.EtatRendezVous.AVenir && r.Rdv.Debut >= maintenant.AddMinutes(-10)),
                        r => r.Rdv.Debut));

                if (aVenir.Count > 0)
                {
                    var p = aVenir[0];
                    var nom = $"{p.Rdv.Prenom} {p.Rdv.Nom}".Trim();
                    var reste = aVenir.Count > 1 ? $" (+ {aVenir.Count - 1} ensuite)" : " (dernier du jour)";
                    EliseProchainText.Text = $"Prochain RDV : {p.Rdv.Debut:HH'h'mm} — {nom}{reste}";
                }
                else if (fil.RendezVous.Count > 0)
                {
                    EliseProchainText.Text = $"Plus aucun RDV à venir aujourd'hui ({fil.RendezVous.Count} créneau(x) au total).";
                }
                else
                {
                    EliseProchainText.Text = "Aucun RDV importé pour aujourd'hui.";
                }

                var sansNote = System.Linq.Enumerable.ToList(
                    System.Linq.Enumerable.Where(fil.RendezVous,
                        r => r.Etat == Models.Journee.EtatRendezVous.SansNote));

                if (sansNote.Count > 0)
                {
                    EliseSansNoteText.Text = string.Join(Environment.NewLine,
                        System.Linq.Enumerable.Select(sansNote,
                            r => $"• {r.Rdv.Debut:HH'h'mm} — {r.Rdv.Prenom} {r.Rdv.Nom}".Trim()));
                }
                else
                {
                    EliseSansNoteText.Text = "Aucune consultation passée sans note ✅";
                }

                if (EliseAbsentsText != null)
                {
                    var absentsDoute = System.Linq.Enumerable.ToList(
                        System.Linq.Enumerable.Where(fil.RendezVous,
                            r => r.Etat == Models.Journee.EtatRendezVous.SansNouvelles
                                 && maintenant > r.Rdv.Debut.AddMinutes(90)));

                    if (absentsDoute.Count > 0)
                    {
                        EliseAbsentsText.Text = string.Join(Environment.NewLine,
                            System.Linq.Enumerable.Select(absentsDoute,
                                r => $"• {r.Rdv.Debut:HH'h'mm} — {r.Rdv.Prenom} {r.Rdv.Nom} (à confirmer)".Trim()));
                    }
                    else
                    {
                        EliseAbsentsText.Text = "Aucun RDV en doute (marge retard 90 min).";
                    }
                }
            }
            catch
            {
                EliseProchainText.Text = "Agenda indisponible.";
                EliseSansNoteText.Text = "—";
            }

            try
            {
                var brouillons = _samStockage?.ListerTousBrouillonsEnAttente();
                if (brouillons != null && brouillons.Count > 0)
                {
                    var lignes = System.Linq.Enumerable.Select(
                        System.Linq.Enumerable.Take(brouillons, 6),
                        b => $"• {b.PatientNom} ({b.DateSeance:dd/MM à HH'h'mm})");
                    var extra = brouillons.Count > 6 ? $"{Environment.NewLine}… et {brouillons.Count - 6} autre(s)." : "";
                    EliseBrouillonsSamText.Text = $"{brouillons.Count} brouillon(s) à valider :{Environment.NewLine}{string.Join(Environment.NewLine, lignes)}{extra}";
                }
                else
                {
                    EliseBrouillonsSamText.Text = "Aucun brouillon en attente.";
                }
            }
            catch
            {
                EliseBrouillonsSamText.Text = "—";
            }
        }

        private void MettreAJourBadgeOngletSam()
        {
            if (SamTabBadge == null || SamTabBadgeText == null) return;
            var total = _samNbAnticipationsActives + _samNbBrouillonsPatient;
            if (total > 0)
            {
                SamTabBadgeText.Text = total.ToString();
                SamTabBadge.Visibility = Visibility.Visible;
            }
            else
            {
                SamTabBadge.Visibility = Visibility.Collapsed;
            }
        }

        // ── Sam — Interne silencieux (PLAN_SAM_INTERNE.md) ───────────────────

        public void InitializeSam(
            Services.Sam.SamEcouteService samEcoute,
            Services.Sam.SamStockageService samStockage,
            AttestationService? attestationService = null)
        {
            _samEcoute = samEcoute;
            _samStockage = samStockage;
            _attestationService = attestationService;

            _samEcoute.EtatChange += snap => Dispatcher.BeginInvoke(() => MettreAJourCarteSam(snap));
            _samEcoute.DefinirModeConsultationVisible(IsVisible);

            if (_viewModel?.CurrentPatient is { } p)
            {
                _samEcoute.OuvrirPatient(p);
                RafraichirBrouillonsSam(p);
            }
            else
            {
                MettreAJourCarteSam(_samEcoute.ObtenirInstantanee());
            }
        }

        private void MettreAJourCarteSam(Services.Sam.SamInstantanee snap)
        {
            if (SamStatusText == null) return;

            var (dotHex, libelle, btnTexte) = snap.Etat switch
            {
                Services.Sam.SamEtat.Ecoute              => ("#16A34A", "🩺 Sam écoute", "🚫 Couper"),
                Services.Sam.SamEtat.AttenteConfirmation => ("#F59E0B", "🩺 Sam en attente", "🎙️ Écouter"),
                Services.Sam.SamEtat.PauseDictee         => ("#DC2626", "🩺 Pause (dictée)", "🚫 Couper"),
                Services.Sam.SamEtat.PauseSilence        => ("#F59E0B", "🩺 Pause (silence)", "▶ Reprendre"),
                Services.Sam.SamEtat.FinSeance           => ("#2563EB", "✅ Fin de séance", "▶ Reprendre"),
                Services.Sam.SamEtat.CoupeSeance         => ("#9CA3AF", "🩺 Sam coupé", "▶ Reprendre"),
                Services.Sam.SamEtat.CoupePatient        => ("#9CA3AF", "🩺 Exclu (patient)", "▶ Activer"),
                Services.Sam.SamEtat.Analyse             => ("#7C3AED", "🩺 Sam note…", "🚫 Couper"),
                _                                        => ("#9CA3AF", "🩺 Sam — en veille", "▶ Activer")
            };

            if (SamConfirmationPill != null && SamConfirmationText != null)
            {
                bool afficherPill = snap.Etat == Services.Sam.SamEtat.AttenteConfirmation;
                SamConfirmationPill.Visibility = afficherPill ? Visibility.Visible : Visibility.Collapsed;
                if (afficherPill)
                    SamConfirmationText.Text = string.IsNullOrWhiteSpace(snap.AttenteConfirmationMessage)
                        ? "Hors agenda — consultation qui débute ?"
                        : snap.AttenteConfirmationMessage;
            }

            var brush = (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFromString(dotHex)!;
            SamStatusDot.Fill = brush;
            if (SamTabDot != null) SamTabDot.Fill = brush;
            SamStatusText.Text = snap.Etat == Services.Sam.SamEtat.FinSeance && !string.IsNullOrWhiteSpace(snap.DetailCloture)
                ? $"✅ Fin de séance ({snap.DetailCloture})"
                : libelle;
            SamToggleBtn.Content = btnTexte;
            if (SamFinSeanceBtn != null)
            {
                SamFinSeanceBtn.Visibility = snap.Etat is Services.Sam.SamEtat.Ecoute or Services.Sam.SamEtat.Analyse
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            }
            SamExcluPatientCheckBox.IsChecked = snap.EstExcluPatient;

            if (SamHoraireRdvText != null)
            {
                if (!string.IsNullOrWhiteSpace(snap.HoraireRdvTexte))
                {
                    var clotureHint = snap.ClotureDetectee && snap.Etat != Services.Sam.SamEtat.FinSeance
                        ? " · clôture pressentie…"
                        : "";
                    SamHoraireRdvText.Text = $"📅 Agenda : {snap.HoraireRdvTexte}{clotureHint}";
                    SamHoraireRdvText.Visibility = Visibility.Visible;
                }
                else if (snap.ClotureDetectee && snap.Etat != Services.Sam.SamEtat.FinSeance)
                {
                    SamHoraireRdvText.Text = $"⏳ Fin de séance pressentie ({snap.DetailCloture})…";
                    SamHoraireRdvText.Visibility = Visibility.Visible;
                }
                else
                {
                    SamHoraireRdvText.Visibility = Visibility.Collapsed;
                }
            }

            if (SamContexteRow != null && SamContexteText != null && SamCompleterCarteBtn != null)
            {
                if (!string.IsNullOrWhiteSpace(snap.ContexteResume))
                {
                    SamContexteText.Text = $"🧠 Contexte : {snap.ContexteResume}";
                    SamContexteRow.Visibility = Visibility.Visible;
                    SamCompleterCarteBtn.Visibility = snap.CarteIncomplete ? Visibility.Visible : Visibility.Collapsed;
                }
                else
                {
                    SamContexteRow.Visibility = Visibility.Collapsed;
                }
            }

            if (snap.NbSegments > 0 || !string.IsNullOrWhiteSpace(snap.MicroNom))
            {
                var dbPart = snap.NbSegments > 0 ? $" · {snap.NiveauMoyenDb:0.0} dBFS" : "";
                var tronconsPart = snap.NbTronconsDigerees > 0 ? $" · {snap.NbTronconsDigerees} tronçon(s)" : "";
                var microCourt = string.IsNullOrWhiteSpace(snap.MicroNom) ? "" : $" · {snap.MicroNom}";
                SamStatsText.Text = $"{snap.NbMots} mots ({snap.DureeParoleSecondes} s){tronconsPart}{dbPart}{microCourt}";
                SamStatsText.Visibility = Visibility.Visible;
            }
            else
            {
                SamStatsText.Visibility = Visibility.Collapsed;
            }

            // Zone 1 : Ce que Sam entend (Whisper en direct)
            if (SamWhisperTextBox != null)
            {
                var nouveauTexte = string.IsNullOrWhiteSpace(snap.TranscriptionEnDirect)
                    ? "En attente de parole…"
                    : snap.TranscriptionEnDirect;
                if (SamWhisperTextBox.Text != nouveauTexte)
                {
                    SamWhisperTextBox.Text = nouveauTexte;
                    SamWhisperTextBox.ScrollToEnd();
                }
            }

            // Zone 2 : Prises de notes incrémentales (tronçons V100)
            if (SamAnalyseStatusText != null && !string.IsNullOrWhiteSpace(snap.DernierStatutAnalyse))
                SamAnalyseStatusText.Text = snap.DernierStatutAnalyse;

            if (snap.PointsCles.Count > 0)
            {
                SamPointsText.Text = string.Join(Environment.NewLine, System.Linq.Enumerable.Select(snap.PointsCles, p => $"• {p}"));
                SamPointsText.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x1F, 0x29, 0x37));
                SamCopierPointsBtn.Visibility = Visibility.Visible;
            }
            else
            {
                SamPointsText.Text = "Les notes cliniques apparaîtront ici au fil des tronçons (~30 s).";
                SamPointsText.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x6B, 0x72, 0x80));
                SamCopierPointsBtn.Visibility = Visibility.Collapsed;
            }

            // Zone 3 : Anticipations contextuelles (max 3 puces cliquables)
            _samNbAnticipationsActives = snap.Anticipations.Count;
            SamAnticipationsPanel.Children.Clear();
            if (snap.Anticipations.Count > 0)
            {
                SamAnticipationsPanel.Visibility = Visibility.Visible;
                if (SamAnticipationsVideText != null) SamAnticipationsVideText.Visibility = Visibility.Collapsed;
                foreach (var ant in snap.Anticipations)
                {
                    var row = new Grid { Margin = new Thickness(0, 0, 0, 4) };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                    var btn = new Button
                    {
                        Content = $"{ant.Icone} {ant.Titre}",
                        ToolTip = ant.Detail,
                        HorizontalContentAlignment = HorizontalAlignment.Left,
                        Padding = new Thickness(8, 4, 8, 4),
                        FontSize = 11,
                        Cursor = System.Windows.Input.Cursors.Hand,
                        Background = System.Windows.Media.Brushes.White,
                        Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x58, 0x1C, 0x87)),
                        BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xC0, 0x84, 0xFC)),
                        BorderThickness = new Thickness(1)
                    };
                    var antCapture = ant;
                    btn.Click += (_, _) => ExecuterAnticipationSam(antCapture);
                    Grid.SetColumn(btn, 0);
                    row.Children.Add(btn);

                    var btnDismiss = new Button
                    {
                        Content = "×",
                        ToolTip = "Écarter cette suggestion",
                        Width = 22,
                        Margin = new Thickness(4, 0, 0, 0),
                        FontSize = 11,
                        Cursor = System.Windows.Input.Cursors.Hand,
                        Background = System.Windows.Media.Brushes.Transparent,
                        Foreground = System.Windows.Media.Brushes.Gray,
                        BorderThickness = new Thickness(0)
                    };
                    btnDismiss.Click += (_, _) => _samEcoute?.EcarterAnticipation(antCapture.Id);
                    Grid.SetColumn(btnDismiss, 1);
                    row.Children.Add(btnDismiss);

                    SamAnticipationsPanel.Children.Add(row);
                }
            }
            else
            {
                SamAnticipationsPanel.Visibility = Visibility.Collapsed;
                if (SamAnticipationsVideText != null) SamAnticipationsVideText.Visibility = Visibility.Visible;
            }

            MettreAJourBadgeOngletSam();

            // Bandeau de proposition de suivi (Qwen 4) directement dans la colonne Consultation
            if (snap.GenerationSuiviEnCours)
            {
                AfficherBandeauPropositionSamChargement();
            }
            else if (snap.PropositionSuivi != null)
            {
                bool estNouvelleProp = _propositionSamActive == null || _propositionSamActive.Id != snap.PropositionSuivi.Id;
                AfficherBandeauPropositionSam(snap.PropositionSuivi);
                if (estNouvelleProp)
                    RafraichirBrouillonsSam(_viewModel?.CurrentPatient);
            }
            else if (_propositionSamActive == null)
            {
                MasquerBandeauPropositionSam();
            }
        }

        private void AfficherBandeauPropositionSamChargement()
        {
            if (SamPropositionConsultationBorder == null) return;
            SamPropositionConsultationBorder.Visibility = Visibility.Visible;
            SamPropLoadingPanel.Visibility = Visibility.Visible;
            SamPropReadyPanel.Visibility = Visibility.Collapsed;
        }

        private void AfficherBandeauPropositionSam(Services.Sam.SamBrouillon brouillon)
        {
            if (SamPropositionConsultationBorder == null) return;
            bool estNouveau = _propositionSamActive == null || _propositionSamActive.Id != brouillon.Id;
            _propositionSamActive = brouillon;

            SamPropositionConsultationBorder.Visibility = Visibility.Visible;
            SamPropLoadingPanel.Visibility = Visibility.Collapsed;
            SamPropReadyPanel.Visibility = Visibility.Visible;
            SamPropDateText.Text = $"· Séance du {brouillon.DateSeance:dd/MM à HH'h'mm}";

            if (estNouveau || string.IsNullOrWhiteSpace(SamPropTextBox.Text))
                SamPropTextBox.Text = brouillon.ResumeStructure;

            bool saisieEnCours = _viewModel?.HasSuiviInProgress == true;
            SamPropAvertissementSaisieText.Visibility = saisieEnCours ? Visibility.Visible : Visibility.Collapsed;
            SamPropOuvrirSuiviBtn.Content = saisieEnCours ? "➕ Compléter ma note" : "✏️ Modifier dans le suivi";
        }

        private void MasquerBandeauPropositionSam()
        {
            if (SamPropositionConsultationBorder == null) return;
            _propositionSamActive = null;
            SamPropositionConsultationBorder.Visibility = Visibility.Collapsed;
            SamPropLoadingPanel.Visibility = Visibility.Collapsed;
            SamPropReadyPanel.Visibility = Visibility.Collapsed;
        }

        private void SamPropConfirmerBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_samStockage == null || _propositionSamActive == null) return;
            var texteFinal = SamPropTextBox?.Text?.Trim() ?? "";
            if (string.IsNullOrWhiteSpace(texteFinal))
            {
                MessageBox.Show("Le texte de la note est vide.", "Validation", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var brouillon = _propositionSamActive;
            var (ok, msg, _) = _samStockage.ValiderBrouillonEnNote(brouillon, texteFinal);
            if (!ok)
            {
                MessageBox.Show(msg, "Erreur", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }

            _samEcoute?.SignalerNoteEnregistree();
            _samEcoute?.MarquerPropositionTraitee(brouillon.Id);
            MasquerBandeauPropositionSam();
            NoteSavedToPatient?.Invoke(this, EventArgs.Empty);
            if (_viewModel?.CurrentPatient is { } p)
            {
                _viewModel.LoadPatient(p);
                RafraichirBrouillonsSam(p);
            }
        }

        private void SamPropOuvrirSuiviBtn_Click(object sender, RoutedEventArgs e)
        {
            _viewModel ??= DataContext as ConsultationModeViewModel;
            if (_viewModel == null || _propositionSamActive == null) return;

            var brouillon = _propositionSamActive;
            var texteEdit = SamPropTextBox?.Text?.Trim() ?? brouillon.ResumeStructure;

            // Si le médecin a modifié le texte directement dans l'encart, on passe le texte modifié ;
            // sinon on passe les puces structurées + verbatim exactement comme l'extraction de suivi.
            bool modifieDansEncart = !string.Equals(
                texteEdit.Replace("\r\n", "\n").Trim(),
                (brouillon.ResumeStructure ?? "").Replace("\r\n", "\n").Trim(),
                StringComparison.Ordinal);

            if (!modifieDansEncart && (brouillon.PucesSuivi.Count > 0 || brouillon.VerbatimSuivi.Count > 0))
            {
                var verb = System.Linq.Enumerable.ToList(
                    System.Linq.Enumerable.Select(brouillon.VerbatimSuivi, v => (v.Locuteur, v.Citation)));
                _viewModel.InjecterPropositionSamDansSuivi(brouillon.PucesSuivi, verb, texteEdit);
            }
            else
            {
                _viewModel.InjecterPropositionSamDansSuivi(Array.Empty<string>(), Array.Empty<(string, string)>(), texteEdit);
            }

            Services.Sam.SamStockageService.SupprimerBrouillon(brouillon);
            _samEcoute?.MarquerPropositionTraitee(brouillon.Id);
            MasquerBandeauPropositionSam();
            RafraichirBrouillonsSam(_viewModel.CurrentPatient);
        }

        private void SamPropIgnorerBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_propositionSamActive == null) return;
            var brouillon = _propositionSamActive;
            Services.Sam.SamStockageService.SupprimerBrouillon(brouillon);
            _samEcoute?.MarquerPropositionTraitee(brouillon.Id);
            MasquerBandeauPropositionSam();
            RafraichirBrouillonsSam(_viewModel?.CurrentPatient);
        }

        private void RafraichirBrouillonsSam(PatientIndexEntry? patient)
        {
            if (SamBrouillonsPanel == null || _samStockage == null) return;
            SamBrouillonsPanel.Children.Clear();

            if (patient == null || string.IsNullOrWhiteSpace(patient.DirectoryPath))
            {
                _samNbBrouillonsPatient = 0;
                SamBrouillonsPanel.Visibility = Visibility.Collapsed;
                MasquerBandeauPropositionSam();
                MettreAJourBadgeOngletSam();
                return;
            }

            var dossier = Path.GetFileName(patient.DirectoryPath.TrimEnd('\\', '/'));
            var brouillons = _samStockage.ListerBrouillonsPatient(dossier);
            _samNbBrouillonsPatient = brouillons.Count;
            MettreAJourBadgeOngletSam();

            if (brouillons.Count == 0)
            {
                SamBrouillonsPanel.Visibility = Visibility.Collapsed;
                if (_samEcoute?.ObtenirInstantanee().GenerationSuiviEnCours != true)
                    MasquerBandeauPropositionSam();
                return;
            }

            // Afficher automatiquement la proposition la plus récente dans le bandeau « À confirmer » de la Consultation
            AfficherBandeauPropositionSam(brouillons[0]);

            SamBrouillonsPanel.Visibility = Visibility.Visible;
            foreach (var b in brouillons)
            {
                var box = new Border
                {
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFE, 0xF3, 0xC7)),
                    BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xF5, 0x9E, 0x0B)),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(5),
                    Padding = new Thickness(8),
                    Margin = new Thickness(0, 0, 0, 5)
                };
                var sp = new StackPanel();
                sp.Children.Add(new TextBlock
                {
                    Text = $"📋 Résumé de Sam ({b.DateSeance:dd/MM à HH'h'mm}) — non validé",
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x92, 0x40, 0x0E)),
                    TextWrapping = TextWrapping.Wrap
                });

                var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 5, 0, 0) };
                var bCapture = b;
                var btnVoir = new Button
                {
                    Content = "👁️ Relire & Valider",
                    Padding = new Thickness(8, 3, 8, 3),
                    FontSize = 10.5,
                    Cursor = System.Windows.Input.Cursors.Hand,
                    Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xD9, 0x77, 0x06)),
                    Foreground = System.Windows.Media.Brushes.White,
                    BorderThickness = new Thickness(0),
                    Margin = new Thickness(0, 0, 6, 0)
                };
                btnVoir.Click += (_, _) => OuvrirRelectureBrouillonSam(bCapture);

                var btnSuppr = new Button
                {
                    Content = "🗑️",
                    ToolTip = "Supprimer ce brouillon",
                    Padding = new Thickness(6, 3, 6, 3),
                    FontSize = 10.5,
                    Cursor = System.Windows.Input.Cursors.Hand,
                    Background = System.Windows.Media.Brushes.White,
                    Foreground = System.Windows.Media.Brushes.DarkRed,
                    BorderBrush = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xFC, 0xA5, 0xA5)),
                    BorderThickness = new Thickness(1)
                };
                btnSuppr.Click += (_, _) =>
                {
                    if (MessageBox.Show("Supprimer ce brouillon de Sam ?", "Confirmer",
                        MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                    {
                        Services.Sam.SamStockageService.SupprimerBrouillon(bCapture);
                        RafraichirBrouillonsSam(_viewModel?.CurrentPatient);
                    }
                };

                actions.Children.Add(btnVoir);
                actions.Children.Add(btnSuppr);
                sp.Children.Add(actions);
                box.Child = sp;
                SamBrouillonsPanel.Children.Add(box);
            }
        }

        private void OuvrirRelectureBrouillonSam(Services.Sam.SamBrouillon brouillon)
        {
            if (_samStockage == null) return;
            var dlg = new SamBrouillonDialog(brouillon) { Owner = Window.GetWindow(this) };
            if (dlg.ShowDialog() != true) return;

            if (dlg.Choix == SamBrouillonDialog.Resultat.Valide)
            {
                var (ok, msg, _) = _samStockage.ValiderBrouillonEnNote(brouillon, dlg.TexteFinal);
                if (ok)
                {
                    _samEcoute?.SignalerNoteEnregistree();
                    _samEcoute?.MarquerPropositionTraitee(brouillon.Id);
                    NoteSavedToPatient?.Invoke(this, EventArgs.Empty);
                    if (_viewModel?.CurrentPatient is { } p)
                        _viewModel.LoadPatient(p);
                    MessageBox.Show($"✅ {msg}", "Note validée", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                else
                {
                    MessageBox.Show(msg, "Erreur", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
            else if (dlg.Choix == SamBrouillonDialog.Resultat.Supprime)
            {
                Services.Sam.SamStockageService.SupprimerBrouillon(brouillon);
                _samEcoute?.MarquerPropositionTraitee(brouillon.Id);
            }

            RafraichirBrouillonsSam(_viewModel?.CurrentPatient);
        }

        private void ExecuterAnticipationSam(Services.Sam.SamAnticipation ant)
        {
            _viewModel ??= DataContext as ConsultationModeViewModel;
            var patient = _viewModel?.CurrentPatient;
            if (patient == null) return;

            switch (ant.Type)
            {
                case Services.Sam.SamTypeAnticipation.AttestationPresence:
                {
                    if (_attestationService != null)
                    {
                        var meta = new PatientMetadata
                        {
                            Nom = patient.Nom,
                            Prenom = patient.Prenom,
                            Dob = patient.Dob ?? "",
                            Sexe = patient.Sexe ?? ""
                        };
                        var fields = new System.Collections.Generic.Dictionary<string, string>
                        {
                            ["Nom_Prenom"] = patient.NomComplet,
                            ["Date_Naissance"] = patient.Dob ?? ""
                        };
                        var (ok, md, err) = _attestationService.GenerateAttestation("Presence", fields, meta);
                        if (ok && !string.IsNullOrWhiteSpace(md))
                        {
                            var rep = MessageBox.Show(
                                $"{md}\n\nEnregistrer et exporter cette attestation de présence en DOCX dans le dossier ?",
                                "📄 Attestation de présence (préparée par Sam)",
                                MessageBoxButton.YesNo,
                                MessageBoxImage.Question);
                            if (rep == MessageBoxResult.Yes)
                            {
                                var (saveOk, saveMsg, _, docx) = _attestationService.SaveAndExportAttestation(patient.NomComplet, "Presence", md);
                                if (saveOk && !string.IsNullOrWhiteSpace(docx) && File.Exists(docx))
                                {
                                    try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(docx) { UseShellExecute = true }); } catch { }
                                    _viewModel?.LoadPatientDocumentsFromDisk();
                                }
                                else if (!saveOk)
                                {
                                    MessageBox.Show(saveMsg, "Attestation", MessageBoxButton.OK, MessageBoxImage.Warning);
                                }
                            }
                            return;
                        }
                    }
                    OuvrirCourrierPreRempli(patient, "parents", $"Attestation de présence pour la consultation du {DateTime.Today:dd/MM/yyyy}.");
                    break;
                }

                case Services.Sam.SamTypeAnticipation.CourrierEcg:
                {
                    if (_courrier != null && _courrier.Ouvrir(patient))
                    {
                        var ecg = System.Linq.Enumerable.FirstOrDefault(_courrier.Types,
                            t => t.Type.EstCardio
                              || t.Type.Libelle.Contains("ECG", StringComparison.OrdinalIgnoreCase)
                              || t.Type.Id.Contains("ecg", StringComparison.OrdinalIgnoreCase));
                        if (ecg != null) ecg.EstCoche = true;
                        CourrierOverlay.Visibility = Visibility.Visible;
                        CourrierOverlay.Focus();
                    }
                    break;
                }

                case Services.Sam.SamTypeAnticipation.CourrierEcole:
                    OuvrirCourrierPreRempli(patient, "ecole", ant.TextePreRempli);
                    break;

                case Services.Sam.SamTypeAnticipation.CourrierReeducateur:
                    OuvrirCourrierPreRempli(patient, "reeducateur", ant.TextePreRempli);
                    break;

                case Services.Sam.SamTypeAnticipation.RappelMdphOuRdv:
                    if (ant.Detail.Contains("MDPH", StringComparison.OrdinalIgnoreCase)
                        || ant.Detail.Contains("AEEH", StringComparison.OrdinalIgnoreCase))
                        OuvrirCourrierPreRempli(patient, "mdph", ant.TextePreRempli);
                    else
                        MessageBox.Show($"📅 Rappel noté par Sam :\n\n{ant.Detail}", "Rappel de fin de séance",
                            MessageBoxButton.OK, MessageBoxImage.Information);
                    break;
            }
        }

        private void OuvrirCourrierPreRempli(PatientIndexEntry patient, string destinataireCle, string texte)
        {
            if (_courrier == null) return;
            if (!_courrier.Ouvrir(patient)) return;
            var dest = System.Linq.Enumerable.FirstOrDefault(_courrier.DestinatairesChoix,
                d => string.Equals(d.Destinataire.Cle, destinataireCle, StringComparison.OrdinalIgnoreCase));
            if (dest != null)
                _courrier.ChoisirDestinataireCommand.Execute(dest);
            if (!string.IsNullOrWhiteSpace(texte))
                _courrier.CeQueJeVeuxDire = texte;
            CourrierOverlay.Visibility = Visibility.Visible;
            CourrierOverlay.Focus();
        }

        private void SamCompleterCarteBtn_Click(object sender, RoutedEventArgs e)
        {
            _viewModel ??= DataContext as ConsultationModeViewModel;
            if (_viewModel?.CompleterCarteCommand is { } cmd && cmd.CanExecute(null))
                cmd.Execute(null);
            _samEcoute?.RafraichirContextePatient();
        }

        private void SamConfirmerEcouteBtn_Click(object sender, RoutedEventArgs e)
            => _samEcoute?.ConfirmerDemarrageEcoute();

        private void SamIgnorerEcouteBtn_Click(object sender, RoutedEventArgs e)
            => _samEcoute?.IgnorerEcouteSeance();

        private void SamToggleBtn_Click(object sender, RoutedEventArgs e)
            => _samEcoute?.BasculerCoupeSeance();

        private async void SamFinSeanceBtn_Click(object sender, RoutedEventArgs e)
        {
            if (_samEcoute == null) return;
            if (SamFinSeanceBtn != null) SamFinSeanceBtn.IsEnabled = false;
            try
            {
                await _samEcoute.TerminerSeanceManuellementAsync();
            }
            finally
            {
                if (SamFinSeanceBtn != null) SamFinSeanceBtn.IsEnabled = true;
            }
        }

        private void SamExcluPatientCheckBox_Click(object sender, RoutedEventArgs e)
            => _samEcoute?.DefinirExclusionPatient(SamExcluPatientCheckBox.IsChecked == true);

        private void SamCopierPointsBtn_Click(object sender, RoutedEventArgs e)
        {
            var bloc = _samEcoute?.ConstruireBlocCompletion();
            if (string.IsNullOrWhiteSpace(bloc)) return;
            try
            {
                Clipboard.SetText(bloc);
                if (_viewModel != null)
                    _viewModel.MedDocumentStatus = "📋 Notes de Sam copiées dans le presse-papiers (Ctrl+V dans votre note).";
            }
            catch { }
        }
    }
}
