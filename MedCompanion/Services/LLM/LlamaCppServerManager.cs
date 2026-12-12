using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace MedCompanion.Services.LLM
{
    /// <summary>
    /// L'aiguilleur du moteur local. Med a un serveur llama.cpp par carte graphique
    /// (<see cref="LlamaCppServeur"/>) et ce point d'entrée, au nom et aux membres inchangés, envoie
    /// chaque demande au bon :
    ///
    /// - UN serveur (réglage <c>LlamaCppDeuxServeurs</c> faux, ancien fonctionnement) : la carte
    ///   principale (5060 Ti) sert tous les modèles, un à la fois, en basculant ;
    /// - DEUX serveurs (PLAN_MED_DEUX_SERVEURS.md) : Qwen 27B reste en permanence sur la V100, Gemma
    ///   et la vision sur la 5060 Ti. Choisir Qwen ne décharge plus Gemma : la bascule devient
    ///   immédiate.
    ///
    /// Le mode est fixé au démarrage de Med (comme le chemin du moteur) : changer le réglage suppose
    /// de redémarrer l'application.
    /// </summary>
    public static class LlamaCppServerManager
    {
        /// <summary>Emplacement du moteur de la carte principale si aucun réglage n'est posé : le
        /// dossier de sortie de la compilation locale de llama.cpp.</summary>
        private const string ExePathParDefaut = @"C:\Users\nair\llama.cpp\build\bin\Release\llama-server.exe";

        /// <summary>
        /// Dossier des journaux des serveurs : UN fichier par chargement, horodaté et nommé d'après le
        /// modèle et la carte. Il n'y avait qu'un fichier, écrasé à chaque démarrage — et jamais
        /// refermé : au lancement suivant, l'ouverture échouait sans rien dire et le nouveau
        /// chargement n'avait AUCUN journal.
        /// </summary>
        public static readonly string LogDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "MedCompanion", "logs");

        /// <summary>La carte principale (5060 Ti) : Gemma, la vision, la voix — et tout le reste en
        /// mode un seul serveur.</summary>
        public static LlamaCppServeur Principal { get; }

        /// <summary>La V100, qui porte Qwen 27B ; null en mode un seul serveur ou si elle n'est pas
        /// configurée (UUID vide, moteur introuvable).</summary>
        public static LlamaCppServeur? V100 { get; }

        /// <summary>Deux serveurs actifs (voir la description de la classe).</summary>
        public static bool DeuxServeurs => V100 != null;

        /// <summary>Mode Option B1 (PLAN_QWEN4_BASALT_MED.md) : Basalt Qwen4-35B + vision sur la
        /// 5060 Ti, Gemma 4 + voix Kyutai FP16 sur la V100.</summary>
        public static bool ModeBasalt { get; }

        static LlamaCppServerManager()
        {
            AppSettings? s = null;
            try { s = AppSettings.Load(); } catch { /* réglages illisibles : valeurs par défaut */ }

            var basaltActif = s is { BasaltActif: true }
                              && !string.IsNullOrWhiteSpace(s.BasaltExePath)
                              && File.Exists(s.BasaltExePath.Trim())
                              && !string.IsNullOrWhiteSpace(s.BasaltModelPath)
                              && File.Exists(s.BasaltModelPath.Trim());

            if (basaltActif)
            {
                ModeBasalt = true;
                Principal = new LlamaCppServeur("5060 Ti", s!.BasaltExePath.Trim(), s.LlamaCppGpuUuid ?? "", 8899,
                                                contexteMax: s.BasaltContexte > 0 ? s.BasaltContexte : 32768,
                                                porteLaVoix: false,
                                                estBasalt: true,
                                                maxRunning: Math.Max(1, s.BasaltMaxRunning));

                if (!string.IsNullOrWhiteSpace(s.LlamaCppV100GpuUuid)
                    && File.Exists(s.LlamaCppV100ExePath))
                {
                    V100 = new LlamaCppServeur("V100", s.LlamaCppV100ExePath.Trim(), s.LlamaCppV100GpuUuid,
                                               s.LlamaCppV100Port > 0 ? s.LlamaCppV100Port : 8898,
                                               contexteMax: 32768,
                                               porteLaVoix: false,
                                               estBasalt: false,
                                               chauffePremierAppel: true);
                }
            }
            else
            {
                var exe = string.IsNullOrWhiteSpace(s?.LlamaCppExePath) ? ExePathParDefaut : s!.LlamaCppExePath.Trim();
                Principal = new LlamaCppServeur("5060 Ti", exe, s?.LlamaCppGpuUuid ?? "", 8899,
                                                contexteMax: int.MaxValue, porteLaVoix: true);

                if (s is { LlamaCppDeuxServeurs: true }
                    && !string.IsNullOrWhiteSpace(s.LlamaCppV100GpuUuid)
                    && File.Exists(s.LlamaCppV100ExePath))
                {
                    V100 = new LlamaCppServeur("V100", s.LlamaCppV100ExePath.Trim(), s.LlamaCppV100GpuUuid,
                                               s.LlamaCppV100Port > 0 ? s.LlamaCppV100Port : 8898,
                                               contexteMax: s.LlamaCppV100Contexte > 0 ? s.LlamaCppV100Contexte : 24576,
                                               porteLaVoix: false);
                }
            }

            Principal.EtatChange += RelayerEtat;
            if (V100 != null) V100.EtatChange += RelayerEtat;
        }

        // ── Aiguillage ─────────────────────────────────────────────────────────

        /// <summary>En mode classique : Qwen 27B va sur la V100, Gemma/vision sur la 5060 Ti.
        /// En mode Basalt (Option B1) : les rôles s'inversent — Qwen 4 et vision sur la 5060 Ti
        /// (Basalt), Gemma 4 (Élise + Interne) sur la V100.</summary>
        public static bool VaSurV100(LlamaCppModelProfile profil)
            => ModeBasalt
                ? profil == LlamaCppProfiles.Gemma4Qat
                : (profil == LlamaCppProfiles.Qwen || profil == LlamaCppProfiles.SwiftQwen);

        /// <summary>Le serveur qui sert ce modèle.</summary>
        public static LlamaCppServeur ServeurPour(LlamaCppModelProfile profil)
            => V100 != null && VaSurV100(profil) ? V100 : Principal;

        /// <summary>Profil réellement chargé sur un serveur donné : Basalt porte toujours Qwen4-35B.</summary>
        private static LlamaCppModelProfile ProfilEffectif(LlamaCppServeur serveur, LlamaCppModelProfile demande)
            => serveur.EstBasalt ? LlamaCppProfiles.Qwen4Basalt : demande;

        /// <summary>Le modèle texte qu'une carte doit porter quand elle n'a rien de plus urgent : le
        /// modèle sélectionné s'il vit sur elle, sinon son modèle habituel.</summary>
        public static LlamaCppModelProfile ProfilTexteDe(LlamaCppServeur serveur)
        {
            if (serveur.EstBasalt) return LlamaCppProfiles.Qwen4Basalt;
            if (ReferenceEquals(ServeurPour(CurrentProfile), serveur)) return CurrentProfile;
            if (ModeBasalt) return LlamaCppProfiles.Gemma4Qat;
            return ReferenceEquals(serveur, V100) ? LlamaCppProfiles.Qwen : LlamaCppProfiles.Gemma4Qat;
        }

        /// <summary>Le serveur du modèle texte sélectionné.</summary>
        private static LlamaCppServeur ServeurTexte => ServeurPour(CurrentProfile);

        /// <summary>Celui que montre le voyant : la carte principale pendant une lecture d'image, sinon
        /// celle du modèle texte sélectionné. En mode un seul serveur, c'est toujours la principale.</summary>
        private static LlamaCppServeur ServeurAffiche => Principal.ModeVisionEnCours ? Principal : ServeurTexte;

        /// <summary>
        /// Modèle texte sélectionné. Le changer ne fait rien par lui-même : le chargement a lieu au
        /// prochain <see cref="EnsureRunningAsync"/>. En mode un seul serveur, il remplace le modèle
        /// chargé ; en mode deux serveurs, il choisit seulement vers quelle carte vont les demandes.
        /// </summary>
        public static LlamaCppModelProfile CurrentProfile { get; set; } = LlamaCppProfiles.Gemma4Qat;

        /// <summary>
        /// Le modèle chargé — ou à charger — sur la carte principale. C'est lui qui dit si la voix y a
        /// sa place (KyutaiVoixServeur) : en mode deux serveurs, Qwen sélectionné ne la chasse plus.
        /// </summary>
        public static LlamaCppModelProfile ProfilCartePrincipale =>
            Principal.RunningProfile
            ?? (ServeurTexte == Principal ? CurrentProfile : LlamaCppProfiles.Gemma4Qat);

        /// <summary>
        /// Raisonnement activé (true) ou coupé net (false). Contrairement au NIVEAU de réflexion
        /// (`reasoning_effort`, réglable par requête), l'interrupteur `--reasoning off` est un drapeau
        /// de démarrage : le changer impose un redémarrage du serveur. Réglé par LlamaCppProvider
        /// selon le choix de l'utilisateur, avant l'appel à EnsureRunningAsync. Sans effet sur un
        /// modèle qui ne raisonne pas (Gemma).
        /// </summary>
        public static bool ReasoningEnabled { get; set; } = true;

        /// <summary>
        /// Libération de la VRAM tenue par l'autre moteur (Ollama), appelée juste avant de démarrer un
        /// serveur. Branchée par <see cref="LLMServiceFactory"/>.
        /// </summary>
        public static Func<Task>? LibererVramConcurrente { get; set; }

        /// <summary>
        /// Appelé juste avant de charger un modèle sur la carte principale, avec le profil : la voix de
        /// Med (KyutaiVoixServeur) y rend sa mémoire si ce n'est pas un Gemma. Jamais appelé pour la
        /// V100, où la voix n'est pas.
        /// </summary>
        public static Func<LlamaCppModelProfile, Task>? AvantChargement { get; set; }

        // ── Démarrage ──────────────────────────────────────────────────────────

        /// <summary>
        /// Démarre le serveur qui doit répondre et attend qu'il réponde. Sans effet s'il est déjà
        /// actif dans le mode demandé (appel bon marché, fait avant chaque requête).
        /// </summary>
        /// <param name="forVision">true pour une requête image : le modèle de vision, toujours sur la
        /// carte principale. Vision et MTP s'excluent, d'où un redémarrage à chaque changement d'usage.</param>
        public static Task<(bool success, string message)> EnsureRunningAsync(bool forVision = false)
        {
            if (forVision)
            {
                if (ModeBasalt)
                    return Principal.EnsureRunningAsync(LlamaCppProfiles.Qwen4Basalt, false, ReasoningEnabled);
                return Principal.EnsureRunningAsync(LlamaCppProfiles.VisionProfile, true, ReasoningEnabled,
                                                    DeuxServeurs ? ContexteVisionAvecVoix : int.MaxValue);
            }
            var cible = ServeurTexte;
            return cible.EnsureRunningAsync(ProfilEffectif(cible, CurrentProfile), false, ReasoningEnabled);
        }

        /// <summary>Le serveur retenu pour UNE demande de texte. <see cref="Repli"/> : Gemma n'était pas
        /// là et Qwen (V100) répond à sa place — sans réflexion, pour des réponses courtes.</summary>
        public sealed record RouteTexte(LlamaCppServeur Serveur, bool Repli);

        /// <summary>
        /// Prépare une demande de texte et dit à quel serveur l'envoyer (étape 4 bis du plan,
        /// demandée par le médecin le 03/11/2026 : « toujours un moteur actif » pour Élise).
        ///
        /// En mode deux serveurs, quand le modèle sélectionné vit sur la carte principale (Gemma) et
        /// qu'il n'y est pas prêt — lecture d'image en cours, chargement, veille, panne :
        ///   • Qwen sur la V100 est LIBRE (chargé, aucune requête) → il répond à la place ;
        ///   • Qwen est occupé (courrier, synthèse) → on attend la fin de la lecture d'image, sans la
        ///     couper. Avant, une demande Gemma arrivant pendant la lecture d'un document arrêtait
        ///     le modèle de vision en pleine page pour recharger Gemma.
        /// Le serveur V100 n'a qu'une place (-np 1) : y envoyer Élise pendant une synthèse la ferait
        /// attendre des minutes, d'où la condition « libre ».
        /// </summary>
        public static async Task<(bool success, string message, RouteTexte route)> PreparerTexteAsync()
        {
            var cible = ServeurTexte;

            if (ModeBasalt)
            {
                // En mode Option B1 : Gemma vit sur la V100, Qwen 4 sur la 5060 Ti (Principal).
                // Si Gemma (V100) n'est pas prêt alors que Qwen 4 (5060 Ti) l'est, repli immédiat
                // vers Qwen 4 sans réflexion (Élise ne patiente pas).
                if (V100 is { } v100B && ReferenceEquals(cible, v100B))
                {
                    var gemmaAbsent = v100B.Etat is EtatMoteurLlm.Chargement or EtatMoteurLlm.Arrete or EtatMoteurLlm.Erreur;
                    var qwen4Libre  = Principal.Etat == EtatMoteurLlm.Pret && Principal.RunningProfile != null;
                    if (gemmaAbsent && qwen4Libre)
                    {
                        if (v100B.Etat is EtatMoteurLlm.Arrete or EtatMoteurLlm.Erreur)
                            _ = v100B.EnsureRunningAsync(LlamaCppProfiles.Gemma4Qat, false, ReasoningEnabled);
                        System.Diagnostics.Debug.WriteLine($"[LLM] Repli sur Qwen4 (5060 Ti) : V100 {v100B.Etat}.");
                        return (true, "Repli sur Qwen4 (5060 Ti).", new RouteTexte(Principal, true));
                    }
                }
                var (okB, msgB) = await cible.EnsureRunningAsync(ProfilEffectif(cible, CurrentProfile), false, ReasoningEnabled);
                return (okB, msgB, new RouteTexte(cible, false));
            }

            if (V100 is { } v100 && ReferenceEquals(cible, Principal))
            {
                var gemmaAbsent = Principal.ModeVisionEnCours
                               || Principal.Etat is EtatMoteurLlm.Chargement or EtatMoteurLlm.Arrete or EtatMoteurLlm.Erreur;
                var qwenLibre   = v100.Etat == EtatMoteurLlm.Pret && v100.RunningProfile != null;

                if (gemmaAbsent && qwenLibre)
                {
                    // En veille ou en panne, rien d'autre ne rappellerait Gemma : on le recharge en
                    // fond pendant que Qwen répond. (Après une image, le retour est déjà programmé.)
                    if (!Principal.ModeVisionEnCours && Principal.Etat is EtatMoteurLlm.Arrete or EtatMoteurLlm.Erreur)
                        _ = Principal.EnsureRunningAsync(CurrentProfile, false, ReasoningEnabled);

                    System.Diagnostics.Debug.WriteLine($"[LLM] Repli sur Qwen (V100) : carte principale {Principal.Etat}{(Principal.ModeVisionEnCours ? ", lecture d'image" : "")}.");
                    return (true, "Repli sur Qwen (V100).", new RouteTexte(v100, true));
                }

                // Qwen occupé : laisser finir la lecture d'image — ou le chargement du modèle de vision
                // qui la précède — plutôt que de la couper.
                var limite = DateTime.UtcNow.AddMinutes(5);
                while ((Volatile.Read(ref _lecturesImageEnCours) > 0
                        || (Principal.ModeVisionEnCours && Principal.Etat == EtatMoteurLlm.Chargement))
                       && DateTime.UtcNow < limite)
                    await Task.Delay(500);
            }

            var (ok, message) = await cible.EnsureRunningAsync(CurrentProfile, false, ReasoningEnabled);
            return (ok, message, new RouteTexte(cible, false));
        }

        /// <summary>
        /// Contexte de la vision en mode deux serveurs, pour que la voix d'Élise reste chargée à côté
        /// sur la 5060 Ti. Mesuré le 03/11/2026 (page A4 à 1 800 px = 4 052 tokens d'image, 1 407 en
        /// sortie) : voix + Qwen3-VL en 10 240 = 15,25 Go au plus fort, en lisant ET en parlant à la
        /// fois, sur 16,3 Go. En 32 768 (réglage d'origine), ça ne tenait pas.
        /// </summary>
        public const int ContexteVisionAvecVoix = 10240;

        /// <summary>
        /// En mode deux serveurs, charge l'AUTRE carte après le modèle d'ouverture : Gemma sur la
        /// principale si Qwen est sélectionné, Qwen sur la V100 sinon. L'un après l'autre et jamais en
        /// même temps : les deux lisent plusieurs Go sur le même disque et passent par la RAM.
        /// Sans effet en mode un seul serveur.
        /// </summary>
        public static async Task<(bool success, string message)> PrechargerAutreServeurAsync()
        {
            if (V100 == null) return (true, "Un seul serveur.");

            if (ModeBasalt)
            {
                return ServeurTexte == V100
                    ? await Principal.EnsureRunningAsync(LlamaCppProfiles.Qwen4Basalt, false, ReasoningEnabled)
                    : await V100.EnsureRunningAsync(LlamaCppProfiles.Gemma4Qat, false, ReasoningEnabled);
            }

            return ServeurTexte == V100
                ? await Principal.EnsureRunningAsync(LlamaCppProfiles.Gemma4Qat, false, ReasoningEnabled)
                : await V100.EnsureRunningAsync(LlamaCppProfiles.Qwen, false, ReasoningEnabled);
        }

        /// <summary>Nettoie tout llama-server.exe orphelin d'une session précédente, sur les deux moteurs.</summary>
        public static void CleanupOrphansAtStartup()
        {
            Principal.CleanupOrphansAtStartup();
            V100?.CleanupOrphansAtStartup();
        }

        /// <summary>Ce process est le serveur d'une AUTRE carte que <paramref name="moi"/> : ce n'est
        /// pas un orphelin, même s'il tourne sur le même exécutable.</summary>
        internal static bool SuiviParUnAutre(int pid, LlamaCppServeur moi)
            => (!ReferenceEquals(moi, Principal) && Principal.Suit(pid))
            || (V100 != null && !ReferenceEquals(moi, V100) && V100.Suit(pid));

        // ── Arrêt ──────────────────────────────────────────────────────────────

        /// <summary>Arrête TOUS les serveurs (fermeture de Med, bouton décharger, passage à Ollama...).</summary>
        public static void Stop()
        {
            Principal.Stop();
            V100?.Stop();
        }

        /// <summary>Arrête seulement le serveur du modèle texte sélectionné — pour appliquer un réglage
        /// de ce modèle (contexte, cache) sans décharger l'autre carte.</summary>
        public static void ArreterServeurTexte() => ServeurTexte.Stop();

        // ── Requêtes ───────────────────────────────────────────────────────────

        public static string BaseUrl => ServeurTexte.BaseUrl;

        /// <summary>Adresse du serveur qui lit les images (toujours la carte principale).</summary>
        public static string VisionBaseUrl => Principal.BaseUrl;

        /// <summary>À encadrer autour de chaque requête (<c>using var _ = SuivreRequete();</c>) : état
        /// « génère » et date de dernière activité du serveur concerné.</summary>
        public static IDisposable SuivreRequete(bool vision = false)
        {
            if (!vision) return ServeurTexte.SuivreRequete();

            Interlocked.Increment(ref _lecturesImageEnCours);
            return new FinDeLectureImage(Principal.SuivreRequete());
        }

        // ── Retour de Gemma après une lecture d'image (étape 4) ────────────────
        // La vision prend la place de Gemma sur la carte principale. Avant, Gemma ne revenait qu'à
        // la demande suivante qui le voulait : constaté le 03/11/2026, 4 min avec le modèle de vision
        // chargé pour rien, et la voix d'Élise coupée pendant ce temps. Avec deux serveurs, plus rien
        // ne rappelle Gemma quand Qwen est sélectionné : on le recharge donc nous-mêmes, une fois la
        // lecture finie. Le délai laisse passer les pages suivantes d'un même document (lues à la
        // suite, à quelques secondes d'intervalle) sans recharger entre chaque.

        /// <summary>Délai sans nouvelle image avant de rendre la carte principale à Gemma.</summary>
        private static readonly TimeSpan DelaiRetourTexte = TimeSpan.FromSeconds(20);

        private static int _lecturesImageEnCours;
        private static long _finDerniereLectureTicks;
        private static Timer? _minuterieRetourTexte;

        private sealed class FinDeLectureImage : IDisposable
        {
            private readonly IDisposable _suivi;
            private int _terminee;

            public FinDeLectureImage(IDisposable suivi) => _suivi = suivi;

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _terminee, 1) == 1) return;
                _suivi.Dispose();
                Interlocked.Exchange(ref _finDerniereLectureTicks, DateTime.UtcNow.Ticks);
                if (Interlocked.Decrement(ref _lecturesImageEnCours) == 0)
                    ProgrammerRetourTexte();
            }
        }

        private static void ProgrammerRetourTexte()
        {
            if (ModeBasalt || V100 == null) return;   // Basalt : pas de bascule vision ; un seul serveur : prochain appel texte
            var minuterie = new Timer(_ => _ = RendreCartePrincipaleAuTexteAsync(), null, DelaiRetourTexte, Timeout.InfiniteTimeSpan);
            Interlocked.Exchange(ref _minuterieRetourTexte, minuterie)?.Dispose();
        }

        private static async Task RendreCartePrincipaleAuTexteAsync()
        {
            // Une autre image est arrivée entre-temps : c'est la fin de CELLE-LÀ qui reprogrammera.
            if (Volatile.Read(ref _lecturesImageEnCours) > 0) return;
            if (DateTime.UtcNow - new DateTime(Interlocked.Read(ref _finDerniereLectureTicks), DateTimeKind.Utc) < DelaiRetourTexte - TimeSpan.FromSeconds(1)) return;
            if (!Principal.ModeVisionEnCours || Principal.Etat != EtatMoteurLlm.Pret) return;

            var profil = ServeurTexte == Principal ? CurrentProfile : LlamaCppProfiles.Gemma4Qat;
            await Principal.EnsureRunningAsync(profil, false, ReasoningEnabled);
        }

        // ── État publié ────────────────────────────────────────────────────────

        /// <summary>Levé à chaque changement d'état de n'importe quel serveur, depuis n'importe quel thread.</summary>
        public static event Action? EtatChange;

        private static void RelayerEtat()
        {
            try { EtatChange?.Invoke(); } catch { /* un abonné défaillant ne doit pas bloquer le moteur */ }
        }

        public static EtatMoteurLlm Etat            => ServeurAffiche.Etat;
        public static string        EtatMessage     => ServeurAffiche.EtatMessage;
        public static bool          IsRunning       => ServeurTexte.IsRunning;
        public static int?          RunningProcessId => ServeurTexte.RunningProcessId;
        public static string?       LogPath         => ServeurTexte.LogPath;

        /// <summary>Modèle réellement chargé sur la carte montrée par le voyant.</summary>
        public static LlamaCppModelProfile? RunningProfile => ServeurAffiche.RunningProfile;

        public static bool? RunningModeIsVision => ServeurAffiche.RunningModeIsVision;

        /// <summary>Une lecture d'image est chargée ou en cours de chargement (carte principale).</summary>
        public static bool ModeVisionEnCours => Principal.ModeVisionEnCours;

        public static TimeSpan DureeDernierChargement  => ServeurTexte.DureeDernierChargement;
        public static int      NumeroDernierChargement => ServeurTexte.NumeroDernierChargement;
    }

    /// <summary>État d'un serveur llama.cpp, publié par <see cref="LlamaCppServeur"/>.</summary>
    public enum EtatMoteurLlm
    {
        /// <summary>Aucun modèle chargé ; le prochain appel en chargera un.</summary>
        Arrete,
        /// <summary>Serveur en cours de démarrage.</summary>
        Chargement,
        /// <summary>Modèle chargé en VRAM, au repos.</summary>
        Pret,
        /// <summary>Au moins une requête en cours.</summary>
        Genere,
        /// <summary>Démarrage impossible ou serveur perdu.</summary>
        Erreur
    }
}
