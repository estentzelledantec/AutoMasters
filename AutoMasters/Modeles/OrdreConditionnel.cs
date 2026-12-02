using System;
using System.Globalization;
using Newtonsoft.Json;

namespace AutoMasters.Modeles;

/// <summary>
/// Classe qui représente un ordre conditionnel surveillé et exécuté côté serveur (GET / POST / PATCH / DELETE /conditional-orders)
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
    private string devise = "EUR";
    private int quantite = 1;
    private string statut = "active";
    private DateTimeOffset dateCreation = DateTimeOffset.UtcNow;
    private DateTimeOffset? dateExpiration;
    private DateTimeOffset? dateExecution;
    private string? identifiantTransaction;
    private string resultatExecution = "";

    #endregion

    #region Constructeurs

    /// <summary>
    /// Constructeur vide utilisé par Newtonsoft.Json pour désérialiser les ordres conditionnels de l'API.
    /// Liée à : Carte, ServiceAPI, OrdresVueModele
    /// </summary>
    public OrdreConditionnel()
    {
    }

    /// <summary>
    /// Initialise un ordre conditionnel (achat ou vente automatique) avec son seuil de prix et sa date d'expiration.
    /// Liée à : Carte, ServiceAPI, OrdresVueModele
    /// </summary>
    public OrdreConditionnel(
        string identifiant,
        string utilisateur,
        string typeOrdre,
        Carte? carte,
        decimal seuilPrix,
        string? identifiantExemplaire = null,
        string statut = "active",
        int quantite = 1,
        DateTimeOffset? dateExpiration = null)
    {
        this.identifiant = identifiant ?? "";
        this.utilisateur = utilisateur ?? "";
        this.typeOrdre = string.IsNullOrWhiteSpace(typeOrdre) ? "buy" : typeOrdre;
        this.carte = carte;
        this.identifiantCarte = carte?.Identifiant ?? "";
        this.devise = carte?.DeviseCours ?? "EUR";
        this.seuilPrix = seuilPrix;
        this.identifiantExemplaire = identifiantExemplaire;
        this.statut = string.IsNullOrWhiteSpace(statut) ? "active" : statut;
        this.quantite = quantite <= 0 ? 1 : quantite;
        this.dateCreation = DateTimeOffset.UtcNow;
        this.dateExpiration = dateExpiration ?? DateTimeOffset.UtcNow.AddDays(7);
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

    [JsonProperty("user")]
    private string? UtilisateurAlternatif
    {
        set
        {
            if (!string.IsNullOrWhiteSpace(value) && string.IsNullOrWhiteSpace(utilisateur))
                utilisateur = value;
        }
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
        get => string.IsNullOrWhiteSpace(identifiantCarte) ? (carte?.Identifiant ?? "") : identifiantCarte;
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

    [JsonProperty("currency")]
    public string Devise
    {
        get => devise;
        set => devise = string.IsNullOrWhiteSpace(value) ? "EUR" : value;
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
    public DateTimeOffset DateCreation
    {
        get => dateCreation;
        set => dateCreation = value;
    }

    [JsonProperty("expiresAt")]
    public DateTimeOffset? DateExpiration
    {
        get => dateExpiration;
        set => dateExpiration = value;
    }

    [JsonProperty("executedAt")]
    public DateTimeOffset? DateExecution
    {
        get => dateExecution;
        set => dateExecution = value;
    }

    [JsonProperty("transactionId")]
    public string? IdentifiantTransaction
    {
        get => identifiantTransaction;
        set => identifiantTransaction = value;
    }

    [JsonProperty("result")]
    public string ResultatExecution
    {
        get => resultatExecution;
        set => resultatExecution = value ?? "";
    }

    #endregion

    #region Methodes

    public bool EstOrdreAchat => string.Equals(typeOrdre, "buy", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// RM007 et EF043 : un ordre n'est modifiable ou annulable que dans l'état actif autorisé par le serveur
    /// </summary>
    public bool EstActif => string.Equals(statut, "active", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(statut, "pending", StringComparison.OrdinalIgnoreCase);

    public string NomCarteAffichee => Carte != null && !string.IsNullOrWhiteSpace(Carte.Marque)
        ? Carte.NomComplet
        : $"Carte #{IdentifiantCarte}";

    public string TypeLibelle => EstOrdreAchat
        ? $"🛒 ACHAT AUTO (Cours ≤ Seuil · Qté {Quantite})"
        : $"🏷 VENTE AUTO (Cours ≥ Seuil · Qté {Quantite})";

    public string SeuilCompletFormate => $"Seuil déclencheur : {Carte.FormaterMontant(SeuilPrix, Devise)}";

    /// <summary>
    /// EF042 et UX003 : distingue clairement les états actif, en cours, exécuté, annulé, expiré et rejeté
    /// </summary>
    public string StatutLibelle
    {
        get
        {
            string s = (statut ?? "").Trim().ToLowerInvariant();
            if (s == "active" || s == "pending")
                return "⏳ ACTIF";
            if (s == "executing" || s == "processing")
                return "⚙️ EN COURS";
            if (s == "executed" || s == "filled" || s == "completed")
                return "✅ EXÉCUTÉ";
            if (s == "cancelled" || s == "canceled")
                return "✕ ANNULÉ";
            if (s == "expired")
                return "⌛ EXPIRÉ";
            if (s == "rejected" || s == "failed")
                return "⚠️ REJETÉ";
            return s.ToUpperInvariant();
        }
    }

    /// <summary>
    /// RM011 et EF042 : affiche la date en heure locale ainsi que le résultat ou l'identifiant de transaction serveur
    /// </summary>
    public string DateEtResultatFormate
    {
        get
        {
            var cultureFr = CultureInfo.GetCultureInfo("fr-FR");
            string texteBase = $"Créé le {dateCreation.ToLocalTime().ToString("dd/MM/yyyy à HH:mm", cultureFr)}";

            if (dateExecution.HasValue)
            {
                texteBase += $" · Exécuté le {dateExecution.Value.ToLocalTime().ToString("dd/MM/yyyy à HH:mm", cultureFr)}";
            }
            else if (dateExpiration.HasValue)
            {
                texteBase += $" · Expire le {dateExpiration.Value.ToLocalTime().ToString("dd/MM/yyyy à HH:mm", cultureFr)}";
            }

            if (!string.IsNullOrWhiteSpace(identifiantTransaction))
            {
                string idCourt = identifiantTransaction.Length > 8 ? identifiantTransaction.Substring(0, 8) : identifiantTransaction;
                texteBase += $" · Transaction #{idCourt}";
            }
            else if (!string.IsNullOrWhiteSpace(resultatExecution))
            {
                texteBase += $" · {resultatExecution}";
            }

            return texteBase;
        }
    }

    #endregion
}
