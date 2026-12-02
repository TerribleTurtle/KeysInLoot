using System.IO.Compression;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Spt.Config;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Utils;
using SPTarkov.Server.Core.Utils.Json;

namespace DynamicKeyLoot.Tests.Simulation;

public sealed record ItemMetadata(
    MongoId Id,
    MongoId ParentId,
    string Type,
    bool QuestItem,
    string? RarityPvE,
    int Width,
    int Height,
    double? HandbookPrice,
    double? FleaPrice,
    int? CellsH,
    int? CellsV,
    int? MaxCount,
    int? MaxUses = null);

public sealed record RawLooseItemEntry(
    string Id,
    MongoId Template,
    string? ParentId,
    string? SlotId,
    string? ComposedKey);

public sealed record RawLooseSpawnpoint(
    string LocationId,
    double Probability,
    string TemplateId,
    bool IsAlwaysSpawn,
    IReadOnlyList<RawLooseItemEntry> Items,
    IReadOnlyList<(string Key, double RelativeProbability)> ItemDistribution);

public sealed record RawLocationSnapshot(
    string FolderName,
    string? BaseId,
    bool HasStaticLoot,
    IReadOnlyDictionary<MongoId, RawContainerPool> Containers,
    IReadOnlyList<RawLooseSpawnpoint> LooseSpawnpoints);

public sealed record RawContainerPool(
    IReadOnlyList<(int Count, double RelativeProbability)> ItemCountDistribution,
    IReadOnlyList<(MongoId Tpl, double RelativeProbability)> ItemDistribution);

public sealed record RawTraderAssortSnapshot(
    IReadOnlyList<(MongoId Id, MongoId Template, string ParentId, string SlotId)> Items,
    IReadOnlyDictionary<MongoId, IReadOnlyList<IReadOnlyList<(MongoId Template, double Count)>>> BarterScheme,
    IReadOnlyDictionary<MongoId, int> LoyalLevelItems);

public sealed class SptDatabaseSnapshot
{
    public required string SourceLabel { get; init; }
    public required IReadOnlyList<ItemMetadata> Items { get; init; }
    public required IReadOnlySet<MongoId> Blacklist { get; init; }
    public required IReadOnlySet<MongoId> LootableItemBlacklist { get; init; }
    public required IReadOnlySet<MongoId> FenceBlacklist { get; init; }
    public required IReadOnlyDictionary<string, IReadOnlyDictionary<MongoId, int>> LootMaxSpawnLimits { get; init; }
    public required IReadOnlyDictionary<MongoId, RawTraderAssortSnapshot> Traders { get; init; }
    public required IReadOnlyDictionary<string, RawLocationSnapshot> Locations { get; init; }
    public required IReadOnlyDictionary<MongoId, (int Width, int Height)> ItemDimensions { get; init; }

    /// <summary>
    /// Creates a completely isolated in-memory SPT table environment so each simulation or test
    /// can mutate TemplateTable, Prices, Handbook, Grids, TradersTable, Fence.Blacklist, LocationConfig,
    /// RagfairConfig, and LazyLoad transformers cleanly without shared state.
    /// </summary>
    public InMemorySptEnvironment CreateFreshEnvironment(bool cacheLooseLoot = false)
    {
        var itemsDict = new Dictionary<MongoId, TemplateItem>(Items.Count);
        var pricesDict = new Dictionary<MongoId, double>();
        var handbookList = new List<HandbookItem>(Items.Count);

        foreach (var meta in Items)
        {
            var tpl = CreateTemplateItem(meta);
            itemsDict[meta.Id] = tpl;

            if (meta.FleaPrice.HasValue)
            {
                pricesDict[meta.Id] = meta.FleaPrice.Value;
            }

            if (meta.HandbookPrice.HasValue)
            {
                handbookList.Add(CreateHandbookItem(meta.Id, meta.HandbookPrice.Value));
            }
        }

        var handbook = (HandbookBase)RuntimeHelpers.GetUninitializedObject(typeof(HandbookBase));
        typeof(HandbookBase).GetProperty("Items")!.SetValue(handbook, handbookList);

        var templateTable = (TemplateTable)RuntimeHelpers.GetUninitializedObject(typeof(TemplateTable));
        typeof(TemplateTable).GetProperty("Items")!.SetValue(templateTable, itemsDict);
        typeof(TemplateTable).GetProperty("Prices")!.SetValue(templateTable, pricesDict);
        typeof(TemplateTable).GetProperty("Handbook")!.SetValue(templateTable, handbook);

        var locationTable = (LocationTable)RuntimeHelpers.GetUninitializedObject(typeof(LocationTable));
        PopulateLocationTable(locationTable, Locations, cacheLooseLoot);

        var itemConfig = (ItemConfig)RuntimeHelpers.GetUninitializedObject(typeof(ItemConfig));
        typeof(ItemConfig).GetProperty("Blacklist")!.SetValue(itemConfig, new HashSet<MongoId>(Blacklist));
        typeof(ItemConfig).GetProperty("LootableItemBlacklist")!.SetValue(itemConfig, new HashSet<MongoId>(LootableItemBlacklist));

        var fenceConfig = (FenceConfig)RuntimeHelpers.GetUninitializedObject(typeof(FenceConfig));
        typeof(FenceConfig).GetProperty("Blacklist")!.SetValue(fenceConfig, new HashSet<MongoId>(FenceBlacklist));

        var traderConfig = (TraderConfig)RuntimeHelpers.GetUninitializedObject(typeof(TraderConfig));
        typeof(TraderConfig).GetProperty("Fence")!.SetValue(traderConfig, fenceConfig);

        var locationConfig = (LocationConfig)RuntimeHelpers.GetUninitializedObject(typeof(LocationConfig));
        var limitsDict = new Dictionary<string, Dictionary<MongoId, int>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (mapKey, mapLimits) in LootMaxSpawnLimits)
        {
            limitsDict[mapKey] = new Dictionary<MongoId, int>(mapLimits);
        }
        typeof(LocationConfig).GetProperty("LootMaxSpawnLimits")!.SetValue(locationConfig, limitsDict);

