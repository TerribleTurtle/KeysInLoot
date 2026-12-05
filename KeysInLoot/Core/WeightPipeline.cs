using KeysInLoot.Features;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Models.Common;

namespace KeysInLoot.Core;

public readonly record struct ContainerWeightResult(
    double LevelMassM1,
    double[] FinalWeights,
    int ClampHits = 0);

/// <summary>
/// Composes all registered <see cref="IKeyWeightFeature"/> modules across the 3 ordered mathematical stages:
/// <list type="number">
///   <item><description><see cref="WeightPhase.BaseScale"/> — computes post-level baseline <c>w1_i</c> and <c>M1 = sum(w1_i)</c>.</description></item>
///   <item><description><see cref="WeightPhase.MassPreservingSkew"/> — applies regional skew and re-normalizes back to <c>M1</c>.</description></item>
///   <item><description><see cref="WeightPhase.PerKeyFilter"/> — applies owned dampening, quest boost, wishlist boost &amp; bad-luck protection (clamped to <c>MaxCombinedKeyMultiplier</c>, with <c>30.0x</c> headroom on bad-luck-boosted keys) without re-normalizing.</description></item>
/// </list>
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class WeightPipeline
{
    private readonly IKeyWeightFeature[] _baseScaleFeatures;
    private readonly IKeyWeightFeature[] _skewFeatures;
    private readonly IKeyWeightFeature[] _filterFeatures;

    public WeightPipeline(IEnumerable<IKeyWeightFeature> features)
    {
        var all = features.ToArray();
        _baseScaleFeatures = all.Where(static f => f.Phase == WeightPhase.BaseScale).ToArray();
        _skewFeatures = all.Where(static f => f.Phase == WeightPhase.MassPreservingSkew).ToArray();
        _filterFeatures = all.Where(static f => f.Phase == WeightPhase.PerKeyFilter).ToArray();
    }

    public ContainerWeightResult EvaluateContainer(
        IReadOnlyList<KeyDescriptor> keys,
        ContainerFamily containerFamily,
        RaidSnapshot snapshot,
        ResolvedSettings settings,
        IReadOnlySet<MongoId>? cappedWorldKeyIds = null)
    {
        int count = keys.Count;
        var baseRuleMult = new double[count];
        var w1 = new double[count];
        double m1 = 0.0;

        var target = new LootTarget(
            IsLooseLoot: false,
            ContainerFamily: containerFamily,
            CappedWorldKeyIds: cappedWorldKeyIds);
        bool isSafe = containerFamily == ContainerFamily.Safe;

        // Pre-filter active features once per container evaluation
        Span<bool> baseActive = stackalloc bool[_baseScaleFeatures.Length];
        for (int f = 0; f < _baseScaleFeatures.Length; f++)
        {
            baseActive[f] = _baseScaleFeatures[f].IsActive(target, snapshot, settings);
        }

        Span<bool> skewActive = stackalloc bool[_skewFeatures.Length];
        bool anySkewActive = false;
        for (int f = 0; f < _skewFeatures.Length; f++)
        {
            bool active = _skewFeatures[f].IsActive(target, snapshot, settings);
            skewActive[f] = active;
            anySkewActive |= active;
        }

        Span<bool> filterActive = stackalloc bool[_filterFeatures.Length];
        bool anyFilterActive = false;
        for (int f = 0; f < _filterFeatures.Length; f++)
        {
            bool active = _filterFeatures[f].IsActive(target, snapshot, settings);
            filterActive[f] = active;
            anyFilterActive |= active;
        }

        // Stage 0 & 1: Global cap=1 world-key guard + container tier ratio * BaseScale (LevelProgression) -> M1
        for (int i = 0; i < count; i++)
        {
            KeyDescriptor key = keys[i];
            if (IsGloballyCappedWorldKey(key, settings, cappedWorldKeyIds))
            {
                baseRuleMult[i] = 0.0;
                w1[i] = 0.0;
                continue;
            }

            double tierWeight = ResolveContainerTierRatio(key, isSafe, settings.TierRatios);
            if (tierWeight <= 0.0)
            {
                baseRuleMult[i] = 0.0;
                w1[i] = 0.0;
                continue;
            }

            double levelMult = BalanceConstants.NeutralMultiplier;
            for (int f = 0; f < _baseScaleFeatures.Length; f++)
            {
                if (baseActive[f])
                {
                    levelMult *= _baseScaleFeatures[f].Evaluate(key, target, snapshot, settings);
                }
            }

            if (levelMult <= 0.0)
            {
                baseRuleMult[i] = 0.0;
                w1[i] = 0.0;
                continue;
            }

            baseRuleMult[i] = levelMult;
            double scaled = tierWeight * levelMult;
            w1[i] = scaled;
            m1 += scaled;
        }

        // Stage 2: MassPreservingSkew (HomeMapAffinity) re-normalized strictly back to M1
        var w2 = new double[count];
        if (!anySkewActive || m1 <= 0.0)
        {
            Array.Copy(w1, w2, count);
        }
        else
        {
            var ws = new double[count];
            double sumWs = 0.0;
            for (int i = 0; i < count; i++)
            {
                if (w1[i] <= 0.0)
                {
                    continue;
                }

                KeyDescriptor key = keys[i];
                double skewMult = BalanceConstants.NeutralMultiplier;
                for (int f = 0; f < _skewFeatures.Length; f++)
                {
                    if (skewActive[f])
                    {
                        skewMult *= _skewFeatures[f].Evaluate(key, target, snapshot, settings);
                    }
                }

                double skewed = w1[i] * skewMult;
                ws[i] = skewed;
                sumWs += skewed;
            }

            if (sumWs > 0.0)
            {
                double normFactor = m1 / sumWs;
                for (int i = 0; i < count; i++)
                {
                    w2[i] = ws[i] * normFactor;
                }
            }
            else
            {
                Array.Copy(ws, w2, count);
            }
        }

        // Stage 3: PerKeyFilter (OwnedKeyDampening * ActiveQuestBoost * WishlistKeyBoost), clamped to <= MaxCombinedKeyMultiplier,
        // followed by per-key user overrides (excludedKeys / keyMultipliers) outside the smart-rule clamp, NO re-normalization
        int clampHits = 0;
        if (!anyFilterActive)
        {
            for (int i = 0; i < count; i++)
            {
                if (baseRuleMult[i] <= 0.0 || w2[i] <= 0.0)
                {
                    w2[i] = 0.0;
                    continue;
                }

                KeyDescriptor key = keys[i];
                if (settings.IsKeyExcluded(key.Id))
                {
                    w2[i] = 0.0;
                    continue;
                }

                if (baseRuleMult[i] > settings.MaxCombinedKeyMultiplier)
                {
                    w2[i] *= settings.MaxCombinedKeyMultiplier / baseRuleMult[i];
                    clampHits++;
                }

                w2[i] *= settings.GetUserKeyMultiplier(key.Id);
            }

            return new ContainerWeightResult(m1, w2, clampHits);
        }

        var w3 = new double[count];
        for (int i = 0; i < count; i++)
        {
            double levelMult = baseRuleMult[i];
            if (levelMult <= 0.0 || w2[i] <= 0.0)
            {
                w3[i] = 0.0;
                continue;
            }

            KeyDescriptor key = keys[i];
            if (settings.IsKeyExcluded(key.Id))
            {
                w3[i] = 0.0;
                continue;
            }

            double filterMult = BalanceConstants.NeutralMultiplier;
            bool hasBadLuckBoost = false;
            for (int f = 0; f < _filterFeatures.Length; f++)
            {
                if (filterActive[f])
                {
                    IKeyWeightFeature feature = _filterFeatures[f];
                    double featMult = feature.Evaluate(key, target, snapshot, settings);
                    filterMult *= featMult;
                    if (feature is QuestBadLuckFeature && featMult > BalanceConstants.NeutralMultiplier)
                    {
                        hasBadLuckBoost = true;
                    }
                }
            }

            double effectiveMaxCombined = hasBadLuckBoost
                ? Math.Max(settings.MaxCombinedKeyMultiplier, BalanceConstants.BadLuckCeilingFloorMultiplier)
                : settings.MaxCombinedKeyMultiplier;

            double unclipped = levelMult * filterMult;
            if (unclipped > effectiveMaxCombined)
            {
                clampHits++;
            }

            double stackedRuleMult = Math.Clamp(
                unclipped,
                0.0,
                effectiveMaxCombined);
            w3[i] = w2[i] * (stackedRuleMult / levelMult) * settings.GetUserKeyMultiplier(key.Id);
        }

        return new ContainerWeightResult(m1, w3, clampHits);
    }

    public double EvaluateLooseMultiplier(
        KeyDescriptor key,
        RaidSnapshot snapshot,
        ResolvedSettings settings) =>
        EvaluateLooseMultiplier(key, snapshot, settings, out _);

    public double EvaluateLooseMultiplier(
        KeyDescriptor key,
        RaidSnapshot snapshot,
        ResolvedSettings settings,
        out bool wasClamped)
    {
        if (settings.IsKeyExcluded(key.Id))
        {
            wasClamped = false;
            return 0.0;
        }

        var target = new LootTarget(IsLooseLoot: true);

        double combined = BalanceConstants.NeutralMultiplier;
        for (int f = 0; f < _baseScaleFeatures.Length; f++)
        {
            if (_baseScaleFeatures[f].IsActive(target, snapshot, settings))
            {
                combined *= _baseScaleFeatures[f].Evaluate(key, target, snapshot, settings);
            }
        }

        bool hasBadLuckBoost = false;
        for (int f = 0; f < _filterFeatures.Length; f++)
        {
            IKeyWeightFeature feature = _filterFeatures[f];
            if (feature.IsActive(target, snapshot, settings))
            {
                double featMult = feature.Evaluate(key, target, snapshot, settings);
                combined *= featMult;
                if (feature is QuestBadLuckFeature && featMult > BalanceConstants.NeutralMultiplier)
                {
                    hasBadLuckBoost = true;
                }
            }
        }

        double effectiveMaxCombined = hasBadLuckBoost
            ? Math.Max(settings.MaxCombinedKeyMultiplier, BalanceConstants.BadLuckCeilingFloorMultiplier)
            : settings.MaxCombinedKeyMultiplier;

        wasClamped = combined > effectiveMaxCombined;
        double clampedSmart = Math.Clamp(combined, 0.0, effectiveMaxCombined);
        return clampedSmart * settings.GetUserKeyMultiplier(key.Id);
    }

    public static bool IsGloballyCappedWorldKey(
        KeyDescriptor key,
        ResolvedSettings settings,
        IReadOnlySet<MongoId>? cappedWorldKeyIds = null) =>
        settings.ProtectCappedWorldKeySpawns
        && cappedWorldKeyIds != null
        && cappedWorldKeyIds.Contains(key.Id);

    public static double ResolveContainerTierRatio(
        KeyDescriptor key,
        bool isSafeContainer,
        TierRatiosSettings tierRatios) =>
        (isSafeContainer, key.Kind) switch
        {
            (true, KeyKind.Key) => tierRatios.SafeKey.ForRarity(key.Rarity),
            (true, KeyKind.Keycard) => tierRatios.SafeKeycard.ForRarity(key.Rarity),
            (false, KeyKind.Key) => tierRatios.Key.ForRarity(key.Rarity),
            (false, KeyKind.Keycard) => tierRatios.Keycard.ForRarity(key.Rarity),
            _ => 0.0
        };
}
