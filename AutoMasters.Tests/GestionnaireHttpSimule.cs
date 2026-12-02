using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AutoMasters.Tests;

// HttpMessageHandler est la classe .NET qui intercepte les appels réseau envoyés par HttpClient.
// En héritant de cette classe, on remplace les vrais appels serveur par des réponses contrôlées en mémoire.
/// <summary>
/// Gestionnaire HTTP simulé permettant de tester ServiceAPI et les ViewModels de façon 100 pour cent déterministe sans réseau externe (§14.1).
/// Utilisé par l'ensemble des tests de ServiceAPI et des ViewModels.
/// </summary>
public class GestionnaireHttpSimule : HttpMessageHandler
{
    #region Attributs

    // Fonction asynchrone (délégué Func) chargée de construire la réponse simulée pour chaque requête interceptée.
    private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> fonctionReponse;
    // Historique en mémoire de toutes les requêtes reçues pendant le test afin de pouvoir les contrôler avec Assert.
    private readonly List<EnregistrementRequete> requetesRecues = new List<EnregistrementRequete>();

    #endregion

    #region Constructeurs

    /// <summary>
    /// Initialise le gestionnaire simulé avec un répondeur synchrone simple pour les scénarios sans délai réseau.
    /// Teste : outil de simulation utilisé pour ServiceAPI et les ViewModels.
    /// </summary>
    public GestionnaireHttpSimule(Func<HttpRequestMessage, HttpResponseMessage> repondeurSynchrone)
    {
        // Task.FromResult enveloppe le résultat immédiat dans une tâche déjà terminée pour correspondre à la signature asynchrone.
        fonctionReponse = (req, _) => Task.FromResult(repondeurSynchrone(req));
    }

    /// <summary>
    /// Initialise le gestionnaire simulé avec un répondeur asynchrone, utile pour simuler des délais, de la concurrence ou des annulations via CancellationToken.
    /// Teste : outil de simulation utilisé pour ServiceAPI et les ViewModels.
    /// </summary>
    public GestionnaireHttpSimule(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> repondeurAsynchrone)
    {
        fonctionReponse = repondeurAsynchrone;
    }

    #endregion

    #region Getter/Setter

    /// <summary>
    /// Expose en lecture seule la liste des requêtes HTTP interceptées pendant le test.
    /// </summary>
    public IReadOnlyList<EnregistrementRequete> RequetesRecues => requetesRecues;

    #endregion

    #region Methodes

    /// <summary>
    /// Intercepte chaque requête sortante de HttpClient, enregistre ses informations clés (méthode, URL, corps JSON, jeton JWT, clé d'idempotence et identifiant de corrélation), puis renvoie la réponse simulée.
    /// Teste : outil de simulation réseau utilisé pour vérifier les appels de ServiceAPI.
    /// </summary>
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        // Lit le contenu JSON envoyé dans la requête (ou chaîne vide si la requête n'a pas de corps).
        string corps = request.Content != null
            ? await request.Content.ReadAsStringAsync(cancellationToken)
            : "";

        // TryGetValues récupère de façon sûre l'en-tête Idempotency-Key (évite un doublon de paiement ou d'ouverture de booster).
        string? cleIdempotence = null;
        if (request.Headers.TryGetValues("Idempotency-Key", out var valeursIdempotence))
        {
            foreach (var v in valeursIdempotence)
            {
                cleIdempotence = v;
                break;
            }
        }

        // Récupère l'en-tête X-Correlation-ID servant à tracer une requête côté client et serveur.
        string? correlation = null;
        if (request.Headers.TryGetValues("X-Correlation-ID", out var valeursCorrelation))
        {
            foreach (var v in valeursCorrelation)
            {
                correlation = v;
                break;
            }
        }

        requetesRecues.Add(new EnregistrementRequete(
            request.Method.Method,
            request.RequestUri?.PathAndQuery ?? "",
            corps,
            request.Headers.Authorization?.Parameter,
            cleIdempotence,
            correlation));

        return await fonctionReponse(request, cancellationToken);
    }

    /// <summary>
    /// Construit une réponse HTTP simulée au format JSON avec le code de statut voulu et un identifiant de corrélation optionnel.
    /// Teste : méthode utilitaire utilisée dans tous les tests de ServiceAPI et des ViewModels.
    /// </summary>
    public static HttpResponseMessage CreerReponseJson(HttpStatusCode statut, string json, string? idCorrelation = null)
    {
        // StringContent prépare le corps JSON en UTF-8 avec le type MIME application/json.
        var reponse = new HttpResponseMessage(statut)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

        if (!string.IsNullOrWhiteSpace(idCorrelation))
        {
            // TryAddWithoutValidation ajoute l'en-tête personnalisé sans déclencher d'erreur de validation stricte sur son format.
            reponse.Headers.TryAddWithoutValidation("X-Correlation-ID", idCorrelation);
        }

        return reponse;
    }

    #endregion
}