        var tradersTable = new TradersTable();
        foreach (var (traderId, rawTrader) in Traders)
        {
            var assort = new TraderAssort
            {
                Items = rawTrader.Items.Select(it => new Item
                {
                    Id = it.Id,
                    Template = it.Template,
                    ParentId = it.ParentId,
                    SlotId = it.SlotId
                }).ToList(),
                BarterScheme = rawTrader.BarterScheme.ToDictionary(
                    kvp => kvp.Key,
                    kvp => kvp.Value.Select(group => group.Select(b => new BarterScheme
                    {
                        Template = b.Template,
                        Count = b.Count
                    }).ToList()).ToList()),
                LoyalLevelItems = new Dictionary<MongoId, int>(rawTrader.LoyalLevelItems)
            };

            var trader = (Trader)RuntimeHelpers.GetUninitializedObject(typeof(Trader));
            typeof(Trader).GetProperty("Assort")!.SetValue(trader, assort);
            tradersTable[traderId] = trader;
        }

        var ragfairBlacklist = (RagfairBlacklist)RuntimeHelpers.GetUninitializedObject(typeof(RagfairBlacklist));
        ragfairBlacklist.Custom = [];

        var dynamicRagfair = (Dynamic)RuntimeHelpers.GetUninitializedObject(typeof(Dynamic));
        dynamicRagfair.Blacklist = ragfairBlacklist;

        var ragfairConfig = (RagfairConfig)RuntimeHelpers.GetUninitializedObject(typeof(RagfairConfig));
        typeof(RagfairConfig).GetProperty("Dynamic")!.SetValue(ragfairConfig, dynamicRagfair);

