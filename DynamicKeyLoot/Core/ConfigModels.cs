using System.Collections.Frozen;
using System.Text.Json;
using System.Text.Json.Serialization;
using SPTarkov.Server.Core.Models.Common;

namespace DynamicKeyLoot.Core;

public enum PresetName
{
    Hardcore,
    Balanced,
    Casual,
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
    Apex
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
    ContainerFamily ContainerFamily = ContainerFamily.Custom);

public sealed record ItemCountWeight(
    int Count,
    float RelativeProbability);

public sealed record LevelCurveSettings(
    int MinLevel,
    int FullLevel,
    int MaxLevel,
    double RareAtMin,
    double SuperRareAtMin,
    double ApexAtMin,
    double KeycardAtMin,
    double HighTierAtMax);

public sealed record RarityWeightsSettings(
    double NotExist,
    double Common,
    double Rare,
    double SuperRare,
    double Apex)
{
    public double ForRarity(KeyRarity rarity) => rarity switch
    {
        KeyRarity.NotExist => NotExist,
        KeyRarity.Common => Common,
        KeyRarity.Rare => Rare,
        KeyRarity.SuperRare => SuperRare,
        KeyRarity.Apex => Apex,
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

public sealed record PresetDefinition(
    PresetName Name,
    double FleaPriceMultiplier,
    double TraderPriceMultiplier,
    bool OverrideLootDistribution,
    int MinCellsH,
    int MinCellsV,
    IReadOnlyList<ItemCountWeight>? JacketsItemCounts,
    IReadOnlyList<ItemCountWeight>? DuffleBagsItemCounts,
    IReadOnlyList<ItemCountWeight>? DeadScavsItemCounts,
    bool EnableLevelScaling,
    LevelCurveSettings LevelCurve,
    bool EnableHomeMapBoost,
    double HomeMapBoostMultiplier,
    bool EnableOwnedKeyDampening,
    double OwnedKeyMultiplier,
    bool ExemptJackpotKeysFromDampening,
    bool EnableQuestKeyBoost,
    double QuestKeyBoostMultiplier,
    bool EnableLooseKeyBoost,
    double LooseKeyMultiplier,
    double MaxLooseKeyProbability,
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
    double FleaPriceMultiplier,
    double TraderPriceMultiplier,
    bool BanKeysFromFence,
    bool OverrideLootDistribution,
    int MinCellsH,
    int MinCellsV,
    IReadOnlyList<ItemCountWeight>? JacketsItemCounts,
    IReadOnlyList<ItemCountWeight>? DuffleBagsItemCounts,
    IReadOnlyList<ItemCountWeight>? DeadScavsItemCounts,
    bool HasUserCustomItemCountOverride,
    bool EnableLevelScaling,
    LevelCurveSettings LevelCurve,
    bool EnableHomeMapBoost,
    double HomeMapBoostMultiplier,
    bool EnableOwnedKeyDampening,
    double OwnedKeyMultiplier,
    bool ExemptJackpotKeysFromDampening,
    bool EnableQuestKeyBoost,
    double QuestKeyBoostMultiplier,
    bool EnableLooseKeyBoost,
    double LooseKeyMultiplier,
    double MaxLooseKeyProbability,
    bool ProtectCappedWorldKeySpawns,
    bool DebugLogs,
    TargetKeysPer100Settings TargetKeysPer100,
    TierRatiosSettings TierRatios,
    FrozenDictionary<string, double> MapMultipliers,
    FrozenDictionary<ContainerFamily, double> ContainerMultipliers,
    FrozenDictionary<MongoId, double> CustomContainerTargets);

// =============================================================================
// JSONC DESERIALIZATION MODELS (configVersion: 4)
// =============================================================================

public sealed class DynamicKeyLootConfig
{
    [JsonPropertyName("$schema")]
    public string? Schema { get; set; }

    [JsonPropertyName("configVersion")]
    public int ConfigVersion { get; set; } = BalanceConstants.CurrentConfigVersion;

    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; } = true;

    [JsonPropertyName("preset")]
    public string Preset { get; set; } = nameof(PresetName.Balanced);

    [JsonPropertyName("spawnWeightMultiplier")]
    public double SpawnWeightMultiplier { get; set; } = BalanceConstants.DefaultSpawnWeightMultiplier;

    [JsonPropertyName("maxCombinedKeyMultiplier")]
    public double MaxCombinedKeyMultiplier { get; set; } = BalanceConstants.DefaultMaxCombinedKeyMultiplier;

    [JsonPropertyName("fleaPriceMultiplier")]
    public double? FleaPriceMultiplier { get; set; }

    [JsonPropertyName("traderPriceMultiplier")]
    public double? TraderPriceMultiplier { get; set; }

    [JsonPropertyName("banKeysFromFence")]
    public bool BanKeysFromFence { get; set; }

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

    [JsonPropertyName("exemptJackpotKeysFromDampening")]
    public bool? ExemptJackpotKeysFromDampening { get; set; }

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

    [JsonPropertyName("protectCappedWorldKeySpawns")]
    public bool ProtectCappedWorldKeySpawns { get; set; } = true;

    [JsonPropertyName("debugLogs")]
    public bool DebugLogs { get; set; }

    [JsonPropertyName("mapMultipliers")]
    public Dictionary<string, double>? MapMultipliers { get; set; }

    [JsonPropertyName("containerMultipliers")]
    public Dictionary<string, double>? ContainerMultipliers { get; set; }

    [JsonPropertyName("custom")]
    public CustomPresetConfig? Custom { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
}

public sealed class CustomPresetConfig
{
    [JsonPropertyName("fleaPriceMultiplier")]
    public double? FleaPriceMultiplier { get; set; }

    [JsonPropertyName("traderPriceMultiplier")]
    public double? TraderPriceMultiplier { get; set; }

    [JsonPropertyName("enableLevelScaling")]
    public bool? EnableLevelScaling { get; set; }

    [JsonPropertyName("levelCurve")]
    public LevelCurveDto? LevelCurve { get; set; }

    [JsonPropertyName("enableHomeMapBoost")]
    public bool? EnableHomeMapBoost { get; set; }

    [JsonPropertyName("homeMapBoostMultiplier")]
    public double? HomeMapBoostMultiplier { get; set; }

    [JsonPropertyName("enableOwnedKeyDampening")]
    public bool? EnableOwnedKeyDampening { get; set; }

    [JsonPropertyName("ownedKeyMultiplier")]
    public double? OwnedKeyMultiplier { get; set; }

    [JsonPropertyName("exemptJackpotKeysFromDampening")]
    public bool? ExemptJackpotKeysFromDampening { get; set; }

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

    [JsonPropertyName("overrideLootDistribution")]
    public bool? OverrideLootDistribution { get; set; }

    [JsonPropertyName("minCellsH")]
    public int? MinCellsH { get; set; }

    [JsonPropertyName("minCellsV")]
    public int? MinCellsV { get; set; }

    [JsonPropertyName("jacketsItemCounts")]
    public List<ItemCountEntryDto>? JacketsItemCounts { get; set; }

    [JsonPropertyName("duffleBagsItemCounts")]
    public List<ItemCountEntryDto>? DuffleBagsItemCounts { get; set; }

    [JsonPropertyName("deadScavsItemCounts")]
    public List<ItemCountEntryDto>? DeadScavsItemCounts { get; set; }

    [JsonPropertyName("targetKeysPer100Containers")]
    public TargetKeysPer100Dto? TargetKeysPer100Containers { get; set; }

    [JsonPropertyName("tierRatios")]
    public TierRatiosDto? TierRatios { get; set; }

    [JsonPropertyName("customContainerTargets")]
    public Dictionary<string, double>? CustomContainerTargets { get; set; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtensionData { get; set; }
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

    [JsonPropertyName("apexAtMin")]
    public double? ApexAtMin { get; set; }

    [JsonPropertyName("keycardAtMin")]
    public double? KeycardAtMin { get; set; }

    [JsonPropertyName("highTierAtMax")]
    public double? HighTierAtMax { get; set; }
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

    [JsonPropertyName("apex")]
    public double? Apex { get; set; }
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
}

public sealed class ItemCountEntryDto
{
    [JsonPropertyName("count")]
    public int Count { get; set; }

    [JsonPropertyName("relativeProbability")]
    public float RelativeProbability { get; set; }
}
