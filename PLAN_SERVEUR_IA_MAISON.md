# Plan — Serveur IA à la maison

Ouvert le 11/12/2026. **Mis à jour le 21/12/2026 — Pivot « Station IA sur le poste du cabinet hors horaires » (0 € d'achat).**

## 0. Décision du 21/12/2026 : pause sur la DDR5 & mode « Jour = Cabinet / Soir = Station IA »

Les prix de la DDR5 (**2 × 32 Go ≈ 1 500 € minimum**) rendent l'achat de la RAM AM5 déraisonnable aujourd'hui. En parallèle, le poste du cabinet (passé à **64 Go DDR4**) fait déjà tourner **Qwen4-35B-A3B (Basalt)** à **~190–200 t/s** sur la RTX 5060 Ti — soit **deux fois plus vite** qu'une future V100 32 Go (~100 t/s).

**Stratégie retenue (en attendant la baisse de la DDR5) :**
Transformer ce même poste du cabinet en **Station IA autonome hors horaires de travail**, sans toucher à son fonctionnement la journée.

### Cycle quotidien automatique
| Plage | Mode | État de la machine |
|---|---|---|
| **8h20 → fin de journée** | **Cabinet** | MedCompanion, Élise, Sam, Doctolib (comme aujourd'hui). |
| **Fermeture du soir (Élise)** | **Transition** | Sauvegarde, arrêt de MedCompanion + Doctolib + Chrome + Firefox (libère ~6–10 Go de RAM et ferme tout accès dossier patient), **verrouillage de session et écran éteint**. |
| **Soir / week-end** | **Station IA** | Windows minimal + **Tailscale** + les 3 GPU exploités à pleine puissance (~55 Go de RAM libres, plus d'alerte `RAM low`). |
| **Fin de soirée (heure fixe ou inactivité)** | **Repos** | Arrêt propre des serveurs GPU (veille/extinction optionnelle, sans risque S3 si extinction propre ou veille désactivée). |
| **8h20 le lendemain** | **Cabinet** | Arrêt de la Station IA et retour automatique en mode Cabinet. |

### Architecture multi-GPU + Agent (`DeepSeek Harness`)
Plutôt qu'un simple chat LLM, la Station IA héberge un **agent local** capable de lire des fichiers, exécuter du code, tester et corriger : **`DeepSeek Harness` (`dsh web`)**, avec un rôle fixe par carte graphique :

| Carte GPU | Rôle dans la Station IA | Usage concret |
|---|---|---|
| **RTX 5060 Ti (16 Go)**<br>*Qwen4-35B-A3B (Basalt, ~190–200 t/s)* | **Cerveau principal + Vision** (`:8899/v1`) | Planification, code, raisonnement complexe, lecture d'images/PDF/schémas. |
| **Tesla V100 (16 Go)**<br>*Gemma 4 (llama-server)* | **Sous-agent parallèle / Relecteur** | Résumés de longs documents, relecture critique du code de Qwen 4 (« second avis »), voix Kyutai si besoin. |
| **RTX 3050 (6 Go)**<br>*Modèles légers dédiés* | **Voix & Mémoire longue** (via outils MCP) | Whisper (commande vocale / robot d'Amza) + **embeddings** pour la recherche sémantique dans les documents perso. |

### Règles de sécurité strictes (poste contenant aussi des données patients)
1. **MedCompanion est fermé** en mode Station IA : aucun dossier patient n'est ouvert.
2. **Confinement de l'agent** dans un dossier isolé dédié (`N:\StationIA\workspace\`, ou conteneur WSL/Docker). **Interdiction formelle** d'accès à `Documents\MedCompanion\` et `%APPDATA%\MedCompanion\`.
3. **Accès réseau uniquement via Tailscale** (non encore installé sur ce poste au 21/12/2026) avec règle ACL limitée aux appareils de la maison (et au mini-PC `boitier`). Aucun port ouvert sur la box.
4. **Rôle du mini-PC `boitier` inchangé** (~5 W) : redirige vers la Station IA du cabinet lorsqu'elle est joignable, repli automatique sur Gemini sinon.

### Étapes de mise en place (Station IA)
| # | Étape | Contenu | État |
|---|---|---|---|
| A | **Tailscale** | Installer Tailscale sur le poste du cabinet et le relier au réseau existant (`boitier`) + configurer l'ACL | À faire |
| B | **Agent `dsh` isolé** | Installer `DeepSeek Harness` (`npx @deepseek-ai/dsh web`) confiné dans `N:\StationIA\workspace\` | À faire |
| C | **Branchement 3 GPU** | Déclarer `5060 Ti` (`:8899/v1`) en principal, `V100` en secondaire/relecteur, `3050` (Whisper / embeddings) en outils MCP | À faire |
| D | **Scripts Jour / Soir** | `Activer-StationIA.ps1` (ferme apps superflues, verrouille écran, lance la Station IA pleine puissance) et `Arreter-StationIA.ps1` (retour mode Cabinet) | À faire |
| E | **Intégration Élise** | Case dans `Paramètres → 🌙 Cabinet` : *« Passer en mode Station IA après fermeture du bureau »* | À faire |

---

## 1. L'idée initiale (11/12/2026 — plateforme AM5 en pause tant que la DDR5 reste ≥ 1 500 €)

La plateforme AM5 prévue au départ pour remplacer le poste du cabinet devient un **serveur IA à la maison**, à la place du mini PC de la cuisine. Elle fait tourner **Qwen4-35B-A3B** (texte et vision). Med, au cabinet, peut l'appeler **par un tunnel**, pour plus de confort. **Le local reste le socle** : si la maison ne répond pas, Med continue comme aujourd'hui.

## 2. Décisions prises le 11/12/2026

| Sujet | Décision | Pourquoi |
|---|---|---|
| Poste du cabinet | **Ne change pas** : 5060 Ti (Gemma, voix d'Élise, vision Qwen3-VL), V100 16 Go (Qwen 27B en permanence), 3050 (Whisper) | Configuration qui fonctionne depuis le 11/12 (voir PLAN_MED_DEUX_SERVEURS.md) |
| Qwen 4 réparti sur la V100 et la 5060 Ti du cabinet | **Écarté** | Défait la configuration stabilisée. Mélange de deux générations de cartes jamais testé avec Strata. Seulement 32 Go de DDR4 au cabinet |
| Plateforme AM5 | Devient le **serveur IA de la maison** | Processeur et carte mère déjà achetés |
| Mini PC de la cuisine | **Remplacé** par le serveur | Atom à 3,8 Go : il ne peut que relayer vers Gemini |
| Accès depuis le cabinet | **Tunnel Tailscale**, déjà utilisé par le mini PC | Chiffré, aucun port ouvert sur la box |
| Place de la maison dans Med | **Confort, jamais indispensable** | Coupure internet ou serveur éteint : Med reste sur ses modèles locaux |

## 3. Le matériel

| Pièce | État | Notes |
|---|---|---|
| Processeur **Ryzen 7 7800X3D** | Acheté (à confirmer sur la boîte : X3D) | 8 cœurs. **Sa puce graphique intégrée donne l'écran** : la V100, qui n'a pas de sortie vidéo, ne pose plus de problème d'écran noir ni de BIOS inaccessible |
| Carte mère AM5 | Achetée, **modèle à noter ici** : … | Above 4G gérée nativement, pas de CSM à ménager. Vérifier qu'elle a un emplacement PCIe x16 (ou x8) libre pour l'adaptateur SXM2 |
| **Mémoire vive** | **À acheter** | **2 × 32 Go DDR5-6000 CL30** (64 Go). Deux barrettes plutôt que quatre : l'AM5 est capricieuse avec quatre. Prix élevés en ce moment |
| **Carte graphique** | À acheter **plus tard** (étape 3) | **Tesla V100 SXM2 32 Go**, avec adaptateur SXM2 → PCIe et watercooling (ceux du cabinet restent au cabinet) |
| Alimentation | **Déjà là : 650 W** (modèle à noter : …) | **Suffit** si c'est une alimentation de qualité (80 Plus Bronze ou mieux, marque connue). Bilan en charge : V100 ~250-265 W (mesuré au cabinet le 01/11) + 7800X3D ~90-100 W + carte mère, RAM, SSD, pompe et ventilateurs ~50 W ≈ **400-420 W**, soit ~65 % de 650 W. Plafonner la V100 à 250 W (`nvidia-smi -pl 250`), avec une perte quasi nulle pour les modèles de langage, limités par la mémoire. **Point à vérifier : les prises.** L'adaptateur SXM2 se branche sur une prise **EPS 8 broches** (prise processeur) : il en faut **deux** sur l'alimentation (une pour la carte mère, une pour l'adaptateur). Éviter les câbles convertisseurs bon marché |
| Disque | **Déjà là : SSD 1 To** (NVMe ou SATA à noter) | Largement assez : Qwen 4 pèse 18 à 36 Go selon la version, on peut garder plusieurs versions et les deux moteurs. En NVMe, le chargement est plus rapide ; en SATA, ça marche aussi, puisque le serveur garde le modèle chargé |
| Système | — | **Linux** (comme le mini PC) : le pilote R580, dernier à gérer la V100, y est maintenu plus longtemps que sous Windows |

### Une V100 32 Go ou deux V100 16 Go ? (question du 11/12, à trancher)
Prix vus : 2 × V100 16 Go ≈ 320 €, 1 × V100 32 Go ≈ 700 €. La carte mère a deux emplacements PCIe 5.0 pour cartes graphiques (câblage x16/x8/x4 à vérifier selon le modèle).

| | 1 × V100 32 Go | 2 × V100 16 Go |
|---|---|---|
| Mémoire pour Qwen 4 | 32 Go d'un seul bloc | 32 Go en deux blocs : ~0,5 Go perdu par carte, la vision sur l'une des deux |
| Vitesse publiée | ~105 t/s en écriture, ~1 970 t/s en lecture (Qwen3.5-35B-A3B Q4, volta-forever) | **70-87 t/s** en écriture, ~980-2 090 t/s en lecture (Qwen3.8 IQ3_S, mesuré par le fork Strata-V100 lui-même sur deux 16 Go) |
| Adaptateurs SXM2 + watercooling | 1 | **2** : coût en plus, et deux montages comme celui de novembre |
| Prises EPS 8 broches | 2 (carte mère + 1) | **3** (carte mère + 2) : l'alimentation de 650 W n'en a probablement pas assez |
| Repos, jour et nuit | ~22-25 W | **~45-50 W** |
| Place | 1 adaptateur | 2 grands adaptateurs côte à côte : à vérifier |
| Panne d'une carte | Plus rien sur la carte | L'autre carte continue (Qwen 4 en 2 bits, ou un autre usage) |
| Souplesse | Un seul grand modèle | Possible de séparer : Qwen 4 sur l'une, autre chose sur l'autre (compagnon Amza, vision…) |

Avis du 11/12 : l'écart réel est plus petit que 380 €, une fois comptés le deuxième adaptateur, le deuxième watercooling et peut-être une alimentation. Il faut chiffrer ces pièces avant de décider. **Pour un serveur allumé jour et nuit dans une cuisine, une seule carte de 32 Go reste plus simple** (un montage, moitié moins de consommation au repos, ~20-30 % plus rapide). Les deux 16 Go se défendent si l'adaptateur et le refroidissement coûtent peu et si la carte mère câble bien les deux emplacements.

**Annonces Superbuy vues le 11/12 (prix hors transport international, hors TVA à l'import) :**
- **Kit double 16 + 16 Go complet** : 2 cartes, 2 adaptateurs, 2 blocs froids et un watercooling à radiateur triple (360 mm) commun, épaisseur prévue pour deux emplacements voisins, « 50 °C ». **572,99 €**. Boutique **sans aucune note** (« --- »).
- **Kit V100 32 Go** : adaptateur et watercooling tout-en-un, radiateur double, « 40-50 °C, silencieux ». **894,33 €**. Boutique notée **4,9**.
- Estimation livrée en France avec transport (~40-60 €) et TVA à l'import (20 %) : **~740-770 €** pour le kit double, **~1 130-1 150 €** pour le kit 32 Go. Écart ≈ 380-400 €.
- Le kit double est **complet** : l'objection « deux adaptateurs et deux watercoolings à racheter » ne tient plus. Restent à vérifier : la boutique sans note, les **prises d'alimentation** des adaptateurs (EPS 8 broches ? combien ?), le câblage du second emplacement de la carte mère, la place pour le radiateur de 360 mm, et la **preuve ECC 0 pour chacune des deux cartes**.

### Vitesse réelle de Qwen 4 sur une V100 32 Go (recherche du 11/12)
Objectif évoqué par le médecin : 150 tokens/s. Mesures publiées par des utilisateurs, avec llama.cpp :
- **sans MTP : ~70-75 t/s** ;
- **avec MTP à 2 tokens : ~96-107 t/s**, ~92 t/s sur les longs textes. MTP à 3 est *plus lent* que MTP à 2 sur ce modèle (différent de Qwen 27B au cabinet, réglé à 3) ;
- en contexte 128K : ~102 t/s, ~28,3 Go de mémoire utilisés.

→ **150 t/s n'est pas atteignable sur une V100**, même avec Strata (qui accélère surtout la lecture, pas l'écriture). Une version IQ3_XXS plutôt que Q4/Q6 ajouterait peut-être 10-15 % : **~110-120 t/s au mieux** (estimation). Pour 150 t/s et plus, il faut une génération plus récente : **RTX 3090 24 Go** (~127 t/s sans MTP, ×1,45-1,71 avec), ou RTX 4090 (~178 t/s avec MTP). Qwen 4 IQ3_XXS avec sa vision tient dans les 24 Go d'une 3090.
Repère : 100 t/s, c'est déjà bien plus vite que la lecture humaine. Gemma au cabinet fait ~95 t/s.

**Pour les robots (conversation à voix haute), précisé le 11/12 :** ce qui compte, c'est le **délai avant la première parole**, pas la vitesse d'écriture. Une voix parle ~3 mots/s ; à 100 t/s, une phrase de réponse est écrite en ~0,2-0,3 s. La chaîne à optimiser :
1. **Reconnaissance de la parole** (Whisper) : ~0,3-1 s selon le modèle ;
2. **Lecture du nouveau tour** par le modèle : court si le début de la conversation reste en cache (`cache_prompt`, un seul slot par robot). C'est là que Strata aide quand l'historique s'allonge ;
3. **Réflexion coupée** (`--reasoning off`) : sinon des centaines de tokens invisibles avant la réponse ;
4. **Synthèse vocale en flux** : parler dès la première phrase, sans attendre la fin de la réponse (comme Élise avec Kyutai) ;
5. Robots sur le réseau de la maison : pas de détour par internet.
Objectif réaliste : **~1 s** entre la fin de la question et le début de la réponse. Une V100 32 Go à ~100 t/s suffit pour ça ; une 3090 ne gagnerait que quelques dixièmes de seconde.
**À vérifier** : la place sur la carte pour Whisper et la voix à côté de Qwen 4 (32 Go : Qwen 4 IQ3 ~18 Go + vision ~1 Go + cache + Whisper ~2-3 Go + voix ~4 Go, c'est juste). Autre point : la V100 ne gère pas le format **bf16**, dont certains modèles de voix ont besoin (Kyutai ?). Sinon, voix et Whisper sur le processeur ou sur une petite carte à côté.

### Exigences pour acheter la V100 32 Go (leçon de la carte renvoyée en novembre)
- **Avant l'achat** : capture `nvidia-smi -q -d ECC,PAGE_RETIREMENT` de **la carte exacte** qui sera envoyée, avec son numéro de série : **0 erreur ECC, 0 page retirée**.
- Refuser les annonces marquées « Erreur ECC » ou « ECC error ».
- Préférer un vendeur avec **retour gratuit** (AliExpress : 90 jours) à Superbuy (garantie compliquée, ~850 € réels avec douane et TVA).
- **À réception** : test de charge d'une heure (même méthode que le 11/12 au cabinet : serveur llama.cpp, requêtes en boucle, températures et compteurs ECC relevés toutes les 30 s, arrêt au premier signe anormal). Garder l'emballage jusqu'à la fin du délai de retour.

### Consommation et cuisine
- Le mini PC : ~5 W, silencieux. Le serveur : **~60-80 W au repos, jour et nuit**. La V100 seule tire 21-26 W au repos (mesuré au cabinet). Soit quelques dizaines d'euros d'électricité par an.
- Bruit et chaleur à prévoir dans la cuisine. Une mise en veille avec réveil à la demande est possible, mais compliquée à travers le tunnel. À décider à l'usage.

## 4. Le modèle : Qwen4-35B-A3B

Sorti le 04/12/2026. Les chiffres ci-dessous viennent surtout de pages de la communauté : **à vérifier par nos propres mesures.**

- Modèle **« à experts »** : 35 milliards de paramètres, **~3 milliards actifs par mot**. Rapide, et capable de tourner en partie sur le processeur et la mémoire vive.
- **Vision native** : un seul modèle pour le texte et les images. Elle passe par un fichier `mmproj` d'environ 0,9 Go, publié par ggml-org. Un dépôt signale un test de vision en échec, d'autres disent que la lecture de documents marche : **à vérifier**.
- **MTP intégré** au modèle, activé par `--spec-type draft-mtp`. Gain annoncé : environ +26 %.
- llama.cpp **b12969 ou plus récent** (celui de la V100 du cabinet est en b12032, trop ancien).

### Quelle version (compression)
| Version | Taille | Pour qui | Choix |
|---|---|---|---|
| IQ2_XS (2 bits) | ~14-16 Go | Cartes de 16 Go | **Non** sur une carte de 32 Go : les pertes se concentrent sur le français, le vocabulaire médical, les longs raisonnements et la vision. Les « 96 % de précision » sont une moyenne sur des tests standard |
| **IQ3_XXS (3 bits)** | ~17-18 Go | 18 à 24 Go | **Choix de départ** : avec la vision, le MTP et une grande mémoire de travail, environ 24-26 Go |
| Q4 (4 bits) | ~22-23 Go sur la carte | 32 Go | **Si la mesure montre qu'il reste de la place** : meilleure qualité. C'est la version mesurée par volta-forever |

### Vision et MTP ensemble : point à mesurer
Les versions récentes de llama.cpp acceptent les deux à la fois. Mais sur le modèle cousin Qwen3.6-35B-A3B, deux problèmes ont été signalés : **un plantage** (mémoire épuisée) en envoyant une image avec le MTP actif, et **aucun gain du MTP** quand la vision est chargée. Si le problème se confirme, on fera comme dans Med : MTP pour le texte, mode vision sans MTP quand une image arrive.

## 4 bis. Plusieurs utilisateurs en même temps (précisé le 11/12)

Scénario du médecin : il est au cabinet et Med envoie quelques demandes à la maison, pendant qu'Amza parle à son robot ou fait ses devoirs avec Mon Prof, pendant une demi-heure. **Tout ça en même temps.**

- **Un seul serveur, plusieurs « places »** : llama-server avec `-np 3` ou `-np 4` (une place par usage : robot, Mon Prof, Med) et `-kvu` (mémoire de travail commune, partagée selon les besoins, déjà utilisé par Med). Les demandes simultanées sont traitées **ensemble** (regroupement continu), pas les unes après les autres.
- **Vitesse attendue** (estimation à mesurer) : seul, ~100 t/s ; à trois en même temps, **~50-70 t/s chacun**, ~150-200 t/s au total. Le MTP gagne moins quand plusieurs places tournent. Pour la voix d'un robot, il suffit de ~10 t/s : **la conversation reste fluide**.
- **Le vrai risque : une grosse lecture qui fait patienter le robot.** Un dossier de Med (10-20 000 tokens) ou la fabrication d'une fiche Mon Prof (2-3 min avec réflexion, mesuré avec Gemini) occupe la carte. llama.cpp découpe les longues lectures et intercale les autres demandes, mais le robot peut prendre quelques dixièmes de seconde de retard. C'est là que la lecture rapide de Strata aide. Si c'est gênant : priorité au robot, ou les grosses fabrications la nuit.
- **Mémoire** : chaque place active prend sa part de mémoire de travail. Avec Whisper et la voix sur la même carte, **32 Go deviennent justes** → argument pour mettre **Whisper et la voix sur le processeur** (le 7800X3D sait faire tourner un Whisper « turbo ») ou sur une petite carte à part, et garder la V100 pour Qwen 4.
- **Mon Prof** : la v3 est en ligne pour **toutes les familles** (monprof.parentaile.fr, VPS, Gemini). Le serveur maison ne doit servir **que la maison** (Amza). Servir d'autres familles depuis une cuisine (disponibilité, sécurité, charge), non. Pour les autres familles, l'API reste.

## 5. Le moteur : Strata-V100, avec llama.cpp en secours

- **Strata** : moteur local pour les modèles à experts, construit en partie sur llama.cpp. Il lit **les mêmes fichiers GGUF**, offre une **API compatible OpenAI** et une page web, et fonctionne sous Windows et Linux.
- **Strata-V100** (fork de jmnargi) : compilé avec **CUDA 12** (CUDA 13 ne gère plus la V100). Il convertit les poids pour utiliser les **cœurs tensoriels** de la V100, y compris pour la lecture du texte.
- **Mesure publiée** (V100 SXM2 32 Go, Qwen3.5-35B-A3B en Q4, sans MTP) :

| | Lecture du texte | Écriture |
|---|---|---|
| llama.cpp | ~495 tokens/s | ~101 tokens/s |
| **Strata** | **~1 970 tokens/s** | ~105 tokens/s |

  La lecture est environ **4 fois plus rapide**, et c'est le point faible de la V100. Pour comparer, Qwen 27B fait ~47-69 tokens/s en écriture sur la V100 du cabinet.
- **Limites** :
  - **Qwen 4 n'est pas encore dans la liste officielle** de Strata au 11/12/2026 (Qwen 3.6-35B-A3B et Qwen 3.8 le sont). À vérifier avant d'acheter, ou attendre une mise à jour.
  - Jeune projet, maintenu par une seule personne. Des bugs ont été signalés, par exemple des plantages sur les longs textes avec certains réglages (contournement : `STRATA_I8_SM70=0`).
  - Je n'ai trouvé aucune information sur la vision avec Strata.
- **Les deux moteurs seront installés** : même fichier de modèle, même API. Strata pour la vitesse, llama.cpp en secours. Ni Med ni le robot ne verront la différence.

## 6. Le tunnel et Med

### Le tunnel
- **Tailscale**, déjà en place sur le mini PC (machine `boitier`, `100.91.159.26`). Le serveur prendra sa place dans le même réseau Tailscale.
- **Règle d'accès (ACL)** : seul le **poste du cabinet** peut joindre le port du serveur IA. Le reste de la maison et les autres machines n'y ont pas accès.

### Dans Med (dernière étape, rien de codé)
L'architecture des deux serveurs fait déjà l'essentiel : `LlamaCppServerManager` choisit un serveur par demande (`RouteTexte`) et se replie quand un serveur n'est pas prêt. À ajouter :
- un **serveur « Maison » distant** : Med ne le démarre ni ne l'arrête, il l'appelle par son adresse Tailscale ;
- une **vérification de disponibilité** rapide (réponse de `/health` en moins de 1-2 s), sinon repli immédiat sur le local ;
- une **pastille « Maison »** dans le bandeau (joignable / non joignable), à côté des pastilles 5060 Ti et V100 ;
- **le choix des tâches envoyées à la maison**, à décider ensemble : grosses synthèses, dossiers longs, lecture d'images par Qwen 4. Tout le reste reste au cabinet ;
- un **interrupteur** dans les réglages, comme `LlamaCppDeuxServeurs`, pour couper la maison d'un coup.

### Données patients : précautions
Les données patients **sortiraient du cabinet**. Elles resteraient sur le matériel du médecin, ce qui est dans l'esprit de « Med 100 % local », mais :
- **chiffrer le disque** du serveur (LUKS sous Linux), en cas de vol ;
- **ne rien garder côté serveur** : pas de journal des requêtes ni des réponses, le serveur répond et oublie ;
- accès Tailscale **limité au poste du cabinet** (voir ci-dessus) ;
- **vérifier les obligations** (RGPD, données de santé) avant la mise en service. Claude peut aider à les préparer, sans que ce soit un avis juridique.

## 7. Les étapes

| # | Étape | Contenu | État |
|---|---|---|---|
| 1 | Mémoire et montage | Acheter 2 × 32 Go DDR5-6000 CL30. Monter l'AM5 avec l'alimentation 650 W et le SSD 1 To déjà là (vérifier les deux prises EPS). BIOS : profil EXPO, Above 4G, Resizable BAR | À faire |
| 2 | Système | Linux (Mint, comme le mini PC), sans bureau graphique, SSH, pare-feu, **Tailscale**, disque chiffré | À faire |
| 3 | Qwen 4 sans carte graphique | llama.cpp récent sur le processeur seul, Qwen 4 IQ3_XXS : premières mesures de vitesse et de qualité. **Reprise du robot** : le service `boitier` du mini PC passe de Gemini au modèle local | À faire |
| 4 | V100 32 Go | Achat avec les exigences du §3, montage (adaptateur SXM2, watercooling), pilote R580, **test de charge d'une heure** | À faire |
| 5 | Strata et llama.cpp sur la V100 | Strata-V100 (CUDA 12) et llama.cpp (CUDA 12, sm_70). Mesures : vitesse, mémoire, **vision et MTP ensemble**, IQ3_XXS ou Q4 | À faire |
| 6 | Serveur « Maison » dans Med | Voir §6. Après la fin de la période d'essai au cabinet, et seulement une fois le serveur stable | À faire |

## 8. Questions ouvertes
- Modèle exact de la carte mère AM5 : nombre et câblage des emplacements PCIe.
- Strata gère-t-il Qwen 4, et sa vision ?
- La qualité de Qwen 4 en français médical, comparée à Qwen 27B, sur de vrais courriers.
- Le serveur reste-t-il allumé en permanence, ou se met-il en veille avec un réveil à la demande ?
- Quelles tâches de Med envoyer à la maison.
- Le compagnon Amza (boîtiers XiaoZhi) passera-t-il aussi par ce serveur ?

## Sources
- [jmnargi/Strata-V100](https://github.com/jmnargi/Strata-V100)
- [volta-forever : guide Strata](https://github.com/nbald/volta-forever/blob/main/docs/guides/strata.md)
- [llamaperf : Strata](https://llamaperf.com/engine/strata)
- [ggml-org/Qwen4-35B-A3B-GGUF](https://huggingface.co/ggml-org/Qwen4-35B-A3B-GGUF)
- [Tokios : Qwen4-35B-A3B](https://docs.tokios.com/models/qwen4)
- [freakyjolly : guide Qwen4-35B-A3B](https://freakyjolly.com/qwen4-35b-a3b-guide/)
- [llama.cpp PR #22673 : MTP](https://github.com/ggml-org/llama.cpp/pull/22673)
- [llama.cpp issue #22867](https://github.com/ggml-org/llama.cpp/issues/22867) et [#19712](https://github.com/ggml-org/llama.cpp/issues/19712) : vision et brouillon ensemble
- [Discussion mmproj + MTP](https://huggingface.co/plunderstruck/Qwen3.6-27B-MTP-ROCmFP4-GGUF/discussions/3)
