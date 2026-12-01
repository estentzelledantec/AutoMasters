using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Maui.Controls;
using AutoMasters.Modeles;
using AutoMasters.Services;
using AutoMasters.Vues;

namespace AutoMasters.VuesModeles;

/// <summary>
/// ViewModel de la page Mes Ordres : offres de vente actives, réservations temporaires et ordres conditionnels gérés par le serveur (EF032, EF033, EF040 à EF044, RM004, RM007, RM008, REC08 à REC10)
/// </summary>
public partial class OrdresVueModele : ObservableObject
{
    #region Attributs

    private readonly IServiceAPI serviceApi;
    private readonly Dictionary<string, string> clesIdempotenceReservations = new(StringComparer.OrdinalIgnoreCase);
    private bool minuteurOrdresActif;
    private bool rechargementEnAttente;
    private bool resynchronisationExpirationEnCours;
    private List<Offre> toutesMesVentes = new();
    private List<Offre> toutesMesReservations = new();
    private List<OrdreConditionnel> tousMesOrdresAuto = new();

    public const int TaillePage = 14;

    [ObservableProperty]
    private ObservableCollection<Offre> mesVentes = new();

    [ObservableProperty]
    private ObservableCollection<Offre> mesReservations = new();

    [ObservableProperty]
    private ObservableCollection<OrdreConditionnel> mesOrdresAuto = new();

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
    [NotifyPropertyChangedFor(nameof(AUnMessage))]
    private string message = "";

    #endregion

    #region Constructeurs

    public OrdresVueModele() : this(ServiceAPI.Instance)
    {
    }

    public OrdresVueModele(IServiceAPI? serviceApi, bool chargerAuDemarrage = true)
    {
        this.serviceApi = serviceApi ?? ServiceAPI.Instance;
        this.serviceApi.DonneesMarcheModifiees += () => _ = ChargerDonneesAsync();

        if (chargerAuDemarrage)
        {
            _ = ChargerDonneesAsync();
        }

        DemarrerMinuteurOrdres();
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

    /// <summary>
    /// RM004 et REC08 : actualise chaque seconde le délai restant sur les réservations et resynchronise à l'expiration
    /// </summary>
    private void DemarrerMinuteurOrdres()
    {
        if (minuteurOrdresActif || Application.Current == null)
            return;

        minuteurOrdresActif = true;
        _ = Task.Run(async () =>
        {
            while (minuteurOrdresActif)
            {
                await Task.Delay(1000);
                try
                {
                    if (Application.Current?.Dispatcher != null)
                    {
                        Application.Current.Dispatcher.Dispatch(VerifierCompteursReservations);
                    }
                }
                catch
                {
                    // Ignore les accès concurrents pendant un rafraîchissement
                }
            }
        });
    }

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

        if (expirationDetectee && !resynchronisationExpirationEnCours)
        {
            resynchronisationExpirationEnCours = true;
            _ = ResynchroniserApresExpirationAsync();
        }
    }

    private async Task ResynchroniserApresExpirationAsync()
    {
        try
        {
            await ChargerDonneesAsync();
        }
        finally
        {
            resynchronisationExpirationEnCours = false;
        }
    }

