using AutoMasters.VuesModeles;

namespace AutoMasters.Vues;

/// <summary>
/// Code-behind de la page Activité affichant l'historique des transactions et les notifications.
/// Liée à : ActiviteVueModele, AppShell
/// </summary>
public partial class ActivitePage : ContentPage
{
    #region Attributs

    private readonly ActiviteVueModele vueModele;

    #endregion

    #region Constructeurs

    /// <summary>
    /// Constructeur par défaut utilisé par le XAML ou la navigation Shell lorsqu'aucun ViewModel n'est injecté.
    /// Liée à : ActiviteVueModele
    /// </summary>
    public ActivitePage() : this(new ActiviteVueModele())
    {
    }

    /// <summary>
    /// Initialise la page Activité et relie son interface XAML à son ViewModel via BindingContext.
    /// Liée à : ActiviteVueModele, MauiProgram
    /// </summary>
    public ActivitePage(ActiviteVueModele vueModele)
    {
        InitializeComponent();
        this.vueModele = vueModele;
        // BindingContext relie les éléments XAML aux propriétés et commandes du ViewModel (modèle MVVM)
        BindingContext = vueModele;
    }

    #endregion

    #region Getter/Setter

    #endregion

    #region Methodes

    /// <summary>
    /// Déclenche le chargement des activités et l'écoute temps réel à chaque affichage de la page.
    /// Liée à : ActiviteVueModele
    /// </summary>
    protected override void OnAppearing()
    {
        base.OnAppearing();
        // L'opérateur "_" lance la tâche asynchrone sans bloquer le thread principal de l'interface
        _ = vueModele.ActiverPageAsync();
    }

    /// <summary>
    /// Met en pause les abonnements du ViewModel lorsque l'utilisateur quitte la page Activité.
    /// Liée à : ActiviteVueModele
    /// </summary>
    protected override void OnDisappearing()
    {
        vueModele.DesactiverPage();
        base.OnDisappearing();
    }

    #endregion
}
