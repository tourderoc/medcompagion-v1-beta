# Plan — Med, le confrère expert (DeepSeek Harness)

> **Date** : 22 décembre 2026  
> **Objectif** : activer l'onglet **`Med`** déjà présent dans le panneau central de [ConsultationModeControl.xaml](MedCompanion/Views/Consultation/ConsultationModeControl.xaml) (`Med | Élise | Sam | Actions`) comme un véritable **confrère / expert** propulsé par **DeepSeek Harness (`dsh`)**, avec **0 Go de VRAM supplémentaire**.

---

## 1. Rôle des 3 personnages dans MedCompanion

| Personnage | Rôle | Moteur principal |
|---|---|---|
| **Élise** | Secrétariat / régie (agenda, absences, ouverture 8 h 20, fermeture du soir, mode Vacances, mode Station IA) | Règles déterministes + V100 |
| **Sam** | Interne silencieux (écoute Whisper Jabra, notes par tronçons, anticipations, brouillon de suivi) | Whisper (3050) + Gemma 4 (V100 `:8898`) + Qwen 4 en fin de séance |
| **Med** *(ce plan)* | **Confrère / expert senior** : avis cliniques approfondis, pharmacologie, maladies rares, recommandations, veille bibliographique à la demande | **DeepSeek Harness (`dsh`)** branché sur **Qwen 4 (5060 Ti `:8899`)** (+ option **Gemma 4 V100 `:8898`**) |

---

## 2. Architecture retenue (V1 : simple, fiable, zéro VRAM en plus)

```text
Onglet « Med » (MedCompanion WPF)
   └── WebView2 embarqué (déjà installé : v1.0.3595.46)
          └── http://127.0.0.1:3080/?token=...   (processus dsh web local)
                 ├── LLM principal : Qwen4-35B-A3B  → http://127.0.0.1:8899/v1  (Basalt déjà lancé)
                 ├── LLM rapide    : Gemma 4 12B    → http://127.0.0.1:8898/v1  (V100 déjà lancé)
                 └── Outil web     : DuckDuckGo MCP (uniquement sur demande explicite)
```

### Pourquoi `WebView2` + `dsh web` en V1 ?
- **`Microsoft.Web.WebView2`** est déjà référencé dans [MedCompanion.csproj](MedCompanion/MedCompanion.csproj).
- On récupère immédiatement toute la puissance de **`dsh`** : streaming, sélecteur de niveau de réflexion (`off / low / medium / high`), sélecteur de modèle (`5060 Ti` / `V100`), outils web DuckDuckGo, traçabilité des sources et historique des sessions.
- **`dsh` ne charge aucun 2ᵉ modèle sur le GPU** : il envoie simplement ses requêtes HTTP au même serveur **Basalt** (`127.0.0.1:8899/v1`) que MedCompanion.

---

## 3. Règles d'or : confidentialité & recherche web

1. **100 % local par défaut** : pour la majorité des échanges, **Med** répond uniquement via **Qwen 4** en local, sans aucune requête réseau.
2. **Recherche web uniquement à la demande explicite** : ex. *« cherche sur le net… », « vérifie la reco HAS / le RCP ANSM… »*.
3. **Aucune donnée patient identifiante** :
   - L'onglet **`Med`** est un espace **transversal / confrère** : il **n'injecte pas automatiquement** le dossier patient ouvert.
   - Les recherches web portent uniquement sur des questions médicales générales (*médicament, interaction, posologie, maladie rare, recommandation*).

---

## 4. Partage de la RTX 5060 Ti (`--max-running 1`)

- Pendant une consultation, **Sam** sollicite surtout la **V100 (`:8898`)** → la **5060 Ti (`:8899`)** est donc libre pour **Med**.
- Seul croisement possible : en fin de séance (rédaction note de suivi) ou pendant un courrier / MDPH. Dans ce cas, Basalt met simplement la seconde requête en file d'attente quelques secondes.
- Si besoin de rapidité simultanée, **Med** peut être basculé sur **Gemma 4 (V100)** directement depuis son sélecteur de modèle.
- **Point d'attention contexte jour vs soir** :
  - En journée, **Basalt** tourne en **64K** (`65536`) — en mode **Station IA** le soir, il tourne en **128K** (`131072`).
  - `cordis.patch.yml` fonctionne dans les deux cas (on garde une marge de compaction propre).

