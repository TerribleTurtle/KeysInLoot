using System.Collections.Frozen;
using System.Runtime.CompilerServices;
using DynamicKeyLoot.Core;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Spt.Config;
using SPTarkov.Server.Core.Services.Items;
using SPTarkov.Server.Core.Services.Server;

namespace DynamicKeyLoot.Features;

/// <summary>
/// Registers raid-time <c>Location.StaticLoot.AddTransformer</c> callbacks that inject self-calibrating
/// <c>float?</c> key weights across the 9 vanilla container templates (plus optional <c>customContainerTargets</c>),
/// calibrating against post-level mass <c>M1</c> and <c>CellsH * CellsV</c> grid areas, preserving focused native
/// quest-key floors while unowned across cached pools, and enforcing the global <c>cap=1</c> world-key guard
/// (<c>ADR-01</c>, <c>ADR-04</c>, <c>ADR-07</c>, <c>ADR-11</c>).
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class ContainerLootFeature : ILocationFeature
{
    private sealed record ContainerBaseline(
        ItemCountDistribution[]? VanillaCounts,
        ItemDistribution[] VanillaItems);

    private sealed record CatalogIndexCache(
        IReadOnlyList<KeyDescriptor> Keys,
        FrozenDictionary<MongoId, int> IndexById);

    private readonly ConditionalWeakTable<StaticLootDetails, ContainerBaseline> _baselines = new();
    private readonly IConfigProvider _configProvider;
    private readonly IKeyCatalog _keyCatalog;
    private readonly IRaidSnapshotProvider _snapshotProvider;
    private readonly WeightPipeline _weightPipeline;
    private readonly ContainerGridFeature _gridFeature;
    private readonly ItemFilterService _itemFilterService;
    private readonly LocationConfig _locationConfig;
    private readonly SeasonalEventService? _seasonalEventService;
    private readonly ISptLogger<ContainerLootFeature> _logger;

    private CatalogIndexCache? _catalogIndexCache;

    public int Order => BalanceConstants.ContainerLootFeatureOrder;

    public ContainerLootFeature(
        IConfigProvider configProvider,
        IKeyCatalog keyCatalog,
        IRaidSnapshotProvider snapshotProvider,
        WeightPipeline weightPipeline,
        ContainerGridFeature gridFeature,
        ItemFilterService itemFilterService,
        LocationConfig locationConfig,
        SeasonalEventService seasonalEventService,
        ISptLogger<ContainerLootFeature> logger)
        : this(
            configProvider,
            keyCatalog,
            snapshotProvider,
            weightPipeline,
            gridFeature,
            itemFilterService,
            locationConfig,
            logger,
            seasonalEventService ?? throw new ArgumentNullException(nameof(seasonalEventService)))
    {
    }

    internal ContainerLootFeature(
        IConfigProvider configProvider,
        IKeyCatalog keyCatalog,
        IRaidSnapshotProvider snapshotProvider,
        WeightPipeline weightPipeline,
        ContainerGridFeature gridFeature,
        ItemFilterService itemFilterService,
        LocationConfig locationConfig,
        ISptLogger<ContainerLootFeature> logger,
        SeasonalEventService? seasonalEventService = null)
    {
        _configProvider = configProvider;
        _keyCatalog = keyCatalog;
        _snapshotProvider = snapshotProvider;
        _weightPipeline = weightPipeline;
        _gridFeature = gridFeature;
        _itemFilterService = itemFilterService;
        _locationConfig = locationConfig;
        _logger = logger;
        _seasonalEventService = seasonalEventService;
    }

    public void Register(string mapId, Location location, string? fallbackMapKey = null)
    {
        if (location.StaticLoot == null)
        {
            return;
        }

        location.StaticLoot.AddTransformer(staticLoot =>
        {
            if (staticLoot == null)
            {
                return staticLoot;
            }

            try
            {
                ResolvedSettings settings = _configProvider.Settings;
                if (!settings.Enabled || _keyCatalog.Keys.Count == 0)
                {
                    return staticLoot;
                }

                RaidSnapshot snapshot = _snapshotProvider.Capture(mapId);
                IReadOnlySet<MongoId> inactiveSeasonal = GetInactiveSeasonalItems();
                HashSet<MongoId> liveCappedWorldKeys = BuildLiveSingleCopyWorldCappedKeys();
                Dictionary<MongoId, StaticLootDetails>? clonedStaticLoot = null;

                foreach (var (cid, family) in BalanceConstants.TargetContainersByTemplateId)
                {
                    if (staticLoot.TryGetValue(cid, out StaticLootDetails? details) && details != null)
                    {
                        clonedStaticLoot ??= new Dictionary<MongoId, StaticLootDetails>(staticLoot, staticLoot.Comparer);
                        clonedStaticLoot[cid] = BuildCalibratedContainerView(
                            mapId,
                            cid,
                            family,
                            details,
                            inactiveSeasonal,
                            snapshot,
                            settings,
                            fallbackMapKey,
                            liveCappedWorldKeys);
                    }
                }

                foreach (MongoId customId in settings.CustomContainerTargets.Keys)
                {
                    if (!BalanceConstants.TargetContainersByTemplateId.ContainsKey(customId)
                        && staticLoot.TryGetValue(customId, out StaticLootDetails? customDetails)
                        && customDetails != null)
                    {
                        clonedStaticLoot ??= new Dictionary<MongoId, StaticLootDetails>(staticLoot, staticLoot.Comparer);
                        clonedStaticLoot[customId] = BuildCalibratedContainerView(
                            mapId,
                            customId,
                            ContainerFamily.Custom,
                            customDetails,
                            inactiveSeasonal,
                            snapshot,
                            settings,
                            fallbackMapKey,
                            liveCappedWorldKeys);
                    }
                }

                if (settings.DebugLogs)
                {
                    _logger.Info(
                        $"[DynamicKeyLoot] Evaluated container pools on '{mapId}' (partyLevel: {snapshot.PartyLevel?.ToString() ?? "none"}, activePlayers: {snapshot.ActivePlayers.Length}).");
                }

                return clonedStaticLoot ?? staticLoot;
            }
            catch (Exception ex)
            {
                _logger.Error($"[DynamicKeyLoot] Error transforming StaticLoot for map '{mapId}': {ex}");
            }

            return staticLoot;
        });
    }

    public void ApplyContainerCalibration(
        string mapId,
        MongoId containerId,
        ContainerFamily family,
        StaticLootDetails details,
        IReadOnlySet<MongoId> inactiveSeasonalItems,
        RaidSnapshot snapshot,
        ResolvedSettings settings,
        string? fallbackMapKey = null)
    {
        StaticLootDetails calibrated = BuildCalibratedContainerView(
            mapId,
            containerId,
            family,
            details,
            inactiveSeasonalItems,
            snapshot,
            settings,
            fallbackMapKey,
            liveCappedWorldKeys: null);

        details.ItemCountDistribution = calibrated.ItemCountDistribution;
        details.ItemDistribution = calibrated.ItemDistribution;
    }

    public StaticLootDetails BuildCalibratedContainerView(
        string mapId,
        MongoId containerId,
        ContainerFamily family,
        StaticLootDetails sourceDetails,
        IReadOnlySet<MongoId> inactiveSeasonalItems,
        RaidSnapshot snapshot,
        ResolvedSettings settings,
        string? fallbackMapKey = null,
        IReadOnlySet<MongoId>? liveCappedWorldKeys = null)
    {
        ContainerBaseline baseline = _baselines.GetValue(sourceDetails, CreateBaseline);
        IReadOnlySet<MongoId> dynamicCappedKeys = liveCappedWorldKeys ?? BuildLiveSingleCopyWorldCappedKeys();

        bool isCustomContainerTarget = family == ContainerFamily.Custom;
        double baseTarget = isCustomContainerTarget
            ? settings.CustomContainerTargets.GetValueOrDefault(containerId, 0.0)
            : settings.TargetKeysPer100.ForFamily(family);

        double containerMult = isCustomContainerTarget
            ? BalanceConstants.NeutralMultiplier
            : settings.ContainerMultipliers.GetValueOrDefault(family, BalanceConstants.NeutralMultiplier);

        double effectiveTargetKeysPer100 = baseTarget * containerMult;

        int vanillaGridArea = _gridFeature.GetVanillaGridArea(containerId);
        int postGridArea = _gridFeature.GetPostGridArea(containerId);

        double eVanilla = ComputeExpectedItemCount(baseline.VanillaCounts, vanillaGridArea);

        IReadOnlyList<ItemCountWeight>? countOverride = (!isCustomContainerTarget && settings.OverrideLootDistribution)
            ? family switch
            {
                ContainerFamily.Jacket => settings.JacketsItemCounts,
                ContainerFamily.DuffleBag => settings.DuffleBagsItemCounts,
                ContainerFamily.DeadScav => settings.DeadScavsItemCounts,
                _ => null
            }
            : null;

        ItemCountDistribution[]? newCounts;
        if (countOverride is { Count: > 0 })
        {
            newCounts = countOverride
                .Select(static c => new ItemCountDistribution
                {
                    Count = c.Count,
                    RelativeProbability = c.RelativeProbability
                })
                .ToArray();
        }
        else if (baseline.VanillaCounts != null)
        {
            newCounts = baseline.VanillaCounts
                .Select(static c => new ItemCountDistribution
                {
                    Count = c.Count,
                    RelativeProbability = c.RelativeProbability,
                    ExtensionData = c.ExtensionData
                })
                .ToArray();
        }
        else
        {
            newCounts = null;
        }

        double ePost = ComputeExpectedItemCount(newCounts, postGridArea);
        bool hasCustomCountOverride = settings.HasUserCustomItemCountOverride && countOverride is { Count: > 0 };
        double eCal = (hasCustomCountOverride || isCustomContainerTarget) ? eVanilla : ePost;

        IReadOnlyList<KeyDescriptor> catalogKeys = _keyCatalog.Keys;
        FrozenDictionary<MongoId, KeyDescriptor> catalogById = _keyCatalog.ById;

        var nonKeyEntries = new List<ItemDistribution>(baseline.VanillaItems.Length + catalogKeys.Count);
        var nativeCatalogWeights = new Dictionary<MongoId, (KeyDescriptor Descriptor, double Weight)>();
        double wNonKey = 0.0;
        double wNativeCatalogSum = 0.0;

        foreach (ItemDistribution entry in baseline.VanillaItems)
        {
            double relProb = entry.RelativeProbability ?? 0f;
            bool isActiveSpawnable = double.IsFinite(relProb)
                                     && relProb > 0.0
                                     && !inactiveSeasonalItems.Contains(entry.Tpl)
                                     && !_itemFilterService.IsLootableItemBlacklisted(entry.Tpl);

            if (catalogById.TryGetValue(entry.Tpl, out KeyDescriptor? catDesc))
            {
                if (isActiveSpawnable)
                {
                    if (nativeCatalogWeights.TryGetValue(catDesc.Id, out var existing))
                    {
                        nativeCatalogWeights[catDesc.Id] = (catDesc, existing.Weight + relProb);
                    }
                    else
                    {
                        nativeCatalogWeights[catDesc.Id] = (catDesc, relProb);
                    }

                    wNativeCatalogSum += relProb;
                }

                continue;
            }

            nonKeyEntries.Add(new ItemDistribution
            {
                Tpl = entry.Tpl,
                RelativeProbability = entry.RelativeProbability,
                ExtensionData = entry.ExtensionData
            });
            if (isActiveSpawnable)
            {
                wNonKey += relProb;
            }
        }

        // If a container has zero calibratable slots or zero non-key items (e.g. a key-only container),
        // restore its pristine vanilla distribution rather than emptying it.
        if (eCal <= 0.0 || wNonKey <= 0.0)
        {
            ItemDistribution[] restoredVanilla = baseline.VanillaItems
                .Select(static i => new ItemDistribution
                {
                    Tpl = i.Tpl,
                    RelativeProbability = i.RelativeProbability,
                    ExtensionData = i.ExtensionData
                })
                .ToArray();

            return sourceDetails with
            {
                ItemCountDistribution = newCounts ?? sourceDetails.ItemCountDistribution,
                ItemDistribution = restoredVanilla
            };
        }

        double mapMult = ResolveMapMultiplier(mapId, settings.MapMultipliers, fallbackMapKey);
        int keyCount = catalogKeys.Count;
        var finalKeyWeights = new double[keyCount];
        double totalModKeyWeight = 0.0;

        if (effectiveTargetKeysPer100 > 0.0
            && settings.SpawnWeightMultiplier > 0.0
            && mapMult > 0.0)
        {
            ContainerWeightResult weightResult = _weightPipeline.EvaluateContainer(
                catalogKeys,
                family,
                snapshot,
                settings,
                GetLiveLootMaxSpawnLimit,
                dynamicCappedKeys);

            double s0 = Math.Clamp(
                effectiveTargetKeysPer100 / (BalanceConstants.PerHundredContainersDivisor * eCal),
                0.0,
                BalanceConstants.MaxContainerPerSlotKeyShare);
            double rho0 = s0 / (BalanceConstants.NeutralMultiplier - s0);
            double alpha = weightResult.LevelMassM1 > 0.0
                ? (wNonKey * rho0 * settings.SpawnWeightMultiplier * mapMult) / weightResult.LevelMassM1
                : 0.0;

            for (int i = 0; i < keyCount; i++)
            {
                double wi = Math.Clamp(alpha * weightResult.FinalWeights[i], 0.0, BalanceConstants.MaxEmittedPoolWeight);
                finalKeyWeights[i] = wi;
                totalModKeyWeight += EmittedWeight(wi);
            }
        }

        // Preserve focused native quest-key share floors while unowned (e.g. Customs Dead Scav Unknown key 5.193%),
        // even when container/map/global multipliers are 0 so zeroing a container or map never soft-locks quests.
        double vanillaTotalPool = wNonKey + wNativeCatalogSum;
        if (nativeCatalogWeights.Count is > 0 and <= BalanceConstants.NativeFocusedQuestPoolMaxCatalogKeys
            && vanillaTotalPool > 0.0)
        {
            ApplyFocusedNativeQuestFloors(
                nativeCatalogWeights,
                vanillaTotalPool,
                wNonKey,
                catalogKeys,
                snapshot,
                settings,
                dynamicCappedKeys,
                finalKeyWeights,
                ref totalModKeyWeight);
        }

        for (int i = 0; i < keyCount; i++)
        {
            double wi = finalKeyWeights[i];
            if (wi > BalanceConstants.MinEmittedPoolWeightEpsilon)
            {
                nonKeyEntries.Add(new ItemDistribution
                {
                    Tpl = catalogKeys[i].Id,
                    RelativeProbability = (float)wi
                });
            }
        }

        return sourceDetails with
        {
            ItemCountDistribution = newCounts ?? sourceDetails.ItemCountDistribution,
            ItemDistribution = nonKeyEntries.ToArray()
        };
    }

    internal HashSet<MongoId> BuildLiveSingleCopyWorldCappedKeys()
    {
        var capped = new HashSet<MongoId>();
        var limitsRoot = _locationConfig.LootMaxSpawnLimits;
        if (limitsRoot == null)
        {
            return capped;
        }

        foreach (var mapLimits in limitsRoot.Values)
        {
            if (mapLimits == null)
            {
                continue;
            }

            foreach (var (tplId, limit) in mapLimits)
            {
                if (limit == BalanceConstants.SingleCopyWorldSpawnCap)
                {
                    capped.Add(tplId);
                }
            }
        }

        return capped;
    }

    public int? GetLiveLootMaxSpawnLimit(string mapKey, MongoId itemTpl)
    {
        var limitsRoot = _locationConfig.LootMaxSpawnLimits;
        if (limitsRoot == null)
        {
            return null;
        }

        if (limitsRoot.TryGetValue(mapKey, out var exactMap) && exactMap.TryGetValue(itemTpl, out int exactLim))
        {
            return exactLim;
        }

        string lower = mapKey.ToLowerInvariant();
        if (limitsRoot.TryGetValue(lower, out var lowerMap) && lowerMap.TryGetValue(itemTpl, out int lowerLim))
        {
            return lowerLim;
        }

        foreach (var (k, dict) in limitsRoot)
        {
            if (string.Equals(k, mapKey, StringComparison.OrdinalIgnoreCase)
                && dict.TryGetValue(itemTpl, out int ciLim))
            {
                return ciLim;
            }
        }

        return null;
    }

    public static double ComputeExpectedItemCount(IEnumerable<ItemCountDistribution>? countDist, int maxSlotCapacity)
    {
        if (countDist == null)
        {
            return 0.0;
        }

        double weightedSum = 0.0;
        double probSum = 0.0;
        foreach (ItemCountDistribution entry in countDist)
        {
            int count = Math.Max(0, entry.Count ?? 0);
            double prob = entry.RelativeProbability ?? 0f;
            if (prob <= 0.0 || double.IsNaN(prob) || double.IsInfinity(prob))
            {
                continue;
            }

            int capped = maxSlotCapacity > 0 ? Math.Min(count, maxSlotCapacity) : count;
            weightedSum += capped * prob;
            probSum += prob;
        }

        return probSum > 0.0 ? (weightedSum / probSum) : 0.0;
    }

    public static double ResolveMapMultiplier(
        string mapId,
        FrozenDictionary<string, double> mapMultipliers,
        string? fallbackMapKey = null)
    {
        if (mapMultipliers.Count == 0)
        {
            return BalanceConstants.NeutralMultiplier;
        }

        if (TryResolveSingleMapMultiplier(mapId, mapMultipliers, out double primary))
        {
            return primary;
        }

        if (!string.IsNullOrWhiteSpace(fallbackMapKey)
            && !string.Equals(fallbackMapKey, mapId, StringComparison.OrdinalIgnoreCase)
            && TryResolveSingleMapMultiplier(fallbackMapKey, mapMultipliers, out double fallback))
        {
            return fallback;
        }

        return BalanceConstants.NeutralMultiplier;
    }

    private static bool TryResolveSingleMapMultiplier(
        string mapId,
        FrozenDictionary<string, double> mapMultipliers,
        out double multiplier)
    {
        if (string.IsNullOrWhiteSpace(mapId))
        {
            multiplier = BalanceConstants.NeutralMultiplier;
            return false;
        }

        if (mapMultipliers.TryGetValue(mapId, out multiplier))
        {
            return true;
        }

        if (BalanceConstants.MapIdToFriendlySlug.TryGetValue(mapId, out string? friendlySlug))
        {
            if (mapMultipliers.TryGetValue(friendlySlug, out multiplier))
            {
                return true;
            }

            if (string.Equals(friendlySlug, "streets", StringComparison.OrdinalIgnoreCase)
                && mapMultipliers.TryGetValue("streets_of_tarkov", out multiplier))
            {
                return true;
            }
        }

        multiplier = BalanceConstants.NeutralMultiplier;
        return false;
    }

    private void ApplyFocusedNativeQuestFloors(
        Dictionary<MongoId, (KeyDescriptor Descriptor, double Weight)> nativeCatalogWeights,
        double vanillaTotalPool,
        double wNonKey,
        IReadOnlyList<KeyDescriptor> catalogKeys,
        RaidSnapshot snapshot,
        ResolvedSettings settings,
        IReadOnlySet<MongoId> dynamicCappedWorldKeys,
        double[] finalKeyWeights,
        ref double totalModKeyWeight)
    {
        FrozenDictionary<MongoId, int> indexById = GetCatalogIndexById(catalogKeys);
        var players = snapshot.ActivePlayers;
        Span<(int Index, double Share)> qualifying = stackalloc (int, double)[BalanceConstants.NativeFocusedQuestPoolMaxCatalogKeys];
        int qCount = 0;

        foreach (var (_, (desc, nativeWeight)) in nativeCatalogWeights)
        {
            if (WeightPipeline.IsGloballyCappedWorldKey(desc, settings, GetLiveLootMaxSpawnLimit, dynamicCappedWorldKeys))
            {
                continue;
            }

            double vanillaShare = nativeWeight / vanillaTotalPool;
            if (desc.QuestIds.Count == 0
                || vanillaShare < BalanceConstants.MinNativeFocusedQuestVanillaShare
                || vanillaShare >= BalanceConstants.MaxNativeFocusedQuestVanillaShare)
            {
                continue;
            }

            bool allOwn = !players.IsDefaultOrEmpty
                          && players.All(p => p.EligibleOwnedKeyIds.Contains(desc.Id));
            if (allOwn || !indexById.TryGetValue(desc.Id, out int idx))
            {
                continue;
            }

            qualifying[qCount++] = (idx, vanillaShare);
        }

        if (qCount == 1)
        {
            var (idx, share) = qualifying[0];
            double ew = EmittedWeight(finalKeyWeights[idx]);
            double wRest = wNonKey + totalModKeyWeight - ew;
            double floorWeight = ClampPoolWeight(wRest * (share / (BalanceConstants.NeutralMultiplier - share)));
            if (floorWeight > finalKeyWeights[idx])
            {
                totalModKeyWeight = (totalModKeyWeight - ew) + EmittedWeight(floorWeight);
                finalKeyWeights[idx] = floorWeight;
            }
        }
        else if (qCount == 2)
        {
            var (idx1, s1) = qualifying[0];
            var (idx2, s2) = qualifying[1];
            double ew1 = EmittedWeight(finalKeyWeights[idx1]);
            double ew2 = EmittedWeight(finalKeyWeights[idx2]);
            double wRest = wNonKey + totalModKeyWeight - ew1 - ew2;
            double denom = BalanceConstants.NeutralMultiplier - (s1 + s2);
            if (denom <= BalanceConstants.MinEmittedPoolWeightEpsilon)
            {
                return;
            }

            double coupled1 = ClampPoolWeight(wRest * (s1 / denom));
            double coupled2 = ClampPoolWeight(wRest * (s2 / denom));

            if (ew1 < coupled1 && ew2 < coupled2)
            {
                finalKeyWeights[idx1] = coupled1;
                finalKeyWeights[idx2] = coupled2;
                totalModKeyWeight = (totalModKeyWeight - ew1 - ew2) + EmittedWeight(coupled1) + EmittedWeight(coupled2);
            }
            else
            {
                double single1 = ClampPoolWeight((wRest + ew2) * (s1 / (BalanceConstants.NeutralMultiplier - s1)));
                double single2 = ClampPoolWeight((wRest + ew1) * (s2 / (BalanceConstants.NeutralMultiplier - s2)));
                if (single1 > finalKeyWeights[idx1])
                {
                    totalModKeyWeight = (totalModKeyWeight - ew1) + EmittedWeight(single1);
                    finalKeyWeights[idx1] = single1;
                }
                else if (single2 > finalKeyWeights[idx2])
                {
                    totalModKeyWeight = (totalModKeyWeight - ew2) + EmittedWeight(single2);
                    finalKeyWeights[idx2] = single2;
                }
            }
        }
    }

    private FrozenDictionary<MongoId, int> GetCatalogIndexById(IReadOnlyList<KeyDescriptor> catalogKeys)
    {
        CatalogIndexCache? cached = Volatile.Read(ref _catalogIndexCache);
        if (cached != null && ReferenceEquals(cached.Keys, catalogKeys))
        {
            return cached.IndexById;
        }

        var map = new Dictionary<MongoId, int>(catalogKeys.Count);
        for (int i = 0; i < catalogKeys.Count; i++)
        {
            map[catalogKeys[i].Id] = i;
        }

        FrozenDictionary<MongoId, int> frozen = map.ToFrozenDictionary();
        Volatile.Write(ref _catalogIndexCache, new CatalogIndexCache(catalogKeys, frozen));
        return frozen;
    }

    private static ContainerBaseline CreateBaseline(StaticLootDetails details)
    {
        ItemCountDistribution[]? vanillaCounts = details.ItemCountDistribution?
            .Select(static c => new ItemCountDistribution
            {
                Count = c.Count,
                RelativeProbability = c.RelativeProbability,
                ExtensionData = c.ExtensionData
            })
            .ToArray();

        ItemDistribution[] vanillaItems = (details.ItemDistribution ?? [])
            .Select(static i => new ItemDistribution
            {
                Tpl = i.Tpl,
                RelativeProbability = i.RelativeProbability,
                ExtensionData = i.ExtensionData
            })
            .ToArray();

        return new ContainerBaseline(vanillaCounts, vanillaItems);
    }

    private static double EmittedWeight(double weight) =>
        weight > BalanceConstants.MinEmittedPoolWeightEpsilon ? weight : 0.0;

    private static double ClampPoolWeight(double weight) =>
        Math.Clamp(weight, 0.0, BalanceConstants.MaxEmittedPoolWeight);

    private IReadOnlySet<MongoId> GetInactiveSeasonalItems()
    {
        if (_seasonalEventService == null)
        {
            return FrozenSet<MongoId>.Empty;
        }

        HashSet<MongoId>? live = _seasonalEventService.GetInactiveSeasonalEventItems();
        return live != null ? live : FrozenSet<MongoId>.Empty;
    }
}