    /// <summary>
    /// Synchronise les offres du vendeur, les réservations actives de l'acheteur et les ordres conditionnels serveur
    /// </summary>
    [RelayCommand]
    public async Task ChargerDonneesAsync()
    {
        if (EstOccupe)
        {
            rechargementEnAttente = true;
            return;
        }

        EstOccupe = true;
        rechargementEnAttente = false;

        try
        {
            var toutesLesOffres = await serviceApi.RecupererOffresAsync();

            toutesMesVentes = toutesLesOffres
                .Where(o => o.EstMonOffre &&
                    (string.Equals(o.Statut, "active", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(o.Statut, "reserved", StringComparison.OrdinalIgnoreCase)))
                .ToList();

            toutesMesReservations = toutesLesOffres
                .Where(o => o.EstReserveeParMoi)
                .ToList();

            // RM007 et RM008 : lecture directe de GET /conditional-orders sans aucun moteur d'exécution local
            tousMesOrdresAuto = await serviceApi.RecupererOrdresConditionnelsAsync();

            PageActuelle = 1;
            SaisiePage = "1";
            MettreAJourPageOrdres();
        }
        catch (Exception ex)
        {
            Message = $"Impossible de synchroniser vos ordres : {ex.Message}";
        }
        finally
        {
            EstOccupe = false;
            if (rechargementEnAttente)
            {
                rechargementEnAttente = false;
                _ = ChargerDonneesAsync();
            }
        }
    }

    private static Page? ObtenirPageActive()
    {
        return Application.Current?.Windows.Count > 0 ? Application.Current.Windows[0].Page : null;
    }

    /// <summary>
    /// Modifie le prix d'une offre active du vendeur via PATCH /offers/{id} (EF032)
    /// </summary>
    [RelayCommand]
    public async Task ModifierPrixVenteAsync(Offre? offre)
    {
        var page = ObtenirPageActive();
        if (offre == null || page == null)
            return;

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
            await ChargerDonneesAsync();
        }
        catch (Exception ex)
        {
            Message = ex.Message;
            await ChargerDonneesAsync();
            await page.DisplayAlertAsync("Modification refusée", ex.Message, "OK");
        }
    }

    /// <summary>
    /// Retire une offre active du vendeur via DELETE /offers/{id} (EF032)
    /// </summary>
    [RelayCommand]
    public async Task RetirerMaVenteAsync(Offre? offre)
    {
        if (offre == null)
            return;

        var page = ObtenirPageActive();
        if (page != null)
        {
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
            await ChargerDonneesAsync();
        }
        catch (Exception ex)
        {
            Message = ex.Message;
            await ChargerDonneesAsync();
            if (page != null)
                await page.DisplayAlertAsync("Retrait refusé", ex.Message, "OK");
        }
    }

    /// <summary>
    /// Finalise l'achat immédiat d'une offre réservée via POST /orders/buy avant expiration (EF030, EF033, RM004, RM005, RM006)
    /// </summary>
    [RelayCommand]
    public async Task AcheterMaReservationAsync(Offre? offre)
    {
        if (offre == null)
            return;

        var page = ObtenirPageActive();
        if (offre.ReservationEstExpiree)
        {
            Message = "Cette réservation a expiré. Resynchronisation en cours...";
            await ChargerDonneesAsync();
            return;
        }

        if (page != null)
        {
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
            cleIdempotence = Guid.NewGuid().ToString();
            clesIdempotenceReservations[offre.Identifiant] = cleIdempotence;
        }

        try
        {
            RecuTransaction recu = await serviceApi.AcheterOffreAsync(offre.Identifiant, cleIdempotence);
            clesIdempotenceReservations.Remove(offre.Identifiant);
            Message = $"Achat réservé confirmé (Transaction #{recu.IdentifiantTransaction} · {recu.MontantFormate}).";
            await ChargerDonneesAsync();

            if (page != null)
            {
                await page.DisplayAlertAsync(
                    "Reçu d'achat confirmé",
                    $"✅ Transaction #{recu.IdentifiantTransaction}\nMontant : {recu.MontantFormate}\nDate : {recu.DateLocaleFormatee}",
                    "OK");
            }
        }
        catch (Exception ex)
        {
            Message = ex.Message;
            await ChargerDonneesAsync();
            if (page != null)
                await page.DisplayAlertAsync("Achat refusé", ex.Message, "OK");
        }
    }

