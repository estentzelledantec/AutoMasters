# AutoMasters — Application .NET MAUI de Collection et d'Échange de Cartes Automobiles

Projet réalisé en binôme par **Ewenn** et **Maxime** (BTS SIO SLAM 2ème année).

---

## 1. Présentation du projet
**AutoMasters** est une application cliente **.NET MAUI** respectant l'architecture **MVVM** (`Modeles`, `Vues`, `VuesModeles`, `Services`) connectée en HTTPS à l'API REST du Groupe 2 (`https://api-cartes-g2.fldsio.com/`).

Elle permet de :
- S'authentifier avec conservation sécurisée du jeton JWT dans `SecureStorage` et renouvellement automatique (`/auth/refresh`).
- Consulter, rechercher, filtrer par rareté et trier (A-Z, prix croissant/décroissant, rareté) un catalogue paginé de **300 voitures**.
- Consulter la fiche détaillée d'un véhicule, sa courbe d'évolution du cours en direct (`/cards/{id}/quotes`) sur plusieurs périodes et ses offres actives.
- Gérer son **Garage** (Patrimoine, Portefeuille liquide en Jetons où `1 Jeton = 1 000 €`, coût d'acquisition, plus/moins-value en valeur et en `%`), ouvrir des **Boosters** de 3 cartes, revendre instantanément un véhicule au concessionnaire à **50 % de sa valeur marché (`prix / 2`)**, ou **offrir une voiture en cadeau** à un autre joueur.
- Mettre en vente aux **Enchères chronométrées** (`5 min`, `10 min`, `30 min`, `1 h`, `12 h`), placer des mises et surenchères (avec **prolongation automatique de +30 secondes** si une surenchère tombe dans les 30 dernières secondes), réserver temporairement une voiture (15 minutes) et synchroniser le **Marché** en direct entre plusieurs PC.
- Programmer des **Ordres Automatiques** d'achat (`cours ≤ seuil`) et de vente (`cours ≥ seuil`), et suivre toutes les opérations dans l'onglet **Activité**.

---

## 2. Prérequis et lancement
- **Environnement** : Visual Studio 2022 / 2026 avec la charge de travail **.NET Multi-platform App UI (.NET MAUI)** (.NET 10).
- **Ouverture** : Ouvrir le fichier `AutoMasters.slnx` dans Visual Studio.
- **Exécution** : Sélectionner la cible **Windows Machine** (ou un émulateur Android) puis cliquer sur **Démarrer** (ou exécuter `dotnet build AutoMasters.slnx` en ligne de commande).

---

## 3. Comptes de démonstration
L'application utilise les comptes étudiants fournis par l'enseignant sur le serveur API du Groupe 2 :
- `alice`
- `bob`
- `charlie`

*(Conformément aux règles de sécurité du cahier des charges, aucun mot de passe ni jeton secret n'est stocké en clair dans le dépôt Git.)*

---

## 4. Architecture du code
- `AutoMasters/Modeles/` : Classes métier et objets JSON (`Carte`, `CartePossedee`, `Offre`, `OrdreConditionnel`, `Portefeuille`, `Booster`, `TransactionActivite`, `DemandeConnexion`, `ReponseConnexion`, `ErreurApi`).
- `AutoMasters/Vues/` : Interfaces graphiques 100 % en XAML avec `DataTrigger` (aucun code visuel ni couleur dans les classes C#).
- `AutoMasters/VuesModeles/` : Logique de présentation avec `CommunityToolkit.Mvvm` (`[ObservableProperty]`, `[RelayCommand]`).
- `AutoMasters/Services/ServiceAPI.cs` : Client HTTP centralisé, gestion des erreurs, stockage sécurisé JWT et synchronisation temps réel.

---

## 5. Limitations connues et choix techniques
- Certains points de terminaison secondaires du serveur de démonstration n'étant pas exposés globalement (comme la liste globale de toutes les offres inter-joueurs), `ServiceAPI` assure une synchronisation automatique toutes les 2,5 secondes via l'API distante afin que plusieurs postes connectés voient instantanément les ventes, réservations, ordres et cadeaux.
