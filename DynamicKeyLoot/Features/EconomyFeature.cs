using DynamicKeyLoot.Core;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Spt.Config;
using SPTarkov.Server.Core.Models.Spt.Tables;

namespace DynamicKeyLoot.Features;

/// <summary>
/// Manages opt-in Flea Market (<c>banKeysFromFlea</c>) and Fence shop (<c>banKeysFromFence</c>) key blacklisting
/// during <c>EarlyPlugin</c> (<c>499,900</c>) and <c>PostLoad</c> (<c>1,000,000</c>).
/// <para>
/// Out of the box (<c>banKeysFromFlea == false</c>, <c>banKeysFromFence == false</c>), this feature performs
/// <b>zero</b> database or config mutations—leaving Handbook, Flea, Trader, Fence, and Cultist Circle behavior untouched.
/// </para>
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class EconomyFeature : IStartupFeature, IPostLoadFeature
{
    private readonly IConfigProvider _configProvider;
    private readonly IKeyCatalog _keyCatalog;
    private readonly TemplateTable _templateTable;
    private readonly TraderConfig _traderConfig;
    private readonly RagfairConfig _ragfairConfig;
    private readonly ISptLogger<EconomyFeature> _logger;

    public int Order => BalanceConstants.EconomyFeatureOrder;
    public int PostLoadOrder => BalanceConstants.EconomyPostLoadOrder;

    public EconomyFeature(
        IConfigProvider configProvider,
        IKeyCatalog keyCatalog,
        TemplateTable templateTable,
        TraderConfig traderConfig,
        RagfairConfig ragfairConfig,
        ISptLogger<EconomyFeature> logger)
    {
        _configProvider = configProvider;
        _keyCatalog = keyCatalog;
        _templateTable = templateTable;
        _traderConfig = traderConfig;
        _ragfairConfig = ragfairConfig;
        _logger = logger;
    }

    public void Apply() => ApplyBlacklists(isPostLoad: false);

    public void OnPostLoad() => ApplyBlacklists(isPostLoad: true);

    private void ApplyBlacklists(bool isPostLoad)
    {
        ResolvedSettings settings = _configProvider.Settings;
        if (!settings.Enabled)
        {
            return;
        }

        if (settings.Economy.BanKeysFromFlea)
        {
            SyncFleaBlacklist(isPostLoad);
        }

        if (settings.Economy.BanKeysFromFence)
        {
            SyncFenceBlacklist(isPostLoad);
        }
    }

    private void SyncFleaBlacklist(bool isPostLoad)
    {
        RagfairBlacklist? ragfairBlacklist = _ragfairConfig.Dynamic?.Blacklist;
        HashSet<MongoId>? customFleaBlacklist = null;
        if (ragfairBlacklist != null)
        {
            ragfairBlacklist.Custom ??= [];
            customFleaBlacklist = ragfairBlacklist.Custom;
        }

        Dictionary<MongoId, TemplateItem>? items = _templateTable.Items;
        int updated = 0;

        foreach (KeyDescriptor key in _keyCatalog.Keys)
        {
            bool changed = false;
            if (customFleaBlacklist != null && customFleaBlacklist.Add(key.Id))
            {
                changed = true;
            }

            if (items != null
                && items.TryGetValue(key.Id, out TemplateItem? tpl)
                && tpl?.Properties != null
                && tpl.Properties.CanSellOnRagfair != false)
            {
                tpl.Properties.CanSellOnRagfair = false;
                changed = true;
            }

            if (changed)
            {
                updated++;
            }
        }

        if (!isPostLoad)
        {
            _logger.Info($"[DynamicKeyLoot] Blacklisted {updated} cataloged keys/keycards on the Flea Market (banKeysFromFlea: true).");
        }
        else if (updated > 0)
        {
            _logger.Info($"[DynamicKeyLoot] Blacklisted {updated} late-loaded key(s) on the Flea Market at PostLoad.");
        }
    }

    private void SyncFenceBlacklist(bool isPostLoad)
    {
        FenceConfig? fence = _traderConfig.Fence;
        if (fence == null)
        {
            return;
        }

        fence.Blacklist ??= [];
        HashSet<MongoId> fenceBlacklist = fence.Blacklist;

        int total = _keyCatalog.Keys.Count;
        int added = 0;
        foreach (KeyDescriptor key in _keyCatalog.Keys)
        {
            if (fenceBlacklist.Add(key.Id))
            {
                added++;
            }
        }

        if (!isPostLoad)
        {
            int alreadyBlocked = Math.Max(0, total - added);
            _logger.Info(
                $"[DynamicKeyLoot] Added {added} cataloged keys/keycards to Fence blacklist ({total} cataloged total, {alreadyBlocked} already blocked; banKeysFromFence: true).");
        }
        else if (added > 0)
        {
            _logger.Info($"[DynamicKeyLoot] Added {added} late-loaded key(s) to Fence blacklist at PostLoad.");
        }
    }
}
