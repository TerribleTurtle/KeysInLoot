using System.Collections.Frozen;
using DynamicKeyLoot.Core;
using DynamicKeyLoot.Features;
using DynamicKeyLoot.Tests.Simulation;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;

namespace DynamicKeyLoot.Tests;

public sealed class ContainerAndLooseSimulationTests
{
    [Fact]
    public async Task M1Calibration_ShouldKeepTotalKeysPer100InvariantAcrossLevels1To60_WhileShiftingTierQuality()
    {
        var snapshot = SptDatabaseLoader.LoadGoldenFixture();
        int currentLevel = 1;
        var ctx = await ContainerLootSimulator.ExecuteModInMemoryAsync(
            snapshot,
            "Balanced",
            snapshotFactory: mapId => new RaidSnapshot(
                mapId,
                currentLevel,
                [new PlayerRaidState(currentLevel, FrozenSet<MongoId>.Empty, FrozenSet<MongoId>.Empty)]));

        currentLevel = 1;
        var woodsJacketL1 = ContainerLootSimulator.ComputeAnalyticalMetrics(ctx, "woods", "Jacket", BalanceConstants.StandardJacketTemplateId);
        var jacketL1 = ContainerLootSimulator.ComputeAnalyticalMetrics(ctx, "bigmap", "Jacket", BalanceConstants.StandardJacketTemplateId);
        var drawerL1 = ContainerLootSimulator.ComputeAnalyticalMetrics(ctx, "tarkovstreets", "Drawer", BalanceConstants.FilingCabinetDrawerTemplateId);
        var safeL1 = ContainerLootSimulator.ComputeAnalyticalMetrics(ctx, "woods", "Safe", BalanceConstants.StandardSafeTemplateId);

        currentLevel = 22;
        var woodsJacketL22 = ContainerLootSimulator.ComputeAnalyticalMetrics(ctx, "woods", "Jacket", BalanceConstants.StandardJacketTemplateId);
        var jacketL22 = ContainerLootSimulator.ComputeAnalyticalMetrics(ctx, "bigmap", "Jacket", BalanceConstants.StandardJacketTemplateId);
        var drawerL22 = ContainerLootSimulator.ComputeAnalyticalMetrics(ctx, "tarkovstreets", "Drawer", BalanceConstants.FilingCabinetDrawerTemplateId);
        var safeL22 = ContainerLootSimulator.ComputeAnalyticalMetrics(ctx, "woods", "Safe", BalanceConstants.StandardSafeTemplateId);

        currentLevel = 60;
        var woodsJacketL60 = ContainerLootSimulator.ComputeAnalyticalMetrics(ctx, "woods", "Jacket", BalanceConstants.StandardJacketTemplateId);
        var jacketL60 = ContainerLootSimulator.ComputeAnalyticalMetrics(ctx, "bigmap", "Jacket", BalanceConstants.StandardJacketTemplateId);
        var drawerL60 = ContainerLootSimulator.ComputeAnalyticalMetrics(ctx, "tarkovstreets", "Drawer", BalanceConstants.FilingCabinetDrawerTemplateId);
        var safeL60 = ContainerLootSimulator.ComputeAnalyticalMetrics(ctx, "woods", "Safe", BalanceConstants.StandardSafeTemplateId);

        // Total keys/100 stays 100% invariant from Level 1 to Level 60:
        // - Standard 1.0x map (Woods): exact 15.000/100 Jackets and 3.500/100 Safes
        // - Customs (1.20x odds multiplier on alpha): 17.476/100 Jackets (> vanilla 16.03/100)
        // - Streets Drawers: exact 5.500/100 Drawers
        Assert.Equal(15.0, woodsJacketL1.ExpectedKeysPer100Containers, precision: 3);
        Assert.Equal(woodsJacketL1.ExpectedKeysPer100Containers, woodsJacketL22.ExpectedKeysPer100Containers, precision: 4);
        Assert.Equal(woodsJacketL22.ExpectedKeysPer100Containers, woodsJacketL60.ExpectedKeysPer100Containers, precision: 4);

        double expectedCustomsJackets = 100.0 * (1.20 * (0.15 / 0.85)) / (1.0 + 1.20 * (0.15 / 0.85)); // 17.4757/100
        Assert.Equal(expectedCustomsJackets, jacketL1.ExpectedKeysPer100Containers, precision: 3);
        Assert.Equal(jacketL1.ExpectedKeysPer100Containers, jacketL22.ExpectedKeysPer100Containers, precision: 4);
        Assert.Equal(jacketL22.ExpectedKeysPer100Containers, jacketL60.ExpectedKeysPer100Containers, precision: 4);

        Assert.Equal(5.5, drawerL1.ExpectedKeysPer100Containers, precision: 3);
        Assert.Equal(drawerL1.ExpectedKeysPer100Containers, drawerL22.ExpectedKeysPer100Containers, precision: 4);
        Assert.Equal(drawerL22.ExpectedKeysPer100Containers, drawerL60.ExpectedKeysPer100Containers, precision: 4);

        Assert.Equal(3.5, safeL1.ExpectedKeysPer100Containers, precision: 3);
        Assert.Equal(safeL1.ExpectedKeysPer100Containers, safeL22.ExpectedKeysPer100Containers, precision: 4);
        Assert.Equal(safeL22.ExpectedKeysPer100Containers, safeL60.ExpectedKeysPer100Containers, precision: 4);

        // Meanwhile internal Apex + SuperRare quality rises smoothly from L1 -> L22 -> L60!
        Assert.True(jacketL1.ExpectedApexPer100 < jacketL22.ExpectedApexPer100);
        Assert.True(jacketL22.ExpectedApexPer100 < jacketL60.ExpectedApexPer100);

        // Verify analytical vs Monte Carlo agreement on 2x2 Casual Jacket (MaxCount = 2, [1: 72%, 2: 28%])
        var casualCtx = await ContainerLootSimulator.ExecuteModInMemoryAsync(snapshot, "Casual");
        var casualAnalytical = ContainerLootSimulator.ComputeAnalyticalMetrics(casualCtx, "woods", "Jacket", BalanceConstants.StandardJacketTemplateId);
        var casualMc = ContainerLootSimulator.RunMonteCarlo(casualCtx, "woods", BalanceConstants.StandardJacketTemplateId, trials: 20_000, seed: 1337);
        Assert.Equal(28.0, casualAnalytical.ExpectedKeysPer100Containers, precision: 2);
        Assert.Equal(0, casualMc.DroppedByMaxCount);
        Assert.InRange(Math.Abs(casualAnalytical.ExpectedKeysPer100Containers - casualMc.SimulatedKeysPer100Containers), 0.0, 1.5);
    }

