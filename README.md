# Dynamic Key Loot

![SPT 4.1.x](https://img.shields.io/badge/SPT-4.1.x-2ea043?style=flat-square)
![.NET 10](https://img.shields.io/badge/.NET-10.0-512bd4?style=flat-square)
![FIKA Host Only](https://img.shields.io/badge/FIKA_Co--op-Host_Only-0969da?style=flat-square)
![Mid-Wipe Safe](https://img.shields.io/badge/Save_Files-Mid--Wipe_Safe-1f883d?style=flat-square)
[![License: MIT](https://img.shields.io/badge/License-MIT-6e7781?style=flat-square)](LICENSE)

[Install](#install) · [Presets](#presets) · [Quick Tweaks](#quick-tweaks-configjsonc) · [Compatibility](#compatibility) · [FAQ](#faq--troubleshooting) · [Math & Reference](#reference-math--developer-details)

---

In vanilla Tarkov, nearly a third of all keys have a `0%` chance to spawn in containers, Safes drop zero keys, and dozens of loose world key spawns sit below `0.3%`. **Dynamic Key Loot** makes all **217 tradable keys and keycards** findable through normal raids across all 13 maps (including Labyrinth) without crowding out standard barter loot.

- **Containers adapt to your progression:** Jackets, Filing Cabinets, Duffle Bags, Safes, and Dead Scavs shift key quality upward with your PMC level, tilt toward keys for the map you are raiding, trim duplicates of standard keys you already own, and boost unowned active quest keys.
- **Revives dead world key spawns:** Lifts ultra-low `0.05%–0.3%` static world key spawns into realistic territory without turning generous spots (Customs Machinery, Shoreline Resort spawns) into guaranteed clones or lowering GPU/LedX mixed spawns (`0.00%` valuable loss).
- **Protects quest keys & `1`-per-raid world keys:** Keeps Customs Dead Scav's guaranteed baseline chance for the `Unknown key` while you do not own it (even if multipliers are set to `0`) and keeps single-copy world keys (*Relaxation*, *Skybridge*, *Labs residential*) out of containers globally so containers never consume their world spawn.
- **Built for Solo & FIKA Co-op:** Server-only install (`0` client downloads) that isolates solo raids automatically and combines human players active on the server in the last 20 minutes during player-hosted and Headless FIKA co-op raids (ignoring Headless hosts and logged-out players).

---

## Install

1. Stop your SPT server.
2. Download `DynamicKeyLoot-3.0.0.zip` from [Releases](https://github.com/TerribleTurtle/DynamicKeyLoot/releases).
3. Extract the archive directly into your **SPT server folder** (the folder containing `SPT.Server.exe`, typically `<Game_Root>/SPT/`):
   ```text
   <Game_Root>/SPT/
   └── user/mods/DynamicKeyLoot/
       ├── DynamicKeyLoot.dll
       ├── LICENSE
       ├── config.jsonc
       ├── data/key_catalog.jsonc
       └── schemas/
   ```
4. Start the server and confirm the console prints:
   ```text
   [DynamicKeyLoot] Ready v3.0.0 (preset: Balanced, catalog: 217 keys/keycards across 13 locations).
   ```

> [!NOTE]
> **FIKA Co-op:** Install on the **SPT server host only**—player clients and dedicated Headless machines do not need this mod.

---

## Presets

**Balanced** is active out of the box and needs zero configuration for most playthroughs. Change `"preset"` in `config.jsonc` and restart the server to switch:

| Preset | Container Odds *(Jacket · Drawer · Duffle · Safe · Dead Scav)* | Full Rarity By | Owned Duplicates | Quest & Map Boost | Loose World Spawns |
| :--- | :--- | :---: | :---: | :---: | :---: |
| *Vanilla Tarkov* | `~1 in 17` · `~1 in 19` · `rare` · `0` · `rare` *(67 keys = 0%)* | — | Unchanged | None | `0.05%–0.3%` |
| **Hardcore** | `~1 in 10` · `~1 in 21` · `~1 in 40` · `~1 in 40` · `~1 in 50` | **Level 32** | **Kept** *(for cash/circle)* | `2x` quest · `2.2x` map | `3x` *(up to 15%)* |
| **Balanced** *(Default)* | `~1 in 7` · `~1 in 18` · `~1 in 29` · `~1 in 29` · `~1 in 40` | **Level 22** | **35% fewer** | `3x` quest · `1.6x` map | `4x` *(up to 15%)* |
| **Casual** | `~1 in 4` · `~1 in 11` · `~1 in 13` · `~1 in 13` · `~1 in 17` | **Level 16** | **55% fewer** | `4x` quest · `3x` map | `8x` *(up to 25%)* |
| **Custom** | Custom per-container rates | Configurable | Configurable | Configurable | Configurable |

- **Full Rarity By:** Total key drop counts stay steady from Level 1, while high-end keys (Marked keys, rare loot rooms, keycards) start rarer and reach full drop strength at this PMC level (`Casual` also unlocks Colored Keycards in all containers, not just Safes).
- **Owned Duplicates:** Cuts down repeat drops of standard multi-use keys you already have in your stash (`Hardcore` keeps duplicates flowing so No-Flea players still get spare keys for Therapist sales and Cultist Circle sacrifices).
- **Quest & Map Boost:** Multiplies unowned keys required by active quests you have accepted, and favors keys that unlock doors on the map you are raiding.
- **Loose World Spawns:** Lifts ultra-low static world key spawns (`0.05%–0.3%`) toward the listed ceiling while scaling non-guaranteed key spots with your level, active quests, and owned-key rules (generous `>= 15%` spots are never boosted higher, though early-level rarity scaling and anti-duplicate rules still apply to non-guaranteed spots, and mixed GPU/LedX rates stay untouched).
- **Optional self-found mode:** Enable `banKeysFromFlea` or `banKeysFromFence` in `config.jsonc` if you want keys found exclusively in raid without disabling the rest of the Flea Market.

---

## Quick Tweaks (`config.jsonc`)

Everyday dials sit at the top of `config.jsonc` and work on **every** preset. Only the 11 Smart Dynamic Rules in Section 3 accept `null` (using your active preset's built-in default); Section 1 and Section 2 toggles and global multipliers require a `true`/`false` value or number:

| Setting | Default | What It Does |
| :--- | :---: | :--- |
| `enabled` | `true` | Turn the mod on or off without uninstalling. |
| `preset` | `"Balanced"` | `"Hardcore"`, `"Balanced"`, `"Casual"`, or `"Custom"`. |
| `spawnWeightMultiplier` | `1.0` | Global container key-odds multiplier (`1.0` = preset default, `1.5` = ~+35–48% more keys [~+40% on Balanced Jackets], `0.5` = roughly half). |
| `banKeysFromFlea` / `banKeysFromFence` | `false` | Opt-in toggles blocking all cataloged keys & keycards from the Flea Market or Fence's shop. |
| `mapMultipliers` | `{ "customs": 1.20, "laboratory": 1.25, "labyrinth": 1.25 }` | Case-insensitive per-map container multipliers across all 13 built-in maps (`customs`, `factory_day`, `factory_night`, `ground_zero`, `ground_zero_high`, `interchange`, `laboratory`, `labyrinth`, `lighthouse`, `reserve`, `shoreline`, `streets`, `woods`), EFT internal IDs (`bigmap`, `rezervbase`, `sandbox`, `sandbox_high`, `tarkovstreets`, etc.), or modded map IDs. |
| `containerMultipliers` | `{}` | Optional case-insensitive per-family multipliers (`jacket`/`jackets`, `duffle`/`duffleBag`/`duffleBags`, `deadScav`/`deadScavs`, `drawer`/`drawers`/`filingCabinet`/`filingCabinetDrawer`, `safe`/`safes`). |
| `debugLogs` | `false` | Logs startup container grid details and per-raid map, party level, and active player count. |

<details>
<summary><strong>Advanced Smart-Rule & Safety Overrides (13 settings)</strong></summary>

| Setting | Default | What It Does |
| :--- | :---: | :--- |
| `maxCombinedKeyMultiplier` | `15.0` | Ceiling on stacked per-key multipliers (`Level * AntiDupe * Quest <= 15.0x`). |
| `enableLevelScaling` | `null` | Shifts tier quality by PMC/party level without lowering Level-1 total key counts. |
| `enableHomeMapBoost` / `homeMapBoostMultiplier` | `null` | Tilts container drops toward keys that unlock doors on the current map (`1.6x` Balanced, `2.2x` Hardcore, `3.0x` Casual). |
| `enableOwnedKeyDampening` / `ownedKeyMultiplier` | `null` | Trims standard keys already owned in usable condition using a `0.0–1.0` decimal multiplier (`0.65` Balanced = 35% fewer, `0.45` Casual = 55% fewer, `1.0` Hardcore = Off, `0.0` removes). |
| `exemptJackpotKeysFromDampening` | `null` | `1`-use keys are always spared; when enabled, also spares all 13 Keycards, 29 `1..10`-use keys, Chekannaya 15, and `<=10`-use modded keys from anti-duplicate reduction. |
| `enableQuestKeyBoost` / `questKeyBoostMultiplier` | `null` | Boosts unowned door keys required by active quests you have accepted (`3.0x` Balanced, `2.0x` Hardcore, `4.0x` Casual). |
| `enableLooseKeyBoost` / `looseKeyMultiplier` / `maxLooseKeyProbability` | `null` | Lifts ultra-low static world key spawns toward decimal `maxLooseKeyProbability` (`0.01–0.95`; `0.15` = 15% Balanced/Hardcore, `0.25` = 25% Casual); spots already `>=` the cap are never boosted higher, while early-level rarity scaling, active quest boosts, and anti-duplicate rules still apply to non-guaranteed spots. |
| `protectCappedWorldKeySpawns` | `true` | Keeps single-copy (`1`-per-raid) world keys (*Relaxation*, *Skybridge*, *Labs residential*, plus any modded single-copy keys) out of containers globally across all maps, unlocking automatically if another mod raises spawn limits. |

</details>

---

## Compatibility

| Mod / Ecosystem | Status & Behavior |
| :--- | :--- |
| **Project FIKA (Co-op)** | **Supported** *(install on the SPT server only; works with both player-hosted and Headless raids)*. Combines all human players active on the server in the last 20 minutes (ignoring logged-out profiles and FIKA Headless raid hosts): averages levels, reduces duplicates only when everyone online owns a usable copy, and boosts quests needed by any active player. |
| **SVM (Server Value Modifier)** | **Compatible.** Respects early and late SVM key durability changes, loot multipliers, and custom container settings *(note: the `Casual` preset overrides Jacket item-roll counts to `72%` 1-item / `28%` 2-item so extra keys stay additive; `Hardcore` and `Balanced` leave container roll counts untouched)*. |
| **Economy & Flea Mods** | **Compatible** with **Live Flea Prices** and Cultist Circle mods (does not alter item, trader, or Flea prices; optional `banKeysFromFlea` / `banKeysFromFence` toggles available). |
| **Item Limits Begone & Spawn Limits** | **Compatible.** Single-copy world keys (*Relaxation*, *Skybridge*, *Labs residential*, plus modded single-copy keys) unlock inside containers automatically if another mod raises or removes their per-raid spawn limit. |
| **Gilded Key Storage / Cases** | **Compatible.** Keys stored inside Gilded Key Storage cases, Keytools, Docs Cases, and SICC Cases are detected normally for anti-dupe and active quest checks. |
| **WTT-CommonLib & Custom Maps/Keys** | **Compatible.** Automatically picks up custom keys, durability overrides, and custom maps regardless of whether those mods load early or late. |
| **AI, Spawning & UI Mods** | **Zero overlap** with **SAIN**, **BigBrain**, **Waypoints**, **Questing Bots**, **Acid's Bot Systems**, **BetterKeys**, **UI Fixes**, **MoreCheckmarks**, **Show Me The Money**, or **Dynamic Maps**. |
| **Other Key Loot Overhauls** | **Not compatible** with mods that directly overwrite container key tables (**KeysInLootExtended**, **Keys In Loot**, **KeyHunter**). |

---

## FAQ & Troubleshooting

- **Is this safe to add or remove mid-wipe?** Yes. Loot tables are adjusted dynamically in memory per raid—nothing custom is written into your player profile.
- **How do I verify it is running?** Check for `[DynamicKeyLoot] Ready v3.0.0 ...` in the SPT server console on startup, or set `"debugLogs": true` in `config.jsonc` to log per-raid map and party-level evaluations.
- **What happens if I make a syntax typo in `config.jsonc`?** Your file is left untouched on disk so you never lose your edits, a warning prints in the server console, and the server boots using the default `Balanced` settings.
- **Does this lower GPU, LedX, or Hideout barter spawns?** No. Container weights self-calibrate against active non-key pools (`Casual` adds occasional 2-item Jacket rolls so higher key rates stay additive), and mixed valuable world spawns (Giving Tree, Marked Rooms) preserve `100%` of their non-key drop share.
- **Found a bug or mod conflict?** Open a report via our [Bug Report Form](https://github.com/TerribleTurtle/DynamicKeyLoot/issues/new?template=bug_report.yml).

---

## Credits & License

Big thanks to [MusicManiac](https://github.com/MusicManiac/KeysInLoot) — their original *Keys In Loot* mod sparked the idea for this project and showed how much better SPT feels when keys turn up naturally through gameplay.

Licensed under the [MIT License](LICENSE).

---

## Reference, Math & Developer Details

<details>
<summary><strong>How All the Numbers & Smart Rules Work Together (Centralized Math Reference)</strong></summary>

Every non-arbitrary constant, threshold, container template ID, currency ID, and preset tuning table is centralized and documented in [`DynamicKeyLoot/Core/BalanceConstants.cs`](DynamicKeyLoot/Core/BalanceConstants.cs) (zero magic numbers in feature classes).

### 1. Curated 4-Tier Key Catalog (`data/key_catalog.jsonc`)
At load priority **`499,900`** (`OnLoadOrder.HandbookCallbacks - 100`) and re-hydrated at **`PostLoad` (`1,000,000`)**, `KeyCatalog` filters `TemplateTable.Items` down to **217 tradable keys and keycards** (`Handbook.Price > 1.0 RUB`, non-`QuestItem`, `Type != "Node"`, non-blacklisted), reading live `MaximumNumberOfUsage ?? 1` so both early and late durability/content mods are respected automatically:
- **`Common` (`51` items):** Starter, cabin, closet, and early utility keys (including *Saving the Mole*'s `TerraGroup science office key` mapped to `Sandbox` / `Sandbox_high`). Always `1.0x` from Level 1; **`0.0` weight in Safes**.
- **`Rare` (`85` items):** Mid-tier loot rooms and standard progression quest keys.
- **`SuperRare` (`59` items):** High-value loot rooms, 6 entry/utility keycards, and limited-use boss/Labyrinth keys.
- **`Apex` (`22` items):** Chase trophies — 7 Colored/Storage Keycards, 7 Marked Room keys, 4 Arena Ref Hideout keys, Chekannaya 15, Old house room, Car dealership closed section, and Rusted bloody key. Colored Keycards (`Apex` Keycards) have **`0.0` weight outside Safes** on `Hardcore`/`Balanced` (Safes + Loose world spawns only) and unlock across all containers (`0.025`) on `Casual`.
- **Third-party modded keys:** Discovered automatically (`RarityPvE`, or promoted to `Apex` when Handbook base price `>= 600,000 RUB`).

### 2. The 9 Target Container Templates
Keys are calibrated across **9 vanilla container templates** in 5 families:
- **Jackets (`2`):** Standard `578f8778245977358849a9b5`, Labyrinth `67adf4a95247ac91530fcec7`
- **Duffle Bags (`2`):** `SportBag` `578f87a3245977356274f2cb`, `SportBag_adv` `61aa1e9a32a4743c3453d2cf`
- **Dead Scavs (`2`):** Standard `5909e4b686f7747f5b744fa4`, Labyrinth `67adf5752fc5ee84020a9940`
- **Filing Cabinet Drawers (`1`):** `578f87b7245977356274f2cd`
- **Safes (`2`):** Standard `578f8782245977354405a1e3`, TerraGroup `66acff0a1d8e1083b303f5af`
- *(Streets bank teller cash drawer `SafeBank` `64d11702dd0cd96ab82c3280` is intentionally excluded because it spawns exclusively `[Rubles, Euro, Dollars]` cash).*

### 3. The 3-Stage Weight Pipeline & `M1` Container Calibration
When a raid generates loot on map `m`:
1. **Dynamic Global `cap=1` Pre-Filter:** If `protectCappedWorldKeySpawns` is `true`, any cataloged or modded key with `LocationConfig.LootMaxSpawnLimits == 1` on any map has its container weight and native quest floor zeroed globally (unlocking automatically if a mod raises spawn limits).
2. **Stage 1 — `BaseScale` & Post-Level Mass `M1`:** Each key's container tier weight `u_i` is multiplied by its smooth party-level curve multiplier `LevelMult_i`, giving `w1_i = u_i * LevelMult_i` and total post-level mass `M1 = sum(w1_i)`.
   - Below `fullLevel`, `Rare`, `SuperRare`, `Apex`, and `Keycards` interpolate linearly from `atMin -> 1.0`. Above `fullLevel`, `Rare` caps at `1.0` while `SuperRare`, `Apex`, and `Keycards` scale to `highTierAtMax` at `maxLevel`.
   - Because container scale `alpha` divides by **`M1`** (never unscaled `u_i`), **total keys per 100 containers stays 100% constant from Level 1 to Level 79**—preventing Level-1 container starvation while shifting internal drop quality upward as you level.
3. **Stage 2 — `MassPreservingSkew` (`HomeMapAffinity`):** Keys whose `homeMaps` match the current map (`!isMapEntryKey`, case-insensitive) are multiplied by `homeMapBoostMultiplier` (`ws_i`) and re-normalized strictly back to `M1`: `w2_i = ws_i * (M1 / sum(ws_i))`. Total keys per 100 containers remains unchanged.
4. **Stage 3 — `PerKeyFilter` (`OwnedKeyDampening` & `ActiveQuestBoost`):**
   - A key copy in stash counts as **usable** when `maxUses <= 0`, `used < 1` (for `1/1` single-use keys), or `(maxUses - used) > min(2, maxUses - 1)` (giving multi-use keys a 2-use worn buffer so replacements can drop before breaking).
   - **Owned Dampening:** Multiplies `w2_i` by `ownedKeyMultiplier` iff **every** active human squadmate owns a usable copy AND the key is not exempt (`maxUses == 1`, or—when `exemptJackpotKeysFromDampening` is `true`—all `43` curated jackpot/consumable items [all `13` Keycards, `29` `1..10`-use keys, and `Chekannaya 15`], uncurated Keycards, and `<=10`-use modded keys).
   - **Active Quest Boost:** Multiplies `w2_i` by `questKeyBoostMultiplier` iff at least one active human squadmate has a linked quest `Started` AND lacks a usable copy (evaluated per player so owned siblings on multi-key quests are not over-boosted).
   - **Stack Ceiling (No Re-Normalization):** `stackedMult_i = clamp(LevelMult_i * ownedMult_i * questMult_i, 0, maxCombinedKeyMultiplier)` (`15.0` default), giving `w3_i = w2_i * (stackedMult_i / LevelMult_i)`. Pool mass is intentionally *not* re-normalized after Stage 3 so owning most standard keys genuinely reduces duplicate clutter.
5. **Live Container Self-Calibration & Native Quest Floor:**
   - Caches pristine `(VanillaCounts, VanillaItems)` per `StaticLootDetails` instance (`ConditionalWeakTable`) and returns shallow-cloned `StaticLoot` / `StaticLootDetails` views on every `LazyLoad` transform so cached map pools remain thread-safe and multi-raid idempotent. Measures active `W_nonKey` (excluding inactive seasonal items and `LootableItemBlacklist`) and expected item draws `E_cal[N]` bounded by container grid area `CellsH * CellsV` (`E_post[N]` on built-in presets; `E_vanilla[N]` on `custom.*ItemCounts` and `customContainerTargets`, refreshed non-destructively at `PostLoad`).
   - Computes per-slot key share `s0 = clamp((targetKeysPer100 * containerMult) / (100 * E_cal[N]), 0, 0.50)`, odds `rho0 = s0 / (1 - s0)`, and `alpha = (W_nonKey * rho0 * spawnWeightMultiplier * mapMultiplier) / M1`, emitting `W_i = clamp(alpha * w3_i, 0, 1e30)` when `W_i > 1e-9`.
   - **Focused Native Quest Floor:** When an incoming vanilla container pool contains `<= 2` cataloged keys and any native quest key holds `>= 1%` share (such as Customs `Dead Scav`, where `Unknown key` is the sole key at `5.193%`), unowned native quest-key floors are solved simultaneously (`wRest * share_k / (1 - sumShares)`) even when multipliers are set to `0`, and released once an unused copy is owned.

### 4. Monotone Odds-Saturated World Loose Key Spawns (`LooseLootFeature`)
Root spawnpoint items join `ItemDistribution[].ComposedKey.Key` to `SptLootItem.ComposedKey`, fast-skipping non-key spawnpoints and returning shallow-cloned `LooseLoot` / `Spawnpoint` / `LooseLootItemDistribution` views from immutable `ConditionalWeakTable` baselines so cached `LooseLoot` instances remain thread-safe and never compound across raids:
- **Guaranteed Spawns (`IsAlwaysSpawn == true` or `baseProb >= 1.0`):** Outer `Probability` stays untouched; relative key weights scale by smart rules (restoring baseline weights if `0.0` dampening zeroes all entries).
- **Non-Guaranteed Pure Key Spots:** Let `m = looseKeyMultiplier * avgMod` and `cap = clamp(maxLooseKeyProbability, 0.01, 0.95)`:
  - If `m <= 0` or `baseProb <= 0` (e.g. `ownedKeyMultiplier == 0.0` on owned keys): omitted from the raid's active spawnpoint list so SPT's `ProbabilityObjectArray.DrawAndRemove` never draws a `0/0` empty pool.
  - If `0 < m <= 1` (e.g. early-level rarity scaling on high-tier keys or anti-duplicate reduction): `newProb = clamp(baseProb * m, 0, 0.95)` across non-guaranteed Pure Key spots (including spots `>= cap`).
  - If `baseProb >= cap` (such as `36.1%` Customs Dorms Machinery or `48.1%` Shoreline spawns) and `m > 1`: `clamp(baseProb, 0, 0.95)` (**never boosted higher**).
  - If `baseProb < cap` and `m > 1`: mapped via smooth odds-saturation `odds = baseProb / (cap - baseProb)`, `newProb = (cap * m * odds) / (1 + m * odds)`—lifting `0.06%` dead spawns into findable `~0.24%–0.5%` territory while strictly preserving Shoreline's `6% < 13%` room hierarchy without flattening spots into identical cap clones.
- **Mixed Valuable Spots (Giving Tree, Marked Rooms):** Outer `Probability` and non-key weights stay `100%` untouched, clamping total cataloged key weight `<= W_catKey_orig` (**`0.00%` GPU, LedX, or QuestItem loss**).

### 5. Solo vs. FIKA Co-op Raid Snapshot (`SessionRouteTracker` + `RaidSnapshotProvider`)
- Passive `Singleton` `SessionRouteTracker` (`TypePriority = 0`) observes `/client/match/local/start`, `/fika/raid/create`, `/client/game/start`, and `/client/game/logout` alongside SPT's `ProfileActivityService.GetActiveProfileIdsWithinMinutes(20)`.
- Solo non-Headless `/client/match/local/start` (within `30s`, when not paired with a pending `/fika/raid/create` launch from that host) isolates that single profile immediately; player-hosted FIKA (`/fika/raid/create` followed by the host's `/client/match/local/start`) and server-hosted/Headless FIKA (`/fika/raid/create` or Headless `/client/match/local/start`) aggregate all human profiles active on the server in the last 20 minutes (`PartyLevel = round(average)`), excluding logged-out profiles (cleared on `/client/game/start`, truncated to whole Unix seconds, evicted after 20m, and failing open if per-player activity timestamps are unavailable), uninitialized PMCs, and FIKA Headless hosts (`MemberCategory == 128` or `headless_` username prefix).

### 6. Built-In Preset Parameter Matrix

| Parameter | `Hardcore` | `Balanced` *(Default)* | `Casual` |
| :--- | :---: | :---: | :---: |
| **Container Targets / 100** *(Jacket / Drawer / Duffle / Safe / DeadScav)* | `10.0 / 4.8 / 2.5 / 2.5 / 2.0` | `15.0 / 5.5 / 3.5 / 3.5 / 2.5` | `28.0 / 9.5 / 8.0 / 8.0 / 6.0` |
| **Non-Safe Key Ratios** *(NotExist / Common / Rare / SuperRare / Apex)* | `1.0 / 1.0 / 0.50 / 0.18 / 0.025` | `1.0 / 1.0 / 0.55 / 0.22 / 0.05` | `1.0 / 1.0 / 0.60 / 0.28 / 0.07` |
| **Non-Safe Keycard Ratios** *(NotExist / Common / Rare / SuperRare / Apex)* | `0.12 / 0.12 / 0.10 / 0.06 / 0.0` | `0.15 / 0.15 / 0.12 / 0.08 / 0.0` | `0.20 / 0.20 / 0.15 / 0.10 / 0.025` |
| **Safe Key Ratios** *(NotExist / Common / Rare / SuperRare / Apex)* | `0 / 0 / 0.50 / 0.22 / 0.05` | `0 / 0 / 0.50 / 0.28 / 0.10` | `0 / 0 / 0.50 / 0.30 / 0.14` |
| **Safe Keycard Ratios** *(NotExist / Common / Rare / SuperRare / Apex)* | `0 / 0 / 0.12 / 0.08 / 0.025` | `0 / 0 / 0.15 / 0.12 / 0.05` | `0 / 0 / 0.15 / 0.14 / 0.07` |
| **Level Curve** *(min / full / max · rare / super / apex / card -> max)* | `1/32/48 · 0.40/0.15/0.05/0.10 -> 1.15` | `1/22/42 · 0.60/0.30/0.12/0.20 -> 1.25` | `1/16/34 · 0.75/0.50/0.30/0.40 -> 1.35` |
| **Jacket Item Rolls** | Standard | Standard | `[1: 72%, 2: 28%]` |

</details>

<details>
<summary><strong>Custom Mode, Flea/Fence Blacklists & JSON Schemas</strong></summary>

- **IDE Autocomplete & Validation:** Both `config.jsonc` and `data/key_catalog.jsonc` ship with Draft 2020-12 JSON Schemas (`schemas/config.schema.json`, `schemas/key_catalog.schema.json`), and unrecognized keys trigger explicit startup console warnings via `[JsonExtensionData]`.
- **Opt-In Flea & Fence Blacklisting (`EconomyFeature`):**
  - Out of the box (`banKeysFromFlea: false`, `banKeysFromFence: false`), `EconomyFeature` performs **zero** database or config mutations.
  - When `banKeysFromFlea: true`, `EarlyPlugin` (`499,900`) and `LatePlugin` (`1,000,000`) add all cataloged and late-loaded keys/keycards to `RagfairConfig.Dynamic.Blacklist.Custom` and set `TemplateItem.Properties.CanSellOnRagfair = false`. When `banKeysFromFence: true`, both phases sync all cataloged and late-loaded keys into `TraderConfig.Fence.Blacklist`.
- **`customContainerTargets`:** Add extra 24-hex container template IDs (such as Shturman's Stash or modded crates) mapped to target `keys/100` inside `"custom"` without modifying their grid dimensions.

</details>

<details>
<summary><strong>Building, Testing & Packaging (.NET 10)</strong></summary>

- **Build (`Release`):**
  ```powershell
  dotnet build .\DynamicKeyLoot\DynamicKeyLoot.csproj -c Release
  ```
- **Run Unit, Schema & Golden-Fixture Simulation Tests (`~3s`, no SPT install required; live SPT tests report explicit `Skipped`):**
  ```powershell
  dotnet test .\DynamicKeyLoot.Tests\DynamicKeyLoot.Tests.csproj -c Release
  ```
- **Run Optional Live `SPT_Data` & Whole-Raid `LocationLootGenerator` Parity Check (Read-Only):**
  ```powershell
  $env:SPT_DATA_PATH = "C:\Path\To\SPT\SPT_Data"
  dotnet test .\DynamicKeyLoot.Tests\DynamicKeyLoot.Tests.csproj -c Release
  ```
- **Deterministic Release Packaging:** `.\release.ps1 -PackageOnly` validates `config.jsonc` and `data/key_catalog.jsonc` against their Draft 2020-12 JSON Schemas, runs the Release test suite, builds cleanly, enforces the 6-file staging allowlist (including `LICENSE`), and verifies `DynamicKeyLoot-<Version>.zip`.

</details>
