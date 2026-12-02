using System;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Newtonsoft.Json;

namespace AutoMasters.Modeles;

/// <summary>
/// Classe qui représente un exemplaire ou une position possédée dans le portefeuille serveur (GET /portfolio).
/// Liée à : Carte, Portefeuille, ServiceAPI, GarageVueModele, CreationOffreVueModele
/// </summary>
// ObservableObject permet de notifier l'interface XAML dès qu'une propriété (sélection ou valorisation) change
public class CartePossedee : ObservableObject
{
    #region Attributs

    private string identifiant = "";
    private string? identifiantExemplaire;
    private string identifiantCarte = "";
    private Carte carte = new Carte();
    private int quantite = 1;
    private decimal? prixAchat;
    private decimal valeurActuelle;
    private decimal? gainPerteServeur;
    private decimal? pourcentageGainPerteServeur;
    private string statutExemplaire = "available";
    private bool estEngageeDansOperation;
    private bool estSelectionnee;

    #endregion

    #region Constructeurs

    /// <summary>
    /// Constructeur vide utilisé par Newtonsoft.Json lors du chargement du portefeuille.
    /// Liée à : Portefeuille, ServiceAPI
    /// </summary>
    public CartePossedee()
    {
    }

    /// <summary>
    /// Initialise une position possédée dans le garage à partir de sa carte, sa valeur actuelle et son coût d'achat.
    /// Liée à : Carte, Portefeuille, GarageVueModele
    /// </summary>
    public CartePossedee(
        string identifiantExemplaire,
        Carte carte,
        decimal valeurActuelle,
        int quantite = 1,
        decimal? prixAchat = null,
        decimal? gainPerteServeur = null,
        decimal? pourcentageGainPerteServeur = null,
        bool estEngagee = false)
    {
        this.identifiant = identifiantExemplaire ?? "";
        this.identifiantExemplaire = identifiantExemplaire;
        this.carte = carte ?? new Carte();
        this.identifiantCarte = this.carte.Identifiant;
        this.valeurActuelle = valeurActuelle;
        this.quantite = quantite <= 0 ? 1 : quantite;
        this.prixAchat = prixAchat;
        this.gainPerteServeur = gainPerteServeur;
        this.pourcentageGainPerteServeur = pourcentageGainPerteServeur;
        this.estEngageeDansOperation = estEngagee;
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
        get => string.IsNullOrWhiteSpace(identifiantExemplaire) ? identifiant : identifiantExemplaire;
        set => identifiantExemplaire = value;
    }

    [JsonProperty("cardId")]
    public string IdentifiantCarte
    {
        get => string.IsNullOrWhiteSpace(identifiantCarte) ? (carte?.Identifiant ?? "") : identifiantCarte;
        set => identifiantCarte = value ?? "";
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
        set => quantite = value <= 0 ? 1 : value;
    }

    // EF052 : nullable pour traiter proprement un coût d'acquisition nul ou absent (ex: carte reçue en cadeau)
    [JsonProperty("acquisitionCost")]
    public decimal? PrixAchat
    {
        get => prixAchat;
        set => prixAchat = value;
    }

    [JsonProperty("purchasePrice")]
    private decimal? PrixAchatAlternatif
    {
        set
        {
            if (value.HasValue && !prixAchat.HasValue)
                prixAchat = value;
        }
    }

    [JsonProperty("currentValue")]
    public decimal ValeurActuelle
    {
        get => valeurActuelle;
        set => valeurActuelle = value;
    }

    // RM010 : conserve exactement le gain/perte renvoyé par le serveur lorsqu'il est présent
    [JsonProperty("gainLoss")]
    public decimal? GainPerteServeur
    {
        get => gainPerteServeur;
        set => gainPerteServeur = value;
    }

    [JsonProperty("profitLoss")]
    private decimal? GainPerteAlternatif
    {
        set
        {
            if (value.HasValue && !gainPerteServeur.HasValue)
                gainPerteServeur = value;
        }
    }

    [JsonProperty("gainLossPercent")]
    public decimal? PourcentageGainPerteServeur
    {
        get => pourcentageGainPerteServeur;
        set => pourcentageGainPerteServeur = value;
    }

    [JsonProperty("status")]
    public string StatutExemplaire
    {
        get => statutExemplaire;
        set => statutExemplaire = value ?? "available";
    }

    /// <summary>
    /// RM003 / EF061 : indique si cet exemplaire est déjà engagé dans une offre de vente ou un ordre sur le serveur
    /// </summary>
    [JsonProperty("isListed")]
    public bool EstEngageeDansOperation
    {
        get
        {
            if (estEngageeDansOperation)
                return true;

            string s = (statutExemplaire ?? "").Trim().ToLowerInvariant();
            return s == "listed" || s == "reserved" || s == "locked" || s == "in_offer" || s == "on_sale";
        }
        set => estEngageeDansOperation = value;
    }

