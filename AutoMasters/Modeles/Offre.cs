using System;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Newtonsoft.Json;

namespace AutoMasters.Modeles;

/// <summary>
/// Classe qui représente une offre de vente officielle sur le marché (GET /cards/{id}/offers et POST /offers).
/// Liée à : Carte, ServiceAPI, MarcheVueModele, FicheCarteVueModele, CreationOffreVueModele
/// </summary>
// ObservableObject permet d'avertir l'interface XAML quand le compte à rebours ou les boutons d'action évoluent
public class Offre : ObservableObject
{
    #region Attributs

    private string identifiant = "";
    private string identifiantExemplaire = "";
    private string identifiantCarte = "";
    private Carte? carte;
    private string vendeur = "";
    private string utilisateurCourant = "";
    private string nomAffichageUtilisateurCourant = "";
    private decimal prix;
    private string devise = "EUR";
    private string statut = "active";
    private long version;
    private bool estReservee;
    private string? identifiantReservation;
    private string? reservePar;
    private DateTimeOffset? dateCreation;
    private DateTime? dateExpiration;

    #endregion

    #region Constructeurs

    /// <summary>
    /// Constructeur vide utilisé par Newtonsoft.Json lors de la désérialisation des offres du marché.
    /// Liée à : ServiceAPI, MarcheVueModele
    /// </summary>
    public Offre()
    {
    }

    /// <summary>
    /// Initialise une offre de vente avec son identifiant, l'exemplaire mis en vente, son prix et sa carte liée.
    /// Liée à : Carte, ServiceAPI, MarcheVueModele, CreationOffreVueModele
    /// </summary>
    public Offre(
        string identifiant,
        string identifiantExemplaire,
        decimal prix,
        string vendeur = "",
        string statut = "active",
        Carte? carte = null,
        string devise = "EUR")
    {
        this.identifiant = identifiant ?? "";
        this.identifiantExemplaire = identifiantExemplaire ?? "";
        this.prix = prix;
        this.vendeur = vendeur ?? "";
        this.statut = statut ?? "active";
        this.carte = carte;
        this.identifiantCarte = carte?.Identifiant ?? "";
        this.devise = string.IsNullOrWhiteSpace(devise) ? "EUR" : devise;
    }

    #endregion

    #region Getter/Setter

    [JsonProperty("id")]
    public string Identifiant
    {
        get => identifiant;
        set => identifiant = value ?? "";
    }

    [JsonProperty("offerId")]
    private string? IdentifiantOffreAlternatif
    {
        set
        {
            if (!string.IsNullOrWhiteSpace(value) && string.IsNullOrWhiteSpace(identifiant))
                identifiant = value;
        }
    }

    [JsonProperty("copyId")]
    public string IdentifiantExemplaire
    {
        get => identifiantExemplaire;
        set => identifiantExemplaire = value ?? "";
    }

    [JsonProperty("cardId")]
    public string IdentifiantCarte
    {
        get => string.IsNullOrWhiteSpace(identifiantCarte) ? (carte?.Identifiant ?? "") : identifiantCarte;
        set => identifiantCarte = value ?? "";
    }

    [JsonProperty("card")]
    public Carte? Carte
    {
        get => carte;
        set => carte = value;
    }

    [JsonProperty("sellerUsername")]
    public string Vendeur
    {
        get => vendeur;
        set => vendeur = value ?? "";
    }

    [JsonProperty("seller")]
    private string? VendeurAlternatif
    {
        set
        {
            if (!string.IsNullOrWhiteSpace(value) && string.IsNullOrWhiteSpace(vendeur))
                vendeur = value;
        }
    }

    public string UtilisateurCourant
    {
        get => string.IsNullOrWhiteSpace(utilisateurCourant)
            ? (AutoMasters.Services.ServiceAPI.Instance.UtilisateurConnecte ?? "")
            : utilisateurCourant;
        set => utilisateurCourant = value ?? "";
    }

    public string NomAffichageUtilisateurCourant
    {
        get => string.IsNullOrWhiteSpace(nomAffichageUtilisateurCourant)
            ? (AutoMasters.Services.ServiceAPI.Instance.NomAffichageConnecte ?? "")
            : nomAffichageUtilisateurCourant;
        set => nomAffichageUtilisateurCourant = value ?? "";
    }

    [JsonProperty("price")]
    public decimal Prix
    {
        get => prix;
        set => prix = value;
    }

    [JsonProperty("currency")]
    public string Devise
    {
        get => devise;
        set => devise = string.IsNullOrWhiteSpace(value) ? (carte?.DeviseCours ?? "EUR") : value;
    }

    [JsonProperty("status")]
    public string Statut
    {
        get => statut;
        set => statut = value ?? "active";
    }

    [JsonProperty("version")]
    public long Version
    {
        get => version;
        set => version = value;
    }

