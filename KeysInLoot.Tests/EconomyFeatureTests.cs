using KeysInLoot.Core;
using KeysInLoot.Features;
using KeysInLoot.Tests.Simulation;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Services.Items;

namespace KeysInLoot.Tests;

public sealed class EconomyFeatureTests
{
    private static readonly MongoId TherapistId = new("54cb57776803fa99248b456e");
    private static readonly MongoId LabsAccessCardId = new("5c94bbff86f7747ee735c08f");
    private static readonly MongoId Dorm314MarkedKeyId = new("5780cf7f2459777de4559322");
    private static readonly MongoId GpuTemplateId = new("57347ca924597744596b4e71");

    [Theory]
    [InlineData("Hardcore")]
    [InlineData("Balanced")]
    [InlineData("Casual")]
    [InlineData("Maniac")]
    [InlineData("Custom")]
    public async Task PresetsAndCustomDefault_ShouldPerformZeroFleaFenceOrPriceMutationsByDefault(string preset)
    {
        var snapshot = SptDatabaseLoader.LoadSyntheticFixture();
        var baselineEnv = snapshot.CreateFreshEnvironment();
        var baselineHandbook = baselineEnv.TemplateTable.Handbook.Items
            .Where(h => h.Price.HasValue)
            .ToDictionary(h => h.Id, h => h.Price!.Value);
        var baselinePrices = new Dictionary<MongoId, double>(baselineEnv.TemplateTable.Prices);
        var baselineFenceSet = new HashSet<MongoId>(baselineEnv.TraderConfig.Fence!.Blacklist!);

        var ctx = await ContainerLootSimulator.ExecuteModInMemoryAsync(snapshot, preset);

        Assert.Equal(217, ctx.KeyCatalog.Keys.Count);
        Assert.Empty(ctx.Environment.RagfairConfig.Dynamic.Blacklist.Custom);
        Assert.Equal(baselineFenceSet.Count, ctx.Environment.TraderConfig.Fence!.Blacklist!.Count);
        Assert.True(baselineFenceSet.SetEquals(ctx.Environment.TraderConfig.Fence.Blacklist));

        foreach (KeyDescriptor key in ctx.KeyCatalog.Keys)
        {
            Assert.True(
                ctx.Environment.TemplateTable.Items[key.Id].Properties!.CanSellOnRagfair == true,
                $"Catalog key '{key.Name}' ({key.Id}) should keep CanSellOnRagfair == true by default.");
        }

        foreach (HandbookItem hb in ctx.Environment.TemplateTable.Handbook.Items)
        {
            if (hb.Price.HasValue && baselineHandbook.TryGetValue(hb.Id, out double orig))
            {
                Assert.Equal(orig, hb.Price.Value);
            }
        }

        foreach (var (id, origPrice) in baselinePrices)
        {
            Assert.Equal(origPrice, ctx.Environment.TemplateTable.Prices[id]);
        }

        Assert.Equal(166_500.0, FindTherapistCashLabsCardPrice(ctx.Environment));
        VerifyAllTraderBartersUntouched(baselineEnv, ctx.Environment);
    }

