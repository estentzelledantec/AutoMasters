# AutoMasters — Client .NET MAUI d'Échange et de Cotation de Cartes Automobiles

Projet réalisé en binôme par **Ewenn** et **Maxime** (BTS SIO SLAM — 2ème année).

---

## 1. Présentation fonctionnelle et technique

**AutoMasters** est une application cliente multi-plateforme (**.NET 10 MAUI** pour **Android** et **Windows**) respectant strictement le patron **MVVM** (`Modeles`, `Vues`, `VuesModeles`, `Services`) et connectée en **HTTPS** ainsi qu'en **SignalR** à l'API officielle du Groupe 2 (`https://api-cartes-g2.fldsio.com/`).

Conformément aux exigences du cahier des charges, **le serveur est l'unique source de vérité** pour les cours, les raretés, les propriétés, les soldes, les réservations, l'exécution des ordres conditionnels et la validation des transactions :

- **Authentification sécurisée (`EF001–EF004`)** : Connexion via `POST /auth/login`, conservation chiffrée des jetons dans `SecureStorage`, renouvellement unique via `POST /auth/refresh` sur réponse `401`, et déconnexion propre fermant le flux SignalR et purgeant le cache de lecture privé.
- **Catalogue officiel (`EF010–EF014`, `RM001`, `RM002`)** : Grille 2 colonnes consommant `GET /cards` avec recherche textuelle (annulation des requêtes obsolètes via `CancellationTokenSource`), filtrage par marque et par rareté, tri (`A-Z`, cours croissant/décroissant, rareté), pagination sans doublon et repli explicite sur le cache hors ligne en cas de coupure réseau (`REC14`).
- **Fiche carte & flux temps réel SignalR (`EF020–EF024`, `REC03`, `REC04`)** : Affichage fidèle des données `GET /cards/{id}`, courbe d'historique `GET /cards/{id}/quotes` sélectionnable (`5`, `10` ou `20` relevés), mise à jour immédiate (`< 2 s`) dès réception d'un événement `quote.updated` sur `/hubs/market` et signalement explicite en cas d'interruption du flux temps réel.
- **Place de Marché & Réservations (`EF030–EF034`, `RM004–RM006`)** : Publication (`POST /offers`), modification (`PATCH /offers/{id}`), retrait (`DELETE /offers/{id}`), réservation temporaire (`POST /offers/{id}/reservations`, `DELETE /reservations/{id}`) avec compte à rebours UTC et resynchronisation automatique à expiration (`REC08`), et achat immédiat (`POST /orders/buy`) protégé par en-tête `Idempotency-Key` et validé uniquement sur réception d'un `RecuTransaction` serveur contenant `transactionId`.
- **Ordres conditionnels serveur (`EF040–EF044`, `RM007`, `RM008`)** : Création, modification de seuil et annulation via `GET / POST / PATCH / DELETE /conditional-orders` sans aucun moteur d'exécution côté client, avec resynchronisation immédiate sur conflit `409` (`REC10`).
- **Portefeuille, Cadeaux & Journal d'activité (`EF050–EF064`, `RM009–RM012`)** : Valorisation officielle, solde liquide et plus/moins-values issus de `GET /portfolio` (gestion propre des coûts nuls/absents), dons irréversibles via `POST /gifts` après confirmation, et historique combinant `GET /transactions`, `GET /notifications` et `PATCH /notifications/{id}/read`.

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
La suite xUnit vérifie de manière déterministe (sans dépendre d'un réseau externe grâce à `GestionnaireHttpSimule`) :
- la précision `decimal` sans altération des cours (`RM001`, `RM012`), les calculs de portefeuille gagnant/perdant/coût nul/vide (`REC11`) et l'expiration des réservations (`REC08`),
- les réponses HTTP `200`, `400`, `401` (renouvellement `/auth/refresh` réussi ou expiré `REC15`), `403`, `404`, `409` (`OFFER_NOT_AVAILABLE`, `ORDER_ALREADY_EXECUTED`), `422` (`INSUFFICIENT_FUNDS`), `429`, `500`, ainsi que les pertes réseau, délais dépassés, JSON malformés, le refus de HTTP en clair et l'idempotence (`RM005`, `RM006`),
- les ViewModels et la réactivité temps réel SignalR (`REC02`, `REC03`, `REC04`, `REC09`, `REC10`, `REC12`, `REC13`, `REC14`).

---

## 3. Configuration API et comptes de démonstration

- **URL de base HTTPS** : `https://api-cartes-g2.fldsio.com/` (configurable par injection dans le constructeur de `ServiceAPI`, qui refuse toute adresse distante HTTP non chiffrée).
- **Hub temps réel SignalR** : `https://api-cartes-g2.fldsio.com/hubs/market` (`quote.updated`, `offer.updated`, `reservation.updated`, `order.executed`, `gift.received`).
- **Comptes étudiants de démonstration** : `alice`, `bob`, `charlie`.
  *(Conformément à `ENF011` et à la section 12, aucun mot de passe ni jeton secret n'est stocké dans le dépôt Git.)*

---

## 4. Structure du dépôt

- `AutoMasters/` : Projet client `.NET MAUI` multi-ciblé (`net10.0`, `net10.0-android`, `net10.0-windows10.0.19041.0`)
  - `Modeles/` : Modèles métier typés `decimal` et horodatages UTC convertis en heure locale (`Carte`, `PointCotationMarche`, `CartePossedee`, `Portefeuille`, `Offre`, `OrdreConditionnel`, `RecuTransaction`, `TransactionActivite`, `DemandeConnexion`, `ReponseConnexion`, `ErreurApi`).
  - `Services/` : Contrats injectables `IServiceAPI` / `IServiceTempsReel` et implémentations `ServiceAPI` / `ServiceTempsReel`.
  - `VuesModeles/` : ViewModels MVVM découplés de l'interface (`CommunityToolkit.Mvvm`).
  - `Vues/` : 8 pages XAML utilisant exclusivement des `DataTrigger` pour le style dynamique.
  - `Platforms/Android/` & `Platforms/Windows/` : Manifestes et points d'entrée natifs (`usesCleartextTraffic="false"` sur Android).
- `AutoMasters.Tests/` : Projet de tests automatisés xUnit (`ModelesEtReglesMetierTests`, `ServiceApiTests`, `VuesModelesEtTempsReelTests`, `GestionnaireHttpSimule`).
- `Preparation_Oral_Ewenn_Maxime.html` : Dossier technique complet (répartition 50/50 de l'oral, diagrammes UML §8–9, dictionnaire de données, sécurité §12, matrice de traçabilité et feuille de recette `REC01–REC15`).

---

## 5. Particularité documentée de l'API externe (§2.3)

- Le schéma OpenAPI officiel (`/openapi/v1.json`) expose les offres par carte via `GET /cards/{id}/offers` (ainsi que le compteur `offersCount` sur `GET /cards`) plutôt qu'une route globale unique `GET /offers`. Pour afficher la place de marché complète sans jamais détourner d'autre point de terminaison, `ServiceAPI.RecupererOffresAsync()` interroge `GET /cards/{id}/offers` avec concurrence bornée sur les cartes ayant des offres actives et se resynchronise automatiquement sur réception des événements SignalR `offer.updated` et `reservation.updated`.
