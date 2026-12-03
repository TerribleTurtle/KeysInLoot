# Changelog

## [2.0.0]

> **SPT `4.1.x` (`.NET 10`) · Server-Only *(FIKA Host Only)* · Mid-Wipe Safe**
> Extract `KeysInLoot-2.0.0.zip` directly into your SPT root folder (the folder containing `EscapeFromTarkov.exe` and `SPT_Runtime/`, creating `SPT_Runtime/user/mods/KeysInLoot/`).

### Highlights
* **Container key drops (`Balanced` default):** Makes all 217 tradable keys and keycards findable across Jackets (including Labyrinth), Filing Cabinet Drawers, Duffle Bags, Safes (excluding Streets' cash-only teller drawer), and Dead Scavs (including Labyrinth). Works on all 13 vanilla maps plus modded maps without pushing out standard barter loot.
* **4-tier key catalog:** Sorts keys into `Common`, `Rare`, `SuperRare`, and `Apex`. Keeps low-value closet keys out of Safes, restricts Colored Keycards to Safes and world spawns on `Hardcore` and `Balanced` (all containers on `Casual` and `Maniac`), and picks up modded keys and durability overrides automatically.
* **Per-raid dynamic rules (Solo & FIKA co-op):** Supports solo raids, player-hosted and Headless FIKA squads, and chained map-to-map transits:
  * **Level scaling:** Shifts key quality upward with PMC/party level while keeping Level-1 total key counts flat (full odds from Level 1 on `Maniac`).
  * **Home-map bias:** Favors keys that unlock doors on the map you are raiding (`1.6x` subtle nudge on Balanced and Maniac, `2.2x` on Hardcore for No-Flea target farming, `3.0x` on Casual).
  * **Anti-duplicate reduction:** Cuts repeat drops of standard keys you already own (`-35%` Balanced, `-55%` Casual, Off on Hardcore and Maniac). Spares `1`-use keys, worn keys (`<= 2` uses left), Keycards, and jackpot keys.
  * **Quest boost & native floor:** Boosts unowned active quest keys and keeps Customs Dead Scav's baseline `Unknown key` chance while unowned, even if multipliers are set to `0`.
  * **Loose world spawns & single-copy protection:** Lifts `0.05%–0.3%` static world key spawns without boosting generous spots, guaranteed spawns, or mixed GPU/LedX pools. Keeps `1`-per-raid world keys (*Relaxation*, *Skybridge*, *Labs residential*) out of containers globally.
* **Optional Flea & Fence key bans:** Adds `banKeysFromFlea` and `banKeysFromFence` (`false` by default) for self-found key runs without turning off the rest of the Flea Market.
* **Opt-in pre-raid loot receipt (`debugLogs`):** Set `"debugLogs": true` to print a compact (`<= 25`-line) pre-raid summary per raid (session mode, active smart rules, container and loose stats, and spawned keys). Only attaches its Harmony hook when enabled.

### Presets at a Glance

| Preset | Container Odds *(Jacket · Drawer · Duffle · Safe · Dead Scav)* | Full Rarity By | Owned Duplicates | Quest & Map Boost | Loose World Spawns |
| :--- | :--- | :---: | :---: | :---: | :---: |
| **Hardcore** | `~1 in 10` · `~1 in 21` · `~1 in 40` · `~1 in 40` · `~1 in 50` | Level 32 | Kept | `2x` quest · `2.2x` map | `3x` *(up to 15%)* |
| **Balanced** *(Default)* | `~1 in 7` · `~1 in 18` · `~1 in 29` · `~1 in 29` · `~1 in 40` | Level 22 | 35% fewer | `3x` quest · `1.6x` map | `4x` *(up to 15%)* |
| **Casual** | `~1 in 4` · `~1 in 11` · `~1 in 13` · `~1 in 13` · `~1 in 17` *(+Colored cards)* | Level 16 | 55% fewer | `4x` quest · `3x` map | `8x` *(up to 25%)* |
| **Maniac** *(1.7.0 Tribute)* | `~1.2/Jacket (3x3)` · `~1 in 18` · `~2 in 3` · `~1 in 13` · `~1/Scav` *(~4.65% cards)* | Level 1 | Kept | `3x` quest · `1.6x` map | `8x` *(up to 25%)* |
| **Custom** | Custom per-container rates | Configurable | Configurable | Configurable | Configurable |

<details>
<summary><strong>Technical Details & Architecture</strong></summary>

* **Thread-safe `LazyLoad` transforms:** `ContainerLootFeature` and `LooseLootFeature` return shallow-cloned `StaticLoot`/`StaticLootDetails` and `LooseLoot`/`Spawnpoint`/`LooseLootItemDistribution` views from immutable `ConditionalWeakTable` baselines. Non-key loose spawns skip before `Dictionary`/`ToArray` allocations, concurrent mutation races are avoided, and baseline pools restore if `wNonKey <= 0` or `eCal <= 0`.
* **Two-phase load order & live durability (`500,001..999,999+` compatibility):** `EarlyPlugin` (`499,900`, before `HandbookCallbacks`) and `LatePlugin` (`1,000,000`, `PostLoad`) re-hydrate `KeyCatalog` atomically, run `ContainerGridFeature.RefreshPostLoad()` non-destructively, sync `banKeysFromFlea` and `banKeysFromFence` across early and late-loaded keys, and warn on unmatched `mapMultipliers` keys; `RaidSnapshotProvider` and `OwnedKeyDampeningFeature` read live `MaximumNumberOfUsage` per raid so post-`PostLoad` durability mods (`> 1,000,000`, e.g., UnbreakableKeys) stay in sync.
* **Dynamic `cap=1` check & zero-warning loose omission:** Scans live `LocationConfig.LootMaxSpawnLimits == 1` across `WeightPipeline` and `ApplyFocusedNativeQuestFloors`. Non-guaranteed zero-probability Pure Key loose spawnpoints (`ownedKeyMultiplier == 0.0`) are omitted so SPT's `ProbabilityObjectArray.DrawAndRemove` logs zero `NaN` warnings.
* **Conditional pre-raid loot receipt (`RaidLootReceiptFeature`):** `KeysInLootDiagnosticPlugin` (`TypePriority = int.MaxValue`) exits early unless both `enabled` and `debugLogs` are `true`, isolating `HarmonyLib` inside non-inlined `HarmonyReceiptBridge` helpers so `0Harmony.dll` only loads when opted in. When enabled, hooks `LocationLootGenerator.GenerateLocationLoot(string)` in read-only mode via a `[ThreadStatic]` `RaidReceiptContext` to fold container, loose, and static-container telemetry into one `<= 25`-line receipt per raid.
* **Non-destructive config, session tracking & packaging:** `ConfigLoader` only writes `config.jsonc` when missing and falls back to `Balanced` in memory without overwriting broken or outdated files, warning on unknown `[JsonExtensionData]` fields, clamped out-of-range or percentage values, and Section 3 settings overriding `"Custom"`. `SessionRouteTracker` observes `/client/match/local/start`, `/client/match/local/end`, `/fika/raid/create`, `/fika/raid/join`, `/fika/raid/leave`, `/client/game/start`, and `/client/game/logout`. It keeps FIKA squads active across guest joins (`sptSkipLootGeneration`) and chained map-to-map transits (up to `6` hours, with SPT `LocationTransit` fallback promotion), clears match state on leave or normal raid end, and filters logged-out profiles using whole-Unix-second timestamps with 20m TTL eviction (failing open if activity timestamps are unavailable). Release packaging builds a 6-entry deterministic POSIX zip rooted at `SPT_Runtime/user/mods/KeysInLoot/` (including `LICENSE`) for SPT 4.1 Forge verification.

</details>
