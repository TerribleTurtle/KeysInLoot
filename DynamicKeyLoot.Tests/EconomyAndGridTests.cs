using System.Collections.Frozen;
using System.Runtime.CompilerServices;
using DynamicKeyLoot.Core;
using DynamicKeyLoot.Features;
using DynamicKeyLoot.Tests.Simulation;
using SPTarkov.Server.Core.Helpers.Items;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Helpers.Ragfair;
using SPTarkov.Server.Core.Helpers.Traders;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.Hideout;
using SPTarkov.Server.Core.Models.Eft.Ragfair;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Spt.Config;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Services.Items;
using SPTarkov.Server.Core.Services.Ragfair;
using SPTarkov.Server.Core.Utils;
using SPTarkov.Server.Core.Utils.Cloners;
using SPTarkov.Server.Core.Utils.Json;

namespace DynamicKeyLoot.Tests;

public sealed class EconomyAndGridTests
{
    private static readonly MongoId TherapistId = new("54cb57776803fa99248b456e");
    private static readonly MongoId LabsAccessCardId = new("5c94bbff86f7747ee735c08f");
    private static readonly MongoId YellowKeycardId = new("5c1d0d6d86f7744bb2683e1f");
    private static readonly MongoId Dorm314MarkedKeyId = new("5780cf7f2459777de4559322");
    private static readonly MongoId Dorm308KeyId = new("5780cf722459777a5108b9a1");
    private static readonly MongoId ColdStorageKeyId = new("61a6446f4b5f8b70f451b166");
    private static readonly MongoId MoneyBaseclassId = new("543be5dd4bdc2deb348b4569");
    private static readonly MongoId GpuTemplateId = new("57347ca924597744596b4e71");

    [Theory]
    [InlineData("Hardcore")]
    [InlineData("Balanced")]
    [InlineData("Casual")]
    public async Task BuiltInPresets_ShouldPerformZeroPriceOrFenceMutationsByDefault(string preset)
    {
        var snapshot = SptDatabaseLoader.LoadGoldenFixture();
        var baselineEnv = snapshot.CreateFreshEnvironment();
        var baselineHandbook = baselineEnv.TemplateTable.Handbook.Items
            .Where(h => h.Price.HasValue)
            .ToDictionary(h => h.Id, h => h.Price!.Value);
        var baselinePrices = new Dictionary<MongoId, double>(baselineEnv.TemplateTable.Prices);
        int baselineFenceCount = baselineEnv.TraderConfig.Fence!.Blacklist!.Count;

        var ctx = await ContainerLootSimulator.ExecuteModInMemoryAsync(snapshot, preset);

        Assert.Equal(baselineFenceCount, ctx.Environment.TraderConfig.Fence!.Blacklist!.Count);

        foreach (var hb in ctx.Environment.TemplateTable.Handbook.Items)
        {
            if (hb.Price.HasValue && baselineHandbook.TryGetValue(hb.Id, out double orig))
            {
                Assert.Equal(orig, hb.Price.Value);
            }
        }

        foreach (var (id, origPrice) in baselinePrices)
        {
            Assert.Equal(origPrice, ctx.Environment.TemplateTable.Prices[id]);
        }

        // Therapist LL4 cash Labs access keycard stays at exact 166,500 RUB
        double labsCardRub = FindTherapistCashLabsCardPrice(ctx.Environment);
        Assert.Equal(166_500.0, labsCardRub);
    }

    [Fact]
    public async Task BanKeysFromFence_WhenOptedIn_ShouldBlacklistAllCatalogedKeys()
    {
        var snapshot = SptDatabaseLoader.LoadGoldenFixture();
        var ctx = await ContainerLootSimulator.ExecuteModInMemoryAsync(
            snapshot,
            "Hardcore",
            cfg => cfg.BanKeysFromFence = true);

        foreach (var key in ctx.KeyCatalog.Keys)
        {
            Assert.Contains(key.Id, ctx.Environment.TraderConfig.Fence!.Blacklist!);
        }
    }

    [Fact]
    public async Task EconomyFeature_WhenCustomMultipliersSet_ShouldReconcileAllPriceRegimesWithoutDoubleScaling()
    {
        var snapshot = SptDatabaseLoader.LoadGoldenFixture();
        var baseEnv = snapshot.CreateFreshEnvironment();
        double origLabsHb = baseEnv.TemplateTable.Handbook.Items.First(h => h.Id == LabsAccessCardId).Price!.Value;
        double origLabsFlea = baseEnv.TemplateTable.Prices[LabsAccessCardId];

        var simCtx = await ContainerLootSimulator.ExecuteModInMemoryAsync(
            snapshot,
            "Balanced",
            cfg =>
            {
                cfg.TraderPriceMultiplier = 0.50;
                cfg.FleaPriceMultiplier = 0.80;
            });

        // Verify Therapist LL4 cash Labs access card scaled ONCE by 0.50x (166,500 -> 83,250 RUB), while item barters stay untouched!
        Assert.Equal(83_250.0, FindTherapistCashLabsCardPrice(simCtx.Environment));
        VerifyAllItemBartersUntouched(baseEnv, simCtx.Environment);

        var cfgA = simCtx.ConfigProvider;

        // Case A: Vanilla SPT UseHandbookPrice == true (RagfairCallbacks overwrites Prices from scaled Handbook between 499900 and 1000000)
        var envA = snapshot.CreateFreshEnvironment();
        envA.RagfairConfig.Dynamic.GenerateBaseFleaPrices.UseHandbookPrice = true;
        var econA = new EconomyFeature(
            cfgA,
            simCtx.KeyCatalog,
            envA.TemplateTable,
            envA.TradersTable,
            envA.TraderConfig,
            envA.RagfairConfig,
            TestLoggerProxy.Create<EconomyFeature>());

        econA.Apply();
        envA.TemplateTable.Prices[LabsAccessCardId] = envA.TemplateTable.Handbook.Items.First(h => h.Id == LabsAccessCardId).Price!.Value;
        econA.ReconcilePostLoad();

        Assert.Equal(Math.Round(origLabsHb * 0.50, MidpointRounding.AwayFromZero),
            envA.TemplateTable.Handbook.Items.First(h => h.Id == LabsAccessCardId).Price!.Value);
        Assert.InRange(
            Math.Abs(envA.TemplateTable.Prices[LabsAccessCardId] - Math.Round(origLabsHb * 0.80, MidpointRounding.AwayFromZero)),
            0.0,
            1.0);
        Assert.Equal(83_250.0, FindTherapistCashLabsCardPrice(envA));

        // Case B: LiveFleaPrices (999998) sets UseHandbookPrice = false and writes fresh 1.0x market prices right before PostLoad
        var envB = snapshot.CreateFreshEnvironment();
        envB.RagfairConfig.Dynamic.GenerateBaseFleaPrices.UseHandbookPrice = false;
        var econB = new EconomyFeature(
            cfgA,
            simCtx.KeyCatalog,
            envB.TemplateTable,
            envB.TradersTable,
            envB.TraderConfig,
            envB.RagfairConfig,
            TestLoggerProxy.Create<EconomyFeature>());

        econB.Apply();
        envB.TemplateTable.Prices[LabsAccessCardId] = origLabsFlea;
        econB.ReconcilePostLoad();

        Assert.Equal(Math.Round(origLabsFlea * 0.80, MidpointRounding.AwayFromZero), envB.TemplateTable.Prices[LabsAccessCardId]);
        Assert.Equal(83_250.0, FindTherapistCashLabsCardPrice(envB));

        // Case C: UseHandbookPrice == false WITHOUT LiveFleaPrices overwriting Prices -> must NOT double-scale (0.80x, never 0.64x)!
        var envC = snapshot.CreateFreshEnvironment();
        envC.RagfairConfig.Dynamic.GenerateBaseFleaPrices.UseHandbookPrice = false;
        var econC = new EconomyFeature(
            cfgA,
            simCtx.KeyCatalog,
            envC.TemplateTable,
            envC.TradersTable,
            envC.TraderConfig,
            envC.RagfairConfig,
            TestLoggerProxy.Create<EconomyFeature>());

        econC.Apply();
        econC.ReconcilePostLoad();
        Assert.Equal(Math.Round(origLabsFlea * 0.80, MidpointRounding.AwayFromZero), envC.TemplateTable.Prices[LabsAccessCardId]);

        // Case D: traderPriceMultiplier == 0.0 with fleaPriceMultiplier == 0.80 under UseHandbookPrice == true -> Flea still 0.80x!
        var envD = snapshot.CreateFreshEnvironment();
        envD.RagfairConfig.Dynamic.GenerateBaseFleaPrices.UseHandbookPrice = true;
        var cfgZeroTrader = new ConfigProvider(
            ConfigLoader.Resolve(new DynamicKeyLootConfig
            {
                Preset = "Balanced",
                TraderPriceMultiplier = 0.0,
                FleaPriceMultiplier = 0.80
            }),
            AppContext.BaseDirectory);
        var econD = new EconomyFeature(
            cfgZeroTrader,
            simCtx.KeyCatalog,
            envD.TemplateTable,
            envD.TradersTable,
            envD.TraderConfig,
            envD.RagfairConfig,
            TestLoggerProxy.Create<EconomyFeature>());
        econD.Apply();
        envD.TemplateTable.Prices[LabsAccessCardId] = 0.0;
        econD.ReconcilePostLoad();
        Assert.Equal(Math.Round(origLabsFlea * 0.80, MidpointRounding.AwayFromZero), envD.TemplateTable.Prices[LabsAccessCardId]);

        // Positive price floor clamp (>= 1 RUB)
        Assert.Equal(1.0, EconomyFeature.ScalePriceValue(10.0, 0.001));
        Assert.Equal(0.0, EconomyFeature.ScalePriceValue(10.0, 0.0));
    }

