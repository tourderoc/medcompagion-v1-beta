# Perspectives — Évolution de la dictée et de l'écoute permanente (remplaçants de Whisper)

> **Date :** 12 décembre 2026  
> **Statut :** note de veille et de réflexion (aucune modification prévue à court terme).  
> **Docs liés :** [SETUP_WHISPER_GPU.md](SETUP_WHISPER_GPU.md), [PLAN_AUDIO_QUALITY.md](PLAN_AUDIO_QUALITY.md), [PLAN_QWEN4_BASALT_MED.md](PLAN_QWEN4_BASALT_MED.md)

---

## 1. Constat actuel (12/12/2026)

- **Configuration en place :** `ggml-large-v3-french.bin` (2,88 Go) sur la **RTX 3050 6 Go** (affichage + Whisper + VAD/turn ONNX, ~3,9 / 6,1 Go VRAM).
- **Limite constatée :** Whisper `large-v3-french` est bon mais pas fiable à 100 % sur le français parlé rapide et le vocabulaire pédopsychiatrique (faux mots phonétiques, hallucinations occasionnelles sur les silences).
- **État de la gamme Whisper :** OpenAI n'a pas publié de « Whisper v4 » ni de modèle plus grand que `large-v3` (1,55 B). La progression 2025–2026 vient des **modèles ASR adossés à un LLM** qui comprennent le sens de la phrase en temps réel pendant l'écoute.

---

## 2. Les 4 meilleurs successeurs open-source pour le français parlé (veille déc. 2026)

| Modèle | Architecture & Licence | VRAM locale | Points forts / limites pour Med |
|---|---|---:|---|
| **1. Mistral `Voxtral-Mini-4B-Realtime-2602`** *(et Voxtral Transcribe 2)* | Encodeur audio causal + **LLM Mistral 3,4B** · Apache 2.0 | **~3,5–5 Go** en GGUF Q4–Q8 (`llama.cpp`)<br>~9–12 Go en FP16 | **Meilleur candidat pour le français parlé.** Bat Whisper `large-v3` sur le français, streaming natif (< 500 ms), comprend la grammaire/contexte grâce au cœur Mistral, et **tourne déjà dans `llama.cpp` sous Windows** (`ggml-org/Voxtral-Mini-4B-Realtime-2602-GGUF`). Sa variante batch gère le *context biasing* (jusqu'à 100 termes médicaux). |
| **2. Alibaba `Qwen3-ASR-1.7B`** | Encodeur audio (~300M) + **Qwen3 1,4B** · Apache 2.0 | **~4–6 Go** (FP16)<br>~2–3 Go (INT8) | **Très robuste sur le bruit, les accents et les longs silences** (très peu d'hallucinations en boucle). Bat Whisper `large-v3` en français. Intégration Windows un peu moins plug-and-play (serveur Python/PyTorch). |
| **3. `Kyutai STT` (`kyutai/stt-1b-en_fr`)** *(même labo que la voix d'Élise)* | 1B, codec Mimi + Delayed Streams Modeling | **~4–6 Go** | **Natif bilingue français/anglais en streaming pur**, latence minimale — conçu pour l'écoute continue d'un assistant vocal (idéal pour le futur **Interne**). |
| **4. NVIDIA `Parakeet-TDT-0.6B-v3`** | 0,6B TDT · Open | **~1,5–2 Go** | **Vitesse extrême** (50–100× temps réel), WER proche de Whisper `large-v3` en français courant, mais **sans biais de vocabulaire médical** (moins fiable sur les sigles cliniques rares sans post-correction LLM). |

---

## 3. Le levier logiciel gratuit à ne pas oublier (0 €)

Avant tout achat matériel, deux leviers logiciels peuvent déjà réduire fortement les erreurs médicales :
1. **Prompt initial / lexique médical** injecté dans l'ASR (*WISC-V, Conners-3, Vanderbilt, CMPP, MDPH, PPS, PAI, PAP, TDAH, TSA, méthylphénidate, Ritaline, Quasym, Medikinet…*).
2. **Micro-passe de post-correction sur Qwen4-35B (5060 Ti à 150 t/s) :** nettoyer uniquement les fautes phonétiques/sigles médicaux de la transcription brute prend **~0,3 s** et ne touche ni à la V100 ni à la 3050.

---

## 4. Remplacer la RTX 3050 6 Go par une RTX 3060 12 Go (~180–220 € occasion) : quand ça vaut le coup ?

- **Pas indispensable pour tester les nouveaux modèles ASR :** `Voxtral-Mini-4B-Realtime` (GGUF Q4/Q6), `Qwen3-ASR-1.7B` et `Kyutai STT 1B` **tiennent déjà dans la RTX 3050 6 Go** pour un comparatif à l'aveugle sur de vrais enregistrements.
- **Devient très pertinent pour le futur « Interne en écoute permanente » avec diarisation** (distinguer qui parle : **médecin / parent / enfant**) :
  - `Voxtral-Mini-4B-Realtime` haute précision (`Q8_0` / `FP16`, ~5–8 Go) + **diarisation (ex. Pyannote, ~1–2 Go)** + VAD + affichage Windows = **~8–10 Go de VRAM** → trop serré sur 6 Go, confortable sur **12 Go**.
- **Compatibilité matérielle sur le poste du cabinet (`ASRock AB350 Pro4` + alim 1200 W Gold) :**
  - Le lien **PCIe 2.0 x1 (~400 Mo/s)** de la rallonge ne bride **pas** l'audio (un flux micro 16 kHz = ~32 Ko/s) ni l'affichage bureautique.
  - Contrairement à la 3050 (70 W via le slot), une **RTX 3060 12 Go (170 W TDP)** exige **1 câble PCIe 8 broches** directement depuis l'alimentation 1200 W (disponible), et il faudra vérifier l'encombrement dans le châssis ouvert.

---

## 5. Feuille de route quand le sujet sera ouvert

1. **Test à l'aveugle sur la RTX 3050 6 Go (0 €) :** comparer sur 3 vrais enregistrements anonymisés (dictée médecin + dialogue parent/enfant) :
   - `whisper-large-v3-french` actuel,
   - `Voxtral-Mini-4B-Realtime` (GGUF via `llama.cpp`),
   - `Qwen3-ASR-1.7B` ou `Kyutai STT 1B`.
2. **Mesurer l'apport d'une micro-passe de correction lexicale** par Qwen 4 (~0,3 s).
3. **Si ajout de la diarisation en continu pour l'Interne :** envisager le passage de la 3e carte en **RTX 3060 12 Go**.

