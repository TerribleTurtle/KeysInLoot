using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using KeysInLoot.Core;
using KeysInLoot.Features;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Generators.Loot;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Spt.Config;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Services.Items;

namespace KeysInLoot.Diagnostics;

/// <summary>
/// Conditional pre-raid diagnostic receipt service (<c>debugLogs: true</c>).
/// Applies zero Harmony patches and zero <c>LazyLoad</c> observers when <c>!Enabled || !DebugLogs</c>,
/// and isolates all <c>HarmonyLib</c> references inside non-inlined helpers so <c>0Harmony.dll</c> is never
/// loaded by the JIT on standard servers.
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed partial class RaidLootReceiptFeature(
    IConfigProvider configProvider,
    IKeyCatalog keyCatalog,
    TemplateTable templateTable,
    LocationTable locationTable,
    LocationConfig locationConfig,
    ItemFilterService itemFilterService,
    ISptLogger<RaidLootReceiptFeature> logger)
{
    internal const string HarmonyPatchId = "com.musicmaniac.keysinloot.receipt";
    private const int MaxDetailedSpawnedKeys = 12;
    private const int MaxReceiptLines = 25;

    private static readonly Lock PatchSync = new();
    private static readonly ConditionalWeakTable<LocationTable, RaidLootReceiptFeature> FeaturesByLocationTable = new();
    private static FieldInfo? s_generatorLocationTableField;
    private static RaidLootReceiptFeature? s_latestFeature;
    private static bool s_isPatched;

    private readonly ActiveQuestBoostFeature _questBoostEvaluator = new();
    private readonly HomeMapAffinityFeature _homeMapEvaluator = new();
    private readonly OwnedKeyDampeningFeature _ownedDampeningEvaluator = new(templateTable);
    private readonly WishlistKeyBoostFeature _wishlistBoostEvaluator = new(keyCatalog);
    private readonly QuestBadLuckFeature _badLuckEvaluator = new();

    private volatile bool _isInitialized;
    private bool _observersRegistered;

    public bool IsInitialized => _isInitialized;

    internal bool IsActive =>
        _isInitialized && configProvider.Settings is { Enabled: true, DebugLogs: true };

    public void Initialize()
    {
        ResolvedSettings settings = configProvider.Settings;
        if (!settings.Enabled || !settings.DebugLogs || _isInitialized)
        {
            return;
        }

        lock (PatchSync)
        {
            if (_isInitialized)
            {
                return;
            }

            if (!_observersRegistered)
            {
                RegisterStaticContainerObservers();
                _observersRegistered = true;
            }

            FeaturesByLocationTable.AddOrUpdate(locationTable, this);
            Volatile.Write(ref s_latestFeature, this);
            EnsureGeneratorFieldCached();
            bool patched = HarmonyReceiptBridge.EnsurePatched(logger);
            if (patched)
            {
                Volatile.Write(ref s_isPatched, true);
                _isInitialized = true;
            }
        }
    }

    internal static void ResetGlobalPatchForTest()
    {
        lock (PatchSync)
        {
            Volatile.Write(ref s_latestFeature, null);
            if (Volatile.Read(ref s_isPatched))
            {
                HarmonyReceiptBridge.UnpatchAllForTest();
                Volatile.Write(ref s_isPatched, false);
            }
        }
    }

    private void RegisterStaticContainerObservers()
    {
        Dictionary<string, Location>? locations = locationTable?.GetDictionary();
        if (locations == null)
        {
            return;
        }

        foreach (var (mapKey, loc) in locations)
        {
            if (loc?.StaticContainers == null
                || MapSlugResolver.IsNonExtractiveLocation(loc, loc.Base?.Id, mapKey))
            {
                continue;
            }

            try
            {
                loc.StaticContainers.AddTransformer(sc =>
                {
                    try
                    {
                        if (sc != null && RaidReceiptContext.Current is { } ctx)
                        {
                            ctx.RecordStaticContainers(sc);
                        }
                    }
                    catch (Exception ex)
                    {
                        logger.Warning($"[KeysInLoot] Diagnostic StaticContainers observer error on '{mapKey}': {ex.Message}");
                    }

                    return sc;
                });
            }
            catch (Exception ex)
            {
                logger.Warning($"[KeysInLoot] Failed registering diagnostic StaticContainers observer on '{mapKey}': {ex.Message}");
            }
        }
    }

    private static void EnsureGeneratorFieldCached()
    {
        s_generatorLocationTableField ??= typeof(LocationLootGenerator)
            .GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            .FirstOrDefault(static f => f.FieldType == typeof(LocationTable));
    }

    private static RaidLootReceiptFeature? TryResolveActiveFeature(LocationLootGenerator? instance)
    {
        if (instance != null && s_generatorLocationTableField?.GetValue(instance) is LocationTable table)
        {
            return FeaturesByLocationTable.TryGetValue(table, out RaidLootReceiptFeature? mapped) && mapped.IsActive
                ? mapped
                : null;
        }

        RaidLootReceiptFeature? fallback = Volatile.Read(ref s_latestFeature);
        return fallback is { IsActive: true } ? fallback : null;
    }

    private static void PatchPrefix(
        LocationLootGenerator __instance,
        string locationId,
        out (RaidLootReceiptFeature? Feature, bool Pushed) __state)
    {
        __state = default;
        try
        {
            if (string.IsNullOrWhiteSpace(locationId)
                || string.Equals(locationId, "hideout", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            RaidLootReceiptFeature? feature = TryResolveActiveFeature(__instance);
            if (feature == null || feature.IsNonExtractiveLocationId(locationId))
            {
                return;
            }

            RaidReceiptContext.Push(locationId);
            __state = (feature, true);
        }
        catch (Exception ex)
        {
            Volatile.Read(ref s_latestFeature)?.LogDiagnosticWarning($"Receipt prefix failed for '{locationId}': {ex.Message}");
        }
    }

    private static void PatchPostfix(
        string locationId,
        List<SpawnpointTemplate>? __result,
        (RaidLootReceiptFeature? Feature, bool Pushed) __state)
    {
        if (!__state.Pushed || __state.Feature is not { } feature || __result == null)
        {
            return;
        }

        try
        {
            RaidReceiptContext? ctx = RaidReceiptContext.Current;
            if (ctx != null)
            {
                feature.EmitReceipt(locationId, ctx, __result);
            }
        }
        catch (Exception ex)
        {
            feature.LogDiagnosticWarning($"Receipt postfix failed for '{locationId}': {ex.Message}");
        }
    }

    private static void PatchFinalizer((RaidLootReceiptFeature? Feature, bool Pushed) __state)
    {
        if (!__state.Pushed)
        {
            return;
        }

        try
        {
            RaidReceiptContext.Pop();
        }
        catch
        {
            // Never throw from a void Harmony finalizer.
        }
    }

    private void LogDiagnosticWarning(string detail) =>
        logger.Warning($"[KeysInLoot] {detail}");

    private void EmitReceipt(string locationId, RaidReceiptContext ctx, List<SpawnpointTemplate> spawned)
    {
        ResolvedSettings settings = configProvider.Settings;
        if (!settings.Enabled || !settings.DebugLogs)
        {
            return;
        }

        string resolvedMapId = ctx.ResolvedMapId
                               ?? ResolveMapIdWithoutLazyLoad(locationId);
        string? fallbackMapKey = ctx.FallbackMapKey ?? locationId;
        RaidSnapshot snapshot = ctx.ContainerSnapshot
                                ?? ctx.LooseSnapshot
                                ?? RaidSnapshot.Empty(resolvedMapId);

        string receipt = BuildReceiptMessage(locationId, resolvedMapId, fallbackMapKey, settings, snapshot, ctx, spawned);
        logger.Info(receipt);
    }

    internal sealed class SpawnedKeyTally(MongoId templateId, string name, KeyDescriptor? descriptor)
    {
        public MongoId TemplateId { get; } = templateId;
        public string Name { get; } = name;
        public KeyDescriptor? Descriptor { get; } = descriptor;
        public int TotalCount { get; private set; }
        public int ContainerCount { get; private set; }
        public int LooseCount { get; private set; }
        public Dictionary<string, int> Sources { get; } = new(StringComparer.Ordinal);

        public void Add(string sourceLabel, bool isLoose)
        {
            TotalCount++;
            if (isLoose)
            {
                LooseCount++;
            }
            else
            {
                ContainerCount++;
            }

            Sources[sourceLabel] = Sources.GetValueOrDefault(sourceLabel) + 1;
        }
    }

    /// <summary>
    /// Isolated non-inlined Harmony bridge. None of its methods are JIT-compiled unless
    /// <c>enabled: true</c> and <c>debugLogs: true</c>.
    /// </summary>
    private static class HarmonyReceiptBridge
    {
        private static Harmony? s_harmony;

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static bool EnsurePatched(ISptLogger<RaidLootReceiptFeature> logger)
        {
            if (s_harmony != null)
            {
                return true;
            }

            MethodInfo? target = typeof(LocationLootGenerator).GetMethod(
                nameof(LocationLootGenerator.GenerateLocationLoot),
                BindingFlags.Public | BindingFlags.Instance,
                binder: null,
                types: [typeof(string)],
                modifiers: null);
            if (target == null)
            {
                logger.Warning("[KeysInLoot] Could not locate LocationLootGenerator.GenerateLocationLoot(string); diagnostic receipt patch skipped.");
                return false;
            }

            const BindingFlags StaticPrivate = BindingFlags.NonPublic | BindingFlags.Static;
            MethodInfo prefixMethod = typeof(RaidLootReceiptFeature).GetMethod(nameof(PatchPrefix), StaticPrivate)!;
            MethodInfo postfixMethod = typeof(RaidLootReceiptFeature).GetMethod(nameof(PatchPostfix), StaticPrivate)!;
            MethodInfo finalizerMethod = typeof(RaidLootReceiptFeature).GetMethod(nameof(PatchFinalizer), StaticPrivate)!;

            var prefix = new HarmonyMethod(prefixMethod) { priority = Priority.First };
            var postfix = new HarmonyMethod(postfixMethod) { priority = Priority.Last };
            var finalizer = new HarmonyMethod(finalizerMethod);

            var harmony = new Harmony(HarmonyPatchId);
            harmony.Patch(target, prefix: prefix, postfix: postfix, finalizer: finalizer);
            s_harmony = harmony;
            return true;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void UnpatchAllForTest()
        {
            if (s_harmony is { } active)
            {
                s_harmony = null;
                active.UnpatchSelf();
            }
        }
    }
}

/// <summary>
/// Late diagnostic startup plugin (<c>TypePriority = int.MaxValue</c>) that returns immediately with zero
/// side effects unless both <c>enabled: true</c> and <c>debugLogs: true</c>.
/// </summary>
[Injectable(TypePriority = int.MaxValue)]
public sealed class KeysInLootDiagnosticPlugin(
    IConfigProvider configProvider,
    RaidLootReceiptFeature receiptFeature,
    ISptLogger<KeysInLootDiagnosticPlugin> logger) : IOnLoad
{
    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            ResolvedSettings settings = configProvider.Settings;
            if (!settings.Enabled || !settings.DebugLogs)
            {
                return Task.CompletedTask;
            }

            receiptFeature.Initialize();
        }
        catch (Exception ex)
        {
            logger.Error($"[KeysInLoot] Unhandled error initializing diagnostic receipt plugin: {ex}");
        }

        return Task.CompletedTask;
    }
}
