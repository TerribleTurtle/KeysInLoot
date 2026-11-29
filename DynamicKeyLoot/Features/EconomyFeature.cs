using DynamicKeyLoot.Core;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.Extensions;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.Ragfair;
using SPTarkov.Server.Core.Models.Spt.Config;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Services.Ragfair;

namespace DynamicKeyLoot.Features;

/// <summary>
/// Manages optional key price scaling and Fence shop blacklisting (<c>ADR-06</c>, <c>REQ-03</c>).
/// <para>
/// Out of the box (<c>fleaPriceMultiplier == 1.0</c>, <c>traderPriceMultiplier == 1.0</c>,
/// <c>banKeysFromFence == false</c>), this feature performs <b>zero</b> mutations to Handbook, Flea,
/// Traders, or Fence—preserving Hideout Cultist Circle <c>350k/400k RUB</c> thresholds, item-valuation tooltips,
/// and <c>LiveFleaPrices</c>.
/// </para>
/// </summary>
[Injectable(InjectionType.Singleton)]
public sealed class EconomyFeature : IStartupFeature
{
    private readonly IConfigProvider _configProvider;
    private readonly IKeyCatalog _keyCatalog;
    private readonly TemplateTable _templateTable;
    private readonly TradersTable _tradersTable;
    private readonly TraderConfig _traderConfig;
    private readonly RagfairConfig _ragfairConfig;
    private readonly RagfairOfferService? _ragfairOfferService;
    private readonly ISptLogger<EconomyFeature> _logger;

    private readonly HashSet<MongoId> _scaledTraderAssortIds = [];
    private readonly Dictionary<MongoId, double> _originalFleaPrices = [];
    private readonly Dictionary<MongoId, double> _earlyWrittenFleaPrices = [];
    private bool _earlyPassExecuted;
    private double _appliedEarlyFleaMult = BalanceConstants.NeutralMultiplier;
    private double _appliedEarlyTraderMult = BalanceConstants.NeutralMultiplier;

    public int Order => BalanceConstants.EconomyFeatureOrder;

    public EconomyFeature(
        IConfigProvider configProvider,
        IKeyCatalog keyCatalog,
        TemplateTable templateTable,
        TradersTable tradersTable,
        TraderConfig traderConfig,
        RagfairConfig ragfairConfig,
        ISptLogger<EconomyFeature> logger,
        RagfairOfferService? ragfairOfferService = null)
    {
        _configProvider = configProvider;
        _keyCatalog = keyCatalog;
        _templateTable = templateTable;
        _tradersTable = tradersTable;
        _traderConfig = traderConfig;
        _ragfairConfig = ragfairConfig;
        _ragfairOfferService = ragfairOfferService;
        _logger = logger;
    }

    public void Apply()
    {
        ResolvedSettings settings = _configProvider.Settings;
        if (!settings.Enabled)
        {
            return;
        }

        if (settings.BanKeysFromFence && _traderConfig.Fence?.Blacklist != null)
        {
            int added = 0;
            foreach (KeyDescriptor key in _keyCatalog.Keys)
            {
                if (_traderConfig.Fence.Blacklist.Add(key.Id))
                {
                    added++;
                }
            }

            _logger.Info($"[DynamicKeyLoot] Added {added} cataloged keys/keycards to Fence blacklist (banKeysFromFence: true).");
        }

        double fleaMult = settings.FleaPriceMultiplier;
        double traderMult = settings.TraderPriceMultiplier;

        if (IsIdentityMultiplier(fleaMult) && IsIdentityMultiplier(traderMult))
        {
            return;
        }

        _earlyPassExecuted = true;
        _appliedEarlyFleaMult = fleaMult;
        _appliedEarlyTraderMult = traderMult;
        _originalFleaPrices.Clear();
        _earlyWrittenFleaPrices.Clear();

        if (_templateTable.Prices != null)
        {
            foreach (MongoId id in _keyCatalog.ById.Keys)
            {
                if (_templateTable.Prices.TryGetValue(id, out double origFlea))
                {
                    _originalFleaPrices[id] = origFlea;
                    double scaledEarly = IsIdentityMultiplier(fleaMult)
                        ? origFlea
                        : ScalePriceValue(origFlea, fleaMult);
                    _templateTable.Prices[id] = scaledEarly;
                    _earlyWrittenFleaPrices[id] = scaledEarly;
                }
            }
        }

        if (!IsIdentityMultiplier(traderMult))
        {
            ScaleHandbookPrices(_templateTable.Handbook?.Items, _keyCatalog.ById, traderMult);
            int scaledAssorts = ScalePureCurrencyTraderKeyOffers(_tradersTable, _keyCatalog.ById, traderMult, _scaledTraderAssortIds);
            _logger.Info(
                $"[DynamicKeyLoot] Scaled Handbook key prices and {scaledAssorts} cash trader key offer(s) by {traderMult:0.###}x.");
        }
    }

