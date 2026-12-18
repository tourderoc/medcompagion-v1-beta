# Plan — Sam, l'interne silencieux de MedCompanion

> **Date d'ouverture :** 17 décembre 2026  
> **Statut :** **V1 complète codée et compilée le 17/12/2026 (`0 erreur, 0 avertissement`)** — essais terrain démarrés sur le micro **Amazon USB** en attendant le comparatif chiffré avec le **Jabra Speak2 40** (dimanche 20/12).  
> **Docs liés :** [PLAN_JOURNEE_COMPAGNON.md](PLAN_JOURNEE_COMPAGNON.md), [PLAN_QWEN4_BASALT_MED.md](PLAN_QWEN4_BASALT_MED.md), [PLAN_EVOLUTION_DICTEE_ASR.md](PLAN_EVOLUTION_DICTEE_ASR.md), [PLAN_CARTE_PATIENT.md](PLAN_CARTE_PATIENT.md), [PLAN_COURRIERS_CONSULTATION.md](PLAN_COURRIERS_CONSULTATION.md)

---

## 1. L'idée en une phrase

Donner à Med son **troisième rôle** — **Sam, l'interne silencieux** — qui écoute discrètement les consultations en continu (sans jamais parler ni interrompre), prend des notes structurées pour compléter la séance, **anticipe les documents demandés à l'oral** (attestation de présence, courrier école, ECG, bilan…), et **travaille avec Élise en fin de journée** pour préparer des **brouillons de résumé** sur les consultations restées sans note, que le médecin confirme ou écarte quand il veut (le soir ou en rouvrant le dossier).

---

## 2. Ce qui existe déjà dans MedCompanion (le socle prêt à l'emploi)

Avant d'écrire une ligne, beaucoup de briques sont déjà en place dans le projet :

