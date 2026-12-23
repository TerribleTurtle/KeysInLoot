using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using KeysInLoot.Core;
using KeysInLoot.Diagnostics;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Models.Common;

namespace KeysInLoot.Web;

public sealed record SaveConfigResult(
    ResolvedSettings Settings,
    bool RestartRequired,
    IReadOnlyList<string> RestartReasons,
    bool UserOverrideFileExists);

/// <summary>
/// Manages comment-preserving persistence to <c>config.user.jsonc</c>, atomic runtime settings swaps
/// on <see cref="IConfigProvider"/>, and startup-vs-live restart detection for the Server Information Center.
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class KeysInLootConfigService
{
    private const string UserConfigHeaderComment =
        "// KeysInLoot user overrides (managed via Server Information Center; config.jsonc comments remain untouched).";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        PropertyNameCaseInsensitive = false
    };

    private static readonly string[] ManagedScalarAndNullableFields =
    [
        "enabled",
        "preset",
        "spawnWeightMultiplier",
        "maxCombinedKeyMultiplier",
        "banKeysFromFlea",
        "banKeysFromFence",
        "protectCappedWorldKeySpawns",
        "debugLogs",
        "enableWishlistKeyBoost",
        "wishlistKeyBoostMultiplier",
        "enableBadLuckProtection",
        "badLuckGraceRaids",
        "badLuckStepPerRaid",
        "badLuckMaxMultiplier",
        "badLuckIncludeScavRaids",
        "badLuckIncludeMarkedAndKeycards",
        "enableLevelScaling",
        "enableHomeMapBoost",
        "homeMapBoostMultiplier",
        "enableOwnedKeyDampening",
        "ownedKeyMultiplier",
        "exemptKeycardsAndLimitedKeys",
        "enableQuestKeyBoost",
        "questKeyBoostMultiplier",
        "enableLooseKeyBoost",
        "looseKeyMultiplier",
        "maxLooseKeyProbability"
    ];

    private static readonly string[] LegacySupersededRootKeys =
    [
        "badLuckIncludeJackpotKeys",
        "exemptJackpotKeysFromDampening"
    ];

    private readonly Lock _sync = new();
    private readonly IConfigProvider _configProvider;
    private readonly RaidLootReceiptFeature? _raidLootReceiptFeature;
    private readonly ISptLogger<ConfigProvider> _logger;
    private KeysInLootConfig _currentRuntimeRaw;

    public KeysInLootConfigService(
        IConfigProvider configProvider,
        RaidLootReceiptFeature raidLootReceiptFeature,
        ISptLogger<ConfigProvider> logger)
        : this(
            configProvider,
            logger,
            raidLootReceiptFeature ?? throw new ArgumentNullException(nameof(raidLootReceiptFeature)))
    {
    }

    internal KeysInLootConfigService(
        IConfigProvider configProvider,
        ISptLogger<ConfigProvider> logger,
        RaidLootReceiptFeature? raidLootReceiptFeature = null)
    {
        _configProvider = configProvider ?? throw new ArgumentNullException(nameof(configProvider));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _raidLootReceiptFeature = raidLootReceiptFeature;
        _currentRuntimeRaw = ConfigLoader.LoadEffectiveRawConfig(_configProvider.ModDirectory, _logger);
    }

    public ResolvedSettings CurrentSettings => _configProvider.Settings;
    public ResolvedSettings StartupSettings => _configProvider.StartupSettings;
    public string ModDirectory => _configProvider.ModDirectory;
    public string UserConfigPath => System.IO.Path.Combine(_configProvider.ModDirectory, ConfigLoader.UserConfigFileName);
    public bool HasUserOverrideFile => File.Exists(UserConfigPath);

    /// <summary>
    /// Returns an isolated deep clone of the currently active runtime configuration, safe for concurrent
    /// serialization or editing across multiple Blazor circuits without torn reads.
    /// </summary>
    public KeysInLootConfig CreateRuntimeRawSnapshot()
    {
        lock (_sync)
        {
            return CloneRawConfig(_currentRuntimeRaw);
        }
    }

    public KeysInLootConfig LoadEffectiveRawConfig()
    {
        lock (_sync)
        {
            return ConfigLoader.LoadEffectiveRawConfig(_configProvider.ModDirectory, _logger);
        }
    }

    public KeysInLootConfig LoadBaseRawConfig()
    {
        lock (_sync)
        {
            return ConfigLoader.LoadBaseRawConfig(_configProvider.ModDirectory, _logger);
        }
    }

    /// <summary>
    /// Returns <see langword="true"/> when live in-memory settings differ from the effective configuration on disk
    /// (for example, after an unapplied Save or unsaved Apply in SIC's built-in <c>/configs</c> editor).
    /// </summary>
    public bool HasRuntimeDiskDivergence()
    {
        lock (_sync)
        {
            KeysInLootConfig diskRaw = ConfigLoader.LoadEffectiveRawConfig(_configProvider.ModDirectory, _logger);
            JsonNode? runtimeNode = JsonSerializer.SerializeToNode(_currentRuntimeRaw, WriteOptions);
            JsonNode? diskNode = JsonSerializer.SerializeToNode(diskRaw, WriteOptions);
            return !AreJsonValuesEquivalent(runtimeNode, diskNode);
        }
    }

    public IReadOnlyList<string> GetPendingRestartReasons() =>
        GetPendingRestartReasons(_configProvider.StartupSettings, _configProvider.Settings);

    public SaveConfigResult SaveAndApply(KeysInLootConfig edited, bool includeCustomBlock = false)
    {
        ArgumentNullException.ThrowIfNull(edited);

        lock (_sync)
        {
            WriteUserOverridesCore(edited, includeCustomBlock);
            KeysInLootConfig effectiveRaw = ConfigLoader.LoadEffectiveRawConfig(_configProvider.ModDirectory, _logger);
            ResolvedSettings resolved = ApplyResolvedLocked(effectiveRaw);
            IReadOnlyList<string> restartReasons = GetPendingRestartReasons(_configProvider.StartupSettings, resolved);
            return new SaveConfigResult(resolved, restartReasons.Count > 0, restartReasons, File.Exists(UserConfigPath));
        }
    }

    public void SaveToDiskOnly(KeysInLootConfig edited, bool includeCustomBlock = true)
    {
        ArgumentNullException.ThrowIfNull(edited);

        lock (_sync)
        {
            WriteUserOverridesCore(edited, includeCustomBlock);
        }
    }

    public KeysInLootConfig ApplyToRuntimeOnly(KeysInLootConfig edited)
    {
        ArgumentNullException.ThrowIfNull(edited);

        lock (_sync)
        {
            KeysInLootConfig snapshot = CloneRawConfig(edited);
            _ = ApplyResolvedLocked(snapshot);
            return CloneRawConfig(_currentRuntimeRaw);
        }
    }

    public SaveConfigResult ResetToDefaults()
    {
        lock (_sync)
        {
            if (File.Exists(UserConfigPath))
            {
                File.Delete(UserConfigPath);
            }

            KeysInLootConfig baseRaw = ConfigLoader.LoadEffectiveRawConfig(_configProvider.ModDirectory, _logger);
            ResolvedSettings resolved = ApplyResolvedLocked(baseRaw);
            IReadOnlyList<string> restartReasons = GetPendingRestartReasons(_configProvider.StartupSettings, resolved);
            _logger.Info("[KeysInLoot] Reset user overrides (removed config.user.jsonc) and reloaded config.jsonc live.");
            return new SaveConfigResult(resolved, restartReasons.Count > 0, restartReasons, File.Exists(UserConfigPath));
        }
    }

    public static IReadOnlyList<string> GetPendingRestartReasons(ResolvedSettings startup, ResolvedSettings current)
    {
        ArgumentNullException.ThrowIfNull(startup);
        ArgumentNullException.ThrowIfNull(current);

        var reasons = new List<string>();

        if (!startup.Enabled && current.Enabled)
        {
            reasons.Add("Mod booted disabled (enabled: false) — restart SPT so catalog hydration and raid loot hooks register.");
            return reasons;
        }

        if (startup.Enabled && !current.Enabled)
        {
            if (startup.Economy.BanKeysFromFlea || startup.Economy.BanKeysFromFence || startup.Distribution.OverrideLootDistribution)
            {
                reasons.Add("Loot injection stops on the next raid, but startup Flea/Fence bans and container grid changes revert after restarting SPT.");
            }

            return reasons;
        }

        if (!startup.Enabled && !current.Enabled)
        {
            return reasons;
        }

        if (startup.Economy.BanKeysFromFlea != current.Economy.BanKeysFromFlea)
        {
            reasons.Add("Flea Market key ban changes are applied when the SPT server starts — save and restart SPT.");
        }

        if (startup.Economy.BanKeysFromFence != current.Economy.BanKeysFromFence)
        {
            reasons.Add("Fence shop key ban changes are applied when the SPT server starts — save and restart SPT.");
        }

        if (DistributionRequiresRestart(startup.Distribution, current.Distribution))
        {
            reasons.Add("Container grid sizes and item-count caps are applied when the SPT server starts — save and restart SPT.");
        }

        return reasons;
    }

    public static bool DistributionRequiresRestart(
        ContainerDistributionSettings startup,
        ContainerDistributionSettings current)
    {
        ArgumentNullException.ThrowIfNull(startup);
        ArgumentNullException.ThrowIfNull(current);

        if (startup.OverrideLootDistribution != current.OverrideLootDistribution)
        {
            return true;
        }

        if (!startup.OverrideLootDistribution)
        {
            return false;
        }

        if (startup.MinCellsH != current.MinCellsH || startup.MinCellsV != current.MinCellsV)
        {
            return true;
        }

        return GetMaxPositiveCount(startup.JacketsItemCounts) != GetMaxPositiveCount(current.JacketsItemCounts)
            || GetMaxPositiveCount(startup.DuffleBagsItemCounts) != GetMaxPositiveCount(current.DuffleBagsItemCounts)
            || GetMaxPositiveCount(startup.DeadScavsItemCounts) != GetMaxPositiveCount(current.DeadScavsItemCounts);
    }

    public static KeysInLootConfig CloneRawConfig(KeysInLootConfig source)
    {
        ArgumentNullException.ThrowIfNull(source);
        string json = JsonSerializer.Serialize(source, WriteOptions);
        KeysInLootConfig clone = JsonSerializer.Deserialize<KeysInLootConfig>(json, ConfigLoader.JsoncOptions)
            ?? new KeysInLootConfig();
        clone.ConfigVersion ??= BalanceConstants.CurrentConfigVersion;
        return clone;
    }

    internal static void CopyRawConfigFields(KeysInLootConfig source, KeysInLootConfig target)
    {
        target.Schema = source.Schema;
        target.ConfigVersion = source.ConfigVersion;
        target.Enabled = source.Enabled;
        target.Preset = source.Preset;
        target.SpawnWeightMultiplier = source.SpawnWeightMultiplier;
        target.MaxCombinedKeyMultiplier = source.MaxCombinedKeyMultiplier;
        target.BanKeysFromFlea = source.BanKeysFromFlea;
        target.BanKeysFromFence = source.BanKeysFromFence;
        target.ProtectCappedWorldKeySpawns = source.ProtectCappedWorldKeySpawns;
        target.DebugLogs = source.DebugLogs;
        target.EnableWishlistKeyBoost = source.EnableWishlistKeyBoost;
        target.WishlistKeyBoostMultiplier = source.WishlistKeyBoostMultiplier;
        target.EnableBadLuckProtection = source.EnableBadLuckProtection;
        target.BadLuckGraceRaids = source.BadLuckGraceRaids;
        target.BadLuckStepPerRaid = source.BadLuckStepPerRaid;
        target.BadLuckMaxMultiplier = source.BadLuckMaxMultiplier;
        target.BadLuckIncludeScavRaids = source.BadLuckIncludeScavRaids;
        target.BadLuckIncludeMarkedAndKeycards = source.BadLuckIncludeMarkedAndKeycards;
        target.EnableLevelScaling = source.EnableLevelScaling;
        target.EnableHomeMapBoost = source.EnableHomeMapBoost;
        target.HomeMapBoostMultiplier = source.HomeMapBoostMultiplier;
        target.EnableOwnedKeyDampening = source.EnableOwnedKeyDampening;
        target.OwnedKeyMultiplier = source.OwnedKeyMultiplier;
        target.ExemptKeycardsAndLimitedKeys = source.ExemptKeycardsAndLimitedKeys;
        target.EnableQuestKeyBoost = source.EnableQuestKeyBoost;
        target.QuestKeyBoostMultiplier = source.QuestKeyBoostMultiplier;
        target.EnableLooseKeyBoost = source.EnableLooseKeyBoost;
        target.LooseKeyMultiplier = source.LooseKeyMultiplier;
        target.MaxLooseKeyProbability = source.MaxLooseKeyProbability;
        target.MapMultipliers = source.MapMultipliers != null ? new Dictionary<string, double>(source.MapMultipliers, StringComparer.OrdinalIgnoreCase) : null;
        target.ContainerMultipliers = source.ContainerMultipliers != null ? new Dictionary<string, double>(source.ContainerMultipliers, StringComparer.OrdinalIgnoreCase) : null;
        target.ExcludedKeys = source.ExcludedKeys != null ? [.. source.ExcludedKeys] : null;
        target.KeyMultipliers = source.KeyMultipliers != null ? new Dictionary<string, double?>(source.KeyMultipliers, StringComparer.OrdinalIgnoreCase) : null;
        target.Custom = CloneCustomConfig(source.Custom);
        target.ExtensionData = null;
    }

    private ResolvedSettings ApplyResolvedLocked(KeysInLootConfig effectiveRaw)
    {
        effectiveRaw.ConfigVersion = BalanceConstants.CurrentConfigVersion;
        ResolvedSettings resolved = ConfigLoader.Resolve(effectiveRaw, _logger);
        _configProvider.UpdateSettings(resolved);
        _currentRuntimeRaw = CloneRawConfig(effectiveRaw);

        if (_configProvider.StartupSettings.Enabled && resolved.Enabled && resolved.DebugLogs)
        {
            try
            {
                _raidLootReceiptFeature?.Initialize();
            }
            catch (Exception ex)
            {
                _logger.Warning($"[KeysInLoot] Could not lazily initialize diagnostic raid receipt on live config update: {ex.Message}");
            }
        }

        _logger.Info(
            $"[KeysInLoot] Applied live configuration update (enabled: {resolved.Enabled}, preset: {resolved.Preset}, spawnMult: {resolved.SpawnWeightMultiplier.ToString("0.0###", CultureInfo.InvariantCulture)}x, excludedKeys: {resolved.ExcludedKeys.Count}, keyMultipliers: {resolved.KeyMultipliers.Count}).");

        return resolved;
    }

    private void WriteUserOverridesCore(KeysInLootConfig edited, bool includeCustomBlock)
    {
        KeysInLootConfig baseRaw = ConfigLoader.LoadBaseRawConfig(_configProvider.ModDirectory, _logger);
        JsonObject baseObj = JsonSerializer.SerializeToNode(baseRaw, WriteOptions) as JsonObject
            ?? new JsonObject();
        JsonObject userObj = ConfigLoader.TryParseNormalizedUserConfigObject(_configProvider.ModDirectory, _logger)
            ?? new JsonObject();

        foreach (string legacyKey in LegacySupersededRootKeys)
        {
            userObj.Remove(legacyKey);
        }

        KeysInLootConfig sanitizedEdited = CloneRawConfig(edited);
        sanitizedEdited.ConfigVersion = BalanceConstants.CurrentConfigVersion;

        JsonObject editedObj = JsonSerializer.SerializeToNode(sanitizedEdited, WriteOptions) as JsonObject
            ?? new JsonObject();

        foreach (string field in ManagedScalarAndNullableFields)
        {
            JsonNode? baseVal = baseObj[field];
            JsonNode? editedVal = editedObj[field];

            if (AreJsonValuesEquivalent(baseVal, editedVal))
            {
                userObj.Remove(field);
            }
            else
            {
                userObj[field] = editedVal?.DeepClone();
            }
        }

        UpdateMapMultipliersOverlay(userObj, baseRaw.MapMultipliers, sanitizedEdited.MapMultipliers);
        UpdateContainerMultipliersOverlay(userObj, baseRaw.ContainerMultipliers, sanitizedEdited.ContainerMultipliers);
        UpdateExcludedKeysOverlay(userObj, baseRaw.ExcludedKeys, sanitizedEdited.ExcludedKeys);
        UpdateKeyMultipliersOverlay(userObj, baseRaw.KeyMultipliers, sanitizedEdited.KeyMultipliers);

        if (includeCustomBlock)
        {
            UpdateCustomBlockOverlay(userObj, baseObj["custom"], editedObj["custom"]);
        }

        // Remove metadata keys before checking if any real overrides remain
        userObj.Remove("$schema");
        userObj.Remove("configVersion");

        if (userObj.Count == 0)
        {
            if (File.Exists(UserConfigPath))
            {
                File.Delete(UserConfigPath);
            }

            return;
        }

        var orderedOutput = new JsonObject
        {
            ["configVersion"] = BalanceConstants.CurrentConfigVersion
        };

        foreach (KeyValuePair<string, JsonNode?> kvp in userObj)
        {
            orderedOutput[kvp.Key] = kvp.Value?.DeepClone();
        }

        string serialized = orderedOutput.ToJsonString(WriteOptions);
        string content = $"{UserConfigHeaderComment}\n{serialized}\n";
        WriteFileAtomically(UserConfigPath, content);
    }

    private static void UpdateCustomBlockOverlay(JsonObject userObj, JsonNode? baseCustom, JsonNode? editedCustom)
    {
        if (AreJsonValuesEquivalent(baseCustom, editedCustom))
        {
            userObj.Remove("custom");
            return;
        }

        if (baseCustom is JsonObject baseCustomObj && editedCustom is JsonObject editedCustomObj)
        {
            JsonObject? diff = ComputeMinimalObjectDiff(baseCustomObj, editedCustomObj);
            if (diff is { Count: > 0 })
            {
                userObj["custom"] = diff;
            }
            else
            {
                userObj.Remove("custom");
            }

            return;
        }

        userObj["custom"] = editedCustom?.DeepClone();
    }

    private static JsonObject? ComputeMinimalObjectDiff(
        JsonObject baseObj,
        JsonObject editedObj,
        bool removedEntriesZeroInsteadOfNull = false)
    {
        var diff = new JsonObject();

        foreach (string key in baseObj.Select(static kv => kv.Key)
                     .Union(editedObj.Select(static kv => kv.Key), StringComparer.Ordinal))
        {
            bool inBase = baseObj.TryGetPropertyValue(key, out JsonNode? baseVal);
            bool inEdited = editedObj.TryGetPropertyValue(key, out JsonNode? editedVal);

            if (!inEdited)
            {
                if (inBase && baseVal is not null)
                {
                    if (removedEntriesZeroInsteadOfNull)
                    {
                        if (!AreJsonValuesEquivalent(baseVal, JsonValue.Create(0.0)))
                        {
                            diff[key] = 0.0;
                        }
                    }
                    else
                    {
                        diff[key] = null;
                    }
                }

                continue;
            }

            if (baseVal is JsonObject baseChild && editedVal is JsonObject editedChild)
            {
                bool childUsesZero = string.Equals(key, "customContainerTargets", StringComparison.Ordinal);
                JsonObject? childDiff = ComputeMinimalObjectDiff(baseChild, editedChild, childUsesZero);
                if (childDiff is { Count: > 0 })
                {
                    diff[key] = childDiff;
                }
            }
            else if (!AreJsonValuesEquivalent(baseVal, editedVal))
            {
                diff[key] = editedVal?.DeepClone();
            }
        }

        return diff.Count > 0 ? diff : null;
    }

    private static void UpdateMapMultipliersOverlay(
        JsonObject userObj,
        Dictionary<string, double>? baseMaps,
        Dictionary<string, double>? editedMaps)
    {
        var baseNormalized = NormalizeMapDictionary(baseMaps);
        var editedNormalized = NormalizeMapDictionary(editedMaps);

        var diff = new JsonObject();
        foreach (string slug in baseNormalized.Keys.Union(editedNormalized.Keys, StringComparer.OrdinalIgnoreCase)
                     .OrderBy(static s => s, StringComparer.OrdinalIgnoreCase))
        {
            double baseVal = baseNormalized.TryGetValue(slug, out double bv)
                ? bv
                : BalanceConstants.DefaultMapMultipliers.GetValueOrDefault(slug, BalanceConstants.NeutralMultiplier);
            double editedVal = editedNormalized.TryGetValue(slug, out double ev)
                ? ev
                : BalanceConstants.DefaultMapMultipliers.GetValueOrDefault(slug, BalanceConstants.NeutralMultiplier);

            if (!NumbersClose(baseVal, editedVal))
            {
                diff[slug] = editedVal;
            }
        }

        if (diff.Count > 0)
        {
            userObj["mapMultipliers"] = diff;
        }
        else
        {
            userObj.Remove("mapMultipliers");
        }
    }

    private static void UpdateContainerMultipliersOverlay(
        JsonObject userObj,
        Dictionary<string, double>? baseContainers,
        Dictionary<string, double>? editedContainers)
    {
        var baseNormalized = NormalizeContainerDictionary(baseContainers);
        var editedNormalized = NormalizeContainerDictionary(editedContainers);

        var diff = new JsonObject();
        foreach (string key in baseNormalized.Keys.Union(editedNormalized.Keys, StringComparer.Ordinal)
                     .OrderBy(static k => k, StringComparer.Ordinal))
        {
            double baseVal = baseNormalized.GetValueOrDefault(key, BalanceConstants.NeutralMultiplier);
            double editedVal = editedNormalized.GetValueOrDefault(key, BalanceConstants.NeutralMultiplier);

            if (!NumbersClose(baseVal, editedVal))
            {
                diff[key] = editedVal;
            }
        }

        if (diff.Count > 0)
        {
            userObj["containerMultipliers"] = diff;
        }
        else
        {
            userObj.Remove("containerMultipliers");
        }
    }

    private static void UpdateExcludedKeysOverlay(
        JsonObject userObj,
        List<string?>? baseExcluded,
        List<string?>? editedExcluded)
    {
        string[] baseIds = NormalizeExcludedKeyList(baseExcluded);
        string[] editedIds = NormalizeExcludedKeyList(editedExcluded);

        if (baseIds.SequenceEqual(editedIds, StringComparer.OrdinalIgnoreCase))
        {
            userObj.Remove("excludedKeys");
            return;
        }

        var arr = new JsonArray();
        foreach (string id in editedIds)
        {
            arr.Add(id);
        }

        userObj["excludedKeys"] = arr;
    }

    private static void UpdateKeyMultipliersOverlay(
        JsonObject userObj,
        Dictionary<string, double?>? baseKeyMults,
        Dictionary<string, double?>? editedKeyMults)
    {
        var baseNormalized = NormalizeKeyMultiplierDictionary(baseKeyMults);
        var editedNormalized = NormalizeKeyMultiplierDictionary(editedKeyMults);

        var diff = new JsonObject();
        foreach (string id in baseNormalized.Keys.Union(editedNormalized.Keys, StringComparer.OrdinalIgnoreCase)
                     .OrderBy(static k => k, StringComparer.Ordinal))
        {
            bool inBase = baseNormalized.TryGetValue(id, out double baseVal);
            bool inEdited = editedNormalized.TryGetValue(id, out double editedVal);

            if (inEdited)
            {
                if (!inBase || !NumbersClose(baseVal, editedVal))
                {
                    diff[id] = editedVal;
                }
            }
            else if (inBase)
            {
                // Explicit null clears a keyMultipliers entry inherited from config.jsonc
                diff[id] = null;
            }
        }

        if (diff.Count > 0)
        {
            userObj["keyMultipliers"] = diff;
        }
        else
        {
            userObj.Remove("keyMultipliers");
        }
    }

    private static Dictionary<string, double> NormalizeMapDictionary(Dictionary<string, double>? raw)
    {
        var result = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        if (raw == null)
        {
            return result;
        }

        foreach (var (key, value) in raw)
        {
            if (string.IsNullOrWhiteSpace(key) || double.IsNaN(value) || double.IsInfinity(value))
            {
                continue;
            }

            result[MapSlugResolver.CanonicalizeMapSlug(key)] = Math.Max(0.0, value);
        }

        return result;
    }

    private static Dictionary<string, double> NormalizeContainerDictionary(Dictionary<string, double>? raw)
    {
        var result = new Dictionary<string, double>(StringComparer.Ordinal);
        if (raw == null)
        {
            return result;
        }

        foreach (var (key, value) in raw)
        {
            if (double.IsNaN(value) || double.IsInfinity(value))
            {
                continue;
            }

            string? canonical = CanonicalizeContainerFamilyKey(key);
            if (canonical != null)
            {
                result[canonical] = Math.Max(0.0, value);
            }
        }

        return result;
    }

    internal static string? CanonicalizeContainerFamilyKey(string? rawKey) =>
        rawKey?.Trim().ToLowerInvariant() switch
        {
            "jacket" or "jackets" => "jacket",
            "duffle" or "dufflebag" or "dufflebags" => "duffleBag",
            "deadscav" or "deadscavs" => "deadScav",
            "drawer" or "drawers" or "filingcabinet" or "filingcabinetdrawer" => "filingCabinetDrawer",
            "safe" or "safes" => "safe",
            _ => null
        };

    private static string[] NormalizeExcludedKeyList(List<string?>? raw)
    {
        if (raw is not { Count: > 0 })
        {
            return [];
        }

        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string? entry in raw)
        {
            if (TemplateTraversal.TryParseMongoId(entry, out MongoId id))
            {
                set.Add(id.ToString());
            }
        }

        return set.OrderBy(static id => id, StringComparer.Ordinal).ToArray();
    }

    private static Dictionary<string, double> NormalizeKeyMultiplierDictionary(Dictionary<string, double?>? raw)
    {
        var result = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        if (raw == null)
        {
            return result;
        }

        foreach (var (rawKey, rawVal) in raw)
        {
            if (!TemplateTraversal.TryParseMongoId(rawKey, out MongoId id))
            {
                continue;
            }

            string idText = id.ToString();
            if (!rawVal.HasValue)
            {
                result.Remove(idText);
                continue;
            }

            double val = rawVal.Value;
            if (double.IsNaN(val) || double.IsInfinity(val))
            {
                continue;
            }

            result[idText] = Math.Clamp(val, 0.0, BalanceConstants.MaxPerKeyMultiplier);
        }

        return result;
    }

    private static CustomPresetConfig? CloneCustomConfig(CustomPresetConfig? custom)
    {
        if (custom == null)
        {
            return null;
        }

        string json = JsonSerializer.Serialize(custom, WriteOptions);
        return JsonSerializer.Deserialize<CustomPresetConfig>(json, ConfigLoader.JsoncOptions);
    }

    private static bool AreJsonValuesEquivalent(JsonNode? a, JsonNode? b)
    {
        if (a is null && b is null)
        {
            return true;
        }

        if (a is null || b is null)
        {
            return false;
        }

        if (a is JsonValue va && b is JsonValue vb
            && va.TryGetValue<double>(out double da)
            && vb.TryGetValue<double>(out double db))
        {
            return NumbersClose(da, db);
        }

        return JsonNode.DeepEquals(a, b);
    }

    private static bool NumbersClose(double a, double b) => Math.Abs(a - b) <= 1e-9;

    private static int GetMaxPositiveCount(IReadOnlyList<ItemCountWeight>? dist)
    {
        if (dist is not { Count: > 0 })
        {
            return 0;
        }

        int max = 0;
        foreach (ItemCountWeight item in dist)
        {
            if (item.RelativeProbability > 0f && item.Count > max)
            {
                max = item.Count;
            }
        }

        return max;
    }

    private static void WriteFileAtomically(string targetPath, string content)
    {
        string? directory = System.IO.Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string tempPath = $"{targetPath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tempPath, content, Utf8NoBom);
            File.Move(tempPath, targetPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch
                {
                    // Best-effort cleanup if move succeeded or file is locked
                }
            }
        }
    }
}