        return new InMemorySptEnvironment(
            SourceLabel,
            templateTable,
            locationTable,
            tradersTable,
            itemConfig,
            traderConfig,
            locationConfig,
            ragfairConfig,
            ItemDimensions);
    }

    private static TemplateItem CreateTemplateItem(ItemMetadata meta)
    {
        var item = (TemplateItem)RuntimeHelpers.GetUninitializedObject(typeof(TemplateItem));
        typeof(TemplateItem).GetProperty("Id")!.SetValue(item, meta.Id);
        typeof(TemplateItem).GetProperty("Parent")!.SetValue(item, meta.ParentId);
        typeof(TemplateItem).GetProperty("Type")!.SetValue(item, meta.Type);

        var props = (TemplateItemProperties)RuntimeHelpers.GetUninitializedObject(typeof(TemplateItemProperties));
        typeof(TemplateItemProperties).GetProperty("RarityPvE")!.SetValue(props, meta.RarityPvE);
        typeof(TemplateItemProperties).GetProperty("QuestItem")!.SetValue(props, meta.QuestItem);
        props.MaximumNumberOfUsage = meta.MaxUses;
        props.CanSellOnRagfair = !string.Equals(meta.Type, "Node", StringComparison.OrdinalIgnoreCase);

        if (meta.CellsH.HasValue && meta.CellsV.HasValue)
        {
            var grid = (Grid)RuntimeHelpers.GetUninitializedObject(typeof(Grid));
            var gridProps = (GridProperties)RuntimeHelpers.GetUninitializedObject(typeof(GridProperties));
            gridProps.CellsH = meta.CellsH.Value;
            gridProps.CellsV = meta.CellsV.Value;
            gridProps.MaxCount = meta.MaxCount ?? (meta.CellsH.Value * meta.CellsV.Value);
            typeof(Grid).GetProperty("Properties")!.SetValue(grid, gridProps);
            typeof(TemplateItemProperties).GetProperty("Grids")!.SetValue(props, new List<Grid> { grid });
        }

        typeof(TemplateItem).GetProperty("Properties")!.SetValue(item, props);
        return item;
    }

    private static HandbookItem CreateHandbookItem(MongoId id, double price)
    {
        var hb = (HandbookItem)RuntimeHelpers.GetUninitializedObject(typeof(HandbookItem));
        typeof(HandbookItem).GetProperty("Id")!.SetValue(hb, id);
        typeof(HandbookItem).GetProperty("Price")!.SetValue(hb, price);
        return hb;
    }

    private static LooseLoot BuildFreshLooseLoot(IReadOnlyList<RawLooseSpawnpoint> rawSpawnpoints)
    {
        var spawnpoints = new List<Spawnpoint>(rawSpawnpoints.Count);
        foreach (var rawSp in rawSpawnpoints)
        {
            var items = new List<SptLootItem>(rawSp.Items.Count);
            foreach (var it in rawSp.Items)
            {
                items.Add(new SptLootItem
                {
                    Id = string.IsNullOrWhiteSpace(it.Id) ? new MongoId() : new MongoId(it.Id),
                    Template = it.Template,
                    ParentId = it.ParentId,
                    SlotId = it.SlotId,
                    ComposedKey = it.ComposedKey
                });
            }

            var dist = new List<LooseLootItemDistribution>(rawSp.ItemDistribution.Count);
            foreach (var (key, relProb) in rawSp.ItemDistribution)
            {
                dist.Add(new LooseLootItemDistribution
                {
                    ComposedKey = new ComposedKey { Key = key },
                    RelativeProbability = relProb
                });
            }

            spawnpoints.Add(new Spawnpoint
            {
                LocationId = rawSp.LocationId,
                Probability = rawSp.Probability,
                Template = new SpawnpointTemplate
                {
                    Id = rawSp.TemplateId,
                    IsAlwaysSpawn = rawSp.IsAlwaysSpawn,
                    Items = items
                },
                ItemDistribution = dist
            });
        }

        return new LooseLoot
        {
            Spawnpoints = spawnpoints
        };
    }

    private static void PopulateLocationTable(
        LocationTable locationTable,
        IReadOnlyDictionary<string, RawLocationSnapshot> locations,
        bool cacheLooseLoot)
    {
        var folderToProperty = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["bigmap"] = nameof(LocationTable.Bigmap),
            ["develop"] = nameof(LocationTable.Develop),
            ["factory4_day"] = nameof(LocationTable.Factory4Day),
            ["factory4_night"] = nameof(LocationTable.Factory4Night),
            ["hideout"] = nameof(LocationTable.Hideout),
            ["interchange"] = nameof(LocationTable.Interchange),
            ["laboratory"] = nameof(LocationTable.Laboratory),
            ["lighthouse"] = nameof(LocationTable.Lighthouse),
            ["privatearea"] = nameof(LocationTable.PrivateArea),
            ["rezervbase"] = nameof(LocationTable.RezervBase),
            ["shoreline"] = nameof(LocationTable.Shoreline),
            ["suburbs"] = nameof(LocationTable.Suburbs),
            ["tarkovstreets"] = nameof(LocationTable.TarkovStreets),
            ["labyrinth"] = nameof(LocationTable.Labyrinth),
            ["terminal"] = nameof(LocationTable.Terminal),
            ["town"] = nameof(LocationTable.Town),
            ["woods"] = nameof(LocationTable.Woods),
            ["sandbox"] = nameof(LocationTable.Sandbox),
            ["sandbox_high"] = nameof(LocationTable.SandboxHigh),
        };

        foreach (var (folder, rawLoc) in locations)
        {
            if (!folderToProperty.TryGetValue(folder, out var propName))
            {
                continue;
            }

            var prop = typeof(LocationTable).GetProperty(propName);
            if (prop == null)
            {
                continue;
            }

            var loc = (Location)RuntimeHelpers.GetUninitializedObject(typeof(Location));
            var locBase = (LocationBase)RuntimeHelpers.GetUninitializedObject(typeof(LocationBase));
            typeof(LocationBase).GetProperty("Id")!.SetValue(locBase, rawLoc.BaseId);
            typeof(Location).GetProperty("Base")!.SetValue(loc, locBase);

            if (rawLoc.HasStaticLoot)
            {
                var lazyLoot = new LazyLoad<Dictionary<MongoId, StaticLootDetails>>(() =>
                {
                    var dict = new Dictionary<MongoId, StaticLootDetails>(rawLoc.Containers.Count);
                    foreach (var (cid, pool) in rawLoc.Containers)
                    {
                        dict[cid] = new StaticLootDetails
                        {
                            ItemCountDistribution = pool.ItemCountDistribution
                                .Select(c => new ItemCountDistribution { Count = c.Count, RelativeProbability = (float)c.RelativeProbability })
                                .ToArray(),
                            ItemDistribution = pool.ItemDistribution
                                .Select(i => new ItemDistribution { Tpl = i.Tpl, RelativeProbability = (float)i.RelativeProbability })
                                .ToArray()
                        };
                    }
                    return dict;
                }, false);

                typeof(Location).GetProperty("StaticLoot")!.SetValue(loc, lazyLoot);

                LooseLoot? cachedLooseInstance = cacheLooseLoot ? BuildFreshLooseLoot(rawLoc.LooseSpawnpoints) : null;
                var lazyLoose = new LazyLoad<LooseLoot>(
                    () => cachedLooseInstance ?? BuildFreshLooseLoot(rawLoc.LooseSpawnpoints),
                    false);
                typeof(Location).GetProperty("LooseLoot")!.SetValue(loc, lazyLoose);
            }

            prop.SetValue(locationTable, loc);
        }
    }
}

public sealed record InMemorySptEnvironment(
    string SourceLabel,
    TemplateTable TemplateTable,
    LocationTable LocationTable,
    TradersTable TradersTable,
    ItemConfig ItemConfig,
    TraderConfig TraderConfig,
    LocationConfig LocationConfig,
    RagfairConfig RagfairConfig,
    IReadOnlyDictionary<MongoId, (int Width, int Height)> ItemDimensions);

