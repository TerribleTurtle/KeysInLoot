using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using KeysInLoot.Core;
using KeysInLoot.Diagnostics;
using KeysInLoot.Features;
using KeysInLoot.Tests.Simulation;
using KeysInLoot.Web;
using KeysInLoot.Web.Pages;
using KeysInLoot.Web.Shell;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using SPTarkov.DI;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Spt.Mod;
using SPTarkov.Server.Core.Servers;
using SPTarkov.Server.Core.Services.Items;
using SPTarkov.Server.Core.Services.Profile;
using SPTarkov.Server.Web;
using SPTarkov.Server.Web.Layout;
using SPTarkov.Server.Web.Models.Configs;
using SPTarkov.Server.Web.Services;

namespace KeysInLoot.Tests;

[Collection("HarmonyLootReceipt")]
public sealed class SicIntegrationTests
{
    private static readonly MongoId Dorm314MarkedKeyId = new("5780cf7f2459777de4559322");
    private static readonly MongoId Dorm108KeyId = new("5914578086f774123569ffa4");

    [Fact]
    public void ModMetadata_AndBlazorPage_ShouldPassSptModRouteValidatorLayoutAndAuthContracts()
    {
        var meta = new ModMetadata();
        Assert.IsAssignableFrom<IModMetadata>(meta);
        Assert.IsAssignableFrom<IModBlazorMetadata>(meta);

        Assert.Null(meta.WWWRootUrl);
        Assert.Equal(BalanceConstants.SicHomePageRoute, meta.HomePage);
        Assert.False(string.IsNullOrWhiteSpace(meta.HomePageDescription));

        Type pageType = typeof(KeysInLootConfigPage);
        Assert.True(typeof(IComponent).IsAssignableFrom(pageType));

        RouteAttribute route = Assert.Single(pageType.GetCustomAttributes<RouteAttribute>(inherit: false));
        Assert.Equal(meta.HomePage, route.Template);

        LayoutAttribute layout = Assert.Single(pageType.GetCustomAttributes<LayoutAttribute>(inherit: false));
        Assert.Equal(typeof(BaseMudBlazorLayout), layout.LayoutType);

        AuthorizeAttribute authorize = Assert.Single(pageType.GetCustomAttributes<AuthorizeAttribute>(inherit: false));
        Assert.Equal("Administrator", authorize.Policy);

        // Validate against SPT's real ModRouteValidator alongside all built-in SIC pages
        var routingServices = new ServiceCollection();
        routingServices.AddRouting();
        using ServiceProvider routeProvider = routingServices.BuildServiceProvider();

        List<Type> routableComponents = ModRouteValidator.GetRoutableComponents([typeof(SPTWeb).Assembly, typeof(ModMetadata).Assembly]);
        Assert.Contains(pageType, routableComponents);
        string? routeError = ModRouteValidator.FindRouteError(routableComponents, routeProvider);
        Assert.Null(routeError);
    }

    [Fact]
    public void ReusableSicShell_ShouldRemainDecoupledFromKeysInLootDomainTypes()
    {
        Type[] shellTypes = typeof(SptModPageShell).Assembly
            .GetTypes()
            .Where(static t => string.Equals(t.Namespace, typeof(SptModPageShell).Namespace, StringComparison.Ordinal))
            .ToArray();

        Assert.NotEmpty(shellTypes);
        Assert.Contains(typeof(SptModPageShell), shellTypes);
        Assert.Contains(typeof(SptModThemeStyles), shellTypes);
        Assert.Contains(typeof(SptActionBar), shellTypes);
        Assert.Contains(typeof(SptSettingSection), shellTypes);
        Assert.Contains(typeof(SptRestartBadge), shellTypes);
        Assert.Contains(typeof(SptNullableToggle), shellTypes);
        Assert.Contains(typeof(SptNullableNumber), shellTypes);
        Assert.DoesNotContain(typeof(KeysInLootPageStyles), shellTypes);
        Assert.Equal(typeof(KeysInLootConfigPage).Namespace, typeof(KeysInLootPageStyles).Namespace);

        foreach (Type shellType in shellTypes)
        {
            foreach (PropertyInfo prop in shellType.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                AssertNotKeysInLootDomainType(shellType, prop.PropertyType, prop.Name);
            }

            foreach (FieldInfo field in shellType.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                AssertNotKeysInLootDomainType(shellType, field.FieldType, field.Name);
            }
        }
    }

