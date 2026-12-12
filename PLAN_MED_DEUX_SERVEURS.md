# Plan — Med à deux serveurs (Gemma sur la 5060 Ti, Qwen sur la V100)

Ouvert le 02/11/2026. Rien de codé. Chantier prévu le 03/11, après la pile CR2032.
C'est l'étape 4 du §7 de [PLAN_MOTEUR_LLM_LOCAL.md](PLAN_MOTEUR_LLM_LOCAL.md) ; le journal reste tenu là-bas.

## 1. Le but, en une phrase

Chaque modèle reste chargé sur sa carte : plus de bascule Gemma ↔ Qwen, Qwen plus rapide, Élise jamais coupée par Qwen.

| Carte | Modèle(s) | Programme llama.cpp | Rôle |
|---|---|---|---|
| **5060 Ti** (`GPU-839ce901-…`) | Gemma 4 12B QAT + MTP, voix Kyutai ; **Qwen3-VL 8B en bascule** pour la vision | build CUDA 13.1 de Med (`C:\Users\nair\llama.cpp\build\bin\Release\llama-server.exe`) | tâches rapides, Élise, lecture d'images |
| **V100** (`GPU-027a905f-9c29-771c-467a-fd71def2dae5`) | Qwen3.8-27B IQ4_XS + MTP, **en permanence** | `N:\llama-cuda124-v100\llama-server.exe` (CUDA 12.4, sm_70) | synthèses, courriers personnalisés, raisonnement |
| **3050** | Whisper | — | écran + dictée, inchangé |

## 2. Ce qui est déjà mesuré (ne pas refaire)

- Qwen sur la V100 : **35,4 t/s sans MTP, 51,5 avec MTP** (contre 28 et 40 sur la 5060 Ti).
- **Contexte de Qwen sur la V100 : 24 576 avec MTP.** 32 768 plante (`CUDA out of memory`, cudaGraphInstantiate).
- Charge longue de 15 min sur la V100 : 57 °C au plus, aucun ralentissement.
- La V100 est en mode TCC : invisible dans le Gestionnaire des tâches, la suivre avec `nvidia-smi`.
- Il faut `CUDA_DEVICE_ORDER=PCI_BUS_ID` + `CUDA_VISIBLE_DEVICES=<UUID>` pour chaque serveur (déjà fait par `AppliquerCarteGraphique`).

## 3. La vision : bascule sur la 5060 Ti (décidé le 02/11/2026)

Qwen3-VL 8B (Q8_0 8,1 Go + mmproj 1,1 Go) ne tient à côté d'aucun modèle principal. Il **prend la place de Gemma sur la 5060 Ti** le temps d'une lecture, puis Gemma revient.

