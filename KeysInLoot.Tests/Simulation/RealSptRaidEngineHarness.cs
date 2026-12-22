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

public enum RealRaidRarityBucket
{
    Common,
    Rare,
    SuperRare,
    UltraRare,
    Keycard
}

public sealed record RealRaidRarityBreakdown(
    int Common,
    int Rare,
    int SuperRare,
    int UltraRare,
    int Keycard)
{
    public static readonly RealRaidRarityBreakdown Empty = new(0, 0, 0, 0, 0);

    public int Total => Common + Rare + SuperRare + UltraRare + Keycard;

    public RealRaidRarityBreakdown Add(RealRaidRarityBreakdown other) => new(
        Common + other.Common,
        Rare + other.Rare,
        SuperRare + other.SuperRare,
        UltraRare + other.UltraRare,
        Keycard + other.Keycard);

    public RealRaidRarityBreakdown WithIncrement(RealRaidRarityBucket bucket, int delta = 1) => bucket switch
    {
        RealRaidRarityBucket.Rare => this with { Rare = Rare + delta },
        RealRaidRarityBucket.SuperRare => this with { SuperRare = SuperRare + delta },
        RealRaidRarityBucket.UltraRare => this with { UltraRare = UltraRare + delta },
        RealRaidRarityBucket.Keycard => this with { Keycard = Keycard + delta },
        _ => this with { Common = Common + delta }
    };
}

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

public sealed record RealRaidFamilyStats(
    string Family,
    int Spawned,
    int DirectItems,
    int RandomKeys,
    int ForcedKeys,
    int TotalKeys,
    double RandomPer100,
    double RandomSePer100,
    double TotalPer100,
    RealRaidRarityBreakdown RandomRarity,
    RealRaidRarityBreakdown ForcedRarity);

public sealed record RealRaidLooseStats(
    int SpawnedPoints,
    double AvgPointsPerRaid,
    int GuarKeys,
    int RolledKeys,
    int TotalLooseKeys,
    double AvgLooseKeysPerRaid,
    int CapHits,
    RealRaidRarityBreakdown AllRarity,
    RealRaidRarityBreakdown GuarRarity,
    RealRaidRarityBreakdown RolledRarity);

public sealed record RealRaidGuardrailStats(
    int CappedWorldKeyContainerDrops,
    int ExcludedSafeBankKeys,
    int SafeCommonRandomKeys,
    int HomeMapContainerRandomKeys,
    int OffMapContainerRandomKeys,
    double HomeMapContainerRandomSharePercent);

public sealed record RealRaidKeySpawnStats(
    MongoId TemplateId,
    string Name,
    string Kind,
    string Rarity,
    bool IsHomeMap,
    bool IsSingleCopyWorldCapped,
    int TotalCopies,
    int ContainerCopies,
    int LooseCopies,
    IReadOnlyDictionary<string, int> Sources);

public sealed record WholeRaidSummaryStats(
    int RaidsSimulated,
    Dictionary<MongoId, RealRaidContainerStats> ContainerStats,
    double AvgLooseCatalogKeysPerRaid,
    int CappedWorldKeyContainerDrops,
    int TotalKeys,
    int ContainerCopies,
    int LooseCopies,
    double AvgTotalKeysPerRaid,
    double AvgContainerKeysPerRaid,
    double AvgLooseKeysPerRaid,
    int TotalContainersSpawned,
    int TotalRndContainerKeys,
    int TotalFrcContainerKeys,
    int NestedContainerKeys,
    RealRaidRarityBreakdown TotalRarity,
    RealRaidRarityBreakdown ContainerRarity,
    RealRaidRarityBreakdown ContainerRandomRarity,
    RealRaidRarityBreakdown ContainerForcedRarity,
    RealRaidRarityBreakdown NestedContainerRarity,
    IReadOnlyDictionary<string, RealRaidFamilyStats> FamilyStats,
    RealRaidLooseStats Loose,
    RealRaidGuardrailStats Guardrails,
    IReadOnlyList<RealRaidKeySpawnStats> SpawnedKeys);

internal sealed record RealRaidMapStaticMetadata(
    string FolderName,
    string BaseLocationId,
    FrozenSet<string> StaticWeaponIds,
    FrozenSet<(string ContainerId, MongoId ItemTpl)> StaticForcedPairs,
    FrozenSet<string> ForcedOrGuaranteedLoosePointIds);

/// <summary>
/// Boots SPT 4.1.6's actual compiled <see cref="LocationLootGenerator"/> against a live read-only
/// <c>SPT_Data</c> directory—including <c>GenerateLocationLoot</c> (both static containers AND loose world
/// spawns, weapon presets, seasonal event exclusions, and per-raid <c>CounterTrackerHelper</c>
/// <c>LootMaxSpawnLimits</c>)—to verify 1:1 raid parity.
/// </summary>
public sealed class RealSptRaidEngineHarness
{
    private static readonly string[] OrderedFamilyNames =
    [
        "Jacket",
        "FilingCabinetDrawer",
        "DuffleBag",
        "Safe",
        "DeadScav",
        "Custom",
        "OtherStatic"
    ];

    private readonly LocationLootGenerator _generator;
    private readonly LocationTable _locationTable;
    private readonly LocationConfig _locationConfig;
    private readonly TemplateTable _templateTable;
    private readonly ItemFilterService _itemFilter;
    private readonly ConfigProvider _configProvider;
    private readonly CounterTrackerHelper _counterTracker;
    private readonly ICloner _cloner;
    private readonly Dictionary<string, Dictionary<string, IEnumerable<StaticAmmoDetails>>> _staticAmmoByMap;
    private readonly Dictionary<string, RealRaidMapStaticMetadata> _mapMetadataByFolder;
    private readonly Dictionary<string, string> _mapAliasToFolder;
    private readonly TestLoggerProxy _generatorLoggerRecorder;
    private readonly TestLoggerProxy _receiptLoggerRecorder;
    private readonly TestLoggerProxy _containerLoggerRecorder;
    private readonly TestLoggerProxy _looseLoggerRecorder;
    private readonly FrozenSet<string> _vanillaSeasonalEmptyPoolWarnings;
    private readonly FrozenSet<string> _vanillaMissingStaticsContainerErrors;

