using System;
using System.Globalization;
using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR.Client;
using Newtonsoft.Json.Linq;
using AutoMasters.Modeles;

namespace AutoMasters.Services;

/// <summary>
/// Client temps réel SignalR connecté à https://api-cartes-g2.fldsio.com/hubs/market.
/// Reçoit les événements officiels du serveur (quote.updated, offer.updated, reservation.updated, order.executed, gift.received, booster.opened)
/// et gère la reconnexion progressive sans bloquer l'interface.
/// </summary>
public class ServiceTempsReel : IServiceTempsReel
{
    #region Attributs

    private readonly string urlHub;
    private HubConnection? connexionHub;
    private bool estConnecte;

    #endregion

    #region Constructeurs

    /// <summary>
    /// Prépare l'adresse complète du hub SignalR à partir de l'URL de base du serveur API.
    /// Liée à : ServiceAPI, IServiceTempsReel
    /// </summary>
    public ServiceTempsReel(string urlBase = "https://api-cartes-g2.fldsio.com/")
    {
        string racine = string.IsNullOrWhiteSpace(urlBase) ? "https://api-cartes-g2.fldsio.com/" : urlBase.TrimEnd('/') + "/";
        urlHub = racine + "hubs/market";
    }

    #endregion

    #region Getter/Setter

    public event Action<string, PointCotationMarche>? CoursMisAJour;
    public event Action<string>? OffreMiseAJour;
    public event Action<string>? ReservationMiseAJour;
    public event Action<string>? OrdreExecute;
    public event Action<string>? CadeauRecu;
    public event Action<string>? BoosterOuvert;
    public event Action<bool>? EtatConnexionChange;

    public bool EstConnecte => estConnecte;

    #endregion

    #region Methodes

    /// <summary>
    /// Établit la connexion authentifiée au hub SignalR /hubs/market avec reconnexion progressive automatique.
    /// Liée à : ServiceAPI, IServiceTempsReel, PointCotationMarche
    /// </summary>
    public async Task ConnecterAsync(Func<Task<string?>> fournisseurJeton)
    {
        try
        {
            if (connexionHub != null)
            {
                if (connexionHub.State == HubConnectionState.Connected || connexionHub.State == HubConnectionState.Connecting)
                    return;

                await DeconnecterAsync();
            }

            // HubConnectionBuilder construit le client SignalR ; AccessTokenProvider fournit le jeton JWT à chaque connexion
            // WithAutomaticReconnect programme des tentatives de reconnexion espacées via des durées TimeSpan (0s, 2s, 5s, 10s, 30s)
            connexionHub = new HubConnectionBuilder()
                .WithUrl(urlHub, options =>
                {
                    options.AccessTokenProvider = fournisseurJeton;
                })
                .WithAutomaticReconnect(new[]
                {
                    TimeSpan.Zero,
                    TimeSpan.FromSeconds(2),
                    TimeSpan.FromSeconds(5),
                    TimeSpan.FromSeconds(10),
                    TimeSpan.FromSeconds(30)
                })
                .Build();

            EnregistrerAbonnementsEvenements(connexionHub);

            // Suivi du cycle de vie SignalR pour informer l'interface si le flux temps réel coupe ou revient
            connexionHub.Reconnecting += _ =>
            {
                MettreAJourEtatConnexion(false);
                return Task.CompletedTask;
            };

            connexionHub.Reconnected += _ =>
            {
                MettreAJourEtatConnexion(true);
                return Task.CompletedTask;
            };

            connexionHub.Closed += _ =>
            {
                MettreAJourEtatConnexion(false);
                return Task.CompletedTask;
            };

            await connexionHub.StartAsync();
            MettreAJourEtatConnexion(connexionHub.State == HubConnectionState.Connected);
        }
        catch
        {
            // En cas d'indisponibilité du hub, l'application signale l'interruption temps réel sans planter (ENF005 / REC04)
            MettreAJourEtatConnexion(false);
        }
    }

