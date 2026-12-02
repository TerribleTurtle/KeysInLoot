using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Reflection;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.Profile;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Spt.Services;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Servers;
using SPTarkov.Server.Core.Services.Profile;
using SPTarkov.Server.Core.Utils;

namespace DynamicKeyLoot.Core;

public readonly record struct PlayerRaidState(
    int Level,
    FrozenSet<MongoId> StartedQuestIds,
    FrozenSet<MongoId> EligibleOwnedKeyIds);

/// <summary>
/// Immutable, catalog-independent snapshot of the human player(s) participating in the current raid.
/// </summary>
public readonly record struct RaidSnapshot(
    string MapId,
    int? PartyLevel,
    ImmutableArray<PlayerRaidState> ActivePlayers)
{
    public static RaidSnapshot Empty(string mapId) =>
        new(mapId, null, ImmutableArray<PlayerRaidState>.Empty);
}

public interface IRaidSnapshotProvider
{
    RaidSnapshot Capture(string mapId);
}

/// <summary>
/// Pass-through singleton static router (<c>TypePriority = 0</c>) observing
/// <c>/client/match/local/start</c>, <c>/fika/raid/create</c>, <c>/client/game/start</c>, and <c>/client/game/logout</c>
/// so <see cref="RaidSnapshotProvider"/> can distinguish solo non-Headless raids from FIKA co-op squads.
/// </summary>
[Injectable(InjectionType.Singleton, TypePriority = BalanceConstants.SessionRouterTypePriority)]
public sealed class SessionRouteTracker : StaticRouter
{
    private readonly TrackerState _state;

    public SessionRouteTracker(JsonUtil jsonUtil, ISptLogger<SessionRouteTracker> logger)
        : this(jsonUtil, logger, new TrackerState())
    {
    }

    private SessionRouteTracker(
        JsonUtil jsonUtil,
        ISptLogger<SessionRouteTracker> logger,
        TrackerState state)
        : base(jsonUtil, BuildRoutes(state, logger))
    {
        _state = state;
    }

    public (string? Route, MongoId? SessionId, DateTimeOffset? TimestampUtc) GetLastRaidTrigger() =>
        _state.GetLastRaidTrigger();

    public DateTimeOffset? GetLastLogoutUtc(MongoId sessionId) =>
        _state.GetLastLogoutUtc(sessionId);

    internal DateTimeOffset? GetLastLogoutUtc(MongoId sessionId, DateTimeOffset nowUtc) =>
        _state.GetLastLogoutUtc(sessionId, nowUtc);

    internal int TrackedLogoutCountForTest => _state.TrackedLogoutCount;

    internal void RecordRouteObservation(string url, MongoId sessionId, DateTimeOffset? timestampUtc = null) =>
        _state.Record(url, sessionId, timestampUtc);

    internal void SetClockForTest(Func<DateTimeOffset> utcNow) =>
        _state.SetClock(utcNow);

    internal void ResetForTest() =>
        _state.Reset();

    private static IReadOnlyList<RouteAction> BuildRoutes(
        TrackerState state,
        ISptLogger<SessionRouteTracker> logger) =>
    [
        CreateObserverRoute(BalanceConstants.LocalRaidStartRoute, state, logger),
        CreateObserverRoute(BalanceConstants.FikaRaidCreateRoute, state, logger),
        CreateObserverRoute(BalanceConstants.ClientGameStartRoute, state, logger),
        CreateObserverRoute(BalanceConstants.ClientLogoutRoute, state, logger),
    ];

    private static RouteAction<EmptyRequestData> CreateObserverRoute(
        string routeUrl,
        TrackerState state,
        ISptLogger<SessionRouteTracker> logger) =>
        new(
            routeUrl,
            (url, _, sessionId, output, _) =>
            {
                try
                {
                    state.Record(routeUrl, sessionId);
                }
                catch (Exception ex)
                {
                    logger.Warning($"[DynamicKeyLoot] Failed observing route '{url}': {ex.Message}");
                }

                return ValueTask.FromResult(output ?? string.Empty);
            });

