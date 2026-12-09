using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AutoMasters.Modeles;
using AutoMasters.Services;

namespace AutoMasters.VuesModeles;

/// <summary>
/// ViewModel pilotant l'animation de découverte des 3 exemplaires reçus de POST /boosters/open (aucune génération locale de carte)
/// </summary>
public partial class BoosterVueModele : ObservableObject
{
    #region Attributs

    // Service API utilisé pour ouvrir le booster côté serveur
    private readonly IServiceAPI serviceApi;
    // Liste des 3 exemplaires officiellement tirés et renvoyés par le serveur
    private List<CarteAttribueeBooster> exemplairesServeur = new List<CarteAttribueeBooster>();

    // [ObservableProperty] génère la propriété observable et met à jour les segments et libellés via [NotifyPropertyChangedFor]
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Segment1Actif))]
    [NotifyPropertyChangedFor(nameof(Segment2Actif))]
    [NotifyPropertyChangedFor(nameof(Segment3Actif))]
    [NotifyPropertyChangedFor(nameof(TexteProgression))]
    [NotifyPropertyChangedFor(nameof(LibelleBoutonAction))]
    private int indexCarteActuelle;

    // Exemplaire actuellement affiché à l'écran pendant l'ouverture du booster
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CarteActuelle))]
    [NotifyPropertyChangedFor(nameof(LibelleRareteActuelle))]
    [NotifyPropertyChangedFor(nameof(IdentifiantExemplaireCourt))]
    private CarteAttribueeBooster? exemplaireActuel;

    // Indique si la carte courante est retournée (face visible) ou encore face cachée
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EstFaceCachee))]
    [NotifyPropertyChangedFor(nameof(LibelleBoutonAction))]
    private bool estRetournee;

    [ObservableProperty]
    private string identifiantTransaction = "";

    [ObservableProperty]
    private string message = "";

    #endregion

    #region Constructeurs

    /// <summary>
    /// Constructeur par défaut utilisant le singleton ServiceAPI.
    /// Lié à : ServiceAPI, GarageVueModele, GaragePage.
    /// </summary>
    public BoosterVueModele() : this(ServiceAPI.Instance)
    {
    }

    /// <summary>
    /// Constructeur avec injection de IServiceAPI pour faciliter les tests unitaires.
    /// Lié à : IServiceAPI, ServiceAPI, GarageVueModele.
    /// </summary>
    public BoosterVueModele(IServiceAPI? serviceApi)
    {
        this.serviceApi = serviceApi ?? ServiceAPI.Instance;
    }

    #endregion

    #region Getter/Setter

    // Événement déclenché une fois les 3 cartes révélées pour prévenir GarageVueModele de fermer la modale
    public event Action? SurBoosterTermine;

    public Carte? CarteActuelle => ExemplaireActuel?.Carte;

    public bool EstFaceCachee => !EstRetournee;

    public bool Segment1Actif => IndexCarteActuelle >= 0;

    public bool Segment2Actif => IndexCarteActuelle >= 1;

    public bool Segment3Actif => IndexCarteActuelle >= 2;

    public string TexteProgression => exemplairesServeur.Count > 0
        ? $"Exemplaire {IndexCarteActuelle + 1} sur {exemplairesServeur.Count} · Tirage officiel serveur"
        : "";

    public string LibelleRareteActuelle => CarteActuelle != null
        ? $"★ {CarteActuelle.Rarete}"
        : "";

    public string IdentifiantExemplaireCourt
    {
        get
        {
            string id = ExemplaireActuel?.IdentifiantExemplaire ?? "";
            if (string.IsNullOrWhiteSpace(id))
                return "";
            return id.Length > 8 ? $"Exemplaire #{id.Substring(0, 8)}" : $"Exemplaire #{id}";
        }
    }

    public string LibelleBoutonAction
    {
        get
        {
            if (!EstRetournee)
                return "RETOURNER LA CARTE ▶";
            if (IndexCarteActuelle < exemplairesServeur.Count - 1)
                return $"CARTE SUIVANTE ({IndexCarteActuelle + 2}/{exemplairesServeur.Count}) ▶";
            return "TERMINER & VOIR MON GARAGE";
        }
    }

    #endregion

    #region Methodes

    /// <summary>
    /// Initialise la séquence de découverte uniquement à partir des 3 cartes officielles reçues dans le reçu de POST /boosters/open.
    /// Liée à : Booster, CarteAttribueeBooster, GarageVueModele, GaragePage.
    /// </summary>
    public void ChargerDepuisRecuServeur(Booster recu)
    {
        if (recu == null || !recu.EstValideParServeur)
        {
            Message = "Le reçu d'ouverture renvoyé par le serveur est incomplet.";
            exemplairesServeur = new List<CarteAttribueeBooster>();
            ExemplaireActuel = null;
            return;
        }

        IdentifiantTransaction = recu.IdentifiantTransaction;
        exemplairesServeur = new List<CarteAttribueeBooster>(recu.CartesAttribuees);
        IndexCarteActuelle = 0;
        EstRetournee = false;
        ExemplaireActuel = exemplairesServeur[0];
        Message = "";
    }

    /// <summary>
    /// Demande au serveur d'ouvrir un booster via POST /boosters/open (avec clé d'idempotence) puis prépare l'affichage des 3 cartes tirées.
    /// Liée à : IServiceAPI, ServiceAPI, Booster, GarageVueModele.
    /// </summary>
    public async Task<Booster?> DemarrerOuvertureAsync(string? cleIdempotence = null)
    {
        Booster recu = await serviceApi.OuvrirBoosterAsync(cleIdempotence);
        ChargerDepuisRecuServeur(recu);
        return recu;
    }

    // === [6b] MODALE BOOSTER : REVELATION DES 3 CARTES RENVOYEES PAR LE SERVEUR (Ewenn) ===
    /// <summary>
    /// Gère le bouton principal de la modale : retourne la carte actuelle, passe à l'exemplaire suivant ou signale la fin du tirage après la 3e carte.
    /// Liée à : GaragePage, GarageVueModele, CarteAttribueeBooster.
    /// </summary>
    // [RelayCommand] expose ActionCarteSuivanteCommand au bouton principal de la fenêtre d'ouverture de booster
    [RelayCommand]
    public void ActionCarteSuivante()
    {
        // "?.Invoke()" déclenche l'événement seulement s'il a un abonné (évite un crash si null), puis "return;" sort de la méthode
        if (exemplairesServeur.Count == 0)
        {
            SurBoosterTermine?.Invoke();
            return;
        }

        // 1er clic sur une carte : on la retourne pour révéler la voiture et on sort avec "return;"
        if (!EstRetournee)
        {
            EstRetournee = true;
            return;
        }

        // 2e clic : s'il reste encore une carte sur les 3, on passe à la suivante face cachée et on sort
        if (IndexCarteActuelle < exemplairesServeur.Count - 1)
        {
            IndexCarteActuelle += 1;
            EstRetournee = false;
            ExemplaireActuel = exemplairesServeur[IndexCarteActuelle];
            return;
        }

        // Après la 3e carte révélée, on ferme la modale de booster
        SurBoosterTermine?.Invoke();
    }

    #endregion
}