---

## 5. Cycle de vie jour / soir / vacances (zéro conflit de port `3080`)

| Situation | Où écoute `dsh web` ? | Qui le gère ? |
|---|---|---|
| **Cabinet (journée)** | `127.0.0.1:3080` *(local uniquement, démarré au 1er clic sur l'onglet `Med`)* | Nouveau service `Services/Med/MedAgentService.cs` |
| **Soir / Vacances (Station IA)** | `100.74.149.34:3080` *(réseau privé Tailscale)* | `N:\StationIA\Activer-StationIA.ps1` *(arrête d'abord tout `dsh` local pour libérer le port `3080`)* |
| **Fermeture de MedCompanion** | Arrêt propre du `dsh web` local lancé par Med | `MainWindow` (ou `MedAgentService.Dispose()`) |

---

## 6. Plan d'implémentation (4 étapes courtes)

### Étape 1 — Service de pilotage `Services/Med/MedAgentService.cs`
- Démarre `node.exe` (`N:\StationIA\dsh\node_modules\@deepseek-ai\dsh\lib\bin.js web --host 127.0.0.1 --port 3080 --no-open`) à la demande (démarrage paresseux au 1er clic sur `Med`).
- Capture automatiquement l'URL `http://127.0.0.1:3080/?token=...` (polling jusqu'à 45 s).
- Réutilise l'instance si elle tourne déjà ; la coupe proprement à la fermeture de MedCompanion.
- Expose l'état (`Arrete`, `Demarrage`, `Pret`, `Erreur`) pour un bandeau discret dans l'onglet `Med`.

### Étape 2 — Consigne système confrère (`dsh`)
- Ajouter une consigne claire au profil `dsh` (`N:\StationIA\dsh\.dsh\`) :
  - Posture : confrère pédopsychiatre / pharmacologue clinique rigoureux, concis, structuré, transparent sur les incertitudes.
  - **Local par défaut** ; **n'appeler l'outil `duckduckgo` que si le médecin le demande explicitement**.
  - Ne jamais inclure de nom, prénom ou donnée personnelle dans une requête web.

### Étape 3 — Activation de l'onglet `Med` dans `ConsultationModeControl.xaml` / `.xaml.cs`
- Activer `TabMedBtn` (`IsEnabled="True"`, `Opacity="1"`, `Click="TabMedBtn_Click"`).
- Ajouter un panneau `MedExpertPanel` contenant :
  - Un fin bandeau d'état (statut, bouton **↻ Recharger**, bouton **↗ Ouvrir dans le navigateur**).
  - Le contrôle **`WebView2`** qui charge l'URL locale `?token=...`.
  - Un message de chargement propre pendant les ~10–15 s du 1er démarrage de `dsh`.

### Étape 4 — Sécurité de transition vers Station IA (`Activer-StationIA.ps1`)
- Vérifier que `Activer-StationIA.ps1` arrête aussi tout `dsh web` local résiduel avant de lancer l'instance Tailscale `100.74.149.34:3080` (évite tout `EADDRINUSE`).
- Build Release + test réel en journée sur un cas pharmacologique / maladie rare (local puis recherche web explicite).

---

## 7. Évolutions possibles (V2, plus tard)
- **Bouton « Escalader à Med »** depuis **Sam** (quand Sam repère une question complexe, il propose d'ouvrir Med avec la question clinique anonymisée pré-rédigée).
- **Bouton « Copier vers la note »** si un jour on passe en chat natif WPF.
- **Indicateur visuel *Web ON/OFF*** directement dans le bandeau de l'onglet `Med`.