Pourquoi pas sur la V100 : il faudrait décharger Qwen 27B (12,6 Go, le plus long à recharger) et couper une synthèse en cours. La vision est occasionnelle (scan, capture d'agenda) ; les synthèses sont longues : c'est elles qu'on protège.

**À mesurer :** la voix Kyutai peut-elle rester chargée à côté de Qwen3-VL si on réduit son contexte (32 768 → 8 192 pour les images) ? Si oui, Élise continue de parler pendant une lecture ; si non, elle se tait le temps de la lecture (comme aujourd'hui).

## 4. Le code concerné (relevé le 02/11/2026)

Aujourd'hui tout est **un seul serveur statique** :
- `Services/LLM/LlamaCppServerManager.cs` : `Port = 8899` constant, `BaseUrl`, `CurrentProfile` / `RunningProfile` uniques, `EnsureRunningAsync(forVision)`, `EtatChange`, veille 2 h, `AvantChargement` (crochet de la voix), `AppliquerCarteGraphique` (lit `LlamaCppGpuUuid`), chemin de l'exe (lit `LlamaCppExePath`).
- `Services/LLM/LlamaCppModelProfile.cs` : profils Gemma, Qwen, Swift, Qwen3-VL ; `VisionProfile`.
- `Services/LLM/LlamaCppProvider.cs` : appelle `LlamaCppServerManager.BaseUrl` (texte l. 163 et 290, vision l. 389).
- `Services/LLM/LLMServiceFactory.cs`, `LlamaCppPrelecture.cs`.
- `Services/Voice/KyutaiVoixServeur.cs` : `AvantChargement` arrête Kyutai avant un modèle non-Gemma ; lit aussi `LlamaCppGpuUuid`.
- `AppSettings.cs` : `LlamaCppExePath`, `LlamaCppGpuUuid` (uniques).
- Interface : `MainWindow.LLM.cs` (voyant), `Views/Pilotage/LlamaServerControl.xaml.cs`, `ViewModels/Restitutions/RestitutionEditorViewModel.Moteur.cs` (change `CurrentProfile`), `MainWindow.xaml.cs` l. 215 (Gemma au démarrage), `App.xaml.cs` l. 136.
- Autres appelants de `BaseUrl` / du serveur à passer en revue : `FocusMedViewModel`, `MedAvatarService`, `RegenerationService`, `FormulaireAssistantService`, `EcoleAnnuaireService`, `VpsGroupService`, `PilotageAgentService`, `GlmOcrService`, `OpenAIService`.

## 5. Les étapes

### Étape 0 — Surveillance des cartes dans le bandeau (demandé le 03/11/2026, à faire en premier)
- Dans le bandeau du haut, à côté du choix du modèle (place vide repérée par le médecin) : **deux pastilles moteur**, une par carte, chacune avec son état (prêt / chargement / veille / absent) et la **température du GPU** correspondant (5060 Ti, V100 ; la 3050 en option).
- Lecture des températures par **NVML** (`nvml.dll`, livrée avec le pilote) plutôt qu'en lançant `nvidia-smi` toutes les quelques secondes ; repérage des cartes par UUID. Rafraîchissement ~5 s.
- Couleur : vert < 70 °C, orange 70-84 °C, rouge ≥ 85 °C (seuil d'arrêt utilisé pendant les essais). Pour la V100, afficher aussi la température de la mémoire HBM (c'est elle qui avait chauffé le 01/11).
- Utile tout de suite : avant même les deux serveurs, la pastille V100 montre si la carte est vue (pile, Above 4G) et si elle chauffe.
- Au départ, la pastille V100 affiche « libre » ; elle prendra l'état de son serveur à l'étape 2.
- **Codé le 03/11/2026** : `Services/Systeme/SurveillanceGpu.cs` (NVML), `MainWindow.Cartes.cs`, pastilles au-dessus du sélecteur dans `MainWindow.xaml`, réglage `LlamaCppV100GpuUuid` (posé dans appsettings.json). Lecture vérifiée sur les trois cartes (V100 : GPU 25 °C, HBM 23 °C ; carte absente → « absente »). Piège : la température HBM (champ NVML 82) ne revient qu'en passant `nvmlFieldValue_t` en octets bruts. **Reste à voir dans Med** au prochain redémarrage.

### Étape 1 — Réglages par carte (sans effet tant que l'étape 2 n'est pas faite)
- Dans `AppSettings` : une **deuxième « place »** : `LlamaCppV100ExePath`, `LlamaCppV100GpuUuid`, `LlamaCppV100Port` (8898), plus un interrupteur `LlamaCppDeuxServeurs` (faux par défaut = **bouton de secours**, retour à l'ancien fonctionnement).
- Chaque profil dit sur quelle place il tourne : Qwen 27B (et Swift) → V100 ; Gemma et Qwen3-VL → 5060 Ti.
- Le contexte de Qwen sur la V100 vaut 24 576 (réglage par profil existant `LlamaCppProfileSettings`).

### Étape 2 — Deux gestionnaires au lieu d'un
- Transformer `LlamaCppServerManager` (statique) en **une instance par place** (port, exe, UUID, profil chargé, état, process, veille, journal), en gardant une façade statique pour ne pas casser les appelants.
- `EnsureRunningAsync(profil)` choisit la place du profil et ne touche **que** cette place.
- Les deux places partagent le contrôle de la RAM (`--no-mmap` reste ; vérifier qu'on ne charge pas les deux en même temps au démarrage → les charger **l'un après l'autre**).
- Corriger le principe acquis « jamais deux llama-server en même temps » du §4 de PLAN_MOTEUR_LLM_LOCAL.md : il devient « jamais deux serveurs **sur la même carte**, jamais un modèle réparti sur deux cartes ».

### Étape 3 — L'aiguillage
- `LlamaCppProvider` envoie chaque requête à l'URL de la place de son profil (plus de `BaseUrl` unique).
- Choisir Qwen pour une synthèse **ne décharge plus Gemma** ; `RestitutionEditorViewModel.Moteur` et `LLMServiceFactory` ne font plus de bascule.
- Passer en revue les autres appelants (§4) un par un.

### Étapes 1 à 3 — codées le 03/11/2026
- `Services/LLM/LlamaCppServeur.cs` : l'ancien gestionnaire statique devenu une classe à instancier (un process, un port, une carte, un état, une veille par serveur). Plafond de contexte par carte (24 576 sur la V100). L'interrupteur de raisonnement ne redémarre plus un modèle qui ne raisonne pas (Gemma). Un serveur ne tue jamais celui de l'autre carte comme « orphelin ».
- `Services/LLM/LlamaCppServerManager.cs` : l'aiguilleur, mêmes noms qu'avant pour les appelants. `Principal` (5060 Ti, port 8899) et `V100` (port 8898, null en mode un seul serveur). Qwen et Swift-Qwen → V100 ; Gemma et Qwen3-VL → principale. `EnsureRunningAsync`, `BaseUrl`, `SuivreRequete` vont au serveur du modèle sélectionné ; la vision va toujours à la principale (`VisionBaseUrl`, `SuivreRequete(vision: true)`). `Stop()` arrête tout ; `ArreterServeurTexte()` (Restitution, Pilotage « redémarrer ») n'arrête que le serveur concerné. `PrechargerAutreServeurAsync()` charge l'autre carte après le modèle d'ouverture.
- Réglages : `LlamaCppDeuxServeurs` (faux = bouton de secours), `LlamaCppV100ExePath`, `LlamaCppV100Port`, `LlamaCppV100Contexte`. Le mode est lu au démarrage de Med.
- Voix : `KyutaiVoixServeur` regarde `ProfilCartePrincipale` (Qwen sélectionné ne la chasse plus). Pré-lecture désactivée en mode deux serveurs.
- Pastilles : chacune suit son serveur.
- **Essai réel le 03/11** (programme de test, Med ouvert à côté, sans y toucher) : Qwen sur la V100 par le code de Med, prêt en 39,3 s (à froid depuis N:), 14,5 Go, **51,2 t/s**, `-c 24576`, arrêt propre ; le serveur Gemma de Med sur la 5060 Ti n'a pas bougé. llama.cpp b12032 de la V100 accepte toutes les options passées par Med.
- **Activé le 03/11/2026 à 9 h 28** (`LlamaCppDeuxServeurs: true`, sauvegarde `appsettings.json.avant-deux-serveurs.bak`). Démarrage de Med : Gemma prêt sur la 5060 Ti en 21,8 s (port 8899), puis Qwen prêt sur la V100 en 37,6 s (port 8898) ; deux llama-server, chacun sur son moteur ; V100 14,8 Go, 5060 Ti 7,6 Go. À valider à l'usage (courrier personnalisé, synthèse, Élise pendant que Qwen travaille).

### Étape 4 — Vision et voix
- La vision bascule Gemma ↔ Qwen3-VL sur la place 5060 Ti uniquement ; la V100 n'est jamais touchée.
- `KyutaiVoixServeur` : la règle « arrêter la voix avant un modèle non-Gemma » ne s'applique plus à Qwen 27B (autre carte). Elle reste pour Qwen3-VL selon la mesure du §3.

**Codée le 03/11/2026 :**
- **Mesure** (`mesure_voix_vision.ps1`, Med fermé) : page A4 de test à 1 800 px = 4 052 tokens d'image, 1 407 en sortie. Voix Kyutai seule 4,4 Go. Voix + Qwen3-VL en contexte 8 192 : pic 15,1 Go ; en **10 240 : pic 15,25 Go** sur 16,3, en lisant la page ET en prononçant une phrase en même temps. Retenu : 10 240.
- `LlamaCppServerManager.ContexteVisionAvecVoix = 10240`, passé à la carte principale pour toute lecture d'image en mode deux serveurs (plafond dans le code, pas dans le réglage modifiable depuis Pilotage).
- `KyutaiVoixServeur.PeutCohabiter` : Gemma, ou Qwen3-VL en mode deux serveurs. La voix n'est plus arrêtée par une lecture d'image.
- **Retour automatique de Gemma** : 20 s après la dernière image lue (les pages d'un même document passent sans recharger), la carte principale recharge Gemma (ou le modèle texte sélectionné s'il est sur elle). Essayé : Gemma prêt 39 s après la fin de la lecture (20 s d'attente + 19 s de chargement). Avant : 4 min, au hasard de la demande suivante.
- Petit défaut connu : pendant l'arrêt d'un modèle, la pastille peut montrer « prêt » sans nom de modèle quelques secondes.

### Étape 4 bis — Repli automatique sur Qwen (demandé par le médecin le 03/11/2026)
But : **toujours un moteur actif** pour Élise (et plus tard l'interne), Gemma restant le modèle par défaut.
- Une demande prévue pour Gemma part sur Qwen (V100) **si Gemma n'est pas prêt** : bascule vision en cours, chargement, veille, panne de la 5060 Ti.
- **Seulement si Qwen est libre.** Le serveur V100 tourne avec une seule place (`-np 1`) : si une synthèse est en cours, la demande attendrait derrière pendant des minutes. Dans ce cas, attendre le retour de Gemma (quelques dizaines de secondes) et qu'Élise le dise (« un instant »).
- Qwen en repli tourne **sans raisonnement** (réponses courtes, comme Gemma).
- Ne s'applique pas à la vision (seul Qwen3-VL lit les images) ni aux tâches qui exigent Gemma.
- Le sens inverse existe déjà : V100 absente → bouton de secours, Qwen sur la 5060 Ti.
- **À vérifier à l'usage :** la personnalité et les consignes d'Élise ont été réglées sur Gemma ; écouter quelques réponses d'Élise sur Qwen avant de valider. Qwen est un peu plus lent (51 t/s contre 95) : sans gêne pour des réponses courtes.
- Le voyant dit quand Élise répond par Qwen.

**Codée le 03/11/2026** : `LlamaCppServerManager.PreparerTexteAsync()` choisit le serveur UNE fois par demande (`RouteTexte`) ; `LlamaCppProvider` (ChatCoreAsync, ChatStreamAsync) envoie à `route.Serveur.BaseUrl` et coupe la réflexion en repli (`enable_thinking=false`). Corrige au passage un défaut ancien : une demande Gemma arrivant pendant une lecture d'image arrêtait le modèle de vision en pleine page. Essai par le code de Med (Med fermé) :
1. Gemma présent → Gemma, 1,4 s.
2. Modèle de vision en chargement, Qwen libre → **Qwen répond en 2,4 s**, sans réflexion ; le chargement de la vision n'est pas interrompu.
3. Lecture d'image en cours, Qwen occupé → la demande attend la fin de la lecture (6 s), puis Gemma est rechargé et répond : 28,4 s au total, lecture non coupée.
- **Pas fait** : qu'Élise dise « un instant » dans le cas 3 (aucun message pendant l'attente) ; l'indication du repli dans le voyant (seule la pastille V100 passe à « génère »).

### Étape 5 — Voyant et panneau Pilotage
- Le voyant montre **deux états** (5060 Ti / V100) ; le panneau Pilotage affiche et règle chaque place.
- Veille 2 h par place.

**Codée le 03/11/2026** (`Views/Pilotage/LlamaServerControl.Serveurs.cs`) : sous le bandeau du panneau Pilotage, le mode (un ou deux serveurs) puis une ligne par serveur — carte, port, état, modèle chargé (lecture d'image signalée), plafond de contexte de la carte, température GPU (et mémoire HBM), mémoire utilisée, consommation — avec ⟳ / ▶ et ⏻ propres à chaque serveur (redémarre sur son modèle habituel, `LlamaCppServerManager.ProfilTexteDe`). Le bandeau du haut précise la carte du modèle sélectionné. Chaque fiche de modèle dit sa carte et son plafond (24 576 sur la V100 ; 10 240 pour la vision, voix gardée). Compile ; **à voir dans Med**.

### ⚠ 03/11/2026 après-midi — V100 en panne mémoire, deux serveurs COUPÉS
- 12 h 15, 12 h 22, 12 h 27 : trois figements complets du PC (Kernel-Power 41), chaque fois que Med chargeait Qwen sur la V100. Le pilote signale **« HBM, Uncorrectable DRAM error in FBPA 11 subpartition 0 »** (adresses 0x177f5d720 ≈ 5,9 Go, puis 0x3fdeed7a0 / 0x3fded80a0 / 0x3fdedc080 ≈ 16 Go), puis « Dynamic Page Retirement: Fatal Error, unable to retire page » et « GPU Reset Required ». Le llama-server de la V100 s'arrête (0xc0000409) et Windows se fige.
- Toujours la même zone (FBPA 11, sous-partition 0) : défaut matériel probable d'une pile HBM (carte d'occasion), un mauvais contact thermique n'est pas exclu. Au repos, après redémarrage : 28 °C, compteurs ECC et pages retirées à 0 (rien n'a été enregistré).
- **Bouton de secours activé à 12 h 3x** : `LlamaCppDeuxServeurs: false` (sauvegarde `appsettings.json.avant-secours-v100.bak`). Med revient à un seul serveur sur la 5060 Ti ; la V100 n'est plus que lue par la pastille (NVML, sans risque).
- **Même sans Med sur la V100**, trois autres figements (12 h 41, 12 h 45, 13 h 21) et de nouvelles erreurs HBM à 13 h 20 et 13 h 23, juste après un démarrage : le pilote les trouve en initialisant la carte. Depuis 13 h 23 le 03/11, la V100 a **disparu du bus** (Gestionnaire de périphériques : CM_PROB_PHANTOM, absente de nvidia-smi). Relevé le 05/11. → Carte à retirer du PC avant le prochain redémarrage, et à renvoyer.
- Ne pas réactiver avant un test mémoire de la V100 (qui figera le PC s'il trouve l'erreur) et une décision sur un retour au vendeur.

### ✅ 11/12/2026 — Nouvelle V100 montée et testée
- Carte renvoyée ; une autre V100 SXM2 16 Go montée le 11/12 (01:00.0, PCIe 3.0 x4, TCC), UUID **`GPU-d59575ad-992a-e787-d7d5-d2a8dfc7bce8`**, série 0323217080135.
- Piège : le pilote **Data Center 581.80** avait disparu du magasin de pilotes (seul le GeForce 581.80 restait), d'où une « erreur d'installation » de la carte. Réinstallé à la main par le Gestionnaire de périphériques depuis `N:\PosteTravail\Desktop\pilote carte\581.80-data-center-...\Display.Driver`.
- Au repos : ECC 0, pages retirées 0, 25 °C. `LlamaCppV100GpuUuid` mis à jour (copie `appsettings.json.avant-nouvelle-v100.bak`).
- **Test de charge 60 min** (llama-server V100, Qwen IQ4_XS, MTP n-max 3, `-c 24576`, cache q8_0, 237 requêtes de ~9 000 tokens) : **47,4 t/s** en moyenne (40,7-52,2), 1 530 MHz sans baisse, puce 55 °C et HBM 60 °C au plus (stables au bout de 7 min), 15,2 Go, **ECC 0, aucune erreur du pilote**.
- **Deux serveurs réactivés le 11/12 au soir** sur feu vert du médecin (`LlamaCppDeuxServeurs: true`, copie `appsettings.json.avant-reactivation-deux-serveurs.bak`). Vision inchangée : bascule sur la 5060 Ti (§3).
- **Premier usage dans Med, 11/12 à 19 h 11** : Gemma chargé sur la 5060 Ti, puis Qwen sur la V100. Une réponse longue de Qwen (~2 650 tokens) à **67-69 t/s**, MTP accepté à 79 % (longueur moyenne 3,38), contre ~40 t/s pour Qwen sur la 5060 Ti seule. Aucune erreur du pilote ; V100 retombée à 25 °C après la fermeture de Med. Le médecin juge l'essai réussi.
- **À surveiller les premières semaines** : la pastille V100 (attendu 50-60 °C en charge) ; au moindre figement, relire tout de suite `nvidia-smi -q -d ECC,PAGE_RETIREMENT` et le journal `nvlddmkm`. Garder l'emballage jusqu'à la fin du délai de retour.
- **Reste l'étape 6 à l'usage réel** : un scan lu par vision avec le retour automatique de Gemma, Élise qui répond pendant ce temps (repli sur Qwen), une synthèse sur Qwen sans chargement.

### Étape 6 — Vérification
- Compiler (`dotnet build medcompagnio2.sln`).
- Lancer Med : les deux serveurs démarrent, l'un après l'autre ; `nvidia-smi` montre Gemma sur la 5060 Ti et Qwen sur la V100.
- Une note → Gemma, une synthèse → Qwen, sans aucun déchargement.
- Une lecture d'image → bascule sur la 5060 Ti seulement, mesurer le temps de bascule (modèles sur N:).
- Mesurer la RAM utilisée avec les deux serveurs chargés.
- Couper l'interrupteur `LlamaCppDeuxServeurs` : Med revient à l'ancien fonctionnement.

## 6. Précautions

- **Période d'essai en cours** (courriers, réveil, vision) : ce chantier a été demandé par le médecin le 02/11/2026 ; ne rien ajouter d'autre en passant.
- Faire le chantier **après le changement de pile** (Above 4G à vérifier) ; les essais à l'usage, après le remontage dans le châssis ouvert (livraison ~05/11).
- Si la V100 disparaît (pile, redémarrage à chaud), Med doit le dire clairement et pouvoir repasser Qwen sur la 5060 Ti par le bouton de secours.
