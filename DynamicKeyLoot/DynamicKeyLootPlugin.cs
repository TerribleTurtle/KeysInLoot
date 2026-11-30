using DynamicKeyLoot.Core;
using DynamicKeyLoot.Features;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Spt.Mod;
using SPTarkov.Server.Core.Models.Spt.Tables;

namespace DynamicKeyLoot;

public record ModMetadata : IModMetadata
{
    public string ModGuid { get; init; } = BalanceConstants.ModGuid;
    public string Name { get; init; } = BalanceConstants.ModName;
    public string Author { get; init; } = BalanceConstants.ModAuthor;
    public SemanticVersioning.Version Version { get; init; } = new(BalanceConstants.ModVersion);
    public SemanticVersioning.Range SptVersion { get; init; } = new(BalanceConstants.SptVersionRange);
    public List<string>? Incompatibilities { get; init; } = [.. BalanceConstants.IncompatibleModGuids];
    public Dictionary<string, SemanticVersioning.Range>? ModDependencies { get; init; }
    public string? Url { get; init; } = BalanceConstants.ModUrl;
    public bool HasPrepatcher { get; init; }
    public string License { get; init; } = BalanceConstants.ModLicense;
    public List<string>? Contributors { get; init; }
}

/// <summary>
/// Early startup phase (<c>499,900</c> = <see cref="OnLoadOrder.HandbookCallbacks"/> - <c>100</c>):
/// hydrates <see cref="IKeyCatalog"/> after early item/durability mods (SVM) and executes
/// <see cref="IStartupFeature"/> modules (<c>EconomyFeature</c>, <c>ContainerGridFeature</c>)
/// before SPT builds Handbook, Trader, and Ragfair caches.
/// </summary>
[Injectable(TypePriority = BalanceConstants.EarlyLoadPriority)]
public sealed class DynamicKeyLootEarlyPlugin(
    IConfigProvider configProvider,
    IKeyCatalog keyCatalog,
    IEnumerable<IStartupFeature> startupFeatures,
    ISptLogger<DynamicKeyLootEarlyPlugin> logger) : IOnLoad
{
    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            ResolvedSettings settings = configProvider.Settings;
            if (!settings.Enabled)
            {
                logger.Warning("[DynamicKeyLoot] Mod is disabled in config.jsonc (enabled: false).");
                return Task.CompletedTask;
            }

            keyCatalog.Hydrate();

            foreach (IStartupFeature feature in startupFeatures.OrderBy(static f => f.Order))
            {
                try
                {
                    feature.Apply();
                }
                catch (Exception ex)
                {
                    logger.Error($"[DynamicKeyLoot] Error in startup feature '{feature.GetType().Name}': {ex}");
                }
            }
        }
        catch (Exception ex)
        {
            logger.Error($"[DynamicKeyLoot] Unhandled error during early initialization: {ex}");
        }

        return Task.CompletedTask;
    }
}

/// <summary>
/// Post-Ragfair snapshot phase (<c>900,100</c> = <see cref="OnLoadOrder.RagfairCallbacks"/> + <c>100</c>):
/// records SPT's exact <c>TemplateTable.Prices</c> and <c>UseHandbookPrice</c> immediately after
/// <c>RagfairCallbacks</c> (<c>900,000</c>) generates base Flea prices (including Hideout craft multipliers
/// and trader buyback floors) and initial NPC offers, before <c>LiveFleaPrices</c> (<c>999,998</c>) runs.
/// </summary>
[Injectable(TypePriority = BalanceConstants.PostRagfairLoadPriority)]
public sealed class DynamicKeyLootPostRagfairPlugin(
    IConfigProvider configProvider,
    EconomyFeature economyFeature,
    ISptLogger<DynamicKeyLootPostRagfairPlugin> logger) : IOnLoad
{
    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (!configProvider.Settings.Enabled)
            {
                return Task.CompletedTask;
            }

            economyFeature.SnapshotPostRagfair();
        }
        catch (Exception ex)
        {
            logger.Error($"[DynamicKeyLoot] Unhandled error during post-Ragfair price snapshot: {ex}");
        }

        return Task.CompletedTask;
    }
}

