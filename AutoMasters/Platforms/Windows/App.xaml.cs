using Microsoft.UI.Xaml;

namespace AutoMasters.WinUI;

/// <summary>
/// Point de démarrage Windows fourni par le modèle MAUI.
/// </summary>
public partial class App : MauiWinUIApplication
{
	#region Attributs

	#endregion

	#region Constructeurs

	/// <summary>
	/// Initialise l'application Windows avant de créer l'application MAUI.
	/// Liée à : MauiProgram
	/// </summary>
	public App()
	{
		// Charge le fichier App.xaml spécifique à WinUI
		this.InitializeComponent();
	}

	#endregion

	#region Getter/Setter

	#endregion

	#region Methodes

	/// <summary>
	/// Construit et démarre l'application .NET MAUI partagée depuis la plateforme Windows (WinUI).
	/// Liée à : MauiProgram, AutoMasters.App
	/// </summary>
	protected override MauiApp CreateMauiApp() => MauiProgram.CreateMauiApp();

	#endregion
}
