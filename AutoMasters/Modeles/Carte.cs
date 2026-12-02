using System;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace AutoMasters.Modeles;

/// <summary>
/// Classe qui représente une carte automobile du catalogue officiel renvoyé par l'API (GET /cards).
/// Liée à : ServiceAPI, CatalogueVueModele, FicheCarteVueModele, CartePossedee, Offre, OrdreConditionnel
/// </summary>
// ObservableObject (de CommunityToolkit.Mvvm) fournit OnPropertyChanged pour mettre à jour l'interface XAML automatiquement
public class Carte : ObservableObject
{
    #region Attributs

    private string identifiant = "";
    private string marque = "";
    private string modele = "";
    private string? variante;
    private int annee;
    private int puissance;
    private string rarete = "COMMUNE";
    private decimal prixOfficiel;
    private decimal variationCours;
    private string deviseCours = "EUR";
    private string horodatageCours = "";
    private DateTimeOffset? dateCotationUtc;
    private long versionCours;
    private int exemplairesEnCirculation;
    private int nombreOffres;
    private string imageUrl = "";
    private string? description;

    #endregion

    #region Constructeurs

    /// <summary>
    /// Constructeur vide requis par Newtonsoft.Json lors de la lecture des cartes depuis l'API.
    /// Liée à : ServiceAPI
    /// </summary>
    public Carte()
    {
    }

    /// <summary>
    /// Initialise une carte automobile avec ses caractéristiques principales et traduit sa rareté serveur.
    /// Liée à : ServiceAPI, CatalogueVueModele
    /// </summary>
    public Carte(
        string identifiant,
        string marque,
        string modele,
        string? variante,
        int annee,
        int puissance,
        string rarete,
        decimal prixOfficiel,
        int exemplairesEnCirculation,
        string imageUrl,
        string? description = null)
    {
        this.identifiant = identifiant ?? "";
        this.marque = marque ?? "";
        this.modele = modele ?? "";
        this.variante = variante;
        this.annee = annee;
        this.puissance = puissance;
        this.rarete = TraduireRareteServeur(rarete);
        this.prixOfficiel = prixOfficiel;
        this.exemplairesEnCirculation = exemplairesEnCirculation;
        this.imageUrl = imageUrl ?? "";
        this.description = description;
    }

    #endregion

    #region Getter/Setter

    // [JsonProperty] relie chaque champ JSON officiel de l'API à notre propriété C# en français
    [JsonProperty("id")]
    public string Identifiant
    {
        get => identifiant;
        set => identifiant = value ?? "";
    }

    [JsonProperty("brand")]
    public string Marque
    {
        get => marque;
        set => marque = value ?? "";
    }

    [JsonProperty("model")]
    public string Modele
    {
        get => modele;
        set => modele = value ?? "";
    }

    [JsonProperty("variant")]
    public string? Variante
    {
        get => variante;
        set => variante = value;
    }

    [JsonProperty("year")]
    public int Annee
    {
        get => annee;
        set => annee = value;
    }

    [JsonProperty("powerHp")]
    public int Puissance
    {
        get => puissance;
        set => puissance = value;
    }

    // RM002 : la rareté provient uniquement du champ "rarity" envoyé par le serveur
    [JsonProperty("rarity")]
    public string Rarete
    {
        get => rarete;
        set => rarete = TraduireRareteServeur(value);
    }

    // RM001 et RM012 : le cours officiel provient exclusivement du serveur en type decimal
    [JsonProperty("price")]
    public decimal PrixOfficiel
    {
        get => prixOfficiel;
        set => prixOfficiel = value;
    }

    [JsonProperty("officialPrice")]
    private decimal? PrixOfficielAlternatif
    {
        set
        {
            if (value.HasValue && prixOfficiel == 0m)
                prixOfficiel = value.Value;
        }
    }

    /// <summary>
    /// Lecture directe de l'objet "quote" renvoyé par GET /cards et GET /cards/{id} sans aucune modification du montant
    /// </summary>
    // JObject permet de lire les sous-champs de l'objet JSON imbriqué "quote" (price, change, currency, version, timestamp)
    [JsonProperty("quote")]
    private JObject? CotationApi
    {
        set
        {
            if (value == null)
                return;

            var champPrix = value["price"];
            if (EssayerLireDecimalJson(champPrix, out decimal prixCote))
            {
                prixOfficiel = prixCote;
            }

            var champVariation = value["change"];
            if (EssayerLireDecimalJson(champVariation, out decimal variationCote))
            {
                variationCours = variationCote;
            }

            var devise = value["currency"]?.ToString();
            if (!string.IsNullOrWhiteSpace(devise))
            {
                deviseCours = devise;
            }

            var champVersion = value["version"];
            if (champVersion != null && long.TryParse(champVersion.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long numVersion))
            {
                versionCours = numVersion;
            }

            // RM011 : DateTimeOffset.TryParse lit la date UTC du serveur puis ToLocalTime() la convertit dans le fuseau local
            var texteHorodatage = value["timestamp"]?.ToString();
            if (!string.IsNullOrWhiteSpace(texteHorodatage) &&
                DateTimeOffset.TryParse(texteHorodatage, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset dateConvertie))
            {
                dateCotationUtc = dateConvertie;
                horodatageCours = dateConvertie.ToLocalTime().ToString("dd/MM/yyyy à HH:mm:ss", CultureInfo.GetCultureInfo("fr-FR"));
            }
        }
    }

