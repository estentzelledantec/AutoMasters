using System;
using System.Collections.Generic;
using AutoMasters.Modeles;
using Newtonsoft.Json;
using Xunit;

namespace AutoMasters.Tests;

/// <summary>
/// Tests unitaires des règles métier sur les modèles, les calculs décimaux, le portefeuille et les états (§9, §14.1, RM001 à RM012)
/// </summary>
public class ModelesEtReglesMetierTests
{
    #region Attributs

    #endregion

    #region Constructeurs

    public ModelesEtReglesMetierTests()
    {
    }

    #endregion

    #region Getter/Setter

    #endregion

    #region Methodes

    /// <summary>
    /// Vérifie la désérialisation JSON d'une carte renvoyée par GET /cards : le prix exact en décimal, la variation, la devise, la version, la date UTC et la rareté serveur sont conservés sans déformation ni division par 1000 (RM001, RM002, RM012).
    /// Teste : Carte.
    /// </summary>
    [Fact]
    public void Carte_DeserialisationQuoteServeur_ConserveDecimalExactEtRareteServeur_RM001_RM002_RM012()
    {
        // Vérifie que le cours officiel et la rareté renvoyés par GET /cards ne subissent aucune altération ni division par 1000
        string json = @"{
            ""id"": ""c-911"",
            ""brand"": ""Porsche"",
            ""model"": ""911 GT3 RS"",
            ""variant"": ""992"",
            ""year"": 2024,
            ""rarity"": ""legendary"",
            ""circulation"": 50,
            ""offersCount"": 2,
            ""quote"": {
                ""price"": 109297.07,
                ""change"": -1.45,
                ""currency"": ""EUR"",
                ""timestamp"": ""2026-12-01T12:00:00Z"",
                ""version"": 42
            }
        }";

        // JsonConvert.DeserializeObject transforme le texte JSON brut en instance C# de Carte (via Newtonsoft.Json).
        var carte = JsonConvert.DeserializeObject<Carte>(json)!;

