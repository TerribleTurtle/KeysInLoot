using System.Collections.Frozen;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Utils.Json;

namespace KeysInLoot.Core;

/// <summary>
/// Shared helper for inspecting SPT <c>TemplateTable.Quests</c> <c>AvailableForFinish</c> key conditions
/// (<c>FindItem</c> and <c>HandoverItem</c>, never <c>SellItemToTrader</c>) across <see cref="KeyCatalog"/>,
/// <see cref="RaidSnapshotProvider"/>, <see cref="Features.ActiveQuestBoostFeature"/>,
/// <see cref="Features.QuestBadLuckFeature"/>, <see cref="SessionRouteTracker"/>, and
/// <see cref="Diagnostics.RaidLootReceiptFeature"/>.
/// </summary>
public static class QuestKeyHelper
{
    public readonly record struct ActiveQuestKeyRequirements(
        FrozenSet<MongoId> FirRequiredKeyIds,
        FrozenDictionary<MongoId, int> RequiredCountByKeyId)
    {
        public static readonly ActiveQuestKeyRequirements Empty = new(
            FrozenSet<MongoId>.Empty,
            FrozenDictionary<MongoId, int>.Empty);
    }

    public static bool IsFindOrHandoverCondition(string? conditionType) =>
        string.Equals(conditionType, "FindItem", StringComparison.OrdinalIgnoreCase)
        || string.Equals(conditionType, "HandoverItem", StringComparison.OrdinalIgnoreCase);

    public static bool IsHandoverCondition(string? conditionType) =>
        string.Equals(conditionType, "HandoverItem", StringComparison.OrdinalIgnoreCase);

    public static void CollectConditionTargetIds(QuestCondition? condition, List<MongoId> destination)
    {
        ListOrT<string>? target = condition?.Target;
        if (target == null)
        {
            return;
        }

        if (target.IsList && target.List is { Count: > 0 })
        {
            foreach (string rawId in target.List)
            {
                if (TemplateTraversal.TryParseMongoId(rawId, out MongoId parsed))
                {
                    destination.Add(parsed);
                }
            }

            return;
        }

        if (target.IsItem && !string.IsNullOrWhiteSpace(target.Item)
            && TemplateTraversal.TryParseMongoId(target.Item, out MongoId singleParsed))
        {
            destination.Add(singleParsed);
        }
    }

    /// <summary>
    /// Scans <c>TemplateTable.Quests</c> <c>AvailableForFinish</c> conditions (<c>FindItem</c> or <c>HandoverItem</c>,
    /// never <c>SellItemToTrader</c>) and returns a mapping of <c>KeyTemplateId -> QuestIds</c>.
    /// </summary>
    public static Dictionary<MongoId, HashSet<MongoId>> DiscoverQuestIdsByKey(
        Dictionary<MongoId, Quest>? quests,
        IReadOnlySet<MongoId>? withheldQuestIds = null,
        IReadOnlySet<MongoId>? retiredQuestIds = null)
    {
        var discovered = new Dictionary<MongoId, HashSet<MongoId>>();
        if (quests is not { Count: > 0 })
        {
            return discovered;
        }

        var targetIds = new List<MongoId>(4);
        foreach (var (questId, quest) in quests)
        {
            if ((withheldQuestIds != null && withheldQuestIds.Contains(questId))
                || (retiredQuestIds != null && retiredQuestIds.Contains(questId)))
            {
                continue;
            }

            List<QuestCondition>? finishConditions = quest?.Conditions?.AvailableForFinish;
            if (finishConditions is not { Count: > 0 })
            {
                continue;
            }

            foreach (QuestCondition? cond in finishConditions)
            {
                if (cond == null || !IsFindOrHandoverCondition(cond.ConditionType))
                {
                    continue;
                }

                targetIds.Clear();
                CollectConditionTargetIds(cond, targetIds);
                foreach (MongoId targetId in targetIds)
                {
                    if (!discovered.TryGetValue(targetId, out HashSet<MongoId>? questSet))
                    {
                        questSet = [];
                        discovered[targetId] = questSet;
                    }

                    questSet.Add(questId);
                }
            }
        }

        return discovered;
    }

