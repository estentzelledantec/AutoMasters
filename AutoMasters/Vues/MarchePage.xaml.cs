using AutoMasters.VuesModeles;

namespace AutoMasters.Vues;

/// <summary>
/// Code-behind de la page Marché regroupant les offres de vente actives et les réservations.
/// Liée à : MarcheVueModele, AppShell
/// </summary>
public partial class MarchePage : ContentPage
{
    #region Attributs

    private readonly MarcheVueModele vueModele;

    #endregion

    #region Constructeurs

    /// <summary>
    /// Initialise la page Marché et configure son BindingContext avec le MarcheVueModele fourni.
    /// Liée à : MarcheVueModele, MauiProgram
    /// </summary>
    public MarchePage(MarcheVueModele vueModele)
    {
        InitializeComponent();
        this.vueModele = vueModele;
        // BindingContext relie les listes d'offres et les boutons d'achat/réservation au ViewModel
        BindingContext = vueModele;
    }

    /// <summary>
    /// Constructeur sans paramètre créant un MarcheVueModele par défaut.
    /// Liée à : MarcheVueModele
    /// </summary>
    public MarchePage() : this(new MarcheVueModele())
    {
    }

    #endregion

    #region Getter/Setter

    #endregion

    #region Methodes

    /// <summary>
    /// Déclenche le rafraîchissement des offres du marché et le décompte des réservations à l'affichage.
    /// Liée à : MarcheVueModele
    /// </summary>
    protected override void OnAppearing()
    {
        base.OnAppearing();
        // Exécution asynchrone sans bloquer le thread d'affichage
        _ = vueModele.ActiverPageAsync();
    }

    /// <summary>
    /// Arrête le suivi temps réel et les timers de réservation lorsque la page disparaît.
    /// Liée à : MarcheVueModele
    /// </summary>
    protected override void OnDisappearing()
    {
        vueModele.DesactiverPage();
        base.OnDisappearing();
    }

    #endregion
}
