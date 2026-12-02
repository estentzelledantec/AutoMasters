using System;
using Android.App;
using Android.Runtime;

namespace AutoMasters;

/// <summary>
/// Point d'entrée Android qui initialise l'application .NET MAUI via MauiProgram
/// </summary>
[Application]
public class MainApplication : MauiApplication
{
    #region Attributs

    #endregion

    #region Constructeurs

    /// <summary>
    /// Constructeur technique appelé par Android lors du démarrage de l'application.
    /// Liée à : MauiProgram
    /// </summary>
    // IntPtr est un pointeur natif vers l'objet Java/Android et JniHandleOwnership gère sa durée de vie en mémoire
    public MainApplication(IntPtr poignee, JniHandleOwnership propriete)
        : base(poignee, propriete)
    {
    }

    #endregion

    #region Getter/Setter

    #endregion

    #region Methodes

    /// <summary>
    /// Construit et démarre l'application .NET MAUI partagée depuis la plateforme Android.
    /// Liée à : MauiProgram, App
    /// </summary>
    protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();

    #endregion
}
