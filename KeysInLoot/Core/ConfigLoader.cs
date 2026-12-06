using System.Collections.Frozen;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Models.Common;

namespace KeysInLoot.Core;

public interface IConfigProvider
{
    ResolvedSettings Settings { get; }
    string ModDirectory { get; }
}

/// <summary>
/// Loads, validates, and resolves <c>config.jsonc</c> (<c>configVersion: 4</c>) plus optional
/// <c>config.user.jsonc</c> overrides merged at the JSON DOM layer, writing the embedded default
/// only when <c>config.jsonc</c> is missing, leaving malformed or unsupported files untouched on disk,
/// and warning on unrecognized <c>[JsonExtensionData]</c> keys.
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class ConfigProvider : IConfigProvider
{
    public ResolvedSettings Settings { get; }
    public string ModDirectory { get; }

    public ConfigProvider(ISptLogger<ConfigProvider> logger)
    {
        try
        {
            string? asmDir = System.IO.Path.GetDirectoryName(typeof(ConfigProvider).Assembly.Location);
            ModDirectory = !string.IsNullOrWhiteSpace(asmDir) ? asmDir : AppContext.BaseDirectory;
            Settings = ConfigLoader.Load(ModDirectory, logger);
        }
        catch (Exception ex)
        {
            ModDirectory ??= AppContext.BaseDirectory;
            logger?.Error(
                $"[KeysInLoot] Unhandled error initializing ConfigProvider ({ex.Message}); falling back to default Balanced settings.");
            Settings = ConfigLoader.Resolve(new KeysInLootConfig(), logger);
        }
    }

    internal ConfigProvider(ResolvedSettings settings, string modDirectory)
    {
        Settings = settings;
        ModDirectory = modDirectory;
    }
}

public static class ConfigLoader
{
    private const string BaseConfigFileName = "config.jsonc";
    private const string UserConfigFileName = "config.user.jsonc";

