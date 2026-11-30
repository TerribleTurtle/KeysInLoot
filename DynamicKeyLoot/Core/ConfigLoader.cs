using System.Collections.Frozen;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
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
/// Loads, validates, migrates, and resolves <c>config.jsonc</c> (<c>configVersion: 4</c>),
/// preserving non-clobbering <c>config.v{N}.backup.jsonc</c> backups when older versions are detected
/// and logging explicit warnings on unrecognized <c>[JsonExtensionData]</c> keys.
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
            Settings = ConfigLoader.LoadOrMigrate(ModDirectory, logger);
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
    private static readonly Regex DefaultEnabledTrueRegex = new(@"(""enabled""\s*:\s*)true\b", RegexOptions.Compiled);

    public static readonly JsonSerializerOptions JsoncOptions = new()
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        PropertyNameCaseInsensitive = false
    };

    public static ResolvedSettings LoadOrMigrate(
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

        int? detectedVersion = TryDetectConfigVersion(existingText, out bool validJson, out bool wasExplicitlyDisabled);
        if (!validJson)
        {
            string backupName = CreateNonClobberingBackup(modDirectory, configPath, "corrupt", logger);
            TryWriteFileUtf8NoBom(configPath, defaultText, logger);
            logger?.Warning($"[DynamicKeyLoot] Malformed JSONC in config.jsonc; backed up to '{backupName}' and wrote fresh v{BalanceConstants.CurrentConfigVersion} config.");
            return LoadDefault(defaultText, logger);
        }

        if (detectedVersion != BalanceConstants.CurrentConfigVersion)
        {
            string verLabel = detectedVersion.HasValue ? $"v{detectedVersion.Value}" : "vlegacy";
            string backupName = CreateNonClobberingBackup(modDirectory, configPath, verLabel, logger);
            string migratedText = wasExplicitlyDisabled
                ? DefaultEnabledTrueRegex.Replace(defaultText, "${1}false", count: 1)
                : defaultText;
            TryWriteFileUtf8NoBom(configPath, migratedText, logger);

            bool isNewerUnsupported = detectedVersion.HasValue && detectedVersion.Value > BalanceConstants.CurrentConfigVersion;
            string disabledSuffix = wasExplicitlyDisabled ? " (preserved enabled: false)" : string.Empty;
            if (isNewerUnsupported)
            {
                logger?.Warning(
                    $"[DynamicKeyLoot] Detected newer/unsupported configVersion ({verLabel}, expected v{BalanceConstants.CurrentConfigVersion}); backed up to '{backupName}' and wrote fresh configVersion {BalanceConstants.CurrentConfigVersion} (Balanced preset){disabledSuffix}.");
            }
            else
            {
                logger?.Warning(
                    $"[DynamicKeyLoot] Detected legacy config ({verLabel}); backed up to '{backupName}' and migrated to fresh configVersion {BalanceConstants.CurrentConfigVersion} (Balanced preset){disabledSuffix}.");
            }

            ResolvedSettings migratedSettings = LoadDefault(migratedText, logger);
            return wasExplicitlyDisabled ? migratedSettings with { Enabled = false } : migratedSettings;
        }

        try
        {
            var parsed = JsonSerializer.Deserialize<DynamicKeyLootConfig>(existingText, JsoncOptions)
                         ?? new DynamicKeyLootConfig();
            return Resolve(parsed, logger);
        }
        catch (Exception ex)
        {
            string backupName = CreateNonClobberingBackup(modDirectory, configPath, $"v{BalanceConstants.CurrentConfigVersion}-invalid", logger);
            TryWriteFileUtf8NoBom(configPath, defaultText, logger);
            logger?.Warning($"[DynamicKeyLoot] Invalid field type in config.jsonc ({ex.Message}); backed up to '{backupName}' and restored defaults.");
            return LoadDefault(defaultText, logger);
        }
    }

    public static ResolvedSettings Resolve(DynamicKeyLootConfig raw, ISptLogger<ConfigProvider>? logger = null)
    {
        LogUnknownExtensionKeys(raw.ExtensionData, "root config.jsonc", logger);
        if (raw.Custom != null)
        {
            LogCustomExtensionKeys(raw.Custom, logger);
        }

        bool enabled = raw.Enabled;
        if (string.Equals(raw.Preset?.Trim(), "Disabled", StringComparison.OrdinalIgnoreCase))
        {
            enabled = false;
        }

        PresetName preset = ParsePreset(raw.Preset, logger);
        PresetDefinition baseDef = BalanceConstants.GetPresetDefinition(preset);
        CustomPresetConfig? custom = preset == PresetName.Custom ? (raw.Custom ?? new CustomPresetConfig()) : null;

        double spawnMult = SanitizeNonNegative(raw.SpawnWeightMultiplier, BalanceConstants.DefaultSpawnWeightMultiplier);
        double maxCombined = SanitizeFinite(
            raw.MaxCombinedKeyMultiplier,
            BalanceConstants.DefaultMaxCombinedKeyMultiplier,
            min: BalanceConstants.MinMaxCombinedKeyMultiplier);

        double fleaMult = SanitizeNonNegative(
            raw.FleaPriceMultiplier ?? custom?.FleaPriceMultiplier ?? baseDef.FleaPriceMultiplier,
            baseDef.FleaPriceMultiplier);
        double traderMult = SanitizeNonNegative(
            raw.TraderPriceMultiplier ?? custom?.TraderPriceMultiplier ?? baseDef.TraderPriceMultiplier,
            baseDef.TraderPriceMultiplier);

        bool enableLevel = raw.EnableLevelScaling ?? custom?.EnableLevelScaling ?? baseDef.EnableLevelScaling;
        LevelCurveSettings levelCurve = ResolveLevelCurve(custom?.LevelCurve, baseDef.LevelCurve);

        bool enableHome = raw.EnableHomeMapBoost ?? custom?.EnableHomeMapBoost ?? baseDef.EnableHomeMapBoost;
        double homeMult = SanitizeFinite(
            raw.HomeMapBoostMultiplier ?? custom?.HomeMapBoostMultiplier ?? baseDef.HomeMapBoostMultiplier,
            baseDef.HomeMapBoostMultiplier,
            min: BalanceConstants.NeutralMultiplier);

        double? explicitOwnedMult = raw.OwnedKeyMultiplier ?? custom?.OwnedKeyMultiplier;
        double ownedMult = Math.Clamp(
            SanitizeNonNegative(explicitOwnedMult ?? baseDef.OwnedKeyMultiplier, baseDef.OwnedKeyMultiplier),
            0.0,
            BalanceConstants.NeutralMultiplier);

        // ADR-03 / configV4Contract: if enableOwnedKeyDampening is null and ownedKeyMultiplier is explicitly < 1.0, auto-enable dampening!
        bool enableOwned = raw.EnableOwnedKeyDampening
                           ?? custom?.EnableOwnedKeyDampening
                           ?? (explicitOwnedMult.HasValue && ownedMult < BalanceConstants.NeutralMultiplier
                               ? true
                               : baseDef.EnableOwnedKeyDampening);
        bool exemptJackpots = raw.ExemptJackpotKeysFromDampening
                              ?? custom?.ExemptJackpotKeysFromDampening
                              ?? baseDef.ExemptJackpotKeysFromDampening;

        bool enableQuest = raw.EnableQuestKeyBoost ?? custom?.EnableQuestKeyBoost ?? baseDef.EnableQuestKeyBoost;
        double questMult = SanitizeFinite(
            raw.QuestKeyBoostMultiplier ?? custom?.QuestKeyBoostMultiplier ?? baseDef.QuestKeyBoostMultiplier,
            baseDef.QuestKeyBoostMultiplier,
            min: BalanceConstants.NeutralMultiplier);

        bool enableLoose = raw.EnableLooseKeyBoost ?? custom?.EnableLooseKeyBoost ?? baseDef.EnableLooseKeyBoost;
        double looseMult = SanitizeNonNegative(
            raw.LooseKeyMultiplier ?? custom?.LooseKeyMultiplier ?? baseDef.LooseKeyMultiplier,
            baseDef.LooseKeyMultiplier);
        double maxLooseProb = Math.Clamp(
            SanitizeNonNegative(
                raw.MaxLooseKeyProbability ?? custom?.MaxLooseKeyProbability ?? baseDef.MaxLooseKeyProbability,
                baseDef.MaxLooseKeyProbability),
            BalanceConstants.MinLooseSaturationCeiling,
            BalanceConstants.MaxLooseSaturationCeiling);

        bool overrideDist = custom?.OverrideLootDistribution ?? baseDef.OverrideLootDistribution;
        int minH = Math.Clamp(
            custom?.MinCellsH ?? baseDef.MinCellsH,
            BalanceConstants.MinContainerGridCells,
            BalanceConstants.MaxContainerGridCells);
        int minV = Math.Clamp(
            custom?.MinCellsV ?? baseDef.MinCellsV,
            BalanceConstants.MinContainerGridCells,
            BalanceConstants.MaxContainerGridCells);

        IReadOnlyList<ItemCountWeight>? jacketCounts = preset == PresetName.Custom
            ? SanitizeItemCounts(custom?.JacketsItemCounts)
            : baseDef.JacketsItemCounts;
        IReadOnlyList<ItemCountWeight>? duffleCounts = preset == PresetName.Custom
            ? SanitizeItemCounts(custom?.DuffleBagsItemCounts)
            : baseDef.DuffleBagsItemCounts;
        IReadOnlyList<ItemCountWeight>? deadScavCounts = preset == PresetName.Custom
            ? SanitizeItemCounts(custom?.DeadScavsItemCounts)
            : baseDef.DeadScavsItemCounts;

        bool hasCustomCountOverride = preset == PresetName.Custom
                                      && overrideDist
                                      && (jacketCounts != null || duffleCounts != null || deadScavCounts != null);

        TargetKeysPer100Settings targets = ResolveTargets(custom?.TargetKeysPer100Containers, baseDef.TargetKeysPer100);
        TierRatiosSettings tierRatios = ResolveTierRatios(custom?.TierRatios, baseDef.TierRatios);

        var mapMultipliers = new Dictionary<string, double>(BalanceConstants.DefaultMapMultipliers, StringComparer.OrdinalIgnoreCase);
        if (raw.MapMultipliers != null)
        {
            foreach (var (k, v) in raw.MapMultipliers)
            {
                if (!string.IsNullOrWhiteSpace(k))
                {
                    mapMultipliers[CanonicalizeMapSlug(k)] = SanitizeNonNegative(v, BalanceConstants.NeutralMultiplier);
                }
            }
        }

        var containerMultipliers = new Dictionary<ContainerFamily, double>();
        if (raw.ContainerMultipliers != null)
        {
            foreach (var (k, v) in raw.ContainerMultipliers)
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

        var customTargets = new Dictionary<MongoId, double>();
        if (preset == PresetName.Custom && custom?.CustomContainerTargets != null)
        {
            foreach (var (idStr, targetVal) in custom.CustomContainerTargets)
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

        return new ResolvedSettings(
            Enabled: enabled,
            Preset: preset,
            SpawnWeightMultiplier: spawnMult,
            MaxCombinedKeyMultiplier: maxCombined,
            FleaPriceMultiplier: fleaMult,
            TraderPriceMultiplier: traderMult,
            BanKeysFromFence: raw.BanKeysFromFence,
            OverrideLootDistribution: overrideDist,
            MinCellsH: minH,
            MinCellsV: minV,
            JacketsItemCounts: jacketCounts,
            DuffleBagsItemCounts: duffleCounts,
            DeadScavsItemCounts: deadScavCounts,
            HasUserCustomItemCountOverride: hasCustomCountOverride,
            EnableLevelScaling: enableLevel,
            LevelCurve: levelCurve,
            EnableHomeMapBoost: enableHome,
            HomeMapBoostMultiplier: homeMult,
            EnableOwnedKeyDampening: enableOwned,
            OwnedKeyMultiplier: ownedMult,
            ExemptJackpotKeysFromDampening: exemptJackpots,
            EnableQuestKeyBoost: enableQuest,
            QuestKeyBoostMultiplier: questMult,
            EnableLooseKeyBoost: enableLoose,
            LooseKeyMultiplier: looseMult,
            MaxLooseKeyProbability: maxLooseProb,
            ProtectCappedWorldKeySpawns: raw.ProtectCappedWorldKeySpawns,
            DebugLogs: raw.DebugLogs,
            TargetKeysPer100: targets,
            TierRatios: tierRatios,
            MapMultipliers: mapMultipliers.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase),
            ContainerMultipliers: containerMultipliers.ToFrozenDictionary(),
            CustomContainerTargets: customTargets.ToFrozenDictionary());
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

    private static string CanonicalizeMapSlug(string rawKey)
    {
        string trimmed = rawKey.Trim();
        if (BalanceConstants.MapIdToFriendlySlug.TryGetValue(trimmed, out string? friendlySlug))
        {
            return friendlySlug;
        }

        if (string.Equals(trimmed, "streets_of_tarkov", StringComparison.OrdinalIgnoreCase))
        {
            return "streets";
        }

        return trimmed;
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

    private static int? TryDetectConfigVersion(
        string rawText,
        out bool validJson,
        out bool wasExplicitlyDisabled)
    {
        wasExplicitlyDisabled = false;
        var docOpts = new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };

        try
        {
            using var doc = JsonDocument.Parse(rawText, docOpts);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                validJson = false;
                return null;
            }

            validJson = true;
            if (doc.RootElement.TryGetProperty("enabled", out var enabledEl)
                && enabledEl.ValueKind == JsonValueKind.False)
            {
                wasExplicitlyDisabled = true;
            }
            else if (doc.RootElement.TryGetProperty("preset", out var presetEl)
                     && presetEl.ValueKind == JsonValueKind.String
                     && string.Equals(presetEl.GetString()?.Trim(), "Disabled", StringComparison.OrdinalIgnoreCase))
            {
                wasExplicitlyDisabled = true;
            }

            if (doc.RootElement.TryGetProperty("configVersion", out var verEl)
                && verEl.ValueKind == JsonValueKind.Number
                && verEl.TryGetInt32(out int ver))
            {
                return ver;
            }

            return null;
        }
        catch
        {
            validJson = false;
            return null;
        }
    }

    private static string CreateNonClobberingBackup(
        string modDir,
        string sourceConfigPath,
        string versionLabel,
        ISptLogger<ConfigProvider>? logger)
    {
        string baseName = $"config.{versionLabel}.backup.jsonc";
        string destPath = System.IO.Path.Combine(modDir, baseName);
        if (File.Exists(destPath))
        {
            string stamp = DateTimeOffset.UtcNow.ToString("yyyyMMddHHmmssfff");
            baseName = $"config.{versionLabel}.{stamp}.backup.jsonc";
            destPath = System.IO.Path.Combine(modDir, baseName);
        }

        try
        {
            File.Copy(sourceConfigPath, destPath, overwrite: false);
        }
        catch (Exception ex)
        {
            logger?.Warning($"[DynamicKeyLoot] Could not create config backup '{destPath}': {ex.Message}");
        }

        return baseName;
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

        if (string.Equals(trimmed, nameof(PresetName.Balanced), StringComparison.OrdinalIgnoreCase)
            || string.Equals(trimmed, "Disabled", StringComparison.OrdinalIgnoreCase))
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

    private static IReadOnlyList<ItemCountWeight>? SanitizeItemCounts(List<ItemCountWeight>? rawList)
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