        // Le suffixe "m" indique un nombre décimal exact (type decimal), indispensable pour éviter les erreurs d'arrondi financier.
        Assert.Equal(109297.07m, carte.PrixOfficiel);
        Assert.Equal(-1.45m, carte.VariationCours);
        Assert.Equal("EUR", carte.DeviseCours);
        Assert.Equal(42L, carte.VersionCours);
        Assert.Equal("LÉGENDAIRE", carte.Rarete);
        Assert.False(carte.EstVariationPositive);
        Assert.Contains("109", carte.PrixReelFormate);
        Assert.Contains("07 €", carte.PrixReelFormate);
        Assert.Contains("▼", carte.VariationCoursFormatee);
        Assert.NotNull(carte.DateCotationUtc);
        // TimeSpan.Zero confirme que le décalage horaire est nul, donc que l'horodatage est bien stocké en UTC.
        Assert.Equal(TimeSpan.Zero, carte.DateCotationUtc!.Value.Offset);
    }

    /// <summary>
    /// Vérifie le calcul et le formatage du portefeuille dans les cas clés du cahier des charges : position gagnante, position perdante, carte obtenue en don à coût nul (sans division par zéro), priorité aux totaux calculés par le serveur et portefeuille vide (EF050, EF053, RM009, RM010, REC11).
    /// Teste : Carte, CartePossedee, Portefeuille.
    /// </summary>
    [Fact]
    public void Portefeuille_CasGagnantPerdantCoutNulEtVide_RespecteCalculsServeur_EF050_EF053_RM009_RM010_REC11()
    {
        var carte1 = new Carte("c1", "Ferrari", "F40", null, 1989, 478, "legendary", 2500m, 10, "");
        var carte2 = new Carte("c2", "Alpine", "A110", "S", 2023, 300, "rare", 800m, 100, "");
        var carteDon = new Carte("c3", "Mazda", "MX-5", "NA", 1991, 115, "common", 300m, 500, "");

        // Position gagnante (+500 € soit +25 %)
        var posGagnante = new CartePossedee("cp1", carte1, valeurActuelle: 2500m, quantite: 1, prixAchat: 2000m);
        Assert.True(posGagnante.EstEnGain);
        Assert.Equal(500m, posGagnante.GainPerte);
        Assert.Contains("▲ +", posGagnante.GainPerteFormate);
        Assert.Contains("+25,00 %", posGagnante.GainPerteFormate);

        // Position perdante (-200 € soit -20 %)
        var posPerdante = new CartePossedee("cp2", carte2, valeurActuelle: 800m, quantite: 1, prixAchat: 1000m);
        Assert.False(posPerdante.EstEnGain);
        Assert.Equal(-200m, posPerdante.GainPerte);
        Assert.Contains("▼ ", posPerdante.GainPerteFormate);
        Assert.Contains("-20,00 %", posPerdante.GainPerteFormate);

        // Position reçue en don avec coût d'acquisition nul (RM009 / EF052 : pas de division par zéro)
        var posDon = new CartePossedee("cp3", carteDon, valeurActuelle: 300m, quantite: 1, prixAchat: 0m);
        Assert.True(posDon.EstEnGain);
        Assert.Contains("Don / Dotation", posDon.CoutAcquisitionFormate);
        Assert.Contains("coût nul", posDon.GainPerteFormate);

        // Portefeuille privilégiant les totaux officiels du serveur (RM010)
        var portefeuille = new Portefeuille(new List<CartePossedee> { posGagnante, posPerdante, posDon }, solde: 1450.50m, devise: "EUR")
        {
            ValeurTotaleServeur = 3600.00m,
            TotalGainPerteServeur = 600.00m,
            PourcentagePerformanceServeur = 20.00m
        };

        Assert.Equal(3, portefeuille.NombreTotalCartes);
        Assert.Equal(3600.00m, portefeuille.ValeurTotale);
        Assert.Equal(600.00m, portefeuille.TotalGainPerte);
        Assert.Equal(Carte.FormaterMontant(1450.50m, "EUR"), portefeuille.SoldeFormate);

        // Portefeuille vide (REC11)
        var portefeuilleVide = new Portefeuille();
        Assert.Equal(0, portefeuilleVide.NombreTotalCartes);
        Assert.Equal(0m, portefeuilleVide.ValeurTotale);
        Assert.Equal(0m, portefeuilleVide.TotalGainPerte);
    }

    /// <summary>
    /// Vérifie qu'une offre réservée par l'utilisateur courant peut être confirmée tant que sa date d'expiration n'est pas dépassée, puis interdit automatiquement la confirmation dès l'expiration (RM004, REC08).
    /// Teste : Offre, Carte.
    /// </summary>
    [Fact]
    public void Offre_ExpirationReservation_DesactiveConfirmationAchat_RM004_REC08()
    {
        var carte = new Carte("c1", "BMW", "M3", "E46", 2004, 343, "epic", 1200m, 80, "");
        var offre = new Offre("off-1", "copie-1", 1250m, "alice", "reserved", carte)
        {
            UtilisateurCourant = "bob",
            EstReservee = true,
            ReservePar = "bob",
            DateExpiration = DateTime.UtcNow.AddMinutes(4)
        };

        // Tant que la réservation n'a pas expiré, Bob peut confirmer son achat
        Assert.True(offre.EstReserveeActivement);
        Assert.True(offre.PeutConfirmerReservation);
        Assert.True(offre.EstAchetableParMoi);

        // Dès que l'horodatage d'expiration est dépassé, l'action de confirmation disparaît (REC08)
        offre.DateExpiration = DateTime.UtcNow.AddSeconds(-2);
        Assert.True(offre.ReservationEstExpiree);
        Assert.False(offre.EstReserveeActivement);
        Assert.False(offre.PeutConfirmerReservation);
        Assert.False(offre.EstAchetableParMoi);
    }

    /// <summary>
    /// Vérifie que les six statuts d'un ordre conditionnel (actif, en cours, exécuté, annulé, expiré, rejeté) sont bien différenciés et que seul un ordre actif reste éligible à une modification ou annulation (EF042, EF043).
    /// Teste : OrdreConditionnel, Carte.
    /// </summary>
    [Fact]
    public void OrdreConditionnel_DistinctionEtatsEtEligibiliteModification_EF042_EF043()
    {
        var carte = new Carte("c1", "Audi", "RS6", "Avant", 2024, 630, "epic", 1900m, 60, "");

        var ordreActif = new OrdreConditionnel("o1", "bob", "buy", carte, 1750m, statut: "active");
        var ordreEnCours = new OrdreConditionnel("o2", "bob", "buy", carte, 1750m, statut: "executing");
        var ordreExecute = new OrdreConditionnel("o3", "bob", "sell", carte, 2100m, "cp1", statut: "executed");
        var ordreAnnule = new OrdreConditionnel("o4", "bob", "buy", carte, 1500m, statut: "cancelled");
        var ordreExpire = new OrdreConditionnel("o5", "bob", "buy", carte, 1500m, statut: "expired");
        var ordreRejete = new OrdreConditionnel("o6", "bob", "buy", carte, 1500m, statut: "rejected");

        Assert.True(ordreActif.EstActif);
        Assert.False(ordreEnCours.EstActif);
        Assert.False(ordreExecute.EstActif);
        Assert.False(ordreAnnule.EstActif);
        Assert.False(ordreExpire.EstActif);
        Assert.False(ordreRejete.EstActif);

        Assert.Contains("ACTIF", ordreActif.StatutLibelle);
        Assert.Contains("EN COURS", ordreEnCours.StatutLibelle);
        Assert.Contains("EXÉCUTÉ", ordreExecute.StatutLibelle);
        Assert.Contains("ANNULÉ", ordreAnnule.StatutLibelle);
        Assert.Contains("EXPIRÉ", ordreExpire.StatutLibelle);
        Assert.Contains("REJETÉ", ordreRejete.StatutLibelle);
    }

    /// <summary>
    /// Vérifie qu'un reçu de transaction n'est considéré comme validé par le serveur que s'il comporte un identifiant de transaction non vide et un statut positif (RM005).
    /// Teste : RecuTransaction.
    /// </summary>
    [Fact]
    public void RecuTransaction_ExigeIdentifiantEtStatutPositif_RM005()
    {
        var recuSansId = new RecuTransaction("", "completed", 500m);
        var recuEchec = new RecuTransaction("tx-99", "failed", 500m);
        var recuValide = new RecuTransaction("tx-100", "completed", 500m, "EUR");

        Assert.False(recuSansId.EstValideParServeur);
        Assert.False(recuEchec.EstValideParServeur);
        Assert.True(recuValide.EstValideParServeur);
    }

    /// <summary>
    /// Vérifie que EstValideParServeur refuse strictement pending, processing, les états intermédiaires, les échecs et un statut absent ou vide même lorsqu'un identifiant de transaction est présent (RM005).
    /// Teste : RecuTransaction.
    /// </summary>
    [Theory]
    [InlineData("pending", true)]
    [InlineData("processing", true)]
    [InlineData("in_progress", true)]
    [InlineData("queued", true)]
    [InlineData("", true)]
    [InlineData("   ", true)]
    [InlineData("failed", false)]
    [InlineData("rejected", false)]
    [InlineData("cancelled", false)]
    [InlineData("error", false)]
    [InlineData("unknown", false)]
    public void RecuTransaction_RefusePendingProcessingAbsentEtEchecs_RM005(string statutServeur, bool attenduEnTraitement)
    {
        var recu = new RecuTransaction("tx-non-final-1", statutServeur, 1200m, "EUR");

        // Aucun statut non final, absent ou en échec ne doit être accepté comme achat confirmé
        Assert.False(recu.EstValideParServeur);
        Assert.Equal(attenduEnTraitement, recu.EstEnTraitement);
    }

    /// <summary>
    /// Vérifie que EstValideParServeur accepte uniquement les statuts finaux positifs explicites accompagnés d'un identifiant serveur (RM005).
    /// Teste : RecuTransaction.
    /// </summary>
    [Theory]
    [InlineData("completed")]
    [InlineData("succeeded")]
    [InlineData("confirmed")]
    [InlineData("executed")]
    [InlineData("filled")]
    [InlineData("ok")]
    public void RecuTransaction_AccepteStatutsFinauxPositifsExplicites_RM005(string statutPositif)
    {
        var recu = new RecuTransaction("tx-final-200", statutPositif, 950m, "EUR");

        Assert.True(recu.EstValideParServeur);
        Assert.False(recu.EstEnTraitement);
    }

    #endregion
}