    [Fact]
    public void SptDependencyInjection_ShouldResolveSicConfigServiceAndIsolatedConfigEditorSnapshots()
    {
        var snapshot = SptDatabaseLoader.LoadSyntheticFixture();
        var env = snapshot.CreateFreshEnvironment();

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
        services.AddSingleton((SaveServer)RuntimeHelpers.GetUninitializedObject(typeof(SaveServer)));
        services.AddSingleton((ProfileActivityService)RuntimeHelpers.GetUninitializedObject(typeof(ProfileActivityService)));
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

        IConfigEditorConfigProvider editorProvider = Assert.Single(provider.GetServices<IConfigEditorConfigProvider>());
        Assert.Same(provider.GetRequiredService<KeysInLootConfigEditorProvider>(), editorProvider);

        ConfigEditorConfigRegistration reg1 = Assert.Single(editorProvider.GetConfigs());
        ConfigEditorConfigRegistration reg2 = Assert.Single(editorProvider.GetConfigs());
        Assert.Equal(BalanceConstants.SicConfigEditorId, reg1.Id);
        Assert.Equal(BalanceConstants.SicConfigEditorDisplayName, reg1.DisplayName);
        Assert.Equal(typeof(KeysInLootConfig), reg1.RuntimeType);
        Assert.NotSame(reg1.RuntimeConfig, reg2.RuntimeConfig);
        Assert.NotNull(reg1.LoadFromDiskAsync);
        Assert.NotNull(reg1.SaveToDiskAsync);
        Assert.NotNull(reg1.ApplyToRuntimeAsync);
    }