    /// <summary>
    /// Annule une réservation active via DELETE /reservations/{id} uniquement après validation du serveur (EF033)
    /// </summary>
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
            await ChargerDonneesAsync();
        }
        catch (Exception ex)
        {
            Message = ex.Message;
            await ChargerDonneesAsync();
            var page = ObtenirPageActive();
            if (page != null)
                await page.DisplayAlertAsync("Annulation refusée", ex.Message, "OK");
        }
    }

    private static async Task<DateTime?> DemanderValiditeOrdreUtcAsync(Page page)
    {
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
    /// Crée un ordre d'achat automatique sur le serveur via POST /conditional-orders (EF040, RM007, REC09)
    /// </summary>
    [RelayCommand]
    public async Task CreerOrdreAchatAutoAsync()
    {
        var page = ObtenirPageActive();
        if (page == null)
            return;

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
    /// Crée un ordre de vente automatique sur un exemplaire possédé éligible via POST /conditional-orders (EF041, RM003, RM007)
    /// </summary>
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
    /// Méthode directe utilisée par les commandes UI et les tests automatisés pour créer un ordre serveur et rafraîchir l'onglet (REC09)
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
        await ChargerDonneesAsync();
        Message = $"Ordre automatique créé (#{cree.Identifiant}) et pris en charge par le serveur.";
        return cree;
    }

    /// <summary>
    /// Modifie le seuil d'un ordre actif via PATCH /conditional-orders/{id} avec resynchronisation en cas de conflit 409 (EF043, REC10)
    /// </summary>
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

    public async Task ModifierSeuilOrdreDirectAsync(OrdreConditionnel ordre, decimal nouveauSeuil, Page? page = null)
    {
        try
        {
            await serviceApi.ModifierOrdreConditionnelAsync(ordre.Identifiant, nouveauSeuil, ordre.DateExpiration?.UtcDateTime);
            Message = "Seuil de l'ordre automatique mis à jour sur le serveur.";
            await ChargerDonneesAsync();
        }
        catch (Exception ex)
        {
            // REC10 : resynchronise immédiatement l'état réel de l'ordre si le serveur signale qu'il vient d'être exécuté
            Message = ex.Message;
            await ChargerDonneesAsync();
            if (page != null)
                await page.DisplayAlertAsync("Modification refusée", ex.Message, "OK");
        }
    }

    /// <summary>
    /// Annule un ordre actif via DELETE /conditional-orders/{id} et resynchronise proprement en cas d'exécution concurrente 409 (EF043, REC10)
    /// </summary>
    [RelayCommand]
    public async Task AnnulerOrdreAutoAsync(OrdreConditionnel? ordre)
    {
        if (ordre == null)
            return;

        var page = ObtenirPageActive();
        if (page != null)
        {
            bool confirmer = await page.DisplayAlertAsync(
                "Annuler l'ordre automatique",
                $"Confirmez-vous l'annulation de votre ordre sur {ordre.NomCarteAffichee} ({ordre.SeuilCompletFormate}) ?",
                "Annuler l'ordre",
                "Conserver");

            if (!confirmer)
                return;
        }

        try
        {
            await serviceApi.AnnulerOrdreConditionnelAsync(ordre.Identifiant);
            Message = "Ordre automatique annulé sur le serveur.";
            await ChargerDonneesAsync();
        }
        catch (Exception ex)
        {
            // REC10 : si l'ordre s'est exécuté juste avant l'annulation (409), on recharge immédiatement son statut réel sans corruption locale
            Message = ex.Message;
            await ChargerDonneesAsync();
            if (page != null)
                await page.DisplayAlertAsync("Annulation impossible", ex.Message, "OK");
        }
    }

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

    [RelayCommand]
    public void AllerAPage()
    {
        if (int.TryParse(SaisiePage?.Trim(), out int numeroPage))
        {
            PageActuelle = Math.Clamp(numeroPage, 1, NombreTotalPages);
            SaisiePage = PageActuelle.ToString();
            MettreAJourPageOrdres();
        }
        else
        {
            SaisiePage = PageActuelle.ToString();
        }
    }

    private void MettreAJourPageOrdres()
    {
        int totalElements = OngletActifIndex == 0
            ? toutesMesVentes.Count
            : (OngletActifIndex == 1 ? toutesMesReservations.Count : tousMesOrdresAuto.Count);

        NombreTotalPages = totalElements == 0 ? 1 : (int)Math.Ceiling((double)totalElements / TaillePage);
        if (PageActuelle > NombreTotalPages)
            PageActuelle = NombreTotalPages;

        int indexDepart = (PageActuelle - 1) * TaillePage;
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
            await Shell.Current.GoToAsync(nameof(FicheCartePage), parametres);
        }
    }

    #endregion
}
