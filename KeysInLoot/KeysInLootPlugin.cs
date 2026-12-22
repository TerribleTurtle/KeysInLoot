using System.Collections.Frozen;
using System.Globalization;
using KeysInLoot.Core;
using KeysInLoot.Features;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Spt.Config;
using SPTarkov.Server.Core.Models.Spt.Mod;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Web;

namespace KeysInLoot;

public record ModMetadata : IModMetadata, IModBlazorMetadata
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
    public List<string>? Contributors { get; init; } = [.. BalanceConstants.ModContributors];
    public string? WWWRootUrl { get; init; }
    public string? HomePage { get; init; } = BalanceConstants.SicHomePageRoute;
    public string? HomePageDescription { get; init; } = BalanceConstants.SicHomePageDescription;
}

/// <summary>
/// Early startup phase (<c>499,900</c> = <see cref="OnLoadOrder.HandbookCallbacks"/> - <c>100</c>):
/// hydrates <see cref="IKeyCatalog"/> after early item/durability mods (SVM) and executes
/// <see cref="IStartupFeature"/> modules (<c>EconomyFeature</c>, <c>ContainerGridFeature</c>)
/// before SPT builds Handbook, Trader, and Ragfair caches.
/// </summary>
[Injectable(TypePriority = BalanceConstants.EarlyLoadPriority)]
public sealed class KeysInLootEarlyPlugin(
    IConfigProvider configProvider,
    IKeyCatalog keyCatalog,
    IEnumerable<IStartupFeature> startupFeatures,
    ISptLogger<KeysInLootEarlyPlugin> logger) : IOnLoad
{
    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            ResolvedSettings settings = configProvider.Settings;
            if (!settings.Enabled)
            {
                logger.Warning("[KeysInLoot] Mod is disabled in config.jsonc (enabled: false).");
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
                    logger.Error($"[KeysInLoot] Error in startup feature '{feature.GetType().Name}': {ex}");
                }
            }
        }
        catch (Exception ex)
        {
            logger.Error($"[KeysInLoot] Unhandled error during early initialization: {ex}");
        }

        return Task.CompletedTask;
    }
}