    [Fact]
    public void SaveAndApply_ShouldPreserveConfigJsoncComments_KeepMinimalCustomOverrides_CleanLegacyAliases_AndSwapAtomically()
    {
        string tempDir = CreateTempModDirectory();
        try
        {
            string baseConfigPath = System.IO.Path.Combine(tempDir, ConfigLoader.BaseConfigFileName);
            string userConfigPath = System.IO.Path.Combine(tempDir, ConfigLoader.UserConfigFileName);

            string commentedBaseConfig = ConfigLoader.ReadEmbeddedDefaultConfig();
            commentedBaseConfig = commentedBaseConfig.Replace(
                "\"keyMultipliers\": {}",
                $"\"keyMultipliers\": {{ \"{Dorm314MarkedKeyId}\": 25.0 }}",
                StringComparison.Ordinal);
            File.WriteAllText(baseConfigPath, commentedBaseConfig, new UTF8Encoding(false));
            byte[] originalBaseBytes = File.ReadAllBytes(baseConfigPath);

            // Seed existing hand-written minimal custom override + deprecated alias in config.user.jsonc
            File.WriteAllText(
                userConfigPath,
                """
                {
                  "configVersion": 4,
                  "badLuckIncludeJackpotKeys": true,
                  "custom": {
                    "minCellsH": 4
                  }
                }
                """,
                new UTF8Encoding(false));

            var logger = TestLoggerProxy.Create<ConfigProvider>();
            ResolvedSettings initial = ConfigLoader.Load(tempDir, logger);
            var configProvider = new ConfigProvider(initial, tempDir);
            var service = new KeysInLootConfigService(configProvider, logger);

            Assert.Equal(PresetName.Balanced, configProvider.Settings.Preset);
            Assert.True(configProvider.Settings.BadLuckIncludeMarkedAndKeycards);
            Assert.Equal(25.0, configProvider.Settings.KeyMultipliers[Dorm314MarkedKeyId]);

            // Edit from the 3-tab UI (includeCustomBlock: false)
            KeysInLootConfig edited = service.CreateRuntimeRawSnapshot();
            edited.Preset = nameof(PresetName.Hardcore);
            edited.SpawnWeightMultiplier = 1.75;
            edited.EnableWishlistKeyBoost = true;
            edited.ExcludedKeys = [Dorm108KeyId.ToString()];
            edited.KeyMultipliers = new Dictionary<string, double?>(); // cleared Dorm314

            SaveConfigResult result = service.SaveAndApply(edited, includeCustomBlock: false);

            // 1. config.jsonc is byte-for-byte untouched (all comments preserved)
            Assert.Equal(originalBaseBytes, File.ReadAllBytes(baseConfigPath));

            // 2. Runtime IConfigProvider.Settings swapped atomically while StartupSettings stayed at boot snapshot
            Assert.Equal(PresetName.Balanced, configProvider.StartupSettings.Preset);
            Assert.Equal(PresetName.Hardcore, configProvider.Settings.Preset);
            Assert.Equal(1.75, configProvider.Settings.SpawnWeightMultiplier, precision: 6);
            Assert.True(configProvider.Settings.EnableWishlistKeyBoost);
            Assert.Contains(Dorm108KeyId, (IReadOnlySet<MongoId>)configProvider.Settings.ExcludedKeys);
            Assert.DoesNotContain(Dorm314MarkedKeyId, configProvider.Settings.KeyMultipliers.Keys);
            Assert.False(result.RestartRequired);
            Assert.True(result.UserOverrideFileExists);
            Assert.False(service.HasRuntimeDiskDivergence());

            // 3. config.user.jsonc omits invalid $schema, removes deprecated alias, keeps minimal diff + preserved custom.minCellsH
            string userText = File.ReadAllText(userConfigPath, Encoding.UTF8);
            Assert.Contains("// KeysInLoot user overrides", userText, StringComparison.Ordinal);

            JsonObject userJson = ParseJsoncObject(userText);
            Assert.False(userJson.ContainsKey("$schema"));
            Assert.False(userJson.ContainsKey("badLuckIncludeJackpotKeys"));
            Assert.True(userJson["badLuckIncludeMarkedAndKeycards"]?.GetValue<bool>());
            Assert.Equal("Hardcore", userJson["preset"]?.GetValue<string>());
            Assert.Equal(1.75, userJson["spawnWeightMultiplier"]!.GetValue<double>(), precision: 6);
            Assert.Null(userJson["banKeysFromFlea"]); // unchanged scalar omitted
            Assert.Equal(4, userJson["custom"]?["minCellsH"]?.GetValue<int>()); // advanced custom block preserved
            Assert.True(userJson["keyMultipliers"] is JsonObject km && km.ContainsKey(Dorm314MarkedKeyId.ToString()) && km[Dorm314MarkedKeyId.ToString()] is null);

            // 4. Reloading from disk reproduces exact live ResolvedSettings
            ResolvedSettings reloaded = ConfigLoader.Load(tempDir, logger);
            Assert.Equal(PresetName.Hardcore, reloaded.Preset);
            Assert.Equal(1.75, reloaded.SpawnWeightMultiplier, precision: 6);
            Assert.Contains(Dorm108KeyId, (IReadOnlySet<MongoId>)reloaded.ExcludedKeys);
            Assert.DoesNotContain(Dorm314MarkedKeyId, reloaded.KeyMultipliers.Keys);

            // 5. Saving values identical to config.jsonc (with includeCustomBlock: true) deletes config.user.jsonc cleanly
            KeysInLootConfig matchingBase = service.LoadBaseRawConfig();
            SaveConfigResult emptyDiffResult = service.SaveAndApply(matchingBase, includeCustomBlock: true);
            Assert.False(File.Exists(userConfigPath));
            Assert.False(emptyDiffResult.UserOverrideFileExists);
            Assert.Equal(PresetName.Balanced, configProvider.Settings.Preset);
            Assert.Equal(25.0, configProvider.Settings.KeyMultipliers[Dorm314MarkedKeyId]);
        }
        finally
        {
            CleanupTempDirectory(tempDir);
        }
    }

