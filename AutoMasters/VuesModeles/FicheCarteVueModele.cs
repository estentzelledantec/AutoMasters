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
using AutoMasters.Resources.Strings;
using AutoMasters.Services;

namespace AutoMasters.VuesModeles;

/// <summary>
/// ViewModel de la fiche détaillée d'une carte automobile : mise à jour des cours en mémoire,
/// chargement ciblé des offres de cette seule carte et désabonnement propre à la fermeture (EF020 à EF024, RM001, REC03, REC04).
/// </summary>
// [QueryProperty] récupère automatiquement la carte et son identifiant passés lors de la navigation depuis le Catalogue, le Garage ou le Marché
[QueryProperty(nameof(CarteSelectionnee), "carte")]
[QueryProperty(nameof(CarteId), "id")]
public partial class FicheCarteVueModele : ObservableObject
{
    #region Attributs

    // Service API fournissant la fiche, l'historique des cours, les offres et le don de carte
    private readonly IServiceAPI serviceApi;
    private bool ecouteActive;
    // Mémorise la tâche en cours pour éviter de lancer deux chargements identiques en parallèle
    private Task? tacheChargementEnCours;

    // [ObservableProperty] génère la propriété publique liée à la vue XAML
    [ObservableProperty]
    private string carteId = "";

    // [NotifyPropertyChangedFor] met à jour toutes les propriétés calculées de la fiche dès que la carte change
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

    /// <summary>
    /// Constructeur par défaut utilisant ServiceAPI.Instance.
    /// Lié à : ServiceAPI, FicheCartePage.
    /// </summary>
    public FicheCarteVueModele() : this(ServiceAPI.Instance)
    {
    }