    public bool EstSelectionnee
    {
        get => estSelectionnee;
        set => SetProperty(ref estSelectionnee, value);
    }

    #endregion

    #region Methodes

    public string Devise => Carte?.DeviseCours ?? "EUR";

    public decimal ValeurTotalePosition => valeurActuelle * quantite;

    public decimal CoutTotalAcquisition => (prixAchat ?? 0m) * quantite;

    public bool AUnCoutAcquisitionPositif => prixAchat.HasValue && prixAchat.Value > 0m;

    public decimal GainPerte => gainPerteServeur.HasValue
        ? gainPerteServeur.Value
        : ValeurTotalePosition - CoutTotalAcquisition;

    public bool EstEnGain => GainPerte >= 0m;

    public string ValeurActuelleFormatee => Carte.FormaterMontant(ValeurTotalePosition, Devise);

    /// <summary>
    /// EF052 : affiche le coût d'acquisition ou signale explicitement un coût nul/absent (don ou dotation initiale)
    /// </summary>
    public string CoutAcquisitionFormate
    {
        get
        {
            if (!prixAchat.HasValue)
                return "Coût d'acquisition : non renseigné";
            if (prixAchat.Value <= 0m)
                return $"Coût d'acquisition : {Carte.FormaterMontant(0m, Devise)} (Don / Dotation)";
            return $"Coût d'acquisition : {Carte.FormaterMontant(CoutTotalAcquisition, Devise)}";
        }
    }

    /// <summary>
    /// EF052 et UX003 : affiche la plus/moins-value absolue et en pourcentage avec flèche et signe explicites
    /// </summary>
    public string GainPerteFormate
    {
        get
        {
            string icone = EstEnGain ? "▲ +" : "▼ ";
            decimal valeurAbsolueAffichee = EstEnGain ? GainPerte : GainPerte;
            string montantTexte = Carte.FormaterMontant(valeurAbsolueAffichee, Devise);

            if (pourcentageGainPerteServeur.HasValue)
            {
                var cultureFr = CultureInfo.GetCultureInfo("fr-FR");
                string signePct = pourcentageGainPerteServeur.Value >= 0m ? "+" : "";
                return string.Format(cultureFr, "{0}{1} ({2}{3:N2} %)", icone, montantTexte, signePct, pourcentageGainPerteServeur.Value);
            }

            if (!AUnCoutAcquisitionPositif)
            {
                return $"{icone}{montantTexte} (coût nul)";
            }

            decimal pourcentage = Math.Round((GainPerte / CoutTotalAcquisition) * 100m, 2);
            var culture = CultureInfo.GetCultureInfo("fr-FR");
            string signe = pourcentage >= 0m ? "+" : "";
            return string.Format(culture, "{0}{1} ({2}{3:N2} %)", icone, montantTexte, signe, pourcentage);
        }
    }

    public string BadgeQuantite => quantite > 1 ? $"x{quantite}" : string.Empty;

    public bool EstEnVenteSurMarche => EstEngageeDansOperation;

    public bool EstDisponibleDansGarage => !EstEngageeDansOperation;

    public string StatutDisponibiliteFormate => EstEngageeDansOperation
        ? "🏷 Engagée sur le marché"
        : "✓ Libre";

    /// <summary>
    /// Rafraîchit sur place la valorisation et la plus/moins-value sans reconstruire toute la liste du Garage.
    /// Liée à : Carte, GarageVueModele, ServiceAPI
    /// </summary>
    public void ActualiserAffichagePosition()
    {
        carte?.ActualiserAffichageCotation();
        // OnPropertyChanged signale à l'interface XAML de recalculer l'affichage de chaque propriété liée
        OnPropertyChanged(nameof(ValeurActuelle));
        OnPropertyChanged(nameof(ValeurTotalePosition));
        OnPropertyChanged(nameof(ValeurActuelleFormatee));
        OnPropertyChanged(nameof(GainPerte));
        OnPropertyChanged(nameof(EstEnGain));
        OnPropertyChanged(nameof(GainPerteFormate));
    }

    /// <summary>
    /// Retourne une représentation textuelle simple de la carte possédée (nom, quantité et valeur).
    /// Liée à : Carte
    /// </summary>
    public override string ToString()
    {
        return $"{Carte.Marque} {Carte.Modele} (x{Quantite}) - {ValeurActuelleFormatee}";
    }

    #endregion
}
