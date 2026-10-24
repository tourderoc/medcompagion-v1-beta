using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using MedCompanion.Dialogs;
using MedCompanion.Models;
using MedCompanion.Services;
using MedCompanion.Services.Voice;
using MedCompanion.ViewModels;

namespace MedCompanion.Views.Consultation
{
    /// <summary>
    /// Focus Med - Interface principale du Mode Consultation (V2)
    /// Layout 45% / 24% / 31% : Zone Active / Bureau de Med / Zone Archive
    /// </summary>
    public partial class FocusMedControl : UserControl
    {
        private FocusMedViewModel? _viewModel;
        /// <summary>L'écoute du poste : le Whisper interne, fourni par la fenêtre principale
        /// (UtiliserWhisper). Handy, l'ancienne application externe, est retiré du poste le 24/10/2026.</summary>
        private WhisperVoiceInputService? _ecoute;
        private SilenceDetector? _silenceDetector;
        private MedAvatarService? _avatarService;
        private bool _envoiEnCours;

        public FocusMedControl()
        {
            InitializeComponent();
            _viewModel = DataContext as FocusMedViewModel;

            // Gérer Enter pour envoyer le message
            this.PreviewKeyDown += FocusMedControl_PreviewKeyDown;

            // Initialiser les services vocaux
            InitializeVoiceServices();

            // Initialiser le service Avatar
            InitializeAvatarService();

            // La voix et la transcription se préparent dès que le poste de Med s'affiche :
            // le premier mot, dans un sens comme dans l'autre, n'attend pas un chargement.
            IsVisibleChanged += (_, e) =>
            {
                if (e.NewValue is not true) return;
                (_viewModel ?? DataContext as FocusMedViewModel)?.PrechaufferVoix();
                _ = _ecoute?.PrechargerAsync();
            };
        }

        /// <summary>
        /// Initialise le service Avatar et lie les états du ViewModel
        /// </summary>
        private void InitializeAvatarService()
        {
            _avatarService = MedAvatarService.Instance;

            // Observer les changements du ViewModel pour mettre à jour l'avatar
            if (_viewModel != null)
            {
                _viewModel.PropertyChanged += ViewModel_PropertyChanged;
            }

            // État initial
            _avatarService.SetIdle();
        }

        /// <summary>
        /// Met à jour l'état de l'avatar selon le ViewModel
        /// </summary>
        private void ViewModel_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (_avatarService == null || _viewModel == null) return;

            // Synchroniser les états ViewModel -> Avatar
            if (e.PropertyName == nameof(FocusMedViewModel.IsThinking) ||
                e.PropertyName == nameof(FocusMedViewModel.IsSpeaking))
            {
                Dispatcher.Invoke(() =>
                {
                    if (_viewModel.IsSpeaking)
                    {
                        _avatarService.SetSpeaking();
                    }
                    else if (_viewModel.IsThinking)
                    {
                        _avatarService.SetThinking();
                    }
                    else
                    {
                        _avatarService.SetIdle();
                    }
                });
            }
        }

        /// <summary>
        /// Ouvre le dialog de configuration de l'avatar
        /// </summary>
        private void ConfigAvatar_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var dialog = new MedAvatarConfigDialog
                {
                    Owner = Window.GetWindow(this)
                };
                dialog.ShowDialog();

                // Rafraîchir l'avatar après configuration
                MedAvatar?.Refresh();
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Erreur ouverture config: {ex.Message}\n\n{ex.StackTrace}",
                    "Erreur", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        // ── Parler à Med ──────────────────────────────────────────────────────
        // Revu en entier le 24/10/2026 (« parfois ça capte, parfois non ») : un seul geste,
        // Espace ou le bouton micro, qui ouvre l'écoute puis la ferme et envoie. Plus de « mode
        // conversation » à activer d'abord, plus d'application externe (Handy). La pause de 4 s
        // sans nouveau texte ferme aussi l'écoute et envoie.

        /// <summary>
        /// Initialise la détection de fin de parole (le texte ne bouge plus)
        /// </summary>
        private void InitializeVoiceServices()
        {
            // Whisper rend le texte par segments, à chaque pause : une phrase dite d'une traite
            // peut rester plus de 2 s sans nouveau texte. 4 s évite de couper en pleine phrase ;
            // Espace termine tout de suite.
            _silenceDetector = new SilenceDetector { SilenceDelayMs = 4000 };
            _silenceDetector.SilenceDetected += (s, text) =>
                Dispatcher.InvokeAsync(async () => await TerminerEcouteAsync());
        }

