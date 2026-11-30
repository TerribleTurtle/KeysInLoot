# Dynamic Key Loot

**SPT `4.1.x` (`.NET 10`)** · **Server-only *(FIKA host only)*** · **Dependencies: None** · **Mid-wipe safe**

*(Running SPT 4.0.x? Legacy [v2.1.4](https://github.com/TerribleTurtle/DynamicKeyLoot/releases/tag/2.1.4) remains available.)*

In vanilla Tarkov, nearly a third of all keys have a 0% chance to spawn in containers, Safes drop zero keys, and dozens of loose world key spawns sit below 0.3%. **Dynamic Key Loot** makes every tradable key and keycard findable through normal raids across all 13 maps (including Labyrinth) while keeping non-key loot, `2x2` Jacket grids, and key prices vanilla out of the box.

- **Containers adapt as you play:** Jackets, Filing Cabinets, Duffle Bags, Safes, and Dead Scavs scale key quality with your PMC level, tilt toward keys for the map you are raiding, trim duplicates of standard keys you already own, and boost unowned active quest keys.
- **Revives broken world key spawns:** Ultra-low static key hooks become realistic to check without turning generous spots (like Customs Machinery or Shoreline's high-chance hooks) into guaranteed drops or touching GPU/LedX mixed spawns.
- **Protects quest progression & rare world spawns:** Keeps Customs Dead Scav's `Unknown key` safe even if you zero multipliers, and keeps `1`-per-raid world keys (*Relaxation*, *Skybridge*, *Labs residential*) out of containers so containers cannot eat their world spawn.
- **Solo & FIKA co-op ready:** Isolates solo raids automatically and averages active human squadmates in FIKA while ignoring Headless hosts and logged-out players.

## Install

1. Stop your SPT server.
2. Download `DynamicKeyLoot-<Version>.zip` from [Releases](https://github.com/TerribleTurtle/DynamicKeyLoot/releases).
3. Extract the archive into `<SPT_Root>/SPT_Runtime/` so that `<SPT_Root>/SPT_Runtime/user/mods/DynamicKeyLoot/DynamicKeyLoot.dll` exists.
4. Start the server and confirm the console prints `[DynamicKeyLoot] Ready v3.0.0 (preset: Balanced, catalog: 217 keys/keycards across 13 locations).`

- **FIKA Co-op:** Install on the **server host only**—clients and Headless machines do not need this mod.
- **Upgrading from 2.x (`KeysInLootExtended`):** Delete any old `SPT_Runtime/user/mods/KeysInLootExtended` folder first. Older `config.jsonc` files are backed up automatically without overwriting prior backups and upgraded to v4 (`enabled: false` is preserved if disabled).

## Presets

**Balanced** is active out of the box and needs no edits for most playthroughs. To switch, change `"preset"` near the top of `config.jsonc` and restart the server:

| Preset | Typical Container Feel *(Jackets / Drawers / Duffles & Safes)* | Smart Rules & Progression | Grids & Key Prices |
| :--- | :--- | :--- | :---: |
| *Vanilla (Off)* | `~1 / 17` Jackets (`~1 / 6` Customs) · `~1 / 19` Drawers · `0` Safes (`67` keys = `0%`) | None (`0.05%–0.3%` world hooks) | `2x2` · `100%` |
| **Hardcore** | `~1 / 10` Jackets · `~1 / 21` Drawers · `~1 / 40` Duffles & Safes *(2x rarer top keys)* | Slower level curve (`L32`) · `2.2x` map tilt · Anti-dupe **Off** · `2.0x` quest · `3.0x` world hooks (`15%` cap) | `2x2` · `100%` |
| **Balanced** *(Default)* | `~1 / 7` Jackets (`~1 / 6` Customs) · `~1 / 18` Drawers · `~1 / 29` Duffles & Safes | Standard curve (`L22`) · `1.6x` map tilt · `-35%` anti-dupe · `3.0x` quest · `4.0x` world hooks (`15%` cap) | `2x2` · `100%` |
| **Casual** | `~1 / 4` Jackets · `~1 / 11` Drawers · `~1 / 13` Duffles & Safes *(Colored cards everywhere)* | Fast curve (`L16`) · `3.0x` map tilt · `-55%` anti-dupe · `4.0x` quest · `8.0x` world hooks (`25%` cap) | `2x2` *(28% 2-item)* · `100%` |
| **Custom** | Full manual control via the `"custom"` section in `config.jsonc` | Fully configurable | Configurable |

- **Vanilla grids & Cultist Circle safe:** All built-in presets leave `2x2` Jacket grids and `1.0x` Handbook/Flea prices untouched—no modded grid tells, no empty Jacket rolls, and full Cultist Circle `350k`/`400k RUB` sacrifice values.
- **Hardcore keeps duplicate fodder:** Anti-duplicate dampening defaults to **Off** on `Hardcore` so No-Flea players still get spare keys for Therapist roubles and Cultist Circle sacrifices.

## Quick Tweaks (`config.jsonc`)

Everyday settings sit at the top of `config.jsonc` and work on **any** preset (`null` keeps your active preset's default):

| Setting | Default | What It Does |
| :--- | :---: | :--- |
| `enabled` | `true` | Turn the mod on or off without uninstalling. |
| `preset` | `"Balanced"` | `"Hardcore"`, `"Balanced"`, `"Casual"`, `"Custom"`, or `"Disabled"`. |
| `spawnWeightMultiplier` | `1.0` | Global container key-rate multiplier (`1.5` = +50% keys, `0.5` = half). |
| `fleaPriceMultiplier` / `traderPriceMultiplier` | `null` | `null` = preset (`1.0`). Set e.g. `0.5` to halve Flea or Trader/Handbook key prices (syncs `LiveFleaPrices` and Therapist's cash Labs card). |
| `mapMultipliers` | `{ customs: 1.20, laboratory: 1.25, labyrinth: 1.25 }` | Case-insensitive per-map container multipliers (`bigmap`/`customs`, `tarkovstreets`/`streets`, or modded map IDs). |
| `containerMultipliers` | `{}` | Optional per-family multipliers (`jacket`, `duffleBag`, `deadScav`, `filingCabinetDrawer`, `safe`). |
| `debugLogs` | `false` | Logs startup grid snapshots and per-raid map, party level, and active player count. |

<details>
<summary><strong>Advanced Smart-Rule & Safety Overrides (14 settings)</strong></summary>

| Setting | Default | What It Does |
| :--- | :---: | :--- |
| `maxCombinedKeyMultiplier` | `15.0` | Ceiling on stacked per-key multipliers (`Level * AntiDupe * Quest <= 15.0x`). |
| `banKeysFromFence` | `false` | Opt-in toggle to blacklist all 217 keys from Fence's shop (`false` on all presets). |
| `enableLevelScaling` | `null` | Shifts tier quality by PMC/party level without lowering Level-1 total key counts. |
| `enableHomeMapBoost` / `homeMapBoostMultiplier` | `null` | Tilts container drops toward keys that unlock doors on the current map (`1.6x` Balanced, `2.2x` Hardcore, `3.0x` Casual). |
| `enableOwnedKeyDampening` / `ownedKeyMultiplier` | `null` | Trims standard keys already owned in usable condition (`0.65` Balanced, `0.45` Casual, `1.0` Hardcore, `0.0` removes). |
| `exemptJackpotKeysFromDampening` | `null` | Spares all 13 Keycards, 29 `1..10`-use keys, Chekannaya 15, and `<=10`-use modded keys from anti-dupe. |
| `enableQuestKeyBoost` / `questKeyBoostMultiplier` | `null` | Boosts unowned door keys required by active (`Started`) quests (`3.0x` Balanced, `2.0x` Hardcore, `4.0x` Casual). |
| `enableLooseKeyBoost` / `looseKeyMultiplier` / `maxLooseKeyProbability` | `null` | Lifts ultra-low world key hooks smoothly up to `maxLooseKeyProbability` (`0.15` Balanced/Hardcore, `0.25` Casual). |
| `protectCappedWorldKeySpawns` | `true` | Keeps `LootMaxSpawnLimits == 1` world keys out of containers globally across all maps (detected dynamically from live config). |

</details>

---

## Compatibility

**FIKA / Co-op:**
- **Project FIKA:** Fully supported (**server host install only**). Averages active squadmates' levels, only dampens duplicates once everyone owns a usable copy, boosts active quest keys needed by any squadmate, and ignores Headless host profiles.

**Compatible With (SPT 4.1):**
- **SVM (Server Value Modifier):** Respects early and late SVM key durability changes, loot multipliers, and custom container grid sizes without overwriting or shrinking them.
- **Live Flea Prices & Cultist Circle Improvements:** Default `1.0x` key pricing leaves live Flea prices and `350k`/`400k` Cultist Circle sacrifice values untouched (and syncs cleanly if you set custom price multipliers).
- **Item Limits Begone & Custom Spawn Limits:** Fully compatible with **Item Limits Begone**; single-copy world keys (*Relaxation*, *Skybridge*, *Labs residential*, plus any modded `cap=1` keys) also unlock automatically inside containers whenever `LocationConfig.LootMaxSpawnLimits` is raised or removed.
- **Gilded Key Storage:** Keys stored inside Gilded Key Storage cases, Keytools, Docs Cases, and SICC Cases are detected normally for anti-dupe and active quest checks.
- **WTT-CommonLib & Custom Content/Map Mods:** Automatically picks up early and late-loaded (`500,001..999,999`) custom keys, durability overrides, grid edits, and custom maps.
- **AI, Spawning & UI Mods:** Zero overlap with **SAIN**, **BigBrain**, **Waypoints**, **Questing Bots**, **Acid's Bot Placement / Progressive Bot System**, **BetterKeys**, **UI Fixes**, **MoreCheckmarks**, **Show Me The Money / Item Valuation**, or **Dynamic Maps** (never touches bot loadouts, AI, key descriptions/colors, or client UI).

**Not Compatible With:**
- Other mods that directly overwrite container key tables (**KeysInLootExtended**, **Keys In Loot**, **KeyHunter**).

---

## FAQ & Troubleshooting

- **Is this safe to add or remove mid-wipe?** Yes. The mod changes raid loot generation on the fly and does not write custom items or data to your profile.
- **How do I verify it is working?** Look for `[DynamicKeyLoot] Ready v3.0.0 ...` in the SPT server console on startup, or set `"debugLogs": true` in `config.jsonc` to print per-raid map and party-level evaluations.
- **What happens if I break JSON syntax in `config.jsonc`?** Your broken file is saved to a non-clobbering `config.corrupt.backup.jsonc` backup and replaced with a fresh default config so the server still boots cleanly.
- **Does this lower GPU/LedX drops or Cultist Circle values?** No. Mixed valuable loose spawns stay strictly non-key mass-neutral (`0.00%` GPU/LedX loss), and all built-in presets leave Handbook and Flea key prices at `1.0x`.
- **Found a bug or mod conflict?** Open a report on [GitHub Issues](https://github.com/TerribleTurtle/DynamicKeyLoot/issues) with your SPT version, preset, and server log snippet.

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
Root spawnpoint items join `ItemDistribution[].ComposedKey.Key` to `SptLootItem.ComposedKey`, returning shallow-cloned `LooseLoot` / `Spawnpoint` / `LooseLootItemDistribution` views from immutable `ConditionalWeakTable` baselines so cached `LooseLoot` instances remain thread-safe and never compound across raids:
- **Guaranteed Spawns (`IsAlwaysSpawn == true` or `baseProb >= 1.0`):** Outer `Probability` stays untouched; relative key weights scale by smart rules (restoring baseline weights if `0.0` dampening zeroes all entries).
- **Non-Guaranteed Pure Key Spots:** Let `m = looseKeyMultiplier * avgMod` and `cap = clamp(maxLooseKeyProbability, 0.01, 0.95)`:
  - If `m <= 0` or `baseProb <= 0` (e.g. `ownedKeyMultiplier == 0.0` on owned keys): omitted from the raid's active spawnpoint list so SPT's `ProbabilityObjectArray.DrawAndRemove` never draws a `0/0` empty pool.
  - If `baseProb >= cap` (such as `36.1%` Customs Dorms Machinery or `48.1%` Shoreline hooks) and `m > 1`: **left `100%` untouched**.
  - If `baseProb < cap` and `m > 1`: mapped via smooth odds-saturation `odds = baseProb / (cap - baseProb)`, `newProb = (cap * m * odds) / (1 + m * odds)`—lifting `0.06%` dead hooks into findable `~0.24%–0.5%` territory while strictly preserving Shoreline's `6% < 13%` room hierarchy without flattening hooks into identical cap clones.
- **Mixed Valuable Spots (Giving Tree, Marked Rooms):** Outer `Probability` and non-key weights stay `100%` untouched, clamping total cataloged key weight `<= W_catKey_orig` (**`0.00%` GPU, LedX, or QuestItem loss**).

### 5. Solo vs. FIKA Co-op Raid Snapshot (`SessionRouteTracker` + `RaidSnapshotProvider`)
- Passive `Singleton` `SessionRouteTracker` (`TypePriority = 0`) observes `/client/match/local/start`, `/fika/raid/create`, `/client/game/start`, and `/client/game/logout` alongside SPT's `ProfileActivityService.GetActiveProfileIdsWithinMinutes(20)`.
- Solo non-Headless `/client/match/local/start` (within `30s`) isolates that single profile immediately; `/fika/raid/create` or Headless `/client/match/local/start` aggregates active human squadmates (`PartyLevel = round(average)`), excluding logged-out profiles (cleared on `/client/game/start`, truncated to whole Unix seconds, evicted after 20m, and failing open if `_activeProfiles` reflection is unavailable), uninitialized PMCs, and FIKA Headless hosts (`MemberCategory == 128` or `headless_` username prefix).

### 6. Built-In Preset Parameter Matrix

| Parameter | `Hardcore` | `Balanced` *(Default)* | `Casual` |
| :--- | :---: | :---: | :---: |
| **Container Targets / 100** *(Jacket / Drawer / Duffle / Safe / DeadScav)* | `10.0 / 4.8 / 2.5 / 2.5 / 2.0` | `15.0 / 5.5 / 3.5 / 3.5 / 2.5` | `28.0 / 9.5 / 8.0 / 8.0 / 6.0` |
| **Non-Safe Key Ratios** *(NotExist / Common / Rare / SuperRare / Apex)* | `1.0 / 1.0 / 0.50 / 0.18 / 0.025` | `1.0 / 1.0 / 0.55 / 0.22 / 0.05` | `1.0 / 1.0 / 0.60 / 0.28 / 0.07` |
| **Non-Safe Keycard Ratios** *(NotExist / Common / Rare / SuperRare / Apex)* | `0.12 / 0.12 / 0.10 / 0.06 / 0.0` | `0.15 / 0.15 / 0.12 / 0.08 / 0.0` | `0.20 / 0.20 / 0.15 / 0.10 / 0.025` |
| **Safe Key Ratios** *(NotExist / Common / Rare / SuperRare / Apex)* | `0 / 0 / 0.50 / 0.22 / 0.05` | `0 / 0 / 0.50 / 0.28 / 0.10` | `0 / 0 / 0.50 / 0.30 / 0.14` |
| **Safe Keycard Ratios** *(NotExist / Common / Rare / SuperRare / Apex)* | `0 / 0 / 0.12 / 0.08 / 0.025` | `0 / 0 / 0.15 / 0.12 / 0.05` | `0 / 0 / 0.15 / 0.14 / 0.07` |
| **Level Curve** *(min / full / max · rare / super / apex / card -> max)* | `1/32/48 · 0.40/0.15/0.05/0.10 -> 1.15` | `1/22/42 · 0.60/0.30/0.12/0.20 -> 1.25` | `1/16/34 · 0.75/0.50/0.30/0.40 -> 1.35` |
| **Jacket Item Counts** (`2x2` grid on all presets) | Vanilla (`override: false`) | Vanilla (`override: false`) | `[1: 72%, 2: 28%]` (`MaxCount = 2`) |

</details>

<details>
<summary><strong>Custom Mode, Economy Reconciliation & JSON Schemas</strong></summary>

- **IDE Autocomplete & Validation:** Both `config.jsonc` and `data/key_catalog.jsonc` ship with Draft 2020-12 JSON Schemas (`schemas/config.schema.json`, `schemas/key_catalog.schema.json`), and unrecognized keys trigger explicit startup console warnings via `[JsonExtensionData]`.
- **Three-Phase Custom Price Reconciliation (`EconomyFeature`):**
  - When `fleaPriceMultiplier` and `traderPriceMultiplier` are `1.0` (all built-in presets), `EconomyFeature` performs **zero** database mutations.
  - When overridden (`!= 1.0`), `EarlyPlugin` (`499,900`) scales `Handbook.Items`, `TemplateTable.Prices`, and pure-currency (`RUB`/`USD`/`EUR`) root `TradersTable` key offers (such as Therapist LL4's `166,500 RUB` Labs access keycard, leaving item barters untouched); `PostRagfairPlugin` (`900,100`) snapshots post-`RagfairCallbacks` Flea prices before `DrakiaXYZ-LiveFleaPrices` (`OnLoadOrder.PostLoad - 2` = `999,998`); and `LatePlugin` (`1,000,000`) reconciles `UseHandbookPrice` vs. `LiveFleaPrices`, late trader cash offers, and simulated NPC Flea offer currency requirements (`Requirements`, `SummaryCost`, `RequirementsCost`, leaving Handbook `ItemsCost` untouched) without double-scaling.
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
  $env:SPT_DATA_PATH = "C:\Path\To\SPT\SPT_Runtime\SPT_Data"
  dotnet test .\DynamicKeyLoot.Tests\DynamicKeyLoot.Tests.csproj -c Release
  ```
- **Deterministic Release Packaging:** `.\release.ps1 -PackageOnly` validates `config.jsonc` and `data/key_catalog.jsonc` against their Draft 2020-12 JSON Schemas, runs the Release test suite, builds cleanly, enforces the 6-file staging allowlist (including `LICENSE`), and verifies `DynamicKeyLoot-<Version>.zip`.

</details>
