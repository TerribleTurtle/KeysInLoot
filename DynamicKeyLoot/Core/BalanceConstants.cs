using System.Collections.Frozen;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Common;

namespace DynamicKeyLoot.Core;

/// <summary>
/// Single source of truth for every mathematical constant, safety clamp, threshold, load-order priority,
/// EFT template/currency identifier, and built-in preset tuning table used by Dynamic Key Loot.
/// <para>
/// <b>End-to-End Pipeline Interaction Overview:</b>
/// <list type="number">
///   <item>
///     <description>
///       <b>Catalog &amp; Cap=1 Pre-Filter (<see cref="KeyCatalog"/> &amp; <see cref="SingleCopyWorldSpawnCap"/>):</b>
///       At priority <see cref="EarlyLoadPriority"/> (<c>499900</c>), all tradable EFT keys (<c>Price &gt; 1 RUB</c>,
///       non-quest, non-blacklisted) are classified into 4 curated tiers (<c>Common</c>, <c>Rare</c>,
///       <c>SuperRare</c>, <c>Apex</c>) with live <c>MaximumNumberOfUsage</c>. Before evaluating a container,
///       any key whose world spawns are capped at <c>LootMaxSpawnLimits == 1</c> on any map has its container
///       base weight zeroed globally so containers never steal guaranteed world spawns.
///     </description>
///   </item>
///   <item>
///     <description>
///       <b>Stage 1 — Base Scale &amp; Post-Level Mass <c>M1</c> (<see cref="WeightPhase.BaseScale"/>):</b>
///       Each key starts at its container tier ratio <c>u_i</c> (<c>Common == 0</c> in Safes; <c>Apex</c> Colored
///       Keycards <c>== 0</c> outside Safes on <c>Hardcore</c>/<c>Balanced</c>) multiplied by its smooth
///       party-level curve multiplier <c>LevelMult_i</c>, yielding <c>w1_i = u_i * LevelMult_i</c> and total
///       post-level mass <c>M1 = sum(w1_i)</c>. Calibrating container <c>alpha</c> against <c>M1</c> keeps
///       overall <c>keys/100</c> containers 100% invariant from Level 1 to Level 79 (only internal quality shifts).
///     </description>
///   </item>
///   <item>
///     <description>
///       <b>Stage 2 — Mass-Preserving Regional Skew (<see cref="WeightPhase.MassPreservingSkew"/>):</b>
///       Non-entry keys belonging to the current raid map are multiplied by <c>HomeMapBoostMultiplier</c>
///       and re-normalized strictly back to <c>M1</c> (<c>w2_i = ws_i * (M1 / sum(ws_i))</c>), tilting which
///       keys drop without changing total keys per 100 containers.
///     </description>
///   </item>
///   <item>
///     <description>
///       <b>Stage 3 — Non-Normalized Per-Key Filters (<see cref="WeightPhase.PerKeyFilter"/>):</b>
///       Owned-key dampening (<c>OwnedKeyMultiplier</c> when every active human squadmate owns a usable copy
///       and the key is not exempt) and active-quest boosting (<c>QuestKeyBoostMultiplier</c> when any active
///       human squadmate has a linked quest <c>Started</c> and lacks a usable copy) stack onto <c>w2_i</c>,
///       clamped so <c>LevelMult_i * ownedMult_i * questMult_i &lt;= MaxCombinedKeyMultiplier</c> (<c>15.0</c>).
///       Pool mass is intentionally NOT re-normalized after Stage 3 so owning most standard keys genuinely
///       reduces duplicate clutter instead of inflating remaining keys.
///     </description>
///   </item>
///   <item>
///     <description>
///       <b>Container Self-Calibration &amp; World Loose Odds-Saturation:</b>
///       Containers convert <c>targetKeysPer100</c> into per-slot share <c>s0 = clamp(target / (100 * E_cal[N]), 0, 0.50)</c>,
///       odds ratio <c>rho0 = s0 / (1 - s0)</c>, and scale factor <c>alpha = (W_nonKey * rho0 * spawnMult * mapMult) / M1</c>,
///       preserving focused native quest-key share floors (<c>&gt;= 1%</c> on <c>&lt;= 2</c>-key pools) while unowned.
///       Pure loose key hooks below <c>MaxLooseKeyProbability</c> scale via monotone odds-saturation
///       <c>(cap * m * odds) / (1 + m * odds)</c>, leaving generous hooks (<c>&gt;= cap</c>) and Mixed GPU/LedX
///       spots untouched.
///     </description>
///   </item>
/// </list>
/// </para>
/// </summary>
public static class BalanceConstants
{
    // =========================================================================
    // 1. MOD METADATA, SCHEMA VERSIONS & SPT LOAD-ORDER PRIORITIES
    // =========================================================================