    [Fact]
    public async Task BanKeysFromFlea_WhenOptedIn_ShouldBlacklistAllCatalogedKeysAndSetCanSellOnRagfairFalse_WithoutTouchingFenceNonKeysOrPrices()
    {
        var snapshot = SptDatabaseLoader.LoadSyntheticFixture();
        var baselineEnv = snapshot.CreateFreshEnvironment();
        var baselineHandbook = baselineEnv.TemplateTable.Handbook.Items
            .Where(h => h.Price.HasValue)
            .ToDictionary(h => h.Id, h => h.Price!.Value);
        var baselinePrices = new Dictionary<MongoId, double>(baselineEnv.TemplateTable.Prices);
        int baselineFenceCount = baselineEnv.TraderConfig.Fence!.Blacklist!.Count;

        var ctx = await ContainerLootSimulator.ExecuteModInMemoryAsync(
            snapshot,
            "Balanced",
            cfg => cfg.BanKeysFromFlea = true);

        Assert.Equal(217, ctx.KeyCatalog.Keys.Count);
        HashSet<MongoId> customFleaBlacklist = ctx.Environment.RagfairConfig.Dynamic.Blacklist.Custom;
        Assert.Equal(217, customFleaBlacklist.Count);

        foreach (KeyDescriptor key in ctx.KeyCatalog.Keys)
        {
            Assert.Contains(key.Id, customFleaBlacklist);
            Assert.Equal(false, ctx.Environment.TemplateTable.Items[key.Id].Properties!.CanSellOnRagfair);
        }

        // Non-key items remain completely untouched on Flea
        foreach (MongoId nonKeyId in new[] { GpuTemplateId, BalanceConstants.StandardJacketTemplateId, BalanceConstants.RoubleTemplateId })
        {
            Assert.DoesNotContain(nonKeyId, customFleaBlacklist);
            Assert.Equal(true, ctx.Environment.TemplateTable.Items[nonKeyId].Properties!.CanSellOnRagfair);
        }

        // Fence, Handbook, Flea price table, and Trader assorts remain completely untouched
        Assert.Equal(baselineFenceCount, ctx.Environment.TraderConfig.Fence!.Blacklist!.Count);
        Assert.Equal(
            baselineHandbook[LabsAccessCardId],
            ctx.Environment.TemplateTable.Handbook.Items.First(h => h.Id == LabsAccessCardId).Price!.Value);
        Assert.Equal(baselinePrices[LabsAccessCardId], ctx.Environment.TemplateTable.Prices[LabsAccessCardId]);
        Assert.Equal(166_500.0, FindTherapistCashLabsCardPrice(ctx.Environment));
        VerifyAllTraderBartersUntouched(baselineEnv, ctx.Environment);
    }

    [Fact]
    public async Task BanKeysFromFence_WhenOptedIn_ShouldBlacklistAllCatalogedKeys_WithoutBlockingFlea()
    {
        var snapshot = SptDatabaseLoader.LoadSyntheticFixture();
        var ctx = await ContainerLootSimulator.ExecuteModInMemoryAsync(
            snapshot,
            "Hardcore",
            cfg => cfg.BanKeysFromFence = true);

        Assert.Equal(217, ctx.KeyCatalog.Keys.Count);
        Assert.Empty(ctx.Environment.RagfairConfig.Dynamic.Blacklist.Custom);

        foreach (KeyDescriptor key in ctx.KeyCatalog.Keys)
        {
            Assert.Contains(key.Id, ctx.Environment.TraderConfig.Fence!.Blacklist!);
            Assert.Equal(true, ctx.Environment.TemplateTable.Items[key.Id].Properties!.CanSellOnRagfair);
        }
    }