/// <summary>
/// Late post-load phase (<c>1,000,000</c> = <see cref="OnLoadOrder.PostLoad"/>):
/// re-hydrates <see cref="IKeyCatalog"/> and refreshes <see cref="ContainerGridFeature"/> to pick up
/// late-loaded modded keys, durability edits, and container grid resizes (<c>500,001..999,999</c>),
/// reconciles late Flea/Trader price mods (when custom price multipliers <c>!= 1.0</c>), warns on
/// <c>mapMultipliers</c> keys matching zero loaded locations, and registers per-map
/// <see cref="ILocationFeature"/> transformers across all vanilla and modded maps.
/// </summary>
[Injectable(TypePriority = BalanceConstants.LateLoadPriority)]
public sealed class DynamicKeyLootLatePlugin(
    IConfigProvider configProvider,
    IKeyCatalog keyCatalog,
    LocationTable locationTable,
    EconomyFeature economyFeature,
    ContainerGridFeature gridFeature,
    IEnumerable<ILocationFeature> locationFeatures,
    ISptLogger<DynamicKeyLootLatePlugin> logger) : IOnLoad
{
    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            ResolvedSettings settings = configProvider.Settings;
            if (!settings.Enabled)
            {
                return Task.CompletedTask;
            }

            try
            {
                keyCatalog.Hydrate();
            }
            catch (Exception ex)
            {
                logger.Error($"[DynamicKeyLoot] Error during PostLoad key catalog re-hydration: {ex}");
            }

            try
            {
                gridFeature.RefreshPostLoad();
            }
            catch (Exception ex)
            {
                logger.Error($"[DynamicKeyLoot] Error during PostLoad container grid refresh: {ex}");
            }

            try
            {
                economyFeature.ReconcilePostLoad();
            }
            catch (Exception ex)
            {
                logger.Error($"[DynamicKeyLoot] Error during PostLoad economy reconciliation: {ex}");
            }

            IOrderedEnumerable<ILocationFeature> orderedFeatures = locationFeatures.OrderBy(static f => f.Order);
            int mapCount = 0;
            var loadedMapSlugs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var (mapKey, location) in locationTable.GetDictionary())
            {
                if (location?.StaticLoot == null && location?.LooseLoot == null)
                {
                    continue;
                }

                string resolvedMapId = !string.IsNullOrWhiteSpace(location.Base?.Id)
                    ? location.Base.Id
                    : mapKey;

                CollectMatchableMapSlugs(loadedMapSlugs, resolvedMapId);
                CollectMatchableMapSlugs(loadedMapSlugs, mapKey);

                foreach (ILocationFeature feature in orderedFeatures)
                {
                    try
                    {
                        feature.Register(resolvedMapId, location, mapKey);
                    }
                    catch (Exception ex)
                    {
                        logger.Error($"[DynamicKeyLoot] Failed registering '{feature.GetType().Name}' on map '{mapKey}': {ex}");
                    }
                }

                mapCount++;
            }

            if (mapCount > 0 && settings.MapMultipliers.Count > 0)
            {
                foreach (string configuredMapKey in settings.MapMultipliers.Keys.OrderBy(static k => k, StringComparer.OrdinalIgnoreCase))
                {
                    if (!loadedMapSlugs.Contains(configuredMapKey))
                    {
                        logger.Warning(
                            $"[DynamicKeyLoot] mapMultipliers entry '{configuredMapKey}' in config.jsonc did not match any loaded location in LocationTable (check spelling or use a valid slug like 'customs', 'factory_day', 'laboratory', or a loaded modded map ID).");
                    }
                }
            }

            logger.Success(
                $"[DynamicKeyLoot] Ready v{BalanceConstants.ModVersion} (preset: {settings.Preset}, catalog: {keyCatalog.Keys.Count} keys/keycards across {mapCount} locations).");
        }
        catch (Exception ex)
        {
            logger.Error($"[DynamicKeyLoot] Unhandled error during PostLoad initialization: {ex}");
        }

        return Task.CompletedTask;
    }

    private static void CollectMatchableMapSlugs(HashSet<string> slugs, string rawId)
    {
        if (string.IsNullOrWhiteSpace(rawId))
        {
            return;
        }

        slugs.Add(rawId);
        if (BalanceConstants.MapIdToFriendlySlug.TryGetValue(rawId, out string? friendlySlug))
        {
            slugs.Add(friendlySlug);
            if (string.Equals(friendlySlug, "streets", StringComparison.OrdinalIgnoreCase))
            {
                slugs.Add("streets_of_tarkov");
            }
        }
    }
}
