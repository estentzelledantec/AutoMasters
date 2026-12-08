using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using AutoMasters.Modeles;
using AutoMasters.Services;
using AutoMasters.VuesModeles;
using Xunit;

namespace AutoMasters.Tests;

/// <summary>
/// Tests automatisés des ViewModels et de la réactivité temps réel SignalR (§14.1, REC02 à REC14)
/// </summary>
public class VuesModelesEtTempsReelTests
{
    #region Attributs

    #endregion

    #region Constructeurs

    public VuesModelesEtTempsReelTests()
    {
    }

    #endregion

    #region Getter/Setter

    #endregion

    #region Methodes

    /// <summary>
    /// Vérifie le fonctionnement du catalogue : chargement initial, filtrage combiné par marque et rareté, réinitialisation, tri par prix décroissant, puis maintien du cache hors ligne sans crash en cas de coupure réseau (EF012, EF013, REC02, REC14).
    /// Teste : CatalogueVueModele, ServiceAPI, Carte, GestionnaireHttpSimule.
    /// </summary>
    [Fact]
    public async Task CatalogueVueModele_RechercheFiltreMarqueRareteTriEtRepliCacheHorsLigne_REC02_REC14()
    {
        bool reseauActif = true;
        var gestionnaire = new GestionnaireHttpSimule(_ =>
        {
            // Simule une coupure réseau (HttpRequestException) lorsque le drapeau reseauActif passe à false.
            if (!reseauActif)
                throw new HttpRequestException("Coupure Wi-Fi");

            return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK,
                @"{""items"":[
                    {""id"":""1"",""brand"":""Ferrari"",""model"":""F40"",""rarity"":""legendary"",""quote"":{""price"":3200.00,""currency"":""EUR""}},
                    {""id"":""2"",""brand"":""Ferrari"",""model"":""Roma"",""rarity"":""epic"",""quote"":{""price"":1400.00,""currency"":""EUR""}},
                    {""id"":""3"",""brand"":""Toyota"",""model"":""Supra MK4"",""rarity"":""epic"",""quote"":{""price"":950.00,""currency"":""EUR""}}
                ],""totalPages"":1}");
        });

        var service = new ServiceAPI(gestionnaire);
        service.DefinirSessionPourTest("ewenn", "jwt-ewenn");

        var vm = new CatalogueVueModele(service, chargerAuDemarrage: false);
        await vm.ChargerCatalogueAsync();

        Assert.Equal(3, vm.NombreResultats);
        Assert.Contains("Ferrari", vm.MarquesDisponibles);

        // Filtrage combiné par Marque + Rareté (EF012 / REC02)
        vm.MarqueSelectionnee = "Ferrari";
        vm.FiltrerParRarete("ÉPIQUE");
        Assert.Single(vm.Cartes);
        Assert.Equal("Roma", vm.Cartes[0].Modele);

        // Réinitialisation et tri par cours décroissant (EF013)
        vm.ReinitialiserFiltres();
        vm.TrierPar("PRIX_DESC");
        Assert.Equal(3, vm.Cartes.Count);
        Assert.Equal("F40", vm.Cartes[0].Modele);

        // Perte réseau : affiche le message d'erreur mais conserve le cache hors ligne sans crash (REC14)
        reseauActif = false;
        await vm.ChargerCatalogueAsync();
        Assert.True(vm.AErreur);
        Assert.True(vm.ModeHorsLigneActif);
        Assert.Equal(3, vm.Cartes.Count);
    }

    /// <summary>
    /// Vérifie la mise à jour en temps réel d'une fiche carte via SignalR : actualisation immédiate du cours et de l'historique sur un événement plus récent, rejet d'une version antérieure arrivée en retard, et signalement explicite lorsque le flux est interrompu (REC03, REC04, §17.2).
    /// Teste : FicheCarteVueModele, ServiceTempsReel, ServiceAPI, Carte, PointCotationMarche, GestionnaireHttpSimule.
    /// </summary>
    [Fact]
    public async Task FicheCarteVueModele_MiseAJourTempsReelSous2SecondesEtSignalementCoupure_REC03_REC04()
    {
        var gestionnaire = new GestionnaireHttpSimule(req =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/quotes", StringComparison.OrdinalIgnoreCase))
            {
                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK,
                    @"[{""price"":1000.00,""change"":0.0,""currency"":""EUR"",""timestamp"":""2026-12-01T12:00:00Z"",""version"":1}]");
            }
            return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK, @"{""items"":[],""totalPages"":1}");
        });

        // ServiceTempsReel gère le flux SignalR et permet ici de déclencher manuellement des événements sans vrai serveur WebSocket.
        var tempsReel = new ServiceTempsReel("https://api-cartes-g2.fldsio.com/");
        var service = new ServiceAPI(gestionnaire, tempsReel);
        var vm = new FicheCarteVueModele(service);

        var carte = new Carte("carte-gtr", "Nissan", "Skyline GT-R", "R34", 1999, 280, "legendary", 1000.00m, 25, "")
        {
            VersionCours = 1
        };
        vm.CarteSelectionnee = carte;
        await vm.ChargerHistoriqueCoursAsync();

        // REC03 : réception d'un événement SignalR quote.updated version 2 -> mise à jour immédiate sans rechargement manuel
        tempsReel.SimulerEvenementCours("carte-gtr",
            new PointCotationMarche(1125.75m, 12.58m, "2026-12-01T12:00:10Z", 60, "EUR", version: 2));

        Assert.Equal(1125.75m, vm.PrixOfficiel);
        Assert.Equal(2L, carte.VersionCours);
        Assert.Equal(2, vm.HistoriqueCours.Count);

        // §17.2 : un événement reçu dans le désordre (version 1 < version 2) est ignoré
        tempsReel.SimulerEvenementCours("carte-gtr",
            new PointCotationMarche(900.00m, -10.0m, "2026-12-01T11:59:50Z", 40, "EUR", version: 1));
        Assert.Equal(1125.75m, vm.PrixOfficiel);

        // REC04 : coupure de la connexion temps réel -> signalement explicite de l'état non rafraîchi
        tempsReel.SimulerChangementEtatConnexion(false);
        Assert.False(vm.EstEnDirect);
        Assert.True(vm.FluxEstInterrompu);
        Assert.Contains("INTERROMPU", vm.LibelleEtatFlux);
    }

    /// <summary>
    /// Vérifie la protection contre les doubles achats sur le marché : si une première tentative échoue sur panne réseau, aucun reçu n'est affiché et la seconde tentative réutilise exactement la même Idempotency-Key avant de valider le reçu serveur (RM006, REC05).
    /// Teste : MarcheVueModele, ServiceAPI, Offre, Carte, RecuTransaction, GestionnaireHttpSimule.
    /// </summary>
    [Fact]
    public async Task MarcheVueModele_AchatReutiliseCleIdempotenceSurPanneReseauPuisValideRecu_RM006_REC05()
    {
        int tentativesAchat = 0;
        var gestionnaire = new GestionnaireHttpSimule(req =>
        {
            string chemin = req.RequestUri!.AbsolutePath;
            if (chemin.EndsWith("/orders/buy", StringComparison.OrdinalIgnoreCase))
            {
                tentativesAchat++;
                if (tentativesAchat == 1)
                {
                    throw new HttpRequestException("Micro-coupure réseau pendant l'achat");
                }
                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK,
                    @"{""transactionId"":""tx-900"",""status"":""completed"",""amount"":850.00,""currency"":""EUR""}");
            }
            if (chemin.EndsWith("/portfolio", StringComparison.OrdinalIgnoreCase))
            {
                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK,
                    @"{""balance"":2000.00,""currency"":""EUR"",""positions"":[]}");
            }
            return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK, @"{""items"":[],""totalPages"":1}");
        });

        var service = new ServiceAPI(gestionnaire);
        service.DefinirSessionPourTest("maxime", "jwt-maxime");

        var vm = new MarcheVueModele(service, chargerAuDemarrage: false);
        var offre = new Offre("offre-99", "copie-99", 850.00m, "alice", "active",
            new Carte("c99", "Honda", "NSX", "Type R", 1992, 280, "legendary", 850.00m, 15, ""))
        {
            UtilisateurCourant = "maxime"
        };

        // 1ère tentative : panne réseau -> aucun reçu annoncé, mais la clé d'idempotence est conservée
        await vm.AcheterOffreAsync(offre);
        Assert.Null(vm.DernierRecuTransaction);

        // 2ème tentative de la même intention : réutilise exactement la même clé d'idempotence (RM006)
        await vm.AcheterOffreAsync(offre);
        Assert.NotNull(vm.DernierRecuTransaction);
        Assert.Equal("tx-900", vm.DernierRecuTransaction!.IdentifiantTransaction);

        // Filtre avec LINQ les requêtes POST envoyées sur /orders/buy pour vérifier que la même clé d'idempotence a été renvoyée.
        var requetesBuy = gestionnaire.RequetesRecues.Where(r => r.CheminEtRequete.Contains("orders/buy")).ToList();
        Assert.Equal(2, requetesBuy.Count);
        Assert.False(string.IsNullOrWhiteSpace(requetesBuy[0].CleIdempotence));
        Assert.Equal(requetesBuy[0].CleIdempotence, requetesBuy[1].CleIdempotence);
    }

    /// <summary>
    /// Vérifie la création d'un ordre conditionnel actif puis la gestion d'un conflit HTTP 409 lors d'une tentative d'annulation d'un ordre déjà exécuté côté serveur, avec resynchronisation automatique vers le statut executed (REC09, REC10).
    /// Teste : OrdresVueModele, ServiceAPI, OrdreConditionnel, Carte, GestionnaireHttpSimule.
    /// </summary>
    [Fact]
    public async Task OrdresVueModele_AnnulationOrdreDejaExecute409_ResynchroniseStatutExecute_REC09_REC10()
    {
        bool ordreDejaExecuteCoteServeur = false;
        var gestionnaire = new GestionnaireHttpSimule(req =>
        {
            string chemin = req.RequestUri!.AbsolutePath;
            if (req.Method == HttpMethod.Post && chemin.EndsWith("/conditional-orders", StringComparison.OrdinalIgnoreCase))
            {
                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.Created,
                    @"{""id"":""ord-55"",""type"":""buy"",""cardId"":""c1"",""threshold"":1200.00,""status"":""active""}");
            }
            if (req.Method == HttpMethod.Delete && chemin.EndsWith("/conditional-orders/ord-55", StringComparison.OrdinalIgnoreCase))
            {
                ordreDejaExecuteCoteServeur = true;
                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.Conflict,
                    @"{""code"":""ORDER_ALREADY_EXECUTED"",""message"":""Ordre déjà exécuté par le serveur""}");
            }
            if (req.Method == HttpMethod.Get && chemin.EndsWith("/conditional-orders", StringComparison.OrdinalIgnoreCase))
            {
                string statut = ordreDejaExecuteCoteServeur ? "executed" : "active";
                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK,
                    $"[{{\"id\":\"ord-55\",\"type\":\"buy\",\"cardId\":\"c1\",\"threshold\":1200.00,\"status\":\"{statut}\",\"transactionId\":\"tx-auto-55\"}}]");
            }
            return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK, @"{""items"":[],""totalPages"":1}");
        });

        var service = new ServiceAPI(gestionnaire);
        service.DefinirSessionPourTest("ewenn", "jwt-ewenn");

        var vm = new OrdresVueModele(service, chargerAuDemarrage: false);
        var carte = new Carte("c1", "Porsche", "Cayman GT4", null, 2023, 420, "epic", 1300m, 45, "");

        // REC09 : création de l'ordre côté serveur
        await vm.EnregistrerOrdreConditionnelDirectAsync("buy", carte, 1200.00m);
        Assert.Single(vm.MesOrdresAuto);
        Assert.Equal("active", vm.MesOrdresAuto[0].Statut);

        // REC10 : tentative d'annulation alors que le serveur vient de l'exécuter -> conflit 409 géré + resynchronisation immédiate à "executed"
        await vm.AnnulerOrdreAutoAsync(vm.MesOrdresAuto[0]);
        Assert.Single(vm.MesOrdresAuto);
        Assert.Equal("executed", vm.MesOrdresAuto[0].Statut);
        Assert.False(vm.MesOrdresAuto[0].EstActif);
    }

    /// <summary>
    /// Vérifie le don d'une carte depuis le garage dans les deux issues possibles : refus en 404 si le destinataire n'existe pas (la carte reste dans le portefeuille), puis transfert validé lorsque le destinataire existe (REC12, REC13).
    /// Teste : GarageVueModele, ServiceAPI, CartePossedee, RecuTransaction, GestionnaireHttpSimule.
    /// </summary>
    [Fact]
    public async Task GarageVueModele_DonCarteValideEtRefusDestinataireInvalide_REC12_REC13()
    {
        bool donEffectue = false;
        var gestionnaire = new GestionnaireHttpSimule(req =>
        {
            string chemin = req.RequestUri!.AbsolutePath;
            if (chemin.EndsWith("/gifts", StringComparison.OrdinalIgnoreCase))
            {
                if (req.Content!.ReadAsStringAsync().Result.Contains("inconnu"))
                {
                    return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.NotFound,
                        @"{""code"":""USER_NOT_FOUND""}");
                }

                donEffectue = true;
                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK,
                    @"{""giftId"":""gift-300"",""status"":""completed""}");
            }
            if (chemin.EndsWith("/portfolio", StringComparison.OrdinalIgnoreCase))
            {
                string positions = donEffectue
                    ? "[]"
                    : @"[{""copyId"":""cp-don-1"",""cardId"":""c1"",""currentValue"":750.00,""acquisitionCost"":600.00,""card"":{""id"":""c1"",""brand"":""Audi"",""model"":""R8"",""rarity"":""epic""}}]";
                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK,
                    $"{{\"balance\":500.00,\"currency\":\"EUR\",\"positions\":{positions}}}");
            }
            return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK, @"{""items"":[],""totalPages"":1}");
        });

        var service = new ServiceAPI(gestionnaire);
        service.DefinirSessionPourTest("bob", "jwt-bob");

        var vm = new GarageVueModele(service, chargerAuDemarrage: false);
        await vm.ChargerGarageAsync();
        Assert.Single(vm.CartesPossedees);

        // REC13 : don vers un utilisateur inexistant -> refusé par le serveur, la carte reste dans le portefeuille !
        var recuEchec = await vm.ExecuterDonDirectAsync(vm.CartesPossedees[0], "inconnu");
        Assert.Null(recuEchec);
        Assert.Single(vm.CartesPossedees);

        // REC12 : don valide vers Alice -> confirmé par le serveur, la carte quitte le portefeuille de Bob !
        var recuSucces = await vm.ExecuterDonDirectAsync(vm.CartesPossedees[0], "alice");
        Assert.NotNull(recuSucces);
        Assert.Equal("gift-300", recuSucces!.IdentifiantTransaction);
        Assert.Empty(vm.CartesPossedees);
    }

    /// <summary>
    /// Vérifie la distinction claire des états transactionnels dans MarcheVueModele : statut pending (résultat inconnu conservant la même clé d'idempotence), reprise confirmée en succeeded (succès confirmé) et refus métier 409 (clé libérée et refus affiché).
    /// Teste : MarcheVueModele, ServiceAPI, RecuTransaction, Offre, GestionnaireHttpSimule.
    /// </summary>
    [Fact]
    public async Task MarcheVueModele_PresenteEtatsTransactionnels_ResultatInconnuPending_SuccesConfirme_EtRefus409()
    {
        int appelBuy = 0;
        var gestionnaire = new GestionnaireHttpSimule(req =>
        {
            string chemin = req.RequestUri!.AbsolutePath;
            if (chemin.EndsWith("/orders/buy", StringComparison.OrdinalIgnoreCase))
            {
                appelBuy++;
                if (appelBuy == 1)
                {
                    // 1er essai : statut non final "pending" -> doit être refusé comme résultat inconnu en conservant la clé
                    return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK,
                        @"{""transactionId"":""tx-att-1"",""status"":""pending"",""amount"":1200.00,""currency"":""EUR""}");
                }
                if (appelBuy == 2)
                {
                    // 2ème essai avec la même clé : statut final "succeeded" -> succès confirmé
                    return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK,
                        @"{""id"":""tx-att-1"",""status"":""succeeded"",""amount"":1200.00,""currency"":""EUR""}");
                }
                // 3ème essai sur une autre offre : refus définitif 409
                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.Conflict,
                    @"{""code"":""OFFER_NOT_AVAILABLE""}");
            }
            if (chemin.EndsWith("/portfolio", StringComparison.OrdinalIgnoreCase))
            {
                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK, @"{""balance"":5000.00,""currency"":""EUR"",""positions"":[]}");
            }
            return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK, @"{""items"":[],""totalPages"":1}");
        });

        var service = new ServiceAPI(gestionnaire);
        service.DefinirSessionPourTest("charlie", "jwt-charlie");
        var vm = new MarcheVueModele(service, chargerAuDemarrage: false);

        var offre1 = new Offre("off-etat-1", "cp-1", 1200m, "alice", "active", new Carte("c1", "Porsche", "911", null, 2024, 510, "legendary", 1200m, 20, ""))
        {
            UtilisateurCourant = "charlie"
        };

        // 1. Statut pending : résultat inconnu affiché, aucun reçu validé et clé d'idempotence conservée
        string cleAvant = vm.ObtenirCleIdempotenceOffre(offre1.Identifiant);
        await vm.AcheterOffreAsync(offre1);
        Assert.Null(vm.DernierRecuTransaction);
        Assert.Contains("Résultat inconnu", vm.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(cleAvant, vm.ObtenirCleIdempotenceOffre(offre1.Identifiant));

        // 2. Reprise avec la même clé -> statut succeeded -> succès confirmé
        await vm.AcheterOffreAsync(offre1);
        Assert.NotNull(vm.DernierRecuTransaction);
        Assert.Equal("tx-att-1", vm.DernierRecuTransaction!.IdentifiantTransaction);
        Assert.Contains("Succès confirmé", vm.Message, StringComparison.OrdinalIgnoreCase);

        // 3. Refus métier 409 sur une 2ème offre -> message de refus serveur et clé libérée
        var offre2 = new Offre("off-etat-2", "cp-2", 900m, "bob", "active", new Carte("c2", "Alpine", "A110", null, 2023, 300, "rare", 900m, 50, ""))
        {
            UtilisateurCourant = "charlie"
        };
        string cleOffre2 = vm.ObtenirCleIdempotenceOffre(offre2.Identifiant);
        await vm.AcheterOffreAsync(offre2);
        Assert.Contains("Refus serveur", vm.Message, StringComparison.OrdinalIgnoreCase);
        Assert.NotEqual(cleOffre2, vm.ObtenirCleIdempotenceOffre(offre2.Identifiant));
    }

    /// <summary>
    /// Valide le scénario REC02 avec les trois critères explicites combinés (Marque + Modèle + Rareté) ainsi que la pagination multi-pages strictement sans doublon même si une carte est renvoyée deux fois par le serveur.
    /// Teste : CatalogueVueModele, ServiceAPI, Carte, GestionnaireHttpSimule.
    /// </summary>
    [Fact]
    public async Task CatalogueVueModele_FiltreExpliciteModeleCombinableMarqueRareteEtPaginationSansDoublon_REC02()
    {
        var sb = new StringBuilder();
        sb.Append(@"{""items"":[");
        int index = 0;

        // 30 variantes Porsche 911 (legendary) -> doit produire exactement 3 pages (14 + 14 + 2) sans aucun doublon
        for (int i = 1; i <= 30; i++)
        {
            if (index++ > 0) sb.Append(',');
            sb.Append($@"{{""id"":""p911-leg-{i:D2}"",""brand"":""Porsche"",""model"":""911"",""variant"":""GT3 #{i}"",""year"":2024,""rarity"":""legendary"",""currentPrice"":{2000 + i * 10}}}");
        }
        // Doublon volontaire d'identifiant renvoyé par l'API pour prouver la déduplication sur pagination
        sb.Append(@",{""id"":""p911-leg-01"",""brand"":""Porsche"",""model"":""911"",""variant"":""GT3 #1"",""year"":2024,""rarity"":""legendary"",""currentPrice"":2010}");
        // Autres cartes Porsche (modèle différent ou rareté différente) et autre marque
        sb.Append(@",{""id"":""p911-rare-1"",""brand"":""Porsche"",""model"":""911"",""variant"":""Carrera"",""year"":2023,""rarity"":""rare"",""currentPrice"":1200}");
        sb.Append(@",{""id"":""ptaycan-leg-1"",""brand"":""Porsche"",""model"":""Taycan"",""variant"":""Turbo GT"",""year"":2025,""rarity"":""legendary"",""currentPrice"":1800}");
        sb.Append(@",{""id"":""ferrari-f40-leg"",""brand"":""Ferrari"",""model"":""F40"",""variant"":""LM"",""year"":1990,""rarity"":""legendary"",""currentPrice"":4200}");
        sb.Append(@"],""totalPages"":1}");

        var gestionnaire = new GestionnaireHttpSimule(_ =>
            GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK, sb.ToString()));

        var service = new ServiceAPI(gestionnaire);
        var vm = new CatalogueVueModele(service, chargerAuDemarrage: false);
        await vm.ChargerCatalogueAsync();

        // La liste de modèles contient tous les modèles distincts au chargement initial
        Assert.Contains("911", vm.ModelesDisponibles);
        Assert.Contains("Taycan", vm.ModelesDisponibles);
        Assert.Contains("F40", vm.ModelesDisponibles);

        // 1. Sélection explicite de la marque Porsche -> la liste des modèles se restreint automatiquement à Porsche (911, Taycan)
        vm.MarqueSelectionnee = "Porsche";
        Assert.Contains("911", vm.ModelesDisponibles);
        Assert.Contains("Taycan", vm.ModelesDisponibles);
        Assert.DoesNotContain("F40", vm.ModelesDisponibles);

        // 2. Combinaison explicite des 3 critères : Marque = Porsche + Modèle = 911 + Rareté = LÉGENDAIRE
        vm.FiltrerParModele("911");
        vm.FiltrerParRarete("LÉGENDAIRE");

        Assert.Equal("Porsche", vm.MarqueSelectionnee);
        Assert.Equal("911", vm.ModeleSelectionne);
        Assert.Equal("LÉGENDAIRE", vm.RareteSelectionnee);
        Assert.Equal(30, vm.NombreResultats);
        Assert.Equal(3, vm.NombreTotalPages);

        // 3. Parcours des 3 pages et vérification stricte d'absence de doublon (14 + 14 + 2 = 30 identifiants uniques)
        var idsParcourus = new List<string>();
        idsParcourus.AddRange(vm.Cartes.Select(c => c.Identifiant));
        Assert.Equal(14, vm.Cartes.Count);

        vm.PageSuivante();
        Assert.Equal(2, vm.PageActuelle);
        Assert.Equal(14, vm.Cartes.Count);
        idsParcourus.AddRange(vm.Cartes.Select(c => c.Identifiant));

        vm.PageSuivante();
        Assert.Equal(3, vm.PageActuelle);
        Assert.Equal(2, vm.Cartes.Count);
        idsParcourus.AddRange(vm.Cartes.Select(c => c.Identifiant));

        Assert.Equal(30, idsParcourus.Count);
        Assert.Equal(30, idsParcourus.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(vm.Cartes, c =>
        {
            Assert.Equal("Porsche", c.Marque);
            Assert.Equal("911", c.Modele);
            Assert.Equal("LÉGENDAIRE", c.Rarete);
        });

        // 4. Réinitialisation des filtres remet bien Modèle, Marque et Rareté à zéro
        vm.ReinitialiserFiltres();
        Assert.Equal("Toutes les marques", vm.MarqueSelectionnee);
        Assert.Equal("Tous les modèles", vm.ModeleSelectionne);
        Assert.Equal("TOUTES", vm.RareteSelectionnee);
        Assert.Equal(33, vm.NombreResultats);
    }

    /// <summary>
    /// Vérifie le scénario REC09 d'un ordre conditionnel exécuté côté serveur pendant que l'application était fermée :
    /// à la réouverture de session, l'ordre apparaît Exécuté, le garage reflète le nouveau solde et la carte acquise, et l'activité affiche la transaction.
    /// Teste : OrdresVueModele, GarageVueModele, ActiviteVueModele, ServiceAPI, GestionnaireHttpSimule.
    /// </summary>
    [Fact]
    public async Task OrdresVueModele_OrdreConditionnelExecuteApplicationFermee_AfficheStatutExecuteEtPortefeuilleMisAJour_REC09()
    {
        bool ordreExecuteServeur = false;
        var gestionnaire = new GestionnaireHttpSimule(req =>
        {
            string chemin = req.RequestUri!.AbsolutePath;
            if (chemin.EndsWith("/conditional-orders", StringComparison.OrdinalIgnoreCase) && req.Method == HttpMethod.Post)
            {
                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.Created,
                    @"{""id"":""co-offline-1"",""side"":""buy"",""cardId"":""c1"",""targetPrice"":950.00,""status"":""active"",""createdAt"":""2026-12-08T10:00:00Z""}");
            }
            if (chemin.EndsWith("/conditional-orders", StringComparison.OrdinalIgnoreCase) && req.Method == HttpMethod.Get)
            {
                string statut = ordreExecuteServeur ? "executed" : "active";
                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK,
                    $@"{{""items"":[{{""id"":""co-offline-1"",""side"":""buy"",""cardId"":""c1"",""targetPrice"":950.00,""status"":""{statut}"",""createdAt"":""2026-12-08T10:00:00Z""}}]}}");
            }
            if (chemin.EndsWith("/cards", StringComparison.OrdinalIgnoreCase))
            {
                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK,
                    @"{""items"":[{""id"":""c1"",""brand"":""Alpine"",""model"":""A110 R"",""rarity"":""epic"",""currentPrice"":900.00}],""totalPages"":1}");
            }
            if (chemin.EndsWith("/portfolio", StringComparison.OrdinalIgnoreCase))
            {
                string json = ordreExecuteServeur
                    ? @"{""balance"":24100.00,""currency"":""EUR"",""positions"":[{""copyId"":""cp-auto-1"",""cardId"":""c1"",""currentValue"":900.00,""acquisitionCost"":900.00,""card"":{""id"":""c1"",""brand"":""Alpine"",""model"":""A110 R"",""rarity"":""epic""}}]}"
                    : @"{""balance"":25000.00,""currency"":""EUR"",""positions"":[]}";
                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK, json);
            }
            if (chemin.EndsWith("/transactions", StringComparison.OrdinalIgnoreCase))
            {
                string json = ordreExecuteServeur
                    ? @"{""items"":[{""id"":""tx-auto-9"",""type"":""buy"",""cardId"":""c1"",""amount"":900.00,""currency"":""EUR"",""status"":""succeeded"",""createdAt"":""2026-12-08T10:05:00Z""}]}"
                    : @"{""items"":[]}";
                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK, json);
            }
            if (chemin.EndsWith("/notifications", StringComparison.OrdinalIgnoreCase))
            {
                string json = ordreExecuteServeur
                    ? @"{""items"":[{""id"":""notif-auto-9"",""type"":""order.executed"",""title"":""Ordre automatique exécuté"",""message"":""Alpine A110 R achetée à 900 €"",""isRead"":false,""createdAt"":""2026-12-08T10:05:00Z""}]}"
                    : @"{""items"":[]}";
                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK, json);
            }
            if (chemin.EndsWith("/boosters", StringComparison.OrdinalIgnoreCase))
            {
                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK,
                    @"{""available"":3,""maxStock"":3,""rechargeInSeconds"":0,""serverTime"":""2026-12-08T10:05:00Z""}");
            }
            return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK, @"{""items"":[],""totalPages"":1}");
        });

        // 1. Session initiale : création de l'ordre conditionnel d'achat côté serveur
        var serviceSession1 = new ServiceAPI(gestionnaire);
        serviceSession1.DefinirSessionPourTest("bob", "jwt-bob");
        var carteCible = new Carte("c1", "Alpine", "A110 R", null, 2024, 300, "epic", 900m, 50, "");
        var ordreCree = await serviceSession1.CreerOrdreConditionnelAsync("buy", carteCible, 950m);
        Assert.True(ordreCree.EstActif);

        // 2. Fermeture complète de l'application (déconnexion client / nouvelle instance au redémarrage)
        await serviceSession1.SeDeconnecterAsync();

        // 3. Pendant que l'application est fermée, le serveur déclenche et exécute l'ordre conditionnel
        ordreExecuteServeur = true;

        // 4. Réouverture de l'application : synchronisation des écrans Ordres, Garage et Activité
        var serviceSession2 = new ServiceAPI(gestionnaire);
        serviceSession2.DefinirSessionPourTest("bob", "jwt-bob");

        var ordresVm = new OrdresVueModele(serviceSession2, chargerAuDemarrage: false);
        await ordresVm.ChargerDonneesAsync();
        Assert.Single(ordresVm.MesOrdresAuto);
        Assert.Equal("executed", ordresVm.MesOrdresAuto[0].Statut);
        Assert.False(ordresVm.MesOrdresAuto[0].EstActif);

        var garageVm = new GarageVueModele(serviceSession2, chargerAuDemarrage: false);
        await garageVm.ChargerGarageAsync();
        Assert.Equal(24100m, garageVm.Portefeuille.Solde);
        Assert.Single(garageVm.CartesPossedees);
        Assert.Equal("cp-auto-1", garageVm.CartesPossedees[0].IdentifiantExemplaire);

        var activiteVm = new ActiviteVueModele(serviceSession2, chargerAuDemarrage: false);
        await activiteVm.ChargerActivitesAsync();
        Assert.Contains(activiteVm.Activites, a => a.Identifiant == "tx-auto-9");
        Assert.Contains(activiteVm.Activites, a => a.EstNotification && a.Titre.Contains("Ordre automatique exécuté"));
    }

    /// <summary>
    /// Mesure les délais de réponse critiques demandés par le cahier des charges :
    /// retour visuel de filtrage combiné sur 300 cartes inférieur à 300 ms (ENF001), chargement d'écran standard inférieur à 3 s (ENF002) et propagation d'un événement SignalR quote.updated inférieure à 2 s (REC03).
    /// Teste : CatalogueVueModele, FicheCarteVueModele, ServiceAPI, ServiceTempsReel, GestionnaireHttpSimule.
    /// </summary>
    [Fact]
    public async Task PerformancesReponseUiEtEvenementTempsReel_RespectentSeuils300msEt2Secondes_ENF001_REC03()
    {
        var sb = new StringBuilder();
        sb.Append(@"{""items"":[");
        for (int i = 1; i <= 300; i++)
        {
            if (i > 1) sb.Append(',');
            string marque = (i % 3) switch { 0 => "Porsche", 1 => "Ferrari", _ => "Alpine" };
            string modele = (i % 3) switch { 0 => "911", 1 => "F40", _ => "A110" };
            string rarete = (i % 4) switch { 0 => "legendary", 1 => "epic", 2 => "rare", _ => "common" };
            sb.Append($@"{{""id"":""perf-{i:D3}"",""brand"":""{marque}"",""model"":""{modele}"",""year"":2024,""rarity"":""{rarete}"",""currentPrice"":{100 + i}}}");
        }
        sb.Append(@"],""totalPages"":1}");

        var gestionnaire = new GestionnaireHttpSimule(req =>
        {
            string chemin = req.RequestUri!.AbsolutePath;
            if (chemin.EndsWith("/cards", StringComparison.OrdinalIgnoreCase))
                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK, sb.ToString());
            if (chemin.Contains("/quotes", StringComparison.OrdinalIgnoreCase))
                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK,
                    @"{""points"":[{""price"":400.00,""changePercent"":1.2,""currency"":""EUR"",""version"":1,""timestamp"":""2026-12-08T10:00:00Z""}]}");
            return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK, @"{""items"":[],""totalPages"":1}");
        });

        var tempsReel = new ServiceTempsReel("https://api-cartes-g2.fldsio.com/");
        var service = new ServiceAPI(gestionnaire, tempsReel);
        var catalogueVm = new CatalogueVueModele(service, chargerAuDemarrage: false);

        // 1. Chargement d'écran standard sur 300 cartes (< 3 000 ms)
        var chronoChargement = Stopwatch.StartNew();
        await catalogueVm.ChargerCatalogueAsync();
        chronoChargement.Stop();
        Assert.Equal(300, catalogueVm.NombreResultats);
        Assert.True(chronoChargement.ElapsedMilliseconds < 3000, $"Chargement catalogue trop lent : {chronoChargement.ElapsedMilliseconds} ms");

        // 2. Retour visuel d'un filtrage combiné Marque + Modèle + Rareté sur 300 cartes (< 300 ms)
        var chronoFiltre = Stopwatch.StartNew();
        catalogueVm.MarqueSelectionnee = "Porsche";
        catalogueVm.FiltrerParModele("911");
        catalogueVm.FiltrerParRarete("LÉGENDAIRE");
        chronoFiltre.Stop();
        Assert.True(catalogueVm.NombreResultats > 0);
        Assert.True(chronoFiltre.ElapsedMilliseconds < 300, $"Retour visuel de filtrage trop lent : {chronoFiltre.ElapsedMilliseconds} ms");

        // 3. Propagation temps réel d'un événement quote.updated reçu jusqu'à FicheCarteVueModele (< 2 000 ms)
        var ficheVm = new FicheCarteVueModele(service);
        ficheVm.ActiverPage();
        ficheVm.CarteSelectionnee = catalogueVm.Cartes[0];
        await ficheVm.ChargerHistoriqueCoursAsync();

        var chronoEvenement = Stopwatch.StartNew();
        tempsReel.SimulerEvenementCours(
            catalogueVm.Cartes[0].Identifiant,
            new PointCotationMarche(999.99m, 4.5m, "2026-12-08T10:01:00Z", 55, "EUR", version: 10));
        chronoEvenement.Stop();

        Assert.Equal(999.99m, ficheVm.PrixOfficiel);
        Assert.True(chronoEvenement.ElapsedMilliseconds < 2000, $"Propagation événement temps réel trop lente : {chronoEvenement.ElapsedMilliseconds} ms");
        ficheVm.DesactiverPage();
    }

    #endregion
}