    /// <summary>
    /// Collects <c>(QuestId, KeyId)</c> pairs for currently <see cref="QuestStatusEnum.Started"/> quests where
    /// <c>AvailableForFinish</c> has at least one <c>HandoverItem</c> condition targeting <c>KeyId</c> AND every
    /// such <c>HandoverItem</c> condition is present in <see cref="QuestStatus.CompletedConditions"/>.
    /// Standalone <c>FindItem</c> completions are intentionally excluded so door-unlock quests never stop boosting
    /// if a player loses the key before completing the room/transit objective.
    /// </summary>
    public static FrozenSet<(MongoId QuestId, MongoId KeyId)> CollectCompletedHandoverQuestKeys(
        IEnumerable<QuestStatus>? playerQuests,
        Dictionary<MongoId, Quest>? questsDb)
    {
        if (playerQuests == null || questsDb is not { Count: > 0 })
        {
            return FrozenSet<(MongoId QuestId, MongoId KeyId)>.Empty;
        }

        HashSet<(MongoId QuestId, MongoId KeyId)>? completedHandovers = null;
        var targetIds = new List<MongoId>(4);
        var handoverCondsByKey = new Dictionary<MongoId, List<string>>();

        foreach (QuestStatus? status in playerQuests)
        {
            if (status == null
                || status.Status != QuestStatusEnum.Started
                || status.CompletedConditions is not { Count: > 0 }
                || !questsDb.TryGetValue(status.QId, out Quest? quest)
                || quest?.Conditions?.AvailableForFinish is not { Count: > 0 } finishConditions)
            {
                continue;
            }

            handoverCondsByKey.Clear();
            foreach (QuestCondition? cond in finishConditions)
            {
                if (cond == null || !IsHandoverCondition(cond.ConditionType))
                {
                    continue;
                }

                targetIds.Clear();
                CollectConditionTargetIds(cond, targetIds);
                if (targetIds.Count == 0)
                {
                    continue;
                }

                string condIdStr = cond.Id.ToString();
                foreach (MongoId targetId in targetIds)
                {
                    if (!handoverCondsByKey.TryGetValue(targetId, out List<string>? condIds))
                    {
                        condIds = [];
                        handoverCondsByKey[targetId] = condIds;
                    }

                    condIds.Add(condIdStr);
                }
            }

            if (handoverCondsByKey.Count == 0)
            {
                continue;
            }

            var completedIds = new HashSet<string>(status.CompletedConditions, StringComparer.OrdinalIgnoreCase);
            foreach (var (keyId, condIds) in handoverCondsByKey)
            {
                bool allCompleted = true;
                foreach (string condIdStr in condIds)
                {
                    if (!completedIds.Contains(condIdStr))
                    {
                        allCompleted = false;
                        break;
                    }
                }

                if (allCompleted)
                {
                    completedHandovers ??= [];
                    completedHandovers.Add((status.QId, keyId));
                }
            }
        }

        return completedHandovers != null
            ? completedHandovers.ToFrozenSet()
            : FrozenSet<(MongoId QuestId, MongoId KeyId)>.Empty;
    }