    [Fact]
    public async Task HomeMapAffinity_ShouldPreserveTotalKeysPer100AcrossAll13Maps_AndLotsOfLoot5xShouldStayInvariant()
    {
        var snapshot = SptDatabaseLoader.LoadGoldenFixture();
        var withHome = await ContainerLootSimulator.ExecuteModInMemoryAsync(
            snapshot, "Balanced", cfg => cfg.EnableHomeMapBoost = true);
        var withoutHome = await ContainerLootSimulator.ExecuteModInMemoryAsync(
            snapshot, "Balanced", cfg => cfg.EnableHomeMapBoost = false);

        foreach (var (folder, _) in ContainerLootSimulator.PlayableMaps)
        {
            MongoId jid = folder == "labyrinth"
                ? BalanceConstants.LabyrinthJacketTemplateId
                : BalanceConstants.StandardJacketTemplateId;

            var mOn = ContainerLootSimulator.ComputeAnalyticalMetrics(withHome, folder, "Jacket", jid);
            var mOff = ContainerLootSimulator.ComputeAnalyticalMetrics(withoutHome, folder, "Jacket", jid);
            if (mOn.ExistsOnMap)
            {
                Assert.Equal(mOff.ExpectedKeysPer100Containers, mOn.ExpectedKeysPer100Containers, precision: 4);
            }
        }

        // Simulate a 5x "Lots of Loot" companion mod inflating non-key item weights before raid evaluation
        Location woods = withHome.Environment.LocationTable.Woods!;
        woods.StaticLoot!.AddTransformer(sl =>
        {
            // Wait: transformers run in registration order; let's test scaling raw container weights BEFORE ContainerLootFeature!
            return sl;
        });

        var env5x = snapshot.CreateFreshEnvironment();
        var rawDetails = env5x.LocationTable.Woods!.StaticLoot!.Value![BalanceConstants.StandardJacketTemplateId];
        var scaledDetails = new SPTarkov.Server.Core.Models.Eft.Common.StaticLootDetails
        {
            ItemCountDistribution = rawDetails.ItemCountDistribution,
            ItemDistribution = rawDetails.ItemDistribution!
                .Where(d => !withHome.KeyCatalog.ById.ContainsKey(d.Tpl))
                .Select(d => new SPTarkov.Server.Core.Models.Eft.Common.ItemDistribution
                {
                    Tpl = d.Tpl,
                    RelativeProbability = (d.RelativeProbability ?? 0f) * 5.0f
                })
                .ToArray()
        };

        var snapWoods = new RaidSnapshot("woods", 22, [new PlayerRaidState(22, FrozenSet<MongoId>.Empty, FrozenSet<MongoId>.Empty)]);
        withHome.ContainerLootFeature.ApplyContainerCalibration(
            "woods",
            BalanceConstants.StandardJacketTemplateId,
            ContainerFamily.Jacket,
            scaledDetails,
            FrozenSet<MongoId>.Empty,
            snapWoods,
            withHome.ConfigProvider.Settings);

        double totalW = scaledDetails.ItemDistribution!.Sum(d => (double)(d.RelativeProbability ?? 0f));
        double keyW = scaledDetails.ItemDistribution!.Where(d => withHome.KeyCatalog.ById.ContainsKey(d.Tpl)).Sum(d => (double)(d.RelativeProbability ?? 0f));
        Assert.Equal(15.0, 100.0 * (keyW / totalW), precision: 2);
    }

