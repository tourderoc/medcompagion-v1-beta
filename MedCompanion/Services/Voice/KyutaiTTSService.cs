using System;
using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using NAudio.Wave;

namespace MedCompanion.Services.Voice
{
    /// <summary>
    /// La voix de Med avec Kyutai TTS (choisie par le médecin le 24/10/2026, à la place de Piper
    /// jugée robotique), jouée EN CONTINU : chaque phrase est demandée en flux au serveur et ses
    /// morceaux de son (80 ms) sont joués dès leur arrivée, dans un même tampon d'une phrase à
    /// l'autre. Premier son ~0,85 s après la phrase, au lieu de ~2 s quand on attendait le fichier
    /// complet (constaté à l'usage le 24/10).
    ///
    /// Jamais muet, jamais bloquant : si le serveur n'est pas prêt au début d'une réponse, celle-ci
    /// est dite par Piper (le serveur démarre pendant ce temps pour la suivante).
    /// </summary>
    public class KyutaiTTSService : IPiperTTSService, IDisposable
    {
        private readonly PiperTTSService _piper = new();
        private bool _surPiper;   // la réponse en cours est confiée à Piper

        private Channel<string>? _phrases;
        private CancellationTokenSource? _cts;
        private Task? _travail;
        private WaveOutEvent? _sortie;
        private BufferedWaveProvider? _tampon;

        /// <summary>Avant de lancer la lecture, un peu d'avance évite un hoquet au démarrage.</summary>
        private static readonly TimeSpan AvanceAuDemarrage = TimeSpan.FromMilliseconds(120);

        public KyutaiTTSService()
        {
            _piper.SpeechStarted   += (s, e) => { if (_surPiper) SpeechStarted?.Invoke(this, e); };
            _piper.SpeechCompleted += (s, e) => { if (_surPiper) { IsSpeaking = false; SpeechCompleted?.Invoke(this, e); } };
            _piper.SpeechError     += (s, e) => { if (_surPiper) SpeechError?.Invoke(this, e); };
        }

        /// <summary>Identifiant de la voix (CML-TTS), modifiable à chaud depuis le poste de Med.</summary>
        public string Voix { get; set; } = AppSettings.Load().VoixMed;

        public bool IsSpeaking { get; private set; }

        public bool IsAvailable => CheckConfiguration().success;

        public (bool success, string? error) CheckConfiguration()
        {
            var dossier = AppSettings.Load().VoixKyutaiDir;
            if (File.Exists(Path.Combine(dossier, "serveur_voix.py"))) return (true, null);
            return _piper.CheckConfiguration();   // à défaut, la voix de secours
        }

        // Réglages de Piper, pour l'interface commune (la voix de secours)
        public string PiperExePath { get => _piper.PiperExePath; set => _piper.PiperExePath = value; }
        public string ModelPath    { get => _piper.ModelPath;    set => _piper.ModelPath = value; }
        public float  Speed        { get => _piper.Speed;        set => _piper.Speed = value; }

        public event EventHandler? SpeechStarted;
        public event EventHandler? SpeechCompleted;
        public event EventHandler<string>? SpeechError;

        /// <summary>Démarre le serveur à l'avance (poste de Med affiché).</summary>
        public static Task PrechaufferAsync() => KyutaiVoixServeur.AssurerAsync();

        // ── Lecture en flux ───────────────────────────────────────────────

        public async Task InitializeStreamAsync()
        {
            await StopAsync().ConfigureAwait(false);

            // Pas d'attente ici : l'affichage de la réponse ne doit jamais patienter pour la voix.
            if (!KyutaiVoixServeur.EstPret)
            {
                _surPiper = true;
                _ = KyutaiVoixServeur.AssurerAsync();   // prêt pour la réponse suivante
                await _piper.InitializeStreamAsync().ConfigureAwait(false);
                return;
            }

            _surPiper = false;
            _tampon = new BufferedWaveProvider(new WaveFormat(KyutaiVoixServeur.TauxEchantillonnage, 16, 1))
            {
                BufferDuration = TimeSpan.FromMinutes(3),
                DiscardOnBufferOverflow = false,
                ReadFully = true
            };
            _sortie = new WaveOutEvent { DesiredLatency = 150 };
            _sortie.Init(_tampon);

            _phrases = Channel.CreateUnbounded<string>();
            _cts = new CancellationTokenSource();
            IsSpeaking = true;
            SpeechStarted?.Invoke(this, EventArgs.Empty);
            _travail = Task.Run(() => BoucleAsync(_phrases.Reader, _tampon, _sortie, _cts.Token));
        }

