using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AutoMasters.Modeles;
using AutoMasters.Resources.Strings;
using AutoMasters.Services;
using AutoMasters.Vues;
using Microsoft.Maui.Controls;

namespace AutoMasters.VuesModeles;

/// <summary>
/// ViewModel de la place de marché : chargement des offres à la demande par petit lot affiché (max 8 cartes, concurrence limitée à 3),
/// mise à jour des cours en mémoire, respect strict de HTTP 429 Retry-After et conservation des données affichées (EF030 à EF034, RM004 à RM006, REC05 à REC08).
/// </summary>
// [QueryProperty] récupère les filtres éventuellement transmis lors de la navigation depuis FicheCartePage
[QueryProperty(nameof(TexteRecherche), "recherche")]
[QueryProperty(nameof(IdentifiantCarteFiltre), "identifiantCarte")]
public partial class MarcheVueModele : ObservableObject
{
    #region Attributs

    /// <summary>
    /// Nombre maximal de cartes du catalogue dont on charge les offres à la demande par page (évite tout balayage des 300 cartes).
    /// </summary>
    public const int TailleLotCartesMarche = ServiceAPI.TailleLotOffresALaDemande;

    public const int TaillePage = 14;

    // Service API utilisé pour consulter les offres, acheter, réserver ou gérer les ventes
    private readonly IServiceAPI serviceApi;
    // Dictionnaire conservant une clé d'idempotence (UUID) par offre pour éviter les doubles achats en cas de relance réseau
    private readonly Dictionary<string, string> clesIdempotenceParOffre = new(StringComparer.OrdinalIgnoreCase);
    // CancellationTokenSource sert à stopper le minuteur des réservations et à annuler les recherches clavier trop rapprochées
    private CancellationTokenSource? sourceMinuteurReservations;
    private CancellationTokenSource? sourceRechercheDifferee;
    private bool ecouteActive;
    private bool rechargementEnAttente;
    private bool resynchronisationExpirationEnCours;
    private string dernierCompteAffiche = "";
    private List<Carte> cartesCatalogueFiltrees = new List<Carte>();

