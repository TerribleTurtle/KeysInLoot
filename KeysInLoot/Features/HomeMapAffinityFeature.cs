using KeysInLoot.Core;
using SPTarkov.DI.Annotations;

namespace KeysInLoot.Features;

/// <summary>
/// Stage 2 (<see cref="WeightPhase.MassPreservingSkew"/>): Subtly boosts non-entry keys belonging to the
/// current map by <c>HomeMapBoostMultiplier</c> before <see cref="WeightPipeline"/> re-normalizes total
/// container key mass back to <c>M1</c>.
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class HomeMapAffinityFeature : IKeyWeightFeature
{
    public WeightPhase Phase => WeightPhase.MassPreservingSkew;

    public bool IsActive(LootTarget target, RaidSnapshot snapshot, ResolvedSettings settings) =>
        !target.IsLooseLoot
        && settings.SmartRules.EnableHomeMapBoost
        && settings.SmartRules.HomeMapBoostMultiplier > BalanceConstants.NeutralMultiplier
        && !string.IsNullOrWhiteSpace(snapshot.MapId);

    public double Evaluate(KeyDescriptor key, LootTarget target, RaidSnapshot snapshot, ResolvedSettings settings)
    {
        if (!IsActive(target, snapshot, settings) || key.IsMapEntryKey || key.HomeMaps.Count == 0)
        {
            return BalanceConstants.NeutralMultiplier;
        }

        return MapSlugResolver.MatchesHomeMap(key, snapshot.MapId)
            ? settings.SmartRules.HomeMapBoostMultiplier
            : BalanceConstants.NeutralMultiplier;
    }
}
