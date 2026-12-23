using System.Collections.Frozen;
using SPTarkov.Common.Models.Logging;
using SPTarkov.Server.Core.Models.Common;

namespace KeysInLoot.Core;

public static partial class ConfigLoader
{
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

    internal static ContainerDistributionSettings ResolveDistributionPreview(
        string? rawPreset,
        CustomPresetConfig? custom)
    {
        PresetName preset = ParsePreset(rawPreset, logger: null);
        PresetDefinition baseDef = BalanceConstants.GetPresetDefinition(preset);
        return ResolveContainerDistribution(
            preset,
            preset == PresetName.Custom ? (custom ?? new CustomPresetConfig()) : null,
            baseDef.Distribution,
            logger: null);
    }

    internal static PresetDefinition ResolveEffectivePresetDefaults(
        string? rawPreset,
        CustomPresetConfig? custom)
    {
        PresetName preset = ParsePreset(rawPreset, logger: null);
        PresetDefinition baseDef = BalanceConstants.GetPresetDefinition(preset);
        if (preset != PresetName.Custom || custom == null)
        {
            return baseDef;
        }

        var emptyOverrides = new KeysInLootConfig { Preset = nameof(PresetName.Custom), Custom = custom };
        return new PresetDefinition(
            Name: PresetName.Custom,
            Distribution: ResolveContainerDistribution(PresetName.Custom, custom, baseDef.Distribution, logger: null),
            SmartRules: ResolveSmartRules(emptyOverrides, custom, baseDef.SmartRules, logger: null),
            LooseLoot: ResolveLooseLoot(emptyOverrides, custom, baseDef.LooseLoot, logger: null),
            TargetKeysPer100: ResolveTargets(custom.TargetKeysPer100Containers, baseDef.TargetKeysPer100, logger: null),
            TierRatios: ResolveTierRatios(custom.TierRatios, baseDef.TierRatios, logger: null));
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
}
