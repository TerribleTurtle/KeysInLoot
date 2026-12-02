using System.Collections.Frozen;
using System.Reflection;
using System.Runtime.CompilerServices;
using KeysInLoot.Core;
using KeysInLoot.Diagnostics;
using KeysInLoot.Features;
using SPTarkov.Common.Models.Logging;
using SPTarkov.Server.Core.Generators.Loot;
using SPTarkov.Server.Core.Helpers.InRaid;
using SPTarkov.Server.Core.Helpers.Items;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.Profile;
using SPTarkov.Server.Core.Models.Spt.Config;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Services.Items;
using SPTarkov.Server.Core.Services.Locales;
using SPTarkov.Server.Core.Services.Server;
using SPTarkov.Server.Core.Utils;
using SPTarkov.Server.Core.Utils.Cloners;
using SPTarkov.Server.Core.Utils.Json;

namespace KeysInLoot.Tests.Simulation;

public sealed record RealRaidContainerStats(
    int RaidsSimulated,
    int TotalContainersSpawned,
    double AvgContainersPerRaid,
    int TotalItemsSpawned,
    int RandomKeysSpawned,
    int ForcedKeysSpawned,
    double RandomKeysPer100SpawnedContainers,
    double TotalKeysPer100IncludingForced,
    double AvgTotalKeysPerRaid);

public sealed record WholeRaidSummaryStats(
    int RaidsSimulated,
    Dictionary<MongoId, RealRaidContainerStats> ContainerStats,
    double AvgLooseCatalogKeysPerRaid,
    int CappedWorldKeyContainerDrops);

/// <summary>
/// Boots SPT 4.1.6's actual compiled <see cref="LocationLootGenerator"/> against a live read-only
/// <c>SPT_Data</c> directory—including <c>GenerateLocationLoot</c> (both static containers AND loose world
/// spawns, weapon presets, seasonal event exclusions, and per-raid <c>CounterTrackerHelper</c>
/// <c>LootMaxSpawnLimits</c>)—to verify 1:1 raid parity.
/// </summary>
public sealed class RealSptRaidEngineHarness
{
    private readonly LocationLootGenerator _generator;
    private readonly LocationTable _locationTable;
    private readonly LocationConfig _locationConfig;
    private readonly CounterTrackerHelper _counterTracker;
    private readonly ICloner _cloner;
    private readonly Dictionary<string, Dictionary<string, IEnumerable<StaticAmmoDetails>>> _staticAmmoByMap;
    private readonly TestLoggerProxy _generatorLoggerRecorder;
    private readonly TestLoggerProxy _receiptLoggerRecorder;
    private readonly TestLoggerProxy _containerLoggerRecorder;
    private readonly TestLoggerProxy _looseLoggerRecorder;

    public KeyCatalog KeyCatalog { get; }
    public MutableRaidSnapshotProvider SnapshotProvider { get; }
    public LocationLootGenerator Generator => _generator;
    public LocationTable LocationTable => _locationTable;
    public LocationConfig LocationConfig => _locationConfig;
    public IReadOnlyList<(string Level, string Message)> GeneratorLogEntries => _generatorLoggerRecorder.Entries;
    public IReadOnlyList<(string Level, string Message)> ReceiptLogEntries => _receiptLoggerRecorder.Entries;
    public IReadOnlyList<(string Level, string Message)> ContainerLogEntries => _containerLoggerRecorder.Entries;
    public IReadOnlyList<(string Level, string Message)> LooseLogEntries => _looseLoggerRecorder.Entries;

    public void ClearGeneratorLogs() => _generatorLoggerRecorder.Entries.Clear();
    public void ClearReceiptLogs()
    {
        _receiptLoggerRecorder.Entries.Clear();
        _containerLoggerRecorder.Entries.Clear();
        _looseLoggerRecorder.Entries.Clear();
    }

