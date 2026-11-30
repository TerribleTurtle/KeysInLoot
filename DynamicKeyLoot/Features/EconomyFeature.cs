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
    private readonly HashSet<MongoId> _scaledHandbookIds = [];
    private readonly Dictionary<MongoId, double> _originalFleaPrices = [];
    private readonly Dictionary<MongoId, double> _originalHandbookPrices = [];
    private readonly Dictionary<MongoId, double> _earlyWrittenFleaPrices = [];
    private readonly Dictionary<MongoId, double> _earlyPostTraderHandbookPrices = [];
    private readonly Dictionary<MongoId, double> _postRagfairPrices = [];
    private bool _earlyPassExecuted;
    private bool _earlyUseHandbookPrice = true;
    private bool _postRagfairSnapshotted;
    private bool _postRagfairUseHandbookPrice = true;
    private bool _pricesReconciledPostLoad;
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
        RagfairOfferService ragfairOfferService,
        ISptLogger<EconomyFeature> logger)
        : this(
            configProvider,
            keyCatalog,
            templateTable,
            tradersTable,
            traderConfig,
            ragfairConfig,
            logger,
            ragfairOfferService ?? throw new ArgumentNullException(nameof(ragfairOfferService)))
    {
    }

    internal EconomyFeature(
        IConfigProvider configProvider,
        IKeyCatalog keyCatalog,
        TemplateTable templateTable,
        TradersTable tradersTable,
        TraderConfig traderConfig,
        RagfairConfig ragfairConfig,
        ISptLogger<EconomyFeature> logger)
        : this(
            configProvider,
            keyCatalog,
            templateTable,
            tradersTable,
            traderConfig,
            ragfairConfig,
            logger,
            ragfairOfferService: null)
    {
    }

    private EconomyFeature(
        IConfigProvider configProvider,
        IKeyCatalog keyCatalog,
        TemplateTable templateTable,
        TradersTable tradersTable,
        TraderConfig traderConfig,
        RagfairConfig ragfairConfig,
        ISptLogger<EconomyFeature> logger,
        RagfairOfferService? ragfairOfferService)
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
        _earlyUseHandbookPrice = _ragfairConfig.Dynamic?.GenerateBaseFleaPrices?.UseHandbookPrice ?? true;
        _postRagfairSnapshotted = false;
        _postRagfairUseHandbookPrice = _earlyUseHandbookPrice;
        _pricesReconciledPostLoad = false;
        _appliedEarlyFleaMult = fleaMult;
        _appliedEarlyTraderMult = traderMult;
        _originalFleaPrices.Clear();
        _originalHandbookPrices.Clear();
        _scaledHandbookIds.Clear();
        _earlyWrittenFleaPrices.Clear();
        _earlyPostTraderHandbookPrices.Clear();
        _postRagfairPrices.Clear();

        if (_templateTable.Handbook?.Items != null)
        {
            foreach (HandbookItem entry in _templateTable.Handbook.Items)
            {
                if (entry.Price.HasValue && _keyCatalog.ById.ContainsKey(entry.Id))
                {
                    _originalHandbookPrices[entry.Id] = entry.Price.Value;
                }
            }
        }

        if (_templateTable.Prices != null)
        {
            // Seed catalog keys absent from templates/prices.json (28 curated + modded keys) whenever RagfairCallbacks
            // will NOT populate them at 900,000 (UseHandbookPrice == false, or traderMult <= 0.0 where ReplaceFleaBasePrices skips 0).
            bool seedMissingHandbookKeysEarly = !_earlyUseHandbookPrice || traderMult <= 0.0;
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
                else if (seedMissingHandbookKeysEarly
                         && _originalHandbookPrices.TryGetValue(id, out double origHb)
                         && origHb > 0.0)
                {
                    double scaledEarlyHb = IsIdentityMultiplier(fleaMult)
                        ? origHb
                        : ScalePriceValue(origHb, fleaMult);
                    _templateTable.Prices[id] = scaledEarlyHb;
                    _earlyWrittenFleaPrices[id] = scaledEarlyHb;
                }
            }
        }

        if (!IsIdentityMultiplier(traderMult))
        {
            ScaleHandbookPrices(_templateTable.Handbook?.Items, _keyCatalog.ById, traderMult, _scaledHandbookIds);
            int scaledAssorts = ScalePureCurrencyTraderKeyOffers(_tradersTable, _keyCatalog.ById, traderMult, _scaledTraderAssortIds);
            _logger.Info(
                $"[DynamicKeyLoot] Scaled Handbook key prices and {scaledAssorts} cash trader key offer(s) by {traderMult:0.###}x.");
        }

        if (_templateTable.Handbook?.Items != null)
        {
            foreach (HandbookItem entry in _templateTable.Handbook.Items)
            {
                if (entry.Price.HasValue && _keyCatalog.ById.ContainsKey(entry.Id))
                {
                    _earlyPostTraderHandbookPrices[entry.Id] = entry.Price.Value;
                }
            }
        }
    }

    /// <summary>
    /// Executed at <c>OnLoadOrder.RagfairCallbacks + 100</c> (<c>900,100</c>) to snapshot SPT's exact
    /// post-<c>RagfairCallbacks</c> <c>TemplateTable.Prices</c> (including Hideout craft multipliers,
    /// trader buyback floors, and <c>AddOrUpdate</c> increments) before <c>LiveFleaPrices</c> (<c>999,998</c>) runs.
    /// </summary>
    public void SnapshotPostRagfair()
    {
        ResolvedSettings settings = _configProvider.Settings;
        if (!settings.Enabled || !_earlyPassExecuted)
        {
            return;
        }

        _postRagfairSnapshotted = true;
        _postRagfairUseHandbookPrice = _ragfairConfig.Dynamic?.GenerateBaseFleaPrices?.UseHandbookPrice ?? _earlyUseHandbookPrice;
        _postRagfairPrices.Clear();

        if (_templateTable.Prices == null)
        {
            return;
        }

        foreach (MongoId id in _keyCatalog.ById.Keys)
        {
            if (_templateTable.Prices.TryGetValue(id, out double p900k))
            {
                _postRagfairPrices[id] = p900k;
            }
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
        if (!settings.Enabled)
        {
            return;
        }

        if (settings.BanKeysFromFence && _traderConfig.Fence?.Blacklist != null)
        {
            int lateFenceAdded = 0;
            foreach (KeyDescriptor key in _keyCatalog.Keys)
            {
                if (_traderConfig.Fence.Blacklist.Add(key.Id))
                {
                    lateFenceAdded++;
                }
            }

            if (lateFenceAdded > 0)
            {
                _logger.Info($"[DynamicKeyLoot] Added {lateFenceAdded} late-loaded key(s) to Fence blacklist at PostLoad.");
            }
        }

        if (!_earlyPassExecuted)
        {
            return;
        }

        double fleaMult = _appliedEarlyFleaMult;
        double traderMult = _appliedEarlyTraderMult;

        if (_templateTable.Handbook?.Items != null)
        {
            foreach (HandbookItem entry in _templateTable.Handbook.Items)
            {
                if (!entry.Price.HasValue || !_keyCatalog.ById.ContainsKey(entry.Id))
                {
                    continue;
                }

                _originalHandbookPrices.TryAdd(entry.Id, entry.Price.Value);
                if (!IsIdentityMultiplier(traderMult) && _scaledHandbookIds.Add(entry.Id))
                {
                    entry.Price = ScalePriceValue(entry.Price.Value, traderMult);
                }

                _earlyPostTraderHandbookPrices.TryAdd(entry.Id, entry.Price.Value);
            }
        }

        if (!IsIdentityMultiplier(traderMult))
        {
            ScalePureCurrencyTraderKeyOffers(_tradersTable, _keyCatalog.ById, traderMult, _scaledTraderAssortIds);
        }

        if (_pricesReconciledPostLoad || _templateTable.Prices == null)
        {
            return;
        }

        _pricesReconciledPostLoad = true;

        bool currentUseHandbookPrice = _ragfairConfig.Dynamic?.GenerateBaseFleaPrices?.UseHandbookPrice ?? true;

        foreach (MongoId id in _keyCatalog.ById.Keys)
        {
            if (!_templateTable.Prices.TryGetValue(id, out double livePrice))
            {
                if (_originalFleaPrices.TryGetValue(id, out double missingOrig)
                    || (_originalHandbookPrices.TryGetValue(id, out missingOrig) && missingOrig > 0.0))
                {
                    double targetMissing = IsIdentityMultiplier(fleaMult)
                        ? Math.Round(missingOrig, MidpointRounding.AwayFromZero)
                        : ScalePriceValue(missingOrig, fleaMult);
                    _templateTable.Prices[id] = targetMissing;

                    if (_ragfairOfferService != null
                        && _earlyPostTraderHandbookPrices.TryGetValue(id, out double postHb)
                        && postHb > 0.0)
                    {
                        ScaleNpcOffersWithKnownBase(id, targetMissing, postHb);
                    }
                }

                continue;
            }

            bool ragfairUsedHandbook;
            double ragfair900kBase;
            bool overwrittenAfterRagfair;

            if (_postRagfairSnapshotted)
            {
                ragfairUsedHandbook = _postRagfairUseHandbookPrice;
                bool hadPostRagfair = _postRagfairPrices.TryGetValue(id, out ragfair900kBase);
                overwrittenAfterRagfair = !hadPostRagfair
                    || Math.Abs(livePrice - ragfair900kBase) > BalanceConstants.PriceMultiplierNoOpTolerance;
            }
            else if (currentUseHandbookPrice)
            {
                ragfairUsedHandbook = true;
                ragfair900kBase = livePrice;
                overwrittenAfterRagfair = false;
            }
            else
            {
                ragfairUsedHandbook = _earlyUseHandbookPrice;
                ragfair900kBase = ComputeFallbackRagfair900kBase(id, livePrice);
                overwrittenAfterRagfair = !_earlyUseHandbookPrice
                    ? (!_earlyWrittenFleaPrices.TryGetValue(id, out double ew)
                       || Math.Abs(livePrice - ew) > BalanceConstants.PriceMultiplierNoOpTolerance)
                    : Math.Abs(livePrice - ragfair900kBase) > BalanceConstants.PriceMultiplierNoOpTolerance;
            }

            if (!overwrittenAfterRagfair)
            {
                if (!ragfairUsedHandbook)
                {
                    if (_earlyWrittenFleaPrices.TryGetValue(id, out double earlyWritten)
                        && Math.Abs(livePrice - earlyWritten) <= BalanceConstants.PriceMultiplierNoOpTolerance)
                    {
                        continue;
                    }

                    double targetPreRagfairOverwrite = IsIdentityMultiplier(fleaMult)
                        ? livePrice
                        : ScalePriceValue(livePrice, fleaMult);
                    _templateTable.Prices[id] = targetPreRagfairOverwrite;

                    if (_ragfairOfferService != null && ragfair900kBase > 0.0)
                    {
                        ScaleNpcOffersWithKnownBase(id, targetPreRagfairOverwrite, ragfair900kBase);
                    }

                    continue;
                }

                double unscaledRagfairBase = ComputeUnscaledHandbookRagfairBase(id, livePrice, traderMult);
                double targetFromRagfair = IsIdentityMultiplier(fleaMult)
                    ? Math.Round(unscaledRagfairBase, MidpointRounding.AwayFromZero)
                    : ScalePriceValue(unscaledRagfairBase, fleaMult);

                _templateTable.Prices[id] = targetFromRagfair;

                if (_ragfairOfferService != null && ragfair900kBase > 0.0)
                {
                    ScaleNpcOffersWithKnownBase(id, targetFromRagfair, ragfair900kBase);
                }

                continue;
            }

            double targetFleaPrice = IsIdentityMultiplier(fleaMult)
                ? livePrice
                : ScalePriceValue(livePrice, fleaMult);

            _templateTable.Prices[id] = targetFleaPrice;

            if (_ragfairOfferService != null)
            {
                ScaleNpcOffersForOverwrittenKey(id, targetFleaPrice, ragfair900kBase, livePrice);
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
        double traderMultiplier,
        ISet<MongoId>? alreadyScaledIds = null)
    {
        if (handbookItems == null || IsIdentityMultiplier(traderMultiplier))
        {
            return;
        }

        foreach (HandbookItem entry in handbookItems)
        {
            if (entry.Price.HasValue
                && catalogById.ContainsKey(entry.Id)
                && (alreadyScaledIds == null || alreadyScaledIds.Add(entry.Id)))
            {
                entry.Price = ScalePriceValue(entry.Price.Value, traderMultiplier);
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

    private double ComputeUnscaledHandbookRagfairBase(MongoId keyId, double ragfairPrice, double traderMult)
    {
        if (traderMult <= 0.0 || ragfairPrice <= 0.0)
        {
            if (_originalFleaPrices.TryGetValue(keyId, out double origFlea))
            {
                return origFlea;
            }

            return _originalHandbookPrices.GetValueOrDefault(keyId, ragfairPrice);
        }

        double effectiveHandbookMult = (_originalHandbookPrices.TryGetValue(keyId, out double origHb)
                                        && origHb > 0.0
                                        && _earlyPostTraderHandbookPrices.TryGetValue(keyId, out double postHb)
                                        && postHb > 0.0)
            ? (postHb / origHb)
            : traderMult;

        // SPT 4.1.6 ReplaceFleaBasePrices invokes prices.AddOrUpdate(id, num), which adds num on top of any existing
        // templates/prices.json entry; when SnapshotPostRagfair captured that sum, invert traderMult only on the added portion.
        double preRagfairWritten = _earlyWrittenFleaPrices.GetValueOrDefault(keyId, 0.0);
        if (_postRagfairSnapshotted && ragfairPrice >= preRagfairWritten)
        {
            double origPricesJsonPart = _originalFleaPrices.GetValueOrDefault(keyId, 0.0);
            double ragfairAdded = ragfairPrice - preRagfairWritten;
            return origPricesJsonPart + (ragfairAdded / effectiveHandbookMult);
        }

        return ragfairPrice / effectiveHandbookMult;
    }

    private void ScaleNpcOffersWithKnownBase(MongoId keyId, double targetFleaPrice, double offerBatchBase)
    {
        if (offerBatchBase <= 0.0)
        {
            return;
        }

        double offerRatio = targetFleaPrice / offerBatchBase;
        if (IsIdentityMultiplier(offerRatio))
        {
            return;
        }

        List<RagfairOffer> eligibleOffers = GetEligibleFakePlayerCurrencyOffers(keyId);
        if (eligibleOffers.Count > 0)
        {
            ApplyUniformRatioToOffers(eligibleOffers, offerRatio);
        }
    }

    private void ScaleNpcOffersForOverwrittenKey(
        MongoId keyId,
        double targetFleaPrice,
        double ragfair900kBase,
        double livePrice)
    {
        List<RagfairOffer> eligibleOffers = GetEligibleFakePlayerCurrencyOffers(keyId);
        if (eligibleOffers.Count == 0)
        {
            return;
        }

        double offerBatchBase = DetermineOfferBatchBasePrice(keyId, eligibleOffers, ragfair900kBase, livePrice);
        if (offerBatchBase <= 0.0)
        {
            return;
        }

        double offerRatio = targetFleaPrice / offerBatchBase;
        if (IsIdentityMultiplier(offerRatio))
        {
            return;
        }

        ApplyUniformRatioToOffers(eligibleOffers, offerRatio);
    }

    private List<RagfairOffer> GetEligibleFakePlayerCurrencyOffers(MongoId keyId)
    {
        IEnumerable<RagfairOffer>? offers = _ragfairOfferService?.GetOffersOfType(keyId);
        if (offers == null)
        {
            return [];
        }

        var eligible = new List<RagfairOffer>();
        foreach (RagfairOffer offer in offers)
        {
            if (offer.IsFakePlayerOffer() && IsPureCurrencyOfferRequirements(offer.Requirements))
            {
                eligible.Add(offer);
            }
        }

        return eligible;
    }

    private static void ApplyUniformRatioToOffers(List<RagfairOffer> eligibleOffers, double offerRatio)
    {
        // Leave offer.ItemsCost untouched (SPT RagfairOfferGenerator sets ItemsCost to static Handbook price).
        foreach (RagfairOffer offer in eligibleOffers)
        {
            if (offer.Requirements != null)
            {
                foreach (OfferRequirement req in offer.Requirements)
                {
                    if (req.Count.HasValue)
                    {
                        req.Count = ScalePriceValue(req.Count.Value, offerRatio);
                    }
                }
            }

            double? scaledSummaryCost = null;
            if (offer.SummaryCost.HasValue)
            {
                scaledSummaryCost = ScalePriceValue(offer.SummaryCost.Value, offerRatio);
                offer.SummaryCost = scaledSummaryCost;
            }

            if (offer.RequirementsCost.HasValue)
            {
                if (scaledSummaryCost.HasValue)
                {
                    if (scaledSummaryCost.Value <= 0.0)
                    {
                        offer.RequirementsCost = 0.0;
                    }
                    else if (offer.SellInOnePiece == true && offer.Quantity > 1)
                    {
                        double perUnit = Math.Round(
                            scaledSummaryCost.Value / offer.Quantity,
                            MidpointRounding.AwayFromZero);
                        offer.RequirementsCost = Math.Max(BalanceConstants.MinimumPositiveScaledPriceRub, perUnit);
                    }
                    else
                    {
                        offer.RequirementsCost = scaledSummaryCost.Value;
                    }
                }
                else
                {
                    offer.RequirementsCost = ScalePriceValue(offer.RequirementsCost.Value, offerRatio);
                }
            }
        }
    }

    private double DetermineOfferBatchBasePrice(
        MongoId keyId,
        List<RagfairOffer> eligibleOffers,
        double ragfair900kBase,
        double livePrice)
    {
        if (ragfair900kBase <= 0.0)
        {
            return livePrice;
        }

        if (livePrice <= 0.0)
        {
            return ragfair900kBase;
        }

        if (Math.Abs(ragfair900kBase - livePrice) <= BalanceConstants.PriceMultiplierNoOpTolerance)
        {
            return livePrice;
        }

        var normalizedUnitPrices = new List<double>(eligibleOffers.Count);
        foreach (RagfairOffer offer in eligibleOffers)
        {
            if (!TryGetOfferPerUnitRoubleCost(offer, out double perUnitRubCost))
            {
                continue;
            }

            double qualityModifier = GetOfferKeyQualityModifier(offer, keyId);
            double normalized = perUnitRubCost / qualityModifier;
            if (double.IsFinite(normalized) && normalized > 0.0)
            {
                normalizedUnitPrices.Add(normalized);
            }
        }

        if (normalizedUnitPrices.Count == 0)
        {
            return livePrice;
        }

        normalizedUnitPrices.Sort();
        int mid = normalizedUnitPrices.Count / 2;
        double batchCenter = (normalizedUnitPrices.Count & 1) == 1
            ? normalizedUnitPrices[mid]
            : (normalizedUnitPrices[mid - 1] + normalizedUnitPrices[mid]) * 0.5;

        double distTo900k = Math.Abs(Math.Log(batchCenter / ragfair900kBase));
        double distToLive = Math.Abs(Math.Log(batchCenter / livePrice));
        return distTo900k < distToLive ? ragfair900kBase : livePrice;
    }

    private double ComputeFallbackRagfair900kBase(MongoId keyId, double fallbackPrice)
    {
        if (!_earlyUseHandbookPrice)
        {
            return _earlyWrittenFleaPrices.TryGetValue(keyId, out double earlyWritten) && earlyWritten > 0.0
                ? earlyWritten
                : fallbackPrice;
        }

        if (!_earlyPostTraderHandbookPrices.TryGetValue(keyId, out double postTraderHb) || postTraderHb <= 0.0)
        {
            return _earlyWrittenFleaPrices.TryGetValue(keyId, out double earlyWritten) && earlyWritten > 0.0
                ? earlyWritten
                : fallbackPrice;
        }

        double mult = BalanceConstants.NeutralMultiplier;
        GenerateFleaPrices? genCfg = _ragfairConfig.Dynamic?.GenerateBaseFleaPrices;
        if (genCfg != null)
        {
            if (genCfg.ItemTplMultiplierOverride != null
                && genCfg.ItemTplMultiplierOverride.TryGetValue(keyId, out double tplMult))
            {
                if (tplMult <= 0.0)
                {
                    return _earlyWrittenFleaPrices.GetValueOrDefault(keyId, fallbackPrice);
                }

                mult = tplMult;
            }
            else if (genCfg.ItemTypeMultiplierOverride != null
                     && TryResolveItemTypePriceMultiplier(keyId, genCfg.ItemTypeMultiplierOverride, out double typeMult))
            {
                if (typeMult <= 0.0)
                {
                    return _earlyWrittenFleaPrices.GetValueOrDefault(keyId, fallbackPrice);
                }

                mult = typeMult;
            }
            else if (genCfg.PriceMultiplier > 0.0)
            {
                mult = genCfg.PriceMultiplier;
            }
        }

        return postTraderHb * mult;
    }

    private bool TryResolveItemTypePriceMultiplier(
        MongoId keyId,
        Dictionary<MongoId, double> itemTypeOverrides,
        out double multiplier)
    {
        multiplier = BalanceConstants.NeutralMultiplier;
        if (itemTypeOverrides.Count == 0 || _templateTable.Items == null)
        {
            return false;
        }

        var ancestors = new HashSet<MongoId>();
        var visited = new HashSet<MongoId> { keyId };
        MongoId currentId = keyId;
        for (int depth = 0; depth < BalanceConstants.MaxTemplateParentTraversalDepth; depth++)
        {
            if (!_templateTable.Items.TryGetValue(currentId, out TemplateItem? tpl)
                || !TemplateTraversal.TryParseMongoId(tpl.Parent, out MongoId parentId))
            {
                break;
            }

            ancestors.Add(parentId);
            if (!visited.Add(parentId))
            {
                break;
            }

            currentId = parentId;
        }

        // Match SPT RagfairPriceService.GetFleaBasePriceMultiplier dictionary iteration order.
        foreach (var (baseClassTpl, configuredMult) in itemTypeOverrides)
        {
            if (ancestors.Contains(baseClassTpl))
            {
                multiplier = configuredMult;
                return true;
            }
        }

        return false;
    }

    private double GetOfferKeyQualityModifier(RagfairOffer offer, MongoId keyId)
    {
        if (_ragfairConfig.Dynamic?.IgnoreQualityPriceVarianceBlacklist?.Contains(keyId) == true)
        {
            return BalanceConstants.NeutralMultiplier;
        }

        Item? rootItem = null;
        if (offer.Items is { Count: > 0 })
        {
            foreach (Item item in offer.Items)
            {
                if (item.Id == offer.Root)
                {
                    rootItem = item;
                    break;
                }
            }

            rootItem ??= offer.Items[0];
        }

        int? used = rootItem?.Upd?.Key?.NumberOfUsages;
        if (!used.HasValue || used.Value <= 0)
        {
            return BalanceConstants.NeutralMultiplier;
        }

        int maxUses = 0;
        if (_templateTable.Items != null
            && _templateTable.Items.TryGetValue(keyId, out TemplateItem? tpl)
            && tpl.Properties?.MaximumNumberOfUsage is > 0)
        {
            maxUses = tpl.Properties.MaximumNumberOfUsage.Value;
        }
        else if (_keyCatalog.ById.TryGetValue(keyId, out KeyDescriptor? desc) && desc.MaxUses > 0)
        {
            maxUses = desc.MaxUses;
        }

        if (maxUses <= 0)
        {
            return BalanceConstants.NeutralMultiplier;
        }

        double remainingFraction = (maxUses - used.Value) / (double)maxUses;
        if (remainingFraction <= 0.0)
        {
            return BalanceConstants.MinimumUsedKeyPriceFactor;
        }

        return Math.Min(remainingFraction, BalanceConstants.NeutralMultiplier);
    }

    private static bool TryGetOfferPerUnitRoubleCost(RagfairOffer offer, out double perUnitRubCost)
    {
        if (offer.RequirementsCost.HasValue && offer.RequirementsCost.Value > 0.0)
        {
            perUnitRubCost = offer.RequirementsCost.Value;
            return true;
        }

        if (offer.SummaryCost.HasValue && offer.SummaryCost.Value > 0.0)
        {
            perUnitRubCost = (offer.SellInOnePiece == true && offer.Quantity > 1)
                ? (offer.SummaryCost.Value / offer.Quantity)
                : offer.SummaryCost.Value;
            return true;
        }

        perUnitRubCost = 0.0;
        return false;
    }

    private static bool IsPureCurrencyOfferRequirements(IEnumerable<OfferRequirement>? requirements)
    {
        if (requirements == null)
        {
            return false;
        }

        int count = 0;
        foreach (OfferRequirement req in requirements)
        {
            count++;
            if (!BalanceConstants.CurrencyTemplateIds.Contains(req.TemplateId))
            {
                return false;
            }
        }

        return count > 0;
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