public static class SptDatabaseLoader
{
    private static SptDatabaseSnapshot? _cachedGoldenSnapshot;
    private static readonly Dictionary<string, SptDatabaseSnapshot> _cachedLiveSnapshots = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object _sync = new();

    public static SptDatabaseSnapshot LoadGoldenFixture(string? fixturePath = null)
    {
        lock (_sync)
        {
            if (fixturePath == null && _cachedGoldenSnapshot != null)
            {
                return _cachedGoldenSnapshot;
            }

            string resolvedPath = fixturePath
                ?? System.IO.Path.Combine(AppContext.BaseDirectory, "TestData", "spt416_golden_fixture.json.gz");

            if (!File.Exists(resolvedPath))
            {
                throw new FileNotFoundException($"Golden SPT fixture not found at {resolvedPath}");
            }

            using var fs = File.OpenRead(resolvedPath);
            using var gz = new GZipStream(fs, CompressionMode.Decompress);
            var dto = JsonSerializer.Deserialize<GoldenFixtureDto>(gz)
                ?? throw new InvalidDataException("Failed to deserialize golden SPT fixture.");

            var items = new List<ItemMetadata>(dto.Items.Count);
            var dims = new Dictionary<MongoId, (int Width, int Height)>(dto.Items.Count);
            var idByIndex = new MongoId[dto.Items.Count];
            var rootFallback = new MongoId("54009119af1c881c07000029");

            for (int i = 0; i < dto.Items.Count; i++)
            {
                var entry = dto.Items[i];
                var id = new MongoId(entry.Id);
                var parent = string.IsNullOrWhiteSpace(entry.Parent) ? rootFallback : new MongoId(entry.Parent);
                idByIndex[i] = id;
                dims[id] = (Math.Max(1, entry.W), Math.Max(1, entry.H));

                items.Add(new ItemMetadata(
                    id,
                    parent,
                    entry.Type,
                    entry.Quest,
                    entry.Rarity,
                    Math.Max(1, entry.W),
                    Math.Max(1, entry.H),
                    entry.Hb,
                    entry.Flea,
                    entry.CellsH,
                    entry.CellsV,
                    entry.MaxCount,
                    entry.MaxUses));
            }

            var lootLimits = new Dictionary<string, IReadOnlyDictionary<MongoId, int>>(StringComparer.OrdinalIgnoreCase);
            foreach (var (mapKey, mapDict) in dto.LootMaxSpawnLimits)
            {
                lootLimits[mapKey] = mapDict.ToDictionary(kvp => new MongoId(kvp.Key), kvp => kvp.Value);
            }

            var traders = new Dictionary<MongoId, RawTraderAssortSnapshot>(dto.Traders.Count);
            foreach (var (traderIdStr, tDto) in dto.Traders)
            {
                var tItems = tDto.Items
                    .Select(i => (new MongoId(i.Id), new MongoId(i.Tpl), i.ParentId, i.SlotId))
                    .ToList();
                var tBarter = tDto.BarterScheme.ToDictionary(
                    kvp => new MongoId(kvp.Key),
                    kvp => (IReadOnlyList<IReadOnlyList<(MongoId Template, double Count)>>)kvp.Value
                        .Select(grp => (IReadOnlyList<(MongoId Template, double Count)>)grp
                            .Select(b => (new MongoId(b.Tpl), b.Count))
                            .ToList())
                        .ToList());
                var tLoyal = tDto.LoyalLevelItems.ToDictionary(kvp => new MongoId(kvp.Key), kvp => kvp.Value);
                traders[new MongoId(traderIdStr)] = new RawTraderAssortSnapshot(tItems, tBarter, tLoyal);
            }

            var locations = new Dictionary<string, RawLocationSnapshot>(StringComparer.OrdinalIgnoreCase);
            foreach (var (locKey, locDto) in dto.Locations)
            {
                var containers = new Dictionary<MongoId, RawContainerPool>(locDto.Containers.Count);
                foreach (var (cidStr, cDto) in locDto.Containers)
                {
                    var cid = new MongoId(cidStr);
                    var countDist = cDto.ItemCountDistribution
                        .Select(pair => ((int)Math.Round(pair[0]), pair[1]))
                        .ToList();
                    var itemDist = cDto.ItemDistribution
                        .Select(pair => (idByIndex[(int)Math.Round(pair[0])], pair[1]))
                        .ToList();
                    containers[cid] = new RawContainerPool(countDist, itemDist);
                }

                var looseList = new List<RawLooseSpawnpoint>(locDto.LooseSpawnpoints.Count);
                foreach (var spDto in locDto.LooseSpawnpoints)
                {
                    var spItems = spDto.Items
                        .Select(it => new RawLooseItemEntry(
                            it.Id,
                            new MongoId(it.Tpl),
                            it.ParentId,
                            it.SlotId,
                            it.ComposedKey))
                        .ToList();
                    var spDist = spDto.Dist
                        .Select(d => (d.Key, d.RelProb))
                        .ToList();
                    looseList.Add(new RawLooseSpawnpoint(
                        spDto.LocationId,
                        spDto.Probability,
                        spDto.TemplateId,
                        spDto.IsAlwaysSpawn,
                        spItems,
                        spDist));
                }

                locations[locKey] = new RawLocationSnapshot(locKey, locDto.BaseId, locDto.HasStaticLoot, containers, looseList);
            }

            var snapshot = new SptDatabaseSnapshot
            {
                SourceLabel = $"GoldenFixture (SPT {dto.SptVersion})",
                Items = items,
                Blacklist = dto.Blacklist.Select(x => new MongoId(x)).ToHashSet(),
                LootableItemBlacklist = dto.LootableItemBlacklist.Select(x => new MongoId(x)).ToHashSet(),
                FenceBlacklist = dto.FenceBlacklist.Select(x => new MongoId(x)).ToHashSet(),
                LootMaxSpawnLimits = lootLimits,
                Traders = traders,
                Locations = locations,
                ItemDimensions = dims
            };

            if (fixturePath == null)
            {
                _cachedGoldenSnapshot = snapshot;
            }

            return snapshot;
        }
    }

