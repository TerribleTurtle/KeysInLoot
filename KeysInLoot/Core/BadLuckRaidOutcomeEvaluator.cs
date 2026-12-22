using System.Collections.Frozen;
using System.Text.Json;
using KeysInLoot.Features;
using SPTarkov.Common.Models.Logging;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.Profile;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Servers;

namespace KeysInLoot.Core;

internal sealed record BadLuckDependencies(
    IConfigProvider ConfigProvider,
    IKeyCatalog KeyCatalog,
    TemplateTable TemplateTable,
    SaveServer SaveServer,
    IBadLuckStateStore StateStore,
    ISptLogger<SessionRouteTracker> Logger);

internal static class BadLuckRaidOutcomeEvaluator
{
    internal static void TryRecordBadLuckRaidOutcome(
        BadLuckDependencies? deps,
        MongoId sessionId,
        string? startPlayerSide,
        Dictionary<string, object>? extensionData)
    {
        if (deps == null)
        {
            return;
        }

        try
        {
            ResolvedSettings settings = deps.ConfigProvider.Settings;
            if (!settings.Enabled
                || !settings.EnableBadLuckProtection
                || !deps.KeyCatalog.IsHydrated)
            {
                return;
            }

            SptProfile? serverProfile = deps.SaveServer.GetProfile(sessionId);
            PmcData? serverPmc = serverProfile?.CharacterData?.PmcData;
            if (serverProfile == null
                || serverProfile.ProfileInfo?.InvalidOrUnloadableProfile == true
                || serverPmc == null)
            {
                return;
            }

            int? memberCat = serverPmc.Info?.MemberCategory != null ? (int)serverPmc.Info.MemberCategory : null;
            if (RaidSnapshotProvider.IsFikaHeadless(memberCat, serverProfile.ProfileInfo?.Username))
            {
                return;
            }

            if (!SessionRoutePayloadParser.TryGetJsonElement(extensionData, "results", out JsonElement resultsObj)
                || resultsObj.ValueKind != JsonValueKind.Object
                || !TryParseExitStatus(resultsObj, out ExitStatus exitStatus))
            {
                return;
            }

            if (exitStatus is ExitStatus.LEFT or ExitStatus.RUNNER)
            {
                return;
            }

            if (exitStatus is ExitStatus.KILLED or ExitStatus.MISSINGINACTION)
            {
                double playTime = TryReadDoubleProperty(resultsObj, "playTime") ?? 0.0;
                if (!double.IsFinite(playTime) || playTime < BalanceConstants.BadLuckMinDeathPlayTimeSeconds)
                {
                    return;
                }
            }

            string? resolvedSide = ResolveRaidEndSide(startPlayerSide, extensionData, resultsObj);
            bool isScav = string.Equals(resolvedSide, "savage", StringComparison.OrdinalIgnoreCase)
                          || string.Equals(resolvedSide, "scav", StringComparison.OrdinalIgnoreCase);
            if (isScav && !settings.BadLuckIncludeScavRaids)
            {
                return;
            }

            List<QuestStatus>? activeQuestSource = isScav
                ? serverPmc.Quests
                : (TryParseProfileQuests(resultsObj) ?? serverPmc.Quests);

            var startedQuestIds = new HashSet<MongoId>();
            if (activeQuestSource != null)
            {
                foreach (QuestStatus? qs in activeQuestSource)
                {
                    if (qs != null && qs.Status == QuestStatusEnum.Started)
                    {
                        startedQuestIds.Add(qs.QId);
                    }
                }
            }

            FrozenSet<(MongoId QuestId, MongoId KeyId)> completedHandovers =
                QuestKeyHelper.CollectCompletedHandoverQuestKeys(activeQuestSource, deps.TemplateTable.Quests);
            QuestKeyHelper.ActiveQuestKeyRequirements questReqs =
                QuestKeyHelper.CollectActiveKeyRequirements(activeQuestSource, deps.TemplateTable.Quests, completedHandovers);

            FrozenDictionary<MongoId, KeyDescriptor> catalogById = deps.KeyCatalog.ById;
            Dictionary<MongoId, int?> keyMaxUsesByTpl = BuildCatalogMaxUsesLookup(deps.TemplateTable.Items, deps.KeyCatalog.Keys);

            var extractedViaTransferOrSurviving = new HashSet<MongoId>();
            var extractedViaPmcSecureOnDeath = new HashSet<MongoId>();

            // 1. TransferItems (BTR / Transit / trader transfer buckets) commit before death handling -> always count FiR usable keys
            CollectUsableFirKeysFromTransferItems(
                extensionData,
                catalogById,
                keyMaxUsesByTpl,
                extractedViaTransferOrSurviving);

            // 2. Results.Profile.Inventory Equipment subtree (SURVIVED/TRANSIT on PMC & Scav; PMC KILLED/MIA strictly SecuredContainer BFS)
            if (SessionRoutePayloadParser.TryGetObjectProperty(resultsObj, "profile", out JsonElement profileObj)
                && profileObj.ValueKind == JsonValueKind.Object
                && SessionRoutePayloadParser.TryGetObjectProperty(profileObj, "inventory", out JsonElement invObj)
                && invObj.ValueKind == JsonValueKind.Object)
            {
                if (exitStatus is ExitStatus.SURVIVED or ExitStatus.TRANSIT)
                {
                    CollectUsableFirKeysFromInventorySubtree(
                        invObj,
                        secureContainerOnly: false,
                        catalogById,
                        keyMaxUsesByTpl,
                        extractedViaTransferOrSurviving);
                }
                else if (!isScav && exitStatus is ExitStatus.KILLED or ExitStatus.MISSINGINACTION)
                {
                    CollectUsableFirKeysFromInventorySubtree(
                        invObj,
                        secureContainerOnly: true,
                        catalogById,
                        keyMaxUsesByTpl,
                        extractedViaPmcSecureOnDeath);
                }
            }

            // 3. Pre-existing qualifying copies already owned in PMC profile inventory
            CountOwnedQualifyingKeys(
                serverPmc.Inventory?.Items,
                keyMaxUsesByTpl,
                out Dictionary<MongoId, int> ownedUsableCounts,
                out Dictionary<MongoId, int> ownedFirCounts);

            var incrementKeyIds = new HashSet<MongoId>();
            var resetKeyIds = new HashSet<MongoId>();
            var activeEligibleQuestKeys = new HashSet<MongoId>();

            foreach (KeyDescriptor key in deps.KeyCatalog.Keys)
            {
                if (key.QuestIds.Count == 0
                    || settings.IsKeyExcluded(key.Id)
                    || QuestBadLuckFeature.IsExcludedMarkedOrKeycard(key, settings.BadLuckIncludeMarkedAndKeycards))
                {
                    continue;
                }

                if (!QuestKeyHelper.HasUnresolvedActiveQuestForKey(startedQuestIds, completedHandovers, key))
                {
                    resetKeyIds.Add(key.Id);
                    continue;
                }

                activeEligibleQuestKeys.Add(key.Id);
                bool requiresFir = questReqs.FirRequiredKeyIds.Contains(key.Id);
                int requiredCount = questReqs.RequiredCountByKeyId.GetValueOrDefault(key.Id, 1);

                if (extractedViaTransferOrSurviving.Contains(key.Id))
                {
                    resetKeyIds.Add(key.Id);
                    continue;
                }

                if (!requiresFir && extractedViaPmcSecureOnDeath.Contains(key.Id))
                {
                    resetKeyIds.Add(key.Id);
                    continue;
                }

                int ownedQualifying = requiresFir
                    ? ownedFirCounts.GetValueOrDefault(key.Id, 0)
                    : ownedUsableCounts.GetValueOrDefault(key.Id, 0);
                if (ownedQualifying >= requiredCount)
                {
                    resetKeyIds.Add(key.Id);
                    continue;
                }

                incrementKeyIds.Add(key.Id);
            }

            deps.StateStore.ApplyRaidOutcome(
                sessionId,
                incrementKeyIds,
                resetKeyIds,
                shouldKeepTrackedKey: activeEligibleQuestKeys.Contains);
        }
        catch (Exception ex)
        {
            deps.Logger.Warning($"[KeysInLoot] Failed updating Bad-Luck Protection state at raid end for '{sessionId}': {ex.Message}");
        }
    }

