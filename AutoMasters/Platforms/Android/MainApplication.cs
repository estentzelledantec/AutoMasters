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

    public MainApplication(IntPtr poignee, JniHandleOwnership propriete)
        : base(poignee, propriete)
    {
    }

    #endregion

    #region Getter/Setter

    #endregion

    #region Methodes

    protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();

    #endregion
}
