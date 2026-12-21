using System.Collections.Frozen;
using System.Globalization;
using KeysInLoot.Core;
using KeysInLoot.Features;
using SPTarkov.Server.Core.Models.Common;

namespace KeysInLoot.Diagnostics;

public sealed partial class RaidLootReceiptFeature
{
    private void AppendRuleLines(
        List<string> lines,
        string resolvedMapId,
        ResolvedSettings settings,
        RaidSnapshot snapshot,
        IReadOnlyList<KeyDescriptor> catalogKeys,
        IReadOnlySet<MongoId> dynamicCappedKeys,
        RaidReceiptContext ctx,
        out HashSet<MongoId> activeQuestKeyIds,
        out HashSet<MongoId> activeFloorKeyIds)
    {
        activeQuestKeyIds = [];
        activeFloorKeyIds = [];

        string levelDesc;
        if (settings.SmartRules.EnableLevelScaling && snapshot.PartyLevel is { } lvl)
        {
            double cMult = EvalCurveSample(KeyKind.Key, KeyRarity.Common, lvl, settings);
            double rMult = EvalCurveSample(KeyKind.Key, KeyRarity.Rare, lvl, settings);
            double srMult = EvalCurveSample(KeyKind.Key, KeyRarity.SuperRare, lvl, settings);
            double urMult = EvalCurveSample(KeyKind.Key, KeyRarity.UltraRare, lvl, settings);
            double cardMult = EvalCurveSample(KeyKind.Keycard, KeyRarity.SuperRare, lvl, settings);
            levelDesc = string.Create(
                CultureInfo.InvariantCulture,
                $"Level(L{lvl}/{settings.SmartRules.LevelCurve.FullLevel}: C={cMult:F2}x, R={rMult:F2}x, SR={srMult:F2}x, UR={urMult:F2}x, Card={cardMult:F2}x)");
        }
        else
        {
            levelDesc = "Level=OFF";
        }

        string homeDesc;
        if (settings.SmartRules.EnableHomeMapBoost && settings.SmartRules.HomeMapBoostMultiplier > BalanceConstants.NeutralMultiplier)
        {
            int homeCount = 0;
            foreach (KeyDescriptor k in catalogKeys)
            {
                if (!settings.IsKeyExcluded(k.Id) && MapSlugResolver.MatchesHomeMap(k, resolvedMapId))
                {
                    homeCount++;
                }
            }

            homeDesc = string.Create(
                CultureInfo.InvariantCulture,
                $"Home={settings.SmartRules.HomeMapBoostMultiplier:F2}x ({homeCount} keys)");
        }
        else
        {
            homeDesc = "Home=OFF";
        }

        lines.Add(string.Create(
            CultureInfo.InvariantCulture,
            $"  Rules    : {levelDesc} | {homeDesc} | ClampHits={ctx.MaxCombinedClampHits}"));

        var jacketTarget = new LootTarget(IsLooseLoot: false, ContainerFamily.Jacket, dynamicCappedKeys);
        var safeTarget = new LootTarget(IsLooseLoot: false, ContainerFamily.Safe, dynamicCappedKeys);
        var looseTarget = new LootTarget(IsLooseLoot: true);
        var snapWithMap = snapshot with { MapId = resolvedMapId };
        var questLabels = new List<string>();
        var wishLabels = new List<string>();
        var blpLabels = new List<string>();
        int activeWishCount = 0;
        int activeBlpCount = 0;
        bool anyWishTapered = false;
        int dampenedCount = 0;
        int exemptOwnedCount = 0;

        foreach (KeyDescriptor k in catalogKeys)
        {
            if (settings.IsKeyExcluded(k.Id))
            {
                continue;
            }

            if (_questBoostEvaluator.Evaluate(k, jacketTarget, snapWithMap, settings) > BalanceConstants.NeutralMultiplier)
            {
                activeQuestKeyIds.Add(k.Id);
                if (questLabels.Count < 2)
                {
                    string qName = ResolveNeededQuestLabel(k, snapWithMap);
                    questLabels.Add(string.IsNullOrEmpty(qName) ? k.Name : $"{k.Name} [{qName}]");
                }
            }

            if (settings.EnableBadLuckProtection)
            {
                double blpMult = _badLuckEvaluator.EvaluateDetailed(k, jacketTarget, snapWithMap, settings, out int dryRaids);
                if (blpMult > BalanceConstants.NeutralMultiplier)
                {
                    activeBlpCount++;
                    if (blpLabels.Count < 2)
                    {
                        blpLabels.Add(string.Create(CultureInfo.InvariantCulture, $"{k.Name} ({dryRaids}d/{blpMult:0.0##}x)"));
                    }
                }
            }

            if (settings.EnableWishlistKeyBoost && settings.WishlistKeyBoostMultiplier > BalanceConstants.NeutralMultiplier)
            {
                double maxWishMult = Math.Max(
                    _wishlistBoostEvaluator.Evaluate(k, jacketTarget, snapWithMap, settings),
                    _wishlistBoostEvaluator.Evaluate(k, safeTarget, snapWithMap, settings));
                if (settings.LooseLoot.EnableLooseKeyBoost)
                {
                    maxWishMult = Math.Max(maxWishMult, _wishlistBoostEvaluator.Evaluate(k, looseTarget, snapWithMap, settings));
                }

                if (maxWishMult > BalanceConstants.NeutralMultiplier)
                {
                    activeWishCount++;
                    if (maxWishMult + 1e-9 < settings.WishlistKeyBoostMultiplier)
                    {
                        anyWishTapered = true;
                    }

                    if (wishLabels.Count < 2)
                    {
                        wishLabels.Add(k.Name);
                    }
                }
            }

            if (!snapshot.ActivePlayers.IsDefaultOrEmpty
                && snapshot.ActivePlayers.All(p => p.EligibleOwnedKeyIds.Contains(k.Id)))
            {
                if (OwnedKeyDampeningFeature.IsExemptFromDampening(k, settings.SmartRules.ExemptKeycardsAndLimitedKeys, templateTable))
                {
                    exemptOwnedCount++;
                }
                else if (settings.SmartRules.EnableOwnedKeyDampening && settings.SmartRules.OwnedKeyMultiplier < BalanceConstants.NeutralMultiplier)
                {
                    dampenedCount++;
                }
            }
        }

        string questDesc;
        if (!settings.SmartRules.EnableQuestKeyBoost)
        {
            questDesc = "Quest=OFF";
        }
        else if (activeQuestKeyIds.Count == 0)
        {
            questDesc = string.Create(CultureInfo.InvariantCulture, $"Quest={settings.SmartRules.QuestKeyBoostMultiplier:F2}x (0 active)");
        }
        else
        {
            string extraQ = activeQuestKeyIds.Count > questLabels.Count
                ? string.Create(CultureInfo.InvariantCulture, $", +{activeQuestKeyIds.Count - questLabels.Count} more")
                : string.Empty;
            questDesc = string.Create(
                CultureInfo.InvariantCulture,
                $"Quest={settings.SmartRules.QuestKeyBoostMultiplier:F2}x ({activeQuestKeyIds.Count} active: {string.Join(", ", questLabels)}{extraQ})");
        }

        string ownedDesc = settings.SmartRules.EnableOwnedKeyDampening
            ? string.Create(CultureInfo.InvariantCulture, $"Owned={settings.SmartRules.OwnedKeyMultiplier:F2}x ({dampenedCount} dampened, {exemptOwnedCount} exempt)")
            : "Owned=OFF";

        string floorDesc = "none";
        if (ctx.NativeFloors.Count > 0)
        {
            var distinctFloors = new List<string>();
            var seenFloorIds = new HashSet<MongoId>();
            foreach (NativeQuestFloorDiagnostic fl in ctx.NativeFloors)
            {
                if (fl.IsActive)
                {
                    activeFloorKeyIds.Add(fl.KeyId);
                }

                if (seenFloorIds.Add(fl.KeyId) && distinctFloors.Count < 2)
                {
                    distinctFloors.Add(string.Create(
                        CultureInfo.InvariantCulture,
                        $"{ShortFamilyLabel(fl.Family)}: {fl.KeyName} {fl.VanillaSharePercent:F2}% {(fl.IsActive ? "ACTIVE" : "RELEASED")}"));
                }
            }

            floorDesc = string.Join(", ", distinctFloors);
        }

        string wishDesc;
        if (!settings.EnableWishlistKeyBoost)
        {
            wishDesc = "WISH=OFF";
        }
        else if (activeWishCount == 0)
        {
            wishDesc = string.Create(CultureInfo.InvariantCulture, $"WISH={settings.WishlistKeyBoostMultiplier:F2}x (0 active)");
        }
        else
        {
            string taperNote = anyWishTapered ? ", tapered" : string.Empty;
            string extraWish = activeWishCount > wishLabels.Count
                ? string.Create(CultureInfo.InvariantCulture, $", +{activeWishCount - wishLabels.Count} more")
                : string.Empty;
            wishDesc = string.Create(
                CultureInfo.InvariantCulture,
                $"WISH={settings.WishlistKeyBoostMultiplier:F2}x ({activeWishCount} active{taperNote}: {string.Join(", ", wishLabels)}{extraWish})");
        }

        string blpDesc;
        if (!settings.EnableBadLuckProtection)
        {
            blpDesc = "BLP=OFF";
        }
        else if (activeBlpCount == 0)
        {
            blpDesc = string.Create(
                CultureInfo.InvariantCulture,
                $"BLP<={settings.BadLuckMaxMultiplier:0.0##}x (0 active)");
        }
        else
        {
            string extraBlp = activeBlpCount > blpLabels.Count
                ? string.Create(CultureInfo.InvariantCulture, $", +{activeBlpCount - blpLabels.Count} more")
                : string.Empty;
            blpDesc = string.Create(
                CultureInfo.InvariantCulture,
                $"BLP<={settings.BadLuckMaxMultiplier:0.0##}x ({activeBlpCount} active: {string.Join(", ", blpLabels)}{extraBlp})");
        }

        lines.Add($"             {questDesc} | {ownedDesc} | Floor=[{floorDesc}] | {wishDesc} | {blpDesc}");
    }