    [Fact]
    public async Task SafeBankExclusion_ColoredKeycardGating_CustomsUnknownKeyFloor_AndGlobalCap1Guard_ShouldHold()
    {
        var snapshot = SptDatabaseLoader.LoadGoldenFixture();
        var balanced = await ContainerLootSimulator.ExecuteModInMemoryAsync(snapshot, "Balanced");
        var hardcore = await ContainerLootSimulator.ExecuteModInMemoryAsync(snapshot, "Hardcore");
        var casual = await ContainerLootSimulator.ExecuteModInMemoryAsync(snapshot, "Casual");

        // 1. Cash-only SafeBank (64d11702dd0cd96ab82c3280) on Streets stays 100% cash-only (0 keys injected!)
        var streetsLoot = balanced.Environment.LocationTable.TarkovStreets!.StaticLoot!.Value!;
        Assert.True(streetsLoot.TryGetValue(BalanceConstants.ExcludedCashOnlyTellerSafeBankId, out var tellerDrawer));
        Assert.DoesNotContain(tellerDrawer!.ItemDistribution!, d => balanced.KeyCatalog.ById.ContainsKey(d.Tpl));
        Assert.All(tellerDrawer.ItemDistribution!, d => Assert.Contains(d.Tpl, (IEnumerable<MongoId>)BalanceConstants.CurrencyTemplateIds));

        // 2. Safes have Common == 0 across all presets; Colored Keycards (Apex Keycards) == 0 outside Safes on Hardcore/Balanced, > 0 on Casual
        foreach (var ctx in new[] { hardcore, balanced, casual })
        {
            var safeMetrics = ContainerLootSimulator.ComputeAnalyticalMetrics(ctx, "bigmap", "Safe", BalanceConstants.StandardSafeTemplateId);
            Assert.Equal(0.0, safeMetrics.ExpectedCommonPer100);
        }

        var apexKeycardIds = balanced.KeyCatalog.Keys
            .Where(k => k.Kind == KeyKind.Keycard && k.Rarity == KeyRarity.Apex)
            .Select(k => k.Id)
            .ToHashSet();
        Assert.NotEmpty(apexKeycardIds);

        var balJacketPool = balanced.Environment.LocationTable.Bigmap!.StaticLoot!.Value![BalanceConstants.StandardJacketTemplateId].ItemDistribution!;
        var balSafePool = balanced.Environment.LocationTable.Bigmap!.StaticLoot!.Value![BalanceConstants.StandardSafeTemplateId].ItemDistribution!;
        var casJacketPool = casual.Environment.LocationTable.Bigmap!.StaticLoot!.Value![BalanceConstants.StandardJacketTemplateId].ItemDistribution!;

        Assert.DoesNotContain(balJacketPool, d => apexKeycardIds.Contains(d.Tpl));
        Assert.Contains(balSafePool, d => apexKeycardIds.Contains(d.Tpl) && (d.RelativeProbability ?? 0f) > 0f);
        Assert.Contains(casJacketPool, d => apexKeycardIds.Contains(d.Tpl) && (d.RelativeProbability ?? 0f) > 0f);

        // 3. Customs Dead Scav native Unknown key (593962ca86f774068014d9af) >= 5.19% share floor while unowned, released once owned!
        var unknownKeyId = new MongoId("593962ca86f774068014d9af");
        bool ownsUnknown = false;
        var unkCtx = await ContainerLootSimulator.ExecuteModInMemoryAsync(
            snapshot,
            "Balanced",
            snapshotFactory: mapId => new RaidSnapshot(
                mapId,
                5,
                [new PlayerRaidState(5, FrozenSet<MongoId>.Empty, ownsUnknown ? FrozenSet.Create(unknownKeyId) : FrozenSet<MongoId>.Empty)]));

        var dsUnowned = unkCtx.Environment.LocationTable.Bigmap!.StaticLoot!.Value![BalanceConstants.StandardDeadScavTemplateId].ItemDistribution!;
        double unownedShare = dsUnowned.Where(d => d.Tpl == unknownKeyId).Sum(d => (double)(d.RelativeProbability ?? 0f))
                              / dsUnowned.Sum(d => (double)(d.RelativeProbability ?? 0f));
        Assert.True(unownedShare >= 0.0519, $"Expected >= 5.19% Unknown key share when unowned, got {unownedShare:P3}");

        ownsUnknown = true;
        var dsOwned = unkCtx.Environment.LocationTable.Bigmap!.StaticLoot!.Value![BalanceConstants.StandardDeadScavTemplateId].ItemDistribution!;
        double ownedShare = dsOwned.Where(d => d.Tpl == unknownKeyId).Sum(d => (double)(d.RelativeProbability ?? 0f))
                            / dsOwned.Sum(d => (double)(d.RelativeProbability ?? 0f));
        Assert.True(ownedShare < 0.003, $"Expected Unknown key floor to release once owned, got {ownedShare:P3}");

        // 4. Global cap=1 world-key guard (Relaxation, Skybridge, Labs residential) across ALL maps + dynamic itemlimitsbegone unlock
        var cappedKeys = balanced.KeyCatalog.Keys.Where(k => k.CappedLooseSpawnMaps.Count > 0).Select(k => k.Id).ToHashSet();
        Assert.True(cappedKeys.Count >= 3);

        var woodsJacketPool = balanced.Environment.LocationTable.Woods!.StaticLoot!.Value![BalanceConstants.StandardJacketTemplateId].ItemDistribution!;
        Assert.DoesNotContain(woodsJacketPool, d => cappedKeys.Contains(d.Tpl));

        // Simulate itemlimitsbegone raising LootMaxSpawnLimits from 1 to 5 dynamically -> unlocks immediately!
        foreach (var mapLimits in balanced.Environment.LocationConfig.LootMaxSpawnLimits.Values)
        {
            foreach (MongoId ck in cappedKeys)
            {
                if (mapLimits.ContainsKey(ck))
                {
                    mapLimits[ck] = 5;
                }
            }
        }

        var woodsUnlockedPool = balanced.Environment.LocationTable.Woods!.StaticLoot!.Value![BalanceConstants.StandardJacketTemplateId].ItemDistribution!;
        Assert.Contains(woodsUnlockedPool, d => cappedKeys.Contains(d.Tpl) && (d.RelativeProbability ?? 0f) > 0f);
    }

