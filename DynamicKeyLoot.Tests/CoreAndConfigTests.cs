using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using DynamicKeyLoot.Core;
using DynamicKeyLoot.Features;
using DynamicKeyLoot.Tests.Simulation;
using Microsoft.Extensions.DependencyInjection;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Helpers.Server;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Spt.Config;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Servers;
using SPTarkov.Server.Core.Services.Items;
using SPTarkov.Server.Core.Services.Profile;
using SPTarkov.Server.Core.Utils;

namespace DynamicKeyLoot.Tests;

public sealed class CoreAndConfigTests
{
    [Fact]
    public void ModMetadata_ShouldSatisfyForgeReverseDnsAndIncompatibilityContract()
    {
        var meta = new ModMetadata();

        Assert.Equal("com.terribleturtle.dynamickeyloot", meta.ModGuid);
        Assert.Matches(new Regex("^[a-z0-9-]+(\\.[a-z0-9-]+)*$"), meta.ModGuid);
        Assert.Equal("3.0.0", meta.Version.ToString());
        Assert.Equal("~4.1.0", meta.SptVersion.ToString());
        Assert.NotNull(meta.Incompatibilities);
        Assert.Contains("DJ-KeysInLootExtended", meta.Incompatibilities!);
        Assert.Contains("MusicManiac-KeysInLoot", meta.Incompatibilities!);
        Assert.Contains("com.keyhunter.spt40", meta.Incompatibilities!);

        Version? asmVer = typeof(ModMetadata).Assembly.GetName().Version;
        Assert.NotNull(asmVer);
        Assert.Equal(3, asmVer!.Major);
        Assert.Equal(0, asmVer.Minor);
        Assert.Equal(0, asmVer.Build);
    }

    [Fact]
    public void DependencyInjectionAttributes_ShouldUseExplicitSingletonsPrioritiesAndIEnumerable()
    {
        var earlyAttr = typeof(DynamicKeyLootEarlyPlugin).GetCustomAttribute<Injectable>();
        Assert.NotNull(earlyAttr);
        Assert.Equal(OnLoadOrder.HandbookCallbacks - 100, earlyAttr!.TypePriority);
        Assert.Equal(499900, earlyAttr.TypePriority);

        var lateAttr = typeof(DynamicKeyLootLatePlugin).GetCustomAttribute<Injectable>();
        Assert.NotNull(lateAttr);
        Assert.Equal(OnLoadOrder.PostLoad, lateAttr!.TypePriority);
        Assert.Equal(1_000_000, lateAttr.TypePriority);

        var routerAttr = typeof(SessionRouteTracker).GetCustomAttribute<Injectable>();
        Assert.NotNull(routerAttr);
        Assert.Equal(InjectionType.Singleton, routerAttr!.InjectionType);
        Assert.Equal(0, routerAttr.TypePriority);

        Type[] singletonServiceTypes =
        [
            typeof(ConfigProvider),
            typeof(KeyCatalog),
            typeof(SessionRouteTracker),
            typeof(RaidSnapshotProvider),
            typeof(WeightPipeline),
            typeof(EconomyFeature),
            typeof(ContainerGridFeature),
            typeof(ContainerLootFeature),
            typeof(LooseLootFeature),
            typeof(LevelProgressionFeature),
            typeof(HomeMapAffinityFeature),
            typeof(OwnedKeyDampeningFeature),
            typeof(ActiveQuestBoostFeature),
        ];

        foreach (Type t in singletonServiceTypes)
        {
            Assert.True(t.IsPublic, $"Service '{t.FullName}' must be public for SPT DI discovery.");
            var attr = t.GetCustomAttribute<Injectable>();
            Assert.NotNull(attr);
            Assert.Equal(InjectionType.Singleton, attr!.InjectionType);

            Assert.Single(t.GetConstructors());
            foreach (ConstructorInfo ctor in t.GetConstructors())
            {
                foreach (ParameterInfo p in ctor.GetParameters())
                {
                    Assert.False(p.ParameterType.IsArray, $"'{t.Name}' constructor parameter '{p.Name}' uses array '{p.ParameterType.Name}' instead of IEnumerable<T>.");
                }
            }
        }

        foreach (Type pluginType in new[] { typeof(DynamicKeyLootEarlyPlugin), typeof(DynamicKeyLootLatePlugin) })
        {
            foreach (ParameterInfo p in pluginType.GetConstructors().Single().GetParameters())
            {
                Assert.False(p.ParameterType.IsArray, $"'{pluginType.Name}' must inject IEnumerable<T>, never T[].");
            }
        }
    }

