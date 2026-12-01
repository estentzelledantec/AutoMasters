using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Maui.Controls;
using AutoMasters.Modeles;
using AutoMasters.Services;

namespace AutoMasters.VuesModeles;

/// <summary>
/// ViewModel de la fiche détaillée d'une carte automobile (EF020 à EF024, RM001, REC03, REC04)
/// </summary>
[QueryProperty(nameof(CarteSelectionnee), "carte")]
[QueryProperty(nameof(CarteId), "id")]
public partial class FicheCarteVueModele : ObservableObject
{
    #region Attributs

    private readonly IServiceAPI serviceApi;

    [ObservableProperty]
    private string carteId = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TitrePage))]
    [NotifyPropertyChangedFor(nameof(Marque))]
    [NotifyPropertyChangedFor(nameof(Modele))]
    [NotifyPropertyChangedFor(nameof(Variante))]
    [NotifyPropertyChangedFor(nameof(VarianteAffichee))]
    [NotifyPropertyChangedFor(nameof(ModeleComplet))]
    [NotifyPropertyChangedFor(nameof(Annee))]
    [NotifyPropertyChangedFor(nameof(Rarete))]
    [NotifyPropertyChangedFor(nameof(PrixOfficiel))]
    [NotifyPropertyChangedFor(nameof(PrixReelFormate))]
    [NotifyPropertyChangedFor(nameof(VariationCoursFormatee))]
    [NotifyPropertyChangedFor(nameof(EstVariationPositive))]
    [NotifyPropertyChangedFor(nameof(HorodatageCoursFormate))]
    [NotifyPropertyChangedFor(nameof(VersionCoursFormatee))]
    [NotifyPropertyChangedFor(nameof(ExemplairesEnCirculation))]
    [NotifyPropertyChangedFor(nameof(ExemplairesEnCirculationFormate))]
    [NotifyPropertyChangedFor(nameof(ImageUrl))]
    [NotifyPropertyChangedFor(nameof(Description))]
    private Carte? carteSelectionnee;

    [ObservableProperty]
    private ObservableCollection<PointCotationMarche> historiqueCours = new();

    [ObservableProperty]
    private ObservableCollection<Offre> offresCarte = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AucuneOffreCarte))]
    private bool aOffresCarte;

    [ObservableProperty]
    private ObservableCollection<TransactionActivite> historiqueOperationsCarte = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AucuneOperationCarte))]
    private bool aOperationsCarte;

    [ObservableProperty]
    private int periodeSelectionnee = 10;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LibelleEtatFlux))]
    [NotifyPropertyChangedFor(nameof(FluxEstInterrompu))]
    private bool estEnDirect = true;

    [ObservableProperty]
    private string coursMinFormate = "0,00 €";

    [ObservableProperty]
    private string coursMaxFormate = "0,00 €";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EstDisponible))]
    private bool estOccupe;

    [ObservableProperty]
    private string messageErreur = "";

    [ObservableProperty]
    private bool aErreur;

    [ObservableProperty]
    private bool estPossedeeDansGarage;

    [ObservableProperty]
    private CartePossedee? exemplairePossede;

    #endregion

    #region Constructeurs

    public FicheCarteVueModele() : this(ServiceAPI.Instance)
    {
    }

    public FicheCarteVueModele(IServiceAPI? serviceApi)
    {
        this.serviceApi = serviceApi ?? ServiceAPI.Instance;
        EstEnDirect = this.serviceApi.EstConnexionEnDirect;

        // REC03 : mise à jour immédiate (< 2 secondes) du cours officiel à la réception d'un événement quote.updated
        this.serviceApi.CoursCarteMisAJour += SurCoursCarteMisAJour;

        // Resynchronisation automatique sur changement d'offre, de réservation, d'ordre ou d'état de connexion SignalR
        this.serviceApi.DonneesMarcheModifiees += SurDonneesMarcheModifiees;
    }

    #endregion

    #region Getter/Setter

    public bool EstDisponible => !EstOccupe;

    public bool AucuneOffreCarte => !AOffresCarte;

    public bool AucuneOperationCarte => !AOperationsCarte;

    public bool FluxEstInterrompu => !EstEnDirect;

    public string LibelleEtatFlux => EstEnDirect
        ? "🟢 FLUX TEMPS RÉEL ACTIF"
        : "⚠️ FLUX INTERROMPU (DERNIER COURS CONNU)";

    public string TitrePage => CarteSelectionnee != null
        ? $"{CarteSelectionnee.Marque} {CarteSelectionnee.Modele}"
        : "Fiche Véhicule";

    public string Marque => CarteSelectionnee?.Marque ?? "";

    public string Modele => CarteSelectionnee?.Modele ?? "";

    public string? Variante => CarteSelectionnee?.Variante;

    public string VarianteAffichee => string.IsNullOrWhiteSpace(Variante) ? "Standard" : Variante!;

    public string ModeleComplet => string.IsNullOrWhiteSpace(Variante)
        ? Modele
        : $"{Modele} ({Variante})";

    public int Annee => CarteSelectionnee?.Annee ?? 0;

    public string Rarete => CarteSelectionnee?.Rarete ?? "COMMUNE";

    public decimal PrixOfficiel => CarteSelectionnee?.PrixOfficiel ?? 0m;

    public string PrixReelFormate => CarteSelectionnee?.PrixReelFormate ?? "0,00 €";

    public string VariationCoursFormatee => CarteSelectionnee?.VariationCoursFormatee ?? "▲ +0,00 %";

    public bool EstVariationPositive => CarteSelectionnee?.EstVariationPositive ?? true;

    public string HorodatageCoursFormate => CarteSelectionnee?.HorodatageCoursFormate ?? "Horodatage serveur non communiqué";

    public string VersionCoursFormatee => (CarteSelectionnee?.VersionCours ?? 0) > 0
        ? $"Version cotation #{CarteSelectionnee!.VersionCours}"
        : $"Devise officielle : {CarteSelectionnee?.DeviseCours ?? "EUR"}";

    public int ExemplairesEnCirculation => CarteSelectionnee?.ExemplairesEnCirculation ?? 0;

    public string ExemplairesEnCirculationFormate => CarteSelectionnee?.ExemplairesEnCirculationFormate ?? "Tirage non communiqué";

    public string ImageUrl => CarteSelectionnee?.ImageUrl ?? "";

    public string Description => !string.IsNullOrWhiteSpace(CarteSelectionnee?.Description)
        ? CarteSelectionnee!.Description!
        : "Carte officielle référencée par le serveur d'échange AutoMasters.";

    #endregion

    #region Methodes

    /// <summary>
    /// REC03 : applique instantanément une nouvelle cotation temps réel sans rechargement manuel ni altération du montant
    /// </summary>
    private void SurCoursCarteMisAJour(string identifiantCarte, PointCotationMarche pointRecu)
    {
        if (CarteSelectionnee == null ||
            !string.Equals(CarteSelectionnee.Identifiant, identifiantCarte, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        // Ignore un éventuel événement obsolète arrivé dans le désordre (§17.2)
        if (pointRecu.Version > 0 && CarteSelectionnee.VersionCours > 0 && pointRecu.Version < CarteSelectionnee.VersionCours)
            return;

        CarteSelectionnee.PrixOfficiel = pointRecu.Prix;
        CarteSelectionnee.VariationCours = pointRecu.Variation;
        CarteSelectionnee.DeviseCours = pointRecu.Devise;
        if (pointRecu.Version > 0)
            CarteSelectionnee.VersionCours = pointRecu.Version;

        if (DateTimeOffset.TryParse(pointRecu.Horodatage, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset dto))
        {
            CarteSelectionnee.DateCotationUtc = dto;
            CarteSelectionnee.HorodatageCours = dto.ToLocalTime().ToString("dd/MM/yyyy à HH:mm:ss", CultureInfo.GetCultureInfo("fr-FR"));
        }

        EstEnDirect = true;

        var listePoints = HistoriqueCours.ToList();
        listePoints.Add(pointRecu);
        while (listePoints.Count > PeriodeSelectionnee)
        {
            listePoints.RemoveAt(0);
        }

        RecalculerEchelleBarresEtBornes(listePoints);
        HistoriqueCours = new ObservableCollection<PointCotationMarche>(listePoints);
        NotifierProprietesCotation();
    }

    private void SurDonneesMarcheModifiees()
    {
        EstEnDirect = serviceApi.EstConnexionEnDirect;
        if (CarteSelectionnee != null && !EstOccupe)
        {
            _ = ActualiserOffresEtPossessionAsync();
        }
    }

    private void NotifierProprietesCotation()
    {
        OnPropertyChanged(nameof(PrixOfficiel));
        OnPropertyChanged(nameof(PrixReelFormate));
        OnPropertyChanged(nameof(VariationCoursFormatee));
        OnPropertyChanged(nameof(EstVariationPositive));
        OnPropertyChanged(nameof(HorodatageCoursFormate));
        OnPropertyChanged(nameof(VersionCoursFormatee));
    }

    partial void OnCarteSelectionneeChanged(Carte? value)
    {
        if (value != null)
        {
            _ = ChargerHistoriqueCoursAsync();
        }
        else
        {
            EstPossedeeDansGarage = false;
            ExemplairePossede = null;
        }
    }

    /// <summary>
    /// Vérifie dans GET /portfolio si l'utilisateur possède un exemplaire de cette carte (EF060, EF061)
    /// </summary>
    private async Task VerifierPossessionServeurAsync()
    {
        if (CarteSelectionnee == null || !serviceApi.EstAuthentifie)
        {
            EstPossedeeDansGarage = false;
            ExemplairePossede = null;
            return;
        }

        try
        {
            var portefeuille = await serviceApi.RecupererPortefeuilleAsync();
            var exemplaireLibre = portefeuille.CartesPossedees.FirstOrDefault(cp =>
                !cp.EstEngageeDansOperation &&
                (string.Equals(cp.IdentifiantCarte, CarteSelectionnee.Identifiant, StringComparison.OrdinalIgnoreCase) ||
                 (cp.Carte != null && string.Equals(cp.Carte.Identifiant, CarteSelectionnee.Identifiant, StringComparison.OrdinalIgnoreCase))));

            var exemplaireQuelconque = exemplaireLibre ?? portefeuille.CartesPossedees.FirstOrDefault(cp =>
                string.Equals(cp.IdentifiantCarte, CarteSelectionnee.Identifiant, StringComparison.OrdinalIgnoreCase) ||
                (cp.Carte != null && string.Equals(cp.Carte.Identifiant, CarteSelectionnee.Identifiant, StringComparison.OrdinalIgnoreCase)));

            EstPossedeeDansGarage = exemplaireQuelconque != null;
            ExemplairePossede = exemplaireQuelconque;
        }
        catch
        {
            EstPossedeeDansGarage = false;
            ExemplairePossede = null;
        }
    }

    private async Task ActualiserOffresEtPossessionAsync()
    {
        if (CarteSelectionnee == null)
            return;

        try
        {
            var offresDeCetteCarte = await serviceApi.RecupererOffresAsync(CarteSelectionnee.Identifiant);
            OffresCarte = new ObservableCollection<Offre>(offresDeCetteCarte);
            AOffresCarte = offresDeCetteCarte.Count > 0;
            await VerifierPossessionServeurAsync();
        }
        catch
        {
            EstEnDirect = serviceApi.EstConnexionEnDirect;
        }
    }

    /// <summary>
    /// Change la période d'historique affichée sur le graphique (5, 10 ou 20 cotations officielles - EF022)
    /// </summary>
    [RelayCommand]
    public async Task ChangerPeriodeAsync(string? texteNombrePoints)
    {
        if (int.TryParse(texteNombrePoints, out int nombrePoints) && nombrePoints > 0)
        {
            PeriodeSelectionnee = nombrePoints;
            await ChargerHistoriqueCoursAsync();
        }
    }

    private void RecalculerEchelleBarresEtBornes(List<PointCotationMarche> points)
    {
        if (points.Count == 0)
            return;

        string devise = CarteSelectionnee?.DeviseCours ?? points.Last().Devise;
        decimal minP = points.Min(p => p.Prix);
        decimal maxP = points.Max(p => p.Prix);
        decimal amplitude = maxP - minP;

        foreach (var point in points)
        {
            point.HauteurBarre = amplitude <= 0m
                ? 54.0
                : Math.Round(24.0 + (double)((point.Prix - minP) / amplitude) * 62.0, 1);
        }

        CoursMinFormate = Carte.FormaterMontant(minP, devise);
        CoursMaxFormate = Carte.FormaterMontant(maxP, devise);
    }

    /// <summary>
    /// Récupère l'historique officiel des cotations (GET /cards/{id}/quotes), les offres de cette carte (GET /cards/{id}/offers)
    /// et les opérations associées (GET /transactions) sans altérer les montants du serveur
    /// </summary>
    [RelayCommand]
    public async Task ChargerHistoriqueCoursAsync()
    {
        if (CarteSelectionnee == null)
            return;

        try
        {
            var points = await serviceApi.RecupererHistoriqueCoursAsync(CarteSelectionnee, PeriodeSelectionnee);
            EstEnDirect = serviceApi.EstConnexionEnDirect;

            RecalculerEchelleBarresEtBornes(points);
            HistoriqueCours = new ObservableCollection<PointCotationMarche>(points);
            NotifierProprietesCotation();

            var offresDeCetteCarte = await serviceApi.RecupererOffresAsync(CarteSelectionnee.Identifiant);
            OffresCarte = new ObservableCollection<Offre>(offresDeCetteCarte);
            AOffresCarte = offresDeCetteCarte.Count > 0;

            await VerifierPossessionServeurAsync();

            if (serviceApi.EstAuthentifie)
            {
                var toutesActivites = await serviceApi.RecupererActivitesAsync();
                string idCible = CarteSelectionnee.Identifiant;
                string nomModele = CarteSelectionnee.Modele ?? "";
                var opsCarte = toutesActivites
                    .Where(a =>
                        (!string.IsNullOrWhiteSpace(a.IdentifiantCarte) && string.Equals(a.IdentifiantCarte, idCible, StringComparison.OrdinalIgnoreCase)) ||
                        (!string.IsNullOrWhiteSpace(nomModele) && (
                            (a.Titre != null && a.Titre.Contains(nomModele, StringComparison.OrdinalIgnoreCase)) ||
                            (a.Description != null && a.Description.Contains(nomModele, StringComparison.OrdinalIgnoreCase)))))
                    .Take(10)
                    .ToList();

                HistoriqueOperationsCarte = new ObservableCollection<TransactionActivite>(opsCarte);
                AOperationsCarte = opsCarte.Count > 0;
            }
        }
        catch
        {
            EstEnDirect = false;
        }
    }

    /// <summary>
    /// Permet d'offrir un exemplaire possédé à un autre membre via POST /gifts avec confirmation explicite (EF060, EF061, RM005, REC12, REC13)
    /// </summary>
    [RelayCommand]
    public async Task OffrirCarteAsync()
    {
        if (ExemplairePossede == null)
            return;

        Page? pageActive = Application.Current?.Windows.Count > 0 ? Application.Current.Windows[0].Page : null;
        if (pageActive == null)
            return;

        if (ExemplairePossede.EstEngageeDansOperation)
        {
            await pageActive.DisplayAlertAsync(
                "Exemplaire engagé",
                "Impossible d'offrir cet exemplaire : il est actuellement engagé dans une offre de vente ou un ordre sur le serveur.",
                "OK");
            return;
        }

        string? destinataireSaisi = await pageActive.DisplayPromptAsync(
            "Offrir cette carte en cadeau",
            $"Saisissez l'identifiant du membre bénéficiaire pour {CarteSelectionnee?.NomComplet} :",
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

        // UX006 et EF060 : confirmation explicite avant envoi irréversible au serveur
        bool confirmer = await pageActive.DisplayAlertAsync(
            "Confirmation irréversible du don",
            $"Confirmez-vous le don définitif de votre exemplaire :\n\n• Carte : {CarteSelectionnee?.NomComplet}\n• Bénéficiaire : {destinataire}\n• Contrepartie : 0,00 € (transfert gratuit)",
            "Confirmer le don",
            "Annuler");

        if (!confirmer)
            return;

        try
        {
            // RM005 : le retrait local n'a lieu qu'après validation effective du serveur
            RecuTransaction recu = await serviceApi.OffrirCarteAsync(ExemplairePossede, destinataire);
            await VerifierPossessionServeurAsync();
            await pageActive.DisplayAlertAsync(
                "Don confirmé par le serveur",
                $"🎁 Transfert enregistré (#{recu.IdentifiantTransaction}).\nLa carte {CarteSelectionnee?.NomComplet} a été transmise à {destinataire}.",
                "OK");
        }
        catch (Exception ex)
        {
            await pageActive.DisplayAlertAsync("Don refusé par le serveur", ex.Message, "OK");
        }
    }

    partial void OnCarteIdChanged(string value)
    {
        if (!string.IsNullOrWhiteSpace(value) && (CarteSelectionnee == null || CarteSelectionnee.Identifiant != value))
        {
            _ = ChargerDetailsAsync(value);
        }
    }

    /// <summary>
    /// Charge la fiche complète depuis GET /cards/{id}
    /// </summary>
    public async Task ChargerDetailsAsync(string? identifiant = null)
    {
        string identifiantCible = identifiant ?? CarteId;
        if (string.IsNullOrWhiteSpace(identifiantCible))
            return;

        EstOccupe = true;
        MessageErreur = "";
        AErreur = false;

        try
        {
            var carteChargee = await serviceApi.RecupererFicheCarteAsync(identifiantCible);
            CarteSelectionnee = carteChargee;
        }
        catch (Exception ex)
        {
            MessageErreur = ex.Message;
            AErreur = true;
        }
        finally
        {
            EstOccupe = false;
        }
    }

    [RelayCommand]
    private async Task ChargerDetails()
    {
        await ChargerDetailsAsync(CarteId);
    }

    /// <summary>
    /// Ouvre la place de marché filtrée sur cette carte (EF024)
    /// </summary>
    [RelayCommand]
    private async Task VoirOffresMarcheAsync()
    {
        if (CarteSelectionnee == null && string.IsNullOrWhiteSpace(CarteId))
            return;

        string identifiant = CarteSelectionnee?.Identifiant ?? CarteId;
        var parametres = new Dictionary<string, object>
        {
            { "identifiantCarte", identifiant },
            { "recherche", CarteSelectionnee?.Modele ?? CarteSelectionnee?.Marque ?? "" }
        };

        if (Shell.Current != null)
        {
            await Shell.Current.GoToAsync("//OngletsPrincipaux/Marche", parametres);
        }
    }

    [RelayCommand]
    private async Task RetourAsync()
    {
        if (Shell.Current != null)
        {
            await Shell.Current.GoToAsync("..");
        }
    }

    #endregion
}
