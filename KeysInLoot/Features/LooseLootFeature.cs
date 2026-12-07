using System.Collections.Frozen;
using System.Runtime.CompilerServices;
using KeysInLoot.Core;
using KeysInLoot.Diagnostics;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;

namespace KeysInLoot.Features;

/// <summary>
/// Registers raid-time <c>Location.LooseLoot.AddTransformer</c> callbacks that boost ultra-low Pure Key
/// world spawns via monotone odds-saturation—preserving guaranteed spawns (<c>IsAlwaysSpawn</c> /
/// <c>Probability &gt;= 1.0</c>), never boosting generous spots (<c>&gt;= maxLooseKeyProbability</c>) higher while
/// scaling non-guaranteed spots by level/quest/owned-key rules, and keeping 100% of Mixed valuable pool shares.
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class LooseLootFeature : ILocationFeature
{
    private sealed record SpawnpointBaseline(
        double BaseSpawnProbability,
        FrozenDictionary<string, double> BaseRelProbByComposedKey);

    private readonly ConditionalWeakTable<LooseLoot, Spawnpoint[]> _looseLootBaselines = new();
    private readonly ConditionalWeakTable<Spawnpoint, SpawnpointBaseline> _baselines = new();
    private readonly IConfigProvider _configProvider;
    private readonly IKeyCatalog _keyCatalog;
    private readonly IRaidSnapshotProvider _snapshotProvider;
    private readonly WeightPipeline _weightPipeline;
    private readonly ISptLogger<LooseLootFeature> _logger;

    public int Order => BalanceConstants.LooseLootFeatureOrder;

    public LooseLootFeature(
        IConfigProvider configProvider,
        IKeyCatalog keyCatalog,
        IRaidSnapshotProvider snapshotProvider,
        WeightPipeline weightPipeline,
        ISptLogger<LooseLootFeature> logger)
    {
        _configProvider = configProvider;
        _keyCatalog = keyCatalog;
        _snapshotProvider = snapshotProvider;
        _weightPipeline = weightPipeline;
        _logger = logger;
    }

    public void Register(string mapId, Location location, string? fallbackMapKey = null)
    {
        if (location.LooseLoot == null || MapSlugResolver.IsNonExtractiveLocation(location, mapId, fallbackMapKey))
        {
            return;
        }

        location.LooseLoot.AddTransformer(looseLoot =>
        {
            if (looseLoot == null)
            {
                return looseLoot;
            }

            try
            {
                ResolvedSettings settings = _configProvider.Settings;
                if (!settings.Enabled)
                {
                    return looseLoot;
                }

                RaidReceiptContext? receiptCtx = settings.DebugLogs ? RaidReceiptContext.Current : null;
                if (!settings.LooseLoot.EnableLooseKeyBoost || _keyCatalog.Keys.Count == 0)
                {
                    receiptCtx?.RecordLooseBoostDisabled(looseLoot);
                    return looseLoot;
                }

                RaidSnapshot snapshot = _snapshotProvider.Capture(mapId);
                if (looseLoot.Spawnpoints == null && !_looseLootBaselines.TryGetValue(looseLoot, out _))
                {
                    receiptCtx?.RecordLoosePass(
                        mapId,
                        fallbackMapKey,
                        snapshot,
                        looseLoot,
                        new LooseLootDiagnostic(true, 0, 0, 0, 0, 0, 0, 0, 0, 0.0, 0.0),
                        maxCombinedClampHits: 0);
                    return looseLoot;
                }

                var (retainedSpawnpoints, telemetry, looseClampHits) =
                    EvaluateLooseLootSpawnpoints(looseLoot, snapshot, settings, receiptCtx);

                if (receiptCtx != null)
                {
                    receiptCtx.RecordLoosePass(mapId, fallbackMapKey, snapshot, looseLoot, telemetry, looseClampHits);
                }
                else if (settings.DebugLogs)
                {
                    string mapLabel = ContainerLootFeature.FormatMapDebugLabel(mapId, fallbackMapKey);
                    string partyDesc = ContainerLootFeature.FormatPartyLevelDebugLabel(snapshot.PartyLevel);
                    _logger.Info(
                        $"[KeysInLoot] Evaluated world key spawns on {mapLabel} (pureKeySpots: {telemetry.PureKeySpots}, mixedSpots: {telemetry.MixedKeySpots}, omittedZeroProb: {telemetry.OmittedZeroProbSpots}, partyLevel: {partyDesc}, activePlayers: {snapshot.ActivePlayers.Length}).");
                }

                return looseLoot with { Spawnpoints = retainedSpawnpoints };
            }
            catch (Exception ex)
            {
                _logger.Error($"[KeysInLoot] Error transforming LooseLoot for map '{mapId}': {ex}");
            }

            return looseLoot;
        });
    }

    public LooseLoot BuildTransformedLooseLoot(
        LooseLoot looseLoot,
        RaidSnapshot snapshot,
        ResolvedSettings settings)
    {
        if (!settings.Enabled || !settings.LooseLoot.EnableLooseKeyBoost)
        {
            return looseLoot;
        }

        if (looseLoot.Spawnpoints == null && !_looseLootBaselines.TryGetValue(looseLoot, out _))
        {
            return looseLoot;
        }

        var (retainedSpawnpoints, _, _) = EvaluateLooseLootSpawnpoints(looseLoot, snapshot, settings, receiptCtx: null);
        return looseLoot with { Spawnpoints = retainedSpawnpoints };
    }

    private (List<Spawnpoint> RetainedSpawnpoints, LooseLootDiagnostic Telemetry, int ClampHits) EvaluateLooseLootSpawnpoints(
        LooseLoot looseLoot,
        RaidSnapshot snapshot,
        ResolvedSettings settings,
        RaidReceiptContext? receiptCtx)
    {
        Spawnpoint[] baselineSpawnpoints = _looseLootBaselines.GetValue(
            looseLoot,
            static ll => ll.Spawnpoints?.ToArray() ?? []);

        double cap = Math.Clamp(
            settings.LooseLoot.MaxLooseKeyProbability,
            BalanceConstants.MinLooseSaturationCeiling,
            BalanceConstants.MaxLooseSaturationCeiling);
        var catalogById = _keyCatalog.ById;
        var retainedSpawnpoints = new List<Spawnpoint>(baselineSpawnpoints.Length);
        int pureKeySpots = 0;
        int guaranteedSpots = 0;
        int untouchedCapSpots = 0;
        int boostedSpots = 0;
        int dampenedOrNeutralSpots = 0;
        int pureOmittedSpots = 0;
        int mixedKeySpots = 0;
        int mixedOmittedSpots = 0;
        double expectedBaseScaled = 0.0;
        double expectedPostScaled = 0.0;
        HashSet<MongoId>? clampedLooseKeyIds = receiptCtx != null ? [] : null;

        foreach (Spawnpoint sp in baselineSpawnpoints)
        {
            if (sp.Template?.Items == null || sp.ItemDistribution == null)
            {
                retainedSpawnpoints.Add(sp);
                continue;
            }

            if (receiptCtx != null
                && (sp.Template.IsAlwaysSpawn == true
                    || (sp.Probability ?? 0.0) >= BalanceConstants.GuaranteedLooseSpawnProbabilityThreshold))
            {
                receiptCtx.RecordForcedOrGuaranteedLoosePoint(sp.Template.Id);
            }

            bool hasRootCatalogKey = false;
            foreach (SptLootItem item in sp.Template.Items)
            {
                if (item != null && string.IsNullOrEmpty(item.ParentId) && catalogById.ContainsKey(item.Template))
                {
                    hasRootCatalogKey = true;
                    break;
                }
            }

            if (!hasRootCatalogKey)
            {
                retainedSpawnpoints.Add(sp);
                continue;
            }

            var rootTplByComposedKey = new Dictionary<string, MongoId>(StringComparer.Ordinal);
            foreach (SptLootItem item in sp.Template.Items)
            {
                if (item == null || !string.IsNullOrEmpty(item.ParentId))
                {
                    continue;
                }

                string joinKey = !string.IsNullOrEmpty(item.ComposedKey)
                    ? item.ComposedKey
                    : item.Id.ToString();
                rootTplByComposedKey.TryAdd(joinKey, item.Template);
            }

            if (rootTplByComposedKey.Count == 0)
            {
                retainedSpawnpoints.Add(sp);
                continue;
            }

            LooseLootItemDistribution[] sourceDists = sp.ItemDistribution as LooseLootItemDistribution[]
                                                      ?? sp.ItemDistribution.ToArray();

            bool anyCatalogKey = false;
            bool allRootItemsAreCatalogKeys = true;
            foreach (LooseLootItemDistribution dist in sourceDists)
            {
                string? ck = dist.ComposedKey?.Key;
                if (string.IsNullOrEmpty(ck) || !rootTplByComposedKey.TryGetValue(ck, out MongoId rootTpl))
                {
                    continue;
                }

                if (catalogById.ContainsKey(rootTpl))
                {
                    anyCatalogKey = true;
                }
                else
                {
                    allRootItemsAreCatalogKeys = false;
                }
            }

            if (!anyCatalogKey)
            {
                retainedSpawnpoints.Add(sp);
                continue;
            }

            SpawnpointBaseline baseline = _baselines.GetValue(sp, CreateSpawnpointBaseline);
            bool isGuaranteed = sp.Template.IsAlwaysSpawn == true
                                || baseline.BaseSpawnProbability >= BalanceConstants.GuaranteedLooseSpawnProbabilityThreshold;
            if (isGuaranteed)
            {
                receiptCtx?.RecordForcedOrGuaranteedLoosePoint(sp.Template.Id);
            }

            if (allRootItemsAreCatalogKeys)
            {
                pureKeySpots++;
            }
            else
            {
                mixedKeySpots++;
            }

            bool retain;
            double newProb;
            double?[] newRelProbs;
            double effectiveMultiplier = BalanceConstants.NeutralMultiplier;
            if (allRootItemsAreCatalogKeys)
            {
                (retain, newProb, newRelProbs, effectiveMultiplier) =
                    EvaluatePureKeySpawnpoint(sp, sourceDists, rootTplByComposedKey, baseline, snapshot, settings, clampedLooseKeyIds);
            }
            else
            {
                (retain, newProb, newRelProbs) =
                    EvaluateMixedSpawnpoint(sp, sourceDists, rootTplByComposedKey, baseline, snapshot, settings, clampedLooseKeyIds);
            }

            if (allRootItemsAreCatalogKeys)
            {
                if (isGuaranteed)
                {
                    guaranteedSpots++;
                }
                else if (!retain)
                {
                    pureOmittedSpots++;
                }
                else if (effectiveMultiplier > BalanceConstants.NeutralMultiplier && baseline.BaseSpawnProbability >= cap)
                {
                    untouchedCapSpots++;
                }
                else
                {
                    if (newProb > baseline.BaseSpawnProbability + BalanceConstants.MinEmittedPoolWeightEpsilon)
                    {
                        boostedSpots++;
                    }
                    else
                    {
                        dampenedOrNeutralSpots++;
                    }

                    expectedBaseScaled += Math.Max(0.0, baseline.BaseSpawnProbability);
                    expectedPostScaled += Math.Max(0.0, newProb);
                }
            }
            else if (!retain)
            {
                mixedOmittedSpots++;
            }

            if (retain)
            {
                var clonedDists = new LooseLootItemDistribution[sourceDists.Length];
                for (int i = 0; i < sourceDists.Length; i++)
                {
                    clonedDists[i] = sourceDists[i] with { RelativeProbability = newRelProbs[i] };
                }

                retainedSpawnpoints.Add(sp with
                {
                    Probability = newProb,
                    ItemDistribution = clonedDists
                });
            }
        }

        var telemetry = new LooseLootDiagnostic(
            BoostEnabled: true,
            PureKeySpots: pureKeySpots,
            GuaranteedSpots: guaranteedSpots,
            UntouchedAtOrAboveCapSpots: untouchedCapSpots,
            BoostedSpots: boostedSpots,
            DampenedOrNeutralSpots: dampenedOrNeutralSpots,
            PureOmittedZeroProbSpots: pureOmittedSpots,
            MixedKeySpots: mixedKeySpots,
            MixedOmittedZeroProbSpots: mixedOmittedSpots,
            ExpectedScaledBaseKeys: expectedBaseScaled,
            ExpectedScaledPostKeys: expectedPostScaled);

        return (retainedSpawnpoints, telemetry, clampedLooseKeyIds?.Count ?? 0);
    }

    private static SpawnpointBaseline CreateSpawnpointBaseline(Spawnpoint s)
    {
        var relMap = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (LooseLootItemDistribution d in s.ItemDistribution ?? [])
        {
            if (!string.IsNullOrEmpty(d.ComposedKey?.Key))
            {
                relMap[d.ComposedKey.Key] = d.RelativeProbability ?? 0.0;
            }
        }

        return new SpawnpointBaseline(s.Probability ?? 0.0, relMap.ToFrozenDictionary(StringComparer.Ordinal));
    }

    /// <summary>
    /// Computes the monotone odds-saturated loose spawn probability:
    /// <list type="bullet">
    ///   <item><description><c>effectiveMultiplier &lt;= 0</c> or <c>baseSpawnProb &lt;= 0</c> -&gt; <c>0.0</c>.</description></item>
    ///   <item><description><c>effectiveMultiplier &lt;= 1.0</c> -&gt; <c>clamp(baseSpawnProb * effectiveMultiplier, 0.0, 0.95)</c>.</description></item>
    ///   <item><description><c>baseSpawnProb &gt;= cap</c> -&gt; <c>clamp(baseSpawnProb, 0.0, 0.95)</c> (leaves generous vanilla hooks untouched).</description></item>
    ///   <item><description><c>baseSpawnProb &lt; cap</c> -&gt; <c>(cap * m * odds) / (1 + m * odds)</c> where <c>odds = baseSpawnProb / (cap - baseSpawnProb)</c> (strictly preserves relative ordering).</description></item>
    /// </list>
    /// </summary>
    public static double ComputeSaturatedLooseProbability(
        double baseSpawnProb,
        double effectiveMultiplier,
        double maxLooseKeyProbability)
    {
        if (effectiveMultiplier <= 0.0 || baseSpawnProb <= 0.0)
        {
            return 0.0;
        }

        if (effectiveMultiplier <= BalanceConstants.NeutralMultiplier)
        {
            return Math.Clamp(baseSpawnProb * effectiveMultiplier, 0.0, BalanceConstants.MaxLooseSaturationCeiling);
        }

        double cap = Math.Clamp(
            maxLooseKeyProbability,
            BalanceConstants.MinLooseSaturationCeiling,
            BalanceConstants.MaxLooseSaturationCeiling);

        if (baseSpawnProb >= cap)
        {
            return Math.Clamp(baseSpawnProb, 0.0, BalanceConstants.MaxLooseSaturationCeiling);
        }

        double odds = baseSpawnProb / (cap - baseSpawnProb);
        double scaledOdds = effectiveMultiplier * odds;
        if (double.IsInfinity(scaledOdds))
        {
            return cap;
        }

        return (cap * scaledOdds) / (BalanceConstants.NeutralMultiplier + scaledOdds);
    }

    private (bool Retain, double NewProbability, double?[] NewRelProbs, double EffectiveMultiplier) EvaluatePureKeySpawnpoint(
        Spawnpoint sp,
        LooseLootItemDistribution[] sourceDists,
        Dictionary<string, MongoId> rootTplByComposedKey,
        SpawnpointBaseline baseline,
        RaidSnapshot snapshot,
        ResolvedSettings settings,
        HashSet<MongoId>? clampedLooseKeyIds)
    {
        var catalogById = _keyCatalog.ById;
        var newRelProbs = new double?[sourceDists.Length];
        double sumBase = 0.0;
        double sumNew = 0.0;

        for (int i = 0; i < sourceDists.Length; i++)
        {
            LooseLootItemDistribution dist = sourceDists[i];
            newRelProbs[i] = dist.RelativeProbability;

            string? ck = dist.ComposedKey?.Key;
            if (string.IsNullOrEmpty(ck)
                || !rootTplByComposedKey.TryGetValue(ck, out MongoId rootTpl)
                || !catalogById.TryGetValue(rootTpl, out KeyDescriptor? keyDesc))
            {
                continue;
            }

            double baseRel = baseline.BaseRelProbByComposedKey.GetValueOrDefault(ck, 0.0);
            double ruleMult = _weightPipeline.EvaluateLooseMultiplier(keyDesc, snapshot, settings, out bool wasClamped);
            if (wasClamped)
            {
                clampedLooseKeyIds?.Add(keyDesc.Id);
            }

            double newRel = baseRel * ruleMult;
            newRelProbs[i] = newRel;
            sumBase += baseRel;
            sumNew += newRel;
        }

        if (sumNew <= 0.0)
        {
            for (int i = 0; i < sourceDists.Length; i++)
            {
                string? ck = sourceDists[i].ComposedKey?.Key;
                if (!string.IsNullOrEmpty(ck))
                {
                    newRelProbs[i] = baseline.BaseRelProbByComposedKey.GetValueOrDefault(ck, 0.0);
                }
            }
        }

        double avgMod = sumBase > 0.0 ? (sumNew / sumBase) : 0.0;
        bool isGuaranteed = sp.Template!.IsAlwaysSpawn == true
                            || baseline.BaseSpawnProbability >= BalanceConstants.GuaranteedLooseSpawnProbabilityThreshold;

        if (isGuaranteed)
        {
            return (true, baseline.BaseSpawnProbability, newRelProbs, BalanceConstants.NeutralMultiplier);
        }

        double effectiveMultiplier = settings.LooseLoot.LooseKeyMultiplier * avgMod;
        double postProbability = ComputeSaturatedLooseProbability(
            baseline.BaseSpawnProbability,
            effectiveMultiplier,
            settings.LooseLoot.MaxLooseKeyProbability);
        return (postProbability > 0.0, postProbability, newRelProbs, effectiveMultiplier);
    }

    private (bool Retain, double NewProbability, double?[] NewRelProbs) EvaluateMixedSpawnpoint(
        Spawnpoint sp,
        LooseLootItemDistribution[] sourceDists,
        Dictionary<string, MongoId> rootTplByComposedKey,
        SpawnpointBaseline baseline,
        RaidSnapshot snapshot,
        ResolvedSettings settings,
        HashSet<MongoId>? clampedLooseKeyIds)
    {
        var catalogById = _keyCatalog.ById;
        var newRelProbs = new double?[sourceDists.Length];

        double wNonKeyOrig = 0.0;
        double wCatalogOrig = 0.0;
        double wRaw = 0.0;
        var keyDists = new List<(int Index, double RawWeight)>();

        for (int i = 0; i < sourceDists.Length; i++)
        {
            LooseLootItemDistribution dist = sourceDists[i];
            newRelProbs[i] = dist.RelativeProbability;

            string? ck = dist.ComposedKey?.Key;
            if (string.IsNullOrEmpty(ck) || !rootTplByComposedKey.TryGetValue(ck, out MongoId rootTpl))
            {
                continue;
            }

            double baseRel = baseline.BaseRelProbByComposedKey.GetValueOrDefault(ck, 0.0);
            if (catalogById.TryGetValue(rootTpl, out KeyDescriptor? keyDesc))
            {
                double ruleMult = _weightPipeline.EvaluateLooseMultiplier(keyDesc, snapshot, settings, out bool wasClamped);
                if (wasClamped)
                {
                    clampedLooseKeyIds?.Add(keyDesc.Id);
                }

                double raw = baseRel * ruleMult;
                wCatalogOrig += baseRel;
                wRaw += raw;
                keyDists.Add((i, raw));
            }
            else
            {
                newRelProbs[i] = baseRel;
                if (baseRel > 0.0)
                {
                    wNonKeyOrig += baseRel;
                }
            }
        }

        if (wRaw <= 0.0 && wNonKeyOrig <= 0.0)
        {
            for (int i = 0; i < sourceDists.Length; i++)
            {
                string? ck = sourceDists[i].ComposedKey?.Key;
                if (!string.IsNullOrEmpty(ck))
                {
                    newRelProbs[i] = baseline.BaseRelProbByComposedKey.GetValueOrDefault(ck, 0.0);
                }
            }

            bool isGuaranteed = sp.Template!.IsAlwaysSpawn == true
                                || baseline.BaseSpawnProbability >= BalanceConstants.GuaranteedLooseSpawnProbabilityThreshold;
            if (!isGuaranteed)
            {
                return (false, 0.0, newRelProbs);
            }

            return (true, baseline.BaseSpawnProbability, newRelProbs);
        }

        foreach (var (index, raw) in keyDists)
        {
            if (wRaw <= 0.0)
            {
                newRelProbs[index] = 0.0;
            }
            else if (wRaw < wCatalogOrig)
            {
                newRelProbs[index] = raw;
            }
            else
            {
                newRelProbs[index] = raw * (wCatalogOrig / wRaw);
            }
        }

        return (true, baseline.BaseSpawnProbability, newRelProbs);
    }
}
