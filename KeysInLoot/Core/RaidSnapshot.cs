using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Reflection;
using System.Text.Json;
using KeysInLoot.Diagnostics;
using KeysInLoot.Features;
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

namespace KeysInLoot.Core;

public readonly record struct PlayerRaidState(
    int Level,
    FrozenSet<MongoId> StartedQuestIds,
    FrozenSet<MongoId> EligibleOwnedKeyIds,
    FrozenSet<MongoId> WishlistedKeyIds,
    FrozenSet<(MongoId QuestId, MongoId KeyId)> CompletedHandoverQuestKeys,
    FrozenSet<MongoId> EligibleOwnedFirKeyIds,
    FrozenSet<MongoId> FirRequiredQuestKeyIds,
    FrozenSet<MongoId> MultiCopyRequiredQuestKeyIds,
    FrozenDictionary<MongoId, int> BadLuckDryRaidsByKey)
{
    public PlayerRaidState(
        int Level,
        FrozenSet<MongoId> StartedQuestIds,
        FrozenSet<MongoId> EligibleOwnedKeyIds)
        : this(
            Level,
            StartedQuestIds,
            EligibleOwnedKeyIds,
            FrozenSet<MongoId>.Empty,
            FrozenSet<(MongoId QuestId, MongoId KeyId)>.Empty,
            FrozenSet<MongoId>.Empty,
            FrozenSet<MongoId>.Empty,
            FrozenSet<MongoId>.Empty,
            FrozenDictionary<MongoId, int>.Empty)
    {
    }

    public PlayerRaidState(
        int Level,
        FrozenSet<MongoId> StartedQuestIds,
        FrozenSet<MongoId> EligibleOwnedKeyIds,
        FrozenSet<MongoId> WishlistedKeyIds)
        : this(
            Level,
            StartedQuestIds,
            EligibleOwnedKeyIds,
            WishlistedKeyIds,
            FrozenSet<(MongoId QuestId, MongoId KeyId)>.Empty,
            FrozenSet<MongoId>.Empty,
            FrozenSet<MongoId>.Empty,
            FrozenSet<MongoId>.Empty,
            FrozenDictionary<MongoId, int>.Empty)
    {
    }

    public PlayerRaidState(
        int Level,
        FrozenSet<MongoId> StartedQuestIds,
        FrozenSet<MongoId> EligibleOwnedKeyIds,
        FrozenSet<MongoId> WishlistedKeyIds,
        FrozenSet<(MongoId QuestId, MongoId KeyId)> CompletedHandoverQuestKeys)
        : this(
            Level,
            StartedQuestIds,
            EligibleOwnedKeyIds,
            WishlistedKeyIds,
            CompletedHandoverQuestKeys,
            FrozenSet<MongoId>.Empty,
            FrozenSet<MongoId>.Empty,
            FrozenSet<MongoId>.Empty,
            FrozenDictionary<MongoId, int>.Empty)
    {
    }
}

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

internal enum RaidTriggerKind
{
    None = 0,
    SoloLocalStart = 1,
    FikaRaidCreate = 2,
    FikaPairedLaunch = 3,
    FikaTransitContinuation = 4
}

/// <summary>
/// Pass-through singleton static router (<c>TypePriority = 0</c>) observing
/// <c>/client/match/local/start</c>, <c>/client/match/local/end</c>, <c>/fika/raid/create</c>,
/// <c>/fika/raid/join</c>, <c>/fika/raid/leave</c>, <c>/fika/update/addplayer</c>, <c>/client/game/start</c>,
/// and <c>/client/game/logout</c> so <see cref="RaidSnapshotProvider"/> can distinguish solo non-Headless raids
/// from FIKA co-op squads/transits and <see cref="IBadLuckStateStore"/> can track eligible dry-raid streaks.
/// </summary>
[Injectable(InjectionType.Singleton, TypePriority = BalanceConstants.SessionRouterTypePriority)]
public sealed class SessionRouteTracker : StaticRouter
{
    private sealed record BadLuckDependencies(
        IConfigProvider ConfigProvider,
        IKeyCatalog KeyCatalog,
        TemplateTable TemplateTable,
        SaveServer SaveServer,
        IBadLuckStateStore StateStore,
        ISptLogger<SessionRouteTracker> Logger);

    private readonly TrackerState _state;

    public SessionRouteTracker(
        JsonUtil jsonUtil,
        IConfigProvider configProvider,
        IKeyCatalog keyCatalog,
        TemplateTable templateTable,
        LocationTable locationTable,
        SaveServer saveServer,
        IBadLuckStateStore badLuckStateStore,
        ISptLogger<SessionRouteTracker> logger)
        : this(
            jsonUtil,
            configProvider,
            keyCatalog,
            templateTable,
            saveServer,
            badLuckStateStore,
            logger,
            locationTable ?? throw new ArgumentNullException(nameof(locationTable)))
    {
    }

