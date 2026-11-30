using System.Collections.Frozen;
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
/// calibrating against post-level mass <c>M1</c>, preserving focused native quest-key floors while unowned,
/// and enforcing the global <c>cap=1</c> world-key guard (<c>ADR-01</c>, <c>ADR-04</c>, <c>ADR-07</c>, <c>ADR-11</c>).
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class ContainerLootFeature : ILocationFeature
{
    private static readonly FrozenSet<MongoId> FallbackInactiveSeasonalItems = CreateFallbackInactiveSeasonalSet();

    private readonly IConfigProvider _configProvider;
    private readonly IKeyCatalog _keyCatalog;
    private readonly IRaidSnapshotProvider _snapshotProvider;
    private readonly WeightPipeline _weightPipeline;
    private readonly ContainerGridFeature _gridFeature;
    private readonly ItemFilterService _itemFilterService;
    private readonly LocationConfig _locationConfig;
    private readonly SeasonalEventService? _seasonalEventService;
    private readonly ISptLogger<ContainerLootFeature> _logger;

    public int Order => BalanceConstants.ContainerLootFeatureOrder;

    public ContainerLootFeature(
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

                foreach (var (cid, family) in BalanceConstants.TargetContainersByTemplateId)
                {
                    if (staticLoot.TryGetValue(cid, out StaticLootDetails? details) && details != null)
                    {
                        ApplyContainerCalibration(
                            mapId,
                            cid,
                            family,
                            details,
                            inactiveSeasonal,
                            snapshot,
                            settings,
                            fallbackMapKey);
                    }
                }

                foreach (MongoId customId in settings.CustomContainerTargets.Keys)
                {
                    if (!BalanceConstants.TargetContainersByTemplateId.ContainsKey(customId)
                        && staticLoot.TryGetValue(customId, out StaticLootDetails? customDetails)
                        && customDetails != null)
                    {
                        ApplyContainerCalibration(
                            mapId,
                            customId,
                            ContainerFamily.Custom,
                            customDetails,
                            inactiveSeasonal,
                            snapshot,
                            settings,
                            fallbackMapKey);
                    }
                }

                if (settings.DebugLogs)
                {
                    _logger.Info(
                        $"[DynamicKeyLoot] Evaluated container pools on '{mapId}' (partyLevel: {snapshot.PartyLevel?.ToString() ?? "none"}, activePlayers: {snapshot.ActivePlayers.Length}).");
                }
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
        bool isCustomContainerTarget = family == ContainerFamily.Custom;
        double baseTarget = isCustomContainerTarget
            ? settings.CustomContainerTargets.GetValueOrDefault(containerId, 0.0)
            : settings.TargetKeysPer100.ForFamily(family);

        double containerMult = isCustomContainerTarget
            ? BalanceConstants.NeutralMultiplier
            : settings.ContainerMultipliers.GetValueOrDefault(family, BalanceConstants.NeutralMultiplier);

        double effectiveTargetKeysPer100 = baseTarget * containerMult;

        int vanillaMaxCount = _gridFeature.GetVanillaMaxCount(containerId);
        int postGridMaxCount = _gridFeature.GetPostGridMaxCount(containerId);

        double eVanilla = ComputeExpectedItemCount(details.ItemCountDistribution, vanillaMaxCount);

        IReadOnlyList<ItemCountWeight>? countOverride = (!isCustomContainerTarget && settings.OverrideLootDistribution)
            ? family switch
            {
                ContainerFamily.Jacket => settings.JacketsItemCounts,
                ContainerFamily.DuffleBag => settings.DuffleBagsItemCounts,
                ContainerFamily.DeadScav => settings.DeadScavsItemCounts,
                _ => null
            }
            : null;

        if (countOverride is { Count: > 0 })
        {
            details.ItemCountDistribution = countOverride
                .Select(static c => new ItemCountDistribution
                {
                    Count = c.Count,
                    RelativeProbability = c.RelativeProbability
                })
                .ToArray();
        }

        double ePost = ComputeExpectedItemCount(details.ItemCountDistribution, postGridMaxCount);
        bool hasCustomCountOverride = settings.HasUserCustomItemCountOverride && countOverride is { Count: > 0 };
        double eCal = (hasCustomCountOverride || isCustomContainerTarget) ? eVanilla : ePost;

        IReadOnlyList<KeyDescriptor> catalogKeys = _keyCatalog.Keys;
        FrozenDictionary<MongoId, KeyDescriptor> catalogById = _keyCatalog.ById;

        var nonKeyEntries = new List<ItemDistribution>();
        var nativeCatalogEntries = new List<(KeyDescriptor Descriptor, double Weight)>();
        double wNonKey = 0.0;
        double wNativeCatalogSum = 0.0;

        foreach (ItemDistribution entry in details.ItemDistribution ?? [])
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
                    nativeCatalogEntries.Add((catDesc, relProb));
                    wNativeCatalogSum += relProb;
                }

                continue;
            }

            nonKeyEntries.Add(entry);
            if (isActiveSpawnable)
            {
                wNonKey += relProb;
            }
        }

        if (eCal <= 0.0
            || wNonKey <= 0.0
            || effectiveTargetKeysPer100 <= 0.0
            || settings.SpawnWeightMultiplier <= 0.0)
        {
            details.ItemDistribution = nonKeyEntries.ToArray();
            return;
        }

        double mapMult = ResolveMapMultiplier(mapId, settings.MapMultipliers, fallbackMapKey);
        if (mapMult <= 0.0)
        {
            details.ItemDistribution = nonKeyEntries.ToArray();
            return;
        }

        ContainerWeightResult weightResult = _weightPipeline.EvaluateContainer(
            catalogKeys,
            family,
            snapshot,
            settings,
            GetLiveLootMaxSpawnLimit);

        double s0 = Math.Clamp(
            effectiveTargetKeysPer100 / (BalanceConstants.PerHundredContainersDivisor * eCal),
            0.0,
            BalanceConstants.MaxContainerPerSlotKeyShare);
        double rho0 = s0 / (BalanceConstants.NeutralMultiplier - s0);
        double alpha = weightResult.LevelMassM1 > 0.0
            ? (wNonKey * rho0 * settings.SpawnWeightMultiplier * mapMult) / weightResult.LevelMassM1
            : 0.0;

        int keyCount = catalogKeys.Count;
        var finalKeyWeights = new double[keyCount];
        double totalModKeyWeight = 0.0;

        for (int i = 0; i < keyCount; i++)
        {
            double wi = Math.Clamp(alpha * weightResult.FinalWeights[i], 0.0, BalanceConstants.MaxEmittedPoolWeight);
            finalKeyWeights[i] = wi;
            if (wi > BalanceConstants.MinEmittedPoolWeightEpsilon)
            {
                totalModKeyWeight += wi;
            }
        }

        // Preserve focused native quest-key share floors while unowned (e.g. Customs Dead Scav Unknown key 5.193%)
        double vanillaTotalPool = wNonKey + wNativeCatalogSum;
        if (nativeCatalogEntries.Count is > 0 and <= BalanceConstants.NativeFocusedQuestPoolMaxCatalogKeys
            && vanillaTotalPool > 0.0)
        {
            var players = snapshot.ActivePlayers;
            foreach (var (desc, nativeWeight) in nativeCatalogEntries)
            {
                double vanillaShare = nativeWeight / vanillaTotalPool;
                if (desc.QuestIds.Count == 0
                    || vanillaShare < BalanceConstants.MinNativeFocusedQuestVanillaShare
                    || vanillaShare >= BalanceConstants.MaxNativeFocusedQuestVanillaShare)
                {
                    continue;
                }

                bool allOwn = !players.IsDefaultOrEmpty
                              && players.All(p => p.EligibleOwnedKeyIds.Contains(desc.Id));
                if (allOwn)
                {
                    continue;
                }

                for (int i = 0; i < keyCount; i++)
                {
                    if (catalogKeys[i].Id == desc.Id)
                    {
                        double otherPool = wNonKey + (totalModKeyWeight - finalKeyWeights[i]);
                        double floorWeight = Math.Clamp(
                            otherPool * (vanillaShare / (BalanceConstants.NeutralMultiplier - vanillaShare)),
                            0.0,
                            BalanceConstants.MaxEmittedPoolWeight);
                        if (floorWeight > finalKeyWeights[i])
                        {
                            totalModKeyWeight += (floorWeight - finalKeyWeights[i]);
                            finalKeyWeights[i] = floorWeight;
                        }

                        break;
                    }
                }
            }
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

        details.ItemDistribution = nonKeyEntries.ToArray();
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

    public static double ComputeExpectedItemCount(IEnumerable<ItemCountDistribution>? countDist, int effectiveMaxCount)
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

            int capped = effectiveMaxCount > 0 ? Math.Min(count, effectiveMaxCount) : count;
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

    private IReadOnlySet<MongoId> GetInactiveSeasonalItems()
    {
        if (_seasonalEventService != null)
        {
            try
            {
                HashSet<MongoId>? live = _seasonalEventService.GetInactiveSeasonalEventItems();
                if (live != null)
                {
                    return live;
                }
            }
            catch
            {
                // Fall back to static seasonal item set in headless tests
            }
        }

        return FallbackInactiveSeasonalItems;
    }

    private static FrozenSet<MongoId> CreateFallbackInactiveSeasonalSet()
    {
        try
        {
            var svc = new SeasonalEventService(
                null!, null!, null!, null!, null!, null!, null!, null!,
                null!, null!, null!, null!, null!, null!, null!);
            return svc.GetInactiveSeasonalEventItems().ToFrozenSet();
        }
        catch
        {
            return FrozenSet<MongoId>.Empty;
        }
    }
}
