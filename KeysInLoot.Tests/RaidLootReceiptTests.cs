using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using System.Text.RegularExpressions;
using HarmonyLib;
using KeysInLoot.Core;
using KeysInLoot.Diagnostics;
using KeysInLoot.Features;
using KeysInLoot.Tests.Simulation;
using SPTarkov.Common.Models.Logging;
using SPTarkov.Server.Core.Generators.Loot;
using SPTarkov.Server.Core.Helpers.InRaid;
using SPTarkov.Server.Core.Helpers.Items;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.Profile;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Spt.Config;
using SPTarkov.Server.Core.Models.Spt.Services;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Servers;
using SPTarkov.Server.Core.Services.Items;
using SPTarkov.Server.Core.Services.Locales;
using SPTarkov.Server.Core.Services.Profile;
using SPTarkov.Server.Core.Services.Server;
using SPTarkov.Server.Core.Utils;
using SPTarkov.Server.Core.Utils.Cloners;
using SPTarkov.Server.Core.Utils.Json;
using Xunit.Abstractions;
using PmcInfo = SPTarkov.Server.Core.Models.Eft.Common.Tables.Info;
using ProfileInfoModel = SPTarkov.Server.Core.Models.Eft.Profile.Info;

namespace KeysInLoot.Tests;

[CollectionDefinition("HarmonyLootReceipt", DisableParallelization = true)]
public sealed class HarmonyLootReceiptCollectionDefinition;

[Collection("HarmonyLootReceipt")]
public sealed class RaidLootReceiptTests(ITestOutputHelper output)
{
    private const string ReceiptHarmonyId = "com.musicmaniac.keysinloot.receipt";
    private readonly ITestOutputHelper _output = output;

