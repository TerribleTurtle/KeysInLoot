using System.Collections.Frozen;
using System.Diagnostics;
using System.Globalization;
using KeysInLoot.Core;
using KeysInLoot.Features;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;

namespace KeysInLoot.Diagnostics;

public sealed partial class RaidLootReceiptFeature
{
    private string BuildReceiptMessage(
        string locationId,
        string resolvedMapId,
        string? fallbackMapKey,
        ResolvedSettings settings,
        RaidSnapshot snapshot,
        RaidReceiptContext ctx,
        List<SpawnpointTemplate> spawned)
    {
        FrozenDictionary<MongoId, KeyDescriptor> catalogById = keyCatalog.ById;
        IReadOnlyList<KeyDescriptor> catalogKeys = keyCatalog.Keys;
        Dictionary<MongoId, TemplateItem>? templateItems = templateTable?.Items;

        var familyTotals = new Dictionary<ContainerFamily, (int Spawned, int Items, int RndKeys, int FrcKeys)>
        {
            [ContainerFamily.Jacket] = default,
            [ContainerFamily.FilingCabinetDrawer] = default,
            [ContainerFamily.DuffleBag] = default,
            [ContainerFamily.Safe] = default,
            [ContainerFamily.DeadScav] = default,
            [ContainerFamily.Custom] = default,
        };
        (int Spawned, int Items, int Keys) otherStatic = default;

        int totalContainersSpawned = 0;
        int totalRndContainerKeys = 0;
        int totalFrcContainerKeys = 0;
        int nestedContainerKeys = 0;
        int loosePointsSpawned = 0;
        int looseGuarKeys = 0;
        int looseRolledKeys = 0;

        var spawnedKeysByTpl = new Dictionary<MongoId, SpawnedKeyTally>();
        var creditedForcedPerContainer = new HashSet<MongoId>();

        foreach (SpawnpointTemplate? sp in spawned)
        {
            if (sp?.Items == null)
            {
                continue;
            }

            if (!string.IsNullOrEmpty(sp.Id) && ctx.StaticWeaponIds.Contains(sp.Id))
            {
                continue;
            }

            using IEnumerator<SptLootItem> e = sp.Items.GetEnumerator();
            if (!e.MoveNext() || e.Current == null)
            {
                continue;
            }

            SptLootItem root = e.Current;
            MongoId rootTpl = root.Template;
            bool isTargetFamily = BalanceConstants.TargetContainersByTemplateId.TryGetValue(rootTpl, out ContainerFamily family);
            bool isCustomFamily = !isTargetFamily && settings.CustomContainerTargets.ContainsKey(rootTpl);
            if (isCustomFamily)
            {
                family = ContainerFamily.Custom;
            }

            bool isContainer = sp.IsContainer == true || isTargetFamily || isCustomFamily;
            if (isContainer)
            {
                totalContainersSpawned++;
                string rootId = root.Id.ToString();
                creditedForcedPerContainer.Clear();

                int directItems = 0;
                int rndKeys = 0;
                int frcKeys = 0;

                while (e.MoveNext())
                {
                    SptLootItem? child = e.Current;
                    if (child == null)
                    {
                        continue;
                    }

                    bool isDirectContainerChild = !string.IsNullOrEmpty(child.ParentId)
                                                  && string.Equals(child.ParentId, rootId, StringComparison.Ordinal);

                    if (isDirectContainerChild)
                    {
                        directItems++;
                        if (TryIdentifyKey(child.Template, catalogById, templateItems, out KeyDescriptor? kd))
                        {
                            bool isForced = !string.IsNullOrEmpty(sp.Id)
                                            && ctx.StaticForcedPairs.Contains((sp.Id, child.Template))
                                            && creditedForcedPerContainer.Add(child.Template);
                            if (isForced)
                            {
                                frcKeys++;
                                totalFrcContainerKeys++;
                            }
                            else
                            {
                                rndKeys++;
                                totalRndContainerKeys++;
                            }

                            string srcLabel = (isTargetFamily || isCustomFamily)
                                ? ShortFamilyLabel(family)
                                : "Static";
                            RecordSpawnedKey(spawnedKeysByTpl, child.Template, kd, templateItems, srcLabel);
                        }
                    }
                    else if (TryIdentifyKey(child.Template, catalogById, templateItems, out KeyDescriptor? nestedKd))
                    {
                        nestedContainerKeys++;
                        RecordSpawnedKey(spawnedKeysByTpl, child.Template, nestedKd, templateItems, "Nested");
                    }
                }

                if (isTargetFamily || isCustomFamily)
                {
                    var prev = familyTotals[family];
                    familyTotals[family] = (
                        prev.Spawned + 1,
                        prev.Items + directItems,
                        prev.RndKeys + rndKeys,
                        prev.FrcKeys + frcKeys);
                }
                else
                {
                    otherStatic = (
                        otherStatic.Spawned + 1,
                        otherStatic.Items + directItems,
                        otherStatic.Keys + rndKeys + frcKeys);
                }
            }
            else
            {
                loosePointsSpawned++;
                SptLootItem? rootLoose = string.IsNullOrEmpty(root.ParentId) ? root : null;
                if (rootLoose == null)
                {
                    while (e.MoveNext())
                    {
                        if (e.Current != null && string.IsNullOrEmpty(e.Current.ParentId))
                        {
                            rootLoose = e.Current;
                            break;
                        }
                    }
                }

                if (rootLoose != null && TryIdentifyKey(rootLoose.Template, catalogById, templateItems, out KeyDescriptor? looseKd))
                {
                    bool isGuarOrForced = sp.IsAlwaysSpawn == true
                                          || (!string.IsNullOrEmpty(sp.Id) && ctx.ForcedOrGuaranteedLoosePointIds.Contains(sp.Id));
                    if (isGuarOrForced)
                    {
                        looseGuarKeys++;
                        RecordSpawnedKey(spawnedKeysByTpl, rootLoose.Template, looseKd, templateItems, "Loose-Forced");
                    }
                    else
                    {
                        looseRolledKeys++;
                        RecordSpawnedKey(spawnedKeysByTpl, rootLoose.Template, looseKd, templateItems, "Loose-Rolled");
                    }
                }
            }
        }

        double elapsedMs = Stopwatch.GetElapsedTime(ctx.StartTimestamp).TotalMilliseconds;
        string mapLabel = ContainerLootFeature.FormatMapDebugLabel(resolvedMapId, fallbackMapKey);
        double mapMult = ContainerLootFeature.ResolveMapMultiplier(resolvedMapId, settings.MapMultipliers, fallbackMapKey);

        var lines = new List<string>(MaxReceiptLines)
        {
            $"[KeysInLoot] ── Pre-Raid Loot Receipt: {mapLabel} [{elapsedMs.ToString("F1", CultureInfo.InvariantCulture)} ms] ──────────────────",
            BuildConfigLine(settings, mapMult, ctx.LiveCappedWorldKeyCount),
            BuildSptLootLine(locationId, resolvedMapId),
            BuildSessionLine(snapshot, ctx)
        };

        HashSet<MongoId> dynamicCappedKeys = ContainerLootFeature.CollectLiveSingleCopyWorldCappedKeys(locationConfig);
        AppendPlayerLines(lines, snapshot, ctx.SnapshotTrace);
        AppendRuleLines(lines, resolvedMapId, settings, snapshot, catalogKeys, dynamicCappedKeys, ctx, out HashSet<MongoId> activeQuestKeyIds, out HashSet<MongoId> activeFloorKeyIds);
        AppendContainerLines(lines, familyTotals, otherStatic, totalContainersSpawned, totalRndContainerKeys, totalFrcContainerKeys, nestedContainerKeys, ctx, settings);
        lines.Add(BuildLooseLine(locationId, resolvedMapId, loosePointsSpawned, looseGuarKeys, looseRolledKeys, spawnedKeysByTpl, ctx.LooseTelemetry));
        AppendSpawnedKeyLines(lines, spawnedKeysByTpl, resolvedMapId, settings, snapshot, activeQuestKeyIds, activeFloorKeyIds, dynamicCappedKeys);

        return string.Join('\n', lines);
    }