    public KeyCatalog KeyCatalog { get; }
    public MutableRaidSnapshotProvider SnapshotProvider { get; }
    public LocationLootGenerator Generator => _generator;
    public LocationTable LocationTable => _locationTable;
    public LocationConfig LocationConfig => _locationConfig;
    public IReadOnlyList<(string Level, string Message)> GeneratorLogEntries => _generatorLoggerRecorder.Entries;
    public IReadOnlyList<(string Level, string Message)> ReceiptLogEntries => _receiptLoggerRecorder.Entries;
    public IReadOnlyList<(string Level, string Message)> ContainerLogEntries => _containerLoggerRecorder.Entries;
    public IReadOnlyList<(string Level, string Message)> LooseLogEntries => _looseLoggerRecorder.Entries;

    public bool IsVanillaSeasonalEmptyPoolWarning((string Level, string Message) entry) =>
        entry.Level == "Warning" && _vanillaSeasonalEmptyPoolWarnings.Contains(entry.Message);

    public bool IsVanillaMissingStaticsContainerError((string Level, string Message) entry) =>
        entry.Level == "Error" && _vanillaMissingStaticsContainerErrors.Contains(entry.Message);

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
        TemplateTable templateTable,
        ItemFilterService itemFilter,
        ConfigProvider configProvider,
        CounterTrackerHelper counterTracker,
        ICloner cloner,
        Dictionary<string, Dictionary<string, IEnumerable<StaticAmmoDetails>>> staticAmmoByMap,
        Dictionary<string, RealRaidMapStaticMetadata> mapMetadataByFolder,
        Dictionary<string, string> mapAliasToFolder,
        KeyCatalog keyCatalog,
        MutableRaidSnapshotProvider snapshotProvider,
        TestLoggerProxy generatorLoggerRecorder,
        TestLoggerProxy receiptLoggerRecorder,
        TestLoggerProxy containerLoggerRecorder,
        TestLoggerProxy looseLoggerRecorder,
        FrozenSet<string> vanillaSeasonalEmptyPoolWarnings,
        FrozenSet<string> vanillaMissingStaticsContainerErrors)
    {
        _generator = generator;
        _locationTable = locationTable;
        _locationConfig = locationConfig;
        _templateTable = templateTable;
        _itemFilter = itemFilter;
        _configProvider = configProvider;
        _counterTracker = counterTracker;
        _cloner = cloner;
        _staticAmmoByMap = staticAmmoByMap;
        _mapMetadataByFolder = mapMetadataByFolder;
        _mapAliasToFolder = mapAliasToFolder;
        KeyCatalog = keyCatalog;
        SnapshotProvider = snapshotProvider;
        _generatorLoggerRecorder = generatorLoggerRecorder;
        _receiptLoggerRecorder = receiptLoggerRecorder;
        _containerLoggerRecorder = containerLoggerRecorder;
        _looseLoggerRecorder = looseLoggerRecorder;
        _vanillaSeasonalEmptyPoolWarnings = vanillaSeasonalEmptyPoolWarnings;
        _vanillaMissingStaticsContainerErrors = vanillaMissingStaticsContainerErrors;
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
        QuestConfig? questCfg = null;
        string questCfgFile = System.IO.Path.Combine(root, "configs", "quest.json");
        if (File.Exists(questCfgFile))
        {
            questCfg = jsonUtil.DeserializeFromFile<QuestConfig>(questCfgFile);
        }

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

        string mainQuestNotesFile = System.IO.Path.Combine(root, "database", "templates", "mainQuestNotes.json");
        if (File.Exists(mainQuestNotesFile))
        {
            try
            {
                var notes = jsonUtil.DeserializeFromFile<List<SPTarkov.Server.Core.Models.Eft.Quests.MainQuestNotes>>(mainQuestNotesFile);
                typeof(TemplateTable).GetProperty("MainQuestNotes")!.SetValue(templateTable, notes);
            }
            catch
            {
                // Optional story chapter metadata for diagnostic receipts
            }
        }

        var locationTable = (LocationTable)RuntimeHelpers.GetUninitializedObject(typeof(LocationTable));
        var staticAmmoByMap = new Dictionary<string, Dictionary<string, IEnumerable<StaticAmmoDetails>>>(StringComparer.OrdinalIgnoreCase);
        var mapMetadataByFolder = new Dictionary<string, RealRaidMapStaticMetadata>(StringComparer.OrdinalIgnoreCase);
        var mapAliasToFolder = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var rawLooseByMap = new List<LooseLoot>(18);
        var rawStaticMaps = new List<(StaticContainer? Statics, StaticContainerDetails StaticContainers)>(18);

        var mapProps = new (string Folder, string PropName)[]
        {
            ("bigmap", nameof(LocationTable.Bigmap)),
            ("factory4_day", nameof(LocationTable.Factory4Day)),
            ("factory4_night", nameof(LocationTable.Factory4Night)),
            ("icebreaker", nameof(LocationTable.Icebreaker)),
            ("interchange", nameof(LocationTable.Interchange)),
            ("laboratory", nameof(LocationTable.Laboratory)),
            ("laboratory_dark", nameof(LocationTable.LaboratoryDark)),
            ("lighthouse", nameof(LocationTable.Lighthouse)),
            ("rezervbase", nameof(LocationTable.RezervBase)),
            ("sandbox", nameof(LocationTable.Sandbox)),
            ("sandbox_high", nameof(LocationTable.SandboxHigh)),
            ("sandbox_start", nameof(LocationTable.SandboxStart)),
            ("shoreline", nameof(LocationTable.Shoreline)),
            ("tarkovstreets", nameof(LocationTable.TarkovStreets)),
            ("terminal", nameof(LocationTable.Terminal)),
            ("woods", nameof(LocationTable.Woods)),
            ("labyrinth", nameof(LocationTable.Labyrinth)),
        };

        foreach (var (folder, propName) in mapProps)
        {
            string mapDir = System.IO.Path.Combine(root, "database", "locations", folder);
            if (!Directory.Exists(mapDir) || !File.Exists(System.IO.Path.Combine(mapDir, "staticLoot.json")))
            {
                continue;
            }
            var loc = (Location)RuntimeHelpers.GetUninitializedObject(typeof(Location));
            var locBase = jsonUtil.DeserializeFromFile<LocationBase>(System.IO.Path.Combine(mapDir, "base.json"))!;
            var ammo = jsonUtil.DeserializeFromFile<Dictionary<string, IEnumerable<StaticAmmoDetails>>>(
                System.IO.Path.Combine(mapDir, "staticAmmo.json")) ?? new();
            staticAmmoByMap[folder] = ammo;

            StaticContainer? statics = null;
            string staticsFile = System.IO.Path.Combine(mapDir, "statics.json");
            if (File.Exists(staticsFile))
            {
                statics = jsonUtil.DeserializeFromFile<StaticContainer>(staticsFile);
                typeof(Location).GetProperty("Statics")!.SetValue(loc, statics);
            }

            var rawStaticLoot = jsonUtil.DeserializeFromFile<Dictionary<MongoId, StaticLootDetails>>(
                System.IO.Path.Combine(mapDir, "staticLoot.json"))!;
            var rawStaticCont = jsonUtil.DeserializeFromFile<StaticContainerDetails>(
                System.IO.Path.Combine(mapDir, "staticContainers.json"))!;
            var rawLooseLoot = jsonUtil.DeserializeFromFile<LooseLoot>(
                System.IO.Path.Combine(mapDir, "looseLoot.json"))!;
            rawLooseByMap.Add(rawLooseLoot);
            rawStaticMaps.Add((statics, rawStaticCont));

            mapMetadataByFolder[folder] = BuildMapStaticMetadata(folder, locBase.Id, rawStaticCont, rawLooseLoot);
            mapAliasToFolder[folder] = folder;
            if (!string.IsNullOrWhiteSpace(locBase.Id))
            {
                mapAliasToFolder[locBase.Id] = folder;
            }

            if (BalanceConstants.MapIdToFriendlySlug.TryGetValue(folder, out string? friendlySlug))
            {
                mapAliasToFolder[friendlySlug] = folder;
            }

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
        var serverLocSvc = new InMemoryServerLocalisationService(rand, localeSvc, jsonUtil, root);
        var itemFilter = new ItemFilterService(itemCfg);
        var seasonalSvc = ContainerLootSimulator.CreateTestSeasonalEventService(seasonalCfg);

        // Index exact pre-mod vanilla seasonal container loose spawnpoints (e.g. 'Pumpkin with sweets' roots with candy child items)
        // that SPT 5.0's LocationLootGenerator warns on when out of season, without masking any key or non-seasonal spawnpoint.
        HashSet<MongoId> inactiveSeasonalIds = seasonalSvc.GetInactiveSeasonalEventItems();
        var vanillaSeasonalWarnings = new HashSet<string>(StringComparer.Ordinal);
        foreach (LooseLoot rawLoose in rawLooseByMap)
        {
            if (rawLoose.Spawnpoints == null)
            {
                continue;
            }

            foreach (Spawnpoint sp in rawLoose.Spawnpoints)
            {
                SptLootItem[] remaining = (sp.Template?.Items ?? [])
                    .Where(it => !itemFilter.IsLootableItemBlacklisted(it.Template) && !inactiveSeasonalIds.Contains(it.Template))
                    .ToArray();
                if (remaining.Length == 0)
                {
                    continue;
                }

                HashSet<string?> validCks = remaining.Select(static it => it.ComposedKey).ToHashSet(StringComparer.Ordinal);
                bool anyDistMatch = (sp.ItemDistribution ?? []).Any(d => validCks.Contains(d.ComposedKey?.Key));
                if (!anyDistMatch)
                {
                    vanillaSeasonalWarnings.Add(serverLocSvc.GetText("location-loot_pool_is_empty_skipping", sp.Template?.Id ?? string.Empty));
                }
            }
        }

        // Index exact pre-mod vanilla staticContainers entries whose IDs are absent from vanilla statics.json
        // (e.g. laboratory_dark DesignStuff containers), without masking any mod-introduced generator error.
        var vanillaMissingStaticsErrors = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (rawStatics, rawContDetails) in rawStaticMaps)
        {
            if (rawStatics?.Containers == null || rawContDetails.StaticContainers == null)
            {
                continue;
            }

            foreach (StaticContainerData cont in rawContDetails.StaticContainers)
            {
                string? contId = cont.Template?.Id;
                if (!string.IsNullOrEmpty(contId) && !rawStatics.Containers.ContainsKey(contId))
                {
                    vanillaMissingStaticsErrors.Add(
                        serverLocSvc.GetText("location-unable_to_find_container_in_statics_json", contId));
                }
            }
        }

        // Execute real KeysInLoot EarlyPlugin + LatePlugin
        var rawConfig = new KeysInLootConfig
        {
            ConfigVersion = BalanceConstants.CurrentConfigVersion,
            Enabled = true,
            Preset = presetName
        };
        configure?.Invoke(rawConfig);
        var configProvider = new ConfigProvider(ConfigLoader.Resolve(rawConfig), AppContext.BaseDirectory);

        var keyCatalog = questCfg != null
            ? new KeyCatalog(configProvider, templateTable, itemFilter, questCfg, TestLoggerProxy.Create<KeyCatalog>())
            : new KeyCatalog(configProvider, templateTable, itemFilter, TestLoggerProxy.Create<KeyCatalog>());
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
            new ActiveQuestBoostFeature(),
            new WishlistKeyBoostFeature(keyCatalog),
            new QuestBadLuckFeature()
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

        var (receiptLogger, receiptRecorder) = TestLoggerProxy.CreateRecording<RaidLootReceiptFeature>();
        var receiptFeature = new RaidLootReceiptFeature(
            configProvider, keyCatalog, templateTable, locationTable, locCfg, itemFilter, receiptLogger);

        var earlyPlugin = new KeysInLootEarlyPlugin(
            configProvider, keyCatalog, [economyFeature, gridFeature], TestLoggerProxy.Create<KeysInLootEarlyPlugin>());
        var latePlugin = new KeysInLootLatePlugin(
            configProvider, keyCatalog, locationTable, locCfg, [gridFeature, economyFeature], [containerLootFeature, looseLootFeature],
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
            generator,
            locationTable,
            locCfg,
            templateTable,
            itemFilter,
            configProvider,
            counterTracker,
            cloner,
            staticAmmoByMap,
            mapMetadataByFolder,
            mapAliasToFolder,
            keyCatalog,
            snapshotProvider,
            genRecorder,
            receiptRecorder,
            containerRecorder,
            looseRecorder,
            vanillaSeasonalWarnings.ToFrozenSet(StringComparer.Ordinal),
            vanillaMissingStaticsErrors.ToFrozenSet(StringComparer.Ordinal));
    }

    public WholeRaidSummaryStats SimulateWholeRaids(
        string mapFolder,
        int raidCount,
        IReadOnlyCollection<MongoId>? trackedContainerIds = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(raidCount);

        string trimmed = mapFolder.Trim();
        string locId = _mapAliasToFolder.TryGetValue(trimmed, out string? mappedFolder)
            ? mappedFolder
            : trimmed.ToLowerInvariant();
        if (_locationTable.GetLocation(locId) == null)
        {
            throw new InvalidOperationException($"Location '{locId}' not found.");
        }

        RealRaidMapStaticMetadata mapMeta = _mapMetadataByFolder.TryGetValue(locId, out RealRaidMapStaticMetadata? meta)
            ? meta
            : new RealRaidMapStaticMetadata(
                locId,
                locId,
                FrozenSet<string>.Empty,
                FrozenSet<(string ContainerId, MongoId ItemTpl)>.Empty,
                FrozenSet<string>.Empty);

        var raids = new List<IEnumerable<SpawnpointTemplate>>(raidCount);
        for (int r = 0; r < raidCount; r++)
        {
            raids.Add(_generator.GenerateLocationLoot(locId));
        }

        return AnalyzeRaids(
            raids,
            mapMeta,
            KeyCatalog.ById,
            _templateTable.Items,
            _itemFilter,
            _locationConfig,
            _configProvider.Settings.CustomContainerTargets,
            trackedContainerIds);
    }

    internal static WholeRaidSummaryStats AnalyzeRaids(
        IReadOnlyList<IEnumerable<SpawnpointTemplate>> raids,
        RealRaidMapStaticMetadata mapMeta,
        FrozenDictionary<MongoId, KeyDescriptor> catalogById,
        Dictionary<MongoId, TemplateItem>? templateItems,
        ItemFilterService? itemFilter,
        LocationConfig? locationConfig,
        FrozenDictionary<MongoId, double>? customContainerTargets,
        IReadOnlyCollection<MongoId>? trackedContainerIds = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(raids.Count);

        int raidCount = raids.Count;
        var trackedSet = trackedContainerIds?.ToHashSet() ?? [];
        var countsByContainer = trackedSet.ToDictionary(
            static id => id,
            static _ => (Containers: 0, Items: 0, RandomKeys: 0, ForcedKeys: 0));

        var familyAccum = OrderedFamilyNames.ToDictionary(
            static name => name,
            static _ => new FamilyAccumulator(),
            StringComparer.Ordinal);

        var cappedKeyIds = (locationConfig?.LootMaxSpawnLimits ?? [])
            .SelectMany(static kv => kv.Value ?? [])
            .Where(static kv => kv.Value == BalanceConstants.SingleCopyWorldSpawnCap)
            .Select(static kv => kv.Key)
            .ToHashSet();

        Dictionary<MongoId, int>? mapLimits = LookupMapLimits(locationConfig, mapMeta.FolderName, mapMeta.BaseLocationId);

        int totalKeys = 0;
        int containerCopies = 0;
        int looseCopies = 0;
        int totalLooseCatalogKeys = 0;
        int totalContainersSpawned = 0;
        int totalRndContainerKeys = 0;
        int totalFrcContainerKeys = 0;
        int nestedContainerKeys = 0;
        int loosePointsSpawned = 0;
        int looseGuarKeys = 0;
        int looseRolledKeys = 0;
        int looseCapHits = 0;

        RealRaidRarityBreakdown totalRarity = RealRaidRarityBreakdown.Empty;
        RealRaidRarityBreakdown containerRarity = RealRaidRarityBreakdown.Empty;
        RealRaidRarityBreakdown containerRandomRarity = RealRaidRarityBreakdown.Empty;
        RealRaidRarityBreakdown containerForcedRarity = RealRaidRarityBreakdown.Empty;
        RealRaidRarityBreakdown nestedContainerRarity = RealRaidRarityBreakdown.Empty;
        RealRaidRarityBreakdown looseRarity = RealRaidRarityBreakdown.Empty;
        RealRaidRarityBreakdown looseGuarRarity = RealRaidRarityBreakdown.Empty;
        RealRaidRarityBreakdown looseRolledRarity = RealRaidRarityBreakdown.Empty;

        int cappedWorldKeyContainerDrops = 0;
        int excludedSafeBankKeys = 0;
        int safeCommonRandomKeys = 0;
        int homeMapContainerRandomKeys = 0;
        int offMapContainerRandomKeys = 0;

        var spawnedKeysByTpl = new Dictionary<MongoId, KeyTallyAccumulator>();
        var creditedForcedPerContainer = new HashSet<MongoId>();
        var raidKeyCopiesByTpl = new Dictionary<MongoId, int>();

        foreach (IEnumerable<SpawnpointTemplate> spawned in raids)
        {
            raidKeyCopiesByTpl.Clear();

            foreach (SpawnpointTemplate? sp in spawned)
            {
                if (sp?.Items == null)
                {
                    continue;
                }

                if (!string.IsNullOrEmpty(sp.Id) && mapMeta.StaticWeaponIds.Contains(sp.Id))
                {
                    continue;
                }

                using IEnumerator<SptLootItem> e = sp.Items.GetEnumerator();
                if (!e.MoveNext() || e.Current == null)
                {
                    continue;
                }

                SptLootItem root = e.Current;
                MongoId rootTpl = root.Template;
                bool isTargetFamily = BalanceConstants.TargetContainersByTemplateId.TryGetValue(rootTpl, out ContainerFamily family);
                bool isCustomFamily = !isTargetFamily
                                      && customContainerTargets != null
                                      && customContainerTargets.ContainsKey(rootTpl);
                string familyKey;
                if (isCustomFamily)
                {
                    family = ContainerFamily.Custom;
                    familyKey = nameof(ContainerFamily.Custom);
                }
                else if (isTargetFamily)
                {
                    familyKey = family.ToString();
                }
                else
                {
                    familyKey = "OtherStatic";
                }

                bool isSafeBank = rootTpl == BalanceConstants.ExcludedCashOnlyTellerSafeBankId;
                bool isTracked = trackedSet.Contains(rootTpl);
                bool isContainer = sp.IsContainer == true || isTargetFamily || isCustomFamily || isTracked;

                if (isContainer)
                {
                    totalContainersSpawned++;
                    FamilyAccumulator fam = familyAccum[familyKey];
                    fam.Spawned++;

                    string rootId = root.Id.ToString();
                    creditedForcedPerContainer.Clear();

                    int directItems = 0;
                    int trackedRandomKeys = 0;
                    int trackedForcedKeys = 0;

                    while (e.MoveNext())
                    {
                        SptLootItem? child = e.Current;
                        if (child == null)
                        {
                            continue;
                        }

                        bool isDirectChild = !string.IsNullOrEmpty(child.ParentId)
                                             && string.Equals(child.ParentId, rootId, StringComparison.Ordinal);

                        if (isDirectChild)
                        {
                            directItems++;
                            fam.DirectItems++;

                            if (TryClassifyKey(
                                    child.Template,
                                    catalogById,
                                    templateItems,
                                    itemFilter,
                                    cappedKeyIds,
                                    mapMeta,
                                    out ClassifiedKey cls))
                            {
                                bool isForced = !string.IsNullOrEmpty(sp.Id)
                                                && mapMeta.StaticForcedPairs.Contains((sp.Id, child.Template))
                                                && creditedForcedPerContainer.Add(child.Template);
                                if (isForced)
                                {
                                    trackedForcedKeys++;
                                    fam.ForcedKeys++;
                                    fam.ForcedRarity = fam.ForcedRarity.WithIncrement(cls.ReceiptBucket);
                                    totalFrcContainerKeys++;
                                    containerForcedRarity = containerForcedRarity.WithIncrement(cls.ReceiptBucket);
                                }
                                else
                                {
                                    trackedRandomKeys++;
                                    fam.RandomKeys++;
                                    fam.RandomRarity = fam.RandomRarity.WithIncrement(cls.ReceiptBucket);
                                    totalRndContainerKeys++;
                                    containerRandomRarity = containerRandomRarity.WithIncrement(cls.ReceiptBucket);

                                    if (isTargetFamily && family == ContainerFamily.Safe && cls.ReceiptBucket == RealRaidRarityBucket.Common)
                                    {
                                        safeCommonRandomKeys++;
                                    }

                                    if (isTargetFamily || isCustomFamily)
                                    {
                                        if (cls.IsHomeMap)
                                        {
                                            homeMapContainerRandomKeys++;
                                        }
                                        else
                                        {
                                            offMapContainerRandomKeys++;
                                        }
                                    }
                                }

                                if (cls.IsSingleCopyWorldCapped)
                                {
                                    cappedWorldKeyContainerDrops++;
                                }

                                if (isSafeBank)
                                {
                                    excludedSafeBankKeys++;
                                }

                                containerCopies++;
                                totalKeys++;
                                containerRarity = containerRarity.WithIncrement(cls.ReceiptBucket);
                                totalRarity = totalRarity.WithIncrement(cls.ReceiptBucket);
                                IncrementRaidKeyCopy(raidKeyCopiesByTpl, cls.TemplateId);

                                string srcLabel = (isTargetFamily || isCustomFamily)
                                    ? ShortFamilyLabel(family)
                                    : "Static";
                                RecordKeyTally(spawnedKeysByTpl, cls, srcLabel, isLoose: false);
                            }
                        }
                        else if (TryClassifyKey(
                                     child.Template,
                                     catalogById,
                                     templateItems,
                                     itemFilter,
                                     cappedKeyIds,
                                     mapMeta,
                                     out ClassifiedKey nestedCls))
                        {
                            nestedContainerKeys++;
                            containerCopies++;
                            totalKeys++;
                            nestedContainerRarity = nestedContainerRarity.WithIncrement(nestedCls.ReceiptBucket);
                            containerRarity = containerRarity.WithIncrement(nestedCls.ReceiptBucket);
                            totalRarity = totalRarity.WithIncrement(nestedCls.ReceiptBucket);
                            IncrementRaidKeyCopy(raidKeyCopiesByTpl, nestedCls.TemplateId);

                            if (nestedCls.IsSingleCopyWorldCapped)
                            {
                                cappedWorldKeyContainerDrops++;
                            }

                            if (isSafeBank)
                            {
                                excludedSafeBankKeys++;
                            }

                            RecordKeyTally(spawnedKeysByTpl, nestedCls, "Nested", isLoose: false);
                        }
                    }

                    if (isTracked)
                    {
                        var prev = countsByContainer[rootTpl];
                        countsByContainer[rootTpl] = (
                            prev.Containers + 1,
                            prev.Items + directItems,
                            prev.RandomKeys + trackedRandomKeys,
                            prev.ForcedKeys + trackedForcedKeys);
                    }
                }
                else
                {
                    loosePointsSpawned++;
                    SptLootItem? rootLoose = string.IsNullOrEmpty(root.ParentId) ? root : null;
                    if (rootLoose == null)
                    {
                        while (e.MoveNext())
                        {
                            if (e.Current != null && string.IsNullOrEmpty(e.Current.ParentId))
                            {
                                rootLoose = e.Current;
                                break;
                            }
                        }
                    }

                    if (rootLoose != null
                        && TryClassifyKey(
                            rootLoose.Template,
                            catalogById,
                            templateItems,
                            itemFilter,
                            cappedKeyIds,
                            mapMeta,
                            out ClassifiedKey looseCls))
                    {
                        if (looseCls.IsCataloged)
                        {
                            totalLooseCatalogKeys++;
                        }

                        bool isGuarOrForced = sp.IsAlwaysSpawn == true
                                              || (!string.IsNullOrEmpty(sp.Id) && mapMeta.ForcedOrGuaranteedLoosePointIds.Contains(sp.Id));
                        if (isGuarOrForced)
                        {
                            looseGuarKeys++;
                            looseGuarRarity = looseGuarRarity.WithIncrement(looseCls.ReceiptBucket);
                            RecordKeyTally(spawnedKeysByTpl, looseCls, "Loose-Forced", isLoose: true);
                        }
                        else
                        {
                            looseRolledKeys++;
                            looseRolledRarity = looseRolledRarity.WithIncrement(looseCls.ReceiptBucket);
                            RecordKeyTally(spawnedKeysByTpl, looseCls, "Loose-Rolled", isLoose: true);
                        }

                        looseCopies++;
                        totalKeys++;
                        looseRarity = looseRarity.WithIncrement(looseCls.ReceiptBucket);
                        totalRarity = totalRarity.WithIncrement(looseCls.ReceiptBucket);
                        IncrementRaidKeyCopy(raidKeyCopiesByTpl, looseCls.TemplateId);
                    }
                }
            }

            if (mapLimits != null && raidKeyCopiesByTpl.Count > 0)
            {
                foreach (var (tplId, limit) in mapLimits)
                {
                    if (limit > 0 && raidKeyCopiesByTpl.TryGetValue(tplId, out int count) && count >= limit)
                    {
                        looseCapHits++;
                    }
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

        var familyStats = new Dictionary<string, RealRaidFamilyStats>(OrderedFamilyNames.Length, StringComparer.Ordinal);
        foreach (string famName in OrderedFamilyNames)
        {
            FamilyAccumulator acc = familyAccum[famName];
            int famTot = acc.RandomKeys + acc.ForcedKeys;
            double rndPer100 = acc.Spawned > 0 ? 100.0 * acc.RandomKeys / acc.Spawned : 0.0;
            double totPer100 = acc.Spawned > 0 ? 100.0 * famTot / acc.Spawned : 0.0;
            double p = acc.Spawned > 0 ? Math.Clamp((double)acc.RandomKeys / acc.Spawned, 0.0, 1.0) : 0.0;
            double sePer100 = acc.Spawned > 0 ? 100.0 * Math.Sqrt(p * (1.0 - p) / acc.Spawned) : 0.0;

            familyStats[famName] = new RealRaidFamilyStats(
                Family: famName,
                Spawned: acc.Spawned,
                DirectItems: acc.DirectItems,
                RandomKeys: acc.RandomKeys,
                ForcedKeys: acc.ForcedKeys,
                TotalKeys: famTot,
                RandomPer100: rndPer100,
                RandomSePer100: sePer100,
                TotalPer100: totPer100,
                RandomRarity: acc.RandomRarity,
                ForcedRarity: acc.ForcedRarity);
        }

        int homeDenom = homeMapContainerRandomKeys + offMapContainerRandomKeys;
        double homeSharePercent = homeDenom > 0 ? 100.0 * homeMapContainerRandomKeys / homeDenom : 0.0;

        List<RealRaidKeySpawnStats> spawnedKeys = spawnedKeysByTpl.Values
            .OrderByDescending(static k => k.TotalCopies)
            .ThenBy(static k => k.Name, StringComparer.Ordinal)
            .ThenBy(static k => k.TemplateId.ToString(), StringComparer.Ordinal)
            .Select(static k => new RealRaidKeySpawnStats(
                k.TemplateId,
                k.Name,
                k.Kind,
                k.Rarity,
                k.IsHomeMap,
                k.IsSingleCopyWorldCapped,
                k.TotalCopies,
                k.ContainerCopies,
                k.LooseCopies,
                k.Sources))
            .ToList();

        return new WholeRaidSummaryStats(
            RaidsSimulated: raidCount,
            ContainerStats: containerStats,
            AvgLooseCatalogKeysPerRaid: (double)totalLooseCatalogKeys / raidCount,
            CappedWorldKeyContainerDrops: cappedWorldKeyContainerDrops,
            TotalKeys: totalKeys,
            ContainerCopies: containerCopies,
            LooseCopies: looseCopies,
            AvgTotalKeysPerRaid: (double)totalKeys / raidCount,
            AvgContainerKeysPerRaid: (double)containerCopies / raidCount,
            AvgLooseKeysPerRaid: (double)looseCopies / raidCount,
            TotalContainersSpawned: totalContainersSpawned,
            TotalRndContainerKeys: totalRndContainerKeys,
            TotalFrcContainerKeys: totalFrcContainerKeys,
            NestedContainerKeys: nestedContainerKeys,
            TotalRarity: totalRarity,
            ContainerRarity: containerRarity,
            ContainerRandomRarity: containerRandomRarity,
            ContainerForcedRarity: containerForcedRarity,
            NestedContainerRarity: nestedContainerRarity,
            FamilyStats: familyStats,
            Loose: new RealRaidLooseStats(
                SpawnedPoints: loosePointsSpawned,
                AvgPointsPerRaid: (double)loosePointsSpawned / raidCount,
                GuarKeys: looseGuarKeys,
                RolledKeys: looseRolledKeys,
                TotalLooseKeys: looseCopies,
                AvgLooseKeysPerRaid: (double)looseCopies / raidCount,
                CapHits: looseCapHits,
                AllRarity: looseRarity,
                GuarRarity: looseGuarRarity,
                RolledRarity: looseRolledRarity),
            Guardrails: new RealRaidGuardrailStats(
                CappedWorldKeyContainerDrops: cappedWorldKeyContainerDrops,
                ExcludedSafeBankKeys: excludedSafeBankKeys,
                SafeCommonRandomKeys: safeCommonRandomKeys,
                HomeMapContainerRandomKeys: homeMapContainerRandomKeys,
                OffMapContainerRandomKeys: offMapContainerRandomKeys,
                HomeMapContainerRandomSharePercent: homeSharePercent),
            SpawnedKeys: spawnedKeys);
    }

    private static RealRaidMapStaticMetadata BuildMapStaticMetadata(
        string folder,
        string? baseLocationId,
        StaticContainerDetails rawStaticCont,
        LooseLoot rawLooseLoot)
    {
        var staticWeaponIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (SpawnpointTemplate? weapon in rawStaticCont.StaticWeapons ?? [])
        {
            if (!string.IsNullOrEmpty(weapon?.Id))
            {
                staticWeaponIds.Add(weapon.Id);
            }
        }

        var staticForcedPairs = new HashSet<(string ContainerId, MongoId ItemTpl)>();
        foreach (StaticForced? forced in rawStaticCont.StaticForced ?? [])
        {
            if (!string.IsNullOrEmpty(forced?.ContainerId))
            {
                staticForcedPairs.Add((forced.ContainerId, forced.ItemTpl));
            }
        }

        var forcedOrGuaranteedLooseIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (Spawnpoint? forced in rawLooseLoot.SpawnpointsForced ?? [])
        {
            if (!string.IsNullOrEmpty(forced?.Template?.Id))
            {
                forcedOrGuaranteedLooseIds.Add(forced.Template.Id);
            }
        }

        foreach (Spawnpoint? sp in rawLooseLoot.Spawnpoints ?? [])
        {
            if (sp?.Template != null
                && !string.IsNullOrEmpty(sp.Template.Id)
                && (sp.Template.IsAlwaysSpawn == true
                    || (sp.Probability ?? 0.0) >= BalanceConstants.GuaranteedLooseSpawnProbabilityThreshold))
            {
                forcedOrGuaranteedLooseIds.Add(sp.Template.Id);
            }
        }

        return new RealRaidMapStaticMetadata(
            FolderName: folder,
            BaseLocationId: string.IsNullOrWhiteSpace(baseLocationId) ? folder : baseLocationId,
            StaticWeaponIds: staticWeaponIds.ToFrozenSet(StringComparer.Ordinal),
            StaticForcedPairs: staticForcedPairs.ToFrozenSet(),
            ForcedOrGuaranteedLoosePointIds: forcedOrGuaranteedLooseIds.ToFrozenSet(StringComparer.Ordinal));
    }

    private static bool TryClassifyKey(
        MongoId tplId,
        FrozenDictionary<MongoId, KeyDescriptor> catalogById,
        Dictionary<MongoId, TemplateItem>? templateItems,
        ItemFilterService? itemFilter,
        HashSet<MongoId> cappedKeyIds,
        RealRaidMapStaticMetadata mapMeta,
        out ClassifiedKey classified)
    {
        bool isCapped = cappedKeyIds.Contains(tplId);

        if (catalogById.TryGetValue(tplId, out KeyDescriptor? kd))
        {
            RealRaidRarityBucket bucket = kd.Kind == KeyKind.Keycard
                ? RealRaidRarityBucket.Keycard
                : kd.Rarity switch
                {
                    KeyRarity.UltraRare => RealRaidRarityBucket.UltraRare,
                    KeyRarity.SuperRare => RealRaidRarityBucket.SuperRare,
                    KeyRarity.Rare => RealRaidRarityBucket.Rare,
                    _ => RealRaidRarityBucket.Common
                };

            bool isHomeMap = MapSlugResolver.MatchesHomeMap(kd, mapMeta.BaseLocationId, mapMeta.FolderName);

            classified = new ClassifiedKey(
                TemplateId: tplId,
                Name: kd.Name,
                Kind: kd.Kind == KeyKind.Keycard ? "keycard" : "key",
                Rarity: FormatRarityLabel(kd.Rarity),
                ReceiptBucket: bucket,
                IsCataloged: true,
                IsHomeMap: isHomeMap,
                IsSingleCopyWorldCapped: isCapped);
            return true;
        }

        if (templateItems == null
            || !templateItems.TryGetValue(tplId, out TemplateItem? tpl)
            || tpl == null
            || TemplateTraversal.IsAbstractKeyNode(tplId, tpl)
            || itemFilter?.IsItemBlacklisted(tplId) == true
            || !TemplateTraversal.TryResolveKeyKind(tplId, templateItems, out KeyKind uncatalogedKind))
        {
            classified = default;
            return false;
        }

        classified = new ClassifiedKey(
            TemplateId: tplId,
            Name: string.IsNullOrWhiteSpace(tpl.Name) ? tplId.ToString() : tpl.Name,
            Kind: uncatalogedKind == KeyKind.Keycard ? "keycard" : "key",
            Rarity: "uncataloged",
            ReceiptBucket: RealRaidRarityBucket.Common,
            IsCataloged: false,
            IsHomeMap: false,
            IsSingleCopyWorldCapped: isCapped);
        return true;
    }

    private static string FormatRarityLabel(KeyRarity rarity) => rarity switch
    {
        KeyRarity.UltraRare => "ultraRare",
        KeyRarity.SuperRare => "superRare",
        KeyRarity.Rare => "rare",
        KeyRarity.Common => "common",
        _ => "notExist"
    };

    private static string ShortFamilyLabel(ContainerFamily family) => family switch
    {
        ContainerFamily.Jacket => "Jacket",
        ContainerFamily.FilingCabinetDrawer => "Drawer",
        ContainerFamily.DuffleBag => "Duffle",
        ContainerFamily.Safe => "Safe",
        ContainerFamily.DeadScav => "DeadScav",
        ContainerFamily.Custom => "Custom",
        _ => "Static"
    };

    private static Dictionary<MongoId, int>? LookupMapLimits(
        LocationConfig? locationConfig,
        string folderName,
        string baseLocationId)
    {
        Dictionary<string, Dictionary<MongoId, int>>? limitsByMap = locationConfig?.LootMaxSpawnLimits;
        if (limitsByMap == null || limitsByMap.Count == 0)
        {
            return null;
        }

        if (limitsByMap.TryGetValue(folderName, out Dictionary<MongoId, int>? exact))
        {
            return exact;
        }

        if (limitsByMap.TryGetValue(baseLocationId, out Dictionary<MongoId, int>? exactBase))
        {
            return exactBase;
        }

        foreach (var (key, value) in limitsByMap)
        {
            if (string.Equals(key, folderName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(key, baseLocationId, StringComparison.OrdinalIgnoreCase))
            {
                return value;
            }
        }

        return null;
    }

    private static void IncrementRaidKeyCopy(Dictionary<MongoId, int> raidKeyCopiesByTpl, MongoId tplId)
    {
        raidKeyCopiesByTpl.TryGetValue(tplId, out int existing);
        raidKeyCopiesByTpl[tplId] = existing + 1;
    }

    private static void RecordKeyTally(
        Dictionary<MongoId, KeyTallyAccumulator> byTpl,
        ClassifiedKey cls,
        string sourceLabel,
        bool isLoose)
    {
        if (!byTpl.TryGetValue(cls.TemplateId, out KeyTallyAccumulator? acc))
        {
            acc = new KeyTallyAccumulator(
                cls.TemplateId,
                cls.Name,
                cls.Kind,
                cls.Rarity,
                cls.IsHomeMap,
                cls.IsSingleCopyWorldCapped);
            byTpl[cls.TemplateId] = acc;
        }

        acc.Add(sourceLabel, isLoose);
    }

    private readonly record struct ClassifiedKey(
        MongoId TemplateId,
        string Name,
        string Kind,
        string Rarity,
        RealRaidRarityBucket ReceiptBucket,
        bool IsCataloged,
        bool IsHomeMap,
        bool IsSingleCopyWorldCapped);

    private sealed class FamilyAccumulator
    {
        public int Spawned;
        public int DirectItems;
        public int RandomKeys;
        public int ForcedKeys;
        public RealRaidRarityBreakdown RandomRarity = RealRaidRarityBreakdown.Empty;
        public RealRaidRarityBreakdown ForcedRarity = RealRaidRarityBreakdown.Empty;
    }

    private sealed class KeyTallyAccumulator(
        MongoId templateId,
        string name,
        string kind,
        string rarity,
        bool isHomeMap,
        bool isSingleCopyWorldCapped)
    {
        public MongoId TemplateId { get; } = templateId;
        public string Name { get; } = name;
        public string Kind { get; } = kind;
        public string Rarity { get; } = rarity;
        public bool IsHomeMap { get; } = isHomeMap;
        public bool IsSingleCopyWorldCapped { get; } = isSingleCopyWorldCapped;
        public int TotalCopies { get; private set; }
        public int ContainerCopies { get; private set; }
        public int LooseCopies { get; private set; }
        public Dictionary<string, int> Sources { get; } = new(StringComparer.Ordinal);

        public void Add(string sourceLabel, bool isLoose)
        {
            TotalCopies++;
            if (isLoose)
            {
                LooseCopies++;
            }
            else
            {
                ContainerCopies++;
            }

            Sources.TryGetValue(sourceLabel, out int existing);
            Sources[sourceLabel] = existing + 1;
        }
    }

    private sealed class InMemoryServerLocalisationService : ServerLocalisationService
    {
        public InMemoryServerLocalisationService(RandomUtil rand, LocaleService localeSvc, JsonUtil jsonUtil, string sptDataRoot)
            : base(ValueSafeNoOpProxy.Create<ISptLogger<ServerLocalisationService>>(), rand, localeSvc, jsonUtil, null!)
        {
            string serverEnLocalePath = System.IO.Path.Combine(sptDataRoot, "database", "locales", "server", "en.json");
            Dictionary<string, string> serverEn = File.Exists(serverEnLocalePath)
                ? (jsonUtil.DeserializeFromFile<Dictionary<string, string>>(serverEnLocalePath) ?? new Dictionary<string, string>())
                : new Dictionary<string, string>();
            LoadedLocales["en"] = new LazyLoad<Dictionary<string, string>>(() => serverEn, true);
            LocalesHydrated = true;
        }

        protected override void LoadLocales()
        {
            if (!LoadedLocales.ContainsKey("en"))
            {
                LoadedLocales["en"] = new LazyLoad<Dictionary<string, string>>(() => new Dictionary<string, string>(), true);
            }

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