    [Fact]
    public async Task ZeroOverheadGate_WhenDisabledOrDebugLogsFalse_ShouldApplyZeroPatches_ZeroObservers_AndNeverLoad0Harmony()
    {
        RaidLootReceiptFeature.ResetGlobalPatchForTest();
        try
        {
            var snapshot = SptDatabaseLoader.LoadSyntheticFixture();
            MethodInfo targetMethod = typeof(LocationLootGenerator).GetMethod(nameof(LocationLootGenerator.GenerateLocationLoot))!;

            // 1. Verify no type in KeysInLoot.dll inherits AbstractPatch or implements IRuntimePatch
            foreach (Type type in typeof(KeysInLootEarlyPlugin).Assembly.GetTypes())
            {
                Assert.False(
                    type.BaseType?.FullName?.Contains("AbstractPatch", StringComparison.Ordinal) == true,
                    $"Type '{type.FullName}' must not inherit AbstractPatch.");
                Assert.DoesNotContain(
                    type.GetInterfaces(),
                    static i => i.FullName?.Contains("IRuntimePatch", StringComparison.Ordinal) == true);
            }

            // 2. Verify Enabled=true, DebugLogs=false AND Enabled=false, DebugLogs=true apply 0 Harmony patches & 0 StaticContainers observers
            foreach (var (enabled, debugLogs) in new[] { (true, false), (false, true), (false, false) })
            {
                var env = snapshot.CreateFreshEnvironment();
                int staticContLoads = 0;
                var rawSc = new StaticContainerDetails
                {
                    StaticContainers = [],
                    StaticWeapons = [],
                    StaticForced = []
                };
                typeof(Location).GetProperty(nameof(Location.StaticContainers))!.SetValue(
                    env.LocationTable.Bigmap!,
                    new LazyLoad<StaticContainerDetails>(() =>
                    {
                        staticContLoads++;
                        return rawSc;
                    }, false));

                var cfg = new ConfigProvider(
                    ConfigLoader.Resolve(new KeysInLootConfig { Enabled = enabled, DebugLogs = debugLogs, Preset = "Balanced" }),
                    AppContext.BaseDirectory);
                var catalog = new KeyCatalog(cfg, env.TemplateTable, new ItemFilterService(env.ItemConfig), TestLoggerProxy.Create<KeyCatalog>());
                var receiptFeature = new RaidLootReceiptFeature(
                    cfg, catalog, env.TemplateTable, env.LocationTable, env.LocationConfig,
                    new ItemFilterService(env.ItemConfig), TestLoggerProxy.Create<RaidLootReceiptFeature>());
                var diagPlugin = new KeysInLootDiagnosticPlugin(cfg, receiptFeature, TestLoggerProxy.Create<KeysInLootDiagnosticPlugin>());

                await diagPlugin.OnLoadAsync(CancellationToken.None);

                Assert.False(receiptFeature.IsInitialized);
                Patches? patchInfo = Harmony.GetPatchInfo(targetMethod);
                if (patchInfo != null)
                {
                    Assert.DoesNotContain(ReceiptHarmonyId, patchInfo.Owners);
                }

                FieldInfo? transformersField = typeof(LazyLoad<StaticContainerDetails>)
                    .GetField("_lazyLoadTransformers", BindingFlags.NonPublic | BindingFlags.Instance);
                if (transformersField != null)
                {
                    var list = transformersField.GetValue(env.LocationTable.Bigmap!.StaticContainers) as System.Collections.ICollection;
                    Assert.True(list == null || list.Count == 0, "Expected 0 StaticContainers diagnostic observers when disabled or debugLogs: false.");
                }
            }

            // 3. Isolated AssemblyLoadContext proof (overriding Load BEFORE Default ALC fallback!):
            //    Blocking 0Harmony.dll / MonoMod / SPTarkov.Reflection completely while scanning all types/attributes
            //    and executing OnLoadAsync + RaidLootReceiptFeature.Initialize() with DebugLogs=false triggers ZERO 0Harmony load attempts!
            string baseDir = AppContext.BaseDirectory;
            var alc = new HarmonyBlockingLoadContext(baseDir);

            try
            {
                string kilDllPath = System.IO.Path.Combine(baseDir, "KeysInLoot.dll");
                Assembly isolatedKil = alc.LoadFromAssemblyPath(kilDllPath);

                // Emulate SPT ModLoader / DI scanning all types, constructors, methods, custom attributes,
                // and resolving every field/property/parameter/return Type outside HarmonyReceiptBridge
                foreach (Type t in isolatedKil.GetTypes())
                {
                    bool isHarmonyBridge = string.Equals(t.Name, "HarmonyReceiptBridge", StringComparison.Ordinal);
                    _ = t.GetCustomAttributesData().Count;
                    foreach (ConstructorInfo ctor in t.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static))
                    {
                        _ = ctor.GetCustomAttributesData().Count;
                        if (!isHarmonyBridge)
                        {
                            foreach (ParameterInfo p in ctor.GetParameters())
                            {
                                _ = p.ParameterType;
                            }
                        }
                    }

                    foreach (MethodInfo m in t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
                    {
                        _ = m.GetCustomAttributesData().Count;
                        if (!isHarmonyBridge)
                        {
                            _ = m.ReturnType;
                            foreach (ParameterInfo p in m.GetParameters())
                            {
                                _ = p.ParameterType;
                            }
                        }
                    }

                    if (!isHarmonyBridge)
                    {
                        foreach (FieldInfo f in t.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
                        {
                            _ = f.FieldType;
                        }

                        foreach (PropertyInfo prop in t.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
                        {
                            _ = prop.PropertyType;
                        }
                    }
                }

                // Force JIT compilation & execution of RaidLootReceiptFeature.Initialize and KeysInLootDiagnosticPlugin.OnLoadAsync inside isolated ALC
                Type cfgDtoType = isolatedKil.GetType("KeysInLoot.Core.KeysInLootConfig", throwOnError: true)!;
                object rawCfg = Activator.CreateInstance(cfgDtoType)!;
                cfgDtoType.GetProperty("Enabled")!.SetValue(rawCfg, true);
                cfgDtoType.GetProperty("DebugLogs")!.SetValue(rawCfg, false);

                Type loaderType = isolatedKil.GetType("KeysInLoot.Core.ConfigLoader", throwOnError: true)!;
                object resolved = loaderType.GetMethod("Resolve")!.Invoke(null, [rawCfg, null])!;

                Type providerType = isolatedKil.GetType("KeysInLoot.Core.ConfigProvider", throwOnError: true)!;
                object cfgProvider = Activator.CreateInstance(
                    providerType,
                    BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
                    binder: null,
                    args: [resolved, baseDir],
                    culture: null)!;

                Type receiptType = isolatedKil.GetType("KeysInLoot.Diagnostics.RaidLootReceiptFeature", throwOnError: true)!;
                object isolatedFeature = Activator.CreateInstance(receiptType, [cfgProvider, null, null, null, null, null, null])!;
                receiptType.GetMethod("Initialize")!.Invoke(isolatedFeature, []);

                Type diagPluginType = isolatedKil.GetType("KeysInLoot.Diagnostics.KeysInLootDiagnosticPlugin", throwOnError: true)!;
                object isolatedPlugin = Activator.CreateInstance(diagPluginType, [cfgProvider, isolatedFeature, null])!;
                Task loadTask = (Task)diagPluginType.GetMethod("OnLoadAsync")!.Invoke(isolatedPlugin, [CancellationToken.None])!;
                await loadTask;

                Assert.Empty(alc.BlockedLoadAttempts);
            }
            finally
            {
                alc.Unload();
            }
        }
        finally
        {
            RaidLootReceiptFeature.ResetGlobalPatchForTest();
        }
    }

    [Fact]
    public async Task InMemoryReceipt_ShouldLogBoundedNonPiiReceipt_CoverSoloFikaAndTransit_ExcludeStaticWeapons_TruncateTop12Within25Lines_AndIsolateFaults()
    {
        RaidLootReceiptFeature.ResetGlobalPatchForTest();
        try
        {
            var snapshot = SptDatabaseLoader.LoadSyntheticFixture();
            var env = snapshot.CreateFreshEnvironment();

            // Set up quests in TemplateTable for readable active quest names using Dorm 206's actual cataloged quest ID
            var unknownKeyId = new MongoId("593962ca86f774068014d9af"); // Unknown key (Customs Dead Scav native floor)
            var dorm206KeyId = new MongoId("5780cfa52459777dfb276eb1"); // Dorm room 206 key
            var dorm314KeyId = new MongoId("5780cf7f2459777de4559322"); // Dorm room 314 marked key (UltraRare, 10 uses)

            // Configure custom SPT LocationConfig multipliers on bigmap to verify receipt reports them
            env.LocationConfig.StaticLootMultiplier ??= new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            env.LocationConfig.LooseLootMultiplier ??= new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            env.LocationConfig.StaticLootMultiplier["bigmap"] = 1.50;
            env.LocationConfig.LooseLootMultiplier["bigmap"] = 2.50;
            env.LocationConfig.AllowDuplicateItemsInStaticContainers = false;
            env.LocationConfig.ContainerRandomisationSettings = new ContainerRandomisationSettings
            {
                Enabled = true,
                Maps = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase) { ["bigmap"] = true },
                ContainerTypesToNotRandomise = []
            };

            var cfgProvider = new ConfigProvider(
                ConfigLoader.Resolve(new KeysInLootConfig
                {
                    Enabled = true,
                    DebugLogs = true,
                    Preset = "Balanced"
                }),
                AppContext.BaseDirectory);

            var itemFilter = new ItemFilterService(env.ItemConfig);
            var keyCatalog = new KeyCatalog(cfgProvider, env.TemplateTable, itemFilter, TestLoggerProxy.Create<KeyCatalog>());

            // Build SaveServer + ProfileActivityService + SessionRouteTracker with secret login Usernames vs public Nicknames
            var hostId = new MongoId("111111111111111111113333");
            var guest1Id = new MongoId("222222222222222222224444");
            var guest2Id = new MongoId("333333333333333333335555");
            var headlessId = new MongoId("444444444444444444446666");
            var loggedOutId = new MongoId("555555555555555555557777");
            var uninitId = new MongoId("666666666666666666668888");

            DateTimeOffset nowUtc = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());

            // Pick a standard 40-use non-exempt key so both host & guests owning it triggers OwnedDampening, while host also has a worn copy of another key
            keyCatalog.Hydrate();
            MongoId aquariusQuestId = keyCatalog.ById[dorm206KeyId].QuestIds.First();
            var aquariusQuest = (Quest)RuntimeHelpers.GetUninitializedObject(typeof(Quest));
            string aquariusLocaleKey = $"{aquariusQuestId} name";
            aquariusQuest.Id = aquariusQuestId;
            aquariusQuest.Name = aquariusLocaleKey;
            aquariusQuest.Localization = new Dictionary<string, Dictionary<string, string>>
            {
                ["en"] = new Dictionary<string, string> { [aquariusLocaleKey] = "Operation Aquarius - Part 1" }
            };
            typeof(TemplateTable).GetProperty(nameof(TemplateTable.Quests))!.SetValue(
                env.TemplateTable,
                new Dictionary<MongoId, Quest> { [aquariusQuestId] = aquariusQuest });
            KeyDescriptor sharedStdKey = keyCatalog.Keys.First(k => k.MaxUses >= 20 && !k.ExemptFromDampening && k.Kind == KeyKind.Key && k.Id != dorm206KeyId);
            KeyDescriptor wornKey = keyCatalog.Keys.First(k => k.MaxUses == 40 && k.Id != sharedStdKey.Id);

            var profiles = new Dictionary<MongoId, SptProfile>
            {
                [hostId] = CreateFullProfile(
                    hostId,
                    secretLoginUsername: "SECRET_HOST_ACCOUNT_LOGIN",
                    nickname: "PineHost",
                    side: "Bear",
                    memberCategory: MemberCategory.Default,
                    level: 20,
                    items:
                    [
                        CreateKeyItem(sharedStdKey.Id, used: 0),
                        CreateKeyItem(dorm314KeyId, used: 0), // exempt keycard/limited key
                        CreateKeyItem(wornKey.Id, used: 39)   // 1/40 remaining -> worn/spared!
                    ],
                    quests: [new QuestStatus { QId = aquariusQuestId, StartTime = 0, Status = QuestStatusEnum.Started, StatusTimers = [] }]),
                [guest1Id] = CreateFullProfile(
                    guest1Id,
                    secretLoginUsername: "SECRET_GUEST1_ACCOUNT_LOGIN",
                    nickname: "MossGuest",
                    side: "Usec",
                    memberCategory: MemberCategory.Default,
                    level: 31,
                    items: [CreateKeyItem(sharedStdKey.Id, used: 0), CreateKeyItem(dorm314KeyId, used: 0)],
                    quests: []),
                [guest2Id] = CreateFullProfile(
                    guest2Id,
                    secretLoginUsername: "SECRET_GUEST2_ACCOUNT_LOGIN",
                    nickname: "BirchScout",
                    side: "Usec",
                    memberCategory: MemberCategory.Default,
                    level: 27,
                    items: [CreateKeyItem(sharedStdKey.Id, used: 0), CreateKeyItem(dorm314KeyId, used: 0)],
                    quests: []),
                [headlessId] = CreateFullProfile(
                    headlessId,
                    secretLoginUsername: "headless_dedicated_node",
                    nickname: "HeadlessHost",
                    side: "Usec",
                    memberCategory: (MemberCategory)BalanceConstants.FikaHeadlessMemberCategory,
                    level: 1,
                    items: [],
                    quests: []),
                [loggedOutId] = CreateFullProfile(
                    loggedOutId,
                    secretLoginUsername: "SECRET_LOGGED_OUT_LOGIN",
                    nickname: "OfflineBuddy",
                    side: "Bear",
                    memberCategory: MemberCategory.Default,
                    level: 45,
                    items: [],
                    quests: []),
                [uninitId] = new SptProfile
                {
                    ProfileInfo = new ProfileInfoModel { ProfileId = uninitId, Username = "SECRET_UNINIT_LOGIN" },
                    CharacterData = new Characters { PmcData = null }
                }
            };

            SaveServer saveServer = CreateSaveServer(profiles);
            ProfileActivityService activityService = CreateActivityService(new Dictionary<MongoId, DateTimeOffset>
            {
                [hostId] = nowUtc.AddSeconds(-10),
                [guest1Id] = nowUtc.AddSeconds(-15),
                [guest2Id] = nowUtc.AddSeconds(-20),
                [headlessId] = nowUtc.AddSeconds(-5),
                [loggedOutId] = nowUtc.AddMinutes(-3),
                [uninitId] = nowUtc.AddSeconds(-30),
            });

            var tracker = new SessionRouteTracker(SptDatabaseLoader.CreateSptJsonUtil(), TestLoggerProxy.Create<SessionRouteTracker>());
            tracker.SetClockForTest(() => nowUtc);
            await tracker.HandleStaticAsync("/client/game/logout", "{}", loggedOutId, "{}", CancellationToken.None);

            var snapshotProvider = new RaidSnapshotProvider(
                saveServer, activityService, tracker, env.TemplateTable, TestLoggerProxy.Create<RaidSnapshotProvider>());
            snapshotProvider.SetClockForTest(() => nowUtc);

            // Configure StaticContainers on bigmap with 1 mounted StaticWeapon (IsContainer=true), 1 forced container key, and 20+ spawned keys to test top-12 truncation <= 25 lines
            var forcedJacketKeyId = keyCatalog.Keys.First(k => k.Rarity == KeyRarity.Rare).Id;
            var staticContDetails = new StaticContainerDetails
            {
                StaticWeapons =
                [
                    SptDatabaseLoader.CreateSpawnpointTemplate(
                        "mounted_nsv_weapon_1",
                        [new SptLootItem { Id = new MongoId("aaaaaaaaaaaaaaaaaaaaaa01"), Template = new MongoId("5d52cc5ba4b9367408500062") }],
                        isContainer: true)
                ],
                StaticForced =
                [
                    new StaticForced { ContainerId = "jacket_forced_1", ItemTpl = forcedJacketKeyId }
                ],
                StaticContainers =
                [
                    new StaticContainerData
                    {
                        Probability = 1.0f,
                        Template = SptDatabaseLoader.CreateSpawnpointTemplate(
                            "jacket_forced_1",
                            [new SptLootItem { Id = new MongoId("aaaaaaaaaaaaaaaaaaaaaa02"), Template = BalanceConstants.StandardJacketTemplateId }],
                            isContainer: true,
                            isAlwaysSpawn: true)
                    },
                    new StaticContainerData
                    {
                        Probability = 1.0f,
                        Template = SptDatabaseLoader.CreateSpawnpointTemplate(
                            "deadscav_1",
                            [new SptLootItem { Id = new MongoId("aaaaaaaaaaaaaaaaaaaaaa03"), Template = BalanceConstants.StandardDeadScavTemplateId }],
                            isContainer: true,
                            isAlwaysSpawn: true)
                    }
                ]
            };
            typeof(Location).GetProperty(nameof(Location.StaticContainers))!.SetValue(
                env.LocationTable.Bigmap!,
                new LazyLoad<StaticContainerDetails>(() => staticContDetails, false));

            // Add 16 forced loose key spawnpoints across distinct key templates so >12 templates are guaranteed to spawn in a single raid!
            KeyDescriptor[] distinctSpawnKeys = keyCatalog.Keys.Take(16).ToArray();
            var forcedLoosePoints = distinctSpawnKeys
                .Select((kd, idx) =>
                {
                    var itemMongoId = new MongoId($"bbbbbbbbbbbbbbbbbbbbbb{idx:X2}");
                    return new Spawnpoint
                    {
                        LocationId = $"forced_key_pt_{idx}",
                        Probability = 1.0,
                        Template = SptDatabaseLoader.CreateSpawnpointTemplate(
                            $"forced_key_tpl_{idx}",
                            [new SptLootItem { Id = itemMongoId, ComposedKey = $"lk_{idx}", Template = kd.Id }],
                            isContainer: false,
                            isAlwaysSpawn: true),
                        ItemDistribution =
                        [
                            new LooseLootItemDistribution
                            {
                                ComposedKey = new ComposedKey { Key = $"lk_{idx}" },
                                RelativeProbability = 1.0
                            }
                        ]
                    };
                })
                .ToList();

            LooseLoot origBigmapLoose = env.LocationTable.Bigmap!.LooseLoot!.Value!;
            var gpuTpl = new MongoId("57347ca924597744596b4e71");
            Spawnpoint[] cleanLoosePoints = (origBigmapLoose.Spawnpoints ?? [])
                .Where(sp => (sp.Template?.Items ?? []).All(it => keyCatalog.ById.ContainsKey(it.Template) || it.Template == gpuTpl))
                .ToArray();
            var spawnpointCount = new SpawnpointCount { Mean = 4.0, Std = 0.5 };
            typeof(Location).GetProperty(nameof(Location.LooseLoot))!.SetValue(
                env.LocationTable.Bigmap!,
                new LazyLoad<LooseLoot>(() => origBigmapLoose with
                {
                    SpawnpointCount = spawnpointCount,
                    SpawnpointsForced = forcedLoosePoints,
                    Spawnpoints = cleanLoosePoints
                }, false));

            var pipeline = new WeightPipeline([
                new LevelProgressionFeature(),
                new HomeMapAffinityFeature(),
                new OwnedKeyDampeningFeature(env.TemplateTable),
                new ActiveQuestBoostFeature()
            ]);
            var econ = new EconomyFeature(cfgProvider, keyCatalog, env.TemplateTable, env.TraderConfig, env.RagfairConfig, TestLoggerProxy.Create<EconomyFeature>());
            var grid = new ContainerGridFeature(cfgProvider, env.TemplateTable, TestLoggerProxy.Create<ContainerGridFeature>());
            var (contLogger, contRecorder) = TestLoggerProxy.CreateRecording<ContainerLootFeature>();
            var contFeature = new ContainerLootFeature(
                cfgProvider, keyCatalog, snapshotProvider, pipeline, grid, itemFilter, env.LocationConfig,
                ContainerLootSimulator.CreateTestSeasonalEventService(), contLogger);
            var (looseLogger, looseRecorder) = TestLoggerProxy.CreateRecording<LooseLootFeature>();
            var looseFeature = new LooseLootFeature(cfgProvider, keyCatalog, snapshotProvider, pipeline, looseLogger);

            var (receiptLogger, receiptRecorder) = TestLoggerProxy.CreateRecording<RaidLootReceiptFeature>();
            var receiptFeature = new RaidLootReceiptFeature(
                cfgProvider, keyCatalog, env.TemplateTable, env.LocationTable, env.LocationConfig, itemFilter, receiptLogger);

            var earlyPlugin = new KeysInLootEarlyPlugin(cfgProvider, keyCatalog, [econ, grid], TestLoggerProxy.Create<KeysInLootEarlyPlugin>());
            var latePlugin = new KeysInLootLatePlugin(cfgProvider, keyCatalog, env.LocationTable, env.LocationConfig, [grid, econ], [contFeature, looseFeature], TestLoggerProxy.Create<KeysInLootLatePlugin>());
            var diagPlugin = new KeysInLootDiagnosticPlugin(cfgProvider, receiptFeature, TestLoggerProxy.Create<KeysInLootDiagnosticPlugin>());

            await earlyPlugin.OnLoadAsync(CancellationToken.None);
            await latePlugin.OnLoadAsync(CancellationToken.None);
            await diagPlugin.OnLoadAsync(CancellationToken.None);

            Assert.True(receiptFeature.IsInitialized);

            LocationLootGenerator generator = CreateInMemoryGenerator(env);

            // A. FIKA Raid 1 (/fika/raid/create -> Host /client/match/local/start)
            await tracker.HandleStaticAsync("/fika/raid/create", $$$"""{"serverId":"{{{hostId}}}"}""", hostId, "{}", CancellationToken.None);
            await tracker.HandleStaticAsync("/client/match/local/start", """{"location":"bigmap","transitionType":0}""", hostId, "{}", CancellationToken.None);

            List<SpawnpointTemplate> raid1Loot = generator.GenerateLocationLoot("bigmap");
            Assert.NotEmpty(raid1Loot);
            Assert.Null(RaidReceiptContext.Current); // [ThreadStatic] popped cleanly!
            Assert.Empty(contRecorder.Entries);      // Folded into unified receipt!
            Assert.Empty(looseRecorder.Entries);

            string fikaReceipt = Assert.Single(receiptRecorder.Entries, static e => e.Level == "Info").Message;
            string[] fikaLines = fikaReceipt.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
            Assert.InRange(fikaLines.Length, 10, 25); // Strictly <= 25 lines even with 3 squadmates + 16+ spawned key templates!

            // Non-PII check: Nicknames present, secret Usernames strictly absent!
            Assert.Contains("PineHost", fikaReceipt, StringComparison.Ordinal);
            Assert.Contains("MossGuest", fikaReceipt, StringComparison.Ordinal);
            Assert.Contains("BirchScout", fikaReceipt, StringComparison.Ordinal);
            Assert.DoesNotContain("SECRET_HOST_ACCOUNT_LOGIN", fikaReceipt, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("SECRET_GUEST1_ACCOUNT_LOGIN", fikaReceipt, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("SECRET_GUEST2_ACCOUNT_LOGIN", fikaReceipt, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("SECRET_LOGGED_OUT_LOGIN", fikaReceipt, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("SECRET_UNINIT_LOGIN", fikaReceipt, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("headless_dedicated_node", fikaReceipt, StringComparison.OrdinalIgnoreCase);

            // Session, excluded profiles, multipliers, rules, floor, and top-12 truncation checks
            Assert.Contains("FIKA Co-op", fikaReceipt, StringComparison.Ordinal);
            Assert.Contains("partyLevel=26", fikaReceipt, StringComparison.Ordinal); // round((20+31+27)/3 = 26)
            Assert.Contains("1 headless", fikaReceipt, StringComparison.Ordinal);
            Assert.Contains("1 logged-out", fikaReceipt, StringComparison.Ordinal);
            Assert.Contains("1 uninit", fikaReceipt, StringComparison.Ordinal);
            Assert.Contains("staticMult=1.50x", fikaReceipt, StringComparison.Ordinal);
            Assert.Contains("looseMult=2.50x", fikaReceipt, StringComparison.Ordinal);
            Assert.Contains("Operation Aquarius - Part 1", fikaReceipt, StringComparison.Ordinal);
            Assert.Contains("Unknown key", fikaReceipt, StringComparison.Ordinal);
            Assert.Contains("+1 worn", fikaReceipt, StringComparison.Ordinal);
            Assert.Contains("other keys across", fikaReceipt, StringComparison.Ordinal);

            // Verify mounted StaticWeapon (mounted_nsv_weapon_1) was excluded from container count (only 2 real static containers!)
            Assert.Contains("Containers (2 spawned / 2 defs;", fikaReceipt, StringComparison.Ordinal);
            Assert.Contains("1 frc", fikaReceipt, StringComparison.Ordinal);

            // B. Player-Host FIKA Transit Raid 2 -> stays FIKA Co-op in receipt!
            receiptRecorder.Entries.Clear();
            await tracker.HandleStaticAsync("/client/match/local/start", """{"location":"bigmap","transitionType":"Common"}""", hostId, "{}", CancellationToken.None);
            _ = generator.GenerateLocationLoot("bigmap");
            string transitReceipt = Assert.Single(receiptRecorder.Entries, static e => e.Level == "Info").Message;
            Assert.Contains("FIKA Co-op (transit", transitReceipt, StringComparison.Ordinal);
            Assert.InRange(transitReceipt.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Length, 10, 25);

            // C. Solo Raid after /fika/raid/leave -> logs Solo mode!
            receiptRecorder.Entries.Clear();
            await tracker.HandleStaticAsync("/fika/raid/leave", $$$"""{"serverId":"{{{hostId}}}","profileId":"{{{hostId}}}"}""", hostId, "{}", CancellationToken.None);
            await tracker.HandleStaticAsync("/client/match/local/start", """{"location":"bigmap"}""", hostId, "{}", CancellationToken.None);
            _ = generator.GenerateLocationLoot("bigmap");
            string soloReceipt = Assert.Single(receiptRecorder.Entries, static e => e.Level == "Info").Message;
            Assert.Contains("Solo (isolated", soloReceipt, StringComparison.Ordinal);
            Assert.Contains("partyLevel=20", soloReceipt, StringComparison.Ordinal);
            Assert.InRange(soloReceipt.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Length, 10, 25);

            // D. [ThreadStatic] nested stack discipline, Finalizer cleanup on mid-generation exception, and observer fault isolation
            var throwingLoc = (Location)RuntimeHelpers.GetUninitializedObject(typeof(Location));
            typeof(Location).GetProperty(nameof(Location.StaticContainers))!.SetValue(
                throwingLoc,
                new LazyLoad<StaticContainerDetails>(() => throw new InvalidOperationException("Simulated SPT disk failure"), false));
            typeof(Location).GetProperty(nameof(Location.StaticAmmo))!.SetValue(
                throwingLoc,
                new Dictionary<string, IEnumerable<StaticAmmoDetails>>());
            env.LocationTable.GetDictionary()["throwing_map"] = throwingLoc;

            RaidReceiptContext outer = RaidReceiptContext.Push("outer_map");
            try
            {
                Assert.Same(outer, RaidReceiptContext.Current);
                var ex = Assert.Throws<InvalidOperationException>(() => generator.GenerateLocationLoot("throwing_map"));
                Assert.Contains("Simulated SPT disk failure", ex.Message, StringComparison.Ordinal);
                Assert.Same(outer, RaidReceiptContext.Current); // Inner context popped by Finalizer without swallowing SPT exception!
            }
            finally
            {
                Assert.Same(outer, RaidReceiptContext.Pop());
                Assert.Null(RaidReceiptContext.Current);
                env.LocationTable.GetDictionary().Remove("throwing_map");
            }
        }
        finally
        {
            RaidLootReceiptFeature.ResetGlobalPatchForTest();
        }
    }

    [SptDataFact]
    public async Task LiveSptParityAndReceipt_ShouldPreserveExact1To1PoolAndLootPurity_ZeroRandomUtilTouch_AndBoundedReceipts()
    {
        RaidLootReceiptFeature.ResetGlobalPatchForTest();
        try
        {
            string sptDataPath = Environment.GetEnvironmentVariable("SPT_DATA_PATH")!;
            var questId = new MongoId("59689ee586f7740d1570bbd5");

            RaidSnapshot MakeSnap(string mapId) => new(
                mapId,
                PartyLevel: 24,
                [new PlayerRaidState(24, FrozenSet.Create(questId), FrozenSet<MongoId>.Empty)]);

            var harnessOff = await RealSptRaidEngineHarness.CreateAsync(
                sptDataPath,
                presetName: "Balanced",
                configure: static cfg => cfg.DebugLogs = false,
                snapshotFactory: MakeSnap);

            var harnessOn = await RealSptRaidEngineHarness.CreateAsync(
                sptDataPath,
                presetName: "Balanced",
                configure: static cfg => cfg.DebugLogs = true,
                snapshotFactory: MakeSnap);

            // 1. Verify exact 1:1 StaticLoot & LooseLoot pool parity (bit-for-bit identical weights & probabilities)
            foreach (string map in new[] { "bigmap", "tarkovstreets" })
            {
                Location locOff = harnessOff.LocationTable.GetLocation(map)!;
                Location locOn = harnessOn.LocationTable.GetLocation(map)!;

                var staticOff = locOff.StaticLoot!.Value!;
                var staticOn = locOn.StaticLoot!.Value!;
                Assert.Equal(staticOff.Count, staticOn.Count);
                foreach (var (cid, detailsOff) in staticOff)
                {
                    StaticLootDetails detailsOn = staticOn[cid];
                    Assert.Equal(
                        (detailsOff.ItemCountDistribution ?? []).Select(static c => (c.Count, c.RelativeProbability)),
                        (detailsOn.ItemCountDistribution ?? []).Select(static c => (c.Count, c.RelativeProbability)));
                    Assert.Equal(
                        (detailsOff.ItemDistribution ?? []).Select(static d => (d.Tpl, d.RelativeProbability)),
                        (detailsOn.ItemDistribution ?? []).Select(static d => (d.Tpl, d.RelativeProbability)));
                }

                var looseOff = locOff.LooseLoot!.Value!.Spawnpoints!.ToArray();
                var looseOn = locOn.LooseLoot!.Value!.Spawnpoints!.ToArray();
                Assert.Equal(looseOff.Length, looseOn.Length);
                for (int i = 0; i < looseOff.Length; i++)
                {
                    Assert.Equal(looseOff[i].LocationId, looseOn[i].LocationId);
                    Assert.Equal(looseOff[i].Probability, looseOn[i].Probability);
                    Assert.Equal(
                        (looseOff[i].ItemDistribution ?? []).Select(static d => (d.ComposedKey?.Key, d.RelativeProbability)),
                        (looseOn[i].ItemDistribution ?? []).Select(static d => (d.ComposedKey?.Key, d.RelativeProbability)));
                }
            }

            // 2. Capture pre-receipt SpawnpointTemplate snapshot at Priority.High (before Priority.Last receipt Postfix)
            //    and guard RandomUtil during receipt Postfix execution to prove 0 RNG calls and 0 loot mutations!
            using var purityAudit = new ReceiptPurityAuditScope();

            foreach (string map in new[] { "bigmap", "tarkovstreets" })
            {
                List<SpawnpointTemplate> lootOff = harnessOff.Generator.GenerateLocationLoot(map);
                Assert.NotEmpty(lootOff);
                Assert.Empty(harnessOff.ReceiptLogEntries);

                harnessOn.ClearReceiptLogs();
                ReceiptPurityAuditScope.Reset();
                List<SpawnpointTemplate> lootOn = harnessOn.Generator.GenerateLocationLoot(map);
                Assert.NotEmpty(lootOn);

                // Exact 0 RandomUtil calls during receipt emission & 100% identical SpawnpointTemplate + SptLootItem items before vs after receipt!
                Assert.Equal(0, ReceiptPurityAuditScope.RandomCallsDuringReceipt);
                var preReceiptSnapshot = ReceiptPurityAuditScope.PreReceiptLootSnapshot;
                Assert.NotNull(preReceiptSnapshot);
                var postReceiptSnapshot = ReceiptPurityAuditScope.SnapshotLoot(lootOn);
                Assert.Equal(preReceiptSnapshot!.Count, postReceiptSnapshot.Count);
                for (int i = 0; i < preReceiptSnapshot.Count; i++)
                {
                    Assert.Equal(preReceiptSnapshot[i].Id, postReceiptSnapshot[i].Id);
                    Assert.Equal(preReceiptSnapshot[i].IsContainer, postReceiptSnapshot[i].IsContainer);
                    Assert.Equal(preReceiptSnapshot[i].Items, postReceiptSnapshot[i].Items);
                }

                // harnessOn emitted 0 standalone feature lines and 1 bounded receipt <= 25 lines!
                Assert.Empty(harnessOn.ContainerLogEntries);
                Assert.Empty(harnessOn.LooseLogEntries);

                string receipt = Assert.Single(harnessOn.ReceiptLogEntries, static e => e.Level == "Info").Message;
                string[] lines = receipt.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
                Assert.InRange(lines.Length, 10, 25);
                Assert.Contains("Pre-Raid Loot Receipt:", receipt, StringComparison.Ordinal);
            }
        }
        finally
        {
            RaidLootReceiptFeature.ResetGlobalPatchForTest();
        }
    }

    [Fact]
    public async Task LooseTelemetryAndReceipt_ShouldClassifyDampeningAndMixedOmitsSeparately_PreserveGuarLabelsWhenBoostOff_AndAttributeScavNoteToTriggerSession()
    {
        RaidLootReceiptFeature.ResetGlobalPatchForTest();
        try
        {
            var snapshot = SptDatabaseLoader.LoadSyntheticFixture();
            var env = snapshot.CreateFreshEnvironment();

            var cfgProvider = new ConfigProvider(
                ConfigLoader.Resolve(new KeysInLootConfig
                {
                    Enabled = true,
                    DebugLogs = true,
                    Preset = "Balanced",
                    MaxCombinedKeyMultiplier = 2.0,
                    EnableLevelScaling = false,
                    EnableOwnedKeyDampening = true,
                    OwnedKeyMultiplier = 0.2,
                    EnableQuestKeyBoost = true,
                    QuestKeyBoostMultiplier = 2.5,
                    EnableHomeMapBoost = true,
                    HomeMapBoostMultiplier = 1.5,
                    EnableLooseKeyBoost = true,
                    LooseKeyMultiplier = 1.0,
                    MaxLooseKeyProbability = 0.35
                }),
                AppContext.BaseDirectory);

            var itemFilter = new ItemFilterService(env.ItemConfig);
            var keyCatalog = new KeyCatalog(cfgProvider, env.TemplateTable, itemFilter, TestLoggerProxy.Create<KeyCatalog>());
            keyCatalog.Hydrate();

            KeyDescriptor ownedKey = keyCatalog.Keys.First(k => k.MaxUses >= 20 && !k.ExemptFromDampening && k.Kind == KeyKind.Key);
            KeyDescriptor questHomeKey = keyCatalog.Keys.First(k =>
                k.Id != ownedKey.Id
                && k.QuestIds.Count > 0
                && k.HomeMaps.Contains("bigmap")
                && !k.ExemptFromDampening);
            KeyDescriptor zeroOwnedKey = keyCatalog.Keys.First(k =>
                k.Id != ownedKey.Id
                && k.Id != questHomeKey.Id
                && k.MaxUses >= 20
                && !k.ExemptFromDampening);
            var nonKeyTpl = new MongoId("57347ca924597744596b4e71");

            var scavOtherId = new MongoId("111111111111111111119901");
            var hostPmcId = new MongoId("222222222222222222229902");
            DateTimeOffset nowUtc = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());

            var profiles = new Dictionary<MongoId, SptProfile>
            {
                [scavOtherId] = CreateFullProfile(
                    scavOtherId,
                    "scav_login",
                    "ScavMate",
                    "Usec",
                    MemberCategory.Default,
                    level: 20,
                    items: [CreateKeyItem(ownedKey.Id, used: 0)],
                    quests: []),
                [hostPmcId] = CreateFullProfile(
                    hostPmcId,
                    "host_login",
                    "HostPmc",
                    "Bear",
                    MemberCategory.Default,
                    level: 20,
                    items: [CreateKeyItem(ownedKey.Id, used: 0)],
                    quests: [new QuestStatus { QId = questHomeKey.QuestIds.First(), StartTime = 0, Status = QuestStatusEnum.Started, StatusTimers = [] }])
            };

            var saveServer = CreateSaveServer(profiles);
            var activityService = CreateActivityService(new Dictionary<MongoId, DateTimeOffset>
            {
                [scavOtherId] = nowUtc,
                [hostPmcId] = nowUtc
            });

            var tracker = new SessionRouteTracker(SptDatabaseLoader.CreateSptJsonUtil(), TestLoggerProxy.Create<SessionRouteTracker>());
            tracker.SetClockForTest(() => nowUtc);
            var snapshotProvider = new RaidSnapshotProvider(saveServer, activityService, tracker, env.TemplateTable, TestLoggerProxy.Create<RaidSnapshotProvider>());
            snapshotProvider.SetClockForTest(() => nowUtc);

            // Synthetic LooseLoot with:
            // (1) Pure key spot at base=0.50 >= cap=0.35, dampened by ownedKeyMultiplier=0.2 -> MUST classify as damp/eq (NOT >=cap).
            // (2) Pure key spot at base=0.10 < cap=0.35 with questHomeKey (2.0 * 1.5 = 3.0 > MaxCombined=2.0) -> triggers loose ClampHits >= 1.
            // (3) Dynamic guaranteed spot (Probability=1.0, IsAlwaysSpawn=false) -> MUST stay guar/frc even when boost is OFF.
            // (4) Mixed spot with zero non-key mass and ownedKey when ownedKeyMultiplier=0 -> tested below for separate mixed omit tally.
            Spawnpoint MakePureSpot(string id, double prob, MongoId tpl, bool alwaysSpawn = false) => new()
            {
                LocationId = id,
                Probability = prob,
                Template = SptDatabaseLoader.CreateSpawnpointTemplate(
                    id,
                    [new SptLootItem { Id = new MongoId(), ComposedKey = $"ck_{id}", Template = tpl }],
                    isContainer: false,
                    isAlwaysSpawn: alwaysSpawn),
                ItemDistribution = [new LooseLootItemDistribution { ComposedKey = new ComposedKey { Key = $"ck_{id}" }, RelativeProbability = 1.0 }]
            };

            var mixedZeroNonKeySpot = new Spawnpoint
            {
                LocationId = "mixed_zero_nonkey",
                Probability = 0.25,
                Template = SptDatabaseLoader.CreateSpawnpointTemplate(
                    "mixed_zero_nonkey",
                    [
                        new SptLootItem { Id = new MongoId(), ComposedKey = "ck_mixed_k", Template = zeroOwnedKey.Id },
                        new SptLootItem { Id = new MongoId(), ComposedKey = "ck_mixed_nk", Template = nonKeyTpl }
                    ],
                    isContainer: false,
                    isAlwaysSpawn: false),
                ItemDistribution =
                [
                    new LooseLootItemDistribution { ComposedKey = new ComposedKey { Key = "ck_mixed_k" }, RelativeProbability = 1.0 },
                    new LooseLootItemDistribution { ComposedKey = new ComposedKey { Key = "ck_mixed_nk" }, RelativeProbability = 0.0 }
                ]
            };

            LooseLoot origLoose = env.LocationTable.Bigmap!.LooseLoot!.Value!;
            var customLoose = origLoose with
            {
                SpawnpointCount = new SpawnpointCount { Mean = 3.0, Std = 0.0 },
                SpawnpointsForced = [],
                Spawnpoints =
                [
                    MakePureSpot("pure_damp_above_cap", 0.50, ownedKey.Id),
                    MakePureSpot("pure_clamped_quest", 0.10, questHomeKey.Id),
                    MakePureSpot("dynamic_prob_one_guar", 1.0, questHomeKey.Id, alwaysSpawn: false)
                ]
            };
            typeof(Location).GetProperty(nameof(Location.LooseLoot))!.SetValue(
                env.LocationTable.Bigmap!,
                new LazyLoad<LooseLoot>(() => customLoose, false));

            var pipeline = new WeightPipeline([
                new LevelProgressionFeature(),
                new HomeMapAffinityFeature(),
                new OwnedKeyDampeningFeature(env.TemplateTable),
                new ActiveQuestBoostFeature()
            ]);
            var looseFeature = new LooseLootFeature(cfgProvider, keyCatalog, snapshotProvider, pipeline, TestLoggerProxy.Create<LooseLootFeature>());
            var (receiptLogger, receiptRecorder) = TestLoggerProxy.CreateRecording<RaidLootReceiptFeature>();
            var receiptFeature = new RaidLootReceiptFeature(
                cfgProvider, keyCatalog, env.TemplateTable, env.LocationTable, env.LocationConfig, itemFilter, receiptLogger);

            looseFeature.Register("bigmap", env.LocationTable.Bigmap!, "bigmap");
            receiptFeature.Initialize();

            static void EnsureRandomisationConfig(InMemorySptEnvironment targetEnv)
            {
                targetEnv.LocationConfig.StaticLootMultiplier ??= new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase) { ["bigmap"] = 1.0 };
                targetEnv.LocationConfig.LooseLootMultiplier ??= new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase) { ["bigmap"] = 1.0 };
                targetEnv.LocationConfig.ContainerRandomisationSettings ??= new ContainerRandomisationSettings
                {
                    Enabled = false,
                    Maps = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase),
                    ContainerTypesToNotRandomise = []
                };
            }

            EnsureRandomisationConfig(env);
            LocationLootGenerator generator = CreateInMemoryGenerator(env);

            // Trigger Solo raid as hostPmcId.
            await tracker.HandleStaticAsync("/client/match/local/start", """{"location":"bigmap"}""", hostPmcId, "{}", CancellationToken.None);
            _ = generator.GenerateLocationLoot("bigmap");

            string hostReceipt = Assert.Single(receiptRecorder.Entries, static e => e.Level == "Info").Message;
            Assert.Contains("ClampHits=1", hostReceipt, StringComparison.Ordinal);
            Assert.Contains("3 pure (1 guar, 0 >=cap, 1 boosted/1 damp E:0.60->0.26, 0 omit)", hostReceipt, StringComparison.Ordinal);

            // Verify mixed-spot omission is tracked separately from pure omissions.
            var zeroOwnedCfgProvider = new ConfigProvider(
                ConfigLoader.Resolve(new KeysInLootConfig
                {
                    Enabled = true,
                    DebugLogs = true,
                    Preset = "Balanced",
                    EnableOwnedKeyDampening = true,
                    OwnedKeyMultiplier = 0.0,
                    EnableLooseKeyBoost = true,
                    LooseKeyMultiplier = 1.0,
                    MaxLooseKeyProbability = 0.35
                }),
                AppContext.BaseDirectory);
            var mixedEnv = snapshot.CreateFreshEnvironment();
            var mixedCatalog = new KeyCatalog(zeroOwnedCfgProvider, mixedEnv.TemplateTable, new ItemFilterService(mixedEnv.ItemConfig), TestLoggerProxy.Create<KeyCatalog>());
            mixedCatalog.Hydrate();
            var mixedLoose = mixedEnv.LocationTable.Bigmap!.LooseLoot!.Value! with
            {
                SpawnpointCount = new SpawnpointCount { Mean = 2.0, Std = 0.0 },
                SpawnpointsForced = [],
                Spawnpoints = [mixedZeroNonKeySpot]
            };
            typeof(Location).GetProperty(nameof(Location.LooseLoot))!.SetValue(
                mixedEnv.LocationTable.Bigmap!,
                new LazyLoad<LooseLoot>(() => mixedLoose, false));
            var zeroOwnerSaveServer = CreateSaveServer(new Dictionary<MongoId, SptProfile>
            {
                [hostPmcId] = CreateFullProfile(
                    hostPmcId, "host_login", "HostPmc", "Bear", MemberCategory.Default, level: 20,
                    items: [CreateKeyItem(zeroOwnedKey.Id, used: 0)], quests: [])
            });
            var zeroOwnerSnap = new RaidSnapshotProvider(zeroOwnerSaveServer, activityService, tracker, mixedEnv.TemplateTable, TestLoggerProxy.Create<RaidSnapshotProvider>());
            zeroOwnerSnap.SetClockForTest(() => nowUtc);
            var mixedLooseFeature = new LooseLootFeature(zeroOwnedCfgProvider, mixedCatalog, zeroOwnerSnap, pipeline, TestLoggerProxy.Create<LooseLootFeature>());
            var (mixedReceiptLogger, mixedReceiptRecorder) = TestLoggerProxy.CreateRecording<RaidLootReceiptFeature>();
            var mixedReceiptFeature = new RaidLootReceiptFeature(
                zeroOwnedCfgProvider, mixedCatalog, mixedEnv.TemplateTable, mixedEnv.LocationTable, mixedEnv.LocationConfig, new ItemFilterService(mixedEnv.ItemConfig), mixedReceiptLogger);
            mixedLooseFeature.Register("bigmap", mixedEnv.LocationTable.Bigmap!, "bigmap");
            mixedReceiptFeature.Initialize();

            EnsureRandomisationConfig(mixedEnv);
            LocationLootGenerator mixedGen = CreateInMemoryGenerator(mixedEnv);
            await tracker.HandleStaticAsync("/client/match/local/start", """{"location":"bigmap"}""", hostPmcId, "{}", CancellationToken.None);
            _ = mixedGen.GenerateLocationLoot("bigmap");
            string mixedReceipt = Assert.Single(mixedReceiptRecorder.Entries, static e => e.Level == "Info").Message;
            Assert.Contains("0 pure (0 guar, 0 >=cap, 0 boosted E:0.00->0.00, 0 omit), 1 mixed (1 omit)", mixedReceipt, StringComparison.Ordinal);

            // Verify Boost=OFF still labels Probability >= 1.0 (IsAlwaysSpawn=false) loose points as guar/frc rather than rolled.
            var boostOffCfg = new ConfigProvider(
                ConfigLoader.Resolve(new KeysInLootConfig
                {
                    Enabled = true,
                    DebugLogs = true,
                    Preset = "Balanced",
                    EnableLooseKeyBoost = false
                }),
                AppContext.BaseDirectory);
            var boostOffEnv = snapshot.CreateFreshEnvironment();
            var boostOffCatalog = new KeyCatalog(boostOffCfg, boostOffEnv.TemplateTable, new ItemFilterService(boostOffEnv.ItemConfig), TestLoggerProxy.Create<KeyCatalog>());
            boostOffCatalog.Hydrate();
            var boostOffLoose = boostOffEnv.LocationTable.Bigmap!.LooseLoot!.Value! with
            {
                SpawnpointCount = new SpawnpointCount { Mean = 1.0, Std = 0.0 },
                SpawnpointsForced = [],
                Spawnpoints = [MakePureSpot("dynamic_prob_one_boost_off", 1.0, questHomeKey.Id, alwaysSpawn: false)]
            };
            typeof(Location).GetProperty(nameof(Location.LooseLoot))!.SetValue(
                boostOffEnv.LocationTable.Bigmap!,
                new LazyLoad<LooseLoot>(() => boostOffLoose, false));
            var boostOffLooseFeature = new LooseLootFeature(boostOffCfg, boostOffCatalog, snapshotProvider, pipeline, TestLoggerProxy.Create<LooseLootFeature>());
            var (boostOffLogger, boostOffRecorder) = TestLoggerProxy.CreateRecording<RaidLootReceiptFeature>();
            var boostOffReceiptFeature = new RaidLootReceiptFeature(
                boostOffCfg, boostOffCatalog, boostOffEnv.TemplateTable, boostOffEnv.LocationTable, boostOffEnv.LocationConfig, new ItemFilterService(boostOffEnv.ItemConfig), boostOffLogger);
            boostOffLooseFeature.Register("bigmap", boostOffEnv.LocationTable.Bigmap!, "bigmap");
            boostOffReceiptFeature.Initialize();

            EnsureRandomisationConfig(boostOffEnv);
            LocationLootGenerator boostOffGen = CreateInMemoryGenerator(boostOffEnv);
            await tracker.HandleStaticAsync("/client/match/local/start", """{"location":"bigmap"}""", hostPmcId, "{}", CancellationToken.None);
            _ = boostOffGen.GenerateLocationLoot("bigmap");
            string boostOffReceipt = Assert.Single(boostOffRecorder.Entries, static e => e.Level == "Info").Message;
            Assert.Contains("boost=OFF | 1 keys (1 guar/frc, 0 rolled)", boostOffReceipt, StringComparison.Ordinal);
        }
        finally
        {
            RaidLootReceiptFeature.ResetGlobalPatchForTest();
        }
    }

    private static LocationLootGenerator CreateInMemoryGenerator(InMemorySptEnvironment env)
    {
        JsonUtil jsonUtil = SptDatabaseLoader.CreateSptJsonUtil();
        var cloner = new SPTarkov.Server.Core.Utils.Cloners.FastCloner();
        var rand = new RandomUtil(NoOpProxy.Create<ISptLogger<RandomUtil>>(), cloner);

        var localeTable = (LocaleTable)RuntimeHelpers.GetUninitializedObject(typeof(LocaleTable));
        typeof(LocaleTable).GetProperty(nameof(LocaleTable.Global))!.SetValue(localeTable, new Dictionary<string, LazyLoad<GlobalLocaleDictionary>>
        {
            ["en"] = new(() => new GlobalLocaleDictionary(), true)
        });
        typeof(LocaleTable).GetProperty(nameof(LocaleTable.Languages))!.SetValue(localeTable, new Dictionary<string, string> { ["en"] = "English" });

        var localeCfg = jsonUtil.Deserialize<LocaleConfig>(
            """{"gameLocale":"en","serverLocale":"en","fallbacks":{"en":"en"},"serverSupportedLocales":["en"]}""")!;
        var localeSvc = new LocaleService(NoOpProxy.Create<ISptLogger<LocaleService>>(), localeTable, localeCfg);
        var serverLocSvc = new MinimalLocalisationService(rand, localeSvc, jsonUtil);

        var globalTable = (GlobalTable)RuntimeHelpers.GetUninitializedObject(typeof(GlobalTable));
        typeof(GlobalTable).GetProperty(nameof(GlobalTable.ItemPresets))!.SetValue(globalTable, new Dictionary<MongoId, Preset>());

        typeof(TemplateTable).GetProperty(nameof(TemplateTable.DefaultEquipmentPresets))!.SetValue(env.TemplateTable, new List<DefaultEquipmentPreset>());
        env.LocationConfig.FitLootIntoContainerAttempts = 10;
        env.LocationConfig.TplsToStripChildItemsFrom ??= [];
        env.LocationConfig.LooseLootBlacklist ??= new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        PropertyInfo parentProp = typeof(TemplateItem).GetProperty(nameof(TemplateItem.Parent))!;
        foreach (var (id, tpl) in env.TemplateTable.Items)
        {
            if (tpl != null)
            {
                if (tpl.Parent == id)
                {
                    parentProp.SetValue(tpl, default(MongoId));
                }

                if (tpl.Properties != null)
                {
                    if (tpl.Properties.StackMaxSize <= 0)
                    {
                        tpl.Properties.StackMaxSize = 1;
                    }

                    if (env.ItemDimensions.TryGetValue(id, out var dims))
                    {
                        if (tpl.Properties.Width <= 0)
                        {
                            tpl.Properties.Width = dims.Width;
                        }

                        if (tpl.Properties.Height <= 0)
                        {
                            tpl.Properties.Height = dims.Height;
                        }
                    }
                    else
                    {
                        if (tpl.Properties.Width <= 0)
                        {
                            tpl.Properties.Width = 1;
                        }

                        if (tpl.Properties.Height <= 0)
                        {
                            tpl.Properties.Height = 1;
                        }
                    }

                    if (tpl.Properties.Grids != null)
                    {
                        foreach (Grid g in tpl.Properties.Grids)
                        {
                            if (g != null && string.IsNullOrEmpty(g.Name))
                            {
                                typeof(Grid).GetProperty(nameof(Grid.Name))!.SetValue(g, "main");
                            }
                        }
                    }
                }
            }
        }

        foreach (Location? loc in env.LocationTable.GetDictionary().Values)
        {
            if (loc == null)
            {
                continue;
            }

            if (loc.StaticAmmo == null)
            {
                typeof(Location).GetProperty(nameof(Location.StaticAmmo))!.SetValue(loc, new Dictionary<string, IEnumerable<StaticAmmoDetails>>());
            }

            if (loc.Statics == null)
            {
                var statics = (StaticContainer)RuntimeHelpers.GetUninitializedObject(typeof(StaticContainer));
                statics.Containers = new Dictionary<string, ContainerData>();
                statics.ContainersGroups = new Dictionary<string, ContainerMinMax>();
                typeof(Location).GetProperty(nameof(Location.Statics))!.SetValue(loc, statics);
            }

            if (loc.StaticContainers == null)
            {
                typeof(Location).GetProperty(nameof(Location.StaticContainers))!.SetValue(
                    loc,
                    new LazyLoad<StaticContainerDetails>(() => new StaticContainerDetails
                    {
                        StaticContainers = [],
                        StaticWeapons = [],
                        StaticForced = []
                    }, false));
            }
        }

        var itemFilter = new ItemFilterService(env.ItemConfig);
        var baseClassSvc = new ItemBaseClassService(NoOpProxy.Create<ISptLogger<ItemBaseClassService>>(), env.TemplateTable, serverLocSvc);
        baseClassSvc.HydrateItemBaseClassCache();

        Type hbHelperType = typeof(ItemHelper).GetConstructors()[0].GetParameters()[3].ParameterType;
        object hbHelper = RuntimeHelpers.GetUninitializedObject(hbHelperType);
        var itemHelper = (ItemHelper)Activator.CreateInstance(typeof(ItemHelper), new object?[]
        {
            NoOpProxy.Create<ISptLogger<ItemHelper>>(),
            env.TemplateTable,
            rand,
            hbHelper,
            baseClassSvc,
            itemFilter,
            serverLocSvc,
            localeSvc,
            cloner
        })!;

        var presetHelper = new PresetHelper(globalTable, itemHelper, cloner);
        var seasonalCfg = (SeasonalEventConfig)RuntimeHelpers.GetUninitializedObject(typeof(SeasonalEventConfig));
        seasonalCfg.EnableSeasonalEventDetection = false;
        seasonalCfg.Events = [];
        seasonalCfg.ChristmasContainerIds = [];
        var seasonalSvc = ContainerLootSimulator.CreateTestSeasonalEventService();

        return new LocationLootGenerator(
            TestLoggerProxy.Create<LocationLootGenerator>(),
            env.LocationTable,
            rand,
            itemHelper,
            presetHelper,
            serverLocSvc,
            seasonalSvc,
            itemFilter,
            env.LocationConfig,
            seasonalCfg,
            new CounterTrackerHelper(),
            cloner);
    }

    private static SptProfile CreateFullProfile(
        MongoId sessionId,
        string secretLoginUsername,
        string nickname,
        string side,
        MemberCategory memberCategory,
        int level,
        List<Item> items,
        List<QuestStatus> quests) => new()
    {
        ProfileInfo = new ProfileInfoModel
        {
            ProfileId = sessionId,
            Username = secretLoginUsername
        },
        CharacterData = new Characters
        {
            PmcData = new PmcData
            {
                Id = sessionId,
                SessionId = sessionId,
                Info = new PmcInfo
                {
                    Nickname = nickname,
                    Side = side,
                    Level = level,
                    MemberCategory = memberCategory
                },
                Inventory = new BotBaseInventory { Items = items },
                Quests = quests
            }
        }
    };

    private static Item CreateKeyItem(MongoId tpl, int used) => new()
    {
        Id = new MongoId(),
        Template = tpl,
        Upd = new Upd { Key = new UpdKey { NumberOfUsages = used } }
    };

    private static SaveServer CreateSaveServer(Dictionary<MongoId, SptProfile> profiles)
    {
        var saveServer = (SaveServer)RuntimeHelpers.GetUninitializedObject(typeof(SaveServer));
        typeof(SaveServer).GetField("profiles", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(saveServer, new ConcurrentDictionary<MongoId, SptProfile>(profiles));
        return saveServer;
    }

    private static ProfileActivityService CreateActivityService(Dictionary<MongoId, DateTimeOffset> active)
    {
        var svc = new ProfileActivityService(
            new TimeUtil(),
            (SaveServer)RuntimeHelpers.GetUninitializedObject(typeof(SaveServer)));
        var map = (ConcurrentDictionary<MongoId, ProfileActivityData>)typeof(ProfileActivityService)
            .GetField("_activeProfiles", BindingFlags.NonPublic | BindingFlags.Instance)!
            .GetValue(svc)!;
        foreach (var (id, ts) in active)
        {
            long sec = ts.ToUnixTimeSeconds();
            map[id] = new ProfileActivityData { ClientStartedTimestamp = sec, LastActive = sec };
        }

        return svc;
    }

    private sealed class MinimalLocalisationService(RandomUtil rand, LocaleService localeSvc, JsonUtil jsonUtil)
        : ServerLocalisationService(NoOpProxy.Create<ISptLogger<ServerLocalisationService>>(), rand, localeSvc, jsonUtil, null!)
    {
        protected override void LoadLocales()
        {
            LoadedLocales["en"] = new LazyLoad<Dictionary<string, string>>(() => new Dictionary<string, string>(), true);
            LocalesHydrated = true;
        }
    }

#pragma warning disable CA1852
    private class NoOpProxy : DispatchProxy
#pragma warning restore CA1852
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            Type? ret = targetMethod?.ReturnType;
            if (ret == null || ret == typeof(void))
            {
                return null;
            }

            return ret.IsValueType ? Activator.CreateInstance(ret) : null;
        }

        public static T Create<T>() => Create<T, NoOpProxy>();
    }