    [Fact]
    public async Task ContainerGridFeature_ShouldPreserve2x2JacketsOnAllPresets_SetCasualMaxCount2_AndSupportCustomGrids()
    {
        var snapshot = SptDatabaseLoader.LoadGoldenFixture();

        var hardcore = await ContainerLootSimulator.ExecuteModInMemoryAsync(snapshot, "Hardcore");
        var balanced = await ContainerLootSimulator.ExecuteModInMemoryAsync(snapshot, "Balanced");
        var casual = await ContainerLootSimulator.ExecuteModInMemoryAsync(snapshot, "Casual");

        foreach (var ctx in new[] { hardcore, balanced })
        {
            var j = ContainerLootSimulator.ReadContainerGridLimits(ctx.Environment.TemplateTable, BalanceConstants.StandardJacketTemplateId);
            Assert.Equal((2, 2, 1), j);
        }

        // Casual keeps 2x2 Jacket grid untouched while raising MaxCount to 2 for its [1: 72%, 2: 28%] rolls
        var casualJacket = ContainerLootSimulator.ReadContainerGridLimits(casual.Environment.TemplateTable, BalanceConstants.StandardJacketTemplateId);
        var casualLabJacket = ContainerLootSimulator.ReadContainerGridLimits(casual.Environment.TemplateTable, BalanceConstants.LabyrinthJacketTemplateId);
        Assert.Equal((2, 2, 2), casualJacket);
        Assert.Equal((2, 2, 2), casualLabJacket);

        // Casual leaves Duffles, Dead Scavs, Filing Cabinets, and Safes completely untouched
        var vanillaEnv = snapshot.CreateFreshEnvironment();
        foreach (MongoId untouchedId in new[]
                 {
                     BalanceConstants.StandardDuffleBagTemplateId,
                     BalanceConstants.StandardDeadScavTemplateId,
                     BalanceConstants.FilingCabinetDrawerTemplateId,
                     BalanceConstants.StandardSafeTemplateId
                 })
        {
            Assert.Equal(
                ContainerLootSimulator.ReadContainerGridLimits(vanillaEnv.TemplateTable, untouchedId),
                ContainerLootSimulator.ReadContainerGridLimits(casual.Environment.TemplateTable, untouchedId));
        }

        // Custom 3x3 expands 2x2 Jackets without shrinking 4x3 Duffles or 4x4 Dead Scavs, and never touches Filing Cabinets/Safes/CustomContainerTargets
        var customTargetId = BalanceConstants.ExcludedCashOnlyTellerSafeBankId;
        var customCtx = await ContainerLootSimulator.ExecuteModInMemoryAsync(
            snapshot,
            "Custom",
            cfg =>
            {
                cfg.Custom = new CustomPresetConfig
                {
                    OverrideLootDistribution = true,
                    MinCellsH = 3,
                    MinCellsV = 3,
                    CustomContainerTargets = new Dictionary<string, double>
                    {
                        [customTargetId.ToString()] = 5.0
                    }
                };
            });

        Assert.Equal((3, 3, 9), ContainerLootSimulator.ReadContainerGridLimits(customCtx.Environment.TemplateTable, BalanceConstants.StandardJacketTemplateId));
        var customDuffle = ContainerLootSimulator.ReadContainerGridLimits(customCtx.Environment.TemplateTable, BalanceConstants.StandardDuffleBagTemplateId);
        var customDeadScav = ContainerLootSimulator.ReadContainerGridLimits(customCtx.Environment.TemplateTable, BalanceConstants.StandardDeadScavTemplateId);
        Assert.Equal(4, customDuffle.CellsH);
        Assert.Equal(3, customDuffle.CellsV);
        Assert.Equal(4, customDeadScav.CellsH);
        Assert.Equal(4, customDeadScav.CellsV);
        Assert.Equal(
            ContainerLootSimulator.ReadContainerGridLimits(vanillaEnv.TemplateTable, BalanceConstants.FilingCabinetDrawerTemplateId),
            ContainerLootSimulator.ReadContainerGridLimits(customCtx.Environment.TemplateTable, BalanceConstants.FilingCabinetDrawerTemplateId));
        Assert.Equal(
            ContainerLootSimulator.ReadContainerGridLimits(vanillaEnv.TemplateTable, customTargetId),
            ContainerLootSimulator.ReadContainerGridLimits(customCtx.Environment.TemplateTable, customTargetId));

        // Verify GetVanillaGridArea / GetPostGridArea across standard containers (2x2 -> 4, 4x3 -> 12, 4x4 -> 16)
        Assert.Equal(4, balanced.GridFeature.GetVanillaGridArea(BalanceConstants.StandardJacketTemplateId));
        Assert.Equal(4, balanced.GridFeature.GetPostGridArea(BalanceConstants.StandardJacketTemplateId));
        Assert.Equal(12, balanced.GridFeature.GetVanillaGridArea(BalanceConstants.StandardDuffleBagTemplateId));
        Assert.Equal(12, balanced.GridFeature.GetPostGridArea(BalanceConstants.StandardDuffleBagTemplateId));
        Assert.Equal(16, balanced.GridFeature.GetVanillaGridArea(BalanceConstants.StandardDeadScavTemplateId));
        Assert.Equal(16, balanced.GridFeature.GetPostGridArea(BalanceConstants.StandardDeadScavTemplateId));

        // Custom 3x3 expands Jacket area (4 -> 9) without shrinking Duffle (12 -> 12) or Dead Scav (16 -> 16)
        Assert.Equal(4, customCtx.GridFeature.GetVanillaGridArea(BalanceConstants.StandardJacketTemplateId));
        Assert.Equal(9, customCtx.GridFeature.GetPostGridArea(BalanceConstants.StandardJacketTemplateId));
        Assert.Equal(12, customCtx.GridFeature.GetVanillaGridArea(BalanceConstants.StandardDuffleBagTemplateId));
        Assert.Equal(12, customCtx.GridFeature.GetPostGridArea(BalanceConstants.StandardDuffleBagTemplateId));
        Assert.Equal(16, customCtx.GridFeature.GetVanillaGridArea(BalanceConstants.StandardDeadScavTemplateId));
        Assert.Equal(16, customCtx.GridFeature.GetPostGridArea(BalanceConstants.StandardDeadScavTemplateId));
        Assert.Equal(0, customCtx.GridFeature.GetVanillaGridArea(new MongoId("000000000000000000000001")));
        Assert.Equal(0, customCtx.GridFeature.GetPostGridArea(new MongoId("000000000000000000000001")));

        // Verify MaxCount == 0 ("uncapped" in EFT) is preserved untouched on Casual Duffle when newCap == oldCap
        var zeroMaxEnv = snapshot.CreateFreshEnvironment();
        zeroMaxEnv.TemplateTable.Items[BalanceConstants.StandardDuffleBagTemplateId].Properties!.Grids!.First().Properties!.MaxCount = 0;
        var gridZero = new ContainerGridFeature(casual.ConfigProvider, zeroMaxEnv.TemplateTable, TestLoggerProxy.Create<ContainerGridFeature>());
        gridZero.Apply();
        Assert.Equal(0, zeroMaxEnv.TemplateTable.Items[BalanceConstants.StandardDuffleBagTemplateId].Properties!.Grids!.First().Properties!.MaxCount);
    }

    [Fact]
    public void EconomyFeature_RealRagfairOfferService_LiveFleaPricesUnregeneratedAndWornKeys_ShouldScaleUniformlyWithoutTouchingItemsCost()
    {
        var snapshot = SptDatabaseLoader.LoadGoldenFixture();
        var env = snapshot.CreateFreshEnvironment();
        env.RagfairConfig.Dynamic.GenerateBaseFleaPrices.UseHandbookPrice = true;

        var configProvider = new ConfigProvider(
            ConfigLoader.Resolve(new DynamicKeyLootConfig
            {
                Preset = "Balanced",
                TraderPriceMultiplier = 0.50,
                FleaPriceMultiplier = 0.80
            }),
            AppContext.BaseDirectory);
        var keyCatalog = CreateHydratedCatalog(configProvider, env);
        var offerService = CreateRealRagfairOfferService(env);

        double origDormHb = env.TemplateTable.Handbook.Items.First(h => h.Id == Dorm314MarkedKeyId).Price!.Value;
        double expectedPostTraderHb = EconomyFeature.ScalePriceValue(origDormHb, 0.50);
        int dormMaxUses = env.TemplateTable.Items[Dorm314MarkedKeyId].Properties!.MaximumNumberOfUsage!.Value;
        int halfUsed = dormMaxUses / 2;
        double wornFraction = (dormMaxUses - halfUsed) / (double)dormMaxUses;

        var econ = new EconomyFeature(
            configProvider,
            keyCatalog,
            env.TemplateTable,
            env.TradersTable,
            env.TraderConfig,
            env.RagfairConfig,
            offerService,
            TestLoggerProxy.Create<EconomyFeature>());

        // 499,900: Early Apply scales Handbook by 0.50x and snapshots UseHandbookPrice == true + post-trader Handbook prices
        econ.Apply();
        Assert.Equal(expectedPostTraderHb, env.TemplateTable.Handbook.Items.First(h => h.Id == Dorm314MarkedKeyId).Price!.Value);

        // 900,000: RagfairCallbacks generates initial NPC offers around post-trader Handbook price (with static Handbook ItemsCost)
        double freshReq = Math.Round(expectedPostTraderHb * 1.05, MidpointRounding.AwayFromZero);
        double wornReq = Math.Round(expectedPostTraderHb * wornFraction * 0.95, MidpointRounding.AwayFromZero);

        RagfairOffer freshNpcOffer = CreateFleaOffer(
            Dorm314MarkedKeyId,
            OfferCreator.FakePlayer,
            reqTemplate: BalanceConstants.RoubleTemplateId,
            reqCount: freshReq,
            summaryCost: freshReq,
            requirementsCost: freshReq,
            itemsCost: expectedPostTraderHb);

        RagfairOffer wornNpcOffer = CreateFleaOffer(
            Dorm314MarkedKeyId,
            OfferCreator.FakePlayer,
            reqTemplate: BalanceConstants.RoubleTemplateId,
            reqCount: wornReq,
            summaryCost: wornReq,
            requirementsCost: wornReq,
            itemsCost: expectedPostTraderHb,
            usedKeyCharges: halfUsed);

        RagfairOffer barterNpcOffer = CreateFleaOffer(
            Dorm314MarkedKeyId,
            OfferCreator.FakePlayer,
            reqTemplate: GpuTemplateId,
            reqCount: 2,
            summaryCost: 1_200_000,
            requirementsCost: 1_200_000,
            itemsCost: expectedPostTraderHb);

        RagfairOffer traderOffer = CreateFleaOffer(
            Dorm314MarkedKeyId,
            OfferCreator.Trader,
            reqTemplate: BalanceConstants.RoubleTemplateId,
            reqCount: expectedPostTraderHb,
            summaryCost: expectedPostTraderHb,
            requirementsCost: expectedPostTraderHb,
            itemsCost: expectedPostTraderHb);

        RagfairOffer playerOffer = CreateFleaOffer(
            Dorm314MarkedKeyId,
            OfferCreator.Player,
            reqTemplate: BalanceConstants.RoubleTemplateId,
            reqCount: 2_500_000,
            summaryCost: 2_500_000,
            requirementsCost: 2_500_000,
            itemsCost: expectedPostTraderHb);

        offerService.AddOffer(freshNpcOffer);
        offerService.AddOffer(wornNpcOffer);
        offerService.AddOffer(barterNpcOffer);
        offerService.AddOffer(traderOffer);
        offerService.AddOffer(playerOffer);

        // 999,998: LiveFleaPrices flips UseHandbookPrice = false and writes fresh market price WITHOUT regenerating offers
        const double liveMarketPrice = 2_000_000.0;
        env.RagfairConfig.Dynamic.GenerateBaseFleaPrices.UseHandbookPrice = false;
        env.TemplateTable.Prices[Dorm314MarkedKeyId] = liveMarketPrice;

        // 1,000,000: ReconcilePostLoad reconciles Prices[id] to 1,600,000 and scales ALL un-regenerated NPC offers uniformly
        econ.ReconcilePostLoad();

        double targetFleaPrice = EconomyFeature.ScalePriceValue(liveMarketPrice, 0.80);
        double expectedUniformRatio = targetFleaPrice / expectedPostTraderHb;

        Assert.Equal(targetFleaPrice, env.TemplateTable.Prices[Dorm314MarkedKeyId]);
        Assert.Equal(EconomyFeature.ScalePriceValue(freshReq, expectedUniformRatio), freshNpcOffer.Requirements!.First().Count);
        Assert.Equal(EconomyFeature.ScalePriceValue(freshReq, expectedUniformRatio), freshNpcOffer.SummaryCost);
        Assert.Equal(EconomyFeature.ScalePriceValue(freshReq, expectedUniformRatio), freshNpcOffer.RequirementsCost);
        Assert.Equal(expectedPostTraderHb, freshNpcOffer.ItemsCost);

        Assert.Equal(EconomyFeature.ScalePriceValue(wornReq, expectedUniformRatio), wornNpcOffer.Requirements!.First().Count);
        Assert.Equal(EconomyFeature.ScalePriceValue(wornReq, expectedUniformRatio), wornNpcOffer.SummaryCost);
        Assert.Equal(EconomyFeature.ScalePriceValue(wornReq, expectedUniformRatio), wornNpcOffer.RequirementsCost);
        Assert.Equal(expectedPostTraderHb, wornNpcOffer.ItemsCost);

        // Barter, Trader, and real Player offers remain 100% untouched
        Assert.Equal(2, barterNpcOffer.Requirements!.First().Count);
        Assert.Equal(1_200_000, barterNpcOffer.SummaryCost);
        Assert.Equal(expectedPostTraderHb, barterNpcOffer.ItemsCost);

        Assert.Equal(expectedPostTraderHb, traderOffer.Requirements!.First().Count);
        Assert.Equal(expectedPostTraderHb, traderOffer.SummaryCost);

        Assert.Equal(2_500_000, playerOffer.Requirements!.First().Count);
        Assert.Equal(2_500_000, playerOffer.SummaryCost);
    }

    [Fact]
    public void EconomyFeature_RealRagfairOfferService_LiveFleaPricesWithFleaMultOneAndTraderMultCustom_ShouldReconcileUnregeneratedOffers()
    {
        var snapshot = SptDatabaseLoader.LoadGoldenFixture();
        var env = snapshot.CreateFreshEnvironment();
        env.RagfairConfig.Dynamic.GenerateBaseFleaPrices.UseHandbookPrice = true;
        typeof(GenerateFleaPrices).GetProperty("ItemTplMultiplierOverride")!.SetValue(
            env.RagfairConfig.Dynamic.GenerateBaseFleaPrices,
            new Dictionary<MongoId, double> { [Dorm314MarkedKeyId] = 1.8 });

        var configProvider = new ConfigProvider(
            ConfigLoader.Resolve(new DynamicKeyLootConfig
            {
                Preset = "Balanced",
                TraderPriceMultiplier = 0.50,
                FleaPriceMultiplier = 1.00
            }),
            AppContext.BaseDirectory);
        var keyCatalog = CreateHydratedCatalog(configProvider, env);
        var offerService = CreateRealRagfairOfferService(env);

        double origDormHb = env.TemplateTable.Handbook.Items.First(h => h.Id == Dorm314MarkedKeyId).Price!.Value;
        double postTraderHb = EconomyFeature.ScalePriceValue(origDormHb, 0.50);
        double ragfair900kBase = postTraderHb * 1.8;

        var econ = new EconomyFeature(
            configProvider,
            keyCatalog,
            env.TemplateTable,
            env.TradersTable,
            env.TraderConfig,
            env.RagfairConfig,
            offerService,
            TestLoggerProxy.Create<EconomyFeature>());

        econ.Apply();

        RagfairOffer unregeneratedOffer = CreateFleaOffer(
            Dorm314MarkedKeyId,
            OfferCreator.FakePlayer,
            reqTemplate: BalanceConstants.RoubleTemplateId,
            reqCount: ragfair900kBase,
            summaryCost: ragfair900kBase,
            requirementsCost: ragfair900kBase,
            itemsCost: postTraderHb);
        offerService.AddOffer(unregeneratedOffer);

        const double liveMarketPrice = 1_800_000.0;
        env.RagfairConfig.Dynamic.GenerateBaseFleaPrices.UseHandbookPrice = false;
        env.TemplateTable.Prices[Dorm314MarkedKeyId] = liveMarketPrice;

        econ.ReconcilePostLoad();

        Assert.Equal(liveMarketPrice, env.TemplateTable.Prices[Dorm314MarkedKeyId]);
        Assert.Equal(liveMarketPrice, unregeneratedOffer.SummaryCost);
        Assert.Equal(liveMarketPrice, unregeneratedOffer.RequirementsCost);
        Assert.Equal(postTraderHb, unregeneratedOffer.ItemsCost);
    }