| Brique déjà en place | Où | Ce que Sam peut réutiliser directement |
|---|---|---|
| **Trio de rôles défini** | [PLAN_JOURNEE_COMPAGNON.md](PLAN_JOURNEE_COMPAGNON.md) | Élise (secrétaire) · Med (confrère) · **Sam (interne)**. Règles déjà posées : rien ne s'écrit sans le médecin, aucun audio gardé, écoute bornée au dossier ouvert. |
| **Modèles UI & états d'écoute** | `Models/MedCockpitModels.cs` & `ConsultationModeViewModel.cs` | `MedRole.Interne` (`🩺`), `MedEcouteEtat` (`Veille`, `EcouteAmbiance`, `DicteeEnCours`, `Reflexion`), `MedCockpitAction` (boutons cliquables directs) et règle de priorité absolue à la dictée Whisper. |
| **Détection des consultations sans note** | `Services/Journee/JourneeService.cs` & `EliseConsigne.cs` | Élise calcule déjà les rendez-vous `SansNote` et `SansNouvelles` du jour et le moment `Moment.Soir` (30 min après le dernier RDV). |
| **Points ouverts du dossier** | `Models/Carte/CartePatient.cs` | La carte patient calcule déjà « ce qui attend une action du médecin » (explicitement annoté dans le code comme *« la matière du futur rôle d'interne »*). |
| **Générateurs de documents** | `Services/AttestationService.cs`, `Services/Courriers/CourriersTypesService.cs`, `CourrierRedactionService.cs` | Attestations (dont attestation de présence), courriers types (ECG…) et courriers personnalisés déjà prêts à être pré-remplis. |
| **Architecture 3 GPU + 64 Go RAM** | [PLAN_QWEN4_BASALT_MED.md](PLAN_QWEN4_BASALT_MED.md) | **RTX 3050** (ASR Whisper / VAD) · **Tesla V100** (Gemma 4 12B à 99 t/s, 3,7 Go VRAM libres = cerveau temps réel de Sam) · **RTX 5060 Ti** (Basalt Qwen4-35B à 150 t/s, 65K contexte = rédacteur senior de fin de journée). |
| **Cycle de fin de journée** | `Services/Systeme/FermetureSoir.cs` & `ReveilMatin.cs` | Élise gère déjà l'apprentissage du soir puis la fermeture propre du PC avant le réveil de 8 h 20. Sam s'insère naturellement juste avant la mise en veille. |

---

## 3. Identité et règles d'or de Sam

1. **Sam est silencieux.** Il ne parle **jamais** à voix haute (la voix appartient à Élise), ne déclenche **aucune** pop-up modale ni son pendant une consultation. Tout passe par des indicateurs et des suggestions discrètes cliquables.
2. **Rien ne s'écrit dans le dossier officiel sans validation du médecin.** Toute production de Sam (complément de note, attestation préparée, brouillon de résumé de fin de journée) reste un **brouillon clairement étiqueté « Proposition de Sam »** jusqu'au clic *Valider*.
3. **Priorité absolue au micro du médecin.** Dès que le médecin lance une dictée manuelle, Sam passe immédiatement en pause (`DicteeEnCours`) pour laisser 100 % du micro et de la 3050 à la dictée, puis reprend à la fin sans doublonner ce qui vient d'être dicté.
4. **Rattachement strict au dossier ouvert (sécurité médicale).**
   - Sam n'écoute que lorsqu'un **dossier patient précis est ouvert** en mode Consultation (ou en consultation active).
   - Dès que le dossier est fermé ou changé, le flux se coupe net : **impossible de mélanger deux patients**.
   - Si aucun dossier n'est ouvert, Sam est en veille et ne conserve rien.
5. **Respect de la confidentialité & consentement.**
   - **Aucun fichier audio n'est jamais sauvegardé sur disque** (buffer RAM uniquement).
   - Interrupteur **1 clic « Couper Sam »** : pour la séance en cours, ou mémorisé dans la fiche du patient (*« Ne jamais écouter ce patient »*).
   - La transcription brute est **effacée automatiquement le soir même** dès que le brouillon clinique structuré est généré (zéro verbatim qui traîne sur disque). Le brouillon structuré non validé reste conservé jusqu'à validation ou suppression manuelle par le médecin (jamais inclus dans les synthèses ni courriers tant qu'il n'est pas validé).
   - Affichage d'une information en salle d'attente (déjà prévu dans `PLAN_JOURNEE_COMPAGNON.md`).

---

## 4. Les 4 missions concrètes de Sam

### Mission 1 — Avant la séance : le « briefing muet » (10 secondes, sans IA lourde)
À l'ouverture d'un dossier en mode Consultation, Sam pose **une seule carte compacte** (calculée depuis la `CartePatient` + dernière note, sans attendre un LLM) :
- Motif habituel, traitement en cours, dernière date de venue.
- **Points ouverts** (ex. *« Bilan orthophonique demandé le 14/10 — retour ? »*, *« Contrôle poids/sommeil sous méthylphénidate »*).
- **Si un brouillon de Sam d'une séance précédente non validé existe**, il apparaît tout en haut en priorité (voir Mission 4).

### Mission 2 — Pendant la consultation : écoute continue & prise de notes silencieuse
Pendant que la consultation se déroule :
- **Capture audio légère (CPU + RTX 3050) :**
  - `Silero VAD` (CPU, déjà présent dans `DetecteurTour.cs`) découpe uniquement les vrais segments de parole (ignore les silences et bruits de fond).
  - Les segments sont transcrits en continu par l'ASR sur la **RTX 3050** (Whisper `large-v3-french` dans un premier temps, puis remplaçable par `Voxtral-Mini-4B-Realtime` ou `Kyutai STT` + diarisation selon [PLAN_EVOLUTION_DICTEE_ASR.md](PLAN_EVOLUTION_DICTEE_ASR.md)).
- **Extraction silencieuse par fil d'eau (Tesla V100 — Gemma 4 12B) :**
  - Toutes les **45 à 60 secondes** de nouvelle parole (ou à la fin d'un bloc), Gemma 4 sur la V100 met à jour en arrière-plan un **bloc-notes structuré de séance** (symptômes évoqués, école, sommeil, appétit, traitement/tolérance, événements familiaux, demandes exprimées) — **sans jamais toucher à la 5060 Ti** ni ralentir l'interface.
- **Complétion de la consultation :**
  - Si le médecin dicte ou rédige sa propre note, Sam compare discrètement ce qu'il a entendu et propose uniquement les **éléments importants manquants** (avec la courte citation entendue entre guillemets) via un bouton **`➕ Compléter la note`** (qui ajoute les points cochés sans écraser le texte du médecin).

### Mission 3 — Anticipation contextuelle (« le réflexe d'interne »)
Pendant l'analyse au fil de l'eau sur la V100, Sam guette **uniquement des demandes ou actions concrètes explicites** (liste fermée et maîtrisée, zéro diagnostic non sollicité) :

| Ce que Sam entend dans la séance | Ce qu'il prépare en silence | Puce discrète proposée (1 clic) |
|---|---|---|
| *« attestation de présence »*, *« justificatif pour l'employeur / l'école »* | Pré-remplit l'attestation avec le nom, la date et l'heure du jour (`AttestationService`) | `📄 Attestation de présence prête — [Ouvrir / Imprimer]` |
| *« faire un ECG »*, *« bilan cardiologique avant Ritaline »* | Prépare le courrier type ECG (`CourriersTypesService`) | `❤️ Courrier ECG prêt — [Ouvrir]` |
| *« écrire à l'école / maîtresse / médecin scolaire / PAI / PAP »* | Prépare la trame de destinataire + les 2–3 points évoqués pour la fenêtre Courrier | `✉️ Préparer courrier école — [Ouvrir]` |
| *« bilan orthophonique / psychomoteur / neuropsy / ergothérapeute »* | Prépare une demande de bilan ou un point ouvert à suivre | `🧩 Courrier rééducateur — [Préparer]` |
| *« dossier MDPH / renouvellement AEEH »* | Prépare un rappel / raccourci vers le volet MDPH | `📋 Ouvrir volet MDPH` |
| *« on se revoit dans X semaines / mois »*, *« prochain rendez-vous »* | Note l'échéance proposée dans la checklist de fin | `📅 Prochain RDV suggéré : dans 2 mois` |

**Règle anti-bruit :**
- Maximum **3 puces visibles** simultanément dans une barre discrète en bas du panneau Med (ou dans le fil `MedRole.Interne`).
- Chaque puce peut être **ouverte en 1 clic** ou **écartée d'une croix `×`**.
- **Anti-faux-positifs :** double filtre (règle mots-clés / intention forte + validation contextuelle rapide par Gemma 4 pour éviter qu'une phrase comme *« on n'a pas besoin d'attestation aujourd'hui »* ne déclenche la puce !).

### Mission 4 — Fin de journée en binôme avec Élise : les consultations restées sans note
C'est le filet de sécurité complet de la journée :

1. **Pendant la journée :** si le médecin ferme un dossier **sans avoir enregistré de note** alors que Sam a capté une vraie séance (seuil minimal anti-bruit, ex. **≥ 2 minutes de parole ou ≥ 120 mots**), Sam enregistre sa trace de séance dans un tampon temporaire chiffré/isolé du dossier (jamais mélangé aux notes officielles).
2. **En fin de journée (`Moment.Soir`, 30 min après le dernier RDV — orchestré avec Élise) :**
   - Élise interroge `JourneeService` et liste les consultations du jour en état `SansNote` ou `SansNouvelles` qui disposent d'une écoute de Sam.
   - Sam passe la main à **Qwen 4 (5060 Ti, 150 t/s)** — qui est libre le soir — pour rédiger un **résumé clinique structuré de consultation** fidèle à la séance (en distinguant strictement ce qui a été rapporté/observé, sans rien inventer).
   - Ce résumé est stocké **à part** dans le dossier du patient :
     ```
     Patients/<NOM_Prenom>/<annee>/brouillons_sam/<yyyy-MM-dd>_<HHmm>_brouillon_sam.json
     ```
     Contenu : date/heure de la séance, résumé clinique structuré proposé (avec courtes citations entre guillemets pour les faits/chiffres sensibles comme une posologie ou une date), points clés/actions repérées. **La transcription brute mot-à-mot est supprimée immédiatement dès que le brouillon est écrit.** Le brouillon non validé reste disponible dans le dossier jusqu'à validation ou suppression manuelle (utile pour les suivis à 1–3 mois), sans jamais être intégré aux synthèses ou courriers tant qu'il n'est pas validé.
   - **Important :** tant que le brouillon n'est pas validé, `JourneeService` continue de voir la consultation comme « sans note validée (brouillon de Sam prêt) » — aucune fausse validation silencieuse.
   - `FermetureSoirService` attend que Sam ait fini ses brouillons du soir (exactement comme il attend `PlanificateurApprentissage`) avant de décharger les GPU et de mettre le PC en veille.
3. **Validation quand le médecin le souhaite (deux portes d'entrée) :**
   - **Porte 1 — Récapitulatif d'Élise (le soir ou le lendemain matin) :**
     Élise annonce naturellement : *« Il reste deux consultations d'hier sans note, Léo et Chloé. Sam vous a préparé un brouillon pour chacun. »* Un clic ouvre directement la revue du brouillon.
   - **Porte 2 — À la réouverture du dossier patient (même plusieurs semaines plus tard) :**
     Un bandeau discret en haut du dossier signale :
     > 🩺 **Sam a préparé un résumé de la consultation du 17/12/2026 à 14 h 30** *(brouillon non validé)*  
     > `[👁️ Relire & Valider]`  `[✏️ Modifier avant d'enregistrer]`  `[🗑️ Supprimer]`
   - **Au clic sur « Valider » :**
     - Le texte devient une **vraie note de consultation datée du jour de la séance** (`2026-12-17_1430_note.md`, format habituel de Med).
     - Le fichier brouillon + toute trace brute sont **supprimés immédiatement**.
     - Le fil de la journée d'Élise (`JourneeService`) se met automatiquement à jour en `Termine` (*note rattrapée*).

---

## 5. Répartition matérielle sur le poste du cabinet (64 Go RAM + 3 GPU)

Votre matériel actuel est **exactement calibré** pour faire tourner Sam sans ralentir aucune autre tâche :

| Composant | Rôle actuel | Rôle avec Sam activé | Impact |
|---|---|---|---|
| **CPU (Ryzen 7 5700X)** | Silero VAD + Smart Turn + UI | Silero VAD continu (détection parole/silence) + règles déterministes | < 3–5 % CPU |
| **RTX 3050 (6 Go)** | Affichage + Whisper `large-v3-french` | Transcription continue des segments de parole (en pause dès que le médecin dicte) | 0 Go supplémentaire (même modèle Whisper partagé) |
| **Tesla V100 (16 Go)** | Gemma 4 12B QAT + Kyutai FP16 (~12,7 / 16 Go) | **Cerveau temps réel de Sam** : extraction de faits + détection d'intentions toutes les 45–60 s | 0 Go supplémentaire (utilise Gemma 4 déjà chargé, 99 t/s) |
| **RTX 5060 Ti (16 Go)** | Basalt Qwen4-35B-A3B (150 t/s, 65K ctx) | **Rédacteur senior de Sam le soir** : génération des brouillons de résumé propres sur les séances sans note | 0 gêne en journée (appelé uniquement le soir ou sur clic) |
| **RAM (64 Go)** | ~30 Go libres même avec `--ple-io ram` | Tampon audio circulaire RAM + contexte de séance | Négligeable (< 100 Mo) |

---

## 6. Points de vigilance & pièges à tester AVANT de coder (Étape 0)

C'est la clé pour que Sam soit vraiment agréable et fiable au quotidien :

1. **Test micro de la pièce (le point critique n°1) :**
   - Aujourd'hui le micro USB est optimisé pour la dictée du médecin proche de l'écran.
   - **À mesurer en réel :** est-ce qu'il capte suffisamment distinctement les **parents et l'enfant assis à 1,5–2 m** ? Si la voix des parents arrive trop faible, Whisper peut rater des demandes (*« attestation »*) ou confondre les mots → il faudra soit un micro de table omnidirectionnel (type micro conférence USB ~40–60 €), soit tester le gain/positionnement du micro actuel.
2. **Qui parle (médecin vs parent vs enfant) :**
   - Sans diarisation (distinction des locuteurs), Sam voit un flux texte unique. Pour les faits généraux et les demandes explicites (*« attestation de présence »*), Gemma 4 / Qwen 4 s'en sortent déjà très bien grâce au contexte (vouvoiement, questions vs réponses).
   - Si le mélange de locuteurs gêne les résumés cliniques (ex. distinguer ce que dit la mère vs ce que dit l'enfant), on pourra activer l'étape diarisation décrite dans [PLAN_EVOLUTION_DICTEE_ASR.md](PLAN_EVOLUTION_DICTEE_ASR.md) (ex. `Voxtral-Mini-4B-Realtime` + diarisation).
3. **Risque d'hallucinations sur les longs silences / jeux d'enfants :**
   - En pédopsychiatrie, il y a des temps de jeu calme, de dessin, de silence.
   - **Parade indispensable :** ne jamais envoyer de silence brut à Whisper (strictement filtré par **Silero VAD** avant transcription, avec seuil de durée de parole minimale).
4. **Conflit avec le détecteur vocal « Élise » :**
   - Pendant qu'un dossier patient est ouvert et que Sam écoute en mode Consultation, le détecteur de prénom « Élise » reste déjà en pause (il ne tourne que sur l'écran Focus Med), donc aucun conflit d'accès micro.

---

## 7. Feuille de route proposée (en 5 étapes progressives et réversibles)

### Étape 0 — Essai terrain audio & prompts à blanc *(avant tout code dans Med)*
- Enregistrer un court jeu de test simulé (avec le micro actuel à distance réelle de consultation : médecin + voix à 2 m).
- Mesurer la qualité de transcription Whisper `large-v3-french` (et comparer si besoin avec `Voxtral-Mini-4B-Realtime`).
- Valider sur 2–3 transcriptions réelles anonymisées :
  1. le prompt **Gemma 4 (V100)** de détection d'intentions (zéro faux positif sur *« attestation de présence »*, *« ECG »*, *« courrier école »*) ;
  2. le prompt **Qwen 4 (5060 Ti)** de résumé clinique structuré de fin de journée.

### Étape 1 — Socle d'écoute silencieuse de Sam (`Services/Sam/`)
- Service `SamEcouteService` : capture micro filtrée Silero VAD → segments transcrits sur la 3050 → tampon mémoire strictement rattaché au dossier ouvert.
- Priorité absolue à la dictée manuelle (`DicteeEnCours` coupe Sam immédiatement).
- Pastille discrète dans le bandeau de Consultation : `🩺 Sam écoute` / `⏸ Dictée` / `🚫 Couper Sam` (+ option *« ne jamais écouter ce patient »*).
- Bouton de secours général dans `AppSettings` (`SamActif`, faux par défaut au début).

### Étape 2 — Bloc-notes de séance & « Compléter la note »
- Passe périodique silencieuse sur **Gemma 4 (V100)** toutes les ~45–60 s pour maintenir les points clés de la séance.
- En fin de séance (ou à la demande), panneau discret « Notes de Sam » permettant en 1 clic d'insérer les faits manquants dans la note de consultation en cours.

### Étape 3 — Anticipation contextuelle (attestation, courriers types, rappels)
- Détecteur d'intentions hybride (règles + validation Gemma 4 sur la V100) sur le catalogue fermé (attestation de présence, ECG, courrier école, bilan rééducateur, MDPH, prochain RDV).
- Préparation silencieuse en arrière-plan (ex. attestation pré-remplie prête à ouvrir/imprimer en 1 clic via une puce discrète).

### Étape 4 — Binôme Sam + Élise en fin de journée & validation différée
- Sauvegarde des séances sans note dans un tampon de fin de journée (uniquement si seuil de parole atteint et aucune note officielle enregistrée).
- Planificateur du soir (`PlanificateurSamSoir`, branché juste avant `FermetureSoirService`) : croise avec `JourneeService`, génère les brouillons structurés via **Qwen 4 (5060 Ti)** dans `brouillons_sam/`.
- Intégration dans le **récapitulatif d'Élise** (`EliseConsigne.cs`) : Élise sait quels brouillons de Sam attendent validation.
- **Bandeau dans le dossier patient** à la réouverture : `[Relire & Valider]` (crée la vraie note datée du jour de la séance et purge le brouillon) · `[Modifier]` · `[Supprimer]`.

### Étape 5 — Politique de rétention & réglages Paramètres
- Onglet / bloc dédié à Sam dans **Paramètres → 🌙 Cabinet (Élise & Sam)** :
  - Activer/désactiver Sam (et micro dédié sélectionné),
  - Seuil de silence avant pause auto (15 min par défaut),
  - Choix des anticipations actives (attestations, courriers, rappels RDV).

---

## 8. Décisions à valider ensemble avant de lancer l'Étape 0

1. **Micro de consultation — ✅ tranché le 17/12/2026 :**
   - **Mesure réelle de l'Amazon USB Streaming Mic en consultation (20 s, RAM uniquement) :** bruit de fond calme (`-56,4 dBFS`), mais voix en séance trop faibles (`p75 = -40,4 dBFS`, `p95 = -35,7 dBFS`, SNR moyen `16 dB`, 57 % en zone faible) car micro cardioïde orienté vers le praticien seul.
   - **Décision :** **Jabra Speak2 40** (USB filaire, 4 micros beamforming 360°, *Voice Level Normalization*, Full-Duplex) commandé — livraison prévue dimanche 20/12. D'ici là, essais préliminaires sur l'Amazon USB ; mesure comparative avant/après dès réception du Jabra.
2. **Démarrage de l'écoute de Sam — ✅ tranché le 17/12/2026 :**
   - **Automatique dès l'ouverture d'un dossier patient en mode Consultation** (zéro clic à penser, zéro mélange entre patients, zéro conflit avec Élise qui garde le micro hors dossier sur Focus Med).
   - Bouton **1 clic `🚫 Couper Sam`** sur la séance + option *« ne jamais écouter ce patient »* dans la fiche + mise en veille automatique après **15 min de silence** (si un dossier reste ouvert à la pause).
   - *(Évolution V2 éventuelle si besoin à l'usage : tampon circulaire RAM de 2 min avant ouverture du dossier.)*
3. **Transcription brute le soir — ✅ tranché le 17/12/2026 :**
   - **Supprimée immédiatement le soir même** dès que Qwen 4 a produit le brouillon clinique structuré (hygiène RGPD maximale, zéro verbatim qui traîne sur disque). Qwen 4 cite entre guillemets les rares chiffres/faits sensibles (posologie, date) dans le brouillon.
4. **Durée de conservation d'un brouillon structuré non validé — ✅ tranché le 17/12/2026 :**
   - **Conservé jusqu'à action manuelle** (*Valider* ou *Supprimer*) pour coller aux suivis à 1–3 mois (à la réouverture du dossier, le bandeau propose de relire/valider le brouillon). Tant qu'il n'est pas validé, il est **strictement isolé** (jamais lu dans les synthèses, courriers ou notes officielles).
5. **Catalogue d'anticipation V1 — ✅ tranché le 17/12/2026 :**
   - 5 réflexes ciblés (3 puces max affichées simultanément, double filtre mots-clés + validation Gemma 4 sur la V100) :
     1. **Attestation de présence** (pré-remplie, prête à ouvrir/imprimer en 1 clic),
     2. **Courrier type ECG / bilan pré-thérapeutique**,
     3. **Courrier école / PAI / PAP / aménagements scolaires** (destinataire + 2–3 points évoqués pré-remplis),
     4. **Courrier rééducateur** (bilan orthophonique, psychomoteur, ergothérapeute, neuropsy),
     5. **Rappel dossier MDPH / prochain RDV** (raccourci discret de fin de séance).
