# Preuves de Recette, Performances, Accessibilité & Validation APK Android — AutoMasters

Campagne de recette exécutée le **08/12/2026** contre l'API officielle du Groupe 2 (`https://api-cartes-g2.fldsio.com/`) et son hub SignalR (`/hubs/market`), en complément des **73 tests automatisés xUnit** (`dotnet test`).

---

## 1. Versions d'outillage & procédure reproductible de validation APK Android

### Versions exactes utilisées
| Composant | Version mesurée |
| --- | --- |
| SDK .NET | `10.0.402` |
| Charge de travail MAUI Android | `android 36.1.118/10.0.100` (VS `18.11.12306.390`) |
| Charge de travail MAUI Windows | `maui-windows 10.0.110/10.0.100` |
| `Microsoft.Maui.Controls` | `10.0.20` (`MauiXamlInflator=SourceGen`) |
| `CommunityToolkit.Mvvm` | `8.4.2` |
| `Newtonsoft.Json` | `13.0.4` |
| `Microsoft.AspNetCore.SignalR.Client` | `10.0.15` |
| Android Debug Bridge (`adb`) | `1.0.41` (Platform-Tools `36.0.0-13206524`) |
| Android Emulator | `35.5.10.0` (`build_id 13402964`) |
| Appareil / Cible de validation | `sdk_gphone64_x86_64` — **Android 14 (API 34)** (`pixel_6_pro_-_api_34_0`, `minSdk 24`) |
| APK signé final | `fr.fldsio.automasters-Signed.apk` (`16 468 624` octets, `EmbedAssembliesIntoApk=true`) |
| Empreinte SHA-256 de l'APK | `52A0E0505DFB99FD7075D7EB02642550C2324943319AB20E1B7C02A8A654E7D3` |

### Procédure reproductible (build, installation, connexion et restauration `REC01`)
```powershell
# 1. Compiler l'APK Android Release signé (0 erreur, 0 avertissement)
dotnet build AutoMasters/AutoMasters.csproj -c Release -f net10.0-android -p:RuntimeIdentifier=android-x64 -p:RunAOTCompilation=false -v minimal

# 2. Installer l'APK sur l'appareil / émulateur Android
adb install -r AutoMasters\bin\Release\net10.0-android\android-x64\fr.fldsio.automasters-Signed.apk

# 3. Démarrage propre (données effacées) et vérification de l'absence de crash
adb shell pm clear fr.fldsio.automasters
adb logcat -b crash -c
adb shell monkey -p fr.fldsio.automasters -c android.intent.category.LAUNCHER 1
adb shell pidof fr.fldsio.automasters
adb logcat -b crash -d

# 4. Après authentification sur ConnexionPage, tuer complètement le processus puis relancer à froid (REC01)
adb shell am force-stop fr.fldsio.automasters
adb shell monkey -p fr.fldsio.automasters -c android.intent.category.LAUNCHER 1
adb shell pidof fr.fldsio.automasters
adb logcat -b crash -d
```

### Preuves observées sur Android 14 (API 34)
1. **Démarrage à froid (`pm clear`)** : lancement réussi (`PID 6017`, `0` ligne de crash dans `logcat -b crash -d`), affichage de `ConnexionPage` avec les libellés d'accessibilité actifs dans `uiautomator`.
2. **Authentification sur appareil** : saisie du compte `apk_val_1208152708` → `POST /auth/login` → bascule directe vers `CataloguePage` et sauvegarde chiffrée du JWT dans le Keystore Android (`SecureStorage.Default`).
3. **Restauration automatique de session (`REC01`)** : après arrêt complet du processus (`adb shell am force-stop fr.fldsio.automasters`, `pidof` vide) puis relance à froid (`PID 6273`, **`0` crash**), `ConnexionVueModele.TenterRestaurationSessionAsync()` restaure automatiquement la session et ouvre directement **`CATALOGUE OFFICIEL` (`300 véhicules officiels · Flux serveur actif`)** avec les deux sélecteurs **`Toutes les marques`** et **`Tous les modèles`**, suivi en direct de `quote.updated` observé sur l'appareil (`Abarth 595 Competizione : 79,79 € → 81,97 €`), puis consultation du **Garage** (`25 000,00 €`, `3/3` boosters, dotation `BMW M4 Competition`, `0` crash).

| 1. Démarrage (`ConnexionPage`) | 2. Relance à froid restaurée (`REC01`) + Filtre Modèle | 3. Portefeuille & Boosters (`GaragePage`) |
| :---: | :---: | :---: |
| ![Démarrage Android](docs/preuves/01_android_demarrage_connexion.png) | ![Session restaurée Catalogue](docs/preuves/02_android_session_restauree_catalogue_filtres.png) | ![Garage dotation et boosters](docs/preuves/03_android_garage_dotation_boosters.png) |

---

