using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using AutoMasters.Modeles;

namespace AutoMasters.Services;

/// <summary>
/// Contrat du service d'accès à l'API REST officielle (permet l'injection de dépendances et les tests simulés).
/// Liée à : ServiceAPI, MauiProgram et l'ensemble des ViewModels
/// </summary>
public interface IServiceAPI
{
    // Événements déclenchés pour prévenir les écrans lors d'une mise à jour du marché, d'un cours, des boosters ou d'un changement de session
    event Action? DonneesMarcheModifiees;
    event Action<string, PointCotationMarche>? CoursCarteMisAJour;
    event Action? StockBoosterModifie;
    event Action? SessionReinitialisee;

    string? Jeton { get; }
    string UtilisateurConnecte { get; }
    string NomAffichageConnecte { get; }
    bool EstAuthentifie { get; }
    bool EstConnexionEnDirect { get; }
    bool EstEnPauseLimitation { get; }
    bool EstEnArrierePlan { get; }
    bool ADemandeBoosterEnAttente { get; }
    int SecondesRestantesLimitation { get; }
    string? DernierIdentifiantCorrelation { get; }

    /// <summary>
    /// Authentifie l'utilisateur auprès de l'API avec son identifiant et son mot de passe.
    /// Liée à : ReponseConnexion, DemandeConnexion, ConnexionVueModele, ServiceAPI
    /// </summary>
    Task<ReponseConnexion> SeConnecterAsync(string identifiant, string motDePasse);

    /// <summary>
    /// Crée un nouveau compte utilisateur sur le serveur puis récupère les jetons d'accès.
    /// Liée à : ReponseConnexion, ConnexionVueModele, ServiceAPI
    /// </summary>
    Task<ReponseConnexion> InscrireCompteAsync(string identifiant, string nomAffichage, string motDePasse);

    /// <summary>
    /// Tente de restaurer une session déjà enregistrée localement au démarrage de l'application.
    /// Liée à : ServiceAPI, ConnexionVueModele, AppShell
    /// </summary>
    Task<string?> RestaurerAuthentificationAsync();

    /// <summary>
    /// Demande un nouveau jeton d'accès à l'API lorsque le jeton actuel arrive à expiration.
    /// Liée à : ReponseConnexion, ServiceAPI, ServiceTempsReel
    /// </summary>
    Task<bool> RenouvelerJetonAsync();

    /// <summary>
    /// Déconnecte le compte courant, efface les jetons stockés et ferme la connexion temps réel.
    /// Liée à : ServiceAPI, ServiceTempsReel, GarageVueModele
    /// </summary>
    Task SeDeconnecterAsync();

    /// <summary>
    /// Suspend le flux temps réel et les regroupements lorsque l'application passe en arrière-plan sur mobile (ENF010).
    /// Liée à : App, ServiceAPI, ServiceTempsReel
    /// </summary>
    Task SuspendreFluxArrierePlanAsync();

    /// <summary>
    /// Réactive proprement le flux temps réel au retour au premier plan si une session est authentifiée (ENF010).
    /// Liée à : App, ServiceAPI, ServiceTempsReel
    /// </summary>
    Task ReprendreFluxAvantPlanAsync();

    /// <summary>
    /// Récupère la liste des cartes du catalogue avec filtres, recherche et tri optionnels.
    /// Liée à : Carte, CatalogueVueModele, ServiceAPI
    /// </summary>
    // CancellationToken permet d'annuler proprement la requête HTTP si l'utilisateur change de page ou relance une recherche
    Task<List<Carte>> RecupererCatalogueAsync(
        string? recherche = null,
        string? rarete = null,
        string? marque = null,
        string? modele = null,
        string? tri = null,
        CancellationToken jetonAnnulation = default,
        bool forcerActualisation = false);

    /// <summary>
    /// Retourne la dernière copie du catalogue gardée en cache local pour un affichage hors ligne ou instantané.
    /// Liée à : Carte, CatalogueVueModele, ServiceAPI
    /// </summary>
    List<Carte> ObtenirCatalogueCacheHorsLigne();

    /// <summary>
    /// Charge les informations détaillées d'une carte précise depuis son identifiant.
    /// Liée à : Carte, FicheCarteVueModele, ServiceAPI
    /// </summary>
    Task<Carte> RecupererFicheCarteAsync(string identifiant, CancellationToken jetonAnnulation = default);

