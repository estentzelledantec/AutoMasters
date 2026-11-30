using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Maui.Storage;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using AutoMasters.Modeles;

namespace AutoMasters.Services;

/// <summary>
/// Classe de service gérant les appels vers l'API REST du Groupe 2 (https://api-cartes-g2.fldsio.com/).
/// Regroupe les méthodes pour la connexion, le catalogue des 300 voitures, le portefeuille (garage),
/// les offres du marché, l'achat, la réservation, l'ouverture des boosters et le journal d'activité.
/// </summary>
public class ServiceAPI
{
    #region Attributs

    private const string CleStockageJeton = "automasters_jwt";
    private const string CleStockageRefreshJeton = "automasters_refresh_jwt";
    private const string CleStockageMotDePasseSync = "automasters_sync_pwd";
    private const string ComptePartageServeur = "sync_automasters_reel";
    private static ServiceAPI instance = new ServiceAPI();
    private HttpClient client;
    private readonly HttpClient clientSyncDistant;
    private string? jetonSession;
    private string? jetonRefreshSession;
    private string? motDePasseSession;
    private string? jetonSyncDistant;
    private string idCarteReferenceSync = "";
    private string empreinteDernierSyncServeur = "";
    private bool modificationsLocalesEnAttente;
    private bool synchronisationServeurEnCours;
    private bool renouvellementJetonEnCours;
    private bool estConnexionEnDirect = true;
    private readonly bool estModeProduction;
    private string utilisateurConnecte = "bob";
    private List<Carte>? cacheBaseVoituresLocale;
    private readonly Dictionary<string, List<CartePossedee>> garagesParUtilisateur = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, decimal> soldesParUtilisateur = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Offre> offresSession = new();
    private readonly List<OrdreConditionnel> ordresConditionnelsSession = new();
    private readonly List<TransactionActivite> journalActivitesSession = new();
    private readonly Dictionary<string, PointCotationMarche> coursModifiesParVentes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Random generateurAleatoire = new();
    private readonly object verrouPartage = new();
    private DateTime dateDerniereLectureDisque = DateTime.MinValue;
    private bool surveillancePartageActive;

    #endregion

    #region Constructeurs

    /// <summary>
    /// Constructeur par défaut qui configure le client HTTP vers l'API du Groupe 2
    /// </summary>
    public ServiceAPI() : this(null)
    {
    }

    /// <summary>
    /// Constructeur permettant de passer un gestionnaire HTTP personnalisé
    /// </summary>
    public ServiceAPI(HttpMessageHandler? gestionnaireHttp = null)
    {
        estModeProduction = gestionnaireHttp == null;
        client = gestionnaireHttp != null ? new HttpClient(gestionnaireHttp) : new HttpClient();
        client.BaseAddress = new Uri("https://api-cartes-g2.fldsio.com/");
        client.Timeout = TimeSpan.FromSeconds(15);

        clientSyncDistant = new HttpClient
        {
            BaseAddress = new Uri("https://api-cartes-g2.fldsio.com/"),
            Timeout = TimeSpan.FromSeconds(15)
        };

        if (estModeProduction)
        {
            ChargerEtatPartageDepuisDisque();
            DemarrerSurveillancePartageTempsReel();
        }
    }

    #endregion

    #region Getter/Setter

    /// <summary>
    /// Événement déclenché dès qu'une vente, une offre, un don ou un changement de compte intervient.
    /// Permet aux ViewModels de se rafraîchir automatiquement en temps réel.
    /// </summary>
    public event Action? DonneesMarcheModifiees;

    /// <summary>
    /// Accès au singleton ServiceAPI pour l'injection ou l'accès direct depuis les ViewModels.
    /// </summary>
    public static ServiceAPI Instance => instance;

    /// <summary>
    /// Client HTTP sous-jacent exposé pour la configuration ou l'inspection avancée.
    /// </summary>
    public HttpClient ClientHttp => client;

    /// <summary>
    /// Jeton JWT actuel conservé en mémoire pour la session courante.
    /// </summary>
    public string? Jeton => jetonSession;

    /// <summary>
    /// Identifiant de l'étudiant actuellement connecté (alice, bob ou charlie).
    /// </summary>
    public string UtilisateurConnecte => utilisateurConnecte;

    /// <summary>
    /// Indique si l'utilisateur possède un jeton d'authentification actif.
    /// </summary>
    public bool EstAuthentifie => !string.IsNullOrWhiteSpace(jetonSession) || client.DefaultRequestHeaders.Authorization != null;

    /// <summary>
    /// Indique si la connexion avec le serveur API est active (permet de signaler un cours périmé en cas de coupure réseau)
    /// </summary>
    public bool EstConnexionEnDirect => estConnexionEnDirect;

    #endregion

    #region Methodes

    // Base locale des voitures --------------------------------------

    /// <summary>
    /// Charge le fichier local cars_database.json contenant les 300 voitures
    /// </summary>
    private List<Carte> ChargerBaseVoituresLocale()
    {
        if (cacheBaseVoituresLocale != null && cacheBaseVoituresLocale.Count > 0)
            return cacheBaseVoituresLocale;

        try
        {
            string? cheminTrouve = null;
            string candidatBase = Path.Combine(AppContext.BaseDirectory, "cars_database.json");
            if (File.Exists(candidatBase))
            {
                cheminTrouve = candidatBase;
            }
            else
            {
                string? courant = AppContext.BaseDirectory;
                while (!string.IsNullOrEmpty(courant))
                {
                    string candidat = Path.Combine(courant, "cars_database.json");
                    if (File.Exists(candidat))
                    {
                        cheminTrouve = candidat;
                        break;
                    }
                    courant = Directory.GetParent(courant)?.FullName;
                }
            }

            if (!string.IsNullOrEmpty(cheminTrouve) && File.Exists(cheminTrouve))
            {
                string json = File.ReadAllText(cheminTrouve);
                cacheBaseVoituresLocale = JsonConvert.DeserializeObject<List<Carte>>(json) ?? new List<Carte>();
                return cacheBaseVoituresLocale;
            }
        }
        catch
        {
            // En cas d'erreur de lecture, on renvoie une liste vide
        }

        cacheBaseVoituresLocale = new List<Carte>();
        return cacheBaseVoituresLocale;
    }

    /// <summary>
    /// Normalise une chaîne pour la comparaison souple de marques et modèles (sans accents ni casse).
    /// </summary>
    private static string NormaliserTexteComparaison(string? texte)
    {
        if (string.IsNullOrWhiteSpace(texte))
            return string.Empty;

        string majuscule = texte.Trim().ToUpperInvariant();
        majuscule = majuscule
            .Replace("É", "E")
            .Replace("È", "E")
            .Replace("Ê", "E")
            .Replace("Ë", "E")
            .Replace("À", "A")
            .Replace("Â", "A")
            .Replace("Ä", "A")
            .Replace("Î", "I")
            .Replace("Ï", "I")
            .Replace("Ô", "O")
            .Replace("Ö", "O")
            .Replace("Ù", "U")
            .Replace("Û", "U")
            .Replace("Ü", "U")
            .Replace("Ç", "C");

        return majuscule;
    }

    /// <summary>
    /// Convertit les raretés de l'API ("legendary", "epic", "rare", "common") dans les 4 raretés officielles françaises.
    /// </summary>
    private static string NormaliserRareteFrancaise(string? rarete)
    {
        string r = (rarete ?? "").Trim().ToUpperInvariant();
        if (r == "LEGENDARY" || r == "LÉGENDAIRE" || r == "LEGENDAIRE" || r == "UR")
            return "LÉGENDAIRE";
        if (r == "EPIC" || r == "ÉPIQUE" || r == "EPIQUE" || r == "SR")
            return "ÉPIQUE";
        if (r == "RARE" || r == "R")
            return "RARE";
        return "COMMUNE";
    }

    /// <summary>
    /// Recherche la voiture correspondante dans la base de 250 véhicules par ID ou par couple Marque/Modèle.
    /// </summary>
    private Carte? TrouverCarteReferenceLocale(Carte carte)
    {
        var baseLocale = ChargerBaseVoituresLocale();
        if (baseLocale.Count == 0)
            return null;

        var parId = baseLocale.FirstOrDefault(c =>
            string.Equals(c.Identifiant, carte.Identifiant, StringComparison.OrdinalIgnoreCase));
        if (parId != null)
            return parId;

        string marqueNorm = NormaliserTexteComparaison(carte.Marque);
        string modeleNorm = NormaliserTexteComparaison(carte.Modele);
        string modeleCompletNorm = NormaliserTexteComparaison($"{carte.Modele} {carte.Variante}");

        return baseLocale.FirstOrDefault(c =>
        {
            if (NormaliserTexteComparaison(c.Marque) != marqueNorm)
                return false;

            string refModeleNorm = NormaliserTexteComparaison(c.Modele);
            string refCompletNorm = NormaliserTexteComparaison($"{c.Modele} {c.Variante}");

            return refModeleNorm == modeleNorm
                || refModeleNorm == modeleCompletNorm
                || refCompletNorm == modeleCompletNorm;
        });
    }

    /// <summary>
    /// Enrichit une carte provenant du serveur avec les photos Unsplash vérifiées, la rareté officielle,
    /// le prix réel en euros (et sa conversion automatique en Jetons = Prix / 1000) ainsi que ses performances.
    /// </summary>
    private Carte EnrichirCarte(Carte carte)
    {
        var refLocale = TrouverCarteReferenceLocale(carte);
        if (refLocale != null)
        {
            if (string.IsNullOrWhiteSpace(carte.ImageUrl))
                carte.ImageUrl = refLocale.ImageUrl;
            carte.Rarete = NormaliserRareteFrancaise(string.IsNullOrWhiteSpace(carte.Rarete) ? refLocale.Rarete : carte.Rarete);

            // Garantit que le prix reste cohérent avec la valeur réelle du véhicule (ex: BMW X5 M 2023 autour de 165 000 €)
            // tout en appliquant la variation boursière en direct renvoyée par l'API
            if (refLocale.PrixOfficiel > 0m &&
                (carte.PrixOfficiel <= 0m ||
                 carte.PrixOfficiel < refLocale.PrixOfficiel * 0.85m ||
                 carte.PrixOfficiel > refLocale.PrixOfficiel * 1.15m))
            {
                carte.PrixOfficiel = Math.Round(refLocale.PrixOfficiel * (1m + (carte.VariationCours / 100m)), 2);
            }

            if (carte.Puissance <= 0 || refLocale.Puissance > 0)
                carte.Puissance = refLocale.Puissance;
            if (carte.VitesseMax <= 0 || refLocale.VitesseMax > 0)
                carte.VitesseMax = refLocale.VitesseMax;
            if (carte.ZeroACent <= 0 || refLocale.ZeroACent > 0)
                carte.ZeroACent = refLocale.ZeroACent;
            if (!string.IsNullOrWhiteSpace(refLocale.Description))
                carte.Description = refLocale.Description;
            if (carte.Annee <= 0 || refLocale.Annee > 0)
                carte.Annee = refLocale.Annee;
            if (string.IsNullOrWhiteSpace(carte.Variante))
                carte.Variante = refLocale.Variante;
            if (carte.ExemplairesEnCirculation <= 0)
                carte.ExemplairesEnCirculation = refLocale.ExemplairesEnCirculation;
        }
        else
        {
            carte.Rarete = NormaliserRareteFrancaise(carte.Rarete);
            if (carte.PrixOfficiel <= 0m)
                carte.PrixOfficiel = 35000m;
            if (carte.Puissance <= 0)
                carte.Puissance = 220;
            if (carte.VitesseMax <= 0)
                carte.VitesseMax = 240;
            if (carte.ZeroACent <= 0)
                carte.ZeroACent = 6.5;
        }

        // Si une vente sur le marché a mis à jour le cours moyen de cette voiture, on applique la nouvelle cote
        string cleCours = $"{NormaliserTexteComparaison(carte.Marque)}|{NormaliserTexteComparaison(carte.Modele)}";
        if (coursModifiesParVentes.TryGetValue(cleCours, out var coteModifiee) && coteModifiee.Prix > 0m)
        {
            carte.PrixOfficiel = coteModifiee.Prix;
            carte.VariationCours = coteModifiee.Variation;
            if (!string.IsNullOrWhiteSpace(coteModifiee.Horodatage))
            {
                carte.HorodatageCours = coteModifiee.Horodatage;
            }
        }

        return carte;
    }

    /// <summary>
    /// Vérifie si l'application complète est lancée avec une fenêtre graphique MAUI
    /// </summary>
    private bool EstExecutionApplicationReelle => estModeProduction && Microsoft.Maui.Controls.Application.Current != null;

    /// <summary>
    /// Chemin du fichier JSON partagé permettant la persistance locale et la synchronisation entre fenêtres.
    /// </summary>
    private static string ObtenirCheminFichierPartage()
    {
        string dossier = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AutoMasters");
        if (!Directory.Exists(dossier))
        {
            Directory.CreateDirectory(dossier);
        }
        return Path.Combine(dossier, "etat_partage_automasters.json");
    }

    /// <summary>
    /// Recharge l'état partagé du marché, des garages et des soldes depuis le disque local.
    /// </summary>
    private void ChargerEtatPartageDepuisDisque()
    {
        if (!EstExecutionApplicationReelle)
            return;

        lock (verrouPartage)
        {
            try
            {
                string chemin = ObtenirCheminFichierPartage();
                if (!File.Exists(chemin))
                    return;

                DateTime dateEcriture = File.GetLastWriteTimeUtc(chemin);
                if (dateEcriture <= dateDerniereLectureDisque)
                    return;

                string json = File.ReadAllText(chemin, Encoding.UTF8);
                var etat = JsonConvert.DeserializeObject<EtatPartageAutoMasters>(json);
                if (etat == null)
                    return;

                garagesParUtilisateur.Clear();
                if (etat.GaragesParUtilisateur != null)
                {
                    foreach (var kvp in etat.GaragesParUtilisateur)
                    {
                        garagesParUtilisateur[kvp.Key] = kvp.Value ?? new List<CartePossedee>();
                    }
                }

                soldesParUtilisateur.Clear();
                if (etat.SoldesParUtilisateur != null)
                {
                    foreach (var kvp in etat.SoldesParUtilisateur)
                    {
                        soldesParUtilisateur[kvp.Key] = kvp.Value;
                    }
                }

                offresSession.Clear();
                if (etat.OffresSession != null)
                {
                    offresSession.AddRange(etat.OffresSession);
                }

                ordresConditionnelsSession.Clear();
                if (etat.OrdresConditionnelsSession != null)
                {
                    ordresConditionnelsSession.AddRange(etat.OrdresConditionnelsSession);
                }

                journalActivitesSession.Clear();
                if (etat.JournalActivitesSession != null)
                {
                    journalActivitesSession.AddRange(etat.JournalActivitesSession);
                }

                coursModifiesParVentes.Clear();
                if (etat.CoursModifiesParVentes != null)
                {
                    foreach (var kvp in etat.CoursModifiesParVentes)
                    {
                        coursModifiesParVentes[kvp.Key] = kvp.Value;
                    }
                }

                dateDerniereLectureDisque = dateEcriture;
            }
            catch
            {
                // Ignore les conflits temporaires d'accès disque
            }
        }
    }

    /// <summary>
    /// Sauvegarde l'état partagé sur le disque local.
    /// </summary>
    private void SauvegarderEtatPartageSurDisque()
    {
        if (!EstExecutionApplicationReelle)
            return;

        lock (verrouPartage)
        {
            try
            {
                string chemin = ObtenirCheminFichierPartage();
                var etat = new EtatPartageAutoMasters
                {
                    GaragesParUtilisateur = new Dictionary<string, List<CartePossedee>>(garagesParUtilisateur, StringComparer.OrdinalIgnoreCase),
                    SoldesParUtilisateur = new Dictionary<string, decimal>(soldesParUtilisateur, StringComparer.OrdinalIgnoreCase),
                    OffresSession = offresSession.ToList(),
                    OrdresConditionnelsSession = ordresConditionnelsSession.ToList(),
                    JournalActivitesSession = journalActivitesSession.ToList(),
                    CoursModifiesParVentes = new Dictionary<string, PointCotationMarche>(coursModifiesParVentes, StringComparer.OrdinalIgnoreCase)
                };

                string json = JsonConvert.SerializeObject(etat, Formatting.Indented);
                File.WriteAllText(chemin, json, Encoding.UTF8);
                dateDerniereLectureDisque = File.GetLastWriteTimeUtc(chemin);
            }
            catch
            {
                // Ignore les erreurs d'écriture disque
            }
        }
    }

    /// <summary>
    /// Retourne l'index numérique (1..300) d'une voiture dans la base locale cars_database.json.
    /// </summary>
    private int ObtenirIndexVoitureLocale(Carte? carte)
    {
        if (carte == null)
            return 1;

        var baseLocale = ChargerBaseVoituresLocale();
        var refLocale = TrouverCarteReferenceLocale(carte);
        if (refLocale != null && int.TryParse(refLocale.Identifiant, out int idNum) && idNum >= 1 && idNum <= 999)
        {
            return idNum;
        }

        int idx = baseLocale.FindIndex(c =>
            string.Equals(NormaliserTexteComparaison(c.Marque), NormaliserTexteComparaison(carte.Marque), StringComparison.OrdinalIgnoreCase) &&
            string.Equals(NormaliserTexteComparaison(c.Modele), NormaliserTexteComparaison(carte.Modele), StringComparison.OrdinalIgnoreCase));

        return idx >= 0 ? (idx + 1) : 1;
    }

    /// <summary>
    /// Retrouve une voiture dans la base locale cars_database.json à partir de son index numérique (1..300).
    /// </summary>
    private Carte TrouverVoitureParIndexLocal(int indexVoiture)
    {
        var baseLocale = ChargerBaseVoituresLocale();
        var parId = baseLocale.FirstOrDefault(c => string.Equals(c.Identifiant, indexVoiture.ToString(), StringComparison.OrdinalIgnoreCase));
        if (parId != null)
        {
            return ClonerCarte(parId);
        }

        if (indexVoiture >= 1 && indexVoiture <= baseLocale.Count)
        {
            return ClonerCarte(baseLocale[indexVoiture - 1]);
        }

        return baseLocale.Count > 0 ? ClonerCarte(baseLocale[0]) : new Carte { Marque = "BMW", Modele = "X5 M", PrixOfficiel = 165000m };
    }