    [Fact]
    public async Task ConfigEditorService_EndToEnd_ShouldPreserveMinimalCustomDiffs_DetectRuntimeDiskDivergence_AndApplyInPlace()
    {
        string tempDir = CreateTempModDirectory();
        try
        {
            string baseConfigPath = System.IO.Path.Combine(tempDir, ConfigLoader.BaseConfigFileName);
            string userConfigPath = System.IO.Path.Combine(tempDir, ConfigLoader.UserConfigFileName);
            string baseText = ConfigLoader.ReadEmbeddedDefaultConfig();
            File.WriteAllText(baseConfigPath, baseText, new UTF8Encoding(false));
            byte[] originalBaseBytes = File.ReadAllBytes(baseConfigPath);

            File.WriteAllText(
                userConfigPath,
                """
                {
                  "configVersion": 4,
                  "custom": {
                    "minCellsH": 4
                  }
                }
                """,
                new UTF8Encoding(false));

            var logger = TestLoggerProxy.Create<ConfigProvider>();
            var configProvider = new ConfigProvider(ConfigLoader.Load(tempDir, logger), tempDir);
            var service = new KeysInLootConfigService(configProvider, logger);
            var editorProvider = new KeysInLootConfigEditorProvider(service);

            var sp = new ServiceCollection().BuildServiceProvider();
            var editorService = new ConfigEditorService(
                sp,
                SptDatabaseLoader.CreateSptJsonUtil(),
                [editorProvider],
                NullLogger<ConfigEditorService>.Instance);

            // 1. Snapshot via real SPT ConfigEditorService
            ConfigEditorSnapshot snapshot = await editorService.GetSnapshotAsync(BalanceConstants.SicConfigEditorId);
            Assert.True(snapshot.Summary.IsRegisteredConfig);
            Assert.False(snapshot.ModifiedByMods);
            Assert.False(service.HasRuntimeDiskDivergence());

            // 2. Edit spawnWeightMultiplier via /configs JSON and SaveToDiskAsync (includeCustomBlock: true)
            JsonObject editedJson = Assert.IsType<JsonObject>(JsonNode.Parse(snapshot.RuntimeJson));
            editedJson["spawnWeightMultiplier"] = 1.8;
            string editedJsonText = editedJson.ToJsonString();

            await editorService.SaveToDiskAsync(BalanceConstants.SicConfigEditorId, editedJsonText);
            Assert.Equal(originalBaseBytes, File.ReadAllBytes(baseConfigPath));

            // Critical: custom block stayed minimal (ONLY minCellsH: 4, NOT all 45 fields)
            JsonObject savedUser = ParseJsoncObject(File.ReadAllText(userConfigPath, Encoding.UTF8));
            JsonObject savedCustom = Assert.IsType<JsonObject>(savedUser["custom"]);
            Assert.Single(savedCustom);
            Assert.Equal(4, savedCustom["minCellsH"]?.GetValue<int>());
            Assert.Equal(1.8, savedUser["spawnWeightMultiplier"]!.GetValue<double>(), precision: 6);

            // Disk saved without Apply -> runtime vs disk divergence detected
            Assert.Equal(1.0, configProvider.Settings.SpawnWeightMultiplier, precision: 6);
            Assert.True(service.HasRuntimeDiskDivergence());

            // 3. ApplyToRuntimeAsync updates runtime atomically and returns fresh JSON containing 1.8
            string appliedJson = await editorService.ApplyToRuntimeAsync(BalanceConstants.SicConfigEditorId, editedJsonText);
            Assert.Equal(1.8, configProvider.Settings.SpawnWeightMultiplier, precision: 6);
            Assert.False(service.HasRuntimeDiskDivergence());

            JsonObject appliedObj = Assert.IsType<JsonObject>(JsonNode.Parse(appliedJson));
            Assert.Equal(1.8, appliedObj["spawnWeightMultiplier"]!.GetValue<double>(), precision: 6);

            // 4. Runtime-only Apply of another change triggers HasRuntimeDiskDivergence until saved or reset
            editedJson["preset"] = "Maniac";
            await editorService.ApplyToRuntimeAsync(BalanceConstants.SicConfigEditorId, editedJson.ToJsonString());
            Assert.Equal(PresetName.Maniac, configProvider.Settings.Preset);
            Assert.True(service.HasRuntimeDiskDivergence());

            // ResetToDefaults clears config.user.jsonc and brings runtime + disk back in sync
            SaveConfigResult reset = service.ResetToDefaults();
            Assert.False(reset.UserOverrideFileExists);
            Assert.False(service.HasRuntimeDiskDivergence());
            Assert.Equal(PresetName.Balanced, configProvider.Settings.Preset);
        }
        finally
        {
            CleanupTempDirectory(tempDir);
        }
    }

