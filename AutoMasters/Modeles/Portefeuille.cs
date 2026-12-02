using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using Newtonsoft.Json;

namespace AutoMasters.Modeles;

/// <summary>
/// Classe qui représente le portefeuille officiel renvoyé par le serveur (GET /portfolio)
/// </summary>
public class Portefeuille
{
    #region Attributs

    private ObservableCollection<CartePossedee> cartesPossedees = new ObservableCollection<CartePossedee>();
    private decimal? valeurTotaleServeur;
    private decimal? totalGainPerteServeur;
    private decimal? pourcentagePerformanceServeur;
    private decimal solde;
    private string devise = "EUR";

    #endregion

    #region Constructeurs

    /// <summary>
    /// Constructeur vide utilisé par Newtonsoft.Json lors de la lecture du portefeuille depuis GET /portfolio.
    /// Liée à : CartePossedee, ServiceAPI, GarageVueModele
    /// </summary>
    public Portefeuille()
    {
    }

    /// <summary>
    /// Initialise un portefeuille avec la liste des cartes possédées, le solde disponible et la devise.
    /// Liée à : CartePossedee, ServiceAPI, GarageVueModele
    /// </summary>
    public Portefeuille(IEnumerable<CartePossedee>? cartes, decimal solde = 0m, string devise = "EUR")
    {
        // ObservableCollection permet à l'écran Garage de se rafraîchir automatiquement si la collection change
        cartesPossedees = new ObservableCollection<CartePossedee>(cartes ?? Enumerable.Empty<CartePossedee>());
        this.solde = solde;
        this.devise = string.IsNullOrWhiteSpace(devise) ? "EUR" : devise;
    }

    #endregion

    #region Getter/Setter

    [JsonProperty("positions")]
    public ObservableCollection<CartePossedee> CartesPossedees
    {
        get => cartesPossedees;
        set => cartesPossedees = value ?? new ObservableCollection<CartePossedee>();
    }

    // RM010 et EF051 : privilégie le montant exact et l'arrondi renvoyés par le serveur
    [JsonProperty("totalValuation")]
    public decimal? ValeurTotaleServeur
    {
        get => valeurTotaleServeur;
        set => valeurTotaleServeur = value;
    }

    [JsonProperty("totalProfitLoss")]
    public decimal? TotalGainPerteServeur
    {
        get => totalGainPerteServeur;
        set => totalGainPerteServeur = value;
    }

    [JsonProperty("totalProfitLossPercent")]
    public decimal? PourcentagePerformanceServeur
    {
        get => pourcentagePerformanceServeur;
        set => pourcentagePerformanceServeur = value;
    }

    [JsonProperty("balance")]
    public decimal Solde
    {
        get => solde;
        set => solde = value;
    }

    [JsonProperty("currency")]
    public string Devise
    {
        get => devise;
        set => devise = string.IsNullOrWhiteSpace(value) ? "EUR" : value;
    }

    #endregion

    #region Methodes

    public decimal ValeurTotale
    {
        get
        {
            if (valeurTotaleServeur.HasValue)
                return valeurTotaleServeur.Value;

            decimal total = 0m;
            foreach (var position in cartesPossedees)
                total += position.ValeurTotalePosition;
            return total;
        }
    }

    public decimal TotalGainPerte
    {
        get
        {
            if (totalGainPerteServeur.HasValue)
                return totalGainPerteServeur.Value;

            decimal total = 0m;
            foreach (var position in cartesPossedees)
                total += position.GainPerte;
            return total;
        }
    }

    public decimal CoutTotalAcquisition
    {
        get
        {
            decimal total = 0m;
            foreach (var position in cartesPossedees)
                total += position.CoutTotalAcquisition;
            return total;
        }
    }

    public int NombreTotalCartes
    {
        get
        {
            int total = 0;
            foreach (var position in cartesPossedees)
                total += position.Quantite;
            return total;
        }
    }

    public int NombreModelesDistincts => cartesPossedees.Count;

    public bool EstEnGain => TotalGainPerte >= 0m;

    public string ValeurTotaleFormatee => Carte.FormaterMontant(ValeurTotale, Devise);

    public string SoldeFormate => Carte.FormaterMontant(Solde, Devise);

    /// <summary>
    /// EF053 et UX003 : performance globale avec flèche, signe et pourcentage
    /// </summary>
    public string TotalGainPerteFormate
    {
        get
        {
            string icone = EstEnGain ? "▲ +" : "▼ ";
            string montant = Carte.FormaterMontant(TotalGainPerte, Devise);
            // CultureInfo("fr-FR") garantit l'affichage français des pourcentages (virgule décimale)
            var cultureFr = CultureInfo.GetCultureInfo("fr-FR");

            if (pourcentagePerformanceServeur.HasValue)
            {
                string signeServeur = pourcentagePerformanceServeur.Value >= 0m ? "+" : "";
                return string.Format(cultureFr, "{0}{1} ({2}{3:N2} %)", icone, montant, signeServeur, pourcentagePerformanceServeur.Value);
            }

            if (CoutTotalAcquisition <= 0m)
                return $"{icone}{montant}";

            decimal pct = Math.Round((TotalGainPerte / CoutTotalAcquisition) * 100m, 2);
            string signe = pct >= 0m ? "+" : "";
            return string.Format(cultureFr, "{0}{1} ({2}{3:N2} %)", icone, montant, signe, pct);
        }
    }

    /// <summary>
    /// Retourne un résumé textuel du portefeuille (nombre de cartes, valeur totale et solde).
    /// Liée à : Carte, CartePossedee, GarageVueModele
    /// </summary>
    public override string ToString()
    {
        return $"Portefeuille : {NombreTotalCartes} cartes ({ValeurTotaleFormatee}) · Solde : {SoldeFormate}";
    }

    #endregion
}
