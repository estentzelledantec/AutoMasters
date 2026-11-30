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
/// ViewModel pour la page d'historique des activités (achats, ventes, boosters, cadeaux)
/// </summary>
public partial class ActiviteVueModele : ObservableObject
{
    #region Attributs

    private readonly ServiceAPI serviceApi;
    private bool rechargementEnAttente;

    [ObservableProperty]
    private ObservableCollection<TransactionActivite> activites = new();

    [ObservableProperty]
    private string filtreSelectionne = "TOUT";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EstDisponible))]
    private bool estOccupe;

    [ObservableProperty]
    private string message = string.Empty;

    [ObservableProperty]
    private int nombreTotalOperations;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(VolumeTotalFormate))]
    [NotifyPropertyChangedFor(nameof(VolumeTotalJetonsFormate))]
    private decimal volumeTotalEuros;

    #endregion

    #region Constructeurs

    /// <summary>
    /// Constructeur par défaut utilisant l'instance unique ServiceAPI.Instance.
    /// </summary>
    public ActiviteVueModele() : this(ServiceAPI.Instance)
    {
    }

    /// <summary>
    /// Constructeur permettant de passer le service API en paramètre.
    /// </summary>
    public ActiviteVueModele(ServiceAPI? serviceApi)
    {
        this.serviceApi = serviceApi ?? ServiceAPI.Instance;
        this.serviceApi.DonneesMarcheModifiees += () => _ = ChargerActivitesAsync();
        _ = ChargerActivitesAsync();
    }

    #endregion

    #region Getter/Setter

    public bool EstDisponible => !EstOccupe;

    public string VolumeTotalFormate => $"{VolumeTotalEuros:N0} €";

    public string VolumeTotalJetonsFormate => Carte.FormaterMontantJetons(Math.Round(VolumeTotalEuros / Carte.TauxConversionJeton, 2));

    public string UtilisateurActuel => serviceApi.UtilisateurConnecte.ToUpperInvariant();

    #endregion

    #region Methodes

    /// <summary>
    /// Charge et filtre le journal d'activité depuis ServiceAPI.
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
            VolumeTotalEuros = toutes.Sum(a => a.Montant);

            var filtrees = string.Equals(FiltreSelectionne, "TOUT", StringComparison.OrdinalIgnoreCase)
                ? toutes
                : toutes.Where(a => string.Equals(a.TypeOperation, FiltreSelectionne, StringComparison.OrdinalIgnoreCase)).ToList();

            Activites = new ObservableCollection<TransactionActivite>(filtrees);
            OnPropertyChanged(nameof(UtilisateurActuel));
        }
        catch (Exception ex)
        {
            Message = $"Erreur lors du chargement de l'activité : {ex.Message}";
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
    /// Filtre l'historique par type d'opération ("TOUT", "BOOSTER", "ACHAT", "MISE EN VENTE", "RÉSERVATION").
    /// </summary>
    [RelayCommand]
    public async Task FiltrerParTypeAsync(string? typeOperation)
    {
        FiltreSelectionne = string.IsNullOrWhiteSpace(typeOperation) ? "TOUT" : typeOperation.Trim();
        await ChargerActivitesAsync();
    }

    /// <summary>
    /// Déconnecte l'utilisateur et renvoie vers la page de connexion.
    /// </summary>
    [RelayCommand]
    public async Task SeDeconnecterAsync()
    {
        await serviceApi.SeDeconnecterAsync();
        if (Shell.Current != null)
        {
            await Shell.Current.GoToAsync("//ConnexionPage");
        }
    }

    #endregion
}
