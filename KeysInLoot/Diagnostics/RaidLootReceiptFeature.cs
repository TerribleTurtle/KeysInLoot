using System.Collections.Frozen;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using KeysInLoot.Core;
using KeysInLoot.Features;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Generators.Loot;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.Quests;
using SPTarkov.Server.Core.Models.Spt.Config;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Services.Items;

namespace KeysInLoot.Diagnostics;

/// <summary>
/// Conditional pre-raid diagnostic receipt service (<c>debugLogs: true</c>).
/// Applies zero Harmony patches and zero <c>LazyLoad</c> observers when <c>!Enabled || !DebugLogs</c>,
/// and isolates all <c>HarmonyLib</c> references inside non-inlined helpers so <c>0Harmony.dll</c> is never
/// loaded by the JIT on standard servers.
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class RaidLootReceiptFeature(
    IConfigProvider configProvider,
    IKeyCatalog keyCatalog,
    TemplateTable templateTable,
    LocationTable locationTable,
    LocationConfig locationConfig,
    ItemFilterService itemFilterService,
    ISptLogger<RaidLootReceiptFeature> logger)
{
    internal const string HarmonyPatchId = "com.musicmaniac.keysinloot.receipt";
    private const int MaxDetailedSpawnedKeys = 12;
    private const int MaxReceiptLines = 25;

    private static readonly Lock PatchSync = new();
    private static readonly ConditionalWeakTable<LocationTable, RaidLootReceiptFeature> FeaturesByLocationTable = new();
    private static FieldInfo? s_generatorLocationTableField;
    private static RaidLootReceiptFeature? s_latestFeature;
    private static bool s_isPatched;

    private readonly ActiveQuestBoostFeature _questBoostEvaluator = new();
    private readonly HomeMapAffinityFeature _homeMapEvaluator = new();
    private readonly OwnedKeyDampeningFeature _ownedDampeningEvaluator = new(templateTable);
    private readonly WishlistKeyBoostFeature _wishlistBoostEvaluator = new(keyCatalog);
    private readonly QuestBadLuckFeature _badLuckEvaluator = new();

    public bool IsInitialized { get; private set; }

    internal bool IsActive =>
        IsInitialized && configProvider.Settings is { Enabled: true, DebugLogs: true };

    public void Initialize()
    {
        ResolvedSettings settings = configProvider.Settings;
        if (!settings.Enabled || !settings.DebugLogs || IsInitialized)
        {
            return;
        }

        RegisterStaticContainerObservers();

        bool patched;
        lock (PatchSync)
        {
            FeaturesByLocationTable.AddOrUpdate(locationTable, this);
            Volatile.Write(ref s_latestFeature, this);
            EnsureGeneratorFieldCached();
            patched = HarmonyReceiptBridge.EnsurePatched(logger);
            if (patched)
            {
                Volatile.Write(ref s_isPatched, true);
            }
        }

        IsInitialized = patched;
    }

    internal static void ResetGlobalPatchForTest()
    {
        lock (PatchSync)
        {
            Volatile.Write(ref s_latestFeature, null);
            if (Volatile.Read(ref s_isPatched))
            {
                HarmonyReceiptBridge.UnpatchAllForTest();
                Volatile.Write(ref s_isPatched, false);
            }
        }
    }

    private void RegisterStaticContainerObservers()
    {
        Dictionary<string, Location>? locations = locationTable?.GetDictionary();
        if (locations == null)
        {
            return;
        }

        foreach (var (mapKey, loc) in locations)
        {
            if (loc?.StaticContainers == null)
            {
                continue;
            }

            try
            {
                loc.StaticContainers.AddTransformer(sc =>
                {
                    try
                    {
                        if (sc != null && RaidReceiptContext.Current is { } ctx)
                        {
                            ctx.RecordStaticContainers(sc);
                        }
                    }
                    catch (Exception ex)
                    {
                        logger.Warning($"[KeysInLoot] Diagnostic StaticContainers observer error on '{mapKey}': {ex.Message}");
                    }

                    return sc;
                });
            }
            catch (Exception ex)
            {
                logger.Warning($"[KeysInLoot] Failed registering diagnostic StaticContainers observer on '{mapKey}': {ex.Message}");
            }
        }
    }

    private static void EnsureGeneratorFieldCached()
    {
        s_generatorLocationTableField ??= typeof(LocationLootGenerator)
            .GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            .FirstOrDefault(static f => f.FieldType == typeof(LocationTable));
    }

    private static RaidLootReceiptFeature? TryResolveActiveFeature(LocationLootGenerator? instance)
    {
        if (instance != null && s_generatorLocationTableField?.GetValue(instance) is LocationTable table)
        {
            return FeaturesByLocationTable.TryGetValue(table, out RaidLootReceiptFeature? mapped) && mapped.IsActive
                ? mapped
                : null;
        }

        RaidLootReceiptFeature? fallback = Volatile.Read(ref s_latestFeature);
        return fallback is { IsActive: true } ? fallback : null;
    }

    private static void PatchPrefix(
        LocationLootGenerator __instance,
        string locationId,
        out (RaidLootReceiptFeature? Feature, bool Pushed) __state)
    {
        __state = default;
        try
        {
            if (string.IsNullOrWhiteSpace(locationId)
                || string.Equals(locationId, "hideout", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            RaidLootReceiptFeature? feature = TryResolveActiveFeature(__instance);
            if (feature == null)
            {
                return;
            }

            RaidReceiptContext.Push(locationId);
            __state = (feature, true);
        }
        catch (Exception ex)
        {
            Volatile.Read(ref s_latestFeature)?.LogDiagnosticWarning($"Receipt prefix failed for '{locationId}': {ex.Message}");
        }
    }

    private static void PatchPostfix(
        string locationId,
        List<SpawnpointTemplate>? __result,
        (RaidLootReceiptFeature? Feature, bool Pushed) __state)
    {
        if (!__state.Pushed || __state.Feature is not { } feature || __result == null)
        {
            return;
        }

        try
        {
            RaidReceiptContext? ctx = RaidReceiptContext.Current;
            if (ctx != null)
            {
                feature.EmitReceipt(locationId, ctx, __result);
            }
        }
        catch (Exception ex)
        {
            feature.LogDiagnosticWarning($"Receipt postfix failed for '{locationId}': {ex.Message}");
        }
    }

    private static void PatchFinalizer((RaidLootReceiptFeature? Feature, bool Pushed) __state)
    {
        if (!__state.Pushed)
        {
            return;
        }

        try
        {
            RaidReceiptContext.Pop();
        }
        catch
        {
            // Never throw from a void Harmony finalizer.
        }
    }

    private void LogDiagnosticWarning(string detail) =>
        logger.Warning($"[KeysInLoot] {detail}");

    private void EmitReceipt(string locationId, RaidReceiptContext ctx, List<SpawnpointTemplate> spawned)
    {
        ResolvedSettings settings = configProvider.Settings;
        if (!settings.Enabled || !settings.DebugLogs)
        {
            return;
        }

        string resolvedMapId = ctx.ResolvedMapId
                               ?? ResolveMapIdWithoutLazyLoad(locationId);
        string? fallbackMapKey = ctx.FallbackMapKey ?? locationId;
        RaidSnapshot snapshot = ctx.ContainerSnapshot
                                ?? ctx.LooseSnapshot
                                ?? RaidSnapshot.Empty(resolvedMapId);

        string receipt = BuildReceiptMessage(locationId, resolvedMapId, fallbackMapKey, settings, snapshot, ctx, spawned);
        logger.Info(receipt);
    }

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
            if ((enMap.TryGetValue(localeNameKey, out string? localized)
                 || (!string.IsNullOrWhiteSpace(quest.Name) && enMap.TryGetValue(quest.Name, out localized)))
                && !string.IsNullOrWhiteSpace(localized))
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

    private string ResolveMapIdWithoutLazyLoad(string locationId)
    {
        Dictionary<string, Location>? dict = locationTable?.GetDictionary();
        if (dict != null)
        {
            if (dict.TryGetValue(locationId, out Location? loc) && !string.IsNullOrWhiteSpace(loc?.Base?.Id))
            {
                return loc.Base.Id;
            }

            foreach (var (key, candidate) in dict)
            {
                if (string.Equals(key, locationId, StringComparison.OrdinalIgnoreCase))
                {
                    return !string.IsNullOrWhiteSpace(candidate?.Base?.Id) ? candidate.Base.Id : key;
                }
            }
        }

        return locationId;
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

    internal sealed class SpawnedKeyTally(MongoId templateId, string name, KeyDescriptor? descriptor)
    {
        public MongoId TemplateId { get; } = templateId;
        public string Name { get; } = name;
        public KeyDescriptor? Descriptor { get; } = descriptor;
        public int TotalCount { get; private set; }
        public int ContainerCount { get; private set; }
        public int LooseCount { get; private set; }
        public Dictionary<string, int> Sources { get; } = new(StringComparer.Ordinal);

        public void Add(string sourceLabel, bool isLoose)
        {
            TotalCount++;
            if (isLoose)
            {
                LooseCount++;
            }
            else
            {
                ContainerCount++;
            }

            Sources[sourceLabel] = Sources.GetValueOrDefault(sourceLabel) + 1;
        }
    }

    /// <summary>
    /// Isolated non-inlined Harmony bridge. None of its methods are JIT-compiled unless
    /// <c>enabled: true</c> and <c>debugLogs: true</c>.
    /// </summary>
    private static class HarmonyReceiptBridge
    {
        private static Harmony? s_harmony;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static bool EnsurePatched(ISptLogger<RaidLootReceiptFeature> logger)
        {
            if (s_harmony != null)
            {
                return true;
            }

            MethodInfo? target = typeof(LocationLootGenerator).GetMethod(
                nameof(LocationLootGenerator.GenerateLocationLoot),
                BindingFlags.Public | BindingFlags.Instance,
                binder: null,
                types: [typeof(string)],
                modifiers: null);
            if (target == null)
            {
                logger.Warning("[KeysInLoot] Could not locate LocationLootGenerator.GenerateLocationLoot(string); diagnostic receipt patch skipped.");
                return false;
            }

            const BindingFlags StaticPrivate = BindingFlags.NonPublic | BindingFlags.Static;
            MethodInfo prefixMethod = typeof(RaidLootReceiptFeature).GetMethod(nameof(PatchPrefix), StaticPrivate)!;
            MethodInfo postfixMethod = typeof(RaidLootReceiptFeature).GetMethod(nameof(PatchPostfix), StaticPrivate)!;
            MethodInfo finalizerMethod = typeof(RaidLootReceiptFeature).GetMethod(nameof(PatchFinalizer), StaticPrivate)!;

            var prefix = new HarmonyMethod(prefixMethod) { priority = Priority.First };
            var postfix = new HarmonyMethod(postfixMethod) { priority = Priority.Last };
            var finalizer = new HarmonyMethod(finalizerMethod);

            var harmony = new Harmony(HarmonyPatchId);
            harmony.Patch(target, prefix: prefix, postfix: postfix, finalizer: finalizer);
            s_harmony = harmony;
            return true;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void UnpatchAllForTest()
        {
            if (s_harmony is { } active)
            {
                s_harmony = null;
                active.UnpatchSelf();
            }
        }
    }
}

/// <summary>
/// Late diagnostic startup plugin (<c>TypePriority = int.MaxValue</c>) that returns immediately with zero
/// side effects unless both <c>enabled: true</c> and <c>debugLogs: true</c>.
/// </summary>
[Injectable(TypePriority = int.MaxValue)]
public sealed class KeysInLootDiagnosticPlugin(
    IConfigProvider configProvider,
    RaidLootReceiptFeature receiptFeature,
    ISptLogger<KeysInLootDiagnosticPlugin> logger) : IOnLoad
{
    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            ResolvedSettings settings = configProvider.Settings;
            if (!settings.Enabled || !settings.DebugLogs)
            {
                return Task.CompletedTask;
            }

            receiptFeature.Initialize();
        }
        catch (Exception ex)
        {
            logger.Error($"[KeysInLoot] Unhandled error initializing diagnostic receipt plugin: {ex}");
        }

        return Task.CompletedTask;
    }
}