    private RealSptRaidEngineHarness(
        LocationLootGenerator generator,
        LocationTable locationTable,
        LocationConfig locationConfig,
        CounterTrackerHelper counterTracker,
        ICloner cloner,
        Dictionary<string, Dictionary<string, IEnumerable<StaticAmmoDetails>>> staticAmmoByMap,
        KeyCatalog keyCatalog,
        MutableRaidSnapshotProvider snapshotProvider,
        TestLoggerProxy generatorLoggerRecorder,
        TestLoggerProxy receiptLoggerRecorder,
        TestLoggerProxy containerLoggerRecorder,
        TestLoggerProxy looseLoggerRecorder)
    {
        _generator = generator;
        _locationTable = locationTable;
        _locationConfig = locationConfig;
        _counterTracker = counterTracker;
        _cloner = cloner;
        _staticAmmoByMap = staticAmmoByMap;
        KeyCatalog = keyCatalog;
        SnapshotProvider = snapshotProvider;
        _generatorLoggerRecorder = generatorLoggerRecorder;
        _receiptLoggerRecorder = receiptLoggerRecorder;
        _containerLoggerRecorder = containerLoggerRecorder;
        _looseLoggerRecorder = looseLoggerRecorder;
    }

    public static async Task<RealSptRaidEngineHarness> CreateAsync(
        string sptDataPath,
        string presetName = "Balanced",
        Action<KeysInLootConfig>? configure = null,
        Func<string, RaidSnapshot>? snapshotFactory = null,
        bool cacheStaticLoot = false,
        IRaidSnapshotProvider? customSnapshotProvider = null)
    {
        string root = System.IO.Path.GetFullPath(sptDataPath);
        JsonUtil jsonUtil = SptDatabaseLoader.CreateSptJsonUtil();
        var cloner = new SPTarkov.Server.Core.Utils.Cloners.FastCloner();

        var items = jsonUtil.DeserializeFromFile<Dictionary<MongoId, TemplateItem>>(
            System.IO.Path.Combine(root, "database", "templates", "items.json"))!;
        var handbook = jsonUtil.DeserializeFromFile<HandbookBase>(
            System.IO.Path.Combine(root, "database", "templates", "handbook.json"))!;
        var prices = jsonUtil.DeserializeFromFile<Dictionary<MongoId, double>>(
            System.IO.Path.Combine(root, "database", "templates", "prices.json"))!;
        var defaultEqPresets = jsonUtil.DeserializeFromFile<List<DefaultEquipmentPreset>>(
            System.IO.Path.Combine(root, "database", "templates", "defaultEquipmentPresets.json"))!;
        var globalTable = SptDatabaseLoader.DeserializeGlobalTableForLoot(
            jsonUtil, System.IO.Path.Combine(root, "database", "globals.json"));
        var itemCfg = jsonUtil.DeserializeFromFile<ItemConfig>(
            System.IO.Path.Combine(root, "configs", "item.json"))!;
        var traderCfg = jsonUtil.DeserializeFromFile<TraderConfig>(
            System.IO.Path.Combine(root, "configs", "trader.json"))!;
        var locCfg = jsonUtil.DeserializeFromFile<LocationConfig>(
            System.IO.Path.Combine(root, "configs", "location.json"))!;
        var seasonalCfg = jsonUtil.DeserializeFromFile<SeasonalEventConfig>(
            System.IO.Path.Combine(root, "configs", "seasonalevents.json"))!;
        var localeCfg = jsonUtil.DeserializeFromFile<LocaleConfig>(
            System.IO.Path.Combine(root, "configs", "locale.json"))!;

        var templateTable = (TemplateTable)RuntimeHelpers.GetUninitializedObject(typeof(TemplateTable));
        typeof(TemplateTable).GetProperty("Items")!.SetValue(templateTable, items);
        typeof(TemplateTable).GetProperty("Handbook")!.SetValue(templateTable, handbook);
        typeof(TemplateTable).GetProperty("Prices")!.SetValue(templateTable, prices);
        typeof(TemplateTable).GetProperty("DefaultEquipmentPresets")!.SetValue(templateTable, defaultEqPresets);
        string questsFile = System.IO.Path.Combine(root, "database", "templates", "quests.json");
        if (File.Exists(questsFile))
        {
            try
            {
                var quests = jsonUtil.DeserializeFromFile<Dictionary<MongoId, Quest>>(questsFile);
                typeof(TemplateTable).GetProperty("Quests")!.SetValue(templateTable, quests);
            }
            catch
            {
                // Optional quest name metadata for diagnostic receipts
            }
        }

        var locationTable = (LocationTable)RuntimeHelpers.GetUninitializedObject(typeof(LocationTable));
        var staticAmmoByMap = new Dictionary<string, Dictionary<string, IEnumerable<StaticAmmoDetails>>>(StringComparer.OrdinalIgnoreCase);

        var mapProps = new (string Folder, string PropName)[]
        {
            ("bigmap", nameof(LocationTable.Bigmap)),
            ("factory4_day", nameof(LocationTable.Factory4Day)),
            ("factory4_night", nameof(LocationTable.Factory4Night)),
            ("interchange", nameof(LocationTable.Interchange)),
            ("laboratory", nameof(LocationTable.Laboratory)),
            ("lighthouse", nameof(LocationTable.Lighthouse)),
            ("rezervbase", nameof(LocationTable.RezervBase)),
            ("sandbox", nameof(LocationTable.Sandbox)),
            ("sandbox_high", nameof(LocationTable.SandboxHigh)),
            ("shoreline", nameof(LocationTable.Shoreline)),
            ("tarkovstreets", nameof(LocationTable.TarkovStreets)),
            ("woods", nameof(LocationTable.Woods)),
            ("labyrinth", nameof(LocationTable.Labyrinth)),
        };

        foreach (var (folder, propName) in mapProps)
        {
            string mapDir = System.IO.Path.Combine(root, "database", "locations", folder);
            var loc = (Location)RuntimeHelpers.GetUninitializedObject(typeof(Location));
            var locBase = jsonUtil.DeserializeFromFile<LocationBase>(System.IO.Path.Combine(mapDir, "base.json"))!;
            var ammo = jsonUtil.DeserializeFromFile<Dictionary<string, IEnumerable<StaticAmmoDetails>>>(
                System.IO.Path.Combine(mapDir, "staticAmmo.json")) ?? new();
            staticAmmoByMap[folder] = ammo;

            string staticsFile = System.IO.Path.Combine(mapDir, "statics.json");
            if (File.Exists(staticsFile))
            {
                var statics = jsonUtil.DeserializeFromFile<StaticContainer>(staticsFile);
                typeof(Location).GetProperty("Statics")!.SetValue(loc, statics);
            }

            var rawStaticLoot = jsonUtil.DeserializeFromFile<Dictionary<MongoId, StaticLootDetails>>(
                System.IO.Path.Combine(mapDir, "staticLoot.json"))!;
            var rawStaticCont = jsonUtil.DeserializeFromFile<StaticContainerDetails>(
                System.IO.Path.Combine(mapDir, "staticContainers.json"))!;
            var rawLooseLoot = jsonUtil.DeserializeFromFile<LooseLoot>(
                System.IO.Path.Combine(mapDir, "looseLoot.json"))!;

            Dictionary<MongoId, StaticLootDetails>? cachedStatic = cacheStaticLoot ? cloner.Clone(rawStaticLoot)! : null;

            typeof(Location).GetProperty("Base")!.SetValue(loc, locBase);
            typeof(Location).GetProperty("StaticAmmo")!.SetValue(loc, ammo);
            typeof(Location).GetProperty("StaticLoot")!.SetValue(loc,
                new LazyLoad<Dictionary<MongoId, StaticLootDetails>>(() => cachedStatic ?? cloner.Clone(rawStaticLoot)!, false));
            typeof(Location).GetProperty("StaticContainers")!.SetValue(loc,
                new LazyLoad<StaticContainerDetails>(() => cloner.Clone(rawStaticCont)!, false));
            typeof(Location).GetProperty("LooseLoot")!.SetValue(loc,
                new LazyLoad<LooseLoot>(() => cloner.Clone(rawLooseLoot)!, false));

            typeof(LocationTable).GetProperty(propName)!.SetValue(locationTable, loc);
        }

        // Wire SPT 4.1.6's actual services
        var rand = new RandomUtil(ValueSafeNoOpProxy.Create<ISptLogger<RandomUtil>>(), cloner);
        var localeTable = (LocaleTable)RuntimeHelpers.GetUninitializedObject(typeof(LocaleTable));
        typeof(LocaleTable).GetProperty("Global")!.SetValue(localeTable, new Dictionary<string, LazyLoad<GlobalLocaleDictionary>>
        {
            ["en"] = new(() => new GlobalLocaleDictionary(), true)
        });
        typeof(LocaleTable).GetProperty("Languages")!.SetValue(localeTable, new Dictionary<string, string> { ["en"] = "English" });

        var localeSvc = new LocaleService(ValueSafeNoOpProxy.Create<ISptLogger<LocaleService>>(), localeTable, localeCfg);
        var serverLocSvc = new InMemoryServerLocalisationService(rand, localeSvc, jsonUtil);
        var itemFilter = new ItemFilterService(itemCfg);
        var seasonalSvc = new SeasonalEventService(
            ValueSafeNoOpProxy.Create<ISptLogger<SeasonalEventService>>(),
            localeTable, globalTable, null!, locationTable, null!, null!, serverLocSvc,
            null!, null!, locCfg, null!, seasonalCfg, null!, rand);

        // Execute real KeysInLoot v2.0.0 EarlyPlugin + LatePlugin
        var rawConfig = new KeysInLootConfig
        {
            ConfigVersion = BalanceConstants.CurrentConfigVersion,
            Enabled = true,
            Preset = presetName
        };
        configure?.Invoke(rawConfig);
        var configProvider = new ConfigProvider(ConfigLoader.Resolve(rawConfig), AppContext.BaseDirectory);

        var keyCatalog = new KeyCatalog(configProvider, templateTable, itemFilter, TestLoggerProxy.Create<KeyCatalog>());
        var snapshotProvider = new MutableRaidSnapshotProvider();
        if (snapshotFactory != null)
        {
            snapshotProvider.Factory = snapshotFactory;
        }
        IRaidSnapshotProvider effectiveSnapshotProvider = customSnapshotProvider ?? snapshotProvider;

        var weightPipeline = new WeightPipeline([
            new LevelProgressionFeature(),
            new HomeMapAffinityFeature(),
            new OwnedKeyDampeningFeature(templateTable),
            new ActiveQuestBoostFeature()
        ]);

        var ragfairBlacklist = (RagfairBlacklist)RuntimeHelpers.GetUninitializedObject(typeof(RagfairBlacklist));
        ragfairBlacklist.Custom = [];
        var dynRagfair = (Dynamic)RuntimeHelpers.GetUninitializedObject(typeof(Dynamic));
        dynRagfair.Blacklist = ragfairBlacklist;
        var ragfairCfg = (RagfairConfig)RuntimeHelpers.GetUninitializedObject(typeof(RagfairConfig));
        typeof(RagfairConfig).GetProperty("Dynamic")!.SetValue(ragfairCfg, dynRagfair);

        var economyFeature = new EconomyFeature(
            configProvider, keyCatalog, templateTable, traderCfg, ragfairCfg,
            TestLoggerProxy.Create<EconomyFeature>());
        var gridFeature = new ContainerGridFeature(configProvider, templateTable, TestLoggerProxy.Create<ContainerGridFeature>());
        var (containerLogger, containerRecorder) = TestLoggerProxy.CreateRecording<ContainerLootFeature>();
        var containerLootFeature = new ContainerLootFeature(
            configProvider, keyCatalog, effectiveSnapshotProvider, weightPipeline, gridFeature, itemFilter, locCfg,
            seasonalSvc, containerLogger);
        var (looseLogger, looseRecorder) = TestLoggerProxy.CreateRecording<LooseLootFeature>();
        var looseLootFeature = new LooseLootFeature(
            configProvider, keyCatalog, effectiveSnapshotProvider, weightPipeline, looseLogger);

        var profileActivityService = new SPTarkov.Server.Core.Services.Profile.ProfileActivityService(new TimeUtil());
        var (receiptLogger, receiptRecorder) = TestLoggerProxy.CreateRecording<RaidLootReceiptFeature>();
        var receiptFeature = new RaidLootReceiptFeature(
            configProvider, keyCatalog, templateTable, locationTable, locCfg, itemFilter, profileActivityService, receiptLogger);

        var earlyPlugin = new KeysInLootEarlyPlugin(
            configProvider, keyCatalog, [economyFeature, gridFeature], TestLoggerProxy.Create<KeysInLootEarlyPlugin>());
        var latePlugin = new KeysInLootLatePlugin(
            configProvider, keyCatalog, locationTable, [gridFeature, economyFeature], [containerLootFeature, looseLootFeature],
            TestLoggerProxy.Create<KeysInLootLatePlugin>());
        var diagnosticPlugin = new KeysInLootDiagnosticPlugin(
            configProvider, receiptFeature, TestLoggerProxy.Create<KeysInLootDiagnosticPlugin>());

        await earlyPlugin.OnLoadAsync(CancellationToken.None);
        await latePlugin.OnLoadAsync(CancellationToken.None);
        await diagnosticPlugin.OnLoadAsync(CancellationToken.None);

        var hbHelperType = typeof(ItemHelper).GetConstructors()[0].GetParameters()[3].ParameterType;
        var hbHelper = RuntimeHelpers.GetUninitializedObject(hbHelperType);

        var baseClassSvc = new ItemBaseClassService(ValueSafeNoOpProxy.Create<ISptLogger<ItemBaseClassService>>(), templateTable, serverLocSvc);
        baseClassSvc.HydrateItemBaseClassCache();

        var itemHelper = (ItemHelper)Activator.CreateInstance(typeof(ItemHelper),
        [
            ValueSafeNoOpProxy.Create<ISptLogger<ItemHelper>>(),
            templateTable,
            rand,
            hbHelper,
            baseClassSvc,
            itemFilter,
            serverLocSvc,
            localeSvc,
            cloner
        ])!;
        var presetHelper = new PresetHelper(globalTable, itemHelper, cloner);
        var counterTracker = new CounterTrackerHelper();

        var (genLogger, genRecorder) = TestLoggerProxy.CreateRecording<LocationLootGenerator>();
        var generator = new LocationLootGenerator(
            genLogger,
            locationTable,
            rand,
            itemHelper,
            presetHelper,
            serverLocSvc,
            seasonalSvc,
            itemFilter,
            locCfg,
            seasonalCfg,
            counterTracker,
            cloner);

        return new RealSptRaidEngineHarness(
            generator, locationTable, locCfg, counterTracker, cloner, staticAmmoByMap, keyCatalog, snapshotProvider,
            genRecorder, receiptRecorder, containerRecorder, looseRecorder);
    }