    [Fact]
    public void EconomyFeature_RealRagfairOfferService_RegeneratedVarianceNearEarlyWritten_AndWornRegenerated_ShouldScaleUniformlyWithoutSplitting()
    {
        var snapshot = SptDatabaseLoader.LoadGoldenFixture();

        // Sub-case A: Regenerated 0.8x-1.2x NPC offers around 2.1M while earlyWritten is 2.0M -> ALL 5 offers scale uniformly by 0.80x
        var envA = snapshot.CreateFreshEnvironment();
        envA.RagfairConfig.Dynamic.GenerateBaseFleaPrices.UseHandbookPrice = false;
        envA.TemplateTable.Prices[Dorm314MarkedKeyId] = 2_500_000.0;

        var configProvider = new ConfigProvider(
            ConfigLoader.Resolve(new DynamicKeyLootConfig
            {
                Preset = "Balanced",
                TraderPriceMultiplier = 1.00,
                FleaPriceMultiplier = 0.80
            }),
            AppContext.BaseDirectory);
        var catalogA = CreateHydratedCatalog(configProvider, envA);
        var offerServiceA = CreateRealRagfairOfferService(envA);
        double staticHbA = envA.TemplateTable.Handbook.Items.First(h => h.Id == Dorm314MarkedKeyId).Price!.Value;

        var econA = new EconomyFeature(
            configProvider,
            catalogA,
            envA.TemplateTable,
            envA.TradersTable,
            envA.TraderConfig,
            envA.RagfairConfig,
            offerServiceA,
            TestLoggerProxy.Create<EconomyFeature>());

        econA.Apply();
        Assert.Equal(2_000_000.0, envA.TemplateTable.Prices[Dorm314MarkedKeyId]);

        const double liveRegeneratedPrice = 2_100_000.0;
        envA.TemplateTable.Prices[Dorm314MarkedKeyId] = liveRegeneratedPrice;

        double[] varianceMultipliers = [0.82, 0.91, 1.00, 1.09, 1.18];
        var regeneratedOffers = new List<RagfairOffer>();
        foreach (double mult in varianceMultipliers)
        {
            double price = Math.Round(liveRegeneratedPrice * mult, MidpointRounding.AwayFromZero);
            RagfairOffer offer = CreateFleaOffer(
                Dorm314MarkedKeyId,
                OfferCreator.FakePlayer,
                reqTemplate: BalanceConstants.RoubleTemplateId,
                reqCount: price,
                summaryCost: price,
                requirementsCost: price,
                itemsCost: staticHbA);
            offerServiceA.AddOffer(offer);
            regeneratedOffers.Add(offer);
        }

        econA.ReconcilePostLoad();

        Assert.Equal(1_680_000.0, envA.TemplateTable.Prices[Dorm314MarkedKeyId]);
        for (int i = 0; i < varianceMultipliers.Length; i++)
        {
            double origOfferPrice = Math.Round(liveRegeneratedPrice * varianceMultipliers[i], MidpointRounding.AwayFromZero);
            double expectedScaled = EconomyFeature.ScalePriceValue(origOfferPrice, 0.80);
            Assert.Equal(expectedScaled, regeneratedOffers[i].Requirements!.First().Count);
            Assert.Equal(expectedScaled, regeneratedOffers[i].SummaryCost);
            Assert.Equal(expectedScaled, regeneratedOffers[i].RequirementsCost);
            Assert.Equal(staticHbA, regeneratedOffers[i].ItemsCost);
        }

        // Sub-case B: Regenerated worn key whose raw RequirementsCost (90k) is closer to ragfair900kBase (100k) than livePrice (300k),
        // but normalizing worn condition (30% remaining -> 90k / 0.3 = 300k) correctly identifies the regenerated livePrice batch!
        var envB = snapshot.CreateFreshEnvironment();
        envB.RagfairConfig.Dynamic.GenerateBaseFleaPrices.UseHandbookPrice = true;
        envB.TemplateTable.Handbook.Items.First(h => h.Id == Dorm314MarkedKeyId).Price = 100_000.0;
        envB.TemplateTable.Items[Dorm314MarkedKeyId].Properties!.MaximumNumberOfUsage = 10;

        var catalogB = CreateHydratedCatalog(configProvider, envB);
        var offerServiceB = CreateRealRagfairOfferService(envB);

        var econB = new EconomyFeature(
            configProvider,
            catalogB,
            envB.TemplateTable,
            envB.TradersTable,
            envB.TraderConfig,
            envB.RagfairConfig,
            offerServiceB,
            TestLoggerProxy.Create<EconomyFeature>());

        econB.Apply();

        envB.RagfairConfig.Dynamic.GenerateBaseFleaPrices.UseHandbookPrice = false;
        envB.TemplateTable.Prices[Dorm314MarkedKeyId] = 300_000.0;

        // 7 of 10 uses consumed -> 30% remaining -> 300,000 * 0.30 = 90,000 RUB
        RagfairOffer regeneratedWornOffer = CreateFleaOffer(
            Dorm314MarkedKeyId,
            OfferCreator.FakePlayer,
            reqTemplate: BalanceConstants.RoubleTemplateId,
            reqCount: 90_000.0,
            summaryCost: 90_000.0,
            requirementsCost: 90_000.0,
            itemsCost: 100_000.0,
            usedKeyCharges: 7);
        offerServiceB.AddOffer(regeneratedWornOffer);

        econB.ReconcilePostLoad();

        Assert.Equal(240_000.0, envB.TemplateTable.Prices[Dorm314MarkedKeyId]);
        Assert.Equal(72_000.0, regeneratedWornOffer.Requirements!.First().Count);
        Assert.Equal(72_000.0, regeneratedWornOffer.SummaryCost);
        Assert.Equal(72_000.0, regeneratedWornOffer.RequirementsCost);
        Assert.Equal(100_000.0, regeneratedWornOffer.ItemsCost);
    }

    [Fact]
    public void EconomyFeature_RealRagfairOfferService_SellInOnePieceMultiQuantityPack_ShouldPreservePerUnitRequirementsCost()
    {
        var snapshot = SptDatabaseLoader.LoadGoldenFixture();
        var env = snapshot.CreateFreshEnvironment();
        env.RagfairConfig.Dynamic.GenerateBaseFleaPrices.UseHandbookPrice = true;
        env.TemplateTable.Handbook.Items.First(h => h.Id == LabsAccessCardId).Price = 200_000.0;

        var configProvider = new ConfigProvider(
            ConfigLoader.Resolve(new DynamicKeyLootConfig
            {
                Preset = "Balanced",
                TraderPriceMultiplier = 0.50,
                FleaPriceMultiplier = 0.80
            }),
            AppContext.BaseDirectory);
        var keyCatalog = CreateHydratedCatalog(configProvider, env);
        var offerService = CreateRealRagfairOfferService(env);

        var econ = new EconomyFeature(
            configProvider,
            keyCatalog,
            env.TemplateTable,
            env.TradersTable,
            env.TraderConfig,
            env.RagfairConfig,
            offerService,
            TestLoggerProxy.Create<EconomyFeature>());

        econ.Apply();

        // 900,000: UseHandbookPrice == true -> Prices[id] = 100,000 (200k * 0.50); Reconcile scales offers by 1.60x (0.80 / 0.50)
        env.TemplateTable.Prices[LabsAccessCardId] = 100_000.0;

        // Pack of 3 sold in one piece with non-divisible total cost to verify RequirementsCost == round(SummaryCost / Quantity)
        RagfairOffer packOffer = CreateFleaOffer(
            LabsAccessCardId,
            OfferCreator.FakePlayer,
            reqTemplate: BalanceConstants.RoubleTemplateId,
            reqCount: 299_999.0,
            summaryCost: 299_999.0,
            requirementsCost: Math.Round(299_999.0 / 3.0, MidpointRounding.AwayFromZero),
            itemsCost: 100_000.0,
            sellInOnePiece: true,
            quantity: 3);

        RagfairOffer nonPackMultiOffer = CreateFleaOffer(
            LabsAccessCardId,
            OfferCreator.FakePlayer,
            reqTemplate: BalanceConstants.RoubleTemplateId,
            reqCount: 100_000.0,
            summaryCost: 100_000.0,
            requirementsCost: 100_000.0,
            itemsCost: 100_000.0,
            sellInOnePiece: false,
            quantity: 3);

        offerService.AddOffer(packOffer);
        offerService.AddOffer(nonPackMultiOffer);

        econ.ReconcilePostLoad();

        Assert.Equal(160_000.0, env.TemplateTable.Prices[LabsAccessCardId]);

        double expectedPackSummary = EconomyFeature.ScalePriceValue(299_999.0, 1.60);
        double expectedPackPerUnit = Math.Round(expectedPackSummary / 3.0, MidpointRounding.AwayFromZero);
        Assert.Equal(expectedPackSummary, packOffer.Requirements!.First().Count);
        Assert.Equal(expectedPackSummary, packOffer.SummaryCost);
        Assert.Equal(expectedPackPerUnit, packOffer.RequirementsCost);
        Assert.Equal(100_000.0, packOffer.ItemsCost);

        Assert.Equal(160_000.0, nonPackMultiOffer.Requirements!.First().Count);
        Assert.Equal(160_000.0, nonPackMultiOffer.SummaryCost);
        Assert.Equal(160_000.0, nonPackMultiOffer.RequirementsCost);
        Assert.Equal(100_000.0, nonPackMultiOffer.ItemsCost);
    }

    [Fact]
    public void EconomyFeature_LatePostLoadCustomTraderCashOffers_ShouldScaleOnceAndIgnoreBarters()
    {
        var snapshot = SptDatabaseLoader.LoadGoldenFixture();
        var env = snapshot.CreateFreshEnvironment();

        var configProvider = new ConfigProvider(
            ConfigLoader.Resolve(new DynamicKeyLootConfig
            {
                Preset = "Balanced",
                TraderPriceMultiplier = 0.50,
                FleaPriceMultiplier = 1.00
            }),
            AppContext.BaseDirectory);
        var keyCatalog = CreateHydratedCatalog(configProvider, env);
        var offerService = CreateRealRagfairOfferService(env);

        var econ = new EconomyFeature(
            configProvider,
            keyCatalog,
            env.TemplateTable,
            env.TradersTable,
            env.TraderConfig,
            env.RagfairConfig,
            offerService,
            TestLoggerProxy.Create<EconomyFeature>());

        econ.Apply();
        Assert.Equal(83_250.0, FindTherapistCashLabsCardPrice(env));

        // Simulate a custom trader added after 499,900 with one pure-cash key offer and one barter key offer
        var customTraderId = new MongoId("666666666666666666666661");
        var lateCashAssortId = new MongoId("666666666666666666666662");
        var lateBarterAssortId = new MongoId("666666666666666666666663");

        var customAssort = new TraderAssort
        {
            Items =
            [
                new Item { Id = lateCashAssortId, Template = Dorm314MarkedKeyId, ParentId = "hideout", SlotId = "hideout" },
                new Item { Id = lateBarterAssortId, Template = LabsAccessCardId, ParentId = "hideout", SlotId = "hideout" }
            ],
            BarterScheme = new Dictionary<MongoId, List<List<BarterScheme>>>
            {
                [lateCashAssortId] = [[new BarterScheme { Template = BalanceConstants.RoubleTemplateId, Count = 100_000.0 }]],
                [lateBarterAssortId] = [[new BarterScheme { Template = GpuTemplateId, Count = 3.0 }]]
            },
            LoyalLevelItems = new Dictionary<MongoId, int>
            {
                [lateCashAssortId] = 1,
                [lateBarterAssortId] = 1
            }
        };
        var customTrader = (Trader)RuntimeHelpers.GetUninitializedObject(typeof(Trader));
        typeof(Trader).GetProperty("Assort")!.SetValue(customTrader, customAssort);
        env.TradersTable[customTraderId] = customTrader;

        econ.ReconcilePostLoad();
        econ.ReconcilePostLoad(); // Must remain idempotent — never double-scale!

        Assert.Equal(83_250.0, FindTherapistCashLabsCardPrice(env));
        Assert.Equal(50_000.0, customAssort.BarterScheme[lateCashAssortId][0][0].Count);
        Assert.Equal(3.0, customAssort.BarterScheme[lateBarterAssortId][0][0].Count);
    }