    public static SptDatabaseSnapshot LoadLiveSptData(string sptDataPath)
    {
        if (!Directory.Exists(sptDataPath))
        {
            throw new DirectoryNotFoundException($"Live SPT_DATA_PATH directory does not exist: {sptDataPath}");
        }

        string fullRoot = System.IO.Path.GetFullPath(sptDataPath);
        lock (_sync)
        {
            if (_cachedLiveSnapshots.TryGetValue(fullRoot, out var cached))
            {
                return cached;
            }

            var jsonUtil = CreateSptJsonUtil();

            var rawItems = jsonUtil.DeserializeFromFile<Dictionary<MongoId, TemplateItem>>(
                System.IO.Path.Combine(fullRoot, "database", "templates", "items.json"))
                ?? throw new InvalidDataException("Failed to deserialize items.json via SPT JsonUtil.");

            var rawPrices = jsonUtil.DeserializeFromFile<Dictionary<MongoId, double>>(
                System.IO.Path.Combine(fullRoot, "database", "templates", "prices.json"))
                ?? new Dictionary<MongoId, double>();

            var rawHandbook = jsonUtil.DeserializeFromFile<HandbookBase>(
                System.IO.Path.Combine(fullRoot, "database", "templates", "handbook.json"))
                ?? throw new InvalidDataException("Failed to deserialize handbook.json via SPT JsonUtil.");

            var rawItemConfig = jsonUtil.DeserializeFromFile<ItemConfig>(
                System.IO.Path.Combine(fullRoot, "configs", "item.json"))
                ?? throw new InvalidDataException("Failed to deserialize configs/item.json via SPT JsonUtil.");

            var rawTraderConfig = jsonUtil.DeserializeFromFile<TraderConfig>(
                System.IO.Path.Combine(fullRoot, "configs", "trader.json"))
                ?? throw new InvalidDataException("Failed to deserialize configs/trader.json via SPT JsonUtil.");

            var rawLocationConfig = jsonUtil.DeserializeFromFile<LocationConfig>(
                System.IO.Path.Combine(fullRoot, "configs", "location.json"))
                ?? throw new InvalidDataException("Failed to deserialize configs/location.json via SPT JsonUtil.");

            var hbById = new Dictionary<MongoId, double>();
            if (rawHandbook.Items != null)
            {
                foreach (var h in rawHandbook.Items)
                {
                    if (h.Price.HasValue)
                    {
                        hbById[h.Id] = h.Price.Value;
                    }
                }
            }

            var widthProp = typeof(TemplateItemProperties).GetProperty("Width");
            var heightProp = typeof(TemplateItemProperties).GetProperty("Height");
            var rootFallback = new MongoId("54009119af1c881c07000029");

            var items = new List<ItemMetadata>(rawItems.Count);
            var dims = new Dictionary<MongoId, (int Width, int Height)>(rawItems.Count);

            foreach (var (id, tpl) in rawItems)
            {
                int w = ReadPositiveDimension(widthProp, tpl.Properties);
                int h = ReadPositiveDimension(heightProp, tpl.Properties);
                dims[id] = (w, h);

                int? cellsH = null;
                int? cellsV = null;
                int? maxCount = null;
                var firstGrid = tpl.Properties?.Grids?.FirstOrDefault()?.Properties;
                if (firstGrid != null)
                {
                    cellsH = firstGrid.CellsH;
                    cellsV = firstGrid.CellsV;
                    maxCount = firstGrid.MaxCount.HasValue ? (int)firstGrid.MaxCount.Value : null;
                }

                MongoId parentId = rootFallback;
                try
                {
                    if (!string.IsNullOrWhiteSpace(tpl.Parent))
                    {
                        parentId = new MongoId(tpl.Parent);
                    }
                }
                catch (Exception ex) when (ex is FormatException or ArgumentException)
                {
                    parentId = rootFallback;
                }

                items.Add(new ItemMetadata(
                    id,
                    parentId,
                    tpl.Type ?? "Item",
                    tpl.Properties?.QuestItem == true,
                    tpl.Properties?.RarityPvE?.ToString(),
                    w,
                    h,
                    hbById.TryGetValue(id, out var hbp) ? hbp : null,
                    rawPrices.TryGetValue(id, out var fp) ? fp : null,
                    cellsH,
                    cellsV,
                    maxCount,
                    tpl.Properties?.MaximumNumberOfUsage));
            }

            var lootLimits = new Dictionary<string, IReadOnlyDictionary<MongoId, int>>(StringComparer.OrdinalIgnoreCase);
            foreach (var (mapKey, mapDict) in rawLocationConfig.LootMaxSpawnLimits)
            {
                lootLimits[mapKey] = new Dictionary<MongoId, int>(mapDict);
            }

            var traders = new Dictionary<MongoId, RawTraderAssortSnapshot>();
            string tradersDir = System.IO.Path.Combine(fullRoot, "database", "traders");
            if (Directory.Exists(tradersDir))
            {
                foreach (var tDir in Directory.GetDirectories(tradersDir))
                {
                    string assortPath = System.IO.Path.Combine(tDir, "assort.json");
                    if (!File.Exists(assortPath))
                    {
                        continue;
                    }

                    string folderId = System.IO.Path.GetFileName(tDir);
                    if (folderId.Length != 24)
                    {
                        continue;
                    }

                    var rawAssort = jsonUtil.DeserializeFromFile<TraderAssort>(assortPath);
                    if (rawAssort?.Items == null || rawAssort.BarterScheme == null)
                    {
                        continue;
                    }

                    var tItems = rawAssort.Items
                        .Where(it => string.IsNullOrEmpty(it.ParentId) || it.ParentId == "hideout")
                        .Select(it => (it.Id, it.Template, it.ParentId ?? "hideout", it.SlotId ?? "hideout"))
                        .ToList();
                    var tBarter = rawAssort.BarterScheme.ToDictionary(
                        kvp => kvp.Key,
                        kvp => (IReadOnlyList<IReadOnlyList<(MongoId Template, double Count)>>)kvp.Value
                            .Select(grp => (IReadOnlyList<(MongoId Template, double Count)>)grp
                                .Select(b => (b.Template, b.Count ?? 0.0))
                                .ToList())
                            .ToList());
                    var tLoyal = rawAssort.LoyalLevelItems != null
                        ? new Dictionary<MongoId, int>(rawAssort.LoyalLevelItems)
                        : new Dictionary<MongoId, int>();
                    traders[new MongoId(folderId)] = new RawTraderAssortSnapshot(tItems, tBarter, tLoyal);
                }
            }

            var locations = new Dictionary<string, RawLocationSnapshot>(StringComparer.OrdinalIgnoreCase);
            string locationsDir = System.IO.Path.Combine(fullRoot, "database", "locations");
            foreach (var dir in Directory.GetDirectories(locationsDir))
            {
                string folderName = System.IO.Path.GetFileName(dir);
                string basePath = System.IO.Path.Combine(dir, "base.json");
                string staticLootPath = System.IO.Path.Combine(dir, "staticLoot.json");
                string looseLootPath = System.IO.Path.Combine(dir, "looseLoot.json");

                string? baseId = folderName;
                if (File.Exists(basePath))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllBytes(basePath));
                    if (doc.RootElement.TryGetProperty("Id", out var idEl))
                    {
                        baseId = idEl.GetString();
                    }
                }

                if (!File.Exists(staticLootPath))
                {
                    locations[folderName] = new RawLocationSnapshot(
                        folderName, baseId, false, new Dictionary<MongoId, RawContainerPool>(), []);
                    continue;
                }

                var rawStaticLoot = jsonUtil.DeserializeFromFile<Dictionary<MongoId, StaticLootDetails>>(staticLootPath)
                    ?? new Dictionary<MongoId, StaticLootDetails>();

                var containers = new Dictionary<MongoId, RawContainerPool>(rawStaticLoot.Count);
                foreach (var (cid, details) in rawStaticLoot)
                {
                    var countDist = (details.ItemCountDistribution ?? [])
                        .Select(c => ((int)(c.Count ?? 0), (double)(c.RelativeProbability ?? 0f)))
                        .ToList();
                    var itemDist = (details.ItemDistribution ?? [])
                        .Select(i => (i.Tpl, (double)(i.RelativeProbability ?? 0f)))
                        .ToList();
                    containers[cid] = new RawContainerPool(countDist, itemDist);
                }

                var looseList = new List<RawLooseSpawnpoint>();
                if (File.Exists(looseLootPath))
                {
                    var rawLoose = jsonUtil.DeserializeFromFile<LooseLoot>(looseLootPath);
                    foreach (var sp in rawLoose?.Spawnpoints ?? [])
                    {
                        if (sp.Template?.Items == null || sp.ItemDistribution == null)
                        {
                            continue;
                        }

                        var spItems = sp.Template.Items
                            .Select(it => new RawLooseItemEntry(
                                it.Id.ToString(),
                                it.Template,
                                it.ParentId,
                                it.SlotId,
                                it.ComposedKey))
                            .ToList();
                        var spDist = sp.ItemDistribution
                            .Where(d => !string.IsNullOrEmpty(d.ComposedKey?.Key))
                            .Select(d => (d.ComposedKey!.Key!, d.RelativeProbability ?? 0.0))
                            .ToList();
                        looseList.Add(new RawLooseSpawnpoint(
                            sp.LocationId ?? string.Empty,
                            sp.Probability ?? 0.0,
                            sp.Template.Id ?? string.Empty,
                            sp.Template.IsAlwaysSpawn == true,
                            spItems,
                            spDist));
                    }
                }

                locations[folderName] = new RawLocationSnapshot(folderName, baseId, true, containers, looseList);
            }

