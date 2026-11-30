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
/// ViewModel permettant de mettre en vente aux enchères une voiture du garage sur le marché
/// </summary>
[QueryProperty(nameof(ExemplairePreselectionne), "exemplaire")]
public partial class CreationOffreVueModele : ObservableObject
{
    #region Attributs

    private readonly ServiceAPI serviceApi;

    [ObservableProperty]
    private ObservableCollection<CartePossedee> cartesPossedees = new ObservableCollection<CartePossedee>();

    [ObservableProperty]
    private CartePossedee? carteSelectionnee;

    [ObservableProperty]
    private CartePossedee? exemplairePreselectionne;

    [ObservableProperty]
    private string prixSaisi = "";

    // Durée de l'enchère choisie en minutes (par défaut 5 minutes : 5, 10, 30, 60 pour 1h, ou 720 pour 12h)
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LibelleDureeSelectionnee))]
    private int dureeSelectionneeMinutes = 5;

    [ObservableProperty]
    private string messageErreur = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ADesCartes))]
    private bool garageEstVide;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EstDisponible))]
    private bool estOccupe;

    #endregion

    #region Constructeurs

    /// <summary>
    /// Constructeur par défaut utilisant l'instance Singleton de ServiceAPI.
    /// </summary>
    public CreationOffreVueModele() : this(ServiceAPI.Instance)
    {
    }

    /// <summary>
    /// Constructeur avec injection du service HTTP.
    /// </summary>
    public CreationOffreVueModele(ServiceAPI? serviceApi)
    {
        this.serviceApi = serviceApi ?? ServiceAPI.Instance;

        // On charge tout de suite les voitures déjà présentes dans le garage pour qu'elles s'affichent immédiatement sans attendre le réseau
        AfficherListeEligibles(this.serviceApi.ObtenirGarageUtilisateurCourant());
        _ = ChargerVehiculesGarageAsync();
    }

    #endregion

    #region Getter/Setter

    public bool EstDisponible => !EstOccupe;

    public bool ADesCartes => !GarageEstVide;

    /// <summary>
    /// Texte lisible correspondant à la durée d'enchère sélectionnée
    /// </summary>
    public string LibelleDureeSelectionnee
    {
        get
        {
            if (DureeSelectionneeMinutes == 60)
                return "1 heure";
            if (DureeSelectionneeMinutes == 720)
                return "12 heures";
            return $"{DureeSelectionneeMinutes} minutes";
        }
    }

    #endregion

    #region Methodes

    // Quand on arrive depuis le bouton "Enchère" d'une voiture précise du Garage, on la sélectionne dans la liste
    partial void OnExemplairePreselectionneChanged(CartePossedee? value)
    {
        if (value != null)
        {
            SelectionnerParIdentifiant(value.IdentifiantExemplaire ?? value.Identifiant);
        }
    }

    /// <summary>
    /// Sélectionne une voiture quand le joueur clique dessus dans la liste
    /// </summary>
    [RelayCommand]
    public void SelectionnerCarte(CartePossedee? carte)
    {
        if (carte == null)
            return;

        // On désélectionne toutes les autres voitures puis on active la bordure rouge sur celle cliquée
        foreach (var element in CartesPossedees)
        {
            element.EstSelectionnee = ReferenceEquals(element, carte);
        }

        // On rafraîchit la collection pour mettre à jour le cadre rouge à l'écran
        CartesPossedees = new ObservableCollection<CartePossedee>(CartesPossedees);

        CarteSelectionnee = carte;
        MessageErreur = "";
    }

    /// <summary>
    /// Retrouve et sélectionne une voiture dans la liste par son identifiant d'exemplaire
    /// </summary>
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

    /// <summary>
    /// Filtre les voitures libres du garage (non déjà en enchère) et les affiche dans la liste
    /// </summary>
    private void AfficherListeEligibles(IEnumerable<CartePossedee>? source)
    {
        string? idDejaChoisi = CarteSelectionnee?.IdentifiantExemplaire
            ?? CarteSelectionnee?.Identifiant
            ?? ExemplairePreselectionne?.IdentifiantExemplaire
            ?? ExemplairePreselectionne?.Identifiant;

        var eligibles = (source ?? Enumerable.Empty<CartePossedee>())
            .Where(c => c != null && !serviceApi.ExemplaireEstEnVente(c))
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
            MessageErreur = "Aucun véhicule disponible à mettre aux enchères dans votre garage.";
            return;
        }

        MessageErreur = "";

        // On garde la voiture pré-sélectionnée (ou la 1ère voiture de la liste par défaut)
        var aSelectionner = !string.IsNullOrWhiteSpace(idDejaChoisi)
            ? CartesPossedees.FirstOrDefault(c =>
                string.Equals(c.IdentifiantExemplaire ?? c.Identifiant, idDejaChoisi, StringComparison.OrdinalIgnoreCase))
            : null;

        SelectionnerCarte(aSelectionner ?? CartesPossedees[0]);
    }

    /// <summary>
    /// Change la durée de l'enchère lorsque le joueur clique sur l'un des 5 boutons (5min, 10min, 30min, 1h, 12h)
    /// </summary>
    [RelayCommand]
    public void ChoisirDuree(string? minutesTexte)
    {
        if (int.TryParse(minutesTexte, out int minutes) && minutes > 0)
        {
            DureeSelectionneeMinutes = minutes;
        }
    }

    /// <summary>
    /// Synchronise les véhicules possédés du garage éligibles à la mise aux enchères.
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
            // En cas de coupure réseau, on conserve les voitures déjà chargées depuis le garage local
            if (CartesPossedees.Count == 0)
            {
                AfficherListeEligibles(serviceApi.ObtenirGarageUtilisateurCourant());
            }
            if (CartesPossedees.Count == 0)
            {
                MessageErreur = $"Impossible d'accéder au garage : {ex.Message}";
            }
        }
        finally
        {
            EstOccupe = false;
        }
    }

    /// <summary>
    /// Vérifie le prix de départ saisi en jetons, la durée choisie et lance l'enchère sur le marché
    /// </summary>
    [RelayCommand]
    public async Task CreerOffreAsync()
    {
        if (EstOccupe)
            return;

        MessageErreur = "";

        if (CarteSelectionnee == null)
        {
            MessageErreur = "Veuillez sélectionner un véhicule de votre garage.";
            return;
        }

        string prixNettoye = (PrixSaisi ?? string.Empty).Replace(" ", string.Empty).Replace(',', '.');
        if (!decimal.TryParse(prixNettoye, NumberStyles.Any, CultureInfo.InvariantCulture, out decimal prixFinal))
        {
            MessageErreur = "Veuillez saisir un montant numérique valide.";
            return;
        }

        if (prixFinal <= 0)
        {
            MessageErreur = "Le prix de départ doit être strictement supérieur à zéro.";
            return;
        }

        EstOccupe = true;

        try
        {
            string identifiantExemplaire = !string.IsNullOrWhiteSpace(CarteSelectionnee.IdentifiantExemplaire)
                ? CarteSelectionnee.IdentifiantExemplaire
                : CarteSelectionnee.Identifiant;

            // On lance l'enchère avec le prix de départ en Jetons et la durée choisie (5min, 10min, 30min, 1h ou 12h)
            var offre = await serviceApi.CreerOffreAsync(identifiantExemplaire, prixFinal, DureeSelectionneeMinutes);

            if (Application.Current?.Windows.Count > 0 && Application.Current.Windows[0].Page != null)
            {
                await Application.Current.Windows[0].Page!.DisplayAlertAsync(
                    "Enchère lancée !",
                    $"Votre {CarteSelectionnee.Carte.Marque} {CarteSelectionnee.Carte.Modele} est aux enchères pendant {LibelleDureeSelectionnee} (mise de départ : {offre.ValeurJetonsFormatee} / {offre.PrixReelFormate}).\n\nLe plus offrant à la fin du compteur remportera la voiture (+30s ajoutées en cas de surenchère dans les 30 dernières secondes).",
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

    /// <summary>
    /// Annule la mise en vente et ferme la page.
    /// </summary>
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