    private static Dictionary<MongoId, int?> BuildCatalogMaxUsesLookup(
        Dictionary<MongoId, TemplateItem>? templateItems,
        IReadOnlyList<KeyDescriptor> catalogKeys)
    {
        var lookup = new Dictionary<MongoId, int?>(catalogKeys.Count);
        foreach (KeyDescriptor key in catalogKeys)
        {
            if (templateItems != null
                && templateItems.TryGetValue(key.Id, out TemplateItem? tpl)
                && tpl != null)
            {
                lookup[key.Id] = tpl.Properties?.MaximumNumberOfUsage;
            }
            else
            {
                lookup[key.Id] = key.MaxUses;
            }
        }

        return lookup;
    }

    private static string? ResolveRaidEndSide(
        string? startPlayerSide,
        Dictionary<string, object>? extensionData,
        JsonElement resultsObj)
    {
        if (!string.IsNullOrWhiteSpace(startPlayerSide))
        {
            return startPlayerSide.Trim();
        }

        string? serverId = SessionRoutePayloadParser.ExtractStringProperty(extensionData, "serverId");
        if (!string.IsNullOrEmpty(serverId))
        {
            string[] tokens = serverId.Split(['.', ' '], StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length >= 2)
            {
                return tokens[1];
            }
        }

        if (SessionRoutePayloadParser.TryGetObjectProperty(resultsObj, "profile", out JsonElement profObj)
            && profObj.ValueKind == JsonValueKind.Object
            && SessionRoutePayloadParser.TryGetObjectProperty(profObj, "info", out JsonElement infoObj)
            && infoObj.ValueKind == JsonValueKind.Object
            && SessionRoutePayloadParser.TryGetObjectProperty(infoObj, "side", out JsonElement sideEl)
            && sideEl.ValueKind == JsonValueKind.String)
        {
            string? side = sideEl.GetString()?.Trim();
            if (!string.IsNullOrEmpty(side))
            {
                return side;
            }
        }

        return null;
    }

