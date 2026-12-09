using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AutoMasters.Modeles;
using AutoMasters.Services;
using Microsoft.Maui.Controls;

namespace AutoMasters.VuesModeles;

/// <summary>
/// ViewModel du journal d'activité et des notifications serveur : filtrage par catégorie (dont Boosters),
/// désabonnement propre à la sortie de page et conservation des entrées sur HTTP 429 (EF004, EF062 à EF064, RM011, REC01).
/// </summary>
public partial class ActiviteVueModele : ObservableObject
{
    #region Attributs

    // Service d'accès à l'API REST et aux notifications en temps réel
    private readonly IServiceAPI serviceApi;
    private bool ecouteActive;
    private bool rechargementEnAttente;
    private string dernierCompteAffiche = "";
    private List<TransactionActivite> toutesLesActivites = new();

    // [ObservableProperty] génère la propriété publique et notifie la vue XAML à chaque changement
    // [NotifyPropertyChangedFor] indique de recalculer aussi la propriété dépendante dans l'interface
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AucuneActiviteAffichee))]
    private ObservableCollection<TransactionActivite> activites = new();

    // Filtre actif choisi par l'utilisateur ("TOUT", "ACHAT", "VENTE", "BOOSTER", "NOTIFICATION", etc.)
    [ObservableProperty]
    private string filtreSelectionne = "TOUT";

    // Indique qu'une requête réseau est en cours pour verrouiller les actions concurrentes
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EstDisponible))]
    private bool estOccupe;

    // État du geste Pull-to-Refresh (tirer pour actualiser) sur la liste
    [ObservableProperty]
    private bool estEnActualisation;

    // Message d'information ou d'avertissement affiché en haut de la page
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AUnMessage))]
    private string message = string.Empty;

    [ObservableProperty]
    private int nombreTotalOperations;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LibelleNotificationsNonLues))]
    private int nombreNotificationsNonLues;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VolumeTotalFormate))]
    private decimal volumeTotalEuros;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VolumeTotalFormate))]
    private string deviseVolume = "EUR";

    #endregion

    #region Constructeurs

    /// <summary>
    /// Constructeur par défaut utilisant l'instance unique de ServiceAPI sans déclencher d'appel réseau immédiat.
    /// Lié à : ServiceAPI, ActivitePage.
    /// </summary>
    public ActiviteVueModele() : this(ServiceAPI.Instance, chargerAuDemarrage: false)
    {
    }

    /// <summary>
    /// Initialise le ViewModel d'activité avec le service API injecté (pratique pour les tests unitaires).
    /// Lié à : IServiceAPI, ServiceAPI, ActivitePage.
    /// </summary>
    public ActiviteVueModele(IServiceAPI? serviceApi, bool chargerAuDemarrage = false)
    {
        this.serviceApi = serviceApi ?? ServiceAPI.Instance;
        // Purge immédiate de l'historique privé d'activité dès qu'une déconnexion ou un changement de compte survient
        this.serviceApi.SessionReinitialisee += ReinitialiserAffichagePrive;

        if (chargerAuDemarrage)
        {
            _ = ChargerActivitesAsync();
        }
    }

    #endregion

    #region Getter/Setter

    public bool EstDisponible => !EstOccupe;

    public bool AucuneActiviteAffichee => Activites.Count == 0;

    public bool AUnMessage => !string.IsNullOrWhiteSpace(Message);

    public string VolumeTotalFormate => Carte.FormaterMontant(VolumeTotalEuros, DeviseVolume);

    public string UtilisateurActuel => string.IsNullOrWhiteSpace(serviceApi.UtilisateurConnecte)
        ? "SESSION"
        : serviceApi.UtilisateurConnecte.ToUpperInvariant();

    public string LibelleNotificationsNonLues => NombreNotificationsNonLues > 0
        ? $"{NombreNotificationsNonLues} non lue(s)"
        : "Tout est lu";

    #endregion

    #region Methodes

    // Cycle de vie OnAppearing / OnDisappearing --------------------------------------

    /// <summary>
    /// Active l'écoute des événements serveur lors de l'apparition de la page, purge l'affichage en cas de changement de compte puis charge l'historique.
    /// Liée à : ActivitePage, IServiceAPI, ServiceAPI, TransactionActivite.
    /// </summary>
    public async Task ActiverPageAsync()
    {
        string compteCourant = serviceApi.UtilisateurConnecte ?? "";
        // StringComparison.OrdinalIgnoreCase compare deux chaînes sans tenir compte des majuscules/minuscules ni de la langue système
        if (!string.Equals(dernierCompteAffiche, compteCourant, StringComparison.OrdinalIgnoreCase))
        {
            ReinitialiserAffichagePrive();
            dernierCompteAffiche = compteCourant;
        }

        if (!ecouteActive)
        {
            // Abonnement à l'événement du service pour rafraîchir le journal dès qu'une opération survient
            serviceApi.DonneesMarcheModifiees += SurDonneesServeurModifiees;
            ecouteActive = true;
        }

        await ChargerActivitesAsync();
    }

    /// <summary>
    /// Désabonne le ViewModel des événements du service lorsque l'utilisateur quitte la page afin d'éviter les appels inutiles en arrière-plan.
    /// Liée à : ActivitePage, IServiceAPI, ServiceAPI.
    /// </summary>
    public void DesactiverPage()
    {
        if (ecouteActive)
        {
            // Désabonnement explicite pour éviter les fuites mémoire et les rechargements hors écran
            serviceApi.DonneesMarcheModifiees -= SurDonneesServeurModifiees;
            ecouteActive = false;
        }
    }

    /// <summary>
    /// Remet à zéro la liste d'activités et tous les compteurs affichés (notamment après déconnexion ou changement d'utilisateur).
    /// Liée à : ActivitePage, TransactionActivite.
    /// </summary>
    public void ReinitialiserAffichagePrive()
    {
        dernierCompteAffiche = "";
        toutesLesActivites.Clear();
        Activites = new ObservableCollection<TransactionActivite>();
        NombreTotalOperations = 0;
        NombreNotificationsNonLues = 0;
        VolumeTotalEuros = 0m;
        Message = string.Empty;
        OnPropertyChanged(nameof(UtilisateurActuel));
    }

    /// <summary>
    /// Réagit aux notifications serveur en vidant l'écran si la session a expiré ou en relançant le chargement si aucune limite de débit n'est active.
    /// Liée à : IServiceAPI, ServiceAPI, ActivitePage.
    /// </summary>
    private void SurDonneesServeurModifiees()
    {
        if (!serviceApi.EstAuthentifie)
        {
            ReinitialiserAffichagePrive();
            return;
        }

        if (!serviceApi.EstEnPauseLimitation && !serviceApi.EstEnArrierePlan && serviceApi.EstConnexionEnDirect)
        {
            _ = ChargerActivitesAsync();
        }
    }

    /// <summary>
    /// Charge l'historique chronologique officiel depuis GET /transactions et GET /notifications, calcule les statistiques puis applique le filtre actif (EF062, EF063).
    /// Liée à : ActivitePage, IServiceAPI, ServiceAPI, TransactionActivite, LimitationDebitApiException.
    /// </summary>
    // [RelayCommand] génère automatiquement la commande ChargerActivitesCommand utilisable en binding XAML
    [RelayCommand]
    public async Task ChargerActivitesAsync()
    {
        if (!serviceApi.EstAuthentifie)
        {
            ReinitialiserAffichagePrive();
            EstEnActualisation = false;
            return;
        }

        if (EstOccupe)
        {
            rechargementEnAttente = true;
            EstEnActualisation = false;
            return;
        }

        EstOccupe = true;
        rechargementEnAttente = false;

        try
        {
            dernierCompteAffiche = serviceApi.UtilisateurConnecte ?? "";
            var toutes = await serviceApi.RecupererActivitesAsync();
            toutesLesActivites = toutes;

            NombreTotalOperations = toutes.Count;
            // Requête LINQ : compte uniquement les notifications qui n'ont pas encore été marquées comme lues
            NombreNotificationsNonLues = toutes.Count(a => a.PeutMarquerCommeLue);
            // Requête LINQ : additionne la valeur absolue des transactions validées en excluant les notifications et les statuts annulés/échoués
            VolumeTotalEuros = toutes
                .Where(a => !a.EstNotification &&
                            !string.Equals(a.Statut, "cancelled", StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(a.Statut, "canceled", StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(a.Statut, "expired", StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(a.Statut, "rejected", StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(a.Statut, "failed", StringComparison.OrdinalIgnoreCase))
                .Sum(a => Math.Abs(a.Montant));
            DeviseVolume = toutes.FirstOrDefault()?.Devise ?? "EUR";

            AppliquerFiltreEnMemoire();
            OnPropertyChanged(nameof(UtilisateurActuel));

            if (!serviceApi.EstEnPauseLimitation)
                Message = string.Empty;
        }
        catch (LimitationDebitApiException ex429)
        {
            // Conserve les entrées déjà affichées avec indication de pause temporaire
            Message = $"⏸️ {ex429.Message}";
        }
        catch (Exception ex)
        {
            Message = toutesLesActivites.Count > 0
                ? $"⚠️ Actualisation temporairement suspendue (données précédentes conservées) : {ex.Message}"
                : $"Impossible de charger le journal d'activité : {ex.Message}";
        }
        finally
        {
            EstOccupe = false;
            EstEnActualisation = false;
            if (rechargementEnAttente && !serviceApi.EstEnPauseLimitation)
            {
                rechargementEnAttente = false;
                _ = ChargerActivitesAsync();
            }
        }
    }

    /// <summary>
    /// Filtre localement en mémoire la liste des activités selon la catégorie sélectionnée sans refaire d'appel API.
    /// Liée à : ActivitePage, TransactionActivite.
    /// </summary>
    // === [10a] ACTIVITE : FILTRES DU JOURNAL & DECONNEXION PROPRE (Maxime) ===
    private void AppliquerFiltreEnMemoire()
    {
        // Requête LINQ + StringComparison.OrdinalIgnoreCase : sélectionne tout, uniquement les notifications ou un type précis d'opération
        // Opérateur ternaire "? :" imbriqué : si "TOUT" on garde tout, sinon si "NOTIFICATION" on filtre sur EstNotification, sinon sur TypeOperation
        var filtrees = string.Equals(FiltreSelectionne, "TOUT", StringComparison.OrdinalIgnoreCase)
            ? toutesLesActivites
            : (string.Equals(FiltreSelectionne, "NOTIFICATION", StringComparison.OrdinalIgnoreCase)
                ? toutesLesActivites.Where(a => a.EstNotification).ToList()
                : toutesLesActivites.Where(a => string.Equals(a.TypeOperation, FiltreSelectionne, StringComparison.OrdinalIgnoreCase)).ToList());

        Activites = new ObservableCollection<TransactionActivite>(filtrees);
    }

    /// <summary>
    /// Change la catégorie de filtre active ("TOUT", "ACHAT", "VENTE", "RÉSERVATION", "ORDRE AUTO", "CADEAU", "BOOSTER", "NOTIFICATION" - EF063) et met à jour l'affichage local.
    /// Liée à : ActivitePage, IServiceAPI, TransactionActivite.
    /// </summary>
    // [RelayCommand] lie les boutons de filtres XAML à cette méthode asynchrone
    [RelayCommand]
    public async Task FiltrerParTypeAsync(string? typeOperation)
    {
        FiltreSelectionne = string.IsNullOrWhiteSpace(typeOperation) ? "TOUT" : typeOperation.Trim();
        if (toutesLesActivites.Count > 0)
        {
            AppliquerFiltreEnMemoire();
        }
        else if (!serviceApi.EstEnPauseLimitation)
        {
            await ChargerActivitesAsync();
        }
    }

    /// <summary>
    /// Marque une notification comme lue sur le serveur via PATCH /notifications/{id}/read puis recharge le journal (EF064).
    /// Liée à : ActivitePage, IServiceAPI, ServiceAPI, TransactionActivite, LimitationDebitApiException.
    /// </summary>
    // [RelayCommand] permet de déclencher l'action depuis un bouton de la liste des notifications
    [RelayCommand]
    public async Task MarquerCommeLueAsync(TransactionActivite? entree)
    {
        if (entree == null || !entree.PeutMarquerCommeLue)
            return;

        try
        {
            await serviceApi.MarquerNotificationLueAsync(entree.Identifiant);
            await ChargerActivitesAsync();
        }
        catch (LimitationDebitApiException ex429)
        {
            Message = $"⏸️ {ex429.Message}";
        }
        catch (Exception ex)
        {
            Message = ex.Message;
        }
    }

    /// <summary>
    /// Ferme la session utilisateur, vide les données privées en mémoire puis redirige vers l'écran de connexion (EF004, REC01).
    /// Liée à : ActivitePage, ConnexionPage, IServiceAPI, ServiceAPI.
    /// </summary>
    // [RelayCommand] associe le bouton de déconnexion de la vue à cette méthode
    [RelayCommand]
    public async Task SeDeconnecterAsync()
    {
        DesactiverPage();
        // Ferme SignalR, vide SecureStorage et purge tous les caches privés (ViderSessionEtCachePrive dans ServiceAPI.cs)
        await serviceApi.SeDeconnecterAsync();
        ReinitialiserAffichagePrive();
        // Shell.Current est le gestionnaire de navigation MAUI : "//ConnexionPage" vide l'historique pour bloquer le bouton Retour
        if (Shell.Current != null)
        {
            // Shell.Current.GoToAsync("//...") réinitialise la pile de navigation pour empêcher le retour arrière après déconnexion
            await Shell.Current.GoToAsync("//ConnexionPage");
        }
    }

    #endregion
}