    private string BuildConfigLine(ResolvedSettings settings, double mapMult, int liveCappedCount)
    {
        int cappedCount = liveCappedCount > 0 ? liveCappedCount : CountLiveSingleCopyWorldCaps();
        string capGuard = settings.ProtectCappedWorldKeySpawns
            ? $"ON ({cappedCount.ToString(CultureInfo.InvariantCulture)} global)"
            : "OFF";
        string overridesSegment = (settings.ExcludedKeys.Count > 0 || settings.KeyMultipliers.Count > 0)
            ? string.Create(
                CultureInfo.InvariantCulture,
                $" | overrides={settings.ExcludedKeys.Count} excl, {settings.KeyMultipliers.Count} mult")
            : string.Empty;
        return string.Create(
            CultureInfo.InvariantCulture,
            $"  Config   : preset={settings.Preset} | spawnMult={settings.SpawnWeightMultiplier:F2}x | mapMult={mapMult:F2}x | maxStack={settings.MaxCombinedKeyMultiplier:F1}x | cap1Guard={capGuard}{overridesSegment}");
    }

    private string BuildSptLootLine(string locationId, string resolvedMapId)
    {
        double staticMult = LookupMapDouble(locationConfig?.StaticLootMultiplier, locationId, resolvedMapId, 1.0);
        double looseMult = LookupMapDouble(locationConfig?.LooseLootMultiplier, locationId, resolvedMapId, 1.0);
        bool randEnabled = IsContainerRandomisationEnabled(locationId, resolvedMapId);
        bool allowDupes = locationConfig?.AllowDuplicateItemsInStaticContainers == true;

        return string.Create(
            CultureInfo.InvariantCulture,
            $"  SPT Loot : staticMult={staticMult:F2}x | looseMult={looseMult:F2}x | randContainers={(randEnabled ? "ON" : "OFF")} | allowStaticDupes={(allowDupes ? "ON" : "OFF")}");
    }

