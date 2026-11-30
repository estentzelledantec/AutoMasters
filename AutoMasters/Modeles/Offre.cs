using System;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Newtonsoft.Json;

namespace AutoMasters.Modeles;

/// <summary>
/// Classe qui représente une annonce de vente aux enchères d'une voiture sur le marché
/// </summary>
// ObservableObject (comme dans les ViewModels) permet de rafraîchir le compte à rebours à l'écran chaque seconde via OnPropertyChanged
public class Offre : ObservableObject
{
    #region Attributs

    private string identifiant = "";
    private string identifiantExemplaire = "";
    private Carte? carte;
    private string vendeur = "";
    private decimal prix;
    private string statut = "active";
    private bool estReservee;
    private string? identifiantReservation;
    private string? reservePar;
    private DateTime? dateExpiration;

    // Attributs propres au système d'enchères chronométrées (5min, 10min, 30min, 1h, 12h)
    private int dureeEnchereMinutes = 5;
    private DateTime? dateFinEnchere;
    private string? meilleurEncherisseur;
    private int nombreMises;

    #endregion

    #region Constructeurs

    public Offre()
    {
    }

    public Offre(
        string identifiant,
        string identifiantExemplaire,
        decimal prix,
        string vendeur = "",
        string statut = "active",
        Carte? carte = null,
        int dureeEnchereMinutes = 5,
        DateTime? dateFinEnchere = null)
    {
        this.identifiant = identifiant;
        this.identifiantExemplaire = identifiantExemplaire;
        this.prix = prix;
        this.vendeur = vendeur;
        this.statut = statut;
        this.carte = carte;
        this.dureeEnchereMinutes = dureeEnchereMinutes > 0 ? dureeEnchereMinutes : 5;
        this.dateFinEnchere = dateFinEnchere ?? DateTime.UtcNow.AddMinutes(this.dureeEnchereMinutes);
    }

    #endregion

    #region Getter/Setter

    [JsonProperty("id")]
    public string Identifiant
    {
        get => identifiant;
        set => identifiant = value ?? "";
    }

    [JsonProperty("copyId")]
    public string IdentifiantExemplaire
    {
        get => identifiantExemplaire;
        set => identifiantExemplaire = value ?? "";
    }

    [JsonProperty("card")]
    public Carte? Carte
    {
        get => carte;
        set => carte = value;
    }

    [JsonProperty("seller")]
    public string Vendeur
    {
        get => vendeur;
        set => vendeur = value ?? "";
    }

    [JsonProperty("price")]
    public decimal Prix
    {
        get => prix;
        set => prix = value;
    }

