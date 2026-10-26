# Courriers en mode Consultation

Ouvert le 26/10/2026. Rien de codé. Les décisions ci-dessous viennent de l'échange du même jour avec le médecin.

## Le besoin

Les courriers ne se font aujourd'hui qu'en mode Console. Il faut pouvoir les faire **depuis la consultation**, par un bouton du panneau Med, sous la carte « Infographies ».

**Le mode Console ne change pas.** Ni son onglet Courriers, ni ses 7 modèles MCC, ni son circuit de rédaction. Les deux modes partagent seulement le **format d'enregistrement** et le **fichier des notes**, pour que chacun voie les courriers de l'autre.

## Ce que montre l'existant (relevé du 26/10/2026)

- **Environ 665 courriers** dans les dossiers depuis fin 2025, soit à peu près 50 par mois.
- **La bibliothèque MCC ne sert presque pas** : 7 modèles, environ 25 utilisations au total. Le médecin ne s'en sert pas, parce que chaque patient est différent.
- **Le circuit actuel est long** : une fenêtre de saisie, puis un appel IA d'analyse, le choix du modèle, un appel IA de rédaction, un appel IA de détection des manques, une fenêtre de saisie des manques, un appel IA de réadaptation et une fenêtre « Succès ». Cela fait 3 à 4 appels IA à la suite sur le modèle local, et les manques sont demandés **après** la rédaction.
- **La logique de rédaction est dans `MainWindow.xaml.cs`** (`HandleCreateLetterWithAIAsync`, `GenerateLetterContentAsync`), mêlée à l'anonymisation et aux MCC. On ne peut pas la réutiliser.
- **Âge, école, classe : la donnée à la source est juste.** L'âge est recalculé depuis la date de naissance (`PatientMetadata.Age`). L'école et la classe ne sont que dans `patient.json`, mis à jour par la fiche administrative et par la question de rentrée (`ScolariteRentreeService`). La carte les relit à chaque ouverture. **Les erreurs viennent très probablement du texte envoyé à l'IA** : la synthèse, les notes et le bloc Identification du dossier V2 contiennent l'âge et la classe de l'époque, et l'IA mélange.
- **Les objets des courriers** (617 lignes « Objet », mots-clés comptés sans afficher le contenu, chiffres approximatifs) :

| Thème | Nb | Nature |
|---|---|---|
| École, aménagements, établissement | ~118 | personnalisé |
| Examen cardio / ECG | ~43 | **type** |
| Orientation, adressage, avis | ~31 | personnalisé |
| Kiné, ergothérapie | ~15 | type |
| ASE, social, signalement, juge | ~14 | personnalisé |
| Ophtalmo | ~12 | **type** |
| Bilan neuropsy / psychométrique | ~12 | type |
| CMP, CMPP, CAMSP, SESSAD, IME | ~12 | personnalisé |
| ORL / audiogramme, orthophonie | ~7 + 7 | **type** |
| EEG / neurologie, IRM | ~6 + 6 | type |

  Formules d'appel : 321 « Madame, Monsieur », 73 « Cher confrère », ~40 « Chers parents », ~12 pour un **inspecteur** de l'Éducation nationale.

- **Notes de courriers existantes** : `%APPDATA%\MedCompanion\letter-ratings.json`. Il y en a 10, dont 9 à 5 étoiles et 1 à 1 étoile. Chaque note a un chemin, une note de 1 à 5 et un commentaire. Le fichier ne contient pas le destinataire.
- **Dossiers de restitution V2** (`restitution_DossierInitial_*.md`) : 39 patients sur 776. Taille médiane ~8 Ko, jusqu'à 60 Ko. Chaque bloc a un titre `## Bloc — … [identifiant]`, et ses parties de conclusion ont des intitulés stables (« Points à retenir », « Profil global », « Points d'attention », « Niveau clinique », « Lecture globale »).

## Décisions du 26/10/2026

**1. L'écran.** Un bouton **« ✉ Courrier »** dans le panneau Med, sous Infographies, ouvre une **grande fenêtre en surcouche** dans la fenêtre principale, comme la carte en plein écran (F3). Elle se ferme avec Échap. **À gauche, la saisie ; à droite, la page du courrier**, qui ressemble au courrier imprimé et se corrige directement.

```
┌──────────────────────────────────────────────────────────────────────────────┐
│ ✉ Courrier — NOM Prénom, âge                       Courriers précédents ▾  ✕ │
├─────────────────────────────┬────────────────────────────────────────────────┤
│ [Courrier type][Personnalisé]│                                                │
│                             │   ┌────────────────────────────────────────┐   │
│ Scolarité : CM2, école X    │   │  En-tête (posé par le programme)       │   │
│   ⚠ non confirmée [OK][Mod.]│   │                                        │   │
│                             │   │  Corps : s'écrit au fur et à mesure,   │   │
│ 1. DESTINATAIRE (boutons)   │   │  modifiable directement                │   │
│ 2. CE QUE JE VEUX DIRE  🎤  │   │                                        │   │
│ 3. MED S'APPUIE SUR (cases) │   └────────────────────────────────────────┘   │
│ ⚠ Manque : …                │   Retoucher : [ « plus court »          ] ↻    │
│      [ ✍ Rédiger ]          ├────────────────────────────────────────────────┤
│                             │ ☆☆☆☆☆  Commentaire : [                     ]   │
│                             │ [Enregistrer] [Imprimer] [PDF] [→ Pilotage]    │
└─────────────────────────────┴────────────────────────────────────────────────┘
```

