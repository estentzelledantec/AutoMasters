namespace AutoMasters;

/// <summary>
/// Classe principale de l'application .NET MAUI chargée d'initialiser les ressources XAML et la fenêtre de démarrage.
/// Liée à : AppShell, MauiProgram
/// </summary>
public partial class App : Application
{
    #region Attributs

    #endregion

    #region Constructeurs

    /// <summary>
    /// Initialise les ressources graphiques déclarées dans App.xaml au lancement de l'application.
    /// Liée à : App.xaml, MauiProgram
    /// </summary>
    public App()
    {
        // InitializeComponent charge le XAML associé (couleurs, styles globaux, etc.)
        InitializeComponent();
    }

    #endregion

    #region Getter/Setter

    #endregion

    #region Methodes

    /// <summary>
    /// Crée et retourne la fenêtre principale de l'application contenant la structure de navigation AppShell.
    /// Liée à : AppShell
    /// </summary>
    protected override Window CreateWindow(IActivationState? activationState)
    {
        // IActivationState représente l'état d'ouverture transmis par le système (Android ou Windows)
        return new Window(new AppShell());
    }

    #endregion
}