/// <summary>
/// Late post-load phase (<c>1,000,000</c> = <see cref="OnLoadOrder.PostLoad"/>):
/// re-hydrates <see cref="IKeyCatalog"/> and runs <see cref="IPostLoadFeature"/> modules to pick up
/// late-loaded modded keys, durability edits, container grid resizes (<c>500,001..999,999</c>),
/// and opt-in Flea/Fence blacklisting, warns on <c>mapMultipliers</c> keys matching zero loaded locations,
/// and registers per-map <see cref="ILocationFeature"/> transformers across all vanilla and modded maps.
/// </summary>
[Injectable(TypePriority = BalanceConstants.LateLoadPriority)]
public sealed class KeysInLootLatePlugin(
    IConfigProvider configProvider,
    IKeyCatalog keyCatalog,
    LocationTable locationTable,
    LocationConfig locationConfig,
    IEnumerable<IPostLoadFeature> postLoadFeatures,
    IEnumerable<ILocationFeature> locationFeatures,
    ISptLogger<KeysInLootLatePlugin> logger) : IOnLoad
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
                logger.Error($"[KeysInLoot] Error during PostLoad key catalog re-hydration: {ex}");
            }

            foreach (IPostLoadFeature postFeature in postLoadFeatures.OrderBy(static f => f.PostLoadOrder))
            {
                try
                {
                    postFeature.OnPostLoad();
                }
                catch (Exception ex)
                {
                    logger.Error($"[KeysInLoot] Error in PostLoad feature '{postFeature.GetType().Name}': {ex}");
                }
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

                MapSlugResolver.CollectMatchableMapSlugs(loadedMapSlugs, resolvedMapId);
                MapSlugResolver.CollectMatchableMapSlugs(loadedMapSlugs, mapKey);

                if (MapSlugResolver.IsNonExtractiveLocation(location, resolvedMapId, mapKey))
                {
                    continue;
                }

                foreach (ILocationFeature feature in orderedFeatures)
                {
                    try
                    {
                        feature.Register(resolvedMapId, location, mapKey);
                    }
                    catch (Exception ex)
                    {
                        logger.Error($"[KeysInLoot] Failed registering '{feature.GetType().Name}' on map '{mapKey}': {ex}");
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
                            $"[KeysInLoot] mapMultipliers entry '{configuredMapKey}' in config.jsonc did not match any loaded location in LocationTable (check spelling or use a valid slug like 'customs', 'factory_day', 'laboratory', or a loaded modded map ID).");
                    }
                }
            }

            try
            {
                LogPerKeyOverrideDiagnostics(settings, keyCatalog, locationConfig, logger);
            }
            catch (Exception ex)
            {
                logger.Error($"[KeysInLoot] Error validating per-key override diagnostics at PostLoad: {ex}");
            }

            logger.Success(
                $"[KeysInLoot] Ready v{BalanceConstants.ModVersion} (preset: {settings.Preset}, catalog: {keyCatalog.Keys.Count} keys/keycards across {mapCount} locations).");
        }
        catch (Exception ex)
        {
            logger.Error($"[KeysInLoot] Unhandled error during PostLoad initialization: {ex}");
        }

        return Task.CompletedTask;
    }

    private static void LogPerKeyOverrideDiagnostics(
        ResolvedSettings settings,
        IKeyCatalog keyCatalog,
        LocationConfig? locationConfig,
        ISptLogger<KeysInLootLatePlugin> logger)
    {
        if (settings.ExcludedKeys.Count == 0 && settings.KeyMultipliers.Count == 0)
        {
            return;
        }

        FrozenDictionary<MongoId, KeyDescriptor> catalogById = keyCatalog.ById;
        IReadOnlyList<KeyDescriptor> catalogKeys = keyCatalog.Keys;

        MongoId[] sortedExcluded = settings.ExcludedKeys
            .OrderBy(static id => id.ToString(), StringComparer.Ordinal)
            .ToArray();
        KeyValuePair<MongoId, double>[] sortedMultipliers = settings.KeyMultipliers
            .OrderBy(static kv => kv.Key.ToString(), StringComparer.Ordinal)
            .ToArray();

        if (sortedExcluded.Length > 0)
        {
            var exclLabels = new List<string>(sortedExcluded.Length);
            foreach (MongoId id in sortedExcluded)
            {
                exclLabels.Add(catalogById.TryGetValue(id, out KeyDescriptor? kd)
                    ? $"{kd.Name} ({id})"
                    : $"unresolved ({id})");
            }

            logger.Info(
                $"[KeysInLoot] Active excludedKeys ({sortedExcluded.Length.ToString(CultureInfo.InvariantCulture)}): {FormatBoundedList(exclLabels)}.");
        }

        if (sortedMultipliers.Length > 0)
        {
            var multLabels = new List<string>(sortedMultipliers.Length);
            foreach (var (id, mult) in sortedMultipliers)
            {
                multLabels.Add(catalogById.TryGetValue(id, out KeyDescriptor? kd)
                    ? string.Create(CultureInfo.InvariantCulture, $"{kd.Name} ({id}) = {mult:0.0###}x")
                    : string.Create(CultureInfo.InvariantCulture, $"unresolved ({id}) = {mult:0.0###}x"));
            }

            logger.Info(
                $"[KeysInLoot] Active keyMultipliers ({sortedMultipliers.Length.ToString(CultureInfo.InvariantCulture)}): {FormatBoundedList(multLabels)}.");
        }

        var absentLabels = new List<string>();
        foreach (MongoId id in sortedExcluded
                     .Concat(sortedMultipliers.Select(static kv => kv.Key))
                     .OrderBy(static id => id.ToString(), StringComparer.Ordinal))
        {
            if (catalogById.ContainsKey(id))
            {
                continue;
            }

            KeyDescriptor? questOwner = catalogKeys.FirstOrDefault(k => k.QuestIds.Contains(id));
            absentLabels.Add(questOwner != null
                ? $"'{id}' (matches questIds on '{questOwner.Name}' -> use key id '{questOwner.Id}')"
                : $"'{id}'");
        }

        if (absentLabels.Count > 0)
        {
            logger.Warning(
                $"[KeysInLoot] Per-key override ID(s) absent from hydrated KeyCatalog ({absentLabels.Count.ToString(CultureInfo.InvariantCulture)}): {FormatBoundedList(absentLabels)}. Check that you copied each key's 24-hex template 'id' rather than 'questIds' or a non-key item; QuestItems, <= 1 RUB puzzle keys, and unloaded key mods are outside KeyCatalog.");
        }

        var zeroAllContainers = new List<string>();
        var zeroOutsideSafes = new List<string>();
        var zeroInSafes = new List<string>();
        var boostedCapOne = new List<string>();
        HashSet<MongoId>? liveCapped = settings.ProtectCappedWorldKeySpawns
            ? ContainerLootFeature.CollectLiveSingleCopyWorldCappedKeys(locationConfig)
            : null;

        foreach (var (id, mult) in sortedMultipliers)
        {
            if (mult <= BalanceConstants.NeutralMultiplier || !catalogById.TryGetValue(id, out KeyDescriptor? kd))
            {
                continue;
            }

            string label = string.Create(CultureInfo.InvariantCulture, $"{kd.Name} ({id}) = {mult:0.0###}x");
            double nonSafe = WeightPipeline.ResolveContainerTierRatio(kd, isSafeContainer: false, settings.TierRatios);
            double safe = WeightPipeline.ResolveContainerTierRatio(kd, isSafeContainer: true, settings.TierRatios);

            if (nonSafe <= 0.0 && safe <= 0.0)
            {
                zeroAllContainers.Add(label);
            }
            else if (nonSafe <= 0.0)
            {
                zeroOutsideSafes.Add(label);
            }
            else if (safe <= 0.0)
            {
                zeroInSafes.Add(label);
            }

            if (liveCapped != null && liveCapped.Contains(id))
            {
                boostedCapOne.Add(label);
            }
        }

        if (zeroAllContainers.Count > 0)
        {
            logger.Warning(
                $"[KeysInLoot] Boosted keyMultipliers entry/entries have 0.0 tier ratio across all containers on preset '{settings.Preset}' (only loose world spawns can benefit): {FormatBoundedList(zeroAllContainers)}.");
        }

        if (zeroOutsideSafes.Count > 0)
        {
            logger.Warning(
                $"[KeysInLoot] Boosted keyMultipliers entry/entries have 0.0 container tier ratio outside Safes on preset '{settings.Preset}' (applies to Safes and loose world spawns only unless using 'Casual', 'Maniac', or custom.tierRatios): {FormatBoundedList(zeroOutsideSafes)}.");
        }

        if (zeroInSafes.Count > 0)
        {
            logger.Warning(
                $"[KeysInLoot] Boosted keyMultipliers entry/entries have 0.0 Safe tier ratio on preset '{settings.Preset}' (applies to non-Safe containers and loose world spawns only): {FormatBoundedList(zeroInSafes)}.");
        }

        if (boostedCapOne.Count > 0)
        {
            logger.Warning(
                $"[KeysInLoot] Boosted single-copy (LootMaxSpawnLimits == 1) world key(s) while protectCappedWorldKeySpawns is true (container injection stays blocked, and 100% guaranteed world spawns are already at 1.0): {FormatBoundedList(boostedCapOne)}.");
        }

        var excludedQuestKeys = new List<string>();
        foreach (MongoId id in sortedExcluded)
        {
            if (catalogById.TryGetValue(id, out KeyDescriptor? kd) && kd.QuestIds.Count > 0)
            {
                excludedQuestKeys.Add(string.Create(
                    CultureInfo.InvariantCulture,
                    $"{kd.Name} ({id}) [{kd.QuestIds.Count} quest(s)]"));
            }
        }

        if (excludedQuestKeys.Count > 0)
        {
            logger.Warning(
                $"[KeysInLoot] Excluded key(s) are required by EFT quests (random container drops, focused native quest floors, and non-guaranteed world spawns are disabled for them): {FormatBoundedList(excludedQuestKeys)}.");
        }

        if (!settings.LooseLoot.EnableLooseKeyBoost)
        {
            logger.Warning(
                "[KeysInLoot] Per-key overrides (excludedKeys / keyMultipliers) are configured while enableLooseKeyBoost is false; overrides will apply to containers only and leave loose world key spawns untouched.");
        }
    }

    private static string FormatBoundedList(List<string> items)
    {
        if (items.Count <= BalanceConstants.MaxStartupOverridePreviewEntries)
        {
            return string.Join(", ", items);
        }

        int extra = items.Count - BalanceConstants.MaxStartupOverridePreviewEntries;
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{string.Join(", ", items.Take(BalanceConstants.MaxStartupOverridePreviewEntries))}, (+{extra} more)");
    }
}
