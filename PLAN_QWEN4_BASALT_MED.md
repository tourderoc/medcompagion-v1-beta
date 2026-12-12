# Plan — Passage de Med sur Qwen4-35B-A3B (Basalt sur 5060 Ti + Kyutai FP16 sur V100)

> **Date d'ouverture :** 12 décembre 2026  
> **Statut :** essais matériels et bancs d'essai à blanc **réalisés et validés** le 12/12/2026 ; **aucun code de Med modifié**, aucun fichier existant supprimé.  
> **Docs liés :** [PLAN_MED_DEUX_SERVEURS.md](PLAN_MED_DEUX_SERVEURS.md), [PLAN_MOTEUR_LLM_LOCAL.md](PLAN_MOTEUR_LLM_LOCAL.md), [PLAN_SERVEUR_IA_MAISON.md](PLAN_SERVEUR_IA_MAISON.md)

---

## 1. L'idée en une phrase

Remplacer la chaîne actuelle (Qwen3.8-27B sur V100 + Gemma 4 / Qwen3-VL en bascule + Kyutai sur 5060 Ti) par **Qwen4-35B-A3B sous Basalt (`v0.7.3`) sur la RTX 5060 Ti** — texte, raisonnement **et vision native sans bascule** à **143–150 tok/s** — et déplacer la **voix d'Élise (Kyutai TTS 1.6B en `FP16`)** sur la **Tesla V100 16 Go**, avec option d'y garder ou non Gemma 4 12B.

---

## 2. Check-up matériel réel du poste (relevé le 12/12/2026)

| Composant | Relevé réel | Impact |
|---|---|---|
| **Carte mère** | ASRock AB350 Pro4 (AM4, chipset B350) | PCIe 3.0 max (CPU) / PCIe 2.0 (chipset). **Ne pas couper le CSM** (`C:` en MBR) ; Above 4G déjà actif. |
| **CPU** | AMD Ryzen 7 5700X (8C / 16T, AVX2) | Suffisant pour les experts débordés et l'orchestration. |
| **RAM** | 32 Go DDR4 (2 × 16 Go) à 2667 MHz | ~26–28 Go libres Med fermé ; ~10,9 Go encore libres avec Basalt Qwen 4 chargé. |
| **GPU 2 — RTX 5060 Ti 16 Go** | Blackwell `sm_120`, **PCIE2 (Gen 3 x8, ~7 Go/s)**, 0 écran | **Meilleure carte pour Qwen 4** : NVFP4 matériel + tuyau PCIe 2× plus large que la V100. |
| **GPU 0 — Tesla V100-SXM2 16 Go** | Volta `sm_70`, **PCIE4 (Gen 3 x4, ~3,5 Go/s)**, TCC, watercooling, ECC 0 | **Idéale pour la voix d'Élise (Kyutai FP16)** (+ éventuellement Gemma 4 12B). |
| **GPU 1 — RTX 3050 6 Go** | Ampere `sm_86`, chipset **PCIe 2.0 x1 (~400 Mo/s)**, écran actif | **Affichage + Whisper large-v3 uniquement** (inchangé). |
| **Stockage** | `N:` Force MP510 **NVMe** (modèles LLM + table n-gram Qwen 4)<br>`M:` WDC SATA (`M:\whisper`) | Le paquet `.basalt` de Qwen 4 **doit rester sur `N:` (NVMe)** pour la lecture de la table n-gram. |
| **Pilote / CUDA** | Pilote 581.80 (GeForce + Data Center), CUDA Toolkit 13.1 | Basalt `v0.7.3` utilise CUDA 13.1 nativement ; Kyutai sur V100 utilise un venv isolé **PyTorch `2.6.0+cu124`** (support natif `sm_70`). |

---

## 3. Ce qui a été mesuré à blanc le 12/12/2026 (ne pas refaire)