    internal SessionRouteTracker(
        JsonUtil jsonUtil,
        IConfigProvider configProvider,
        IKeyCatalog keyCatalog,
        TemplateTable templateTable,
        SaveServer saveServer,
        IBadLuckStateStore badLuckStateStore,
        ISptLogger<SessionRouteTracker> logger,
        LocationTable? locationTable = null)
        : this(
            jsonUtil,
            logger,
            new TrackerState(
                new BadLuckDependencies(
                    configProvider,
                    keyCatalog,
                    templateTable,
                    saveServer,
                    badLuckStateStore,
                    logger),
                locationTable))
    {
    }

    internal SessionRouteTracker(JsonUtil jsonUtil, ISptLogger<SessionRouteTracker> logger)
        : this(jsonUtil, logger, new TrackerState(badLuckDeps: null, locationTable: null))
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

    internal (string? Route, MongoId? SessionId, DateTimeOffset? TimestampUtc, RaidTriggerKind Kind) GetLastRaidTriggerDetailed() =>
        _state.GetLastRaidTriggerDetailed();

    internal bool TryPromoteDemotedFikaTransit(MongoId sessionId, DateTimeOffset nowUtc, Func<bool> hasPendingSptLocationTransit) =>
        _state.TryPromoteDemotedFikaTransit(sessionId, nowUtc, hasPendingSptLocationTransit);

    public DateTimeOffset? GetLastLogoutUtc(MongoId sessionId) =>
        _state.GetLastLogoutUtc(sessionId);

    internal DateTimeOffset? GetLastLogoutUtc(MongoId sessionId, DateTimeOffset nowUtc) =>
        _state.GetLastLogoutUtc(sessionId, nowUtc);

    internal int TrackedLogoutCountForTest => _state.TrackedLogoutCount;

    internal void RecordRouteObservation(
        string url,
        MongoId sessionId,
        DateTimeOffset? timestampUtc = null,
        Dictionary<string, object>? extensionData = null) =>
        _state.Record(url, sessionId, timestampUtc, extensionData);

    internal void SetClockForTest(Func<DateTimeOffset> utcNow) =>
        _state.SetClock(utcNow);

    internal void ResetForTest() =>
        _state.Reset();

    private static IReadOnlyList<RouteAction> BuildRoutes(
        TrackerState state,
        ISptLogger<SessionRouteTracker> logger) =>
    [
        CreateObserverRoute(BalanceConstants.LocalRaidStartRoute, state, logger),
        CreateObserverRoute(BalanceConstants.LocalRaidEndRoute, state, logger),
        CreateObserverRoute(BalanceConstants.FikaRaidCreateRoute, state, logger),
        CreateObserverRoute(BalanceConstants.FikaRaidJoinRoute, state, logger),
        CreateObserverRoute(BalanceConstants.FikaRaidLeaveRoute, state, logger),
        CreateObserverRoute(BalanceConstants.FikaUpdateAddPlayerRoute, state, logger),
        CreateObserverRoute(BalanceConstants.ClientGameStartRoute, state, logger),
        CreateObserverRoute(BalanceConstants.ClientLogoutRoute, state, logger),
    ];

    private static RouteAction<EmptyRequestData> CreateObserverRoute(
        string routeUrl,
        TrackerState state,
        ISptLogger<SessionRouteTracker> logger) =>
        new(
            routeUrl,
            (url, info, sessionId, output, _) =>
            {
                try
                {
                    state.Record(routeUrl, sessionId, extensionData: info?.ExtensionData);
                }
                catch (Exception ex)
                {
                    logger.Warning($"[KeysInLoot] Failed observing route '{url}': {ex.Message}");
                }

                return ValueTask.FromResult(output ?? string.Empty);
            });

    private sealed class TrackerState(BadLuckDependencies? badLuckDeps, LocationTable? locationTable)
    {
        private sealed record ActiveRaidStart(DateTimeOffset Utc, string? PlayerSide, bool IsNonExtractive);

        private static readonly TimeSpan LogoutMarkerTtl = TimeSpan.FromMinutes(BalanceConstants.FikaActiveProfileWindowMinutes);
        private static readonly TimeSpan ActiveFikaMatchTtl = TimeSpan.FromHours(BalanceConstants.FikaActiveMatchMaxHours);

        private readonly BadLuckDependencies? _badLuckDeps = badLuckDeps;
        private readonly LocationTable? _locationTable = locationTable;
        private readonly Lock _sync = new();
        private readonly ConcurrentDictionary<MongoId, DateTimeOffset> _lastLogoutUtcBySession = new();
        private readonly ConcurrentDictionary<MongoId, DateTimeOffset> _pendingFikaLobbyUtcBySession = new();
        private readonly ConcurrentDictionary<MongoId, DateTimeOffset> _activeFikaMatchUtcBySession = new();
        private readonly ConcurrentDictionary<MongoId, DateTimeOffset> _pendingFikaTransitUtcBySession = new();
        private readonly ConcurrentDictionary<MongoId, string> _fikaServerBySession = new();
        private readonly ConcurrentDictionary<string, MongoId> _fikaHostByServer = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<MongoId, DateTimeOffset> _spectatorUtcBySession = new();
        private readonly ConcurrentDictionary<MongoId, ActiveRaidStart> _activeRaidStartBySession = new();
        private Func<DateTimeOffset> _utcNow = static () => DateTimeOffset.UtcNow;

