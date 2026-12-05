using System.Collections.Frozen;
using KeysInLoot.Core;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Models.Common;

namespace KeysInLoot.Features;

/// <summary>
/// Stage 3 (<see cref="WeightPhase.PerKeyFilter"/>): Opt-in wishlist focus helper (<c>enableWishlistKeyBoost</c>)
/// that boosts cataloged keys and keycards starred on a player's in-game EFT Wishlist while unowned (pausing once
/// owned and waking back up at <c>&lt;= 2</c> uses left), with a target-eligible per-player and FIKA squad taper
/// above <see cref="BalanceConstants.MaxEffectiveWishlistKeys"/> (<c>8</c>) keys so bulk-starring keys never
/// inflates container or world key volume or dilutes squadmates.
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class WishlistKeyBoostFeature : IKeyWeightFeature
{
    private readonly IKeyCatalog? _keyCatalog;

    public WishlistKeyBoostFeature(IKeyCatalog? keyCatalog)
    {
        _keyCatalog = keyCatalog;
    }

    public WeightPhase Phase => WeightPhase.PerKeyFilter;

    public bool IsActive(LootTarget target, RaidSnapshot snapshot, ResolvedSettings settings)
    {
        if (!settings.EnableWishlistKeyBoost
            || settings.WishlistKeyBoostMultiplier <= BalanceConstants.NeutralMultiplier
            || _keyCatalog is not { IsHydrated: true }
            || snapshot.ActivePlayers.IsDefaultOrEmpty)
        {
            return false;
        }

        foreach (PlayerRaidState player in snapshot.ActivePlayers)
        {
            if (player.WishlistedKeyIds is { Count: > 0 })
            {
                return true;
            }
        }

        return false;
    }

    public double Evaluate(KeyDescriptor key, LootTarget target, RaidSnapshot snapshot, ResolvedSettings settings)
    {
        if (!IsActive(target, snapshot, settings))
        {
            return BalanceConstants.NeutralMultiplier;
        }

        FrozenDictionary<MongoId, KeyDescriptor> catalogById = _keyCatalog!.ById;
        if (!catalogById.ContainsKey(key.Id))
        {
            return BalanceConstants.NeutralMultiplier;
        }

        bool anyPlayerNeedsWishlistedKey = false;
        foreach (PlayerRaidState player in snapshot.ActivePlayers)
        {
            if (player.WishlistedKeyIds is { Count: > 0 } wishSet
                && wishSet.Contains(key.Id)
                && (player.EligibleOwnedKeyIds == null || !player.EligibleOwnedKeyIds.Contains(key.Id)))
            {
                anyPlayerNeedsWishlistedKey = true;
                break;
            }
        }

        if (!anyPlayerNeedsWishlistedKey || !IsKeyEligibleOnTarget(key, target, snapshot, settings))
        {
            return BalanceConstants.NeutralMultiplier;
        }

        double baseBonus = settings.WishlistKeyBoostMultiplier - BalanceConstants.NeutralMultiplier;
        if (snapshot.ActivePlayers.Length == 1)
        {
            int soloCount = CountPlayerEligibleUnownedWishlistKeys(
                snapshot.ActivePlayers[0],
                catalogById,
                target,
                snapshot,
                settings);
            if (soloCount <= 0)
            {
                return BalanceConstants.NeutralMultiplier;
            }

            double soloBonus = baseBonus * Math.Min(1.0, (double)BalanceConstants.MaxEffectiveWishlistKeys / soloCount);
            return BalanceConstants.NeutralMultiplier + soloBonus;
        }

        Dictionary<MongoId, double>? rawByKey = null;
        List<MongoId>? playerEligible = null;
        foreach (PlayerRaidState player in snapshot.ActivePlayers)
        {
            if (player.WishlistedKeyIds is not { Count: > 0 } wishSet)
            {
                continue;
            }

            playerEligible?.Clear();
            foreach (MongoId wishId in wishSet)
            {
                if ((player.EligibleOwnedKeyIds != null && player.EligibleOwnedKeyIds.Contains(wishId))
                    || !catalogById.TryGetValue(wishId, out KeyDescriptor? wishDesc)
                    || !IsKeyEligibleOnTarget(wishDesc, target, snapshot, settings))
                {
                    continue;
                }

                playerEligible ??= [];
                playerEligible.Add(wishId);
            }

            if (playerEligible is not { Count: > 0 })
            {
                continue;
            }

            double playerBonus = baseBonus * Math.Min(1.0, (double)BalanceConstants.MaxEffectiveWishlistKeys / playerEligible.Count);
            rawByKey ??= [];
            foreach (MongoId wishId in playerEligible)
            {
                if (!rawByKey.TryGetValue(wishId, out double existing) || playerBonus > existing)
                {
                    rawByKey[wishId] = playerBonus;
                }
            }
        }

        if (rawByKey == null || !rawByKey.TryGetValue(key.Id, out double keyRaw) || keyRaw <= 0.0)
        {
            return BalanceConstants.NeutralMultiplier;
        }

        double sumRaw = 0.0;
        foreach (double rawBonus in rawByKey.Values)
        {
            sumRaw += rawBonus;
        }

        double maxSquadBudget = BalanceConstants.MaxEffectiveWishlistKeys * baseBonus;
        if (sumRaw > maxSquadBudget && sumRaw > 0.0)
        {
            keyRaw *= maxSquadBudget / sumRaw;
        }

        return BalanceConstants.NeutralMultiplier + keyRaw;
    }

    private static bool IsKeyEligibleOnTarget(
        KeyDescriptor key,
        LootTarget target,
        RaidSnapshot snapshot,
        ResolvedSettings settings)
    {
        if (settings.IsKeyExcluded(key.Id))
        {
            return false;
        }

        if (!target.IsLooseLoot)
        {
            if (WeightPipeline.IsGloballyCappedWorldKey(key, settings, target.CappedWorldKeyIds))
            {
                return false;
            }

            bool isSafe = target.ContainerFamily == ContainerFamily.Safe;
            if (WeightPipeline.ResolveContainerTierRatio(key, isSafe, settings.TierRatios) <= 0.0)
            {
                return false;
            }
        }

        return LevelProgressionFeature.EvaluateCurve(key, snapshot.PartyLevel, settings) > 0.0;
    }

    private static int CountPlayerEligibleUnownedWishlistKeys(
        PlayerRaidState player,
        FrozenDictionary<MongoId, KeyDescriptor> catalogById,
        LootTarget target,
        RaidSnapshot snapshot,
        ResolvedSettings settings)
    {
        if (player.WishlistedKeyIds is not { Count: > 0 } wishSet)
        {
            return 0;
        }

        int count = 0;
        foreach (MongoId wishId in wishSet)
        {
            if (player.EligibleOwnedKeyIds != null && player.EligibleOwnedKeyIds.Contains(wishId))
            {
                continue;
            }

            if (catalogById.TryGetValue(wishId, out KeyDescriptor? wishDesc)
                && IsKeyEligibleOnTarget(wishDesc, target, snapshot, settings))
            {
                count++;
            }
        }

        return count;
    }
}
