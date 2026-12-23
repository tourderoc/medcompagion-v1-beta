using System;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace MedCompanion.Services.Med
{
    public enum EtatMedAgent
    {
        Arrete,
        Demarrage,
        Pret,
        Erreur
    }

    /// <summary>
    /// Pilote l'instance locale de DeepSeek Harness (« dsh web ») utilisée par l'onglet « Med »
    /// (confrère / expert). Ne charge aucun 2e modèle GPU : réutilise le serveur Basalt
    /// déjà lancé par MedCompanion sur 127.0.0.1:8899/v1 (et Gemma 4 V100 sur :8898/v1).
    ///
    /// En journée, écoute uniquement sur 127.0.0.1:3080.
    /// Le soir / en vacances, Activer-StationIA.ps1 arrête toute instance locale puis relance
    /// dsh web sur l'IP privée Tailscale (100.74.149.34:3080).
    /// </summary>
    public sealed class MedAgentService : IDisposable
    {
        public static readonly MedAgentService Instance = new();

        private const string NodeExe = @"C:\Program Files\nodejs\node.exe";
        private const string DshEntry = @"N:\StationIA\dsh\node_modules\@deepseek-ai\dsh\lib\bin.js";
        private const string DshHome = @"N:\StationIA\dsh\.dsh";
        private const string WorkspaceDir = @"N:\StationIA\workspace";
        private const string LocalHost = "127.0.0.1";
        private const int LocalPort = 3080;
        private const string LocalPidFile = @"N:\StationIA\dsh-med-local.pid";
        private const string StationPidFile = @"N:\StationIA\dsh.pid";

        private static readonly Regex UrlTokenRegex = new(
            @"http://[^\s]+\?token=[^\s]+",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        private readonly object _verrou = new();
        private Process? _process;
        private string? _url;
        private string? _dernierMessage;
        private EtatMedAgent _etat = EtatMedAgent.Arrete;
        private Task<(bool ok, string? url, string? erreur)>? _tacheDemarrage;

        public EtatMedAgent Etat => _etat;
        public string? Url => _url;
        public string? DernierMessage => _dernierMessage;

        public event Action<EtatMedAgent, string>? EtatChange;

        public static bool EstInstalle()
            => File.Exists(NodeExe) && File.Exists(DshEntry) && Directory.Exists(DshHome);

        private void MettreAJourEtat(EtatMedAgent etat, string message)
        {
            _etat = etat;
            _dernierMessage = message;
            EtatChange?.Invoke(etat, message);
        }

        /// <summary>
        /// Démarre dsh web en local (127.0.0.1:3080) si nécessaire, ou réutilise l'instance active.
        /// </summary>
        public Task<(bool ok, string? url, string? erreur)> DemarrerOuRecupererAsync(CancellationToken ct = default)
        {
            lock (_verrou)
            {
                if (_etat == EtatMedAgent.Pret && !string.IsNullOrEmpty(_url) && _process is { HasExited: false })
                    return Task.FromResult<(bool, string?, string?)>((true, _url, null));

                if (_tacheDemarrage is { IsCompleted: false })
                    return _tacheDemarrage;

                _tacheDemarrage = DemarrerInterneAsync(ct);
                return _tacheDemarrage;
            }
        }

        private async Task<(bool ok, string? url, string? erreur)> DemarrerInterneAsync(CancellationToken ct)
        {
            if (!EstInstalle())
            {
                var err = "DeepSeek Harness (N:\\StationIA\\dsh) ou Node.js introuvable.";
                MettreAJourEtat(EtatMedAgent.Erreur, err);
                return (false, null, err);
            }

            if (PortEcoute(LocalHost, LocalPort))
            {
                if (!string.IsNullOrEmpty(_url))
                {
                    MettreAJourEtat(EtatMedAgent.Pret, "Med est prêt (session active).");
                    return (true, _url, null);
                }

                // Une instance tourne déjà mais sans URL connue : on la relance proprement si lancée par Med.
                Arreter();
                await Task.Delay(500, ct);
            }

            // Arrêter toute instance dsh web résiduelle (ex. Station IA de la veille sur 100.74.149.34:3080)
            // pour éviter le verrouillage « Cette session est déjà utilisée par une autre instance DSH ».
            ArreterAutresInstancesDsh();
            await Task.Delay(400, ct);

            Directory.CreateDirectory(WorkspaceDir);
            MettreAJourEtat(EtatMedAgent.Demarrage, "Démarrage de Med (DeepSeek Harness)…");

            var tcsUrl = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            string? derniereErreur = null;

            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = NodeExe,
                    Arguments = $"\"{DshEntry}\" web --host {LocalHost} --port {LocalPort} --trusted-host {LocalHost}:{LocalPort} --no-open",
                    WorkingDirectory = WorkspaceDir,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true
                };
                psi.Environment["DSH_HOME"] = DshHome;
                psi.Environment["LOCAL_LLM_API_KEY"] = "local";
                psi.Environment.Remove("CUDA_VISIBLE_DEVICES");

                var proc = new Process { StartInfo = psi, EnableRaisingEvents = true };

                void SurLigne(string? line)
                {
                    if (string.IsNullOrWhiteSpace(line)) return;
                    var m = UrlTokenRegex.Match(line);
                    if (m.Success)
                        tcsUrl.TrySetResult(m.Value.Trim());
                }

                proc.OutputDataReceived += (_, e) => SurLigne(e.Data);
                proc.ErrorDataReceived += (_, e) =>
                {
                    if (!string.IsNullOrWhiteSpace(e.Data))
                    {
                        derniereErreur = e.Data;
                        SurLigne(e.Data);
                    }
                };
                proc.Exited += (_, _) =>
                {
                    if (!tcsUrl.Task.IsCompleted)
                        tcsUrl.TrySetResult(null);
                    if (_process == proc)
                        MettreAJourEtat(EtatMedAgent.Arrete, "Med est arrêté.");
                };

                if (!proc.Start())
                {
                    var err = "Impossible de lancer node.exe pour DeepSeek Harness.";
                    MettreAJourEtat(EtatMedAgent.Erreur, err);
                    return (false, null, err);
                }

                proc.BeginOutputReadLine();
                proc.BeginErrorReadLine();

                lock (_verrou) _process = proc;
                try { File.WriteAllText(LocalPidFile, proc.Id.ToString()); } catch { }

                using var ctsTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                ctsTimeout.CancelAfter(TimeSpan.FromSeconds(45));

                string? url = null;
                try
                {
                    url = await tcsUrl.Task.WaitAsync(ctsTimeout.Token);
                }
                catch (OperationCanceledException)
                {
                    url = null;
                }

                if (!string.IsNullOrEmpty(url))
                {
                    _url = url;
                    MettreAJourEtat(EtatMedAgent.Pret, "Med est prêt (local · Qwen 4 5060 Ti).");
                    return (true, url, null);
                }

                var msgErr = !string.IsNullOrWhiteSpace(derniereErreur)
                    ? $"Med n'a pas démarré : {derniereErreur}"
                    : "Med n'a pas répondu dans les 45 s.";
                Arreter();
                MettreAJourEtat(EtatMedAgent.Erreur, msgErr);
                return (false, null, msgErr);
            }
            catch (Exception ex)
            {
                var err = $"Erreur démarrage Med : {ex.Message}";
                MettreAJourEtat(EtatMedAgent.Erreur, err);
                return (false, null, err);
            }
        }

        public async Task<(bool ok, string? url, string? erreur)> RedemarrerAsync(CancellationToken ct = default)
        {
            Arreter();
            await Task.Delay(500, ct);
            return await DemarrerOuRecupererAsync(ct);
        }

        public void Arreter()
        {
            Process? proc;
            lock (_verrou)
            {
                proc = _process;
                _process = null;
                _url = null;
            }

            if (proc != null)
            {
                try
                {
                    if (!proc.HasExited)
                        proc.Kill(entireProcessTree: true);
                }
                catch { }
                finally
                {
                    try { proc.Dispose(); } catch { }
                }
            }

            foreach (var pidFile in new[] { LocalPidFile, StationPidFile })
            {
                try
                {
                    if (File.Exists(pidFile))
                    {
                        var txt = File.ReadAllText(pidFile).Trim();
                        if (int.TryParse(txt, out var pid))
                        {
                            try { using var p = Process.GetProcessById(pid); p.Kill(entireProcessTree: true); } catch { }
                        }
                        File.Delete(pidFile);
                    }
                }
                catch { }
            }

            if (_etat != EtatMedAgent.Erreur)
                MettreAJourEtat(EtatMedAgent.Arrete, "Med est arrêté.");
        }

        private static void ArreterAutresInstancesDsh()
        {
            foreach (var pidFile in new[] { LocalPidFile, StationPidFile })
            {
                try
                {
                    if (!File.Exists(pidFile)) continue;
                    var txt = File.ReadAllText(pidFile).Trim();
                    if (int.TryParse(txt, out var pid))
                    {
                        try { using var p = Process.GetProcessById(pid); p.Kill(entireProcessTree: true); } catch { }
                    }
                    File.Delete(pidFile);
                }
                catch { }
            }

            try
            {
                using var ps = Process.Start(new ProcessStartInfo
                {
                    FileName = "powershell.exe",
                    Arguments = "-NoProfile -Command \"Get-CimInstance Win32_Process -Filter \\\"Name='node.exe'\\\" | Where-Object { $_.CommandLine -like '*@deepseek-ai*dsh*lib*bin.js*' } | ForEach-Object { Stop-Process -Id $_.ProcessId -Force -ErrorAction SilentlyContinue }\"",
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
                ps?.WaitForExit(4000);
            }
            catch { }
        }

        private static bool PortEcoute(string host, int port)
        {
            try
            {
                using var tcp = new TcpClient();
                var res = tcp.BeginConnect(host, port, null, null);
                var ok = res.AsyncWaitHandle.WaitOne(TimeSpan.FromMilliseconds(250));
                if (ok) tcp.EndConnect(res);
                return ok;
            }
            catch
            {
                return false;
            }
        }

        public void Dispose() => Arreter();
    }
}
