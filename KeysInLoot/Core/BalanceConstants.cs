using System.Collections.Frozen;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Common;

namespace KeysInLoot.Core;

/// <summary>
/// Centralized tuning constants, safety clamps, load-order priorities, EFT template/currency IDs,
/// and built-in preset definitions (<see cref="HardcorePreset"/>, <see cref="BalancedPreset"/>,
/// <see cref="CasualPreset"/>, <see cref="ManiacPreset"/>).
/// </summary>
public static class BalanceConstants
{
    public const string ModGuid = "com.musicmaniac.keysinloot";
    public const string ModName = "KeysInLoot";
    public const string ModAuthor = "MusicManiac";
    public const string ModVersion = "3.1.0";
    public const string SptVersionRange = "~5.0.0";
    public const string ModUrl = "https://github.com/TerribleTurtle/KeysInLoot";
    public const string ModLicense = "MIT";
    public const string SicHomePageRoute = "/keys-in-loot";
    public const string SicHomePageDescription = "Tune key drop presets, smart rules, map/container multipliers, and per-key overrides live.";
    public const string SicConfigEditorId = ModGuid;
    public const string SicConfigEditorDisplayName = "KeysInLoot";

    public static readonly IReadOnlyList<string> ModContributors =
    [
        "Solethia",
        "TerribleTurtle"
    ];

    public static readonly IReadOnlyList<string> IncompatibleModGuids =
    [
        "com.keyhunter.spt40"
    ];

    public const int CurrentConfigVersion = 4;
    public const int CurrentCatalogSchemaVersion = 1;
    public const string EmbeddedDefaultConfigResourceName = "KeysInLoot.default_config.jsonc";
    public const string EmbeddedDefaultCatalogResourceName = "KeysInLoot.default_key_catalog.jsonc";

    /// <summary>
    /// Runs at <c>499,900</c> (<see cref="OnLoadOrder.HandbookCallbacks"/> - <c>100</c>)—after early durability mods
    /// (such as SVM) and right before SPT initializes Handbook, Trader, and Ragfair caches at <c>500,000+</c>.
    /// </summary>
    public const int EarlyLoadOffsetBeforeHandbook = 100;
    public const int EarlyLoadPriority = OnLoadOrder.HandbookCallbacks - EarlyLoadOffsetBeforeHandbook;

    /// <summary>
    /// Runs at <c>1,000,000</c> (<see cref="OnLoadOrder.PostLoad"/>) after late custom content, durability, grid, and map mods.
    /// </summary>
    public const int LateLoadPriority = OnLoadOrder.PostLoad;

    public const int SessionRouterTypePriority = 0;
    public const int EconomyFeatureOrder = 10;
    public const int ContainerGridFeatureOrder = 20;
    public const int ContainerGridPostLoadOrder = 10;
    public const int EconomyPostLoadOrder = 20;
    public const int ContainerLootFeatureOrder = 10;
    public const int LooseLootFeatureOrder = 20;

    public static readonly MongoId KeyRootBaseclassId = new("543be5e94bdc2df1348b4568");
    public static readonly MongoId KeyMechanicalBaseclassId = new("5c99f98d86f7745c314214b3");
    public static readonly MongoId KeycardBaseclassId = new("5c164d2286f774194c5e69fa");

    public static readonly MongoId RoubleTemplateId = new("5449016a4bdc2d6f028b456f");
    public static readonly MongoId DollarTemplateId = new("5696686a4bdc2da3298b456a");
    public static readonly MongoId EuroTemplateId = new("569668774bdc2da2298b4568");

    /// <summary>
    /// Pure currency template IDs (<c>RUB</c>, <c>USD</c>, <c>EUR</c>).
    /// </summary>
    public static readonly FrozenSet<MongoId> CurrencyTemplateIds = new HashSet<MongoId>
    {
        RoubleTemplateId,
        DollarTemplateId,
        EuroTemplateId
    }.ToFrozenSet();

    /// <summary>Maximum parent-chain hops when walking <c>TemplateItem.Parent</c> to guard against cyclic modded templates.</summary>
    public const int MaxTemplateParentTraversalDepth = 32;

