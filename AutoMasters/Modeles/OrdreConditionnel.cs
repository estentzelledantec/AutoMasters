using System;
using System.Globalization;
using Newtonsoft.Json;

namespace AutoMasters.Modeles;

/// <summary>
/// Classe qui représente un ordre automatique d'achat ou de vente déclenché par un seuil de prix
/// </summary>
public class OrdreConditionnel
{
    #region Attributs

    private string identifiant = "";
    private string utilisateur = "";
    private string typeOrdre = "buy";
    private string identifiantCarte = "";
    private string? identifiantExemplaire;
    private Carte? carte;
    private decimal seuilPrix;
    private int quantite = 1;
    private string statut = "active";
    private DateTime dateCreation = DateTime.Now;
    private DateTime? dateExpiration;
    private string resultatExecution = "";

    #endregion

    #region Constructeurs

    public OrdreConditionnel()
    {
    }

    public OrdreConditionnel(
        string identifiant,
        string utilisateur,
        string typeOrdre,
        Carte carte,
        decimal seuilPrixEuros,
        string? identifiantExemplaire = null,
        string statut = "active")
    {
        this.identifiant = identifiant;
        this.utilisateur = utilisateur;
        this.typeOrdre = typeOrdre;
        this.carte = carte;
        this.identifiantCarte = carte?.Identifiant ?? "";
        this.seuilPrix = seuilPrixEuros;
        this.identifiantExemplaire = identifiantExemplaire;
        this.statut = statut;
        this.dateCreation = DateTime.Now;
        this.dateExpiration = DateTime.Now.AddDays(7);
    }

    #endregion

    #region Getter/Setter

    // [JsonProperty] relie chaque champ JSON de l'API (/conditional-orders) aux propriétés C#
    [JsonProperty("id")]
    public string Identifiant
    {
        get => identifiant;
        set => identifiant = value ?? "";
    }

    [JsonProperty("user")]
    public string Utilisateur
    {
        get => utilisateur;
        set => utilisateur = value ?? "";
    }

    [JsonProperty("type")]
    public string TypeOrdre
    {
        get => typeOrdre;
        set => typeOrdre = value ?? "buy";
    }

    [JsonProperty("cardId")]
    public string IdentifiantCarte
    {
        get => identifiantCarte;
        set => identifiantCarte = value ?? "";
    }

    [JsonProperty("copyId")]
    public string? IdentifiantExemplaire
    {
        get => identifiantExemplaire;
        set => identifiantExemplaire = value;
    }

    [JsonProperty("card")]
    public Carte? Carte
    {
        get => carte;
        set => carte = value;
    }

    [JsonProperty("threshold")]
    public decimal SeuilPrix
    {
        get => seuilPrix;
        set => seuilPrix = value;
    }

    [JsonProperty("quantity")]
    public int Quantite
    {
        get => quantite;
        set => quantite = value <= 0 ? 1 : value;
    }

    [JsonProperty("status")]
    public string Statut
    {
        get => statut;
        set => statut = value ?? "active";
    }

    [JsonProperty("createdAt")]
    public DateTime DateCreation
    {
        get => dateCreation;
        set => dateCreation = value;
    }

    [JsonProperty("expiresAt")]
    public DateTime? DateExpiration
    {
        get => dateExpiration;
        set => dateExpiration = value;
    }

    [JsonProperty("result")]
    public string ResultatExecution
    {
        get => resultatExecution;
        set => resultatExecution = value ?? "";
    }

    #endregion

    #region Methodes

    /// <summary>
    /// Indique s'il s'agit d'un ordre d'achat automatique (cours inférieur ou égal au seuil)
    /// </summary>
    public bool EstOrdreAchat => string.Equals(typeOrdre, "buy", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Indique si l'ordre est encore actif et peut être modifié ou annulé
    /// </summary>
    public bool EstActif => string.Equals(statut, "active", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Libellé lisible du type d'ordre avec condition de déclenchement
    /// </summary>
    public string TypeLibelle => EstOrdreAchat
        ? "🛒 ACHAT AUTO (Cours ≤ Seuil)"
        : "🏷 VENTE AUTO (Cours ≥ Seuil)";

    /// <summary>
    /// Seuil converti en Jetons (1 Jeton = 1 000 €)
    /// </summary>
    public decimal SeuilJetons => Math.Round(SeuilPrix / Carte.TauxConversionJeton, 2);

    /// <summary>
    /// Affichage formaté du seuil en Jetons et en Euros
    /// </summary>
    public string SeuilCompletFormate
    {
        get
        {
            var cultureFr = CultureInfo.GetCultureInfo("fr-FR");
            string euros = string.Format(cultureFr, "{0:N0} €", SeuilPrix);
            return $"Seuil : {Carte.FormaterMontantJetons(SeuilJetons)} ({euros})";
        }
    }

    /// <summary>
    /// Statut traduit en français avec icône pour ne pas dépendre uniquement de la couleur
    /// </summary>
    public string StatutLibelle
    {
        get
        {
            string s = (statut ?? "").Trim().ToLowerInvariant();
            if (s == "active")
                return "⏳ ACTIF";
            if (s == "executed")
                return "✅ EXÉCUTÉ";
            if (s == "cancelled")
                return "✕ ANNULÉ";
            if (s == "expired")
                return "⌛ EXPIRÉ";
            if (s == "rejected")
                return "⚠️ REJETÉ";
            return (statut ?? "").ToUpperInvariant();
        }
    }

    /// <summary>
    /// Date de création et résultat éventuel formatés en heure locale
    /// </summary>
    public string DateEtResultatFormate
    {
        get
        {
            string baseDate = $"Créé le {dateCreation.ToLocalTime():dd/MM/yyyy à HH:mm}";
            if (!string.IsNullOrWhiteSpace(resultatExecution))
                return $"{baseDate} · {resultatExecution}";
            return baseDate;
        }
    }

    #endregion
}