    private sealed class HarmonyBlockingLoadContext(string baseDirectory)
        : AssemblyLoadContext("ZeroHarmonyIsolationGate", isCollectible: true)
    {
        public List<string> BlockedLoadAttempts { get; } = [];

        protected override Assembly? Load(AssemblyName assemblyName)
        {
            string simple = assemblyName.Name ?? string.Empty;
            if (simple.StartsWith("0Harmony", StringComparison.OrdinalIgnoreCase)
                || simple.StartsWith("MonoMod", StringComparison.OrdinalIgnoreCase)
                || simple.Equals("SPTarkov.Reflection", StringComparison.OrdinalIgnoreCase))
            {
                BlockedLoadAttempts.Add(simple);
                throw new FileNotFoundException($"Blocked assembly '{simple}' was requested when DebugLogs is false.");
            }

            if (simple.StartsWith("SPTarkov.", StringComparison.OrdinalIgnoreCase)
                || simple.Equals("FastCloner", StringComparison.OrdinalIgnoreCase)
                || simple.Equals("SemanticVersioning", StringComparison.OrdinalIgnoreCase))
            {
                string candidatePath = System.IO.Path.Combine(baseDirectory, $"{simple}.dll");
                if (File.Exists(candidatePath))
                {
                    return LoadFromAssemblyPath(candidatePath);
                }
            }

            return null;
        }
    }