    [JsonProperty("isReserved")]
    public bool EstReservee
    {
        get => estReservee || string.Equals(statut, "reserved", StringComparison.OrdinalIgnoreCase);
        set => estReservee = value;
    }

    [JsonProperty("reservationId")]
    public string? IdentifiantReservation
    {
        get => identifiantReservation;
        set => identifiantReservation = value;
    }

    [JsonProperty("reservedByUsername")]
    public string? ReservePar
    {
        get => reservePar;
        set => reservePar = value;
    }

    [JsonProperty("reservedBy")]
    private string? ReserveParAlternatif
    {
        set
        {
            if (!string.IsNullOrWhiteSpace(value) && string.IsNullOrWhiteSpace(reservePar))
                reservePar = value;
        }
    }

    [JsonProperty("createdAt")]
    public DateTimeOffset? DateCreation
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

    [JsonProperty("reservationExpiresAt")]
    private DateTime? DateExpirationReservationAlternative
    {
        set
        {
            if (value.HasValue && !dateExpiration.HasValue)
                dateExpiration = value;
        }
    }

    #endregion

    #region Methodes

    /// <summary>
    /// Rafraîchit en direct le compte à rebours de réservation et la visibilité des boutons d'action en XAML.
    /// Liée à : MarcheVueModele, FicheCarteVueModele
    /// </summary>
    public void ActualiserAffichageOffre()
    {
        // OnPropertyChanged force l'interface graphique à réévaluer chaque propriété liée à cette offre
        OnPropertyChanged(nameof(EstMonOffre));
        OnPropertyChanged(nameof(EstReservee));
        OnPropertyChanged(nameof(EstReserveeActivement));
        OnPropertyChanged(nameof(ReservationEstExpiree));
        OnPropertyChanged(nameof(SecondesRestantesReservation));
        OnPropertyChanged(nameof(EstReserveeParMoi));
        OnPropertyChanged(nameof(EstReserveeParAutre));
        OnPropertyChanged(nameof(EstAchetableParMoi));
        OnPropertyChanged(nameof(PeutConfirmerReservation));
        OnPropertyChanged(nameof(PeutReserver));
        OnPropertyChanged(nameof(PeutEtreRetireeParVendeur));
        OnPropertyChanged(nameof(PrixReelFormate));
        OnPropertyChanged(nameof(LibelleMontantActuel));
        OnPropertyChanged(nameof(StatutLibelle));
        OnPropertyChanged(nameof(InfoStatutOffreFormatee));
        OnPropertyChanged(nameof(ExpirationReservationFormatee));
    }

    /// <summary>
    /// Nombre de secondes restantes avant l'expiration de la réservation (RM004)
    /// </summary>
    public int SecondesRestantesReservation
    {
        get
        {
            if (!EstReservee)
                return 0;
            if (!dateExpiration.HasValue)
                return 300;

            DateTime expUtc = dateExpiration.Value.Kind == DateTimeKind.Utc
                ? dateExpiration.Value
                : dateExpiration.Value.ToUniversalTime();

            double secondes = (expUtc - DateTime.UtcNow).TotalSeconds;
            if (secondes <= 0)
                return 0;

            return (int)Math.Ceiling(secondes);
        }
    }

    /// <summary>
    /// RM004 et REC08 : indique si une réservation est active et non encore arrivée à expiration
    /// </summary>
    public bool EstReserveeActivement => EstReservee && (!dateExpiration.HasValue || SecondesRestantesReservation > 0);

    // === [9a] RESERVATION : DETECTION D'EXPIRATION UTC & DESACTIVATION DU BOUTON CONFIRMER (Maxime) ===
    /// <summary>
    /// RM004 et REC08 : détecte l'expiration de la réservation pour stopper le compteur et resynchroniser l'offre
    /// </summary>
    // "=>" est un raccourci de propriété C# qui équivaut à "get { return ...; }"
    public bool ReservationEstExpiree => EstReservee && dateExpiration.HasValue && SecondesRestantesReservation <= 0;