    [Fact]
    public void SaveAndApply_ShouldIgnoreIncompatibleConfigVersionInExistingUserFile_AndResolveCustomDefaultsCorrectly()
    {
        string tempDir = CreateTempModDirectory();
        try
        {
            string baseConfigPath = System.IO.Path.Combine(tempDir, ConfigLoader.BaseConfigFileName);
            string userConfigPath = System.IO.Path.Combine(tempDir, ConfigLoader.UserConfigFileName);
            File.WriteAllText(baseConfigPath, ConfigLoader.ReadEmbeddedDefaultConfig(), new UTF8Encoding(false));
            File.WriteAllText(
                userConfigPath,
                """
                {
                  "configVersion": 3,
                  "staleLegacyKey": true
                }
                """,
                new UTF8Encoding(false));

            var logger = TestLoggerProxy.Create<ConfigProvider>();
            var configProvider = new ConfigProvider(ConfigLoader.Load(tempDir, logger), tempDir);
            var service = new KeysInLootConfigService(configProvider, logger);

            KeysInLootConfig edited = service.CreateRuntimeRawSnapshot();
            edited.SpawnWeightMultiplier = 1.5;
            service.SaveAndApply(edited, includeCustomBlock: false);

            JsonObject rewrittenUser = ParseJsoncObject(File.ReadAllText(userConfigPath, Encoding.UTF8));
            Assert.Equal(4, rewrittenUser["configVersion"]?.GetValue<int>());
            Assert.False(rewrittenUser.ContainsKey("staleLegacyKey"));

            // Verify ResolveEffectivePresetDefaults returns custom.* values instead of Balanced fallback
            var customBlock = new CustomPresetConfig
            {
                EnableLevelScaling = false,
                HomeMapBoostMultiplier = 2.75,
                TargetKeysPer100Containers = new TargetKeysPer100Dto { Jacket = 42.0 }
            };
            PresetDefinition customDefaults = ConfigLoader.ResolveEffectivePresetDefaults("Custom", customBlock);
            Assert.Equal(PresetName.Custom, customDefaults.Name);
            Assert.False(customDefaults.SmartRules.EnableLevelScaling);
            Assert.Equal(2.75, customDefaults.SmartRules.HomeMapBoostMultiplier, precision: 6);
            Assert.Equal(42.0, customDefaults.TargetKeysPer100.Jacket, precision: 6);

            // Verify removing a base custom.customContainerTargets entry writes 0.0 (not null) and reloads cleanly
            string customTargetId = BalanceConstants.ExcludedCashOnlyTellerSafeBankId.ToString();
            string baseWithCustomTarget = ConfigLoader.ReadEmbeddedDefaultConfig().Replace(
                "\"customContainerTargets\": {}",
                $"\"customContainerTargets\": {{ \"{customTargetId}\": 5.0 }}",
                StringComparison.Ordinal);
            File.WriteAllText(baseConfigPath, baseWithCustomTarget, new UTF8Encoding(false));
            if (File.Exists(userConfigPath))
            {
                File.Delete(userConfigPath);
            }

            KeysInLootConfig editedCustomTarget = service.LoadBaseRawConfig();
            editedCustomTarget.Preset = "Custom";
            editedCustomTarget.Custom!.CustomContainerTargets = new Dictionary<string, double>();
            service.SaveAndApply(editedCustomTarget, includeCustomBlock: true);

            JsonObject customTargetUserJson = ParseJsoncObject(File.ReadAllText(userConfigPath, Encoding.UTF8));
            Assert.Equal(0.0, customTargetUserJson["custom"]?["customContainerTargets"]?[customTargetId]?.GetValue<double>() ?? -1.0, precision: 6);
            ResolvedSettings reloadedCustomTarget = ConfigLoader.Load(tempDir, logger);
            Assert.Equal(PresetName.Custom, reloadedCustomTarget.Preset);
            Assert.Equal(0.0, reloadedCustomTarget.CustomContainerTargets[BalanceConstants.ExcludedCashOnlyTellerSafeBankId], precision: 6);
        }
        finally
        {
            CleanupTempDirectory(tempDir);
        }
    }