    /// <summary>
    /// Executed at <c>OnLoadOrder.PostLoad</c> (<c>1,000,000</c>) to catch late custom trader cash key offers
    /// and reconcile <c>TemplateTable.Prices</c> + simulated NPC Flea offers whenever a later callback or mod
    /// (<c>RagfairCallbacks</c> under <c>UseHandbookPrice == true</c>, or <c>LiveFleaPrices</c> at <c>999,998</c>)
    /// overwrote the early Flea price written at <c>499,900</c>.
    /// </summary>
    public void ReconcilePostLoad()
    {
        ResolvedSettings settings = _configProvider.Settings;
        if (!settings.Enabled || !_earlyPassExecuted)
        {
            return;
        }

        double fleaMult = _appliedEarlyFleaMult;
        double traderMult = _appliedEarlyTraderMult;

        if (!IsIdentityMultiplier(traderMult))
        {
            ScalePureCurrencyTraderKeyOffers(_tradersTable, _keyCatalog.ById, traderMult, _scaledTraderAssortIds);
        }

        if (_templateTable.Prices == null)
        {
            return;
        }

        bool useHandbookPrice = _ragfairConfig.Dynamic?.GenerateBaseFleaPrices?.UseHandbookPrice ?? true;

        foreach (MongoId id in _keyCatalog.ById.Keys)
        {
            if (!_templateTable.Prices.TryGetValue(id, out double livePrice))
            {
                continue;
            }

            // If nothing modified Prices[id] between 499,900 and 1,000,000 (e.g. UseHandbookPrice == false without LiveFleaPrices),
            // both Prices[id] and RagfairCallbacks' NPC offers are ALREADY scaled by fleaMult—never double-scale!
            if (_earlyWrittenFleaPrices.TryGetValue(id, out double earlyWritten)
                && Math.Abs(livePrice - earlyWritten) <= BalanceConstants.PriceMultiplierNoOpTolerance)
            {
                continue;
            }

            double targetFleaPrice;
            if (useHandbookPrice)
            {
                double unscaledBase = traderMult > 0.0
                    ? (livePrice / traderMult)
                    : _originalFleaPrices.GetValueOrDefault(id, livePrice);
                targetFleaPrice = IsIdentityMultiplier(fleaMult)
                    ? Math.Round(unscaledBase, MidpointRounding.AwayFromZero)
                    : ScalePriceValue(unscaledBase, fleaMult);
            }
            else
            {
                targetFleaPrice = IsIdentityMultiplier(fleaMult)
                    ? livePrice
                    : ScalePriceValue(livePrice, fleaMult);
            }

            _templateTable.Prices[id] = targetFleaPrice;

            if (_ragfairOfferService != null && livePrice > 0.0)
            {
                double offerRatio = targetFleaPrice / livePrice;
                if (!IsIdentityMultiplier(offerRatio))
                {
                    ScaleNpcOffersForSingleKey(_ragfairOfferService, id, offerRatio, useHandbookPrice, earlyWritten, livePrice);
                }
            }
        }
    }

    public static bool IsIdentityMultiplier(double multiplier) =>
        Math.Abs(multiplier - BalanceConstants.NeutralMultiplier) <= BalanceConstants.PriceMultiplierNoOpTolerance;

    public static double ScalePriceValue(double originalPrice, double multiplier)
    {
        if (multiplier <= 0.0 || originalPrice <= 0.0)
        {
            return 0.0;
        }

        double rounded = Math.Round(originalPrice * multiplier, MidpointRounding.AwayFromZero);
        return Math.Max(BalanceConstants.MinimumPositiveScaledPriceRub, rounded);
    }

    public static void ScaleHandbookPrices(
        List<HandbookItem>? handbookItems,
        IReadOnlyDictionary<MongoId, KeyDescriptor> catalogById,
        double traderMultiplier)
    {
        if (handbookItems == null || IsIdentityMultiplier(traderMultiplier))
        {
            return;
        }

        foreach (HandbookItem entry in handbookItems)
        {
            if (entry.Price.HasValue && catalogById.ContainsKey(entry.Id))
            {
                entry.Price = ScalePriceValue(entry.Price.Value, traderMultiplier);
            }
        }
    }

    public static void ScalePriceDictionary(
        Dictionary<MongoId, double>? prices,
        IEnumerable<MongoId> keyIds,
        double multiplier)
    {
        if (prices == null || IsIdentityMultiplier(multiplier))
        {
            return;
        }

        foreach (MongoId id in keyIds)
        {
            if (prices.TryGetValue(id, out double existing))
            {
                prices[id] = ScalePriceValue(existing, multiplier);
            }
        }
    }

