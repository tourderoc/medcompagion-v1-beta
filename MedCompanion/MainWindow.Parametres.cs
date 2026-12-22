using System;
using System.Windows;
using MedCompanion.Dialogs;
using MedCompanion.Services;

namespace MedCompanion;

public partial class MainWindow : Window
{
    private SecureStorageService? _secureStorageService;
    private WindowStateService? _windowStateService;
    private AgentConfigService? _agentConfigService;
    private MedAgentService? _medAgentService;

    /// <summary>
    /// Handler pour le bouton Paramètres
    /// </summary>
    private void ParametresBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            // Créer les services s'ils n'existent pas encore
            _secureStorageService ??= new SecureStorageService();
            _windowStateService ??= new WindowStateService();

            // Ouvrir le dialogue de paramètres (✅ AVEC PromptTracker)
            var dialog = new ParametresDialog(_secureStorageService, _windowStateService, _llmFactory, _promptTracker);
            dialog.Owner = this;
            
            if (dialog.ShowDialog() == true && dialog.SettingsSaved)
            {
                // Les paramètres ont été sauvegardés
                StatusTextBlock.Text = "✅ Paramètres enregistrés";
                StatusTextBlock.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Green);

                // ✅ IMPORTANT: Recharger les settings dans OpenAIService (pour AnonymizationModel, etc.)
                _openAIService.ReloadSettings();

                // Recharger le service LLM avec les nouvelles clés
                _ = ReloadLLMServiceAsync();

                // ✅ Recharger la config des agents et réinitialiser MedAgentService
                _agentConfigService?.Reload();
                _medAgentService?.ResetLLMService();
                _medAgentService?.ReloadWebAgent();
                System.Diagnostics.Debug.WriteLine("[MainWindow] Config agents rechargée, MedAgentService et WebAgent réinitialisés");
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"Erreur lors de l'ouverture des paramètres :\n{ex.Message}",
                "Erreur",
                MessageBoxButton.OK,
                MessageBoxImage.Error
            );
        }
    }

    /// <summary>
    /// Recharge le service LLM avec les nouvelles clés API
    /// </summary>
    private async Task ReloadLLMServiceAsync()
    {
        try
        {
            StatusTextBlock.Text = "⏳ Rechargement du service LLM...";
            StatusTextBlock.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Blue);

            // Réinitialiser le service LLM
            _currentLLMService = await _llmFactory.InitializeAsync();

            // Vérifier la connexion. Pour llama.cpp elle démarre le serveur, qui publie son état : le
            // voyant suit seul. Pour les fournisseurs externes, seul ce résultat est connu.
            var (isConnected, message) = await _currentLLMService.CheckConnectionAsync();

            if (_llmFactory.GetActiveProviderName() != "LlamaCpp")
                _etatFournisseurExterne = (isConnected, message);
            AfficherEtatMoteur();

            if (isConnected)
            {
                StatusTextBlock.Text = "✅ Service LLM rechargé avec succès";
                StatusTextBlock.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Green);
            }
            else
            {
                StatusTextBlock.Text = $"⚠️ {message}";
                StatusTextBlock.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Orange);
            }
        }
        catch (Exception ex)
        {
            if (_llmFactory.GetActiveProviderName() != "LlamaCpp")
                _etatFournisseurExterne = (false, $"Erreur : {ex.Message}");
            AfficherEtatMoteur();

            StatusTextBlock.Text = $"❌ Erreur rechargement LLM: {ex.Message}";
            StatusTextBlock.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Red);
        }
    }

    /// <summary>
    /// Gère l'événement Window_Loaded pour restaurer l'état de la fenêtre
    /// </summary>
    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            // Créer le service si nécessaire
            _windowStateService ??= new WindowStateService();

            // Restaurer l'état de la fenêtre
            _windowStateService.RestoreWindowState(this);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Erreur lors de la restauration de l'état de la fenêtre: {ex.Message}");
        }

        // Sync messages Firebase → dossiers patients locaux (en arrière-plan, silencieux)
        try
        {
            if (_firebaseService.IsConfigured)
            {
                var (success, unreadMessages, error) = await _patientMessageService.FetchAndSyncMessagesAsync();
                if (success)
                {
                    PatientSearchViewModel.UnreadMessageCount = unreadMessages.Count;
                    if (unreadMessages.Count > 0)
                    {
                        StatusTextBlock.Text = $"Messages synchronisés - {unreadMessages.Count} non traité(s)";
                        StatusTextBlock.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Orange);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[Messages] Erreur sync au démarrage: {ex.Message}");
        }

        // Sauvegarde automatique : démarrage, battement horaire et reprise au réveil du poste.
        DemarrerSauvegardeAutomatique();
    }

    /// <summary>
    /// Gère l'événement Window_Closing pour sauvegarder l'état de la fenêtre
    /// </summary>
    private void Window_Closing(object sender, System.ComponentModel.CancelEventArgs e)
    {
        try
        {
            // Créer le service si nécessaire
            _windowStateService ??= new WindowStateService();

            // Sauvegarder l'état de la fenêtre
            _windowStateService.SaveWindowState(this);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Erreur lors de la sauvegarde de l'état de la fenêtre: {ex.Message}");
        }

        // Dernière sauvegarde avant de partir, si elle est configurée et qu'elle a du retard.
        // Placée avant l'arrêt du serveur LLM : elle est modale et peut être interrompue.
        SauvegarderAvantFermeture();
        ArreterSauvegardeAutomatique();
        _samOrdonnanceWatcher?.Dispose();
        _samOrdonnanceWatcher = null;
        _samEcoute?.Dispose();
        _samEcoute = null;
        _planificateurSamSoir?.Dispose();
        _planificateurSamSoir = null;
        _fermetureSoir?.Dispose();
        _fermetureSoir = null;

        // Éviter de laisser llama-server.exe ou dsh web local orphelins après fermeture de l'app.
        Services.Med.MedAgentService.Instance.Arreter();
        Services.LLM.LlamaCppPrelecture.Arreter();
        Services.LLM.LlamaCppServerManager.Stop();

        // Idem pour le serveur de voix Kyutai (~4 Go sur la 5060 Ti)
        try { Services.Voice.KyutaiVoixServeur.ArreterAsync().Wait(TimeSpan.FromSeconds(3)); } catch { }
    }

    /// <summary>
    /// Gère la migration automatique des clés API depuis les variables d'environnement
    /// </summary>
    private void HandleApiKeyMigration(string envKey)
    {
        try
        {
            var result = MessageBox.Show(
                "Une clé API OpenAI a été détectée dans les variables d'environnement.\n\n" +
                "Voulez-vous l'importer dans le stockage sécurisé de l'application ?\n\n" +
                "Cela permettra de gérer vos clés directement depuis l'interface de MedCompanion.",
                "Migration de clé API",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question
            );

            if (result == MessageBoxResult.Yes)
            {
                _secureStorageService ??= new SecureStorageService();
                _secureStorageService.SaveApiKey("OpenAI", envKey);

                MessageBox.Show(
                    "✅ Clé API importée avec succès !\n\n" +
                    "Vous pouvez maintenant gérer vos clés depuis le menu Paramètres (⚙️).",
                    "Migration réussie",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information
                );

                StatusTextBlock.Text = "✅ Clé API OpenAI importée";
                StatusTextBlock.Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Colors.Green);
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                $"Erreur lors de la migration de la clé API :\n{ex.Message}",
                "Erreur",
                MessageBoxButton.OK,
                MessageBoxImage.Error
            );
        }
    }
}