    [Fact]
    public async Task EconomyFeature_EarlyAndPostLoad_ShouldSyncLateLoadedKeys_InitializeNullSets_RestoreOverwrittenFlags_AndRemainIdempotent()
    {
        var snapshot = SptDatabaseLoader.LoadSyntheticFixture();
        var env = snapshot.CreateFreshEnvironment();

        // Simulate null Custom / Fence.Blacklist sets prior to EarlyPlugin to verify null-coalescing initialization
        env.RagfairConfig.Dynamic.Blacklist.Custom = null!;
        env.TraderConfig.Fence!.Blacklist = null!;

        var configProvider = new ConfigProvider(
            ConfigLoader.Resolve(new KeysInLootConfig
            {
                Preset = "Balanced",
                BanKeysFromFlea = true,
                BanKeysFromFence = true
            }),
            AppContext.BaseDirectory);

        var keyCatalog = new KeyCatalog(
            configProvider,
            env.TemplateTable,
            new ItemFilterService(env.ItemConfig),
            TestLoggerProxy.Create<KeyCatalog>());

        var (econLogger, econRecorder) = TestLoggerProxy.CreateRecording<EconomyFeature>();
        var econ = new EconomyFeature(
            configProvider,
            keyCatalog,
            env.TemplateTable,
            env.TraderConfig,
            env.RagfairConfig,
            econLogger);
        var grid = new ContainerGridFeature(
            configProvider,
            env.TemplateTable,
            TestLoggerProxy.Create<ContainerGridFeature>());

        var earlyPlugin = new KeysInLootEarlyPlugin(
            configProvider,
            keyCatalog,
            [econ, grid],
            TestLoggerProxy.Create<KeysInLootEarlyPlugin>());

        // 1. EarlyPlugin (499,900): blacklists all 217 curated keys on Flea & Fence
        await earlyPlugin.OnLoadAsync(CancellationToken.None);

        Assert.Equal(217, keyCatalog.Keys.Count);
        Assert.NotNull(env.RagfairConfig.Dynamic.Blacklist.Custom);
        Assert.NotNull(env.TraderConfig.Fence.Blacklist);
        Assert.Equal(217, env.RagfairConfig.Dynamic.Blacklist.Custom.Count);
        Assert.Equal(217, env.TraderConfig.Fence.Blacklist.Count);
        Assert.Equal(false, env.TemplateTable.Items[Dorm314MarkedKeyId].Properties!.CanSellOnRagfair);
        Assert.Equal(false, env.TemplateTable.Items[LabsAccessCardId].Properties!.CanSellOnRagfair);
        Assert.Contains(econRecorder.Entries, e => e.Level == "Info" && e.Message.Contains("Blacklisted 217 cataloged keys/keycards on the Flea Market", StringComparison.Ordinal));
        Assert.Contains(econRecorder.Entries, e => e.Level == "Info" && e.Message.Contains("Added 217 cataloged keys/keycards to Fence blacklist", StringComparison.Ordinal));

        // 2. Mid-load (500,000..999,999): register 2 late modded keys, 1 excluded 1-RUB puzzle key, and reset Dorm314 CanSellOnRagfair = true
        var lateMechanicalKeyId = new MongoId("f11111111111111111111111");
        var lateKeycardId = new MongoId("f22222222222222222222222");
        var excludedPuzzleKeyId = new MongoId("f33333333333333333333333");

        SptDatabaseLoader.RegisterModdedKeyTemplate(
            env.TemplateTable,
            lateMechanicalKeyId,
            BalanceConstants.KeyMechanicalBaseclassId,
            handbookPrice: 95_000.0,
            rarityPvE: "Rare",
            maxUses: 25,
            name: "LateMechanicalKey");
        SptDatabaseLoader.RegisterModdedKeyTemplate(
            env.TemplateTable,
            lateKeycardId,
            BalanceConstants.KeycardBaseclassId,
            handbookPrice: 700_000.0,
            rarityPvE: "Superrare",
            maxUses: 10,
            name: "LateUltraRareKeycard");
        SptDatabaseLoader.RegisterModdedKeyTemplate(
            env.TemplateTable,
            excludedPuzzleKeyId,
            BalanceConstants.KeyMechanicalBaseclassId,
            handbookPrice: 1.0,
            rarityPvE: "Common",
            maxUses: 1,
            name: "ExcludedOneRoublePuzzleKey");

        Assert.Equal(true, env.TemplateTable.Items[lateMechanicalKeyId].Properties!.CanSellOnRagfair);
        Assert.Equal(true, env.TemplateTable.Items[lateKeycardId].Properties!.CanSellOnRagfair);
        env.TemplateTable.Items[Dorm314MarkedKeyId].Properties!.CanSellOnRagfair = true;

        var latePlugin = new KeysInLootLatePlugin(
            configProvider,
            keyCatalog,
            env.LocationTable,
            env.LocationConfig,
            [grid, econ],
            [],
            TestLoggerProxy.Create<KeysInLootLatePlugin>());

        // 3. LatePlugin (1,000,000): re-hydrates catalog (retaining all 217 early keys + 2 late keys) and reconciles Flea & Fence
        await latePlugin.OnLoadAsync(CancellationToken.None);

        Assert.Equal(219, keyCatalog.Keys.Count);
        Assert.Equal(219, env.RagfairConfig.Dynamic.Blacklist.Custom.Count);
        Assert.Equal(219, env.TraderConfig.Fence.Blacklist.Count);

        Assert.Contains(lateMechanicalKeyId, env.RagfairConfig.Dynamic.Blacklist.Custom);
        Assert.Contains(lateKeycardId, env.RagfairConfig.Dynamic.Blacklist.Custom);
        Assert.Contains(lateMechanicalKeyId, env.TraderConfig.Fence.Blacklist);
        Assert.Contains(lateKeycardId, env.TraderConfig.Fence.Blacklist);
        Assert.Equal(false, env.TemplateTable.Items[lateMechanicalKeyId].Properties!.CanSellOnRagfair);
        Assert.Equal(false, env.TemplateTable.Items[lateKeycardId].Properties!.CanSellOnRagfair);
        Assert.Equal(false, env.TemplateTable.Items[Dorm314MarkedKeyId].Properties!.CanSellOnRagfair);

        // Excluded <= 1 RUB puzzle key is neither cataloged nor banned
        Assert.False(keyCatalog.ById.ContainsKey(excludedPuzzleKeyId));
        Assert.DoesNotContain(excludedPuzzleKeyId, env.RagfairConfig.Dynamic.Blacklist.Custom);
        Assert.DoesNotContain(excludedPuzzleKeyId, env.TraderConfig.Fence.Blacklist);
        Assert.Equal(true, env.TemplateTable.Items[excludedPuzzleKeyId].Properties!.CanSellOnRagfair);

        // PostLoad logs exact delta counts (3 Flea updates: 2 late keys + 1 restored Dorm314 flag; 2 Fence additions)
        Assert.Contains(econRecorder.Entries, e => e.Level == "Info" && e.Message.Contains("Blacklisted 3 late-loaded key(s) on the Flea Market at PostLoad.", StringComparison.Ordinal));
        Assert.Contains(econRecorder.Entries, e => e.Level == "Info" && e.Message.Contains("Added 2 late-loaded key(s) to Fence blacklist at PostLoad.", StringComparison.Ordinal));

        // 4. Repeat PostLoad reconciliation is completely idempotent (zero new mutations or log messages)
        int logCountBeforeRepeat = econRecorder.Entries.Count;
        econ.OnPostLoad();
        Assert.Equal(logCountBeforeRepeat, econRecorder.Entries.Count);
        Assert.Equal(219, env.RagfairConfig.Dynamic.Blacklist.Custom.Count);
        Assert.Equal(219, env.TraderConfig.Fence.Blacklist.Count);
    }