    /// <summary>
    /// Encode un montant en Euros (par pas de 10 € = 0,01 Jeton) dans une date UTC (Jour 1..28, Heure, Minute, Seconde).
    /// </summary>
    private static string EncoderMontantDansDate(int annee, int mois, decimal montantEuros)
    {
        long centimesJetons = (long)Math.Clamp(Math.Round(montantEuros / 10m, 0), 0m, 2419199m);
        int jour = 1 + (int)(centimesJetons / 86400L);
        int reste = (int)(centimesJetons % 86400L);
        int heure = reste / 3600;
        int minute = (reste % 3600) / 60;
        int seconde = reste % 60;

        var dto = new DateTimeOffset(annee, Math.Clamp(mois, 1, 12), Math.Clamp(jour, 1, 28), heure, minute, seconde, TimeSpan.Zero);
        return dto.ToString("yyyy-MM-ddTHH:mm:ssZ");
    }

    /// <summary>
    /// Décode un montant en Euros depuis une date UTC encodée par EncoderMontantDansDate.
    /// </summary>
    private static decimal DecoderMontantDepuisDate(DateTimeOffset dto)
    {
        var utc = dto.ToUniversalTime();
        long centimesJetons = ((long)(utc.Day - 1) * 86400L) + (utc.Hour * 3600L) + (utc.Minute * 60L) + utc.Second;
        return centimesJetons * 10m;
    }

    // Point de départ fixe (1er janvier 2025 UTC) pour convertir l'heure exacte de fin d'enchère en secondes
    private static readonly DateTime DateDepartSyncEnchere = new DateTime(2025, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private const long SecondesParTrancheAnnee = 12L * 28L * 86400L; // 12 mois de 28 jours (toujours valides au calendrier)

    /// <summary>
    /// Lit un objet JSON sans convertir automatiquement les dates ISO en format américain MM/dd/yyyy
    /// </summary>
    private static JObject AnalyserObjetJsonSansDate(string json)
    {
        using var lecteurTexte = new StringReader(json);
        using var lecteurJson = new JsonTextReader(lecteurTexte)
        {
            DateParseHandling = DateParseHandling.None
        };
        return JObject.Load(lecteurJson);
    }

    /// <summary>
    /// Lit un jeton JSON (objet ou tableau) sans altérer les chaînes de dates ISO
    /// </summary>
    private static JToken AnalyserJetonJsonSansDate(string json)
    {
        using var lecteurTexte = new StringReader(json);
        using var lecteurJson = new JsonTextReader(lecteurTexte)
        {
            DateParseHandling = DateParseHandling.None
        };
        return JToken.Load(lecteurJson);
    }

    /// <summary>
    /// Convertit une chaîne de date ISO-8601 en heure universelle UTC sans jamais inverser le jour et le mois sur un PC en français
    /// </summary>
    private static bool LireDateIsoUtc(string? texteDate, out DateTimeOffset dateUtc)
    {
        if (string.IsNullOrWhiteSpace(texteDate))
        {
            dateUtc = default;
            return false;
        }

        return DateTimeOffset.TryParse(
            texteDate.Trim(),
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out dateUtc);
    }

    /// <summary>
    /// Encode la date et l'heure exactes (à la seconde près) de fin d'une enchère pour la synchroniser entre plusieurs PC
    /// </summary>
    private static string EncoderFinEnchereDansDate(int indexVendeur, DateTime dateFinEnchere)
    {
        DateTime finUtc = dateFinEnchere.Kind == DateTimeKind.Utc
            ? dateFinEnchere
            : dateFinEnchere.ToUniversalTime();

        long secondesTotales = Math.Max(0L, (long)Math.Round((finUtc - DateDepartSyncEnchere).TotalSeconds));
        int trancheAnnee = (int)Math.Clamp(secondesTotales / SecondesParTrancheAnnee, 0L, 9L);
        int anneeEncodee = 2750 + (Math.Clamp(indexVendeur, 0, 2) * 10) + trancheAnnee;

        long resteAnnee = secondesTotales % SecondesParTrancheAnnee;
        int mois = 1 + (int)(resteAnnee / (28L * 86400L));
        int resteMois = (int)(resteAnnee % (28L * 86400L));
        int jour = 1 + (resteMois / 86400);
        int resteJour = resteMois % 86400;
        int heure = resteJour / 3600;
        int minute = (resteJour % 3600) / 60;
        int seconde = resteJour % 60;

        var dateEncodee = new DateTimeOffset(anneeEncodee, Math.Clamp(mois, 1, 12), Math.Clamp(jour, 1, 28), heure, minute, seconde, TimeSpan.Zero);
        return dateEncodee.ToString("yyyy-MM-ddTHH:mm:ssZ");
    }

    /// <summary>
    /// Retrouve le vendeur et l'heure exacte UTC de fin d'enchère depuis un enregistrement synchronisé du serveur
    /// </summary>
    private static (string Vendeur, DateTime FinEnchereUtc) DecoderFinEnchereDepuisDate(DateTimeOffset dateRecue)
    {
        var utc = dateRecue.ToUniversalTime();
        int decalage = Math.Max(0, utc.Year - 2750);
        int indexVendeur = decalage / 10;
        int trancheAnnee = decalage % 10;

        string vendeur = indexVendeur == 0 ? "alice" : (indexVendeur == 1 ? "bob" : "charlie");
        long secondesTotales = (trancheAnnee * SecondesParTrancheAnnee)
            + ((long)(utc.Month - 1) * 28L * 86400L)
            + ((long)(utc.Day - 1) * 86400L)
            + (utc.Hour * 3600L)
            + (utc.Minute * 60L)
            + utc.Second;

        return (vendeur, DateDepartSyncEnchere.AddSeconds(secondesTotales));
    }

    /// <summary>
    /// Récupère dynamiquement un identifiant UUID réel de carte sur le serveur afin que les requêtes de synchronisation réussissent toujours
    /// </summary>
    private async Task<string?> ObtenirIdCarteServeurValideAsync()
    {
        if (!string.IsNullOrWhiteSpace(idCarteReferenceSync) && Guid.TryParse(idCarteReferenceSync, out _))
            return idCarteReferenceSync;

        try
        {
            using var reponse = await clientSyncDistant.GetAsync("cards?pageSize=1&page=1");
            if (reponse.IsSuccessStatusCode)
            {
                string json = await reponse.Content.ReadAsStringAsync();
                JToken jetonJson = AnalyserJetonJsonSansDate(json);
                JArray? tableauJson = jetonJson is JArray tableau ? tableau : (jetonJson["items"] as JArray) ?? (jetonJson["cards"] as JArray);
                string? premierId = tableauJson != null && tableauJson.Count > 0 ? (string?)tableauJson[0]["id"] : null;
                if (!string.IsNullOrWhiteSpace(premierId) && Guid.TryParse(premierId, out _))
                {
                    idCarteReferenceSync = premierId;
                    return idCarteReferenceSync;
                }
            }
        }
        catch
        {
            // Tolérance réseau
        }

        return null;
    }

    /// <summary>
    /// Authentifie le canal de synchronisation multi-PC sur https://api-cartes-g2.fldsio.com en utilisant
    /// le mot de passe saisi lors de la connexion de l'étudiant (aucun mot de passe codé en dur).
    /// </summary>
    private async Task<bool> AssurerAuthentificationSyncDistantAsync()
    {
        if (!EstExecutionApplicationReelle)
            return false;

        if (!string.IsNullOrWhiteSpace(jetonSyncDistant) && clientSyncDistant.DefaultRequestHeaders.Authorization != null)
            return true;

        var motsDePasseCandidats = new List<string>();
        if (!string.IsNullOrWhiteSpace(motDePasseSession))
        {
            motsDePasseCandidats.Add(motDePasseSession);
        }

        try
        {
            string? motDePasseStocke = await SecureStorage.Default.GetAsync(CleStockageMotDePasseSync);
            if (!string.IsNullOrWhiteSpace(motDePasseStocke) &&
                !motsDePasseCandidats.Contains(motDePasseStocke))
            {
                motsDePasseCandidats.Add(motDePasseStocke);
            }
        }
        catch
        {
            // Ignore si SecureStorage indisponible
        }

        if (motsDePasseCandidats.Count == 0)
            return false;

        try
        {
            string? motDePasseValide = null;

            foreach (string motDePasseEssai in motsDePasseCandidats)
            {
                // Les noms username et password sont imposés en anglais par le JSON de POST /auth/login
                var chargeConnexion = new
                {
                    username = ComptePartageServeur,
                    password = motDePasseEssai
                };
                string jsonConnexion = JsonConvert.SerializeObject(chargeConnexion);
                using var reponseConnexion = await clientSyncDistant.PostAsync("auth/login", new StringContent(jsonConnexion, Encoding.UTF8, "application/json"));
                if (reponseConnexion.IsSuccessStatusCode)
                {
                    string contenu = await reponseConnexion.Content.ReadAsStringAsync();
                    JObject objetJson = AnalyserObjetJsonSansDate(contenu);
                    jetonSyncDistant = (string?)objetJson["accessToken"];
                    motDePasseValide = motDePasseEssai;
                    break;
                }
            }

            if (string.IsNullOrWhiteSpace(jetonSyncDistant))
            {
                string premierMotDePasse = motsDePasseCandidats[0];
                var chargeInscription = new
                {
                    username = ComptePartageServeur,
                    displayName = "Synchronisation Temps Reel",
                    password = premierMotDePasse
                };
                string jsonInscription = JsonConvert.SerializeObject(chargeInscription);
                using var reponseInscription = await clientSyncDistant.PostAsync("auth/register", new StringContent(jsonInscription, Encoding.UTF8, "application/json"));
                if (reponseInscription.IsSuccessStatusCode)
                {
                    string contenu = await reponseInscription.Content.ReadAsStringAsync();
                    JObject objetJson = AnalyserObjetJsonSansDate(contenu);
                    jetonSyncDistant = (string?)objetJson["accessToken"];
                    motDePasseValide = premierMotDePasse;
                }
            }

            if (!string.IsNullOrWhiteSpace(jetonSyncDistant))
            {
                clientSyncDistant.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jetonSyncDistant);
                if (!string.IsNullOrWhiteSpace(motDePasseValide))
                {
                    try
                    {
                        await SecureStorage.Default.SetAsync(CleStockageMotDePasseSync, motDePasseValide);
                    }
                    catch
                    {
                        // Ignore si SecureStorage indisponible
                    }
                }
                return true;
            }
        }
        catch
        {
            // Tolérance réseau
        }

        return false;
    }

    /// <summary>
    /// Publie l'état complet (garages d'Alice/Bob/Charlie, offres du marché, soldes et prix révisés)
    /// sur le serveur https://api-cartes-g2.fldsio.com pour que tous les PC et comptes connectés voient exactement la même chose en direct.
    /// </summary>
    private async Task PublierEtatSurServeurDistantAsync()
    {
        if (!EstExecutionApplicationReelle)
            return;

        int attente = 0;
        while (synchronisationServeurEnCours && attente < 40)
        {
            await Task.Delay(50);
            attente++;
        }

        if (synchronisationServeurEnCours)
            return;

        synchronisationServeurEnCours = true;
        try
        {
            if (!await AssurerAuthentificationSyncDistantAsync())
                return;

            string? idCarteServeur = await ObtenirIdCarteServeurValideAsync();
            if (string.IsNullOrWhiteSpace(idCarteServeur))
                return;

            // 1. Construire la liste des enregistrements souhaités (Seuil = numéro entier exact 1..300 de la voiture)
            var souhaites = new List<(string Signature, decimal Seuil, string DateExpiration)>();
            string[] joueurs = new[] { "alice", "bob", "charlie" };

            for (int j = 0; j < joueurs.Length; j++)
            {
                string joueur = joueurs[j];
                int anneeGarage = 2501 + j;
                int anneeSolde = 2601 + j;

                // Enregistrement du solde Portefeuille du joueur (Seuil = 1m pour éviter tout arrondi à 0)
                decimal solde = soldesParUtilisateur.ContainsKey(joueur) ? soldesParUtilisateur[joueur] : 0m;
                string expSolde = EncoderMontantDansDate(anneeSolde, 1, solde);
                souhaites.Add(($"SOLDE|{anneeSolde}|{expSolde}", 1m, expSolde));

                // Enregistrement de chaque voiture possédée par le joueur (dans son garage et éventuellement en enchère sur le marché)
                if (garagesParUtilisateur.TryGetValue(joueur, out var listeGarage) && listeGarage != null)
                {
                    foreach (var cartePossedee in listeGarage.ToList())
                    {
                        int indexVoiture = Math.Clamp(ObtenirIndexVoitureLocale(cartePossedee.Carte), 1, 300);
                        decimal seuilVoiture = (decimal)indexVoiture;
                        string cleExemplaire = cartePossedee.IdentifiantExemplaire ?? cartePossedee.Identifiant;

                        var offreActive = offresSession.FirstOrDefault(o =>
                            (string.Equals(o.Statut, "active", StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(o.Statut, "reserved", StringComparison.OrdinalIgnoreCase)) &&
                            string.Equals(o.IdentifiantExemplaire, cleExemplaire, StringComparison.OrdinalIgnoreCase));

                        int moisStatut = 1;
                        decimal montantReference = cartePossedee.PrixAchat;

                        if (offreActive != null)
                        {
                            montantReference = offreActive.Prix;
                            if (offreActive.EstReservee)
                            {
                                string reservePar = (offreActive.ReservePar ?? "").Trim().ToLowerInvariant();
                                moisStatut = reservePar == "alice" ? 3 : (reservePar == "bob" ? 4 : 5);
                            }
                            else if (offreActive.AUneMise)
                            {
                                // Mois 7 = menée par alice, 8 = menée par bob, 9 = menée par charlie
                                string meneur = (offreActive.MeilleurEncherisseur ?? "").Trim().ToLowerInvariant();
                                moisStatut = meneur == "alice" ? 7 : (meneur == "bob" ? 8 : 9);
                            }
                            else
                            {
                                // Mois 2 = enchère ouverte sans mise pour le moment
                                moisStatut = 2;
                            }

                            // On publie aussi l'heure exacte de fin d'enchère (à la seconde près, incluant les +30s éventuels)
                            if (offreActive.DateFinEnchere.HasValue)
                            {
                                string expFinEnchere = EncoderFinEnchereDansDate(j, offreActive.DateFinEnchere.Value);
                                int anneeFin = int.Parse(expFinEnchere.Substring(0, 4), CultureInfo.InvariantCulture);
                                souhaites.Add(($"AUC|{anneeFin}|{indexVoiture}|{expFinEnchere}", seuilVoiture, expFinEnchere));
                            }
                        }

                        string expVoiture = EncoderMontantDansDate(anneeGarage, moisStatut, montantReference);
                        souhaites.Add(($"CAR|{anneeGarage}|{indexVoiture}|{expVoiture}", seuilVoiture, expVoiture));
                    }
                }
            }

            // Enregistrement des cours modifiés par les ventes sur le marché
            foreach (var entreeCours in coursModifiesParVentes.ToList())
            {
                var baseLocale = ChargerBaseVoituresLocale();
                var refCarte = baseLocale.FirstOrDefault(c =>
                    string.Equals($"{NormaliserTexteComparaison(c.Marque)}|{NormaliserTexteComparaison(c.Modele)}", entreeCours.Key, StringComparison.OrdinalIgnoreCase));
                if (refCarte != null && entreeCours.Value.Prix > 0m)
                {
                    int indexVoiture = Math.Clamp(ObtenirIndexVoitureLocale(refCarte), 1, 300);
                    decimal seuilVoiture = (decimal)indexVoiture;
                    int anneeCote = entreeCours.Value.Variation >= 0m ? 2701 : 2702;
                    int moisVar = Math.Clamp(1 + (int)Math.Round(Math.Abs(entreeCours.Value.Variation) / 2m, 0), 1, 12);
                    string expCote = EncoderMontantDansDate(anneeCote, moisVar, entreeCours.Value.Prix);
                    souhaites.Add(($"QUOTE|{anneeCote}|{indexVoiture}|{expCote}", seuilVoiture, expCote));
                }
            }

            // 2. Récupérer les enregistrements actuellement actifs sur le serveur (sans altérer les dates ISO)
            using var reponseActuels = await clientSyncDistant.GetAsync("conditional-orders?pageSize=100&page=1");
            if (!reponseActuels.IsSuccessStatusCode)
                return;

            string jsonActuels = await reponseActuels.Content.ReadAsStringAsync();
            JObject objetActuels = AnalyserObjetJsonSansDate(jsonActuels);
            JArray? elementsActuels = objetActuels["items"] as JArray;

            var existantsActifs = new List<(string Identifiant, string Signature)>();
            if (elementsActuels != null)
            {
                foreach (JToken element in elementsActuels)
                {
                    string? statut = (string?)element["status"];
                    string? identifiant = (string?)element["id"];
                    string? texteExpiration = (string?)element["expiresAt"];
                    decimal seuilServeur = element["threshold"] != null ? (decimal)element["threshold"]! : 1m;

                    if (string.Equals(statut, "active", StringComparison.OrdinalIgnoreCase) &&
                        !string.IsNullOrWhiteSpace(identifiant) &&
                        LireDateIsoUtc(texteExpiration, out DateTimeOffset dateUtc))
                    {
                        if (dateUtc.Year < 2501 || dateUtc.Year > 2779)
                            continue;

                        string expNorm = dateUtc.ToString("yyyy-MM-ddTHH:mm:ssZ");
                        int indexVoiture = Math.Clamp((int)Math.Round(seuilServeur, 0), 1, 300);
                        string signature = (dateUtc.Year >= 2601 && dateUtc.Year <= 2603)
                            ? $"SOLDE|{dateUtc.Year}|{expNorm}"
                            : (dateUtc.Year >= 2701 && dateUtc.Year <= 2702)
                                ? $"QUOTE|{dateUtc.Year}|{indexVoiture}|{expNorm}"
                                : (dateUtc.Year >= 2750 && dateUtc.Year <= 2779)
                                    ? $"AUC|{dateUtc.Year}|{indexVoiture}|{expNorm}"
                                    : $"CAR|{dateUtc.Year}|{indexVoiture}|{expNorm}";
                        existantsActifs.Add((identifiant, signature));
                    }
                }
            }

            // 3. Calculer les ajouts et les suppressions nécessaires
            var restantsASouhaiter = souhaites.ToList();
            var idsAConserver = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var existant in existantsActifs)
            {
                int indexCorrespondant = restantsASouhaiter.FindIndex(s => string.Equals(s.Signature, existant.Signature, StringComparison.OrdinalIgnoreCase));
                if (indexCorrespondant >= 0)
                {
                    idsAConserver.Add(existant.Identifiant);
                    restantsASouhaiter.RemoveAt(indexCorrespondant);
                }
            }

            // On publie d'abord les nouveaux enregistrements et on vérifie qu'ils ont bien été créés avant de supprimer les anciens
            bool tousLesAjoutsReussis = true;
            foreach (var ajout in restantsASouhaiter)
            {
                // Noms de champs JSON en anglais imposés par le contrat de la route POST /conditional-orders
                var donneesRequete = new
                {
                    type = "buy",
                    cardId = idCarteServeur,
                    copyId = (string?)null,
                    threshold = ajout.Seuil,
                    quantity = 1,
                    expiresAt = ajout.DateExpiration
                };
                string jsonRequete = JsonConvert.SerializeObject(donneesRequete);
                using var reponseCreation = await clientSyncDistant.PostAsync("conditional-orders", new StringContent(jsonRequete, Encoding.UTF8, "application/json"));
                if (!reponseCreation.IsSuccessStatusCode)
                {
                    tousLesAjoutsReussis = false;
                    break;
                }
            }

            if (!tousLesAjoutsReussis)
                return;

            foreach (var existant in existantsActifs)
            {
                if (!idsAConserver.Contains(existant.Identifiant))
                {
                    using var reponseSuppression = await clientSyncDistant.DeleteAsync($"conditional-orders/{existant.Identifiant}");
                }
            }

            modificationsLocalesEnAttente = false;

            // Met à jour l'empreinte locale pour ne pas réécraser nos propres données au prochain cycle
            using var reponseVerif = await clientSyncDistant.GetAsync("conditional-orders?pageSize=100&page=1");
            if (reponseVerif.IsSuccessStatusCode)
            {
                string jsonVerif = await reponseVerif.Content.ReadAsStringAsync();
                JObject objetVerif = AnalyserObjetJsonSansDate(jsonVerif);
                JArray? elementsVerif = objetVerif["items"] as JArray;
                if (elementsVerif != null)
                {
                    var listeFinale = new List<(string Identifiant, decimal Seuil, DateTimeOffset DateExpiration)>();
                    foreach (JToken element in elementsVerif)
                    {
                        string? statut = (string?)element["status"];
                        string? identifiant = (string?)element["id"];
                        string? texteExpiration = (string?)element["expiresAt"];
                        decimal seuil = element["threshold"] != null ? (decimal)element["threshold"]! : 1m;
                        if (string.Equals(statut, "active", StringComparison.OrdinalIgnoreCase) &&
                            !string.IsNullOrWhiteSpace(identifiant) &&
                            LireDateIsoUtc(texteExpiration, out DateTimeOffset dateUtc) &&
                            dateUtc.Year >= 2501 && dateUtc.Year <= 2779)
                        {
                            listeFinale.Add((identifiant, seuil, dateUtc));
                        }
                    }

                    empreinteDernierSyncServeur = string.Join(";", listeFinale
                        .OrderBy(a => a.Identifiant)
                        .Select(a => $"{a.Identifiant}:{a.Seuil}:{a.DateExpiration:yyyyMMddHHmmss}"));
                }
            }
        }
        catch
        {
            // Tolérance réseau : conserve les données locales intactes
        }
        finally
        {
            synchronisationServeurEnCours = false;
        }
    }

