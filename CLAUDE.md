# CLAUDE.md

## Project Overview

**MedCompanion** - WPF desktop app for psychiatrists (patient records, notes, prescriptions, certificates, AI-generated documents).

**Tech Stack:** .NET 8.0 WPF, C#, OpenAI/Ollama, QuestPDF/PDFsharp/PdfPig, DocumentFormat.OpenXml

## Build Commands

```bash
dotnet build medcompagnio2.sln                    # Build solution
dotnet run --project MedCompanion/MedCompanion.csproj  # Run app
```

## Architecture

```
MedCompanion/
├── Commands/       # RelayCommand
├── Dialogs/        # Modal windows
├── Models/         # Data models
├── Services/       # Business logic + Services/LLM/
├── ViewModels/     # MVVM ViewModels
├── Views/          # UserControls (7 sections refactored)
└── MainWindow*.cs  # Partial classes
```

### MainWindow Partial Classes
- `MainWindow.xaml.cs`: Core init, services (~1500 lines)
- `MainWindow.Documents.cs`: MCC/Templates analysis (~240 lines)
- `MainWindow.Patient.cs`: Patient loading, chat (~1090 lines)
- `MainWindow.LLM.cs`: LLM switching

### Key Services
- **LLM**: `ILLMService`, `LLMServiceFactory`, `OpenAILLMProvider`, `OllamaLLMProvider`
- **Data**: `PathService`, `PatientIndexService`, `StorageService`
- **MCC**: `MCCMatchingService`, `MCCLibraryService`, `PromptReformulationService`

### Patient Data Structure
```
Documents/MedCompanion/patients/LASTNAME_Firstname/
├── info_patient/patient.json
└── 2025/  (notes/, chat/, ordonnances/, attestations/, courriers/, documents/)
```

## Refactored UserControls (Nov 2025)

| Control | Location | Features |
|---------|----------|----------|
| PatientListControl | Views/Patients/ | List, search, delete |
| NotesControl | Views/Notes/ | Notes + Synthèse |
| OrdonnancesControl | Views/Ordonnances/ | Prescriptions + Renewal |
| AttestationsControl | Views/Attestations/ | Certificates |
| FormulairesControl | Views/Formulaires/ | MDPH/PAI forms |
| DocumentsControl | Views/Documents/ | Import, synthesis |
| CourriersControl | Views/Courriers/ | Letters, MCC matching |

**Pattern for all UserControls:**
```csharp
// Initialize
ControlPanel.Initialize(service1, service2, ...);
ControlPanel.StatusChanged += (s, msg) => StatusTextBlock.Text = msg;

// Load patient
ControlPanel.SetCurrentPatient(_selectedPatient);
```

## Key Patterns

### Tuple Return Pattern
```csharp
var (success, result, error) = await service.MethodAsync();
if (!success) { MessageBox.Show(error); return; }
```

### MCC Scoring (max 210 pts)
- DocType: 50pts | Keywords: 40pts | Audience: 30pts | Age: 20pts
- Tone: 15pts | Ratings: 30pts | Usage: 15pts | Validated: 10pts
- Threshold: 70 pts minimum

## Code Health: 9/10

- ✅ 0 errors, ~230 warnings (nullable)
- ✅ 7 UserControls refactored
- ✅ All legacy `#if false` blocks deleted (~1400 lines)
- ✅ Clean architecture with event-driven communication

## Recent Commits (Nov 2025)

- `7a6650d` - Supprimer blocs #if false legacy (~1400 lignes)
- `bb3ca08` - Intégrer CourriersControl dans MainWindow
- `cd6697b` - DocumentsControl refactoring

## Notes for AI Assistants

1. **Partial classes**: Patient→MainWindow.Patient.cs, LLM→MainWindow.LLM.cs
2. **Encoding**: Always UTF-8 for French characters
3. **Paths**: Use `PathService`, never hardcode
4. **Services**: Tuple return pattern `(bool, T, string?)`
5. **MVVM**: ViewModels with INotifyPropertyChanged
6. **Events**: UserControls use `StatusChanged` event
7. **Docs**: Check INTEGRATION_*.md, BUGFIX_*.md for details

## Documents Liés