        /// <summary>
        /// Branche l'écoute sur le Whisper interne (celui de la dictée des consultations) et les
        /// voyants du poste sur son état. Le texte transcrit arrive directement dans la saisie.
        /// </summary>
        public void UtiliserWhisper(Services.Consultation.WhisperStreamingService whisper)
        {
            _ecoute = new WhisperVoiceInputService(whisper);

            _ecoute.TexteRecu += texte => Dispatcher.Invoke(() =>
            {
                if (_viewModel == null) return;
                var actuel = _viewModel.InputText ?? "";
                _viewModel.InputText = actuel.Length == 0 || actuel.EndsWith(" ")
                    ? actuel + texte.TrimStart()
                    : actuel + " " + texte.TrimStart();
            });
            _ecoute.Occupe += (_, _) => Dispatcher.Invoke(() =>
                Annoncer("Le micro est pris par une dictée de consultation : arrêtez-la d'abord."));
            _ecoute.Echec += raison => Dispatcher.Invoke(() =>
                Annoncer("Le micro ne s'est pas ouvert : " + raison));

            _ecoute.RecordingStarted += (s, e) => Dispatcher.Invoke(() =>
            {
                if (_viewModel != null)
                {
                    _viewModel.IsVoiceRecording = true;
                    _viewModel.VoiceStatusText = "";
                }
                // La détection par le texte (4 s sans nouveau mot) ne sert plus qu'en secours, sans
                // les modèles de fin de phrase : elle coupait aussi une phrase longue dite d'une traite.
                if (_ecoute?.FinDeParoleAuto != true)
                    _silenceDetector?.Start(_viewModel?.InputText ?? "");
            });
            _ecoute.FinDeParole += () =>
                Dispatcher.InvokeAsync(async () => await TerminerEcouteAsync());
            _ecoute.RecordingStopped += (s, e) => Dispatcher.Invoke(() =>
            {
                _silenceDetector?.Stop();
                if (_viewModel != null) _viewModel.IsVoiceRecording = false;
            });

            _viewModel?.SuivreEtatPoste(whisper);
            if (IsVisible) _ = _ecoute.PrechargerAsync();

            // Veille du prénom : réévaluée deux fois par seconde (poste affiché, micro libre…).
            _veille.Entendu += () => Dispatcher.InvokeAsync(async () => await ReveilAsync());
            _minuterieVeille = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _minuterieVeille.Tick += (_, _) => MettreAJourVeille();
            _minuterieVeille.Start();
        }

        // ── Réveil par le prénom (24/10/2026) ─────────────────────────────────
        // Un détecteur dédié, sur le processeur (DetecteurPrenom), écoute en tâche de fond ; rien
        // n'est enregistré ni transcrit tant que « Élise » n'est pas dit. Une première version, le
        // matin même, faisait guetter le prénom par Whisper : trop lente, retirée.

        private readonly EcoutePrenom _veille = new();
        private System.Windows.Threading.DispatcherTimer? _minuterieVeille;
        private bool _reveilEnCours;

        private void MettreAJourVeille()
        {
            var vm = _viewModel;
            if (vm == null || _ecoute == null) return;
            try
            {
                string etat; bool panne = false;
                bool voulu = false;
                if (!vm.ReveilPrenom) etat = "Désactivé — Espace ou bouton micro";
                else if (!DetecteurPrenom.Disponible) { etat = "Modèle du prénom introuvable (M:\\whisper\\tour)"; panne = true; }
                else if (!IsVisible) etat = "En pause hors du poste de Med";
                else if (_ecoute.IsRecording || _ecoute.Demarre) etat = "En pause pendant que vous parlez";
                else if (vm.IsSpeaking) etat = "En pause pendant qu'Élise parle";
                else if (_ecoute.WhisperOccupe) etat = "En pause : dictée de consultation en cours";
                else { voulu = true; etat = "À l'écoute du prénom"; }

                if (voulu && !_veille.Active)
                {
                    var r = AppSettings.Load();
                    _veille.Seuil = r.ReveilSeuil;
                    _veille.Demarrer(Services.Consultation.WhisperStreamingService.ResoudreMicro(r.MicrophoneDeviceName).Index);
                    if (!_veille.Active) { etat = "Le micro ne s'ouvre pas pour la veille"; panne = true; }
                }
                else if (!voulu && _veille.Active && !_reveilEnCours)
                {
                    _veille.Arreter();
                }
                vm.AfficherReveil(etat, _veille.Active, panne);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[Veille] {ex.Message}");
            }
        }