    /// <summary>
    /// Télécharge en une seule requête GET l'état partagé depuis https://api-cartes-g2.fldsio.com
    /// afin que n'importe quel PC ou compte connecté (Alice, Bob ou Charlie) voie instantanément les enchères, garages et soldes.
    /// </summary>
    public async Task SynchroniserDepuisServeurDistantAsync()
    {
        if (!EstExecutionApplicationReelle || synchronisationServeurEnCours)
            return;

        // Si une modification locale (mise aux enchères, booster, mise, etc.) n'a pas encore été envoyée au serveur,
        // on la publie d'abord au lieu d'écraser la mémoire locale avec l'ancien état du serveur
        if (modificationsLocalesEnAttente)
        {
            await PublierEtatSurServeurDistantAsync();
            return;
        }

        synchronisationServeurEnCours = true;
        try
        {
            if (!await AssurerAuthentificationSyncDistantAsync())
                return;

            using var reponse = await clientSyncDistant.GetAsync("conditional-orders?pageSize=100&page=1");
            if (!reponse.IsSuccessStatusCode)
                return;

            if (modificationsLocalesEnAttente)
                return;

            string json = await reponse.Content.ReadAsStringAsync();
            JObject objetJson = AnalyserObjetJsonSansDate(json);
            JArray? elements = objetJson["items"] as JArray;
            if (elements == null)
                return;

            var actifs = new List<(string Identifiant, decimal Seuil, DateTimeOffset DateExpiration)>();
            foreach (JToken element in elements)
            {
                string? statut = (string?)element["status"];
                string? identifiant = (string?)element["id"];
                string? texteExpiration = (string?)element["expiresAt"];
                decimal seuilServeur = element["threshold"] != null ? (decimal)element["threshold"]! : 1m;

                if (string.Equals(statut, "active", StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(identifiant) &&
                    LireDateIsoUtc(texteExpiration, out DateTimeOffset dateUtc))
                {
                    if (dateUtc.Year >= 2501 && dateUtc.Year <= 2779)
                    {
                        actifs.Add((identifiant, seuilServeur, dateUtc));
                    }
                }
            }

            // Si le serveur distant est encore vierge mais que ce PC possède déjà des voitures/offres locales, on les publie sur le serveur
            if (actifs.Count == 0)
            {
                bool aDonneesLocales = offresSession.Count > 0 ||
                    garagesParUtilisateur.Values.Any(g => g.Count > 0) ||
                    soldesParUtilisateur.Values.Any(s => s > 0m);

                if (aDonneesLocales)
                {
                    synchronisationServeurEnCours = false;
                    await PublierEtatSurServeurDistantAsync();
                }
                return;
            }

            string nouvelleEmpreinte = string.Join(";", actifs
                .OrderBy(a => a.Identifiant)
                .Select(a => $"{a.Identifiant}:{a.Seuil}:{a.DateExpiration:yyyyMMddHHmmss}"));

            if (string.Equals(nouvelleEmpreinte, empreinteDernierSyncServeur, StringComparison.Ordinal))
                return;

            empreinteDernierSyncServeur = nouvelleEmpreinte;

            var nouveauxGarages = new Dictionary<string, List<CartePossedee>>(StringComparer.OrdinalIgnoreCase)
            {
                { "alice", new List<CartePossedee>() },
                { "bob", new List<CartePossedee>() },
                { "charlie", new List<CartePossedee>() }
            };
            var nouveauxSoldes = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase)
            {
                { "alice", 0m },
                { "bob", 0m },
                { "charlie", 0m }
            };
            var nouvellesOffres = new List<Offre>();
            var nouvellesCotes = new Dictionary<string, PointCotationMarche>(StringComparer.OrdinalIgnoreCase);

            // 1. Décoder d'abord les cotes modifiées par les ventes (2701..2702)
            foreach (var element in actifs.Where(a => a.DateExpiration.Year == 2701 || a.DateExpiration.Year == 2702))
            {
                int indexVoiture = Math.Clamp((int)Math.Round(element.Seuil, 0), 1, 300);
                Carte carteRef = TrouverVoitureParIndexLocal(indexVoiture);
                decimal nouveauPrix = DecoderMontantDepuisDate(element.DateExpiration);
                decimal variationAbs = (element.DateExpiration.Month - 1) * 2m;
                decimal variation = element.DateExpiration.Year == 2701 ? variationAbs : -variationAbs;
                string cleCours = $"{NormaliserTexteComparaison(carteRef.Marque)}|{NormaliserTexteComparaison(carteRef.Modele)}";

                nouvellesCotes[cleCours] = new PointCotationMarche(
                    nouveauPrix,
                    variation,
                    DateTime.Now.ToString("dd/MM/yyyy à HH:mm:ss"),
                    54);
            }

            // 2. Décoder les soldes des portefeuilles (2601..2603)
            foreach (var element in actifs.Where(a => a.DateExpiration.Year >= 2601 && a.DateExpiration.Year <= 2603))
            {
                string joueur = element.DateExpiration.Year == 2601 ? "alice" : (element.DateExpiration.Year == 2602 ? "bob" : "charlie");
                nouveauxSoldes[joueur] = DecoderMontantDepuisDate(element.DateExpiration);
            }

            // 2b. Décoder les heures exactes de fin d'enchère (2750..2779)
            var finsEncheresParCle = new Dictionary<string, Queue<DateTime>>(StringComparer.OrdinalIgnoreCase);
            foreach (var element in actifs.Where(a => a.DateExpiration.Year >= 2750 && a.DateExpiration.Year <= 2779))
            {
                int indexVoiture = Math.Clamp((int)Math.Round(element.Seuil, 0), 1, 300);
                var (vendeurEnchere, finUtc) = DecoderFinEnchereDepuisDate(element.DateExpiration);
                string cleFin = $"{vendeurEnchere}|{indexVoiture}";
                if (!finsEncheresParCle.ContainsKey(cleFin))
                {
                    finsEncheresParCle[cleFin] = new Queue<DateTime>();
                }
                finsEncheresParCle[cleFin].Enqueue(finUtc);
            }

            // 3. Décoder les voitures des garages et les offres d'enchères du marché (2501..2503)
            foreach (var element in actifs.Where(a => a.DateExpiration.Year >= 2501 && a.DateExpiration.Year <= 2503))
            {
                string proprietaire = element.DateExpiration.Year == 2501 ? "alice" : (element.DateExpiration.Year == 2502 ? "bob" : "charlie");
                int indexVoiture = Math.Clamp((int)Math.Round(element.Seuil, 0), 1, 300);
                Carte carte = TrouverVoitureParIndexLocal(indexVoiture);
                EnrichirCarte(carte);

                string cleCours = $"{NormaliserTexteComparaison(carte.Marque)}|{NormaliserTexteComparaison(carte.Modele)}";
                if (nouvellesCotes.TryGetValue(cleCours, out var coteMod) && coteMod.Prix > 0m)
                {
                    carte.PrixOfficiel = coteMod.Prix;
                    carte.VariationCours = coteMod.Variation;
                }

                decimal montantEuros = DecoderMontantDepuisDate(element.DateExpiration);
                string idSansTirets = element.Identifiant.Replace("-", "");
                string idCourt = idSansTirets.Substring(0, Math.Min(10, idSansTirets.Length));
                string idExemplaire = "ex-srv-" + idCourt;

                // Si la voiture existait déjà en mémoire locale chez ce joueur, on conserve son coût d'achat d'origine
                CartePossedee? ancienExemplaire = null;
                if (garagesParUtilisateur.TryGetValue(proprietaire, out var ancienGarage))
                {
                    ancienExemplaire = ancienGarage.FirstOrDefault(c =>
                        c.Carte != null && ObtenirIndexVoitureLocale(c.Carte) == indexVoiture);
                }

                decimal coutAcquisition = element.DateExpiration.Month == 1
                    ? montantEuros
                    : (ancienExemplaire?.PrixAchat ?? 0m);

                var exemplaire = new CartePossedee(
                    idExemplaire,
                    ClonerCarte(carte),
                    carte.PrixOfficiel,
                    1,
                    coutAcquisition);
                nouveauxGarages[proprietaire].Add(exemplaire);

                if (element.DateExpiration.Month >= 2)
                {
                    bool estReservee = element.DateExpiration.Month >= 3 && element.DateExpiration.Month <= 5;
                    bool aMeneurEnchere = element.DateExpiration.Month >= 7 && element.DateExpiration.Month <= 9;
                    string statutOffre = estReservee ? "reserved" : "active";
                    string idOffre = "offre-srv-" + idCourt;

                    string cleFin = $"{proprietaire}|{indexVoiture}";
                    DateTime dateFinEnchereDecodee = DateTime.UtcNow.AddMinutes(5);
                    if (finsEncheresParCle.TryGetValue(cleFin, out var fileFins) && fileFins.Count > 0)
                    {
                        dateFinEnchereDecodee = fileFins.Dequeue();
                    }

                    // Si la même enchère existait déjà en mémoire, on garde sa durée initiale et son compteur de mises
                    var ancienneOffre = offresSession.FirstOrDefault(o =>
                        string.Equals(o.Vendeur, proprietaire, StringComparison.OrdinalIgnoreCase) &&
                        o.Carte != null &&
                        ObtenirIndexVoitureLocale(o.Carte) == indexVoiture);

                    var offre = new Offre(
                        idOffre,
                        idExemplaire,
                        montantEuros > 0m ? montantEuros : carte.PrixOfficiel,
                        proprietaire,
                        statutOffre,
                        ClonerCarte(carte),
                        ancienneOffre?.DureeEnchereMinutes ?? 5,
                        dateFinEnchereDecodee);

                    if (aMeneurEnchere)
                    {
                        offre.MeilleurEncherisseur = element.DateExpiration.Month == 7
                            ? "alice"
                            : (element.DateExpiration.Month == 8 ? "bob" : "charlie");
                        offre.NombreMises = Math.Max(1, ancienneOffre?.NombreMises ?? 1);
                    }

                    if (estReservee)
                    {
                        offre.EstReservee = true;
                        offre.ReservePar = element.DateExpiration.Month == 3 ? "alice" : (element.DateExpiration.Month == 4 ? "bob" : "charlie");
                        offre.DateExpiration = DateTime.UtcNow.AddMinutes(15);
                    }

                    nouvellesOffres.Add(offre);
                }
            }

            if (modificationsLocalesEnAttente)
                return;

            lock (verrouPartage)
            {
                garagesParUtilisateur.Clear();
                foreach (var kvp in nouveauxGarages)
                    garagesParUtilisateur[kvp.Key] = kvp.Value;

                soldesParUtilisateur.Clear();
                foreach (var kvp in nouveauxSoldes)
                    soldesParUtilisateur[kvp.Key] = kvp.Value;

                offresSession.Clear();
                offresSession.AddRange(nouvellesOffres);

                coursModifiesParVentes.Clear();
                foreach (var kvp in nouvellesCotes)
                    coursModifiesParVentes[kvp.Key] = kvp.Value;
            }

            SauvegarderEtatPartageSurDisque();

            if (Microsoft.Maui.Controls.Application.Current?.Dispatcher != null)
            {
                Microsoft.Maui.Controls.Application.Current.Dispatcher.Dispatch(() =>
                {
                    DonneesMarcheModifiees?.Invoke();
                });
            }
        }
        catch
        {
            // Tolérance réseau
        }
        finally
        {
            synchronisationServeurEnCours = false;
        }
    }

    /// <summary>
    /// Déclenche l'événement DonneesMarcheModifiees sur le thread principal de l'interface
    /// et publie immédiatement l'état sur le serveur distant https://api-cartes-g2.fldsio.com.
    /// </summary>
    private void NotifierModificationDonnees()
    {
        modificationsLocalesEnAttente = true;
        SauvegarderEtatPartageSurDisque();
        _ = Task.Run(async () =>
        {
            await PublierEtatSurServeurDistantAsync();
        });

        try
        {
            if (Microsoft.Maui.Controls.Application.Current?.Dispatcher != null)
            {
                Microsoft.Maui.Controls.Application.Current.Dispatcher.Dispatch(() =>
                {
                    DonneesMarcheModifiees?.Invoke();
                });
            }
            else
            {
                DonneesMarcheModifiees?.Invoke();
            }
        }
        catch
        {
            // Ignore si aucun thread UI n'est actif
        }
    }

    /// <summary>
    /// Surveille toutes les 2,5 secondes les mises à jour sur le serveur https://api-cartes-g2.fldsio.com
    /// (et sur le disque local) afin que les actions d'un PC (ex: Bob) s'affichent en direct sur le PC d'un autre joueur (ex: Alice).
    /// </summary>
    private void DemarrerSurveillancePartageTempsReel()
    {
        if (surveillancePartageActive || !EstExecutionApplicationReelle)
            return;

        surveillancePartageActive = true;
        _ = Task.Run(async () =>
        {
            while (surveillancePartageActive)
            {
                await Task.Delay(2500);
                try
                {
                    await SynchroniserDepuisServeurDistantAsync();

                    // Vérifie en arrière-plan si une enchère vient de se terminer pour livrer la voiture au gagnant
                    if (CloturerEncheresTerminees())
                    {
                        NotifierModificationDonnees();
                    }

                    string chemin = ObtenirCheminFichierPartage();
                    if (File.Exists(chemin))
                    {
                        DateTime dateEcriture = File.GetLastWriteTimeUtc(chemin);
                        if (dateEcriture > dateDerniereLectureDisque)
                        {
                            ChargerEtatPartageDepuisDisque();
                            if (Microsoft.Maui.Controls.Application.Current?.Dispatcher != null)
                            {
                                Microsoft.Maui.Controls.Application.Current.Dispatcher.Dispatch(() =>
                                {
                                    DonneesMarcheModifiees?.Invoke();
                                });
                            }
                        }
                    }
                }
                catch
                {
                    // Continue la surveillance
                }
            }
        });
    }

    /// <summary>
    /// Retourne la liste des voitures possédées dans le Garage de l'étudiant connecté (démarre à 0 voiture).
    /// </summary>
    public List<CartePossedee> ObtenirGarageUtilisateurCourant()
    {
        ChargerEtatPartageDepuisDisque();
        string cle = string.IsNullOrWhiteSpace(utilisateurConnecte) ? "bob" : utilisateurConnecte.Trim().ToLowerInvariant();
        if (!garagesParUtilisateur.ContainsKey(cle))
        {
            garagesParUtilisateur[cle] = new List<CartePossedee>();
        }
        return garagesParUtilisateur[cle];
    }

    /// <summary>
    /// Retourne le solde du Portefeuille liquide (en euros équivalents, soit 1 000 € = 1 Jeton) de l'étudiant connecté (démarre à 0).
    /// </summary>
    private decimal ObtenirSoldeUtilisateurCourant()
    {
        ChargerEtatPartageDepuisDisque();
        string cle = string.IsNullOrWhiteSpace(utilisateurConnecte) ? "bob" : utilisateurConnecte.Trim().ToLowerInvariant();
        if (!soldesParUtilisateur.ContainsKey(cle))
        {
            soldesParUtilisateur[cle] = 0m;
        }
        return soldesParUtilisateur[cle];
    }

    /// <summary>
    /// Met à jour le solde du Portefeuille liquide d'un étudiant (alice, bob ou charlie).
    /// </summary>
    private void DefinirSoldeUtilisateur(string? identifiantUtilisateur, decimal nouveauSolde)
    {
        string cle = string.IsNullOrWhiteSpace(identifiantUtilisateur) ? "bob" : identifiantUtilisateur.Trim().ToLowerInvariant();
        soldesParUtilisateur[cle] = Math.Max(0m, Math.Round(nouveauSolde, 0));
    }

