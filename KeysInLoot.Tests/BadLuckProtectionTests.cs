using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Reflection;
using System.Runtime.CompilerServices;
using KeysInLoot.Core;
using KeysInLoot.Diagnostics;
using KeysInLoot.Features;
using KeysInLoot.Tests.Simulation;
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
using SPTarkov.Server.Core.Utils.Json;
using PmcInfo = SPTarkov.Server.Core.Models.Eft.Common.Tables.Info;
using ProfileInfoModel = SPTarkov.Server.Core.Models.Eft.Profile.Info;

namespace KeysInLoot.Tests;

[Collection("HarmonyLootReceipt")]
public sealed class BadLuckProtectionTests
{
    [Fact]
    public void BadLuckStateStore_ShouldBeLazyZeroDiskWhenUnused_PersistAtomically_AndRecoverFromCorruptFile()
    {
        string tempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"kil_blp_test_{Guid.NewGuid():N}");
        try
        {
            var (logger, recorder) = TestLoggerProxy.CreateRecording<BadLuckStateStore>();
            var store = new BadLuckStateStore(tempDir, logger);

            // Lazy: constructor touches zero files/directories on disk
            Assert.False(Directory.Exists(tempDir));

            var playerA = new MongoId("11111111111111111111aa01");
            var key1 = new MongoId("593aa4be86f77457f56379f8");
            var key2 = new MongoId("591afe0186f77431bd616a11");

            // Reading empty store still writes nothing to disk
            Assert.Equal(0, store.GetDryRaids(playerA, key1));
            Assert.False(Directory.Exists(tempDir));

            // Reconciling empty profile writes nothing to disk
            store.ReconcilePreRaid(playerA, static _ => false);
            Assert.False(Directory.Exists(tempDir));

            // Apply raid outcomes: key1 increments twice, key2 increments once then resets
            store.ApplyRaidOutcome(playerA, new HashSet<MongoId> { key1, key2 }, new HashSet<MongoId>());
            store.ApplyRaidOutcome(playerA, new HashSet<MongoId> { key1 }, new HashSet<MongoId> { key2 });

            Assert.Equal(2, store.GetDryRaids(playerA, key1));
            Assert.Equal(0, store.GetDryRaids(playerA, key2));
            Assert.True(File.Exists(System.IO.Path.Combine(tempDir, "bad_luck_state.json")));
            Assert.Empty(Directory.GetFiles(tempDir, "*.tmp"));

            // Fresh instance reloads persisted state across restart
            var reloaded = new BadLuckStateStore(tempDir, TestLoggerProxy.Create<BadLuckStateStore>());
            Assert.Equal(2, reloaded.GetDryRaids(playerA, key1));
            Assert.Equal(0, reloaded.GetDryRaids(playerA, key2));

            // Pre-raid reconcile prunes key1
            reloaded.ReconcilePreRaid(playerA, k => k != key1);
            Assert.Equal(0, reloaded.GetDryRaids(playerA, key1));
            var reloadedAfterPrune = new BadLuckStateStore(tempDir, TestLoggerProxy.Create<BadLuckStateStore>());
            Assert.Equal(0, reloadedAfterPrune.GetDryRaids(playerA, key1));

            // Corrupt JSON recovers safely with a warning and backs up the unreadable file
            string statePath = System.IO.Path.Combine(tempDir, "bad_luck_state.json");
            string backupPath = statePath + ".bak";
            const string corruptPayload = "{ invalid json !!!";
            File.WriteAllText(statePath, corruptPayload);
            var (corruptLogger, corruptRecorder) = TestLoggerProxy.CreateRecording<BadLuckStateStore>();
            var recovered = new BadLuckStateStore(tempDir, corruptLogger);
            Assert.Equal(0, recovered.GetDryRaids(playerA, key1));
            Assert.Contains(corruptRecorder.Entries, static e => e.Level == "Warning");
            Assert.True(File.Exists(backupPath));
            Assert.Equal(corruptPayload, File.ReadAllText(backupPath));

            // Unsupported future schemaVersion warns, backs up, and starts clean
            string unsupportedPayload = $$$$"""{"schemaVersion":99,"profiles":{"{{{{playerA}}}}":{"{{{{key1}}}}":7}}}""" ;
            File.WriteAllText(statePath, unsupportedPayload);
            var (versionLogger, versionRecorder) = TestLoggerProxy.CreateRecording<BadLuckStateStore>();
            var versionRecovered = new BadLuckStateStore(tempDir, versionLogger);
            Assert.Equal(0, versionRecovered.GetDryRaids(playerA, key1));
            Assert.Contains(versionRecorder.Entries, static e => e.Level == "Warning");
            Assert.True(File.Exists(backupPath));
            Assert.Equal(unsupportedPayload, File.ReadAllText(backupPath));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task SessionRouteTracker_BadLuckRaidEnd_ShouldHandleSoloSpaceServerId_Deaths_SecureContainer_Btr_Scav_FikaGuests_AndSpectators()
    {
        string tempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"kil_blp_route_{Guid.NewGuid():N}");
        try
        {
            var snapshot = SptDatabaseLoader.LoadSyntheticFixture();
            var env = snapshot.CreateFreshEnvironment();

            var bunkhouseId = new MongoId("5938144586f77473c2087145"); // Bad Rep Evidence (FindItem, non-FiR, 1-copy)
            var shturmanId = new MongoId("5d08d21286f774736e7c94c3");  // Woods Keeper (HandoverItem, onlyFoundInRaid: true, 1-copy)
            var labsCardId = new MongoId("5c94bbff86f7747ee735c08f");  // Colleagues - Part 3 (HandoverItem, onlyFoundInRaid: true, value: 10)
            var chek15Id = new MongoId("63a39fc0af870e651d58e6ae");    // House Arrest - Part 1 (20-use UltraRare mechanical key -> eligible!)
            var rustedId = new MongoId("64d4b23dc1b37504b41ac2b6");    // The Door (1-use UltraRare mechanical -> eligible even with SVM MaxUses=0!)
            var redCardId = new MongoId("5c1d0efb86f7744baf2e7b7b");   // A Key to Salvation (UltraRare Keycard -> excluded by default)
            var rbbkId = new MongoId("5d80c60f86f77440373c4ece");      // Marked key (The Bunker - Part 2 -> excluded by default)

            // Simulate SVM / UnbreakableKeys setting MaximumNumberOfUsage = 0 on Rusted bloody key & RB-BK!
            env.TemplateTable.Items[rustedId].Properties!.MaximumNumberOfUsage = 0;
            env.TemplateTable.Items[rbbkId].Properties!.MaximumNumberOfUsage = 0;

            var badRepQuestId = new MongoId("5967530a86f77462ba22226b");
            var woodsKeeperQuestId = new MongoId("5d25e2ee86f77443e35162ea");
            var colleagues3QuestId = new MongoId("5edac34d0bb72a50635c2bfa");
            var houseArrestQuestId = new MongoId("639135c3744e452011470807");
            var theDoorQuestId = new MongoId("64ee9df4496db64f9b7a4432");
            var salvationQuestId = new MongoId("6672ec2a2b6f3b71be794cc5");
            var bunker2QuestId = new MongoId("5ede567cfa6dc072ce15d6e3");

            var questsDb = new Dictionary<MongoId, Quest>
            {
                [badRepQuestId] = CreateTestQuest(badRepQuestId, "Bad Rep Evidence",
                    [CreateTestQuestCondition(new MongoId("5968941f86f7740d1570bbd2"), "FindItem", [bunkhouseId.ToString()], null, value: 1, onlyFoundInRaid: false)]),
                [woodsKeeperQuestId] = CreateTestQuest(woodsKeeperQuestId, "Woods Keeper",
                    [
                        CreateTestQuestCondition(new MongoId("5d2f464e498f71c8886f7656"), "FindItem", [shturmanId.ToString()], null, value: 1, onlyFoundInRaid: true),
                        CreateTestQuestCondition(new MongoId("5d272a0b86f7745ba2701532"), "HandoverItem", [shturmanId.ToString()], null, value: 1, onlyFoundInRaid: true)
                    ]),
                [colleagues3QuestId] = CreateTestQuest(colleagues3QuestId, "Colleagues - Part 3",
                    [
                        CreateTestQuestCondition(new MongoId("5f07025e27cec53d5d24fe25"), "FindItem", [labsCardId.ToString()], null, value: 10, onlyFoundInRaid: true),
                        CreateTestQuestCondition(new MongoId("5f04935cde3b9e0ecf03d864"), "HandoverItem", [labsCardId.ToString()], null, value: 10, onlyFoundInRaid: true)
                    ]),
                [houseArrestQuestId] = CreateTestQuest(houseArrestQuestId, "House Arrest - Part 1", []),
                [theDoorQuestId] = CreateTestQuest(theDoorQuestId, "The Door", []),
                [salvationQuestId] = CreateTestQuest(salvationQuestId, "A Key to Salvation",
                    [CreateTestQuestCondition(new MongoId("66742efcb6a664c20e32cc11"), "HandoverItem", [redCardId.ToString()], null, value: 1, onlyFoundInRaid: false)]),
                [bunker2QuestId] = CreateTestQuest(bunker2QuestId, "The Bunker - Part 2",
                    [CreateTestQuestCondition(new MongoId("5f04935cde3b9e0ecf039999"), "FindItem", [rbbkId.ToString()], null, value: 1, onlyFoundInRaid: false)])
            };
            typeof(TemplateTable).GetProperty(nameof(TemplateTable.Quests))!.SetValue(env.TemplateTable, questsDb);

            // 1. Disabled by default: zero disk writes on raid end!
            var disabledCfg = new ConfigProvider(ConfigLoader.Resolve(new KeysInLootConfig { Preset = "Balanced", EnableBadLuckProtection = false }), AppContext.BaseDirectory);
            var keyCatalog = new KeyCatalog(disabledCfg, env.TemplateTable, new ItemFilterService(env.ItemConfig), TestLoggerProxy.Create<KeyCatalog>());
            keyCatalog.Hydrate();

            var soloId = new MongoId("11111111111111111111bb01");
            var hostSpecId = new MongoId("22222222222222222222bb02");
            var guestId = new MongoId("33333333333333333333bb03");
            var guestSpecId = new MongoId("44444444444444444444bb04");
            var headlessId = new MongoId("55555555555555555555bb05");

            // Solo player has all 7 quests started, owns 1/10 FiR Labs card in Stash and 1 NON-FiR Shturman key in Stash
            var stashId = new MongoId("aaaaaaaaaaaaaaaaaaaa0001");
            var equipId = new MongoId("aaaaaaaaaaaaaaaaaaaa0002");
            var activeQuests = new List<QuestStatus>
            {
                CreateQuestStatus(badRepQuestId, QuestStatusEnum.Started),
                CreateQuestStatus(woodsKeeperQuestId, QuestStatusEnum.Started),
                CreateQuestStatus(colleagues3QuestId, QuestStatusEnum.Started),
                CreateQuestStatus(houseArrestQuestId, QuestStatusEnum.Started),
                CreateQuestStatus(theDoorQuestId, QuestStatusEnum.Started),
                CreateQuestStatus(salvationQuestId, QuestStatusEnum.Started),
                CreateQuestStatus(bunker2QuestId, QuestStatusEnum.Started)
            };

            SptProfile soloProf = CreateProfile(soloId, "solo_blp", MemberCategory.Default, 22,
                [
                    CreateInventoryItem(new MongoId("bbbbbbbbbbbbbbbbbbbb0001"), labsCardId, stashId.ToString(), "hideout", spawnedInSession: true, used: 0),
                    CreateInventoryItem(new MongoId("bbbbbbbbbbbbbbbbbbbb0002"), shturmanId, stashId.ToString(), "hideout", spawnedInSession: false, used: 0)
                ],
                activeQuests,
                equipmentId: equipId,
                stashId: stashId);
            SptProfile hostSpecProf = CreateProfile(hostSpecId, "host_spec", MemberCategory.Default, 22, [], activeQuests);
            SptProfile guestProf = CreateProfile(guestId, "fika_guest", MemberCategory.Default, 22, [], activeQuests);
            SptProfile guestSpecProf = CreateProfile(guestSpecId, "guest_spec", MemberCategory.Default, 22, [], activeQuests);
            SptProfile headlessProf = CreateProfile(headlessId, "headless_1", (MemberCategory)128, 1, [], activeQuests);

            var saveServer = CreateSaveServerWithProfiles(new Dictionary<MongoId, SptProfile>
            {
                [soloId] = soloProf,
                [hostSpecId] = hostSpecProf,
                [guestId] = guestProf,
                [guestSpecId] = guestSpecProf,
                [headlessId] = headlessProf
            });

            var storeDisabled = new BadLuckStateStore(tempDir, TestLoggerProxy.Create<BadLuckStateStore>());
            var trackerDisabled = new SessionRouteTracker(
                SptDatabaseLoader.CreateSptJsonUtil(), disabledCfg, keyCatalog, env.TemplateTable, saveServer, storeDisabled, TestLoggerProxy.Create<SessionRouteTracker>());
            await trackerDisabled.HandleStaticAsync("/client/match/local/start", """{"location":"bigmap","playerSide":"Pmc"}""", soloId, "{}", CancellationToken.None);
            await trackerDisabled.HandleStaticAsync("/client/match/local/end", """{"serverId":"bigmap.Pmc 1733391234","results":{"result":0,"playTime":600}}""", soloId, "{}", CancellationToken.None);
            Assert.False(Directory.Exists(tempDir));

            // 2. Enabled: test all raid-end rules!
            var enabledCfg = new ConfigProvider(ConfigLoader.Resolve(new KeysInLootConfig
            {
                Preset = "Balanced",
                EnableBadLuckProtection = true,
                BadLuckIncludeScavRaids = true,
                BadLuckIncludeMarkedAndKeycards = false
            }), AppContext.BaseDirectory);
            var store = new BadLuckStateStore(tempDir, TestLoggerProxy.Create<BadLuckStateStore>());
            var tracker = new SessionRouteTracker(
                SptDatabaseLoader.CreateSptJsonUtil(), enabledCfg, keyCatalog, env.TemplateTable, saveServer, store, TestLoggerProxy.Create<SessionRouteTracker>());

            DateTimeOffset clock = new(2026, 12, 5, 14, 0, 0, TimeSpan.Zero);
            tracker.SetClockForTest(() => clock);

            // 2a. Solo PMC SURVIVED with vanilla space-separated ServerId ("bigmap.Pmc 1733391234") + pre-existing Stash items in Results.Profile.Inventory
            //     Stash holds 1/10 FiR Labs card & 1 non-FiR Shturman -> MUST NOT reset either!
            await tracker.HandleStaticAsync("/client/match/local/start", """{"location":"bigmap"}""", soloId, "{}", CancellationToken.None);
            string soloSurvivedJson = $$$"""
            {
              "serverId": "bigmap.Pmc 1733391234",
              "results": {
                "result": 0,
                "playTime": 420,
                "profile": {
                  "Inventory": {
                    "equipment": "{{{equipId}}}",
                    "items": [
                      {"_id": "bbbbbbbbbbbbbbbbbbbb0001", "_tpl": "{{{labsCardId}}}", "parentId": "{{{stashId}}}", "slotId": "hideout", "upd": {"SpawnedInSession": true}},
                      {"_id": "bbbbbbbbbbbbbbbbbbbb0002", "_tpl": "{{{shturmanId}}}", "parentId": "{{{stashId}}}", "slotId": "hideout", "upd": {"SpawnedInSession": false}}
                    ]
                  }
                }
              }
            }
            """;
            await tracker.HandleStaticAsync("/client/match/local/end", soloSurvivedJson, soloId, "{}", CancellationToken.None);

            // Eligible quest keys increment to 1 (including Chek 15 & Rusted bloody even with MaxUses=0!); Marked/Keycards (Red Card & RB-BK) stay 0!
            Assert.Equal(1, store.GetDryRaids(soloId, bunkhouseId));
            Assert.Equal(1, store.GetDryRaids(soloId, shturmanId));
            Assert.Equal(1, store.GetDryRaids(soloId, labsCardId));
            Assert.Equal(1, store.GetDryRaids(soloId, chek15Id));
            Assert.Equal(1, store.GetDryRaids(soloId, rustedId));
            Assert.Equal(0, store.GetDryRaids(soloId, redCardId));
            Assert.Equal(0, store.GetDryRaids(soloId, rbbkId));

            // Duplicate /end without new /start MUST NOT double-increment!
            await tracker.HandleStaticAsync("/client/match/local/end", soloSurvivedJson, soloId, "{}", CancellationToken.None);
            Assert.Equal(1, store.GetDryRaids(soloId, bunkhouseId));

            // 2b. LEFT, RUNNER, and short KILLED (< 180s) MUST NOT increment!
            foreach (string ignoredEnd in new[]
                     {
                         """{"serverId":"bigmap.Pmc 1733391235","results":{"result":"Left","playTime":600}}""",
                         """{"serverId":"bigmap.Pmc 1733391236","results":{"result":"Runner","playTime":600}}""",
                         """{"serverId":"bigmap.Pmc 1733391237","results":{"result":"Killed","playTime":15}}"""
                     })
            {
                await tracker.HandleStaticAsync("/client/match/local/start", """{"location":"bigmap","playerSide":"Pmc"}""", soloId, "{}", CancellationToken.None);
                await tracker.HandleStaticAsync("/client/match/local/end", ignoredEnd, soloId, "{}", CancellationToken.None);
            }
            Assert.Equal(1, store.GetDryRaids(soloId, bunkhouseId));

            // 2c. PMC KILLED with playTime=240s (>= 180s):
            //     - FiR Chek 15 in dead Pockets -> MUST NOT reset (deleted on death!) -> increments 1 -> 2
            //     - FiR Bunkhouse inside SecuredContainer -> Docs case (BFS) -> non-FiR quest -> RESETS to 0!
            //     - FiR Shturman inside SecuredContainer -> Docs case (BFS) -> onlyFoundInRaid:true -> MUST NOT reset (death strips FiR!) -> increments 1 -> 2
            //     - FiR Labs card in TransferItems["656f0f98d80a697f855d34b1_btr"] -> BTR delivery survives death -> RESETS to 0!
            await tracker.HandleStaticAsync("/client/match/local/start", """{"location":"bigmap","playerSide":"Pmc"}""", soloId, "{}", CancellationToken.None);
            string pmcDeathJson = $$$"""
            {
              "serverId": "bigmap.Pmc 1733391238",
              "results": {
                "result": 1,
                "playTime": 240,
                "profile": {
                  "Inventory": {
                    "equipment": "{{{equipId}}}",
                    "items": [
                      {"_id": "cccccccccccccccccccc0001", "_tpl": "557ffd194bdc2d28148b457f", "parentId": "{{{equipId}}}", "slotId": "Pockets"},
                      {"_id": "cccccccccccccccccccc0002", "_tpl": "{{{chek15Id}}}", "parentId": "cccccccccccccccccccc0001", "slotId": "pocket1", "upd": {"SpawnedInSession": true}},
                      {"_id": "cccccccccccccccccccc0003", "_tpl": "5857a8bc2459772bad15db29", "parentId": "{{{equipId}}}", "slotId": "SecuredContainer"},
                      {"_id": "cccccccccccccccccccc0004", "_tpl": "590c60fc86f77412b13fddcf", "parentId": "cccccccccccccccccccc0003", "slotId": "main"},
                      {"_id": "cccccccccccccccccccc0005", "_tpl": "{{{bunkhouseId}}}", "parentId": "cccccccccccccccccccc0004", "slotId": "main", "upd": {"SpawnedInSession": true}},
                      {"_id": "cccccccccccccccccccc0006", "_tpl": "{{{shturmanId}}}", "parentId": "cccccccccccccccccccc0004", "slotId": "main", "upd": {"SpawnedInSession": true}}
                    ]
                  }
                }
              },
              "transferItems": {
                "656f0f98d80a697f855d34b1_btr": [
                  {"_id": "dddddddddddddddddddd0001", "_tpl": "{{{labsCardId}}}", "upd": {"SpawnedInSession": true}}
                ]
              }
            }
            """;
            await tracker.HandleStaticAsync("/client/match/local/end", pmcDeathJson, soloId, "{}", CancellationToken.None);
            Assert.Equal(0, store.GetDryRaids(soloId, bunkhouseId));
            Assert.Equal(2, store.GetDryRaids(soloId, shturmanId));
            Assert.Equal(0, store.GetDryRaids(soloId, labsCardId));
            Assert.Equal(2, store.GetDryRaids(soloId, chek15Id));
            Assert.Equal(2, store.GetDryRaids(soloId, rustedId));

            // 2d. Player Scav raid (ServerId "bigmap.Savage 1733391239", empty Scav Results.Profile.Quests):
            //     - Reads PMC quests from SaveServer!
            //     - Scav KILLED (playTime=200s) with FiR Chek 15 in Scav pockets -> Scav loses 100%, MUST NOT reset -> increments 2 -> 3
            await tracker.HandleStaticAsync("/client/match/local/start", """{"location":"bigmap","playerSide":"Savage"}""", soloId, "{}", CancellationToken.None);
            string scavDeathJson = $$$"""
            {
              "serverId": "bigmap.Savage 1733391239",
              "results": {
                "result": 1,
                "playTime": 200,
                "profile": {
                  "Quests": [],
                  "Inventory": {
                    "equipment": "eeeeeeeeeeeeeeeeeeee0001",
                    "items": [
                      {"_id": "eeeeeeeeeeeeeeeeeeee0002", "_tpl": "{{{chek15Id}}}", "parentId": "eeeeeeeeeeeeeeeeeeee0001", "slotId": "SecuredContainer", "upd": {"SpawnedInSession": true}}
                    ]
                  }
                }
              }
            }
            """;
            await tracker.HandleStaticAsync("/client/match/local/end", scavDeathJson, soloId, "{}", CancellationToken.None);
            Assert.Equal(3, store.GetDryRaids(soloId, chek15Id));

            //     - Scav SURVIVED with FiR Shturman in Scav Equipment -> RESETS Shturman to 0, increments Chek 15 3 -> 4!
            await tracker.HandleStaticAsync("/client/match/local/start", """{"location":"woods","playerSide":"Savage"}""", soloId, "{}", CancellationToken.None);
            string scavSurvivedJson = $$$"""
            {
              "serverId": "woods.Savage 1733391240",
              "results": {
                "result": 0,
                "playTime": 350,
                "profile": {
                  "Quests": [],
                  "Inventory": {
                    "equipment": "eeeeeeeeeeeeeeeeeeee0001",
                    "items": [
                      {"_id": "eeeeeeeeeeeeeeeeeeee0003", "_tpl": "{{{shturmanId}}}", "parentId": "eeeeeeeeeeeeeeeeeeee0001", "slotId": "Pockets", "upd": {"SpawnedInSession": true}}
                    ]
                  }
                }
              }
            }
            """;
            await tracker.HandleStaticAsync("/client/match/local/end", scavSurvivedJson, soloId, "{}", CancellationToken.None);
            Assert.Equal(0, store.GetDryRaids(soloId, shturmanId));
            Assert.Equal(4, store.GetDryRaids(soloId, chek15Id));

            // 2e. FIKA co-op: paired skipLootGeneration guest DOES tick (even on TRANSIT, while preserving FIKA transit state!),
            //     Host spectator (/fika/raid/create isSpectator:true), Guest spectator (/fika/update/addplayer isSpectator:true), and Headless are SKIPPED!
            await tracker.HandleStaticAsync("/fika/raid/create", $$$"""{"serverId":"{{{hostSpecId}}}","isSpectator":true}""", hostSpecId, "{}", CancellationToken.None);
            await tracker.HandleStaticAsync("/client/match/local/start", """{"location":"bigmap","playerSide":"Pmc"}""", hostSpecId, "{}", CancellationToken.None);
            await tracker.HandleStaticAsync("/client/match/local/end", """{"serverId":"bigmap.Pmc.1733391250","results":{"result":1,"playTime":300}}""", hostSpecId, "{}", CancellationToken.None);
            Assert.Equal(0, store.GetDryRaids(hostSpecId, chek15Id));

            // Normal FIKA guest + guest spectator + Headless
            await tracker.HandleStaticAsync("/fika/raid/join", $$$"""{"serverId":"{{{hostSpecId}}}","profileId":"{{{guestId}}}"}""", guestId, "{}", CancellationToken.None);
            await tracker.HandleStaticAsync("/client/match/local/start", """{"location":"bigmap","playerSide":"Pmc","sptSkipLootGeneration":true}""", guestId, "{}", CancellationToken.None);
            await tracker.HandleStaticAsync("/client/match/local/end", """{"serverId":"bigmap.Pmc.1733391251","results":{"result":5,"playTime":120},"locationTransit":{"location":"factory4_day"}}""", guestId, "{}", CancellationToken.None);
            Assert.Equal(1, store.GetDryRaids(guestId, chek15Id));

            await tracker.HandleStaticAsync("/fika/raid/join", $$$"""{"serverId":"{{{hostSpecId}}}","profileId":"{{{guestSpecId}}}"}""", guestSpecId, "{}", CancellationToken.None);
            await tracker.HandleStaticAsync("/client/match/local/start", """{"location":"bigmap","playerSide":"Pmc","sptSkipLootGeneration":true}""", guestSpecId, "{}", CancellationToken.None);
            await tracker.HandleStaticAsync("/fika/update/addplayer", $$$"""{"serverId":"{{{hostSpecId}}}","profileId":"{{{guestSpecId}}}","isSpectator":true}""", guestSpecId, "{}", CancellationToken.None);
            await tracker.HandleStaticAsync("/client/match/local/end", """{"serverId":"bigmap.Pmc.1733391252","results":{"result":1,"playTime":300}}""", guestSpecId, "{}", CancellationToken.None);
            Assert.Equal(0, store.GetDryRaids(guestSpecId, chek15Id));

            // Stale spectator marker (disconnect without /end or /leave) MUST clear on next /fika/raid/join!
            await tracker.HandleStaticAsync("/fika/update/addplayer", $$$"""{"serverId":"{{{hostSpecId}}}","profileId":"{{{guestSpecId}}}","isSpectator":true}""", guestSpecId, "{}", CancellationToken.None);
            await tracker.HandleStaticAsync("/fika/raid/join", $$$"""{"serverId":"{{{hostSpecId}}}","profileId":"{{{guestSpecId}}}"}""", guestSpecId, "{}", CancellationToken.None);
            await tracker.HandleStaticAsync("/client/match/local/start", """{"location":"bigmap","playerSide":"Pmc","sptSkipLootGeneration":true}""", guestSpecId, "{}", CancellationToken.None);
            await tracker.HandleStaticAsync("/client/match/local/end", """{"serverId":"bigmap.Pmc.1733391254","results":{"result":0,"playTime":300}}""", guestSpecId, "{}", CancellationToken.None);
            Assert.Equal(1, store.GetDryRaids(guestSpecId, chek15Id));

            await tracker.HandleStaticAsync("/client/match/local/start", """{"location":"bigmap","playerSide":"Pmc"}""", headlessId, "{}", CancellationToken.None);
            await tracker.HandleStaticAsync("/client/match/local/end", """{"serverId":"bigmap.Pmc.1733391253","results":{"result":0,"playTime":300}}""", headlessId, "{}", CancellationToken.None);
            Assert.Equal(0, store.GetDryRaids(headlessId, chek15Id));

            // FIKA leave-before-end ordering: host and guest send /fika/raid/leave BEFORE /client/match/local/end
            // Both non-spectators must still record their dry raids, while a leaving spectator stays skipped!
            int soloBeforeLeaveOrder = store.GetDryRaids(soloId, chek15Id);
            int guestBeforeLeaveOrder = store.GetDryRaids(guestId, chek15Id);
            int guestSpecBeforeLeaveOrder = store.GetDryRaids(guestSpecId, chek15Id);

            await tracker.HandleStaticAsync("/fika/raid/create", $$$"""{"serverId":"{{{soloId}}}"}""", soloId, "{}", CancellationToken.None);
            await tracker.HandleStaticAsync("/client/match/local/start", """{"location":"bigmap","playerSide":"Pmc"}""", soloId, "{}", CancellationToken.None);
            await tracker.HandleStaticAsync("/fika/raid/join", $$$"""{"serverId":"{{{soloId}}}","profileId":"{{{guestId}}}"}""", guestId, "{}", CancellationToken.None);
            await tracker.HandleStaticAsync("/client/match/local/start", """{"location":"bigmap","playerSide":"Pmc","sptSkipLootGeneration":true}""", guestId, "{}", CancellationToken.None);
            await tracker.HandleStaticAsync("/fika/raid/join", $$$"""{"serverId":"{{{soloId}}}","profileId":"{{{guestSpecId}}}"}""", guestSpecId, "{}", CancellationToken.None);
            await tracker.HandleStaticAsync("/client/match/local/start", """{"location":"bigmap","playerSide":"Pmc","sptSkipLootGeneration":true}""", guestSpecId, "{}", CancellationToken.None);
            await tracker.HandleStaticAsync("/fika/update/addplayer", $$$"""{"serverId":"{{{soloId}}}","profileId":"{{{guestSpecId}}}","isSpectator":true}""", guestSpecId, "{}", CancellationToken.None);

            // Host leaves first (clearing server FIKA mappings), then guest and spectator leave, THEN /end arrives for all three
            await tracker.HandleStaticAsync("/fika/raid/leave", $$$"""{"serverId":"{{{soloId}}}","profileId":"{{{soloId}}}"}""", soloId, "{}", CancellationToken.None);
            await tracker.HandleStaticAsync("/fika/raid/leave", $$$"""{"serverId":"{{{soloId}}}","profileId":"{{{guestId}}}"}""", guestId, "{}", CancellationToken.None);
            await tracker.HandleStaticAsync("/fika/raid/leave", $$$"""{"serverId":"{{{soloId}}}","profileId":"{{{guestSpecId}}}"}""", guestSpecId, "{}", CancellationToken.None);

            await tracker.HandleStaticAsync("/client/match/local/end", """{"serverId":"bigmap.Pmc.1733391260","results":{"result":0,"playTime":300}}""", soloId, "{}", CancellationToken.None);
            await tracker.HandleStaticAsync("/client/match/local/end", """{"serverId":"bigmap.Pmc.1733391260","results":{"result":0,"playTime":300}}""", guestId, "{}", CancellationToken.None);
            await tracker.HandleStaticAsync("/client/match/local/end", """{"serverId":"bigmap.Pmc.1733391260","results":{"result":0,"playTime":300}}""", guestSpecId, "{}", CancellationToken.None);

            Assert.Equal(soloBeforeLeaveOrder + 1, store.GetDryRaids(soloId, chek15Id));
            Assert.Equal(guestBeforeLeaveOrder + 1, store.GetDryRaids(guestId, chek15Id));
            Assert.Equal(guestSpecBeforeLeaveOrder, store.GetDryRaids(guestSpecId, chek15Id));

            // 2f. badLuckIncludeScavRaids: false ignores Scav raids
            var noScavCfg = new ConfigProvider(ConfigLoader.Resolve(new KeysInLootConfig
            {
                Preset = "Balanced",
                EnableBadLuckProtection = true,
                BadLuckIncludeScavRaids = false
            }), AppContext.BaseDirectory);
            var noScavTracker = new SessionRouteTracker(
                SptDatabaseLoader.CreateSptJsonUtil(), noScavCfg, keyCatalog, env.TemplateTable, saveServer, store, TestLoggerProxy.Create<SessionRouteTracker>());
            await noScavTracker.HandleStaticAsync("/client/match/local/start", """{"location":"bigmap","playerSide":"Savage"}""", soloId, "{}", CancellationToken.None);
            await noScavTracker.HandleStaticAsync("/client/match/local/end", """{"serverId":"bigmap.Savage 1733391299","results":{"result":0,"playTime":400}}""", soloId, "{}", CancellationToken.None);
            Assert.Equal(soloBeforeLeaveOrder + 1, store.GetDryRaids(soloId, chek15Id));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void QuestBadLuckFeature_WeightPipelineHeadroom_PreRaidReset_AndFikaFirRules_ShouldBehaveExactlyAsDesigned()
    {
        string tempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"kil_blp_feat_{Guid.NewGuid():N}");
        try
        {
            var snapshot = SptDatabaseLoader.LoadSyntheticFixture();
            var env = snapshot.CreateFreshEnvironment();

            var dorm303Id = new MongoId("593aa4be86f77457f56379f8");    // Trust Regain (non-FiR)
            var shturmanId = new MongoId("5d08d21286f774736e7c94c3");   // Woods Keeper (onlyFoundInRaid: true, 1-copy)
            var labsCardId = new MongoId("5c94bbff86f7747ee735c08f");   // Colleagues - Part 3 (onlyFoundInRaid: true, 10-copy)
            var chek15Id = new MongoId("63a39fc0af870e651d58e6ae");     // House Arrest - Part 1 (20-use UltraRare mechanical)
            var redCardId = new MongoId("5c1d0efb86f7744baf2e7b7b");    // UltraRare Keycard
            var dorm314Id = new MongoId("5780cf7f2459777de4559322");    // Marked key

            var trustRegainId = new MongoId("59c9392986f7742f6923add2");
            var woodsKeeperId = new MongoId("5d25e2ee86f77443e35162ea");
            var colleagues3Id = new MongoId("5edac34d0bb72a50635c2bfa");
            var houseArrestId = new MongoId("639135c3744e452011470807");
            var salvationId = new MongoId("6672ec2a2b6f3b71be794cc5");
            var dorm303HandoverCond = new MongoId("59c93d4e86f774496b698953");

            var questsDb = new Dictionary<MongoId, Quest>
            {
                [trustRegainId] = CreateTestQuest(trustRegainId, "Trust Regain",
                    [CreateTestQuestCondition(dorm303HandoverCond, "HandoverItem", [dorm303Id.ToString()], null, value: 1, onlyFoundInRaid: false)]),
                [woodsKeeperId] = CreateTestQuest(woodsKeeperId, "Woods Keeper",
                    [CreateTestQuestCondition(new MongoId("5d272a0b86f7745ba2701532"), "HandoverItem", [shturmanId.ToString()], null, value: 1, onlyFoundInRaid: true)]),
                [colleagues3Id] = CreateTestQuest(colleagues3Id, "Colleagues - Part 3",
                    [CreateTestQuestCondition(new MongoId("5f04935cde3b9e0ecf03d864"), "HandoverItem", [labsCardId.ToString()], null, value: 10, onlyFoundInRaid: true)]),
                [houseArrestId] = CreateTestQuest(houseArrestId, "House Arrest - Part 1", []),
                [salvationId] = CreateTestQuest(salvationId, "A Key to Salvation",
                    [CreateTestQuestCondition(new MongoId("66742efcb6a664c20e32cc11"), "HandoverItem", [redCardId.ToString()], null, value: 1, onlyFoundInRaid: false)])
            };
            typeof(TemplateTable).GetProperty(nameof(TemplateTable.Quests))!.SetValue(env.TemplateTable, questsDb);

            var cfgBlpOn = ConfigLoader.Resolve(new KeysInLootConfig
            {
                Preset = "Casual",
                EnableBadLuckProtection = true,
                BadLuckGraceRaids = 3,
                BadLuckStepPerRaid = 0.5,
                BadLuckMaxMultiplier = 5.0,
                BadLuckIncludeMarkedAndKeycards = false
            });
            var cfgBlpOff = ConfigLoader.Resolve(new KeysInLootConfig
            {
                Preset = "Casual",
                EnableBadLuckProtection = false
            });
            var cfgMarkedAndCardsOn = ConfigLoader.Resolve(new KeysInLootConfig
            {
                Preset = "Balanced",
                EnableBadLuckProtection = true,
                BadLuckIncludeMarkedAndKeycards = true
            });

            var cfgProvider = new ConfigProvider(cfgBlpOn, AppContext.BaseDirectory);
            var keyCatalog = new KeyCatalog(cfgProvider, env.TemplateTable, new ItemFilterService(env.ItemConfig), TestLoggerProxy.Create<KeyCatalog>());
            keyCatalog.Hydrate();

            var blpFeature = new QuestBadLuckFeature();
            var jacketTarget = new LootTarget(IsLooseLoot: false, ContainerFamily.Jacket);

            // 1. Curve math: dry 1..3 -> 1.0x, 4 -> 1.5x, 5 -> 2.0x, 11 -> 5.0x, 20 -> 5.0x
            Assert.Equal(1.0, QuestBadLuckFeature.ComputeMultiplier(0, cfgBlpOn), precision: 6);
            Assert.Equal(1.0, QuestBadLuckFeature.ComputeMultiplier(3, cfgBlpOn), precision: 6);
            Assert.Equal(1.5, QuestBadLuckFeature.ComputeMultiplier(4, cfgBlpOn), precision: 6);
            Assert.Equal(2.0, QuestBadLuckFeature.ComputeMultiplier(5, cfgBlpOn), precision: 6);
            Assert.Equal(5.0, QuestBadLuckFeature.ComputeMultiplier(11, cfgBlpOn), precision: 6);
            Assert.Equal(5.0, QuestBadLuckFeature.ComputeMultiplier(20, cfgBlpOn), precision: 6);

            // 2. Structural Marked/Keycard filter: 7 Marked keys + 7 UltraRare Keycards blocked when includeMarkedAndKeycards=false; Chek 15 included!
            Assert.Equal(7, BalanceConstants.MarkedKeyIds.Count);
            Assert.True(QuestBadLuckFeature.IsExcludedMarkedOrKeycard(keyCatalog.ById[redCardId], includeMarkedAndKeycards: false));
            Assert.True(QuestBadLuckFeature.IsExcludedMarkedOrKeycard(keyCatalog.ById[dorm314Id], includeMarkedAndKeycards: false));
            Assert.False(QuestBadLuckFeature.IsExcludedMarkedOrKeycard(keyCatalog.ById[chek15Id], includeMarkedAndKeycards: false));
            Assert.False(QuestBadLuckFeature.IsExcludedMarkedOrKeycard(keyCatalog.ById[redCardId], includeMarkedAndKeycards: true));

            // 3. WeightPipeline ceiling headroom:
            //    Casual Level 34 (1.35x) * ActiveQuest (4.0x) * BLP (5.0x at 11 dry) = 27.0x -> unclipped under 30.0x BLP headroom!
            //    With Wishlist (2.5x) added -> 67.5x -> clamped at 30.0x!
            //    With BLP disabled -> clamped at 15.0x even if QuestKeyBoostMultiplier = 20.0!
            var pipeline = new WeightPipeline([
                new LevelProgressionFeature(),
                new HomeMapAffinityFeature(),
                new OwnedKeyDampeningFeature(env.TemplateTable),
                new ActiveQuestBoostFeature(),
                new WishlistKeyBoostFeature(keyCatalog),
                blpFeature
            ]);

            var drySnap = new RaidSnapshot(
                "tarkovstreets",
                34,
                [
                    new PlayerRaidState(
                        Level: 34,
                        StartedQuestIds: FrozenSet.Create(houseArrestId),
                        EligibleOwnedKeyIds: FrozenSet<MongoId>.Empty,
                        WishlistedKeyIds: FrozenSet<MongoId>.Empty,
                        CompletedHandoverQuestKeys: FrozenSet<(MongoId, MongoId)>.Empty,
                        EligibleOwnedFirKeyIds: FrozenSet<MongoId>.Empty,
                        FirRequiredQuestKeyIds: FrozenSet<MongoId>.Empty,
                        MultiCopyRequiredQuestKeyIds: FrozenSet<MongoId>.Empty,
                        BadLuckDryRaidsByKey: new Dictionary<MongoId, int> { [chek15Id] = 11 }.ToFrozenDictionary())
                ]);

            double looseBlp27 = pipeline.EvaluateLooseMultiplier(keyCatalog.ById[chek15Id], drySnap, cfgBlpOn, out bool clamped27);
            Assert.False(clamped27);
            Assert.Equal(1.35 * 4.0 * 5.0, looseBlp27, precision: 6);

            var cfgBlpWithWish = ConfigLoader.Resolve(new KeysInLootConfig
            {
                Preset = "Casual",
                EnableBadLuckProtection = true,
                EnableWishlistKeyBoost = true,
                WishlistKeyBoostMultiplier = 2.5
            });
            var dryWishSnap = new RaidSnapshot(
                "tarkovstreets",
                34,
                [
                    drySnap.ActivePlayers[0] with { WishlistedKeyIds = FrozenSet.Create(chek15Id) }
                ]);
            double looseBlpClamped30 = pipeline.EvaluateLooseMultiplier(keyCatalog.ById[chek15Id], dryWishSnap, cfgBlpWithWish, out bool clamped30);
            Assert.True(clamped30);
            Assert.Equal(30.0, looseBlpClamped30, precision: 6);

            var cfgDisabledExtremeQuest = ConfigLoader.Resolve(new KeysInLootConfig
            {
                Preset = "Casual",
                EnableBadLuckProtection = false,
                QuestKeyBoostMultiplier = 20.0
            });
            double looseOffClamped15 = pipeline.EvaluateLooseMultiplier(keyCatalog.ById[chek15Id], drySnap, cfgDisabledExtremeQuest, out bool clamped15);
            Assert.True(clamped15);
            Assert.Equal(15.0, looseOffClamped15, precision: 6);

            // 4. FIKA co-op: non-FiR pauses when teammate owns copy; onlyFoundInRaid:true does NOT pause when teammate owns copy; max dry streak wins!
            var fikaSnap = new RaidSnapshot(
                "woods",
                22,
                [
                    new PlayerRaidState(
                        Level: 22,
                        StartedQuestIds: FrozenSet.Create(trustRegainId, woodsKeeperId),
                        EligibleOwnedKeyIds: FrozenSet<MongoId>.Empty,
                        WishlistedKeyIds: FrozenSet<MongoId>.Empty,
                        CompletedHandoverQuestKeys: FrozenSet<(MongoId, MongoId)>.Empty,
                        EligibleOwnedFirKeyIds: FrozenSet<MongoId>.Empty,
                        FirRequiredQuestKeyIds: FrozenSet.Create(shturmanId),
                        MultiCopyRequiredQuestKeyIds: FrozenSet<MongoId>.Empty,
                        BadLuckDryRaidsByKey: new Dictionary<MongoId, int> { [dorm303Id] = 7, [shturmanId] = 7 }.ToFrozenDictionary()),
                    new PlayerRaidState(
                        Level: 22,
                        StartedQuestIds: FrozenSet.Create(woodsKeeperId),
                        EligibleOwnedKeyIds: FrozenSet.Create(dorm303Id, shturmanId),
                        WishlistedKeyIds: FrozenSet<MongoId>.Empty,
                        CompletedHandoverQuestKeys: FrozenSet<(MongoId, MongoId)>.Empty,
                        EligibleOwnedFirKeyIds: FrozenSet.Create(shturmanId),
                        FirRequiredQuestKeyIds: FrozenSet.Create(shturmanId),
                        MultiCopyRequiredQuestKeyIds: FrozenSet<MongoId>.Empty,
                        BadLuckDryRaidsByKey: new Dictionary<MongoId, int> { [shturmanId] = 5 }.ToFrozenDictionary())
                ]);

            // Dorm 303 (non-FiR): P2 owns usable copy -> paused (1.0x)
            Assert.Equal(1.0, blpFeature.Evaluate(keyCatalog.ById[dorm303Id], jacketTarget, fikaSnap, cfgBlpOn));
            // Shturman (onlyFoundInRaid: true): P1 still needs FiR even though P2 owns it -> NOT paused (dry=7 -> 3.0x)!
            Assert.Equal(3.0, blpFeature.Evaluate(keyCatalog.ById[shturmanId], jacketTarget, fikaSnap, cfgBlpOn), precision: 6);
            // Red Card: blocked when includeMarkedAndKeycards=false, allowed when true
            var redSnap = new RaidSnapshot(
                "laboratory",
                22,
                [
                    new PlayerRaidState(
                        Level: 22,
                        StartedQuestIds: FrozenSet.Create(salvationId),
                        EligibleOwnedKeyIds: FrozenSet<MongoId>.Empty,
                        WishlistedKeyIds: FrozenSet<MongoId>.Empty,
                        CompletedHandoverQuestKeys: FrozenSet<(MongoId, MongoId)>.Empty,
                        EligibleOwnedFirKeyIds: FrozenSet<MongoId>.Empty,
                        FirRequiredQuestKeyIds: FrozenSet<MongoId>.Empty,
                        MultiCopyRequiredQuestKeyIds: FrozenSet<MongoId>.Empty,
                        BadLuckDryRaidsByKey: new Dictionary<MongoId, int> { [redCardId] = 7 }.ToFrozenDictionary())
                ]);
            Assert.Equal(1.0, blpFeature.Evaluate(keyCatalog.ById[redCardId], jacketTarget, redSnap, cfgBlpOn));
            Assert.Equal(3.0, blpFeature.Evaluate(keyCatalog.ById[redCardId], jacketTarget, redSnap, cfgMarkedAndCardsOn), precision: 6);

            // 5. Pre-raid reconciliation in RaidSnapshotProvider:
            //    - Player has streaks: Dorm 303 (handed over -> reset!), Shturman (owns non-FiR Flea copy for FiR quest -> KEEP!),
            //      Labs card (owns 1/10 FiR for Colleagues-3 -> KEEP!), Chek 15 (quest finished -> reset!)
            var playerId = new MongoId("11111111111111111111cc01");
            var store = new BadLuckStateStore(tempDir, TestLoggerProxy.Create<BadLuckStateStore>());
            for (int r = 0; r < 6; r++)
            {
                store.ApplyRaidOutcome(
                    playerId,
                    new HashSet<MongoId> { dorm303Id, shturmanId, labsCardId, chek15Id },
                    new HashSet<MongoId>());
            }

            SptProfile prof = CreateProfile(
                playerId,
                "preraid_check",
                MemberCategory.Default,
                22,
                [
                    CreateInventoryItem(new MongoId("bbbbbbbbbbbbbbbbbbbb0010"), shturmanId, "aaaaaaaaaaaaaaaaaaaa0001", "hideout", spawnedInSession: false, used: 0),
                    CreateInventoryItem(new MongoId("bbbbbbbbbbbbbbbbbbbb0011"), labsCardId, "aaaaaaaaaaaaaaaaaaaa0001", "hideout", spawnedInSession: true, used: 0)
                ],
                [
                    CreateQuestStatus(trustRegainId, QuestStatusEnum.Started, [dorm303HandoverCond.ToString()]),
                    CreateQuestStatus(woodsKeeperId, QuestStatusEnum.Started),
                    CreateQuestStatus(colleagues3Id, QuestStatusEnum.Started)
                    // houseArrestId NOT started -> Chek 15 should be pruned!
                ]);

            DateTimeOffset now = new(2026, 12, 5, 15, 0, 0, TimeSpan.Zero);
            SaveServer saveServer = CreateSaveServerWithProfiles(new Dictionary<MongoId, SptProfile> { [playerId] = prof });
            ProfileActivityService actSvc = CreateProfileActivityService(new Dictionary<MongoId, DateTimeOffset> { [playerId] = now });
            var tracker = new SessionRouteTracker(SptDatabaseLoader.CreateSptJsonUtil(), TestLoggerProxy.Create<SessionRouteTracker>());
            tracker.SetClockForTest(() => now);
            tracker.RecordRouteObservation(BalanceConstants.LocalRaidStartRoute, playerId, now);

            var snapProvider = new RaidSnapshotProvider(
                saveServer, actSvc, tracker, env.TemplateTable, keyCatalog, cfgProvider, store, TestLoggerProxy.Create<RaidSnapshotProvider>());
            snapProvider.SetClockForTest(() => now);

            // Unhydrated KeyCatalog MUST NOT wipe persisted streaks during Capture()!
            var unhydratedCatalog = new KeyCatalog(cfgProvider, env.TemplateTable, new ItemFilterService(env.ItemConfig), TestLoggerProxy.Create<KeyCatalog>());
            var unhydratedProvider = new RaidSnapshotProvider(
                saveServer, actSvc, tracker, env.TemplateTable, unhydratedCatalog, cfgProvider, store, TestLoggerProxy.Create<RaidSnapshotProvider>());
            unhydratedProvider.SetClockForTest(() => now);
            _ = unhydratedProvider.Capture("woods");
            Assert.Equal(6, store.GetDryRaids(playerId, dorm303Id));
            Assert.Equal(6, store.GetDryRaids(playerId, shturmanId));

            RaidSnapshot captured = snapProvider.Capture("woods");

            PlayerRaidState ps = Assert.Single(captured.ActivePlayers);
            Assert.Equal(0, store.GetDryRaids(playerId, dorm303Id));
            Assert.Equal(0, store.GetDryRaids(playerId, chek15Id));
            Assert.Equal(6, store.GetDryRaids(playerId, shturmanId)); // Non-FiR Flea copy does NOT satisfy onlyFoundInRaid:true!
            Assert.Equal(6, store.GetDryRaids(playerId, labsCardId)); // 1/10 FiR does NOT satisfy value:10!
            Assert.Equal(2.5, blpFeature.Evaluate(keyCatalog.ById[shturmanId], jacketTarget, captured, cfgBlpOn), precision: 6);
            Assert.Equal(2.5, blpFeature.Evaluate(keyCatalog.ById[labsCardId], jacketTarget, captured, cfgBlpOn), precision: 6);

            // Now player obtains a FiR Shturman copy -> pre-raid reconciliation resets Shturman to 0!
            prof.CharacterData!.PmcData!.Inventory!.Items!.Add(
                CreateInventoryItem(new MongoId("bbbbbbbbbbbbbbbbbbbb0012"), shturmanId, "aaaaaaaaaaaaaaaaaaaa0001", "hideout", spawnedInSession: true, used: 0));
            RaidSnapshot capturedWithFir = snapProvider.Capture("woods");
            Assert.Equal(0, store.GetDryRaids(playerId, shturmanId));
            Assert.Equal(1.0, blpFeature.Evaluate(keyCatalog.ById[shturmanId], jacketTarget, capturedWithFir, cfgBlpOn), precision: 6);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void ConfigLoader_BadLuckOptions_And_ReceiptBlpTag_ShouldSanitizeMergeAndStayWithin25Lines()
    {
        // 1. Defaults & sanitization
        ResolvedSettings defaults = ConfigLoader.Resolve(new KeysInLootConfig());
        Assert.False(defaults.EnableBadLuckProtection);
        Assert.Equal(3, defaults.BadLuckGraceRaids);
        Assert.Equal(0.5, defaults.BadLuckStepPerRaid, precision: 6);
        Assert.Equal(5.0, defaults.BadLuckMaxMultiplier, precision: 6);
        Assert.True(defaults.BadLuckIncludeScavRaids);
        Assert.False(defaults.BadLuckIncludeMarkedAndKeycards);

        var (cfgLogger, cfgRecorder) = TestLoggerProxy.CreateRecording<ConfigProvider>();
        ResolvedSettings clamped = ConfigLoader.Resolve(
            new KeysInLootConfig
            {
                EnableBadLuckProtection = true,
                BadLuckGraceRaids = -2,
                BadLuckStepPerRaid = -1.0,
                BadLuckMaxMultiplier = 0.25
            },
            cfgLogger);
        Assert.Equal(0, clamped.BadLuckGraceRaids);
        Assert.Equal(0.0, clamped.BadLuckStepPerRaid, precision: 6);
        Assert.Equal(1.0, clamped.BadLuckMaxMultiplier, precision: 6);
        Assert.Equal(3, cfgRecorder.Entries.Count(static e => e.Level == "Warning"));

        // 2. config.user.jsonc merge enables Bad-Luck Protection cleanly
        string tempModDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"kil_blp_cfg_{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(tempModDir);
            File.WriteAllText(
                System.IO.Path.Combine(tempModDir, "config.user.jsonc"),
                """{ "enableBadLuckProtection": true, "badLuckGraceRaids": 2, "badLuckStepPerRaid": 0.75, "badLuckMaxMultiplier": 6.0 }""");
            ResolvedSettings merged = ConfigLoader.Load(tempModDir);
            Assert.True(merged.EnableBadLuckProtection);
            Assert.Equal(2, merged.BadLuckGraceRaids);
            Assert.Equal(0.75, merged.BadLuckStepPerRaid, precision: 6);
            Assert.Equal(6.0, merged.BadLuckMaxMultiplier, precision: 6);
        }
        finally
        {
            if (Directory.Exists(tempModDir))
            {
                Directory.Delete(tempModDir, recursive: true);
            }
        }

        // 3. Inline BLP tag in RaidLootReceiptFeature stays strictly <= 25 lines
        var snapshot = SptDatabaseLoader.LoadSyntheticFixture();
        var env = snapshot.CreateFreshEnvironment();
        var cfgProvider = new ConfigProvider(
            ConfigLoader.Resolve(new KeysInLootConfig { Preset = "Balanced", EnableBadLuckProtection = true, DebugLogs = true }),
            AppContext.BaseDirectory);
        var keyCatalog = new KeyCatalog(cfgProvider, env.TemplateTable, new ItemFilterService(env.ItemConfig), TestLoggerProxy.Create<KeyCatalog>());
        keyCatalog.Hydrate();

        var chek15Id = new MongoId("63a39fc0af870e651d58e6ae");
        var houseArrestId = new MongoId("639135c3744e452011470807");
        var receiptFeature = new RaidLootReceiptFeature(
            cfgProvider,
            keyCatalog,
            env.TemplateTable,
            env.LocationTable,
            env.LocationConfig,
            new ItemFilterService(env.ItemConfig),
            TestLoggerProxy.Create<RaidLootReceiptFeature>());

        var raidSnap = new RaidSnapshot(
            "tarkovstreets",
            22,
            [
                new PlayerRaidState(
                    Level: 22,
                    StartedQuestIds: FrozenSet.Create(houseArrestId),
                    EligibleOwnedKeyIds: FrozenSet<MongoId>.Empty,
                    WishlistedKeyIds: FrozenSet<MongoId>.Empty,
                    CompletedHandoverQuestKeys: FrozenSet<(MongoId, MongoId)>.Empty,
                    EligibleOwnedFirKeyIds: FrozenSet<MongoId>.Empty,
                    FirRequiredQuestKeyIds: FrozenSet<MongoId>.Empty,
                    MultiCopyRequiredQuestKeyIds: FrozenSet<MongoId>.Empty,
                    BadLuckDryRaidsByKey: new Dictionary<MongoId, int> { [chek15Id] = 7 }.ToFrozenDictionary())
            ]);

        var tallies = new Dictionary<MongoId, RaidLootReceiptFeature.SpawnedKeyTally>();
        var chekTally = new RaidLootReceiptFeature.SpawnedKeyTally(chek15Id, keyCatalog.ById[chek15Id].Name, keyCatalog.ById[chek15Id]);
        chekTally.Add("Jacket", isLoose: false);
        tallies[chek15Id] = chekTally;
        foreach (KeyDescriptor other in keyCatalog.Keys.Where(k => k.Id != chek15Id).Take(15))
        {
            var t = new RaidLootReceiptFeature.SpawnedKeyTally(other.Id, other.Name, other);
            t.Add("Jacket", isLoose: false);
            tallies[other.Id] = t;
        }

        var lines = Enumerable.Range(1, 14).Select(static i => $"  Line {i}").ToList();
        receiptFeature.AppendSpawnedKeyLines(
            lines,
            tallies,
            "tarkovstreets",
            cfgProvider.Settings,
            raidSnap,
            activeQuestKeyIds: [chek15Id],
            activeFloorKeyIds: []);

        Assert.True(lines.Count <= 25, $"Receipt exceeded 25 lines: {lines.Count}");
        string chekLine = Assert.Single(lines, static l => l.Contains("Chekannaya 15", StringComparison.Ordinal));
        Assert.Contains(", QUEST-3.0x, BLP-3.0x", chekLine, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NonExtractiveRaids_SandboxStartAndTerminal_ShouldNeitherIncrementNorResetBadLuckStreaks_AcrossStartLocationAndServerIdToken0()
    {
        string tempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"kil_blp_nonext_{Guid.NewGuid():N}");
        try
        {
            var snapshot = SptDatabaseLoader.LoadSyntheticFixture();
            var env = snapshot.CreateFreshEnvironment();
            var cfgProvider = new ConfigProvider(
                ConfigLoader.Resolve(new KeysInLootConfig
                {
                    Preset = "Balanced",
                    EnableBadLuckProtection = true,
                    BadLuckIncludeScavRaids = true
                }),
                AppContext.BaseDirectory);

            var keyCatalog = new KeyCatalog(
                cfgProvider,
                env.TemplateTable,
                new ItemFilterService(env.ItemConfig),
                env.QuestConfig,
                TestLoggerProxy.Create<KeyCatalog>());
            keyCatalog.Hydrate();

            var dorm206Id = new MongoId("5780cfa52459777dfb276eb1");
            MongoId aquariusQuestId = keyCatalog.ById[dorm206Id].QuestIds.First();
            typeof(TemplateTable).GetProperty(nameof(TemplateTable.Quests))!.SetValue(
                env.TemplateTable,
                new Dictionary<MongoId, Quest>
                {
                    [aquariusQuestId] = CreateTestQuest(
                        aquariusQuestId,
                        "Operation Aquarius - Part 1",
                        [CreateTestQuestCondition(new MongoId("cccccccccccccccccccc0101"), "FindItem", [dorm206Id.ToString()], null, value: 1)])
                });

            var soloId = new MongoId("111111111111111111110500");
            var equipId = new MongoId("aaaaaaaaaaaaaaaaaaaa0002");
            var stashId = new MongoId("aaaaaaaaaaaaaaaaaaaa0001");
            var profile = CreateProfile(
                soloId,
                "tutorial_tester",
                MemberCategory.Default,
                level: 20,
                items: [],
                quests: [new QuestStatus { QId = aquariusQuestId, StartTime = 0, Status = QuestStatusEnum.Started, StatusTimers = [] }],
                equipmentId: equipId,
                stashId: stashId);
            SaveServer saveServer = CreateSaveServerWithProfiles(new Dictionary<MongoId, SptProfile> { [soloId] = profile });

            var store = new BadLuckStateStore(tempDir, TestLoggerProxy.Create<BadLuckStateStore>());
            var tracker = new SessionRouteTracker(
                SptDatabaseLoader.CreateSptJsonUtil(),
                cfgProvider,
                keyCatalog,
                env.TemplateTable,
                env.LocationTable,
                saveServer,
                store,
                TestLoggerProxy.Create<SessionRouteTracker>());

            DateTimeOffset clock = new(2026, 12, 6, 18, 0, 0, TimeSpan.Zero);
            tracker.SetClockForTest(() => clock);

            // Seed an active 4-raid dry streak via 4 legitimate Customs raids
            for (int i = 0; i < 4; i++)
            {
                await tracker.HandleStaticAsync("/client/match/local/start", """{"location":"bigmap","playerSide":"Pmc"}""", soloId, "{}", CancellationToken.None);
                await tracker.HandleStaticAsync("/client/match/local/end", """{"serverId":"bigmap.Pmc 1733500000","results":{"result":0,"playTime":480}}""", soloId, "{}", CancellationToken.None);
            }
            Assert.Equal(4, store.GetDryRaids(soloId, dorm206Id));

            string EndPayloadWithExtractedKey(string serverLocationToken) => $$$"""
            {
              "serverId": "{{{serverLocationToken}}}.Pmc 1733500100",
              "results": {
                "result": 0,
                "playTime": 600,
                "profile": {
                  "Inventory": {
                    "equipment": "{{{equipId}}}",
                    "items": [
                      {"_id": "dddddddddddddddddddd0001", "_tpl": "{{{dorm206Id}}}", "parentId": "{{{equipId}}}", "slotId": "Pockets", "upd": {"SpawnedInSession": true}}
                    ]
                  }
                }
              }
            }
            """;

            // 1. Throwaway sandbox_start tutorial across casing variants: neither increments dry streak nor resets on "extracted" tutorial loot!
            foreach (string tutorialSlug in new[] { "sandbox_start", "Sandbox_start", "SandboxStart" })
            {
                await tracker.HandleStaticAsync("/client/match/local/start", $$$"""{"location":"{{{tutorialSlug}}}","playerSide":"Pmc"}""", soloId, "{}", CancellationToken.None);
                await tracker.HandleStaticAsync("/client/match/local/end", $$$"""{"serverId":"{{{tutorialSlug}}}.Pmc 1733500100","results":{"result":0,"playTime":600}}""", soloId, "{}", CancellationToken.None);
                Assert.Equal(4, store.GetDryRaids(soloId, dorm206Id));

                await tracker.HandleStaticAsync("/client/match/local/start", $$$"""{"location":"{{{tutorialSlug}}}","playerSide":"Pmc"}""", soloId, "{}", CancellationToken.None);
                await tracker.HandleStaticAsync("/client/match/local/end", EndPayloadWithExtractedKey(tutorialSlug), soloId, "{}", CancellationToken.None);
                Assert.Equal(4, store.GetDryRaids(soloId, dorm206Id));
            }

            // 2. SaveItems == false Terminal raids: suppressed via /local/start location AND via /local/end serverId token-0 (even when /local/start omitted location)!
            await tracker.HandleStaticAsync("/client/match/local/start", """{"location":"Terminal","playerSide":"Pmc"}""", soloId, "{}", CancellationToken.None);
            await tracker.HandleStaticAsync("/client/match/local/end", """{"serverId":"Terminal.Pmc 1733500200","results":{"result":0,"playTime":900}}""", soloId, "{}", CancellationToken.None);
            Assert.Equal(4, store.GetDryRaids(soloId, dorm206Id));

            await tracker.HandleStaticAsync("/client/match/local/start", """{"playerSide":"Pmc"}""", soloId, "{}", CancellationToken.None);
            await tracker.HandleStaticAsync("/client/match/local/end", EndPayloadWithExtractedKey("terminal"), soloId, "{}", CancellationToken.None);
            Assert.Equal(4, store.GetDryRaids(soloId, dorm206Id));

            // 3. Stale aborted bigmap start overwritten by Terminal start -> ending Terminal MUST NOT leak stale bigmap token
            await tracker.HandleStaticAsync("/client/match/local/start", """{"location":"bigmap","playerSide":"Pmc"}""", soloId, "{}", CancellationToken.None);
            await tracker.HandleStaticAsync("/client/match/local/start", """{"location":"terminal","playerSide":"Pmc"}""", soloId, "{}", CancellationToken.None);
            await tracker.HandleStaticAsync("/client/match/local/end", """{"results":{"result":0,"playTime":500}}""", soloId, "{}", CancellationToken.None);
            Assert.Equal(4, store.GetDryRaids(soloId, dorm206Id));

            // 4. Subsequent normal extractive Customs raid increments 4 -> 5 normally
            await tracker.HandleStaticAsync("/client/match/local/start", """{"location":"bigmap","playerSide":"Pmc"}""", soloId, "{}", CancellationToken.None);
            await tracker.HandleStaticAsync("/client/match/local/end", """{"serverId":"bigmap.Pmc 1733500300","results":{"result":0,"playTime":500}}""", soloId, "{}", CancellationToken.None);
            Assert.Equal(5, store.GetDryRaids(soloId, dorm206Id));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [SptDataFact]
    public async Task LiveSptBadLuckCatalogAndHarness_ShouldDiscoverRealQuests_Cover67StandardQuestKeys_AndLiftDryStreakOdds()
    {
        RaidLootReceiptFeature.ResetGlobalPatchForTest();
        try
        {
            string sptDataPath = Environment.GetEnvironmentVariable("SPT_DATA_PATH")!;
            var chek15Id = new MongoId("63a39fc0af870e651d58e6ae");
            var houseArrestId = new MongoId("639135c3744e452011470807");

            var baseHarness = await RealSptRaidEngineHarness.CreateAsync(
                sptDataPath,
                presetName: "Balanced",
                configure: static cfg => cfg.EnableBadLuckProtection = false,
                snapshotFactory: mapId => new RaidSnapshot(
                    mapId,
                    24,
                    [
                        new PlayerRaidState(
                            24,
                            FrozenSet.Create(houseArrestId),
                            FrozenSet<MongoId>.Empty,
                            FrozenSet<MongoId>.Empty,
                            FrozenSet<(MongoId, MongoId)>.Empty,
                            FrozenSet<MongoId>.Empty,
                            FrozenSet<MongoId>.Empty,
                            FrozenSet<MongoId>.Empty,
                            new Dictionary<MongoId, int> { [chek15Id] = 9 }.ToFrozenDictionary())
                    ]));

            var blpHarness = await RealSptRaidEngineHarness.CreateAsync(
                sptDataPath,
                presetName: "Balanced",
                configure: static cfg =>
                {
                    cfg.EnableBadLuckProtection = true;
                    cfg.DebugLogs = true;
                },
                snapshotFactory: mapId => new RaidSnapshot(
                    mapId,
                    24,
                    [
                        new PlayerRaidState(
                            24,
                            FrozenSet.Create(houseArrestId),
                            FrozenSet<MongoId>.Empty,
                            FrozenSet<MongoId>.Empty,
                            FrozenSet<(MongoId, MongoId)>.Empty,
                            FrozenSet<MongoId>.Empty,
                            FrozenSet<MongoId>.Empty,
                            FrozenSet<MongoId>.Empty,
                            new Dictionary<MongoId, int> { [chek15Id] = 9 }.ToFrozenDictionary())
                    ]));

            // Verify zero SellItemToTrader false positives (Building Foundations / Key Partner) and exact 67 covered quest keys
            var buildingFoundationsId = new MongoId("673f629c5b555b53460cf827");
            var keyPartnerId = new MongoId("6746053b5b555b53460d9896");
            Assert.DoesNotContain(baseHarness.KeyCatalog.Keys, k => k.QuestIds.Contains(buildingFoundationsId) || k.QuestIds.Contains(keyPartnerId));

            int totalQuestKeys = baseHarness.KeyCatalog.Keys.Count(static k => k.QuestIds.Count > 0);
            int defaultBlpQuestKeys = baseHarness.KeyCatalog.Keys.Count(static k =>
                k.QuestIds.Count > 0 && !QuestBadLuckFeature.IsExcludedMarkedOrKeycard(k, includeMarkedAndKeycards: false));
            Assert.Equal(78, totalQuestKeys);
            Assert.Equal(76, defaultBlpQuestKeys);

            // At 9 dry raids -> 1.0 + 0.5 * (9 - 3) = 4.0x BLP lift on top of ActiveQuest 3.0x (12.0x total vs 3.0x base)
            double baseWeight = baseHarness.LocationTable.GetLocation("tarkovstreets")!.StaticLoot!.Value![BalanceConstants.StandardJacketTemplateId]
                .ItemDistribution!.Single(d => d.Tpl == chek15Id).RelativeProbability!.Value;
            double blpWeight = blpHarness.LocationTable.GetLocation("tarkovstreets")!.StaticLoot!.Value![BalanceConstants.StandardJacketTemplateId]
                .ItemDistribution!.Single(d => d.Tpl == chek15Id).RelativeProbability!.Value;
            Assert.Equal(4.0, blpWeight / baseWeight, precision: 5);

            // Live receipt stays <= 25 lines and renders inline BLP status
            _ = blpHarness.SimulateWholeRaids("tarkovstreets", raidCount: 1);
            string receipt = Assert.Single(blpHarness.ReceiptLogEntries, static e => e.Level == "Info").Message;
            string[] receiptLines = receipt.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
            Assert.InRange(receiptLines.Length, 10, 25);
            Assert.Contains("BLP<=5.0x (1 active: Chekannaya 15 apartment key (9d/4.0x))", receipt, StringComparison.Ordinal);
        }
        finally
        {
            RaidLootReceiptFeature.ResetGlobalPatchForTest();
        }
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
        cond.Target = new ListOrT<string>(targetList, targetItem);
        cond.Value = value;
        cond.OnlyFoundInRaid = onlyFoundInRaid;
        return cond;
    }

    private static Item CreateInventoryItem(
        MongoId id,
        MongoId templateId,
        string? parentId,
        string? slotId,
        bool? spawnedInSession,
        int? used) => new()
    {
        Id = id,
        Template = templateId,
        ParentId = parentId,
        SlotId = slotId,
        Upd = new Upd
        {
            SpawnedInSession = spawnedInSession,
            Key = used.HasValue ? new UpdKey { NumberOfUsages = used.Value } : null
        }
    };

    private static SptProfile CreateProfile(
        MongoId sessionId,
        string username,
        MemberCategory memberCategory,
        int level,
        List<Item> items,
        List<QuestStatus> quests,
        MongoId? equipmentId = null,
        MongoId? stashId = null) => new()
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
                Inventory = new BotBaseInventory
                {
                    Equipment = equipmentId ?? new MongoId("aaaaaaaaaaaaaaaaaaaa0002"),
                    Stash = stashId ?? new MongoId("aaaaaaaaaaaaaaaaaaaa0001"),
                    Items = items
                },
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