    public decimal VariationCours
    {
        get => variationCours;
        set => variationCours = value;
    }

    public string DeviseCours
    {
        get => deviseCours;
        set => deviseCours = string.IsNullOrWhiteSpace(value) ? "EUR" : value;
    }

    public string HorodatageCours
    {
        get => horodatageCours;
        set => horodatageCours = value ?? "";
    }

    public DateTimeOffset? DateCotationUtc
    {
        get => dateCotationUtc;
        set => dateCotationUtc = value;
    }

    public long VersionCours
    {
        get => versionCours;
        set => versionCours = value;
    }

    [JsonProperty("circulation")]
    public int ExemplairesEnCirculation
    {
        get => exemplairesEnCirculation;
        set => exemplairesEnCirculation = value;
    }

    [JsonProperty("copiesInCirculation")]
    private int? CirculationAlternative
    {
        set
        {
            if (value.HasValue && exemplairesEnCirculation <= 0)
                exemplairesEnCirculation = value.Value;
        }
    }

    [JsonProperty("offersCount")]
    public int NombreOffres
    {
        get => nombreOffres;
        set => nombreOffres = value < 0 ? 0 : value;
    }

    [JsonProperty("imageUrl")]
    public string ImageUrl
    {
        get => imageUrl;
        set => imageUrl = value ?? "";
    }

    [JsonProperty("description")]
    public string? Description
    {
        get => description;
        set => description = value;
    }

    #endregion

    #region Methodes

    /// <summary>
    /// Lit un nombre JSON directement en decimal sans passer par la culture locale ni par double (RM012).
    /// Liée à : ServiceTempsReel, ServiceAPI
    /// </summary>
    public static bool EssayerLireDecimalJson(JToken? jeton, out decimal valeur)
    {
        valeur = 0m;
        // JToken représente n'importe quel nœud JSON (nombre, texte, objet, null) renvoyé par Newtonsoft.Json
        if (jeton == null || jeton.Type == JTokenType.Null)
            return false;

        if (jeton is JValue jval)
        {
            if (jval.Value is decimal d)
            {
                valeur = d;
                return true;
            }
            if (jval.Value is long l)
            {
                valeur = l;
                return true;
            }
            if (jval.Value is int i)
            {
                valeur = i;
                return true;
            }

            // CultureInfo.InvariantCulture utilise toujours le point comme séparateur décimal, quelle que soit la langue de l'appareil
            string texteInvariant = jval.ToString(CultureInfo.InvariantCulture).Replace(" ", "").Replace(',', '.');
            return decimal.TryParse(texteInvariant, NumberStyles.Float | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out valeur);
        }

        string brut = jeton.ToString().Replace(" ", "").Replace(',', '.');
        return decimal.TryParse(brut, NumberStyles.Float | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out valeur);
    }

    /// <summary>
    /// Traduit le libellé de rareté reçu du serveur ("common", "rare", "epic", "legendary") en français sans déduction locale.
    /// Liée à : CarteAttribueeBooster, CatalogueVueModele, ServiceAPI
    /// </summary>
    public static string TraduireRareteServeur(string? rareteServeur)
    {
        string r = (rareteServeur ?? "").Trim().ToUpperInvariant();
        if (r == "LEGENDARY" || r == "LÉGENDAIRE" || r == "LEGENDAIRE" || r == "UR")
            return "LÉGENDAIRE";
        if (r == "EPIC" || r == "ÉPIQUE" || r == "EPIQUE" || r == "SR")
            return "ÉPIQUE";
        if (r == "RARE" || r == "R")
            return "RARE";
        if (r == "UNCOMMON" || r == "PEU COMMUNE" || r == "PEU_COMMUNE" || r == "UC")
            return "PEU COMMUNE";
        return "COMMUNE";
    }

