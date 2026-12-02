using DynamicKeyLoot.Core;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;

namespace DynamicKeyLoot.Features;

/// <summary>
/// Startup feature executed deterministically during <c>DynamicKeyLootEarlyPlugin</c> (<c>499,900</c>),
/// immediately after <see cref="IKeyCatalog.Hydrate"/> and right before <c>HandbookCallbacks</c> (<c>500,000</c>).
/// </summary>
public interface IStartupFeature
{
    int Order { get; }
    void Apply();
}

/// <summary>
/// Late post-load feature executed during <c>DynamicKeyLootLatePlugin</c> (<c>1,000,000</c>),
/// after <see cref="IKeyCatalog.Hydrate"/> re-hydrates late-loaded keys and before map transformers register.
/// </summary>
public interface IPostLoadFeature
{
    int PostLoadOrder { get; }
    void OnPostLoad();
}

/// <summary>
/// Provides pre-mod vanilla and post-load effective <c>CellsH * CellsV</c> container grid areas.
/// </summary>
public interface IContainerGridProvider
{
    int GetVanillaGridArea(MongoId containerId);
    int GetPostGridArea(MongoId containerId);
}

/// <summary>
/// Per-location feature registered during <c>DynamicKeyLootLatePlugin</c> (<c>1,000,000</c>),
/// attaching raid-time <c>LazyLoad&lt;T&gt;.AddTransformer</c> callbacks to every discovered EFT &amp; modded map.
/// </summary>
public interface ILocationFeature
{
    int Order { get; }
    void Register(string mapId, Location location, string? fallbackMapKey = null);
}

/// <summary>
/// Composable key-weight rule evaluated by <see cref="WeightPipeline"/> across container and loose-loot pools.
/// </summary>
public interface IKeyWeightFeature
{
    WeightPhase Phase { get; }
    bool IsActive(LootTarget target, RaidSnapshot snapshot, ResolvedSettings settings);
    double Evaluate(KeyDescriptor key, LootTarget target, RaidSnapshot snapshot, ResolvedSettings settings);
}
