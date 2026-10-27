# Med compagnon de la journée de travail

Ouvert le 12/10/2026, **compacté le 24/10/2026**. Prolonge le « Chantier C — La journée assistée » de [PLAN_AGENDA_ET_PASSERELLE_DOCTOLIB.md](PLAN_AGENDA_ET_PASSERELLE_DOCTOLIB.md), dont la vision du 26/09 (trois rôles, droit d'interrompre selon le moment) reste valable.

## Le besoin

Med suit la journée de travail. Aujourd'hui, une consultation peut se terminer sans note sans que personne le remarque. Med tient **trois rôles, traités l'un après l'autre** (ordre revu le 16/10) :

1. **La secrétaire, Élise** (nom choisi le 24/10). Elle accueille le médecin le matin sur le **poste de Med** (écran Focus Med), surveille la journée entre les consultations, et fait le récapitulatif du soir.
2. **Le collègue** : la conversation de fond, quand le médecin a un moment.
3. **L'interne** : la préparation du dossier, la checklist de fin, l'écoute de fin de consultation, puis de rares messages pendant la consultation.

## Les règles (12/10 et 26/09)

- **Le moment décide si Med a le droit de parler**, jamais l'importance de ce qu'il a trouvé.
- **Rien ne s'écrit sans le médecin.** Seulement ce sur quoi il peut agir. Les règles décident, le LLM formule.
- **Deux mémoires séparées :**
  - le **registre des passages** (qui, quand, dans quel état), qui s'efface après 6 mois sans venue **et** sans rendez-vous à venir ;
  - le **dossier patient**, qui porte tout le clinique.

  Rien de clinique n'entre dans le registre, qui reste couvert par la sauvegarde.
- **La présence du patient** = une dictée ou une note dans son dossier de 15 min avant à 45 min après le début du rendez-vous. L'ouverture seule du dossier ne compte pas. Un bouton absent / excusé / déplacé l'emporte sur tout. Une note écrite après la fenêtre est « rattrapée ».
- **L'écoute est bornée par la consultation.** Après l'extraction, le micro reste ouvert jusqu'à la fermeture du dossier. Med propose alors les faits nouveaux avec leur citation. Aucun audio n'est gardé, la transcription est effacée après validation. Le découpage se fait par consultation, pas par tranches de 30 min. Une pancarte en salle d'attente informe les familles.

## Le socle — FAIT (12/10)

**Le fil de la journée et le registre des passages**, dans `Services/Journee/` et `Models/Journee/` :
- **Les états** sont recalculés depuis le disque à chaque lecture.
- **Les preuves, par priorité :**
  1. un événement (absent, excusé, déplacé) ;
  2. une note ou une séance du jour ;
  3. une écriture ou une dictée pendant la fenêtre, ou Doctolib « Vu » ;
  4. le statut Doctolib.
- **Ce qui n'est pas une preuve :** `chat/`, `info_patient/`, `synthese/`, `messages/`, et les fichiers `.json`, `.bak`, `.tmp`.
- **Le rapprochement agenda → dossier** se fait en mémoire, et seulement s'il est sûr.
- **Le registre :** `journee/registre_passages.json`, avec seulement des faits.
- **L'affichage :** une pastille par rendez-vous dans l'agenda, une ligne « Fil du jour », et le bloc « Registre des passages » dans Focus Med.
- **Mesuré le 12/10 :** 26 rendez-vous, 15 avec note, 4 « aucune trace » vérifiés. Le 09/10, les « venu, pas de note » étaient justes.

## Rôle 1 — Élise, la secrétaire

### Fait

| Quoi | Où | Date |
|---|---|---|
| L'agent du poste de Med parle par **llama.cpp** (il passait par Ollama, arrêté, et restait muet). Étape **« Secrétaire »** dans Pilotage > Moteur local, **Gemma 4 12B QAT + MTP** par défaut | `EtapeConsultation.cs`, `MedAgentService.EtapeModeles` | 16/10, validé |
| On lui parle avec le **Whisper interne**, à la place de l'application Handy. Un seul Whisper, partagé sans mélange avec la consultation. Silence de fin à 4 s, Espace pour envoyer | `WhisperVoiceInputService.cs` | 16/10, validé |
| **Voix Kyutai TTS** (4 voix françaises au choix, préférée : `12080_11650_000047-0001`) sur la 5060 Ti à côté de Gemma : 3,8 Go, **premier son ~0,85 s en flux**. Arrêtée avant tout chargement d'un modèle autre que Gemma. Piper en secours | `KyutaiVoixServeur.cs`, `KyutaiTTSService.cs`, serveur `N:\PosteTravail\essai-voix\serveur_voix.py` (port 8014, hors ligne) | 24/10, voix validée |

**Réveil par le prénom : essayé puis retiré le 24/10.** Whisper écoutait en continu sur le poste de Med et jetait tout sauf « Élise ». À l'usage : **trop de latence, pas agréable**. Le médecin revient à Espace et au bouton micro, qui « marchent très bien ». Le code a été retiré, sans réglage ni case résiduels. À ne pas reproposer sans une approche nettement plus rapide (par exemple un détecteur de mot d'éveil dédié, sur le processeur, au lieu de Whisper).