    /// <summary>
    /// Inspects incomplete <c>FindItem</c>/<c>HandoverItem</c> conditions across <see cref="QuestStatusEnum.Started"/>
    /// quests to determine which keys currently have an incomplete <c>onlyFoundInRaid: true</c> requirement and the
    /// maximum copy count (<c>Value &gt; 1</c>, e.g., 2x or 10x Labs access keycards) required by active quests.
    /// </summary>
    public static ActiveQuestKeyRequirements CollectActiveKeyRequirements(
        IEnumerable<QuestStatus>? playerQuests,
        Dictionary<MongoId, Quest>? questsDb,
        IReadOnlySet<(MongoId QuestId, MongoId KeyId)>? completedHandovers)
    {
        if (playerQuests == null || questsDb is not { Count: > 0 })
        {
            return ActiveQuestKeyRequirements.Empty;
        }

        HashSet<MongoId>? firRequired = null;
        Dictionary<MongoId, int>? requiredCountByKey = null;
        var targetIds = new List<MongoId>(4);

        foreach (QuestStatus? status in playerQuests)
        {
            if (status == null
                || status.Status != QuestStatusEnum.Started
                || !questsDb.TryGetValue(status.QId, out Quest? quest)
                || quest?.Conditions?.AvailableForFinish is not { Count: > 0 } finishConditions)
            {
                continue;
            }

            HashSet<string>? completedIds = status.CompletedConditions is { Count: > 0 }
                ? new HashSet<string>(status.CompletedConditions, StringComparer.OrdinalIgnoreCase)
                : null;

            foreach (QuestCondition? cond in finishConditions)
            {
                if (cond == null || !IsFindOrHandoverCondition(cond.ConditionType))
                {
                    continue;
                }

                if (completedIds != null && completedIds.Contains(cond.Id.ToString()))
                {
                    continue;
                }

                targetIds.Clear();
                CollectConditionTargetIds(cond, targetIds);
                if (targetIds.Count == 0)
                {
                    continue;
                }

                bool requiresFir = cond.OnlyFoundInRaid == true;
                int requiredCount = cond.Value is > 1.0 && double.IsFinite(cond.Value.Value)
                    ? (int)Math.Ceiling(cond.Value.Value)
                    : 1;

                foreach (MongoId keyId in targetIds)
                {
                    if (completedHandovers != null && completedHandovers.Contains((status.QId, keyId)))
                    {
                        continue;
                    }

                    if (requiresFir)
                    {
                        firRequired ??= [];
                        firRequired.Add(keyId);
                    }

                    if (requiredCount > 1)
                    {
                        requiredCountByKey ??= [];
                        if (!requiredCountByKey.TryGetValue(keyId, out int existing) || requiredCount > existing)
                        {
                            requiredCountByKey[keyId] = requiredCount;
                        }
                    }
                }
            }
        }

        return new ActiveQuestKeyRequirements(
            FirRequiredKeyIds: firRequired != null ? firRequired.ToFrozenSet() : FrozenSet<MongoId>.Empty,
            RequiredCountByKeyId: requiredCountByKey != null ? requiredCountByKey.ToFrozenDictionary() : FrozenDictionary<MongoId, int>.Empty);
    }

    public static bool IsQuestKeyStillNeeded(PlayerRaidState player, MongoId questId, MongoId keyId) =>
        player.StartedQuestIds != null
        && player.StartedQuestIds.Contains(questId)
        && (player.CompletedHandoverQuestKeys == null || !player.CompletedHandoverQuestKeys.Contains((questId, keyId)));

    public static bool HasUnresolvedActiveQuestForKey(PlayerRaidState player, KeyDescriptor key) =>
        HasUnresolvedActiveQuestForKey(player.StartedQuestIds, player.CompletedHandoverQuestKeys, key);

    public static bool HasUnresolvedActiveQuestForKey(
        IReadOnlySet<MongoId>? startedQuestIds,
        IReadOnlySet<(MongoId QuestId, MongoId KeyId)>? completedHandovers,
        KeyDescriptor key)
    {
        if (startedQuestIds is not { Count: > 0 } || key.QuestIds.Count == 0)
        {
            return false;
        }

        foreach (MongoId qid in key.QuestIds)
        {
            if (startedQuestIds.Contains(qid)
                && (completedHandovers == null || !completedHandovers.Contains((qid, key.Id))))
            {
                return true;
            }
        }

        return false;
    }
}
