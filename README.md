# Keys In Loot (KIL)

![SPT 4.1.x](https://img.shields.io/badge/SPT-4.1.x-2ea043?style=flat-square)
![.NET 10](https://img.shields.io/badge/.NET-10.0-512bd4?style=flat-square)
![FIKA Host Only](https://img.shields.io/badge/FIKA_Co--op-Host_Only-0969da?style=flat-square)
![Mid-Wipe Safe](https://img.shields.io/badge/Save_Files-Mid--Wipe_Safe-1f883d?style=flat-square)
[![License: MIT](https://img.shields.io/badge/License-MIT-6e7781?style=flat-square)](LICENSE)

[Install](#install) · [Presets](#presets) · [Quick Tweaks](#quick-tweaks-configjsonc) · [Compatibility](#compatibility) · [FAQ](#faq--troubleshooting) · [Math & Reference](#reference-math--developer-details)

---

In vanilla Tarkov, nearly a third of all keys have a `0%` chance to spawn in containers, Safes drop zero keys, and dozens of loose world key spawns sit below `0.3%`. Keys In Loot makes all 217 tradable keys and keycards findable in raid across all 13 maps (including Labyrinth) without pushing standard barter loot out of containers.

What it changes:
- **Adaptive container drops:** Jackets, Filing Cabinets, Duffle Bags, Safes, and Dead Scavs scale key rarity with your PMC level. They also favor keys for the current map, trim repeats of standard keys you already own, and boost unowned active quest keys.
- **Usable world key spawns:** Static world key spawns stuck at `0.05%–0.3%` get lifted into a realistic range. Generous spawns like Customs Machinery and Shoreline Resort stay as-is, and mixed GPU/LedX spawns keep `100%` of their valuable drop share.
- **Quest & single-copy protection:** Vanilla quest key spawns stay protected even if multipliers are set to `0`. Single-copy (`1`-per-raid) world keys (*Relaxation*, *Skybridge*, *Labs residential*) stay out of containers globally so a container roll never eats their world spawn.
- **Solo & FIKA co-op support:** Install on the server only. Solo raids isolate your profile automatically. During player-hosted and Headless FIKA co-op raids (including map-to-map transits), the mod combines all human players active on the server in the last 20 minutes and ignores Headless hosts and logged-out profiles.

---

## Install

1. Stop your SPT server.
2. Download `KeysInLoot-2.0.0.zip` from [The Forge (Keys In Loot)](https://sp-mod.com/mod/1248/keys-in-loot-kil) or [GitHub Releases](https://github.com/TerribleTurtle/KeysInLoot/releases).
3. Extract the archive directly into your SPT root folder (the folder containing `EscapeFromTarkov.exe` and `SPT_Runtime/`):
   ```text
   <SPT_Root>/
   └── SPT_Runtime/
       └── user/mods/KeysInLoot/
           ├── KeysInLoot.dll
           ├── LICENSE
           ├── config.jsonc
           ├── data/key_catalog.jsonc
           └── schemas/
   ```
4. Start the server and check the console for:
   ```text
   [KeysInLoot] Ready v2.0.0 (preset: Balanced, catalog: 217 keys/keycards across 13 locations).
   ```

> [!NOTE]
> **FIKA Co-op:** Install on the SPT server host only. Player clients and dedicated Headless machines do not need this mod.

---

## Presets

`Balanced` is active by default and works out of the box for most playthroughs. Change `"preset"` in `config.jsonc` and restart the server to switch:

| Preset | Container Odds *(Jacket · Drawer · Duffle · Safe · Dead Scav)* | Full Rarity By | Owned Duplicates | Quest & Map Boost | Loose World Spawns |
| :--- | :--- | :---: | :---: | :---: | :---: |
| *Vanilla Tarkov* | `~1 in 17` · `~1 in 19` · `rare` · `0` · `rare` *(67 keys = 0%)* | — | Unchanged | None | `0.05%–0.3%` |
| **Hardcore** | `~1 in 10` · `~1 in 21` · `~1 in 40` · `~1 in 40` · `~1 in 50` | Level 32 | Kept *(for cash/circle)* | `2x` quest · `2.2x` map | `3x` *(up to 15%)* |
| **Balanced** *(Default)* | `~1 in 7` · `~1 in 18` · `~1 in 29` · `~1 in 29` · `~1 in 40` | Level 22 | 35% fewer | `3x` quest · `1.6x` map | `4x` *(up to 15%)* |
| **Casual** | `~1 in 4` · `~1 in 11` · `~1 in 13` · `~1 in 13` · `~1 in 17` | Level 16 | 55% fewer | `4x` quest · `3x` map | `8x` *(up to 25%)* |
| **Custom** | Custom per-container rates | Configurable | Configurable | Configurable | Configurable |

How those columns work:
- **Full Rarity By:** Total keys found per 100 containers stays flat from Level 1 onward. High-end keys (Marked keys, rare loot rooms, keycards) start rarer and reach full drop rates at this PMC level. `Casual` also unlocks Colored Keycards in all containers instead of Safes only.
- **Owned Duplicates:** Reduces repeat drops of standard multi-use keys already in your stash. `Hardcore` leaves duplicates enabled so No-Flea players still get spare keys for Therapist sales and Cultist Circle sacrifices.
- **Quest & Map Boost:** Boosts unowned keys needed for active quests you have accepted, and favors keys that unlock doors on the map you are raiding. `Hardcore` uses a stronger map boost (`2.2x` vs. `Balanced`'s subtle `1.6x`) so No-Flea players can target-farm keys by raiding the specific map they need.
- **Loose World Spawns:** Lifts `0.05%–0.3%` static world key spawns toward the listed cap and applies level, quest, and owned-key rules to non-guaranteed spots. Spots already at `>= 15%` are never boosted higher (early-level rarity and anti-duplicate rules still apply if non-guaranteed), and mixed GPU/LedX spawns are left untouched.
- **Self-found option:** Turn on `banKeysFromFlea` or `banKeysFromFence` in `config.jsonc` if you want to find keys in raid without turning off the rest of the Flea Market.

---

## Quick Tweaks (`config.jsonc`)

The everyday settings sit at the top of `config.jsonc` and work on every preset. Only the 11 Smart Dynamic Rules in Section 3 accept `null` (to use the active preset's default). Section 1 and Section 2 toggles and global multipliers need a `true`/`false` value or number:

| Setting | Default | What It Does |
| :--- | :---: | :--- |
| `enabled` | `true` | Turns the mod on or off without uninstalling. |
| `preset` | `"Balanced"` | `"Hardcore"`, `"Balanced"`, `"Casual"`, or `"Custom"`. |
| `spawnWeightMultiplier` | `1.0` | Global container key-odds multiplier (`1.0` = preset default, `1.5` = about +35–48% more keys [+40% on Balanced Jackets], `0.5` = roughly half). |
| `banKeysFromFlea` / `banKeysFromFence` | `false` | Optional toggles that block all cataloged keys and keycards from the Flea Market or Fence's shop. |
| `mapMultipliers` | `{ "customs": 1.20, "laboratory": 1.25, "labyrinth": 1.25 }` | Case-insensitive per-map container multipliers across all 13 built-in maps (`customs`, `factory_day`, `factory_night`, `ground_zero`, `ground_zero_high`, `interchange`, `laboratory`, `labyrinth`, `lighthouse`, `reserve`, `shoreline`, `streets`, `woods`), EFT internal IDs (`bigmap`, `rezervbase`, `sandbox`, `sandbox_high`, `tarkovstreets`, etc.), or modded map IDs. |
| `containerMultipliers` | `{}` | Optional case-insensitive per-family multipliers (`jacket`/`jackets`, `duffle`/`duffleBag`/`duffleBags`, `deadScav`/`deadScavs`, `drawer`/`drawers`/`filingCabinet`/`filingCabinetDrawer`, `safe`/`safes`). |
| `debugLogs` | `false` | Logs startup container grid details plus a compact (`<= 25`-line) pre-raid loot receipt per raid (session mode, active rules, container and loose stats, and spawned keys). Only attaches loot logging when enabled. |

<details>
<summary><strong>Advanced Smart-Rule & Safety Overrides (13 settings)</strong></summary>

| Setting | Default | What It Does |
| :--- | :---: | :--- |
| `maxCombinedKeyMultiplier` | `15.0` | Cap on stacked per-key multipliers (`Level * AntiDupe * Quest <= 15.0x`). |
| `enableLevelScaling` | `null` | Scales tier rarity by PMC/party level without lowering Level-1 total key counts. |
| `enableHomeMapBoost` / `homeMapBoostMultiplier` | `null` | Favors keys that unlock doors on the current map (`1.6x` subtle nudge on Balanced, `2.2x` on Hardcore for No-Flea target farming, `3.0x` on Casual). |
| `enableOwnedKeyDampening` / `ownedKeyMultiplier` | `null` | Cuts repeat drops of standard keys you own in usable condition. Uses a `0.0–1.0` decimal (`0.65` Balanced = 35% fewer, `0.45` Casual = 55% fewer, `1.0` Hardcore = Off, `0.0` removes them). |
| `exemptJackpotKeysFromDampening` | `null` | `1`-use keys are always spared. When enabled, also spares all 13 Keycards, 29 `1..10`-use keys, Chekannaya 15, and `<=10`-use modded keys from anti-duplicate reduction. |
| `enableQuestKeyBoost` / `questKeyBoostMultiplier` | `null` | Boosts unowned door keys required by active quests you have accepted (`3.0x` Balanced, `2.0x` Hardcore, `4.0x` Casual). |
| `enableLooseKeyBoost` / `looseKeyMultiplier` / `maxLooseKeyProbability` | `null` | Lifts ultra-low static world key spawns toward decimal `maxLooseKeyProbability` (`0.01–0.95`; `0.15` = 15% Balanced/Hardcore, `0.25` = 25% Casual). Spots already `>=` the cap are never boosted higher, while early-level scaling, quest boosts, and anti-duplicate rules still apply to non-guaranteed spots. |
| `protectCappedWorldKeySpawns` | `true` | Keeps single-copy (`1`-per-raid) world keys (*Relaxation*, *Skybridge*, *Labs residential*, plus any modded single-copy keys) out of containers on all maps. If another mod raises their spawn limit, they unlock in containers automatically. |

</details>

---

## Compatibility

| Mod / Ecosystem | Status & Behavior |
| :--- | :--- |
| Project FIKA (Co-op) | **Supported** *(server-only install; works with player-hosted, Headless, and map-to-map transit raids)*. Combines all human players active on the server in the last 20 minutes (ignoring logged-out profiles and Headless hosts), averages party level, cuts duplicates only when everyone owns a usable copy, and boosts quests needed by any active player. Switches back to solo mode once you leave or finish a co-op match. |
| SVM & Key Durability Mods | **Compatible.** Respects early, `PostLoad`, and post-`PostLoad` key durability edits (SVM, UnbreakableKeys), loot multipliers, and custom container settings. *(On `Casual`, Jacket item-roll counts are set to `72%` 1-item / `28%` 2-item so extra keys stay additive; `Hardcore` and `Balanced` leave roll counts alone.)* |
| Economy & Flea Mods | **Compatible** with Live Flea Prices and Cultist Circle mods. Leaves item, trader, and Flea prices untouched (optional `banKeysFromFlea` and `banKeysFromFence` toggles available). |
| Item Limits Begone & Spawn Limits | **Compatible.** Single-copy world keys (*Relaxation*, *Skybridge*, *Labs residential*, and modded equivalents) unlock inside containers automatically if another mod raises or removes their per-raid spawn limit. |
| Gilded Key Storage, Keymaster & Cases | **Compatible.** Keys stored in Gilded Key Storage cases, Keytools, Docs Cases, and SICC Cases (as well as physical keys retained after Keymaster learning) are detected normally for anti-dupe and active quest checks. |
| WTT-CommonLib & Custom Maps/Keys | **Compatible.** Picks up custom keys, durability edits, and custom maps automatically whether those mods load early or late. |
| AI, Spawning & UI Mods | **No overlap** with SAIN, BigBrain, Waypoints, Questing Bots, Acid's Bot Systems, BetterKeys, UI Fixes, MoreCheckmarks, Show Me The Money, or Dynamic Maps. |
| Other Key Loot Overhauls | **Not compatible** with other mods that overwrite container key tables directly (such as KeyHunter). |

---

## FAQ & Troubleshooting

- **Is this safe to add or remove mid-wipe?** Yes. Loot tables change in memory per raid, so nothing custom gets written to your player profile.
- **How do I tell if it's running?** Look for `[KeysInLoot] Ready v2.0.0 ...` in the SPT server console at startup, or set `"debugLogs": true` in `config.jsonc` to print a pre-raid loot receipt for each raid (session mode, active rules, container and loose stats, and spawned keys).
- **What happens if I make a typo in `config.jsonc`?** Your file stays untouched on disk so you don't lose edits. The server prints a startup warning for broken syntax, unrecognized keys, out-of-range or whole-number percentage values, and Section 3 overrides on `"Custom"`, and falls back to `Balanced` defaults in memory if the file cannot be parsed.
- **Does this lower GPU, LedX, or Hideout barter spawns?** No. Container key weights calibrate against the active non-key pool (`Casual` adds occasional 2-item Jacket rolls so higher key rates stay additive), and mixed valuable world spawns (Giving Tree, Marked Rooms) keep `100%` of their non-key share.
- **Found a bug or mod conflict?** Open a report with the [Bug Report Form](https://github.com/TerribleTurtle/KeysInLoot/issues/new?template=bug_report.yml).

---

## Credits & License

Big thanks to [MusicManiac](https://github.com/MusicManiac/KeysInLoot) for creating the original [*Keys In Loot (KIL)*](https://sp-mod.com/mod/1248/keys-in-loot-kil) mod and showing how much better SPT feels when keys turn up naturally in raid, and to Solethia for the SPT 3.11 per-location and rarity-tier work that preceded this SPT 4.1 release.

Licensed under the [MIT License](LICENSE).

---

## Reference, Math & Developer Details

<details>
<summary><strong>How All the Numbers & Smart Rules Work Together (Centralized Math Reference)</strong></summary>

All constants, thresholds, container template IDs, currency IDs, and built-in preset tables live in [`KeysInLoot/Core/BalanceConstants.cs`](KeysInLoot/Core/BalanceConstants.cs).

### 1. Curated 4-Tier Key Catalog (`data/key_catalog.jsonc`)
`KeyCatalog` runs at load priority `499,900` (`OnLoadOrder.HandbookCallbacks - 100`) and re-hydrates at `PostLoad` (`1,000,000`). It filters `TemplateTable.Items` down to 217 tradable keys and keycards (`Handbook.Price > 1.0 RUB`, non-`QuestItem`, `Type != "Node"`, non-blacklisted) and reads live `MaximumNumberOfUsage ?? 1` so both early and late durability or content mods are respected automatically:
- `Common` (`51` items): Starter, cabin, closet, and early utility keys (including *Saving the Mole*'s `TerraGroup science office key` mapped to `Sandbox` / `Sandbox_high`). Always `1.0x` from Level 1, with `0.0` weight in Safes.
- `Rare` (`85` items): Mid-tier loot rooms and standard progression quest keys.
- `SuperRare` (`59` items): High-value loot rooms, 6 entry/utility keycards, and limited-use boss/Labyrinth keys.
- `Apex` (`22` items): 7 Colored/Storage Keycards, 7 Marked Room keys, 4 Arena Ref Hideout keys, Chekannaya 15, Old house room, Car dealership closed section, and Rusted bloody key. Colored Keycards (`Apex` Keycards) have `0.0` weight outside Safes on `Hardcore` and `Balanced` (Safes + Loose world spawns only), and unlock across all containers (`0.025`) on `Casual`.
- Third-party modded keys: Discovered automatically using `RarityPvE`, or promoted to `Apex` when Handbook base price is `>= 600,000 RUB`.

### 2. The 9 Target Container Templates
Keys are calibrated across 9 vanilla container templates in 5 families:
- Jackets (`2`): Standard `578f8778245977358849a9b5`, Labyrinth `67adf4a95247ac91530fcec7`
- Duffle Bags (`2`): `SportBag` `578f87a3245977356274f2cb`, `SportBag_adv` `61aa1e9a32a4743c3453d2cf`
- Dead Scavs (`2`): Standard `5909e4b686f7747f5b744fa4`, Labyrinth `67adf5752fc5ee84020a9940`
- Filing Cabinet Drawers (`1`): `578f87b7245977356274f2cd`
- Safes (`2`): Standard `578f8782245977354405a1e3`, TerraGroup `66acff0a1d8e1083b303f5af`
- *(Streets bank teller cash drawer `SafeBank` `64d11702dd0cd96ab82c3280` is excluded because it only spawns `[Rubles, Euro, Dollars]` cash.)*

### 3. The 3-Stage Weight Pipeline & `M1` Container Calibration
When a raid generates loot on map `m`:
1. **Dynamic Global `cap=1` Pre-Filter:** When `protectCappedWorldKeySpawns` is `true`, any cataloged or modded key with `LocationConfig.LootMaxSpawnLimits == 1` on any map gets its container weight and native quest floor zeroed globally. If another mod raises that spawn limit, it unlocks automatically.
2. **Stage 1 (`BaseScale` & Post-Level Mass `M1`):** Each key's container tier weight `u_i` is multiplied by its party-level curve multiplier `LevelMult_i`, producing `w1_i = u_i * LevelMult_i` and total post-level mass `M1 = sum(w1_i)`.
   - Below `fullLevel`, `Rare`, `SuperRare`, `Apex`, and `Keycards` interpolate linearly from `atMin -> 1.0`. Above `fullLevel`, `Rare` caps at `1.0`, while `SuperRare`, `Apex`, and `Keycards` scale up to `highTierAtMax` at `maxLevel`.
   - Container scale `alpha` divides by `M1` (never unscaled `u_i`), so total keys per 100 containers stays constant from Level 1 to Level 79. That avoids Level-1 starvation while shifting drop quality upward as you level.
3. **Stage 2 (`MassPreservingSkew` / `HomeMapAffinity`):** Keys whose `homeMaps` match the current map (`!isMapEntryKey`, case-insensitive) are multiplied by `homeMapBoostMultiplier` (`ws_i`) and re-normalized back to `M1`: `w2_i = ws_i * (M1 / sum(ws_i))`. Total keys per 100 containers does not change.
4. **Stage 3 (`PerKeyFilter`: `OwnedKeyDampening` & `ActiveQuestBoost`):**
   - A key copy in stash counts as usable when `maxUses <= 0`, `used < 1` (for `1/1` single-use keys), or `(maxUses - used) > min(2, maxUses - 1)`. That leaves multi-use keys a 2-use buffer so replacements can drop before a key breaks.
   - Owned Dampening multiplies `w2_i` by `ownedKeyMultiplier` only when every active human squadmate owns a usable copy and the key is not exempt. Exemptions always include `maxUses == 1`. When `exemptJackpotKeysFromDampening` is `true`, exemptions also cover all 43 curated jackpot/consumable items (all 13 Keycards, 29 `1..10`-use keys, and `Chekannaya 15`), uncurated Keycards, and `<=10`-use modded keys.
   - Active Quest Boost multiplies `w2_i` by `questKeyBoostMultiplier` when at least one active human squadmate has a linked quest `Started` and lacks a usable copy (checked per player so owned sibling keys on multi-key quests are not over-boosted).
   - Stack Ceiling (No Re-Normalization): `stackedMult_i = clamp(LevelMult_i * ownedMult_i * questMult_i, 0, maxCombinedKeyMultiplier)` (`15.0` default), giving `w3_i = w2_i * (stackedMult_i / LevelMult_i)`. Pool mass is not re-normalized after Stage 3 so owning most standard keys reduces duplicate drops.
5. **Live Container Self-Calibration & Native Quest Floor:**
   - Pristine `(VanillaCounts, VanillaItems)` baselines are cached per `StaticLootDetails` instance in a `ConditionalWeakTable`. Every `LazyLoad` transform returns shallow-cloned `StaticLoot` and `StaticLootDetails` views so cached map pools stay thread-safe and idempotent across raids.
   - Calibration measures active `W_nonKey` (excluding inactive seasonal items and `LootableItemBlacklist`) and expected item draws `E_cal[N]` bounded by container grid area `CellsH * CellsV` (`E_post[N]` on built-in presets; `E_vanilla[N]` on `custom.*ItemCounts` and `customContainerTargets`, refreshed non-destructively at `PostLoad`).
   - Per-slot key share is `s0 = clamp((targetKeysPer100 * containerMult) / (100 * E_cal[N]), 0, 0.50)`, odds are `rho0 = s0 / (1 - s0)`, and `alpha = (W_nonKey * rho0 * spawnWeightMultiplier * mapMultiplier) / M1`. Keys emit `W_i = clamp(alpha * w3_i, 0, 1e30)` whenever `W_i > 1e-9`.
   - Focused Native Quest Floor: when a vanilla container pool holds `<= 2` cataloged keys and a native quest key holds `>= 1%` share (such as Customs `Dead Scav`, where `Unknown key` is the only key at `5.193%`), unowned native quest-key floors are solved simultaneously (`wRest * share_k / (1 - sumShares)`) even when multipliers are `0`, then released once an unused copy is owned.

### 4. Monotone Odds-Saturated World Loose Key Spawns (`LooseLootFeature`)
Root spawnpoint items join `ItemDistribution[].ComposedKey.Key` to `SptLootItem.ComposedKey`. Non-key spawnpoints are skipped early, and transforms return shallow-cloned `LooseLoot`, `Spawnpoint`, and `LooseLootItemDistribution` views from immutable `ConditionalWeakTable` baselines so cached `LooseLoot` instances stay thread-safe and never compound across raids:
- Guaranteed Spawns (`IsAlwaysSpawn == true` or `baseProb >= 1.0`): Outer `Probability` stays untouched. Relative key weights still scale by smart rules, restoring baseline weights if `0.0` dampening zeroes every entry.
- Non-Guaranteed Pure Key Spots: Let `m = looseKeyMultiplier * avgMod` and `cap = clamp(maxLooseKeyProbability, 0.01, 0.95)`:
  - If `m <= 0` or `baseProb <= 0` (for example `ownedKeyMultiplier == 0.0` on owned keys): the spot is omitted from the raid's active spawnpoint list so SPT's `ProbabilityObjectArray.DrawAndRemove` never draws from a `0/0` empty pool.
  - If `0 < m <= 1` (early-level rarity scaling on high-tier keys or anti-duplicate reduction): `newProb = clamp(baseProb * m, 0, 0.95)` across non-guaranteed Pure Key spots (including spots `>= cap`).
  - If `baseProb >= cap` (such as `36.1%` Customs Dorms Machinery or `48.1%` Shoreline spawns) and `m > 1`: `clamp(baseProb, 0, 0.95)` (never boosted higher).
  - If `baseProb < cap` and `m > 1`: odds-saturation maps `odds = baseProb / (cap - baseProb)` to `newProb = (cap * m * odds) / (1 + m * odds)`. This lifts `0.06%` dead spawns into findable `~0.24%–0.5%` territory while keeping Shoreline's `6% < 13%` room hierarchy intact instead of flattening spots into identical cap clones.
- Mixed Valuable Spots (Giving Tree, Marked Rooms): Outer `Probability` and non-key weights stay `100%` untouched, and total cataloged key weight clamps to `<= W_catKey_orig` (`0.00%` GPU, LedX, or QuestItem loss).

### 5. Solo vs. FIKA Co-op Raid Snapshot (`SessionRouteTracker` + `RaidSnapshotProvider`)
- `SessionRouteTracker` (passive `Singleton`, `TypePriority = 0`) watches `/client/match/local/start`, `/client/match/local/end`, `/fika/raid/create`, `/fika/raid/join`, `/fika/raid/leave`, `/client/game/start`, and `/client/game/logout` alongside SPT's `ProfileActivityService.GetActiveProfileIdsWithinMinutes(20)`.
- A standalone non-Headless `/client/match/local/start` (within `30s`) isolates that single profile immediately.
- Player-hosted FIKA (`/fika/raid/create` followed by the host's `/client/match/local/start`), guest joins (`/fika/raid/join` and `sptSkipLootGeneration: true` starts stay in squad mode), and server-hosted/Headless FIKA (`/fika/raid/create` or Headless `/client/match/local/start`) combine all human profiles active on the server in the last 20 minutes (`PartyLevel = round(average)`).
- **Chained map-to-map transits & cleanup:** Active FIKA matches persist across chained map-to-map transits (up to `6` hours) via `/client/match/local/end` (`locationTransit` or `ExitStatus.TRANSIT`), non-zero `transitionType` / `transition` payloads on `/client/match/local/start`, or SPT's pending `ProfileActivityRaidData.LocationTransit` fallback. Normal `/client/match/local/end`, `/fika/raid/leave` (host leave clears all sessions on that `serverId`), `/client/game/start`, and `/client/game/logout` clear active FIKA state so subsequent solo raids isolate normally.
- Logged-out profiles (cleared on `/client/game/start`, truncated to whole Unix seconds, evicted after 20m, failing open if per-player activity timestamps are unavailable), uninitialized PMCs, and FIKA Headless hosts (`MemberCategory == 128` or `headless_` username prefix) are excluded.

### 6. Conditional Pre-Raid Loot Receipt (`RaidLootReceiptFeature` & `KeysInLootDiagnosticPlugin`)
- **Default (`debugLogs: false`):** `KeysInLootDiagnosticPlugin` (`TypePriority = int.MaxValue`) exits early unless both `enabled` and `debugLogs` are `true`. All `HarmonyLib` calls live inside non-inlined `HarmonyReceiptBridge` helpers, so `0Harmony.dll` only loads when `debugLogs` is enabled.
- **Enabled (`debugLogs: true`):** Hooks `LocationLootGenerator.GenerateLocationLoot(string)` (`Priority.First` prefix / `Priority.Last` postfix / finalizer) in read-only mode using a `[ThreadStatic]` `RaidReceiptContext` and passive `StaticContainers` observers to log one `<= 25`-line receipt per raid (skipping `hideout`). Reports effective config and SPT multipliers, session resolution, PMC nicknames, active smart rules and native quest floor status, container family observed vs. expected `keys/100`, loose spawn breakdown, and up to 12 prioritized spawned keys. Outside `GenerateLocationLoot`, `ContainerLootFeature` and `LooseLootFeature` fall back to standalone summary lines.

### 7. Built-In Preset Parameter Matrix

| Parameter | `Hardcore` | `Balanced` *(Default)* | `Casual` |
| :--- | :---: | :---: | :---: |
| Container Targets / 100 *(Jacket / Drawer / Duffle / Safe / DeadScav)* | `10.0 / 4.8 / 2.5 / 2.5 / 2.0` | `15.0 / 5.5 / 3.5 / 3.5 / 2.5` | `28.0 / 9.5 / 8.0 / 8.0 / 6.0` |
| Non-Safe Key Ratios *(NotExist / Common / Rare / SuperRare / Apex)* | `1.0 / 1.0 / 0.50 / 0.18 / 0.025` | `1.0 / 1.0 / 0.55 / 0.22 / 0.05` | `1.0 / 1.0 / 0.60 / 0.28 / 0.07` |
| Non-Safe Keycard Ratios *(NotExist / Common / Rare / SuperRare / Apex)* | `0.12 / 0.12 / 0.10 / 0.06 / 0.0` | `0.15 / 0.15 / 0.12 / 0.08 / 0.0` | `0.20 / 0.20 / 0.15 / 0.10 / 0.025` |
| Safe Key Ratios *(NotExist / Common / Rare / SuperRare / Apex)* | `0 / 0 / 0.50 / 0.22 / 0.05` | `0 / 0 / 0.50 / 0.28 / 0.10` | `0 / 0 / 0.50 / 0.30 / 0.14` |
| Safe Keycard Ratios *(NotExist / Common / Rare / SuperRare / Apex)* | `0 / 0 / 0.12 / 0.08 / 0.025` | `0 / 0 / 0.15 / 0.12 / 0.05` | `0 / 0 / 0.15 / 0.14 / 0.07` |
| Level Curve *(min / full / max · rare / super / apex / card -> max)* | `1/32/48 · 0.40/0.15/0.05/0.10 -> 1.15` | `1/22/42 · 0.60/0.30/0.12/0.20 -> 1.25` | `1/16/34 · 0.75/0.50/0.30/0.40 -> 1.35` |
| Jacket Item Rolls | Standard | Standard | `[1: 72%, 2: 28%]` |

</details>

<details>
<summary><strong>Custom Mode, Flea/Fence Blacklists & JSON Schemas</strong></summary>

- **IDE Autocomplete & Validation:** `config.jsonc` and `data/key_catalog.jsonc` ship with Draft 2020-12 JSON Schemas (`schemas/config.schema.json`, `schemas/key_catalog.schema.json`). Startup warnings catch unrecognized keys (`[JsonExtensionData]`), clamped out-of-range or percentage values, and non-null Section 3 fields overriding `"preset": "Custom"`.
- **Opt-In Flea & Fence Blacklisting (`EconomyFeature`):**
  - With default settings (`banKeysFromFlea: false`, `banKeysFromFence: false`), `EconomyFeature` makes zero database or config edits.
  - When `banKeysFromFlea: true`, `EarlyPlugin` (`499,900`) and `LatePlugin` (`1,000,000`) add all cataloged and late-loaded keys and keycards to `RagfairConfig.Dynamic.Blacklist.Custom` and set `TemplateItem.Properties.CanSellOnRagfair = false`. When `banKeysFromFence: true`, both phases sync those keys into `TraderConfig.Fence.Blacklist`.
- **`customContainerTargets`:** Map extra 24-hex container template IDs (like Shturman's Stash or modded crates) to target `keys/100` inside `"custom"` without changing their grid dimensions.

</details>

<details>
<summary><strong>Building, Testing & Packaging (.NET 10)</strong></summary>

- **Build (`Release`):**
  ```powershell
  dotnet build .\KeysInLoot\KeysInLoot.csproj -c Release
  ```
- **Run Unit, Schema & Golden-Fixture Simulation Tests (`~3s`, no SPT install needed; live SPT tests report `Skipped`):**
  ```powershell
  dotnet test .\KeysInLoot.Tests\KeysInLoot.Tests.csproj -c Release
  ```
- **Run Optional Live `SPT_Data` & Whole-Raid `LocationLootGenerator` Parity Check (Read-Only):** Verifies live catalog parity, per-family container rates, split rarities, loose spawn splits/cap hits, single-copy/SafeBank/Safe-Common guardrails, spawned-key ledger, and 1:1 parity with `RaidLootReceiptFeature` receipts:
  ```powershell
  $env:SPT_DATA_PATH = "C:\Path\To\SPT\SPT_Runtime\SPT_Data"
  dotnet test .\KeysInLoot.Tests\KeysInLoot.Tests.csproj -c Release
  ```
- **Release Packaging:** `.\release.ps1 -PackageOnly` validates `config.jsonc` and `data/key_catalog.jsonc` against their Draft 2020-12 schemas, verifies version parity across `KeysInLoot.csproj`, `BalanceConstants.ModVersion` (`ModMetadata.Version`), `README.md`, `.github/ISSUE_TEMPLATE/bug_report.yml`, isolated `## [<Version>]` notes in `CHANGELOG.md`, and the compiled `KeysInLoot.dll` PE metadata, runs the Release test suite, enforces the 6-file `SPT_Runtime/user/mods/KeysInLoot/` staging allowlist (including `LICENSE`), and verifies `KeysInLoot-<Version>.zip`.
- **Version Bumps & Publishing a New Release:**
  1. Run `.\release.ps1 -BumpVersion <X.Y.Z>` (bare SemVer, e.g. `2.0.1`) to update all version-bearing files (`KeysInLoot.csproj`, `BalanceConstants.ModVersion`, `README.md`, `.github/ISSUE_TEMPLATE/bug_report.yml`) and prepend a new, separate `## [<X.Y.Z>]` section at the top of `CHANGELOG.md` (leaving prior releases intact below).
  2. Replace the scaffolded `<!-- TODO ... -->` line under `## [<X.Y.Z>]` in `CHANGELOG.md` with accurate release notes for that release only.
  3. Run `.\release.ps1 -PackageOnly` to verify schemas, version sync, tests, compiled DLL metadata, and zip packaging locally.
  4. Commit and push to `main`, then publish to GitHub via `.\release.ps1`, pushing tag `<X.Y.Z>` (`git tag <X.Y.Z> && git push origin <X.Y.Z>`), or triggering the **CI & Release** workflow (`workflow_dispatch`). CI publishes only the isolated `## [<X.Y.Z>]` notes and appends the VirusTotal scan link automatically.

</details>
