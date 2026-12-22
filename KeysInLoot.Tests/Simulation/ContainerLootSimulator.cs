using System.Collections.Frozen;
using System.Reflection;
using System.Runtime.CompilerServices;
using KeysInLoot.Core;
using KeysInLoot.Features;
using SPTarkov.Common.Models.Logging;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Spt.Config;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Services.Items;
using SPTarkov.Server.Core.Services.Server;
using SPTarkov.Server.Core.Utils.Json;

namespace KeysInLoot.Tests.Simulation;

public sealed record AnalyticalContainerMetrics(
    string MapName,
    string ContainerKind,
    MongoId ContainerId,
    bool ExistsOnMap,
    int GridCellsH,
    int GridCellsV,
    int GridMaxCount,
    int UniquePoolItems,
    double TotalPoolWeight,
    double TotalKeyAndKeycardWeight,
    double ExpectedTotalItemsPerContainer,
    double ExpectedKeysPer100Containers,
    double ExpectedCommonPer100,
    double ExpectedRarePer100,
    double ExpectedSuperRarePer100,
    double ExpectedUltraRarePer100,
    double ExpectedNotExistPer100);

public sealed record MonteCarloContainerMetrics(
    int Trials,
    double SimulatedItemsPerContainer,
    double SimulatedKeysPer100Containers,
    double ContainersWithAtLeastOneKeyPercent,
    int DroppedByNoDuplicates,
    int DroppedByGridFit);

public sealed record ModSimulationContext(
    InMemorySptEnvironment Environment,
    ConfigProvider ConfigProvider,
    KeyCatalog KeyCatalog,
    MutableRaidSnapshotProvider SnapshotProvider,
    WeightPipeline WeightPipeline,
    EconomyFeature EconomyFeature,
    ContainerGridFeature GridFeature,
    ContainerLootFeature ContainerLootFeature,
    LooseLootFeature LooseLootFeature,
    KeysInLootEarlyPlugin EarlyPlugin,
    KeysInLootLatePlugin LatePlugin);

public sealed class MutableRaidSnapshotProvider : IRaidSnapshotProvider
{
    public Func<string, RaidSnapshot> Factory { get; set; } = static mapId =>
        new RaidSnapshot(mapId, PartyLevel: 22, [new PlayerRaidState(22, FrozenSet<MongoId>.Empty, FrozenSet<MongoId>.Empty)]);

    public RaidSnapshot Capture(string mapId) => Factory(mapId);
}

public static class ContainerLootSimulator
{
    private static readonly HashSet<MongoId> InactiveSeasonalItems = BuildInactiveSeasonalSet();

    public static readonly (string FolderName, string ConfigSlug)[] PlayableMaps =
    [
        ("bigmap", "customs"),
        ("factory4_day", "factory_day"),
        ("factory4_night", "factory_night"),
        ("icebreaker", "icebreaker"),
        ("interchange", "interchange"),
        ("laboratory", "laboratory"),
        ("laboratory_dark", "laboratory_dark"),
        ("lighthouse", "lighthouse"),
        ("rezervbase", "reserve"),
        ("sandbox", "ground_zero"),
        ("sandbox_high", "ground_zero_high"),
        ("shoreline", "shoreline"),
        ("tarkovstreets", "streets"),
        ("woods", "woods"),
        ("labyrinth", "labyrinth")
    ];

