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
using Microsoft.Maui.Networking;
using Microsoft.Maui.Storage;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using AutoMasters.Modeles;

namespace AutoMasters.Services;

/// <summary>
/// Service HTTP centralisé qui communique avec l'API REST officielle du Groupe 2
/// (https://api-cartes-g2.fldsio.com/) et relaie les événements temps réel du hub SignalR /hubs/market.
/// Gère l'authentification, le cache partagé entre écrans, le chargement des offres à la demande,
/// la mise en pause Retry-After en cas de HTTP 429 et l'ouverture des boosters côté serveur.
/// Liée à : IServiceAPI, IServiceTempsReel, ServiceTempsReel, CatalogueVueModele, MarcheVueModele, GarageVueModele, ActiviteVueModele, BoosterVueModele, ConnexionVueModele, FicheCarteVueModele, OrdresVueModele, CreationOffreVueModele.
/// </summary>
public class ServiceAPI : IServiceAPI
{
    #region Attributs

    // Clés utilisées pour sauvegarder la session dans SecureStorage et les clés de boosters dans Preferences
    private const string CleStockageJeton = "automasters_jwt";
    private const string CleStockageRefreshJeton = "automasters_refresh_jwt";
    private const string CleStockageUtilisateur = "automasters_utilisateur";
    private const string CleStockageNomAffichage = "automasters_nom_affichage";
    private const string PrefixeCleIdempotenceBooster = "automasters_booster_cle_";
    private const string UrlApiParDefaut = "https://api-cartes-g2.fldsio.com/";

    /// <summary>
    /// Nombre maximal de cartes interrogées à la demande lors d'un chargement d'offres par lot (évite de parcourir les 300 cartes).
    /// Liée à : MarcheVueModele, IServiceAPI.
    /// </summary>
    public const int TailleLotOffresALaDemande = 8;

    /// <summary>
    /// Nombre maximal de requêtes d'offres lancées en parallèle pour ménager l'API et éviter le HTTP 429.
    /// Liée à : ServiceAPI.
    /// </summary>
    public const int ConcurrenceMaxOffres = 3;

    // Durées de validité (TTL) des différents caches en mémoire pour limiter les appels réseau redondants
    private static readonly TimeSpan DureeFraicheurCatalogue = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan DureeFraicheurPortefeuille = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan DureeFraicheurOffresCarte = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan DureeFraicheurStockBooster = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan DureeFraicheurOrdres = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan DureeFraicheurActivites = TimeSpan.FromSeconds(10);

    // Instance unique partagée dans toute l'application (patron Singleton)
    private static readonly ServiceAPI instance = new ServiceAPI();

    // Client HTTP unique réutilisé pour tous les appels REST et service SignalR pour le temps réel
    private readonly HttpClient client;
    private readonly IServiceTempsReel serviceTempsReel;
    // Indique si on utilise le stockage chiffré de l'appareil (false lors des tests unitaires avec faux HttpMessageHandler)
    private readonly bool utiliserStockagePlateforme;

    // ConcurrentDictionary : dictionnaire thread-safe (accès sûr depuis plusieurs threads en parallèle)
    // StringComparer.OrdinalIgnoreCase : compare les clés texte sans tenir compte des majuscules/minuscules
    private readonly ConcurrentDictionary<string, Carte> dictionnaireCartesServeur = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, (List<Carte> Cartes, DateTimeOffset DateLectureUtc)> cacheCatalogueParCompte = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, (Portefeuille Portefeuille, DateTimeOffset DateLectureUtc)> cachePortefeuilleParCompte = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, (StockBooster Stock, DateTimeOffset DateLectureUtc)> cacheStockBoosterParCompte = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, (List<Offre> Offres, DateTimeOffset DateLectureUtc)> cacheOffresParCarte = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, (List<OrdreConditionnel> Ordres, DateTimeOffset DateLectureUtc)> cacheOrdresParCompte = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, (List<TransactionActivite> Activites, DateTimeOffset DateLectureUtc)> cacheActivitesParCompte = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> clesOuvertureBoosterParCompte = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, DateTimeOffset> cartesAvecActiviteOffreConnue = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> mesReservationsConfirmeesServeur = new(StringComparer.OrdinalIgnoreCase);

    // Verrou et tâches partagées pour éviter que deux écrans lancent la même requête HTTP au même moment
    private readonly object verrouTachesEnCours = new();
    private Task<List<Carte>>? tacheCatalogueEnCours;
    private Task<Portefeuille>? tachePortefeuilleEnCours;
    private Task<StockBooster>? tacheStockBoosterEnCours;
    private Task<List<OrdreConditionnel>>? tacheOrdresEnCours;
    private Task<List<TransactionActivite>>? tacheActivitesEnCours;
    private readonly ConcurrentDictionary<string, Task<List<Offre>>> tachesOffresCarteEnCours = new(StringComparer.OrdinalIgnoreCase);

    // Regroupement (debounce) des événements temps réel rapprochés pour éviter les rafales de rechargement et de rafraîchissement UI
    private CancellationTokenSource? sourceRegroupementNotification;
    private readonly object verrouRegroupement = new();
    private readonly ConcurrentDictionary<string, PointCotationMarche> cotationsEnAttenteUi = new(StringComparer.OrdinalIgnoreCase);
    // Drapeau entier (0 ou 1) manipulé de façon atomique avec Interlocked pour planifier un seul vidage UI à la fois
    private int vidageCotationsUiPlanifie;

    // Gestion stricte de la limitation de débit HTTP 429 et de l'en-tête Retry-After
    private DateTimeOffset pauseLimitationJusquAUc = DateTimeOffset.MinValue;
    private int compteurLimitationsConsecutives;

    // État de la session en cours en mémoire (jetons JWT, utilisateur connecté, identifiant de suivi des requêtes)
    private string? jetonSession;
    private string? jetonRefreshSession;
    private string utilisateurConnecte = "";
    private string nomAffichageConnecte = "";
    private string? dernierIdentifiantCorrelation;
    private bool renouvellementJetonEnCours;
    private bool estConnexionEnDirect = true;
    // Compteur incrémenté à chaque changement/fermeture de session pour rejeter toute réponse réseau tardive du compte précédent
    private int compteurSession;
    // Indique si l'application mobile est actuellement en arrière-plan afin de bloquer toute rafale réseau (ENF010)
    private volatile bool estEnArrierePlan;

    #endregion

    #region Constructeurs

    /// <summary>
    /// Initialise le service API avec l'adresse officielle par défaut et les composants réseau standard.
    /// Liée à : ServiceAPI, ServiceTempsReel, MauiProgram.
    /// </summary>
    public ServiceAPI() : this(null, null, UrlApiParDefaut)
    {
    }

    /// <summary>
    /// Initialise le service API en permettant d'injecter un gestionnaire HTTP ou un service temps réel personnalisé (utile notamment pour les tests unitaires).
    /// Liée à : IServiceAPI, IServiceTempsReel, ServiceTempsReel.
    /// </summary>
    public ServiceAPI(
        HttpMessageHandler? gestionnaireHttp = null,
        IServiceTempsReel? serviceTempsReelInjecte = null,
        string urlBase = UrlApiParDefaut)
    {
        string urlNormalisee = NormaliserEtVerifierUrlSecurisee(urlBase);
        // Si un HttpMessageHandler personnalisé est fourni (tests), on désactive SecureStorage et Preferences
        utiliserStockagePlateforme = gestionnaireHttp == null;

        client = gestionnaireHttp != null ? new HttpClient(gestionnaireHttp) : new HttpClient();
        client.BaseAddress = new Uri(urlNormalisee);
        // Délai maximal de 15 secondes par requête HTTP pour éviter qu'un appel bloque l'application indéfiniment
        client.Timeout = TimeSpan.FromSeconds(15);

        serviceTempsReel = serviceTempsReelInjecte ?? new ServiceTempsReel(urlNormalisee);
        AbonnerEvenementsTempsReel();

        if (utiliserStockagePlateforme)
        {
            try
            {
                // Écoute l'état réseau natif (Wi-Fi / mode avion) pour signaler immédiatement toute coupure et resynchroniser au retour (§7.2, REC04, REC14)
                Connectivity.Current.ConnectivityChanged += SurConnectiviteAppareilModifiee;
            }
            catch
            {
                // Ignore si le service natif de connectivité n'est pas disponible hors plateforme mobile/bureau
            }
        }
    }

    #endregion

    #region Getter/Setter

    /// <summary>
    /// Événement regroupé déclenché lorsqu'une offre, une réservation, un ordre ou un don change (jamais sur une simple variation de cours).
    /// Liée à : IServiceAPI, MarcheVueModele, GarageVueModele, ActiviteVueModele, OrdresVueModele, FicheCarteVueModele.
    /// </summary>
    public event Action? DonneesMarcheModifiees;

    /// <summary>
    /// Événement ciblé déclenché quand SignalR met à jour le cours d'une carte en mémoire sans aucun appel réseau supplémentaire.
    /// Liée à : IServiceAPI, PointCotationMarche, CatalogueVueModele, FicheCarteVueModele, GarageVueModele, MarcheVueModele.
    /// </summary>
    public event Action<string, PointCotationMarche>? CoursCarteMisAJour;

    /// <summary>
    /// Événement déclenché lorsque le stock de boosters évolue (ouverture locale ou sur une autre session du même compte via booster.opened).
    /// Liée à : IServiceAPI, BoosterVueModele, GarageVueModele.
    /// </summary>
    public event Action? StockBoosterModifie;

    /// <summary>
    /// Événement déclenché à chaque déconnexion ou changement de compte afin que tous les écrans vident immédiatement leurs données privées (EF004 / REC01).
    /// Liée à : IServiceAPI, GarageVueModele, MarcheVueModele, OrdresVueModele, ActiviteVueModele, CatalogueVueModele, FicheCarteVueModele, CreationOffreVueModele.
    /// </summary>
    public event Action? SessionReinitialisee;

    /// <summary>
    /// Retourne l'instance unique (Singleton) du service API utilisée par défaut dans l'application.
    /// Liée à : IServiceAPI, App, MauiProgram.
    /// </summary>
    public static ServiceAPI Instance => instance;

    /// <summary>
    /// Retourne le client HTTP interne utilisé pour envoyer les requêtes REST.
    /// Liée à : ServiceAPI.
    /// </summary>
    public HttpClient ClientHttp => client;

    /// <summary>
    /// Retourne le service temps réel SignalR associé au service API.
    /// Liée à : IServiceTempsReel, ServiceTempsReel.
    /// </summary>
    public IServiceTempsReel ClientTempsReel => serviceTempsReel;

    /// <summary>
    /// Retourne le jeton JWT d'accès actuellement chargé en mémoire (ou null si déconnecté).
    /// Liée à : IServiceAPI, ConnexionVueModele.
    /// </summary>
    public string? Jeton => jetonSession;

    /// <summary>
    /// Retourne l'identifiant (username) de l'utilisateur connecté.
    /// Liée à : IServiceAPI, Offre, GarageVueModele, MarcheVueModele, ActiviteVueModele.
    /// </summary>
    public string UtilisateurConnecte => utilisateurConnecte;

    /// <summary>
    /// Retourne le nom d'affichage du compte connecté.
    /// Liée à : IServiceAPI, Offre, GarageVueModele.
    /// </summary>
    public string NomAffichageConnecte => nomAffichageConnecte;

    /// <summary>
    /// Indique si une session authentifiée (jeton JWT ou en-tête Authorization) est actuellement active.
    /// Liée à : IServiceAPI, AppShell, ConnexionVueModele.
    /// </summary>
    public bool EstAuthentifie => !string.IsNullOrWhiteSpace(jetonSession) || client.DefaultRequestHeaders.Authorization != null;

    /// <summary>
    /// Indique si la liaison directe avec le serveur API et SignalR est opérationnelle.
    /// Liée à : IServiceAPI, CatalogueVueModele, MarcheVueModele, GarageVueModele.
    /// </summary>
    public bool EstConnexionEnDirect => estConnexionEnDirect;

    /// <summary>
    /// Indique si les appels HTTP sont temporairement suspendus suite à une réponse serveur HTTP 429 (Retry-After).
    /// Liée à : IServiceAPI, LimitationDebitApiException, MarcheVueModele, CatalogueVueModele.
    /// </summary>
    public bool EstEnPauseLimitation => DateTimeOffset.UtcNow < pauseLimitationJusquAUc;

    /// <summary>
    /// Indique si l'application est actuellement passée en arrière-plan (flux temps réel et actualisations suspendus - ENF010).
    /// Liée à : IServiceAPI, App, ServiceTempsReel.
    /// </summary>
    public bool EstEnArrierePlan => estEnArrierePlan;

    /// <summary>
    /// Indique si le compte actuellement connecté possède une clé d'idempotence d'ouverture de booster en attente de confirmation serveur.
    /// Liée à : IServiceAPI, GarageVueModele, BoosterVueModele.
    /// </summary>
    public bool ADemandeBoosterEnAttente
    {
        get
        {
            if (!EstAuthentifie)
                return false;

            string compte = CleCompteCourant;
            if (clesOuvertureBoosterParCompte.TryGetValue(compte, out string? cle) && !string.IsNullOrWhiteSpace(cle))
                return true;

            if (PeutUtiliserSecureStorage && !string.Equals(compte, "visiteur", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    return !string.IsNullOrWhiteSpace(Preferences.Default.Get(PrefixeCleIdempotenceBooster + compte, ""));
                }
                catch
                {
                    return false;
                }
            }

            return false;
        }
    }

    /// <summary>
    /// Calcule le nombre de secondes restantes avant la fin de la pause imposée après un HTTP 429.
    /// Liée à : IServiceAPI, LimitationDebitApiException.
    /// </summary>
    public int SecondesRestantesLimitation => EstEnPauseLimitation
        ? Math.Max(1, (int)Math.Ceiling((pauseLimitationJusquAUc - DateTimeOffset.UtcNow).TotalSeconds))
        : 0;

    /// <summary>
    /// Retourne le dernier identifiant X-Correlation-ID échangé avec le serveur pour faciliter le diagnostic.
    /// Liée à : IServiceAPI, ErreurApi.
    /// </summary>
    public string? DernierIdentifiantCorrelation => dernierIdentifiantCorrelation;

    #endregion

    #region Methodes

    // Configuration HTTPS, corrélation et lecture JSON sûre --------------------------------------

    /// <summary>
    /// Vérifie et normalise l'URL de base de l'API en imposant HTTPS pour tout serveur distant (HTTP toléré uniquement en local).
    /// Liée à : ServiceAPI, ServiceTempsReel.
    /// </summary>
    private static string NormaliserEtVerifierUrlSecurisee(string? urlBrute)
    {
        string candidate = string.IsNullOrWhiteSpace(urlBrute) ? UrlApiParDefaut : urlBrute.Trim();
        // StringComparison.Ordinal compare les caractères exactement, sans règle de langue
        if (!candidate.EndsWith("/", StringComparison.Ordinal))
            candidate += "/";

        if (!Uri.TryCreate(candidate, UriKind.Absolute, out Uri? uri))
            throw new ArgumentException("L'adresse de base de l'API est invalide.", nameof(urlBrute));

        // StringComparison.OrdinalIgnoreCase ignore la casse pour comparer le protocole et le nom d'hôte
        bool estHttps = string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
        bool estLocalhost = string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
                            (string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase) || uri.Host == "127.0.0.1");

        if (!estHttps && !estLocalhost)
            throw new InvalidOperationException("Les connexions non chiffrées HTTP vers un serveur distant sont refusées par sécurité.");