    /// <summary>Forge-compliant reverse-DNS mod identifier (<c>REQ-01</c>).</summary>
    public const string ModGuid = "com.terribleturtle.dynamickeyloot";

    /// <summary>Human-readable mod display name.</summary>
    public const string ModName = "Dynamic Key Loot";

    /// <summary>Mod author name.</summary>
    public const string ModAuthor = "TerribleTurtle";

    /// <summary>Semantic version synchronized with <c>DynamicKeyLoot.csproj</c>.</summary>
    public const string ModVersion = "3.0.0";

    /// <summary>Supported SPT 4.1.x semantic version range.</summary>
    public const string SptVersionRange = "~4.1.0";

    /// <summary>Repository URL exposed in <c>IModMetadata</c>.</summary>
    public const string ModUrl = "https://github.com/TerribleTurtle/DynamicKeyLoot";

    /// <summary>SPDX license identifier.</summary>
    public const string ModLicense = "MIT";

    /// <summary>Legacy or overlapping key-loot mod GUIDs declared incompatible in <c>ModMetadata</c>.</summary>
    public static readonly IReadOnlyList<string> IncompatibleModGuids =
    [
        "DJ-KeysInLootExtended",
        "MusicManiac-KeysInLoot",
        "com.keyhunter.spt40"
    ];

    /// <summary>Current <c>config.jsonc</c> schema version (<c>configVersion: 4</c>).</summary>
    public const int CurrentConfigVersion = 4;

    /// <summary>Current <c>data/key_catalog.jsonc</c> schema version (<c>schemaVersion: 1</c>).</summary>
    public const int CurrentCatalogSchemaVersion = 1;

    /// <summary>Embedded fallback resource name for <c>config.jsonc</c>.</summary>
    public const string EmbeddedDefaultConfigResourceName = "DynamicKeyLoot.default_config.jsonc";

    /// <summary>Embedded fallback resource name for <c>data/key_catalog.jsonc</c>.</summary>
    public const string EmbeddedDefaultCatalogResourceName = "DynamicKeyLoot.default_key_catalog.jsonc";

    /// <summary>
    /// Priority offset subtracted from <see cref="OnLoadOrder.HandbookCallbacks"/> (<c>500,000</c>)
    /// so <c>DynamicKeyLootEarlyPlugin</c> runs at <c>499,900</c>—after early item/durability mods
    /// (such as SVM) have modified <c>MaximumNumberOfUsage</c>, and right before SPT initializes
    /// Handbook, Trader, and Ragfair caches at <c>500,000+</c>.
    /// </summary>
    public const int EarlyLoadOffsetBeforeHandbook = 100;

    /// <summary>Exact DI <c>TypePriority</c> (<c>499,900</c>) for <c>DynamicKeyLootEarlyPlugin</c>.</summary>
    public const int EarlyLoadPriority = OnLoadOrder.HandbookCallbacks - EarlyLoadOffsetBeforeHandbook;

    /// <summary>
    /// Priority offset added to <see cref="OnLoadOrder.RagfairCallbacks"/> (<c>900,000</c>) so
    /// <c>DynamicKeyLootPostRagfairPlugin</c> snapshots SPT's base Flea prices at <c>900,100</c>
    /// before <c>DrakiaXYZ-LiveFleaPrices</c> (<c>999,998</c>) runs.
    /// </summary>
    public const int PostRagfairOffsetAfterCallbacks = 100;

    /// <summary>Exact DI <c>TypePriority</c> (<c>900,100</c>) for <c>DynamicKeyLootPostRagfairPlugin</c>.</summary>
    public const int PostRagfairLoadPriority = OnLoadOrder.RagfairCallbacks + PostRagfairOffsetAfterCallbacks;

    /// <summary>
    /// Exact DI <c>TypePriority</c> (<c>1,000,000</c>) for <c>DynamicKeyLootLatePlugin</c>, running
    /// after <c>DrakiaXYZ-LiveFleaPrices</c> (<c>OnLoadOrder.PostLoad - 2</c> = <c>999,998</c>) and late custom map/trader mods.
    /// </summary>
    public const int LateLoadPriority = OnLoadOrder.PostLoad;

    /// <summary>DI <c>TypePriority</c> (<c>0</c>) for pass-through <c>SessionRouteTracker</c>.</summary>
    public const int SessionRouterTypePriority = 0;

    /// <summary>Deterministic startup execution order for <c>EconomyFeature</c> inside <c>EarlyPlugin</c>.</summary>
    public const int EconomyFeatureOrder = 10;

    /// <summary>Deterministic startup execution order for <c>ContainerGridFeature</c> inside <c>EarlyPlugin</c>.</summary>
    public const int ContainerGridFeatureOrder = 20;

