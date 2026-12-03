using System.Collections.Frozen;
using System.Runtime.CompilerServices;
using KeysInLoot.Core;
using KeysInLoot.Features;
using KeysInLoot.Tests.Simulation;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Spt.Config;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Services.Items;

namespace KeysInLoot.Tests;

[AttributeUsage(AttributeTargets.Method, AllowMultiple = false)]
public sealed class SptDataFactAttribute : FactAttribute
{
    public SptDataFactAttribute()
    {
        string? sptDataPath = Environment.GetEnvironmentVariable("SPT_DATA_PATH");
        if (string.IsNullOrWhiteSpace(sptDataPath) || !Directory.Exists(sptDataPath))
        {
            Skip = "SPT_DATA_PATH is not set or directory does not exist (set SPT_DATA_PATH to live SPT_Data to run whole-raid parity tests).";
        }
    }
}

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
        // - Customs (1.20x odds multiplier on alpha, E_area[N] = 1.0719 on 2x2 Jacket): 17.510/100 Jackets (> vanilla 16.03/100)
        // - Streets Drawers: exact 5.500/100 Drawers
        Assert.Equal(15.0, woodsJacketL1.ExpectedKeysPer100Containers, precision: 3);
        Assert.Equal(woodsJacketL1.ExpectedKeysPer100Containers, woodsJacketL22.ExpectedKeysPer100Containers, precision: 4);
        Assert.Equal(woodsJacketL22.ExpectedKeysPer100Containers, woodsJacketL60.ExpectedKeysPer100Containers, precision: 4);

        double s0Customs = 15.0 / (100.0 * jacketL1.ExpectedTotalItemsPerContainer);
        double rho0Customs = s0Customs / (1.0 - s0Customs);
        double expectedCustomsJackets = 100.0 * jacketL1.ExpectedTotalItemsPerContainer
                                        * ((1.20 * rho0Customs) / (1.0 + 1.20 * rho0Customs)); // 17.510/100
        Assert.Equal(17.510, expectedCustomsJackets, precision: 3);
        Assert.Equal(expectedCustomsJackets, jacketL1.ExpectedKeysPer100Containers, precision: 3);
        Assert.Equal(jacketL1.ExpectedKeysPer100Containers, jacketL22.ExpectedKeysPer100Containers, precision: 4);
        Assert.Equal(jacketL22.ExpectedKeysPer100Containers, jacketL60.ExpectedKeysPer100Containers, precision: 4);

        Assert.Equal(5.5, drawerL1.ExpectedKeysPer100Containers, precision: 3);
        Assert.Equal(drawerL1.ExpectedKeysPer100Containers, drawerL22.ExpectedKeysPer100Containers, precision: 4);
        Assert.Equal(drawerL22.ExpectedKeysPer100Containers, drawerL60.ExpectedKeysPer100Containers, precision: 4);

        Assert.Equal(3.5, safeL1.ExpectedKeysPer100Containers, precision: 3);
        Assert.Equal(safeL1.ExpectedKeysPer100Containers, safeL22.ExpectedKeysPer100Containers, precision: 4);
        Assert.Equal(safeL22.ExpectedKeysPer100Containers, safeL60.ExpectedKeysPer100Containers, precision: 4);

        // Meanwhile internal Apex + SuperRare quality rises smoothly from L1 -> L22 -> L60.
        Assert.True(jacketL1.ExpectedApexPer100 < jacketL22.ExpectedApexPer100);
        Assert.True(jacketL22.ExpectedApexPer100 < jacketL60.ExpectedApexPer100);

        // Verify analytical vs Monte Carlo agreement on Customs Balanced Jacket (CellsH * CellsV = 4)
        // and 2x2 Casual Jacket ([1: 72%, 2: 28%])
        var customsMc = ContainerLootSimulator.RunMonteCarlo(ctx, "bigmap", BalanceConstants.StandardJacketTemplateId, trials: 20_000, seed: 2026);
        Assert.InRange(Math.Abs(jacketL60.ExpectedKeysPer100Containers - customsMc.SimulatedKeysPer100Containers), 0.0, 1.5);

        var casualCtx = await ContainerLootSimulator.ExecuteModInMemoryAsync(snapshot, "Casual");
        var casualAnalytical = ContainerLootSimulator.ComputeAnalyticalMetrics(casualCtx, "woods", "Jacket", BalanceConstants.StandardJacketTemplateId);
        var casualMc = ContainerLootSimulator.RunMonteCarlo(casualCtx, "woods", BalanceConstants.StandardJacketTemplateId, trials: 20_000, seed: 1337);
        Assert.Equal(28.0, casualAnalytical.ExpectedKeysPer100Containers, precision: 2);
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

        int safesChecked = 0;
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

            foreach (MongoId safeId in new[] { BalanceConstants.StandardSafeTemplateId, BalanceConstants.TerragroupSafeTemplateId })
            {
                var safeOn = ContainerLootSimulator.ComputeAnalyticalMetrics(withHome, folder, "Safe", safeId);
                var safeOff = ContainerLootSimulator.ComputeAnalyticalMetrics(withoutHome, folder, "Safe", safeId);
                if (safeOn.ExistsOnMap)
                {
                    safesChecked++;
                    Assert.Equal(safeOff.ExpectedKeysPer100Containers, safeOn.ExpectedKeysPer100Containers, precision: 4);
                }
            }
        }

        Assert.True(safesChecked > 0);

        // Positive HomeMapAffinity skew: non-entry Customs home-map keys genuinely gain 1.60x relative odds vs off-map keys
        var customsHomeOnPool = withHome.Environment.LocationTable.Bigmap!.StaticLoot!.Value![BalanceConstants.StandardJacketTemplateId].ItemDistribution!;
        var customsHomeOffPool = withoutHome.Environment.LocationTable.Bigmap!.StaticLoot!.Value![BalanceConstants.StandardJacketTemplateId].ItemDistribution!;

        double SumSubset(IEnumerable<ItemDistribution> pool, Func<KeyDescriptor, bool> predicate) =>
            pool.Where(d => withHome.KeyCatalog.ById.TryGetValue(d.Tpl, out var kd) && predicate(kd))
                .Sum(d => (double)(d.RelativeProbability ?? 0f));

        double customsHomeOn = SumSubset(customsHomeOnPool, static k => !k.IsMapEntryKey && k.HomeMaps.Contains("bigmap"));
        double customsOffOn = SumSubset(customsHomeOnPool, static k => !k.IsMapEntryKey && !k.HomeMaps.Contains("bigmap"));
        double customsHomeOff = SumSubset(customsHomeOffPool, static k => !k.IsMapEntryKey && k.HomeMaps.Contains("bigmap"));
        double customsOffOff = SumSubset(customsHomeOffPool, static k => !k.IsMapEntryKey && !k.HomeMaps.Contains("bigmap"));
        Assert.True(customsHomeOn > customsHomeOff, "Expected Customs home-map keys to gain pool share when EnableHomeMapBoost is true.");
        Assert.Equal(1.60, (customsHomeOn / customsOffOn) / (customsHomeOff / customsOffOff), precision: 4);

        // isMapEntryKey (e.g. TerraGroup Labs access keycard) remains 1.0x global even on Laboratory
        KeyDescriptor entryCard = withHome.KeyCatalog.Keys.First(static k => k.IsMapEntryKey);
        var labsOnPool = withHome.Environment.LocationTable.Laboratory!.StaticLoot!.Value![BalanceConstants.StandardJacketTemplateId].ItemDistribution!;
        var labsOffPool = withoutHome.Environment.LocationTable.Laboratory!.StaticLoot!.Value![BalanceConstants.StandardJacketTemplateId].ItemDistribution!;
        double entryOn = labsOnPool.First(d => d.Tpl == entryCard.Id).RelativeProbability!.Value;
        double entryOff = labsOffPool.First(d => d.Tpl == entryCard.Id).RelativeProbability!.Value;
        double offMapLabsOn = SumSubset(labsOnPool, static k => !k.IsMapEntryKey && !k.HomeMaps.Contains("laboratory"));
        double offMapLabsOff = SumSubset(labsOffPool, static k => !k.IsMapEntryKey && !k.HomeMaps.Contains("laboratory"));
        Assert.Equal(1.0, (entryOn / offMapLabsOn) / (entryOff / offMapLabsOff), precision: 4);

        // HomeMapAffinity skew is unclipped by MaxCombinedKeyMultiplier
        var unclippedCtx = await ContainerLootSimulator.ExecuteModInMemoryAsync(
            snapshot,
            "Balanced",
            cfg =>
            {
                cfg.EnableHomeMapBoost = true;
                cfg.HomeMapBoostMultiplier = 5.0;
                cfg.MaxCombinedKeyMultiplier = 2.0;
            });
        var unclippedCustomsPool = unclippedCtx.Environment.LocationTable.Bigmap!.StaticLoot!.Value![BalanceConstants.StandardJacketTemplateId].ItemDistribution!;
        double unclippedHome = SumSubset(unclippedCustomsPool, static k => !k.IsMapEntryKey && k.HomeMaps.Contains("bigmap"));
        double unclippedOff = SumSubset(unclippedCustomsPool, static k => !k.IsMapEntryKey && !k.HomeMaps.Contains("bigmap"));
        Assert.Equal(5.0, (unclippedHome / unclippedOff) / (customsHomeOff / customsOffOff), precision: 4);

        // Simulate a real 5x "Lots of Loot" companion mod registering an upstream LazyLoad AddTransformer BEFORE ContainerLootFeature
        var env5xLazy = snapshot.CreateFreshEnvironment();
        Location origWoods = withHome.Environment.LocationTable.Woods!;
        Location woods5x = env5xLazy.LocationTable.Woods!;
        int upstreamTransformerRuns = 0;
        woods5x.StaticLoot!.AddTransformer(sl =>
        {
            upstreamTransformerRuns++;
            StaticLootDetails jacket = sl![BalanceConstants.StandardJacketTemplateId];
            jacket.ItemDistribution = jacket.ItemDistribution!
                .Select(d => withHome.KeyCatalog.ById.ContainsKey(d.Tpl)
                    ? d
                    : new ItemDistribution
                    {
                        Tpl = d.Tpl,
                        RelativeProbability = (d.RelativeProbability ?? 0f) * 5.0f
                    })
                .ToArray();
            return sl;
        });
        withHome.ContainerLootFeature.Register("woods", woods5x, "woods");
        typeof(LocationTable).GetProperty(nameof(LocationTable.Woods))!.SetValue(withHome.Environment.LocationTable, woods5x);
        try
        {
            var lazy5xMetrics = ContainerLootSimulator.ComputeAnalyticalMetrics(
                withHome,
                "woods",
                "Jacket",
                BalanceConstants.StandardJacketTemplateId);
            Assert.Equal(1, upstreamTransformerRuns);
            Assert.Equal(15.0, lazy5xMetrics.ExpectedKeysPer100Containers, precision: 3);
        }
        finally
        {
            typeof(LocationTable).GetProperty(nameof(LocationTable.Woods))!.SetValue(withHome.Environment.LocationTable, origWoods);
        }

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
        StaticLootDetails calibratedScaled = withHome.ContainerLootFeature.BuildCalibratedContainerView(
            "woods",
            BalanceConstants.StandardJacketTemplateId,
            ContainerFamily.Jacket,
            scaledDetails,
            FrozenSet<MongoId>.Empty,
            snapWoods,
            withHome.ConfigProvider.Settings);

        double totalW = calibratedScaled.ItemDistribution!.Sum(d => (double)(d.RelativeProbability ?? 0f));
        double keyW = calibratedScaled.ItemDistribution!.Where(d => withHome.KeyCatalog.ById.ContainsKey(d.Tpl)).Sum(d => (double)(d.RelativeProbability ?? 0f));
        Assert.Equal(15.0, 100.0 * (keyW / totalW), precision: 2);
    }

    [Fact]
    public async Task SafeBankExclusion_ColoredKeycardGating_CustomsUnknownKeyFloor_AndGlobalCap1Guard_ShouldHold()
    {
        var snapshot = SptDatabaseLoader.LoadGoldenFixture();
        var balanced = await ContainerLootSimulator.ExecuteModInMemoryAsync(snapshot, "Balanced");
        var hardcore = await ContainerLootSimulator.ExecuteModInMemoryAsync(snapshot, "Hardcore");
        var casual = await ContainerLootSimulator.ExecuteModInMemoryAsync(snapshot, "Casual");

        // 1. Cash-only SafeBank (64d11702dd0cd96ab82c3280) on Streets stays 100% cash-only (0 keys injected)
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

        // Hardcore also strictly gates Apex Keycards to 0 across all non-Safe families while allowing them in Safes
        var hcBigmapLoot = hardcore.Environment.LocationTable.Bigmap!.StaticLoot!.Value!;
        foreach (MongoId nonSafeId in new[]
                 {
                     BalanceConstants.StandardJacketTemplateId,
                     BalanceConstants.StandardDuffleBagTemplateId,
                     BalanceConstants.StandardDeadScavTemplateId,
                     BalanceConstants.FilingCabinetDrawerTemplateId
                 })
        {
            Assert.DoesNotContain(hcBigmapLoot[nonSafeId].ItemDistribution!, d => apexKeycardIds.Contains(d.Tpl));
        }

        Assert.Contains(
            hcBigmapLoot[BalanceConstants.StandardSafeTemplateId].ItemDistribution!,
            d => apexKeycardIds.Contains(d.Tpl) && (d.RelativeProbability ?? 0f) > 0f);

        // All 9 target container templates across 5 families exist in the 13-map fixture and receive calibrated keys
        Assert.Equal(9, BalanceConstants.TargetContainersByTemplateId.Count);
        foreach (var (cid, family) in BalanceConstants.TargetContainersByTemplateId)
        {
            bool foundOnAnyMap = false;
            foreach (var (folder, _) in ContainerLootSimulator.PlayableMaps)
            {
                var metrics = ContainerLootSimulator.ComputeAnalyticalMetrics(balanced, folder, family.ToString(), cid);
                if (!metrics.ExistsOnMap)
                {
                    continue;
                }

                foundOnAnyMap = true;
                Assert.True(metrics.ExpectedKeysPer100Containers > 0.0, $"Expected calibrated keys on {folder} for {family} ({cid}).");
                if (family == ContainerFamily.Safe)
                {
                    Assert.Equal(0.0, metrics.ExpectedCommonPer100);
                }
            }

            Assert.True(foundOnAnyMap, $"Target container template {cid} ({family}) was not found on any playable map.");
        }

        // 3. Customs Dead Scav native Unknown key (593962ca86f774068014d9af) >= 5.19% share floor while unowned, released once owned.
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

        // 4. Global cap=1 world-key guard (Relaxation, Skybridge, Labs residential) across ALL maps + dynamic LootMaxSpawnLimits unlock
        var cappedKeys = balanced.Environment.LocationConfig.LootMaxSpawnLimits.Values
            .SelectMany(static m => m)
            .Where(kv => kv.Value == BalanceConstants.SingleCopyWorldSpawnCap && balanced.KeyCatalog.ById.ContainsKey(kv.Key))
            .Select(static kv => kv.Key)
            .ToHashSet();
        Assert.True(cappedKeys.Count >= 3);

        var woodsJacketPool = balanced.Environment.LocationTable.Woods!.StaticLoot!.Value![BalanceConstants.StandardJacketTemplateId].ItemDistribution!;
        Assert.DoesNotContain(woodsJacketPool, d => cappedKeys.Contains(d.Tpl));

        // Simulate raising LocationConfig.LootMaxSpawnLimits from 1 to 5 dynamically -> unlocks immediately.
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

        // Boot with cacheLooseLoot: true so the EXACT same Spawnpoint object instances pass through 5 consecutive raids.
        var snapshot = SptDatabaseLoader.LoadGoldenFixture();
        var vanillaEnv = snapshot.CreateFreshEnvironment(cacheLooseLoot: false);
        var ctx = await ContainerLootSimulator.ExecuteModInMemoryAsync(snapshot, "Balanced", cacheLooseLoot: true);

        var vanillaCustomsLoose = vanillaEnv.LocationTable.Bigmap!.LooseLoot!.Value!.Spawnpoints!.ToArray();
        var raid1Shoreline = ctx.Environment.LocationTable.Shoreline!.LooseLoot!.Value!.Spawnpoints!
            .Select(sp => (sp.Probability, RelSum: sp.ItemDistribution!.Sum(d => d.RelativeProbability ?? 0.0)))
            .ToArray();

        // Evaluate 4 more raids on the SAME cached Spawnpoint instances -> 0 compounding drift.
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

    [SptDataFact]
    public async Task LiveSptData_WholeRaidLocationLootGenerator_ShouldMatchParityWhenEnvVarProvided()
    {
        string sptDataPath = Environment.GetEnvironmentVariable("SPT_DATA_PATH")!;
        Assert.False(string.IsNullOrWhiteSpace(sptDataPath));
        Assert.True(Directory.Exists(sptDataPath));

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
        Assert.Equal(0, customsStats.Guardrails.CappedWorldKeyContainerDrops);
        Assert.Equal(0, customsStats.Guardrails.SafeCommonRandomKeys);
        Assert.True(customsStats.Guardrails.HomeMapContainerRandomKeys > 0);
        Assert.True(customsStats.Guardrails.HomeMapContainerRandomSharePercent > 0.0);
        Assert.Equal(customsStats.TotalKeys, customsStats.TotalRarity.Total);
        Assert.Equal(customsStats.TotalRarity, customsStats.ContainerRarity.Add(customsStats.Loose.AllRarity));
        Assert.Equal(customsStats.ContainerRarity, customsStats.ContainerRandomRarity.Add(customsStats.ContainerForcedRarity).Add(customsStats.NestedContainerRarity));
        Assert.Equal(customsStats.Loose.AllRarity, customsStats.Loose.GuarRarity.Add(customsStats.Loose.RolledRarity));
        Assert.Equal(customsStats.TotalKeys, customsStats.SpawnedKeys.Sum(static k => k.TotalCopies));
        Assert.Equal(customsStats.ContainerCopies, customsStats.SpawnedKeys.Sum(static k => k.ContainerCopies));
        Assert.Equal(customsStats.LooseCopies, customsStats.SpawnedKeys.Sum(static k => k.LooseCopies));
        Assert.Equal(
            customsStats.ContainerStats[BalanceConstants.StandardJacketTemplateId].RandomKeysPer100SpawnedContainers,
            customsStats.FamilyStats["Jacket"].RandomPer100,
            precision: 9);
        Assert.InRange(
            customsStats.ContainerStats[BalanceConstants.StandardJacketTemplateId].RandomKeysPer100SpawnedContainers,
            12.5,
            23.5);
        Assert.True(customsStats.AvgLooseCatalogKeysPerRaid > 0.5);

        var streetsStats = harness.SimulateWholeRaids("tarkovstreets", raidCount: 15, tracked);
        Assert.Equal(0, streetsStats.CappedWorldKeyContainerDrops);
        Assert.Equal(0, streetsStats.Guardrails.ExcludedSafeBankKeys);
        Assert.Equal(0, streetsStats.Guardrails.SafeCommonRandomKeys);
        Assert.Equal(0, streetsStats.FamilyStats["Safe"].RandomRarity.Common);
        Assert.Equal(0, streetsStats.ContainerStats[BalanceConstants.ExcludedCashOnlyTellerSafeBankId].RandomKeysSpawned);
        Assert.InRange(
            streetsStats.ContainerStats[BalanceConstants.FilingCabinetDrawerTemplateId].RandomKeysPer100SpawnedContainers,
            3.5,
            8.0);
        Assert.DoesNotContain(harness.GeneratorLogEntries, static e => e.Level == "Error");
        Assert.DoesNotContain(
            harness.GeneratorLogEntries,
            static e => e.Message.Contains("composed key", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ContainerLootFeature_CachedStaticLootDetails_ShouldRemainIdempotentAcrossChangingSnapshotsAndCustomCounts()
    {
        var snapshot = SptDatabaseLoader.LoadGoldenFixture();
        var unknownKeyId = new MongoId("593962ca86f774068014d9af");

        // 1. Cached StaticLootDetails across Raid 1 (unowned) -> Raid 2 (owned) -> Raid 3 (unowned) preserves 5.193% Unknown key floor
        bool ownsUnknown = false;
        Func<string, RaidSnapshot> unkSnapshotFactory = mapId => new RaidSnapshot(
            mapId,
            5,
            [new PlayerRaidState(5, FrozenSet<MongoId>.Empty, ownsUnknown ? FrozenSet.Create(unknownKeyId) : FrozenSet<MongoId>.Empty)]);

        var cachedUnkCtx = await ContainerLootSimulator.ExecuteModInMemoryAsync(
            snapshot,
            "Balanced",
            snapshotFactory: unkSnapshotFactory,
            cacheStaticLoot: true);
        var uncachedUnkCtx = await ContainerLootSimulator.ExecuteModInMemoryAsync(
            snapshot,
            "Balanced",
            snapshotFactory: unkSnapshotFactory,
            cacheStaticLoot: false);

        ownsUnknown = false;
        StaticLootDetails raid1CachedDs = cachedUnkCtx.Environment.LocationTable.Bigmap!.StaticLoot!.Value![BalanceConstants.StandardDeadScavTemplateId];
        StaticLootDetails raid1FreshDs = uncachedUnkCtx.Environment.LocationTable.Bigmap!.StaticLoot!.Value![BalanceConstants.StandardDeadScavTemplateId];
        double ShareOf(StaticLootDetails d, MongoId tpl) =>
            d.ItemDistribution!.Where(x => x.Tpl == tpl).Sum(x => (double)(x.RelativeProbability ?? 0f))
            / d.ItemDistribution!.Sum(x => (double)(x.RelativeProbability ?? 0f));

        double raid1Share = ShareOf(raid1CachedDs, unknownKeyId);
        Assert.True(raid1Share >= 0.0519, $"Raid 1 unowned Unknown key share should be >= 5.19%, got {raid1Share:P3}");
        Assert.Equal(ShareOf(raid1FreshDs, unknownKeyId), raid1Share, precision: 9);

        ownsUnknown = true;
        StaticLootDetails raid2CachedDs = cachedUnkCtx.Environment.LocationTable.Bigmap!.StaticLoot!.Value![BalanceConstants.StandardDeadScavTemplateId];
        StaticLootDetails raid2FreshDs = uncachedUnkCtx.Environment.LocationTable.Bigmap!.StaticLoot!.Value![BalanceConstants.StandardDeadScavTemplateId];
        Assert.NotSame(raid1CachedDs, raid2CachedDs);
        Assert.Equal(raid1Share, ShareOf(raid1CachedDs, unknownKeyId), precision: 9);
        double raid2Share = ShareOf(raid2CachedDs, unknownKeyId);
        Assert.True(raid2Share < 0.003, $"Raid 2 owned Unknown key floor should release, got {raid2Share:P3}");
        Assert.Equal(ShareOf(raid2FreshDs, unknownKeyId), raid2Share, precision: 9);

        ownsUnknown = false;
        StaticLootDetails raid3CachedDs = cachedUnkCtx.Environment.LocationTable.Bigmap!.StaticLoot!.Value![BalanceConstants.StandardDeadScavTemplateId];
        StaticLootDetails raid3FreshDs = uncachedUnkCtx.Environment.LocationTable.Bigmap!.StaticLoot!.Value![BalanceConstants.StandardDeadScavTemplateId];
        Assert.NotSame(raid1CachedDs, raid3CachedDs);
        Assert.NotSame(raid2CachedDs, raid3CachedDs);
        Assert.Equal(raid2Share, ShareOf(raid2CachedDs, unknownKeyId), precision: 9);
        double raid3Share = ShareOf(raid3CachedDs, unknownKeyId);
        Assert.True(raid3Share >= 0.0519, $"Raid 3 unowned Unknown key share floor must recover on cached StaticLootDetails, got {raid3Share:P3}");
        Assert.Equal(ShareOf(raid3FreshDs, unknownKeyId), raid3Share, precision: 9);

        // 2. Cached StaticLootDetails with custom DuffleBagsItemCounts (HasUserCustomItemCountOverride == true) across L1 -> L42 -> L1
        int level = 1;
        Action<KeysInLootConfig> customDuffleCfg = cfg =>
        {
            cfg.Custom = new CustomPresetConfig
            {
                OverrideLootDistribution = true,
                DuffleBagsItemCounts =
                [
                    new ItemCountWeight(6, 100f)
                ]
            };
        };
        Func<string, RaidSnapshot> levelSnapshotFactory = mapId => new RaidSnapshot(
            mapId,
            level,
            [new PlayerRaidState(level, FrozenSet<MongoId>.Empty, FrozenSet<MongoId>.Empty)]);

        var cachedCustomCtx = await ContainerLootSimulator.ExecuteModInMemoryAsync(
            snapshot,
            "Custom",
            customDuffleCfg,
            levelSnapshotFactory,
            cacheStaticLoot: true);
        var uncachedCustomCtx = await ContainerLootSimulator.ExecuteModInMemoryAsync(
            snapshot,
            "Custom",
            customDuffleCfg,
            levelSnapshotFactory,
            cacheStaticLoot: false);

        level = 1;
        var cachedDuffleL1Raid1 = ContainerLootSimulator.ComputeAnalyticalMetrics(cachedCustomCtx, "bigmap", "Duffle", BalanceConstants.StandardDuffleBagTemplateId);
        var freshDuffleL1Raid1 = ContainerLootSimulator.ComputeAnalyticalMetrics(uncachedCustomCtx, "bigmap", "Duffle", BalanceConstants.StandardDuffleBagTemplateId);
        Assert.Equal(freshDuffleL1Raid1.ExpectedKeysPer100Containers, cachedDuffleL1Raid1.ExpectedKeysPer100Containers, precision: 6);
        Assert.Equal(freshDuffleL1Raid1.ExpectedApexPer100, cachedDuffleL1Raid1.ExpectedApexPer100, precision: 6);

        level = 42;
        var cachedDuffleL42Raid2 = ContainerLootSimulator.ComputeAnalyticalMetrics(cachedCustomCtx, "bigmap", "Duffle", BalanceConstants.StandardDuffleBagTemplateId);
        var freshDuffleL42Raid2 = ContainerLootSimulator.ComputeAnalyticalMetrics(uncachedCustomCtx, "bigmap", "Duffle", BalanceConstants.StandardDuffleBagTemplateId);
        Assert.True(cachedDuffleL42Raid2.ExpectedApexPer100 > cachedDuffleL1Raid1.ExpectedApexPer100);
        Assert.Equal(freshDuffleL42Raid2.ExpectedKeysPer100Containers, cachedDuffleL42Raid2.ExpectedKeysPer100Containers, precision: 6);
        Assert.Equal(freshDuffleL42Raid2.ExpectedApexPer100, cachedDuffleL42Raid2.ExpectedApexPer100, precision: 6);

        level = 1;
        var cachedDuffleL1Raid3 = ContainerLootSimulator.ComputeAnalyticalMetrics(cachedCustomCtx, "bigmap", "Duffle", BalanceConstants.StandardDuffleBagTemplateId);
        Assert.Equal(freshDuffleL1Raid1.ExpectedKeysPer100Containers, cachedDuffleL1Raid3.ExpectedKeysPer100Containers, precision: 6);
        Assert.Equal(freshDuffleL1Raid1.ExpectedApexPer100, cachedDuffleL1Raid3.ExpectedApexPer100, precision: 6);
    }

    [Fact]
    public async Task ContainerLootFeature_CoupledTwoKeyNativeQuestFloors_ContainerMultipliers_CustomTargets_And38ItemSeasonalParity()
    {
        var snapshot = SptDatabaseLoader.LoadGoldenFixture();
        var ctx = await ContainerLootSimulator.ExecuteModInMemoryAsync(snapshot, "Balanced");

        // 1. Coupled 2-key native quest floor: 2 quest keys with 6.0% and 4.0% vanilla shares in a <= 2-key pool
        var questKeys = ctx.KeyCatalog.Keys.Where(static k => k.QuestIds.Count > 0 && k.Rarity == KeyRarity.Common).Take(2).ToArray();
        Assert.Equal(2, questKeys.Length);
        MongoId q1 = questKeys[0].Id;
        MongoId q2 = questKeys[1].Id;
        MongoId nonKeyTpl = BalanceConstants.RoubleTemplateId;

        var coupledDetails = new StaticLootDetails
        {
            ItemCountDistribution = [new ItemCountDistribution { Count = 1, RelativeProbability = 100f }],
            ItemDistribution =
            [
                new ItemDistribution { Tpl = nonKeyTpl, RelativeProbability = 900f },
                new ItemDistribution { Tpl = q1, RelativeProbability = 60f }, // 6.0% vanilla share
                new ItemDistribution { Tpl = q2, RelativeProbability = 40f }  // 4.0% vanilla share
            ]
        };

        var unownedSnap = new RaidSnapshot("woods", 10, [new PlayerRaidState(10, FrozenSet<MongoId>.Empty, FrozenSet<MongoId>.Empty)]);
        StaticLootDetails coupledUnownedView = ctx.ContainerLootFeature.BuildCalibratedContainerView(
            "woods",
            BalanceConstants.StandardDeadScavTemplateId,
            ContainerFamily.DeadScav,
            coupledDetails,
            FrozenSet<MongoId>.Empty,
            unownedSnap,
            ctx.ConfigProvider.Settings);

        double totalCoupled = coupledUnownedView.ItemDistribution!.Sum(static d => (double)(d.RelativeProbability ?? 0f));
        double q1Share = coupledUnownedView.ItemDistribution!.First(d => d.Tpl == q1).RelativeProbability!.Value / totalCoupled;
        double q2Share = coupledUnownedView.ItemDistribution!.First(d => d.Tpl == q2).RelativeProbability!.Value / totalCoupled;
        Assert.True(q1Share >= 0.06 - 1e-6, $"Expected coupled quest key #1 share >= 6.0%, got {q1Share:P4}");
        Assert.True(q2Share >= 0.04 - 1e-6, $"Expected coupled quest key #2 share >= 4.0%, got {q2Share:P4}");

        // When key #1 is owned by all players and key #2 remains unowned on the SAME cached StaticLootDetails,
        // key #1's floor releases while key #2 preserves its >= 4.0% floor.
        var q1OwnedSnap = new RaidSnapshot("woods", 10, [new PlayerRaidState(10, FrozenSet<MongoId>.Empty, FrozenSet.Create(q1))]);
        StaticLootDetails coupledPartialView = ctx.ContainerLootFeature.BuildCalibratedContainerView(
            "woods",
            BalanceConstants.StandardDeadScavTemplateId,
            ContainerFamily.DeadScav,
            coupledDetails,
            FrozenSet<MongoId>.Empty,
            q1OwnedSnap,
            ctx.ConfigProvider.Settings);

        double totalPartialOwned = coupledPartialView.ItemDistribution!.Sum(static d => (double)(d.RelativeProbability ?? 0f));
        double q1OwnedShare = coupledPartialView.ItemDistribution!.First(d => d.Tpl == q1).RelativeProbability!.Value / totalPartialOwned;
        double q2StillUnownedShare = coupledPartialView.ItemDistribution!.First(d => d.Tpl == q2).RelativeProbability!.Value / totalPartialOwned;
        Assert.True(q1OwnedShare < 0.01, $"Expected owned quest key #1 floor to release, got {q1OwnedShare:P4}");
        Assert.True(q2StillUnownedShare >= 0.04 - 1e-6, $"Expected unowned quest key #2 share >= 4.0%, got {q2StillUnownedShare:P4}");

        // Active-set mixed bound: when key #1 is actively quest-boosted above its coupled floor while key #2 is unowned without active quest,
        // key #2 must still satisfy its >= 4.0% share floor against the enlarged denominator.
        MongoId q1QuestId = questKeys[0].QuestIds.First();
        var q1BoostedSnap = new RaidSnapshot("woods", 10, [new PlayerRaidState(10, FrozenSet.Create(q1QuestId), FrozenSet<MongoId>.Empty)]);
        var highTargetCfg = ConfigLoader.Resolve(new KeysInLootConfig
        {
            Preset = "Casual",
            QuestKeyBoostMultiplier = 15.0,
            SpawnWeightMultiplier = 4.0
        });
        StaticLootDetails coupledBoostedView = ctx.ContainerLootFeature.BuildCalibratedContainerView(
            "woods",
            BalanceConstants.StandardDeadScavTemplateId,
            ContainerFamily.DeadScav,
            coupledDetails,
            FrozenSet<MongoId>.Empty,
            q1BoostedSnap,
            highTargetCfg);

        double totalBoosted = coupledBoostedView.ItemDistribution!.Sum(static d => (double)(d.RelativeProbability ?? 0f));
        double q1BoostedShare = coupledBoostedView.ItemDistribution!.First(d => d.Tpl == q1).RelativeProbability!.Value / totalBoosted;
        double q2ProtectedShare = coupledBoostedView.ItemDistribution!.First(d => d.Tpl == q2).RelativeProbability!.Value / totalBoosted;
        Assert.True(q1BoostedShare >= 0.06 - 1e-6);
        Assert.True(q2ProtectedShare >= 0.04 - 1e-6, $"Expected key #2 share >= 4.0% even when key #1 exceeds coupled floor, got {q2ProtectedShare:P4}");

        // 2. containerMultipliers & customContainerTargets (E_vanilla[N] calibration without grid resizing or containerMultipliers interference)
        MongoId customTellerId = BalanceConstants.ExcludedCashOnlyTellerSafeBankId;
        var multAndCustomCtx = await ContainerLootSimulator.ExecuteModInMemoryAsync(
            snapshot,
            "Custom",
            cfg =>
            {
                cfg.ContainerMultipliers = new Dictionary<string, double>
                {
                    ["jacket"] = 2.0,
                    ["safe"] = 0.0
                };
                cfg.Custom = new CustomPresetConfig
                {
                    OverrideLootDistribution = true,
                    MinCellsH = 3,
                    MinCellsV = 3,
                    CustomContainerTargets = new Dictionary<string, double>
                    {
                        [customTellerId.ToString()] = 8.0
                    }
                };
            });

        var doubledWoodsJacket = ContainerLootSimulator.ComputeAnalyticalMetrics(multAndCustomCtx, "woods", "Jacket", BalanceConstants.StandardJacketTemplateId);
        var zeroedWoodsSafe = ContainerLootSimulator.ComputeAnalyticalMetrics(multAndCustomCtx, "woods", "Safe", BalanceConstants.StandardSafeTemplateId);
        var customStreetsTarget = ContainerLootSimulator.ComputeAnalyticalMetrics(multAndCustomCtx, "tarkovstreets", "CustomTeller", customTellerId);
        Assert.Equal(30.0, doubledWoodsJacket.ExpectedKeysPer100Containers, precision: 3);
        Assert.Equal(0.0, zeroedWoodsSafe.ExpectedKeysPer100Containers, precision: 6);
        Assert.Equal(8.0, customStreetsTarget.ExpectedKeysPer100Containers, precision: 2);

        // 3. 38-item SeasonalEventService parity: huge inactive seasonal ornament weight in pool is excluded from wNonKey
        var seasonalSvc = ContainerLootSimulator.CreateTestSeasonalEventService();
        HashSet<MongoId> inactiveSeasonal = seasonalSvc.GetInactiveSeasonalEventItems();
        Assert.Equal(38, inactiveSeasonal.Count);
        MongoId ornamentId = inactiveSeasonal.First();

        var seasonalCtx = await ContainerLootSimulator.ExecuteModInMemoryAsync(snapshot, "Balanced");
        Location seasonalWoods = seasonalCtx.Environment.LocationTable.Woods!;
        var envWithOrnament = snapshot.CreateFreshEnvironment();
        Location rawWoods = envWithOrnament.LocationTable.Woods!;
        rawWoods.StaticLoot!.AddTransformer(sl =>
        {
            StaticLootDetails j = sl![BalanceConstants.StandardJacketTemplateId];
            j.ItemDistribution =
            [
                .. j.ItemDistribution!,
                new ItemDistribution { Tpl = ornamentId, RelativeProbability = 50_000f }
            ];
            return sl;
        });
        seasonalCtx.ContainerLootFeature.Register("woods", rawWoods, "woods");
        var woodsProp = typeof(LocationTable).GetProperty(nameof(LocationTable.Woods))!;
        woodsProp.SetValue(seasonalCtx.Environment.LocationTable, rawWoods);
        try
        {
            var seasonalJacketMetrics = ContainerLootSimulator.ComputeAnalyticalMetrics(
                seasonalCtx,
                "woods",
                "Jacket",
                BalanceConstants.StandardJacketTemplateId);
            Assert.Equal(15.0, seasonalJacketMetrics.ExpectedKeysPer100Containers, precision: 3);
        }
        finally
        {
            woodsProp.SetValue(seasonalCtx.Environment.LocationTable, seasonalWoods);
        }
    }

    [Fact]
    public async Task LooseLootFeature_CachedLooseLoot_ShouldOmitZeroProbPureKeySpots_RestoreAcrossSnapshots_AndPreserveIsAlwaysSpawn()
    {
        var snapshot = SptDatabaseLoader.LoadGoldenFixture();
        int partyLevel = 22;
        bool ownAllKeys = true;
        FrozenSet<MongoId> allKeyIds = FrozenSet<MongoId>.Empty;

        Action<KeysInLootConfig> zeroOwnedCfg = cfg =>
        {
            cfg.EnableOwnedKeyDampening = true;
            cfg.OwnedKeyMultiplier = 0.0;
            cfg.ExemptJackpotKeysFromDampening = false;
        };

        Func<string, RaidSnapshot> dynamicSnapshot = mapId => new RaidSnapshot(
            mapId,
            partyLevel,
            [new PlayerRaidState(partyLevel, FrozenSet<MongoId>.Empty, ownAllKeys ? allKeyIds : FrozenSet<MongoId>.Empty)]);

        var cachedCtx = await ContainerLootSimulator.ExecuteModInMemoryAsync(
            snapshot,
            "Balanced",
            zeroOwnedCfg,
            dynamicSnapshot,
            cacheLooseLoot: true);
        allKeyIds = cachedCtx.KeyCatalog.Keys.Select(static k => k.Id).ToFrozenSet();

        // Inject a synthetic IsAlwaysSpawn == true Pure Key spot with Probability = 0.25 (< 1.0) into a cached LooseLoot instance
        KeyDescriptor sampleKey = cachedCtx.KeyCatalog.Keys[0];
        var alwaysSpawnLowProbSpot = new Spawnpoint
        {
            LocationId = "synthetic_always_spawn_pure_key",
            Probability = 0.25,
            Template = new SpawnpointTemplate
            {
                Id = "synthetic_always_tpl",
                IsAlwaysSpawn = true,
                Items =
                [
                    new SptLootItem
                    {
                        Id = new MongoId("670000000000000000000001"),
                        Template = sampleKey.Id,
                        ComposedKey = "ck_always_key"
                    }
                ]
            },
            ItemDistribution =
            [
                new LooseLootItemDistribution
                {
                    ComposedKey = new ComposedKey { Key = "ck_always_key" },
                    RelativeProbability = 5.0
                }
            ]
        };

        var vanillaEnv = snapshot.CreateFreshEnvironment(cacheLooseLoot: false);
        var baseShorelineLoose = vanillaEnv.LocationTable.Shoreline!.LooseLoot!.Value!;
        var combinedSpawnpoints = baseShorelineLoose.Spawnpoints!.Concat([alwaysSpawnLowProbSpot]).ToList();
        var cachedLooseInstance = new LooseLoot { Spawnpoints = combinedSpawnpoints };

        bool IsPureDampenableCatalogKeySpot(Spawnpoint sp)
        {
            if (sp.Template?.Items == null || sp.ItemDistribution == null)
            {
                return false;
            }

            var rootByCk = sp.Template.Items
                .Where(static it => string.IsNullOrEmpty(it.ParentId))
                .ToDictionary(static it => !string.IsNullOrEmpty(it.ComposedKey) ? it.ComposedKey : it.Id.ToString(), static it => it.Template);
            bool anyKey = false;
            foreach (var d in sp.ItemDistribution)
            {
                if (!string.IsNullOrEmpty(d.ComposedKey?.Key) && rootByCk.TryGetValue(d.ComposedKey.Key, out var tpl))
                {
                    if (!cachedCtx.KeyCatalog.ById.TryGetValue(tpl, out KeyDescriptor? kd) || kd.MaxUses == 1)
                    {
                        return false;
                    }

                    anyKey = true;
                }
            }

            return anyKey;
        }

        int totalPureNonGuaranteedBaseline = combinedSpawnpoints.Count(sp =>
            IsPureDampenableCatalogKeySpot(sp) && sp.Template!.IsAlwaysSpawn != true && (sp.Probability ?? 0.0) < 1.0);
        Assert.True(totalPureNonGuaranteedBaseline > 5);

        // Raid 1: All 217 keys owned -> non-guaranteed Pure Key spots with post-rule Probability <= 0.0 are omitted,
        // single-use (MaxUses == 1) spots stay positive, and IsAlwaysSpawn == true (Probability = 0.25) is preserved with restored RelativeProbability == 5.0.
        ownAllKeys = true;
        partyLevel = 22;
        LooseLoot raid1View = cachedCtx.LooseLootFeature.BuildTransformedLooseLoot(
            cachedLooseInstance,
            dynamicSnapshot("shoreline"),
            cachedCtx.ConfigProvider.Settings);

        Spawnpoint[] raid1Retained = raid1View.Spawnpoints!.ToArray();
        Assert.Equal(combinedSpawnpoints.Count, cachedLooseInstance.Spawnpoints!.Count()); // cached source never mutated in-place
        Assert.True(raid1Retained.Length < combinedSpawnpoints.Count);
        Assert.Equal(combinedSpawnpoints.Count - totalPureNonGuaranteedBaseline, raid1Retained.Length);
        Assert.DoesNotContain(raid1Retained, static sp => sp.Template?.IsAlwaysSpawn != true && (sp.Probability ?? 0.0) <= 0.0);
        Spawnpoint raid1AlwaysSpot = Assert.Single(raid1Retained, sp => sp.LocationId == alwaysSpawnLowProbSpot.LocationId);
        Assert.Equal(0.25, raid1AlwaysSpot.Probability!.Value, precision: 9);
        Assert.Equal(5.0, raid1AlwaysSpot.ItemDistribution!.Single().RelativeProbability!.Value, precision: 9);

        // Defense-in-depth: omitted Pure Key spawnpoint instances in cachedLooseInstance remain completely unmutated (> 0)
        Spawnpoint omittedPureSpot = combinedSpawnpoints.First(sp =>
            IsPureDampenableCatalogKeySpot(sp) && sp.Template!.IsAlwaysSpawn != true && (sp.Probability ?? 0.0) < 1.0);
        Assert.DoesNotContain(raid1Retained, sp => sp.LocationId == omittedPureSpot.LocationId);
        Assert.True(omittedPureSpot.ItemDistribution!.Sum(static d => d.RelativeProbability ?? 0.0) > 0.0);

        // Raid 2: Unowned keys at Level 1 on the SAME cached LooseLoot instance -> all omitted Pure Key spots return.
        ownAllKeys = false;
        partyLevel = 1;
        LooseLoot raid2View = cachedCtx.LooseLootFeature.BuildTransformedLooseLoot(
            cachedLooseInstance,
            dynamicSnapshot("shoreline"),
            cachedCtx.ConfigProvider.Settings);
        Spawnpoint[] raid2Retained = raid2View.Spawnpoints!.ToArray();
        Assert.Equal(combinedSpawnpoints.Count, raid2Retained.Length);

        var freshL1Ctx = await ContainerLootSimulator.ExecuteModInMemoryAsync(
            snapshot,
            "Balanced",
            zeroOwnedCfg,
            dynamicSnapshot,
            cacheLooseLoot: false);
        Spawnpoint[] freshL1Shoreline = freshL1Ctx.Environment.LocationTable.Shoreline!.LooseLoot!.Value!.Spawnpoints!.ToArray();
        for (int i = 0; i < freshL1Shoreline.Length; i++)
        {
            Assert.Equal(freshL1Shoreline[i].Probability!.Value, raid2Retained[i].Probability!.Value, precision: 9);
            Assert.Equal(
                freshL1Shoreline[i].ItemDistribution!.Sum(static d => d.RelativeProbability ?? 0.0),
                raid2Retained[i].ItemDistribution!.Sum(static d => d.RelativeProbability ?? 0.0),
                precision: 9);
        }

        // Raid 3: Unowned keys at Level 42 on the SAME cached LooseLoot instance -> matches fresh L42 environment.
        partyLevel = 42;
        LooseLoot raid3View = cachedCtx.LooseLootFeature.BuildTransformedLooseLoot(
            cachedLooseInstance,
            dynamicSnapshot("shoreline"),
            cachedCtx.ConfigProvider.Settings);
        Spawnpoint[] raid3Retained = raid3View.Spawnpoints!.ToArray();
        Spawnpoint[] freshL42Shoreline = freshL1Ctx.Environment.LocationTable.Shoreline!.LooseLoot!.Value!.Spawnpoints!.ToArray();
        for (int i = 0; i < freshL42Shoreline.Length; i++)
        {
            Assert.Equal(freshL42Shoreline[i].Probability!.Value, raid3Retained[i].Probability!.Value, precision: 9);
            Assert.Equal(
                freshL42Shoreline[i].ItemDistribution!.Sum(static d => d.RelativeProbability ?? 0.0),
                raid3Retained[i].ItemDistribution!.Sum(static d => d.RelativeProbability ?? 0.0),
                precision: 9);
        }
    }

    [SptDataFact]
    public async Task LiveSptData_OwnedKeyMultiplierZero_WholeRaidLocationLootGenerator_ShouldProduceZeroWarningsAndRestoreOnNextRaid()
    {
        string sptDataPath = Environment.GetEnvironmentVariable("SPT_DATA_PATH")!;
        Assert.False(string.IsNullOrWhiteSpace(sptDataPath));
        Assert.True(Directory.Exists(sptDataPath));

        bool ownAllKeys = true;
        FrozenSet<MongoId> allCatalogIds = FrozenSet<MongoId>.Empty;
        var harness = await RealSptRaidEngineHarness.CreateAsync(
            sptDataPath,
            "Balanced",
            cfg =>
            {
                cfg.EnableOwnedKeyDampening = true;
                cfg.OwnedKeyMultiplier = 0.0;
                cfg.ExemptJackpotKeysFromDampening = false;
            },
            mapId => new RaidSnapshot(
                mapId,
                35,
                [new PlayerRaidState(35, FrozenSet<MongoId>.Empty, ownAllKeys ? allCatalogIds : FrozenSet<MongoId>.Empty)]),
            cacheStaticLoot: true);

        allCatalogIds = harness.KeyCatalog.Keys.Select(static k => k.Id).ToFrozenSet();
        MongoId[] tracked = [BalanceConstants.StandardJacketTemplateId, BalanceConstants.StandardDeadScavTemplateId];

        // 1. High looseLootMultiplier maps (Factory 3.5x, Shoreline 3.7x, Ground Zero 2.8x, Customs) while all 217 keys are 0.0 ->
        //    strictly ZERO Warnings and ZERO Errors (zero DrawAndRemove "Unable to find item with composed key" NaN warnings)
        foreach (string map in new[] { "factory4_day", "shoreline", "sandbox", "bigmap" })
        {
            _ = harness.SimulateWholeRaids(map, raidCount: 5, tracked);
        }

        Assert.DoesNotContain(harness.GeneratorLogEntries, static e => e.Level is "Warning" or "Error");

        // 2. Flip RaidSnapshot to unowned keys on the SAME harness (with cached StaticLootDetails) -> loose & container keys recover cleanly.
        harness.ClearGeneratorLogs();
        ownAllKeys = false;
        var recoveredShoreline = harness.SimulateWholeRaids("shoreline", raidCount: 10, tracked);
        Assert.True(recoveredShoreline.AvgLooseCatalogKeysPerRaid > 0.5);
        var recoveredCustoms = harness.SimulateWholeRaids("bigmap", raidCount: 10, tracked);
        Assert.True(recoveredCustoms.ContainerStats[BalanceConstants.StandardDeadScavTemplateId].RandomKeysPer100SpawnedContainers > 5.0);
        Assert.DoesNotContain(harness.GeneratorLogEntries, static e => e.Level is "Warning" or "Error");
    }

    [Fact]
    public async Task ContainerAndLooseLoot_ConcurrentSharedCachedLazyLoad_ShouldNeverMutateBaselinesOrRaceAcrossThreads()
    {
        var snapshot = SptDatabaseLoader.LoadGoldenFixture();
        FrozenSet<MongoId> allKeys = FrozenSet<MongoId>.Empty;
        int callCounter = 0;

        var ctx = await ContainerLootSimulator.ExecuteModInMemoryAsync(
            snapshot,
            "Balanced",
            cfg =>
            {
                cfg.EnableOwnedKeyDampening = true;
                cfg.OwnedKeyMultiplier = 0.0;
                cfg.ExemptJackpotKeysFromDampening = false;
            },
            mapId =>
            {
                int n = Interlocked.Increment(ref callCounter);
                bool owned = (n & 1) == 0;
                int lvl = owned ? 42 : 1;
                return new RaidSnapshot(
                    mapId,
                    lvl,
                    [new PlayerRaidState(lvl, FrozenSet<MongoId>.Empty, owned ? allKeys : FrozenSet<MongoId>.Empty)]);
            },
            cacheLooseLoot: true,
            cacheStaticLoot: true);

        allKeys = ctx.KeyCatalog.Keys.Select(static k => k.Id).ToFrozenSet();

        Location shoreline = ctx.Environment.LocationTable.Shoreline!;
        // Capture pristine underlying cached objects via reflection on LazyLoad<T> would couple to SPT internals;
        // instead wrap explicit shared cached objects with fresh LazyLoad instances registered with our features.
        var pristineEnv = snapshot.CreateFreshEnvironment(cacheLooseLoot: false);
        Dictionary<MongoId, StaticLootDetails> sharedStaticDict = pristineEnv.LocationTable.Shoreline!.StaticLoot!.Value!;
        LooseLoot sharedLoose = pristineEnv.LocationTable.Shoreline!.LooseLoot!.Value!;

        StaticLootDetails origJacket = sharedStaticDict[BalanceConstants.StandardJacketTemplateId];
        ItemDistribution[] origJacketItems = origJacket.ItemDistribution!.ToArray();
        ItemCountDistribution[] origJacketCounts = origJacket.ItemCountDistribution!.ToArray();
        Spawnpoint[] origLooseSpawnpoints = sharedLoose.Spawnpoints!.ToArray();
        double?[] origLooseProbs = origLooseSpawnpoints.Select(static sp => sp.Probability).ToArray();
        double?[][] origLooseRelProbs = origLooseSpawnpoints
            .Select(static sp => (sp.ItemDistribution ?? []).Select(static d => d.RelativeProbability).ToArray())
            .ToArray();

        var sharedLoc = (Location)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(Location));
        typeof(Location).GetProperty("Base")!.SetValue(sharedLoc, shoreline.Base);
        typeof(Location).GetProperty("StaticLoot")!.SetValue(
            sharedLoc,
            new SPTarkov.Server.Core.Utils.Json.LazyLoad<Dictionary<MongoId, StaticLootDetails>>(() => sharedStaticDict, false));
        typeof(Location).GetProperty("LooseLoot")!.SetValue(
            sharedLoc,
            new SPTarkov.Server.Core.Utils.Json.LazyLoad<LooseLoot>(() => sharedLoose, false));

        ctx.ContainerLootFeature.Register("Shoreline", sharedLoc, "shoreline");
        ctx.LooseLootFeature.Register("Shoreline", sharedLoc, "shoreline");

        // Hammer both shared LazyLoad<T>.Value transformers concurrently across 16 tasks x 20 iterations
        Task[] workers = Enumerable.Range(0, 16).Select(_ => Task.Run(() =>
        {
            for (int iter = 0; iter < 20; iter++)
            {
                Dictionary<MongoId, StaticLootDetails> staticView = sharedLoc.StaticLoot!.Value!;
                Assert.False(ReferenceEquals(staticView, sharedStaticDict));
                StaticLootDetails jacketView = staticView[BalanceConstants.StandardJacketTemplateId];
                Assert.False(ReferenceEquals(jacketView, origJacket));
                Assert.NotEmpty(jacketView.ItemDistribution!);

                LooseLoot looseView = sharedLoc.LooseLoot!.Value!;
                Assert.False(ReferenceEquals(looseView, sharedLoose));
                Assert.Equal(sharedLoose.SpawnpointCount, looseView.SpawnpointCount);
                Assert.Equal(sharedLoose.SpawnpointsForced, looseView.SpawnpointsForced);
                Spawnpoint[] viewSp = looseView.Spawnpoints!.ToArray();
                Assert.DoesNotContain(viewSp, static sp => sp.Template?.IsAlwaysSpawn != true && (sp.Probability ?? 0.0) <= 0.0);
            }
        })).ToArray();

        await Task.WhenAll(workers);

        // Verify the shared cached StaticLoot & LooseLoot baselines were NEVER mutated in place
        Assert.Same(origJacket, sharedStaticDict[BalanceConstants.StandardJacketTemplateId]);
        Assert.Equal(origJacketItems.Length, origJacket.ItemDistribution!.Count());
        Assert.Equal(origJacketCounts.Length, origJacket.ItemCountDistribution!.Count());

        Spawnpoint[] postLooseSpawnpoints = sharedLoose.Spawnpoints!.ToArray();
        Assert.Equal(origLooseSpawnpoints.Length, postLooseSpawnpoints.Length);
        for (int i = 0; i < origLooseSpawnpoints.Length; i++)
        {
            Assert.Same(origLooseSpawnpoints[i], postLooseSpawnpoints[i]);
            Assert.Equal(origLooseProbs[i], postLooseSpawnpoints[i].Probability);
            double?[] currentRel = (postLooseSpawnpoints[i].ItemDistribution ?? []).Select(static d => d.RelativeProbability).ToArray();
            Assert.Equal(origLooseRelProbs[i], currentRel);
        }
    }

    [Fact]
    public async Task ContainerLootFeature_ZeroMultipliers_ShouldPreserveNativeQuestFloors_AndRestoreKeyOnlyContainers()
    {
        var snapshot = SptDatabaseLoader.LoadGoldenFixture();
        var unknownKeyId = new MongoId("593962ca86f774068014d9af");

        // 1. Zeroing containerMultipliers["deadScav"], mapMultipliers["customs"], or spawnWeightMultiplier must preserve
        //    Customs Dead Scav's Unknown key (~5.193% native quest floor) while unowned, injecting 0 other keys.
        (string Label, Action<KeysInLootConfig> Configure)[] zeroCases =
        [
            ("ZeroDeadScav", cfg => cfg.ContainerMultipliers = new Dictionary<string, double> { ["deadScav"] = 0.0 }),
            ("ZeroCustomsMap", cfg => cfg.MapMultipliers = new Dictionary<string, double> { ["customs"] = 0.0 }),
            ("ZeroGlobalSpawnMult", cfg => cfg.SpawnWeightMultiplier = 0.0),
        ];

        foreach (var (label, configure) in zeroCases)
        {
            bool ownsUnknownKey = false;
            var ctx = await ContainerLootSimulator.ExecuteModInMemoryAsync(
                snapshot,
                "Balanced",
                configure,
                mapId => new RaidSnapshot(
                    mapId,
                    10,
                    [new PlayerRaidState(10, FrozenSet<MongoId>.Empty, ownsUnknownKey ? FrozenSet.Create(unknownKeyId) : FrozenSet<MongoId>.Empty)]));

            // Unowned: Unknown key preserved at exact vanilla ~5.193% share, ZERO other catalog keys present
            StaticLootDetails unownedDeadScav = ctx.Environment.LocationTable.Bigmap!.StaticLoot!.Value![BalanceConstants.StandardDeadScavTemplateId];
            ItemDistribution[] unownedItems = unownedDeadScav.ItemDistribution!.ToArray();
            ItemDistribution[] unownedCatalogKeys = unownedItems.Where(d => ctx.KeyCatalog.ById.ContainsKey(d.Tpl)).ToArray();

            Assert.True(
                unownedCatalogKeys.Length == 1 && unownedCatalogKeys[0].Tpl == unknownKeyId,
                $"[{label}] Expected only Unknown key to remain in Customs Dead Scav, found {unownedCatalogKeys.Length} key(s).");

            double totalW = unownedItems.Sum(static d => (double)(d.RelativeProbability ?? 0f));
            double unknownShare = (unownedCatalogKeys[0].RelativeProbability ?? 0f) / totalW;
            Assert.True(unknownShare >= 0.050 && unknownShare <= 0.055, $"[{label}] Expected ~5.193% Unknown key share, got {unknownShare:P4}");

            // Owned: floor releases cleanly -> 0 catalog keys remain
            ownsUnknownKey = true;
            StaticLootDetails ownedDeadScav = ctx.Environment.LocationTable.Bigmap!.StaticLoot!.Value![BalanceConstants.StandardDeadScavTemplateId];
            Assert.DoesNotContain(ownedDeadScav.ItemDistribution!, d => ctx.KeyCatalog.ById.ContainsKey(d.Tpl));
        }

        // 2. Key-only container (wNonKey == 0) and zero-slot container (eCal == 0) must restore vanilla items rather than emptying.
        var baseCtx = await ContainerLootSimulator.ExecuteModInMemoryAsync(snapshot, "Balanced");
        var dorm314 = new MongoId("5780cf7f2459777de4559322");
        var keyOnlyDetails = new StaticLootDetails
        {
            ItemCountDistribution = [new ItemCountDistribution { Count = 1, RelativeProbability = 100f }],
            ItemDistribution = [new ItemDistribution { Tpl = dorm314, RelativeProbability = 10f }]
        };
        StaticLootDetails restoredKeyOnly = baseCtx.ContainerLootFeature.BuildCalibratedContainerView(
            "bigmap",
            BalanceConstants.StandardJacketTemplateId,
            ContainerFamily.Jacket,
            keyOnlyDetails,
            FrozenSet<MongoId>.Empty,
            RaidSnapshot.Empty("bigmap"),
            baseCtx.ConfigProvider.Settings);

        ItemDistribution onlyItem = Assert.Single(restoredKeyOnly.ItemDistribution!);
        Assert.Equal(dorm314, onlyItem.Tpl);
        Assert.Equal(10f, onlyItem.RelativeProbability);

        var zeroCountDetails = new StaticLootDetails
        {
            ItemCountDistribution = [new ItemCountDistribution { Count = 0, RelativeProbability = 100f }],
            ItemDistribution =
            [
                new ItemDistribution { Tpl = BalanceConstants.RoubleTemplateId, RelativeProbability = 90f },
                new ItemDistribution { Tpl = dorm314, RelativeProbability = 10f }
            ]
        };
        StaticLootDetails restoredZeroCount = baseCtx.ContainerLootFeature.BuildCalibratedContainerView(
            "bigmap",
            BalanceConstants.StandardJacketTemplateId,
            ContainerFamily.Jacket,
            zeroCountDetails,
            FrozenSet<MongoId>.Empty,
            RaidSnapshot.Empty("bigmap"),
            baseCtx.ConfigProvider.Settings);
        Assert.Equal(2, restoredZeroCount.ItemDistribution!.Count());
        Assert.Contains(restoredZeroCount.ItemDistribution!, d => d.Tpl == dorm314 && d.RelativeProbability == 10f);
    }

    [Fact]
    public async Task ContainerLootFeature_DynamicCapOneLimit_ShouldProtectUnlistedModdedKeysAndNativeQuestFloors()
    {
        var snapshot = SptDatabaseLoader.LoadGoldenFixture();
        var dorm314 = new MongoId("5780cf7f2459777de4559322");
        var unknownKeyId = new MongoId("593962ca86f774068014d9af");

        var ctx = await ContainerLootSimulator.ExecuteModInMemoryAsync(
            snapshot,
            "Balanced",
            snapshotFactory: mapId => new RaidSnapshot(mapId, 22, [new PlayerRaidState(22, FrozenSet<MongoId>.Empty, FrozenSet<MongoId>.Empty)]));

        // Neither dorm314 nor unknownKey is cap=1 in baseline LocationConfig.LootMaxSpawnLimits
        Assert.DoesNotContain(
            ctx.Environment.LocationConfig.LootMaxSpawnLimits.Values,
            m => m != null && m.TryGetValue(dorm314, out int lim) && lim == BalanceConstants.SingleCopyWorldSpawnCap);
        Assert.DoesNotContain(
            ctx.Environment.LocationConfig.LootMaxSpawnLimits.Values,
            m => m != null && m.TryGetValue(unknownKeyId, out int lim) && lim == BalanceConstants.SingleCopyWorldSpawnCap);

        // Dynamically mark both as cap=1 in live LocationConfig.LootMaxSpawnLimits
        ctx.Environment.LocationConfig.LootMaxSpawnLimits["woods"] = new Dictionary<MongoId, int> { [dorm314] = 1 };
        ctx.Environment.LocationConfig.LootMaxSpawnLimits["bigmap"] = new Dictionary<MongoId, int> { [unknownKeyId] = 1 };

        // 1. WeightPipeline excludes dorm314 dynamically from container pools
        StaticLootDetails woodsJacket = ctx.Environment.LocationTable.Woods!.StaticLoot!.Value![BalanceConstants.StandardJacketTemplateId];
        Assert.DoesNotContain(woodsJacket.ItemDistribution!, d => d.Tpl == dorm314);

        // 2. ApplyFocusedNativeQuestFloors ALSO respects dynamic cap=1 and excludes Unknown key from Customs Dead Scav
        StaticLootDetails customsDeadScav = ctx.Environment.LocationTable.Bigmap!.StaticLoot!.Value![BalanceConstants.StandardDeadScavTemplateId];
        Assert.DoesNotContain(customsDeadScav.ItemDistribution!, d => d.Tpl == unknownKeyId);

        // 3. Raising limits above 1 dynamically unlocks both keys immediately on the next raid evaluation
        ctx.Environment.LocationConfig.LootMaxSpawnLimits["woods"][dorm314] = 2;
        ctx.Environment.LocationConfig.LootMaxSpawnLimits["bigmap"][unknownKeyId] = 2;

        StaticLootDetails unlockedWoodsJacket = ctx.Environment.LocationTable.Woods!.StaticLoot!.Value![BalanceConstants.StandardJacketTemplateId];
        Assert.Contains(unlockedWoodsJacket.ItemDistribution!, d => d.Tpl == dorm314 && d.RelativeProbability > 0f);

        StaticLootDetails unlockedDeadScav = ctx.Environment.LocationTable.Bigmap!.StaticLoot!.Value![BalanceConstants.StandardDeadScavTemplateId];
        Assert.Contains(unlockedDeadScav.ItemDistribution!, d => d.Tpl == unknownKeyId && d.RelativeProbability > 0f);

        // 4. Setting ProtectCappedWorldKeySpawns = false unlocks cap=1 world keys even while LootMaxSpawnLimits == 1
        var unprotectedCtx = await ContainerLootSimulator.ExecuteModInMemoryAsync(
            snapshot,
            "Balanced",
            cfg => cfg.ProtectCappedWorldKeySpawns = false,
            snapshotFactory: mapId => new RaidSnapshot(mapId, 22, [new PlayerRaidState(22, FrozenSet<MongoId>.Empty, FrozenSet<MongoId>.Empty)]));
        var curatedCappedIds = unprotectedCtx.Environment.LocationConfig.LootMaxSpawnLimits.Values
            .SelectMany(static m => m)
            .Where(kv => kv.Value == BalanceConstants.SingleCopyWorldSpawnCap && unprotectedCtx.KeyCatalog.ById.ContainsKey(kv.Key))
            .Select(static kv => kv.Key)
            .ToHashSet();
        Assert.True(curatedCappedIds.Count >= 3);
        StaticLootDetails unprotectedWoodsJacket = unprotectedCtx.Environment.LocationTable.Woods!.StaticLoot!.Value![BalanceConstants.StandardJacketTemplateId];
        Assert.Contains(unprotectedWoodsJacket.ItemDistribution!, d => curatedCappedIds.Contains(d.Tpl) && d.RelativeProbability > 0f);
    }

    [Fact]
    public async Task LooseLootFeature_ShouldRespectDisabledToggle_ShrinkDampenedMixedKeys_AndHandleZeroMassMixedSpawns()
    {
        var snapshot = SptDatabaseLoader.LoadGoldenFixture();
        var dorm308Id = new MongoId("5780cf942459777df90dcb72"); // 40-use standard key (dampenable)
        var nonKeyId = new MongoId("57347ca924597744596b4e71"); // GPU

        var ctx = await ContainerLootSimulator.ExecuteModInMemoryAsync(
            snapshot,
            "Balanced",
            cfg =>
            {
                cfg.EnableOwnedKeyDampening = true;
                cfg.OwnedKeyMultiplier = 0.50;
                cfg.ExemptJackpotKeysFromDampening = false;
            });

        static Spawnpoint MakeMixedSpawnpoint(
            string locationId,
            double probability,
            bool isAlwaysSpawn,
            double nonKeyRelProb,
            MongoId keyTpl,
            double keyRelProb,
            MongoId nonKeyTpl)
        {
            return new Spawnpoint
            {
                LocationId = locationId,
                Probability = probability,
                Template = new SpawnpointTemplate
                {
                    Id = locationId,
                    IsAlwaysSpawn = isAlwaysSpawn,
                    Items =
                    [
                        new SptLootItem { Id = new MongoId("aaaa00000000000000000001"), Template = nonKeyTpl, ComposedKey = "ck_nonkey" },
                        new SptLootItem { Id = new MongoId("aaaa00000000000000000002"), Template = keyTpl, ComposedKey = "ck_key" },
                    ]
                },
                ItemDistribution =
                [
                    new LooseLootItemDistribution { ComposedKey = new ComposedKey { Key = "ck_nonkey" }, RelativeProbability = nonKeyRelProb },
                    new LooseLootItemDistribution { ComposedKey = new ComposedKey { Key = "ck_key" }, RelativeProbability = keyRelProb },
                ]
            };
        }

        var mixedNormal = MakeMixedSpawnpoint("mixed_shrink", 0.30, isAlwaysSpawn: false, nonKeyRelProb: 80.0, dorm308Id, keyRelProb: 20.0, nonKeyId);
        var mixedZeroNonGuaranteed = MakeMixedSpawnpoint("mixed_zero_drop", 0.30, isAlwaysSpawn: false, nonKeyRelProb: 0.0, dorm308Id, keyRelProb: 10.0, nonKeyId);
        var mixedZeroAlways = MakeMixedSpawnpoint("mixed_zero_always", 0.30, isAlwaysSpawn: true, nonKeyRelProb: 0.0, dorm308Id, keyRelProb: 10.0, nonKeyId);
        var syntheticLoose = new LooseLoot { Spawnpoints = [mixedNormal, mixedZeroNonGuaranteed, mixedZeroAlways] };

        var ownedSnap = new RaidSnapshot("bigmap", 22, [new PlayerRaidState(22, FrozenSet<MongoId>.Empty, FrozenSet.Create(dorm308Id))]);

        // 1. EnableLooseKeyBoost = false -> returns exact input LooseLoot untouched
        ResolvedSettings disabledLoose = ConfigLoader.Resolve(new KeysInLootConfig
        {
            Preset = "Balanced",
            EnableLooseKeyBoost = false
        });
        Assert.Same(syntheticLoose, ctx.LooseLootFeature.BuildTransformedLooseLoot(syntheticLoose, ownedSnap, disabledLoose));

        // 2. Mixed spawnpoint with wRaw < wCatalogOrig (owned key dampened 0.50x at L22 -> 20.0 * 0.50 = 10.0) shrinks key weight without inflating non-key
        LooseLoot dampenedHalfView = ctx.LooseLootFeature.BuildTransformedLooseLoot(syntheticLoose, ownedSnap, ctx.ConfigProvider.Settings);
        Spawnpoint shrunkSpot = Assert.Single(dampenedHalfView.Spawnpoints!, sp => sp.LocationId == "mixed_shrink");
        Assert.Equal(0.30, shrunkSpot.Probability!.Value, precision: 9);
        Assert.Equal(80.0, shrunkSpot.ItemDistribution!.First(d => d.ComposedKey?.Key == "ck_nonkey").RelativeProbability!.Value, precision: 9);
        Assert.Equal(10.0, shrunkSpot.ItemDistribution!.First(d => d.ComposedKey?.Key == "ck_key").RelativeProbability!.Value, precision: 9);

        // 3. Mixed spawnpoint where wNonKeyOrig == 0 and wRaw == 0 (ownedKeyMultiplier = 0.0):
        //    non-guaranteed spot is omitted, while IsAlwaysSpawn == true spot is retained with restored BaseRelProbByComposedKey (10.0)
        ResolvedSettings zeroOwnedLoose = ConfigLoader.Resolve(new KeysInLootConfig
        {
            Preset = "Balanced",
            EnableOwnedKeyDampening = true,
            OwnedKeyMultiplier = 0.0,
            ExemptJackpotKeysFromDampening = false
        });
        LooseLoot zeroedView = ctx.LooseLootFeature.BuildTransformedLooseLoot(syntheticLoose, ownedSnap, zeroOwnedLoose);
        Assert.DoesNotContain(zeroedView.Spawnpoints!, sp => sp.LocationId == "mixed_zero_drop");
        Spawnpoint keptAlways = Assert.Single(zeroedView.Spawnpoints!, sp => sp.LocationId == "mixed_zero_always");
        Assert.Equal(0.30, keptAlways.Probability!.Value, precision: 9);
        Assert.Equal(10.0, keptAlways.ItemDistribution!.First(d => d.ComposedKey?.Key == "ck_key").RelativeProbability!.Value, precision: 9);
    }

    [Fact]
    public async Task LooseLootFeature_ShouldSkipNonKeyDistributionMaterialization_AndPickUpEqualCountCatalogSwapOnCachedLooseLoot()
    {
        var snapshot = SptDatabaseLoader.LoadGoldenFixture();
        var ctx = await ContainerLootSimulator.ExecuteModInMemoryAsync(snapshot, "Balanced", cacheLooseLoot: true);

        var gpuId = new MongoId("57347ca924597744596b4e71");
        var dorm308Id = new MongoId("5780cf942459777df90dcb72");
        var lateModdedKeyId = new MongoId("f99999999999999999999991");

        var pureNonKeyDist = new CountingEnumerable<LooseLootItemDistribution>(
        [
            new LooseLootItemDistribution { ComposedKey = new ComposedKey { Key = "ck_gpu" }, RelativeProbability = 100.0 }
        ]);
        var childOnlyKeyDist = new CountingEnumerable<LooseLootItemDistribution>(
        [
            new LooseLootItemDistribution { ComposedKey = new ComposedKey { Key = "ck_rig" }, RelativeProbability = 100.0 }
        ]);
        var futureModdedKeyDist = new CountingEnumerable<LooseLootItemDistribution>(
        [
            new LooseLootItemDistribution { ComposedKey = new ComposedKey { Key = "ck_late_key" }, RelativeProbability = 100.0 }
        ]);

        var pureNonKeySpot = new Spawnpoint
        {
            LocationId = "non_key_gpu",
            Probability = 0.05,
            Template = new SpawnpointTemplate
            {
                Id = "non_key_gpu",
                IsAlwaysSpawn = false,
                Items = [new SptLootItem { Id = new MongoId("bbbb00000000000000000001"), Template = gpuId, ComposedKey = "ck_gpu" }]
            },
            ItemDistribution = pureNonKeyDist
        };

        // Child item is a catalog key, but root item (ParentId == null) is non-key -> must also fast-skip without materializing ItemDistribution
        var childKeyNonRootSpot = new Spawnpoint
        {
            LocationId = "child_key_non_root",
            Probability = 0.05,
            Template = new SpawnpointTemplate
            {
                Id = "child_key_non_root",
                IsAlwaysSpawn = false,
                Items =
                [
                    new SptLootItem { Id = new MongoId("bbbb00000000000000000002"), Template = gpuId, ComposedKey = "ck_rig" },
                    new SptLootItem { Id = new MongoId("bbbb00000000000000000003"), Template = dorm308Id, ParentId = "bbbb00000000000000000002", ComposedKey = "ck_rig" }
                ]
            },
            ItemDistribution = childOnlyKeyDist
        };

        var futureModdedKeySpot = new Spawnpoint
        {
            LocationId = "future_modded_key",
            Probability = 0.02,
            Template = new SpawnpointTemplate
            {
                Id = "future_modded_key",
                IsAlwaysSpawn = false,
                Items = [new SptLootItem { Id = new MongoId("bbbb00000000000000000004"), Template = lateModdedKeyId, ComposedKey = "ck_late_key" }]
            },
            ItemDistribution = futureModdedKeyDist
        };

        var cachedLoose = new LooseLoot
        {
            Spawnpoints = [pureNonKeySpot, childKeyNonRootSpot, futureModdedKeySpot]
        };
        var raidSnap = new RaidSnapshot("bigmap", 22, [new PlayerRaidState(22, FrozenSet<MongoId>.Empty, FrozenSet<MongoId>.Empty)]);

        // 1. Before lateModdedKeyId is in KeyCatalog: all 3 spots lack a cataloged root key -> 0 ItemDistribution enumerations across repeated raids
        LooseLoot view1 = ctx.LooseLootFeature.BuildTransformedLooseLoot(cachedLoose, raidSnap, ctx.ConfigProvider.Settings);
        LooseLoot view2 = ctx.LooseLootFeature.BuildTransformedLooseLoot(cachedLoose, raidSnap, ctx.ConfigProvider.Settings);

        Assert.Equal(0, pureNonKeyDist.EnumerationCount);
        Assert.Equal(0, childOnlyKeyDist.EnumerationCount);
        Assert.Equal(0, futureModdedKeyDist.EnumerationCount);

        Spawnpoint[] retainedBefore = view2.Spawnpoints!.ToArray();
        Assert.Same(pureNonKeySpot, retainedBefore[0]);
        Assert.Same(childKeyNonRootSpot, retainedBefore[1]);
        Assert.Same(futureModdedKeySpot, retainedBefore[2]);

        // 2. Equal-count catalog swap (remove 1 existing key template + register 1 modded key so Keys.Count stays 217 == 217)
        int countBefore = ctx.KeyCatalog.Keys.Count;
        Assert.True(ctx.Environment.TemplateTable.Items.Remove(dorm308Id));
        SptDatabaseLoader.RegisterModdedKeyTemplate(
            ctx.Environment.TemplateTable,
            lateModdedKeyId,
            BalanceConstants.KeyMechanicalBaseclassId,
            handbookPrice: 80_000.0,
            rarityPvE: "Rare",
            maxUses: 40,
            name: "EqualCountLateKey");
        ctx.KeyCatalog.Hydrate();

        Assert.Equal(countBefore, ctx.KeyCatalog.Keys.Count);
        Assert.True(ctx.KeyCatalog.ById.ContainsKey(lateModdedKeyId));

        // 3. Re-evaluating the SAME cached LooseLoot immediately boosts futureModdedKeySpot while still skipping pure non-key spots
        LooseLoot viewAfterSwap = ctx.LooseLootFeature.BuildTransformedLooseLoot(cachedLoose, raidSnap, ctx.ConfigProvider.Settings);
        Spawnpoint[] retainedAfter = viewAfterSwap.Spawnpoints!.ToArray();

        Assert.Equal(0, pureNonKeyDist.EnumerationCount);
        Assert.Equal(0, childOnlyKeyDist.EnumerationCount);
        Assert.True(futureModdedKeyDist.EnumerationCount >= 1);

        Assert.Same(pureNonKeySpot, retainedAfter[0]);
        Assert.Same(childKeyNonRootSpot, retainedAfter[1]);
        Assert.NotSame(futureModdedKeySpot, retainedAfter[2]);

        double expectedBoosted = LooseLootFeature.ComputeSaturatedLooseProbability(
            0.02,
            ctx.ConfigProvider.Settings.LooseLoot.LooseKeyMultiplier,
            ctx.ConfigProvider.Settings.LooseLoot.MaxLooseKeyProbability);
        Assert.Equal(expectedBoosted, retainedAfter[2].Probability!.Value, precision: 9);
    }

    [Fact]
    public void ConsoleAndDebugLogs_ShouldReportFenceAlreadyBlockedTotals_FriendlyMapSlugs_AndLooseLootSummary()
    {
        var snapshot = SptDatabaseLoader.LoadGoldenFixture();
        var env = snapshot.CreateFreshEnvironment();

        var debugConfig = new ConfigProvider(
            ConfigLoader.Resolve(new KeysInLootConfig
            {
                Preset = "Balanced",
                BanKeysFromFence = true,
                DebugLogs = true
            }),
            AppContext.BaseDirectory);

        var keyCatalog = new KeyCatalog(
            debugConfig,
            env.TemplateTable,
            new ItemFilterService(env.ItemConfig),
            TestLoggerProxy.Create<KeyCatalog>());
        keyCatalog.Hydrate();

        // 1. EconomyFeature Fence startup log clarifies newly added vs already blocked (both stock 0-overlap and 13-keycard pre-blocked)
        var (econLogger, econRecorder) = TestLoggerProxy.CreateRecording<EconomyFeature>();
        var econ = new EconomyFeature(
            debugConfig,
            keyCatalog,
            env.TemplateTable,
            env.TraderConfig,
            env.RagfairConfig,
            econLogger);
        econ.Apply();

        var stockFenceLog = Assert.Single(econRecorder.Entries, static e => e.Level == "Info");
        Assert.Contains("Added 217 cataloged keys/keycards to Fence blacklist (217 cataloged total, 0 already blocked; banKeysFromFence: true).", stockFenceLog.Message, StringComparison.Ordinal);

        // Pre-populate 13 cataloged Keycard IDs into a fresh Fence.Blacklist to verify 204 + 13 = 217 reporting
        var preBlockedEnv = snapshot.CreateFreshEnvironment();
        foreach (KeyDescriptor card in keyCatalog.Keys.Where(static k => k.Kind == KeyKind.Keycard))
        {
            preBlockedEnv.TraderConfig.Fence!.Blacklist!.Add(card.Id);
        }
        econRecorder.Entries.Clear();
        var econPreBlocked = new EconomyFeature(
            debugConfig,
            keyCatalog,
            preBlockedEnv.TemplateTable,
            preBlockedEnv.TraderConfig,
            preBlockedEnv.RagfairConfig,
            econLogger);
        econPreBlocked.Apply();

        var preBlockedFenceLog = Assert.Single(econRecorder.Entries, static e => e.Level == "Info");
        Assert.Contains("Added 204 cataloged keys/keycards to Fence blacklist (217 cataloged total, 13 already blocked; banKeysFromFence: true).", preBlockedFenceLog.Message, StringComparison.Ordinal);

        // 2. ContainerLootFeature & LooseLootFeature debugLogs emit friendly map slugs, readable partyLevel, and world spawn counts
        var grid = new ContainerGridFeature(debugConfig, env.TemplateTable, TestLoggerProxy.Create<ContainerGridFeature>());
        grid.Apply();
        var snapshotProvider = new MutableRaidSnapshotProvider();
        var pipeline = new WeightPipeline([
            new LevelProgressionFeature(),
            new HomeMapAffinityFeature(),
            new OwnedKeyDampeningFeature(env.TemplateTable),
            new ActiveQuestBoostFeature()
        ]);

        var (containerLogger, containerRecorder) = TestLoggerProxy.CreateRecording<ContainerLootFeature>();
        var containerFeature = new ContainerLootFeature(
            debugConfig,
            keyCatalog,
            snapshotProvider,
            pipeline,
            grid,
            new ItemFilterService(env.ItemConfig),
            env.LocationConfig,
            containerLogger);

        var (looseLogger, looseRecorder) = TestLoggerProxy.CreateRecording<LooseLootFeature>();
        var looseFeature = new LooseLootFeature(
            debugConfig,
            keyCatalog,
            snapshotProvider,
            pipeline,
            looseLogger);

        containerFeature.Register("bigmap", env.LocationTable.Bigmap!, "bigmap");
        looseFeature.Register("bigmap", env.LocationTable.Bigmap!, "bigmap");

        // Evaluate with empty snapshot (partyLevel -> default (no active profile))
        snapshotProvider.Factory = static mapId => RaidSnapshot.Empty(mapId);
        _ = env.LocationTable.Bigmap!.StaticLoot!.Value;
        _ = env.LocationTable.Bigmap!.LooseLoot!.Value;

        var emptyContainerLog = Assert.Single(containerRecorder.Entries, static e => e.Level == "Info");
        Assert.Contains("'customs' (bigmap)", emptyContainerLog.Message, StringComparison.Ordinal);
        Assert.Contains("partyLevel: default (no active profile)", emptyContainerLog.Message, StringComparison.Ordinal);

        var emptyLooseLog = Assert.Single(looseRecorder.Entries, static e => e.Level == "Info");
        Assert.Contains("'customs' (bigmap)", emptyLooseLog.Message, StringComparison.Ordinal);
        Assert.Contains("pureKeySpots:", emptyLooseLog.Message, StringComparison.Ordinal);
        Assert.Contains("mixedSpots:", emptyLooseLog.Message, StringComparison.Ordinal);
        Assert.Contains("partyLevel: default (no active profile)", emptyLooseLog.Message, StringComparison.Ordinal);

        // Re-evaluate with active Level 22 squad on Shoreline (matching slug == mapId ignoring case -> 'shoreline')
        containerRecorder.Entries.Clear();
        looseRecorder.Entries.Clear();
        containerFeature.Register("Shoreline", env.LocationTable.Shoreline!, "shoreline");
        looseFeature.Register("Shoreline", env.LocationTable.Shoreline!, "shoreline");
        snapshotProvider.Factory = static mapId => new RaidSnapshot(
            mapId,
            22,
            [new PlayerRaidState(22, FrozenSet<MongoId>.Empty, FrozenSet<MongoId>.Empty)]);

        _ = env.LocationTable.Shoreline!.StaticLoot!.Value;
        _ = env.LocationTable.Shoreline!.LooseLoot!.Value;

        var shorelineContainerLog = Assert.Single(containerRecorder.Entries, static e => e.Level == "Info");
        Assert.Contains("on 'shoreline'", shorelineContainerLog.Message, StringComparison.Ordinal);
        Assert.Contains("partyLevel: 22, activePlayers: 1", shorelineContainerLog.Message, StringComparison.Ordinal);

        var shorelineLooseLog = Assert.Single(looseRecorder.Entries, static e => e.Level == "Info");
        Assert.Contains("on 'shoreline'", shorelineLooseLog.Message, StringComparison.Ordinal);
        Assert.Contains("partyLevel: 22, activePlayers: 1", shorelineLooseLog.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RealSptRaidEngineHarness_AnalyzeRaids_ShouldComputeFullRarityFamilyLooseGuardrailsAndKeyLedger()
    {
        var commonHomeKeyId = new MongoId("660000000000000000000001");
        var rareOffMapKeyId = new MongoId("660000000000000000000002");
        var superRareOffMapKeyId = new MongoId("660000000000000000000003");
        var apexNestedKeyId = new MongoId("660000000000000000000004");
        var keycardEntryId = new MongoId("660000000000000000000005");
        var cappedWorldKeyId = new MongoId("660000000000000000000006");
        var uncatalogedKeyId = new MongoId("660000000000000000000007");
        var nonKeyItemId = new MongoId("660000000000000000000008");
        var customContainerId = new MongoId("660000000000000000000009");

        var catalogById = new Dictionary<MongoId, KeyDescriptor>
        {
            [commonHomeKeyId] = new(
                commonHomeKeyId, "Home Common Key", KeyKind.Key, KeyRarity.Common, 40,
                IsCurated: true, IsMapEntryKey: false, ExemptFromDampening: false,
                HomeMaps: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "bigmap" }.ToFrozenSet(StringComparer.OrdinalIgnoreCase),
                QuestIds: FrozenSet<MongoId>.Empty),
            [rareOffMapKeyId] = new(
                rareOffMapKeyId, "Off-Map Rare Key", KeyKind.Key, KeyRarity.Rare, 40,
                IsCurated: true, IsMapEntryKey: false, ExemptFromDampening: false,
                HomeMaps: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "shoreline" }.ToFrozenSet(StringComparer.OrdinalIgnoreCase),
                QuestIds: FrozenSet<MongoId>.Empty),
            [superRareOffMapKeyId] = new(
                superRareOffMapKeyId, "Off-Map SuperRare Key", KeyKind.Key, KeyRarity.SuperRare, 40,
                IsCurated: true, IsMapEntryKey: false, ExemptFromDampening: false,
                HomeMaps: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "woods" }.ToFrozenSet(StringComparer.OrdinalIgnoreCase),
                QuestIds: FrozenSet<MongoId>.Empty),
            [apexNestedKeyId] = new(
                apexNestedKeyId, "Nested Marked Key", KeyKind.Key, KeyRarity.Apex, 10,
                IsCurated: true, IsMapEntryKey: false, ExemptFromDampening: true,
                HomeMaps: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "bigmap" }.ToFrozenSet(StringComparer.OrdinalIgnoreCase),
                QuestIds: FrozenSet<MongoId>.Empty),
            [keycardEntryId] = new(
                keycardEntryId, "Map Entry Keycard", KeyKind.Keycard, KeyRarity.Rare, 1,
                IsCurated: true, IsMapEntryKey: true, ExemptFromDampening: true,
                HomeMaps: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "bigmap" }.ToFrozenSet(StringComparer.OrdinalIgnoreCase),
                QuestIds: FrozenSet<MongoId>.Empty),
            [cappedWorldKeyId] = new(
                cappedWorldKeyId, "Capped World Key", KeyKind.Key, KeyRarity.Rare, 2,
                IsCurated: true, IsMapEntryKey: false, ExemptFromDampening: true,
                HomeMaps: new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "bigmap" }.ToFrozenSet(StringComparer.OrdinalIgnoreCase),
                QuestIds: FrozenSet<MongoId>.Empty),
        }.ToFrozenDictionary();

        // Uncataloged 1-RUB key template (child of KeyMechanicalBaseclassId -> KeyRootBaseclassId)
        TemplateItem MakeTemplate(MongoId id, MongoId parent, string type, string name)
        {
            var t = (TemplateItem)RuntimeHelpers.GetUninitializedObject(typeof(TemplateItem));
            typeof(TemplateItem).GetProperty("Id")!.SetValue(t, id);
            typeof(TemplateItem).GetProperty("Parent")!.SetValue(t, parent);
            typeof(TemplateItem).GetProperty("Type")!.SetValue(t, type);
            typeof(TemplateItem).GetProperty("Name")!.SetValue(t, name);
            return t;
        }

        var templates = new Dictionary<MongoId, TemplateItem>
        {
            [BalanceConstants.KeyMechanicalBaseclassId] = MakeTemplate(
                BalanceConstants.KeyMechanicalBaseclassId, BalanceConstants.KeyRootBaseclassId, "Node", "KeyMechanical"),
            [uncatalogedKeyId] = MakeTemplate(
                uncatalogedKeyId, BalanceConstants.KeyMechanicalBaseclassId, "Item", "Uncataloged Puzzle Key"),
            [nonKeyItemId] = MakeTemplate(
                nonKeyItemId, new MongoId("5448eb774bdc2d0a728b4567"), "Item", "Bolts"),
        };

        var locCfg = (LocationConfig)RuntimeHelpers.GetUninitializedObject(typeof(LocationConfig));
        typeof(LocationConfig).GetProperty("LootMaxSpawnLimits")!.SetValue(
            locCfg,
            new Dictionary<string, Dictionary<MongoId, int>>
            {
                ["bigmap"] = new()
                {
                    [cappedWorldKeyId] = BalanceConstants.SingleCopyWorldSpawnCap
                }
            });

        var mapMeta = new RealRaidMapStaticMetadata(
            FolderName: "bigmap",
            BaseLocationId: "bigmap",
            StaticWeaponIds: new HashSet<string>(StringComparer.Ordinal) { "static_weapon_1" }.ToFrozenSet(StringComparer.Ordinal),
            StaticForcedPairs: new HashSet<(string ContainerId, MongoId ItemTpl)> { ("jacket_1", rareOffMapKeyId) }.ToFrozenSet(),
            ForcedOrGuaranteedLoosePointIds: new HashSet<string>(StringComparer.Ordinal) { "loose_guar_1" }.ToFrozenSet(StringComparer.Ordinal));

        var customTargets = new Dictionary<MongoId, double> { [customContainerId] = 10.0 }.ToFrozenDictionary();

        var jacketRoot = new MongoId("770000000000000000000001");
        var jacketNestedBag = new MongoId("770000000000000000000002");
        var safeRoot = new MongoId("770000000000000000000003");
        var safeBankRoot = new MongoId("770000000000000000000004");
        var safeBankSub = new MongoId("770000000000000000000005");
        var customRoot = new MongoId("770000000000000000000006");

        List<SpawnpointTemplate> raid1 =
        [
            // Static weapon must be completely ignored
            new SpawnpointTemplate
            {
                Id = "static_weapon_1",
                IsContainer = false,
                Items = [new SptLootItem { Id = new MongoId("770000000000000000000010"), Template = commonHomeKeyId }]
            },
            // Jacket: 1 non-key + 1 home random Common + 1 forced Rare + 1 nested Apex
            new SpawnpointTemplate
            {
                Id = "jacket_1",
                IsContainer = true,
                Items =
                [
                    new SptLootItem { Id = jacketRoot, Template = BalanceConstants.StandardJacketTemplateId },
                    new SptLootItem { Id = new MongoId("770000000000000000000011"), Template = nonKeyItemId, ParentId = jacketRoot.ToString(), SlotId = "main" },
                    new SptLootItem { Id = new MongoId("770000000000000000000012"), Template = commonHomeKeyId, ParentId = jacketRoot.ToString(), SlotId = "main" },
                    new SptLootItem { Id = new MongoId("770000000000000000000013"), Template = rareOffMapKeyId, ParentId = jacketRoot.ToString(), SlotId = "main" },
                    new SptLootItem { Id = jacketNestedBag, Template = nonKeyItemId, ParentId = jacketRoot.ToString(), SlotId = "main" },
                    new SptLootItem { Id = new MongoId("770000000000000000000014"), Template = apexNestedKeyId, ParentId = jacketNestedBag.ToString(), SlotId = "main" },
                ]
            },
            // Safe: 1 random Rare (off-map) + 1 random Common (SafeCommon guardrail hit, home-map) + 1 random Keycard (IsMapEntryKey -> off-map)
            new SpawnpointTemplate
            {
                Id = "safe_1",
                IsContainer = true,
                Items =
                [
                    new SptLootItem { Id = safeRoot, Template = BalanceConstants.StandardSafeTemplateId },
                    new SptLootItem { Id = new MongoId("770000000000000000000021"), Template = rareOffMapKeyId, ParentId = safeRoot.ToString(), SlotId = "main" },
                    new SptLootItem { Id = new MongoId("770000000000000000000022"), Template = commonHomeKeyId, ParentId = safeRoot.ToString(), SlotId = "main" },
                    new SptLootItem { Id = new MongoId("770000000000000000000023"), Template = keycardEntryId, ParentId = safeRoot.ToString(), SlotId = "main" },
                ]
            },
            // Streets SafeBank (OtherStatic): 1 direct capped world key + 1 nested rare key -> 2 SafeBank hits, 1 cap=1 container drop, 1 map cap hit
            new SpawnpointTemplate
            {
                Id = "safebank_1",
                IsContainer = true,
                Items =
                [
                    new SptLootItem { Id = safeBankRoot, Template = BalanceConstants.ExcludedCashOnlyTellerSafeBankId },
                    new SptLootItem { Id = new MongoId("770000000000000000000031"), Template = cappedWorldKeyId, ParentId = safeBankRoot.ToString(), SlotId = "main" },
                    new SptLootItem { Id = safeBankSub, Template = nonKeyItemId, ParentId = safeBankRoot.ToString(), SlotId = "main" },
                    new SptLootItem { Id = new MongoId("770000000000000000000032"), Template = rareOffMapKeyId, ParentId = safeBankSub.ToString(), SlotId = "main" },
                ]
            },
            // Custom container target: 1 off-map SuperRare random key
            new SpawnpointTemplate
            {
                Id = "custom_1",
                IsContainer = true,
                Items =
                [
                    new SptLootItem { Id = customRoot, Template = customContainerId },
                    new SptLootItem { Id = new MongoId("770000000000000000000041"), Template = superRareOffMapKeyId, ParentId = customRoot.ToString(), SlotId = "main" },
                ]
            },
            // Loose guaranteed/forced keycard (cataloged)
            new SpawnpointTemplate
            {
                Id = "loose_guar_1",
                IsContainer = false,
                Items = [new SptLootItem { Id = new MongoId("770000000000000000000051"), Template = keycardEntryId }]
            },
            // Loose rolled uncataloged key -> Common bucket, "uncataloged" label, NOT counted in AvgLooseCatalogKeysPerRaid
            new SpawnpointTemplate
            {
                Id = "loose_rolled_1",
                IsContainer = false,
                Items = [new SptLootItem { Id = new MongoId("770000000000000000000052"), Template = uncatalogedKeyId }]
            },
            // Loose non-key point
            new SpawnpointTemplate
            {
                Id = "loose_other_1",
                IsContainer = false,
                Items = [new SptLootItem { Id = new MongoId("770000000000000000000053"), Template = nonKeyItemId }]
            }
        ];

        WholeRaidSummaryStats stats = RealSptRaidEngineHarness.AnalyzeRaids(
            [raid1],
            mapMeta,
            catalogById,
            templates,
            itemFilter: null,
            locCfg,
            customTargets,
            trackedContainerIds: [BalanceConstants.StandardJacketTemplateId, BalanceConstants.ExcludedCashOnlyTellerSafeBankId]);

        Assert.Equal(1, stats.RaidsSimulated);
        Assert.Equal(4, stats.TotalContainersSpawned);
        Assert.Equal(11, stats.TotalKeys);
        Assert.Equal(9, stats.ContainerCopies);
        Assert.Equal(2, stats.LooseCopies);
        Assert.Equal(6, stats.TotalRndContainerKeys);
        Assert.Equal(1, stats.TotalFrcContainerKeys);
        Assert.Equal(2, stats.NestedContainerKeys);
        Assert.Equal(1.0, stats.AvgLooseCatalogKeysPerRaid, precision: 6);
        Assert.Equal(2.0, stats.AvgLooseKeysPerRaid, precision: 6);

        // Split rarities
        Assert.Equal(new RealRaidRarityBreakdown(Common: 3, Rare: 4, SuperRare: 1, Apex: 1, Keycard: 2), stats.TotalRarity);
        Assert.Equal(new RealRaidRarityBreakdown(Common: 2, Rare: 4, SuperRare: 1, Apex: 1, Keycard: 1), stats.ContainerRarity);
        Assert.Equal(new RealRaidRarityBreakdown(Common: 2, Rare: 2, SuperRare: 1, Apex: 0, Keycard: 1), stats.ContainerRandomRarity);
        Assert.Equal(new RealRaidRarityBreakdown(Common: 0, Rare: 1, SuperRare: 0, Apex: 0, Keycard: 0), stats.ContainerForcedRarity);
        Assert.Equal(new RealRaidRarityBreakdown(Common: 0, Rare: 1, SuperRare: 0, Apex: 1, Keycard: 0), stats.NestedContainerRarity);
        Assert.Equal(new RealRaidRarityBreakdown(Common: 1, Rare: 0, SuperRare: 0, Apex: 0, Keycard: 1), stats.Loose.AllRarity);
        Assert.Equal(new RealRaidRarityBreakdown(Common: 0, Rare: 0, SuperRare: 0, Apex: 0, Keycard: 1), stats.Loose.GuarRarity);
        Assert.Equal(new RealRaidRarityBreakdown(Common: 1, Rare: 0, SuperRare: 0, Apex: 0, Keycard: 0), stats.Loose.RolledRarity);

        // Loose stats
        Assert.Equal(3, stats.Loose.SpawnedPoints);
        Assert.Equal(1, stats.Loose.GuarKeys);
        Assert.Equal(1, stats.Loose.RolledKeys);
        Assert.Equal(2, stats.Loose.TotalLooseKeys);
        Assert.Equal(1, stats.Loose.CapHits);

        // Family stats
        Assert.Equal(new RealRaidRarityBreakdown(Common: 1, Rare: 0, SuperRare: 0, Apex: 0, Keycard: 0), stats.FamilyStats["Jacket"].RandomRarity);
        Assert.Equal(new RealRaidRarityBreakdown(Common: 0, Rare: 1, SuperRare: 0, Apex: 0, Keycard: 0), stats.FamilyStats["Jacket"].ForcedRarity);
        Assert.Equal(new RealRaidRarityBreakdown(Common: 1, Rare: 1, SuperRare: 0, Apex: 0, Keycard: 1), stats.FamilyStats["Safe"].RandomRarity);
        Assert.Equal(1, stats.FamilyStats["Custom"].RandomKeys);
        Assert.Equal(1, stats.FamilyStats["OtherStatic"].RandomKeys);

        // Guardrails: HomeMapContainerRandom = 2 (Jacket Common + Safe Common); OffMapContainerRandom = 3 (Safe Rare + Safe Entry Keycard + Custom SuperRare)
        Assert.Equal(1, stats.CappedWorldKeyContainerDrops);
        Assert.Equal(1, stats.Guardrails.CappedWorldKeyContainerDrops);
        Assert.Equal(2, stats.Guardrails.ExcludedSafeBankKeys);
        Assert.Equal(1, stats.Guardrails.SafeCommonRandomKeys);
        Assert.Equal(2, stats.Guardrails.HomeMapContainerRandomKeys);
        Assert.Equal(3, stats.Guardrails.OffMapContainerRandomKeys);
        Assert.Equal(40.0, stats.Guardrails.HomeMapContainerRandomSharePercent, precision: 6);

        // Per-template spawned key ledger
        Assert.Equal(7, stats.SpawnedKeys.Count);
        Assert.Equal(11, stats.SpawnedKeys.Sum(static k => k.TotalCopies));
        Assert.Equal(rareOffMapKeyId, stats.SpawnedKeys[0].TemplateId);
        Assert.Equal(3, stats.SpawnedKeys[0].TotalCopies);
        Assert.Equal(1, stats.SpawnedKeys[0].Sources["Jacket"]);
        Assert.Equal(1, stats.SpawnedKeys[0].Sources["Safe"]);
        Assert.Equal(1, stats.SpawnedKeys[0].Sources["Nested"]);

        RealRaidKeySpawnStats uncatalogedEntry = Assert.Single(stats.SpawnedKeys, k => k.TemplateId == uncatalogedKeyId);
        Assert.Equal("uncataloged", uncatalogedEntry.Rarity);
        Assert.Equal(1, uncatalogedEntry.LooseCopies);
        Assert.Equal(1, uncatalogedEntry.Sources["Loose-Rolled"]);

        RealRaidKeySpawnStats cappedEntry = Assert.Single(stats.SpawnedKeys, k => k.TemplateId == cappedWorldKeyId);
        Assert.True(cappedEntry.IsSingleCopyWorldCapped);
        Assert.Equal(1, cappedEntry.Sources["Static"]);
    }

    [Fact]
    public async Task ManiacPreset_ShouldHitClassic170TargetsWithUnclampedS0_Preserve91To101PercentBarterLoot_EmitKeycardAndApexShares_AndRespectS095SafetyCeiling()
    {
        var snapshot = SptDatabaseLoader.LoadGoldenFixture();
        var unknownKeyId = new MongoId("593962ca86f774068014d9af");
        bool ownsUnknown = false;

        var maniacCtx = await ContainerLootSimulator.ExecuteModInMemoryAsync(
            snapshot,
            "Maniac",
            snapshotFactory: mapId => new RaidSnapshot(
                mapId,
                PartyLevel: 1,
                [new PlayerRaidState(1, FrozenSet<MongoId>.Empty, ownsUnknown ? FrozenSet.Create(unknownKeyId) : FrozenSet<MongoId>.Empty)]));
        var vanillaCtx = await ContainerLootSimulator.ExecuteModInMemoryAsync(
            snapshot,
            "Balanced",
            configure: static cfg => cfg.Enabled = false);
        vanillaCtx.KeyCatalog.Hydrate();

        Assert.False(maniacCtx.ConfigProvider.Settings.DebugLogs);
        Assert.Equal("Maniac", maniacCtx.ConfigProvider.Settings.Preset.ToString());

        // 1. Unclamped s0 (118 / 215 = 0.548837... <= 0.95) hits exact 118.0 / 63.0 / 93.0 / 5.5 / 8.0 targets on 1.0x maps
        var gzJacket = ContainerLootSimulator.ComputeAnalyticalMetrics(maniacCtx, "sandbox", "Jacket", BalanceConstants.StandardJacketTemplateId);
        var woodsJacket = ContainerLootSimulator.ComputeAnalyticalMetrics(maniacCtx, "woods", "Jacket", BalanceConstants.StandardJacketTemplateId);
        var woodsDuffle = ContainerLootSimulator.ComputeAnalyticalMetrics(maniacCtx, "woods", "Duffle", BalanceConstants.StandardDuffleBagTemplateId);
        var woodsScav = ContainerLootSimulator.ComputeAnalyticalMetrics(maniacCtx, "woods", "DeadScav", BalanceConstants.StandardDeadScavTemplateId);
        var streetsDrawer = ContainerLootSimulator.ComputeAnalyticalMetrics(maniacCtx, "tarkovstreets", "Drawer", BalanceConstants.FilingCabinetDrawerTemplateId);
        var woodsSafe = ContainerLootSimulator.ComputeAnalyticalMetrics(maniacCtx, "woods", "Safe", BalanceConstants.StandardSafeTemplateId);
        var customsSafe = ContainerLootSimulator.ComputeAnalyticalMetrics(maniacCtx, "bigmap", "Safe", BalanceConstants.StandardSafeTemplateId);

        Assert.Equal(2.15, gzJacket.ExpectedTotalItemsPerContainer, precision: 4);
        Assert.Equal(118.0, gzJacket.ExpectedKeysPer100Containers, precision: 3);
        Assert.Equal(118.0, woodsJacket.ExpectedKeysPer100Containers, precision: 3);
        Assert.Equal(2.50, woodsDuffle.ExpectedTotalItemsPerContainer, precision: 4);
        Assert.Equal(63.0, woodsDuffle.ExpectedKeysPer100Containers, precision: 3);
        Assert.Equal(3.65, woodsScav.ExpectedTotalItemsPerContainer, precision: 4);
        Assert.Equal(93.0, woodsScav.ExpectedKeysPer100Containers, precision: 3);
        Assert.Equal(5.5, streetsDrawer.ExpectedKeysPer100Containers, precision: 3);
        Assert.Equal(8.0, woodsSafe.ExpectedKeysPer100Containers, precision: 3);
        Assert.Equal(0.0, woodsSafe.ExpectedCommonPer100);
        Assert.Equal(0.0, customsSafe.ExpectedCommonPer100);

        // 2. Additive barter loot preservation (~101% on standard 1.0x maps with vanilla keys, >= 97% on Ground Zero/Factory vs v1.7.0's 1.1%, > 80% even on 1.20x/1.25x maps)
        static double NonKeyPerContainer(AnalyticalContainerMetrics m) =>
            m.ExpectedTotalItemsPerContainer - (m.ExpectedKeysPer100Containers / 100.0);

        var vanillaWoodsJacket = ContainerLootSimulator.ComputeAnalyticalMetrics(vanillaCtx, "woods", "Jacket", BalanceConstants.StandardJacketTemplateId);
        var vanillaGzJacket = ContainerLootSimulator.ComputeAnalyticalMetrics(vanillaCtx, "sandbox", "Jacket", BalanceConstants.StandardJacketTemplateId);
        var factoryJacket = ContainerLootSimulator.ComputeAnalyticalMetrics(maniacCtx, "factory4_day", "Jacket", BalanceConstants.StandardJacketTemplateId);
        var vanillaFactoryJacket = ContainerLootSimulator.ComputeAnalyticalMetrics(vanillaCtx, "factory4_day", "Jacket", BalanceConstants.StandardJacketTemplateId);
        var vanillaWoodsDuffle = ContainerLootSimulator.ComputeAnalyticalMetrics(vanillaCtx, "woods", "Duffle", BalanceConstants.StandardDuffleBagTemplateId);
        var vanillaWoodsScav = ContainerLootSimulator.ComputeAnalyticalMetrics(vanillaCtx, "woods", "DeadScav", BalanceConstants.StandardDeadScavTemplateId);

        Assert.InRange(NonKeyPerContainer(woodsJacket) / NonKeyPerContainer(vanillaWoodsJacket), 0.99, 1.05);     // ~101% vanilla Jacket barter loot kept on Woods
        Assert.InRange(NonKeyPerContainer(gzJacket) / NonKeyPerContainer(vanillaGzJacket), 0.99, 1.05);           // ~101% vanilla Jacket barter loot kept on Ground Zero
        Assert.InRange(NonKeyPerContainer(factoryJacket) / NonKeyPerContainer(vanillaFactoryJacket), 0.99, 1.05); // ~101% vanilla Jacket barter loot kept on Factory

        foreach (var (folder, _) in ContainerLootSimulator.PlayableMaps)
        {
            MongoId jid = folder == "labyrinth"
                ? BalanceConstants.LabyrinthJacketTemplateId
                : BalanceConstants.StandardJacketTemplateId;
            var mj = ContainerLootSimulator.ComputeAnalyticalMetrics(maniacCtx, folder, "Jacket", jid);
            var vj = ContainerLootSimulator.ComputeAnalyticalMetrics(vanillaCtx, folder, "Jacket", jid);
            if (mj.ExistsOnMap && vj.ExistsOnMap)
            {
                Assert.True(
                    NonKeyPerContainer(mj) / NonKeyPerContainer(vj) >= 0.80,
                    $"Expected >= 80% Jacket barter loot kept even on boosted map '{folder}', got {NonKeyPerContainer(mj) / NonKeyPerContainer(vj):P2}.");
            }
        }

        double duffleBarterRatio = NonKeyPerContainer(woodsDuffle) / NonKeyPerContainer(vanillaWoodsDuffle);
        double scavBarterRatio = NonKeyPerContainer(woodsScav) / NonKeyPerContainer(vanillaWoodsScav);
        Assert.InRange(duffleBarterRatio, 0.91, 0.97); // ~93% vanilla Duffle barter loot kept
        Assert.InRange(scavBarterRatio, 0.91, 0.97);   // ~93.7% analytical Scav non-key loot kept

        var maniacScavMc = ContainerLootSimulator.RunMonteCarlo(maniacCtx, "woods", BalanceConstants.StandardDeadScavTemplateId, trials: 12_000, seed: 1700);
        var vanillaScavMc = ContainerLootSimulator.RunMonteCarlo(vanillaCtx, "woods", BalanceConstants.StandardDeadScavTemplateId, trials: 12_000, seed: 1700);
        double mcScavNonKeyRatio = (maniacScavMc.SimulatedItemsPerContainer - (maniacScavMc.SimulatedKeysPer100Containers / 100.0))
                                   / (vanillaScavMc.SimulatedItemsPerContainer - (vanillaScavMc.SimulatedKeysPer100Containers / 100.0));
        Assert.InRange(mcScavNonKeyRatio, 0.88, 0.96); // ~91% Monte Carlo Scav non-key loot kept

        double drawerNonKeyShare = NonKeyPerContainer(streetsDrawer) / streetsDrawer.ExpectedTotalItemsPerContainer;
        double safeNonKeyShare = NonKeyPerContainer(woodsSafe) / woodsSafe.ExpectedTotalItemsPerContainer;
        Assert.InRange(drawerNonKeyShare, 0.94, 0.96); // ~94.5% Drawer items stay non-key
        Assert.InRange(safeNonKeyShare, 0.96, 0.985);  // ~97.3% Safe items stay valuables/cash

        // 3. ~4.65% non-Safe keycard share (including Apex Colored/Storage cards) & ~4% Apex mechanical key share
        var neutralManiac = await ContainerLootSimulator.ExecuteModInMemoryAsync(
            snapshot,
            "Maniac",
            configure: static cfg => cfg.EnableHomeMapBoost = false);
        var neutralJacketPool = neutralManiac.Environment.LocationTable.Woods!.StaticLoot!.Value![BalanceConstants.StandardJacketTemplateId].ItemDistribution!;
        double totalKeyPoolW = 0.0;
        double keycardPoolW = 0.0;
        double apexCardPoolW = 0.0;
        double apexMechKeyPoolW = 0.0;
        foreach (ItemDistribution d in neutralJacketPool)
        {
            if (neutralManiac.KeyCatalog.ById.TryGetValue(d.Tpl, out KeyDescriptor? kd))
            {
                double w = d.RelativeProbability ?? 0f;
                totalKeyPoolW += w;
                if (kd.Kind == KeyKind.Keycard)
                {
                    keycardPoolW += w;
                    if (kd.Rarity == KeyRarity.Apex)
                    {
                        apexCardPoolW += w;
                    }
                }
                else if (kd.Rarity == KeyRarity.Apex)
                {
                    apexMechKeyPoolW += w;
                }
            }
        }

        Assert.True(apexCardPoolW > 0.0, "Maniac non-Safe containers must include Apex Colored/Storage Keycards.");
        Assert.InRange(keycardPoolW / totalKeyPoolW, 0.044, 0.049);    // ~4.65% keycard share
        Assert.InRange(apexMechKeyPoolW / totalKeyPoolW, 0.035, 0.045); // ~3.8-4.1% Apex mechanical key share

        // 4. Streets SafeBank cash-only exclusion, global cap=1 world-key protection, and Customs Dead Scav Unknown key floor release
        var streetsStatic = maniacCtx.Environment.LocationTable.TarkovStreets!.StaticLoot!.Value!;
        Assert.DoesNotContain(
            streetsStatic[BalanceConstants.ExcludedCashOnlyTellerSafeBankId].ItemDistribution!,
            d => maniacCtx.KeyCatalog.ById.ContainsKey(d.Tpl));

        var cappedKeys = maniacCtx.Environment.LocationConfig.LootMaxSpawnLimits.Values
            .SelectMany(static m => m)
            .Where(kv => kv.Value == BalanceConstants.SingleCopyWorldSpawnCap && maniacCtx.KeyCatalog.ById.ContainsKey(kv.Key))
            .Select(static kv => kv.Key)
            .ToHashSet();
        Assert.DoesNotContain(neutralJacketPool, d => cappedKeys.Contains(d.Tpl));

        ownsUnknown = false;
        var dsUnowned = maniacCtx.Environment.LocationTable.Bigmap!.StaticLoot!.Value![BalanceConstants.StandardDeadScavTemplateId].ItemDistribution!;
        double unkUnownedShare = dsUnowned.Where(d => d.Tpl == unknownKeyId).Sum(d => (double)(d.RelativeProbability ?? 0f))
                                 / dsUnowned.Sum(d => (double)(d.RelativeProbability ?? 0f));
        Assert.True(unkUnownedShare >= 0.0519, $"Expected unowned Unknown key share >= 5.19% on Maniac, got {unkUnownedShare:P3}");

        ownsUnknown = true;
        var dsOwned = maniacCtx.Environment.LocationTable.Bigmap!.StaticLoot!.Value![BalanceConstants.StandardDeadScavTemplateId].ItemDistribution!;
        double unkOwnedShare = dsOwned.Where(d => d.Tpl == unknownKeyId).Sum(d => (double)(d.RelativeProbability ?? 0f))
                               / dsOwned.Sum(d => (double)(d.RelativeProbability ?? 0f));
        Assert.True(unkOwnedShare < 0.003, $"Expected owned Unknown key share < 0.30% on Maniac, got {unkOwnedShare:P3}");

        // 5. Loose world spawns (8.0x, cap 0.25 -> 0.06% becomes ~0.47%) & s0 = 0.95 extreme clamp verification
        double loose006 = LooseLootFeature.ComputeSaturatedLooseProbability(0.0006, 8.0, 0.25);
        Assert.InRange(loose006, 0.0046, 0.0048); // ~0.47%
        Assert.Equal(0.3607, LooseLootFeature.ComputeSaturatedLooseProbability(0.3607, 8.0, 0.25), precision: 6);

        var extremeCtx = await ContainerLootSimulator.ExecuteModInMemoryAsync(
            snapshot,
            "Custom",
            configure: static cfg =>
            {
                cfg.Custom = new CustomPresetConfig
                {
                    TargetKeysPer100Containers = new TargetKeysPer100Dto { FilingCabinetDrawer = 9999.0 }
                };
            });
        var extremeDrawer = ContainerLootSimulator.ComputeAnalyticalMetrics(extremeCtx, "tarkovstreets", "Drawer", BalanceConstants.FilingCabinetDrawerTemplateId);
        double clampedPerSlotShare = extremeDrawer.TotalKeyAndKeycardWeight / extremeDrawer.TotalPoolWeight;
        Assert.Equal(0.95, clampedPerSlotShare, precision: 4);
    }

    private sealed class CountingEnumerable<T>(IReadOnlyList<T> items) : IEnumerable<T>
    {
        private int _enumerationCount;

        public int EnumerationCount => Volatile.Read(ref _enumerationCount);

        public IEnumerator<T> GetEnumerator()
        {
            Interlocked.Increment(ref _enumerationCount);
            return items.GetEnumerator();
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
