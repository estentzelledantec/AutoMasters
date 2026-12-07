using AutoMasters.Services;

namespace AutoMasters;

/// <summary>
/// Classe principale de l'application .NET MAUI chargée d'initialiser les ressources XAML, la fenêtre de démarrage
/// et la suspension des flux temps réel lorsque l'application passe en arrière-plan (ENF010).
/// Liée à : AppShell, MauiProgram, ServiceAPI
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
    /// Crée et retourne la fenêtre principale de l'application contenant AppShell et branche les événements Stopped et Resumed pour éviter toute rafale réseau en arrière-plan (ENF010).
    /// Liée à : AppShell, ServiceAPI
    /// </summary>
    protected override Window CreateWindow(IActivationState? activationState)
    {
        // IActivationState représente l'état d'ouverture transmis par le système (Android ou Windows)
        var fenetre = new Window(new AppShell());
        // Stopped et Resumed permettent de couper SignalR et les actualisations lorsque l'application passe en arrière-plan sur Android
        fenetre.Stopped += (_, _) => _ = ServiceAPI.Instance.SuspendreFluxArrierePlanAsync();
        fenetre.Resumed += (_, _) => _ = ServiceAPI.Instance.ReprendreFluxAvantPlanAsync();
        return fenetre;
    }

    #endregion
}