    private static string BuildSessionLine(RaidSnapshot snapshot, RaidReceiptContext ctx)
    {
        SnapshotDiagnosticTrace? trace = ctx.SnapshotTrace;
        string ageSuffix = trace?.TriggerAge is { } age
            ? age.TotalSeconds < 1.0
                ? string.Create(CultureInfo.InvariantCulture, $", {age.TotalMilliseconds:F0}ms ago")
                : string.Create(CultureInfo.InvariantCulture, $", {age.TotalSeconds:F1}s ago")
            : string.Empty;

        string modeDesc;
        if (snapshot.ActivePlayers.IsDefaultOrEmpty)
        {
            modeDesc = "Fallback (no active profile)";
        }
        else if (trace == null)
        {
            modeDesc = snapshot.ActivePlayers.Length == 1
                ? "Custom/Harness (1 active player)"
                : string.Create(CultureInfo.InvariantCulture, $"Custom/Harness ({snapshot.ActivePlayers.Length} active players)");
        }
        else if (trace.IsSoloIsolation)
        {
            modeDesc = $"Solo (isolated via {BalanceConstants.LocalRaidStartRoute}{ageSuffix})";
        }
        else
        {
            modeDesc = trace.TriggerKind switch
            {
                RaidTriggerKind.FikaPairedLaunch => $"FIKA Co-op (paired {BalanceConstants.FikaRaidCreateRoute} -> {BalanceConstants.LocalRaidStartRoute}{ageSuffix})",
                RaidTriggerKind.FikaTransitContinuation => $"FIKA Co-op (transit {BalanceConstants.LocalRaidStartRoute}{ageSuffix})",
                RaidTriggerKind.FikaRaidCreate => $"FIKA Co-op ({BalanceConstants.FikaRaidCreateRoute}{ageSuffix})",
                _ when !string.IsNullOrEmpty(trace.TriggerRoute) => $"FIKA Co-op (squad via {trace.TriggerRoute}{ageSuffix})",
                _ => "FIKA Co-op (active squad)"
            };
        }

        string partyDesc = snapshot.PartyLevel.HasValue
            ? snapshot.PartyLevel.Value.ToString(CultureInfo.InvariantCulture)
            : "default (1.0x)";

        string excludedDesc = trace != null
            ? string.Create(
                CultureInfo.InvariantCulture,
                $" | excluded: {trace.HeadlessExcluded} headless, {trace.LoggedOutExcluded} logged-out, {trace.UninitializedExcluded} uninit{(trace.ActivityReflectionFailedOpen ? ", activityMap=fail-open" : string.Empty)}")
            : string.Empty;

        return $"  Session  : {modeDesc} | partyLevel={partyDesc}{excludedDesc}";
    }