            var snapshot = new SptDatabaseSnapshot
            {
                SourceLabel = $"LiveSPT ({fullRoot})",
                Items = items,
                Blacklist = (rawItemConfig.Blacklist ?? []).ToHashSet(),
                LootableItemBlacklist = (rawItemConfig.LootableItemBlacklist ?? []).ToHashSet(),
                FenceBlacklist = (rawTraderConfig.Fence?.Blacklist ?? []).ToHashSet(),
                LootMaxSpawnLimits = lootLimits,
                Traders = traders,
                Locations = locations,
                ItemDimensions = dims
            };

            _cachedLiveSnapshots[fullRoot] = snapshot;
            return snapshot;
        }
    }

    public static GlobalTable DeserializeGlobalTableForLoot(JsonUtil jsonUtil, string globalsPath)
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(globalsPath));
        var gt = (GlobalTable)RuntimeHelpers.GetUninitializedObject(typeof(GlobalTable));
        if (doc.RootElement.TryGetProperty("ItemPresets", out var presetsEl))
        {
            var presets = jsonUtil.Deserialize<Dictionary<MongoId, Preset>>(presetsEl.GetRawText()) ?? [];
            typeof(GlobalTable).GetProperty("ItemPresets")!.SetValue(gt, presets);
        }

        var cfgProp = typeof(GlobalTable).GetProperty("Configuration")!;
        var cfgObj = RuntimeHelpers.GetUninitializedObject(cfgProp.PropertyType);
        var eventTypeProp = cfgProp.PropertyType.GetProperty("EventType");
        if (eventTypeProp != null)
        {
            var emptyEvents = Activator.CreateInstance(eventTypeProp.PropertyType);
            eventTypeProp.SetValue(cfgObj, emptyEvents);
        }

        cfgProp.SetValue(gt, cfgObj);
        return gt;
    }

    private static int ReadPositiveDimension(PropertyInfo? prop, TemplateItemProperties? target)
    {
        if (prop == null || target == null)
        {
            return 1;
        }

        var raw = prop.GetValue(target);
        if (raw == null)
        {
            return 1;
        }

        int converted = Convert.ToInt32(raw, System.Globalization.CultureInfo.InvariantCulture);
        return Math.Max(1, converted);
    }

    public static JsonUtil CreateSptJsonUtil()
    {
        var asm = typeof(JsonUtil).Assembly;
        var registrators = asm.GetTypes()
            .Where(t => !t.IsAbstract && !t.IsInterface && typeof(IJsonConverterRegistrator).IsAssignableFrom(t)
                        && t.GetConstructors().Any(c => c.GetParameters().Length == 0))
            .Select(t => (IJsonConverterRegistrator)Activator.CreateInstance(t)!)
            .ToList();

        return new JsonUtil(registrators);
    }

    public static void RegisterModdedKeyTemplate(
        TemplateTable table,
        MongoId id,
        MongoId parentId,
        double handbookPrice,
        string rarityPvE = "Rare",
        int maxUses = 20,
        string? name = null,
        double? fleaPrice = null,
        Dictionary<MongoId, double>? pricesTable = null)
    {
        var item = (TemplateItem)RuntimeHelpers.GetUninitializedObject(typeof(TemplateItem));
        typeof(TemplateItem).GetProperty("Id")!.SetValue(item, id);
        typeof(TemplateItem).GetProperty("Parent")!.SetValue(item, parentId);
        typeof(TemplateItem).GetProperty("Type")!.SetValue(item, "Item");
        typeof(TemplateItem).GetProperty("Name")!.SetValue(item, name ?? $"ModdedKey_{id}");

        var props = (TemplateItemProperties)RuntimeHelpers.GetUninitializedObject(typeof(TemplateItemProperties));
        typeof(TemplateItemProperties).GetProperty("RarityPvE")!.SetValue(props, rarityPvE);
        typeof(TemplateItemProperties).GetProperty("QuestItem")!.SetValue(props, false);
        props.MaximumNumberOfUsage = maxUses;
        props.CanSellOnRagfair = true;
        typeof(TemplateItem).GetProperty("Properties")!.SetValue(item, props);

        table.Items[id] = item;

        var hb = (HandbookItem)RuntimeHelpers.GetUninitializedObject(typeof(HandbookItem));
        typeof(HandbookItem).GetProperty("Id")!.SetValue(hb, id);
        typeof(HandbookItem).GetProperty("Price")!.SetValue(hb, handbookPrice);
        table.Handbook.Items.Add(hb);

        if (fleaPrice.HasValue)
        {
            (pricesTable ?? table.Prices)[id] = fleaPrice.Value;
        }
    }

    private sealed class GoldenFixtureDto
    {
        [JsonPropertyName("sptVersion")]
        public string SptVersion { get; set; } = string.Empty;

        [JsonPropertyName("blacklist")]
        public List<string> Blacklist { get; set; } = [];

        [JsonPropertyName("lootableItemBlacklist")]
        public List<string> LootableItemBlacklist { get; set; } = [];

        [JsonPropertyName("fenceBlacklist")]
        public List<string> FenceBlacklist { get; set; } = [];

        [JsonPropertyName("lootMaxSpawnLimits")]
        public Dictionary<string, Dictionary<string, int>> LootMaxSpawnLimits { get; set; } = new();

        [JsonPropertyName("traders")]
        public Dictionary<string, GoldenTraderDto> Traders { get; set; } = new();

        [JsonPropertyName("items")]
        public List<GoldenItemDto> Items { get; set; } = [];

        [JsonPropertyName("locations")]
        public Dictionary<string, GoldenLocationDto> Locations { get; set; } = new();
    }

    private sealed class GoldenTraderDto
    {
        [JsonPropertyName("items")]
        public List<GoldenAssortItemDto> Items { get; set; } = [];

        [JsonPropertyName("barterScheme")]
        public Dictionary<string, List<List<GoldenBarterEntryDto>>> BarterScheme { get; set; } = new();

        [JsonPropertyName("loyalLevelItems")]
        public Dictionary<string, int> LoyalLevelItems { get; set; } = new();
    }

    private sealed class GoldenAssortItemDto
    {
        [JsonPropertyName("id")]
        public string Id { get; set; } = string.Empty;

        [JsonPropertyName("tpl")]
        public string Tpl { get; set; } = string.Empty;

        [JsonPropertyName("parentId")]
        public string ParentId { get; set; } = "hideout";

        [JsonPropertyName("slotId")]
        public string SlotId { get; set; } = "hideout";
    }

    private sealed class GoldenBarterEntryDto
    {
        [JsonPropertyName("count")]
        public double Count { get; set; }

        [JsonPropertyName("_tpl")]
        public string Tpl { get; set; } = string.Empty;
    }

    private sealed class GoldenItemDto
    {
        [JsonPropertyName("id")]
        public string Id { get; set; } = string.Empty;

        [JsonPropertyName("parent")]
        public string Parent { get; set; } = string.Empty;

        [JsonPropertyName("type")]
        public string Type { get; set; } = "Item";

        [JsonPropertyName("w")]
        public int W { get; set; } = 1;

        [JsonPropertyName("h")]
        public int H { get; set; } = 1;

        [JsonPropertyName("quest")]
        public bool Quest { get; set; }

        [JsonPropertyName("rarity")]
        public string? Rarity { get; set; }

        [JsonPropertyName("hb")]
        public double? Hb { get; set; }

        [JsonPropertyName("flea")]
        public double? Flea { get; set; }

        [JsonPropertyName("cellsH")]
        public int? CellsH { get; set; }

        [JsonPropertyName("cellsV")]
        public int? CellsV { get; set; }

        [JsonPropertyName("maxCount")]
        public int? MaxCount { get; set; }

        [JsonPropertyName("maxUses")]
        public int? MaxUses { get; set; }
    }

    private sealed class GoldenLocationDto
    {
        [JsonPropertyName("baseId")]
        public string? BaseId { get; set; }

        [JsonPropertyName("hasStaticLoot")]
        public bool HasStaticLoot { get; set; }

        [JsonPropertyName("containers")]
        public Dictionary<string, GoldenContainerDto> Containers { get; set; } = new();

        [JsonPropertyName("looseSpawnpoints")]
        public List<GoldenLooseSpawnpointDto> LooseSpawnpoints { get; set; } = [];
    }

    private sealed class GoldenContainerDto
    {
        [JsonPropertyName("itemCountDistribution")]
        public List<double[]> ItemCountDistribution { get; set; } = [];

        [JsonPropertyName("itemDistribution")]
        public List<double[]> ItemDistribution { get; set; } = [];
    }

    private sealed class GoldenLooseSpawnpointDto
    {
        [JsonPropertyName("locationId")]
        public string LocationId { get; set; } = string.Empty;

        [JsonPropertyName("probability")]
        public double Probability { get; set; }

        [JsonPropertyName("templateId")]
        public string TemplateId { get; set; } = string.Empty;

        [JsonPropertyName("isAlwaysSpawn")]
        public bool IsAlwaysSpawn { get; set; }

        [JsonPropertyName("items")]
        public List<GoldenLooseItemDto> Items { get; set; } = [];

        [JsonPropertyName("dist")]
        public List<GoldenLooseDistDto> Dist { get; set; } = [];
    }

    private sealed class GoldenLooseItemDto
    {
        [JsonPropertyName("id")]
        public string Id { get; set; } = string.Empty;

        [JsonPropertyName("tpl")]
        public string Tpl { get; set; } = string.Empty;

        [JsonPropertyName("parentId")]
        public string? ParentId { get; set; }

        [JsonPropertyName("slotId")]
        public string? SlotId { get; set; }

        [JsonPropertyName("composedKey")]
        public string? ComposedKey { get; set; }
    }

    private sealed class GoldenLooseDistDto
    {
        [JsonPropertyName("key")]
        public string Key { get; set; } = string.Empty;

        [JsonPropertyName("relProb")]
        public double RelProb { get; set; }
    }
}