    /// <summary>Deterministic location transformer registration order for <c>ContainerLootFeature</c>.</summary>
    public const int ContainerLootFeatureOrder = 10;

    /// <summary>Deterministic location transformer registration order for <c>LooseLootFeature</c>.</summary>
    public const int LooseLootFeatureOrder = 20;

    // =========================================================================
    // 2. EFT BASECLASS, CURRENCY & TARGET CONTAINER TEMPLATE MONGOIDS
    // =========================================================================

    /// <summary>Root EFT <c>Key</c> baseclass template ID (parent of both mechanical keys and keycards).</summary>
    public static readonly MongoId KeyRootBaseclassId = new("543be5e94bdc2df1348b4568");

    /// <summary>EFT <c>KeyMechanical</c> baseclass template ID.</summary>
    public static readonly MongoId KeyMechanicalBaseclassId = new("5c99f98d86f7745c314214b3");

    /// <summary>EFT <c>Keycard</c> baseclass template ID.</summary>
    public static readonly MongoId KeycardBaseclassId = new("5c164d2286f774194c5e69fa");

    /// <summary>EFT Roubles (<c>RUB</c>) currency template ID.</summary>
    public static readonly MongoId RoubleTemplateId = new("5449016a4bdc2d6f028b456f");

    /// <summary>EFT US Dollars (<c>USD</c>) currency template ID.</summary>
    public static readonly MongoId DollarTemplateId = new("5696686a4bdc2da3298b456a");

    /// <summary>EFT Euros (<c>EUR</c>) currency template ID.</summary>
    public static readonly MongoId EuroTemplateId = new("569668774bdc2da2298b4568");

    /// <summary>
    /// Set of pure currency template IDs (<c>RUB</c>, <c>USD</c>, <c>EUR</c>). When <c>traderPriceMultiplier != 1.0</c>,
    /// <c>EconomyFeature</c> scales single-requirement trader assort offers paid in one of these currencies
    /// (such as Therapist LL4's <c>166,500 RUB</c> Labs access keycard) while leaving item barters untouched.
    /// </summary>
    public static readonly FrozenSet<MongoId> CurrencyTemplateIds = new HashSet<MongoId>
    {
        RoubleTemplateId,
        DollarTemplateId,
        EuroTemplateId
    }.ToFrozenSet();

    /// <summary>Maximum parent-chain hops when walking <c>TemplateItem.Parent</c> to guard against cyclic modded templates.</summary>
    public const int MaxTemplateParentTraversalDepth = 32;

    /// <summary>Minimum valid PMC / party level (<c>1</c>).</summary>
    public const int MinPlayerLevel = 1;

    /// <summary>Initial list capacity slack (<c>16</c>) reserved for uncurated third-party modded keys during catalog hydration.</summary>
    public const int UncuratedModdedKeyCapacitySlack = 16;

    /// <summary>Standard EFT Jacket container template ID.</summary>
    public static readonly MongoId StandardJacketTemplateId = new("578f8778245977358849a9b5");

    /// <summary>Labyrinth-specific Jacket container template ID.</summary>
    public static readonly MongoId LabyrinthJacketTemplateId = new("67adf4a95247ac91530fcec7");

    /// <summary>Standard EFT Duffle Bag (<c>SportBag</c>) container template ID.</summary>
    public static readonly MongoId StandardDuffleBagTemplateId = new("578f87a3245977356274f2cb");

    /// <summary>Advanced EFT Duffle Bag (<c>SportBag_adv</c>) container template ID.</summary>
    public static readonly MongoId AdvancedDuffleBagTemplateId = new("61aa1e9a32a4743c3453d2cf");

    /// <summary>Standard EFT Dead Scav static corpse container template ID.</summary>
    public static readonly MongoId StandardDeadScavTemplateId = new("5909e4b686f7747f5b744fa4");

    /// <summary>Labyrinth-specific Dead Scav static corpse container template ID.</summary>
    public static readonly MongoId LabyrinthDeadScavTemplateId = new("67adf5752fc5ee84020a9940");

    /// <summary>EFT Filing Cabinet single drawer container template ID (<c>4</c> drawers per cabinet).</summary>
    public static readonly MongoId FilingCabinetDrawerTemplateId = new("578f87b7245977356274f2cd");

    /// <summary>Standard EFT Safe container template ID.</summary>
    public static readonly MongoId StandardSafeTemplateId = new("578f8782245977354405a1e3");

    /// <summary>TerraGroup Safe (<c>SafeBank_terra</c>) valuables safe container template ID.</summary>
    public static readonly MongoId TerragroupSafeTemplateId = new("66acff0a1d8e1083b303f5af");

