using System;
using System.Globalization;
using Newtonsoft.Json;

namespace AutoMasters.Modeles;

/// <summary>
/// Classe qui représente une opération issue de GET /transactions ou une alerte issue de GET /notifications
/// </summary>
public class TransactionActivite
{
    #region Attributs

    private string identifiant = "";
    private string utilisateur = "";
    private string identifiantCarte = "";
    private string typeOperation = "TRANSACTION";
    private string titre = "";
    private string description = "";
    private string statut = "confirmée";
    private decimal montant;
    private string devise = "EUR";
    private DateTimeOffset dateOperation = DateTimeOffset.UtcNow;
    private bool estNotification;
    private bool estLue = true;

    #endregion

    #region Constructeurs

    /// <summary>
    /// Constructeur vide utilisé par Newtonsoft.Json pour désérialiser les transactions et notifications de l'API.
    /// Liée à : ServiceAPI, ActiviteVueModele
    /// </summary>
    public TransactionActivite()
    {
    }

    /// <summary>
    /// Initialise une entrée d'activité (transaction ou notification) avec son type normalisé, son montant et sa date.
    /// Liée à : ServiceAPI, ActiviteVueModele
    /// </summary>
    public TransactionActivite(
        string identifiant,
        string typeOperation,
        string titre,
        string description,
        decimal montant,
        string statut = "confirmée",
        DateTimeOffset? dateOperation = null,
        string utilisateur = "",
        string identifiantCarte = "",
        string devise = "EUR",
        bool estNotification = false,
        bool estLue = true)
    {
        this.identifiant = identifiant ?? "";
        this.typeOperation = NormaliserCategorieOperation(typeOperation);
        this.titre = titre ?? "";
        this.description = description ?? "";
        this.montant = montant;
        this.statut = string.IsNullOrWhiteSpace(statut) ? "confirmée" : statut;
        this.dateOperation = dateOperation ?? DateTimeOffset.UtcNow;
        this.utilisateur = utilisateur ?? "";
        this.identifiantCarte = identifiantCarte ?? "";
        this.devise = string.IsNullOrWhiteSpace(devise) ? "EUR" : devise;
        this.estNotification = estNotification;
        this.estLue = estLue;
    }

    #endregion

    #region Getter/Setter

    [JsonProperty("id")]
    public string Identifiant
    {
        get => identifiant;
        set => identifiant = value ?? "";
    }

    [JsonProperty("username")]
    public string Utilisateur
    {
        get => utilisateur;
        set => utilisateur = value ?? "";
    }

    [JsonProperty("cardId")]
    public string IdentifiantCarte
    {
        get => identifiantCarte;
        set => identifiantCarte = value ?? "";
    }

    [JsonProperty("type")]
    public string TypeOperation
    {
        get => typeOperation;
        set => typeOperation = NormaliserCategorieOperation(value);
    }

    [JsonProperty("title")]
    public string Titre
    {
        get => titre;
        set => titre = value ?? "";
    }

    [JsonProperty("description")]
    public string Description
    {
        get => description;
        set => description = value ?? "";
    }

    [JsonProperty("message")]
    private string? MessageAlternatif
    {
        set
        {
            if (!string.IsNullOrWhiteSpace(value) && string.IsNullOrWhiteSpace(description))
                description = value;
        }
    }

    [JsonProperty("status")]
    public string Statut
    {
        get => statut;
        set => statut = string.IsNullOrWhiteSpace(value) ? "confirmée" : value;
    }

    [JsonProperty("amount")]
    public decimal Montant
    {
        get => montant;
        set => montant = value;
    }

    [JsonProperty("price")]
    private decimal? PrixAlternatif
    {
        set
        {
            if (value.HasValue && montant == 0m)
                montant = value.Value;
        }
    }

    [JsonProperty("currency")]
    public string Devise
    {
        get => devise;
        set => devise = string.IsNullOrWhiteSpace(value) ? "EUR" : value;
    }

    [JsonProperty("createdAt")]
    public DateTimeOffset DateOperation
    {
        get => dateOperation;
        set => dateOperation = value;
    }

    public bool EstNotification
    {
        get => estNotification;
        set => estNotification = value;
    }

    [JsonProperty("isRead")]
    public bool EstLue
    {
        get => estLue;
        set => estLue = value;
    }

    #endregion

    #region Methodes

    /// <summary>
    /// Uniformise le type d'opération envoyé par le serveur (en anglais ou français) vers une catégorie lisible unique.
    /// Liée à : ServiceAPI, ActiviteVueModele
    /// </summary>
    public static string NormaliserCategorieOperation(string? typeBrut)
    {
        string t = (typeBrut ?? "").Trim().ToUpperInvariant();
        if (t.Contains("BOOSTER"))
            return "BOOSTER";
        if (t.Contains("BUY") || t.Contains("ACHAT") || t.Contains("PURCHASE"))
            return "ACHAT";
        if (t.Contains("SELL") || t.Contains("SALE") || t.Contains("VENTE") || t.Contains("OFFER"))
            return "VENTE";
        if (t.Contains("RESERV"))
            return "RÉSERVATION";
        if (t.Contains("ORDER") || t.Contains("ORDRE") || t.Contains("CONDITIONAL"))
            return "ORDRE AUTO";
        if (t.Contains("GIFT") || t.Contains("CADEAU") || t.Contains("DON"))
            return "CADEAU";
        if (t.Contains("NOTIF"))
            return "NOTIFICATION";
        return string.IsNullOrWhiteSpace(t) ? "TRANSACTION" : t;
    }

    public string SousTitre => string.IsNullOrWhiteSpace(description)
        ? $"Statut : {StatutLibelle}"
        : $"{description} · Statut : {StatutLibelle}";

    public string StatutLibelle
    {
        get
        {
            string s = (statut ?? "").Trim().ToLowerInvariant();
            if (s == "completed" || s == "succeeded" || s == "executed" || s == "confirmée" || s == "ok")
                return "Confirmée";
            if (s == "pending" || s == "active")
                return "En cours";
            if (s == "reserved")
                return "Réservée";
            if (s == "cancelled" || s == "canceled")
                return "Annulée";
            if (s == "expired")
                return "Expirée";
            if (s == "rejected" || s == "failed")
                return "Refusée";
            return statut ?? "Confirmée";
        }
    }

    public bool EstPositif => montant >= 0m;

    /// <summary>
    /// EF064 : indique si cette entrée est une notification serveur non lue pouvant être marquée comme lue
    /// </summary>
    public bool PeutMarquerCommeLue => estNotification && !estLue && !string.IsNullOrWhiteSpace(identifiant);

    public string MontantFormate
    {
        get
        {
            if (montant == 0m)
                return StatutLibelle;

            string signe = montant > 0m ? "+" : "";
            return $"{signe}{Carte.FormaterMontant(montant, devise)}";
        }
    }

    // RM011 : DateTimeOffset.ToLocalTime() convertit l'heure UTC du serveur vers le fuseau local et CultureInfo("fr-FR") applique le format français
    public string DateFormatee => dateOperation.ToLocalTime().ToString("dd/MM/yyyy à HH:mm:ss", CultureInfo.GetCultureInfo("fr-FR"));

    /// <summary>
    /// Retourne un résumé textuel de l'opération (catégorie, titre, montant et date) pour l'affichage ou les logs.
    /// Liée à : Carte, ActiviteVueModele
    /// </summary>
    public override string ToString()
    {
        return $"[{TypeOperation}] {Titre} - {MontantFormate} ({DateFormatee})";
    }

    #endregion
}
