using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Storage;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using AutoMasters.Modeles;

namespace AutoMasters.Services;

/// <summary>
/// Service HTTP centralisé consommant exclusivement le contrat officiel de l'API REST du Groupe 2
/// (https://api-cartes-g2.fldsio.com/) et relayant les événements temps réel du hub SignalR /hubs/market.
/// Le serveur demeure l'unique source de vérité pour les cours, les propriétés, les soldes, les ordres et les transactions.
/// </summary>
public class ServiceAPI : IServiceAPI
{
    #region Attributs

    private const string CleStockageJeton = "automasters_jwt";
    private const string CleStockageRefreshJeton = "automasters_refresh_jwt";
    private const string CleStockageUtilisateur = "automasters_utilisateur";
    private const string UrlApiParDefaut = "https://api-cartes-g2.fldsio.com/";

    private static readonly ServiceAPI instance = new ServiceAPI();

    private readonly HttpClient client;
    private readonly IServiceTempsReel serviceTempsReel;
    private readonly bool utiliserStockagePlateforme;
    private readonly ConcurrentDictionary<string, Carte> dictionnaireCartesServeur = new(StringComparer.OrdinalIgnoreCase);

    // Cache de lecture isolé par compte pour le mode hors ligne uniquement (purgé à la déconnexion - EF004 / §12)
    private readonly ConcurrentDictionary<string, List<Carte>> cacheCatalogueParCompte = new(StringComparer.OrdinalIgnoreCase);

    private string? jetonSession;
    private string? jetonRefreshSession;
    private string utilisateurConnecte = "";
    private string? dernierIdentifiantCorrelation;
    private bool renouvellementJetonEnCours;
    private bool estConnexionEnDirect = true;

    #endregion

    #region Constructeurs

    /// <summary>
    /// Constructeur par défaut pointant vers https://api-cartes-g2.fldsio.com/
    /// </summary>
    public ServiceAPI() : this(null, null, UrlApiParDefaut)
    {
    }

    /// <summary>
    /// Constructeur permettant d'injecter un gestionnaire HTTP simulé, un client temps réel et une URL d'API configurable (§13.3)
    /// </summary>
    public ServiceAPI(
        HttpMessageHandler? gestionnaireHttp = null,
        IServiceTempsReel? serviceTempsReelInjecte = null,
        string urlBase = UrlApiParDefaut)
    {
        string urlNormalisee = NormaliserEtVerifierUrlSecurisee(urlBase);
        utiliserStockagePlateforme = gestionnaireHttp == null;

        client = gestionnaireHttp != null ? new HttpClient(gestionnaireHttp) : new HttpClient();
        client.BaseAddress = new Uri(urlNormalisee);
        client.Timeout = TimeSpan.FromSeconds(15);

        serviceTempsReel = serviceTempsReelInjecte ?? new ServiceTempsReel(urlNormalisee);
        AbonnerEvenementsTempsReel();
    }

    #endregion

    #region Getter/Setter

    /// <summary>
    /// Événement déclenché sur le thread d'interface lorsqu'une transaction ou un événement temps réel modifie l'état
    /// </summary>
    public event Action? DonneesMarcheModifiees;

    /// <summary>
    /// Événement ciblé lorsqu'un événement quote.updated met à jour le cours d'une carte précise
    /// </summary>
    public event Action<string, PointCotationMarche>? CoursCarteMisAJour;

    public static ServiceAPI Instance => instance;

    public HttpClient ClientHttp => client;

    public IServiceTempsReel ClientTempsReel => serviceTempsReel;

    public string? Jeton => jetonSession;

    public string UtilisateurConnecte => utilisateurConnecte;

    public bool EstAuthentifie => !string.IsNullOrWhiteSpace(jetonSession) || client.DefaultRequestHeaders.Authorization != null;

    public bool EstConnexionEnDirect => estConnexionEnDirect;

    public string? DernierIdentifiantCorrelation => dernierIdentifiantCorrelation;

    #endregion

    #region Methodes

    // Configuration HTTPS, corrélation et lecture JSON sûre --------------------------------------

    /// <summary>
    /// Vérifie que l'adresse de l'API utilise HTTPS (ou localhost uniquement en développement documenté - §12)
    /// </summary>
    private static string NormaliserEtVerifierUrlSecurisee(string? urlBrute)
    {
        string candidate = string.IsNullOrWhiteSpace(urlBrute) ? UrlApiParDefaut : urlBrute.Trim();
        if (!candidate.EndsWith("/", StringComparison.Ordinal))
            candidate += "/";

        if (!Uri.TryCreate(candidate, UriKind.Absolute, out Uri? uri))
            throw new ArgumentException("L'adresse de base de l'API est invalide.", nameof(urlBrute));

        bool estHttps = string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
        bool estLocalhost = string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
                            (string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase) || uri.Host == "127.0.0.1");

        if (!estHttps && !estLocalhost)
            throw new InvalidOperationException("Les connexions non chiffrées HTTP vers un serveur distant sont refusées par sécurité.");

