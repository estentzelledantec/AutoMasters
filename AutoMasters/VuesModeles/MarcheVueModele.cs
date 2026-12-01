using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using AutoMasters.Modeles;
using AutoMasters.Services;
using AutoMasters.Vues;
using Microsoft.Maui.Controls;

namespace AutoMasters.VuesModeles;

/// <summary>
/// ViewModel de la place de marché : achat immédiat idempotent, réservations temporaires et gestion des offres (EF030 à EF034, RM004 à RM006, REC05 à REC08)
/// </summary>
[QueryProperty(nameof(TexteRecherche), "recherche")]
[QueryProperty(nameof(IdentifiantCarteFiltre), "identifiantCarte")]
public partial class MarcheVueModele : ObservableObject
{
    #region Attributs

    private readonly IServiceAPI serviceApi;
    private readonly Dictionary<string, string> clesIdempotenceParOffre = new(StringComparer.OrdinalIgnoreCase);
    private bool minuteurReservationsActif;
    private bool rechargementEnAttente;
    private bool resynchronisationExpirationEnCours;
    private ObservableCollection<Offre> listeBruteOffres = new ObservableCollection<Offre>();
    private List<Offre> offresFiltreesCompletes = new List<Offre>();

    public const int TaillePage = 14;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Offres))]
    private ObservableCollection<Offre> offresFiltrees = new ObservableCollection<Offre>();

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
    private string texteRecherche = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AFiltreCarteSpecifique))]
    private string identifiantCarteFiltre = "";

    [ObservableProperty]
    private string filtreRarete = "TOUTES";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LibelleOffresActives))]
    private int nombreOffresActives;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SoldeFormate))]
    [NotifyPropertyChangedFor(nameof(SoldeCompletFormate))]
    private decimal soldeUtilisateur;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SoldeFormate))]
    [NotifyPropertyChangedFor(nameof(SoldeCompletFormate))]
    private string devisePortefeuille = "EUR";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AUnMessage))]
    private string message = "";

    [ObservableProperty]
    private RecuTransaction? dernierRecuTransaction;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LibelleFluxDirect))]
    private bool estEnDirect = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EstDisponible))]
    private bool estOccupe;

    #endregion

    #region Constructeurs

    public MarcheVueModele() : this(ServiceAPI.Instance)
    {
    }

    public MarcheVueModele(IServiceAPI? serviceApi, bool chargerAuDemarrage = true)
    {
        this.serviceApi = serviceApi ?? ServiceAPI.Instance;
        EstEnDirect = this.serviceApi.EstConnexionEnDirect;

        this.serviceApi.DonneesMarcheModifiees += () =>
        {
            EstEnDirect = this.serviceApi.EstConnexionEnDirect;
            _ = ChargerOffresAsync();
        };

        if (chargerAuDemarrage)
        {
            _ = ChargerOffresAsync();
        }

        DemarrerMinuteurReservations();
    }

    #endregion

    #region Getter/Setter

    public bool EstDisponible => !EstOccupe;

    public bool AUnMessage => !string.IsNullOrWhiteSpace(Message);

    public bool AFiltreCarteSpecifique => !string.IsNullOrWhiteSpace(IdentifiantCarteFiltre);

    public ObservableCollection<Offre> Offres => OffresFiltrees;

    public string SoldeFormate => Carte.FormaterMontant(SoldeUtilisateur, DevisePortefeuille);

    public string SoldeCompletFormate => $"Solde : {SoldeFormate}";

    public string LibelleOffresActives => NombreOffresActives <= 1
        ? $"{NombreOffresActives} offre disponible sur le marché"
        : $"{NombreOffresActives} offres disponibles sur le marché";

    public string LibelleFluxDirect => EstEnDirect ? "EN DIRECT" : "HORS LIGNE";

    public bool PeutAllerPagePrecedente => PageActuelle > 1;

    public bool PeutAllerPageSuivante => PageActuelle < NombreTotalPages;

    public bool AfficherPagination => NombreTotalPages > 1;

    public string LibellePagination => $"Page {PageActuelle} / {NombreTotalPages}";

    #endregion

    #region Methodes

    /// <summary>
    /// RM004 et REC08 : actualise chaque seconde le compte à rebours des réservations et resynchronise dès qu'une réservation expire
    /// </summary>
    private void DemarrerMinuteurReservations()
    {
        if (minuteurReservationsActif || Application.Current == null)
            return;

        minuteurReservationsActif = true;
        _ = Task.Run(async () =>
        {
            while (minuteurReservationsActif)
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
                    // Continue le suivi en arrière-plan
                }
            }
        });
    }

    /// <summary>
    /// Méthode publique appelable aussi par les tests automatisés pour vérifier la réaction immédiate à l'expiration d'une réservation (REC08)
    /// </summary>
    public void VerifierCompteursReservations()
    {
        bool expirationDetectee = false;
        foreach (var offre in OffresFiltrees.ToList())
        {
            offre.ActualiserAffichageOffre();
            if (offre.ReservationEstExpiree)
            {
                expirationDetectee = true;
            }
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
            await ChargerOffresAsync();
        }
        finally
        {
            resynchronisationExpirationEnCours = false;
        }
    }

    partial void OnTexteRechercheChanged(string value)
    {
        AppliquerFiltres();
    }

    partial void OnIdentifiantCarteFiltreChanged(string value)
    {
        AppliquerFiltres();
    }

    partial void OnFiltreRareteChanged(string value)
    {
        AppliquerFiltres();
    }

    [RelayCommand]
    public void EffacerFiltreCarte()
    {
        IdentifiantCarteFiltre = "";
        TexteRecherche = "";
        AppliquerFiltres();
    }

    /// <summary>
    /// Charge les offres depuis GET /cards/{id}/offers et synchronise le solde réel depuis GET /portfolio
    /// </summary>
    [RelayCommand]
    public async Task ChargerOffresAsync()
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
            var resultats = await serviceApi.RecupererOffresAsync();
            EstEnDirect = serviceApi.EstConnexionEnDirect;
            int anciennePage = PageActuelle;
            listeBruteOffres = new ObservableCollection<Offre>(resultats ?? new List<Offre>());
            AppliquerFiltres(conserverPage: true, pageCible: anciennePage);

            if (serviceApi.EstAuthentifie)
            {
                try
                {
                    var portefeuille = await serviceApi.RecupererPortefeuilleAsync();
                    SoldeUtilisateur = portefeuille.Solde;
                    DevisePortefeuille = portefeuille.Devise;
                }
                catch
                {
                    // Conserve le dernier solde connu si l'appel portefeuille échoue isolément
                }
            }
        }
        catch (Exception ex)
        {
            EstEnDirect = serviceApi.EstConnexionEnDirect;
            Message = $"Impossible de rafraîchir le marché : {ex.Message}";
        }
        finally
        {
            EstOccupe = false;
            if (rechargementEnAttente)
            {
                rechargementEnAttente = false;
                _ = ChargerOffresAsync();
            }
        }
    }

    [RelayCommand]
    public void AppliquerFiltres()
    {
        AppliquerFiltres(conserverPage: false, pageCible: 1);
    }

    private void AppliquerFiltres(bool conserverPage, int pageCible)
    {
        var requete = listeBruteOffres.AsEnumerable();

        if (!string.IsNullOrWhiteSpace(IdentifiantCarteFiltre))
        {
            requete = requete.Where(o =>
                string.Equals(o.IdentifiantCarte, IdentifiantCarteFiltre, StringComparison.OrdinalIgnoreCase) ||
                (o.Carte != null && string.Equals(o.Carte.Identifiant, IdentifiantCarteFiltre, StringComparison.OrdinalIgnoreCase)));
        }

        if (!string.IsNullOrWhiteSpace(TexteRecherche))
        {
            string recherchePropre = TexteRecherche.Trim();
            requete = requete.Where(o =>
                (!string.IsNullOrEmpty(o.Carte?.Marque) && o.Carte.Marque.Contains(recherchePropre, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrEmpty(o.Carte?.Modele) && o.Carte.Modele.Contains(recherchePropre, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrEmpty(o.Carte?.Variante) && o.Carte.Variante.Contains(recherchePropre, StringComparison.OrdinalIgnoreCase)));
        }

        if (!string.IsNullOrWhiteSpace(FiltreRarete) && !FiltreRarete.Equals("TOUTES", StringComparison.OrdinalIgnoreCase))
        {
            requete = requete.Where(o =>
                o.Carte != null && string.Equals(o.Carte.Rarete, FiltreRarete, StringComparison.OrdinalIgnoreCase));
        }

        offresFiltreesCompletes = requete.ToList();
        NombreOffresActives = offresFiltreesCompletes.Count;

        NombreTotalPages = offresFiltreesCompletes.Count == 0
            ? 1
            : (int)Math.Ceiling((double)offresFiltreesCompletes.Count / TaillePage);

        PageActuelle = conserverPage ? Math.Clamp(pageCible, 1, NombreTotalPages) : 1;
        SaisiePage = PageActuelle.ToString();
        MettreAJourPageOffres();
    }

    partial void OnSaisiePageChanged(string value)
    {
        if (int.TryParse(value?.Trim(), out int numeroPage))
        {
            if (numeroPage >= 1 && numeroPage <= NombreTotalPages && numeroPage != PageActuelle)
            {
                PageActuelle = numeroPage;
                MettreAJourPageOffres();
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
            MettreAJourPageOffres();
        }
        else
        {
            SaisiePage = PageActuelle.ToString();
        }
    }

    private void MettreAJourPageOffres()
    {
        int indexDepart = (PageActuelle - 1) * TaillePage;
        var pageOffres = offresFiltreesCompletes
            .Skip(indexDepart)
            .Take(TaillePage)
            .ToList();

        foreach (var offre in pageOffres)
        {
            offre.ActualiserAffichageOffre();
        }

        OffresFiltrees = new ObservableCollection<Offre>(pageOffres);
    }

    [RelayCommand]
    public void PageSuivante()
    {
        if (PageActuelle < NombreTotalPages)
        {
            PageActuelle += 1;
            SaisiePage = PageActuelle.ToString();
            MettreAJourPageOffres();
        }
    }

    [RelayCommand]
    public void PagePrecedente()
    {
        if (PageActuelle > 1)
        {
            PageActuelle -= 1;
            SaisiePage = PageActuelle.ToString();
            MettreAJourPageOffres();
        }
    }

    [RelayCommand]
    public void DefinirFiltreRarete(string rarete)
    {
        FiltreRarete = rarete ?? "TOUTES";
        AppliquerFiltres();
    }

    /// <summary>
    /// Retourne ou crée une clé d'idempotence stable pour l'intention d'achat sur une offre donnée (RM006)
    /// </summary>
    public string ObtenirCleIdempotenceOffre(string identifiantOffre)
    {
        if (!clesIdempotenceParOffre.TryGetValue(identifiantOffre, out string? cle) || string.IsNullOrWhiteSpace(cle))
        {
            cle = Guid.NewGuid().ToString();
            clesIdempotenceParOffre[identifiantOffre] = cle;
        }
        return cle;
    }

    /// <summary>
    /// Exécute un achat immédiat via POST /orders/buy avec récapitulatif, clé d'idempotence et validation du reçu serveur (EF030, RM005, RM006, REC05, REC06, REC07)
    /// </summary>
    [RelayCommand]
    public async Task AcheterOffreAsync(Offre? offre)
    {
        if (EstOccupe || offre == null)
            return;

        Page? pageActive = Application.Current?.Windows.Count > 0 ? Application.Current.Windows[0].Page : null;

        if (offre.EstMonOffre)
        {
            Message = "Vous ne pouvez pas acheter votre propre offre de vente.";
            if (pageActive != null)
                await pageActive.DisplayAlertAsync("Action non autorisée", Message, "OK");
            return;
        }

        if (offre.ReservationEstExpiree)
        {
            Message = "La réservation de cette offre a expiré. Resynchronisation du marché en cours...";
            await ChargerOffresAsync();
            return;
        }

        if (offre.EstReserveeParAutre)
        {
            Message = "Cette offre est temporairement réservée par un autre membre.";
            if (pageActive != null)
                await pageActive.DisplayAlertAsync("Offre réservée", Message, "OK");
            return;
        }

        string nomCarte = offre.Carte?.NomComplet ?? $"Carte #{offre.IdentifiantCarte}";

        // EF030 et UX006 : récapitulatif explicite de la carte, du vendeur, du montant exact et de l'impact sur le solde
        if (pageActive != null)
        {
            decimal soldeApresAchat = SoldeUtilisateur - offre.Prix;
            string recap =
                $"• Carte : {nomCarte}\n" +
                $"• Vendeur : {offre.VendeurFormate}\n" +
                $"• Prix d'achat : {offre.PrixReelFormate}\n" +
                $"• Solde actuel : {SoldeFormate}\n" +
                $"• Solde estimé après achat : {Carte.FormaterMontant(soldeApresAchat, DevisePortefeuille)}";

            bool confirmer = await pageActive.DisplayAlertAsync(
                "Confirmation d'achat immédiat",
                recap,
                "Confirmer l'achat",
                "Annuler");

            if (!confirmer)
            {
                clesIdempotenceParOffre.Remove(offre.Identifiant);
                return;
            }
        }

        string cleIdempotence = ObtenirCleIdempotenceOffre(offre.Identifiant);
        EstOccupe = true;
        Message = "";

        try
        {
            // RM005 : l'achat n'est annoncé réussi qu'après retour d'un RecuTransaction valide contenant transactionId
            RecuTransaction recu = await serviceApi.AcheterOffreAsync(offre.Identifiant, cleIdempotence);
            DernierRecuTransaction = recu;
            clesIdempotenceParOffre.Remove(offre.Identifiant);

            EstOccupe = false;
            await ChargerOffresAsync();

            Message = $"Achat confirmé (Transaction #{recu.IdentifiantTransaction}) : {nomCarte} ajoutée à votre portefeuille pour {recu.MontantFormate}.";

            if (pageActive != null)
            {
                await pageActive.DisplayAlertAsync(
                    "Reçu d'achat confirmé",
                    $"✅ Transaction validée par le serveur\n\n" +
                    $"• Référence : #{recu.IdentifiantTransaction}\n" +
                    $"• Carte : {nomCarte}\n" +
                    $"• Montant débité : {recu.MontantFormate}\n" +
                    $"• Date : {recu.DateLocaleFormatee}",
                    "OK");
            }
        }
        catch (Exception ex)
        {
            // REC06 et REC07 : aucun succès annoncé en cas de 409 (offre indisponible) ou de solde insuffisant ; resynchronisation immédiate
            Message = ex.Message;
            EstOccupe = false;

            // Si le serveur a explicitement refusé l'offre (vendue ou solde insuffisant), on renouvelle la clé pour une future intention distincte
            if (!ex.Message.Contains("joindre le serveur", StringComparison.OrdinalIgnoreCase))
            {
                clesIdempotenceParOffre.Remove(offre.Identifiant);
                await ChargerOffresAsync();
            }

            if (pageActive != null)
            {
                await pageActive.DisplayAlertAsync("Achat refusé", ex.Message, "OK");
            }
        }
        finally
        {
            EstOccupe = false;
        }
    }

    /// <summary>
    /// Réserve temporairement une offre via POST /offers/{id}/reservations (EF033, RM004, RM005)
    /// </summary>
    [RelayCommand]
    public async Task ReserverOffreAsync(Offre? offre)
    {
        if (EstOccupe || offre == null)
            return;

        Page? pageActive = Application.Current?.Windows.Count > 0 ? Application.Current.Windows[0].Page : null;

        if (offre.EstMonOffre)
        {
            Message = "Vous ne pouvez pas réserver votre propre offre.";
            return;
        }

        if (offre.EstReserveeActivement)
        {
            Message = "Cette offre fait déjà l'objet d'une réservation active.";
            return;
        }

        EstOccupe = true;
        Message = "";

        try
        {
            Offre offreReservee = await serviceApi.ReserverOffreAsync(offre.Identifiant, dureeMinutes: 5);

            EstOccupe = false;
            await ChargerOffresAsync();

            Message = $"Offre réservée jusqu'à expiration ({offreReservee.ExpirationReservationFormatee}).";
            if (pageActive != null)
            {
                await pageActive.DisplayAlertAsync(
                    "Réservation confirmée par le serveur",
                    $"🔒 Cette offre vous est réservée temporairement.\n{offreReservee.ExpirationReservationFormatee}\n\nConfirmez votre achat avant la fin du délai.",
                    "OK");
            }
        }
        catch (Exception ex)
        {
            Message = ex.Message;
            EstOccupe = false;
            await ChargerOffresAsync();

            if (pageActive != null)
            {
                await pageActive.DisplayAlertAsync("Réservation refusée", ex.Message, "OK");
            }
        }
        finally
        {
            EstOccupe = false;
        }
    }

    /// <summary>
    /// Permet au vendeur de modifier le prix de son offre active via PATCH /offers/{id} (EF032, RM005)
    /// </summary>
    [RelayCommand]
    public async Task ModifierPrixOffreAsync(Offre? offre)
    {
        if (EstOccupe || offre == null || !offre.PeutEtreRetireeParVendeur)
            return;

        Page? pageActive = Application.Current?.Windows.Count > 0 ? Application.Current.Windows[0].Page : null;
        if (pageActive == null)
            return;

        string? saisie = await pageActive.DisplayPromptAsync(
            "Modifier le prix de votre offre",
            $"Prix actuel : {offre.PrixReelFormate}\nSaisissez le nouveau prix demandé ({offre.Devise}) :",
            "Enregistrer",
            "Annuler",
            initialValue: Math.Round(offre.Prix, 2).ToString("0.##", CultureInfo.InvariantCulture),
            keyboard: Keyboard.Numeric);

        if (string.IsNullOrWhiteSpace(saisie))
            return;

        string propre = saisie.Replace(" ", "").Replace(',', '.');
        if (!decimal.TryParse(propre, NumberStyles.Any, CultureInfo.InvariantCulture, out decimal nouveauPrix) || nouveauPrix <= 0m)
        {
            await pageActive.DisplayAlertAsync("Prix invalide", "Veuillez saisir un montant strictement supérieur à zéro.", "OK");
            return;
        }

        EstOccupe = true;
        try
        {
            await serviceApi.ModifierOffreAsync(offre.Identifiant, Math.Round(nouveauPrix, 2));
            EstOccupe = false;
            await ChargerOffresAsync();
            Message = $"Prix de l'offre mis à jour à {Carte.FormaterMontant(nouveauPrix, offre.Devise)}.";
        }
        catch (Exception ex)
        {
            Message = ex.Message;
            EstOccupe = false;
            await ChargerOffresAsync();
            await pageActive.DisplayAlertAsync("Modification refusée", ex.Message, "OK");
        }
        finally
        {
            EstOccupe = false;
        }
    }

    /// <summary>
    /// Permet au vendeur de retirer son offre via DELETE /offers/{id} (EF032, RM005)
    /// </summary>
    [RelayCommand]
    public async Task RetirerOffreAsync(Offre? offre)
    {
        if (EstOccupe || offre == null)
            return;

        Page? pageActive = Application.Current?.Windows.Count > 0 ? Application.Current.Windows[0].Page : null;
        if (pageActive != null)
        {
            bool confirmer = await pageActive.DisplayAlertAsync(
                "Retirer l'offre",
                $"Voulez-vous retirer votre offre sur {offre.Carte?.NomComplet ?? "cette carte"} ({offre.PrixReelFormate}) ?",
                "Retirer l'offre",
                "Conserver");
            if (!confirmer)
                return;
        }

        EstOccupe = true;
        try
        {
            await serviceApi.RetirerOffreAsync(offre.Identifiant);
            EstOccupe = false;
            await ChargerOffresAsync();
            Message = "Votre offre a été retirée du marché après validation du serveur.";
        }
        catch (Exception ex)
        {
            Message = ex.Message;
            EstOccupe = false;
            await ChargerOffresAsync();
            if (pageActive != null)
            {
                await pageActive.DisplayAlertAsync("Retrait refusé", ex.Message, "OK");
            }
        }
        finally
        {
            EstOccupe = false;
        }
    }

    [RelayCommand]
    public async Task OuvrirCreationOffreAsync()
    {
        if (Shell.Current != null)
        {
            await Shell.Current.GoToAsync(nameof(CreationOffrePage));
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
