using AutoMasters.VuesModeles;

namespace AutoMasters.Vues;

/// <summary>
/// Code-behind de la page de connexion et d'inscription au compte utilisateur.
/// Liée à : ConnexionVueModele, AppShell
/// </summary>
public partial class ConnexionPage : ContentPage
{
    #region Attributs

    #endregion

    #region Constructeurs

    /// <summary>
    /// Initialise la page de connexion et relie le formulaire XAML au ConnexionVueModele.
    /// Liée à : ConnexionVueModele, MauiProgram
    /// </summary>
    public ConnexionPage(ConnexionVueModele vueModele)
    {
        InitializeComponent();
        // BindingContext connecte les champs de saisie et les boutons XAML au ViewModel
        BindingContext = vueModele;
    }

    /// <summary>
    /// Constructeur par défaut qui crée une instance de ConnexionVueModele si aucune n'est injectée.
    /// Liée à : ConnexionVueModele
    /// </summary>
    public ConnexionPage() : this(new ConnexionVueModele())
    {
    }

    #endregion

    #region Getter/Setter

    #endregion

    #region Methodes

    /// <summary>
    /// Vérifie à l'affichage de la page si une session JWT sauvegardée dans SecureStorage peut être restaurée automatiquement (REC01).
    /// Liée à : ConnexionVueModele, ServiceAPI, AppShell.
    /// </summary>
    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (BindingContext is ConnexionVueModele vm)
        {
            _ = vm.TenterRestaurationSessionAsync();
        }
    }

    #endregion
}
