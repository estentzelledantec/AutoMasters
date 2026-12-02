using System;
using System.Globalization;
using Newtonsoft.Json;

namespace AutoMasters.Modeles;

/// <summary>
/// Classe qui représente un point officiel d'historique de cotation renvoyé par GET /cards/{id}/quotes.
/// Liée à : Carte, ServiceAPI, ServiceTempsReel, FicheCarteVueModele
/// </summary>
public class PointCotationMarche
{
    #region Attributs

    private string identifiantCarte = "";
    private decimal prix;
    private decimal variation;
    private string devise = "EUR";
    private string horodatage = "";
    private long version;
    private double hauteurBarre = 40;

    #endregion

    #region Constructeurs

    /// <summary>
    /// Constructeur vide utilisé par Newtonsoft.Json pour désérialiser l'historique des cours.
    /// Liée à : ServiceAPI, FicheCarteVueModele
    /// </summary>
    public PointCotationMarche()
    {
    }

    /// <summary>
    /// Initialise un point de cotation avec son prix, sa variation, son horodatage et sa hauteur d'affichage graphique.
    /// Liée à : ServiceTempsReel, ServiceAPI, FicheCarteVueModele
    /// </summary>
    public PointCotationMarche(decimal prix, decimal variation, string horodatage, double hauteurBarre = 40, string devise = "EUR", long version = 0)
    {
        this.prix = prix;
        this.variation = variation;
        this.horodatage = horodatage ?? "";
        this.hauteurBarre = hauteurBarre;
        this.devise = string.IsNullOrWhiteSpace(devise) ? "EUR" : devise;
        this.version = version;
    }

    #endregion

    #region Getter/Setter

    [JsonProperty("cardId")]
    public string IdentifiantCarte
    {
        get => identifiantCarte;
        set => identifiantCarte = value ?? "";
    }

    [JsonProperty("price")]
    public decimal Prix
    {
        get => prix;
        set => prix = value;
    }

    [JsonProperty("change")]
    public decimal Variation
    {
        get => variation;
        set => variation = value;
    }

    [JsonProperty("currency")]
    public string Devise
    {
        get => devise;
        set => devise = string.IsNullOrWhiteSpace(value) ? "EUR" : value;
    }

    [JsonProperty("timestamp")]
    public string Horodatage
    {
        get => horodatage;
        set => horodatage = value ?? "";
    }

    [JsonProperty("version")]
    public long Version
    {
        get => version;
        set => version = value;
    }

    public double HauteurBarre
    {
        get => hauteurBarre;
        set => hauteurBarre = value;
    }

    #endregion

    #region Methodes

    public string PrixFormate => Carte.FormaterMontant(Prix, Devise);

    public string VariationFormatee
    {
        get
        {
            // CultureInfo("fr-FR") formate le pourcentage avec une virgule décimale française
            var cultureFr = CultureInfo.GetCultureInfo("fr-FR");
            if (Variation >= 0m)
                return string.Format(cultureFr, "+{0:N2} %", Variation);
            return string.Format(cultureFr, "{0:N2} %", Variation);
        }
    }

    public bool EstEnHausse => Variation >= 0m;

    public string HeureCourte
    {
        get
        {
            // RM011 : convertit la date ISO reçue en UTC vers le fuseau horaire local de l'appareil
            if (DateTimeOffset.TryParse(Horodatage, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset dateConvertie))
                return dateConvertie.ToLocalTime().ToString("HH:mm:ss");
            return Horodatage;
        }
    }

    #endregion
}
