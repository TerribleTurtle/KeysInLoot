using System.Collections.Frozen;
using System.Globalization;
using System.Runtime.CompilerServices;
using KeysInLoot.Core;
using KeysInLoot.Diagnostics;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Spt.Config;
using SPTarkov.Server.Core.Services.Items;
using SPTarkov.Server.Core.Services.Server;

namespace KeysInLoot.Features;

/// <summary>
/// Registers raid-time <c>Location.StaticLoot.AddTransformer</c> callbacks that inject self-calibrating
/// <c>float?</c> key weights across the 10 vanilla container templates (plus optional <c>customContainerTargets</c>),
/// calibrating against post-level mass <c>M1</c> and <c>CellsH * CellsV</c> grid areas, preserving focused native
/// quest-key floors while unowned across cached pools, and enforcing the global <c>cap=1</c> world-key guard.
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

    private readonly record struct PartitionedContainerPool(
        List<ItemDistribution> NonKeyEntries,
        Dictionary<MongoId, (KeyDescriptor Descriptor, double Weight)> NativeCatalogWeights,
        double NonKeyWeight,
        double NativeCatalogWeightSum);

    private readonly ConditionalWeakTable<StaticLootDetails, ContainerBaseline> _baselines = new();
    private readonly IConfigProvider _configProvider;
    private readonly IKeyCatalog _keyCatalog;
    private readonly IRaidSnapshotProvider _snapshotProvider;
    private readonly WeightPipeline _weightPipeline;
    private readonly IContainerGridProvider _gridProvider;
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
        IContainerGridProvider gridProvider,
        ItemFilterService itemFilterService,
        LocationConfig locationConfig,
        SeasonalEventService seasonalEventService,
        ISptLogger<ContainerLootFeature> logger)
        : this(
            configProvider,
            keyCatalog,
            snapshotProvider,
            weightPipeline,
            gridProvider,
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
        IContainerGridProvider gridProvider,
        ItemFilterService itemFilterService,
        LocationConfig locationConfig,
        ISptLogger<ContainerLootFeature> logger,
        SeasonalEventService? seasonalEventService = null)
    {
        _configProvider = configProvider;
        _keyCatalog = keyCatalog;
        _snapshotProvider = snapshotProvider;
        _weightPipeline = weightPipeline;
        _gridProvider = gridProvider;
        _itemFilterService = itemFilterService;
        _locationConfig = locationConfig;
        _logger = logger;
        _seasonalEventService = seasonalEventService;
    }

    public void Register(string mapId, Location location, string? fallbackMapKey = null)
    {
        if (location.StaticLoot == null || MapSlugResolver.IsNonExtractiveLocation(location, mapId, fallbackMapKey))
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

                RaidReceiptContext? receiptCtx = settings.DebugLogs ? RaidReceiptContext.Current : null;
                RaidSnapshot snapshot = _snapshotProvider.Capture(mapId);
                IReadOnlySet<MongoId> inactiveSeasonal = GetInactiveSeasonalItems();
                HashSet<MongoId> liveCappedWorldKeys = BuildLiveSingleCopyWorldCappedKeys();
                Dictionary<MongoId, StaticLootDetails>? clonedStaticLoot = null;
                int calibratedContainers = 0;
                int maxClampHits = 0;

                foreach (var (cid, family) in BalanceConstants.TargetContainersByTemplateId)
                {
                    if (staticLoot.TryGetValue(cid, out StaticLootDetails? details) && details != null)
                    {
                        clonedStaticLoot ??= new Dictionary<MongoId, StaticLootDetails>(staticLoot, staticLoot.Comparer);
                        clonedStaticLoot[cid] = BuildCalibratedContainerViewCore(
                            mapId,
                            cid,
                            family,
                            details,
                            inactiveSeasonal,
                            snapshot,
                            settings,
                            fallbackMapKey,
                            liveCappedWorldKeys,
                            receiptCtx,
                            ref maxClampHits);
                        calibratedContainers++;
                    }
                }

                foreach (MongoId customId in settings.CustomContainerTargets.Keys)
                {
                    if (!BalanceConstants.TargetContainersByTemplateId.ContainsKey(customId)
                        && staticLoot.TryGetValue(customId, out StaticLootDetails? customDetails)
                        && customDetails != null)
                    {
                        clonedStaticLoot ??= new Dictionary<MongoId, StaticLootDetails>(staticLoot, staticLoot.Comparer);
                        clonedStaticLoot[customId] = BuildCalibratedContainerViewCore(
                            mapId,
                            customId,
                            ContainerFamily.Custom,
                            customDetails,
                            inactiveSeasonal,
                            snapshot,
                            settings,
                            fallbackMapKey,
                            liveCappedWorldKeys,
                            receiptCtx,
                            ref maxClampHits);
                        calibratedContainers++;
                    }
                }

                if (receiptCtx != null)
                {
                    receiptCtx.RecordContainerPass(
                        mapId,
                        fallbackMapKey,
                        snapshot,
                        calibratedContainers,
                        liveCappedWorldKeys.Count,
                        maxClampHits);
                }
                else if (settings.DebugLogs)
                {
                    string mapLabel = FormatMapDebugLabel(mapId, fallbackMapKey);
                    string partyDesc = FormatPartyLevelDebugLabel(snapshot.PartyLevel);
                    _logger.Info(
                        $"[KeysInLoot] Evaluated {calibratedContainers} container pool(s) on {mapLabel} (partyLevel: {partyDesc}, activePlayers: {snapshot.ActivePlayers.Length}).");
                }

                return clonedStaticLoot ?? staticLoot;
            }
            catch (Exception ex)
            {
                _logger.Error($"[KeysInLoot] Error transforming StaticLoot for map '{mapId}': {ex}");
            }

            return staticLoot;
        });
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
        int ignoredClampHits = 0;
        return BuildCalibratedContainerViewCore(
            mapId,
            containerId,
            family,
            sourceDetails,
            inactiveSeasonalItems,
            snapshot,
            settings,
            fallbackMapKey,
            liveCappedWorldKeys,
            receiptCtx: null,
            ref ignoredClampHits);
    }

    private StaticLootDetails BuildCalibratedContainerViewCore(
        string mapId,
        MongoId containerId,
        ContainerFamily family,
        StaticLootDetails sourceDetails,
        IReadOnlySet<MongoId> inactiveSeasonalItems,
        RaidSnapshot snapshot,
        ResolvedSettings settings,
        string? fallbackMapKey,
        IReadOnlySet<MongoId>? liveCappedWorldKeys,
        RaidReceiptContext? receiptCtx,
        ref int maxClampHits)
    {
        ContainerBaseline baseline = _baselines.GetValue(sourceDetails, CreateBaseline);
        IReadOnlySet<MongoId> dynamicCappedKeys = liveCappedWorldKeys ?? BuildLiveSingleCopyWorldCappedKeys();

        double effectiveTargetKeysPer100 = ResolveEffectiveContainerTarget(containerId, family, settings);
        var (newCounts, eCal, ePost) = ResolveContainerItemCounts(baseline, containerId, family, settings);

        IReadOnlyList<KeyDescriptor> catalogKeys = _keyCatalog.Keys;
        PartitionedContainerPool pool = PartitionBaselinePool(
            baseline.VanillaItems,
            inactiveSeasonalItems,
            _keyCatalog.ById,
            catalogKeys.Count);

        // If a container has zero calibratable slots or zero non-key items (e.g. a key-only container),
        // restore its pristine vanilla distribution rather than emptying it.
        if (eCal <= 0.0 || pool.NonKeyWeight <= 0.0)
        {
            ItemDistribution[] restoredVanilla = CloneItemDistributions(baseline.VanillaItems);
            return sourceDetails with
            {
                ItemCountDistribution = newCounts ?? sourceDetails.ItemCountDistribution,
                ItemDistribution = restoredVanilla
            };
        }

        double mapMult = ResolveMapMultiplier(mapId, settings.MapMultipliers, fallbackMapKey);
        var (finalKeyWeights, totalModKeyWeight, clampHits) = EvaluateCalibratedKeyWeights(
            catalogKeys,
            family,
            effectiveTargetKeysPer100,
            eCal,
            pool.NonKeyWeight,
            mapMult,
            snapshot,
            settings,
            dynamicCappedKeys);
        if (clampHits > maxClampHits)
        {
            maxClampHits = clampHits;
        }

        // Preserve focused native quest-key share floors while unowned (e.g. Customs Dead Scav Unknown key 2.398%),
        // even when container/map/global multipliers are 0 so zeroing a container or map never soft-locks quests.
        double vanillaTotalPool = pool.NonKeyWeight + pool.NativeCatalogWeightSum;
        if (pool.NativeCatalogWeights.Count is > 0 and <= BalanceConstants.NativeFocusedQuestPoolMaxCatalogKeys
            && vanillaTotalPool > 0.0)
        {
            ApplyFocusedNativeQuestFloors(
                family,
                pool.NativeCatalogWeights,
                vanillaTotalPool,
                pool.NonKeyWeight,
                catalogKeys,
                snapshot,
                settings,
                dynamicCappedKeys,
                finalKeyWeights,
                ref totalModKeyWeight,
                receiptCtx);
        }

        if (receiptCtx != null)
        {
            double totalPoolWeight = pool.NonKeyWeight + totalModKeyWeight;
            double expectedKeysPer100 = totalPoolWeight > 0.0
                ? BalanceConstants.PerHundredContainersDivisor * ePost * (totalModKeyWeight / totalPoolWeight)
                : 0.0;
            receiptCtx.RecordCalibratedContainer(new ContainerCalibrationDiagnostic(
                family,
                containerId,
                expectedKeysPer100));
        }

        for (int i = 0; i < catalogKeys.Count; i++)
        {
            double wi = finalKeyWeights[i];
            if (wi > BalanceConstants.MinEmittedPoolWeightEpsilon)
            {
                pool.NonKeyEntries.Add(new ItemDistribution
                {
                    Tpl = catalogKeys[i].Id,
                    RelativeProbability = (float)wi
                });
            }
        }

        return sourceDetails with
        {
            ItemCountDistribution = newCounts ?? sourceDetails.ItemCountDistribution,
            ItemDistribution = pool.NonKeyEntries.ToArray()
        };
    }

    internal HashSet<MongoId> BuildLiveSingleCopyWorldCappedKeys() =>
        CollectLiveSingleCopyWorldCappedKeys(_locationConfig);

    internal static HashSet<MongoId> CollectLiveSingleCopyWorldCappedKeys(LocationConfig? locationConfig)
    {
        var capped = new HashSet<MongoId>();
        var limitsRoot = locationConfig?.LootMaxSpawnLimits;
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
        string? fallbackMapKey = null) =>
        MapSlugResolver.ResolveMapMultiplier(mapId, mapMultipliers, fallbackMapKey);

    internal static string FormatMapDebugLabel(string mapId, string? fallbackMapKey = null)
    {
        if (BalanceConstants.MapIdToFriendlySlug.TryGetValue(mapId, out string? slug)
            || (!string.IsNullOrWhiteSpace(fallbackMapKey)
                && BalanceConstants.MapIdToFriendlySlug.TryGetValue(fallbackMapKey, out slug)))
        {
            return string.Equals(slug, mapId, StringComparison.OrdinalIgnoreCase)
                ? $"'{slug}'"
                : $"'{slug}' ({mapId})";
        }

        return !string.IsNullOrWhiteSpace(fallbackMapKey)
               && !string.Equals(fallbackMapKey, mapId, StringComparison.OrdinalIgnoreCase)
            ? $"'{fallbackMapKey}' ({mapId})"
            : $"'{mapId}'";
    }

    internal static string FormatPartyLevelDebugLabel(int? partyLevel) =>
        partyLevel.HasValue
            ? partyLevel.Value.ToString(CultureInfo.InvariantCulture)
            : "default (no active profile)";

    private static double ResolveEffectiveContainerTarget(
        MongoId containerId,
        ContainerFamily family,
        ResolvedSettings settings)
    {
        if (family == ContainerFamily.Custom)
        {
            return settings.CustomContainerTargets.GetValueOrDefault(containerId, 0.0);
        }

        double baseTarget = settings.TargetKeysPer100.ForFamily(family);
        double containerMult = settings.ContainerMultipliers.GetValueOrDefault(family, BalanceConstants.NeutralMultiplier);
        return baseTarget * containerMult;
    }

    private (ItemCountDistribution[]? NewCounts, double CalibratableSlots, double PostExpectedSlots) ResolveContainerItemCounts(
        ContainerBaseline baseline,
        MongoId containerId,
        ContainerFamily family,
        ResolvedSettings settings)
    {
        bool isCustomContainerTarget = family == ContainerFamily.Custom;
        int vanillaGridArea = _gridProvider.GetVanillaGridArea(containerId);
        int postGridArea = _gridProvider.GetPostGridArea(containerId);
        double eVanilla = ComputeExpectedItemCount(baseline.VanillaCounts, vanillaGridArea);

        IReadOnlyList<ItemCountWeight>? countOverride = (!isCustomContainerTarget && settings.Distribution.OverrideLootDistribution)
            ? family switch
            {
                ContainerFamily.Jacket => settings.Distribution.JacketsItemCounts,
                ContainerFamily.DuffleBag => settings.Distribution.DuffleBagsItemCounts,
                ContainerFamily.DeadScav => settings.Distribution.DeadScavsItemCounts,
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
        bool hasCustomCountOverride = settings.Distribution.HasUserCustomItemCountOverride && countOverride is { Count: > 0 };
        double eCal = (hasCustomCountOverride || isCustomContainerTarget) ? eVanilla : ePost;
        return (newCounts, eCal, ePost);
    }

    private PartitionedContainerPool PartitionBaselinePool(
        ItemDistribution[] vanillaItems,
        IReadOnlySet<MongoId> inactiveSeasonalItems,
        FrozenDictionary<MongoId, KeyDescriptor> catalogById,
        int extraKeyCapacity)
    {
        var nonKeyEntries = new List<ItemDistribution>(vanillaItems.Length + extraKeyCapacity);
        var nativeCatalogWeights = new Dictionary<MongoId, (KeyDescriptor Descriptor, double Weight)>();
        double wNonKey = 0.0;
        double wNativeCatalogSum = 0.0;

        foreach (ItemDistribution entry in vanillaItems)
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

        return new PartitionedContainerPool(nonKeyEntries, nativeCatalogWeights, wNonKey, wNativeCatalogSum);
    }

    private (double[] FinalKeyWeights, double TotalModKeyWeight, int ClampHits) EvaluateCalibratedKeyWeights(
        IReadOnlyList<KeyDescriptor> catalogKeys,
        ContainerFamily family,
        double effectiveTargetKeysPer100,
        double eCal,
        double wNonKey,
        double mapMult,
        RaidSnapshot snapshot,
        ResolvedSettings settings,
        IReadOnlySet<MongoId> dynamicCappedKeys)
    {
        int keyCount = catalogKeys.Count;
        var finalKeyWeights = new double[keyCount];
        double totalModKeyWeight = 0.0;

        if (effectiveTargetKeysPer100 <= 0.0
            || settings.SpawnWeightMultiplier <= 0.0
            || mapMult <= 0.0)
        {
            return (finalKeyWeights, 0.0, 0);
        }

        ContainerWeightResult weightResult = _weightPipeline.EvaluateContainer(
            catalogKeys,
            family,
            snapshot,
            settings,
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
            double wf = weightResult.FinalWeights[i];
            double wi = wf > 0.0 ? ClampPoolWeight(alpha * wf) : 0.0;
            finalKeyWeights[i] = wi;
            totalModKeyWeight += EmittedWeight(wi);
        }

        double maxTotalKeyWeight = ClampPoolWeight(
            wNonKey * (BalanceConstants.MaxContainerPerSlotKeyShare / (BalanceConstants.NeutralMultiplier - BalanceConstants.MaxContainerPerSlotKeyShare)));
        if (totalModKeyWeight > maxTotalKeyWeight && maxTotalKeyWeight > 0.0)
        {
            double scale = maxTotalKeyWeight / totalModKeyWeight;
            totalModKeyWeight = 0.0;
            for (int i = 0; i < keyCount; i++)
            {
                double scaled = finalKeyWeights[i] > 0.0 ? ClampPoolWeight(finalKeyWeights[i] * scale) : 0.0;
                finalKeyWeights[i] = scaled;
                totalModKeyWeight += EmittedWeight(scaled);
            }
        }

        return (finalKeyWeights, totalModKeyWeight, weightResult.ClampHits);
    }

    private void ApplyFocusedNativeQuestFloors(
        ContainerFamily family,
        Dictionary<MongoId, (KeyDescriptor Descriptor, double Weight)> nativeCatalogWeights,
        double vanillaTotalPool,
        double wNonKey,
        IReadOnlyList<KeyDescriptor> catalogKeys,
        RaidSnapshot snapshot,
        ResolvedSettings settings,
        IReadOnlySet<MongoId> dynamicCappedWorldKeys,
        double[] finalKeyWeights,
        ref double totalModKeyWeight,
        RaidReceiptContext? receiptCtx)
    {
        FrozenDictionary<MongoId, int> indexById = GetCatalogIndexById(catalogKeys);
        var players = snapshot.ActivePlayers;
        Span<(int Index, double Share)> qualifying = stackalloc (int, double)[BalanceConstants.NativeFocusedQuestPoolMaxCatalogKeys];
        int qCount = 0;

        foreach (var (_, (desc, nativeWeight)) in nativeCatalogWeights)
        {
            if (WeightPipeline.IsGloballyCappedWorldKey(desc, settings, dynamicCappedWorldKeys)
                || settings.IsKeyExcluded(desc.Id))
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

            double userMult = settings.GetUserKeyMultiplier(desc.Id);
            double effectiveShare = userMult < BalanceConstants.NeutralMultiplier
                ? vanillaShare * userMult
                : vanillaShare;

            bool allOwn = !players.IsDefaultOrEmpty
                          && players.All(p => p.EligibleOwnedKeyIds.Contains(desc.Id));
            receiptCtx?.RecordNativeQuestFloor(new NativeQuestFloorDiagnostic(
                family,
                desc.Name,
                desc.Id,
                effectiveShare * BalanceConstants.PerHundredContainersDivisor,
                IsActive: !allOwn));

            if (allOwn || !indexById.TryGetValue(desc.Id, out int idx))
            {
                continue;
            }

            qualifying[qCount++] = (idx, effectiveShare);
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

    private static ContainerBaseline CreateBaseline(StaticLootDetails details) =>
        new(
            details.ItemCountDistribution?
                .Select(static c => new ItemCountDistribution
                {
                    Count = c.Count,
                    RelativeProbability = c.RelativeProbability,
                    ExtensionData = c.ExtensionData
                })
                .ToArray(),
            CloneItemDistributions(details.ItemDistribution ?? []));

    private static ItemDistribution[] CloneItemDistributions(IEnumerable<ItemDistribution> source) =>
        source
            .Select(static i => new ItemDistribution
            {
                Tpl = i.Tpl,
                RelativeProbability = i.RelativeProbability,
                ExtensionData = i.ExtensionData
            })
            .ToArray();

    private static double EmittedWeight(double weight) =>
        weight > BalanceConstants.MinEmittedPoolWeightEpsilon ? weight : 0.0;

    private static double ClampPoolWeight(double weight) =>
        double.IsNaN(weight) ? 0.0 : Math.Clamp(weight, 0.0, BalanceConstants.MaxEmittedPoolWeight);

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