    [Fact]
    public async Task Plugins_CatchAndLogBoundaries_EnabledFalseZeroMutation_AndModdedMapFallbackKey()
    {
        var snapshot = SptDatabaseLoader.LoadGoldenFixture();

        // 1. enabled: false performs ZERO mutations across EarlyPlugin and LatePlugin even when aggressive custom options are set
        var disabledEnv = snapshot.CreateFreshEnvironment();
        var disabledBaselineHandbook = disabledEnv.TemplateTable.Handbook.Items
            .Where(h => h.Price.HasValue)
            .ToDictionary(h => h.Id, h => h.Price!.Value);
        var disabledBaselinePrices = new Dictionary<MongoId, double>(disabledEnv.TemplateTable.Prices);
        int disabledBaselineFence = disabledEnv.TraderConfig.Fence!.Blacklist!.Count;
        var disabledBaselineJacketGrid = ContainerLootSimulator.ReadContainerGridLimits(
            disabledEnv.TemplateTable,
            BalanceConstants.StandardJacketTemplateId);

        var disabledConfig = new ConfigProvider(
            ConfigLoader.Resolve(new DynamicKeyLootConfig
            {
                Enabled = false,
                Preset = "Custom",
                BanKeysFromFence = true,
                TraderPriceMultiplier = 0.50,
                FleaPriceMultiplier = 0.50,
                Custom = new CustomPresetConfig
                {
                    OverrideLootDistribution = true,
                    MinCellsH = 4,
                    MinCellsV = 4
                }
            }),
            AppContext.BaseDirectory);

        var disabledCatalog = new KeyCatalog(
            disabledConfig,
            disabledEnv.TemplateTable,
            new ItemFilterService(disabledEnv.ItemConfig),
            TestLoggerProxy.Create<KeyCatalog>());
        var disabledOfferService = CreateRealRagfairOfferService(disabledEnv);
        var disabledEcon = new EconomyFeature(
            disabledConfig,
            disabledCatalog,
            disabledEnv.TemplateTable,
            disabledEnv.TradersTable,
            disabledEnv.TraderConfig,
            disabledEnv.RagfairConfig,
            disabledOfferService,
            TestLoggerProxy.Create<EconomyFeature>());
        var disabledGrid = new ContainerGridFeature(
            disabledConfig,
            disabledEnv.TemplateTable,
            TestLoggerProxy.Create<ContainerGridFeature>());
        var disabledLocationSpy = new RecordingLocationFeature(order: 10);

        var (earlyDisabledLogger, earlyDisabledRecorder) = TestLoggerProxy.CreateRecording<DynamicKeyLootEarlyPlugin>();
        var earlyDisabled = new DynamicKeyLootEarlyPlugin(
            disabledConfig,
            disabledCatalog,
            [disabledEcon, disabledGrid],
            earlyDisabledLogger);
        var lateDisabled = new DynamicKeyLootLatePlugin(
            disabledConfig,
            disabledCatalog,
            disabledEnv.LocationTable,
            disabledEcon,
            disabledGrid,
            [disabledLocationSpy],
            TestLoggerProxy.Create<DynamicKeyLootLatePlugin>());

        await earlyDisabled.OnLoadAsync(CancellationToken.None);
        await lateDisabled.OnLoadAsync(CancellationToken.None);

        Assert.False(disabledCatalog.IsHydrated);
        Assert.Empty(disabledLocationSpy.Calls);
        Assert.Equal(disabledBaselineFence, disabledEnv.TraderConfig.Fence!.Blacklist!.Count);
        Assert.Equal(
            disabledBaselineJacketGrid,
            ContainerLootSimulator.ReadContainerGridLimits(disabledEnv.TemplateTable, BalanceConstants.StandardJacketTemplateId));
        Assert.Equal(
            disabledBaselineHandbook[LabsAccessCardId],
            disabledEnv.TemplateTable.Handbook.Items.First(h => h.Id == LabsAccessCardId).Price!.Value);
        Assert.Equal(disabledBaselinePrices[LabsAccessCardId], disabledEnv.TemplateTable.Prices[LabsAccessCardId]);
        Assert.Contains(earlyDisabledRecorder.Entries, e => e.Level == "Warning" && e.Message.Contains("disabled", StringComparison.OrdinalIgnoreCase));

        // 2. EarlyPlugin & LatePlugin catch-and-log boundaries isolate throwing features so healthy features still execute,
        //    and LatePlugin forwards fallbackMapKey (mapKey) on modded maps whose Base.Id differs from LocationTable key.
        var env = snapshot.CreateFreshEnvironment();
        var enabledConfig = new ConfigProvider(
            ConfigLoader.Resolve(new DynamicKeyLootConfig
            {
                Preset = "Balanced",
                MapMultipliers = new Dictionary<string, double>
                {
                    ["custom_mod_folder"] = 0.0,
                    ["customs"] = 1.35
                }
            }),
            AppContext.BaseDirectory);
        var catalog = new KeyCatalog(
            enabledConfig,
            env.TemplateTable,
            new ItemFilterService(env.ItemConfig),
            TestLoggerProxy.Create<KeyCatalog>());

        var throwingStartup = new ThrowingStartupFeature(order: 1);
        var healthyStartup = new RecordingStartupFeature(order: 2);
        var (earlyLogger, earlyRecorder) = TestLoggerProxy.CreateRecording<DynamicKeyLootEarlyPlugin>();
        var earlyPlugin = new DynamicKeyLootEarlyPlugin(
            enabledConfig,
            catalog,
            [throwingStartup, healthyStartup],
            earlyLogger);

        await earlyPlugin.OnLoadAsync(CancellationToken.None);
        Assert.True(healthyStartup.Applied);
        Assert.Contains(earlyRecorder.Entries, e => e.Level == "Error" && e.Message.Contains(nameof(ThrowingStartupFeature), StringComparison.Ordinal));

        // Add a modded location whose LocationTable key ("custom_mod_folder") differs from Base.Id ("ModdedInternalId")
        var moddedBase = (LocationBase)RuntimeHelpers.GetUninitializedObject(typeof(LocationBase));
        typeof(LocationBase).GetProperty("Id")!.SetValue(moddedBase, "ModdedInternalId");
        var moddedLoc = (Location)RuntimeHelpers.GetUninitializedObject(typeof(Location));
        typeof(Location).GetProperty("Base")!.SetValue(moddedLoc, moddedBase);
        typeof(Location).GetProperty("StaticLoot")!.SetValue(
            moddedLoc,
            new LazyLoad<Dictionary<MongoId, StaticLootDetails>>(() => new Dictionary<MongoId, StaticLootDetails>
            {
                [BalanceConstants.StandardJacketTemplateId] = new()
                {
                    ItemCountDistribution = [new ItemCountDistribution { Count = 1, RelativeProbability = 1f }],
                    ItemDistribution = [new ItemDistribution { Tpl = GpuTemplateId, RelativeProbability = 1000f }]
                }
            }, false));
        env.LocationTable.GetDictionary()["custom_mod_folder"] = moddedLoc;

        var econ = new EconomyFeature(
            enabledConfig,
            catalog,
            env.TemplateTable,
            env.TradersTable,
            env.TraderConfig,
            env.RagfairConfig,
            CreateRealRagfairOfferService(env),
            TestLoggerProxy.Create<EconomyFeature>());
        var grid = new ContainerGridFeature(enabledConfig, env.TemplateTable, TestLoggerProxy.Create<ContainerGridFeature>());
        grid.Apply();
        var containerLoot = new ContainerLootFeature(
            enabledConfig,
            catalog,
            new MutableRaidSnapshotProvider(),
            new WeightPipeline([
                new LevelProgressionFeature(),
                new HomeMapAffinityFeature(),
                new OwnedKeyDampeningFeature(),
                new ActiveQuestBoostFeature()
            ]),
            grid,
            new ItemFilterService(env.ItemConfig),
            env.LocationConfig,
            TestLoggerProxy.Create<ContainerLootFeature>());

        var throwingLocation = new ThrowingLocationFeature(order: 1);
        var recordingLocation = new RecordingLocationFeature(order: 2);
        var (lateLogger, lateRecorder) = TestLoggerProxy.CreateRecording<DynamicKeyLootLatePlugin>();
        var latePlugin = new DynamicKeyLootLatePlugin(
            enabledConfig,
            catalog,
            env.LocationTable,
            econ,
            grid,
            [throwingLocation, recordingLocation, containerLoot],
            lateLogger);

        await latePlugin.OnLoadAsync(CancellationToken.None);

        Assert.Contains(lateRecorder.Entries, e => e.Level == "Error" && e.Message.Contains(nameof(ThrowingLocationFeature), StringComparison.Ordinal));
        Assert.Contains(recordingLocation.Calls, c => c.MapId == "ModdedInternalId" && c.FallbackMapKey == "custom_mod_folder");

        // ResolveMapMultiplier fallback resolution (direct fallbackMapKey, alias via fallbackMapKey, and primary precedence)
        FrozenDictionary<string, double> mapMults = enabledConfig.Settings.MapMultipliers;
        Assert.Equal(0.0, ContainerLootFeature.ResolveMapMultiplier("ModdedInternalId", mapMults, "custom_mod_folder"));
        Assert.Equal(1.35, ContainerLootFeature.ResolveMapMultiplier("ModdedCustomsClone", mapMults, "bigmap"));
        Assert.Equal(1.35, ContainerLootFeature.ResolveMapMultiplier("bigmap", mapMults, "custom_mod_folder"));

        // End-to-end: StaticLoot.Value on moddedLoc resolves fallbackMapKey ("custom_mod_folder": 0.0), injecting 0 keys
        Dictionary<MongoId, StaticLootDetails> evaluatedStaticLoot = moddedLoc.StaticLoot!.Value!;
        ItemDistribution[] jacketItems = evaluatedStaticLoot[BalanceConstants.StandardJacketTemplateId].ItemDistribution!.ToArray();
        Assert.Single(jacketItems);
        Assert.Equal(GpuTemplateId, jacketItems[0].Tpl);
    }

    [Theory]
    [InlineData(0.50, 0.80)]
    [InlineData(0.50, 1.00)]
    public async Task EconomyFeature_RealRagfairPriceService_LiveFleaPricesSkippedAndModdedKeys_ShouldNotDoubleScaleOrStickAtTraderMult(
        double traderMult,
        double fleaMult)
    {
        var snapshot = SptDatabaseLoader.LoadGoldenFixture();
        var env = snapshot.CreateFreshEnvironment();
        ConfigureRealisticSpt416RagfairConfig(env.RagfairConfig, useHandbookPrice: true);

        // Cold storage key is absent from templates/prices.json AND skipped by LiveFleaPrices; also add a third-party modded key
        env.TemplateTable.Prices.Remove(ColdStorageKeyId);
        var moddedKeyId = new MongoId("aaaa1111bbbb2222cccc3333");
        AddModdedKeyTemplate(env.TemplateTable, moddedKeyId, BalanceConstants.KeyMechanicalBaseclassId, hbPrice: 120_000.0);

        double origColdHb = env.TemplateTable.Handbook.Items.First(h => h.Id == ColdStorageKeyId).Price!.Value;
        const double origModdedHb = 120_000.0;

        var configProvider = new ConfigProvider(
            ConfigLoader.Resolve(new DynamicKeyLootConfig
            {
                Preset = "Balanced",
                TraderPriceMultiplier = traderMult,
                FleaPriceMultiplier = fleaMult
            }),
            AppContext.BaseDirectory);
        var keyCatalog = new KeyCatalog(
            configProvider,
            env.TemplateTable,
            new ItemFilterService(env.ItemConfig),
            TestLoggerProxy.Create<KeyCatalog>());
        var offerService = CreateRealRagfairOfferService(env);
        var econ = new EconomyFeature(
            configProvider,
            keyCatalog,
            env.TemplateTable,
            env.TradersTable,
            env.TraderConfig,
            env.RagfairConfig,
            offerService,
            TestLoggerProxy.Create<EconomyFeature>());
        var grid = new ContainerGridFeature(configProvider, env.TemplateTable, TestLoggerProxy.Create<ContainerGridFeature>());

        var earlyPlugin = new DynamicKeyLootEarlyPlugin(
            configProvider,
            keyCatalog,
            [econ, grid],
            TestLoggerProxy.Create<DynamicKeyLootEarlyPlugin>());
        var postRagfairPlugin = new DynamicKeyLootPostRagfairPlugin(
            configProvider,
            econ,
            TestLoggerProxy.Create<DynamicKeyLootPostRagfairPlugin>());
        var latePlugin = new DynamicKeyLootLatePlugin(
            configProvider,
            keyCatalog,
            env.LocationTable,
            econ,
            grid,
            [],
            TestLoggerProxy.Create<DynamicKeyLootLatePlugin>());

        // 499,900: EarlyPlugin
        await earlyPlugin.OnLoadAsync(CancellationToken.None);

        // 900,000: Real SPT RagfairPriceService.Load() + initial NPC offer generation
        RagfairPriceService priceService = CreateRealRagfairPriceService(env);
        priceService.Load();

        double cold900k = priceService.GetFleaPriceForItem(ColdStorageKeyId);
        double modded900k = priceService.GetFleaPriceForItem(moddedKeyId);
        Assert.Equal(origColdHb * traderMult * 1.5, cold900k);
        Assert.Equal(origModdedHb * traderMult * 1.5, modded900k);

        RagfairOffer coldOffer = CreateFleaOffer(
            ColdStorageKeyId,
            OfferCreator.FakePlayer,
            BalanceConstants.RoubleTemplateId,
            cold900k,
            cold900k,
            cold900k,
            itemsCost: origColdHb * traderMult);
        RagfairOffer moddedOffer = CreateFleaOffer(
            moddedKeyId,
            OfferCreator.FakePlayer,
            BalanceConstants.RoubleTemplateId,
            modded900k,
            modded900k,
            modded900k,
            itemsCost: origModdedHb * traderMult);
        offerService.AddOffer(coldOffer);
        offerService.AddOffer(moddedOffer);

        // 900,100: PostRagfairPlugin snapshots SPT's 900k Flea prices
        await postRagfairPlugin.OnLoadAsync(CancellationToken.None);

        // 999,998: LiveFleaPrices flips global UseHandbookPrice = false, updates Dorm314, and SKIPS ColdStorage + moddedKey
        env.RagfairConfig.Dynamic.GenerateBaseFleaPrices.UseHandbookPrice = false;
        env.TemplateTable.Prices[Dorm314MarkedKeyId] = 2_000_000.0;

        // 1,000,000: LatePlugin reconciles both updated AND skipped keys accurately
        await latePlugin.OnLoadAsync(CancellationToken.None);

        double expectedColdFlea = EconomyFeature.IsIdentityMultiplier(fleaMult)
            ? Math.Round(origColdHb * 1.5, MidpointRounding.AwayFromZero)
            : EconomyFeature.ScalePriceValue(origColdHb * 1.5, fleaMult);
        double expectedModdedFlea = EconomyFeature.IsIdentityMultiplier(fleaMult)
            ? Math.Round(origModdedHb * 1.5, MidpointRounding.AwayFromZero)
            : EconomyFeature.ScalePriceValue(origModdedHb * 1.5, fleaMult);

        Assert.Equal(expectedColdFlea, env.TemplateTable.Prices[ColdStorageKeyId]);
        Assert.Equal(expectedColdFlea, coldOffer.SummaryCost);
        Assert.Equal(expectedColdFlea, coldOffer.RequirementsCost);
        Assert.Equal(origColdHb * traderMult, coldOffer.ItemsCost);

        Assert.Equal(expectedModdedFlea, env.TemplateTable.Prices[moddedKeyId]);
        Assert.Equal(expectedModdedFlea, moddedOffer.SummaryCost);
        Assert.Equal(expectedModdedFlea, moddedOffer.RequirementsCost);
        Assert.Equal(origModdedHb * traderMult, moddedOffer.ItemsCost);
    }

