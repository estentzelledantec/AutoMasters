using System;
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
/// ViewModel de la page du Marché des voitures aux enchères
/// </summary>
[QueryProperty(nameof(TexteRecherche), "recherche")]
public partial class MarcheVueModele : ObservableObject
{
    #region Attributs

    private readonly ServiceAPI serviceApi;
    private bool minuteurEncheresActif;
    private bool rechargementEnAttente;
    private ObservableCollection<Offre> listeBruteOffres = new ObservableCollection<Offre>();
    private System.Collections.Generic.List<Offre> offresFiltreesCompletes = new System.Collections.Generic.List<Offre>();

    /// <summary>
    /// Nombre d'offres affichées par page sur le marché.
    /// </summary>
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
    private string filtreRarete = "TOUTES";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LibelleOffresActives))]
    private int nombreOffresActives = 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SoldeFormate))]
    [NotifyPropertyChangedFor(nameof(SoldeJetons))]
    [NotifyPropertyChangedFor(nameof(SoldeJetonsFormate))]
    [NotifyPropertyChangedFor(nameof(SoldeCompletFormate))]
    private decimal soldeUtilisateur = 0m;

    [ObservableProperty]
    private string message = "";

    [ObservableProperty]
    private bool estEnDirect = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EstDisponible))]
    private bool estOccupe;

    #endregion

    #region Constructeurs

    /// <summary>
    /// Constructeur par défaut utilisant l'instance Singleton de ServiceAPI.
    /// </summary>
    public MarcheVueModele() : this(ServiceAPI.Instance)
    {
    }

    /// <summary>
    /// Constructeur avec injection du service HTTP.
    /// </summary>
    public MarcheVueModele(ServiceAPI? serviceApi)
    {
        this.serviceApi = serviceApi ?? ServiceAPI.Instance;
        this.serviceApi.DonneesMarcheModifiees += () => _ = ChargerOffresAsync();
        _ = ChargerOffresAsync();
        DemarrerMinuteurEncheres();
    }

    #endregion

    #region Getter/Setter

    public bool EstDisponible => !EstOccupe;

    /// <summary>
    /// Liste des offres actuellement affichées sur la page
    /// </summary>
    public ObservableCollection<Offre> Offres => OffresFiltrees;

    public string SoldeFormate => $"{SoldeUtilisateur:N0} €";

    /// <summary>
    /// Solde liquide du Portefeuille converti en Jetons (1 Jeton = 1 000 €).
    /// </summary>
    public decimal SoldeJetons => Math.Round(SoldeUtilisateur / Carte.TauxConversionJeton, 2);

    /// <summary>
    /// Solde liquide formaté en Jetons (ex: "250 Jetons", "25,25 Jetons").
    /// </summary>
    public string SoldeJetonsFormate => Carte.FormaterMontantJetons(SoldeJetons);

    /// <summary>
    /// Solde complet du Portefeuille pour l'en-tête du Marché.
    /// </summary>
    public string SoldeCompletFormate => $"Portefeuille : {SoldeJetonsFormate}";

    public string LibelleOffresActives => $"{NombreOffresActives} enchères en cours";

    /// <summary>
    /// Indique s'il est possible de revenir à la page précédente.
    /// </summary>
    public bool PeutAllerPagePrecedente => PageActuelle > 1;

    /// <summary>
    /// Indique s'il est possible d'avancer à la page suivante.
    /// </summary>
    public bool PeutAllerPageSuivante => PageActuelle < NombreTotalPages;

    /// <summary>
    /// Indique si plusieurs pages sont disponibles.
    /// </summary>
    public bool AfficherPagination => NombreTotalPages > 1;

    /// <summary>
    /// Texte indiquant la page courante sur le nombre total de pages.
    /// </summary>
    public string LibellePagination => $"Page {PageActuelle} / {NombreTotalPages}";

    #endregion

    #region Methodes

    /// <summary>
    /// Minuteur qui tourne toutes les secondes pour faire défiler les comptes à rebours des enchères
    /// et clôturer automatiquement une enchère dès qu'elle atteint 00:00.
    /// </summary>
    private void DemarrerMinuteurEncheres()
    {
        if (minuteurEncheresActif || Application.Current == null)
            return;

        minuteurEncheresActif = true;
        _ = Task.Run(async () =>
        {
            while (minuteurEncheresActif)
            {
                await Task.Delay(1000);
                try
                {
                    if (Application.Current?.Dispatcher != null)
                    {
                        Application.Current.Dispatcher.Dispatch(() =>
                        {
                            bool uneEnchereEstFinie = false;
                            foreach (var offre in OffresFiltrees.ToList())
                            {
                                offre.ActualiserAffichageEnchere();
                                if (offre.EstEnchereTerminee)
                                {
                                    uneEnchereEstFinie = true;
                                }
                            }

                            // Dès qu'un compteur arrive à 00:00, on attribue la voiture au plus offrant et on rafraîchit la liste
                            if (uneEnchereEstFinie)
                            {
                                if (serviceApi.CloturerEncheresTerminees())
                                {
                                    _ = ChargerOffresAsync();
                                }
                            }
                        });
                    }
                }
                catch
                {
                    // Continue le minuteur en cas de rafraîchissement simultané
                }
            }
        });
    }

    // Réagit au changement de texte de recherche.
    partial void OnTexteRechercheChanged(string value)
    {
        AppliquerFiltres();
    }

    // Réagit au changement de filtre de rareté.
    partial void OnFiltreRareteChanged(string value)
    {
        AppliquerFiltres();
    }

    /// <summary>
    /// Charge la liste des enchères disponibles depuis l'API REST du Groupe 2 et synchronise le Portefeuille liquide.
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
        Message = "";

        try
        {
            var resultats = await serviceApi.RecupererOffresAsync();
            int anciennePage = PageActuelle;
            listeBruteOffres = new ObservableCollection<Offre>(resultats ?? new System.Collections.Generic.List<Offre>());
            AppliquerFiltres(conserverPage: true, pageCible: anciennePage);

            try
            {
                var portefeuille = await serviceApi.RecupererPortefeuilleAsync();
                if (portefeuille != null && (ReferenceEquals(serviceApi, ServiceAPI.Instance) || portefeuille.Solde >= 0m))
                {
                    SoldeUtilisateur = portefeuille.Solde;
                }
            }
            catch
            {
                // Ignore en cas d'erreur de récupération du solde
            }
        }
        catch (Exception ex)
        {
            Message = $"Impossible de charger les enchères : {ex.Message}";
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

    /// <summary>
    /// Filtre les offres affichées selon le texte de recherche et la rareté sélectionnée.
    /// </summary>
    [RelayCommand]
    public void AppliquerFiltres()
    {
        AppliquerFiltres(conserverPage: false, pageCible: 1);
    }

    private void AppliquerFiltres(bool conserverPage, int pageCible)
    {
        var requete = listeBruteOffres.AsEnumerable();

        // Filtrage textuel (marque ou modèle)
        if (!string.IsNullOrWhiteSpace(TexteRecherche))
        {
            string recherchePropre = TexteRecherche.Trim().ToLowerInvariant();
            requete = requete.Where(o =>
                (o.Carte?.Marque != null && o.Carte.Marque.ToLowerInvariant().Contains(recherchePropre)) ||
                (o.Carte?.Modele != null && o.Carte.Modele.ToLowerInvariant().Contains(recherchePropre)));
        }

        // Filtrage par niveau de rareté
        if (!string.IsNullOrWhiteSpace(FiltreRarete) && !FiltreRarete.Equals("TOUTES", StringComparison.OrdinalIgnoreCase))
        {
            requete = requete.Where(o =>
                o.Carte != null && string.Equals(o.Carte.Rarete, FiltreRarete, StringComparison.OrdinalIgnoreCase));
        }

        offresFiltreesCompletes = requete.ToList();
        NombreOffresActives = offresFiltreesCompletes.Count;

        if (offresFiltreesCompletes.Count == 0)
        {
            NombreTotalPages = 1;
        }
        else
        {
            NombreTotalPages = (int)Math.Ceiling((double)offresFiltreesCompletes.Count / TaillePage);
        }

        PageActuelle = conserverPage ? Math.Clamp(pageCible, 1, NombreTotalPages) : 1;
        SaisiePage = PageActuelle.ToString();
        MettreAJourPageOffres();
    }

    // Permet de changer directement de page lorsque l'utilisateur saisit un numéro de page.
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

    /// <summary>
    /// Valide la saisie manuelle du numéro de page.
    /// </summary>
    [RelayCommand]
    public void AllerAPage()
    {
        if (int.TryParse(SaisiePage?.Trim(), out int numeroPage))
        {
            if (numeroPage < 1)
                numeroPage = 1;
            if (numeroPage > NombreTotalPages)
                numeroPage = NombreTotalPages;

            PageActuelle = numeroPage;
            SaisiePage = PageActuelle.ToString();
            MettreAJourPageOffres();
        }
        else
        {
            SaisiePage = PageActuelle.ToString();
        }
    }

    /// <summary>
    /// Affiche uniquement les 14 offres correspondant à la page actuelle.
    /// </summary>
    private void MettreAJourPageOffres()
    {
        int indexDepart = (PageActuelle - 1) * TaillePage;
        var pageOffres = offresFiltreesCompletes
            .Skip(indexDepart)
            .Take(TaillePage)
            .ToList();

        // Rafraîchit les boutons (Miser / Votre voiture aux enchères) si l'utilisateur vient de changer de compte
        foreach (var offre in pageOffres)
        {
            offre.ActualiserAffichageEnchere();
        }

        OffresFiltrees = new ObservableCollection<Offre>(pageOffres);
    }

    /// <summary>
    /// Passe aux 14 offres suivantes du marché.
    /// </summary>
    [RelayCommand]
    public void PageSuivante()
    {
        if (PageActuelle < NombreTotalPages)
        {
            PageActuelle = PageActuelle + 1;
            SaisiePage = PageActuelle.ToString();
            MettreAJourPageOffres();
        }
    }

    /// <summary>
    /// Revient aux 14 offres précédentes du marché.
    /// </summary>
    [RelayCommand]
    public void PagePrecedente()
    {
        if (PageActuelle > 1)
        {
            PageActuelle = PageActuelle - 1;
            SaisiePage = PageActuelle.ToString();
            MettreAJourPageOffres();
        }
    }

    /// <summary>
    /// Sélectionne un critère de rareté pour le filtrage rapide.
    /// </summary>
    [RelayCommand]
    public void DefinirFiltreRarete(string rarete)
    {
        FiltreRarete = rarete ?? "TOUTES";
        AppliquerFiltres();
    }

    /// <summary>
    /// Permet de placer une mise ou une surenchère en Jetons sur une voiture aux enchères.
    /// Tant que le chronomètre n'est pas terminé, un autre joueur peut surenchérir (+30s ajoutées dans les 30 dernières secondes).
    /// </summary>
    [RelayCommand]
    public async Task AcheterOffreAsync(Offre? offre)
    {
        if (EstOccupe || offre == null)
            return;

        Page? pageActive = Application.Current?.Windows.Count > 0 ? Application.Current.Windows[0].Page : null;

        if (offre.EstMonOffre)
        {
            Message = "Cette voiture vous appartient déjà : vous ne pouvez pas enchérir sur votre propre vente.";
            if (pageActive != null)
            {
                await pageActive.DisplayAlertAsync(
                    "Action non autorisée",
                    "Cette voiture vous appartient déjà : vous ne pouvez pas enchérir sur votre propre annonce.",
                    "OK");
            }
            return;
        }

        if (offre.EstMeneeParMoi)
        {
            if (pageActive != null)
            {
                await pageActive.DisplayAlertAsync(
                    "Vous êtes déjà en tête",
                    $"Vous détenez déjà la meilleure enchère ({offre.ValeurJetonsFormatee}). Vous remporterez la voiture à la fin du compteur si personne ne surenchérit.",
                    "OK");
            }
            return;
        }

        if (pageActive == null)
            return;

        string nomVehicule = $"{offre.Carte?.Marque} {offre.Carte?.Modele}".Trim();
        string titreFenetre = offre.AUneMise ? "🔨 Surenchérir (en Jetons)" : "🔨 Placer une mise (en Jetons)";
        string explicationPrix = offre.AUneMise
            ? $"Meilleure enchère actuelle : {offre.ValeurJetonsFormatee} par {offre.MeilleurEncherisseur?.ToUpperInvariant()}.\nSaisissez un montant strictement supérieur :"
            : $"Mise de départ fixée par {offre.Vendeur.ToUpperInvariant()} : {offre.ValeurJetonsFormatee} ({offre.PrixReelFormate}).\nSaisissez votre mise (au moins {offre.ValeurJetonsFormatee}) :";

        string? saisie = await pageActive.DisplayPromptAsync(
            titreFenetre,
            $"{nomVehicule}\n{offre.TempsRestantEnchereFormate}\nVotre Portefeuille : {SoldeJetonsFormate}\n\n{explicationPrix}",
            "Valider ma mise",
            "Annuler",
            placeholder: "Montant en Jetons",
            initialValue: offre.ProchaineMiseConseilleeJetons.ToString(CultureInfo.InvariantCulture),
            keyboard: Keyboard.Numeric);

        if (string.IsNullOrWhiteSpace(saisie))
            return;

        string saisiePropre = saisie.Replace(" ", "").Replace(',', '.');
        if (!decimal.TryParse(saisiePropre, NumberStyles.Any, CultureInfo.InvariantCulture, out decimal miseJetons) || miseJetons <= 0m)
        {
            await pageActive.DisplayAlertAsync("Montant invalide", "Veuillez saisir un nombre de Jetons valide.", "OK");
            return;
        }

        EstOccupe = true;
        try
        {
            Message = "";
            bool trenteSecondesAjoutees = await serviceApi.EncherirSurOffreAsync(offre.Identifiant, miseJetons);

            EstOccupe = false;
            await ChargerOffresAsync();

            if (trenteSecondesAjoutees)
            {
                await pageActive.DisplayAlertAsync(
                    "🔨 Surenchère validée (+30s !)",
                    $"Vous passez en tête sur {nomVehicule} avec {Carte.FormaterMontantJetons(miseJetons)} !\n\n⏱️ Comme votre mise a été placée dans les 30 dernières secondes, +30 secondes ont été ajoutées au chronomètre.",
                    "Compris");
            }
            else
            {
                await pageActive.DisplayAlertAsync(
                    "🔨 Mise enregistrée !",
                    $"Vous êtes en tête sur {nomVehicule} avec {Carte.FormaterMontantJetons(miseJetons)} !\n\nLa voiture vous sera livrée dans votre Garage à la fin du compte à rebours si aucun autre joueur ne surenchérit.",
                    "OK");
            }
        }
        catch (Exception ex)
        {
            Message = ex.Message;
            await pageActive.DisplayAlertAsync("Mise refusée", ex.Message, "OK");
        }
        finally
        {
            EstOccupe = false;
        }
    }

    /// <summary>
    /// Permet de réserver une offre pendant 15 minutes (uniquement si aucune mise n'a encore été placée)
    /// </summary>
    [RelayCommand]
    public async Task ReserverOffreAsync(Offre? offre)
    {
        if (EstOccupe || offre == null)
            return;

        if (offre.EstMonOffre)
        {
            Message = "Cette voiture vous appartient déjà : vous ne pouvez pas réserver votre propre vente.";
            return;
        }

        if (offre.AUneMise)
        {
            if (Application.Current?.Windows.Count > 0 && Application.Current.Windows[0].Page != null)
            {
                await Application.Current.Windows[0].Page!.DisplayAlertAsync(
                    "Enchère déjà lancée",
                    "Un joueur a déjà enchéri sur cette voiture : utilisez le bouton Surenchérir pour participer.",
                    "OK");
            }
            return;
        }

        if (offre.EstReservee)
        {
            Message = "Cette offre est déjà réservée par un autre membre.";
            return;
        }

        EstOccupe = true;
        Message = "";

        try
        {
            bool succes = await serviceApi.ReserverOffreAsync(offre.Identifiant);
            if (succes)
            {
                offre.EstReservee = true;
                offre.Statut = "reserved";
                offre.DateExpiration = DateTime.UtcNow.AddMinutes(15);
                AppliquerFiltres(conserverPage: true, pageCible: PageActuelle);

                Message = "Offre réservée avec succès ! Verrouillée pendant 15 minutes.";
                if (Application.Current?.Windows.Count > 0 && Application.Current.Windows[0].Page != null)
                {
                    await Application.Current.Windows[0].Page!.DisplayAlertAsync(
                        "Réservation confirmée",
                        "Cette offre vous est réservée pendant 15 minutes.",
                        "OK");
                }
            }
        }
        catch (Exception ex)
        {
            Message = ex.Message;
            if (Application.Current?.Windows.Count > 0 && Application.Current.Windows[0].Page != null)
            {
                await Application.Current.Windows[0].Page!.DisplayAlertAsync(
                    "Réservation refusée",
                    ex.Message,
                    "OK");
            }
        }
        finally
        {
            EstOccupe = false;
        }
    }

    /// <summary>
    /// Permet au vendeur de retirer sa propre annonce du marché tant qu'aucun joueur n'a misé dessus
    /// </summary>
    [RelayCommand]
    public async Task RetirerOffreAsync(Offre? offre)
    {
        if (EstOccupe || offre == null)
            return;

        EstOccupe = true;
        try
        {
            bool succes = await serviceApi.RetirerOffreAsync(offre.Identifiant);
            if (succes)
            {
                listeBruteOffres.Remove(offre);
                AppliquerFiltres(conserverPage: true, pageCible: PageActuelle);
                Message = "Votre enchère a été annulée. Votre voiture est de nouveau disponible dans votre garage.";
            }
        }
        catch (Exception ex)
        {
            Message = ex.Message;
            if (Application.Current?.Windows.Count > 0 && Application.Current.Windows[0].Page != null)
            {
                await Application.Current.Windows[0].Page!.DisplayAlertAsync("Retrait impossible", ex.Message, "OK");
            }
        }
        finally
        {
            EstOccupe = false;
        }
    }

    /// <summary>
    /// Ouvre la page permettant de mettre en vente aux enchères une voiture du garage (bouton +).
    /// </summary>
    [RelayCommand]
    public async Task OuvrirCreationOffreAsync()
    {
        if (Shell.Current != null)
        {
            await Shell.Current.GoToAsync(nameof(CreationOffrePage));
        }
    }

    /// <summary>
    /// Ouvre la fiche détaillée de la voiture correspondant à l'offre sélectionnée.
    /// </summary>
    [RelayCommand]
    public async Task VoirDetailsCarteAsync(Offre? offre)
    {
        if (offre == null || offre.Carte == null)
            return;

        if (Shell.Current != null)
        {
            var parametres = new System.Collections.Generic.Dictionary<string, object>
            {
                { "carte", offre.Carte },
                { "id", offre.Carte.Identifiant }
            };
            await Shell.Current.GoToAsync(nameof(FicheCartePage), parametres);
        }
    }

    #endregion
}
