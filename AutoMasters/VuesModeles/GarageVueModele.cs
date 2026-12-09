using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AutoMasters.Modeles;
using AutoMasters.Resources.Strings;
using AutoMasters.Services;
using AutoMasters.Vues;
using Microsoft.Maui.Controls;

namespace AutoMasters.VuesModeles;

/// <summary>
/// ViewModel du Portefeuille / Garage personnel consommant GET /portfolio ainsi que le contrat officiel des Boosters
/// (GET /boosters et POST /boosters/open, sans génération locale et sans appel réseau chaque seconde).
/// </summary>
public partial class GarageVueModele : ObservableObject
{
    #region Attributs

    public const int TaillePage = 14;
    // Service API utilisé pour charger le portefeuille, ouvrir les boosters et effectuer les dons
    private readonly IServiceAPI serviceApi;
    // CancellationTokenSource sert à arrêter proprement la boucle du minuteur local quand on quitte la page
    private CancellationTokenSource? sourceMinuteurBooster;
    private bool ecouteActive;
    private bool rechargementEnAttente;
    private bool synchronisationRechargeEnCours;
    private string dernierCompteAffiche = "";
    private List<CartePossedee> toutesLesCartesPossedees = new List<CartePossedee>();

    // [ObservableProperty] crée la propriété publique observable et [NotifyPropertyChangedFor] rafraîchit les totaux calculés dans la vue
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ValeurTotaleFormatee))]
    [NotifyPropertyChangedFor(nameof(SoldePortefeuilleFormate))]
    [NotifyPropertyChangedFor(nameof(TotalGainPerteFormate))]
    [NotifyPropertyChangedFor(nameof(EstEnGain))]
    private Portefeuille portefeuille = new Portefeuille();

    // État du quota de boosters gratuits synchronisé avec GET /boosters
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(QuotaBoosterFormate))]
    [NotifyPropertyChangedFor(nameof(PeutOuvrirBooster))]
    private StockBooster stockBooster = new StockBooster(0, 3, 0);

    [ObservableProperty]
    private string compteAReboursBooster = "Chargement du stock de boosters...";

    [ObservableProperty]
    private bool stockBoosterCharge;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PeutOuvrirBooster))]
    private bool estOuvertureBoosterEnCours;

    [ObservableProperty]
    private bool estFenetreBoosterOuverte;

    [ObservableProperty]
    private BoosterVueModele? boosterVueModele;

    [ObservableProperty]
    private ObservableCollection<CartePossedee> cartesPossedees = new ObservableCollection<CartePossedee>();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PeutAllerPagePrecedente))]
    [NotifyPropertyChangedFor(nameof(PeutAllerPageSuivante))]
    [NotifyPropertyChangedFor(nameof(LibellePagination))]
    private int pageActuelle = 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PeutAllerPagePrecedente))]
    [NotifyPropertyChangedFor(nameof(PeutAllerPageSuivante))]
    [NotifyPropertyChangedFor(nameof(AfficherPagination))]
    [NotifyPropertyChangedFor(nameof(LibellePagination))]
    private int nombreTotalPages = 1;

    [ObservableProperty]
    private string saisiePage = "1";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TitreCollection))]
    [NotifyPropertyChangedFor(nameof(GarageEstVide))]
    [NotifyPropertyChangedFor(nameof(ADesCartesDansGarage))]
    private int nombreTotalCartes;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EstDisponible))]
    [NotifyPropertyChangedFor(nameof(PeutOuvrirBooster))]
    private bool estOccupe;

    [ObservableProperty]
    private bool estEnActualisation;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AUnMessage))]
    private string message = "";

    #endregion

    #region Constructeurs

    /// <summary>
    /// Constructeur par défaut utilisant ServiceAPI.Instance sans lancement immédiat des requêtes.
    /// Lié à : ServiceAPI, GaragePage.
    /// </summary>
    public GarageVueModele() : this(ServiceAPI.Instance, chargerAuDemarrage: false)
    {
    }

    /// <summary>
    /// Initialise le ViewModel du garage avec le service API injecté (utilisé aussi par les tests unitaires).
    /// Lié à : IServiceAPI, ServiceAPI, GaragePage.
    /// </summary>
    public GarageVueModele(IServiceAPI? serviceApi, bool chargerAuDemarrage = false)
    {
        this.serviceApi = serviceApi ?? ServiceAPI.Instance;
        // Purge immédiate de tout stock, carte ou modale booster dès qu'un compte se déconnecte ou change (isolation Alice / Bob)
        this.serviceApi.SessionReinitialisee += ReinitialiserAffichagePrive;

        if (chargerAuDemarrage)
        {
            _ = ChargerGarageAsync();
        }
    }

    #endregion

    #region Getter/Setter

    public bool EstDisponible => !EstOccupe;

    public bool AUnMessage => !string.IsNullOrWhiteSpace(Message);

    public bool PeutOuvrirBooster =>
        StockBoosterCharge &&
        StockBooster.Disponibles > 0 &&
        !EstOccupe &&
        !EstOuvertureBoosterEnCours &&
        !serviceApi.EstEnPauseLimitation;

    public string QuotaBoosterFormate => $"{StockBooster.Disponibles}/{StockBooster.Maximum} disponibles";

    public string ValeurTotaleFormatee => Portefeuille.ValeurTotaleFormatee;

    public string SoldePortefeuilleFormate => Portefeuille.SoldeFormate;

    public bool EstEnGain => Portefeuille.EstEnGain;

    public string TotalGainPerteFormate => Portefeuille.TotalGainPerteFormate;

    public string TitreCollection => $"MA COLLECTION OFFICIELLE · {NombreTotalCartes} CARTE(S)";

    public bool GarageEstVide => NombreTotalCartes == 0 && !EstOccupe;

    public bool ADesCartesDansGarage => NombreTotalCartes > 0;

    public bool PeutAllerPagePrecedente => PageActuelle > 1;

    public bool PeutAllerPageSuivante => PageActuelle < NombreTotalPages;

    public bool AfficherPagination => NombreTotalPages > 1;

    public string LibellePagination => $"Page {PageActuelle} / {NombreTotalPages}";

    #endregion

    #region Methodes

    // Cycle de vie de l'écran (évite tout appel en arrière-plan et purge l'affichage lors d'un changement de compte) --------------------------------------

    /// <summary>
    /// Active la page du garage lors de son apparition : nettoie les données si l'utilisateur a changé, abonne les événements temps réel, démarre le compte à rebours des boosters et charge le portefeuille.
    /// Liée à : GaragePage, IServiceAPI, ServiceAPI, Portefeuille, StockBooster.
    /// </summary>
    public async Task ActiverPageAsync()
    {
        string compteCourant = serviceApi.UtilisateurConnecte ?? "";
        // StringComparison.OrdinalIgnoreCase vérifie si un autre compte s'est connecté sans tenir compte des majuscules/minuscules
        if (!string.Equals(dernierCompteAffiche, compteCourant, StringComparison.OrdinalIgnoreCase))
        {
            ReinitialiserAffichagePrive();
            dernierCompteAffiche = compteCourant;
        }

        if (!ecouteActive)
        {
            // Abonnement aux événements serveur pour suivre les opérations, les prix et les ouvertures de booster sur une autre session
            serviceApi.DonneesMarcheModifiees += SurDonneesServeurModifiees;
            serviceApi.CoursCarteMisAJour += SurCoursCarteMisAJourEnMemoire;
            serviceApi.StockBoosterModifie += SurStockBoosterModifieParAutreSession;
            ecouteActive = true;
        }

        DemarrerMinuteurLocalBooster();
        await ChargerGarageAsync();
    }

    /// <summary>
    /// Coupe les abonnements aux événements serveur et arrête le minuteur local dès que l'utilisateur quitte l'onglet Garage.
    /// Liée à : GaragePage, IServiceAPI, ServiceAPI.
    /// </summary>
    public void DesactiverPage()
    {
        if (ecouteActive)
        {
            serviceApi.DonneesMarcheModifiees -= SurDonneesServeurModifiees;
            serviceApi.CoursCarteMisAJour -= SurCoursCarteMisAJourEnMemoire;
            serviceApi.StockBoosterModifie -= SurStockBoosterModifieParAutreSession;
            ecouteActive = false;
        }

        ArreterMinuteurLocalBooster();
    }

    /// <summary>
    /// Vide intégralement les cartes affichées, le stock de boosters et toute modale ouverte pour éviter de mélanger les données entre deux comptes.
    /// Liée à : GaragePage, BoosterVueModele, Portefeuille, CartePossedee, StockBooster.
    /// </summary>
    public void ReinitialiserAffichagePrive()
    {
        dernierCompteAffiche = "";
        EstFenetreBoosterOuverte = false;
        BoosterVueModele = null;
        Portefeuille = new Portefeuille();
        toutesLesCartesPossedees.Clear();
        CartesPossedees = new ObservableCollection<CartePossedee>();
        NombreTotalCartes = 0;
        PageActuelle = 1;
        NombreTotalPages = 1;
        SaisiePage = "1";
        StockBooster = new StockBooster(0, 3, 0);
        StockBoosterCharge = false;
        CompteAReboursBooster = "Chargement du stock de boosters...";
        Message = "";
    }

    /// <summary>
    /// Réagit aux événements généraux du serveur : vide l'écran si l'utilisateur est déconnecté, sinon relance une synchronisation douce du garage.
    /// Liée à : GaragePage, IServiceAPI, ServiceAPI.
    /// </summary>
    private void SurDonneesServeurModifiees()
    {
        if (!serviceApi.EstAuthentifie)
        {
            ReinitialiserAffichagePrive();
            return;
        }

        if (!serviceApi.EstEnPauseLimitation && !serviceApi.EstEnArrierePlan && serviceApi.EstConnexionEnDirect)
        {
            _ = ChargerGarageAsync(forcerActualisation: false);
        }
    }

    /// <summary>
    /// Réagit à l'événement SignalR privé booster.opened d'une autre session du même compte en rechargeant le portefeuille et le stock de boosters une seule fois.
    /// Liée à : GaragePage, IServiceAPI, ServiceAPI, StockBooster.
    /// </summary>
    private void SurStockBoosterModifieParAutreSession()
    {
        if (serviceApi.EstAuthentifie && !serviceApi.EstEnPauseLimitation && !serviceApi.EstEnArrierePlan)
        {
            _ = ChargerGarageAsync(forcerActualisation: true);
        }
    }

    /// <summary>
    /// Met à jour sur place la valorisation des cartes possédées lorsque le cours change en temps réel, sans recréer toute la grille ni recharger les images.
    /// Liée à : GaragePage, IServiceAPI, CartePossedee, Carte, PointCotationMarche.
    /// </summary>
    private void SurCoursCarteMisAJourEnMemoire(string identifiantCarte, PointCotationMarche point)
    {
        bool modifie = false;
        foreach (var pos in toutesLesCartesPossedees)
        {
            if (string.Equals(pos.IdentifiantCarte, identifiantCarte, StringComparison.OrdinalIgnoreCase))
            {
                pos.ValeurActuelle = point.Prix;
                if (pos.Carte != null)
                {
                    pos.Carte.PrixOfficiel = point.Prix;
                    pos.Carte.VariationCours = point.Variation;
                }
                pos.ActualiserAffichagePosition();
                modifie = true;
            }
        }

        if (modifie)
        {
            OnPropertyChanged(nameof(ValeurTotaleFormatee));
            OnPropertyChanged(nameof(TotalGainPerteFormate));
            OnPropertyChanged(nameof(EstEnGain));
        }
    }

    // Minuteur local 1s calculé à partir de serverTime / rechargeInSeconds (0 appel API par seconde) --------------------------------------

    /// <summary>
    /// Lance une boucle en arrière-plan cadencée à 1 seconde pour rafraîchir localement le compte à rebours de recharge des boosters sans solliciter l'API.
    /// Liée à : GaragePage, StockBooster.
    /// </summary>
    private void DemarrerMinuteurLocalBooster()
    {
        if (sourceMinuteurBooster != null || Application.Current == null)
            return;

        // CancellationTokenSource permet de stopper instantanément la tâche quand la page se ferme
        var cts = new CancellationTokenSource();
        sourceMinuteurBooster = cts;
        CancellationToken jeton = cts.Token;

        _ = Task.Run(async () =>
        {
            while (!jeton.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(1000, jeton);
                    if (jeton.IsCancellationRequested)
                        break;

                    // Dispatcher.Dispatch exécute la mise à jour du libellé sur le thread principal de l'interface
                    Application.Current?.Dispatcher?.Dispatch(ActualiserAffichageCompteurBooster);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }, jeton);
    }

    /// <summary>
    /// Annule et libère la source d'annulation du minuteur local des boosters.
    /// Liée à : GaragePage.
    /// </summary>
    private void ArreterMinuteurLocalBooster()
    {
        sourceMinuteurBooster?.Cancel();
        sourceMinuteurBooster?.Dispose();
        sourceMinuteurBooster = null;
    }

    /// <summary>
    /// Recalcule le texte du compte à rebours à partir de l'horloge UTC et ne contacte GET /boosters qu'au moment précis où le délai arrive à zéro.
    /// Liée à : GaragePage, StockBooster, IServiceAPI.
    /// </summary>
    public void ActualiserAffichageCompteurBooster()
    {
        OnPropertyChanged(nameof(PeutOuvrirBooster));
        if (!StockBoosterCharge)
            return;

        DateTimeOffset maintenantUtc = DateTimeOffset.UtcNow;
        CompteAReboursBooster = StockBooster.FormaterCompteARebours(maintenantUtc);

        // Uniquement lorsque l'échéance de recharge est atteinte (00:00), on consulte GET /boosters une seule fois
        if (!StockBooster.EstStockPlein &&
            StockBooster.CalculerSecondesRestantes(maintenantUtc) <= 0 &&
            !synchronisationRechargeEnCours &&
            !serviceApi.EstEnPauseLimitation)
        {
            synchronisationRechargeEnCours = true;
            _ = SynchroniserEcheanceBoosterUneFoisAsync();
        }
    }

    /// <summary>
    /// Interroge GET /boosters une seule fois lorsque la recharge prévue arrive à terme afin de récupérer le nouveau quota officiel.
    /// Liée à : IServiceAPI, ServiceAPI, StockBooster, GaragePage.
    /// </summary>
    private async Task SynchroniserEcheanceBoosterUneFoisAsync()
    {
        try
        {
            var stock = await serviceApi.RecupererStockBoostersAsync(forcerActualisation: true);
            AppliquerStockBooster(stock);
        }
        catch
        {
            // En cas de coupure ou de 429, on attend calmement sans boucler
        }
        finally
        {
            synchronisationRechargeEnCours = false;
        }
    }

    /// <summary>
    /// Enregistre le dernier stock de boosters reçu et notifie la vue pour rafraîchir le compteur et l'état du bouton d'ouverture.
    /// Liée à : StockBooster, GaragePage.
    /// </summary>
    private void AppliquerStockBooster(StockBooster stock)
    {
        StockBooster = stock;
        StockBoosterCharge = true;
        string texteCompteur = stock.FormaterCompteARebours(DateTimeOffset.UtcNow);
        // Signale clairement si ce compte a une ouverture interrompue en attente de reprise (jamais visible chez un autre compte)
        CompteAReboursBooster = serviceApi.ADemandeBoosterEnAttente
            ? $"{texteCompteur} · ❓ Reprise d'ouverture en attente"
            : texteCompteur;
        OnPropertyChanged(nameof(QuotaBoosterFormate));
        OnPropertyChanged(nameof(PeutOuvrirBooster));
    }

    // Chargement du portefeuille et du stock de boosters en conservant les dernières données sur 429/erreur --------------------------------------

    /// <summary>
    /// Charge le portefeuille et le stock de boosters en profitant du cache court si disponible.
    /// Liée à : GaragePage, IServiceAPI, Portefeuille, StockBooster.
    /// </summary>
    // [RelayCommand] relie le rafraîchissement de la vue (RefreshView / bouton) à ChargerGarageCommand
    [RelayCommand]
    public Task ChargerGarageAsync()
    {
        return ChargerGarageAsync(forcerActualisation: false);
    }

    /// <summary>
    /// Récupère le portefeuille (GET /portfolio) et le quota de boosters (GET /boosters) en conservant les données affichées en cas d'erreur réseau ou HTTP 429.
    /// Liée à : GaragePage, IServiceAPI, ServiceAPI, Portefeuille, CartePossedee, StockBooster, LimitationDebitApiException.
    /// </summary>
    public async Task ChargerGarageAsync(bool forcerActualisation)
    {
        if (!serviceApi.EstAuthentifie)
        {
            ReinitialiserAffichagePrive();
            EstEnActualisation = false;
            return;
        }

        if (EstOccupe)
        {
            rechargementEnAttente = true;
            EstEnActualisation = false;
            return;
        }

        EstOccupe = true;
        rechargementEnAttente = false;

        try
        {
            dernierCompteAffiche = serviceApi.UtilisateurConnecte ?? "";

            var tachePortefeuille = serviceApi.RecupererPortefeuilleAsync(forcerActualisation);
            var tacheStock = serviceApi.RecupererStockBoostersAsync(forcerActualisation);

            Portefeuille resultat = await tachePortefeuille;
            Portefeuille = resultat;
            toutesLesCartesPossedees = (resultat.CartesPossedees ?? new ObservableCollection<CartePossedee>()).ToList();

            NombreTotalPages = toutesLesCartesPossedees.Count == 0
                ? 1
                : (int)Math.Ceiling((double)toutesLesCartesPossedees.Count / TaillePage);

            PageActuelle = Math.Clamp(PageActuelle, 1, NombreTotalPages);
            SaisiePage = PageActuelle.ToString();
            NombreTotalCartes = resultat.NombreTotalCartes;
            MettreAJourPageGarage();

            try
            {
                StockBooster stock = await tacheStock;
                AppliquerStockBooster(stock);
            }
            catch (LimitationDebitApiException ex429)
            {
                Message = $"⏸️ {ex429.Message}";
            }
            catch
            {
                // Si GET /boosters échoue isolément (ex: test unitaire ne simulant que /portfolio), on conserve le portefeuille chargé
            }

            if (!serviceApi.EstEnPauseLimitation)
                Message = "";
        }
        catch (LimitationDebitApiException ex429)
        {
            // Conserve les cartes déjà affichées avec la mention d'actualisation temporairement suspendue
            Message = $"⏸️ {ex429.Message}";
        }
        catch (Exception ex)
        {
            // Conserve les dernières données affichées au lieu de les remplacer par une liste vide
            Message = toutesLesCartesPossedees.Count > 0
                ? $"⚠️ Actualisation temporairement suspendue (données précédentes conservées) : {ex.Message}"
                : $"Impossible de charger le portefeuille depuis le serveur : {ex.Message}";
        }
        finally
        {
            EstOccupe = false;
            EstEnActualisation = false;
            OnPropertyChanged(nameof(GarageEstVide));
            OnPropertyChanged(nameof(PeutOuvrirBooster));
            if (rechargementEnAttente && !serviceApi.EstEnPauseLimitation)
            {
                rechargementEnAttente = false;
                _ = ChargerGarageAsync(forcerActualisation: false);
            }
        }
    }

    // Ouverture officielle d'un booster gratuit via POST /boosters/open --------------------------------------

    /// <summary>
    /// Ouvre un booster gratuit côté serveur (avec clé d'idempotence liée au compte), lance la modale de révélation des 3 cartes puis synchronise le portefeuille et le stock une fois.
    /// Liée à : GaragePage, BoosterVueModele, IServiceAPI, ServiceAPI, Booster, StockBooster, Portefeuille, LimitationDebitApiException.
    /// </summary>
    // [RelayCommand] relie le bouton d'ouverture de booster du XAML
    [RelayCommand]
    public async Task OuvrirBoosterAsync()
    {
        if (EstOccupe || EstOuvertureBoosterEnCours)
            return;

        Page? pageActive = Application.Current?.Windows.Count > 0 ? Application.Current.Windows[0].Page : null;

        if (StockBoosterCharge && StockBooster.Disponibles <= 0)
        {
            string infoAttente = StockBooster.FormaterCompteARebours(DateTimeOffset.UtcNow);
            Message = $"Aucun booster disponible. {infoAttente}";
            if (pageActive != null)
                // DisplayAlertAsync informe le joueur du temps restant avant la prochaine recharge
                await pageActive.DisplayAlertAsync("Recharge en cours", Message, "OK");
            return;
        }

        EstOuvertureBoosterEnCours = true;
        Message = TextesApplication.EtatOperationEnCours;

        try
        {
            // Conserve la même clé d'idempotence pour ce compte jusqu'à confirmation serveur
            string cleIntention = serviceApi.ObtenirOuCreerCleOuvertureBooster();
            var vmBooster = new BoosterVueModele(serviceApi);
            Booster? recu = await vmBooster.DemarrerOuvertureAsync(cleIntention);

            if (recu == null || !recu.EstValideParServeur)
                return;

            // Actualise GET /portfolio (pour récupérer les 3 nouveaux copyId) et GET /boosters une seule fois après succès
            var portefeuilleMaj = await serviceApi.RecupererPortefeuilleAsync(forcerActualisation: true);
            Portefeuille = portefeuilleMaj;
            toutesLesCartesPossedees = (portefeuilleMaj.CartesPossedees ?? new ObservableCollection<CartePossedee>()).ToList();
            NombreTotalPages = toutesLesCartesPossedees.Count == 0
                ? 1
                : (int)Math.Ceiling((double)toutesLesCartesPossedees.Count / TaillePage);
            PageActuelle = Math.Clamp(PageActuelle, 1, NombreTotalPages);
            SaisiePage = PageActuelle.ToString();
            NombreTotalCartes = portefeuilleMaj.NombreTotalCartes;
            MettreAJourPageGarage();
            OnPropertyChanged(nameof(GarageEstVide));

            var stockActuel = await serviceApi.RecupererStockBoostersAsync(forcerActualisation: true);
            AppliquerStockBooster(stockActuel);

            bool fermetureTraitee = false;
            vmBooster.SurBoosterTermine += () =>
            {
                if (fermetureTraitee)
                    return;
                fermetureTraitee = true;
                EstFenetreBoosterOuverte = false;
            };

            BoosterVueModele = vmBooster;
            EstFenetreBoosterOuverte = true;
            Message = $"✅ Succès confirmé (Transaction #{recu.IdentifiantTransaction}) : 3 nouvelles cartes ajoutées à votre garage.";
        }
        catch (LimitationDebitApiException ex429)
        {
            Message = $"⏸️ {ex429.Message} (votre demande conserve sa clé d'idempotence).";
            if (pageActive != null)
                await pageActive.DisplayAlertAsync("Actualisation suspendue", Message, "OK");
        }
        catch (Exception ex)
        {
            bool estInconnu = EstResultatInconnu(ex);
            Message = estInconnu
                ? $"❓ Résultat inconnu : {ex.Message} Votre clé d'idempotence est conservée — vous pouvez relancer l'ouverture sans risque de double consommation."
                : $"✕ Refus serveur : {ex.Message}";

            // Si 409 NO_BOOSTERS_AVAILABLE, synchronise l'affichage du stock une fois hors limitation
            if (ex.Message.Contains("Aucun booster disponible", StringComparison.OrdinalIgnoreCase) && !serviceApi.EstEnPauseLimitation)
            {
                try
                {
                    var stock = await serviceApi.RecupererStockBoostersAsync(forcerActualisation: true);
                    AppliquerStockBooster(stock);
                }
                catch { }
            }
            else if (estInconnu && StockBoosterCharge)
            {
                AppliquerStockBooster(StockBooster);
            }

            if (pageActive != null)
            {
                string titreAlerte = estInconnu ? TextesApplication.TitreResultatInconnu : "Ouverture refusée";
                await pageActive.DisplayAlertAsync(titreAlerte, Message, "OK");
            }
        }
        finally
        {
            EstOuvertureBoosterEnCours = false;
            OnPropertyChanged(nameof(PeutOuvrirBooster));
        }
    }

    /// <summary>
    /// Referme l'écran superposé de révélation des cartes du booster.
    /// Liée à : GaragePage, BoosterVueModele.
    /// </summary>
    // [RelayCommand] associe le bouton de fermeture de la modale booster
    [RelayCommand]
    public void FermerFenetreBooster()
    {
        EstFenetreBoosterOuverte = false;
    }

    // Pagination et actions sur les cartes possédées --------------------------------------

    /// <summary>
    /// Méthode partielle appelée automatiquement quand le numéro de page saisi change afin d'afficher directement la page demandée si elle est valide.
    /// Liée à : GaragePage, CartePossedee.
    /// </summary>
    partial void OnSaisiePageChanged(string value)
    {
        if (int.TryParse(value?.Trim(), out int numeroPage))
        {
            if (numeroPage >= 1 && numeroPage <= NombreTotalPages && numeroPage != PageActuelle)
            {
                PageActuelle = numeroPage;
                MettreAJourPageGarage();
            }
        }
    }

    /// <summary>
    /// Valide la page saisie dans le champ texte en la bornant entre 1 et NombreTotalPages puis met à jour la liste visible.
    /// Liée à : GaragePage, CartePossedee.
    /// </summary>
    // [RelayCommand] relie la validation du champ de pagination
    [RelayCommand]
    public void AllerAPage()
    {
        if (int.TryParse(SaisiePage?.Trim(), out int numeroPage))
        {
            // Math.Clamp garde le numéro dans les bornes autorisées
            PageActuelle = Math.Clamp(numeroPage, 1, NombreTotalPages);
            SaisiePage = PageActuelle.ToString();
            MettreAJourPageGarage();
        }
        else
        {
            SaisiePage = PageActuelle.ToString();
        }
    }

    /// <summary>
    /// Extrait la tranche de 14 cartes possédées correspondant à la page courante pour l'affichage dans la grille.
    /// Liée à : GaragePage, CartePossedee.
    /// </summary>
    private void MettreAJourPageGarage()
    {
        int indexDepart = (PageActuelle - 1) * TaillePage;
        // Requête LINQ Skip / Take : ne charge que les éléments de la page en cours
        var pageCartes = toutesLesCartesPossedees
            .Skip(indexDepart)
            .Take(TaillePage)
            .ToList();

        CartesPossedees = new ObservableCollection<CartePossedee>(pageCartes);
    }

    /// <summary>
    /// Affiche la page suivante du garage si d'autres cartes existent après la page courante.
    /// Liée à : GaragePage, CartePossedee.
    /// </summary>
    // [RelayCommand] associe le bouton "Page suivante"
    [RelayCommand]
    public void PageSuivante()
    {
        if (PageActuelle < NombreTotalPages)
        {
            PageActuelle += 1;
            SaisiePage = PageActuelle.ToString();
            MettreAJourPageGarage();
        }
    }

    /// <summary>
    /// Affiche la page précédente du garage si l'utilisateur n'est pas déjà en page 1.
    /// Liée à : GaragePage, CartePossedee.
    /// </summary>
    // [RelayCommand] associe le bouton "Page précédente"
    [RelayCommand]
    public void PagePrecedente()
    {
        if (PageActuelle > 1)
        {
            PageActuelle -= 1;
            SaisiePage = PageActuelle.ToString();
            MettreAJourPageGarage();
        }
    }

    /// <summary>
    /// Ouvre la fiche détaillée d'un véhicule possédé en transmettant la carte et son identifiant via la navigation Shell.
    /// Liée à : GaragePage, FicheCartePage, FicheCarteVueModele, CartePossedee, Carte.
    /// </summary>
    // [RelayCommand] déclenche la navigation vers FicheCartePage au clic sur une carte du garage
    [RelayCommand]
    public async Task VoirDetailsCarteAsync(CartePossedee? exemplaire)
    {
        if (exemplaire?.Carte == null)
            return;

        if (Shell.Current != null)
        {
            var parametres = new Dictionary<string, object>
            {
                { "carte", exemplaire.Carte },
                { "id", exemplaire.Carte.Identifiant }
            };
            // Shell.Current.GoToAsync ouvre la page de détail avec les paramètres attendus par [QueryProperty]
            await Shell.Current.GoToAsync(nameof(FicheCartePage), parametres);
        }
    }

    /// <summary>
    /// Ouvre le formulaire de mise en vente pour un exemplaire libre ou avertit l'utilisateur si la carte est déjà engagée dans une opération.
    /// Liée à : GaragePage, CreationOffrePage, CreationOffreVueModele, CartePossedee.
    /// </summary>
    // [RelayCommand] associe le bouton "Vendre" présent sur chaque carte du garage
    [RelayCommand]
    public async Task VendreCarteAsync(CartePossedee? exemplaire)
    {
        if (exemplaire == null)
            return;

        if (exemplaire.EstEngageeDansOperation)
        {
            if (Application.Current?.Windows.Count > 0 && Application.Current.Windows[0].Page != null)
            {
                // DisplayAlertAsync prévient que l'exemplaire ne peut pas être vendu tant qu'il est engagé ailleurs
                await Application.Current.Windows[0].Page!.DisplayAlertAsync(
                    "Exemplaire déjà engagé",
                    "Cet exemplaire fait déjà l'objet d'une offre ou d'un ordre sur le serveur.",
                    "OK");
            }
            return;
        }

        if (Shell.Current != null)
        {
            var parametres = new Dictionary<string, object>
            {
                { "exemplaire", exemplaire }
            };
            // Shell.Current.GoToAsync ouvre CreationOffrePage en présélectionnant l'exemplaire choisi
            await Shell.Current.GoToAsync(nameof(CreationOffrePage), parametres);
        }
    }

    /// <summary>
    /// Redirige l'utilisateur vers l'onglet Mes Ordres (offres actives, réservations et ordres automatiques).
    /// Liée à : GaragePage, OrdresPage, OrdresVueModele.
    /// </summary>
    // [RelayCommand] relie le raccourci vers l'onglet Ordres
    [RelayCommand]
    public async Task AllerAuxOrdresAsync()
    {
        if (Shell.Current != null)
        {
            // Shell.Current.GoToAsync("//...") bascule directement sur l'onglet racine Ordres
            await Shell.Current.GoToAsync("//OngletsPrincipaux/Ordres");
        }
    }

    /// <summary>
    /// Redirige l'utilisateur vers l'onglet Place de marché pour parcourir les offres des autres joueurs.
    /// Liée à : GaragePage, MarchePage, MarcheVueModele.
    /// </summary>
    // [RelayCommand] relie le bouton d'accès rapide au Marché
    [RelayCommand]
    public async Task ExplorerMarcheAsync()
    {
        if (Shell.Current != null)
        {
            // Shell.Current.GoToAsync("//...") bascule vers l'onglet racine Marché
            await Shell.Current.GoToAsync("//OngletsPrincipaux/Marche");
        }
    }

    /// <summary>
    /// Guide l'utilisateur étape par étape (contrôle de disponibilité, saisie du destinataire et confirmation) pour offrir un exemplaire possédé à un autre membre.
    /// Liée à : GaragePage, IServiceAPI, CartePossedee, RecuTransaction.
    /// </summary>
    // [RelayCommand] relie le bouton "Offrir" sur une carte du garage
    [RelayCommand]
    public async Task OffrirCarteAsync(CartePossedee? exemplaire)
    {
        if (exemplaire == null || EstOccupe)
            return;

        Page? pageActive = Application.Current?.Windows.Count > 0 ? Application.Current.Windows[0].Page : null;
        if (pageActive == null)
            return;

        if (exemplaire.EstEngageeDansOperation)
        {
            await pageActive.DisplayAlertAsync(
                "Exemplaire engagé",
                "Impossible d'offrir cet exemplaire : il est actuellement engagé dans une offre ou un ordre sur le serveur.",
                "OK");
            return;
        }

        // DisplayPromptAsync demande l'identifiant du membre qui va recevoir la carte
        string? destinataireSaisi = await pageActive.DisplayPromptAsync(
            "Offrir une carte en cadeau",
            $"Saisissez l'identifiant du membre bénéficiaire pour {exemplaire.Carte?.NomComplet ?? "cet exemplaire"} :",
            "Continuer",
            "Annuler",
            placeholder: "ex : alice, bob, charlie...",
            keyboard: Keyboard.Text);

        if (string.IsNullOrWhiteSpace(destinataireSaisi))
            return;

        string destinataire = destinataireSaisi.Trim().ToLowerInvariant();
        if (string.Equals(destinataire, serviceApi.UtilisateurConnecte, StringComparison.OrdinalIgnoreCase))
        {
            await pageActive.DisplayAlertAsync("Bénéficiaire invalide", "Vous ne pouvez pas vous offrir une carte à vous-même.", "OK");
            return;
        }

        // DisplayAlertAsync fait valider le don définitif avant d'appeler l'API
        bool confirmer = await pageActive.DisplayAlertAsync(
            "Confirmation irréversible du don",
            $"Confirmez-vous le don définitif de votre exemplaire ?\n\n• Carte : {exemplaire.Carte?.NomComplet}\n• Valeur actuelle : {exemplaire.ValeurActuelleFormatee}\n• Bénéficiaire : {destinataire}\n• Contrepartie : 0,00 €",
            "Confirmer le don",
            "Annuler");

        if (!confirmer)
            return;

        await ExecuterDonDirectAsync(exemplaire, destinataire, pageActive);
    }

    /// <summary>
    /// Détermine si une erreur correspond à un résultat inconnu (perte réseau, délai dépassé, erreur 5xx ou statut non final) par opposition à un refus métier définitif.
    /// Liée à : GaragePage, LimitationDebitApiException.
    /// </summary>
    private static bool EstResultatInconnu(Exception ex)
    {
        if (ex is LimitationDebitApiException)
            return true;

        string msg = ex.Message ?? "";
        return msg.Contains("joindre le serveur", StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("temporairement indisponible", StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("résultat inconnu", StringComparison.OrdinalIgnoreCase) ||
               msg.Contains("statut non final", StringComparison.OrdinalIgnoreCase);
    }

    // === [6c] GARAGE : ENVOI D'UN DON IRREVERSIBLE A UN AUTRE JOUEUR (Ewenn) ===
    /// <summary>
    /// Envoie la requête officielle de don au serveur (POST /gifts), recharge le garage puis affiche le reçu de confirmation.
    /// Liée à : GaragePage, IServiceAPI, ServiceAPI, CartePossedee, RecuTransaction.
    /// </summary>
    public async Task<RecuTransaction?> ExecuterDonDirectAsync(CartePossedee exemplaire, string destinataire, Page? pageActive = null)
    {
        // EstOccupe = true désactive le bouton le temps de l'appel réseau pour empêcher un double envoi
        EstOccupe = true;
        Message = TextesApplication.EtatOperationEnCours;
        try
        {
            // Seul le serveur transfère réellement la carte et renvoie un reçu (RecuTransaction)
            RecuTransaction recu = await serviceApi.OffrirCarteAsync(exemplaire, destinataire);
            EstOccupe = false;
            await ChargerGarageAsync(forcerActualisation: true);

            Message = $"✅ Don confirmé (#{recu.IdentifiantTransaction}) : {exemplaire.Carte?.NomComplet} transférée à {destinataire}.";
            if (pageActive != null)
            {
                await pageActive.DisplayAlertAsync(
                    "Don confirmé par le serveur",
                    $"🎁 Transfert validé (#{recu.IdentifiantTransaction}).\nVotre {exemplaire.Carte?.NomComplet} a été transmise à {destinataire}.",
                    "OK");
            }
            return recu;
        }
        catch (Exception ex)
        {
            bool estInconnu = EstResultatInconnu(ex);
            Message = estInconnu
                ? $"❓ Résultat inconnu : {ex.Message}"
                : $"✕ Refus serveur : {ex.Message}";
            if (pageActive != null)
            {
                string titre = estInconnu ? TextesApplication.TitreResultatInconnu : "Don refusé";
                await pageActive.DisplayAlertAsync(titre, Message, "OK");
            }
            return null;
        }
        finally
        {
            EstOccupe = false;
        }
    }

    #endregion
}