    /// <summary>
    /// Streets of Tarkov bank teller cash drawer (<c>SafeBank</c>). Intentionally EXCLUDED from
    /// <see cref="TargetContainersByTemplateId"/> because in vanilla EFT it spawns exclusively
    /// <c>[Rubles, Euro, Dollars]</c> (<c>3</c> cash items, <c>0</c> valuables or keys).
    /// </summary>
    public static readonly MongoId ExcludedCashOnlyTellerSafeBankId = new("64d11702dd0cd96ab82c3280");

    /// <summary>
    /// Canonical mapping of the exact <c>9</c> vanilla loot container templates across <c>5</c> container families
    /// targeted out of the box (<c>ADR-01</c>).
    /// </summary>
    public static readonly FrozenDictionary<MongoId, ContainerFamily> TargetContainersByTemplateId =
        new Dictionary<MongoId, ContainerFamily>
        {
            [StandardJacketTemplateId] = ContainerFamily.Jacket,
            [LabyrinthJacketTemplateId] = ContainerFamily.Jacket,
            [StandardDuffleBagTemplateId] = ContainerFamily.DuffleBag,
            [AdvancedDuffleBagTemplateId] = ContainerFamily.DuffleBag,
            [StandardDeadScavTemplateId] = ContainerFamily.DeadScav,
            [LabyrinthDeadScavTemplateId] = ContainerFamily.DeadScav,
            [FilingCabinetDrawerTemplateId] = ContainerFamily.FilingCabinetDrawer,
            [StandardSafeTemplateId] = ContainerFamily.Safe,
            [TerragroupSafeTemplateId] = ContainerFamily.Safe,
        }.ToFrozenDictionary();

    // =========================================================================
    // 3. CATALOG ELIGIBILITY, DURABILITY & ECONOMY THRESHOLDS
    // =========================================================================

    /// <summary>
    /// Strict lower bound (<c>&gt; 1.0 RUB</c>) on Handbook base price required for a key to enter
    /// <see cref="KeyCatalog"/>. Excludes <c>1 RUB</c> Labyrinth puzzle keys and <c>0 RUB</c> unfinished placeholders.
    /// </summary>
    public const double MinTradableHandbookPriceRub = 1.0;

    /// <summary>
    /// Minimum price floor (<c>1.0 RUB</c>) applied whenever a positive item/offer price is scaled by a positive
    /// multiplier so low-value keys never round to <c>0 RUB</c> and break Flea Market tax formulas.
    /// </summary>
    public const double MinimumPositiveScaledPriceRub = 1.0;

    /// <summary>
    /// Minimum durability price factor (<c>0.01</c> = 1%) applied to fully depleted used keys when estimating
    /// proportional NPC Flea offer prices.
    /// </summary>
    public const double MinimumUsedKeyPriceFactor = 0.01;

    /// <summary>
    /// Floating-point tolerance used to detect default <c>1.0x</c> price multipliers (<c>|m - 1.0| &lt;= 1e-9</c>),
    /// allowing <c>EconomyFeature</c> to perform zero startup mutations and keep Cultist Circle <c>400k RUB</c>
    /// Handbook thresholds 100% untouched.
    /// </summary>
    public const double PriceMultiplierNoOpTolerance = 1e-9;

    /// <summary>
    /// Handbook base-price threshold (<c>600,000 RUB</c>) at or above which an uncurated third-party modded key
    /// is automatically classified into <see cref="KeyRarity.Apex"/> instead of raw <c>RarityPvE</c>.
    /// </summary>
    public const double UncuratedModdedApexHandbookThresholdRub = 600_000.0;

    /// <summary>Fallback <c>MaxUses</c> (<c>1</c>) when <c>TemplateItem.Properties.MaximumNumberOfUsage</c> is null.</summary>
    public const int DefaultFallbackMaxUses = 1;

    /// <summary>
    /// Keys with <c>MaxUses == 1</c> are single-use consumables: an unused copy (<c>used &lt; 1</c>) in a player's
    /// stash counts as owned for <c>ActiveQuestBoostFeature</c> and releases focused native quest floors (such as
    /// Customs <c>Dead Scav</c> <c>Unknown key</c>), while <c>OwnedKeyDampeningFeature</c> always exempts
    /// <c>MaxUses == 1</c> keys from anti-duplicate dampening so normal 1-use consumables stay at <c>1.0x</c>.
    /// </summary>
    public const int SingleUseConsumableMaxUses = 1;

    /// <summary>
    /// Spare-uses buffer (<c>2</c> uses) for owned-key eligibility: a multi-use key copy counts as usable only when
    /// <c>remainingUses &gt; min(WornKeySpareUsesFloor, maxUses - 1)</c> (so <c>1/40</c>, <c>2/40</c>, or <c>1/2</c>
    /// nearly broken keys allow fresh replacements to drop before breaking).
    /// </summary>
    public const int WornKeySpareUsesFloor = 2;

