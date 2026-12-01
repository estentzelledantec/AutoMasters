using System;
using System.Globalization;
using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR.Client;
using Newtonsoft.Json.Linq;
using AutoMasters.Modeles;

namespace AutoMasters.Services;

/// <summary>
/// Client temps réel SignalR connecté à https://api-cartes-g2.fldsio.com/hubs/market.
/// Reçoit les événements officiels du serveur (quote.updated, offer.updated, reservation.updated, order.executed, gift.received)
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
    public event Action<bool>? EtatConnexionChange;

    public bool EstConnecte => estConnecte;

    #endregion

    #region Methodes

    /// <summary>
    /// Établit la connexion authentifiée au hub SignalR /hubs/market avec reconnexion progressive automatique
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

            // Délais de reconnexion progressifs (0s, 2s, 5s, 10s, 30s) conformément à la section 7.2 du cahier des charges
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

            connexionHub.Reconnecting += erreur =>
            {
                MettreAJourEtatConnexion(false);
                return Task.CompletedTask;
            };

            connexionHub.Reconnected += idConnexion =>
            {
                MettreAJourEtatConnexion(true);
                return Task.CompletedTask;
            };

            connexionHub.Closed += erreur =>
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
    /// Ferme proprement la connexion temps réel lors de la déconnexion du compte (EF004 / ENF010)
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

    // Abonnement aux 5 événements officiels de l'Annexe A --------------------------------------

    private void EnregistrerAbonnementsEvenements(HubConnection hub)
    {
        // 1. quote.updated : cardId, price, change, currency, timestamp, version
        hub.On<object>("quote.updated", charge => TraiterEvenementCours(charge));
        hub.On<object>("QuoteUpdated", charge => TraiterEvenementCours(charge));

        // 2. offer.updated : offerId, cardId, status, price, version
        hub.On<object>("offer.updated", charge => TraiterEvenementSimple(charge, "cardId", "offerId", OffreMiseAJour));
        hub.On<object>("OfferUpdated", charge => TraiterEvenementSimple(charge, "cardId", "offerId", OffreMiseAJour));

        // 3. reservation.updated : reservationId, status, expiresAt
        hub.On<object>("reservation.updated", charge => TraiterEvenementSimple(charge, "reservationId", "offerId", ReservationMiseAJour));
        hub.On<object>("ReservationUpdated", charge => TraiterEvenementSimple(charge, "reservationId", "offerId", ReservationMiseAJour));

        // 4. order.executed : orderId, transactionId, status, executedAt
        hub.On<object>("order.executed", charge => TraiterEvenementSimple(charge, "orderId", "transactionId", OrdreExecute));
        hub.On<object>("OrderExecuted", charge => TraiterEvenementSimple(charge, "orderId", "transactionId", OrdreExecute));

        // 5. gift.received : giftId, cardId, sender, receivedAt
        hub.On<object>("gift.received", charge => TraiterEvenementSimple(charge, "giftId", "cardId", CadeauRecu));
        hub.On<object>("GiftReceived", charge => TraiterEvenementSimple(charge, "giftId", "cardId", CadeauRecu));
    }

    private void TraiterEvenementCours(object? charge)
    {
        try
        {
            if (charge == null)
                return;

            using var lecteurTexte = new System.IO.StringReader(charge.ToString() ?? "{}");
            using var lecteurJson = new Newtonsoft.Json.JsonTextReader(lecteurTexte)
            {
                DateParseHandling = Newtonsoft.Json.DateParseHandling.None,
                FloatParseHandling = Newtonsoft.Json.FloatParseHandling.Decimal
            };
            JObject objet = JObject.Load(lecteurJson);
            string? idCarte = (string?)objet["cardId"] ?? (string?)objet["id"];
            if (string.IsNullOrWhiteSpace(idCarte))
                return;

            decimal prix = Carte.EssayerLireDecimalJson(objet["price"], out decimal p) ? p : 0m;
            decimal variation = Carte.EssayerLireDecimalJson(objet["change"], out decimal v) ? v : 0m;
            string devise = (string?)objet["currency"] ?? "EUR";
            string horodatage = (string?)objet["timestamp"] ?? DateTimeOffset.UtcNow.ToString("o");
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

    private static void TraiterEvenementSimple(object? charge, string clePrincipale, string cleSecondaire, Action<string>? gestionnaire)
    {
        try
        {
            if (charge == null || gestionnaire == null)
                return;

            JObject objet = JObject.Parse(charge.ToString() ?? "{}");
            string identifiant = (string?)objet[clePrincipale] ?? (string?)objet[cleSecondaire] ?? "";
            gestionnaire.Invoke(identifiant);
        }
        catch
        {
            gestionnaire?.Invoke("");
        }
    }

    private void MettreAJourEtatConnexion(bool nouvelEtat)
    {
        estConnecte = nouvelEtat;
        EtatConnexionChange?.Invoke(nouvelEtat);
    }

    // Méthodes d'aide pour les tests déterministes du flux temps réel (§14.1) --------------------------------------

    public void SimulerEvenementCours(string identifiantCarte, PointCotationMarche point)
    {
        MettreAJourEtatConnexion(true);
        CoursMisAJour?.Invoke(identifiantCarte, point);
    }

    public void SimulerChangementEtatConnexion(bool connecte)
    {
        MettreAJourEtatConnexion(connecte);
    }

    public void SimulerOrdreExecute(string identifiantOrdre)
    {
        OrdreExecute?.Invoke(identifiantOrdre);
    }

    #endregion
}
