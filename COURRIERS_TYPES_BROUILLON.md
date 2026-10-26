# Courriers types — brouillons à valider

Rédigés le 26/10/2026 à partir de l'exemple du médecin (cardio) et des courriers existants de même objet : 49 cardio, 7 orthophonie, 5 orthoptie, 1 psychomotricité, 5 ophtalmo, 7 ORL. **Validés par le médecin le 26/10/2026**, après trois changements : réfraction sous cycloplégie retirée en ophtalmo, ORL réduit à examen + audiogramme, zone « Précisions » ajoutée partout. Le champ motif du cardio et les formules finales sont gardés tels quels. Ce sont les textes de base de PLAN_COURRIERS_CONSULTATION.md (§2, étape 1). À l'étape 1, ils seront copiés dans `Documents/MedCompanion/courriers_types/`.

## Comment lire ces brouillons

- **Entre crochets**, ce que le programme remplit à partir de la fiche, sans IA : `[Prénom]`, `[NOM]`, `[âge]`, `[classe]`, `[date de naissance]`.
- **Entre accolades**, ce que vous saisissez dans la fenêtre : `{médicament envisagé}`, `{motif}`.
- **Les lignes `⟨TND⟩`** n'apparaissent que si la case « exploration d'un TND (TSA) » est cochée. **Les lignes `⟨motif⟩`** n'apparaissent que si le motif est rempli.
- **Une zone « Précisions » dans chaque type**, en saisie libre et facultative. Exemples : « Holter ECG si possible », « antécédent de mort subite chez un oncle ». Gemma l'intègre à la bonne place pour que le texte reste cohérent : un examen supplémentaire va dans la liste, une information va dans une phrase.
- Gemma accorde le texte au patient (il/elle, scolarisé·e, suivi·e, Cher confrère / Chère consœur…). **Il ne retire rien de la liste des examens et ne change pas les formules.** Il n'y ajoute que ce que demandent les précisions.
- L'en-tête (médecin, date, « À l'attention de ») et la signature sont posés par le programme, comme dans les courriers actuels.

---

## 1. Examen cardiologique et ECG pré-thérapeutique

**À l'attention de :** Confrère cardiologue / pédiatre
**Objet :** Demande d'examen cardiologique et d'ECG avant traitement – [Prénom] [NOM], [âge] ans

Cher confrère,

Je vous adresse [Prénom], [âge] ans, ⟨motif⟩ suivi dans le cadre de {motif}.

J'envisage l'instauration d'un traitement par **{médicament envisagé}**. Avant de débuter ce traitement, je vous remercie de bien vouloir réaliser le bilan préalable suivant :

- un électrocardiogramme (ECG) de repos ;
- un examen cardiovasculaire (auscultation, tension artérielle, fréquence cardiaque) ;
- votre avis sur l'absence de contre-indication cardiaque à ce traitement.

Ce bilan constitue le préalable de sécurité à l'initiation du traitement. Je vous remercie de me faire part de vos conclusions.

Je reste à votre disposition pour tout complément d'information.

Bien confraternellement,

---

## 2. Bilan orthophonique

**À l'attention de :** Orthophoniste
**Objet :** Demande de bilan orthophonique – [Prénom] [NOM], [âge] ans

Madame, Monsieur,

Je vous adresse [Prénom], [âge] ans, scolarisé en [classe], pour un bilan orthophonique.

⟨motif⟩ Motif de la demande : {motif}.
⟨TND⟩ Ce bilan s'inscrit dans l'exploration d'un trouble du neurodéveloppement.

Je vous remercie de bien vouloir réaliser une évaluation du langage oral et, selon l'âge, du langage écrit, et de me transmettre vos conclusions ainsi que vos recommandations de prise en charge.

Je reste à votre disposition pour tout complément d'information.

Cordialement,

---

## 3. Bilan orthoptique

**À l'attention de :** Orthoptiste
**Objet :** Demande de bilan orthoptique – [Prénom] [NOM], [âge] ans

Madame, Monsieur,