    [Fact]
    public void RestartDetection_ShouldFlagStartupOnlyEconomyGridAndDisabledBootChanges()
    {
        ResolvedSettings balanced = ConfigLoader.Resolve(new KeysInLootConfig { Enabled = true, Preset = "Balanced" });
        ResolvedSettings hardcore = ConfigLoader.Resolve(new KeysInLootConfig { Enabled = true, Preset = "Hardcore" });
        ResolvedSettings casual = ConfigLoader.Resolve(new KeysInLootConfig { Enabled = true, Preset = "Casual" });
        ResolvedSettings maniac = ConfigLoader.Resolve(new KeysInLootConfig { Enabled = true, Preset = "Maniac" });
        ResolvedSettings fleaBanned = ConfigLoader.Resolve(new KeysInLootConfig { Enabled = true, Preset = "Balanced", BanKeysFromFlea = true });
        ResolvedSettings fenceBanned = ConfigLoader.Resolve(new KeysInLootConfig { Enabled = true, Preset = "Balanced", BanKeysFromFence = true });
        ResolvedSettings disabled = ConfigLoader.Resolve(new KeysInLootConfig { Enabled = false, Preset = "Balanced" });

        // Live-safe preset swap (Balanced -> Hardcore keeps vanilla 2x2 container distribution)
        Assert.Empty(KeysInLootConfigService.GetPendingRestartReasons(balanced, hardcore));

        // Container grid startup changes (Balanced -> Casual or Maniac) use plain-English copy
        IReadOnlyList<string> casualReasons = KeysInLootConfigService.GetPendingRestartReasons(balanced, casual);
        Assert.Contains(
            casualReasons,
            static r => r.Contains("Container grid", StringComparison.OrdinalIgnoreCase)
                && !r.Contains("ContainerGridFeature", StringComparison.Ordinal));
        IReadOnlyList<string> maniacReasons = KeysInLootConfigService.GetPendingRestartReasons(balanced, maniac);
        Assert.Contains(
            maniacReasons,
            static r => r.Contains("Container grid", StringComparison.OrdinalIgnoreCase)
                && !r.Contains("ContainerGridFeature", StringComparison.Ordinal));

        // Economy startup changes use plain-English copy
        IReadOnlyList<string> fleaReasons = KeysInLootConfigService.GetPendingRestartReasons(balanced, fleaBanned);
        Assert.Contains(
            fleaReasons,
            static r => r.Contains("Flea", StringComparison.Ordinal)
                && !r.Contains("EconomyFeature", StringComparison.Ordinal));
        IReadOnlyList<string> fenceReasons = KeysInLootConfigService.GetPendingRestartReasons(balanced, fenceBanned);
        Assert.Contains(
            fenceReasons,
            static r => r.Contains("Fence", StringComparison.Ordinal)
                && !r.Contains("EconomyFeature", StringComparison.Ordinal));

        // Booted disabled -> enabled requires restart to hydrate catalog & attach hooks
        Assert.NotEmpty(KeysInLootConfigService.GetPendingRestartReasons(disabled, balanced));
    }

    [Fact]
    public void KeyCatalog_GetKeysOrCuratedFallback_ShouldReturnCuratedKeysEvenBeforeHydration()
    {
        var snapshot = SptDatabaseLoader.LoadSyntheticFixture();
        var env = snapshot.CreateFreshEnvironment();
        var configProvider = new ConfigProvider(ConfigLoader.Resolve(new KeysInLootConfig()), AppContext.BaseDirectory);
        var catalog = new KeyCatalog(
            configProvider,
            env.TemplateTable,
            new ItemFilterService(env.ItemConfig),
            env.QuestConfig,
            TestLoggerProxy.Create<KeyCatalog>());

        Assert.False(catalog.IsHydrated);
        Assert.Empty(catalog.Keys);

        IReadOnlyList<KeyDescriptor> fallback = catalog.GetKeysOrCuratedFallback();
        Assert.NotEmpty(fallback);
        Assert.Contains(fallback, k => k.Id == Dorm314MarkedKeyId);
    }