    [SptDataFact]
    public async Task LiveSptHarness_SimulateWholeRaids_ShouldMatchPreRaidLootReceipt1To1AcrossRaritiesContainersLooseAndGuardrails()
    {
        RaidLootReceiptFeature.ResetGlobalPatchForTest();
        try
        {
            string sptDataPath = Environment.GetEnvironmentVariable("SPT_DATA_PATH")!;
            var harness = await RealSptRaidEngineHarness.CreateAsync(
                sptDataPath,
                presetName: "Balanced",
                configure: static cfg => cfg.DebugLogs = true);

            var containersRegex = new Regex(
                @"^\s*Containers\s*\((?<sp>\d+)\s+spawned\s*/\s*\d+\s+defs;\s+\d+\s+pools\s+calibrated;\s+\d+\s+keys:\s+(?<rnd>\d+)\s+rnd,\s+(?<frc>\d+)\s+frc(?:,\s+(?<nested>\d+)\s+nested)?\):",
                RegexOptions.Multiline | RegexOptions.CultureInvariant);
            var looseRegex = new Regex(
                @"^\s*Loose\s*:\s*(?<pts>\d+)\s+pts\s*\|.*\|\s*(?<tot>\d+)\s+keys\s*\((?<guar>\d+)\s+guar/frc,\s*(?<rolled>\d+)\s+rolled\)\s*\|\s*(?<caps>\d+)\s+cap\s+hits",
                RegexOptions.Multiline | RegexOptions.CultureInvariant);
            var spawnedRegex = new Regex(
                @"^\s*Spawned\s+Keys\s*\((?<tot>\d+)\s+total:\s+(?<ctr>\d+)\s+container,\s+(?<loose>\d+)\s+loose\s*\|\s*Common:(?<c>\d+),\s*Rare:(?<r>\d+),\s*SuperRare:(?<sr>\d+),\s*UltraRare:(?<a>\d+),\s*Card:(?<card>\d+)",
                RegexOptions.Multiline | RegexOptions.CultureInvariant);

            static int ParseInt(Match m, string group) =>
                m.Groups[group].Success ? int.Parse(m.Groups[group].Value, CultureInfo.InvariantCulture) : 0;

            foreach (var (mapInput, raids) in new (string Map, int Raids)[]
                     {
                         ("customs", 5),
                         ("tarkovstreets", 3),
                         ("labyrinth", 3),
                         ("icebreaker", 3),
                         ("laboratory_dark", 3)
                     })
            {
                harness.ClearReceiptLogs();
                WholeRaidSummaryStats stats = harness.SimulateWholeRaids(mapInput, raids);

                var receipts = harness.ReceiptLogEntries
                    .Where(static e => e.Level == "Info" && e.Message.Contains("Pre-Raid Loot Receipt:", StringComparison.Ordinal))
                    .Select(static e => e.Message)
                    .ToList();
                Assert.Equal(raids, receipts.Count);

                int recContainersSpawned = 0, recRndCtr = 0, recFrcCtr = 0, recNestedCtr = 0;
                int recLoosePts = 0, recLooseGuar = 0, recLooseRolled = 0, recLooseCaps = 0;
                int recTotalKeys = 0, recCtrCopies = 0, recLooseCopies = 0;
                RealRaidRarityBreakdown recRarity = RealRaidRarityBreakdown.Empty;

                foreach (string msg in receipts)
                {
                    Match cm = containersRegex.Match(msg);
                    Assert.True(cm.Success, $"Could not parse Containers line in receipt:\n{msg}");
                    recContainersSpawned += ParseInt(cm, "sp");
                    recRndCtr += ParseInt(cm, "rnd");
                    recFrcCtr += ParseInt(cm, "frc");
                    recNestedCtr += ParseInt(cm, "nested");

                    Match lm = looseRegex.Match(msg);
                    Assert.True(lm.Success, $"Could not parse Loose line in receipt:\n{msg}");
                    recLoosePts += ParseInt(lm, "pts");
                    recLooseGuar += ParseInt(lm, "guar");
                    recLooseRolled += ParseInt(lm, "rolled");
                    recLooseCaps += ParseInt(lm, "caps");

                    Match sm = spawnedRegex.Match(msg);
                    Assert.True(sm.Success, $"Could not parse Spawned Keys line in receipt:\n{msg}");
                    recTotalKeys += ParseInt(sm, "tot");
                    recCtrCopies += ParseInt(sm, "ctr");
                    recLooseCopies += ParseInt(sm, "loose");
                    recRarity = recRarity.Add(new RealRaidRarityBreakdown(
                        ParseInt(sm, "c"),
                        ParseInt(sm, "r"),
                        ParseInt(sm, "sr"),
                        ParseInt(sm, "a"),
                        ParseInt(sm, "card")));
                }

                // Exact 1:1 parity between RealSptRaidEngineHarness and RaidLootReceiptFeature
                Assert.Equal(recTotalKeys, stats.TotalKeys);
                Assert.Equal(recCtrCopies, stats.ContainerCopies);
                Assert.Equal(recLooseCopies, stats.LooseCopies);
                Assert.Equal(recRarity, stats.TotalRarity);
                Assert.Equal(recContainersSpawned, stats.TotalContainersSpawned);
                Assert.Equal(recRndCtr, stats.TotalRndContainerKeys);
                Assert.Equal(recFrcCtr, stats.TotalFrcContainerKeys);
                Assert.Equal(recNestedCtr, stats.NestedContainerKeys);
                Assert.Equal(recLoosePts, stats.Loose.SpawnedPoints);
                Assert.Equal(recLooseGuar, stats.Loose.GuarKeys);
                Assert.Equal(recLooseRolled, stats.Loose.RolledKeys);
                Assert.Equal(recLooseCaps, stats.Loose.CapHits);

                // Guardrails & structural invariants
                Assert.Equal(0, stats.Guardrails.CappedWorldKeyContainerDrops);
                Assert.Equal(0, stats.Guardrails.ExcludedSafeBankKeys);
                Assert.Equal(0, stats.Guardrails.SafeCommonRandomKeys);
                Assert.Equal(stats.TotalKeys, stats.SpawnedKeys.Sum(static k => k.TotalCopies));
                Assert.Equal(stats.TotalRarity, stats.ContainerRarity.Add(stats.Loose.AllRarity));
                Assert.Equal(
                    stats.ContainerRarity,
                    stats.ContainerRandomRarity.Add(stats.ContainerForcedRarity).Add(stats.NestedContainerRarity));
            }
        }
        finally
        {
            RaidLootReceiptFeature.ResetGlobalPatchForTest();
        }
    }

