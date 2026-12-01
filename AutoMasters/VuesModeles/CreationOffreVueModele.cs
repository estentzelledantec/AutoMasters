using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AutoMasters.Modeles;
using AutoMasters.Services;
using Microsoft.Maui.Controls;

namespace AutoMasters.VuesModeles;

/// <summary>
/// ViewModel permettant de publier une offre de vente officielle sur le marché via POST /offers (EF031, RM003, RM005)
/// </summary>
[QueryProperty(nameof(ExemplairePreselectionne), "exemplaire")]
public partial class CreationOffreVueModele : ObservableObject
{
    #region Attributs

    private readonly IServiceAPI serviceApi;

    [ObservableProperty]
    private ObservableCollection<CartePossedee> cartesPossedees = new ObservableCollection<CartePossedee>();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CoursConseilleFormate))]
    private CartePossedee? carteSelectionnee;

    [ObservableProperty]
    private CartePossedee? exemplairePreselectionne;

    [ObservableProperty]
    private string prixSaisi = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AUnMessageErreur))]
    private string messageErreur = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ADesCartes))]
    private bool garageEstVide;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EstDisponible))]
    private bool estOccupe;

    #endregion

    #region Constructeurs

    public CreationOffreVueModele() : this(ServiceAPI.Instance)
    {
    }

    public CreationOffreVueModele(IServiceAPI? serviceApi, bool chargerAuDemarrage = true)
    {
        this.serviceApi = serviceApi ?? ServiceAPI.Instance;
        if (chargerAuDemarrage)
        {
            _ = ChargerVehiculesGarageAsync();
        }
    }

    #endregion

    #region Getter/Setter

    public bool EstDisponible => !EstOccupe;

    public bool ADesCartes => !GarageEstVide;

    public bool AUnMessageErreur => !string.IsNullOrWhiteSpace(MessageErreur);

    public string CoursConseilleFormate => CarteSelectionnee?.Carte != null
        ? $"Cours officiel actuel : {CarteSelectionnee.Carte.PrixReelFormate} (cliquez sur 'Appliquer le cours' ou saisissez votre prix libre en {CarteSelectionnee.Devise})."
        : "Sélectionnez un exemplaire libre de votre portefeuille pour afficher son cours officiel.";

    #endregion

    #region Methodes

    partial void OnExemplairePreselectionneChanged(CartePossedee? value)
    {
        if (value != null)
        {
            SelectionnerParIdentifiant(value.IdentifiantExemplaire ?? value.Identifiant);
        }
    }

    /// <summary>
    /// Sélectionne un exemplaire possédé dans la liste et pré-remplit le prix avec le cours officiel si le champ est vide
    /// </summary>
    [RelayCommand]
    public void SelectionnerCarte(CartePossedee? carte)
    {
        if (carte == null)
            return;

        foreach (var element in CartesPossedees)
        {
            element.EstSelectionnee = ReferenceEquals(element, carte);
        }

        CartesPossedees = new ObservableCollection<CartePossedee>(CartesPossedees);
        CarteSelectionnee = carte;

        if (string.IsNullOrWhiteSpace(PrixSaisi) && carte.Carte != null && carte.Carte.PrixOfficiel > 0m)
        {
            PrixSaisi = Math.Round(carte.Carte.PrixOfficiel, 2).ToString("0.##", CultureInfo.InvariantCulture);
        }

        MessageErreur = "";
    }

    /// <summary>
    /// Remplit le champ de prix avec la cotation officielle actuelle du serveur
    /// </summary>
    [RelayCommand]
    public void AppliquerCoursOfficiel()
    {
        if (CarteSelectionnee?.Carte != null && CarteSelectionnee.Carte.PrixOfficiel > 0m)
        {
            PrixSaisi = Math.Round(CarteSelectionnee.Carte.PrixOfficiel, 2).ToString("0.##", CultureInfo.InvariantCulture);
        }
    }

    private void SelectionnerParIdentifiant(string? identifiantCible)
    {
        if (string.IsNullOrWhiteSpace(identifiantCible) || CartesPossedees.Count == 0)
            return;

        var correspondance = CartesPossedees.FirstOrDefault(c =>
            string.Equals(c.IdentifiantExemplaire ?? c.Identifiant, identifiantCible, StringComparison.OrdinalIgnoreCase));

        if (correspondance != null)
        {
            SelectionnerCarte(correspondance);
        }
    }

    private void AfficherListeEligibles(IEnumerable<CartePossedee>? source)
    {
        string? idDejaChoisi = CarteSelectionnee?.IdentifiantExemplaire
            ?? CarteSelectionnee?.Identifiant
            ?? ExemplairePreselectionne?.IdentifiantExemplaire
            ?? ExemplairePreselectionne?.Identifiant;

        // RM003 et EF031 : seuls les exemplaires possédés non engagés dans une autre opération sont éligibles
        var eligibles = (source ?? Enumerable.Empty<CartePossedee>())
            .Where(c => c != null && !c.EstEngageeDansOperation)
            .ToList();

        foreach (var c in eligibles)
        {
            c.EstSelectionnee = false;
        }

        CartesPossedees = new ObservableCollection<CartePossedee>(eligibles);
        GarageEstVide = CartesPossedees.Count == 0;

        if (GarageEstVide)
        {
            CarteSelectionnee = null;
            MessageErreur = "Aucun exemplaire libre disponible à la vente dans votre portefeuille.";
            return;
        }

        MessageErreur = "";

        var aSelectionner = !string.IsNullOrWhiteSpace(idDejaChoisi)
            ? CartesPossedees.FirstOrDefault(c =>
                string.Equals(c.IdentifiantExemplaire ?? c.Identifiant, idDejaChoisi, StringComparison.OrdinalIgnoreCase))
            : null;

        SelectionnerCarte(aSelectionner ?? CartesPossedees[0]);
    }

    /// <summary>
    /// Charge les exemplaires libres depuis GET /portfolio
    /// </summary>
    [RelayCommand]
    public async Task ChargerVehiculesGarageAsync()
    {
        if (EstOccupe)
            return;

        EstOccupe = true;
        try
        {
            var portefeuille = await serviceApi.RecupererPortefeuilleAsync();
            AfficherListeEligibles(portefeuille.CartesPossedees);
        }
        catch (Exception ex)
        {
            GarageEstVide = CartesPossedees.Count == 0;
            MessageErreur = ex.Message;
        }
        finally
        {
            EstOccupe = false;
        }
    }

    /// <summary>
    /// Valide le montant decimal saisi et publie l'offre sur le serveur via POST /offers (EF031, RM005, RM012)
    /// </summary>
    [RelayCommand]
    public async Task CreerOffreAsync()
    {
        if (EstOccupe)
            return;

        MessageErreur = "";

        if (CarteSelectionnee == null)
        {
            MessageErreur = "Veuillez sélectionner un exemplaire libre de votre portefeuille.";
            return;
        }

        if (CarteSelectionnee.EstEngageeDansOperation)
        {
            MessageErreur = "Cet exemplaire est déjà engagé dans une offre ou un ordre incompatible.";
            return;
        }

        string prixNettoye = (PrixSaisi ?? string.Empty).Replace(" ", string.Empty).Replace(',', '.');
        if (!decimal.TryParse(prixNettoye, NumberStyles.Any, CultureInfo.InvariantCulture, out decimal prixFinal))
        {
            MessageErreur = "Veuillez saisir un montant numérique valide (ex : 1250.50).";
            return;
        }

        prixFinal = Math.Round(prixFinal, 2);
        if (prixFinal <= 0m)
        {
            MessageErreur = "Le prix de vente doit être strictement supérieur à zéro.";
            return;
        }

        Page? pageActive = Application.Current?.Windows.Count > 0 ? Application.Current.Windows[0].Page : null;
        if (pageActive != null)
        {
            // UX006 : confirmation explicite avant publication de l'offre
            bool confirmer = await pageActive.DisplayAlertAsync(
                "Confirmation de mise en vente",
                $"Confirmez-vous la publication de cette offre sur le marché ?\n\n• Carte : {CarteSelectionnee.Carte.NomComplet}\n• Prix demandé : {Carte.FormaterMontant(prixFinal, CarteSelectionnee.Devise)}\n• Cours officiel : {CarteSelectionnee.Carte.PrixReelFormate}",
                "Publier l'offre",
                "Annuler");

            if (!confirmer)
                return;
        }

        EstOccupe = true;

        try
        {
            string identifiantExemplaire = !string.IsNullOrWhiteSpace(CarteSelectionnee.IdentifiantExemplaire)
                ? CarteSelectionnee.IdentifiantExemplaire!
                : CarteSelectionnee.Identifiant;

            // RM005 : seul le retour 2xx de POST /offers valide la création
            Offre offreCreee = await serviceApi.CreerOffreAsync(identifiantExemplaire, prixFinal);

            if (pageActive != null)
            {
                await pageActive.DisplayAlertAsync(
                    "Offre publiée sur le marché",
                    $"✅ Votre {CarteSelectionnee.Carte.NomComplet} est désormais en vente au prix de {offreCreee.PrixReelFormate}.",
                    "OK");
            }

            if (Shell.Current != null)
            {
                await Shell.Current.GoToAsync("..");
            }
        }
        catch (Exception ex)
        {
            MessageErreur = ex.Message;
        }
        finally
        {
            EstOccupe = false;
        }
    }

    [RelayCommand]
    public async Task AnnulerAsync()
    {
        if (Shell.Current != null)
        {
            await Shell.Current.GoToAsync("..");
        }
    }

    #endregion
}
