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
    private readonly IConfigProvider _configProvider;
    private readonly TemplateTable _templateTable;
    private readonly ItemFilterService _itemFilterService;
    private readonly ISptLogger<KeyCatalog> _logger;

    private IReadOnlyList<KeyDescriptor> _keys = [];
    private FrozenDictionary<MongoId, KeyDescriptor> _byId = FrozenDictionary<MongoId, KeyDescriptor>.Empty;

    public bool IsHydrated { get; private set; }
    public IReadOnlyList<KeyDescriptor> Keys => _keys;
    public FrozenDictionary<MongoId, KeyDescriptor> ById => _byId;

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
        var curatedById = LoadCuratedEntries(_configProvider.ModDirectory, _logger);

        var handbookPrices = new Dictionary<MongoId, double>();
        if (_templateTable.Handbook?.Items != null)
        {
            foreach (var hb in _templateTable.Handbook.Items)
            {
                if (hb.Price.HasValue)
                {
                    handbookPrices[hb.Id] = hb.Price.Value;
                }
            }
        }

        var items = _templateTable.Items;
        var descriptors = new List<KeyDescriptor>(curatedById.Count + BalanceConstants.UncuratedModdedKeyCapacitySlack);

        foreach (var (id, tpl) in items)
        {
            if (IsAbstractKeyNode(id, tpl))
            {
                continue;
            }

            if (!TryResolveKeyKind(id, items, out KeyKind detectedKind))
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

            if (!handbookPrices.TryGetValue(id, out double hbPrice) || hbPrice <= BalanceConstants.MinTradableHandbookPriceRub)
            {
                continue;
            }

            int liveMaxUses = tpl.Properties?.MaximumNumberOfUsage ?? BalanceConstants.DefaultFallbackMaxUses;

            if (curatedById.TryGetValue(id, out var curated))
            {
                descriptors.Add(new KeyDescriptor(
                    Id: id,
                    Name: curated.Name,
                    Kind: curated.Kind,
                    Rarity: curated.Rarity,
                    MaxUses: liveMaxUses,
                    IsCurated: true,
                    IsMapEntryKey: curated.IsMapEntryKey,
                    ExemptFromDampening: curated.ExemptFromDampening,
                    HomeMaps: curated.HomeMaps,
                    QuestIds: curated.QuestIds,
                    CappedLooseSpawnMaps: curated.CappedLooseSpawnMaps));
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

        descriptors.Sort(static (a, b) => string.CompareOrdinal(a.Id.ToString(), b.Id.ToString()));
        _keys = descriptors;
        _byId = descriptors.ToFrozenDictionary(static k => k.Id);
        IsHydrated = true;
    }

    private static bool IsAbstractKeyNode(MongoId id, TemplateItem tpl)
    {
        if (string.Equals(tpl.Type, "Node", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return id == BalanceConstants.KeyRootBaseclassId
               || id == BalanceConstants.KeyMechanicalBaseclassId
               || id == BalanceConstants.KeycardBaseclassId;
    }

    private static bool TryResolveKeyKind(
        MongoId itemId,
        Dictionary<MongoId, TemplateItem> items,
        out KeyKind kind)
    {
        kind = KeyKind.Key;
        var visited = new HashSet<MongoId> { itemId };
        MongoId currentId = itemId;
        bool sawKeycard = false;

        for (int depth = 0; depth < BalanceConstants.MaxTemplateParentTraversalDepth; depth++)
        {
            if (!items.TryGetValue(currentId, out var currentTpl) || string.IsNullOrWhiteSpace(currentTpl.Parent))
            {
                return false;
            }

            MongoId parentId;
            try
            {
                parentId = new MongoId(currentTpl.Parent);
            }
            catch
            {
                return false;
            }

            if (parentId == BalanceConstants.KeycardBaseclassId)
            {
                sawKeycard = true;
            }

            if (parentId == BalanceConstants.KeyRootBaseclassId)
            {
                kind = sawKeycard ? KeyKind.Keycard : KeyKind.Key;
                return true;
            }

            if (!visited.Add(parentId))
            {
                return false;
            }

            currentId = parentId;
        }

        return false;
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

    private static Dictionary<MongoId, ParsedCatalogEntry> LoadCuratedEntries(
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
            string fallback = ConfigLoader.ReadEmbeddedText(BalanceConstants.EmbeddedDefaultCatalogResourceName);
            root = JsonSerializer.Deserialize<CatalogRootDto>(fallback, ConfigLoader.JsoncOptions);
        }

        if (root != null && root.SchemaVersion != BalanceConstants.CurrentCatalogSchemaVersion)
        {
            logger?.Warning(
                $"[DynamicKeyLoot] Unsupported schemaVersion {root.SchemaVersion} in data/key_catalog.jsonc (expected {BalanceConstants.CurrentCatalogSchemaVersion}); falling back to embedded catalog.");
            string fallback = ConfigLoader.ReadEmbeddedText(BalanceConstants.EmbeddedDefaultCatalogResourceName);
            root = JsonSerializer.Deserialize<CatalogRootDto>(fallback, ConfigLoader.JsoncOptions);
        }

        var result = new Dictionary<MongoId, ParsedCatalogEntry>();
        if (root?.Keys == null)
        {
            return result;
        }

        foreach (var entry in root.Keys)
        {
            if (string.IsNullOrWhiteSpace(entry.Id) || entry.Id.Trim().Length != BalanceConstants.MongoIdHexLength)
            {
                continue;
            }

            MongoId id;
            try
            {
                id = new MongoId(entry.Id.Trim());
            }
            catch
            {
                continue;
            }

            KeyKind kind = string.Equals(entry.Kind?.Trim(), "keycard", StringComparison.OrdinalIgnoreCase)
                ? KeyKind.Keycard
                : KeyKind.Key;

            KeyRarity rarity = entry.Rarity?.Trim().ToLowerInvariant() switch
            {
                "common" => KeyRarity.Common,
                "rare" => KeyRarity.Rare,
                "superrare" => KeyRarity.SuperRare,
                "apex" => KeyRarity.Apex,
                _ => KeyRarity.NotExist
            };

            var homeMaps = (entry.HomeMaps ?? [])
                .Where(static m => !string.IsNullOrWhiteSpace(m))
                .Select(static m => m.Trim())
                .ToFrozenSet(StringComparer.OrdinalIgnoreCase);

            var questIds = new HashSet<MongoId>();
            foreach (string qStr in entry.QuestIds ?? [])
            {
                if (!string.IsNullOrWhiteSpace(qStr) && qStr.Trim().Length == BalanceConstants.MongoIdHexLength)
                {
                    try
                    {
                        questIds.Add(new MongoId(qStr.Trim()));
                    }
                    catch
                    {
                        // Ignore malformed quest ID
                    }
                }
            }

            var cappedMaps = (entry.CappedLooseSpawnMaps ?? [])
                .Where(static m => !string.IsNullOrWhiteSpace(m))
                .Select(static m => m.Trim().ToLowerInvariant())
                .ToFrozenSet(StringComparer.OrdinalIgnoreCase);

            result[id] = new ParsedCatalogEntry(
                Name: string.IsNullOrWhiteSpace(entry.Name) ? id.ToString() : entry.Name.Trim(),
                Kind: kind,
                Rarity: rarity,
                IsMapEntryKey: entry.IsMapEntryKey,
                ExemptFromDampening: entry.ExemptFromDampening,
                HomeMaps: homeMaps,
                QuestIds: questIds.ToFrozenSet(),
                CappedLooseSpawnMaps: cappedMaps);
        }

        return result;
    }

    private sealed record ParsedCatalogEntry(
        string Name,
        KeyKind Kind,
        KeyRarity Rarity,
        bool IsMapEntryKey,
        bool ExemptFromDampening,
        FrozenSet<string> HomeMaps,
        FrozenSet<MongoId> QuestIds,
        FrozenSet<string> CappedLooseSpawnMaps);

    private sealed class CatalogRootDto
    {
        [JsonPropertyName("schemaVersion")]
        public int SchemaVersion { get; set; }

        [JsonPropertyName("keys")]
        public List<CatalogEntryDto>? Keys { get; set; }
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
    }
}