    // [ObservableProperty] crée la propriété observable liée à la liste d'offres et [NotifyPropertyChangedFor] met à jour les états dérivés
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Offres))]
    [NotifyPropertyChangedFor(nameof(AucuneOffreAffichee))]
    private ObservableCollection<Offre> offresFiltrees = new ObservableCollection<Offre>();

    [ObservableProperty]
    private string resumeSelectionPage = "";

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
    private string texteRecherche = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AFiltreCarteSpecifique))]
    private string identifiantCarteFiltre = "";

    [ObservableProperty]
    private string filtreRarete = "TOUTES";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LibelleOffresActives))]
    private int nombreOffresActives;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SoldeFormate))]
    [NotifyPropertyChangedFor(nameof(SoldeCompletFormate))]
    private decimal soldeUtilisateur;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SoldeFormate))]
    [NotifyPropertyChangedFor(nameof(SoldeCompletFormate))]
    private string devisePortefeuille = "EUR";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AUnMessage))]
    private string message = "";

    [ObservableProperty]
    private RecuTransaction? dernierRecuTransaction;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LibelleFluxDirect))]
    private bool estEnDirect = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EstDisponible))]
    [NotifyPropertyChangedFor(nameof(AucuneOffreAffichee))]
    private bool estOccupe;

    [ObservableProperty]
    private bool estEnActualisation;

    #endregion

    #region Constructeurs

    /// <summary>
    /// Constructeur par défaut utilisant ServiceAPI.Instance sans lancement automatique du chargement.
    /// Lié à : ServiceAPI, MarchePage.
    /// </summary>
    public MarcheVueModele() : this(ServiceAPI.Instance, chargerAuDemarrage: false)
    {
    }

    /// <summary>
    /// Initialise le ViewModel du marché avec le service API injecté et récupère l'état initial du flux en direct.
    /// Lié à : IServiceAPI, ServiceAPI, MarchePage.
    /// </summary>
    public MarcheVueModele(IServiceAPI? serviceApi, bool chargerAuDemarrage = false)
    {
        this.serviceApi = serviceApi ?? ServiceAPI.Instance;
        EstEnDirect = this.serviceApi.EstConnexionEnDirect;
        // Purge immédiate des offres, clés d'idempotence et solde dès que le compte change ou se déconnecte
        this.serviceApi.SessionReinitialisee += ReinitialiserAffichagePrive;

        if (chargerAuDemarrage)
        {
            _ = ChargerOffresAsync();
        }
    }

    #endregion

    #region Getter/Setter

    public bool EstDisponible => !EstOccupe;

    public bool AucuneOffreAffichee => !EstOccupe && OffresFiltrees.Count == 0;

    public bool AUnMessage => !string.IsNullOrWhiteSpace(Message);

    public bool AFiltreCarteSpecifique => !string.IsNullOrWhiteSpace(IdentifiantCarteFiltre);

    public ObservableCollection<Offre> Offres => OffresFiltrees;

    public string SoldeFormate => Carte.FormaterMontant(SoldeUtilisateur, DevisePortefeuille);

    public string SoldeCompletFormate => $"Solde : {SoldeFormate}";

    public string LibelleOffresActives => NombreOffresActives <= 1
        ? $"{NombreOffresActives} offre active sur la sélection affichée"
        : $"{NombreOffresActives} offres actives sur la sélection affichée";

    public string LibelleFluxDirect => EstEnDirect ? "EN DIRECT" : "HORS LIGNE";

    public bool PeutAllerPagePrecedente => PageActuelle > 1;

    public bool PeutAllerPageSuivante => PageActuelle < NombreTotalPages;

    public bool AfficherPagination => NombreTotalPages > 1;

    public string LibellePagination => $"Page {PageActuelle} / {NombreTotalPages}";

    #endregion

    #region Methodes

    // Cycle de vie OnAppearing / OnDisappearing (zéro rechargement ni minuteur en arrière-plan) --------------------------------------

    /// <summary>
    /// Active la page Marché à son ouverture : purge l'état si le compte a changé, s'abonne aux événements temps réel, démarre le suivi des réservations et charge les offres de la tranche courante.
    /// Liée à : MarchePage, IServiceAPI, ServiceAPI, Offre.
    /// </summary>
    public async Task ActiverPageAsync()
    {
        string compteCourant = serviceApi.UtilisateurConnecte ?? "";
        // StringComparison.OrdinalIgnoreCase vérifie si l'utilisateur connecté a changé sans sensibilité à la casse
        if (!string.Equals(dernierCompteAffiche, compteCourant, StringComparison.OrdinalIgnoreCase))
        {
            ReinitialiserAffichagePrive();
            dernierCompteAffiche = compteCourant;
        }

        if (!ecouteActive)
        {
            serviceApi.DonneesMarcheModifiees += SurDonneesMarcheModifiees;
            serviceApi.CoursCarteMisAJour += SurCoursCarteMisAJourEnMemoire;
            ecouteActive = true;
        }

        DemarrerMinuteurReservations();
        await ChargerOffresInterneAsync(forcerActualisation: false, reinitialiserPage: false);
    }

    /// <summary>
    /// Coupe les abonnements aux événements serveur, stoppe le minuteur des réservations et annule toute recherche en attente lorsque la page disparaît.
    /// Liée à : MarchePage, IServiceAPI, ServiceAPI.
    /// </summary>
    public void DesactiverPage()
    {
        if (ecouteActive)
        {
            serviceApi.DonneesMarcheModifiees -= SurDonneesMarcheModifiees;
            serviceApi.CoursCarteMisAJour -= SurCoursCarteMisAJourEnMemoire;
            ecouteActive = false;
        }

        ArreterMinuteurReservations();
        sourceRechercheDifferee?.Cancel();
        sourceRechercheDifferee?.Dispose();
        sourceRechercheDifferee = null;
    }

    /// <summary>
    /// Efface les offres affichées, les clés d'idempotence, le solde et les compteurs de pagination (notamment après changement de compte).
    /// Liée à : MarchePage, Offre, Carte, RecuTransaction.
    /// </summary>
    public void ReinitialiserAffichagePrive()
    {
        dernierCompteAffiche = "";
        clesIdempotenceParOffre.Clear();
        OffresFiltrees = new ObservableCollection<Offre>();
        cartesCatalogueFiltrees.Clear();
        NombreOffresActives = 0;
        SoldeUtilisateur = 0m;
        DernierRecuTransaction = null;
        IdentifiantCarteFiltre = "";
        TexteRecherche = "";
        FiltreRarete = "TOUTES";
        PageActuelle = 1;
        NombreTotalPages = 1;
        SaisiePage = "1";
        Message = "";
    }

    /// <summary>
    /// Réagit aux événements de modification du marché reçus du serveur en actualisant la tranche affichée si aucune limite HTTP 429 n'est active.
    /// Liée à : MarchePage, IServiceAPI, ServiceAPI.
    /// </summary>
    private void SurDonneesMarcheModifiees()
    {
        EstEnDirect = serviceApi.EstConnexionEnDirect;
        if (!serviceApi.EstAuthentifie)
        {
            ReinitialiserAffichagePrive();
            return;
        }

        if (!serviceApi.EstEnPauseLimitation && !serviceApi.EstEnArrierePlan && EstEnDirect)
        {
            _ = ChargerOffresInterneAsync(forcerActualisation: false, reinitialiserPage: false);
        }
    }

    /// <summary>
    /// Met à jour les cours de référence des offres visibles uniquement en mémoire sur réception d'un événement quote.updated, sans aucune requête HTTP.
    /// Liée à : MarchePage, IServiceAPI, Offre, Carte, PointCotationMarche.
    /// </summary>
    private void SurCoursCarteMisAJourEnMemoire(string identifiantCarte, PointCotationMarche point)
    {
        EstEnDirect = true;
        foreach (var offre in OffresFiltrees)
        {
            if (string.Equals(offre.IdentifiantCarte, identifiantCarte, StringComparison.OrdinalIgnoreCase) ||
                (offre.Carte != null && string.Equals(offre.Carte.Identifiant, identifiantCarte, StringComparison.OrdinalIgnoreCase)))
            {
                if (offre.Carte != null)
                {
                    offre.Carte.PrixOfficiel = point.Prix;
                    offre.Carte.VariationCours = point.Variation;
                }
                offre.ActualiserAffichageOffre();
            }
        }
    }

    // Compte à rebours local 1s des réservations (arrêté dès que la page disparaît) --------------------------------------

    /// <summary>
    /// Démarre une boucle locale cadencée à 1 seconde pour actualiser les comptes à rebours des offres réservées.
    /// Liée à : MarchePage, Offre.
    /// </summary>
    private void DemarrerMinuteurReservations()
    {
        if (sourceMinuteurReservations != null || Application.Current == null)
            return;

        // CancellationTokenSource permet d'arrêter proprement la tâche dès qu'on quitte l'écran
        var cts = new CancellationTokenSource();
        sourceMinuteurReservations = cts;
        CancellationToken jeton = cts.Token;

        _ = Task.Run(async () =>
        {
            while (!jeton.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(1000, jeton);
                    if (jeton.IsCancellationRequested)
                        break;

                    // Dispatcher.Dispatch renvoie la mise à jour visuelle sur le thread principal de l'interface
                    Application.Current?.Dispatcher?.Dispatch(VerifierCompteursReservations);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }, jeton);
    }

    /// <summary>
    /// Stoppe et libère le minuteur local des réservations.
    /// Liée à : MarchePage.
    /// </summary>
    private void ArreterMinuteurReservations()
    {
        sourceMinuteurReservations?.Cancel();
        sourceMinuteurReservations?.Dispose();
        sourceMinuteurReservations = null;
    }

    /// <summary>
    /// Rafraîchit le temps restant de chaque offre réservée affichée et déclenche une resynchronisation serveur si une réservation vient d'expirer (REC08).
    /// Liée à : MarchePage, Offre, IServiceAPI.
    /// </summary>
    public void VerifierCompteursReservations()
    {
        bool expirationDetectee = false;
        foreach (var offre in OffresFiltrees.ToList())
        {
            offre.ActualiserAffichageOffre();
            if (offre.ReservationEstExpiree)
            {
                expirationDetectee = true;
            }
        }

        if (expirationDetectee && !resynchronisationExpirationEnCours && !serviceApi.EstEnPauseLimitation)
        {
            resynchronisationExpirationEnCours = true;
            _ = ResynchroniserApresExpirationAsync();
        }
    }

    /// <summary>
    /// Relance un chargement forcé des offres une fois qu'une réservation est arrivée à expiration afin de libérer son statut dans l'interface.
    /// Liée à : MarchePage, IServiceAPI, Offre.
    /// </summary>
    private async Task ResynchroniserApresExpirationAsync()
    {
        try
        {
            await ChargerOffresInterneAsync(forcerActualisation: true, reinitialiserPage: false);
        }
        finally
        {
            resynchronisationExpirationEnCours = false;
        }
    }

    // Recherche et filtrage à la demande (sans balayer tout le catalogue) --------------------------------------

    /// <summary>
    /// Méthode partielle appelée automatiquement lorsque TexteRecherche est modifié ; planifie un chargement différé pour éviter d'envoyer une requête par lettre.
    /// Liée à : MarchePage, Offre.
    /// </summary>
    partial void OnTexteRechercheChanged(string value)
    {
        PlanifierChargementFiltreDiffere();
    }

    /// <summary>
    /// Méthode partielle déclenchée automatiquement lorsqu'un filtre sur une carte précise est appliqué (par exemple depuis FicheCartePage).
    /// Liée à : MarchePage, FicheCarteVueModele, Offre.
    /// </summary>
    partial void OnIdentifiantCarteFiltreChanged(string value)
    {
        PageActuelle = 1;
        SaisiePage = "1";
        if (ecouteActive)
        {
            _ = ChargerOffresInterneAsync(forcerActualisation: false, reinitialiserPage: true);
        }
    }

    /// <summary>
    /// Méthode partielle déclenchée automatiquement lorsqu'une rareté est choisie pour filtrer les offres du marché.
    /// Liée à : MarchePage, Offre.
    /// </summary>
    partial void OnFiltreRareteChanged(string value)
    {
        PageActuelle = 1;
        SaisiePage = "1";
        if (ecouteActive)
        {
            _ = ChargerOffresInterneAsync(forcerActualisation: false, reinitialiserPage: true);
        }
    }

    /// <summary>
    /// Applique un délai anti-rebond de 300 ms avant de recharger les offres suite à une saisie dans la barre de recherche.
    /// Liée à : MarchePage, Offre.
    /// </summary>
    private void PlanifierChargementFiltreDiffere()
    {
        if (!ecouteActive)
            return;

        // CancellationTokenSource annule le précédent délai si l'utilisateur continue de taper
        sourceRechercheDifferee?.Cancel();
        sourceRechercheDifferee?.Dispose();
        var cts = new CancellationTokenSource();
        sourceRechercheDifferee = cts;
        CancellationToken jeton = cts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(300, jeton);
                if (!jeton.IsCancellationRequested)
                {
                    if (Application.Current?.Dispatcher != null)
                    {
                        // Dispatcher.Dispatch bascule sur le thread UI avant de lancer le chargement
                        Application.Current.Dispatcher.Dispatch(() =>
                            _ = ChargerOffresInterneAsync(forcerActualisation: false, reinitialiserPage: true));
                    }
                    else
                    {
                        await ChargerOffresInterneAsync(forcerActualisation: false, reinitialiserPage: true);
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
        }, jeton);
    }

    /// <summary>
    /// Efface le filtre spécifique de carte ainsi que la recherche texte puis recharge la première page du marché.
    /// Liée à : MarchePage, Offre.
    /// </summary>
    // [RelayCommand] relie le bouton de suppression du filtre de carte
    [RelayCommand]
    public async Task EffacerFiltreCarteAsync()
    {
        IdentifiantCarteFiltre = "";
        TexteRecherche = "";
        PageActuelle = 1;
        SaisiePage = "1";
        await ChargerOffresInterneAsync(forcerActualisation: false, reinitialiserPage: true);
    }

    /// <summary>
    /// Charge à la demande les offres pour le petit lot de cartes correspondant à la page courante (max 8 cartes, concurrence max 3).
    /// Liée à : MarchePage, IServiceAPI, ServiceAPI, Offre, Carte.
    /// </summary>
    // [RelayCommand] expose ChargerOffresCommand au XAML
    [RelayCommand]
    public Task ChargerOffresAsync()
    {
        return ChargerOffresInterneAsync(forcerActualisation: false, reinitialiserPage: false);
    }

    /// <summary>
    /// Force le rechargement manuel des offres depuis le serveur lors d'un geste Pull-to-Refresh de l'utilisateur.
    /// Liée à : MarchePage, IServiceAPI, Offre.
    /// </summary>
    // [RelayCommand] relie RefreshView à un rechargement forcé
    [RelayCommand]
    public Task ActualiserOffresAsync()
    {
        return ChargerOffresInterneAsync(forcerActualisation: true, reinitialiserPage: false);
    }

    /// <summary>
    /// Coordonne le chargement complet du marché : récupération du catalogue et du solde, sélection d'un lot de 8 cartes maximum, récupération des offres puis gestion des erreurs ou de HTTP 429.
    /// Liée à : MarchePage, IServiceAPI, ServiceAPI, Carte, Offre, Portefeuille, LimitationDebitApiException.
    /// </summary>
    private async Task ChargerOffresInterneAsync(bool forcerActualisation, bool reinitialiserPage)
    {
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

            // 1. Récupère le catalogue partagé (mis en cache 60 s entre Catalogue, Marché et Ordres)
            var catalogue = await serviceApi.RecupererCatalogueAsync();
            cartesCatalogueFiltrees = FiltrerCartesCatalogue(catalogue);

            // Synchronise aussi le portefeuille (cache 10 s) pour disposer du solde réel et des cartes possédées sur la page 1
            if (serviceApi.EstAuthentifie)
            {
                try
                {
                    var portefeuille = await serviceApi.RecupererPortefeuilleAsync(forcerActualisation: false);
                    SoldeUtilisateur = portefeuille.Solde;
                    DevisePortefeuille = portefeuille.Devise;
                }
                catch
                {
                    // Conserve le dernier solde affiché si la lecture du portefeuille échoue isolément
                }
            }

            NombreTotalPages = cartesCatalogueFiltrees.Count == 0
                ? 1
                : (int)Math.Ceiling((double)cartesCatalogueFiltrees.Count / TailleLotCartesMarche);

            PageActuelle = reinitialiserPage ? 1 : Math.Clamp(PageActuelle, 1, NombreTotalPages);
            SaisiePage = PageActuelle.ToString();

            // 2. Sélectionne uniquement le petit lot de cartes correspondant à la page courante (max 8 cartes !)
            var idsCibles = DeterminerLotCartesPageCourante();
            MettreAJourResumeSelection(idsCibles);

            // 3. Charge les offres uniquement pour ce petit lot avec concurrence limitée à 3 et arrêt immédiat sur 429
            var offresLot = idsCibles.Count > 0
                ? await serviceApi.RecupererOffresCartesAsync(idsCibles, forcerActualisation)
                : new List<Offre>();

            var offresTriees = FiltrerOffresSelonCriteres(offresLot);
            foreach (var offre in offresTriees)
            {
                offre.ActualiserAffichageOffre();
            }

            OffresFiltrees = new ObservableCollection<Offre>(offresTriees);
            NombreOffresActives = offresTriees.Count;
            EstEnDirect = serviceApi.EstConnexionEnDirect;

            if (!serviceApi.EstEnPauseLimitation && Message.StartsWith("⏸️", StringComparison.Ordinal))
            {
                Message = "";
            }
        }
        catch (LimitationDebitApiException ex429)
        {
            // Conserve les offres déjà affichées (ou restaure le dernier cache connu) sans jamais vider l'écran
            RestaurerOffresConnuesSiEcranVide();
            Message = $"⏸️ {ex429.Message}";
        }
        catch (Exception ex)
        {
            EstEnDirect = serviceApi.EstConnexionEnDirect;
            RestaurerOffresConnuesSiEcranVide();
            Message = OffresFiltrees.Count > 0
                ? $"⚠️ Actualisation temporairement suspendue (données précédentes conservées) : {ex.Message}"
                : $"Impossible de rafraîchir le marché : {ex.Message}";
        }
        finally
        {
            EstOccupe = false;
            EstEnActualisation = false;
            if (rechargementEnAttente && !serviceApi.EstEnPauseLimitation)
            {
                rechargementEnAttente = false;
                _ = ChargerOffresInterneAsync(forcerActualisation: false, reinitialiserPage: false);
            }
        }
    }

    /// <summary>
    /// Construit le texte récapitulatif indiquant quels véhicules sont interrogés sur la page courante du marché.
    /// Liée à : MarchePage, Carte.
    /// </summary>
    private void MettreAJourResumeSelection(List<string> idsCibles)
    {
        if (idsCibles.Count == 0)
        {
            ResumeSelectionPage = "Aucun véhicule ne correspond à votre filtre actuel.";
            return;
        }

        // Requête LINQ : associe chaque identifiant de carte à son nom "Marque Modèle" sans doublon
        var noms = idsCibles
            .Select(id => cartesCatalogueFiltrees.FirstOrDefault(c => string.Equals(c.Identifiant, id, StringComparison.OrdinalIgnoreCase)))
            .Where(c => c != null)
            .Select(c => $"{c!.Marque} {c.Modele}")
            .Distinct()
            .ToList();

        ResumeSelectionPage = noms.Count > 0
            ? $"Véhicules vérifiés (page {PageActuelle}/{NombreTotalPages}) : {string.Join(" · ", noms)}"
            : $"Tranche de {idsCibles.Count} véhicule(s) vérifiée(s) (page {PageActuelle}/{NombreTotalPages})";
    }

    /// <summary>
    /// Filtre la liste des cartes du catalogue selon l'identifiant ciblé, la recherche texte et la rareté choisie.
    /// Liée à : MarchePage, Carte.
    /// </summary>
    private List<Carte> FiltrerCartesCatalogue(IEnumerable<Carte>? source)
    {
        IEnumerable<Carte> requete = source ?? Enumerable.Empty<Carte>();

        if (!string.IsNullOrWhiteSpace(IdentifiantCarteFiltre))
        {
            requete = requete.Where(c => string.Equals(c.Identifiant, IdentifiantCarteFiltre, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(TexteRecherche))
        {
            string recherchePropre = TexteRecherche.Trim();
            // Requête LINQ + StringComparison.OrdinalIgnoreCase : recherche dans la marque, le modèle ou la variante
            requete = requete.Where(c =>
                (!string.IsNullOrEmpty(c.Marque) && c.Marque.Contains(recherchePropre, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrEmpty(c.Modele) && c.Modele.Contains(recherchePropre, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrEmpty(c.Variante) && c.Variante.Contains(recherchePropre, StringComparison.OrdinalIgnoreCase)));
        }

        if (!string.IsNullOrWhiteSpace(FiltreRarete) && !FiltreRarete.Equals("TOUTES", StringComparison.OrdinalIgnoreCase))
        {
            requete = requete.Where(c => string.Equals(c.Rarete, FiltreRarete, StringComparison.OrdinalIgnoreCase));
        }

        return requete.ToList();
    }

    /// <summary>
    /// Sélectionne au maximum 8 identifiants de cartes à interroger pour la page courante, en priorisant sur la page 1 les cartes ayant une activité marché connue ou présentes dans le portefeuille.
    /// Liée à : MarchePage, IServiceAPI, ServiceAPI, Carte, Offre.
    /// </summary>
    private List<string> DeterminerLotCartesPageCourante()
    {
        if (!string.IsNullOrWhiteSpace(IdentifiantCarteFiltre))
        {
            return new List<string> { IdentifiantCarteFiltre.Trim() };
        }

        var idsLot = new List<string>();
        // HashSet avec StringComparer.OrdinalIgnoreCase garantit l'unicité des identifiants en temps constant O(1)
        var dejaPresents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Sur la 1ère page, privilégie d'abord les cartes publiques ayant récemment eu une offre ou une réservation
        // (ex: offre publiée par Bob avant connexion de Charlie, ou événement SignalR offer.updated) tout en restant plafonné à 8 cartes max
        if (PageActuelle == 1)
        {
            var idsFiltresDisponibles = new HashSet<string>(
                cartesCatalogueFiltrees.Select(c => c.Identifiant),
                StringComparer.OrdinalIgnoreCase);

            foreach (string idCarteActive in serviceApi.ObtenirCartesAvecActiviteMarcheConnue())
            {
                if (!string.IsNullOrWhiteSpace(idCarteActive) &&
                    idsFiltresDisponibles.Contains(idCarteActive) &&
                    dejaPresents.Add(idCarteActive))
                {
                    idsLot.Add(idCarteActive);
                    if (idsLot.Count >= TailleLotCartesMarche)
                        return idsLot;
                }
            }

            // Puis priorise les modèles présents dans le portefeuille du joueur (ex: Ferrari F40, Porsche 959...)
            // afin que les offres actives sur ses modèles et ceux des autres joueurs s'affichent immédiatement dès la page 1
            foreach (string idCartePortefeuille in serviceApi.ObtenirCartesPortefeuilleEnCache())
            {
                if (!string.IsNullOrWhiteSpace(idCartePortefeuille) &&
                    idsFiltresDisponibles.Contains(idCartePortefeuille) &&
                    dejaPresents.Add(idCartePortefeuille))
                {
                    idsLot.Add(idCartePortefeuille);
                    if (idsLot.Count >= TailleLotCartesMarche)
                        return idsLot;
                }
            }

            foreach (var offreConnue in serviceApi.ObtenirDernieresOffresConnues())
            {
                if (!string.IsNullOrWhiteSpace(offreConnue.IdentifiantCarte) &&
                    idsFiltresDisponibles.Contains(offreConnue.IdentifiantCarte) &&
                    dejaPresents.Add(offreConnue.IdentifiantCarte))
                {
                    idsLot.Add(offreConnue.IdentifiantCarte);
                    if (idsLot.Count >= TailleLotCartesMarche)
                        return idsLot;
                }
            }
        }

        int indexDepart = (PageActuelle - 1) * TailleLotCartesMarche;
        foreach (var carte in cartesCatalogueFiltrees.Skip(indexDepart))
        {
            if (!string.IsNullOrWhiteSpace(carte.Identifiant) && dejaPresents.Add(carte.Identifiant))
            {
                idsLot.Add(carte.Identifiant);
                if (idsLot.Count >= TailleLotCartesMarche)
                    break;
            }
        }

        return idsLot;
    }

    /// <summary>
    /// Filtre une liste d'offres selon la carte ciblée, la recherche texte et la rareté active.
    /// Liée à : MarchePage, Offre, Carte.
    /// </summary>
    private List<Offre> FiltrerOffresSelonCriteres(IEnumerable<Offre> source)
    {
        IEnumerable<Offre> requete = source;

        if (!string.IsNullOrWhiteSpace(IdentifiantCarteFiltre))
        {
            requete = requete.Where(o =>
                string.Equals(o.IdentifiantCarte, IdentifiantCarteFiltre, StringComparison.OrdinalIgnoreCase) ||
                (o.Carte != null && string.Equals(o.Carte.Identifiant, IdentifiantCarteFiltre, StringComparison.OrdinalIgnoreCase)));
        }

        if (!string.IsNullOrWhiteSpace(TexteRecherche))
        {
            string recherchePropre = TexteRecherche.Trim();
            requete = requete.Where(o =>
                (!string.IsNullOrEmpty(o.Carte?.Marque) && o.Carte.Marque.Contains(recherchePropre, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrEmpty(o.Carte?.Modele) && o.Carte.Modele.Contains(recherchePropre, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrEmpty(o.Carte?.Variante) && o.Carte.Variante.Contains(recherchePropre, StringComparison.OrdinalIgnoreCase)));
        }

        if (!string.IsNullOrWhiteSpace(FiltreRarete) && !FiltreRarete.Equals("TOUTES", StringComparison.OrdinalIgnoreCase))
        {
            requete = requete.Where(o =>
                o.Carte != null && string.Equals(o.Carte.Rarete, FiltreRarete, StringComparison.OrdinalIgnoreCase));
        }

        return requete.ToList();
    }

    /// <summary>
    /// Restaure les dernières offres connues en cache si l'écran est vide suite à une panne réseau ou une limitation HTTP 429.
    /// Liée à : MarchePage, IServiceAPI, Offre.
    /// </summary>
    private void RestaurerOffresConnuesSiEcranVide()
    {
        if (OffresFiltrees.Count > 0)
            return;

        var connues = FiltrerOffresSelonCriteres(serviceApi.ObtenirDernieresOffresConnues());
        if (connues.Count > 0)
        {
            OffresFiltrees = new ObservableCollection<Offre>(connues);
            NombreOffresActives = connues.Count;
        }
    }

    /// <summary>
    /// Relance immédiatement le chargement des offres filtrées en revenant à la page 1.
    /// Liée à : MarchePage, Offre.
    /// </summary>
    // [RelayCommand] relie la validation des filtres ou de la barre de recherche
    [RelayCommand]
    public Task AppliquerFiltresAsync()
    {
        return ChargerOffresInterneAsync(forcerActualisation: false, reinitialiserPage: true);
    }

    /// <summary>
    /// Valide le numéro de page saisi manuellement en le bornant entre 1 et NombreTotalPages puis charge le lot correspondant.
    /// Liée à : MarchePage, Offre.
    /// </summary>
    // [RelayCommand] relie la validation du champ de saisie de page
    [RelayCommand]
    public async Task AllerAPageAsync()
    {
        if (int.TryParse(SaisiePage?.Trim(), out int numeroPage))
        {
            // Math.Clamp borne la page saisie dans l'intervalle valide
            PageActuelle = Math.Clamp(numeroPage, 1, NombreTotalPages);
            SaisiePage = PageActuelle.ToString();
            await ChargerOffresInterneAsync(forcerActualisation: false, reinitialiserPage: false);
        }
        else
        {
            SaisiePage = PageActuelle.ToString();
        }
    }

    /// <summary>
    /// Charge la page suivante de véhicules du marché si d'autres tranches existent.
    /// Liée à : MarchePage, Offre.
    /// </summary>
    // [RelayCommand] associe le bouton "Page suivante"
    [RelayCommand]
    public async Task PageSuivanteAsync()
    {
        if (PageActuelle < NombreTotalPages)
        {
            PageActuelle += 1;
            SaisiePage = PageActuelle.ToString();
            await ChargerOffresInterneAsync(forcerActualisation: false, reinitialiserPage: false);
        }
    }

    /// <summary>
    /// Revient à la page précédente de véhicules du marché si l'utilisateur n'est pas déjà en page 1.
    /// Liée à : MarchePage, Offre.
    /// </summary>
    // [RelayCommand] associe le bouton "Page précédente"
    [RelayCommand]
    public async Task PagePrecedenteAsync()
    {
        if (PageActuelle > 1)
        {
            PageActuelle -= 1;
            SaisiePage = PageActuelle.ToString();
            await ChargerOffresInterneAsync(forcerActualisation: false, reinitialiserPage: false);
        }
    }

    /// <summary>
    /// Applique un filtre de rareté sur les offres du marché et déclenche le chargement si la page n'était pas déjà en écoute active.
    /// Liée à : MarchePage, Offre.
    /// </summary>
    // [RelayCommand] relie les boutons de filtrage par rareté
    [RelayCommand]
    public async Task DefinirFiltreRareteAsync(string rarete)
    {
        FiltreRarete = rarete ?? "TOUTES";
        if (!ecouteActive)
        {
            await ChargerOffresInterneAsync(forcerActualisation: false, reinitialiserPage: true);
        }
    }

    // Opérations d'achat, réservation et gestion vendeur validées par le serveur --------------------------------------

    /// <summary>
    /// Retourne ou crée une clé d'idempotence (UUID) stable pour une offre donnée afin de sécuriser les tentatives d'achat en cas d'erreur réseau (RM006).
    /// Liée à : Offre, IServiceAPI, MarchePage.
    /// </summary>
    public string ObtenirCleIdempotenceOffre(string identifiantOffre)
    {
        if (!clesIdempotenceParOffre.TryGetValue(identifiantOffre, out string? cle) || string.IsNullOrWhiteSpace(cle))
        {
            // Guid.NewGuid() génère un identifiant unique utilisé comme en-tête HTTP Idempotency-Key
            cle = Guid.NewGuid().ToString();
            clesIdempotenceParOffre[identifiantOffre] = cle;
        }
        return cle;
    }

    /// <summary>
    /// Détermine si la clé d'idempotence d'un achat doit être conservée après une exception (vrai pour une limitation 429 ou une perte réseau, faux pour un refus définitif).
    /// Liée à : LimitationDebitApiException, MarchePage.
    /// </summary>
    private static bool DoitConserverCleIdempotenceApresErreur(Exception ex)
    {
        if (ex is LimitationDebitApiException)
            return true;

        string msg = ex.Message ?? "";
        return msg.Contains("joindre le serveur", StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("temporairement indisponible", StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("résultat inconnu", StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("statut non final", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Exécute un achat immédiat via POST /orders/buy après vérifications, récapitulatif du solde, confirmation utilisateur et envoi de la clé d'idempotence (EF030, RM005, RM006, REC05, REC06, REC07).
    /// Liée à : MarchePage, IServiceAPI, ServiceAPI, Offre, Carte, RecuTransaction, LimitationDebitApiException.
    /// </summary>
    // [RelayCommand] relie le bouton "Acheter" sur chaque offre du marché
    [RelayCommand]
    public async Task AcheterOffreAsync(Offre? offre)
    {
        if (EstOccupe || offre == null)
            return;

        Page? pageActive = Application.Current?.Windows.Count > 0 ? Application.Current.Windows[0].Page : null;

        if (offre.EstMonOffre)
        {
            Message = "Vous ne pouvez pas acheter votre propre offre de vente.";
            if (pageActive != null)
                await pageActive.DisplayAlertAsync("Action non autorisée", Message, "OK");
            return;
        }

        if (offre.ReservationEstExpiree)
        {
            Message = "La réservation de cette offre a expiré. Resynchronisation du marché en cours...";
            if (!serviceApi.EstEnPauseLimitation)
                await ChargerOffresInterneAsync(forcerActualisation: true, reinitialiserPage: false);
            return;
        }

        if (offre.EstReserveeParAutre)
        {
            Message = "Cette offre est temporairement réservée par un autre membre.";
            if (pageActive != null)
                await pageActive.DisplayAlertAsync("Offre réservée", Message, "OK");
            return;
        }

        string nomCarte = offre.Carte?.NomComplet ?? $"Carte #{offre.IdentifiantCarte}";

        // EF030 et UX006 : récapitulatif explicite de la carte, du vendeur, du montant exact et de l'impact sur le solde
        if (pageActive != null)
        {
            decimal soldeApresAchat = SoldeUtilisateur - offre.Prix;
            string recap =
                $"• Carte : {nomCarte}\n" +
                $"• Vendeur : {offre.VendeurFormate}\n" +
                $"• Prix d'achat : {offre.PrixReelFormate}\n" +
                $"• Solde actuel : {SoldeFormate}\n" +
                $"• Solde estimé après achat : {Carte.FormaterMontant(soldeApresAchat, DevisePortefeuille)}";

            // DisplayAlertAsync affiche le récapitulatif d'achat avant de débiter le solde
            bool confirmer = await pageActive.DisplayAlertAsync(
                "Confirmation d'achat immédiat",
                recap,
                "Confirmer l'achat",
                "Annuler");

            if (!confirmer)
            {
                clesIdempotenceParOffre.Remove(offre.Identifiant);
                return;
            }
        }

        // === [8a] MARCHE : ACHAT IDEMPOTENT & 4 ETATS TRANSACTIONNELS (Maxime) ===
        // On génère (ou réutilise en cas de panne réseau) une clé Idempotency-Key unique pour cette offre afin d'éviter tout double débit
        string cleIdempotence = ObtenirCleIdempotenceOffre(offre.Identifiant);
        // EstOccupe = true bloque le bouton Acheter le temps de la réponse serveur (pas de double clic)
        EstOccupe = true;
        Message = TextesApplication.EtatOperationEnCours;

        try
        {
            // RM005 : l'achat n'est annoncé réussi qu'après retour d'un RecuTransaction valide contenant transactionId et statut final positif
            RecuTransaction recu = await serviceApi.AcheterOffreAsync(offre.Identifiant, cleIdempotence);
            DernierRecuTransaction = recu;
            // Achat validé par le serveur : on peut maintenant retirer la clé d'idempotence de la mémoire
            clesIdempotenceParOffre.Remove(offre.Identifiant);

            EstOccupe = false;
            await ChargerOffresInterneAsync(forcerActualisation: true, reinitialiserPage: false);

            Message = $"✅ Succès confirmé (Transaction #{recu.IdentifiantTransaction}) : {nomCarte} ajoutée à votre portefeuille pour {recu.MontantFormate}.";

            if (pageActive != null)
            {
                await pageActive.DisplayAlertAsync(
                    "Reçu d'achat confirmé",
                    $"✅ Transaction validée par le serveur\n\n" +
                    $"• Référence : #{recu.IdentifiantTransaction}\n" +
                    $"• Carte : {nomCarte}\n" +
                    $"• Montant débité : {recu.MontantFormate}\n" +
                    $"• Date : {recu.DateLocaleFormatee}",
                    "OK");
            }
        }
        catch (LimitationDebitApiException ex429)
        {
            // Conserve la clé d'idempotence et n'envoie aucune requête supplémentaire pendant la pause Retry-After
            Message = $"⏸️ {ex429.Message} (clé d'idempotence conservée).";
            if (pageActive != null)
                await pageActive.DisplayAlertAsync("Actualisation suspendue", Message, "OK");
        }
        catch (Exception ex)
        {
            // Distingue clairement résultat inconnu (perte réseau / statut non final) et refus métier définitif (409 / 422)
            bool estInconnu = DoitConserverCleIdempotenceApresErreur(ex);
            EstOccupe = false;

            if (estInconnu)
            {
                Message = $"❓ Résultat inconnu : {ex.Message} Votre clé d'idempotence est conservée pour vérifier ou relancer sans double débit.";
            }
            else
            {
                Message = $"✕ Refus serveur : {ex.Message}";
                clesIdempotenceParOffre.Remove(offre.Identifiant);
                if (!serviceApi.EstEnPauseLimitation)
                {
                    await ChargerOffresInterneAsync(forcerActualisation: true, reinitialiserPage: false);
                }
            }

            if (pageActive != null)
            {
                string titreAlerte = estInconnu ? TextesApplication.TitreResultatInconnu : "Achat refusé";
                await pageActive.DisplayAlertAsync(titreAlerte, Message, "OK");
            }
        }
        finally
        {
            EstOccupe = false;
        }
    }

    /// <summary>
    /// Réserve temporairement une offre pendant 5 minutes via POST /offers/{id}/reservations pour bloquer son achat par d'autres joueurs (EF033, RM004, RM005).
    /// Liée à : MarchePage, IServiceAPI, ServiceAPI, Offre, LimitationDebitApiException.
    /// </summary>
    // [RelayCommand] associe le bouton "Réserver" d'une offre
    [RelayCommand]
    public async Task ReserverOffreAsync(Offre? offre)
    {
        if (EstOccupe || offre == null)
            return;

        Page? pageActive = Application.Current?.Windows.Count > 0 ? Application.Current.Windows[0].Page : null;

        if (offre.EstMonOffre)
        {
            Message = "Vous ne pouvez pas réserver votre propre offre.";
            return;
        }

        if (offre.EstReserveeActivement)
        {
            Message = "Cette offre fait déjà l'objet d'une réservation active.";
            return;
        }

        EstOccupe = true;
        Message = "";

        try
        {
            Offre offreReservee = await serviceApi.ReserverOffreAsync(offre.Identifiant, dureeMinutes: 5);

            EstOccupe = false;
            await ChargerOffresInterneAsync(forcerActualisation: true, reinitialiserPage: false);

            Message = $"Offre réservée jusqu'à expiration ({offreReservee.ExpirationReservationFormatee}).";
            if (pageActive != null)
            {
                // DisplayAlertAsync confirme la durée de blocage renvoyée par le serveur
                await pageActive.DisplayAlertAsync(
                    "Réservation confirmée par le serveur",
                    $"🔒 Cette offre vous est réservée temporairement.\n{offreReservee.ExpirationReservationFormatee}\n\nConfirmez votre achat avant la fin du délai.",
                    "OK");
            }
        }
        catch (LimitationDebitApiException ex429)
        {
            Message = $"⏸️ {ex429.Message}";
            if (pageActive != null)
                await pageActive.DisplayAlertAsync("Actualisation suspendue", Message, "OK");
        }
        catch (Exception ex)
        {
            Message = ex.Message;
            EstOccupe = false;
            if (!serviceApi.EstEnPauseLimitation)
                await ChargerOffresInterneAsync(forcerActualisation: true, reinitialiserPage: false);

            if (pageActive != null)
            {
                await pageActive.DisplayAlertAsync("Réservation refusée", ex.Message, "OK");
            }
        }
        finally
        {
            EstOccupe = false;
        }
    }

    /// <summary>
    /// Permet au vendeur de modifier le prix de sa propre offre active via PATCH /offers/{id} après saisie et contrôle du montant (EF032, RM005).
    /// Liée à : MarchePage, IServiceAPI, ServiceAPI, Offre, Carte, LimitationDebitApiException.
    /// </summary>
    // [RelayCommand] relie le bouton "Modifier prix" visible uniquement sur les offres du vendeur connecté
    [RelayCommand]
    public async Task ModifierPrixOffreAsync(Offre? offre)
    {
        if (EstOccupe || offre == null || !offre.PeutEtreRetireeParVendeur)
            return;

        Page? pageActive = Application.Current?.Windows.Count > 0 ? Application.Current.Windows[0].Page : null;
        if (pageActive == null)
            return;

        // DisplayPromptAsync ouvre une fenêtre de saisie numérique pré-remplie avec le prix actuel
        string? saisie = await pageActive.DisplayPromptAsync(
            "Modifier le prix de votre offre",
            $"Prix actuel : {offre.PrixReelFormate}\nSaisissez le nouveau prix demandé ({offre.Devise}) :",
            "Enregistrer",
            "Annuler",
            initialValue: Math.Round(offre.Prix, 2).ToString("0.##", CultureInfo.InvariantCulture),
            keyboard: Keyboard.Numeric);

        if (string.IsNullOrWhiteSpace(saisie))
            return;

        string propre = saisie.Replace(" ", "").Replace(',', '.');
        if (!decimal.TryParse(propre, NumberStyles.Any, CultureInfo.InvariantCulture, out decimal nouveauPrix) || nouveauPrix <= 0m)
        {
            await pageActive.DisplayAlertAsync("Prix invalide", "Veuillez saisir un montant strictement supérieur à zéro.", "OK");
            return;
        }

        EstOccupe = true;
        try
        {
            await serviceApi.ModifierOffreAsync(offre.Identifiant, Math.Round(nouveauPrix, 2));
            EstOccupe = false;
            await ChargerOffresInterneAsync(forcerActualisation: true, reinitialiserPage: false);
            Message = $"Prix de l'offre mis à jour à {Carte.FormaterMontant(nouveauPrix, offre.Devise)}.";
        }
        catch (LimitationDebitApiException ex429)
        {
            Message = $"⏸️ {ex429.Message}";
            await pageActive.DisplayAlertAsync("Actualisation suspendue", Message, "OK");
        }
        catch (Exception ex)
        {
            Message = ex.Message;
            EstOccupe = false;
            if (!serviceApi.EstEnPauseLimitation)
                await ChargerOffresInterneAsync(forcerActualisation: true, reinitialiserPage: false);
            await pageActive.DisplayAlertAsync("Modification refusée", ex.Message, "OK");
        }
        finally
        {
            EstOccupe = false;
        }
    }

    /// <summary>
    /// Permet au vendeur de retirer son offre du marché via DELETE /offers/{id} après confirmation utilisateur (EF032, RM005).
    /// Liée à : MarchePage, IServiceAPI, ServiceAPI, Offre, LimitationDebitApiException.
    /// </summary>
    // [RelayCommand] relie le bouton "Retirer" d'une offre appartenant à l'utilisateur
    [RelayCommand]
    public async Task RetirerOffreAsync(Offre? offre)
    {
        if (EstOccupe || offre == null)
            return;

        Page? pageActive = Application.Current?.Windows.Count > 0 ? Application.Current.Windows[0].Page : null;
        if (pageActive != null)
        {
            // DisplayAlertAsync demande confirmation avant de supprimer définitivement l'offre sur le serveur
            bool confirmer = await pageActive.DisplayAlertAsync(
                "Retirer l'offre",
                $"Voulez-vous retirer votre offre sur {offre.Carte?.NomComplet ?? "cette carte"} ({offre.PrixReelFormate}) ?",
                "Retirer l'offre",
                "Conserver");
            if (!confirmer)
                return;
        }

        EstOccupe = true;
        try
        {
            await serviceApi.RetirerOffreAsync(offre.Identifiant);
            EstOccupe = false;
            await ChargerOffresInterneAsync(forcerActualisation: true, reinitialiserPage: false);
            Message = "Votre offre a été retirée du marché après validation du serveur.";
        }
        catch (LimitationDebitApiException ex429)
        {
            Message = $"⏸️ {ex429.Message}";
            if (pageActive != null)
                await pageActive.DisplayAlertAsync("Actualisation suspendue", Message, "OK");
        }
        catch (Exception ex)
        {
            Message = ex.Message;
            EstOccupe = false;
            if (!serviceApi.EstEnPauseLimitation)
                await ChargerOffresInterneAsync(forcerActualisation: true, reinitialiserPage: false);
            if (pageActive != null)
            {
                await pageActive.DisplayAlertAsync("Retrait refusé", ex.Message, "OK");
            }
        }
        finally
        {
            EstOccupe = false;
        }
    }

    /// <summary>
    /// Ouvre la page de publication d'une nouvelle offre de vente.
    /// Liée à : MarchePage, CreationOffrePage, CreationOffreVueModele.
    /// </summary>
    // [RelayCommand] associe le bouton "+ Vendre" du marché
    [RelayCommand]
    public async Task OuvrirCreationOffreAsync()
    {
        if (Shell.Current != null)
        {
            // Shell.Current.GoToAsync empile CreationOffrePage par-dessus l'onglet Marché
            await Shell.Current.GoToAsync(nameof(CreationOffrePage));
        }
    }

    /// <summary>
    /// Ouvre la fiche détaillée du véhicule associé à une offre sélectionnée.
    /// Liée à : MarchePage, FicheCartePage, FicheCarteVueModele, Offre, Carte.
    /// </summary>
    // [RelayCommand] relie le clic sur la carte d'une offre à la navigation vers FicheCartePage
    [RelayCommand]
    public async Task VoirDetailsCarteAsync(Offre? offre)
    {
        if (offre?.Carte == null)
            return;

        if (Shell.Current != null)
        {
            var parametres = new Dictionary<string, object>
            {
                { "carte", offre.Carte },
                { "id", offre.Carte.Identifiant }
            };
            // Shell.Current.GoToAsync transmet la carte et son identifiant à FicheCarteVueModele
            await Shell.Current.GoToAsync(nameof(FicheCartePage), parametres);
        }
    }

    #endregion
}
