using System;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MedCompanion.Services.LLM;

namespace MedCompanion.Services.Voice
{
    /// <summary>
    /// Le serveur de voix Kyutai (serveur_voix.py), lancé et arrêté par Med comme llama-server.
    ///
    /// LA RÈGLE DE MÉMOIRE — Kyutai prend ~4 Go sur la 5060 Ti. Il tient à côté de Gemma 4 12B
    /// (7,6 Go ; 8,4 Go restaient libres, mesuré le 24/10/2026), PAS à côté de Qwen 27B (12,6 à
    /// 14,6 Go). Donc :
    ///   • il ne démarre que si le moteur de langage est sur un Gemma ;
    ///   • il est arrêté AVANT tout chargement d'un autre modèle (point d'accroche
    ///     LlamaCppServerManager.AvantChargement), sans quoi on reviendrait aux deux modèles en
    ///     mémoire et à la machine figée déjà vécus.
    /// Depuis le 03/11/2026 (mode deux serveurs) : Qwen 27B est sur la V100, et la vision, plafonnée
    /// à 10 240 de contexte, tient à côté de la voix — voir <see cref="PeutCohabiter"/>.
    /// Ça tombe bien : Med ne parle que sur son poste, où l'étape « Secrétaire » impose Gemma, et
    /// se tait en consultation.
    /// </summary>
    public static class KyutaiVoixServeur
    {
        private const int Port = 8014;
        private static readonly string BaseUrl = $"http://127.0.0.1:{Port}";
        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };
        private static readonly SemaphoreSlim Verrou = new(1, 1);
        private static Process? _process;

        /// <summary>Branché une fois au démarrage de l'application.</summary>
        public static void Brancher()
        {
            LlamaCppServerManager.AvantChargement = async profil =>
            {
                if (!PeutCohabiter(profil)) await ArreterAsync();
            };

            // Un serveur resté d'une session précédente (Med fermé brutalement) garde ~4 Go :
            // on le congédie, il sera relancé à la première phrase.
            _ = DemanderQuitterAsync();
        }

        public static bool EstGemma(LlamaCppModelProfile? p)
            => p != null && p.Id.StartsWith("gemma", StringComparison.OrdinalIgnoreCase);

        /// <summary>Vrai si la voix est configurée pour tourner en FP16 sur la Tesla V100.</summary>
        private static bool EstSurV100(AppSettings? s = null)
        {
            s ??= AppSettings.Load();
            return s.VoixKyutaiSurV100 && !string.IsNullOrWhiteSpace(s.LlamaCppV100GpuUuid);
        }

        /// <summary>
        /// La voix tient à côté de ce modèle sur la 5060 Ti : Gemma toujours ; le modèle de vision
        /// (Qwen3-VL) en mode deux serveurs, où son contexte est plafonné à
        /// <see cref="LlamaCppServerManager.ContexteVisionAvecVoix"/> — mesuré le 03/11/2026, voix +
        /// vision en train de lire et de parler à la fois : 15,25 Go sur 16,3.
        /// Quand la voix vit sur la V100 (<see cref="AppSettings.VoixKyutaiSurV100"/>), elle ne
        /// partage plus la carte principale et n'est jamais chassée.
        /// </summary>
        public static bool PeutCohabiter(LlamaCppModelProfile? p)
            => EstSurV100() || EstGemma(p) || (LlamaCppServerManager.DeuxServeurs && p == LlamaCppProfiles.Qwen3Vl);