    /// <summary>
    /// Récupère l'historique des derniers points de cotation d'une carte pour tracer son évolution.
    /// Liée à : Carte, PointCotationMarche, FicheCarteVueModele, ServiceAPI
    /// </summary>
    Task<List<PointCotationMarche>> RecupererHistoriqueCoursAsync(Carte? carte, int nombrePoints = 10, CancellationToken jetonAnnulation = default);

    /// <summary>
    /// Récupère le portefeuille complet du joueur (solde, valorisation et cartes possédées).
    /// Liée à : Portefeuille, GarageVueModele, ServiceAPI
    /// </summary>
    Task<Portefeuille> RecupererPortefeuilleAsync(CancellationToken jetonAnnulation = default);

    /// <summary>
    /// Récupère le portefeuille du joueur en permettant de forcer un appel réseau sans utiliser le cache.
    /// Liée à : Portefeuille, GarageVueModele, MarcheVueModele, ServiceAPI
    /// </summary>
    Task<Portefeuille> RecupererPortefeuilleAsync(bool forcerActualisation, CancellationToken jetonAnnulation = default);

    /// <summary>
    /// Récupère les exemplaires de cartes possédés sous forme d'ObservableCollection pour le binding XAML.
    /// Liée à : CartePossedee, GarageVueModele, CreationOffreVueModele, ServiceAPI
    /// </summary>
    // ObservableCollection notifie automatiquement l'interface graphique à chaque ajout ou suppression d'élément
    Task<ObservableCollection<CartePossedee>> RecupererCartesPossedeesAsync(CancellationToken jetonAnnulation = default);

    /// <summary>
    /// Consulte le nombre de boosters gratuits disponibles et le délai avant la prochaine recharge serveur.
    /// Liée à : StockBooster, GarageVueModele, BoosterVueModele, ServiceAPI
    /// </summary>
    Task<StockBooster> RecupererStockBoostersAsync(bool forcerActualisation = false, CancellationToken jetonAnnulation = default);

    /// <summary>
    /// Fournit une clé d'idempotence stable pour éviter d'ouvrir deux fois le même booster en cas de réessai réseau.
    /// Liée à : Booster, GarageVueModele, BoosterVueModele, ServiceAPI
    /// </summary>
    string ObtenirOuCreerCleOuvertureBooster();

    /// <summary>
    /// Demande au serveur l'ouverture d'un booster de trois cartes et renvoie le reçu officiel.
    /// Liée à : Booster, CarteAttribueeBooster, GarageVueModele, BoosterVueModele, ServiceAPI
    /// </summary>
    Task<Booster> OuvrirBoosterAsync(string? cleIdempotence = null, CancellationToken jetonAnnulation = default);

    /// <summary>
    /// Récupère les offres de vente actives sur le marché, soit globalement soit pour une carte précise.
    /// Liée à : Offre, MarcheVueModele, FicheCarteVueModele, ServiceAPI
    /// </summary>
    Task<List<Offre>> RecupererOffresAsync(string? identifiantCarte = null, CancellationToken jetonAnnulation = default);

    /// <summary>
    /// Récupère en lot les offres actives correspondant à un ensemble d'identifiants de cartes.
    /// Liée à : Offre, MarcheVueModele, ServiceAPI
    /// </summary>
    Task<List<Offre>> RecupererOffresCartesAsync(IEnumerable<string> identifiantsCartes, bool forcerActualisation = false, CancellationToken jetonAnnulation = default);

    /// <summary>
    /// Récupère les offres publiées par l'utilisateur connecté ainsi que ses réservations en cours.
    /// Liée à : Offre, MarcheVueModele, ServiceAPI
    /// </summary>
    Task<List<Offre>> RecupererMesOffresEtReservationsAsync(bool forcerActualisation = false, CancellationToken jetonAnnulation = default);

    /// <summary>
    /// Retourne la dernière liste d'offres conservée en mémoire pour un affichage rapide.
    /// Liée à : Offre, MarcheVueModele, ServiceAPI
    /// </summary>
    List<Offre> ObtenirDernieresOffresConnues();

    /// <summary>
    /// Liste les identifiants des cartes sur lesquelles une activité récente de marché a été observée.
    /// Liée à : MarcheVueModele, ServiceAPI
    /// </summary>
    List<string> ObtenirCartesAvecActiviteMarcheConnue();

    /// <summary>
    /// Liste les identifiants des cartes actuellement présentes dans le cache du portefeuille.
    /// Liée à : GarageVueModele, MarcheVueModele, ServiceAPI
    /// </summary>
    List<string> ObtenirCartesPortefeuilleEnCache();

