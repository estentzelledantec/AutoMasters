using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using AutoMasters.Modeles;

namespace AutoMasters.Services;

/// <summary>
/// Contrat du service d'accès à l'API REST officielle (permet l'injection de dépendances et les tests simulés)
/// </summary>
public interface IServiceAPI
{
    event Action? DonneesMarcheModifiees;
    event Action<string, PointCotationMarche>? CoursCarteMisAJour;

    string? Jeton { get; }
    string UtilisateurConnecte { get; }
    bool EstAuthentifie { get; }
    bool EstConnexionEnDirect { get; }
    string? DernierIdentifiantCorrelation { get; }

    Task<ReponseConnexion> SeConnecterAsync(string identifiant, string motDePasse);
    Task<string?> RestaurerAuthentificationAsync();
    Task<bool> RenouvelerJetonAsync();
    Task SeDeconnecterAsync();

    Task<List<Carte>> RecupererCatalogueAsync(
        string? recherche = null,
        string? rarete = null,
        string? marque = null,
        string? modele = null,
        string? tri = null,
        CancellationToken jetonAnnulation = default);
    List<Carte> ObtenirCatalogueCacheHorsLigne();

    Task<Carte> RecupererFicheCarteAsync(string identifiant, CancellationToken jetonAnnulation = default);
    Task<List<PointCotationMarche>> RecupererHistoriqueCoursAsync(Carte? carte, int nombrePoints = 10, CancellationToken jetonAnnulation = default);

    Task<Portefeuille> RecupererPortefeuilleAsync(CancellationToken jetonAnnulation = default);
    Task<ObservableCollection<CartePossedee>> RecupererCartesPossedeesAsync(CancellationToken jetonAnnulation = default);

    Task<List<Offre>> RecupererOffresAsync(string? identifiantCarte = null, CancellationToken jetonAnnulation = default);
    Task<Offre> CreerOffreAsync(string identifiantExemplaire, decimal prix);
    Task<bool> ModifierOffreAsync(string identifiantOffre, decimal nouveauPrix);
    Task<bool> RetirerOffreAsync(string identifiantOffre);
    Task<Offre> ReserverOffreAsync(string identifiantOffre, int dureeMinutes = 5);
    Task<bool> AnnulerReservationAsync(string identifiantReservationOuOffre);
    Task<RecuTransaction> AcheterOffreAsync(string identifiantOffre, string? cleIdempotence = null);

    Task<List<OrdreConditionnel>> RecupererOrdresConditionnelsAsync(CancellationToken jetonAnnulation = default);
    Task<OrdreConditionnel> CreerOrdreConditionnelAsync(
        string typeOrdre,
        Carte carte,
        decimal seuilPrix,
        string? identifiantExemplaire = null,
        int quantite = 1,
        DateTime? dateExpirationUtc = null);
    Task<bool> ModifierOrdreConditionnelAsync(string identifiantOrdre, decimal nouveauSeuilPrix, DateTime? nouvelleExpirationUtc = null);
    Task<bool> AnnulerOrdreConditionnelAsync(string identifiantOrdre);

    Task<RecuTransaction> OffrirCarteAsync(CartePossedee exemplaire, string destinataire);
    Task<List<TransactionActivite>> RecupererActivitesAsync(CancellationToken jetonAnnulation = default);
    Task<bool> MarquerNotificationLueAsync(string identifiantNotification);
}
