using System.Collections.Frozen;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using KeysInLoot.Core;
using KeysInLoot.Features;
using KeysInLoot.Tests.Simulation;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Spt.Config;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Services.Items;
using Xunit.Abstractions;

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

[Collection("HarmonyLootReceipt")]
public sealed class ContainerAndLooseSimulationTests(ITestOutputHelper output)
{
    private readonly ITestOutputHelper _output = output;
    [Fact]
    public async Task M1Calibration_ShouldKeepTotalKeysPer100InvariantAcrossLevels1To60_WhileShiftingTierQuality()
    {
        var snapshot = SptDatabaseLoader.LoadSyntheticFixture();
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

        // Meanwhile internal UltraRare + SuperRare quality rises smoothly from L1 -> L22 -> L60.
        Assert.True(jacketL1.ExpectedUltraRarePer100 < jacketL22.ExpectedUltraRarePer100);
        Assert.True(jacketL22.ExpectedUltraRarePer100 < jacketL60.ExpectedUltraRarePer100);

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
        var snapshot = SptDatabaseLoader.LoadSyntheticFixture();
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
        var snapshot = SptDatabaseLoader.LoadSyntheticFixture();
        var balanced = await ContainerLootSimulator.ExecuteModInMemoryAsync(snapshot, "Balanced");
        var hardcore = await ContainerLootSimulator.ExecuteModInMemoryAsync(snapshot, "Hardcore");
        var casual = await ContainerLootSimulator.ExecuteModInMemoryAsync(snapshot, "Casual");

        // 1. Cash-only SafeBank (64d11702dd0cd96ab82c3280) on Streets stays 100% cash-only (0 keys injected)
        var streetsLoot = balanced.Environment.LocationTable.TarkovStreets!.StaticLoot!.Value!;
        Assert.True(streetsLoot.TryGetValue(BalanceConstants.ExcludedCashOnlyTellerSafeBankId, out var tellerDrawer));
        Assert.DoesNotContain(tellerDrawer!.ItemDistribution!, d => balanced.KeyCatalog.ById.ContainsKey(d.Tpl));
        Assert.All(tellerDrawer.ItemDistribution!, d => Assert.Contains(d.Tpl, (IEnumerable<MongoId>)BalanceConstants.CurrencyTemplateIds));

        // 2. Safes have Common == 0 across all presets; Colored Keycards (UltraRare Keycards) == 0 outside Safes on Hardcore/Balanced, > 0 on Casual
        foreach (var ctx in new[] { hardcore, balanced, casual })
        {
            var safeMetrics = ContainerLootSimulator.ComputeAnalyticalMetrics(ctx, "bigmap", "Safe", BalanceConstants.StandardSafeTemplateId);
            Assert.Equal(0.0, safeMetrics.ExpectedCommonPer100);
        }

        var ultraRareKeycardIds = balanced.KeyCatalog.Keys
            .Where(k => k.Kind == KeyKind.Keycard && k.Rarity == KeyRarity.UltraRare)
            .Select(k => k.Id)
            .ToHashSet();
        Assert.NotEmpty(ultraRareKeycardIds);

        var balJacketPool = balanced.Environment.LocationTable.Bigmap!.StaticLoot!.Value![BalanceConstants.StandardJacketTemplateId].ItemDistribution!;
        var balSafePool = balanced.Environment.LocationTable.Bigmap!.StaticLoot!.Value![BalanceConstants.StandardSafeTemplateId].ItemDistribution!;
        var casJacketPool = casual.Environment.LocationTable.Bigmap!.StaticLoot!.Value![BalanceConstants.StandardJacketTemplateId].ItemDistribution!;

        Assert.DoesNotContain(balJacketPool, d => ultraRareKeycardIds.Contains(d.Tpl));
        Assert.Contains(balSafePool, d => ultraRareKeycardIds.Contains(d.Tpl) && (d.RelativeProbability ?? 0f) > 0f);
        Assert.Contains(casJacketPool, d => ultraRareKeycardIds.Contains(d.Tpl) && (d.RelativeProbability ?? 0f) > 0f);

        // Hardcore also strictly gates UltraRare Keycards to 0 across all non-Safe families while allowing them in Safes
        var hcBigmapLoot = hardcore.Environment.LocationTable.Bigmap!.StaticLoot!.Value!;
        foreach (MongoId nonSafeId in new[]
                 {
                     BalanceConstants.StandardJacketTemplateId,
                     BalanceConstants.StandardDuffleBagTemplateId,
                     BalanceConstants.StandardDeadScavTemplateId,
                     BalanceConstants.FilingCabinetDrawerTemplateId
                 })
        {
            Assert.DoesNotContain(hcBigmapLoot[nonSafeId].ItemDistribution!, d => ultraRareKeycardIds.Contains(d.Tpl));
        }

        Assert.Contains(
            hcBigmapLoot[BalanceConstants.StandardSafeTemplateId].ItemDistribution!,
            d => ultraRareKeycardIds.Contains(d.Tpl) && (d.RelativeProbability ?? 0f) > 0f);

        // All 10 target container templates across 5 families exist in the 15-map fixture and receive calibrated keys
        Assert.Equal(10, BalanceConstants.TargetContainersByTemplateId.Count);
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
        var snapshot = SptDatabaseLoader.LoadSyntheticFixture();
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
        Assert.Equal(231, liveCtx.KeyCatalog.Keys.Count);

        // Verify zero story (IsUnRemovable / IsSpecialSlotOnly), Terminal, Hideout-crafted, non-world reward, or deprecated keys enter KeyCatalog
        string[] blockedStoryAndNonWorldIds =
        [
            "67bdea8667098e658f064695", // Kruglov's RFID keycard (SpecialSlotOnly)
            "67bdf04d66ca1d79a2024637", // Activated Kruglov's RFID keycard (SpecialSlotOnly)
            "67c033fd0610e91bea056998", // Reprogrammed RFID keycard with Mr. Kerman's hash codes (SpecialSlotOnly)
            "67c04a6f9152fbdfa306cc66", // Reprogrammed RFID keycard with Prapor's hash codes (SpecialSlotOnly)
            "67c04dac9320f644db06f45c", // RFID keycard with unknown name (SpecialSlotOnly)
            "68cc09872bdcc15c010c2668", // Station 14-4 KORD Arshavin K. pass (Restored) (SpecialSlotOnly)
            "6866ad3853330f9b83064cf9", // Black Division keycard (Terminal)
            "6866adbe09b973bf45094339", // Pier door key (Terminal)
            "68a4b745b63e97cc5a056a07", // Armory key (Terminal)
            "68c14b734a7e0bada00f8fd4", // Reprogrammed A.P. lock (Green) (Crafted)
            "68e7d904aded99fd1a0624f2", // Reprogrammed A.P. lock (Red) (Crafted)
            "68e7d984308332889e0b5e71", // Reprogrammed A.P. lock (Blue) (Crafted)
            "67bdf0e67c1ef7a648043531", // Keycard from Kruglov's safe (Reward)
            "6939948dc2ceb9acd7082eb2", // Old house toilet key (Non-world)
            "6a33c17933cff6b88c08902e", // Admin's key (Non-world)
            "6582dc63cafcd9485374dbc5", // Deprecated Unity Credit Bank archive room key (null price)
        ];
        var reparentedMissamBarterId = new MongoId("62a09ec84f842e1bd12da3f2"); // Re-parented to Jewelry valuable in EFT 1.0 (not a key; preserved as non-key barter loot)
        Assert.False(liveCtx.KeyCatalog.ById.ContainsKey(reparentedMissamBarterId));
        var blockedKeySet = blockedStoryAndNonWorldIds.Select(static s => new MongoId(s)).ToHashSet();
        foreach (MongoId blockedId in blockedKeySet)
        {
            Assert.False(liveCtx.KeyCatalog.ById.ContainsKey(blockedId), $"Blocked SPT 5.0 item {blockedId} leaked into live KeyCatalog.");
        }

        // Blank RFID keycard (67c031b79320f644db06f456) is UltraRare Keycard: Safe-only on Balanced (0 non-Safe leaks, >0 Safe weight incl. Ground Zero Lift Safe)
        var blankRfidId = new MongoId("67c031b79320f644db06f456");
        Assert.Equal(KeyRarity.UltraRare, liveCtx.KeyCatalog.ById[blankRfidId].Rarity);
        Assert.Equal(KeyKind.Keycard, liveCtx.KeyCatalog.ById[blankRfidId].Kind);
        foreach (var (mapFolder, _) in ContainerLootSimulator.PlayableMaps)
        {
            var mapStatic = liveCtx.Environment.LocationTable.GetLocation(mapFolder)?.StaticLoot?.Value;
            Assert.NotNull(mapStatic);
            foreach (var (cid, family) in BalanceConstants.TargetContainersByTemplateId)
            {
                if (!mapStatic!.TryGetValue(cid, out StaticLootDetails? det) || det?.ItemDistribution == null)
                {
                    continue;
                }

                Assert.DoesNotContain(det.ItemDistribution, d => blockedKeySet.Contains(d.Tpl) && (d.RelativeProbability ?? 0f) > 0f);
                double blankRfidWeight = det.ItemDistribution.Where(d => d.Tpl == blankRfidId).Sum(static d => (double)(d.RelativeProbability ?? 0f));
                if (family == ContainerFamily.Safe)
                {
                    Assert.True(blankRfidWeight > 0.0, $"Expected Blank RFID keycard > 0 weight in Safe {cid} on {mapFolder}.");
                }
                else
                {
                    Assert.Equal(0.0, blankRfidWeight);
                }
            }
        }

        // Verify Maniac 5x5 Dead Scav curve ([3..8], E = 5.17, MaxCount = 8) retains >= 91% of vanilla non-key Scav loot across 1.0x-1.20x maps (>= 89.5% on 1.25x Customs)
        var vanillaLiveCtx = await ContainerLootSimulator.ExecuteModInMemoryAsync(liveSnap, "Balanced", static cfg => cfg.Enabled = false);
        vanillaLiveCtx.KeyCatalog.Hydrate();
        var maniacLiveCtx = await ContainerLootSimulator.ExecuteModInMemoryAsync(liveSnap, "Maniac");
        foreach (var (mapFolder, deadScavId, minRetention) in new[]
                 {
                     ("woods", BalanceConstants.StandardDeadScavTemplateId, 0.91),
                     ("shoreline", BalanceConstants.StandardDeadScavTemplateId, 0.91),
                     ("sandbox", BalanceConstants.StandardDeadScavTemplateId, 0.91),
                     ("interchange", BalanceConstants.StandardDeadScavTemplateId, 0.91),
                     ("lighthouse", BalanceConstants.StandardDeadScavTemplateId, 0.91),
                     ("tarkovstreets", BalanceConstants.StandardDeadScavTemplateId, 0.91),
                     ("bigmap", BalanceConstants.StandardDeadScavTemplateId, 0.895),
                     ("labyrinth", BalanceConstants.LabyrinthDeadScavTemplateId, 0.895),
                 })
        {
            AnalyticalContainerMetrics vanillaScav = ContainerLootSimulator.ComputeAnalyticalMetrics(vanillaLiveCtx, mapFolder, "DeadScav", deadScavId);
            AnalyticalContainerMetrics maniacScav = ContainerLootSimulator.ComputeAnalyticalMetrics(maniacLiveCtx, mapFolder, "DeadScav", deadScavId);
            Assert.Equal(5, maniacScav.GridCellsH);
            Assert.Equal(5, maniacScav.GridCellsV);
            Assert.Equal(8, maniacScav.GridMaxCount);
            double vanillaNonKey = vanillaScav.ExpectedTotalItemsPerContainer - (vanillaScav.ExpectedKeysPer100Containers / 100.0);
            double maniacNonKey = maniacScav.ExpectedTotalItemsPerContainer - (maniacScav.ExpectedKeysPer100Containers / 100.0);
            double retention = maniacNonKey / vanillaNonKey;
            Assert.True(retention >= minRetention, $"Expected Maniac 5x5 Dead Scav non-key retention >= {minRetention:P1} on {mapFolder}, got {retention:P2} ({maniacNonKey:F3}/{vanillaNonKey:F3}).");
        }

        // Run SPT 5.0's actual LocationLootGenerator.GenerateLocationLoot across representative maps (incl. icebreaker, laboratory_dark, and Ground Zero Lift Safe)
        var harness = await RealSptRaidEngineHarness.CreateAsync(sptDataPath, "Balanced");
        Assert.Equal(231, harness.KeyCatalog.Keys.Count);
        MongoId[] tracked =
        [
            BalanceConstants.StandardJacketTemplateId,
            BalanceConstants.FilingCabinetDrawerTemplateId,
            BalanceConstants.StandardSafeTemplateId,
            BalanceConstants.TerragroupSafeTemplateId,
            BalanceConstants.GroundZeroLiftSafeTemplateId,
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

        // Icebreaker: deterministic 1.25x map multiplier + 1.6x Balanced HomeMapBoost on Boreas keycards + whole-raid parity
        Assert.Equal(1.25, ContainerLootFeature.ResolveMapMultiplier("Icebreaker", liveCtx.ConfigProvider.Settings.MapMultipliers));
        AnalyticalContainerMetrics icebreakerDuffle = ContainerLootSimulator.ComputeAnalyticalMetrics(
            liveCtx,
            "icebreaker",
            "Duffle",
            BalanceConstants.StandardDuffleBagTemplateId);
        Assert.InRange(icebreakerDuffle.ExpectedKeysPer100Containers, 4.2, 5.7); // M1-normalized 1.25x Duffle (~4.36/100 > ~3.48/100 1.0x baseline)
        ItemDistribution[] icebreakerDuffleDist = liveCtx.Environment.LocationTable.GetLocation("icebreaker")!.StaticLoot!.Value![BalanceConstants.StandardDuffleBagTemplateId].ItemDistribution!.ToArray();
        double boreasCrewW = icebreakerDuffleDist.Single(static d => d.Tpl == new MongoId("69bb3ec9f609db77390b0e1a")).RelativeProbability!.Value;
        double offMapObj21W = icebreakerDuffleDist.Single(static d => d.Tpl == new MongoId("5e42c83786f7742a021fdf3c")).RelativeProbability!.Value;
        Assert.Equal(liveCtx.ConfigProvider.Settings.SmartRules.HomeMapBoostMultiplier, boreasCrewW / offMapObj21W, precision: 4);

        var icebreakerStats = harness.SimulateWholeRaids("icebreaker", raidCount: 15, tracked);
        Assert.Equal(0, icebreakerStats.CappedWorldKeyContainerDrops);
        Assert.Equal(0, icebreakerStats.Guardrails.SafeCommonRandomKeys);
        Assert.True(icebreakerStats.TotalKeys > 0);
        Assert.Equal(icebreakerStats.TotalKeys, icebreakerStats.TotalRarity.Total);
        Assert.DoesNotContain(icebreakerStats.SpawnedKeys, k => blockedKeySet.Contains(k.TemplateId));

        // Laboratory Dark: deterministic inherited 1.25x map multiplier + 1.6x Labs non-entry HomeMapBoost (1.0x on entry card) + whole-raid parity
        Assert.Equal(1.25, ContainerLootFeature.ResolveMapMultiplier("laboratory_dark", liveCtx.ConfigProvider.Settings.MapMultipliers));
        ItemDistribution[] labDarkJacketDist = liveCtx.Environment.LocationTable.GetLocation("laboratory_dark")!.StaticLoot!.Value![BalanceConstants.StandardJacketTemplateId].ItemDistribution!.ToArray();
        double labsWeaponTestingW = labDarkJacketDist.Single(static d => d.Tpl == new MongoId("5c1e2d1f86f77431e9280bee")).RelativeProbability!.Value;
        double offMapCorpAptW = labDarkJacketDist.Single(static d => d.Tpl == new MongoId("67ee7680562d5057e60ccc3a")).RelativeProbability!.Value;
        double labsEntryCardW = labDarkJacketDist.Single(static d => d.Tpl == new MongoId("5c94bbff86f7747ee735c08f")).RelativeProbability!.Value;
        double offMapObj21LabDarkW = labDarkJacketDist.Single(static d => d.Tpl == new MongoId("5e42c83786f7742a021fdf3c")).RelativeProbability!.Value;
        Assert.Equal(liveCtx.ConfigProvider.Settings.SmartRules.HomeMapBoostMultiplier, labsWeaponTestingW / offMapCorpAptW, precision: 4);
        Assert.Equal(1.0, labsEntryCardW / offMapObj21LabDarkW, precision: 4);

        var labDarkStats = harness.SimulateWholeRaids("laboratory_dark", raidCount: 15, tracked);
        Assert.Equal(0, labDarkStats.CappedWorldKeyContainerDrops);
        Assert.Equal(0, labDarkStats.Guardrails.SafeCommonRandomKeys);
        Assert.True(labDarkStats.TotalKeys > 0);
        Assert.Contains(labDarkStats.SpawnedKeys, static k => k.IsHomeMap);
        Assert.Equal(labDarkStats.TotalKeys, labDarkStats.TotalRarity.Total);
        Assert.DoesNotContain(labDarkStats.SpawnedKeys, k => blockedKeySet.Contains(k.TemplateId));

        var groundZeroStats = harness.SimulateWholeRaids("sandbox", raidCount: 15, tracked);
        Assert.Equal(0, groundZeroStats.Guardrails.SafeCommonRandomKeys);
        Assert.True(groundZeroStats.ContainerStats[BalanceConstants.GroundZeroLiftSafeTemplateId].TotalContainersSpawned > 0);
        Assert.DoesNotContain(groundZeroStats.SpawnedKeys, k => blockedKeySet.Contains(k.TemplateId));
        Assert.DoesNotContain(customsStats.SpawnedKeys, k => blockedKeySet.Contains(k.TemplateId));
        Assert.DoesNotContain(streetsStats.SpawnedKeys, k => blockedKeySet.Contains(k.TemplateId));

        Assert.DoesNotContain(
            harness.GeneratorLogEntries,
            e => e.Level == "Error" && !harness.IsVanillaMissingStaticsContainerError(e));
        Assert.DoesNotContain(
            harness.GeneratorLogEntries,
            static e => e.Message.Contains("composed key", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ContainerLootFeature_CachedStaticLootDetails_ShouldRemainIdempotentAcrossChangingSnapshotsAndCustomCounts()
    {
        var snapshot = SptDatabaseLoader.LoadSyntheticFixture();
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
        Assert.Equal(freshDuffleL1Raid1.ExpectedUltraRarePer100, cachedDuffleL1Raid1.ExpectedUltraRarePer100, precision: 6);

        level = 42;
        var cachedDuffleL42Raid2 = ContainerLootSimulator.ComputeAnalyticalMetrics(cachedCustomCtx, "bigmap", "Duffle", BalanceConstants.StandardDuffleBagTemplateId);
        var freshDuffleL42Raid2 = ContainerLootSimulator.ComputeAnalyticalMetrics(uncachedCustomCtx, "bigmap", "Duffle", BalanceConstants.StandardDuffleBagTemplateId);
        Assert.True(cachedDuffleL42Raid2.ExpectedUltraRarePer100 > cachedDuffleL1Raid1.ExpectedUltraRarePer100);
        Assert.Equal(freshDuffleL42Raid2.ExpectedKeysPer100Containers, cachedDuffleL42Raid2.ExpectedKeysPer100Containers, precision: 6);
        Assert.Equal(freshDuffleL42Raid2.ExpectedUltraRarePer100, cachedDuffleL42Raid2.ExpectedUltraRarePer100, precision: 6);

        level = 1;
        var cachedDuffleL1Raid3 = ContainerLootSimulator.ComputeAnalyticalMetrics(cachedCustomCtx, "bigmap", "Duffle", BalanceConstants.StandardDuffleBagTemplateId);
        Assert.Equal(freshDuffleL1Raid1.ExpectedKeysPer100Containers, cachedDuffleL1Raid3.ExpectedKeysPer100Containers, precision: 6);
        Assert.Equal(freshDuffleL1Raid1.ExpectedUltraRarePer100, cachedDuffleL1Raid3.ExpectedUltraRarePer100, precision: 6);
    }

    [Fact]
    public async Task ContainerLootFeature_CoupledTwoKeyNativeQuestFloors_ContainerMultipliers_CustomTargets_And38ItemSeasonalParity()
    {
        var snapshot = SptDatabaseLoader.LoadSyntheticFixture();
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

        // 3. 39-item SeasonalEventService parity: huge inactive seasonal ornament weight in pool is excluded from wNonKey
        var seasonalSvc = ContainerLootSimulator.CreateTestSeasonalEventService();
        HashSet<MongoId> inactiveSeasonal = seasonalSvc.GetInactiveSeasonalEventItems();
        Assert.Equal(39, inactiveSeasonal.Count);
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
        var snapshot = SptDatabaseLoader.LoadSyntheticFixture();
        int partyLevel = 22;
        bool ownAllKeys = true;
        FrozenSet<MongoId> allKeyIds = FrozenSet<MongoId>.Empty;

        Action<KeysInLootConfig> zeroOwnedCfg = cfg =>
        {
            cfg.EnableOwnedKeyDampening = true;
            cfg.OwnedKeyMultiplier = 0.0;
            cfg.ExemptKeycardsAndLimitedKeys = false;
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
            Template = SptDatabaseLoader.CreateSpawnpointTemplate(
                "synthetic_always_tpl",
                [
                    new SptLootItem
                    {
                        Id = new MongoId("670000000000000000000001"),
                        Template = sampleKey.Id,
                        ComposedKey = "ck_always_key"
                    }
                ],
                isAlwaysSpawn: true),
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
                cfg.ExemptKeycardsAndLimitedKeys = false;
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

        Assert.DoesNotContain(
            harness.GeneratorLogEntries,
            e => e.Level is "Warning" or "Error" && !harness.IsVanillaSeasonalEmptyPoolWarning(e));

        // 2. Flip RaidSnapshot to unowned keys on the SAME harness (with cached StaticLootDetails) -> loose & container keys recover cleanly.
        harness.ClearGeneratorLogs();
        ownAllKeys = false;
        var recoveredShoreline = harness.SimulateWholeRaids("shoreline", raidCount: 10, tracked);
        Assert.True(recoveredShoreline.AvgLooseCatalogKeysPerRaid > 0.5);
        var recoveredCustoms = harness.SimulateWholeRaids("bigmap", raidCount: 10, tracked);
        Assert.True(recoveredCustoms.ContainerStats[BalanceConstants.StandardDeadScavTemplateId].RandomKeysPer100SpawnedContainers > 5.0);
        Assert.DoesNotContain(
            harness.GeneratorLogEntries,
            e => e.Level is "Warning" or "Error" && !harness.IsVanillaSeasonalEmptyPoolWarning(e));
    }

    [Fact]
    public async Task ContainerAndLooseLoot_ConcurrentSharedCachedLazyLoad_ShouldNeverMutateBaselinesOrRaceAcrossThreads()
    {
        var snapshot = SptDatabaseLoader.LoadSyntheticFixture();
        FrozenSet<MongoId> allKeys = FrozenSet<MongoId>.Empty;
        int callCounter = 0;

        var ctx = await ContainerLootSimulator.ExecuteModInMemoryAsync(
            snapshot,
            "Balanced",
            cfg =>
            {
                cfg.EnableOwnedKeyDampening = true;
                cfg.OwnedKeyMultiplier = 0.0;
                cfg.ExemptKeycardsAndLimitedKeys = false;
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
        var snapshot = SptDatabaseLoader.LoadSyntheticFixture();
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
        var snapshot = SptDatabaseLoader.LoadSyntheticFixture();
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
        var snapshot = SptDatabaseLoader.LoadSyntheticFixture();
        var dorm308Id = new MongoId("5780cf942459777df90dcb72"); // 40-use standard key (dampenable)
        var nonKeyId = new MongoId("57347ca924597744596b4e71"); // GPU

        var ctx = await ContainerLootSimulator.ExecuteModInMemoryAsync(
            snapshot,
            "Balanced",
            cfg =>
            {
                cfg.EnableOwnedKeyDampening = true;
                cfg.OwnedKeyMultiplier = 0.50;
                cfg.ExemptKeycardsAndLimitedKeys = false;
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
                Template = SptDatabaseLoader.CreateSpawnpointTemplate(
                    locationId,
                    [
                        new SptLootItem { Id = new MongoId("aaaa00000000000000000001"), Template = nonKeyTpl, ComposedKey = "ck_nonkey" },
                        new SptLootItem { Id = new MongoId("aaaa00000000000000000002"), Template = keyTpl, ComposedKey = "ck_key" },
                    ],
                    isAlwaysSpawn: isAlwaysSpawn),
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
            ExemptKeycardsAndLimitedKeys = false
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
        var snapshot = SptDatabaseLoader.LoadSyntheticFixture();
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
            Template = SptDatabaseLoader.CreateSpawnpointTemplate(
                "non_key_gpu",
                [new SptLootItem { Id = new MongoId("bbbb00000000000000000001"), Template = gpuId, ComposedKey = "ck_gpu" }],
                isAlwaysSpawn: false),
            ItemDistribution = pureNonKeyDist
        };

        // Child item is a catalog key, but root item (ParentId == null) is non-key -> must also fast-skip without materializing ItemDistribution
        var childKeyNonRootSpot = new Spawnpoint
        {
            LocationId = "child_key_non_root",
            Probability = 0.05,
            Template = SptDatabaseLoader.CreateSpawnpointTemplate(
                "child_key_non_root",
                [
                    new SptLootItem { Id = new MongoId("bbbb00000000000000000002"), Template = gpuId, ComposedKey = "ck_rig" },
                    new SptLootItem { Id = new MongoId("bbbb00000000000000000003"), Template = dorm308Id, ParentId = "bbbb00000000000000000002", ComposedKey = "ck_rig" }
                ],
                isAlwaysSpawn: false),
            ItemDistribution = childOnlyKeyDist
        };

        var futureModdedKeySpot = new Spawnpoint
        {
            LocationId = "future_modded_key",
            Probability = 0.02,
            Template = SptDatabaseLoader.CreateSpawnpointTemplate(
                "future_modded_key",
                [new SptLootItem { Id = new MongoId("bbbb00000000000000000004"), Template = lateModdedKeyId, ComposedKey = "ck_late_key" }],
                isAlwaysSpawn: false),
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
        var snapshot = SptDatabaseLoader.LoadSyntheticFixture();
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
        Assert.Contains("Added 231 cataloged keys/keycards to Fence blacklist (231 cataloged total, 0 already blocked; banKeysFromFence: true).", stockFenceLog.Message, StringComparison.Ordinal);

        // Pre-populate 18 cataloged Keycard IDs into a fresh Fence.Blacklist to verify 213 + 18 = 231 reporting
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
        Assert.Contains("Added 213 cataloged keys/keycards to Fence blacklist (231 cataloged total, 18 already blocked; banKeysFromFence: true).", preBlockedFenceLog.Message, StringComparison.Ordinal);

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
        var ultraRareNestedKeyId = new MongoId("660000000000000000000004");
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
            [ultraRareNestedKeyId] = new(
                ultraRareNestedKeyId, "Nested Marked Key", KeyKind.Key, KeyRarity.UltraRare, 10,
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
            SptDatabaseLoader.CreateSpawnpointTemplate(
                "static_weapon_1",
                [new SptLootItem { Id = new MongoId("770000000000000000000010"), Template = commonHomeKeyId }],
                isContainer: false),
            // Jacket: 1 non-key + 1 home random Common + 1 forced Rare + 1 nested UltraRare
            SptDatabaseLoader.CreateSpawnpointTemplate(
                "jacket_1",
                [
                    new SptLootItem { Id = jacketRoot, Template = BalanceConstants.StandardJacketTemplateId },
                    new SptLootItem { Id = new MongoId("770000000000000000000011"), Template = nonKeyItemId, ParentId = jacketRoot.ToString(), SlotId = "main" },
                    new SptLootItem { Id = new MongoId("770000000000000000000012"), Template = commonHomeKeyId, ParentId = jacketRoot.ToString(), SlotId = "main" },
                    new SptLootItem { Id = new MongoId("770000000000000000000013"), Template = rareOffMapKeyId, ParentId = jacketRoot.ToString(), SlotId = "main" },
                    new SptLootItem { Id = jacketNestedBag, Template = nonKeyItemId, ParentId = jacketRoot.ToString(), SlotId = "main" },
                    new SptLootItem { Id = new MongoId("770000000000000000000014"), Template = ultraRareNestedKeyId, ParentId = jacketNestedBag.ToString(), SlotId = "main" },
                ],
                isContainer: true),
            // Safe: 1 random Rare (off-map) + 1 random Common (SafeCommon guardrail hit, home-map) + 1 random Keycard (IsMapEntryKey -> off-map)
            SptDatabaseLoader.CreateSpawnpointTemplate(
                "safe_1",
                [
                    new SptLootItem { Id = safeRoot, Template = BalanceConstants.StandardSafeTemplateId },
                    new SptLootItem { Id = new MongoId("770000000000000000000021"), Template = rareOffMapKeyId, ParentId = safeRoot.ToString(), SlotId = "main" },
                    new SptLootItem { Id = new MongoId("770000000000000000000022"), Template = commonHomeKeyId, ParentId = safeRoot.ToString(), SlotId = "main" },
                    new SptLootItem { Id = new MongoId("770000000000000000000023"), Template = keycardEntryId, ParentId = safeRoot.ToString(), SlotId = "main" },
                ],
                isContainer: true),
            // Streets SafeBank (OtherStatic): 1 direct capped world key + 1 nested rare key -> 2 SafeBank hits, 1 cap=1 container drop, 1 map cap hit
            SptDatabaseLoader.CreateSpawnpointTemplate(
                "safebank_1",
                [
                    new SptLootItem { Id = safeBankRoot, Template = BalanceConstants.ExcludedCashOnlyTellerSafeBankId },
                    new SptLootItem { Id = new MongoId("770000000000000000000031"), Template = cappedWorldKeyId, ParentId = safeBankRoot.ToString(), SlotId = "main" },
                    new SptLootItem { Id = safeBankSub, Template = nonKeyItemId, ParentId = safeBankRoot.ToString(), SlotId = "main" },
                    new SptLootItem { Id = new MongoId("770000000000000000000032"), Template = rareOffMapKeyId, ParentId = safeBankSub.ToString(), SlotId = "main" },
                ],
                isContainer: true),
            // Custom container target: 1 off-map SuperRare random key
            SptDatabaseLoader.CreateSpawnpointTemplate(
                "custom_1",
                [
                    new SptLootItem { Id = customRoot, Template = customContainerId },
                    new SptLootItem { Id = new MongoId("770000000000000000000041"), Template = superRareOffMapKeyId, ParentId = customRoot.ToString(), SlotId = "main" },
                ],
                isContainer: true),
            // Loose guaranteed/forced keycard (cataloged)
            SptDatabaseLoader.CreateSpawnpointTemplate(
                "loose_guar_1",
                [new SptLootItem { Id = new MongoId("770000000000000000000051"), Template = keycardEntryId }],
                isContainer: false),
            // Loose rolled uncataloged key -> Common bucket, "uncataloged" label, NOT counted in AvgLooseCatalogKeysPerRaid
            SptDatabaseLoader.CreateSpawnpointTemplate(
                "loose_rolled_1",
                [new SptLootItem { Id = new MongoId("770000000000000000000052"), Template = uncatalogedKeyId }],
                isContainer: false),
            // Loose non-key point
            SptDatabaseLoader.CreateSpawnpointTemplate(
                "loose_other_1",
                [new SptLootItem { Id = new MongoId("770000000000000000000053"), Template = nonKeyItemId }],
                isContainer: false)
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
        Assert.Equal(new RealRaidRarityBreakdown(Common: 3, Rare: 4, SuperRare: 1, UltraRare: 1, Keycard: 2), stats.TotalRarity);
        Assert.Equal(new RealRaidRarityBreakdown(Common: 2, Rare: 4, SuperRare: 1, UltraRare: 1, Keycard: 1), stats.ContainerRarity);
        Assert.Equal(new RealRaidRarityBreakdown(Common: 2, Rare: 2, SuperRare: 1, UltraRare: 0, Keycard: 1), stats.ContainerRandomRarity);
        Assert.Equal(new RealRaidRarityBreakdown(Common: 0, Rare: 1, SuperRare: 0, UltraRare: 0, Keycard: 0), stats.ContainerForcedRarity);
        Assert.Equal(new RealRaidRarityBreakdown(Common: 0, Rare: 1, SuperRare: 0, UltraRare: 1, Keycard: 0), stats.NestedContainerRarity);
        Assert.Equal(new RealRaidRarityBreakdown(Common: 1, Rare: 0, SuperRare: 0, UltraRare: 0, Keycard: 1), stats.Loose.AllRarity);
        Assert.Equal(new RealRaidRarityBreakdown(Common: 0, Rare: 0, SuperRare: 0, UltraRare: 0, Keycard: 1), stats.Loose.GuarRarity);
        Assert.Equal(new RealRaidRarityBreakdown(Common: 1, Rare: 0, SuperRare: 0, UltraRare: 0, Keycard: 0), stats.Loose.RolledRarity);

        // Loose stats
        Assert.Equal(3, stats.Loose.SpawnedPoints);
        Assert.Equal(1, stats.Loose.GuarKeys);
        Assert.Equal(1, stats.Loose.RolledKeys);
        Assert.Equal(2, stats.Loose.TotalLooseKeys);
        Assert.Equal(1, stats.Loose.CapHits);

        // Family stats
        Assert.Equal(new RealRaidRarityBreakdown(Common: 1, Rare: 0, SuperRare: 0, UltraRare: 0, Keycard: 0), stats.FamilyStats["Jacket"].RandomRarity);
        Assert.Equal(new RealRaidRarityBreakdown(Common: 0, Rare: 1, SuperRare: 0, UltraRare: 0, Keycard: 0), stats.FamilyStats["Jacket"].ForcedRarity);
        Assert.Equal(new RealRaidRarityBreakdown(Common: 1, Rare: 1, SuperRare: 0, UltraRare: 0, Keycard: 1), stats.FamilyStats["Safe"].RandomRarity);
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
    public async Task ManiacPreset_ShouldHitClassic170TargetsWithUnclampedS0_Preserve91To101PercentBarterLoot_EmitKeycardAndUltraRareShares_AndRespectS095SafetyCeiling()
    {
        var snapshot = SptDatabaseLoader.LoadSyntheticFixture();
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
        Assert.Equal(5.17, woodsScav.ExpectedTotalItemsPerContainer, precision: 4);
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
        Assert.InRange(mcScavNonKeyRatio, 0.88, 0.98); // ~95-96% Monte Carlo 5x5 Scav non-key loot kept

        double drawerNonKeyShare = NonKeyPerContainer(streetsDrawer) / streetsDrawer.ExpectedTotalItemsPerContainer;
        double safeNonKeyShare = NonKeyPerContainer(woodsSafe) / woodsSafe.ExpectedTotalItemsPerContainer;
        Assert.InRange(drawerNonKeyShare, 0.94, 0.96); // ~94.5% Drawer items stay non-key
        Assert.InRange(safeNonKeyShare, 0.96, 0.985);  // ~97.3% Safe items stay valuables/cash

        // 3. ~4.65% non-Safe keycard share (including UltraRare Colored/Storage cards) & ~4% UltraRare mechanical key share
        var neutralManiac = await ContainerLootSimulator.ExecuteModInMemoryAsync(
            snapshot,
            "Maniac",
            configure: static cfg => cfg.EnableHomeMapBoost = false);
        var neutralJacketPool = neutralManiac.Environment.LocationTable.Woods!.StaticLoot!.Value![BalanceConstants.StandardJacketTemplateId].ItemDistribution!;
        double totalKeyPoolW = 0.0;
        double keycardPoolW = 0.0;
        double ultraRareCardPoolW = 0.0;
        double ultraRareMechKeyPoolW = 0.0;
        foreach (ItemDistribution d in neutralJacketPool)
        {
            if (neutralManiac.KeyCatalog.ById.TryGetValue(d.Tpl, out KeyDescriptor? kd))
            {
                double w = d.RelativeProbability ?? 0f;
                totalKeyPoolW += w;
                if (kd.Kind == KeyKind.Keycard)
                {
                    keycardPoolW += w;
                    if (kd.Rarity == KeyRarity.UltraRare)
                    {
                        ultraRareCardPoolW += w;
                    }
                }
                else if (kd.Rarity == KeyRarity.UltraRare)
                {
                    ultraRareMechKeyPoolW += w;
                }
            }
        }

        Assert.True(ultraRareCardPoolW > 0.0, "Maniac non-Safe containers must include UltraRare Colored/Storage Keycards.");
        Assert.InRange(keycardPoolW / totalKeyPoolW, 0.059, 0.065);    // ~6.21% keycard share across 18 SPT 5.0 keycards
        Assert.InRange(ultraRareMechKeyPoolW / totalKeyPoolW, 0.035, 0.045); // ~3.90% UltraRare mechanical key share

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

    [Fact]
    public async Task ContainerLoot_PerKeyOverrides_ShouldApplyPostM1WithoutClutterInflation_ScaleBeyond15x_Enforce095SlotShare_AndHonorUnknownKeyFloor()
    {
        var snapshot = SptDatabaseLoader.LoadSyntheticFixture();
        var dorm314Id = new MongoId("5780cf7f2459777de4559322");
        var unknownKeyId = new MongoId("593962ca86f774068014d9af");

        // 1. Baseline vs banning all 206 non-UltraRare keys: KeyCatalog stays 231, Stage 1/2 M1 stays invariant,
        //    and unboosted Dorm 314 raw weight relative to non-key items does NOT inflate by 147.5x!
        var baseCtx = await ContainerLootSimulator.ExecuteModInMemoryAsync(snapshot, "Balanced");
        Assert.Equal(231, baseCtx.KeyCatalog.Keys.Count);

        string[] nonUltraRareIds = baseCtx.KeyCatalog.Keys
            .Where(static k => k.Rarity != KeyRarity.UltraRare)
            .Select(static k => k.Id.ToString())
            .ToArray();
        Assert.Equal(206, nonUltraRareIds.Length);

        var clutterBannedCtx = await ContainerLootSimulator.ExecuteModInMemoryAsync(
            snapshot,
            "Balanced",
            cfg => cfg.ExcludedKeys = [.. nonUltraRareIds]);

        // Catalog stays unfiltered (231) so PartitionBaselinePool, Flea/Fence blacklists, and receipts remain intact
        Assert.Equal(231, clutterBannedCtx.KeyCatalog.Keys.Count);

        ItemDistribution[] baseWoodsJacket = baseCtx.Environment.LocationTable.Woods!.StaticLoot!.Value![BalanceConstants.StandardJacketTemplateId].ItemDistribution!.ToArray();
        ItemDistribution[] bannedWoodsJacket = clutterBannedCtx.Environment.LocationTable.Woods!.StaticLoot!.Value![BalanceConstants.StandardJacketTemplateId].ItemDistribution!.ToArray();

        Assert.DoesNotContain(
            bannedWoodsJacket,
            d => clutterBannedCtx.KeyCatalog.ById.TryGetValue(d.Tpl, out KeyDescriptor? kd) && kd.Rarity != KeyRarity.UltraRare);

        float baseDorm314Weight = Assert.Single(baseWoodsJacket, d => d.Tpl == dorm314Id).RelativeProbability!.Value;
        float bannedDorm314Weight = Assert.Single(bannedWoodsJacket, d => d.Tpl == dorm314Id).RelativeProbability!.Value;
        Assert.Equal(baseDorm314Weight, bannedDorm314Weight, precision: 3);

        var baseMetrics = ContainerLootSimulator.ComputeAnalyticalMetrics(baseCtx, "woods", "Jacket", BalanceConstants.StandardJacketTemplateId);
        var bannedMetrics = ContainerLootSimulator.ComputeAnalyticalMetrics(clutterBannedCtx, "woods", "Jacket", BalanceConstants.StandardJacketTemplateId);
        Assert.InRange(bannedMetrics.ExpectedUltraRarePer100 / baseMetrics.ExpectedUltraRarePer100, 1.0, 1.25); // ~1.17x from fewer total key draws, NEVER 147x!

        // Also verify !anyFilterActive branch (Maniac with Quest=OFF & Owned=OFF) honors excludedKeys & keyMultipliers with 0 ClampHits
        var noFilterCtx = await ContainerLootSimulator.ExecuteModInMemoryAsync(
            snapshot,
            "Maniac",
            cfg =>
            {
                cfg.EnableQuestKeyBoost = false;
                cfg.EnableOwnedKeyDampening = false;
                cfg.ExcludedKeys = [unknownKeyId.ToString()];
                cfg.KeyMultipliers = new Dictionary<string, double?> { [dorm314Id.ToString()] = 4.0 };
            });
        ItemDistribution[] noFilterWoodsJacket = noFilterCtx.Environment.LocationTable.Woods!.StaticLoot!.Value![BalanceConstants.StandardJacketTemplateId].ItemDistribution!.ToArray();
        Assert.DoesNotContain(noFilterWoodsJacket, d => d.Tpl == unknownKeyId);

        // 2. Per-key multiplier applies OUTSIDE MaxCombinedKeyMultiplier (15x clamps smart rules only; excluded keys record 0 ClampHits)
        var dorm206Id = new MongoId("5780cfa52459777dfb276eb1");
        MongoId aquariusQuestId = baseCtx.KeyCatalog.ById[dorm206Id].QuestIds.First();
        var questSnap = new RaidSnapshot(
            "woods",
            PartyLevel: 42,
            [new PlayerRaidState(42, FrozenSet.Create(aquariusQuestId), FrozenSet<MongoId>.Empty)]);

        ResolvedSettings excludedQuestSettings = ConfigLoader.Resolve(new KeysInLootConfig
        {
            Preset = "Balanced",
            MaxCombinedKeyMultiplier = 2.0,
            QuestKeyBoostMultiplier = 10.0,
            ExcludedKeys = [dorm206Id.ToString()]
        });
        ContainerWeightResult excludedQuestRes = baseCtx.WeightPipeline.EvaluateContainer(
            baseCtx.KeyCatalog.Keys,
            ContainerFamily.Jacket,
            questSnap,
            excludedQuestSettings);
        Assert.Equal(0, excludedQuestRes.ClampHits); // Excluded key must not register ClampHits!

        ResolvedSettings boostedSettings = ConfigLoader.Resolve(new KeysInLootConfig
        {
            Preset = "Balanced",
            MaxCombinedKeyMultiplier = 2.0,
            QuestKeyBoostMultiplier = 10.0,
            KeyMultipliers = new Dictionary<string, double?> { [dorm206Id.ToString()] = 50.0 }
        });
        ContainerWeightResult boostedRes = baseCtx.WeightPipeline.EvaluateContainer(
            baseCtx.KeyCatalog.Keys,
            ContainerFamily.Jacket,
            questSnap,
            boostedSettings);
        Assert.Equal(1, boostedRes.ClampHits);
        int dorm206Idx = baseCtx.KeyCatalog.Keys.ToList().FindIndex(k => k.Id == dorm206Id);
        ContainerWeightResult neutralQuestRes = baseCtx.WeightPipeline.EvaluateContainer(
            baseCtx.KeyCatalog.Keys,
            ContainerFamily.Jacket,
            new RaidSnapshot("woods", PartyLevel: 42, [new PlayerRaidState(42, FrozenSet<MongoId>.Empty, FrozenSet<MongoId>.Empty)]),
            ConfigLoader.Resolve(new KeysInLootConfig { Preset = "Balanced" }));
        // Smart stack (10.0) clamped to 2.0, then multiplied by 50.0 outside clamp -> exact 100.0x!
        Assert.Equal(100.0, boostedRes.FinalWeights[dorm206Idx] / neutralQuestRes.FinalWeights[dorm206Idx], precision: 6);

        // 3. Post-Stage-3 0.95 container slot-share guard: extreme 1000x boosts never wipe out all non-key barter loot
        Dictionary<string, double?> extremeBoosts = baseCtx.KeyCatalog.Keys
            .Where(static k => k.Rarity == KeyRarity.Common)
            .Take(25)
            .ToDictionary(static k => k.Id.ToString(), static _ => (double?)1000.0);
        KeyDescriptor boostedSample = baseCtx.KeyCatalog.Keys.First(static k => k.Rarity == KeyRarity.Common);
        KeyDescriptor unboostedSample = baseCtx.KeyCatalog.Keys.Where(static k => k.Rarity == KeyRarity.Common).Skip(30).First();

        var extremeBoostCtx = await ContainerLootSimulator.ExecuteModInMemoryAsync(
            snapshot,
            "Maniac",
            cfg =>
            {
                cfg.EnableHomeMapBoost = false;
                cfg.KeyMultipliers = extremeBoosts;
            });
        var guardedJacket = ContainerLootSimulator.ComputeAnalyticalMetrics(
            extremeBoostCtx,
            "woods",
            "Jacket",
            BalanceConstants.StandardJacketTemplateId);
        double guardedKeyShare = guardedJacket.TotalKeyAndKeycardWeight / guardedJacket.TotalPoolWeight;
        Assert.Equal(BalanceConstants.MaxContainerPerSlotKeyShare, guardedKeyShare, precision: 4); // 95% ceiling, >= 5% barter loot kept!

        ItemDistribution[] guardedItems = extremeBoostCtx.Environment.LocationTable.Woods!.StaticLoot!.Value![BalanceConstants.StandardJacketTemplateId].ItemDistribution!.ToArray();
        double wBoosted = Assert.Single(guardedItems, d => d.Tpl == boostedSample.Id).RelativeProbability!.Value;
        double wUnboosted = Assert.Single(guardedItems, d => d.Tpl == unboostedSample.Id).RelativeProbability!.Value;
        Assert.InRange(wBoosted / wUnboosted, 999.0, 1001.0); // Proportional downscaling preserves exact 1000:1 relative odds!

        // 4. Unknown key (593962ca86f774068014d9af) native quest floor on Customs Dead Scav:
        //    excludedKeys / 0.0 skips floor completely; 0 < userMult < 1 scales effectiveShare = vanillaShare * userMult smoothly (even < 1%!).
        var baselineZeroDeadScavCtx = await ContainerLootSimulator.ExecuteModInMemoryAsync(
            snapshot,
            "Balanced",
            cfg => cfg.SpawnWeightMultiplier = 0.0,
            mapId => new RaidSnapshot(mapId, 10, [new PlayerRaidState(10, FrozenSet<MongoId>.Empty, FrozenSet<MongoId>.Empty)]));
        ItemDistribution[] baseDsItems = baselineZeroDeadScavCtx.Environment.LocationTable.Bigmap!.StaticLoot!.Value![BalanceConstants.StandardDeadScavTemplateId].ItemDistribution!.ToArray();
        double baseUnknownShare = Assert.Single(baseDsItems, d => d.Tpl == unknownKeyId).RelativeProbability!.Value
                                  / baseDsItems.Sum(static d => (double)(d.RelativeProbability ?? 0f));
        Assert.InRange(baseUnknownShare, 0.0518, 0.0521); // ~5.193%

        foreach (Action<KeysInLootConfig> excludeUnknown in new Action<KeysInLootConfig>[]
                 {
                     cfg => { cfg.SpawnWeightMultiplier = 0.0; cfg.ExcludedKeys = [unknownKeyId.ToString()]; },
                     cfg => { cfg.SpawnWeightMultiplier = 0.0; cfg.KeyMultipliers = new Dictionary<string, double?> { [unknownKeyId.ToString()] = 0.0 }; }
                 })
        {
            var exclUnknownCtx = await ContainerLootSimulator.ExecuteModInMemoryAsync(
                snapshot,
                "Balanced",
                excludeUnknown,
                mapId => new RaidSnapshot(mapId, 10, [new PlayerRaidState(10, FrozenSet<MongoId>.Empty, FrozenSet<MongoId>.Empty)]));
            ItemDistribution[] exclDsItems = exclUnknownCtx.Environment.LocationTable.Bigmap!.StaticLoot!.Value![BalanceConstants.StandardDeadScavTemplateId].ItemDistribution!.ToArray();
            Assert.DoesNotContain(exclDsItems, d => d.Tpl == unknownKeyId);
        }

        foreach (double subOneMult in new[] { 0.50, 0.10 })
        {
            bool ownsUnknown = false;
            var dampUnknownCtx = await ContainerLootSimulator.ExecuteModInMemoryAsync(
                snapshot,
                "Balanced",
                cfg =>
                {
                    cfg.SpawnWeightMultiplier = 0.0;
                    cfg.KeyMultipliers = new Dictionary<string, double?> { [unknownKeyId.ToString()] = subOneMult };
                },
                mapId => new RaidSnapshot(
                    mapId,
                    10,
                    [new PlayerRaidState(10, FrozenSet<MongoId>.Empty, ownsUnknown ? FrozenSet.Create(unknownKeyId) : FrozenSet<MongoId>.Empty)]));

            ItemDistribution[] dampDsItems = dampUnknownCtx.Environment.LocationTable.Bigmap!.StaticLoot!.Value![BalanceConstants.StandardDeadScavTemplateId].ItemDistribution!.ToArray();
            double dampUnknownShare = Assert.Single(dampDsItems, d => d.Tpl == unknownKeyId).RelativeProbability!.Value
                                      / dampDsItems.Sum(static d => (double)(d.RelativeProbability ?? 0f));
            Assert.Equal(baseUnknownShare * subOneMult, dampUnknownShare, precision: 5);

            // Once owned, floor releases completely
            ownsUnknown = true;
            ItemDistribution[] ownedDsItems = dampUnknownCtx.Environment.LocationTable.Bigmap!.StaticLoot!.Value![BalanceConstants.StandardDeadScavTemplateId].ItemDistribution!.ToArray();
            Assert.DoesNotContain(ownedDsItems, d => d.Tpl == unknownKeyId);
        }
    }

    [Fact]
    public async Task LooseLoot_PerKeyOverrides_ShouldZeroNonGuaranteedPureAndMixed_PreserveGuaranteed_ScalePureAndMultiKeyMixed_AndRespectBoostOffGate()
    {
        var snapshot = SptDatabaseLoader.LoadSyntheticFixture();
        var dorm314Id = new MongoId("5780cf7f2459777de4559322");
        var dorm206Id = new MongoId("5780cfa52459777dfb276eb1");
        var unknownKeyId = new MongoId("593962ca86f774068014d9af");
        var gpuId = new MongoId("57347ca924597744596b4e71");

        var ctx = await ContainerLootSimulator.ExecuteModInMemoryAsync(snapshot, "Balanced");
        KeyDescriptor dorm206Desc = ctx.KeyCatalog.ById[dorm206Id];
        MongoId aquariusQuestId = dorm206Desc.QuestIds.First();

        // 1. EvaluateLooseMultiplier short-circuits excluded keys with wasClamped = false and applies user mult outside MaxCombinedKeyMultiplier
        var questSnap = new RaidSnapshot(
            "bigmap",
            PartyLevel: 42,
            [new PlayerRaidState(42, FrozenSet.Create(aquariusQuestId), FrozenSet<MongoId>.Empty)]);

        ResolvedSettings exclLooseSettings = ConfigLoader.Resolve(new KeysInLootConfig
        {
            Preset = "Balanced",
            MaxCombinedKeyMultiplier = 2.0,
            QuestKeyBoostMultiplier = 10.0,
            ExcludedKeys = [dorm206Id.ToString()]
        });
        Assert.Equal(0.0, ctx.WeightPipeline.EvaluateLooseMultiplier(dorm206Desc, questSnap, exclLooseSettings, out bool exclWasClamped));
        Assert.False(exclWasClamped);

        ResolvedSettings boostLooseSettings = ConfigLoader.Resolve(new KeysInLootConfig
        {
            Preset = "Balanced",
            MaxCombinedKeyMultiplier = 2.0,
            QuestKeyBoostMultiplier = 10.0,
            KeyMultipliers = new Dictionary<string, double?> { [dorm206Id.ToString()] = 25.0 }
        });
        Assert.Equal(50.0, ctx.WeightPipeline.EvaluateLooseMultiplier(dorm206Desc, questSnap, boostLooseSettings, out bool boostWasClamped), precision: 6);
        Assert.True(boostWasClamped); // Smart rule 10.0 > 2.0 was clamped, then * 25.0 = 50.0

        // 2. Pure, Guaranteed, Single-Key Mixed, Multi-Key Mixed, and Zero-NonKey Mixed behavior
        var syntheticLoose = new LooseLoot
        {
            SpawnpointCount = new SpawnpointCount { Mean = 5.0, Std = 0.0 },
            SpawnpointsForced =
            [
                new Spawnpoint
                {
                    LocationId = "forced_spawnpoint_excl",
                    Probability = 1.0,
                    Template = SptDatabaseLoader.CreateSpawnpointTemplate(
                        "forced_tpl",
                        [new SptLootItem { Id = new MongoId("680000000000000000000001"), ComposedKey = "ck_f", Template = unknownKeyId }]),
                    ItemDistribution = [new LooseLootItemDistribution { ComposedKey = new ComposedKey { Key = "ck_f" }, RelativeProbability = 1.0 }]
                }
            ],
            Spawnpoints =
            [
                // (a) Non-guaranteed Pure excluded -> omitted
                new Spawnpoint
                {
                    LocationId = "pure_excl",
                    Probability = 0.05,
                    Template = SptDatabaseLoader.CreateSpawnpointTemplate(
                        "pure_excl",
                        [new SptLootItem { Id = new MongoId("680000000000000000000002"), ComposedKey = "ck_pe", Template = unknownKeyId }],
                        isAlwaysSpawn: false),
                    ItemDistribution = [new LooseLootItemDistribution { ComposedKey = new ComposedKey { Key = "ck_pe" }, RelativeProbability = 3.0 }]
                },
                // (b) Guaranteed Pure (IsAlwaysSpawn=true, Prob=0.30) excluded -> preserved with restored baseline weight
                new Spawnpoint
                {
                    LocationId = "pure_always_excl",
                    Probability = 0.30,
                    Template = SptDatabaseLoader.CreateSpawnpointTemplate(
                        "pure_always_excl",
                        [new SptLootItem { Id = new MongoId("680000000000000000000003"), ComposedKey = "ck_pa", Template = unknownKeyId }],
                        isAlwaysSpawn: true),
                    ItemDistribution = [new LooseLootItemDistribution { ComposedKey = new ComposedKey { Key = "ck_pa" }, RelativeProbability = 7.0 }]
                },
                // (c) Guaranteed Pure (IsAlwaysSpawn=false, Prob=1.0) excluded -> preserved
                new Spawnpoint
                {
                    LocationId = "pure_prob1_excl",
                    Probability = 1.0,
                    Template = SptDatabaseLoader.CreateSpawnpointTemplate(
                        "pure_prob1_excl",
                        [new SptLootItem { Id = new MongoId("680000000000000000000004"), ComposedKey = "ck_p1", Template = unknownKeyId }],
                        isAlwaysSpawn: false),
                    ItemDistribution = [new LooseLootItemDistribution { ComposedKey = new ComposedKey { Key = "ck_p1" }, RelativeProbability = 4.0 }]
                },
                // (d) Non-guaranteed Pure boosted (dorm206 at 10x, baseProb=0.01, LooseKeyMultiplier=4.0 -> m=40.0, cap=0.15)
                new Spawnpoint
                {
                    LocationId = "pure_boosted",
                    Probability = 0.01,
                    Template = SptDatabaseLoader.CreateSpawnpointTemplate(
                        "pure_boosted",
                        [new SptLootItem { Id = new MongoId("680000000000000000000005"), ComposedKey = "ck_pb", Template = dorm206Id }],
                        isAlwaysSpawn: false),
                    ItemDistribution = [new LooseLootItemDistribution { ComposedKey = new ComposedKey { Key = "ck_pb" }, RelativeProbability = 1.0 }]
                },
                // (e) Mixed with excluded key + GPU -> retained, key RelProb = 0, GPU 100% preserved
                new Spawnpoint
                {
                    LocationId = "mixed_excl_gpu",
                    Probability = 0.20,
                    Template = SptDatabaseLoader.CreateSpawnpointTemplate(
                        "mixed_excl_gpu",
                        [
                            new SptLootItem { Id = new MongoId("680000000000000000000006"), ComposedKey = "ck_mek", Template = unknownKeyId },
                            new SptLootItem { Id = new MongoId("680000000000000000000007"), ComposedKey = "ck_meg", Template = gpuId }
                        ],
                        isAlwaysSpawn: false),
                    ItemDistribution =
                    [
                        new LooseLootItemDistribution { ComposedKey = new ComposedKey { Key = "ck_mek" }, RelativeProbability = 20.0 },
                        new LooseLootItemDistribution { ComposedKey = new ComposedKey { Key = "ck_meg" }, RelativeProbability = 80.0 }
                    ]
                },
                // (f) Single-key Mixed boosted (dorm206 at 10x + GPU) -> stays 1.0x (20 / 80 preserved)
                new Spawnpoint
                {
                    LocationId = "mixed_single_boost",
                    Probability = 0.20,
                    Template = SptDatabaseLoader.CreateSpawnpointTemplate(
                        "mixed_single_boost",
                        [
                            new SptLootItem { Id = new MongoId("680000000000000000000008"), ComposedKey = "ck_msk", Template = dorm206Id },
                            new SptLootItem { Id = new MongoId("680000000000000000000009"), ComposedKey = "ck_msg", Template = gpuId }
                        ],
                        isAlwaysSpawn: false),
                    ItemDistribution =
                    [
                        new LooseLootItemDistribution { ComposedKey = new ComposedKey { Key = "ck_msk" }, RelativeProbability = 20.0 },
                        new LooseLootItemDistribution { ComposedKey = new ComposedKey { Key = "ck_msg" }, RelativeProbability = 80.0 }
                    ]
                },
                // (g) Multi-key Mixed boosted (dorm206 at 10x, dorm314 at 1x, + GPU) -> total key mass stays 20.0, intra-key shifts 10:1!
                new Spawnpoint
                {
                    LocationId = "mixed_multi_boost",
                    Probability = 0.20,
                    Template = SptDatabaseLoader.CreateSpawnpointTemplate(
                        "mixed_multi_boost",
                        [
                            new SptLootItem { Id = new MongoId("68000000000000000000000a"), ComposedKey = "ck_mm1", Template = dorm206Id },
                            new SptLootItem { Id = new MongoId("68000000000000000000000b"), ComposedKey = "ck_mm2", Template = dorm314Id },
                            new SptLootItem { Id = new MongoId("68000000000000000000000c"), ComposedKey = "ck_mmg", Template = gpuId }
                        ],
                        isAlwaysSpawn: false),
                    ItemDistribution =
                    [
                        new LooseLootItemDistribution { ComposedKey = new ComposedKey { Key = "ck_mm1" }, RelativeProbability = 10.0 },
                        new LooseLootItemDistribution { ComposedKey = new ComposedKey { Key = "ck_mm2" }, RelativeProbability = 10.0 },
                        new LooseLootItemDistribution { ComposedKey = new ComposedKey { Key = "ck_mmg" }, RelativeProbability = 80.0 }
                    ]
                }
            ]
        };

        var neutralSnap = new RaidSnapshot("bigmap", PartyLevel: 22, [new PlayerRaidState(22, FrozenSet<MongoId>.Empty, FrozenSet<MongoId>.Empty)]);
        ResolvedSettings overrideSettings = ConfigLoader.Resolve(new KeysInLootConfig
        {
            Preset = "Balanced",
            EnableLevelScaling = false,
            ExcludedKeys = [unknownKeyId.ToString()],
            KeyMultipliers = new Dictionary<string, double?> { [dorm206Id.ToString()] = 10.0 }
        });

        LooseLoot transformed = ctx.LooseLootFeature.BuildTransformedLooseLoot(syntheticLoose, neutralSnap, overrideSettings);
        Assert.Single(transformed.SpawnpointsForced!); // SpawnpointsForced preserved untouched

        Spawnpoint[] retained = transformed.Spawnpoints!.ToArray();
        Assert.DoesNotContain(retained, static sp => sp.LocationId == "pure_excl");

        Spawnpoint alwaysSpot = Assert.Single(retained, static sp => sp.LocationId == "pure_always_excl");
        Assert.Equal(0.30, alwaysSpot.Probability!.Value, precision: 9);
        Assert.Equal(7.0, alwaysSpot.ItemDistribution!.Single().RelativeProbability!.Value, precision: 9);

        Spawnpoint prob1Spot = Assert.Single(retained, static sp => sp.LocationId == "pure_prob1_excl");
        Assert.Equal(1.0, prob1Spot.Probability!.Value, precision: 9);
        Assert.Equal(4.0, prob1Spot.ItemDistribution!.Single().RelativeProbability!.Value, precision: 9);

        Spawnpoint boostedPure = Assert.Single(retained, static sp => sp.LocationId == "pure_boosted");
        double expectedPureProb = LooseLootFeature.ComputeSaturatedLooseProbability(0.01, 4.0 * 10.0, 0.15);
        Assert.Equal(expectedPureProb, boostedPure.Probability!.Value, precision: 9);

        Spawnpoint mixedExcl = Assert.Single(retained, static sp => sp.LocationId == "mixed_excl_gpu");
        Assert.Equal(0.20, mixedExcl.Probability!.Value, precision: 9);
        LooseLootItemDistribution[] mixedExclDists = mixedExcl.ItemDistribution!.ToArray();
        Assert.Equal(0.0, mixedExclDists[0].RelativeProbability!.Value, precision: 9);
        Assert.Equal(80.0, mixedExclDists[1].RelativeProbability!.Value, precision: 9);

        Spawnpoint mixedSingle = Assert.Single(retained, static sp => sp.LocationId == "mixed_single_boost");
        LooseLootItemDistribution[] mixedSingleDists = mixedSingle.ItemDistribution!.ToArray();
        Assert.Equal(20.0, mixedSingleDists[0].RelativeProbability!.Value, precision: 9);
        Assert.Equal(80.0, mixedSingleDists[1].RelativeProbability!.Value, precision: 9);

        Spawnpoint mixedMulti = Assert.Single(retained, static sp => sp.LocationId == "mixed_multi_boost");
        LooseLootItemDistribution[] mixedMultiDists = mixedMulti.ItemDistribution!.ToArray();
        Assert.Equal(20.0, mixedMultiDists[0].RelativeProbability!.Value + mixedMultiDists[1].RelativeProbability!.Value, precision: 9);
        Assert.Equal(10.0, mixedMultiDists[0].RelativeProbability!.Value / mixedMultiDists[1].RelativeProbability!.Value, precision: 6);
        Assert.Equal(80.0, mixedMultiDists[2].RelativeProbability!.Value, precision: 9);

        // 3. enableLooseKeyBoost: false remains a strict zero-touch loose-loot gate even when overrides are configured
        ResolvedSettings boostOffSettings = ConfigLoader.Resolve(new KeysInLootConfig
        {
            Preset = "Balanced",
            EnableLooseKeyBoost = false,
            ExcludedKeys = [unknownKeyId.ToString()],
            KeyMultipliers = new Dictionary<string, double?> { [dorm206Id.ToString()] = 10.0 }
        });
        LooseLoot untouched = ctx.LooseLootFeature.BuildTransformedLooseLoot(syntheticLoose, neutralSnap, boostOffSettings);
        Assert.Same(syntheticLoose, untouched);
    }

    [SptDataFact]
    public async Task LiveSptData_PerKeyOverrideWholeRaidMatrix_ShouldEnforceRemovalSubOneBoostMaxAndSpecialKeyInvariantsAcrossFiveMaps()
    {
        string sptDataPath = Environment.GetEnvironmentVariable("SPT_DATA_PATH")!;
        Assert.False(string.IsNullOrWhiteSpace(sptDataPath));
        Assert.True(Directory.Exists(sptDataPath));

        // Special & target keys verified against live SPT 5.0 data
        var unknownKeyId = new MongoId("593962ca86f774068014d9af");              // 1-use, Common, Customs Dead Scav floor + StaticForced
        var machineryKeyId = new MongoId("5937ee6486f77408994ba448");            // 5-use (exempt), Common, Customs Dorms 205 OtherStatic
        var dorm314KeyId = new MongoId("5780cf7f2459777de4559322");              // UltraRare, pure loose spots on Customs
        var dorm206KeyId = new MongoId("5780cfa52459777dfb276eb1");              // Common, quest key on Customs
        var dorm110KeyId = new MongoId("59136e1e86f774432f15d133");              // Common, Customs Dorms key
        var backupHideoutKeyId = new MongoId("6398fd8ad3de3849057f5128");        // 1-use, Common, Streets StaticForced (SportBag)
        var rustedBloodyKeyId = new MongoId("64d4b23dc1b37504b41ac2b6");         // 1-use, UltraRare, Streets blood_key pure non-always spot (>= 0.03)
        var dormOverseerKeyId = new MongoId("664d4b0103ef2c61246afb56");         // SuperRare, Shoreline 4 IsAlwaysSpawn spots
        var labsAccessCardId = new MongoId("5c94bbff86f7747ee735c08f");          // 1-use, SuperRare keycard, IsMapEntryKey + Customs Mixed extra_rare
        var redKeycardId = new MongoId("5c1d0efb86f7744baf2e7b7b");              // UltraRare keycard, Shoreline & Labs pure loose + Customs Mixed extra_rare + Safe-only on Balanced
        var blueKeycardId = new MongoId("5c1d0c5f86f7744bb2683cf0");             // UltraRare keycard, Shoreline & Labs pure loose
        var yellowKeycardId = new MongoId("5c1d0d6d86f7744bb2683e1f");           // UltraRare keycard, Shoreline & Labs pure loose
        var object21WsCardId = new MongoId("5e42c83786f7742a021fdf3c");          // SuperRare keycard, neutral 1.0x reference in Customs Mixed extra_rare
        var corpseRoomKeyId = new MongoId("679bab714e9ca6b3d80586b4");           // 1-use, SuperRare, Labyrinth 6 IsAlwaysSpawn loose spots
        var relaxationKeyId = new MongoId("6582dbf0b8d7830efc45016f");           // cap=1, Streets 31 IsAlwaysSpawn loose spots
        var skybridgeKeyId = new MongoId("63a39e1d234195315d4020bd");            // cap=1, 1-use, Streets SpawnpointsForced + Mixed spots
        var labsResidentialCardId = new MongoId("6711039f9e648049e50b3307");     // cap=1, Labs 11 IsAlwaysSpawn loose spots
        var puzzleSecretExtractId = new MongoId("67e183377c6c2011970f3149");     // 1 RUB uncataloged puzzle key (non-blacklisted)
        var puzzleValveId = new MongoId("678fa929819ddc4c350c0317");             // 1 RUB uncataloged puzzle key (Labyrinth 5 loose spots, non-blacklisted)
        var bitcoinTemplateId = new MongoId("59faff1d86f7746c51718c9c");         // Non-key Physical Bitcoin in Customs Mixed extra_rare pools

        MongoId[] tracked =
        [
            BalanceConstants.StandardJacketTemplateId,
            BalanceConstants.LabyrinthJacketTemplateId,
            BalanceConstants.FilingCabinetDrawerTemplateId,
            BalanceConstants.StandardDuffleBagTemplateId,
            BalanceConstants.StandardSafeTemplateId,
            BalanceConstants.StandardDeadScavTemplateId,
            BalanceConstants.LabyrinthDeadScavTemplateId,
            BalanceConstants.ExcludedCashOnlyTellerSafeBankId,
        ];

        (string Map, string Label, int Raids)[] fiveMaps =
        [
            ("bigmap", "Customs", 20),
            ("tarkovstreets", "Streets", 10),
            ("shoreline", "Shoreline", 15),
            ("laboratory", "Labs", 15),
            ("labyrinth", "Labyrinth", 20),
        ];

        // Player owns 1-use keys (Machinery, Rusted Bloody, Labs Access) so OwnedKeyDampeningFeature exempts them (1.0x),
        // proving explicit user overrides still govern 1-use keys; Unknown key stays unowned so its Dead Scav floor stays active.
        FrozenSet<MongoId> ownedOneUseKeys = FrozenSet.Create(machineryKeyId, rustedBloodyKeyId, labsAccessCardId);
        RaidSnapshot MakePlayerSnapshot(string mapId) => new(
            mapId,
            PartyLevel: 22,
            [new PlayerRaidState(22, FrozenSet<MongoId>.Empty, ownedOneUseKeys)]);

        static double GetStaticPoolWeight(RealSptRaidEngineHarness h, string map, MongoId containerId, MongoId itemTpl)
        {
            StaticLootDetails det = h.LocationTable.GetLocation(map)!.StaticLoot!.Value![containerId];
            return det.ItemDistribution!
                .Where(d => d.Tpl == itemTpl)
                .Sum(static d => (double)(d.RelativeProbability ?? 0f));
        }

        static double GetStaticPoolShare(RealSptRaidEngineHarness h, string map, MongoId containerId, MongoId itemTpl)
        {
            StaticLootDetails det = h.LocationTable.GetLocation(map)!.StaticLoot!.Value![containerId];
            double total = det.ItemDistribution!.Sum(static d => (double)(d.RelativeProbability ?? 0f));
            double itemW = det.ItemDistribution!.Where(d => d.Tpl == itemTpl).Sum(static d => (double)(d.RelativeProbability ?? 0f));
            return total > 0.0 ? itemW / total : 0.0;
        }

        static double GetStaticKeySlotShare(RealSptRaidEngineHarness h, string map, MongoId containerId)
        {
            StaticLootDetails det = h.LocationTable.GetLocation(map)!.StaticLoot!.Value![containerId];
            double total = det.ItemDistribution!.Sum(static d => (double)(d.RelativeProbability ?? 0f));
            double keyW = det.ItemDistribution!.Where(d => h.KeyCatalog.ById.ContainsKey(d.Tpl)).Sum(static d => (double)(d.RelativeProbability ?? 0f));
            return total > 0.0 ? keyW / total : 0.0;
        }

        static int GetCopies(WholeRaidSummaryStats stats, MongoId tplId) =>
            stats.SpawnedKeys.FirstOrDefault(k => k.TemplateId == tplId)?.TotalCopies ?? 0;

        static int GetSourceCopies(WholeRaidSummaryStats stats, MongoId tplId, params string[] sources)
        {
            RealRaidKeySpawnStats? entry = stats.SpawnedKeys.FirstOrDefault(k => k.TemplateId == tplId);
            if (entry == null)
            {
                return 0;
            }

            int sum = 0;
            foreach (string src in sources)
            {
                sum += entry.Sources.GetValueOrDefault(src, 0);
            }

            return sum;
        }

        static int GetTargetContainerCopies(WholeRaidSummaryStats stats, MongoId tplId) =>
            GetSourceCopies(stats, tplId, "Jacket", "Drawer", "Duffle", "Safe", "DeadScav");

        static int GetNonSafeTargetContainerCopies(WholeRaidSummaryStats stats, MongoId tplId) =>
            GetSourceCopies(stats, tplId, "Jacket", "Drawer", "Duffle", "DeadScav");

        static void AssertZeroGeneratorWarningsOrErrors(RealSptRaidEngineHarness h, string scenario)
        {
            var problems = h.GeneratorLogEntries
                .Where(e => (e.Level is "Warning" or "Error" && !h.IsVanillaSeasonalEmptyPoolWarning(e))
                            || e.Message.Contains("composed key", StringComparison.OrdinalIgnoreCase))
                .ToArray();
            Assert.True(
                problems.Length == 0,
                $"[{scenario}] Expected 0 LocationLootGenerator warnings/errors, found {problems.Length}: "
                + string.Join(" | ", problems.Take(5).Select(static p => $"{p.Level}: {p.Message}")));
        }

        static List<(string Id, double Prob, double NonKeyWeight, double NonKeyShare, double CatalogKeyWeight, double RedWeight, double LabsAccessWeight, double Obj21Weight)>
            InspectCustomsMixedExtraRarePools(RealSptRaidEngineHarness h, MongoId nonKeyTpl, MongoId redTpl, MongoId labsAccessTpl, MongoId obj21Tpl)
        {
            var results = new List<(string, double, double, double, double, double, double, double)>();
            foreach (Spawnpoint sp in h.LocationTable.Bigmap!.LooseLoot!.Value!.Spawnpoints!)
            {
                var rootByCk = (sp.Template?.Items ?? [])
                    .Where(static it => string.IsNullOrEmpty(it.ParentId))
                    .ToDictionary(
                        static it => !string.IsNullOrEmpty(it.ComposedKey) ? it.ComposedKey : it.Id.ToString(),
                        static it => it.Template,
                        StringComparer.Ordinal);
                if (!rootByCk.ContainsValue(nonKeyTpl) || !rootByCk.ContainsValue(redTpl) || !rootByCk.ContainsValue(labsAccessTpl))
                {
                    continue;
                }

                double totalW = 0.0;
                double nonKeyW = 0.0;
                double catKeyW = 0.0;
                double redW = 0.0;
                double labsW = 0.0;
                double obj21W = 0.0;
                foreach (LooseLootItemDistribution dist in sp.ItemDistribution ?? [])
                {
                    double rp = dist.RelativeProbability ?? 0.0;
                    totalW += rp;
                    if (dist.ComposedKey?.Key is { } ck && rootByCk.TryGetValue(ck, out MongoId tpl))
                    {
                        if (tpl == nonKeyTpl)
                        {
                            nonKeyW += rp;
                        }

                        if (h.KeyCatalog.ById.ContainsKey(tpl))
                        {
                            catKeyW += rp;
                        }

                        if (tpl == redTpl)
                        {
                            redW += rp;
                        }

                        if (tpl == labsAccessTpl)
                        {
                            labsW += rp;
                        }

                        if (tpl == obj21Tpl)
                        {
                            obj21W += rp;
                        }
                    }
                }

                results.Add((sp.Template?.Id ?? string.Empty, sp.Probability ?? 0.0, nonKeyW, totalW > 0.0 ? nonKeyW / totalW : 0.0, catKeyW, redW, labsW, obj21W));
            }

            return results;
        }

        static List<double> GetLooseProbabilitiesForTemplate(RealSptRaidEngineHarness h, string map, MongoId itemTpl) =>
            h.LocationTable.GetLocation(map)!.LooseLoot!.Value!.Spawnpoints!
                .Where(s => (s.Template?.Items ?? []).Any(it => string.IsNullOrEmpty(it.ParentId) && it.Template == itemTpl))
                .Select(static s => s.Probability ?? 0.0)
                .ToList();

        static double? FindLooseSpotProbability(RealSptRaidEngineHarness h, string map, string templateIdPrefix)
        {
            Spawnpoint? sp = h.LocationTable.GetLocation(map)!.LooseLoot!.Value!.Spawnpoints!
                .FirstOrDefault(s => s.Template?.Id?.StartsWith(templateIdPrefix, StringComparison.Ordinal) == true
                                     && s.Template?.IsAlwaysSpawn != true);
            return sp?.Probability;
        }

        static double ReadVanillaLooseSpotProbability(string dataRoot, string map, string templateIdPrefix)
        {
            string looseLootPath = System.IO.Path.Combine(dataRoot, "database", "locations", map, "looseLoot.json");
            using FileStream fs = File.OpenRead(looseLootPath);
            using JsonDocument doc = JsonDocument.Parse(fs);
            foreach (JsonElement sp in doc.RootElement.GetProperty("spawnpoints").EnumerateArray())
            {
                if (!sp.TryGetProperty("template", out JsonElement tpl))
                {
                    continue;
                }

                if (tpl.TryGetProperty("IsAlwaysSpawn", out JsonElement always) && always.ValueKind == JsonValueKind.True)
                {
                    continue;
                }

                if (tpl.TryGetProperty("Id", out JsonElement idProp)
                    && idProp.GetString()?.StartsWith(templateIdPrefix, StringComparison.Ordinal) == true)
                {
                    return sp.GetProperty("probability").GetDouble();
                }
            }

            throw new InvalidOperationException($"Vanilla loose spawnpoint starting with '{templateIdPrefix}' not found in {looseLootPath}.");
        }

        double vanillaBloodKeyProb = ReadVanillaLooseSpotProbability(sptDataPath, "tarkovstreets", "blood_key [");
        Assert.InRange(vanillaBloodKeyProb, 0.020, 0.045); // Precondition: vanilla Streets blood_key >= 0.02 cap (0.02985 in SPT 5.0.0)

        void LogScenarioMapRates(string scenario, string mapLabel, WholeRaidSummaryStats s)
        {
            double jacketPer100 = s.FamilyStats["Jacket"].RandomPer100;
            double drawerPer100 = s.FamilyStats["FilingCabinetDrawer"].RandomPer100;
            double safePer100 = s.FamilyStats["Safe"].RandomPer100;
            double scavPer100 = s.FamilyStats["DeadScav"].RandomPer100;
            _output.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"[Matrix] {scenario,-18} | {mapLabel,-9} ({s.RaidsSimulated,2}r) | tot={s.AvgTotalKeysPerRaid:F2}/r (ctr={s.AvgContainerKeysPerRaid:F2}, loose={s.AvgLooseKeysPerRaid:F2}) | Jkt={jacketPer100:F1} Drw={drawerPer100:F1} Saf={safePer100:F1} Scv={scavPer100:F1}/100 | cap1Ctr={s.CappedWorldKeyContainerDrops}"));
        }

        // ---------------------------------------------------------------------
        // 1. BASELINE (Balanced, no overrides) across all 5 maps
        // ---------------------------------------------------------------------
        var baselineByMap = new Dictionary<string, WholeRaidSummaryStats>(StringComparer.Ordinal);
        double baseUnknownDeadScavShare;
        double baseCustomsMachineryJacketW;
        double baseCustomsDorm206JacketW;
        double baseCustomsDorm110JacketW;
        double baseCustomsLabsAccessJacketW;
        double baseCustomsRedSafeW;
        double baseLabJacketSecretPuzzleW;
        double baseLabJacketValvePuzzleW;
        List<double> baseLabValveLooseProbs;
        double baseBloodKeyProb;
        List<(string Id, double Prob, double NonKeyWeight, double NonKeyShare, double CatalogKeyWeight, double RedWeight, double LabsAccessWeight, double Obj21Weight)> baseMixedPools;

        {
            var baseline = await RealSptRaidEngineHarness.CreateAsync(
                sptDataPath,
                presetName: "Balanced",
                snapshotFactory: MakePlayerSnapshot);

            Assert.Equal(231, baseline.KeyCatalog.Keys.Count);
            Assert.False(baseline.KeyCatalog.ById.ContainsKey(puzzleSecretExtractId));
            Assert.False(baseline.KeyCatalog.ById.ContainsKey(puzzleValveId));

            foreach (var (map, label, raids) in fiveMaps)
            {
                WholeRaidSummaryStats stats = baseline.SimulateWholeRaids(map, raids, tracked);
                baselineByMap[map] = stats;
                Assert.Equal(0, stats.CappedWorldKeyContainerDrops);
                Assert.Equal(0, stats.Guardrails.SafeCommonRandomKeys);
                Assert.Equal(0, stats.Guardrails.ExcludedSafeBankKeys);
                LogScenarioMapRates("Baseline-Balanced", label, stats);
            }
            AssertZeroGeneratorWarningsOrErrors(baseline, "Baseline-Balanced");

            baseUnknownDeadScavShare = GetStaticPoolShare(baseline, "bigmap", BalanceConstants.StandardDeadScavTemplateId, unknownKeyId);
            Assert.InRange(baseUnknownDeadScavShare, 0.0239, 0.0260); // >= 2.398% (340/14180 on 5x5 Dead Scav, 10.94/100) native quest floor while unowned
            baseCustomsMachineryJacketW = GetStaticPoolWeight(baseline, "bigmap", BalanceConstants.StandardJacketTemplateId, machineryKeyId);
            baseCustomsDorm206JacketW = GetStaticPoolWeight(baseline, "bigmap", BalanceConstants.StandardJacketTemplateId, dorm206KeyId);
            baseCustomsDorm110JacketW = GetStaticPoolWeight(baseline, "bigmap", BalanceConstants.StandardJacketTemplateId, dorm110KeyId);
            baseCustomsLabsAccessJacketW = GetStaticPoolWeight(baseline, "bigmap", BalanceConstants.StandardJacketTemplateId, labsAccessCardId);
            baseCustomsRedSafeW = GetStaticPoolWeight(baseline, "bigmap", BalanceConstants.StandardSafeTemplateId, redKeycardId);
            baseLabJacketSecretPuzzleW = GetStaticPoolWeight(baseline, "labyrinth", BalanceConstants.LabyrinthJacketTemplateId, puzzleSecretExtractId);
            baseLabJacketValvePuzzleW = GetStaticPoolWeight(baseline, "labyrinth", BalanceConstants.LabyrinthJacketTemplateId, puzzleValveId);
            baseLabValveLooseProbs = GetLooseProbabilitiesForTemplate(baseline, "labyrinth", puzzleValveId);
            Assert.Equal(5, baseLabValveLooseProbs.Count);
            Assert.All(baseLabValveLooseProbs, static p => Assert.True(p > 0.0));
            Assert.Equal(0.0, GetStaticPoolWeight(baseline, "bigmap", BalanceConstants.StandardJacketTemplateId, redKeycardId));
            Assert.True(baseCustomsRedSafeW > 0.0);

            double? maybeBaseBloodKey = FindLooseSpotProbability(baseline, "tarkovstreets", "blood_key [");
            Assert.NotNull(maybeBaseBloodKey);
            baseBloodKeyProb = maybeBaseBloodKey!.Value;
            double expectedBaseBloodKeyProb = LooseLootFeature.ComputeSaturatedLooseProbability(vanillaBloodKeyProb, 4.0, 0.15);
            Assert.Equal(expectedBaseBloodKeyProb, baseBloodKeyProb, precision: 6); // Baseline (cap=0.15, 4.0x) matches exact odds-saturation of vanilla spot
            Assert.True(baseBloodKeyProb > vanillaBloodKeyProb * 2.0);

            baseMixedPools = InspectCustomsMixedExtraRarePools(baseline, bitcoinTemplateId, redKeycardId, labsAccessCardId, object21WsCardId);
            Assert.Equal(7, baseMixedPools.Count);
            Assert.All(baseMixedPools, static p => Assert.True(p.Prob >= 0.25 && p.NonKeyWeight > 0.0 && p.RedWeight > 0.0 && p.LabsAccessWeight > 0.0 && p.Obj21Weight > 0.0));
        }

        // ---------------------------------------------------------------------
        // 2. REMOVE (excludedKeys + 0.0 canonicalization) across all 5 maps
        // ---------------------------------------------------------------------
        {
            var removeHarness = await RealSptRaidEngineHarness.CreateAsync(
                sptDataPath,
                presetName: "Balanced",
                configure: cfg =>
                {
                    cfg.ExcludedKeys =
                    [
                        unknownKeyId.ToString(),
                        relaxationKeyId.ToString(),
                        backupHideoutKeyId.ToString(),
                        dorm314KeyId.ToString(),
                        blueKeycardId.ToString(),
                        corpseRoomKeyId.ToString(),
                        puzzleSecretExtractId.ToString(),
                    ];
                    cfg.KeyMultipliers = new Dictionary<string, double?>
                    {
                        [machineryKeyId.ToString()] = 0.0,
                        [skybridgeKeyId.ToString()] = 0.0,
                        [labsResidentialCardId.ToString()] = 0.0,
                        [rustedBloodyKeyId.ToString()] = 0.0,
                        [redKeycardId.ToString()] = 0.0,
                        [puzzleValveId.ToString()] = 0.0,
                    };
                },
                snapshotFactory: MakePlayerSnapshot);

            Assert.Equal(0.0, GetStaticPoolWeight(removeHarness, "bigmap", BalanceConstants.StandardDeadScavTemplateId, unknownKeyId));
            Assert.Equal(0.0, GetStaticPoolWeight(removeHarness, "bigmap", BalanceConstants.StandardJacketTemplateId, machineryKeyId));
            Assert.Equal(0.0, GetStaticPoolWeight(removeHarness, "bigmap", BalanceConstants.StandardSafeTemplateId, redKeycardId));
            Assert.Equal(0.0, GetStaticPoolWeight(removeHarness, "labyrinth", BalanceConstants.LabyrinthJacketTemplateId, corpseRoomKeyId));
            Assert.Equal(baseLabJacketSecretPuzzleW, GetStaticPoolWeight(removeHarness, "labyrinth", BalanceConstants.LabyrinthJacketTemplateId, puzzleSecretExtractId), precision: 6);
            Assert.Equal(baseLabJacketValvePuzzleW, GetStaticPoolWeight(removeHarness, "labyrinth", BalanceConstants.LabyrinthJacketTemplateId, puzzleValveId), precision: 6);
            Assert.Equal(baseLabValveLooseProbs, GetLooseProbabilitiesForTemplate(removeHarness, "labyrinth", puzzleValveId));

            var removeMixedPools = InspectCustomsMixedExtraRarePools(removeHarness, bitcoinTemplateId, redKeycardId, labsAccessCardId, object21WsCardId);
            Assert.Equal(baseMixedPools.Count, removeMixedPools.Count);
            for (int i = 0; i < baseMixedPools.Count; i++)
            {
                Assert.Equal(baseMixedPools[i].Prob, removeMixedPools[i].Prob, precision: 9);
                Assert.Equal(baseMixedPools[i].NonKeyWeight, removeMixedPools[i].NonKeyWeight, precision: 9);
                Assert.True(removeMixedPools[i].NonKeyShare >= baseMixedPools[i].NonKeyShare - 1e-9);
                Assert.Equal(0.0, removeMixedPools[i].RedWeight, precision: 9);
            }

            foreach (var (map, label, raids) in fiveMaps)
            {
                WholeRaidSummaryStats stats = removeHarness.SimulateWholeRaids(map, raids, tracked);
                Assert.Equal(0, stats.CappedWorldKeyContainerDrops);
                Assert.Equal(0, stats.Guardrails.SafeCommonRandomKeys);
                Assert.Equal(0, stats.Guardrails.ExcludedSafeBankKeys);

                // Excluded non-forced keys produce 0 container & 0 loose drops across every map
                Assert.Equal(0, GetCopies(stats, dorm314KeyId));
                Assert.Equal(0, GetCopies(stats, rustedBloodyKeyId));
                Assert.Equal(0, GetCopies(stats, redKeycardId));
                Assert.Equal(0, GetCopies(stats, blueKeycardId));
                Assert.Equal(0, GetTargetContainerCopies(stats, machineryKeyId));
                Assert.Equal(0, GetSourceCopies(stats, machineryKeyId, "Loose-Rolled"));
                Assert.Equal(0, GetTargetContainerCopies(stats, corpseRoomKeyId));

                if (map == "bigmap")
                {
                    // Unknown key: 0 random Dead Scav/target container drops; StaticForced Dead Scav still yields 1/raid!
                    int forcedDeadScav = stats.ContainerStats[BalanceConstants.StandardDeadScavTemplateId].ForcedKeysSpawned;
                    Assert.Equal(raids, forcedDeadScav);
                    Assert.Equal(raids, GetCopies(stats, unknownKeyId));
                    Assert.Equal(raids, GetSourceCopies(stats, unknownKeyId, "DeadScav"));
                    // Machinery key: Dorms 205 OtherStatic quest jacket still spawns untouched while calibrated containers & Mixed GPU stay 0!
                    Assert.True(GetSourceCopies(stats, machineryKeyId, "Static") > 0);
                }
                else if (map == "tarkovstreets")
                {
                    // Backup hideout key StaticForced SportBag + Skybridge SpawnpointsForced + Relaxation IsAlwaysSpawn survive!
                    int forcedDuffle = stats.ContainerStats[BalanceConstants.StandardDuffleBagTemplateId].ForcedKeysSpawned;
                    Assert.Equal(raids, forcedDuffle);
                    Assert.Equal(raids, GetCopies(stats, backupHideoutKeyId));
                    Assert.Equal(raids, GetSourceCopies(stats, skybridgeKeyId, "Loose-Forced"));
                    Assert.Equal(0, GetSourceCopies(stats, skybridgeKeyId, "Loose-Rolled"));
                    int relaxLoose = GetSourceCopies(stats, relaxationKeyId, "Loose-Forced");
                    Assert.InRange(relaxLoose, 1, raids);
                }
                else if (map == "laboratory")
                {
                    int resLoose = GetSourceCopies(stats, labsResidentialCardId, "Loose-Forced");
                    Assert.InRange(resLoose, 1, raids);
                }
                else if (map == "labyrinth")
                {
                    // Corpse room key (IsAlwaysSpawn) & 1 RUB non-blacklisted puzzle key (valve) survive untouched on Labyrinth!
                    Assert.True(GetSourceCopies(stats, corpseRoomKeyId, "Loose-Forced") > 0);
                    Assert.True(GetCopies(stats, puzzleValveId) > 0);
                }

                LogScenarioMapRates("Remove-Excl+0.0", label, stats);
            }
            AssertZeroGeneratorWarningsOrErrors(removeHarness, "Remove-Excl+0.0");
        }

        // ---------------------------------------------------------------------
        // 3. SUB-1 (0.10, 0.25, 0.50 + Unknown key 0.25 floor + Streets >=cap dampen)
        // ---------------------------------------------------------------------
        double subOneBloodKeyProb;
        {
            var subOneHarness = await RealSptRaidEngineHarness.CreateAsync(
                sptDataPath,
                presetName: "Balanced",
                configure: cfg =>
                {
                    cfg.MaxLooseKeyProbability = 0.02; // Puts Streets blood_key (vanilla >= 0.02) at or above cap
                    cfg.KeyMultipliers = new Dictionary<string, double?>
                    {
                        [machineryKeyId.ToString()] = 0.10,          // 5-use exempt owned -> 0.10x (not blocked by exemption)
                        [labsAccessCardId.ToString()] = 0.10,        // 1-use owned -> 0.10x
                        [rustedBloodyKeyId.ToString()] = 0.10,       // Streets >=cap spot: 4.0 * 0.10 = 0.40x -> dampens vanilla prob by exact 0.40x
                        [dormOverseerKeyId.ToString()] = 0.10,       // 0.10x
                        [unknownKeyId.ToString()] = 0.25,            // Customs Dead Scav floor scales to 0.25 * vanillaShare (~0.60%)
                        [dorm206KeyId.ToString()] = 0.25,            // 0.25x
                        [dorm110KeyId.ToString()] = 0.50,            // 0.50x
                        [backupHideoutKeyId.ToString()] = 0.50,      // 1-use -> 0.50x
                        [puzzleValveId.ToString()] = 0.10,           // 1 RUB puzzle key -> untouched
                    };
                },
                snapshotFactory: MakePlayerSnapshot);

            // Exact live pool ratio verification for 0.10, 0.25, 0.50 + Unknown key floor scaling + >=cap dampening
            Assert.Equal(baseCustomsMachineryJacketW * 0.10, GetStaticPoolWeight(subOneHarness, "bigmap", BalanceConstants.StandardJacketTemplateId, machineryKeyId), precision: 3);
            Assert.Equal(baseCustomsLabsAccessJacketW * 0.10, GetStaticPoolWeight(subOneHarness, "bigmap", BalanceConstants.StandardJacketTemplateId, labsAccessCardId), precision: 3);
            Assert.Equal(baseCustomsDorm206JacketW * 0.25, GetStaticPoolWeight(subOneHarness, "bigmap", BalanceConstants.StandardJacketTemplateId, dorm206KeyId), precision: 3);
            Assert.Equal(baseCustomsDorm110JacketW * 0.50, GetStaticPoolWeight(subOneHarness, "bigmap", BalanceConstants.StandardJacketTemplateId, dorm110KeyId), precision: 3);
            Assert.Equal(baseLabJacketValvePuzzleW, GetStaticPoolWeight(subOneHarness, "labyrinth", BalanceConstants.LabyrinthJacketTemplateId, puzzleValveId), precision: 6);
            Assert.Equal(baseLabValveLooseProbs, GetLooseProbabilitiesForTemplate(subOneHarness, "labyrinth", puzzleValveId));

            double subOneUnknownShare = GetStaticPoolShare(subOneHarness, "bigmap", BalanceConstants.StandardDeadScavTemplateId, unknownKeyId);
            Assert.InRange(subOneUnknownShare, baseUnknownDeadScavShare * 0.23, baseUnknownDeadScavShare * 0.27);

            double? maybeSubOneBloodKey = FindLooseSpotProbability(subOneHarness, "tarkovstreets", "blood_key [");
            Assert.NotNull(maybeSubOneBloodKey);
            subOneBloodKeyProb = maybeSubOneBloodKey!.Value;
            Assert.Equal(vanillaBloodKeyProb * (4.0 * 0.10), subOneBloodKeyProb, precision: 6); // SubOne (cap=0.02, 4.0*0.10=0.40x) dampens vanilla >=cap spot exactly 0.40x

            var subOneMixedPools = InspectCustomsMixedExtraRarePools(subOneHarness, bitcoinTemplateId, redKeycardId, labsAccessCardId, object21WsCardId);
            for (int i = 0; i < baseMixedPools.Count; i++)
            {
                Assert.Equal(baseMixedPools[i].Prob, subOneMixedPools[i].Prob, precision: 9);
                Assert.True(subOneMixedPools[i].NonKeyShare >= baseMixedPools[i].NonKeyShare - 1e-9);
                Assert.Equal(baseMixedPools[i].LabsAccessWeight * 0.10, subOneMixedPools[i].LabsAccessWeight, precision: 6);
            }

            foreach (var (map, label, raids) in fiveMaps)
            {
                WholeRaidSummaryStats stats = subOneHarness.SimulateWholeRaids(map, raids, tracked);
                Assert.Equal(0, stats.CappedWorldKeyContainerDrops);
                Assert.Equal(0, stats.Guardrails.SafeCommonRandomKeys);
                Assert.Equal(0, stats.Guardrails.ExcludedSafeBankKeys);
                if (map == "bigmap")
                {
                    Assert.Equal(raids, stats.ContainerStats[BalanceConstants.StandardDeadScavTemplateId].ForcedKeysSpawned);
                }

                LogScenarioMapRates("SubOne-0.1/0.25/0.5", label, stats);
            }
            AssertZeroGeneratorWarningsOrErrors(subOneHarness, "SubOne-0.1/0.25/0.5");
        }

        // ---------------------------------------------------------------------
        // 4. 10x BOOST (Balanced, maxLooseKeyProbability=0.02 to verify >=cap untouched)
        // ---------------------------------------------------------------------
        {
            var boost10xHarness = await RealSptRaidEngineHarness.CreateAsync(
                sptDataPath,
                presetName: "Balanced",
                configure: cfg =>
                {
                    cfg.MaxLooseKeyProbability = 0.02;
                    cfg.KeyMultipliers = new Dictionary<string, double?>
                    {
                        [machineryKeyId.ToString()] = 10.0,
                        [dorm314KeyId.ToString()] = 10.0,
                        [redKeycardId.ToString()] = 10.0,
                        [rustedBloodyKeyId.ToString()] = 10.0,
                        [dormOverseerKeyId.ToString()] = 10.0,
                        [corpseRoomKeyId.ToString()] = 10.0,
                        [relaxationKeyId.ToString()] = 10.0,
                        [skybridgeKeyId.ToString()] = 10.0,
                        [labsResidentialCardId.ToString()] = 10.0,
                        [puzzleSecretExtractId.ToString()] = 10.0,
                    };
                },
                snapshotFactory: MakePlayerSnapshot);

            Assert.Equal(baseCustomsMachineryJacketW * 10.0, GetStaticPoolWeight(boost10xHarness, "bigmap", BalanceConstants.StandardJacketTemplateId, machineryKeyId), precision: 2);
            Assert.Equal(baseCustomsRedSafeW * 10.0, GetStaticPoolWeight(boost10xHarness, "bigmap", BalanceConstants.StandardSafeTemplateId, redKeycardId), precision: 2);
            Assert.Equal(0.0, GetStaticPoolWeight(boost10xHarness, "bigmap", BalanceConstants.StandardJacketTemplateId, redKeycardId)); // Balanced non-Safe = 0!
            Assert.Equal(baseLabJacketSecretPuzzleW, GetStaticPoolWeight(boost10xHarness, "labyrinth", BalanceConstants.LabyrinthJacketTemplateId, puzzleSecretExtractId), precision: 6);

            // Streets >=cap pure spot (vanilla >= cap 0.02) stays strictly untouched even at 10x,
            // and subOne (0.40x effective) equals exact 0.40x of that untouched vanilla probability!
            double? boost10xBloodKeyProb = FindLooseSpotProbability(boost10xHarness, "tarkovstreets", "blood_key [");
            Assert.NotNull(boost10xBloodKeyProb);
            Assert.Equal(vanillaBloodKeyProb, boost10xBloodKeyProb!.Value, precision: 6);
            Assert.True(boost10xBloodKeyProb.Value < baseBloodKeyProb);
            Assert.Equal(boost10xBloodKeyProb.Value * (4.0 * 0.10), subOneBloodKeyProb, precision: 6);

            // Customs Mixed extra_rare pool preserves 100% non-key Bitcoin share & outer Probability while shifting Red keycard intra-key share ~10x vs Object #21WS
            var boost10xMixed = InspectCustomsMixedExtraRarePools(boost10xHarness, bitcoinTemplateId, redKeycardId, labsAccessCardId, object21WsCardId);
            for (int i = 0; i < baseMixedPools.Count; i++)
            {
                Assert.Equal(baseMixedPools[i].Prob, boost10xMixed[i].Prob, precision: 9);
                Assert.Equal(baseMixedPools[i].NonKeyShare, boost10xMixed[i].NonKeyShare, precision: 9);
                Assert.True(boost10xMixed[i].CatalogKeyWeight <= baseMixedPools[i].CatalogKeyWeight + 1e-6);
                if (baseMixedPools[i].Obj21Weight > 0.0)
                {
                    double baseRatio = baseMixedPools[i].RedWeight / baseMixedPools[i].Obj21Weight;
                    double modRatio = boost10xMixed[i].RedWeight / boost10xMixed[i].Obj21Weight;
                    Assert.Equal(baseRatio * 10.0, modRatio, precision: 4);
                }
            }

            foreach (var (map, label, raids) in fiveMaps)
            {
                WholeRaidSummaryStats stats = boost10xHarness.SimulateWholeRaids(map, raids, tracked);
                Assert.Equal(0, stats.CappedWorldKeyContainerDrops);
                Assert.Equal(0, stats.Guardrails.SafeCommonRandomKeys);
                Assert.Equal(0, stats.Guardrails.ExcludedSafeBankKeys);
                Assert.Equal(0, GetNonSafeTargetContainerCopies(stats, redKeycardId));
                LogScenarioMapRates("Boost-10x-Balanced", label, stats);
            }
            AssertZeroGeneratorWarningsOrErrors(boost10xHarness, "Boost-10x-Balanced");
        }

        // ---------------------------------------------------------------------
        // 5. MAX 1000x (Balanced) across all 5 maps
        // ---------------------------------------------------------------------
        {
            var max1000xBalanced = await RealSptRaidEngineHarness.CreateAsync(
                sptDataPath,
                presetName: "Balanced",
                configure: cfg =>
                {
                    cfg.KeyMultipliers = new Dictionary<string, double?>
                    {
                        [machineryKeyId.ToString()] = 1000.0,
                        [redKeycardId.ToString()] = 1000.0,
                        [rustedBloodyKeyId.ToString()] = 1000.0,
                        [corpseRoomKeyId.ToString()] = 1000.0,
                        [relaxationKeyId.ToString()] = 1000.0,
                        [skybridgeKeyId.ToString()] = 1000.0,
                        [labsResidentialCardId.ToString()] = 1000.0,
                        [puzzleValveId.ToString()] = 1000.0,
                    };
                },
                snapshotFactory: MakePlayerSnapshot);

            Assert.Equal(0.0, GetStaticPoolWeight(max1000xBalanced, "bigmap", BalanceConstants.StandardJacketTemplateId, redKeycardId));
            Assert.Equal(baseLabJacketValvePuzzleW, GetStaticPoolWeight(max1000xBalanced, "labyrinth", BalanceConstants.LabyrinthJacketTemplateId, puzzleValveId), precision: 6);
            Assert.Equal(baseLabValveLooseProbs, GetLooseProbabilitiesForTemplate(max1000xBalanced, "labyrinth", puzzleValveId));
            Assert.InRange(GetStaticKeySlotShare(max1000xBalanced, "bigmap", BalanceConstants.StandardJacketTemplateId), 0.70, BalanceConstants.MaxContainerPerSlotKeyShare + 1e-6);
            Assert.InRange(GetStaticKeySlotShare(max1000xBalanced, "bigmap", BalanceConstants.StandardSafeTemplateId), 0.05, BalanceConstants.MaxContainerPerSlotKeyShare + 1e-6);

            var maxMixedPools = InspectCustomsMixedExtraRarePools(max1000xBalanced, bitcoinTemplateId, redKeycardId, labsAccessCardId, object21WsCardId);
            for (int i = 0; i < baseMixedPools.Count; i++)
            {
                Assert.Equal(baseMixedPools[i].Prob, maxMixedPools[i].Prob, precision: 9);
                Assert.Equal(baseMixedPools[i].NonKeyShare, maxMixedPools[i].NonKeyShare, precision: 9);
                Assert.True(maxMixedPools[i].CatalogKeyWeight <= baseMixedPools[i].CatalogKeyWeight + 1e-6);
            }

            int balanced1000xSafeRedTotal = 0;
            int balanced1000xLooseRedTotal = 0;
            int balanced1000xMachineryTotal = 0;
            foreach (var (map, label, raids) in fiveMaps)
            {
                WholeRaidSummaryStats stats = max1000xBalanced.SimulateWholeRaids(map, raids, tracked);
                Assert.Equal(0, stats.CappedWorldKeyContainerDrops);
                Assert.Equal(0, stats.Guardrails.SafeCommonRandomKeys);
                Assert.Equal(0, stats.Guardrails.ExcludedSafeBankKeys);

                // Balanced strictly keeps UltraRare Keycards at 0 in non-Safe containers even at 1000x!
                Assert.Equal(0, GetNonSafeTargetContainerCopies(stats, redKeycardId));
                balanced1000xSafeRedTotal += GetSourceCopies(stats, redKeycardId, "Safe");
                balanced1000xLooseRedTotal += GetSourceCopies(stats, redKeycardId, "Loose-Rolled");
                balanced1000xMachineryTotal += GetTargetContainerCopies(stats, machineryKeyId);

                if (map == "tarkovstreets")
                {
                    Assert.True(GetTargetContainerCopies(stats, rustedBloodyKeyId) > GetTargetContainerCopies(baselineByMap[map], rustedBloodyKeyId));
                }
                else if (map == "labyrinth")
                {
                    Assert.True(GetTargetContainerCopies(stats, corpseRoomKeyId) > GetTargetContainerCopies(baselineByMap[map], corpseRoomKeyId));
                    Assert.True(GetCopies(stats, puzzleValveId) > 0);
                }

                LogScenarioMapRates("Max-1000x-Balanced", label, stats);
            }
            Assert.True(balanced1000xSafeRedTotal > 0, "Expected 1000x Red keycard to spawn in Balanced Safes.");
            Assert.True(balanced1000xLooseRedTotal > 0, "Expected 1000x Red keycard to spawn on Shoreline/Labs pure loose spots.");
            Assert.True(
                balanced1000xMachineryTotal > fiveMaps.Sum(m => GetTargetContainerCopies(baselineByMap[m.Map], machineryKeyId)) * 5,
                "Expected 1000x 1-use Machinery key to surge dramatically across target containers.");
            _output.WriteLine($"[Matrix] Balanced-1000x Special | Red Safe={balanced1000xSafeRedTotal}, Red NonSafe=0, Red Loose={balanced1000xLooseRedTotal}, Machinery TargetCtr={balanced1000xMachineryTotal}");
            AssertZeroGeneratorWarningsOrErrors(max1000xBalanced, "Max-1000x-Balanced");
        }

        // ---------------------------------------------------------------------
        // 6. CASUAL ULTRARARE KEYCARD CONTRAST (1000x spawns in BOTH Safe & non-Safe; excl/0.0 = 0)
        // ---------------------------------------------------------------------
        {
            var casualUltraRareHarness = await RealSptRaidEngineHarness.CreateAsync(
                sptDataPath,
                presetName: "Casual",
                configure: cfg =>
                {
                    cfg.ExcludedKeys = [blueKeycardId.ToString()];
                    cfg.KeyMultipliers = new Dictionary<string, double?>
                    {
                        [redKeycardId.ToString()] = 1000.0,
                        [yellowKeycardId.ToString()] = 0.0,
                    };
                },
                snapshotFactory: MakePlayerSnapshot);

            Assert.True(GetStaticPoolWeight(casualUltraRareHarness, "bigmap", BalanceConstants.StandardJacketTemplateId, redKeycardId) > 0.0);
            Assert.InRange(GetStaticKeySlotShare(casualUltraRareHarness, "bigmap", BalanceConstants.StandardJacketTemplateId), 0.20, BalanceConstants.MaxContainerPerSlotKeyShare + 1e-6);

            int casualNonSafeRedTotal = 0;
            int casualSafeRedTotal = 0;
            foreach (var (map, label, raids) in new (string Map, string Label, int Raids)[]
                     {
                         ("bigmap", "Customs", 15),
                         ("shoreline", "Shoreline", 10),
                         ("laboratory", "Labs", 10),
                     })
            {
                WholeRaidSummaryStats stats = casualUltraRareHarness.SimulateWholeRaids(map, raids, tracked);
                Assert.Equal(0, stats.CappedWorldKeyContainerDrops);
                Assert.Equal(0, stats.Guardrails.SafeCommonRandomKeys);
                Assert.Equal(0, GetCopies(stats, blueKeycardId));
                Assert.Equal(0, GetCopies(stats, yellowKeycardId));
                casualNonSafeRedTotal += GetNonSafeTargetContainerCopies(stats, redKeycardId);
                casualSafeRedTotal += GetSourceCopies(stats, redKeycardId, "Safe");
                LogScenarioMapRates("Max-1000x-Casual", label, stats);
            }
            Assert.True(casualNonSafeRedTotal > 20, $"Expected 1000x Red keycard to spawn heavily in non-Safe Casual containers, got {casualNonSafeRedTotal}.");
            Assert.True(casualSafeRedTotal > 0, $"Expected 1000x Red keycard to spawn in Casual Safes, got {casualSafeRedTotal}.");
            _output.WriteLine($"[Matrix] Casual-1000x Special   | Red Safe={casualSafeRedTotal}, Red NonSafe={casualNonSafeRedTotal}, Blue(excl)=0, Yellow(0.0)=0");
            AssertZeroGeneratorWarningsOrErrors(casualUltraRareHarness, "Max-1000x-Casual");
        }
    }

    [Fact]
    public async Task WishlistKeyFocus_SimulatorAndLoosePools_ShouldBoostFocusedWishlist_AndPrevent200KeyBulkStarInflation()
    {
        var snapshot = SptDatabaseLoader.LoadSyntheticFixture();
        var probeCtx = await ContainerLootSimulator.ExecuteModInMemoryAsync(snapshot, "Balanced");
        FrozenSet<MongoId> all231Ids = probeCtx.KeyCatalog.Keys.Select(static k => k.Id).ToFrozenSet();
        var dorm314Id = new MongoId("5780cf7f2459777de4559322");

        ModSimulationContext baselineCtx = await ContainerLootSimulator.ExecuteModInMemoryAsync(
            snapshot,
            presetName: "Balanced",
            configure: static cfg => cfg.EnableWishlistKeyBoost = false,
            snapshotFactory: mapId => new RaidSnapshot(mapId, 22, [new PlayerRaidState(22, FrozenSet<MongoId>.Empty, FrozenSet<MongoId>.Empty, all231Ids)]));

        ModSimulationContext focusedCtx = await ContainerLootSimulator.ExecuteModInMemoryAsync(
            snapshot,
            presetName: "Balanced",
            configure: static cfg =>
            {
                cfg.EnableWishlistKeyBoost = true;
                cfg.WishlistKeyBoostMultiplier = 2.5;
            },
            snapshotFactory: mapId => new RaidSnapshot(mapId, 22, [new PlayerRaidState(22, FrozenSet<MongoId>.Empty, FrozenSet<MongoId>.Empty, FrozenSet.Create(dorm314Id))]));

        ModSimulationContext bulkStarCtx = await ContainerLootSimulator.ExecuteModInMemoryAsync(
            snapshot,
            presetName: "Balanced",
            configure: static cfg =>
            {
                cfg.EnableWishlistKeyBoost = true;
                cfg.WishlistKeyBoostMultiplier = 2.5;
            },
            snapshotFactory: mapId => new RaidSnapshot(mapId, 22, [new PlayerRaidState(22, FrozenSet<MongoId>.Empty, FrozenSet<MongoId>.Empty, all231Ids)]));

        AnalyticalContainerMetrics baseJacket = ContainerLootSimulator.ComputeAnalyticalMetrics(baselineCtx, "bigmap", "Jacket", BalanceConstants.StandardJacketTemplateId);
        AnalyticalContainerMetrics focusedJacket = ContainerLootSimulator.ComputeAnalyticalMetrics(focusedCtx, "bigmap", "Jacket", BalanceConstants.StandardJacketTemplateId);
        AnalyticalContainerMetrics bulkJacket = ContainerLootSimulator.ComputeAnalyticalMetrics(bulkStarCtx, "bigmap", "Jacket", BalanceConstants.StandardJacketTemplateId);

        // Bulk-starring all 231 keys tapers container volume to within ~6% of baseline (instead of +120%+ inflation!)
        Assert.InRange(bulkJacket.ExpectedKeysPer100Containers, baseJacket.ExpectedKeysPer100Containers, baseJacket.ExpectedKeysPer100Containers * 1.08);
        Assert.True(focusedJacket.ExpectedUltraRarePer100 > baseJacket.ExpectedUltraRarePer100 * 1.05);

        // Pick a single-key non-guaranteed (< cap) pure loose key on Customs so avgMod == 2.5x exactly on focused vs ~1.06x on 217-key bulk star
        Spawnpoint singlePureSpot = snapshot.CreateFreshEnvironment().LocationTable.Bigmap!.LooseLoot!.Value!.Spawnpoints!
            .First(sp => sp.Template?.IsAlwaysSpawn != true
                         && (sp.Probability ?? 0.0) is > 0.0005 and < 0.01
                         && (sp.ItemDistribution?.Count() ?? 0) == 1
                         && (sp.Template?.Items ?? []).Count(static it => string.IsNullOrEmpty(it.ParentId)) == 1
                         && probeCtx.KeyCatalog.ById.ContainsKey(sp.Template!.Items!.First(static it => string.IsNullOrEmpty(it.ParentId)).Template));
        MongoId singleLooseKeyId = singlePureSpot.Template!.Items!.First(static it => string.IsNullOrEmpty(it.ParentId)).Template;
        string singleSpotLocationId = singlePureSpot.LocationId!;
        double expectedSingleFocusedProb = LooseLootFeature.ComputeSaturatedLooseProbability(singlePureSpot.Probability!.Value, 4.0 * 2.5, 0.15);

        ModSimulationContext singleFocusedCtx = await ContainerLootSimulator.ExecuteModInMemoryAsync(
            snapshot,
            presetName: "Balanced",
            configure: static cfg =>
            {
                cfg.EnableWishlistKeyBoost = true;
                cfg.WishlistKeyBoostMultiplier = 2.5;
            },
            snapshotFactory: mapId => new RaidSnapshot(mapId, 22, [new PlayerRaidState(22, FrozenSet<MongoId>.Empty, FrozenSet<MongoId>.Empty, FrozenSet.Create(singleLooseKeyId))]));

        double baseSingleProb = baselineCtx.Environment.LocationTable.Bigmap!.LooseLoot!.Value!.Spawnpoints!
            .Single(sp => sp.LocationId == singleSpotLocationId).Probability!.Value;
        double focusedSingleProb = singleFocusedCtx.Environment.LocationTable.Bigmap!.LooseLoot!.Value!.Spawnpoints!
            .Single(sp => sp.LocationId == singleSpotLocationId).Probability!.Value;
        double bulkSingleProb = bulkStarCtx.Environment.LocationTable.Bigmap!.LooseLoot!.Value!.Spawnpoints!
            .Single(sp => sp.LocationId == singleSpotLocationId).Probability!.Value;

        Assert.Equal(expectedSingleFocusedProb, focusedSingleProb, precision: 6);
        Assert.True(focusedSingleProb > baseSingleProb * 2.0);
        Assert.InRange(bulkSingleProb, baseSingleProb, baseSingleProb * 1.08);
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