    /// <summary>
    /// Publie une nouvelle offre de vente sur le marché pour un exemplaire du garage.
    /// Liée à : Offre, CreationOffreVueModele, ServiceAPI
    /// </summary>
    Task<Offre> CreerOffreAsync(string identifiantExemplaire, decimal prix);

    /// <summary>
    /// Met à jour le prix d'une offre de vente déjà publiée par l'utilisateur.
    /// Liée à : Offre, MarcheVueModele, ServiceAPI
    /// </summary>
    Task<bool> ModifierOffreAsync(string identifiantOffre, decimal nouveauPrix);

    /// <summary>
    /// Retire définitivement une offre de vente active publiée par l'utilisateur.
    /// Liée à : Offre, MarcheVueModele, ServiceAPI
    /// </summary>
    Task<bool> RetirerOffreAsync(string identifiantOffre);

    /// <summary>
    /// Pose une réservation temporaire sur une offre du marché pendant une durée donnée en minutes.
    /// Liée à : Offre, MarcheVueModele, FicheCarteVueModele, ServiceAPI
    /// </summary>
    Task<Offre> ReserverOffreAsync(string identifiantOffre, int dureeMinutes = 5);

    /// <summary>
    /// Annule une réservation en cours avant son expiration afin de libérer l'offre.
    /// Liée à : Offre, MarcheVueModele, FicheCarteVueModele, ServiceAPI
    /// </summary>
    Task<bool> AnnulerReservationAsync(string identifiantReservationOuOffre);

    /// <summary>
    /// Valide l'achat définitif d'une offre sur le marché et retourne le reçu officiel du serveur.
    /// Liée à : RecuTransaction, Offre, MarcheVueModele, FicheCarteVueModele, ServiceAPI
    /// </summary>
    Task<RecuTransaction> AcheterOffreAsync(string identifiantOffre, string? cleIdempotence = null);

    /// <summary>
    /// Récupère la liste des ordres conditionnels (achat ou vente automatique) du compte connecté.
    /// Liée à : OrdreConditionnel, OrdresVueModele, ServiceAPI
    /// </summary>
    Task<List<OrdreConditionnel>> RecupererOrdresConditionnelsAsync(CancellationToken jetonAnnulation = default);

    /// <summary>
    /// Enregistre un nouvel ordre conditionnel surveillé par le serveur à partir d'un seuil de prix.
    /// Liée à : OrdreConditionnel, Carte, OrdresVueModele, ServiceAPI
    /// </summary>
    Task<OrdreConditionnel> CreerOrdreConditionnelAsync(
        string typeOrdre,
        Carte carte,
        decimal seuilPrix,
        string? identifiantExemplaire = null,
        int quantite = 1,
        DateTime? dateExpirationUtc = null);

    /// <summary>
    /// Modifie le seuil de déclenchement ou la date d'expiration d'un ordre conditionnel actif.
    /// Liée à : OrdreConditionnel, OrdresVueModele, ServiceAPI
    /// </summary>
    Task<bool> ModifierOrdreConditionnelAsync(string identifiantOrdre, decimal nouveauSeuilPrix, DateTime? nouvelleExpirationUtc = null);

    /// <summary>
    /// Annule un ordre conditionnel encore actif auprès du serveur.
    /// Liée à : OrdreConditionnel, OrdresVueModele, ServiceAPI
    /// </summary>
    Task<bool> AnnulerOrdreConditionnelAsync(string identifiantOrdre);

    /// <summary>
    /// Transfère gratuitement un exemplaire de carte du garage vers un autre joueur.
    /// Liée à : RecuTransaction, CartePossedee, GarageVueModele, ServiceAPI
    /// </summary>
    Task<RecuTransaction> OffrirCarteAsync(CartePossedee exemplaire, string destinataire);

    /// <summary>
    /// Récupère l'historique combiné des transactions et des notifications du compte connecté.
    /// Liée à : TransactionActivite, ActiviteVueModele, ServiceAPI
    /// </summary>
    Task<List<TransactionActivite>> RecupererActivitesAsync(CancellationToken jetonAnnulation = default);

    /// <summary>
    /// Indique au serveur qu'une notification précise a bien été consultée par l'utilisateur.
    /// Liée à : TransactionActivite, ActiviteVueModele, ServiceAPI
    /// </summary>
    Task<bool> MarquerNotificationLueAsync(string identifiantNotification);
}
