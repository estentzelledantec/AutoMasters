using System.Globalization;
using System.Resources;

namespace AutoMasters.Resources.Strings;

/// <summary>
/// Classe d'accès aux chaînes de caractères centralisées dans TextesApplication.resx (exigence ENF009).
/// Liée aux vues XAML (via x:Static) et aux ViewModels (CreationOffreVueModele, ConnexionPage, AppShell, ActivitePage).
/// </summary>
public static class TextesApplication
{
    #region Attributs

    // ResourceManager lit le fichier compilé TextesApplication.resx embarqué dans l'assembly AutoMasters
    private static readonly ResourceManager gestionnaireRessources =
        new("AutoMasters.Resources.Strings.TextesApplication", typeof(TextesApplication).Assembly);

    #endregion

    #region Constructeurs

    // Classe statique : pas de constructeur d'instance nécessaire

    #endregion

    #region Getter/Setter

    public static string NomApplication => LireTexte(nameof(NomApplication), "AutoMasters");
    public static string OngletConnexion => LireTexte(nameof(OngletConnexion), "Connexion");
    public static string OngletCatalogue => LireTexte(nameof(OngletCatalogue), "Catalogue");
    public static string OngletMarche => LireTexte(nameof(OngletMarche), "Marché");
    public static string OngletOrdres => LireTexte(nameof(OngletOrdres), "Ordres");
    public static string OngletGarage => LireTexte(nameof(OngletGarage), "Garage");
    public static string OngletActivite => LireTexte(nameof(OngletActivite), "Activité");

    public static string TitreAccesGarage => LireTexte(nameof(TitreAccesGarage), "Accès au Garage");
    public static string TitreNouveauPilote => LireTexte(nameof(TitreNouveauPilote), "Nouveau Pilote");
    public static string SousTitreConnexion => LireTexte(nameof(SousTitreConnexion), "Connectez-vous pour gérer votre collection, vos offres et vos boosters.");
    public static string SousTitreInscription => LireTexte(nameof(SousTitreInscription), "Créez votre compte joueur pour entrer sur la place de marché.");
    public static string LibelleIdentifiant => LireTexte(nameof(LibelleIdentifiant), "IDENTIFIANT");
    public static string LibelleNomAffichage => LireTexte(nameof(LibelleNomAffichage), "NOM D'AFFICHAGE");
    public static string LibelleMotDePasse => LireTexte(nameof(LibelleMotDePasse), "MOT DE PASSE");
    public static string DotationInitialeServeur => LireTexte(nameof(DotationInitialeServeur), "⚡ Dotation initiale serveur : 25 000 € · 1 carte offerte · 3 boosters gratuits");
    public static string BoutonDeconnexion => LireTexte(nameof(BoutonDeconnexion), "Déconnexion");

    public static string TitreOffrePublieeEnAttente => LireTexte(nameof(TitreOffrePublieeEnAttente), "Offre publiée — en attente d'un acheteur");
    public static string MessageActualisationSuspendue => LireTexte(nameof(MessageActualisationSuspendue), "Actualisation temporairement suspendue (données précédentes conservées).");
    public static string EtatVideActiviteTitre => LireTexte(nameof(EtatVideActiviteTitre), "Aucune opération enregistrée");
    public static string EtatVideActiviteDescription => LireTexte(nameof(EtatVideActiviteDescription), "Vos achats, ventes, réservations, ordres automatiques, cadeaux et notifications serveur apparaîtront ici.");
    public static string BoutonPublierOffre => LireTexte(nameof(BoutonPublierOffre), "+ PUBLIER UNE OFFRE DE VENTE");
    public static string EtatOperationEnCours => LireTexte(nameof(EtatOperationEnCours), "⏳ Opération en cours de validation par le serveur...");
    public static string TitreResultatInconnu => LireTexte(nameof(TitreResultatInconnu), "Résultat inconnu à vérifier");
    public static string TitreRefusServeur => LireTexte(nameof(TitreRefusServeur), "Opération refusée par le serveur");
    public static string TitreSuccesConfirme => LireTexte(nameof(TitreSuccesConfirme), "Succès confirmé par le serveur");

    #endregion

    #region Methodes

    /// <summary>
    /// Récupère une chaîne traduite dans TextesApplication.resx selon la culture active de l'appareil (ENF009).
    /// Appelée par toutes les propriétés statiques ci-dessus.
    /// </summary>
    private static string LireTexte(string cle, string valeurParDefaut)
    {
        // CultureInfo.CurrentUICulture permet d'adapter automatiquement la langue selon l'appareil
        return gestionnaireRessources.GetString(cle, CultureInfo.CurrentUICulture) ?? valeurParDefaut;
    }

    #endregion
}
