using System;
using Newtonsoft.Json;

namespace AutoMasters.Modeles;

/// <summary>
/// Classe qui représente une voiture possédée par le joueur dans son garage
/// </summary>
public class CartePossedee
{
    #region Attributs

    private string identifiant = "";
    private string? identifiantExemplaire;
    private Carte carte = new Carte();
    private int quantite = 1;
    private decimal prixAchat;
    private decimal valeurActuelle;
    private decimal? gainPerte;
    private bool estSelectionnee;

    #endregion

    #region Constructeurs

    public CartePossedee()
    {
    }

    public CartePossedee(string identifiant, Carte carte, decimal valeurActuelle, int quantite = 1, decimal prixAchat = 0)
    {
        this.identifiant = identifiant;
        this.identifiantExemplaire = identifiant;
        this.carte = carte ?? new Carte();
        this.valeurActuelle = valeurActuelle;
        this.quantite = quantite;
        this.prixAchat = prixAchat;
    }

    #endregion

    #region Getter/Setter

    [JsonProperty("id")]
    public string Identifiant
    {
        get => string.IsNullOrEmpty(identifiant) ? (identifiantExemplaire ?? "") : identifiant;
        set => identifiant = value ?? "";
    }

    [JsonProperty("copyId")]
    public string? IdentifiantExemplaire
    {
        get => identifiantExemplaire ?? identifiant;
        set => identifiantExemplaire = value;
    }

    [JsonProperty("card")]
    public Carte Carte
    {
        get => carte;
        set => carte = value ?? new Carte();
    }

    [JsonProperty("quantity")]
    public int Quantite
    {
        get => quantite;
        set => quantite = value;
    }

    [JsonProperty("purchasePrice")]
    public decimal PrixAchat
    {
        get => prixAchat;
        set => prixAchat = value;
    }

    [JsonProperty("acquisitionCost")]
    private decimal? CoutAcquisitionApi
    {
        set
        {
            if (value.HasValue && prixAchat == 0)
                prixAchat = value.Value;
        }
    }

    [JsonProperty("currentValue")]
    public decimal ValeurActuelle
    {
        get => valeurActuelle;
        set
        {
            valeurActuelle = value;
            // Réinitialise le cache du gain/perte pour recalculer avec la nouvelle valeur du marché
            gainPerte = null;
        }
    }

    [JsonProperty("gainLoss")]
    public decimal GainPerte
    {
        get => gainPerte.HasValue
            ? gainPerte.Value
            : (valeurActuelle * quantite) - (prixAchat * quantite);
        set => gainPerte = value;
    }

    /// <summary>
    /// Indique si cette voiture est actuellement sélectionnée sur l'écran de création d'enchère
    /// </summary>
    public bool EstSelectionnee
    {
        get => estSelectionnee;
        set => estSelectionnee = value;
    }

    #endregion

    #region Methodes

    public decimal ValeurTotalePosition => valeurActuelle * quantite;

    public bool EstEnGain => GainPerte >= 0;

    public string GainPerteFormate => $"{(EstEnGain ? "+" : "")}{GainPerte:N0} €";

    public string PrixReelFormate => string.Format(System.Globalization.CultureInfo.GetCultureInfo("fr-FR"), "{0:N0} €", ValeurTotalePosition);

    public string ValeurActuelleFormatee => PrixReelFormate;

    /// <summary>
    /// Valeur de la carte convertie en jetons (Prix / 1 000)
    /// </summary>
    public decimal ValeurJetons => System.Math.Round(ValeurTotalePosition / 1000m, 2);

    public string ValeurJetonsFormatee => Carte.FormaterMontantJetons(ValeurJetons);

    /// <summary>
    /// Valeur en euros obtenue si on vend directement au garage sans passer par le marché (prix divisé par 2)
    /// </summary>
    public decimal ValeurReventeDirecteEuros => System.Math.Round(ValeurTotalePosition / 2m, 2);

    /// <summary>
    /// Valeur en jetons obtenue lors d'une vente directe au garage (moitié de la valeur sur le marché)
    /// </summary>
    public decimal ValeurReventeDirecteJetons => System.Math.Round(ValeurReventeDirecteEuros / 1000m, 2);

    public string ValeurReventeDirecteJetonsFormatee => Carte.FormaterMontantJetons(ValeurReventeDirecteJetons);

    public string ValeurReventeDirecteEurosFormatee => string.Format(System.Globalization.CultureInfo.GetCultureInfo("fr-FR"), "{0:N0} €", ValeurReventeDirecteEuros);

    public decimal GainPerteJetons => System.Math.Round(GainPerte / 1000m, 2);

    /// <summary>
    /// Affiche le coût d'acquisition en Jetons (ou indique que la voiture vient d'un booster/cadeau)
    /// </summary>
    public string CoutAcquisitionFormate
    {
        get
        {
            if (prixAchat <= 0m)
                return "Obtenue via Booster / Cadeau";
            decimal coutJetons = System.Math.Round((prixAchat * quantite) / 1000m, 2);
            return $"Coût d'achat : {Carte.FormaterMontantJetons(coutJetons)}";
        }
    }

    /// <summary>
    /// Affiche le gain ou la perte avec flèche, signe et pourcentage d'évolution
    /// </summary>
    public string GainPerteJetonsFormate
    {
        get
        {
            string icone = EstEnGain ? "▲ +" : "▼ ";
            string baseJetons = Carte.FormaterMontantJetons(GainPerteJetons);
            decimal coutTotal = prixAchat * quantite;
            if (coutTotal <= 0m)
                return $"{icone}{baseJetons}";

            decimal pourcentage = System.Math.Round((GainPerte / coutTotal) * 100m, 1);
            var cultureFr = System.Globalization.CultureInfo.GetCultureInfo("fr-FR");
            string signePct = pourcentage >= 0m ? "+" : "";
            return string.Format(cultureFr, "{0}{1} ({2}{3:N1} %)", icone, baseJetons, signePct, pourcentage);
        }
    }

    public string BadgeQuantite => quantite > 1 ? $"x{quantite}" : string.Empty;

    /// <summary>
    /// Vérifie si la voiture est actuellement en vente aux enchères sur le marché
    /// </summary>
    public bool EstEnVenteSurMarche => AutoMasters.Services.ServiceAPI.Instance.ExemplaireEstEnVente(this);

    public bool EstDisponibleDansGarage => !EstEnVenteSurMarche;

    public override string ToString()
    {
        return $"{Carte.Marque} {Carte.Modele} (x{Quantite}) - {ValeurJetonsFormatee}";
    }

    #endregion
}