    private static void AppendPlayerLines(
        List<string> lines,
        RaidSnapshot snapshot,
        SnapshotDiagnosticTrace? trace)
    {
        if (snapshot.ActivePlayers.IsDefaultOrEmpty)
        {
            lines.Add("  Players  : none (neutral 1.00x smart-rule fallback)");
            return;
        }

        var formatted = new List<string>(snapshot.ActivePlayers.Length);
        if (trace?.Players is { Count: > 0 })
        {
            for (int i = 0; i < trace.Players.Count; i++)
            {
                PlayerDiagnosticEntry p = trace.Players[i];
                formatted.Add(string.Create(
                    CultureInfo.InvariantCulture,
                    $"[{i + 1}] {p.Nickname} ({p.Side} L{p.Level}, ..{p.SessionSuffix}: quests={p.StartedQuestCount}, owned={p.EligibleOwnedKeyCount}, +{p.WornSparedKeyCount} worn)"));
            }
        }
        else
        {
            for (int i = 0; i < snapshot.ActivePlayers.Length; i++)
            {
                PlayerRaidState p = snapshot.ActivePlayers[i];
                formatted.Add(string.Create(
                    CultureInfo.InvariantCulture,
                    $"[{i + 1}] PMC (L{p.Level}: quests={p.StartedQuestIds.Count}, owned={p.EligibleOwnedKeyIds.Count})"));
            }
        }

        if (formatted.Count <= 2)
        {
            lines.Add($"  Players  : {string.Join(" | ", formatted)}");
            return;
        }

        lines.Add($"  Players  : {formatted[0]} | {formatted[1]}");
        if (formatted.Count <= 4)
        {
            lines.Add($"             {string.Join(" | ", formatted.Skip(2))}");
        }
        else
        {
            int extra = formatted.Count - 4;
            lines.Add(string.Create(
                CultureInfo.InvariantCulture,
                $"             {formatted[2]} | {formatted[3]} | (+{extra} more)"));
        }
    }

    private static void AppendContainerLines(
        List<string> lines,
        Dictionary<ContainerFamily, (int Spawned, int Items, int RndKeys, int FrcKeys)> familyTotals,
        (int Spawned, int Items, int Keys) otherStatic,
        int totalContainersSpawned,
        int totalRndContainerKeys,
        int totalFrcContainerKeys,
        int nestedContainerKeys,
        RaidReceiptContext ctx,
        ResolvedSettings settings)
    {
        int totalDirectKeys = totalRndContainerKeys + totalFrcContainerKeys;
        string nestedNote = nestedContainerKeys > 0
            ? string.Create(CultureInfo.InvariantCulture, $", {nestedContainerKeys} nested")
            : string.Empty;
        lines.Add(string.Create(
            CultureInfo.InvariantCulture,
            $"  Containers ({totalContainersSpawned} spawned / {ctx.TotalStaticContainerDefs} defs; {ctx.CalibratedPoolCount} pools calibrated; {totalDirectKeys} keys: {totalRndContainerKeys} rnd, {totalFrcContainerKeys} frc{nestedNote}):"));

        string FormatFam(ContainerFamily fam)
        {
            var (sp, it, rk, fk) = familyTotals[fam];
            int totalK = rk + fk;
            double per100 = sp > 0 ? (100.0 * totalK / sp) : 0.0;
            double expPer100 = ResolveExpectedFamilyPer100(fam, ctx);
            return string.Create(
                CultureInfo.InvariantCulture,
                $"{ShortFamilyLabel(fam)}: {sp} sp, {it} it, {totalK} keys ({per100:F1}/100, exp ~{expPer100:F1})");
        }

        lines.Add($"    {FormatFam(ContainerFamily.Jacket)} | {FormatFam(ContainerFamily.FilingCabinetDrawer)} | {FormatFam(ContainerFamily.DuffleBag)}");

        string customSegment = settings.CustomContainerTargets.Count > 0 || familyTotals[ContainerFamily.Custom].Spawned > 0
            ? $" | {FormatFam(ContainerFamily.Custom)}"
            : string.Empty;
        string otherSegment = string.Create(
            CultureInfo.InvariantCulture,
            $"Other: {otherStatic.Spawned} sp, {otherStatic.Items} it, {otherStatic.Keys} keys");
        lines.Add($"    {FormatFam(ContainerFamily.Safe)} | {FormatFam(ContainerFamily.DeadScav)}{customSegment} | {otherSegment}");
    }