    private sealed class TrackerState
    {
        private static readonly TimeSpan LogoutMarkerTtl = TimeSpan.FromMinutes(BalanceConstants.FikaActiveProfileWindowMinutes);

        private readonly Lock _sync = new();
        private readonly ConcurrentDictionary<MongoId, DateTimeOffset> _lastLogoutUtcBySession = new();
        private readonly ConcurrentDictionary<MongoId, DateTimeOffset> _pendingFikaCreateUtcBySession = new();
        private Func<DateTimeOffset> _utcNow = static () => DateTimeOffset.UtcNow;

        private string? _lastRaidRoute;
        private MongoId? _lastRaidSessionId;
        private DateTimeOffset? _lastRaidRouteUtc;

        public int TrackedLogoutCount => _lastLogoutUtcBySession.Count;

        public (string? Route, MongoId? SessionId, DateTimeOffset? TimestampUtc) GetLastRaidTrigger()
        {
            lock (_sync)
            {
                return (_lastRaidRoute, _lastRaidSessionId, _lastRaidRouteUtc);
            }
        }

        public DateTimeOffset? GetLastLogoutUtc(MongoId sessionId, DateTimeOffset? nowUtc = null)
        {
            if (!_lastLogoutUtcBySession.TryGetValue(sessionId, out var ts))
            {
                return null;
            }

            DateTimeOffset current = nowUtc ?? Volatile.Read(ref _utcNow)();
            if ((current - ts) > LogoutMarkerTtl)
            {
                _lastLogoutUtcBySession.TryRemove(new KeyValuePair<MongoId, DateTimeOffset>(sessionId, ts));
                return null;
            }

            return ts;
        }

        public void Record(string url, MongoId sessionId, DateTimeOffset? timestampUtc = null)
        {
            DateTimeOffset now = timestampUtc ?? Volatile.Read(ref _utcNow)();
            EvictExpiredMarkers(now);

            if (string.Equals(url, BalanceConstants.ClientLogoutRoute, StringComparison.OrdinalIgnoreCase))
            {
                _pendingFikaCreateUtcBySession.TryRemove(sessionId, out _);
                // Truncate to whole Unix seconds to match SPT ProfileActivityService.LastActive precision.
                _lastLogoutUtcBySession[sessionId] = DateTimeOffset.FromUnixTimeSeconds(now.ToUnixTimeSeconds());
                return;
            }

            if (string.Equals(url, BalanceConstants.ClientGameStartRoute, StringComparison.OrdinalIgnoreCase))
            {
                _pendingFikaCreateUtcBySession.TryRemove(sessionId, out _);
                // Clear any prior logout marker when the player logs back into the game.
                _lastLogoutUtcBySession.TryRemove(sessionId, out _);
                return;
            }

            if (string.Equals(url, BalanceConstants.FikaRaidCreateRoute, StringComparison.OrdinalIgnoreCase))
            {
                _lastLogoutUtcBySession.TryRemove(sessionId, out _);
                lock (_sync)
                {
                    _pendingFikaCreateUtcBySession[sessionId] = now;
                    _lastRaidRoute = BalanceConstants.FikaRaidCreateRoute;
                    _lastRaidSessionId = sessionId;
                    _lastRaidRouteUtc = now;
                }

                return;
            }

            if (string.Equals(url, BalanceConstants.LocalRaidStartRoute, StringComparison.OrdinalIgnoreCase))
            {
                // If this session explicitly initiates a raid, clear any prior logout marker for this session.
                _lastLogoutUtcBySession.TryRemove(sessionId, out _);
                lock (_sync)
                {
                    // Player-hosted FIKA sends /fika/raid/create followed by /client/match/local/start under the same host sessionId.
                    // Consume the pending /fika/raid/create once so this raid aggregates co-op players while later Solo raids isolate normally.
                    bool isPairedPlayerHostLaunch = _pendingFikaCreateUtcBySession.TryRemove(sessionId, out DateTimeOffset fikaCreateUtc)
                                                    && now >= fikaCreateUtc
                                                    && (now - fikaCreateUtc) <= LogoutMarkerTtl;
                    _lastRaidRoute = isPairedPlayerHostLaunch
                        ? BalanceConstants.FikaRaidCreateRoute
                        : BalanceConstants.LocalRaidStartRoute;
                    _lastRaidSessionId = sessionId;
                    _lastRaidRouteUtc = now;
                }
            }
        }

