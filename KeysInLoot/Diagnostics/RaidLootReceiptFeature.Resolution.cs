using System.Collections.Frozen;
using KeysInLoot.Core;
using KeysInLoot.Features;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.Quests;
using SPTarkov.Server.Core.Models.Spt.Config;

namespace KeysInLoot.Diagnostics;

public sealed partial class RaidLootReceiptFeature
{
    internal string ResolveNeededQuestLabel(KeyDescriptor key, RaidSnapshot snapshot)
    {
        Dictionary<MongoId, Quest>? quests = templateTable?.Quests;
        foreach (MongoId qid in key.QuestIds)
        {
            bool neededBySomeone = false;
            foreach (PlayerRaidState p in snapshot.ActivePlayers)
            {
                if (!p.EligibleOwnedKeyIds.Contains(key.Id) && QuestKeyHelper.IsQuestKeyStillNeeded(p, qid, key.Id))
                {
                    neededBySomeone = true;
                    break;
                }
            }

            if (!neededBySomeone)
            {
                continue;
            }

            if (quests != null && quests.TryGetValue(qid, out Quest? q) && q != null)
            {
                if (TryExtractQuestDisplayName(qid, q, out string questTitle))
                {
                    return questTitle;
                }

                if (TryResolveParentStoryChapterTitle(qid, quests, templateTable?.MainQuestNotes, out string chapterTitle))
                {
                    return chapterTitle;
                }
            }

            string raw = qid.ToString();
            return raw.Length >= 6 ? $"..{raw[^6..]}" : raw;
        }

        return string.Empty;
    }