    private string BuildLooseLine(
        string locationId,
        string resolvedMapId,
        int loosePointsSpawned,
        int looseGuarKeys,
        int looseRolledKeys,
        Dictionary<MongoId, SpawnedKeyTally> spawnedKeysByTpl,
        LooseLootDiagnostic? telemetry)
    {
        int totalLooseKeys = looseGuarKeys + looseRolledKeys;
        int capHits = CountMapLimitHits(locationId, resolvedMapId, spawnedKeysByTpl);

        if (telemetry is not { BoostEnabled: true } t)
        {
            return string.Create(
                CultureInfo.InvariantCulture,
                $"  Loose    : {loosePointsSpawned} pts | boost=OFF | {totalLooseKeys} keys ({looseGuarKeys} guar/frc, {looseRolledKeys} rolled) | {capHits} cap hits");
        }

        string scaledSegment = (t.BoostedSpots, t.DampenedOrNeutralSpots) switch
        {
            (_, 0) => string.Create(
                CultureInfo.InvariantCulture,
                $"{t.BoostedSpots} boosted E:{t.ExpectedScaledBaseKeys:F2}->{t.ExpectedScaledPostKeys:F2}"),
            (0, > 0) => string.Create(
                CultureInfo.InvariantCulture,
                $"{t.DampenedOrNeutralSpots} damp/eq E:{t.ExpectedScaledBaseKeys:F2}->{t.ExpectedScaledPostKeys:F2}"),
            _ => string.Create(
                CultureInfo.InvariantCulture,
                $"{t.BoostedSpots} boosted/{t.DampenedOrNeutralSpots} damp E:{t.ExpectedScaledBaseKeys:F2}->{t.ExpectedScaledPostKeys:F2}")
        };

        string mixedSegment = t.MixedOmittedZeroProbSpots > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{t.MixedKeySpots} mixed ({t.MixedOmittedZeroProbSpots} omit)")
            : string.Create(CultureInfo.InvariantCulture, $"{t.MixedKeySpots} mixed");

        return string.Create(
            CultureInfo.InvariantCulture,
            $"  Loose    : {loosePointsSpawned} pts | {t.PureKeySpots} pure ({t.GuaranteedSpots} guar, {t.UntouchedAtOrAboveCapSpots} >=cap, {scaledSegment}, {t.PureOmittedZeroProbSpots} omit), {mixedSegment} | {totalLooseKeys} keys ({looseGuarKeys} guar/frc, {looseRolledKeys} rolled) | {capHits} cap hits");
    }

    private static double ResolveExpectedFamilyPer100(ContainerFamily family, RaidReceiptContext ctx)
    {
        double best = 0.0;
        foreach (ContainerCalibrationDiagnostic diag in ctx.CalibratedContainers.Values)
        {
            if (diag.Family == family && diag.ExpectedKeysPer100 > best)
            {
                best = diag.ExpectedKeysPer100;
            }
        }

        return best;
    }
}
