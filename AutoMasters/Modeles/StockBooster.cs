using System;
using System.Globalization;
using Newtonsoft.Json;

namespace AutoMasters.Modeles;

/// <summary>
/// État officiel du stock personnel de boosters renvoyé par GET /boosters
/// (maximum 3 boosters, recharge de 1 booster toutes les 30 minutes calculée par le serveur).
/// Liée à : Booster, ServiceAPI, GarageVueModele, BoosterVueModele
/// </summary>
public class StockBooster
{
    #region Attributs

    private int disponibles;
    private int maximum = 3;
    private int cartesParBooster = 3;
    private int intervalleRechargeSecondes = 1800;
    private DateTimeOffset heureServeur = DateTimeOffset.UtcNow;
    private DateTimeOffset? prochaineRechargeUtc;
    private int rechargeDansSecondes;
    private string devise = "EUR";
    private DateTimeOffset horodatageReceptionLocaleUtc = DateTimeOffset.UtcNow;

    #endregion

    #region Constructeurs

    /// <summary>
    /// Constructeur vide utilisé par Newtonsoft.Json lors de la désérialisation de GET /boosters.
    /// Liée à : ServiceAPI, GarageVueModele, BoosterVueModele
    /// </summary>
    public StockBooster()
    {
    }

    /// <summary>
    /// Initialise un état de stock de boosters avec ses valeurs serveur et l'heure locale de réception.
    /// Liée à : ServiceAPI, GarageVueModele, BoosterVueModele
    /// </summary>
    public StockBooster(
        int disponibles,
        int maximum = 3,
        int rechargeDansSecondes = 0,
        DateTimeOffset? heureServeur = null,
        DateTimeOffset? prochaineRechargeUtc = null,
        string devise = "EUR")
    {
        this.disponibles = Math.Max(0, disponibles);
        this.maximum = maximum <= 0 ? 3 : maximum;
        this.rechargeDansSecondes = Math.Max(0, rechargeDansSecondes);
        // DateTimeOffset.UtcNow stocke un instant universel avec fuseau horaire pour calculer le délai sans erreur de décalage
        this.heureServeur = heureServeur ?? DateTimeOffset.UtcNow;
        this.prochaineRechargeUtc = prochaineRechargeUtc;
        this.devise = string.IsNullOrWhiteSpace(devise) ? "EUR" : devise;
        this.horodatageReceptionLocaleUtc = DateTimeOffset.UtcNow;
    }

    #endregion

    #region Getter/Setter

    [JsonProperty("available")]
    public int Disponibles
    {
        get => disponibles;
        set => disponibles = Math.Max(0, value);
    }

    [JsonProperty("maximum")]
    public int Maximum
    {
        get => maximum;
        set => maximum = value <= 0 ? 3 : value;
    }

    [JsonProperty("cardsPerBooster")]
    public int CartesParBooster
    {
        get => cartesParBooster;
        set => cartesParBooster = value <= 0 ? 3 : value;
    }

    [JsonProperty("rechargeIntervalSeconds")]
    public int IntervalleRechargeSecondes
    {
        get => intervalleRechargeSecondes;
        set => intervalleRechargeSecondes = value <= 0 ? 1800 : value;
    }

    [JsonProperty("serverTime")]
    public DateTimeOffset HeureServeur
    {
        get => heureServeur;
        set => heureServeur = value;
    }

    [JsonProperty("nextRechargeAt")]
    public DateTimeOffset? ProchaineRechargeUtc
    {
        get => prochaineRechargeUtc;
        set => prochaineRechargeUtc = value;
    }

    [JsonProperty("rechargeInSeconds")]
    public int RechargeDansSecondes
    {
        get => rechargeDansSecondes;
        set => rechargeDansSecondes = Math.Max(0, value);
    }

    [JsonProperty("currency")]
    public string Devise
    {
        get => devise;
        set => devise = string.IsNullOrWhiteSpace(value) ? "EUR" : value;
    }

    /// <summary>
    /// Instant UTC local auquel ce stock a été reçu afin de faire défiler le compteur sans interroger l'API chaque seconde.
    /// </summary>
    public DateTimeOffset HorodatageReceptionLocaleUtc
    {
        get => horodatageReceptionLocaleUtc;
        set => horodatageReceptionLocaleUtc = value;
    }

    #endregion

    #region Methodes

    public bool EstStockPlein => disponibles >= maximum;

    /// <summary>
    /// Calcule localement le temps restant en secondes avant la prochaine recharge sans interroger l'API chaque seconde.
    /// Liée à : GarageVueModele, BoosterVueModele
    /// </summary>
    public int CalculerSecondesRestantes(DateTimeOffset maintenantUtc)
    {
        if (EstStockPlein)
            return 0;

        if (rechargeDansSecondes > 0)
        {
            // Soustraction de deux DateTimeOffset pour obtenir le nombre de secondes écoulées depuis la réponse serveur
            double ecoule = Math.Max(0.0, (maintenantUtc - horodatageReceptionLocaleUtc).TotalSeconds);
            double restant = rechargeDansSecondes - ecoule;
            return restant <= 0 ? 0 : (int)Math.Ceiling(restant);
        }

        if (prochaineRechargeUtc.HasValue)
        {
            // TimeSpan représente un intervalle de temps permettant de compenser un écart entre l'horloge du téléphone et celle du serveur
            TimeSpan decalageHorloge = heureServeur - horodatageReceptionLocaleUtc;
            DateTimeOffset heureServeurEstimee = maintenantUtc + decalageHorloge;
            double restant = (prochaineRechargeUtc.Value - heureServeurEstimee).TotalSeconds;
            return restant <= 0 ? 0 : (int)Math.Ceiling(restant);
        }

        return 0;
    }

    /// <summary>
    /// Formate le compte à rebours du prochain booster en texte lisible (minutes, secondes et heure locale).
    /// Liée à : GarageVueModele, BoosterVueModele
    /// </summary>
    public string FormaterCompteARebours(DateTimeOffset maintenantUtc)
    {
        if (EstStockPlein)
            return $"Stock complet ({disponibles}/{maximum}) · Gratuit";

        int secondes = CalculerSecondesRestantes(maintenantUtc);
        if (secondes <= 0)
            return "Recharge imminente — synchronisation...";

        // TimeSpan.FromSeconds convertit un total de secondes en minutes et secondes facilement affichables
        TimeSpan ts = TimeSpan.FromSeconds(secondes);
        if (prochaineRechargeUtc.HasValue)
        {
            // CultureInfo("fr-FR") impose le formatage horaire français (24h) après conversion en heure locale
            string heureLocale = prochaineRechargeUtc.Value.ToLocalTime().ToString("HH:mm:ss", CultureInfo.GetCultureInfo("fr-FR"));
            return $"Prochain booster dans {(int)ts.TotalMinutes:D2}:{ts.Seconds:D2} (à {heureLocale})";
        }

        return $"Prochain booster dans {(int)ts.TotalMinutes:D2}:{ts.Seconds:D2}";
    }

    #endregion
}
