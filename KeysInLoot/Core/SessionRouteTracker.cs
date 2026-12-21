using System.Collections.Concurrent;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Profile;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Servers;
using SPTarkov.Server.Core.Utils;

namespace KeysInLoot.Core;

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
                SessionRoutePayloadParser.ExtractLeaveIds(extensionData, out string? serverId, out MongoId? profileId);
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
                SessionRoutePayloadParser.ExtractLeaveIds(extensionData, out _, out MongoId? profileId);
                MongoId specSession = profileId ?? sessionId;
                if (SessionRoutePayloadParser.IsSpectatorFlag(extensionData))
                {
                    lock (_sync)
                    {
                        _spectatorUtcBySession[specSession] = now;
                        _activeRaidStartBySession.TryRemove(specSession, out _);
                    }
                }
                else if (SessionRoutePayloadParser.IsExplicitNonSpectatorFlag(extensionData))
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

                    if (SessionRoutePayloadParser.IsEndRaidTransit(extensionData))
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
                    BadLuckRaidOutcomeEvaluator.TryRecordBadLuckRaidOutcome(
                        _badLuckDeps,
                        sessionId,
                        raidStart.PlayerSide,
                        extensionData);
                }

                return;
            }

            if (string.Equals(url, BalanceConstants.FikaRaidCreateRoute, StringComparison.OrdinalIgnoreCase))
            {
                _lastLogoutUtcBySession.TryRemove(sessionId, out _);
                SessionRoutePayloadParser.ExtractLeaveIds(extensionData, out string? serverId, out MongoId? profileId);
                string resolvedServerId = !string.IsNullOrEmpty(serverId) ? serverId : sessionId.ToString();
                MongoId specSession = profileId ?? sessionId;
                bool isSpectator = SessionRoutePayloadParser.IsSpectatorFlag(extensionData);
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
                SessionRoutePayloadParser.ExtractLeaveIds(extensionData, out string? serverId, out MongoId? profileId);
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
                bool skipLootGeneration = SessionRoutePayloadParser.IsSkipLootGeneration(extensionData);
                string? playerSide = SessionRoutePayloadParser.ExtractStringProperty(extensionData, "playerSide");
                bool isNonExtractiveStart = IsNonExtractiveRaidLocation(
                    SessionRoutePayloadParser.ExtractStringProperty(extensionData, "location"));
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
                    bool isFikaTransitStart = hasActiveFikaMatch
                                              && (hasPendingTransitEnd || SessionRoutePayloadParser.IsStartRaidTransit(extensionData));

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

        private bool IsNonExtractiveRaidEnd(Dictionary<string, object>? extensionData)
        {
            string? serverId = SessionRoutePayloadParser.ExtractStringProperty(extensionData, "serverId");
            if (!string.IsNullOrEmpty(serverId))
            {
                string[] tokens = serverId.Split(['.', ' '], StringSplitOptions.RemoveEmptyEntries);
                if (tokens.Length > 0 && IsNonExtractiveRaidLocation(tokens[0]))
                {
                    return true;
                }
            }

            return IsNonExtractiveRaidLocation(SessionRoutePayloadParser.ExtractStringProperty(extensionData, "location"));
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

            Location? location = SessionRoutePayloadParser.TryResolveLocation(_locationTable, rawLocationName);
            return MapSlugResolver.IsNonExtractiveLocation(location, rawLocationName);
        }
    }
}
