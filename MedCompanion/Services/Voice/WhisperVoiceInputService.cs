using System;
using System.Threading;
using System.Threading.Tasks;
using MedCompanion.Services.Consultation;

namespace MedCompanion.Services.Voice
{
    /// <summary>
    /// Parler à Med sur son poste avec le Whisper interne — celui de la dictée des consultations,
    /// déjà chargé sur la 3050. Remplace Handy (16/10/2026) : une application tierce, déclenchée
    /// en simulant Ctrl+Maj+H, qui tapait le texte dans le champ qui avait le focus, et qui ne
    /// tournait pas toujours.
    ///
    /// Un seul Whisper pour toute l'application : on ne charge pas un second modèle. Il ne sert
    /// donc qu'à un usage à la fois — si une dictée de consultation est en cours, le poste de Med
    /// n'enregistre pas.
    ///
    /// Essayé puis retiré le 24/10/2026 : la veille par le prénom (« Élise »), Whisper écoutant en
    /// continu. Trop de latence à l'usage, désagréable — le médecin préfère Espace et le bouton micro.
    ///
    /// Revu le 24/10/2026 (« parfois ça capte, parfois non ») : le micro est choisi ici, d'après le
    /// réglage, et non plus seulement par le mode consultation ; un démarrage raté est annoncé
    /// (<see cref="Echec"/>) au lieu de passer le bouton au rouge sur un micro fermé ; un second
    /// appui pendant le démarrage est ignoré.
    /// </summary>
    public class WhisperVoiceInputService : IVoiceInputService
    {
        private readonly WhisperStreamingService _whisper;
        private readonly SemaphoreSlim _verrou = new(1, 1);

        public WhisperVoiceInputService(WhisperStreamingService whisper) => _whisper = whisper;

        /// <summary>Texte transcrit, à ajouter à la saisie du poste de Med.</summary>
        public event Action<string>? TexteRecu;

        /// <summary>Le Whisper est déjà pris (dictée de consultation) : rien n'a démarré.</summary>
        public event EventHandler? Occupe;

        /// <summary>Le micro n'a pas pu s'ouvrir ; la raison, en clair.</summary>
        public event Action<string>? Echec;

        /// <summary>Le médecin a fini sa phrase (Silero + Smart Turn) : fermer l'écoute et envoyer.
        /// Jamais levé sans les modèles — l'appelant garde alors sa détection par le texte.</summary>
        public event Action? FinDeParole;

        /// <summary>La fin de phrase est détectée à l'oreille pour cette écoute.</summary>
        public bool FinDeParoleAuto => _whisper.Tour != null;

        private DetecteurTour? _tour;

        public event EventHandler? RecordingStarted;
        public event EventHandler? RecordingStopped;

        public bool IsRecording { get; private set; }
        public bool IsAvailable => true;

        /// <summary>Démarrage en cours (chargement du modèle, ouverture du micro).</summary>
        public bool Demarre { get; private set; }

        /// <summary>Sans objet : Med écoute lui-même, aucun raccourci n'est simulé.</summary>
        public string Hotkey { get; set; } = "";

        public async Task StartRecordingAsync()
        {
            // Un appui pendant un démarrage ou un arrêt en cours est ignoré, pas mis en file.
            if (!await _verrou.WaitAsync(0)) return;
            try
            {
                if (IsRecording) return;
                if (_whisper.IsActive)
                {
                    Occupe?.Invoke(this, EventArgs.Empty);
                    return;
                }

                // Le micro retenu dans les réglages, retrouvé par son nom (le numéro Windows change).
                var (index, _) = WhisperStreamingService.ResoudreMicro(AppSettings.Load().MicrophoneDeviceName);
                if (index != null) _whisper.DeviceNumber = index;

                // Phrases courtes adressées à Med : le mode « au fil de l'eau » rend chaque segment
                // dès la pause, là où le mode par lots attendrait 15 s.
                _whisper.Mode = RecordingMode.Streaming;

                // Fin de phrase détectée à l'oreille (Silero + Smart Turn), si les modèles sont là.
                if (DetecteurTour.Disponible)
                {
                    if (_tour == null)
                    {
                        _tour = new DetecteurTour();
                        _tour.FinDeTour += () => { if (IsRecording) FinDeParole?.Invoke(); };
                    }
                    _tour.Reinitialiser();
                    _whisper.Tour = _tour;
                }

                string? dernierStatut = null;
                void SurStatut(string s) => dernierStatut = s;
                _whisper.StatusChanged += SurStatut;
                _whisper.TextAppended += SurTexte;
                Demarre = true;
                try
                {
                    await _whisper.StartAsync(new WhisperModelManager { ModelSize = TailleReglee() });
                }
                catch (Exception ex)
                {
                    dernierStatut = ex.Message;
                }
                finally
                {
                    Demarre = false;
                    _whisper.StatusChanged -= SurStatut;
                }

                // StartAsync ne lève pas : il annonce l'échec par son statut et reste inactif.
                if (!_whisper.IsActive)
                {
                    _whisper.TextAppended -= SurTexte;
                    _whisper.Tour = null;
                    Echec?.Invoke((dernierStatut ?? "Le micro ne s'est pas ouvert.").TrimStart('✗', ' '));
                    return;
                }

                IsRecording = true;
                RecordingStarted?.Invoke(this, EventArgs.Empty);
            }
            finally
            {
                _verrou.Release();
            }
        }

        public async Task StopRecordingAsync()
        {
            await _verrou.WaitAsync();
            try
            {
                if (!IsRecording) return;
                IsRecording = false;

                // L'arrêt transcrit encore la fin de l'audio : on ne se désabonne qu'après.
                await _whisper.StopAsync();
                _whisper.TextAppended -= SurTexte;
                _whisper.Tour = null;
            }
            finally
            {
                _verrou.Release();
            }
            RecordingStopped?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>La suite de la phrase entendue par la veille du prénom, en tête de la transcription.</summary>
        public void AjouterPreambule(float[] echantillons) => _whisper.AjouterPreambule(echantillons);

        /// <summary>Relecture express (contre-vérification du prénom) ; null si Whisper n'est pas libre.</summary>
        public Task<string?> RelireAsync(float[] echantillons) => _whisper.RelireAsync(echantillons);

        /// <summary>Le Whisper sert déjà (dictée de consultation ou écoute du poste).</summary>
        public bool WhisperOccupe => _whisper.IsActive;

        public Task ToggleRecordingAsync() => IsRecording ? StopRecordingAsync() : StartRecordingAsync();

        /// <summary>Charge le modèle à l'affichage du poste : sans cela, le premier appui attendait
        /// son chargement (plusieurs secondes) et les premiers mots dits pendant ce temps étaient perdus.</summary>
        public Task PrechargerAsync()
        {
            _ = Task.Run(() => DetecteurTour.Disponible);   // les deux petits modèles de fin de phrase
            return _whisper.IsActive ? Task.CompletedTask
                                     : _whisper.PrechargerAsync(new WhisperModelManager { ModelSize = TailleReglee() });
        }

        private void SurTexte(string texte)
        {
            if (!string.IsNullOrWhiteSpace(texte)) TexteRecu?.Invoke(texte);
        }

        /// <summary>La taille de modèle choisie pour la dictée (réglages), comme en consultation.</summary>
        private static WhisperModelSize TailleReglee() => AppSettings.Load().WhisperModel switch
        {
            "LargeV3Turbo" => WhisperModelSize.LargeV3Turbo,
            "LargeV3"      => WhisperModelSize.LargeV3,
            _              => WhisperModelSize.Medium
        };
    }
}
