using System.Text.Json;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Spt.Tables;

namespace KeysInLoot.Core;

internal static class SessionRoutePayloadParser
{
    internal static Location? TryResolveLocation(LocationTable locationTable, string rawLocationName)
    {
        try
        {
            Location? direct = locationTable.GetLocation(rawLocationName);
            if (direct != null)
            {
                return direct;
            }
        }
        catch
        {
            // Fall back to dictionary scan when GetByJsonProperty misses custom or synthetic keys.
        }

        Dictionary<string, Location>? dict = locationTable.GetDictionary();
        if (dict == null)
        {
            return null;
        }

        string normalized = MapSlugResolver.NormalizeLocationId(rawLocationName);
        foreach (var (key, candidate) in dict)
        {
            if (candidate == null)
            {
                continue;
            }

            if (string.Equals(key, rawLocationName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(MapSlugResolver.NormalizeLocationId(key), normalized, StringComparison.OrdinalIgnoreCase)
                || (!string.IsNullOrWhiteSpace(candidate.Base?.Id)
                    && string.Equals(MapSlugResolver.NormalizeLocationId(candidate.Base.Id), normalized, StringComparison.OrdinalIgnoreCase)))
            {
                return candidate;
            }
        }

        return null;
    }

    internal static bool IsSpectatorFlag(Dictionary<string, object>? extensionData) =>
        TryGetJsonElement(extensionData, "isSpectator", out JsonElement el)
        && el.ValueKind == JsonValueKind.True;

    internal static bool IsExplicitNonSpectatorFlag(Dictionary<string, object>? extensionData) =>
        TryGetJsonElement(extensionData, "isSpectator", out JsonElement el)
        && el.ValueKind == JsonValueKind.False;

    internal static string? ExtractStringProperty(Dictionary<string, object>? extensionData, string key) =>
        TryGetJsonElement(extensionData, key, out JsonElement el)
        && el.ValueKind == JsonValueKind.String
            ? el.GetString()?.Trim()
            : null;

    internal static bool IsSkipLootGeneration(Dictionary<string, object>? extensionData) =>
        TryGetJsonElement(extensionData, "sptSkipLootGeneration", out JsonElement el)
        && el.ValueKind == JsonValueKind.True;

    internal static bool IsStartRaidTransit(Dictionary<string, object>? extensionData)
    {
        if (TryGetJsonElement(extensionData, "transitionType", out JsonElement ttEl)
            && IsNonZeroTransitionType(ttEl))
        {
            return true;
        }

        if (TryGetJsonElement(extensionData, "transition", out JsonElement trObj)
            && trObj.ValueKind == JsonValueKind.Object)
        {
            if (TryGetObjectProperty(trObj, "transitionType", out JsonElement innerTt) && IsNonZeroTransitionType(innerTt))
            {
                return true;
            }

            if (TryGetObjectProperty(trObj, "transitionCount", out JsonElement countEl)
                && countEl.ValueKind == JsonValueKind.Number
                && countEl.TryGetInt32(out int count)
                && count > 0)
            {
                return true;
            }

            if (TryGetObjectProperty(trObj, "visitedLocations", out JsonElement visitedEl)
                && visitedEl.ValueKind == JsonValueKind.Array
                && visitedEl.GetArrayLength() > 0)
            {
                return true;
            }
        }

        return false;
    }

    internal static bool IsEndRaidTransit(Dictionary<string, object>? extensionData)
    {
        if (TryGetJsonElement(extensionData, "locationTransit", out JsonElement ltEl)
            && ltEl.ValueKind == JsonValueKind.Object)
        {
            return true;
        }

        if (TryGetJsonElement(extensionData, "results", out JsonElement resObj)
            && resObj.ValueKind == JsonValueKind.Object
            && TryGetObjectProperty(resObj, "result", out JsonElement resultEl))
        {
            if (resultEl.ValueKind == JsonValueKind.Number
                && resultEl.TryGetInt32(out int exitCode)
                && exitCode == (int)ExitStatus.TRANSIT)
            {
                return true;
            }

            if (resultEl.ValueKind == JsonValueKind.String
                && string.Equals(resultEl.GetString()?.Trim(), nameof(ExitStatus.TRANSIT), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    internal static void ExtractLeaveIds(
        Dictionary<string, object>? extensionData,
        out string? serverId,
        out MongoId? profileId)
    {
        string? rawServer = TryGetJsonElement(extensionData, "serverId", out JsonElement sEl)
                            && sEl.ValueKind == JsonValueKind.String
            ? sEl.GetString()?.Trim()
            : null;
        serverId = !string.IsNullOrEmpty(rawServer) ? rawServer : null;

        profileId = TryGetJsonElement(extensionData, "profileId", out JsonElement pEl)
                    && pEl.ValueKind == JsonValueKind.String
                    && TemplateTraversal.TryParseMongoId(pEl.GetString(), out MongoId parsedProfile)
            ? parsedProfile
            : (MongoId?)null;
    }

    internal static bool IsNonZeroTransitionType(JsonElement el)
    {
        if (el.ValueKind == JsonValueKind.Number)
        {
            return el.TryGetInt32(out int val) && val != (int)TransitionType.NONE;
        }

        if (el.ValueKind == JsonValueKind.String)
        {
            string? raw = el.GetString()?.Trim();
            return !string.IsNullOrEmpty(raw)
                   && !string.Equals(raw, "0", StringComparison.Ordinal)
                   && !string.Equals(raw, nameof(TransitionType.NONE), StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    internal static bool TryGetJsonElement(
        Dictionary<string, object>? extensionData,
        string key,
        out JsonElement element)
    {
        if (extensionData != null)
        {
            if (extensionData.TryGetValue(key, out object? raw) && raw is JsonElement direct)
            {
                element = direct;
                return true;
            }

            foreach (var (k, v) in extensionData)
            {
                if (string.Equals(k, key, StringComparison.OrdinalIgnoreCase) && v is JsonElement matched)
                {
                    element = matched;
                    return true;
                }
            }
        }

        element = default;
        return false;
    }

    internal static bool TryGetObjectProperty(JsonElement obj, string propertyName, out JsonElement value)
    {
        foreach (JsonProperty prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, propertyName, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
        return false;
    }
}