        public void SetClock(Func<DateTimeOffset> utcNow) => Volatile.Write(ref _utcNow, utcNow);

        public void Reset()
        {
            lock (_sync)
            {
                _lastRaidRoute = null;
                _lastRaidSessionId = null;
                _lastRaidRouteUtc = null;
                _pendingFikaCreateUtcBySession.Clear();
            }

            _lastLogoutUtcBySession.Clear();
        }

        private void EvictExpiredMarkers(DateTimeOffset nowUtc)
        {
            foreach (KeyValuePair<MongoId, DateTimeOffset> entry in _lastLogoutUtcBySession)
            {
                if ((nowUtc - entry.Value) > LogoutMarkerTtl)
                {
                    _lastLogoutUtcBySession.TryRemove(entry);
                }
            }

            foreach (KeyValuePair<MongoId, DateTimeOffset> entry in _pendingFikaCreateUtcBySession)
            {
                if ((nowUtc - entry.Value) > LogoutMarkerTtl)
                {
                    _pendingFikaCreateUtcBySession.TryRemove(entry);
                }
            }
        }
    }
}

public sealed record CandidateProfileSnapshot(
    MongoId SessionId,
    string? Username,
    int? MemberCategory,
    bool IsInitializedHumanPmc,
    int Level,
    bool IsActiveWithinWindow,
    DateTimeOffset? LastActiveUtc,
    DateTimeOffset? LastLogoutUtc,
    IReadOnlyList<(MongoId TemplateId, int? NumberOfUsages)> InventoryItems,
    FrozenSet<MongoId> StartedQuestIds);