    private static bool TryExtractQuestDisplayName(MongoId qid, Quest quest, out string displayName)
    {
        string localeNameKey = $"{qid} name";
        if (quest.Localization != null
            && TryGetEnglishLocaleMap(quest.Localization, out Dictionary<string, string> enMap))
        {
            string? localized = null;
            if (!enMap.TryGetValue(localeNameKey, out localized) || string.IsNullOrWhiteSpace(localized))
            {
                if (!string.IsNullOrWhiteSpace(quest.Name))
                {
                    enMap.TryGetValue(quest.Name, out localized);
                }
            }

            if (!string.IsNullOrWhiteSpace(localized))
            {
                string sanitized = SanitizeSingleLine(localized);
                if (!string.IsNullOrWhiteSpace(sanitized) && !IsRawQuestNameKey(qid, sanitized))
                {
                    displayName = sanitized;
                    return true;
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(quest.Name))
        {
            string fallbackName = SanitizeSingleLine(quest.Name);
            if (!string.IsNullOrWhiteSpace(fallbackName) && !IsRawQuestNameKey(qid, fallbackName))
            {
                displayName = fallbackName;
                return true;
            }
        }

        displayName = string.Empty;
        return false;
    }

    private static bool TryGetEnglishLocaleMap(
        Dictionary<string, Dictionary<string, string>> localization,
        out Dictionary<string, string> englishMap)
    {
        if (localization.TryGetValue("en", out Dictionary<string, string>? direct) && direct != null)
        {
            englishMap = direct;
            return true;
        }

        foreach (var (lang, dict) in localization)
        {
            if (dict != null && string.Equals(lang, "en", StringComparison.OrdinalIgnoreCase))
            {
                englishMap = dict;
                return true;
            }
        }

        englishMap = null!;
        return false;
    }

    private static bool TryResolveParentStoryChapterTitle(
        MongoId taskId,
        Dictionary<MongoId, Quest> quests,
        List<MainQuestNotes>? mainQuestNotes,
        out string chapterTitle)
    {
        chapterTitle = string.Empty;
        if (mainQuestNotes is not { Count: > 0 })
        {
            return false;
        }

        var visitedChapters = new HashSet<MongoId>();
        var targetIds = new List<MongoId>(4);
        foreach (MainQuestNotes? note in mainQuestNotes)
        {
            if (note == null
                || !TemplateTraversal.TryParseMongoId(note.ChapterId, out MongoId chapterId)
                || !visitedChapters.Add(chapterId)
                || !quests.TryGetValue(chapterId, out Quest? chapterQuest)
                || chapterQuest?.Conditions?.AvailableForFinish is not { Count: > 0 } finishConds)
            {
                continue;
            }

            foreach (QuestCondition? cond in finishConds)
            {
                if (cond == null || !string.Equals(cond.ConditionType, "Quest", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                targetIds.Clear();
                QuestKeyHelper.CollectConditionTargetIds(cond, targetIds);
                if (targetIds.Contains(taskId))
                {
                    return TryExtractQuestDisplayName(chapterId, chapterQuest, out chapterTitle);
                }
            }
        }

        return false;
    }

    private static bool IsRawQuestNameKey(MongoId qid, string candidate)
    {
        string qidStr = qid.ToString();
        return string.Equals(candidate, qidStr, StringComparison.OrdinalIgnoreCase)
               || string.Equals(candidate, $"{qidStr} name", StringComparison.OrdinalIgnoreCase);
    }

    private bool TryIdentifyKey(
        MongoId tplId,
        FrozenDictionary<MongoId, KeyDescriptor> catalogById,
        Dictionary<MongoId, TemplateItem>? templateItems,
        out KeyDescriptor? descriptor)
    {
        if (catalogById.TryGetValue(tplId, out descriptor))
        {
            return true;
        }

        descriptor = null;
        if (templateItems == null
            || !templateItems.TryGetValue(tplId, out TemplateItem? tpl)
            || tpl == null
            || TemplateTraversal.IsAbstractKeyNode(tplId, tpl)
            || itemFilterService.IsItemBlacklisted(tplId))
        {
            return false;
        }

        return TemplateTraversal.TryResolveKeyKind(tplId, templateItems, out _);
    }

    private static void RecordSpawnedKey(
        Dictionary<MongoId, SpawnedKeyTally> byTpl,
        MongoId tplId,
        KeyDescriptor? descriptor,
        Dictionary<MongoId, TemplateItem>? templateItems,
        string sourceLabel)
    {
        if (!byTpl.TryGetValue(tplId, out SpawnedKeyTally? tally))
        {
            string rawName = descriptor?.Name
                             ?? (templateItems != null && templateItems.TryGetValue(tplId, out TemplateItem? ti) && !string.IsNullOrWhiteSpace(ti?.Name)
                                 ? ti.Name
                                 : tplId.ToString());
            tally = new SpawnedKeyTally(tplId, SanitizeSingleLine(rawName), descriptor);
            byTpl[tplId] = tally;
        }

        bool isLoose = sourceLabel.StartsWith("Loose", StringComparison.Ordinal);
        tally.Add(sourceLabel, isLoose);
    }

    private bool IsNonExtractiveLocationId(string locationId)
    {
        if (MapSlugResolver.IsTutorialMapId(locationId))
        {
            return true;
        }

        if (TryResolveLocationWithoutLazyLoad(locationId, out string? matchedKey, out Location? loc))
        {
            return MapSlugResolver.IsNonExtractiveLocation(loc, locationId, matchedKey);
        }

        return false;
    }

    private string ResolveMapIdWithoutLazyLoad(string locationId)
    {
        if (TryResolveLocationWithoutLazyLoad(locationId, out string? matchedKey, out Location? loc))
        {
            return !string.IsNullOrWhiteSpace(loc?.Base?.Id) ? loc.Base.Id : matchedKey!;
        }

        return locationId;
    }

    private bool TryResolveLocationWithoutLazyLoad(
        string locationId,
        out string? matchedKey,
        out Location? location)
    {
        Dictionary<string, Location>? dict = locationTable?.GetDictionary();
        if (dict != null)
        {
            if (dict.TryGetValue(locationId, out Location? direct) && direct != null)
            {
                matchedKey = locationId;
                location = direct;
                return true;
            }

            string normalizedTarget = MapSlugResolver.NormalizeLocationId(locationId);
            foreach (var (key, candidate) in dict)
            {
                if (candidate == null)
                {
                    continue;
                }

                if (string.Equals(key, locationId, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(MapSlugResolver.NormalizeLocationId(key), normalizedTarget, StringComparison.OrdinalIgnoreCase)
                    || (!string.IsNullOrWhiteSpace(candidate.Base?.Id)
                        && string.Equals(
                            MapSlugResolver.NormalizeLocationId(candidate.Base.Id),
                            normalizedTarget,
                            StringComparison.OrdinalIgnoreCase)))
                {
                    matchedKey = key;
                    location = candidate;
                    return true;
                }
            }
        }

        matchedKey = null;
        location = null;
        return false;
    }

    private int CountLiveSingleCopyWorldCaps() =>
        ContainerLootFeature.CollectLiveSingleCopyWorldCappedKeys(locationConfig).Count;

    private int CountMapLimitHits(
        string locationId,
        string resolvedMapId,
        Dictionary<MongoId, SpawnedKeyTally> spawnedByTpl)
    {
        if (spawnedByTpl.Count == 0 || locationConfig?.LootMaxSpawnLimits == null)
        {
            return 0;
        }

        Dictionary<MongoId, int>? mapLimits = LookupMapValue(locationConfig.LootMaxSpawnLimits, locationId, resolvedMapId);
        if (mapLimits == null || mapLimits.Count == 0)
        {
            return 0;
        }

        int hits = 0;
        foreach (var (tplId, limit) in mapLimits)
        {
            if (limit > 0 && spawnedByTpl.TryGetValue(tplId, out SpawnedKeyTally? tally) && tally.TotalCount >= limit)
            {
                hits++;
            }
        }

        return hits;
    }

    private bool IsContainerRandomisationEnabled(string locationId, string resolvedMapId)
    {
        ContainerRandomisationSettings? rand = locationConfig?.ContainerRandomisationSettings;
        if (rand is not { Enabled: true })
        {
            return false;
        }

        if (rand.Maps == null || rand.Maps.Count == 0)
        {
            return true;
        }

        foreach (var (k, v) in rand.Maps)
        {
            if (string.Equals(k, locationId, StringComparison.OrdinalIgnoreCase)
                || string.Equals(k, resolvedMapId, StringComparison.OrdinalIgnoreCase))
            {
                return v;
            }
        }

        return true;
    }

    private static double LookupMapDouble(
        Dictionary<string, double>? mapDict,
        string locationId,
        string resolvedMapId,
        double fallback)
    {
        if (mapDict == null)
        {
            return fallback;
        }

        foreach (var (k, v) in mapDict)
        {
            if (string.Equals(k, locationId, StringComparison.OrdinalIgnoreCase)
                || string.Equals(k, resolvedMapId, StringComparison.OrdinalIgnoreCase))
            {
                return v;
            }
        }

        return fallback;
    }

    private static T? LookupMapValue<T>(
        Dictionary<string, T>? mapDict,
        string locationId,
        string resolvedMapId)
        where T : class
    {
        if (mapDict == null)
        {
            return null;
        }

        foreach (var (k, v) in mapDict)
        {
            if (string.Equals(k, locationId, StringComparison.OrdinalIgnoreCase)
                || string.Equals(k, resolvedMapId, StringComparison.OrdinalIgnoreCase))
            {
                return v;
            }
        }

        return null;
    }

    private static string SanitizeSingleLine(string raw) =>
        raw.Replace('\r', ' ').Replace('\n', ' ').Trim();

    private static string ShortFamilyLabel(ContainerFamily family) => family switch
    {
        ContainerFamily.Jacket => "Jacket",
        ContainerFamily.FilingCabinetDrawer => "Drawer",
        ContainerFamily.DuffleBag => "Duffle",
        ContainerFamily.Safe => "Safe",
        ContainerFamily.DeadScav => "DeadScav",
        _ => "Custom"
    };
}
