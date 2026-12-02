using System.Diagnostics;
using KeysInLoot.Core;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;

namespace KeysInLoot.Diagnostics;

internal readonly record struct PlayerDiagnosticEntry(
    string Nickname,
    string Side,
    string SessionSuffix,
    int Level,
    int StartedQuestCount,
    int EligibleOwnedKeyCount,
    int WornSparedKeyCount);

internal sealed record SnapshotDiagnosticTrace(
    bool IsSoloIsolation,
    string? TriggerRoute,
    MongoId? TriggerSessionId,
    RaidTriggerKind TriggerKind,
    TimeSpan? TriggerAge,
    IReadOnlyList<PlayerDiagnosticEntry> Players,
    int HeadlessExcluded,
    int LoggedOutExcluded,
    int UninitializedExcluded,
    bool ActivityReflectionFailedOpen);

internal readonly record struct ContainerCalibrationDiagnostic(
    ContainerFamily Family,
    MongoId ContainerId,
    double ExpectedKeysPer100);

internal readonly record struct NativeQuestFloorDiagnostic(
    ContainerFamily Family,
    string KeyName,
    MongoId KeyId,
    double VanillaSharePercent,
    bool IsActive);

internal readonly record struct LooseLootDiagnostic(
    bool BoostEnabled,
    int PureKeySpots,
    int GuaranteedSpots,
    int UntouchedAtOrAboveCapSpots,
    int BoostedSpots,
    int DampenedOrNeutralSpots,
    int PureOmittedZeroProbSpots,
    int MixedKeySpots,
    int MixedOmittedZeroProbSpots,
    double ExpectedScaledBaseKeys,
    double ExpectedScaledPostKeys)
{
    public int OmittedZeroProbSpots => PureOmittedZeroProbSpots + MixedOmittedZeroProbSpots;
}

/// <summary>
/// Strictly synchronous, stack-scoped <c>[ThreadStatic]</c> context active only during
/// <c>LocationLootGenerator.GenerateLocationLoot</c> when <c>enabled: true</c> and <c>debugLogs: true</c>.
/// </summary>
internal sealed class RaidReceiptContext
{
    [ThreadStatic]
    private static RaidReceiptContext? t_current;

    private readonly RaidReceiptContext? _parent;

    private RaidReceiptContext(string requestedLocationId, RaidReceiptContext? parent)
    {
        RequestedLocationId = requestedLocationId;
        _parent = parent;
        StartTimestamp = Stopwatch.GetTimestamp();
    }

    public static RaidReceiptContext? Current => t_current;

    public string RequestedLocationId { get; }
    public long StartTimestamp { get; }

    public string? ResolvedMapId { get; private set; }
    public string? FallbackMapKey { get; private set; }
    public RaidSnapshot? ContainerSnapshot { get; private set; }
    public RaidSnapshot? LooseSnapshot { get; private set; }
    public SnapshotDiagnosticTrace? SnapshotTrace { get; private set; }

    public int CalibratedPoolCount { get; private set; }
    public int LiveCappedWorldKeyCount { get; private set; }
    public int MaxCombinedClampHits { get; private set; }
    public Dictionary<MongoId, ContainerCalibrationDiagnostic> CalibratedContainers { get; } = new();
    public List<NativeQuestFloorDiagnostic> NativeFloors { get; } = [];
    public LooseLootDiagnostic? LooseTelemetry { get; private set; }

    public int TotalStaticContainerDefs { get; private set; }
    public HashSet<string> StaticWeaponIds { get; } = new(StringComparer.Ordinal);
    public HashSet<(string ContainerId, MongoId ItemTpl)> StaticForcedPairs { get; } = [];
    public HashSet<string> ForcedOrGuaranteedLoosePointIds { get; } = new(StringComparer.Ordinal);

    public static RaidReceiptContext Push(string requestedLocationId)
    {
        var next = new RaidReceiptContext(requestedLocationId, t_current);
        t_current = next;
        return next;
    }

    public static RaidReceiptContext? Pop()
    {
        RaidReceiptContext? current = t_current;
        t_current = current?._parent;
        return current;
    }

    public void RecordSnapshotTrace(SnapshotDiagnosticTrace trace) =>
        SnapshotTrace ??= trace;