Tout a été installé et testé de manière 100 % isolée dans `N:\test-qwen4-lapilli\` (Med fermé, aucune modification sur Med ni sur `N:\PosteTravail\essai-voix`).

### 3.1 Duel réel Qwen4-35B-A3B (`Qwen4-35B-A3B-NVFP4.basalt`, 42,26 Go, révision `48ac2749`)

Mêmes 4 tests cliniques, contexte **32 768**, KV `int8`, `--vision dynamic`, `--vram-reserve-mib 700` :

| Mesure | Qwen3.8-27B actuel (V100, `llama.cpp`) | Qwen4-35B sur **V100 16 Go** (`Lapilli v0.13.0`) | **Qwen4-35B sur RTX 5060 Ti 16 Go (`Basalt v0.7.3`)** |
|---|---:|---:|---:|
| **Prose clinique FR (`enable_thinking=false`)** | 47–69 tok/s | 89,7 tok/s | **142,6 tok/s** *(TTFT 0,84 s)* |
| **JSON strict (`response_format: json_schema`)** | — | 77,7 tok/s (1,02 s) | **144,3 tok/s** *(0,64 s)* |
| **Raisonnement `low`** | ~47–69 tok/s | ~92 tok/s (5,50 s) | **150,4 tok/s** *(3,05 s)* |
| **Raisonnement `xhigh`** | ~47–69 tok/s | ~96 tok/s (6,74 s) | **147,6 tok/s** *(3,68 s)* |
| **Lecture dossier 4 584 tokens (Prefill)** | ~495 tok/s (~9 s) | 1 774 tok/s (2,58 s) | **3 043 tok/s** *(1,51 s !)* |
| **Écriture après dossier 4 584 tokens** | ~47–69 tok/s | 95,1 tok/s | **144,0 tok/s** |
| **VRAM utilisée** | 14,8 / 16,4 Go | 16,0 / 16,4 Go | **15,1 / 16,3 Go** |
| **RAM système restante libre (sur 32 Go)** | ~20 Go | 7,39 Go | **10,90 Go** *(+3,5 Go de marge)* |
| **Température / Conso en charge** | 55 °C / ~150 W | 37 °C / 54 W | **51 °C / 117 W** *(4,7 W au repos)* |
| **Compatibilité API Med (`LlamaCppProvider`)** | 4/4 | 4/4 | **4/4** ✅ |

**Points techniques vérifiés sur l'API de Basalt :**
- `chat_template_kwargs: { enable_thinking: false }` coupe la réflexion par requête (**sans redémarrer le serveur**).
- `response_format: { type: "json_schema", strict: true }` fonctionne nativement.
- `reasoning_effort: "low"` et `"xhigh"` passent sans erreur.
- `timings.predicted_ms` est renvoyé dans le même format que `llama-server` (`LlmThroughputMonitor` compatible sans changement).
- **Attention `/health` :** renvoie `"status": "ok"` dès le démarrage Python avec `"loaded": false, "loading": true` pendant les ~70–80 s de chargement à froid → Med devra tester **`"loaded": true`** avant d'annoncer le voyant vert.

### 3.2 Voix d'Élise — Kyutai TTS 1.6B sur la Tesla V100 16 Go

Testé avec la voix exacte d'Élise (`12080_11650_000047-0001`), venv isolé `PyTorch 2.6.0+cu124` + `moshi 0.2.13`, en lisant les poids existants de `N:\PosteTravail\essai-voix\hf` (hors ligne) :

| Mode | 1er son (TTFA) | Vitesse | VRAM V100 max | État |
|---|---:|---:|---:|---|
| **`FP16` (`dtype=torch.float16`)** — **retenu** | **0,784 s** *(vs ~0,85 s sur 5060 Ti)* | **1,41× temps réel** *(8,24 s en 5,84 s)* | **4,74 Go / 16,4 Go** | `NaN=False`, 29 °C, 48 W, **ECC 0**, validé à l'écoute ✅ |
| `BF16` *(émulé)* | 0,859 s | 1,24× temps réel | 5,08 Go / 16,4 Go | Plus lent, non retenu |

Fichier témoin : `N:\test-qwen4-lapilli\kyutai-v100\elise_v100_fp16.wav`.

---

## 4. Décisions arrêtées le 12/12/2026

| Sujet | Décision | Pourquoi |
|---|---|---|
| **Architecture cible (Choix 2)** | **5060 Ti** = Qwen4-35B-A3B (`Basalt v0.7.3`, texte + raisonnement + vision `--vision dynamic`)<br>**V100** = Voix d'Élise (`Kyutai TTS 1.6B FP16`, PyTorch `cu124`) *(+ Gemma 4 12B en option)*<br>**3050** = Écran + Whisper large-v3 | **143–150 tok/s**, **3 043 tok/s** en lecture, **+3,5 Go RAM libre** par rapport à Lapilli, vision sans bascule, et voix d'Élise jamais interrompue. |
| **Combiner 5060 Ti + V100 sur un seul modèle** | **Écarté** | Basalt = Blackwell `sm_120` seul (CUDA 13), Lapilli = Volta `sm_70` seul (CUDA 12). Un split `llama.cpp` serait 2× plus lent. |
| **Voix d'Élise** | **Kyutai 1.6B en `FP16` sur la V100** | Même voix exacte validée à l'écoute, plus réactive (0,78 s), 4,74 Go sur 16,4 Go. |
| **NInfer / UD-IQ3_XXS** | **Non retenus sur ce poste** | NInfer exige >20 Go en VRAM (32 Go) ; `UD-IQ3_XXS` (3 bits) est moins précis et 2× plus lent que Basalt NVFP4 sur la 5060 Ti. |
| **Bouton de secours / réversibilité** | **Obligatoire** | Aucun ancien modèle supprimé ni ancien moteur démonté avant **1 à 2 semaines d'usage réel concluant**. |

---

## 5. Que deviennent les modèles déjà présents sur Med ?

Inventaire actuel de `N:\llm` (40,8 Go) et `M:\whisper` (7,3 Go) :

| Modèle actuel | Taille | Sort prévu **après validation réelle** |
|---|---:|---|
| `Qwen3.8-27B-IQ4_XS.gguf` + `DFlash2` | 13,7 Go | **Remplacé** par Qwen4-35B-A3B (2–3× plus rapide) → **conservé en secours** jusqu'à validation complète, puis supprimable. |
| `Swift-1.5-Qwen3.8-27B-...gguf` | 11,3 Go | **Remplacé** par Qwen4-35B-A3B → supprimable après validation. |
| `Qwen3VL-8B-Instruct-Q8_0.gguf` + `mmproj` | 9,2 Go | **Remplacé** par la vision native de Qwen 4 (`--vision dynamic`) **sous réserve du test vision étape 0** → supprimable après validation. |
| `gemma4-12b-qat.gguf` + `mtp` + `mmproj` | 6,7 Go | **Point à trancher après l'étape 0** (voir §6 ci-dessous) : soit **tout passe sur Qwen 4** (plus simple, moins de RAM), soit **Gemma 4 reste sur la V100** (~7,6 Go à côté de Kyutai 4,7 Go = 12,3 / 16,4 Go) si on veut garder un 2e LLM indépendant pour Élise pendant une longue synthèse. |
| `M:\whisper\*` (Whisper large-v3 + ONNX) | 7,3 Go | **Conservé tel quel** sur la RTX 3050. |
| `N:\PosteTravail\essai-voix\hf` (Kyutai 1.6B) | — | **Conservé tel quel**, lu par le nouveau venv `cu124` en `FP16` sur la V100. |

> **Règle d'or :** on ne supprime **rien** dans `N:\llm` avant d'avoir passé **au moins une semaine complète de consultations** sans anomalie. Les ~34 à 41 Go seront récupérés à la toute fin (étape 6).

---

## 6. Point de design à trancher avant de coder : « Tout Qwen 4 » vs « Qwen 4 + Gemma sur V100 »

| | Option A — **Tout sur Qwen 4 (5060 Ti)** | Option B — **Qwen 4 (5060 Ti) + Gemma 4 (V100)** |
|---|---|---|
| **Simplicité** | **1 seul moteur LLM** (`Basalt`), zéro bascule, zéro aiguillage texte/vision | 2 moteurs LLM (`Basalt` sur 5060 Ti + `llama-server` CUDA 12 sur V100) |
| **RAM utilisée** | **~10,9 Go libres** (meilleure marge sur 32 Go DDR4) | ~9,5 Go libres (-1,3 Go pour `llama-server` Gemma `--no-mmap`) |
| **Élise pendant une synthèse Qwen 4** | Utiliser `--max-running 2` dans Basalt (traitement simultané en file partagée, coût ~0,5 Go KV) — **à tester** | Totalement indépendant (Élise sur V100, synthèse sur 5060 Ti) |
| **Personnalité d'Élise** | À écouter sur Qwen 4 (sans réflexion) — à valider à l'étape 0 | Identique à aujourd'hui (déjà réglée sur Gemma 4) |

**Recommandation :** valider d'abord **Option A** à l'étape 0 (qualité d'Élise + vision + courriers sur Qwen 4, et `--max-running 2`). Si tout passe haut la main, **Option A** divise la complexité par deux et libère ~41 Go sur `N:` ! Sinon, **Option B** garde Gemma sur la V100 comme filet.

---

## 7. Plan de migration détaillé (étape par étape, 100 % réversible)

### Étape 0 — Validations cliniques à blanc *(sans toucher à Med)*
Avant d'écrire la moindre ligne de code dans Med, lancer Basalt en interactif (`http://127.0.0.1:8896/`) et valider **4 points réels** :
1. **Vision réelle sur un formulaire scanné :** envoyer une vraie page A4 (tableau de cases cochées, comme le test des 8 antécédents) au format exact de `LlamaCppProvider.AnalyzeImageAsync` (`data:image/png;base64,...`, `enable_thinking=false`) → vérifier que les cases cochées sont lues **justes** (8/8) et mesurer le temps + VRAM pic. *(Si Qwen 4 échoue sur les cases cochées, on garde Qwen3-VL sur la V100.)*
2. **Qualité clinique française :** tester 3–4 vrais prompts (synthèse, courrier personnalisé, restitution) et comparer avec Qwen3.8-27B. *(Si le KLD 0,089 laisse une hésitation sur un terme rare, appliquer la mise à jour **GPTQ** de Basalt : KLD 0,070 à vitesse identique.)*
3. **Voix + style d'Élise sur Qwen 4** (avec `enable_thinking=false`) et test rapide de **`--max-running 2`** (deux requêtes en parallèle).
4. **Test de cohabitation RAM en réel :** laisser Basalt (5060 Ti) + Kyutai FP16 (V100) + Med (ouvert avec Chrome/Doctolib) tourner ensemble et vérifier que la RAM disponible reste confortablement **≥ 5–6 Go**.