    internal void AppendSpawnedKeyLines(
        List<string> lines,
        Dictionary<MongoId, SpawnedKeyTally> spawnedKeysByTpl,
        string resolvedMapId,
        ResolvedSettings settings,
        RaidSnapshot snapshot,
        HashSet<MongoId> activeQuestKeyIds,
        HashSet<MongoId> activeFloorKeyIds,
        IReadOnlySet<MongoId>? dynamicCappedKeys = null)
    {
        IReadOnlySet<MongoId> cappedKeys = dynamicCappedKeys
                                           ?? ContainerLootFeature.CollectLiveSingleCopyWorldCappedKeys(locationConfig);
        var nonSafeTarget = new LootTarget(IsLooseLoot: false, ContainerFamily.Jacket, cappedKeys);
        var safeTarget = new LootTarget(IsLooseLoot: false, ContainerFamily.Safe, cappedKeys);
        var looseTarget = new LootTarget(IsLooseLoot: true);
        var snapWithMap = snapshot with { MapId = resolvedMapId };

        Dictionary<MongoId, double>? wishMultBySpawnedTpl = null;
        Dictionary<MongoId, double>? blpMultBySpawnedTpl = null;
        if (settings.EnableWishlistKeyBoost && settings.WishlistKeyBoostMultiplier > BalanceConstants.NeutralMultiplier)
        {
            foreach (SpawnedKeyTally tally in spawnedKeysByTpl.Values)
            {
                double wishMult = EvaluateSpawnedKeyWishlistMultiplier(
                    tally,
                    nonSafeTarget,
                    safeTarget,
                    looseTarget,
                    snapWithMap,
                    settings);
                if (wishMult > BalanceConstants.NeutralMultiplier)
                {
                    wishMultBySpawnedTpl ??= [];
                    wishMultBySpawnedTpl[tally.TemplateId] = wishMult;
                }
            }
        }

        if (settings.EnableBadLuckProtection)
        {
            foreach (SpawnedKeyTally tally in spawnedKeysByTpl.Values)
            {
                if (tally.Descriptor == null || settings.IsKeyExcluded(tally.TemplateId))
                {
                    continue;
                }

                double blpMult = _badLuckEvaluator.Evaluate(tally.Descriptor, nonSafeTarget, snapWithMap, settings);
                if (blpMult > BalanceConstants.NeutralMultiplier)
                {
                    blpMultBySpawnedTpl ??= [];
                    blpMultBySpawnedTpl[tally.TemplateId] = blpMult;
                }
            }
        }

        int totalKeys = 0;
        int containerCopies = 0;
        int looseCopies = 0;
        int commonCopies = 0;
        int rareCopies = 0;
        int superRareCopies = 0;
        int ultraRareCopies = 0;
        int cardCopies = 0;

        foreach (SpawnedKeyTally tally in spawnedKeysByTpl.Values)
        {
            totalKeys += tally.TotalCount;
            containerCopies += tally.ContainerCount;
            looseCopies += tally.LooseCount;

            if (tally.Descriptor is { Kind: KeyKind.Keycard })
            {
                cardCopies += tally.TotalCount;
            }
            else
            {
                switch (tally.Descriptor?.Rarity)
                {
                    case KeyRarity.UltraRare:
                        ultraRareCopies += tally.TotalCount;
                        break;
                    case KeyRarity.SuperRare:
                        superRareCopies += tally.TotalCount;
                        break;
                    case KeyRarity.Rare:
                        rareCopies += tally.TotalCount;
                        break;
                    default:
                        commonCopies += tally.TotalCount;
                        break;
                }
            }
        }

        List<SpawnedKeyTally> ordered = spawnedKeysByTpl.Values
            .OrderByDescending(t => ComputeKeyDisplayPriority(t, activeQuestKeyIds, activeFloorKeyIds, wishMultBySpawnedTpl, blpMultBySpawnedTpl))
            .ThenByDescending(static t => t.TotalCount)
            .ThenBy(static t => t.Name, StringComparer.Ordinal)
            .ThenBy(static t => t.TemplateId.ToString(), StringComparer.Ordinal)
            .ToList();

        int shownCount = Math.Min(
            ordered.Count,
            Math.Min(MaxDetailedSpawnedKeys, Math.Max(0, MaxReceiptLines - lines.Count - 1)));
        int remainingTemplates = ordered.Count - shownCount;
        int remainingCopies = 0;
        for (int i = shownCount; i < ordered.Count; i++)
        {
            remainingCopies += ordered[i].TotalCount;
        }

        // Guarantee total receipt lines <= MaxReceiptLines (25):
        // If preamble + header + shownCount + 1 > 25, fold the (+N other keys across M templates) note into the header!
        bool foldOverflowIntoHeader = remainingTemplates > 0
                                      && (lines.Count + 1 + shownCount + 1) > MaxReceiptLines;
        string headerOverflow = foldOverflowIntoHeader
            ? string.Create(CultureInfo.InvariantCulture, $" | +{remainingCopies} other keys across {remainingTemplates} templates")
            : string.Empty;

        lines.Add(string.Create(
            CultureInfo.InvariantCulture,
            $"  Spawned Keys ({totalKeys} total: {containerCopies} container, {looseCopies} loose | Common:{commonCopies}, Rare:{rareCopies}, SuperRare:{superRareCopies}, UltraRare:{ultraRareCopies}, Card:{cardCopies}{headerOverflow}):"));

        for (int i = 0; i < shownCount && lines.Count < MaxReceiptLines; i++)
        {
            SpawnedKeyTally t = ordered[i];
            string sources = FormatSourceSummary(t);
            string tier = t.Descriptor == null
                ? "Uncataloged"
                : t.Descriptor.Kind == KeyKind.Keycard
                    ? $"Keycard ({t.Descriptor.Rarity})"
                    : t.Descriptor.Rarity.ToString();

            string tags = string.Empty;
            if (t.Descriptor != null)
            {
                if (!settings.IsKeyExcluded(t.TemplateId))
                {
                    if (_homeMapEvaluator.Evaluate(t.Descriptor, nonSafeTarget, snapWithMap, settings) > BalanceConstants.NeutralMultiplier)
                    {
                        tags += ", Home";
                    }

                    if (activeQuestKeyIds.Contains(t.TemplateId))
                    {
                        tags += string.Create(CultureInfo.InvariantCulture, $", QUEST-{settings.SmartRules.QuestKeyBoostMultiplier:F1}x");
                    }

                    if (blpMultBySpawnedTpl != null
                        && blpMultBySpawnedTpl.TryGetValue(t.TemplateId, out double blpMult)
                        && blpMult > BalanceConstants.NeutralMultiplier)
                    {
                        tags += string.Create(CultureInfo.InvariantCulture, $", BLP-{blpMult:0.0##}x");
                    }

                    if (wishMultBySpawnedTpl != null
                        && wishMultBySpawnedTpl.TryGetValue(t.TemplateId, out double wishMult)
                        && wishMult > BalanceConstants.NeutralMultiplier)
                    {
                        tags += string.Create(CultureInfo.InvariantCulture, $", WISH-{wishMult:0.0##}x");
                    }

                    if (_ownedDampeningEvaluator.Evaluate(t.Descriptor, nonSafeTarget, snapWithMap, settings) < BalanceConstants.NeutralMultiplier)
                    {
                        tags += string.Create(CultureInfo.InvariantCulture, $", Owned-{settings.SmartRules.OwnedKeyMultiplier:F2}x");
                    }

                    if (activeFloorKeyIds.Contains(t.TemplateId))
                    {
                        tags += ", Floor";
                    }
                }

                double userMult = settings.GetUserKeyMultiplier(t.TemplateId);
                if (userMult != BalanceConstants.NeutralMultiplier)
                {
                    tags += userMult is > 0.0 and < 0.01
                        ? string.Create(CultureInfo.InvariantCulture, $", User-{userMult:0.0###}x")
                        : string.Create(CultureInfo.InvariantCulture, $", User-{userMult:F2}x");
                }
            }

            lines.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"    * {t.Name} x{t.TotalCount} [{sources}, {tier}{tags}]"));
        }

        if (remainingTemplates > 0 && !foldOverflowIntoHeader && lines.Count < MaxReceiptLines)
        {
            lines.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"    * (+{remainingCopies} other keys across {remainingTemplates} templates)"));
        }
    }

    private double EvaluateSpawnedKeyWishlistMultiplier(
        SpawnedKeyTally tally,
        LootTarget nonSafeTarget,
        LootTarget safeTarget,
        LootTarget looseTarget,
        RaidSnapshot snapshot,
        ResolvedSettings settings)
    {
        if (tally.Descriptor == null || settings.IsKeyExcluded(tally.TemplateId))
        {
            return BalanceConstants.NeutralMultiplier;
        }

        double best = BalanceConstants.NeutralMultiplier;
        foreach (string sourceLabel in tally.Sources.Keys)
        {
            double candidate = sourceLabel switch
            {
                "Safe" => _wishlistBoostEvaluator.Evaluate(tally.Descriptor, safeTarget, snapshot, settings),
                "Jacket" or "Drawer" or "Duffle" or "DeadScav" or "Custom" =>
                    _wishlistBoostEvaluator.Evaluate(tally.Descriptor, nonSafeTarget, snapshot, settings),
                _ when sourceLabel.StartsWith("Loose", StringComparison.Ordinal) && settings.LooseLoot.EnableLooseKeyBoost =>
                    _wishlistBoostEvaluator.Evaluate(tally.Descriptor, looseTarget, snapshot, settings),
                _ => BalanceConstants.NeutralMultiplier
            };
            if (candidate > best)
            {
                best = candidate;
            }
        }

        return best;
    }

    private static int ComputeKeyDisplayPriority(
        SpawnedKeyTally tally,
        HashSet<MongoId> activeQuestKeyIds,
        HashSet<MongoId> activeFloorKeyIds,
        Dictionary<MongoId, double>? wishMultBySpawnedTpl,
        Dictionary<MongoId, double>? blpMultBySpawnedTpl)
    {
        KeyDescriptor? d = tally.Descriptor;
        if (d?.Rarity == KeyRarity.UltraRare)
        {
            return 600;
        }

        if (d?.Kind == KeyKind.Keycard)
        {
            return 500;
        }

        if (blpMultBySpawnedTpl != null && blpMultBySpawnedTpl.ContainsKey(tally.TemplateId))
        {
            return 425;
        }

        if (activeQuestKeyIds.Contains(tally.TemplateId))
        {
            return 400;
        }

        if (wishMultBySpawnedTpl != null && wishMultBySpawnedTpl.ContainsKey(tally.TemplateId))
        {
            return 375;
        }

        if (activeFloorKeyIds.Contains(tally.TemplateId))
        {
            return 350;
        }

        return d?.Rarity switch
        {
            KeyRarity.SuperRare => 300,
            KeyRarity.Rare => 200,
            KeyRarity.Common => 100,
            _ => 50
        };
    }

    private static string FormatSourceSummary(SpawnedKeyTally tally)
    {
        if (tally.Sources.Count == 1)
        {
            var only = tally.Sources.First();
            return tally.TotalCount == 1
                ? only.Key
                : string.Create(CultureInfo.InvariantCulture, $"{only.Key} x{only.Value}");
        }

        return string.Join(
            ", ",
            tally.Sources
                .OrderByDescending(static kv => kv.Value)
                .ThenBy(static kv => kv.Key, StringComparer.Ordinal)
                .Select(static kv => string.Create(CultureInfo.InvariantCulture, $"{kv.Key} x{kv.Value}")));
    }

    private static double EvalCurveSample(KeyKind kind, KeyRarity rarity, int level, ResolvedSettings settings)
    {
        var sample = new KeyDescriptor(
            default,
            string.Empty,
            kind,
            rarity,
            40,
            IsCurated: true,
            IsMapEntryKey: false,
            ExemptFromDampening: false,
            FrozenSet<string>.Empty,
            FrozenSet<MongoId>.Empty);
        return LevelProgressionFeature.EvaluateCurve(sample, level, settings);
    }
}
