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
/// Pass-through singleton static router (<c>TypePriority = 0</c>) observing only
/// <c>/client/match/local/start</c>, <c>/fika/raid/create</c>, and <c>/client/game/logout</c>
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

    public void RecordRouteObservation(string url, MongoId sessionId, DateTimeOffset? timestampUtc = null) =>
        _state.Record(url, sessionId, timestampUtc);

    public void SetClockForTest(Func<DateTimeOffset> utcNow) =>
        _state.SetClock(utcNow);

    public void ResetForTest() =>
        _state.Reset();

    private static IReadOnlyList<RouteAction> BuildRoutes(
        TrackerState state,
        ISptLogger<SessionRouteTracker> logger) =>
    [
        CreateObserverRoute(BalanceConstants.LocalRaidStartRoute, state, logger),
        CreateObserverRoute(BalanceConstants.FikaRaidCreateRoute, state, logger),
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
        private readonly Lock _sync = new();
        private readonly ConcurrentDictionary<MongoId, DateTimeOffset> _lastLogoutUtcBySession = new();
        private Func<DateTimeOffset> _utcNow = static () => DateTimeOffset.UtcNow;

        private string? _lastRaidRoute;
        private MongoId? _lastRaidSessionId;
        private DateTimeOffset? _lastRaidRouteUtc;

        public (string? Route, MongoId? SessionId, DateTimeOffset? TimestampUtc) GetLastRaidTrigger()
        {
            lock (_sync)
            {
                return (_lastRaidRoute, _lastRaidSessionId, _lastRaidRouteUtc);
            }
        }

        public DateTimeOffset? GetLastLogoutUtc(MongoId sessionId) =>
            _lastLogoutUtcBySession.TryGetValue(sessionId, out var ts) ? ts : null;

        public void Record(string url, MongoId sessionId, DateTimeOffset? timestampUtc = null)
        {
            DateTimeOffset now = timestampUtc ?? _utcNow();
            if (string.Equals(url, BalanceConstants.ClientLogoutRoute, StringComparison.OrdinalIgnoreCase))
            {
                _lastLogoutUtcBySession[sessionId] = now;
                return;
            }

            if (string.Equals(url, BalanceConstants.LocalRaidStartRoute, StringComparison.OrdinalIgnoreCase)
                || string.Equals(url, BalanceConstants.FikaRaidCreateRoute, StringComparison.OrdinalIgnoreCase))
            {
                // If this session explicitly initiates a raid, clear any prior logout marker for this session.
                _lastLogoutUtcBySession.TryRemove(sessionId, out _);
                lock (_sync)
                {
                    _lastRaidRoute = url;
                    _lastRaidSessionId = sessionId;
                    _lastRaidRouteUtc = now;
                }
            }
        }

        public void SetClock(Func<DateTimeOffset> utcNow) => _utcNow = utcNow;

        public void Reset()
        {
            lock (_sync)
            {
                _lastRaidRoute = null;
                _lastRaidSessionId = null;
                _lastRaidRouteUtc = null;
            }

            _lastLogoutUtcBySession.Clear();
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
    private Func<DateTimeOffset> _utcNow = static () => DateTimeOffset.UtcNow;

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

    public void SetClockForTest(Func<DateTimeOffset> utcNow) => _utcNow = utcNow;

    public RaidSnapshot Capture(string mapId)
    {
        try
        {
            Dictionary<MongoId, SptProfile>? profiles = _saveServer.GetProfiles();
            if (profiles == null || profiles.Count == 0)
            {
                return RaidSnapshot.Empty(mapId);
            }

            DateTimeOffset nowUtc = _utcNow();
            var activeIds = new HashSet<MongoId>();
            foreach (string rawId in _profileActivityService.GetActiveProfileIdsWithinMinutes(BalanceConstants.FikaActiveProfileWindowMinutes))
            {
                if (!string.IsNullOrWhiteSpace(rawId) && rawId.Length == BalanceConstants.MongoIdHexLength)
                {
                    try
                    {
                        activeIds.Add(new MongoId(rawId));
                    }
                    catch
                    {
                        // Ignore malformed session ID
                    }
                }
            }

            var activityMap = TryReadActivityDictionary(_profileActivityService);
            var keyMaxUsesByTpl = BuildKeyMaxUsesLookup(_templateTable.Items);
            var candidates = new List<CandidateProfileSnapshot>(profiles.Count);

            foreach (var (sessionId, profile) in profiles)
            {
                if (profile?.ProfileInfo?.InvalidOrUnloadableProfile == true)
                {
                    continue;
                }

                PmcData? pmc = profile?.CharacterData?.PmcData;
                SPTarkov.Server.Core.Models.Eft.Common.Tables.Info? pmcInfo = pmc?.Info;
                bool hasPmc = pmc != null && pmcInfo != null;
                int level = Math.Max(BalanceConstants.MinPlayerLevel, pmcInfo?.Level ?? BalanceConstants.MinPlayerLevel);
                int? memberCat = pmcInfo?.MemberCategory != null ? (int)pmcInfo.MemberCategory : null;
                string? username = profile?.ProfileInfo?.Username;

                DateTimeOffset? lastActiveUtc = null;
                if (activityMap != null && activityMap.TryGetValue(sessionId, out var actData) && actData.LastActive > 0)
                {
                    lastActiveUtc = DateTimeOffset.FromUnixTimeSeconds(actData.LastActive);
                }

                DateTimeOffset? logoutUtc = _routeTracker.GetLastLogoutUtc(sessionId);

                var startedQuests = new HashSet<MongoId>();
                if (pmc?.Quests != null)
                {
                    foreach (QuestStatus q in pmc.Quests)
                    {
                        if (q.Status == QuestStatusEnum.Started)
                        {
                            startedQuests.Add(q.QId);
                        }
                    }
                }

                var invItems = new List<(MongoId TemplateId, int? NumberOfUsages)>();
                if (pmc?.Inventory?.Items != null)
                {
                    foreach (Item it in pmc.Inventory.Items)
                    {
                        if (keyMaxUsesByTpl.ContainsKey(it.Template))
                        {
                            invItems.Add((it.Template, it.Upd?.Key?.NumberOfUsages));
                        }
                    }
                }

                candidates.Add(new CandidateProfileSnapshot(
                    SessionId: sessionId,
                    Username: username,
                    MemberCategory: memberCat,
                    IsInitializedHumanPmc: hasPmc,
                    Level: level,
                    IsActiveWithinWindow: activeIds.Contains(sessionId),
                    LastActiveUtc: lastActiveUtc,
                    LastLogoutUtc: logoutUtc,
                    InventoryItems: invItems,
                    StartedQuestIds: startedQuests.ToFrozenSet()));
            }

            var (lastRoute, lastSessionId, lastRouteUtc) = _routeTracker.GetLastRaidTrigger();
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

        bool routeFresh = lastRaidRouteUtc.HasValue
                          && (nowUtc - lastRaidRouteUtc.Value) <= TimeSpan.FromSeconds(BalanceConstants.SoloRouteFreshnessWindowSeconds);

        bool isSoloTrigger = routeFresh
                             && string.Equals(lastRaidRoute, BalanceConstants.LocalRaidStartRoute, StringComparison.OrdinalIgnoreCase)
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

    public static bool IsEligibleHumanCandidate(CandidateProfileSnapshot candidate)
    {
        if (!candidate.IsInitializedHumanPmc)
        {
            return false;
        }

        if (IsFikaHeadless(candidate.MemberCategory, candidate.Username))
        {
            return false;
        }

        if (candidate.LastLogoutUtc.HasValue)
        {
            if (!candidate.LastActiveUtc.HasValue || candidate.LastLogoutUtc.Value >= candidate.LastActiveUtc.Value)
            {
                return false;
            }
        }

        return true;
    }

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
    /// and count toward anti-duplicate ownership (<c>exactFormulas.ownedKeyEligibility</c>):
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

    public static Dictionary<MongoId, int?> BuildKeyMaxUsesLookup(Dictionary<MongoId, TemplateItem>? items)
    {
        var result = new Dictionary<MongoId, int?>();
        if (items == null || items.Count == 0)
        {
            return result;
        }

        foreach (var (id, tpl) in items)
        {
            if (string.Equals(tpl.Type, "Node", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (InheritsKeyBaseclass(id, items))
            {
                result[id] = tpl.Properties?.MaximumNumberOfUsage;
            }
        }

        return result;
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

    private static bool InheritsKeyBaseclass(MongoId itemId, Dictionary<MongoId, TemplateItem> items)
    {
        var visited = new HashSet<MongoId> { itemId };
        MongoId current = itemId;

        for (int depth = 0; depth < BalanceConstants.MaxTemplateParentTraversalDepth; depth++)
        {
            if (!items.TryGetValue(current, out var tpl) || string.IsNullOrWhiteSpace(tpl.Parent))
            {
                return false;
            }

            MongoId parent;
            try
            {
                parent = new MongoId(tpl.Parent);
            }
            catch
            {
                return false;
            }

            if (parent == BalanceConstants.KeyRootBaseclassId)
            {
                return true;
            }

            if (!visited.Add(parent))
            {
                return false;
            }

            current = parent;
        }

        return false;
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
