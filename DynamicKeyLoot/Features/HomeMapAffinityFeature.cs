using DynamicKeyLoot.Core;
using SPTarkov.DI.Annotations;

namespace DynamicKeyLoot.Features;

/// <summary>
/// Stage 2 (<see cref="WeightPhase.MassPreservingSkew"/>): Subtly boosts non-entry keys belonging to the
/// current map by <c>HomeMapBoostMultiplier</c> before <see cref="WeightPipeline"/> re-normalizes total
/// container key mass back to <c>M1</c> (<c>ADR-02</c>, <c>REQ-08</c>).
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class HomeMapAffinityFeature : IKeyWeightFeature
{
    public WeightPhase Phase => WeightPhase.MassPreservingSkew;

    public bool IsActive(LootTarget target, RaidSnapshot snapshot, ResolvedSettings settings) =>
        !target.IsLooseLoot
        && settings.EnableHomeMapBoost
        && settings.HomeMapBoostMultiplier > BalanceConstants.NeutralMultiplier
        && !string.IsNullOrWhiteSpace(snapshot.MapId);

    public double Evaluate(KeyDescriptor key, LootTarget target, RaidSnapshot snapshot, ResolvedSettings settings)
    {
        if (key.IsMapEntryKey || key.HomeMaps.Count == 0)
        {
            return BalanceConstants.NeutralMultiplier;
        }

        if (MatchesMap(key.HomeMaps, snapshot.MapId))
        {
            return settings.HomeMapBoostMultiplier;
        }

        return BalanceConstants.NeutralMultiplier;
    }

    public static bool MatchesMap(IReadOnlySet<string> homeMaps, string mapId)
    {
        if (homeMaps.Contains(mapId))
        {
            return true;
        }

        foreach (string candidate in homeMaps)
        {
            if (string.Equals(candidate, mapId, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