    [Fact]
    public async Task EconomyFeature_RealRagfairPriceService_HideoutCraftAndTraderFloorKeys_ShouldScaleUnregeneratedLiveFleaOffersExact()
    {
        var snapshot = SptDatabaseLoader.LoadGoldenFixture();
        var env = snapshot.CreateFreshEnvironment();
        ConfigureRealisticSpt416RagfairConfig(env.RagfairConfig, useHandbookPrice: true);

        // Add a tpl override below Therapist's 63% buyback floor (0.40 < 0.63) on LabsAccessCardId to exercise trader floor too
        env.RagfairConfig.Dynamic.GenerateBaseFleaPrices.ItemTplMultiplierOverride[LabsAccessCardId] = 0.40;
        env.TemplateTable.Prices.Remove(Dorm308KeyId);

        double origYellowHb = env.TemplateTable.Handbook.Items.First(h => h.Id == YellowKeycardId).Price!.Value;
        double origYellowFlea = env.TemplateTable.Prices[YellowKeycardId];
        double origDorm308Hb = env.TemplateTable.Handbook.Items.First(h => h.Id == Dorm308KeyId).Price!.Value;
        double origLabsHb = env.TemplateTable.Handbook.Items.First(h => h.Id == LabsAccessCardId).Price!.Value;
        double origLabsFlea = env.TemplateTable.Prices[LabsAccessCardId];

        var configProvider = new ConfigProvider(
            ConfigLoader.Resolve(new DynamicKeyLootConfig
            {
                Preset = "Balanced",
                TraderPriceMultiplier = 1.00,
                FleaPriceMultiplier = 0.80
            }),
            AppContext.BaseDirectory);
        var keyCatalog = new KeyCatalog(
            configProvider,
            env.TemplateTable,
            new ItemFilterService(env.ItemConfig),
            TestLoggerProxy.Create<KeyCatalog>());
        var offerService = CreateRealRagfairOfferService(env);
        var econ = new EconomyFeature(
            configProvider,
            keyCatalog,
            env.TemplateTable,
            env.TradersTable,
            env.TraderConfig,
            env.RagfairConfig,
            offerService,
            TestLoggerProxy.Create<EconomyFeature>());
        var grid = new ContainerGridFeature(configProvider, env.TemplateTable, TestLoggerProxy.Create<ContainerGridFeature>());

        var earlyPlugin = new DynamicKeyLootEarlyPlugin(
            configProvider,
            keyCatalog,
            [econ, grid],
            TestLoggerProxy.Create<DynamicKeyLootEarlyPlugin>());
        var postRagfairPlugin = new DynamicKeyLootPostRagfairPlugin(
            configProvider,
            econ,
            TestLoggerProxy.Create<DynamicKeyLootPostRagfairPlugin>());
        var latePlugin = new DynamicKeyLootLatePlugin(
            configProvider,
            keyCatalog,
            env.LocationTable,
            econ,
            grid,
            [],
            TestLoggerProxy.Create<DynamicKeyLootLatePlugin>());

        // 499,900
        await earlyPlugin.OnLoadAsync(CancellationToken.None);

        // 900,000: Real RagfairPriceService with YellowKeycard & Dorm308 as Hideout craft inputs (+0.8x) + Therapist 63% buyback floor
        RagfairPriceService priceService = CreateRealRagfairPriceService(env, YellowKeycardId, Dorm308KeyId);
        priceService.Load();

        double yellow900k = priceService.GetFleaPriceForItem(YellowKeycardId);
        double dorm308At900k = priceService.GetFleaPriceForItem(Dorm308KeyId);
        double labs900k = priceService.GetFleaPriceForItem(LabsAccessCardId);

        // Verify SPT 4.1.6 ReplaceFleaBasePrices (AddOrUpdate +=) computed 3.3x (2.5 + 0.8) on Yellow,
        // 2.3x (1.5 + 0.8) on Dorm308 (absent from prices.json), and 63% trader floor on LabsAccess
        double expectedEarlyYellow = EconomyFeature.ScalePriceValue(origYellowFlea, 0.80);
        double expectedEarlyLabs = EconomyFeature.ScalePriceValue(origLabsFlea, 0.80);
        Assert.Equal(
            Math.Round(expectedEarlyYellow + (origYellowHb * 3.3), MidpointRounding.AwayFromZero),
            Math.Round(yellow900k, MidpointRounding.AwayFromZero));
        Assert.Equal(Math.Round(origDorm308Hb * 2.3, MidpointRounding.AwayFromZero), Math.Round(dorm308At900k, MidpointRounding.AwayFromZero));
        Assert.Equal(expectedEarlyLabs + Math.Round(origLabsHb * 0.63, MidpointRounding.AwayFromZero), labs900k);

        RagfairOffer yellowOffer = CreateFleaOffer(
            YellowKeycardId,
            OfferCreator.FakePlayer,
            BalanceConstants.RoubleTemplateId,
            yellow900k,
            yellow900k,
            yellow900k,
            itemsCost: origYellowHb);
        RagfairOffer dorm308Offer = CreateFleaOffer(
            Dorm308KeyId,
            OfferCreator.FakePlayer,
            BalanceConstants.RoubleTemplateId,
            dorm308At900k,
            dorm308At900k,
            dorm308At900k,
            itemsCost: origDorm308Hb);
        RagfairOffer labsOffer = CreateFleaOffer(
            LabsAccessCardId,
            OfferCreator.FakePlayer,
            BalanceConstants.RoubleTemplateId,
            labs900k,
            labs900k,
            labs900k,
            itemsCost: origLabsHb);
        offerService.AddOffer(yellowOffer);
        offerService.AddOffer(dorm308Offer);
        offerService.AddOffer(labsOffer);

        // 900,100: Snapshot post-Ragfair prices
        await postRagfairPlugin.OnLoadAsync(CancellationToken.None);

        // 999,998: LiveFleaPrices overwrites Prices without regenerating initial NPC offers
        env.RagfairConfig.Dynamic.GenerateBaseFleaPrices.UseHandbookPrice = false;
        env.TemplateTable.Prices[YellowKeycardId] = 221_566.0;
        env.TemplateTable.Prices[Dorm308KeyId] = 84_975.0;
        env.TemplateTable.Prices[LabsAccessCardId] = 166_500.0;

        // 1,000,000: ReconcilePostLoad scales un-regenerated NPC offers to exact targetFleaPrice (zero +32% / +53% overshoot)
        await latePlugin.OnLoadAsync(CancellationToken.None);

        double expectedYellowTarget = EconomyFeature.ScalePriceValue(221_566.0, 0.80); // 177,253
        double expectedDorm308Target = EconomyFeature.ScalePriceValue(84_975.0, 0.80); // 67,980
        double expectedLabsTarget = EconomyFeature.ScalePriceValue(166_500.0, 0.80); // 133,200

        Assert.Equal(expectedYellowTarget, env.TemplateTable.Prices[YellowKeycardId]);
        Assert.Equal(expectedYellowTarget, yellowOffer.SummaryCost);
        Assert.Equal(expectedYellowTarget, yellowOffer.RequirementsCost);
        Assert.Equal(origYellowHb, yellowOffer.ItemsCost);

        Assert.Equal(expectedDorm308Target, env.TemplateTable.Prices[Dorm308KeyId]);
        Assert.Equal(expectedDorm308Target, dorm308Offer.SummaryCost);
        Assert.Equal(expectedDorm308Target, dorm308Offer.RequirementsCost);
        Assert.Equal(origDorm308Hb, dorm308Offer.ItemsCost);

        Assert.Equal(expectedLabsTarget, env.TemplateTable.Prices[LabsAccessCardId]);
        Assert.Equal(expectedLabsTarget, labsOffer.SummaryCost);
        Assert.Equal(expectedLabsTarget, labsOffer.RequirementsCost);
        Assert.Equal(origLabsHb, labsOffer.ItemsCost);
    }

