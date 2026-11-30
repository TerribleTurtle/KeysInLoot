using System.Collections.Frozen;
using DynamicKeyLoot.Core;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Spt.Tables;

namespace DynamicKeyLoot.Features;

/// <summary>
/// Snapshots vanilla container <c>MaxCount</c> limits at startup and—only when
/// <c>overrideLootDistribution</c> is enabled—updates Jacket, Duffle Bag, and Dead Scav grids/caps
/// (<c>ADR-01</c>, <c>REQ-06</c>).
/// <para>
/// Across all 3 built-in presets, <c>2x2</c> Jacket grids remain 100% untouched (<c>Hardcore</c> &amp;
/// <c>Balanced</c> leave counts/grids completely vanilla; <c>Casual</c> raises Jacket <c>MaxCount</c> to <c>2</c>
/// on the untouched <c>2x2</c> grid so its 28% 2-item roll can spawn a second item). Filing Cabinet Drawers,
/// Safes, and <c>customContainerTargets</c> are never grid-modified.
/// </para>
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class ContainerGridFeature : IStartupFeature
{
    private readonly IConfigProvider _configProvider;
    private readonly TemplateTable _templateTable;
    private readonly ISptLogger<ContainerGridFeature> _logger;

    private FrozenDictionary<MongoId, int> _vanillaMaxCounts = FrozenDictionary<MongoId, int>.Empty;
    private FrozenDictionary<MongoId, int> _postGridMaxCounts = FrozenDictionary<MongoId, int>.Empty;
    private FrozenDictionary<MongoId, int> _vanillaGridAreas = FrozenDictionary<MongoId, int>.Empty;
    private FrozenDictionary<MongoId, int> _postGridAreas = FrozenDictionary<MongoId, int>.Empty;

    public int Order => BalanceConstants.ContainerGridFeatureOrder;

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
        var vanillaCaps = new Dictionary<MongoId, int>();
        var postCaps = new Dictionary<MongoId, int>();
        var vanillaAreas = new Dictionary<MongoId, int>();
        var postAreas = new Dictionary<MongoId, int>();

        // Snapshot all 9 built-in target containers + any CustomContainerTargets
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
            vanillaCaps[cid] = oldCap;
            vanillaAreas[cid] = oldArea;

            if (!settings.Enabled || !settings.OverrideLootDistribution || !IsResizableFamily(family))
            {
                postCaps[cid] = oldCap;
                postAreas[cid] = oldArea;
                continue;
            }

            int targetMinH = Math.Clamp(settings.MinCellsH, BalanceConstants.MinContainerGridCells, BalanceConstants.MaxContainerGridCells);
            int targetMinV = Math.Clamp(settings.MinCellsV, BalanceConstants.MinContainerGridCells, BalanceConstants.MaxContainerGridCells);
            int newH = Math.Max(oldH, targetMinH);
            int newV = Math.Max(oldV, targetMinV);
            bool gridExpanded = newH > oldH || newV > oldV;

            gridProps.CellsH = newH;
            gridProps.CellsV = newV;

            int maxConfiguredCount = GetMaxConfiguredItemCount(family, settings);
            int newCap = gridExpanded
                ? Math.Max(oldCap, Math.Max(maxConfiguredCount, newH * newV))
                : Math.Max(oldCap, maxConfiguredCount);

            if (newCap != oldCap)
            {
                gridProps.MaxCount = newCap;
            }

            postCaps[cid] = ReadEffectiveMaxCount(gridProps, newH, newV);
            postAreas[cid] = newH * newV;
        }

        foreach (MongoId customId in settings.CustomContainerTargets.Keys)
        {
            if (vanillaCaps.ContainsKey(customId)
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
                int cap = ReadEffectiveMaxCount(cgp, ch, cv);
                vanillaCaps[customId] = cap;
                postCaps[customId] = cap;
                vanillaAreas[customId] = area;
                postAreas[customId] = area;
            }
        }

        _vanillaMaxCounts = vanillaCaps.ToFrozenDictionary();
        _postGridMaxCounts = postCaps.ToFrozenDictionary();
        _vanillaGridAreas = vanillaAreas.ToFrozenDictionary();
        _postGridAreas = postAreas.ToFrozenDictionary();

        if (settings.DebugLogs)
        {
            _logger.Info($"[DynamicKeyLoot] Snapshot container grid caps for {_postGridMaxCounts.Count} container templates (overrideLootDistribution: {settings.OverrideLootDistribution}).");
        }
    }

    public int GetVanillaMaxCount(MongoId containerId)
    {
        if (_vanillaMaxCounts.TryGetValue(containerId, out int cached))
        {
            return cached;
        }

        return ReadLiveContainerMaxCount(containerId);
    }

    public int GetPostGridMaxCount(MongoId containerId)
    {
        if (_postGridMaxCounts.TryGetValue(containerId, out int cached))
        {
            return cached;
        }

        return ReadLiveContainerMaxCount(containerId);
    }

    public int GetVanillaGridArea(MongoId containerId)
    {
        if (_vanillaGridAreas.TryGetValue(containerId, out int cached))
        {
            return cached;
        }

        return ReadLiveContainerGridArea(containerId);
    }

    public int GetPostGridArea(MongoId containerId)
    {
        if (_postGridAreas.TryGetValue(containerId, out int cached))
        {
            return cached;
        }

        return ReadLiveContainerGridArea(containerId);
    }

    private int ReadLiveContainerMaxCount(MongoId containerId)
    {
        if (_templateTable.Items.TryGetValue(containerId, out TemplateItem? tpl)
            && tpl.Properties?.Grids?.FirstOrDefault()?.Properties is { } gp)
        {
            int h = Math.Max(BalanceConstants.DefaultFallbackGridDimension, gp.CellsH ?? BalanceConstants.DefaultFallbackGridDimension);
            int v = Math.Max(BalanceConstants.DefaultFallbackGridDimension, gp.CellsV ?? BalanceConstants.DefaultFallbackGridDimension);
            return ReadEffectiveMaxCount(gp, h, v);
        }

        return 0;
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
            ContainerFamily.Jacket => settings.JacketsItemCounts,
            ContainerFamily.DuffleBag => settings.DuffleBagsItemCounts,
            ContainerFamily.DeadScav => settings.DeadScavsItemCounts,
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
