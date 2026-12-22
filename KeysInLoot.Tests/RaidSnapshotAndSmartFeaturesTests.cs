using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Reflection;
using System.Runtime.CompilerServices;
using KeysInLoot.Core;
using KeysInLoot.Diagnostics;
using KeysInLoot.Features;
using KeysInLoot.Tests.Simulation;
using Microsoft.Extensions.DependencyInjection;
using SPTarkov.DI;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.Profile;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Spt.Services;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Servers;
using SPTarkov.Server.Core.Services.Items;
using SPTarkov.Server.Core.Services.Profile;
using SPTarkov.Server.Core.Utils;
using PmcInfo = SPTarkov.Server.Core.Models.Eft.Common.Tables.Info;
using ProfileInfoModel = SPTarkov.Server.Core.Models.Eft.Profile.Info;

namespace KeysInLoot.Tests;

public sealed class RaidSnapshotAndSmartFeaturesTests
{
    [Fact]
    public void RaidSnapshotProvider_ShouldIsolateSoloSwitch_AggregateFikaSquads_AndExcludeHeadlessAndLoggedOutProfiles()
    {
        var keyA = new MongoId("5780cf7f2459777de4559322"); // 10-use key
        var singleUseKey = new MongoId("593962ca86f774068014d9af"); // 1-use Unknown key
        var keyMaxUses = new Dictionary<MongoId, int?>
        {
            [keyA] = 10,
            [singleUseKey] = 1
        };

        DateTimeOffset now = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);
        var soloPlayerA = new MongoId("111111111111111111111111");
        var soloPlayerB = new MongoId("222222222222222222222222");
        var fikaHost = new MongoId("333333333333333333333333");
        var fikaGuest = new MongoId("444444444444444444444444");
        var fikaHeadlessByCat = new MongoId("555555555555555555555555");
        var fikaHeadlessByName = new MongoId("666666666666666666666666");
        var loggedOutGuest = new MongoId("777777777777777777777777");
        var uninitProfile = new MongoId("888888888888888888888888");

        var candidates = new List<CandidateProfileSnapshot>
        {
            new(soloPlayerA, "player_a", 0, true, Level: 40, IsActiveWithinWindow: true, now.AddMinutes(-2), null, [(keyA, 0)], FrozenSet<MongoId>.Empty),
            new(soloPlayerB, "player_b", 0, true, Level: 8, IsActiveWithinWindow: true, now.AddSeconds(-5), null, [(keyA, 9)], FrozenSet<MongoId>.Empty), // 9/10 used -> 1 remaining (worn, spared)
            new(fikaHost, "host", 0, true, Level: 20, IsActiveWithinWindow: true, now.AddSeconds(-10), null, [(keyA, 2), (singleUseKey, 0)], FrozenSet<MongoId>.Empty),
            new(fikaGuest, "guest", 0, true, Level: 31, IsActiveWithinWindow: true, now.AddMinutes(-3), null, [(singleUseKey, 1)], FrozenSet<MongoId>.Empty), // 1/1 used -> exhausted.
            new(fikaHeadlessByCat, "dedicated_1", MemberCategory: 128, true, Level: 1, IsActiveWithinWindow: true, now.AddSeconds(-1), null, [], FrozenSet<MongoId>.Empty),
            new(fikaHeadlessByName, "headless_client", MemberCategory: 0, true, Level: 1, IsActiveWithinWindow: true, now.AddSeconds(-1), null, [], FrozenSet<MongoId>.Empty),
            new(loggedOutGuest, "logged_out", 0, true, Level: 55, IsActiveWithinWindow: true, now.AddMinutes(-5), LastLogoutUtc: now.AddMinutes(-4), [], FrozenSet<MongoId>.Empty),
            new(uninitProfile, "fresh_wipe", 0, IsInitializedHumanPmc: false, Level: 1, IsActiveWithinWindow: true, now, null, [], FrozenSet<MongoId>.Empty),
        };

        // 1. Instant solo profile switch: Player B hits /client/match/local/start -> isolates ONLY Player B (Level 8)
        var soloSnap = RaidSnapshotProvider.ResolveFromCandidates(
            "bigmap",
            BalanceConstants.LocalRaidStartRoute,
            soloPlayerB,
            now.AddSeconds(-2),
            now,
            candidates,
            keyMaxUses);

        Assert.Single(soloSnap.ActivePlayers);
        Assert.Equal(8, soloSnap.PartyLevel);
        Assert.DoesNotContain(keyA, (IEnumerable<MongoId>)soloSnap.ActivePlayers[0].EligibleOwnedKeyIds); // 1/10 remaining is worn.

