using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Maui.Controls;
using AutoMasters.Modeles;
using AutoMasters.Resources.Strings;
using AutoMasters.Services;
using AutoMasters.Vues;

namespace AutoMasters.VuesModeles;

/// <summary>
/// ViewModel de la page Mes Ordres : offres de vente actives, réservations temporaires et ordres conditionnels gérés par le serveur,
/// sans balayage complet du catalogue et avec conservation des données affichées sur HTTP 429 (EF032, EF033, EF040 à EF044, RM004, RM007, RM008, REC08 à REC10).
/// </summary>
public partial class OrdresVueModele : ObservableObject
{
    #region Attributs

    // Service API utilisé pour synchroniser les ventes, réservations et ordres conditionnels du joueur
    private readonly IServiceAPI serviceApi;
    // Dictionnaire gardant une clé d'idempotence par offre réservée afin d'éviter un double achat en cas de nouvelle tentative
    private readonly Dictionary<string, string> clesIdempotenceReservations = new(StringComparer.OrdinalIgnoreCase);
    // CancellationTokenSource sert à stopper proprement le minuteur 1s dès que l'utilisateur quitte la page
    private CancellationTokenSource? sourceMinuteurOrdres;
    private bool ecouteActive;
    private bool rechargementEnAttente;
    private bool resynchronisationExpirationEnCours;
    private string dernierCompteAffiche = "";
    private List<Offre> toutesMesVentes = new();
    private List<Offre> toutesMesReservations = new();
    private List<OrdreConditionnel> tousMesOrdresAuto = new();

    public const int TaillePage = 14;

    // [ObservableProperty] crée les collections observables liées aux trois onglets internes de OrdresPage
    [ObservableProperty]
    private ObservableCollection<Offre> mesVentes = new();

    [ObservableProperty]
    private ObservableCollection<Offre> mesReservations = new();

    [ObservableProperty]
    private ObservableCollection<OrdreConditionnel> mesOrdresAuto = new();

    // [NotifyPropertyChangedFor] actualise automatiquement les boutons et libellés de pagination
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