    [Fact]
    public async Task EconomyFeature_RealRagfairPriceService_KeysAbsentFromPricesJson_ShouldScaleByFleaMultAndNeverCollapseToOneRouble()
    {
        var snapshot = SptDatabaseLoader.LoadGoldenFixture();

        // Sub-case A: UseHandbookPrice == false with keys absent from templates/prices.json -> scales by fleaMult (0.80x), NOT traderMult (0.50x)
        var envA = snapshot.CreateFreshEnvironment();
        ConfigureRealisticSpt416RagfairConfig(envA.RagfairConfig, useHandbookPrice: false);
        envA.TemplateTable.Prices.Remove(Dorm308KeyId);
        envA.TemplateTable.Prices.Remove(ColdStorageKeyId);

        double origDorm308Hb = envA.TemplateTable.Handbook.Items.First(h => h.Id == Dorm308KeyId).Price!.Value;
        double origColdHb = envA.TemplateTable.Handbook.Items.First(h => h.Id == ColdStorageKeyId).Price!.Value;

        var cfgA = new ConfigProvider(
            ConfigLoader.Resolve(new DynamicKeyLootConfig
            {
                Preset = "Balanced",
                TraderPriceMultiplier = 0.50,
                FleaPriceMultiplier = 0.80
            }),
            AppContext.BaseDirectory);
        var catA = new KeyCatalog(cfgA, envA.TemplateTable, new ItemFilterService(envA.ItemConfig), TestLoggerProxy.Create<KeyCatalog>());
        var offerSvcA = CreateRealRagfairOfferService(envA);
        var econA = new EconomyFeature(cfgA, catA, envA.TemplateTable, envA.TradersTable, envA.TraderConfig, envA.RagfairConfig, offerSvcA, TestLoggerProxy.Create<EconomyFeature>());
        var gridA = new ContainerGridFeature(cfgA, envA.TemplateTable, TestLoggerProxy.Create<ContainerGridFeature>());

        await new DynamicKeyLootEarlyPlugin(cfgA, catA, [econA, gridA], TestLoggerProxy.Create<DynamicKeyLootEarlyPlugin>()).OnLoadAsync(CancellationToken.None);
        RagfairPriceService priceSvcA = CreateRealRagfairPriceService(envA);
        priceSvcA.Load();
        await new DynamicKeyLootPostRagfairPlugin(cfgA, econA, TestLoggerProxy.Create<DynamicKeyLootPostRagfairPlugin>()).OnLoadAsync(CancellationToken.None);
        await new DynamicKeyLootLatePlugin(cfgA, catA, envA.LocationTable, econA, gridA, [], TestLoggerProxy.Create<DynamicKeyLootLatePlugin>()).OnLoadAsync(CancellationToken.None);

        Assert.Equal(EconomyFeature.ScalePriceValue(origDorm308Hb, 0.50), envA.TemplateTable.Handbook.Items.First(h => h.Id == Dorm308KeyId).Price!.Value);
        Assert.Equal(EconomyFeature.ScalePriceValue(origDorm308Hb, 0.80), priceSvcA.GetFleaPriceForItem(Dorm308KeyId));
        Assert.Equal(EconomyFeature.ScalePriceValue(origColdHb, 0.80), priceSvcA.GetFleaPriceForItem(ColdStorageKeyId));

        // Sub-case B: UseHandbookPrice == true with traderPriceMultiplier == 0.0 and real RagfairPriceService.Load()
        // -> keys absent from prices.json scale to origHb * 0.80 (NEVER collapsing to 1.0 RUB!)
        var envB = snapshot.CreateFreshEnvironment();
        ConfigureRealisticSpt416RagfairConfig(envB.RagfairConfig, useHandbookPrice: true);
        envB.TemplateTable.Prices.Remove(Dorm308KeyId);
        envB.TemplateTable.Prices.Remove(ColdStorageKeyId);
        double origLabsFlea = envB.TemplateTable.Prices[LabsAccessCardId];

        var cfgB = new ConfigProvider(
            ConfigLoader.Resolve(new DynamicKeyLootConfig
            {
                Preset = "Balanced",
                TraderPriceMultiplier = 0.0,
                FleaPriceMultiplier = 0.80
            }),
            AppContext.BaseDirectory);
        var catB = new KeyCatalog(cfgB, envB.TemplateTable, new ItemFilterService(envB.ItemConfig), TestLoggerProxy.Create<KeyCatalog>());
        var offerSvcB = CreateRealRagfairOfferService(envB);
        var econB = new EconomyFeature(cfgB, catB, envB.TemplateTable, envB.TradersTable, envB.TraderConfig, envB.RagfairConfig, offerSvcB, TestLoggerProxy.Create<EconomyFeature>());
        var gridB = new ContainerGridFeature(cfgB, envB.TemplateTable, TestLoggerProxy.Create<ContainerGridFeature>());

        await new DynamicKeyLootEarlyPlugin(cfgB, catB, [econB, gridB], TestLoggerProxy.Create<DynamicKeyLootEarlyPlugin>()).OnLoadAsync(CancellationToken.None);
        RagfairPriceService priceSvcB = CreateRealRagfairPriceService(envB);
        priceSvcB.Load();
        await new DynamicKeyLootPostRagfairPlugin(cfgB, econB, TestLoggerProxy.Create<DynamicKeyLootPostRagfairPlugin>()).OnLoadAsync(CancellationToken.None);
        await new DynamicKeyLootLatePlugin(cfgB, catB, envB.LocationTable, econB, gridB, [], TestLoggerProxy.Create<DynamicKeyLootLatePlugin>()).OnLoadAsync(CancellationToken.None);

        Assert.Equal(0.0, envB.TemplateTable.Handbook.Items.First(h => h.Id == Dorm308KeyId).Price!.Value);
        Assert.Equal(217, catB.Keys.Count);
        Assert.Equal(EconomyFeature.ScalePriceValue(origDorm308Hb, 0.80), priceSvcB.GetFleaPriceForItem(Dorm308KeyId));
        Assert.Equal(EconomyFeature.ScalePriceValue(origColdHb, 0.80), priceSvcB.GetFleaPriceForItem(ColdStorageKeyId));
        Assert.Equal(EconomyFeature.ScalePriceValue(origLabsFlea, 0.80), priceSvcB.GetFleaPriceForItem(LabsAccessCardId));

        // Sub-case C: PostDBModLoader (600,000) mod flips UseHandbookPrice: true -> false and writes unscaled Prices[Dorm314]
        // while leaving Dorm308 absent from Prices BEFORE RagfairCallbacks (900,000) and PostRagfairPlugin (900,100).
        var envC = snapshot.CreateFreshEnvironment();
        ConfigureRealisticSpt416RagfairConfig(envC.RagfairConfig, useHandbookPrice: true);
        envC.TemplateTable.Prices.Remove(Dorm308KeyId);

        var cfgC = new ConfigProvider(
            ConfigLoader.Resolve(new DynamicKeyLootConfig
            {
                Preset = "Balanced",
                TraderPriceMultiplier = 0.50,
                FleaPriceMultiplier = 0.80
            }),
            AppContext.BaseDirectory);
        var catC = new KeyCatalog(cfgC, envC.TemplateTable, new ItemFilterService(envC.ItemConfig), TestLoggerProxy.Create<KeyCatalog>());
        var offerSvcC = CreateRealRagfairOfferService(envC);
        var econC = new EconomyFeature(cfgC, catC, envC.TemplateTable, envC.TradersTable, envC.TraderConfig, envC.RagfairConfig, offerSvcC, TestLoggerProxy.Create<EconomyFeature>());
        var gridC = new ContainerGridFeature(cfgC, envC.TemplateTable, TestLoggerProxy.Create<ContainerGridFeature>());

        // 499,900
        await new DynamicKeyLootEarlyPlugin(cfgC, catC, [econC, gridC], TestLoggerProxy.Create<DynamicKeyLootEarlyPlugin>()).OnLoadAsync(CancellationToken.None);

        // 600,000 (PostDBModLoader): static Flea mod sets UseHandbookPrice = false and writes unscaled 900,000 RUB on Dorm314
        envC.RagfairConfig.Dynamic.GenerateBaseFleaPrices.UseHandbookPrice = false;
        envC.TemplateTable.Prices[Dorm314MarkedKeyId] = 900_000.0;

        // 900,000: RagfairCallbacks generates NPC offers around 900,000 (Dorm314) and StaticPrices = origDorm308Hb * 0.50 (Dorm308)
        RagfairPriceService priceSvcC = CreateRealRagfairPriceService(envC);
        priceSvcC.Load();
        double dorm314At900k = priceSvcC.GetFleaPriceForItem(Dorm314MarkedKeyId);
        double dorm308At900kC = priceSvcC.GetFleaPriceForItem(Dorm308KeyId);
        RagfairOffer dorm314OfferC = CreateFleaOffer(Dorm314MarkedKeyId, OfferCreator.FakePlayer, BalanceConstants.RoubleTemplateId, dorm314At900k, dorm314At900k, dorm314At900k, itemsCost: 50_000.0);
        RagfairOffer dorm308OfferC = CreateFleaOffer(Dorm308KeyId, OfferCreator.FakePlayer, BalanceConstants.RoubleTemplateId, dorm308At900kC, dorm308At900kC, dorm308At900kC, itemsCost: EconomyFeature.ScalePriceValue(origDorm308Hb, 0.50));
        offerSvcC.AddOffer(dorm314OfferC);
        offerSvcC.AddOffer(dorm308OfferC);

        // 900,100 + 1,000,000
        await new DynamicKeyLootPostRagfairPlugin(cfgC, econC, TestLoggerProxy.Create<DynamicKeyLootPostRagfairPlugin>()).OnLoadAsync(CancellationToken.None);
        await new DynamicKeyLootLatePlugin(cfgC, catC, envC.LocationTable, econC, gridC, [], TestLoggerProxy.Create<DynamicKeyLootLatePlugin>()).OnLoadAsync(CancellationToken.None);

        Assert.Equal(720_000.0, envC.TemplateTable.Prices[Dorm314MarkedKeyId]);
        Assert.Equal(720_000.0, dorm314OfferC.SummaryCost);
        Assert.Equal(EconomyFeature.ScalePriceValue(origDorm308Hb, 0.80), envC.TemplateTable.Prices[Dorm308KeyId]);
        Assert.Equal(EconomyFeature.ScalePriceValue(origDorm308Hb, 0.80), dorm308OfferC.SummaryCost);
    }

    [Fact]
    public async Task LatePlugin_PostLoad_ShouldRehydrateLateKeysAndDurability_RefreshGridsNonDestructively_AndWarnUnmatchedMaps()
    {
        var snapshot = SptDatabaseLoader.LoadGoldenFixture();
        var env = snapshot.CreateFreshEnvironment();

        var lateModdedKeyId = new MongoId("eeeeeeeeeeeeeeeeeeeeeee1");
        var lateCustomContainerId = new MongoId("eeeeeeeeeeeeeeeeeeeeeee2");

        var configProvider = new ConfigProvider(
            ConfigLoader.Resolve(new DynamicKeyLootConfig
            {
                Preset = "Custom",
                MapMultipliers = new Dictionary<string, double>
                {
                    ["labs"] = 2.0,
                    ["factory"] = 1.5,
                    ["customs"] = 1.25,
                    ["custom_late_map"] = 1.4
                },
                Custom = new CustomPresetConfig
                {
                    OverrideLootDistribution = true,
                    MinCellsH = 3,
                    MinCellsV = 3,
                    CustomContainerTargets = new Dictionary<string, double>
                    {
                        [lateCustomContainerId.ToString()] = 10.0
                    }
                }
            }),
            AppContext.BaseDirectory);

        var keyCatalog = new KeyCatalog(
            configProvider,
            env.TemplateTable,
            new ItemFilterService(env.ItemConfig),
            TestLoggerProxy.Create<KeyCatalog>());
        var econ = new EconomyFeature(
            configProvider,
            keyCatalog,
            env.TemplateTable,
            env.TradersTable,
            env.TraderConfig,
            env.RagfairConfig,
            CreateRealRagfairOfferService(env),
            TestLoggerProxy.Create<EconomyFeature>());
        var grid = new ContainerGridFeature(
            configProvider,
            env.TemplateTable,
            TestLoggerProxy.Create<ContainerGridFeature>());

        var earlyPlugin = new DynamicKeyLootEarlyPlugin(
            configProvider,
            keyCatalog,
            [econ, grid],
            TestLoggerProxy.Create<DynamicKeyLootEarlyPlugin>());

        // 499,900: EarlyPlugin hydrates 217 keys and expands 2x2 Jacket -> 3x3
        await earlyPlugin.OnLoadAsync(CancellationToken.None);
        Assert.Equal(217, keyCatalog.Keys.Count);
        Assert.Equal(4, grid.GetVanillaGridArea(BalanceConstants.StandardJacketTemplateId));
        Assert.Equal(9, grid.GetPostGridArea(BalanceConstants.StandardJacketTemplateId));
        Assert.Equal(4, grid.GetVanillaGridArea(BalanceConstants.FilingCabinetDrawerTemplateId));
        Assert.Equal(4, grid.GetPostGridArea(BalanceConstants.FilingCabinetDrawerTemplateId));

        // 500,001..999,999: Simulate late mods adding a key, editing key durability, resizing grids, adding a custom container & map
        var lateKeyItem = (TemplateItem)RuntimeHelpers.GetUninitializedObject(typeof(TemplateItem));
        typeof(TemplateItem).GetProperty("Id")!.SetValue(lateKeyItem, lateModdedKeyId);
        typeof(TemplateItem).GetProperty("Parent")!.SetValue(lateKeyItem, BalanceConstants.KeyMechanicalBaseclassId);
        typeof(TemplateItem).GetProperty("Type")!.SetValue(lateKeyItem, "Item");
        typeof(TemplateItem).GetProperty("Name")!.SetValue(lateKeyItem, "LateModdedKey");
        var lateKeyProps = (TemplateItemProperties)RuntimeHelpers.GetUninitializedObject(typeof(TemplateItemProperties));
        typeof(TemplateItemProperties).GetProperty("RarityPvE")!.SetValue(lateKeyProps, "Rare");
        typeof(TemplateItemProperties).GetProperty("QuestItem")!.SetValue(lateKeyProps, false);
        lateKeyProps.MaximumNumberOfUsage = 12;
        typeof(TemplateItem).GetProperty("Properties")!.SetValue(lateKeyItem, lateKeyProps);
        env.TemplateTable.Items[lateModdedKeyId] = lateKeyItem;

        var lateHb = (HandbookItem)RuntimeHelpers.GetUninitializedObject(typeof(HandbookItem));
        typeof(HandbookItem).GetProperty("Id")!.SetValue(lateHb, lateModdedKeyId);
        typeof(HandbookItem).GetProperty("Price")!.SetValue(lateHb, 150_000.0);
        env.TemplateTable.Handbook.Items.Add(lateHb);

        // Late durability edit on curated Dorm314 marked key
        env.TemplateTable.Items[Dorm314MarkedKeyId].Properties!.MaximumNumberOfUsage = 77;

        // Late grid edit on untouched Filing Cabinet (2x2 -> 3x3) and Duffle Bag (4x4 -> 5x4)
        GridProperties drawerGrid = env.TemplateTable.Items[BalanceConstants.FilingCabinetDrawerTemplateId].Properties!.Grids!.First().Properties!;
        drawerGrid.CellsH = 3;
        drawerGrid.CellsV = 3;
        GridProperties duffleGrid = env.TemplateTable.Items[BalanceConstants.StandardDuffleBagTemplateId].Properties!.Grids!.First().Properties!;
        duffleGrid.CellsH = 5;
        duffleGrid.CellsV = 4;

        // Late-added custom container (3x4 = 12)
        var customGridProps = (GridProperties)RuntimeHelpers.GetUninitializedObject(typeof(GridProperties));
        customGridProps.CellsH = 3;
        customGridProps.CellsV = 4;
        var customGrid = (Grid)RuntimeHelpers.GetUninitializedObject(typeof(Grid));
        typeof(Grid).GetProperty("Properties")!.SetValue(customGrid, customGridProps);
        var customTplProps = (TemplateItemProperties)RuntimeHelpers.GetUninitializedObject(typeof(TemplateItemProperties));
        typeof(TemplateItemProperties).GetProperty("Grids")!.SetValue(customTplProps, new[] { customGrid });
        var customTpl = (TemplateItem)RuntimeHelpers.GetUninitializedObject(typeof(TemplateItem));
        typeof(TemplateItem).GetProperty("Id")!.SetValue(customTpl, lateCustomContainerId);
        typeof(TemplateItem).GetProperty("Properties")!.SetValue(customTpl, customTplProps);
        env.TemplateTable.Items[lateCustomContainerId] = customTpl;

        // Late modded map matching "custom_late_map"
        var lateMapBase = (LocationBase)RuntimeHelpers.GetUninitializedObject(typeof(LocationBase));
        typeof(LocationBase).GetProperty("Id")!.SetValue(lateMapBase, "custom_late_map");
        var lateMapLoc = (Location)RuntimeHelpers.GetUninitializedObject(typeof(Location));
        typeof(Location).GetProperty("Base")!.SetValue(lateMapLoc, lateMapBase);
        typeof(Location).GetProperty("StaticLoot")!.SetValue(
            lateMapLoc,
            new LazyLoad<Dictionary<MongoId, StaticLootDetails>>(() => new Dictionary<MongoId, StaticLootDetails>(), false));
        env.LocationTable.GetDictionary()["custom_late_map"] = lateMapLoc;

        var (lateLogger, lateRecorder) = TestLoggerProxy.CreateRecording<DynamicKeyLootLatePlugin>();
        var latePlugin = new DynamicKeyLootLatePlugin(
            configProvider,
            keyCatalog,
            env.LocationTable,
            econ,
            grid,
            [],
            lateLogger);

        // 1,000,000: LatePlugin re-hydrates catalog, refreshes grids non-destructively, and validates mapMultipliers
        await latePlugin.OnLoadAsync(CancellationToken.None);

        // Catalog picked up late modded key + late durability override
        Assert.Equal(218, keyCatalog.Keys.Count);
        Assert.True(keyCatalog.ById.TryGetValue(lateModdedKeyId, out KeyDescriptor? lateDesc));
        Assert.Equal(KeyRarity.Rare, lateDesc!.Rarity);
        Assert.Equal(12, lateDesc.MaxUses);
        Assert.Equal(77, keyCatalog.ById[Dorm314MarkedKeyId].MaxUses);

        // Jacket (expanded by DKL in Apply): pre-DKL vanilla area 4 preserved, post area 9 preserved, template not mutated again
        Assert.Equal(4, grid.GetVanillaGridArea(BalanceConstants.StandardJacketTemplateId));
        Assert.Equal(9, grid.GetPostGridArea(BalanceConstants.StandardJacketTemplateId));
        Assert.Equal((3, 3, 9), ContainerLootSimulator.ReadContainerGridLimits(env.TemplateTable, BalanceConstants.StandardJacketTemplateId));

        // Untouched built-in containers resized by late mods update both vanilla & post area
        Assert.Equal(9, grid.GetVanillaGridArea(BalanceConstants.FilingCabinetDrawerTemplateId));
        Assert.Equal(9, grid.GetPostGridArea(BalanceConstants.FilingCabinetDrawerTemplateId));
        Assert.Equal(20, grid.GetVanillaGridArea(BalanceConstants.StandardDuffleBagTemplateId));
        Assert.Equal(20, grid.GetPostGridArea(BalanceConstants.StandardDuffleBagTemplateId));

        // Late-added custom container captured
        Assert.Equal(12, grid.GetVanillaGridArea(lateCustomContainerId));
        Assert.Equal(12, grid.GetPostGridArea(lateCustomContainerId));

        // If a late mod further resizes a DKL-expanded Jacket (3x3 -> 4x4), RefreshPostLoad updates post area while keeping vanilla area = 4
        GridProperties jacketGrid = env.TemplateTable.Items[BalanceConstants.StandardJacketTemplateId].Properties!.Grids!.First().Properties!;
        jacketGrid.CellsH = 4;
        jacketGrid.CellsV = 4;
        grid.RefreshPostLoad();
        Assert.Equal(4, grid.GetVanillaGridArea(BalanceConstants.StandardJacketTemplateId));
        Assert.Equal(16, grid.GetPostGridArea(BalanceConstants.StandardJacketTemplateId));

        // Unmatched mapMultipliers ("labs", "factory") warn; valid vanilla & loaded modded maps do not
        Assert.Equal(2, lateRecorder.Entries.Count(e => e.Level == "Warning"));
        Assert.Contains(lateRecorder.Entries, e => e.Level == "Warning" && e.Message.Contains("entry 'labs'", StringComparison.Ordinal));
        Assert.Contains(lateRecorder.Entries, e => e.Level == "Warning" && e.Message.Contains("entry 'factory'", StringComparison.Ordinal));
        Assert.DoesNotContain(lateRecorder.Entries, e => e.Level == "Warning" && e.Message.Contains("entry 'customs'", StringComparison.Ordinal));
        Assert.DoesNotContain(lateRecorder.Entries, e => e.Level == "Warning" && e.Message.Contains("entry 'custom_late_map'", StringComparison.Ordinal));
    }

