using KeysInLoot.Core;
using SPTarkov.DI.Annotations;

namespace KeysInLoot.Features;

/// <summary>
/// Stage 3 (<see cref="WeightPhase.PerKeyFilter"/>): Multiplies door keys required by currently active
/// (<c>QuestStatusEnum.Started</c>) quests by <c>QuestKeyBoostMultiplier</c> whenever at least one active
/// human squadmate has a linked quest started AND does not yet own a usable copy.
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class ActiveQuestBoostFeature : IKeyWeightFeature
{
    public WeightPhase Phase => WeightPhase.PerKeyFilter;

    public bool IsActive(LootTarget target, RaidSnapshot snapshot, ResolvedSettings settings) =>
        settings.SmartRules.EnableQuestKeyBoost
        && settings.SmartRules.QuestKeyBoostMultiplier > BalanceConstants.NeutralMultiplier
        && !snapshot.ActivePlayers.IsDefaultOrEmpty;

    public double Evaluate(KeyDescriptor key, LootTarget target, RaidSnapshot snapshot, ResolvedSettings settings)
    {
        if (key.QuestIds.Count == 0 || !IsActive(target, snapshot, settings))
        {
            return BalanceConstants.NeutralMultiplier;
        }

        bool allOwn = true;
        bool anyPlayerNeedsForActiveQuest = false;

        foreach (PlayerRaidState player in snapshot.ActivePlayers)
        {
            bool playerOwns = player.EligibleOwnedKeyIds.Contains(key.Id);
            if (!playerOwns)
            {
                allOwn = false;
                if (!anyPlayerNeedsForActiveQuest && QuestKeyHelper.HasUnresolvedActiveQuestForKey(player, key))
                {
                    anyPlayerNeedsForActiveQuest = true;
                }
            }
        }

        return (!allOwn && anyPlayerNeedsForActiveQuest)
            ? settings.SmartRules.QuestKeyBoostMultiplier
            : BalanceConstants.NeutralMultiplier;
    }
}