    public const int MinPlayerLevel = 1;
    public const int UncuratedModdedKeyCapacitySlack = 16;

    public static readonly MongoId StandardJacketTemplateId = new("578f8778245977358849a9b5");
    public static readonly MongoId LabyrinthJacketTemplateId = new("67adf4a95247ac91530fcec7");
    public static readonly MongoId StandardDuffleBagTemplateId = new("578f87a3245977356274f2cb");
    public static readonly MongoId AdvancedDuffleBagTemplateId = new("61aa1e9a32a4743c3453d2cf");
    public static readonly MongoId StandardDeadScavTemplateId = new("5909e4b686f7747f5b744fa4");
    public static readonly MongoId LabyrinthDeadScavTemplateId = new("67adf5752fc5ee84020a9940");
    public static readonly MongoId FilingCabinetDrawerTemplateId = new("578f87b7245977356274f2cd");
    public static readonly MongoId StandardSafeTemplateId = new("578f8782245977354405a1e3");
    public static readonly MongoId TerragroupSafeTemplateId = new("66acff0a1d8e1083b303f5af");
    public static readonly MongoId GroundZeroLiftSafeTemplateId = new("6a6a4c751cac0620b20ad5fb");

    /// <summary>
    /// Streets of Tarkov bank teller cash drawer (<c>SafeBank</c>), intentionally excluded from
    /// <see cref="TargetContainersByTemplateId"/> because it spawns exclusively <c>[Rubles, Euro, Dollars]</c> cash.
    /// </summary>
    public static readonly MongoId ExcludedCashOnlyTellerSafeBankId = new("64d11702dd0cd96ab82c3280");

