using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;

namespace AutoMasters.Modeles;

/// <summary>
/// Reçu officiel d'ouverture d'un booster de 3 cartes renvoyé par POST /boosters/open (BoosterOpeningReceipt).
/// Liée à : StockBooster, CarteAttribueeBooster, Carte, ServiceAPI, BoosterVueModele, GarageVueModele
/// </summary>
public class Booster
{
    #region Attributs

    private string identifiantTransaction = "";
    private string statut = "";
    private DateTimeOffset dateOuvertureUtc = DateTimeOffset.UtcNow;
    private int disponiblesAuMomentOuverture;
    private DateTimeOffset? prochaineRechargeUtc;
    private string devise = "EUR";
    private string cleIdempotence = "";
    private List<CarteAttribueeBooster> cartesAttribuees = new List<CarteAttribueeBooster>();

    #endregion

    #region Constructeurs

    /// <summary>
    /// Constructeur vide utilisé lors de la désérialisation JSON du reçu d'ouverture POST /boosters/open.
    /// Liée à : CarteAttribueeBooster, ServiceAPI, BoosterVueModele, GarageVueModele
    /// </summary>
    public Booster()
    {
    }

    /// <summary>
    /// Initialise un reçu d'ouverture de booster avec son identifiant de transaction et ses cartes attribuées.
    /// Liée à : CarteAttribueeBooster, ServiceAPI, BoosterVueModele, GarageVueModele
    /// </summary>
    public Booster(
        string identifiantTransaction,
        string statut,
        IEnumerable<CarteAttribueeBooster> cartesAttribuees,
        int disponiblesAuMomentOuverture = 0,
        DateTimeOffset? dateOuvertureUtc = null,
        DateTimeOffset? prochaineRechargeUtc = null,
        string devise = "EUR",
        string cleIdempotence = "")
    {
        this.identifiantTransaction = identifiantTransaction ?? "";
        this.statut = statut ?? "";
        this.cartesAttribuees = (cartesAttribuees ?? Enumerable.Empty<CarteAttribueeBooster>()).ToList();
        this.disponiblesAuMomentOuverture = Math.Max(0, disponiblesAuMomentOuverture);
        this.dateOuvertureUtc = dateOuvertureUtc ?? DateTimeOffset.UtcNow;
        this.prochaineRechargeUtc = prochaineRechargeUtc;
        this.devise = string.IsNullOrWhiteSpace(devise) ? "EUR" : devise;
        this.cleIdempotence = cleIdempotence ?? "";
    }

    #endregion

    #region Getter/Setter

    [JsonProperty("transactionId")]
    public string IdentifiantTransaction
    {
        get => identifiantTransaction;
        set => identifiantTransaction = value ?? "";
    }

    [JsonProperty("status")]
    public string Statut
    {
        get => statut;
        set => statut = value ?? "";
    }

    [JsonProperty("openedAt")]
    public DateTimeOffset DateOuvertureUtc
    {
        get => dateOuvertureUtc;
        set => dateOuvertureUtc = value;
    }

    [JsonProperty("available")]
    public int DisponiblesAuMomentOuverture
    {
        get => disponiblesAuMomentOuverture;
        set => disponiblesAuMomentOuverture = Math.Max(0, value);
    }

    [JsonProperty("nextRechargeAt")]
    public DateTimeOffset? ProchaineRechargeUtc
    {
        get => prochaineRechargeUtc;
        set => prochaineRechargeUtc = value;
    }

    [JsonProperty("currency")]
    public string Devise
    {
        get => devise;
        set => devise = string.IsNullOrWhiteSpace(value) ? "EUR" : value;
    }

    public string CleIdempotence
    {
        get => cleIdempotence;
        set => cleIdempotence = value ?? "";
    }

    [JsonProperty("cards")]
    public List<CarteAttribueeBooster> CartesAttribuees
    {
        get => cartesAttribuees;
        set => cartesAttribuees = value ?? new List<CarteAttribueeBooster>();
    }

    #endregion

    #region Methodes

    public List<Carte> Cartes => cartesAttribuees.Select(c => c.Carte).ToList();

    /// <summary>
    /// Conformément au contrat serveur, une ouverture n'est valide que si transactionId est présent, status="succeeded" et 3 exemplaires avec copyId sont reçus.
    /// </summary>
    public bool EstValideParServeur
    {
        get
        {
            if (string.IsNullOrWhiteSpace(identifiantTransaction))
                return false;

            string s = statut.Trim().ToLowerInvariant();
            if (s != "succeeded" && s != "completed" && s != "ok")
                return false;

            if (cartesAttribuees.Count != 3)
                return false;

            return cartesAttribuees.All(c => !string.IsNullOrWhiteSpace(c.IdentifiantExemplaire) && c.Carte != null);
        }
    }

    public string DateOuvertureLocaleFormatee =>
        dateOuvertureUtc.ToLocalTime().ToString("dd/MM/yyyy à HH:mm:ss", CultureInfo.GetCultureInfo("fr-FR"));

    #endregion
}