    // 0 = Mes Offres, 1 = Mes Réservations, 2 = Ordres Auto
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AfficherMesVentes))]
    [NotifyPropertyChangedFor(nameof(AfficherMesReservations))]
    [NotifyPropertyChangedFor(nameof(AfficherOrdresAuto))]
    private int ongletActifIndex;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EstDisponible))]
    private bool estOccupe;

    [ObservableProperty]
    private bool estEnActualisation;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AUnMessage))]
    private string message = "";

    #endregion

    #region Constructeurs

    /// <summary>
    /// Constructeur par défaut utilisant ServiceAPI.Instance sans lancement automatique des requêtes.
    /// Lié à : ServiceAPI, OrdresPage.
    /// </summary>
    public OrdresVueModele() : this(ServiceAPI.Instance, chargerAuDemarrage: false)
    {
    }

    /// <summary>
    /// Initialise le ViewModel Mes Ordres avec le service API injecté (également utilisé dans les tests unitaires).
    /// Lié à : IServiceAPI, ServiceAPI, OrdresPage.
    /// </summary>
    public OrdresVueModele(IServiceAPI? serviceApi, bool chargerAuDemarrage = false)
    {
        this.serviceApi = serviceApi ?? ServiceAPI.Instance;
        // Purge immédiate des ventes, réservations, ordres et clés en attente lors d'un changement de compte
        this.serviceApi.SessionReinitialisee += ReinitialiserAffichagePrive;

        if (chargerAuDemarrage)
        {
            _ = ChargerDonneesAsync();
        }
    }

    #endregion

    #region Getter/Setter

    public bool EstDisponible => !EstOccupe;

    public bool AUnMessage => !string.IsNullOrWhiteSpace(Message);

    public bool AfficherMesVentes => OngletActifIndex == 0;

    public bool AfficherMesReservations => OngletActifIndex == 1;

    public bool AfficherOrdresAuto => OngletActifIndex == 2;

    public bool PeutAllerPagePrecedente => PageActuelle > 1;

    public bool PeutAllerPageSuivante => PageActuelle < NombreTotalPages;

    public bool AfficherPagination => NombreTotalPages > 1;

    public string LibellePagination => $"Page {PageActuelle} / {NombreTotalPages}";

    #endregion

    #region Methodes

    // Cycle de vie OnAppearing / OnDisappearing (zéro abonnement ni minuteur en arrière-plan) --------------------------------------

    /// <summary>
    /// Active la page Mes Ordres à son affichage : purge l'état si le compte a changé, s'abonne aux événements serveur, démarre le minuteur des réservations et charge les données.
    /// Liée à : OrdresPage, IServiceAPI, ServiceAPI, Offre, OrdreConditionnel.
    /// </summary>
    public async Task ActiverPageAsync()
    {
        string compteCourant = serviceApi.UtilisateurConnecte ?? "";
        // StringComparison.OrdinalIgnoreCase détecte un changement de compte sans sensibilité à la casse
        if (!string.Equals(dernierCompteAffiche, compteCourant, StringComparison.OrdinalIgnoreCase))
        {
            ReinitialiserAffichagePrive();
            dernierCompteAffiche = compteCourant;
        }

        if (!ecouteActive)
        {
            serviceApi.DonneesMarcheModifiees += SurDonneesServeurModifiees;
            serviceApi.CoursCarteMisAJour += SurCoursCarteMisAJourEnMemoire;
            ecouteActive = true;
        }

        DemarrerMinuteurOrdres();
        await ChargerDonneesInterneAsync(forcerActualisation: false);
    }

    /// <summary>
    /// Coupe les abonnements aux événements temps réel et arrête le minuteur local dès que l'utilisateur quitte l'onglet Mes Ordres.
    /// Liée à : OrdresPage, IServiceAPI, ServiceAPI.
    /// </summary>
    public void DesactiverPage()
    {
        if (ecouteActive)
        {
            serviceApi.DonneesMarcheModifiees -= SurDonneesServeurModifiees;
            serviceApi.CoursCarteMisAJour -= SurCoursCarteMisAJourEnMemoire;
            ecouteActive = false;
        }

        ArreterMinuteurOrdres();
    }

    /// <summary>
    /// Vide les listes de ventes, réservations et ordres automatiques ainsi que les clés d'idempotence lors d'une déconnexion ou d'un changement d'utilisateur.
    /// Liée à : OrdresPage, Offre, OrdreConditionnel.
    /// </summary>
    public void ReinitialiserAffichagePrive()
    {
        dernierCompteAffiche = "";
        clesIdempotenceReservations.Clear();
        toutesMesVentes.Clear();
        toutesMesReservations.Clear();
        tousMesOrdresAuto.Clear();
        MesVentes = new ObservableCollection<Offre>();
        MesReservations = new ObservableCollection<Offre>();
        MesOrdresAuto = new ObservableCollection<OrdreConditionnel>();
        PageActuelle = 1;
        NombreTotalPages = 1;
        SaisiePage = "1";
        Message = "";
    }

    /// <summary>
    /// Réagit aux événements serveur en nettoyant l'affichage si la session n'est plus authentifiée, ou en rechargeant les ordres si aucune pause 429 n'est en cours.
    /// Liée à : OrdresPage, IServiceAPI, ServiceAPI.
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
            _ = ChargerDonneesInterneAsync(forcerActualisation: false);
        }
    }

    /// <summary>
    /// Met à jour les cours officiels des cartes affichées dans Mes Ventes et Mes Réservations uniquement en mémoire, sans aucun appel HTTP (quote.updated).
    /// Liée à : OrdresPage, IServiceAPI, Offre, Carte, PointCotationMarche.
    /// </summary>
    private void SurCoursCarteMisAJourEnMemoire(string identifiantCarte, PointCotationMarche point)
    {
        foreach (var v in MesVentes)
        {
            if (v.Carte != null && string.Equals(v.Carte.Identifiant, identifiantCarte, StringComparison.OrdinalIgnoreCase))
            {
                v.Carte.PrixOfficiel = point.Prix;
                v.ActualiserAffichageOffre();
            }
        }

        foreach (var r in MesReservations)
        {
            if (r.Carte != null && string.Equals(r.Carte.Identifiant, identifiantCarte, StringComparison.OrdinalIgnoreCase))
            {
                r.Carte.PrixOfficiel = point.Prix;
                r.ActualiserAffichageOffre();
            }
        }
    }

    // Minuteur local 1s pour les réservations actives (arrêté dès que la page disparaît) --------------------------------------

    /// <summary>
    /// Lance une tâche locale cadencée à 1 seconde pour décrémenter l'affichage des réservations actives sans appeler le serveur.
    /// Liée à : OrdresPage, Offre.
    /// </summary>
    private void DemarrerMinuteurOrdres()
    {
        if (sourceMinuteurOrdres != null || Application.Current == null)
            return;

        // CancellationTokenSource permet d'interrompre proprement la boucle dès que la page n'est plus affichée
        var cts = new CancellationTokenSource();
        sourceMinuteurOrdres = cts;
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

                    // Dispatcher.Dispatch renvoie le rafraîchissement des libellés sur le thread principal de l'interface
                    Application.Current?.Dispatcher?.Dispatch(VerifierCompteursReservations);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }, jeton);
    }

    /// <summary>
    /// Annule et libère la source d'annulation du minuteur local des réservations.
    /// Liée à : OrdresPage.
    /// </summary>
    private void ArreterMinuteurOrdres()
    {
        sourceMinuteurOrdres?.Cancel();
        sourceMinuteurOrdres?.Dispose();
        sourceMinuteurOrdres = null;
    }

    /// <summary>
    /// Met à jour les compteurs de temps restant sur les ventes et réservations affichées, et lance une resynchronisation si une réservation vient d'expirer.
    /// Liée à : OrdresPage, Offre, IServiceAPI.
    /// </summary>
    public void VerifierCompteursReservations()
    {
        bool expirationDetectee = false;
        foreach (var v in MesVentes.ToList())
        {
            v.ActualiserAffichageOffre();
            if (v.ReservationEstExpiree)
                expirationDetectee = true;
        }

        foreach (var r in MesReservations.ToList())
        {
            r.ActualiserAffichageOffre();
            if (r.ReservationEstExpiree)
                expirationDetectee = true;
        }

        if (expirationDetectee && !resynchronisationExpirationEnCours && !serviceApi.EstEnPauseLimitation)
        {
            resynchronisationExpirationEnCours = true;
            _ = ResynchroniserApresExpirationAsync();
        }
    }

    /// <summary>
    /// Recharge les données serveur une fois qu'une réservation a expiré afin de mettre à jour son état réel dans l'interface.
    /// Liée à : OrdresPage, IServiceAPI, Offre.
    /// </summary>
    private async Task ResynchroniserApresExpirationAsync()
    {
        try
        {
            await ChargerDonneesInterneAsync(forcerActualisation: true);
        }
        finally
        {
            resynchronisationExpirationEnCours = false;
        }
    }

    /// <summary>
    /// Synchronise les offres engagées du joueur et ses ordres conditionnels serveur sans balayer le catalogue complet.
    /// Liée à : OrdresPage, IServiceAPI, Offre, OrdreConditionnel.
    /// </summary>
    // [RelayCommand] expose ChargerDonneesCommand au XAML
    [RelayCommand]
    public Task ChargerDonneesAsync()
    {
        return ChargerDonneesInterneAsync(forcerActualisation: false);
    }

    /// <summary>
    /// Force l'actualisation des ventes, réservations et ordres automatiques depuis le serveur (geste Pull-to-Refresh).
    /// Liée à : OrdresPage, IServiceAPI, Offre, OrdreConditionnel.
    /// </summary>
    // [RelayCommand] relie RefreshView à un rechargement forcé
    [RelayCommand]
    public Task ActualiserDonneesAsync()
    {
        return ChargerDonneesInterneAsync(forcerActualisation: true);
    }

    /// <summary>
    /// Récupère les offres/réservations ciblées ainsi que les ordres conditionnels depuis le serveur, les répartit par onglet et conserve les données en cas de HTTP 429.
    /// Liée à : OrdresPage, IServiceAPI, ServiceAPI, Offre, OrdreConditionnel, LimitationDebitApiException.
    /// </summary>
    private async Task ChargerDonneesInterneAsync(bool forcerActualisation)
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

            // Interroge uniquement les cartes engagées du portefeuille + réservations connues (jamais les 300 cartes du catalogue)
            var offresCiblees = await serviceApi.RecupererMesOffresEtReservationsAsync(forcerActualisation);

            // Requête LINQ : isole les offres dont le joueur est vendeur et qui sont encore actives ou réservées
            toutesMesVentes = offresCiblees
                .Where(o => o.EstMonOffre &&
                    (string.Equals(o.Statut, "active", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(o.Statut, "reserved", StringComparison.OrdinalIgnoreCase)))
                .ToList();

            // Requête LINQ : isole les offres actuellement réservées par le joueur connecté
            toutesMesReservations = offresCiblees
                .Where(o => o.EstReserveeParMoi)
                .ToList();

            // RM007 et RM008 : lecture directe de GET /conditional-orders sans aucun moteur d'exécution local
            tousMesOrdresAuto = await serviceApi.RecupererOrdresConditionnelsAsync();

            PageActuelle = 1;
            SaisiePage = "1";
            MettreAJourPageOrdres();

            if (!serviceApi.EstEnPauseLimitation && Message.StartsWith("⏸️", StringComparison.Ordinal))
            {
                Message = "";
            }
        }
        catch (LimitationDebitApiException ex429)
        {
            // Conserve MesVentes, MesReservations et MesOrdresAuto déjà affichés
            Message = $"⏸️ {ex429.Message}";
        }
        catch (Exception ex)
        {
            bool aDejaDesDonnees = toutesMesVentes.Count > 0 || toutesMesReservations.Count > 0 || tousMesOrdresAuto.Count > 0;
            Message = aDejaDesDonnees
                ? $"⚠️ Actualisation temporairement suspendue (données précédentes conservées) : {ex.Message}"
                : $"Impossible de synchroniser vos ordres : {ex.Message}";
        }
        finally
        {
            EstOccupe = false;
            EstEnActualisation = false;
            if (rechargementEnAttente && !serviceApi.EstEnPauseLimitation)
            {
                rechargementEnAttente = false;
                _ = ChargerDonneesInterneAsync(forcerActualisation: false);
            }
        }
    }

    /// <summary>
    /// Récupère la page MAUI actuellement affichée dans la fenêtre principale afin de pouvoir ouvrir les boîtes de dialogue natives.
    /// Liée à : OrdresPage.
    /// </summary>
    private static Page? ObtenirPageActive()
    {
        return Application.Current?.Windows.Count > 0 ? Application.Current.Windows[0].Page : null;
    }

    /// <summary>
    /// Ouvre une saisie de nouveau prix puis met à jour l'offre de vente active du vendeur via PATCH /offers/{id} (EF032).
    /// Liée à : OrdresPage, IServiceAPI, ServiceAPI, Offre, LimitationDebitApiException.
    /// </summary>
    // [RelayCommand] relie le bouton "Modifier le prix" dans l'onglet Mes Offres
    [RelayCommand]
    public async Task ModifierPrixVenteAsync(Offre? offre)
    {
        var page = ObtenirPageActive();
        if (offre == null || page == null)
            return;

        // DisplayPromptAsync ouvre un champ numérique pré-rempli avec le prix actuel de l'offre
        string? saisie = await page.DisplayPromptAsync(
            "Modifier le prix de vente",
            $"Prix actuel : {offre.PrixReelFormate}\nNouveau prix souhaité ({offre.Devise}) pour {offre.Carte?.NomComplet ?? "votre carte"} :",
            "Enregistrer",
            "Annuler",
            placeholder: "Ex : 1850.00",
            initialValue: Math.Round(offre.Prix, 2).ToString("0.##", CultureInfo.InvariantCulture),
            keyboard: Keyboard.Numeric);

        if (string.IsNullOrWhiteSpace(saisie))
            return;

        string propre = saisie.Replace(" ", "").Replace(',', '.');
        if (!decimal.TryParse(propre, NumberStyles.Any, CultureInfo.InvariantCulture, out decimal nouveauPrix) || nouveauPrix <= 0m)
        {
            await page.DisplayAlertAsync("Prix invalide", "Veuillez saisir un montant strictement supérieur à zéro.", "OK");
            return;
        }

        try
        {
            await serviceApi.ModifierOffreAsync(offre.Identifiant, Math.Round(nouveauPrix, 2));
            Message = "Prix de l'offre mis à jour après confirmation du serveur.";
            await ChargerDonneesInterneAsync(forcerActualisation: true);
        }
        catch (LimitationDebitApiException ex429)
        {
            Message = $"⏸️ {ex429.Message}";
            await page.DisplayAlertAsync("Actualisation suspendue", Message, "OK");
        }
        catch (Exception ex)
        {
            Message = ex.Message;
            if (!serviceApi.EstEnPauseLimitation)
                await ChargerDonneesInterneAsync(forcerActualisation: true);
            await page.DisplayAlertAsync("Modification refusée", ex.Message, "OK");
        }
    }

    /// <summary>
    /// Demande confirmation puis retire une offre active du vendeur via DELETE /offers/{id} (EF032).
    /// Liée à : OrdresPage, IServiceAPI, ServiceAPI, Offre, LimitationDebitApiException.
    /// </summary>
    // [RelayCommand] relie le bouton "Retirer" dans l'onglet Mes Offres
    [RelayCommand]
    public async Task RetirerMaVenteAsync(Offre? offre)
    {
        if (offre == null)
            return;

        var page = ObtenirPageActive();
        if (page != null)
        {
            // DisplayAlertAsync fait confirmer le retrait avant l'appel DELETE sur le serveur
            bool confirmer = await page.DisplayAlertAsync(
                "Retirer l'offre",
                $"Confirmez-vous le retrait de votre offre sur {offre.Carte?.NomComplet} ({offre.PrixReelFormate}) ?",
                "Retirer",
                "Conserver");
            if (!confirmer)
                return;
        }

        try
        {
            await serviceApi.RetirerOffreAsync(offre.Identifiant);
            Message = "Offre retirée du marché.";
            await ChargerDonneesInterneAsync(forcerActualisation: true);
        }
        catch (LimitationDebitApiException ex429)
        {
            Message = $"⏸️ {ex429.Message}";
            if (page != null)
                await page.DisplayAlertAsync("Actualisation suspendue", Message, "OK");
        }
        catch (Exception ex)
        {
            Message = ex.Message;
            if (!serviceApi.EstEnPauseLimitation)
                await ChargerDonneesInterneAsync(forcerActualisation: true);
            if (page != null)
                await page.DisplayAlertAsync("Retrait refusé", ex.Message, "OK");
        }
    }

    /// <summary>
    /// Finalise l'achat immédiat d'une offre réservée via POST /orders/buy avant son expiration, avec confirmation utilisateur et clé d'idempotence (EF030, EF033, RM004, RM005, RM006).
    /// Liée à : OrdresPage, IServiceAPI, ServiceAPI, Offre, RecuTransaction, LimitationDebitApiException.
    /// </summary>
    // [RelayCommand] relie le bouton "Acheter maintenant" dans l'onglet Mes Réservations
    [RelayCommand]
    public async Task AcheterMaReservationAsync(Offre? offre)
    {
        if (offre == null)
            return;

        var page = ObtenirPageActive();
        if (offre.ReservationEstExpiree)
        {
            Message = "Cette réservation a expiré. Resynchronisation en cours...";
            if (!serviceApi.EstEnPauseLimitation)
                await ChargerDonneesInterneAsync(forcerActualisation: true);
            return;
        }

        if (page != null)
        {
            // DisplayAlertAsync affiche le récapitulatif avant de finaliser la transaction
            bool confirmer = await page.DisplayAlertAsync(
                "Confirmer l'achat réservé",
                $"Confirmez-vous l'acquisition immédiate de {offre.Carte?.NomComplet} ?\n\n• Vendeur : {offre.VendeurFormate}\n• Montant : {offre.PrixReelFormate}",
                "Confirmer l'achat",
                "Annuler");

            if (!confirmer)
                return;
        }

        if (!clesIdempotenceReservations.TryGetValue(offre.Identifiant, out string? cleIdempotence))
        {
            // Guid.NewGuid() crée une clé d'idempotence réutilisable si la requête doit être rejouée après coupure réseau
            cleIdempotence = Guid.NewGuid().ToString();
            clesIdempotenceReservations[offre.Identifiant] = cleIdempotence;
        }

        Message = TextesApplication.EtatOperationEnCours;
        try
        {
            RecuTransaction recu = await serviceApi.AcheterOffreAsync(offre.Identifiant, cleIdempotence);
            clesIdempotenceReservations.Remove(offre.Identifiant);
            Message = $"✅ Succès confirmé (Transaction #{recu.IdentifiantTransaction} · {recu.MontantFormate}).";
            await ChargerDonneesInterneAsync(forcerActualisation: true);

            if (page != null)
            {
                await page.DisplayAlertAsync(
                    "Reçu d'achat confirmé",
                    $"✅ Transaction #{recu.IdentifiantTransaction}\nMontant : {recu.MontantFormate}\nDate : {recu.DateLocaleFormatee}",
                    "OK");
            }
        }
        catch (LimitationDebitApiException ex429)
        {
            Message = $"⏸️ {ex429.Message} (clé d'idempotence conservée).";
            if (page != null)
                await page.DisplayAlertAsync("Actualisation suspendue", Message, "OK");
        }
        catch (Exception ex)
        {
            bool estInconnu =
                ex.Message.Contains("joindre le serveur", StringComparison.OrdinalIgnoreCase) ||
                ex.Message.Contains("temporairement indisponible", StringComparison.OrdinalIgnoreCase) ||
                ex.Message.Contains("résultat inconnu", StringComparison.OrdinalIgnoreCase) ||
                ex.Message.Contains("statut non final", StringComparison.OrdinalIgnoreCase);

            if (estInconnu)
            {
                Message = $"❓ Résultat inconnu : {ex.Message} Votre clé d'idempotence est conservée pour vérifier ou relancer sans double débit.";
            }
            else
            {
                Message = $"✕ Refus serveur : {ex.Message}";
                clesIdempotenceReservations.Remove(offre.Identifiant);
                if (!serviceApi.EstEnPauseLimitation)
                    await ChargerDonneesInterneAsync(forcerActualisation: true);
            }

            if (page != null)
            {
                string titre = estInconnu ? TextesApplication.TitreResultatInconnu : "Achat refusé";
                await page.DisplayAlertAsync(titre, Message, "OK");
            }
        }
    }

    /// <summary>
    /// Annule une réservation active via DELETE /reservations/{id} puis resynchronise la liste après validation du serveur (EF033).
    /// Liée à : OrdresPage, IServiceAPI, ServiceAPI, Offre, LimitationDebitApiException.
    /// </summary>
    // [RelayCommand] associe le bouton d'annulation d'une réservation
    [RelayCommand]
    public async Task AnnulerMaReservationAsync(Offre? offre)
    {
        if (offre == null)
            return;

        string idCible = !string.IsNullOrWhiteSpace(offre.IdentifiantReservation)
            ? offre.IdentifiantReservation!
            : offre.Identifiant;

        try
        {
            await serviceApi.AnnulerReservationAsync(idCible);
            Message = "Réservation annulée et offre libérée sur le serveur.";
            await ChargerDonneesInterneAsync(forcerActualisation: true);
        }
        catch (LimitationDebitApiException ex429)
        {
            Message = $"⏸️ {ex429.Message}";
        }
        catch (Exception ex)
        {
            Message = ex.Message;
            if (!serviceApi.EstEnPauseLimitation)
                await ChargerDonneesInterneAsync(forcerActualisation: true);
            var page = ObtenirPageActive();
            if (page != null)
                await page.DisplayAlertAsync("Annulation refusée", ex.Message, "OK");
        }
    }

    /// <summary>
    /// Affiche un menu de choix natif pour demander la durée de validité d'un ordre automatique (24 h, 7 jours ou 30 jours) et retourne la date d'expiration en UTC.
    /// Liée à : OrdresPage, OrdreConditionnel.
    /// </summary>
    private static async Task<DateTime?> DemanderValiditeOrdreUtcAsync(Page page)
    {
        // DisplayActionSheetAsync affiche une feuille de choix native dans MAUI
        string choixValidite = await page.DisplayActionSheetAsync(
            "Durée de validité de l'ordre automatique :",
            "Annuler",
            null,
            "24 heures",
            "7 jours",
            "30 jours");

        if (string.IsNullOrWhiteSpace(choixValidite) || choixValidite == "Annuler")
            return null;

        if (choixValidite == "24 heures")
            return DateTime.UtcNow.AddDays(1);
        if (choixValidite == "30 jours")
            return DateTime.UtcNow.AddDays(30);
        return DateTime.UtcNow.AddDays(7);
    }

    /// <summary>
    /// Guide le joueur (recherche dans le catalogue, choix de la voiture, seuil maximum et durée) pour créer un ordre d'achat automatique sur le serveur via POST /conditional-orders (EF040, RM007, REC09).
    /// Liée à : OrdresPage, IServiceAPI, ServiceAPI, Carte, OrdreConditionnel.
    /// </summary>
    // [RelayCommand] relie le bouton "+ Ordre d'achat auto" de la vue
    [RelayCommand]
    public async Task CreerOrdreAchatAutoAsync()
    {
        var page = ObtenirPageActive();
        if (page == null)
            return;

        // DisplayPromptAsync demande le nom de la marque ou du modèle à rechercher
        string? terme = await page.DisplayPromptAsync(
            "Ordre d'achat automatique",
            "Saisissez la marque ou le modèle recherché :",
            "Rechercher",
            "Annuler",
            placeholder: "Ex : Porsche, Ferrari, Supra...");

        if (string.IsNullOrWhiteSpace(terme))
            return;

        List<Carte> resultats;
        try
        {
            resultats = await serviceApi.RecupererCatalogueAsync(terme.Trim());
        }
        catch (Exception ex)
        {
            await page.DisplayAlertAsync("Catalogue indisponible", ex.Message, "OK");
            return;
        }

        if (resultats.Count == 0)
        {
            await page.DisplayAlertAsync("Aucun résultat", "Aucune carte officielle ne correspond à cette recherche.", "OK");
            return;
        }

        // Requête LINQ Take / Select : prépare jusqu'à 6 propositions lisibles pour la feuille de choix
        var premiersChoix = resultats.Take(6).ToList();
        var libelles = premiersChoix.Select(c => $"{c.NomComplet} ({c.PrixReelFormate})").ToArray();
        string choix = await page.DisplayActionSheetAsync("Choisissez la carte cible :", "Annuler", null, libelles);
        if (string.IsNullOrWhiteSpace(choix) || choix == "Annuler")
            return;

        int indexChoisi = Array.IndexOf(libelles, choix);
        if (indexChoisi < 0)
            return;

        Carte carteChoisie = premiersChoix[indexChoisi];
        string? texteSeuil = await page.DisplayPromptAsync(
            $"Seuil maximum d'achat ({carteChoisie.DeviseCours})",
            $"Cours actuel de {carteChoisie.NomComplet} : {carteChoisie.PrixReelFormate}.\nÀ quel prix maximum souhaitez-vous déclencher l'achat côté serveur ?",
            "Continuer",
            "Annuler",
            placeholder: "Ex : 1500.00",
            keyboard: Keyboard.Numeric);

        if (string.IsNullOrWhiteSpace(texteSeuil))
            return;

        string propre = texteSeuil.Replace(" ", "").Replace(',', '.');
        if (!decimal.TryParse(propre, NumberStyles.Any, CultureInfo.InvariantCulture, out decimal seuilPrix) || seuilPrix <= 0m)
        {
            await page.DisplayAlertAsync("Seuil invalide", "Veuillez saisir un montant strictement supérieur à zéro.", "OK");
            return;
        }

        DateTime? dateExpirationUtc = await DemanderValiditeOrdreUtcAsync(page);
        if (!dateExpirationUtc.HasValue)
            return;

        try
        {
            await EnregistrerOrdreConditionnelDirectAsync("buy", carteChoisie, Math.Round(seuilPrix, 2), null, 1, dateExpirationUtc.Value);
            await page.DisplayAlertAsync(
                "Ordre enregistré sur le serveur",
                $"✅ Votre ordre d'achat automatique sur {carteChoisie.NomComplet} (cours ≤ {Carte.FormaterMontant(seuilPrix, carteChoisie.DeviseCours)}) est actif.",
                "OK");
        }
        catch (Exception ex)
        {
            await page.DisplayAlertAsync("Création refusée", ex.Message, "OK");
        }
    }

    /// <summary>
    /// Guide le joueur (sélection d'un exemplaire libre du portefeuille, seuil minimum et durée) pour créer un ordre de vente automatique via POST /conditional-orders (EF041, RM003, RM007).
    /// Liée à : OrdresPage, IServiceAPI, ServiceAPI, Portefeuille, CartePossedee, OrdreConditionnel.
    /// </summary>
    // [RelayCommand] relie le bouton "+ Ordre de vente auto" de la vue
    [RelayCommand]
    public async Task CreerOrdreVenteAutoAsync()
    {
        var page = ObtenirPageActive();
        if (page == null)
            return;

        Portefeuille portefeuille;
        try
        {
            portefeuille = await serviceApi.RecupererPortefeuilleAsync();
        }
        catch (Exception ex)
        {
            await page.DisplayAlertAsync("Portefeuille indisponible", ex.Message, "OK");
            return;
        }

        // Requête LINQ : filtre les exemplaires possédés qui ne sont pas déjà bloqués dans une offre ou un autre ordre
        var eligibles = portefeuille.CartesPossedees
            .Where(c => !c.EstEngageeDansOperation)
            .ToList();

        if (eligibles.Count == 0)
        {
            await page.DisplayAlertAsync(
                "Aucun exemplaire éligible",
                "Vous ne possédez aucun exemplaire libre dans votre portefeuille (les exemplaires déjà engagés sur le marché ne sont pas éligibles).",
                "OK");
            return;
        }

        var choixCartes = eligibles.Take(8).ToList();
        var libelles = choixCartes.Select(c => $"{c.Carte.NomComplet} (Cours : {c.ValeurActuelleFormatee})").ToArray();
        string choix = await page.DisplayActionSheetAsync("Choisissez l'exemplaire à vendre sous condition :", "Annuler", null, libelles);
        if (string.IsNullOrWhiteSpace(choix) || choix == "Annuler")
            return;

        int indexCarte = Array.IndexOf(libelles, choix);
        if (indexCarte < 0)
            return;

        CartePossedee exemplaire = choixCartes[indexCarte];
        string? texteSeuil = await page.DisplayPromptAsync(
            $"Seuil minimum de vente ({exemplaire.Devise})",
            $"Cours actuel de {exemplaire.Carte.NomComplet} : {exemplaire.ValeurActuelleFormatee}.\nÀ partir de quel cours souhaitez-vous déclencher la vente côté serveur ?",
            "Continuer",
            "Annuler",
            placeholder: "Ex : 3200.00",
            keyboard: Keyboard.Numeric);

        if (string.IsNullOrWhiteSpace(texteSeuil))
            return;

        string propre = texteSeuil.Replace(" ", "").Replace(',', '.');
        if (!decimal.TryParse(propre, NumberStyles.Any, CultureInfo.InvariantCulture, out decimal seuilPrix) || seuilPrix <= 0m)
        {
            await page.DisplayAlertAsync("Seuil invalide", "Veuillez saisir un montant strictement supérieur à zéro.", "OK");
            return;
        }

        DateTime? dateExpirationUtc = await DemanderValiditeOrdreUtcAsync(page);
        if (!dateExpirationUtc.HasValue)
            return;

        try
        {
            string idExemplaire = exemplaire.IdentifiantExemplaire ?? exemplaire.Identifiant;
            await EnregistrerOrdreConditionnelDirectAsync("sell", exemplaire.Carte, Math.Round(seuilPrix, 2), idExemplaire, 1, dateExpirationUtc.Value);
            await page.DisplayAlertAsync(
                "Ordre enregistré sur le serveur",
                $"✅ Votre ordre de vente automatique sur {exemplaire.Carte.NomComplet} (cours ≥ {Carte.FormaterMontant(seuilPrix, exemplaire.Devise)}) est actif.",
                "OK");
        }
        catch (Exception ex)
        {
            await page.DisplayAlertAsync("Création refusée", ex.Message, "OK");
        }
    }

    /// <summary>
    /// Envoie la création d'un ordre conditionnel (achat ou vente) au serveur puis bascule sur l'onglet Ordres Auto en rechargeant la liste (REC09).
    /// Liée à : OrdresPage, IServiceAPI, ServiceAPI, Carte, OrdreConditionnel.
    /// </summary>
    public async Task<OrdreConditionnel> EnregistrerOrdreConditionnelDirectAsync(
        string typeOrdre,
        Carte carte,
        decimal seuilPrix,
        string? identifiantExemplaire = null,
        int quantite = 1,
        DateTime? dateExpirationUtc = null)
    {
        OrdreConditionnel cree = await serviceApi.CreerOrdreConditionnelAsync(
            typeOrdre,
            carte,
            seuilPrix,
            identifiantExemplaire,
            quantite,
            dateExpirationUtc);

        OngletActifIndex = 2;
        await ChargerDonneesInterneAsync(forcerActualisation: true);
        Message = $"Ordre automatique créé (#{cree.Identifiant}) et pris en charge par le serveur.";
        return cree;
    }

    /// <summary>
    /// Demande un nouveau seuil de déclenchement à l'utilisateur puis appelle la mise à jour serveur PATCH /conditional-orders/{id} (EF043, REC10).
    /// Liée à : OrdresPage, IServiceAPI, OrdreConditionnel.
    /// </summary>
    // [RelayCommand] relie le bouton "Modifier seuil" d'un ordre automatique
    [RelayCommand]
    public async Task ModifierSeuilOrdreAutoAsync(OrdreConditionnel? ordre)
    {
        var page = ObtenirPageActive();
        if (ordre == null || page == null)
            return;

        string? saisie = await page.DisplayPromptAsync(
            $"Modifier le seuil ({ordre.Devise})",
            $"Nouveau seuil déclencheur pour {ordre.NomCarteAffichee} :",
            "Enregistrer",
            "Annuler",
            initialValue: Math.Round(ordre.SeuilPrix, 2).ToString("0.##", CultureInfo.InvariantCulture),
            keyboard: Keyboard.Numeric);

        if (string.IsNullOrWhiteSpace(saisie))
            return;

        string propre = saisie.Replace(" ", "").Replace(',', '.');
        if (!decimal.TryParse(propre, NumberStyles.Any, CultureInfo.InvariantCulture, out decimal nouveauSeuil) || nouveauSeuil <= 0m)
        {
            await page.DisplayAlertAsync("Seuil invalide", "Veuillez saisir un montant strictement supérieur à zéro.", "OK");
            return;
        }

        await ModifierSeuilOrdreDirectAsync(ordre, Math.Round(nouveauSeuil, 2), page);
    }

    /// <summary>
    /// Envoie la modification du seuil d'un ordre conditionnel au serveur et resynchronise immédiatement la liste en cas de succès ou de conflit 409.
    /// Liée à : OrdresPage, IServiceAPI, ServiceAPI, OrdreConditionnel, LimitationDebitApiException.
    /// </summary>
    public async Task ModifierSeuilOrdreDirectAsync(OrdreConditionnel ordre, decimal nouveauSeuil, Page? page = null)
    {
        try
        {
            await serviceApi.ModifierOrdreConditionnelAsync(ordre.Identifiant, nouveauSeuil, ordre.DateExpiration?.UtcDateTime);
            Message = "Seuil de l'ordre automatique mis à jour sur le serveur.";
            await ChargerDonneesInterneAsync(forcerActualisation: true);
        }
        catch (LimitationDebitApiException ex429)
        {
            Message = $"⏸️ {ex429.Message}";
            if (page != null)
                await page.DisplayAlertAsync("Actualisation suspendue", Message, "OK");
        }
        catch (Exception ex)
        {
            // REC10 : resynchronise immédiatement l'état réel de l'ordre si le serveur signale qu'il vient d'être exécuté
            Message = ex.Message;
            if (!serviceApi.EstEnPauseLimitation)
                await ChargerDonneesInterneAsync(forcerActualisation: true);
            if (page != null)
                await page.DisplayAlertAsync("Modification refusée", ex.Message, "OK");
        }
    }

    /// <summary>
    /// Demande confirmation puis annule un ordre automatique actif via DELETE /conditional-orders/{id}, avec resynchronisation propre en cas de conflit 409 (EF043, REC10).
    /// Liée à : OrdresPage, IServiceAPI, ServiceAPI, OrdreConditionnel, LimitationDebitApiException.
    /// </summary>
    // === [9b] ORDRES CONDITIONNELS : ANNULATION & CONFLIT 409 ORDRE DEJA EXECUTE (Maxime) ===
    // [RelayCommand] associe le bouton d'annulation d'un ordre automatique
    [RelayCommand]
    public async Task AnnulerOrdreAutoAsync(OrdreConditionnel? ordre)
    {
        // Si aucun ordre n'est fourni, "return;" sort tout de suite de la méthode
        if (ordre == null)
            return;

        var page = ObtenirPageActive();
        if (page != null)
        {
            // DisplayAlertAsync fait confirmer l'annulation avant de supprimer l'ordre côté serveur
            bool confirmer = await page.DisplayAlertAsync(
                "Annuler l'ordre automatique",
                $"Confirmez-vous l'annulation de votre ordre sur {ordre.NomCarteAffichee} ({ordre.SeuilCompletFormate}) ?",
                "Annuler l'ordre",
                "Conserver");

            // Si l'utilisateur choisit de conserver son ordre, "return;" stoppe ici sans appel API
            if (!confirmer)
                return;
        }

        try
        {
            await serviceApi.AnnulerOrdreConditionnelAsync(ordre.Identifiant);
            Message = "Ordre automatique annulé sur le serveur.";
            await ChargerDonneesInterneAsync(forcerActualisation: true);
        }
        catch (LimitationDebitApiException ex429)
        {
            Message = $"⏸️ {ex429.Message}";
            if (page != null)
                await page.DisplayAlertAsync("Actualisation suspendue", Message, "OK");
        }
        catch (Exception ex)
        {
            // REC10 : si le serveur vient d'exécuter l'ordre juste avant notre clic (erreur 409), on recharge immédiatement pour afficher "EXÉCUTÉ"
            Message = ex.Message;
            if (!serviceApi.EstEnPauseLimitation)
                await ChargerDonneesInterneAsync(forcerActualisation: true);
            if (page != null)
                await page.DisplayAlertAsync("Annulation impossible", ex.Message, "OK");
        }
    }

    /// <summary>
    /// Méthode partielle appelée automatiquement lorsque le numéro de page saisi change afin d'actualiser la tranche affichée si le numéro est valide.
    /// Liée à : OrdresPage.
    /// </summary>
    partial void OnSaisiePageChanged(string value)
    {
        if (int.TryParse(value?.Trim(), out int numeroPage))
        {
            if (numeroPage >= 1 && numeroPage <= NombreTotalPages && numeroPage != PageActuelle)
            {
                PageActuelle = numeroPage;
                MettreAJourPageOrdres();
            }
        }
    }

    /// <summary>
    /// Valide la page saisie dans le champ de pagination en la bornant dans l'intervalle autorisé puis rafraîchit la liste affichée.
    /// Liée à : OrdresPage.
    /// </summary>
    // [RelayCommand] relie la validation du champ texte de page
    [RelayCommand]
    public void AllerAPage()
    {
        if (int.TryParse(SaisiePage?.Trim(), out int numeroPage))
        {
            // Math.Clamp empêche d'aller avant la page 1 ou au-delà de NombreTotalPages
            PageActuelle = Math.Clamp(numeroPage, 1, NombreTotalPages);
            SaisiePage = PageActuelle.ToString();
            MettreAJourPageOrdres();
        }
        else
        {
            SaisiePage = PageActuelle.ToString();
        }
    }

    /// <summary>
    /// Calcule le nombre de pages selon l'onglet actif (ventes, réservations ou ordres automatiques) et extrait les 14 éléments de la page courante.
    /// Liée à : OrdresPage, Offre, OrdreConditionnel.
    /// </summary>
    private void MettreAJourPageOrdres()
    {
        int totalElements = OngletActifIndex == 0
            ? toutesMesVentes.Count
            : (OngletActifIndex == 1 ? toutesMesReservations.Count : tousMesOrdresAuto.Count);

        NombreTotalPages = totalElements == 0 ? 1 : (int)Math.Ceiling((double)totalElements / TaillePage);
        if (PageActuelle > NombreTotalPages)
            PageActuelle = NombreTotalPages;

        int indexDepart = (PageActuelle - 1) * TaillePage;
        // Requêtes LINQ Skip / Take : découpent chaque liste en pages de 14 éléments maximum
        var ventesPage = toutesMesVentes.Skip(indexDepart).Take(TaillePage).ToList();
        var reservationsPage = toutesMesReservations.Skip(indexDepart).Take(TaillePage).ToList();

        foreach (var v in ventesPage)
            v.ActualiserAffichageOffre();
        foreach (var r in reservationsPage)
            r.ActualiserAffichageOffre();

        MesVentes = new ObservableCollection<Offre>(ventesPage);
        MesReservations = new ObservableCollection<Offre>(reservationsPage);
        MesOrdresAuto = new ObservableCollection<OrdreConditionnel>(tousMesOrdresAuto.Skip(indexDepart).Take(TaillePage));
    }

    /// <summary>
    /// Avance d'une page dans l'onglet actif si la dernière page n'est pas encore atteinte.
    /// Liée à : OrdresPage.
    /// </summary>
    // [RelayCommand] associe le bouton "Page suivante"
    [RelayCommand]
    public void PageSuivante()
    {
        if (PageActuelle < NombreTotalPages)
        {
            PageActuelle += 1;
            SaisiePage = PageActuelle.ToString();
            MettreAJourPageOrdres();
        }
    }

    /// <summary>
    /// Revient à la page précédente dans l'onglet actif si l'utilisateur n'est pas déjà sur la page 1.
    /// Liée à : OrdresPage.
    /// </summary>
    // [RelayCommand] associe le bouton "Page précédente"
    [RelayCommand]
    public void PagePrecedente()
    {
        if (PageActuelle > 1)
        {
            PageActuelle -= 1;
            SaisiePage = PageActuelle.ToString();
            MettreAJourPageOrdres();
        }
    }

    /// <summary>
    /// Bascule entre les trois sous-onglets de la page (0 = Mes Offres, 1 = Mes Réservations, 2 = Ordres Auto) en revenant en page 1.
    /// Liée à : OrdresPage.
    /// </summary>
    // [RelayCommand] relie les boutons d'onglets internes dans le XAML
    [RelayCommand]
    public void ChangerOnglet(string? texteIndex)
    {
        if (int.TryParse(texteIndex, out int index))
        {
            OngletActifIndex = index;
            PageActuelle = 1;
            SaisiePage = "1";
            MettreAJourPageOrdres();
        }
    }

    /// <summary>
    /// Ouvre la fiche détaillée du véhicule correspondant à une offre ou une réservation sélectionnée.
    /// Liée à : OrdresPage, FicheCartePage, FicheCarteVueModele, Offre, Carte.
    /// </summary>
    // [RelayCommand] déclenche la navigation vers FicheCartePage au clic sur une offre
    [RelayCommand]
    public async Task VoirDetailsCarteAsync(Offre? offre)
    {
        if (offre?.Carte == null)
            return;

        if (Shell.Current != null)
        {
            var parametres = new Dictionary<string, object>
            {
                { "carte", offre.Carte },
                { "id", offre.Carte.Identifiant }
            };
            // Shell.Current.GoToAsync ouvre FicheCartePage avec la carte et son identifiant en paramètres
            await Shell.Current.GoToAsync(nameof(FicheCartePage), parametres);
        }
    }

    #endregion
}