    /// <summary>
    /// Scales root trader assort offers for cataloged keys that require exclusively currency
    /// (<c>RUB</c>, <c>USD</c>, or <c>EUR</c>) while leaving item-for-key barters completely untouched.
    /// </summary>
    public static int ScalePureCurrencyTraderKeyOffers(
        TradersTable? tradersTable,
        IReadOnlyDictionary<MongoId, KeyDescriptor> catalogById,
        double traderMultiplier,
        ISet<MongoId> alreadyScaledAssortIds)
    {
        if (tradersTable == null || IsIdentityMultiplier(traderMultiplier))
        {
            return 0;
        }

        int scaledCount = 0;
        foreach (var (_, trader) in tradersTable)
        {
            TraderAssort? assort = trader?.Assort;
            if (assort?.Items == null || assort.BarterScheme == null)
            {
                continue;
            }

            foreach (Item rootItem in assort.Items)
            {
                if (!string.IsNullOrEmpty(rootItem.ParentId)
                    && !string.Equals(rootItem.ParentId, "hideout", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!catalogById.ContainsKey(rootItem.Template)
                    || alreadyScaledAssortIds.Contains(rootItem.Id)
                    || !assort.BarterScheme.TryGetValue(rootItem.Id, out var schemeGroups)
                    || schemeGroups is not { Count: > 0 })
                {
                    continue;
                }

                if (!IsPureSingleCurrencyScheme(schemeGroups))
                {
                    continue;
                }

                foreach (List<BarterScheme> group in schemeGroups)
                {
                    BarterScheme req = group[0];
                    if (req.Count.HasValue)
                    {
                        req.Count = ScalePriceValue(req.Count.Value, traderMultiplier);
                    }
                }

                alreadyScaledAssortIds.Add(rootItem.Id);
                scaledCount++;
            }
        }

        return scaledCount;
    }

    private static void ScaleNpcOffersForSingleKey(
        RagfairOfferService offerService,
        MongoId keyId,
        double multiplier,
        bool useHandbookPrice,
        double earlyWrittenFleaPrice,
        double liveOverwrittenPrice)
    {
        IEnumerable<RagfairOffer>? offers = offerService.GetOffersOfType(keyId);
        if (offers == null)
        {
            return;
        }

        foreach (RagfairOffer offer in offers)
        {
            if (!offer.IsFakePlayerOffer())
            {
                continue;
            }

            // When UseHandbookPrice == false, RagfairCallbacks ran at 900,000 BEFORE LiveFleaPrices (999,998);
            // skip offers that were already generated from earlyWrittenFleaPrice unless regenerated at liveOverwrittenPrice.
            if (!useHandbookPrice && offer.ItemsCost.HasValue && earlyWrittenFleaPrice > 0.0)
            {
                double distToEarly = Math.Abs(offer.ItemsCost.Value - earlyWrittenFleaPrice);
                double distToLive = Math.Abs(offer.ItemsCost.Value - liveOverwrittenPrice);
                if (distToEarly < distToLive)
                {
                    continue;
                }
            }

            if (offer.Requirements != null)
            {
                bool allCurrency = true;
                foreach (OfferRequirement req in offer.Requirements)
                {
                    if (!BalanceConstants.CurrencyTemplateIds.Contains(req.TemplateId))
                    {
                        allCurrency = false;
                        break;
                    }
                }

                if (!allCurrency)
                {
                    continue;
                }

                foreach (OfferRequirement req in offer.Requirements)
                {
                    if (req.Count.HasValue)
                    {
                        req.Count = ScalePriceValue(req.Count.Value, multiplier);
                    }
                }
            }

            if (offer.ItemsCost.HasValue)
            {
                offer.ItemsCost = ScalePriceValue(offer.ItemsCost.Value, multiplier);
            }

            if (offer.RequirementsCost.HasValue)
            {
                offer.RequirementsCost = ScalePriceValue(offer.RequirementsCost.Value, multiplier);
            }

            if (offer.SummaryCost.HasValue)
            {
                offer.SummaryCost = ScalePriceValue(offer.SummaryCost.Value, multiplier);
            }
        }
    }

    private static bool IsPureSingleCurrencyScheme(List<List<BarterScheme>> schemeGroups)
    {
        foreach (List<BarterScheme> group in schemeGroups)
        {
            if (group.Count != 1)
            {
                return false;
            }

            if (!BalanceConstants.CurrencyTemplateIds.Contains(group[0].Template))
            {
                return false;
            }
        }

        return true;
    }
}