    public WholeRaidSummaryStats SimulateWholeRaids(
        string mapFolder,
        int raidCount,
        IReadOnlyCollection<MongoId> trackedContainerIds)
    {
        var trackedSet = trackedContainerIds.ToHashSet();
        var countsByContainer = trackedSet.ToDictionary(
            static id => id,
            static _ => (Containers: 0, Items: 0, RandomKeys: 0, ForcedKeys: 0));

        string locId = mapFolder.ToLowerInvariant();
        Location loc = _locationTable.GetLocation(locId)
                       ?? throw new InvalidOperationException($"Location '{locId}' not found.");

        var forcedPairs = (loc.StaticContainers?.Value?.StaticForced ?? [])
            .Where(static f => !string.IsNullOrEmpty(f.ContainerId))
            .Select(static f => (ContainerId: f.ContainerId!, f.ItemTpl))
            .ToHashSet();

        var cappedKeyIds = (_locationConfig.LootMaxSpawnLimits ?? [])
            .SelectMany(static kv => kv.Value ?? [])
            .Where(kv => kv.Value == BalanceConstants.SingleCopyWorldSpawnCap && KeyCatalog.ById.ContainsKey(kv.Key))
            .Select(static kv => kv.Key)
            .ToHashSet();

        int totalLooseCatalogKeys = 0;
        int cappedContainerDrops = 0;

        for (int r = 0; r < raidCount; r++)
        {
            IEnumerable<SpawnpointTemplate> spawned = _generator.GenerateLocationLoot(locId);

            foreach (SpawnpointTemplate sp in spawned)
            {
                var itemList = sp.Items?.ToList();
                if (itemList is not { Count: > 0 })
                {
                    continue;
                }

                MongoId rootTpl = itemList[0].Template;
                bool isContainerSpawn = sp.IsContainer == true || trackedSet.Contains(rootTpl);

                if (isContainerSpawn)
                {
                    var rootId = itemList[0].Id;

                    for (int i = 1; i < itemList.Count; i++)
                    {
                        var child = itemList[i];
                        if (!string.IsNullOrEmpty(child.ParentId) && child.ParentId == rootId && child.SlotId == "main")
                        {
                            if (cappedKeyIds.Contains(child.Template))
                            {
                                cappedContainerDrops++;
                            }
                        }
                    }

                    if (!trackedSet.Contains(rootTpl))
                    {
                        continue;
                    }

                    int rootLootItems = 0;
                    int randomKeyItems = 0;
                    int forcedKeyItems = 0;
                    var creditedForcedTpls = new HashSet<MongoId>();

                    for (int i = 1; i < itemList.Count; i++)
                    {
                        var child = itemList[i];
                        if (!string.IsNullOrEmpty(child.ParentId) && child.ParentId == rootId && child.SlotId == "main")
                        {
                            rootLootItems++;
                            if (KeyCatalog.ById.ContainsKey(child.Template))
                            {
                                if (!string.IsNullOrEmpty(sp.Id)
                                    && forcedPairs.Contains((sp.Id, child.Template))
                                    && creditedForcedTpls.Add(child.Template))
                                {
                                    forcedKeyItems++;
                                }
                                else
                                {
                                    randomKeyItems++;
                                }
                            }
                        }
                    }

                    var prev = countsByContainer[rootTpl];
                    countsByContainer[rootTpl] = (
                        prev.Containers + 1,
                        prev.Items + rootLootItems,
                        prev.RandomKeys + randomKeyItems,
                        prev.ForcedKeys + forcedKeyItems);
                }
                else if (KeyCatalog.ById.ContainsKey(rootTpl))
                {
                    totalLooseCatalogKeys++;
                }
            }
        }

        var containerStats = countsByContainer.ToDictionary(
            static kvp => kvp.Key,
            kvp =>
            {
                var (c, it, rk, fk) = kvp.Value;
                int totalK = rk + fk;
                return new RealRaidContainerStats(
                    RaidsSimulated: raidCount,
                    TotalContainersSpawned: c,
                    AvgContainersPerRaid: (double)c / raidCount,
                    TotalItemsSpawned: it,
                    RandomKeysSpawned: rk,
                    ForcedKeysSpawned: fk,
                    RandomKeysPer100SpawnedContainers: c > 0 ? (100.0 * rk / c) : 0.0,
                    TotalKeysPer100IncludingForced: c > 0 ? (100.0 * totalK / c) : 0.0,
                    AvgTotalKeysPerRaid: (double)totalK / raidCount);
            });

        return new WholeRaidSummaryStats(
            RaidsSimulated: raidCount,
            ContainerStats: containerStats,
            AvgLooseCatalogKeysPerRaid: (double)totalLooseCatalogKeys / raidCount,
            CappedWorldKeyContainerDrops: cappedContainerDrops);
    }

    private sealed class InMemoryServerLocalisationService(RandomUtil rand, LocaleService localeSvc, JsonUtil jsonUtil)
        : ServerLocalisationService(ValueSafeNoOpProxy.Create<ISptLogger<ServerLocalisationService>>(), rand, localeSvc, jsonUtil, null!)
    {
        protected override void LoadLocales()
        {
            LoadedLocales["en"] = new LazyLoad<Dictionary<string, string>>(() => new Dictionary<string, string>(), true);
            LocalesHydrated = true;
        }
    }

#pragma warning disable CA1852 // DispatchProxy.Create<T, TProxy> requires an unsealed proxy base class at runtime.
    private class ValueSafeNoOpProxy : DispatchProxy
#pragma warning restore CA1852
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            Type? ret = targetMethod?.ReturnType;
            if (ret == null || ret == typeof(void))
            {
                return null;
            }

            return ret.IsValueType ? Activator.CreateInstance(ret) : null;
        }

        public static T Create<T>() => Create<T, ValueSafeNoOpProxy>();
    }
}