    [Fact]
    public void SptDependencyInjectionContainer_ShouldForwardSameSingletonInstancesAcrossInterfacesAndConcreteTypes()
    {
        var snapshot = SptDatabaseLoader.LoadGoldenFixture();
        var env = snapshot.CreateFreshEnvironment();
        var services = new ServiceCollection();

        // Register required SPT host dependencies
        services.AddSingleton(env.TemplateTable);
        services.AddSingleton(env.LocationTable);
        services.AddSingleton(env.TradersTable);
        services.AddSingleton(env.ItemConfig);
        services.AddSingleton(env.TraderConfig);
        services.AddSingleton(env.LocationConfig);
        services.AddSingleton(env.RagfairConfig);
        services.AddSingleton(new ItemFilterService(env.ItemConfig));
        services.AddSingleton(SptDatabaseLoader.CreateSptJsonUtil());
        services.AddSingleton((ModHelper)RuntimeHelpers.GetUninitializedObject(typeof(ModHelper)));
        services.AddSingleton((SaveServer)RuntimeHelpers.GetUninitializedObject(typeof(SaveServer)));
        services.AddSingleton((ProfileActivityService)RuntimeHelpers.GetUninitializedObject(typeof(ProfileActivityService)));
        services.AddSingleton(TestLoggerProxy.Create<ConfigProvider>());
        services.AddSingleton(TestLoggerProxy.Create<KeyCatalog>());
        services.AddSingleton(TestLoggerProxy.Create<SessionRouteTracker>());
        services.AddSingleton(TestLoggerProxy.Create<RaidSnapshotProvider>());
        services.AddSingleton(TestLoggerProxy.Create<EconomyFeature>());
        services.AddSingleton(TestLoggerProxy.Create<ContainerGridFeature>());
        services.AddSingleton(TestLoggerProxy.Create<ContainerLootFeature>());
        services.AddSingleton(TestLoggerProxy.Create<LooseLootFeature>());
        services.AddSingleton(TestLoggerProxy.Create<DynamicKeyLootEarlyPlugin>());
        services.AddSingleton(TestLoggerProxy.Create<DynamicKeyLootLatePlugin>());

        var diHandler = new DependencyInjectionHandler(services);
        diHandler.AddInjectableTypesFromAssembly(typeof(ModMetadata).Assembly);
        diHandler.InjectAll();

        using ServiceProvider provider = services.BuildServiceProvider(validateScopes: true);

        // Verify interface/base registrations resolve to the exact same singleton instances as concrete injections
        Assert.Same(provider.GetRequiredService<ConfigProvider>(), provider.GetRequiredService<IConfigProvider>());
        Assert.Same(provider.GetRequiredService<KeyCatalog>(), provider.GetRequiredService<IKeyCatalog>());
        Assert.Same(provider.GetRequiredService<RaidSnapshotProvider>(), provider.GetRequiredService<IRaidSnapshotProvider>());

        var startupFeatures = provider.GetRequiredService<IEnumerable<IStartupFeature>>().ToArray();
        Assert.Equal(2, startupFeatures.Length);
        Assert.Same(provider.GetRequiredService<EconomyFeature>(), startupFeatures.OfType<EconomyFeature>().Single());
        Assert.Same(provider.GetRequiredService<ContainerGridFeature>(), startupFeatures.OfType<ContainerGridFeature>().Single());

        var locationFeatures = provider.GetRequiredService<IEnumerable<ILocationFeature>>().ToArray();
        Assert.Equal(2, locationFeatures.Length);
        Assert.Same(provider.GetRequiredService<ContainerLootFeature>(), locationFeatures.OfType<ContainerLootFeature>().Single());
        Assert.Same(provider.GetRequiredService<LooseLootFeature>(), locationFeatures.OfType<LooseLootFeature>().Single());

        var weightFeatures = provider.GetRequiredService<IEnumerable<IKeyWeightFeature>>().ToArray();
        Assert.Equal(4, weightFeatures.Length);

        var staticRouters = provider.GetServices<StaticRouter>().ToArray();
        if (staticRouters.Length > 0)
        {
            Assert.Same(provider.GetRequiredService<SessionRouteTracker>(), staticRouters.OfType<SessionRouteTracker>().Single());
        }

        // Verify both entrypoints activate cleanly from the real DI container
        var onLoads = provider.GetRequiredService<IEnumerable<IOnLoad>>().ToArray();
        Assert.Contains(onLoads, x => x is DynamicKeyLootEarlyPlugin);
        Assert.Contains(onLoads, x => x is DynamicKeyLootLatePlugin);
    }

