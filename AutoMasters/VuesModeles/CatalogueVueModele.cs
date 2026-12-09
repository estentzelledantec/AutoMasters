using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Maui.Controls;
using AutoMasters.Modeles;
using AutoMasters.Services;
using AutoMasters.Vues;

namespace AutoMasters.VuesModeles;

/// <summary>
/// ViewModel de la page du Catalogue des voitures : partage du cache 60 s, mise à jour des cotations en mémoire sans rechargement HTTP,
/// et conservation des cartes affichées sur erreur ou HTTP 429 (EF010 à EF014, RM001, RM002, REC02, REC14).
/// </summary>
public partial class CatalogueVueModele : ObservableObject
{
    #region Attributs

    // Service API utilisé pour récupérer les cartes officielles et écouter les mises à jour de cours
    private readonly IServiceAPI serviceApi;
    private List<Carte> toutesLesCartes = new();
    private List<Carte> cartesFiltreesCompletes = new();
    // CancellationTokenSource permet d'annuler un ancien appel réseau ou une recherche clavier si une nouvelle action démarre
    private CancellationTokenSource? sourceAnnulationChargement;
    private CancellationTokenSource? sourceRechercheDifferee;
    private bool ecouteActive;
    private bool miseAJourListesFiltresEnCours;

    // === [3a] CATALOGUE : NOMBRE DE CARTES PAR PAGE (Ewenn) ===
    // Modifier cette constante (et le libellé en bas de CataloguePage.xaml) change directement le nombre de voitures affichées par page
    /// <summary>
    /// Nombre de voitures affichées par page dans le catalogue.
    /// </summary>
    public const int TaillePage = 14;

    // [ObservableProperty] crée automatiquement la propriété observable pour la liaison de données XAML
    [ObservableProperty]
    private ObservableCollection<Carte> cartes = new();

    // [NotifyPropertyChangedFor] prévient l'interface que les boutons et le texte de pagination doivent être recalculés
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
    private ObservableCollection<string> raretes = new();

    [ObservableProperty]
    private ObservableCollection<string> marquesDisponibles = new() { "Toutes les marques" };

    [ObservableProperty]
    private string marqueSelectionnee = "Toutes les marques";

    [ObservableProperty]
    private ObservableCollection<string> modelesDisponibles = new() { "Tous les modèles" };

    [ObservableProperty]
    private string modeleSelectionne = "Tous les modèles";

    [ObservableProperty]
    private string texteRecherche = "";

    [ObservableProperty]
    private string rareteSelectionnee = "TOUTES";

    [ObservableProperty]
    private string critereTri = "AZ";

