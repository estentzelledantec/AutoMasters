using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using AutoMasters.Modeles;
using AutoMasters.Services;
using Xunit;

namespace AutoMasters.Tests;

/// <summary>
/// Tests automatisés de ServiceAPI avec réponses HTTP simulées : statuts 200, 400, 401/refresh, 403, 404, 409, 422, 429, 500,
/// pannes réseau, timeouts, JSON malformé, HTTPS obligatoire et idempotence (§12, §14.1, §14.2, REC01 à REC15)
/// </summary>
public class ServiceApiTests
{
    #region Attributs

    #endregion

    #region Constructeurs

    public ServiceApiTests()
    {
    }

    #endregion

    #region Getter/Setter

    #endregion

    #region Methodes

    [Fact]
    public void Constructeur_RefuseUrlHttpNonChiffreeVersServeurDistant_SecuriteSection12()
    {
        Assert.Throws<InvalidOperationException>(() =>
            new ServiceAPI(null, null, "http://api-cartes-g2.fldsio.com/"));
    }

    [Fact]
    public async Task SeConnecterEtSeDeconnecter_GereSessionEtPurgeCachePrive_REC01()
    {
        var gestionnaire = new GestionnaireHttpSimule(req =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/auth/login", StringComparison.OrdinalIgnoreCase))
            {
                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK,
                    @"{""accessToken"":""jwt-bob-123"",""refreshToken"":""ref-bob-456""}");
            }

            return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK,
                @"{""items"":[{""id"":""c1"",""brand"":""Porsche"",""model"":""911"",""rarity"":""epic"",""quote"":{""price"":1500.25,""currency"":""EUR""}}],""totalPages"":1}");
        });

        var tempsReel = new ServiceTempsReel("https://api-cartes-g2.fldsio.com/");
        var service = new ServiceAPI(gestionnaire, tempsReel);

        var reponse = await service.SeConnecterAsync("Bob", "SecretTest");
        Assert.Equal("jwt-bob-123", reponse.JetonAcces);
        Assert.Equal("bob", service.UtilisateurConnecte);
        Assert.True(service.EstAuthentifie);

        var catalogue = await service.RecupererCatalogueAsync();
        Assert.Single(catalogue);
        Assert.Single(service.ObtenirCatalogueCacheHorsLigne());

        // Déconnexion : doit vider le jeton, l'utilisateur et le cache de lecture privé (EF004 / REC01)
        await service.SeDeconnecterAsync();
        Assert.False(service.EstAuthentifie);
        Assert.Equal("", service.UtilisateurConnecte);
        Assert.Empty(service.ObtenirCatalogueCacheHorsLigne());
    }

    [Fact]
    public async Task Requete401_TenteUneSeuleFoisRefreshPuisRejoueRequete_REC15()
    {
        int appelsPortefeuille = 0;
        int appelsRefresh = 0;

        var gestionnaire = new GestionnaireHttpSimule(req =>
        {
            string chemin = req.RequestUri!.AbsolutePath;
            if (chemin.EndsWith("/portfolio", StringComparison.OrdinalIgnoreCase))
            {
                appelsPortefeuille++;
                if (appelsPortefeuille == 1)
                {
                    return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.Unauthorized, @"{""code"":""TOKEN_EXPIRED""}");
                }

                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK,
                    @"{""balance"":2500.00,""currency"":""EUR"",""positions"":[]}");
            }

            if (chemin.EndsWith("/auth/refresh", StringComparison.OrdinalIgnoreCase))
            {
                appelsRefresh++;
                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK,
                    @"{""accessToken"":""nouveau-jwt"",""refreshToken"":""nouveau-refresh""}");
            }

            return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK, @"{""items"":[],""totalPages"":1}");
        });

        var service = new ServiceAPI(gestionnaire);
        service.DefinirSessionPourTest("alice", "ancien-jwt-expire", "refresh-valide");

        var portefeuille = await service.RecupererPortefeuilleAsync();

        Assert.Equal(1, appelsRefresh);
        Assert.Equal(2, appelsPortefeuille);
        Assert.Equal(2500.00m, portefeuille.Solde);
        Assert.Equal("nouveau-jwt", service.Jeton);
    }

    [Fact]
    public async Task Requete401_SiRefreshEchoue_PurgeSessionSansBoucleInfinie_REC15()
    {
        int appelsRefresh = 0;
        var gestionnaire = new GestionnaireHttpSimule(req =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/auth/refresh", StringComparison.OrdinalIgnoreCase))
            {
                appelsRefresh++;
                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.Unauthorized, @"{""message"":""Refresh expiré""}");
            }

            return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.Unauthorized, @"{""message"":""JWT expiré""}");
        });

        var service = new ServiceAPI(gestionnaire);
        service.DefinirSessionPourTest("alice", "jwt-expire", "refresh-expire");

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => service.RecupererPortefeuilleAsync());
        Assert.Equal(1, appelsRefresh);
        Assert.False(service.EstAuthentifie);
    }

    [Fact]
    public async Task RecupererCatalogueetHistoriqueCours_PagineSansDoublonEtSansReechelonnerCours_RM001_EF014()
    {
        var gestionnaire = new GestionnaireHttpSimule(req =>
        {
            string chemin = req.RequestUri!.PathAndQuery;
            if (chemin.Contains("cards/c1/quotes", StringComparison.OrdinalIgnoreCase))
            {
                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK,
                    @"[{""price"":16.41,""change"":0.5,""currency"":""EUR"",""timestamp"":""2026-12-01T10:00:00Z""},
                       {""price"":17.10,""change"":4.2,""currency"":""EUR"",""timestamp"":""2026-12-01T10:01:00Z""}]");
            }

            if (chemin.Contains("page=1", StringComparison.OrdinalIgnoreCase))
            {
                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK,
                    @"{""items"":[
                        {""id"":""c1"",""brand"":""Renault"",""model"":""Clio V6"",""rarity"":""rare"",""quote"":{""price"":17.10,""currency"":""EUR""}},
                        {""id"":""c2"",""brand"":""Peugeot"",""model"":""205 T16"",""rarity"":""legendary"",""quote"":{""price"":4120.55,""currency"":""EUR""}}
                    ],""totalPages"":2}");
            }

            return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK,
                @"{""items"":[
                    {""id"":""c2"",""brand"":""Peugeot"",""model"":""205 T16"",""rarity"":""legendary"",""quote"":{""price"":4120.55,""currency"":""EUR""}},
                    {""id"":""c3"",""brand"":""Citroen"",""model"":""BX 4TC"",""rarity"":""epic"",""quote"":{""price"":2890.00,""currency"":""EUR""}}
                ],""totalPages"":2}");
        });

        var service = new ServiceAPI(gestionnaire);
        var cartes = await service.RecupererCatalogueAsync();

        // c2 présente sur les deux pages ne doit apparaître qu'une seule fois (EF014)
        Assert.Equal(3, cartes.Count);
        Assert.Equal(17.10m, cartes[0].PrixOfficiel);
        Assert.Equal(4120.55m, cartes[1].PrixOfficiel);

        // L'historique de cours ne doit jamais être re-multiplié artificiellement (Point 2 / RM001)
        var historique = await service.RecupererHistoriqueCoursAsync(cartes[0], 5);
        Assert.Equal(2, historique.Count);
        Assert.Equal(16.41m, historique[0].Prix);
        Assert.Equal(17.10m, historique[1].Prix);
    }

    [Fact]
    public async Task AcheterOffreAsync_EnvoieCleIdempotenceEtValideRecuServeur_RM005_RM006_REC05()
    {
        var gestionnaire = new GestionnaireHttpSimule(req =>
        {
            if (req.RequestUri!.AbsolutePath.EndsWith("/orders/buy", StringComparison.OrdinalIgnoreCase))
            {
                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK,
                    @"{""transactionId"":""tx-officiel-777"",""status"":""completed"",""amount"":1450.00,""currency"":""EUR"",""createdAt"":""2026-12-01T11:30:00Z""}",
                    idCorrelation: "corr-buy-777");
            }
            return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK, @"{}");
        });

        var service = new ServiceAPI(gestionnaire);
        service.DefinirSessionPourTest("charlie", "jwt-charlie");

        var recu = await service.AcheterOffreAsync("offre-42", "cle-idem-unique-1");

        Assert.True(recu.EstValideParServeur);
        Assert.Equal("tx-officiel-777", recu.IdentifiantTransaction);
        Assert.Equal(1450.00m, recu.Montant);
        Assert.Equal("corr-buy-777", service.DernierIdentifiantCorrelation);

        var derniereReq = gestionnaire.RequetesRecues[0];
        Assert.Equal("POST", derniereReq.Methode);
        Assert.Equal("cle-idem-unique-1", derniereReq.CleIdempotence);
        Assert.Contains(@"""offerId"":""offre-42""", derniereReq.CorpsJson);
    }

    [Fact]
    public async Task AcheterOffreAsync_RefuseReponse200SansTransactionId_RM005()
    {
        var gestionnaire = new GestionnaireHttpSimule(_ =>
            GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK, @"{""status"":""pending""}"));

        var service = new ServiceAPI(gestionnaire);
        service.DefinirSessionPourTest("charlie", "jwt-charlie");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.AcheterOffreAsync("offre-42", "cle-idem-sans-tx"));
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, @"{""code"":""INVALID_INPUT"",""message"":""Champ manquant""}", "Champ manquant")]
    [InlineData(HttpStatusCode.Forbidden, @"{""code"":""FORBIDDEN""}", "non autorisée")]
    [InlineData(HttpStatusCode.NotFound, @"{""code"":""USER_NOT_FOUND""}", "destinataire")]
    [InlineData(HttpStatusCode.Conflict, @"{""code"":""OFFER_NOT_AVAILABLE""}", "plus disponible")]
    [InlineData(HttpStatusCode.Conflict, @"{""code"":""ORDER_ALREADY_EXECUTED""}", "état a changé")]
    [InlineData(HttpStatusCode.UnprocessableEntity, @"{""code"":""INSUFFICIENT_FUNDS""}", "Solde insuffisant")]
    [InlineData(HttpStatusCode.TooManyRequests, @"{""code"":""RATE_LIMITED""}", "Trop de requêtes")]
    [InlineData(HttpStatusCode.InternalServerError, @"{""detail"":""NullReferenceException at Server.StackTrace""}", "temporairement indisponible")]
    public async Task GestionErreursHttp_TraduitCodesMetierSansExposerDetailsInternes500_Section14_2_REC06_REC07_REC10_REC13(
        HttpStatusCode statut,
        string corpsErreur,
        string fragmentAttendu)
    {
        var gestionnaire = new GestionnaireHttpSimule(_ =>
            GestionnaireHttpSimule.CreerReponseJson(statut, corpsErreur));

        var service = new ServiceAPI(gestionnaire);
        service.DefinirSessionPourTest("bob", "jwt-bob");

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.AcheterOffreAsync("offre-test", "cle-test"));

        Assert.Contains(fragmentAttendu, exception.Message, StringComparison.OrdinalIgnoreCase);
        // En cas de 500, vérifie qu'aucune trace technique interne du serveur n'est affichée à l'utilisateur (§12)
        Assert.DoesNotContain("StackTrace", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task PanneReseauEtTimeoutEtJsonMalforme_LeventErreurExpliciteSansAnnoncerSucces_Point1_Section14_2()
    {
        // 1. Perte réseau pendant un don (POST /gifts) : ne doit jamais annoncer que la carte a été offerte !
        var gestionnairePanne = new GestionnaireHttpSimule((_, _) =>
            throw new HttpRequestException("Network unreachable"));
        var servicePanne = new ServiceAPI(gestionnairePanne);
        servicePanne.DefinirSessionPourTest("bob", "jwt-bob");

        var exemplaire = new CartePossedee("copie-1", new Carte("c1", "Nissan", "GT-R", null, 2020, 570, "epic", 900m, 40, ""), 900m);
        var erreurReseau = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            servicePanne.OffrirCarteAsync(exemplaire, "alice"));
        Assert.Contains("joindre le serveur", erreurReseau.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(servicePanne.EstConnexionEnDirect);

        // 2. Délai dépassé (Timeout)
        var gestionnaireTimeout = new GestionnaireHttpSimule((_, _) =>
            throw new TaskCanceledException("Request timed out"));
        var serviceTimeout = new ServiceAPI(gestionnaireTimeout);
        serviceTimeout.DefinirSessionPourTest("bob", "jwt-bob");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            serviceTimeout.CreerOffreAsync("copie-1", 1200m));

        // 3. Réponse JSON malformée
        var gestionnaireJson = new GestionnaireHttpSimule(_ =>
            GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK, "{ json_invalide ///"));
        var serviceJson = new ServiceAPI(gestionnaireJson);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            serviceJson.RecupererCatalogueAsync());
    }

    [Fact]
    public async Task ActivitesEtNotifications_CombineTransactionsEtMarqueNotificationLue_EF062_EF064()
    {
        var gestionnaire = new GestionnaireHttpSimule(req =>
        {
            string chemin = req.RequestUri!.AbsolutePath;
            if (chemin.EndsWith("/transactions", StringComparison.OrdinalIgnoreCase))
            {
                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK,
                    @"[{""id"":""tx-1"",""type"":""buy"",""cardId"":""c1"",""amount"":500.00,""currency"":""EUR"",""buyerUsername"":""bob"",""createdAt"":""2026-12-01T09:00:00Z""}]");
            }
            if (chemin.EndsWith("/notifications", StringComparison.OrdinalIgnoreCase))
            {
                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK,
                    @"[{""id"":""notif-1"",""type"":""gift.received"",""title"":""Cadeau reçu"",""message"":""Alice vous a offert une Supra"",""isRead"":false,""createdAt"":""2026-12-01T10:00:00Z""}]");
            }
            if (chemin.EndsWith("/notifications/notif-1/read", StringComparison.OrdinalIgnoreCase))
            {
                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK, @"{""isRead"":true}");
            }
            return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK, @"{""items"":[],""totalPages"":1}");
        });

        var service = new ServiceAPI(gestionnaire);
        service.DefinirSessionPourTest("bob", "jwt-bob");

        var activites = await service.RecupererActivitesAsync();
        Assert.Equal(2, activites.Count);
        Assert.True(activites[0].EstNotification);
        Assert.True(activites[0].PeutMarquerCommeLue);
        Assert.Equal(-500.00m, activites[1].Montant);

        bool lue = await service.MarquerNotificationLueAsync("notif-1");
        Assert.True(lue);
    }

    #endregion
}
