using System.Runtime.CompilerServices;
using DynamicKeyLoot.Core;
using DynamicKeyLoot.Features;
using DynamicKeyLoot.Tests.Simulation;
using SPTarkov.Server.Core.Helpers.Server;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;

namespace DynamicKeyLoot.Tests;

public sealed class EconomyAndGridTests
{
    private static readonly MongoId TherapistId = new("54cb57776803fa99248b456e");
    private static readonly MongoId LabsAccessCardId = new("5c94bbff86f7747ee735c08f");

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
            TestLoggerProxy.Create<ConfigProvider>(),
            (ModHelper)RuntimeHelpers.GetUninitializedObject(typeof(ModHelper)));
        cfgZeroTrader.OverrideInMemory(new DynamicKeyLootConfig
        {
            Preset = "Balanced",
            TraderPriceMultiplier = 0.0,
            FleaPriceMultiplier = 0.80
        });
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
        Assert.Equal(
            ContainerLootSimulator.ReadContainerGridLimits(vanillaEnv.TemplateTable, BalanceConstants.FilingCabinetDrawerTemplateId),
            ContainerLootSimulator.ReadContainerGridLimits(customCtx.Environment.TemplateTable, BalanceConstants.FilingCabinetDrawerTemplateId));
        Assert.Equal(
            ContainerLootSimulator.ReadContainerGridLimits(vanillaEnv.TemplateTable, customTargetId),
            ContainerLootSimulator.ReadContainerGridLimits(customCtx.Environment.TemplateTable, customTargetId));

        // Verify MaxCount == 0 ("uncapped" in EFT) is preserved untouched on Casual Duffle when newCap == oldCap
        var zeroMaxEnv = snapshot.CreateFreshEnvironment();
        zeroMaxEnv.TemplateTable.Items[BalanceConstants.StandardDuffleBagTemplateId].Properties!.Grids!.First().Properties!.MaxCount = 0;
        var gridZero = new ContainerGridFeature(casual.ConfigProvider, zeroMaxEnv.TemplateTable, TestLoggerProxy.Create<ContainerGridFeature>());
        gridZero.Apply();
        Assert.Equal(0, zeroMaxEnv.TemplateTable.Items[BalanceConstants.StandardDuffleBagTemplateId].Properties!.Grids!.First().Properties!.MaxCount);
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