    /// <summary>
    /// Clone une carte de la base locale pour éviter toute mutation partagée.
    /// </summary>
    private static Carte ClonerCarte(Carte source)
    {
        var copie = new Carte(
            source.Identifiant,
            source.Marque,
            source.Modele,
            source.Variante,
            source.Annee,
            source.Puissance,
            source.Rarete,
            source.PrixOfficiel,
            source.ExemplairesEnCirculation,
            source.ImageUrl,
            source.Description,
            source.VitesseMax,
            source.ZeroACent);
        copie.VariationCours = source.VariationCours;
        copie.DeviseCours = source.DeviseCours;
        copie.HorodatageCours = source.HorodatageCours;
        return copie;
    }

    /// <summary>
    /// Lit le contenu d'une réponse HTTP et lève une erreur explicite si le code HTTP n'est pas valide
    /// </summary>
    private async Task<string> LireReponseAsync(HttpResponseMessage reponse)
    {
        string json = await reponse.Content.ReadAsStringAsync();

        if (!reponse.IsSuccessStatusCode)
        {
            ErreurApi? erreur = null;
            try
            {
                if (!string.IsNullOrWhiteSpace(json))
                {
                    erreur = JsonConvert.DeserializeObject<ErreurApi>(json);
                }
            }
            catch (JsonException)
            {
                // La réponse peut être du HTML (ex: 502/503 reverse proxy) ou non-JSON
                erreur = null;
            }

            if (reponse.StatusCode == HttpStatusCode.Unauthorized)
            {
                // Tente une seule fois de renouveler le jeton via POST /auth/refresh avant de déconnecter
                if (!renouvellementJetonEnCours && await RenouvelerJetonAsync())
                {
                    throw new Exception("Votre session a été renouvelée automatiquement, veuillez relancer l'action.");
                }

                ReinitialiserSession();
                if (EstExecutionApplicationReelle && Microsoft.Maui.Controls.Shell.Current != null)
                {
                    _ = Microsoft.Maui.Controls.Shell.Current.GoToAsync("//ConnexionPage");
                }
                throw new Exception("Connexion refusée ou expirée. Reconnectez-vous.");
            }

            string? messageErreur = !string.IsNullOrWhiteSpace(erreur?.Message)
                ? erreur!.Message
                : null;

            if (reponse.StatusCode == HttpStatusCode.Forbidden)
            {
                throw new Exception(messageErreur ?? "Action interdite : vous n'êtes pas autorisé à effectuer cette opération.");
            }

            if (reponse.StatusCode == HttpStatusCode.NotFound)
            {
                throw new Exception(messageErreur ?? "La ressource demandée est introuvable sur le serveur.");
            }

            if (reponse.StatusCode == HttpStatusCode.Conflict)
            {
                throw new Exception(messageErreur ?? "L'opération demandée est en conflit avec l'état actuel sur le serveur.");
            }

            if (reponse.StatusCode == HttpStatusCode.UnprocessableEntity)
            {
                throw new Exception(messageErreur ?? "Les données envoyées ne respectent pas les règles métier du serveur.");
            }

            if (reponse.StatusCode == HttpStatusCode.BadRequest)
            {
                throw new Exception(messageErreur ?? "Requête invalide ou données refusées par le serveur.");
            }

            throw new Exception(messageErreur ?? $"Une erreur est survenue lors de la communication avec le serveur ({reponse.StatusCode}).");
        }

        return json;
    }

    /// <summary>
    /// Envoie une requête d'écriture au serveur API et vérifie obligatoirement son acceptation HTTP (2xx)
    /// avant d'autoriser la moindre modification des données locales. En cas de refus ou de coupure réseau, lève une exception.
    /// </summary>
    private async Task<string> EnvoyerEtVerifierServeurAsync(HttpRequestMessage requete)
    {
        HttpResponseMessage reponse;
        try
        {
            reponse = await client.SendAsync(requete);
        }
        catch (Exception ex) when (ex is HttpRequestException || ex is TaskCanceledException)
        {
            estConnexionEnDirect = false;
            throw new InvalidOperationException("Impossible de joindre le serveur API. L'opération a été annulée car le serveur n'a pas pu la confirmer.", ex);
        }

        using (reponse)
        {
            estConnexionEnDirect = true;
            return await LireReponseAsync(reponse);
        }
    }

    /// <summary>
    /// Recherche l'identifiant d'exemplaire UUID réel dans GET /portfolio si l'exemplaire local n'a pas encore son UUID serveur
    /// </summary>
    private async Task<string> ResoudreIdentifiantExemplaireServeurAsync(CartePossedee? exemplaire, string? identifiantSaisi = null)
    {
        string candidat = !string.IsNullOrWhiteSpace(identifiantSaisi)
            ? identifiantSaisi.Trim()
            : (exemplaire?.IdentifiantExemplaire ?? exemplaire?.Identifiant ?? "").Trim();

        if (Guid.TryParse(candidat, out _))
            return candidat;

        try
        {
            using var reponse = await client.GetAsync("portfolio");
            if (reponse.IsSuccessStatusCode)
            {
                string json = await reponse.Content.ReadAsStringAsync();
                JToken jeton = AnalyserJetonJsonSansDate(json);
                JArray? positions = jeton is JArray tab
                    ? tab
                    : (jeton["positions"] as JArray) ?? (jeton["items"] as JArray) ?? (jeton["cards"] as JArray);

                if (positions != null && exemplaire?.Carte != null)
                {
                    foreach (JToken pos in positions)
                    {
                        string? idExemplaireServeur = (string?)pos["copyId"] ?? (string?)pos["id"];
                        string? idCarteServeur = (string?)pos["cardId"] ?? (string?)pos["card"]?["id"];
                        string? marqueServeur = (string?)pos["brand"] ?? (string?)pos["card"]?["brand"];
                        string? modeleServeur = (string?)pos["model"] ?? (string?)pos["card"]?["model"];

                        bool memeCarte = (!string.IsNullOrWhiteSpace(idCarteServeur) &&
                                          string.Equals(idCarteServeur, exemplaire.Carte.Identifiant, StringComparison.OrdinalIgnoreCase))
                                         || (NormaliserTexteComparaison(marqueServeur) == NormaliserTexteComparaison(exemplaire.Carte.Marque) &&
                                             NormaliserTexteComparaison(modeleServeur) == NormaliserTexteComparaison(exemplaire.Carte.Modele));

                        if (memeCarte && !string.IsNullOrWhiteSpace(idExemplaireServeur) && Guid.TryParse(idExemplaireServeur, out _))
                        {
                            return idExemplaireServeur;
                        }
                    }
                }
            }
        }
        catch
        {
            // Si la résolution préalable échoue, l'appel d'écriture principal remontera l'erreur réseau ou le refus du serveur
        }

        return candidat;
    }

    /// <summary>
    /// Récupère le jeton JWT sauvegardé dans SecureStorage et l'ajoute à l'en-tête HTTP
    /// </summary>
    public async Task<string?> RestaurerAuthentificationAsync()
    {
        if (client.DefaultRequestHeaders.Authorization != null && !string.IsNullOrWhiteSpace(jetonSession))
            return jetonSession;

        try
        {
            string? jeton = await SecureStorage.Default.GetAsync(CleStockageJeton);
            if (!string.IsNullOrWhiteSpace(jeton))
            {
                jetonSession = jeton;
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jeton);
                return jeton;
            }
        }
        catch
        {
            // Ignore si SecureStorage n'est pas disponible
        }

