using System;
using System.Globalization;
using Newtonsoft.Json;

namespace AutoMasters.Modeles;

/// <summary>
/// Reçu officiel renvoyé par le serveur après validation finale d'un achat (POST /orders/buy) ou d'un don (POST /gifts)
/// </summary>
public class RecuTransaction
{
    #region Attributs

    private string identifiantTransaction = "";
    private string identifiantOffre = "";
    private string statut = "";
    private decimal montant;
    private string devise = "EUR";
    private string cleIdempotence = "";
    private DateTimeOffset horodatage = DateTimeOffset.UtcNow;

    #endregion

    #region Constructeurs

    /// <summary>
    /// Constructeur vide utilisé par Newtonsoft.Json pour lire le reçu d'achat ou de don renvoyé par le serveur.
    /// Liée à : ServiceAPI, MarcheVueModele, FicheCarteVueModele, GarageVueModele
    /// </summary>
    public RecuTransaction()
    {
    }

    /// <summary>
    /// Initialise un reçu de transaction officiel avec son identifiant serveur, son statut, son montant et son horodatage.
    /// Liée à : ServiceAPI, MarcheVueModele, FicheCarteVueModele, GarageVueModele
    /// </summary>
    public RecuTransaction(
        string identifiantTransaction,
        string statut,
        decimal montant,
        string devise = "EUR",
        string identifiantOffre = "",
        string cleIdempotence = "",
        DateTimeOffset? horodatage = null)
    {
        this.identifiantTransaction = identifiantTransaction ?? "";
        this.statut = statut ?? "";
        this.montant = montant;
        this.devise = string.IsNullOrWhiteSpace(devise) ? "EUR" : devise;
        this.identifiantOffre = identifiantOffre ?? "";
        this.cleIdempotence = cleIdempotence ?? "";
        this.horodatage = horodatage ?? DateTimeOffset.UtcNow;
    }

    #endregion

    #region Getter/Setter

    [JsonProperty("transactionId")]
    public string IdentifiantTransaction
    {
        get => identifiantTransaction;
        set => identifiantTransaction = value ?? "";
    }

    [JsonProperty("id")]
    private string? IdentifiantAlternatif
    {
        set
        {
            if (!string.IsNullOrWhiteSpace(value) && string.IsNullOrWhiteSpace(identifiantTransaction))
                identifiantTransaction = value;
        }
    }

    [JsonProperty("offerId")]
    public string IdentifiantOffre
    {
        get => identifiantOffre;
        set => identifiantOffre = value ?? "";
    }

    [JsonProperty("status")]
    public string Statut
    {
        get => statut;
        set => statut = value ?? "";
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

    public string CleIdempotence
    {
        get => cleIdempotence;
        set => cleIdempotence = value ?? "";
    }

    [JsonProperty("createdAt")]
    public DateTimeOffset Horodatage
    {
        get => horodatage;
        set => horodatage = value;
    }

    #endregion

    #region Methodes

    // === [8b] RECU TRANSACTION : LISTE BLANCHE STRICTE RM005 (Maxime) ===
    /// <summary>
    /// Conformément à RM005, une transaction n'est réussie que si le serveur renvoie un identifiant non vide et un statut final positif explicite
    /// (pending, processing, un statut absent ou un échec sont strictement refusés).
    /// Liée à : ServiceAPI, MarcheVueModele, OrdresVueModele, GarageVueModele
    /// </summary>
    public bool EstValideParServeur
    {
        get
        {
            // Sans identifiant de transaction renvoyé par le serveur, on refuse tout de suite
            if (string.IsNullOrWhiteSpace(identifiantTransaction))
                return false;

            // Sans statut renvoyé par le serveur, on refuse aussi (un statut vide n'est pas une confirmation)
            if (string.IsNullOrWhiteSpace(statut))
                return false;

            // Liste blanche stricte des statuts finaux positifs reconnus par le serveur (RM005)
            // Tout autre statut (pending, processing, failed, cancelled...) renverra automatiquement false
            string s = statut.Trim().ToLowerInvariant();
            return s == "completed"
                || s == "succeeded"
                || s == "confirmed"
                || s == "executed"
                || s == "filled"
                || s == "ok";
        }
    }

    /// <summary>
    /// Indique si le statut renvoyé par le serveur correspond à un état intermédiaire non final ou absent (résultat inconnu à vérifier).
    /// Liée à : ServiceAPI, MarcheVueModele, OrdresVueModele
    /// </summary>
    public bool EstEnTraitement
    {
        get
        {
            if (string.IsNullOrWhiteSpace(statut))
                return true;

            string s = statut.Trim().ToLowerInvariant();
            return s == "pending"
                || s == "processing"
                || s == "in_progress"
                || s == "queued";
        }
    }

    public string MontantFormate => Carte.FormaterMontant(montant, devise);

    public string DateLocaleFormatee => horodatage.ToLocalTime().ToString("dd/MM/yyyy à HH:mm:ss", CultureInfo.GetCultureInfo("fr-FR"));

    #endregion
}
