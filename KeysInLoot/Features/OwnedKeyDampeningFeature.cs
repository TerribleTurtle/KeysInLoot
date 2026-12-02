using KeysInLoot.Core;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Spt.Tables;

namespace KeysInLoot.Features;

/// <summary>
/// Stage 3 (<see cref="WeightPhase.PerKeyFilter"/>): Dampens already-owned standard keys when every active
/// human squadmate owns a usable non-worn copy, while sparing single-use consumables (<c>MaxUses == 1</c>) and—when
/// <c>exemptJackpotKeysFromDampening</c> is enabled—all Keycards, all <c>43</c> curated <c>exemptFromDampening</c>
/// items (the <c>13</c> Keycards, <c>29</c> <c>1..10</c>-use keys, and <c>Chekannaya 15</c>), and <c>&lt;= 10</c>-use modded keys.
/// Reads live <c>MaximumNumberOfUsage ?? 1</c> from <see cref="TemplateTable"/> so post-<c>PostLoad</c> durability mods
/// (such as <c>UnbreakableKeys</c> at <c>1,000,001</c>) stay consistent with <see cref="RaidSnapshotProvider"/>.
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class OwnedKeyDampeningFeature : IKeyWeightFeature
{
    private readonly TemplateTable? _templateTable;

    public OwnedKeyDampeningFeature(TemplateTable templateTable)
    {
        _templateTable = templateTable;
    }

    internal OwnedKeyDampeningFeature()
        : this(templateTable: null!)
    {
    }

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

        if (IsExemptFromDampening(key, settings.SmartRules.ExemptJackpotKeysFromDampening, _templateTable))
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

    public static bool IsExemptFromDampening(KeyDescriptor key, bool exemptJackpotKeysFromDampening) =>
        IsExemptFromDampening(key, exemptJackpotKeysFromDampening, templateTable: null);

    public static bool IsExemptFromDampening(
        KeyDescriptor key,
        bool exemptJackpotKeysFromDampening,
        TemplateTable? templateTable)
    {
        int effectiveMaxUses = ResolveEffectiveMaxUses(key, templateTable);
        if (effectiveMaxUses == BalanceConstants.SingleUseConsumableMaxUses)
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
                   && effectiveMaxUses >= BalanceConstants.SingleUseConsumableMaxUses
                   && effectiveMaxUses <= BalanceConstants.UncuratedConsumableExemptionMaxUses);
    }

    internal static int ResolveEffectiveMaxUses(KeyDescriptor key, TemplateTable? templateTable)
    {
        if (templateTable?.Items != null
            && templateTable.Items.TryGetValue(key.Id, out TemplateItem? tpl)
            && tpl != null)
        {
            return tpl.Properties?.MaximumNumberOfUsage ?? BalanceConstants.DefaultFallbackMaxUses;
        }

        return key.MaxUses;
    }
}
