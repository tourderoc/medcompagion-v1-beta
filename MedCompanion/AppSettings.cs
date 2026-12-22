namespace MedCompanion
{
    public class AppSettings
    {
        // Informations du médecin
        public string Medecin { get; set; } = "Dr Lassoued Nair";
        public string Specialite { get; set; } = "Pédopsychiatre (conventionné secteur 1)";
        public string Rpps { get; set; } = "10100386167";
        public string Finess { get; set; } = "831018791";
        public string Telephone { get; set; } = "0752758732";
        public string Email { get; set; } = "pedopsy.lassoued@gmail.com";
        
        // Adresse du cabinet
        public string Adresse { get; set; } = "390 1er DFL Le Pradet 83220";
        public string Ville { get; set; } = "Le Pradet";
        
        // Signature numérique
        public bool EnableDigitalSignature { get; set; } = true;
        public string SignatureImagePath { get; set; } = "Assets/signature.png";
        
        // Configuration LLM
        public string LLMProvider { get; set; } = "OpenAI"; // "OpenAI" ou "Ollama"
        public string OllamaBaseUrl { get; set; } = "http://localhost:11434";
        public string OllamaModel { get; set; } = "llama3.2:latest";
        public string OpenAIModel { get; set; } = "gpt-4o-mini";
        
        // Modèle dédié pour l'anonymisation (Local uniquement par sécurité)
        public string AnonymizationModel { get; set; } = "llama3.2:latest";

        // Modèle dédié à l'OCR / vision (GlmOcrService).
        // Épinglé pour que l'OCR ne dépende jamais du modèle de conversation sélectionné.
        // Local obligatoire : le service refuse de démarrer sur un modèle -cloud.
        public string OcrModel { get; set; } = "glm-ocr:latest";

        // Dernier modèle utilisé pour la régénération
        public string LastRegenerationModel { get; set; } = "deepseek-r1:8b";

        // Configuration Agent de Pilotage
        public bool IsPilotageAgentActive { get; set; } = true;
        public string PilotageAgentProvider { get; set; } = "Ollama";
        public string PilotageAgentModel { get; set; } = "gpt-oss:20b";  // ✅ Corrigé: gpt-oss (avec 2 's')
        public double PilotageAgentTemperature { get; set; } = 0.3;

        // Modèle Whisper sélectionné ("Medium" | "LargeV3")
        public string WhisperModel { get; set; } = "Medium";

        /// <summary>Voix de Med : « Kyutai » (naturelle, sur la carte du moteur de langage, choisie
        /// le 24/10/2026) ou « Piper » (l'ancienne, sur le processeur). Piper reste le secours.</summary>
        public string MoteurVoix { get; set; } = "Kyutai";

        /// <summary>Dossier du serveur de voix Kyutai : venv Python, modèles (hf), serveur_voix.py.</summary>
        public string VoixKyutaiDir { get; set; } = @"N:\PosteTravail\essai-voix";

        /// <summary>Voix Kyutai choisie (identifiant CML-TTS). Défaut : celle que le médecin préfère.</summary>
        public string VoixMed { get; set; } = "12080_11650_000047-0001";

        /// <summary>Poste de Med : dire « Élise » ouvre l'écoute, comme Espace (détecteur dédié, sur le processeur).</summary>
        public bool ReveilPrenom { get; set; } = true;

        /// <summary>Seuil du détecteur de prénom (0-1) : plus haut, moins de fausses alertes (Whisper les écarte de toute façon), plus de prénoms manqués. 0,6 depuis le 24/10 au soir (0,85 obligeait à élever la voix) ; avec le gain automatique de la veille.</summary>
        public float ReveilSeuil { get; set; } = 0.6f;

        /// <summary>Dossier des modèles Whisper (ggml-*.bin). Vide = dossier de l'application dans
        /// AppData, où Med télécharge ses modèles — utile sur un poste neuf. Renseigné, c'est la seule
        /// source : aucun autre dossier n'est consulté. Lu au démarrage de l'application.</summary>
        public string WhisperModelsDir { get; set; } = "";

        /// <summary>
        /// Fichier de modèle Whisper à utiliser, chemin complet. Renseigné, il PRIME sur le catalogue
        /// des quatre tailles standard et rien n'est téléchargé : c'est ainsi qu'on sert un modèle qui
        /// n'existe pas chez OpenAI, comme le large-v3 spécialisé français (bofenghuang).
        /// Vide = comportement d'origine (tailles standard, téléchargées si absentes).
        /// Mesuré le 16/09/2026 : le modèle français supprime les boucles d'hallucination que le
        /// large-v3 générique produisait (28 répétitions d'une même phrase sur 16 min de consultation).
        /// </summary>
        public string WhisperModelPath { get; set; } = "";

        /// <summary>
        /// Injecter le vocabulaire personnalisé dans le prompt de Whisper. Désactivé par défaut depuis
        /// le 16/09/2026 : mesuré sur trois séances réelles, ce prompt DOUBLE le temps de transcription
        /// (il est retraité à chaque tronçon), n'améliore aucun terme que le modèle français ne trouvait
        /// déjà, et c'est lui que le modèle recrachait en boucle sur les passages sans parole.
        /// Le fichier de vocabulaire reste en place : réactiver ce réglage suffit à le réutiliser.
        /// </summary>
        public bool WhisperVocabPromptActif { get; set; } = false;

        /// <summary>
        /// Index CUDA de la carte sur laquelle charger Whisper. -1 = laisser ggml choisir
        /// (comportement d'origine, la première carte).
        ///
        /// Sur un poste à deux cartes, réserver la petite à Whisper laisse toute la VRAM de la
        /// grande au modèle de langage : les deux cohabitent alors sans se disputer la mémoire,
        /// et une dictée ne fait plus décharger le LLM.
        ///
        /// Attention, il s'agit bien d'un index CUDA et non de celui affiché par nvidia-smi :
        /// CUDA classe les cartes de la plus rapide à la plus lente, nvidia-smi les classe par
        /// bus PCI. Les deux listes peuvent donc être inversées.
        /// </summary>
        public int WhisperGpuDevice { get; set; } = -1;

        /// <summary>
        /// Carte réservée à Whisper, désignée par son UUID (nvidia-smi --query-gpu=uuid --format=csv).
        /// Renseigné, il PRIME sur <see cref="WhisperGpuDevice"/>, qui n'est plus lu.
        ///
        /// Pourquoi l'UUID : un numéro de carte dépend de l'ordre d'énumération, et sur le poste du
        /// cabinet l'ordre CUDA (la plus rapide d'abord) est l'inverse de celui de nvidia-smi. Un
        /// numéro juste aujourd'hui peut envoyer Whisper sur la carte du LLM après un changement de
        /// pilote ou de slot, sans aucun message. Avec l'UUID, Med aligne l'ordre CUDA de son propre
        /// processus sur le bus PCI et retrouve le bon numéro à chaque chargement.
        /// </summary>
        public string WhisperGpuUuid { get; set; } = "";

        // Micro sélectionné pour la dictée (nom du périphérique, ex: "Amazon Basics USB Microphone").
        // Stocké par nom (pas par index) car l'index Windows n'est pas stable entre deux sessions
        // (branchement/débranchement USB) — vide = périphérique par défaut du système.
        public string MicrophoneDeviceName { get; set; } = "";

        // Niveau de réflexion ("low" | "medium" | "high") pour les modèles Ollama qui exposent un
        // "reasoning_effort" graduable (gpt-oss, hybrides Qwen3 calqués sur ce format). Vide = défaut.
        public string OllamaReasoningEffort { get; set; } = "";

        /// <summary>Réglages par profil llama.cpp, format compact "id=contexte,mtp,kv;..." —
        /// voir LlamaCppProfiles.LoadSettings. Vide = valeurs par défaut de chaque profil.</summary>
        public string LlamaCppProfileSettings { get; set; } = "";

        /// <summary>Interrupteur général du moteur local llama.cpp. À false, tous les modèles
        /// repassent par Ollama — filet de sécurité, l'app reste utilisable sans llama.cpp.</summary>
        public bool LlamaCppEnabled { get; set; } = true;

        /// <summary>Id du profil llama.cpp utilisé pour les requêtes image, indépendant du modèle
        /// de texte sélectionné. Vide = premier profil capable de vision.</summary>
        public string LlamaCppVisionProfile { get; set; } = "";

        /// <summary>Chemin complet du llama-server.exe. Vide = emplacement historique
        /// (C:\Users\nair\llama.cpp\build\bin\Release). À renseigner sur une machine où le moteur
        /// est ailleurs, plutôt que de recompiler. Lu au démarrage de l'application.</summary>
        public string LlamaCppExePath { get; set; } = "";

        /// <summary>Dossier contenant les modèles GGUF. Tous les chemins de modèles des profils en
        /// découlent. Vide = aucun modèle chargeable, et Med le dit : il n'y a plus d'emplacement de
        /// repli. Lu au démarrage de l'application.</summary>
        public string LlamaCppModelsDir { get; set; } = "";

        /// <summary>Minutes sans requête avant de décharger le modèle llama.cpp. 0 = jamais tant que Med
        /// est ouvert. 120 par défaut : couvre une consultation et une pause déjeuner, la 5060 Ti étant
        /// réservée au LLM. Lu au démarrage de l'application.</summary>
        public int LlamaCppIdleUnloadMinutes { get; set; } = 120;

        /// <summary>Pré-lecture de l'autre modèle llama.cpp dans le cache Windows, pour que le switch Qwen ↔
        /// Gemma parte d'un fichier déjà en mémoire (~4-5 s) plutôt que du disque (~70 s). Voir
        /// LlamaCppPrelecture. Lu au démarrage de l'application.</summary>
        public bool LlamaCppPrelectureActive { get; set; } = true;

        /// <summary>Mode de lecture du modèle au démarrage de llama-server : « no-mmap » (historique : le
        /// fichier est lu dans une copie en mémoire puis envoyé à la carte) ou « mmap » (le fichier est
        /// projeté en mémoire, sans copie quand il est déjà dans le cache Windows). En essai le 15/09/2026 :
        /// comparer la phase de lecture des poids dans logs\llama-server_*.log. Relu à chaque démarrage
        /// du serveur.</summary>
        public string LlamaCppLoadMode { get; set; } = "no-mmap";

        /// <summary>
        /// Moteur utilisé par le service qualité du Dossier de Restitution : « qwen » ou
        /// « gemma ». Les deux sont en essai — Qwen raisonne plus finement, Gemma répond plus
        /// vite — et le médecin veut comparer leurs signalements sur ses propres dossiers.
        /// Chaque constat porte le nom du moteur qui l'a produit, sinon la comparaison ne dit
        /// rien. Retenu ici pour ne pas être redemandé à chaque ouverture.
        /// </summary>
        public string QualiteMoteur { get; set; } = "qwen";

        /// <summary>
        /// Carte graphique réservée à llama-server, désignée par son UUID CUDA
        /// (nvidia-smi --query-gpu=uuid --format=csv). Vide = comportement d'origine, llama.cpp
        /// utilise toutes les cartes visibles.
        ///
        /// Sur un poste à deux cartes inégales, laisser llama.cpp répartir un modèle sur les deux
        /// fait tomber le débit au niveau de la plus lente : mesuré 38 tok/s réparti contre
        /// 98 tok/s sur la seule RTX 5060 Ti (11/09/2026). La petite carte reste alors libre pour
        /// l'affichage et Whisper.
        ///
        /// L'UUID plutôt que l'index : il ne change pas si une carte change de slot ou si l'ordre
        /// d'énumération CUDA change. Posé uniquement sur le processus llama-server, jamais au
        /// niveau de la session, qui masquerait l'autre carte à Whisper.
        /// </summary>
        public string LlamaCppGpuUuid { get; set; } = "";

        /// <summary>
        /// La Tesla V100 (montée le 01/11/2026), désignée par son UUID : pastille du bandeau, et carte
        /// de Qwen 27B quand <see cref="LlamaCppDeuxServeurs"/> est vrai (PLAN_MED_DEUX_SERVEURS.md).
        /// Vide = pas de pastille V100, et Qwen reste sur la carte principale.
        /// </summary>
        public string LlamaCppV100GpuUuid { get; set; } = "";

        /// <summary>
        /// Deux serveurs en permanence : Gemma (et la vision) sur la carte principale, Qwen 27B sur
        /// la V100. Faux = ancien fonctionnement, un seul serveur qui bascule d'un modèle à l'autre :
        /// c'est le BOUTON DE SECOURS si la V100 pose problème.
        /// </summary>
        public bool LlamaCppDeuxServeurs { get; set; } = false;

        /// <summary>
        /// Moteur de la V100 : une version CUDA 12.x qui sait encore parler à Volta (sm_70) — le
        /// moteur CUDA 13 de la carte principale ne la gère plus.
        /// </summary>
        public string LlamaCppV100ExePath { get; set; } = @"N:\llama-cuda124-v100\llama-server.exe";

        /// <summary>Port du serveur de la V100 ; la carte principale garde 8899.</summary>
        public int LlamaCppV100Port { get; set; } = 8898;

        /// <summary>Plafond du contexte sur la V100 : Qwen avec MTP en 32 768 y manque de mémoire,
        /// 24 576 tient (mesuré le 01/11/2026). En mode Basalt (Option B1), la V100 porte Gemma 4 12B
        /// à 32 768 de contexte.</summary>
        public int LlamaCppV100Contexte { get; set; } = 24576;

        // ── Mode Basalt / Qwen4-35B-A3B (PLAN_QWEN4_BASALT_MED.md, 12/12/2026) ──
        /// <summary>
        /// Active l'architecture Option B1 : Qwen4-35B-A3B (texte, raisonnement et vision native)
        /// sur la 5060 Ti via Basalt, et Gemma 4 12B + MTP sur la V100.
        /// Faux par défaut = BOUTON DE SECOURS qui ramène Med intégralement sur llama.cpp.
        /// </summary>
        public bool BasaltActif { get; set; } = false;

        /// <summary>Exécutable Basalt (CUDA 13, Blackwell sm_120).</summary>
        public string BasaltExePath { get; set; } = @"N:\basalt\bin\basalt.exe";

        /// <summary>Paquet .basalt de Qwen4-35B-A3B (sur NVMe pour la table n-gram).</summary>
        public string BasaltModelPath { get; set; } = @"N:\llm\Qwen4-35B-A3B-NVFP4.basalt";

        /// <summary>Contexte maximal alloué à Qwen4 sous Basalt (KV élastique int8 : 0 VRAM au repos, 65 536 sur 64 Go RAM).</summary>
        public int BasaltContexte { get; set; } = 65536;

        /// <summary>Requêtes simultanées sur Basalt (1 en Option B1 où Gemma sert Élise sur la V100).</summary>
        public int BasaltMaxRunning { get; set; } = 1;

        /// <summary>
        /// Fait tourner la voix d'Élise (Kyutai TTS 1.6B) en FP16 sur la Tesla V100 via venv-v100
        /// (PyTorch cu124, 4,74 Go VRAM, 0,78 s TTFA). Faux = ancien comportement sur la 5060 Ti.
        /// </summary>
        public bool VoixKyutaiSurV100 { get; set; } = false;

        // Configuration Handy (transcription vocale)
        public string HandyHotkey { get; set; } = "Ctrl+Space";
        public bool HandyEnabled { get; set; } = true;

        // Configuration VPS Monitoring (Parent'aile)
        public string VpsMonitoringUrl { get; set; } = "http://145.223.117.145:5050";
        public bool VpsMonitoringEnabled { get; set; } = false;

        // Configuration SMTP Pilotage (Gmail)
        public string SmtpHost { get; set; } = "smtp.gmail.com";
        public int SmtpPort { get; set; } = 587;
        public string SmtpUsername { get; set; } = "parentaile.lassoued@gmail.com";
        public string SmtpPassword { get; set; } = "";  // Mot de passe d'application Gmail
        public string SmtpFromEmail { get; set; } = "parentaile.lassoued@gmail.com";
        public string SmtpFromName { get; set; } = "Parent'aile - Cabinet Dr Lassoued";

        // ── Fermeture automatique du soir par Élise (Services/Systeme/FermetureSoir.cs) ──
        /// <summary>Élise ferme automatiquement le cabinet le soir : sauvegarde, décharge les GPU
        /// (V100, 5060 Ti, voix) puis met le PC en veille S3 pure (réveil programmé à 8 h 20).</summary>
        public bool FermetureSoirActive { get; set; } = true;

        /// <summary>Minutes sans clavier ni souris (inactivité Windows) avant la fermeture auto.</summary>
        public int FermetureSoirInactiviteMinutes { get; set; } = 30;

        /// <summary>Heure minimale les jours sans consultation à l'agenda (0 = jamais les jours sans RDV).</summary>
        public int FermetureSoirHeureSansRdv { get; set; } = 20;

        /// <summary>Si vrai, au lieu de vider les GPU et passer en veille S3, Élise bascule le poste
        /// en mode « Station IA » (N:\StationIA\Activer-StationIA.ps1) : ferme Med/Doctolib/Chrome/Firefox,
        /// verrouille l'écran, garde Qwen 4 &amp; Gemma 4 actifs et lance dsh web sur Tailscale.</summary>
        public bool FermetureSoirModeStationIA { get; set; } = false;

        // ── Mode Vacances (suspend le réveil automatique 8 h 20 d'Élise jusqu'au retour) ──
        /// <summary>Si vrai, Élise ne programme aucun réveil 8 h 20 entre <see cref="VacancesDebut"/> inclus
        /// et <see cref="VacancesRetour"/> exclu (même sans RDV dans l'agenda / repli lundi-vendredi).</summary>
        public bool ModeVacancesActif { get; set; } = false;

        /// <summary>Premier jour de vacances sans cabinet (format ISO yyyy-MM-dd).</summary>
        public string VacancesDebut { get; set; } = "";

        /// <summary>Jour de reprise au cabinet (format ISO yyyy-MM-dd) — réveil 8 h 20 repris automatiquement ce jour-là.</summary>
        public string VacancesRetour { get; set; } = "";

        /// <summary>Indique si <paramref name="jour"/> tombe dans la période de vacances configurée (Début inclus, Retour exclu).</summary>
        public bool EstEnVacances(DateTime jour)
        {
            if (!ModeVacancesActif) return false;
            if (!DateTime.TryParseExact(VacancesDebut, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out var debut))
                return false;
            if (!DateTime.TryParseExact(VacancesRetour, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.None, out var retour))
                return false;
            if (retour.Date <= debut.Date) return false;
            return jour.Date >= debut.Date && jour.Date < retour.Date;
        }

        // ── Sam, l'interne silencieux (PLAN_SAM_INTERNE.md, Services/Sam/) ──
        /// <summary>Active l'écoute silencieuse automatique de Sam à l'ouverture d'un dossier patient en mode Consultation.</summary>
        public bool SamActif { get; set; } = true;

        /// <summary>Minutes de silence continu avant que Sam ne se mette en pause automatiquement (dossier laissé ouvert).</summary>
        public int SamPauseSilenceMinutes { get; set; } = 15;

        /// <summary>Active la détection automatique par Sam des ordonnances imprimées depuis Doctolib (spouleur Windows + vision Qwen 4).</summary>
        public bool SamCaptureOrdonnanceAuto { get; set; } = true;

        private static readonly string SettingsFilePath = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "MedCompanion",
            "appsettings.json"
        );

        public static AppSettings Load()
        {
            try
            {
                if (System.IO.File.Exists(SettingsFilePath))
                {
                    var json = System.IO.File.ReadAllText(SettingsFilePath);
                    return System.Text.Json.JsonSerializer.Deserialize<AppSettings>(json) ?? new AppSettings();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[AppSettings] Erreur chargement : {ex.Message}");
            }
            return new AppSettings();
        }

        public void Save()
        {
            try
            {
                var directory = System.IO.Path.GetDirectoryName(SettingsFilePath);
                if (!string.IsNullOrEmpty(directory) && !System.IO.Directory.Exists(directory))
                {
                    System.IO.Directory.CreateDirectory(directory);
                }

                var options = new System.Text.Json.JsonSerializerOptions { WriteIndented = true };
                var json = System.Text.Json.JsonSerializer.Serialize(this, options);
                System.IO.File.WriteAllText(SettingsFilePath, json);
                System.Diagnostics.Debug.WriteLine($"[AppSettings] Sauvegardé : {SettingsFilePath}");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[AppSettings] Erreur sauvegarde : {ex.Message}");
                throw;
            }
        }
    }
}