    /// <summary>
    /// Formate un montant decimal dans la devise indiquée par l'API (EUR vers €, CRD vers CRD) sans altérer sa valeur.
    /// Liée à : PointCotationMarche, CartePossedee, Offre, OrdreConditionnel, Portefeuille, RecuTransaction, TransactionActivite, CarteAttribueeBooster
    /// </summary>
    public static string FormaterMontant(decimal montant, string? devise = "EUR")
    {
        // CultureInfo("fr-FR") affiche deux décimales avec virgule et espace des milliers à la française
        var cultureFr = CultureInfo.GetCultureInfo("fr-FR");
        string codeDevise = string.IsNullOrWhiteSpace(devise) ? "EUR" : devise.Trim().ToUpperInvariant();
        string symbole = codeDevise == "EUR" ? "€" : codeDevise;
        return string.Format(cultureFr, "{0:N2} {1}", montant, symbole);
    }

    public string NomComplet => string.IsNullOrWhiteSpace(Variante)
        ? $"{Marque} {Modele}"
        : $"{Marque} {Modele} ({Variante})";

    public string PrixReelFormate => FormaterMontant(PrixOfficiel, DeviseCours);

    public string ValeurFormatee => PrixReelFormate;

    public string VariationCoursFormatee
    {
        get
        {
            var cultureFr = CultureInfo.GetCultureInfo("fr-FR");
            if (VariationCours >= 0m)
                return string.Format(cultureFr, "▲ +{0:N2} %", VariationCours);
            return string.Format(cultureFr, "▼ {0:N2} %", VariationCours);
        }
    }

    public bool EstVariationPositive => VariationCours >= 0m;

    public string HorodatageCoursFormate => string.IsNullOrWhiteSpace(HorodatageCours)
        ? "Horodatage serveur non communiqué"
        : $"Dernière cotation serveur : {HorodatageCours}";

    public string BadgeRareteCourt
    {
        get
        {
            string r = (Rarete ?? "").Trim().ToUpperInvariant();
            if (r == "LÉGENDAIRE") return "UR";
            if (r == "ÉPIQUE") return "SR";
            if (r == "RARE") return "R";
            if (r == "PEU COMMUNE") return "UC";
            return "C";
        }
    }

    public string SousTitreCarte => !string.IsNullOrWhiteSpace(Variante)
        ? $"{Variante} · {Annee}"
        : $"Année {Annee}";

    public string ExemplairesEnCirculationFormate => ExemplairesEnCirculation > 0
        ? $"{ExemplairesEnCirculation:N0} ex. en circulation"
        : "Tirage non communiqué";

    public string InfoOffresOuCirculationFormatee => NombreOffres > 0
        ? $"{NombreOffres} offre(s) active(s)"
        : (ExemplairesEnCirculation > 0 ? $"{ExemplairesEnCirculation:N0} ex." : Rarete);

    /// <summary>
    /// Version allégée de l'URL d'image pour les grilles et listes (réduit par 7 la mémoire bitmap décodée sur Android sans altérer ImageUrl)
    /// </summary>
    public string ImageUrlVignette
    {
        get
        {
            if (string.IsNullOrWhiteSpace(imageUrl))
                return "";

            // StringComparison.OrdinalIgnoreCase compare le texte sans tenir compte des majuscules/minuscules
            if (imageUrl.Contains("images.unsplash.com", StringComparison.OrdinalIgnoreCase))
            {
                return imageUrl
                    .Replace("w=1080", "w=400", StringComparison.OrdinalIgnoreCase)
                    .Replace("q=80", "q=72", StringComparison.OrdinalIgnoreCase);
            }

            return imageUrl;
        }
    }

    /// <summary>
    /// Notifie sur place uniquement les libellés de cotation modifiés par SignalR sans recréer toute la liste à l'écran.
    /// Liée à : CartePossedee, CatalogueVueModele, FicheCarteVueModele, ServiceAPI
    /// </summary>
    public void ActualiserAffichageCotation()
    {
        // OnPropertyChanged avertit le moteur XAML de relire uniquement ces propriétés affichées
        OnPropertyChanged(nameof(PrixOfficiel));
        OnPropertyChanged(nameof(PrixReelFormate));
        OnPropertyChanged(nameof(ValeurFormatee));
        OnPropertyChanged(nameof(VariationCours));
        OnPropertyChanged(nameof(VariationCoursFormatee));
        OnPropertyChanged(nameof(EstVariationPositive));
        OnPropertyChanged(nameof(HorodatageCoursFormate));
    }

    /// <summary>
    /// Retourne un résumé textuel de la carte (marque, modèle, année, rareté et prix) utile pour l'affichage ou le débogage.
    /// Liée à : Carte
    /// </summary>
    public override string ToString()
    {
        return $"{Marque} {Modele} ({Annee}) - {Rarete} - {PrixReelFormate}";
    }

    #endregion
}
