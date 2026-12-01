using System;
using System.Threading.Tasks;
using AutoMasters.Modeles;

namespace AutoMasters.Services;

/// <summary>
/// Contrat du client temps réel SignalR connecté au hub /hubs/market du serveur
/// </summary>
public interface IServiceTempsReel
{
    event Action<string, PointCotationMarche>? CoursMisAJour;
    event Action<string>? OffreMiseAJour;
    event Action<string>? ReservationMiseAJour;
    event Action<string>? OrdreExecute;
    event Action<string>? CadeauRecu;
    event Action<bool>? EtatConnexionChange;

    bool EstConnecte { get; }

    Task ConnecterAsync(Func<Task<string?>> fournisseurJeton);
    Task DeconnecterAsync();
}