    [Fact]
    public async Task EconomyFeature_PostLoad_ShouldBlacklistLateKeysOnFence_AndScaleLateHandbookAndMissingFleaPricesWithoutDoubleScaling()
    {
        var snapshot = SptDatabaseLoader.LoadGoldenFixture();

        static void RegisterLateKey(
            InMemorySptEnvironment env,
            MongoId id,
            string name,
            double handbookPrice,
            double? fleaPrice)
        {
            var item = (TemplateItem)RuntimeHelpers.GetUninitializedObject(typeof(TemplateItem));
            typeof(TemplateItem).GetProperty("Id")!.SetValue(item, id);
            typeof(TemplateItem).GetProperty("Parent")!.SetValue(item, BalanceConstants.KeyMechanicalBaseclassId);
            typeof(TemplateItem).GetProperty("Type")!.SetValue(item, "Item");
            typeof(TemplateItem).GetProperty("Name")!.SetValue(item, name);
            var props = (TemplateItemProperties)RuntimeHelpers.GetUninitializedObject(typeof(TemplateItemProperties));
            typeof(TemplateItemProperties).GetProperty("RarityPvE")!.SetValue(props, "Rare");
            typeof(TemplateItemProperties).GetProperty("QuestItem")!.SetValue(props, false);
            props.MaximumNumberOfUsage = 20;
            typeof(TemplateItem).GetProperty("Properties")!.SetValue(item, props);
            env.TemplateTable.Items[id] = item;

            var hb = (HandbookItem)RuntimeHelpers.GetUninitializedObject(typeof(HandbookItem));
            typeof(HandbookItem).GetProperty("Id")!.SetValue(hb, id);
            typeof(HandbookItem).GetProperty("Price")!.SetValue(hb, handbookPrice);
            env.TemplateTable.Handbook.Items.Add(hb);

            if (fleaPrice.HasValue)
            {
                env.TemplateTable.Prices[id] = fleaPrice.Value;
            }
        }

        // Case 1: banKeysFromFence == true with default 1.0x prices (no early price pass executed)
        var envFenceOnly = snapshot.CreateFreshEnvironment();
        var lateFenceKeyId = new MongoId("eeeeeeeeeeeeeeeeeeeeeee3");
        var cfgFenceOnly = new ConfigProvider(
            ConfigLoader.Resolve(new DynamicKeyLootConfig
            {
                Preset = "Balanced",
                BanKeysFromFence = true
            }),
            AppContext.BaseDirectory);
        var catFenceOnly = new KeyCatalog(cfgFenceOnly, envFenceOnly.TemplateTable, new ItemFilterService(envFenceOnly.ItemConfig), TestLoggerProxy.Create<KeyCatalog>());
        var econFenceOnly = new EconomyFeature(cfgFenceOnly, catFenceOnly, envFenceOnly.TemplateTable, envFenceOnly.TradersTable, envFenceOnly.TraderConfig, envFenceOnly.RagfairConfig, CreateRealRagfairOfferService(envFenceOnly), TestLoggerProxy.Create<EconomyFeature>());
        var gridFenceOnly = new ContainerGridFeature(cfgFenceOnly, envFenceOnly.TemplateTable, TestLoggerProxy.Create<ContainerGridFeature>());

        await new DynamicKeyLootEarlyPlugin(cfgFenceOnly, catFenceOnly, [econFenceOnly, gridFenceOnly], TestLoggerProxy.Create<DynamicKeyLootEarlyPlugin>()).OnLoadAsync(CancellationToken.None);
        Assert.DoesNotContain(lateFenceKeyId, envFenceOnly.TraderConfig.Fence.Blacklist);

        RegisterLateKey(envFenceOnly, lateFenceKeyId, "LateFenceOnlyKey", handbookPrice: 12_000.0, fleaPrice: null);
        await new DynamicKeyLootLatePlugin(cfgFenceOnly, catFenceOnly, envFenceOnly.LocationTable, econFenceOnly, gridFenceOnly, [], TestLoggerProxy.Create<DynamicKeyLootLatePlugin>()).OnLoadAsync(CancellationToken.None);

        Assert.Contains(lateFenceKeyId, envFenceOnly.TraderConfig.Fence.Blacklist);
        Assert.Equal(12_000.0, envFenceOnly.TemplateTable.Handbook.Items.First(h => h.Id == lateFenceKeyId).Price!.Value);

        // Case 2: traderPriceMultiplier = 0.50, fleaPriceMultiplier = 0.80, banKeysFromFence = true
        var envScaled = snapshot.CreateFreshEnvironment();
        ConfigureRealisticSpt416RagfairConfig(envScaled.RagfairConfig, useHandbookPrice: true);
        double origDorm308Hb = envScaled.TemplateTable.Handbook.Items.First(h => h.Id == Dorm308KeyId).Price!.Value;

        var lateNoFleaKeyId = new MongoId("eeeeeeeeeeeeeeeeeeeeeee4");
        var lateWithFleaKeyId = new MongoId("eeeeeeeeeeeeeeeeeeeeeee5");

        var cfgScaled = new ConfigProvider(
            ConfigLoader.Resolve(new DynamicKeyLootConfig
            {
                Preset = "Balanced",
                BanKeysFromFence = true,
                TraderPriceMultiplier = 0.50,
                FleaPriceMultiplier = 0.80
            }),
            AppContext.BaseDirectory);
        var catScaled = new KeyCatalog(cfgScaled, envScaled.TemplateTable, new ItemFilterService(envScaled.ItemConfig), TestLoggerProxy.Create<KeyCatalog>());
        var econScaled = new EconomyFeature(cfgScaled, catScaled, envScaled.TemplateTable, envScaled.TradersTable, envScaled.TraderConfig, envScaled.RagfairConfig, CreateRealRagfairOfferService(envScaled), TestLoggerProxy.Create<EconomyFeature>());
        var gridScaled = new ContainerGridFeature(cfgScaled, envScaled.TemplateTable, TestLoggerProxy.Create<ContainerGridFeature>());

        await new DynamicKeyLootEarlyPlugin(cfgScaled, catScaled, [econScaled, gridScaled], TestLoggerProxy.Create<DynamicKeyLootEarlyPlugin>()).OnLoadAsync(CancellationToken.None);

        // Late mod adds keys after RagfairCallbacks (e.g. 950,000)
        RagfairPriceService priceSvc = CreateRealRagfairPriceService(envScaled);
        priceSvc.Load();
        await new DynamicKeyLootPostRagfairPlugin(cfgScaled, econScaled, TestLoggerProxy.Create<DynamicKeyLootPostRagfairPlugin>()).OnLoadAsync(CancellationToken.None);

        RegisterLateKey(envScaled, lateNoFleaKeyId, "LateNoFleaKey", handbookPrice: 700_000.0, fleaPrice: null);
        RegisterLateKey(envScaled, lateWithFleaKeyId, "LateWithFleaKey", handbookPrice: 100_000.0, fleaPrice: 140_000.0);

        await new DynamicKeyLootLatePlugin(cfgScaled, catScaled, envScaled.LocationTable, econScaled, gridScaled, [], TestLoggerProxy.Create<DynamicKeyLootLatePlugin>()).OnLoadAsync(CancellationToken.None);

        // Fence blacklist includes both late keys
        Assert.Contains(lateNoFleaKeyId, envScaled.TraderConfig.Fence.Blacklist);
        Assert.Contains(lateWithFleaKeyId, envScaled.TraderConfig.Fence.Blacklist);

        // Early key was NOT double-scaled at PostLoad
        Assert.Equal(EconomyFeature.ScalePriceValue(origDorm308Hb, 0.50), envScaled.TemplateTable.Handbook.Items.First(h => h.Id == Dorm308KeyId).Price!.Value);

        // Late keys have Handbook scaled once (0.50x) and Flea prices scaled once (0.80x from unscaled Handbook/Flea base)
        Assert.Equal(350_000.0, envScaled.TemplateTable.Handbook.Items.First(h => h.Id == lateNoFleaKeyId).Price!.Value);
        Assert.Equal(560_000.0, envScaled.TemplateTable.Prices[lateNoFleaKeyId]);
        Assert.Equal(50_000.0, envScaled.TemplateTable.Handbook.Items.First(h => h.Id == lateWithFleaKeyId).Price!.Value);
        Assert.Equal(112_000.0, envScaled.TemplateTable.Prices[lateWithFleaKeyId]);

        // Re-running Hydrate() after PostLoad Handbook scaling preserves 700k Apex tier on lateNoFleaKeyId
        Assert.Equal(KeyRarity.Apex, catScaled.ById[lateNoFleaKeyId].Rarity);
        catScaled.Hydrate();
        Assert.Equal(KeyRarity.Apex, catScaled.ById[lateNoFleaKeyId].Rarity);
    }