- [REPRISE_19_09.md](REPRISE_19_09.md) — Les mesures moteur à ne pas refaire. Son §1.1 (infographies) est remplacé par le plan ci-dessous, son §2 est périmé : le travail du 18/09 est committé (`b535f1b`).
- [PLAN_BIBLIOTHEQUE_INFOGRAPHIES.md](PLAN_BIBLIOTHEQUE_INFOGRAPHIES.md) — **Bibliothèque d'infographies.** Étape 1 faite et en service depuis le 22/09/2026 (`15ccfd3`) : Bureau → Infographies pour importer (PDF/PNG), classer, faire pré-remplir par Med et valider ; carte « Infographies » en consultation pour imprimer, remise notée dans le dossier patient. **Étape 2 (génération par Qwen-Image) écartée le 24/09 : on garde NotebookLM** — raisons dans le plan.
- **Depuis le 21/09/2026, le projet vit sur le NVMe : `N:\PosteTravail\Desktop\MedCompagion V1 béta`** (Corsair MP510 sur adaptateur PCIe x1). `Desktop` et `Documents` ont été déplacés de `D:\PosteTravail\` ; les originaux restent sur D: jusqu'à validation par le médecin. Le SSD C: a été allégé les 21-22/09 (fichier d'échange réduit, cache NuGet sur N:) : ~36 Go libres.

- [PLAN_AGENDA_ET_PASSERELLE_DOCTOLIB.md](PLAN_AGENDA_ET_PASSERELLE_DOCTOLIB.md) — **Agenda de secours dans Med + passerelle GDT vers Doctolib.** Ouvert le 24/09/2026, rien de codé. Ce qui a été vérifié (export CSV, colonnes patients, champs GDT, voies écartées) et l'ordre des trois chantiers.
- [PLAN_JOURNEE_COMPAGNON.md](PLAN_JOURNEE_COMPAGNON.md) — **Med compagnon de la journée** (collègue / secrétaire / interne). Ouvert le 12/10/2026, compacté le 24/10. Socle fait (fil de la journée + registre des passages, `Services/Journee/`). Rôle par rôle : **Élise la secrétaire** en cours (poste de Med sur llama.cpp, dictée par le Whisper interne, voix Kyutai TTS en flux sur la 5060 Ti ; personnalité et faits du jour faits ; le 24/10, micro du poste fiabilisé, fin de phrase à l'oreille (Silero + Smart Turn), réveil par « Élise » (openWakeWord + contre-vérification Whisper) en essai jusqu'au ~31/10 ; restent accueil du matin, bandeau de la journée, récapitulatif du soir, capture Doctolib auto, réveil du PC), puis le collègue, puis l'interne.
- [PLAN_CARTE_PATIENT.md](PLAN_CARTE_PATIENT.md) — **Carte du patient** (vue d'un coup d'œil, bouton du bandeau patient, à la place du dossier bleu). Maquette validée le 14/10/2026 ; étapes 1 (carte sans IA, `Services/Carte/`) et 2 (complétion depuis les notes, validée par le médecin, `info_patient/carte.json`) faites et validées le même jour. Ordre des sources : admin, puis 1ère consultation, puis notes. Étapes 3 (plein écran en étoile, F3) et 4 (points ouverts par règles) faites le 14/10/2026 : la carte est terminée, à valider à l'usage.
- [PLAN_COURRIERS_CONSULTATION.md](PLAN_COURRIERS_CONSULTATION.md) — **Courriers en mode Consultation** (bouton du panneau Med → fenêtre saisie à gauche / page à droite). Ouvert le 26/10/2026 ; étapes 1 (courriers types, textes dans `Documents/MedCompanion/courriers_types/`), 2 (contexte : dossier V2 condensé sans IA ou carte + notes) et 3 (courrier personnalisé sur Qwen, retouche, dictée) codées le même jour ; intercalaire Courriers dans l'onglet DOCS. Étape 4 (note 1-5 étoiles, brouillon de Med gardé dans `*.md.apprentissage.json`, quota 15 par destinataire, compteur « à noter ») codée aussi. Étape 5 (mémoire courrier par destinataire, `Documents/MedCompanion/memoire_courriers/`, apprise le soir par Qwen quand l'agenda dit les consultations finies, anti-veille) codée le même jour : les 5 étapes sont faites, tout est à essayer à l'usage. Mode Console et MCC inchangés. Courriers types (ECG en tête) par Gemma, courriers personnalisés par Qwen en un seul appel, faits d'identité posés par le programme (âge/classe jamais par l'IA), dossier V2 condensé ou carte selon le patient, banque = courriers notés → mémoire courrier mise à jour le soir. Code dans `Services/Courriers/`, 5 étapes.
- **Documents illisibles à l'import (27/10/2026)** : en mode Consultation (Importer et Scanner), un PDF scanné, une photo ou une feuille manuscrite n'est plus un échec. Une fenêtre propose soit la **lecture par vision** (`Services/Documents/LectureVisionDocument.cs`, le modèle réglé pour la vision, Qwen3-VL 8B, page par page, 8 pages au plus, lecture partielle gardée, résumé marqué « lu par vision, à vérifier »), soit le **rangement sans lecture** dans la catégorie choisie (sans synthèse). Mesuré sur un scan de 4 pages : 2 min 34, dont 1 min 35 de chargement du modèle. Le mode Console garde l'ancien comportement.
- [VISION_V3.md](VISION_V3.md) — Vision écosystème Parent'aile + MedCompanion (V0 en cours)
- [VISION_V2.md](VISION_V2.md) — Vision MedCompanion V2 (Focus Med, Mémoire, Mode Consultation)
- [PLAN_MODE_CONSULTATION_V0A.md](PLAN_MODE_CONSULTATION_V0A.md) — Plan détaillé Mode Consultation V0a
- [PLAN_RESTITUTION_V2_RESTE_A_FAIRE.md](PLAN_RESTITUTION_V2_RESTE_A_FAIRE.md) — **Dossier de Restitution V2** : refonte blocs 1→32 terminée le 11/09/2026, principes acquis à ne pas défaire. Annexe contacts (bloc 33) le 16/09. **Service qualité ouvert le 17/09 (§6) : phase 1 mise en page + repagination dans le navigateur, 0 débordement sur 175 pages ; phases 2 (contradictions) et 3 (linguistique) à faire.** Restent 3 chantiers de fond, patch v2 de la Synthèse Globale en tête.
- [PLAN_CARTOGRAPHIE_ENFANT_V2.md](PLAN_CARTOGRAPHIE_ENFANT_V2.md) — **Reconstruction Cartographie de l'enfant** (grille unique + items par tranche d'âge, feuille parents en salle d'attente). Construit à côté du bloc Évaluation, sans y toucher.
- [PLAN_IMPRESSION_SANS_LIBREOFFICE.md](PLAN_IMPRESSION_SANS_LIBREOFFICE.md) — **Impression sans LibreOffice** : gabarit HTML A4 → Edge caché → PDF → PDFium. Rendu identique au docx. Plan validé 07/09/2026, chantier non démarré.
- [PLAN_MOTEUR_LLM_LOCAL.md](PLAN_MOTEUR_LLM_LOCAL.md) — **Moteur LLM local** : Med 100 % llama.cpp (Ollama à retirer), 3050 = Whisper / 5060 Ti = LLM, Qwen + Gemma QAT MTP, modèles sur partition SSD dédiée, voyant fidèle sans warm-up, switch optimisé. Plan en 8 étapes ouvert le 14/09/2026 ; étapes 1 à 4 faites (modèles sur `M:\llm` et `M:\whisper`, réglages `LlamaCppModelsDir` / `WhisperModelsDir`, sans repli ; plus aucun déchargement croisé LLM/Whisper, carte Whisper par `WhisperGpuUuid`) et 6 (warm-up supprimé, état publié par `LlamaCppServerManager.EtatChange`, voyant fidèle, veille 2 h). Étape 7 (switch) validée le 15/09 : bascules 4,6-5,5 s ; restent l'étape 5 (mesure RAM, garde-fou de la pré-lecture) et 8 (retrait d'Ollama). **Tesla V100 16 Go achetée le 24/10, livrée le 7-8/11 : Qwen en permanence sur une 3e carte (§7, en tête) ; pilote R580 obligatoire, llama.cpp CUDA 12.x séparé, Med à deux serveurs.**
- [PLAN_MED_DEUX_SERVEURS.md](PLAN_MED_DEUX_SERVEURS.md) — **Med à deux serveurs** (étape 4 du §7 ci-dessus) : Gemma + voix sur la 5060 Ti, Qwen 27B en permanence sur la V100 (contexte 24 576), vision Qwen3-VL en bascule sur la 5060 Ti. Ouvert le 02/11/2026 ; étapes 0 à 5 codées et **activées le 03/11/2026** (pastilles température NVML dans le bandeau, `LlamaCppServeur` = un serveur par carte, `LlamaCppServerManager` = aiguilleur, retour auto de Gemma après une image, voix gardée pendant la vision, repli d'Élise sur Qwen libre, une ligne par serveur dans Pilotage). Bouton de secours : `LlamaCppDeuxServeurs: false` puis redémarrer Med. Reste la vérification à l'usage.
- [PLAN_SERVEUR_IA_MAISON.md](PLAN_SERVEUR_IA_MAISON.md) — **Serveur IA à la maison** (plateforme AM5, Ryzen 7 7800X3D, à la place du mini PC de la cuisine) : Qwen4-35B-A3B avec vision et MTP, V100 32 Go envisagée, Strata-V100 avec llama.cpp en secours. Med du cabinet l'appellerait par Tailscale, en confort seulement : le local reste le socle. Ouvert le 11/12/2026, rien d'acheté sauf le processeur et la carte mère, rien de codé. Le poste du cabinet ne change pas.
- [PLAN_MED_100_LOCAL.md](PLAN_MED_100_LOCAL.md) — **Med 100 % local** : retrait d'Ollama, d'OpenAI et de l'anonymisation, en 8 étapes (0 à 7). Ouvert le 15/09/2026 ; étape 0 faite (structuration des notes sur Gemma 4 QAT via llama.cpp). Inventaire des appels directs à Ollama, ordre imposé (cloud avant anonymisation), piège du réglage `OllamaModel`.
- [SETUP_WHISPER_GPU.md](SETUP_WHISPER_GPU.md) — **Guide installation Whisper GPU + 7 pièges résolus** (à lire avant install nouveau poste)
