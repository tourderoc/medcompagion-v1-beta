using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using MedCompanion.Commands;
using MedCompanion.Models;
using MedCompanion.Services;
using MedCompanion.Dialogs;
 
namespace MedCompanion;
public partial class MainWindow : Window
{
    // NOTE: OnSearchBoxPaste, SearchBox_GotFocus, SearchBox_LostFocus
    // Ces méthodes sont maintenant gérées par PatientSearchControl
 
    private bool _isPilotageInitialized = false;

    private void CreatePatientBorder_Click(object sender, MouseButtonEventArgs e)
    {
        PatientSearchViewModel?.CreatePatientCommand?.Execute(PatientSearchViewModel?.SearchText);
    }
 
    private void DuplicateIndicator_MainWindow_Click(object sender, MouseButtonEventArgs e)
    {
        if (_selectedPatient == null || _currentPatientDuplicate == null)
            return;
 
        var result = MessageBox.Show(
            $"Ce patient a un doublon détecté (score: {_currentPatientDuplicateScore}/210):\n\n" +
            $"Patient actuel:\n{_selectedPatient.Nom} {_selectedPatient.Prenom}\n" +
            $"Né(e) le: {_selectedPatient.DobFormatted}\n\n" +
            $"Doublon détecté:\n{_currentPatientDuplicate.Nom} {_currentPatientDuplicate.Prenom}\n" +
            $"Né(e) le: {_currentPatientDuplicate.DobFormatted}\n\n" +
            $"Voulez-vous charger le doublon pour vérification?",
            "Doublon détecté",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);
 
        if (result == MessageBoxResult.Yes)
        {
            LoadPatientAsync(_currentPatientDuplicate);
        }
    }
    private bool PatientHasStructuredNotes(string nomComplet)
    {
        try
        {
            // Utiliser PathService pour obtenir le bon dossier de notes
            var notesDir = _pathService.GetNotesDirectory(nomComplet);
 
            if (!Directory.Exists(notesDir))
                return false;
 
            // Vérifier s'il existe des fichiers .md dans le dossier notes
            var mdFiles = Directory.GetFiles(notesDir, "*.md", SearchOption.TopDirectoryOnly);
            return mdFiles.Length > 0;
        }
        catch
        {
            return false;
        }
    }
    private void LoadPatientAsync(PatientIndexEntry patient)
    {
        try
        {
            // Réinitialiser l'interface pour le nouveau patient
            ResetPatientUI();

            // Reset Whisper au changement de patient pour éviter la dégradation progressive
            // de la qualité de transcription (KV cache décodeur, résidus de contexte).
            // Med LLM n'est PAS déchargé : l'API Ollama est stateless, aucune contamination
            // de contexte entre patients. Utiliser 💤 manuellement si saturation ressentie.
            if (_selectedPatient != null && _selectedPatient.Id != patient.Id)
            {
                ResetWhisperEngineSilently();
            }

            _selectedPatient = patient;
 
            // Ajouter à l'historique des patients récemment ouverts
            _patientIndex.AddRecentPatient(patient.Id);
 
            // Afficher carte
            PatientCardPanel.Visibility = Visibility.Visible;

            // Mettre à jour le bouton retour dossier si en mode Bureau
            if (BureauRetourDossierBtn != null)
            {
                BureauRetourDossierBtn.Content = $"↩ Dossier ({patient.Prenom} {patient.Nom})";
                BureauRetourDossierBtn.Visibility = BureauMedContent?.Visibility == Visibility.Visible
                    ? Visibility.Visible : Visibility.Collapsed;
            }

            if (BureauSuiviRasBtn != null)
            {
                BureauSuiviRasBtn.Visibility = BureauMedContent?.Visibility == Visibility.Visible
                    ? Visibility.Visible : Visibility.Collapsed;
            }
 
            var metadata = _patientIndex.GetMetadata(patient.Id);
            if (metadata != null)
            {
                RenderPatientCard(metadata);
                
                // Initialiser le AttestationViewModel avec les métadonnées du patient
                AttestationViewModel.CurrentPatient = metadata;
            }
            else
            {
                PatientNameLabel.Text = $"{patient.Nom} {patient.Prenom}";
                PatientAgeLabel.Text = patient.Age.HasValue ? $"{patient.Age} ans" : "";
                PatientDobLabel.Text = !string.IsNullOrEmpty(patient.DobFormatted) ? $"Né(e) le {patient.DobFormatted}" : "";
                PatientSexLabel.Text = patient.Sexe == "H" ? "Homme" : patient.Sexe == "F" ? "Femme" : "";
                
                // Initialiser quand même le ViewModel avec les données disponibles
                AttestationViewModel.CurrentPatient = new PatientMetadata
                {
                    Nom = patient.Nom,
                    Prenom = patient.Prenom,
                    Dob = patient.Dob,
                    Sexe = patient.Sexe
                };
            }
 
            // Charger notes via le ViewModel, courriers, documents, formulaires, ordonnances, synthèse et échanges sauvegardés
            NoteViewModel.LoadNotes(patient.NomComplet, _patientIndex);
            
            // MIGRÉ vers DocumentsControl - Charger les documents via SetCurrentPatient
            DocumentsControlPanel.SetCurrentPatient(_selectedPatient);
 
            // MIGRÉ vers FormulairesControl - Charger les formulaires via SetCurrentPatient
            FormulairesControlPanel.SetCurrentPatient(_selectedPatient);
 
            // MIGRÉ vers CourriersControl - Charger les courriers via SetCurrentPatient
            CourriersControlPanel.SetCurrentPatient(_selectedPatient);
 
            // Mettre à jour le patient sélectionné dans OrdonnanceViewModel
            OrdonnanceViewModel.SelectedPatient = metadata ?? new PatientMetadata
            {
                Nom = patient.Nom,
                Prenom = patient.Prenom,
                Dob = patient.Dob,
                Sexe = patient.Sexe
            };
            OrdonnanceViewModel.LoadOrdonnances(_selectedPatient.NomComplet);
 
            // MIGRÉ vers NotesControl - Charger la synthèse via SetCurrentPatient
            NotesControlPanel.SetCurrentPatient(_selectedPatient);
 
            // Initialiser ChatControl avec le patient courant
            ChatControlPanel.SetCurrentPatient(_selectedPatient);

            // Charger les messages parents du patient
            MessagesControlPanel.SetCurrentPatient(_selectedPatient);

            // Mettre à jour le dossier consultation si le mode est actif
            ConsultationModeContent.LoadPatient(_selectedPatient);
 
            // Vérifier si le patient a un doublon
            var (hasDuplicates, duplicatePatient, score) = _patientIndex.CheckForDuplicates(patient.Id);
            if (hasDuplicates && duplicatePatient != null)
            {
                _currentPatientDuplicate = duplicatePatient;
                _currentPatientDuplicateScore = score;
                DuplicateIndicator.Visibility = Visibility.Visible;
            }
            else
            {
                _currentPatientDuplicate = null;
                _currentPatientDuplicateScore = 0;
                DuplicateIndicator.Visibility = Visibility.Collapsed;
            }
 
            // Vérifier si le patient a des notes structurées
            bool hasNotes = PatientHasStructuredNotes(patient.NomComplet);
 
            if (!hasNotes)
            {
                // Message explicatif
                StatusTextBlock.Text = "⚠️ Patient sans notes - Structurez d'abord une note.";
                StatusTextBlock.Foreground = new SolidColorBrush(Colors.Orange);
            }
            else
            {
                StatusTextBlock.Text = $"✓ Dossier chargé: {patient.NomComplet}";
                StatusTextBlock.Foreground = new SolidColorBrush(Colors.Green);
            }
 
            // Clear search (géré par le ViewModel maintenant)
            if (PatientSearchViewModel != null)
            {
                PatientSearchViewModel.SearchText = "";
            }
 
            // Placer le focus sur la zone de note brute pour commencer à travailler
            NotesControlPanel.RawNoteTextBox.Focus();
        }
        catch (Exception ex)
        {
            StatusTextBlock.Text = $"❌ Erreur chargement patient: {ex.Message}";
            StatusTextBlock.Foreground = new SolidColorBrush(Colors.Red);
 
            MessageBox.Show(
                $"Erreur lors du chargement du dossier patient :\n\n{ex.Message}\n\nStack Trace:\n{ex.StackTrace}",
                "Erreur critique",
                MessageBoxButton.OK,
                MessageBoxImage.Error
            );
        }
    }
    private void LoadPatientsInPanel()
    {
        // MIGRÉ vers PatientListControl
        PatientListControlPanel.LoadPatients();
    }
 
 
    // ===== TOGGLE LISTE PATIENTS =====
 
