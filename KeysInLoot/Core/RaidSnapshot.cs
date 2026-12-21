using System.Collections.Frozen;
using System.Collections.Immutable;
using SPTarkov.Server.Core.Models.Common;

namespace KeysInLoot.Core;

public readonly record struct PlayerRaidState(
    int Level,
    FrozenSet<MongoId> StartedQuestIds,
    FrozenSet<MongoId> EligibleOwnedKeyIds,
    FrozenSet<MongoId> WishlistedKeyIds,
    FrozenSet<(MongoId QuestId, MongoId KeyId)> CompletedHandoverQuestKeys,
    FrozenSet<MongoId> EligibleOwnedFirKeyIds,
    FrozenSet<MongoId> FirRequiredQuestKeyIds,
    FrozenSet<MongoId> MultiCopyRequiredQuestKeyIds,
    FrozenDictionary<MongoId, int> BadLuckDryRaidsByKey)
{
    public PlayerRaidState(
        int Level,
        FrozenSet<MongoId> StartedQuestIds,
        FrozenSet<MongoId> EligibleOwnedKeyIds)
        : this(
            Level,
            StartedQuestIds,
            EligibleOwnedKeyIds,
            FrozenSet<MongoId>.Empty,
            FrozenSet<(MongoId QuestId, MongoId KeyId)>.Empty,
            FrozenSet<MongoId>.Empty,
            FrozenSet<MongoId>.Empty,
            FrozenSet<MongoId>.Empty,
            FrozenDictionary<MongoId, int>.Empty)
    {
    }

    public PlayerRaidState(
        int Level,
        FrozenSet<MongoId> StartedQuestIds,
        FrozenSet<MongoId> EligibleOwnedKeyIds,
        FrozenSet<MongoId> WishlistedKeyIds)
        : this(
            Level,
            StartedQuestIds,
            EligibleOwnedKeyIds,
            WishlistedKeyIds,
            FrozenSet<(MongoId QuestId, MongoId KeyId)>.Empty,
            FrozenSet<MongoId>.Empty,
            FrozenSet<MongoId>.Empty,
            FrozenSet<MongoId>.Empty,
            FrozenDictionary<MongoId, int>.Empty)
    {
    }

    public PlayerRaidState(
        int Level,
        FrozenSet<MongoId> StartedQuestIds,
        FrozenSet<MongoId> EligibleOwnedKeyIds,
        FrozenSet<MongoId> WishlistedKeyIds,
        FrozenSet<(MongoId QuestId, MongoId KeyId)> CompletedHandoverQuestKeys)
        : this(
            Level,
            StartedQuestIds,
            EligibleOwnedKeyIds,
            WishlistedKeyIds,
            CompletedHandoverQuestKeys,
            FrozenSet<MongoId>.Empty,
            FrozenSet<MongoId>.Empty,
            FrozenSet<MongoId>.Empty,
            FrozenDictionary<MongoId, int>.Empty)
    {
    }
}

/// <summary>
/// Immutable, catalog-independent snapshot of the human player(s) participating in the current raid.
/// </summary>
public readonly record struct RaidSnapshot(
    string MapId,
    int? PartyLevel,
    ImmutableArray<PlayerRaidState> ActivePlayers)
{
    public static RaidSnapshot Empty(string mapId) =>
        new(mapId, null, ImmutableArray<PlayerRaidState>.Empty);
}

public interface IRaidSnapshotProvider
{
    RaidSnapshot Capture(string mapId);
}

internal enum RaidTriggerKind
{
    None = 0,
    SoloLocalStart = 1,
    FikaRaidCreate = 2,
    FikaPairedLaunch = 3,
    FikaTransitContinuation = 4
}

public sealed record CandidateProfileSnapshot(
    MongoId SessionId,
    string? Username,
    int? MemberCategory,
    bool IsInitializedHumanPmc,
    int Level,
    bool IsActiveWithinWindow,
    DateTimeOffset? LastActiveUtc,
    DateTimeOffset? LastLogoutUtc,
    IReadOnlyList<(MongoId TemplateId, int? NumberOfUsages)> InventoryItems,
    FrozenSet<MongoId> StartedQuestIds,
    string? Nickname = null,
    string? Side = null,
    FrozenSet<MongoId>? WishlistedKeyIds = null,
    FrozenSet<(MongoId QuestId, MongoId KeyId)>? CompletedHandoverQuestKeys = null,
    FrozenSet<MongoId>? EligibleOwnedFirKeyIds = null,
    FrozenSet<MongoId>? FirRequiredQuestKeyIds = null,
    FrozenSet<MongoId>? MultiCopyRequiredQuestKeyIds = null,
    FrozenDictionary<MongoId, int>? BadLuckDryRaidsByKey = null);
