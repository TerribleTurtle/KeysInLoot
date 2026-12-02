# Changelog

## [3.0.0]

> **SPT `4.1.x` (`.NET 10`) · Server-Only *(FIKA Host Only)* · Mid-Wipe Safe**
> Extract `DynamicKeyLoot-3.0.0.zip` directly into your **SPT server folder** (containing `SPT.Server.exe`, typically `<Game_Root>/SPT/`, creating `user/mods/DynamicKeyLoot/`).

### Highlights
* **Self-Calibrating Container Engine (`Balanced` Default):** Makes all **217 tradable keys & keycards** findable across **Jackets** (including Labyrinth), **Filing Cabinet Drawers**, **Duffle Bags**, **Safes** (excluding Streets' cash-only teller drawer), and **Dead Scavs** (including Labyrinth) across all 13 maps plus modded maps without crowding out standard barter loot.
* **Curated 4-Tier Key Catalog:** Hand-sorted `Common`, `Rare`, `SuperRare`, and `Apex` tiers keep low-value closet keys out of Safes, restrict Colored Keycards to Safes and world spawns on `Hardcore`/`Balanced` (unlocked across all containers on `Casual`), and auto-discover modded keys and durability overrides.
* **Adaptive Raid-Time Smart Rules (Solo & FIKA Co-op):**
  * **Level Progression:** Shifts key quality upward with PMC/party level without lowering Level-1 total key counts.
  * **Home-Map Affinity:** Tilts container drops toward keys that unlock doors on the map you are raiding.
  * **Anti-Duplicate Dampening:** Trims already-owned standard keys (`-35%` Balanced, `-55%` Casual, **Off** on Hardcore) while sparing `1`-use keys, worn keys (`<= 2` uses left), Keycards, and jackpot keys.
  * **Quest Boost & Baseline Protection:** Boosts unowned active quest keys and keeps Customs Dead Scav's baseline `Unknown key` chance while unowned—even when multipliers are set to `0`.
  * **World Loose Key Revival & Single-Copy Guard:** Smoothly lifts ultra-low `0.05%–0.3%` world key spawns while leaving generous spots, guaranteed spawns, and mixed GPU/LedX pools untouched, and keeps `1`-per-raid world keys (*Relaxation*, *Skybridge*, *Labs residential*) out of containers globally.
* **Optional Self-Found Flea & Fence Bans:** Includes opt-in `banKeysFromFlea` and `banKeysFromFence` toggles (`false` by default) for self-found key progression without disabling the rest of the Flea Market.

### Presets at a Glance

| Preset | Container Odds *(Jacket · Drawer · Duffle · Safe · Dead Scav)* | Full Rarity By | Owned Duplicates | Quest & Map Boost | Loose World Spawns |
| :--- | :--- | :---: | :---: | :---: | :---: |
| **Hardcore** | `~1 in 10` · `~1 in 21` · `~1 in 40` · `~1 in 40` · `~1 in 50` | **Level 32** | **Kept** | `2x` quest · `2.2x` map | `3x` *(up to 15%)* |
| **Balanced** *(Default)* | `~1 in 7` · `~1 in 18` · `~1 in 29` · `~1 in 29` · `~1 in 40` | **Level 22** | **35% fewer** | `3x` quest · `1.6x` map | `4x` *(up to 15%)* |
| **Casual** | `~1 in 4` · `~1 in 11` · `~1 in 13` · `~1 in 13` · `~1 in 17` *(+Colored cards)* | **Level 16** | **55% fewer** | `4x` quest · `3x` map | `8x` *(up to 25%)* |
| **Custom** | Custom per-container rates | Configurable | Configurable | Configurable | Configurable |

<details>
<summary><strong>Technical Details & Architecture</strong></summary>

* **Thread-Safe `LazyLoad` Transforms & `ConditionalWeakTable` Baselines:** `ContainerLootFeature` and `LooseLootFeature` return shallow-cloned `StaticLoot`/`StaticLootDetails` and `LooseLoot`/`Spawnpoint`/`LooseLootItemDistribution` views from immutable `ConditionalWeakTable` baselines, fast-skipping non-key loose world spawns before `Dictionary`/`ToArray` allocations, preventing concurrent mutation races, and restoring baseline pools on `wNonKey <= 0` or `eCal <= 0`.
* **Two-Phase Load Ordering & Late-Load (`500,001..999,999`) Compatibility:** `EarlyPlugin` (`499,900`, before `HandbookCallbacks`) and `LatePlugin` (`1,000,000`, `PostLoad`) re-hydrate `KeyCatalog` atomically, refresh `ContainerGridFeature.RefreshPostLoad()` non-destructively, sync opt-in `banKeysFromFlea` and `banKeysFromFence` across early and late-loaded keys, and warn on unmatched `mapMultipliers` keys.
* **Dynamic `cap=1` Detection & Zero-Warning Loose Omission:** Scans live `LocationConfig.LootMaxSpawnLimits == 1` dynamically across `WeightPipeline` and `ApplyFocusedNativeQuestFloors`, and omits non-guaranteed zero-probability Pure Key loose spawnpoints (`ownedKeyMultiplier == 0.0`) so SPT's `ProbabilityObjectArray.DrawAndRemove` produces zero `NaN` warnings.
* **Non-Destructive `ConfigLoader`, `SessionRouteTracker` & Deterministic Zip:** Writes `config.jsonc` only when missing and falls back to `Balanced` defaults in memory without overwriting broken or outdated `config.jsonc` files; observes `/client/game/start` alongside `/client/match/local/start`, `/fika/raid/create`, and `/client/game/logout` (whole-Unix-second truncation, 20m TTL eviction, reflection-null fail-open); warns on unknown `[JsonExtensionData]` fields; and ships a 6-entry deterministic POSIX archive including `LICENSE`.

</details>
