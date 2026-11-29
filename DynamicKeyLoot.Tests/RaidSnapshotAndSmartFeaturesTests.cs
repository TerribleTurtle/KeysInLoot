using System.Collections.Frozen;
using DynamicKeyLoot.Core;
using DynamicKeyLoot.Features;
using DynamicKeyLoot.Tests.Simulation;
using SPTarkov.Server.Core.Models.Common;

namespace DynamicKeyLoot.Tests;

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
            new(soloPlayerB, "player_b", 0, true, Level: 8, IsActiveWithinWindow: true, now.AddSeconds(-5), null, [(keyA, 9)], FrozenSet<MongoId>.Empty), // 9/10 used -> 1 remaining (worn, spared!)
            new(fikaHost, "host", 0, true, Level: 20, IsActiveWithinWindow: true, now.AddSeconds(-10), null, [(keyA, 2), (singleUseKey, 0)], FrozenSet<MongoId>.Empty),
            new(fikaGuest, "guest", 0, true, Level: 31, IsActiveWithinWindow: true, now.AddMinutes(-3), null, [(singleUseKey, 1)], FrozenSet<MongoId>.Empty), // 1/1 used -> exhausted!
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
        Assert.DoesNotContain(keyA, (IEnumerable<MongoId>)soloSnap.ActivePlayers[0].EligibleOwnedKeyIds); // 1/10 remaining is worn!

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

            Assert.Equal(2, fikaSnap.ActivePlayers.Length); // Only fikaHost (20) + fikaGuest (31); excludes both Headless, loggedOut, uninit!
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
    [InlineData(2, 1, false)]   // Worn 1/2 key (1 <= 1) -> spared!
    [InlineData(40, 37, true)]  // 3/40 remaining (> 2) -> eligible
    [InlineData(40, 38, false)] // 2/40 remaining (<= 2) -> spared!
    public void IsEligibleOwnedKey_ShouldEnforceExactDurabilityAndWornKeyBuffer(int maxUses, int used, bool expected)
    {
        Assert.Equal(expected, RaidSnapshotProvider.IsEligibleOwnedKey(maxUses, used));
    }

    [Fact]
    public void LevelProgressionFeature_ShouldInterpolateMonotonicallyAcrossTiers()
    {
        var settings = ConfigLoader.Resolve(new DynamicKeyLootConfig { Preset = "Balanced" }); // min=1, full=22, max=42
        KeyDescriptor MakeKey(KeyKind kind, KeyRarity rarity) => new(
            new MongoId(), "Test", kind, rarity, 40, true, false, false,
            FrozenSet<string>.Empty, FrozenSet<MongoId>.Empty, FrozenSet<string>.Empty);

        var commonKey = MakeKey(KeyKind.Key, KeyRarity.Common);
        var rareKey = MakeKey(KeyKind.Key, KeyRarity.Rare);
        var superRareKey = MakeKey(KeyKind.Key, KeyRarity.SuperRare);
        var apexKey = MakeKey(KeyKind.Key, KeyRarity.Apex);
        var superCard = MakeKey(KeyKind.Keycard, KeyRarity.SuperRare);
        var apexCard = MakeKey(KeyKind.Keycard, KeyRarity.Apex);

        int[] levels = [1, 10, 22, 32, 42, 60];
        foreach (var k in new[] { commonKey, rareKey, superRareKey, apexKey, superCard, apexCard })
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

        Assert.Equal(0.12, LevelProgressionFeature.EvaluateCurve(apexKey, 1, settings), precision: 6);
        Assert.Equal(1.0, LevelProgressionFeature.EvaluateCurve(apexKey, 22, settings), precision: 6);
        Assert.Equal(1.25, LevelProgressionFeature.EvaluateCurve(apexKey, 42, settings), precision: 6);
        Assert.Equal(1.25, LevelProgressionFeature.EvaluateCurve(apexCard, 60, settings), precision: 6);
    }

    [Fact]
    public async Task OwnedDampening_And_ActiveQuestBoost_ShouldRespectSquadIntersectionMultiKeyQuestsAndStackCap()
    {
        var snapshot = SptDatabaseLoader.LoadGoldenFixture();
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

        // Solo player has quest Started and ALREADY owns key1, but NOT key2 -> ONLY key2 gets 3.0x boost!
        var soloSnap = new RaidSnapshot(
            "shoreline",
            22,
            [new PlayerRaidState(22, FrozenSet.Create(questId), FrozenSet.Create(key1.Id))]);

        Assert.Equal(1.0, questFeature.Evaluate(key1, target, soloSnap, settings));
        Assert.Equal(3.0, questFeature.Evaluate(key2, target, soloSnap, settings));

        // FIKA co-op: Host owns standard key, Guest does NOT -> OwnedKeyDampening stays 1.0x until BOTH own it!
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

        // Jackpot / Keycard / 1-use keys remain at 1.0x even when all squadmates own them
        foreach (KeyDescriptor exemptKey in ctx.KeyCatalog.Keys.Where(k => k.MaxUses == 1 || k.Kind == KeyKind.Keycard || k.ExemptFromDampening))
        {
            var snapOwn = new RaidSnapshot(
                "bigmap",
                22,
                [new PlayerRaidState(22, FrozenSet<MongoId>.Empty, FrozenSet.Create(exemptKey.Id))]);
            Assert.Equal(1.0, dampFeature.Evaluate(exemptKey, target, snapOwn, settings));
        }

        // Verify MaxCombinedKeyMultiplier clamps extreme custom QuestBoost * LevelMult <= 15.0
        var highBoostSettings = ConfigLoader.Resolve(new DynamicKeyLootConfig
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
}
