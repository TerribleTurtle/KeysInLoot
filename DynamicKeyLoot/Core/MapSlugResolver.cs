using System.Collections.Frozen;

namespace DynamicKeyLoot.Core;

/// <summary>
/// Centralizes EFT location ID and friendly config slug resolution
/// across <see cref="ConfigLoader"/>, <c>DynamicKeyLootLatePlugin</c>, and <c>ContainerLootFeature</c>.
/// </summary>
internal static class MapSlugResolver
{
    public static string CanonicalizeMapSlug(string rawKey)
    {
        string trimmed = rawKey.Trim();
        return BalanceConstants.MapIdToFriendlySlug.TryGetValue(trimmed, out string? friendlySlug)
            ? friendlySlug
            : trimmed;
    }

    public static void CollectMatchableMapSlugs(ISet<string> slugs, string rawId)
    {
        if (string.IsNullOrWhiteSpace(rawId))
        {
            return;
        }

        slugs.Add(rawId);
        if (BalanceConstants.MapIdToFriendlySlug.TryGetValue(rawId, out string? friendlySlug))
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

        if (BalanceConstants.MapIdToFriendlySlug.TryGetValue(mapId, out string? friendlySlug)
            && mapMultipliers.TryGetValue(friendlySlug, out multiplier))
        {
            return true;
        }

        multiplier = BalanceConstants.NeutralMultiplier;
        return false;
    }
}