    [Fact]
    public async Task EconomyFeature_WhenDisabled_ShouldPerformZeroMutationsEvenWhenBothBansOptedIn()
    {
        var snapshot = SptDatabaseLoader.LoadSyntheticFixture();
        var baselineEnv = snapshot.CreateFreshEnvironment();
        int baselineFenceCount = baselineEnv.TraderConfig.Fence!.Blacklist!.Count;

        var ctx = await ContainerLootSimulator.ExecuteModInMemoryAsync(
            snapshot,
            "Balanced",
            cfg =>
            {
                cfg.Enabled = false;
                cfg.BanKeysFromFlea = true;
                cfg.BanKeysFromFence = true;
            });

        // Also invoke EconomyFeature directly to verify internal enabled guard in isolation
        ctx.EconomyFeature.Apply();
        ctx.EconomyFeature.OnPostLoad();

        Assert.Empty(ctx.Environment.RagfairConfig.Dynamic.Blacklist.Custom);
        Assert.Equal(baselineFenceCount, ctx.Environment.TraderConfig.Fence!.Blacklist!.Count);
        Assert.Equal(true, ctx.Environment.TemplateTable.Items[LabsAccessCardId].Properties!.CanSellOnRagfair);
        Assert.Equal(true, ctx.Environment.TemplateTable.Items[Dorm314MarkedKeyId].Properties!.CanSellOnRagfair);
    }

    private static double FindTherapistCashLabsCardPrice(InMemorySptEnvironment env)
    {
        TraderAssort assort = env.TradersTable[TherapistId].Assort;
        foreach (Item item in assort.Items)
        {
            if (item.Template == LabsAccessCardId
                && assort.BarterScheme.TryGetValue(item.Id, out var groups)
                && groups.Count == 1
                && groups[0].Count == 1
                && groups[0][0].Template == BalanceConstants.RoubleTemplateId)
            {
                return groups[0][0].Count!.Value;
            }
        }

        throw new InvalidOperationException("Therapist cash Labs access keycard offer not found in fixture.");
    }

    private static void VerifyAllTraderBartersUntouched(InMemorySptEnvironment baseline, InMemorySptEnvironment actual)
    {
        int checkedEntries = 0;
        foreach (var (traderId, baseTrader) in baseline.TradersTable)
        {
            TraderAssort actAssort = actual.TradersTable[traderId].Assort;
            foreach (var (assortId, baseGroups) in baseTrader.Assort.BarterScheme)
            {
                var actGroups = actAssort.BarterScheme[assortId];
                for (int gi = 0; gi < baseGroups.Count; gi++)
                {
                    for (int bi = 0; bi < baseGroups[gi].Count; bi++)
                    {
                        Assert.Equal(baseGroups[gi][bi].Count, actGroups[gi][bi].Count);
                        checkedEntries++;
                    }
                }
            }
        }

        Assert.True(checkedEntries > 0);
    }
}
