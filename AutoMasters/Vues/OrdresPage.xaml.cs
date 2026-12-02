using AutoMasters.VuesModeles;

namespace AutoMasters.Vues;

/// <summary>
/// Code-behind de la page Ordres permettant de gérer les ordres conditionnels d'achat et de vente.
/// Liée à : OrdresVueModele, AppShell
/// </summary>
public partial class OrdresPage : ContentPage
{
    #region Attributs

    private readonly OrdresVueModele vueModele;

    #endregion

    #region Constructeurs

    /// <summary>
    /// Initialise la page Ordres et rattache l'interface XAML au OrdresVueModele.
    /// Liée à : OrdresVueModele, MauiProgram
    /// </summary>
    public OrdresPage(OrdresVueModele vueModele)
    {
        InitializeComponent();
        this.vueModele = vueModele;
        // BindingContext connecte les formulaires d'ordres automatiques et la liste affichée au ViewModel
        BindingContext = vueModele;
    }

    /// <summary>
    /// Constructeur sans paramètre instanciant un OrdresVueModele par défaut.
    /// Liée à : OrdresVueModele
    /// </summary>
    public OrdresPage() : this(new OrdresVueModele())
    {
    }

    #endregion

    #region Getter/Setter

    #endregion

    #region Methodes

    /// <summary>
    /// Charge les ordres conditionnels et active l'écoute temps réel à l'ouverture de la page.
    /// Liée à : OrdresVueModele
    /// </summary>
    protected override void OnAppearing()
    {
        base.OnAppearing();
        // Lancement asynchrone afin de ne pas figer l'écran pendant l'appel réseau
        _ = vueModele.ActiverPageAsync();
    }

    /// <summary>
    /// Désactive les abonnements temps réel du ViewModel lorsque l'utilisateur quitte la page.
    /// Liée à : OrdresVueModele
    /// </summary>
    protected override void OnDisappearing()
    {
        vueModele.DesactiverPage();
        base.OnDisappearing();
    }

    #endregion
}
