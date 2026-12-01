using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AutoMasters.Modeles;
using AutoMasters.Services;
using AutoMasters.Vues;
using Microsoft.Maui.Controls;

namespace AutoMasters.VuesModeles;

/// <summary>
/// ViewModel du Portefeuille / Garage personnel consommant exclusivement GET /portfolio (EF050 à EF053, EF060, EF061, RM009, RM010, REC11 à REC13)
/// </summary>
public partial class GarageVueModele : ObservableObject
{
    #region Attributs

    public const int TaillePage = 14;
    private readonly IServiceAPI serviceApi;
    private bool rechargementEnAttente;
    private List<CartePossedee> toutesLesCartesPossedees = new List<CartePossedee>();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ValeurTotaleFormatee))]
    [NotifyPropertyChangedFor(nameof(SoldePortefeuilleFormate))]
    [NotifyPropertyChangedFor(nameof(TotalGainPerteFormate))]
    [NotifyPropertyChangedFor(nameof(EstEnGain))]
    private Portefeuille portefeuille = new Portefeuille();

    [ObservableProperty]
    private ObservableCollection<CartePossedee> cartesPossedees = new ObservableCollection<CartePossedee>();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PeutAllerPagePrecedente))]
    [NotifyPropertyChangedFor(nameof(PeutAllerPageSuivante))]
    [NotifyPropertyChangedFor(nameof(LibellePagination))]
    private int pageActuelle = 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PeutAllerPagePrecedente))]
    [NotifyPropertyChangedFor(nameof(PeutAllerPageSuivante))]
    [NotifyPropertyChangedFor(nameof(AfficherPagination))]
    [NotifyPropertyChangedFor(nameof(LibellePagination))]
    private int nombreTotalPages = 1;

    [ObservableProperty]
    private string saisiePage = "1";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TitreCollection))]
    [NotifyPropertyChangedFor(nameof(GarageEstVide))]
    [NotifyPropertyChangedFor(nameof(ADesCartesDansGarage))]
    private int nombreTotalCartes;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EstDisponible))]
    private bool estOccupe;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AUnMessage))]
    private string message = "";

    #endregion

    #region Constructeurs

    public GarageVueModele() : this(ServiceAPI.Instance)
    {
    }

    public GarageVueModele(IServiceAPI? serviceApi, bool chargerAuDemarrage = true)
    {
        this.serviceApi = serviceApi ?? ServiceAPI.Instance;
        this.serviceApi.DonneesMarcheModifiees += () => _ = ChargerGarageAsync();

        if (chargerAuDemarrage)
        {
            _ = ChargerGarageAsync();
        }
    }

    #endregion

    #region Getter/Setter

    public bool EstDisponible => !EstOccupe;

    public bool AUnMessage => !string.IsNullOrWhiteSpace(Message);

    public string ValeurTotaleFormatee => Portefeuille.ValeurTotaleFormatee;

    public string SoldePortefeuilleFormate => Portefeuille.SoldeFormate;

    public bool EstEnGain => Portefeuille.EstEnGain;

    public string TotalGainPerteFormate => Portefeuille.TotalGainPerteFormate;

    public string TitreCollection => $"MA COLLECTION OFFICIELLE · {NombreTotalCartes} CARTE(S)";

    public bool GarageEstVide => NombreTotalCartes == 0 && !EstOccupe;

    public bool ADesCartesDansGarage => NombreTotalCartes > 0;

    public bool PeutAllerPagePrecedente => PageActuelle > 1;

    public bool PeutAllerPageSuivante => PageActuelle < NombreTotalPages;

    public bool AfficherPagination => NombreTotalPages > 1;

    public string LibellePagination => $"Page {PageActuelle} / {NombreTotalPages}";

    #endregion

    #region Methodes

    /// <summary>
    /// Charge le portefeuille officiel depuis GET /portfolio sans altérer les valeurs ni les arrondis du serveur (RM010, REC11)
    /// </summary>
    [RelayCommand]
    public async Task ChargerGarageAsync()
    {
        if (EstOccupe)
        {
            rechargementEnAttente = true;
            return;
        }

        EstOccupe = true;
        rechargementEnAttente = false;

        try
        {
            var resultat = await serviceApi.RecupererPortefeuilleAsync();
            Portefeuille = resultat;
            toutesLesCartesPossedees = (resultat.CartesPossedees ?? new ObservableCollection<CartePossedee>()).ToList();

            NombreTotalPages = toutesLesCartesPossedees.Count == 0
                ? 1
                : (int)Math.Ceiling((double)toutesLesCartesPossedees.Count / TaillePage);

            PageActuelle = Math.Clamp(PageActuelle, 1, NombreTotalPages);
            SaisiePage = PageActuelle.ToString();
            NombreTotalCartes = resultat.NombreTotalCartes;
            MettreAJourPageGarage();
            OnPropertyChanged(nameof(GarageEstVide));
        }
        catch (Exception ex)
        {
            Message = $"Impossible de charger le portefeuille depuis le serveur : {ex.Message}";
        }
        finally
        {
            EstOccupe = false;
            OnPropertyChanged(nameof(GarageEstVide));
            if (rechargementEnAttente)
            {
                rechargementEnAttente = false;
                _ = ChargerGarageAsync();
            }
        }
    }

    partial void OnSaisiePageChanged(string value)
    {
        if (int.TryParse(value?.Trim(), out int numeroPage))
        {
            if (numeroPage >= 1 && numeroPage <= NombreTotalPages && numeroPage != PageActuelle)
            {
                PageActuelle = numeroPage;
                MettreAJourPageGarage();
            }
        }
    }

    [RelayCommand]
    public void AllerAPage()
    {
        if (int.TryParse(SaisiePage?.Trim(), out int numeroPage))
        {
            PageActuelle = Math.Clamp(numeroPage, 1, NombreTotalPages);
            SaisiePage = PageActuelle.ToString();
            MettreAJourPageGarage();
        }
        else
        {
            SaisiePage = PageActuelle.ToString();
        }
    }

    private void MettreAJourPageGarage()
    {
        int indexDepart = (PageActuelle - 1) * TaillePage;
        var pageCartes = toutesLesCartesPossedees
            .Skip(indexDepart)
            .Take(TaillePage)
            .ToList();

        CartesPossedees = new ObservableCollection<CartePossedee>(pageCartes);
    }

    [RelayCommand]
    public void PageSuivante()
    {
        if (PageActuelle < NombreTotalPages)
        {
            PageActuelle += 1;
            SaisiePage = PageActuelle.ToString();
            MettreAJourPageGarage();
        }
    }

    [RelayCommand]
    public void PagePrecedente()
    {
        if (PageActuelle > 1)
        {
            PageActuelle -= 1;
            SaisiePage = PageActuelle.ToString();
            MettreAJourPageGarage();
        }
    }

    [RelayCommand]
    public async Task VoirDetailsCarteAsync(CartePossedee? exemplaire)
    {
        if (exemplaire?.Carte == null)
            return;

        if (Shell.Current != null)
        {
            var parametres = new Dictionary<string, object>
            {
                { "carte", exemplaire.Carte },
                { "id", exemplaire.Carte.Identifiant }
            };
            await Shell.Current.GoToAsync(nameof(FicheCartePage), parametres);
        }
    }

    /// <summary>
    /// Ouvre la page de publication d'une offre sur le marché pour un exemplaire libre (EF031, RM003)
    /// </summary>
    [RelayCommand]
    public async Task VendreCarteAsync(CartePossedee? exemplaire)
    {
        if (exemplaire == null)
            return;

        if (exemplaire.EstEngageeDansOperation)
        {
            if (Application.Current?.Windows.Count > 0 && Application.Current.Windows[0].Page != null)
            {
                await Application.Current.Windows[0].Page!.DisplayAlertAsync(
                    "Exemplaire déjà engagé",
                    "Cet exemplaire fait déjà l'objet d'une offre ou d'un ordre sur le serveur.",
                    "OK");
            }
            return;
        }

        if (Shell.Current != null)
        {
            var parametres = new Dictionary<string, object>
            {
                { "exemplaire", exemplaire }
            };
            await Shell.Current.GoToAsync(nameof(CreationOffrePage), parametres);
        }
    }

    [RelayCommand]
    public async Task AllerAuxOrdresAsync()
    {
        if (Shell.Current != null)
        {
            await Shell.Current.GoToAsync("//OngletsPrincipaux/Ordres");
        }
    }

    [RelayCommand]
    public async Task ExplorerMarcheAsync()
    {
        if (Shell.Current != null)
        {
            await Shell.Current.GoToAsync("//OngletsPrincipaux/Marche");
        }
    }

    /// <summary>
    /// Offre un exemplaire libre à un autre membre via POST /gifts et attend la confirmation du serveur avant mise à jour (EF060, EF061, RM005, REC12, REC13)
    /// </summary>
    [RelayCommand]
    public async Task OffrirCarteAsync(CartePossedee? exemplaire)
    {
        if (exemplaire == null || EstOccupe)
            return;

        Page? pageActive = Application.Current?.Windows.Count > 0 ? Application.Current.Windows[0].Page : null;
        if (pageActive == null)
            return;

        if (exemplaire.EstEngageeDansOperation)
        {
            await pageActive.DisplayAlertAsync(
                "Exemplaire engagé",
                "Impossible d'offrir cet exemplaire : il est actuellement engagé dans une offre ou un ordre sur le serveur.",
                "OK");
            return;
        }

        string? destinataireSaisi = await pageActive.DisplayPromptAsync(
            "Offrir une carte en cadeau",
            $"Saisissez l'identifiant du membre bénéficiaire pour {exemplaire.Carte?.NomComplet ?? "cet exemplaire"} :",
            "Continuer",
            "Annuler",
            placeholder: "ex : alice, bob, charlie...",
            keyboard: Keyboard.Text);

        if (string.IsNullOrWhiteSpace(destinataireSaisi))
            return;

        string destinataire = destinataireSaisi.Trim().ToLowerInvariant();
        if (string.Equals(destinataire, serviceApi.UtilisateurConnecte, StringComparison.OrdinalIgnoreCase))
        {
            await pageActive.DisplayAlertAsync("Bénéficiaire invalide", "Vous ne pouvez pas vous offrir une carte à vous-même.", "OK");
            return;
        }

        bool confirmer = await pageActive.DisplayAlertAsync(
            "Confirmation irréversible du don",
            $"Confirmez-vous le don définitif de votre exemplaire ?\n\n• Carte : {exemplaire.Carte?.NomComplet}\n• Valeur actuelle : {exemplaire.ValeurActuelleFormatee}\n• Bénéficiaire : {destinataire}\n• Contrepartie : 0,00 €",
            "Confirmer le don",
            "Annuler");

        if (!confirmer)
            return;

        await ExecuterDonDirectAsync(exemplaire, destinataire, pageActive);
    }

    /// <summary>
    /// Méthode publique appelable aussi par les tests automatisés pour vérifier REC12 et REC13 sans boîte de dialogue
    /// </summary>
    public async Task<RecuTransaction?> ExecuterDonDirectAsync(CartePossedee exemplaire, string destinataire, Page? pageActive = null)
    {
        EstOccupe = true;
        try
        {
            // RM005 : en cas d'erreur 4xx/5xx ou de panne réseau, OffrirCarteAsync lève une exception et aucune carte n'est retirée localement
            RecuTransaction recu = await serviceApi.OffrirCarteAsync(exemplaire, destinataire);
            EstOccupe = false;
            await ChargerGarageAsync();

            Message = $"Don confirmé (#{recu.IdentifiantTransaction}) : {exemplaire.Carte?.NomComplet} transférée à {destinataire}.";
            if (pageActive != null)
            {
                await pageActive.DisplayAlertAsync(
                    "Don confirmé par le serveur",
                    $"🎁 Transfert validé (#{recu.IdentifiantTransaction}).\nVotre {exemplaire.Carte?.NomComplet} a été transmise à {destinataire}.",
                    "OK");
            }
            return recu;
        }
        catch (Exception ex)
        {
            Message = ex.Message;
            if (pageActive != null)
            {
                await pageActive.DisplayAlertAsync("Don refusé", ex.Message, "OK");
            }
            return null;
        }
        finally
        {
            EstOccupe = false;
        }
    }

    #endregion
}