    /// <summary>
    /// Upper durability bound (<c>10</c> uses) below or at which an uncurated third-party modded key is treated as a
    /// limited-use consumable/jackpot key and exempted from anti-duplicate dampening when
    /// <c>exemptJackpotKeysFromDampening</c> is enabled.
    /// </summary>
    public const int UncuratedConsumableExemptionMaxUses = 10;

    // =========================================================================
    // 4. SOLO VS. FIKA CO-OP SESSION SNAPSHOT CONSTANTS
    // =========================================================================

    /// <summary>SPT local/Headless raid start route observed by <c>SessionRouteTracker</c>.</summary>
    public const string LocalRaidStartRoute = "/client/match/local/start";

    /// <summary>FIKA co-op raid creation route observed by <c>SessionRouteTracker</c>.</summary>
    public const string FikaRaidCreateRoute = "/fika/raid/create";

    /// <summary>Client game start route observed by <c>SessionRouteTracker</c> to clear prior logout markers on re-login.</summary>
    public const string ClientGameStartRoute = "/client/game/start";

    /// <summary>Client logout route observed by <c>SessionRouteTracker</c> to exclude logged-out squadmates immediately.</summary>
    public const string ClientLogoutRoute = "/client/game/logout";

    /// <summary>
    /// Freshness window (<c>30.0</c> seconds) within which a human <c>/client/match/local/start</c> request isolates
    /// loot generation to that solo player's profile instead of aggregating multi-profile server sessions.
    /// </summary>
    public const double SoloRouteFreshnessWindowSeconds = 30.0;

    /// <summary>
    /// Activity window (<c>20</c> minutes) passed to <c>ProfileActivityService.GetActiveProfileIdsWithinMinutes</c>
    /// when aggregating active human squadmates for FIKA co-op raids.
    /// </summary>
    public const int FikaActiveProfileWindowMinutes = 20;

    /// <summary>
    /// <c>EMemberCategory</c> bitflag (<c>128</c>) assigned by FIKA to dedicated Headless raid-host profiles,
    /// which must be excluded from human party-level averaging, quest checks, and owned-key intersections.
    /// </summary>
    public const int FikaHeadlessMemberCategory = 128;

    /// <summary>Username prefix (<c>"headless_"</c>) used as a secondary FIKA Headless profile detector.</summary>
    public const string FikaHeadlessUsernamePrefix = "headless_";

    // =========================================================================
    // 5. PIPELINE, CONTAINER CALIBRATION, GRID & LOOSE-LOOT MATH CONSTANTS
    // =========================================================================

    /// <summary>Identity multiplier (<c>1.0</c>) representing an inactive or neutral scaling stage.</summary>
    public const double NeutralMultiplier = 1.0;

    /// <summary>Default global <c>spawnWeightMultiplier</c> (<c>1.0</c>).</summary>
    public const double DefaultSpawnWeightMultiplier = 1.0;

    /// <summary>
    /// Default <c>maxCombinedKeyMultiplier</c> (<c>15.0</c>) clamping <c>LevelMult * OwnedMult * QuestMult</c>
    /// so stacked smart rules never let one key monopolize a pool.
    /// </summary>
    public const double DefaultMaxCombinedKeyMultiplier = 15.0;

    /// <summary>Minimum allowed value (<c>1.0</c>) when sanitizing <c>maxCombinedKeyMultiplier</c>.</summary>
    public const double MinMaxCombinedKeyMultiplier = 1.0;

    /// <summary>Divisor (<c>100.0</c>) converting <c>targetKeysPer100Containers</c> into expected keys per container.</summary>
    public const double PerHundredContainersDivisor = 100.0;

    /// <summary>
    /// Safety ceiling (<c>0.50</c> = 50% per-slot key share) on <c>s0 = target / (100 * E_cal[N])</c> so odds ratio
    /// <c>rho0 = s0 / (1 - s0)</c> stays bounded (<c>&lt;= 1.0</c>) and never divides by zero.
    /// </summary>
    public const double MaxContainerPerSlotKeyShare = 0.50;

    /// <summary>
    /// Upper clamp (<c>1e30</c>) on emitted container item weights—comfortably below <see cref="float.MaxValue"/>
    /// (<c>3.4e38</c>) so casting to <c>float?</c> in SPT 4.1's <c>ItemDistribution</c> never produces <c>Infinity</c>.
    /// </summary>
    public const double MaxEmittedPoolWeight = 1e30;