## 2. Parcours réels exécutés à deux comptes sur `https://api-cartes-g2.fldsio.com/`

Exécutés le **08/12/2026 à 16:24 CET** avec deux comptes neufs créés via `POST /auth/register` (`rec_a_1208152438` et `rec_b_1208152438`, dotation vérifiée : `25 000,00 €`, `1` carte, `3/3` boosters chacun).

| Parcours réel | Scénario & références | Trace serveur réelle observée | Résultat |
| --- | --- | --- | --- |
| **1. Perte réseau pendant un achat** | `REC05`, `REC06`, `RM006` | Compte A publie l'offre `a66193bb-c97c-437e-b7f0-47702f23fef4` (*McLaren 720S*, `50,00 €`). Compte B envoie `POST /orders/buy` avec `Idempotency-Key: 931748dc-4899-4dd3-98c9-6d14ba3877b8` ; coupure réseau provoquée juste après le traitement serveur (`HTTP 200` perdu en vol). L'interface B affiche **`❓ Résultat inconnu`**, aucun faux reçu (`null`) et conserve la même clé `931748dc-...`. | **Validé** |
| **2. Reprise sans doublon** | `REC06`, `RM005`, `RM006` | Relance par Compte B avec la **même** `Idempotency-Key` (`931748dc-...`) : le serveur retourne l'unique transaction confirmée **`#88292cee-c5c5-4c8b-bdcf-da41d63f481b`** (`status = succeeded`, `EstValideParServeur = True`), UI B affiche **`✅ Succès confirmé`**. Soldes vérifiés : `A = 25 050,00 € (+50 €)`, `B = 24 950,00 € (-50 €)` (**aucun double débit**), copie `07fa60d6-...` transférée chez B. | **Validé** |
| **3. Réservation expirée** | `REC08`, `RM004` | Compte B réserve l'offre `dbf9094c-2dde-4c75-99c2-fc3b3d9eb839` (`reservationId = 8ff0ced0-ddbc-47c3-935b-14bf6bea7c69`, `expiresAt = 2026-12-08T15:25:52.629Z`, TTL serveur `~61 s`). Après attente réelle de `65 s` : côté client `ReservationEstExpiree = True`, `PeutConfirmerReservation = False`, libellé `⌛ Réservation expirée — resynchronisation...` ; resynchronisation serveur confirmant `statut = active`, `EstReservee = False`, `reservationId = null`. | **Validé** |
| **4. Cadeau entre 2 comptes** | `REC12`, `REC13`, `EF060` | 1) Destinataire inexistant (`compte_inexistant_xyz999`) : refus serveur propre (`✕ Refus serveur : Le membre destinataire indiqué est introuvable.`), exemplaire conservé. 2) Don valide `A → B` : reçu officiel **`#16cd81e9-b225-467b-9dc2-d6d3ced99b6c`** (`status = succeeded`), cartes `A : 6 → 5`, `B : 2 → 3`, copie reçue chez B avec `PrixAchat = 0,00 €`. | **Validé** |
| **5. Ordre exécuté application fermée** | `REC09`, `EF040–EF044` | Compte B crée un ordre conditionnel `BUY` (`b6abd58a-ae5e-4a9b-9d0f-88860fe76510`) sur *Volkswagen Touareg R* au seuil `60,00 €` (`status = active`), puis **ferme complètement sa session et SignalR** (`EstAuthentifie = False`, `SignalR = False`). Compte A publie l'offre `9edd172c-c8a3-4fde-92ec-c910391b00d0` à `51,43 €`. À la réouverture de B (`+5 s`, nouvelle session) : statut ordre = **`executed`**, transaction **`#050b76f5-8cf5-4252-bfdd-9d556687e43a`**, copie `d4b251c6-...` présente dans le garage B, solde B = `24 898,57 €` (`-51,43 €`), solde A = `25 101,43 €` (`+51,43 €`), notification + transaction visibles dans *Activité*. | **Validé** |

---

## 3. Mesures de performances (`ENF001`, `ENF002`, `REC03`) & contrôle d'accessibilité (`UX004`)

### Performances mesurées à froid sur le serveur réel G2 (`300` cartes)
| Indicateur mesuré | Seuil exigé | Mesure réelle | Statut |
| --- | :---: | :---: | :---: |
| Retour visuel filtrage combiné (**Marque + Modèle + Rareté**) sur 300 cartes (`REC02`) | `< 300 ms` | **`3 ms`** | **Conforme** |
| Chargement écran **Catalogue** à froid (`GET /cards`, 300 cartes) | `< 3 000 ms` | **`259 ms`** | **Conforme** |
| Chargement écran **Garage** à froid (`GET /portfolio` + `GET /boosters`) | `< 3 000 ms` | **`107 ms`** | **Conforme** |
| Chargement écran **FicheCarte** à froid (`GET /cards/{id}` + `GET /quotes`) | `< 3 000 ms` | **`226 ms`** | **Conforme** |
| Chargement écran **Marché** à froid (tranche bornée `<= 8` cartes) | `< 3 000 ms` | **`983 ms`** | **Conforme** |
| Chargement écran **Ordres** à froid | `< 3 000 ms` | **`32 ms`** | **Conforme** |
| Chargement écran **Activité** à froid (`GET /transactions` + `GET /notifications`) | `< 3 000 ms` | **`24 ms`** | **Conforme** |
| Propagation événement réel SignalR `quote.updated` (`/hubs/market`) → UI (`REC03`) | `< 2 000 ms` | **`< 1 ms`** | **Conforme** |