    [JsonProperty("status")]
    public string Statut
    {
        get => statut;
        set => statut = value ?? "active";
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

    [JsonProperty("reservedBy")]
    public string? ReservePar
    {
        get => reservePar;
        set => reservePar = value;
    }

    [JsonProperty("expiresAt")]
    public DateTime? DateExpiration
    {
        get => dateExpiration;
        set => dateExpiration = value;
    }

    // Durée initiale choisie par le vendeur en minutes (5, 10, 30, 60 ou 720 minutes)
    [JsonProperty("auctionDurationMinutes")]
    public int DureeEnchereMinutes
    {
        get => dureeEnchereMinutes;
        set => dureeEnchereMinutes = value > 0 ? value : 5;
    }

    // Date et heure UTC exactes de fin de l'enchère (s'allonge de +30s en cas de surenchère dans les 30 dernières secondes)
    [JsonProperty("auctionEndsAt")]
    public DateTime? DateFinEnchere
    {
        get => dateFinEnchere;
        set => dateFinEnchere = value;
    }

    // Identifiant du joueur qui détient actuellement la plus haute mise (ex: alice, bob ou charlie)
    [JsonProperty("highestBidder")]
    public string? MeilleurEncherisseur
    {
        get => meilleurEncherisseur;
        set => meilleurEncherisseur = value;
    }

    // Nombre total de mises enregistrées sur cette enchère
    [JsonProperty("bidCount")]
    public int NombreMises
    {
        get => nombreMises;
        set => nombreMises = value < 0 ? 0 : value;
    }

    #endregion

    #region Methodes

    /// <summary>
    /// Appelée chaque seconde par le minuteur (ou lors d'un changement de compte) pour actualiser l'affichage en direct
    /// </summary>
    public void ActualiserAffichageEnchere()
    {
        OnPropertyChanged(nameof(TempsRestantEnchereFormate));
        OnPropertyChanged(nameof(EstDansDernieres30Secondes));
        OnPropertyChanged(nameof(EstEnchereTerminee));
        OnPropertyChanged(nameof(AUneMise));
        OnPropertyChanged(nameof(EstMonOffre));
        OnPropertyChanged(nameof(EstMeneeParMoi));
        OnPropertyChanged(nameof(EstMeneeParAutre));
        OnPropertyChanged(nameof(EstAchetableParMoi));
        OnPropertyChanged(nameof(PeutReserver));
        OnPropertyChanged(nameof(EstReservee));
        OnPropertyChanged(nameof(EstReserveeParMoi));
        OnPropertyChanged(nameof(EstReserveeParAutre));
        OnPropertyChanged(nameof(PeutEtreRetireeParVendeur));
        OnPropertyChanged(nameof(PrixReelFormate));
        OnPropertyChanged(nameof(ValeurJetonsFormatee));
        OnPropertyChanged(nameof(LibelleMontantActuel));
        OnPropertyChanged(nameof(InfoMeilleurEncherisseurFormatee));
        OnPropertyChanged(nameof(LibelleBoutonEncherir));
        OnPropertyChanged(nameof(ExpirationReservationFormatee));
    }

    public bool EstDisponibleAchat => string.Equals(statut, "active", StringComparison.OrdinalIgnoreCase) && !EstReservee;

    /// <summary>
    /// Indique si au moins un joueur a déjà placé une mise sur cette enchère
    /// </summary>
    public bool AUneMise => !string.IsNullOrWhiteSpace(meilleurEncherisseur);

    /// <summary>
    /// Indique si l'offre a été mise en ligne par le joueur connecté (il ne peut pas enchérir sur sa propre vente)
    /// </summary>
    public bool EstMonOffre => !string.IsNullOrWhiteSpace(vendeur) &&
        string.Equals(vendeur.Trim(), AutoMasters.Services.ServiceAPI.Instance.UtilisateurConnecte?.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Indique si le joueur connecté détient déjà la meilleure mise sur cette enchère
    /// </summary>
    public bool EstMeneeParMoi => AUneMise &&
        string.Equals(meilleurEncherisseur!.Trim(), AutoMasters.Services.ServiceAPI.Instance.UtilisateurConnecte?.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Indique qu'un autre joueur mène actuellement l'enchère (on peut surenchérir plus cher que lui)
    /// </summary>
    public bool EstMeneeParAutre => AUneMise && !EstMeneeParMoi;

    /// <summary>
    /// Le vendeur ne peut retirer ou modifier son annonce que si aucun acheteur n'a encore misé dessus
    /// </summary>
    public bool PeutEtreRetireeParVendeur => EstMonOffre && !AUneMise;

    /// <summary>
    /// Nombre de secondes restantes avant la fin de l'enchère
    /// </summary>
    public int SecondesRestantesEnchere
    {
        get
        {
            if (!dateFinEnchere.HasValue)
                return dureeEnchereMinutes * 60;

            // On convertit toujours la date de fin en heure universelle (UTC) pour que tous les PC aient le même compteur
            DateTime finUtc = dateFinEnchere.Value.Kind == DateTimeKind.Utc
                ? dateFinEnchere.Value
                : dateFinEnchere.Value.ToUniversalTime();

            double secondes = (finUtc - DateTime.UtcNow).TotalSeconds;
            if (secondes <= 0)
                return 0;

            return (int)Math.Ceiling(secondes);
        }
    }

    /// <summary>
    /// Indique si le temps de l'enchère est écoulé
    /// </summary>
    public bool EstEnchereTerminee => dateFinEnchere.HasValue && SecondesRestantesEnchere <= 0;

    /// <summary>
    /// Indique qu'il reste 30 secondes ou moins : toute nouvelle surenchère rajoutera +30 secondes au compteur
    /// </summary>
    public bool EstDansDernieres30Secondes => dateFinEnchere.HasValue && SecondesRestantesEnchere > 0 && SecondesRestantesEnchere <= 30;

    /// <summary>
    /// Indique si le joueur connecté peut placer une mise ou une surenchère sur cette voiture
    /// </summary>
    public bool EstAchetableParMoi => !EstMonOffre && !EstReserveeParAutre && !EstMeneeParMoi && !EstEnchereTerminee;

    /// <summary>
    /// Indique si une réservation temporaire est possible (uniquement s'il n'y a encore aucune mise)
    /// </summary>
    public bool PeutReserver => !EstMonOffre && !EstReservee && !AUneMise && !EstEnchereTerminee;

    /// <summary>
    /// Indique si cette offre est réservée par le joueur actuellement connecté
    /// </summary>
    public bool EstReserveeParMoi => EstReservee &&
        (string.IsNullOrWhiteSpace(reservePar) ||
         string.Equals(reservePar.Trim(), AutoMasters.Services.ServiceAPI.Instance.UtilisateurConnecte?.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Indique si l'offre est bloquée par la réservation d'un autre joueur
    /// </summary>
    public bool EstReserveeParAutre => EstReservee && !EstReserveeParMoi;

    /// <summary>
    /// Texte du compte à rebours affiché en direct sur la carte du marché
    /// </summary>
    public string TempsRestantEnchereFormate
    {
        get
        {
            if (!dateFinEnchere.HasValue)
                return $"⏳ Enchère ({dureeEnchereMinutes} min)";

            int secTotales = SecondesRestantesEnchere;
            if (secTotales <= 0)
                return "⌛ Enchère terminée";

            TimeSpan ts = TimeSpan.FromSeconds(secTotales);

            // S'il reste 30 secondes ou moins, on prévient les joueurs de la règle des +30s
            if (secTotales <= 30)
                return $"🔥 {ts.Minutes:D2}:{ts.Seconds:D2} (+30s si surenchère)";

            // Si l'enchère dure 1h ou 12h, on affiche aussi les heures
            if (ts.TotalHours >= 1)
                return $"⏳ Fin dans {(int)ts.TotalHours:D2}h {ts.Minutes:D2}m {ts.Seconds:D2}s";

            return $"⏳ Fin dans {ts.Minutes:D2}:{ts.Seconds:D2}";
        }
    }

    /// <summary>
    /// Affiche qui détient la meilleure enchère en cours (ou indique qu'il n'y a pas encore de mise)
    /// </summary>
    public string InfoMeilleurEncherisseurFormatee
    {
        get
        {
            if (EstMeneeParMoi)
                return $"🏆 Vous détenez la meilleure offre ({ValeurJetonsFormatee})";

            if (AUneMise)
            {
                string pluriel = nombreMises > 1 ? "s" : "";
                return $"🔨 En tête : {meilleurEncherisseur!.ToUpperInvariant()} ({nombreMises} mise{pluriel})";
            }

            return "🔨 Aucune mise — ouvert au prix de départ";
        }
    }

    /// <summary>
    /// Précise s'il s'agit du prix de départ ou de la meilleure enchère actuelle
    /// </summary>
    public string LibelleMontantActuel => AUneMise
        ? $"🪙 Enchère actuelle : {ValeurJetonsFormatee}"
        : $"🪙 Mise de départ : {ValeurJetonsFormatee}";

    /// <summary>
    /// Montant conseillé en Jetons pour enchérir (prix de départ si 0 mise, sinon +1 Jeton au-dessus)
    /// </summary>
    public decimal ProchaineMiseConseilleeJetons => AUneMise
        ? Math.Round(ValeurJetons + 1m, 2)
        : ValeurJetons;

    /// <summary>
    /// Texte affiché sur le bouton d'enchère du Marché
    /// </summary>
    public string LibelleBoutonEncherir => AUneMise
        ? $"🔨 SURENCHÉRIR (> {ValeurJetonsFormatee})"
        : $"🔨 MISER ({ValeurJetonsFormatee})";

    /// <summary>
    /// Affiche l'heure d'expiration et le temps restant de la réservation en heure locale
    /// </summary>
    public string ExpirationReservationFormatee
    {
        get
        {
            if (!EstReservee)
                return "";
            if (!dateExpiration.HasValue)
                return "⏱️ Réservée (15 min)";

            DateTime expUtc = dateExpiration.Value.Kind == DateTimeKind.Utc
                ? dateExpiration.Value
                : dateExpiration.Value.ToUniversalTime();
            TimeSpan restant = expUtc - DateTime.UtcNow;
            if (restant.TotalSeconds <= 0)
                return "⌛ Réservation expirée";

            int min = (int)Math.Ceiling(restant.TotalMinutes);
            return $"⏱️ Expire à {expUtc.ToLocalTime():HH:mm} ({min} min restantes)";
        }
    }

    public string PrixFormate => $"{Prix:N0} €";

    public decimal PrixReelEuros => Prix;

    public string PrixReelFormate => string.Format(CultureInfo.GetCultureInfo("fr-FR"), "{0:N0} €", PrixReelEuros);

    /// <summary>
    /// Prix de vente / enchère actuelle converti en jetons (Prix / 1 000)
    /// </summary>
    public decimal ValeurJetons => Math.Round(PrixReelEuros / 1000m, 2);

    public string ValeurJetonsFormatee => Carte.FormaterMontantJetons(ValeurJetons);

    public string StatutLibelle
    {
        get
        {
            if (Statut == "active")
                return AUneMise ? $"Enchère ({meilleurEncherisseur!.ToUpperInvariant()})" : "En enchère";
            if (Statut == "reserved")
                return "Réservée";
            if (Statut == "sold")
                return "Vendue";
            if (Statut == "cancelled" || Statut == "expired")
                return "Terminée";
            return Statut;
        }
    }

    public override string ToString()
    {
        return $"Offre #{Identifiant} - {Carte?.Modele ?? IdentifiantExemplaire} à {ValeurJetonsFormatee} ({StatutLibelle})";
    }

    #endregion
}