Je vous adresse [Prénom], [âge] ans, scolarisé en [classe], pour un bilan orthoptique complet.

⟨motif⟩ Motif de la demande : {motif}.
⟨TND⟩ Ce bilan s'inscrit dans l'exploration d'un trouble du neurodéveloppement.

Je vous remercie d'évaluer notamment :

- la vision binoculaire ;
- la convergence et l'accommodation ;
- l'oculomotricité (poursuites et saccades) ;

et de mettre en place, si nécessaire, une rééducation adaptée. Merci de me transmettre vos conclusions.

Cordialement,

---

## 4. Bilan psychomoteur

**À l'attention de :** Psychomotricien(ne)
**Objet :** Demande de bilan psychomoteur – [Prénom] [NOM], [âge] ans

Madame, Monsieur,

Je vous adresse [Prénom], [âge] ans, scolarisé en [classe], pour un bilan psychomoteur.

⟨motif⟩ Motif de la demande : {motif}.
⟨TND⟩ Ce bilan s'inscrit dans l'exploration d'un trouble du neurodéveloppement.

Je vous remercie d'évaluer notamment :

- la motricité globale et fine, la coordination ;
- le graphisme ;
- le tonus et la régulation tonico-émotionnelle ;
- la latéralité et l'organisation spatio-temporelle ;

et de me transmettre vos conclusions ainsi que vos recommandations de prise en charge.

Cordialement,

---

## 5. Examen ophtalmologique

**À l'attention de :** Confrère ophtalmologiste
**Objet :** Demande d'examen ophtalmologique – [Prénom] [NOM], [âge] ans

Cher confrère,

Je vous adresse [Prénom], [âge] ans, pour un examen ophtalmologique complet.

⟨TND⟩ Dans le cadre de l'exploration d'un trouble du neurodéveloppement, il convient d'éliminer un trouble visuel associé.
⟨motif⟩ Motif de la demande : {motif}.

Je vous remercie de bien vouloir réaliser :

- la mesure de l'acuité visuelle ;
- l'examen de la statique et de la motilité oculaires ;
- un fond d'œil.

Je vous remercie de me faire part de vos conclusions.

Bien confraternellement,

---

## 6. Examen ORL avec audiogramme

**À l'attention de :** Confrère ORL
**Objet :** Demande d'examen ORL avec audiogramme – [Prénom] [NOM], [âge] ans

Cher confrère,

Je vous adresse [Prénom], [âge] ans, pour un examen ORL avec bilan auditif.

⟨TND⟩ Dans le cadre de l'exploration d'un trouble du neurodéveloppement, il convient d'éliminer un trouble auditif associé.
⟨motif⟩ Motif de la demande : {motif}.

Je vous remercie de bien vouloir réaliser :

- un examen ORL ;
- un audiogramme.

Je vous remercie de me faire part de vos conclusions.

Bien confraternellement,

---

## Ce que montrent les courriers existants (pourquoi des textes fixes)

- **Les formules varient d'un courrier à l'autre pour une même demande** : « Madame, Monsieur le Docteur », « Cher confrère », « Bonjour ». Un courrier n'a pas de formule finale, plusieurs n'ont pas de signature.
- **La liste des examens change à chaque fois.** Exemples : ECG seul dans un courrier, ECG + examen + avis de non-contre-indication dans un autre ; fond d'œil demandé une fois sur deux en ophtalmo.
- **Défauts relevés** : un bilan orthoptique où l'enfant n'est jamais nommé ; un bilan orthophonique qui contient une phrase hors sujet sur la psychologue ; un point manquant entre deux phrases dans une demande ORL.
- **Tous les courriers ORL ne sont pas des courriers types** : une demande pour épistaxis sous traitement relève du courrier personnalisé.
- **Le seul bilan psychomoteur existant est long et très personnalisé** (adolescent, trouble anxio-dépressif). Le brouillon n° 4 vise le cas courant, plus simple. Pour un cas comme celui-là, le courrier personnalisé reste la bonne voie.