    public static SeasonalEventService CreateTestSeasonalEventService(SeasonalEventConfig? seasonalConfig = null)
    {
        ConstructorInfo ctor = typeof(SeasonalEventService).GetConstructors()[0];
        ParameterInfo[] parameters = ctor.GetParameters();
        var args = new object?[parameters.Length];
        for (int i = 0; i < parameters.Length; i++)
        {
            Type pType = parameters[i].ParameterType;
            if (pType == typeof(SeasonalEventConfig) && seasonalConfig != null)
            {
                args[i] = seasonalConfig;
            }
            else if (pType.IsGenericType && pType.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            {
                args[i] = Array.CreateInstance(pType.GetGenericArguments()[0], 0);
            }
        }

        return (SeasonalEventService)ctor.Invoke(args);
    }

    private static HashSet<MongoId> BuildInactiveSeasonalSet() =>
        CreateTestSeasonalEventService().GetInactiveSeasonalEventItems();

    public static async Task<ModSimulationContext> ExecuteModInMemoryAsync(
        SptDatabaseSnapshot snapshot,
        string presetName = "Balanced",
        Action<KeysInLootConfig>? configure = null,
        Func<string, RaidSnapshot>? snapshotFactory = null,
        bool cacheLooseLoot = false,
        bool cacheStaticLoot = false)
    {
        InMemorySptEnvironment env = snapshot.CreateFreshEnvironment(cacheLooseLoot);
        if (cacheStaticLoot)
        {
            foreach (Location? loc in env.LocationTable.GetDictionary().Values)
            {
                if (loc?.StaticLoot == null)
                {
                    continue;
                }

                Dictionary<MongoId, StaticLootDetails> cachedDict = loc.StaticLoot.Value!;
                typeof(Location).GetProperty("StaticLoot")!.SetValue(
                    loc,
                    new LazyLoad<Dictionary<MongoId, StaticLootDetails>>(() => cachedDict, false));
            }
        }

        var rawConfig = new KeysInLootConfig
        {
            ConfigVersion = BalanceConstants.CurrentConfigVersion,
            Enabled = true,
            Preset = presetName
        };
        configure?.Invoke(rawConfig);
        var configProvider = new ConfigProvider(ConfigLoader.Resolve(rawConfig), AppContext.BaseDirectory);

        var itemFilter = new ItemFilterService(env.ItemConfig);
        var keyCatalog = new KeyCatalog(configProvider, env.TemplateTable, itemFilter, TestLoggerProxy.Create<KeyCatalog>());

        var snapshotProvider = new MutableRaidSnapshotProvider();
        if (snapshotFactory != null)
        {
            snapshotProvider.Factory = snapshotFactory;
        }

        IKeyWeightFeature[] weightFeatures =
        [
            new LevelProgressionFeature(),
            new HomeMapAffinityFeature(),
            new OwnedKeyDampeningFeature(env.TemplateTable),
            new ActiveQuestBoostFeature(),
            new WishlistKeyBoostFeature(keyCatalog),
            new QuestBadLuckFeature()
        ];
        var weightPipeline = new WeightPipeline(weightFeatures);

        var economyFeature = new EconomyFeature(
            configProvider,
            keyCatalog,
            env.TemplateTable,
            env.TraderConfig,
            env.RagfairConfig,
            TestLoggerProxy.Create<EconomyFeature>());

        var gridFeature = new ContainerGridFeature(
            configProvider,
            env.TemplateTable,
            TestLoggerProxy.Create<ContainerGridFeature>());

        SeasonalEventService seasonalSvc = CreateTestSeasonalEventService();
        var containerLootFeature = new ContainerLootFeature(
            configProvider,
            keyCatalog,
            snapshotProvider,
            weightPipeline,
            gridFeature,
            itemFilter,
            env.LocationConfig,
            seasonalSvc,
            TestLoggerProxy.Create<ContainerLootFeature>());

        var looseLootFeature = new LooseLootFeature(
            configProvider,
            keyCatalog,
            snapshotProvider,
            weightPipeline,
            TestLoggerProxy.Create<LooseLootFeature>());

        var earlyPlugin = new KeysInLootEarlyPlugin(
            configProvider,
            keyCatalog,
            [economyFeature, gridFeature],
            TestLoggerProxy.Create<KeysInLootEarlyPlugin>());

        var latePlugin = new KeysInLootLatePlugin(
            configProvider,
            keyCatalog,
            env.LocationTable,
            env.LocationConfig,
            [gridFeature, economyFeature],
            [containerLootFeature, looseLootFeature],
            TestLoggerProxy.Create<KeysInLootLatePlugin>());

        await earlyPlugin.OnLoadAsync(CancellationToken.None);
        await latePlugin.OnLoadAsync(CancellationToken.None);

        return new ModSimulationContext(
            env,
            configProvider,
            keyCatalog,
            snapshotProvider,
            weightPipeline,
            economyFeature,
            gridFeature,
            containerLootFeature,
            looseLootFeature,
            earlyPlugin,
            latePlugin);
    }

    public static AnalyticalContainerMetrics ComputeAnalyticalMetrics(
        ModSimulationContext ctx,
        string mapFolder,
        string containerLabel,
        MongoId containerId)
    {
        Location? loc = GetLocationByFolder(ctx.Environment.LocationTable, mapFolder);
        var staticLoot = loc?.StaticLoot?.Value;
        if (staticLoot == null || !staticLoot.TryGetValue(containerId, out StaticLootDetails? details) || details == null)
        {
            return new AnalyticalContainerMetrics(
                mapFolder, containerLabel, containerId, false,
                0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        }

        var (cellsH, cellsV, maxCount) = ReadContainerGridLimits(ctx.Environment.TemplateTable, containerId);
        int gridArea = cellsH * cellsV;
        double expectedItems = ContainerLootFeature.ComputeExpectedItemCount(details.ItemCountDistribution, gridArea);

        var itemFilter = new ItemFilterService(ctx.Environment.ItemConfig);
        double totalW = 0.0;
        double keyW = 0.0;
        double commonW = 0.0;
        double rareW = 0.0;
        double superRareW = 0.0;
        double ultraRareW = 0.0;
        double notExistW = 0.0;
        int uniqueActive = 0;

        foreach (ItemDistribution entry in details.ItemDistribution ?? [])
        {
            double w = entry.RelativeProbability ?? 0f;
            if (w <= 0.0 || InactiveSeasonalItems.Contains(entry.Tpl) || itemFilter.IsLootableItemBlacklisted(entry.Tpl))
            {
                continue;
            }

            uniqueActive++;
            totalW += w;

            if (ctx.KeyCatalog.ById.TryGetValue(entry.Tpl, out KeyDescriptor? kd))
            {
                keyW += w;
                switch (kd.Rarity)
                {
                    case KeyRarity.Common:
                        commonW += w;
                        break;
                    case KeyRarity.Rare:
                        rareW += w;
                        break;
                    case KeyRarity.SuperRare:
                        superRareW += w;
                        break;
                    case KeyRarity.UltraRare:
                        ultraRareW += w;
                        break;
                    default:
                        notExistW += w;
                        break;
                }
            }
        }

        double factor = totalW > 0.0 ? (100.0 * expectedItems / totalW) : 0.0;
        return new AnalyticalContainerMetrics(
            MapName: mapFolder,
            ContainerKind: containerLabel,
            ContainerId: containerId,
            ExistsOnMap: true,
            GridCellsH: cellsH,
            GridCellsV: cellsV,
            GridMaxCount: maxCount,
            UniquePoolItems: uniqueActive,
            TotalPoolWeight: totalW,
            TotalKeyAndKeycardWeight: keyW,
            ExpectedTotalItemsPerContainer: expectedItems,
            ExpectedKeysPer100Containers: keyW * factor,
            ExpectedCommonPer100: commonW * factor,
            ExpectedRarePer100: rareW * factor,
            ExpectedSuperRarePer100: superRareW * factor,
            ExpectedUltraRarePer100: ultraRareW * factor,
            ExpectedNotExistPer100: notExistW * factor);
    }

    public static MonteCarloContainerMetrics RunMonteCarlo(
        ModSimulationContext ctx,
        string mapFolder,
        MongoId containerId,
        int trials,
        int seed)
    {
        Location loc = GetLocationByFolder(ctx.Environment.LocationTable, mapFolder)
                       ?? throw new InvalidOperationException($"Map '{mapFolder}' not found.");
        StaticLootDetails details = loc.StaticLoot!.Value![containerId];
        var (cellsH, cellsV, _) = ReadContainerGridLimits(ctx.Environment.TemplateTable, containerId);
        var itemFilter = new ItemFilterService(ctx.Environment.ItemConfig);

        var countEntries = (details.ItemCountDistribution ?? [])
            .Where(static c => (c.RelativeProbability ?? 0f) > 0f)
            .Select(static c => (Count: Math.Max(0, c.Count ?? 0), Prob: (double)(c.RelativeProbability ?? 0f)))
            .ToArray();
        double totalCountProb = countEntries.Sum(static c => c.Prob);

        var poolEntries = (details.ItemDistribution ?? [])
            .Where(i => (i.RelativeProbability ?? 0f) > 0f
                        && !InactiveSeasonalItems.Contains(i.Tpl)
                        && !itemFilter.IsLootableItemBlacklisted(i.Tpl))
            .Select(static i => (i.Tpl, Prob: (double)(i.RelativeProbability ?? 0f)))
            .ToArray();
        double totalItemProb = poolEntries.Sum(static i => i.Prob);

        var cdf = new double[poolEntries.Length];
        double running = 0.0;
        for (int i = 0; i < poolEntries.Length; i++)
        {
            running += poolEntries[i].Prob;
            cdf[i] = running;
        }

        var rng = new Random(seed);
        int totalPlaced = 0;
        int totalKeys = 0;
        int containersWithKey = 0;
        int droppedDup = 0;
        int droppedFit = 0;

        var grid = new bool[cellsV, cellsH];
        var seenInContainer = new HashSet<MongoId>();

        for (int t = 0; t < trials; t++)
        {
            Array.Clear(grid);
            seenInContainer.Clear();

            double cr = rng.NextDouble() * totalCountProb;
            int desiredCount = 0;
            double acc = 0.0;
            foreach (var ce in countEntries)
            {
                acc += ce.Prob;
                if (cr <= acc)
                {
                    desiredCount = ce.Count;
                    break;
                }
            }

            int placed = 0;
            bool hasKey = false;

            for (int slot = 0; slot < desiredCount; slot++)
            {
                double ir = rng.NextDouble() * totalItemProb;
                int idx = Array.BinarySearch(cdf, ir);
                if (idx < 0)
                {
                    idx = Math.Min(~idx, poolEntries.Length - 1);
                }

                MongoId tpl = poolEntries[idx].Tpl;
                if (!seenInContainer.Add(tpl))
                {
                    droppedDup++;
                    continue;
                }

                var (w, h) = ctx.Environment.ItemDimensions.TryGetValue(tpl, out var dim) ? dim : (1, 1);
                if (!TryPlace2D(grid, cellsH, cellsV, w, h))
                {
                    droppedFit++;
                    continue;
                }

                placed++;
                totalPlaced++;
                if (ctx.KeyCatalog.ById.ContainsKey(tpl))
                {
                    totalKeys++;
                    hasKey = true;
                }
            }

            if (hasKey)
            {
                containersWithKey++;
            }
        }

        return new MonteCarloContainerMetrics(
            Trials: trials,
            SimulatedItemsPerContainer: (double)totalPlaced / trials,
            SimulatedKeysPer100Containers: 100.0 * totalKeys / trials,
            ContainersWithAtLeastOneKeyPercent: 100.0 * containersWithKey / trials,
            DroppedByNoDuplicates: droppedDup,
            DroppedByGridFit: droppedFit);
    }

    public static Location? GetLocationByFolder(LocationTable table, string folder)
    {
        var map = new Dictionary<string, Func<Location?>>(StringComparer.OrdinalIgnoreCase)
        {
            ["bigmap"] = () => table.Bigmap,
            ["factory4_day"] = () => table.Factory4Day,
            ["factory4_night"] = () => table.Factory4Night,
            ["factory_event"] = () => table.FactoryEvent,
            ["icebreaker"] = () => table.Icebreaker,
            ["interchange"] = () => table.Interchange,
            ["laboratory"] = () => table.Laboratory,
            ["laboratory_dark"] = () => table.LaboratoryDark,
            ["laboratory_event"] = () => table.LaboratoryEvent,
            ["lighthouse"] = () => table.Lighthouse,
            ["rezervbase"] = () => table.RezervBase,
            ["sandbox"] = () => table.Sandbox,
            ["sandbox_high"] = () => table.SandboxHigh,
            ["sandbox_start"] = () => table.SandboxStart,
            ["shoreline"] = () => table.Shoreline,
            ["tarkovstreets"] = () => table.TarkovStreets,
            ["terminal"] = () => table.Terminal,
            ["woods"] = () => table.Woods,
            ["labyrinth"] = () => table.Labyrinth,
        };

        return map.TryGetValue(folder, out var getter) ? getter() : null;
    }

    public static (int CellsH, int CellsV, int MaxCount) ReadContainerGridLimits(
        TemplateTable templateTable,
        MongoId containerId)
    {
        GridProperties? gp = templateTable.Items[containerId].Properties?.Grids?.FirstOrDefault()?.Properties;
        int h = gp?.CellsH ?? 1;
        int v = gp?.CellsV ?? 1;
        int area = h * v;
        int maxCount = gp?.MaxCount is > 0 ? Math.Min(area, (int)gp.MaxCount.Value) : area;
        return (h, v, maxCount);
    }

    private static bool TryPlace2D(bool[,] grid, int gridW, int gridH, int itemW, int itemH)
    {
        return TryFitOrientation(grid, gridW, gridH, itemW, itemH)
               || (itemW != itemH && TryFitOrientation(grid, gridW, gridH, itemH, itemW));
    }

    private static bool TryFitOrientation(bool[,] grid, int gridW, int gridH, int w, int h)
    {
        if (w > gridW || h > gridH)
        {
            return false;
        }

        for (int y = 0; y <= gridH - h; y++)
        {
            for (int x = 0; x <= gridW - w; x++)
            {
                bool fits = true;
                for (int dy = 0; dy < h && fits; dy++)
                {
                    for (int dx = 0; dx < w; dx++)
                    {
                        if (grid[y + dy, x + dx])
                        {
                            fits = false;
                            break;
                        }
                    }
                }

                if (fits)
                {
                    for (int dy = 0; dy < h; dy++)
                    {
                        for (int dx = 0; dx < w; dx++)
                        {
                            grid[y + dy, x + dx] = true;
                        }
                    }

                    return true;
                }
            }
        }

        return false;
    }
}

public class TestLoggerProxy : DispatchProxy
{
    public List<(string Level, string Message)> Entries { get; } = [];

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod != null && args is { Length: > 0 } && args[0] is string msg)
        {
            Entries.Add((targetMethod.Name, msg));
        }

        Type? ret = targetMethod?.ReturnType;
        if (ret == null || ret == typeof(void))
        {
            return null;
        }

        return ret.IsValueType ? Activator.CreateInstance(ret) : null;
    }

    public static ISptLogger<T> Create<T>() => Create<ISptLogger<T>, TestLoggerProxy>();

    public static (ISptLogger<T> Logger, TestLoggerProxy Recorder) CreateRecording<T>()
    {
        ISptLogger<T> proxy = Create<ISptLogger<T>, TestLoggerProxy>();
        return (proxy, (TestLoggerProxy)(object)proxy);
    }
}