    [Fact]
    public void JsonSchemas_ShouldUsePureEcma262RegexesWithoutDotNetInlineFlags()
    {
        string schemasDir = System.IO.Path.Combine(AppContext.BaseDirectory, "schemas");
        string[] schemaFiles = Directory.GetFiles(schemasDir, "*.schema.json");
        Assert.Equal(2, schemaFiles.Length);

        var dotNetInlineFlagRegex = new Regex(@"\(\?[imsx-]+\)");
        foreach (string file in schemaFiles)
        {
            string text = File.ReadAllText(file, Encoding.UTF8);
            Assert.DoesNotMatch(dotNetInlineFlagRegex, text);
        }
    }

    [Fact]
    public void ConfigLoader_ShouldCreateNonClobberingVersionedBackups_AndWarnOnUnknownKeys()
    {
        string tempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"dkl_cfg_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            string configPath = System.IO.Path.Combine(tempDir, "config.jsonc");

            // 1. Missing config -> writes embedded v4 Balanced default
            var (_, freshResolved) = ConfigLoader.LoadOrMigrate(tempDir);
            Assert.True(File.Exists(configPath));
            Assert.Equal(PresetName.Balanced, freshResolved.Preset);
            Assert.True(freshResolved.Enabled);
            Assert.False(freshResolved.BanKeysFromFence);

            // 2. Legacy v3 config -> creates config.v3.backup.jsonc and writes fresh v4
            string legacyV3 = "{ \"configVersion\": 3, \"preset\": \"Casual\", \"reduceCommonKeys\": true }";
            File.WriteAllText(configPath, legacyV3, Encoding.UTF8);
            var (_, migrated1) = ConfigLoader.LoadOrMigrate(tempDir);
            Assert.Equal(PresetName.Balanced, migrated1.Preset);
            string firstBackup = System.IO.Path.Combine(tempDir, "config.v3.backup.jsonc");
            Assert.True(File.Exists(firstBackup));
            Assert.Equal(legacyV3, File.ReadAllText(firstBackup, Encoding.UTF8));

            // 3. Second v3 migration -> preserves first backup and writes timestamped backup
            string secondLegacyV3 = "{ \"configVersion\": 3, \"preset\": \"Hardcore\" }";
            File.WriteAllText(configPath, secondLegacyV3, Encoding.UTF8);
            var (_, _) = ConfigLoader.LoadOrMigrate(tempDir);
            Assert.Equal(legacyV3, File.ReadAllText(firstBackup, Encoding.UTF8));
            string[] allBackups = Directory.GetFiles(tempDir, "config.v3*.backup.jsonc");
            Assert.Equal(2, allBackups.Length);

            // 4. [JsonExtensionData] logs warnings for unknown root & custom keys
            string unknownKeyJson = """
            {
              "configVersion": 4,
              "enabled": true,
              "preset": "Custom",
              "typoRootOption": 123,
              "custom": {
                "typoCustomOption": true
              }
            }
            """;
            File.WriteAllText(configPath, unknownKeyJson, Encoding.UTF8);
            var (logger, recorder) = TestLoggerProxy.CreateRecording<ConfigProvider>();
            ConfigLoader.LoadOrMigrate(tempDir, logger);

            Assert.Contains(recorder.Entries, e => e.Level == "Warning" && e.Message.Contains("typoRootOption", StringComparison.Ordinal));
            Assert.Contains(recorder.Entries, e => e.Level == "Warning" && e.Message.Contains("typoCustomOption", StringComparison.Ordinal));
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
    public void ConfigLoader_Resolve_ShouldAutoEnableOwnedDampeningOnExplicitSubOneMultiplier_AndSanitizeBounds()
    {
        // Hardcore defaults enableOwnedKeyDampening to false, unless user explicitly sets ownedKeyMultiplier < 1.0
        var hardcoreDefault = ConfigLoader.Resolve(new DynamicKeyLootConfig { Preset = "Hardcore" });
        Assert.False(hardcoreDefault.EnableOwnedKeyDampening);
        Assert.Equal(1.0, hardcoreDefault.OwnedKeyMultiplier);

        var hardcoreWithOverride = ConfigLoader.Resolve(new DynamicKeyLootConfig
        {
            Preset = "Hardcore",
            OwnedKeyMultiplier = 0.50
        });
        Assert.True(hardcoreWithOverride.EnableOwnedKeyDampening);
        Assert.Equal(0.50, hardcoreWithOverride.OwnedKeyMultiplier);

        var sanitized = ConfigLoader.Resolve(new DynamicKeyLootConfig
        {
            Preset = "Custom",
            SpawnWeightMultiplier = double.NaN,
            MaxCombinedKeyMultiplier = 0.2,
            MaxLooseKeyProbability = 0.99,
            Custom = new CustomPresetConfig
            {
                MinCellsH = 0,
                MinCellsV = 99
            }
        });
        Assert.Equal(BalanceConstants.DefaultSpawnWeightMultiplier, sanitized.SpawnWeightMultiplier);
        Assert.Equal(BalanceConstants.MinMaxCombinedKeyMultiplier, sanitized.MaxCombinedKeyMultiplier);
        Assert.Equal(BalanceConstants.MaxLooseSaturationCeiling, sanitized.MaxLooseKeyProbability);
        Assert.Equal(BalanceConstants.MinContainerGridCells, sanitized.MinCellsH);
        Assert.Equal(BalanceConstants.MaxContainerGridCells, sanitized.MinCellsV);
    }

    [Fact]
    public async Task KeyCatalog_ShouldHydrate217Curated4TierKeys_RespectSvmDurability_AndClassifyModdedKeys()
    {
        var snapshot = SptDatabaseLoader.LoadGoldenFixture();
        var ctx = await ContainerLootSimulator.ExecuteModInMemoryAsync(snapshot, "Balanced");

        Assert.Equal(217, ctx.KeyCatalog.Keys.Count);
        Assert.Equal(51, ctx.KeyCatalog.Keys.Count(k => k.Rarity == KeyRarity.Common));
        Assert.Equal(85, ctx.KeyCatalog.Keys.Count(k => k.Rarity == KeyRarity.Rare));
        Assert.Equal(59, ctx.KeyCatalog.Keys.Count(k => k.Rarity == KeyRarity.SuperRare));
        Assert.Equal(22, ctx.KeyCatalog.Keys.Count(k => k.Rarity == KeyRarity.Apex));
        Assert.Equal(43, ctx.KeyCatalog.Keys.Count(k => k.ExemptFromDampening));

        // Saving the Mole (TerraGroup science office key) -> Common + Sandbox / Sandbox_high
        var moleKeyId = new MongoId("658199aa38c79576a2569e13");
        Assert.True(ctx.KeyCatalog.ById.TryGetValue(moleKeyId, out var moleKey));
        Assert.Equal(KeyRarity.Common, moleKey!.Rarity);
        Assert.Contains("Sandbox", (IEnumerable<string>)moleKey.HomeMaps);
        Assert.Contains("Sandbox_high", (IEnumerable<string>)moleKey.HomeMaps);

        // Verify zero QuestItem, Node, blacklisted, or <= 1 RUB items
        var itemFilter = new ItemFilterService(ctx.Environment.ItemConfig);
        foreach (var kd in ctx.KeyCatalog.Keys)
        {
            TemplateItem tpl = ctx.Environment.TemplateTable.Items[kd.Id];
            Assert.False(tpl.Properties?.QuestItem == true);
            Assert.NotEqual("Node", tpl.Type, StringComparer.OrdinalIgnoreCase);
            Assert.False(itemFilter.IsItemBlacklisted(kd.Id));
            Assert.False(itemFilter.IsLootableItemBlacklisted(kd.Id));
        }

        // Verify live SVM MaximumNumberOfUsage inheritance + uncurated modded key fallback (<600k vs >=600k Apex)
        var env2 = snapshot.CreateFreshEnvironment();
        var dorm314 = new MongoId("5780cf7f2459777de4559322");
        env2.TemplateTable.Items[dorm314].Properties!.MaximumNumberOfUsage = 120;

        var moddedRareId = new MongoId("aaaaaaaaaaaaaaaaaaaaaaaa");
        var moddedApexId = new MongoId("bbbbbbbbbbbbbbbbbbbbbbbb");
        AddModdedKeyTemplate(env2.TemplateTable, moddedRareId, BalanceConstants.KeyMechanicalBaseclassId, "Rare", hbPrice: 120_000, maxUses: 25);
        AddModdedKeyTemplate(env2.TemplateTable, moddedApexId, BalanceConstants.KeycardBaseclassId, "Superrare", hbPrice: 750_000, maxUses: 8);

        var modHelper = (ModHelper)RuntimeHelpers.GetUninitializedObject(typeof(ModHelper));
        var cfg = new ConfigProvider(TestLoggerProxy.Create<ConfigProvider>(), modHelper);
        var cat2 = new KeyCatalog(cfg, env2.TemplateTable, new ItemFilterService(env2.ItemConfig), TestLoggerProxy.Create<KeyCatalog>());
        cat2.Hydrate();

        Assert.Equal(219, cat2.Keys.Count);
        Assert.Equal(120, cat2.ById[dorm314].MaxUses);

        Assert.False(cat2.ById[moddedRareId].IsCurated);
        Assert.Equal(KeyKind.Key, cat2.ById[moddedRareId].Kind);
        Assert.Equal(KeyRarity.Rare, cat2.ById[moddedRareId].Rarity);

        Assert.False(cat2.ById[moddedApexId].IsCurated);
        Assert.Equal(KeyKind.Keycard, cat2.ById[moddedApexId].Kind);
        Assert.Equal(KeyRarity.Apex, cat2.ById[moddedApexId].Rarity);
        Assert.Equal(8, cat2.ById[moddedApexId].MaxUses);
    }

    private static void AddModdedKeyTemplate(
        SPTarkov.Server.Core.Models.Spt.Tables.TemplateTable table,
        MongoId id,
        MongoId parentId,
        string rarityPvE,
        double hbPrice,
        int maxUses)
    {
        var item = (TemplateItem)RuntimeHelpers.GetUninitializedObject(typeof(TemplateItem));
        typeof(TemplateItem).GetProperty("Id")!.SetValue(item, id);
        typeof(TemplateItem).GetProperty("Parent")!.SetValue(item, parentId);
        typeof(TemplateItem).GetProperty("Type")!.SetValue(item, "Item");
        typeof(TemplateItem).GetProperty("Name")!.SetValue(item, $"Modded_{id}");

        var props = (TemplateItemProperties)RuntimeHelpers.GetUninitializedObject(typeof(TemplateItemProperties));
        typeof(TemplateItemProperties).GetProperty("RarityPvE")!.SetValue(props, rarityPvE);
        typeof(TemplateItemProperties).GetProperty("QuestItem")!.SetValue(props, false);
        props.MaximumNumberOfUsage = maxUses;
        typeof(TemplateItem).GetProperty("Properties")!.SetValue(item, props);

        table.Items[id] = item;

        var hb = (HandbookItem)RuntimeHelpers.GetUninitializedObject(typeof(HandbookItem));
        typeof(HandbookItem).GetProperty("Id")!.SetValue(hb, id);
        typeof(HandbookItem).GetProperty("Price")!.SetValue(hb, hbPrice);
        table.Handbook.Items.Add(hb);
    }
}