**Micro du poste « aléatoire » : corrigé le 24/10.** Trois causes. (1) Le micro Amazon n'était plus reconnu depuis mi-septembre (numéro Windows changé) : Med prenait la caméra CZUR. (2) Le filtre anti-hallucination de Whisper jugeait le volume **moyen** du morceau, 2,5 s de silence final compris : une phrase courte (« Salut », une question brève) tombait sous le seuil et était jetée. Il juge maintenant la fenêtre de 200 ms la plus forte. (3) Le bouton basculait un « mode conversation » au lieu d'écouter, la touche Espace maintenue ouvrait et fermait le micro en rafale, et le premier appui attendait le chargement de Whisper. Handy est retiré du poste. Whisper est préchargé à l'affichage. Un panneau « État du poste » montre le micro (nom, état, niveau pendant l'écoute), la transcription, la secrétaire et la voix.

**Fin de phrase détectée à l'oreille : faite le 24/10.** Avant, la fin de phrase se déduisait du texte : 4 s sans nouveau mot, après les 2,5 s de silence que Whisper attend lui-même. Maintenant, deux petits modèles libres tournent sur le processeur (`Services/Voice/DetecteurTour.cs`, fichiers dans `M:\whisper\tour`). Silero VAD repère la voix toutes les 32 ms. Smart Turn v3.2 (94 % en français selon l'éditeur) juge à chaque pause de 250 ms si la phrase est finie ; sinon on attend jusqu'à 2 s de silence. Les résultats sont identiques à la référence Python, avec 85 ms par décision. En simulation, le tour se clôt 0,5 à 0,7 s après la dernière syllabe. Sans les modèles, l'ancienne détection reprend. **Étape suivante envisagée : le prénom « Élise » par un détecteur dédié (openWakeWord, entraîné sur nos voix françaises), et non plus par Whisper.**

**Réveil par « Élise », 2e version : 24/10 (le soir), à valider à l'usage.** Le détecteur est dédié et tourne sur le processeur. Whisper n'est plus le guetteur ; il sert seulement à contre-vérifier.
- **Chaîne.** On utilise openWakeWord (Apache 2.0) : un log-mel, puis une empreinte de 96 nombres toutes les 80 ms, puis un petit classeur `elise.onnx` qui juge les 16 dernières empreintes. Les fichiers sont dans `M:\whisper\tour`. Le code C# (`Services/Voice/DetecteurPrenom.cs`) donne des scores identiques à la référence Python et coûte environ 3,5 % d'un cœur.
- **Entraînement.** L'atelier est dans `N:\PosteTravail\essai-voix\eveil`. Les exemples sont synthétiques : 70 voix françaises Kyutai et 125 locuteurs Piper MLS. Ils comptent environ 10 600 « Élise », toujours en fin de phrase, et environ 5 700 phrases pièges (église, Lise, Élisa, délice…). Les négatifs comprennent aussi 300 h du corpus ACAV d'openWakeWord et les enregistrements de la pièce. Les mesures portent sur 26 voix jamais vues et sur 10,7 h de son ordinaire jamais entendu.
- **1er essai : par cœur.** 99 % de rappel à l'entraînement, mais 74 % sur les voix inconnues et 323 fausses alertes par heure. Le 2e essai (oubli aléatoire, fond de voix lointaines, négatifs pesés lourd) est tombé à 46 fausses alertes par heure pour 80 % de rappel. Ce n'est pas assez seul.
- **Contre-vérification (deux étages).** Quand le détecteur croit entendre le prénom, Whisper, déjà chargé, relit les 2,5 s qui le contiennent (`WhisperStreamingService.RelireAsync`). L'écoute ne s'ouvre que s'il y lit « Élise » ou une forme approchée, jamais « église ». La suite de la phrase, dite pendant ce temps, est gardée et mise en tête de la transcription (`AjouterPreambule`).
- **Veille.** Elle tourne seulement sur le poste de Med affiché, micro libre. Elle se met en pause pendant que le médecin parle, pendant qu'Élise parle et pendant une dictée de consultation. Rien n'est enregistré. La case « Réveil : dire « Élise » » est dans « État du poste ». Le réglage du seuil est `ReveilPrenomSeuil`.
- **Journal.** `logs\reveil.log` contient une ligne par alerte. Pour une fausse alerte, on note seulement le nombre de mots, jamais le texte, qui peut venir d'une consultation.
- **Premiers essais du médecin (24/10 au soir).** Le réveil fonctionne et la conversation est fluide. Deux corrections ont suivi :
  - la question posée après le réveil était jetée, car la voix arrivait faible (0,007 à 0,014) sous le seuil de volume fixe de 0,02. Le tri des morceaux se fait désormais avec Silero (`DetecteurTour.MsDeParole`, au moins 150 ms de voix), quel que soit le volume. L'écoute attend aussi jusqu'à 6 s que le médecin parle, et la fin du prénom n'est plus prise pour une phrase finie ;
  - « Élise » à voix basse était entendu par le détecteur mais écarté par Whisper. Le journal montrait « écarté » puis « CONFIRMÉ » 3 s plus tard, quand le médecin répétait plus fort. Le volume est remonté avant la relecture, le seuil passe de 0,85 à 0,6 et un gain automatique précède le détecteur.
