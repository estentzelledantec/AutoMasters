namespace AutoMasters.Tests;

/// <summary>
/// Trace d'une requête HTTP capturée pendant l'exécution d'un test automatisé.
/// Permet de vérifier ensuite la méthode, l'URL, le JSON envoyé et les en-têtes techniques.
/// Liée à : GestionnaireHttpSimule
/// </summary>
public class EnregistrementRequete
{
    #region Attributs

    private readonly string methode;
    private readonly string cheminEtRequete;
    private readonly string corpsJson;
    private readonly string? jetonBearer;
    private readonly string? cleIdempotence;
    private readonly string? identifiantCorrelation;

    #endregion

    #region Constructeurs

    /// <summary>
    /// Crée un enregistrement immuable contenant les caractéristiques principales d'une requête HTTP interceptée.
    /// Teste : modèle utilitaire utilisé par GestionnaireHttpSimule.
    /// </summary>
    public EnregistrementRequete(
        string methode,
        string cheminEtRequete,
        string corpsJson,
        string? jetonBearer,
        string? cleIdempotence,
        string? identifiantCorrelation)
    {
        this.methode = methode;
        this.cheminEtRequete = cheminEtRequete;
        this.corpsJson = corpsJson;
        this.jetonBearer = jetonBearer;
        this.cleIdempotence = cleIdempotence;
        this.identifiantCorrelation = identifiantCorrelation;
    }

    #endregion

    #region Getter/Setter

    public string Methode => methode;
    public string CheminEtRequete => cheminEtRequete;
    public string CorpsJson => corpsJson;
    public string? JetonBearer => jetonBearer;
    public string? CleIdempotence => cleIdempotence;
    public string? IdentifiantCorrelation => identifiantCorrelation;

    #endregion

    #region Methodes

    #endregion
}