**2. Deux sortes de courriers, deux onglets.**
- **Courrier type** : six demandes, fixées par le médecin le 26/10/2026 :

  | Type | Cadre habituel | Champ à saisir |
  |---|---|---|
  | **Examen cardiologique + ECG** | **pré-thérapeutique** | **médicament envisagé** (obligatoire) |
  | Bilan orthophonique | — | motif (facultatif) |
  | Bilan orthoptique | — | motif (facultatif) |
  | Bilan psychomoteur | — | motif (facultatif) |
  | Examen ophtalmologique | le plus souvent **exploration d'un trouble du neurodéveloppement (TSA)** | motif (facultatif) |
  | Examen ORL **avec audiogramme** | le plus souvent exploration d'un TND (TSA) | motif (facultatif) |

  - **Médicament envisagé (cardio)** : saisie libre qui suggère les molécules habituelles (méthylphénidate et ses formes, atomoxétine, guanfacine…). Si une ordonnance Med existe déjà pour le patient (`ordonnances/MED_*.md`, lue comme dans la carte), le champ est pré-rempli avec son médicament.
  - **Une zone « Précisions » dans chaque type**, libre et facultative (exemple : « Holter ECG si possible »). Gemma l'intègre au texte : un examen en plus va dans la liste, une information va dans une phrase. La vérification (§9) ne signale donc pas un examen ajouté par les précisions.
  - **Plusieurs types d'un coup** : on peut en cocher plusieurs, par exemple ophtalmo + ORL dans une exploration de TSA. Une case commune **« exploration d'un TND (TSA) »** s'applique à tous les courriers cochés. Med rédige les courriers à la suite (un appel par courrier), qui s'impriment ensemble.

  Chaque type a un **texte de base validé par le médecin**. **Gemma 4 QAT** l'accorde au patient (il/elle, né(e), suivi(e)…) et y ajoute, si on le souhaite, une phrase personnelle, en un seul appel. Le médecin préfère l'IA à un simple remplissage de cases, qui laisse des fautes d'accord. Ces courriers ne sont ni notés ni appris.
- **Courrier personnalisé** : **Qwen**, un seul appel, avec le contexte du patient et la mémoire courrier.

**3. Les destinataires** (courrier personnalisé) : École / établissement · Inspection, Éducation nationale · Confrère spécialiste · Rééducateurs (orthophoniste, kiné, ergo, psychomot) · Structures de soin (CMP, CMPP, CAMSP, SESSAD, IME) · Services sociaux, ASE, juge · Parents / famille · MDPH · Médecin traitant · Libre. Le choix se fait par un bouton, **sans analyse IA ni score**.

**4. Les manques se demandent avant la rédaction**, dans le panneau, sans fenêtre. Il n'y a jamais de deuxième rédaction pour les intégrer.

**5. Les faits d'identité ne passent pas par l'IA.** Le nom, la date de naissance, l'âge, la classe et l'école sont lus dans `patient.json` **au moment du courrier**, puis placés par le programme dans l'en-tête. Med les reçoit dans un bloc « faits du jour », avec la consigne qu'ils **priment** sur tout âge ou classe écrit ailleurs. Si la scolarité n'est pas confirmée depuis la dernière rentrée (`Scolarite.DoitConfirmer`), le panneau le dit et propose de confirmer ou de modifier sur place. Un courrier peut s'écrire hors séance, et la question de rentrée n'a alors pas été posée.

**6. Ce que Med lit, en deux cas.** La **restitution du 1er entretien ne compte pas** comme dossier initial.
- **Patient avec un dossier de restitution V2** : une **version condensée unique**, la même pour tous les destinataires, puisqu'un PAI à l'école a besoin du traitement. On y ajoute les notes, les résumés de bilans et la séance du jour **postérieurs à la date du dossier**.
- **Patient sans dossier V2** : la **carte du patient** (validée par le médecin), la synthèse et le projet thérapeutique s'ils existent, les résumés de bilans, les 3 ou 4 dernières notes et la séance du jour. On ne lit pas tout le dossier bleu.
- Dans les deux cas, chaque élément porte sa date, et **le plus récent l'emporte** en cas de désaccord. Le panneau affiche ce que Med a lu, par exemple : « Dossier V2 du 12/09/2026 + 3 notes postérieures + bilan orthophonique ».

**7. La version condensée du dossier V2**, sans IA sauf pour le projet :