- **Temporaire.** Le journal note le texte des alertes écartées quand il tient en 3 mots au plus, pour comprendre ce que Whisper lit à la place d'« Élise ». À retirer après le bilan.
- **Bilan prévu vers le 31/10/2026, après une semaine d'usage.** Lire `logs\reveil.log`. Si la voix basse reste mal reconnue, enregistrer une trentaine de « Élise » du médecin et réentraîner.

- **Le prénom, corrigé le même jour :** « comment tu t'appelles ? » recevait « le programme de Med ». Sa consigne distingue désormais son nom (Élise) de sa nature, dite seulement si on lui demande si elle est une vraie personne.

### Reste à faire, dans l'ordre proposé le 24/10

1. **Lui donner sa personnalité et la journée.** Elle se présente comme Élise. À chaque message, elle reçoit les faits du jour, calculés par le code : le fil (qui est passé, qui manque, notes absentes), le registre, les points ouverts des cartes patients. Elle peut alors répondre à « qui vient à 15 h ? » ou « qu'est-ce qui reste d'hier ? », sans rien inventer.
   > **Fait le 24/10** (`Services/Journee/EliseConsigne.cs`, branché par `MedAgentService.ConsigneDynamique`). La consigne est **reconstruite à chaque message**.
   >
   > **La personnalité** suit les choix du médecin : une secrétaire humaine dans le ton, ni trop chaleureuse ni trop sobre, qui dit « Docteur » et vouvoie. Elle parle sans mise en page (c'est lu à voix haute). Elle peut ajouter une seule information utile. Jamais de formules d'assistant, d'invention, d'avis médical, d'action promise qu'elle ne peut pas faire, ni de vie inventée. Six exemples d'échanges donnent le ton.
   >
   > **Le moment** est déduit de l'agenda : matin (avant le 1er rendez-vous, un peu plus causante), journée (efficace), soir (point de ce qui reste), jour sans consultation.
   >
   > **Les faits du jour :**
   > - les rendez-vous et leur état d'après le fil ;
   > - les passages hors agenda ;
   > - le **prochain patient attendu**, c'est-à-dire le premier pas encore vu, même en retard ;
   > - ce qui est resté ouvert le dernier jour de consultation.
   >
   > **La Mémoire de Med** (cadre de travail, personnalité, notes), jusqu'ici jamais envoyée au modèle, est jointe à la consigne et **prime sur le reste**. C'est là que le médecin ajuste Élise.
   >
   > **Pas encore inclus :** les points ouverts des cartes patients.
2. **L'accueil du matin** au premier déverrouillage de la journée : Med s'ouvre sur le poste de Med, et Élise salue, écrit et dit le programme (rendez-vous, premier patient, ce qui reste d'hier).
3. **La surveillance de la journée** : un bandeau entre deux consultations (« 15 h — Kylie : aucune trace — absente ? ») avec ses boutons *Écrire la note* / *Absent* / *Excusé* / *Déplacé* / *Il était là*. Il est muet s'il n'y a rien. Pour un dossier incertain, il affiche « dossier à confirmer », jamais « pas de note ».
4. **Le récapitulatif du soir**, une demi-heure après le dernier rendez-vous : ce qui reste ouvert.
5. **La capture Doctolib automatique** juste après le déverrouillage, avec vérification de la date affichée avant toute lecture.
6. **Le réveil à 8 h 20** : une tâche planifiée Windows. Le poste sait se réveiller (S3, minuteurs autorisés). Le mot de passe reste.
   > **Codé le 26/10/2026, à vérifier au premier matin** (`Services/Systeme/ReveilMatin.cs`).
   > - **Jours de travail : ceux où l'agenda a des rendez-vous** (décision du médecin). D'après l'agenda, c'est du lundi au samedi selon les semaines, jamais le dimanche. Au-delà de ce que l'agenda connaît (importé par périodes, connu jusqu'au 30/10 au 26/10), repli du lundi au vendredi : un samedi non importé ne réveille pas.
   > - **L'heure est un calcul (horloge + agenda), jamais une lecture du modèle**, puisqu'Élise peut se tromper d'heure en parlant.
   > - **La tâche** : « MedCompanion\Réveil du matin ». Déclenchement unique à 8 h 20, réveil du PC (`WakeToRun`), session du médecin sans mot de passe enregistré, pas de rattrapage si le PC était éteint. Elle lance `MedCompanion.exe --reveil`.
   > - **Med la remet à l'heure** au démarrage puis toutes les 30 minutes, et seulement si le prochain réveil a changé (`reveil-matin.json` dans AppData).
   > - **Une seule instance de Med** (`App.xaml.cs`, mutex). Un second lancement transmet son signal au Med déjà ouvert, le cas le plus fréquent puisque le PC s'endort Med ouvert : « c'est le matin » (`--reveil`) ou « montre-toi » (double-clic), puis s'arrête.
   > - **Au réveil** (`MainWindow.SurReveilDuMatin`) :
   >   - le moteur local se charge, même avant l'écran de connexion si Med vient d'être lancé, puisqu'il ne donne accès à aucune donnée patient ;
   >   - Whisper est préchargé ;
   >   - l'apprentissage des courriers en retard est lancé.
   > - **Limite :** un PC **éteint** ne se rallume pas ainsi (il faudrait le réveil par horloge du BIOS).
   > - **Note :** la création de la tâche depuis la session Claude Code a été refusée (réglage durable de Windows). C'est Med qui la crée à son lancement. Pour la retirer : Planificateur de tâches → dossier MedCompanion, ou `schtasks /Delete /TN "MedCompanion\Réveil du matin" /F`.

## Rôle 2 — Le collègue (à faire)

Il raconte **la journée du médecin** à partir du fil, du registre et des cartes. Les faits viennent du code, le ton du LLM. Ses conversations rempliront « Mon cadre de travail » et « Personnalité de Med ».

## Rôle 3 — L'interne (à faire)

- **À l'ouverture du dossier :** dernière note, points ouverts (déjà calculés par la carte du patient, [PLAN_CARTE_PATIENT.md](PLAN_CARTE_PATIENT.md)).
- **À la fermeture :** une checklist (attestation, ordonnance, prochain rendez-vous).
- **L'écoute de fin de consultation**, avec un interrupteur « pas d'écoute » par patient.
- **En dernier :** 2 ou 3 messages discrets pendant la consultation, sans son ni fenêtre.

## Questions ouvertes

1. **L'interne pendant la consultation :** rappels de dossier seulement, ou aussi des questions cliniques ? À trancher avant ses messages en séance.
2. **La fraîcheur de l'agenda :** la lecture d'écran suffit-elle, ou faut-il la passerelle GDT ? L'agenda local ne va qu'à 2 semaines (29/10 le 14/10).
3. **Les parents seuls et les nouveaux patients sans dossier :** leur place dans le fil et le registre.
4. **Le sort d'Ollama :** les agents « Web » (`gpt-oss:120b-cloud`, **dans le cloud**) et « Pilotage » (`gpt-oss:20b`) en dépendent encore (PLAN_MED_100_LOCAL.md).