    private static void ConfigureRealisticSpt416RagfairConfig(RagfairConfig ragfairConfig, bool useHandbookPrice)
    {
        GenerateFleaPrices gen = ragfairConfig.Dynamic.GenerateBaseFleaPrices;
        gen.UseHandbookPrice = useHandbookPrice;
        typeof(GenerateFleaPrices).GetProperty("PriceMultiplier")!.SetValue(gen, 1.5);
        typeof(GenerateFleaPrices).GetProperty("PreventPriceBeingBelowTraderBuyPrice")!.SetValue(gen, true);
        typeof(GenerateFleaPrices).GetProperty("UseHideoutCraftMultiplier")!.SetValue(gen, true);
        typeof(GenerateFleaPrices).GetProperty("HideoutCraftMultiplier")!.SetValue(gen, 0.8);
        typeof(GenerateFleaPrices).GetProperty("ItemTplMultiplierOverride")!.SetValue(
            gen,
            new Dictionary<MongoId, double>
            {
                [Dorm314MarkedKeyId] = 1.8
            });
        typeof(GenerateFleaPrices).GetProperty("ItemTypeMultiplierOverride")!.SetValue(
            gen,
            new Dictionary<MongoId, double>
            {
                [BalanceConstants.KeycardBaseclassId] = 2.5,
                [MoneyBaseclassId] = 1.0
            });
    }

    private static RagfairPriceService CreateRealRagfairPriceService(
        InMemorySptEnvironment env,
        params MongoId[] hideoutCraftInputIds)
    {
        var defaultCategoryId = new MongoId("5b47574386f77428ca22b2ef");
        typeof(HandbookBase).GetProperty("Categories")!.SetValue(env.TemplateTable.Handbook, new List<HandbookCategory>());
        foreach (HandbookItem hb in env.TemplateTable.Handbook.Items)
        {
            if (hb.ParentId.IsEmpty)
            {
                typeof(HandbookItem).GetProperty("ParentId")!.SetValue(hb, defaultCategoryId);
            }
        }

        typeof(ItemConfig).GetProperty("HandbookPriceOverride")!.SetValue(
            env.ItemConfig,
            new Dictionary<MongoId, HandbookPriceOverride>());

        foreach (var (traderId, trader) in env.TradersTable)
        {
            if (trader.Base == null)
            {
                double buyCoef = traderId == TherapistId ? 37.0 : 50.0; // Therapist pays 63% (100 - 37)
                var tBase = new TraderBase
                {
                    Id = traderId,
                    LoyaltyLevels = [new TraderLoyaltyLevel { BuyPriceCoefficient = buyCoef }]
                };
                typeof(Trader).GetProperty("Base")!.SetValue(trader, tBase);
            }
        }

        ICloner cloner = new SPTarkov.Server.Core.Utils.Cloners.FastCloner();
        var randomUtil = new RandomUtil(TestLoggerProxy.Create<RandomUtil>(), cloner);
        var handbookHelper = new HandbookHelper(
            TestLoggerProxy.Create<HandbookHelper>(),
            env.TemplateTable,
            env.ItemConfig,
            cloner);
        var traderHelper = new TraderHelper(
            TestLoggerProxy.Create<TraderHelper>(),
            null!,
            env.TradersTable,
            null!,
            handbookHelper,
            null!,
            null!,
            null!,
            randomUtil,
            env.TraderConfig);
        var zeroMongoId = new MongoId("000000000000000000000000");
        foreach (var (tplId, tplItem) in env.TemplateTable.Items)
        {
            if (tplItem.Parent == tplId || tplItem.Parent == zeroMongoId)
            {
                typeof(TemplateItem).GetProperty("Parent")!.SetValue(tplItem, default(MongoId));
            }
        }

        var baseClassSvc = new ItemBaseClassService(
            TestLoggerProxy.Create<ItemBaseClassService>(),
            env.TemplateTable,
            null!);
        baseClassSvc.HydrateItemBaseClassCache();

        var itemHelper = (ItemHelper)Activator.CreateInstance(typeof(ItemHelper),
        [
            TestLoggerProxy.Create<ItemHelper>(),
            env.TemplateTable,
            randomUtil,
            handbookHelper,
            baseClassSvc,
            new ItemFilterService(env.ItemConfig),
            null,
            null,
            cloner
        ])!;

        var hideoutTable = (HideoutTable)RuntimeHelpers.GetUninitializedObject(typeof(HideoutTable));
        var prodData = new HideoutProductionData
        {
            Recipes = hideoutCraftInputIds
                .Select(tplId => new HideoutProduction
                {
                    Id = new MongoId(),
                    EndProduct = GpuTemplateId,
                    Requirements = [new SPTarkov.Server.Core.Models.Eft.Hideout.Requirement { Type = "Item", TemplateId = tplId, Count = 1 }]
                })
                .ToList()
        };
        typeof(HideoutTable).GetProperty("Production")!.SetValue(hideoutTable, prodData);

        return new RagfairPriceService(
            TestLoggerProxy.Create<RagfairPriceService>(),
            env.TemplateTable,
            hideoutTable,
            randomUtil,
            handbookHelper,
            traderHelper,
            null!,
            itemHelper,
            null!,
            env.RagfairConfig);
    }

    private static void AddModdedKeyTemplate(
        TemplateTable table,
        MongoId id,
        MongoId parentId,
        double hbPrice)
    {
        var item = (TemplateItem)RuntimeHelpers.GetUninitializedObject(typeof(TemplateItem));
        typeof(TemplateItem).GetProperty("Id")!.SetValue(item, id);
        typeof(TemplateItem).GetProperty("Parent")!.SetValue(item, parentId);
        typeof(TemplateItem).GetProperty("Type")!.SetValue(item, "Item");
        typeof(TemplateItem).GetProperty("Name")!.SetValue(item, $"ModdedKey_{id}");

        var props = (TemplateItemProperties)RuntimeHelpers.GetUninitializedObject(typeof(TemplateItemProperties));
        typeof(TemplateItemProperties).GetProperty("RarityPvE")!.SetValue(props, "Rare");
        typeof(TemplateItemProperties).GetProperty("QuestItem")!.SetValue(props, false);
        props.MaximumNumberOfUsage = 20;
        typeof(TemplateItem).GetProperty("Properties")!.SetValue(item, props);

        table.Items[id] = item;

        var hb = (HandbookItem)RuntimeHelpers.GetUninitializedObject(typeof(HandbookItem));
        typeof(HandbookItem).GetProperty("Id")!.SetValue(hb, id);
        typeof(HandbookItem).GetProperty("Price")!.SetValue(hb, hbPrice);
        table.Handbook.Items.Add(hb);
    }

    private static KeyCatalog CreateHydratedCatalog(IConfigProvider configProvider, InMemorySptEnvironment env)
    {
        var catalog = new KeyCatalog(
            configProvider,
            env.TemplateTable,
            new ItemFilterService(env.ItemConfig),
            TestLoggerProxy.Create<KeyCatalog>());
        catalog.Hydrate();
        return catalog;
    }

    private static RagfairOfferService CreateRealRagfairOfferService(InMemorySptEnvironment env)
    {
        typeof(Dynamic).GetProperty("OfferItemCount")!.SetValue(
            env.RagfairConfig.Dynamic,
            new Dictionary<string, MinMax<int>>
            {
                ["default"] = new() { Min = 100, Max = 100 }
            });

        var randomUtil = new RandomUtil(TestLoggerProxy.Create<RandomUtil>(), null!);
        var itemHelper = (ItemHelper)Activator.CreateInstance(typeof(ItemHelper),
        [
            TestLoggerProxy.Create<ItemHelper>(),
            env.TemplateTable,
            randomUtil,
            null,
            null,
            null,
            null,
            null,
            null
        ])!;
        var ragfairServerHelper = new RagfairServerHelper(
            null!,
            env.TradersTable,
            randomUtil,
            null!,
            itemHelper,
            null!,
            null!,
            null!,
            env.RagfairConfig,
            null!);
        var offerHolder = new RagfairOfferHolder(
            TestLoggerProxy.Create<RagfairOfferHolder>(),
            ragfairServerHelper,
            null!,
            itemHelper);

        return new RagfairOfferService(
            TestLoggerProxy.Create<RagfairOfferService>(),
            null!,
            env.TradersTable,
            null!,
            null!,
            ragfairServerHelper,
            itemHelper,
            null!,
            null!,
            null!,
            offerHolder,
            null!,
            null!,
            env.RagfairConfig,
            null!);
    }

    private static RagfairOffer CreateFleaOffer(
        MongoId keyTpl,
        OfferCreator creator,
        MongoId reqTemplate,
        double reqCount,
        double summaryCost,
        double requirementsCost,
        double itemsCost,
        int? usedKeyCharges = null,
        bool sellInOnePiece = false,
        int quantity = 1)
    {
        var rootItemId = new MongoId();
        var item = new Item
        {
            Id = rootItemId,
            Template = keyTpl,
            Upd = usedKeyCharges.HasValue
                ? new Upd { Key = new UpdKey { NumberOfUsages = usedKeyCharges.Value } }
                : null
        };

        return new RagfairOffer
        {
            Id = new MongoId(),
            Root = rootItemId,
            Items = [item],
            ItemsCost = itemsCost,
            Requirements =
            [
                new OfferRequirement
                {
                    TemplateId = reqTemplate,
                    Count = reqCount
                }
            ],
            RequirementsCost = requirementsCost,
            SummaryCost = summaryCost,
            SellInOnePiece = sellInOnePiece,
            Quantity = quantity,
            CreatedBy = creator,
            User = new RagfairOfferUser
            {
                Id = new MongoId(),
                MemberType = creator == OfferCreator.Trader ? MemberCategory.Trader : MemberCategory.Default
            }
        };
    }

    private sealed class ThrowingStartupFeature(int order) : IStartupFeature
    {
        public int Order => order;
        public void Apply() => throw new InvalidOperationException("Simulated startup failure");
    }

    private sealed class RecordingStartupFeature(int order) : IStartupFeature
    {
        public int Order => order;
        public bool Applied { get; private set; }
        public void Apply() => Applied = true;
    }

    private sealed class ThrowingLocationFeature(int order) : ILocationFeature
    {
        public int Order => order;
        public void Register(string mapId, Location location, string? fallbackMapKey = null) =>
            throw new InvalidOperationException($"Simulated location failure on {mapId}");
    }

    private sealed class RecordingLocationFeature(int order) : ILocationFeature
    {
        public int Order => order;
        public List<(string MapId, string? FallbackMapKey)> Calls { get; } = [];

        public void Register(string mapId, Location location, string? fallbackMapKey = null) =>
            Calls.Add((mapId, fallbackMapKey));
    }

    private static double FindTherapistCashLabsCardPrice(InMemorySptEnvironment env)
    {
        TraderAssort assort = env.TradersTable[TherapistId].Assort;
        foreach (Item item in assort.Items)
        {
            if (item.Template == LabsAccessCardId
                && assort.BarterScheme.TryGetValue(item.Id, out var groups)
                && groups.Count == 1
                && groups[0].Count == 1
                && groups[0][0].Template == BalanceConstants.RoubleTemplateId)
            {
                return groups[0][0].Count!.Value;
            }
        }

        throw new InvalidOperationException("Therapist cash Labs access keycard offer not found in fixture.");
    }

    private static void VerifyAllItemBartersUntouched(InMemorySptEnvironment baseline, InMemorySptEnvironment actual)
    {
        int checkedBarters = 0;
        foreach (var (traderId, baseTrader) in baseline.TradersTable)
        {
            var actAssort = actual.TradersTable[traderId].Assort;
            foreach (var (assortId, baseGroups) in baseTrader.Assort.BarterScheme)
            {
                bool isPureSingleCurrency = baseGroups.All(g => g.Count == 1 && BalanceConstants.CurrencyTemplateIds.Contains(g[0].Template));
                if (isPureSingleCurrency)
                {
                    continue;
                }

                var actGroups = actAssort.BarterScheme[assortId];
                for (int gi = 0; gi < baseGroups.Count; gi++)
                {
                    for (int bi = 0; bi < baseGroups[gi].Count; bi++)
                    {
                        Assert.Equal(baseGroups[gi][bi].Count, actGroups[gi][bi].Count);
                        checkedBarters++;
                    }
                }
            }
        }

        Assert.True(checkedBarters > 0);
    }
}