    private static bool TryParseExitStatus(JsonElement resultsObj, out ExitStatus exitStatus)
    {
        exitStatus = default;
        if (!SessionRoutePayloadParser.TryGetObjectProperty(resultsObj, "result", out JsonElement resEl))
        {
            return false;
        }

        if (resEl.ValueKind == JsonValueKind.Number && resEl.TryGetInt32(out int code))
        {
            if (Enum.IsDefined(typeof(ExitStatus), code))
            {
                exitStatus = (ExitStatus)code;
                return true;
            }

            return false;
        }

        if (resEl.ValueKind == JsonValueKind.String)
        {
            string? raw = resEl.GetString()?.Trim();
            return !string.IsNullOrEmpty(raw)
                   && Enum.TryParse(raw, ignoreCase: true, out exitStatus);
        }

        return false;
    }

    private static double? TryReadDoubleProperty(JsonElement obj, string propertyName)
    {
        if (!SessionRoutePayloadParser.TryGetObjectProperty(obj, propertyName, out JsonElement el))
        {
            return null;
        }

        if (el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out double d))
        {
            return d;
        }

        return null;
    }

    private static List<QuestStatus>? TryParseProfileQuests(JsonElement resultsObj)
    {
        if (!SessionRoutePayloadParser.TryGetObjectProperty(resultsObj, "profile", out JsonElement profObj)
            || profObj.ValueKind != JsonValueKind.Object
            || !SessionRoutePayloadParser.TryGetObjectProperty(profObj, "quests", out JsonElement questsEl)
            || questsEl.ValueKind != JsonValueKind.Array
            || questsEl.GetArrayLength() == 0)
        {
            return null;
        }

        var parsed = new List<QuestStatus>(questsEl.GetArrayLength());
        foreach (JsonElement qEl in questsEl.EnumerateArray())
        {
            if (qEl.ValueKind != JsonValueKind.Object
                || !SessionRoutePayloadParser.TryGetObjectProperty(qEl, "qid", out JsonElement qidEl)
                || qidEl.ValueKind != JsonValueKind.String
                || !TemplateTraversal.TryParseMongoId(qidEl.GetString(), out MongoId qid)
                || !TryParseQuestStatusEnum(qEl, out QuestStatusEnum status))
            {
                continue;
            }

            List<string>? completed = null;
            if (SessionRoutePayloadParser.TryGetObjectProperty(qEl, "completedConditions", out JsonElement ccEl)
                && ccEl.ValueKind == JsonValueKind.Array)
            {
                completed = new List<string>(ccEl.GetArrayLength());
                foreach (JsonElement condEl in ccEl.EnumerateArray())
                {
                    if (condEl.ValueKind == JsonValueKind.String)
                    {
                        string? cid = condEl.GetString();
                        if (!string.IsNullOrEmpty(cid))
                        {
                            completed.Add(cid);
                        }
                    }
                }
            }

            parsed.Add(new QuestStatus
            {
                QId = qid,
                StartTime = 0,
                Status = status,
                StatusTimers = [],
                CompletedConditions = completed
            });
        }

        return parsed.Count > 0 ? parsed : null;
    }

    private static bool TryParseQuestStatusEnum(JsonElement qObj, out QuestStatusEnum status)
    {
        status = default;
        if (!SessionRoutePayloadParser.TryGetObjectProperty(qObj, "status", out JsonElement statusEl))
        {
            return false;
        }

        if (statusEl.ValueKind == JsonValueKind.Number && statusEl.TryGetInt32(out int code))
        {
            if (Enum.IsDefined(typeof(QuestStatusEnum), code))
            {
                status = (QuestStatusEnum)code;
                return true;
            }

            return false;
        }

        if (statusEl.ValueKind == JsonValueKind.String)
        {
            string? raw = statusEl.GetString()?.Trim();
            return !string.IsNullOrEmpty(raw)
                   && Enum.TryParse(raw, ignoreCase: true, out status);
        }

        return false;
    }

    private static void CollectUsableFirKeysFromTransferItems(
        Dictionary<string, object>? extensionData,
        FrozenDictionary<MongoId, KeyDescriptor> catalogById,
        Dictionary<MongoId, int?> keyMaxUsesByTpl,
        HashSet<MongoId> destination)
    {
        if (!SessionRoutePayloadParser.TryGetJsonElement(extensionData, "transferItems", out JsonElement transferObj)
            || transferObj.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        foreach (JsonProperty bucket in transferObj.EnumerateObject())
        {
            if (bucket.Value.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (JsonElement itemEl in bucket.Value.EnumerateArray())
            {
                if (TryExtractUsableFirCatalogKey(itemEl, catalogById, keyMaxUsesByTpl, out MongoId keyTpl))
                {
                    destination.Add(keyTpl);
                }
            }
        }
    }

    private static void CollectUsableFirKeysFromInventorySubtree(
        JsonElement invObj,
        bool secureContainerOnly,
        FrozenDictionary<MongoId, KeyDescriptor> catalogById,
        Dictionary<MongoId, int?> keyMaxUsesByTpl,
        HashSet<MongoId> destination)
    {
        if (!SessionRoutePayloadParser.TryGetObjectProperty(invObj, "items", out JsonElement itemsEl)
            || itemsEl.ValueKind != JsonValueKind.Array
            || itemsEl.GetArrayLength() == 0)
        {
            return;
        }

        string? equipmentId = SessionRoutePayloadParser.TryGetObjectProperty(invObj, "equipment", out JsonElement eqEl)
                              && eqEl.ValueKind == JsonValueKind.String
            ? eqEl.GetString()?.Trim()
            : null;
        if (string.IsNullOrEmpty(equipmentId))
        {
            return;
        }

        var childrenByParent = new Dictionary<string, List<JsonElement>>(StringComparer.Ordinal);
        foreach (JsonElement itemEl in itemsEl.EnumerateArray())
        {
            if (itemEl.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            if (SessionRoutePayloadParser.TryGetObjectProperty(itemEl, "parentId", out JsonElement parentEl)
                && parentEl.ValueKind == JsonValueKind.String)
            {
                string? parentId = parentEl.GetString();
                if (!string.IsNullOrEmpty(parentId))
                {
                    if (!childrenByParent.TryGetValue(parentId, out List<JsonElement>? list))
                    {
                        list = [];
                        childrenByParent[parentId] = list;
                    }

                    list.Add(itemEl);
                }
            }
        }

        var queue = new Queue<string>();
        var visited = new HashSet<string>(StringComparer.Ordinal);

        if (secureContainerOnly)
        {
            // Walk from Equipment first to locate SecuredContainer node(s) within Equipment subtree
            var eqQueue = new Queue<string>();
            var eqVisited = new HashSet<string>(StringComparer.Ordinal) { equipmentId };
            eqQueue.Enqueue(equipmentId);

            while (eqQueue.Count > 0)
            {
                string curr = eqQueue.Dequeue();
                if (!childrenByParent.TryGetValue(curr, out List<JsonElement>? children))
                {
                    continue;
                }

                foreach (JsonElement child in children)
                {
                    string? childId = SessionRoutePayloadParser.TryGetObjectProperty(child, "_id", out JsonElement idEl)
                                      && idEl.ValueKind == JsonValueKind.String
                        ? idEl.GetString()
                        : null;
                    string? slotId = SessionRoutePayloadParser.TryGetObjectProperty(child, "slotId", out JsonElement slotEl)
                                     && slotEl.ValueKind == JsonValueKind.String
                        ? slotEl.GetString()
                        : null;

                    if (!string.IsNullOrEmpty(childId)
                        && string.Equals(slotId, "SecuredContainer", StringComparison.OrdinalIgnoreCase))
                    {
                        if (visited.Add(childId))
                        {
                            queue.Enqueue(childId);
                        }

                        continue;
                    }

                    if (!string.IsNullOrEmpty(childId) && eqVisited.Add(childId))
                    {
                        eqQueue.Enqueue(childId);
                    }
                }
            }
        }
        else
        {
            visited.Add(equipmentId);
            queue.Enqueue(equipmentId);
        }

        while (queue.Count > 0)
        {
            string parentId = queue.Dequeue();
            if (!childrenByParent.TryGetValue(parentId, out List<JsonElement>? children))
            {
                continue;
            }

            foreach (JsonElement child in children)
            {
                if (TryExtractUsableFirCatalogKey(child, catalogById, keyMaxUsesByTpl, out MongoId keyTpl))
                {
                    destination.Add(keyTpl);
                }

                if (SessionRoutePayloadParser.TryGetObjectProperty(child, "_id", out JsonElement idEl)
                    && idEl.ValueKind == JsonValueKind.String)
                {
                    string? childId = idEl.GetString();
                    if (!string.IsNullOrEmpty(childId) && visited.Add(childId))
                    {
                        queue.Enqueue(childId);
                    }
                }
            }
        }
    }

    private static bool TryExtractUsableFirCatalogKey(
        JsonElement itemEl,
        FrozenDictionary<MongoId, KeyDescriptor> catalogById,
        Dictionary<MongoId, int?> keyMaxUsesByTpl,
        out MongoId keyTpl)
    {
        keyTpl = default;
        if (itemEl.ValueKind != JsonValueKind.Object
            || !SessionRoutePayloadParser.TryGetObjectProperty(itemEl, "_tpl", out JsonElement tplEl)
            || tplEl.ValueKind != JsonValueKind.String
            || !TemplateTraversal.TryParseMongoId(tplEl.GetString(), out MongoId parsedTpl)
            || !catalogById.ContainsKey(parsedTpl))
        {
            return false;
        }

        if (!SessionRoutePayloadParser.TryGetObjectProperty(itemEl, "upd", out JsonElement updEl)
            || updEl.ValueKind != JsonValueKind.Object
            || !SessionRoutePayloadParser.TryGetObjectProperty(updEl, "SpawnedInSession", out JsonElement firEl)
            || firEl.ValueKind != JsonValueKind.True)
        {
            return false;
        }

        int? used = null;
        if (SessionRoutePayloadParser.TryGetObjectProperty(updEl, "Key", out JsonElement keyObj)
            && keyObj.ValueKind == JsonValueKind.Object
            && SessionRoutePayloadParser.TryGetObjectProperty(keyObj, "NumberOfUsages", out JsonElement usageEl)
            && usageEl.ValueKind == JsonValueKind.Number
            && usageEl.TryGetInt32(out int parsedUsage))
        {
            used = parsedUsage;
        }

        int? maxUses = keyMaxUsesByTpl.TryGetValue(parsedTpl, out int? liveMax) ? liveMax : catalogById[parsedTpl].MaxUses;
        if (!RaidSnapshotProvider.IsEligibleOwnedKey(maxUses, used))
        {
            return false;
        }

        keyTpl = parsedTpl;
        return true;
    }

    private static void CountOwnedQualifyingKeys(
        List<Item>? items,
        Dictionary<MongoId, int?> keyMaxUsesByTpl,
        out Dictionary<MongoId, int> usableCounts,
        out Dictionary<MongoId, int> firCounts)
    {
        usableCounts = [];
        firCounts = [];
        if (items == null || items.Count == 0)
        {
            return;
        }

        foreach (Item? it in items)
        {
            if (it == null || !keyMaxUsesByTpl.TryGetValue(it.Template, out int? maxUses))
            {
                continue;
            }

            if (!RaidSnapshotProvider.IsEligibleOwnedKey(maxUses, it.Upd?.Key?.NumberOfUsages))
            {
                continue;
            }

            usableCounts[it.Template] = usableCounts.GetValueOrDefault(it.Template, 0) + 1;
            if (it.Upd?.SpawnedInSession == true)
            {
                firCounts[it.Template] = firCounts.GetValueOrDefault(it.Template, 0) + 1;
            }
        }
    }
}
