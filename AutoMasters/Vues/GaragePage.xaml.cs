using AutoMasters.VuesModeles;

namespace AutoMasters.Vues;

/// <summary>
/// Code-behind de la page Garage affichant le portefeuille de cartes possédées et les boosters gratuits.
/// Liée à : GarageVueModele, AppShell
/// </summary>
public partial class GaragePage : ContentPage
{
    #region Attributs

    private readonly GarageVueModele vueModele;

    #endregion

    #region Constructeurs

    /// <summary>
    /// Initialise la page Garage et relie son interface XAML au GarageVueModele.
    /// Liée à : GarageVueModele, MauiProgram
    /// </summary>
    public GaragePage(GarageVueModele vueModele)
    {
        InitializeComponent();
        this.vueModele = vueModele;
        // BindingContext lie la collection de cartes et les actions du Garage au ViewModel
        BindingContext = vueModele;
    }

    /// <summary>
    /// Constructeur sans paramètre instanciant un GarageVueModele par défaut.
    /// Liée à : GarageVueModele
    /// </summary>
    public GaragePage() : this(new GarageVueModele())
    {
    }

    #endregion

    #region Getter/Setter

    #endregion

    #region Methodes

    /// <summary>
    /// Lance l'actualisation du portefeuille, du stock de boosters et des abonnements temps réel à l'affichage.
    /// Liée à : GarageVueModele
    /// </summary>
    protected override void OnAppearing()
    {
        base.OnAppearing();
        // Lancement asynchrone non bloquant pour garder l'interface fluide
        _ = vueModele.ActiverPageAsync();
    }

    /// <summary>
    /// Met en pause les timers (compte à rebours booster) et écouteurs quand la page n'est plus visible.
    /// Liée à : GarageVueModele
    /// </summary>
    protected override void OnDisappearing()
    {
        vueModele.DesactiverPage();
        base.OnDisappearing();
    }

    #endregion
}
