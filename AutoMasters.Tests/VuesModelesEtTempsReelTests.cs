using System;
using System.Linq;
using System.Net;
using System.Net.Http;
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

    #endregion
}