    public static readonly JsonSerializerOptions JsoncOptions = new()
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        PropertyNameCaseInsensitive = false
    };

    private static readonly JsonDocumentOptions JsoncDocumentOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public static ResolvedSettings Load(
        string modDirectory,
        ISptLogger<ConfigProvider>? logger = null)
    {
        string configPath = System.IO.Path.Combine(modDirectory, BaseConfigFileName);
        string userConfigPath = System.IO.Path.Combine(modDirectory, UserConfigFileName);
        string defaultText = ReadEmbeddedDefaultConfig();

        (string baseText, KeysInLootConfig baseConfig) = LoadBaseConfig(configPath, defaultText, logger);
        KeysInLootConfig effectiveConfig = File.Exists(userConfigPath)
            ? TryApplyUserOverrides(baseText, baseConfig, userConfigPath, logger)
            : baseConfig;

        return Resolve(effectiveConfig, logger);
    }

    private static (string BaseText, KeysInLootConfig BaseConfig) LoadBaseConfig(
        string configPath,
        string defaultText,
        ISptLogger<ConfigProvider>? logger)
    {
        if (!File.Exists(configPath))
        {
            TryWriteFileUtf8NoBom(configPath, defaultText, logger);
            return (defaultText, DeserializeDefault(defaultText));
        }

        string existingText;
        try
        {
            existingText = File.ReadAllText(configPath, Encoding.UTF8);
        }
        catch (Exception ex)
        {
            logger?.Error($"[KeysInLoot] Failed reading '{configPath}': {ex.Message}. Falling back to embedded default config.");
            return (defaultText, DeserializeDefault(defaultText));
        }

        KeysInLootConfig? parsed;
        try
        {
            if (JsonNode.Parse(existingText, nodeOptions: null, JsoncDocumentOptions) is not JsonObject baseObj)
            {
                throw new JsonException("Expected a JSON object at config root.");
            }

            NormalizeLegacyConfigAliases(baseObj);
            parsed = baseObj.Deserialize<KeysInLootConfig>(JsoncOptions);
        }
        catch (Exception ex)
        {
            logger?.Warning(
                $"[KeysInLoot] Malformed or invalid config.jsonc ({ex.Message}); leaving file untouched and using default Balanced settings.");
            return (defaultText, DeserializeDefault(defaultText));
        }

        if (parsed == null || parsed.ConfigVersion != BalanceConstants.CurrentConfigVersion)
        {
            string verDesc = parsed?.ConfigVersion?.ToString(CultureInfo.InvariantCulture) ?? "missing";
            logger?.Warning(
                $"[KeysInLoot] Unsupported or missing configVersion ({verDesc}, expected {BalanceConstants.CurrentConfigVersion}) in config.jsonc; leaving file untouched and using default Balanced settings. Delete or rename config.jsonc and restart the server to generate a fresh v{BalanceConstants.CurrentConfigVersion} file.");
            return (defaultText, DeserializeDefault(defaultText));
        }

        return (existingText, parsed);
    }

    private static KeysInLootConfig TryApplyUserOverrides(
        string baseText,
        KeysInLootConfig baseConfig,
        string userConfigPath,
        ISptLogger<ConfigProvider>? logger)
    {
        string userText;
        try
        {
            userText = File.ReadAllText(userConfigPath, Encoding.UTF8);
        }
        catch (Exception ex)
        {
            logger?.Warning(
                $"[KeysInLoot] Failed reading '{userConfigPath}' ({ex.Message}); leaving files untouched and using {BaseConfigFileName}.");
            return baseConfig;
        }

        JsonNode? userNode;
        try
        {
            userNode = JsonNode.Parse(userText, nodeOptions: null, JsoncDocumentOptions);
        }
        catch (Exception ex)
        {
            logger?.Warning(
                $"[KeysInLoot] Malformed or invalid {UserConfigFileName} ({ex.Message}); leaving files untouched and using {BaseConfigFileName}.");
            return baseConfig;
        }

        if (userNode is not JsonObject userObj)
        {
            logger?.Warning(
                $"[KeysInLoot] Invalid root value in {UserConfigFileName} (expected a JSON object); leaving files untouched and using {BaseConfigFileName}.");
            return baseConfig;
        }

        if (userObj.TryGetPropertyValue("configVersion", out JsonNode? userVerNode))
        {
            if (userVerNode is not JsonValue verVal
                || verVal.GetValueKind() != JsonValueKind.Number
                || !verVal.TryGetValue<int>(out int verInt)
                || verInt != BalanceConstants.CurrentConfigVersion)
            {
                string verDesc = userVerNode?.ToJsonString() ?? "null";
                logger?.Warning(
                    $"[KeysInLoot] Unsupported or invalid configVersion ({verDesc}, expected {BalanceConstants.CurrentConfigVersion}) in {UserConfigFileName}; leaving files untouched and using {BaseConfigFileName}.");
                return baseConfig;
            }
        }

        if (JsonNode.Parse(baseText, nodeOptions: null, JsoncDocumentOptions) is not JsonObject baseObj)
        {
            return baseConfig;
        }

        NormalizeLegacyConfigAliases(baseObj);
        NormalizeLegacyConfigAliases(userObj);
        MergeJsonObject(baseObj, userObj);

        try
        {
            KeysInLootConfig? merged = baseObj.Deserialize<KeysInLootConfig>(JsoncOptions);
            if (merged == null)
            {
                logger?.Warning(
                    $"[KeysInLoot] Failed deserializing merged {UserConfigFileName}; leaving files untouched and using {BaseConfigFileName}.");
                return baseConfig;
            }

            logger?.Info($"[KeysInLoot] Applied user overrides from {UserConfigFileName}.");
            return merged;
        }
        catch (Exception ex)
        {
            logger?.Warning(
                $"[KeysInLoot] Invalid setting value or type in {UserConfigFileName} ({ex.Message}); leaving files untouched and using {BaseConfigFileName}.");
            return baseConfig;
        }
    }

    private static void NormalizeLegacyConfigAliases(JsonObject root)
    {
        MigrateLegacyProperty(root, "badLuckIncludeJackpotKeys", "badLuckIncludeMarkedAndKeycards");
        MigrateLegacyProperty(root, "exemptJackpotKeysFromDampening", "exemptKeycardsAndLimitedKeys");

        if (root["custom"] is JsonObject customObj)
        {
            MigrateLegacyProperty(customObj, "exemptJackpotKeysFromDampening", "exemptKeycardsAndLimitedKeys");

            if (customObj["levelCurve"] is JsonObject levelCurveObj)
            {
                MigrateLegacyProperty(levelCurveObj, "apexAtMin", "ultraRareAtMin");
            }

            if (customObj["tierRatios"] is JsonObject tierRatiosObj)
            {
                string[] buckets = ["key", "keycard", "safeKey", "safeKeycard"];
                foreach (string bucket in buckets)
                {
                    if (tierRatiosObj[bucket] is JsonObject bucketObj)
                    {
                        MigrateLegacyProperty(bucketObj, "apex", "ultraRare");
                    }
                }
            }
        }
    }

    private static void MigrateLegacyProperty(JsonObject obj, string legacyName, string canonicalName)
    {
        if (!obj.TryGetPropertyValue(legacyName, out JsonNode? legacyValue))
        {
            return;
        }

        obj.Remove(legacyName);
        if (!obj.ContainsKey(canonicalName))
        {
            obj[canonicalName] = legacyValue;
        }
    }

    private static void MergeJsonObject(JsonObject target, JsonObject overlay, bool caseInsensitiveKeys = false)
    {
        HashSet<string>? baseKeys = caseInsensitiveKeys && target.Count > 0
            ? target.Select(static kv => kv.Key).ToHashSet(StringComparer.Ordinal)
            : null;

        foreach (KeyValuePair<string, JsonNode?> kvp in overlay)
        {
            if (kvp.Value is JsonObject overlayChild && target[kvp.Key] is JsonObject targetChild)
            {
                bool childCaseInsensitive = kvp.Key is "mapMultipliers" or "containerMultipliers" or "keyMultipliers" or "customContainerTargets";
                MergeJsonObject(targetChild, overlayChild, childCaseInsensitive);
            }
            else
            {
                if (baseKeys != null)
                {
                    string trimmedOverlayKey = kvp.Key.Trim();
                    List<string>? matches = null;
                    foreach (string bk in baseKeys)
                    {
                        if (string.Equals(bk.Trim(), trimmedOverlayKey, StringComparison.OrdinalIgnoreCase))
                        {
                            matches ??= [];
                            matches.Add(bk);
                        }
                    }

                    if (matches != null)
                    {
                        foreach (string match in matches)
                        {
                            target.Remove(match);
                            baseKeys.Remove(match);
                        }
                    }
                }

                target[kvp.Key] = kvp.Value?.DeepClone();
            }
        }
    }

    private static KeysInLootConfig DeserializeDefault(string defaultText) =>
        JsonSerializer.Deserialize<KeysInLootConfig>(defaultText, JsoncOptions)
        ?? new KeysInLootConfig();

    public static ResolvedSettings Resolve(KeysInLootConfig raw, ISptLogger<ConfigProvider>? logger = null)
    {
        LogUnknownExtensionKeys(raw.ExtensionData, "root config.jsonc", logger);
        if (raw.Custom != null)
        {
            LogCustomExtensionKeys(raw.Custom, logger);
        }

        PresetName preset = ParsePreset(raw.Preset, logger);
        PresetDefinition baseDef = BalanceConstants.GetPresetDefinition(preset);
        CustomPresetConfig? custom = preset == PresetName.Custom ? (raw.Custom ?? new CustomPresetConfig()) : null;

        if (preset == PresetName.Custom)
        {
            LogCustomSection3Overrides(raw, logger);
        }

        double spawnMult = SanitizeNonNegative(
            raw.SpawnWeightMultiplier,
            BalanceConstants.DefaultSpawnWeightMultiplier,
            "spawnWeightMultiplier",
            logger);
        double maxCombined = SanitizeFinite(
            raw.MaxCombinedKeyMultiplier,
            BalanceConstants.DefaultMaxCombinedKeyMultiplier,
            min: BalanceConstants.MinMaxCombinedKeyMultiplier,
            fieldName: "maxCombinedKeyMultiplier",
            logger: logger);
        double wishlistMult = SanitizeFinite(
            raw.WishlistKeyBoostMultiplier,
            BalanceConstants.DefaultWishlistKeyBoostMultiplier,
            min: BalanceConstants.MinWishlistKeyBoostMultiplier,
            fieldName: "wishlistKeyBoostMultiplier",
            logger: logger);
        int badLuckGraceRaids = raw.BadLuckGraceRaids < BalanceConstants.MinBadLuckGraceRaids
            ? ClampInt(
                raw.BadLuckGraceRaids,
                BalanceConstants.MinBadLuckGraceRaids,
                int.MaxValue,
                "badLuckGraceRaids",
                logger)
            : raw.BadLuckGraceRaids;
        double badLuckStep = SanitizeFinite(
            raw.BadLuckStepPerRaid,
            BalanceConstants.DefaultBadLuckStepPerRaid,
            min: BalanceConstants.MinBadLuckStepPerRaid,
            fieldName: "badLuckStepPerRaid",
            logger: logger);
        double badLuckMaxMult = SanitizeFinite(
            raw.BadLuckMaxMultiplier,
            BalanceConstants.DefaultBadLuckMaxMultiplier,
            min: BalanceConstants.MinBadLuckMaxMultiplier,
            fieldName: "badLuckMaxMultiplier",
            logger: logger);

        var (excludedKeys, keyMultipliers) = ResolvePerKeyOverrides(raw.ExcludedKeys, raw.KeyMultipliers, logger);

        return new ResolvedSettings(
            Enabled: raw.Enabled,
            Preset: preset,
            SpawnWeightMultiplier: spawnMult,
            MaxCombinedKeyMultiplier: maxCombined,
            ProtectCappedWorldKeySpawns: raw.ProtectCappedWorldKeySpawns,
            DebugLogs: raw.DebugLogs,
            Economy: new EconomySettings(
                BanKeysFromFlea: raw.BanKeysFromFlea,
                BanKeysFromFence: raw.BanKeysFromFence),
            Distribution: ResolveContainerDistribution(preset, custom, baseDef.Distribution, logger),
            SmartRules: ResolveSmartRules(raw, custom, baseDef.SmartRules, logger),
            LooseLoot: ResolveLooseLoot(raw, custom, baseDef.LooseLoot, logger),
            TargetKeysPer100: ResolveTargets(custom?.TargetKeysPer100Containers, baseDef.TargetKeysPer100, logger),
            TierRatios: ResolveTierRatios(custom?.TierRatios, baseDef.TierRatios, logger),
            MapMultipliers: ResolveMapMultipliers(raw.MapMultipliers, logger),
            ContainerMultipliers: ResolveContainerMultipliers(raw.ContainerMultipliers, logger),
            CustomContainerTargets: ResolveCustomContainerTargets(preset, custom?.CustomContainerTargets, logger),
            ExcludedKeys: excludedKeys,
            KeyMultipliers: keyMultipliers,
            EnableWishlistKeyBoost: raw.EnableWishlistKeyBoost,
            WishlistKeyBoostMultiplier: wishlistMult,
            EnableBadLuckProtection: raw.EnableBadLuckProtection,
            BadLuckGraceRaids: badLuckGraceRaids,
            BadLuckStepPerRaid: badLuckStep,
            BadLuckMaxMultiplier: badLuckMaxMult,
            BadLuckIncludeScavRaids: raw.BadLuckIncludeScavRaids,
            BadLuckIncludeMarkedAndKeycards: raw.BadLuckIncludeMarkedAndKeycards);
    }

    private static ContainerDistributionSettings ResolveContainerDistribution(
        PresetName preset,
        CustomPresetConfig? custom,
        ContainerDistributionSettings fallback,
        ISptLogger<ConfigProvider>? logger)
    {
        bool overrideDist = custom?.OverrideLootDistribution ?? fallback.OverrideLootDistribution;
        int minH = custom?.MinCellsH.HasValue == true
            ? ClampInt(
                custom.MinCellsH.Value,
                BalanceConstants.MinContainerGridCells,
                BalanceConstants.MaxContainerGridCells,
                "custom.minCellsH",
                logger)
            : fallback.MinCellsH;
        int minV = custom?.MinCellsV.HasValue == true
            ? ClampInt(
                custom.MinCellsV.Value,
                BalanceConstants.MinContainerGridCells,
                BalanceConstants.MaxContainerGridCells,
                "custom.minCellsV",
                logger)
            : fallback.MinCellsV;

        IReadOnlyList<ItemCountWeight>? jacketCounts = preset == PresetName.Custom
            ? SanitizeItemCounts(custom?.JacketsItemCounts)
            : fallback.JacketsItemCounts;
        IReadOnlyList<ItemCountWeight>? duffleCounts = preset == PresetName.Custom
            ? SanitizeItemCounts(custom?.DuffleBagsItemCounts)
            : fallback.DuffleBagsItemCounts;
        IReadOnlyList<ItemCountWeight>? deadScavCounts = preset == PresetName.Custom
            ? SanitizeItemCounts(custom?.DeadScavsItemCounts)
            : fallback.DeadScavsItemCounts;

        bool hasCustomCountOverride = preset == PresetName.Custom
                                      && overrideDist
                                      && (jacketCounts != null || duffleCounts != null || deadScavCounts != null);

        return new ContainerDistributionSettings(
            OverrideLootDistribution: overrideDist,
            MinCellsH: minH,
            MinCellsV: minV,
            JacketsItemCounts: jacketCounts,
            DuffleBagsItemCounts: duffleCounts,
            DeadScavsItemCounts: deadScavCounts,
            HasUserCustomItemCountOverride: hasCustomCountOverride);
    }

    private static SmartRulesSettings ResolveSmartRules(
        KeysInLootConfig raw,
        CustomPresetConfig? custom,
        SmartRulesSettings fallback,
        ISptLogger<ConfigProvider>? logger)
    {
        bool enableLevel = raw.EnableLevelScaling ?? custom?.EnableLevelScaling ?? fallback.EnableLevelScaling;
        LevelCurveSettings levelCurve = ResolveLevelCurve(custom?.LevelCurve, fallback.LevelCurve, logger);

        bool enableHome = raw.EnableHomeMapBoost ?? custom?.EnableHomeMapBoost ?? fallback.EnableHomeMapBoost;
        string homeField = raw.HomeMapBoostMultiplier.HasValue ? "homeMapBoostMultiplier" : "custom.homeMapBoostMultiplier";
        double homeMult = SanitizeFinite(
            raw.HomeMapBoostMultiplier ?? custom?.HomeMapBoostMultiplier ?? fallback.HomeMapBoostMultiplier,
            fallback.HomeMapBoostMultiplier,
            min: BalanceConstants.NeutralMultiplier,
            fieldName: homeField,
            logger: logger);

        double? explicitOwnedMult = raw.OwnedKeyMultiplier ?? custom?.OwnedKeyMultiplier;
        string ownedField = raw.OwnedKeyMultiplier.HasValue ? "ownedKeyMultiplier" : "custom.ownedKeyMultiplier";
        double ownedMult = SanitizeRange(
            explicitOwnedMult ?? fallback.OwnedKeyMultiplier,
            fallback.OwnedKeyMultiplier,
            min: 0.0,
            max: BalanceConstants.NeutralMultiplier,
            fieldName: ownedField,
            logger: logger,
            decimalPercentHint: "use a decimal like 0.65 for 35% fewer duplicates, not a whole-number percentage");

        // When enableOwnedKeyDampening is null and ownedKeyMultiplier is explicitly < 1.0, auto-enable dampening.
        bool enableOwned = raw.EnableOwnedKeyDampening
                           ?? custom?.EnableOwnedKeyDampening
                           ?? (explicitOwnedMult.HasValue && ownedMult < BalanceConstants.NeutralMultiplier
                               ? true
                               : fallback.EnableOwnedKeyDampening);
        bool exemptKeycardsAndLimited = raw.ExemptKeycardsAndLimitedKeys
                                        ?? custom?.ExemptKeycardsAndLimitedKeys
                                        ?? fallback.ExemptKeycardsAndLimitedKeys;

        bool enableQuest = raw.EnableQuestKeyBoost ?? custom?.EnableQuestKeyBoost ?? fallback.EnableQuestKeyBoost;
        string questField = raw.QuestKeyBoostMultiplier.HasValue ? "questKeyBoostMultiplier" : "custom.questKeyBoostMultiplier";
        double questMult = SanitizeFinite(
            raw.QuestKeyBoostMultiplier ?? custom?.QuestKeyBoostMultiplier ?? fallback.QuestKeyBoostMultiplier,
            fallback.QuestKeyBoostMultiplier,
            min: BalanceConstants.NeutralMultiplier,
            fieldName: questField,
            logger: logger);

        return new SmartRulesSettings(
            EnableLevelScaling: enableLevel,
            LevelCurve: levelCurve,
            EnableHomeMapBoost: enableHome,
            HomeMapBoostMultiplier: homeMult,
            EnableOwnedKeyDampening: enableOwned,
            OwnedKeyMultiplier: ownedMult,
            ExemptKeycardsAndLimitedKeys: exemptKeycardsAndLimited,
            EnableQuestKeyBoost: enableQuest,
            QuestKeyBoostMultiplier: questMult);
    }

    private static LooseLootSettings ResolveLooseLoot(
        KeysInLootConfig raw,
        CustomPresetConfig? custom,
        LooseLootSettings fallback,
        ISptLogger<ConfigProvider>? logger)
    {
        string looseMultField = raw.LooseKeyMultiplier.HasValue ? "looseKeyMultiplier" : "custom.looseKeyMultiplier";
        string maxLooseProbField = raw.MaxLooseKeyProbability.HasValue ? "maxLooseKeyProbability" : "custom.maxLooseKeyProbability";

        return new LooseLootSettings(
            EnableLooseKeyBoost: raw.EnableLooseKeyBoost ?? custom?.EnableLooseKeyBoost ?? fallback.EnableLooseKeyBoost,
            LooseKeyMultiplier: SanitizeNonNegative(
                raw.LooseKeyMultiplier ?? custom?.LooseKeyMultiplier ?? fallback.LooseKeyMultiplier,
                fallback.LooseKeyMultiplier,
                looseMultField,
                logger),
            MaxLooseKeyProbability: SanitizeRange(
                raw.MaxLooseKeyProbability ?? custom?.MaxLooseKeyProbability ?? fallback.MaxLooseKeyProbability,
                fallback.MaxLooseKeyProbability,
                min: BalanceConstants.MinLooseSaturationCeiling,
                max: BalanceConstants.MaxLooseSaturationCeiling,
                fieldName: maxLooseProbField,
                logger: logger,
                decimalPercentHint: "use a decimal like 0.15 for 15%, not a whole-number percentage"));
    }

    private static FrozenDictionary<string, double> ResolveMapMultipliers(
        Dictionary<string, double>? rawMapMultipliers,
        ISptLogger<ConfigProvider>? logger)
    {
        var mapMultipliers = new Dictionary<string, double>(BalanceConstants.DefaultMapMultipliers, StringComparer.OrdinalIgnoreCase);
        if (rawMapMultipliers != null)
        {
            foreach (var (k, v) in rawMapMultipliers)
            {
                if (!string.IsNullOrWhiteSpace(k))
                {
                    mapMultipliers[MapSlugResolver.CanonicalizeMapSlug(k)] = SanitizeNonNegative(
                        v,
                        BalanceConstants.NeutralMultiplier,
                        $"mapMultipliers.{k}",
                        logger);
                }
            }
        }

        return mapMultipliers.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
    }

    private static FrozenDictionary<ContainerFamily, double> ResolveContainerMultipliers(
        Dictionary<string, double>? rawContainerMultipliers,
        ISptLogger<ConfigProvider>? logger)
    {
        var containerMultipliers = new Dictionary<ContainerFamily, double>();
        if (rawContainerMultipliers != null)
        {
            foreach (var (k, v) in rawContainerMultipliers)
            {
                if (TryParseContainerFamily(k, out var fam))
                {
                    containerMultipliers[fam] = SanitizeNonNegative(
                        v,
                        BalanceConstants.NeutralMultiplier,
                        $"containerMultipliers.{k}",
                        logger);
                }
                else
                {
                    logger?.Warning($"[KeysInLoot] Unrecognized containerMultipliers key '{k}' in config.jsonc (expected jacket, duffleBag, deadScav, filingCabinetDrawer, or safe).");
                }
            }
        }

        return containerMultipliers.ToFrozenDictionary();
    }

    private static FrozenDictionary<MongoId, double> ResolveCustomContainerTargets(
        PresetName preset,
        Dictionary<string, double>? rawCustomTargets,
        ISptLogger<ConfigProvider>? logger)
    {
        var customTargets = new Dictionary<MongoId, double>();
        if (preset == PresetName.Custom && rawCustomTargets != null)
        {
            foreach (var (idStr, targetVal) in rawCustomTargets)
            {
                if (TemplateTraversal.TryParseMongoId(idStr, out var cid))
                {
                    if (BalanceConstants.TargetContainersByTemplateId.TryGetValue(cid, out ContainerFamily builtInFamily))
                    {
                        logger?.Warning(
                            $"[KeysInLoot] Ignoring built-in container template '{cid}' ({builtInFamily}) in custom.customContainerTargets; adjust built-in containers via custom.targetKeysPer100Containers or containerMultipliers instead.");
                        continue;
                    }

                    customTargets[cid] = SanitizeNonNegative(
                        targetVal,
                        0.0,
                        $"custom.customContainerTargets.{idStr}",
                        logger);
                }
                else
                {
                    logger?.Warning($"[KeysInLoot] Ignoring malformed MongoId '{idStr}' in custom.customContainerTargets.");
                }
            }
        }

        return customTargets.ToFrozenDictionary();
    }

    private static (FrozenSet<MongoId> ExcludedKeys, FrozenDictionary<MongoId, double> KeyMultipliers) ResolvePerKeyOverrides(
        List<string?>? rawExcludedKeys,
        Dictionary<string, double?>? rawKeyMultipliers,
        ISptLogger<ConfigProvider>? logger)
    {
        var explicitExcluded = new HashSet<MongoId>();
        if (rawExcludedKeys is { Count: > 0 })
        {
            bool warnedNullOrEmpty = false;
            var warnedMalformed = new HashSet<string>(StringComparer.Ordinal);
            var warnedDuplicates = new HashSet<MongoId>();

            foreach (string? rawEntry in rawExcludedKeys)
            {
                if (string.IsNullOrWhiteSpace(rawEntry))
                {
                    if (!warnedNullOrEmpty)
                    {
                        warnedNullOrEmpty = true;
                        logger?.Warning("[KeysInLoot] Ignoring null or empty entry in excludedKeys in config.jsonc.");
                    }

                    continue;
                }

                if (!TemplateTraversal.TryParseMongoId(rawEntry, out MongoId id))
                {
                    if (warnedMalformed.Add(rawEntry))
                    {
                        logger?.Warning(
                            $"[KeysInLoot] Ignoring malformed MongoId '{rawEntry}' in excludedKeys (expected a 24-character hex template ID).");
                    }

                    continue;
                }

                if (!explicitExcluded.Add(id) && warnedDuplicates.Add(id))
                {
                    logger?.Warning(
                        $"[KeysInLoot] Duplicate MongoId '{id}' in excludedKeys in config.jsonc; keeping single exclusion.");
                }
            }
        }

        var foldedZeroExcluded = new HashSet<MongoId>();
        var resolvedMultipliers = new Dictionary<MongoId, double>();
        if (rawKeyMultipliers is { Count: > 0 })
        {
            var seenIds = new HashSet<MongoId>();
            var warnedMalformed = new HashSet<string>(StringComparer.Ordinal);
            var warnedDuplicates = new HashSet<MongoId>();
            var warnedOverlaps = new HashSet<MongoId>();

            foreach (var (rawKey, rawVal) in rawKeyMultipliers)
            {
                if (!TemplateTraversal.TryParseMongoId(rawKey, out MongoId id))
                {
                    if (warnedMalformed.Add(rawKey ?? string.Empty))
                    {
                        logger?.Warning(
                            $"[KeysInLoot] Ignoring malformed MongoId '{rawKey}' in keyMultipliers (expected a 24-character hex template ID).");
                    }

                    continue;
                }

                if (!seenIds.Add(id) && warnedDuplicates.Add(id))
                {
                    logger?.Warning(
                        $"[KeysInLoot] Duplicate MongoId '{id}' in keyMultipliers in config.jsonc; using latest value.");
                }

                if (!rawVal.HasValue)
                {
                    resolvedMultipliers.Remove(id);
                    foldedZeroExcluded.Remove(id);
                    continue;
                }

                double sanitized = SanitizeRange(
                    rawVal.Value,
                    fallback: BalanceConstants.NeutralMultiplier,
                    min: 0.0,
                    max: BalanceConstants.MaxPerKeyMultiplier,
                    fieldName: $"keyMultipliers.{rawKey}",
                    logger: logger);

                if (explicitExcluded.Contains(id))
                {
                    resolvedMultipliers.Remove(id);
                    if (sanitized > 0.0 && warnedOverlaps.Add(id))
                    {
                        logger?.Warning(
                            $"[KeysInLoot] Key '{id}' appears in both excludedKeys and keyMultipliers ({FormatConfigNumber(sanitized)}x); excludedKeys wins and the multiplier is ignored.");
                    }

                    continue;
                }

                if (sanitized <= 0.0)
                {
                    resolvedMultipliers.Remove(id);
                    foldedZeroExcluded.Add(id);
                }
                else
                {
                    foldedZeroExcluded.Remove(id);
                    resolvedMultipliers[id] = sanitized;
                }
            }
        }

        if (foldedZeroExcluded.Count > 0)
        {
            explicitExcluded.UnionWith(foldedZeroExcluded);
        }

        return (explicitExcluded.ToFrozenSet(), resolvedMultipliers.ToFrozenDictionary());
    }

    public static string ReadEmbeddedDefaultConfig() =>
        ReadEmbeddedText(BalanceConstants.EmbeddedDefaultConfigResourceName);

    public static string ReadEmbeddedText(string resourceName)
    {
        Assembly asm = typeof(ConfigLoader).Assembly;
        using Stream? stream = asm.GetManifestResourceStream(resourceName);
        if (stream == null)
        {
            throw new InvalidOperationException($"Missing embedded resource '{resourceName}' in {asm.FullName}.");
        }

        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static void LogCustomExtensionKeys(CustomPresetConfig custom, ISptLogger<ConfigProvider>? logger)
    {
        LogUnknownExtensionKeys(custom.ExtensionData, "config.jsonc 'custom' block", logger);
        LogUnknownExtensionKeys(custom.LevelCurve?.ExtensionData, "config.jsonc 'custom.levelCurve'", logger);
        LogUnknownExtensionKeys(custom.TargetKeysPer100Containers?.ExtensionData, "config.jsonc 'custom.targetKeysPer100Containers'", logger);
        LogItemCountExtensionKeys(custom.JacketsItemCounts, "config.jsonc 'custom.jacketsItemCounts'", logger);
        LogItemCountExtensionKeys(custom.DuffleBagsItemCounts, "config.jsonc 'custom.duffleBagsItemCounts'", logger);
        LogItemCountExtensionKeys(custom.DeadScavsItemCounts, "config.jsonc 'custom.deadScavsItemCounts'", logger);
        if (custom.TierRatios != null)
        {
            LogUnknownExtensionKeys(custom.TierRatios.ExtensionData, "config.jsonc 'custom.tierRatios'", logger);
            LogUnknownExtensionKeys(custom.TierRatios.Key?.ExtensionData, "config.jsonc 'custom.tierRatios.key'", logger);
            LogUnknownExtensionKeys(custom.TierRatios.Keycard?.ExtensionData, "config.jsonc 'custom.tierRatios.keycard'", logger);
            LogUnknownExtensionKeys(custom.TierRatios.SafeKey?.ExtensionData, "config.jsonc 'custom.tierRatios.safeKey'", logger);
            LogUnknownExtensionKeys(custom.TierRatios.SafeKeycard?.ExtensionData, "config.jsonc 'custom.tierRatios.safeKeycard'", logger);
        }
    }

    private static void LogItemCountExtensionKeys(
        List<ItemCountWeight>? list,
        string scopeLabel,
        ISptLogger<ConfigProvider>? logger)
    {
        if (list is not { Count: > 0 } || logger == null)
        {
            return;
        }

        for (int i = 0; i < list.Count; i++)
        {
            LogUnknownExtensionKeys(list[i]?.ExtensionData, $"{scopeLabel}[{i}]", logger);
        }
    }

    private static void TryWriteFileUtf8NoBom(string path, string content, ISptLogger<ConfigProvider>? logger)
    {
        try
        {
            string? dir = System.IO.Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            File.WriteAllText(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch (Exception ex)
        {
            logger?.Warning($"[KeysInLoot] Could not write '{path}': {ex.Message}");
        }
    }

    private static void LogUnknownExtensionKeys(
        Dictionary<string, JsonElement>? extensionData,
        string scopeLabel,
        ISptLogger<ConfigProvider>? logger)
    {
        if (extensionData is not { Count: > 0 } || logger == null)
        {
            return;
        }

        string keysJoined = string.Join(", ", extensionData.Keys.OrderBy(k => k, StringComparer.Ordinal));
        logger.Warning($"[KeysInLoot] Unrecognized setting(s) in {scopeLabel}: [{keysJoined}]. Check spelling against schemas/config.schema.json.");
    }

    private static PresetName ParsePreset(string? rawPreset, ISptLogger<ConfigProvider>? logger)
    {
        string trimmed = rawPreset?.Trim() ?? string.Empty;
        if (string.Equals(trimmed, nameof(PresetName.Hardcore), StringComparison.OrdinalIgnoreCase))
        {
            return PresetName.Hardcore;
        }

        if (string.Equals(trimmed, nameof(PresetName.Balanced), StringComparison.OrdinalIgnoreCase))
        {
            return PresetName.Balanced;
        }

        if (string.Equals(trimmed, nameof(PresetName.Casual), StringComparison.OrdinalIgnoreCase))
        {
            return PresetName.Casual;
        }

        if (string.Equals(trimmed, nameof(PresetName.Maniac), StringComparison.OrdinalIgnoreCase))
        {
            return PresetName.Maniac;
        }

        if (string.Equals(trimmed, nameof(PresetName.Custom), StringComparison.OrdinalIgnoreCase))
        {
            return PresetName.Custom;
        }

        logger?.Warning($"[KeysInLoot] Unknown preset '{rawPreset}' in config.jsonc; falling back to 'Balanced'.");
        return PresetName.Balanced;
    }

    private static LevelCurveSettings ResolveLevelCurve(
        LevelCurveDto? dto,
        LevelCurveSettings fallback,
        ISptLogger<ConfigProvider>? logger)
    {
        if (dto == null)
        {
            return fallback;
        }

        int minL = Math.Max(BalanceConstants.MinPlayerLevel, dto.MinLevel ?? fallback.MinLevel);
        int fullL = Math.Max(minL, dto.FullLevel ?? fallback.FullLevel);
        int maxL = Math.Max(fullL, dto.MaxLevel ?? fallback.MaxLevel);

        return new LevelCurveSettings(
            MinLevel: minL,
            FullLevel: fullL,
            MaxLevel: maxL,
            RareAtMin: SanitizeNonNegative(dto.RareAtMin ?? fallback.RareAtMin, fallback.RareAtMin, "custom.levelCurve.rareAtMin", logger),
            SuperRareAtMin: SanitizeNonNegative(dto.SuperRareAtMin ?? fallback.SuperRareAtMin, fallback.SuperRareAtMin, "custom.levelCurve.superRareAtMin", logger),
            UltraRareAtMin: SanitizeNonNegative(dto.UltraRareAtMin ?? fallback.UltraRareAtMin, fallback.UltraRareAtMin, "custom.levelCurve.ultraRareAtMin", logger),
            KeycardAtMin: SanitizeNonNegative(dto.KeycardAtMin ?? fallback.KeycardAtMin, fallback.KeycardAtMin, "custom.levelCurve.keycardAtMin", logger),
            HighTierAtMax: SanitizeNonNegative(dto.HighTierAtMax ?? fallback.HighTierAtMax, fallback.HighTierAtMax, "custom.levelCurve.highTierAtMax", logger));
    }

    private static TargetKeysPer100Settings ResolveTargets(
        TargetKeysPer100Dto? dto,
        TargetKeysPer100Settings fallback,
        ISptLogger<ConfigProvider>? logger)
    {
        if (dto == null)
        {
            return fallback;
        }

        return new TargetKeysPer100Settings(
            Jacket: SanitizeNonNegative(dto.Jacket ?? fallback.Jacket, fallback.Jacket, "custom.targetKeysPer100Containers.jacket", logger),
            DuffleBag: SanitizeNonNegative(dto.DuffleBag ?? fallback.DuffleBag, fallback.DuffleBag, "custom.targetKeysPer100Containers.duffleBag", logger),
            DeadScav: SanitizeNonNegative(dto.DeadScav ?? fallback.DeadScav, fallback.DeadScav, "custom.targetKeysPer100Containers.deadScav", logger),
            FilingCabinetDrawer: SanitizeNonNegative(dto.FilingCabinetDrawer ?? fallback.FilingCabinetDrawer, fallback.FilingCabinetDrawer, "custom.targetKeysPer100Containers.filingCabinetDrawer", logger),
            Safe: SanitizeNonNegative(dto.Safe ?? fallback.Safe, fallback.Safe, "custom.targetKeysPer100Containers.safe", logger));
    }

    private static TierRatiosSettings ResolveTierRatios(
        TierRatiosDto? dto,
        TierRatiosSettings fallback,
        ISptLogger<ConfigProvider>? logger)
    {
        if (dto == null)
        {
            return fallback;
        }

        return new TierRatiosSettings(
            Key: ResolveRarityWeights(dto.Key, fallback.Key, "custom.tierRatios.key", logger),
            Keycard: ResolveRarityWeights(dto.Keycard, fallback.Keycard, "custom.tierRatios.keycard", logger),
            SafeKey: ResolveRarityWeights(dto.SafeKey, fallback.SafeKey, "custom.tierRatios.safeKey", logger),
            SafeKeycard: ResolveRarityWeights(dto.SafeKeycard, fallback.SafeKeycard, "custom.tierRatios.safeKeycard", logger));
    }

    private static RarityWeightsSettings ResolveRarityWeights(
        RarityWeightsDto? dto,
        RarityWeightsSettings fallback,
        string scopePrefix,
        ISptLogger<ConfigProvider>? logger)
    {
        if (dto == null)
        {
            return fallback;
        }

        return new RarityWeightsSettings(
            NotExist: SanitizeNonNegative(dto.NotExist ?? fallback.NotExist, fallback.NotExist, $"{scopePrefix}.notExist", logger),
            Common: SanitizeNonNegative(dto.Common ?? fallback.Common, fallback.Common, $"{scopePrefix}.common", logger),
            Rare: SanitizeNonNegative(dto.Rare ?? fallback.Rare, fallback.Rare, $"{scopePrefix}.rare", logger),
            SuperRare: SanitizeNonNegative(dto.SuperRare ?? fallback.SuperRare, fallback.SuperRare, $"{scopePrefix}.superRare", logger),
            UltraRare: SanitizeNonNegative(dto.UltraRare ?? fallback.UltraRare, fallback.UltraRare, $"{scopePrefix}.ultraRare", logger));
    }

    private static List<ItemCountWeight>? SanitizeItemCounts(List<ItemCountWeight>? rawList)
    {
        if (rawList is not { Count: > 0 })
        {
            return null;
        }

        var valid = new List<ItemCountWeight>(rawList.Count);
        double probSum = 0.0;
        foreach (var entry in rawList)
        {
            if (entry == null
                || float.IsNaN(entry.RelativeProbability)
                || float.IsInfinity(entry.RelativeProbability)
                || entry.RelativeProbability < 0f)
            {
                continue;
            }

            int count = Math.Max(0, entry.Count);
            valid.Add(new ItemCountWeight(count, entry.RelativeProbability));
            probSum += entry.RelativeProbability;
        }

        return (valid.Count > 0 && probSum > 0.0) ? valid : null;
    }

    private static bool TryParseContainerFamily(string? key, out ContainerFamily family)
    {
        switch (key?.Trim().ToLowerInvariant())
        {
            case "jacket":
            case "jackets":
                family = ContainerFamily.Jacket;
                return true;
            case "dufflebag":
            case "dufflebags":
            case "duffle":
                family = ContainerFamily.DuffleBag;
                return true;
            case "deadscav":
            case "deadscavs":
                family = ContainerFamily.DeadScav;
                return true;
            case "filingcabinetdrawer":
            case "filingcabinet":
            case "drawer":
            case "drawers":
                family = ContainerFamily.FilingCabinetDrawer;
                return true;
            case "safe":
            case "safes":
                family = ContainerFamily.Safe;
                return true;
            default:
                family = ContainerFamily.Custom;
                return false;
        }
    }

    private static void LogCustomSection3Overrides(
        KeysInLootConfig raw,
        ISptLogger<ConfigProvider>? logger)
    {
        if (logger == null)
        {
            return;
        }

        var overrides = new List<string>(11);
        if (raw.EnableLevelScaling.HasValue) overrides.Add("enableLevelScaling");
        if (raw.EnableHomeMapBoost.HasValue) overrides.Add("enableHomeMapBoost");
        if (raw.HomeMapBoostMultiplier.HasValue) overrides.Add("homeMapBoostMultiplier");
        if (raw.EnableOwnedKeyDampening.HasValue) overrides.Add("enableOwnedKeyDampening");
        if (raw.OwnedKeyMultiplier.HasValue) overrides.Add("ownedKeyMultiplier");
        if (raw.ExemptKeycardsAndLimitedKeys.HasValue) overrides.Add("exemptKeycardsAndLimitedKeys");
        if (raw.EnableQuestKeyBoost.HasValue) overrides.Add("enableQuestKeyBoost");
        if (raw.QuestKeyBoostMultiplier.HasValue) overrides.Add("questKeyBoostMultiplier");
        if (raw.EnableLooseKeyBoost.HasValue) overrides.Add("enableLooseKeyBoost");
        if (raw.LooseKeyMultiplier.HasValue) overrides.Add("looseKeyMultiplier");
        if (raw.MaxLooseKeyProbability.HasValue) overrides.Add("maxLooseKeyProbability");

        if (overrides.Count > 0)
        {
            logger.Warning(
                $"[KeysInLoot] Preset is 'Custom', but top-level Section 3 setting(s) [{string.Join(", ", overrides)}] are non-null and override matching 'custom.*' values. Set them to null in Section 3 to use your 'custom' block values.");
        }
    }

    private static int ClampInt(
        int value,
        int min,
        int max,
        string fieldName,
        ISptLogger<ConfigProvider>? logger)
    {
        int clamped = Math.Clamp(value, min, max);
        if (clamped != value)
        {
            logger?.Warning(
                $"[KeysInLoot] '{fieldName}' ({value.ToString(CultureInfo.InvariantCulture)}) in config.jsonc is outside [{min.ToString(CultureInfo.InvariantCulture)}..{max.ToString(CultureInfo.InvariantCulture)}] and was clamped to {clamped.ToString(CultureInfo.InvariantCulture)}.");
        }

        return clamped;
    }

    private static double SanitizeNonNegative(
        double value,
        double fallback,
        string fieldName,
        ISptLogger<ConfigProvider>? logger) =>
        SanitizeFinite(value, fallback, min: 0.0, fieldName: fieldName, logger: logger);

    private static double SanitizeFinite(
        double value,
        double fallback,
        double min,
        string fieldName,
        ISptLogger<ConfigProvider>? logger)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            double resolved = Math.Max(min, fallback);
            logger?.Warning(
                $"[KeysInLoot] Invalid non-finite value for '{fieldName}' in config.jsonc; using {FormatConfigNumber(resolved)}.");
            return resolved;
        }

        if (value < min)
        {
            logger?.Warning(
                $"[KeysInLoot] '{fieldName}' ({FormatConfigNumber(value)}) in config.jsonc is below minimum {FormatConfigNumber(min)} and was clamped to {FormatConfigNumber(min)}.");
            return min;
        }

        return value;
    }

    private static double SanitizeRange(
        double value,
        double fallback,
        double min,
        double max,
        string fieldName,
        ISptLogger<ConfigProvider>? logger,
        string? decimalPercentHint = null)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            double resolved = Math.Clamp(fallback, min, max);
            logger?.Warning(
                $"[KeysInLoot] Invalid non-finite value for '{fieldName}' in config.jsonc; using {FormatConfigNumber(resolved)}.");
            return resolved;
        }

        if (value < min || value > max)
        {
            double clamped = Math.Clamp(value, min, max);
            string hintSuffix = decimalPercentHint != null && value > BalanceConstants.NeutralMultiplier
                ? $" ({decimalPercentHint})"
                : string.Empty;
            logger?.Warning(
                $"[KeysInLoot] '{fieldName}' ({FormatConfigNumber(value)}) in config.jsonc is outside [{FormatConfigNumber(min)}..{FormatConfigNumber(max)}] and was clamped to {FormatConfigNumber(clamped)}{hintSuffix}.");
            return clamped;
        }

        return value;
    }

    private static string FormatConfigNumber(double value) =>
        value.ToString("0.0###", CultureInfo.InvariantCulture);
}