    /// <summary>
    /// Minimum weight epsilon (<c>1e-9</c>) required to emit a key entry into <c>StaticLootDetails.ItemDistribution</c>,
    /// keeping zeroed tiers (<c>Common</c> in Safes, <c>cap=1</c> keys) completely absent from container pools.
    /// </summary>
    public const double MinEmittedPoolWeightEpsilon = 1e-9;

    /// <summary>Vanilla EFT Jacket &amp; Filing Cabinet Drawer grid width/height (<c>2x2</c> cells), preserved on all presets.</summary>
    public const int VanillaJacketGridCells = 2;

    /// <summary>Minimum allowed container grid dimension (<c>1</c> cell) in <c>Custom</c> mode.</summary>
    public const int MinContainerGridCells = 1;

    /// <summary>Maximum allowed container grid dimension (<c>14</c> cells) matching EFT's inventory UI limit.</summary>
    public const int MaxContainerGridCells = 14;

    /// <summary>Fallback grid dimension (<c>1</c> cell) if an item template omits <c>CellsH</c> or <c>CellsV</c>.</summary>
    public const int DefaultFallbackGridDimension = 1;

    /// <summary>
    /// Maximum number of native cataloged keys (<c>2</c>) in a vanilla container pool for it to qualify as a
    /// focused native quest-key pool (such as Customs <c>Dead Scav</c>, whose sole key is <c>Unknown key</c>).
    /// </summary>
    public const int NativeFocusedQuestPoolMaxCatalogKeys = 2;

    /// <summary>
    /// Minimum vanilla pool share (<c>0.01</c> = 1%) for a native quest key in a focused (<c>&lt;= 2</c>-key) pool
    /// to retain its native share floor while unowned (Customs <c>Dead Scav</c> <c>Unknown key</c> is <c>5.193%</c>).
    /// </summary>
    public const double MinNativeFocusedQuestVanillaShare = 0.01;

    /// <summary>
    /// Upper vanilla pool share guard (<c>0.95</c> = 95%) on focused native quest-key floors so
    /// <c>vanillaShare / (1 - vanillaShare)</c> remains strictly finite.
    /// </summary>
    public const double MaxNativeFocusedQuestVanillaShare = 0.95;

    /// <summary>
    /// <c>LootMaxSpawnLimits</c> value (<c>1</c>) identifying single-copy world spawn keys
    /// (Relaxation room, Skybridge cabin, TerraGroup Labs residential unit).
    /// </summary>
    public const int SingleCopyWorldSpawnCap = 1;

    /// <summary>
    /// Spawnpoint probability threshold (<c>1.0</c>) at or above which a loose spawnpoint is treated as guaranteed
    /// (alongside <c>IsAlwaysSpawn == true</c>) and never has its outer <c>Probability</c> reduced.
    /// </summary>
    public const double GuaranteedLooseSpawnProbabilityThreshold = 1.0;

    /// <summary>Minimum allowed asymptotic cap (<c>0.01</c> = 1%) for <c>maxLooseKeyProbability</c>.</summary>
    public const double MinLooseSaturationCeiling = 0.01;

    /// <summary>
    /// Maximum allowed asymptotic cap (<c>0.95</c> = 95%) for <c>maxLooseKeyProbability</c> and loose spawn
    /// clamping so <c>cap - baseSpawnProb</c> never divides by zero on near-certain world hooks.
    /// </summary>
    public const double MaxLooseSaturationCeiling = 0.95;

    // =========================================================================
    // 6. DEFAULT MAP MULTIPLIERS, MAP SLUG ALIASES & BUILT-IN PRESET TABLES
    // =========================================================================

    /// <summary>
    /// Default <c>customs</c> map multiplier (<c>1.20x</c>), keeping Customs Dorms Jackets (<c>17.48/100</c> on
    /// <c>Balanced</c>) ahead of vanilla Customs (<c>16.03/100</c>) and preserving Dorms' iconic key-farming identity.
    /// </summary>
    public const double DefaultCustomsMapMultiplier = 1.20;

    /// <summary>Default <c>laboratory</c> map multiplier (<c>1.25x</c>) rewarding paid Labs access card entry.</summary>
    public const double DefaultLaboratoryMapMultiplier = 1.25;

    /// <summary>Default <c>labyrinth</c> map multiplier (<c>1.25x</c>) rewarding paid Labrys access card entry.</summary>
    public const double DefaultLabyrinthMapMultiplier = 1.25;

