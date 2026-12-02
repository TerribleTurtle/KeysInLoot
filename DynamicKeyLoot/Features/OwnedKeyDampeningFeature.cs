using DynamicKeyLoot.Core;
using SPTarkov.DI.Annotations;

namespace DynamicKeyLoot.Features;

/// <summary>
/// Stage 3 (<see cref="WeightPhase.PerKeyFilter"/>): Dampens already-owned standard keys when every active
/// human squadmate owns a usable non-worn copy, while sparing single-use consumables (<c>MaxUses == 1</c>) and—when
/// <c>exemptJackpotKeysFromDampening</c> is enabled—all Keycards, all <c>43</c> curated <c>exemptFromDampening</c>
/// items (the <c>13</c> Keycards, <c>29</c> <c>1..10</c>-use keys, and <c>Chekannaya 15</c>), and <c>&lt;= 10</c>-use modded keys.
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class OwnedKeyDampeningFeature : IKeyWeightFeature
{
    public WeightPhase Phase => WeightPhase.PerKeyFilter;

    public bool IsActive(LootTarget target, RaidSnapshot snapshot, ResolvedSettings settings) =>
        settings.SmartRules.EnableOwnedKeyDampening
        && settings.SmartRules.OwnedKeyMultiplier < BalanceConstants.NeutralMultiplier
        && !snapshot.ActivePlayers.IsDefaultOrEmpty;

    public double Evaluate(KeyDescriptor key, LootTarget target, RaidSnapshot snapshot, ResolvedSettings settings)
    {
        if (!IsActive(target, snapshot, settings))
        {
            return BalanceConstants.NeutralMultiplier;
        }

        if (IsExemptFromDampening(key, settings.SmartRules.ExemptJackpotKeysFromDampening))
        {
            return BalanceConstants.NeutralMultiplier;
        }

        foreach (PlayerRaidState player in snapshot.ActivePlayers)
        {
            if (!player.EligibleOwnedKeyIds.Contains(key.Id))
            {
                return BalanceConstants.NeutralMultiplier;
            }
        }

        return settings.SmartRules.OwnedKeyMultiplier;
    }

    public static bool IsExemptFromDampening(KeyDescriptor key, bool exemptJackpotKeysFromDampening)
    {
        if (key.MaxUses == BalanceConstants.SingleUseConsumableMaxUses)
        {
            return true;
        }

        if (!exemptJackpotKeysFromDampening)
        {
            return false;
        }

        return key.Kind == KeyKind.Keycard
               || key.ExemptFromDampening
               || (!key.IsCurated
                   && key.MaxUses >= BalanceConstants.SingleUseConsumableMaxUses
                   && key.MaxUses <= BalanceConstants.UncuratedConsumableExemptionMaxUses);
    }
}