        public Task EnqueuePhraseAsync(string phrase)
        {
            if (string.IsNullOrWhiteSpace(phrase)) return Task.CompletedTask;
            if (_surPiper) return _piper.EnqueuePhraseAsync(phrase);
            _phrases?.Writer.TryWrite(phrase);
            return Task.CompletedTask;
        }

        public async Task FinalizeStreamAsync()
        {
            if (_surPiper) { await _piper.FinalizeStreamAsync().ConfigureAwait(false); return; }
            _phrases?.Writer.TryComplete();
            if (_travail != null) await _travail.ConfigureAwait(false);
        }

        public async Task SpeakAsync(string text)
        {
            await InitializeStreamAsync().ConfigureAwait(false);
            foreach (var phrase in Regex.Split(text.Replace("\r", " ").Replace("\n", " "), @"(?<=[.!?])\s+"))
                await EnqueuePhraseAsync(phrase.Trim()).ConfigureAwait(false);
            await FinalizeStreamAsync().ConfigureAwait(false);
        }

        private async Task BoucleAsync(ChannelReader<string> phrases, BufferedWaveProvider tampon,
                                       WaveOutEvent sortie, CancellationToken ct)
        {
            var morceau = new byte[3840];   // 80 ms à 24 kHz, 16 bits
            try
            {
                await foreach (var phrase in phrases.ReadAllAsync(ct).ConfigureAwait(false))
                {
                    var texte = Nettoyer(phrase);
                    if (texte.Length == 0) continue;

                    await using var flux = await KyutaiVoixServeur.OuvrirFluxAsync(texte, Voix, ct).ConfigureAwait(false);
                    if (flux == null) { SpeechError?.Invoke(this, "Voix Kyutai indisponible pour cette phrase"); continue; }

                    int lu;
                    while ((lu = await flux.ReadAsync(morceau, ct).ConfigureAwait(false)) > 0)
                    {
                        // Le tampon garde de quoi parer à 3 min d'avance ; on ne déborde jamais en pratique
                        // (la production va ~2× plus vite que la lecture, sur des réponses courtes).
                        while (tampon.BufferedDuration > TimeSpan.FromMinutes(2.5))
                            await Task.Delay(50, ct).ConfigureAwait(false);

                        tampon.AddSamples(morceau, 0, lu);
                        if (sortie.PlaybackState != PlaybackState.Playing && tampon.BufferedDuration >= AvanceAuDemarrage)
                            sortie.Play();
                    }
                }

                // Tout est demandé : on laisse le tampon se vider avant de rendre la main.
                if (tampon.BufferedBytes > 0 && sortie.PlaybackState != PlaybackState.Playing) sortie.Play();
                while (tampon.BufferedBytes > 0 && !ct.IsCancellationRequested)
                    await Task.Delay(50, ct).ConfigureAwait(false);
                await Task.Delay(200, ct).ConfigureAwait(false);   // la fin du dernier morceau dans la carte son
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Debug.WriteLine($"[KyutaiTTS] {ex.Message}");
                SpeechError?.Invoke(this, $"Erreur voix : {ex.Message}");
            }
            finally
            {
                try { sortie.Stop(); } catch { }
                sortie.Dispose();
                IsSpeaking = false;
                SpeechCompleted?.Invoke(this, EventArgs.Empty);
            }
        }

        public async Task StopAsync()
        {
            if (_surPiper) await _piper.StopAsync().ConfigureAwait(false);

            _cts?.Cancel();
            _phrases?.Writer.TryComplete();
            try { _sortie?.Stop(); } catch { }
            _tampon?.ClearBuffer();
            if (_travail != null)
            {
                try { await _travail.ConfigureAwait(false); } catch { }
            }
            _travail = null;
            _sortie = null;
            _tampon = null;
            _phrases = null;
            _cts?.Dispose();
            _cts = null;
        }

        /// <summary>Les signes Markdown seraient lus à voix haute (« astérisque »).</summary>
        private static string Nettoyer(string texte)
        {
            texte = texte.Replace("*", "").Replace("`", "").Replace("|", " ");
            texte = Regex.Replace(texte, @"^#+\s+", "", RegexOptions.Multiline);
            return texte.Trim();
        }

        public void Dispose()
        {
            try { StopAsync().Wait(TimeSpan.FromSeconds(2)); } catch { }
            _piper.Dispose();
        }
    }
}
