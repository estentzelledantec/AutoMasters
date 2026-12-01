using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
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
/// ViewModel de la page du Catalogue des voitures (EF010 à EF014, RM001, RM002, REC02, REC14)
/// </summary>
public partial class CatalogueVueModele : ObservableObject
{
    #region Attributs

    private readonly IServiceAPI serviceApi;
    private List<Carte> toutesLesCartes = new();
    private List<Carte> cartesFiltreesCompletes = new();
    private CancellationTokenSource? sourceAnnulationChargement;

    /// <summary>
    /// Nombre de voitures affichées par page dans le catalogue
    /// </summary>
    public const int TaillePage = 14;

    [ObservableProperty]
    private ObservableCollection<Carte> cartes = new();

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

    public CatalogueVueModele() : this(ServiceAPI.Instance)
    {
    }

    public CatalogueVueModele(IServiceAPI? serviceApi, bool chargerAuDemarrage = true)
    {
        this.serviceApi = serviceApi ?? ServiceAPI.Instance;

        Raretes = new ObservableCollection<string>
        {
            "TOUTES",
            "COMMUNE",
            "RARE",
            "ÉPIQUE",
            "LÉGENDAIRE"
        };

        // Mise à jour réactive dès qu'un cours ou une offre change sur le serveur
        this.serviceApi.DonneesMarcheModifiees += SurMiseAJourServeur;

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

    private void SurMiseAJourServeur()
    {
        OnPropertyChanged(nameof(NombreResultatsFormate));
        if (toutesLesCartes.Count > 0)
        {
            MettreAJourPageCatalogue();
        }
    }

    // Détecte les modifications du texte de recherche, de la marque et de la rareté (EF011, EF012)
    partial void OnTexteRechercheChanged(string value)
    {
        AppliquerFiltres();
    }

    partial void OnMarqueSelectionneeChanged(string value)
    {
        AppliquerFiltres();
    }

    partial void OnRareteSelectionneeChanged(string value)
    {
        AppliquerFiltres();
    }

    /// <summary>
    /// Charge le catalogue officiel depuis GET /cards avec annulation des requêtes obsolètes (EF011, §7.1)
    /// et repli sur le cache de lecture isolé en cas de perte réseau (ENF005, REC14)
    /// </summary>
    [RelayCommand]
    public async Task ChargerCatalogueAsync()
    {
        // Annule toute requête de chargement précédente devenue obsolète (§7.1)
        sourceAnnulationChargement?.Cancel();
        sourceAnnulationChargement?.Dispose();
        sourceAnnulationChargement = new CancellationTokenSource();
        CancellationToken jeton = sourceAnnulationChargement.Token;

        EstOccupe = true;
        MessageErreur = "";
        AErreur = false;
        ModeHorsLigneActif = false;

        try
        {
            var resultat = await serviceApi.RecupererCatalogueAsync(jetonAnnulation: jeton);
            if (jeton.IsCancellationRequested)
                return;

            toutesLesCartes = resultat ?? new List<Carte>();
            ActualiserListeMarques();
            AppliquerFiltres();
        }
        catch (OperationCanceledException) when (jeton.IsCancellationRequested)
        {
            // Requête précédente remplacée par une plus récente : on ignore proprement
        }
        catch (Exception ex)
        {
            MessageErreur = ex.Message;
            AErreur = true;

            // ENF005 et REC14 : conserve les données déjà consultées en lecture seule sans prétendre qu'elles sont fraîches
            var cache = serviceApi.ObtenirCatalogueCacheHorsLigne();
            if (cache.Count > 0)
            {
                toutesLesCartes = cache;
                ModeHorsLigneActif = true;
                ActualiserListeMarques();
                AppliquerFiltres();
            }
        }
        finally
        {
            EstOccupe = false;
            EstEnActualisation = false;
            OnPropertyChanged(nameof(NombreResultatsFormate));
        }
    }

    /// <summary>
    /// Commande de rafraîchissement déclenchée par le geste Pull-to-Refresh
    /// </summary>
    [RelayCommand]
    public async Task ActualiserAsync()
    {
        EstEnActualisation = true;
        await ChargerCatalogueAsync();
    }

    private void ActualiserListeMarques()
    {
        string marqueCourante = MarqueSelectionnee;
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

    /// <summary>
    /// Filtre et trie les cartes du catalogue par recherche texte, marque, rareté et critère de tri (EF011, EF012, EF013, REC02)
    /// </summary>
    public void AppliquerFiltres()
    {
        IEnumerable<Carte> requete = toutesLesCartes;

        // Filtrage textuel (marque, modèle ou variante)
        if (!string.IsNullOrWhiteSpace(TexteRecherche))
        {
            string recherche = TexteRecherche.Trim();
            requete = requete.Where(c =>
                (!string.IsNullOrEmpty(c.Marque) && c.Marque.Contains(recherche, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrEmpty(c.Modele) && c.Modele.Contains(recherche, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrEmpty(c.Variante) && c.Variante.Contains(recherche, StringComparison.OrdinalIgnoreCase)));
        }

        // Filtrage par marque (EF012)
        if (!string.IsNullOrWhiteSpace(MarqueSelectionnee) &&
            !string.Equals(MarqueSelectionnee, "Toutes les marques", StringComparison.OrdinalIgnoreCase))
        {
            requete = requete.Where(c => string.Equals(c.Marque, MarqueSelectionnee, StringComparison.OrdinalIgnoreCase));
        }

        // Filtrage par rareté officielle du serveur (RM002, EF012)
        if (!string.IsNullOrWhiteSpace(RareteSelectionnee) &&
            !string.Equals(RareteSelectionnee, "TOUTES", StringComparison.OrdinalIgnoreCase))
        {
            requete = requete.Where(c => string.Equals(c.Rarete, RareteSelectionnee, StringComparison.OrdinalIgnoreCase));
        }

        // Tri cohérent conservé sur toutes les pages de la pagination (EF013, EF014)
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

        cartesFiltreesCompletes = requete.ToList();
        NombreResultats = cartesFiltreesCompletes.Count;
        EstVide = NombreResultats == 0 && !EstOccupe;

        NombreTotalPages = cartesFiltreesCompletes.Count == 0
            ? 1
            : (int)Math.Ceiling((double)cartesFiltreesCompletes.Count / TaillePage);

        PageActuelle = 1;
        SaisiePage = "1";
        MettreAJourPageCatalogue();
    }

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

    [RelayCommand]
    private void AllerAPage()
    {
        if (int.TryParse(SaisiePage?.Trim(), out int numeroPage))
        {
            if (numeroPage < 1)
                numeroPage = 1;
            if (numeroPage > NombreTotalPages)
                numeroPage = NombreTotalPages;

            PageActuelle = numeroPage;
            SaisiePage = PageActuelle.ToString();
            MettreAJourPageCatalogue();
        }
        else
        {
            SaisiePage = PageActuelle.ToString();
        }
    }

    /// <summary>
    /// Découpe sans doublon les 14 cartes correspondant à la page courante (EF014)
    /// </summary>
    private void MettreAJourPageCatalogue()
    {
        int indexDepart = (PageActuelle - 1) * TaillePage;
        var pageCartes = cartesFiltreesCompletes
            .Skip(indexDepart)
            .Take(TaillePage)
            .ToList();

        Cartes = new ObservableCollection<Carte>(pageCartes);
    }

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

    [RelayCommand]
    private void Rechercher()
    {
        AppliquerFiltres();
    }

    [RelayCommand]
    public void FiltrerParRarete(string rarete)
    {
        RareteSelectionnee = string.IsNullOrWhiteSpace(rarete) ? "TOUTES" : rarete;
    }

    [RelayCommand]
    public void TrierPar(string? critere)
    {
        CritereTri = string.IsNullOrWhiteSpace(critere) ? "AZ" : critere.Trim().ToUpperInvariant();
        AppliquerFiltres();
    }

    private static int ObtenirOrdreRarete(string? rarete)
    {
        string r = (rarete ?? "").Trim().ToUpperInvariant();
        if (r == "LÉGENDAIRE" || r == "LEGENDAIRE") return 4;
        if (r == "ÉPIQUE" || r == "EPIQUE") return 3;
        if (r == "RARE") return 2;
        if (r == "PEU COMMUNE") return 1;
        return 0;
    }

    [RelayCommand]
    public void ReinitialiserFiltres()
    {
        TexteRecherche = "";
        MarqueSelectionnee = "Toutes les marques";
        RareteSelectionnee = "TOUTES";
        CritereTri = "AZ";
        AppliquerFiltres();
    }

    /// <summary>
    /// Navigue vers la fiche détaillée de la voiture sélectionnée (EF020)
    /// </summary>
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
            await Shell.Current.GoToAsync(nameof(FicheCartePage), parametres);
        }

        CarteSelectionnee = null;
    }

    #endregion
}
