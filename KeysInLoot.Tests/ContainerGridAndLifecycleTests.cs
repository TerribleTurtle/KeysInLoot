using System.Collections.Frozen;
using System.Runtime.CompilerServices;
using KeysInLoot.Core;
using KeysInLoot.Features;
using KeysInLoot.Tests.Simulation;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Services.Items;
using SPTarkov.Server.Core.Utils.Json;

namespace KeysInLoot.Tests;

public sealed class ContainerGridAndLifecycleTests
{
    private static readonly MongoId LabsAccessCardId = new("5c94bbff86f7747ee735c08f");
    private static readonly MongoId Dorm314MarkedKeyId = new("5780cf7f2459777de4559322");
    private static readonly MongoId GpuTemplateId = new("57347ca924597744596b4e71");

    [Fact]
    public async Task ContainerGridFeature_ShouldPreserve2x2JacketsOnAllPresets_SetCasualMaxCount2_AndSupportCustomGrids()
    {
        var snapshot = SptDatabaseLoader.LoadSyntheticFixture();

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
        Assert.Equal(5, customDeadScav.CellsH);
        Assert.Equal(5, customDeadScav.CellsV);
        Assert.Equal(
            ContainerLootSimulator.ReadContainerGridLimits(vanillaEnv.TemplateTable, BalanceConstants.FilingCabinetDrawerTemplateId),
            ContainerLootSimulator.ReadContainerGridLimits(customCtx.Environment.TemplateTable, BalanceConstants.FilingCabinetDrawerTemplateId));
        Assert.Equal(
            ContainerLootSimulator.ReadContainerGridLimits(vanillaEnv.TemplateTable, customTargetId),
            ContainerLootSimulator.ReadContainerGridLimits(customCtx.Environment.TemplateTable, customTargetId));

        // Verify GetVanillaGridArea / GetPostGridArea across standard containers (2x2 -> 4, 4x3 -> 12, 5x5 -> 25)
        Assert.Equal(4, balanced.GridFeature.GetVanillaGridArea(BalanceConstants.StandardJacketTemplateId));
        Assert.Equal(4, balanced.GridFeature.GetPostGridArea(BalanceConstants.StandardJacketTemplateId));
        Assert.Equal(12, balanced.GridFeature.GetVanillaGridArea(BalanceConstants.StandardDuffleBagTemplateId));
        Assert.Equal(12, balanced.GridFeature.GetPostGridArea(BalanceConstants.StandardDuffleBagTemplateId));
        Assert.Equal(25, balanced.GridFeature.GetVanillaGridArea(BalanceConstants.StandardDeadScavTemplateId));
        Assert.Equal(25, balanced.GridFeature.GetPostGridArea(BalanceConstants.StandardDeadScavTemplateId));

        // Custom 3x3 expands Jacket area (4 -> 9) without shrinking Duffle (12 -> 12) or Dead Scav (25 -> 25)
        Assert.Equal(4, customCtx.GridFeature.GetVanillaGridArea(BalanceConstants.StandardJacketTemplateId));
        Assert.Equal(9, customCtx.GridFeature.GetPostGridArea(BalanceConstants.StandardJacketTemplateId));
        Assert.Equal(12, customCtx.GridFeature.GetVanillaGridArea(BalanceConstants.StandardDuffleBagTemplateId));
        Assert.Equal(12, customCtx.GridFeature.GetPostGridArea(BalanceConstants.StandardDuffleBagTemplateId));
        Assert.Equal(25, customCtx.GridFeature.GetVanillaGridArea(BalanceConstants.StandardDeadScavTemplateId));
        Assert.Equal(25, customCtx.GridFeature.GetPostGridArea(BalanceConstants.StandardDeadScavTemplateId));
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
    public async Task ContainerGridFeature_ManiacPresetAndUncappedTemplates_ShouldExpandJacketsTo3x3RaiseStdDuffleMaxCountTo4AndKeepUncappedGridsUncapped()
    {
        var snapshot = SptDatabaseLoader.LoadSyntheticFixture();
        var vanillaEnv = snapshot.CreateFreshEnvironment();
        var maniac = await ContainerLootSimulator.ExecuteModInMemoryAsync(snapshot, "Maniac");

        Assert.Equal("Maniac", maniac.ConfigProvider.Settings.Preset.ToString());
        Assert.True(maniac.ConfigProvider.Settings.Distribution.OverrideLootDistribution);
        Assert.Equal(3, maniac.ConfigProvider.Settings.Distribution.MinCellsH);
        Assert.Equal(3, maniac.ConfigProvider.Settings.Distribution.MinCellsV);
        Assert.False(maniac.ConfigProvider.Settings.Distribution.HasUserCustomItemCountOverride);

        // 1. Standard & Labyrinth Jackets expand 2x2 (MaxCount 1) -> 3x3 (MaxCount 9) while preserving VanillaArea = 4 and PostArea = 9 across RefreshPostLoad
        foreach (MongoId jacketId in new[] { BalanceConstants.StandardJacketTemplateId, BalanceConstants.LabyrinthJacketTemplateId })
        {
            Assert.Equal((3, 3, 9), ContainerLootSimulator.ReadContainerGridLimits(maniac.Environment.TemplateTable, jacketId));
            Assert.Equal(4, maniac.GridFeature.GetVanillaGridArea(jacketId));
            Assert.Equal(9, maniac.GridFeature.GetPostGridArea(jacketId));
        }

        maniac.GridFeature.RefreshPostLoad();
        foreach (MongoId jacketId in new[] { BalanceConstants.StandardJacketTemplateId, BalanceConstants.LabyrinthJacketTemplateId })
        {
            Assert.Equal(4, maniac.GridFeature.GetVanillaGridArea(jacketId));
            Assert.Equal(9, maniac.GridFeature.GetPostGridArea(jacketId));
        }

        // 2. Standard Duffle Bag (4x3, MaxCount 3) raises MaxCount -> 4 matching Advanced Duffle (4x3, MaxCount 4) without resizing H/V
        Assert.Equal((4, 3, 4), ContainerLootSimulator.ReadContainerGridLimits(maniac.Environment.TemplateTable, BalanceConstants.StandardDuffleBagTemplateId));
        Assert.Equal((4, 3, 4), ContainerLootSimulator.ReadContainerGridLimits(maniac.Environment.TemplateTable, BalanceConstants.AdvancedDuffleBagTemplateId));
        Assert.Equal(12, maniac.GridFeature.GetVanillaGridArea(BalanceConstants.StandardDuffleBagTemplateId));
        Assert.Equal(12, maniac.GridFeature.GetPostGridArea(BalanceConstants.StandardDuffleBagTemplateId));

        // 3. Dead Scavs (5x5, MaxCount 8), Filing Cabinet Drawers (2x2, MaxCount 1), and Safes remain 100% untouched across all remaining templates
        foreach (MongoId untouchedId in new[]
                 {
                     BalanceConstants.StandardDeadScavTemplateId,
                     BalanceConstants.LabyrinthDeadScavTemplateId,
                     BalanceConstants.FilingCabinetDrawerTemplateId,
                     BalanceConstants.StandardSafeTemplateId,
                     BalanceConstants.TerragroupSafeTemplateId,
                     BalanceConstants.GroundZeroLiftSafeTemplateId
                 })
        {
            Assert.Equal(
                ContainerLootSimulator.ReadContainerGridLimits(vanillaEnv.TemplateTable, untouchedId),
                ContainerLootSimulator.ReadContainerGridLimits(maniac.Environment.TemplateTable, untouchedId));
            int vanillaArea = vanillaEnv.TemplateTable.Items[untouchedId].Properties!.Grids!.First().Properties is { } gp
                ? (gp.CellsH ?? 1) * (gp.CellsV ?? 1)
                : 0;
            Assert.Equal(vanillaArea, maniac.GridFeature.GetVanillaGridArea(untouchedId));
            Assert.Equal(vanillaArea, maniac.GridFeature.GetPostGridArea(untouchedId));
        }

        // 4. Early-mod uncapped templates (MaxCount == 0, -1, or null) stay uncapped even when Jackets expand 2x2 -> 3x3 or Duffles configure 4-item rolls
        foreach (double? uncappedMaxCount in new double?[] { 0.0, -1.0, null })
        {
            var uncappedEnv = snapshot.CreateFreshEnvironment();
            GridProperties jGrid = uncappedEnv.TemplateTable.Items[BalanceConstants.StandardJacketTemplateId].Properties!.Grids!.First().Properties!;
            GridProperties dGrid = uncappedEnv.TemplateTable.Items[BalanceConstants.StandardDuffleBagTemplateId].Properties!.Grids!.First().Properties!;
            jGrid.MaxCount = uncappedMaxCount;
            dGrid.MaxCount = uncappedMaxCount;

            var uncappedGridFeature = new ContainerGridFeature(
                maniac.ConfigProvider,
                uncappedEnv.TemplateTable,
                TestLoggerProxy.Create<ContainerGridFeature>());
            uncappedGridFeature.Apply();

            Assert.Equal(3, jGrid.CellsH);
            Assert.Equal(3, jGrid.CellsV);
            Assert.Equal(uncappedMaxCount, jGrid.MaxCount);
            Assert.Equal(4, dGrid.CellsH);
            Assert.Equal(3, dGrid.CellsV);
            Assert.Equal(uncappedMaxCount, dGrid.MaxCount);
        }
    }

    [Fact]
    public async Task Plugins_CatchAndLogBoundaries_EnabledFalseZeroMutation_AndModdedMapFallbackKey()
    {
        var snapshot = SptDatabaseLoader.LoadSyntheticFixture();

        // 1. enabled: false performs ZERO mutations across EarlyPlugin and LatePlugin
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
            ConfigLoader.Resolve(new KeysInLootConfig
            {
                Enabled = false,
                Preset = "Custom",
                BanKeysFromFlea = true,
                BanKeysFromFence = true,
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
        var disabledEcon = new EconomyFeature(
            disabledConfig,
            disabledCatalog,
            disabledEnv.TemplateTable,
            disabledEnv.TraderConfig,
            disabledEnv.RagfairConfig,
            TestLoggerProxy.Create<EconomyFeature>());
        var disabledGrid = new ContainerGridFeature(
            disabledConfig,
            disabledEnv.TemplateTable,
            TestLoggerProxy.Create<ContainerGridFeature>());
        var disabledLocationSpy = new RecordingLocationFeature(order: 10);

        var (earlyDisabledLogger, earlyDisabledRecorder) = TestLoggerProxy.CreateRecording<KeysInLootEarlyPlugin>();
        var earlyDisabled = new KeysInLootEarlyPlugin(
            disabledConfig,
            disabledCatalog,
            [disabledEcon, disabledGrid],
            earlyDisabledLogger);
        var lateDisabled = new KeysInLootLatePlugin(
            disabledConfig,
            disabledCatalog,
            disabledEnv.LocationTable,
            disabledEnv.LocationConfig,
            [disabledGrid, disabledEcon],
            [disabledLocationSpy],
            TestLoggerProxy.Create<KeysInLootLatePlugin>());

        await earlyDisabled.OnLoadAsync(CancellationToken.None);
        await lateDisabled.OnLoadAsync(CancellationToken.None);

        Assert.False(disabledCatalog.IsHydrated);
        Assert.Empty(disabledLocationSpy.Calls);
        Assert.Empty(disabledEnv.RagfairConfig.Dynamic.Blacklist.Custom);
        Assert.True(disabledEnv.TemplateTable.Items[LabsAccessCardId].Properties!.CanSellOnRagfair);
        Assert.Equal(disabledBaselineFence, disabledEnv.TraderConfig.Fence!.Blacklist!.Count);
        Assert.Equal(
            disabledBaselineJacketGrid,
            ContainerLootSimulator.ReadContainerGridLimits(disabledEnv.TemplateTable, BalanceConstants.StandardJacketTemplateId));
        Assert.Equal(
            disabledBaselineHandbook[LabsAccessCardId],
            disabledEnv.TemplateTable.Handbook.Items.First(h => h.Id == LabsAccessCardId).Price!.Value);
        Assert.Equal(disabledBaselinePrices[LabsAccessCardId], disabledEnv.TemplateTable.Prices[LabsAccessCardId]);
        Assert.Contains(earlyDisabledRecorder.Entries, e => e.Level == "Warning" && e.Message.Contains("disabled", StringComparison.OrdinalIgnoreCase));

        // 2. EarlyPlugin & LatePlugin catch-and-log boundaries isolate throwing features so healthy features execute,
        //    and LatePlugin forwards fallbackMapKey (mapKey) on modded maps whose Base.Id differs from LocationTable key.
        var env = snapshot.CreateFreshEnvironment();
        var enabledConfig = new ConfigProvider(
            ConfigLoader.Resolve(new KeysInLootConfig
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
        var (earlyLogger, earlyRecorder) = TestLoggerProxy.CreateRecording<KeysInLootEarlyPlugin>();
        var earlyPlugin = new KeysInLootEarlyPlugin(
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
            env.TraderConfig,
            env.RagfairConfig,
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
                new OwnedKeyDampeningFeature(env.TemplateTable),
                new ActiveQuestBoostFeature()
            ]),
            grid,
            new ItemFilterService(env.ItemConfig),
            env.LocationConfig,
            TestLoggerProxy.Create<ContainerLootFeature>());

        var throwingPostLoad = new ThrowingPostLoadFeature(order: 1);
        var throwingLocation = new ThrowingLocationFeature(order: 1);
        var recordingLocation = new RecordingLocationFeature(order: 2);
        var (lateLogger, lateRecorder) = TestLoggerProxy.CreateRecording<KeysInLootLatePlugin>();
        var latePlugin = new KeysInLootLatePlugin(
            enabledConfig,
            catalog,
            env.LocationTable,
            env.LocationConfig,
            [throwingPostLoad, grid, econ],
            [throwingLocation, recordingLocation, containerLoot],
            lateLogger);

        await latePlugin.OnLoadAsync(CancellationToken.None);

        Assert.Contains(lateRecorder.Entries, e => e.Level == "Error" && e.Message.Contains(nameof(ThrowingPostLoadFeature), StringComparison.Ordinal));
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

    [Fact]
    public async Task LatePlugin_PostLoad_ShouldRehydrateLateKeysAndDurability_RefreshGridsNonDestructively_AndWarnUnmatchedMaps()
    {
        var snapshot = SptDatabaseLoader.LoadSyntheticFixture();
        var env = snapshot.CreateFreshEnvironment();

        var lateModdedKeyId = new MongoId("eeeeeeeeeeeeeeeeeeeeeee1");
        var lateCustomContainerId = new MongoId("eeeeeeeeeeeeeeeeeeeeeee2");

        var configProvider = new ConfigProvider(
            ConfigLoader.Resolve(new KeysInLootConfig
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
            env.TraderConfig,
            env.RagfairConfig,
            TestLoggerProxy.Create<EconomyFeature>());
        var grid = new ContainerGridFeature(
            configProvider,
            env.TemplateTable,
            TestLoggerProxy.Create<ContainerGridFeature>());

        var earlyPlugin = new KeysInLootEarlyPlugin(
            configProvider,
            keyCatalog,
            [econ, grid],
            TestLoggerProxy.Create<KeysInLootEarlyPlugin>());

        // 499,900: EarlyPlugin hydrates 231 keys and expands 2x2 Jacket -> 3x3
        await earlyPlugin.OnLoadAsync(CancellationToken.None);
        Assert.Equal(231, keyCatalog.Keys.Count);
        Assert.Equal(4, grid.GetVanillaGridArea(BalanceConstants.StandardJacketTemplateId));
        Assert.Equal(9, grid.GetPostGridArea(BalanceConstants.StandardJacketTemplateId));
        Assert.Equal(4, grid.GetVanillaGridArea(BalanceConstants.FilingCabinetDrawerTemplateId));
        Assert.Equal(4, grid.GetPostGridArea(BalanceConstants.FilingCabinetDrawerTemplateId));

        // 500,001..999,999: Simulate late mods adding a key, editing key durability, resizing grids, adding a custom container & map
        SptDatabaseLoader.RegisterModdedKeyTemplate(
            env.TemplateTable,
            lateModdedKeyId,
            BalanceConstants.KeyMechanicalBaseclassId,
            handbookPrice: 150_000.0,
            rarityPvE: "Rare",
            maxUses: 12,
            name: "LateModdedKey");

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

        var (lateLogger, lateRecorder) = TestLoggerProxy.CreateRecording<KeysInLootLatePlugin>();
        var latePlugin = new KeysInLootLatePlugin(
            configProvider,
            keyCatalog,
            env.LocationTable,
            env.LocationConfig,
            [grid, econ],
            [],
            lateLogger);

        // 1,000,000: LatePlugin re-hydrates catalog, refreshes grids non-destructively, and validates mapMultipliers
        await latePlugin.OnLoadAsync(CancellationToken.None);

        // Catalog picked up late modded key + late durability override
        Assert.Equal(232, keyCatalog.Keys.Count);
        Assert.True(keyCatalog.ById.TryGetValue(lateModdedKeyId, out KeyDescriptor? lateDesc));
        Assert.Equal(KeyRarity.Rare, lateDesc!.Rarity);
        Assert.Equal(12, lateDesc.MaxUses);
        Assert.Equal(77, keyCatalog.ById[Dorm314MarkedKeyId].MaxUses);

        // Jacket (expanded by KeysInLoot in Apply): pre-mod vanilla area 4 preserved, post area 9 preserved, template not mutated again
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

        // If a late mod further resizes a KeysInLoot-expanded Jacket (3x3 -> 4x4), RefreshPostLoad updates post area while keeping vanilla area = 4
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
    public async Task LatePlugin_PostLoad_PerKeyOverrides_ShouldLogResolvedNames_AndWarnOnUnknownQuestIdZeroTierCap1QuestExclusionAndLooseBoostOff()
    {
        // Verify single public [Injectable] constructor requiring LocationConfig without default values
        System.Reflection.ConstructorInfo lateCtor = Assert.Single(typeof(KeysInLootLatePlugin).GetConstructors());
        Assert.Contains(lateCtor.GetParameters(), static p => p.ParameterType == typeof(SPTarkov.Server.Core.Models.Spt.Config.LocationConfig) && !p.HasDefaultValue);

        var snapshot = SptDatabaseLoader.LoadSyntheticFixture();

        // 1. Clean configuration with Rare/UltraRare mechanical boosts (including explicit 1.0x) and non-quest exclusion:
        //    logs resolved <Name> (<Id>) summary lines and emits ZERO warnings.
        var cleanEnv = snapshot.CreateFreshEnvironment();
        var probeCatalog = new KeyCatalog(
            new ConfigProvider(ConfigLoader.Resolve(new KeysInLootConfig()), AppContext.BaseDirectory),
            cleanEnv.TemplateTable,
            new ItemFilterService(cleanEnv.ItemConfig),
            TestLoggerProxy.Create<KeyCatalog>());
        probeCatalog.Hydrate();

        KeyDescriptor nonQuestExcl = probeCatalog.Keys.First(static k => k.QuestIds.Count == 0 && k.Rarity == KeyRarity.Common);
        KeyDescriptor explicitOneRare = probeCatalog.Keys.First(static k => k.QuestIds.Count == 0 && k.Rarity == KeyRarity.Rare && k.Kind == KeyKind.Key);
        KeyDescriptor dorm314 = probeCatalog.ById[Dorm314MarkedKeyId];

        var cleanConfig = new ConfigProvider(
            ConfigLoader.Resolve(new KeysInLootConfig
            {
                Preset = "Balanced",
                ExcludedKeys = [nonQuestExcl.Id.ToString()],
                KeyMultipliers = new Dictionary<string, double?>
                {
                    [dorm314.Id.ToString()] = 5.0,
                    [explicitOneRare.Id.ToString()] = 1.0
                }
            }),
            AppContext.BaseDirectory);
        var cleanCatalog = new KeyCatalog(cleanConfig, cleanEnv.TemplateTable, new ItemFilterService(cleanEnv.ItemConfig), TestLoggerProxy.Create<KeyCatalog>());
        var (cleanLogger, cleanRecorder) = TestLoggerProxy.CreateRecording<KeysInLootLatePlugin>();
        var cleanLate = new KeysInLootLatePlugin(
            cleanConfig,
            cleanCatalog,
            cleanEnv.LocationTable,
            cleanEnv.LocationConfig,
            [],
            [],
            cleanLogger);

        await cleanLate.OnLoadAsync(CancellationToken.None);

        Assert.DoesNotContain(cleanRecorder.Entries, static e => e.Level is "Warning" or "Error");
        Assert.Contains(
            cleanRecorder.Entries,
            e => e.Level == "Info"
                 && e.Message.Contains(nonQuestExcl.Name, StringComparison.Ordinal)
                 && e.Message.Contains(nonQuestExcl.Id.ToString(), StringComparison.Ordinal));
        Assert.Contains(
            cleanRecorder.Entries,
            e => e.Level == "Info"
                 && e.Message.Contains(dorm314.Name, StringComparison.Ordinal)
                 && e.Message.Contains(explicitOneRare.Name, StringComparison.Ordinal));

        // 2. Footgun warnings on Balanced (protectCappedWorldKeySpawns: true, enableLooseKeyBoost: false):
        //    (a) copied questId + unloaded/1-RUB ID absent from KeyCatalog
        //    (b) UltraRare Keycard (0.0 outside Safes on Balanced) + Common key (0.0 in Safes)
        //    (c) boosted cap=1 world key (Relaxation / LootMaxSpawnLimits == 1)
        //    (d) excluded quest key (Unknown key) + enableLooseKeyBoost: false
        var warnEnv = snapshot.CreateFreshEnvironment();
        var dorm206Id = new MongoId("5780cfa52459777dfb276eb1");
        var unknownKeyId = new MongoId("593962ca86f774068014d9af");
        MongoId copiedQuestId = probeCatalog.ById[dorm206Id].QuestIds.First();
        var unloadedModKeyId = new MongoId("f99999999999999999999999");
        KeyDescriptor ultraRareCard = probeCatalog.Keys.First(static k => k.Kind == KeyKind.Keycard && k.Rarity == KeyRarity.UltraRare);
        KeyDescriptor commonKey = probeCatalog.Keys.First(k => k.Kind == KeyKind.Key && k.Rarity == KeyRarity.Common && k.Id != unknownKeyId);
        MongoId capOneWorldKeyId = warnEnv.LocationConfig.LootMaxSpawnLimits.Values
            .SelectMany(static m => m)
            .First(kv => kv.Value == BalanceConstants.SingleCopyWorldSpawnCap && probeCatalog.ById.ContainsKey(kv.Key))
            .Key;
        KeyDescriptor capOneDesc = probeCatalog.ById[capOneWorldKeyId];

        var warnConfig = new ConfigProvider(
            ConfigLoader.Resolve(new KeysInLootConfig
            {
                Preset = "Balanced",
                ProtectCappedWorldKeySpawns = true,
                EnableLooseKeyBoost = false,
                ExcludedKeys =
                [
                    unknownKeyId.ToString(),
                    copiedQuestId.ToString()
                ],
                KeyMultipliers = new Dictionary<string, double?>
                {
                    [unloadedModKeyId.ToString()] = 3.0,
                    [ultraRareCard.Id.ToString()] = 8.0,
                    [commonKey.Id.ToString()] = 4.0,
                    [capOneDesc.Id.ToString()] = 6.0
                }
            }),
            AppContext.BaseDirectory);
        var warnCatalog = new KeyCatalog(warnConfig, warnEnv.TemplateTable, new ItemFilterService(warnEnv.ItemConfig), TestLoggerProxy.Create<KeyCatalog>());
        var (warnLogger, warnRecorder) = TestLoggerProxy.CreateRecording<KeysInLootLatePlugin>();
        var warnLate = new KeysInLootLatePlugin(
            warnConfig,
            warnCatalog,
            warnEnv.LocationTable,
            warnEnv.LocationConfig,
            [],
            [],
            warnLogger);

        await warnLate.OnLoadAsync(CancellationToken.None);

        // (a) Absent IDs warning mentions both IDs plus questIds, 1 RUB puzzle keys, and unloaded mods
        Assert.Contains(
            warnRecorder.Entries,
            e => e.Level == "Warning"
                 && e.Message.Contains(copiedQuestId.ToString(), StringComparison.Ordinal)
                 && e.Message.Contains(unloadedModKeyId.ToString(), StringComparison.Ordinal)
                 && e.Message.Contains("questIds", StringComparison.Ordinal)
                 && e.Message.Contains("1 RUB", StringComparison.Ordinal));

        // (b) Zero-tier warnings: UltraRare Keycard outside Safes + Common key in Safes
        Assert.Contains(
            warnRecorder.Entries,
            e => e.Level == "Warning"
                 && e.Message.Contains(ultraRareCard.Name, StringComparison.Ordinal)
                 && e.Message.Contains("Safe", StringComparison.Ordinal));
        Assert.Contains(
            warnRecorder.Entries,
            e => e.Level == "Warning"
                 && e.Message.Contains(commonKey.Name, StringComparison.Ordinal)
                 && e.Message.Contains("Safe", StringComparison.Ordinal));

        // (c) Boosted cap=1 world key warning
        Assert.Contains(
            warnRecorder.Entries,
            e => e.Level == "Warning"
                 && e.Message.Contains(capOneDesc.Name, StringComparison.Ordinal)
                 && e.Message.Contains("protectCappedWorldKeySpawns", StringComparison.Ordinal));

        // (d) Excluded quest key + enableLooseKeyBoost: false warnings
        Assert.Contains(
            warnRecorder.Entries,
            e => e.Level == "Warning"
                 && e.Message.Contains(probeCatalog.ById[unknownKeyId].Name, StringComparison.Ordinal)
                 && e.Message.Contains("quest", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(
            warnRecorder.Entries,
            e => e.Level == "Warning"
                 && e.Message.Contains("enableLooseKeyBoost", StringComparison.Ordinal));

        // 3. Custom 0.0 across ALL containers (both non-Safe and Safe tier ratios == 0.0) warns accordingly
        var allZeroEnv = snapshot.CreateFreshEnvironment();
        var allZeroConfig = new ConfigProvider(
            ConfigLoader.Resolve(new KeysInLootConfig
            {
                Preset = "Custom",
                Custom = new CustomPresetConfig
                {
                    TierRatios = new TierRatiosDto
                    {
                        Key = new RarityWeightsDto { UltraRare = 0.0 },
                        SafeKey = new RarityWeightsDto { UltraRare = 0.0 }
                    }
                },
                KeyMultipliers = new Dictionary<string, double?> { [dorm314.Id.ToString()] = 10.0 }
            }),
            AppContext.BaseDirectory);
        var allZeroCatalog = new KeyCatalog(allZeroConfig, allZeroEnv.TemplateTable, new ItemFilterService(allZeroEnv.ItemConfig), TestLoggerProxy.Create<KeyCatalog>());
        var (allZeroLogger, allZeroRecorder) = TestLoggerProxy.CreateRecording<KeysInLootLatePlugin>();
        var allZeroLate = new KeysInLootLatePlugin(
            allZeroConfig,
            allZeroCatalog,
            allZeroEnv.LocationTable,
            allZeroEnv.LocationConfig,
            [],
            [],
            allZeroLogger);

        await allZeroLate.OnLoadAsync(CancellationToken.None);
        Assert.Contains(
            allZeroRecorder.Entries,
            e => e.Level == "Warning"
                 && e.Message.Contains(dorm314.Name, StringComparison.Ordinal)
                 && e.Message.Contains("all containers", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task NonExtractiveLocations_SandboxStartAndTerminal_ShouldSkipFeatureRegistration_InjectZeroKeys_AndSuppressUnmatchedMapWarnings()
    {
        var snapshot = SptDatabaseLoader.LoadSyntheticFixture();
        var env = snapshot.CreateFreshEnvironment();

        var configProvider = new ConfigProvider(
            ConfigLoader.Resolve(new KeysInLootConfig
            {
                Preset = "Balanced",
                MapMultipliers = new Dictionary<string, double>
                {
                    ["terminal"] = 0.0,
                    ["sandbox_start"] = 0.0,
                    ["laboratory_dark"] = 1.5,
                    ["icebreaker"] = 1.5
                }
            }),
            AppContext.BaseDirectory);

        var itemFilter = new ItemFilterService(env.ItemConfig);
        var keyCatalog = new KeyCatalog(configProvider, env.TemplateTable, itemFilter, env.QuestConfig, TestLoggerProxy.Create<KeyCatalog>());
        keyCatalog.Hydrate();

        var grid = new ContainerGridFeature(configProvider, env.TemplateTable, TestLoggerProxy.Create<ContainerGridFeature>());
        grid.Apply();

        var pipeline = new WeightPipeline([
            new LevelProgressionFeature(),
            new HomeMapAffinityFeature(),
            new OwnedKeyDampeningFeature(env.TemplateTable),
            new ActiveQuestBoostFeature()
        ]);
        var snapshotProvider = new MutableRaidSnapshotProvider();
        var containerLoot = new ContainerLootFeature(
            configProvider,
            keyCatalog,
            snapshotProvider,
            pipeline,
            grid,
            itemFilter,
            env.LocationConfig,
            ContainerLootSimulator.CreateTestSeasonalEventService(),
            TestLoggerProxy.Create<ContainerLootFeature>());
        var looseLoot = new LooseLootFeature(
            configProvider,
            keyCatalog,
            snapshotProvider,
            pipeline,
            TestLoggerProxy.Create<LooseLootFeature>());
        var spy = new RecordingLocationFeature(order: 5);

        // Snapshot pristine non-extractive container & loose probabilities before LatePlugin & direct Register calls
        Location sandboxStart = env.LocationTable.SandboxStart!;
        Location terminal = env.LocationTable.Terminal!;
        int baselineSandboxJacketItems = sandboxStart.StaticLoot!.Value![BalanceConstants.StandardJacketTemplateId].ItemDistribution!.Count();
        double baselineSandboxLooseProb = sandboxStart.LooseLoot!.Value!.Spawnpoints!.Single().Probability!.Value;
        int baselineTerminalJacketItems = terminal.StaticLoot!.Value![BalanceConstants.StandardJacketTemplateId].ItemDistribution!.Count();
        double baselineTerminalLooseProb = terminal.LooseLoot!.Value!.Spawnpoints!.Single().Probability!.Value;

        var (lateLogger, lateRecorder) = TestLoggerProxy.CreateRecording<KeysInLootLatePlugin>();
        var latePlugin = new KeysInLootLatePlugin(
            configProvider,
            keyCatalog,
            env.LocationTable,
            env.LocationConfig,
            [grid],
            [spy, containerLoot, looseLoot],
            lateLogger);

        await latePlugin.OnLoadAsync(CancellationToken.None);

        // 1. LatePlugin skips feature.Register on SandboxStart & Terminal while registering Icebreaker & LaboratoryDark
        Assert.DoesNotContain(spy.Calls, static c => string.Equals(c.FallbackMapKey, "SandboxStart", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(spy.Calls, static c => string.Equals(c.FallbackMapKey, "Terminal", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(spy.Calls, static c => string.Equals(c.FallbackMapKey, "Icebreaker", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(spy.Calls, static c => string.Equals(c.FallbackMapKey, "LaboratoryDark", StringComparison.OrdinalIgnoreCase));

        // 2. CollectMatchableMapSlugs runs BEFORE skipping Register so mapMultipliers["terminal"] and ["sandbox_start"] emit 0 warnings
        Assert.DoesNotContain(lateRecorder.Entries, static e => e.Level is "Warning" or "Error");

        // 3. Direct ContainerLootFeature.Register & LooseLootFeature.Register defense-in-depth across casing variants
        foreach (string sandboxVariant in new[] { "SandboxStart", "Sandbox_start", "sandbox_start" })
        {
            containerLoot.Register(sandboxVariant, sandboxStart, sandboxVariant);
            looseLoot.Register(sandboxVariant, sandboxStart, sandboxVariant);
        }

        containerLoot.Register("Terminal", terminal, "terminal");
        looseLoot.Register("Terminal", terminal, "terminal");

        Assert.Equal(
            baselineSandboxJacketItems,
            sandboxStart.StaticLoot.Value![BalanceConstants.StandardJacketTemplateId].ItemDistribution!.Count());
        Assert.Equal(
            baselineSandboxLooseProb,
            sandboxStart.LooseLoot.Value!.Spawnpoints!.Single().Probability!.Value,
            precision: 9);
        Assert.Equal(
            baselineTerminalJacketItems,
            terminal.StaticLoot.Value![BalanceConstants.StandardJacketTemplateId].ItemDistribution!.Count());
        Assert.Equal(
            baselineTerminalLooseProb,
            terminal.LooseLoot.Value!.Spawnpoints!.Single().Probability!.Value,
            precision: 9);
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

    private sealed class ThrowingPostLoadFeature(int order) : IPostLoadFeature
    {
        public int PostLoadOrder => order;
        public void OnPostLoad() => throw new InvalidOperationException("Simulated PostLoad failure");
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
}
