using AutoMasters.VuesModeles;

namespace AutoMasters.Vues;

/// <summary>
/// Code-behind de la page permettant de mettre en vente une carte du garage sur le marché.
/// Liée à : CreationOffreVueModele, AppShell
/// </summary>
public partial class CreationOffrePage : ContentPage
{
    #region Attributs

    private readonly CreationOffreVueModele vueModele;

    #endregion

    #region Constructeurs

    /// <summary>
    /// Initialise la page de création d'offre et associe son interface au CreationOffreVueModele.
    /// Liée à : CreationOffreVueModele, MauiProgram
    /// </summary>
    public CreationOffrePage(CreationOffreVueModele vueModele)
    {
        InitializeComponent();
        this.vueModele = vueModele;
        // BindingContext relie les champs de formulaire XAML au ViewModel
        BindingContext = vueModele;
    }

    /// <summary>
    /// Constructeur sans paramètre instanciant un CreationOffreVueModele par défaut.
    /// Liée à : CreationOffreVueModele
    /// </summary>
    public CreationOffrePage() : this(new CreationOffreVueModele())
    {
    }

    #endregion

    #region Getter/Setter

    #endregion

    #region Methodes

    /// <summary>
    /// Recharge la liste des cartes disponibles dans le garage à chaque ouverture de la page.
    /// Liée à : CreationOffreVueModele
    /// </summary>
    protected override void OnAppearing()
    {
        base.OnAppearing();
        // Lancement asynchrone sans bloquer le rendu de la vue
        _ = vueModele.ChargerVehiculesGarageAsync();
    }

    #endregion
}
