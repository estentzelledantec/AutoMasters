using Newtonsoft.Json;

namespace AutoMasters.Modeles;

/// <summary>
/// Classe envoyée en JSON lors de la connexion à l'API (POST /auth/login)
/// </summary>
public class DemandeConnexion
{
    #region Attributs

    private string identifiant = "";
    private string motDePasse = "";

    #endregion

    #region Constructeurs

    /// <summary>
    /// Constructeur vide utilisé pour la sérialisation ou l'initialisation par propriétés.
    /// Liée à : ServiceAPI, ConnexionVueModele
    /// </summary>
    public DemandeConnexion()
    {
    }

    /// <summary>
    /// Initialise une demande de connexion avec l'identifiant et le mot de passe saisis par l'utilisateur.
    /// Liée à : ServiceAPI, ConnexionVueModele
    /// </summary>
    public DemandeConnexion(string identifiant, string motDePasse)
    {
        this.identifiant = identifiant;
        this.motDePasse = motDePasse;
    }

    #endregion

    #region Getter/Setter

    [JsonProperty("username")]
    public string Identifiant
    {
        get => identifiant;
        set => identifiant = value ?? "";
    }

    [JsonProperty("password")]
    public string MotDePasse
    {
        get => motDePasse;
        set => motDePasse = value ?? "";
    }

    #endregion

    #region Methodes

    /// <summary>
    /// Vérifie que l'identifiant et le mot de passe sont bien remplis avant l'envoi vers l'API.
    /// Liée à : ServiceAPI, ConnexionVueModele
    /// </summary>
    public bool VerifierChamps()
    {
        return !string.IsNullOrWhiteSpace(Identifiant) && !string.IsNullOrWhiteSpace(MotDePasse);
    }

    #endregion
}
