using System;
using System.Threading.Tasks;
using AutoMasters.Modeles;

namespace AutoMasters.Services;

/// <summary>
/// Contrat du client temps réel SignalR connecté au hub /hubs/market du serveur.
/// Liée à : ServiceTempsReel, ServiceAPI, MauiProgram
/// </summary>
public interface IServiceTempsReel
{
    // Événements relayés vers ServiceAPI et les ViewModels dès que le serveur pousse une mise à jour en direct
    event Action<string, PointCotationMarche>? CoursMisAJour;
    event Action<string>? OffreMiseAJour;
    event Action<string>? ReservationMiseAJour;
    event Action<string>? OrdreExecute;
    event Action<string>? CadeauRecu;
    event Action<string>? BoosterOuvert;
    event Action<bool>? EtatConnexionChange;

    bool EstConnecte { get; }

    /// <summary>
    /// Ouvre la connexion temps réel vers le hub SignalR en utilisant un fournisseur asynchrone de jeton JWT.
    /// Liée à : ServiceTempsReel, ServiceAPI
    /// </summary>
    Task ConnecterAsync(Func<Task<string?>> fournisseurJeton);

    /// <summary>
    /// Ferme proprement la connexion SignalR et libère les ressources réseau associées.
    /// Liée à : ServiceTempsReel, ServiceAPI
    /// </summary>
    Task DeconnecterAsync();
}
