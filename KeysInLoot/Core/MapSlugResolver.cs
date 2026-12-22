using System.Collections.Frozen;
using SPTarkov.Server.Core.Models.Eft.Common;

namespace KeysInLoot.Core;

/// <summary>
/// Centralizes EFT location ID and friendly config slug resolution
/// across <see cref="ConfigLoader"/>, <c>KeysInLootLatePlugin</c>, and <c>ContainerLootFeature</c>.
/// </summary>
internal static class MapSlugResolver
{
    private static readonly FrozenDictionary<string, string> LocationTablePropertyToMapId =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Factory4Day"] = "factory4_day",
            ["Factory4Night"] = "factory4_night",
            ["FactoryEvent"] = "factory_event",
            ["LaboratoryDark"] = "laboratory_dark",
            ["LaboratoryEvent"] = "laboratory_event",
            ["SandboxHigh"] = "sandbox_high",
            ["SandboxStart"] = BalanceConstants.TutorialSandboxStartMapId,
            ["TerminalUi"] = "terminal_ui",
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    public static string NormalizeLocationId(string rawId)
    {
        string trimmed = rawId.Trim();
        return LocationTablePropertyToMapId.TryGetValue(trimmed, out string? mapped)
            ? mapped
            : trimmed;
    }

    public static string CanonicalizeMapSlug(string rawKey)
    {
        string normalized = NormalizeLocationId(rawKey);
        return BalanceConstants.MapIdToFriendlySlug.TryGetValue(normalized, out string? friendlySlug)
            ? friendlySlug
            : normalized;
    }

    public static void CollectMatchableMapSlugs(ISet<string> slugs, string rawId)
    {
        if (string.IsNullOrWhiteSpace(rawId))
        {
            return;
        }

        slugs.Add(rawId);
        string normalized = NormalizeLocationId(rawId);
        slugs.Add(normalized);
        if (BalanceConstants.MapIdToFriendlySlug.TryGetValue(normalized, out string? friendlySlug))
        {
            slugs.Add(friendlySlug);
        }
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

        bool hasDistinctFallback = !string.IsNullOrWhiteSpace(fallbackMapKey)
                                   && !string.Equals(fallbackMapKey, mapId, StringComparison.OrdinalIgnoreCase);
        if (hasDistinctFallback
            && TryResolveSingleMapMultiplier(fallbackMapKey!, mapMultipliers, out double fallback))
        {
            return fallback;
        }

        if (TryResolveVariantParentMultiplier(mapId, mapMultipliers, out double parentPrimary))
        {
            return parentPrimary;
        }

        if (hasDistinctFallback
            && TryResolveVariantParentMultiplier(fallbackMapKey!, mapMultipliers, out double parentFallback))
        {
            return parentFallback;
        }

        return BalanceConstants.NeutralMultiplier;
    }

    public static bool MatchesHomeMap(KeyDescriptor key, string? mapId, string? fallbackMapKey = null)
    {
        if (key.IsMapEntryKey || key.HomeMaps.Count == 0)
        {
            return false;
        }

        return MatchesSingleHomeMap(key.HomeMaps, mapId)
               || (!string.IsNullOrWhiteSpace(fallbackMapKey)
                   && !string.Equals(fallbackMapKey, mapId, StringComparison.OrdinalIgnoreCase)
                   && MatchesSingleHomeMap(key.HomeMaps, fallbackMapKey));
    }

    public static bool IsTutorialMapId(string? rawMapId) =>
        !string.IsNullOrWhiteSpace(rawMapId)
        && string.Equals(
            NormalizeLocationId(rawMapId),
            BalanceConstants.TutorialSandboxStartMapId,
            StringComparison.OrdinalIgnoreCase);

    public static bool IsNonExtractiveLocation(
        Location? location,
        string? mapId = null,
        string? fallbackMapKey = null) =>
        IsTutorialMapId(mapId)
        || IsTutorialMapId(fallbackMapKey)
        || IsTutorialMapId(location?.Base?.Id)
        || location?.Base?.ProfileProgressOptions?.SaveItems == false;

    private static bool MatchesSingleHomeMap(FrozenSet<string> homeMaps, string? rawMapId)
    {
        if (string.IsNullOrWhiteSpace(rawMapId))
        {
            return false;
        }

        if (homeMaps.Contains(rawMapId))
        {
            return true;
        }

        string normalized = NormalizeLocationId(rawMapId);
        if (!string.Equals(normalized, rawMapId, StringComparison.OrdinalIgnoreCase)
            && homeMaps.Contains(normalized))
        {
            return true;
        }

        if (BalanceConstants.MapVariantHomeMapTargets.TryGetValue(normalized, out FrozenSet<string>? parentTargets))
        {
            foreach (string target in parentTargets)
            {
                if (homeMaps.Contains(target))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool TryResolveVariantParentMultiplier(
        string rawMapId,
        FrozenDictionary<string, double> mapMultipliers,
        out double multiplier)
    {
        if (!string.IsNullOrWhiteSpace(rawMapId))
        {
            string normalized = NormalizeLocationId(rawMapId);
            if (BalanceConstants.MapVariantMultiplierParent.TryGetValue(normalized, out string? parentMapId)
                && TryResolveSingleMapMultiplier(parentMapId, mapMultipliers, out multiplier))
            {
                return true;
            }
        }

        multiplier = BalanceConstants.NeutralMultiplier;
        return false;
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

        string normalized = NormalizeLocationId(mapId);
        if (!string.Equals(normalized, mapId, StringComparison.OrdinalIgnoreCase)
            && mapMultipliers.TryGetValue(normalized, out multiplier))
        {
            return true;
        }

        if (BalanceConstants.MapIdToFriendlySlug.TryGetValue(normalized, out string? friendlySlug)
            && mapMultipliers.TryGetValue(friendlySlug, out multiplier))
        {
            return true;
        }

        multiplier = BalanceConstants.NeutralMultiplier;
        return false;
    }
}
