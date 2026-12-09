using System;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AutoMasters.Modeles;
using AutoMasters.Services;
using Microsoft.Maui.Controls;

namespace AutoMasters.VuesModeles;

/// <summary>
/// ViewModel de la page d'authentification : connexion JWT (POST /auth/login) et création de compte officielle (POST /auth/register)
/// avec dotation initiale serveur et 3 boosters gratuits (EF001 à EF004).
/// </summary>
public partial class ConnexionVueModele : ObservableObject
{
    #region Attributs

    // Service gérant l'authentification JWT et la création de compte sur l'API
    private readonly IServiceAPI serviceApi;

    // [ObservableProperty] crée les propriétés liées aux champs de saisie de ConnexionPage
    [ObservableProperty]
    private string identifiant = "";

    [ObservableProperty]
    private string nomAffichage = "";

    [ObservableProperty]
    private string motDePasse = "";

    // [NotifyPropertyChangedFor] met à jour automatiquement le texte des boutons lors du passage Connexion / Inscription
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TexteBoutonPrincipal))]
    [NotifyPropertyChangedFor(nameof(TexteBasculeMode))]
    private bool estModeInscription;

    // Message d'erreur ou de retour affiché sous le formulaire
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AUnMessage))]
    private string message = "";

    // Désactive le bouton pendant l'appel réseau pour éviter les doubles envois
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EstDisponible))]
    private bool estOccupe;

    #endregion

    #region Constructeurs

    /// <summary>
    /// Constructeur par défaut utilisant l'instance globale de ServiceAPI.
    /// Lié à : ServiceAPI, ConnexionPage.
    /// </summary>
    public ConnexionVueModele() : this(ServiceAPI.Instance)
    {
    }

    /// <summary>
    /// Constructeur du ViewModel de connexion acceptant l'interface IServiceAPI pour l'injection de dépendances et les tests unitaires.
    /// Lié à : IServiceAPI, ServiceAPI, ConnexionPage.
    /// </summary>
    public ConnexionVueModele(IServiceAPI? serviceApi)
    {
        this.serviceApi = serviceApi ?? ServiceAPI.Instance;
    }

    #endregion

    #region Getter/Setter

    public bool EstDisponible => !EstOccupe;

    public bool AUnMessage => !string.IsNullOrWhiteSpace(Message);

    public string TexteBoutonPrincipal => EstModeInscription ? "CRÉER MON COMPTE" : "SE CONNECTER";

    public string TexteBasculeMode => EstModeInscription
        ? "Déjà inscrit ? Se connecter"
        : "Pas encore de compte ? Créer un compte joueur";

    #endregion

    #region Methodes

    // === [2] CONNEXION JWT, INSCRIPTION & RESTAURATION DE SESSION (Ewenn) ===
    /// <summary>
    /// Tente de restaurer automatiquement une session JWT déjà présente dans SecureStorage au lancement de l'application (REC01).
    /// Reste sur ConnexionPage si aucun jeton valide n'est stocké (par exemple après une déconnexion propre).
    /// Liée à : ConnexionPage, CataloguePage, IServiceAPI, ServiceAPI.
    /// </summary>
    public async Task<bool> TenterRestaurationSessionAsync()
    {
        // Si une connexion est déjà en cours, "return false;" arrête la méthode tout de suite
        if (EstOccupe)
            return false;

        try
        {
            // string? signifie que la variable peut être null (si aucun jeton n'est sauvegardé dans SecureStorage)
            string? jetonRestaure = await serviceApi.RestaurerAuthentificationAsync();
            if (!string.IsNullOrWhiteSpace(jetonRestaure))
            {
                Message = "";
                // Shell.Current est le gestionnaire de navigation MAUI défini dans AppShell.xaml (barre d'onglets + routes)
                if (Shell.Current != null)
                {
                    // Le préfixe "//" remplace la page Connexion dans l'historique : le bouton Retour Android ne peut plus y revenir
                    await Shell.Current.GoToAsync("//OngletsPrincipaux/Catalogue");
                }
                return true;
            }
        }
        catch
        {
            // En cas d'erreur de lecture du coffre chiffré, laisse simplement l'utilisateur se connecter
        }

        return false;
    }

    /// <summary>
    /// Inverse l'affichage du formulaire entre la connexion classique et la création d'un nouveau compte joueur, tout en effaçant le mot de passe saisi.
    /// Liée à : ConnexionPage.
    /// </summary>
    // [RelayCommand] génère BasculerModeInscriptionCommand pour le lien de bascule dans le XAML
    [RelayCommand]
    public void BasculerModeInscription()
    {
        EstModeInscription = !EstModeInscription;
        Message = "";
        MotDePasse = "";
    }

    /// <summary>
    /// Contrôle les champs saisis, appelle POST /auth/login (ou POST /auth/register en mode inscription) puis ouvre la page du Catalogue si le jeton JWT est valide.
    /// Liée à : ConnexionPage, CataloguePage, IServiceAPI, ServiceAPI, ReponseConnexion, LimitationDebitApiException.
    /// </summary>
    // [RelayCommand] relie le bouton principal du formulaire à cette méthode asynchrone
    [RelayCommand]
    public async Task SeConnecterAsync()
    {
        // "return;" tout seul dans une méthode async Task veut dire : on arrête ici sans exécuter la suite (évite le double clic)
        if (EstOccupe)
            return;

        Message = "";

        if (string.IsNullOrWhiteSpace(Identifiant) || string.IsNullOrWhiteSpace(MotDePasse))
        {
            Message = "Veuillez saisir votre identifiant et votre mot de passe.";
            // Sortie anticipée : si les champs sont vides, on n'appelle pas le serveur
            return;
        }

        string identifiantSaisi = Identifiant.Trim();

        if (EstModeInscription)
        {
            if (identifiantSaisi.Length < 3 || identifiantSaisi.Length > 32)
            {
                Message = "L'identifiant doit contenir entre 3 et 32 caractères (lettres, chiffres, ., _ ou -).";
                return;
            }

            // Requête LINQ Any(...) : vérifie la robustesse minimale du mot de passe (majuscule, minuscule et chiffre)
            if (MotDePasse.Length < 10 ||
                !MotDePasse.Any(char.IsUpper) ||
                !MotDePasse.Any(char.IsLower) ||
                !MotDePasse.Any(char.IsDigit))
            {
                Message = "Le mot de passe d'inscription doit contenir au moins 10 caractères, une majuscule, une minuscule et un chiffre.";
                return;
            }
        }

        EstOccupe = true;

        try
        {
            // Opérateur ternaire "? :" : si EstModeInscription est vrai on appelle /auth/register, sinon /auth/login
            ReponseConnexion reponse = EstModeInscription
                ? await serviceApi.InscrireCompteAsync(identifiantSaisi, NomAffichage, MotDePasse)
                : await serviceApi.SeConnecterAsync(identifiantSaisi, MotDePasse);

            if (reponse != null && !string.IsNullOrWhiteSpace(reponse.JetonAcces))
            {
                // On vide immédiatement le mot de passe en mémoire une fois connecté (ENF008 / §12)
                MotDePasse = string.Empty;
                EstModeInscription = false;
                Message = "";

                if (Shell.Current != null)
                {
                    // Shell.Current.GoToAsync("//...") bascule vers les onglets principaux sans permettre de revenir à la connexion par le bouton Retour
                    await Shell.Current.GoToAsync("//OngletsPrincipaux/Catalogue");
                }
            }
            else
            {
                MotDePasse = string.Empty;
                Message = "Identifiants invalides. Vérifiez votre identifiant et votre mot de passe.";
            }
        }
        catch (LimitationDebitApiException ex429)
        {
            MotDePasse = string.Empty;
            Message = $"⏸️ {ex429.Message}";
        }
        catch (ArgumentException)
        {
            MotDePasse = string.Empty;
            Message = "L'identifiant et le mot de passe sont obligatoires.";
        }
        catch (Exception ex)
        {
            MotDePasse = string.Empty;

            string details = ex.Message ?? "";
            // StringComparison.OrdinalIgnoreCase analyse le message d'erreur sans sensibilité à la casse pour distinguer erreur 401 et panne réseau
            if (!EstModeInscription &&
                (details.Contains("401") ||
                 details.Contains("Unauthorized", StringComparison.OrdinalIgnoreCase) ||
                 details.Contains("invalide", StringComparison.OrdinalIgnoreCase) ||
                 details.Contains("refusée", StringComparison.OrdinalIgnoreCase) ||
                 details.Contains("expirée", StringComparison.OrdinalIgnoreCase)))
            {
                Message = "Identifiants invalides. Vérifiez votre identifiant et votre mot de passe.";
            }
            else if (ex is HttpRequestException ||
                     details.Contains("joindre le serveur", StringComparison.OrdinalIgnoreCase) ||
                     details.Contains("connexion réseau", StringComparison.OrdinalIgnoreCase))
            {
                Message = "Impossible de joindre le serveur API. Vérifiez votre connexion réseau.";
            }
            else
            {
                Message = details.Length > 0 ? details : "Une erreur est survenue lors de l'authentification. Veuillez réessayer.";
            }
        }
        finally
        {
            EstOccupe = false;
        }
    }

    #endregion
}