    private void TogglePatientsBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_isPatientsListVisible)
        {
            // MASQUER la liste
            PatientsPanelColumn.Width = new GridLength(0);
            TogglePatientsBtn.Content = "▶";
            _isPatientsListVisible = false;
 
            StatusTextBlock.Text = "📋 Liste patients masquée";
            StatusTextBlock.Foreground = new SolidColorBrush(Colors.Gray);
        }
        else
        {
            // AFFICHER la liste
            PatientsPanelColumn.Width = new GridLength(220);
            TogglePatientsBtn.Content = "◀";
            _isPatientsListVisible = true;
 
            // Charger les patients
            LoadPatientsInPanel();
 
            StatusTextBlock.Text = "📋 Liste patients affichée";
            StatusTextBlock.Foreground = new SolidColorBrush(Colors.Gray);
        }
    }
 
    private void NavBtn_Click(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        if (sender is System.Windows.Controls.Button btn && btn.Tag is string mode)
        {
            SwitchMode(mode);
        }
    }

    private void UpdateNavButtonStyles(string activeMode)
    {
        if (NavBtnConsole == null) return; // pas encore chargés
        var inactive = (System.Windows.Style)FindResource("NavIconButtonStyle");
        var active   = (System.Windows.Style)FindResource("NavIconButtonStyleActive");
        NavBtnConsole.Style      = activeMode == "Console"      ? active : inactive;
        NavBtnAccueil.Style      = activeMode == "Accueil"      ? active : inactive;
        NavBtnBureau.Style       = activeMode == "Bureau"       ? active : inactive;
        NavBtnConsultation.Style = activeMode == "Consultation" ? active : inactive;
        NavBtnPilotage.Style     = activeMode == "Pilotage"     ? active : inactive;
    }

    private void SwitchMode(string mode, string? initialBureauTool = null)
    {
        try
        {
            // Vérification des contrôles - retour silencieux si pas encore chargés
            if (ConsoleContent == null || AccueilMedContent == null || BureauMedContent == null || ConsultationModeContent == null || PilotageContent == null)
            {
                return;
            }

            // Auto-libérer l'application embarquée quand on quitte le mode Bureau
            if (mode != "Bureau" && BureauMedContent.Visibility == Visibility.Visible)
            {
                BureauMedContent.ReleaseToolAndMinimize();
            }

            // Masquer tout par défaut
            ConsoleContent.Visibility = Visibility.Collapsed;
            AccueilMedContent.Visibility = Visibility.Collapsed;
            BureauMedContent.Visibility = Visibility.Collapsed;
            ConsultationModeContent.Visibility = Visibility.Collapsed;
            PilotageContent.Visibility = Visibility.Collapsed;
            
            // Eléments V1 par défaut
            if (AnalysePromptsBtn != null) AnalysePromptsBtn.Visibility = Visibility.Collapsed;
            if (TogglePatientsBtn != null) TogglePatientsBtn.Visibility = Visibility.Collapsed;
            if (PatientCardPanel != null) PatientCardPanel.Visibility = Visibility.Collapsed;
            if (PatientSearchZone != null) PatientSearchZone.Visibility = Visibility.Collapsed;
            if (BureauControlsZone != null) BureauControlsZone.Visibility = Visibility.Collapsed;

            switch (mode)
            {
                case "Console":
                    ConsoleContent.Visibility = Visibility.Visible;
                    if (AnalysePromptsBtn != null) AnalysePromptsBtn.Visibility = Visibility.Visible;
                    if (TogglePatientsBtn != null) TogglePatientsBtn.Visibility = Visibility.Visible;
                    if (_selectedPatient != null && PatientCardPanel != null) PatientCardPanel.Visibility = Visibility.Visible;
                    if (PatientSearchZone != null) PatientSearchZone.Visibility = Visibility.Visible;
                    if (StatusTextBlock != null)
                    {
                        StatusTextBlock.Text = "Mode Console activé";
                        StatusTextBlock.Foreground = new SolidColorBrush(Colors.Gray);
                    }
                    break;

                case "Accueil":
                    AccueilMedContent.Visibility = Visibility.Visible;
                    if (PatientSearchZone != null) PatientSearchZone.Visibility = Visibility.Visible;
                    InitializeMedService();
                    if (StatusTextBlock != null)
                    {
                        StatusTextBlock.Text = "Mode Med – Accueil activé";
                        StatusTextBlock.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#2ECC71"));
                    }
                    break;
                    
                case "Bureau":
                    BureauMedContent.Visibility = Visibility.Visible;
                    if (BureauControlsZone != null) BureauControlsZone.Visibility = Visibility.Visible;
                    InitializeMedService();
                    InitializeBureauService();

                    if (!string.IsNullOrEmpty(initialBureauTool))
                    {
                        bool selectionChangedWillFire = false;
                        if (BureauToolsCombo != null)
                        {
                            foreach (ComboBoxItem item in BureauToolsCombo.Items)
                            {
                                if (string.Equals(item.Content?.ToString(), initialBureauTool, StringComparison.OrdinalIgnoreCase))
                                {
                                    if (BureauToolsCombo.SelectedItem != item)
                                    {
                                        selectionChangedWillFire = true;
                                        BureauToolsCombo.SelectedItem = item;
                                    }
                                    break;
                                }
                            }
                        }

                        if (!selectionChangedWillFire)
                        {
                            BureauMedContent?.EmbedTool(initialBureauTool);
                        }
                    }
                    else
                    {
                        // L'agenda est l'écran d'accueil du Bureau : c'est ce qu'on vient consulter
                        // le plus souvent, et la zone ne doit jamais s'ouvrir vide.
                        BureauMedContent.AfficherAccueil();
                    }
                    if (BureauRetourDossierBtn != null)
                    {
                        if (_selectedPatient != null)
                        {
                            BureauRetourDossierBtn.Content = $"↩ Dossier ({_selectedPatient.Prenom} {_selectedPatient.Nom})";
                            BureauRetourDossierBtn.Visibility = Visibility.Visible;
                        }
                        else
                        {
                            BureauRetourDossierBtn.Visibility = Visibility.Collapsed;
                        }
                    }
                    if (BureauSuiviRasBtn != null)
                    {
                        BureauSuiviRasBtn.Visibility = _selectedPatient != null
                            ? Visibility.Visible : Visibility.Collapsed;
                    }
                    if (StatusTextBlock != null)
                    {
                        StatusTextBlock.Text = "Mode Med – Bureau activé";
                        StatusTextBlock.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#9B59B6"));
                    }
                    break;

                case "Consultation":
                    ConsultationModeContent.Visibility = Visibility.Visible;
                    if (PatientSearchZone != null) PatientSearchZone.Visibility = Visibility.Visible;
                    if (_selectedPatient != null && PatientCardPanel != null) PatientCardPanel.Visibility = Visibility.Visible;
                    // Charger le patient si sélectionné
                    if (_selectedPatient != null)
                    {
                        ConsultationModeContent.LoadPatient(_selectedPatient);
                    }
                    if (StatusTextBlock != null)
                    {
                        StatusTextBlock.Text = "Mode Consultation activé";
                        StatusTextBlock.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#4A90A4"));
                    }
                    break;

                case "Pilotage":
                    PilotageContent.Visibility = Visibility.Visible;
                    
                    if (!_isPilotageInitialized)
                    {
                        PilotageContent.Initialize(_patientIndex, _pilotageAgentService, _firebaseService, _openAIService, _settings);
                        
                        // S'abonner aux événements du PilotageContent
                        PilotageContent.StatusChanged += (s, msg) => {
                            if (StatusTextBlock != null)
                            {
                                StatusTextBlock.Text = msg;
                                StatusTextBlock.Foreground = new SolidColorBrush(Colors.Green);
                            }
                        };
                        
                        PilotageContent.NavigateToPatientRequested += (s, patientName) => {
                            // Chercher le patient et basculer en mode Console
                            var patient = _patientIndex.GetAllPatients()
                                .FirstOrDefault(p => p.NomComplet.Equals(patientName, StringComparison.OrdinalIgnoreCase));
                            
                            if (patient != null) {
                                LoadPatientAsync(patient);
                                SwitchMode("Console");
                            }
                        };
                        _isPilotageInitialized = true;
                    }
                    else
                    {
                        PilotageContent.RefreshTokensTab();
                    }
                    if (StatusTextBlock != null)
                    {
                        StatusTextBlock.Text = "Mode Pilotage activé — Parent'aile";
                        StatusTextBlock.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E67E22"));
                    }
                    break;
            }

            UpdateNavButtonStyles(mode);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Erreur lors du changement de mode ({mode}):\n{ex.Message}\n\n{ex.StackTrace}", "Crash évité", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
 
    /// <summary>
    /// Initialise le service Med et connecte l'AccueilMedControl
    /// </summary>
    private void InitializeMedService()
    {
        // Créer les services si nécessaire
        _secureStorageService ??= new SecureStorageService();
        _agentConfigService ??= new AgentConfigService();
 
        if (_medAgentService == null)
        {
            _medAgentService = new MedAgentService(_agentConfigService, _llmFactory, _secureStorageService)
            {
                // Le poste de Med parle par llama.cpp, sur le modèle de l'étape « Secrétaire »
                EtapeModeles = _etapeModeles,

                // Élise : sa personnalité, le ton du moment et les faits du jour, recalculés à chaque
                // message, avec ce que le Docteur a écrit dans sa Mémoire de Med (relue à chaque fois)
                ConsigneDynamique = () => Services.Journee.EliseConsigne.Construire(
                    new MedMemoryService().Memory.ToContextString())
            };
 
            // Initialiser le contrôle Accueil Med avec le service
            AccueilMedContent.Initialize(_medAgentService);

            // Parler à Med avec le Whisper interne, plus avec Handy (16/10/2026)
            if (_whisperStreamingService != null)
                AccueilMedContent.UtiliserWhisper(_whisperStreamingService);
 
            System.Diagnostics.Debug.WriteLine("[MainWindow] MedAgentService initialisé");
        }
    }
 
    private void InitializeBureauService()
    {
        if (_medAgentService != null)
        {
            BureauMedContent.Initialize(_medAgentService);
        }
        BureauMedContent.InitializeAtelier(_llmFactory);

        if (!_cadreBureauSuivi)
        {
            BureauMedContent.ContenuCadreChange += AjusterBoutonsCadreBureau;
            BureauMedContent.DossierDemande += OuvrirDossierDepuisAgenda;
            BureauMedContent.CreationDossierDemandee += CreerDossierDepuisAgenda;
            _cadreBureauSuivi = true;
        }
    }

    private bool _cadreBureauSuivi;

    /// <summary>
    /// Ouvre la création d'un dossier patient, champs déjà remplis. UN SEUL chemin de création
    /// dans Med, quelle que soit la porte d'entrée — la barre de recherche ou l'agenda — pour que
    /// la protection contre les doublons s'applique partout de la même façon.
    /// </summary>
    /// <returns>Vrai si un dossier est désormais ouvert — le nouveau, ou l'ancien retrouvé.</returns>
    private bool CreerDossierPatient(string prenom, string nom, string? naissance, string? sexe)
    {
        var dialog = new CreatePatientDialog(prenom, nom, naissance, sexe) { Owner = this };
        return dialog.ShowDialog() == true && dialog.Result != null
            && EnregistrerNouveauPatient(dialog.Result);
    }

    /// <summary>
    /// Enregistre un nouveau dossier, avec la garde contre les doublons : si un dossier porte
    /// déjà ce nom, Med ne tranche pas — il demande s'il s'agit de l'ancien ou d'un nouveau.
    /// </summary>
    private bool EnregistrerNouveauPatient(PatientMetadata resultat)
    {
        resultat.NumeroDossier = _patientIdService.GenerateNewNumeroDossier();

        var (success, message, id, path) = _patientIndex.Upsert(resultat);

        if (!success && message.StartsWith("DUPLICATE_DETECTED"))
        {
            // Message de la forme DUPLICATE_DETECTED|Id|NomComplet|Date
            var parts = message.Split('|');
            var existingId   = parts.Length > 1 ? parts[1] : "";
            var existingName = parts.Length > 2 ? parts[2] : "";
            var existingDob  = parts.Length > 3 ? parts[3] : "";

            var newId   = $"{resultat.Nom}_{resultat.Prenom.Replace(" ", "_")}";
            var newName = $"{resultat.Prenom} {resultat.Nom}";
            var newDob  = !string.IsNullOrEmpty(resultat.Dob) && DateTime.TryParse(resultat.Dob, out var d)
                        ? d.ToString("dd/MM/yyyy") : "";

            var duplicateDialog = new Dialogs.DuplicatePatientDialog(
                existingId, existingName, existingDob, newName, newDob, newId) { Owner = this };

            if (duplicateDialog.ShowDialog() == true)
            {
                if (duplicateDialog.Result == Dialogs.DuplicateDialogResult.UseExisting)
                {
                    var existingPatient = _patientIndex.GetAllPatients().FirstOrDefault(p => p.Id == existingId);
                    if (existingPatient != null)
                    {
                        LoadPatientAsync(existingPatient);
                        StatusTextBlock.Text = $"✓ Patient existant chargé: {existingName}";
                        StatusTextBlock.Foreground = new SolidColorBrush(Colors.Green);
                        return true;
                    }
                }
                else if (duplicateDialog.Result == Dialogs.DuplicateDialogResult.CreateAnyway)
                {
                    StatusTextBlock.Text = "⚠️ Création annulée - Doublon détecté. Modifiez le nom pour créer un nouveau dossier.";
                    StatusTextBlock.Foreground = new SolidColorBrush(Colors.Orange);
                }
                // Sinon Cancel → ne rien faire
            }
            return false;
        }

        if (success && id != null && path != null)
        {
            LoadPatientAsync(new PatientIndexEntry
            {
                Id            = id,
                NumeroDossier = resultat.NumeroDossier,
                Prenom        = resultat.Prenom,
                Nom           = resultat.Nom,
                Dob           = resultat.Dob,
                Sexe          = resultat.Sexe,
                DirectoryPath = path
            });
            LoadPatientsInPanel();
            return true;
        }

        StatusTextBlock.Text = $"❌ {message}";
        StatusTextBlock.Foreground = new SolidColorBrush(Colors.Red);
        return false;
    }

    /// <summary>
    /// Un clic sur un rendez-vous de l'agenda ouvre le dossier en mode Consultation. Rien de
    /// plus : pas de consultation démarrée, pas de note créée, et jamais rien écrit dans
    /// Doctolib. C'est le geste du matin — l'agenda devient la porte d'entrée de la journée.
    /// </summary>
    private void OuvrirDossierDepuisAgenda(string dossier)
    {
        if (string.IsNullOrWhiteSpace(dossier)) return;

        var patient = _patientIndex.GetAllPatients()
            .FirstOrDefault(p => string.Equals(p.Id, dossier, StringComparison.OrdinalIgnoreCase));

        if (patient == null)
        {
            // Le dossier a été renommé ou supprimé depuis le rapprochement. On le dit plutôt que
            // de basculer sur un écran vide.
            MessageBox.Show(
                $"Le dossier « {dossier} » n'existe plus dans Med.\n\n" +
                "Il a pu être renommé ou supprimé depuis la dernière mise à jour de l'agenda. " +
                "Relancez « Mettre à jour » pour refaire le rapprochement.",
                "Dossier introuvable", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        LoadPatientAsync(patient);
        SwitchMode("Consultation");
    }

    /// <summary>
    /// Création d'un dossier depuis l'agenda, pour un patient vu à l'écran Doctolib et que Med
    /// n'a pas retrouvé chez lui — le plus souvent une première consultation. Les champs sont
    /// pré-remplis avec ce qui a été lu ; la garde contre les doublons s'applique comme partout,
    /// c'est le même chemin que la création depuis la barre de recherche.
    /// </summary>
    private void CreerDossierDepuisAgenda(Models.Agenda.RendezVous rdv)
    {
        var prenom = rdv.Prenom.Trim();
        var nom    = rdv.Nom.Trim();

        // Les noms lus à l'écran arrivent parfois en un seul bloc. Plutôt que de deviner, on
        // laisse le médecin corriger dans la fenêtre : elle s'ouvre avec ce qu'on a.
        if (prenom.Length == 0 && nom.Contains(' '))
        {
            var mots = nom.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            nom    = string.Join(" ", mots.Take(mots.Length - 1));
            prenom = mots[^1];
        }

        // Le dossier créé s'ouvre en Consultation, comme un clic sur un rendez-vous déjà rattaché :
        // le geste doit mener au même endroit, qu'il ait fallu créer le dossier ou non.
        if (CreerDossierPatient(prenom, nom, rdv.DateNaissance?.ToString("yyyy-MM-dd"), null))
            SwitchMode("Consultation");
    }

    /// <summary>
    /// Les boutons de capture n'ont de sens que devant Doctolib intégré dans le cadre. Masqués
    /// le reste du temps, pour que l'écran de l'agenda reste net (demandé le 25/09/2026).
    /// </summary>
    private void AjusterBoutonsCadreBureau(bool applicationEmbarquee, bool estDoctolib)
    {
        var surDoctolib = estDoctolib ? Visibility.Visible : Visibility.Collapsed;
        if (BureauCaptureSemaineBtn != null) BureauCaptureSemaineBtn.Visibility = surDoctolib;
        if (BureauCaptureJourBtn != null) BureauCaptureJourBtn.Visibility = surDoctolib;

        // L'import des infos patient exige un patient sélectionné dans Med : sans lui, le bouton
        // ne peut rien faire d'autre qu'afficher un avertissement.
        if (BureauImporterBtn != null)
            BureauImporterBtn.Visibility = estDoctolib && _selectedPatient != null
                ? Visibility.Visible : Visibility.Collapsed;

        // Capture d'ordonnance sécurisée : visible sur Doctolib quand un patient est actif
        if (BureauCaptureOrdonnanceBtn != null)
            BureauCaptureOrdonnanceBtn.Visibility = estDoctolib && _selectedPatient != null
                ? Visibility.Visible : Visibility.Collapsed;

        // Suivi RAS rapide : visible quand un patient est actif dans le cadre Bureau
        if (BureauSuiviRasBtn != null)
            BureauSuiviRasBtn.Visibility = _selectedPatient != null
                ? Visibility.Visible : Visibility.Collapsed;

        // Bouton de retour direct vers le dossier de consultation du patient
        if (BureauRetourDossierBtn != null)
        {
            if (_selectedPatient != null)
            {
                BureauRetourDossierBtn.Content = $"↩ Dossier ({_selectedPatient.Prenom} {_selectedPatient.Nom})";
                BureauRetourDossierBtn.Visibility = Visibility.Visible;
            }
            else
            {
                BureauRetourDossierBtn.Visibility = Visibility.Collapsed;
            }
        }
    }

    // Gestionnaires des boutons Bureau (header)
    private void BureauIntegrerBtn_Click(object sender, RoutedEventArgs e)
    {
        if (BureauToolsCombo.SelectedItem is ComboBoxItem item)
        {
            string toolName = item.Content?.ToString() ?? "Firefox";
            BureauMedContent.EmbedTool(toolName);
        }
    }

    private void BureauLibererBtn_Click(object sender, RoutedEventArgs e)
    {
        BureauMedContent.ReleaseTool();
    }

    private void BureauAnalyserBtn_Click(object sender, RoutedEventArgs e)
    {
        BureauMedContent.AnalyzeTool();
    }

    private void BureauCaptureSemaineBtn_Click(object sender, RoutedEventArgs e)
        => BureauMedContent.CapturerPourAgenda(Services.Agenda.AgendaCaptureService.VueSemaine);

    private void BureauCaptureJourBtn_Click(object sender, RoutedEventArgs e)
        => BureauMedContent.CapturerPourAgenda(Services.Agenda.AgendaCaptureService.VueJour);

    private void BureauImporterBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedPatient == null)
        {
            MessageBox.Show(
                "Sélectionnez un patient avant d'importer depuis Doctolib.",
                "Import Doctolib",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var llm = _llmFactory.GetCurrentProvider();

        var dialog = new Dialogs.DoctolibImportDialog(
            () => BureauMedContent.CaptureZone(),
            _selectedPatient,
            _pathService,
            llm);

        dialog.Owner = this;
        if (dialog.ShowDialog() == true)
        {
            // Recharger le patient pour mettre à jour l'UI
            LoadPatientAsync(_selectedPatient);
        }
    }

    private async void BureauCaptureOrdonnanceBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedPatient == null)
        {
            MessageBox.Show(
                "Sélectionnez un patient avant de capturer une ordonnance.",
                "Capture Ordonnance",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        try
        {
            StatusTextBlock.Text = "📸 Capture de l'ordonnance Doctolib en cours...";
            StatusTextBlock.Foreground = new SolidColorBrush(Colors.Blue);

            // 1. Capture de la zone écran du Bureau (Doctolib)
            byte[]? captureBytes = BureauMedContent.CaptureZone();
            if (captureBytes == null || captureBytes.Length == 0)
            {
                MessageBox.Show(
                    "Capture impossible : assurez-vous que la fenêtre Doctolib avec l'ordonnance est affichée dans le cadre Bureau.",
                    "Capture Ordonnance",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                StatusTextBlock.Text = "⚠️ Échec de la capture d'écran";
                StatusTextBlock.Foreground = new SolidColorBrush(Colors.Orange);
                return;
            }

            // 2. Conversion de l'image capturée en PDF haute fidélité via PdfSharp
            var patientName = _selectedPatient.NomComplet;
            var documentsDir = _pathService.GetDocumentsDirectory(patientName);
            var ordonnancesDir = Path.Combine(documentsDir, DocumentCategories.Ordonnances);
            if (!Directory.Exists(ordonnancesDir))
            {
                Directory.CreateDirectory(ordonnancesDir);
            }

            var now = DateTime.Now;
            var baseFileName = $"{now:yyyy-MM-dd_HHmm}_Ordonnance_Securisee";
            var pdfPath = Path.Combine(ordonnancesDir, $"{baseFileName}.pdf");

            int version = 2;
            while (File.Exists(pdfPath))
            {
                pdfPath = Path.Combine(ordonnancesDir, $"{baseFileName}-v{version}.pdf");
                version++;
            }

            using (var pdfDoc = new PdfSharp.Pdf.PdfDocument())
            {
                var page = pdfDoc.AddPage();
                using var ms = new MemoryStream(captureBytes);
                using var xImage = PdfSharp.Drawing.XImage.FromStream(ms);
                page.Width = PdfSharp.Drawing.XUnit.FromPoint(xImage.PointWidth);
                page.Height = PdfSharp.Drawing.XUnit.FromPoint(xImage.PointHeight);
                using var xGraphics = PdfSharp.Drawing.XGraphics.FromPdfPage(page);
                xGraphics.DrawImage(xImage, 0, 0);
                pdfDoc.Save(pdfPath);
            }

            var pdfFileName = Path.GetFileName(pdfPath);

            // 3. OCR rapide optionnel pour détecter les molécules prescrites (TDAH / psychotropes)
            string moleculesDetectees = "";
            try
            {
                var tempImgPath = Path.Combine(Path.GetTempPath(), $"ord_capture_{Guid.NewGuid():N}.png");
                File.WriteAllBytes(tempImgPath, captureBytes);
                try
                {
                    var ocrService = new TesseractOCRService();
                    var (ocrOk, ocrText, _, _) = ocrService.ExtractTextFromImage(tempImgPath);
                    if (ocrOk && !string.IsNullOrWhiteSpace(ocrText))
                    {
                        var lower = ocrText.ToLowerInvariant();
                        var detected = new List<string>();
                        string[] knownMeds = { "quasym", "concerta", "ritaline", "medikinet", "strattera", "atomoxetine", "methylphenidate", "terian", "abilify", "aripiprazole", "risperdal", "risperidone", "zoloft", "sertraline", "prozac", "fluoxetine" };
                        foreach (var med in knownMeds)
                        {
                            if (lower.Contains(med))
                            {
                                detected.Add(char.ToUpper(med[0]) + med.Substring(1));
                            }
                        }
                        if (detected.Count > 0)
                        {
                            moleculesDetectees = string.Join(", ", detected.Distinct());
                        }
                    }
                }
                finally
                {
                    if (File.Exists(tempImgPath)) File.Delete(tempImgPath);
                }
            }
            catch
            {
                // OCR silencieux si tesseract absent ou indisponible
            }

            // 4. Indexer le document dans le dossier patient
            string docSummary = string.IsNullOrEmpty(moleculesDetectees)
                ? $"Ordonnance sécurisée émise via Doctolib le {now:dd/MM/yyyy à HH:mm}"
                : $"Ordonnance sécurisée ({moleculesDetectees}) émise via Doctolib le {now:dd/MM/yyyy à HH:mm}";

            await _documentService.RegisterOrdonnanceSecuriseeAsync(pdfPath, patientName, docSummary);

            // 5. Créer une note de consultation horodatée pour traçabilité clinique complète
            var noteContent = new StringBuilder();
            noteContent.AppendLine("# Ordonnance sécurisée (Doctolib)");
            noteContent.AppendLine();
            noteContent.AppendLine($"- **Date et heure :** {now:dd/MM/yyyy à HH:mm}");
            noteContent.AppendLine($"- **Patient :** {_selectedPatient.Prenom} {_selectedPatient.Nom}");
            noteContent.AppendLine($"- **Type d'acte :** Prescription sécurisée émise sur Doctolib");
            noteContent.AppendLine($"- **Document archivé :** `{pdfFileName}` (Dossier : Documents ➔ Ordonnances)");
            if (!string.IsNullOrEmpty(moleculesDetectees))
            {
                noteContent.AppendLine($"- **Traitement identifié :** **{moleculesDetectees}**");
            }
            noteContent.AppendLine();
            noteContent.AppendLine("> ℹ️ *Cette note et l'ordonnance PDF ont été enregistrées automatiquement au dossier via la passerelle Doctolib.*");

            _storageService.SaveStructuredNote(
                patientName,
                noteContent.ToString(),
                $"Ordonnance sécurisée ({now:dd/MM/yyyy})");

            // 6. Rafraîchir les contrôles
            DocumentsControlPanel.SetCurrentPatient(_selectedPatient);

            StatusTextBlock.Text = $"✅ Ordonnance sécurisée archivée ({pdfFileName})";
            StatusTextBlock.Foreground = new SolidColorBrush(Colors.Green);

            // 7. Dialogue de confirmation et retour rapide au dossier
            var message = $"L'ordonnance sécurisée a été convertie en PDF et archivée au dossier de {_selectedPatient.Prenom} {_selectedPatient.Nom} :\n\n" +
                          $"• Fichier : {pdfFileName}\n" +
                          $"• Emplacement : Documents ➔ Ordonnances\n" +
                          (!string.IsNullOrEmpty(moleculesDetectees) ? $"• Traitement détecté : {moleculesDetectees}\n" : "") +
                          $"• Traçabilité : Note horodatée ajoutée à l'historique des consultations\n\n" +
                          $"Souhaitez-vous retourner au dossier de consultation du patient ?";

            var res = MessageBox.Show(message, "Ordonnance sécurisée archivée", MessageBoxButton.YesNo, MessageBoxImage.Information);
            if (res == MessageBoxResult.Yes)
            {
                SwitchMode("Consultation");
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"Erreur lors de l'archivage de l'ordonnance :\n\n{ex.Message}",
                "Erreur Ordonnance",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            StatusTextBlock.Text = $"❌ Erreur ordonnance: {ex.Message}";
            StatusTextBlock.Foreground = new SolidColorBrush(Colors.Red);
        }
    }

    private void BureauRetourDossierBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedPatient != null)
        {
            SwitchMode("Consultation");
            StatusTextBlock.Text = $"📁 Retour au dossier de consultation de {_selectedPatient.Prenom} {_selectedPatient.Nom}";
            StatusTextBlock.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#4A90A4"));
        }
        else
        {
            SwitchMode("Consultation");
        }
    }

    private void BureauSuiviRasBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedPatient == null)
        {
            MessageBox.Show(
                "Sélectionnez un patient avant d'enregistrer une consultation de suivi.",
                "Suivi RAS",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var confirm = MessageBox.Show(
            $"Confirmez-vous l'enregistrement d'une consultation de suivi 'RAS' pour {_selectedPatient.Prenom} {_selectedPatient.Nom} ?\n\n" +
            $"• Date : {DateTime.Now:dd/MM/yyyy à HH:mm}\n" +
            $"• Contenu : Patient stable, va bien, pas d'effets secondaires, traitement inchangé.",
            "Enregistrer Suivi RAS",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes) return;

        try
        {
            var now = DateTime.Now;
            var noteContent = new StringBuilder();
            noteContent.AppendLine($"# Consultation de suivi — {now:dd/MM/yyyy}");
            noteContent.AppendLine();
            noteContent.AppendLine($"- **Date et heure :** {now:dd/MM/yyyy à HH:mm}");
            noteContent.AppendLine($"- **Patient :** {_selectedPatient.Prenom} {_selectedPatient.Nom}");
            noteContent.AppendLine($"- **Évaluation clinique :** RAS — Va bien. Situation stable.");
            noteContent.AppendLine($"- **Tolérance / Effets secondaires :** Pas d'effets indésirables rapportés.");
            noteContent.AppendLine($"- **Observance :** Adhésion thérapeutique satisfaisante.");
            noteContent.AppendLine($"- **Conduite à tenir :** Poursuite de la prise en charge selon calendrier habituel.");
            noteContent.AppendLine();
            noteContent.AppendLine("> ℹ️ *Consultation enregistrée en 1 clic depuis la passerelle Bureau/Doctolib.*");

            var (success, msg, filePath) = _storageService.SaveStructuredNote(
                _selectedPatient.NomComplet,
                noteContent.ToString(),
                $"Suivi RAS ({now:dd/MM/yyyy})");

            if (success)
            {
                StatusTextBlock.Text = $"✅ Suivi RAS enregistré pour {_selectedPatient.Prenom} {_selectedPatient.Nom}";
                StatusTextBlock.Foreground = new SolidColorBrush(Colors.Green);

                var res = MessageBox.Show(
                    $"La consultation de suivi 'RAS' a été enregistrée avec succès dans le dossier de {_selectedPatient.Prenom} {_selectedPatient.Nom}.\n\n" +
                    $"Souhaitez-vous retourner au dossier de consultation du patient ?",
                    "Suivi RAS enregistré",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Information);

                if (res == MessageBoxResult.Yes)
                {
                    SwitchMode("Consultation");
                }
            }
            else
            {
                MessageBox.Show($"Erreur lors de l'enregistrement : {msg}", "Erreur", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Erreur inattendue : {ex.Message}", "Erreur", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BureauToolsCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // Ignorer pendant l'initialisation ou si pas en mode Bureau
        if (!IsLoaded || BureauMedContent?.Visibility != Visibility.Visible) return;

        if (BureauToolsCombo.SelectedItem is ComboBoxItem item)
        {
            string toolName = item.Content?.ToString() ?? "Firefox";
            // EmbedTool libère automatiquement l'ancienne app avant d'intégrer la nouvelle
            BureauMedContent.EmbedTool(toolName);
        }
    }

    // ===== BLOC PATIENTLISTCONTROL SUPPRIMÉ =====
    // Code migré vers Views/Patients/PatientListControl.xaml.cs
    // Supprimé le 23/11/2025 après validation
 
    private void AnalysePromptsBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            // Vérifier si la fenêtre existe déjà
            if (_promptsDialog != null)
            {
                // Fenêtre déjà ouverte → La mettre au premier plan
                _promptsDialog.Activate();
                _promptsDialog.Focus();
 
                StatusTextBlock.Text = "✓ Fenêtre Prompts déjà ouverte - Mise au premier plan";
                StatusTextBlock.Foreground = new SolidColorBrush(Colors.Blue);
                return;
            }
 
            StatusTextBlock.Text = "⏳ Ouverture...";
            StatusTextBlock.Foreground = new SolidColorBrush(Colors.Blue);
 
            _promptsDialog = new PromptsAnalysisDialog(_promptConfigService, _promptReformulationService); // ✅ Passer les instances partagées
            _promptsDialog.Owner = this;
 
            // Nettoyer la référence quand la fenêtre est fermée
            _promptsDialog.Closed += (s, args) => _promptsDialog = null;
 
            _promptsDialog.Show();  // Non-modal: permet d'utiliser l'app principale en même temps
 
            StatusTextBlock.Text = "✓ Dialogue ouvert (non-modal)";
            StatusTextBlock.Foreground = new SolidColorBrush(Colors.Green);
        }
        catch (Exception ex)
        {
            // Nettoyer la référence en cas d'erreur
            _promptsDialog = null;
 
            MessageBox.Show(
                $"Erreur lors de l'ouverture du dialogue :\n\n{ex.Message}\n\nStack Trace:\n{ex.StackTrace}",
                "Erreur d'initialisation",
                MessageBoxButton.OK,
                MessageBoxImage.Error
            );
 
            StatusTextBlock.Text = $"❌ Erreur: {ex.Message}";
            StatusTextBlock.Foreground = new SolidColorBrush(Colors.Red);
        }
    }
    private void OpenPatientFolderBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedPatient != null)
        {
            try
            {
                System.Diagnostics.Process.Start("explorer.exe", _selectedPatient.DirectoryPath);
                StatusTextBlock.Text = "📁 Dossier ouvert";
                StatusTextBlock.Foreground = new SolidColorBrush(Colors.Blue);
            }
            catch (Exception ex)
            {
                StatusTextBlock.Text = $"❌ {ex.Message}";
                StatusTextBlock.Foreground = new SolidColorBrush(Colors.Red);
            }
        }
    }

    /// <summary>Carte du patient : à la place du dossier bleu, un second clic y revient.</summary>
    private async void OpenCarteBtn_Click(object sender, RoutedEventArgs e)
    {
        var vm = ConsultationModeContent.GetViewModel();
        if (vm?.CurrentPatient == null)
        {
            StatusTextBlock.Text = "⚠️ Sélectionnez un patient pour voir sa carte.";
            StatusTextBlock.Foreground = new SolidColorBrush(Colors.Orange);
            return;
        }
        await vm.BasculerCarteAsync();
    }

    private void OpenDoctolibBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedPatient == null)
        {
            StatusTextBlock.Text = "⚠️ Veuillez sélectionner un patient avant de basculer vers Doctolib.";
            StatusTextBlock.Foreground = new SolidColorBrush(Colors.Orange);
            return;
        }

        try
        {
            // 1. Mémoriser et copier le nom du patient dans le presse-papier pour recherche rapide
            string patientNomComplet = $"{_selectedPatient.Prenom} {_selectedPatient.Nom}";
            try
            {
                Clipboard.SetText(patientNomComplet);
            }
            catch { /* Protection contre accès concurrentiel presse-papier */ }

            // 2. Basculer vers le mode Bureau avec Doctolib comme outil cible
            SwitchMode("Bureau", initialBureauTool: "Doctolib");

            // 3. Mettre à jour le bouton retour vers le dossier du patient
            if (BureauRetourDossierBtn != null)
            {
                BureauRetourDossierBtn.Content = $"↩ Dossier ({_selectedPatient.Prenom} {_selectedPatient.Nom})";
                BureauRetourDossierBtn.Visibility = Visibility.Visible;
            }

            StatusTextBlock.Text = $"🔗 Doctolib ouvert — '{patientNomComplet}' copié dans le presse-papier (Ctrl+V pour rechercher)";
            StatusTextBlock.Foreground = new SolidColorBrush((Color)ColorConverter.ConvertFromString("#0596DE"));
        }
        catch (Exception ex)
        {
            StatusTextBlock.Text = $"❌ Erreur Doctolib: {ex.Message}";
            StatusTextBlock.Foreground = new SolidColorBrush(Colors.Red);
        }
    }
    private async void StructurerButton_Click(object sender, RoutedEventArgs e)
    {
        if (_selectedPatient == null)
        {
            StatusTextBlock.Text = "⚠️ Veuillez d'abord sélectionner un patient.";
            StatusTextBlock.Foreground = new SolidColorBrush(Colors.Orange);
            return;
        }
 
        if (string.IsNullOrWhiteSpace(NotesControlPanel.RawNoteTextBox.Text))
        {
            StatusTextBlock.Text = "⚠️ Veuillez saisir une note brute.";
            StatusTextBlock.Foreground = new SolidColorBrush(Colors.Orange);
            return;
        }
 
        // Désactiver boutons pendant génération
        NotesControlPanel.StructurerBtn.IsEnabled = false;
        NotesControlPanel.ValiderSauvegarderBtn.IsEnabled = false;
        NotesControlPanel.ValiderSauvegarderBtn.Background = new SolidColorBrush(Color.FromRgb(189, 195, 199)); // Gris
        
        StatusTextBlock.Text = "⏳ Structuration en cours...";
        StatusTextBlock.Foreground = new SolidColorBrush(Colors.Blue);
        NotesControlPanel.StructuredNoteTextBox.Document = new FlowDocument();
 
        try
        {
            // ✅ Récupérer le sexe du patient
            var sexe = _selectedPatient.Sexe ?? "M";
 
            // ✅ APPEL MODIFIÉ : Passer le sexe
            var (success, result, relevanceWeight) = await _openAIService.StructurerNoteAsync(
                _selectedPatient.NomComplet,
                sexe,  // ✅ NOUVEAU paramètre
                NotesControlPanel.RawNoteTextBox.Text.Trim()
            );
 
            if (success)
            {
                // NOUVEAU : Stocker le poids de pertinence pour l'utiliser lors de la sauvegarde
                _lastNoteRelevanceWeight = relevanceWeight;
 
                // Nouvelle note structurée → Mode édition direct avec formatage
                NotesControlPanel.StructuredNoteTextBox.IsReadOnly = false;
                NotesControlPanel.StructuredNoteTextBox.Background = new SolidColorBrush(Colors.White);
                
                try
                {
                    // Convertir Markdown en FlowDocument formaté
                    NotesControlPanel.StructuredNoteTextBox.Document = MarkdownFlowDocumentConverter.MarkdownToFlowDocument(result);
                }
                catch
                {
                    // Si erreur, utiliser texte brut
                    var doc = new FlowDocument();
                    doc.Blocks.Add(new Paragraph(new Run(result)));
                    NotesControlPanel.StructuredNoteTextBox.Document = doc;
                }
                
                // NE PAS contrôler manuellement la visibilité - le binding MVVM s'en charge !
                NotesControlPanel.ValiderSauvegarderBtn.Background = new SolidColorBrush(Color.FromRgb(39, 174, 96)); // Vert
                
                StatusTextBlock.Text = "✓ Note structurée avec succès";
                StatusTextBlock.Foreground = new SolidColorBrush(Colors.Green);
            }
            else
            {
                StatusTextBlock.Text = $"❌ {result}";
                StatusTextBlock.Foreground = new SolidColorBrush(Colors.Red);
            }
        }
        catch (Exception ex)
        {
            StatusTextBlock.Text = $"❌ {ex.Message}";
            StatusTextBlock.Foreground = new SolidColorBrush(Colors.Red);
        }
        finally
        {
            NotesControlPanel.StructurerBtn.IsEnabled = true;
        }
    }
private void OnNoteStatusChanged(object? sender, string message)
    {
        StatusTextBlock.Text = message;
        
        // Gérer les couleurs selon le préfixe du message
        if (message.StartsWith("✅") || message.StartsWith("✓"))
            StatusTextBlock.Foreground = new SolidColorBrush(Colors.Green);
        else if (message.StartsWith("❌"))
            StatusTextBlock.Foreground = new SolidColorBrush(Colors.Red);
        else if (message.StartsWith("⏳"))
            StatusTextBlock.Foreground = new SolidColorBrush(Colors.Blue);
        else if (message.StartsWith("⚠️") || message.StartsWith("❓"))
            StatusTextBlock.Foreground = new SolidColorBrush(Colors.Orange);
        else if (message.StartsWith("✏️"))
            StatusTextBlock.Foreground = new SolidColorBrush(Colors.Orange);
        else
            StatusTextBlock.Foreground = new SolidColorBrush(Colors.Gray);
    }
   private void OnNoteContentLoaded(object? sender, (string filePath, string content) data)
    {
        var (filePath, content) = data;
        
        try
        {
            // Convertir Markdown → FlowDocument
            NotesControlPanel.StructuredNoteTextBox.Document = MarkdownFlowDocumentConverter.MarkdownToFlowDocument(content);
            
            // Mode lecture seule
            NotesControlPanel.StructuredNoteTextBox.IsReadOnly = true;
            NotesControlPanel.StructuredNoteTextBox.Background = new SolidColorBrush(Color.FromRgb(250, 250, 250));
            
            // NE PAS contrôler manuellement la visibilité - le binding MVVM s'en charge !
        }
        catch (Exception ex)
        {
            // En cas d'erreur, afficher texte brut
            var fallbackDoc = new FlowDocument();
            fallbackDoc.Blocks.Add(new Paragraph(new Run(content)));
            NotesControlPanel.StructuredNoteTextBox.Document = fallbackDoc;
            
            StatusTextBlock.Text = $"⚠️ Erreur formatage: {ex.Message}";
            StatusTextBlock.Foreground = new SolidColorBrush(Colors.Orange);
        }
    }
    
    private void OnNoteStructured(object? sender, string markdown)
    {
        try
        {
            // Convertir Markdown → FlowDocument
            NotesControlPanel.StructuredNoteTextBox.Document = MarkdownFlowDocumentConverter.MarkdownToFlowDocument(markdown);
            
            // Mode édition (nouvelle note)
            NotesControlPanel.StructuredNoteTextBox.IsReadOnly = false;
            NotesControlPanel.StructuredNoteTextBox.Background = new SolidColorBrush(Colors.White);
            
            // NE PAS contrôler manuellement la visibilité - le binding MVVM s'en charge !
            NotesControlPanel.ValiderSauvegarderBtn.Background = new SolidColorBrush(Color.FromRgb(39, 174, 96)); // Vert
        }
        catch (Exception ex)
        {
            // Si erreur, utiliser texte brut
            var doc = new FlowDocument();
            doc.Blocks.Add(new Paragraph(new Run(markdown)));
            NotesControlPanel.StructuredNoteTextBox.Document = doc;
            
            StatusTextBlock.Text = $"⚠️ Erreur formatage: {ex.Message}";
            StatusTextBlock.Foreground = new SolidColorBrush(Colors.Orange);
        }
    }
    
    private void OnNoteSaveRequested(object? sender, string? filePath)
    {
        // Convertir FlowDocument → Markdown
        var markdown = MarkdownFlowDocumentConverter.FlowDocumentToMarkdown(NotesControlPanel.StructuredNoteTextBox.Document);
        
        // Appeler CompleteSave du ViewModel
        NoteViewModel.CompleteSave(markdown);
    }
    
    private void OnNoteDeleteRequested(object? sender, string filePath)
    {
        // Afficher dialogue de confirmation
        var result = MessageBox.Show(
            $"Êtes-vous sûr de vouloir supprimer cette note ?\n\n{Path.GetFileName(filePath)}",
            "Confirmer la suppression",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning
        );
        
        if (result == MessageBoxResult.Yes)
        {
            NoteViewModel.CompleteDelete();
        }
    }
    
    /// <summary>
    /// Handler pour rafraîchir la liste des PATIENTS après sauvegarde d'une note
    /// Cela met à jour la colonne "Dernière note" dans la liste des patients
    /// </summary>
    private void OnPatientListRefreshRequested(object? sender, EventArgs e)
    {
        // Recharger la liste des patients pour mettre à jour la colonne "Dernière note"
        LoadPatientsInPanel();
    }
    
    /// <summary>
    /// Handler appelé après sauvegarde d'une note
    /// Re-vérifie si le patient a des notes pour activer le menu courriers
    /// </summary>
    private void OnNoteSaved(object? sender, EventArgs e)
    {
        // Re-vérifier si le patient a des notes après sauvegarde
        if (_selectedPatient != null)
        {
            bool hasNotes = PatientHasStructuredNotes(_selectedPatient.NomComplet);
 
            if (hasNotes)
            {
                StatusTextBlock.Text += " - Courriers disponibles";
            }
 
            // NOUVEAU : Rafraîchir le badge de notification de synthèse
            NotesControlPanel.SynthesisViewModel?.UpdateNotificationBadge();
 
            // NOUVEAU : La barre de progression de poids est automatiquement mise à jour par le ViewModel
            System.Diagnostics.Debug.WriteLine("[MainWindow.OnNoteSaved] Badge et poids mis à jour via ViewModel");
        }
    }
    
    /// <summary>
    /// Handler pour vider le RichTextBox après sauvegarde
    /// </summary>
    private void OnNoteClearedAfterSave(object? sender, EventArgs e)
    {
        // Forcer le vidage du RichTextBox en créant un nouveau FlowDocument vide
        NotesControlPanel.StructuredNoteTextBox.Document = new FlowDocument();
    }
 
    /// <summary>
    /// Handler pour forcer la synchronisation du RichTextBox avec le ViewModel
    /// Le binding WPF standard ne fonctionne pas bien avec RichTextBox.IsReadOnly
    /// </summary>
    
    private void NoteViewModel_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(NoteViewModel.IsStructuredNoteReadOnly))
        {
            // Forcer la mise à jour du RichTextBox
            NotesControlPanel.StructuredNoteTextBox.IsReadOnly = NoteViewModel.IsStructuredNoteReadOnly;
 
            // Changer aussi le Background pour indiquer visuellement le mode
            if (NoteViewModel.IsStructuredNoteReadOnly)
            {
                NotesControlPanel.StructuredNoteTextBox.Background = new SolidColorBrush(Color.FromRgb(250, 250, 250)); // Gris clair (lecture seule)
            }
            else
            {
                NotesControlPanel.StructuredNoteTextBox.Background = new SolidColorBrush(Colors.White); // Blanc (édition)
 
                // IMPORTANT: Quand on passe en mode édition, activer immédiatement le bouton Sauvegarder
                // Le handler TextChanged ne se déclenche pas au changement de ReadOnly
                if (NoteViewModel != null)
                {
                    NoteViewModel.IsSauvegarderButtonEnabled = true;
                    ((RelayCommand)NoteViewModel.SaveCommand).RaiseCanExecuteChanged();
                }
            }
        }
    }
    private void StructuredNoteText_TextChanged(object sender, TextChangedEventArgs e)
    {
        // Si on est en mode édition (pas readonly), activer le bouton Sauvegarder
        if (!NotesControlPanel.StructuredNoteTextBox.IsReadOnly && NoteViewModel != null)
        {
            NoteViewModel.IsSauvegarderButtonEnabled = true;
 
            // IMPORTANT: Forcer la réévaluation du Command, même si la valeur était déjà true
            // (car le setter ne déclenche pas de notification si la valeur ne change pas)
            ((RelayCommand)NoteViewModel.SaveCommand).RaiseCanExecuteChanged();
        }
    }
    private void EnterConsultationMode(string content)
    {
 
        // Trouver le Grid parent pour modifier les RowDefinitions
        var parentGrid = FindParentGrid(NotesControlPanel.StructuredNoteTextBox);
        if (parentGrid != null)
        {
            // Sauvegarder la référence
            _notesGrid = parentGrid;
 
            // Masquer Row 0 (Synthèse), Row 1 (séparateur), Row 2 (Actions), Row 3 (Note brute) et Row 4 (séparateur)
            parentGrid.RowDefinitions[0].Height = new GridLength(0); // Synthèse
            parentGrid.RowDefinitions[1].Height = new GridLength(0); // Séparateur
            parentGrid.RowDefinitions[2].Height = new GridLength(0); // Actions
            parentGrid.RowDefinitions[3].Height = new GridLength(0); // Note brute
            parentGrid.RowDefinitions[4].Height = new GridLength(0); // Séparateur
        }
 
        // Masquer le label "Note brute" et le label "Note structurée"
        NotesControlPanel.RawNoteLabelBlock.Visibility = Visibility.Collapsed;
        NotesControlPanel.StructuredNoteLabelBlock.Visibility = Visibility.Collapsed;
 
        // Masquer bouton Structurer
        NotesControlPanel.StructurerBtn.Visibility = Visibility.Collapsed;
 
        // Afficher bouton Fermer
        NotesControlPanel.FermerConsultationBtn.Visibility = Visibility.Visible;
 
        // Charger en mode lecture seule avec contenu formaté (Markdown → FlowDocument)
        NotesControlPanel.StructuredNoteTextBox.IsReadOnly = true;
        NotesControlPanel.StructuredNoteTextBox.Background = new SolidColorBrush(Color.FromRgb(250, 250, 250));
 
        try
        {
            // Convertir Markdown en FlowDocument formaté
            NotesControlPanel.StructuredNoteTextBox.Document = MarkdownFlowDocumentConverter.MarkdownToFlowDocument(content);
        }
        catch (Exception ex)
        {
            // En cas d'erreur, afficher le texte brut
            var fallbackDoc = new FlowDocument();
            fallbackDoc.Blocks.Add(new Paragraph(new Run(content)));
            NotesControlPanel.StructuredNoteTextBox.Document = fallbackDoc;
 
            StatusTextBlock.Text = $"⚠️ Erreur formatage: {ex.Message}";
            StatusTextBlock.Foreground = new SolidColorBrush(Colors.Orange);
        }
 
        // NE PAS contrôler manuellement la visibilité - le binding MVVM s'en charge !
    }
      private void FermerConsultationButton_Click(object sender, RoutedEventArgs e)
    {
        ExitConsultationMode();
    }
 
    /// <summary>
    /// Désactive le mode consultation (retour à l'affichage normal)
    /// </summary>
    private void ExitConsultationMode()
    {
        // Restaurer les RowDefinitions
        if (_notesGrid != null)
        {
            // Row 0: Synthèse (Auto)
            _notesGrid.RowDefinitions[0].Height = GridLength.Auto;
 
            // Row 1: Séparateur (10px)
            _notesGrid.RowDefinitions[1].Height = new GridLength(10);
 
            // Row 2: Actions (Auto)
            _notesGrid.RowDefinitions[2].Height = GridLength.Auto;
 
            // Row 3: Note brute (MinHeight=80, MaxHeight=120)
            _notesGrid.RowDefinitions[3].Height = new GridLength(1, GridUnitType.Star);
            _notesGrid.RowDefinitions[3].MinHeight = 80;
            _notesGrid.RowDefinitions[3].MaxHeight = 120;
 
            // Row 4: Séparateur (3px)
            _notesGrid.RowDefinitions[4].Height = new GridLength(3);
 
            // Row 5: Note structurée (*)
            _notesGrid.RowDefinitions[5].Height = new GridLength(1, GridUnitType.Star);
        }
 
        // Réafficher les labels
        NotesControlPanel.RawNoteLabelBlock.Visibility = Visibility.Visible;
        NotesControlPanel.StructuredNoteLabelBlock.Visibility = Visibility.Visible;
 
        // Réafficher bouton Structurer
        NotesControlPanel.StructurerBtn.Visibility = Visibility.Visible;
 
        // Masquer bouton Fermer
        NotesControlPanel.FermerConsultationBtn.Visibility = Visibility.Collapsed;
 
        // Vider les zones
        NotesControlPanel.RawNoteTextBox.Text = string.Empty;
        NotesControlPanel.StructuredNoteTextBox.Document = new FlowDocument(); // RichTextBox utilise Document
 
        // NE PAS contrôler manuellement la visibilité - le binding MVVM s'en charge !
 
        // Désélectionner la note dans la liste
        NotesList.SelectedItem = null;
 
        StatusTextBlock.Text = "✓ Mode normal rétabli";
        StatusTextBlock.Foreground = new SolidColorBrush(Colors.Gray);
    }
    private Grid? FindParentGrid(DependencyObject child)
    {
        var parent = System.Windows.Media.VisualTreeHelper.GetParent(child);
 
        while (parent != null)
        {
            if (parent is Grid grid && grid.RowDefinitions.Count == 6)
            {
                return grid;
            }
            parent = System.Windows.Media.VisualTreeHelper.GetParent(parent);
        }
 
        return null;
    }
    
 
}