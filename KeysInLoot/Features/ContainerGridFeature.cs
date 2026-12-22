using System.Collections.Frozen;
using KeysInLoot.Core;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Spt.Tables;

namespace KeysInLoot.Features;

/// <summary>
/// Snapshots vanilla container grid areas (<c>CellsH * CellsV</c>) at startup and—only when
/// <c>overrideLootDistribution</c> is enabled—updates Jacket, Duffle Bag, and Dead Scav grids/caps.
/// <para>
/// <c>Hardcore</c>, <c>Balanced</c>, and <c>Casual</c> keep <c>2x2</c> Jacket grids 100% untouched
/// (<c>Hardcore</c> &amp; <c>Balanced</c> leave counts/grids completely vanilla; <c>Casual</c> raises Jacket
/// <c>MaxCount</c> to <c>2</c> on the untouched <c>2x2</c> grid for EFT client UX). <c>Maniac</c> expands
/// Jackets to <c>3x3</c> (<c>MaxCount = 9</c>) and raises standard Duffle <c>MaxCount</c> from <c>3</c> to <c>4</c>
/// for its additive item-count rolls while keeping uncapped (<c>MaxCount &lt;= 0</c>) templates uncapped.
/// Filing Cabinet Drawers, Safes, and <c>customContainerTargets</c> are never grid-modified.
/// </para>
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class ContainerGridFeature : IStartupFeature, IPostLoadFeature, IContainerGridProvider
{
    private sealed record GridAreaSnapshot(
        FrozenDictionary<MongoId, int> VanillaAreas,
        FrozenDictionary<MongoId, int> PostAreas);

    private static readonly GridAreaSnapshot EmptySnapshot = new(
        FrozenDictionary<MongoId, int>.Empty,
        FrozenDictionary<MongoId, int>.Empty);

    private readonly IConfigProvider _configProvider;
    private readonly TemplateTable _templateTable;
    private readonly ISptLogger<ContainerGridFeature> _logger;
    private readonly HashSet<MongoId> _resizedByMod = [];

    private GridAreaSnapshot _snapshot = EmptySnapshot;

    public int Order => BalanceConstants.ContainerGridFeatureOrder;
    public int PostLoadOrder => BalanceConstants.ContainerGridPostLoadOrder;

    public void OnPostLoad() => RefreshPostLoad();

    public ContainerGridFeature(
        IConfigProvider configProvider,
        TemplateTable templateTable,
        ISptLogger<ContainerGridFeature> logger)
    {
        _configProvider = configProvider;
        _templateTable = templateTable;
        _logger = logger;
    }

    public void Apply()
    {
        ResolvedSettings settings = _configProvider.Settings;
        var vanillaAreas = new Dictionary<MongoId, int>();
        var postAreas = new Dictionary<MongoId, int>();
        _resizedByMod.Clear();

        // Snapshot all 10 built-in target containers + any CustomContainerTargets
        foreach (var (cid, family) in BalanceConstants.TargetContainersByTemplateId)
        {
            if (!_templateTable.Items.TryGetValue(cid, out TemplateItem? tpl))
            {
                continue;
            }

            GridProperties? gridProps = tpl.Properties?.Grids?.FirstOrDefault()?.Properties;
            if (gridProps == null)
            {
                continue;
            }

            int oldH = Math.Max(BalanceConstants.DefaultFallbackGridDimension, gridProps.CellsH ?? BalanceConstants.DefaultFallbackGridDimension);
            int oldV = Math.Max(BalanceConstants.DefaultFallbackGridDimension, gridProps.CellsV ?? BalanceConstants.DefaultFallbackGridDimension);
            int oldArea = oldH * oldV;
            int oldCap = ReadEffectiveMaxCount(gridProps, oldH, oldV);
            vanillaAreas[cid] = oldArea;

            if (!settings.Enabled || !settings.Distribution.OverrideLootDistribution || !IsResizableFamily(family))
            {
                postAreas[cid] = oldArea;
                continue;
            }

            int targetMinH = Math.Clamp(settings.Distribution.MinCellsH, BalanceConstants.MinContainerGridCells, BalanceConstants.MaxContainerGridCells);
            int targetMinV = Math.Clamp(settings.Distribution.MinCellsV, BalanceConstants.MinContainerGridCells, BalanceConstants.MaxContainerGridCells);
            int newH = Math.Max(oldH, targetMinH);
            int newV = Math.Max(oldV, targetMinV);
            bool gridExpanded = newH > oldH || newV > oldV;

            gridProps.CellsH = newH;
            gridProps.CellsV = newV;
            if (gridExpanded)
            {
                _resizedByMod.Add(cid);
            }

            int maxConfiguredCount = GetMaxConfiguredItemCount(family, settings);
            int newCap = gridExpanded
                ? Math.Max(oldCap, Math.Max(maxConfiguredCount, newH * newV))
                : Math.Max(oldCap, maxConfiguredCount);

            if (gridProps.MaxCount is > 0 && newCap != oldCap)
            {
                gridProps.MaxCount = newCap;
            }

            postAreas[cid] = newH * newV;
        }

        foreach (MongoId customId in settings.CustomContainerTargets.Keys)
        {
            if (vanillaAreas.ContainsKey(customId)
                || !_templateTable.Items.TryGetValue(customId, out TemplateItem? customTpl))
            {
                continue;
            }

            GridProperties? cgp = customTpl.Properties?.Grids?.FirstOrDefault()?.Properties;
            if (cgp != null)
            {
                int ch = Math.Max(BalanceConstants.DefaultFallbackGridDimension, cgp.CellsH ?? BalanceConstants.DefaultFallbackGridDimension);
                int cv = Math.Max(BalanceConstants.DefaultFallbackGridDimension, cgp.CellsV ?? BalanceConstants.DefaultFallbackGridDimension);
                int area = ch * cv;
                vanillaAreas[customId] = area;
                postAreas[customId] = area;
            }
        }

        Volatile.Write(ref _snapshot, new GridAreaSnapshot(vanillaAreas.ToFrozenDictionary(), postAreas.ToFrozenDictionary()));

        if (settings.DebugLogs)
        {
            _logger.Info($"[KeysInLoot] Snapshot container grid areas for {postAreas.Count} container templates (overrideLootDistribution: {settings.Distribution.OverrideLootDistribution}).");
        }
    }

    /// <summary>
    /// Non-destructive <c>PostLoad</c> (<c>1,000,000</c>) refresh that captures late-mod (<c>500,001..999,999</c>)
    /// container grid resizes and late-added <c>customContainerTargets</c> without re-expanding templates or
    /// clobbering pre-mod vanilla areas for containers resized by Keys In Loot during <see cref="Apply"/>.
    /// </summary>
    public void RefreshPostLoad()
    {
        ResolvedSettings settings = _configProvider.Settings;
        if (!settings.Enabled)
        {
            return;
        }

        GridAreaSnapshot current = Volatile.Read(ref _snapshot);
        var vanillaAreas = new Dictionary<MongoId, int>(current.VanillaAreas);
        var postAreas = new Dictionary<MongoId, int>(current.PostAreas);

        int updatedCount = 0;
        foreach (MongoId cid in BalanceConstants.TargetContainersByTemplateId.Keys)
        {
            if (RefreshSingleContainer(cid, vanillaAreas, postAreas))
            {
                updatedCount++;
            }
        }

        foreach (MongoId customId in settings.CustomContainerTargets.Keys)
        {
            if (BalanceConstants.TargetContainersByTemplateId.ContainsKey(customId))
            {
                continue;
            }

            if (RefreshSingleContainer(customId, vanillaAreas, postAreas))
            {
                updatedCount++;
            }
        }

        Volatile.Write(ref _snapshot, new GridAreaSnapshot(vanillaAreas.ToFrozenDictionary(), postAreas.ToFrozenDictionary()));

        if (settings.DebugLogs && updatedCount > 0)
        {
            _logger.Info($"[KeysInLoot] Refreshed {updatedCount} container grid area(s) at PostLoad.");
        }
    }

    public int GetVanillaGridArea(MongoId containerId)
    {
        if (Volatile.Read(ref _snapshot).VanillaAreas.TryGetValue(containerId, out int cached))
        {
            return cached;
        }

        return ReadLiveContainerGridArea(containerId);
    }

    public int GetPostGridArea(MongoId containerId)
    {
        if (Volatile.Read(ref _snapshot).PostAreas.TryGetValue(containerId, out int cached))
        {
            return cached;
        }

        return ReadLiveContainerGridArea(containerId);
    }

    private bool RefreshSingleContainer(
        MongoId containerId,
        Dictionary<MongoId, int> vanillaAreas,
        Dictionary<MongoId, int> postAreas)
    {
        if (!_templateTable.Items.TryGetValue(containerId, out TemplateItem? tpl)
            || tpl.Properties?.Grids?.FirstOrDefault()?.Properties is not { } gp)
        {
            return false;
        }

        int liveH = Math.Max(BalanceConstants.DefaultFallbackGridDimension, gp.CellsH ?? BalanceConstants.DefaultFallbackGridDimension);
        int liveV = Math.Max(BalanceConstants.DefaultFallbackGridDimension, gp.CellsV ?? BalanceConstants.DefaultFallbackGridDimension);
        int liveArea = liveH * liveV;

        bool changed = !postAreas.TryGetValue(containerId, out int prevPost) || prevPost != liveArea;

        // Only containers whose grid KeysInLoot itself expanded in Apply() must retain their frozen pre-mod vanilla area.
        // Containers never resized by KeysInLoot (or newly discovered at PostLoad) reflect live external/late-mod areas.
        if (!_resizedByMod.Contains(containerId) || !vanillaAreas.ContainsKey(containerId))
        {
            if (!vanillaAreas.TryGetValue(containerId, out int prevVanilla) || prevVanilla != liveArea)
            {
                changed = true;
            }

            vanillaAreas[containerId] = liveArea;
        }

        postAreas[containerId] = liveArea;
        return changed;
    }

    private int ReadLiveContainerGridArea(MongoId containerId)
    {
        if (_templateTable.Items.TryGetValue(containerId, out TemplateItem? tpl)
            && tpl.Properties?.Grids?.FirstOrDefault()?.Properties is { } gp)
        {
            int h = Math.Max(BalanceConstants.DefaultFallbackGridDimension, gp.CellsH ?? BalanceConstants.DefaultFallbackGridDimension);
            int v = Math.Max(BalanceConstants.DefaultFallbackGridDimension, gp.CellsV ?? BalanceConstants.DefaultFallbackGridDimension);
            return h * v;
        }

        return 0;
    }

    private static int ReadEffectiveMaxCount(GridProperties gp, int cellsH, int cellsV)
    {
        int area = cellsH * cellsV;
        if (gp.MaxCount.HasValue && gp.MaxCount.Value > 0)
        {
            return Math.Min(area, (int)gp.MaxCount.Value);
        }

        return area;
    }

    private static bool IsResizableFamily(ContainerFamily family) =>
        family is ContainerFamily.Jacket or ContainerFamily.DuffleBag or ContainerFamily.DeadScav;

    private static int GetMaxConfiguredItemCount(ContainerFamily family, ResolvedSettings settings)
    {
        IReadOnlyList<ItemCountWeight>? dist = family switch
        {
            ContainerFamily.Jacket => settings.Distribution.JacketsItemCounts,
            ContainerFamily.DuffleBag => settings.Distribution.DuffleBagsItemCounts,
            ContainerFamily.DeadScav => settings.Distribution.DeadScavsItemCounts,
            _ => null
        };

        if (dist is not { Count: > 0 })
        {
            return 0;
        }

        int maxCount = 0;
        foreach (ItemCountWeight entry in dist)
        {
            if (entry.RelativeProbability > 0f && entry.Count > maxCount)
            {
                maxCount = entry.Count;
            }
        }

        return maxCount;
    }
}
