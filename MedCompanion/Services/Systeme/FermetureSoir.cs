using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Threading;
using MedCompanion.Models.Journee;
using MedCompanion.Services.Agenda;
using MedCompanion.Services.Backup;
using MedCompanion.Services.Journee;
using MedCompanion.Services.LLM;
using MedCompanion.Services.Voice;
using Microsoft.Win32;

namespace MedCompanion.Services.Systeme
{
    /// <summary>
    /// La fermeture du soir (miroir de <see cref="ReveilMatin"/>, rôle d'Élise) : une fois les
    /// consultations finies, les tâches d'Élise terminées et le poste inactif depuis le délai voulu,
    /// Élise ferme proprement le cabinet — dernière sauvegarde, déchargement complet des GPU
    /// (5060 Ti / Basalt, Tesla V100 / llama-server, voix Kyutai), puis mise en veille S3 pure.
    ///
    /// POURQUOI DÉCHARGER LES GPU AVANT LA VEILLE :
    /// Sur le poste équipé d'une Tesla V100 en mode TCC, laisser Windows passer en veille alors
    /// que des contextes CUDA actifs occupent la VRAM peut figer la transition S3 (écran noir).
    /// Ici, Windows ne met plus le PC en veille tout seul : seule Élise le fait, toujours GPU vides,
    /// et le réveil du matin (<see cref="ReveilMatin"/>) recharge tout à 8 h 20.
    ///
    /// LA DÉCISION EST UN CALCUL, JAMAIS UNE LECTURE DU MODÈLE (même principe que
    /// <see cref="Courriers.PlanificateurApprentissage"/>).
    /// </summary>
    public sealed class FermetureSoirService : IDisposable
    {
        private static readonly TimeSpan IntervalleVerification = TimeSpan.FromMinutes(5);
        private static readonly TimeSpan DelaiPreavis = TimeSpan.FromSeconds(60);
        private static readonly TimeSpan DelaiLiberationGpu = TimeSpan.FromSeconds(3);
        private static readonly TimeSpan DelaiRefroidissement = TimeSpan.FromMinutes(15);
        private const int MaxLignesJournal = 200;

        public static readonly string CheminJournal = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "MedCompanion", "fermeture-soir.log");

        private static readonly object VerrouJournal = new();

        private readonly Func<bool> _medOccupe;
        private readonly Func<bool> _apprentissageActifOuEnAttente;
        private readonly Func<Task>? _sauvegarderAvantVeilleAsync;
        private readonly DispatcherTimer _minuteur;

        private DateTime _dernierDeclenchement = DateTime.MinValue;
        private bool _enCours;
        private bool _dispose;

        /// <summary>Message court pour la barre d'état.</summary>
        public event Action<string>? Statut;

        public bool EnCours => _enCours;

        public FermetureSoirService(
            Func<bool> medOccupe,
            Func<bool> apprentissageActifOuEnAttente,
            Func<Task>? sauvegarderAvantVeilleAsync = null)
        {
            _medOccupe = medOccupe;
            _apprentissageActifOuEnAttente = apprentissageActifOuEnAttente;
            _sauvegarderAvantVeilleAsync = sauvegarderAvantVeilleAsync;

            _minuteur = new DispatcherTimer { Interval = IntervalleVerification };
            _minuteur.Tick += async (_, _) => await VerifierAsync();
        }

        public void Demarrer()
        {
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            _minuteur.Start();
        }

        public void Dispose()
        {
            if (_dispose) return;
            _dispose = true;
            _minuteur.Stop();
            SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        }