        // 2. FIKA Raid 1 (/fika/raid/create) or Raid 2+ (Headless /client/match/local/start) -> aggregates active humans only
        var fikaClients = candidates.Where(c => c.SessionId != soloPlayerA && c.SessionId != soloPlayerB).ToList();
        foreach (var (route, triggerId) in new[]
                 {
                     (BalanceConstants.FikaRaidCreateRoute, fikaHost),
                     (BalanceConstants.LocalRaidStartRoute, fikaHeadlessByCat)
                 })
        {
            var fikaSnap = RaidSnapshotProvider.ResolveFromCandidates(
                "shoreline",
                route,
                triggerId,
                now.AddSeconds(-1),
                now,
                fikaClients,
                keyMaxUses);

            Assert.Equal(2, fikaSnap.ActivePlayers.Length); // Only fikaHost (20) + fikaGuest (31); excludes both Headless, loggedOut, uninit.
            Assert.Equal(26, fikaSnap.PartyLevel); // round((20 + 31) / 2 = 25.5) -> 26

            var hostState = fikaSnap.ActivePlayers.Single(p => p.Level == 20);
            var guestState = fikaSnap.ActivePlayers.Single(p => p.Level == 31);
            Assert.Contains(keyA, (IEnumerable<MongoId>)hostState.EligibleOwnedKeyIds);
            Assert.Contains(singleUseKey, (IEnumerable<MongoId>)hostState.EligibleOwnedKeyIds); // unused 0/1
            Assert.DoesNotContain(singleUseKey, (IEnumerable<MongoId>)guestState.EligibleOwnedKeyIds); // used 1/1
        }
    }

    [Theory]
    [InlineData(0, 0, true)]    // Unlimited-use keycard
    [InlineData(1, 0, true)]    // Unused 1/1 consumable key
    [InlineData(1, 1, false)]   // Consumed 1/1 key
    [InlineData(2, 0, true)]    // Fresh 2/2 key (2 > min(2, 1))
    [InlineData(2, 1, false)]   // Worn 1/2 key (1 <= 1) -> spared.
    [InlineData(40, 37, true)]  // 3/40 remaining (> 2) -> eligible
    [InlineData(40, 38, false)] // 2/40 remaining (<= 2) -> spared.
    public void IsEligibleOwnedKey_ShouldEnforceExactDurabilityAndWornKeyBuffer(int maxUses, int used, bool expected)
    {
        Assert.Equal(expected, RaidSnapshotProvider.IsEligibleOwnedKey(maxUses, used));
    }

    [Fact]
    public void LevelProgressionFeature_ShouldInterpolateMonotonicallyAcrossTiers()
    {
        var settings = ConfigLoader.Resolve(new KeysInLootConfig { Preset = "Balanced" }); // min=1, full=22, max=42
        KeyDescriptor MakeKey(KeyKind kind, KeyRarity rarity) => new(
            new MongoId(), "Test", kind, rarity, 40, true, false, false,
            FrozenSet<string>.Empty, FrozenSet<MongoId>.Empty);

        var commonKey = MakeKey(KeyKind.Key, KeyRarity.Common);
        var rareKey = MakeKey(KeyKind.Key, KeyRarity.Rare);
        var superRareKey = MakeKey(KeyKind.Key, KeyRarity.SuperRare);
        var ultraRareKey = MakeKey(KeyKind.Key, KeyRarity.UltraRare);
        var superCard = MakeKey(KeyKind.Keycard, KeyRarity.SuperRare);
        var ultraRareCard = MakeKey(KeyKind.Keycard, KeyRarity.UltraRare);

        int[] levels = [1, 10, 22, 32, 42, 60];
        foreach (var k in new[] { commonKey, rareKey, superRareKey, ultraRareKey, superCard, ultraRareCard })
        {
            double prev = -1.0;
            foreach (int lvl in levels)
            {
                double val = LevelProgressionFeature.EvaluateCurve(k, lvl, settings);
                Assert.True(val >= prev - 1e-12, $"Non-monotonic curve on {k.Kind}/{k.Rarity} at L{lvl}");
                prev = val;
            }
        }

        Assert.Equal(1.0, LevelProgressionFeature.EvaluateCurve(commonKey, 1, settings));
        Assert.Equal(0.60, LevelProgressionFeature.EvaluateCurve(rareKey, 1, settings), precision: 6);
        Assert.Equal(1.0, LevelProgressionFeature.EvaluateCurve(rareKey, 22, settings), precision: 6);
        Assert.Equal(1.0, LevelProgressionFeature.EvaluateCurve(rareKey, 42, settings), precision: 6); // Rare caps at 1.0 above fullLevel

        Assert.Equal(0.12, LevelProgressionFeature.EvaluateCurve(ultraRareKey, 1, settings), precision: 6);
        Assert.Equal(1.0, LevelProgressionFeature.EvaluateCurve(ultraRareKey, 22, settings), precision: 6);
        Assert.Equal(1.25, LevelProgressionFeature.EvaluateCurve(ultraRareKey, 42, settings), precision: 6);
        Assert.Equal(1.25, LevelProgressionFeature.EvaluateCurve(ultraRareCard, 60, settings), precision: 6);
    }

    [Fact]
    public async Task OwnedDampening_And_ActiveQuestBoost_ShouldRespectSquadIntersectionMultiKeyQuestsAndStackCap()
    {
        var snapshot = SptDatabaseLoader.LoadSyntheticFixture();
        var ctx = await ContainerLootSimulator.ExecuteModInMemoryAsync(snapshot, "Balanced");

        // Find a multi-key quest from the curated catalog (e.g. The Cult Part 2 / Spa Tour Part 4)
        var multiQuestGroup = ctx.KeyCatalog.Keys
            .SelectMany(k => k.QuestIds.Select(qid => (QuestId: qid, Key: k)))
            .GroupBy(x => x.QuestId)
            .First(g => g.Count() >= 2);

        MongoId questId = multiQuestGroup.Key;
        KeyDescriptor key1 = multiQuestGroup.ElementAt(0).Key;
        KeyDescriptor key2 = multiQuestGroup.ElementAt(1).Key;

        var questFeature = new ActiveQuestBoostFeature();
        var dampFeature = new OwnedKeyDampeningFeature();
        var settings = ctx.ConfigProvider.Settings;
        var target = new LootTarget(IsLooseLoot: false, ContainerFamily.Jacket);

        // Solo player has quest Started and ALREADY owns key1, but NOT key2 -> ONLY key2 gets 3.0x boost.
        var soloSnap = new RaidSnapshot(
            "shoreline",
            22,
            [new PlayerRaidState(22, FrozenSet.Create(questId), FrozenSet.Create(key1.Id))]);

        Assert.Equal(1.0, questFeature.Evaluate(key1, target, soloSnap, settings));
        Assert.Equal(3.0, questFeature.Evaluate(key2, target, soloSnap, settings));

        // FIKA co-op: Host owns standard key, Guest does NOT -> OwnedKeyDampening stays 1.0x until BOTH own it.
        KeyDescriptor standardKey = ctx.KeyCatalog.Keys.First(k => k.MaxUses > 10 && !k.ExemptFromDampening && k.Kind == KeyKind.Key);
        var fikaPartialOwn = new RaidSnapshot(
            "bigmap",
            22,
            [
                new PlayerRaidState(22, FrozenSet<MongoId>.Empty, FrozenSet.Create(standardKey.Id)),
                new PlayerRaidState(22, FrozenSet<MongoId>.Empty, FrozenSet<MongoId>.Empty)
            ]);
        var fikaAllOwn = new RaidSnapshot(
            "bigmap",
            22,
            [
                new PlayerRaidState(22, FrozenSet<MongoId>.Empty, FrozenSet.Create(standardKey.Id)),
                new PlayerRaidState(22, FrozenSet<MongoId>.Empty, FrozenSet.Create(standardKey.Id))
            ]);

        Assert.Equal(1.0, dampFeature.Evaluate(standardKey, target, fikaPartialOwn, settings));
        Assert.Equal(0.65, dampFeature.Evaluate(standardKey, target, fikaAllOwn, settings));

        // Marked / Keycard / 1-use keys remain at 1.0x even when all squadmates own them
        foreach (KeyDescriptor exemptKey in ctx.KeyCatalog.Keys.Where(k => k.MaxUses == 1 || k.Kind == KeyKind.Keycard || k.ExemptFromDampening))
        {
            var snapOwn = new RaidSnapshot(
                "bigmap",
                22,
                [new PlayerRaidState(22, FrozenSet<MongoId>.Empty, FrozenSet.Create(exemptKey.Id))]);
            Assert.Equal(1.0, dampFeature.Evaluate(exemptKey, target, snapOwn, settings));
        }

        // Verify MaxCombinedKeyMultiplier clamps extreme custom QuestBoost * LevelMult <= 15.0
        var highBoostSettings = ConfigLoader.Resolve(new KeysInLootConfig
        {
            Preset = "Balanced",
            QuestKeyBoostMultiplier = 50.0,
            MaxCombinedKeyMultiplier = 15.0
        });
        double clampedLoose = ctx.WeightPipeline.EvaluateLooseMultiplier(
            key2,
            new RaidSnapshot("shoreline", 42, [new PlayerRaidState(42, FrozenSet.Create(questId), FrozenSet<MongoId>.Empty)]),
            highBoostSettings);
        Assert.Equal(15.0, clampedLoose, precision: 6);
    }

    [Fact]
    public async Task RealRaidSnapshotCapture_ShouldHandleNonEmptyRouteBodies_SoloIsolation_FikaHeadlessFallthrough_Logout_AndLiveMaxUses()
    {
        var key40 = new MongoId("5780cf7f2459777de4559322");
        var key1 = new MongoId("593962ca86f774068014d9af");
        var cyclicItem = new MongoId("aaaaaaaaaaaaaaaaaaaaaaaa");
        var questA = new MongoId("59674cd986f7744ab26e32f2");

        var templateTable = CreateKeyTemplateTable(
            (key40, BalanceConstants.KeyMechanicalBaseclassId, 40),
            (key1, BalanceConstants.KeyMechanicalBaseclassId, 1));
        // Add a cyclic non-key node and abstract baseclass entries to prove TemplateTraversal guards them
        templateTable.Items[cyclicItem] = new TemplateItem
        {
            Id = cyclicItem,
            Parent = cyclicItem,
            Type = "Item",
            Properties = new TemplateItemProperties { MaximumNumberOfUsage = 10 }
        };

        var soloId = new MongoId("111111111111111111111111");
        var hostId = new MongoId("222222222222222222222222");
        var guestId = new MongoId("333333333333333333333333");
        var headlessByCatId = new MongoId("444444444444444444444444");
        var headlessByNameId = new MongoId("555555555555555555555555");
        var loggedOutId = new MongoId("666666666666666666666666");
        var inactiveId = new MongoId("777777777777777777777777");
        var invalidProfileId = new MongoId("888888888888888888888888");

        DateTimeOffset nowUtc = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        DateTimeOffset clockUtc = nowUtc;

        var saveServer = CreateSaveServerWithProfiles(new Dictionary<MongoId, SptProfile>
        {
            [soloId] = CreateProfile(soloId, "solo_player", MemberCategory.Default, level: 18,
                items: [CreateKeyItem(key40, used: 35)], // 5/40 remaining -> eligible while maxUses == 40
                quests: [CreateQuestStatus(questA, QuestStatusEnum.Started)]),
            [hostId] = CreateProfile(hostId, "fika_host", MemberCategory.Default, level: 24,
                items: [CreateKeyItem(key40, used: 10), CreateKeyItem(key1, used: 0)],
                quests: [CreateQuestStatus(questA, QuestStatusEnum.Started)]),
            [guestId] = CreateProfile(guestId, "fika_guest", MemberCategory.Default, level: 35,
                items: [CreateKeyItem(key1, used: 1)], // exhausted 1/1
                quests: []),
            [headlessByCatId] = CreateProfile(headlessByCatId, "dedicated_worker", (MemberCategory)BalanceConstants.FikaHeadlessMemberCategory, level: 1,
                items: [], quests: []),
            [headlessByNameId] = CreateProfile(headlessByNameId, "headless_dedicated", MemberCategory.Default, level: 1,
                items: [], quests: []),
            [loggedOutId] = CreateProfile(loggedOutId, "logged_out_friend", MemberCategory.Default, level: 50,
                items: [], quests: []),
            [inactiveId] = CreateProfile(inactiveId, "old_session", MemberCategory.Default, level: 60,
                items: [], quests: []),
            [invalidProfileId] = CreateInvalidProfile(invalidProfileId, "corrupt")
        });

        var activityService = CreateProfileActivityService(new Dictionary<MongoId, DateTimeOffset>
        {
            [hostId] = nowUtc.AddMinutes(-2),
            [guestId] = nowUtc.AddMinutes(-3),
            [headlessByCatId] = nowUtc.AddSeconds(-5),
            [headlessByNameId] = nowUtc.AddSeconds(-5),
            [loggedOutId] = nowUtc.AddMinutes(-4),
            [inactiveId] = nowUtc.AddMinutes(-30), // outside 20-minute window
            [invalidProfileId] = nowUtc.AddMinutes(-1)
        });

        var tracker = new SessionRouteTracker(SptDatabaseLoader.CreateSptJsonUtil(), TestLoggerProxy.Create<SessionRouteTracker>());
        tracker.SetClockForTest(() => clockUtc);

        var (logger, recorder) = TestLoggerProxy.CreateRecording<RaidSnapshotProvider>();
        var provider = new RaidSnapshotProvider(saveServer, activityService, tracker, templateTable, logger);
        provider.SetClockForTest(() => clockUtc);

        // 1. Logout route via HandleStaticAsync with non-empty JSON preserves output and excludes loggedOutId
        object? logoutOut = await tracker.HandleStaticAsync(
            BalanceConstants.ClientLogoutRoute,
            "{\"reason\":\"manual\"}",
            loggedOutId,
            "{\"err\":0,\"data\":\"ok\"}",
            CancellationToken.None);
        Assert.Equal("{\"err\":0,\"data\":\"ok\"}", logoutOut);
        Assert.Equal(clockUtc, tracker.GetLastLogoutUtc(loggedOutId));

        // 2. Solo /client/match/local/start with real non-empty JSON body isolates ONLY soloId (even though soloId isn't in activeIds)
        object? soloOut = await tracker.HandleStaticAsync(
            BalanceConstants.LocalRaidStartRoute,
            "{\"location\":\"bigmap\",\"savage\":false,\"timeVariant\":\"CURR\"}",
            soloId,
            "{\"raid\":\"started\"}",
            CancellationToken.None);
        Assert.Equal("{\"raid\":\"started\"}", soloOut);

        RaidSnapshot soloSnap = provider.Capture("bigmap");
        Assert.Single(soloSnap.ActivePlayers);
        Assert.Equal(18, soloSnap.PartyLevel);
        Assert.Contains(key40, (IEnumerable<MongoId>)soloSnap.ActivePlayers[0].EligibleOwnedKeyIds);
        Assert.Contains(questA, (IEnumerable<MongoId>)soloSnap.ActivePlayers[0].StartedQuestIds);

        // 3. Live MaximumNumberOfUsage read on the SAME cached RaidSnapshotProvider:
        //    Mutating key40 maxUses 40 -> 37 drops remaining from 5 to 2 (<= 2 worn buffer -> no longer eligible)
        templateTable.Items[key40].Properties!.MaximumNumberOfUsage = 37;
        RaidSnapshot liveDurabilitySnap = provider.Capture("bigmap");
        Assert.Single(liveDurabilitySnap.ActivePlayers);
        Assert.DoesNotContain(key40, (IEnumerable<MongoId>)liveDurabilitySnap.ActivePlayers[0].EligibleOwnedKeyIds);
        templateTable.Items[key40].Properties!.MaximumNumberOfUsage = 40;

        // 4. FIKA Headless (both MemberCategory=128 and Username="headless_*") hitting /client/match/local/start
        //    must fall through to active human squad aggregation (hostId + guestId ONLY)
        foreach (MongoId headlessId in new[] { headlessByCatId, headlessByNameId })
        {
            await tracker.HandleStaticAsync(
                BalanceConstants.LocalRaidStartRoute,
                "{\"location\":\"shoreline\",\"headless\":true}",
                headlessId,
                "{}",
                CancellationToken.None);

            RaidSnapshot headlessFikaSnap = provider.Capture("shoreline");
            Assert.Equal(2, headlessFikaSnap.ActivePlayers.Length);
            Assert.Equal(30, headlessFikaSnap.PartyLevel); // round((24 + 35) / 2 = 29.5) -> 30
            Assert.Contains(headlessFikaSnap.ActivePlayers, p => p.Level == 24 && p.EligibleOwnedKeyIds.Contains(key40) && p.EligibleOwnedKeyIds.Contains(key1));
            Assert.Contains(headlessFikaSnap.ActivePlayers, p => p.Level == 35 && !p.EligibleOwnedKeyIds.Contains(key1));
        }

        // 5. FIKA /fika/raid/create with non-empty JSON body also aggregates active humans
        object? fikaOut = await tracker.HandleStaticAsync(
            BalanceConstants.FikaRaidCreateRoute,
            "{\"serverId\":\"abc123\",\"location\":\"woods\"}",
            hostId,
            "{\"created\":true}",
            CancellationToken.None);
        Assert.Equal("{\"created\":true}", fikaOut);

        RaidSnapshot fikaCreateSnap = provider.Capture("woods");
        Assert.Equal(2, fikaCreateSnap.ActivePlayers.Length);
        Assert.Equal(30, fikaCreateSnap.PartyLevel);

        // 6. Stale solo route (>30s) falls back to active squad aggregation
        tracker.RecordRouteObservation(BalanceConstants.LocalRaidStartRoute, soloId, clockUtc);
        clockUtc = clockUtc.AddSeconds(BalanceConstants.SoloRouteFreshnessWindowSeconds + 1);
        RaidSnapshot staleSnap = provider.Capture("bigmap");
        Assert.Equal(2, staleSnap.ActivePlayers.Length);
        Assert.Equal(30, staleSnap.PartyLevel);

        // 7. ResetForTest clears tracker state cleanly
        tracker.ResetForTest();
        Assert.Equal((null, null, null), tracker.GetLastRaidTrigger());
        Assert.Null(tracker.GetLastLogoutUtc(loggedOutId));
        Assert.Empty(recorder.Entries);
    }

    [Fact]
    public async Task SessionRouteTracker_And_RaidSnapshotProvider_ShouldClearLogoutOnGameStart_TruncateUnixSeconds_EvictAfter20mTtl_AndFailOpenWhenReflectionNull()
    {
        var hostId = new MongoId("111111111111111111111111");
        var guestId = new MongoId("222222222222222222222222");
        var staleGuestId = new MongoId("333333333333333333333333");
        var key40 = new MongoId("5780cf7f2459777de4559322");

        var templateTable = CreateKeyTemplateTable((key40, BalanceConstants.KeyMechanicalBaseclassId, 40));
        DateTimeOffset baseSec = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        DateTimeOffset clockUtc = baseSec.AddMilliseconds(750); // Sub-second offset

        var saveServer = CreateSaveServerWithProfiles(new Dictionary<MongoId, SptProfile>
        {
            [hostId] = CreateProfile(hostId, "host", MemberCategory.Default, level: 20, items: [], quests: []),
            [guestId] = CreateProfile(guestId, "guest", MemberCategory.Default, level: 30, items: [], quests: []),
            [staleGuestId] = CreateProfile(staleGuestId, "stale_guest", MemberCategory.Default, level: 40, items: [], quests: []),
        });

        var activityService = CreateProfileActivityService(new Dictionary<MongoId, DateTimeOffset>
        {
            [hostId] = baseSec,
            [guestId] = baseSec, // Same Unix second as logout (before sub-second truncation bug would break +1s)
        });

        var tracker = new SessionRouteTracker(SptDatabaseLoader.CreateSptJsonUtil(), TestLoggerProxy.Create<SessionRouteTracker>());
        tracker.SetClockForTest(() => clockUtc);

        var (logger, recorder) = TestLoggerProxy.CreateRecording<RaidSnapshotProvider>();
        var provider = new RaidSnapshotProvider(saveServer, activityService, tracker, templateTable, logger);
        provider.SetClockForTest(() => clockUtc);

        // 1. Sub-second logout (baseSec + 750ms) truncates to whole Unix second (baseSec)
        await tracker.HandleStaticAsync(
            BalanceConstants.ClientLogoutRoute,
            "{}",
            guestId,
            "{\"ok\":true}",
            CancellationToken.None);
        DateTimeOffset? recordedLogout = tracker.GetLastLogoutUtc(guestId);
        Assert.Equal(baseSec, recordedLogout);

        // With LastActive == baseSec (same Unix second), guest is excluded
        await tracker.HandleStaticAsync(BalanceConstants.FikaRaidCreateRoute, "{}", hostId, "{}", CancellationToken.None);
        RaidSnapshot excludedSnap = provider.Capture("shoreline");
        Assert.Single(excludedSnap.ActivePlayers);
        Assert.Equal(20, excludedSnap.PartyLevel);

        // 2. /client/game/start clears guest's logout marker immediately WITHOUT clobbering _lastRaidRoute
        object? startOut = await tracker.HandleStaticAsync(
            BalanceConstants.ClientGameStartRoute,
            "{}",
            guestId,
            "{\"started\":true}",
            CancellationToken.None);
        Assert.Equal("{\"started\":true}", startOut);
        Assert.Null(tracker.GetLastLogoutUtc(guestId));
        Assert.Equal(BalanceConstants.FikaRaidCreateRoute, tracker.GetLastRaidTrigger().Route);
        Assert.Equal(hostId, tracker.GetLastRaidTrigger().SessionId);

        RaidSnapshot rejoinedSnap = provider.Capture("shoreline");
        Assert.Equal(2, rejoinedSnap.ActivePlayers.Length);
        Assert.Equal(25, rejoinedSnap.PartyLevel);

        // 3. 20-minute TTL eviction removes stale logout markers automatically
        tracker.RecordRouteObservation(BalanceConstants.ClientLogoutRoute, staleGuestId, baseSec);
        Assert.Equal(1, tracker.TrackedLogoutCountForTest);

        clockUtc = baseSec.AddMinutes(BalanceConstants.FikaActiveProfileWindowMinutes);
        Assert.Equal(baseSec, tracker.GetLastLogoutUtc(staleGuestId));

        clockUtc = baseSec.AddMinutes(BalanceConstants.FikaActiveProfileWindowMinutes).AddSeconds(1);
        Assert.Null(tracker.GetLastLogoutUtc(staleGuestId));
        Assert.Equal(0, tracker.TrackedLogoutCountForTest);

        // Also verify Record() evicts unrelated expired entries
        DateTimeOffset t2 = clockUtc;
        tracker.RecordRouteObservation(BalanceConstants.ClientLogoutRoute, staleGuestId, t2);
        Assert.Equal(1, tracker.TrackedLogoutCountForTest);
        clockUtc = t2.AddMinutes(BalanceConstants.FikaActiveProfileWindowMinutes).AddSeconds(5);
        tracker.RecordRouteObservation(BalanceConstants.FikaRaidCreateRoute, hostId, clockUtc);
        Assert.Equal(0, tracker.TrackedLogoutCountForTest);

        // 4. Whole-Unix-second comparison in IsEligibleHumanCandidate:
        //    logout at baseSec + 900ms vs active at baseSec + 1s -> 1s > 0s => eligible.
        var subSecCandidate = new CandidateProfileSnapshot(
            SessionId: guestId,
            Username: "guest",
            MemberCategory: 0,
            IsInitializedHumanPmc: true,
            Level: 30,
            IsActiveWithinWindow: true,
            LastActiveUtc: baseSec.AddSeconds(1),
            LastLogoutUtc: baseSec.AddMilliseconds(900),
            InventoryItems: [],
            StartedQuestIds: FrozenSet<MongoId>.Empty);
        Assert.True(RaidSnapshotProvider.IsEligibleHumanCandidate(subSecCandidate));

        // 5. Reflection-null fail-open: solo raids skip activity-map reflection completely (zero warnings),
        //    while multi-profile FIKA raids fail open so guests are never permanently excluded and warn once in plain English.
        provider.SetActivityMapReaderForTest(static _ => null);
        await tracker.HandleStaticAsync(BalanceConstants.LocalRaidStartRoute, "{}", guestId, "{}", CancellationToken.None);
        RaidSnapshot soloNoWarnSnap = provider.Capture("bigmap");
        Assert.Single(soloNoWarnSnap.ActivePlayers);
        Assert.Equal(30, soloNoWarnSnap.PartyLevel);
        Assert.Empty(recorder.Entries);

        clockUtc = baseSec.AddSeconds(5);
        tracker.RecordRouteObservation(BalanceConstants.ClientLogoutRoute, guestId, clockUtc);
        Assert.NotNull(tracker.GetLastLogoutUtc(guestId));
        await tracker.HandleStaticAsync(BalanceConstants.FikaRaidCreateRoute, "{}", hostId, "{}", CancellationToken.None);

        RaidSnapshot failOpenSnap1 = provider.Capture("shoreline");
        RaidSnapshot failOpenSnap2 = provider.Capture("shoreline");

        Assert.Equal(2, failOpenSnap1.ActivePlayers.Length);
        Assert.Equal(25, failOpenSnap1.PartyLevel);
        Assert.Equal(2, failOpenSnap2.ActivePlayers.Length);
        var fikaWarn = Assert.Single(recorder.Entries, static e => e.Level == "Warning");
        Assert.Contains("FIKA co-op", fikaWarn.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("_activeProfiles", fikaWarn.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SessionRouteTracker_And_RaidSnapshotProvider_ShouldGuardPlayerHostedFikaLocalStart_AndRestoreSoloAfterLaunchCancelOrExpiry()
    {
        var hostId = new MongoId("111111111111111111111111");
        var guestId = new MongoId("222222222222222222222222");
        var soloOtherId = new MongoId("333333333333333333333333");
        var headlessId = new MongoId("444444444444444444444444");
        var key40 = new MongoId("5780cf7f2459777de4559322");

        var templateTable = CreateKeyTemplateTable((key40, BalanceConstants.KeyMechanicalBaseclassId, 40));
        DateTimeOffset baseUtc = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        DateTimeOffset clockUtc = baseUtc;

        var saveServer = CreateSaveServerWithProfiles(new Dictionary<MongoId, SptProfile>
        {
            [hostId] = CreateProfile(hostId, "player_host", MemberCategory.Default, level: 20, items: [CreateKeyItem(key40, used: 0)], quests: []),
            [guestId] = CreateProfile(guestId, "coop_guest", MemberCategory.Default, level: 32, items: [], quests: []),
            [soloOtherId] = CreateProfile(soloOtherId, "other_solo", MemberCategory.Default, level: 12, items: [], quests: []),
            [headlessId] = CreateProfile(headlessId, "headless_1", (MemberCategory)BalanceConstants.FikaHeadlessMemberCategory, level: 1, items: [], quests: []),
        });

        var activityService = CreateProfileActivityService(new Dictionary<MongoId, DateTimeOffset>
        {
            [hostId] = baseUtc.AddMinutes(-1),
            [guestId] = baseUtc.AddMinutes(-2),
            [headlessId] = baseUtc.AddSeconds(-5),
        });

        var tracker = new SessionRouteTracker(SptDatabaseLoader.CreateSptJsonUtil(), TestLoggerProxy.Create<SessionRouteTracker>());
        tracker.SetClockForTest(() => clockUtc);
        var provider = new RaidSnapshotProvider(saveServer, activityService, tracker, templateTable, TestLoggerProxy.Create<RaidSnapshotProvider>());
        provider.SetClockForTest(() => clockUtc);

        // 1. Player-hosted FIKA: host hits /fika/raid/create, an unrelated solo player runs a solo raid while host waits 45s in lobby,
        //    and then host hits /client/match/local/start -> host raid MUST stay FIKA co-op across both StaticLoot & LooseLoot captures.
        await tracker.HandleStaticAsync(BalanceConstants.FikaRaidCreateRoute, "{}", hostId, "{}", CancellationToken.None);

        clockUtc = baseUtc.AddSeconds(10);
        await tracker.HandleStaticAsync(BalanceConstants.LocalRaidStartRoute, "{}", soloOtherId, "{}", CancellationToken.None);
        RaidSnapshot interleavedSoloSnap = provider.Capture("factory4_day");
        Assert.Single(interleavedSoloSnap.ActivePlayers);
        Assert.Equal(12, interleavedSoloSnap.PartyLevel);

        clockUtc = baseUtc.AddSeconds(45); // > 30s SoloRouteFreshnessWindowSeconds lobby wait
        await tracker.HandleStaticAsync(BalanceConstants.LocalRaidStartRoute, "{}", hostId, "{}", CancellationToken.None);
        Assert.Equal(BalanceConstants.FikaRaidCreateRoute, tracker.GetLastRaidTrigger().Route);

        RaidSnapshot staticCapture = provider.Capture("bigmap");
        RaidSnapshot looseCapture = provider.Capture("bigmap");
        Assert.Equal(2, staticCapture.ActivePlayers.Length);
        Assert.Equal(26, staticCapture.PartyLevel); // round((20 + 32) / 2) = 26
        Assert.Equal(2, looseCapture.ActivePlayers.Length);
        Assert.Equal(26, looseCapture.PartyLevel);

        // 2. Subsequent Solo raid by the same host (without /fika/raid/create) isolates ONLY hostId even while guestId is active.
        clockUtc = baseUtc.AddSeconds(90);
        await tracker.HandleStaticAsync(BalanceConstants.LocalRaidStartRoute, "{}", hostId, "{}", CancellationToken.None);
        Assert.Equal(BalanceConstants.LocalRaidStartRoute, tracker.GetLastRaidTrigger().Route);
        RaidSnapshot hostSoloSnap = provider.Capture("woods");
        Assert.Single(hostSoloSnap.ActivePlayers);
        Assert.Equal(20, hostSoloSnap.PartyLevel);

        // 3. Cancelled lobby via /client/game/start or /client/game/logout clears pending FIKA launch so next local/start is Solo.
        foreach (string cancelRoute in new[] { BalanceConstants.ClientGameStartRoute, BalanceConstants.ClientLogoutRoute })
        {
            clockUtc = clockUtc.AddSeconds(5);
            await tracker.HandleStaticAsync(BalanceConstants.FikaRaidCreateRoute, "{}", hostId, "{}", CancellationToken.None);
            clockUtc = clockUtc.AddSeconds(2);
            await tracker.HandleStaticAsync(cancelRoute, "{}", hostId, "{}", CancellationToken.None);
            clockUtc = clockUtc.AddSeconds(2);
            await tracker.HandleStaticAsync(BalanceConstants.LocalRaidStartRoute, "{}", hostId, "{}", CancellationToken.None);

            RaidSnapshot afterCancelSnap = provider.Capture("customs");
            Assert.Single(afterCancelSnap.ActivePlayers);
            Assert.Equal(20, afterCancelSnap.PartyLevel);
        }

        // 4. Expired (>20m) unstarted /fika/raid/create does not swallow a later Solo /client/match/local/start.
        DateTimeOffset staleCreateUtc = clockUtc.AddSeconds(5);
        tracker.RecordRouteObservation(BalanceConstants.FikaRaidCreateRoute, hostId, staleCreateUtc);
        clockUtc = staleCreateUtc.AddMinutes(BalanceConstants.FikaActiveProfileWindowMinutes).AddSeconds(1);
        await tracker.HandleStaticAsync(BalanceConstants.LocalRaidStartRoute, "{}", hostId, "{}", CancellationToken.None);
        Assert.Equal(BalanceConstants.LocalRaidStartRoute, tracker.GetLastRaidTrigger().Route);

        // 5. Server-hosted Headless FIKA (requester /fika/raid/create -> Headless /client/match/local/start) still aggregates humans.
        clockUtc = baseUtc.AddMinutes(3);
        await tracker.HandleStaticAsync(BalanceConstants.FikaRaidCreateRoute, "{}", hostId, "{}", CancellationToken.None);
        clockUtc = clockUtc.AddSeconds(2);
        await tracker.HandleStaticAsync(BalanceConstants.LocalRaidStartRoute, "{}", headlessId, "{}", CancellationToken.None);
        RaidSnapshot serverHostedSnap = provider.Capture("shoreline");
        Assert.Equal(2, serverHostedSnap.ActivePlayers.Length);
        Assert.Equal(26, serverHostedSnap.PartyLevel);
    }

    [Fact]
    public async Task PlayerHostedFika_ShouldKeepSquadModeAcrossGuestJoinsAndMultiMapTransits_WhileKeepingSoloTransitsIsolatedAndRestoringSoloOnEnd()
    {
        var hostId = new MongoId("111111111111111111111111");
        var guest1Id = new MongoId("222222222222222222222222");
        var guest2Id = new MongoId("333333333333333333333333");
        var soloOtherId = new MongoId("444444444444444444444444");
        var key40 = new MongoId("5780cf7f2459777de4559322");

        var templateTable = CreateKeyTemplateTable((key40, BalanceConstants.KeyMechanicalBaseclassId, 40));
        DateTimeOffset baseUtc = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        DateTimeOffset clockUtc = baseUtc;

        var saveServer = CreateSaveServerWithProfiles(new Dictionary<MongoId, SptProfile>
        {
            [hostId] = CreateProfile(hostId, "player_host", MemberCategory.Default, level: 20, items: [CreateKeyItem(key40, used: 0)], quests: []),
            [guest1Id] = CreateProfile(guest1Id, "coop_guest_1", MemberCategory.Default, level: 32, items: [], quests: []),
            [guest2Id] = CreateProfile(guest2Id, "coop_guest_2", MemberCategory.Default, level: 38, items: [], quests: []),
            [soloOtherId] = CreateProfile(soloOtherId, "pure_solo", MemberCategory.Default, level: 12, items: [], quests: []),
        });

        var activityService = CreateProfileActivityService(new Dictionary<MongoId, DateTimeOffset>
        {
            [hostId] = baseUtc,
            [guest1Id] = baseUtc,
            [guest2Id] = baseUtc,
        });

        void RefreshSquadActivity(DateTimeOffset atUtc, params MongoId[] ids)
        {
            var field = typeof(ProfileActivityService).GetField("_activeProfiles", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var map = (ConcurrentDictionary<MongoId, ProfileActivityData>)field.GetValue(activityService)!;
            long ts = atUtc.ToUnixTimeSeconds();
            foreach (MongoId id in ids)
            {
                map[id] = new ProfileActivityData { ClientStartedTimestamp = baseUtc.ToUnixTimeSeconds(), LastActive = ts };
            }
        }

        var tracker = new SessionRouteTracker(SptDatabaseLoader.CreateSptJsonUtil(), TestLoggerProxy.Create<SessionRouteTracker>());
        tracker.SetClockForTest(() => clockUtc);
        var provider = new RaidSnapshotProvider(saveServer, activityService, tracker, templateTable, TestLoggerProxy.Create<RaidSnapshotProvider>());
        provider.SetClockForTest(() => clockUtc);

        // 1. Raid 1: Host creates FIKA match (/fika/raid/create -> MatchService.CreateMatch generates Raid 1 loot),
        //    Host launches local game (/client/match/local/start), and Guests join via /fika/raid/join + /client/match/local/start
        //    (plus explicit sptSkipLootGeneration: true). None of the guest joins may flip the server into Solo mode.
        await tracker.HandleStaticAsync(
            "/fika/raid/create",
            $$$"""{"serverId":"{{{hostId}}}","settings":{"location":"bigmap"}}""",
            hostId,
            """{"success":true}""",
            CancellationToken.None);
        RaidSnapshot raid1CreateSnap = provider.Capture("bigmap");
        Assert.Equal(3, raid1CreateSnap.ActivePlayers.Length);
        Assert.Equal(30, raid1CreateSnap.PartyLevel); // (20 + 32 + 38) / 3 = 30

        clockUtc = baseUtc.AddSeconds(15);
        await tracker.HandleStaticAsync(
            "/client/match/local/start",
            """{"location":"bigmap","mode":"offline","playerSide":"Pmc","transitionType":0}""",
            hostId,
            "{}",
            CancellationToken.None);
        Assert.Equal(3, provider.Capture("bigmap").ActivePlayers.Length);

        clockUtc = baseUtc.AddSeconds(18);
        await tracker.HandleStaticAsync(
            "/fika/raid/join",
            $$$"""{"serverId":"{{{hostId}}}","profileId":"{{{guest1Id}}}"}""",
            guest1Id,
            "{}",
            CancellationToken.None);
        await tracker.HandleStaticAsync(
            "/client/match/local/start",
            """{"location":"bigmap","mode":"offline","playerSide":"Pmc","transitionType":0}""",
            guest1Id,
            "{}",
            CancellationToken.None);
        Assert.Equal(3, provider.Capture("bigmap").ActivePlayers.Length);

        await tracker.HandleStaticAsync(
            "/client/match/local/start",
            """{"location":"bigmap","sptSkipLootGeneration":true}""",
            guest2Id,
            "{}",
            CancellationToken.None);
        Assert.Equal(3, provider.Capture("bigmap").ActivePlayers.Length);

        // 2. Raid 2 (Player-Host Transit after 35 minutes > 20m lobby TTL):
        //    No second /fika/raid/create occurs; StartLocalRaidOverride increments match.Raids (1 -> 2) on Host's /client/match/local/start.
        clockUtc = baseUtc.AddMinutes(35);
        RefreshSquadActivity(clockUtc, hostId, guest1Id, guest2Id);

        await tracker.HandleStaticAsync(
            "/client/match/local/end",
            """{"results":{"result":5},"locationTransit":{"location":"rezervbase"}}""",
            hostId,
            "{}",
            CancellationToken.None);
        clockUtc = clockUtc.AddSeconds(4);
        await tracker.HandleStaticAsync(
            "/client/match/local/start",
            """{"location":"rezervbase","playerSide":"Pmc","transitionType":"Common"}""",
            hostId,
            "{}",
            CancellationToken.None);

        RaidSnapshot transit2Static = provider.Capture("rezervbase");
        RaidSnapshot transit2Loose = provider.Capture("rezervbase");
        Assert.Equal(3, transit2Static.ActivePlayers.Length);
        Assert.Equal(30, transit2Static.PartyLevel);
        Assert.Equal(3, transit2Loose.ActivePlayers.Length);

        // Guest 1 transits into Raid 2 right after Host; Guest 2 dies mid-Raid 2, sends /fika/raid/leave (profileId != serverId), and logs out.
        clockUtc = clockUtc.AddSeconds(3);
        await tracker.HandleStaticAsync(
            "/client/match/local/start",
            """{"location":"rezervbase","playerSide":"Pmc","transitionType":1}""",
            guest1Id,
            "{}",
            CancellationToken.None);
        Assert.Equal(3, provider.Capture("rezervbase").ActivePlayers.Length);

        clockUtc = clockUtc.AddMinutes(10);
        await tracker.HandleStaticAsync(
            "/fika/raid/leave",
            $$$"""{"serverId":"{{{hostId}}}","profileId":"{{{guest2Id}}}"}""",
            guest2Id,
            "{}",
            CancellationToken.None);
        await tracker.HandleStaticAsync("/client/game/logout", "{}", guest2Id, "{}", CancellationToken.None);

        // 3. Raid 3 (Chained Player-Host Transit via ProfileActivityService.LocationTransit fallback even when local/start omits transitionType):
        clockUtc = clockUtc.AddMinutes(15);
        RefreshSquadActivity(clockUtc, hostId, guest1Id);
        activityService.GetProfileActivityRaidData(hostId).LocationTransit = new SPTarkov.Server.Core.Models.Eft.Match.LocationTransit();
        await tracker.HandleStaticAsync("/client/match/local/start", """{"location":"woods"}""", hostId, "{}", CancellationToken.None);

        RaidSnapshot transit3Static = provider.Capture("woods");
        RaidSnapshot transit3Loose = provider.Capture("woods");
        activityService.GetProfileActivityRaidData(hostId).LocationTransit = null; // Mirrors StartLocalRaidOverride.cs:208 post-loot cleanup
        Assert.Equal(2, transit3Static.ActivePlayers.Length); // Host (20) + Guest 1 (32); Guest 2 left & logged out
        Assert.Equal(26, transit3Static.PartyLevel);
        Assert.Equal(2, transit3Loose.ActivePlayers.Length);

        // 4. Pure Solo Transit (never called /fika/raid/create) MUST remain isolated to soloOtherId:
        clockUtc = clockUtc.AddSeconds(10);
        RefreshSquadActivity(clockUtc, hostId, guest1Id, soloOtherId);
        await tracker.HandleStaticAsync("/client/match/local/start", """{"location":"bigmap"}""", soloOtherId, "{}", CancellationToken.None);
        Assert.Single(provider.Capture("bigmap").ActivePlayers);
        Assert.Equal(12, provider.Capture("bigmap").PartyLevel);

        clockUtc = clockUtc.AddMinutes(12);
        RefreshSquadActivity(clockUtc, hostId, guest1Id, soloOtherId);
        await tracker.HandleStaticAsync(
            "/client/match/local/end",
            """{"results":{"result":"Transit"},"locationTransit":{"location":"factory4_day"}}""",
            soloOtherId,
            "{}",
            CancellationToken.None);
        clockUtc = clockUtc.AddSeconds(3);
        await tracker.HandleStaticAsync(
            "/client/match/local/start",
            """{"location":"factory4_day","transitionType":"Common"}""",
            soloOtherId,
            "{}",
            CancellationToken.None);
        RaidSnapshot soloTransitSnap = provider.Capture("factory4_day");
        Assert.Single(soloTransitSnap.ActivePlayers);
        Assert.Equal(12, soloTransitSnap.PartyLevel);

        // 5. Host ends the FIKA match via /fika/raid/leave (serverId == profileId) + non-transit /client/match/local/end -> next Host raid is Solo:
        clockUtc = clockUtc.AddMinutes(5);
        RefreshSquadActivity(clockUtc, hostId, guest1Id);
        await tracker.HandleStaticAsync(
            "/client/match/local/end",
            """{"results":{"result":0},"locationTransit":null}""",
            hostId,
            "{}",
            CancellationToken.None);
        await tracker.HandleStaticAsync(
            "/fika/raid/leave",
            $$$"""{"serverId":"{{{hostId}}}","profileId":"{{{hostId}}}"}""",
            hostId,
            "{}",
            CancellationToken.None);

        clockUtc = clockUtc.AddSeconds(20);
        await tracker.HandleStaticAsync("/client/match/local/start", """{"location":"shoreline"}""", hostId, "{}", CancellationToken.None);
        RaidSnapshot hostPostLeaveSolo = provider.Capture("shoreline");
        Assert.Single(hostPostLeaveSolo.ActivePlayers);
        Assert.Equal(20, hostPostLeaveSolo.PartyLevel);
    }

    [Fact]
    public async Task FikaRaidLeave_ShouldRespectTargetOwnership_HandleNonMongoServerIds_AndEvictAfterMaxHours()
    {
        var hostId = new MongoId("11111111111111111111aaaa");
        var guestId = new MongoId("22222222222222222222bbbb");
        var guest2Id = new MongoId("33333333333333333333cccc");
        var key40 = new MongoId("5780cf7f2459777de4559322");

        var templateTable = CreateKeyTemplateTable((key40, BalanceConstants.KeyMechanicalBaseclassId, 40));
        DateTimeOffset baseUtc = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        DateTimeOffset clockUtc = baseUtc;

        var saveServer = CreateSaveServerWithProfiles(new Dictionary<MongoId, SptProfile>
        {
            [hostId] = CreateProfile(hostId, "host_user", MemberCategory.Default, level: 20, items: [], quests: []),
            [guestId] = CreateProfile(guestId, "guest_user_1", MemberCategory.Default, level: 30, items: [], quests: []),
            [guest2Id] = CreateProfile(guest2Id, "guest_user_2", MemberCategory.Default, level: 40, items: [], quests: []),
        });

        var activityService = CreateProfileActivityService(new Dictionary<MongoId, DateTimeOffset>
        {
            [hostId] = baseUtc,
            [guestId] = baseUtc,
            [guest2Id] = baseUtc,
        });

        void RefreshActivity(DateTimeOffset atUtc, params MongoId[] ids)
        {
            var field = typeof(ProfileActivityService).GetField("_activeProfiles", BindingFlags.NonPublic | BindingFlags.Instance)!;
            var map = (ConcurrentDictionary<MongoId, ProfileActivityData>)field.GetValue(activityService)!;
            long ts = atUtc.ToUnixTimeSeconds();
            foreach (MongoId id in ids)
            {
                map[id] = new ProfileActivityData { ClientStartedTimestamp = baseUtc.ToUnixTimeSeconds(), LastActive = ts };
            }
        }

        var tracker = new SessionRouteTracker(SptDatabaseLoader.CreateSptJsonUtil(), TestLoggerProxy.Create<SessionRouteTracker>());
        tracker.SetClockForTest(() => clockUtc);
        var provider = new RaidSnapshotProvider(saveServer, activityService, tracker, templateTable, TestLoggerProxy.Create<RaidSnapshotProvider>());
        provider.SetClockForTest(() => clockUtc);

        // 1. Host creates match; Guest 1 leaves with serverId present and profileId omitted -> MUST NOT wipe Host's active FIKA match.
        await tracker.HandleStaticAsync("/fika/raid/create", $$$"""{"serverId":"{{{hostId}}}"}""", hostId, "{}", CancellationToken.None);
        await tracker.HandleStaticAsync("/fika/raid/join", $$$"""{"serverId":"{{{hostId}}}","profileId":"{{{guestId}}}"}""", guestId, "{}", CancellationToken.None);
        await tracker.HandleStaticAsync("/fika/raid/join", $$$"""{"serverId":"{{{hostId}}}","profileId":"{{{guest2Id}}}"}""", guest2Id, "{}", CancellationToken.None);

        clockUtc = clockUtc.AddMinutes(5);
        await tracker.HandleStaticAsync("/fika/raid/leave", $$$"""{"serverId":"{{{hostId}}}"}""", guestId, "{}", CancellationToken.None);

        clockUtc = clockUtc.AddSeconds(10);
        await tracker.HandleStaticAsync("/client/match/local/start", """{"location":"rezervbase","transitionType":"Common"}""", hostId, "{}", CancellationToken.None);
        Assert.Equal(3, provider.Capture("rezervbase").ActivePlayers.Length);

        // 2. Host kicks Guest 2 via /fika/raid/leave (sessionId = hostId, profileId = guest2Id) -> MUST NOT wipe Host's active FIKA match.
        clockUtc = clockUtc.AddMinutes(2);
        await tracker.HandleStaticAsync(
            "/fika/raid/leave",
            $$$"""{"serverId":"{{{hostId}}}","profileId":"{{{guest2Id}}}"}""",
            hostId,
            "{}",
            CancellationToken.None);

        clockUtc = clockUtc.AddSeconds(5);
        await tracker.HandleStaticAsync("/client/match/local/start", """{"location":"woods","transitionType":"Common"}""", hostId, "{}", CancellationToken.None);
        Assert.Equal(3, provider.Capture("woods").ActivePlayers.Length);

        // 3. Non-MongoId serverId (e.g. GUID/slug): guest leave preserves host; host leave clears both host and remaining guest.
        const string nonMongoServerId = "fika-match-guid-01";
        clockUtc = clockUtc.AddMinutes(2);
        await tracker.HandleStaticAsync("/fika/raid/create", $$$"""{"serverId":"{{{nonMongoServerId}}}"}""", hostId, "{}", CancellationToken.None);
        await tracker.HandleStaticAsync("/fika/raid/join", $$$"""{"serverId":"{{{nonMongoServerId}}}"}""", guestId, "{}", CancellationToken.None);
        await tracker.HandleStaticAsync("/fika/raid/join", $$$"""{"serverId":"{{{nonMongoServerId}}}"}""", guest2Id, "{}", CancellationToken.None);

        clockUtc = clockUtc.AddMinutes(1);
        await tracker.HandleStaticAsync("/fika/raid/leave", $$$"""{"serverId":"{{{nonMongoServerId}}}"}""", guestId, "{}", CancellationToken.None);
        await tracker.HandleStaticAsync("/client/match/local/start", """{"location":"customs","transitionType":"Common"}""", hostId, "{}", CancellationToken.None);
        Assert.Equal(3, provider.Capture("customs").ActivePlayers.Length);

        // Host leaves the non-MongoId server -> clears host AND guest2 so both drop cleanly back to solo!
        clockUtc = clockUtc.AddMinutes(1);
        await tracker.HandleStaticAsync("/fika/raid/leave", $$$"""{"serverId":"{{{nonMongoServerId}}}"}""", hostId, "{}", CancellationToken.None);
        clockUtc = clockUtc.AddSeconds(5);
        await tracker.HandleStaticAsync("/client/match/local/start", """{"location":"shoreline","transitionType":"Common"}""", guest2Id, "{}", CancellationToken.None);
        RaidSnapshot guest2SoloSnap = provider.Capture("shoreline");
        Assert.Single(guest2SoloSnap.ActivePlayers);
        Assert.Equal(40, guest2SoloSnap.PartyLevel);

        // 4. Abnormal disconnect without leave: active FIKA match expires after FikaActiveMatchMaxHours (6h).
        clockUtc = clockUtc.AddMinutes(1);
        RefreshActivity(clockUtc, hostId, guestId, guest2Id);
        await tracker.HandleStaticAsync("/fika/raid/create", $$$"""{"serverId":"{{{hostId}}}"}""", hostId, "{}", CancellationToken.None);

        clockUtc = clockUtc.AddHours(BalanceConstants.FikaActiveMatchMaxHours).AddMinutes(1);
        RefreshActivity(clockUtc, hostId, guestId, guest2Id);
        await tracker.HandleStaticAsync("/client/match/local/start", """{"location":"lighthouse","transitionType":"Common"}""", hostId, "{}", CancellationToken.None);
        RaidSnapshot postExpirySolo = provider.Capture("lighthouse");
        Assert.Single(postExpirySolo.ActivePlayers);
        Assert.Equal(20, postExpirySolo.PartyLevel);
    }

    [Fact]
    public async Task FikaGuestJoin_ShouldNotCancelAnotherSessionsPendingDemotedTransit_AndNegativeClockSkewShouldNotTriggerSolo()
    {
        var hostId = new MongoId("11111111111111111111dddd");
        var guestId = new MongoId("22222222222222222222eeee");
        var key40 = new MongoId("5780cf7f2459777de4559322");

        var templateTable = CreateKeyTemplateTable((key40, BalanceConstants.KeyMechanicalBaseclassId, 40));
        DateTimeOffset baseUtc = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        DateTimeOffset clockUtc = baseUtc;

        var saveServer = CreateSaveServerWithProfiles(new Dictionary<MongoId, SptProfile>
        {
            [hostId] = CreateProfile(hostId, "host_user", MemberCategory.Default, level: 20, items: [], quests: []),
            [guestId] = CreateProfile(guestId, "guest_user", MemberCategory.Default, level: 34, items: [], quests: []),
        });

        var activityService = CreateProfileActivityService(new Dictionary<MongoId, DateTimeOffset>
        {
            [hostId] = baseUtc,
            [guestId] = baseUtc,
        });

        var tracker = new SessionRouteTracker(SptDatabaseLoader.CreateSptJsonUtil(), TestLoggerProxy.Create<SessionRouteTracker>());
        tracker.SetClockForTest(() => clockUtc);
        var provider = new RaidSnapshotProvider(saveServer, activityService, tracker, templateTable, TestLoggerProxy.Create<RaidSnapshotProvider>());
        provider.SetClockForTest(() => clockUtc);

        // Host creates FIKA match and launches Raid 1.
        await tracker.HandleStaticAsync("/fika/raid/create", $$$"""{"serverId":"{{{hostId}}}"}""", hostId, "{}", CancellationToken.None);
        clockUtc = clockUtc.AddSeconds(5);
        await tracker.HandleStaticAsync("/client/match/local/start", """{"location":"bigmap","transitionType":0}""", hostId, "{}", CancellationToken.None);

        // Raid 2 transit: Host calls /client/match/local/start without transitionType while SPT LocationTransit is pending
        // (creating _demotedFikaStart = (hostId, now)), then Guest hits /fika/raid/join BEFORE Host's Capture().
        clockUtc = clockUtc.AddMinutes(10);
        activityService.GetProfileActivityRaidData(hostId).LocationTransit = new SPTarkov.Server.Core.Models.Eft.Match.LocationTransit();
        await tracker.HandleStaticAsync("/client/match/local/start", """{"location":"woods"}""", hostId, "{}", CancellationToken.None);

        clockUtc = clockUtc.AddSeconds(1);
        await tracker.HandleStaticAsync("/fika/raid/join", "{}", guestId, "{}", CancellationToken.None);

        RaidSnapshot promotedTransitSnap = provider.Capture("woods");
        activityService.GetProfileActivityRaidData(hostId).LocationTransit = null;
        Assert.Equal(2, promotedTransitSnap.ActivePlayers.Length);
        Assert.Equal(27, promotedTransitSnap.PartyLevel);

        // Negative clock skew (nowUtc < routeUtc) must NOT treat a future-timestamped local/start as a fresh solo trigger.
        await tracker.HandleStaticAsync("/fika/raid/leave", $$$"""{"serverId":"{{{hostId}}}","profileId":"{{{hostId}}}"}""", hostId, "{}", CancellationToken.None);
        clockUtc = clockUtc.AddSeconds(5);
        await tracker.HandleStaticAsync("/client/match/local/start", """{"location":"customs"}""", hostId, "{}", CancellationToken.None);
        DateTimeOffset skewedEarlier = clockUtc.AddSeconds(-5);
        provider.SetClockForTest(() => skewedEarlier);
        RaidSnapshot skewedSnap = provider.Capture("customs");
        Assert.Equal(2, skewedSnap.ActivePlayers.Length);
    }

    [Theory]
    [InlineData(false)] // Concurrent Inventory.Items mutation
    [InlineData(true)]  // Concurrent Quests mutation
    public async Task RaidSnapshotProvider_Capture_ShouldIsolateConcurrentProfileListMutation_AndPreserveHealthySquadmates(bool mutateQuests)
    {
        var key40 = new MongoId("5780cf7f2459777de4559322");
        var questA = new MongoId("59674cd986f7744ab26e32f2");
        var templateTable = CreateKeyTemplateTable((key40, BalanceConstants.KeyMechanicalBaseclassId, 40));

        var healthyId = new MongoId("111111111111111111111111");
        var mutatingId = new MongoId("222222222222222222222222");

        var mutatingItems = new List<Item>(capacity: 50_004);
        var mutatingQuests = new List<QuestStatus>(capacity: 50_004);
        var fillerItem = new Item { Id = new MongoId(), Template = new MongoId("5449016a4bdc2d6f028b456f") };
        var fillerQuest = CreateQuestStatus(new MongoId(), QuestStatusEnum.AvailableForStart);
        if (mutateQuests)
        {
            for (int i = 0; i < 50_000; i++)
            {
                mutatingQuests.Add(fillerQuest);
            }
        }
        else
        {
            for (int i = 0; i < 50_000; i++)
            {
                mutatingItems.Add(fillerItem);
            }
        }

        var saveServer = CreateSaveServerWithProfiles(new Dictionary<MongoId, SptProfile>
        {
            [healthyId] = CreateProfile(healthyId, "healthy_mate", MemberCategory.Default, level: 28,
                items: [CreateKeyItem(key40, used: 5)],
                quests: [CreateQuestStatus(questA, QuestStatusEnum.Started)]),
            [mutatingId] = CreateProfile(mutatingId, "mutating_mate", MemberCategory.Default, level: 50,
                items: mutatingItems,
                quests: mutatingQuests)
        });

        DateTimeOffset nowUtc = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var activityService = CreateProfileActivityService(new Dictionary<MongoId, DateTimeOffset>
        {
            [healthyId] = nowUtc.AddMinutes(-1),
            [mutatingId] = nowUtc.AddMinutes(-1)
        });

        var tracker = new SessionRouteTracker(SptDatabaseLoader.CreateSptJsonUtil(), TestLoggerProxy.Create<SessionRouteTracker>());
        tracker.SetClockForTest(() => nowUtc);
        tracker.RecordRouteObservation(BalanceConstants.FikaRaidCreateRoute, healthyId, nowUtc);

        var (logger, recorder) = TestLoggerProxy.CreateRecording<RaidSnapshotProvider>();
        var provider = new RaidSnapshotProvider(saveServer, activityService, tracker, templateTable, logger);
        provider.SetClockForTest(() => nowUtc);

        using var cts = new CancellationTokenSource();
        using var mutatorStarted = new ManualResetEventSlim(false);
        Task mutatorTask = Task.Run(() =>
        {
            mutatorStarted.Set();
            while (!cts.IsCancellationRequested)
            {
                if (mutateQuests)
                {
                    mutatingQuests.Add(fillerQuest);
                    mutatingQuests.RemoveAt(mutatingQuests.Count - 1);
                }
                else
                {
                    mutatingItems.Add(fillerItem);
                    mutatingItems.RemoveAt(mutatingItems.Count - 1);
                }
            }
        });

        Assert.True(mutatorStarted.Wait(TimeSpan.FromSeconds(5)));
        bool observedIsolatedSkip = false;
        try
        {
            for (int attempt = 0; attempt < 250 && !observedIsolatedSkip; attempt++)
            {
                int warningsBefore = recorder.Entries.Count;
                RaidSnapshot snap = provider.Capture("bigmap");

                // Healthy squadmate MUST ALWAYS survive — Capture() must never abort to RaidSnapshot.Empty.
                Assert.NotEmpty(snap.ActivePlayers);
                Assert.Contains(snap.ActivePlayers, p =>
                    p.Level == 28
                    && p.EligibleOwnedKeyIds.Contains(key40)
                    && p.StartedQuestIds.Contains(questA));

                if (recorder.Entries.Count > warningsBefore)
                {
                    observedIsolatedSkip = true;
                    Assert.Single(snap.ActivePlayers);
                    Assert.Equal(28, snap.PartyLevel);
                    Assert.Contains(recorder.Entries.Skip(warningsBefore),
                        e => e.Level == "Warning" && e.Message.Contains(mutatingId.ToString(), StringComparison.Ordinal));
                }
            }
        }
        finally
        {
            cts.Cancel();
            await mutatorTask;
        }

        Assert.True(observedIsolatedSkip, "Expected concurrent List<T> modification to trigger per-profile catch without aborting healthy squadmates.");
    }

    [Fact]
    public async Task RaidSnapshotProvider_Capture_ShouldPreFilterSoloCandidateBeforeScanningInactiveOrOtherProfiles()
    {
        var key40 = new MongoId("5780cf7f2459777de4559322");
        var templateTable = CreateKeyTemplateTable((key40, BalanceConstants.KeyMechanicalBaseclassId, 40));

        var soloId = new MongoId("111111111111111111111111");
        var otherMutatingId = new MongoId("999999999999999999999999");

        var otherItems = new List<Item>(capacity: 50_004);
        var fillerItem = new Item { Id = new MongoId(), Template = new MongoId("5449016a4bdc2d6f028b456f") };
        for (int i = 0; i < 50_000; i++)
        {
            otherItems.Add(fillerItem);
        }

        var saveServer = CreateSaveServerWithProfiles(new Dictionary<MongoId, SptProfile>
        {
            [soloId] = CreateProfile(soloId, "solo_player", MemberCategory.Default, level: 21,
                items: [CreateKeyItem(key40, used: 0)], quests: []),
            [otherMutatingId] = CreateProfile(otherMutatingId, "unrelated_other", MemberCategory.Default, level: 55,
                items: otherItems, quests: [])
        });

        DateTimeOffset nowUtc = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var activityService = CreateProfileActivityService(new Dictionary<MongoId, DateTimeOffset>
        {
            [soloId] = nowUtc.AddSeconds(-5),
            [otherMutatingId] = nowUtc.AddMinutes(-30) // inactive AND unrelated
        });

        var tracker = new SessionRouteTracker(SptDatabaseLoader.CreateSptJsonUtil(), TestLoggerProxy.Create<SessionRouteTracker>());
        tracker.SetClockForTest(() => nowUtc);
        tracker.RecordRouteObservation(BalanceConstants.LocalRaidStartRoute, soloId, nowUtc);

        var (logger, recorder) = TestLoggerProxy.CreateRecording<RaidSnapshotProvider>();
        var provider = new RaidSnapshotProvider(saveServer, activityService, tracker, templateTable, logger);
        provider.SetClockForTest(() => nowUtc);

        using var cts = new CancellationTokenSource();
        using var mutatorStarted = new ManualResetEventSlim(false);
        Task mutatorTask = Task.Run(() =>
        {
            mutatorStarted.Set();
            while (!cts.IsCancellationRequested)
            {
                otherItems.Add(fillerItem);
                otherItems.RemoveAt(otherItems.Count - 1);
            }
        });

        Assert.True(mutatorStarted.Wait(TimeSpan.FromSeconds(5)));
        try
        {
            // Solo mode: pre-filters to soloId before touching otherMutatingId
            for (int i = 0; i < 40; i++)
            {
                RaidSnapshot snap = provider.Capture("bigmap");
                Assert.Single(snap.ActivePlayers);
                Assert.Equal(21, snap.PartyLevel);
                Assert.Contains(key40, (IEnumerable<MongoId>)snap.ActivePlayers[0].EligibleOwnedKeyIds);
            }

            // FIKA mode: pre-filters to activeIds ([soloId]) before touching inactive otherMutatingId
            tracker.RecordRouteObservation(BalanceConstants.FikaRaidCreateRoute, soloId, nowUtc);
            for (int i = 0; i < 40; i++)
            {
                RaidSnapshot snap = provider.Capture("bigmap");
                Assert.Single(snap.ActivePlayers);
                Assert.Equal(21, snap.PartyLevel);
                Assert.Contains(key40, (IEnumerable<MongoId>)snap.ActivePlayers[0].EligibleOwnedKeyIds);
            }
        }
        finally
        {
            cts.Cancel();
            await mutatorTask;
        }

        // Because both solo and FIKA pre-filter candidates BEFORE scanning inventories, otherMutatingId was never enumerated (zero warnings)
        Assert.Empty(recorder.Entries);
    }

    [Fact]
    public void SessionRouteTracker_And_RaidSnapshotProvider_TestHooks_ShouldBeInternalNotPublic()
    {
        const BindingFlags AnyInstance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

        foreach (string methodName in new[] { "RecordRouteObservation", "SetClockForTest", "ResetForTest" })
        {
            MethodInfo? method = typeof(SessionRouteTracker).GetMethod(methodName, AnyInstance);
            Assert.NotNull(method);
            Assert.False(method!.IsPublic, $"SessionRouteTracker.{methodName} must be internal, not public.");
            Assert.True(method.IsAssembly, $"SessionRouteTracker.{methodName} must be internal.");
        }

        MethodInfo? providerClock = typeof(RaidSnapshotProvider).GetMethod("SetClockForTest", AnyInstance);
        Assert.NotNull(providerClock);
        Assert.False(providerClock!.IsPublic, "RaidSnapshotProvider.SetClockForTest must be internal, not public.");
        Assert.True(providerClock.IsAssembly, "RaidSnapshotProvider.SetClockForTest must be internal.");
    }

    [Theory]
    [InlineData("Hardcore", 1,  1.0, 0.40, 0.15, 0.05, 0.10, 0.05)]
    [InlineData("Hardcore", 16, 1.0, 0.6903225806451613, 0.5612903225806452, 0.5096774193548387, 0.535483870967742, 0.5096774193548387)]
    [InlineData("Hardcore", 22, 1.0, 0.8064516129032258, 0.7258064516129032, 0.6935483870967742, 0.7096774193548387, 0.6935483870967742)]
    [InlineData("Hardcore", 32, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0)]
    [InlineData("Hardcore", 42, 1.0, 1.0, 1.09375, 1.09375, 1.09375, 1.09375)]
    [InlineData("Hardcore", 60, 1.0, 1.0, 1.15, 1.15, 1.15, 1.15)]
    [InlineData("Balanced", 1,  1.0, 0.60, 0.30, 0.12, 0.20, 0.12)]
    [InlineData("Balanced", 16, 1.0, 0.8857142857142857, 0.80, 0.7485714285714286, 0.7714285714285715, 0.7485714285714286)]
    [InlineData("Balanced", 22, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0)]
    [InlineData("Balanced", 32, 1.0, 1.0, 1.125, 1.125, 1.125, 1.125)]
    [InlineData("Balanced", 42, 1.0, 1.0, 1.25, 1.25, 1.25, 1.25)]
    [InlineData("Balanced", 60, 1.0, 1.0, 1.25, 1.25, 1.25, 1.25)]
    [InlineData("Casual",   1,  1.0, 0.75, 0.50, 0.30, 0.40, 0.30)]
    [InlineData("Casual",   16, 1.0, 1.0, 1.0, 1.0, 1.0, 1.0)]
    [InlineData("Casual",   22, 1.0, 1.0, 1.1166666666666667, 1.1166666666666667, 1.1166666666666667, 1.1166666666666667)]
    [InlineData("Casual",   32, 1.0, 1.0, 1.3111111111111111, 1.3111111111111111, 1.3111111111111111, 1.3111111111111111)]
    [InlineData("Casual",   42, 1.0, 1.0, 1.35, 1.35, 1.35, 1.35)]
    [InlineData("Casual",   60, 1.0, 1.0, 1.35, 1.35, 1.35, 1.35)]
    [InlineData("Maniac",    1, 1.0, 1.0, 1.0,  1.0,  1.0,  1.0)]
    [InlineData("Maniac",   10, 1.0, 1.0, 1.0,  1.0,  1.0,  1.0)]
    [InlineData("Maniac",   25, 1.0, 1.0, 1.0,  1.0,  1.0,  1.0)]
    [InlineData("Maniac",   60, 1.0, 1.0, 1.0,  1.0,  1.0,  1.0)]
    public void LevelProgressionFeature_ShouldMatchExactPresetCurvesAcrossLevelsAndKeycardAtMin(
        string preset,
        int level,
        double expectedCommon,
        double expectedRare,
        double expectedSuperRare,
        double expectedUltraRareKey,
        double expectedNonUltraRareKeycard,
        double expectedUltraRareKeycard)
    {
        ResolvedSettings settings = ConfigLoader.Resolve(new KeysInLootConfig { Preset = preset });

        KeyDescriptor MakeKey(KeyKind kind, KeyRarity rarity) => new(
            new MongoId(), $"{kind}_{rarity}", kind, rarity, 40, true, false, false,
            FrozenSet<string>.Empty, FrozenSet<MongoId>.Empty);

        Assert.Equal(expectedCommon, LevelProgressionFeature.EvaluateCurve(MakeKey(KeyKind.Key, KeyRarity.Common), level, settings), precision: 6);
        Assert.Equal(expectedRare, LevelProgressionFeature.EvaluateCurve(MakeKey(KeyKind.Key, KeyRarity.Rare), level, settings), precision: 6);
        Assert.Equal(expectedSuperRare, LevelProgressionFeature.EvaluateCurve(MakeKey(KeyKind.Key, KeyRarity.SuperRare), level, settings), precision: 6);
        Assert.Equal(expectedUltraRareKey, LevelProgressionFeature.EvaluateCurve(MakeKey(KeyKind.Key, KeyRarity.UltraRare), level, settings), precision: 6);
        Assert.Equal(expectedNonUltraRareKeycard, LevelProgressionFeature.EvaluateCurve(MakeKey(KeyKind.Keycard, KeyRarity.SuperRare), level, settings), precision: 6);
        Assert.Equal(expectedUltraRareKeycard, LevelProgressionFeature.EvaluateCurve(MakeKey(KeyKind.Keycard, KeyRarity.UltraRare), level, settings), precision: 6);
    }

    [Fact]
    public void OwnedKeyDampening_ShouldSupportCasualRate_ModdedConsumableExemption_ExemptOff_AndNonRenormalization()
    {
        var damp = new OwnedKeyDampeningFeature();
        var target = new LootTarget(IsLooseLoot: false, ContainerFamily.Jacket);

        var standardKey = new KeyDescriptor(
            new MongoId("111111111111111111111111"), "Std", KeyKind.Key, KeyRarity.Common, 40,
            IsCurated: true, IsMapEntryKey: false, ExemptFromDampening: false,
            FrozenSet<string>.Empty, FrozenSet<MongoId>.Empty);
        var uncuratedModded10 = new KeyDescriptor(
            new MongoId("222222222222222222222222"), "Mod10", KeyKind.Key, KeyRarity.Rare, 10,
            IsCurated: false, IsMapEntryKey: false, ExemptFromDampening: false,
            FrozenSet<string>.Empty, FrozenSet<MongoId>.Empty);
        var uncuratedModded11 = new KeyDescriptor(
            new MongoId("333333333333333333333333"), "Mod11", KeyKind.Key, KeyRarity.Rare, 11,
            IsCurated: false, IsMapEntryKey: false, ExemptFromDampening: false,
            FrozenSet<string>.Empty, FrozenSet<MongoId>.Empty);
        var singleUseKey = new KeyDescriptor(
            new MongoId("444444444444444444444444"), "Single1", KeyKind.Key, KeyRarity.Common, 1,
            IsCurated: true, IsMapEntryKey: false, ExemptFromDampening: true,
            FrozenSet<string>.Empty, FrozenSet<MongoId>.Empty);
        var curatedMarkedKey = new KeyDescriptor(
            new MongoId("555555555555555555555555"), "Marked", KeyKind.Key, KeyRarity.UltraRare, 10,
            IsCurated: true, IsMapEntryKey: false, ExemptFromDampening: true,
            FrozenSet<string>.Empty, FrozenSet<MongoId>.Empty);
        var keycard = new KeyDescriptor(
            new MongoId("666666666666666666666666"), "BlueCard", KeyKind.Keycard, KeyRarity.UltraRare, 0,
            IsCurated: true, IsMapEntryKey: false, ExemptFromDampening: true,
            FrozenSet<string>.Empty, FrozenSet<MongoId>.Empty);

        var allOwnedSnap = new RaidSnapshot(
            "bigmap",
            22,
            [new PlayerRaidState(22, FrozenSet<MongoId>.Empty, FrozenSet.Create(
                standardKey.Id, uncuratedModded10.Id, uncuratedModded11.Id, singleUseKey.Id, curatedMarkedKey.Id, keycard.Id))]);

        // Hardcore: dampening disabled -> 1.0
        ResolvedSettings hardcore = ConfigLoader.Resolve(new KeysInLootConfig { Preset = "Hardcore" });
        Assert.Equal(1.0, damp.Evaluate(standardKey, target, allOwnedSnap, hardcore), precision: 6);

        // Casual: 0.45 on standard & uncurated >10-use keys; uncurated <=10-use modded key is exempt (1.0)
        ResolvedSettings casual = ConfigLoader.Resolve(new KeysInLootConfig { Preset = "Casual" });
        Assert.Equal(0.45, damp.Evaluate(standardKey, target, allOwnedSnap, casual), precision: 6);
        Assert.Equal(1.0, damp.Evaluate(uncuratedModded10, target, allOwnedSnap, casual), precision: 6);
        Assert.Equal(0.45, damp.Evaluate(uncuratedModded11, target, allOwnedSnap, casual), precision: 6);

        // exemptKeycardsAndLimitedKeys: false -> dampens Keycards, curated marked keys, and uncurated <=10-use keys,
        // while ALWAYS sparing single-use (maxUses == 1) consumables.
        ResolvedSettings noExempt = ConfigLoader.Resolve(new KeysInLootConfig
        {
            Preset = "Casual",
            ExemptKeycardsAndLimitedKeys = false
        });
        Assert.Equal(0.45, damp.Evaluate(keycard, target, allOwnedSnap, noExempt), precision: 6);
        Assert.Equal(0.45, damp.Evaluate(curatedMarkedKey, target, allOwnedSnap, noExempt), precision: 6);
        Assert.Equal(0.45, damp.Evaluate(uncuratedModded10, target, allOwnedSnap, noExempt), precision: 6);
        Assert.Equal(1.0, damp.Evaluate(singleUseKey, target, allOwnedSnap, noExempt), precision: 6);

        // Verify WeightPipeline does NOT re-normalize unowned keys when standardKey is dampened
        var pipeline = new WeightPipeline([new LevelProgressionFeature(), new HomeMapAffinityFeature(), damp, new ActiveQuestBoostFeature()]);
        var unownedOtherKey = new KeyDescriptor(
            new MongoId("777777777777777777777777"), "UnownedStd", KeyKind.Key, KeyRarity.Common, 40,
            IsCurated: true, IsMapEntryKey: false, ExemptFromDampening: false,
            FrozenSet<string>.Empty, FrozenSet<MongoId>.Empty);
        var keys = new[] { standardKey, unownedOtherKey };

        ContainerWeightResult noneOwned = pipeline.EvaluateContainer(
            keys,
            ContainerFamily.Jacket,
            new RaidSnapshot("bigmap", 22, [new PlayerRaidState(22, FrozenSet<MongoId>.Empty, FrozenSet<MongoId>.Empty)]),
            casual);
        ContainerWeightResult oneOwned = pipeline.EvaluateContainer(
            keys,
            ContainerFamily.Jacket,
            new RaidSnapshot("bigmap", 22, [new PlayerRaidState(22, FrozenSet<MongoId>.Empty, FrozenSet.Create(standardKey.Id))]),
            casual);

        Assert.Equal(noneOwned.LevelMassM1, oneOwned.LevelMassM1, precision: 8);
        Assert.Equal(noneOwned.FinalWeights[0] * 0.45, oneOwned.FinalWeights[0], precision: 8);
        Assert.Equal(noneOwned.FinalWeights[1], oneOwned.FinalWeights[1], precision: 8); // unowned key NOT inflated
    }

    [Fact]
    public void WeightPipeline_EvaluateContainer_ShouldEnforceFikaMultiKeyQuestBoost_UnclippedHomeMapSkew_AndMaxCombinedKeyMultiplierClamp()
    {
        var questId = new MongoId("59674cd986f7744ab26e32f2");
        var homeQuestKey1 = new KeyDescriptor(
            new MongoId("111111111111111111111111"), "HomeQuest1", KeyKind.Key, KeyRarity.SuperRare, 40,
            IsCurated: true, IsMapEntryKey: false, ExemptFromDampening: false,
            FrozenSet.Create(StringComparer.OrdinalIgnoreCase, "shoreline"),
            FrozenSet.Create(questId));
        var offMapQuestKey2 = new KeyDescriptor(
            new MongoId("222222222222222222222222"), "OffMapQuest2", KeyKind.Key, KeyRarity.SuperRare, 40,
            IsCurated: true, IsMapEntryKey: false, ExemptFromDampening: false,
            FrozenSet.Create(StringComparer.OrdinalIgnoreCase, "bigmap"),
            FrozenSet.Create(questId));
        var entryKeycard = new KeyDescriptor(
            new MongoId("333333333333333333333333"), "LabsEntry", KeyKind.Keycard, KeyRarity.Rare, 1,
            IsCurated: true, IsMapEntryKey: true, ExemptFromDampening: true,
            FrozenSet.Create(StringComparer.OrdinalIgnoreCase, "shoreline"),
            FrozenSet<MongoId>.Empty);

        var homeFeature = new HomeMapAffinityFeature();
        var questFeature = new ActiveQuestBoostFeature();
        var pipeline = new WeightPipeline([new LevelProgressionFeature(), homeFeature, new OwnedKeyDampeningFeature(), questFeature]);

        // O(1) case-insensitive HomeMapAffinity check + entry key / loose loot guards
        ResolvedSettings balanced = ConfigLoader.Resolve(new KeysInLootConfig { Preset = "Balanced" });
        var jacketTarget = new LootTarget(IsLooseLoot: false, ContainerFamily.Jacket);
        var looseTarget = new LootTarget(IsLooseLoot: true);
        var upperMapSnap = new RaidSnapshot("SHORELINE", 22, []);

        Assert.Equal(1.6, homeFeature.Evaluate(homeQuestKey1, jacketTarget, upperMapSnap, balanced), precision: 6);
        Assert.Equal(1.0, homeFeature.Evaluate(offMapQuestKey2, jacketTarget, upperMapSnap, balanced), precision: 6);
        Assert.Equal(1.0, homeFeature.Evaluate(entryKeycard, jacketTarget, upperMapSnap, balanced), precision: 6);
        Assert.False(homeFeature.IsActive(looseTarget, upperMapSnap, balanced));

        // FIKA multi-key quest: Host has quest Started and owns key1 (needs key2); Guest does NOT have quest and owns neither.
        // -> key1 is NOT boosted (only Host has quest and already owns key1); key2 IS boosted 3.0x.
        var fikaHostNeedsKey2Only = new RaidSnapshot(
            "shoreline",
            42,
            [
                new PlayerRaidState(42, FrozenSet.Create(questId), FrozenSet.Create(homeQuestKey1.Id)),
                new PlayerRaidState(42, FrozenSet<MongoId>.Empty, FrozenSet<MongoId>.Empty)
            ]);
        Assert.Equal(1.0, questFeature.Evaluate(homeQuestKey1, jacketTarget, fikaHostNeedsKey2Only, balanced), precision: 6);
        Assert.Equal(3.0, questFeature.Evaluate(offMapQuestKey2, jacketTarget, fikaHostNeedsKey2Only, balanced), precision: 6);

        // Once Guest ALSO starts the quest (still lacking key1), BOTH key1 and key2 get boosted.
        var fikaBothNeedKeys = new RaidSnapshot(
            "shoreline",
            42,
            [
                new PlayerRaidState(42, FrozenSet.Create(questId), FrozenSet.Create(homeQuestKey1.Id)),
                new PlayerRaidState(42, FrozenSet.Create(questId), FrozenSet<MongoId>.Empty)
            ]);
        Assert.Equal(3.0, questFeature.Evaluate(homeQuestKey1, jacketTarget, fikaBothNeedKeys, balanced), precision: 6);
        Assert.Equal(3.0, questFeature.Evaluate(offMapQuestKey2, jacketTarget, fikaBothNeedKeys, balanced), precision: 6);

        // WeightPipeline.EvaluateContainer MaxCombinedKeyMultiplier (15.0x) clamp with HomeMapAffinity unclipped:
        // At L42 Balanced, levelMult = 1.25. With QuestKeyBoostMultiplier = 50.0, levelMult * questMult = 62.5 -> clamped to 15.0.
        ResolvedSettings extremeQuest = ConfigLoader.Resolve(new KeysInLootConfig
        {
            Preset = "Balanced",
            QuestKeyBoostMultiplier = 50.0,
            MaxCombinedKeyMultiplier = 15.0
        });
        var keys = new[] { homeQuestKey1, offMapQuestKey2, entryKeycard };

        // Compare baseline (no quest boost) vs extreme quest boost to verify exact (15.0 / 1.25 = 12.0x) over w2
        // AND verify homeQuestKey1 retains its full 1.6x HomeMapAffinity advantage over offMapQuestKey2.
        ResolvedSettings noQuest = ConfigLoader.Resolve(new KeysInLootConfig
        {
            Preset = "Balanced",
            EnableQuestKeyBoost = false,
            EnableOwnedKeyDampening = false,
            MaxCombinedKeyMultiplier = 15.0
        });
        ContainerWeightResult baseW2 = pipeline.EvaluateContainer(keys, ContainerFamily.Jacket, fikaBothNeedKeys, noQuest);
        ContainerWeightResult clampedW3 = pipeline.EvaluateContainer(keys, ContainerFamily.Jacket, fikaBothNeedKeys, extremeQuest);

        Assert.Equal(baseW2.LevelMassM1, clampedW3.LevelMassM1, precision: 8);
        Assert.Equal(baseW2.FinalWeights[0] * (15.0 / 1.25), clampedW3.FinalWeights[0], precision: 8);
        Assert.Equal(baseW2.FinalWeights[1] * (15.0 / 1.25), clampedW3.FinalWeights[1], precision: 8);
        Assert.Equal(1.6, clampedW3.FinalWeights[0] / clampedW3.FinalWeights[1], precision: 6); // HomeMapAffinity unclipped.

        // Also test the !anyFilterActive clamping branch in EvaluateContainer (levelMult 1.25 > MaxCombinedKeyMultiplier 1.10)
        ResolvedSettings lowCapNoFilter = ConfigLoader.Resolve(new KeysInLootConfig
        {
            Preset = "Balanced",
            EnableQuestKeyBoost = false,
            EnableOwnedKeyDampening = false,
            MaxCombinedKeyMultiplier = 1.10
        });
        ContainerWeightResult clampedNoFilter = pipeline.EvaluateContainer(keys, ContainerFamily.Jacket, fikaBothNeedKeys, lowCapNoFilter);
        Assert.Equal(baseW2.LevelMassM1, clampedNoFilter.LevelMassM1, precision: 8);
        Assert.Equal(baseW2.FinalWeights[0] * (1.10 / 1.25), clampedNoFilter.FinalWeights[0], precision: 8);
        Assert.Equal(baseW2.FinalWeights[1] * (1.10 / 1.25), clampedNoFilter.FinalWeights[1], precision: 8);
    }

    [Fact]
    public async Task SessionRouteTracker_And_RaidSnapshotProvider_ShouldCatchRouteErrors_AndReturnEmptyOnMissingProfilesOrActiveSessions()
    {
        JsonUtil jsonUtil = SptDatabaseLoader.CreateSptJsonUtil();
        var (routerLogger, routerRecorder) = TestLoggerProxy.CreateRecording<SessionRouteTracker>();
        var tracker = new SessionRouteTracker(jsonUtil, routerLogger);

        // Inject a throwing clock to trigger SessionRouteTracker's observer catch-and-log boundary without breaking SPT request output
        tracker.SetClockForTest(static () => throw new InvalidOperationException("Simulated clock failure"));
        object? passthroughResponse = await tracker.HandleStaticAsync(
            BalanceConstants.LocalRaidStartRoute,
            "{}",
            new MongoId("660000000000000000000001"),
            """{"err":0,"data":"ok"}""",
            CancellationToken.None);
        Assert.Equal("""{"err":0,"data":"ok"}""", passthroughResponse);
        Assert.Contains(routerRecorder.Entries, e => e.Level == "Warning" && e.Message.Contains("Simulated clock failure", StringComparison.Ordinal));

        tracker.SetClockForTest(static () => DateTimeOffset.UtcNow);
        TemplateTable templates = CreateKeyTemplateTable();

        // 1. Empty SaveServer profiles -> RaidSnapshot.Empty
        SaveServer emptySaveServer = CreateSaveServerWithProfiles([]);
        ProfileActivityService emptyActivity = CreateProfileActivityService([]);
        var providerEmpty = new RaidSnapshotProvider(
            emptySaveServer,
            emptyActivity,
            tracker,
            templates,
            TestLoggerProxy.Create<RaidSnapshotProvider>());
        RaidSnapshot snapEmpty = providerEmpty.Capture("bigmap");
        Assert.Null(snapEmpty.PartyLevel);
        Assert.True(snapEmpty.ActivePlayers.IsDefaultOrEmpty);

        // 2. Non-empty profiles, no solo trigger, and zero active profiles within 20m window -> RaidSnapshot.Empty
        var idleId = new MongoId("660000000000000000000002");
        SaveServer idleSaveServer = CreateSaveServerWithProfiles(new Dictionary<MongoId, SptProfile>
        {
            [idleId] = CreateProfile(idleId, "idle_player", MemberCategory.Default, 25, [], [])
        });
        var providerIdle = new RaidSnapshotProvider(
            idleSaveServer,
            emptyActivity,
            tracker,
            templates,
            TestLoggerProxy.Create<RaidSnapshotProvider>());
        RaidSnapshot snapIdle = providerIdle.Capture("woods");
        Assert.Null(snapIdle.PartyLevel);
        Assert.True(snapIdle.ActivePlayers.IsDefaultOrEmpty);
    }

    [Fact]
    public async Task PostLoadDurabilityMutation_ShouldKeepOwnedKeyDampening_WeightPipeline_AndLooseLootConsistentWithLiveTemplateTable()
    {
        var dbSnapshot = SptDatabaseLoader.LoadSyntheticFixture();
        var env = dbSnapshot.CreateFreshEnvironment();

        var unknownKeyId = new MongoId("593962ca86f774068014d9af"); // curated 1-use Unknown key (ExemptFromDampening: true)
        var modded5KeyId = new MongoId("999999999999999999999995"); // uncurated 5-use modded key

        env.TemplateTable.Items[modded5KeyId] = new TemplateItem
        {
            Id = modded5KeyId,
            Name = "Modded_5_Use_Key",
            Parent = BalanceConstants.KeyMechanicalBaseclassId,
            Type = "Item",
            Properties = new TemplateItemProperties
            {
                MaximumNumberOfUsage = 5,
                RarityPvE = "rare"
            }
        };
        env.TemplateTable.Handbook.Items.Add(new HandbookItem
        {
            Id = modded5KeyId,
            ParentId = BalanceConstants.KeyMechanicalBaseclassId,
            Price = 50_000
        });

        MongoId standard40KeyId = new("5780cf942459777df90dcb72"); // Dorm room 206 key (40-use curated non-exempt)
        env.TemplateTable.Items[unknownKeyId].Properties!.MaximumNumberOfUsage = 1;
        env.TemplateTable.Items[standard40KeyId].Properties!.MaximumNumberOfUsage = 40;

        var soloId = new MongoId("111111111111111111111111");
        DateTimeOffset nowUtc = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var saveServer = CreateSaveServerWithProfiles(new Dictionary<MongoId, SptProfile>
        {
            [soloId] = CreateProfile(
                soloId,
                "solo_unbreakable",
                MemberCategory.Default,
                level: 25,
                items:
                [
                    CreateKeyItem(unknownKeyId, used: 1),    // ineligible if 1-use, eligible once UnbreakableKeys sets maxUses = 0
                    CreateKeyItem(modded5KeyId, used: 5),    // ineligible if 5-use, eligible once UnbreakableKeys sets maxUses = 0
                    CreateKeyItem(standard40KeyId, used: 0), // unused 1/1 once post-PostLoad mod sets maxUses = 1
                ],
                quests: [])
        });
        var activityService = CreateProfileActivityService(new Dictionary<MongoId, DateTimeOffset> { [soloId] = nowUtc });

        var services = new ServiceCollection();
        services.AddSingleton(env.TemplateTable);
        services.AddSingleton(env.LocationTable);
        services.AddSingleton(env.ItemConfig);
        services.AddSingleton(env.TraderConfig);
        services.AddSingleton(env.LocationConfig);
        services.AddSingleton(env.QuestConfig);
        services.AddSingleton(env.RagfairConfig);
        services.AddSingleton(new ItemFilterService(env.ItemConfig));
        services.AddSingleton(SptDatabaseLoader.CreateSptJsonUtil());
        services.AddSingleton(saveServer);
        services.AddSingleton(activityService);
        services.AddSingleton(ContainerLootSimulator.CreateTestSeasonalEventService());
        services.AddSingleton(TestLoggerProxy.Create<ConfigProvider>());
        services.AddSingleton(TestLoggerProxy.Create<BadLuckStateStore>());
        services.AddSingleton(TestLoggerProxy.Create<KeyCatalog>());
        services.AddSingleton(TestLoggerProxy.Create<SessionRouteTracker>());
        services.AddSingleton(TestLoggerProxy.Create<RaidSnapshotProvider>());
        services.AddSingleton(TestLoggerProxy.Create<EconomyFeature>());
        services.AddSingleton(TestLoggerProxy.Create<ContainerGridFeature>());
        services.AddSingleton(TestLoggerProxy.Create<ContainerLootFeature>());
        services.AddSingleton(TestLoggerProxy.Create<LooseLootFeature>());
        services.AddSingleton(TestLoggerProxy.Create<KeysInLootEarlyPlugin>());
        services.AddSingleton(TestLoggerProxy.Create<KeysInLootLatePlugin>());
        services.AddSingleton(TestLoggerProxy.Create<KeysInLootDiagnosticPlugin>());
        services.AddSingleton(TestLoggerProxy.Create<RaidLootReceiptFeature>());

        var diHandler = new DependencyInjectionHandler(services);
        diHandler.AddInjectableTypesFromAssembly(typeof(ModMetadata).Assembly);
        diHandler.InjectAll();
        using ServiceProvider provider = services.BuildServiceProvider(validateScopes: true);

        var keyCatalog = provider.GetRequiredService<IKeyCatalog>();
        keyCatalog.Hydrate(); // Runs at TypePriority = 1,000,000 (PostLoad)

        Assert.Equal(1, keyCatalog.ById[unknownKeyId].MaxUses);
        Assert.Equal(5, keyCatalog.ById[modded5KeyId].MaxUses);
        Assert.Equal(40, keyCatalog.ById[standard40KeyId].MaxUses);
        Assert.False(keyCatalog.ById[standard40KeyId].ExemptFromDampening);

        // Emulate UnbreakableKeys (TypePriority = 1,000,001, 1 tick AFTER KeysInLootLatePlugin)
        // setting MaximumNumberOfUsage = 0, plus a post-PostLoad single-use mutation (40 -> 1) WITHOUT re-hydrating KeyCatalog.
        env.TemplateTable.Items[unknownKeyId].Properties!.MaximumNumberOfUsage = 0;
        env.TemplateTable.Items[modded5KeyId].Properties!.MaximumNumberOfUsage = 0;
        env.TemplateTable.Items[standard40KeyId].Properties!.MaximumNumberOfUsage = 1;

        var tracker = provider.GetRequiredService<SessionRouteTracker>();
        tracker.SetClockForTest(() => nowUtc);
        await tracker.HandleStaticAsync(
            BalanceConstants.LocalRaidStartRoute,
            "{\"location\":\"bigmap\",\"savage\":false}",
            soloId,
            "{}",
            CancellationToken.None);

        var snapshotProvider = provider.GetRequiredService<IRaidSnapshotProvider>();
        RaidSnapshot snap = snapshotProvider.Capture("bigmap");
        Assert.Single(snap.ActivePlayers);
        Assert.Contains(unknownKeyId, (IEnumerable<MongoId>)snap.ActivePlayers[0].EligibleOwnedKeyIds);
        Assert.Contains(modded5KeyId, (IEnumerable<MongoId>)snap.ActivePlayers[0].EligibleOwnedKeyIds);
        Assert.Contains(standard40KeyId, (IEnumerable<MongoId>)snap.ActivePlayers[0].EligibleOwnedKeyIds);

        var dampFeature = provider.GetRequiredService<OwnedKeyDampeningFeature>();
        var weightPipeline = provider.GetRequiredService<WeightPipeline>();
        var looseFeature = provider.GetRequiredService<LooseLootFeature>();
        var target = new LootTarget(IsLooseLoot: false, ContainerFamily.Jacket);

        KeyDescriptor unknownDesc = keyCatalog.ById[unknownKeyId];
        KeyDescriptor modded5Desc = keyCatalog.ById[modded5KeyId];
        KeyDescriptor standard40Desc = keyCatalog.ById[standard40KeyId];

        // 1. Default Casual (exemptKeycardsAndLimitedKeys: true, ownedKeyMultiplier: 0.45):
        //    - modded5Desc cached MaxUses=5, live MaximumNumberOfUsage=0 -> NO LONGER <=10-use consumable -> dampened (0.45)
        //    - standard40Desc cached MaxUses=40, live MaximumNumberOfUsage=1 -> NOW 1-use consumable -> spared (1.0)
        //    - unknownDesc curated ExemptFromDampening=true -> stays spared (1.0) while exemptKeycardsAndLimitedKeys is true
        ResolvedSettings casual = ConfigLoader.Resolve(new KeysInLootConfig { Preset = "Casual" });
        Assert.Equal(0.45, dampFeature.Evaluate(modded5Desc, target, snap, casual), precision: 6);
        Assert.Equal(1.0, dampFeature.Evaluate(standard40Desc, target, snap, casual), precision: 6);
        Assert.Equal(1.0, dampFeature.Evaluate(unknownDesc, target, snap, casual), precision: 6);

        // 2. Casual with exemptKeycardsAndLimitedKeys: false (and ownedKeyMultiplier: 0.0 for Pure Key loose check):
        //    - unknownDesc cached MaxUses=1, live MaximumNumberOfUsage=0 -> NO LONGER 1-use consumable -> dampened (0.45 / 0.0)
        //    - standard40Desc live MaximumNumberOfUsage=1 -> ALWAYS spared (1.0)
        ResolvedSettings casualNoExempt = ConfigLoader.Resolve(new KeysInLootConfig
        {
            Preset = "Casual",
            ExemptKeycardsAndLimitedKeys = false
        });
        Assert.Equal(0.45, dampFeature.Evaluate(unknownDesc, target, snap, casualNoExempt), precision: 6);
        Assert.Equal(1.0, dampFeature.Evaluate(standard40Desc, target, snap, casualNoExempt), precision: 6);

        ContainerWeightResult contNoOwn = weightPipeline.EvaluateContainer(
            [unknownDesc, modded5Desc, standard40Desc],
            ContainerFamily.Jacket,
            new RaidSnapshot("bigmap", 25, [new PlayerRaidState(25, FrozenSet<MongoId>.Empty, FrozenSet<MongoId>.Empty)]),
            casualNoExempt);
        ContainerWeightResult contOwned = weightPipeline.EvaluateContainer(
            [unknownDesc, modded5Desc, standard40Desc],
            ContainerFamily.Jacket,
            snap,
            casualNoExempt);
        Assert.Equal(contNoOwn.FinalWeights[0] * 0.45, contOwned.FinalWeights[0], precision: 8);
        Assert.Equal(contNoOwn.FinalWeights[1] * 0.45, contOwned.FinalWeights[1], precision: 8);
        Assert.Equal(contNoOwn.FinalWeights[2], contOwned.FinalWeights[2], precision: 8);

        ResolvedSettings zeroOwnedNoExempt = ConfigLoader.Resolve(new KeysInLootConfig
        {
            Preset = "Casual",
            EnableLevelScaling = false,
            OwnedKeyMultiplier = 0.0,
            ExemptKeycardsAndLimitedKeys = false
        });
        Assert.Equal(0.0, weightPipeline.EvaluateLooseMultiplier(unknownDesc, snap, zeroOwnedNoExempt), precision: 6);
        Assert.Equal(1.0, weightPipeline.EvaluateLooseMultiplier(standard40Desc, snap, zeroOwnedNoExempt), precision: 6);

        var syntheticLoose = new LooseLoot
        {
            Spawnpoints =
            [
                new Spawnpoint
                {
                    LocationId = "loc_unknown_zero",
                    Probability = 0.20,
                    Template = SptDatabaseLoader.CreateSpawnpointTemplate(
                        "sp_unknown_zero",
                        [new SptLootItem { Id = new MongoId("aaaaaaaaaaaaaaaaaaaaaaa1"), Template = unknownKeyId, ComposedKey = "ck_u" }],
                        isAlwaysSpawn: false),
                    ItemDistribution = [new LooseLootItemDistribution { ComposedKey = new ComposedKey { Key = "ck_u" }, RelativeProbability = 1.0 }]
                },
                new Spawnpoint
                {
                    LocationId = "loc_std1_spared",
                    Probability = 0.20,
                    Template = SptDatabaseLoader.CreateSpawnpointTemplate(
                        "sp_std1_spared",
                        [new SptLootItem { Id = new MongoId("aaaaaaaaaaaaaaaaaaaaaaa2"), Template = standard40KeyId, ComposedKey = "ck_s" }],
                        isAlwaysSpawn: false),
                    ItemDistribution = [new LooseLootItemDistribution { ComposedKey = new ComposedKey { Key = "ck_s" }, RelativeProbability = 1.0 }]
                }
            ]
        };

        LooseLoot transformedLoose = looseFeature.BuildTransformedLooseLoot(syntheticLoose, snap, zeroOwnedNoExempt);
        Spawnpoint singleRetained = Assert.Single(transformedLoose.Spawnpoints!);
        Assert.Equal("sp_std1_spared", singleRetained.Template!.Id);

        // 3. Direct RaidLootReceiptFeature helper parity: IsExemptFromDampening(..., env.TemplateTable) reflects live mutations
        Assert.False(OwnedKeyDampeningFeature.IsExemptFromDampening(unknownDesc, exemptKeycardsAndLimitedKeys: false, env.TemplateTable));
        Assert.False(OwnedKeyDampeningFeature.IsExemptFromDampening(modded5Desc, exemptKeycardsAndLimitedKeys: true, env.TemplateTable));
        Assert.True(OwnedKeyDampeningFeature.IsExemptFromDampening(standard40Desc, exemptKeycardsAndLimitedKeys: false, env.TemplateTable));
    }

    [Fact]
    public async Task ManiacSmartRules_ShouldKeepUnthrottledRatesAcrossWipe_PreserveHomeAndQuestHelpersWithZeroClampHits_AndSupportOptInAntiDupe()
    {
        var snapshot = SptDatabaseLoader.LoadSyntheticFixture();
        var ctx = await ContainerLootSimulator.ExecuteModInMemoryAsync(snapshot, "Maniac");
        ResolvedSettings maniac = ctx.ConfigProvider.Settings;
        Assert.Equal("Maniac", maniac.Preset.ToString());

        var levelFeature = new LevelProgressionFeature();
        var dampFeature = new OwnedKeyDampeningFeature(ctx.Environment.TemplateTable);
        var questFeature = new ActiveQuestBoostFeature();
        var target = new LootTarget(IsLooseLoot: false, ContainerFamily.Jacket);

        FrozenSet<MongoId> allCatalogIds = ctx.KeyCatalog.Keys.Select(static k => k.Id).ToFrozenSet();
        KeyDescriptor questKey = ctx.KeyCatalog.Keys.First(static k => k.QuestIds.Count > 0 && !k.ExemptFromDampening && k.MaxUses >= 20);
        MongoId activeQuestId = questKey.QuestIds.First();

        var l1Unowned = new RaidSnapshot("bigmap", 1, [new PlayerRaidState(1, FrozenSet.Create(activeQuestId), FrozenSet<MongoId>.Empty)]);
        var l60AllOwned = new RaidSnapshot("bigmap", 60, [new PlayerRaidState(60, FrozenSet<MongoId>.Empty, allCatalogIds)]);

        // 1. Level scaling & anti-dupe are OFF by default on Maniac -> 1.0x across L1..L60 and even when owning all 217 keys
        foreach (KeyDescriptor k in ctx.KeyCatalog.Keys)
        {
            Assert.Equal(1.0, levelFeature.Evaluate(k, target, l1Unowned, maniac));
            Assert.Equal(1.0, levelFeature.Evaluate(k, target, l60AllOwned, maniac));
            Assert.Equal(1.0, dampFeature.Evaluate(k, target, l60AllOwned, maniac));
        }

        // 2. Active unowned quest boost (3.0x) and Home-Map boost (1.6x) produce 0 ClampHits and preserve M1
        Assert.Equal(3.0, questFeature.Evaluate(questKey, target, l1Unowned, maniac));
        ContainerWeightResult evalQuest = ctx.WeightPipeline.EvaluateContainer(
            ctx.KeyCatalog.Keys,
            ContainerFamily.Jacket,
            l1Unowned,
            maniac);
        Assert.Equal(0, evalQuest.ClampHits);

        ContainerWeightResult evalAllOwned = ctx.WeightPipeline.EvaluateContainer(
            ctx.KeyCatalog.Keys,
            ContainerFamily.Jacket,
            l60AllOwned,
            maniac);
        Assert.Equal(evalQuest.LevelMassM1, evalAllOwned.LevelMassM1, precision: 9);

        // 3. Opt-in Section 3 ownedKeyMultiplier < 1.0 dampens standard multi-use keys while sparing all 43 curated keycard/limited-use/top-tier items
        ResolvedSettings maniacOptInDamp = ConfigLoader.Resolve(new KeysInLootConfig
        {
            Preset = "Maniac",
            OwnedKeyMultiplier = 0.50
        });
        Assert.Equal(0.50, dampFeature.Evaluate(questKey, target, l60AllOwned, maniacOptInDamp));
        foreach (KeyDescriptor exempt in ctx.KeyCatalog.Keys.Where(static k => k.ExemptFromDampening || k.MaxUses == 1 || k.Kind == KeyKind.Keycard))
        {
            Assert.Equal(1.0, dampFeature.Evaluate(exempt, target, l60AllOwned, maniacOptInDamp));
        }
    }

    [Fact]
    public async Task WishlistKeyBoost_And_RaidSnapshotProvider_ShouldFilterCatalogWishlist_PauseWhenOwnedOrWorn_EnforceTargetEligible8KeyTaper_AndProtectFikaSquads()
    {
        var snapshot = SptDatabaseLoader.LoadSyntheticFixture();
        var env = snapshot.CreateFreshEnvironment();
        var cfgProvider = new ConfigProvider(
            ConfigLoader.Resolve(new KeysInLootConfig
            {
                Preset = "Balanced",
                EnableWishlistKeyBoost = true,
                WishlistKeyBoostMultiplier = 2.5
            }),
            AppContext.BaseDirectory);
        var itemFilter = new ItemFilterService(env.ItemConfig);
        var keyCatalog = new KeyCatalog(cfgProvider, env.TemplateTable, itemFilter, TestLoggerProxy.Create<KeyCatalog>());
        keyCatalog.Hydrate();

        var dorm314Id = new MongoId("5780cf7f2459777de4559322");       // UltraRare Marked key (10 uses)
        var dorm206Id = new MongoId("5780cfa52459777dfb276eb1");       // Common key (25 uses)
        var redCardId = new MongoId("5c1d0efb86f7744baf2e7b7b");       // UltraRare Keycard (Safe-only on Balanced)
        var relaxationId = new MongoId("6582dbf0b8d7830efc45016f");    // cap=1 world key
        var skybridgeId = new MongoId("63a39e1d234195315d4020bd");     // cap=1 world key
        var gpuBarterId = new MongoId("57347ca924597744596b4e71");     // Non-key Hideout barter item
        var puzzleKeyId = new MongoId("67e183377c6c2011970f3149");     // 1 RUB uncataloged puzzle key

        // 1. RaidSnapshotProvider intersects PmcData.WishList with IKeyCatalog.ById (ignoring barter & 1 RUB puzzle items)
        //    while keeping the internal 5-arg test ctor non-throwing.
        var soloId = new MongoId("11111111111111111111beef");
        DateTimeOffset nowUtc = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        int dorm206MaxUses = keyCatalog.ById[dorm206Id].MaxUses;
        Assert.True(dorm206MaxUses > BalanceConstants.WornKeySpareUsesFloor + 1);
        SptProfile soloProfile = CreateProfile(
            soloId,
            "solo_wish",
            MemberCategory.Default,
            level: 22,
            items: [CreateKeyItem(dorm206Id, used: dorm206MaxUses - BalanceConstants.WornKeySpareUsesFloor)], // exact 2 uses remaining -> worn, wakes up!
            quests: []);
        soloProfile.CharacterData!.PmcData!.WishList = new Dictionary<MongoId, int>
        {
            [dorm314Id] = 0,
            [dorm206Id] = 1,
            [redCardId] = 0,
            [gpuBarterId] = 2,
            [puzzleKeyId] = 0
        };

        var saveServer = CreateSaveServerWithProfiles(new Dictionary<MongoId, SptProfile> { [soloId] = soloProfile });
        var activityService = CreateProfileActivityService(new Dictionary<MongoId, DateTimeOffset> { [soloId] = nowUtc });
        var tracker = new SessionRouteTracker(SptDatabaseLoader.CreateSptJsonUtil(), TestLoggerProxy.Create<SessionRouteTracker>());
        tracker.SetClockForTest(() => nowUtc);
        await tracker.HandleStaticAsync(BalanceConstants.LocalRaidStartRoute, """{"location":"bigmap"}""", soloId, "{}", CancellationToken.None);

        var legacy5ArgProvider = new RaidSnapshotProvider(
            saveServer, activityService, tracker, env.TemplateTable, TestLoggerProxy.Create<RaidSnapshotProvider>());
        legacy5ArgProvider.SetClockForTest(() => nowUtc);
        Assert.Empty(legacy5ArgProvider.Capture("bigmap").ActivePlayers[0].WishlistedKeyIds);

        var provider = new RaidSnapshotProvider(
            saveServer, activityService, tracker, env.TemplateTable, keyCatalog, TestLoggerProxy.Create<RaidSnapshotProvider>());
        provider.SetClockForTest(() => nowUtc);
        RaidSnapshot captured = provider.Capture("bigmap");
        PlayerRaidState pState = Assert.Single(captured.ActivePlayers);
        Assert.Equal(3, pState.WishlistedKeyIds.Count);
        Assert.Contains(dorm314Id, (IEnumerable<MongoId>)pState.WishlistedKeyIds);
        Assert.Contains(dorm206Id, (IEnumerable<MongoId>)pState.WishlistedKeyIds);
        Assert.Contains(redCardId, (IEnumerable<MongoId>)pState.WishlistedKeyIds);
        Assert.DoesNotContain(gpuBarterId, (IEnumerable<MongoId>)pState.WishlistedKeyIds);
        Assert.DoesNotContain(puzzleKeyId, (IEnumerable<MongoId>)pState.WishlistedKeyIds);

        // 2. Off by default -> 1.0x; enabled -> 2.5x while unowned or worn (<= 2 uses), pauses (1.0x) once owned,
        //    and in FIKA does NOT boost when the only player who wishlisted it already owns it.
        var feature = new WishlistKeyBoostFeature(keyCatalog);
        HashSet<MongoId> liveCapped = ContainerLootFeature.CollectLiveSingleCopyWorldCappedKeys(env.LocationConfig);
        var jacketTarget = new LootTarget(IsLooseLoot: false, ContainerFamily.Jacket, liveCapped);
        var safeTarget = new LootTarget(IsLooseLoot: false, ContainerFamily.Safe, liveCapped);
        var looseTarget = new LootTarget(IsLooseLoot: true);

        ResolvedSettings defaultOff = ConfigLoader.Resolve(new KeysInLootConfig { Preset = "Balanced" });
        ResolvedSettings wishOn = cfgProvider.Settings;

        Assert.Equal(1.0, feature.Evaluate(keyCatalog.ById[dorm314Id], jacketTarget, captured, defaultOff));
        Assert.Equal(2.5, feature.Evaluate(keyCatalog.ById[dorm314Id], jacketTarget, captured, wishOn), precision: 6);
        Assert.Equal(2.5, feature.Evaluate(keyCatalog.ById[dorm206Id], jacketTarget, captured, wishOn), precision: 6); // 2/25 worn wakes up!
        Assert.Equal(1.0, feature.Evaluate(keyCatalog.ById[redCardId], jacketTarget, captured, wishOn), precision: 6); // 0.0 outside Safe on Balanced
        Assert.Equal(2.5, feature.Evaluate(keyCatalog.ById[redCardId], safeTarget, captured, wishOn), precision: 6);   // Eligible in Safe!

        // FIKA ownership: P1 wishlisted & owns Dorm 314; P2 lacks Dorm 314 & did NOT wishlist it -> paused (1.0x).
        var fikaOnlyOwnerStarred = new RaidSnapshot(
            "bigmap",
            22,
            [
                new PlayerRaidState(22, FrozenSet<MongoId>.Empty, FrozenSet.Create(dorm314Id), FrozenSet.Create(dorm314Id)),
                new PlayerRaidState(22, FrozenSet<MongoId>.Empty, FrozenSet<MongoId>.Empty, FrozenSet<MongoId>.Empty)
            ]);
        Assert.Equal(1.0, feature.Evaluate(keyCatalog.ById[dorm314Id], jacketTarget, fikaOnlyOwnerStarred, wishOn));

        // FIKA ownership: P2 ALSO wishlisted Dorm 314 and lacks it -> boosted (2.5x)!
        var fikaTeammateNeeds = new RaidSnapshot(
            "bigmap",
            22,
            [
                new PlayerRaidState(22, FrozenSet<MongoId>.Empty, FrozenSet.Create(dorm314Id), FrozenSet.Create(dorm314Id)),
                new PlayerRaidState(22, FrozenSet<MongoId>.Empty, FrozenSet<MongoId>.Empty, FrozenSet.Create(dorm314Id))
            ]);
        Assert.Equal(2.5, feature.Evaluate(keyCatalog.ById[dorm314Id], jacketTarget, fikaTeammateNeeds, wishOn), precision: 6);

        // 3. Target-dependent 8-key taper & WeightPipeline.EvaluateContainer CappedWorldKeyIds propagation:
        //    Player stars 8 Rare non-capped keys + 6 Colored Keycards (0.0 in Balanced Jacket) + Relaxation + Skybridge (capped=1) = 16 keys!
        KeyDescriptor[] eightRareKeys = keyCatalog.Keys
            .Where(k => k.Rarity == KeyRarity.Rare && k.Kind == KeyKind.Key && !liveCapped.Contains(k.Id))
            .Take(8)
            .ToArray();
        KeyDescriptor[] sixColoredCards = keyCatalog.Keys
            .Where(k => k.Rarity == KeyRarity.UltraRare && k.Kind == KeyKind.Keycard && !liveCapped.Contains(k.Id))
            .Take(6)
            .ToArray();
        Assert.Equal(8, eightRareKeys.Length);
        Assert.Equal(6, sixColoredCards.Length);

        FrozenSet<MongoId> mixedSixteenWish = eightRareKeys.Select(static k => k.Id)
            .Concat(sixColoredCards.Select(static k => k.Id))
            .Append(relaxationId)
            .Append(skybridgeId)
            .ToFrozenSet();
        Assert.Equal(16, mixedSixteenWish.Count);

        var sixteenSnap = new RaidSnapshot(
            "tarkovstreets",
            22,
            [new PlayerRaidState(22, FrozenSet<MongoId>.Empty, FrozenSet<MongoId>.Empty, mixedSixteenWish)]);

        // On Balanced Jacket: K_p == 8 (Colored cards & Relaxation/Skybridge have w == 0) -> ALL 8 Rare keys get full 2.50x!
        foreach (KeyDescriptor rk in eightRareKeys)
        {
            Assert.Equal(2.5, feature.Evaluate(rk, jacketTarget, sixteenSnap, wishOn), precision: 6);
        }

        // Verify WeightPipeline.EvaluateContainer propagates cappedWorldKeyIds into LootTarget (not dropping 8 Rare keys below 2.5x):
        var pipeline = new WeightPipeline([
            new LevelProgressionFeature(),
            new HomeMapAffinityFeature(),
            new OwnedKeyDampeningFeature(env.TemplateTable),
            new ActiveQuestBoostFeature(),
            feature
        ]);
        var emptyWishSnap = new RaidSnapshot(
            "tarkovstreets",
            22,
            [new PlayerRaidState(22, FrozenSet<MongoId>.Empty, FrozenSet<MongoId>.Empty, FrozenSet<MongoId>.Empty)]);
        ContainerWeightResult baseJacket = pipeline.EvaluateContainer(keyCatalog.Keys, ContainerFamily.Jacket, emptyWishSnap, wishOn, liveCapped);
        ContainerWeightResult wishJacket = pipeline.EvaluateContainer(keyCatalog.Keys, ContainerFamily.Jacket, sixteenSnap, wishOn, liveCapped);
        int rareIdx0 = keyCatalog.Keys.ToList().FindIndex(k => k.Id == eightRareKeys[0].Id);
        Assert.Equal(2.5, wishJacket.FinalWeights[rareIdx0] / baseJacket.FinalWeights[rareIdx0], precision: 6);

        // On Loose: all 16 keys are eligible (K_p == 16) -> each gets 1 + 1.5 * (8 / 16) = 1.75x!
        Assert.Equal(1.75, feature.Evaluate(eightRareKeys[0], looseTarget, sixteenSnap, wishOn), precision: 6);
        Assert.Equal(1.75, feature.Evaluate(keyCatalog.ById[relaxationId], looseTarget, sixteenSnap, wishOn), precision: 6);

        // 4. Bulk 200-key solo taper & FIKA 2-key vs 200-key anti-griefing budget cap (sum_k bonus <= 8 * (mult - 1) = 12.0):
        KeyDescriptor[] twoHundredKeys = keyCatalog.Keys
            .Where(k => !liveCapped.Contains(k.Id) && !(k.Rarity == KeyRarity.UltraRare && k.Kind == KeyKind.Keycard))
            .Take(200)
            .ToArray();
        Assert.Equal(200, twoHundredKeys.Length);

        var soloSpamSnap = new RaidSnapshot(
            "bigmap",
            22,
            [new PlayerRaidState(22, FrozenSet<MongoId>.Empty, FrozenSet<MongoId>.Empty, twoHundredKeys.Select(static k => k.Id).ToFrozenSet())]);
        double soloSpamMult = feature.Evaluate(twoHundredKeys[0], jacketTarget, soloSpamSnap, wishOn);
        Assert.Equal(1.06, soloSpamMult, precision: 6); // 1.0 + 1.5 * (8 / 200) = 1.06

        FrozenSet<MongoId> p1Focused = FrozenSet.Create(twoHundredKeys[0].Id, twoHundredKeys[1].Id);
        FrozenSet<MongoId> p2Spam = twoHundredKeys.Select(static k => k.Id).ToFrozenSet(); // 200 keys overlapping both [0] and [1] -> S = 1.5 + 1.5 + 198 * 0.06 = 14.88 > 12.0
        var fikaAntiGriefSnap = new RaidSnapshot(
            "bigmap",
            22,
            [
                new PlayerRaidState(22, FrozenSet<MongoId>.Empty, FrozenSet<MongoId>.Empty, p1Focused),
                new PlayerRaidState(22, FrozenSet<MongoId>.Empty, FrozenSet<MongoId>.Empty, p2Spam)
            ]);
        double p1ProtectedMult = feature.Evaluate(twoHundredKeys[0], jacketTarget, fikaAntiGriefSnap, wishOn);
        double expectedScale = 12.0 / (3.0 + 198.0 * 0.06); // 12.0 / 14.88
        Assert.Equal(1.0 + 1.5 * expectedScale, p1ProtectedMult, precision: 6);
        Assert.True(p1ProtectedMult > 2.20); // Protected above 2.20x instead of diluted to 1.06x!

        double totalSquadBonus = keyCatalog.Keys.Sum(k => feature.Evaluate(k, jacketTarget, fikaAntiGriefSnap, wishOn) - 1.0);
        Assert.Equal(12.0, totalSquadBonus, precision: 6);
    }

    [Fact]
    public void QuestDiscovery_And_MidQuestHandoverSync_ShouldUnionFindAndHandoverQuests_IgnoreSellToTrader_AndSkipCompletedHandoversOnly()
    {
        var snapshot = SptDatabaseLoader.LoadSyntheticFixture();
        var env = snapshot.CreateFreshEnvironment();

        // Curated keys & modded key
        var dorm303Id = new MongoId("593aa4be86f77457f56379f8");     // Trust Regain (HandoverItem + FindItem)
        var zb014Id = new MongoId("591afe0186f77431bd616a11");       // Trust Regain (sibling key)
        var machineryId = new MongoId("5937ee6486f77408994ba448");   // Background Check (standalone FindItem)
        var moddedKeyId = new MongoId("aaaaaaaaaaaaaaaaaaaaab01");   // Uncurated modded key

        env.TemplateTable.Items[moddedKeyId] = new TemplateItem
        {
            Id = moddedKeyId,
            Name = "Modded_Quest_Key",
            Parent = BalanceConstants.KeyMechanicalBaseclassId,
            Type = "Item",
            Properties = new TemplateItemProperties { MaximumNumberOfUsage = 10, RarityPvE = "Rare" }
        };
        env.TemplateTable.Handbook!.Items!.Add(new HandbookItem
        {
            Id = moddedKeyId,
            ParentId = BalanceConstants.KeyMechanicalBaseclassId,
            Price = 50_000
        });

        var trustRegainId = new MongoId("59c9392986f7742f6923add2");
        var backgroundCheckId = new MongoId("5936da9e86f7742d65037edf");
        var moddedFindListQuestId = new MongoId("bbbbbbbbbbbbbbbbbbbb0001");
        var moddedHandoverItemQuestId = new MongoId("bbbbbbbbbbbbbbbbbbbb0002");
        var sellTraderQuestId = new MongoId("bbbbbbbbbbbbbbbbbbbb0003");

        var dorm303HandoverCondId = new MongoId("59c93d4e86f774496b698953");
        var zb014HandoverCondId = new MongoId("59c93d8086f7742a19140436");
        var machineryFindCondId = new MongoId("5975de1f86f7744ca53b7c82");
        var moddedHandoverCond1 = new MongoId("cccccccccccccccccccc0001");
        var moddedHandoverCond2 = new MongoId("cccccccccccccccccccc0002");

        var quests = new Dictionary<MongoId, Quest>
        {
            [trustRegainId] = CreateTestQuest(
                trustRegainId,
                "Trust Regain",
                [
                    CreateTestQuestCondition(dorm303HandoverCondId, "HandoverItem", [dorm303Id.ToString()], null, value: 1),
                    CreateTestQuestCondition(zb014HandoverCondId, "HandoverItem", [zb014Id.ToString()], null, value: 1)
                ]),
            [backgroundCheckId] = CreateTestQuest(
                backgroundCheckId,
                "Background Check",
                [
                    CreateTestQuestCondition(machineryFindCondId, "FindItem", [machineryId.ToString()], null, value: 1)
                ]),
            [moddedFindListQuestId] = CreateTestQuest(
                moddedFindListQuestId,
                "Modded Find List",
                [
                    CreateTestQuestCondition(new MongoId("cccccccccccccccccccc0010"), "FindItem", [moddedKeyId.ToString()], null, value: 1)
                ]),
            [moddedHandoverItemQuestId] = CreateTestQuest(
                moddedHandoverItemQuestId,
                "Modded Handover Item",
                [
                    CreateTestQuestCondition(moddedHandoverCond1, "HandoverItem", null, moddedKeyId.ToString(), value: 1),
                    CreateTestQuestCondition(moddedHandoverCond2, "HandoverItem", null, moddedKeyId.ToString(), value: 1)
                ]),
            [sellTraderQuestId] = CreateTestQuest(
                sellTraderQuestId,
                "Sell Key To Trader",
                [
                    CreateTestQuestCondition(new MongoId("cccccccccccccccccccc0020"), "SellItemToTrader", [dorm303Id.ToString(), moddedKeyId.ToString()], null, value: 1)
                ])
        };
        typeof(TemplateTable).GetProperty(nameof(TemplateTable.Quests))!.SetValue(env.TemplateTable, quests);

        var cfgProvider = new ConfigProvider(ConfigLoader.Resolve(new KeysInLootConfig { Preset = "Balanced" }), AppContext.BaseDirectory);
        var keyCatalog = new KeyCatalog(cfgProvider, env.TemplateTable, new ItemFilterService(env.ItemConfig), TestLoggerProxy.Create<KeyCatalog>());
        keyCatalog.Hydrate();

        // 1. KeyCatalog discovers FindItem (List) + HandoverItem (Item), unions onto QuestIds, and ignores SellItemToTrader
        KeyDescriptor moddedDesc = keyCatalog.ById[moddedKeyId];
        Assert.Contains(moddedFindListQuestId, (IEnumerable<MongoId>)moddedDesc.QuestIds);
        Assert.Contains(moddedHandoverItemQuestId, (IEnumerable<MongoId>)moddedDesc.QuestIds);
        Assert.DoesNotContain(sellTraderQuestId, (IEnumerable<MongoId>)moddedDesc.QuestIds);
        Assert.DoesNotContain(sellTraderQuestId, (IEnumerable<MongoId>)keyCatalog.ById[dorm303Id].QuestIds);

        // 2. Player has:
        //    - Trust Regain Started with Dorm 303 handed over (CompletedConditions), ZB-014 NOT handed over
        //    - Background Check Started with standalone FindItem completed (MUST NOT mark Machinery as completed!)
        //    - Modded Handover Item Started with ONLY 1 of 2 HandoverItem conditions completed (MUST NOT mark completed!)
        var playerId = new MongoId("11111111111111111111a1a1");
        DateTimeOffset now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);
        SptProfile prof = CreateProfile(
            playerId,
            "quest_hunter",
            MemberCategory.Default,
            level: 22,
            items: [],
            quests:
            [
                CreateQuestStatus(trustRegainId, QuestStatusEnum.Started, [dorm303HandoverCondId.ToString()]),
                CreateQuestStatus(backgroundCheckId, QuestStatusEnum.Started, [machineryFindCondId.ToString()]),
                CreateQuestStatus(moddedHandoverItemQuestId, QuestStatusEnum.Started, [moddedHandoverCond1.ToString()])
            ]);

        SaveServer saveServer = CreateSaveServerWithProfiles(new Dictionary<MongoId, SptProfile> { [playerId] = prof });
        ProfileActivityService activitySvc = CreateProfileActivityService(new Dictionary<MongoId, DateTimeOffset> { [playerId] = now });
        var tracker = new SessionRouteTracker(SptDatabaseLoader.CreateSptJsonUtil(), TestLoggerProxy.Create<SessionRouteTracker>());
        tracker.SetClockForTest(() => now);
        tracker.RecordRouteObservation(BalanceConstants.LocalRaidStartRoute, playerId, now);

        var snapProvider = new RaidSnapshotProvider(saveServer, activitySvc, tracker, env.TemplateTable, keyCatalog, TestLoggerProxy.Create<RaidSnapshotProvider>());
        snapProvider.SetClockForTest(() => now);
        RaidSnapshot raidSnap = snapProvider.Capture("bigmap");

        PlayerRaidState ps = Assert.Single(raidSnap.ActivePlayers);
        Assert.Contains(trustRegainId, (IEnumerable<MongoId>)ps.StartedQuestIds);
        Assert.Contains((trustRegainId, dorm303Id), (IEnumerable<(MongoId, MongoId)>)ps.CompletedHandoverQuestKeys);
        Assert.DoesNotContain((trustRegainId, zb014Id), (IEnumerable<(MongoId, MongoId)>)ps.CompletedHandoverQuestKeys);
        Assert.DoesNotContain((backgroundCheckId, machineryId), (IEnumerable<(MongoId, MongoId)>)ps.CompletedHandoverQuestKeys);
        Assert.DoesNotContain((moddedHandoverItemQuestId, moddedKeyId), (IEnumerable<(MongoId, MongoId)>)ps.CompletedHandoverQuestKeys);

        // 3. ActiveQuestBoostFeature skips Dorm 303 (already handed over) while still boosting ZB-014, Machinery, and Modded key
        var questFeature = new ActiveQuestBoostFeature();
        var target = new LootTarget(IsLooseLoot: false, ContainerFamily.Jacket);
        Assert.Equal(1.0, questFeature.Evaluate(keyCatalog.ById[dorm303Id], target, raidSnap, cfgProvider.Settings));
        Assert.Equal(3.0, questFeature.Evaluate(keyCatalog.ById[zb014Id], target, raidSnap, cfgProvider.Settings));
        Assert.Equal(3.0, questFeature.Evaluate(keyCatalog.ById[machineryId], target, raidSnap, cfgProvider.Settings));
        Assert.Equal(3.0, questFeature.Evaluate(moddedDesc, target, raidSnap, cfgProvider.Settings));

        // 4. RaidLootReceiptFeature.ResolveNeededQuestLabel skips handed-over Dorm 303 and still resolves ZB-014
        var receiptFeature = new RaidLootReceiptFeature(
            cfgProvider,
            keyCatalog,
            env.TemplateTable,
            env.LocationTable,
            env.LocationConfig,
            new ItemFilterService(env.ItemConfig),
            TestLoggerProxy.Create<RaidLootReceiptFeature>());
        Assert.Equal(string.Empty, receiptFeature.ResolveNeededQuestLabel(keyCatalog.ById[dorm303Id], raidSnap));
        Assert.Equal("Trust Regain", receiptFeature.ResolveNeededQuestLabel(keyCatalog.ById[zb014Id], raidSnap));
        Assert.Equal("Background Check", receiptFeature.ResolveNeededQuestLabel(keyCatalog.ById[machineryId], raidSnap));
    }

    private static TemplateTable CreateKeyTemplateTable(params (MongoId Id, MongoId ParentId, int? MaxUses)[] keyDefs)
    {
        var items = new Dictionary<MongoId, TemplateItem>
        {
            [BalanceConstants.KeyRootBaseclassId] = new TemplateItem
            {
                Id = BalanceConstants.KeyRootBaseclassId,
                Parent = new MongoId("54009119af1c881c07000029"),
                Type = "Node",
                Properties = new TemplateItemProperties()
            },
            [BalanceConstants.KeyMechanicalBaseclassId] = new TemplateItem
            {
                Id = BalanceConstants.KeyMechanicalBaseclassId,
                Parent = BalanceConstants.KeyRootBaseclassId,
                Type = "Node",
                Properties = new TemplateItemProperties()
            },
            [BalanceConstants.KeycardBaseclassId] = new TemplateItem
            {
                Id = BalanceConstants.KeycardBaseclassId,
                Parent = BalanceConstants.KeyRootBaseclassId,
                Type = "Node",
                Properties = new TemplateItemProperties()
            }
        };

        foreach (var (id, parentId, maxUses) in keyDefs)
        {
            items[id] = new TemplateItem
            {
                Id = id,
                Parent = parentId,
                Type = "Item",
                Properties = new TemplateItemProperties { MaximumNumberOfUsage = maxUses }
            };
        }

        var table = (TemplateTable)RuntimeHelpers.GetUninitializedObject(typeof(TemplateTable));
        PropertyInfo? itemsProp = typeof(TemplateTable).GetProperty(nameof(TemplateTable.Items));
        Assert.NotNull(itemsProp);
        itemsProp!.SetValue(table, items);
        return table;
    }

    private static QuestStatus CreateQuestStatus(
        MongoId questId,
        QuestStatusEnum status,
        List<string>? completedConditions = null) => new()
    {
        QId = questId,
        StartTime = 0,
        Status = status,
        StatusTimers = [],
        CompletedConditions = completedConditions
    };

    private static Quest CreateTestQuest(
        MongoId questId,
        string questName,
        List<QuestCondition> availableForFinish)
    {
        var quest = (Quest)RuntimeHelpers.GetUninitializedObject(typeof(Quest));
        string localeKey = $"{questId} name";
        quest.Id = questId;
        quest.Name = localeKey;
        quest.Localization = new Dictionary<string, Dictionary<string, string>>
        {
            ["en"] = new Dictionary<string, string> { [localeKey] = questName }
        };
        quest.Conditions = new QuestConditionTypes
        {
            AvailableForStart = [],
            AvailableForFinish = availableForFinish,
            Fail = []
        };
        return quest;
    }

    private static QuestCondition CreateTestQuestCondition(
        MongoId condId,
        string conditionType,
        List<string>? targetList,
        string? targetItem,
        double? value = 1.0,
        bool? onlyFoundInRaid = null)
    {
        var cond = (QuestCondition)RuntimeHelpers.GetUninitializedObject(typeof(QuestCondition));
        cond.Id = condId;
        cond.ConditionType = conditionType;
        cond.Target = new SPTarkov.Server.Core.Utils.Json.ListOrT<string>(targetList, targetItem);
        cond.Value = value;
        cond.OnlyFoundInRaid = onlyFoundInRaid;
        return cond;
    }

    private static Item CreateKeyItem(MongoId templateId, int? used) => new()
    {
        Id = new MongoId(),
        Template = templateId,
        Upd = used.HasValue ? new Upd { Key = new UpdKey { NumberOfUsages = used.Value } } : null
    };

    private static SptProfile CreateInvalidProfile(MongoId sessionId, string username)
    {
        var info = new ProfileInfoModel
        {
            ProfileId = sessionId,
            Username = username
        };
        FieldInfo? field = typeof(ProfileInfoModel).GetField("<InvalidOrUnloadableProfile>k__BackingField", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(field);
        field!.SetValue(info, true);
        return new SptProfile { ProfileInfo = info };
    }

    private static SptProfile CreateProfile(
        MongoId sessionId,
        string username,
        MemberCategory memberCategory,
        int level,
        List<Item> items,
        List<QuestStatus> quests) => new()
    {
        ProfileInfo = new ProfileInfoModel
        {
            ProfileId = sessionId,
            Username = username
        },
        CharacterData = new Characters
        {
            PmcData = new PmcData
            {
                Id = sessionId,
                SessionId = sessionId,
                Info = new PmcInfo
                {
                    Level = level,
                    MemberCategory = memberCategory
                },
                Inventory = new BotBaseInventory { Items = items },
                Quests = quests
            }
        }
    };

    private static SaveServer CreateSaveServerWithProfiles(Dictionary<MongoId, SptProfile> profiles)
    {
        var saveServer = (SaveServer)RuntimeHelpers.GetUninitializedObject(typeof(SaveServer));
        FieldInfo? field = typeof(SaveServer).GetField("profiles", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(field);
        field!.SetValue(saveServer, new ConcurrentDictionary<MongoId, SptProfile>(profiles));
        return saveServer;
    }

    private static ProfileActivityService CreateProfileActivityService(Dictionary<MongoId, DateTimeOffset> lastActiveBySession)
    {
        var service = new ProfileActivityService(
            new TimeUtil(),
            (SaveServer)RuntimeHelpers.GetUninitializedObject(typeof(SaveServer)));
        FieldInfo? field = typeof(ProfileActivityService).GetField("_activeProfiles", BindingFlags.NonPublic | BindingFlags.Instance);
        Assert.NotNull(field);
        var map = Assert.IsType<ConcurrentDictionary<MongoId, ProfileActivityData>>(field!.GetValue(service));
        foreach (var (sessionId, lastActiveUtc) in lastActiveBySession)
        {
            long ts = lastActiveUtc.ToUnixTimeSeconds();
            map[sessionId] = new ProfileActivityData
            {
                ClientStartedTimestamp = ts,
                LastActive = ts
            };
        }

        return service;
    }
}
