using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;

namespace KeysInLoot.Core;

/// <summary>
/// Shared MongoId validation and bounded parent-chain key template traversal helpers
/// reused across <see cref="ConfigLoader"/>, <see cref="KeyCatalog"/>, and <see cref="RaidSnapshotProvider"/>.
/// </summary>
internal static class TemplateTraversal
{
    public static bool TryParseMongoId(string? rawId, out MongoId id)
    {
        if (!string.IsNullOrWhiteSpace(rawId))
        {
            string trimmed = rawId.Trim();
            if (MongoId.IsValidMongoId(trimmed))
            {
                id = new MongoId(trimmed.ToLowerInvariant());
                return true;
            }
        }

        id = default;
        return false;
    }

    public static bool IsAbstractKeyNode(MongoId id, TemplateItem tpl)
    {
        if (string.Equals(tpl.Type, "Node", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return id == BalanceConstants.KeyRootBaseclassId
               || id == BalanceConstants.KeyMechanicalBaseclassId
               || id == BalanceConstants.KeycardBaseclassId;
    }

    public static bool TryResolveKeyKind(
        MongoId itemId,
        IReadOnlyDictionary<MongoId, TemplateItem> items,
        out KeyKind kind)
    {
        kind = KeyKind.Key;
        var visited = new HashSet<MongoId> { itemId };
        MongoId currentId = itemId;
        bool sawKeycard = false;

        for (int depth = 0; depth < BalanceConstants.MaxTemplateParentTraversalDepth; depth++)
        {
            if (!items.TryGetValue(currentId, out var currentTpl)
                || !TryParseMongoId(currentTpl.Parent, out MongoId parentId))
            {
                return false;
            }

            if (parentId == BalanceConstants.KeycardBaseclassId)
            {
                sawKeycard = true;
            }

            if (parentId == BalanceConstants.KeyRootBaseclassId)
            {
                kind = sawKeycard ? KeyKind.Keycard : KeyKind.Key;
                return true;
            }

            if (!visited.Add(parentId))
            {
                return false;
            }

            currentId = parentId;
        }

        return false;
    }
}