    /// <summary>
    /// Compare une identité reçue du serveur (vendeur ou réservataire) avec l'utilisateur actuellement connecté.
    /// Liée à : ServiceAPI, MarcheVueModele, FicheCarteVueModele
    /// </summary>
    private bool CorrespondAUtilisateurCourant(string? identiteServeur)
    {
        if (string.IsNullOrWhiteSpace(identiteServeur))
            return false;

        string valeur = identiteServeur.Trim();
        string login = UtilisateurCourant.Trim();
        string nomAffiche = NomAffichageUtilisateurCourant.Trim();

        // StringComparison.OrdinalIgnoreCase ignore la casse (majuscules/minuscules) lors de la comparaison des pseudos
        if (!string.IsNullOrWhiteSpace(login) &&
            (string.Equals(valeur, login, StringComparison.OrdinalIgnoreCase) ||
             valeur.StartsWith(login + " ", StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(nomAffiche) &&
            string.Equals(valeur, nomAffiche, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return false;
    }

    public bool EstMonOffre => CorrespondAUtilisateurCourant(vendeur);

    public bool EstReserveeParMoi => EstReserveeActivement && CorrespondAUtilisateurCourant(reservePar);

    public bool EstReserveeParAutre => EstReserveeActivement && !EstReserveeParMoi;

    /// <summary>
    /// EF030 : un acheteur peut acquérir une offre active libre ou une offre qu'il a lui-même réservée avant expiration
    /// </summary>
    public bool EstAchetableParMoi => !EstMonOffre &&
        !EstReserveeParAutre &&
        !ReservationEstExpiree &&
        (string.Equals(statut, "active", StringComparison.OrdinalIgnoreCase) || EstReserveeParMoi);

    /// <summary>
    /// REC08 : disparaît automatiquement dès que l'expiration de la réservation est atteinte
    /// </summary>
    public bool PeutConfirmerReservation => EstReserveeParMoi && !ReservationEstExpiree;

    /// <summary>
    /// EF033 : permet de poser une réservation temporaire sur une offre libre d'un autre membre
    /// </summary>
    public bool PeutReserver => !EstMonOffre &&
        !EstReserveeActivement &&
        string.Equals(statut, "active", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// EF032 : le vendeur peut modifier ou retirer son offre tant qu'elle est active et non réservée
    /// </summary>
    public bool PeutEtreRetireeParVendeur => EstMonOffre &&
        !EstReserveeActivement &&
        string.Equals(statut, "active", StringComparison.OrdinalIgnoreCase);

    public string PrixReelFormate => Carte.FormaterMontant(Prix, Devise);

    public string LibelleMontantActuel => $"Prix demandé : {PrixReelFormate}";

    public string LibelleBoutonAcheter => EstReserveeParMoi
        ? $"🛒 CONFIRMER L'ACHAT ({PrixReelFormate})"
        : $"🛒 ACHETER ({PrixReelFormate})";

    public string VendeurFormate => string.IsNullOrWhiteSpace(Vendeur)
        ? "Membre du marché"
        : Vendeur;

    /// <summary>
    /// UX003 : statut lisible avec icône explicite sans dépendre uniquement de la couleur
    /// </summary>
    public string StatutLibelle
    {
        get
        {
            string s = (Statut ?? "").Trim().ToLowerInvariant();
            if (EstReserveeActivement)
                return "🔒 RÉSERVÉE";
            if (s == "active")
                return "🟢 DISPONIBLE";
            if (s == "sold")
                return "✅ VENDUE";
            if (s == "cancelled")
                return "✕ RETIRÉE";
            if (s == "expired")
                return "⌛ EXPIRÉE";
            return s.ToUpperInvariant();
        }
    }

    public string InfoStatutOffreFormatee
    {
        get
        {
            if (EstReserveeParMoi)
                return "🔒 Réservée pour vous — confirmez votre achat avant l'expiration";
            if (EstReserveeParAutre)
                return $"🔒 Temporairement réservée par {(string.IsNullOrWhiteSpace(reservePar) ? "un autre membre" : reservePar)}";
            if (EstMonOffre)
                return "🏷 Votre offre est publiée sur le marché";
            return $"🟢 Offre disponible immédiatement · Vendeur : {VendeurFormate}";
        }
    }

    /// <summary>
    /// RM004, RM011 et EF033 : affiche l'heure locale d'expiration et le temps restant exact en minutes et secondes
    /// </summary>
    public string ExpirationReservationFormatee
    {
        get
        {
            if (!EstReservee)
                return "";
            if (!dateExpiration.HasValue)
                return "⏱️ Réservation active";

            int secRestantes = SecondesRestantesReservation;
            if (secRestantes <= 0)
                return "⌛ Réservation expirée — resynchronisation...";

            DateTime expUtc = dateExpiration.Value.Kind == DateTimeKind.Utc
                ? dateExpiration.Value
                : dateExpiration.Value.ToUniversalTime();
            // TimeSpan.FromSeconds convertit le nombre de secondes restantes en format minutes:secondes
            TimeSpan restant = TimeSpan.FromSeconds(secRestantes);
            return $"⏱️ Expire à {expUtc.ToLocalTime():HH:mm:ss} ({(int)restant.TotalMinutes:D2}:{restant.Seconds:D2} restantes)";
        }
    }

    /// <summary>
    /// Retourne une description textuelle courte de l'offre (numéro, carte, prix et statut).
    /// Liée à : Carte, MarcheVueModele
    /// </summary>
    public override string ToString()
    {
        return $"Offre #{Identifiant} - {Carte?.NomComplet ?? IdentifiantCarte} à {PrixReelFormate} ({StatutLibelle})";
    }

    #endregion
}