    [Fact]
    public async Task LiveConfigSwap_ShouldApplyOnNextRaidContainerLootTransformAndLazilyActivateDebugReceiptsOnce()
    {
        var snapshot = SptDatabaseLoader.LoadSyntheticFixture();
        var ctx = await ContainerLootSimulator.ExecuteModInMemoryAsync(snapshot, "Balanced");

        // Confirm Dorm 314 has a positive weight in Standard Jacket on Balanced
        var beforeLoot = ctx.Environment.LocationTable.GetDictionary()["bigmap"].StaticLoot!.Value!;
        var beforeJacket = beforeLoot[BalanceConstants.StandardJacketTemplateId];
        Assert.Contains(beforeJacket.ItemDistribution!, d => d.Tpl == Dorm314MarkedKeyId && d.RelativeProbability > 0f);

        // Atomically exclude Dorm 314 via UpdateSettings without re-registering any transformer
        ResolvedSettings updated = ConfigLoader.Resolve(new KeysInLootConfig
        {
            Enabled = true,
            Preset = "Balanced",
            ExcludedKeys = [Dorm314MarkedKeyId.ToString()]
        });
        ctx.ConfigProvider.UpdateSettings(updated);

        // Next raid transform immediately excludes Dorm 314
        var afterLoot = ctx.Environment.LocationTable.GetDictionary()["bigmap"].StaticLoot!.Value!;
        var afterJacket = afterLoot[BalanceConstants.StandardJacketTemplateId];
        Assert.DoesNotContain(afterJacket.ItemDistribution!, d => d.Tpl == Dorm314MarkedKeyId);

        // Verify lazy debugLogs activation via KeysInLootConfigService initializes RaidLootReceiptFeature once safely
        string tempDir = CreateTempModDirectory();
        try
        {
            File.WriteAllText(
                System.IO.Path.Combine(tempDir, ConfigLoader.BaseConfigFileName),
                ConfigLoader.ReadEmbeddedDefaultConfig(),
                new UTF8Encoding(false));

            var configLogger = TestLoggerProxy.Create<ConfigProvider>();
            var liveProvider = new ConfigProvider(ConfigLoader.Load(tempDir, configLogger), tempDir);
            var receipt = new RaidLootReceiptFeature(
                liveProvider,
                ctx.KeyCatalog,
                ctx.Environment.TemplateTable,
                ctx.Environment.LocationTable,
                ctx.Environment.LocationConfig,
                new ItemFilterService(ctx.Environment.ItemConfig),
                TestLoggerProxy.Create<RaidLootReceiptFeature>());

            Assert.False(receipt.IsInitialized);
            var service = new KeysInLootConfigService(liveProvider, receipt, configLogger);

            KeysInLootConfig enableDebug = service.CreateRuntimeRawSnapshot();
            enableDebug.DebugLogs = true;
            service.SaveAndApply(enableDebug, includeCustomBlock: false);
            Assert.True(receipt.IsInitialized);
            Assert.True(receipt.IsActive);

            // Turning debugLogs back off deactivates immediately without needing a restart
            enableDebug.DebugLogs = false;
            service.SaveAndApply(enableDebug, includeCustomBlock: false);
            Assert.False(receipt.IsActive);
        }
        finally
        {
            RaidLootReceiptFeature.ResetGlobalPatchForTest();
            CleanupTempDirectory(tempDir);
        }
    }

    private static JsonObject ParseJsoncObject(string jsonc) =>
        Assert.IsType<JsonObject>(JsonNode.Parse(
            jsonc,
            nodeOptions: null,
            new JsonDocumentOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            }));

    private static void AssertNotKeysInLootDomainType(Type ownerType, Type memberType, string memberName)
    {
        string? ns = memberType.Namespace;
        Assert.False(
            ns != null && (ns.StartsWith("KeysInLoot.Core", StringComparison.Ordinal) || ns.StartsWith("KeysInLoot.Features", StringComparison.Ordinal)),
            $"Reusable shell type '{ownerType.Name}.{memberName}' must stay decoupled from KeysInLoot domain type '{memberType.FullName}'.");

        if (memberType.IsGenericType)
        {
            foreach (Type arg in memberType.GetGenericArguments())
            {
                AssertNotKeysInLootDomainType(ownerType, arg, memberName);
            }
        }
    }

    private static string CreateTempModDirectory()
    {
        string path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"KeysInLoot_SicTest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void CleanupTempDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // Ignore transient test-cleanup locks
        }
    }
}
