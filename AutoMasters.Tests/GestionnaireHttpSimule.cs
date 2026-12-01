using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace AutoMasters.Tests;

/// <summary>
/// Gestionnaire HTTP simulé permettant de tester ServiceAPI et les ViewModels de façon 100 % déterministe sans réseau externe (§14.1)
/// </summary>
public class GestionnaireHttpSimule : HttpMessageHandler
{
    #region Attributs

    private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> fonctionReponse;
    private readonly List<EnregistrementRequete> requetesRecues = new List<EnregistrementRequete>();

    #endregion

    #region Constructeurs

    public GestionnaireHttpSimule(Func<HttpRequestMessage, HttpResponseMessage> repondeurSynchrone)
    {
        fonctionReponse = (req, _) => Task.FromResult(repondeurSynchrone(req));
    }

    public GestionnaireHttpSimule(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> repondeurAsynchrone)
    {
        fonctionReponse = repondeurAsynchrone;
    }

    #endregion

    #region Getter/Setter

    public IReadOnlyList<EnregistrementRequete> RequetesRecues => requetesRecues;

    #endregion

    #region Methodes

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        string corps = request.Content != null
            ? await request.Content.ReadAsStringAsync(cancellationToken)
            : "";

        string? cleIdempotence = null;
        if (request.Headers.TryGetValues("Idempotency-Key", out var valeursIdempotence))
        {
            foreach (var v in valeursIdempotence)
            {
                cleIdempotence = v;
                break;
            }
        }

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

    public static HttpResponseMessage CreerReponseJson(HttpStatusCode statut, string json, string? idCorrelation = null)
    {
        var reponse = new HttpResponseMessage(statut)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

        if (!string.IsNullOrWhiteSpace(idCorrelation))
        {
            reponse.Headers.TryAddWithoutValidation("X-Correlation-ID", idCorrelation);
        }

        return reponse;
    }

    #endregion
}

/// <summary>
/// Trace d'une requête HTTP capturée pendant l'exécution d'un test automatisé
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