    [Fact]
    public async Task LooseLootFeature_ShouldPreserveHierarchyGenerousHooksMixedPoolsAndCachedIdempotency()
    {
        // Formula checks: 0.06 < 0.1299 strictly preserved; 0.3607 & 0.4812 untouched when cap = 0.15
        double p06 = LooseLootFeature.ComputeSaturatedLooseProbability(0.06, 4.0, 0.15);
        double p13 = LooseLootFeature.ComputeSaturatedLooseProbability(0.1299, 4.0, 0.15);
        Assert.True(p06 > 0.06 && p06 < p13 && p13 < 0.15);
        Assert.Equal(0.3607, LooseLootFeature.ComputeSaturatedLooseProbability(0.3607, 4.0, 0.15), precision: 6);
        Assert.Equal(0.4812, LooseLootFeature.ComputeSaturatedLooseProbability(0.4812, 4.0, 0.15), precision: 6);
        Assert.Equal(0.15, LooseLootFeature.ComputeSaturatedLooseProbability(0.05, 1e300, 0.15), precision: 6);

        // Boot with cacheLooseLoot: true so the EXACT same Spawnpoint object instances pass through 5 consecutive raids!
        var snapshot = SptDatabaseLoader.LoadGoldenFixture();
        var vanillaEnv = snapshot.CreateFreshEnvironment(cacheLooseLoot: false);
        var ctx = await ContainerLootSimulator.ExecuteModInMemoryAsync(snapshot, "Balanced", cacheLooseLoot: true);

        var vanillaCustomsLoose = vanillaEnv.LocationTable.Bigmap!.LooseLoot!.Value!.Spawnpoints!.ToArray();
        var raid1Shoreline = ctx.Environment.LocationTable.Shoreline!.LooseLoot!.Value!.Spawnpoints!
            .Select(sp => (sp.Probability, RelSum: sp.ItemDistribution!.Sum(d => d.RelativeProbability ?? 0.0)))
            .ToArray();

        // Evaluate 4 more raids on the SAME cached Spawnpoint instances -> 0 compounding drift!
        for (int r = 0; r < 4; r++)
        {
            _ = ctx.Environment.LocationTable.Shoreline!.LooseLoot!.Value;
        }

        var raid5Shoreline = ctx.Environment.LocationTable.Shoreline!.LooseLoot!.Value!.Spawnpoints!
            .Select(sp => (sp.Probability, RelSum: sp.ItemDistribution!.Sum(d => d.RelativeProbability ?? 0.0)))
            .ToArray();

        for (int i = 0; i < raid1Shoreline.Length; i++)
        {
            Assert.Equal(raid1Shoreline[i].Probability!.Value, raid5Shoreline[i].Probability!.Value, precision: 9);
            Assert.Equal(raid1Shoreline[i].RelSum, raid5Shoreline[i].RelSum, precision: 9);
        }

        // Verify Mixed spots on Customs (Giving Tree / Marked Room) have 0.00% non-key probability loss
        var moddedCustomsLoose = ctx.Environment.LocationTable.Bigmap!.LooseLoot!.Value!.Spawnpoints!.ToArray();
        int mixedChecked = 0;
        for (int i = 0; i < vanillaCustomsLoose.Length; i++)
        {
            Spawnpoint origSp = vanillaCustomsLoose[i];
            Spawnpoint modSp = moddedCustomsLoose[i];
            var rootByCk = origSp.Template!.Items!
                .Where(it => string.IsNullOrEmpty(it.ParentId))
                .ToDictionary(it => !string.IsNullOrEmpty(it.ComposedKey) ? it.ComposedKey : it.Id.ToString(), it => it.Template);

            bool hasKey = origSp.ItemDistribution!.Any(d => rootByCk.TryGetValue(d.ComposedKey!.Key!, out var t) && ctx.KeyCatalog.ById.ContainsKey(t));
            bool hasNonKey = origSp.ItemDistribution!.Any(d => rootByCk.TryGetValue(d.ComposedKey!.Key!, out var t) && !ctx.KeyCatalog.ById.ContainsKey(t));
            if (!hasKey || !hasNonKey)
            {
                continue;
            }

            mixedChecked++;
            Assert.Equal(origSp.Probability!.Value, modSp.Probability!.Value, precision: 9);

            double origNonKeyShare = origSp.ItemDistribution!
                .Where(d => rootByCk.TryGetValue(d.ComposedKey!.Key!, out var t) && !ctx.KeyCatalog.ById.ContainsKey(t))
                .Sum(d => d.RelativeProbability ?? 0.0) / origSp.ItemDistribution!.Sum(d => d.RelativeProbability ?? 0.0);

            double modNonKeyShare = modSp.ItemDistribution!
                .Where(d => rootByCk.TryGetValue(d.ComposedKey!.Key!, out var t) && !ctx.KeyCatalog.ById.ContainsKey(t))
                .Sum(d => d.RelativeProbability ?? 0.0) / modSp.ItemDistribution!.Sum(d => d.RelativeProbability ?? 0.0);

            Assert.True(modNonKeyShare >= origNonKeyShare - 1e-9, $"Mixed spot lost non-key share: {origNonKeyShare} -> {modNonKeyShare}");
        }

        Assert.True(mixedChecked > 0);
    }

