using AutoMasters.VuesModeles;

namespace AutoMasters.Vues;

/// <summary>
/// Code-behind de la page Catalogue présentant la liste des cartes automobiles et les filtres de recherche.
/// Liée à : CatalogueVueModele, AppShell
/// </summary>
public partial class CataloguePage : ContentPage
{
    #region Attributs

    private readonly CatalogueVueModele vueModele;

    #endregion

    #region Constructeurs

    /// <summary>
    /// Initialise la page Catalogue et attache le CatalogueVueModele comme source de données XAML.
    /// Liée à : CatalogueVueModele, MauiProgram
    /// </summary>
    public CataloguePage(CatalogueVueModele vueModele)
    {
        InitializeComponent();
        this.vueModele = vueModele;
        // BindingContext permet aux liaisons (Binding) du XAML d'accéder au ViewModel
        BindingContext = vueModele;
    }

    /// <summary>
    /// Constructeur sans paramètre qui instancie un CatalogueVueModele par défaut.
    /// Liée à : CatalogueVueModele
    /// </summary>
    public CataloguePage() : this(new CatalogueVueModele())
    {
    }

    #endregion

    #region Getter/Setter

    #endregion

    #region Methodes

    /// <summary>
    /// Active le catalogue (chargement initial et suivi des cours) quand la page devient visible.
    /// Liée à : CatalogueVueModele
    /// </summary>
    protected override void OnAppearing()
    {
        base.OnAppearing();
        // Lancement asynchrone sans bloquer l'affichage de la page
        _ = vueModele.ActiverPageAsync();
    }

    /// <summary>
    /// Libère les écouteurs actifs du catalogue lorsque l'utilisateur change d'onglet ou de page.
    /// Liée à : CatalogueVueModele
    /// </summary>
    protected override void OnDisappearing()
    {
        vueModele.DesactiverPage();
        base.OnDisappearing();
    }

    #endregion
}