    /// <summary>Built-in default per-map container key multipliers (<c>ADR-02</c>).</summary>
    public static readonly FrozenDictionary<string, double> DefaultMapMultipliers =
        new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
        {
            ["customs"] = DefaultCustomsMapMultiplier,
            ["laboratory"] = DefaultLaboratoryMapMultiplier,
            ["labyrinth"] = DefaultLabyrinthMapMultiplier,
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Maps EFT internal location IDs / folder names (<c>bigmap</c>, <c>rezervbase</c>, <c>sandbox</c>,
    /// <c>tarkovstreets</c>, etc.) to user-friendly config slugs so users can write either <c>"bigmap"</c>
    /// or <c>"customs"</c> inside <c>mapMultipliers</c>.
    /// </summary>
    public static readonly FrozenDictionary<string, string> MapIdToFriendlySlug =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["bigmap"] = "customs",
            ["factory4_day"] = "factory_day",
            ["factory4_night"] = "factory_night",
            ["interchange"] = "interchange",
            ["laboratory"] = "laboratory",
            ["lighthouse"] = "lighthouse",
            ["rezervbase"] = "reserve",
            ["sandbox"] = "ground_zero",
            ["sandbox_high"] = "ground_zero_high",
            ["shoreline"] = "shoreline",
            ["tarkovstreets"] = "streets",
            ["woods"] = "woods",
            ["labyrinth"] = "labyrinth",
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// <c>Casual</c> preset Jacket item-count distribution (<c>72%</c> 1 item, <c>28%</c> 2 items; <c>E[N] = 1.28</c>)
    /// on the untouched <c>2x2</c> grid (<c>MaxCount = 2</c>), making Casual's <c>28.0</c> keys/100 Jackets completely
    /// additive without crowding out vanilla Hideout barter items.
    /// </summary>
    public static readonly IReadOnlyList<ItemCountWeight> CasualJacketItemCounts =
    [
        new(Count: 1, RelativeProbability: 720f),
        new(Count: 2, RelativeProbability: 280f)
    ];

    /// <summary>
    /// Frozen <c>Hardcore</c> ("No-Flea Grounded") preset definition (<c>ADR-09</c>).
    /// </summary>
    public static readonly PresetDefinition HardcorePreset = new(
        Name: PresetName.Hardcore,
        FleaPriceMultiplier: NeutralMultiplier,
        TraderPriceMultiplier: NeutralMultiplier,
        OverrideLootDistribution: false,
        MinCellsH: VanillaJacketGridCells,
        MinCellsV: VanillaJacketGridCells,
        JacketsItemCounts: null,
        DuffleBagsItemCounts: null,
        DeadScavsItemCounts: null,
        EnableLevelScaling: true,
        LevelCurve: new LevelCurveSettings(
            MinLevel: 1,
            FullLevel: 32,
            MaxLevel: 48,
            RareAtMin: 0.40,
            SuperRareAtMin: 0.15,
            ApexAtMin: 0.05,
            KeycardAtMin: 0.10,
            HighTierAtMax: 1.15),
        EnableHomeMapBoost: true,
        HomeMapBoostMultiplier: 2.2,
        EnableOwnedKeyDampening: false,
        OwnedKeyMultiplier: 1.0,
        ExemptJackpotKeysFromDampening: true,
        EnableQuestKeyBoost: true,
        QuestKeyBoostMultiplier: 2.0,
        EnableLooseKeyBoost: true,
        LooseKeyMultiplier: 3.0,
        MaxLooseKeyProbability: 0.15,
        TargetKeysPer100: new TargetKeysPer100Settings(
            Jacket: 10.0,
            DuffleBag: 2.5,
            DeadScav: 2.0,
            FilingCabinetDrawer: 4.8,
            Safe: 2.5),
        TierRatios: new TierRatiosSettings(
            Key: new RarityWeightsSettings(NotExist: 1.0, Common: 1.0, Rare: 0.50, SuperRare: 0.18, Apex: 0.025),
            Keycard: new RarityWeightsSettings(NotExist: 0.12, Common: 0.12, Rare: 0.10, SuperRare: 0.06, Apex: 0.0),
            SafeKey: new RarityWeightsSettings(NotExist: 0.0, Common: 0.0, Rare: 0.50, SuperRare: 0.22, Apex: 0.05),
            SafeKeycard: new RarityWeightsSettings(NotExist: 0.0, Common: 0.0, Rare: 0.12, SuperRare: 0.08, Apex: 0.025)));

    /// <summary>
    /// Frozen <c>Balanced</c> ("Vanilla, But Better" — Default) preset definition (<c>ADR-09</c>).
    /// </summary>
    public static readonly PresetDefinition BalancedPreset = new(
        Name: PresetName.Balanced,
        FleaPriceMultiplier: NeutralMultiplier,
        TraderPriceMultiplier: NeutralMultiplier,
        OverrideLootDistribution: false,
        MinCellsH: VanillaJacketGridCells,
        MinCellsV: VanillaJacketGridCells,
        JacketsItemCounts: null,
        DuffleBagsItemCounts: null,
        DeadScavsItemCounts: null,
        EnableLevelScaling: true,
        LevelCurve: new LevelCurveSettings(
            MinLevel: 1,
            FullLevel: 22,
            MaxLevel: 42,
            RareAtMin: 0.60,
            SuperRareAtMin: 0.30,
            ApexAtMin: 0.12,
            KeycardAtMin: 0.20,
            HighTierAtMax: 1.25),
        EnableHomeMapBoost: true,
        HomeMapBoostMultiplier: 1.6,
        EnableOwnedKeyDampening: true,
        OwnedKeyMultiplier: 0.65,
        ExemptJackpotKeysFromDampening: true,
        EnableQuestKeyBoost: true,
        QuestKeyBoostMultiplier: 3.0,
        EnableLooseKeyBoost: true,
        LooseKeyMultiplier: 4.0,
        MaxLooseKeyProbability: 0.15,
        TargetKeysPer100: new TargetKeysPer100Settings(
            Jacket: 15.0,
            DuffleBag: 3.5,
            DeadScav: 2.5,
            FilingCabinetDrawer: 5.5,
            Safe: 3.5),
        TierRatios: new TierRatiosSettings(
            Key: new RarityWeightsSettings(NotExist: 1.0, Common: 1.0, Rare: 0.55, SuperRare: 0.22, Apex: 0.05),
            Keycard: new RarityWeightsSettings(NotExist: 0.15, Common: 0.15, Rare: 0.12, SuperRare: 0.08, Apex: 0.0),
            SafeKey: new RarityWeightsSettings(NotExist: 0.0, Common: 0.0, Rare: 0.50, SuperRare: 0.28, Apex: 0.10),
            SafeKeycard: new RarityWeightsSettings(NotExist: 0.0, Common: 0.0, Rare: 0.15, SuperRare: 0.12, Apex: 0.05)));

    /// <summary>
    /// Frozen <c>Casual</c> ("Short-Session Friendly") preset definition (<c>ADR-09</c>).
    /// </summary>
    public static readonly PresetDefinition CasualPreset = new(
        Name: PresetName.Casual,
        FleaPriceMultiplier: NeutralMultiplier,
        TraderPriceMultiplier: NeutralMultiplier,
        OverrideLootDistribution: true,
        MinCellsH: VanillaJacketGridCells,
        MinCellsV: VanillaJacketGridCells,
        JacketsItemCounts: CasualJacketItemCounts,
        DuffleBagsItemCounts: null,
        DeadScavsItemCounts: null,
        EnableLevelScaling: true,
        LevelCurve: new LevelCurveSettings(
            MinLevel: 1,
            FullLevel: 16,
            MaxLevel: 34,
            RareAtMin: 0.75,
            SuperRareAtMin: 0.50,
            ApexAtMin: 0.30,
            KeycardAtMin: 0.40,
            HighTierAtMax: 1.35),
        EnableHomeMapBoost: true,
        HomeMapBoostMultiplier: 3.0,
        EnableOwnedKeyDampening: true,
        OwnedKeyMultiplier: 0.45,
        ExemptJackpotKeysFromDampening: true,
        EnableQuestKeyBoost: true,
        QuestKeyBoostMultiplier: 4.0,
        EnableLooseKeyBoost: true,
        LooseKeyMultiplier: 8.0,
        MaxLooseKeyProbability: 0.25,
        TargetKeysPer100: new TargetKeysPer100Settings(
            Jacket: 28.0,
            DuffleBag: 8.0,
            DeadScav: 6.0,
            FilingCabinetDrawer: 9.5,
            Safe: 8.0),
        TierRatios: new TierRatiosSettings(
            Key: new RarityWeightsSettings(NotExist: 1.0, Common: 1.0, Rare: 0.60, SuperRare: 0.28, Apex: 0.07),
            Keycard: new RarityWeightsSettings(NotExist: 0.20, Common: 0.20, Rare: 0.15, SuperRare: 0.10, Apex: 0.025),
            SafeKey: new RarityWeightsSettings(NotExist: 0.0, Common: 0.0, Rare: 0.50, SuperRare: 0.30, Apex: 0.14),
            SafeKeycard: new RarityWeightsSettings(NotExist: 0.0, Common: 0.0, Rare: 0.15, SuperRare: 0.14, Apex: 0.07)));

    /// <summary>Returns the canonical <see cref="PresetDefinition"/> for a built-in preset (fallback: <see cref="BalancedPreset"/>).</summary>
    public static PresetDefinition GetPresetDefinition(PresetName preset) => preset switch
    {
        PresetName.Hardcore => HardcorePreset,
        PresetName.Casual => CasualPreset,
        _ => BalancedPreset,
    };
}
