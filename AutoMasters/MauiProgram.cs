using Microsoft.Extensions.Logging;
using AutoMasters.Services;
using AutoMasters.Vues;
using AutoMasters.VuesModeles;

namespace AutoMasters;

public static class MauiProgram
{
    #region Attributs

    #endregion

    #region Constructeurs

    #endregion

    #region Getter/Setter

    #endregion

    #region Methodes

    /// <summary>
    /// Configure l'injection de dépendances des services (API REST et SignalR), des ViewModels et des Pages
    /// </summary>
    public static MauiApp CreateMauiApp()
    {
        var constructeur = MauiApp.CreateBuilder();
        constructeur
            .UseMauiApp<App>()
            .ConfigureFonts(polices =>
            {
                polices.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
                polices.AddFont("OpenSans-Semibold.ttf", "OpenSansSemibold");
            });

#if DEBUG
        constructeur.Logging.AddDebug();
#endif

        // === [1] ARCHITECTURE MVVM & INJECTION DE DEPENDANCES (Ewenn) ===
        // AddSingleton : une seule instance partagée dans toute l'application (ici l'API et le client SignalR)
        // On passe par les interfaces IServiceAPI / IServiceTempsReel pour pouvoir brancher un faux serveur dans les tests unitaires
        // Enregistrement des contrats et implémentations des services (ENF007 / §13.3)
        constructeur.Services.AddSingleton<IServiceTempsReel>(sp => ServiceAPI.Instance.ClientTempsReel);
        constructeur.Services.AddSingleton<ServiceAPI>(sp => ServiceAPI.Instance);
        constructeur.Services.AddSingleton<IServiceAPI>(sp => sp.GetRequiredService<ServiceAPI>());
        constructeur.Services.AddSingleton<AppShell>();

        // AddTransient : crée une nouvelle instance du ViewModel ou de la Page à chaque fois qu'on en a besoin
        // Enregistrement des ViewModels MVVM
        constructeur.Services.AddTransient<ConnexionVueModele>();
        constructeur.Services.AddTransient<CatalogueVueModele>();
        constructeur.Services.AddTransient<FicheCarteVueModele>();
        constructeur.Services.AddTransient<MarcheVueModele>();
        constructeur.Services.AddTransient<CreationOffreVueModele>();
        constructeur.Services.AddTransient<GarageVueModele>();
        constructeur.Services.AddTransient<BoosterVueModele>();
        constructeur.Services.AddTransient<OrdresVueModele>();
        constructeur.Services.AddTransient<ActiviteVueModele>();

        // Enregistrement des Vues XAML
        constructeur.Services.AddTransient<ConnexionPage>();
        constructeur.Services.AddTransient<CataloguePage>();
        constructeur.Services.AddTransient<FicheCartePage>();
        constructeur.Services.AddTransient<MarchePage>();
        constructeur.Services.AddTransient<CreationOffrePage>();
        constructeur.Services.AddTransient<GaragePage>();
        constructeur.Services.AddTransient<OrdresPage>();
        constructeur.Services.AddTransient<ActivitePage>();

        return constructeur.Build();
    }

    #endregion
}
