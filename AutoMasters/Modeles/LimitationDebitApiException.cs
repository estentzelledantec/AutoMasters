using System;

namespace AutoMasters.Modeles;

/// <summary>
/// Exception levée lorsque le serveur renvoie HTTP 429 (Too Many Requests) ou lorsqu'une pause Retry-After est active.
/// Hérite d'InvalidOperationException pour rester compatible avec la gestion d'erreurs métier des ViewModels.
/// </summary>
public class LimitationDebitApiException : InvalidOperationException
{
    #region Attributs

    private readonly TimeSpan delaiReprise;
    private readonly DateTimeOffset repriseAutoriseeUtc;

    #endregion

    #region Constructeurs

    /// <summary>
    /// Crée une exception de limitation de débit (HTTP 429) avec le délai d'attente et l'heure UTC de reprise.
    /// Liée à : ServiceAPI et les ViewModels appelant l'API
    /// </summary>
    // TimeSpan représente la durée de pause imposée et DateTimeOffset l'instant exact de reprise en temps universel (UTC)
    public LimitationDebitApiException(string message, TimeSpan delaiReprise, DateTimeOffset repriseAutoriseeUtc)
        : base(message)
    {
        this.delaiReprise = delaiReprise < TimeSpan.Zero ? TimeSpan.Zero : delaiReprise;
        this.repriseAutoriseeUtc = repriseAutoriseeUtc;
    }

    #endregion

    #region Getter/Setter

    public TimeSpan DelaiReprise => delaiReprise;

    public DateTimeOffset RepriseAutoriseeUtc => repriseAutoriseeUtc;

    public int SecondesRestantes => Math.Max(1, (int)Math.Ceiling((repriseAutoriseeUtc - DateTimeOffset.UtcNow).TotalSeconds));

    #endregion

    #region Methodes

    #endregion
}