| Bloc | Ce qu'on garde |
|---|---|
| `couverture` | rien |
| `restitution_1page` (adressé aux parents) | **rien** |
| `patient_identification` | tout, **sauf l'âge et la classe** (figés, toujours périmés) |
| `patient_motif` | tout |
| `patient_contexte_familial` | « Points à retenir » |
| `patient_antecedents` | antécédents médicaux, « Suivi résumé », « Bilans résumé » (pas le parcours détaillé) |
| `patient_situation_actuelle` | tout (école, maison, forces) |
| `carto_s1` … `carto_s8` | « Profil global », « Points d'attention » (pas les observations) |
| `env_edu_f1` … `f5`, `env_edu_global` | « Niveau clinique », « Lecture globale » |
| `synthese_diag_s2`, `synthese_diag_s5` | tout (diagnostics retenus, conclusion intégrative) |
| `pt_s1` (prise en charge médicale) | **tout** (traitement) |
| `pt_s2` … `pt_s5` | **résumé en grandes lignes, fait une fois par l'IA**, gardé à côté du dossier, refait si le dossier change |
| `conclusion` | tout |

Sur le plus gros dossier, on passe d'environ 57 000 à environ 17 000 caractères.

**8. La banque d'apprentissage remplace la recherche de modèle.**
- **Seuls les courriers que le médecin note entrent dans la banque.** La note se donne de 1 à 5 étoiles, avec un commentaire facultatif, **sur la version finale**, au moment d'enregistrer, et sans obligation.
- Les courriers notés 4-5 servent d'exemples **« à faire »**, ceux notés 1-2 d'exemples **« à éviter »**. Ceux notés 3 sont ignorés.
- **Le soir**, Med lit les courriers notés du jour et met à jour une **mémoire courrier** : une fiche par destinataire, avec des sous-parties par situation (par exemple « École — TDAH, aménagements »). Elle contient le ton, la structure, la longueur, les formules, ce qu'on dit et ce qu'on tait. **Elle ne contient aucun fait de patient.**
- On garde aussi le **brouillon de Med** à côté de la version finale. L'écart entre les deux est ce qui apprend le plus.
- Au moment d'écrire, Med lit **la fiche du destinataire**, jamais les courriers d'autres patients.
- Garde-fous :
  - une version de la mémoire est gardée chaque soir ;
  - une règle n'entre que si elle se répète, sauf si elle vient d'un courrier noté 5 avec un commentaire ;
  - la mémoire est lisible, et le médecin peut barrer une règle ;
  - une ligne apparaît dans le récapitulatif du soir seulement s'il y a eu un changement réel.
- **Les 7 modèles MCC ne sont ni supprimés ni appris** : le médecin ne les a pas validés. Ils restent au mode Console.

**9. Vérification sans IA avant l'impression.** Le nom, la date de naissance, l'âge, la classe et l'école, ainsi que l'examen et le traitement pour un courrier type, sont comparés à la fiche. Tout écart (« 11 ans » au lieu de 14, une autre classe) affiche un avertissement.

**10. Ce qui s'enregistre ne change pas de format.** Les fichiers vont dans `courriers/`, en .md et .docx, via `LetterService.SaveDraft` et `ExportToDocx`. La carte du patient (bloc ✉️ Courriers) et le mode Console les voient sans modification.

## L'organisation du code

**Réutilisé tel quel, sans modification de comportement :**

| Brique | Usage |
|---|---|
| `LetterService.SaveDraft`, `ExportToDocx`, `GetLetters` | Enregistrement et liste « Courriers précédents », même format que la Console |
| `LetterRatingService` | Même `letter-ratings.json`. Le destinataire et le brouillon de Med sont stockés **à côté**, dans un fichier propre aux courriers de consultation, pour ne pas changer le modèle partagé. |
| `EtapeModeleService` | Deux nouvelles étapes : « Courrier type » → Gemma, « Courrier personnalisé » → Qwen |
| `PatientMetadata.Age`, `Scolarite`, `ScolariteRentreeService` | Faits du jour, ligne de scolarité |
| `CartePatientService` | Contexte des patients sans dossier V2 |
| Whisper interne | Dictée du champ « ce que je veux dire » |

**Non repris** (restent pour la Console) : `MainWindow.HandleCreateLetterWithAIAsync` / `GenerateLetterContentAsync`, `PatientContextService`, `LetterReAdaptationService`, `MCCMatchingService`, `MCCScoringService`, `PromptReformulationService`, `CreateLetterWithAIDialog`, `MissingInfoDialog`, l'anonymisation.

**Nouveau, dans `Services/Courriers/` :**