        /// <summary>« Élise » entendu : l'écoute s'ouvre comme avec Espace, et ce qui a été dit
        /// depuis le prénom passe en tête de la transcription.</summary>
        private async Task ReveilAsync()
        {
            if (_ecoute == null || _viewModel == null || _ecoute.IsRecording || _reveilEnCours) return;
            _reveilEnCours = true;
            try
            {
                // Contre-vérification : le petit détecteur se trompe parfois (une voix, un mot
                // proche). Whisper, déjà chargé, relit les 2,5 s qui contiennent le prénom ; l'écoute
                // ne s'ouvre que s'il y entend « Élise ». Une fausse alerte reste ainsi invisible.
                // Volume remonté avant la relecture : un « Élise » dit à voix basse était entendu par
                // le détecteur mais mal lu par Whisper, et écarté (journal du 24/10 au soir).
                var son = _veille.DernierPrenom;
                var crete = son.Length == 0 ? 0f : son.Max(Math.Abs);
                if (crete > 1e-4f && crete < 0.5f) son = son.Select(v => v * (0.5f / crete)).ToArray();
                var texte = await _ecoute.RelireAsync(son);
                var confirme = texte == null || ContientPrenom(texte);   // Whisper indisponible : on fait confiance
                JournalReveil(confirme, texte);
                if (!confirme)
                {
                    _veille.PrendreSuite();
                    return;
                }

                await BasculerEcouteAsync();
                var suite = _veille.PrendreSuite();
                if (_ecoute.IsRecording) _ecoute.AjouterPreambule(suite);
            }
            finally
            {
                _reveilEnCours = false;
                MettreAJourVeille();
            }
        }