    [Fact]
    public async Task LiveSptData_WholeRaidLocationLootGenerator_ShouldMatchParityWhenEnvVarProvided()
    {
        string? sptDataPath = Environment.GetEnvironmentVariable("SPT_DATA_PATH");
        if (string.IsNullOrWhiteSpace(sptDataPath) || !Directory.Exists(sptDataPath))
        {
            return;
        }

        // Verify live SPT_Data catalog parity with Golden Fixture
        var liveSnap = SptDatabaseLoader.LoadLiveSptData(sptDataPath);
        var liveCtx = await ContainerLootSimulator.ExecuteModInMemoryAsync(liveSnap, "Balanced");
        Assert.Equal(217, liveCtx.KeyCatalog.Keys.Count);

        // Run SPT 4.1.6's actual LocationLootGenerator.GenerateLocationLoot across representative maps
        var harness = await RealSptRaidEngineHarness.CreateAsync(sptDataPath, "Balanced");
        MongoId[] tracked =
        [
            BalanceConstants.StandardJacketTemplateId,
            BalanceConstants.FilingCabinetDrawerTemplateId,
            BalanceConstants.StandardSafeTemplateId,
            BalanceConstants.StandardDeadScavTemplateId,
            BalanceConstants.ExcludedCashOnlyTellerSafeBankId,
        ];

        var customsStats = harness.SimulateWholeRaids("bigmap", raidCount: 30, tracked);
        Assert.Equal(0, customsStats.CappedWorldKeyContainerDrops);
        Assert.InRange(
            customsStats.ContainerStats[BalanceConstants.StandardJacketTemplateId].RandomKeysPer100SpawnedContainers,
            12.5,
            23.5);
        Assert.True(customsStats.AvgLooseCatalogKeysPerRaid > 0.5);

        var streetsStats = harness.SimulateWholeRaids("tarkovstreets", raidCount: 15, tracked);
        Assert.Equal(0, streetsStats.CappedWorldKeyContainerDrops);
        Assert.Equal(0, streetsStats.ContainerStats[BalanceConstants.ExcludedCashOnlyTellerSafeBankId].RandomKeysSpawned);
        Assert.InRange(
            streetsStats.ContainerStats[BalanceConstants.FilingCabinetDrawerTemplateId].RandomKeysPer100SpawnedContainers,
            3.5,
            8.0);
    }
}