        return uri.ToString();
    }

    /// <summary>
    /// Analyse une chaîne JSON en objet JObject sans convertir automatiquement les dates ni perdre de précision sur les prix décimaux.
    /// Liée à : ServiceAPI, Carte, Booster, Offre.
    /// </summary>
    private static JObject AnalyserObjetJsonSansDate(string json)
    {
        using var lecteurTexte = new StringReader(json);
        // DateParseHandling.None garde les dates ISO en texte brut pour les lire proprement en UTC ensuite
        // FloatParseHandling.Decimal évite les erreurs d'arrondi des nombres flottants sur les montants financiers
        using var lecteurJson = new JsonTextReader(lecteurTexte)
        {
            DateParseHandling = DateParseHandling.None,
            FloatParseHandling = FloatParseHandling.Decimal
        };
        // JObject représente un objet JSON dynamique consultable par nom de propriété
        return JObject.Load(lecteurJson);
    }

    /// <summary>
    /// Analyse une chaîne JSON en jeton générique JToken (objet ou tableau) sans altérer les dates ni les décimaux.
    /// Liée à : ServiceAPI, Carte, Portefeuille, Offre, OrdreConditionnel, TransactionActivite.
    /// </summary>
    private static JToken AnalyserJetonJsonSansDate(string json)
    {
        using var lecteurTexte = new StringReader(json);
        // DateParseHandling.None et FloatParseHandling.Decimal sécurisent la lecture des dates ISO et des prix
        using var lecteurJson = new JsonTextReader(lecteurTexte)
        {
            DateParseHandling = DateParseHandling.None,
            FloatParseHandling = FloatParseHandling.Decimal
        };
        // JToken est la classe de base de Newtonsoft.Json (peut être un JObject ou un JArray)
        return JToken.Load(lecteurJson);
    }

    /// <summary>
    /// Convertit une chaîne de date au format ISO 8601 en DateTimeOffset exprimé en temps universel (UTC).
    /// Liée à : ServiceAPI, Carte, Offre, Booster, StockBooster, OrdreConditionnel, TransactionActivite.
    /// </summary>
    private static bool LireDateIsoUtc(string? texteDate, out DateTimeOffset dateUtc)
    {
        if (string.IsNullOrWhiteSpace(texteDate))
        {
            dateUtc = default;
            return false;
        }

        // CultureInfo.InvariantCulture garantit un format de lecture indépendant de la langue du téléphone
        // AssumeUniversal | AdjustToUniversal force l'interprétation et la conversion en UTC
        return DateTimeOffset.TryParse(
            texteDate.Trim(),
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out dateUtc);
    }

    /// <summary>
    /// Extrait un montant décimal depuis un champ JSON, ou retourne une valeur par défaut si le champ est absent ou invalide.
    /// Liée à : Carte, Portefeuille, RecuTransaction, TransactionActivite.
    /// </summary>
    private static decimal LireDecimalJson(JToken? jeton, decimal valeurDefaut = 0m)
    {
        return Carte.EssayerLireDecimalJson(jeton, out decimal resultat) ? resultat : valeurDefaut;
    }

    /// <summary>
    /// Extrait un montant décimal nullable depuis un champ JSON (retourne null si le champ est absent ou vide).
    /// Liée à : Carte, Portefeuille, CartePossedee.
    /// </summary>
    private static decimal? LireDecimalNullableJson(JToken? jeton)
    {
        return Carte.EssayerLireDecimalJson(jeton, out decimal resultat) ? resultat : null;
    }

    // Indique si SecureStorage et Preferences MAUI peuvent être utilisés (désactivé hors application graphique ou en test)
    private bool PeutUtiliserSecureStorage => utiliserStockagePlateforme && Application.Current != null;

    // Clé servant à isoler les caches par compte utilisateur connecté (ou "visiteur" si non connecté)
    private string CleCompteCourant => string.IsNullOrWhiteSpace(utilisateurConnecte) ? "visiteur" : utilisateurConnecte;

    // Abonnement au flux temps réel SignalR (/hubs/market) sans rafales de rechargement --------------------------------------

    /// <summary>
    /// Abonne le service API aux événements temps réel SignalR pour mettre à jour les cours en mémoire et invalider les caches concernés.
    /// Liée à : IServiceTempsReel, ServiceTempsReel, Carte, PointCotationMarche, Portefeuille.
    /// </summary>
    private void AbonnerEvenementsTempsReel()
    {
        serviceTempsReel.EtatConnexionChange += connecte =>
        {
            estConnexionEnDirect = connecte;
            if (!estEnArrierePlan)
            {
                PlanifierNotificationMarcheRegroupee();
            }
        };

        serviceTempsReel.CoursMisAJour += (idCarte, point) =>
        {
            estConnexionEnDirect = true;

            // Mise à jour 100 % en mémoire : ne déclenche JAMAIS de rechargement général des offres ni du portefeuille
            if (dictionnaireCartesServeur.TryGetValue(idCarte, out Carte? carteConnue))
            {
                if (point.Version > 0 && carteConnue.VersionCours > 0 && point.Version < carteConnue.VersionCours)
                    return;

                AppliquerPointCotationSurCarte(carteConnue, point);
            }

            if (cachePortefeuilleParCompte.TryGetValue(CleCompteCourant, out var entreePortefeuille))
            {
                foreach (var pos in entreePortefeuille.Portefeuille.CartesPossedees)
                {
                    if (string.Equals(pos.IdentifiantCarte, idCarte, StringComparison.OrdinalIgnoreCase))
                    {
                        pos.ValeurActuelle = point.Prix;
                        if (pos.Carte != null)
                        {
                            AppliquerPointCotationSurCarte(pos.Carte, point);
                        }
                    }
                }
            }

            if (!estEnArrierePlan)
            {
                PlanifierDiffusionCotationUi(idCarte, point);
            }
        };

        serviceTempsReel.OffreMiseAJour += idCarteOuOffre =>
        {
            InvaliderCacheOffres(idCarteOuOffre);
            InvaliderCacheOrdresEtActivitesCompteCourant();
            PlanifierNotificationMarcheRegroupee();
        };

        serviceTempsReel.ReservationMiseAJour += idCarteOuReservation =>
        {
            InvaliderCacheOffres(idCarteOuReservation);
            InvaliderCacheOrdresEtActivitesCompteCourant();
            PlanifierNotificationMarcheRegroupee();
        };

        serviceTempsReel.OrdreExecute += _ =>
        {
            InvaliderCachePortefeuilleCompteCourant();
            InvaliderCacheOrdresEtActivitesCompteCourant();
            PlanifierNotificationMarcheRegroupee();
        };

        serviceTempsReel.CadeauRecu += _ =>
        {
            InvaliderCachePortefeuilleCompteCourant();
            InvaliderCacheOrdresEtActivitesCompteCourant();
            PlanifierNotificationMarcheRegroupee();
        };

        serviceTempsReel.BoosterOuvert += _ =>
        {
            InvaliderCachePortefeuilleCompteCourant();
            InvaliderCacheStockBoosterCompteCourant();
            InvaliderCacheOrdresEtActivitesCompteCourant();
            if (!estEnArrierePlan && EstAuthentifie)
            {
                NotifierInterface(() => StockBoosterModifie?.Invoke());
                PlanifierNotificationMarcheRegroupee();
            }
        };
    }

    /// <summary>
    /// Met à jour les propriétés de cours (prix, variation, devise, version et date formatée en français) d'une carte à partir d'un point de cotation.
    /// Liée à : Carte, PointCotationMarche, ServiceAPI.
    /// </summary>
    private static void AppliquerPointCotationSurCarte(Carte carte, PointCotationMarche point)
    {
        carte.PrixOfficiel = point.Prix;
        carte.VariationCours = point.Variation;
        carte.DeviseCours = point.Devise;
        if (point.Version > 0)
            carte.VersionCours = point.Version;
        if (LireDateIsoUtc(point.Horodatage, out DateTimeOffset dto))
        {
            carte.DateCotationUtc = dto;
            // Convertit l'horodatage UTC en heure locale puis le formate en français pour l'affichage
            carte.HorodatageCours = dto.ToLocalTime().ToString("dd/MM/yyyy à HH:mm:ss", CultureInfo.GetCultureInfo("fr-FR"));
        }
    }

    /// <summary>
    /// Regroupe sur 250 ms les variations de cours destinées au thread graphique afin d'éviter de saturer le thread UI Android
    /// lorsque plusieurs cartes reçoivent des événements quote.updated rapprochés (tout en restant largement sous la limite REC03 de 2 s).
    /// Liée à : IServiceAPI, PointCotationMarche, CatalogueVueModele, FicheCarteVueModele, GarageVueModele, MarcheVueModele.
    /// </summary>
    private void PlanifierDiffusionCotationUi(string idCarte, PointCotationMarche point)
    {
        if (Application.Current?.Dispatcher == null)
        {
            // En test unitaire synchrone sans boucle UI, notifie immédiatement
            CoursCarteMisAJour?.Invoke(idCarte, point);
            return;
        }

        cotationsEnAttenteUi[idCarte] = point;

        // Interlocked.CompareExchange passe le drapeau de 0 à 1 de façon atomique : si un envoi est déjà prévu, on sort tout de suite
        if (Interlocked.CompareExchange(ref vidageCotationsUiPlanifie, 1, 0) != 0)
            return;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(250);
                NotifierInterface(() =>
                {
                    foreach (var entree in cotationsEnAttenteUi.ToArray())
                    {
                        if (cotationsEnAttenteUi.TryRemove(entree.Key, out var dernierPoint))
                        {
                            CoursCarteMisAJour?.Invoke(entree.Key, dernierPoint);
                        }
                    }
                });
            }
            finally
            {
                // Interlocked.Exchange remet le drapeau à 0 de manière sûre entre threads pour autoriser le prochain lot
                Interlocked.Exchange(ref vidageCotationsUiPlanifie, 0);
            }
        });
    }

    /// <summary>
    /// Regroupe plusieurs événements temps réel rapprochés (fenêtre de 350 ms) en un seul signal DonneesMarcheModifiees pour éviter toute rafale d'appels.
    /// Liée à : IServiceAPI, MarcheVueModele, GarageVueModele, ActiviteVueModele, OrdresVueModele, FicheCarteVueModele.
    /// </summary>
    private void PlanifierNotificationMarcheRegroupee()
    {
        // Aucune notification ni rafraîchissement en arrière-plan (ENF010)
        if (estEnArrierePlan)
            return;

        if (!utiliserStockagePlateforme && Application.Current == null)
        {
            // En test unitaire synchrone sans boucle UI, notifie directement
            DonneesMarcheModifiees?.Invoke();
            return;
        }

        // lock protège l'annulation et la recréation du minuteur de regroupement contre les accès simultanés
        lock (verrouRegroupement)
        {
            sourceRegroupementNotification?.Cancel();
            sourceRegroupementNotification?.Dispose();
            var cts = new CancellationTokenSource();
            sourceRegroupementNotification = cts;
            CancellationToken jeton = cts.Token;

            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(350, jeton);
                    if (!jeton.IsCancellationRequested && !estEnArrierePlan)
                    {
                        NotifierInterface(() => DonneesMarcheModifiees?.Invoke());
                    }
                }
                catch (OperationCanceledException)
                {
                    // Événement regroupé avec le suivant
                }
            }, jeton);
        }
    }

    /// <summary>
    /// Supprime le portefeuille en cache du compte courant afin de forcer une relecture fraîche au prochain appel.
    /// Liée à : Portefeuille, GarageVueModele, ServiceAPI.
    /// </summary>
    private void InvaliderCachePortefeuilleCompteCourant()
    {
        cachePortefeuilleParCompte.TryRemove(CleCompteCourant, out _);
    }

    /// <summary>
    /// Supprime le stock de boosters en cache du compte courant pour refléter immédiatement une ouverture ou recharge.
    /// Liée à : StockBooster, BoosterVueModele, ServiceAPI.
    /// </summary>
    private void InvaliderCacheStockBoosterCompteCourant()
    {
        cacheStockBoosterParCompte.TryRemove(CleCompteCourant, out _);
    }

    /// <summary>
    /// Invalide les caches courts des ordres conditionnels et du journal d'activité pour le compte courant après toute opération d'écriture.
    /// Liée à : OrdreConditionnel, TransactionActivite, OrdresVueModele, ActiviteVueModele, ServiceAPI.
    /// </summary>
    private void InvaliderCacheOrdresEtActivitesCompteCourant()
    {
        cacheOrdresParCompte.TryRemove(CleCompteCourant, out _);
        cacheActivitesParCompte.TryRemove(CleCompteCourant, out _);
    }

    /// <summary>
    /// Mémorise qu'une carte du catalogue a eu une offre ou réservation récente (limité aux 24 cartes les plus récentes) pour cibler le chargement du marché.
    /// Liée à : Carte, Offre, MarcheVueModele, ServiceAPI.
    /// </summary>
    private void EnregistrerActivitePubliqueCarte(string? identifiantCarte)
    {
        if (string.IsNullOrWhiteSpace(identifiantCarte))
            return;

        string id = identifiantCarte.Trim();
        cartesAvecActiviteOffreConnue[id] = DateTimeOffset.UtcNow;

        // Borne la mémoire des indices publics du marché aux 24 cartes actives les plus récentes
        if (cartesAvecActiviteOffreConnue.Count > 24)
        {
            var plusAncienne = cartesAvecActiviteOffreConnue
                .OrderBy(kv => kv.Value)
                .FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(plusAncienne.Key))
                cartesAvecActiviteOffreConnue.TryRemove(plusAncienne.Key, out _);
        }
    }

    /// <summary>
    /// Invalide le cache des offres pour une carte précise si son identifiant est connu, ou vide tout le cache des offres sinon.
    /// Liée à : Offre, MarcheVueModele, FicheCarteVueModele, ServiceAPI.
    /// </summary>
    private void InvaliderCacheOffres(string? identifiantCarteOptionnel = null)
    {
        if (!string.IsNullOrWhiteSpace(identifiantCarteOptionnel))
        {
            string id = identifiantCarteOptionnel.Trim();
            EnregistrerActivitePubliqueCarte(id);
            if (dictionnaireCartesServeur.ContainsKey(id))
            {
                cacheOffresParCarte.TryRemove($"{CleCompteCourant}:{id}", out _);
                return;
            }
        }

        cacheOffresParCarte.Clear();
    }

    /// <summary>
    /// Exécute une action sur le thread principal de l'interface MAUI (via Dispatcher.Dispatch) ou directement en l'absence d'interface graphique.
    /// Liée à : ServiceAPI, App.
    /// </summary>
    private static void NotifierInterface(Action actionInterface)
    {
        try
        {
            if (Application.Current?.Dispatcher != null)
            {
                // Dispatcher.Dispatch garantit que les mises à jour visuelles se font sur le thread UI
                Application.Current.Dispatcher.Dispatch(actionInterface);
            }
            else
            {
                actionInterface();
            }
        }
        catch
        {
            // Ignore si aucun thread graphique n'est actif
        }
    }

    // Envoi HTTP centralisé, suspension 429 Retry-After, corrélation et renouvellement 401 --------------------------------------

    /// <summary>
    /// Point central d'envoi de toutes les requêtes HTTP vers l'API : ajoute X-Correlation-ID et le jeton Bearer,
    /// respecte la pause Retry-After sur HTTP 429 et tente un renouvellement automatique du jeton sur HTTP 401.
    /// Liée à : ServiceAPI, LimitationDebitApiException, ErreurApi, ConnexionPage.
    /// </summary>
    private async Task<string> EnvoyerEtVerifierServeurAsync(
        Func<HttpRequestMessage> fabriqueRequete,
        CancellationToken jetonAnnulation = default,
        bool autoriserRelanceApresRefresh = true)
    {
        // Suspension immédiate de tout nouvel appel tant que le délai Retry-After d'un 429 précédent n'est pas écoulé
        if (EstEnPauseLimitation)
        {
            int sec = SecondesRestantesLimitation;
            throw new LimitationDebitApiException(
                $"Actualisation temporairement suspendue par le serveur (reprise automatique autorisée dans {sec} s).",
                pauseLimitationJusquAUc - DateTimeOffset.UtcNow,
                pauseLimitationJusquAUc);
        }

        // La fabrique crée un nouvel HttpRequestMessage à chaque tentative (un message HTTP ne peut pas être envoyé deux fois)
        using HttpRequestMessage requete = fabriqueRequete();
        // X-Correlation-ID : identifiant unique par requête permettant de retrouver l'appel dans les journaux serveur
        string idCorrelation = Guid.NewGuid().ToString("N");
        if (!requete.Headers.Contains("X-Correlation-ID"))
        {
            requete.Headers.TryAddWithoutValidation("X-Correlation-ID", idCorrelation);
        }
        // AuthenticationHeaderValue ajoute l'en-tête "Authorization: Bearer <jwt>" si l'utilisateur est connecté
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

            string cheminRequete = requete.RequestUri?.OriginalString ?? "";
            // StringComparison.OrdinalIgnoreCase ignore la casse pour détecter les routes d'authentification
            bool estRouteAuth = cheminRequete.Contains("auth/login", StringComparison.OrdinalIgnoreCase) ||
                                cheminRequete.Contains("auth/register", StringComparison.OrdinalIgnoreCase) ||
                                cheminRequete.Contains("auth/refresh", StringComparison.OrdinalIgnoreCase);

            // Si le serveur renvoie 401 (jeton expiré), on tente une seule fois un refresh puis on relance la requête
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

            // === [5b] PROTECTION HTTP 429 : PAUSE RETRY-AFTER SANS PERDRE L'AFFICHAGE (Maxime) ===
            // Traitement explicite du code 429 Too Many Requests : respect de Retry-After et suspension immédiate des appels suivants
            if (reponse.StatusCode == HttpStatusCode.TooManyRequests)
            {
                // Interlocked.Increment augmente simplement ce compteur de +1 de façon sûre même si deux requêtes tournent en même temps
                // Interlocked.Increment incrémente le compteur de façon thread-safe (sans conflit entre threads)
                int niveau = Interlocked.Increment(ref compteurLimitationsConsecutives);
                // On lit combien de secondes le serveur nous demande d'attendre dans l'en-tête HTTP Retry-After
                TimeSpan delaiPause = ExtraireDelaiRetryAfter(reponse, niveau);
                DateTimeOffset repriseUtc = DateTimeOffset.UtcNow.Add(delaiPause);
                // Tous les appels suivants vérifieront cette date et resteront en pause jusqu'à la fin du délai
                pauseLimitationJusquAUc = repriseUtc;

                int secondesAffichees = Math.Max(1, (int)Math.Ceiling(delaiPause.TotalSeconds));
                JournaliserDiagnosticTechnique("HTTP_429", requete.Method.Method, cheminRequete, dernierIdentifiantCorrelation, $"RetryAfter={secondesAffichees}s");

                throw new LimitationDebitApiException(
                    $"Trop de requêtes envoyées : actualisation temporairement suspendue pendant {secondesAffichees} s.",
                    delaiPause,
                    repriseUtc);
            }

            if (reponse.IsSuccessStatusCode)
            {
                // Interlocked.Exchange remet à zéro le compteur de 429 consécutifs dès qu'un appel réussit
                Interlocked.Exchange(ref compteurLimitationsConsecutives, 0);
            }

            estConnexionEnDirect = (int)reponse.StatusCode < 500;
            return await LireReponseAsync(reponse, requete.Method.Method, cheminRequete);
        }
    }

    /// <summary>
    /// Calcule la durée de pause à respecter après une erreur HTTP 429 à partir de l'en-tête Retry-After (durée ou date) ou d'un délai progressif par défaut.
    /// Liée à : ServiceAPI, LimitationDebitApiException.
    /// </summary>
    private static TimeSpan ExtraireDelaiRetryAfter(HttpResponseMessage reponse, int tentativeConsecutive)
    {
        // Retry-After peut être renvoyé par le serveur soit en secondes (Delta), soit sous forme d'une date précise (Date)
        if (reponse.Headers.RetryAfter != null)
        {
            if (reponse.Headers.RetryAfter.Delta.HasValue)
            {
                TimeSpan delta = reponse.Headers.RetryAfter.Delta.Value;
                if (delta > TimeSpan.Zero)
                    return delta > TimeSpan.FromMinutes(5) ? TimeSpan.FromMinutes(5) : delta;
            }

            if (reponse.Headers.RetryAfter.Date.HasValue)
            {
                TimeSpan restant = reponse.Headers.RetryAfter.Date.Value - DateTimeOffset.UtcNow;
                if (restant > TimeSpan.Zero)
                    return restant > TimeSpan.FromMinutes(5) ? TimeSpan.FromMinutes(5) : restant;
            }
        }

        // Attente croissante (5s, 10s, 20s, 30s) via un décalage binaire (1 << n = 2 puissance n) si Retry-After est absent
        int facteur = 1 << Math.Clamp(tentativeConsecutive - 1, 0, 3);
        int secondes = Math.Min(30, 5 * facteur);
        return TimeSpan.FromSeconds(secondes);
    }

    /// <summary>
    /// Lit le corps texte d'une réponse HTTP et lève une exception métier traduite en français si le statut indique une erreur.
    /// Liée à : ErreurApi, ServiceAPI.
    /// </summary>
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
                    // JsonConvert.DeserializeObject convertit le JSON d'erreur renvoyé par l'API en objet ErreurApi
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

            string messageMetier = TraduireCodeErreurMetier(erreur, reponse.StatusCode);
            throw new InvalidOperationException(messageMetier);
        }

        return json;
    }

    /// <summary>
    /// Traduit un code d'erreur fonctionnel de l'API ou un code HTTP en un message clair en français pour l'utilisateur.
    /// Liée à : ErreurApi, ServiceAPI.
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
        if (code == "USERNAME_TAKEN")
            return "Cet identifiant est déjà utilisé par un autre compte.";
        if (code == "NO_BOOSTERS_AVAILABLE")
            return "Aucun booster disponible pour le moment. Patientez jusqu'à la prochaine recharge affichée.";
        if (code == "BOOSTER_CATALOG_INCOMPLETE")
            return "Une rareté manque dans le catalogue de boosters du groupe (aucun booster consommé, veuillez prévenir l'enseignant).";
        if (code == "INVALID_IDEMPOTENCY_KEY")
            return "La clé d'idempotence transmise est absente ou invalide.";

        if (!string.IsNullOrWhiteSpace(erreur?.Message) && (int)statutHttp < 500)
            return erreur!.Message!;

        if (statutHttp == HttpStatusCode.Unauthorized)
            return "Identifiants invalides ou session expirée.";
        if (statutHttp == HttpStatusCode.Forbidden)
            return "Action non autorisée pour votre compte.";
        if (statutHttp == HttpStatusCode.NotFound)
            return "La ressource demandée n'existe plus sur le serveur.";
        if (statutHttp == HttpStatusCode.Conflict)
            return "Opération refusée : l'état de la ressource a changé sur le serveur.";
        if (statutHttp == HttpStatusCode.UnprocessableEntity)
            return "Les valeurs saisies ne respectent pas les règles métier du serveur.";
        if (statutHttp == HttpStatusCode.TooManyRequests)
            return "Trop de requêtes envoyées sur une courte période. Actualisation temporairement suspendue.";
        if (statutHttp == HttpStatusCode.BadRequest)
            return "Requête invalide : vérifiez les champs saisis.";

        return "Le serveur est temporairement indisponible. Aucune opération n'a été validée, veuillez réessayer.";
    }

    /// <summary>
    /// Écrit une ligne de diagnostic technique dans la sortie Debug avec la route, le code et l'identifiant de corrélation (sans aucune donnée sensible).
    /// Liée à : ServiceAPI.
    /// </summary>
    private static void JournaliserDiagnosticTechnique(string niveau, string methode, string? route, string? idCorrelation, string code)
    {
        Debug.WriteLine($"[AutoMasters][{niveau}] {methode} {route} | Correlation={idCorrelation} | Code={code}");
    }

    // Authentification, inscription, SecureStorage et déconnexion propre (EF001 à EF004) --------------------------------------

    /// <summary>
    /// Authentifie un joueur via POST /auth/login puis ouvre et enregistre sa session locale.
    /// Liée à : IServiceAPI, DemandeConnexion, ReponseConnexion, ConnexionVueModele.
    /// </summary>
    public async Task<ReponseConnexion> SeConnecterAsync(string identifiant, string motDePasse)
    {
        if (string.IsNullOrWhiteSpace(identifiant) || string.IsNullOrWhiteSpace(motDePasse))
            throw new ArgumentException("L'identifiant et le mot de passe sont obligatoires.");

        string identifiantPropre = identifiant.Trim();
        var demande = new DemandeConnexion(identifiantPropre, motDePasse);
        // JsonConvert.SerializeObject transforme l'objet DemandeConnexion en texte JSON
        string corpsJson = JsonConvert.SerializeObject(demande);

        string resultat = await EnvoyerEtVerifierServeurAsync(
            () => new HttpRequestMessage(HttpMethod.Post, "auth/login")
            {
                Content = new StringContent(corpsJson, Encoding.UTF8, "application/json")
            },
            autoriserRelanceApresRefresh: false);

        return await OuvrirSessionDepuisReponseAsync(identifiantPropre, resultat);
    }

    /// <summary>
    /// Crée un nouveau compte joueur via POST /auth/register (avec dotation initiale serveur) puis ouvre la session.
    /// Liée à : IServiceAPI, ReponseConnexion, ConnexionVueModele.
    /// </summary>
    public async Task<ReponseConnexion> InscrireCompteAsync(string identifiant, string nomAffichage, string motDePasse)
    {
        if (string.IsNullOrWhiteSpace(identifiant) || string.IsNullOrWhiteSpace(motDePasse))
            throw new ArgumentException("L'identifiant et le mot de passe sont obligatoires.");

        string identifiantPropre = identifiant.Trim();
        string affichagePropre = string.IsNullOrWhiteSpace(nomAffichage) ? identifiantPropre : nomAffichage.Trim();
        // JsonConvert.SerializeObject sérialise l'objet anonyme au format attendu par l'API
        string corpsJson = JsonConvert.SerializeObject(new
        {
            username = identifiantPropre,
            displayName = affichagePropre,
            password = motDePasse
        });

        string resultat = await EnvoyerEtVerifierServeurAsync(
            () => new HttpRequestMessage(HttpMethod.Post, "auth/register")
            {
                Content = new StringContent(corpsJson, Encoding.UTF8, "application/json")
            },
            autoriserRelanceApresRefresh: false);

        return await OuvrirSessionDepuisReponseAsync(identifiantPropre, resultat);
    }

    /// <summary>
    /// Extrait les jetons JWT et les infos du compte depuis la réponse JSON d'authentification, purge l'ancien cache, sauvegarde la session et lance SignalR.
    /// Liée à : ReponseConnexion, ServiceTempsReel, ServiceAPI.
    /// </summary>
    private async Task<ReponseConnexion> OuvrirSessionDepuisReponseAsync(string identifiantSaisi, string jsonReponse)
    {
        ReponseConnexion? connexion;
        try
        {
            // JsonConvert.DeserializeObject convertit le JSON de réponse en objet ReponseConnexion
            connexion = JsonConvert.DeserializeObject<ReponseConnexion>(jsonReponse);
        }
        catch (Exception ex) when (ex is JsonReaderException || ex is JsonSerializationException)
        {
            throw new InvalidOperationException("Le serveur a renvoyé une réponse d'authentification illisible.", ex);
        }

        if (connexion == null || string.IsNullOrWhiteSpace(connexion.JetonAcces))
            throw new InvalidOperationException("Le jeton d'accès est absent de la réponse du serveur.");

        // Ferme d'abord une éventuelle connexion SignalR du compte précédent avant de basculer de session (isolation Alice / Bob)
        await serviceTempsReel.DeconnecterAsync();
        ViderSessionEtCachePrive();

        utilisateurConnecte = identifiantSaisi.ToLowerInvariant();
        try
        {
            // Lecture complémentaire via JObject pour récupérer displayName et username si présents dans le sous-objet user
            JObject objAuth = AnalyserObjetJsonSansDate(jsonReponse);
            string? nomServeur = (string?)objAuth["user"]?["displayName"] ?? (string?)objAuth["displayName"];
            string? loginServeur = (string?)objAuth["user"]?["username"];
            if (!string.IsNullOrWhiteSpace(loginServeur))
                utilisateurConnecte = loginServeur.Trim().ToLowerInvariant();
            if (!string.IsNullOrWhiteSpace(nomServeur))
                nomAffichageConnecte = nomServeur.Trim();
        }
        catch
        {
            // Ignore si le JSON minimal d'un test ne comporte pas d'objet user
        }

        estConnexionEnDirect = true;
        estEnArrierePlan = false;
        await SauvegarderJetonAsync(connexion.JetonAcces, connexion.JetonRafraichissement, utilisateurConnecte, nomAffichageConnecte);

        if (utiliserStockagePlateforme)
        {
            _ = serviceTempsReel.ConnecterAsync(() => Task.FromResult<string?>(jetonSession));
        }

        return connexion;
    }

    /// <summary>
    /// Recharge le jeton JWT et le compte depuis le coffre chiffré SecureStorage si aucune session n'est encore en mémoire, puis reconnecte SignalR.
    /// Liée à : IServiceAPI, ServiceTempsReel, AppShell, ConnexionVueModele.
    /// </summary>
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
            // SecureStorage : coffre-fort chiffré natif MAUI (Keystore Android / Credential Locker Windows)
            string? jeton = await SecureStorage.Default.GetAsync(CleStockageJeton);
            string? jetonRefresh = await SecureStorage.Default.GetAsync(CleStockageRefreshJeton);
            string? compte = await SecureStorage.Default.GetAsync(CleStockageUtilisateur);
            string? nomAffiche = await SecureStorage.Default.GetAsync(CleStockageNomAffichage);

            if (!string.IsNullOrWhiteSpace(jeton))
            {
                jetonSession = jeton;
                jetonRefreshSession = jetonRefresh;
                if (!string.IsNullOrWhiteSpace(compte))
                    utilisateurConnecte = compte;
                if (!string.IsNullOrWhiteSpace(nomAffiche))
                    nomAffichageConnecte = nomAffiche;

                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jeton);
                _ = serviceTempsReel.ConnecterAsync(() => Task.FromResult<string?>(jetonSession));
                return jeton;
            }
        }
        catch
        {
            // Ignore si SecureStorage indisponible
        }

        return null;
    }

    /// <summary>
    /// Enregistre les jetons JWT et les infos de session en mémoire, dans l'en-tête Authorization du HttpClient et dans SecureStorage.
    /// Liée à : ServiceAPI, ReponseConnexion.
    /// </summary>
    private async Task SauvegarderJetonAsync(string jeton, string? jetonRafraichissement = null, string? compte = null, string? nomAffichage = null)
    {
        jetonSession = jeton;
        if (!string.IsNullOrWhiteSpace(jetonRafraichissement))
            jetonRefreshSession = jetonRafraichissement;

        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jeton);

        if (!PeutUtiliserSecureStorage)
            return;

        try
        {
            // Sauvegarde chiffrée dans SecureStorage pour conserver la session au redémarrage de l'application
            await SecureStorage.Default.SetAsync(CleStockageJeton, jeton);
            if (!string.IsNullOrWhiteSpace(jetonRafraichissement))
                await SecureStorage.Default.SetAsync(CleStockageRefreshJeton, jetonRafraichissement);
            if (!string.IsNullOrWhiteSpace(compte))
                await SecureStorage.Default.SetAsync(CleStockageUtilisateur, compte);
            if (!string.IsNullOrWhiteSpace(nomAffichage))
                await SecureStorage.Default.SetAsync(CleStockageNomAffichage, nomAffichage);
        }
        catch
        {
            // Ignore si SecureStorage indisponible
        }
    }

    /// <summary>
    /// Demande un nouveau jeton d'accès JWT via POST /auth/refresh à l'aide du jeton de rafraîchissement stocké.
    /// Liée à : IServiceAPI, ReponseConnexion, ServiceAPI.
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

    // === [10b] DECONNEXION PROPRE & ISOLATION STRICTE ALICE -> BOB (Maxime) ===
    /// <summary>
    /// Purge intégralement la session courante, SecureStorage et tous les caches privés afin d'empêcher toute fuite de données entre deux comptes (EF004 / REC01).
    /// Liée à : ServiceAPI, Portefeuille, StockBooster, Offre, Carte.
    /// </summary>
    private void ViderSessionEtCachePrive()
    {
        // Numéro de session augmenté de +1 à chaque changement de compte : si une vieille requête d'Alice revient avec du retard, on la jette
        // Interlocked.Increment invalide toute requête réseau du compte précédent encore en vol
        Interlocked.Increment(ref compteurSession);

        // Annule tout minuteur de notification différée en attente pour éviter qu'un événement d'Alice se déclenche chez Bob
        lock (verrouRegroupement)
        {
            sourceRegroupementNotification?.Cancel();
            sourceRegroupementNotification?.Dispose();
            sourceRegroupementNotification = null;
        }
        cotationsEnAttenteUi.Clear();

        client.DefaultRequestHeaders.Authorization = null;
        jetonSession = null;
        jetonRefreshSession = null;
        utilisateurConnecte = "";
        nomAffichageConnecte = "";
        pauseLimitationJusquAUc = DateTimeOffset.MinValue;
        compteurLimitationsConsecutives = 0;

        cacheCatalogueParCompte.Clear();
        cachePortefeuilleParCompte.Clear();
        cacheStockBoosterParCompte.Clear();
        cacheOffresParCarte.Clear();
        cacheOrdresParCompte.Clear();
        cacheActivitesParCompte.Clear();
        mesReservationsConfirmeesServeur.Clear();
        // Remarque : cartesAvecActiviteOffreConnue ne contient que des identifiants publics de cartes du catalogue (aucune donnée privée)
        // afin que le changement de compte sur l'appareil retrouve immédiatement les offres publiées par un autre joueur sans balayer les 300 cartes.

        // lock garantit la remise à zéro propre des références de tâches partagées
        lock (verrouTachesEnCours)
        {
            tacheCatalogueEnCours = null;
            tachePortefeuilleEnCours = null;
            tacheStockBoosterEnCours = null;
            tacheOrdresEnCours = null;
            tacheActivitesEnCours = null;
        }
        tachesOffresCarteEnCours.Clear();

        if (PeutUtiliserSecureStorage)
        {
            try
            {
                // Efface les jetons et identifiants stockés dans SecureStorage
                SecureStorage.Default.Remove(CleStockageJeton);
                SecureStorage.Default.Remove(CleStockageRefreshJeton);
                SecureStorage.Default.Remove(CleStockageUtilisateur);
                SecureStorage.Default.Remove(CleStockageNomAffichage);
            }
            catch
            {
                // Ignore si SecureStorage indisponible
            }
        }

        // Préviens immédiatement tous les écrans actifs ou en mémoire pour purger leur affichage privé
        NotifierInterface(() => SessionReinitialisee?.Invoke());
    }

    /// <summary>
    /// Ferme proprement la connexion temps réel SignalR puis efface intégralement la session et les caches privés.
    /// Liée à : IServiceAPI, ServiceTempsReel, GarageVueModele, AppShell.
    /// </summary>
    public async Task SeDeconnecterAsync()
    {
        await serviceTempsReel.DeconnecterAsync();
        ViderSessionEtCachePrive();
    }

    /// <summary>
    /// Réagit immédiatement aux changements d'état réseau natifs de l'appareil (Wi-Fi coupé, mode avion ou reconnexion).
    /// Liée à : ServiceAPI, ServiceTempsReel.
    /// </summary>
    private void SurConnectiviteAppareilModifiee(object? sender, ConnectivityChangedEventArgs e)
    {
        TraiterChangementConnectivite(e.NetworkAccess == NetworkAccess.Internet);
    }

    /// <summary>
    /// Met à jour l'état en direct lors d'une perte ou reprise de connectivité réseau :
    /// signale immédiatement le mode hors ligne sans attendre l'expiration TCP, puis reconnecte SignalR et resynchronise en REST au retour (REC04, REC14, §7.2).
    /// Liée à : ServiceAPI, ServiceTempsReel, CatalogueVueModele, FicheCarteVueModele, MarcheVueModele.
    /// </summary>
    public void TraiterChangementConnectivite(bool internetDisponible)
    {
        if (!internetDisponible)
        {
            estConnexionEnDirect = false;
            if (!estEnArrierePlan)
            {
                PlanifierNotificationMarcheRegroupee();
            }
            return;
        }

        if (estEnArrierePlan)
            return;

        if (EstAuthentifie)
        {
            estConnexionEnDirect = true;
            if (utiliserStockagePlateforme && !string.IsNullOrWhiteSpace(jetonSession))
            {
                _ = serviceTempsReel.ConnecterAsync(() => Task.FromResult<string?>(jetonSession));
            }
        }

        if (!EstEnPauseLimitation)
        {
            PlanifierNotificationMarcheRegroupee();
        }
    }

    /// <summary>
    /// Suspend la connexion SignalR et annule tout regroupement en attente lorsque l'application passe en arrière-plan sur mobile (ENF010).
    /// Liée à : IServiceAPI, App, ServiceTempsReel.
    /// </summary>
    public async Task SuspendreFluxArrierePlanAsync()
    {
        estEnArrierePlan = true;
        lock (verrouRegroupement)
        {
            sourceRegroupementNotification?.Cancel();
            sourceRegroupementNotification?.Dispose();
            sourceRegroupementNotification = null;
        }
        cotationsEnAttenteUi.Clear();
        await serviceTempsReel.DeconnecterAsync();
    }

    /// <summary>
    /// Réactive le flux SignalR lors du retour au premier plan si l'utilisateur est authentifié, sans déclencher de rafale HTTP (ENF010).
    /// Liée à : IServiceAPI, App, ServiceTempsReel.
    /// </summary>
    public async Task ReprendreFluxAvantPlanAsync()
    {
        estEnArrierePlan = false;
        if (EstAuthentifie && utiliserStockagePlateforme && !string.IsNullOrWhiteSpace(jetonSession))
        {
            await serviceTempsReel.ConnecterAsync(() => Task.FromResult<string?>(jetonSession));
        }
    }

    /// <summary>
    /// Injecte directement un utilisateur et un jeton JWT en mémoire pour initialiser un scénario de test unitaire sans passer par /auth/login.
    /// Liée à : ServiceAPI.
    /// </summary>
    public void DefinirSessionPourTest(string utilisateur, string jetonAcces, string? jetonRafraichissement = null)
    {
        ViderSessionEtCachePrive();
        utilisateurConnecte = (utilisateur ?? "").Trim().ToLowerInvariant();
        jetonSession = jetonAcces;
        jetonRefreshSession = jetonRafraichissement;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jetonAcces);
    }

    // Catalogue partagé entre écrans, fiches voitures et historique de cours (RM001, RM002, EF010 à EF024) --------------------------------------

    /// <summary>
    /// Convertit un libellé de rareté affiché en français (ex. Légendaire, Commune) vers le paramètre anglais attendu par l'API REST.
    /// Liée à : Carte, CatalogueVueModele, ServiceAPI.
    /// </summary>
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
    /// Récupère le catalogue de cartes depuis GET /cards avec filtres optionnels, en réutilisant le cache partagé et en mutualisant les appels simultanés.
    /// Liée à : IServiceAPI, Carte, CatalogueVueModele, MarcheVueModele, OrdresVueModele.
    /// </summary>
    public async Task<List<Carte>> RecupererCatalogueAsync(
        string? recherche = null,
        string? rarete = null,
        string? marque = null,
        string? modele = null,
        string? tri = null,
        CancellationToken jetonAnnulation = default,
        bool forcerActualisation = false)
    {
        await RestaurerAuthentificationAsync();

        string? rareteApi = ConvertirRareteVersParametreApi(rarete);
        bool estCatalogueCompletSansFiltre =
            string.IsNullOrWhiteSpace(recherche) &&
            string.IsNullOrWhiteSpace(rareteApi) &&
            string.IsNullOrWhiteSpace(marque) &&
            string.IsNullOrWhiteSpace(modele) &&
            string.IsNullOrWhiteSpace(tri);

        if (estCatalogueCompletSansFiltre)
        {
            if (!forcerActualisation &&
                cacheCatalogueParCompte.TryGetValue(CleCompteCourant, out var entree) &&
                DateTimeOffset.UtcNow - entree.DateLectureUtc < DureeFraicheurCatalogue &&
                entree.Cartes.Count > 0)
            {
                return entree.Cartes.ToList();
            }

            Task<List<Carte>>? tachePartagee;
            // lock évite que deux écrans lancent deux chargements identiques du catalogue en parallèle
            lock (verrouTachesEnCours)
            {
                if (forcerActualisation || tacheCatalogueEnCours == null || tacheCatalogueEnCours.IsCompleted)
                {
                    tacheCatalogueEnCours = ChargerCatalogueServeurInterneAsync(null, null, null, null, null, jetonAnnulation);
                }
                tachePartagee = tacheCatalogueEnCours;
            }

            var resultatComplet = await tachePartagee;
            return resultatComplet.ToList();
        }

        return await ChargerCatalogueServeurInterneAsync(recherche, rareteApi, marque, modele, tri, jetonAnnulation);
    }

    /// <summary>
    /// Interroge toutes les pages de GET /cards en encodant les paramètres d'URL, dédoublonne les cartes et alimente le cache local.
    /// Liée à : Carte, ServiceAPI.
    /// </summary>
    private async Task<List<Carte>> ChargerCatalogueServeurInterneAsync(
        string? recherche,
        string? rareteApi,
        string? marque,
        string? modele,
        string? tri,
        CancellationToken jetonAnnulation)
    {
        var filtresBase = new List<string>();
        // Uri.EscapeDataString encode les espaces et caractères spéciaux pour construire une URL valide
        if (!string.IsNullOrWhiteSpace(recherche))
            filtresBase.Add($"search={Uri.EscapeDataString(recherche.Trim())}");
        if (!string.IsNullOrWhiteSpace(marque))
            filtresBase.Add($"brand={Uri.EscapeDataString(marque.Trim())}");
        if (!string.IsNullOrWhiteSpace(modele))
            filtresBase.Add($"model={Uri.EscapeDataString(modele.Trim())}");
        if (!string.IsNullOrWhiteSpace(rareteApi))
            filtresBase.Add($"rarity={Uri.EscapeDataString(rareteApi)}");
        if (!string.IsNullOrWhiteSpace(tri))
            filtresBase.Add($"sort={Uri.EscapeDataString(tri.Trim())}");

        // Fonction locale qui assemble l'URL paginée pour une page donnée (100 cartes par page)
        string ConstruireUrlPage(int numeroPage)
        {
            var parametres = new List<string>(filtresBase)
            {
                $"page={numeroPage}",
                "pageSize=100"
            };
            return $"cards?{string.Join("&", parametres)}";
        }

        int generationSession = Volatile.Read(ref compteurSession);
        string compteRequete = CleCompteCourant;

        string jsonPage1 = await EnvoyerEtVerifierServeurAsync(
            () => new HttpRequestMessage(HttpMethod.Get, ConstruireUrlPage(1)),
            jetonAnnulation);

        var (cartesPage1, nombrePages) = ExtrairePageCartes(jsonPage1);
        var resultatSansDoublon = new List<Carte>();
        // HashSet avec StringComparer.OrdinalIgnoreCase garantit qu'un même identifiant de carte n'est ajouté qu'une seule fois
        var idsAjoutes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var carte in cartesPage1)
        {
            if (!string.IsNullOrWhiteSpace(carte.Identifiant) && idsAjoutes.Add(carte.Identifiant))
            {
                dictionnaireCartesServeur[carte.Identifiant] = carte;
                resultatSansDoublon.Add(carte);
            }
        }

        if (nombrePages > 1)
        {
            for (int page = 2; page <= Math.Min(nombrePages, 12); page++)
            {
                int pageCourante = page;
                string jsonPage = await EnvoyerEtVerifierServeurAsync(
                    () => new HttpRequestMessage(HttpMethod.Get, ConstruireUrlPage(pageCourante)),
                    jetonAnnulation);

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

        if (filtresBase.Count == 0 &&
            Volatile.Read(ref compteurSession) == generationSession &&
            string.Equals(CleCompteCourant, compteRequete, StringComparison.OrdinalIgnoreCase))
        {
            cacheCatalogueParCompte[compteRequete] = (resultatSansDoublon.ToList(), DateTimeOffset.UtcNow);
        }

        return resultatSansDoublon;
    }

    /// <summary>
    /// Retourne une copie du dernier catalogue déjà mis en cache pour le compte courant (utile si le réseau est indisponible ou en pause 429).
    /// Liée à : IServiceAPI, Carte, CatalogueVueModele, MarcheVueModele.
    /// </summary>
    public List<Carte> ObtenirCatalogueCacheHorsLigne()
    {
        if (cacheCatalogueParCompte.TryGetValue(CleCompteCourant, out var cache) && cache.Cartes.Count > 0)
            return cache.Cartes.ToList();

        return new List<Carte>();
    }

    /// <summary>
    /// Désérialise une page JSON du catalogue (tableau direct ou objet paginé avec items/cards/data) et retourne la liste des cartes ainsi que le nombre total de pages.
    /// Liée à : Carte, ServiceAPI.
    /// </summary>
    private static (List<Carte> Cartes, int NombrePages) ExtrairePageCartes(string json)
    {
        try
        {
            // JToken permet d'accepter aussi bien un tableau JSON (JArray) qu'un objet paginé (JObject)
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
    /// Charge la fiche détaillée d'une carte via GET /cards/{id} et met à jour le dictionnaire de référence en mémoire.
    /// Liée à : IServiceAPI, Carte, FicheCarteVueModele.
    /// </summary>
    public async Task<Carte> RecupererFicheCarteAsync(string identifiant, CancellationToken jetonAnnulation = default)
    {
        if (string.IsNullOrWhiteSpace(identifiant))
            throw new ArgumentException("L'identifiant de la carte ne peut pas être vide.", nameof(identifiant));

        await RestaurerAuthentificationAsync();

        // Uri.EscapeDataString protège l'identifiant dans le segment d'URL
        string url = $"cards/{Uri.EscapeDataString(identifiant.Trim())}";
        string json = await EnvoyerEtVerifierServeurAsync(
            () => new HttpRequestMessage(HttpMethod.Get, url),
            jetonAnnulation);

        Carte? carte;
        try
        {
            JObject obj = AnalyserObjetJsonSansDate(json);
            carte = obj.ToObject<Carte>();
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
    /// Récupère l'historique des cours d'une carte via GET /cards/{id}/quotes et calcule la hauteur proportionnelle de chaque barre pour le graphique.
    /// Liée à : IServiceAPI, Carte, PointCotationMarche, FicheCarteVueModele.
    /// </summary>
    public async Task<List<PointCotationMarche>> RecupererHistoriqueCoursAsync(
        Carte? carte,
        int nombrePoints = 10,
        CancellationToken jetonAnnulation = default)
    {
        var points = new List<PointCotationMarche>();
        if (carte == null || string.IsNullOrWhiteSpace(carte.Identifiant))
            return points;

        // Math.Clamp borne le nombre de points demandés entre 3 et 50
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
        catch (LimitationDebitApiException)
        {
            throw;
        }
        catch
        {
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
            decimal minPrix = points.Min(p => p.Prix);
            decimal maxPrix = points.Max(p => p.Prix);
            decimal ecart = maxPrix - minPrix;

            // Normalise chaque prix en hauteur de barre graphique (entre 22 et 86 pixels)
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
                AppliquerPointCotationSurCarte(carte, dernier);
            }
        }

        return points;
    }

    /// <summary>
    /// Vérifie que le dictionnaire local des cartes du catalogue est rempli (sinon le charge) afin de pouvoir associer les identifiants de cartes aux offres, positions et ordres.
    /// Liée à : Carte, ServiceAPI.
    /// </summary>
    private async Task AssurerDictionnaireCartesAsync(CancellationToken jetonAnnulation = default)
    {
        if (dictionnaireCartesServeur.IsEmpty && !EstEnPauseLimitation)
        {
            try
            {
                await RecupererCatalogueAsync(jetonAnnulation: jetonAnnulation);
            }
            catch (LimitationDebitApiException)
            {
                throw;
            }
            catch
            {
                // Continue avec les cartes déjà connues
            }
        }
    }

    /// <summary>
    /// Retrouve un objet Carte complet à partir d'un sous-objet JSON, du dictionnaire de catalogue en mémoire ou des champs du parent JSON (avec solution de secours si inconnu).
    /// Liée à : Carte, Portefeuille, Offre, OrdreConditionnel, TransactionActivite, ServiceAPI.
    /// </summary>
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

    // Portefeuille officiel partagé entre écrans (GET /portfolio - RM010, EF050 à EF053) --------------------------------------

    /// <summary>
    /// Récupère le portefeuille du joueur connecté (solde et exemplaires possédés) en utilisant le cache s'il est encore frais.
    /// Liée à : IServiceAPI, Portefeuille, GarageVueModele, MarcheVueModele, CreationOffreVueModele, OrdresVueModele.
    /// </summary>
    public Task<Portefeuille> RecupererPortefeuilleAsync(CancellationToken jetonAnnulation = default)
    {
        return RecupererPortefeuilleAsync(forcerActualisation: false, jetonAnnulation);
    }

    /// <summary>
    /// Récupère le portefeuille du joueur depuis GET /portfolio avec possibilité de forcer l'actualisation et déduplication des appels simultanés.
    /// Liée à : IServiceAPI, Portefeuille, CartePossedee, GarageVueModele, MarcheVueModele.
    /// </summary>
    public async Task<Portefeuille> RecupererPortefeuilleAsync(bool forcerActualisation, CancellationToken jetonAnnulation = default)
    {
        await RestaurerAuthentificationAsync();

        if (!forcerActualisation &&
            cachePortefeuilleParCompte.TryGetValue(CleCompteCourant, out var cache) &&
            DateTimeOffset.UtcNow - cache.DateLectureUtc < DureeFraicheurPortefeuille)
        {
            return cache.Portefeuille;
        }

        Task<Portefeuille>? tachePartagee;
        // lock partage la même requête GET /portfolio entre plusieurs écrans qui la demandent simultanément
        lock (verrouTachesEnCours)
        {
            if (forcerActualisation || tachePortefeuilleEnCours == null || tachePortefeuilleEnCours.IsCompleted)
            {
                tachePortefeuilleEnCours = ChargerPortefeuilleServeurInterneAsync(jetonAnnulation);
            }
            tachePartagee = tachePortefeuilleEnCours;
        }

        return await tachePartagee;
    }

    /// <summary>
    /// Interroge GET /portfolio, analyse le solde, les indicateurs de performance et chaque exemplaire possédé puis met le résultat en cache.
    /// Liée à : Portefeuille, CartePossedee, Carte, ServiceAPI.
    /// </summary>
    private async Task<Portefeuille> ChargerPortefeuilleServeurInterneAsync(CancellationToken jetonAnnulation)
    {
        int generationSession = Volatile.Read(ref compteurSession);
        string compteRequete = CleCompteCourant;

        string json = await EnvoyerEtVerifierServeurAsync(
            () => new HttpRequestMessage(HttpMethod.Get, "portfolio"),
            jetonAnnulation);

        try
        {
            // JToken/JObject/JArray permettent de lire les différents alias de propriétés renvoyés par l'API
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
                portefeuille.Solde = LireDecimalJson(
                    objet["balance"]
                    ?? objet["cashBalance"]
                    ?? objet["cash"]
                    ?? objet["availableBalance"]
                    ?? objet["availableCredits"]
                    ?? objet["credits"]
                    ?? objet["wallet"]?["balance"]);
                portefeuille.ValeurTotaleServeur = LireDecimalNullableJson(
                    objet["totalValuation"] ?? objet["totalValue"] ?? objet["portfolioValue"] ?? objet["currentValue"] ?? objet["cardsValue"] ?? objet["holdingsValue"]);
                portefeuille.TotalGainPerteServeur = LireDecimalNullableJson(
                    objet["totalProfitLoss"] ?? objet["totalGainLoss"] ?? objet["totalPnl"] ?? objet["profitLoss"] ?? objet["gainLoss"] ?? objet["performance"]);
                portefeuille.PourcentagePerformanceServeur = LireDecimalNullableJson(
                    objet["totalProfitLossPercent"] ?? objet["totalGainLossPercent"] ?? objet["profitLossPercent"] ?? objet["performancePercent"]);

                tableauPositions = (objet["positions"] as JArray)
                    ?? (objet["items"] as JArray)
                    ?? (objet["copies"] as JArray)
                    ?? (objet["ownedCards"] as JArray)
                    ?? (objet["cards"] as JArray);
            }

            if (tableauPositions != null && tableauPositions.Count > 0 && tableauPositions.Any(e => e["card"] == null))
            {
                await AssurerDictionnaireCartesAsync(jetonAnnulation);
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

                    // Synchronise le cours de référence de la carte si GET /portfolio renvoie currentValue sans sous-objet quote
                    if (carteAssociee.PrixOfficiel <= 0m && valeurActuelle > 0m)
                    {
                        carteAssociee.PrixOfficiel = valeurActuelle;
                    }

                    decimal? gainPerte = LireDecimalNullableJson(
                        element["gainLoss"] ?? element["profitLoss"] ?? element["pnl"] ?? element["unrealizedGainLoss"] ?? element["performance"]);

                    decimal? pctGainPerte = LireDecimalNullableJson(
                        element["gainLossPercent"] ?? element["profitLossPercent"] ?? element["pnlPercent"] ?? element["performancePercent"]);

                    string statutEx = (string?)element["status"] ?? (string?)element["state"] ?? "available";
                    bool estEngagee = (element["isListed"] != null && (bool)element["isListed"]!)
                                      || (element["isReserved"] != null && (bool)element["isReserved"]!)
                                      || (element["isLocked"] != null && (bool)element["isLocked"]!)
                                      || !string.IsNullOrWhiteSpace((string?)element["activeOfferId"]);

                    string idCarteEffectif = string.IsNullOrWhiteSpace(idCarte) ? carteAssociee.Identifiant : idCarte;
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
                        IdentifiantCarte = idCarteEffectif,
                        StatutExemplaire = statutEx
                    };

                    if (position.EstEngageeDansOperation && !string.IsNullOrWhiteSpace(idCarteEffectif))
                    {
                        EnregistrerActivitePubliqueCarte(idCarteEffectif);
                    }

                    listePositions.Add(position);
                }
            }

            // ObservableCollection notifie automatiquement les vues MAUI lorsque son contenu change
            portefeuille.CartesPossedees = new ObservableCollection<CartePossedee>(listePositions);
            // Ne met en cache que si la session n'a pas changé pendant l'aller-retour réseau (isolation stricte entre comptes)
            if (Volatile.Read(ref compteurSession) == generationSession &&
                string.Equals(CleCompteCourant, compteRequete, StringComparison.OrdinalIgnoreCase))
            {
                cachePortefeuilleParCompte[compteRequete] = (portefeuille, DateTimeOffset.UtcNow);
            }
            return portefeuille;
        }
        catch (Exception ex) when (ex is JsonReaderException || ex is JsonSerializationException)
        {
            throw new InvalidOperationException("Le serveur a renvoyé des données JSON invalides pour le portefeuille.", ex);
        }
    }

    /// <summary>
    /// Raccourci retournant uniquement la collection des cartes possédées par le joueur à partir de son portefeuille.
    /// Liée à : IServiceAPI, Portefeuille, CartePossedee, CreationOffreVueModele, GarageVueModele.
    /// </summary>
    public async Task<ObservableCollection<CartePossedee>> RecupererCartesPossedeesAsync(CancellationToken jetonAnnulation = default)
    {
        var portefeuille = await RecupererPortefeuilleAsync(false, jetonAnnulation);
        return portefeuille.CartesPossedees;
    }

    // Boosters officiels du serveur (GET /boosters et POST /boosters/open) --------------------------------------

    /// <summary>
    /// Consulte le stock personnel de boosters via GET /boosters (compte identifié par le JWT), avec cache court et déduplication des requêtes simultanées.
    /// Liée à : IServiceAPI, StockBooster, BoosterVueModele, GarageVueModele.
    /// </summary>
    public async Task<StockBooster> RecupererStockBoostersAsync(bool forcerActualisation = false, CancellationToken jetonAnnulation = default)
    {
        await RestaurerAuthentificationAsync();

        if (!forcerActualisation &&
            cacheStockBoosterParCompte.TryGetValue(CleCompteCourant, out var cache) &&
            DateTimeOffset.UtcNow - cache.DateLectureUtc < DureeFraicheurStockBooster)
        {
            return cache.Stock;
        }

        Task<StockBooster>? tachePartagee;
        // lock partage la tâche GET /boosters si plusieurs écrans la demandent en même temps
        lock (verrouTachesEnCours)
        {
            if (forcerActualisation || tacheStockBoosterEnCours == null || tacheStockBoosterEnCours.IsCompleted)
            {
                tacheStockBoosterEnCours = ChargerStockBoosterInterneAsync(jetonAnnulation);
            }
            tachePartagee = tacheStockBoosterEnCours;
        }

        return await tachePartagee;
    }

    /// <summary>
    /// Interroge GET /boosters, désérialise les informations de stock et de prochaine recharge UTC puis enregistre le résultat dans le cache du compte.
    /// Liée à : StockBooster, ServiceAPI.
    /// </summary>
    private async Task<StockBooster> ChargerStockBoosterInterneAsync(CancellationToken jetonAnnulation)
    {
        int generationSession = Volatile.Read(ref compteurSession);
        string compteRequete = CleCompteCourant;

        string json = await EnvoyerEtVerifierServeurAsync(
            () => new HttpRequestMessage(HttpMethod.Get, "boosters"),
            jetonAnnulation);

        try
        {
            JObject obj = AnalyserObjetJsonSansDate(json);
            var stock = obj.ToObject<StockBooster>() ?? new StockBooster();

            if (LireDateIsoUtc((string?)obj["serverTime"], out DateTimeOffset srvUtc))
                stock.HeureServeur = srvUtc;

            if (obj["nextRechargeAt"] == null || obj["nextRechargeAt"]!.Type == JTokenType.Null)
            {
                stock.ProchaineRechargeUtc = null;
            }
            else if (LireDateIsoUtc((string?)obj["nextRechargeAt"], out DateTimeOffset nextUtc))
            {
                stock.ProchaineRechargeUtc = nextUtc;
            }

            stock.HorodatageReceptionLocaleUtc = DateTimeOffset.UtcNow;
            // Évite qu'un stock d'Alice reçu tardivement écrase celui de Bob après changement de compte
            if (Volatile.Read(ref compteurSession) == generationSession &&
                string.Equals(CleCompteCourant, compteRequete, StringComparison.OrdinalIgnoreCase))
            {
                cacheStockBoosterParCompte[compteRequete] = (stock, DateTimeOffset.UtcNow);
            }
            return stock;
        }
        catch (Exception ex) when (ex is JsonReaderException || ex is JsonSerializationException)
        {
            throw new InvalidOperationException("Le serveur a renvoyé un format JSON invalide pour le stock de boosters.", ex);
        }
    }

    /// <summary>
    /// Retourne ou crée une clé d'idempotence UUID unique associée exclusivement au compte connecté.
    /// Tant que l'ouverture n'a pas été confirmée (perte réseau, timeout, 429 ou 500), la même clé est conservée pour éviter un double tirage.
    /// Liée à : IServiceAPI, Booster, BoosterVueModele.
    /// </summary>
    public string ObtenirOuCreerCleOuvertureBooster()
    {
        string compte = CleCompteCourant;
        if (clesOuvertureBoosterParCompte.TryGetValue(compte, out string? cleEnMemoire) && !string.IsNullOrWhiteSpace(cleEnMemoire))
            return cleEnMemoire;

        if (PeutUtiliserSecureStorage && !string.Equals(compte, "visiteur", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                // Preferences conserve la clé d'idempotence en cours même si l'application est fermée avant confirmation
                string cleStockee = Preferences.Default.Get(PrefixeCleIdempotenceBooster + compte, "");
                if (!string.IsNullOrWhiteSpace(cleStockee) && cleStockee.Length <= 128)
                {
                    clesOuvertureBoosterParCompte[compte] = cleStockee;
                    return cleStockee;
                }
            }
            catch
            {
                // Ignore si Preferences indisponible
            }
        }

        string nouvelleCle = Guid.NewGuid().ToString();
        EnregistrerCleOuvertureBoosterCompte(compte, nouvelleCle);
        return nouvelleCle;
    }

    /// <summary>
    /// Enregistre ou supprime la clé d'idempotence de booster pour un compte donné, à la fois en mémoire et dans Preferences MAUI.
    /// Liée à : ServiceAPI, Booster.
    /// </summary>
    private void EnregistrerCleOuvertureBoosterCompte(string compte, string? cle)
    {
        if (string.IsNullOrWhiteSpace(cle))
        {
            clesOuvertureBoosterParCompte.TryRemove(compte, out _);
            if (PeutUtiliserSecureStorage && !string.Equals(compte, "visiteur", StringComparison.OrdinalIgnoreCase))
            {
                try { Preferences.Default.Remove(PrefixeCleIdempotenceBooster + compte); } catch { }
            }
            return;
        }

        clesOuvertureBoosterParCompte[compte] = cle;
        if (PeutUtiliserSecureStorage && !string.Equals(compte, "visiteur", StringComparison.OrdinalIgnoreCase))
        {
            try { Preferences.Default.Set(PrefixeCleIdempotenceBooster + compte, cle); } catch { }
        }
    }

    /// <summary>
    /// Ouvre un booster gratuit sur le serveur via POST /boosters/open avec l'en-tête Idempotency-Key et retourne les 3 exemplaires tirés.
    /// Liée à : IServiceAPI, Booster, Carte, StockBooster, BoosterVueModele.
    /// </summary>
    // === [6a] BOOSTER SERVEUR : OUVERTURE SANS CORPS + CLE D'IDEMPOTENCE PAR COMPTE (Ewenn) ===
    public async Task<Booster> OuvrirBoosterAsync(string? cleIdempotence = null, CancellationToken jetonAnnulation = default)
    {
        await RestaurerAuthentificationAsync();

        string compte = CleCompteCourant;
        // On génère (ou réutilise) une clé unique pour ce compte afin qu'un réessai réseau ne consomme jamais 2 boosters
        string cleEffective = string.IsNullOrWhiteSpace(cleIdempotence)
            ? ObtenirOuCreerCleOuvertureBooster()
            : cleIdempotence.Trim();

        if (string.IsNullOrWhiteSpace(cleEffective) || cleEffective.Length > 128)
            throw new InvalidOperationException("La clé d'idempotence du booster doit contenir entre 1 et 128 caractères.");

        EnregistrerCleOuvertureBoosterCompte(compte, cleEffective);

        string jsonReponse;
        try
        {
            jsonReponse = await EnvoyerEtVerifierServeurAsync(() =>
            {
                var req = new HttpRequestMessage(HttpMethod.Post, "boosters/open");
                // Idempotency-Key garantit côté serveur qu'une ré-émission réseau ne consomme pas deux boosters
                req.Headers.Add("Idempotency-Key", cleEffective);
                return req;
            }, jetonAnnulation);
        }
        catch (LimitationDebitApiException)
        {
            // Sur 429, la même ouverture conserve impérativement sa clé d'idempotence
            throw;
        }
        catch (InvalidOperationException ex)
        {
            // Sur 409 (stock épuisé / catalogue incomplet) ou 422 (clé invalide), l'intention est refusée définitivement : on libère la clé
            if (ex.Message.Contains("Aucun booster disponible", StringComparison.OrdinalIgnoreCase) ||
                ex.Message.Contains("catalogue de boosters", StringComparison.OrdinalIgnoreCase) ||
                ex.Message.Contains("clé d'idempotence", StringComparison.OrdinalIgnoreCase))
            {
                EnregistrerCleOuvertureBoosterCompte(compte, null);
            }
            throw;
        }

        Booster? recu;
        try
        {
            JObject obj = AnalyserObjetJsonSansDate(jsonReponse);
            recu = obj.ToObject<Booster>();
            if (recu != null)
            {
                recu.CleIdempotence = cleEffective;
                if (LireDateIsoUtc((string?)obj["openedAt"], out DateTimeOffset openedUtc))
                    recu.DateOuvertureUtc = openedUtc;
                if (obj["nextRechargeAt"] != null && obj["nextRechargeAt"]!.Type != JTokenType.Null &&
                    LireDateIsoUtc((string?)obj["nextRechargeAt"], out DateTimeOffset nextUtc))
                {
                    recu.ProchaineRechargeUtc = nextUtc;
                }
            }
        }
        catch (Exception ex) when (ex is JsonReaderException || ex is JsonSerializationException)
        {
            throw new InvalidOperationException("Le serveur a renvoyé un reçu de booster JSON illisible.", ex);
        }

        if (recu == null || !recu.EstValideParServeur)
        {
            throw new InvalidOperationException("Le serveur n'a pas confirmé l'ouverture du booster avec 3 exemplaires et un identifiant de transaction valide.");
        }

        foreach (var attribution in recu.CartesAttribuees)
        {
            if (attribution.Carte != null && !string.IsNullOrWhiteSpace(attribution.Carte.Identifiant))
            {
                dictionnaireCartesServeur[attribution.Carte.Identifiant] = attribution.Carte;
            }
        }

        // Confirmation reçue du serveur : on libère la clé d'idempotence de cette intention et on invalide les caches portefeuille/stock/activité
        EnregistrerCleOuvertureBoosterCompte(compte, null);
        InvaliderCachePortefeuilleCompteCourant();
        InvaliderCacheStockBoosterCompteCourant();
        InvaliderCacheOrdresEtActivitesCompteCourant();

        return recu;
    }

    // Marché : chargement des offres à la demande, cache partagé et arrêt sur 429 (EF030 à EF036, RM003 à RM006) --------------------------------------

    /// <summary>
    /// Récupère les offres pour une carte précise, ou pour un lot restreint de cartes actives et visibles afin d'éviter un balayage complet des 300 cartes.
    /// Liée à : IServiceAPI, Offre, Carte, MarcheVueModele, FicheCarteVueModele.
    /// </summary>
    public async Task<List<Offre>> RecupererOffresAsync(string? identifiantCarte = null, CancellationToken jetonAnnulation = default)
    {
        await RestaurerAuthentificationAsync();

        if (!string.IsNullOrWhiteSpace(identifiantCarte))
        {
            await AssurerDictionnaireCartesAsync(jetonAnnulation);
            return await RecupererOffresPourUneCarteAsync(identifiantCarte.Trim(), forcerActualisation: false, jetonAnnulation);
        }

        await AssurerDictionnaireCartesAsync(jetonAnnulation);

        // Sélectionne uniquement les cartes ayant une activité d'offre connue + la première tranche visible (max TailleLotOffresALaDemande)
        var cibles = new List<string>();
        var dejaVus = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string idActif in ObtenirCartesAvecActiviteMarcheConnue())
        {
            if (!string.IsNullOrWhiteSpace(idActif) && dejaVus.Add(idActif))
                cibles.Add(idActif);
            if (cibles.Count >= TailleLotOffresALaDemande)
                break;
        }

        foreach (var carte in dictionnaireCartesServeur.Values.OrderBy(c => c.Marque).ThenBy(c => c.Modele))
        {
            if (cibles.Count >= TailleLotOffresALaDemande)
                break;

            if (!string.IsNullOrWhiteSpace(carte.Identifiant) && dejaVus.Add(carte.Identifiant))
                cibles.Add(carte.Identifiant);
        }

        return await RecupererOffresCartesAsync(cibles, forcerActualisation: false, jetonAnnulation);
    }

    /// <summary>
    /// Charge à la demande les offres pour une liste ciblée de cartes en limitant la concurrence, en réutilisant le cache et en stoppant tout le lot dès le premier HTTP 429.
    /// Liée à : IServiceAPI, Offre, MarcheVueModele, ActiviteVueModele.
    /// </summary>
    public async Task<List<Offre>> RecupererOffresCartesAsync(
        IEnumerable<string> identifiantsCartes,
        bool forcerActualisation = false,
        CancellationToken jetonAnnulation = default)
    {
        await RestaurerAuthentificationAsync();

        var idsUniques = (identifiantsCartes ?? Enumerable.Empty<string>())
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(14)
            .ToList();

        if (idsUniques.Count == 0)
            return ObtenirOffresEnCachePourCartes(idsUniques);

        await AssurerDictionnaireCartesAsync(jetonAnnulation);

        // === [8c] SOBRIETE MARCHE : MAXIMUM 3 REQUETES EN PARALLELE (Maxime) ===
        // ConcurrentBag : collection thread-safe où plusieurs tâches parallèles peuvent ajouter des offres sans conflit
        var offresAgreges = new ConcurrentBag<Offre>();
        // SemaphoreSlim(3) fonctionne comme un feu vert à 3 places : maximum 3 requêtes partent en même temps pour éviter un 429
        // SemaphoreSlim limite le nombre de requêtes HTTP exécutées en même temps (ici ConcurrenceMaxOffres = 3)
        using var semaphore = new SemaphoreSlim(ConcurrenceMaxOffres);
        // CreateLinkedTokenSource lie le jeton d'annulation de l'appelant à un jeton local pour couper tout le lot sur erreur 429
        using var ctsLot = CancellationTokenSource.CreateLinkedTokenSource(jetonAnnulation);
        Exception? premiereErreurCritique = null;

        var taches = idsUniques.Select(async idCarte =>
        {
            try
            {
                await semaphore.WaitAsync(ctsLot.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            try
            {
                if (ctsLot.IsCancellationRequested)
                    return;

                var offresCarte = await RecupererOffresPourUneCarteAsync(idCarte, forcerActualisation, ctsLot.Token);
                foreach (var o in offresCarte)
                {
                    offresAgreges.Add(o);
                }
            }
            catch (OperationCanceledException) when (ctsLot.IsCancellationRequested && !jetonAnnulation.IsCancellationRequested)
            {
                // Lot interrompu volontairement suite à un 429 ou une erreur serveur sur une requête voisine
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Interlocked.CompareExchange conserve uniquement la première exception survenue entre plusieurs tâches parallèles
                Interlocked.CompareExchange(ref premiereErreurCritique, ex, null);
                // Interrompt immédiatement les autres requêtes en attente (évite toute rafale continue après un 429 !)
                ctsLot.Cancel();
            }
            finally
            {
                semaphore.Release();
            }
        });

        // Task.WhenAll attend la fin (ou l'annulation) de toutes les tâches du lot en parallèle
        await Task.WhenAll(taches);

        if (premiereErreurCritique != null)
        {
            // ExceptionDispatchInfo relance l'exception d'origine tout en préservant sa pile d'appels complète
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(premiereErreurCritique).Throw();
        }

        return offresAgreges
            .OrderByDescending(o => o.DateCreation ?? DateTimeOffset.MinValue)
            .ThenBy(o => o.Prix)
            .ToList();
    }

    /// <summary>
    /// Récupère les offres et réservations concernant le joueur connecté (cartes de son portefeuille et cartes suivies) sans parcourir tout le catalogue.
    /// Liée à : IServiceAPI, Offre, Portefeuille, MarcheVueModele, ActiviteVueModele.
    /// </summary>
    public async Task<List<Offre>> RecupererMesOffresEtReservationsAsync(bool forcerActualisation = false, CancellationToken jetonAnnulation = default)
    {
        await RestaurerAuthentificationAsync();

        var portefeuille = await RecupererPortefeuilleAsync(forcerActualisation, jetonAnnulation);
        var idsCibles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // 1. Cartes possédées par l'utilisateur (GET /portfolio renvoie state="owned" même pour un exemplaire mis en vente)
        foreach (var pos in portefeuille.CartesPossedees)
        {
            if (!string.IsNullOrWhiteSpace(pos.IdentifiantCarte))
            {
                idsCibles.Add(pos.IdentifiantCarte);
            }
        }

        // 2. Cartes ayant fait l'objet d'une réservation ou d'une offre suivie pendant la session
        foreach (string idActif in ObtenirCartesAvecActiviteMarcheConnue())
        {
            if (!string.IsNullOrWhiteSpace(idActif))
                idsCibles.Add(idActif);
        }

        if (idsCibles.Count == 0)
            return ObtenirDernieresOffresConnues();

        return await RecupererOffresCartesAsync(idsCibles, forcerActualisation, jetonAnnulation);
    }

    /// <summary>
    /// Retourne les dernières offres déjà présentes en cache pour le compte courant (permet de garder l'affichage en cas de 429 ou hors ligne).
    /// Liée à : IServiceAPI, Offre, MarcheVueModele, ActiviteVueModele.
    /// </summary>
    public List<Offre> ObtenirDernieresOffresConnues()
    {
        string prefixe = CleCompteCourant + ":";
        return cacheOffresParCarte
            .Where(kv => kv.Key.StartsWith(prefixe, StringComparison.OrdinalIgnoreCase))
            .SelectMany(kv => kv.Value.Offres)
            .GroupBy(o => o.Identifiant, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderByDescending(o => o.DateCreation ?? DateTimeOffset.MinValue)
            .ThenBy(o => o.Prix)
            .ToList();
    }

    /// <summary>
    /// Retourne les identifiants publics des cartes ayant récemment reçu une offre ou une réservation sur le marché
    /// (triés du plus récent au plus ancien, sans aucune donnée personnelle ni cache privé).
    /// Liée à : IServiceAPI, Carte, Offre, MarcheVueModele.
    /// </summary>
    public List<string> ObtenirCartesAvecActiviteMarcheConnue()
    {
        return cartesAvecActiviteOffreConnue
            .OrderByDescending(kv => kv.Value)
            .Select(kv => kv.Key)
            .ToList();
    }

    /// <summary>
    /// Retourne les identifiants de cartes uniques présents dans le portefeuille en cache du compte courant
    /// afin que le Marché priorise les cartes du joueur dans son lot de chargement.
    /// Liée à : IServiceAPI, Portefeuille, MarcheVueModele.
    /// </summary>
    public List<string> ObtenirCartesPortefeuilleEnCache()
    {
        if (!cachePortefeuilleParCompte.TryGetValue(CleCompteCourant, out var entree))
            return new List<string>();

        return entree.Portefeuille.CartesPossedees
            .Select(p => p.IdentifiantCarte)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Rassemble depuis le cache mémoire toutes les offres connues pour une liste donnée d'identifiants de cartes.
    /// Liée à : Offre, ServiceAPI.
    /// </summary>
    private List<Offre> ObtenirOffresEnCachePourCartes(IEnumerable<string> idsCartes)
    {
        var resultat = new List<Offre>();
        foreach (string id in idsCartes)
        {
            if (cacheOffresParCarte.TryGetValue($"{CleCompteCourant}:{id}", out var entree))
            {
                resultat.AddRange(entree.Offres);
            }
        }
        return resultat;
    }

    /// <summary>
    /// Récupère les offres d'une seule carte en consultant d'abord le cache (20 s), puis une éventuelle requête déjà en cours avant d'interroger l'API.
    /// Liée à : Offre, ServiceAPI.
    /// </summary>
    private async Task<List<Offre>> RecupererOffresPourUneCarteAsync(
        string identifiantCarte,
        bool forcerActualisation,
        CancellationToken jetonAnnulation)
    {
        string cleCache = $"{CleCompteCourant}:{identifiantCarte}";

        if (!forcerActualisation &&
            cacheOffresParCarte.TryGetValue(cleCache, out var entreeCache) &&
            DateTimeOffset.UtcNow - entreeCache.DateLectureUtc < DureeFraicheurOffresCarte)
        {
            return entreeCache.Offres.ToList();
        }

        if (!forcerActualisation && tachesOffresCarteEnCours.TryGetValue(cleCache, out var tacheExistante) && !tacheExistante.IsCompleted)
        {
            var resPartage = await tacheExistante;
            return resPartage.ToList();
        }

        var nouvelleTache = ChargerOffresUneCarteServeurInterneAsync(identifiantCarte, cleCache, jetonAnnulation);
        tachesOffresCarteEnCours[cleCache] = nouvelleTache;

        try
        {
            var resultat = await nouvelleTache;
            return resultat.ToList();
        }
        finally
        {
            tachesOffresCarteEnCours.TryRemove(cleCache, out _);
        }
    }

    /// <summary>
    /// Appelle GET /cards/{id}/offers, filtre les offres encore actives (exclut vendues, annulées ou expirées) et met le résultat en cache.
    /// Liée à : Offre, Carte, ServiceAPI.
    /// </summary>
    private async Task<List<Offre>> ChargerOffresUneCarteServeurInterneAsync(
        string identifiantCarte,
        string cleCache,
        CancellationToken jetonAnnulation)
    {
        int generationSession = Volatile.Read(ref compteurSession);
        // Uri.EscapeDataString sécurise l'identifiant de la carte dans le chemin de l'URL
        string url = $"cards/{Uri.EscapeDataString(identifiantCarte)}/offers";
        string json = await EnvoyerEtVerifierServeurAsync(
            () => new HttpRequestMessage(HttpMethod.Get, url),
            jetonAnnulation);

        JToken jeton = AnalyserJetonJsonSansDate(json);
        JArray? tableau = jeton is JArray arr
            ? arr
            : (jeton["items"] as JArray) ?? (jeton["offers"] as JArray) ?? (jeton["data"] as JArray);

        var resultat = new List<Offre>();
        if (tableau != null)
        {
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
        }

        if (resultat.Count > 0)
            EnregistrerActivitePubliqueCarte(identifiantCarte);

        if (Volatile.Read(ref compteurSession) == generationSession)
        {
            cacheOffresParCarte[cleCache] = (resultat, DateTimeOffset.UtcNow);
        }
        return resultat;
    }

    /// <summary>
    /// Convertit un élément JSON d'offre en objet Offre complet en rattachant sa carte, l'utilisateur connecté et les détails éventuels de réservation.
    /// Liée à : Offre, Carte, ServiceAPI.
    /// </summary>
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
        offre.NomAffichageUtilisateurCourant = nomAffichageConnecte;

        // Prise en charge de l'objet imbriqué "reservation" renvoyé par GET /cards/{id}/offers sur l'API G2
        if (element["reservation"] is JObject objRes)
        {
            offre.EstReservee = true;
            if (string.IsNullOrWhiteSpace(offre.IdentifiantReservation))
                offre.IdentifiantReservation = (string?)objRes["id"] ?? (string?)objRes["reservationId"];
            if (string.IsNullOrWhiteSpace(offre.ReservePar))
                offre.ReservePar = (string?)objRes["buyer"] ?? (string?)objRes["reservedBy"] ?? (string?)objRes["username"] ?? (string?)objRes["displayName"];
            if (LireDateIsoUtc((string?)objRes["expiresAt"], out DateTimeOffset expResUtc))
                offre.DateExpiration = expResUtc.UtcDateTime;
        }

        if (LireDateIsoUtc((string?)element["expiresAt"] ?? (string?)element["reservationExpiresAt"], out DateTimeOffset expUtc))
        {
            offre.DateExpiration = expUtc.UtcDateTime;
        }

        // L'API G2 renvoie reservation={id, expiresAt} sans champ buyer : on rapproche par identifiant de réservation ou d'offre confirmé pour ce compte
        if (offre.EstReservee && string.IsNullOrWhiteSpace(offre.ReservePar))
        {
            string cleParRes = !string.IsNullOrWhiteSpace(offre.IdentifiantReservation)
                ? $"{CleCompteCourant}:res:{offre.IdentifiantReservation}"
                : "";
            string cleParOffre = !string.IsNullOrWhiteSpace(offre.Identifiant)
                ? $"{CleCompteCourant}:offre:{offre.Identifiant}"
                : "";

            if ((!string.IsNullOrWhiteSpace(cleParRes) && mesReservationsConfirmeesServeur.TryGetValue(cleParRes, out string? proprietaireRes)) )
            {
                offre.ReservePar = proprietaireRes;
            }
            else if (!string.IsNullOrWhiteSpace(cleParOffre) && mesReservationsConfirmeesServeur.TryGetValue(cleParOffre, out string? proprietaireOffre))
            {
                offre.ReservePar = proprietaireOffre;
            }
        }

        return offre;
    }

    /// <summary>
    /// Met en vente un exemplaire du joueur via POST /offers avec une clé d'idempotence, invalide les caches concernés et retourne l'offre créée.
    /// Liée à : IServiceAPI, Offre, CartePossedee, CreationOffreVueModele, GarageVueModele, MarcheVueModele.
    /// </summary>
    public async Task<Offre> CreerOffreAsync(string identifiantExemplaire, decimal prix)
    {
        if (string.IsNullOrWhiteSpace(identifiantExemplaire))
            throw new ArgumentException("L'identifiant de l'exemplaire ne peut pas être vide.", nameof(identifiantExemplaire));
        if (prix <= 0m)
            throw new ArgumentException("Le prix de vente doit être strictement supérieur à zéro.", nameof(prix));

        await RestaurerAuthentificationAsync();

        // Idempotency-Key unique pour éviter de publier deux fois la même annonce en cas de coupure réseau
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

        // Si la réponse de POST /offers omet cardId, retrouve la carte publique correspondante depuis l'exemplaire du portefeuille avant invalidation
        if (string.IsNullOrWhiteSpace(offre.IdentifiantCarte) &&
            cachePortefeuilleParCompte.TryGetValue(CleCompteCourant, out var entreePf))
        {
            var pos = entreePf.Portefeuille.CartesPossedees.FirstOrDefault(cp =>
                string.Equals(cp.IdentifiantExemplaire, identifiantExemplaire.Trim(), StringComparison.OrdinalIgnoreCase) ||
                string.Equals(cp.Identifiant, identifiantExemplaire.Trim(), StringComparison.OrdinalIgnoreCase));
            if (pos != null && !string.IsNullOrWhiteSpace(pos.IdentifiantCarte))
            {
                offre.IdentifiantCarte = pos.IdentifiantCarte;
                if (offre.Carte == null || string.IsNullOrWhiteSpace(offre.Carte.Marque))
                    offre.Carte = pos.Carte;
            }
        }

        if (!string.IsNullOrWhiteSpace(offre.IdentifiantCarte))
        {
            EnregistrerActivitePubliqueCarte(offre.IdentifiantCarte);
            InvaliderCacheOffres(offre.IdentifiantCarte);
        }
        else
        {
            InvaliderCacheOffres();
        }

        InvaliderCachePortefeuilleCompteCourant();
        InvaliderCacheOrdresEtActivitesCompteCourant();
        PlanifierNotificationMarcheRegroupee();
        return offre;
    }

    /// <summary>
    /// Modifie le prix d'une offre de vente existante via PATCH /offers/{id} puis invalide le cache du marché.
    /// Liée à : IServiceAPI, Offre, MarcheVueModele, FicheCarteVueModele.
    /// </summary>
    public async Task<bool> ModifierOffreAsync(string identifiantOffre, decimal nouveauPrix)
    {
        if (string.IsNullOrWhiteSpace(identifiantOffre))
            throw new ArgumentException("L'identifiant de l'offre est obligatoire.", nameof(identifiantOffre));
        if (nouveauPrix <= 0m)
            throw new ArgumentException("Le nouveau prix doit être strictement supérieur à zéro.", nameof(nouveauPrix));

        await RestaurerAuthentificationAsync();

        string json = JsonConvert.SerializeObject(new { price = Math.Round(nouveauPrix, 2) });
        // Uri.EscapeDataString protège l'identifiant d'offre dans l'URL PATCH
        await EnvoyerEtVerifierServeurAsync(() => new HttpRequestMessage(HttpMethod.Patch, $"offers/{Uri.EscapeDataString(identifiantOffre.Trim())}")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        });

        InvaliderCacheOffres();
        InvaliderCacheOrdresEtActivitesCompteCourant();
        PlanifierNotificationMarcheRegroupee();
        return true;
    }

    /// <summary>
    /// Retire (annule) une offre de vente via DELETE /offers/{id}, libère l'exemplaire côté serveur et invalide les caches offres et portefeuille.
    /// Liée à : IServiceAPI, Offre, MarcheVueModele, FicheCarteVueModele, GarageVueModele.
    /// </summary>
    public async Task<bool> RetirerOffreAsync(string identifiantOffre)
    {
        if (string.IsNullOrWhiteSpace(identifiantOffre))
            throw new ArgumentException("L'identifiant de l'offre est obligatoire.", nameof(identifiantOffre));

        await RestaurerAuthentificationAsync();

        await EnvoyerEtVerifierServeurAsync(() =>
            new HttpRequestMessage(HttpMethod.Delete, $"offers/{Uri.EscapeDataString(identifiantOffre.Trim())}"));

        InvaliderCacheOffres();
        InvaliderCachePortefeuilleCompteCourant();
        InvaliderCacheOrdresEtActivitesCompteCourant();
        PlanifierNotificationMarcheRegroupee();
        return true;
    }

    /// <summary>
    /// Réserve temporairement une offre sur le marché via POST /offers/{id}/reservations avec Idempotency-Key et mémorise la réservation confirmée pour le compte courant.
    /// Liée à : IServiceAPI, Offre, MarcheVueModele, FicheCarteVueModele, ActiviteVueModele.
    /// </summary>
    public async Task<Offre> ReserverOffreAsync(string identifiantOffre, int dureeMinutes = 5)
    {
        if (string.IsNullOrWhiteSpace(identifiantOffre))
            throw new ArgumentException("L'identifiant de l'offre ne peut pas être vide.", nameof(identifiantOffre));

        await RestaurerAuthentificationAsync();

        // Math.Clamp borne la durée de réservation demandée entre 1 et 60 minutes
        int dureeValide = Math.Clamp(dureeMinutes, 1, 60);
        // Idempotency-Key évite de créer deux réservations en double si la requête est rejouée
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
            string? idCarte = (string?)obj["cardId"];
            if (!string.IsNullOrWhiteSpace(idCarte))
                EnregistrerActivitePubliqueCarte(idCarte);
            if (LireDateIsoUtc((string?)obj["expiresAt"], out DateTimeOffset expServeur))
            {
                offreReservee.DateExpiration = expServeur.UtcDateTime;
            }
        }

        // Retrouve l'identifiant de la carte depuis le cache avant invalidation si la réponse POST /reservations omet cardId
        var offreExistante = ObtenirDernieresOffresConnues().FirstOrDefault(o =>
            string.Equals(o.Identifiant, identifiantOffre.Trim(), StringComparison.OrdinalIgnoreCase));
        if (offreExistante != null && !string.IsNullOrWhiteSpace(offreExistante.IdentifiantCarte))
        {
            offreReservee.IdentifiantCarte = offreExistante.IdentifiantCarte;
            offreReservee.Carte = offreExistante.Carte;
            EnregistrerActivitePubliqueCarte(offreExistante.IdentifiantCarte);
        }

        // Mémorise cette réservation confirmée par le serveur pour le compte courant (vidée à la déconnexion)
        if (!string.IsNullOrWhiteSpace(offreReservee.IdentifiantReservation))
            mesReservationsConfirmeesServeur[$"{CleCompteCourant}:res:{offreReservee.IdentifiantReservation}"] = utilisateurConnecte;
        mesReservationsConfirmeesServeur[$"{CleCompteCourant}:offre:{identifiantOffre.Trim()}"] = utilisateurConnecte;

        InvaliderCacheOffres();
        InvaliderCacheOrdresEtActivitesCompteCourant();
        PlanifierNotificationMarcheRegroupee();
        return offreReservee;
    }

    /// <summary>
    /// Annule une réservation en cours via DELETE /reservations/{id}, nettoie son suivi local et invalide le cache des offres.
    /// Liée à : IServiceAPI, Offre, MarcheVueModele, FicheCarteVueModele.
    /// </summary>
    public async Task<bool> AnnulerReservationAsync(string identifiantReservationOuOffre)
    {
        if (string.IsNullOrWhiteSpace(identifiantReservationOuOffre))
            throw new ArgumentException("L'identifiant de la réservation est obligatoire.", nameof(identifiantReservationOuOffre));

        await RestaurerAuthentificationAsync();

        string idPropre = identifiantReservationOuOffre.Trim();
        await EnvoyerEtVerifierServeurAsync(() =>
            new HttpRequestMessage(HttpMethod.Delete, $"reservations/{Uri.EscapeDataString(idPropre)}"));

        mesReservationsConfirmeesServeur.TryRemove($"{CleCompteCourant}:res:{idPropre}", out _);
        mesReservationsConfirmeesServeur.TryRemove($"{CleCompteCourant}:offre:{idPropre}", out _);
        foreach (var cle in mesReservationsConfirmeesServeur.Keys.Where(k => k.StartsWith($"{CleCompteCourant}:", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            var offreLiee = ObtenirDernieresOffresConnues().FirstOrDefault(o =>
                string.Equals(o.IdentifiantReservation, idPropre, StringComparison.OrdinalIgnoreCase));
            if (offreLiee != null && cle.EndsWith($":offre:{offreLiee.Identifiant}", StringComparison.OrdinalIgnoreCase))
            {
                mesReservationsConfirmeesServeur.TryRemove(cle, out _);
            }
        }

        InvaliderCacheOffres();
        InvaliderCacheOrdresEtActivitesCompteCourant();
        PlanifierNotificationMarcheRegroupee();
        return true;
    }

    /// <summary>
    /// Exécute l'achat définitif d'une offre via POST /orders/buy avec Idempotency-Key, vérifie le reçu de transaction serveur et invalide les caches offres et portefeuille.
    /// Liée à : IServiceAPI, RecuTransaction, Offre, MarcheVueModele, FicheCarteVueModele.
    /// </summary>
    public async Task<RecuTransaction> AcheterOffreAsync(string identifiantOffre, string? cleIdempotence = null)
    {
        if (string.IsNullOrWhiteSpace(identifiantOffre))
            throw new ArgumentException("L'identifiant de l'offre ne peut pas être vide.", nameof(identifiantOffre));

        await RestaurerAuthentificationAsync();

        // Idempotency-Key garantit qu'un achat ne peut pas être débité deux fois en cas de nouvelle tentative réseau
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
            // RM005 : ne jamais inventer "completed" si le champ status est absent de la réponse serveur
            string statut = (string?)obj["status"]
                            ?? (string?)obj["transaction"]?["status"]
                            ?? "";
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

        if (recu == null || !recu.EstValideParServeur)
        {
            if (recu != null && recu.EstEnTraitement)
            {
                throw new InvalidOperationException("Résultat inconnu : le serveur a renvoyé un statut non final (pending, processing ou absent). Vérifiez votre historique ou relancez avec la même clé d'idempotence.");
            }
            throw new InvalidOperationException("Le serveur n'a pas renvoyé d'identifiant et de statut final positif pour confirmer cet achat. Vérifiez votre historique avant toute nouvelle tentative.");
        }

        mesReservationsConfirmeesServeur.TryRemove($"{CleCompteCourant}:offre:{identifiantOffre.Trim()}", out _);
        InvaliderCacheOffres();
        InvaliderCachePortefeuilleCompteCourant();
        InvaliderCacheOrdresEtActivitesCompteCourant();
        PlanifierNotificationMarcheRegroupee();
        return recu;
    }

    // Ordres automatiques gérés et déclenchés par le serveur (RM007, RM008, EF040 à EF044) --------------------------------------

    /// <summary>
    /// Récupère la liste des ordres conditionnels (achat ou vente automatique) du joueur via GET /conditional-orders avec cache court (10 s) et déduplication des appels simultanés.
    /// Liée à : IServiceAPI, OrdreConditionnel, Carte, OrdresVueModele, ActiviteVueModele.
    /// </summary>
    public async Task<List<OrdreConditionnel>> RecupererOrdresConditionnelsAsync(CancellationToken jetonAnnulation = default)
    {
        await RestaurerAuthentificationAsync();

        string compte = CleCompteCourant;
        if (cacheOrdresParCompte.TryGetValue(compte, out var entreeCache) &&
            DateTimeOffset.UtcNow - entreeCache.DateLectureUtc < DureeFraicheurOrdres)
        {
            return entreeCache.Ordres.ToList();
        }

        Task<List<OrdreConditionnel>>? tachePartagee;
        lock (verrouTachesEnCours)
        {
            if (tacheOrdresEnCours == null || tacheOrdresEnCours.IsCompleted)
            {
                tacheOrdresEnCours = ChargerOrdresConditionnelsInterneAsync(jetonAnnulation);
            }
            tachePartagee = tacheOrdresEnCours;
        }

        var resultat = await tachePartagee;
        return resultat.ToList();
    }

    /// <summary>
    /// Interroge GET /conditional-orders, enrichit chaque ordre avec la carte du catalogue et met en cache le résultat pour le compte courant.
    /// Liée à : OrdreConditionnel, Carte, ServiceAPI.
    /// </summary>
    private async Task<List<OrdreConditionnel>> ChargerOrdresConditionnelsInterneAsync(CancellationToken jetonAnnulation)
    {
        int generationSession = Volatile.Read(ref compteurSession);
        string compteRequete = CleCompteCourant;

        await AssurerDictionnaireCartesAsync(jetonAnnulation);

        string json = await EnvoyerEtVerifierServeurAsync(
            () => new HttpRequestMessage(HttpMethod.Get, "conditional-orders"),
            jetonAnnulation);

        JToken jeton = AnalyserJetonJsonSansDate(json);
        JArray? tableau = jeton is JArray arr
            ? arr
            : (jeton["items"] as JArray) ?? (jeton["orders"] as JArray) ?? (jeton["data"] as JArray);

        var liste = new List<OrdreConditionnel>();
        if (tableau != null)
        {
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
        }

        var tries = liste
            .OrderByDescending(o => o.DateCreation)
            .ToList();

        if (Volatile.Read(ref compteurSession) == generationSession &&
            string.Equals(CleCompteCourant, compteRequete, StringComparison.OrdinalIgnoreCase))
        {
            cacheOrdresParCompte[compteRequete] = (tries, DateTimeOffset.UtcNow);
        }

        return tries;
    }

    /// <summary>
    /// Crée un ordre automatique d'achat ou de vente côté serveur via POST /conditional-orders avec seuil de prix et date d'expiration UTC.
    /// Liée à : IServiceAPI, OrdreConditionnel, Carte, OrdresVueModele, FicheCarteVueModele.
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
        // CultureInfo.InvariantCulture formate la date d'expiration au format ISO 8601 UTC standard (yyyy-MM-ddTHH:mm:ssZ)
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

        InvaliderCachePortefeuilleCompteCourant();
        InvaliderCacheOrdresEtActivitesCompteCourant();
        PlanifierNotificationMarcheRegroupee();
        return ordreCree;
    }

    /// <summary>
    /// Met à jour le seuil de prix et la date d'expiration d'un ordre conditionnel actif via PATCH /conditional-orders/{id}.
    /// Liée à : IServiceAPI, OrdreConditionnel, OrdresVueModele.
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

        // Formatage ISO 8601 UTC indépendant de la culture locale de l'appareil
        string expirationIso = (nouvelleExpirationUtc ?? DateTime.UtcNow.AddDays(7))
            .ToUniversalTime()
            .ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

        string jsonDemande = JsonConvert.SerializeObject(new
        {
            threshold = Math.Round(nouveauSeuilPrix, 2),
            expiresAt = expirationIso
        });

        try
        {
            await EnvoyerEtVerifierServeurAsync(() =>
                new HttpRequestMessage(HttpMethod.Patch, $"conditional-orders/{Uri.EscapeDataString(identifiantOrdre.Trim())}")
                {
                    Content = new StringContent(jsonDemande, Encoding.UTF8, "application/json")
                });
        }
        finally
        {
            // Invalide même en cas de 409 ORDER_ALREADY_EXECUTED pour que la resynchronisation relise immédiatement l'état exécuté
            InvaliderCacheOrdresEtActivitesCompteCourant();
        }

        PlanifierNotificationMarcheRegroupee();
        return true;
    }

    /// <summary>
    /// Annule un ordre conditionnel via DELETE /conditional-orders/{id} puis invalide le cache du portefeuille.
    /// Liée à : IServiceAPI, OrdreConditionnel, OrdresVueModele.
    /// </summary>
    public async Task<bool> AnnulerOrdreConditionnelAsync(string identifiantOrdre)
    {
        if (string.IsNullOrWhiteSpace(identifiantOrdre))
            throw new ArgumentException("L'identifiant de l'ordre est obligatoire.", nameof(identifiantOrdre));

        await RestaurerAuthentificationAsync();

        try
        {
            await EnvoyerEtVerifierServeurAsync(() =>
                new HttpRequestMessage(HttpMethod.Delete, $"conditional-orders/{Uri.EscapeDataString(identifiantOrdre.Trim())}"));
        }
        finally
        {
            // Invalide aussi sur 409 afin que la resynchronisation de OrdresVueModele obtienne l'état serveur exact (REC10)
            InvaliderCachePortefeuilleCompteCourant();
            InvaliderCacheOrdresEtActivitesCompteCourant();
        }

        PlanifierNotificationMarcheRegroupee();
        return true;
    }

    // Cadeaux, historique de transactions et notifications serveur (RM009, EF060 à EF064) --------------------------------------

    /// <summary>
    /// Transfère gratuitement un exemplaire disponible à un autre membre via POST /gifts avec Idempotency-Key et retourne le reçu de transfert.
    /// Liée à : IServiceAPI, CartePossedee, RecuTransaction, GarageVueModele.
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

        // Idempotency-Key protège le don contre un double envoi en cas de réessai réseau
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

        // RM005 : exige un identifiant et un statut final positif renvoyés par le serveur (aucune valeur inventée localement)
        string idDon = "";
        string statut = "";
        if (!string.IsNullOrWhiteSpace(jsonReponse))
        {
            JObject obj = AnalyserObjetJsonSansDate(jsonReponse);
            idDon = (string?)obj["giftId"] ?? (string?)obj["transactionId"] ?? (string?)obj["id"] ?? "";
            statut = (string?)obj["status"] ?? "";
        }

        var recu = new RecuTransaction(idDon, statut, 0m, exemplaire.Devise, "", cleIdempotence, DateTimeOffset.UtcNow);
        if (!recu.EstValideParServeur)
        {
            if (recu.EstEnTraitement)
                throw new InvalidOperationException("Résultat inconnu : le serveur n'a pas encore renvoyé de statut final pour ce don. Vérifiez votre historique avant de réessayer.");
            throw new InvalidOperationException("Le serveur n'a pas confirmé le transfert de la carte avec un identifiant et un statut final positif.");
        }

        InvaliderCachePortefeuilleCompteCourant();
        InvaliderCacheOrdresEtActivitesCompteCourant();
        PlanifierNotificationMarcheRegroupee();
        return recu;
    }

    /// <summary>
    /// Agrège le journal d'activité complet du joueur (GET /transactions, GET /notifications et opérations en cours) avec cache court (10 s) et déduplication afin d'éviter les rafales lors de la navigation.
    /// Liée à : IServiceAPI, TransactionActivite, OrdreConditionnel, Offre, ActiviteVueModele.
    /// </summary>
    public async Task<List<TransactionActivite>> RecupererActivitesAsync(CancellationToken jetonAnnulation = default)
    {
        await RestaurerAuthentificationAsync();

        string compte = CleCompteCourant;
        if (cacheActivitesParCompte.TryGetValue(compte, out var entreeCache) &&
            DateTimeOffset.UtcNow - entreeCache.DateLectureUtc < DureeFraicheurActivites)
        {
            return entreeCache.Activites.ToList();
        }

        Task<List<TransactionActivite>>? tachePartagee;
        lock (verrouTachesEnCours)
        {
            if (tacheActivitesEnCours == null || tacheActivitesEnCours.IsCompleted)
            {
                tacheActivitesEnCours = ChargerActivitesInterneAsync(jetonAnnulation);
            }
            tachePartagee = tacheActivitesEnCours;
        }

        var resultat = await tachePartagee;
        return resultat.ToList();
    }

    /// <summary>
    /// Exécute les appels REST nécessaires à la construction du journal d'activité et met en cache le résultat pour le compte courant.
    /// Liée à : TransactionActivite, OrdreConditionnel, Offre, ServiceAPI.
    /// </summary>
    private async Task<List<TransactionActivite>> ChargerActivitesInterneAsync(CancellationToken jetonAnnulation)
    {
        int generationSession = Volatile.Read(ref compteurSession);
        string compteRequete = CleCompteCourant;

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
            // Task.WhenAll lance et attend les deux requêtes HTTP en parallèle pour réduire le temps de chargement
            await Task.WhenAll(tacheTransactions, tacheNotifications);
        }
        catch (LimitationDebitApiException)
        {
            throw;
        }
        catch
        {
            // Si /notifications échoue isolément, on conserve /transactions
        }

        string jsonTransactions = await tacheTransactions;
        var entrees = new List<TransactionActivite>();
        // HashSet insensible à la casse pour éviter tout doublon entre transactions, notifications et opérations en cours
        var idsVus = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        ExtraireTransactionsServeur(jsonTransactions, entrees, idsVus);

        if (tacheNotifications != null && tacheNotifications.IsCompletedSuccessfully)
        {
            ExtraireNotificationsServeur(tacheNotifications.Result, entrees, idsVus);
        }

        // Complète le journal avec les opérations serveur en cours (réservations, annonces actives, ordres conditionnels),
        // car GET /transactions de l'API G2 ne journalise que les règlements finalisés
        await CompleterActivitesOperationsEnCoursServeurAsync(entrees, idsVus, jetonAnnulation);

        var resultatTrie = entrees
            .OrderByDescending(e => e.DateOperation)
            .ToList();

        if (Volatile.Read(ref compteurSession) == generationSession &&
            string.Equals(CleCompteCourant, compteRequete, StringComparison.OrdinalIgnoreCase))
        {
            cacheActivitesParCompte[compteRequete] = (resultatTrie, DateTimeOffset.UtcNow);
        }

        return resultatTrie;
    }

    /// <summary>
    /// Ajoute au journal d'activité les opérations encore actives sur le serveur (ordres conditionnels, réservations en cours et annonces en vente) qui n'apparaissent pas encore dans /transactions.
    /// Liée à : TransactionActivite, OrdreConditionnel, Offre, ServiceAPI.
    /// </summary>
    private async Task CompleterActivitesOperationsEnCoursServeurAsync(
        List<TransactionActivite> cible,
        HashSet<string> idsVus,
        CancellationToken jetonAnnulation)
    {
        // 1. Ordres conditionnels serveur (GET /conditional-orders)
        try
        {
            var ordres = await RecupererOrdresConditionnelsAsync(jetonAnnulation);
            foreach (var ordre in ordres)
            {
                if (string.IsNullOrWhiteSpace(ordre.Identifiant) || !idsVus.Add("order:" + ordre.Identifiant))
                    continue;

                string titre = $"{ordre.TypeLibelle} · {ordre.NomCarteAffichee}";
                string description = ordre.SeuilCompletFormate;
                decimal montant = ordre.EstOrdreAchat ? -ordre.SeuilPrix : ordre.SeuilPrix;
                DateTimeOffset dateOrdre = ordre.DateExecution ?? ordre.DateCreation;

                cible.Add(new TransactionActivite(
                    ordre.Identifiant,
                    "ORDRE AUTO",
                    titre,
                    description,
                    montant,
                    ordre.Statut,
                    dateOrdre,
                    utilisateurConnecte,
                    ordre.IdentifiantCarte,
                    ordre.Devise,
                    estNotification: false,
                    estLue: true));
            }
        }
        catch (LimitationDebitApiException)
        {
            throw;
        }
        catch
        {
            // Lecture complémentaire non bloquante si /conditional-orders échoue isolément
        }

        // 2. Réservations confirmées et offres de vente en cours (réutilise le cache 20 s du marché)
        try
        {
            var offresSuivies = await RecupererMesOffresEtReservationsAsync(forcerActualisation: false, jetonAnnulation);
            var toutesOffres = offresSuivies
                .Concat(ObtenirDernieresOffresConnues())
                .GroupBy(o => o.Identifiant, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .ToList();

            foreach (var offre in toutesOffres)
            {
                string nomCarte = offre.Carte != null && !string.IsNullOrWhiteSpace(offre.Carte.Marque)
                    ? offre.Carte.NomComplet
                    : $"Carte #{offre.IdentifiantCarte}";

                if (offre.EstReserveeParMoi)
                {
                    string cleRes = string.IsNullOrWhiteSpace(offre.IdentifiantReservation)
                        ? offre.Identifiant
                        : offre.IdentifiantReservation;

                    if (idsVus.Add("res:" + cleRes))
                    {
                        string vendeur = string.IsNullOrWhiteSpace(offre.Vendeur) ? "" : $"Vendeur : {offre.Vendeur} · ";
                        string description = $"{vendeur}{offre.ExpirationReservationFormatee}";
                        // DateTime.SpecifyKind précise explicitement que la date d'expiration est en UTC avant de la convertir en DateTimeOffset
                        DateTimeOffset dateRes = offre.DateExpiration.HasValue
                            ? new DateTimeOffset(DateTime.SpecifyKind(offre.DateExpiration.Value, DateTimeKind.Utc)).AddMinutes(-5)
                            : (offre.DateCreation ?? DateTimeOffset.UtcNow);
                        if (dateRes > DateTimeOffset.UtcNow)
                            dateRes = DateTimeOffset.UtcNow;

                        cible.Add(new TransactionActivite(
                            cleRes,
                            "RÉSERVATION",
                            $"Réservation en cours · {nomCarte}",
                            description,
                            -offre.Prix,
                            "reserved",
                            dateRes,
                            utilisateurConnecte,
                            offre.IdentifiantCarte,
                            offre.Devise,
                            estNotification: false,
                            estLue: true));
                    }
                }
                else if (offre.EstMonOffre)
                {
                    if (idsVus.Add("offer:" + offre.Identifiant))
                    {
                        string description = offre.EstReserveeActivement
                            ? $"Annonce réservée par un acheteur ({offre.ExpirationReservationFormatee})"
                            : "Annonce active sur la place de marché";

                        cible.Add(new TransactionActivite(
                            offre.Identifiant,
                            "VENTE",
                            $"Offre en vente · {nomCarte}",
                            description,
                            offre.Prix,
                            offre.EstReserveeActivement ? "reserved" : offre.Statut,
                            offre.DateCreation ?? DateTimeOffset.UtcNow,
                            utilisateurConnecte,
                            offre.IdentifiantCarte,
                            offre.Devise,
                            estNotification: false,
                            estLue: true));
                    }
                }
            }
        }
        catch (LimitationDebitApiException)
        {
            throw;
        }
        catch
        {
            // Lecture complémentaire non bloquante si la consultation des offres échoue isolément
        }
    }

    /// <summary>
    /// Analyse la réponse JSON de GET /transactions et ajoute chaque transaction normalisée (catégorie, signe du montant, carte, date) à la liste d'activité.
    /// Liée à : TransactionActivite, Carte, ServiceAPI.
    /// </summary>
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

    /// <summary>
    /// Analyse la réponse JSON de GET /notifications et convertit chaque notification serveur en entrée affichable dans le fil d'activité.
    /// Liée à : TransactionActivite, ServiceAPI.
    /// </summary>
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
    /// Marque une notification serveur comme lue via PATCH /notifications/{id}/read puis demande un rafraîchissement regroupé de l'interface.
    /// Liée à : IServiceAPI, TransactionActivite, ActiviteVueModele.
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

        InvaliderCacheOrdresEtActivitesCompteCourant();
        PlanifierNotificationMarcheRegroupee();
        return true;
    }

    #endregion
}