### Étape 1 — Ranger proprement les moteurs sur `N:` *(sans casser l'existant)*
- Déplacer `N:\test-qwen4-lapilli\basalt\basalt-v0.7.3-windows-x64` → **`N:\basalt\`** (avec son propre `.venv` Python 3.13 propre).
- Déplacer `N:\test-qwen4-lapilli\Qwen4-35B-A3B-NVFP4.basalt` → **`N:\llm\Qwen4-35B-A3B-NVFP4.basalt`** (supprimer le cache temporaire `hf_cache` et les zips inutiles).
- Préparer **`N:\PosteTravail\essai-voix\venv-v100`** (PyTorch `2.6.0+cu124` + `moshi 0.2.13`) à côté du `venv` existant (sans le supprimer) et ajouter un argument optionnel `--fp16` dans `serveur_voix.py` (défaut `bf16` conservé si l'argument n'est pas passé).

### Étape 2 — Basculer Kyutai (voix d'Élise) sur la V100 dans Med
**Fichiers concernés :**
- `MedCompanion/Models/AppSettings.cs` : ajouter `VoixKyutaiGpuUuid` (par défaut vide = comportement actuel sur 5060 Ti) et `VoixKyutaiSurV100` (ou utiliser `LlamaCppV100GpuUuid` + `venv-v100` + `--fp16`).
- `MedCompanion/Services/Voice/KyutaiVoixServeur.cs` :
  - si configuré sur la V100 : lancer `venv-v100\Scripts\python.exe` avec `--fp16`, `CUDA_DEVICE_ORDER=PCI_BUS_ID` et `CUDA_VISIBLE_DEVICES=<V100_UUID>` ;
  - ne plus imposer `PeutCohabiter(ProfilCartePrincipale)` ni arrêter la voix dans `AvantChargement` puisque la voix vit sur une autre carte.
- **Validation :** ouvrir Med, faire parler Élise → vérifier dans `nvidia-smi` que Kyutai tourne sur la **V100** (4,7 Go, 29 °C, ECC 0) et que la **5060 Ti** reste à 0 Mo pour la voix.

### Étape 3 — Ajouter le support moteur `Basalt` dans Med (avec bouton de secours)
**Principe de sécurité :** un interrupteur dans `appsettings.json` (`BasaltActif: false` par défaut = **bouton de secours instantané** qui ramène Med à 100 % sur `llama.cpp`).

**Fichiers concernés :**
- `MedCompanion/Models/AppSettings.cs` :
  - `BasaltActif` (`bool`, faux par défaut),
  - `BasaltExePath` (`N:\basalt\bin\basalt.exe`),
  - `BasaltModelPath` (`N:\llm\Qwen4-35B-A3B-NVFP4.basalt`),
  - `BasaltPort` (`8899`, ou `8896`),
  - `BasaltContexte` (`32768`),
  - `BasaltMaxRunning` (`2` si Option A, `1` si Option B).
- `MedCompanion/Services/LLM/LlamaCppServeur.cs` *(ou classe dédiée `BasaltServeur.cs` implémentant la même interface)* :
  - lancer `basalt.exe serve <model> --gpu 0 --port <port> --kv int8 --max-context <ctx> --max-running <n> --vram-reserve-mib 700 --vision dynamic`, avec `CUDA_DEVICE_ORDER=PCI_BUS_ID`, `CUDA_VISIBLE_DEVICES=<5060Ti_UUID>` et `PATH` incluant CUDA 13.1 ;
  - **point clé `/health` :** attendre `"loaded": true` (et pas seulement HTTP 200) pendant le chargement (~70–80 s à froid) ;
  - arrêt propre du process arbre (`basalt.exe` + son enfant Python `server.py`) à la fermeture de Med et nettoyage des orphelins au démarrage.
- `MedCompanion/Services/LLM/LlamaCppServerManager.cs` :
  - quand `BasaltActif == true` : `Principal` (5060 Ti) porte **Qwen4-35B-A3B** (texte **et** vision sur la même URL, **sans jamais redémarrer ni décharger** pour une image : `forVision` appelle simplement le serveur déjà prêt !) ;
  - plus de minuterie de retour de Gemma après une image (`DelaiRetourTexte` inutile en Option A) ;
  - si Option B retenue : la V100 porte Gemma 4 12B QAT (`llama-server` CUDA 12.4) à côté de Kyutai FP16 ; si Option A : aucun `llama-server` lancé sur la V100.
- `MedCompanion/Services/LLM/LlamaCppProvider.cs` :
  - quasi inchangé (déjà testé **4/4** : `enable_thinking: false`, `json_schema`, `reasoning_effort: low/xhigh`, `timings`, streaming) ;
  - **vérifier un détail :** en mode Basalt, changer `ReasoningEnabled` (`off` ↔ `on`) n'impose **plus** de redémarrer le serveur (tout passe par `chat_template_kwargs` / `reasoning_effort` par requête).
- `MedCompanion/Views/Pilotage/LlamaServerControl.Serveurs.cs` & pastilles bandeau (`MainWindow.Cartes.cs`) :
  - afficher `Qwen4-35B-A3B (Basalt)` sur la pastille 5060 Ti et `Kyutai FP16` (+ Gemma si Option B) sur la pastille V100, avec températures et état.

### Étape 4 — Validation complète en conditions réelles
- Compiler (`dotnet build`) et lancer Med avec `BasaltActif: true`.
- Vérifier chaque flux critique :
  1. Ouverture de Med : Qwen 4 prêt sur 5060 Ti, Kyutai prêt sur V100, Whisper prêt sur 3050.
  2. Dictée Whisper + extraction JSON structurée.
  3. Synthèse / restitution longue + courrier personnalisé (vérifier vitesse ~140–150 tok/s et qualité médicale).
  4. Scan d'un formulaire (lecture vision **instantanée sans bascule ni rechargement**).
  5. Conversation avec Élise (voix sur V100, latence < 1 s).
  6. Surveillance RAM sur une demi-journée complète (vérifier absence de swap) + ECC V100 = 0.
  7. Test du **bouton de secours** (`BasaltActif: false`) : retour immédiat à l'ancien fonctionnement.

### Étape 5 — Ménage final *(uniquement après 1–2 semaines sans souci)*
- Supprimer les anciens GGUF devenus inutiles dans `N:\llm\` (jusqu'à **~34 à 41 Go récupérés** sur le NVMe).
- Supprimer `N:\test-qwen4-lapilli\` et `N:\PosteTravail\essai-voix\venv` (ancien venv `cu128`).

---

## 8. Bonus — Impact sur [PLAN_SERVEUR_IA_MAISON.md](PLAN_SERVEUR_IA_MAISON.md)

Les mesures d'aujourd'hui apportent un enseignement majeur pour la future station AM5 (7800X3D + 64 Go DDR5-6000) :
- Une **RTX 5060 Ti 16 Go neuve (~450–500 €)** bridée ici en PCIe 3.0 x8 + DDR4-2667 atteint déjà **143–150 tok/s** et **3 043 tok/s en lecture** sous Basalt, à **4,7 W au repos**, en silence, avec `bf16` natif pour Kyutai.
- Une **V100 32 Go (~1 130 € livrée)** reste pertinente à la maison uniquement si l'objectif est **NInfer (`ninfer-volta`, 190–250+ tok/s sous Linux)** ou une forte concurrence simultanée (`-np 3`) 100 % en VRAM.
- Dans tous les cas, le même fichier `Qwen4-35B-A3B-NVFP4.basalt` (ou sa variante GPTQ) fonctionne sous **Basalt** (Blackwell) comme sous **Lapilli** (V100).

---

## 9. Prochaine action immédiate (Étape 0)

Avant de coder quoi que ce soit dans Med :
1. Tester la **vision de Qwen 4 sur un vrai formulaire scanné à cases cochées**,
2. Tester **3–4 vrais courriers/synthèses** + le style d'Élise sur Qwen 4,
3. Vérifier la **marge RAM** avec Basalt + Kyutai FP16 + Med ouverts ensemble.