        private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (e.Mode == PowerModes.Resume)
            {
                // Évite un re-déclenchement immédiat au réveil du matin avant que l'utilisateur n'arrive.
                _dernierDeclenchement = DateTime.Now;
                Journaliser("☀️ Réveil du PC détecté (sortie de veille).");
            }
        }

        // ── Décision pure (testable) ─────────────────────────────────────────

        /// <summary>
        /// Raison de fermer le cabinet maintenant, ou null s'il ne faut pas.
        /// Calcul 100 % déterministe (horloge + agenda + inactivité clavier/souris).
        /// </summary>
        public static string? Raison(
            DateTime maintenant,
            List<RendezVousDuJour> rdvs,
            TimeSpan inactivite,
            int seuilInactiviteMinutes,
            int heureSansRdv,
            bool medOccupe,
            bool apprentissageActifOuEnAttente,
            bool sauvegardeEnCours,
            bool modeStationIA = false)
        {
            if (medOccupe || apprentissageActifOuEnAttente || sauvegardeEnCours)
                return null;

            var seuil = TimeSpan.FromMinutes(Math.Clamp(seuilInactiviteMinutes, 5, 240));
            if (inactivite < seuil)
                return null;

            var moment = EliseConsigne.DeduireMoment(rdvs, maintenant);
            var resteAVoir = rdvs.Any(r => r.Etat is EtatRendezVous.AVenir or EtatRendezVous.EnCours);

            if (moment == EliseConsigne.Moment.Soir && !resteAVoir)
                return $"consultations terminées et {(int)inactivite.TotalMinutes} min sans activité";

            if (moment == EliseConsigne.Moment.SansConsultation)
            {
                if (modeStationIA)
                    return $"journée sans consultation (mode Station IA) et {(int)inactivite.TotalMinutes} min sans activité";
                if (heureSansRdv > 0 && maintenant.Hour >= heureSansRdv)
                    return $"journée sans consultation (après {heureSansRdv} h) et {(int)inactivite.TotalMinutes} min sans activité";
            }

            return null;
        }

        // ── Vérification périodique ──────────────────────────────────────────

        private async Task VerifierAsync()
        {
            if (_enCours || _dispose) return;
            if (DateTime.Now - _dernierDeclenchement < DelaiRefroidissement) return;

            try
            {
                var s = AppSettings.Load();
                if (!s.FermetureSoirActive) return;

                var inactivite = InactiviteSysteme();
                if (inactivite < TimeSpan.FromMinutes(Math.Clamp(s.FermetureSoirInactiviteMinutes, 5, 240)))
                    return;

                var fil = await Task.Run(() => JourneeService.Instance.Calculer(DateTime.Today, avecHorsAgenda: false));
                var rdvs = fil.RendezVous.Where(r => r.Etat != EtatRendezVous.Annule).ToList();

                var raison = Raison(
                    DateTime.Now,
                    rdvs,
                    inactivite,
                    s.FermetureSoirInactiviteMinutes,
                    s.FermetureSoirHeureSansRdv,
                    EstMedOccupe(),
                    _apprentissageActifOuEnAttente(),
                    BackupService.EnCours,
                    s.FermetureSoirModeStationIA);

                if (raison == null) return;

                await FermerCabinetAsync(raison, avecPreavis: true);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[FermetureSoir] Vérification : {ex.Message}");
            }
        }

        private bool EstMedOccupe()
        {
            if (_medOccupe()) return true;
            if (LlamaCppServerManager.Principal.Etat is EtatMoteurLlm.Genere or EtatMoteurLlm.Chargement) return true;
            if (LlamaCppServerManager.V100?.Etat is EtatMoteurLlm.Genere or EtatMoteurLlm.Chargement) return true;
            return false;
        }

        // ── Séquence de fermeture propre ─────────────────────────────────────

        /// <summary>
        /// Ferme proprement le cabinet : préavis éventuel, mise à jour du réveil 8 h 20,
        /// sauvegarde si due, déchargement complet des GPU (5060 Ti, V100, voix Kyutai),
        /// puis mise en veille S3 pure.
        /// </summary>
        public async Task<bool> FermerCabinetAsync(string raison, bool avecPreavis)
        {
            if (_enCours) return false;
            _enCours = true;
            _dernierDeclenchement = DateTime.Now;

            try
            {
                if (avecPreavis)
                {
                    var secondes = (int)DelaiPreavis.TotalSeconds;
                    for (int reste = secondes; reste > 0; reste--)
                    {
                        if (_dispose || EstMedOccupe() || InactiviteSysteme() < TimeSpan.FromSeconds(5))
                        {
                            Statut?.Invoke("☀️ Fermeture du cabinet annulée (activité détectée).");
                            Journaliser("☀️ Fermeture automatique annulée : activité détectée pendant le préavis.");
                            return false;
                        }

                        if (reste == secondes || reste % 15 == 0 || reste <= 5)
                            Statut?.Invoke($"🌙 Élise ferme le cabinet dans {reste} s (bougez la souris pour annuler)…");

                        await Task.Delay(1000);
                    }
                }

                Journaliser($"🌙 Fermeture du cabinet lancée ({raison}).");
                Statut?.Invoke("🌙 Élise ferme le cabinet : mise à jour du réveil…");

                // 1. Vérifier/mettre à jour le réveil de demain (8 h 20 les jours de travail)
                try
                {
                    var exe = Environment.ProcessPath;
                    if (!string.IsNullOrEmpty(exe))
                    {
                        var (okReveil, msgReveil) = ReveilMatin.MettreAJour(DateTime.Now, new AgendaService(), exe);
                        if (!string.IsNullOrWhiteSpace(msgReveil))
                            Journaliser($"   {msgReveil}");
                        else if (!okReveil)
                            Journaliser("   ⚠️ Réveil du matin non mis à jour.");
                    }
                }
                catch (Exception ex)
                {
                    Journaliser($"   ⚠️ Réveil du matin : {ex.Message}");
                }

                // 2. Dernière sauvegarde silencieuse si nécessaire
                if (_sauvegarderAvantVeilleAsync != null)
                {
                    try
                    {
                        Statut?.Invoke("🌙 Élise ferme le cabinet : sauvegarde…");
                        await _sauvegarderAvantVeilleAsync();
                    }
                    catch (Exception ex)
                    {
                        Journaliser($"   ⚠️ Sauvegarde avant veille : {ex.Message}");
                    }
                }

                // 3. Mode Station IA (si activé) : garde les GPU actifs et lance N:\StationIA\Activer-StationIA.ps1
                const string scriptStationIA = @"N:\StationIA\Activer-StationIA.ps1";
                if (AppSettings.Load().FermetureSoirModeStationIA && File.Exists(scriptStationIA))
                {
                    Journaliser("🏠 Bascule vers le mode Station IA (GPU conservés actifs, dsh web sur Tailscale).");
                    Statut?.Invoke("🏠 Élise bascule le poste en mode Station IA…");

                    try
                    {
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                        {
                            FileName = "powershell.exe",
                            Arguments = $"-NoProfile -ExecutionPolicy Bypass -File \"{scriptStationIA}\"",
                            UseShellExecute = false,
                            CreateNoWindow = true
                        });
                        return true;
                    }
                    catch (Exception ex)
                    {
                        Journaliser($"❌ Échec lancement Activer-StationIA.ps1 : {ex.Message} — repli veille S3.");
                    }
                }

                // 4. Sinon (mode classique) : libération complète des GPU puis mise en veille S3 pure
                Statut?.Invoke("🌙 Élise ferme le cabinet : déchargement des GPU (V100, 5060 Ti, voix)…");
                try { LlamaCppPrelecture.Arreter(); } catch { }
                try { LlamaCppServerManager.Stop(); } catch (Exception ex) { Journaliser($"   ⚠️ Arrêt LLM : {ex.Message}"); }
                try { await KyutaiVoixServeur.ArreterAsync(); } catch (Exception ex) { Journaliser($"   ⚠️ Arrêt voix : {ex.Message}"); }

                // Laisser le pilote NVIDIA (notamment la V100 en mode TCC) libérer complètement la VRAM.
                await Task.Delay(DelaiLiberationGpu);

                Journaliser("💤 GPU libérés — mise en veille S3 lancée.");
                Statut?.Invoke("🌙 Cabinet fermé — mise en veille…");

                // 4. Mise en veille S3 pure (disableWakeEvent: false pour conserver le réveil de 8 h 20)
                var okVeille = SetSuspendState(hibernate: false, forceCritical: false, disableWakeEvent: false);
                if (!okVeille)
                {
                    var err = Marshal.GetLastWin32Error();
                    Journaliser($"❌ Échec SetSuspendState (code Win32 {err}).");
                    Statut?.Invoke($"⚠️ Mise en veille refusée par Windows (code {err}).");
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                Journaliser($"❌ Erreur fermeture du soir : {ex.Message}");
                Statut?.Invoke($"⚠️ Fermeture du cabinet : {ex.Message}");
                return false;
            }
            finally
            {
                _enCours = false;
            }
        }

        // ── Journal de bord ──────────────────────────────────────────────────

        public static void Journaliser(string message)
        {
            try
            {
                lock (VerrouJournal)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(CheminJournal)!);
                    var ligne = $"{DateTime.Now:dd/MM/yyyy HH:mm:ss} | {message}";
                    File.AppendAllText(CheminJournal, ligne + Environment.NewLine, new UTF8Encoding(false));

                    // Conserver un fichier léger (les 200 dernières lignes)
                    var lignes = File.ReadAllLines(CheminJournal, Encoding.UTF8);
                    if (lignes.Length > MaxLignesJournal)
                        File.WriteAllLines(CheminJournal, lignes.Skip(lignes.Length - MaxLignesJournal), new UTF8Encoding(false));
                }
            }
            catch { /* journaliser ne doit jamais perturber la fermeture */ }
        }

        public static string LireJournal(int nbLignes = 15)
        {
            try
            {
                lock (VerrouJournal)
                {
                    if (!File.Exists(CheminJournal))
                        return "Aucune fermeture enregistrée pour le moment.";
                    var lignes = File.ReadAllLines(CheminJournal, Encoding.UTF8)
                        .Where(l => !string.IsNullOrWhiteSpace(l))
                        .TakeLast(nbLignes)
                        .Reverse()
                        .ToList();
                    return lignes.Count == 0
                        ? "Aucune fermeture enregistrée pour le moment."
                        : string.Join(Environment.NewLine, lignes);
                }
            }
            catch
            {
                return "Journal temporairement illisible.";
            }
        }

        // ── Interop Win32 (inactivité réelle & mise en veille S3) ────────────

        [StructLayout(LayoutKind.Sequential)]
        private struct LASTINPUTINFO
        {
            public uint cbSize;
            public uint dwTime;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

        [DllImport("powrprof.dll", SetLastError = true)]
        private static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);

        /// <summary>Durée écoulée depuis le dernier mouvement de souris ou appui clavier sur le PC.</summary>
        public static TimeSpan InactiviteSysteme()
        {
            var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
            if (!GetLastInputInfo(ref info)) return TimeSpan.Zero;
            uint elapsedMs = unchecked((uint)Environment.TickCount - info.dwTime);
            return TimeSpan.FromMilliseconds(elapsedMs);
        }
    }
}

