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
/// ViewModel de la page Mes Ordres (ventes en cours, réservations et ordres automatiques par seuil)
/// </summary>
public partial class OrdresVueModele : ObservableObject
{
    #region Attributs

    private readonly ServiceAPI serviceApi;
    private bool minuteurOrdresActif;
    private bool rechargementEnAttente;
    private List<Offre> toutesMesVentes = new();
    private List<Offre> toutesMesReservations = new();
    private List<OrdreConditionnel> tousMesOrdresAuto = new();

    /// <summary>
    /// Nombre d'éléments affichés par page
    /// </summary>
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

    // 0 = Mes Ventes, 1 = Réservations, 2 = Ordres Auto
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AfficherMesVentes))]
    [NotifyPropertyChangedFor(nameof(AfficherMesReservations))]
    [NotifyPropertyChangedFor(nameof(AfficherOrdresAuto))]
    private int ongletActifIndex = 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EstDisponible))]
    private bool estOccupe;

    [ObservableProperty]
    private string message = "";

    #endregion

    #region Constructeurs

    public OrdresVueModele() : this(ServiceAPI.Instance)
    {
    }

    public OrdresVueModele(ServiceAPI? serviceApi)
    {
        this.serviceApi = serviceApi ?? ServiceAPI.Instance;
        this.serviceApi.DonneesMarcheModifiees += () => _ = ChargerDonneesAsync();
        _ = ChargerDonneesAsync();
        DemarrerMinuteurOrdres();
    }

    #endregion

    #region Getter/Setter

    public bool EstDisponible => !EstOccupe;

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
    /// Rafraîchit chaque seconde le compte à rebours des ventes aux enchères et des mises en cours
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
                        Application.Current.Dispatcher.Dispatch(() =>
                        {
                            bool finDetectee = false;
                            foreach (var v in MesVentes.ToList())
                            {
                                v.ActualiserAffichageEnchere();
                                if (v.EstEnchereTerminee)
                                    finDetectee = true;
                            }

                            foreach (var r in MesReservations.ToList())
                            {
                                r.ActualiserAffichageEnchere();
                                if (r.EstEnchereTerminee)
                                    finDetectee = true;
                            }

                            if (finDetectee && serviceApi.CloturerEncheresTerminees())
                            {
                                _ = ChargerDonneesAsync();
                            }
                        });
                    }
                }
                catch
                {
                    // Ignore les accès simultanés pendant le rechargement
                }
            }
        });
    }

    /// <summary>
    /// Charge les ventes aux enchères du joueur, ses enchères menées / réservations et ses ordres automatiques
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
        Message = "";

        try
        {
            var toutesLesOffres = await serviceApi.RecupererOffresAsync();

            // Mes Ventes : enchères publiées par le joueur connecté
            toutesMesVentes = toutesLesOffres
                .Where(o => o.EstMonOffre &&
                    (string.Equals(o.Statut, "active", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(o.Statut, "reserved", StringComparison.OrdinalIgnoreCase)))
                .ToList();

            // Mes Enchères & Réservations : voitures sur lesquelles le joueur détient la meilleure mise ou une réservation
            toutesMesReservations = toutesLesOffres
                .Where(o => o.EstMeneeParMoi || o.EstReserveeParMoi)
                .ToList();

            // Mes Ordres Automatiques (achat / vente par seuil)
            tousMesOrdresAuto = await serviceApi.RecupererOrdresConditionnelsAsync();

            PageActuelle = 1;
            SaisiePage = "1";
            MettreAJourPageOrdres();
        }
        catch (Exception ex)
        {
            Message = $"Erreur lors du chargement des ordres : {ex.Message}";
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

    private Page? ObtenirPageActive()
    {
        return Application.Current?.Windows.Count > 0 ? Application.Current.Windows[0].Page : null;
    }

    /// <summary>
    /// Permet au vendeur de modifier le prix en Jetons d'une annonce active
    /// </summary>
    [RelayCommand]
    public async Task ModifierPrixVenteAsync(Offre? offre)
    {
        var page = ObtenirPageActive();
        if (offre == null || page == null)
            return;

        string? saisie = await page.DisplayPromptAsync(
            "Modifier le prix de vente",
            $"Saisissez le nouveau prix souhaité en Jetons pour {offre.Carte?.NomComplet ?? "votre voiture"} :",
            "Valider",
            "Annuler",
            placeholder: "Nouveau prix en Jetons",
            initialValue: offre.ValeurJetons.ToString(CultureInfo.InvariantCulture),
            keyboard: Keyboard.Numeric);

        if (string.IsNullOrWhiteSpace(saisie))
            return;

        string propre = saisie.Replace(" ", "").Replace(',', '.');
        if (!decimal.TryParse(propre, NumberStyles.Any, CultureInfo.InvariantCulture, out decimal nouveauPrix) || nouveauPrix <= 0m)
        {
            await page.DisplayAlertAsync("Prix invalide", "Veuillez saisir un nombre de Jetons supérieur à zéro.", "OK");
            return;
        }

        try
        {
            await serviceApi.ModifierOffreAsync(offre.Identifiant, nouveauPrix);
            await ChargerDonneesAsync();
        }
        catch (Exception ex)
        {
            await page.DisplayAlertAsync("Modification refusée", ex.Message, "OK");
        }
    }

    /// <summary>
    /// Permet au vendeur de retirer son enchère (uniquement si aucun joueur n'a encore misé)
    /// </summary>
    [RelayCommand]
    public async Task RetirerMaVenteAsync(Offre? offre)
    {
        if (offre == null)
            return;

        try
        {
            await serviceApi.RetirerOffreAsync(offre.Identifiant);
            await ChargerDonneesAsync();
        }
        catch (Exception ex)
        {
            var page = ObtenirPageActive();
            if (page != null)
            {
                await page.DisplayAlertAsync("Retrait impossible", ex.Message, "OK");
            }
        }
    }

    /// <summary>
    /// Transforme une réservation en première mise sur l'enchère (la voiture sera livrée à la fin du compteur si personne ne surenchérit)
    /// </summary>
    [RelayCommand]
    public async Task AcheterMaReservationAsync(Offre? offre)
    {
        var page = ObtenirPageActive();
        if (offre == null || page == null)
            return;

        bool confirmer = await page.DisplayAlertAsync(
            "Placer ma mise sur l'enchère",
            $"Voulez-vous miser {offre.ValeurJetonsFormatee} ({offre.PrixReelFormate}) sur {offre.Carte?.NomComplet} ?\n\nVous remporterez la voiture à la fin du compte à rebours si aucun autre joueur ne surenchérit.",
            "Miser",
            "Annuler");

        if (!confirmer)
            return;

        try
        {
            await serviceApi.EncherirSurOffreAsync(offre.Identifiant, offre.ValeurJetons);
            await ChargerDonneesAsync();
            await page.DisplayAlertAsync("Mise validée", $"Vous menez maintenant l'enchère sur {offre.Carte?.NomComplet} !", "OK");
        }
        catch (Exception ex)
        {
            await page.DisplayAlertAsync("Erreur", ex.Message, "OK");
        }
    }

    /// <summary>
    /// Annule une réservation active et libère l'offre sur le marché uniquement après validation du serveur
    /// </summary>
    [RelayCommand]
    public async Task AnnulerMaReservationAsync(Offre? offre)
    {
        if (offre == null)
            return;

        try
        {
            await serviceApi.AnnulerReservationAsync(offre.Identifiant);
            await ChargerDonneesAsync();
        }
        catch (Exception ex)
        {
            var page = ObtenirPageActive();
            if (page != null)
            {
                await page.DisplayAlertAsync("Annulation refusée", ex.Message, "OK");
            }
        }
    }

    /// <summary>
    /// Crée un ordre automatique d'achat déclenché dès que le prix d'un modèle descend sous le seuil choisi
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
            placeholder: "Marque ou modèle");

        if (string.IsNullOrWhiteSpace(terme))
            return;

        var resultats = await serviceApi.RecupererCatalogueAsync(terme.Trim());
        if (resultats == null || resultats.Count == 0)
        {
            await page.DisplayAlertAsync("Aucun résultat", "Aucune voiture du catalogue ne correspond à cette recherche.", "OK");
            return;
        }

        var premiersChoix = resultats.Take(6).ToList();
        var libelles = premiersChoix.Select(c => $"{c.NomComplet} ({c.ValeurJetonsFormatee})").ToArray();
        string choix = await page.DisplayActionSheetAsync("Choisissez la voiture à surveiller :", "Annuler", null, libelles);
        if (string.IsNullOrWhiteSpace(choix) || choix == "Annuler")
            return;

        int indexChoisi = Array.IndexOf(libelles, choix);
        if (indexChoisi < 0)
            return;

        Carte carteChoisie = premiersChoix[indexChoisi];
        string? texteSeuil = await page.DisplayPromptAsync(
            "Seuil maximum d'achat (en Jetons)",
            $"Cours actuel de {carteChoisie.NomComplet} : {carteChoisie.ValeurJetonsFormatee}.\nÀ quel prix maximum (en Jetons) souhaitez-vous acheter automatiquement ?",
            "Créer l'ordre",
            "Annuler",
            placeholder: "Seuil maximum en Jetons",
            keyboard: Keyboard.Numeric);

        if (string.IsNullOrWhiteSpace(texteSeuil))
            return;

        string propre = texteSeuil.Replace(" ", "").Replace(',', '.');
        if (!decimal.TryParse(propre, NumberStyles.Any, CultureInfo.InvariantCulture, out decimal seuilJetons) || seuilJetons <= 0m)
        {
            await page.DisplayAlertAsync("Seuil invalide", "Veuillez saisir un seuil en Jetons strictement supérieur à zéro.", "OK");
            return;
        }

        try
        {
            await serviceApi.CreerOrdreConditionnelAsync("buy", carteChoisie, seuilJetons);
            OngletActifIndex = 2;
            await ChargerDonneesAsync();
            await page.DisplayAlertAsync(
                "Ordre enregistré",
                $"Votre ordre d'achat automatique pour {carteChoisie.NomComplet} (≤ {Carte.FormaterMontantJetons(seuilJetons)}) est actif.",
                "OK");
        }
        catch (Exception ex)
        {
            await page.DisplayAlertAsync("Erreur", ex.Message, "OK");
        }
    }

    /// <summary>
    /// Crée un ordre automatique de vente sur une voiture libre du garage lorsque le cours atteint le seuil choisi
    /// </summary>
    [RelayCommand]
    public async Task CreerOrdreVenteAutoAsync()
    {
        var page = ObtenirPageActive();
        if (page == null)
            return;

        var portefeuille = await serviceApi.RecupererPortefeuilleAsync();
        var eligibles = (portefeuille.CartesPossedees ?? new ObservableCollection<CartePossedee>())
            .Where(c => !serviceApi.ExemplaireEstEnVente(c))
            .ToList();

        if (eligibles.Count == 0)
        {
            await page.DisplayAlertAsync(
                "Aucune voiture éligible",
                "Vous ne possédez aucune voiture libre dans votre garage (les voitures déjà en vente ne sont pas éligibles).",
                "OK");
            return;
        }

        var choixCartes = eligibles.Take(8).ToList();
        var libelles = choixCartes.Select(c => $"{c.Carte.NomComplet} (Valeur : {c.ValeurJetonsFormatee})").ToArray();
        string choix = await page.DisplayActionSheetAsync("Choisissez la voiture de votre garage :", "Annuler", null, libelles);
        if (string.IsNullOrWhiteSpace(choix) || choix == "Annuler")
            return;

        int indexCarte = Array.IndexOf(libelles, choix);
        if (indexCarte < 0)
            return;

        CartePossedee exemplaire = choixCartes[indexCarte];
        string? texteSeuil = await page.DisplayPromptAsync(
            "Seuil minimum de vente (en Jetons)",
            $"Valeur actuelle de {exemplaire.Carte.NomComplet} : {exemplaire.ValeurJetonsFormatee}.\nÀ partir de quel cours (en Jetons) souhaitez-vous la mettre en vente automatiquement ?",
            "Créer l'ordre",
            "Annuler",
            placeholder: "Seuil minimum en Jetons",
            keyboard: Keyboard.Numeric);

        if (string.IsNullOrWhiteSpace(texteSeuil))
            return;

        string propre = texteSeuil.Replace(" ", "").Replace(',', '.');
        if (!decimal.TryParse(propre, NumberStyles.Any, CultureInfo.InvariantCulture, out decimal seuilJetons) || seuilJetons <= 0m)
        {
            await page.DisplayAlertAsync("Seuil invalide", "Veuillez saisir un seuil en Jetons strictement supérieur à zéro.", "OK");
            return;
        }

        try
        {
            string identifiantExemplaire = exemplaire.IdentifiantExemplaire ?? exemplaire.Identifiant;
            await serviceApi.CreerOrdreConditionnelAsync("sell", exemplaire.Carte, seuilJetons, identifiantExemplaire);
            OngletActifIndex = 2;
            await ChargerDonneesAsync();
            await page.DisplayAlertAsync(
                "Ordre enregistré",
                $"Votre ordre de vente automatique pour {exemplaire.Carte.NomComplet} (≥ {Carte.FormaterMontantJetons(seuilJetons)}) est actif.",
                "OK");
        }
        catch (Exception ex)
        {
            await page.DisplayAlertAsync("Erreur", ex.Message, "OK");
        }
    }

    /// <summary>
    /// Modifie le seuil en Jetons d'un ordre automatique actif
    /// </summary>
    [RelayCommand]
    public async Task ModifierSeuilOrdreAutoAsync(OrdreConditionnel? ordre)
    {
        var page = ObtenirPageActive();
        if (ordre == null || page == null)
            return;

        string? saisie = await page.DisplayPromptAsync(
            "Modifier le seuil (en Jetons)",
            $"Nouveau seuil en Jetons pour {ordre.Carte?.NomComplet ?? "cet ordre"} :",
            "Valider",
            "Annuler",
            initialValue: ordre.SeuilJetons.ToString(CultureInfo.InvariantCulture),
            keyboard: Keyboard.Numeric);

        if (string.IsNullOrWhiteSpace(saisie))
            return;

        string propre = saisie.Replace(" ", "").Replace(',', '.');
        if (!decimal.TryParse(propre, NumberStyles.Any, CultureInfo.InvariantCulture, out decimal nouveauSeuil) || nouveauSeuil <= 0m)
        {
            await page.DisplayAlertAsync("Seuil invalide", "Veuillez saisir un nombre de Jetons supérieur à zéro.", "OK");
            return;
        }

        try
        {
            await serviceApi.ModifierOrdreConditionnelAsync(ordre.Identifiant, nouveauSeuil);
            await ChargerDonneesAsync();
        }
        catch (Exception ex)
        {
            await page.DisplayAlertAsync("Modification impossible", ex.Message, "OK");
        }
    }

    /// <summary>
    /// Annule un ordre automatique actif après confirmation
    /// </summary>
    [RelayCommand]
    public async Task AnnulerOrdreAutoAsync(OrdreConditionnel? ordre)
    {
        var page = ObtenirPageActive();
        if (ordre == null || page == null)
            return;

        bool confirmer = await page.DisplayAlertAsync(
            "Annuler l'ordre automatique",
            $"Voulez-vous annuler votre consigne sur {ordre.Carte?.NomComplet} ({ordre.SeuilCompletFormate}) ?",
            "Oui, annuler",
            "Conserver");

        if (!confirmer)
            return;

        try
        {
            await serviceApi.AnnulerOrdreConditionnelAsync(ordre.Identifiant);
            await ChargerDonneesAsync();
        }
        catch (Exception ex)
        {
            await ChargerDonneesAsync();
            await page.DisplayAlertAsync("Annulation refusée", ex.Message, "OK");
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
            if (numeroPage < 1)
                numeroPage = 1;
            if (numeroPage > NombreTotalPages)
                numeroPage = NombreTotalPages;

            PageActuelle = numeroPage;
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
            v.ActualiserAffichageEnchere();
        foreach (var r in reservationsPage)
            r.ActualiserAffichageEnchere();

        MesVentes = new ObservableCollection<Offre>(ventesPage);
        MesReservations = new ObservableCollection<Offre>(reservationsPage);
        MesOrdresAuto = new ObservableCollection<OrdreConditionnel>(tousMesOrdresAuto.Skip(indexDepart).Take(TaillePage));
    }

    [RelayCommand]
    public void PageSuivante()
    {
        if (PageActuelle < NombreTotalPages)
        {
            PageActuelle = PageActuelle + 1;
            SaisiePage = PageActuelle.ToString();
            MettreAJourPageOrdres();
        }
    }

    [RelayCommand]
    public void PagePrecedente()
    {
        if (PageActuelle > 1)
        {
            PageActuelle = PageActuelle - 1;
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
        if (offre == null || offre.Carte == null)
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
