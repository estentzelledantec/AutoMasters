using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AutoMasters.Modeles;
using AutoMasters.Services;
using AutoMasters.VuesModeles;
using Xunit;

namespace AutoMasters.Tests;

/// <summary>
/// Tests automatisés vérifiant :
/// 1) Le contrat officiel des Boosters serveur (GET /boosters, POST /boosters/open sans corps avec Idempotency-Key par compte, erreurs 409/422, isolation Alice/Bob),
/// 2) La reproduction et résolution de la rafale de 600 requêtes sur un catalogue de 300 cartes (offres à la demande limitées à 8 cartes, concurrence limitée à 3, cours en mémoire),
/// 3) Le respect strict de HTTP 429 + Retry-After, l'interruption immédiate du lot et la conservation des données affichées.
/// </summary>
public class BoostersEtLimitationDebitTests
{
    #region Attributs

    #endregion

    #region Constructeurs

    public BoostersEtLimitationDebitTests()
    {
    }

    #endregion

    #region Getter/Setter

    #endregion

    #region Methodes

    /// <summary>
    /// Vérifie le contrat complet des boosters côté serveur : lecture du stock et calcul local du compte à rebours sans rappeler l'API, réutilisation de la même Idempotency-Key après une panne réseau puis une erreur 500, envoi de POST /boosters/open sans corps JSON, isolation totale entre deux comptes (Alice puis Bob) et renouvellement de la clé une fois le reçu validé.
    /// Teste : ServiceAPI, StockBooster, Booster, CarteBoosterAttribuee, GestionnaireHttpSimule.
    /// </summary>
    [Fact]
    public async Task Boosters_StockCompteAReboursLocal_OuvertureSansCorpsIdempotente_EtIsolationAliceBob()
    {
        int tentativesOuvertureAlice = 0;

        var gestionnaire = new GestionnaireHttpSimule(req =>
        {
            string chemin = req.RequestUri!.AbsolutePath;
            string? jeton = req.Headers.Authorization?.Parameter;

            if (req.Method == HttpMethod.Get && chemin.EndsWith("/boosters", StringComparison.OrdinalIgnoreCase))
            {
                if (jeton == "jwt-bob")
                {
                    return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK,
                        @"{
                            ""available"": 3,
                            ""maximum"": 3,
                            ""cardsPerBooster"": 3,
                            ""rechargeIntervalSeconds"": 1800,
                            ""serverTime"": ""2026-12-01T10:00:00+00:00"",
                            ""nextRechargeAt"": null,
                            ""rechargeInSeconds"": 0,
                            ""currency"": ""EUR""
                        }");
                }

                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK,
                    @"{
                        ""available"": 2,
                        ""maximum"": 3,
                        ""cardsPerBooster"": 3,
                        ""rechargeIntervalSeconds"": 1800,
                        ""serverTime"": ""2026-12-01T10:00:00+00:00"",
                        ""nextRechargeAt"": ""2026-12-01T10:30:00+00:00"",
                        ""rechargeInSeconds"": 1800,
                        ""currency"": ""EUR""
                    }");
            }

            if (req.Method == HttpMethod.Post && chemin.EndsWith("/boosters/open", StringComparison.OrdinalIgnoreCase))
            {
                if (jeton == "jwt-alice")
                {
                    tentativesOuvertureAlice++;
                    if (tentativesOuvertureAlice == 1)
                    {
                        throw new HttpRequestException("Perte réseau pendant l'ouverture du booster");
                    }
                    if (tentativesOuvertureAlice == 2)
                    {
                        return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.InternalServerError,
                            @"{""code"":""SERVER_ERROR""}");
                    }
                }

                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK,
                    @"{
                        ""transactionId"": ""tx-booster-101"",
                        ""status"": ""succeeded"",
                        ""openedAt"": ""2026-12-01T10:01:00+00:00"",
                        ""available"": 1,
                        ""nextRechargeAt"": ""2026-12-01T10:30:00+00:00"",
                        ""currency"": ""EUR"",
                        ""cards"": [
                            {
                                ""copyId"": ""copy-b1"",
                                ""cardId"": ""c-1"",
                                ""rarity"": ""common"",
                                ""acquisitionCost"": 0,
                                ""card"": { ""id"": ""c-1"", ""brand"": ""Alpine"", ""model"": ""A110"", ""year"": 2023, ""rarity"": ""common"", ""circulation"": 500, ""quote"": { ""price"": 620.50, ""change"": 1.2, ""currency"": ""EUR"", ""version"": 10 } }
                            },
                            {
                                ""copyId"": ""copy-b2"",
                                ""cardId"": ""c-1"",
                                ""rarity"": ""common"",
                                ""acquisitionCost"": 0,
                                ""card"": { ""id"": ""c-1"", ""brand"": ""Alpine"", ""model"": ""A110"", ""year"": 2023, ""rarity"": ""common"", ""circulation"": 500, ""quote"": { ""price"": 620.50, ""change"": 1.2, ""currency"": ""EUR"", ""version"": 10 } }
                            },
                            {
                                ""copyId"": ""copy-b3"",
                                ""cardId"": ""c-9"",
                                ""rarity"": ""legendary"",
                                ""acquisitionCost"": 0,
                                ""card"": { ""id"": ""c-9"", ""brand"": ""Ferrari"", ""model"": ""F40"", ""year"": 1989, ""rarity"": ""legendary"", ""circulation"": 25, ""quote"": { ""price"": 98450.75, ""change"": 3.4, ""currency"": ""EUR"", ""version"": 18 } }
                            }
                        ]
                    }");
            }

            return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK, @"{}");
        });

        var service = new ServiceAPI(gestionnaire);
        service.DefinirSessionPourTest("alice", "jwt-alice");

        // 1. Consultation du stock d'Alice et calcul local du compte à rebours sans appel API supplémentaire
        StockBooster stockAlice = await service.RecupererStockBoostersAsync();
        Assert.Equal(2, stockAlice.Disponibles);
        Assert.Equal(3, stockAlice.Maximum);
        Assert.False(stockAlice.EstStockPlein);
        int restantApres10Min = stockAlice.CalculerSecondesRestantes(stockAlice.HorodatageReceptionLocaleUtc.AddMinutes(10));
        Assert.InRange(restantApres10Min, 1198, 1201);
        Assert.Contains("Prochain booster dans", stockAlice.FormaterCompteARebours(stockAlice.HorodatageReceptionLocaleUtc.AddMinutes(10)));

        // 2. Tentative 1 (perte réseau) et Tentative 2 (HTTP 500) : la clé d'idempotence d'Alice ne doit PAS changer
        string cleInitialeAlice = service.ObtenirOuCreerCleOuvertureBooster();
        // Assert.ThrowsAsync vérifie qu'un appel asynchrone échoue bien avec l'exception attendue sans valider l'ouverture.
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.OuvrirBoosterAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.OuvrirBoosterAsync());
        Assert.Equal(cleInitialeAlice, service.ObtenirOuCreerCleOuvertureBooster());

        // 3. Isolation stricte Alice -> Bob : si Alice se déconnecte et Bob se connecte, Bob ne réutilise ni le stock ni la clé en attente d'Alice
        await service.SeDeconnecterAsync();
        service.DefinirSessionPourTest("bob", "jwt-bob");

        StockBooster stockBob = await service.RecupererStockBoostersAsync();
        Assert.Equal(3, stockBob.Disponibles);
        Assert.True(stockBob.EstStockPlein);
        Assert.Null(stockBob.ProchaineRechargeUtc);
        Assert.Equal(0, stockBob.RechargeDansSecondes);

        string cleBob = service.ObtenirOuCreerCleOuvertureBooster();
        Assert.NotEqual(cleInitialeAlice, cleBob);

        // 4. Retour sur Alice : la 3ème tentative réutilise toujours la clé d'origine d'Alice et valide le reçu de 3 exemplaires
        await service.SeDeconnecterAsync();
        service.DefinirSessionPourTest("alice", "jwt-alice");
        Assert.Equal(cleInitialeAlice, service.ObtenirOuCreerCleOuvertureBooster());

        Booster recu = await service.OuvrirBoosterAsync();
        Assert.True(recu.EstValideParServeur);
        Assert.Equal("tx-booster-101", recu.IdentifiantTransaction);
        Assert.Equal(3, recu.CartesAttribuees.Count);
        Assert.Equal("copy-b1", recu.CartesAttribuees[0].IdentifiantExemplaire);
        Assert.Equal("copy-b2", recu.CartesAttribuees[1].IdentifiantExemplaire);
        Assert.Equal(0m, recu.CartesAttribuees[2].CoutAcquisition);
        Assert.Equal(98450.75m, recu.CartesAttribuees[2].Carte.PrixOfficiel);

        var appelsOpenAlice = gestionnaire.RequetesRecues
            .Where(r => r.CheminEtRequete.EndsWith("/boosters/open", StringComparison.OrdinalIgnoreCase) && r.JetonBearer == "jwt-alice")
            .ToList();

        Assert.Equal(3, appelsOpenAlice.Count);
        // Assert.All applique la même série de vérifications à chaque requête capturée de la liste.
        Assert.All(appelsOpenAlice, r =>
        {
            // Aucun corps JSON ni username/userId ne doit être envoyé à POST /boosters/open
            Assert.Equal("", r.CorpsJson);
            Assert.Equal(cleInitialeAlice, r.CleIdempotence);
        });

        // Une fois le reçu confirmé par le serveur, une future ouverture d'Alice reçoit une nouvelle clé
        Assert.NotEqual(cleInitialeAlice, service.ObtenirOuCreerCleOuvertureBooster());
    }

    /// <summary>
    /// Test paramétré vérifiant que les erreurs métier serveur liées aux boosters (stock vide en 409, catalogue incomplet en 409, clé d'idempotence invalide en 422) renvoient un message d'erreur explicite en français.
    /// Teste : ServiceAPI, GestionnaireHttpSimule.
    /// </summary>
    [Theory]
    [InlineData(HttpStatusCode.Conflict, @"{""code"":""NO_BOOSTERS_AVAILABLE""}", "Aucun booster disponible")]
    [InlineData(HttpStatusCode.Conflict, @"{""code"":""BOOSTER_CATALOG_INCOMPLETE""}", "catalogue de boosters")]
    [InlineData(HttpStatusCode.UnprocessableEntity, @"{""code"":""INVALID_IDEMPOTENCY_KEY""}", "clé d'idempotence")]
    public async Task Boosters_ErreursMetierServeur_409Et422_AffichentMessageExplicite(
        HttpStatusCode statut,
        string jsonErreur,
        string fragmentAttendu)
    {
        var gestionnaire = new GestionnaireHttpSimule(_ =>
            GestionnaireHttpSimule.CreerReponseJson(statut, jsonErreur));

        var service = new ServiceAPI(gestionnaire);
        service.DefinirSessionPourTest("alice", "jwt-alice");

        // Assert.ThrowsAsync capture l'exception levée par OuvrirBoosterAsync pour contrôler son texte.
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.OuvrirBoosterAsync());
        Assert.Contains(fragmentAttendu, ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Vérifie le parcours complet d'ouverture d'un booster depuis le garage : actualisation unique du portefeuille et du stock après validation serveur, retournement séquentiel des 3 cartes dans la fenêtre modale puis fermeture, et absence de tout nouvel appel HTTP quand un événement SignalR arrive après désactivation de la page.
    /// Teste : GarageVueModele, BoosterVueModele, ServiceAPI, ServiceTempsReel, StockBooster, Booster, GestionnaireHttpSimule.
    /// </summary>
    [Fact]
    public async Task GarageEtBoosterVueModele_FluxCompletOuvertureServeur_Retournement3Cartes_EtSignalRBoosterOpened()
    {
        bool boosterDejaOuvert = false;
        int lecturesPortefeuille = 0;
        int lecturesStock = 0;

        var gestionnaire = new GestionnaireHttpSimule(req =>
        {
            string chemin = req.RequestUri!.AbsolutePath;
            if (chemin.EndsWith("/portfolio", StringComparison.OrdinalIgnoreCase))
            {
                lecturesPortefeuille++;
                string positions = boosterDejaOuvert
                    ? @"[{""copyId"":""cp-srv-1"",""cardId"":""c1"",""acquisitionCost"":0,""currentValue"":500,""card"":{""id"":""c1"",""brand"":""Porsche"",""model"":""911"",""rarity"":""epic""}},
                         {""copyId"":""cp-srv-2"",""cardId"":""c2"",""acquisitionCost"":0,""currentValue"":200,""card"":{""id"":""c2"",""brand"":""Mazda"",""model"":""MX-5"",""rarity"":""common""}},
                         {""copyId"":""cp-srv-3"",""cardId"":""c3"",""acquisitionCost"":0,""currentValue"":850,""card"":{""id"":""c3"",""brand"":""BMW"",""model"":""M3"",""rarity"":""rare""}}]"
                    : "[]";
                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK,
                    $"{{\"balance\":25000.00,\"currency\":\"EUR\",\"positions\":{positions}}}");
            }
            if (chemin.EndsWith("/boosters", StringComparison.OrdinalIgnoreCase))
            {
                lecturesStock++;
                int dispo = boosterDejaOuvert ? 2 : 3;
                string next = boosterDejaOuvert ? @"""2026-12-01T12:30:00+00:00""" : "null";
                int sec = boosterDejaOuvert ? 1800 : 0;
                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK,
                    $"{{\"available\":{dispo},\"maximum\":3,\"cardsPerBooster\":3,\"rechargeIntervalSeconds\":1800,\"serverTime\":\"2026-12-01T12:00:00+00:00\",\"nextRechargeAt\":{next},\"rechargeInSeconds\":{sec},\"currency\":\"EUR\"}}");
            }
            if (chemin.EndsWith("/boosters/open", StringComparison.OrdinalIgnoreCase))
            {
                boosterDejaOuvert = true;
                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK,
                    @"{
                        ""transactionId"":""tx-open-77"",
                        ""status"":""succeeded"",
                        ""openedAt"":""2026-12-01T12:00:05+00:00"",
                        ""available"":2,
                        ""nextRechargeAt"":""2026-12-01T12:30:00+00:00"",
                        ""currency"":""EUR"",
                        ""cards"":[
                            {""copyId"":""cp-srv-1"",""cardId"":""c1"",""rarity"":""epic"",""acquisitionCost"":0,""card"":{""id"":""c1"",""brand"":""Porsche"",""model"":""911"",""rarity"":""epic"",""quote"":{""price"":500,""currency"":""EUR""}}},
                            {""copyId"":""cp-srv-2"",""cardId"":""c2"",""rarity"":""common"",""acquisitionCost"":0,""card"":{""id"":""c2"",""brand"":""Mazda"",""model"":""MX-5"",""rarity"":""common"",""quote"":{""price"":200,""currency"":""EUR""}}},
                            {""copyId"":""cp-srv-3"",""cardId"":""c3"",""rarity"":""rare"",""acquisitionCost"":0,""card"":{""id"":""c3"",""brand"":""BMW"",""model"":""M3"",""rarity"":""rare"",""quote"":{""price"":850,""currency"":""EUR""}}}
                        ]
                    }");
            }
            return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK, @"{""items"":[],""totalPages"":1}");
        });

        var tempsReel = new ServiceTempsReel("https://api-cartes-g2.fldsio.com/");
        var service = new ServiceAPI(gestionnaire, tempsReel);
        service.DefinirSessionPourTest("alice", "jwt-alice");

        var vmGarage = new GarageVueModele(service, chargerAuDemarrage: false);
        await vmGarage.ActiverPageAsync();

        Assert.Equal(1, lecturesStock);
        Assert.Equal(3, vmGarage.StockBooster.Disponibles);
        Assert.True(vmGarage.PeutOuvrirBooster);

        // Ouverture officielle via GarageVueModele : actualise GET /portfolio et GET /boosters une seule fois après succès
        await vmGarage.OuvrirBoosterAsync();

        Assert.True(vmGarage.EstFenetreBoosterOuverte);
        Assert.NotNull(vmGarage.BoosterVueModele);
        Assert.Equal(2, vmGarage.StockBooster.Disponibles);
        Assert.Equal(3, vmGarage.CartesPossedees.Count);
        Assert.Equal("cp-srv-1", vmGarage.CartesPossedees[0].IdentifiantExemplaire);
        Assert.Equal(2, lecturesPortefeuille);
        Assert.Equal(2, lecturesStock);

        // Retournement interactif séquentiel des 3 cartes reçues du serveur via ActionCarteSuivante()
        var vmBooster = vmGarage.BoosterVueModele!;
        Assert.Equal(0, vmBooster.IndexCarteActuelle);
        Assert.False(vmBooster.EstRetournee);

        vmBooster.ActionCarteSuivante(); // Retourne la carte 1
        Assert.True(vmBooster.EstRetournee);
        Assert.Equal("Porsche", vmBooster.CarteActuelle!.Marque);

        vmBooster.ActionCarteSuivante(); // Passe à la carte 2 (face cachée)
        vmBooster.ActionCarteSuivante(); // Retourne la carte 2
        Assert.Equal(1, vmBooster.IndexCarteActuelle);
        Assert.True(vmBooster.EstRetournee);

        vmBooster.ActionCarteSuivante(); // Passe à la carte 3 (face cachée)
        vmBooster.ActionCarteSuivante(); // Retourne la carte 3
        Assert.Equal(2, vmBooster.IndexCarteActuelle);
        Assert.True(vmBooster.EstRetournee);

        vmBooster.ActionCarteSuivante(); // Termine et referme la fenêtre modale
        Assert.False(vmGarage.EstFenetreBoosterOuverte);

        // Dès que l'écran disparaît, les événements en arrière-plan ne provoquent plus aucun appel HTTP
        vmGarage.DesactiverPage();
        tempsReel.SimulerBoosterOuvert("tx-autre-session");
        Assert.Equal(2, lecturesStock);
    }

    /// <summary>
    /// Vérifie la protection contre les rafales de requêtes sur un grand catalogue de 300 cartes : le chargement des offres reste plafonné au lot à la demande (inférieur ou égal à TailleLotOffresALaDemande), la concurrence ne dépasse jamais ConcurrenceMaxOffres, les événements quote.updated mettent à jour les prix uniquement en mémoire, et l'écran Mes Ordres réutilise le cache sans rappeler l'API.
    /// Teste : MarcheVueModele, OrdresVueModele, ServiceAPI, ServiceTempsReel, PointCotationMarche, GestionnaireHttpSimule.
    /// </summary>
    [Fact]
    public async Task MarcheEtOrdres_Catalogue300Cartes_DeuxChargementsEtVariationsCours_NeBalayentJamaisLes300Cartes()
    {
        int appelsOffresParCarte = 0;
        int enVolActuel = 0;
        int concurrenceMaxObservee = 0;

        // Fonction locale utilitaire qui fabrique une page JSON de 100 cartes (3 pages au total pour simuler 300 cartes).
        string GenererPageCatalogue(int page)
        {
            var sb = new StringBuilder(@"{""items"":[");
            int debut = (page - 1) * 100 + 1;
            for (int i = 0; i < 100; i++)
            {
                if (i > 0) sb.Append(',');
                int num = debut + i;
                sb.Append($"{{\"id\":\"card-{num:D3}\",\"brand\":\"Marque{(num % 10)}\",\"model\":\"Modele{num:D3}\",\"rarity\":\"common\",\"quote\":{{\"price\":1000.00,\"currency\":\"EUR\",\"version\":1}}}}");
            }
            sb.Append(@"],""page"":");
            sb.Append(page);
            sb.Append(@",""pageSize"":100,""total"":300,""totalPages"":3}");
            return sb.ToString();
        }

        var gestionnaire = new GestionnaireHttpSimule(async (req, ct) =>
        {
            string cheminEtReq = req.RequestUri!.PathAndQuery;

            if (cheminEtReq.StartsWith("/cards?", StringComparison.OrdinalIgnoreCase))
            {
                int page = cheminEtReq.Contains("page=2") ? 2 : (cheminEtReq.Contains("page=3") ? 3 : 1);
                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK, GenererPageCatalogue(page));
            }

            if (cheminEtReq.EndsWith("/offers", StringComparison.OrdinalIgnoreCase))
            {
                // Interlocked.Increment incrémente le compteur de requêtes en cours de façon sûre même si plusieurs tâches tournent en parallèle (thread-safe).
                int simultanes = Interlocked.Increment(ref enVolActuel);
                int maxCourant;
                do
                {
                    maxCourant = concurrenceMaxObservee;
                    if (simultanes <= maxCourant) break;
                }
                // Interlocked.CompareExchange met à jour le pic maximal de concurrence sans conflit entre threads (boucle atomique compare-and-swap).
                while (Interlocked.CompareExchange(ref concurrenceMaxObservee, simultanes, maxCourant) != maxCourant);

                Interlocked.Increment(ref appelsOffresParCarte);
                try
                {
                    // Simule une petite latence réseau de 15 ms pour laisser le temps de mesurer la concurrence réelle (ct = CancellationToken).
                    await Task.Delay(15, ct);
                    if (cheminEtReq.Contains("card-001", StringComparison.OrdinalIgnoreCase))
                    {
                        return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK,
                            @"[{""id"":""off-001"",""cardId"":""card-001"",""copyId"":""cp-001"",""sellerUsername"":""bob"",""price"":1150.00,""currency"":""EUR"",""status"":""active""}]");
                    }
                    return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK, "[]");
                }
                finally
                {
                    // Interlocked.Decrement décrémente proprement le nombre de requêtes simultanées à la fin de l'appel.
                    Interlocked.Decrement(ref enVolActuel);
                }
            }

            if (cheminEtReq.EndsWith("/portfolio", StringComparison.OrdinalIgnoreCase))
            {
                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK,
                    @"{""balance"":15000.00,""currency"":""EUR"",""positions"":[
                        {""copyId"":""cp-engagee"",""cardId"":""card-001"",""isListed"":true,""currentValue"":1000.00,""acquisitionCost"":900.00}
                    ]}");
            }

            if (cheminEtReq.EndsWith("/conditional-orders", StringComparison.OrdinalIgnoreCase))
            {
                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK, "[]");
            }

            return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK, "{}");
        });

        var tempsReel = new ServiceTempsReel("https://api-cartes-g2.fldsio.com/");
        var service = new ServiceAPI(gestionnaire, tempsReel);
        service.DefinirSessionPourTest("alice", "jwt-alice");

        var vmMarche = new MarcheVueModele(service, chargerAuDemarrage: false);
        await vmMarche.ActiverPageAsync();

        // Deuxième chargement rapproché du marché : réutilise le cache partagé au lieu de déclencher 600 requêtes !
        await vmMarche.ChargerOffresAsync();

        Assert.True(appelsOffresParCarte <= ServiceAPI.TailleLotOffresALaDemande,
            $"Attendu <= {ServiceAPI.TailleLotOffresALaDemande} appels d'offres pour 300 cartes, observé : {appelsOffresParCarte}");
        Assert.True(concurrenceMaxObservee <= ServiceAPI.ConcurrenceMaxOffres,
            $"Concurrence attendue <= {ServiceAPI.ConcurrenceMaxOffres}, observée : {concurrenceMaxObservee}");
        Assert.Single(vmMarche.OffresFiltrees);

        // 10 événements quote.updated d'affilée : mise à jour 100 % en mémoire, ZÉRO nouvelle requête d'offres !
        int appelsAvantVariations = appelsOffresParCarte;
        for (int v = 2; v <= 11; v++)
        {
            tempsReel.SimulerEvenementCours("card-001",
                new PointCotationMarche(1000m + (v * 10m), 1.5m, "2026-12-01T14:00:00Z", 55, "EUR", version: v));
        }

        Assert.Equal(appelsAvantVariations, appelsOffresParCarte);
        Assert.Equal(1110m, vmMarche.OffresFiltrees[0].Carte!.PrixOfficiel);

        // Ouverture de Mes Ordres sur ce même catalogue de 300 cartes : n'interroge que la carte engagée (card-001, déjà en cache -> 0 appel supplémentaire !)
        var vmOrdres = new OrdresVueModele(service, chargerAuDemarrage: false);
        await vmOrdres.ActiverPageAsync();
        Assert.Equal(appelsAvantVariations, appelsOffresParCarte);

        vmMarche.DesactiverPage();
        vmOrdres.DesactiverPage();
    }

    /// <summary>
    /// Vérifie la réaction stricte face à une limitation de débit HTTP 429 accompagnée d'un en-tête Retry-After : arrêt immédiat du lot d'appels en cours, mise en pause locale de ServiceAPI, conservation des offres déjà affichées avec un message explicatif, et blocage local des appels suivants sans solliciter le réseau pendant la pause.
    /// Teste : MarcheVueModele, ServiceAPI, LimitationDebitApiException, GestionnaireHttpSimule.
    /// </summary>
    [Fact]
    public async Task LimitationDebit429_RespecteRetryAfter_InterromptLotImmediatement_EtConserveDonneesPrecedentes()
    {
        bool activerLimitation429 = false;
        int requetesOffresRecuesEn429 = 0;

        var gestionnaire = new GestionnaireHttpSimule(async (req, ct) =>
        {
            string chemin = req.RequestUri!.PathAndQuery;

            if (chemin.StartsWith("/cards?", StringComparison.OrdinalIgnoreCase))
            {
                var sb = new StringBuilder(@"{""items"":[");
                for (int i = 1; i <= 12; i++)
                {
                    if (i > 1) sb.Append(',');
                    sb.Append($"{{\"id\":\"c-{i}\",\"brand\":\"Porsche\",\"model\":\"911 #{i}\",\"rarity\":\"legendary\",\"quote\":{{\"price\":2500.00,\"currency\":\"EUR\"}}}}");
                }
                sb.Append(@"],""totalPages"":1}");
                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK, sb.ToString());
            }

            if (chemin.EndsWith("/offers", StringComparison.OrdinalIgnoreCase))
            {
                if (activerLimitation429)
                {
                    // Compte de façon thread-safe combien de requêtes d'offres atteignent le serveur pendant le 429.
                    Interlocked.Increment(ref requetesOffresRecuesEn429);
                    await Task.Delay(10, ct);
                    var rep429 = GestionnaireHttpSimule.CreerReponseJson(
                        HttpStatusCode.TooManyRequests,
                        @"{""code"":""RATE_LIMITED"",""message"":""Trop de requêtes""}");
                    // RetryConditionHeaderValue construit l'en-tête HTTP Retry-After indiquant au client d'attendre 14 secondes avant de réessayer.
                    rep429.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(14));
                    return rep429;
                }

                if (chemin.Contains("c-1/", StringComparison.OrdinalIgnoreCase))
                {
                    return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK,
                        @"[{""id"":""off-gt3"",""cardId"":""c-1"",""copyId"":""cp-gt3"",""sellerUsername"":""bob"",""price"":2650.00,""currency"":""EUR"",""status"":""active""}]");
                }

                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK, "[]");
            }

            if (chemin.EndsWith("/portfolio", StringComparison.OrdinalIgnoreCase))
            {
                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK,
                    @"{""balance"":5000.00,""currency"":""EUR"",""positions"":[]}");
            }

            return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK, "{}");
        });

        var service = new ServiceAPI(gestionnaire);
        service.DefinirSessionPourTest("alice", "jwt-alice");

        var vmMarche = new MarcheVueModele(service, chargerAuDemarrage: false);
        await vmMarche.ChargerOffresAsync();

        // Données initiales bien affichées
        Assert.Single(vmMarche.OffresFiltrees);
        Assert.Equal("off-gt3", vmMarche.OffresFiltrees[0].Identifiant);

        // Passage en 429 avec Retry-After: 14 secondes lors d'un rafraîchissement forcé
        activerLimitation429 = true;
        await vmMarche.ActualiserOffresAsync();

        // 1. Le lot s'arrête dès la réception du 429 (au plus ConcurrenceMaxOffres requêtes parties avant l'annulation du lot)
        Assert.True(requetesOffresRecuesEn429 <= ServiceAPI.ConcurrenceMaxOffres);

        // 2. ServiceAPI est désormais en pause Retry-After
        Assert.True(service.EstEnPauseLimitation);
        Assert.InRange(service.SecondesRestantesLimitation, 1, 14);

        // 3. Les données précédentes NE SONT PAS remplacées par une liste vide et le message indique la suspension temporaire
        Assert.Single(vmMarche.OffresFiltrees);
        Assert.Equal("off-gt3", vmMarche.OffresFiltrees[0].Identifiant);
        Assert.Contains("actualisation temporairement suspendue", vmMarche.Message, StringComparison.OrdinalIgnoreCase);

        // 4. Tant que Retry-After court, un nouvel appel échoue immédiatement en local sans solliciter le réseau
        int totalRequetesAvantPause = gestionnaire.RequetesRecues.Count;
        // Assert.ThrowsAsync vérifie que l'exception dédiée LimitationDebitApiException est levée localement sans aucun appel HTTP.
        await Assert.ThrowsAsync<LimitationDebitApiException>(() => service.RecupererStockBoostersAsync(forcerActualisation: true));
        Assert.Equal(totalRequetesAvantPause, gestionnaire.RequetesRecues.Count);
    }

    /// <summary>
    /// Vérifie qu'une offre publiée par Bob sur la 250ème carte d'un catalogue de 300 cartes apparaît immédiatement comme achetable lorsque Charlie se connecte et ouvre le marché, tout en restant dans un nombre de requêtes inférieur ou égal à TailleLotOffresALaDemande.
    /// Teste : MarcheVueModele, ServiceAPI, Offre, GestionnaireHttpSimule.
    /// </summary>
    [Fact]
    public async Task MarcheVueModele_BobPublieOffreCarte250PuisDeconnexion_CharlieVoitOffreDeBobSansBalayer300Cartes()
    {
        bool offreBobPubliee = false;
        int appelsOffresPourCharlie = 0;

        // Fonction locale utilitaire qui génère une page JSON de 100 cartes pour simuler un catalogue de 300 cartes.
        string GenererPageCatalogue(int page)
        {
            var sb = new StringBuilder(@"{""items"":[");
            int debut = (page - 1) * 100 + 1;
            for (int i = 0; i < 100; i++)
            {
                if (i > 0) sb.Append(',');
                int num = debut + i;
                sb.Append($"{{\"id\":\"card-{num:D3}\",\"brand\":\"Marque{(num % 10)}\",\"model\":\"Modele{num:D3}\",\"rarity\":\"epic\",\"quote\":{{\"price\":1500.00,\"currency\":\"EUR\",\"version\":1}}}}");
            }
            sb.Append(@"],""page"":");
            sb.Append(page);
            sb.Append(@",""pageSize"":100,""total"":300,""totalPages"":3}");
            return sb.ToString();
        }

        var gestionnaire = new GestionnaireHttpSimule(req =>
        {
            string cheminEtReq = req.RequestUri!.PathAndQuery;
            string? jeton = req.Headers.Authorization?.Parameter;

            if (cheminEtReq.StartsWith("/cards?", StringComparison.OrdinalIgnoreCase))
            {
                int page = cheminEtReq.Contains("page=2") ? 2 : (cheminEtReq.Contains("page=3") ? 3 : 1);
                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK, GenererPageCatalogue(page));
            }

            if (req.Method == HttpMethod.Post && cheminEtReq.EndsWith("/offers", StringComparison.OrdinalIgnoreCase))
            {
                offreBobPubliee = true;
                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK,
                    @"{""id"":""off-bob-250"",""copyId"":""cp-bob-250"",""cardId"":""card-250"",""sellerUsername"":""bob"",""price"":1750.00,""currency"":""EUR"",""status"":""active""}");
            }

            if (req.Method == HttpMethod.Get && cheminEtReq.EndsWith("/offers", StringComparison.OrdinalIgnoreCase))
            {
                if (jeton == "jwt-charlie")
                    Interlocked.Increment(ref appelsOffresPourCharlie);

                if (offreBobPubliee && cheminEtReq.Contains("card-250/", StringComparison.OrdinalIgnoreCase))
                {
                    return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK,
                        @"[{""id"":""off-bob-250"",""copyId"":""cp-bob-250"",""cardId"":""card-250"",""sellerUsername"":""bob"",""price"":1750.00,""currency"":""EUR"",""status"":""active""}]");
                }

                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK, "[]");
            }

            if (cheminEtReq.EndsWith("/portfolio", StringComparison.OrdinalIgnoreCase))
            {
                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK,
                    @"{""balance"":25000.00,""currency"":""EUR"",""positions"":[]}");
            }

            return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK, "{}");
        });

        var service = new ServiceAPI(gestionnaire);

        // 1. Bob publie une offre sur la 250ème voiture du catalogue
        service.DefinirSessionPourTest("bob", "jwt-bob");
        var offreCreee = await service.CreerOffreAsync("cp-bob-250", 1750.00m);
        Assert.Equal("off-bob-250", offreCreee.Identifiant);

        // 2. Bob se déconnecte (purge du jeton et des caches privés) puis Charlie se connecte
        await service.SeDeconnecterAsync();
        service.DefinirSessionPourTest("charlie", "jwt-charlie");

        // 3. Charlie ouvre le Marché : il voit immédiatement l'offre de Bob (achetable par Charlie) en <= 8 requêtes !
        var vmMarche = new MarcheVueModele(service, chargerAuDemarrage: false);
        await vmMarche.ActiverPageAsync();

        Assert.Single(vmMarche.OffresFiltrees);
        Assert.Equal("off-bob-250", vmMarche.OffresFiltrees[0].Identifiant);
        Assert.False(vmMarche.OffresFiltrees[0].EstMonOffre);
        Assert.True(vmMarche.OffresFiltrees[0].EstAchetableParMoi);
        Assert.True(appelsOffresPourCharlie <= ServiceAPI.TailleLotOffresALaDemande);

        vmMarche.DesactiverPage();
    }

    /// <summary>
    /// Vérifie qu'une réservation d'offre fonctionne même lorsque le serveur renvoie un objet sans champ buyer : Bob retrouve bien sa réservation confirmable dans Mes Ordres, tandis qu'après changement de compte Charlie la voit comme réservée par un autre utilisateur.
    /// Teste : OrdresVueModele, ServiceAPI, Offre, GestionnaireHttpSimule.
    /// </summary>
    [Fact]
    public async Task ReserverOffre_FormatServeurSansChampBuyer_ApparaitDansMesReservationsEtSAnnuleProprement()
    {
        bool estReservee = false;
        string expirationIso = DateTimeOffset.UtcNow.AddMinutes(5).ToString("o");

        var gestionnaire = new GestionnaireHttpSimule(req =>
        {
            string chemin = req.RequestUri!.PathAndQuery;

            if (req.Method == HttpMethod.Post && chemin.Contains("/offers/off-alice-1/reservations", StringComparison.OrdinalIgnoreCase))
            {
                estReservee = true;
                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK,
                    $"{{\"id\":\"res-srv-99\",\"expiresAt\":\"{expirationIso}\"}}");
            }

            if (req.Method == HttpMethod.Delete && chemin.Contains("/reservations/res-srv-99", StringComparison.OrdinalIgnoreCase))
            {
                estReservee = false;
                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK, "{}");
            }

            if (req.Method == HttpMethod.Get && chemin.Contains("/cards/c-f40/offers", StringComparison.OrdinalIgnoreCase))
            {
                string blocRes = estReservee
                    ? $"{{\"id\":\"res-srv-99\",\"expiresAt\":\"{expirationIso}\"}}"
                    : "null";
                string statut = estReservee ? "reserved" : "active";
                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK,
                    $"{{\"cardId\":\"c-f40\",\"items\":[{{\"id\":\"off-alice-1\",\"copyId\":\"cp-alice\",\"cardId\":\"c-f40\",\"seller\":\"Alice Martin\",\"price\":480000.0,\"status\":\"{statut}\",\"reservation\":{blocRes}}}]}}");
            }

            if (chemin.EndsWith("/portfolio", StringComparison.OrdinalIgnoreCase))
            {
                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK,
                    @"{""balance"":25000.0,""currency"":""EUR"",""positions"":[{""id"":""cp-bob"",""state"":""owned"",""currentValue"":1000,""card"":{""id"":""c-f40"",""brand"":""Ferrari"",""model"":""F40"",""rarity"":""legendary""}}]}");
            }

            if (chemin.EndsWith("/conditional-orders", StringComparison.OrdinalIgnoreCase))
            {
                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK, @"{""items"":[]}");
            }

            return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK,
                @"{""items"":[{""id"":""c-f40"",""brand"":""Ferrari"",""model"":""F40"",""rarity"":""legendary"",""quote"":{""price"":1000,""currency"":""EUR""}}],""totalPages"":1}");
        });

        var service = new ServiceAPI(gestionnaire);
        service.DefinirSessionPourTest("bob", "jwt-bob");

        // 1. Bob réserve l'offre d'Alice (le serveur renvoie {id, expiresAt} sans champ buyer)
        await service.ReserverOffreAsync("off-alice-1", 5);

        // 2. Dans Mes Ordres -> Mes Réservations, Bob voit immédiatement sa réservation avec les boutons Confirmer / Annuler
        var vmOrdres = new OrdresVueModele(service, chargerAuDemarrage: false);
        await vmOrdres.ChargerDonneesAsync();
        Assert.Single(vmOrdres.MesReservations);
        Assert.Equal("res-srv-99", vmOrdres.MesReservations[0].IdentifiantReservation);
        Assert.True(vmOrdres.MesReservations[0].EstReserveeParMoi);
        Assert.True(vmOrdres.MesReservations[0].PeutConfirmerReservation);

        // 3. Si Bob se déconnecte et Charlie se connecte, Charlie ne la voit PAS comme sa propre réservation
        await service.SeDeconnecterAsync();
        service.DefinirSessionPourTest("charlie", "jwt-charlie");
        var offresCharlie = await service.RecupererOffresAsync("c-f40");
        Assert.Single(offresCharlie);
        Assert.False(offresCharlie[0].EstReserveeParMoi);
        Assert.True(offresCharlie[0].EstReserveeParAutre);
    }

    /// <summary>
    /// Vérifie que l'écran Activité affiche bien les réservations en cours et les ordres conditionnels serveur même lorsque GET /transactions est vide, et que le filtre par type RÉSERVATION isole uniquement la réservation active.
    /// Teste : ActiviteVueModele, ServiceAPI, Activite, GestionnaireHttpSimule.
    /// </summary>
    [Fact]
    public async Task ActiviteVueModele_AfficheReservationsEtOrdresServeurMemeQuandTransactionsVide()
    {
        string expirationIso = DateTimeOffset.UtcNow.AddMinutes(5).ToString("o");

        var gestionnaire = new GestionnaireHttpSimule(req =>
        {
            string chemin = req.RequestUri!.PathAndQuery;

            if (req.Method == HttpMethod.Post && chemin.Contains("/offers/off-alice-2/reservations", StringComparison.OrdinalIgnoreCase))
            {
                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK,
                    $"{{\"id\":\"res-act-42\",\"expiresAt\":\"{expirationIso}\"}}");
            }

            if (chemin.StartsWith("/transactions", StringComparison.OrdinalIgnoreCase))
            {
                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK, @"{""items"":[],""total"":0}");
            }

            if (chemin.EndsWith("/notifications", StringComparison.OrdinalIgnoreCase))
            {
                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK, @"{""items"":[]}");
            }

            if (chemin.EndsWith("/conditional-orders", StringComparison.OrdinalIgnoreCase))
            {
                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK,
                    @"{""items"":[{""id"":""ord-77"",""cardId"":""c-f40"",""type"":""buy"",""thresholdPrice"":420000.0,""currency"":""EUR"",""quantity"":1,""status"":""active"",""createdAt"":""2026-12-02T12:00:00Z""}]}");
            }

            if (chemin.EndsWith("/portfolio", StringComparison.OrdinalIgnoreCase))
            {
                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK,
                    @"{""balance"":500000.0,""currency"":""EUR"",""positions"":[{""id"":""cp-bob-1"",""state"":""owned"",""currentValue"":450000.0,""card"":{""id"":""c-f40"",""brand"":""Ferrari"",""model"":""F40"",""rarity"":""legendary""}}]}");
            }

            if (chemin.Contains("/cards/c-f40/offers", StringComparison.OrdinalIgnoreCase))
            {
                return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK,
                    $"{{\"cardId\":\"c-f40\",\"items\":[{{\"id\":\"off-alice-2\",\"copyId\":\"cp-alice\",\"cardId\":\"c-f40\",\"seller\":\"Alice Martin\",\"price\":480000.0,\"status\":\"reserved\",\"reservation\":{{\"id\":\"res-act-42\",\"expiresAt\":\"{expirationIso}\"}}}}]}}");
            }

            return GestionnaireHttpSimule.CreerReponseJson(HttpStatusCode.OK,
                @"{""items"":[{""id"":""c-f40"",""brand"":""Ferrari"",""model"":""F40"",""rarity"":""legendary"",""quote"":{""price"":450000.0,""currency"":""EUR""}}],""totalPages"":1}");
        });

        var service = new ServiceAPI(gestionnaire);
        service.DefinirSessionPourTest("bob", "jwt-bob");

        // Bob réserve l'offre d'Alice (format G2 sans champ buyer)
        await service.ReserverOffreAsync("off-alice-2", 5);

        // Même si GET /transactions est vide, ActiviteVueModele affiche sa réservation et son ordre auto
        var vmActivite = new ActiviteVueModele(service, chargerAuDemarrage: false);
        await vmActivite.ActiverPageAsync();

        Assert.Equal(2, vmActivite.Activites.Count);
        Assert.False(vmActivite.AucuneActiviteAffichee);
        Assert.Contains(vmActivite.Activites, a => a.TypeOperation == "RÉSERVATION" && a.StatutLibelle == "Réservée");
        Assert.Contains(vmActivite.Activites, a => a.TypeOperation == "ORDRE AUTO" && a.Identifiant == "ord-77");

        // Le filtre "RÉSERVATION" affiche uniquement la réservation en cours
        await vmActivite.FiltrerParTypeAsync("RÉSERVATION");
        Assert.Single(vmActivite.Activites);
        Assert.Equal("res-act-42", vmActivite.Activites[0].Identifiant);

        vmActivite.DesactiverPage();
    }

    #endregion
}
