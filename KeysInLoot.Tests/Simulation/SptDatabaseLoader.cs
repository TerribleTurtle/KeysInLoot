using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using KeysInLoot.Core;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.Quests;
using SPTarkov.Server.Core.Models.Spt.Config;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Utils;
using SPTarkov.Server.Core.Utils.Json;

namespace KeysInLoot.Tests.Simulation;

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
    int? MaxUses = null,
    bool IsUnRemovable = false,
    bool IsSpecialSlotOnly = false);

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
    IReadOnlyList<RawLooseSpawnpoint> LooseSpawnpoints,
    bool? SaveItems = null);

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
    public IReadOnlySet<MongoId> RewardItemBlacklist { get; init; } = new HashSet<MongoId>();
    public IReadOnlySet<MongoId> WithheldQuests { get; init; } = new HashSet<MongoId>();
    public IReadOnlySet<MongoId> RetiredQuests { get; init; } = new HashSet<MongoId>();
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
        typeof(TemplateTable).GetProperty("Quests")!.SetValue(templateTable, new Dictionary<MongoId, Quest>());
        typeof(TemplateTable).GetProperty("MainQuestNotes")!.SetValue(templateTable, new List<MainQuestNotes>());

        var locationTable = (LocationTable)RuntimeHelpers.GetUninitializedObject(typeof(LocationTable));
        PopulateLocationTable(locationTable, Locations, cacheLooseLoot);

        var itemConfig = (ItemConfig)RuntimeHelpers.GetUninitializedObject(typeof(ItemConfig));
        typeof(ItemConfig).GetProperty("Blacklist")!.SetValue(itemConfig, new HashSet<MongoId>(Blacklist));
        typeof(ItemConfig).GetProperty("LootableItemBlacklist")!.SetValue(itemConfig, new HashSet<MongoId>(LootableItemBlacklist));
        typeof(ItemConfig).GetProperty("RewardItemBlacklist")!.SetValue(itemConfig, new HashSet<MongoId>(RewardItemBlacklist));
        typeof(ItemConfig).GetProperty("RewardItemTypeBlacklist")!.SetValue(itemConfig, new HashSet<MongoId>());
        typeof(ItemConfig).GetProperty("BossItems")!.SetValue(itemConfig, new HashSet<MongoId>());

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

        var questConfig = (QuestConfig)RuntimeHelpers.GetUninitializedObject(typeof(QuestConfig));
        typeof(QuestConfig).GetProperty(nameof(QuestConfig.WithheldQuests))!.SetValue(questConfig, new HashSet<MongoId>(WithheldQuests));
        typeof(QuestConfig).GetProperty(nameof(QuestConfig.RetiredQuests))!.SetValue(questConfig, new HashSet<MongoId>(RetiredQuests));

        return new InMemorySptEnvironment(
            SourceLabel,
            templateTable,
            locationTable,
            tradersTable,
            itemConfig,
            traderConfig,
            locationConfig,
            ragfairConfig,
            ItemDimensions,
            questConfig);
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
        typeof(TemplateItemProperties).GetProperty(nameof(TemplateItemProperties.IsUnRemovable))!.SetValue(props, meta.IsUnRemovable);
        typeof(TemplateItemProperties).GetProperty(nameof(TemplateItemProperties.IsSpecialSlotOnly))!.SetValue(props, meta.IsSpecialSlotOnly);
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
                Template = SptDatabaseLoader.CreateSpawnpointTemplate(
                    rawSp.TemplateId,
                    items,
                    isContainer: false,
                    isAlwaysSpawn: rawSp.IsAlwaysSpawn),
                ItemDistribution = dist
            });
        }

        return new LooseLoot
        {
            SpawnpointCount = new SpawnpointCount { Mean = 0.0, Std = 0.0 },
            SpawnpointsForced = [],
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
            ["factory_event"] = nameof(LocationTable.FactoryEvent),
            ["hideout"] = nameof(LocationTable.Hideout),
            ["icebreaker"] = nameof(LocationTable.Icebreaker),
            ["interchange"] = nameof(LocationTable.Interchange),
            ["laboratory"] = nameof(LocationTable.Laboratory),
            ["laboratory_dark"] = nameof(LocationTable.LaboratoryDark),
            ["laboratory_event"] = nameof(LocationTable.LaboratoryEvent),
            ["lighthouse"] = nameof(LocationTable.Lighthouse),
            ["lighthouse2"] = nameof(LocationTable.Lighthouse2),
            ["privatearea"] = nameof(LocationTable.PrivateArea),
            ["rezervbase"] = nameof(LocationTable.RezervBase),
            ["shoreline"] = nameof(LocationTable.Shoreline),
            ["suburbs"] = nameof(LocationTable.Suburbs),
            ["tarkovstreets"] = nameof(LocationTable.TarkovStreets),
            ["labyrinth"] = nameof(LocationTable.Labyrinth),
            ["terminal"] = nameof(LocationTable.Terminal),
            ["terminal_ui"] = nameof(LocationTable.TerminalUi),
            ["town"] = nameof(LocationTable.Town),
            ["woods"] = nameof(LocationTable.Woods),
            ["sandbox"] = nameof(LocationTable.Sandbox),
            ["sandbox_high"] = nameof(LocationTable.SandboxHigh),
            ["sandbox_start"] = nameof(LocationTable.SandboxStart),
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
            if (rawLoc.SaveItems.HasValue)
            {
                locBase.ProfileProgressOptions = new ProfileProgressOptions
                {
                    SaveItems = rawLoc.SaveItems.Value
                };
            }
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
    IReadOnlyDictionary<MongoId, (int Width, int Height)> ItemDimensions,
    QuestConfig QuestConfig);