    /// <summary>
    /// Ferme proprement la connexion temps réel lors de la déconnexion du compte (EF004 / ENF010).
    /// Liée à : ServiceAPI, IServiceTempsReel
    /// </summary>
    public async Task DeconnecterAsync()
    {
        if (connexionHub == null)
        {
            MettreAJourEtatConnexion(false);
            return;
        }

        try
        {
            await connexionHub.StopAsync();
            await connexionHub.DisposeAsync();
        }
        catch
        {
            // Nettoyage silencieux de la connexion
        }
        finally
        {
            connexionHub = null;
            MettreAJourEtatConnexion(false);
        }
    }

    // === [5a] TEMPS REEL SIGNALR : ECOUTE DES 6 EVENEMENTS SERVEUR /hubs/market (Maxime) ===
    // Abonnement aux événements officiels du hub /hubs/market --------------------------------------

    /// <summary>
    /// Associe chaque nom d'événement envoyé par le serveur SignalR à sa méthode de traitement locale.
    /// Liée à : PointCotationMarche, ServiceAPI
    /// </summary>
    private void EnregistrerAbonnementsEvenements(HubConnection hub)
    {
        // "charge => ..." est une fonction courte (lambda) exécutée automatiquement dès que le serveur pousse un message
        // hub.On<object> écoute un message SignalR en acceptant une charge JSON générique (deux variantes de casse supportées)
        // 1. quote.updated : cardId, price, change, currency, timestamp, version
        hub.On<object>("quote.updated", charge => TraiterEvenementCours(charge));
        hub.On<object>("QuoteUpdated", charge => TraiterEvenementCours(charge));

        // 2. offer.updated : offerId, cardId, status, price, version
        hub.On<object>("offer.updated", charge => TraiterEvenementSimple(charge, "cardId", "offerId", OffreMiseAJour));
        hub.On<object>("OfferUpdated", charge => TraiterEvenementSimple(charge, "cardId", "offerId", OffreMiseAJour));

        // 3. reservation.updated : reservationId, status, expiresAt
        hub.On<object>("reservation.updated", charge => TraiterEvenementSimple(charge, "cardId", "reservationId", ReservationMiseAJour));
        hub.On<object>("ReservationUpdated", charge => TraiterEvenementSimple(charge, "cardId", "reservationId", ReservationMiseAJour));

        // 4. order.executed : orderId, transactionId, status, executedAt
        hub.On<object>("order.executed", charge => TraiterEvenementSimple(charge, "orderId", "transactionId", OrdreExecute));
        hub.On<object>("OrderExecuted", charge => TraiterEvenementSimple(charge, "orderId", "transactionId", OrdreExecute));

        // 5. gift.received : giftId, cardId, sender, receivedAt
        hub.On<object>("gift.received", charge => TraiterEvenementSimple(charge, "giftId", "cardId", CadeauRecu));
        hub.On<object>("GiftReceived", charge => TraiterEvenementSimple(charge, "giftId", "cardId", CadeauRecu));

        // 6. booster.opened : événement privé d'une autre session du même compte
        hub.On<object>("booster.opened", charge => TraiterEvenementSimple(charge, "transactionId", "id", BoosterOuvert));
        hub.On<object>("BoosterOpened", charge => TraiterEvenementSimple(charge, "transactionId", "id", BoosterOuvert));
    }

    /// <summary>
    /// Décode un message JSON de mise à jour de cotation puis diffuse un nouveau PointCotationMarche aux abonnés.
    /// Liée à : Carte, PointCotationMarche, ServiceAPI
    /// </summary>
    private void TraiterEvenementCours(object? charge)
    {
        try
        {
            if (charge == null)
                return;

            // JsonTextReader configuré avec FloatParseHandling.Decimal évite les erreurs d'arrondi des nombres à virgule flottante
            using var lecteurTexte = new System.IO.StringReader(charge.ToString() ?? "{}");
            using var lecteurJson = new Newtonsoft.Json.JsonTextReader(lecteurTexte)
            {
                DateParseHandling = Newtonsoft.Json.DateParseHandling.None,
                FloatParseHandling = Newtonsoft.Json.FloatParseHandling.Decimal
            };
            // JObject représente un objet JSON dynamique permettant d'accéder aux champs par leur nom
            JObject objet = JObject.Load(lecteurJson);
            string? idCarte = (string?)objet["cardId"] ?? (string?)objet["id"];
            if (string.IsNullOrWhiteSpace(idCarte))
                return;

            decimal prix = Carte.EssayerLireDecimalJson(objet["price"], out decimal p) ? p : 0m;
            decimal variation = Carte.EssayerLireDecimalJson(objet["change"], out decimal v) ? v : 0m;
            string devise = (string?)objet["currency"] ?? "EUR";
            // DateTimeOffset.UtcNow conserve une date universelle précise avec fuseau horaire au format ISO 8601 ("o")
            string horodatage = (string?)objet["timestamp"] ?? DateTimeOffset.UtcNow.ToString("o");
            // CultureInfo.InvariantCulture garantit une lecture fiable des nombres indépendamment de la langue du téléphone
            long version = objet["version"] != null
                ? long.Parse(objet["version"]!.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture)
                : 0L;

            if (prix > 0m)
            {
                var point = new PointCotationMarche(prix, variation, horodatage, 54, devise, version)
                {
                    IdentifiantCarte = idCarte
                };
                CoursMisAJour?.Invoke(idCarte, point);
            }
        }
        catch
        {
            // Ignore un message mal formé sans interrompre le flux
        }
    }