        /// <summary>
        /// Le serveur répond, en le démarrant s'il le faut. Faux si la place n'y est pas (moteur sur
        /// un autre modèle que Gemma), si le dossier manque, ou s'il ne démarre pas : l'appelant
        /// retombe alors sur Piper.
        /// </summary>
        public static async Task<bool> AssurerAsync(CancellationToken ct = default)
        {
            if (await RepondAsync(ct)) return true;

            // Le modèle chargé (ou qui va l'être) sur la carte de la voix ne lui laisse pas de place.
            // Avec deux serveurs, Qwen 27B est sur la V100 et la vision est plafonnée : seul un
            // modèle inattendu la chasse encore.
            if (!PeutCohabiter(LlamaCppServerManager.ProfilCartePrincipale))
                return false;

            await Verrou.WaitAsync(ct);
            try
            {
                if (await RepondAsync(ct)) return true;

                var settings = AppSettings.Load();
                var dossier = settings.VoixKyutaiDir;
                var surV100 = EstSurV100(settings);
                var pythonV100 = Path.Combine(dossier, "venv-v100", "Scripts", "python.exe");
                var python = (surV100 && File.Exists(pythonV100))
                    ? pythonV100
                    : Path.Combine(dossier, "venv", "Scripts", "python.exe");
                var script = Path.Combine(dossier, "serveur_voix.py");
                if (!File.Exists(python) || !File.Exists(script))
                {
                    Debug.WriteLine($"[KyutaiVoix] Dossier incomplet : {dossier}");
                    return false;
                }

                var args = surV100 ? $"\"{script}\" {Port} --fp16" : $"\"{script}\" {Port}";
                var psi = new ProcessStartInfo
                {
                    FileName = python,
                    Arguments = args,
                    WorkingDirectory = dossier,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                psi.EnvironmentVariables["HF_HOME"] = Path.Combine(dossier, "hf");
                psi.EnvironmentVariables["HF_HUB_OFFLINE"] = "1";        // rien ne sort du poste
                psi.EnvironmentVariables["NO_TORCH_COMPILE"] = "1";      // Triton absent sous Windows
                psi.EnvironmentVariables["PYTHONIOENCODING"] = "utf-8";
                psi.EnvironmentVariables["CUDA_DEVICE_ORDER"] = "PCI_BUS_ID";

                // V100 en FP16 si configuré, sinon même carte que le moteur de langage (5060 Ti).
                var uuid = surV100 ? settings.LlamaCppV100GpuUuid?.Trim() : settings.LlamaCppGpuUuid?.Trim();
                if (!string.IsNullOrWhiteSpace(uuid)) psi.EnvironmentVariables["CUDA_VISIBLE_DEVICES"] = uuid;

                _process = Process.Start(psi);
                if (_process == null) return false;
                _process.OutputDataReceived += (_, e) => { if (e.Data != null) Debug.WriteLine($"[KyutaiVoix] {e.Data}"); };
                _process.ErrorDataReceived  += (_, e) => { if (e.Data != null) Debug.WriteLine($"[KyutaiVoix] {e.Data}"); };
                _process.BeginOutputReadLine();
                _process.BeginErrorReadLine();

                // ~4 s mesurées ; on laisse de la marge pour un premier lancement à froid.
                for (int i = 0; i < 90; i++)
                {
                    if (_process.HasExited) return false;
                    if (await RepondAsync(ct)) return true;
                    await Task.Delay(500, ct);
                }
                await ArreterSansVerrouAsync();
                return false;
            }
            finally { Verrou.Release(); }
        }

        /// <summary>Le serveur a répondu au dernier contrôle : on peut lui confier une réponse
        /// sans attendre son démarrage.</summary>
        public static bool EstPret { get; private set; }

        /// <summary>Démarrage du serveur en cours (chargement du modèle de voix, ~20 s).</summary>
        public static bool Demarre => Verrou.CurrentCount == 0;

        /// <summary>Taux d'échantillonnage du flux (Mimi, 24 kHz).</summary>
        public const int TauxEchantillonnage = 24000;

        /// <summary>
        /// Le son d'une phrase en flux (PCM 16 bits mono, 24 kHz), lisible au fur et à mesure :
        /// le premier morceau arrive en ~0,85 s (mesuré le 24/10/2026), contre ~2 s pour la phrase
        /// entière. Null si le serveur ne répond pas. Fermer le flux interrompt la génération.
        /// </summary>
        public static async Task<Stream?> OuvrirFluxAsync(string texte, string voix, CancellationToken ct)
        {
            try
            {
                var corps = JsonSerializer.Serialize(new { texte, voix });
                var req = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/parler_flux")
                {
                    Content = new StringContent(corps, Encoding.UTF8, "application/json")
                };
                var rep = await HttpFlux.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
                if (!rep.IsSuccessStatusCode) { rep.Dispose(); return null; }
                return await rep.Content.ReadAsStreamAsync(ct);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                Debug.WriteLine($"[KyutaiVoix] Flux : {ex.Message}");
                EstPret = false;
                return null;
            }
        }

        /// <summary>Sans délai global : une longue phrase coule plus de 60 s si besoin.</summary>
        private static readonly HttpClient HttpFlux = new() { Timeout = System.Threading.Timeout.InfiniteTimeSpan };

        /// <summary>Le son d'une phrase (WAV 16 bits), ou null : l'appelant retombe sur Piper.</summary>
        public static async Task<byte[]?> ParlerAsync(string texte, string voix, CancellationToken ct)
        {
            if (!await AssurerAsync(ct)) return null;
            try
            {
                var corps = JsonSerializer.Serialize(new { texte, voix });
                using var rep = await Http.PostAsync($"{BaseUrl}/parler",
                    new StringContent(corps, Encoding.UTF8, "application/json"), ct);
                return rep.IsSuccessStatusCode ? await rep.Content.ReadAsByteArrayAsync(ct) : null;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                Debug.WriteLine($"[KyutaiVoix] {ex.Message}");
                return null;
            }
        }

        private static async Task DemanderQuitterAsync()
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                using var rep = await Http.PostAsync($"{BaseUrl}/quitter", new StringContent(""), cts.Token);
                await Task.Delay(500);   // le temps de rendre la mémoire
            }
            catch { /* personne n'écoute : rien à arrêter */ }
        }

        private static async Task<bool> RepondAsync(CancellationToken ct)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(1));
                using var rep = await Http.GetAsync($"{BaseUrl}/sante", cts.Token);
                EstPret = rep.IsSuccessStatusCode;
                return EstPret;
            }
            catch { EstPret = false; return false; }
        }

        /// <summary>Rend la mémoire graphique : avant un autre modèle, et à la fermeture de Med.</summary>
        public static async Task ArreterAsync()
        {
            await Verrou.WaitAsync();
            try { await ArreterSansVerrouAsync(); }
            finally { Verrou.Release(); }
        }

        private static async Task ArreterSansVerrouAsync()
        {
            try
            {
                if (_process != null && !_process.HasExited)
                {
                    _process.Kill(entireProcessTree: true);
                    await _process.WaitForExitAsync();
                }
                else
                {
                    // Pas de processus suivi, mais peut-être un serveur qui répond quand même
                    await DemanderQuitterAsync();
                }
            }
            catch (Exception ex) { Debug.WriteLine($"[KyutaiVoix] Arrêt : {ex.Message}"); }
            finally
            {
                _process?.Dispose();
                _process = null;
                EstPret = false;
            }
        }
    }
}