    public void RecordContainerPass(
        string mapId,
        string? fallbackMapKey,
        RaidSnapshot snapshot,
        int calibratedPools,
        int liveCappedWorldKeyCount,
        int maxCombinedClampHits)
    {
        ResolvedMapId = mapId;
        FallbackMapKey ??= fallbackMapKey;
        ContainerSnapshot = snapshot;
        CalibratedPoolCount = calibratedPools;
        LiveCappedWorldKeyCount = liveCappedWorldKeyCount;
        MaxCombinedClampHits = Math.Max(MaxCombinedClampHits, maxCombinedClampHits);
    }

    public void RecordCalibratedContainer(ContainerCalibrationDiagnostic entry) =>
        CalibratedContainers[entry.ContainerId] = entry;

    public void RecordNativeQuestFloor(NativeQuestFloorDiagnostic floor) =>
        NativeFloors.Add(floor);

    public void RecordLoosePass(
        string mapId,
        string? fallbackMapKey,
        RaidSnapshot snapshot,
        LooseLoot looseLoot,
        LooseLootDiagnostic telemetry,
        int maxCombinedClampHits)
    {
        ResolvedMapId ??= mapId;
        FallbackMapKey ??= fallbackMapKey;
        LooseSnapshot = snapshot;
        LooseTelemetry = telemetry;
        MaxCombinedClampHits = Math.Max(MaxCombinedClampHits, maxCombinedClampHits);
        RecordForcedLooseIds(looseLoot);
    }

    public void RecordLooseBoostDisabled(LooseLoot looseLoot)
    {
        LooseTelemetry = new LooseLootDiagnostic(
            BoostEnabled: false,
            PureKeySpots: 0,
            GuaranteedSpots: 0,
            UntouchedAtOrAboveCapSpots: 0,
            BoostedSpots: 0,
            DampenedOrNeutralSpots: 0,
            PureOmittedZeroProbSpots: 0,
            MixedKeySpots: 0,
            MixedOmittedZeroProbSpots: 0,
            ExpectedScaledBaseKeys: 0.0,
            ExpectedScaledPostKeys: 0.0);
        RecordForcedLooseIds(looseLoot);
        RecordGuaranteedDynamicLooseIds(looseLoot);
    }

    public void RecordForcedOrGuaranteedLoosePoint(string? spawnpointId)
    {
        if (!string.IsNullOrEmpty(spawnpointId))
        {
            ForcedOrGuaranteedLoosePointIds.Add(spawnpointId);
        }
    }

    public void RecordStaticContainers(StaticContainerDetails details)
    {
        int count = 0;
        if (details.StaticContainers != null)
        {
            foreach (StaticContainerData? sc in details.StaticContainers)
            {
                if (sc != null)
                {
                    count++;
                }
            }
        }

        TotalStaticContainerDefs = count;

        if (details.StaticWeapons != null)
        {
            foreach (SpawnpointTemplate? weapon in details.StaticWeapons)
            {
                if (!string.IsNullOrEmpty(weapon?.Id))
                {
                    StaticWeaponIds.Add(weapon.Id);
                }
            }
        }

        if (details.StaticForced != null)
        {
            foreach (StaticForced? forced in details.StaticForced)
            {
                if (!string.IsNullOrEmpty(forced?.ContainerId))
                {
                    StaticForcedPairs.Add((forced.ContainerId, forced.ItemTpl));
                }
            }
        }
    }

    private void RecordForcedLooseIds(LooseLoot looseLoot)
    {
        if (looseLoot.SpawnpointsForced != null)
        {
            foreach (Spawnpoint? forced in looseLoot.SpawnpointsForced)
            {
                if (!string.IsNullOrEmpty(forced?.Template?.Id))
                {
                    ForcedOrGuaranteedLoosePointIds.Add(forced.Template.Id);
                }
            }
        }
    }

    private void RecordGuaranteedDynamicLooseIds(LooseLoot looseLoot)
    {
        if (looseLoot.Spawnpoints != null)
        {
            foreach (Spawnpoint? sp in looseLoot.Spawnpoints)
            {
                if (sp?.Template != null
                    && (sp.Template.IsAlwaysSpawn == true
                        || (sp.Probability ?? 0.0) >= BalanceConstants.GuaranteedLooseSpawnProbabilityThreshold))
                {
                    RecordForcedOrGuaranteedLoosePoint(sp.Template.Id);
                }
            }
        }
    }
}