/// <summary>
/// Captures an immutable <see cref="RaidSnapshot"/> from <see cref="SaveServer"/>,
/// <see cref="ProfileActivityService"/>, <see cref="SessionRouteTracker"/>, and live
/// <see cref="TemplateTable"/> durability metadata without depending on <see cref="IKeyCatalog"/>.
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
        ISptLogger<RaidSnapshotProvider> logger)
    {
        _saveServer = saveServer;
        _profileActivityService = profileActivityService;
        _routeTracker = routeTracker;
        _templateTable = templateTable;
        _logger = logger;
    }

    internal void SetClockForTest(Func<DateTimeOffset> utcNow) => Volatile.Write(ref _utcNow, utcNow);

    internal void SetActivityMapReaderForTest(
        Func<ProfileActivityService, ConcurrentDictionary<MongoId, ProfileActivityData>?> reader) =>
        Volatile.Write(ref _activityMapReader, reader);

    public RaidSnapshot Capture(string mapId)
    {
        try
        {
            Dictionary<MongoId, SptProfile>? profiles = _saveServer.GetProfiles();
            if (profiles == null || profiles.Count == 0)
            {
                return RaidSnapshot.Empty(mapId);
            }

            DateTimeOffset nowUtc = Volatile.Read(ref _utcNow)();
            var (lastRoute, lastSessionId, lastRouteUtc) = _routeTracker.GetLastRaidTrigger();

            var (targetSessions, isSoloIsolation) =
                SelectTargetSessions(profiles, lastRoute, lastSessionId, lastRouteUtc, nowUtc);
            if (targetSessions.Count == 0)
            {
                return RaidSnapshot.Empty(mapId);
            }

            bool needsActivityTimestamps = !isSoloIsolation
                && (profiles.Count > 1 || targetSessions.Any(s => _routeTracker.GetLastLogoutUtc(s.SessionId, nowUtc).HasValue));
            ConcurrentDictionary<MongoId, ProfileActivityData>? activityMap = null;
            if (needsActivityTimestamps)
            {
                activityMap = Volatile.Read(ref _activityMapReader)(_profileActivityService);
                if (activityMap == null && Interlocked.Exchange(ref _loggedMissingActiveProfilesWarning, 1) == 0)
                {
                    _logger.Warning(
                        "[DynamicKeyLoot] Could not read per-player activity timestamps for FIKA co-op logout filtering; keeping all recently active players in the squad snapshot.");
                }
            }

            MongoId[] keyTemplateIds = GetOrBuildKeyTemplateIds(_templateTable.Items);
            Dictionary<MongoId, int?> keyMaxUsesByTpl = BuildKeyMaxUsesLookup(_templateTable.Items, keyTemplateIds);
            var candidates = new List<CandidateProfileSnapshot>(targetSessions.Count);

            foreach (var (sessionId, profile, isActiveWithinWindow) in targetSessions)
            {
                CandidateProfileSnapshot? candidate = TryBuildCandidateSnapshot(
                    sessionId,
                    profile,
                    isActiveWithinWindow,
                    activityMap,
                    nowUtc,
                    keyMaxUsesByTpl,
                    mapId);
                if (candidate != null)
                {
                    candidates.Add(candidate);
                }
            }

            return ResolveFromCandidates(
                mapId,
                lastRoute,
                lastSessionId,
                lastRouteUtc,
                nowUtc,
                candidates,
                keyMaxUsesByTpl);
        }
        catch (Exception ex)
        {
            _logger.Warning($"[DynamicKeyLoot] Failed capturing RaidSnapshot for '{mapId}': {ex.Message}. Falling back to empty snapshot.");
            return RaidSnapshot.Empty(mapId);
        }
    }

    private (List<(MongoId SessionId, SptProfile Profile, bool IsActiveWithinWindow)> Sessions, bool IsSoloIsolation) SelectTargetSessions(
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
            return (targetSessions, IsSoloIsolation: true);
        }

        List<string>? rawActiveIds = _profileActivityService.GetActiveProfileIdsWithinMinutes(BalanceConstants.FikaActiveProfileWindowMinutes);
        if (rawActiveIds == null || rawActiveIds.Count == 0)
        {
            return (targetSessions, IsSoloIsolation: false);
        }

        var seenIds = new HashSet<MongoId>(rawActiveIds.Count);
        foreach (string rawId in rawActiveIds)
        {
            if (TemplateTraversal.TryParseMongoId(rawId, out MongoId parsedId)
                && seenIds.Add(parsedId)
                && profiles.TryGetValue(parsedId, out SptProfile? activeProfile)
                && activeProfile != null
                && activeProfile.ProfileInfo?.InvalidOrUnloadableProfile != true)
            {
                targetSessions.Add((parsedId, activeProfile, IsActiveWithinWindow: true));
            }
        }

        return (targetSessions, IsSoloIsolation: false);
    }

    private CandidateProfileSnapshot? TryBuildCandidateSnapshot(
        MongoId sessionId,
        SptProfile profile,
        bool isActiveWithinWindow,
        ConcurrentDictionary<MongoId, ProfileActivityData>? activityMap,
        DateTimeOffset nowUtc,
        Dictionary<MongoId, int?> keyMaxUsesByTpl,
        string mapId)
    {
        PmcData? pmc = profile.CharacterData?.PmcData;
        SPTarkov.Server.Core.Models.Eft.Common.Tables.Info? pmcInfo = pmc?.Info;
        if (pmc == null || pmcInfo == null)
        {
            return null;
        }

        int? memberCat = pmcInfo.MemberCategory != null ? (int)pmcInfo.MemberCategory : null;
        string? username = profile.ProfileInfo?.Username;
        if (IsFikaHeadless(memberCat, username))
        {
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

            var invItems = new List<(MongoId TemplateId, int? NumberOfUsages)>();
            if (pmc.Inventory?.Items != null)
            {
                foreach (Item it in pmc.Inventory.Items)
                {
                    if (it != null && keyMaxUsesByTpl.ContainsKey(it.Template))
                    {
                        invItems.Add((it.Template, it.Upd?.Key?.NumberOfUsages));
                    }
                }
            }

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
                StartedQuestIds: startedQuests.ToFrozenSet());
        }
        catch (Exception ex)
        {
            _logger.Warning($"[DynamicKeyLoot] Failed reading profile '{sessionId}' during RaidSnapshot capture for '{mapId}' ({ex.Message}); skipping profile.");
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
            EligibleOwnedKeyIds: owned.ToFrozenSet());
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