### Audit d'accessibilité (`UX004`) sur les 8 pages XAML
- **En-têtes sémantiques** : `SemanticProperties.HeadingLevel="Level1"` présent sur les **8 / 8** pages (`ConnexionPage`, `CataloguePage`, `FicheCartePage`, `MarchePage`, `CreationOffrePage`, `OrdresPage`, `GaragePage`, `ActivitePage`).
- **Champs de saisie et sélecteurs** : **12 / 12 (100 %)** des contrôles `Entry`, `SearchBar` et `Picker` (y compris les nouveaux sélecteurs `Marque` et `Modèle` de `CataloguePage`) disposent d'une `SemanticProperties.Description` explicite, vérifiée dans l'arbre d'accessibilité Android `uiautomator` (`Filtrer le catalogue par marque automobile`, `Filtrer le catalogue par modèle de véhicule`, `Valider la connexion ou la création du compte`, etc.).
- **Lisibilité & contraste** : suppression des polices inférieures à `9 pt` (axe du graphique relevé de `7 pt` à `9 pt`), textes principaux blanc `#FFFFFF` / gris clair `#E5E7EB` sur fond sombre `#10080B` / `#1E1014`, zones tactiles `HeightRequest >= 36–48 dp`, états de chargement visibles (`ActivityIndicator` + désactivation immédiate des boutons).

---

## 4. Correspondance inventaire livré / UML & tests automatisés (`73 / 73`)

| Couche livrée | Inventaire réel vérifié dans le dépôt | Alignement UML & Matrice (`docs/Dossier_Technique_AutoMasters.html`) |
| --- | --- | --- |
| **Modèles (`AutoMasters/Modeles/`)** | **15 classes** (1 classe = 1 fichier `.cs`, 100 % `decimal`, UTC → Local) : `Booster`, `Carte`, `CarteAttribueeBooster`, `CartePossedee`, `DemandeConnexion`, `ErreurApi`, `LimitationDebitApiException`, `Offre`, `OrdreConditionnel`, `PointCotationMarche`, `Portefeuille`, `RecuTransaction`, `ReponseConnexion`, `StockBooster`, `TransactionActivite` | Aligné (`9.1.3`, `9.1.4`, dictionnaire `§9.3`) |
| **Services (`AutoMasters/Services/`)** | **2 interfaces + 2 implémentations** : `IServiceAPI` / `ServiceAPI` (REST HTTPS, pause `429 Retry-After`, `ConnectivityChanged`, `SessionReinitialisee`) et `IServiceTempsReel` / `ServiceTempsReel` (SignalR 6 événements) | Aligné (`9.1.1`, `9.1.3`, `9.1.4`, séquences `1–5`) |
| **ViewModels (`AutoMasters/VuesModeles/`)** | **9 ViewModels MVVM** (`CommunityToolkit.Mvvm`) : `ActiviteVueModele`, `BoosterVueModele`, `CatalogueVueModele` (filtres `Marque` + `Modèle` + `Rareté`), `ConnexionVueModele` (`TenterRestaurationSessionAsync`), `CreationOffreVueModele`, `FicheCarteVueModele`, `GarageVueModele`, `MarcheVueModele`, `OrdresVueModele` | Aligné (`MauiProgram.cs`, `9.1.1`, `9.1.4`, matrice `§9.1.9`) |
| **Vues & Ressources (`AutoMasters/Vues/` & `Resources/Strings/`)** | **8 pages XAML** (100 % `DataTrigger`, 0 couleur C#, `SemanticProperties`) + `AppShell.xaml` + `App.xaml.cs` (suspension arrière-plan `ENF010`) + `TextesApplication.resx` / `.cs` (`ENF009`) | Aligné (`9.1.4`, `ADR-04`, matrice `§9.1.9`) |
| **Tests (`AutoMasters.Tests/`)** | **73 tests xUnit réussis** (`0` échec) : `ModelesEtReglesMetierTests` (`22`), `ServiceApiTests` (`28`), `BoostersEtLimitationDebitTests` (`14`), `VuesModelesEtTempsReelTests` (`9`) + `GestionnaireHttpSimule` & `EnregistrementRequete` | Aligné (`Onglet 3`, `REC01–REC15`, `README.md`) |