        return uri.ToString();
    }

    private static JObject AnalyserObjetJsonSansDate(string json)
    {
        using var lecteurTexte = new StringReader(json);
        using var lecteurJson = new JsonTextReader(lecteurTexte)
        {
            DateParseHandling = DateParseHandling.None,
            FloatParseHandling = FloatParseHandling.Decimal
        };
        return JObject.Load(lecteurJson);
    }

    private static JToken AnalyserJetonJsonSansDate(string json)
    {
        using var lecteurTexte = new StringReader(json);
        using var lecteurJson = new JsonTextReader(lecteurTexte)
        {
            DateParseHandling = DateParseHandling.None,
            FloatParseHandling = FloatParseHandling.Decimal
        };
        return JToken.Load(lecteurJson);
    }

    private static bool LireDateIsoUtc(string? texteDate, out DateTimeOffset dateUtc)
    {
        if (string.IsNullOrWhiteSpace(texteDate))
        {
            dateUtc = default;
            return false;
        }

        return DateTimeOffset.TryParse(
            texteDate.Trim(),
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out dateUtc);
    }

    private static decimal LireDecimalJson(JToken? jeton, decimal valeurDefaut = 0m)
    {
        return Carte.EssayerLireDecimalJson(jeton, out decimal resultat) ? resultat : valeurDefaut;
    }

    private static decimal? LireDecimalNullableJson(JToken? jeton)
    {
        return Carte.EssayerLireDecimalJson(jeton, out decimal resultat) ? resultat : null;
    }

    private bool PeutUtiliserSecureStorage => utiliserStockagePlateforme && Application.Current != null;

    // Abonnement au flux temps réel SignalR (/hubs/market) --------------------------------------

    private void AbonnerEvenementsTempsReel()
    {
        serviceTempsReel.EtatConnexionChange += connecte =>
        {
            estConnexionEnDirect = connecte;
            NotifierInterface(() => DonneesMarcheModifiees?.Invoke());
        };

        serviceTempsReel.CoursMisAJour += (idCarte, point) =>
        {
            estConnexionEnDirect = true;

            // §17.2 : ignore un événement reçu dans le désordre si sa version est plus ancienne que celle déjà connue
            if (dictionnaireCartesServeur.TryGetValue(idCarte, out Carte? carteConnue))
            {
                if (point.Version > 0 && carteConnue.VersionCours > 0 && point.Version < carteConnue.VersionCours)
                    return;

                carteConnue.PrixOfficiel = point.Prix;
                carteConnue.VariationCours = point.Variation;
                carteConnue.DeviseCours = point.Devise;
                if (point.Version > 0)
                    carteConnue.VersionCours = point.Version;
                if (LireDateIsoUtc(point.Horodatage, out DateTimeOffset dto))
                {
                    carteConnue.DateCotationUtc = dto;
                    carteConnue.HorodatageCours = dto.ToLocalTime().ToString("dd/MM/yyyy à HH:mm:ss", CultureInfo.GetCultureInfo("fr-FR"));
                }
            }

            NotifierInterface(() =>
            {
                CoursCarteMisAJour?.Invoke(idCarte, point);
                DonneesMarcheModifiees?.Invoke();
            });
        };

        serviceTempsReel.OffreMiseAJour += _ => NotifierInterface(() => DonneesMarcheModifiees?.Invoke());
        serviceTempsReel.ReservationMiseAJour += _ => NotifierInterface(() => DonneesMarcheModifiees?.Invoke());
        serviceTempsReel.OrdreExecute += _ => NotifierInterface(() => DonneesMarcheModifiees?.Invoke());
        serviceTempsReel.CadeauRecu += _ => NotifierInterface(() => DonneesMarcheModifiees?.Invoke());
    }

    private static void NotifierInterface(Action actionInterface)
    {
        try
        {
            if (Application.Current?.Dispatcher != null)
            {
                Application.Current.Dispatcher.Dispatch(actionInterface);
            }
            else
            {
                actionInterface();
            }
        }
        catch
        {
            // Ignore si aucun thread graphique n'est actif (ex: exécution des tests unitaires)
        }
    }

    // Envoi HTTP centralisé, corrélation, erreurs métier et renouvellement 401 --------------------------------------

    /// <summary>
    /// Crée et envoie une requête HTTP avec identifiant de corrélation, gestion d'expiration 401 (une seule tentative /auth/refresh)
    /// et traduction claire des erreurs réseau/métier sans jamais journaliser de secret (ENF008 / §12).
    /// </summary>
    private async Task<string> EnvoyerEtVerifierServeurAsync(
        Func<HttpRequestMessage> fabriqueRequete,
        CancellationToken jetonAnnulation = default,
        bool autoriserRelanceApresRefresh = true)
    {
        using HttpRequestMessage requete = fabriqueRequete();
        string idCorrelation = Guid.NewGuid().ToString("N");
        if (!requete.Headers.Contains("X-Correlation-ID"))
        {
            requete.Headers.TryAddWithoutValidation("X-Correlation-ID", idCorrelation);
        }
        if (!string.IsNullOrWhiteSpace(jetonSession) && requete.Headers.Authorization == null)
        {
            requete.Headers.Authorization = new AuthenticationHeaderValue("Bearer", jetonSession);
        }

        HttpResponseMessage reponse;
        try
        {
            reponse = await client.SendAsync(requete, jetonAnnulation);
        }
        catch (OperationCanceledException) when (jetonAnnulation.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException)
        {
            estConnexionEnDirect = false;
            JournaliserDiagnosticTechnique("RESEAU", requete.Method.Method, requete.RequestUri?.PathAndQuery, idCorrelation, ex.GetType().Name);
            throw new InvalidOperationException("Impossible de joindre le serveur API. Vérifiez votre connexion réseau puis réessayez.", ex);
        }

        using (reponse)
        {
            if (reponse.Headers.TryGetValues("X-Correlation-ID", out var valeursEntete))
            {
                dernierIdentifiantCorrelation = valeursEntete.FirstOrDefault() ?? idCorrelation;
            }
            else
            {
                dernierIdentifiantCorrelation = idCorrelation;
            }

            // EF003 et REC15 : en cas de 401 hors login/refresh, tente une seule fois POST /auth/refresh puis rejoue la requête
            string cheminRequete = requete.RequestUri?.OriginalString ?? "";
            bool estRouteAuth = cheminRequete.Contains("auth/login", StringComparison.OrdinalIgnoreCase) ||
                                cheminRequete.Contains("auth/refresh", StringComparison.OrdinalIgnoreCase);

            if (reponse.StatusCode == HttpStatusCode.Unauthorized && !estRouteAuth)
            {
                if (autoriserRelanceApresRefresh && !renouvellementJetonEnCours && await RenouvelerJetonAsync())
                {
                    return await EnvoyerEtVerifierServeurAsync(fabriqueRequete, jetonAnnulation, autoriserRelanceApresRefresh: false);
                }

                ViderSessionEtCachePrive();
                if (PeutUtiliserSecureStorage && Shell.Current != null)
                {
                    NotifierInterface(() => _ = Shell.Current.GoToAsync("//ConnexionPage"));
                }
                throw new UnauthorizedAccessException("Votre session a expiré ou a été refusée. Veuillez vous reconnecter.");
            }

            estConnexionEnDirect = (int)reponse.StatusCode < 500;
            return await LireReponseAsync(reponse, requete.Method.Method, cheminRequete);
        }
    }

    private async Task<string> LireReponseAsync(HttpResponseMessage reponse, string methodeHttp = "", string chemin = "")
    {
        string json = await reponse.Content.ReadAsStringAsync();

        if (!reponse.IsSuccessStatusCode)
        {
            ErreurApi? erreur = null;
            try
            {
                if (!string.IsNullOrWhiteSpace(json))
                {
                    erreur = JsonConvert.DeserializeObject<ErreurApi>(json);
                }
            }
            catch (JsonException)
            {
                erreur = null;
            }

            if (!string.IsNullOrWhiteSpace(erreur?.IdentifiantCorrelation))
            {
                dernierIdentifiantCorrelation = erreur.IdentifiantCorrelation;
            }

            JournaliserDiagnosticTechnique(
                "HTTP_" + (int)reponse.StatusCode,
                methodeHttp,
                chemin,
                dernierIdentifiantCorrelation,
                erreur?.Code ?? reponse.StatusCode.ToString());

            string? messageMetier = TraduireCodeErreurMetier(erreur, reponse.StatusCode);
            throw new InvalidOperationException(messageMetier);
        }

        return json;
    }

    /// <summary>
    /// Associe chaque code métier ou statut HTTP (400, 401, 403, 404, 409, 422, 429, 5xx) à un message clair sans exposer de détail interne (§12 / §14.2)
    /// </summary>
    private static string TraduireCodeErreurMetier(ErreurApi? erreur, HttpStatusCode statutHttp)
    {
        string code = (erreur?.Code ?? "").Trim().ToUpperInvariant();
        if (code == "INSUFFICIENT_FUNDS" || code == "INSUFFICIENT_BALANCE")
            return "Solde insuffisant dans votre portefeuille pour réaliser cette opération.";
        if (code == "OFFER_NOT_AVAILABLE" || code == "OFFER_SOLD" || code == "OFFER_EXPIRED")
            return "Cette offre n'est plus disponible sur le marché (déjà vendue, réservée ou retirée).";
        if (code == "ORDER_ALREADY_EXECUTED" || code == "INVALID_ORDER_STATE")
            return "Cet ordre automatique ne peut plus être modifié ou annulé car son état a changé sur le serveur.";
        if (code == "CARD_LOCKED" || code == "COPY_NOT_AVAILABLE" || code == "COPY_ENGAGED")
            return "Cet exemplaire est déjà engagé dans une vente, une réservation ou un ordre incompatible.";
        if (code == "USER_NOT_FOUND" || code == "RECIPIENT_NOT_FOUND")
            return "Le membre destinataire indiqué est introuvable.";

        if (!string.IsNullOrWhiteSpace(erreur?.Message) && (int)statutHttp < 500)
            return erreur!.Message!;

        if (statutHttp == HttpStatusCode.Unauthorized)
            return "Identifiants invalides ou session expirée.";
        if (statutHttp == HttpStatusCode.Forbidden)
            return "Action non autorisée pour votre compte.";
        if (statutHttp == HttpStatusCode.NotFound)
            return "La ressource demandée n'existe plus sur le serveur.";
        if (statutHttp == HttpStatusCode.Conflict)
            return "Opération refusée : l'état de la carte, de l'offre ou de l'ordre a changé sur le serveur.";
        if (statutHttp == HttpStatusCode.UnprocessableEntity)
            return "Les valeurs saisies ne respectent pas les règles métier du serveur.";
        if (statutHttp == HttpStatusCode.TooManyRequests)
            return "Trop de requêtes envoyées sur une courte période. Veuillez patienter quelques secondes.";
        if (statutHttp == HttpStatusCode.BadRequest)
            return "Requête invalide : vérifiez les champs saisis.";

        return "Le serveur est temporairement indisponible. Aucune opération n'a été validée, veuillez réessayer.";
    }

    /// <summary>
    /// ENF008 et §12 : journalise uniquement le contexte technique et l'identifiant de corrélation (jamais de jeton ni de mot de passe)
    /// </summary>
    private static void JournaliserDiagnosticTechnique(string niveau, string methode, string? route, string? idCorrelation, string code)
    {
        Debug.WriteLine($"[AutoMasters][{niveau}] {methode} {route} | Correlation={idCorrelation} | Code={code}");
    }

    // Authentification, SecureStorage et déconnexion propre (EF001 à EF004) --------------------------------------

    public async Task<ReponseConnexion> SeConnecterAsync(string identifiant, string motDePasse)
    {
        if (string.IsNullOrWhiteSpace(identifiant) || string.IsNullOrWhiteSpace(motDePasse))
            throw new ArgumentException("L'identifiant et le mot de passe sont obligatoires.");

        string identifiantPropre = identifiant.Trim();
        var demande = new DemandeConnexion(identifiantPropre, motDePasse);
        string corpsJson = JsonConvert.SerializeObject(demande);

        string resultat = await EnvoyerEtVerifierServeurAsync(
            () => new HttpRequestMessage(HttpMethod.Post, "auth/login")
            {
                Content = new StringContent(corpsJson, Encoding.UTF8, "application/json")
            },
            autoriserRelanceApresRefresh: false);

        ReponseConnexion? connexion;
        try
        {
            connexion = JsonConvert.DeserializeObject<ReponseConnexion>(resultat);
        }
        catch (Exception ex) when (ex is JsonReaderException || ex is JsonSerializationException)
        {
            throw new InvalidOperationException("Le serveur a renvoyé une réponse d'authentification illisible.", ex);
        }

        if (connexion == null || string.IsNullOrWhiteSpace(connexion.JetonAcces))
            throw new InvalidOperationException("Le jeton d'accès est absent de la réponse du serveur.");

        // Nettoyage préventif des données d'un éventuel compte précédent avant d'ouvrir la nouvelle session (REC01)
        ViderSessionEtCachePrive();

        utilisateurConnecte = identifiantPropre.ToLowerInvariant();
        estConnexionEnDirect = true;
        await SauvegarderJetonAsync(connexion.JetonAcces, connexion.JetonRafraichissement, utilisateurConnecte);

        if (utiliserStockagePlateforme)
        {
            _ = serviceTempsReel.ConnecterAsync(() => Task.FromResult(jetonSession));
        }

        NotifierInterface(() => DonneesMarcheModifiees?.Invoke());
        return connexion;
    }

    public async Task<string?> RestaurerAuthentificationAsync()
    {
        if (!string.IsNullOrWhiteSpace(jetonSession))
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jetonSession);
            return jetonSession;
        }

        if (!PeutUtiliserSecureStorage)
            return null;

        try
        {
            string? jeton = await SecureStorage.Default.GetAsync(CleStockageJeton);
            string? jetonRefresh = await SecureStorage.Default.GetAsync(CleStockageRefreshJeton);
            string? compte = await SecureStorage.Default.GetAsync(CleStockageUtilisateur);

            if (!string.IsNullOrWhiteSpace(jeton))
            {
                jetonSession = jeton;
                jetonRefreshSession = jetonRefresh;
                if (!string.IsNullOrWhiteSpace(compte))
                    utilisateurConnecte = compte;

                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jeton);
                _ = serviceTempsReel.ConnecterAsync(() => Task.FromResult<string?>(jetonSession));
                return jeton;
            }
        }
        catch
        {
            // Ignore si le stockage sécurisé de la plateforme n'est pas accessible
        }

        return null;
    }

    private async Task SauvegarderJetonAsync(string jeton, string? jetonRafraichissement = null, string? compte = null)
    {
        jetonSession = jeton;
        if (!string.IsNullOrWhiteSpace(jetonRafraichissement))
            jetonRefreshSession = jetonRafraichissement;

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jeton);

        if (!PeutUtiliserSecureStorage)
            return;

        try
        {
            await SecureStorage.Default.SetAsync(CleStockageJeton, jeton);
            if (!string.IsNullOrWhiteSpace(jetonRafraichissement))
                await SecureStorage.Default.SetAsync(CleStockageRefreshJeton, jetonRafraichissement);
            if (!string.IsNullOrWhiteSpace(compte))
                await SecureStorage.Default.SetAsync(CleStockageUtilisateur, compte);
        }
        catch
        {
            // Ignore si SecureStorage indisponible
        }
    }

    /// <summary>
    /// Renouvelle la session via POST /auth/refresh (EF003 / REC15)
    /// </summary>
    public async Task<bool> RenouvelerJetonAsync()
    {
        if (renouvellementJetonEnCours)
            return false;

        renouvellementJetonEnCours = true;
        try
        {
            if (string.IsNullOrWhiteSpace(jetonRefreshSession) && PeutUtiliserSecureStorage)
            {
                try
                {
                    jetonRefreshSession = await SecureStorage.Default.GetAsync(CleStockageRefreshJeton);
                }
                catch
                {
                    jetonRefreshSession = null;
                }
            }

            if (string.IsNullOrWhiteSpace(jetonRefreshSession))
                return false;

            string json = JsonConvert.SerializeObject(new { refreshToken = jetonRefreshSession });
            using var requete = new HttpRequestMessage(HttpMethod.Post, "auth/refresh")
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
            using var reponse = await client.SendAsync(requete);
            if (!reponse.IsSuccessStatusCode)
                return false;

            string resultat = await reponse.Content.ReadAsStringAsync();
            var connexion = JsonConvert.DeserializeObject<ReponseConnexion>(resultat);
            if (connexion == null || string.IsNullOrWhiteSpace(connexion.JetonAcces))
                return false;

            await SauvegarderJetonAsync(connexion.JetonAcces, connexion.JetonRafraichissement, utilisateurConnecte);
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            renouvellementJetonEnCours = false;
        }
    }

    private void ViderSessionEtCachePrive()
    {
        string ancienCompte = utilisateurConnecte;
        client.DefaultRequestHeaders.Authorization = null;
        jetonSession = null;
        jetonRefreshSession = null;
        utilisateurConnecte = "";

        if (!string.IsNullOrWhiteSpace(ancienCompte))
        {
            cacheCatalogueParCompte.TryRemove(ancienCompte, out _);
        }
        cacheCatalogueParCompte.Clear();

        if (PeutUtiliserSecureStorage)
        {
            try
            {
                SecureStorage.Default.Remove(CleStockageJeton);
                SecureStorage.Default.Remove(CleStockageRefreshJeton);
                SecureStorage.Default.Remove(CleStockageUtilisateur);
            }
            catch
            {
                // Ignore si SecureStorage indisponible
            }
        }
    }

    public async Task SeDeconnecterAsync()
    {
        await serviceTempsReel.DeconnecterAsync();
        ViderSessionEtCachePrive();
    }

    /// <summary>
    /// Permet d'initialiser un jeton de session en mémoire lors des tests automatisés de services
    /// </summary>
    public void DefinirSessionPourTest(string utilisateur, string jetonAcces, string? jetonRafraichissement = null)
    {
        utilisateurConnecte = (utilisateur ?? "").Trim().ToLowerInvariant();
        jetonSession = jetonAcces;
        jetonRefreshSession = jetonRafraichissement;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jetonAcces);
    }

    // Catalogue, fiches voitures et historique de cours officiels (RM001, RM002, EF010 à EF024) --------------------------------------

    private static string? ConvertirRareteVersParametreApi(string? rarete)
    {
        if (string.IsNullOrWhiteSpace(rarete))
            return null;

        string r = rarete.Trim().ToUpperInvariant();
        if (r == "TOUTES" || r == "ALL")
            return null;
        if (r == "LÉGENDAIRE" || r == "LEGENDAIRE" || r == "LEGENDARY")
            return "legendary";
        if (r == "ÉPIQUE" || r == "EPIQUE" || r == "EPIC")
            return "epic";
        if (r == "RARE")
            return "rare";
        if (r == "COMMUNE" || r == "COMMON")
            return "common";
        return rarete.Trim().ToLowerInvariant();
    }

    /// <summary>
    /// Récupère le catalogue officiel depuis GET /cards sans jamais altérer les cours ni mélanger de base locale (RM001 / RM002)
    /// </summary>
    public async Task<List<Carte>> RecupererCatalogueAsync(
        string? recherche = null,
        string? rarete = null,
        string? marque = null,
        string? modele = null,
        string? tri = null,
        CancellationToken jetonAnnulation = default)
    {
        await RestaurerAuthentificationAsync();

        var filtresBase = new List<string>();
        if (!string.IsNullOrWhiteSpace(recherche))
            filtresBase.Add($"search={Uri.EscapeDataString(recherche.Trim())}");
        if (!string.IsNullOrWhiteSpace(marque))
            filtresBase.Add($"brand={Uri.EscapeDataString(marque.Trim())}");
        if (!string.IsNullOrWhiteSpace(modele))
            filtresBase.Add($"model={Uri.EscapeDataString(modele.Trim())}");

        string? rareteApi = ConvertirRareteVersParametreApi(rarete);
        if (!string.IsNullOrWhiteSpace(rareteApi))
            filtresBase.Add($"rarity={Uri.EscapeDataString(rareteApi)}");

        if (!string.IsNullOrWhiteSpace(tri))
            filtresBase.Add($"sort={Uri.EscapeDataString(tri.Trim())}");

        string ConstruireUrlPage(int numeroPage)
        {
            var parametres = new List<string>(filtresBase)
            {
                $"page={numeroPage}",
                "pageSize=100"
            };
            return $"cards?{string.Join("&", parametres)}";
        }

        string jsonPage1 = await EnvoyerEtVerifierServeurAsync(
            () => new HttpRequestMessage(HttpMethod.Get, ConstruireUrlPage(1)),
            jetonAnnulation);

        var (cartesPage1, nombrePages) = ExtrairePageCartes(jsonPage1);
        var resultatSansDoublon = new List<Carte>();
        var idsAjoutes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var carte in cartesPage1)
        {
            if (!string.IsNullOrWhiteSpace(carte.Identifiant) && idsAjoutes.Add(carte.Identifiant))
            {
                dictionnaireCartesServeur[carte.Identifiant] = carte;
                resultatSansDoublon.Add(carte);
            }
        }

        // Si le serveur pagine (ex: 6 pages de 50 cartes = 300 cartes), récupère proprement les pages suivantes sans doublon (EF014)
        if (nombrePages > 1)
        {
            var taches = new List<Task<string>>();
            for (int page = 2; page <= Math.Min(nombrePages, 20); page++)
            {
                int pageCourante = page;
                taches.Add(EnvoyerEtVerifierServeurAsync(
                    () => new HttpRequestMessage(HttpMethod.Get, ConstruireUrlPage(pageCourante)),
                    jetonAnnulation));
            }

            string[] reponses = await Task.WhenAll(taches);
            foreach (string jsonPage in reponses)
            {
                var (cartesPage, _) = ExtrairePageCartes(jsonPage);
                foreach (var carte in cartesPage)
                {
                    if (!string.IsNullOrWhiteSpace(carte.Identifiant) && idsAjoutes.Add(carte.Identifiant))
                    {
                        dictionnaireCartesServeur[carte.Identifiant] = carte;
                        resultatSansDoublon.Add(carte);
                    }
                }
            }
        }

        string cleCompte = string.IsNullOrWhiteSpace(utilisateurConnecte) ? "visiteur" : utilisateurConnecte;
        if (string.IsNullOrWhiteSpace(recherche) && string.IsNullOrWhiteSpace(rareteApi) && string.IsNullOrWhiteSpace(marque) && string.IsNullOrWhiteSpace(modele))
        {
            cacheCatalogueParCompte[cleCompte] = resultatSansDoublon.ToList();
        }

        return resultatSansDoublon;
    }

    public List<Carte> ObtenirCatalogueCacheHorsLigne()
    {
        string cleCompte = string.IsNullOrWhiteSpace(utilisateurConnecte) ? "visiteur" : utilisateurConnecte;
        if (cacheCatalogueParCompte.TryGetValue(cleCompte, out var cache) && cache.Count > 0)
            return cache.ToList();

        return new List<Carte>();
    }

    private static (List<Carte> Cartes, int NombrePages) ExtrairePageCartes(string json)
    {
        try
        {
            JToken jeton = AnalyserJetonJsonSansDate(json);
            if (jeton is JArray tableau)
            {
                var liste = tableau.ToObject<List<Carte>>() ?? new List<Carte>();
                return (liste, 1);
            }

            if (jeton is JObject objet)
            {
                JArray? elements = (objet["items"] as JArray) ?? (objet["cards"] as JArray) ?? (objet["data"] as JArray);
                var liste = elements != null ? (elements.ToObject<List<Carte>>() ?? new List<Carte>()) : new List<Carte>();
                int pages = 1;
                if (objet["totalPages"] != null && int.TryParse(objet["totalPages"]!.ToString(), out int tp) && tp > 1)
                {
                    pages = tp;
                }
                return (liste, pages);
            }

            return (new List<Carte>(), 1);
        }
        catch (Exception ex) when (ex is JsonReaderException || ex is JsonSerializationException)
        {
            throw new InvalidOperationException("Le serveur a renvoyé un format JSON inattendu pour le catalogue.", ex);
        }
    }

    /// <summary>
    /// Récupère la fiche officielle d'une carte via GET /cards/{id}
    /// </summary>
    public async Task<Carte> RecupererFicheCarteAsync(string identifiant, CancellationToken jetonAnnulation = default)
    {
        if (string.IsNullOrWhiteSpace(identifiant))
            throw new ArgumentException("L'identifiant de la carte ne peut pas être vide.", nameof(identifiant));

        await RestaurerAuthentificationAsync();

        string url = $"cards/{Uri.EscapeDataString(identifiant.Trim())}";
        string json = await EnvoyerEtVerifierServeurAsync(
            () => new HttpRequestMessage(HttpMethod.Get, url),
            jetonAnnulation);

        Carte? carte;
        try
        {
            carte = JsonConvert.DeserializeObject<Carte>(json);
        }
        catch (Exception ex) when (ex is JsonReaderException || ex is JsonSerializationException)
        {
            throw new InvalidOperationException("Le serveur a renvoyé des données JSON invalides pour cette fiche.", ex);
        }

        if (carte == null)
            throw new InvalidOperationException($"La fiche de la carte '{identifiant}' est introuvable.");

        if (!string.IsNullOrWhiteSpace(carte.Identifiant))
        {
            dictionnaireCartesServeur[carte.Identifiant] = carte;
        }

        return carte;
    }

    /// <summary>
    /// Récupère l'historique officiel des cotations depuis GET /cards/{id}/quotes?limit={nombrePoints}
    /// sans jamais modifier ni remettre à l'échelle les prix renvoyés par le serveur (RM001).
    /// </summary>
    public async Task<List<PointCotationMarche>> RecupererHistoriqueCoursAsync(
        Carte? carte,
        int nombrePoints = 10,
        CancellationToken jetonAnnulation = default)
    {
        var points = new List<PointCotationMarche>();
        if (carte == null || string.IsNullOrWhiteSpace(carte.Identifiant))
            return points;

        int limite = Math.Clamp(nombrePoints, 3, 50);
        await RestaurerAuthentificationAsync();

        try
        {
            string url = $"cards/{Uri.EscapeDataString(carte.Identifiant.Trim())}/quotes?limit={limite}";
            string json = await EnvoyerEtVerifierServeurAsync(
                () => new HttpRequestMessage(HttpMethod.Get, url),
                jetonAnnulation);

            JToken jeton = AnalyserJetonJsonSansDate(json);
            JArray? tableau = jeton is JArray arr
                ? arr
                : (jeton["items"] as JArray) ?? (jeton["quotes"] as JArray);

            if (tableau != null)
            {
                var listeServeur = tableau.ToObject<List<PointCotationMarche>>() ?? new List<PointCotationMarche>();
                points = listeServeur
                    .Where(p => p.Prix > 0m)
                    .TakeLast(limite)
                    .ToList();
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // EF023 et REC04 : signale explicitement que le flux est interrompu tout en conservant la dernière valeur connue
            estConnexionEnDirect = false;
        }

        if (points.Count == 0 && carte.PrixOfficiel > 0m)
        {
            points.Add(new PointCotationMarche(
                carte.PrixOfficiel,
                carte.VariationCours,
                carte.HorodatageCours,
                54,
                carte.DeviseCours,
                carte.VersionCours));
        }

        if (points.Count > 0)
        {
            // Seule la hauteur graphique en pixels (22..86 px) est proportionnée entre le plus bas et le plus haut : le Prix decimal reste intact
            decimal minPrix = points.Min(p => p.Prix);
            decimal maxPrix = points.Max(p => p.Prix);
            decimal ecart = maxPrix - minPrix;

            foreach (var point in points)
            {
                if (ecart <= 0.0001m)
                {
                    point.HauteurBarre = 54;
                }
                else
                {
                    double ratio = (double)((point.Prix - minPrix) / ecart);
                    point.HauteurBarre = Math.Round(22.0 + (ratio * 64.0), 1);
                }
            }

            if (estConnexionEnDirect)
            {
                var dernier = points.Last();
                carte.PrixOfficiel = dernier.Prix;
                carte.VariationCours = dernier.Variation;
                carte.DeviseCours = dernier.Devise;
                if (dernier.Version > 0)
                    carte.VersionCours = dernier.Version;
                if (LireDateIsoUtc(dernier.Horodatage, out DateTimeOffset dto))
                {
                    carte.DateCotationUtc = dto;
                    carte.HorodatageCours = dto.ToLocalTime().ToString("dd/MM/yyyy à HH:mm:ss", CultureInfo.GetCultureInfo("fr-FR"));
                }
            }
        }

        return points;
    }

    private async Task AssurerDictionnaireCartesAsync(CancellationToken jetonAnnulation = default)
    {
        if (dictionnaireCartesServeur.IsEmpty)
        {
            try
            {
                await RecupererCatalogueAsync(jetonAnnulation: jetonAnnulation);
            }
            catch
            {
                // Continue avec les cartes déjà connues si l'appel de préchargement échoue
            }
        }
    }

    private Carte ResoudreCarteConnue(string? identifiantCarte, JToken? jetonCarte = null, JToken? jetonParent = null)
    {
        if (jetonCarte != null && jetonCarte.Type == JTokenType.Object)
        {
            var carteDepuisJson = jetonCarte.ToObject<Carte>();
            if (carteDepuisJson != null && !string.IsNullOrWhiteSpace(carteDepuisJson.Marque))
            {
                if (!string.IsNullOrWhiteSpace(carteDepuisJson.Identifiant))
                    dictionnaireCartesServeur[carteDepuisJson.Identifiant] = carteDepuisJson;
                return carteDepuisJson;
            }
        }

        if (!string.IsNullOrWhiteSpace(identifiantCarte) &&
            dictionnaireCartesServeur.TryGetValue(identifiantCarte.Trim(), out Carte? carteEnCache))
        {
            return carteEnCache;
        }

        if (jetonParent != null && jetonParent.Type == JTokenType.Object)
        {
            string marque = (string?)jetonParent["brand"] ?? (string?)jetonParent["cardBrand"] ?? "";
            string modele = (string?)jetonParent["model"] ?? (string?)jetonParent["cardModel"] ?? "";
            if (!string.IsNullOrWhiteSpace(marque) || !string.IsNullOrWhiteSpace(modele))
            {
                return new Carte(
                    identifiantCarte ?? "",
                    marque,
                    modele,
                    (string?)jetonParent["variant"],
                    jetonParent["year"] != null ? (int)jetonParent["year"]! : 0,
                    0,
                    (string?)jetonParent["rarity"] ?? "COMMUNE",
                    LireDecimalJson(jetonParent["currentValue"] ?? jetonParent["price"]),
                    jetonParent["circulation"] != null ? (int)jetonParent["circulation"]! : 0,
                    (string?)jetonParent["imageUrl"] ?? "");
            }
        }

        return new Carte
        {
            Identifiant = identifiantCarte ?? "",
            Marque = "Véhicule",
            Modele = string.IsNullOrWhiteSpace(identifiantCarte) ? "" : $"#{identifiantCarte.Substring(0, Math.Min(8, identifiantCarte.Length))}"
        };
    }

    // Portefeuille officiel du serveur (GET /portfolio - Point 3, RM010, EF050 à EF053) --------------------------------------

    /// <summary>
    /// Récupère et exploite directement le portefeuille officiel renvoyé par GET /portfolio
    /// (solde, positions/exemplaires, coûts d'acquisition, valeurs actuelles et performance globale du serveur).
    /// </summary>
    public async Task<Portefeuille> RecupererPortefeuilleAsync(CancellationToken jetonAnnulation = default)
    {
        await RestaurerAuthentificationAsync();
        await AssurerDictionnaireCartesAsync(jetonAnnulation);

        string json = await EnvoyerEtVerifierServeurAsync(
            () => new HttpRequestMessage(HttpMethod.Get, "portfolio"),
            jetonAnnulation);

        try
        {
            JToken jeton = AnalyserJetonJsonSansDate(json);
            var portefeuille = new Portefeuille();

            JArray? tableauPositions = null;
            if (jeton is JArray tableauDirect)
            {
                tableauPositions = tableauDirect;
            }
            else if (jeton is JObject objet)
            {
                portefeuille.Devise = (string?)objet["currency"] ?? "EUR";
                portefeuille.Solde = LireDecimalJson(objet["balance"] ?? objet["cash"] ?? objet["availableBalance"] ?? objet["credits"]);
                portefeuille.ValeurTotaleServeur = LireDecimalNullableJson(
                    objet["totalValuation"] ?? objet["totalValue"] ?? objet["portfolioValue"] ?? objet["cardsValue"] ?? objet["holdingsValue"]);
                portefeuille.TotalGainPerteServeur = LireDecimalNullableJson(
                    objet["totalProfitLoss"] ?? objet["totalGainLoss"] ?? objet["totalPnl"] ?? objet["profitLoss"] ?? objet["gainLoss"]);
                portefeuille.PourcentagePerformanceServeur = LireDecimalNullableJson(
                    objet["totalProfitLossPercent"] ?? objet["totalGainLossPercent"] ?? objet["profitLossPercent"] ?? objet["performancePercent"]);

                tableauPositions = (objet["positions"] as JArray)
                    ?? (objet["items"] as JArray)
                    ?? (objet["copies"] as JArray)
                    ?? (objet["ownedCards"] as JArray)
                    ?? (objet["cards"] as JArray);
            }

            var listePositions = new List<CartePossedee>();
            if (tableauPositions != null)
            {
                foreach (JToken element in tableauPositions)
                {
                    string idCopie = (string?)element["copyId"] ?? (string?)element["id"] ?? "";
                    string idCarte = (string?)element["cardId"] ?? (string?)element["card"]?["id"] ?? "";
                    Carte carteAssociee = ResoudreCarteConnue(idCarte, element["card"], element);

                    int quantite = element["quantity"] != null && int.TryParse(element["quantity"]!.ToString(), out int qte) && qte > 0
                        ? qte
                        : 1;

                    decimal? coutAcquisition = LireDecimalNullableJson(
                        element["acquisitionCost"] ?? element["purchasePrice"] ?? element["acquisitionPrice"] ?? element["costBasis"] ?? element["cost"]);

                    decimal valeurActuelle = LireDecimalJson(
                        element["currentValue"] ?? element["currentPrice"] ?? element["marketValue"] ?? element["unitValue"] ?? element["card"]?["quote"]?["price"],
                        carteAssociee.PrixOfficiel);

                    decimal? gainPerte = LireDecimalNullableJson(
                        element["gainLoss"] ?? element["profitLoss"] ?? element["pnl"] ?? element["unrealizedGainLoss"]);

                    decimal? pctGainPerte = LireDecimalNullableJson(
                        element["gainLossPercent"] ?? element["profitLossPercent"] ?? element["pnlPercent"]);

                    string statutEx = (string?)element["status"] ?? "available";
                    bool estEngagee = (element["isListed"] != null && (bool)element["isListed"]!)
                                      || (element["isReserved"] != null && (bool)element["isReserved"]!)
                                      || (element["isLocked"] != null && (bool)element["isLocked"]!)
                                      || !string.IsNullOrWhiteSpace((string?)element["activeOfferId"]);

                    var position = new CartePossedee(
                        idCopie,
                        carteAssociee,
                        valeurActuelle,
                        quantite,
                        coutAcquisition,
                        gainPerte,
                        pctGainPerte,
                        estEngagee)
                    {
                        IdentifiantCarte = string.IsNullOrWhiteSpace(idCarte) ? carteAssociee.Identifiant : idCarte,
                        StatutExemplaire = statutEx
                    };

                    listePositions.Add(position);
                }
            }

            portefeuille.CartesPossedees = new ObservableCollection<CartePossedee>(listePositions);
            return portefeuille;
        }
        catch (Exception ex) when (ex is JsonReaderException || ex is JsonSerializationException)
        {
            throw new InvalidOperationException("Le serveur a renvoyé des données JSON invalides pour le portefeuille.", ex);
        }
    }

    public async Task<ObservableCollection<CartePossedee>> RecupererCartesPossedeesAsync(CancellationToken jetonAnnulation = default)
    {
        var portefeuille = await RecupererPortefeuilleAsync(jetonAnnulation);
        return portefeuille.CartesPossedees;
    }

    // Marché : offres serveur, achat immédiat idempotent avec reçu, et réservations (EF030 à EF036, RM003 à RM006) --------------------------------------

    /// <summary>
    /// Récupère les offres disponibles depuis la route officielle GET /cards/{id}/offers
    /// (pour une carte précise ou agrégée sur les cartes du catalogue avec parallélisme borné).
    /// </summary>
    public async Task<List<Offre>> RecupererOffresAsync(string? identifiantCarte = null, CancellationToken jetonAnnulation = default)
    {
        await RestaurerAuthentificationAsync();
        await AssurerDictionnaireCartesAsync(jetonAnnulation);

        if (!string.IsNullOrWhiteSpace(identifiantCarte))
        {
            return await RecupererOffresPourUneCarteAsync(identifiantCarte.Trim(), jetonAnnulation);
        }

        // Le contrat OpenAPI du serveur expose GET /cards/{id}/offers par carte : on interroge les cartes du catalogue avec un sémaphore borné
        var cartesConnues = dictionnaireCartesServeur.Values
            .Where(c => !string.IsNullOrWhiteSpace(c.Identifiant))
            .ToList();

        var offresTrouvees = new ConcurrentBag<Offre>();
        using var semaphore = new SemaphoreSlim(16);

        var taches = cartesConnues.Select(async carte =>
        {
            await semaphore.WaitAsync(jetonAnnulation);
            try
            {
                var offresCarte = await RecupererOffresPourUneCarteAsync(carte.Identifiant, jetonAnnulation, silencieuxSurErreurUnitaire: true);
                foreach (var offre in offresCarte)
                {
                    offresTrouvees.Add(offre);
                }
            }
            finally
            {
                semaphore.Release();
            }
        });

        await Task.WhenAll(taches);

        return offresTrouvees
            .OrderByDescending(o => o.DateCreation ?? DateTimeOffset.MinValue)
            .ThenBy(o => o.Prix)
            .ToList();
    }

    private async Task<List<Offre>> RecupererOffresPourUneCarteAsync(
        string identifiantCarte,
        CancellationToken jetonAnnulation,
        bool silencieuxSurErreurUnitaire = false)
    {
        try
        {
            string url = $"cards/{Uri.EscapeDataString(identifiantCarte)}/offers";
            string json = await EnvoyerEtVerifierServeurAsync(
                () => new HttpRequestMessage(HttpMethod.Get, url),
                jetonAnnulation);

            JToken jeton = AnalyserJetonJsonSansDate(json);
            JArray? tableau = jeton is JArray arr
                ? arr
                : (jeton["items"] as JArray) ?? (jeton["offers"] as JArray) ?? (jeton["data"] as JArray);

            var resultat = new List<Offre>();
            if (tableau == null)
                return resultat;

            foreach (JToken element in tableau)
            {
                var offre = ExtraireOffreDepuisJson(element, identifiantCarte);
                if (offre != null &&
                    !string.Equals(offre.Statut, "sold", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(offre.Statut, "cancelled", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(offre.Statut, "expired", StringComparison.OrdinalIgnoreCase))
                {
                    resultat.Add(offre);
                }
            }

            return resultat;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch when (silencieuxSurErreurUnitaire)
        {
            return new List<Offre>();
        }
    }

    private Offre? ExtraireOffreDepuisJson(JToken element, string? idCarteDefaut = null)
    {
        if (element == null || element.Type != JTokenType.Object)
            return null;

        var offre = element.ToObject<Offre>();
        if (offre == null)
            return null;

        string idCarte = !string.IsNullOrWhiteSpace(offre.IdentifiantCarte)
            ? offre.IdentifiantCarte
            : ((string?)element["cardId"] ?? idCarteDefaut ?? "");

        offre.IdentifiantCarte = idCarte;
        if (offre.Carte == null || string.IsNullOrWhiteSpace(offre.Carte.Marque))
        {
            offre.Carte = ResoudreCarteConnue(idCarte, element["card"], element);
        }
        offre.UtilisateurCourant = utilisateurConnecte;

        if (LireDateIsoUtc((string?)element["expiresAt"] ?? (string?)element["reservationExpiresAt"], out DateTimeOffset expUtc))
        {
            offre.DateExpiration = expUtc.UtcDateTime;
        }

        return offre;
    }

    /// <summary>
    /// Crée une offre de vente sur un exemplaire possédé via POST /offers (EF031)
    /// </summary>
    public async Task<Offre> CreerOffreAsync(string identifiantExemplaire, decimal prix)
    {
        if (string.IsNullOrWhiteSpace(identifiantExemplaire))
            throw new ArgumentException("L'identifiant de l'exemplaire ne peut pas être vide.", nameof(identifiantExemplaire));
        if (prix <= 0m)
            throw new ArgumentException("Le prix de vente doit être strictement supérieur à zéro.", nameof(prix));

        await RestaurerAuthentificationAsync();

        string cleIdempotence = Guid.NewGuid().ToString();
        string jsonDemande = JsonConvert.SerializeObject(new
        {
            copyId = identifiantExemplaire.Trim(),
            price = Math.Round(prix, 2)
        });

        string resultat = await EnvoyerEtVerifierServeurAsync(() =>
        {
            var req = new HttpRequestMessage(HttpMethod.Post, "offers")
            {
                Content = new StringContent(jsonDemande, Encoding.UTF8, "application/json")
            };
            req.Headers.Add("Idempotency-Key", cleIdempotence);
            return req;
        });

        JToken jeton = AnalyserJetonJsonSansDate(resultat);
        Offre? offre = ExtraireOffreDepuisJson(jeton);
        if (offre == null || string.IsNullOrWhiteSpace(offre.Identifiant))
            throw new InvalidOperationException("L'offre n'a pas été confirmée avec un identifiant valide par le serveur.");

        if (string.IsNullOrWhiteSpace(offre.Vendeur))
            offre.Vendeur = utilisateurConnecte;

        NotifierInterface(() => DonneesMarcheModifiees?.Invoke());
        return offre;
    }

    /// <summary>
    /// Modifie le prix d'une offre active via PATCH /offers/{id} (EF032)
    /// </summary>
    public async Task<bool> ModifierOffreAsync(string identifiantOffre, decimal nouveauPrix)
    {
        if (string.IsNullOrWhiteSpace(identifiantOffre))
            throw new ArgumentException("L'identifiant de l'offre est obligatoire.", nameof(identifiantOffre));
        if (nouveauPrix <= 0m)
            throw new ArgumentException("Le nouveau prix doit être strictement supérieur à zéro.", nameof(nouveauPrix));

        await RestaurerAuthentificationAsync();

        string json = JsonConvert.SerializeObject(new { price = Math.Round(nouveauPrix, 2) });
        await EnvoyerEtVerifierServeurAsync(() => new HttpRequestMessage(HttpMethod.Patch, $"offers/{Uri.EscapeDataString(identifiantOffre.Trim())}")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        });

        NotifierInterface(() => DonneesMarcheModifiees?.Invoke());
        return true;
    }

    /// <summary>
    /// Retire une offre active via DELETE /offers/{id} (EF032)
    /// </summary>
    public async Task<bool> RetirerOffreAsync(string identifiantOffre)
    {
        if (string.IsNullOrWhiteSpace(identifiantOffre))
            throw new ArgumentException("L'identifiant de l'offre est obligatoire.", nameof(identifiantOffre));

        await RestaurerAuthentificationAsync();

        await EnvoyerEtVerifierServeurAsync(() =>
            new HttpRequestMessage(HttpMethod.Delete, $"offers/{Uri.EscapeDataString(identifiantOffre.Trim())}"));

        NotifierInterface(() => DonneesMarcheModifiees?.Invoke());
        return true;
    }

    /// <summary>
    /// Pose une réservation temporaire sur une offre via POST /offers/{id}/reservations (RM004, EF033, EF035)
    /// </summary>
    public async Task<Offre> ReserverOffreAsync(string identifiantOffre, int dureeMinutes = 5)
    {
        if (string.IsNullOrWhiteSpace(identifiantOffre))
            throw new ArgumentException("L'identifiant de l'offre ne peut pas être vide.", nameof(identifiantOffre));

        await RestaurerAuthentificationAsync();

        int dureeValide = Math.Clamp(dureeMinutes, 1, 60);
        string cleIdempotence = Guid.NewGuid().ToString();
        string jsonDemande = JsonConvert.SerializeObject(new { durationMinutes = dureeValide });

        string jsonReponse = await EnvoyerEtVerifierServeurAsync(() =>
        {
            var req = new HttpRequestMessage(HttpMethod.Post, $"offers/{Uri.EscapeDataString(identifiantOffre.Trim())}/reservations")
            {
                Content = new StringContent(jsonDemande, Encoding.UTF8, "application/json")
            };
            req.Headers.Add("Idempotency-Key", cleIdempotence);
            return req;
        });

        var offreReservee = new Offre
        {
            Identifiant = identifiantOffre.Trim(),
            Statut = "reserved",
            EstReservee = true,
            ReservePar = utilisateurConnecte,
            UtilisateurCourant = utilisateurConnecte,
            DateExpiration = DateTime.UtcNow.AddMinutes(dureeValide)
        };

        if (!string.IsNullOrWhiteSpace(jsonReponse))
        {
            JObject obj = AnalyserObjetJsonSansDate(jsonReponse);
            offreReservee.IdentifiantReservation = (string?)obj["id"] ?? (string?)obj["reservationId"];
            if (LireDateIsoUtc((string?)obj["expiresAt"], out DateTimeOffset expServeur))
            {
                offreReservee.DateExpiration = expServeur.UtcDateTime;
            }
        }

        NotifierInterface(() => DonneesMarcheModifiees?.Invoke());
        return offreReservee;
    }

    /// <summary>
    /// Annule une réservation active via DELETE /reservations/{id} (EF034)
    /// </summary>
    public async Task<bool> AnnulerReservationAsync(string identifiantReservationOuOffre)
    {
        if (string.IsNullOrWhiteSpace(identifiantReservationOuOffre))
            throw new ArgumentException("L'identifiant de la réservation est obligatoire.", nameof(identifiantReservationOuOffre));

        await RestaurerAuthentificationAsync();

        await EnvoyerEtVerifierServeurAsync(() =>
            new HttpRequestMessage(HttpMethod.Delete, $"reservations/{Uri.EscapeDataString(identifiantReservationOuOffre.Trim())}"));

        NotifierInterface(() => DonneesMarcheModifiees?.Invoke());
        return true;
    }

    /// <summary>
    /// Exécute un achat immédiat sur une offre via POST /orders/buy avec clé d'idempotence (RM005, RM006, EF030, EF035, REC05, REC06, REC07).
    /// Exige un statut final positif et un identifiant de transaction serveur avant de confirmer la transaction.
    /// </summary>
    public async Task<RecuTransaction> AcheterOffreAsync(string identifiantOffre, string? cleIdempotence = null)
    {
        if (string.IsNullOrWhiteSpace(identifiantOffre))
            throw new ArgumentException("L'identifiant de l'offre ne peut pas être vide.", nameof(identifiantOffre));

        await RestaurerAuthentificationAsync();

        string cleEffective = string.IsNullOrWhiteSpace(cleIdempotence)
            ? Guid.NewGuid().ToString()
            : cleIdempotence.Trim();

        string jsonDemande = JsonConvert.SerializeObject(new
        {
            offerId = identifiantOffre.Trim()
        });

        string jsonReponse = await EnvoyerEtVerifierServeurAsync(() =>
        {
            var req = new HttpRequestMessage(HttpMethod.Post, "orders/buy")
            {
                Content = new StringContent(jsonDemande, Encoding.UTF8, "application/json")
            };
            req.Headers.Add("Idempotency-Key", cleEffective);
            return req;
        });

        RecuTransaction? recu = null;
        if (!string.IsNullOrWhiteSpace(jsonReponse))
        {
            JObject obj = AnalyserObjetJsonSansDate(jsonReponse);
            string idTx = (string?)obj["transactionId"]
                          ?? (string?)obj["id"]
                          ?? (string?)obj["transaction"]?["id"]
                          ?? "";
            string statut = (string?)obj["status"]
                            ?? (string?)obj["transaction"]?["status"]
                            ?? "completed";
            decimal montant = LireDecimalJson(
                obj["amount"] ?? obj["price"] ?? obj["totalAmount"] ?? obj["transaction"]?["amount"]);
            string devise = (string?)obj["currency"]
                            ?? (string?)obj["transaction"]?["currency"]
                            ?? "EUR";

            DateTimeOffset horodatage = DateTimeOffset.UtcNow;
            if (LireDateIsoUtc((string?)obj["createdAt"] ?? (string?)obj["executedAt"] ?? (string?)obj["timestamp"], out DateTimeOffset dto))
            {
                horodatage = dto;
            }

            recu = new RecuTransaction(idTx, statut, montant, devise, identifiantOffre.Trim(), cleEffective, horodatage);
        }

        // RM005 : une transaction n'est réussie que si le serveur renvoie un statut final positif et un identifiant de transaction
        if (recu == null || !recu.EstValideParServeur)
        {
            throw new InvalidOperationException("Le serveur n'a pas renvoyé d'identifiant de transaction final valide. Vérifiez votre historique avant toute nouvelle tentative.");
        }

        NotifierInterface(() => DonneesMarcheModifiees?.Invoke());
        return recu;
    }

    // Ordres automatiques gérés et déclenchés par le serveur (Point 4, RM007, RM008, EF040 à EF044) --------------------------------------

    /// <summary>
    /// Récupère la liste des ordres conditionnels directement depuis GET /conditional-orders (aucun déclenchement côté client).
    /// </summary>
    public async Task<List<OrdreConditionnel>> RecupererOrdresConditionnelsAsync(CancellationToken jetonAnnulation = default)
    {
        await RestaurerAuthentificationAsync();
        await AssurerDictionnaireCartesAsync(jetonAnnulation);

        string json = await EnvoyerEtVerifierServeurAsync(
            () => new HttpRequestMessage(HttpMethod.Get, "conditional-orders"),
            jetonAnnulation);

        JToken jeton = AnalyserJetonJsonSansDate(json);
        JArray? tableau = jeton is JArray arr
            ? arr
            : (jeton["items"] as JArray) ?? (jeton["orders"] as JArray) ?? (jeton["data"] as JArray);

        var liste = new List<OrdreConditionnel>();
        if (tableau == null)
            return liste;

        foreach (JToken element in tableau)
        {
            var ordre = element.ToObject<OrdreConditionnel>();
            if (ordre == null)
                continue;

            if (ordre.Carte == null || string.IsNullOrWhiteSpace(ordre.Carte.Marque))
            {
                ordre.Carte = ResoudreCarteConnue(ordre.IdentifiantCarte, element["card"], element);
            }

            if (LireDateIsoUtc((string?)element["createdAt"], out DateTimeOffset creeUtc))
                ordre.DateCreation = creeUtc;
            if (LireDateIsoUtc((string?)element["expiresAt"], out DateTimeOffset expUtc))
                ordre.DateExpiration = expUtc;
            if (LireDateIsoUtc((string?)element["executedAt"], out DateTimeOffset execUtc))
                ordre.DateExecution = execUtc;

            liste.Add(ordre);
        }

        return liste
            .OrderByDescending(o => o.DateCreation)
            .ToList();
    }

    /// <summary>
    /// Crée un ordre automatique sur le serveur via POST /conditional-orders (EF040, EF041)
    /// </summary>
    public async Task<OrdreConditionnel> CreerOrdreConditionnelAsync(
        string typeOrdre,
        Carte carte,
        decimal seuilPrix,
        string? identifiantExemplaire = null,
        int quantite = 1,
        DateTime? dateExpirationUtc = null)
    {
        if (carte == null || string.IsNullOrWhiteSpace(carte.Identifiant))
            throw new ArgumentException("Une carte valide du catalogue est obligatoire.", nameof(carte));
        if (seuilPrix <= 0m)
            throw new ArgumentException("Le seuil de prix doit être strictement supérieur à zéro.", nameof(seuilPrix));

        await RestaurerAuthentificationAsync();

        string typeNormalise = string.Equals(typeOrdre, "sell", StringComparison.OrdinalIgnoreCase) ? "sell" : "buy";
        if (typeNormalise == "sell" && string.IsNullOrWhiteSpace(identifiantExemplaire))
            throw new ArgumentException("Un exemplaire possédé éligible est obligatoire pour créer un ordre de vente.", nameof(identifiantExemplaire));

        DateTime expiration = (dateExpirationUtc ?? DateTime.UtcNow.AddDays(7)).ToUniversalTime();
        string jsonDemande = JsonConvert.SerializeObject(new
        {
            type = typeNormalise,
            cardId = carte.Identifiant.Trim(),
            copyId = typeNormalise == "sell" ? identifiantExemplaire!.Trim() : (string?)null,
            threshold = Math.Round(seuilPrix, 2),
            quantity = Math.Max(1, quantite),
            expiresAt = expiration.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)
        });

        string jsonReponse = await EnvoyerEtVerifierServeurAsync(() =>
            new HttpRequestMessage(HttpMethod.Post, "conditional-orders")
            {
                Content = new StringContent(jsonDemande, Encoding.UTF8, "application/json")
            });

        JObject obj = AnalyserObjetJsonSansDate(jsonReponse);
        var ordreCree = obj.ToObject<OrdreConditionnel>() ?? new OrdreConditionnel();
        if (string.IsNullOrWhiteSpace(ordreCree.Identifiant))
            ordreCree.Identifiant = (string?)obj["id"] ?? "";
        if (ordreCree.Carte == null || string.IsNullOrWhiteSpace(ordreCree.Carte.Marque))
            ordreCree.Carte = carte;
        if (ordreCree.SeuilPrix <= 0m)
            ordreCree.SeuilPrix = Math.Round(seuilPrix, 2);

        NotifierInterface(() => DonneesMarcheModifiees?.Invoke());
        return ordreCree;
    }

    /// <summary>
    /// Modifie un ordre automatique sur le serveur via PATCH /conditional-orders/{id} (RM007, EF043)
    /// </summary>
    public async Task<bool> ModifierOrdreConditionnelAsync(
        string identifiantOrdre,
        decimal nouveauSeuilPrix,
        DateTime? nouvelleExpirationUtc = null)
    {
        if (string.IsNullOrWhiteSpace(identifiantOrdre))
            throw new ArgumentException("L'identifiant de l'ordre est obligatoire.", nameof(identifiantOrdre));
        if (nouveauSeuilPrix <= 0m)
            throw new ArgumentException("Le nouveau seuil doit être strictement supérieur à zéro.", nameof(nouveauSeuilPrix));

        await RestaurerAuthentificationAsync();

        string expirationIso = (nouvelleExpirationUtc ?? DateTime.UtcNow.AddDays(7))
            .ToUniversalTime()
            .ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

        string jsonDemande = JsonConvert.SerializeObject(new
        {
            threshold = Math.Round(nouveauSeuilPrix, 2),
            expiresAt = expirationIso
        });

        await EnvoyerEtVerifierServeurAsync(() =>
            new HttpRequestMessage(HttpMethod.Patch, $"conditional-orders/{Uri.EscapeDataString(identifiantOrdre.Trim())}")
            {
                Content = new StringContent(jsonDemande, Encoding.UTF8, "application/json")
            });

        NotifierInterface(() => DonneesMarcheModifiees?.Invoke());
        return true;
    }

    /// <summary>
    /// Annule un ordre automatique sur le serveur via DELETE /conditional-orders/{id} (RM007, EF043, REC10)
    /// </summary>
    public async Task<bool> AnnulerOrdreConditionnelAsync(string identifiantOrdre)
    {
        if (string.IsNullOrWhiteSpace(identifiantOrdre))
            throw new ArgumentException("L'identifiant de l'ordre est obligatoire.", nameof(identifiantOrdre));

        await RestaurerAuthentificationAsync();

        await EnvoyerEtVerifierServeurAsync(() =>
            new HttpRequestMessage(HttpMethod.Delete, $"conditional-orders/{Uri.EscapeDataString(identifiantOrdre.Trim())}"));

        NotifierInterface(() => DonneesMarcheModifiees?.Invoke());
        return true;
    }

    // Cadeaux, historique de transactions et notifications serveur (RM009, EF060 à EF064) --------------------------------------

    /// <summary>
    /// Offre un exemplaire possédé à un autre membre via POST /gifts (RM009, EF060, EF061, REC12, REC13)
    /// </summary>
    public async Task<RecuTransaction> OffrirCarteAsync(CartePossedee exemplaire, string destinataire)
    {
        if (exemplaire == null)
            throw new ArgumentNullException(nameof(exemplaire));
        if (string.IsNullOrWhiteSpace(destinataire))
            throw new ArgumentException("Le pseudonyme du bénéficiaire est obligatoire.", nameof(destinataire));

        if (exemplaire.EstEngageeDansOperation)
            throw new InvalidOperationException("Cette carte est actuellement engagée dans une offre ou un ordre et ne peut pas être offerte.");

        string idCopie = (exemplaire.IdentifiantExemplaire ?? exemplaire.Identifiant ?? "").Trim();
        if (string.IsNullOrWhiteSpace(idCopie))
            throw new InvalidOperationException("L'identifiant de l'exemplaire à offrir est introuvable.");

        await RestaurerAuthentificationAsync();

        string cleIdempotence = Guid.NewGuid().ToString();
        string jsonDemande = JsonConvert.SerializeObject(new
        {
            copyId = idCopie,
            recipientUsername = destinataire.Trim().ToLowerInvariant()
        });

        string jsonReponse = await EnvoyerEtVerifierServeurAsync(() =>
        {
            var req = new HttpRequestMessage(HttpMethod.Post, "gifts")
            {
                Content = new StringContent(jsonDemande, Encoding.UTF8, "application/json")
            };
            req.Headers.Add("Idempotency-Key", cleIdempotence);
            return req;
        });

        string idDon = Guid.NewGuid().ToString("N");
        string statut = "completed";
        if (!string.IsNullOrWhiteSpace(jsonReponse))
        {
            JObject obj = AnalyserObjetJsonSansDate(jsonReponse);
            idDon = (string?)obj["giftId"] ?? (string?)obj["transactionId"] ?? (string?)obj["id"] ?? idDon;
            statut = (string?)obj["status"] ?? "completed";
        }

        var recu = new RecuTransaction(idDon, statut, 0m, exemplaire.Devise, "", cleIdempotence, DateTimeOffset.UtcNow);
        if (!recu.EstValideParServeur)
            throw new InvalidOperationException("Le serveur a rejeté le transfert de la carte.");

        NotifierInterface(() => DonneesMarcheModifiees?.Invoke());
        return recu;
    }

    /// <summary>
    /// Récupère l'historique chronologique officiel en combinant GET /transactions et GET /notifications (EF062, EF063)
    /// </summary>
    public async Task<List<TransactionActivite>> RecupererActivitesAsync(CancellationToken jetonAnnulation = default)
    {
        await RestaurerAuthentificationAsync();
        await AssurerDictionnaireCartesAsync(jetonAnnulation);

        var tacheTransactions = EnvoyerEtVerifierServeurAsync(
            () => new HttpRequestMessage(HttpMethod.Get, "transactions?page=1&pageSize=50"),
            jetonAnnulation);

        Task<string>? tacheNotifications = null;
        try
        {
            tacheNotifications = EnvoyerEtVerifierServeurAsync(
                () => new HttpRequestMessage(HttpMethod.Get, "notifications"),
                jetonAnnulation);
            await Task.WhenAll(tacheTransactions, tacheNotifications);
        }
        catch
        {
            // Si /notifications échoue isolément, on conserve au moins /transactions (ou on propage l'erreur de /transactions)
        }

        string jsonTransactions = await tacheTransactions;
        var entrees = new List<TransactionActivite>();
        var idsVus = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        ExtraireTransactionsServeur(jsonTransactions, entrees, idsVus);

        if (tacheNotifications != null && tacheNotifications.IsCompletedSuccessfully)
        {
            ExtraireNotificationsServeur(tacheNotifications.Result, entrees, idsVus);
        }

        return entrees
            .OrderByDescending(e => e.DateOperation)
            .ToList();
    }

    private void ExtraireTransactionsServeur(string json, List<TransactionActivite> cible, HashSet<string> idsVus)
    {
        if (string.IsNullOrWhiteSpace(json))
            return;

        JToken jeton = AnalyserJetonJsonSansDate(json);
        JArray? tableau = jeton is JArray arr
            ? arr
            : (jeton["items"] as JArray) ?? (jeton["transactions"] as JArray) ?? (jeton["data"] as JArray);

        if (tableau == null)
            return;

        foreach (JToken element in tableau)
        {
            string id = (string?)element["id"] ?? (string?)element["transactionId"] ?? Guid.NewGuid().ToString("N");
            if (!idsVus.Add("tx:" + id))
                continue;

            string idCarte = (string?)element["cardId"] ?? (string?)element["card"]?["id"] ?? "";
            Carte carte = ResoudreCarteConnue(idCarte, element["card"], element);

            string typeBrut = (string?)element["type"] ?? "TRANSACTION";
            string categorie = TransactionActivite.NormaliserCategorieOperation(typeBrut);

            decimal montant = LireDecimalJson(element["amount"] ?? element["price"] ?? element["total"]);
            // Si l'utilisateur connecté est l'acheteur sur un achat, affiche un flux sortant négatif lisible
            string? acheteur = (string?)element["buyerUsername"] ?? (string?)element["buyer"];
            if (categorie == "ACHAT" && montant > 0m &&
                (string.IsNullOrWhiteSpace(acheteur) || string.Equals(acheteur, utilisateurConnecte, StringComparison.OrdinalIgnoreCase)))
            {
                montant = -montant;
            }

            string devise = (string?)element["currency"] ?? carte.DeviseCours;
            string statut = (string?)element["status"] ?? "completed";
            string titre = (string?)element["title"] ?? $"{categorie} · {carte.NomComplet}";
            string description = (string?)element["description"]
                                 ?? $"Transaction #{(id.Length > 8 ? id.Substring(0, 8) : id)}";

            DateTimeOffset dateOp = DateTimeOffset.UtcNow;
            if (LireDateIsoUtc((string?)element["createdAt"] ?? (string?)element["timestamp"] ?? (string?)element["executedAt"], out DateTimeOffset dto))
            {
                dateOp = dto;
            }

            cible.Add(new TransactionActivite(
                id,
                categorie,
                titre,
                description,
                montant,
                statut,
                dateOp,
                utilisateurConnecte,
                idCarte,
                devise,
                estNotification: false,
                estLue: true));
        }
    }

    private void ExtraireNotificationsServeur(string json, List<TransactionActivite> cible, HashSet<string> idsVus)
    {
        if (string.IsNullOrWhiteSpace(json))
            return;

        JToken jeton = AnalyserJetonJsonSansDate(json);
        JArray? tableau = jeton is JArray arr
            ? arr
            : (jeton["items"] as JArray) ?? (jeton["notifications"] as JArray) ?? (jeton["data"] as JArray);

        if (tableau == null)
            return;

        foreach (JToken element in tableau)
        {
            string id = (string?)element["id"] ?? "";
            if (string.IsNullOrWhiteSpace(id) || !idsVus.Add("notif:" + id))
                continue;

            string idCarte = (string?)element["cardId"] ?? "";
            string typeBrut = (string?)element["type"] ?? "NOTIFICATION";
            string message = (string?)element["message"] ?? (string?)element["description"] ?? "";
            string titre = (string?)element["title"] ?? (string.IsNullOrWhiteSpace(message) ? "Notification serveur" : message);
            bool estLue = element["isRead"] != null && (bool)element["isRead"]!;

            DateTimeOffset dateNotif = DateTimeOffset.UtcNow;
            if (LireDateIsoUtc((string?)element["createdAt"] ?? (string?)element["timestamp"], out DateTimeOffset dto))
            {
                dateNotif = dto;
            }

            cible.Add(new TransactionActivite(
                id,
                typeBrut,
                $"🔔 {titre}",
                message,
                0m,
                estLue ? "Lue" : "Non lue",
                dateNotif,
                utilisateurConnecte,
                idCarte,
                "EUR",
                estNotification: true,
                estLue: estLue));
        }
    }

    /// <summary>
    /// Marque une notification comme lue sur le serveur via PATCH /notifications/{id}/read (EF064)
    /// </summary>
    public async Task<bool> MarquerNotificationLueAsync(string identifiantNotification)
    {
        if (string.IsNullOrWhiteSpace(identifiantNotification))
            return false;

        await RestaurerAuthentificationAsync();

        await EnvoyerEtVerifierServeurAsync(() =>
            new HttpRequestMessage(HttpMethod.Patch, $"notifications/{Uri.EscapeDataString(identifiantNotification.Trim())}/read")
            {
                Content = new StringContent("{}", Encoding.UTF8, "application/json")
            });

        NotifierInterface(() => DonneesMarcheModifiees?.Invoke());
        return true;
    }

    #endregion
}
