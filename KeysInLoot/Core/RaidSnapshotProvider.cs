using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Reflection;
using KeysInLoot.Diagnostics;
using KeysInLoot.Features;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.Profile;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Spt.Services;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Servers;
using SPTarkov.Server.Core.Services.Profile;

namespace KeysInLoot.Core;

/// <summary>
/// Captures an immutable <see cref="RaidSnapshot"/> from <see cref="SaveServer"/>,
/// <see cref="ProfileActivityService"/>, <see cref="SessionRouteTracker"/>, live
/// <see cref="TemplateTable"/> durability metadata, and <see cref="IKeyCatalog"/> wishlist filtering.
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class RaidSnapshotProvider : IRaidSnapshotProvider
{
    private static readonly FieldInfo? ActiveProfilesField = typeof(ProfileActivityService)
        .GetField("_activeProfiles", BindingFlags.NonPublic | BindingFlags.Instance);

    private readonly SaveServer _saveServer;
    private readonly ProfileActivityService _profileActivityService;
    private readonly SessionRouteTracker _routeTracker;
    private readonly TemplateTable _templateTable;
    private readonly IKeyCatalog? _keyCatalog;
    private readonly IConfigProvider? _configProvider;
    private readonly IBadLuckStateStore? _badLuckStateStore;
    private readonly ISptLogger<RaidSnapshotProvider> _logger;
    private readonly Lock _keyCacheLock = new();
    private CachedKeyTemplates? _cachedKeyTemplates;
    private Func<DateTimeOffset> _utcNow = static () => DateTimeOffset.UtcNow;
    private Func<ProfileActivityService, ConcurrentDictionary<MongoId, ProfileActivityData>?> _activityMapReader = TryReadActivityDictionary;
    private int _loggedMissingActiveProfilesWarning;

    private sealed record CachedKeyTemplates(
        Dictionary<MongoId, TemplateItem> Source,
        int SourceCount,
        MongoId[] KeyTemplateIds);

    public RaidSnapshotProvider(
        SaveServer saveServer,
        ProfileActivityService profileActivityService,
        SessionRouteTracker routeTracker,
        TemplateTable templateTable,
        IKeyCatalog keyCatalog,
        IConfigProvider configProvider,
        IBadLuckStateStore badLuckStateStore,
        ISptLogger<RaidSnapshotProvider> logger)
    {
        _saveServer = saveServer;
        _profileActivityService = profileActivityService;
        _routeTracker = routeTracker;
        _templateTable = templateTable;
        _keyCatalog = keyCatalog;
        _configProvider = configProvider;
        _badLuckStateStore = badLuckStateStore;
        _logger = logger;
    }

    internal RaidSnapshotProvider(
        SaveServer saveServer,
        ProfileActivityService profileActivityService,
        SessionRouteTracker routeTracker,
        TemplateTable templateTable,
        IKeyCatalog keyCatalog,
        ISptLogger<RaidSnapshotProvider> logger)
        : this(
            saveServer,
            profileActivityService,
            routeTracker,
            templateTable,
            keyCatalog,
            configProvider: null!,
            badLuckStateStore: null!,
            logger)
    {
    }

    internal RaidSnapshotProvider(
        SaveServer saveServer,
        ProfileActivityService profileActivityService,
        SessionRouteTracker routeTracker,
        TemplateTable templateTable,
        ISptLogger<RaidSnapshotProvider> logger)
        : this(
            saveServer,
            profileActivityService,
            routeTracker,
            templateTable,
            keyCatalog: null!,
            configProvider: null!,
            badLuckStateStore: null!,
            logger)
    {
    }

    internal void SetClockForTest(Func<DateTimeOffset> utcNow) => Volatile.Write(ref _utcNow, utcNow);

    internal void SetActivityMapReaderForTest(
        Func<ProfileActivityService, ConcurrentDictionary<MongoId, ProfileActivityData>?> reader) =>
        Volatile.Write(ref _activityMapReader, reader);

    public RaidSnapshot Capture(string mapId)
    {
        try
        {
            RaidReceiptContext? receiptCtx = RaidReceiptContext.Current;
            Dictionary<MongoId, SptProfile>? profiles = _saveServer.GetProfiles();
            if (profiles == null || profiles.Count == 0)
            {
                return RaidSnapshot.Empty(mapId);
            }

            DateTimeOffset nowUtc = Volatile.Read(ref _utcNow)();
            var (lastRoute, lastSessionId, lastRouteUtc, lastTriggerKind) = _routeTracker.GetLastRaidTriggerDetailed();
            if (lastSessionId.HasValue
                && IsFreshLocalRaidRoute(lastRoute, lastRouteUtc, nowUtc)
                && _routeTracker.TryPromoteDemotedFikaTransit(lastSessionId.Value, nowUtc, () => HasPendingSptLocationTransit(lastSessionId.Value)))
            {
                (lastRoute, lastSessionId, lastRouteUtc, lastTriggerKind) = _routeTracker.GetLastRaidTriggerDetailed();
            }

            var (targetSessions, isSoloIsolation, uninitExcludedDuringSelect) =
                SelectTargetSessions(profiles, lastRoute, lastSessionId, lastRouteUtc, nowUtc);
            if (targetSessions.Count == 0)
            {
                if (receiptCtx != null)
                {
                    TimeSpan? emptyAge = lastRouteUtc.HasValue && nowUtc >= lastRouteUtc.Value ? nowUtc - lastRouteUtc.Value : null;
                    receiptCtx.RecordSnapshotTrace(new SnapshotDiagnosticTrace(
                        IsSoloIsolation: false,
                        TriggerRoute: lastRoute,
                        TriggerSessionId: lastSessionId,
                        TriggerKind: lastTriggerKind,
                        TriggerAge: emptyAge,
                        Players: [],
                        HeadlessExcluded: 0,
                        LoggedOutExcluded: 0,
                        UninitializedExcluded: uninitExcludedDuringSelect,
                        ActivityReflectionFailedOpen: false));
                }

                return RaidSnapshot.Empty(mapId);
            }

            bool needsActivityTimestamps = !isSoloIsolation
                && (profiles.Count > 1 || targetSessions.Any(s => _routeTracker.GetLastLogoutUtc(s.SessionId, nowUtc).HasValue));
            ConcurrentDictionary<MongoId, ProfileActivityData>? activityMap = null;
            bool activityFailedOpen = false;
            if (needsActivityTimestamps)
            {
                activityMap = Volatile.Read(ref _activityMapReader)(_profileActivityService);
                if (activityMap == null)
                {
                    activityFailedOpen = true;
                    if (Interlocked.Exchange(ref _loggedMissingActiveProfilesWarning, 1) == 0)
                    {
                        _logger.Warning(
                            "[KeysInLoot] Could not read per-player activity timestamps for FIKA co-op logout filtering; keeping all recently active players in the squad snapshot.");
                    }
                }
            }

            MongoId[] keyTemplateIds = GetOrBuildKeyTemplateIds(_templateTable.Items);
            Dictionary<MongoId, int?> keyMaxUsesByTpl = BuildKeyMaxUsesLookup(_templateTable.Items, keyTemplateIds);
            FrozenDictionary<MongoId, KeyDescriptor> catalogById = _keyCatalog?.ById ?? FrozenDictionary<MongoId, KeyDescriptor>.Empty;
            var candidates = new List<CandidateProfileSnapshot>(targetSessions.Count);
            int headlessExcluded = 0;
            int loggedOutExcluded = 0;
            int uninitExcluded = uninitExcludedDuringSelect;

            foreach (var (sessionId, profile, isActiveWithinWindow) in targetSessions)
            {
                CandidateProfileSnapshot? candidate = TryBuildCandidateSnapshot(
                    sessionId,
                    profile,
                    isActiveWithinWindow,
                    activityMap,
                    nowUtc,
                    keyMaxUsesByTpl,
                    catalogById,
                    mapId,
                    ref headlessExcluded,
                    ref loggedOutExcluded,
                    ref uninitExcluded);
                if (candidate != null)
                {
                    candidates.Add(candidate);
                }
            }

            RaidSnapshot resolved = ResolveFromCandidates(
                mapId,
                lastRoute,
                lastSessionId,
                lastRouteUtc,
                nowUtc,
                candidates,
                keyMaxUsesByTpl);

            if (receiptCtx != null)
            {
                RecordDiagnosticTrace(
                    receiptCtx,
                    resolved,
                    candidates,
                    keyMaxUsesByTpl,
                    isSoloIsolation,
                    lastRoute,
                    lastSessionId,
                    lastTriggerKind,
                    lastRouteUtc,
                    nowUtc,
                    headlessExcluded,
                    loggedOutExcluded,
                    uninitExcluded,
                    activityFailedOpen);
            }

            return resolved;
        }
        catch (Exception ex)
        {
            _logger.Warning($"[KeysInLoot] Failed capturing RaidSnapshot for '{mapId}': {ex.Message}. Falling back to empty snapshot.");
            return RaidSnapshot.Empty(mapId);
        }
    }

    private (List<(MongoId SessionId, SptProfile Profile, bool IsActiveWithinWindow)> Sessions, bool IsSoloIsolation, int UninitializedExcluded) SelectTargetSessions(
        Dictionary<MongoId, SptProfile> profiles,
        string? lastRoute,
        MongoId? lastSessionId,
        DateTimeOffset? lastRouteUtc,
        DateTimeOffset nowUtc)
    {
        var targetSessions = new List<(MongoId SessionId, SptProfile Profile, bool IsActiveWithinWindow)>();

        if (IsFreshLocalRaidRoute(lastRoute, lastRouteUtc, nowUtc)
            && lastSessionId.HasValue
            && profiles.TryGetValue(lastSessionId.Value, out SptProfile? soloProfile)
            && IsLoadableHumanServerProfile(soloProfile))
        {
            targetSessions.Add((lastSessionId.Value, soloProfile!, IsActiveWithinWindow: true));
            return (targetSessions, IsSoloIsolation: true, UninitializedExcluded: 0);
        }

        List<string>? rawActiveIds = _profileActivityService.GetActiveProfileIdsWithinMinutes(BalanceConstants.FikaActiveProfileWindowMinutes);
        if (rawActiveIds == null || rawActiveIds.Count == 0)
        {
            return (targetSessions, IsSoloIsolation: false, UninitializedExcluded: 0);
        }

        int uninitExcluded = 0;
        var seenIds = new HashSet<MongoId>(rawActiveIds.Count);
        foreach (string rawId in rawActiveIds)
        {
            if (TemplateTraversal.TryParseMongoId(rawId, out MongoId parsedId)
                && seenIds.Add(parsedId)
                && profiles.TryGetValue(parsedId, out SptProfile? activeProfile)
                && activeProfile != null)
            {
                if (activeProfile.ProfileInfo?.InvalidOrUnloadableProfile == true)
                {
                    uninitExcluded++;
                    continue;
                }

                targetSessions.Add((parsedId, activeProfile, IsActiveWithinWindow: true));
            }
        }

        return (targetSessions, IsSoloIsolation: false, UninitializedExcluded: uninitExcluded);
    }

    private CandidateProfileSnapshot? TryBuildCandidateSnapshot(
        MongoId sessionId,
        SptProfile profile,
        bool isActiveWithinWindow,
        ConcurrentDictionary<MongoId, ProfileActivityData>? activityMap,
        DateTimeOffset nowUtc,
        Dictionary<MongoId, int?> keyMaxUsesByTpl,
        FrozenDictionary<MongoId, KeyDescriptor> catalogById,
        string mapId,
        ref int headlessExcluded,
        ref int loggedOutExcluded,
        ref int uninitializedExcluded)
    {
        PmcData? pmc = profile.CharacterData?.PmcData;
        SPTarkov.Server.Core.Models.Eft.Common.Tables.Info? pmcInfo = pmc?.Info;
        if (pmc == null || pmcInfo == null)
        {
            uninitializedExcluded++;
            return null;
        }

        int? memberCat = pmcInfo.MemberCategory != null ? (int)pmcInfo.MemberCategory : null;
        string? username = profile.ProfileInfo?.Username;
        if (IsFikaHeadless(memberCat, username))
        {
            headlessExcluded++;
            return null;
        }

        DateTimeOffset? lastActiveUtc = null;
        if (activityMap != null && activityMap.TryGetValue(sessionId, out var actData) && actData.LastActive > 0)
        {
            lastActiveUtc = DateTimeOffset.FromUnixTimeSeconds(actData.LastActive);
        }

        // Fail open when _activeProfiles reflection returns null so guests are never permanently excluded.
        DateTimeOffset? logoutUtc = activityMap != null ? _routeTracker.GetLastLogoutUtc(sessionId, nowUtc) : null;
        if (IsLoggedOutAfterLastActivity(lastActiveUtc, logoutUtc))
        {
            loggedOutExcluded++;
            return null;
        }

        int level = Math.Max(BalanceConstants.MinPlayerLevel, pmcInfo.Level ?? BalanceConstants.MinPlayerLevel);

        try
        {
            var startedQuests = new HashSet<MongoId>();
            if (pmc.Quests != null)
            {
                foreach (QuestStatus q in pmc.Quests)
                {
                    if (q != null && q.Status == QuestStatusEnum.Started)
                    {
                        startedQuests.Add(q.QId);
                    }
                }
            }

            FrozenSet<(MongoId QuestId, MongoId KeyId)> completedHandovers =
                QuestKeyHelper.CollectCompletedHandoverQuestKeys(pmc.Quests, _templateTable.Quests);
            QuestKeyHelper.ActiveQuestKeyRequirements questReqs =
                QuestKeyHelper.CollectActiveKeyRequirements(pmc.Quests, _templateTable.Quests, completedHandovers);

            var invItems = new List<(MongoId TemplateId, int? NumberOfUsages)>();
            var usableCountsByKey = new Dictionary<MongoId, int>();
            var usableFirCountsByKey = new Dictionary<MongoId, int>();
            HashSet<MongoId>? eligibleOwnedFirKeys = null;
            if (pmc.Inventory?.Items != null)
            {
                foreach (Item it in pmc.Inventory.Items)
                {
                    if (it != null && keyMaxUsesByTpl.TryGetValue(it.Template, out int? maxUses))
                    {
                        int? used = it.Upd?.Key?.NumberOfUsages;
                        invItems.Add((it.Template, used));
                        if (IsEligibleOwnedKey(maxUses, used))
                        {
                            usableCountsByKey[it.Template] = usableCountsByKey.GetValueOrDefault(it.Template, 0) + 1;
                            if (it.Upd?.SpawnedInSession == true)
                            {
                                usableFirCountsByKey[it.Template] = usableFirCountsByKey.GetValueOrDefault(it.Template, 0) + 1;
                                eligibleOwnedFirKeys ??= [];
                                eligibleOwnedFirKeys.Add(it.Template);
                            }
                        }
                    }
                }
            }

            HashSet<MongoId>? wishlistedKeys = null;
            if (pmc.WishList is { Count: > 0 } && catalogById.Count > 0)
            {
                foreach (MongoId wishTpl in pmc.WishList.Keys)
                {
                    if (catalogById.ContainsKey(wishTpl))
                    {
                        wishlistedKeys ??= [];
                        wishlistedKeys.Add(wishTpl);
                    }
                }
            }

            FrozenDictionary<MongoId, int> badLuckDryRaids = FrozenDictionary<MongoId, int>.Empty;
            if (_configProvider?.Settings is { Enabled: true, EnableBadLuckProtection: true } blpSettings
                && _badLuckStateStore != null
                && _keyCatalog is { IsHydrated: true }
                && catalogById.Count > 0)
            {
                _badLuckStateStore.ReconcilePreRaid(
                    sessionId,
                    trackedKeyId => ShouldKeepPreRaidBadLuckStreak(
                        trackedKeyId,
                        catalogById,
                        blpSettings,
                        startedQuests,
                        completedHandovers,
                        questReqs,
                        usableCountsByKey,
                        usableFirCountsByKey));
                badLuckDryRaids = _badLuckStateStore.GetDryRaidsSnapshot(sessionId);
            }

            FrozenSet<MongoId> multiCopyKeys = questReqs.RequiredCountByKeyId.Count > 0
                ? questReqs.RequiredCountByKeyId.Keys.ToFrozenSet()
                : FrozenSet<MongoId>.Empty;

            return new CandidateProfileSnapshot(
                SessionId: sessionId,
                Username: username,
                MemberCategory: memberCat,
                IsInitializedHumanPmc: true,
                Level: level,
                IsActiveWithinWindow: isActiveWithinWindow,
                LastActiveUtc: lastActiveUtc,
                LastLogoutUtc: logoutUtc,
                InventoryItems: invItems,
                StartedQuestIds: startedQuests.ToFrozenSet(),
                Nickname: pmcInfo.Nickname,
                Side: pmcInfo.Side,
                WishlistedKeyIds: wishlistedKeys != null ? wishlistedKeys.ToFrozenSet() : FrozenSet<MongoId>.Empty,
                CompletedHandoverQuestKeys: completedHandovers,
                EligibleOwnedFirKeyIds: eligibleOwnedFirKeys != null ? eligibleOwnedFirKeys.ToFrozenSet() : FrozenSet<MongoId>.Empty,
                FirRequiredQuestKeyIds: questReqs.FirRequiredKeyIds,
                MultiCopyRequiredQuestKeyIds: multiCopyKeys,
                BadLuckDryRaidsByKey: badLuckDryRaids);
        }
        catch (Exception ex)
        {
            _logger.Warning($"[KeysInLoot] Failed reading profile '{sessionId}' during RaidSnapshot capture for '{mapId}' ({ex.Message}); skipping profile.");
            return null;
        }
    }

    public static RaidSnapshot ResolveFromCandidates(
        string mapId,
        string? lastRaidRoute,
        MongoId? lastRaidSessionId,
        DateTimeOffset? lastRaidRouteUtc,
        DateTimeOffset nowUtc,
        IReadOnlyList<CandidateProfileSnapshot> candidates,
        IReadOnlyDictionary<MongoId, int?> keyMaxUsesByTemplate)
    {
        if (candidates.Count == 0)
        {
            return RaidSnapshot.Empty(mapId);
        }

        var bySession = new Dictionary<MongoId, CandidateProfileSnapshot>(candidates.Count);
        foreach (var c in candidates)
        {
            bySession[c.SessionId] = c;
        }

        bool isSoloTrigger = IsFreshLocalRaidRoute(lastRaidRoute, lastRaidRouteUtc, nowUtc)
                             && lastRaidSessionId.HasValue
                             && bySession.TryGetValue(lastRaidSessionId.Value, out var triggerProf)
                             && !IsFikaHeadless(triggerProf.MemberCategory, triggerProf.Username);

        var activeStates = new List<PlayerRaidState>();
        if (isSoloTrigger && lastRaidSessionId.HasValue && bySession.TryGetValue(lastRaidSessionId.Value, out var soloProf))
        {
            if (IsEligibleHumanCandidate(soloProf))
            {
                activeStates.Add(BuildPlayerState(soloProf, keyMaxUsesByTemplate));
            }
        }
        else
        {
            foreach (var c in candidates)
            {
                if (c.IsActiveWithinWindow && IsEligibleHumanCandidate(c))
                {
                    activeStates.Add(BuildPlayerState(c, keyMaxUsesByTemplate));
                }
            }
        }

        if (activeStates.Count == 0)
        {
            return RaidSnapshot.Empty(mapId);
        }

        int partyLevel = (int)Math.Round(activeStates.Average(static p => p.Level), MidpointRounding.AwayFromZero);
        return new RaidSnapshot(mapId, partyLevel, [.. activeStates]);
    }

    public static bool IsEligibleHumanCandidate(CandidateProfileSnapshot candidate) =>
        candidate.IsInitializedHumanPmc
        && !IsFikaHeadless(candidate.MemberCategory, candidate.Username)
        && !IsLoggedOutAfterLastActivity(candidate.LastActiveUtc, candidate.LastLogoutUtc);

    private static bool IsFreshLocalRaidRoute(string? route, DateTimeOffset? routeUtc, DateTimeOffset nowUtc) =>
        routeUtc.HasValue
        && nowUtc >= routeUtc.Value
        && (nowUtc - routeUtc.Value) <= TimeSpan.FromSeconds(BalanceConstants.SoloRouteFreshnessWindowSeconds)
        && string.Equals(route, BalanceConstants.LocalRaidStartRoute, StringComparison.OrdinalIgnoreCase);

    private static bool IsLoadableHumanServerProfile(SptProfile? profile) =>
        profile != null
        && profile.ProfileInfo?.InvalidOrUnloadableProfile != true
        && !IsFikaHeadless(
            profile.CharacterData?.PmcData?.Info?.MemberCategory != null
                ? (int)profile.CharacterData.PmcData.Info.MemberCategory
                : null,
            profile.ProfileInfo?.Username);

    private static bool IsLoggedOutAfterLastActivity(DateTimeOffset? lastActiveUtc, DateTimeOffset? lastLogoutUtc) =>
        lastLogoutUtc.HasValue
        && (!lastActiveUtc.HasValue
            || lastLogoutUtc.Value.ToUnixTimeSeconds() >= lastActiveUtc.Value.ToUnixTimeSeconds());

    public static bool IsFikaHeadless(int? memberCategory, string? username)
    {
        if (memberCategory == BalanceConstants.FikaHeadlessMemberCategory)
        {
            return true;
        }

        return !string.IsNullOrEmpty(username)
               && username.StartsWith(BalanceConstants.FikaHeadlessUsernamePrefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Evaluates whether an owned inventory key copy has enough remaining durability to satisfy quests
    /// and count toward anti-duplicate ownership:
    /// <list type="bullet">
    ///   <item><description><c>maxUses &lt;= 0</c>: unlimited-use key/keycard — always usable.</description></item>
    ///   <item><description><c>maxUses == 1</c>: single-use key — usable iff <c>used &lt; 1</c> (unused <c>1/1</c> copy).</description></item>
    ///   <item><description><c>maxUses &gt;= 2</c>: multi-use key — usable iff <c>(maxUses - used) &gt; min(2, maxUses - 1)</c>.</description></item>
    /// </list>
    /// </summary>
    public static bool IsEligibleOwnedKey(int? templateMaximumNumberOfUsage, int? itemNumberOfUsages)
    {
        int maxUses = templateMaximumNumberOfUsage ?? BalanceConstants.DefaultFallbackMaxUses;
        int used = itemNumberOfUsages ?? 0;

        if (maxUses <= 0)
        {
            return true;
        }

        if (maxUses == BalanceConstants.SingleUseConsumableMaxUses)
        {
            return used < BalanceConstants.SingleUseConsumableMaxUses;
        }

        int remaining = maxUses - used;
        int spareThreshold = Math.Min(BalanceConstants.WornKeySpareUsesFloor, maxUses - 1);
        return remaining > spareThreshold;
    }

    internal static MongoId[] DiscoverKeyTemplateIds(IReadOnlyDictionary<MongoId, TemplateItem>? items)
    {
        if (items == null || items.Count == 0)
        {
            return [];
        }

        var ids = new List<MongoId>();
        foreach (var (id, tpl) in items)
        {
            if (tpl == null || TemplateTraversal.IsAbstractKeyNode(id, tpl))
            {
                continue;
            }

            if (TemplateTraversal.TryResolveKeyKind(id, items, out _))
            {
                ids.Add(id);
            }
        }

        return [.. ids];
    }

    internal static Dictionary<MongoId, int?> BuildKeyMaxUsesLookup(
        IReadOnlyDictionary<MongoId, TemplateItem>? items,
        ReadOnlySpan<MongoId> keyTemplateIds)
    {
        var result = new Dictionary<MongoId, int?>(keyTemplateIds.Length);
        if (items == null || keyTemplateIds.Length == 0)
        {
            return result;
        }

        foreach (MongoId id in keyTemplateIds)
        {
            if (items.TryGetValue(id, out TemplateItem? tpl) && tpl != null)
            {
                result[id] = tpl.Properties?.MaximumNumberOfUsage;
            }
        }

        return result;
    }

    private MongoId[] GetOrBuildKeyTemplateIds(Dictionary<MongoId, TemplateItem>? items)
    {
        if (items == null || items.Count == 0)
        {
            return [];
        }

        CachedKeyTemplates? cached = Volatile.Read(ref _cachedKeyTemplates);
        if (cached != null && ReferenceEquals(cached.Source, items) && cached.SourceCount == items.Count)
        {
            return cached.KeyTemplateIds;
        }

        lock (_keyCacheLock)
        {
            cached = _cachedKeyTemplates;
            if (cached != null && ReferenceEquals(cached.Source, items) && cached.SourceCount == items.Count)
            {
                return cached.KeyTemplateIds;
            }

            MongoId[] ids = DiscoverKeyTemplateIds(items);
            Volatile.Write(ref _cachedKeyTemplates, new CachedKeyTemplates(items, items.Count, ids));
            return ids;
        }
    }

    private static PlayerRaidState BuildPlayerState(
        CandidateProfileSnapshot candidate,
        IReadOnlyDictionary<MongoId, int?> keyMaxUsesByTemplate)
    {
        var owned = new HashSet<MongoId>();
        foreach (var (tpl, used) in candidate.InventoryItems)
        {
            if (keyMaxUsesByTemplate.TryGetValue(tpl, out int? maxUses)
                && IsEligibleOwnedKey(maxUses, used))
            {
                owned.Add(tpl);
            }
        }

        return new PlayerRaidState(
            Level: Math.Max(BalanceConstants.MinPlayerLevel, candidate.Level),
            StartedQuestIds: candidate.StartedQuestIds,
            EligibleOwnedKeyIds: owned.ToFrozenSet(),
            WishlistedKeyIds: candidate.WishlistedKeyIds ?? FrozenSet<MongoId>.Empty,
            CompletedHandoverQuestKeys: candidate.CompletedHandoverQuestKeys ?? FrozenSet<(MongoId QuestId, MongoId KeyId)>.Empty,
            EligibleOwnedFirKeyIds: candidate.EligibleOwnedFirKeyIds ?? FrozenSet<MongoId>.Empty,
            FirRequiredQuestKeyIds: candidate.FirRequiredQuestKeyIds ?? FrozenSet<MongoId>.Empty,
            MultiCopyRequiredQuestKeyIds: candidate.MultiCopyRequiredQuestKeyIds ?? FrozenSet<MongoId>.Empty,
            BadLuckDryRaidsByKey: candidate.BadLuckDryRaidsByKey ?? FrozenDictionary<MongoId, int>.Empty);
    }

    private static bool ShouldKeepPreRaidBadLuckStreak(
        MongoId keyId,
        FrozenDictionary<MongoId, KeyDescriptor> catalogById,
        ResolvedSettings settings,
        HashSet<MongoId> startedQuests,
        FrozenSet<(MongoId QuestId, MongoId KeyId)> completedHandovers,
        QuestKeyHelper.ActiveQuestKeyRequirements questReqs,
        Dictionary<MongoId, int> usableCountsByKey,
        Dictionary<MongoId, int> usableFirCountsByKey)
    {
        if (!catalogById.TryGetValue(keyId, out KeyDescriptor? key)
            || key.QuestIds.Count == 0
            || settings.IsKeyExcluded(keyId)
            || QuestBadLuckFeature.IsExcludedMarkedOrKeycard(key, settings.BadLuckIncludeMarkedAndKeycards))
        {
            return false;
        }

        if (!QuestKeyHelper.HasUnresolvedActiveQuestForKey(startedQuests, completedHandovers, key))
        {
            return false;
        }

        bool requiresFir = questReqs.FirRequiredKeyIds.Contains(keyId);
        int requiredCount = questReqs.RequiredCountByKeyId.GetValueOrDefault(keyId, 1);
        int ownedQualifying = requiresFir
            ? usableFirCountsByKey.GetValueOrDefault(keyId, 0)
            : usableCountsByKey.GetValueOrDefault(keyId, 0);

        return ownedQualifying < requiredCount;
    }

    private static void RecordDiagnosticTrace(
        RaidReceiptContext receiptCtx,
        RaidSnapshot resolved,
        List<CandidateProfileSnapshot> candidates,
        Dictionary<MongoId, int?> keyMaxUsesByTemplate,
        bool isSoloIsolation,
        string? lastRoute,
        MongoId? lastSessionId,
        RaidTriggerKind lastTriggerKind,
        DateTimeOffset? lastRouteUtc,
        DateTimeOffset nowUtc,
        int headlessExcluded,
        int loggedOutExcluded,
        int uninitializedExcluded,
        bool activityFailedOpen)
    {
        var playerEntries = new List<PlayerDiagnosticEntry>(resolved.ActivePlayers.Length);
        foreach (CandidateProfileSnapshot c in candidates)
        {
            if (!c.IsActiveWithinWindow || !IsEligibleHumanCandidate(c))
            {
                continue;
            }

            var eligibleOwned = new HashSet<MongoId>();
            var allSeenKeyTpls = new HashSet<MongoId>();
            foreach (var (tpl, used) in c.InventoryItems)
            {
                allSeenKeyTpls.Add(tpl);
                if (keyMaxUsesByTemplate.TryGetValue(tpl, out int? maxUses) && IsEligibleOwnedKey(maxUses, used))
                {
                    eligibleOwned.Add(tpl);
                }
            }

            int wornSpared = 0;
            foreach (MongoId seenTpl in allSeenKeyTpls)
            {
                if (!eligibleOwned.Contains(seenTpl))
                {
                    wornSpared++;
                }
            }

            // Strictly sanitize non-PII in-game PMC Nickname (never fall back to ProfileInfo.Username).
            string safeNickname = SanitizeNickname(c.Nickname);
            string safeSide = string.IsNullOrWhiteSpace(c.Side) ? "PMC" : c.Side.Trim().ToUpperInvariant();
            string rawSession = c.SessionId.ToString();
            string suffix = rawSession.Length >= 4 ? rawSession[^4..] : rawSession;

            playerEntries.Add(new PlayerDiagnosticEntry(
                Nickname: safeNickname,
                Side: safeSide,
                SessionSuffix: suffix,
                Level: Math.Max(BalanceConstants.MinPlayerLevel, c.Level),
                StartedQuestCount: c.StartedQuestIds.Count,
                EligibleOwnedKeyCount: eligibleOwned.Count,
                WornSparedKeyCount: wornSpared));
        }

        TimeSpan? age = lastRouteUtc.HasValue && nowUtc >= lastRouteUtc.Value ? nowUtc - lastRouteUtc.Value : null;
        receiptCtx.RecordSnapshotTrace(new SnapshotDiagnosticTrace(
            IsSoloIsolation: isSoloIsolation && resolved.ActivePlayers.Length == 1,
            TriggerRoute: lastRoute,
            TriggerSessionId: lastSessionId,
            TriggerKind: lastTriggerKind,
            TriggerAge: age,
            Players: playerEntries,
            HeadlessExcluded: headlessExcluded,
            LoggedOutExcluded: loggedOutExcluded,
            UninitializedExcluded: uninitializedExcluded,
            ActivityReflectionFailedOpen: activityFailedOpen));
    }

    private static string SanitizeNickname(string? nickname)
    {
        if (string.IsNullOrWhiteSpace(nickname))
        {
            return "PMC";
        }

        return nickname
            .Replace('\r', ' ')
            .Replace('\n', ' ')
            .Trim();
    }

    private bool HasPendingSptLocationTransit(MongoId sessionId)
    {
        try
        {
            return _profileActivityService.GetProfileActivityRaidData(sessionId)?.LocationTransit != null;
        }
        catch
        {
            return false;
        }
    }

    private static ConcurrentDictionary<MongoId, ProfileActivityData>? TryReadActivityDictionary(
        ProfileActivityService service)
    {
        try
        {
            return ActiveProfilesField?.GetValue(service) as ConcurrentDictionary<MongoId, ProfileActivityData>;
        }
        catch
        {
            return null;
        }
    }
}
