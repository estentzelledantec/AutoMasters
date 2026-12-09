# AutoMasters — Client .NET MAUI d'Échange et de Cotation de Cartes Automobiles

Projet réalisé en binôme par **Ewenn** et **Maxime** (BTS SIO SLAM — 2ème année).

---

## 1. Présentation fonctionnelle et technique

**AutoMasters** est une application cliente multi-plateforme (**.NET 10 MAUI** pour **Android** et **Windows**) respectant strictement le patron **MVVM** (`Modeles`, `Vues`, `VuesModeles`, `Services`) et connectée en **HTTPS** ainsi qu'en **SignalR** à l'API officielle du Groupe 2 (`https://api-cartes-g2.fldsio.com/`).

Conformément aux exigences du cahier des charges, **le serveur est l'unique source de vérité** pour les cours, les raretés, les tirages de boosters, les propriétés, les soldes, les réservations, l'exécution des ordres conditionnels et la validation des transactions :

- **Authentification sécurisée & Inscription (`EF001–EF004`)** : Connexion via `POST /auth/login` et création de compte joueur via `POST /auth/register` (dotation serveur de 25 000 € + 1 carte + 3 boosters), conservation chiffrée des jetons dans `SecureStorage`, renouvellement unique via `POST /auth/refresh` sur réponse `401`, et déconnexion propre fermant le flux SignalR et purgeant intégralement les caches privés.
- **Catalogue officiel & Cache partagé (`EF010–EF014`, `RM001`, `RM002`, `REC02`)** : Grille 2 colonnes consommant `GET /cards` avec recherche textuelle annulable (`CancellationTokenSource`), filtres explicites combinables **Marque + Modèle + Rareté** (sélecteurs dédiés `MarquesDisponibles` et `ModelesDisponibles` synchronisés), tri (`A-Z`, cours croissant/décroissant, rareté), pagination strictement sans doublon, mise à jour des cotations en mémoire et repli explicite sur le cache hors ligne en cas de coupure réseau (`REC14`).
- **Fiche carte & Flux temps réel SignalR (`EF020–EF024`, `REC03`, `REC04`)** : Affichage fidèle des données `GET /cards/{id}`, courbe d'historique `GET /cards/{id}/quotes` sélectionnable (`5`, `10` ou `20` relevés), mise à jour immédiate (`< 2 s`) en mémoire dès réception d'un événement `quote.updated` sur `/hubs/market` et signalement explicite en cas d'interruption du flux temps réel.
- **Boosters gratuits officiels côté serveur (`GET /boosters`, `POST /boosters/open`, `booster.opened`)** : Stock personnel de 3 boosters gratuits rechargés par le serveur (1 toutes les 30 minutes, compte à rebours local calculé depuis `serverTime` et `rechargeInSeconds` sans appel API chaque seconde), ouverture sans corps de requête protégée par une clé `Idempotency-Key` liée au compte (conservée sur perte réseau, `429` ou `500`), animation interactive de révélation des 3 exemplaires tirés par le serveur (`acquisitionCost = 0`), actualisation unique de `GET /portfolio` et `GET /boosters`, écoute de l'événement privé `booster.opened` et isolation stricte entre comptes (`alice` / `bob`).
- **Place de Marché à la demande & Réservations (`EF030–EF034`, `RM004–RM006`)** : Chargement des offres à la demande uniquement pour le petit lot affiché (8 cartes max, concurrence plafonnée à 3), publication (`POST /offers`), modification (`PATCH /offers/{id}`), retrait (`DELETE /offers/{id}`), réservation temporaire (`POST /offers/{id}/reservations`, `DELETE /reservations/{id}`) avec compte à rebours UTC (`REC08`), et achat immédiat (`POST /orders/buy`) protégé par `Idempotency-Key` et validé uniquement sur réception d'un `RecuTransaction` serveur contenant `transactionId`.
- **Ordres conditionnels serveur (`EF040–EF044`, `RM007`, `RM008`)** : Création, modification de seuil et annulation via `GET / POST / PATCH / DELETE /conditional-orders` sans aucun moteur d'exécution côté client, avec resynchronisation immédiate sur conflit `409` (`REC10`).
- **Portefeuille, Cadeaux & Journal d'activité (`EF050–EF064`, `RM009–RM012`)** : Valorisation officielle, solde liquide et plus/moins-values issus de `GET /portfolio` (gestion propre des coûts nuls/absents), dons irréversibles via `POST /gifts` après confirmation, et historique combinant `GET /transactions`, `GET /notifications` et `PATCH /notifications/{id}/read` (avec filtre `Boosters`).
- **Accessibilité & Ressources centralisées (`UX004`, `ENF009`)** : En-têtes `SemanticProperties.HeadingLevel="Level1"` sur les 8 pages, `SemanticProperties.Description` sur 100 % des champs/sélecteurs et boutons clés (vérifiés dans l'arbre `uiautomator` Android 14), et centralisation des textes partagés dans `Resources/Strings/TextesApplication.resx` (`TextesApplication.cs`) avec formats locaux `fr-FR` et dates converties en fuseau local (`RM011`).
- **Gestion stricte de `HTTP 429` (`Retry-After`) & Cycle de vie des écrans** : Arrêt immédiat des lots en cours dès le premier `429 Too Many Requests`, suspension des nouveaux appels pendant la durée `Retry-After` (ou attente croissante `5s/10s/20s/30s`), conservation à l'écran des données précédentes avec mention *« Actualisation temporairement suspendue »*, et désabonnement systématique des écrans dans `OnDisappearing`.

---

## 2. Prérequis, compilation et lancement

### Prérequis
- **SDK .NET 10** (`10.0.x`)
- Charges de travail MAUI installées :
  ```powershell
  dotnet workload install maui-windows android
  ```

### Compiler l'ensemble de la solution (Windows, Android et bibliothèque testable)
```powershell
dotnet build AutoMasters.slnx
```

### Lancer sur Windows (bureau) ou Android (émulateur / appareil)
- **Sous Visual Studio 2022 / 2026** : Ouvrir `AutoMasters.slnx`, sélectionner la cible **Windows Machine** ou un **Émulateur Android (API 24+)** puis cliquer sur **Démarrer**.
- **En ligne de commande** :
  ```powershell
  # Compilation cible Windows
  dotnet build AutoMasters/AutoMasters.csproj -f net10.0-windows10.0.19041.0

  # Compilation cible mobile Android (génère l'APK signé de débogage)
  dotnet build AutoMasters/AutoMasters.csproj -f net10.0-android
  ```
- **Note réseau Émulateur Android sous Windows (WSL / réseau campus)** : Si l'icône Wi-Fi de l'émulateur Android affiche un `!` (DNS virtuel WSL récupéré à la place du DNS actif), lancer l'émulateur avec l'option `-no-snapshot-load -dns-server 8.8.8.8,1.1.1.1` (ou l'adresse DNS active de la carte réseau).

### Exécuter la suite de tests automatisés (`AutoMasters.Tests`)
```powershell
dotnet test AutoMasters.Tests/AutoMasters.Tests.csproj
```
La suite xUnit (**73 tests automatisés**) vérifie de manière déterministe via `GestionnaireHttpSimule` :
- la précision `decimal` sans altération des cours (`RM001`, `RM012`), les calculs de portefeuille gagnant/perdant/coût nul/vide (`REC11`), l'expiration des réservations (`REC08`), et la liste blanche stricte de `RecuTransaction.EstValideParServeur` refusant `pending`, `processing` et un statut absent (`RM005`),
- les réponses HTTP `200`, `400`, `401` (renouvellement `/auth/refresh` réussi ou expiré `REC15`), `403`, `404`, `409` (`OFFER_NOT_AVAILABLE`, `ORDER_ALREADY_EXECUTED`, `NO_BOOSTERS_AVAILABLE`, `BOOSTER_CATALOG_INCOMPLETE`), `422` (`INSUFFICIENT_FUNDS`, `INVALID_IDEMPOTENCY_KEY`), `429` (`Retry-After`), `500`, ainsi que les pertes réseau, délais dépassés, JSON malformés, le refus de HTTP en clair, l'idempotence (`RM005`, `RM006`) et la présentation claire des 4 états (*opération en cours*, *résultat inconnu*, *refus serveur* et *succès confirmé*),
- le contrat serveur des **Boosters** (`GET /boosters`, `POST /boosters/open` sans corps, reprise après perte réseau avec la même clé d'idempotence sans double consommation et isolation complète **Alice → Bob** sur tous les ViewModels et caches),
- la sobriété réseau sur un **catalogue simulé de 300 cartes**, la navigation rapide sur les 5 onglets, 50 cotations temps réel, la suspension mobile en arrière-plan (`App.xaml.cs`, `ENF010`) et la pause `429 Retry-After` conservant les données affichées,
- le scénario **`REC02`** avec les 3 filtres combinés (**Marque + Modèle + Rareté**) et pagination multi-pages sans doublon, l'exécution d'un ordre conditionnel **application fermée** (`REC09`), la vérification quantitative des seuils de performance (`< 300 ms` retour visuel, `< 3 s` écran, `< 2 s` événement temps réel), la restauration de session au relancement (`REC01`), la détection instantanée Wi-Fi (`ConnectivityChanged`, `REC04`/`REC14`), ainsi que la visibilité inter-comptes (`Bob → Charlie`), la réservation G2 sans champ `buyer` et le journal *Activité*.

Les **preuves complètes de recette réelle** (validation APK Android 14 avec captures `docs/preuves/`, versions exactes d'outillage, exécution des 5 parcours à 2 comptes contre l'API Groupe 2, mesures de performances et audit accessibilité) sont documentées dans [`RECETTE_PREUVES.md`](RECETTE_PREUVES.md).

---

## 3. Configuration API et comptes de démonstration

- **URL de base HTTPS** : `https://api-cartes-g2.fldsio.com/` (configurable par injection dans le constructeur de `ServiceAPI`, qui refuse toute adresse distante HTTP non chiffrée).
- **Hub temps réel SignalR** : `https://api-cartes-g2.fldsio.com/hubs/market` (`quote.updated`, `offer.updated`, `reservation.updated`, `order.executed`, `gift.received`, `booster.opened`).
- **Comptes étudiants de démonstration** : `alice`, `bob`, `charlie` (ou création d'un nouveau compte via `POST /auth/register`).
  *(Conformément à `ENF011` et à la section 12, aucun mot de passe ni jeton secret n'est stocké dans le dépôt Git.)*

---

## 4. Structure du dépôt

- `AutoMasters/` : Projet client `.NET MAUI` multi-ciblé (`net10.0`, `net10.0-android`, `net10.0-windows10.0.19041.0`)
  - `Modeles/` : Modèles métier typés `decimal` et horodatages UTC convertis en heure locale (`Carte`, `PointCotationMarche`, `CartePossedee`, `Portefeuille`, `Booster` / `StockBooster` / `CarteAttribueeBooster`, `Offre`, `OrdreConditionnel`, `RecuTransaction`, `TransactionActivite`, `DemandeConnexion`, `ReponseConnexion`, `ErreurApi`, `LimitationDebitApiException`).
  - `Services/` : Contrats injectables `IServiceAPI` / `IServiceTempsReel` et implémentations `ServiceAPI` / `ServiceTempsReel`.
  - `VuesModeles/` : 9 ViewModels MVVM découplés de l'interface (`CommunityToolkit.Mvvm`, dont `BoosterVueModele`).
  - `Vues/` : 8 pages XAML utilisant exclusivement des `DataTrigger` pour le style dynamique, dotées de `SemanticProperties.Description` (`UX004`) et gérant proprement `OnAppearing` / `OnDisappearing`.
  - `Resources/Strings/` : Ressources centralisées `TextesApplication.resx` et `TextesApplication.cs` (`ENF009`).
  - `Platforms/Android/` & `Platforms/Windows/` : Manifestes et points d'entrée natifs (`usesCleartextTraffic="false"` et `EmbedAssembliesIntoApk=true` sur Android).
- `AutoMasters.Tests/` : Projet de tests automatisés xUnit (**73 tests** : `ModelesEtReglesMetierTests`, `ServiceApiTests`, `VuesModelesEtTempsReelTests`, `BoostersEtLimitationDebitTests`, `GestionnaireHttpSimule`, `EnregistrementRequete`).
- `RECETTE_PREUVES.md` & `docs/preuves/` : Procédure reproductible, versions exactes d'outillage, preuves visuelles et logs de validation APK Android 14 (démarrage, connexion, restauration de session `REC01`), traces des 5 parcours réels à deux comptes, mesures de performances (`< 300 ms`, `< 3 s`, `< 2 s`) et contrôle d'accessibilité.
- `docs/Dossier_Technique_AutoMasters.html` : Dossier technique officiel aligné sur le code livré (diagrammes UML §8–9, dictionnaire de données, sécurité §12, décisions d'architecture ADR, matrice de traçabilité, feuille de recette `REC01–REC15` et guide utilisateur).

---

## 5. Particularité documentée de l'API externe & Sobriété réseau (§2.3)

- Le schéma OpenAPI officiel (`/openapi/v1.json`) expose les offres par carte via `GET /cards/{id}/offers` plutôt qu'une route globale unique `GET /offers`. Afin d'éviter tout balayage massif d'un catalogue de 300 cartes et toute rafale HTTP :
  1. `MarcheVueModele` charge uniquement le petit lot de cartes affiché à l'écran (`8` cartes maximum par tranche, concurrence limitée à `3`) et `OrdresVueModele` n'interroge que les cartes engagées du portefeuille de l'utilisateur.
  2. Les variations de cours (`quote.updated`) mettent à jour les prix uniquement en mémoire sans jamais recharger les offres, tandis que le catalogue, le portefeuille et les offres récemment lues sont partagés en cache entre écrans.
  3. Dès réception d'un code `429 Too Many Requests`, le lot en cours s'interrompt immédiatement, les nouveaux appels sont suspendus pendant la durée `Retry-After` et l'interface conserve les dernières données valides à l'écran.

---

## 6. Protocole de démonstration sur appareil (2 comptes + interruption réseau)

1. **Inscription & dotation initiale (Compte A)** : depuis `ConnexionPage`, cliquer sur *Créer un compte joueur*, inscrire un compte neuf (`POST /auth/register`) et vérifier dans *Garage* : **`25 000 €` + `1` carte offerte + `3/3` boosters**.
2. **Interruption réseau & reprise idempotente d'un booster** : couper le Wi-Fi / activer le mode avion sur l'appareil → vérifier l'affichage immédiat *Hors ligne / Flux interrompu* (`REC04`, `REC14`) → cliquer sur *Ouvrir un booster* → constater l'état **`❓ Résultat inconnu`** avec conservation de la clé `Idempotency-Key` et mention *Reprise d'ouverture en attente* → rétablir le Wi-Fi → relancer *Ouvrir un booster* → vérifier que **1 seul booster** a été consommé (`2/3` restants) et que les **3 nouvelles cartes** apparaissent dans le *Garage* (`4` cartes au total).
3. **Mise en vente par le Compte A** : sur une des 3 cartes du booster, cliquer sur *Mettre en vente*, fixer un prix (ex. `500 €`), confirmer (`UX006`) et vérifier l'alerte *« Offre publiée — en attente d'un acheteur »*.
4. **Changement de compte & achat par le Compte B** : depuis *Activité → Déconnexion* (vérifier la purge immédiate des caches et de tout état du Compte A), connecter ou inscrire le **Compte B** (sur le même appareil ou un second appareil) → vérifier que le Compte B a ses propres `3/3` boosters et aucune donnée du Compte A → aller dans *Marché*, réserver ou acheter la carte du Compte A (`POST /orders/buy`) et vérifier le reçu officiel (`#transactionId`).
5. **Vérification des soldes, de la propriété et du relancement (`REC01`)** : contrôler les soldes (`+500 €` pour le vendeur, `-500 €` pour l'acheteur) et le transfert effectif de l'exemplaire dans les deux garages, puis fermer et relancer l'application pour constater la restauration automatique de la session (`SecureStorage`).