    /// <summary>
    /// The 10 vanilla container templates across 5 container families calibrated out of the box.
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
            [GroundZeroLiftSafeTemplateId] = ContainerFamily.Safe,
        }.ToFrozenDictionary();

    // =========================================================================
    // 3. CATALOG ELIGIBILITY & DURABILITY THRESHOLDS
    // =========================================================================

    /// <summary>
    /// Strict lower bound (<c>&gt; 1.0 RUB</c>) on Handbook base price required for a key to enter
    /// <see cref="KeyCatalog"/>. Excludes <c>1 RUB</c> Labyrinth puzzle keys and <c>0 RUB</c> unfinished placeholders.
    /// </summary>
    public const double MinTradableHandbookPriceRub = 1.0;

    /// <summary>
    /// Handbook base-price threshold (<c>600,000 RUB</c>) at or above which an uncurated third-party modded key
    /// is automatically classified into <see cref="KeyRarity.UltraRare"/> instead of raw <c>RarityPvE</c>.
    /// </summary>
    public const double UncuratedModdedUltraRareHandbookThresholdRub = 600_000.0;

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
    /// limited-use consumable key and exempted from anti-duplicate dampening when
    /// <c>exemptKeycardsAndLimitedKeys</c> is enabled.
    /// </summary>
    public const int UncuratedConsumableExemptionMaxUses = 10;

    /// <summary>
    /// Explicit non-world SPT 5.0 / EFT 1.0 Terminal-only, Hideout-crafted, and non-Flea quest-reward key template IDs
    /// unconditionally excluded from <see cref="KeyCatalog"/> alongside <c>IsUnRemovable || IsSpecialSlotOnly</c> story items.
    /// </summary>
    public static readonly FrozenSet<MongoId> ExcludedVanillaStoryAndCraftedKeyIds = new HashSet<MongoId>
    {
        new("6866ad3853330f9b83064cf9"), // Black Division key (Terminal)
        new("6866adbe09b973bf45094339"), // Pier door key (Terminal)
        new("68a4b745b63e97cc5a056a07"), // Armory key (Terminal)
        new("68c14b734a7e0bada00f8fd4"), // A.P. Green keycard (Hideout-crafted)
        new("68e7d904aded99fd1a0624f2"), // A.P. Red keycard (Hideout-crafted)
        new("68e7d984308332889e0b5e71"), // A.P. Blue keycard (Hideout-crafted)
        new("67bdf0e67c1ef7a648043531"), // Kruglov safe keycard (quest-reward)
        new("6939948dc2ceb9acd7082eb2"), // Old house toilet key (non-world)
        new("6a33c17933cff6b88c08902e"), // Admin's key (non-world)
    }.ToFrozenSet();

    // =========================================================================
    // 4. SOLO VS. FIKA CO-OP SESSION SNAPSHOT CONSTANTS
    // =========================================================================

    /// <summary>SPT local/Headless raid start route observed by <c>SessionRouteTracker</c>.</summary>
    public const string LocalRaidStartRoute = "/client/match/local/start";

    /// <summary>SPT local raid end route observed by <c>SessionRouteTracker</c> to distinguish map transits from normal exits.</summary>
    public const string LocalRaidEndRoute = "/client/match/local/end";

    /// <summary>FIKA co-op raid creation route observed by <c>SessionRouteTracker</c>.</summary>
    public const string FikaRaidCreateRoute = "/fika/raid/create";

    /// <summary>FIKA co-op guest join route observed by <c>SessionRouteTracker</c> so guest starts never trigger solo isolation.</summary>
    public const string FikaRaidJoinRoute = "/fika/raid/join";

    /// <summary>FIKA co-op raid leave route observed by <c>SessionRouteTracker</c> to clear active FIKA match state.</summary>
    public const string FikaRaidLeaveRoute = "/fika/raid/leave";

    /// <summary>FIKA co-op player registration route observed by <c>SessionRouteTracker</c> to detect guest spectators (<c>isSpectator: true</c>).</summary>
    public const string FikaUpdateAddPlayerRoute = "/fika/update/addplayer";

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
    /// Maximum lifetime (<c>6</c> hours) for an active FIKA match across chained map-to-map transits
    /// if a match terminates abnormally without <c>/fika/raid/leave</c> or <c>/client/match/local/end</c>.
    /// </summary>
    public const int FikaActiveMatchMaxHours = 6;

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

    /// <summary>Default <c>wishlistKeyBoostMultiplier</c> (<c>2.5</c>) when <c>enableWishlistKeyBoost</c> is enabled.</summary>
    public const double DefaultWishlistKeyBoostMultiplier = 2.5;

    /// <summary>Minimum allowed value (<c>1.0</c>) when sanitizing <c>wishlistKeyBoostMultiplier</c>.</summary>
    public const double MinWishlistKeyBoostMultiplier = 1.0;

    /// <summary>
    /// Full-strength unowned wishlist key budget (<c>8</c> target-eligible keys per player and across a FIKA squad)
    /// above which per-key wishlist bonuses taper smoothly so bulk-starring keys never inflates container or world key volume.
    /// </summary>
    public const int MaxEffectiveWishlistKeys = 8;

    /// <summary>Default <c>badLuckGraceRaids</c> (<c>3</c>) dry raids before Bad-Luck Protection begins scaling.</summary>
    public const int DefaultBadLuckGraceRaids = 3;

    /// <summary>Minimum allowed value (<c>0</c>) when sanitizing <c>badLuckGraceRaids</c>.</summary>
    public const int MinBadLuckGraceRaids = 0;

    /// <summary>Default <c>badLuckStepPerRaid</c> (<c>0.5</c>) added per eligible dry raid past <c>badLuckGraceRaids</c>.</summary>
    public const double DefaultBadLuckStepPerRaid = 0.5;

    /// <summary>Minimum allowed value (<c>0.0</c>) when sanitizing <c>badLuckStepPerRaid</c>.</summary>
    public const double MinBadLuckStepPerRaid = 0.0;

    /// <summary>Default <c>badLuckMaxMultiplier</c> (<c>5.0</c>) capping Bad-Luck Protection scaling.</summary>
    public const double DefaultBadLuckMaxMultiplier = 5.0;

    /// <summary>Minimum allowed value (<c>1.0</c>) when sanitizing <c>badLuckMaxMultiplier</c>.</summary>
    public const double MinBadLuckMaxMultiplier = 1.0;

    /// <summary>
    /// Minimum raid play time (<c>180.0</c> seconds = 3 minutes) required for <c>KILLED</c> or <c>MISSINGINACTION</c>
    /// exits to count toward Bad-Luck Protection dry streaks (preventing fast suicide farming).
    /// </summary>
    public const double BadLuckMinDeathPlayTimeSeconds = 180.0;

    /// <summary>
    /// Effective Stage 3 combined smart-rule ceiling floor (<c>30.0x</c>) applied strictly to keys receiving an active
    /// Bad-Luck Protection boost when <c>enableBadLuckProtection</c> is enabled, preventing <c>maxCombinedKeyMultiplier</c>
    /// (<c>15.0x</c>) from prematurely clipping stacked Level * Quest * Wishlist * Bad-Luck ramps.
    /// </summary>
    public const double BadLuckCeilingFloorMultiplier = 30.0;

    /// <summary>
    /// All 7 curated Marked Room key template IDs excluded from Bad-Luck Protection by default when
    /// <c>badLuckIncludeMarkedAndKeycards</c> is <c>false</c> (structural ID set with zero dependence on
    /// <c>MaximumNumberOfUsage</c> mutated by durability mods like SVM or UnbreakableKeys).
    /// </summary>
    public static readonly FrozenSet<MongoId> MarkedKeyIds = new HashSet<MongoId>
    {
        new("63a3a93f8a56922e82001f5d"), // Abandoned factory marked key
        new("5780cf7f2459777de4559322"), // Dorm room 314 marked key
        new("64ccc25f95763a1ae376e447"), // Mysterious room marked key
        new("5d80c60f86f77440373c4ece"), // RB-BK marked key
        new("5ede7a8229445733cb4c18e2"), // RB-PKPM marked key
        new("5d80c62a86f7744036212b3f"), // RB-VO marked key
        new("62987dfc402c7f69bf010923"), // Substation marked key
    }.ToFrozenSet();

    /// <summary>
    /// Maximum allowed value (<c>1000.0</c>) for individual entries in <c>keyMultipliers</c>,
    /// preventing <c>Infinity</c>/<c>NaN</c> float overflow while supporting aggressive per-key boosts.
    /// </summary>
    public const double MaxPerKeyMultiplier = 1000.0;

    /// <summary>
    /// Maximum number of resolved <c>&lt;Name&gt; (&lt;Id&gt;)</c> entries echoed inline per <c>PostLoad</c>
    /// summary/diagnostic log line before summarizing remaining entries as <c>(+N more)</c>.
    /// </summary>
    public const int MaxStartupOverridePreviewEntries = 10;

    /// <summary>Divisor (<c>100.0</c>) converting <c>targetKeysPer100Containers</c> into expected keys per container.</summary>
    public const double PerHundredContainersDivisor = 100.0;

    /// <summary>
    /// Safety ceiling (<c>0.95</c> = 95% per-slot key share) on <c>s0 = target / (100 * E_cal[N])</c> so high-density
    /// presets (<c>Maniac</c> <c>s0 = 118 / 215 = 0.5488</c>) remain unclipped while odds ratio <c>rho0 = s0 / (1 - s0)</c>
    /// stays finite (<c>&lt;= 19.0</c>) and never divides by zero.
    /// </summary>
    public const double MaxContainerPerSlotKeyShare = 0.95;

    /// <summary>
    /// Upper clamp (<c>1e30</c>) on emitted container item weights—comfortably below <see cref="float.MaxValue"/>
    /// (<c>3.4e38</c>) so casting to <c>float?</c> in SPT 5.0's <c>ItemDistribution</c> never produces <c>Infinity</c>.
    /// </summary>
    public const double MaxEmittedPoolWeight = 1e30;

    /// <summary>
    /// Minimum weight epsilon (<c>1e-9</c>) required to emit a key entry into <c>StaticLootDetails.ItemDistribution</c>,
    /// keeping zeroed tiers (<c>Common</c> in Safes, <c>cap=1</c> keys) completely absent from container pools.
    /// </summary>
    public const double MinEmittedPoolWeightEpsilon = 1e-9;

    /// <summary>
    /// Vanilla EFT Jacket &amp; Filing Cabinet Drawer grid width/height (<c>2x2</c> cells), preserved on
    /// <c>Hardcore</c>, <c>Balanced</c>, and <c>Casual</c>.
    /// </summary>
    public const int VanillaJacketGridCells = 2;

    /// <summary>Classic <c>v1.7.0</c> tribute Jacket grid width/height (<c>3x3</c> cells) used by <see cref="ManiacPreset"/>.</summary>
    public const int ManiacJacketGridCells = 3;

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
    /// to retain its native share floor while unowned (Customs <c>Dead Scav</c> <c>Unknown key</c> is <c>2.398%</c>).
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

    /// <summary>Default <c>icebreaker</c> map multiplier (<c>1.25x</c>) rewarding Boreas story progression.</summary>
    public const double DefaultIcebreakerMapMultiplier = 1.25;

    /// <summary>Canonical map ID for EFT 1.0's throwaway Ground Zero tutorial (<c>sandbox_start</c>).</summary>
    public const string TutorialSandboxStartMapId = "sandbox_start";

    /// <summary>Built-in default per-map container key multipliers.</summary>
    public static readonly FrozenDictionary<string, double> DefaultMapMultipliers =
        new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase)
        {
            ["customs"] = DefaultCustomsMapMultiplier,
            ["laboratory"] = DefaultLaboratoryMapMultiplier,
            ["labyrinth"] = DefaultLabyrinthMapMultiplier,
            ["icebreaker"] = DefaultIcebreakerMapMultiplier,
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Maps EFT internal location IDs / folder names (<c>bigmap</c>, <c>rezervbase</c>, <c>sandbox</c>,
    /// <c>tarkovstreets</c>, etc.) 1-to-1 to user-friendly config slugs so users can write either <c>"bigmap"</c>
    /// or <c>"customs"</c> inside <c>mapMultipliers</c> without collapsing per-variant overrides.
    /// </summary>
    public static readonly FrozenDictionary<string, string> MapIdToFriendlySlug =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["bigmap"] = "customs",
            ["factory4_day"] = "factory_day",
            ["factory4_night"] = "factory_night",
            ["factory_event"] = "factory_event",
            ["icebreaker"] = "icebreaker",
            ["interchange"] = "interchange",
            ["laboratory"] = "laboratory",
            ["laboratory_dark"] = "laboratory_dark",
            ["laboratory_event"] = "laboratory_event",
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
    /// Parent map slug inherited by map variants when neither the variant ID nor its friendly slug has an
    /// explicit override in <c>mapMultipliers</c>.
    /// </summary>
    public static readonly FrozenDictionary<string, string> MapVariantMultiplierParent =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["laboratory_dark"] = "laboratory",
            ["laboratory_event"] = "laboratory",
        }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Parent map IDs matched for home-map affinity when playing on map variants (<c>laboratory_dark</c>,
    /// <c>laboratory_event</c>, and <c>factory_event</c>).
    /// </summary>
    public static readonly FrozenDictionary<string, FrozenSet<string>> MapVariantHomeMapTargets =
        new Dictionary<string, FrozenSet<string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["laboratory_dark"] = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "laboratory" }
                .ToFrozenSet(StringComparer.OrdinalIgnoreCase),
            ["laboratory_event"] = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "laboratory" }
                .ToFrozenSet(StringComparer.OrdinalIgnoreCase),
            ["factory_event"] = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "factory4_day", "factory4_night" }
                .ToFrozenSet(StringComparer.OrdinalIgnoreCase),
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
    /// <c>Maniac</c> preset Jacket item-count distribution (<c>[1: 20%, 2: 50%, 3: 25%, 4: 5%]</c>; <c>E[N] = 2.15</c>)
    /// on <c>3x3</c> Jackets (<c>MaxCount = 9</c>), keeping <c>~101%</c> of vanilla Jacket barter loot alongside <c>118.0/100</c> keys.
    /// </summary>
    public static readonly IReadOnlyList<ItemCountWeight> ManiacJacketItemCounts =
    [
        new(Count: 1, RelativeProbability: 200f),
        new(Count: 2, RelativeProbability: 500f),
        new(Count: 3, RelativeProbability: 250f),
        new(Count: 4, RelativeProbability: 50f)
    ];

    /// <summary>
    /// <c>Maniac</c> preset Duffle Bag item-count distribution (<c>[1: 15%, 2: 35%, 3: 35%, 4: 15%]</c>; <c>E[N] = 2.50</c>)
    /// on <c>4x3</c> Duffles (<c>MaxCount = 4</c>), keeping <c>~93%</c> of vanilla Duffle barter loot alongside <c>63.0/100</c> keys.
    /// </summary>
    public static readonly IReadOnlyList<ItemCountWeight> ManiacDuffleBagItemCounts =
    [
        new(Count: 1, RelativeProbability: 150f),
        new(Count: 2, RelativeProbability: 350f),
        new(Count: 3, RelativeProbability: 350f),
        new(Count: 4, RelativeProbability: 150f)
    ];

    /// <summary>
    /// <c>Maniac</c> preset Dead Scav item-count distribution (<c>[3: 10%, 4: 22%, 5: 30%, 6: 22%, 7: 11%, 8: 5%]</c>; <c>E[N] = 5.17</c>)
    /// on SPT 5.0 <c>5x5</c> Dead Scavs (<c>MaxCount = 8</c>), keeping <c>~93–95%</c> of vanilla Scav non-key loot alongside <c>93.0/100</c> keys.
    /// </summary>
    public static readonly IReadOnlyList<ItemCountWeight> ManiacDeadScavItemCounts =
    [
        new(Count: 3, RelativeProbability: 100f),
        new(Count: 4, RelativeProbability: 220f),
        new(Count: 5, RelativeProbability: 300f),
        new(Count: 6, RelativeProbability: 220f),
        new(Count: 7, RelativeProbability: 110f),
        new(Count: 8, RelativeProbability: 50f)
    ];

    public static readonly ContainerDistributionSettings VanillaContainerDistribution = new(
        OverrideLootDistribution: false,
        MinCellsH: VanillaJacketGridCells,
        MinCellsV: VanillaJacketGridCells,
        JacketsItemCounts: null,
        DuffleBagsItemCounts: null,
        DeadScavsItemCounts: null);

    /// <summary>Built-in <c>Hardcore</c> preset definition.</summary>
    public static readonly PresetDefinition HardcorePreset = new(
        Name: PresetName.Hardcore,
        Distribution: VanillaContainerDistribution,
        SmartRules: new SmartRulesSettings(
            EnableLevelScaling: true,
            LevelCurve: new LevelCurveSettings(
                MinLevel: 1,
                FullLevel: 32,
                MaxLevel: 48,
                RareAtMin: 0.40,
                SuperRareAtMin: 0.15,
                UltraRareAtMin: 0.05,
                KeycardAtMin: 0.10,
                HighTierAtMax: 1.15),
            EnableHomeMapBoost: true,
            HomeMapBoostMultiplier: 2.2,
            EnableOwnedKeyDampening: false,
            OwnedKeyMultiplier: 1.0,
            ExemptKeycardsAndLimitedKeys: true,
            EnableQuestKeyBoost: true,
            QuestKeyBoostMultiplier: 2.0),
        LooseLoot: new LooseLootSettings(
            EnableLooseKeyBoost: true,
            LooseKeyMultiplier: 3.0,
            MaxLooseKeyProbability: 0.15),
        TargetKeysPer100: new TargetKeysPer100Settings(
            Jacket: 10.0,
            DuffleBag: 2.5,
            DeadScav: 2.0,
            FilingCabinetDrawer: 4.8,
            Safe: 2.5),
        TierRatios: new TierRatiosSettings(
            Key: new RarityWeightsSettings(NotExist: 1.0, Common: 1.0, Rare: 0.50, SuperRare: 0.18, UltraRare: 0.025),
            Keycard: new RarityWeightsSettings(NotExist: 0.12, Common: 0.12, Rare: 0.10, SuperRare: 0.06, UltraRare: 0.0),
            SafeKey: new RarityWeightsSettings(NotExist: 0.0, Common: 0.0, Rare: 0.50, SuperRare: 0.22, UltraRare: 0.05),
            SafeKeycard: new RarityWeightsSettings(NotExist: 0.0, Common: 0.0, Rare: 0.12, SuperRare: 0.08, UltraRare: 0.025)));

    /// <summary>Built-in <c>Balanced</c> (default) preset definition.</summary>
    public static readonly PresetDefinition BalancedPreset = new(
        Name: PresetName.Balanced,
        Distribution: VanillaContainerDistribution,
        SmartRules: new SmartRulesSettings(
            EnableLevelScaling: true,
            LevelCurve: new LevelCurveSettings(
                MinLevel: 1,
                FullLevel: 22,
                MaxLevel: 42,
                RareAtMin: 0.60,
                SuperRareAtMin: 0.30,
                UltraRareAtMin: 0.12,
                KeycardAtMin: 0.20,
                HighTierAtMax: 1.25),
            EnableHomeMapBoost: true,
            HomeMapBoostMultiplier: 1.6,
            EnableOwnedKeyDampening: true,
            OwnedKeyMultiplier: 0.65,
            ExemptKeycardsAndLimitedKeys: true,
            EnableQuestKeyBoost: true,
            QuestKeyBoostMultiplier: 3.0),
        LooseLoot: new LooseLootSettings(
            EnableLooseKeyBoost: true,
            LooseKeyMultiplier: 4.0,
            MaxLooseKeyProbability: 0.15),
        TargetKeysPer100: new TargetKeysPer100Settings(
            Jacket: 15.0,
            DuffleBag: 3.5,
            DeadScav: 2.5,
            FilingCabinetDrawer: 5.5,
            Safe: 3.5),
        TierRatios: new TierRatiosSettings(
            Key: new RarityWeightsSettings(NotExist: 1.0, Common: 1.0, Rare: 0.55, SuperRare: 0.22, UltraRare: 0.05),
            Keycard: new RarityWeightsSettings(NotExist: 0.15, Common: 0.15, Rare: 0.12, SuperRare: 0.08, UltraRare: 0.0),
            SafeKey: new RarityWeightsSettings(NotExist: 0.0, Common: 0.0, Rare: 0.50, SuperRare: 0.28, UltraRare: 0.10),
            SafeKeycard: new RarityWeightsSettings(NotExist: 0.0, Common: 0.0, Rare: 0.15, SuperRare: 0.12, UltraRare: 0.05)));

    /// <summary>Built-in <c>Casual</c> preset definition.</summary>
    public static readonly PresetDefinition CasualPreset = new(
        Name: PresetName.Casual,
        Distribution: new ContainerDistributionSettings(
            OverrideLootDistribution: true,
            MinCellsH: VanillaJacketGridCells,
            MinCellsV: VanillaJacketGridCells,
            JacketsItemCounts: CasualJacketItemCounts,
            DuffleBagsItemCounts: null,
            DeadScavsItemCounts: null),
        SmartRules: new SmartRulesSettings(
            EnableLevelScaling: true,
            LevelCurve: new LevelCurveSettings(
                MinLevel: 1,
                FullLevel: 16,
                MaxLevel: 34,
                RareAtMin: 0.75,
                SuperRareAtMin: 0.50,
                UltraRareAtMin: 0.30,
                KeycardAtMin: 0.40,
                HighTierAtMax: 1.35),
            EnableHomeMapBoost: true,
            HomeMapBoostMultiplier: 3.0,
            EnableOwnedKeyDampening: true,
            OwnedKeyMultiplier: 0.45,
            ExemptKeycardsAndLimitedKeys: true,
            EnableQuestKeyBoost: true,
            QuestKeyBoostMultiplier: 4.0),
        LooseLoot: new LooseLootSettings(
            EnableLooseKeyBoost: true,
            LooseKeyMultiplier: 8.0,
            MaxLooseKeyProbability: 0.25),
        TargetKeysPer100: new TargetKeysPer100Settings(
            Jacket: 28.0,
            DuffleBag: 8.0,
            DeadScav: 6.0,
            FilingCabinetDrawer: 9.5,
            Safe: 8.0),
        TierRatios: new TierRatiosSettings(
            Key: new RarityWeightsSettings(NotExist: 1.0, Common: 1.0, Rare: 0.60, SuperRare: 0.28, UltraRare: 0.07),
            Keycard: new RarityWeightsSettings(NotExist: 0.20, Common: 0.20, Rare: 0.15, SuperRare: 0.10, UltraRare: 0.025),
            SafeKey: new RarityWeightsSettings(NotExist: 0.0, Common: 0.0, Rare: 0.50, SuperRare: 0.30, UltraRare: 0.14),
            SafeKeycard: new RarityWeightsSettings(NotExist: 0.0, Common: 0.0, Rare: 0.15, SuperRare: 0.14, UltraRare: 0.07)));

    /// <summary>Built-in <c>Maniac</c> (Safe Classic <c>v1.7.0</c> Tribute) preset definition.</summary>
    public static readonly PresetDefinition ManiacPreset = new(
        Name: PresetName.Maniac,
        Distribution: new ContainerDistributionSettings(
            OverrideLootDistribution: true,
            MinCellsH: ManiacJacketGridCells,
            MinCellsV: ManiacJacketGridCells,
            JacketsItemCounts: ManiacJacketItemCounts,
            DuffleBagsItemCounts: ManiacDuffleBagItemCounts,
            DeadScavsItemCounts: ManiacDeadScavItemCounts),
        SmartRules: new SmartRulesSettings(
            EnableLevelScaling: false,
            LevelCurve: new LevelCurveSettings(
                MinLevel: 1,
                FullLevel: 10,
                MaxLevel: 25,
                RareAtMin: 1.0,
                SuperRareAtMin: 1.0,
                UltraRareAtMin: 1.0,
                KeycardAtMin: 1.0,
                HighTierAtMax: 1.0),
            EnableHomeMapBoost: true,
            HomeMapBoostMultiplier: 1.6,
            EnableOwnedKeyDampening: false,
            OwnedKeyMultiplier: 1.0,
            ExemptKeycardsAndLimitedKeys: true,
            EnableQuestKeyBoost: true,
            QuestKeyBoostMultiplier: 3.0),
        LooseLoot: new LooseLootSettings(
            EnableLooseKeyBoost: true,
            LooseKeyMultiplier: 8.0,
            MaxLooseKeyProbability: 0.25),
        TargetKeysPer100: new TargetKeysPer100Settings(
            Jacket: 118.0,
            DuffleBag: 63.0,
            DeadScav: 93.0,
            FilingCabinetDrawer: 5.5,
            Safe: 8.0),
        TierRatios: new TierRatiosSettings(
            Key: new RarityWeightsSettings(NotExist: 1.0, Common: 1.0, Rare: 0.90, SuperRare: 0.75, UltraRare: 0.50),
            Keycard: new RarityWeightsSettings(NotExist: 0.85, Common: 0.85, Rare: 0.85, SuperRare: 0.85, UltraRare: 0.60),
            SafeKey: new RarityWeightsSettings(NotExist: 0.0, Common: 0.0, Rare: 0.85, SuperRare: 0.75, UltraRare: 0.55),
            SafeKeycard: new RarityWeightsSettings(NotExist: 0.0, Common: 0.0, Rare: 0.85, SuperRare: 0.85, UltraRare: 0.65)));

    /// <summary>Returns the canonical <see cref="PresetDefinition"/> for a built-in preset (fallback: <see cref="BalancedPreset"/>).</summary>
    public static PresetDefinition GetPresetDefinition(PresetName preset) => preset switch
    {
        PresetName.Hardcore => HardcorePreset,
        PresetName.Casual => CasualPreset,
        PresetName.Maniac => ManiacPreset,
        _ => BalancedPreset,
    };
}