    /// <summary>
    /// Extrait un identifiant depuis une charge JSON SignalR puis déclenche l'événement C# correspondant.
    /// Liée à : ServiceAPI
    /// </summary>
    private static void TraiterEvenementSimple(object? charge, string clePrincipale, string cleSecondaire, Action<string>? gestionnaire)
    {
        try
        {
            if (charge == null || gestionnaire == null)
                return;

            // JObject.Parse convertit le texte JSON reçu en dictionnaire d'éléments interrogeable par clé
            JObject objet = JObject.Parse(charge.ToString() ?? "{}");
            string identifiant = (string?)objet[clePrincipale] ?? (string?)objet[cleSecondaire] ?? "";
            gestionnaire.Invoke(identifiant);
        }
        catch
        {
            gestionnaire?.Invoke("");
        }
    }

    /// <summary>
    /// Mémorise le nouvel état de connexion temps réel et prévient les abonnés via EtatConnexionChange.
    /// Liée à : ServiceAPI, IServiceTempsReel
    /// </summary>
    private void MettreAJourEtatConnexion(bool nouvelEtat)
    {
        estConnecte = nouvelEtat;
        EtatConnexionChange?.Invoke(nouvelEtat);
    }

    // Méthodes d'aide pour les tests déterministes du flux temps réel (§14.1) --------------------------------------

    /// <summary>
    /// Simule la réception d'une nouvelle cotation en direct pour vérifier la réaction de l'application en test.
    /// Liée à : PointCotationMarche, ServiceAPI
    /// </summary>
    public void SimulerEvenementCours(string identifiantCarte, PointCotationMarche point)
    {
        MettreAJourEtatConnexion(true);
        CoursMisAJour?.Invoke(identifiantCarte, point);
    }

    /// <summary>
    /// Simule une coupure ou une reprise de la connexion temps réel lors des tests automatisés.
    /// Liée à : ServiceAPI, IServiceTempsReel
    /// </summary>
    public void SimulerChangementEtatConnexion(bool connecte)
    {
        MettreAJourEtatConnexion(connecte);
    }

    /// <summary>
    /// Simule un événement serveur indiquant qu'une offre du marché vient d'être modifiée.
    /// Liée à : ServiceAPI, MarcheVueModele
    /// </summary>
    public void SimulerOffreMiseAJour(string identifiantCarte)
    {
        OffreMiseAJour?.Invoke(identifiantCarte);
    }

    /// <summary>
    /// Simule l'exécution automatique d'un ordre conditionnel côté serveur pour les tests.
    /// Liée à : ServiceAPI, OrdresVueModele
    /// </summary>
    public void SimulerOrdreExecute(string identifiantOrdre)
    {
        OrdreExecute?.Invoke(identifiantOrdre);
    }

    /// <summary>
    /// Simule l'ouverture d'un booster depuis une autre session afin de tester la synchronisation du stock.
    /// Liée à : ServiceAPI, GarageVueModele
    /// </summary>
    public void SimulerBoosterOuvert(string identifiantTransaction = "")
    {
        BoosterOuvert?.Invoke(identifiantTransaction);
    }

    #endregion
}