        private string? _lastRaidRoute;
        private MongoId? _lastRaidSessionId;
        private DateTimeOffset? _lastRaidRouteUtc;
        private RaidTriggerKind _lastRaidTriggerKind;
        private (MongoId SessionId, DateTimeOffset Utc)? _demotedFikaStart;

        public int TrackedLogoutCount => _lastLogoutUtcBySession.Count;

        public (string? Route, MongoId? SessionId, DateTimeOffset? TimestampUtc) GetLastRaidTrigger()
        {
            lock (_sync)
            {
                return (_lastRaidRoute, _lastRaidSessionId, _lastRaidRouteUtc);
            }
        }

        public (string? Route, MongoId? SessionId, DateTimeOffset? TimestampUtc, RaidTriggerKind Kind) GetLastRaidTriggerDetailed()
        {
            lock (_sync)
            {
                return (_lastRaidRoute, _lastRaidSessionId, _lastRaidRouteUtc, _lastRaidTriggerKind);
            }
        }

        public bool TryPromoteDemotedFikaTransit(MongoId sessionId, DateTimeOffset nowUtc, Func<bool> hasPendingSptLocationTransit)
        {
            lock (_sync)
            {
                if (_demotedFikaStart is not { } demoted
                    || demoted.SessionId != sessionId
                    || nowUtc < demoted.Utc
                    || (nowUtc - demoted.Utc) > TimeSpan.FromSeconds(BalanceConstants.SoloRouteFreshnessWindowSeconds))
                {
                    return false;
                }
            }

            if (!hasPendingSptLocationTransit())
            {
                return false;
            }

            lock (_sync)
            {
                if (_demotedFikaStart is not { } demoted || demoted.SessionId != sessionId)
                {
                    return false;
                }

                _demotedFikaStart = null;
                _activeFikaMatchUtcBySession[sessionId] = nowUtc;
                _lastRaidRoute = BalanceConstants.FikaRaidCreateRoute;
                _lastRaidSessionId = sessionId;
                _lastRaidRouteUtc = nowUtc;
                _lastRaidTriggerKind = RaidTriggerKind.FikaTransitContinuation;
                return true;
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

        public void Record(
            string url,
            MongoId sessionId,
            DateTimeOffset? timestampUtc = null,
            Dictionary<string, object>? extensionData = null)
        {
            DateTimeOffset now = timestampUtc ?? Volatile.Read(ref _utcNow)();
            EvictExpiredMarkers(now);

            if (string.Equals(url, BalanceConstants.ClientLogoutRoute, StringComparison.OrdinalIgnoreCase))
            {
                ClearFikaStateForSession(sessionId);
                // Truncate to whole Unix seconds to match SPT ProfileActivityService.LastActive precision.
                _lastLogoutUtcBySession[sessionId] = DateTimeOffset.FromUnixTimeSeconds(now.ToUnixTimeSeconds());
                return;
            }

            if (string.Equals(url, BalanceConstants.ClientGameStartRoute, StringComparison.OrdinalIgnoreCase))
            {
                ClearFikaStateForSession(sessionId);
                // Clear any prior logout marker when the player logs back into the game.
                _lastLogoutUtcBySession.TryRemove(sessionId, out _);
                return;
            }

            if (string.Equals(url, BalanceConstants.FikaRaidLeaveRoute, StringComparison.OrdinalIgnoreCase))
            {
                ExtractLeaveIds(extensionData, out string? serverId, out MongoId? profileId);
                MongoId targetSession = profileId ?? sessionId;
                lock (_sync)
                {
                    bool isServerHost = !string.IsNullOrEmpty(serverId)
                                        && (string.Equals(serverId, targetSession.ToString(), StringComparison.OrdinalIgnoreCase)
                                            || (_fikaHostByServer.TryGetValue(serverId, out MongoId hostId) && hostId == targetSession));
                    ClearFikaStateForSessionUnsafe(targetSession, clearRaidLifecycle: false);
                    if (isServerHost)
                    {
                        ClearFikaStateForServerUnsafe(serverId!, clearRaidLifecycle: false);
                    }
                }

                return;
            }

            if (string.Equals(url, BalanceConstants.FikaUpdateAddPlayerRoute, StringComparison.OrdinalIgnoreCase))
            {
                ExtractLeaveIds(extensionData, out _, out MongoId? profileId);
                MongoId specSession = profileId ?? sessionId;
                if (IsSpectatorFlag(extensionData))
                {
                    lock (_sync)
                    {
                        _spectatorUtcBySession[specSession] = now;
                        _activeRaidStartBySession.TryRemove(specSession, out _);
                    }
                }
                else if (IsExplicitNonSpectatorFlag(extensionData))
                {
                    lock (_sync)
                    {
                        _spectatorUtcBySession.TryRemove(specSession, out _);
                    }
                }

                return;
            }

            if (string.Equals(url, BalanceConstants.LocalRaidEndRoute, StringComparison.OrdinalIgnoreCase))
            {
                bool wasSpectator;
                bool hasPairedStart;
                ActiveRaidStart? raidStart;

                lock (_sync)
                {
                    wasSpectator = _spectatorUtcBySession.TryRemove(sessionId, out DateTimeOffset specUtc)
                                   && now >= specUtc
                                   && (now - specUtc) <= ActiveFikaMatchTtl;
                    hasPairedStart = _activeRaidStartBySession.TryRemove(sessionId, out raidStart)
                                     && raidStart != null
                                     && now >= raidStart.Utc
                                     && (now - raidStart.Utc) <= ActiveFikaMatchTtl;

                    if (IsEndRaidTransit(extensionData))
                    {
                        if (HasActiveFikaMatchUnsafe(sessionId, now))
                        {
                            _activeFikaMatchUtcBySession[sessionId] = now;
                            _pendingFikaTransitUtcBySession[sessionId] = now;
                            if (wasSpectator)
                            {
                                _spectatorUtcBySession[sessionId] = now;
                            }
                        }
                    }
                    else
                    {
                        ClearFikaStateForSessionUnsafe(sessionId);
                    }
                }

                if (!wasSpectator
                    && hasPairedStart
                    && raidStart != null
                    && !raidStart.IsNonExtractive
                    && !IsNonExtractiveRaidEnd(extensionData))
                {
                    TryRecordBadLuckRaidOutcome(sessionId, raidStart.PlayerSide, extensionData);
                }

                return;
            }

            if (string.Equals(url, BalanceConstants.FikaRaidCreateRoute, StringComparison.OrdinalIgnoreCase))
            {
                _lastLogoutUtcBySession.TryRemove(sessionId, out _);
                ExtractLeaveIds(extensionData, out string? serverId, out MongoId? profileId);
                string resolvedServerId = !string.IsNullOrEmpty(serverId) ? serverId : sessionId.ToString();
                MongoId specSession = profileId ?? sessionId;
                bool isSpectator = IsSpectatorFlag(extensionData);
                lock (_sync)
                {
                    if (isSpectator)
                    {
                        _spectatorUtcBySession[specSession] = now;
                        _activeRaidStartBySession.TryRemove(specSession, out _);
                    }
                    else
                    {
                        _spectatorUtcBySession.TryRemove(specSession, out _);
                    }

                    _demotedFikaStart = null;
                    _pendingFikaTransitUtcBySession.TryRemove(sessionId, out _);
                    _pendingFikaLobbyUtcBySession[sessionId] = now;
                    _activeFikaMatchUtcBySession[sessionId] = now;
                    _fikaServerBySession[sessionId] = resolvedServerId;
                    _fikaHostByServer[resolvedServerId] = sessionId;
                    _lastRaidRoute = BalanceConstants.FikaRaidCreateRoute;
                    _lastRaidSessionId = sessionId;
                    _lastRaidRouteUtc = now;
                    _lastRaidTriggerKind = RaidTriggerKind.FikaRaidCreate;
                }

                return;
            }

            if (string.Equals(url, BalanceConstants.FikaRaidJoinRoute, StringComparison.OrdinalIgnoreCase))
            {
                _lastLogoutUtcBySession.TryRemove(sessionId, out _);
                ExtractLeaveIds(extensionData, out string? serverId, out MongoId? profileId);
                MongoId joinTarget = profileId ?? sessionId;
                lock (_sync)
                {
                    _spectatorUtcBySession.TryRemove(sessionId, out _);
                    _spectatorUtcBySession.TryRemove(joinTarget, out _);
                    if (_demotedFikaStart is { } demoted && demoted.SessionId == sessionId)
                    {
                        _demotedFikaStart = null;
                    }

                    _pendingFikaTransitUtcBySession.TryRemove(sessionId, out _);
                    _pendingFikaLobbyUtcBySession[sessionId] = now;
                    _activeFikaMatchUtcBySession[sessionId] = now;
                    if (!string.IsNullOrEmpty(serverId))
                    {
                        _fikaServerBySession[sessionId] = serverId;
                    }
                    else
                    {
                        _fikaServerBySession.TryRemove(sessionId, out _);
                    }
                }

                return;
            }

            if (string.Equals(url, BalanceConstants.LocalRaidStartRoute, StringComparison.OrdinalIgnoreCase))
            {
                // If this session explicitly initiates a raid, clear any prior logout marker for this session.
                _lastLogoutUtcBySession.TryRemove(sessionId, out _);
                bool skipLootGeneration = IsSkipLootGeneration(extensionData);
                string? playerSide = ExtractStringProperty(extensionData, "playerSide");
                bool isNonExtractiveStart = IsNonExtractiveRaidLocation(ExtractStringProperty(extensionData, "location"));
                bool isHeadless = IsHeadlessProfile(sessionId);

                lock (_sync)
                {
                    bool isPairedLobbyStart = _pendingFikaLobbyUtcBySession.TryRemove(sessionId, out DateTimeOffset lobbyUtc)
                                              && now >= lobbyUtc
                                              && (now - lobbyUtc) <= LogoutMarkerTtl;

                    if (skipLootGeneration)
                    {
                        if (isPairedLobbyStart || HasActiveFikaMatchUnsafe(sessionId, now))
                        {
                            _activeFikaMatchUtcBySession[sessionId] = now;
                        }

                        if (!isHeadless && !HasActiveSpectatorUnsafe(sessionId, now))
                        {
                            _activeRaidStartBySession[sessionId] = new ActiveRaidStart(now, playerSide, isNonExtractiveStart);
                        }

                        return;
                    }

                    bool hasPendingTransitEnd = _pendingFikaTransitUtcBySession.TryRemove(sessionId, out DateTimeOffset transitEndUtc)
                                                && now >= transitEndUtc
                                                && (now - transitEndUtc) <= LogoutMarkerTtl;
                    bool hasActiveFikaMatch = HasActiveFikaMatchUnsafe(sessionId, now);
                    bool isFikaTransitStart = hasActiveFikaMatch && (hasPendingTransitEnd || IsStartRaidTransit(extensionData));

                    if (isPairedLobbyStart || isFikaTransitStart)
                    {
                        if (!isHeadless && !HasActiveSpectatorUnsafe(sessionId, now))
                        {
                            _activeRaidStartBySession[sessionId] = new ActiveRaidStart(now, playerSide, isNonExtractiveStart);
                        }

                        _demotedFikaStart = null;
                        _activeFikaMatchUtcBySession[sessionId] = now;
                        _lastRaidRoute = BalanceConstants.FikaRaidCreateRoute;
                        _lastRaidSessionId = sessionId;
                        _lastRaidRouteUtc = now;
                        _lastRaidTriggerKind = isFikaTransitStart
                            ? RaidTriggerKind.FikaTransitContinuation
                            : RaidTriggerKind.FikaPairedLaunch;
                        return;
                    }

                    // Non-FIKA standalone raid start clears any stale spectator marker for this session.
                    _spectatorUtcBySession.TryRemove(sessionId, out _);
                    if (!isHeadless)
                    {
                        _activeRaidStartBySession[sessionId] = new ActiveRaidStart(now, playerSide, isNonExtractiveStart);
                    }

                    _demotedFikaStart = _activeFikaMatchUtcBySession.TryRemove(sessionId, out _) && hasActiveFikaMatch
                        ? (sessionId, now)
                        : null;
                    _lastRaidRoute = BalanceConstants.LocalRaidStartRoute;
                    _lastRaidSessionId = sessionId;
                    _lastRaidRouteUtc = now;
                    _lastRaidTriggerKind = RaidTriggerKind.SoloLocalStart;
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
                _lastRaidTriggerKind = RaidTriggerKind.None;
                _demotedFikaStart = null;
                _pendingFikaLobbyUtcBySession.Clear();
                _activeFikaMatchUtcBySession.Clear();
                _pendingFikaTransitUtcBySession.Clear();
                _fikaServerBySession.Clear();
                _fikaHostByServer.Clear();
                _spectatorUtcBySession.Clear();
                _activeRaidStartBySession.Clear();
            }

            _lastLogoutUtcBySession.Clear();
        }

        private bool HasActiveSpectatorUnsafe(MongoId sessionId, DateTimeOffset nowUtc) =>
            _spectatorUtcBySession.TryGetValue(sessionId, out DateTimeOffset specUtc)
            && nowUtc >= specUtc
            && (nowUtc - specUtc) <= ActiveFikaMatchTtl;

        private bool IsHeadlessProfile(MongoId sessionId)
        {
            if (_badLuckDeps == null)
            {
                return false;
            }

            try
            {
                SptProfile? profile = _badLuckDeps.SaveServer.GetProfile(sessionId);
                if (profile == null)
                {
                    return false;
                }

                int? memberCat = profile.CharacterData?.PmcData?.Info?.MemberCategory != null
                    ? (int)profile.CharacterData.PmcData.Info.MemberCategory
                    : null;
                return RaidSnapshotProvider.IsFikaHeadless(memberCat, profile.ProfileInfo?.Username);
            }
            catch (Exception ex)
            {
                _badLuckDeps.Logger.Warning(
                    $"[KeysInLoot] Failed checking Headless profile status for session '{sessionId}': {ex.Message}");
                return false;
            }
        }

        private bool HasActiveFikaMatchUnsafe(MongoId sessionId, DateTimeOffset nowUtc) =>
            _activeFikaMatchUtcBySession.TryGetValue(sessionId, out DateTimeOffset matchUtc)
            && nowUtc >= matchUtc
            && (nowUtc - matchUtc) <= ActiveFikaMatchTtl;

        private void ClearFikaStateForSession(MongoId sessionId)
        {
            lock (_sync)
            {
                ClearFikaStateForSessionUnsafe(sessionId);
            }
        }

        private void ClearFikaStateForServerUnsafe(string serverId, bool clearRaidLifecycle = true)
        {
            if (_fikaHostByServer.TryRemove(serverId, out MongoId hostId))
            {
                ClearFikaStateForSessionUnsafe(hostId, clearRaidLifecycle);
            }

            if (TemplateTraversal.TryParseMongoId(serverId, out MongoId serverMongoId))
            {
                ClearFikaStateForSessionUnsafe(serverMongoId, clearRaidLifecycle);
            }

            foreach (KeyValuePair<MongoId, string> kv in _fikaServerBySession)
            {
                if (string.Equals(kv.Value, serverId, StringComparison.OrdinalIgnoreCase))
                {
                    ClearFikaStateForSessionUnsafe(kv.Key, clearRaidLifecycle);
                }
            }
        }

        private void ClearFikaStateForSessionUnsafe(MongoId sessionId, bool clearRaidLifecycle = true)
        {
            _pendingFikaLobbyUtcBySession.TryRemove(sessionId, out _);
            _activeFikaMatchUtcBySession.TryRemove(sessionId, out _);
            _pendingFikaTransitUtcBySession.TryRemove(sessionId, out _);
            if (clearRaidLifecycle)
            {
                _spectatorUtcBySession.TryRemove(sessionId, out _);
                _activeRaidStartBySession.TryRemove(sessionId, out _);
            }

            if (_fikaServerBySession.TryRemove(sessionId, out string? oldServerId)
                && _fikaHostByServer.TryGetValue(oldServerId, out MongoId hostId)
                && hostId == sessionId)
            {
                _fikaHostByServer.TryRemove(new KeyValuePair<string, MongoId>(oldServerId, hostId));
            }

            if (_demotedFikaStart is { } demoted && demoted.SessionId == sessionId)
            {
                _demotedFikaStart = null;
            }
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

            lock (_sync)
            {
                foreach (KeyValuePair<MongoId, DateTimeOffset> entry in _pendingFikaLobbyUtcBySession)
                {
                    if ((nowUtc - entry.Value) > LogoutMarkerTtl)
                    {
                        _pendingFikaLobbyUtcBySession.TryRemove(entry);
                    }
                }

                foreach (KeyValuePair<MongoId, DateTimeOffset> entry in _pendingFikaTransitUtcBySession)
                {
                    if ((nowUtc - entry.Value) > LogoutMarkerTtl)
                    {
                        _pendingFikaTransitUtcBySession.TryRemove(entry);
                    }
                }

                foreach (KeyValuePair<MongoId, DateTimeOffset> entry in _activeFikaMatchUtcBySession)
                {
                    if ((nowUtc - entry.Value) > ActiveFikaMatchTtl)
                    {
                        if (_activeFikaMatchUtcBySession.TryRemove(entry))
                        {
                            if (_fikaServerBySession.TryRemove(entry.Key, out string? expiredServerId)
                                && _fikaHostByServer.TryGetValue(expiredServerId, out MongoId hostId)
                                && hostId == entry.Key)
                            {
                                _fikaHostByServer.TryRemove(new KeyValuePair<string, MongoId>(expiredServerId, hostId));
                            }
                        }
                    }
                }

                foreach (KeyValuePair<MongoId, DateTimeOffset> entry in _spectatorUtcBySession)
                {
                    if ((nowUtc - entry.Value) > ActiveFikaMatchTtl)
                    {
                        _spectatorUtcBySession.TryRemove(entry);
                    }
                }

                foreach (KeyValuePair<MongoId, ActiveRaidStart> entry in _activeRaidStartBySession)
                {
                    if ((nowUtc - entry.Value.Utc) > ActiveFikaMatchTtl)
                    {
                        _activeRaidStartBySession.TryRemove(entry);
                    }
                }
            }
        }

        private void TryRecordBadLuckRaidOutcome(
            MongoId sessionId,
            string? startPlayerSide,
            Dictionary<string, object>? extensionData)
        {
            BadLuckDependencies? deps = _badLuckDeps;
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

                if (!TryGetJsonElement(extensionData, "results", out JsonElement resultsObj)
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
                if (TryGetObjectProperty(resultsObj, "profile", out JsonElement profileObj)
                    && profileObj.ValueKind == JsonValueKind.Object
                    && TryGetObjectProperty(profileObj, "inventory", out JsonElement invObj)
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

            string? serverId = ExtractStringProperty(extensionData, "serverId");
            if (!string.IsNullOrEmpty(serverId))
            {
                string[] tokens = serverId.Split(['.', ' '], StringSplitOptions.RemoveEmptyEntries);
                if (tokens.Length >= 2)
                {
                    return tokens[1];
                }
            }

            if (TryGetObjectProperty(resultsObj, "profile", out JsonElement profObj)
                && profObj.ValueKind == JsonValueKind.Object
                && TryGetObjectProperty(profObj, "info", out JsonElement infoObj)
                && infoObj.ValueKind == JsonValueKind.Object
                && TryGetObjectProperty(infoObj, "side", out JsonElement sideEl)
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
            if (!TryGetObjectProperty(resultsObj, "result", out JsonElement resEl))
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
            if (!TryGetObjectProperty(obj, propertyName, out JsonElement el))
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
            if (!TryGetObjectProperty(resultsObj, "profile", out JsonElement profObj)
                || profObj.ValueKind != JsonValueKind.Object
                || !TryGetObjectProperty(profObj, "quests", out JsonElement questsEl)
                || questsEl.ValueKind != JsonValueKind.Array
                || questsEl.GetArrayLength() == 0)
            {
                return null;
            }

            var parsed = new List<QuestStatus>(questsEl.GetArrayLength());
            foreach (JsonElement qEl in questsEl.EnumerateArray())
            {
                if (qEl.ValueKind != JsonValueKind.Object
                    || !TryGetObjectProperty(qEl, "qid", out JsonElement qidEl)
                    || qidEl.ValueKind != JsonValueKind.String
                    || !TemplateTraversal.TryParseMongoId(qidEl.GetString(), out MongoId qid)
                    || !TryParseQuestStatusEnum(qEl, out QuestStatusEnum status))
                {
                    continue;
                }

                List<string>? completed = null;
                if (TryGetObjectProperty(qEl, "completedConditions", out JsonElement ccEl)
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
            if (!TryGetObjectProperty(qObj, "status", out JsonElement statusEl))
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
            if (!TryGetJsonElement(extensionData, "transferItems", out JsonElement transferObj)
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
            if (!TryGetObjectProperty(invObj, "items", out JsonElement itemsEl)
                || itemsEl.ValueKind != JsonValueKind.Array
                || itemsEl.GetArrayLength() == 0)
            {
                return;
            }

            string? equipmentId = TryGetObjectProperty(invObj, "equipment", out JsonElement eqEl)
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

                if (TryGetObjectProperty(itemEl, "parentId", out JsonElement parentEl)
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
                        string? childId = TryGetObjectProperty(child, "_id", out JsonElement idEl)
                                          && idEl.ValueKind == JsonValueKind.String
                            ? idEl.GetString()
                            : null;
                        string? slotId = TryGetObjectProperty(child, "slotId", out JsonElement slotEl)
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

                    if (TryGetObjectProperty(child, "_id", out JsonElement idEl)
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
                || !TryGetObjectProperty(itemEl, "_tpl", out JsonElement tplEl)
                || tplEl.ValueKind != JsonValueKind.String
                || !TemplateTraversal.TryParseMongoId(tplEl.GetString(), out MongoId parsedTpl)
                || !catalogById.ContainsKey(parsedTpl))
            {
                return false;
            }

            if (!TryGetObjectProperty(itemEl, "upd", out JsonElement updEl)
                || updEl.ValueKind != JsonValueKind.Object
                || !TryGetObjectProperty(updEl, "SpawnedInSession", out JsonElement firEl)
                || firEl.ValueKind != JsonValueKind.True)
            {
                return false;
            }

            int? used = null;
            if (TryGetObjectProperty(updEl, "Key", out JsonElement keyObj)
                && keyObj.ValueKind == JsonValueKind.Object
                && TryGetObjectProperty(keyObj, "NumberOfUsages", out JsonElement usageEl)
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

        private bool IsNonExtractiveRaidEnd(Dictionary<string, object>? extensionData)
        {
            string? serverId = ExtractStringProperty(extensionData, "serverId");
            if (!string.IsNullOrEmpty(serverId))
            {
                string[] tokens = serverId.Split(['.', ' '], StringSplitOptions.RemoveEmptyEntries);
                if (tokens.Length > 0 && IsNonExtractiveRaidLocation(tokens[0]))
                {
                    return true;
                }
            }

            return IsNonExtractiveRaidLocation(ExtractStringProperty(extensionData, "location"));
        }

        private bool IsNonExtractiveRaidLocation(string? rawLocationName)
        {
            if (string.IsNullOrWhiteSpace(rawLocationName))
            {
                return false;
            }

            if (MapSlugResolver.IsTutorialMapId(rawLocationName))
            {
                return true;
            }

            if (_locationTable == null)
            {
                return false;
            }

            Location? location = TryResolveLocation(_locationTable, rawLocationName);
            return MapSlugResolver.IsNonExtractiveLocation(location, rawLocationName);
        }

        private static Location? TryResolveLocation(LocationTable locationTable, string rawLocationName)
        {
            try
            {
                Location? direct = locationTable.GetLocation(rawLocationName);
                if (direct != null)
                {
                    return direct;
                }
            }
            catch
            {
                // Fall back to dictionary scan when GetByJsonProperty misses custom or synthetic keys.
            }

            Dictionary<string, Location>? dict = locationTable.GetDictionary();
            if (dict == null)
            {
                return null;
            }

            string normalized = MapSlugResolver.NormalizeLocationId(rawLocationName);
            foreach (var (key, candidate) in dict)
            {
                if (candidate == null)
                {
                    continue;
                }

                if (string.Equals(key, rawLocationName, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(MapSlugResolver.NormalizeLocationId(key), normalized, StringComparison.OrdinalIgnoreCase)
                    || (!string.IsNullOrWhiteSpace(candidate.Base?.Id)
                        && string.Equals(MapSlugResolver.NormalizeLocationId(candidate.Base.Id), normalized, StringComparison.OrdinalIgnoreCase)))
                {
                    return candidate;
                }
            }

            return null;
        }

        private static bool IsSpectatorFlag(Dictionary<string, object>? extensionData) =>
            TryGetJsonElement(extensionData, "isSpectator", out JsonElement el)
            && el.ValueKind == JsonValueKind.True;

        private static bool IsExplicitNonSpectatorFlag(Dictionary<string, object>? extensionData) =>
            TryGetJsonElement(extensionData, "isSpectator", out JsonElement el)
            && el.ValueKind == JsonValueKind.False;

        private static string? ExtractStringProperty(Dictionary<string, object>? extensionData, string key) =>
            TryGetJsonElement(extensionData, key, out JsonElement el)
            && el.ValueKind == JsonValueKind.String
                ? el.GetString()?.Trim()
                : null;

        private static bool IsSkipLootGeneration(Dictionary<string, object>? extensionData) =>
            TryGetJsonElement(extensionData, "sptSkipLootGeneration", out JsonElement el)
            && el.ValueKind == JsonValueKind.True;

        private static bool IsStartRaidTransit(Dictionary<string, object>? extensionData)
        {
            if (TryGetJsonElement(extensionData, "transitionType", out JsonElement ttEl)
                && IsNonZeroTransitionType(ttEl))
            {
                return true;
            }

            if (TryGetJsonElement(extensionData, "transition", out JsonElement trObj)
                && trObj.ValueKind == JsonValueKind.Object)
            {
                if (TryGetObjectProperty(trObj, "transitionType", out JsonElement innerTt) && IsNonZeroTransitionType(innerTt))
                {
                    return true;
                }

                if (TryGetObjectProperty(trObj, "transitionCount", out JsonElement countEl)
                    && countEl.ValueKind == JsonValueKind.Number
                    && countEl.TryGetInt32(out int count)
                    && count > 0)
                {
                    return true;
                }

                if (TryGetObjectProperty(trObj, "visitedLocations", out JsonElement visitedEl)
                    && visitedEl.ValueKind == JsonValueKind.Array
                    && visitedEl.GetArrayLength() > 0)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsEndRaidTransit(Dictionary<string, object>? extensionData)
        {
            if (TryGetJsonElement(extensionData, "locationTransit", out JsonElement ltEl)
                && ltEl.ValueKind == JsonValueKind.Object)
            {
                return true;
            }

            if (TryGetJsonElement(extensionData, "results", out JsonElement resObj)
                && resObj.ValueKind == JsonValueKind.Object
                && TryGetObjectProperty(resObj, "result", out JsonElement resultEl))
            {
                if (resultEl.ValueKind == JsonValueKind.Number
                    && resultEl.TryGetInt32(out int exitCode)
                    && exitCode == (int)ExitStatus.TRANSIT)
                {
                    return true;
                }

                if (resultEl.ValueKind == JsonValueKind.String
                    && string.Equals(resultEl.GetString()?.Trim(), nameof(ExitStatus.TRANSIT), StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        private static void ExtractLeaveIds(
            Dictionary<string, object>? extensionData,
            out string? serverId,
            out MongoId? profileId)
        {
            string? rawServer = TryGetJsonElement(extensionData, "serverId", out JsonElement sEl)
                                && sEl.ValueKind == JsonValueKind.String
                ? sEl.GetString()?.Trim()
                : null;
            serverId = !string.IsNullOrEmpty(rawServer) ? rawServer : null;

            profileId = TryGetJsonElement(extensionData, "profileId", out JsonElement pEl)
                        && pEl.ValueKind == JsonValueKind.String
                        && TemplateTraversal.TryParseMongoId(pEl.GetString(), out MongoId parsedProfile)
                ? parsedProfile
                : (MongoId?)null;
        }

        private static bool IsNonZeroTransitionType(JsonElement el)
        {
            if (el.ValueKind == JsonValueKind.Number)
            {
                return el.TryGetInt32(out int val) && val != (int)TransitionType.NONE;
            }

            if (el.ValueKind == JsonValueKind.String)
            {
                string? raw = el.GetString()?.Trim();
                return !string.IsNullOrEmpty(raw)
                       && !string.Equals(raw, "0", StringComparison.Ordinal)
                       && !string.Equals(raw, nameof(TransitionType.NONE), StringComparison.OrdinalIgnoreCase);
            }

            return false;
        }

        private static bool TryGetJsonElement(
            Dictionary<string, object>? extensionData,
            string key,
            out JsonElement element)
        {
            if (extensionData != null)
            {
                if (extensionData.TryGetValue(key, out object? raw) && raw is JsonElement direct)
                {
                    element = direct;
                    return true;
                }

                foreach (var (k, v) in extensionData)
                {
                    if (string.Equals(k, key, StringComparison.OrdinalIgnoreCase) && v is JsonElement matched)
                    {
                        element = matched;
                        return true;
                    }
                }
            }

            element = default;
            return false;
        }

        private static bool TryGetObjectProperty(JsonElement obj, string propertyName, out JsonElement value)
        {
            foreach (JsonProperty prop in obj.EnumerateObject())
            {
                if (string.Equals(prop.Name, propertyName, StringComparison.OrdinalIgnoreCase))
                {
                    value = prop.Value;
                    return true;
                }
            }

            value = default;
            return false;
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
    FrozenSet<MongoId> StartedQuestIds,
    string? Nickname = null,
    string? Side = null,
    FrozenSet<MongoId>? WishlistedKeyIds = null,
    FrozenSet<(MongoId QuestId, MongoId KeyId)>? CompletedHandoverQuestKeys = null,
    FrozenSet<MongoId>? EligibleOwnedFirKeyIds = null,
    FrozenSet<MongoId>? FirRequiredQuestKeyIds = null,
    FrozenSet<MongoId>? MultiCopyRequiredQuestKeyIds = null,
    FrozenDictionary<MongoId, int>? BadLuckDryRaidsByKey = null);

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