    [ObservableProperty]
    private Carte? carteSelectionnee;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EstDisponible))]
    private bool estOccupe;

    [ObservableProperty]
    private bool estEnActualisation;

    [ObservableProperty]
    private string messageErreur = "";

    [ObservableProperty]
    private bool aErreur;

    [ObservableProperty]
    private bool modeHorsLigneActif;

    [ObservableProperty]
    private bool estVide;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NombreResultatsFormate))]
    private int nombreResultats;

    #endregion

    #region Constructeurs

    /// <summary>
    /// Constructeur par défaut utilisant ServiceAPI.Instance sans charger immédiatement les cartes.
    /// Lié à : ServiceAPI, CataloguePage.
    /// </summary>
    public CatalogueVueModele() : this(ServiceAPI.Instance, chargerAuDemarrage: false)
    {
    }

    /// <summary>
    /// Initialise le ViewModel du catalogue, prépare les filtres de rareté et accepte un IServiceAPI injecté.
    /// Lié à : IServiceAPI, ServiceAPI, CataloguePage, Carte.
    /// </summary>
    public CatalogueVueModele(IServiceAPI? serviceApi, bool chargerAuDemarrage = false)
    {
        this.serviceApi = serviceApi ?? ServiceAPI.Instance;
        // Nettoie les données de session affichées lors d'une déconnexion ou d'un changement de compte
        this.serviceApi.SessionReinitialisee += ReinitialiserAffichageSession;

        Raretes = new ObservableCollection<string>
        {
            "TOUTES",
            "COMMUNE",
            "RARE",
            "ÉPIQUE",
            "LÉGENDAIRE"
        };

        if (chargerAuDemarrage)
        {
            _ = ChargerCatalogueAsync();
        }
    }

    #endregion

    #region Getter/Setter

    public bool EstDisponible => !EstOccupe;

    public string NombreResultatsFormate
    {
        get
        {
            string suffixeDirect = serviceApi.EstConnexionEnDirect ? " · Flux serveur actif" : " · Mode hors ligne / cache";
            if (NombreResultats == 0)
                return "Aucun véhicule disponible" + suffixeDirect;
            if (NombreResultats == 1)
                return "1 véhicule officiel" + suffixeDirect;
            return $"{NombreResultats} véhicules officiels" + suffixeDirect;
        }
    }

    public bool PeutAllerPagePrecedente => PageActuelle > 1;

    public bool PeutAllerPageSuivante => PageActuelle < NombreTotalPages;

    public bool AfficherPagination => NombreTotalPages > 1;

    public string LibellePagination => $"Page {PageActuelle} / {NombreTotalPages}";

    #endregion

    #region Methodes

    // Cycle de vie OnAppearing / OnDisappearing --------------------------------------

    /// <summary>
    /// Active les abonnements aux événements temps réel à l'ouverture de la page et lance le premier chargement si le catalogue est vide.
    /// Liée à : CataloguePage, IServiceAPI, ServiceAPI, Carte.
    /// </summary>
    public async Task ActiverPageAsync()
    {
        if (!ecouteActive)
        {
            // Abonnement aux événements du service pour suivre l'état du flux direct et les cotations en direct
            serviceApi.DonneesMarcheModifiees += SurEtatFluxModifie;
            serviceApi.CoursCarteMisAJour += SurCoursCarteMisAJourEnMemoire;
            ecouteActive = true;
        }

        if (toutesLesCartes.Count == 0 && !serviceApi.EstEnPauseLimitation)
        {
            await ChargerCatalogueAsync();
        }
    }

    /// <summary>
    /// Libère les abonnements aux événements serveur et annule toute recherche clavier en attente lorsque la page disparaît.
    /// Liée à : CataloguePage, IServiceAPI, ServiceAPI.
    /// </summary>
    public void DesactiverPage()
    {
        if (ecouteActive)
        {
            serviceApi.DonneesMarcheModifiees -= SurEtatFluxModifie;
            serviceApi.CoursCarteMisAJour -= SurCoursCarteMisAJourEnMemoire;
            ecouteActive = false;
        }

        // Annulation et libération du CancellationTokenSource de recherche différée
        sourceRechercheDifferee?.Cancel();
        sourceRechercheDifferee?.Dispose();
        sourceRechercheDifferee = null;
    }

    /// <summary>
    /// Réinitialise les messages d'erreur et le cache affiché du catalogue lors d'une déconnexion ou d'un changement de compte (REC01).
    /// Liée à : CataloguePage, IServiceAPI, Carte.
    /// </summary>
    public void ReinitialiserAffichageSession()
    {
        MessageErreur = "";
        AErreur = false;
        ModeHorsLigneActif = false;
        OnPropertyChanged(nameof(NombreResultatsFormate));
    }

    /// <summary>
    /// Met à jour le bandeau indiquant le nombre de véhicules et l'état du flux serveur en direct.
    /// Liée à : CataloguePage, IServiceAPI.
    /// </summary>
    private void SurEtatFluxModifie()
    {
        ModeHorsLigneActif = !serviceApi.EstConnexionEnDirect;
        OnPropertyChanged(nameof(NombreResultatsFormate));
    }

    /// <summary>
    /// Met à jour la cotation d'une carte directement en mémoire sans recréer la collection ni recharger les 14 images affichées (fluidité 60 fps sur Android).
    /// Liée à : CataloguePage, IServiceAPI, ServiceAPI, Carte, PointCotationMarche.
    /// </summary>
    private void SurCoursCarteMisAJourEnMemoire(string identifiantCarte, PointCotationMarche point)
    {
        // Requête LINQ FirstOrDefault + StringComparison.OrdinalIgnoreCase : retrouve la carte ciblée dans le catalogue en mémoire
        var carteCible = toutesLesCartes.FirstOrDefault(c =>
            string.Equals(c.Identifiant, identifiantCarte, StringComparison.OrdinalIgnoreCase));

        if (carteCible == null)
            return;

        if (point.Version > 0 && carteCible.VersionCours > 0 && point.Version < carteCible.VersionCours)
            return;

        carteCible.PrixOfficiel = point.Prix;
        carteCible.VariationCours = point.Variation;
        carteCible.DeviseCours = point.Devise;
        if (point.Version > 0)
            carteCible.VersionCours = point.Version;

        // DateTimeOffset.TryParse avec CultureInfo.InvariantCulture lit l'horodatage UTC reçu du serveur puis le convertit à l'heure locale française
        if (DateTimeOffset.TryParse(point.Horodatage, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset dto))
        {
            carteCible.DateCotationUtc = dto;
            carteCible.HorodatageCours = dto.ToLocalTime().ToString("dd/MM/yyyy à HH:mm:ss", CultureInfo.GetCultureInfo("fr-FR"));
        }

        // Rafraîchit uniquement les deux libellés de prix si la carte est actuellement visible sur la page courante
        if (Cartes.Any(c => string.Equals(c.Identifiant, identifiantCarte, StringComparison.OrdinalIgnoreCase)))
        {
            carteCible.ActualiserAffichageCotation();
        }
    }

    /// <summary>
    /// Méthode partielle déclenchée automatiquement à chaque saisie dans la barre de recherche ; applique un délai anti-rebond de 200 ms avant de filtrer.
    /// Liée à : CataloguePage, Carte.
    /// </summary>
    partial void OnTexteRechercheChanged(string value)
    {
        if (Application.Current == null)
        {
            AppliquerFiltres();
            return;
        }

        // Regroupe les frappes clavier rapides sur 200 ms pour éviter de reconstruire la grille à chaque lettre sur Android
        // CancellationTokenSource annule le minuteur précédent dès qu'une nouvelle lettre est tapée (principe du debounce)
        sourceRechercheDifferee?.Cancel();
        sourceRechercheDifferee?.Dispose();
        var cts = new CancellationTokenSource();
        sourceRechercheDifferee = cts;
        CancellationToken jeton = cts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(200, jeton);
                if (!jeton.IsCancellationRequested)
                {
                    // Dispatcher.Dispatch renvoie la mise à jour des propriétés observables sur le thread principal de l'interface
                    Application.Current?.Dispatcher?.Dispatch(AppliquerFiltres);
                }
            }
            catch (OperationCanceledException)
            {
            }
        }, jeton);
    }

    /// <summary>
    /// Méthode partielle exécutée automatiquement quand l'utilisateur choisit une autre marque dans le sélecteur : met à jour la liste des modèles associés puis filtre le catalogue (EF011, REC02).
    /// Liée à : CataloguePage, Carte.
    /// </summary>
    partial void OnMarqueSelectionneeChanged(string value)
    {
        if (!miseAJourListesFiltresEnCours)
        {
            ActualiserListeModeles();
            AppliquerFiltres();
        }
    }

    /// <summary>
    /// Méthode partielle exécutée automatiquement quand l'utilisateur choisit un modèle dans le sélecteur dédié (EF011, REC02).
    /// Liée à : CataloguePage, Carte.
    /// </summary>
    partial void OnModeleSelectionneChanged(string value)
    {
        if (!miseAJourListesFiltresEnCours)
        {
            AppliquerFiltres();
        }
    }

    /// <summary>
    /// Méthode partielle exécutée automatiquement quand la rareté sélectionnée change.
    /// Liée à : CataloguePage, Carte.
    /// </summary>
    partial void OnRareteSelectionneeChanged(string value)
    {
        AppliquerFiltres();
    }

    /// <summary>
    /// Charge le catalogue officiel depuis GET /cards (avec cache partagé de 60 s) et conserve les cartes affichées en cas d'erreur HTTP 429 ou de coupure réseau.
    /// Liée à : CataloguePage, IServiceAPI, ServiceAPI, Carte, LimitationDebitApiException.
    /// </summary>
    // [RelayCommand] expose ChargerCatalogueCommand pour les boutons de chargement/réessai du XAML
    [RelayCommand]
    public async Task ChargerCatalogueAsync()
    {
        // CancellationTokenSource permet d'abandonner une requête précédente encore en vol si l'utilisateur rafraîchit de nouveau
        sourceAnnulationChargement?.Cancel();
        sourceAnnulationChargement?.Dispose();
        sourceAnnulationChargement = new CancellationTokenSource();
        CancellationToken jeton = sourceAnnulationChargement.Token;

        EstOccupe = true;
        MessageErreur = "";
        AErreur = false;
        ModeHorsLigneActif = false;

        bool actualisationExplicite = toutesLesCartes.Count > 0 || EstEnActualisation;

        try
        {
            var resultat = await serviceApi.RecupererCatalogueAsync(
                jetonAnnulation: jeton,
                forcerActualisation: actualisationExplicite);
            if (jeton.IsCancellationRequested)
                return;

            toutesLesCartes = resultat ?? new List<Carte>();
            ActualiserListeMarques();
            AppliquerFiltres();
        }
        catch (OperationCanceledException) when (jeton.IsCancellationRequested)
        {
            // Requête précédente remplacée par une plus récente
        }
        catch (LimitationDebitApiException ex429)
        {
            MessageErreur = $"⏸️ {ex429.Message}";
            AErreur = true;
            ConserverOuRestaurerCatalogueCache();
        }
        catch (Exception ex)
        {
            MessageErreur = ex.Message;
            AErreur = true;
            ConserverOuRestaurerCatalogueCache();
        }
        finally
        {
            EstOccupe = false;
            EstEnActualisation = false;
            OnPropertyChanged(nameof(NombreResultatsFormate));
        }
    }

    /// <summary>
    /// Conserve les cartes déjà en mémoire ou restaure le cache hors ligne du service API pour éviter d'afficher un catalogue vide en cas d'erreur réseau.
    /// Liée à : IServiceAPI, ServiceAPI, CataloguePage, Carte.
    /// </summary>
    private void ConserverOuRestaurerCatalogueCache()
    {
        if (toutesLesCartes.Count > 0)
        {
            ModeHorsLigneActif = true;
            EstVide = false;
            return;
        }

        var cache = serviceApi.ObtenirCatalogueCacheHorsLigne();
        if (cache.Count > 0)
        {
            toutesLesCartes = cache;
            ModeHorsLigneActif = true;
            ActualiserListeMarques();
            AppliquerFiltres();
        }
    }

    /// <summary>
    /// Déclenche le rafraîchissement manuel du catalogue via le geste Pull-to-Refresh de la vue.
    /// Liée à : CataloguePage, IServiceAPI.
    /// </summary>
    // [RelayCommand] relie RefreshView au rechargement asynchrone du catalogue
    [RelayCommand]
    public async Task ActualiserAsync()
    {
        EstEnActualisation = true;
        await ChargerCatalogueAsync();
    }

    /// <summary>
    /// Reconstruit la liste triée et sans doublon des marques disponibles à partir des cartes du catalogue, puis synchronise les modèles associés.
    /// Liée à : CataloguePage, Carte.
    /// </summary>
    private void ActualiserListeMarques()
    {
        string marqueCourante = MarqueSelectionnee;
        // Requête LINQ : extrait les marques non vides, supprime les doublons sans tenir compte de la casse puis les trie par ordre alphabétique
        var marques = toutesLesCartes
            .Select(c => c.Marque)
            .Where(m => !string.IsNullOrWhiteSpace(m))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(m => m, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var nouvelleCollection = new ObservableCollection<string> { "Toutes les marques" };
        foreach (string m in marques)
        {
            nouvelleCollection.Add(m);
        }

        miseAJourListesFiltresEnCours = true;
        try
        {
            MarquesDisponibles = nouvelleCollection;
            if (!string.IsNullOrWhiteSpace(marqueCourante) && nouvelleCollection.Contains(marqueCourante))
            {
                MarqueSelectionnee = marqueCourante;
            }
            else
            {
                MarqueSelectionnee = "Toutes les marques";
            }
        }
        finally
        {
            miseAJourListesFiltresEnCours = false;
        }

        ActualiserListeModeles();
    }

    /// <summary>
    /// Reconstruit la liste triée et sans doublon des modèles disponibles (restreinte à la marque sélectionnée si une marque est active) tout en conservant le modèle choisi s'il reste valide (EF011, REC02).
    /// Liée à : CataloguePage, Carte.
    /// </summary>
    private void ActualiserListeModeles()
    {
        string modeleCourant = ModeleSelectionne;
        IEnumerable<Carte> source = toutesLesCartes;

        if (!string.IsNullOrWhiteSpace(MarqueSelectionnee) &&
            !string.Equals(MarqueSelectionnee, "Toutes les marques", StringComparison.OrdinalIgnoreCase))
        {
            source = source.Where(c => string.Equals(c.Marque, MarqueSelectionnee, StringComparison.OrdinalIgnoreCase));
        }

        // Requête LINQ : extrait les modèles uniques de la sélection courante par ordre alphabétique
        var modeles = source
            .Select(c => c.Modele)
            .Where(m => !string.IsNullOrWhiteSpace(m))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(m => m, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var nouvelleCollection = new ObservableCollection<string> { "Tous les modèles" };
        foreach (string m in modeles)
        {
            nouvelleCollection.Add(m);
        }

        miseAJourListesFiltresEnCours = true;
        try
        {
            ModelesDisponibles = nouvelleCollection;
            string? correspondance = nouvelleCollection.FirstOrDefault(m =>
                string.Equals(m, modeleCourant, StringComparison.OrdinalIgnoreCase));
            ModeleSelectionne = !string.IsNullOrWhiteSpace(correspondance)
                ? correspondance
                : "Tous les modèles";
        }
        finally
        {
            miseAJourListesFiltresEnCours = false;
        }
    }

    // === [3b] CATALOGUE : FILTRES COMBINABLES MARQUE + MODELE + RARETE, TRI & PAGINATION SANS DOUBLON (Ewenn) ===
    /// <summary>
    /// Filtre et trie les cartes du catalogue selon la recherche texte, la marque, le modèle, la rareté et le critère de tri choisi, garantit l'unicité des cartes puis recalcule la pagination (EF011, EF012, EF013, REC02).
    /// Liée à : CataloguePage, Carte.
    /// </summary>
    public void AppliquerFiltres()
    {
        // On part de toute la liste chargée en mémoire, puis on empile les filtres LINQ Where() les uns après les autres
        IEnumerable<Carte> requete = toutesLesCartes;

        if (!string.IsNullOrWhiteSpace(TexteRecherche))
        {
            string recherche = TexteRecherche.Trim();
            // Requête LINQ + StringComparison.OrdinalIgnoreCase : recherche la chaîne dans la marque, le modèle ou la variante
            requete = requete.Where(c =>
                (!string.IsNullOrEmpty(c.Marque) && c.Marque.Contains(recherche, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrEmpty(c.Modele) && c.Modele.Contains(recherche, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrEmpty(c.Variante) && c.Variante.Contains(recherche, StringComparison.OrdinalIgnoreCase)));
        }

        if (!string.IsNullOrWhiteSpace(MarqueSelectionnee) &&
            !string.Equals(MarqueSelectionnee, "Toutes les marques", StringComparison.OrdinalIgnoreCase))
        {
            requete = requete.Where(c => string.Equals(c.Marque, MarqueSelectionnee, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(ModeleSelectionne) &&
            !string.Equals(ModeleSelectionne, "Tous les modèles", StringComparison.OrdinalIgnoreCase))
        {
            requete = requete.Where(c => string.Equals(c.Modele, ModeleSelectionne, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(RareteSelectionnee) &&
            !string.Equals(RareteSelectionnee, "TOUTES", StringComparison.OrdinalIgnoreCase))
        {
            requete = requete.Where(c => string.Equals(c.Rarete, RareteSelectionnee, StringComparison.OrdinalIgnoreCase));
        }

        // Chaîne LINQ OrderBy / ThenBy : garantit un tri stable (en cas d'égalité de prix ou de rareté, le tri secondaire évite que les cartes bougent)
        if (string.Equals(CritereTri, "PRIX_ASC", StringComparison.OrdinalIgnoreCase))
        {
            requete = requete.OrderBy(c => c.PrixOfficiel).ThenBy(c => c.Marque).ThenBy(c => c.Identifiant);
        }
        else if (string.Equals(CritereTri, "PRIX_DESC", StringComparison.OrdinalIgnoreCase))
        {
            requete = requete.OrderByDescending(c => c.PrixOfficiel).ThenBy(c => c.Marque).ThenBy(c => c.Identifiant);
        }
        else if (string.Equals(CritereTri, "RARETE", StringComparison.OrdinalIgnoreCase))
        {
            requete = requete.OrderByDescending(c => ObtenirOrdreRarete(c.Rarete)).ThenByDescending(c => c.PrixOfficiel).ThenBy(c => c.Identifiant);
        }
        else
        {
            requete = requete.OrderBy(c => c.Marque).ThenBy(c => c.Modele).ThenBy(c => c.Identifiant);
        }

        // HashSet est une collection qui refuse automatiquement les doublons : idsVus.Add(id) renvoie false si l'ID a déjà été vu
        // Déduplication par identifiant pour garantir une pagination strictement sans doublon (REC02)
        var idsVus = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        cartesFiltreesCompletes = requete
            .Where(c => string.IsNullOrWhiteSpace(c.Identifiant) || idsVus.Add(c.Identifiant))
            .ToList();
        NombreResultats = cartesFiltreesCompletes.Count;
        EstVide = NombreResultats == 0 && !EstOccupe;

        NombreTotalPages = cartesFiltreesCompletes.Count == 0
            ? 1
            : (int)Math.Ceiling((double)cartesFiltreesCompletes.Count / TaillePage);

        PageActuelle = 1;
        SaisiePage = "1";
        MettreAJourPageCatalogue();
    }

    /// <summary>
    /// Méthode partielle appelée dès que l'utilisateur modifie le champ texte du numéro de page pour basculer directement si le numéro est valide.
    /// Liée à : CataloguePage, Carte.
    /// </summary>
    partial void OnSaisiePageChanged(string value)
    {
        if (int.TryParse(value?.Trim(), out int numeroPage))
        {
            if (numeroPage >= 1 && numeroPage <= NombreTotalPages && numeroPage != PageActuelle)
            {
                PageActuelle = numeroPage;
                MettreAJourPageCatalogue();
            }
        }
    }

    /// <summary>
    /// Valide le numéro de page saisi manuellement en le bornant entre 1 et le nombre total de pages, puis met à jour la tranche affichée.
    /// Liée à : CataloguePage, Carte.
    /// </summary>
    // [RelayCommand] relie la validation clavier du champ de pagination
    [RelayCommand]
    private void AllerAPage()
    {
        if (int.TryParse(SaisiePage?.Trim(), out int numeroPage))
        {
            // Math.Clamp empêche de sortir de l'intervalle [1, NombreTotalPages]
            PageActuelle = Math.Clamp(numeroPage, 1, NombreTotalPages);
            SaisiePage = PageActuelle.ToString();
            MettreAJourPageCatalogue();
        }
        else
        {
            SaisiePage = PageActuelle.ToString();
        }
    }

    /// <summary>
    /// Découpe la liste filtrée pour ne conserver que les 14 cartes correspondant à la page courante.
    /// Liée à : CataloguePage, Carte.
    /// </summary>
    private void MettreAJourPageCatalogue()
    {
        // Exemple page 2 avec 14 voitures par page : (2 - 1) * 14 = on saute les 14 premières et on prend les 14 suivantes
        int indexDepart = (PageActuelle - 1) * TaillePage;
        // Requête LINQ Skip / Take : extrait uniquement la tranche de cartes de la page active
        var pageCartes = cartesFiltreesCompletes
            .Skip(indexDepart)
            .Take(TaillePage)
            .ToList();

        // ObservableCollection prévient automatiquement la CollectionView XAML que la liste affichée a changé
        Cartes = new ObservableCollection<Carte>(pageCartes);
    }

    /// <summary>
    /// Passe à la page suivante du catalogue si la dernière page n'est pas encore atteinte.
    /// Liée à : CataloguePage, Carte.
    /// </summary>
    // [RelayCommand] relie le bouton "Page suivante"
    [RelayCommand]
    public void PageSuivante()
    {
        if (PageActuelle < NombreTotalPages)
        {
            PageActuelle += 1;
            SaisiePage = PageActuelle.ToString();
            MettreAJourPageCatalogue();
        }
    }

    /// <summary>
    /// Revient à la page précédente du catalogue si l'utilisateur n'est pas déjà sur la première page.
    /// Liée à : CataloguePage, Carte.
    /// </summary>
    // [RelayCommand] relie le bouton "Page précédente"
    [RelayCommand]
    public void PagePrecedente()
    {
        if (PageActuelle > 1)
        {
            PageActuelle -= 1;
            SaisiePage = PageActuelle.ToString();
            MettreAJourPageCatalogue();
        }
    }

    /// <summary>
    /// Relance immédiatement le filtrage du catalogue lorsque l'utilisateur valide la recherche au clavier.
    /// Liée à : CataloguePage.
    /// </summary>
    // [RelayCommand] associe le bouton de validation de la barre de recherche
    [RelayCommand]
    private void Rechercher()
    {
        AppliquerFiltres();
    }

    /// <summary>
    /// Définit le modèle sélectionné pour filtrer les voitures affichées en combinaison avec la marque et la rareté (EF011, REC02).
    /// Liée à : CataloguePage, Carte.
    /// </summary>
    // [RelayCommand] permet de sélectionner directement un modèle depuis la vue ou les tests
    [RelayCommand]
    public void FiltrerParModele(string? modele)
    {
        ModeleSelectionne = string.IsNullOrWhiteSpace(modele) ? "Tous les modèles" : modele.Trim();
    }

    /// <summary>
    /// Définit la rareté sélectionnée pour filtrer les voitures affichées.
    /// Liée à : CataloguePage, Carte.
    /// </summary>
    // [RelayCommand] relie les boutons/puces de rareté dans la vue
    [RelayCommand]
    public void FiltrerParRarete(string rarete)
    {
        RareteSelectionnee = string.IsNullOrWhiteSpace(rarete) ? "TOUTES" : rarete;
    }

    /// <summary>
    /// Change le critère de tri du catalogue ("AZ", "PRIX_ASC", "PRIX_DESC" ou "RARETE") et réapplique immédiatement les filtres.
    /// Liée à : CataloguePage, Carte.
    /// </summary>
    // [RelayCommand] associe les options de tri dans le XAML
    [RelayCommand]
    public void TrierPar(string? critere)
    {
        CritereTri = string.IsNullOrWhiteSpace(critere) ? "AZ" : critere.Trim().ToUpperInvariant();
        AppliquerFiltres();
    }

    /// <summary>
    /// Attribue une valeur numérique à chaque niveau de rareté afin de pouvoir trier les cartes de la plus rare à la plus commune.
    /// Liée à : Carte, CataloguePage.
    /// </summary>
    private static int ObtenirOrdreRarete(string? rarete)
    {
        string r = (rarete ?? "").Trim().ToUpperInvariant();
        if (r == "LÉGENDAIRE" || r == "LEGENDAIRE") return 4;
        if (r == "ÉPIQUE" || r == "EPIQUE") return 3;
        if (r == "RARE") return 2;
        if (r == "PEU COMMUNE") return 1;
        return 0;
    }

    /// <summary>
    /// Remet à zéro la recherche texte, la marque, le modèle, la rareté et le tri par défaut puis rafraîchit la grille.
    /// Liée à : CataloguePage, Carte.
    /// </summary>
    // [RelayCommand] relie le bouton de réinitialisation des filtres
    [RelayCommand]
    public void ReinitialiserFiltres()
    {
        miseAJourListesFiltresEnCours = true;
        try
        {
            TexteRecherche = "";
            MarqueSelectionnee = "Toutes les marques";
            ModeleSelectionne = "Tous les modèles";
            RareteSelectionnee = "TOUTES";
            CritereTri = "AZ";
        }
        finally
        {
            miseAJourListesFiltresEnCours = false;
        }

        ActualiserListeModeles();
        AppliquerFiltres();
    }

    /// <summary>
    /// Ouvre la fiche détaillée de la voiture sélectionnée en lui transmettant l'objet Carte et son identifiant via la navigation Shell (EF020).
    /// Liée à : CataloguePage, FicheCartePage, FicheCarteVueModele, Carte.
    /// </summary>
    // [RelayCommand] déclenche l'ouverture de la fiche lorsqu'on clique sur une carte du catalogue
    [RelayCommand]
    private async Task SelectionnerCarteAsync(Carte? carte)
    {
        var cible = carte ?? CarteSelectionnee;
        if (cible == null)
            return;

        var parametres = new Dictionary<string, object>
        {
            { "carte", cible },
            { "id", cible.Identifiant }
        };

        if (Shell.Current != null)
        {
            // Shell.Current.GoToAsync navigue vers FicheCartePage en passant un dictionnaire de paramètres lus par [QueryProperty]
            await Shell.Current.GoToAsync(nameof(FicheCartePage), parametres);
        }

        CarteSelectionnee = null;
    }

    #endregion
}