| Fichier | Rôle |
|---|---|
| `CourrierContexteService.cs` | Faits du jour + contexte selon les deux cas + liste des sources lues |
| `DossierRestitutionCondense.cs` | Extraction des blocs du dossier V2 (§7) ; résumé du projet gardé à côté du dossier |
| `CourrierRedactionService.cs` | Un appel IA par rédaction, texte affiché au fur et à mesure ; rédaction, courrier type, retouche |
| `CourriersTypesService.cs` | Textes de base validés, dans `Documents/MedCompanion/courriers_types/` |
| `CourrierVerification.cs` | Contrôle des faits (§9), sans IA |
| `MemoireCourrierService.cs` | Fiche par destinataire à la rédaction ; mise à jour du soir ; versions |

**Écran :** `ViewModels/CourrierViewModel.cs` et `Views/Consultation/Courrier/CourrierControl.xaml` (surcouche). Bouton dans le panneau Med de `ConsultationModeControl.xaml`, sous le bloc Infographies.

Les services renvoient des tuples `(bool, T, string?)` et écrivent leurs fichiers en UTF-8. Les chemins passent par `PathService`.

## Les étapes

Chaque étape se termine par un essai du médecin en conditions réelles avant de passer à la suivante.

1. **Les courriers types.**
   - La fenêtre en surcouche avec l'onglet « Courrier type » seulement, et la page à droite.
   - Les faits du jour, posés par le programme dans l'en-tête, et la ligne de scolarité.
   - `CourriersTypesService` : commencer par **Cardio + ECG pré-thérapeutique**, le plus fréquent, avec son champ « médicament envisagé » (suggestions + pré-remplissage depuis l'ordonnance Med). Puis Bilan orthophonique, orthoptique, psychomoteur, Examen ophtalmologique et ORL avec audiogramme (§2), avec la sélection de plusieurs types et la case « exploration d'un TND (TSA) ».
   - Les textes de base sont **écrits ou validés par le médecin**. Brouillons des six types, rédigés le 26/10/2026 : [COURRIERS_TYPES_BROUILLON.md](COURRIERS_TYPES_BROUILLON.md), **validés le 26/10/2026**.
   - Gemma accorde le texte et ajoute la phrase personnelle facultative. L'étape « Courrier type » est ajoutée à `EtapeModeleService`.
   - `CourrierVerification` ; Enregistrer / Imprimer / PDF / Pilotage via les briques existantes.
   - *Fait quand* : une demande d'ECG sort en quelques secondes, bien accordée, avec l'âge et la classe justes, et le mode Console la voit dans la liste du patient.
   > **Codée le 26/10/2026, à essayer dans Med.** Compile sans erreur. Le remplissage et la vérification ont été essayés hors de l'application, sur un patient fictif : les six textes sont corrects, et un texte abîmé (âge faux, examen retiré, médicament changé) déclenche bien les trois alertes. **L'accord par Gemma n'a pas encore été essayé** : il faut l'application et llama.cpp.
   >
   > **Les fichiers :**
   > - `Services/Courriers/` : `CourriersTypesService` (textes de base), `CourrierContexteService` (faits du jour), `CourrierTypeRemplissage` (remplissage et `CourrierVerification`), `CourrierRedactionService` (Gemma, texte affiché au fur et à mesure).
   > - `ViewModels/CourrierViewModel.cs` et `Views/Consultation/Courrier/CourrierControl.xaml`.
   > - La carte « ✉ Courriers » sous Infographies et la surcouche dans `ConsultationModeControl`, branchées dans `MainWindow`.
   > - L'étape « Courrier type » (Gemma par défaut) apparaît dans Pilotage > Moteur local. `CartePatientService.PremierMedicament` sert au pré-remplissage.
   >
   > **Les textes de base** sont écrits au premier lancement dans `Documents/MedCompanion/courriers_types/`, un fichier .md par type. Un fichier existant n'est jamais réécrit : on peut les corriger directement.
   >
   > **Écarts par rapport au plan :**
   > - **Gemma n'est pas appelé quand il n'y a rien à faire** : garçon, sans motif ni précisions. Le texte de base est déjà juste, le courrier est instantané et rien ne peut l'abîmer. Pour une fille, ou dès qu'il y a un motif ou des précisions, Gemma est appelé.
   > - **Scolarité :** le bouton « Vérifier » ouvre la question de rentrée existante (`ScolariteRentreeService`) au lieu d'une saisie dans le panneau.
   > - Le médicament n'est plus en gras dans le texte cardio : la page à droite est en texte simple.
   > - Si plusieurs types sont cochés, chaque type garde ses propres champs (motif, précisions). Enregistrer, Imprimer, PDF et Pilotage s'appliquent à tous les courriers de la série.
   > - Pas encore faits : la dictée, « Courriers précédents » et la note (étapes 3 et 4).
   >
   > **Premier essai du médecin, le 26/10/2026 : le circuit fonctionne.** Changements faits le même jour :
   > - **Sexe absent de la fiche** (397 fiches sur 745) : le courrier restait au masculin (« suivi » pour Victoria). La fenêtre propose maintenant **Fille / Garçon**, et le choix est enregistré dans `patient.json`. Seul ce champ est modifié, le reste du JSON est conservé.
   > - **Antécédents** pour le **cardio, l'ophtalmo et l'ORL** (pas les bilans paramédicaux). Le champ est pré-rempli avec le bloc « ATCDs médicaux & psychiatriques » de la 1ère consultation structurée (209 patients sur 242), et **le médecin le relit et le raccourcit avant de rédiger**. Gemma en fait une phrase. Pour le cardio, un rappel s'affiche si rien de cardiaque n'est mentionné.
   > - La consigne de Gemma est renforcée (« dans le cadre d'un… », garder les mots du médecin). Rispéridone et aripiprazole sont ajoutés aux médicaments proposés.
   > - École et classe ne figurent pas dans l'en-tête : décision du médecin.
   >
   > **Deuxième essai, le 26/10/2026.** Gemma avait écrit « Sur le plan des antécédents, on note ras ». Corrections :
   > - « RAS », « néant », « aucun » et « rien à signaler » donnent une phrase fixe, « Pas d'antécédent médical notable. », que Gemma garde telle quelle. Un champ vide ne donne rien.
   > - La consigne ne parle des antécédents que s'il y en a. La vérification signale un courrier qui en parle alors qu'aucun n'a été donné.
   >
   > **Intercalaire « Courriers » dans l'onglet DOCS du dossier bleu**, en mode normal et en plein écran F3, demandé par le médecin :
   > - une cartouche par courrier, avec le type (l'objet sans le nom du patient), le destinataire et la date ;
   > - **au clic**, le PDF : refait depuis le .docx s'il n'est pas à jour, et depuis le .md pour un ancien courrier sans .docx ;
   > - **au survol**, le destinataire, l'objet et le début du courrier, sans IA ;
   > - tous les courriers du patient, de la Console comme de la Consultation ;
   > - **une corbeille** sur chaque cartouche. Après confirmation, elle supprime les mêmes fichiers que la Console (.md, .docx, .meta.json) et le PDF, et l'onglet Courriers de la Console se met à jour.
   > - Code : `Services/Courriers/CourriersDossierService.cs` et `ViewModels/ConsultationModeViewModel.Courriers.cs`. `ConsultationModeViewModel` est devenu `partial` pour cela.

2. **Le contexte du patient.**
   - `DossierRestitutionCondense` : extraction des blocs (§7), **testée sur les 39 dossiers V2**. On mesure la taille obtenue et on vérifie qu'aucun bloc n'est perdu quand un intitulé varie.
   - Le résumé du projet thérapeutique (`pt_s2` à `pt_s5`), fait une fois et gardé à côté du dossier.
   - `CourrierContexteService` : les deux cas, les éléments postérieurs datés, et la liste des sources.
   - *Fait quand* : pour 3 patients avec dossier V2 et 3 sans, le médecin relit ce que Med lirait et le juge suffisant et sans âge ou classe périmés.
   > **Codée le 26/10/2026, à relire par le médecin.** Bouton « 📖 Ce que Med lira pour ce patient » dans la fenêtre Courrier : les sources, les alertes, puis le texte tel que Med le recevra.
   >
   > **Ce que les données ont changé :**
   > - **8 dossiers V2 rédigés sur 39.** Les 31 autres sont des brouillons entamés ou vides (« _(à compléter)_ »). Un dossier n'est **complet** (cas 1) que si sa synthèse diagnostique ou sa conclusion est remplie. Sinon on est dans le cas 2, et les blocs déjà rédigés du brouillon s'ajoutent comme source.
   > - **Plus de résumé par IA du projet thérapeutique.** Les blocs du projet, de la synthèse diagnostique et de la conclusion sont en JSON, avec ou sans balises de code. On en garde sans IA l'introduction et les objectifs, plus les aménagements pour l'école (`pt_s5`), et tout `pt_s1` sauf « engagement ». La conclusion perd « message aux parents » et « engagement ».
   > - **Antécédents du dossier V2 :** on garde aussi les antécédents **familiaux** et développementaux, en plus des médicaux, du suivi résumé et des bilans résumés.
   > - **Identification :** seules la période d'évaluation et la date de restitution sont reprises. La présentation porte l'âge et la classe du jour du dossier.
   >
   > **Essai sur les 39 dossiers V2 et 10 patients sans dossier :**
   > - les 8 dossiers complets passent de 41-60 Ko à 13-21 Ko ;
   > - un seul bloc JSON illisible (projet « Développement global » de GORDIO), repris comme texte, avec une alerte ;
   > - les patients sans rien à lire sont signalés.
   >
   > **Limites, par source :**
   > - « Postérieur au dossier » : la date de création du dossier V2. Pour un bilan, c'est la date d'entrée de son résumé dans le dossier.
   > - Notes : au plus 4, de 2 500 caractères chacune.
   > - Résumés de bilans : au plus 4. Synthèse : 6 000 caractères. Projet : 5 000.
   >
   > **Fichiers :** `Services/Courriers/DossierRestitutionCondense.cs`, `CourrierContexteService.Construire`, `Views/Consultation/Courrier/ContexteCourrierWindow.cs`.

3. **Le courrier personnalisé.**
   - L'onglet « Personnalisé » : les 10 destinataires, le champ « ce que je veux dire » avec la dictée, les sources en cases à cocher, les manques signalés avant de rédiger.
   - `CourrierRedactionService` sur Qwen (étape « Courrier personnalisé »), en un seul appel, avec le texte qui s'affiche au fur et à mesure.
   - La ligne **Retoucher** (« plus court », « enlève le diagnostic »…) retravaille le texte existant.
   - La vérification (§9) avant l'impression.
   - *Fait quand* : un courrier à l'école pour un PAI sort en un seul passage, avec le traitement, sans fenêtre intermédiaire.
   > **Codée le 26/10/2026, à essayer dans Med.** Compile. Essayée sans modèle (réponse simulée) : séparation de l'objet, composition de la demande, sources décochées bien exclues, classe fausse signalée. **La rédaction par Qwen n'a pas encore été essayée.**
   >
   > **L'écran :**
   > - Section dépliante « ▸ COURRIER PERSONNALISÉ » sous les courriers types. Une seule des deux sections est ouverte à la fois, et « Rédiger » agit sur celle qui l'est.
   > - Dans la section :
   >   - les 10 destinataires en boutons ;
   >   - « Nom / adresse », pré-rempli avec l'école de la fiche pour le destinataire École ;
   >   - « Ce que je veux dire », avec 🎤 Dicter (le Whisper partagé : il refuse si la dictée de consultation tourne) ;
   >   - « Med s'appuie sur » : une case par source du contexte (étape 2) ;
   >   - les manques, signalés avant la rédaction.
   > - L'**objet** proposé par le modèle est modifiable sur la page.
   > - **Retoucher** est dans la barre du bas, avec Entrée ou ↻. La retouche passe par le modèle qui a écrit le courrier : Gemma pour un courrier type, Qwen pour un courrier personnalisé.
   >
   > **Le modèle :** étape « Courrier personnalisé », `Qwen3.8-27B` par défaut, modifiable dans Moteur local. La consigne :
   > - les faits du jour priment sur le dossier ;
   > - rien d'inventé, et le plus récent l'emporte ;
   > - ce que dit le médecin fixe le but, le dossier ne sert qu'à l'étayer ;
   > - le ton est celui du destinataire ;
   > - une page au plus, sans en-tête ni signature ;
   > - la réponse commence par « Objet : … ». Le programme sépare l'objet et y ajoute le prénom, le nom et l'âge.
   >
   > **Le ton par destinataire** (`Services/Courriers/Destinataires.cs`) est un point de départ écrit le 26/10/2026, que la mémoire courrier (étape 5) affinera. École : secret médical, besoins et aménagements. Social / ASE / juge : distinguer l'observé du rapporté. Confrère et médecin traitant : « Cher confrère » / « Bien confraternellement »…
   >
   > **Ajouts du 26/10/2026, à la demande du médecin :**
   > - **Les options du mode Console** (sans la bibliothèque MCC), **toujours affichées** : ton, longueur, format, niveau de prudence, urgence, « Automatique » par défaut. Une option en automatique n'est pas envoyée au modèle. Une option choisie devient une règle à respecter, et un ton choisi remplace celui du destinataire.
   > - **« Autre… »** remplace « Libre » : une zone de saisie apparaît pour un destinataire hors liste (avocat, employeur, club…).
   > - **Le nom / adresse suit le destinataire** : il est remis à zéro à chaque changement de bouton. Pour l'école, c'est celle de la fiche qui est proposée.
   > - **« À l'attention de » est corrigé par Qwen** (orthographe, accents : « psychlogue de l'ecole » → « Psychologue de l'école »). La correction n'est retenue que si chaque nom propre de la saisie (mot à majuscule) s'y retrouve tel quel. Sinon, la saisie du médecin est gardée (`CourrierRedactionService.DestinataireCorrige`).
   >
   > **Écarté pour l'instant : un résumé du dossier par Gemma avant Qwen.**
   > - Le dossier condensé fait environ 5 000 tokens, que Qwen lit en quelques secondes : c'est l'écriture qui prend le temps.
   > - Gemma ajouterait une étape où une erreur peut entrer sans être vue, et deux bascules de modèle tant que la V100 n'est pas là.
   > - **Piste à rouvrir après la V100**, si les essais montrent que Qwen s'égare dans les gros dossiers : une **extraction ciblée** plutôt qu'un résumé. Gemma choisirait les passages utiles à la demande, recopiés mot pour mot avec leur date, et visibles dans « Ce que Med lira » avant la rédaction.
   >
   > **La vérification ajoute la classe :** un niveau scolaire cité (CP… CM2, 6e… 3e, PS/MS/GS) différent de la fiche est signalé. Pour un courrier personnalisé, la règle « antécédents non demandés » ne s'applique pas.

4. **La note et l'historique.**
   - Les étoiles et le commentaire en bas à droite, enregistrés dans `letter-ratings.json`. Le destinataire, le brouillon de Med et la date sont stockés à côté.
   - « Courriers précédents » : rouvrir, corriger et noter après coup.
   - Une ligne « courrier fait » dans le fil de la journée (`Services/Journee/`).
   - *Fait quand* : un courrier noté en consultation apparaît avec sa note en mode Console, et inversement.
   > **Codée le 26/10/2026, à essayer dans Med.** Décisions du médecin du même jour :
   > - **Seuls les courriers personnalisés sont notés et appris.** Les courriers types sont des textes déjà validés.
   > - **Quota de 15 courriers notés par destinataire**, et non 100 au total : sinon l'école remplirait tout. Au-delà, Med ne demande plus de noter pour ce destinataire, mais une note donnée spontanément est gardée.
   > - **Sélection pour la mémoire** (`ApprentissageCourriers.Selection`) : par destinataire, les 15 courriers notés 4-5 **les plus récents**, donc une nouvelle bonne note remplace la plus ancienne et la mémoire suit le style. S'y ajoutent **tous** les courriers notés 1-2, et les 3 qui portent une remarque.
   > - **Rappels** : courriers personnalisés des **7 derniers jours**, non notés, dont le destinataire est sous son quota. Jamais pendant une consultation. En attendant le récapitulatif du soir d'Élise (PLAN_JOURNEE_COMPAGNON), un **compteur « ★ N courriers à noter »** sur la carte Courriers du panneau Med ouvre la liste (`CourriersANoterWindow`). C'est cette liste qu'Élise ouvrira.
   >
   > **Ce qui est fait :**
   > - **Le brouillon de Med est gardé** à la rédaction (première version, avant corrections et retouches). À l'enregistrement, il est écrit dans `…_courrier.md.apprentissage.json`, avec le destinataire, l'à-l'attention-de, l'objet, « ce que je veux dire », les options et le modèle. C'est un fichier à part, parce que la Console réécrit entièrement le `.meta.json` quand elle note.
   > - **Les étoiles** apparaissent sous un courrier personnalisé enregistré, dans la fenêtre Courrier, et sur **chaque cartouche de l'onglet DOCS**, avec un badge « à noter ». Elles sont aussi dans la liste « à noter ».
   > - **À 3 étoiles ou moins, une fenêtre s'ouvre** (`RemarqueCourrierWindow`, demande du médecin, 26/10/2026), partout où l'on note : « Qu'est-ce qui n'allait pas ? ».
   >   - Des remarques rapides en un clic (trop long, trop technique, ton inadapté, erreur de fait, il manque quelque chose…), complétées par le texte libre.
   >   - « Plus tard » garde la note sans remarque.
   >   - **Un 3 avec remarque entre dans l'apprentissage**, au rang « à corriger » ; un 3 sans remarque reste ignoré.
   > - Même fichier `letter-ratings.json` que la Console, avec le chemin du .md comme clé (`NotationEtoiles`).
   > - La corbeille d'une cartouche supprime aussi le fichier d'apprentissage et la note.
   >
   > **Complété le 26/10/2026 :**
   > - **« Courrier fait » dans le fil de la journée** : chaque rendez-vous (dossier sûr seulement) liste les courriers du jour de ce patient (`RendezVousDuJour.Courriers`, rempli par `JourneeService`), quel que soit le mode qui les a écrits. On le voit dans l'infobulle de l'agenda (« ✉ Courrier fait : … à 10h12 ») et dans les faits du jour d'Élise (« vu, note écrite ; courrier fait : demande d'examen orl »).
   > - **Rouvrir un courrier enregistré** :
   >   - par la liste « Courriers précédents » dans l'en-tête de la fenêtre Courrier, ou par le bouton ✏ d'une cartouche DOCS ;
   >   - l'en-tête et le corps sont relus du .md ; un courrier personnalisé retrouve son destinataire, son brouillon de Med et sa note ;
   >   - on peut corriger, retoucher, réimprimer et noter ;
   >   - à l'enregistrement, **l'en-tête YAML d'origine est gardé**, donc le courrier garde sa date ;
   >   - un ancien courrier sans données d'apprentissage (Console) ne s'en voit pas fabriquer.
   >
   > **Limite connue :** les 10 notes déjà données (mode Console, la dernière en août 2026) portent des chemins `C:\Users\nair\Documents\MedCompanion\…`, l'ancien emplacement des Documents. Elles ne correspondent plus aux courriers sur `N:` et ne servent pas à l'apprentissage. Ces courriers n'ont de toute façon ni brouillon de Med ni destinataire enregistré.

5. **La mémoire courrier.**
   - `MemoireCourrierService` : lecture de la fiche du destinataire au moment de rédiger.
   - La mise à jour du soir, dans le récapitulatif du soir de PLAN_JOURNEE_COMPAGNON.md. Seuls les courriers notés du jour sont lus, avec le brouillon de Med à côté de la version finale. Une version est gardée chaque soir.
   - **Amorçage** : les 10 notes existantes. Leur destinataire est déduit de l'en-tête du courrier.
   - L'écran de lecture de la mémoire, où le médecin peut barrer une règle.
   - *Fait quand* : après une semaine de notes, la fiche « École » reflète les corrections répétées du médecin, et le courrier suivant n'a plus besoin de ces corrections.
   > **Codée le 26/10/2026, à essayer.** Compile. Essayée sans modèle : le déclencheur sur 9 journées fictives, et le filtre de la mémoire (nom du patient et règle barrée retirés). **La mise à jour par Qwen n'a pas encore été faite sur de vrais courriers**, puisqu'aucun courrier personnalisé noté n'existe encore.
   >
   > **Déclenchement : Élise, par l'agenda** (décision du médecin). **C'est un calcul, jamais une lecture du modèle**, puisque le médecin a constaté qu'Élise peut se tromper d'heure en parlant (`PlanificateurApprentissage`, vérifié toutes les 5 min). Conditions :
   > - des courriers notés restent à apprendre ;
   > - plus aucun rendez-vous « à venir » ni « en cours » dans le fil de la journée ;
   > - le moment « Soir » d'Élise est atteint (30 min après la fin du dernier rendez-vous, même règle qu'`EliseConsigne.DeduireMoment`) ;
   > - Med au repos : ni rédaction (BusyService, fenêtre courrier), ni dictée Whisper.
   >
   > **Rattrapage** (PC en veille ou éteint, jour sans agenda) : les notes d'un jour précédent sont apprises dès qu'on n'est pas en pleine journée de consultations. Il y a aussi un bouton « Apprendre maintenant ».
   >
   > **La veille :** le poste se met en veille après 15 min d'inactivité (secteur, constaté le 26/10/2026). `AntiVeille` (`SetThreadExecutionState`) tient le PC éveillé le temps du travail seulement, sans toucher aux réglages d'alimentation.
   >
   > **La mémoire** (`MemoireCourrierService`, `Documents/MedCompanion/memoire_courriers/`) :
   > - une fiche par destinataire, une règle par ligne « - … (vu N fois) », au plus 15 ;
   > - Qwen (étape « Mémoire courrier ») la met à jour à partir des courriers de `ApprentissageCourriers.Selection` pas encore appris, ou dont la note a changé, par lots de 6. Pour chaque courrier, il reçoit le brouillon de Med, la version finale, la note, la remarque, « ce que je veux dire » et les options ;
   > - une règle n'entre que si 2 courriers la montrent, ou si elle vient d'une remarque du médecin.
   >
   > **Contrôles sans IA :**
   > - toute règle qui contient un mot du nom du dossier patient est rejetée ;
   > - une règle barrée ne revient jamais (`barrees.json`) ;
   > - une réponse vide n'efface pas une fiche existante ;
   > - la fiche d'avant est gardée dans `historique/` ;
   > - le journal (`journal.md`) note les changements, règle par règle.
   >
   > **« Autre… » est exclu** de l'apprentissage et des rappels : il mêle avocat, club, employeur.
   >
   > **Usage :** à chaque courrier personnalisé, Qwen reçoit la fiche du destinataire (« Comment le médecin écrit à ce destinataire »), à suivre sauf si les options ou le message du médecin disent autre chose.
   >
   > **Écran :** bouton « 🧠 Mémoire courrier » sur la carte Courriers (`MemoireCourrierWindow`) : les règles par destinataire avec ✕ pour barrer, « ↶ Version précédente », « 🧠 Apprendre maintenant », le nombre de courriers en attente et le journal.
   >
   > **Reste :** l'annonce par Élise le lendemain matin (« hier soir, j'ai appris… »), avec son accueil du matin (PLAN_JOURNEE_COMPAGNON). En attendant, la barre d'état et le journal.

**Plus tard, hors de ce plan :** si le nouveau circuit convient, le mode Console pourra l'utiliser à son tour, et l'ancien circuit (MCC, réadaptation) sera retiré en une fois. Élise pourra aussi lancer un courrier à la voix (« Élise, une demande d'ECG pour Ange »).

## Points d'attention

- **Changement de modèle.** Tant que Qwen et Gemma partagent la 5060 Ti, passer de l'un à l'autre coûte 6 à 10 s (`EtapeModeleService`). Après la V100 (PLAN_MOTEUR_LLM_LOCAL.md §7, livraison prévue le 7-8/11), chacun aura sa carte. Le courrier type doit demander **Gemma explicitement**, pas « le modèle courant ».
- **Aucun fait d'un autre patient dans un courrier.** C'est pour cela que la mémoire ne contient que des règles, et que Med ne lit jamais les courriers des autres patients au moment d'écrire.
- **Les intitulés du dossier V2 peuvent varier** d'un dossier ancien à un récent. L'extraction doit le signaler plutôt que perdre un bloc sans rien dire (étape 2).
