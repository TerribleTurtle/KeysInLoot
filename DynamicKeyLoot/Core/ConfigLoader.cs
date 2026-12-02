using System.Collections.Frozen;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Models.Common;

namespace DynamicKeyLoot.Core;

public interface IConfigProvider
{
    ResolvedSettings Settings { get; }
    string ModDirectory { get; }
}

/// <summary>
/// Loads, validates, and resolves <c>config.jsonc</c> (<c>configVersion: 4</c>), writing the embedded default
/// only when <c>config.jsonc</c> is missing, leaving malformed or unsupported files untouched on disk while
/// falling back to in-memory <c>Balanced</c> defaults, and warning on unrecognized <c>[JsonExtensionData]</c> keys.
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
                $"[DynamicKeyLoot] Unhandled error initializing ConfigProvider ({ex.Message}); falling back to default Balanced settings.");
            Settings = ConfigLoader.Resolve(new DynamicKeyLootConfig(), logger);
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
    public static readonly JsonSerializerOptions JsoncOptions = new()
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        PropertyNameCaseInsensitive = false
    };

    public static ResolvedSettings Load(
        string modDirectory,
        ISptLogger<ConfigProvider>? logger = null)
    {
        string configPath = System.IO.Path.Combine(modDirectory, "config.jsonc");
        string defaultText = ReadEmbeddedDefaultConfig();

        if (!File.Exists(configPath))
        {
            TryWriteFileUtf8NoBom(configPath, defaultText, logger);
            return LoadDefault(defaultText, logger);
        }

        string existingText;
        try
        {
            existingText = File.ReadAllText(configPath, Encoding.UTF8);
        }
        catch (Exception ex)
        {
            logger?.Error($"[DynamicKeyLoot] Failed reading '{configPath}': {ex.Message}. Falling back to embedded default config.");
            return LoadDefault(defaultText, logger);
        }

        DynamicKeyLootConfig? parsed;
        try
        {
            parsed = JsonSerializer.Deserialize<DynamicKeyLootConfig>(existingText, JsoncOptions);
        }
        catch (Exception ex)
        {
            logger?.Warning(
                $"[DynamicKeyLoot] Malformed or invalid config.jsonc ({ex.Message}); leaving file untouched and using default Balanced settings.");
            return LoadDefault(defaultText, logger);
        }

        if (parsed == null || parsed.ConfigVersion != BalanceConstants.CurrentConfigVersion)
        {
            string verDesc = parsed?.ConfigVersion?.ToString(CultureInfo.InvariantCulture) ?? "missing";
            logger?.Warning(
                $"[DynamicKeyLoot] Unsupported or missing configVersion ({verDesc}, expected {BalanceConstants.CurrentConfigVersion}) in config.jsonc; leaving file untouched and using default Balanced settings. Delete or rename config.jsonc and restart the server to generate a fresh v{BalanceConstants.CurrentConfigVersion} file.");
            return LoadDefault(defaultText, logger);
        }

        return Resolve(parsed, logger);
    }

    public static ResolvedSettings Resolve(DynamicKeyLootConfig raw, ISptLogger<ConfigProvider>? logger = null)
    {
        LogUnknownExtensionKeys(raw.ExtensionData, "root config.jsonc", logger);
        if (raw.Custom != null)
        {
            LogCustomExtensionKeys(raw.Custom, logger);
        }

        PresetName preset = ParsePreset(raw.Preset, logger);
        PresetDefinition baseDef = BalanceConstants.GetPresetDefinition(preset);
        CustomPresetConfig? custom = preset == PresetName.Custom ? (raw.Custom ?? new CustomPresetConfig()) : null;

        double spawnMult = SanitizeNonNegative(raw.SpawnWeightMultiplier, BalanceConstants.DefaultSpawnWeightMultiplier);
        double maxCombined = SanitizeFinite(
            raw.MaxCombinedKeyMultiplier,
            BalanceConstants.DefaultMaxCombinedKeyMultiplier,
            min: BalanceConstants.MinMaxCombinedKeyMultiplier);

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
            Distribution: ResolveContainerDistribution(preset, custom, baseDef.Distribution),
            SmartRules: ResolveSmartRules(raw, custom, baseDef.SmartRules),
            LooseLoot: ResolveLooseLoot(raw, custom, baseDef.LooseLoot),
            TargetKeysPer100: ResolveTargets(custom?.TargetKeysPer100Containers, baseDef.TargetKeysPer100),
            TierRatios: ResolveTierRatios(custom?.TierRatios, baseDef.TierRatios),
            MapMultipliers: ResolveMapMultipliers(raw.MapMultipliers),
            ContainerMultipliers: ResolveContainerMultipliers(raw.ContainerMultipliers, logger),
            CustomContainerTargets: ResolveCustomContainerTargets(preset, custom?.CustomContainerTargets, logger));
    }

    private static ContainerDistributionSettings ResolveContainerDistribution(
        PresetName preset,
        CustomPresetConfig? custom,
        ContainerDistributionSettings fallback)
    {
        bool overrideDist = custom?.OverrideLootDistribution ?? fallback.OverrideLootDistribution;
        int minH = Math.Clamp(
            custom?.MinCellsH ?? fallback.MinCellsH,
            BalanceConstants.MinContainerGridCells,
            BalanceConstants.MaxContainerGridCells);
        int minV = Math.Clamp(
            custom?.MinCellsV ?? fallback.MinCellsV,
            BalanceConstants.MinContainerGridCells,
            BalanceConstants.MaxContainerGridCells);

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
        DynamicKeyLootConfig raw,
        CustomPresetConfig? custom,
        SmartRulesSettings fallback)
    {
        bool enableLevel = raw.EnableLevelScaling ?? custom?.EnableLevelScaling ?? fallback.EnableLevelScaling;
        LevelCurveSettings levelCurve = ResolveLevelCurve(custom?.LevelCurve, fallback.LevelCurve);

        bool enableHome = raw.EnableHomeMapBoost ?? custom?.EnableHomeMapBoost ?? fallback.EnableHomeMapBoost;
        double homeMult = SanitizeFinite(
            raw.HomeMapBoostMultiplier ?? custom?.HomeMapBoostMultiplier ?? fallback.HomeMapBoostMultiplier,
            fallback.HomeMapBoostMultiplier,
            min: BalanceConstants.NeutralMultiplier);

        double? explicitOwnedMult = raw.OwnedKeyMultiplier ?? custom?.OwnedKeyMultiplier;
        double ownedMult = Math.Clamp(
            SanitizeNonNegative(explicitOwnedMult ?? fallback.OwnedKeyMultiplier, fallback.OwnedKeyMultiplier),
            0.0,
            BalanceConstants.NeutralMultiplier);

        // When enableOwnedKeyDampening is null and ownedKeyMultiplier is explicitly < 1.0, auto-enable dampening.
        bool enableOwned = raw.EnableOwnedKeyDampening
                           ?? custom?.EnableOwnedKeyDampening
                           ?? (explicitOwnedMult.HasValue && ownedMult < BalanceConstants.NeutralMultiplier
                               ? true
                               : fallback.EnableOwnedKeyDampening);
        bool exemptJackpots = raw.ExemptJackpotKeysFromDampening
                              ?? custom?.ExemptJackpotKeysFromDampening
                              ?? fallback.ExemptJackpotKeysFromDampening;

        bool enableQuest = raw.EnableQuestKeyBoost ?? custom?.EnableQuestKeyBoost ?? fallback.EnableQuestKeyBoost;
        double questMult = SanitizeFinite(
            raw.QuestKeyBoostMultiplier ?? custom?.QuestKeyBoostMultiplier ?? fallback.QuestKeyBoostMultiplier,
            fallback.QuestKeyBoostMultiplier,
            min: BalanceConstants.NeutralMultiplier);

        return new SmartRulesSettings(
            EnableLevelScaling: enableLevel,
            LevelCurve: levelCurve,
            EnableHomeMapBoost: enableHome,
            HomeMapBoostMultiplier: homeMult,
            EnableOwnedKeyDampening: enableOwned,
            OwnedKeyMultiplier: ownedMult,
            ExemptJackpotKeysFromDampening: exemptJackpots,
            EnableQuestKeyBoost: enableQuest,
            QuestKeyBoostMultiplier: questMult);
    }

    private static LooseLootSettings ResolveLooseLoot(
        DynamicKeyLootConfig raw,
        CustomPresetConfig? custom,
        LooseLootSettings fallback) =>
        new(
            EnableLooseKeyBoost: raw.EnableLooseKeyBoost ?? custom?.EnableLooseKeyBoost ?? fallback.EnableLooseKeyBoost,
            LooseKeyMultiplier: SanitizeNonNegative(
                raw.LooseKeyMultiplier ?? custom?.LooseKeyMultiplier ?? fallback.LooseKeyMultiplier,
                fallback.LooseKeyMultiplier),
            MaxLooseKeyProbability: Math.Clamp(
                SanitizeNonNegative(
                    raw.MaxLooseKeyProbability ?? custom?.MaxLooseKeyProbability ?? fallback.MaxLooseKeyProbability,
                    fallback.MaxLooseKeyProbability),
                BalanceConstants.MinLooseSaturationCeiling,
                BalanceConstants.MaxLooseSaturationCeiling));

    private static FrozenDictionary<string, double> ResolveMapMultipliers(Dictionary<string, double>? rawMapMultipliers)
    {
        var mapMultipliers = new Dictionary<string, double>(BalanceConstants.DefaultMapMultipliers, StringComparer.OrdinalIgnoreCase);
        if (rawMapMultipliers != null)
        {
            foreach (var (k, v) in rawMapMultipliers)
            {
                if (!string.IsNullOrWhiteSpace(k))
                {
                    mapMultipliers[MapSlugResolver.CanonicalizeMapSlug(k)] = SanitizeNonNegative(v, BalanceConstants.NeutralMultiplier);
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
                    containerMultipliers[fam] = SanitizeNonNegative(v, BalanceConstants.NeutralMultiplier);
                }
                else
                {
                    logger?.Warning($"[DynamicKeyLoot] Unrecognized containerMultipliers key '{k}' in config.jsonc (expected jacket, duffleBag, deadScav, filingCabinetDrawer, or safe).");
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
                            $"[DynamicKeyLoot] Ignoring built-in container template '{cid}' ({builtInFamily}) in custom.customContainerTargets; adjust built-in containers via custom.targetKeysPer100Containers or containerMultipliers instead.");
                        continue;
                    }

                    customTargets[cid] = SanitizeNonNegative(targetVal, 0.0);
                }
                else
                {
                    logger?.Warning($"[DynamicKeyLoot] Ignoring malformed MongoId '{idStr}' in custom.customContainerTargets.");
                }
            }
        }

        return customTargets.ToFrozenDictionary();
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

    private static ResolvedSettings LoadDefault(string defaultText, ISptLogger<ConfigProvider>? logger)
    {
        var raw = JsonSerializer.Deserialize<DynamicKeyLootConfig>(defaultText, JsoncOptions)
                  ?? new DynamicKeyLootConfig();
        return Resolve(raw, logger);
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
            logger?.Warning($"[DynamicKeyLoot] Could not write '{path}': {ex.Message}");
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
        logger.Warning($"[DynamicKeyLoot] Unrecognized setting(s) in {scopeLabel}: [{keysJoined}]. Check spelling against schemas/config.schema.json.");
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

        if (string.Equals(trimmed, nameof(PresetName.Custom), StringComparison.OrdinalIgnoreCase))
        {
            return PresetName.Custom;
        }

        logger?.Warning($"[DynamicKeyLoot] Unknown preset '{rawPreset}' in config.jsonc; falling back to 'Balanced'.");
        return PresetName.Balanced;
    }

    private static LevelCurveSettings ResolveLevelCurve(LevelCurveDto? dto, LevelCurveSettings fallback)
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
            RareAtMin: SanitizeNonNegative(dto.RareAtMin ?? fallback.RareAtMin, fallback.RareAtMin),
            SuperRareAtMin: SanitizeNonNegative(dto.SuperRareAtMin ?? fallback.SuperRareAtMin, fallback.SuperRareAtMin),
            ApexAtMin: SanitizeNonNegative(dto.ApexAtMin ?? fallback.ApexAtMin, fallback.ApexAtMin),
            KeycardAtMin: SanitizeNonNegative(dto.KeycardAtMin ?? fallback.KeycardAtMin, fallback.KeycardAtMin),
            HighTierAtMax: SanitizeNonNegative(dto.HighTierAtMax ?? fallback.HighTierAtMax, fallback.HighTierAtMax));
    }

    private static TargetKeysPer100Settings ResolveTargets(TargetKeysPer100Dto? dto, TargetKeysPer100Settings fallback)
    {
        if (dto == null)
        {
            return fallback;
        }

        return new TargetKeysPer100Settings(
            Jacket: SanitizeNonNegative(dto.Jacket ?? fallback.Jacket, fallback.Jacket),
            DuffleBag: SanitizeNonNegative(dto.DuffleBag ?? fallback.DuffleBag, fallback.DuffleBag),
            DeadScav: SanitizeNonNegative(dto.DeadScav ?? fallback.DeadScav, fallback.DeadScav),
            FilingCabinetDrawer: SanitizeNonNegative(dto.FilingCabinetDrawer ?? fallback.FilingCabinetDrawer, fallback.FilingCabinetDrawer),
            Safe: SanitizeNonNegative(dto.Safe ?? fallback.Safe, fallback.Safe));
    }

    private static TierRatiosSettings ResolveTierRatios(TierRatiosDto? dto, TierRatiosSettings fallback)
    {
        if (dto == null)
        {
            return fallback;
        }

        return new TierRatiosSettings(
            Key: ResolveRarityWeights(dto.Key, fallback.Key),
            Keycard: ResolveRarityWeights(dto.Keycard, fallback.Keycard),
            SafeKey: ResolveRarityWeights(dto.SafeKey, fallback.SafeKey),
            SafeKeycard: ResolveRarityWeights(dto.SafeKeycard, fallback.SafeKeycard));
    }

    private static RarityWeightsSettings ResolveRarityWeights(RarityWeightsDto? dto, RarityWeightsSettings fallback)
    {
        if (dto == null)
        {
            return fallback;
        }

        return new RarityWeightsSettings(
            NotExist: SanitizeNonNegative(dto.NotExist ?? fallback.NotExist, fallback.NotExist),
            Common: SanitizeNonNegative(dto.Common ?? fallback.Common, fallback.Common),
            Rare: SanitizeNonNegative(dto.Rare ?? fallback.Rare, fallback.Rare),
            SuperRare: SanitizeNonNegative(dto.SuperRare ?? fallback.SuperRare, fallback.SuperRare),
            Apex: SanitizeNonNegative(dto.Apex ?? fallback.Apex, fallback.Apex));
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

    private static double SanitizeNonNegative(double value, double fallback) =>
        SanitizeFinite(value, fallback, min: 0.0);

    private static double SanitizeFinite(double value, double fallback, double min)
    {
        if (double.IsNaN(value) || double.IsInfinity(value))
        {
            return Math.Max(min, fallback);
        }

        return Math.Max(min, value);
    }
}
