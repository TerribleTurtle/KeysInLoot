using System.Collections.Frozen;
using System.Text.Json;
using System.Text.Json.Serialization;
using SPTarkov.Server.Core.Models.Common;

namespace KeysInLoot.Core;

public enum PresetName
{
    Hardcore,
    Balanced,
    Casual,
    Maniac,
    Custom
}

public enum KeyKind
{
    Key,
    Keycard
}

public enum KeyRarity
{
    NotExist,
    Common,
    Rare,
    SuperRare,
    UltraRare
}

public enum ContainerFamily
{
    Jacket,
    DuffleBag,
    DeadScav,
    FilingCabinetDrawer,
    Safe,
    Custom
}

public enum WeightPhase
{
    BaseScale = 0,
    MassPreservingSkew = 1,
    PerKeyFilter = 2
}

public readonly record struct LootTarget(
    bool IsLooseLoot,
    ContainerFamily ContainerFamily = ContainerFamily.Custom,
    IReadOnlySet<MongoId>? CappedWorldKeyIds = null);

public sealed record ItemCountWeight(
    [property: JsonPropertyName("count")] int Count,
    [property: JsonPropertyName("relativeProbability")] float RelativeProbability)
{
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

public sealed record LevelCurveSettings(
    int MinLevel,
    int FullLevel,
    int MaxLevel,
    double RareAtMin,
    double SuperRareAtMin,
    double UltraRareAtMin,
    double KeycardAtMin,
    double HighTierAtMax);

public sealed record RarityWeightsSettings(
    double NotExist,
    double Common,
    double Rare,
    double SuperRare,
    double UltraRare)
{
    public double ForRarity(KeyRarity rarity) => rarity switch
    {
        KeyRarity.NotExist => NotExist,
        KeyRarity.Common => Common,
        KeyRarity.Rare => Rare,
        KeyRarity.SuperRare => SuperRare,
        KeyRarity.UltraRare => UltraRare,
        _ => 0.0
    };
}

public sealed record TierRatiosSettings(
    RarityWeightsSettings Key,
    RarityWeightsSettings Keycard,
    RarityWeightsSettings SafeKey,
    RarityWeightsSettings SafeKeycard);

public sealed record TargetKeysPer100Settings(
    double Jacket,
    double DuffleBag,
    double DeadScav,
    double FilingCabinetDrawer,
    double Safe)
{
    public double ForFamily(ContainerFamily family) => family switch
    {
        ContainerFamily.Jacket => Jacket,
        ContainerFamily.DuffleBag => DuffleBag,
        ContainerFamily.DeadScav => DeadScav,
        ContainerFamily.FilingCabinetDrawer => FilingCabinetDrawer,
        ContainerFamily.Safe => Safe,
        _ => 0.0
    };
}

public sealed record EconomySettings(
    bool BanKeysFromFlea = false,
    bool BanKeysFromFence = false);

public sealed record ContainerDistributionSettings(
    bool OverrideLootDistribution,
    int MinCellsH,
    int MinCellsV,
    IReadOnlyList<ItemCountWeight>? JacketsItemCounts,
    IReadOnlyList<ItemCountWeight>? DuffleBagsItemCounts,
    IReadOnlyList<ItemCountWeight>? DeadScavsItemCounts,
    bool HasUserCustomItemCountOverride = false);

public sealed record SmartRulesSettings(
    bool EnableLevelScaling,
    LevelCurveSettings LevelCurve,
    bool EnableHomeMapBoost,
    double HomeMapBoostMultiplier,
    bool EnableOwnedKeyDampening,
    double OwnedKeyMultiplier,
    bool ExemptKeycardsAndLimitedKeys,
    bool EnableQuestKeyBoost,
    double QuestKeyBoostMultiplier);

public sealed record LooseLootSettings(
    bool EnableLooseKeyBoost,
    double LooseKeyMultiplier,
    double MaxLooseKeyProbability);

public sealed record PresetDefinition(
    PresetName Name,
    ContainerDistributionSettings Distribution,
    SmartRulesSettings SmartRules,
    LooseLootSettings LooseLoot,
    TargetKeysPer100Settings TargetKeysPer100,
    TierRatiosSettings TierRatios);

/// <summary>
/// Fully resolved, sanitized, immutable settings snapshot consumed at startup and per raid.
/// </summary>
public sealed record ResolvedSettings(
    bool Enabled,
    PresetName Preset,
    double SpawnWeightMultiplier,
    double MaxCombinedKeyMultiplier,
    bool ProtectCappedWorldKeySpawns,
    bool DebugLogs,
    EconomySettings Economy,
    ContainerDistributionSettings Distribution,
    SmartRulesSettings SmartRules,
    LooseLootSettings LooseLoot,
    TargetKeysPer100Settings TargetKeysPer100,
    TierRatiosSettings TierRatios,
    FrozenDictionary<string, double> MapMultipliers,
    FrozenDictionary<ContainerFamily, double> ContainerMultipliers,
    FrozenDictionary<MongoId, double> CustomContainerTargets,
    FrozenSet<MongoId> ExcludedKeys,
    FrozenDictionary<MongoId, double> KeyMultipliers,
    bool EnableWishlistKeyBoost = false,
    double WishlistKeyBoostMultiplier = BalanceConstants.DefaultWishlistKeyBoostMultiplier,
    bool EnableBadLuckProtection = false,
    int BadLuckGraceRaids = BalanceConstants.DefaultBadLuckGraceRaids,
    double BadLuckStepPerRaid = BalanceConstants.DefaultBadLuckStepPerRaid,
    double BadLuckMaxMultiplier = BalanceConstants.DefaultBadLuckMaxMultiplier,
    bool BadLuckIncludeScavRaids = true,
    bool BadLuckIncludeMarkedAndKeycards = false)
{
    public bool IsKeyExcluded(MongoId keyId) => ExcludedKeys.Contains(keyId);

    public double GetUserKeyMultiplier(MongoId keyId) =>
        ExcludedKeys.Contains(keyId)
            ? 0.0
            : KeyMultipliers.GetValueOrDefault(keyId, BalanceConstants.NeutralMultiplier);
}

// =============================================================================
// JSONC DESERIALIZATION MODELS (configVersion: 4)
// =============================================================================

/// <summary>
/// Shared nullable override fields accepted at both root <c>config.jsonc</c> and inside <c>custom</c>.
/// </summary>
public abstract class KeyLootOverrideOptions
{
    [JsonPropertyName("enableLevelScaling")]
    public bool? EnableLevelScaling { get; set; }

    [JsonPropertyName("enableHomeMapBoost")]
    public bool? EnableHomeMapBoost { get; set; }

    [JsonPropertyName("homeMapBoostMultiplier")]
    public double? HomeMapBoostMultiplier { get; set; }

    [JsonPropertyName("enableOwnedKeyDampening")]
    public bool? EnableOwnedKeyDampening { get; set; }

    [JsonPropertyName("ownedKeyMultiplier")]
    public double? OwnedKeyMultiplier { get; set; }

    [JsonPropertyName("exemptKeycardsAndLimitedKeys")]
    public bool? ExemptKeycardsAndLimitedKeys { get; set; }

    [JsonPropertyName("enableQuestKeyBoost")]
    public bool? EnableQuestKeyBoost { get; set; }

    [JsonPropertyName("questKeyBoostMultiplier")]
    public double? QuestKeyBoostMultiplier { get; set; }

    [JsonPropertyName("enableLooseKeyBoost")]
    public bool? EnableLooseKeyBoost { get; set; }

    [JsonPropertyName("looseKeyMultiplier")]
    public double? LooseKeyMultiplier { get; set; }

    [JsonPropertyName("maxLooseKeyProbability")]
    public double? MaxLooseKeyProbability { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

public sealed class KeysInLootConfig : KeyLootOverrideOptions
{
    [JsonPropertyName("$schema")]
    public string? Schema { get; set; }

    [JsonPropertyName("configVersion")]
    public int? ConfigVersion { get; set; }

    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; } = true;

    [JsonPropertyName("preset")]
    public string Preset { get; set; } = nameof(PresetName.Balanced);

    [JsonPropertyName("spawnWeightMultiplier")]
    public double SpawnWeightMultiplier { get; set; } = BalanceConstants.DefaultSpawnWeightMultiplier;

    [JsonPropertyName("maxCombinedKeyMultiplier")]
    public double MaxCombinedKeyMultiplier { get; set; } = BalanceConstants.DefaultMaxCombinedKeyMultiplier;

    [JsonPropertyName("banKeysFromFlea")]
    public bool BanKeysFromFlea { get; set; }

    [JsonPropertyName("banKeysFromFence")]
    public bool BanKeysFromFence { get; set; }

    [JsonPropertyName("protectCappedWorldKeySpawns")]
    public bool ProtectCappedWorldKeySpawns { get; set; } = true;

    [JsonPropertyName("debugLogs")]
    public bool DebugLogs { get; set; }

    [JsonPropertyName("enableWishlistKeyBoost")]
    public bool EnableWishlistKeyBoost { get; set; }

    [JsonPropertyName("wishlistKeyBoostMultiplier")]
    public double WishlistKeyBoostMultiplier { get; set; } = BalanceConstants.DefaultWishlistKeyBoostMultiplier;

    [JsonPropertyName("enableBadLuckProtection")]
    public bool EnableBadLuckProtection { get; set; }

    [JsonPropertyName("badLuckGraceRaids")]
    public int BadLuckGraceRaids { get; set; } = BalanceConstants.DefaultBadLuckGraceRaids;

    [JsonPropertyName("badLuckStepPerRaid")]
    public double BadLuckStepPerRaid { get; set; } = BalanceConstants.DefaultBadLuckStepPerRaid;

    [JsonPropertyName("badLuckMaxMultiplier")]
    public double BadLuckMaxMultiplier { get; set; } = BalanceConstants.DefaultBadLuckMaxMultiplier;

    [JsonPropertyName("badLuckIncludeScavRaids")]
    public bool BadLuckIncludeScavRaids { get; set; } = true;

    [JsonPropertyName("badLuckIncludeMarkedAndKeycards")]
    public bool BadLuckIncludeMarkedAndKeycards { get; set; }

    [JsonPropertyName("mapMultipliers")]
    public Dictionary<string, double>? MapMultipliers { get; set; }

    [JsonPropertyName("containerMultipliers")]
    public Dictionary<string, double>? ContainerMultipliers { get; set; }

    [JsonPropertyName("excludedKeys")]
    public List<string?>? ExcludedKeys { get; set; }

    [JsonPropertyName("keyMultipliers")]
    public Dictionary<string, double?>? KeyMultipliers { get; set; }

    [JsonPropertyName("custom")]
    public CustomPresetConfig? Custom { get; set; }
}

public sealed class CustomPresetConfig : KeyLootOverrideOptions
{
    [JsonPropertyName("levelCurve")]
    public LevelCurveDto? LevelCurve { get; set; }

    [JsonPropertyName("overrideLootDistribution")]
    public bool? OverrideLootDistribution { get; set; }

    [JsonPropertyName("minCellsH")]
    public int? MinCellsH { get; set; }

    [JsonPropertyName("minCellsV")]
    public int? MinCellsV { get; set; }

    [JsonPropertyName("jacketsItemCounts")]
    public List<ItemCountWeight>? JacketsItemCounts { get; set; }

    [JsonPropertyName("duffleBagsItemCounts")]
    public List<ItemCountWeight>? DuffleBagsItemCounts { get; set; }

    [JsonPropertyName("deadScavsItemCounts")]
    public List<ItemCountWeight>? DeadScavsItemCounts { get; set; }

    [JsonPropertyName("targetKeysPer100Containers")]
    public TargetKeysPer100Dto? TargetKeysPer100Containers { get; set; }

    [JsonPropertyName("tierRatios")]
    public TierRatiosDto? TierRatios { get; set; }

    [JsonPropertyName("customContainerTargets")]
    public Dictionary<string, double>? CustomContainerTargets { get; set; }
}

public sealed class LevelCurveDto
{
    [JsonPropertyName("minLevel")]
    public int? MinLevel { get; set; }

    [JsonPropertyName("fullLevel")]
    public int? FullLevel { get; set; }

    [JsonPropertyName("maxLevel")]
    public int? MaxLevel { get; set; }

    [JsonPropertyName("rareAtMin")]
    public double? RareAtMin { get; set; }

    [JsonPropertyName("superRareAtMin")]
    public double? SuperRareAtMin { get; set; }

    [JsonPropertyName("ultraRareAtMin")]
    public double? UltraRareAtMin { get; set; }

    [JsonPropertyName("keycardAtMin")]
    public double? KeycardAtMin { get; set; }

    [JsonPropertyName("highTierAtMax")]
    public double? HighTierAtMax { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

public sealed class RarityWeightsDto
{
    [JsonPropertyName("notExist")]
    public double? NotExist { get; set; }

    [JsonPropertyName("common")]
    public double? Common { get; set; }

    [JsonPropertyName("rare")]
    public double? Rare { get; set; }

    [JsonPropertyName("superRare")]
    public double? SuperRare { get; set; }

    [JsonPropertyName("ultraRare")]
    public double? UltraRare { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

public sealed class TierRatiosDto
{
    [JsonPropertyName("key")]
    public RarityWeightsDto? Key { get; set; }

    [JsonPropertyName("keycard")]
    public RarityWeightsDto? Keycard { get; set; }

    [JsonPropertyName("safeKey")]
    public RarityWeightsDto? SafeKey { get; set; }

    [JsonPropertyName("safeKeycard")]
    public RarityWeightsDto? SafeKeycard { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

public sealed class TargetKeysPer100Dto
{
    [JsonPropertyName("jacket")]
    public double? Jacket { get; set; }

    [JsonPropertyName("duffleBag")]
    public double? DuffleBag { get; set; }

    [JsonPropertyName("deadScav")]
    public double? DeadScav { get; set; }

    [JsonPropertyName("filingCabinetDrawer")]
    public double? FilingCabinetDrawer { get; set; }

    [JsonPropertyName("safe")]
    public double? Safe { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}
