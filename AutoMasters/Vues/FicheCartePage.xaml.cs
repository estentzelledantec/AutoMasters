using AutoMasters.VuesModeles;

namespace AutoMasters.Vues;

/// <summary>
/// Code-behind de la fiche détaillée d'une carte (caractéristiques, graphique de cotation et offres actives).
/// Liée à : FicheCarteVueModele, AppShell
/// </summary>
public partial class FicheCartePage : ContentPage
{
    #region Attributs

    private readonly FicheCarteVueModele vueModele;

    #endregion

    #region Constructeurs

    /// <summary>
    /// Initialise la fiche carte et attache le FicheCarteVueModele en tant que BindingContext.
    /// Liée à : FicheCarteVueModele, MauiProgram
    /// </summary>
    public FicheCartePage(FicheCarteVueModele vueModele)
    {
        InitializeComponent();
        this.vueModele = vueModele;
        // BindingContext permet au XAML d'afficher les données de la carte sélectionnée
        BindingContext = vueModele;
    }

    /// <summary>
    /// Constructeur par défaut qui crée un FicheCarteVueModele si aucune injection n'a lieu.
    /// Liée à : FicheCarteVueModele
    /// </summary>
    public FicheCartePage() : this(new FicheCarteVueModele())
    {
    }

    #endregion

    #region Getter/Setter

    #endregion

    #region Methodes

    /// <summary>
    /// Active le suivi temps réel et les minutages de la fiche lorsque la page apparaît à l'écran.
    /// Liée à : FicheCarteVueModele
    /// </summary>
    protected override void OnAppearing()
    {
        base.OnAppearing();
        vueModele.ActiverPage();
    }

    /// <summary>
    /// Arrête les abonnements et timers de la fiche lorsque l'utilisateur revient en arrière.
    /// Liée à : FicheCarteVueModele
    /// </summary>
    protected override void OnDisappearing()
    {
        vueModele.DesactiverPage();
        base.OnDisappearing();
    }

    #endregion
}
