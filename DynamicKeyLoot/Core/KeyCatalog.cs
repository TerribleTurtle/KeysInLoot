using System.Collections.Frozen;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Services.Items;

namespace DynamicKeyLoot.Core;

public sealed record KeyDescriptor(
    MongoId Id,
    string Name,
    KeyKind Kind,
    KeyRarity Rarity,
    int MaxUses,
    bool IsCurated,
    bool IsMapEntryKey,
    bool ExemptFromDampening,
    FrozenSet<string> HomeMaps,
    FrozenSet<MongoId> QuestIds,
    FrozenSet<string> CappedLooseSpawnMaps);

public interface IKeyCatalog
{
    bool IsHydrated { get; }
    IReadOnlyList<KeyDescriptor> Keys { get; }
    FrozenDictionary<MongoId, KeyDescriptor> ById { get; }
    void Hydrate();
}

/// <summary>
/// Hydrates the immutable 4-tier catalog of tradable EFT &amp; modded keys/keycards at load priority <c>499,900</c>
/// (before <c>EconomyFeature</c> and <c>HandbookCallbacks</c>), reading live <c>MaximumNumberOfUsage ?? 1</c>
/// so companion durability mods (such as SVM) are respected automatically.
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class KeyCatalog : IKeyCatalog
{
    private sealed record CatalogSnapshot(
        IReadOnlyList<KeyDescriptor> Keys,
        FrozenDictionary<MongoId, KeyDescriptor> ById);

    private static readonly CatalogSnapshot EmptySnapshot = new([], FrozenDictionary<MongoId, KeyDescriptor>.Empty);

    private readonly IConfigProvider _configProvider;
    private readonly TemplateTable _templateTable;
    private readonly ItemFilterService _itemFilterService;
    private readonly ISptLogger<KeyCatalog> _logger;

    private CatalogSnapshot _snapshot = EmptySnapshot;
    private Dictionary<MongoId, KeyDescriptor>? _curatedById;
    private Dictionary<MongoId, double>? _initialHandbookPrices;
    private volatile bool _isHydrated;

    public bool IsHydrated => _isHydrated;
    public IReadOnlyList<KeyDescriptor> Keys => Volatile.Read(ref _snapshot).Keys;
    public FrozenDictionary<MongoId, KeyDescriptor> ById => Volatile.Read(ref _snapshot).ById;

    public KeyCatalog(
        IConfigProvider configProvider,
        TemplateTable templateTable,
        ItemFilterService itemFilterService,
        ISptLogger<KeyCatalog> logger)
    {
        _configProvider = configProvider;
        _templateTable = templateTable;
        _itemFilterService = itemFilterService;
        _logger = logger;
    }

    public void Hydrate()
    {
        Dictionary<MongoId, KeyDescriptor> curatedById = _curatedById ??= LoadCuratedEntries(_configProvider.ModDirectory, _logger);

        var liveHandbookPrices = new Dictionary<MongoId, double>();
        if (_templateTable.Handbook?.Items != null)
        {
            foreach (var hb in _templateTable.Handbook.Items)
            {
                if (hb.Price.HasValue)
                {
                    liveHandbookPrices[hb.Id] = hb.Price.Value;
                }
            }
        }

        // Preserve pre-Economy Handbook prices when traderPriceMultiplier != 1.0 so re-hydrating at PostLoad
        // (1,000,000) never evicts keys scaled to <= 1 RUB (e.g. traderPriceMultiplier == 0.0) or demotes Apex keys.
        bool traderPriceMutated = Math.Abs(_configProvider.Settings.TraderPriceMultiplier - BalanceConstants.NeutralMultiplier)
                                  > BalanceConstants.PriceMultiplierNoOpTolerance;
        Dictionary<MongoId, double>? preEconomyHandbookPrices = _initialHandbookPrices;
        bool recordInitialPrices = preEconomyHandbookPrices == null;
        if (recordInitialPrices)
        {
            preEconomyHandbookPrices = new Dictionary<MongoId, double>();
        }

        var items = _templateTable.Items;
        var descriptors = new List<KeyDescriptor>(curatedById.Count + BalanceConstants.UncuratedModdedKeyCapacitySlack);

        foreach (var (id, tpl) in items)
        {
            if (TemplateTraversal.IsAbstractKeyNode(id, tpl))
            {
                continue;
            }

            if (!TemplateTraversal.TryResolveKeyKind(id, items, out KeyKind detectedKind))
            {
                continue;
            }

            if (tpl.Properties?.QuestItem == true)
            {
                continue;
            }

            if (_itemFilterService.IsItemBlacklisted(id) || _itemFilterService.IsLootableItemBlacklisted(id))
            {
                continue;
            }

            bool hasPrice = traderPriceMutated && !recordInitialPrices && preEconomyHandbookPrices!.TryGetValue(id, out double hbPrice)
                ? true
                : liveHandbookPrices.TryGetValue(id, out hbPrice);

            if (!hasPrice || hbPrice <= BalanceConstants.MinTradableHandbookPriceRub)
            {
                continue;
            }

            if (recordInitialPrices)
            {
                preEconomyHandbookPrices![id] = hbPrice;
            }

            int liveMaxUses = tpl.Properties?.MaximumNumberOfUsage ?? BalanceConstants.DefaultFallbackMaxUses;

            if (curatedById.TryGetValue(id, out var curated))
            {
                descriptors.Add(curated with { MaxUses = liveMaxUses });
            }
            else
            {
                KeyRarity fallbackRarity = hbPrice >= BalanceConstants.UncuratedModdedApexHandbookThresholdRub
                    ? KeyRarity.Apex
                    : ParseVanillaRarityPvE(tpl.Properties?.RarityPvE?.ToString());

                descriptors.Add(new KeyDescriptor(
                    Id: id,
                    Name: string.IsNullOrWhiteSpace(tpl.Name) ? id.ToString() : tpl.Name,
                    Kind: detectedKind,
                    Rarity: fallbackRarity,
                    MaxUses: liveMaxUses,
                    IsCurated: false,
                    IsMapEntryKey: false,
                    ExemptFromDampening: false,
                    HomeMaps: FrozenSet<string>.Empty,
                    QuestIds: FrozenSet<MongoId>.Empty,
                    CappedLooseSpawnMaps: FrozenSet<string>.Empty));
            }
        }

        if (recordInitialPrices)
        {
            _initialHandbookPrices = preEconomyHandbookPrices;
        }

        descriptors.Sort(static (a, b) => string.CompareOrdinal(a.Id.ToString(), b.Id.ToString()));
        var nextSnapshot = new CatalogSnapshot(descriptors, descriptors.ToFrozenDictionary(static k => k.Id));
        Volatile.Write(ref _snapshot, nextSnapshot);
        _isHydrated = true;
    }

    private static KeyRarity ParseVanillaRarityPvE(string? rawRarity) =>
        rawRarity?.Trim().ToLowerInvariant() switch
        {
            "common" => KeyRarity.Common,
            "rare" => KeyRarity.Rare,
            "superrare" => KeyRarity.SuperRare,
            "apex" => KeyRarity.Apex,
            _ => KeyRarity.NotExist
        };

    private static Dictionary<MongoId, KeyDescriptor> LoadCuratedEntries(
        string modDirectory,
        ISptLogger<KeyCatalog>? logger)
    {
        string diskPath = System.IO.Path.Combine(modDirectory, "data", "key_catalog.jsonc");
        string rawJsonc;

        if (File.Exists(diskPath))
        {
            try
            {
                rawJsonc = File.ReadAllText(diskPath, Encoding.UTF8);
            }
            catch (Exception ex)
            {
                logger?.Warning($"[DynamicKeyLoot] Could not read '{diskPath}' ({ex.Message}); falling back to embedded catalog.");
                rawJsonc = ConfigLoader.ReadEmbeddedText(BalanceConstants.EmbeddedDefaultCatalogResourceName);
            }
        }
        else
        {
            rawJsonc = ConfigLoader.ReadEmbeddedText(BalanceConstants.EmbeddedDefaultCatalogResourceName);
        }

        CatalogRootDto? root;
        try
        {
            root = JsonSerializer.Deserialize<CatalogRootDto>(rawJsonc, ConfigLoader.JsoncOptions);
        }
        catch (Exception ex)
        {
            logger?.Warning($"[DynamicKeyLoot] Malformed data/key_catalog.jsonc ({ex.Message}); falling back to embedded catalog.");
            root = LoadEmbeddedCatalog();
        }

        if (root == null || root.SchemaVersion != BalanceConstants.CurrentCatalogSchemaVersion)
        {
            string versionDesc = root == null ? "null" : root.SchemaVersion.ToString();
            logger?.Warning(
                $"[DynamicKeyLoot] Unsupported schemaVersion {versionDesc} in data/key_catalog.jsonc (expected {BalanceConstants.CurrentCatalogSchemaVersion}); falling back to embedded catalog.");
            root = LoadEmbeddedCatalog();
        }

        var result = new Dictionary<MongoId, KeyDescriptor>();
        if (root == null)
        {
            return result;
        }

        LogUnknownCatalogKeys(root.ExtensionData, "data/key_catalog.jsonc root", logger);
        if (root.Keys == null)
        {
            return result;
        }

        foreach (var entry in root.Keys)
        {
            if (entry == null || !TemplateTraversal.TryParseMongoId(entry.Id, out MongoId id))
            {
                if (entry != null)
                {
                    logger?.Warning($"[DynamicKeyLoot] Ignoring catalog entry with malformed id '{entry.Id}' in data/key_catalog.jsonc.");
                }
                continue;
            }

            LogUnknownCatalogKeys(entry.ExtensionData, $"data/key_catalog.jsonc entry '{id}'", logger);

            KeyKind kind = ParseCatalogKind(entry.Kind, id, logger);
            KeyRarity rarity = ParseCatalogRarity(entry.Rarity, id, logger);

            var homeMaps = (entry.HomeMaps ?? [])
                .Where(static m => !string.IsNullOrWhiteSpace(m))
                .Select(static m => m.Trim())
                .ToFrozenSet(StringComparer.OrdinalIgnoreCase);

            var questIds = new HashSet<MongoId>();
            foreach (string qStr in entry.QuestIds ?? [])
            {
                if (TemplateTraversal.TryParseMongoId(qStr, out MongoId questId))
                {
                    questIds.Add(questId);
                }
            }

            var cappedMaps = (entry.CappedLooseSpawnMaps ?? [])
                .Where(static m => !string.IsNullOrWhiteSpace(m))
                .Select(static m => m.Trim().ToLowerInvariant())
                .ToFrozenSet(StringComparer.OrdinalIgnoreCase);

            result[id] = new KeyDescriptor(
                Id: id,
                Name: string.IsNullOrWhiteSpace(entry.Name) ? id.ToString() : entry.Name.Trim(),
                Kind: kind,
                Rarity: rarity,
                MaxUses: BalanceConstants.DefaultFallbackMaxUses,
                IsCurated: true,
                IsMapEntryKey: entry.IsMapEntryKey,
                ExemptFromDampening: entry.ExemptFromDampening,
                HomeMaps: homeMaps,
                QuestIds: questIds.ToFrozenSet(),
                CappedLooseSpawnMaps: cappedMaps);
        }

        return result;
    }

    private static CatalogRootDto? LoadEmbeddedCatalog() =>
        JsonSerializer.Deserialize<CatalogRootDto>(
            ConfigLoader.ReadEmbeddedText(BalanceConstants.EmbeddedDefaultCatalogResourceName),
            ConfigLoader.JsoncOptions);

    private static KeyKind ParseCatalogKind(string? rawKind, MongoId entryId, ISptLogger<KeyCatalog>? logger)
    {
        string trimmed = rawKind?.Trim() ?? string.Empty;
        if (string.Equals(trimmed, "key", StringComparison.OrdinalIgnoreCase))
        {
            return KeyKind.Key;
        }

        if (string.Equals(trimmed, "keycard", StringComparison.OrdinalIgnoreCase))
        {
            return KeyKind.Keycard;
        }

        logger?.Warning($"[DynamicKeyLoot] Unrecognized kind '{rawKind}' for catalog entry '{entryId}' in data/key_catalog.jsonc; defaulting to 'key'.");
        return KeyKind.Key;
    }

    private static KeyRarity ParseCatalogRarity(string? rawRarity, MongoId entryId, ISptLogger<KeyCatalog>? logger)
    {
        switch (rawRarity?.Trim().ToLowerInvariant())
        {
            case "common":
                return KeyRarity.Common;
            case "rare":
                return KeyRarity.Rare;
            case "superrare":
                return KeyRarity.SuperRare;
            case "apex":
                return KeyRarity.Apex;
            default:
                logger?.Warning($"[DynamicKeyLoot] Unrecognized rarity '{rawRarity}' for catalog entry '{entryId}' in data/key_catalog.jsonc; defaulting to 'NotExist'.");
                return KeyRarity.NotExist;
        }
    }

    private static void LogUnknownCatalogKeys(
        Dictionary<string, JsonElement>? extensionData,
        string scopeLabel,
        ISptLogger<KeyCatalog>? logger)
    {
        if (extensionData is not { Count: > 0 } || logger == null)
        {
            return;
        }

        string keysJoined = string.Join(", ", extensionData.Keys.OrderBy(k => k, StringComparer.Ordinal));
        logger.Warning($"[DynamicKeyLoot] Unrecognized field(s) in {scopeLabel}: [{keysJoined}]. Check spelling against schemas/key_catalog.schema.json.");
    }

    private sealed class CatalogRootDto
    {
        [JsonPropertyName("$schema")]
        public string? Schema { get; set; }

        [JsonPropertyName("schemaVersion")]
        public int SchemaVersion { get; set; }

        [JsonPropertyName("keys")]
        public List<CatalogEntryDto>? Keys { get; set; }

        [JsonExtensionData]
        public Dictionary<string, JsonElement>? ExtensionData { get; set; }
    }

    private sealed class CatalogEntryDto
    {
        [JsonPropertyName("id")]
        public string Id { get; set; } = string.Empty;

        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("kind")]
        public string? Kind { get; set; }

        [JsonPropertyName("rarity")]
        public string? Rarity { get; set; }

        [JsonPropertyName("isMapEntryKey")]
        public bool IsMapEntryKey { get; set; }

        [JsonPropertyName("exemptFromDampening")]
        public bool ExemptFromDampening { get; set; }

        [JsonPropertyName("homeMaps")]
        public List<string>? HomeMaps { get; set; }

        [JsonPropertyName("questIds")]
        public List<string>? QuestIds { get; set; }

        [JsonPropertyName("cappedLooseSpawnMaps")]
        public List<string>? CappedLooseSpawnMaps { get; set; }

        [JsonExtensionData]
        public Dictionary<string, JsonElement>? ExtensionData { get; set; }
    }
}