    /// <summary>
    /// Initialise la fiche avec le service API injecté, récupère l'état du flux en direct et active les abonnements temps réel.
    /// Lié à : IServiceAPI, ServiceAPI, FicheCartePage.
    /// </summary>
    public FicheCarteVueModele(IServiceAPI? serviceApi)
    {
        this.serviceApi = serviceApi ?? ServiceAPI.Instance;
        EstEnDirect = this.serviceApi.EstConnexionEnDirect;
        ActiverPage();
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

    // Cycle de vie OnAppearing / OnDisappearing (libère les abonnements dès qu'on quitte la fiche) --------------------------------------

    /// <summary>
    /// Abonne la fiche aux événements de cotation en direct et aux modifications du marché lorsque la page est visible.
    /// Liée à : FicheCartePage, IServiceAPI, ServiceAPI.
    /// </summary>
    public void ActiverPage()
    {
        if (!ecouteActive)
        {
            serviceApi.CoursCarteMisAJour += SurCoursCarteMisAJour;
            serviceApi.DonneesMarcheModifiees += SurDonneesMarcheModifiees;
            serviceApi.SessionReinitialisee += ReinitialiserDonneesPrivees;
            ecouteActive = true;
        }
    }

    /// <summary>
    /// Supprime les abonnements aux événements temps réel dès que l'utilisateur quitte la fiche afin d'éviter les appels inutiles.
    /// Liée à : FicheCartePage, IServiceAPI, ServiceAPI.
    /// </summary>
    public void DesactiverPage()
    {
        if (ecouteActive)
        {
            serviceApi.CoursCarteMisAJour -= SurCoursCarteMisAJour;
            serviceApi.DonneesMarcheModifiees -= SurDonneesMarcheModifiees;
            serviceApi.SessionReinitialisee -= ReinitialiserDonneesPrivees;
            ecouteActive = false;
        }
    }

    /// <summary>
    /// Vide les données privées liées au compte (possession, historique personnel et offres) lors d'une déconnexion ou d'un changement de compte.
    /// Liée à : FicheCartePage, Offre, TransactionActivite, CartePossedee.
    /// </summary>
    public void ReinitialiserDonneesPrivees()
    {
        ExemplairePossede = null;
        EstPossedeeDansGarage = false;
        OffresCarte = new ObservableCollection<Offre>();
        HistoriqueOperationsCarte = new ObservableCollection<TransactionActivite>();
        MessageErreur = "";
        AErreur = false;
    }

    // === [4] FICHE CARTE : MISE A JOUR TEMPS REEL DU COURS & COUPURE DE FLUX (Ewenn) ===
    /// <summary>
    /// Applique instantanément une nouvelle cotation reçue par le flux temps réel en mémoire et met à jour les barres du graphique sans appel HTTP (REC03).
    /// Liée à : FicheCartePage, IServiceAPI, ServiceAPI, Carte, PointCotationMarche.
    /// </summary>
    private void SurCoursCarteMisAJour(string identifiantCarte, PointCotationMarche pointRecu)
    {
        // Si aucune carte n'est ouverte ou si l'événement concerne une autre voiture, "return;" sort tout de suite
        // StringComparison.OrdinalIgnoreCase compare l'identifiant sans dépendre de la casse
        if (CarteSelectionnee == null ||
            !string.Equals(CarteSelectionnee.Identifiant, identifiantCarte, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        // Ignore un éventuel événement obsolète arrivé dans le désordre (§17.2)
        // Si le numéro de version reçu est plus vieux que celui déjà affiché, on l'ignore avec "return;"
        if (pointRecu.Version > 0 && CarteSelectionnee.VersionCours > 0 && pointRecu.Version < CarteSelectionnee.VersionCours)
            return;

        CarteSelectionnee.PrixOfficiel = pointRecu.Prix;
        CarteSelectionnee.VariationCours = pointRecu.Variation;
        CarteSelectionnee.DeviseCours = pointRecu.Devise;
        if (pointRecu.Version > 0)
            CarteSelectionnee.VersionCours = pointRecu.Version;

        // Parse la date UTC envoyée par le serveur avec CultureInfo.InvariantCulture puis la formate en heure locale française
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

    /// <summary>
    /// Réagit aux événements généraux du marché en mettant à jour le statut du flux en direct et en rafraîchissant les offres de la carte affichée.
    /// Liée à : FicheCartePage, IServiceAPI, ServiceAPI, Offre.
    /// </summary>
    private void SurDonneesMarcheModifiees()
    {
        EstEnDirect = serviceApi.EstConnexionEnDirect;
        if (CarteSelectionnee != null && !EstOccupe && !serviceApi.EstEnPauseLimitation && EstEnDirect)
        {
            _ = ActualiserOffresEtPossessionAsync();
        }
    }

    /// <summary>
    /// Déclenche les notifications PropertyChanged sur les propriétés calculées liées au prix et à la variation de la carte.
    /// Liée à : FicheCartePage, Carte.
    /// </summary>
    private void NotifierProprietesCotation()
    {
        OnPropertyChanged(nameof(PrixOfficiel));
        OnPropertyChanged(nameof(PrixReelFormate));
        OnPropertyChanged(nameof(VariationCoursFormatee));
        OnPropertyChanged(nameof(EstVariationPositive));
        OnPropertyChanged(nameof(HorodatageCoursFormate));
        OnPropertyChanged(nameof(VersionCoursFormatee));
    }

    /// <summary>
    /// Méthode partielle appelée automatiquement lorsque la propriété CarteSelectionnee change ; lance le chargement de l'historique et des offres.
    /// Liée à : FicheCartePage, Carte, CartePossedee.
    /// </summary>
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
    /// Vérifie dans le portefeuille en cache (GET /portfolio) si l'utilisateur possède un exemplaire de cette carte, en priorisant un exemplaire libre (EF060, EF061).
    /// Liée à : FicheCartePage, IServiceAPI, ServiceAPI, Portefeuille, CartePossedee, Carte.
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
            var portefeuille = await serviceApi.RecupererPortefeuilleAsync(forcerActualisation: false);
            // Requête LINQ : cherche d'abord un exemplaire non engagé dans une vente/ordre pour permettre le don immédiat
            var exemplaireLibre = portefeuille.CartesPossedees.FirstOrDefault(cp =>
                !cp.EstEngageeDansOperation &&
                (string.Equals(cp.IdentifiantCarte, CarteSelectionnee.Identifiant, StringComparison.OrdinalIgnoreCase) ||
                 (cp.Carte != null && string.Equals(cp.Carte.Identifiant, CarteSelectionnee.Identifiant, StringComparison.OrdinalIgnoreCase))));

            // Sinon, récupère n'importe quel exemplaire possédé pour afficher quand même l'indicateur de possession
            var exemplaireQuelconque = exemplaireLibre ?? portefeuille.CartesPossedees.FirstOrDefault(cp =>
                string.Equals(cp.IdentifiantCarte, CarteSelectionnee.Identifiant, StringComparison.OrdinalIgnoreCase) ||
                (cp.Carte != null && string.Equals(cp.Carte.Identifiant, CarteSelectionnee.Identifiant, StringComparison.OrdinalIgnoreCase)));

            EstPossedeeDansGarage = exemplaireQuelconque != null;
            ExemplairePossede = exemplaireQuelconque;
        }
        catch
        {
            // Conserve l'état précédent en cas d'erreur temporaire
        }
    }

    /// <summary>
    /// Actualise uniquement les offres en vente liées à cette carte ainsi que le statut de possession du joueur.
    /// Liée à : FicheCartePage, IServiceAPI, ServiceAPI, Offre, CartePossedee, LimitationDebitApiException.
    /// </summary>
    private async Task ActualiserOffresEtPossessionAsync()
    {
        if (CarteSelectionnee == null || serviceApi.EstEnPauseLimitation)
            return;

        try
        {
            var offresDeCetteCarte = await serviceApi.RecupererOffresAsync(CarteSelectionnee.Identifiant);
            OffresCarte = new ObservableCollection<Offre>(offresDeCetteCarte);
            AOffresCarte = offresDeCetteCarte.Count > 0;
            await VerifierPossessionServeurAsync();
        }
        catch (LimitationDebitApiException ex429)
        {
            MessageErreur = $"⏸️ {ex429.Message}";
            AErreur = true;
        }
        catch
        {
            EstEnDirect = serviceApi.EstConnexionEnDirect;
        }
    }

    /// <summary>
    /// Modifie le nombre de points affichés sur le graphique des cotations (5, 10 ou 20 cotations officielles - EF022) puis recharge l'historique.
    /// Liée à : FicheCartePage, PointCotationMarche, IServiceAPI.
    /// </summary>
    // [RelayCommand] associe les boutons de période (5, 10, 20) du graphique
    [RelayCommand]
    public async Task ChangerPeriodeAsync(string? texteNombrePoints)
    {
        if (int.TryParse(texteNombrePoints, out int nombrePoints) && nombrePoints > 0)
        {
            PeriodeSelectionnee = nombrePoints;
            tacheChargementEnCours = null;
            await ChargerHistoriqueCoursAsync();
        }
    }

    /// <summary>
    /// Calcule les bornes minimale et maximale ainsi que la hauteur proportionnelle de chaque barre du graphique de cotations.
    /// Liée à : FicheCartePage, PointCotationMarche, Carte.
    /// </summary>
    private void RecalculerEchelleBarresEtBornes(List<PointCotationMarche> points)
    {
        if (points.Count == 0)
            return;

        string devise = CarteSelectionnee?.DeviseCours ?? points.Last().Devise;
        // Requêtes LINQ Min / Max : déterminent l'amplitude des prix pour normaliser la hauteur des barres entre 24 et 86 pixels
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
    /// Récupère l'historique officiel des cotations (GET /cards/{id}/quotes) et les offres de cette seule carte (GET /cards/{id}/offers)
    /// en mutualisant les appels simultanés et en conservant les données affichées si HTTP 429 survient.
    /// Liée à : FicheCartePage, IServiceAPI, ServiceAPI, PointCotationMarche, Offre, TransactionActivite.
    /// </summary>
    // [RelayCommand] permet de recharger manuellement les cotations et offres depuis la vue
    [RelayCommand]
    public Task ChargerHistoriqueCoursAsync()
    {
        if (CarteSelectionnee == null)
            return Task.CompletedTask;

        if (tacheChargementEnCours != null && !tacheChargementEnCours.IsCompleted)
            return tacheChargementEnCours;

        tacheChargementEnCours = ChargerHistoriqueCoursInterneAsync();
        return tacheChargementEnCours;
    }

    /// <summary>
    /// Exécute réellement le chargement complet de la fiche : historique des cours, offres actives de la carte, possession et dernières opérations associées.
    /// Liée à : FicheCartePage, IServiceAPI, ServiceAPI, PointCotationMarche, Offre, TransactionActivite, LimitationDebitApiException.
    /// </summary>
    private async Task ChargerHistoriqueCoursInterneAsync()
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

            if (serviceApi.EstAuthentifie && !serviceApi.EstEnPauseLimitation)
            {
                var toutesActivites = await serviceApi.RecupererActivitesAsync();
                string idCible = CarteSelectionnee.Identifiant;
                string nomModele = CarteSelectionnee.Modele ?? "";
                // Requête LINQ : filtre les 10 dernières activités qui mentionnent l'identifiant ou le modèle de cette voiture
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
        catch (LimitationDebitApiException ex429)
        {
            // Conserve HistoriqueCours et OffresCarte déjà affichés
            MessageErreur = $"⏸️ {ex429.Message}";
            AErreur = true;
        }
        catch
        {
            EstEnDirect = false;
        }
    }

    /// <summary>
    /// Permet d'offrir gratuitement un exemplaire possédé de cette carte à un autre joueur via POST /gifts avec saisie du destinataire et confirmation explicite (EF060, EF061, RM005, REC12, REC13).
    /// Liée à : FicheCartePage, IServiceAPI, ServiceAPI, CartePossedee, Carte, RecuTransaction.
    /// </summary>
    // [RelayCommand] relie le bouton "Offrir cette carte" à cette méthode asynchrone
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
            // DisplayAlertAsync affiche une fenêtre d'alerte native pour prévenir que l'exemplaire est bloqué
            await pageActive.DisplayAlertAsync(
                "Exemplaire engagé",
                "Impossible d'offrir cet exemplaire : il est actuellement engagé dans une offre de vente ou un ordre sur le serveur.",
                "OK");
            return;
        }

        // DisplayPromptAsync ouvre une boîte de saisie pour demander l'identifiant du bénéficiaire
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

        // DisplayAlertAsync demande une confirmation explicite car le don est définitif
        bool confirmer = await pageActive.DisplayAlertAsync(
            "Confirmation irréversible du don",
            $"Confirmez-vous le don définitif de votre exemplaire :\n\n• Carte : {CarteSelectionnee?.NomComplet}\n• Bénéficiaire : {destinataire}\n• Contrepartie : 0,00 € (transfert gratuit)",
            "Confirmer le don",
            "Annuler");

        if (!confirmer)
            return;

        try
        {
            RecuTransaction recu = await serviceApi.OffrirCarteAsync(ExemplairePossede, destinataire);
            await VerifierPossessionServeurAsync();
            await pageActive.DisplayAlertAsync(
                "Don confirmé par le serveur",
                $"🎁 Transfert enregistré (#{recu.IdentifiantTransaction}).\nLa carte {CarteSelectionnee?.NomComplet} a été transmise à {destinataire}.",
                "OK");
        }
        catch (Exception ex)
        {
            bool estInconnu =
                ex is LimitationDebitApiException ||
                ex.Message.Contains("joindre le serveur", StringComparison.OrdinalIgnoreCase) ||
                ex.Message.Contains("temporairement indisponible", StringComparison.OrdinalIgnoreCase) ||
                ex.Message.Contains("résultat inconnu", StringComparison.OrdinalIgnoreCase);

            string titre = estInconnu ? TextesApplication.TitreResultatInconnu : "Don refusé par le serveur";
            string detail = estInconnu ? $"❓ Résultat inconnu : {ex.Message}" : $"✕ Refus serveur : {ex.Message}";
            await pageActive.DisplayAlertAsync(titre, detail, "OK");
        }
    }

    /// <summary>
    /// Méthode partielle appelée automatiquement lorsque CarteId est renseigné par la navigation ; déclenche le chargement de la fiche si l'objet Carte n'est pas déjà chargé.
    /// Liée à : FicheCartePage, Carte.
    /// </summary>
    partial void OnCarteIdChanged(string value)
    {
        if (!string.IsNullOrWhiteSpace(value) && (CarteSelectionnee == null || CarteSelectionnee.Identifiant != value))
        {
            _ = ChargerDetailsAsync(value);
        }
    }

    /// <summary>
    /// Récupère la fiche complète d'une carte sur le serveur à partir de son identifiant.
    /// Liée à : FicheCartePage, IServiceAPI, ServiceAPI, Carte, LimitationDebitApiException.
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
        catch (LimitationDebitApiException ex429)
        {
            MessageErreur = $"⏸️ {ex429.Message}";
            AErreur = true;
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

    /// <summary>
    /// Commande permettant de recharger les informations de la carte courante en cas d'erreur de chargement.
    /// Liée à : FicheCartePage, IServiceAPI.
    /// </summary>
    // [RelayCommand] génère ChargerDetailsCommand pour le bouton de réessai
    [RelayCommand]
    private async Task ChargerDetails()
    {
        await ChargerDetailsAsync(CarteId);
    }

    /// <summary>
    /// Ouvre l'onglet Marché en filtrant directement les offres sur la voiture actuellement affichée.
    /// Liée à : FicheCartePage, MarchePage, MarcheVueModele, Carte.
    /// </summary>
    // [RelayCommand] relie le bouton "Voir sur le marché" à la navigation Shell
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
            // Shell.Current.GoToAsync bascule vers l'onglet Marché en transmettant les filtres via un dictionnaire
            await Shell.Current.GoToAsync("//OngletsPrincipaux/Marche", parametres);
        }
    }

    /// <summary>
    /// Ferme la fiche véhicule et revient à la page précédente dans la pile de navigation.
    /// Liée à : FicheCartePage, CataloguePage, GaragePage, MarchePage.
    /// </summary>
    // [RelayCommand] relie le bouton Retour de la vue
    [RelayCommand]
    private async Task RetourAsync()
    {
        if (Shell.Current != null)
        {
            // Shell.Current.GoToAsync("..") revient à l'écran précédent
            await Shell.Current.GoToAsync("..");
        }
    }

    #endregion
}
