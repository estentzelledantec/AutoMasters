using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AutoMasters.Modeles;
using AutoMasters.Resources.Strings;
using AutoMasters.Services;
using Microsoft.Maui.Controls;

namespace AutoMasters.VuesModeles;

/// <summary>
/// ViewModel permettant de publier une offre de vente officielle sur le marché via POST /offers (EF031, RM003, RM005).
/// </summary>
// [QueryProperty] récupère automatiquement l'exemplaire transmis en paramètre de navigation depuis GaragePage
[QueryProperty(nameof(ExemplairePreselectionne), "exemplaire")]
public partial class CreationOffreVueModele : ObservableObject
{
    #region Attributs

    // Service API utilisé pour lire le portefeuille et publier l'offre sur le serveur
    private readonly IServiceAPI serviceApi;

    // [ObservableProperty] génère la propriété observable liée à la liste des cartes libres du joueur
    [ObservableProperty]
    private ObservableCollection<CartePossedee> cartesPossedees = new ObservableCollection<CartePossedee>();

    // [NotifyPropertyChangedFor] actualise le texte du cours conseillé dès qu'on choisit un autre véhicule
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CoursConseilleFormate))]
    private CartePossedee? carteSelectionnee;

    // Reçoit l'exemplaire éventuellement présélectionné lors de la navigation depuis le Garage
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

    /// <summary>
    /// Constructeur par défaut utilisant ServiceAPI.Instance sans lancement automatique du chargement.
    /// Lié à : ServiceAPI, CreationOffrePage.
    /// </summary>
    public CreationOffreVueModele() : this(ServiceAPI.Instance, chargerAuDemarrage: false)
    {
    }

    /// <summary>
    /// Initialise le ViewModel de création d'offre avec le service API fourni.
    /// Lié à : IServiceAPI, ServiceAPI, CreationOffrePage.
    /// </summary>
    public CreationOffreVueModele(IServiceAPI? serviceApi, bool chargerAuDemarrage = false)
    {
        this.serviceApi = serviceApi ?? ServiceAPI.Instance;
        // Vide la sélection d'exemplaires privés si la session change ou se déconnecte
        this.serviceApi.SessionReinitialisee += ReinitialiserFormulairePrive;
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

    /// <summary>
    /// Réinitialise la liste d'exemplaires éligibles et les champs du formulaire lors d'un changement de compte.
    /// Liée à : CreationOffrePage, CartePossedee, IServiceAPI.
    /// </summary>
    public void ReinitialiserFormulairePrive()
    {
        CartesPossedees = new ObservableCollection<CartePossedee>();
        CarteSelectionnee = null;
        PrixSaisi = "";
        MessageErreur = "";
        GarageEstVide = true;
    }

    /// <summary>
    /// Méthode partielle appelée automatiquement par CommunityToolkit.Mvvm lorsqu'un exemplaire présélectionné arrive via la navigation Shell.
    /// Liée à : CreationOffrePage, GarageVueModele, CartePossedee.
    /// </summary>
    partial void OnExemplairePreselectionneChanged(CartePossedee? value)
    {
        if (value != null)
        {
            SelectionnerParIdentifiant(value.IdentifiantExemplaire ?? value.Identifiant);
        }
    }

    /// <summary>
    /// Sélectionne un exemplaire possédé dans la liste et pré-remplit le prix avec le cours officiel si le champ est encore vide.
    /// Liée à : CreationOffrePage, CartePossedee, Carte.
    /// </summary>
    // [RelayCommand] expose SelectionnerCarteCommand pour sélectionner un exemplaire au clic dans la vue
    [RelayCommand]
    public void SelectionnerCarte(CartePossedee? carte)
    {
        if (carte == null)
            return;

        foreach (var element in CartesPossedees)
        {
            // ReferenceEquals vérifie s'il s'agit exactement du même objet en mémoire
            element.EstSelectionnee = ReferenceEquals(element, carte);
        }

        CarteSelectionnee = carte;

        if (string.IsNullOrWhiteSpace(PrixSaisi) && carte.Carte != null && carte.Carte.PrixOfficiel > 0m)
        {
            // CultureInfo.InvariantCulture formate le décimal avec un point standard pour éviter les surprises de séparateur
            PrixSaisi = Math.Round(carte.Carte.PrixOfficiel, 2).ToString("0.##", CultureInfo.InvariantCulture);
        }

        MessageErreur = "";
    }

    /// <summary>
    /// Remplit le champ de saisie du prix avec la cotation officielle actuelle renvoyée par le serveur.
    /// Liée à : CreationOffrePage, CartePossedee, Carte.
    /// </summary>
    // [RelayCommand] lie le bouton "Appliquer le cours" du formulaire XAML
    [RelayCommand]
    public void AppliquerCoursOfficiel()
    {
        if (CarteSelectionnee?.Carte != null && CarteSelectionnee.Carte.PrixOfficiel > 0m)
        {
            PrixSaisi = Math.Round(CarteSelectionnee.Carte.PrixOfficiel, 2).ToString("0.##", CultureInfo.InvariantCulture);
        }
    }

    /// <summary>
    /// Recherche un exemplaire dans la liste affichée à partir de son identifiant puis le marque comme sélectionné.
    /// Liée à : CartePossedee, CreationOffrePage.
    /// </summary>
    private void SelectionnerParIdentifiant(string? identifiantCible)
    {
        if (string.IsNullOrWhiteSpace(identifiantCible) || CartesPossedees.Count == 0)
            return;

        // Requête LINQ FirstOrDefault + StringComparison.OrdinalIgnoreCase : retrouve la première carte qui correspond à l'identifiant
        var correspondance = CartesPossedees.FirstOrDefault(c =>
            string.Equals(c.IdentifiantExemplaire ?? c.Identifiant, identifiantCible, StringComparison.OrdinalIgnoreCase));

        if (correspondance != null)
        {
            SelectionnerCarte(correspondance);
        }
    }

    /// <summary>
    /// Filtre les cartes du portefeuille pour ne garder que les exemplaires libres (non engagés) et sélectionne automatiquement un exemplaire par défaut.
    /// Liée à : CartePossedee, Portefeuille, CreationOffrePage.
    /// </summary>
    private void AfficherListeEligibles(IEnumerable<CartePossedee>? source)
    {
        string? idDejaChoisi = CarteSelectionnee?.IdentifiantExemplaire
            ?? CarteSelectionnee?.Identifiant
            ?? ExemplairePreselectionne?.IdentifiantExemplaire
            ?? ExemplairePreselectionne?.Identifiant;

        // RM003 et EF031 : seuls les exemplaires possédés non engagés dans une autre opération sont éligibles
        // Requête LINQ : filtre les exemplaires valides qui ne sont ni en vente ni bloqués dans un ordre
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
    /// Charge les exemplaires libres du joueur depuis GET /portfolio afin de remplir la liste de sélection.
    /// Liée à : CreationOffrePage, IServiceAPI, ServiceAPI, Portefeuille, CartePossedee.
    /// </summary>
    // [RelayCommand] permet de charger ou recharger les cartes disponibles depuis la vue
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
    /// Vérifie le prix saisi, demande une confirmation utilisateur puis publie l'offre sur le serveur via POST /offers (EF031, RM005, RM012).
    /// Liée à : CreationOffrePage, MarchePage, GaragePage, IServiceAPI, ServiceAPI, CartePossedee, Offre, TextesApplication.
    /// </summary>
    // [RelayCommand] relie le bouton de validation de l'offre à cette méthode asynchrone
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

        // === [7] CREATION D'OFFRE : VALIDATION PRIX DECIMAL, CONFIRMATION UX006 & POST /offers (Maxime) ===
        // "?? string.Empty" protège contre null : si PrixSaisi est null, on utilise "" sans planter
        // Convertit les virgules en points et utilise CultureInfo.InvariantCulture pour accepter aussi bien "1250,50" que "1250.50"
        string prixNettoye = (PrixSaisi ?? string.Empty).Replace(" ", string.Empty).Replace(',', '.');
        if (!decimal.TryParse(prixNettoye, NumberStyles.Any, CultureInfo.InvariantCulture, out decimal prixFinal))
        {
            MessageErreur = "Veuillez saisir un montant numérique valide (ex : 1250.50).";
            // "return;" sort immédiatement de la méthode : on n'envoie rien au serveur si le prix n'est pas un nombre
            return;
        }

        // Le suffixe "m" sur 0m indique le type decimal exact (jamais de float/double pour l'argent - RM012)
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
            // DisplayAlertAsync affiche une boîte de dialogue modale native de confirmation avant l'envoi au serveur
            bool confirmer = await pageActive.DisplayAlertAsync(
                "Confirmation de mise en vente",
                $"Confirmez-vous la publication de cette offre sur le marché ?\n\n• Carte : {CarteSelectionnee.Carte.NomComplet}\n• Prix demandé : {Carte.FormaterMontant(prixFinal, CarteSelectionnee.Devise)}\n• Cours officiel : {CarteSelectionnee.Carte.PrixReelFormate}",
                "Publier l'offre",
                "Annuler");

            // Si l'utilisateur clique sur Annuler, on s'arrête ici avec "return;"
            if (!confirmer)
                return;
        }

        EstOccupe = true;
        MessageErreur = TextesApplication.EtatOperationEnCours;

        try
        {
            string identifiantExemplaire = !string.IsNullOrWhiteSpace(CarteSelectionnee.IdentifiantExemplaire)
                ? CarteSelectionnee.IdentifiantExemplaire!
                : CarteSelectionnee.Identifiant;

            // RM005 : seul le retour 2xx de POST /offers valide la création
            Offre offreCreee = await serviceApi.CreerOffreAsync(identifiantExemplaire, prixFinal);
            MessageErreur = "";

            if (pageActive != null)
            {
                // Le texte "Offre publiée — en attente d'un acheteur" est centralisé dans Resources/Strings/TextesApplication.resx (ENF009)
                // Précise clairement que la mise en vente est en attente d'un acheteur (le solde est crédité uniquement après achat confirmé par le serveur)
                // DisplayAlertAsync informe le joueur que la mise en vente a bien été enregistrée
                await pageActive.DisplayAlertAsync(
                    TextesApplication.TitreOffrePublieeEnAttente,
                    $"✅ Votre {CarteSelectionnee.Carte.NomComplet} est désormais en vente au prix de {offreCreee.PrixReelFormate}.\n\nVotre solde sera crédité dès qu'un autre joueur aura acheté cette carte et que le serveur aura confirmé la transaction.",
                    "OK");
            }

            if (Shell.Current != null)
            {
                // Shell.Current.GoToAsync("..") revient à la page précédente après publication réussie (comme le bouton Retour)
                await Shell.Current.GoToAsync("..");
            }
        }
        catch (Exception ex)
        {
            bool estInconnu =
                ex is LimitationDebitApiException ||
                ex.Message.Contains("joindre le serveur", StringComparison.OrdinalIgnoreCase) ||
                ex.Message.Contains("temporairement indisponible", StringComparison.OrdinalIgnoreCase);

            MessageErreur = estInconnu
                ? $"❓ Résultat inconnu : {ex.Message} Vérifiez vos offres actives avant de republier."
                : $"✕ Refus serveur : {ex.Message}";
        }
        finally
        {
            EstOccupe = false;
        }
    }

    /// <summary>
    /// Ferme le formulaire de création d'offre et retourne à l'écran précédent sans rien publier.
    /// Liée à : CreationOffrePage, GaragePage, MarchePage.
    /// </summary>
    // [RelayCommand] relie le bouton Annuler de la vue
    [RelayCommand]
    public async Task AnnulerAsync()
    {
        if (Shell.Current != null)
        {
            // Shell.Current.GoToAsync("..") dépile la page courante dans la navigation Shell
            await Shell.Current.GoToAsync("..");
        }
    }

    #endregion
}