    [Fact]
    public async Task ManiacReceipt_WhenDebugLogsTrue_ShouldLogBounded25LineReceiptWithLevelAndOwnedOff_ZeroClampHits_AndActiveQuestFloor()
    {
        RaidLootReceiptFeature.ResetGlobalPatchForTest();
        try
        {
            var snapshot = SptDatabaseLoader.LoadSyntheticFixture();
            var env = snapshot.CreateFreshEnvironment();

            var cfgProvider = new ConfigProvider(
                ConfigLoader.Resolve(new KeysInLootConfig
                {
                    Enabled = true,
                    DebugLogs = true,
                    Preset = "Maniac"
                }),
                AppContext.BaseDirectory);

            var itemFilter = new ItemFilterService(env.ItemConfig);
            var keyCatalog = new KeyCatalog(cfgProvider, env.TemplateTable, itemFilter, TestLoggerProxy.Create<KeyCatalog>());
            keyCatalog.Hydrate();

            var dorm206KeyId = new MongoId("5780cfa52459777dfb276eb1");
            MongoId aquariusQuestId = keyCatalog.ById[dorm206KeyId].QuestIds.First();
            KeyDescriptor ownedStdKey = keyCatalog.Keys.First(static k => k.MaxUses >= 20 && !k.ExemptFromDampening && k.Kind == KeyKind.Key);

            var soloId = new MongoId("111111111111111111118888");
            DateTimeOffset nowUtc = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            var profiles = new Dictionary<MongoId, SptProfile>
            {
                [soloId] = CreateFullProfile(
                    soloId,
                    secretLoginUsername: "SECRET_MANIAC_LOGIN",
                    nickname: "CedarSolo",
                    side: "Bear",
                    memberCategory: MemberCategory.Default,
                    level: 1,
                    items: [CreateKeyItem(ownedStdKey.Id, used: 0)],
                    quests: [new QuestStatus { QId = aquariusQuestId, StartTime = 0, Status = QuestStatusEnum.Started, StatusTimers = [] }])
            };

            SaveServer saveServer = CreateSaveServer(profiles);
            ProfileActivityService activityService = CreateActivityService(new Dictionary<MongoId, DateTimeOffset>
            {
                [soloId] = nowUtc.AddSeconds(-3)
            });

            var tracker = new SessionRouteTracker(SptDatabaseLoader.CreateSptJsonUtil(), TestLoggerProxy.Create<SessionRouteTracker>());
            tracker.SetClockForTest(() => nowUtc);
            var snapshotProvider = new RaidSnapshotProvider(
                saveServer, activityService, tracker, env.TemplateTable, TestLoggerProxy.Create<RaidSnapshotProvider>());
            snapshotProvider.SetClockForTest(() => nowUtc);

            env.LocationConfig.StaticLootMultiplier ??= new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase) { ["bigmap"] = 1.0 };
            env.LocationConfig.LooseLootMultiplier ??= new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase) { ["bigmap"] = 1.0 };
            env.LocationConfig.ContainerRandomisationSettings ??= new ContainerRandomisationSettings
            {
                Enabled = false,
                Maps = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase),
                ContainerTypesToNotRandomise = []
            };

            var staticContDetails = new StaticContainerDetails
            {
                StaticWeapons = [],
                StaticForced = [],
                StaticContainers =
                [
                    new StaticContainerData
                    {
                        Probability = 1.0f,
                        Template = SptDatabaseLoader.CreateSpawnpointTemplate(
                            "maniac_jacket_1",
                            [new SptLootItem { Id = new MongoId("aaaaaaaaaaaaaaaaaaaaaa11"), Template = BalanceConstants.StandardJacketTemplateId }],
                            isContainer: true,
                            isAlwaysSpawn: true)
                    },
                    new StaticContainerData
                    {
                        Probability = 1.0f,
                        Template = SptDatabaseLoader.CreateSpawnpointTemplate(
                            "maniac_deadscav_1",
                            [new SptLootItem { Id = new MongoId("aaaaaaaaaaaaaaaaaaaaaa12"), Template = BalanceConstants.StandardDeadScavTemplateId }],
                            isContainer: true,
                            isAlwaysSpawn: true)
                    }
                ]
            };
            typeof(Location).GetProperty(nameof(Location.StaticContainers))!.SetValue(
                env.LocationTable.Bigmap!,
                new LazyLoad<StaticContainerDetails>(() => staticContDetails, false));

            LooseLoot origBigmapLoose = env.LocationTable.Bigmap!.LooseLoot!.Value!;
            var gpuTpl = new MongoId("57347ca924597744596b4e71");
            Spawnpoint[] cleanLoosePoints = (origBigmapLoose.Spawnpoints ?? [])
                .Where(sp => (sp.Template?.Items ?? []).All(it => keyCatalog.ById.ContainsKey(it.Template) || it.Template == gpuTpl))
                .ToArray();
            typeof(Location).GetProperty(nameof(Location.LooseLoot))!.SetValue(
                env.LocationTable.Bigmap!,
                new LazyLoad<LooseLoot>(() => origBigmapLoose with
                {
                    SpawnpointCount = new SpawnpointCount { Mean = 3.0, Std = 0.0 },
                    SpawnpointsForced = [],
                    Spawnpoints = cleanLoosePoints
                }, false));

            var pipeline = new WeightPipeline([
                new LevelProgressionFeature(),
                new HomeMapAffinityFeature(),
                new OwnedKeyDampeningFeature(env.TemplateTable),
                new ActiveQuestBoostFeature()
            ]);
            var econ = new EconomyFeature(cfgProvider, keyCatalog, env.TemplateTable, env.TraderConfig, env.RagfairConfig, TestLoggerProxy.Create<EconomyFeature>());
            var grid = new ContainerGridFeature(cfgProvider, env.TemplateTable, TestLoggerProxy.Create<ContainerGridFeature>());
            var contFeature = new ContainerLootFeature(
                cfgProvider, keyCatalog, snapshotProvider, pipeline, grid, itemFilter, env.LocationConfig,
                ContainerLootSimulator.CreateTestSeasonalEventService(), TestLoggerProxy.Create<ContainerLootFeature>());
            var looseFeature = new LooseLootFeature(cfgProvider, keyCatalog, snapshotProvider, pipeline, TestLoggerProxy.Create<LooseLootFeature>());

            var (receiptLogger, receiptRecorder) = TestLoggerProxy.CreateRecording<RaidLootReceiptFeature>();
            var receiptFeature = new RaidLootReceiptFeature(
                cfgProvider, keyCatalog, env.TemplateTable, env.LocationTable, env.LocationConfig, itemFilter, receiptLogger);

            var earlyPlugin = new KeysInLootEarlyPlugin(cfgProvider, keyCatalog, [econ, grid], TestLoggerProxy.Create<KeysInLootEarlyPlugin>());
            var latePlugin = new KeysInLootLatePlugin(cfgProvider, keyCatalog, env.LocationTable, env.LocationConfig, [grid, econ], [contFeature, looseFeature], TestLoggerProxy.Create<KeysInLootLatePlugin>());
            var diagPlugin = new KeysInLootDiagnosticPlugin(cfgProvider, receiptFeature, TestLoggerProxy.Create<KeysInLootDiagnosticPlugin>());

            await earlyPlugin.OnLoadAsync(CancellationToken.None);
            await latePlugin.OnLoadAsync(CancellationToken.None);
            await diagPlugin.OnLoadAsync(CancellationToken.None);

            await tracker.HandleStaticAsync("/client/match/local/start", """{"location":"bigmap"}""", soloId, "{}", CancellationToken.None);
            LocationLootGenerator generator = CreateInMemoryGenerator(env);
            List<SpawnpointTemplate> raidLoot = generator.GenerateLocationLoot("bigmap");
            Assert.NotEmpty(raidLoot);
            Assert.Null(RaidReceiptContext.Current);

            string receipt = Assert.Single(receiptRecorder.Entries, static e => e.Level == "Info").Message;
            string[] lines = receipt.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
            Assert.InRange(lines.Length, 10, 25);
            Assert.Contains("preset=Maniac", receipt, StringComparison.Ordinal);
            Assert.Contains("Level=OFF", receipt, StringComparison.Ordinal);
            Assert.Contains("Home=1.60x", receipt, StringComparison.Ordinal);
            Assert.Contains("ClampHits=0", receipt, StringComparison.Ordinal);
            Assert.Contains("Quest=3.00x", receipt, StringComparison.Ordinal);
            Assert.Contains("Owned=OFF", receipt, StringComparison.Ordinal);
            Assert.Contains("Unknown key", receipt, StringComparison.Ordinal);
            Assert.Contains("CedarSolo", receipt, StringComparison.Ordinal);
            Assert.DoesNotContain("SECRET_MANIAC_LOGIN", receipt, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("overrides=", receipt, StringComparison.Ordinal);
        }
        finally
        {
            RaidLootReceiptFeature.ResetGlobalPatchForTest();
        }
    }

    [Fact]
    public async Task ReceiptWithPerKeyOverrides_ThreePlusPlayerFikaSquadAnd16Keys_ShouldStayWithin25Lines_PreserveCopyAccounting_SuppressExcludedQuestAndFloor_AndTagUserMultipliers()
    {
        RaidLootReceiptFeature.ResetGlobalPatchForTest();
        try
        {
            var snapshot = SptDatabaseLoader.LoadSyntheticFixture();
            var env = snapshot.CreateFreshEnvironment();

            var unknownKeyId = new MongoId("593962ca86f774068014d9af"); // Unknown key (Customs Dead Scav native floor)
            var dorm206KeyId = new MongoId("5780cfa52459777dfb276eb1"); // Dorm room 206 key (Operation Aquarius - Part 1)
            var dorm314KeyId = new MongoId("5780cf7f2459777de4559322"); // Dorm room 314 marked key (UltraRare)

            var probeCat = new KeyCatalog(
                new ConfigProvider(ConfigLoader.Resolve(new KeysInLootConfig()), AppContext.BaseDirectory),
                env.TemplateTable,
                new ItemFilterService(env.ItemConfig),
                TestLoggerProxy.Create<KeyCatalog>());
            probeCat.Hydrate();

            MongoId aquariusQuestId = probeCat.ById[dorm206KeyId].QuestIds.First();
            var aquariusQuest = (Quest)RuntimeHelpers.GetUninitializedObject(typeof(Quest));
            string aquariusLocaleKey = $"{aquariusQuestId} name";
            aquariusQuest.Id = aquariusQuestId;
            aquariusQuest.Name = aquariusLocaleKey;
            aquariusQuest.Localization = new Dictionary<string, Dictionary<string, string>>
            {
                ["en"] = new Dictionary<string, string> { [aquariusLocaleKey] = "Operation Aquarius - Part 1" }
            };
            typeof(TemplateTable).GetProperty(nameof(TemplateTable.Quests))!.SetValue(
                env.TemplateTable,
                new Dictionary<MongoId, Quest> { [aquariusQuestId] = aquariusQuest });

            KeyDescriptor ownedZeroedKey = probeCat.Keys.First(k =>
                k.MaxUses >= 20 && !k.ExemptFromDampening && k.Kind == KeyKind.Key && k.Id != dorm206KeyId && k.Id != unknownKeyId);
            KeyDescriptor dampenedSubOneKey = probeCat.Keys.First(k =>
                k.Rarity == KeyRarity.SuperRare && k.Kind == KeyKind.Key && k.Id != dorm314KeyId);
            KeyDescriptor explicitNeutralKey = probeCat.Keys.First(k =>
                k.Rarity == KeyRarity.UltraRare && k.Kind == KeyKind.Key && k.Id != dorm314KeyId);

            var cfgProvider = new ConfigProvider(
                ConfigLoader.Resolve(new KeysInLootConfig
                {
                    Enabled = true,
                    DebugLogs = true,
                    Preset = "Balanced",
                    ExcludedKeys = [dorm206KeyId.ToString(), unknownKeyId.ToString()],
                    KeyMultipliers = new Dictionary<string, double?>
                    {
                        [ownedZeroedKey.Id.ToString()] = 0.0, // folds into ExcludedKeys -> 3 excl total!
                        [dorm314KeyId.ToString()] = 12.5,
                        [dampenedSubOneKey.Id.ToString()] = 0.25,
                        [explicitNeutralKey.Id.ToString()] = 1.0 // 3 mult total, 1.0x not tagged on bullet
                    }
                }),
                AppContext.BaseDirectory);

            var itemFilter = new ItemFilterService(env.ItemConfig);
            var keyCatalog = new KeyCatalog(cfgProvider, env.TemplateTable, itemFilter, TestLoggerProxy.Create<KeyCatalog>());
            keyCatalog.Hydrate();

            // Stress-test 5 active FIKA human squadmates (spanning 2 Players lines with (+1 more))
            var p1 = new MongoId("11111111111111111111a001");
            var p2 = new MongoId("22222222222222222222a002");
            var p3 = new MongoId("33333333333333333333a003");
            var p4 = new MongoId("44444444444444444444a004");
            var p5 = new MongoId("55555555555555555555a005");
            DateTimeOffset nowUtc = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());

            var profiles = new Dictionary<MongoId, SptProfile>
            {
                [p1] = CreateFullProfile(
                    p1, "login1", "AlphaHost", "Bear", MemberCategory.Default, level: 22,
                    items: [CreateKeyItem(ownedZeroedKey.Id, used: 0)],
                    quests: [new QuestStatus { QId = aquariusQuestId, StartTime = 0, Status = QuestStatusEnum.Started, StatusTimers = [] }]),
                [p2] = CreateFullProfile(
                    p2, "login2", "BravoWing", "Usec", MemberCategory.Default, level: 24,
                    items: [CreateKeyItem(ownedZeroedKey.Id, used: 0)], quests: []),
                [p3] = CreateFullProfile(
                    p3, "login3", "CharliePoint", "Usec", MemberCategory.Default, level: 20,
                    items: [CreateKeyItem(ownedZeroedKey.Id, used: 0)], quests: []),
                [p4] = CreateFullProfile(
                    p4, "login4", "DeltaRear", "Bear", MemberCategory.Default, level: 26,
                    items: [CreateKeyItem(ownedZeroedKey.Id, used: 0)], quests: []),
                [p5] = CreateFullProfile(
                    p5, "login5", "EchoScout", "Usec", MemberCategory.Default, level: 28,
                    items: [CreateKeyItem(ownedZeroedKey.Id, used: 0)], quests: [])
            };

            SaveServer saveServer = CreateSaveServer(profiles);
            ProfileActivityService activityService = CreateActivityService(new Dictionary<MongoId, DateTimeOffset>
            {
                [p1] = nowUtc.AddSeconds(-2),
                [p2] = nowUtc.AddSeconds(-4),
                [p3] = nowUtc.AddSeconds(-6),
                [p4] = nowUtc.AddSeconds(-8),
                [p5] = nowUtc.AddSeconds(-10)
            });

            var tracker = new SessionRouteTracker(SptDatabaseLoader.CreateSptJsonUtil(), TestLoggerProxy.Create<SessionRouteTracker>());
            tracker.SetClockForTest(() => nowUtc);
            var snapshotProvider = new RaidSnapshotProvider(
                saveServer, activityService, tracker, env.TemplateTable, TestLoggerProxy.Create<RaidSnapshotProvider>());
            snapshotProvider.SetClockForTest(() => nowUtc);

            env.LocationConfig.StaticLootMultiplier ??= new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase) { ["bigmap"] = 1.0 };
            env.LocationConfig.LooseLootMultiplier ??= new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase) { ["bigmap"] = 1.0 };
            env.LocationConfig.ContainerRandomisationSettings ??= new ContainerRandomisationSettings
            {
                Enabled = false,
                Maps = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase),
                ContainerTypesToNotRandomise = []
            };

            var staticContDetails = new StaticContainerDetails
            {
                StaticWeapons = [],
                StaticForced =
                [
                    new StaticForced { ContainerId = "ovr_jacket_1", ItemTpl = dorm314KeyId }
                ],
                StaticContainers =
                [
                    new StaticContainerData
                    {
                        Probability = 1.0f,
                        Template = SptDatabaseLoader.CreateSpawnpointTemplate(
                            "ovr_jacket_1",
                            [new SptLootItem { Id = new MongoId("aaaaaaaaaaaaaaaaaaaaaa21"), Template = BalanceConstants.StandardJacketTemplateId }],
                            isContainer: true,
                            isAlwaysSpawn: true)
                    },
                    new StaticContainerData
                    {
                        Probability = 1.0f,
                        Template = SptDatabaseLoader.CreateSpawnpointTemplate(
                            "ovr_deadscav_1",
                            [new SptLootItem { Id = new MongoId("aaaaaaaaaaaaaaaaaaaaaa22"), Template = BalanceConstants.StandardDeadScavTemplateId }],
                            isContainer: true,
                            isAlwaysSpawn: true)
                    }
                ]
            };
            typeof(Location).GetProperty(nameof(Location.StaticContainers))!.SetValue(
                env.LocationTable.Bigmap!,
                new LazyLoad<StaticContainerDetails>(() => staticContDetails, false));

            // Guarantee 16 distinct spawned key templates (with duplicate copies on dorm314, dampenedSubOneKey, and a low-priority Common overflow key)
            KeyDescriptor[] extraCommonKeys = keyCatalog.Keys
                .Where(k => k.Rarity == KeyRarity.Common && k.Id != dorm206KeyId && k.Id != unknownKeyId && k.Id != ownedZeroedKey.Id)
                .Take(13)
                .ToArray();
            MongoId[] forcedLooseSequence =
            [
                dorm314KeyId,
                dorm314KeyId,          // +2 loose copies (+1 forced Jacket = >=3 copies)
                dampenedSubOneKey.Id,
                dampenedSubOneKey.Id,  // 2 copies of User-0.25x key
                explicitNeutralKey.Id, // 1 copy of explicit 1.0x key (must NOT emit User-1.00x)
                .. extraCommonKeys.Select(static k => k.Id),
                .. extraCommonKeys.Select(static k => k.Id) // 2 copies across all 13 Common templates so overflow has multi-copy templates!
            ];

            var forcedLoosePoints = forcedLooseSequence
                .Select((tpl, idx) => new Spawnpoint
                {
                    LocationId = $"ovr_forced_pt_{idx}",
                    Probability = 1.0,
                    Template = SptDatabaseLoader.CreateSpawnpointTemplate(
                        $"ovr_forced_tpl_{idx}",
                        [new SptLootItem { Id = new MongoId($"bbbbbbbbbbbbbbbbbbbbbc{idx:X2}"), ComposedKey = $"ovr_lk_{idx}", Template = tpl }],
                        isContainer: false,
                        isAlwaysSpawn: true),
                    ItemDistribution = [new LooseLootItemDistribution { ComposedKey = new ComposedKey { Key = $"ovr_lk_{idx}" }, RelativeProbability = 1.0 }]
                })
                .ToList();

            LooseLoot origBigmapLoose = env.LocationTable.Bigmap!.LooseLoot!.Value!;
            typeof(Location).GetProperty(nameof(Location.LooseLoot))!.SetValue(
                env.LocationTable.Bigmap!,
                new LazyLoad<LooseLoot>(() => origBigmapLoose with
                {
                    SpawnpointCount = new SpawnpointCount { Mean = 0.0, Std = 0.0 },
                    SpawnpointsForced = forcedLoosePoints,
                    Spawnpoints = []
                }, false));

            var pipeline = new WeightPipeline([
                new LevelProgressionFeature(),
                new HomeMapAffinityFeature(),
                new OwnedKeyDampeningFeature(env.TemplateTable),
                new ActiveQuestBoostFeature()
            ]);
            var econ = new EconomyFeature(cfgProvider, keyCatalog, env.TemplateTable, env.TraderConfig, env.RagfairConfig, TestLoggerProxy.Create<EconomyFeature>());
            var grid = new ContainerGridFeature(cfgProvider, env.TemplateTable, TestLoggerProxy.Create<ContainerGridFeature>());
            var contFeature = new ContainerLootFeature(
                cfgProvider, keyCatalog, snapshotProvider, pipeline, grid, itemFilter, env.LocationConfig,
                ContainerLootSimulator.CreateTestSeasonalEventService(), TestLoggerProxy.Create<ContainerLootFeature>());
            var looseFeature = new LooseLootFeature(cfgProvider, keyCatalog, snapshotProvider, pipeline, TestLoggerProxy.Create<LooseLootFeature>());

            var (receiptLogger, receiptRecorder) = TestLoggerProxy.CreateRecording<RaidLootReceiptFeature>();
            var receiptFeature = new RaidLootReceiptFeature(
                cfgProvider, keyCatalog, env.TemplateTable, env.LocationTable, env.LocationConfig, itemFilter, receiptLogger);

            var earlyPlugin = new KeysInLootEarlyPlugin(cfgProvider, keyCatalog, [econ, grid], TestLoggerProxy.Create<KeysInLootEarlyPlugin>());
            var latePlugin = new KeysInLootLatePlugin(
                cfgProvider, keyCatalog, env.LocationTable, env.LocationConfig, [grid, econ], [contFeature, looseFeature],
                TestLoggerProxy.Create<KeysInLootLatePlugin>());
            var diagPlugin = new KeysInLootDiagnosticPlugin(cfgProvider, receiptFeature, TestLoggerProxy.Create<KeysInLootDiagnosticPlugin>());

            await earlyPlugin.OnLoadAsync(CancellationToken.None);
            await latePlugin.OnLoadAsync(CancellationToken.None);
            await diagPlugin.OnLoadAsync(CancellationToken.None);

            await tracker.HandleStaticAsync("/fika/raid/create", $$$"""{"serverId":"{{{p1}}}"}""", p1, "{}", CancellationToken.None);
            await tracker.HandleStaticAsync("/client/match/local/start", """{"location":"bigmap","transitionType":0}""", p1, "{}", CancellationToken.None);

            LocationLootGenerator generator = CreateInMemoryGenerator(env);
            List<SpawnpointTemplate> raidLoot = generator.GenerateLocationLoot("bigmap");
            Assert.NotEmpty(raidLoot);

            string receipt = Assert.Single(receiptRecorder.Entries, static e => e.Level == "Info").Message;
            string[] lines = receipt.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

            // 1. Strictly <= 25 lines (exact 25 lines with 5 FIKA players + 16+ spawned key templates!)
            Assert.Equal(25, lines.Length);

            // 2. Inline overrides summary on Config line (zero extra preamble lines)
            Assert.Contains("| overrides=3 excl, 3 mult", lines[1], StringComparison.Ordinal);

            // 3. Excluded quest key (Dorm 206), excluded owned key (0.0), and excluded Unknown key floor suppressed in Rules
            Assert.Contains("Quest=3.00x (0 active)", receipt, StringComparison.Ordinal);
            Assert.DoesNotContain("Operation Aquarius", receipt, StringComparison.Ordinal);
            Assert.DoesNotContain("Dorm room 206", receipt, StringComparison.Ordinal);
            Assert.Contains("Owned=0.65x (0 dampened, 0 exempt)", receipt, StringComparison.Ordinal);
            Assert.Contains("Floor=[none]", receipt, StringComparison.Ordinal);
            Assert.DoesNotContain("Unknown key", receipt, StringComparison.Ordinal);

            // 4. Bullet tags: User-12.50x and User-0.25x present; explicit 1.0x NOT tagged as User-1.00x
            Assert.Contains(", User-12.50x]", receipt, StringComparison.Ordinal);
            Assert.Contains(", User-0.25x]", receipt, StringComparison.Ordinal);
            Assert.DoesNotContain("User-1.00x", receipt, StringComparison.Ordinal);

            // 5. Exact 12-bullet + header-overflow copy accounting parity
            var headerMatch = Regex.Match(
                receipt,
                @"^\s*Spawned Keys \((?<tot>\d+) total: (?<ctr>\d+) container, (?<loose>\d+) loose \| Common:(?<c>\d+), Rare:(?<r>\d+), SuperRare:(?<sr>\d+), UltraRare:(?<a>\d+), Card:(?<card>\d+) \| \+(?<remCopies>\d+) other keys across (?<remTpls>\d+) templates\):",
                RegexOptions.Multiline | RegexOptions.CultureInvariant);
            Assert.True(headerMatch.Success, $"Expected header-folded overflow on 25-line FIKA receipt:\n{receipt}");

            int tot = int.Parse(headerMatch.Groups["tot"].Value, CultureInfo.InvariantCulture);
            int ctr = int.Parse(headerMatch.Groups["ctr"].Value, CultureInfo.InvariantCulture);
            int loose = int.Parse(headerMatch.Groups["loose"].Value, CultureInfo.InvariantCulture);
            int raritySum = int.Parse(headerMatch.Groups["c"].Value, CultureInfo.InvariantCulture)
                            + int.Parse(headerMatch.Groups["r"].Value, CultureInfo.InvariantCulture)
                            + int.Parse(headerMatch.Groups["sr"].Value, CultureInfo.InvariantCulture)
                            + int.Parse(headerMatch.Groups["a"].Value, CultureInfo.InvariantCulture)
                            + int.Parse(headerMatch.Groups["card"].Value, CultureInfo.InvariantCulture);
            int remCopies = int.Parse(headerMatch.Groups["remCopies"].Value, CultureInfo.InvariantCulture);
            int remTpls = int.Parse(headerMatch.Groups["remTpls"].Value, CultureInfo.InvariantCulture);

            MatchCollection bulletMatches = Regex.Matches(
                receipt,
                @"^\s*\*\s+.+\s+x(?<copies>\d+)\s+\[",
                RegexOptions.Multiline | RegexOptions.CultureInvariant);
            Assert.Equal(12, bulletMatches.Count);

            int shownCopiesSum = bulletMatches.Sum(static m => int.Parse(m.Groups["copies"].Value, CultureInfo.InvariantCulture));
            Assert.Equal(tot, ctr + loose);
            Assert.Equal(tot, raritySum);
            Assert.Equal(tot, shownCopiesSum + remCopies);
            Assert.True(remTpls >= 4 && remCopies > remTpls);
        }
        finally
        {
            RaidLootReceiptFeature.ResetGlobalPatchForTest();
        }
    }

    [SptDataFact]
    public async Task LiveSptPerKeyOverridesReceipt_ShouldPreserve1To1PoolAndRaidParity_ZeroGeneratorWarnings_AndBoundedOverrideReceipts()
    {
        RaidLootReceiptFeature.ResetGlobalPatchForTest();
        try
        {
            string sptDataPath = Environment.GetEnvironmentVariable("SPT_DATA_PATH")!;
            Assert.False(string.IsNullOrWhiteSpace(sptDataPath));
            Assert.True(Directory.Exists(sptDataPath));

            var unknownKeyId = new MongoId("593962ca86f774068014d9af");
            var machineryKeyId = new MongoId("5937ee6486f77408994ba448");
            var dorm206KeyId = new MongoId("5938603e86f77435642354f4");
            var dorm110KeyId = new MongoId("59136e1e86f774432f15d133");
            var dorm314KeyId = new MongoId("5780cf7f2459777de4559322");
            var backupHideoutKeyId = new MongoId("6398fd8ad3de3849057f5128");
            var labsAccessCardId = new MongoId("5c94bbff86f7747ee735c08f");
            var redKeycardId = new MongoId("5c1d0efb86f7744baf2e7b7b");
            var blueKeycardId = new MongoId("5c1d0c5f86f7744bb2683cf0");
            var corpseRoomKeyId = new MongoId("679bab714e9ca6b3d80586b4");
            var relaxationKeyId = new MongoId("6582dbf0b8d7830efc45016f");
            var skybridgeKeyId = new MongoId("63a39e1d234195315d4020bd");
            var labsResidentialCardId = new MongoId("6711039f9e648049e50b3307");
            var puzzleSecretExtractId = new MongoId("67e183377c6c2011970f3149");

            // Operation Aquarius - Part 1 (Dorm 206) is active, while Dorm 206 is excluded -> must be suppressed in receipt Rules!
            var aquariusQuestId = new MongoId("59689fbd86f7740d137ebfc4");

            void ConfigureOverrides(KeysInLootConfig cfg, bool debugLogs)
            {
                cfg.DebugLogs = debugLogs;
                cfg.ExcludedKeys =
                [
                    dorm206KeyId.ToString(),
                    relaxationKeyId.ToString(),
                    blueKeycardId.ToString(),
                    puzzleSecretExtractId.ToString(),
                ];
                cfg.KeyMultipliers = new Dictionary<string, double?>
                {
                    [skybridgeKeyId.ToString()] = 0.0,
                    [labsResidentialCardId.ToString()] = 0.0,
                    [dorm110KeyId.ToString()] = 0.10,
                    [unknownKeyId.ToString()] = 0.25,
                    [backupHideoutKeyId.ToString()] = 0.50,
                    [labsAccessCardId.ToString()] = 1.0,
                    [dorm314KeyId.ToString()] = 10.0,
                    [machineryKeyId.ToString()] = 1000.0,
                    [redKeycardId.ToString()] = 1000.0,
                    [corpseRoomKeyId.ToString()] = 1000.0,
                };
            }

            RaidSnapshot MakeSnap(string mapId) => new(
                mapId,
                PartyLevel: 24,
                [new PlayerRaidState(24, FrozenSet.Create(aquariusQuestId), FrozenSet<MongoId>.Empty)]);

            var harnessOff = await RealSptRaidEngineHarness.CreateAsync(
                sptDataPath,
                presetName: "Balanced",
                configure: cfg => ConfigureOverrides(cfg, debugLogs: false),
                snapshotFactory: MakeSnap);

            var harnessOn = await RealSptRaidEngineHarness.CreateAsync(
                sptDataPath,
                presetName: "Balanced",
                configure: cfg => ConfigureOverrides(cfg, debugLogs: true),
                snapshotFactory: MakeSnap);

            string[] fiveMaps = ["bigmap", "tarkovstreets", "shoreline", "laboratory", "labyrinth"];
            MongoId[] tracked =
            [
                BalanceConstants.StandardJacketTemplateId,
                BalanceConstants.LabyrinthJacketTemplateId,
                BalanceConstants.FilingCabinetDrawerTemplateId,
                BalanceConstants.StandardDuffleBagTemplateId,
                BalanceConstants.StandardSafeTemplateId,
                BalanceConstants.StandardDeadScavTemplateId,
                BalanceConstants.LabyrinthDeadScavTemplateId,
                BalanceConstants.ExcludedCashOnlyTellerSafeBankId,
            ];

            // 1. Exact 1:1 StaticLoot & LooseLoot pool parity (DebugLogs=false vs DebugLogs=true) across all 5 maps
            foreach (string map in fiveMaps)
            {
                Location locOff = harnessOff.LocationTable.GetLocation(map)!;
                Location locOn = harnessOn.LocationTable.GetLocation(map)!;

                var staticOff = locOff.StaticLoot!.Value!;
                var staticOn = locOn.StaticLoot!.Value!;
                Assert.Equal(staticOff.Count, staticOn.Count);
                foreach (var (cid, detailsOff) in staticOff)
                {
                    StaticLootDetails detailsOn = staticOn[cid];
                    Assert.Equal(
                        (detailsOff.ItemCountDistribution ?? []).Select(static c => (c.Count, c.RelativeProbability)),
                        (detailsOn.ItemCountDistribution ?? []).Select(static c => (c.Count, c.RelativeProbability)));
                    Assert.Equal(
                        (detailsOff.ItemDistribution ?? []).Select(static d => (d.Tpl, d.RelativeProbability)),
                        (detailsOn.ItemDistribution ?? []).Select(static d => (d.Tpl, d.RelativeProbability)));
                }

                var looseOff = locOff.LooseLoot!.Value!.Spawnpoints!.ToArray();
                var looseOn = locOn.LooseLoot!.Value!.Spawnpoints!.ToArray();
                Assert.Equal(looseOff.Length, looseOn.Length);
                for (int i = 0; i < looseOff.Length; i++)
                {
                    Assert.Equal(looseOff[i].LocationId, looseOn[i].LocationId);
                    Assert.Equal(looseOff[i].Probability, looseOn[i].Probability);
                    Assert.Equal(
                        (looseOff[i].ItemDistribution ?? []).Select(static d => (d.ComposedKey?.Key, d.RelativeProbability)),
                        (looseOn[i].ItemDistribution ?? []).Select(static d => (d.ComposedKey?.Key, d.RelativeProbability)));
                }
            }

            // 2. Receipt purity audit (0 RandomUtil calls & 0 loot mutations) + live SimulateWholeRaids 1:1 accounting parity
            var headerRegex = new Regex(
                @"^\s*Spawned Keys \((?<tot>\d+) total: (?<ctr>\d+) container, (?<loose>\d+) loose \| Common:(?<c>\d+), Rare:(?<r>\d+), SuperRare:(?<sr>\d+), UltraRare:(?<a>\d+), Card:(?<card>\d+)(?: \| \+(?<hdrRem>\d+) other keys across (?<hdrTpls>\d+) templates)?\):",
                RegexOptions.Multiline | RegexOptions.CultureInvariant);
            var bulletRegex = new Regex(
                @"^\s*\*\s+(?!\(\+)(?<name>.+?)\s+x(?<copies>\d+)\s+\[",
                RegexOptions.Multiline | RegexOptions.CultureInvariant);
            var lineOverflowRegex = new Regex(
                @"^\s*\*\s+\(\+(?<lineRem>\d+) other keys across (?<lineTpls>\d+) templates\)",
                RegexOptions.Multiline | RegexOptions.CultureInvariant);

            using var purityAudit = new ReceiptPurityAuditScope();
            bool sawUser1000Tag = false;
            bool sawUserZeroTag = false;

            foreach (string map in fiveMaps)
            {
                // Single-raid purity audit on harnessOff + harnessOn
                List<SpawnpointTemplate> lootOff = harnessOff.Generator.GenerateLocationLoot(map);
                Assert.NotEmpty(lootOff);
                Assert.Empty(harnessOff.ReceiptLogEntries);

                harnessOn.ClearReceiptLogs();
                ReceiptPurityAuditScope.Reset();
                List<SpawnpointTemplate> lootOn = harnessOn.Generator.GenerateLocationLoot(map);
                Assert.NotEmpty(lootOn);
                Assert.Equal(0, ReceiptPurityAuditScope.RandomCallsDuringReceipt);
                var preSnap = ReceiptPurityAuditScope.PreReceiptLootSnapshot;
                Assert.NotNull(preSnap);
                var postSnap = ReceiptPurityAuditScope.SnapshotLoot(lootOn);
                Assert.Equal(preSnap!.Count, postSnap.Count);
                for (int i = 0; i < preSnap.Count; i++)
                {
                    Assert.Equal(preSnap[i].Id, postSnap[i].Id);
                    Assert.Equal(preSnap[i].IsContainer, postSnap[i].IsContainer);
                    Assert.Equal(preSnap[i].Items, postSnap[i].Items);
                }

                // Multi-raid SimulateWholeRaids 1:1 receipt accounting parity (4 raids/map = 20 live whole raids)
                harnessOn.ClearReceiptLogs();
                const int raidCount = 4;
                WholeRaidSummaryStats stats = harnessOn.SimulateWholeRaids(map, raidCount, tracked);
                Assert.Equal(0, stats.CappedWorldKeyContainerDrops);
                Assert.Equal(0, stats.Guardrails.SafeCommonRandomKeys);
                Assert.Equal(0, stats.Guardrails.ExcludedSafeBankKeys);
                Assert.Empty(harnessOn.ContainerLogEntries);
                Assert.Empty(harnessOn.LooseLogEntries);

                string[] receipts = harnessOn.ReceiptLogEntries
                    .Where(static e => e.Level == "Info")
                    .Select(static e => e.Message)
                    .ToArray();
                Assert.Equal(raidCount, receipts.Length);

                int sumTot = 0;
                int sumCtr = 0;
                int sumLoose = 0;
                int sumC = 0;
                int sumR = 0;
                int sumSr = 0;
                int sumA = 0;
                int sumCard = 0;

                foreach (string receipt in receipts)
                {
                    string[] lines = receipt.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
                    Assert.InRange(lines.Length, 10, 25);
                    Assert.Contains("| overrides=6 excl, 8 mult", lines[1], StringComparison.Ordinal);
                    Assert.Contains("Quest=3.00x (0 active)", receipt, StringComparison.Ordinal);
                    Assert.DoesNotContain("Dorm room 206", receipt, StringComparison.Ordinal);
                    Assert.DoesNotContain("User-1.00x", receipt, StringComparison.Ordinal);

                    if (map == "bigmap")
                    {
                        Assert.Contains("Floor=[DeadScav: Unknown key 0.60% ACTIVE]", receipt, StringComparison.Ordinal);
                    }

                    if (receipt.Contains(", User-1000.00x]", StringComparison.Ordinal))
                    {
                        sawUser1000Tag = true;
                    }

                    if (receipt.Contains(", User-0.00x]", StringComparison.Ordinal))
                    {
                        sawUserZeroTag = true;
                    }

                    Match hm = headerRegex.Match(receipt);
                    Assert.True(hm.Success, $"Missing Spawned Keys header on '{map}':\n{receipt}");

                    int tot = int.Parse(hm.Groups["tot"].Value, CultureInfo.InvariantCulture);
                    int ctr = int.Parse(hm.Groups["ctr"].Value, CultureInfo.InvariantCulture);
                    int loose = int.Parse(hm.Groups["loose"].Value, CultureInfo.InvariantCulture);
                    int c = int.Parse(hm.Groups["c"].Value, CultureInfo.InvariantCulture);
                    int r = int.Parse(hm.Groups["r"].Value, CultureInfo.InvariantCulture);
                    int sr = int.Parse(hm.Groups["sr"].Value, CultureInfo.InvariantCulture);
                    int a = int.Parse(hm.Groups["a"].Value, CultureInfo.InvariantCulture);
                    int card = int.Parse(hm.Groups["card"].Value, CultureInfo.InvariantCulture);

                    int remCopies = 0;
                    if (hm.Groups["hdrRem"].Success)
                    {
                        remCopies = int.Parse(hm.Groups["hdrRem"].Value, CultureInfo.InvariantCulture);
                    }
                    else
                    {
                        Match lm = lineOverflowRegex.Match(receipt);
                        if (lm.Success)
                        {
                            remCopies = int.Parse(lm.Groups["lineRem"].Value, CultureInfo.InvariantCulture);
                        }
                    }

                    MatchCollection bullets = bulletRegex.Matches(receipt);
                    int shownCopies = bullets.Sum(static m => int.Parse(m.Groups["copies"].Value, CultureInfo.InvariantCulture));

                    Assert.Equal(tot, ctr + loose);
                    Assert.Equal(tot, c + r + sr + a + card);
                    Assert.Equal(tot, shownCopies + remCopies);

                    sumTot += tot;
                    sumCtr += ctr;
                    sumLoose += loose;
                    sumC += c;
                    sumR += r;
                    sumSr += sr;
                    sumA += a;
                    sumCard += card;
                }

                // Exact 1:1 parity between live RaidLootReceiptFeature receipts and RealSptRaidEngineHarness.SimulateWholeRaids!
                Assert.Equal(stats.TotalKeys, sumTot);
                Assert.Equal(stats.ContainerCopies, sumCtr);
                Assert.Equal(stats.LooseCopies, sumLoose);
                Assert.Equal(stats.TotalRarity, new RealRaidRarityBreakdown(sumC, sumR, sumSr, sumA, sumCard));

                _output.WriteLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"[ReceiptParity] {map,-13} ({raidCount}r) | exact 1:1 tot={sumTot} (ctr={sumCtr}, loose={sumLoose}) | C={sumC} R={sumR} SR={sumSr} UR={sumA} Card={sumCard}"));
            }

            Assert.True(sawUser1000Tag, "Expected at least one spawned key tagged with User-1000.00x across the 5 maps.");
            Assert.True(sawUserZeroTag, "Expected at least one guaranteed/forced excluded key (e.g. Skybridge/Relaxation/Labs residential) tagged with User-0.00x.");

            // Zero non-vanilla-seasonal LocationLootGenerator warnings or errors across both harnesses
            Assert.DoesNotContain(harnessOff.GeneratorLogEntries, e => e.Level is "Warning" or "Error" && !harnessOff.IsVanillaSeasonalEmptyPoolWarning(e));
            Assert.DoesNotContain(harnessOn.GeneratorLogEntries, e => e.Level is "Warning" or "Error" && !harnessOn.IsVanillaSeasonalEmptyPoolWarning(e));
            Assert.DoesNotContain(harnessOff.GeneratorLogEntries, static e => e.Message.Contains("composed key", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain(harnessOn.GeneratorLogEntries, static e => e.Message.Contains("composed key", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            RaidLootReceiptFeature.ResetGlobalPatchForTest();
        }
    }

    [Fact]
    public async Task ReceiptClampAndWishlistTags_ShouldClampShownCountUnderHighPreamble_PreventUnder12Oob_AndEmitTargetAwareWishTags()
    {
        RaidLootReceiptFeature.ResetGlobalPatchForTest();
        try
        {
            var snapshot = SptDatabaseLoader.LoadSyntheticFixture();
            var env = snapshot.CreateFreshEnvironment();

            var cfgProvider = new ConfigProvider(
                ConfigLoader.Resolve(new KeysInLootConfig
                {
                    Enabled = true,
                    DebugLogs = true,
                    Preset = "Balanced",
                    EnableWishlistKeyBoost = true,
                    WishlistKeyBoostMultiplier = 2.5
                }),
                AppContext.BaseDirectory);
            var itemFilter = new ItemFilterService(env.ItemConfig);
            var keyCatalog = new KeyCatalog(cfgProvider, env.TemplateTable, itemFilter, TestLoggerProxy.Create<KeyCatalog>());
            keyCatalog.Hydrate();
            var (receiptLogger, receiptRecorder) = TestLoggerProxy.CreateRecording<RaidLootReceiptFeature>();
            var receiptFeature = new RaidLootReceiptFeature(
                cfgProvider, keyCatalog, env.TemplateTable, env.LocationTable, env.LocationConfig, itemFilter, receiptLogger);

            // 1. Direct stress-test of AppendSpawnedKeyLines when preamble already occupies 15 lines:
            //    - With 16 spawned templates: shownCount clamps to 25 - 15 - 1 = 9, folding 7 remaining templates into header
            //      with exact total == shown + remaining copy accounting and total lines == 25.
            //    - With 5 spawned templates (< 12): shownCount clamps to 5 without throwing ArgumentOutOfRangeException.
            var tallies16 = new Dictionary<MongoId, RaidLootReceiptFeature.SpawnedKeyTally>();
            foreach (KeyDescriptor kd in keyCatalog.Keys.Take(16))
            {
                var tally = new RaidLootReceiptFeature.SpawnedKeyTally(kd.Id, kd.Name, kd);
                tally.Add("Jacket", isLoose: false);
                tally.Add("Jacket", isLoose: false); // 2 copies each = 32 total copies
                tallies16[kd.Id] = tally;
            }

            var preamble15 = Enumerable.Range(1, 15).Select(static i => $"  Line {i}").ToList();
            receiptFeature.AppendSpawnedKeyLines(
                preamble15,
                tallies16,
                "bigmap",
                cfgProvider.Settings,
                RaidSnapshot.Empty("bigmap"),
                activeQuestKeyIds: [],
                activeFloorKeyIds: []);
            Assert.Equal(25, preamble15.Count); // 15 preamble + 1 header + 9 bullets == 25!
            Assert.Contains("+14 other keys across 7 templates", preamble15[15], StringComparison.Ordinal); // 9 * 2 = 18 shown + 14 remaining = 32!

            var tallies5 = tallies16.Take(5).ToDictionary(static kv => kv.Key, static kv => kv.Value);
            var preamble15Short = Enumerable.Range(1, 15).Select(static i => $"  Line {i}").ToList();
            receiptFeature.AppendSpawnedKeyLines(
                preamble15Short,
                tallies5,
                "bigmap",
                cfgProvider.Settings,
                RaidSnapshot.Empty("bigmap"),
                activeQuestKeyIds: [],
                activeFloorKeyIds: []);
            Assert.Equal(21, preamble15Short.Count); // 15 + 1 header + 5 bullets == 21, zero OOB!

            // 2. End-to-end target-aware WISH tags in live receipt:
            //    - Red Keycard spawned in Safe on Balanced -> tagged ", WISH-2.5x"
            //    - Red Keycard forced in Jacket on Balanced -> NOT tagged WISH (0.0 outside Safes on Balanced)
            //    - Relaxation room key (cap=1) spawned on Loose -> tagged ", WISH-2.5x"
            var redCardId = new MongoId("5c1d0efb86f7744baf2e7b7b");
            var violetCardId = new MongoId("5c1e495a86f7743109743dfb");
            var relaxationId = new MongoId("6582dbf0b8d7830efc45016f");
            var soloId = new MongoId("11111111111111111111cafe");
            DateTimeOffset nowUtc = DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds());

            SptProfile soloProf = CreateFullProfile(
                soloId, "wish_login", "WishHunter", "Usec", MemberCategory.Default, level: 22, items: [], quests: []);
            soloProf.CharacterData!.PmcData!.WishList = new Dictionary<MongoId, int>
            {
                [redCardId] = 0,
                [violetCardId] = 0,
                [relaxationId] = 0
            };

            SaveServer saveServer = CreateSaveServer(new Dictionary<MongoId, SptProfile> { [soloId] = soloProf });
            ProfileActivityService activeSvc = CreateActivityService(new Dictionary<MongoId, DateTimeOffset> { [soloId] = nowUtc });
            var tracker = new SessionRouteTracker(SptDatabaseLoader.CreateSptJsonUtil(), TestLoggerProxy.Create<SessionRouteTracker>());
            tracker.SetClockForTest(() => nowUtc);
            var snapProvider = new RaidSnapshotProvider(
                saveServer, activeSvc, tracker, env.TemplateTable, keyCatalog, TestLoggerProxy.Create<RaidSnapshotProvider>());
            snapProvider.SetClockForTest(() => nowUtc);

            env.LocationConfig.StaticLootMultiplier ??= new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase) { ["tarkovstreets"] = 1.0 };
            env.LocationConfig.LooseLootMultiplier ??= new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase) { ["tarkovstreets"] = 1.0 };
            env.LocationConfig.ContainerRandomisationSettings ??= new ContainerRandomisationSettings
            {
                Enabled = false,
                Maps = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase),
                ContainerTypesToNotRandomise = []
            };

            var staticCont = new StaticContainerDetails
            {
                StaticWeapons = [],
                StaticForced =
                [
                    new StaticForced { ContainerId = "safe_red_1", ItemTpl = redCardId },
                    new StaticForced { ContainerId = "jacket_violet_1", ItemTpl = violetCardId }
                ],
                StaticContainers =
                [
                    new StaticContainerData
                    {
                        Probability = 1.0f,
                        Template = SptDatabaseLoader.CreateSpawnpointTemplate(
                            "safe_red_1",
                            [new SptLootItem { Id = new MongoId("aaaaaaaaaaaaaaaaaaaaaa31"), Template = BalanceConstants.StandardSafeTemplateId }],
                            isContainer: true,
                            isAlwaysSpawn: true)
                    },
                    new StaticContainerData
                    {
                        Probability = 1.0f,
                        Template = SptDatabaseLoader.CreateSpawnpointTemplate(
                            "jacket_violet_1",
                            [new SptLootItem { Id = new MongoId("aaaaaaaaaaaaaaaaaaaaaa32"), Template = BalanceConstants.StandardJacketTemplateId }],
                            isContainer: true,
                            isAlwaysSpawn: true)
                    }
                ]
            };
            typeof(Location).GetProperty(nameof(Location.StaticContainers))!.SetValue(
                env.LocationTable.TarkovStreets!,
                new LazyLoad<StaticContainerDetails>(() => staticCont, false));

            LooseLoot origStreetsLoose = env.LocationTable.TarkovStreets!.LooseLoot!.Value!;
            typeof(Location).GetProperty(nameof(Location.LooseLoot))!.SetValue(
                env.LocationTable.TarkovStreets!,
                new LazyLoad<LooseLoot>(() => origStreetsLoose with
                {
                    SpawnpointCount = new SpawnpointCount { Mean = 0.0, Std = 0.0 },
                    Spawnpoints = [],
                    SpawnpointsForced =
                    [
                        new Spawnpoint
                        {
                            LocationId = "relax_pt_1",
                            Probability = 1.0,
                            Template = SptDatabaseLoader.CreateSpawnpointTemplate(
                                "relax_tpl_1",
                                [new SptLootItem { Id = new MongoId("bbbbbbbbbbbbbbbbbbbbbd01"), ComposedKey = "rk_1", Template = relaxationId }],
                                isContainer: false,
                                isAlwaysSpawn: true),
                            ItemDistribution = [new LooseLootItemDistribution { ComposedKey = new ComposedKey { Key = "rk_1" }, RelativeProbability = 1.0 }]
                        }
                    ]
                }, false));

            var pipeline = new WeightPipeline([
                new LevelProgressionFeature(),
                new HomeMapAffinityFeature(),
                new OwnedKeyDampeningFeature(env.TemplateTable),
                new ActiveQuestBoostFeature(),
                new WishlistKeyBoostFeature(keyCatalog)
            ]);
            var grid = new ContainerGridFeature(cfgProvider, env.TemplateTable, TestLoggerProxy.Create<ContainerGridFeature>());
            var contFeature = new ContainerLootFeature(
                cfgProvider, keyCatalog, snapProvider, pipeline, grid, itemFilter, env.LocationConfig,
                ContainerLootSimulator.CreateTestSeasonalEventService(), TestLoggerProxy.Create<ContainerLootFeature>());
            var looseFeature = new LooseLootFeature(cfgProvider, keyCatalog, snapProvider, pipeline, TestLoggerProxy.Create<LooseLootFeature>());
            var liveReceiptFeature = new RaidLootReceiptFeature(
                cfgProvider, keyCatalog, env.TemplateTable, env.LocationTable, env.LocationConfig, itemFilter, receiptLogger);

            contFeature.Register("tarkovstreets", env.LocationTable.TarkovStreets!, "tarkovstreets");
            looseFeature.Register("tarkovstreets", env.LocationTable.TarkovStreets!, "tarkovstreets");
            liveReceiptFeature.Initialize();

            await tracker.HandleStaticAsync("/client/match/local/start", """{"location":"tarkovstreets"}""", soloId, "{}", CancellationToken.None);
            LocationLootGenerator gen = CreateInMemoryGenerator(env);
            _ = gen.GenerateLocationLoot("tarkovstreets");

            string receipt = Assert.Single(receiptRecorder.Entries, static e => e.Level == "Info").Message;
            string[] lines = receipt.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
            Assert.InRange(lines.Length, 10, 25);
            Assert.Contains("WISH=2.50x (3 active", receipt, StringComparison.Ordinal);

            string redLine = Assert.Single(lines, static l => l.TrimStart().StartsWith("* ", StringComparison.Ordinal) && l.Contains("TerraGroup Labs keycard (Red)", StringComparison.Ordinal));
            Assert.Contains("Safe", redLine, StringComparison.Ordinal);
            Assert.Contains(", WISH-2.5x", redLine, StringComparison.Ordinal);

            string violetLine = Assert.Single(lines, static l => l.TrimStart().StartsWith("* ", StringComparison.Ordinal) && l.Contains("TerraGroup Labs keycard (Violet)", StringComparison.Ordinal));
            Assert.Contains("Jacket", violetLine, StringComparison.Ordinal);
            Assert.DoesNotContain("WISH", violetLine, StringComparison.Ordinal); // 0.0 in Balanced Jacket!

            string relaxLine = Assert.Single(lines, static l => l.TrimStart().StartsWith("* ", StringComparison.Ordinal) && l.Contains("Relaxation room key", StringComparison.Ordinal));
            Assert.Contains("Loose-Forced", relaxLine, StringComparison.Ordinal);
            Assert.Contains(", WISH-2.5x", relaxLine, StringComparison.Ordinal);

            // 3. Verify 16-key loose wishlist tapers inline receipt tag to WISH-1.75x and marks Rules as tapered
            receiptRecorder.Entries.Clear();
            foreach (KeyDescriptor extra in keyCatalog.Keys.Where(k => k.Id != redCardId && k.Id != violetCardId && k.Id != relaxationId).Take(13))
            {
                soloProf.CharacterData.PmcData.WishList[extra.Id] = 0;
            }
            Assert.Equal(16, soloProf.CharacterData.PmcData.WishList.Count);

            await tracker.HandleStaticAsync("/client/match/local/start", """{"location":"tarkovstreets"}""", soloId, "{}", CancellationToken.None);
            _ = gen.GenerateLocationLoot("tarkovstreets");
            string taperedReceipt = Assert.Single(receiptRecorder.Entries, static e => e.Level == "Info").Message;
            Assert.Contains("WISH=2.50x (16 active, tapered:", taperedReceipt, StringComparison.Ordinal);
            string taperedRelaxLine = Assert.Single(
                taperedReceipt.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'),
                static l => l.TrimStart().StartsWith("* ", StringComparison.Ordinal) && l.Contains("Relaxation room key", StringComparison.Ordinal));
            Assert.Contains(", WISH-1.75x", taperedRelaxLine, StringComparison.Ordinal);
        }
        finally
        {
            RaidLootReceiptFeature.ResetGlobalPatchForTest();
        }
    }

    [SptDataFact]
    public async Task LiveSptWishlistReceiptAndHarness_ShouldBoostFocusedWishlist_TaperBulkWishlist_AndPreserve1To1ReceiptParity()
    {
        RaidLootReceiptFeature.ResetGlobalPatchForTest();
        try
        {
            string sptDataPath = Environment.GetEnvironmentVariable("SPT_DATA_PATH")!;
            var dorm314Id = new MongoId("5780cf7f2459777de4559322");
            var relaxationId = new MongoId("6582dbf0b8d7830efc45016f");

            var baseHarness = await RealSptRaidEngineHarness.CreateAsync(
                sptDataPath,
                presetName: "Balanced",
                configure: static cfg => cfg.EnableWishlistKeyBoost = false,
                snapshotFactory: mapId => new RaidSnapshot(
                    mapId,
                    24,
                    [new PlayerRaidState(24, FrozenSet<MongoId>.Empty, FrozenSet<MongoId>.Empty, FrozenSet.Create(dorm314Id, relaxationId))]));

            var focusedHarness = await RealSptRaidEngineHarness.CreateAsync(
                sptDataPath,
                presetName: "Balanced",
                configure: static cfg =>
                {
                    cfg.EnableWishlistKeyBoost = true;
                    cfg.WishlistKeyBoostMultiplier = 2.5;
                    cfg.DebugLogs = true;
                },
                snapshotFactory: mapId => new RaidSnapshot(
                    mapId,
                    24,
                    [new PlayerRaidState(24, FrozenSet<MongoId>.Empty, FrozenSet<MongoId>.Empty, FrozenSet.Create(dorm314Id, relaxationId))]));

            FrozenSet<MongoId> allCatalogIds = baseHarness.KeyCatalog.Keys.Select(static k => k.Id).ToFrozenSet();
            var bulkHarness = await RealSptRaidEngineHarness.CreateAsync(
                sptDataPath,
                presetName: "Balanced",
                configure: static cfg =>
                {
                    cfg.EnableWishlistKeyBoost = true;
                    cfg.WishlistKeyBoostMultiplier = 2.5;
                },
                snapshotFactory: mapId => new RaidSnapshot(
                    mapId,
                    24,
                    [new PlayerRaidState(24, FrozenSet<MongoId>.Empty, FrozenSet<MongoId>.Empty, allCatalogIds)]));

            double baseWeight = baseHarness.LocationTable.GetLocation("bigmap")!.StaticLoot!.Value![BalanceConstants.StandardJacketTemplateId]
                .ItemDistribution!.Single(d => d.Tpl == dorm314Id).RelativeProbability!.Value;
            double focusedWeight = focusedHarness.LocationTable.GetLocation("bigmap")!.StaticLoot!.Value![BalanceConstants.StandardJacketTemplateId]
                .ItemDistribution!.Single(d => d.Tpl == dorm314Id).RelativeProbability!.Value;
            double bulkWeight = bulkHarness.LocationTable.GetLocation("bigmap")!.StaticLoot!.Value![BalanceConstants.StandardJacketTemplateId]
                .ItemDistribution!.Single(d => d.Tpl == dorm314Id).RelativeProbability!.Value;

            Assert.Equal(2.5, focusedWeight / baseWeight, precision: 5);
            Assert.InRange(bulkWeight / baseWeight, 1.04, 1.07);

            WholeRaidSummaryStats streetsStats = focusedHarness.SimulateWholeRaids(
                "tarkovstreets",
                raidCount: 2,
                trackedContainerIds: [BalanceConstants.StandardJacketTemplateId, BalanceConstants.StandardSafeTemplateId]);
            Assert.Equal(0, streetsStats.CappedWorldKeyContainerDrops);
            Assert.Equal(2, focusedHarness.ReceiptLogEntries.Count(static e => e.Level == "Info"));
            foreach (var (_, msg) in focusedHarness.ReceiptLogEntries.Where(static e => e.Level == "Info"))
            {
                string[] receiptLines = msg.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
                Assert.InRange(receiptLines.Length, 10, 25);
                Assert.Contains("WISH=2.50x (2 active:", msg, StringComparison.Ordinal);
                Assert.Contains(", WISH-2.5x", msg, StringComparison.Ordinal); // Guaranteed Relaxation key on Streets!
            }
        }
        finally
        {
            RaidLootReceiptFeature.ResetGlobalPatchForTest();
        }
    }

    [Fact]
    public async Task Spt50_StoryQuestReceiptLabels_And_LaboratoryDarkHomeMapReceipt_ShouldResolveParentChapters_RejectRawQuestNameKeys_AndMatchVariantHomeMaps()
    {
        RaidLootReceiptFeature.ResetGlobalPatchForTest();
        try
        {
            var snapshot = SptDatabaseLoader.LoadSyntheticFixture();
            var env = snapshot.CreateFreshEnvironment();

            var cfgProvider = new ConfigProvider(
                ConfigLoader.Resolve(new KeysInLootConfig
                {
                    Enabled = true,
                    DebugLogs = true,
                    Preset = "Balanced"
                }),
                AppContext.BaseDirectory);

            var itemFilter = new ItemFilterService(env.ItemConfig);
            var keyCatalog = new KeyCatalog(cfgProvider, env.TemplateTable, itemFilter, env.QuestConfig, TestLoggerProxy.Create<KeyCatalog>());
            keyCatalog.Hydrate();

            // 1. Nameless EFT 1.0 story chapter task -> resolves parent chapter title via TemplateTable.MainQuestNotes;
            //    unlocalized orphan task -> falls back to ..{qid[^6..]} (never raw "<qid> name").
            var storyChapterId = new MongoId("69052e18e680c2d3e3034d3a");
            var storyTaskId = new MongoId("68f0f55b6310272fc402e2dc");
            var orphanTaskId = new MongoId("699999999999999999abcdef");

            var chapterTaskCond = (QuestCondition)RuntimeHelpers.GetUninitializedObject(typeof(QuestCondition));
            chapterTaskCond.Id = new MongoId();
            chapterTaskCond.ConditionType = "Quest";
            chapterTaskCond.Target = new SPTarkov.Server.Core.Utils.Json.ListOrT<string>(null, storyTaskId.ToString());

            var chapterQuest = (Quest)RuntimeHelpers.GetUninitializedObject(typeof(Quest));
            chapterQuest.Id = storyChapterId;
            chapterQuest.Name = $"{storyChapterId} name";
            chapterQuest.Localization = new Dictionary<string, Dictionary<string, string>>
            {
                ["en"] = new Dictionary<string, string> { [$"{storyChapterId} name"] = "Accidental Witness" }
            };
            chapterQuest.Conditions = new QuestConditionTypes
            {
                AvailableForStart = [],
                AvailableForFinish = [chapterTaskCond],
                Fail = []
            };

            var namelessStoryTask = (Quest)RuntimeHelpers.GetUninitializedObject(typeof(Quest));
            namelessStoryTask.Id = storyTaskId;
            namelessStoryTask.Name = $"{storyTaskId} name";
            namelessStoryTask.Localization = new Dictionary<string, Dictionary<string, string>>
            {
                ["en"] = new Dictionary<string, string> { [$"{storyTaskId} name"] = string.Empty }
            };
            namelessStoryTask.Conditions = new QuestConditionTypes { AvailableForStart = [], AvailableForFinish = [], Fail = [] };

            var orphanTask = (Quest)RuntimeHelpers.GetUninitializedObject(typeof(Quest));
            orphanTask.Id = orphanTaskId;
            orphanTask.Name = $"{orphanTaskId} name";
            orphanTask.Localization = new Dictionary<string, Dictionary<string, string>>
            {
                ["en"] = new Dictionary<string, string> { [$"{orphanTaskId} name"] = string.Empty }
            };
            orphanTask.Conditions = new QuestConditionTypes { AvailableForStart = [], AvailableForFinish = [], Fail = [] };

            typeof(TemplateTable).GetProperty(nameof(TemplateTable.Quests))!.SetValue(
                env.TemplateTable,
                new Dictionary<MongoId, Quest>
                {
                    [storyChapterId] = chapterQuest,
                    [storyTaskId] = namelessStoryTask,
                    [orphanTaskId] = orphanTask
                });
            typeof(TemplateTable).GetProperty(nameof(TemplateTable.MainQuestNotes))!.SetValue(
                env.TemplateTable,
                new List<SPTarkov.Server.Core.Models.Eft.Quests.MainQuestNotes>
                {
                    new() { Id = "68cc0f9ddabf984a73078e49", ChapterId = storyChapterId.ToString() }
                });

            var (receiptLogger, receiptRecorder) = TestLoggerProxy.CreateRecording<RaidLootReceiptFeature>();
            var receiptFeature = new RaidLootReceiptFeature(
                cfgProvider, keyCatalog, env.TemplateTable, env.LocationTable, env.LocationConfig, itemFilter, receiptLogger);

            var storyKeyDesc = new KeyDescriptor(
                new MongoId("68e95f4fa4a577e907015787"),
                "Reshala's bunkhouse key",
                KeyKind.Key,
                KeyRarity.SuperRare,
                20,
                IsCurated: true,
                IsMapEntryKey: false,
                ExemptFromDampening: false,
                FrozenSet.Create("bigmap"),
                FrozenSet.Create(storyTaskId));
            var orphanKeyDesc = storyKeyDesc with
            {
                Id = new MongoId("68e95f4fa4a577e907015788"),
                QuestIds = FrozenSet.Create(orphanTaskId)
            };

            var storySnap = new RaidSnapshot(
                "bigmap",
                22,
                [new PlayerRaidState(22, FrozenSet.Create(storyTaskId, orphanTaskId), FrozenSet<MongoId>.Empty)]);

            Assert.Equal("Accidental Witness", receiptFeature.ResolveNeededQuestLabel(storyKeyDesc, storySnap));
            Assert.Equal("..abcdef", receiptFeature.ResolveNeededQuestLabel(orphanKeyDesc, storySnap));

            // 2. Full pre-raid receipt on laboratory_dark inherits mapMult=1.25x, counts Labs home keys, and tags spawned Labs keys with ", Home"
            KeyDescriptor labsHomeKey = keyCatalog.Keys.First(static k =>
                !k.IsMapEntryKey && k.Kind == KeyKind.Key && k.HomeMaps.Contains("laboratory"));
            int expectedLabsHomeCount = keyCatalog.Keys.Count(k =>
                !cfgProvider.Settings.IsKeyExcluded(k.Id) && MapSlugResolver.MatchesHomeMap(k, "laboratory_dark"));
            Assert.True(expectedLabsHomeCount > 0);

            Location labDark = env.LocationTable.LaboratoryDark!;
            env.LocationConfig.StaticLootMultiplier ??= new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase) { ["default"] = 1.0, ["laboratory_dark"] = 1.0 };
            env.LocationConfig.LooseLootMultiplier ??= new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase) { ["default"] = 1.0, ["laboratory_dark"] = 1.0 };
            env.LocationConfig.ContainerRandomisationSettings ??= new ContainerRandomisationSettings
            {
                Enabled = false,
                Maps = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase),
                ContainerTypesToNotRandomise = []
            };
            LooseLoot origLabDarkLoose = labDark.LooseLoot!.Value!;
            typeof(Location).GetProperty(nameof(Location.LooseLoot))!.SetValue(
                labDark,
                new LazyLoad<LooseLoot>(() => origLabDarkLoose with
                {
                    SpawnpointCount = new SpawnpointCount { Mean = 0.0, Std = 0.0 },
                    Spawnpoints = [],
                    SpawnpointsForced =
                    [
                        new Spawnpoint
                        {
                            LocationId = "lab_dark_forced_home_1",
                            Probability = 1.0,
                            Template = SptDatabaseLoader.CreateSpawnpointTemplate(
                                "lab_dark_forced_tpl_1",
                                [new SptLootItem { Id = new MongoId("bbbbbbbbbbbbbbbbbbbbbe01"), ComposedKey = "ld_1", Template = labsHomeKey.Id }],
                                isContainer: false,
                                isAlwaysSpawn: true),
                            ItemDistribution = [new LooseLootItemDistribution { ComposedKey = new ComposedKey { Key = "ld_1" }, RelativeProbability = 1.0 }]
                        }
                    ]
                }, false));

            var pipeline = new WeightPipeline([
                new LevelProgressionFeature(),
                new HomeMapAffinityFeature(),
                new OwnedKeyDampeningFeature(env.TemplateTable),
                new ActiveQuestBoostFeature()
            ]);
            var grid = new ContainerGridFeature(cfgProvider, env.TemplateTable, TestLoggerProxy.Create<ContainerGridFeature>());
            grid.Apply();
            var snapProvider = new MutableRaidSnapshotProvider();
            var contFeature = new ContainerLootFeature(
                cfgProvider, keyCatalog, snapProvider, pipeline, grid, itemFilter, env.LocationConfig,
                ContainerLootSimulator.CreateTestSeasonalEventService(), TestLoggerProxy.Create<ContainerLootFeature>());
            var looseFeature = new LooseLootFeature(cfgProvider, keyCatalog, snapProvider, pipeline, TestLoggerProxy.Create<LooseLootFeature>());

            contFeature.Register("laboratory_dark", labDark, "LaboratoryDark");
            looseFeature.Register("laboratory_dark", labDark, "LaboratoryDark");
            receiptFeature.Initialize();

            LocationLootGenerator gen = CreateInMemoryGenerator(env);
            _ = gen.GenerateLocationLoot("laboratory_dark");

            string receipt = Assert.Single(receiptRecorder.Entries, static e => e.Level == "Info").Message;
            Assert.Contains("mapMult=1.25x", receipt, StringComparison.Ordinal);
            Assert.Contains(
                string.Create(CultureInfo.InvariantCulture, $"Home=1.60x ({expectedLabsHomeCount} keys)"),
                receipt,
                StringComparison.Ordinal);
            Assert.Contains($"{labsHomeKey.Name} x1 [Loose-Forced,", receipt, StringComparison.Ordinal);
            Assert.Contains(", Home]", receipt, StringComparison.Ordinal);

            // 3. Non-extractive maps (sandbox_start tutorial & SaveItems == false terminal) emit zero pre-raid receipts
            int infoCountBeforeNonExtractive = receiptRecorder.Entries.Count(static e => e.Level == "Info");
            _ = gen.GenerateLocationLoot("sandbox_start");
            _ = gen.GenerateLocationLoot("terminal");
            Assert.Equal(infoCountBeforeNonExtractive, receiptRecorder.Entries.Count(static e => e.Level == "Info"));
        }
        finally
        {
            RaidLootReceiptFeature.ResetGlobalPatchForTest();
        }
    }

    private sealed class ReceiptPurityAuditScope : IDisposable
    {
        private const string HarmonyId = "com.musicmaniac.keysinloot.tests.purity";

        [ThreadStatic]
        private static bool t_inPostfixWindow;

        [ThreadStatic]
        private static int t_rngCallsDuringReceipt;

        [ThreadStatic]
        private static List<(string? Id, bool? IsContainer, (MongoId Id, MongoId Template, string? ParentId, string? SlotId)[] Items)>? t_preReceiptSnapshot;

        private readonly Harmony _harmony;

        public ReceiptPurityAuditScope()
        {
            _harmony = new Harmony(HarmonyId);
            MethodInfo genTarget = typeof(LocationLootGenerator).GetMethod(nameof(LocationLootGenerator.GenerateLocationLoot))!;
            _harmony.Patch(
                genTarget,
                postfix: new HarmonyMethod(typeof(ReceiptPurityAuditScope).GetMethod(nameof(HighPriorityPostfix), BindingFlags.NonPublic | BindingFlags.Static)!)
                {
                    priority = Priority.High
                },
                finalizer: new HarmonyMethod(typeof(ReceiptPurityAuditScope).GetMethod(nameof(AuditFinalizer), BindingFlags.NonPublic | BindingFlags.Static)!)
                {
                    priority = Priority.Last
                });

            foreach (MethodInfo m in typeof(RandomUtil).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                if (m.IsGenericMethodDefinition || m.GetParameters().Any(static p => p.ParameterType.IsByRefLike))
                {
                    continue;
                }

                _harmony.Patch(
                    m,
                    prefix: new HarmonyMethod(typeof(ReceiptPurityAuditScope).GetMethod(nameof(OnRandomUtilCall), BindingFlags.NonPublic | BindingFlags.Static)!));
            }
        }

        public static int RandomCallsDuringReceipt => t_rngCallsDuringReceipt;
        public static List<(string? Id, bool? IsContainer, (MongoId Id, MongoId Template, string? ParentId, string? SlotId)[] Items)>? PreReceiptLootSnapshot => t_preReceiptSnapshot;

        public static void Reset()
        {
            t_inPostfixWindow = false;
            t_rngCallsDuringReceipt = 0;
            t_preReceiptSnapshot = null;
        }

        public static List<(string? Id, bool? IsContainer, (MongoId Id, MongoId Template, string? ParentId, string? SlotId)[] Items)> SnapshotLoot(
            IEnumerable<SpawnpointTemplate> loot) =>
            loot.Select(static sp => (
                    (string?)sp.Id,
                    (bool?)sp.IsContainer,
                    (sp.Items ?? []).Select(static it => (it.Id, it.Template, (string?)it.ParentId, (string?)it.SlotId)).ToArray()))
                .ToList();

        public void Dispose()
        {
            Reset();
            _harmony.UnpatchSelf();
        }

        private static void HighPriorityPostfix(List<SpawnpointTemplate>? __result)
        {
            if (__result != null && RaidReceiptContext.Current != null)
            {
                t_preReceiptSnapshot = SnapshotLoot(__result);
                t_inPostfixWindow = true;
            }
        }

        private static void AuditFinalizer() => t_inPostfixWindow = false;

        private static void OnRandomUtilCall()
        {
            if (t_inPostfixWindow)
            {
                t_rngCallsDuringReceipt++;
            }
        }
    }
}
