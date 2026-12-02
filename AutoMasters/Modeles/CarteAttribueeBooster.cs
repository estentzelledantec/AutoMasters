using Newtonsoft.Json;

namespace AutoMasters.Modeles;

/// <summary>
/// Exemplaire gratuit attribué lors de l'ouverture d'un booster officiel (BoosterCardAward).
/// Liée à : Booster, Carte, ServiceAPI, BoosterVueModele
/// </summary>
public class CarteAttribueeBooster
{
    #region Attributs

    private string identifiantExemplaire = "";
    private string identifiantCarte = "";
    private string rarete = "COMMUNE";
    private decimal coutAcquisition;
    private Carte carte = new Carte();

    #endregion

    #region Constructeurs

    /// <summary>
    /// Constructeur vide utilisé par Newtonsoft.Json pour désérialiser une carte obtenue dans un booster.
    /// Liée à : Booster, Carte, ServiceAPI
    /// </summary>
    public CarteAttribueeBooster()
    {
    }

    /// <summary>
    /// Initialise un exemplaire gagné lors de l'ouverture d'un booster avec sa carte associée et son coût d'acquisition.
    /// Liée à : Booster, Carte, ServiceAPI
    /// </summary>
    public CarteAttribueeBooster(string identifiantExemplaire, Carte carte, decimal coutAcquisition = 0m)
    {
        this.identifiantExemplaire = identifiantExemplaire ?? "";
        this.carte = carte ?? new Carte();
        this.identifiantCarte = this.carte.Identifiant;
        this.rarete = this.carte.Rarete;
        this.coutAcquisition = coutAcquisition;
    }

    #endregion

    #region Getter/Setter

    [JsonProperty("copyId")]
    public string IdentifiantExemplaire
    {
        get => identifiantExemplaire;
        set => identifiantExemplaire = value ?? "";
    }

    [JsonProperty("cardId")]
    public string IdentifiantCarte
    {
        get => string.IsNullOrWhiteSpace(identifiantCarte) ? (carte?.Identifiant ?? "") : identifiantCarte;
        set => identifiantCarte = value ?? "";
    }

    [JsonProperty("rarity")]
    public string Rarete
    {
        get => Carte.TraduireRareteServeur(string.IsNullOrWhiteSpace(rarete) ? carte?.Rarete : rarete);
        set => rarete = Carte.TraduireRareteServeur(value);
    }

    [JsonProperty("acquisitionCost")]
    public decimal CoutAcquisition
    {
        get => coutAcquisition;
        set => coutAcquisition = value;
    }

    [JsonProperty("card")]
    public Carte Carte
    {
        get => carte;
        set => carte = value ?? new Carte();
    }

    #endregion

    #region Methodes

    public string CoutAcquisitionFormate => $"Coût d'acquisition : {Carte.FormaterMontant(coutAcquisition, carte?.DeviseCours ?? "EUR")} (Booster gratuit)";

    #endregion
}