        /// <summary>« Élise » et ses transcriptions approchées (Elise, Élyse, Lise, Hélise…), mais pas « église ».</summary>
        private static bool ContientPrenom(string texte)
        {
            var t = new string(texte.Normalize(System.Text.NormalizationForm.FormD)
                .Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark)
                .ToArray()).ToLowerInvariant();
            return System.Text.RegularExpressions.Regex.IsMatch(t, @"\b(h?e?l[iy][sz]e?s?|eliza?)\b");
        }

        /// <summary>Une ligne par alerte, confirmée ou écartée, sans son : pour régler le seuil à l'usage.</summary>
        private static void JournalReveil(bool confirme, string? texte)
        {
            try
            {
                var dossier = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MedCompanion", "logs");
                var mots = texte?.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length ?? 0;
                System.IO.File.AppendAllText(System.IO.Path.Combine(dossier, "reveil.log"),
                    confirme
                        ? $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} CONFIRMÉ « {texte ?? "(Whisper indisponible)"} »{Environment.NewLine}"
                        // Le texte d'une fausse alerte peut être un bout de consultation : écrit seulement
                        // s'il tient en 3 mots au plus (temporaire, 24/10 : comprendre ce que Whisper lit
                        // à la place d'un « Élise » dit à voix basse).
                        : mots <= 3
                            ? $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} écarté « {texte} »{Environment.NewLine}"
                            : $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} écarté ({mots} mots){Environment.NewLine}");
            }
            catch { }
        }

        /// <summary>Un message bref sous les voyants du poste (micro pris, micro fermé…).</summary>
        private void Annoncer(string message)
        {
            if (_viewModel != null) _viewModel.VoiceStatusText = message;
        }

        /// <summary>Espace ou bouton micro : ouvre l'écoute, ou la ferme et envoie. Si Élise
        /// parle, on la coupe et on prend la parole.</summary>
        private async Task BasculerEcouteAsync()
        {
            if (_viewModel == null) return;
            if (_ecoute == null)
            {
                Annoncer("La transcription n'est pas encore branchée.");
                return;
            }

            try
            {
                if (_ecoute.IsRecording)
                {
                    await TerminerEcouteAsync();
                    return;
                }

                if (_viewModel.IsSpeaking) await _viewModel.StopSpeakingAsync();
                _viewModel.VoiceStatusText = "";
                InputTextBox.Focus();
                await _ecoute.StartRecordingAsync();
            }
            catch (Exception ex)
            {
                Annoncer("Le micro ne s'est pas ouvert : " + ex.Message);
            }
        }

        /// <summary>Ferme l'écoute (la fin de l'audio est encore transcrite) puis envoie le texte.</summary>
        private async Task TerminerEcouteAsync()
        {
            if (_ecoute == null || _viewModel == null || !_ecoute.IsRecording || _envoiEnCours) return;
            _envoiEnCours = true;
            try
            {
                await _ecoute.StopRecordingAsync();
                if (!string.IsNullOrWhiteSpace(_viewModel.InputText)
                    && _viewModel.SendMessageCommand.CanExecute(null))
                    _viewModel.SendMessageCommand.Execute(null);
            }
            catch (Exception ex)
            {
                Annoncer("Arrêt du micro : " + ex.Message);
            }
            finally
            {
                _envoiEnCours = false;
            }
        }

        /// <summary>
        /// Initialise le contrôle avec le service Med
        /// Doit être appelé par MainWindow après création
        /// </summary>
        public void Initialize(MedAgentService medAgentService)
        {
            _viewModel = DataContext as FocusMedViewModel;
            _viewModel?.Initialize(medAgentService);

            // S'abonner aux changements de collection pour auto-scroll
            if (_viewModel != null)
            {
                _viewModel.Messages.CollectionChanged += Messages_CollectionChanged;

                // S'abonner aux changements d'état pour l'avatar
                _viewModel.PropertyChanged += ViewModel_PropertyChanged;
            }

            // S'assurer que l'avatar est en état idle
            _avatarService?.SetIdle();
        }

        /// <summary>
        /// Permet d'injecter un ViewModel externe si nécessaire
        /// </summary>
        public void SetViewModel(FocusMedViewModel viewModel)
        {
            DataContext = viewModel;
            _viewModel = viewModel;
        }

        /// <summary>
        /// Gère les raccourcis clavier (Entrée pour envoyer, Espace pour parler)
        /// </summary>
        private async void FocusMedControl_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Space && _viewModel != null)
            {
                var ecoute = _ecoute?.IsRecording == true;

                // Un message est en cours de frappe : Espace écrit un espace, il ne touche pas au micro
                if (!ecoute && !_viewModel.IsSpeaking && !string.IsNullOrWhiteSpace(_viewModel.InputText))
                    return;

                e.Handled = true;
                // Espace maintenue : la répétition du clavier ouvrait et fermait le micro en rafale.
                if (e.IsRepeat) return;
                await BasculerEcouteAsync();
                return;
            }

            // Ctrl+Enter ou Enter seul pour envoyer
            if (e.Key == Key.Enter && !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
            {
                if (_viewModel?.SendMessageCommand.CanExecute(null) == true)
                {
                    _viewModel.SendMessageCommand.Execute(null);
                    e.Handled = true;
                }
            }
        }

        /// <summary>
        /// Auto-scroll vers le bas quand un nouveau message arrive
        /// </summary>
        private void Messages_CollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
        {
            if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Add)
            {
                // Utiliser Dispatcher pour s'assurer que le scroll se fait après le rendu
                Dispatcher.InvokeAsync(() =>
                {
                    MessagesScrollViewer.ScrollToEnd();
                }, System.Windows.Threading.DispatcherPriority.Background);
            }
        }

        /// <summary>
        /// Accepte l'action proposée par Med
        /// </summary>
        private void AcceptAction_Click(object sender, RoutedEventArgs e)
        {
            _viewModel?.CopySummaryToClipboard();
        }

        /// <summary>
        /// Refuse l'action proposée par Med
        /// </summary>
        private void DeclineAction_Click(object sender, RoutedEventArgs e)
        {
            _viewModel?.DeclinePendingAction();
        }

        /// <summary>
        /// Bouton micro de la saisie : un clic pour parler, un second pour envoyer (comme Espace).
        /// </summary>
        private async void VoiceInputButton_Click(object sender, RoutedEventArgs e)
        {
            await BasculerEcouteAsync();
        }

        /// <summary>
        /// Gère les changements de texte (pour la détection de silence)
        /// </summary>
        private void InputTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            // Mettre à jour le détecteur de silence avec le nouveau texte
            if (_silenceDetector?.IsActive == true && sender is TextBox textBox)
            {
                _silenceDetector.UpdateText(textBox.Text);
            }
        }

        /// <summary>
        /// Gère le clic sur le bouton de lecture d'un message
        /// </summary>
        private async void SpeakMessage_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button && button.Tag is string content && _viewModel != null)
            {
                await _viewModel.SpeakMessageAsync(content);
            }
        }

        /// <summary>
        /// Gère le clic sur le bouton de contrôle vocal (Bureau de Med)
        /// - Si Med parle : arrête la lecture
        /// - Sinon : toggle activation/désactivation de la voix
        /// </summary>
        private async void VoiceControlButton_Click(object sender, RoutedEventArgs e)
        {
            if (_viewModel == null) return;

            try
            {
                if (_viewModel.IsSpeaking)
                {
                    // Med parle -> arrêter
                    await _viewModel.StopSpeakingAsync();
                }
                else
                {
                    // Toggle l'activation de la voix
                    _viewModel.IsMicrophoneEnabled = !_viewModel.IsMicrophoneEnabled;
                }
            }
            catch (System.Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[VoiceControl] Erreur: {ex.Message}");
            }
        }
    }
}