public static class SptDatabaseLoader
{
    private static SptDatabaseSnapshot? _cachedSyntheticSnapshot;
    private static readonly Dictionary<string, SptDatabaseSnapshot> _cachedLiveSnapshots = new(StringComparer.OrdinalIgnoreCase);
    private static readonly object _sync = new();

    /// <summary>
    /// Builds a self-contained synthetic <see cref="SptDatabaseSnapshot"/> in memory for CI unit and
    /// simulation tests using only synthetic barter/container/spawnpoint data plus the mod's own embedded
    /// <c>default_key_catalog.jsonc</c> key IDs (zero redistributed SPT/EFT database files).
    /// </summary>
    public static SptDatabaseSnapshot LoadSyntheticFixture()
    {
        lock (_sync)
        {
            if (_cachedSyntheticSnapshot != null)
            {
                return _cachedSyntheticSnapshot;
            }

            var rootId = new MongoId("54009119af1c881c07000029");
            var unknownKeyId = new MongoId("593962ca86f774068014d9af");
            var dorm314KeyId = new MongoId("5780cf7f2459777de4559322");
            var dorm206KeyId = new MongoId("5780cfa52459777dfb276eb1");
            var labsAccessCardId = new MongoId("5c94bbff86f7747ee735c08f");
            var gpuTemplateId = new MongoId("57347ca924597744596b4e71");
            var staticWeaponTemplateId = new MongoId("5d52cc5ba4b9367408500062");
            var therapistTraderId = new MongoId("54cb57776803fa99248b456e");

            var relaxationKeyId = new MongoId("6582dbf0b8d7830efc45016f");
            var skybridgeKeyId = new MongoId("63a39e1d234195315d4020bd");
            var labsResidentialKeyId = new MongoId("6711039f9e648049e50b3307");

            var items = new List<ItemMetadata>(280);
            var dims = new Dictionary<MongoId, (int Width, int Height)>(280);

            void AddItem(ItemMetadata meta)
            {
                items.Add(meta);
                dims[meta.Id] = (Math.Max(1, meta.Width), Math.Max(1, meta.Height));
            }

            // 1. Baseclass Node hierarchy
            AddItem(new ItemMetadata(rootId, rootId, "Node", false, null, 1, 1, null, null, null, null, null));
            AddItem(new ItemMetadata(BalanceConstants.KeyRootBaseclassId, rootId, "Node", false, null, 1, 1, null, null, null, null, null));
            AddItem(new ItemMetadata(BalanceConstants.KeyMechanicalBaseclassId, BalanceConstants.KeyRootBaseclassId, "Node", false, null, 1, 1, null, null, null, null, null));
            AddItem(new ItemMetadata(BalanceConstants.KeycardBaseclassId, BalanceConstants.KeyRootBaseclassId, "Node", false, null, 1, 1, null, null, null, null, null));

            // 2. Currencies & test-referenced non-key templates
            AddItem(new ItemMetadata(BalanceConstants.RoubleTemplateId, rootId, "Item", false, "Common", 1, 1, 1.0, null, null, null, null));
            AddItem(new ItemMetadata(BalanceConstants.DollarTemplateId, rootId, "Item", false, "Common", 1, 1, 1.0, null, null, null, null));
            AddItem(new ItemMetadata(BalanceConstants.EuroTemplateId, rootId, "Item", false, "Common", 1, 1, 1.0, null, null, null, null));
            AddItem(new ItemMetadata(gpuTemplateId, rootId, "Item", false, "Superrare", 2, 1, 250_000.0, 450_000.0, null, null, null));
            AddItem(new ItemMetadata(staticWeaponTemplateId, rootId, "Item", false, "Common", 1, 1, 10_000.0, null, null, null, null));

            // 3. 24 synthetic 1x1 non-key barter items for container pools
            var syntheticBarterIds = new List<MongoId>(24);
            for (int i = 1; i <= 24; i++)
            {
                var barterId = new MongoId($"f000000000000000000000{i:x2}");
                syntheticBarterIds.Add(barterId);
                AddItem(new ItemMetadata(barterId, rootId, "Item", false, "Common", 1, 1, 5_000.0, 7_500.0, null, null, null));
            }

            // 4. Container templates (10 calibrated targets + cash-only SafeBank)
            AddItem(new ItemMetadata(BalanceConstants.StandardJacketTemplateId, rootId, "Item", false, "Common", 1, 1, null, null, 2, 2, 1));
            AddItem(new ItemMetadata(BalanceConstants.LabyrinthJacketTemplateId, rootId, "Item", false, "Common", 1, 1, null, null, 2, 2, 1));
            AddItem(new ItemMetadata(BalanceConstants.StandardDuffleBagTemplateId, rootId, "Item", false, "Common", 1, 1, null, null, 4, 3, 3));
            AddItem(new ItemMetadata(BalanceConstants.AdvancedDuffleBagTemplateId, rootId, "Item", false, "Common", 1, 1, null, null, 4, 3, 4));
            AddItem(new ItemMetadata(BalanceConstants.StandardDeadScavTemplateId, rootId, "Item", false, "Common", 1, 1, null, null, 5, 5, 8));
            AddItem(new ItemMetadata(BalanceConstants.LabyrinthDeadScavTemplateId, rootId, "Item", false, "Common", 1, 1, null, null, 5, 5, 8));
            AddItem(new ItemMetadata(BalanceConstants.FilingCabinetDrawerTemplateId, rootId, "Item", false, "Common", 1, 1, null, null, 2, 2, 1));
            AddItem(new ItemMetadata(BalanceConstants.StandardSafeTemplateId, rootId, "Item", false, "Common", 1, 1, null, null, 3, 3, 4));
            AddItem(new ItemMetadata(BalanceConstants.TerragroupSafeTemplateId, rootId, "Item", false, "Common", 1, 1, null, null, 3, 3, 4));
            AddItem(new ItemMetadata(BalanceConstants.GroundZeroLiftSafeTemplateId, rootId, "Item", false, "Common", 1, 1, null, null, 3, 3, 5));
            AddItem(new ItemMetadata(BalanceConstants.ExcludedCashOnlyTellerSafeBankId, rootId, "Item", false, "Common", 1, 1, null, null, 2, 2, 2));

            // 5. Hydrate 231 curated key templates from the mod's own embedded default_key_catalog.jsonc
            var shorelineDampenableKeys = new List<MongoId>();
            MongoId? sampleCommonKeyId = null;

            using (Stream catalogStream = typeof(BalanceConstants).Assembly
                       .GetManifestResourceStream(BalanceConstants.EmbeddedDefaultCatalogResourceName)
                   ?? throw new InvalidOperationException($"Embedded catalog resource '{BalanceConstants.EmbeddedDefaultCatalogResourceName}' was not found."))
            using (var doc = JsonDocument.Parse(catalogStream, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }))
            {
                foreach (JsonElement entry in doc.RootElement.GetProperty("keys").EnumerateArray())
                {
                    var keyId = new MongoId(entry.GetProperty("id").GetString()!);
                    string kind = entry.GetProperty("kind").GetString()!;
                    string rarity = entry.GetProperty("rarity").GetString()!;
                    bool isMapEntry = entry.GetProperty("isMapEntryKey").GetBoolean();
                    bool exempt = entry.GetProperty("exemptFromDampening").GetBoolean();

                    MongoId parentId = string.Equals(kind, "keycard", StringComparison.OrdinalIgnoreCase)
                        ? BalanceConstants.KeycardBaseclassId
                        : BalanceConstants.KeyMechanicalBaseclassId;

                    string rarityPvE = rarity switch
                    {
                        "common" => "Common",
                        "rare" => "Rare",
                        _ => "Superrare"
                    };

                    double hbPrice = keyId == labsAccessCardId
                        ? 63_000.0
                        : rarity switch
                        {
                            "common" => 15_000.0,
                            "rare" => 55_000.0,
                            "superRare" => 160_000.0,
                            _ => 650_000.0
                        };

                    double fleaPrice = keyId == labsAccessCardId ? 166_500.0 : hbPrice * 1.5;
                    int maxUses = isMapEntry ? 1 : (exempt ? 10 : 40);

                    AddItem(new ItemMetadata(
                        keyId,
                        parentId,
                        "Item",
                        false,
                        rarityPvE,
                        1,
                        1,
                        hbPrice,
                        fleaPrice,
                        null,
                        null,
                        null,
                        maxUses));

                    if (!sampleCommonKeyId.HasValue && string.Equals(rarity, "common", StringComparison.OrdinalIgnoreCase) && !exempt)
                    {
                        sampleCommonKeyId = keyId;
                    }

                    if (string.Equals(kind, "key", StringComparison.OrdinalIgnoreCase) && !exempt && shorelineDampenableKeys.Count < 8)
                    {
                        foreach (JsonElement mapEl in entry.GetProperty("homeMaps").EnumerateArray())
                        {
                            if (string.Equals(mapEl.GetString(), "Shoreline", StringComparison.OrdinalIgnoreCase))
                            {
                                shorelineDampenableKeys.Add(keyId);
                                break;
                            }
                        }
                    }
                }
            }

            MongoId fillerCommonKey = sampleCommonKeyId ?? dorm206KeyId;

            List<(MongoId Tpl, double RelativeProbability)> BuildBarterDistribution(double totalNonKeyWeight)
            {
                double each = totalNonKeyWeight / syntheticBarterIds.Count;
                var list = new List<(MongoId, double)>(syntheticBarterIds.Count + 2);
                foreach (MongoId id in syntheticBarterIds)
                {
                    list.Add((id, each));
                }

                return list;
            }

            RawContainerPool BuildJacketPool(bool isBigmap)
            {
                var dist = BuildBarterDistribution(95.0);
                dist.Add((fillerCommonKey, 5.0));
                List<(int Count, double RelativeProbability)> counts = isBigmap
                    ? [(1, 928.0), (2, 72.0)]
                    : [(1, 100.0)];
                return new RawContainerPool(counts, dist);
            }

            RawContainerPool BuildDufflePool()
            {
                var dist = BuildBarterDistribution(99.5);
                dist.Add((fillerCommonKey, 0.5));
                return new RawContainerPool([(2, 100.0)], dist);
            }

            RawContainerPool BuildDeadScavPool(bool isBigmap)
            {
                if (isBigmap)
                {
                    var dist = BuildBarterDistribution(94.806);
                    dist.Add((unknownKeyId, 5.194));
                    return new RawContainerPool([(4, 440.0), (5, 560.0)], dist);
                }

                var stdDist = BuildBarterDistribution(96.67);
                stdDist.Add((fillerCommonKey, 3.33));
                return new RawContainerPool([(4, 440.0), (5, 560.0)], stdDist);
            }

            RawContainerPool BuildDrawerPool() =>
                new([(1, 100.0)], BuildBarterDistribution(100.0));

            RawContainerPool BuildSafePool()
            {
                var dist = BuildBarterDistribution(80.0);
                dist.Add((BalanceConstants.RoubleTemplateId, 12.0));
                dist.Add((BalanceConstants.DollarTemplateId, 4.0));
                dist.Add((BalanceConstants.EuroTemplateId, 4.0));
                return new RawContainerPool([(3, 100.0)], dist);
            }

            RawContainerPool BuildSafeBankPool() =>
                new(
                    [(2, 100.0)],
                    [
                        (BalanceConstants.RoubleTemplateId, 60.0),
                        (BalanceConstants.DollarTemplateId, 20.0),
                        (BalanceConstants.EuroTemplateId, 20.0)
                    ]);

            // 6. All 15 playable maps + non-extractive sandbox_start & terminal with synthetic static pools & loose spawnpoints
            (string Folder, string BaseId)[] playableMaps =
            [
                ("bigmap", "bigmap"),
                ("factory4_day", "factory4_day"),
                ("factory4_night", "factory4_night"),
                ("icebreaker", "Icebreaker"),
                ("interchange", "Interchange"),
                ("laboratory", "laboratory"),
                ("laboratory_dark", "laboratory_dark"),
                ("labyrinth", "Labyrinth"),
                ("lighthouse", "Lighthouse"),
                ("rezervbase", "RezervBase"),
                ("sandbox", "Sandbox"),
                ("sandbox_high", "Sandbox_high"),
                ("shoreline", "Shoreline"),
                ("tarkovstreets", "TarkovStreets"),
                ("woods", "Woods")
            ];

            var locations = new Dictionary<string, RawLocationSnapshot>(StringComparer.OrdinalIgnoreCase);
            foreach (var (folder, baseId) in playableMaps)
            {
                bool isBigmap = string.Equals(folder, "bigmap", StringComparison.OrdinalIgnoreCase);
                bool isLabyrinth = string.Equals(folder, "labyrinth", StringComparison.OrdinalIgnoreCase);
                bool isStreets = string.Equals(folder, "tarkovstreets", StringComparison.OrdinalIgnoreCase);
                bool isShoreline = string.Equals(folder, "shoreline", StringComparison.OrdinalIgnoreCase);
                bool isGroundZero = string.Equals(folder, "sandbox", StringComparison.OrdinalIgnoreCase)
                                    || string.Equals(folder, "sandbox_high", StringComparison.OrdinalIgnoreCase);

                var containers = new Dictionary<MongoId, RawContainerPool>
                {
                    [isLabyrinth ? BalanceConstants.LabyrinthJacketTemplateId : BalanceConstants.StandardJacketTemplateId] = BuildJacketPool(isBigmap),
                    [BalanceConstants.StandardDuffleBagTemplateId] = BuildDufflePool(),
                    [BalanceConstants.AdvancedDuffleBagTemplateId] = BuildDufflePool(),
                    [isLabyrinth ? BalanceConstants.LabyrinthDeadScavTemplateId : BalanceConstants.StandardDeadScavTemplateId] = BuildDeadScavPool(isBigmap),
                    [BalanceConstants.FilingCabinetDrawerTemplateId] = BuildDrawerPool(),
                    [BalanceConstants.StandardSafeTemplateId] = BuildSafePool(),
                    [BalanceConstants.TerragroupSafeTemplateId] = BuildSafePool()
                };

                if (isGroundZero)
                {
                    containers[BalanceConstants.GroundZeroLiftSafeTemplateId] = BuildSafePool();
                }

                if (isStreets)
                {
                    containers[BalanceConstants.ExcludedCashOnlyTellerSafeBankId] = BuildSafeBankPool();
                }

                var looseSpawnpoints = new List<RawLooseSpawnpoint>();
                if (isBigmap)
                {
                    looseSpawnpoints.Add(new RawLooseSpawnpoint(
                        "synth_bigmap_mixed_01",
                        0.08,
                        "synth_mixed_template_01",
                        false,
                        [
                            new RawLooseItemEntry("f20000000000000000000001", dorm314KeyId, null, null, "ck_key"),
                            new RawLooseItemEntry("f20000000000000000000002", gpuTemplateId, null, null, "ck_gpu")
                        ],
                        [
                            ("ck_key", 1.0),
                            ("ck_gpu", 9.0)
                        ]));

                    looseSpawnpoints.Add(new RawLooseSpawnpoint(
                        "synth_bigmap_key_01",
                        0.002,
                        "synth_pure_key_template_01",
                        false,
                        [
                            new RawLooseItemEntry("f20000000000000000000003", dorm206KeyId, null, null, "ck_pure_key")
                        ],
                        [
                            ("ck_pure_key", 1.0)
                        ]));
                }
                else if (isShoreline)
                {
                    for (int idx = 0; idx < shorelineDampenableKeys.Count; idx++)
                    {
                        MongoId sKey = shorelineDampenableKeys[idx];
                        string num = (idx + 1).ToString("D2", CultureInfo.InvariantCulture);
                        string itemHex = $"f300000000000000000000{idx + 1:x2}";
                        string ck = $"ck_shoreline_{num}";
                        looseSpawnpoints.Add(new RawLooseSpawnpoint(
                            $"synth_shoreline_key_{num}",
                            0.003 + (idx * 0.001),
                            $"synth_shoreline_tpl_{num}",
                            false,
                            [
                                new RawLooseItemEntry(itemHex, sKey, null, null, ck)
                            ],
                            [
                                (ck, 1.0)
                            ]));
                    }
                }

                locations[folder] = new RawLocationSnapshot(folder, baseId, true, containers, looseSpawnpoints);
            }

            // Non-extractive SPT 5.0 locations (tutorial sandbox_start + SaveItems=false terminal)
            var nonExtractiveContainers = new Dictionary<MongoId, RawContainerPool>
            {
                [BalanceConstants.StandardJacketTemplateId] = BuildJacketPool(isBigmap: false),
                [BalanceConstants.StandardSafeTemplateId] = BuildSafePool()
            };
            var nonExtractiveLoose = new List<RawLooseSpawnpoint>
            {
                new(
                    "synth_nonextractive_key_01",
                    0.005,
                    "synth_nonextractive_pure_key_01",
                    false,
                    [new RawLooseItemEntry("f40000000000000000000001", dorm206KeyId, null, null, "ck_ne_key")],
                    [("ck_ne_key", 1.0)])
            };
            locations["sandbox_start"] = new RawLocationSnapshot(
                "sandbox_start",
                "Sandbox_start",
                HasStaticLoot: true,
                nonExtractiveContainers,
                nonExtractiveLoose,
                SaveItems: null);
            locations["terminal"] = new RawLocationSnapshot(
                "terminal",
                "Terminal",
                HasStaticLoot: true,
                nonExtractiveContainers,
                nonExtractiveLoose,
                SaveItems: false);

            // 7. Single-copy world-spawn limits (Relaxation, Skybridge, Labs residential)
            var lootLimits = new Dictionary<string, IReadOnlyDictionary<MongoId, int>>(StringComparer.OrdinalIgnoreCase)
            {
                ["tarkovstreets"] = new Dictionary<MongoId, int>
                {
                    [relaxationKeyId] = 1,
                    [skybridgeKeyId] = 1
                },
                ["laboratory"] = new Dictionary<MongoId, int>
                {
                    [labsResidentialKeyId] = 1
                }
            };

            // 8. Synthetic Therapist assort with Labs Access Card (166,500 RUB)
            var assortItemId = new MongoId("f10000000000000000000001");
            var traders = new Dictionary<MongoId, RawTraderAssortSnapshot>
            {
                [therapistTraderId] = new RawTraderAssortSnapshot(
                    [(assortItemId, labsAccessCardId, "hideout", "hideout")],
                    new Dictionary<MongoId, IReadOnlyList<IReadOnlyList<(MongoId Template, double Count)>>>
                    {
                        [assortItemId] = [[(BalanceConstants.RoubleTemplateId, 166_500.0)]]
                    },
                    new Dictionary<MongoId, int>
                    {
                        [assortItemId] = 4
                    })
            };

            _cachedSyntheticSnapshot = new SptDatabaseSnapshot
            {
                SourceLabel = "SyntheticFixture",
                Items = items,
                Blacklist = new HashSet<MongoId>(),
                LootableItemBlacklist = new HashSet<MongoId>(),
                FenceBlacklist = new HashSet<MongoId>(),
                LootMaxSpawnLimits = lootLimits,
                Traders = traders,
                Locations = locations,
                ItemDimensions = dims
            };

            return _cachedSyntheticSnapshot;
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
                    tpl.Properties?.MaximumNumberOfUsage,
                    tpl.Properties?.IsUnRemovable == true,
                    tpl.Properties?.IsSpecialSlotOnly == true));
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
                bool? saveItems = null;
                if (File.Exists(basePath))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllBytes(basePath));
                    if (doc.RootElement.TryGetProperty("Id", out var idEl))
                    {
                        baseId = idEl.GetString();
                    }

                    if (doc.RootElement.TryGetProperty("ProfileProgressOptions", out var ppoEl)
                        && ppoEl.ValueKind == JsonValueKind.Object
                        && ppoEl.TryGetProperty("saveItems", out var saveItemsEl)
                        && saveItemsEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
                    {
                        saveItems = saveItemsEl.GetBoolean();
                    }
                }

                if (!File.Exists(staticLootPath))
                {
                    locations[folderName] = new RawLocationSnapshot(
                        folderName, baseId, false, new Dictionary<MongoId, RawContainerPool>(), [], saveItems);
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

                locations[folderName] = new RawLocationSnapshot(folderName, baseId, true, containers, looseList, saveItems);
            }

            string questConfigPath = System.IO.Path.Combine(fullRoot, "configs", "quest.json");
            HashSet<MongoId> withheldQuests = [];
            HashSet<MongoId> retiredQuests = [];
            if (File.Exists(questConfigPath))
            {
                var rawQuestConfig = jsonUtil.DeserializeFromFile<QuestConfig>(questConfigPath);
                if (rawQuestConfig?.WithheldQuests != null)
                {
                    withheldQuests = [.. rawQuestConfig.WithheldQuests];
                }

                if (rawQuestConfig?.RetiredQuests != null)
                {
                    retiredQuests = [.. rawQuestConfig.RetiredQuests];
                }
            }

            var snapshot = new SptDatabaseSnapshot
            {
                SourceLabel = $"LiveSPT ({fullRoot})",
                Items = items,
                Blacklist = (rawItemConfig.Blacklist ?? []).ToHashSet(),
                LootableItemBlacklist = (rawItemConfig.LootableItemBlacklist ?? []).ToHashSet(),
                RewardItemBlacklist = (rawItemConfig.RewardItemBlacklist ?? []).ToHashSet(),
                WithheldQuests = withheldQuests,
                RetiredQuests = retiredQuests,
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

    public static SpawnpointTemplate CreateSpawnpointTemplate(
        string id,
        IEnumerable<SptLootItem> items,
        bool isContainer = false,
        bool isAlwaysSpawn = false,
        bool isGroupPosition = false) =>
        new()
        {
            Id = id,
            IsContainer = isContainer,
            UseGravity = false,
            RandomRotation = false,
            Position = default,
            Rotation = default,
            IsAlwaysSpawn = isAlwaysSpawn,
            IsGroupPosition = isGroupPosition,
            GroupPositions = [],
            Items = items
        };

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
}
