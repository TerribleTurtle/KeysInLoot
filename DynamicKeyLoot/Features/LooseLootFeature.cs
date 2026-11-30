using System.Runtime.CompilerServices;
using DynamicKeyLoot.Core;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;

namespace DynamicKeyLoot.Features;

/// <summary>
/// Registers raid-time <c>Location.LooseLoot.AddTransformer</c> callbacks that boost ultra-low Pure Key
/// world spawn hooks via monotone odds-saturation while preserving guaranteed spawns (<c>IsAlwaysSpawn</c> /
/// <c>Probability &gt;= 1.0</c>), generous vanilla hooks (<c>&gt;= maxLooseKeyProbability</c>), and 100% of
/// Mixed valuable pool shares (Giving Tree, Marked Rooms) (<c>ADR-07</c>, <c>REQ-11</c>).
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class LooseLootFeature : ILocationFeature
{
    private sealed record SpawnpointBaseline(
        double BaseSpawnProbability,
        Dictionary<string, double> BaseRelProbByComposedKey);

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
        if (location.LooseLoot == null)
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
                if (!settings.Enabled || !settings.EnableLooseKeyBoost || _keyCatalog.Keys.Count == 0)
                {
                    return looseLoot;
                }

                RaidSnapshot snapshot = _snapshotProvider.Capture(mapId);
                TransformLooseLoot(looseLoot, snapshot, settings);
            }
            catch (Exception ex)
            {
                _logger.Error($"[DynamicKeyLoot] Error transforming LooseLoot for map '{mapId}': {ex}");
            }

            return looseLoot;
        });
    }

    public void TransformLooseLoot(
        LooseLoot looseLoot,
        RaidSnapshot snapshot,
        ResolvedSettings settings)
    {
        if (!settings.Enabled || !settings.EnableLooseKeyBoost)
        {
            return;
        }

        if (looseLoot.Spawnpoints == null && !_looseLootBaselines.TryGetValue(looseLoot, out _))
        {
            return;
        }

        Spawnpoint[] baselineSpawnpoints = _looseLootBaselines.GetValue(
            looseLoot,
            static ll => ll.Spawnpoints?.ToArray() ?? []);

        var catalogById = _keyCatalog.ById;
        var retainedSpawnpoints = new List<Spawnpoint>(baselineSpawnpoints.Length);

        foreach (Spawnpoint sp in baselineSpawnpoints)
        {
            if (sp.Template?.Items == null || sp.ItemDistribution == null)
            {
                retainedSpawnpoints.Add(sp);
                continue;
            }

            var rootTplByComposedKey = new Dictionary<string, MongoId>(StringComparer.Ordinal);
            foreach (SptLootItem item in sp.Template.Items)
            {
                if (!string.IsNullOrEmpty(item.ParentId))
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

            bool anyCatalogKey = false;
            bool allRootItemsAreCatalogKeys = true;
            foreach (LooseLootItemDistribution dist in sp.ItemDistribution)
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

            SpawnpointBaseline baseline = _baselines.GetValue(sp, static s =>
            {
                var relMap = new Dictionary<string, double>(StringComparer.Ordinal);
                foreach (LooseLootItemDistribution d in s.ItemDistribution ?? [])
                {
                    if (!string.IsNullOrEmpty(d.ComposedKey?.Key))
                    {
                        relMap[d.ComposedKey.Key] = d.RelativeProbability ?? 0.0;
                    }
                }

                return new SpawnpointBaseline(s.Probability ?? 0.0, relMap);
            });

            if (allRootItemsAreCatalogKeys)
            {
                if (TransformPureKeySpawnpoint(sp, rootTplByComposedKey, baseline, snapshot, settings))
                {
                    retainedSpawnpoints.Add(sp);
                }
            }
            else
            {
                if (TransformMixedSpawnpoint(sp, rootTplByComposedKey, baseline, snapshot, settings))
                {
                    retainedSpawnpoints.Add(sp);
                }
            }
        }

        looseLoot.Spawnpoints = retainedSpawnpoints;
    }

    /// <summary>
    /// Computes the monotone odds-saturated loose spawn probability (<c>exactFormulas.looseLootPureVsMixed</c>):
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

    private bool TransformPureKeySpawnpoint(
        Spawnpoint sp,
        Dictionary<string, MongoId> rootTplByComposedKey,
        SpawnpointBaseline baseline,
        RaidSnapshot snapshot,
        ResolvedSettings settings)
    {
        var catalogById = _keyCatalog.ById;
        double sumBase = 0.0;
        double sumNew = 0.0;

        foreach (LooseLootItemDistribution dist in sp.ItemDistribution!)
        {
            string? ck = dist.ComposedKey?.Key;
            if (string.IsNullOrEmpty(ck)
                || !rootTplByComposedKey.TryGetValue(ck, out MongoId rootTpl)
                || !catalogById.TryGetValue(rootTpl, out KeyDescriptor? keyDesc))
            {
                continue;
            }

            double baseRel = baseline.BaseRelProbByComposedKey.GetValueOrDefault(ck, 0.0);
            double ruleMult = _weightPipeline.EvaluateLooseMultiplier(keyDesc, snapshot, settings);
            double newRel = baseRel * ruleMult;
            dist.RelativeProbability = newRel;
            sumBase += baseRel;
            sumNew += newRel;
        }

        if (sumNew <= 0.0)
        {
            foreach (LooseLootItemDistribution dist in sp.ItemDistribution)
            {
                if (!string.IsNullOrEmpty(dist.ComposedKey?.Key))
                {
                    dist.RelativeProbability = baseline.BaseRelProbByComposedKey.GetValueOrDefault(dist.ComposedKey.Key, 0.0);
                }
            }
        }

        double avgMod = sumBase > 0.0 ? (sumNew / sumBase) : 0.0;
        bool isGuaranteed = sp.Template!.IsAlwaysSpawn == true
                            || baseline.BaseSpawnProbability >= BalanceConstants.GuaranteedLooseSpawnProbabilityThreshold;

        if (isGuaranteed)
        {
            sp.Probability = baseline.BaseSpawnProbability;
            return true;
        }

        double effectiveMultiplier = settings.LooseKeyMultiplier * avgMod;
        double postProbability = ComputeSaturatedLooseProbability(
            baseline.BaseSpawnProbability,
            effectiveMultiplier,
            settings.MaxLooseKeyProbability);
        sp.Probability = postProbability;
        return postProbability > 0.0;
    }

    private bool TransformMixedSpawnpoint(
        Spawnpoint sp,
        Dictionary<string, MongoId> rootTplByComposedKey,
        SpawnpointBaseline baseline,
        RaidSnapshot snapshot,
        ResolvedSettings settings)
    {
        var catalogById = _keyCatalog.ById;
        sp.Probability = baseline.BaseSpawnProbability;

        double wNonKeyOrig = 0.0;
        double wCatalogOrig = 0.0;
        double wRaw = 0.0;
        var keyDists = new List<(LooseLootItemDistribution Dist, double RawWeight)>();

        foreach (LooseLootItemDistribution dist in sp.ItemDistribution!)
        {
            string? ck = dist.ComposedKey?.Key;
            if (string.IsNullOrEmpty(ck) || !rootTplByComposedKey.TryGetValue(ck, out MongoId rootTpl))
            {
                continue;
            }

            double baseRel = baseline.BaseRelProbByComposedKey.GetValueOrDefault(ck, 0.0);
            if (catalogById.TryGetValue(rootTpl, out KeyDescriptor? keyDesc))
            {
                double ruleMult = _weightPipeline.EvaluateLooseMultiplier(keyDesc, snapshot, settings);
                double raw = baseRel * ruleMult;
                wCatalogOrig += baseRel;
                wRaw += raw;
                keyDists.Add((dist, raw));
            }
            else
            {
                dist.RelativeProbability = baseRel;
                if (baseRel > 0.0)
                {
                    wNonKeyOrig += baseRel;
                }
            }
        }

        if (wRaw <= 0.0 && wNonKeyOrig <= 0.0)
        {
            foreach (LooseLootItemDistribution dist in sp.ItemDistribution)
            {
                if (!string.IsNullOrEmpty(dist.ComposedKey?.Key))
                {
                    dist.RelativeProbability = baseline.BaseRelProbByComposedKey.GetValueOrDefault(dist.ComposedKey.Key, 0.0);
                }
            }

            bool isGuaranteed = sp.Template!.IsAlwaysSpawn == true
                                || baseline.BaseSpawnProbability >= BalanceConstants.GuaranteedLooseSpawnProbabilityThreshold;
            if (!isGuaranteed)
            {
                sp.Probability = 0.0;
                return false;
            }

            return true;
        }

        foreach (var (dist, raw) in keyDists)
        {
            if (wRaw <= 0.0)
            {
                dist.RelativeProbability = 0.0;
            }
            else if (wRaw < wCatalogOrig)
            {
                dist.RelativeProbability = raw;
            }
            else
            {
                dist.RelativeProbability = raw * (wCatalogOrig / wRaw);
            }
        }

        return true;
    }
}
