using System;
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
/// ViewModel du journal d'activité et des notifications serveur (EF004, EF062 à EF064, RM011, REC01)
/// </summary>
public partial class ActiviteVueModele : ObservableObject
{
    #region Attributs

    private readonly IServiceAPI serviceApi;
    private bool rechargementEnAttente;

    [ObservableProperty]
    private ObservableCollection<TransactionActivite> activites = new();

    [ObservableProperty]
    private string filtreSelectionne = "TOUT";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EstDisponible))]
    private bool estOccupe;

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

    public ActiviteVueModele() : this(ServiceAPI.Instance)
    {
    }

    public ActiviteVueModele(IServiceAPI? serviceApi, bool chargerAuDemarrage = true)
    {
        this.serviceApi = serviceApi ?? ServiceAPI.Instance;
        this.serviceApi.DonneesMarcheModifiees += () => _ = ChargerActivitesAsync();

        if (chargerAuDemarrage)
        {
            _ = ChargerActivitesAsync();
        }
    }

    #endregion

    #region Getter/Setter

    public bool EstDisponible => !EstOccupe;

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

    /// <summary>
    /// Charge l'historique chronologique officiel depuis GET /transactions et GET /notifications (EF062, EF063)
    /// </summary>
    [RelayCommand]
    public async Task ChargerActivitesAsync()
    {
        if (EstOccupe)
        {
            rechargementEnAttente = true;
            return;
        }

        EstOccupe = true;
        rechargementEnAttente = false;
        Message = string.Empty;

        try
        {
            var toutes = await serviceApi.RecupererActivitesAsync();
            NombreTotalOperations = toutes.Count;
            NombreNotificationsNonLues = toutes.Count(a => a.PeutMarquerCommeLue);
            VolumeTotalEuros = toutes.Where(a => !a.EstNotification).Sum(a => Math.Abs(a.Montant));
            DeviseVolume = toutes.FirstOrDefault()?.Devise ?? "EUR";

            var filtrees = string.Equals(FiltreSelectionne, "TOUT", StringComparison.OrdinalIgnoreCase)
                ? toutes
                : (string.Equals(FiltreSelectionne, "NOTIFICATION", StringComparison.OrdinalIgnoreCase)
                    ? toutes.Where(a => a.EstNotification).ToList()
                    : toutes.Where(a => string.Equals(a.TypeOperation, FiltreSelectionne, StringComparison.OrdinalIgnoreCase)).ToList());

            Activites = new ObservableCollection<TransactionActivite>(filtrees);
            OnPropertyChanged(nameof(UtilisateurActuel));
        }
        catch (Exception ex)
        {
            Message = $"Impossible de charger le journal d'activité : {ex.Message}";
        }
        finally
        {
            EstOccupe = false;
            if (rechargementEnAttente)
            {
                rechargementEnAttente = false;
                _ = ChargerActivitesAsync();
            }
        }
    }

    /// <summary>
    /// Filtre par catégorie ("TOUT", "ACHAT", "VENTE", "RÉSERVATION", "ORDRE AUTO", "CADEAU", "NOTIFICATION" - EF063)
    /// </summary>
    [RelayCommand]
    public async Task FiltrerParTypeAsync(string? typeOperation)
    {
        FiltreSelectionne = string.IsNullOrWhiteSpace(typeOperation) ? "TOUT" : typeOperation.Trim();
        await ChargerActivitesAsync();
    }

    /// <summary>
    /// Marque une notification comme lue via PATCH /notifications/{id}/read (EF064)
    /// </summary>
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
        catch (Exception ex)
        {
            Message = ex.Message;
        }
    }

    /// <summary>
    /// Ferme le flux SignalR, supprime les jetons et le cache privé, puis redirige vers la connexion (EF004, REC01)
    /// </summary>
    [RelayCommand]
    public async Task SeDeconnecterAsync()
    {
        await serviceApi.SeDeconnecterAsync();
        Activites.Clear();
        if (Shell.Current != null)
        {
            await Shell.Current.GoToAsync("//ConnexionPage");
        }
    }

    #endregion
}