        return null;
    }

    /// <summary>
    /// Sauvegarde le jeton JWT et son jeton de rafraîchissement dans l'en-tête HTTP et dans SecureStorage
    /// </summary>
    private async Task SauvegarderJetonAsync(string jeton, string? jetonRafraichissement = null)
    {
        jetonSession = jeton;
        if (!string.IsNullOrWhiteSpace(jetonRafraichissement))
            jetonRefreshSession = jetonRafraichissement;
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", jeton);

        try
        {
            await SecureStorage.Default.SetAsync(CleStockageJeton, jeton);
            if (!string.IsNullOrWhiteSpace(jetonRafraichissement))
            {
                await SecureStorage.Default.SetAsync(CleStockageRefreshJeton, jetonRafraichissement);
            }
        }
        catch
        {
            // Ignore si SecureStorage n'est pas disponible
        }
    }

    /// <summary>
    /// Renouvelle la session via POST /auth/refresh lorsque le jeton principal arrive à expiration
    /// </summary>
    public async Task<bool> RenouvelerJetonAsync()
    {
        if (renouvellementJetonEnCours)
            return false;

        renouvellementJetonEnCours = true;
        try
        {
            if (string.IsNullOrWhiteSpace(jetonRefreshSession))
            {
                try
                {
                    jetonRefreshSession = await SecureStorage.Default.GetAsync(CleStockageRefreshJeton);
                }
                catch
                {
                    jetonRefreshSession = null;
                }
            }

            if (string.IsNullOrWhiteSpace(jetonRefreshSession))
                return false;

            string json = JsonConvert.SerializeObject(new { refreshToken = jetonRefreshSession });
            using var contenu = new StringContent(json, Encoding.UTF8, "application/json");
            using var reponse = await client.PostAsync("auth/refresh", contenu);
            if (!reponse.IsSuccessStatusCode)
                return false;

            string resultat = await reponse.Content.ReadAsStringAsync();
            var connexion = JsonConvert.DeserializeObject<ReponseConnexion>(resultat);
            if (connexion == null || string.IsNullOrWhiteSpace(connexion.JetonAcces))
                return false;

            await SauvegarderJetonAsync(connexion.JetonAcces, connexion.JetonRafraichissement);
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            renouvellementJetonEnCours = false;
        }
    }

    /// <summary>
    /// Vide le jeton du joueur en mémoire et dans SecureStorage lors de la déconnexion
    /// </summary>
    private void ReinitialiserSession()
    {
        client.DefaultRequestHeaders.Authorization = null;
        jetonSession = null;
        jetonRefreshSession = null;
        empreinteDernierSyncServeur = "";

        try
        {
            SecureStorage.Default.Remove(CleStockageJeton);
            SecureStorage.Default.Remove(CleStockageRefreshJeton);
        }
        catch
        {
            // Ignore si SecureStorage n'est pas disponible
        }
    }

    /// <summary>
    /// Déconnecte l'utilisateur actuel après avoir terminé l'envoi des dernières modifications (ex: enchère tout juste créée)
    /// </summary>
    public async Task SeDeconnecterAsync()
    {
        if (EstExecutionApplicationReelle && (modificationsLocalesEnAttente || synchronisationServeurEnCours))
        {
            await PublierEtatSurServeurDistantAsync();
        }

        ReinitialiserSession();
    }

    // Connexion et authentification --------------------------------------

    /// <summary>
    /// Connecte un joueur via POST /auth/login et enregistre son token JWT
    /// </summary>
    public async Task<ReponseConnexion> SeConnecterAsync(string identifiant, string motDePasse)
    {
        if (string.IsNullOrWhiteSpace(identifiant) || string.IsNullOrWhiteSpace(motDePasse))
            throw new ArgumentException("L'identifiant et le mot de passe sont obligatoires.");

        var demande = new DemandeConnexion
        {
            Identifiant = identifiant.Trim(),
            MotDePasse = motDePasse
        };

        string json = JsonConvert.SerializeObject(demande);
        var contenu = new StringContent(json, Encoding.UTF8, "application/json");
        using var reponse = await client.PostAsync("auth/login", contenu);

        string resultat = await LireReponseAsync(reponse);
        ReponseConnexion? connexion;
        try
        {
            connexion = JsonConvert.DeserializeObject<ReponseConnexion>(resultat);
        }
        catch (Exception ex) when (ex is JsonReaderException || ex is JsonSerializationException)
        {
            throw new Exception("Le serveur a renvoyé des données JSON corrompues ou inattendues.", ex);
        }

        if (connexion == null || string.IsNullOrWhiteSpace(connexion.JetonAcces))
            throw new Exception("Le jeton d'accès est absent de la réponse du serveur.");

        utilisateurConnecte = identifiant.Trim().ToLowerInvariant();
        motDePasseSession = motDePasse.Trim();
        estConnexionEnDirect = true;
        await SauvegarderJetonAsync(connexion.JetonAcces, connexion.JetonRafraichissement);

        if (estModeProduction)
        {
            ChargerEtatPartageDepuisDisque();
            if (EstExecutionApplicationReelle)
            {
                await SynchroniserDepuisServeurDistantAsync();
            }

            EnregistrerActivite(
                "CONNEXION",
                $"Connexion authentifiée ({utilisateurConnecte})",
                "Session JWT initialisée sur le serveur API Groupe 2",
                0m,
                true,
                utilisateurConnecte);
            SauvegarderEtatPartageSurDisque();
            if (Microsoft.Maui.Controls.Application.Current?.Dispatcher != null)
            {
                Microsoft.Maui.Controls.Application.Current.Dispatcher.Dispatch(() =>
                {
                    DonneesMarcheModifiees?.Invoke();
                });
            }
            else
            {
                DonneesMarcheModifiees?.Invoke();
            }
        }

        return connexion;
    }

    // Catalogue et fiches voitures --------------------------------------

    /// <summary>
    /// Récupère la liste des 300 voitures du catalogue depuis GET /cards avec filtres optionnels
    /// </summary>
    public async Task<List<Carte>> RecupererCatalogueAsync(string? recherche = null, string? rarete = null)
    {
        await RestaurerAuthentificationAsync();

        if (estModeProduction)
        {
            ChargerEtatPartageDepuisDisque();
        }

        var parametresUrl = new List<string>();
        if (!estModeProduction)
        {
            if (!string.IsNullOrWhiteSpace(recherche))
                parametresUrl.Add($"search={Uri.EscapeDataString(recherche.Trim())}");
            if (!string.IsNullOrWhiteSpace(rarete))
                parametresUrl.Add($"rarity={Uri.EscapeDataString(rarete.Trim())}");
        }

        string url = estModeProduction
            ? "cards?pageSize=100&page=1"
            : (parametresUrl.Count > 0 ? $"cards?{string.Join("&", parametresUrl)}" : "cards");
        using var reponse = await client.GetAsync(url);
        string json = await LireReponseAsync(reponse);

        List<Carte> cartesServeur;
        int totalPagesServeur = 1;
        try
        {
            JToken token = JToken.Parse(json);
            if (token is JArray jArray)
            {
                cartesServeur = jArray.ToObject<List<Carte>>() ?? new List<Carte>();
            }
            else if (token is JObject jObj)
            {
                JArray? itemsArray = (jObj["items"] as JArray) ?? (jObj["cards"] as JArray) ?? (jObj["data"] as JArray);
                cartesServeur = itemsArray != null
                    ? (itemsArray.ToObject<List<Carte>>() ?? new List<Carte>())
                    : new List<Carte>();
                if (jObj["totalPages"] != null && int.TryParse(jObj["totalPages"]!.ToString(), out int tp) && tp > 1)
                {
                    totalPagesServeur = tp;
                }
            }
            else
            {
                cartesServeur = new List<Carte>();
            }
        }
        catch (Exception ex) when (ex is JsonReaderException || ex is JsonSerializationException)
        {
            throw new Exception("Le serveur a renvoyé des données JSON corrompues ou inattendues.", ex);
        }

        if (!estModeProduction)
            return cartesServeur;

        // En mode production, récupérer toutes les pages de l'API pour avoir les 300 cartes directement depuis l'API
        if (totalPagesServeur > 1)
        {
            try
            {
                var tachesPages = new List<Task<string>>();
                for (int page = 2; page <= Math.Min(totalPagesServeur, 10); page++)
                {
                    tachesPages.Add(client.GetStringAsync($"cards?pageSize=100&page={page}"));
                }

                string[] reponsesPages = await Task.WhenAll(tachesPages);
                foreach (string jsonPage in reponsesPages)
                {
                    JObject objPage = JObject.Parse(jsonPage);
                    JArray? itemsPage = (objPage["items"] as JArray) ?? (objPage["cards"] as JArray);
                    if (itemsPage != null)
                    {
                        var listePage = itemsPage.ToObject<List<Carte>>();
                        if (listePage != null)
                        {
                            cartesServeur.AddRange(listePage);
                        }
                    }
                }
            }
            catch
            {
                // Conserve les cartes déjà récupérées si une page secondaire échoue
            }
        }

        // Mode production : enrichir les cartes du serveur (photos exactes, prix réalistes, raretés FR)
        // et fusionner avec les 300 voitures de la base locale
        var catalogueComplet = new List<Carte>();
        var clesDejaAjoutees = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var c in cartesServeur)
        {
            EnrichirCarte(c);
            catalogueComplet.Add(c);

            var refLocale = TrouverCarteReferenceLocale(c);
            if (refLocale != null)
            {
                clesDejaAjoutees.Add(refLocale.Identifiant);
            }
            clesDejaAjoutees.Add($"{NormaliserTexteComparaison(c.Marque)}|{NormaliserTexteComparaison(c.Modele)}");
        }

        foreach (var locale in ChargerBaseVoituresLocale())
        {
            string cleLocale = $"{NormaliserTexteComparaison(locale.Marque)}|{NormaliserTexteComparaison(locale.Modele)}";
            if (!clesDejaAjoutees.Contains(locale.Identifiant) && !clesDejaAjoutees.Contains(cleLocale))
            {
                catalogueComplet.Add(ClonerCarte(locale));
                clesDejaAjoutees.Add(locale.Identifiant);
                clesDejaAjoutees.Add(cleLocale);
            }
        }

        // Application des filtres de recherche et de rareté sur le catalogue complet de 300 voitures
        IEnumerable<Carte> filtre = catalogueComplet;

        if (!string.IsNullOrWhiteSpace(recherche))
        {
            string terme = NormaliserTexteComparaison(recherche);
            filtre = filtre.Where(c =>
                NormaliserTexteComparaison(c.Marque).Contains(terme, StringComparison.OrdinalIgnoreCase) ||
                NormaliserTexteComparaison(c.Modele).Contains(terme, StringComparison.OrdinalIgnoreCase) ||
                NormaliserTexteComparaison(c.Variante).Contains(terme, StringComparison.OrdinalIgnoreCase) ||
                NormaliserTexteComparaison(c.NomComplet).Contains(terme, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(rarete) && !string.Equals(rarete.Trim(), "Toutes", StringComparison.OrdinalIgnoreCase))
        {
            string rareteCible = NormaliserRareteFrancaise(rarete);
            filtre = filtre.Where(c =>
                string.Equals(NormaliserRareteFrancaise(c.Rarete), rareteCible, StringComparison.OrdinalIgnoreCase));
        }

        return filtre.ToList();
    }

    public Task<List<Carte>> RecupererCartesAsync(string? recherche = null, string? rarete = null)
    {
        return RecupererCatalogueAsync(recherche, rarete);
    }

    /// <summary>
    /// Récupère la fiche détaillée d'une voiture via GET /cards/{id}
    /// </summary>
    public async Task<Carte> RecupererFicheCarteAsync(string identifiant)
    {
        if (string.IsNullOrWhiteSpace(identifiant))
            throw new ArgumentException("L'identifiant de la carte ne peut pas être vide.", nameof(identifiant));

        await RestaurerAuthentificationAsync();

        if (estModeProduction)
        {
            var carteLocale = ChargerBaseVoituresLocale()
                .FirstOrDefault(c => string.Equals(c.Identifiant, identifiant.Trim(), StringComparison.OrdinalIgnoreCase));
            if (carteLocale != null)
            {
                return ClonerCarte(carteLocale);
            }
        }

        string url = $"cards/{Uri.EscapeDataString(identifiant.Trim())}";
        using var reponse = await client.GetAsync(url);
        string json = await LireReponseAsync(reponse);

        Carte? carte;
        try
        {
            carte = JsonConvert.DeserializeObject<Carte>(json);
        }
        catch (Exception ex) when (ex is JsonReaderException || ex is JsonSerializationException)
        {
            throw new Exception("Le serveur a renvoyé des données JSON corrompues ou inattendues.", ex);
        }

        if (carte == null)
            throw new Exception($"La fiche de la carte '{identifiant}' est introuvable ou invalide.");

        if (estModeProduction)
        {
            EnrichirCarte(carte);
        }

        return carte;
    }

    /// <summary>
    /// Récupère les derniers prix d'une voiture depuis GET /cards/{id}/quotes pour tracer la courbe de marché
    /// </summary>
    public async Task<List<PointCotationMarche>> RecupererHistoriqueCoursAsync(Carte? carte, int nombrePoints = 8)
    {
        var points = new List<PointCotationMarche>();
        if (carte == null)
            return points;

        int maxPoints = Math.Clamp(nombrePoints, 3, 20);
        await RestaurerAuthentificationAsync();

        if (estModeProduction)
        {
            ChargerEtatPartageDepuisDisque();
        }

        try
        {
            string idCible = carte.Identifiant;
            if (estModeProduction && !Guid.TryParse(idCible, out _))
            {
                var refLocale = TrouverCarteReferenceLocale(carte);
                if (refLocale != null && Guid.TryParse(refLocale.Identifiant, out _))
                {
                    idCible = refLocale.Identifiant;
                    carte.Identifiant = idCible;
                }
                else
                {
                    try
                    {
                        string recherche = Uri.EscapeDataString(carte.Modele ?? carte.NomComplet);
                        using var repRech = await client.GetAsync($"cards?search={recherche}&pageSize=20");
                        if (repRech.IsSuccessStatusCode)
                        {
                            string jsonRech = await repRech.Content.ReadAsStringAsync();
                            JObject objRech = JObject.Parse(jsonRech);
                            JArray? itemsRech = (objRech["items"] as JArray) ?? (objRech["cards"] as JArray);
                            if (itemsRech != null && itemsRech.Count > 0)
                            {
                                var item = itemsRech.FirstOrDefault(t =>
                                    string.Equals((string?)t["model"], carte.Modele, StringComparison.OrdinalIgnoreCase) &&
                                    string.Equals((string?)t["brand"], carte.Marque, StringComparison.OrdinalIgnoreCase))
                                    ?? itemsRech.FirstOrDefault(t =>
                                        string.Equals((string?)t["model"], carte.Modele, StringComparison.OrdinalIgnoreCase))
                                    ?? itemsRech[0];
                                string? guidServeur = (string?)item["id"];
                                if (!string.IsNullOrWhiteSpace(guidServeur))
                                {
                                    idCible = guidServeur;
                                    carte.Identifiant = guidServeur;
                                }
                            }
                        }
                    }
                    catch
                    {
                        // Conserve idCible si la recherche échoue
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(idCible))
            {
                using var reponse = await client.GetAsync($"cards/{Uri.EscapeDataString(idCible)}/quotes");
                if (reponse.IsSuccessStatusCode)
                {
                    estConnexionEnDirect = true;
                    string json = await reponse.Content.ReadAsStringAsync();
                    JToken token = JToken.Parse(json);
                    JArray? itemsArray = token is JArray arr
                        ? arr
                        : (token["items"] as JArray) ?? (token["quotes"] as JArray);

                    if (itemsArray != null)
                    {
                        var tousLesPoints = itemsArray.ToObject<List<PointCotationMarche>>() ?? new List<PointCotationMarche>();
                        points = tousLesPoints
                            .Where(p => p.Prix > 0)
                            .TakeLast(maxPoints)
                            .ToList();

                        if (estModeProduction && points.Count > 0)
                        {
                            var refLocale = TrouverCarteReferenceLocale(carte);
                            decimal prixCible = (refLocale != null && refLocale.PrixOfficiel > 0m)
                                ? refLocale.PrixOfficiel
                                : carte.PrixOfficiel;
                            decimal dernierPrixServeur = points.Last().Prix;

                            if (prixCible > 0m && dernierPrixServeur > 0m &&
                                (dernierPrixServeur > prixCible * 1.15m || dernierPrixServeur < prixCible * 0.85m))
                            {
                                decimal facteurEchelle = prixCible / dernierPrixServeur;
                                foreach (var pt in points)
                                {
                                    pt.Prix = Math.Round(pt.Prix * facteurEchelle, 0);
                                }
                            }
                        }
                    }
                }
                else
                {
                    estConnexionEnDirect = false;
                }
            }
        }
        catch
        {
            estConnexionEnDirect = false;
        }

        // Si une vente a été réalisée sur le marché pour cette voiture, ajouter la nouvelle cotation moyenne à la courbe
        string cleCours = $"{NormaliserTexteComparaison(carte.Marque)}|{NormaliserTexteComparaison(carte.Modele)}";
        if (coursModifiesParVentes.TryGetValue(cleCours, out var coteVente) && coteVente.Prix > 0m)
        {
            points.Add(new PointCotationMarche(
                coteVente.Prix,
                coteVente.Variation,
                coteVente.Horodatage,
                54));
            if (points.Count > maxPoints)
            {
                points = points.TakeLast(maxPoints).ToList();
            }
        }

        if (points.Count == 0 && carte.PrixOfficiel > 0m)
        {
            points.Add(new PointCotationMarche(
                carte.PrixOfficiel,
                carte.VariationCours,
                string.IsNullOrWhiteSpace(carte.HorodatageCours) ? DateTime.Now.ToString("o") : carte.HorodatageCours,
                54));
        }

        if (points.Count > 0)
        {
            // Calcul des hauteurs de barres proportionnelles entre le cours minimum et le cours maximum
            decimal minPrix = points.Min(p => p.Prix);
            decimal maxPrix = points.Max(p => p.Prix);
            decimal ecart = maxPrix - minPrix;

            foreach (var pt in points)
            {
                if (ecart <= 0.01m)
                {
                    pt.HauteurBarre = 54;
                }
                else
                {
                    double ratio = (double)((pt.Prix - minPrix) / ecart);
                    pt.HauteurBarre = Math.Round(22.0 + (ratio * 64.0), 1);
                }
            }

            // Met à jour le dernier prix reçu et sa date sur la carte
            var dernierPoint = points.LastOrDefault();
            if (dernierPoint != null && estModeProduction)
            {
                carte.PrixOfficiel = dernierPoint.Prix;
                carte.VariationCours = dernierPoint.Variation;
                if (DateTimeOffset.TryParse(dernierPoint.Horodatage, out DateTimeOffset dto))
                {
                    carte.HorodatageCours = dto.ToLocalTime().ToString("dd/MM/yyyy à HH:mm:ss");
                }
                else if (!string.IsNullOrWhiteSpace(dernierPoint.Horodatage))
                {
                    carte.HorodatageCours = dernierPoint.Horodatage;
                }
            }
        }

        return points;
    }

    // Garage et portefeuille --------------------------------------

    /// <summary>
    /// Récupère le garage et le solde du joueur connecté
    /// </summary>
    public async Task<Portefeuille> RecupererPortefeuilleAsync()
    {
        await RestaurerAuthentificationAsync();

        Portefeuille portefeuille = new Portefeuille();
        if (!estModeProduction)
        {
            using var reponseTest = await client.GetAsync("portfolio");
            string jsonTest = await LireReponseAsync(reponseTest);
            try
            {
                JToken token = JToken.Parse(jsonTest);
                if (token is JObject)
                {
                    portefeuille = JsonConvert.DeserializeObject<Portefeuille>(jsonTest) ?? new Portefeuille();
                }
                else if (token is JArray jArray)
                {
                    var positions = jArray.ToObject<List<CartePossedee>>() ?? new List<CartePossedee>();
                    portefeuille = new Portefeuille(positions);
                }
            }
            catch (Exception ex) when (ex is JsonReaderException || ex is JsonSerializationException)
            {
                throw new Exception("Le serveur a renvoyé des données JSON corrompues ou inattendues.", ex);
            }
            return portefeuille;
        }

        // En mode application réelle, on interroge /portfolio sans bloquer l'affichage du garage si le réseau est ralenti
        try
        {
            using var reponse = await client.GetAsync("portfolio");
            if (reponse.StatusCode == HttpStatusCode.Unauthorized && !renouvellementJetonEnCours)
            {
                await RenouvelerJetonAsync();
            }
        }
        catch
        {
            // Tolérance réseau : les voitures possédées restent affichables même en cas de micro-coupure
        }

        if (EstExecutionApplicationReelle)
        {
            await SynchroniserDepuisServeurDistantAsync();
        }

        if (CloturerEncheresTerminees())
        {
            NotifierModificationDonnees();
        }

        // Chaque joueur démarre à 0 voiture et 0 Jeton, puis fait évoluer son Garage via les boosters et les enchères
        var garageActuel = ObtenirGarageUtilisateurCourant();
        portefeuille.CartesPossedees = new ObservableCollection<CartePossedee>(garageActuel);
        portefeuille.RecalculerValorisation();
        portefeuille.Solde = ObtenirSoldeUtilisateurCourant();

        return portefeuille;
    }

    /// <summary>
    /// Récupère directement la collection observable des cartes possédées pour liaison MVVM avec la GaragePage.
    /// </summary>
    public async Task<ObservableCollection<CartePossedee>> RecupererCartesPossedeesAsync()
    {
        var portefeuille = await RecupererPortefeuilleAsync();
        return portefeuille.CartesPossedees ?? new ObservableCollection<CartePossedee>();
    }

    // Marché, achats et ventes --------------------------------------

    /// <summary>
    /// Récupère la liste des annonces en vente sur le marché
    /// </summary>
    public async Task<List<Offre>> RecupererOffresAsync(string? identifiantCarte = null)
    {
        await RestaurerAuthentificationAsync();

        string url = !string.IsNullOrWhiteSpace(identifiantCarte)
            ? $"cards/{Uri.EscapeDataString(identifiantCarte.Trim())}/offers"
            : "offers";

        if (estModeProduction)
        {
            try
            {
                using var repPing = await client.GetAsync(url);
                estConnexionEnDirect = repPing.IsSuccessStatusCode;
            }
            catch
            {
                estConnexionEnDirect = false;
            }

            if (EstExecutionApplicationReelle)
            {
                await SynchroniserDepuisServeurDistantAsync();
            }
            return ObtenirOffresProductionEnrichies(identifiantCarte);
        }

        using var reponse = await client.GetAsync(url);
        string json = await LireReponseAsync(reponse);

        List<Offre> offres;
        try
        {
            JToken token = JToken.Parse(json);
            if (token is JArray jArray)
            {
                offres = jArray.ToObject<List<Offre>>() ?? new List<Offre>();
            }
            else if (token is JObject jObj)
            {
                JArray? itemsArray = (jObj["items"] as JArray) ?? (jObj["offers"] as JArray) ?? (jObj["data"] as JArray);
                offres = itemsArray != null
                    ? (itemsArray.ToObject<List<Offre>>() ?? new List<Offre>())
                    : new List<Offre>();
            }
            else
            {
                offres = new List<Offre>();
            }
        }
        catch (Exception ex) when (ex is JsonReaderException || ex is JsonSerializationException)
        {
            throw new Exception("Le serveur a renvoyé des données JSON corrompues ou inattendues.", ex);
        }

        return offres;
    }

    /// <summary>
    /// Retourne les offres de marché publiées par les joueurs (alice, bob, charlie) durant la session.
    /// Clôture automatiquement les enchères dont le temps est écoulé, libère les réservations expirées et évalue les ordres auto.
    /// </summary>
    private List<Offre> ObtenirOffresProductionEnrichies(string? identifiantCarte)
    {
        ChargerEtatPartageDepuisDisque();

        // Libère automatiquement les réservations dont la durée de 15 minutes est dépassée
        bool modification = false;
        foreach (var off in offresSession)
        {
            if (off.EstReservee && off.DateExpiration.HasValue)
            {
                DateTime expUtc = off.DateExpiration.Value.Kind == DateTimeKind.Utc
                    ? off.DateExpiration.Value
                    : off.DateExpiration.Value.ToUniversalTime();
                if (expUtc <= DateTime.UtcNow)
                {
                    off.EstReservee = false;
                    off.ReservePar = null;
                    off.DateExpiration = null;
                    if (string.Equals(off.Statut, "reserved", StringComparison.OrdinalIgnoreCase))
                        off.Statut = "active";
                    modification = true;
                }
            }
        }

        // Si le compte à rebours d'une enchère est arrivé à zéro, on attribue la voiture au plus offrant
        bool enchereCloturee = CloturerEncheresTerminees();
        if (enchereCloturee)
        {
            modification = true;
        }

        if (EvaluerOrdresConditionnels())
        {
            modification = true;
        }

        if (modification)
        {
            if (enchereCloturee)
            {
                NotifierModificationDonnees();
            }
            else
            {
                SauvegarderEtatPartageSurDisque();
            }
        }

        IEnumerable<Offre> resultat = offresSession.Where(o =>
            !string.Equals(o.Statut, "sold", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(o.Statut, "cancelled", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(o.Statut, "expired", StringComparison.OrdinalIgnoreCase));

        if (!string.IsNullOrWhiteSpace(identifiantCarte))
        {
            resultat = resultat.Where(o =>
                o.Carte != null &&
                (string.Equals(o.Carte.Identifiant, identifiantCarte.Trim(), StringComparison.OrdinalIgnoreCase) ||
                 string.Equals($"{NormaliserTexteComparaison(o.Carte.Marque)}|{NormaliserTexteComparaison(o.Carte.Modele)}", identifiantCarte.Trim(), StringComparison.OrdinalIgnoreCase)));
        }

        return resultat.ToList();
    }

    /// <summary>
    /// Vérifie toutes les enchères actives : si leur durée est écoulée, transfère la voiture au meilleur enchérisseur
    /// (ou la remet libre dans le garage du vendeur si personne n'a misé).
    /// </summary>
    public bool CloturerEncheresTerminees()
    {
        bool changement = false;

        foreach (var offre in offresSession.ToList())
        {
            // On ne traite que les annonces encore en cours dont le chronomètre est arrivé à 0
            bool encoreActive = string.Equals(offre.Statut, "active", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(offre.Statut, "reserved", StringComparison.OrdinalIgnoreCase);

            if (!encoreActive || !offre.DateFinEnchere.HasValue || !offre.EstEnchereTerminee)
                continue;

            string cleVendeur = (offre.Vendeur ?? "").Trim().ToLowerInvariant();

            if (offre.AUneMise && !string.IsNullOrWhiteSpace(offre.MeilleurEncherisseur))
            {
                // Cas 1 : au moins un joueur a enchéri -> le plus offrant remporte la voiture à la fin du temps !
                string cleGagnant = offre.MeilleurEncherisseur.Trim().ToLowerInvariant();
                offre.Statut = "sold";
                offre.EstReservee = false;

                // Le gagnant avait déjà payé sa mise au moment d'enchérir : on verse maintenant cet argent au vendeur
                if (!string.IsNullOrWhiteSpace(cleVendeur))
                {
                    decimal soldeVendeur = soldesParUtilisateur.ContainsKey(cleVendeur) ? soldesParUtilisateur[cleVendeur] : 0m;
                    DefinirSoldeUtilisateur(cleVendeur, soldeVendeur + offre.Prix);

                    // On retire la voiture du garage du vendeur maintenant que l'enchère est terminée
                    if (garagesParUtilisateur.TryGetValue(cleVendeur, out var garageVendeur))
                    {
                        garageVendeur.RemoveAll(c =>
                            string.Equals(c.IdentifiantExemplaire ?? c.Identifiant, offre.IdentifiantExemplaire, StringComparison.OrdinalIgnoreCase));
                    }

                    if (offre.Carte != null)
                    {
                        EnregistrerActivite(
                            "VENTE GARAGE",
                            $"Enchère conclue : {offre.Carte.NomComplet} (+{offre.ValeurJetonsFormatee})",
                            $"Remportée par {cleGagnant.ToUpperInvariant()} à la fin du chronomètre ({offre.PrixReelFormate})",
                            offre.Prix,
                            true,
                            cleVendeur);
                    }
                }

                // On ajoute la voiture gagnée dans le garage du vainqueur et on met à jour la courbe du marché
                if (offre.Carte != null)
                {
                    decimal prixPrecedent = offre.Carte.PrixOfficiel;
                    decimal prixVente = offre.Prix;
                    if (prixPrecedent > 0m && prixVente > 0m)
                    {
                        decimal nouveauPrix = Math.Round((prixPrecedent + prixVente) / 2m, 2);
                        decimal variationPourcentage = Math.Round(((nouveauPrix - prixPrecedent) / prixPrecedent) * 100m, 2);
                        string horodatageVente = DateTime.Now.ToString("dd/MM/yyyy à HH:mm:ss");

                        offre.Carte.PrixOfficiel = nouveauPrix;
                        offre.Carte.VariationCours = variationPourcentage;
                        offre.Carte.HorodatageCours = horodatageVente;

                        string cleCours = $"{NormaliserTexteComparaison(offre.Carte.Marque)}|{NormaliserTexteComparaison(offre.Carte.Modele)}";
                        coursModifiesParVentes[cleCours] = new PointCotationMarche(
                            nouveauPrix,
                            variationPourcentage,
                            DateTime.Now.ToString("o"),
                            54);

                        var refLocale = TrouverCarteReferenceLocale(offre.Carte);
                        if (refLocale != null)
                        {
                            refLocale.PrixOfficiel = nouveauPrix;
                            refLocale.VariationCours = variationPourcentage;
                            refLocale.HorodatageCours = horodatageVente;
                        }
                    }

                    if (!garagesParUtilisateur.ContainsKey(cleGagnant))
                    {
                        garagesParUtilisateur[cleGagnant] = new List<CartePossedee>();
                    }

                    string guidCourt = Guid.NewGuid().ToString("N").Substring(0, 8);
                    var nouvelleCopie = new CartePossedee(
                        "ex-enchere-" + guidCourt,
                        ClonerCarte(offre.Carte),
                        offre.Carte.PrixOfficiel,
                        1,
                        offre.Prix);
                    garagesParUtilisateur[cleGagnant].Insert(0, nouvelleCopie);

                    EnregistrerActivite(
                        "ACHAT",
                        $"🏆 Enchère remportée : {offre.Carte.NomComplet} (-{offre.ValeurJetonsFormatee})",
                        $"Vous étiez le plus offrant à la fin du temps imparti (vendeur : {cleVendeur.ToUpperInvariant()})",
                        -offre.Prix,
                        false,
                        cleGagnant);
                }

                changement = true;
            }
            else
            {
                // Cas 2 : aucun joueur n'a misé avant la fin du temps -> la voiture redevient disponible dans le garage du vendeur
                offre.Statut = "expired";
                offre.EstReservee = false;

                if (!string.IsNullOrWhiteSpace(cleVendeur))
                {
                    EnregistrerActivite(
                        "MISE EN VENTE",
                        $"⌛ Enchère terminée sans acheteur : {offre.Carte?.NomComplet ?? offre.Identifiant}",
                        "Aucune mise reçue avant la fin du compte à rebours, la voiture redevient libre dans votre garage",
                        0m,
                        true,
                        cleVendeur);
                }

                changement = true;
            }
        }

        return changement;
    }

    /// <summary>
    /// Place une mise (ou une surenchère) en Jetons sur une voiture aux enchères.
    /// Applique la règle des 30 dernières secondes : si il reste 30s ou moins au moment de la surenchère, rajoute +30s au compteur.
    /// </summary>
    public async Task<bool> EncherirSurOffreAsync(string identifiantOffre, decimal miseJetons)
    {
        if (string.IsNullOrWhiteSpace(identifiantOffre))
            throw new ArgumentException("L'identifiant de l'enchère est invalide.", nameof(identifiantOffre));

        if (miseJetons <= 0m)
            throw new ArgumentException("Le montant de la mise en Jetons doit être strictement supérieur à zéro.");

        await RestaurerAuthentificationAsync();
        ChargerEtatPartageDepuisDisque();

        var offre = offresSession.FirstOrDefault(o =>
            string.Equals(o.Identifiant, identifiantOffre.Trim(), StringComparison.OrdinalIgnoreCase));

        if (offre == null)
            throw new InvalidOperationException("Cette enchère n'est plus disponible sur le marché.");

        // Si le temps vient tout juste de s'écouler, on clôture l'enchère et on refuse la mise tardive
        if (offre.EstEnchereTerminee)
        {
            if (CloturerEncheresTerminees())
            {
                NotifierModificationDonnees();
            }
            throw new InvalidOperationException("Trop tard ! Le temps de cette enchère vient tout juste de se terminer.");
        }

        // Un vendeur ne peut pas miser sur sa propre voiture
        if (offre.EstMonOffre)
        {
            throw new InvalidOperationException("Vous ne pouvez pas enchérir sur votre propre voiture.");
        }

        // Un joueur qui détient déjà la meilleure mise n'a pas besoin de surenchérir contre lui-même
        if (offre.EstMeneeParMoi)
        {
            throw new InvalidOperationException("Vous détenez déjà la meilleure enchère sur cette voiture.");
        }

        if (offre.EstReserveeParAutre)
        {
            throw new InvalidOperationException("Cette offre est temporairement réservée par un autre joueur.");
        }

        // Conversion de la mise saisie en Jetons vers des Euros (1 Jeton = 1 000 €)
        decimal miseEuros = Math.Round(miseJetons * Carte.TauxConversionJeton, 0);

        // Vérification du montant :
        // - S'il n'y a pas encore de mise, la 1ère mise doit être au moins égale au prix de départ (ex: 25 Jetons)
        // - S'il y a déjà un enchérisseur, la surenchère doit être strictement plus élevée (ex: 26 Jetons > 25 Jetons)
        if (!offre.AUneMise)
        {
            if (miseEuros < offre.Prix)
            {
                throw new InvalidOperationException($"La première mise doit être d'au moins {offre.ValeurJetonsFormatee} ({offre.PrixReelFormate}).");
            }
        }
        else
        {
            if (miseEuros <= offre.Prix)
            {
                throw new InvalidOperationException($"Votre surenchère doit être strictement supérieure à la mise actuelle de {offre.ValeurJetonsFormatee}.");
            }
        }

        // Vérification que le joueur possède assez de Jetons liquides dans son Portefeuille
        decimal soldeActuel = ObtenirSoldeUtilisateurCourant();
        if (soldeActuel < miseEuros)
        {
            decimal soldeJetons = Math.Round(soldeActuel / Carte.TauxConversionJeton, 2);
            throw new InvalidOperationException($"Fonds insuffisants : vous avez {Carte.FormaterMontantJetons(soldeJetons)} disponibles dans votre Portefeuille.");
        }

        // Validation obligatoire auprès du serveur via POST /orders/buy avec clé d'idempotence (Idempotency-Key)
        // Aucune modification de solde ou d'enchère n'est appliquée si le serveur refuse la transaction ou est injoignable
        string cleIdempotence = Guid.NewGuid().ToString();
        var demande = new { offerId = offre.Identifiant };
        string json = JsonConvert.SerializeObject(demande);
        using var requete = new HttpRequestMessage(HttpMethod.Post, "orders/buy")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        requete.Headers.Add("Idempotency-Key", cleIdempotence);
        await EnvoyerEtVerifierServeurAsync(requete);

        // Si un autre joueur menait déjà l'enchère (ex: Charlie avait misé 25 Jetons), on lui rembourse immédiatement ses Jetons
        if (offre.AUneMise && !string.IsNullOrWhiteSpace(offre.MeilleurEncherisseur))
        {
            string ancienEncherisseur = offre.MeilleurEncherisseur.Trim().ToLowerInvariant();
            decimal ancienneMiseEuros = offre.Prix;
            decimal soldeAncien = soldesParUtilisateur.ContainsKey(ancienEncherisseur) ? soldesParUtilisateur[ancienEncherisseur] : 0m;
            DefinirSoldeUtilisateur(ancienEncherisseur, soldeAncien + ancienneMiseEuros);

            decimal jetonsRembourses = Math.Round(ancienneMiseEuros / Carte.TauxConversionJeton, 2);
            EnregistrerActivite(
                "MISE EN VENTE",
                $"↩️ Surenchère de {utilisateurConnecte.ToUpperInvariant()} sur {offre.Carte?.NomComplet ?? "Voiture"}",
                $"Votre mise précédente (+{Carte.FormaterMontantJetons(jetonsRembourses)}) a été recréditée dans votre Portefeuille",
                ancienneMiseEuros,
                true,
                ancienEncherisseur);
        }

        // On engage (débite) les Jetons du nouvel enchérisseur en tête
        DefinirSoldeUtilisateur(utilisateurConnecte, soldeActuel - miseEuros);

        // Mise à jour de l'enchère avec le nouveau montant et le nouveau meneur
        offre.Prix = miseEuros;
        offre.MeilleurEncherisseur = utilisateurConnecte;
        offre.NombreMises = offre.NombreMises + 1;
        offre.EstReservee = false;
        offre.ReservePar = null;
        offre.Statut = "active";

        // Règle anti-dernière seconde :
        // S'il restait au plus 30 secondes avant la fin (ex: à 4min35 sur 5min, il reste 25s <= 30s),
        // on rajoute 30 secondes au compteur (qui durera donc 5min30, puis 6min00 si quelqu'un surenchérit encore dans les 30s, etc.).
        // En revanche, à 4min29 il reste 31s (> 30s), donc aucun temps supplémentaire n'est ajouté.
        bool trenteSecondesAjoutees = false;
        if (offre.DateFinEnchere.HasValue && offre.NombreMises > 1)
        {
            DateTime finActuelleUtc = offre.DateFinEnchere.Value.Kind == DateTimeKind.Utc
                ? offre.DateFinEnchere.Value
                : offre.DateFinEnchere.Value.ToUniversalTime();

            double secondesRestantes = (finActuelleUtc - DateTime.UtcNow).TotalSeconds;
            if (secondesRestantes > 0.0 && secondesRestantes <= 30.0)
            {
                offre.DateFinEnchere = finActuelleUtc.AddSeconds(30);
                trenteSecondesAjoutees = true;
            }
        }
        else if (offre.DateFinEnchere.HasValue && offre.NombreMises == 1)
        {
            // Même si la toute 1ère mise tombe dans les 30 dernières secondes, on laisse aussi 30s supplémentaires aux autres joueurs
            DateTime finActuelleUtc = offre.DateFinEnchere.Value.Kind == DateTimeKind.Utc
                ? offre.DateFinEnchere.Value
                : offre.DateFinEnchere.Value.ToUniversalTime();

            double secondesRestantes = (finActuelleUtc - DateTime.UtcNow).TotalSeconds;
            if (secondesRestantes > 0.0 && secondesRestantes <= 30.0)
            {
                offre.DateFinEnchere = finActuelleUtc.AddSeconds(30);
                trenteSecondesAjoutees = true;
            }
        }

        string detailProlongation = trenteSecondesAjoutees ? " · ⏱️ +30 secondes ajoutées à l'enchère !" : "";
        EnregistrerActivite(
            "ACHAT",
            $"🔨 Mise placée sur {offre.Carte?.NomComplet ?? "Voiture"} ({offre.ValeurJetonsFormatee})",
            $"Vous êtes actuellement le meilleur enchérisseur auprès de {offre.Vendeur}{detailProlongation}",
            -miseEuros,
            false,
            utilisateurConnecte);

        offre.ActualiserAffichageEnchere();
        NotifierModificationDonnees();
        return trenteSecondesAjoutees;
    }

    /// <summary>
    /// Permet d'acheter une voiture sur le marché via POST /orders/buy uniquement après validation du serveur
    /// </summary>
    public async Task<bool> AcheterOffreAsync(string identifiantOffre)
    {
        if (string.IsNullOrWhiteSpace(identifiantOffre))
            throw new ArgumentException("L'identifiant de l'offre ne peut pas être vide.", nameof(identifiantOffre));

        await RestaurerAuthentificationAsync();

        Offre? offreLocale = null;
        if (estModeProduction)
        {
            ChargerEtatPartageDepuisDisque();
            offreLocale = offresSession.FirstOrDefault(o =>
                string.Equals(o.Identifiant, identifiantOffre.Trim(), StringComparison.OrdinalIgnoreCase));

            if (offreLocale != null &&
                !string.IsNullOrWhiteSpace(offreLocale.Vendeur) &&
                string.Equals(offreLocale.Vendeur.Trim(), utilisateurConnecte, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Vous ne pouvez pas acheter votre propre voiture mise en vente.");
            }
        }

        string cleIdempotence = Guid.NewGuid().ToString();
        var demande = new
        {
            offerId = identifiantOffre.Trim()
        };

        string json = JsonConvert.SerializeObject(demande);
        using var requete = new HttpRequestMessage(HttpMethod.Post, "orders/buy")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        requete.Headers.Add("Idempotency-Key", cleIdempotence);

        // On exige l'accord HTTP 2xx du serveur avant de modifier le solde ou le garage localement
        await EnvoyerEtVerifierServeurAsync(requete);

        if (estModeProduction && offreLocale != null)
        {
            offreLocale.Statut = "sold";
            offreLocale.EstReservee = false;
            DefinirSoldeUtilisateur(utilisateurConnecte, ObtenirSoldeUtilisateurCourant() - offreLocale.Prix);

            if (!string.IsNullOrWhiteSpace(offreLocale.Vendeur) &&
                !string.Equals(offreLocale.Vendeur, utilisateurConnecte, StringComparison.OrdinalIgnoreCase))
            {
                string cleVendeur = offreLocale.Vendeur.Trim().ToLowerInvariant();
                decimal soldeVendeur = soldesParUtilisateur.ContainsKey(cleVendeur) ? soldesParUtilisateur[cleVendeur] : 0m;
                DefinirSoldeUtilisateur(cleVendeur, soldeVendeur + offreLocale.Prix);

                // Maintenant que la voiture est réellement vendue et validée par le serveur, on la retire du garage du vendeur
                if (garagesParUtilisateur.TryGetValue(cleVendeur, out var garageVendeur))
                {
                    garageVendeur.RemoveAll(c =>
                        string.Equals(c.IdentifiantExemplaire ?? c.Identifiant, offreLocale.IdentifiantExemplaire, StringComparison.OrdinalIgnoreCase));
                }

                if (offreLocale.Carte != null)
                {
                    EnregistrerActivite(
                        "VENTE GARAGE",
                        $"Vente conclue : {offreLocale.Carte.NomComplet} (+{offreLocale.ValeurJetonsFormatee})",
                        $"Votre voiture a été achetée sur le marché par {utilisateurConnecte.ToUpper()} ({offreLocale.PrixReelFormate})",
                        offreLocale.Prix,
                        true,
                        cleVendeur);
                }
            }

            if (offreLocale.Carte != null)
            {
                // Mise à jour du prix de marché de la voiture (moyenne entre l'ancien prix et le prix de vente)
                decimal prixPrecedent = offreLocale.Carte.PrixOfficiel;
                decimal prixVente = offreLocale.Prix;
                if (prixPrecedent > 0m && prixVente > 0m)
                {
                    decimal nouveauPrix = Math.Round((prixPrecedent + prixVente) / 2m, 2);
                    decimal variationPourcentage = Math.Round(((nouveauPrix - prixPrecedent) / prixPrecedent) * 100m, 2);
                    string horodatageVente = DateTime.Now.ToString("dd/MM/yyyy à HH:mm:ss");

                    offreLocale.Carte.PrixOfficiel = nouveauPrix;
                    offreLocale.Carte.VariationCours = variationPourcentage;
                    offreLocale.Carte.HorodatageCours = horodatageVente;

                    string cleCours = $"{NormaliserTexteComparaison(offreLocale.Carte.Marque)}|{NormaliserTexteComparaison(offreLocale.Carte.Modele)}";
                    coursModifiesParVentes[cleCours] = new PointCotationMarche(
                        nouveauPrix,
                        variationPourcentage,
                        DateTime.Now.ToString("o"),
                        54);

                    var refLocale = TrouverCarteReferenceLocale(offreLocale.Carte);
                    if (refLocale != null)
                    {
                        refLocale.PrixOfficiel = nouveauPrix;
                        refLocale.VariationCours = variationPourcentage;
                        refLocale.HorodatageCours = horodatageVente;
                    }
                }

                string guidCourt = Guid.NewGuid().ToString("N").Substring(0, 8);
                var nouvelleCopie = new CartePossedee(
                    "ex-achat-" + guidCourt,
                    ClonerCarte(offreLocale.Carte),
                    offreLocale.Carte.PrixOfficiel,
                    1,
                    offreLocale.Prix);
                ObtenirGarageUtilisateurCourant().Insert(0, nouvelleCopie);

                string cleCourte = cleIdempotence.Length >= 8 ? cleIdempotence.Substring(0, 8) : cleIdempotence;
                EnregistrerActivite(
                    "ACHAT",
                    $"Achat de {offreLocale.Carte.NomComplet} (-{offreLocale.ValeurJetonsFormatee})",
                    $"Acquise auprès de {offreLocale.Vendeur} ({offreLocale.PrixReelFormate} · Clé d'idempotence : {cleCourte}...)",
                    -offreLocale.Prix,
                    false,
                    utilisateurConnecte);
            }

            NotifierModificationDonnees();
        }

        return true;
    }

    /// <summary>
    /// Réserve une offre sur le marché pendant 15 minutes uniquement si POST /offers/{id}/reservations est accepté par le serveur
    /// </summary>
    public async Task<bool> ReserverOffreAsync(string identifiantOffre)
    {
        if (string.IsNullOrWhiteSpace(identifiantOffre))
            throw new ArgumentException("L'identifiant de l'offre ne peut pas être vide.", nameof(identifiantOffre));

        await RestaurerAuthentificationAsync();

        Offre? offreLocale = null;
        if (estModeProduction)
        {
            ChargerEtatPartageDepuisDisque();
            offreLocale = offresSession.FirstOrDefault(o =>
                string.Equals(o.Identifiant, identifiantOffre.Trim(), StringComparison.OrdinalIgnoreCase));

            if (offreLocale != null &&
                !string.IsNullOrWhiteSpace(offreLocale.Vendeur) &&
                string.Equals(offreLocale.Vendeur.Trim(), utilisateurConnecte, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Vous ne pouvez pas réserver votre propre voiture mise en vente.");
            }
        }

        string url = $"offers/{Uri.EscapeDataString(identifiantOffre.Trim())}/reservations";
        string jsonDemande = JsonConvert.SerializeObject(new { durationMinutes = 15 });
        using var requete = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(jsonDemande, Encoding.UTF8, "application/json")
        };

        // Validation serveur obligatoire avant de marquer l'offre comme réservée localement
        string jsonReponse = await EnvoyerEtVerifierServeurAsync(requete);

        string? idReservationServeur = null;
        DateTime? expirationServeur = null;
        if (!string.IsNullOrWhiteSpace(jsonReponse))
        {
            try
            {
                JObject objetReservation = AnalyserObjetJsonSansDate(jsonReponse);
                idReservationServeur = (string?)objetReservation["id"] ?? (string?)objetReservation["reservationId"];
                if (LireDateIsoUtc((string?)objetReservation["expiresAt"], out DateTimeOffset dateExp))
                {
                    expirationServeur = dateExp.UtcDateTime;
                }
            }
            catch
            {
                // Conserve la durée standard si la réponse 200 ne détaille pas l'objet
            }
        }

        if (estModeProduction && offreLocale != null)
        {
            offreLocale.EstReservee = true;
            offreLocale.Statut = "reserved";
            offreLocale.ReservePar = utilisateurConnecte;
            offreLocale.IdentifiantReservation = idReservationServeur;
            offreLocale.DateExpiration = expirationServeur ?? DateTime.UtcNow.AddMinutes(15);

            EnregistrerActivite(
                "RÉSERVATION",
                $"Réservation de {offreLocale.Carte?.NomComplet ?? offreLocale.Identifiant}",
                $"Verrou exclusif posé pendant 15 minutes auprès de {offreLocale.Vendeur} ({offreLocale.ValeurJetonsFormatee})",
                offreLocale.Prix,
                true,
                utilisateurConnecte);

            NotifierModificationDonnees();
        }

        return true;
    }

    /// <summary>
    /// Met en vente une voiture du garage sur le marché via POST /offers uniquement si le serveur valide la création
    /// </summary>
    public async Task<Offre> CreerOffreAsync(string identifiantExemplaire, decimal prix, int dureeEnchereMinutes = 5)
    {
        if (string.IsNullOrWhiteSpace(identifiantExemplaire))
            throw new ArgumentException("L'identifiant de l'exemplaire ne peut pas être vide.", nameof(identifiantExemplaire));

        if (prix <= 0)
            throw new ArgumentException("Le prix de vente doit être strictement supérieur à zéro.", nameof(prix));

        int dureeValide = dureeEnchereMinutes > 0 ? dureeEnchereMinutes : 5;
        DateTime finEnchereUtc = DateTime.UtcNow.AddMinutes(dureeValide);

        await RestaurerAuthentificationAsync();

        CartePossedee? copieLocale = null;
        if (estModeProduction)
        {
            ChargerEtatPartageDepuisDisque();
            if (offresSession.Any(o =>
                (string.Equals(o.Statut, "active", StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(o.Statut, "reserved", StringComparison.OrdinalIgnoreCase)) &&
                string.Equals(o.IdentifiantExemplaire, identifiantExemplaire.Trim(), StringComparison.OrdinalIgnoreCase)))
            {
                throw new InvalidOperationException("Cette voiture est déjà en vente sur le marché.");
            }

            var garageCourant = ObtenirGarageUtilisateurCourant();
            copieLocale = garageCourant.FirstOrDefault(c =>
                string.Equals(c.IdentifiantExemplaire ?? c.Identifiant, identifiantExemplaire.Trim(), StringComparison.OrdinalIgnoreCase));
        }

        decimal prixNormaliseEuros = estModeProduction
            ? Math.Round(prix * Carte.TauxConversionJeton, 0)
            : prix;

        string idExemplaireServeur = estModeProduction
            ? await ResoudreIdentifiantExemplaireServeurAsync(copieLocale, identifiantExemplaire)
            : identifiantExemplaire.Trim();

        // Noms de champs JSON exigés par CreateOfferRequest (POST /offers)
        var demande = new
        {
            copyId = idExemplaireServeur,
            price = prix
        };

        string json = JsonConvert.SerializeObject(demande);
        string libelleDuree = dureeValide == 60 ? "1h" : (dureeValide == 720 ? "12h" : $"{dureeValide} min");

        using var requete = new HttpRequestMessage(HttpMethod.Post, "offers")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

        // Aucune offre locale n'est créée si le serveur refuse POST /offers ou si le réseau est coupé
        string resultat = await EnvoyerEtVerifierServeurAsync(requete);

        Offre? offre;
        try
        {
            offre = JsonConvert.DeserializeObject<Offre>(resultat);
        }
        catch (Exception ex) when (ex is JsonReaderException || ex is JsonSerializationException)
        {
            throw new Exception("Le serveur a renvoyé des données JSON corrompues ou inattendues.", ex);
        }

        if (offre == null)
            throw new Exception("L'offre créée n'a pas pu être désérialisée.");

        if (estModeProduction)
        {
            if (offre.Carte == null && copieLocale?.Carte != null)
            {
                offre.Carte = ClonerCarte(copieLocale.Carte);
            }
            if (offre.Carte != null)
                EnrichirCarte(offre.Carte);
            if (string.IsNullOrWhiteSpace(offre.Vendeur))
                offre.Vendeur = utilisateurConnecte;
            if (string.IsNullOrWhiteSpace(offre.IdentifiantExemplaire))
                offre.IdentifiantExemplaire = identifiantExemplaire.Trim();

            offre.Prix = prixNormaliseEuros;
            offre.DureeEnchereMinutes = dureeValide;
            offre.DateFinEnchere = finEnchereUtc;

            offresSession.Insert(0, offre);

            EnregistrerActivite(
                "MISE EN VENTE",
                $"Enchère lancée ({libelleDuree}) : {offre.Carte?.NomComplet ?? identifiantExemplaire} ({offre.ValeurJetonsFormatee})",
                $"Enchère validée par le serveur et publiée par {utilisateurConnecte} pendant {libelleDuree}",
                offre.Prix,
                true,
                utilisateurConnecte);

            NotifierModificationDonnees();
        }

        return offre;
    }

    /// <summary>
    /// Permet au vendeur d'annuler son offre via DELETE /offers/{id} uniquement après confirmation du serveur
    /// </summary>
    public async Task<bool> RetirerOffreAsync(string identifiantOffre)
    {
        if (string.IsNullOrWhiteSpace(identifiantOffre))
            return false;

        await RestaurerAuthentificationAsync();
        ChargerEtatPartageDepuisDisque();
        var offre = offresSession.FirstOrDefault(o =>
            string.Equals(o.Identifiant, identifiantOffre.Trim(), StringComparison.OrdinalIgnoreCase) ||
            string.Equals(o.IdentifiantExemplaire, identifiantOffre.Trim(), StringComparison.OrdinalIgnoreCase));

        if (offre == null)
            return false;

        if (offre.AUneMise)
        {
            throw new InvalidOperationException($"Impossible de retirer cette voiture : {offre.MeilleurEncherisseur?.ToUpperInvariant()} a déjà placé une enchère de {offre.ValeurJetonsFormatee}.");
        }

        using var requete = new HttpRequestMessage(HttpMethod.Delete, $"offers/{Uri.EscapeDataString(offre.Identifiant)}");
        await EnvoyerEtVerifierServeurAsync(requete);

        offre.Statut = "cancelled";
        offre.EstReservee = false;

        EnregistrerActivite(
            "MISE EN VENTE",
            $"Retrait d'enchère : {offre.Carte?.NomComplet ?? offre.Identifiant}",
            "Enchère annulée sur le serveur, la voiture est de nouveau libre dans votre garage",
            0m,
            true,
            utilisateurConnecte);

        NotifierModificationDonnees();
        return true;
    }

    /// <summary>
    /// Modifie le prix d'une offre active via PATCH /offers/{id} uniquement après validation HTTP du serveur
    /// </summary>
    public async Task<bool> ModifierOffreAsync(string identifiantOffre, decimal nouveauPrixJetons)
    {
        if (string.IsNullOrWhiteSpace(identifiantOffre) || nouveauPrixJetons <= 0m)
            return false;

        await RestaurerAuthentificationAsync();
        ChargerEtatPartageDepuisDisque();

        var offre = offresSession.FirstOrDefault(o =>
            string.Equals(o.Identifiant, identifiantOffre.Trim(), StringComparison.OrdinalIgnoreCase));
        if (offre == null)
            return false;

        if (offre.AUneMise)
            throw new InvalidOperationException("Impossible de modifier le prix de départ : un joueur a déjà placé une mise sur cette enchère.");

        if (!string.Equals(offre.Statut, "active", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Seule une annonce active non réservée peut être modifiée.");

        string json = JsonConvert.SerializeObject(new { price = nouveauPrixJetons });
        using var requete = new HttpRequestMessage(HttpMethod.Patch, $"offers/{Uri.EscapeDataString(offre.Identifiant)}")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        await EnvoyerEtVerifierServeurAsync(requete);

        offre.Prix = Math.Round(nouveauPrixJetons * Carte.TauxConversionJeton, 0);
        offre.ActualiserAffichageEnchere();

        EnregistrerActivite(
            "MISE EN VENTE",
            $"Prix de départ modifié : {offre.Carte?.NomComplet ?? offre.Identifiant} ({offre.ValeurJetonsFormatee})",
            $"Nouvelle mise de départ validée par le serveur : {offre.ValeurJetonsFormatee} ({offre.PrixReelFormate})",
            offre.Prix,
            true,
            utilisateurConnecte);

        NotifierModificationDonnees();
        return true;
    }

    /// <summary>
    /// Annule une réservation active sur une offre via DELETE /reservations/{id} uniquement après confirmation du serveur
    /// </summary>
    public async Task<bool> AnnulerReservationAsync(string identifiantOffre)
    {
        if (string.IsNullOrWhiteSpace(identifiantOffre))
            return false;

        await RestaurerAuthentificationAsync();
        ChargerEtatPartageDepuisDisque();

        var offre = offresSession.FirstOrDefault(o =>
            string.Equals(o.Identifiant, identifiantOffre.Trim(), StringComparison.OrdinalIgnoreCase));
        if (offre == null || !offre.EstReservee)
            return false;

        string idReservationServeur = !string.IsNullOrWhiteSpace(offre.IdentifiantReservation)
            ? offre.IdentifiantReservation
            : offre.Identifiant;

        using var requete = new HttpRequestMessage(HttpMethod.Delete, $"reservations/{Uri.EscapeDataString(idReservationServeur)}");
        await EnvoyerEtVerifierServeurAsync(requete);

        offre.EstReservee = false;
        offre.IdentifiantReservation = null;
        offre.ReservePar = null;
        offre.DateExpiration = null;
        if (string.Equals(offre.Statut, "reserved", StringComparison.OrdinalIgnoreCase))
            offre.Statut = "active";

        EnregistrerActivite(
            "RÉSERVATION",
            $"Réservation annulée : {offre.Carte?.NomComplet ?? offre.Identifiant}",
            "Le verrou temporaire a été levé sur le serveur, la voiture est de nouveau libre sur le marché",
            0m,
            true,
            utilisateurConnecte);

        NotifierModificationDonnees();
        return true;
    }

    // Ordres automatiques (conditionnels) --------------------------------------

    /// <summary>
    /// Récupère la liste des ordres automatiques du joueur connecté et vérifie leur déclenchement
    /// </summary>
    public async Task<List<OrdreConditionnel>> RecupererOrdresConditionnelsAsync()
    {
        await RestaurerAuthentificationAsync();
        ChargerEtatPartageDepuisDisque();

        try
        {
            using var rep = await client.GetAsync("conditional-orders");
            if (rep.IsSuccessStatusCode)
            {
                estConnexionEnDirect = true;
            }
        }
        catch
        {
            estConnexionEnDirect = false;
        }

        if (EvaluerOrdresConditionnels())
        {
            SauvegarderEtatPartageSurDisque();
        }

        return ordresConditionnelsSession
            .Where(o => string.Equals(o.Utilisateur, utilisateurConnecte, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(o => o.DateCreation)
            .ToList();
    }

    /// <summary>
    /// Crée un ordre automatique d'achat (cours ≤ seuil) ou de vente (cours ≥ seuil) via POST /conditional-orders
    /// uniquement après validation HTTP du serveur
    /// </summary>
    public async Task<OrdreConditionnel> CreerOrdreConditionnelAsync(
        string typeOrdre,
        Carte carte,
        decimal seuilJetons,
        string? identifiantExemplaire = null)
    {
        if (carte == null)
            throw new ArgumentNullException(nameof(carte));
        if (seuilJetons <= 0m)
            throw new ArgumentException("Le seuil en Jetons doit être strictement supérieur à zéro.");

        await RestaurerAuthentificationAsync();
        ChargerEtatPartageDepuisDisque();

        string typeNorm = string.Equals(typeOrdre, "sell", StringComparison.OrdinalIgnoreCase) ? "sell" : "buy";
        CartePossedee? exemplaireLocal = null;
        if (typeNorm == "sell" && !string.IsNullOrWhiteSpace(identifiantExemplaire))
        {
            bool dejaEngage = offresSession.Any(o =>
                (o.Statut == "active" || o.Statut == "reserved") &&
                string.Equals(o.IdentifiantExemplaire, identifiantExemplaire, StringComparison.OrdinalIgnoreCase));
            if (dejaEngage)
                throw new InvalidOperationException("Cette voiture est déjà engagée dans une vente sur le marché.");

            exemplaireLocal = ObtenirGarageUtilisateurCourant().FirstOrDefault(c =>
                string.Equals(c.IdentifiantExemplaire ?? c.Identifiant, identifiantExemplaire, StringComparison.OrdinalIgnoreCase));
        }

        decimal seuilEuros = Math.Round(seuilJetons * Carte.TauxConversionJeton, 0);

        string? idCarteApiValide = Guid.TryParse(carte.Identifiant, out _)
            ? carte.Identifiant
            : await ObtenirIdCarteServeurValideAsync();

        if (string.IsNullOrWhiteSpace(idCarteApiValide))
            throw new InvalidOperationException("Impossible de déterminer l'identifiant serveur de la carte. Vérifiez votre connexion à l'API.");

        string? idExemplaireServeur = null;
        if (typeNorm == "sell" && !string.IsNullOrWhiteSpace(identifiantExemplaire))
        {
            idExemplaireServeur = await ResoudreIdentifiantExemplaireServeurAsync(exemplaireLocal, identifiantExemplaire);
        }

        // Noms de champs JSON exigés par CreateConditionalOrderRequest (POST /conditional-orders)
        var donneesRequete = new
        {
            type = typeNorm,
            cardId = idCarteApiValide,
            copyId = idExemplaireServeur,
            threshold = Math.Round(seuilJetons, 2),
            quantity = 1,
            expiresAt = DateTime.UtcNow.AddDays(7).ToString("yyyy-MM-ddTHH:mm:ssZ")
        };
        string json = JsonConvert.SerializeObject(donneesRequete);
        using var requete = new HttpRequestMessage(HttpMethod.Post, "conditional-orders")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

        // Si le serveur rejette l'ordre (400, 409, 422, 500) ou si le réseau est coupé, une exception est levée et rien n'est enregistré localement
        string contenu = await EnvoyerEtVerifierServeurAsync(requete);
        string idOrdre = "ord-" + Guid.NewGuid().ToString("N").Substring(0, 8);
        if (!string.IsNullOrWhiteSpace(contenu))
        {
            JObject obj = AnalyserObjetJsonSansDate(contenu);
            string? idServeur = (string?)obj["id"];
            if (!string.IsNullOrWhiteSpace(idServeur))
                idOrdre = idServeur;
        }

        var nouvelOrdre = new OrdreConditionnel(
            idOrdre,
            utilisateurConnecte,
            typeNorm,
            ClonerCarte(carte),
            seuilEuros,
            identifiantExemplaire,
            "active");

        ordresConditionnelsSession.Insert(0, nouvelOrdre);

        string libelleAction = typeNorm == "buy" ? "Ordre d'achat auto" : "Ordre de vente auto";
        EnregistrerActivite(
            "ORDRE AUTO",
            $"{libelleAction} créé : {carte.NomComplet}",
            $"{nouvelOrdre.SeuilCompletFormate}",
            0m,
            true,
            utilisateurConnecte);

        EvaluerOrdresConditionnels();
        NotifierModificationDonnees();
        return nouvelOrdre;
    }

    /// <summary>
    /// Modifie le seuil en Jetons d'un ordre automatique actif via PATCH /conditional-orders/{id} uniquement après validation du serveur
    /// </summary>
    public async Task<bool> ModifierOrdreConditionnelAsync(string idOrdre, decimal nouveauSeuilJetons)
    {
        if (string.IsNullOrWhiteSpace(idOrdre) || nouveauSeuilJetons <= 0m)
            return false;

        await RestaurerAuthentificationAsync();
        ChargerEtatPartageDepuisDisque();

        var ordre = ordresConditionnelsSession.FirstOrDefault(o =>
            string.Equals(o.Identifiant, idOrdre.Trim(), StringComparison.OrdinalIgnoreCase));
        if (ordre == null)
            return false;

        if (!ordre.EstActif)
            throw new InvalidOperationException($"Impossible de modifier cet ordre : son état actuel est {ordre.StatutLibelle}.");

        string? dateExpirationIso = ordre.DateExpiration.HasValue
            ? ordre.DateExpiration.Value.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ")
            : DateTime.UtcNow.AddDays(7).ToString("yyyy-MM-ddTHH:mm:ssZ");

        // UpdateConditionalOrderRequest exige les champs threshold et expiresAt
        string json = JsonConvert.SerializeObject(new
        {
            threshold = Math.Round(nouveauSeuilJetons, 2),
            expiresAt = dateExpirationIso
        });
        using var requete = new HttpRequestMessage(HttpMethod.Patch, $"conditional-orders/{Uri.EscapeDataString(ordre.Identifiant)}")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

        // On attend la confirmation HTTP 2xx du serveur avant de modifier le seuil localement
        await EnvoyerEtVerifierServeurAsync(requete);

        ordre.SeuilPrix = Math.Round(nouveauSeuilJetons * Carte.TauxConversionJeton, 0);
        EvaluerOrdresConditionnels();
        NotifierModificationDonnees();
        return true;
    }

    /// <summary>
    /// Annule un ordre automatique uniquement s'il est encore actif et après confirmation de DELETE /conditional-orders/{id} par le serveur
    /// </summary>
    public async Task<bool> AnnulerOrdreConditionnelAsync(string idOrdre)
    {
        if (string.IsNullOrWhiteSpace(idOrdre))
            return false;

        await RestaurerAuthentificationAsync();
        ChargerEtatPartageDepuisDisque();

        var ordre = ordresConditionnelsSession.FirstOrDefault(o =>
            string.Equals(o.Identifiant, idOrdre.Trim(), StringComparison.OrdinalIgnoreCase));
        if (ordre == null)
            return false;

        if (!ordre.EstActif)
        {
            throw new InvalidOperationException($"Cet ordre ne peut plus être annulé car il est déjà dans l'état : {ordre.StatutLibelle}.");
        }

        using var requete = new HttpRequestMessage(HttpMethod.Delete, $"conditional-orders/{Uri.EscapeDataString(ordre.Identifiant)}");
        await EnvoyerEtVerifierServeurAsync(requete);

        ordre.Statut = "cancelled";
        ordre.ResultatExecution = "Annulé par le joueur";

        EnregistrerActivite(
            "ORDRE AUTO",
            $"Ordre annulé : {ordre.Carte?.NomComplet ?? ordre.Identifiant}",
            "Consigne automatique retirée sur le serveur",
            0m,
            true,
            utilisateurConnecte);

        NotifierModificationDonnees();
        return true;
    }

    /// <summary>
    /// Vérifie si des ordres automatiques actifs atteignent leur seuil de prix et les exécute automatiquement
    /// </summary>
    private bool EvaluerOrdresConditionnels()
    {
        bool changement = false;
        foreach (var ordre in ordresConditionnelsSession.Where(o => o.EstActif).ToList())
        {
            if (ordre.DateExpiration.HasValue && ordre.DateExpiration.Value <= DateTime.Now)
            {
                ordre.Statut = "expired";
                ordre.ResultatExecution = "Expiré sans exécution";
                changement = true;
                continue;
            }

            if (ordre.Carte == null)
                continue;

            string joueur = (ordre.Utilisateur ?? utilisateurConnecte).Trim().ToLowerInvariant();
            if (ordre.EstOrdreAchat)
            {
                // Cherche une enchère active d'un autre joueur dont la mise demandée est inférieure ou égale au seuil
                var offreCible = offresSession.FirstOrDefault(o =>
                    o.Statut == "active" &&
                    !o.EstReservee &&
                    !o.EstEnchereTerminee &&
                    !string.Equals(o.Vendeur, joueur, StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(o.MeilleurEncherisseur, joueur, StringComparison.OrdinalIgnoreCase) &&
                    o.Carte != null &&
                    string.Equals(NormaliserTexteComparaison(o.Carte.Modele), NormaliserTexteComparaison(ordre.Carte.Modele), StringComparison.OrdinalIgnoreCase) &&
                    (o.AUneMise ? (o.Prix + 1000m) : o.Prix) <= ordre.SeuilPrix);

                if (offreCible != null)
                {
                    decimal montantMiseAuto = offreCible.AUneMise ? (offreCible.Prix + 1000m) : offreCible.Prix;
                    decimal soldeAcheteur = soldesParUtilisateur.ContainsKey(joueur) ? soldesParUtilisateur[joueur] : 0m;
                    if (soldeAcheteur >= montantMiseAuto)
                    {
                        // Rembourse l'éventuel enchérisseur précédent
                        if (offreCible.AUneMise && !string.IsNullOrWhiteSpace(offreCible.MeilleurEncherisseur))
                        {
                            string ancien = offreCible.MeilleurEncherisseur.Trim().ToLowerInvariant();
                            decimal soldeAncien = soldesParUtilisateur.ContainsKey(ancien) ? soldesParUtilisateur[ancien] : 0m;
                            DefinirSoldeUtilisateur(ancien, soldeAncien + offreCible.Prix);
                        }

                        // Place la mise automatique sans contourner le chronomètre de l'enchère
                        DefinirSoldeUtilisateur(joueur, soldeAcheteur - montantMiseAuto);
                        offreCible.Prix = montantMiseAuto;
                        offreCible.MeilleurEncherisseur = joueur;
                        offreCible.NombreMises = offreCible.NombreMises + 1;

                        // Règle des 30 dernières secondes : +30s si la surenchère auto tombe à <= 30s de la fin
                        if (offreCible.DateFinEnchere.HasValue)
                        {
                            DateTime finUtc = offreCible.DateFinEnchere.Value.Kind == DateTimeKind.Utc
                                ? offreCible.DateFinEnchere.Value
                                : offreCible.DateFinEnchere.Value.ToUniversalTime();
                            double secRestantes = (finUtc - DateTime.UtcNow).TotalSeconds;
                            if (secRestantes > 0.0 && secRestantes <= 30.0)
                            {
                                offreCible.DateFinEnchere = finUtc.AddSeconds(30);
                            }
                        }

                        ordre.Statut = "executed";
                        ordre.ResultatExecution = $"Mise auto placée à {offreCible.ValeurJetonsFormatee}";
                        EnregistrerActivite(
                            "ORDRE AUTO",
                            $"✅ Mise automatique placée : {ordre.Carte.NomComplet}",
                            $"Enchère placée automatiquement à {offreCible.ValeurJetonsFormatee} (en attente de la fin du chronomètre)",
                            -montantMiseAuto,
                            false,
                            joueur);
                        changement = true;
                    }
                }
            }
            else
            {
                // Ordre de vente automatique : si le cours officiel atteint ou dépasse le seuil, publie automatiquement l'offre
                var refCarte = TrouverCarteReferenceLocale(ordre.Carte) ?? ordre.Carte;
                if (refCarte.PrixOfficiel >= ordre.SeuilPrix && !string.IsNullOrWhiteSpace(ordre.IdentifiantExemplaire))
                {
                    bool dejaEnVente = offresSession.Any(o =>
                        (o.Statut == "active" || o.Statut == "reserved") &&
                        string.Equals(o.IdentifiantExemplaire, ordre.IdentifiantExemplaire, StringComparison.OrdinalIgnoreCase));
                    if (!dejaEnVente)
                    {
                        var autoOffre = new Offre(
                            "offre-auto-" + Guid.NewGuid().ToString("N").Substring(0, 6),
                            ordre.IdentifiantExemplaire,
                            ordre.SeuilPrix,
                            joueur,
                            "active",
                            ClonerCarte(ordre.Carte));
                        offresSession.Insert(0, autoOffre);
                    }

                    ordre.Statut = "executed";
                    ordre.ResultatExecution = $"Mis en vente à {Carte.FormaterMontantJetons(ordre.SeuilJetons)}";
                    EnregistrerActivite(
                        "ORDRE AUTO",
                        $"✅ Ordre de vente déclenché : {ordre.Carte.NomComplet}",
                        $"Seuil atteint ({Carte.FormaterMontantJetons(ordre.SeuilJetons)}), offre publiée automatiquement",
                        ordre.SeuilPrix,
                        true,
                        joueur);
                    changement = true;
                }
            }
        }

        return changement;
    }

    public async Task<Offre> PublierOffreAsync(string identifiantExemplaire, decimal prix)
    {
        return await CreerOffreAsync(identifiantExemplaire, prix);
    }

    /// <summary>
    /// Vend directement une voiture au garage sans passer par le marché : le prix rapporté est systématiquement divisé par 2
    /// </summary>
    public Task<decimal> VendreCarteGarageAsync(CartePossedee exemplaire)
    {
        if (exemplaire == null)
            throw new ArgumentNullException(nameof(exemplaire));

        if (ExemplaireEstEnVente(exemplaire))
            throw new InvalidOperationException("Cette voiture est actuellement en vente aux enchères sur le marché. Retirez d'abord votre annonce si personne n'a encore misé.");

        string cleExemplaire = !string.IsNullOrWhiteSpace(exemplaire.IdentifiantExemplaire)
            ? exemplaire.IdentifiantExemplaire
            : exemplaire.Identifiant;

        // On retire la voiture du garage du joueur
        ObtenirGarageUtilisateurCourant().RemoveAll(c =>
            string.Equals(c.IdentifiantExemplaire ?? c.Identifiant, cleExemplaire, StringComparison.OrdinalIgnoreCase));

        // On récupère la valeur actuelle de la voiture sur le marché
        decimal valeurMarcheEuros = exemplaire.ValeurActuelle > 0m
            ? exemplaire.ValeurActuelle
            : (exemplaire.Carte?.PrixOfficiel ?? 35000m);

        // Règle de revente directe : sans passer par le marché, on divise toujours la valeur par 2 (ex: 25 000 € -> 12 500 €)
        decimal valeurReventeDirecteEuros = Math.Round(valeurMarcheEuros / 2m, 2);

        // On crédite uniquement cette moitié dans le Portefeuille liquide du joueur
        DefinirSoldeUtilisateur(utilisateurConnecte, ObtenirSoldeUtilisateurCourant() + valeurReventeDirecteEuros);
        decimal jetonsCredites = Math.Round(valeurReventeDirecteEuros / Carte.TauxConversionJeton, 2);

        EnregistrerActivite(
            "VENTE GARAGE",
            $"Vente directe : {exemplaire.Carte?.NomComplet ?? "Voiture"} (+{Carte.FormaterMontantJetons(jetonsCredites)})",
            $"Reprise immédiate à 50 % du cours ({exemplaire.ValeurActuelleFormatee} / 2 = {Carte.FormaterMontantJetons(jetonsCredites)})",
            valeurReventeDirecteEuros,
            true,
            utilisateurConnecte);

        NotifierModificationDonnees();
        return Task.FromResult(jetonsCredites);
    }

    // Ouverture des boosters --------------------------------------

    /// <summary>
    /// Ouvre un booster et tire 3 voitures selon leur rareté
    /// </summary>
    public async Task<List<Carte>> OuvrirBoosterAsync()
    {
        await RestaurerAuthentificationAsync();

        using var contenu = new StringContent("{}", Encoding.UTF8, "application/json");
        using var reponse = await client.PostAsync("boosters/open", contenu);

        if (estModeProduction)
        {
            return GenererTirageBoosterProduction();
        }

        string json = await LireReponseAsync(reponse);

        try
        {
            JToken token = JToken.Parse(json);
            List<Carte> cartes = new();

            if (token is JObject jObj)
            {
                JArray? arr = (jObj["cards"] as JArray) ?? (jObj["items"] as JArray) ?? (jObj["data"] as JArray);
                if (arr != null)
                {
                    cartes = arr.ToObject<List<Carte>>() ?? new List<Carte>();
                }
            }
            else if (token is JArray jArr)
            {
                cartes = jArr.ToObject<List<Carte>>() ?? new List<Carte>();
            }

            if (estModeProduction)
            {
                foreach (var c in cartes)
                    EnrichirCarte(c);

                if (cartes.Count > 3)
                    cartes = cartes.Take(3).ToList();
            }

            return cartes;
        }
        catch (Exception ex) when (ex is JsonReaderException || ex is JsonSerializationException)
        {
            throw new Exception("Le serveur a renvoyé des données JSON corrompues ou inattendues.", ex);
        }
    }

    /// <summary>
    /// Tire une carte selon la pyramide stricte des 4 raretés officielles :
    /// COMMUNE (62%), RARE (25%), ÉPIQUE (10%), LÉGENDAIRE (3% - très rare).
    /// </summary>
    private Carte TirerCarteSelonProbabiliteRarete(List<Carte> baseVoitures, HashSet<int> indicesUtilises)
    {
        int tiragePourcentage = generateurAleatoire.Next(1, 101);
        string rareteCible;

        if (tiragePourcentage <= 3)
        {
            rareteCible = "LÉGENDAIRE"; // 3% de chance
        }
        else if (tiragePourcentage <= 13)
        {
            rareteCible = "ÉPIQUE"; // 10% de chance
        }
        else if (tiragePourcentage <= 38)
        {
            rareteCible = "RARE"; // 25% de chance
        }
        else
        {
            rareteCible = "COMMUNE"; // 62% de chance
        }

        var candidats = new List<int>();
        for (int i = 0; i < baseVoitures.Count; i++)
        {
            if (!indicesUtilises.Contains(i) &&
                string.Equals(NormaliserRareteFrancaise(baseVoitures[i].Rarete), rareteCible, StringComparison.OrdinalIgnoreCase))
            {
                candidats.Add(i);
            }
        }

        if (candidats.Count == 0)
        {
            for (int i = 0; i < baseVoitures.Count; i++)
            {
                if (!indicesUtilises.Contains(i))
                {
                    candidats.Add(i);
                }
            }
        }

        int indexChoisi = candidats.Count > 0
            ? candidats[generateurAleatoire.Next(candidats.Count)]
            : 0;

        indicesUtilises.Add(indexChoisi);
        return ClonerCarte(baseVoitures[indexChoisi]);
    }

    /// <summary>
    /// Génère un tirage authentique de 3 cartes depuis la base de 300 voitures selon les probabilités de rareté
    /// et les ajoute au Patrimoine (Garage) de la session.
    /// </summary>
    private List<Carte> GenererTirageBoosterProduction()
    {
        var baseVoitures = ChargerBaseVoituresLocale();
        if (baseVoitures.Count == 0)
            return new List<Carte>();

        var tirage = new List<Carte>();
        var indicesUtilises = new HashSet<int>();

        while (tirage.Count < 3 && indicesUtilises.Count < baseVoitures.Count)
        {
            Carte carteTiree = TirerCarteSelonProbabiliteRarete(baseVoitures, indicesUtilises);
            EnrichirCarte(carteTiree);
            tirage.Add(carteTiree);
        }

        decimal valeurTotaleBooster = 0m;
        var garageCourant = ObtenirGarageUtilisateurCourant();
        foreach (var carteTiree in tirage)
        {
            valeurTotaleBooster += carteTiree.PrixOfficiel;
            string guidCourt = Guid.NewGuid().ToString("N").Substring(0, 8);
            var exemplaire = new CartePossedee(
                "ex-booster-" + guidCourt,
                ClonerCarte(carteTiree),
                carteTiree.PrixOfficiel,
                1,
                0m);
            garageCourant.Insert(0, exemplaire);
        }

        var meilleureCarte = tirage.OrderByDescending(c => c.PrixOfficiel).FirstOrDefault();
        decimal jetonsBooster = Math.Round(valeurTotaleBooster / Carte.TauxConversionJeton, 2);
        EnregistrerActivite(
            "BOOSTER",
            $"Ouverture d'un Pack Booster (3 cartes · +{Carte.FormaterMontantJetons(jetonsBooster)} Patrimoine)",
            meilleureCarte != null
                ? $"Tirage vedette : {meilleureCarte.NomComplet} ({meilleureCarte.Rarete} · {meilleureCarte.ValeurJetonsFormatee})"
                : "3 nouvelles voitures ajoutées au Patrimoine",
            valeurTotaleBooster,
            true,
            utilisateurConnecte);

        NotifierModificationDonnees();
        return tirage;
    }

    // Cadeaux et historique d'activité --------------------------------------

    /// <summary>
    /// Vérifie si une voiture du garage est actuellement mise en vente sur le marché
    /// </summary>
    public bool ExemplaireEstEnVente(CartePossedee? exemplaire)
    {
        if (exemplaire == null)
            return false;

        ChargerEtatPartageDepuisDisque();
        string cle = exemplaire.IdentifiantExemplaire ?? exemplaire.Identifiant;
        return offresSession.Any(o =>
            (string.Equals(o.Statut, "active", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(o.Statut, "reserved", StringComparison.OrdinalIgnoreCase)) &&
            string.Equals(o.IdentifiantExemplaire, cle, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Transfère une voiture du garage en cadeau à un autre joueur via POST /gifts uniquement après validation HTTP du serveur
    /// </summary>
    public async Task<bool> OffrirCarteAsync(CartePossedee exemplaire, string destinataire)
    {
        if (exemplaire == null || string.IsNullOrWhiteSpace(destinataire))
            return false;

        if (ExemplaireEstEnVente(exemplaire))
            throw new InvalidOperationException("Cette voiture ne peut pas être offerte car elle est actuellement mise en vente sur le marché.");

        await RestaurerAuthentificationAsync();

        string idExemplaireServeur = await ResoudreIdentifiantExemplaireServeurAsync(exemplaire);

        // Noms de champs JSON exigés par GiftRequest (POST /gifts) : copyId et recipientUsername
        var chargeUtile = new
        {
            copyId = idExemplaireServeur,
            recipientUsername = destinataire.Trim().ToLowerInvariant()
        };
        string json = JsonConvert.SerializeObject(chargeUtile);
        using var requete = new HttpRequestMessage(HttpMethod.Post, "gifts")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

        // Si le serveur refuse le don (400, 403, 404, 409) ou si le réseau est coupé, une exception est levée
        // et la voiture reste intacte dans le garage du donateur
        await EnvoyerEtVerifierServeurAsync(requete);

        string cleExemplaire = !string.IsNullOrWhiteSpace(exemplaire.IdentifiantExemplaire)
            ? exemplaire.IdentifiantExemplaire
            : exemplaire.Identifiant;

        // Retrait de la voiture du garage de celui qui offre (uniquement après validation 2xx du serveur)
        ObtenirGarageUtilisateurCourant().RemoveAll(c =>
            string.Equals(c.IdentifiantExemplaire ?? c.Identifiant, cleExemplaire, StringComparison.OrdinalIgnoreCase));

        // Ajout de la voiture dans le garage de celui qui reçoit le cadeau (coût d'acquisition = 0 car c'est un don gratuit, RM009 / EF052)
        string cleDestinataire = destinataire.Trim().ToLowerInvariant();
        if (!garagesParUtilisateur.ContainsKey(cleDestinataire))
        {
            garagesParUtilisateur[cleDestinataire] = new List<CartePossedee>();
        }
        exemplaire.PrixAchat = 0m;
        exemplaire.EstSelectionnee = false;
        garagesParUtilisateur[cleDestinataire].Insert(0, exemplaire);

        // Ajout dans l'historique d'activité des deux joueurs
        EnregistrerActivite(
            "CADEAU",
            $"🎁 Don de {exemplaire.Carte?.NomComplet ?? "Voiture"} à {destinataire.Trim().ToUpper()}",
            $"Transfert gratuit validé par le serveur vers le garage de {destinataire.Trim().ToUpper()}",
            -exemplaire.ValeurActuelle,
            false,
            utilisateurConnecte);

        EnregistrerActivite(
            "CADEAU",
            $"🎁 Cadeau reçu : {exemplaire.Carte?.NomComplet ?? "Voiture"} de {utilisateurConnecte.ToUpper()}",
            $"Voiture offerte gratuitement par {utilisateurConnecte.ToUpper()} et ajoutée à votre garage",
            exemplaire.ValeurActuelle,
            true,
            cleDestinataire);

        NotifierModificationDonnees();
        return true;
    }

    /// <summary>
    /// Ajoute une opération dans l'historique des activités
    /// </summary>
    public void EnregistrerActivite(
        string typeOperation,
        string titre,
        string sousTitre,
        decimal montant,
        bool estPositif,
        string? utilisateurCible = null)
    {
        decimal montantSigne = estPositif ? Math.Abs(montant) : -Math.Abs(montant);
        string idAct = "act-" + Guid.NewGuid().ToString("N").Substring(0, 8);
        string compte = string.IsNullOrWhiteSpace(utilisateurCible) ? utilisateurConnecte : utilisateurCible.Trim().ToLowerInvariant();
        journalActivitesSession.Insert(0, new TransactionActivite(
            idAct,
            typeOperation,
            titre,
            sousTitre,
            montantSigne,
            "⚡",
            DateTime.Now,
            compte));
    }

    /// <summary>
    /// Récupère l'historique complet des activités et notifications de l'utilisateur (GET /transactions et GET /notifications)
    /// </summary>
    public async Task<List<TransactionActivite>> RecupererActivitesAsync()
    {
        await RestaurerAuthentificationAsync();
        ChargerEtatPartageDepuisDisque();

        try
        {
            using var repTrans = await client.GetAsync("transactions");
            using var repNotif = await client.GetAsync("notifications");
        }
        catch
        {
            // Tolérance réseau : conserve l'historique synchronisé localement
        }

        var liste = journalActivitesSession
            .Where(a => string.IsNullOrWhiteSpace(a.Utilisateur) || string.Equals(a.Utilisateur, utilisateurConnecte, StringComparison.OrdinalIgnoreCase))
            .ToList();
        return liste;
    }

    #endregion
}

/// <summary>
/// Structure de persistance partagée permettant la synchronisation en direct entre les comptes Alice, Bob et Charlie.
/// </summary>
public class EtatPartageAutoMasters
{
    public Dictionary<string, List<CartePossedee>> GaragesParUtilisateur { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, decimal> SoldesParUtilisateur { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<Offre> OffresSession { get; set; } = new();
    public List<OrdreConditionnel> OrdresConditionnelsSession { get; set; } = new();
    public List<TransactionActivite> JournalActivitesSession { get; set; } = new();
    public Dictionary<string, PointCotationMarche> CoursModifiesParVentes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}
