using KeysInLoot.Core;
using SPTarkov.DI.Annotations;

namespace KeysInLoot.Features;

/// <summary>
/// Stage 3 (<see cref="WeightPhase.PerKeyFilter"/>): Opt-in Active Quest Bad-Luck Protection
/// (<c>enableBadLuckProtection</c>, off by default) that smoothly ramps drop odds for active quest keys
/// after <c>badLuckGraceRaids</c> eligible dry raids, using the structural Marked/Keycard filter
/// (<c>(Rarity == UltraRare &amp;&amp; Kind == Keycard) || MarkedKeyIds</c>) with zero dependence on
/// <c>MaximumNumberOfUsage</c>, respecting mid-quest <c>HandoverItem</c> completions, <c>onlyFoundInRaid: true</c>
/// ownership checks, multi-copy objectives, and FIKA co-op max-streak / non-FiR squadmate pause rules.
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class QuestBadLuckFeature : IKeyWeightFeature
{
    public WeightPhase Phase => WeightPhase.PerKeyFilter;

    public bool IsActive(LootTarget target, RaidSnapshot snapshot, ResolvedSettings settings) =>
        settings.EnableBadLuckProtection
        && settings.BadLuckStepPerRaid > 0.0
        && settings.BadLuckMaxMultiplier > BalanceConstants.NeutralMultiplier
        && !snapshot.ActivePlayers.IsDefaultOrEmpty;

    public double Evaluate(KeyDescriptor key, LootTarget target, RaidSnapshot snapshot, ResolvedSettings settings) =>
        EvaluateDetailed(key, target, snapshot, settings, out _);

    public double EvaluateDetailed(
        KeyDescriptor key,
        LootTarget target,
        RaidSnapshot snapshot,
        ResolvedSettings settings,
        out int effectiveDryRaids)
    {
        effectiveDryRaids = 0;
        if (key.QuestIds.Count == 0
            || !IsActive(target, snapshot, settings)
            || IsExcludedMarkedOrKeycard(key, settings.BadLuckIncludeMarkedAndKeycards))
        {
            return BalanceConstants.NeutralMultiplier;
        }

        bool isSquad = snapshot.ActivePlayers.Length > 1;
        int usableOwnerCount = 0;
        if (isSquad)
        {
            foreach (PlayerRaidState p in snapshot.ActivePlayers)
            {
                if (p.EligibleOwnedKeyIds != null && p.EligibleOwnedKeyIds.Contains(key.Id))
                {
                    usableOwnerCount++;
                }
            }
        }

        int maxDryRaids = 0;
        foreach (PlayerRaidState player in snapshot.ActivePlayers)
        {
            if (!QuestKeyHelper.HasUnresolvedActiveQuestForKey(player, key))
            {
                continue;
            }

            bool requiresFir = player.FirRequiredQuestKeyIds != null && player.FirRequiredQuestKeyIds.Contains(key.Id);
            bool isMultiCopy = player.MultiCopyRequiredQuestKeyIds != null && player.MultiCopyRequiredQuestKeyIds.Contains(key.Id);
            bool playerOwnsUsable = player.EligibleOwnedKeyIds != null && player.EligibleOwnedKeyIds.Contains(key.Id);

            if (!isMultiCopy)
            {
                bool playerOwnsQualifying = requiresFir
                    ? player.EligibleOwnedFirKeyIds != null && player.EligibleOwnedFirKeyIds.Contains(key.Id)
                    : playerOwnsUsable;
                if (playerOwnsQualifying)
                {
                    continue;
                }
            }

            // FIKA co-op: pause (without wiping personal streaks) when another active squadmate already owns a usable copy,
            // UNLESS the needy player has an incomplete onlyFoundInRaid: true condition on this key.
            bool anyOtherSquadmateOwnsUsable = isSquad && (usableOwnerCount - (playerOwnsUsable ? 1 : 0) > 0);
            if (!requiresFir && anyOtherSquadmateOwnsUsable)
            {
                continue;
            }

            if (player.BadLuckDryRaidsByKey != null
                && player.BadLuckDryRaidsByKey.TryGetValue(key.Id, out int dryRaids)
                && dryRaids > maxDryRaids)
            {
                maxDryRaids = dryRaids;
            }
        }

        effectiveDryRaids = maxDryRaids;
        return ComputeMultiplier(maxDryRaids, settings);
    }

    public static double ComputeMultiplier(int dryRaids, ResolvedSettings settings)
    {
        if (!settings.EnableBadLuckProtection
            || settings.BadLuckStepPerRaid <= 0.0
            || settings.BadLuckMaxMultiplier <= BalanceConstants.NeutralMultiplier
            || dryRaids <= settings.BadLuckGraceRaids)
        {
            return BalanceConstants.NeutralMultiplier;
        }

        double raw = BalanceConstants.NeutralMultiplier
                     + settings.BadLuckStepPerRaid * (dryRaids - settings.BadLuckGraceRaids);
        return Math.Clamp(raw, BalanceConstants.NeutralMultiplier, settings.BadLuckMaxMultiplier);
    }

    public static bool IsExcludedMarkedOrKeycard(KeyDescriptor key, bool includeMarkedAndKeycards)
    {
        if (includeMarkedAndKeycards)
        {
            return false;
        }

        return (key.Rarity == KeyRarity.UltraRare && key.Kind == KeyKind.Keycard)
               || BalanceConstants.MarkedKeyIds.Contains(key.Id);
    }
}
