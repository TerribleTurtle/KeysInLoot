# Changelog

## [3.0.0]

> **Compatibility:** For SP-Tushonka / SPT `4.1.x` on `.NET 10` (`~4.1.0`). *(Users on SPT `4.0.x` should continue using `v2.1.4`).*
>
> **Rebrand & Upgrading:** **KeysInLootExtended** is now **Dynamic Key Loot** (`ModGuid`: `com.terribleturtle.dynamickeyloot`, folder: `SPT_Runtime/user/mods/DynamicKeyLoot/`). Delete any old `SPT_Runtime/user/mods/KeysInLootExtended` folder before extracting into `<SPT_Root>/SPT_Runtime/`. Older `config.jsonc` files are backed up automatically without overwriting prior backups and upgraded to `configVersion: 4` on `Balanced` (preserving `"enabled": false` if disabled).

### Player Changes
* **Works Out of the Box on `Balanced` (Plus `Hardcore`, `Casual`, and `Custom`):** Replaces static per-map config files with a self-calibrating key engine across **Jackets** (including Labyrinth), **Filing Cabinet Drawers**, **Duffle Bags**, **Safes** (excluding Streets' cash-only bank teller drawer), and **Dead Scavs** (including Labyrinth) on all 13 maps plus modded maps.
* **Vanilla `2x2` Grids, Prices & Cultist Circle Safe:** Built-in presets leave `2x2` Jacket grids and `1.0x` Handbook/Flea/Trader key prices untouched by default so Hideout Cultist Circle `350k`/`400k RUB` sacrifices, item-valuation tooltips, and `Live Flea Prices` stay intact (`Casual` uses 28% 2-item Jacket rolls on the untouched `2x2` grid so extra keys do not crowd out barter loot).
* **Curated 4-Tier Key Catalog (All 217 Keys & Keycards):** Sorts every tradable EFT key into `Common`, `Rare`, `SuperRare`, and `Apex` tiers with verified door-unlock map mappings, excludes `Common` keys from Safes, keeps Colored Keycards in Safes and world spawns on `Hardcore`/`Balanced` (unlocked everywhere on `Casual`), and auto-detects early and late-loaded third-party modded keys and durability overrides.
* **Raid-Time Smart Rules (Solo & FIKA Co-op):**
  * **Level Progression:** Shifts key quality upward as you level without reducing total Level-1 key drop rates.
  * **Home-Map Affinity:** Tilts container drops toward keys that unlock doors on the map you are raiding while keeping overall key rates steady.
  * **Anti-Duplicate Dampening:** Trims already-owned standard keys (`-35%` Balanced, `-55%` Casual, **Off** on Hardcore for Therapist/Cultist Circle fodder) while sparing `1`-use keys, worn keys (`<= 2` uses left), Keycards, and jackpot/limited-use keys.
  * **Active Quest Boost & Quest-Floor Protection:** Boosts unowned keys for `Started` quests and preserves Customs `Dead Scav`'s `Unknown key` floor while unowned—even if you zero container, map, or global multipliers.
  * **Revived World Loose Key Spawns & `cap=1` Protection:** Smoothly lifts broken `0.05%–0.3%` static key hooks while leaving generous hooks, guaranteed spawns, and Mixed GPU/LedX spawns untouched, and keeps single-copy world keys (*Relaxation*, *Skybridge*, *Labs residential*, plus any modded `cap=1` keys) out of containers globally.
  * **FIKA Co-op Support:** Server-host-only install that averages active human squadmates' levels, ignores Headless hosts, clears logout flags on re-login (`/client/game/start`), and isolates solo raids automatically.

<details>
<summary><strong>Technical Details</strong></summary>

* **Thread-Safe `LazyLoad` Transforms & `ConditionalWeakTable` Baselines:** `ContainerLootFeature` and `LooseLootFeature` return shallow-cloned `StaticLoot`/`StaticLootDetails` and `LooseLoot`/`Spawnpoint`/`LooseLootItemDistribution` views derived from immutable `ConditionalWeakTable` baselines, preventing concurrent in-place mutation races when `LazyLoad<T>` returns shared cached objects and restoring vanilla pools on `wNonKey <= 0` or `eCal <= 0`.
* **Three-Phase Load Ordering & Late-Load (`500,001..999,999`) Compatibility:** `EarlyPlugin` (`499,900`), `PostRagfairPlugin` (`900,100`), and `LatePlugin` (`1,000,000`) reconcile custom price multipliers cleanly with `RagfairCallbacks` and `LiveFleaPrices` (`999,998`). At `PostLoad`, `KeyCatalog` re-hydrates atomically (preserving pre-Economy Handbook prices when `traderPriceMultiplier != 1.0`), `ContainerGridFeature.RefreshPostLoad()` captures late grid resizes and custom containers non-destructively without losing pre-mod vanilla areas, and unmatched `mapMultipliers` keys emit startup warnings.
* **Dynamic `cap=1` Detection & Zero-Warning Loose Omission:** Scans live `LocationConfig.LootMaxSpawnLimits == 1` dynamically across both `WeightPipeline` and `ApplyFocusedNativeQuestFloors`, and omits non-guaranteed zero-probability Pure Key loose spawnpoints (`ownedKeyMultiplier == 0.0`) so SPT's `ProbabilityObjectArray.DrawAndRemove` produces zero `NaN` warnings.
* **Hardened `SessionRouteTracker`, `ConfigLoader` & Packaging:** Observes `/client/game/start` alongside `/client/match/local/start`, `/fika/raid/create`, and `/client/game/logout`; truncates logout markers to whole Unix seconds with 20-minute TTL eviction; fails open if `ProfileActivityService._activeProfiles` reflection is unavailable; wraps `ConfigProvider` construction in a catch-and-log boundary; distinguishes `v5+` unsupported configs from legacy configs; warns on built-in IDs in `custom.customContainerTargets` and unknown `[JsonExtensionData]` fields (including `ItemCountWeight`); includes `LICENSE` in the 6-entry deterministic POSIX release zip; and gates live `SPT_Data` parity tests with explicit `[SptDataFact]` skipping.

</details>

## [2.2.0]

### SP-Tushonka / SPT 4.1.x Migration (.NET 10)
* **SPT / SP-Tushonka 4.1.6 Compatibility**: Upgraded the target framework from `.NET 9` (`net9.0`) to `.NET 10` (`net10.0`) and updated server dependencies to `SPTushonka.Common`, `SPTushonka.DI`, and `SPTushonka.Server.Core` (`4.1.6`). *(Users still running SPT 4.0.13 should continue using `v2.1.4`).*
* **4.1 Mod Metadata & Async Lifecycle**: Migrated `ModMetadata` to the new `IModMetadata` interface (`~4.1.0`) and updated `KeysInLootExtendedPlugin` to `IOnLoad.OnLoadAsync(CancellationToken)` at `OnLoadOrder.Routers + 2` (`400002`), ensuring key price adjustments and Fence blacklisting run before `HandbookCallbacks`, `TraderCallbacks`, and `RagfairCallbacks` initialize startup caches.
* **Direct Table & Config Dependency Injection**: Migrated `LootInjectionService`, `ItemPriceService`, and `ContainerGridService` from the removed 4.0 `DatabaseServer` and `ConfigServer` wrappers to direct 4.1 constructor injection of `TemplateTable`, `LocationTable`, and `TraderConfig`.
* **Strongly-Typed Map Discovery**: Replaced dynamic reflection over `db.Locations` with `LocationTable.GetDictionary()`, eliminating runtime binder overhead while preserving dynamic map discovery and `LazyLoad<T>` static loot transformers.
* **End-to-End Integration Tests & Automated CI/CD**: Added 23 headless 4.1.6 unit and end-to-end tests verifying `LazyLoad<T>` static loot injection, all 9 profiles, all 13 `locations/*.jsonc` configs, Fence blacklisting, and assembly version sync, alongside an automated GitHub Actions CI/CD release pipeline.

### Bug Fixes & Hardening
* **Release Archive Structure Fix**: Fixed `release.ps1` so the generated `.zip` packages `user/mods/KeysInLootExtended/` directly at the archive root for clean drag-and-drop extraction into the SPT directory.
* **Abstract Baseclass Node Exclusion**: Filtered out abstract EFT template category nodes (`item.Type == "Node"` such as `Key`, `Keycard`, and `KeyMechanical`) and self-matching baseclass IDs so abstract category nodes are never injected into static container pools.
* **Map Keycard Calibration & Independent Ratio Scaling**: Calibrated `"keycard"` weights across all 13 `locations/*.jsonc` files to the `Balanced` 30% / 37.5% keycard-to-key ratio and updated `ScaleLocationConfig` to scale container keycards against `Config.KeycardWeight` baselines (`60/60/30/15`) rather than mechanical key baselines (`200/200/100/40`).
* **Zero-Weight Disable Preservation**: Fixed `ScaleRarity` so setting a rarity weight to `0` in `Custom` mode preserves `0` across map location configs instead of clamping up to `1`.
* **Non-Shrinking Container Grid Expansion**: Updated `ContainerGridService` to respect `overrideLootDistribution: false` and expand container dimensions via `Math.Max(existing, target)`, growing `2x2` Jackets to `3x3` without shrinking vanilla `3x4` Duffle Bags or `4x4` Dead Scavs.
* **Minimum 1-Rouble Price Floor & Multiplier Guard**: Clamped positive scaled key prices in `ItemPriceService` to at least `1` rouble so low-value keys cannot round to `0` and break Flea Market fee calculations, and hardened `SanitizeMultiplier` against `-Infinity`.
* **LazyLoad Callback & Malformed ID Resilience**: Added exception boundaries inside `StaticLoot.AddTransformer` callbacks and `MongoId` parent-chain traversal, and prevented empty custom count-distribution arrays from wiping container loot pools.

## [2.1.4]

### Bug Fixes
* **Labyrinth Location Config**: Added the missing `Labyrinth` entry to the internal location ID mapping. The hand-tuned `labyrinth.jsonc` config was silently ignored on case-sensitive filesystems (Linux). Note: Labyrinth does not have vanilla Jackets, Duffles, or Dead Scavs, so this only affects modded Labyrinth setups.
* **NotExist Location Scaling Denominator**: Fixed the `ScaleLocationConfig` dynamic ratio calculation using `60` instead of `200` as the Balanced baseline for `NotExist` weights. This caused remaining unmapped `Not_exist` keys to have their location-scaled weights inflated by 3.33×.

### Documentation
* **Corrected Profile Estimates**: Re-calculated all "keys per 100 jackets" estimates using the real SPT 4.0.13 vanilla database (226 keys: 55 Common, 81 Rare, 89 Superrare). Previous estimates were based on outdated SPT 3.11.3 assumptions and significantly underestimated most profiles.

## [2.1.3]

### Features & Balancing
* **New Preset: "Generous" (The Best of Both Worlds)**: Added a new `Generous` profile at position 3, providing a hybrid of Bountiful's volume and Refined's quality skew.
* **Profile Renumbering**: All numeric profiles have been shifted to accommodate the new Generous profile. (Balanced=1, Bountiful=2, Generous=3, Refined=4, Hardcore=5, MusicManiac=6, Piñata=7, Custom=8, Disabled=9).
* **True Boss Key Rarity (`Not_exist` Mapping)**: Many boss keys (like Shturman's Stash, TerraGroup Storage, and Colored Keycards) are internally flagged as "Not_exist" in the vanilla database. Previously, this meant they defaulted to a 50/50 fallback spawn rate, making them spawn as frequently as standard dorm keys. They have now been mapped to their true logical rarity pools (`Rare`, `Superrare`), fixing the balance.
* **Dynamic Ratio Location Scaling**: Map-specific location configs (like Bigmap) now scale dynamically! Instead of a flat multiplier (like `2.0x`), the mod calculates the exact ratio of your chosen profile against the default "Balanced" baseline. This means if you use a profile like "Refined" that skews heavily toward Rare keys, that exact skew is mathematically applied to the map's native loot density, preserving map uniqueness while perfectly inheriting your custom rarity balance.

### Bug Fixes
* **The "Never-Nerf" Fix**: Removed a bug in the injection engine (`Math.Max`) that prevented profiles from reducing key weights below vanilla rates. "Hardcore Scarcity" and "Refined" can now correctly reduce the spawn rates of common trash keys.
* **Location Scaling Fix (ActiveProfile Desync)**: Fixed a silent bug where `config.ActiveProfile` wasn't being reassigned after numeric normalization. This caused all users on numeric shorthand profiles (e.g., `"1"`) to have their map-specific location scaling silently skipped.
* **Disabled Profile Fix**: Fixed a casing regression where the `Disabled` profile check failed, causing the mod to run using Custom values instead of properly disabling itself.
* **Overflow Normalization Fix**: Fixed the container safe-ceiling normalization logic to explicitly preserve `0`-weight items, preventing disabled vanilla items from being accidentally revived into the loot pool.
* **Vanilla Duplicate Multiplication**: Fixed a bug where keys that had multiple identical entries in the vanilla map table would receive exponential weight multipliers.
* **The Case-Sensitive Switch Exploit**: C# `switch` statements are case-sensitive by default. Fixed a bug where anomalous casing from base game updates (e.g. `"rare"`) would accidentally fall through to the `Not_exist` pool and receive 0 spawn weight. The hot loop now correctly sanitizes strings using `.ToLowerInvariant()`.
* **Infinite Loop Hazard**: Found and patched a severe crash hazard where poorly written custom maps with circular `Parent` item inheritance would throw the mod into a permanent `while` loop on startup, permanently freezing the SPT server.
* **Dynamic Map Crash Hazard**: Wrapped several dynamic JSON evaluations (e.g., `location.StaticLoot`) in `try/catch` blocks. Previously, if a custom map omitted these fields, it would instantly crash the mod with an unhandled `RuntimeBinderException`.
* **Unknown Profile Fallback Leak**: Re-ordered the custom null-safety checks in `ConfigLoaderService`. Previously, a typo in the config file (e.g., `"balaced"`) would correctly trigger the fallback to `"Custom"`, but incorrectly bypass the null array initializations, causing a silent internal failure.
* **Custom Profile Null Safety**: Added fallback safety (`??=`) for the `Custom` profile to prevent a server crash (`NullReferenceException`) when a user explicitly set properties like `keyWeight` to `null` in `config.jsonc`.
* **Zero-Division & Truncation Safety**: Added robust math clamping to the new Dynamic Ratio engine to prevent integer division truncation and fatal zero-division errors.

## [2.0.1]
* **Hotfix:** Restored the missing `banKeysFromFence` setting to the default `config.jsonc` file.

## [2.0.0]

Welcome to the 2.0.0 release of **KeysInLootExtended**!

🟢 **[FULLY SPT 4.x COMPATIBLE]** This mod has been completely rebuilt from the ground up to support the modern SPT 4.x ecosystem.

In standard Escape from Tarkov, many keys and keycards are locked exclusively behind specific bosses or rare map spawns. This mod changes that by allowing *every single key* in the game to spawn naturally inside standard loot containers (Jackets, Duffle Bags, and Dead Scavs).

### Features
* **Every Key Can Spawn:** No more grinding bosses endlessly. Even the rarest keycards now have a tiny chance to spawn in ordinary containers across all maps.
* **Rarity Scaling:** Common dorm keys will spawn frequently, while high-tier loot remains incredibly rare to preserve the game's balance.
* **Container Expansion:** Jackets, Duffle Bags, and Dead Scavs are physically expanded on the inside (to a 3x3 grid by default) to make room for the additional loot without crowding out normal items.
* **Economy Balancing:** Finding more keys shouldn't mean infinite money. The mod automatically scales down Flea Market and Trader sell prices for keys to maintain a stable, realistic economy.
* **Experience Profiles:** Easily customize your gameplay by selecting a profile in the configuration file, ranging from the brutal "Hardcore Scarcity" to an absolute "Bountiful" loot explosion.
* **Fence Economy Management:** Because simulated PMCs will find these valuable keys more often, they will flood Fence's inventory. You can use the `banKeysFromFence` toggle in the configuration to permanently block these keys from Fence's assort.

### Installation
1. Delete any older `KeysInLootExtended` mod folders from your `user/mods/` directory to prevent conflicts.
2. Download `KeysInLootExtended-2.0.0.zip` below.
3. Extract the zip file directly into your SPT `user/mods/` directory.

*A huge thank you to [MusicManiac](https://github.com/MusicManiac/KeysInLoot), the creator of the original "Keys In Loot" mod for the old SPT AKI 3.x system, for pioneering the foundational concept!*
