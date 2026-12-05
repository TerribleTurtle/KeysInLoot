# How Keys In Loot Works (Math & Reference)

This guide covers the tuning constants, container calibration math, loose world-spawn curve, FIKA session tracking, and advanced config options behind Keys In Loot. For installation and everyday settings, see [README.md](../README.md).

All constants, thresholds, container template IDs, currency IDs, and built-in preset definitions live in [`KeysInLoot/Core/BalanceConstants.cs`](../KeysInLoot/Core/BalanceConstants.cs).

## 1. Built-in preset parameter matrix

| Parameter | `Hardcore` | `Balanced` *(Default)* | `Casual` | `Maniac` |
| :--- | :---: | :---: | :---: | :---: |
| Container Targets / 100 *(Jacket / Drawer / Duffle / Safe / DeadScav)* | `10.0 / 4.8 / 2.5 / 2.5 / 2.0` | `15.0 / 5.5 / 3.5 / 3.5 / 2.5` | `28.0 / 9.5 / 8.0 / 8.0 / 6.0` | `118.0 / 5.5 / 63.0 / 8.0 / 93.0` |
| Non-Safe Key Ratios *(NotExist / Common / Rare / SuperRare / Apex)* | `1.0 / 1.0 / 0.50 / 0.18 / 0.025` | `1.0 / 1.0 / 0.55 / 0.22 / 0.05` | `1.0 / 1.0 / 0.60 / 0.28 / 0.07` | `1.0 / 1.0 / 0.90 / 0.75 / 0.50` |
| Non-Safe Keycard Ratios *(NotExist / Common / Rare / SuperRare / Apex)* | `0.12 / 0.12 / 0.10 / 0.06 / 0.0` | `0.15 / 0.15 / 0.12 / 0.08 / 0.0` | `0.20 / 0.20 / 0.15 / 0.10 / 0.025` | `0.85 / 0.85 / 0.85 / 0.85 / 0.60` |
| Safe Key Ratios *(NotExist / Common / Rare / SuperRare / Apex)* | `0 / 0 / 0.50 / 0.22 / 0.05` | `0 / 0 / 0.50 / 0.28 / 0.10` | `0 / 0 / 0.50 / 0.30 / 0.14` | `0 / 0 / 0.85 / 0.75 / 0.55` |
| Safe Keycard Ratios *(NotExist / Common / Rare / SuperRare / Apex)* | `0 / 0 / 0.12 / 0.08 / 0.025` | `0 / 0 / 0.15 / 0.12 / 0.05` | `0 / 0 / 0.15 / 0.14 / 0.07` | `0 / 0 / 0.85 / 0.85 / 0.65` |
| Level Curve *(min / full / max · rare / super / apex / card -> max)* | `1/32/48 · 0.40/0.15/0.05/0.10 -> 1.15` | `1/22/42 · 0.60/0.30/0.12/0.20 -> 1.25` | `1/16/34 · 0.75/0.50/0.30/0.40 -> 1.35` | `OFF (1/10/25 · 1.0 -> 1.0)` |
| Home-Map Boost | `2.2x` | `1.6x` | `3.0x` | `1.6x` |
| Owned Duplicate Multiplier | `1.0` *(off)* | `0.65` *(35% fewer)* | `0.45` *(55% fewer)* | `1.0` *(off)* |
| Active Quest Boost | `2.0x` | `3.0x` | `4.0x` | `3.0x` |
| Loose World Multiplier / Cap | `3.0x` / `0.15` | `4.0x` / `0.15` | `8.0x` / `0.25` | `8.0x` / `0.25` |
| Jacket Grid & Container Item Rolls | `2x2` · Standard | `2x2` · Standard | `2x2` · Jacket `[1: 72%, 2: 28%]` | `3x3` Jacket · Jacket `[1: 20%, 2: 50%, 3: 25%, 4: 5%]`, Duffle `[1: 15%, 2: 35%, 3: 35%, 4: 15%]`, Scav `[2: 15%, 3: 30%, 4: 30%, 5: 25%]` |

## 2. Curated 4-tier key catalog (`data/key_catalog.jsonc`)

`KeyCatalog` runs at load priority `499,900` (`OnLoadOrder.HandbookCallbacks - 100`) and re-hydrates at `PostLoad` (`1,000,000`). It filters `TemplateTable.Items` down to 217 tradable vanilla keys and keycards (`Handbook.Price > 1.0 RUB`, non-`QuestItem`, `Type != "Node"`, non-blacklisted) and reads live `MaximumNumberOfUsage ?? 1` so durability and content mods work regardless of load order:

- `Common` (51 items): Starter, cabin, closet, and early utility keys (including *Saving the Mole*'s `TerraGroup science office key` mapped to `Sandbox` / `Sandbox_high`). Always stays at `1.0x` from Level 1 with `0.0` weight in Safes.
- `Rare` (85 items): Mid-tier loot rooms and standard progression quest keys.
- `SuperRare` (59 items): High-value loot rooms, 6 entry/utility keycards, and limited-use boss or Labyrinth keys.
- `Apex` (22 items): 7 Colored/Storage Keycards (6 Labs colored cards plus `TerraGroup storage room keycard`), 7 Marked Room keys, 4 Arena Ref Hideout keys, Chekannaya 15, Old house room, Car dealership closed section, and Rusted bloody key. Apex Keycards have `0.0` weight outside Safes on `Hardcore` and `Balanced` (Safes and loose world spawns only), and unlock across all containers on `Casual` (`0.025`) and `Maniac` (`0.60`, giving a `~4.65%` total non-Safe keycard share).
- Modded keys: Discovered automatically from `RarityPvE`, or promoted to `Apex` when Handbook base price is at least `600,000 RUB`.

### Target container templates

Keys are calibrated across 9 vanilla container templates in 5 families:

| Family | Count | Template IDs |
| :--- | :---: | :--- |
| Jackets | 2 | Standard `578f8778245977358849a9b5`, Labyrinth `67adf4a95247ac91530fcec7` |
| Duffle Bags | 2 | `SportBag` `578f87a3245977356274f2cb`, `SportBag_adv` `61aa1e9a32a4743c3453d2cf` |
| Dead Scavs | 2 | Standard `5909e4b686f7747f5b744fa4`, Labyrinth `67adf5752fc5ee84020a9940` |
| Filing Cabinet Drawers | 1 | `578f87b7245977356274f2cd` |
| Safes | 2 | Standard `578f8782245977354405a1e3`, TerraGroup `66acff0a1d8e1083b303f5af` |

The Streets bank teller cash drawer (`SafeBank` `64d11702dd0cd96ab82c3280`) is excluded because it only spawns cash (`[Rubles, Euro, Dollars]`).

## 3. Container weight pipeline and `M1` calibration

When a raid generates loot on map `m`, each target container runs a 3-stage pipeline:

1. Dynamic single-copy pre-filter (`protectCappedWorldKeySpawns`): When enabled (`true` by default), any cataloged or modded key with `LocationConfig.LootMaxSpawnLimits == 1` on any map gets its container weight and native quest floor zeroed globally. If another mod raises or removes that spawn limit, the key unlocks in containers automatically.
2. Stage 1 (`BaseScale` and post-level mass `M1`): Each key's container tier weight `u_i` is multiplied by its party-level curve multiplier `LevelMult_i`, giving `w1_i = u_i * LevelMult_i` and total post-level mass `M1 = sum(w1_i)`.
   - Below `fullLevel`, `Rare`, `SuperRare`, `Apex`, and `Keycards` interpolate linearly from `atMin -> 1.0`. Above `fullLevel`, `Rare` caps at `1.0`, while `SuperRare`, `Apex`, and `Keycards` scale up to `highTierAtMax` at `maxLevel`.
   - Dividing container scale `alpha` by `M1` (never raw `u_i`) keeps total keys per 100 containers flat from Level 1 to Level 79 while shifting quality upward as you level.
3. Stage 2 (`MassPreservingSkew` / `HomeMapAffinity`): Keys whose `homeMaps` match the current map (`!isMapEntryKey`, case-insensitive) are multiplied by `homeMapBoostMultiplier` (`ws_i`) and re-normalized back to `M1`: `w2_i = ws_i * (M1 / sum(ws_i))`. Total keys per 100 containers stays unchanged.
4. Stage 3 (`PerKeyFilter`: owned dampening, active quest boost, and opt-in wishlist focus):
   - Usable copy check: A key in stash counts as usable when `maxUses <= 0` (unlimited or `UnbreakableKeys`), `used < 1` (for `1/1` single-use keys), or `(maxUses - used) > min(2, maxUses - 1)`. Multi-use keys keep a 2-use buffer so replacements can drop before a key breaks.
   - Owned dampening: Multiplies `w2_i` by `ownedKeyMultiplier` only when every active player in the squad owns a usable copy and the key is not exempt. Single-use (`maxUses == 1`) keys are always exempt. When `exemptJackpotKeysFromDampening` is `true`, exemptions also cover all 43 curated jackpot/consumable items (all 13 Keycards, 29 `1..10`-use keys, and `Chekannaya 15`), uncurated Keycards, and `<=10`-use modded keys.
   - Active quest boost: Multiplies `w2_i` by `questKeyBoostMultiplier` when at least one active player in the squad has a linked quest `Started` and lacks a usable copy (checked per player so owned sibling keys on multi-key quests don't get over-boosted).
   - Opt-in Wishlist Key Focus (`enableWishlistKeyBoost`, `false` by default; `wishlistKeyBoostMultiplier = 2.5`): `RaidSnapshotProvider` intersects `PmcData.WishList` with `IKeyCatalog.ById` so shared EFT Flea/Hideout non-key barter entries and `<= 1 RUB` puzzle items are ignored. While at least one active player who wishlisted key `k` lacks a usable copy (pausing once owned and waking back up at `<= 2` uses left), `WishlistKeyBoostFeature` evaluates target-eligible (`w > 0`) unowned wishlisted keys `K_p` per player using `LootTarget.CappedWorldKeyIds` (`null` on loose) and container `tierRatios`: `b_p(k) = (mult - 1) * min(1, 8 / K_p)` (`MaxEffectiveWishlistKeys = 8`), `raw(k) = max_p b_p(k)`, and caps total squad bonus `sum_k raw(k) <= 8 * (mult - 1)`. Zero-weight container items (such as Colored Keycards outside Safes on `Hardcore`/`Balanced` or `cap=1` world keys in containers) don't receive container boosts or dilute `K_p`, and a player starring 200+ keys can't inflate drop volume or dilute FIKA teammates.
   - Stack ceiling and per-key overrides (no re-normalization): `stackedMult_i = clamp(LevelMult_i * ownedMult_i * questMult_i * wishMult_i, 0, maxCombinedKeyMultiplier)` (`15.0` default), followed outside that clamp by `userMult_i` (`0.0` when `excludedKeys` or `keyMultipliers == 0.0` matches `i`, `keyMultipliers[i]` in `(0, 1000]` when configured, or `1.0` otherwise): `w3_i = w2_i * (stackedMult_i / LevelMult_i) * userMult_i`. Keeping Stage 1 (`M1`) and Stage 2 (`HomeMapAffinity`) on the full catalog prevents clutter bans from inflating top-tier keys and prevents single-key boosts from draining unboosted quest keys.
5. Live container calibration and focused native quest floor:
   - Pristine `(VanillaCounts, VanillaItems)` baselines are cached per `StaticLootDetails` instance in a `ConditionalWeakTable`. Every `LazyLoad` call returns shallow-cloned `StaticLoot` and `StaticLootDetails` views so cached pools stay thread-safe and never compound across raids.
   - Calibration measures active `W_nonKey` (excluding inactive seasonal items and `LootableItemBlacklist`) and expected item draws `E_cal[N]` bounded by container grid area `CellsH * CellsV` (`E_post[N]` on built-in presets; `E_vanilla[N]` on `custom.*ItemCounts` and `customContainerTargets`, refreshed non-destructively at `PostLoad`).
   - Per-slot key share is `s0 = clamp((targetKeysPer100 * containerMult) / (100 * E_cal[N]), 0, 0.95)`, odds are `rho0 = s0 / (1 - s0)`, and `alpha = (W_nonKey * rho0 * spawnWeightMultiplier * mapMultiplier) / M1`. Keys emit `W_i = clamp(alpha * w3_i, 0, 1e30)` whenever `W_i > 1e-9`; if post-Stage-3 `sum(W_i)` exceeds the `0.95` slot-share ceiling (`19 * W_nonKey`) under extreme `keyMultipliers`, `W_i` scales down proportionally so containers always retain at least 5% non-key barter loot.
   - Focused native quest floor: When a vanilla container pool holds at most 2 cataloged keys and a native quest key holds at least 1% share (such as Customs Dead Scav, where `Unknown key` is the sole key at 5.193%), unowned native quest-key floors are solved simultaneously (`wRest * share_k / (1 - sumShares)`) even at `0x` global, map, or container multipliers. The floor is skipped when the key is explicitly excluded (`excludedKeys` or `keyMultipliers: 0.0`), scaled to `vanillaShare * userMult` when `0 < userMult < 1`, and released once an unused copy is owned.

## 4. World loose key spawns (`LooseLootFeature`)

Root spawnpoint items join `ItemDistribution[].ComposedKey.Key` to `SptLootItem.ComposedKey`. Non-key spawnpoints are skipped early, and transforms return shallow-cloned `LooseLoot`, `Spawnpoint`, and `LooseLootItemDistribution` views from immutable `ConditionalWeakTable` baselines.

- Guaranteed spawns (`IsAlwaysSpawn == true` or `baseProb >= 1.0`) and `SpawnpointsForced`: Outer `Probability` stays untouched. Relative key weights still scale by smart rules and `keyMultipliers`, restoring baseline weights if `0.0` dampening or `excludedKeys` zeroes every entry.
- Non-guaranteed pure key spots: `EvaluateLooseMultiplier` returns `0.0` for `excludedKeys` and multiplies the `maxCombinedKeyMultiplier`-clamped smart product by `keyMultipliers[i]`. Let `m = looseKeyMultiplier * avgMod` and `cap = clamp(maxLooseKeyProbability, 0.01, 0.95)`:
  - If `m <= 0` or `baseProb <= 0` (for example `excludedKeys`, `keyMultipliers == 0.0`, or `ownedKeyMultiplier == 0.0` on owned keys): the spot is omitted from the raid's active spawnpoint list so SPT's `ProbabilityObjectArray.DrawAndRemove` never draws from an empty pool.
  - If `0 < m <= 1` (early-level scaling, owned-key reduction, or sub-1 `keyMultipliers`): `newProb = clamp(baseProb * m, 0, 0.95)` across non-guaranteed pure key spots, including spots at or above `cap`.
  - If `baseProb >= cap` and `m > 1`: `clamp(baseProb, 0, 0.95)` (generous spots such as Customs Dorms Machinery at 36.1% or Shoreline spots at 48.1% are never boosted higher).
  - If `baseProb < cap` and `m > 1`: odds-saturation maps `odds = baseProb / (cap - baseProb)` to `newProb = (cap * m * odds) / (1 + m * odds)`. This lifts dead spawns into a findable range while preserving relative rarity order across rooms instead of flattening spots into identical cap clones.
- Mixed valuable spots (Giving Tree, Marked Rooms): Outer `Probability` and non-key weights stay 100% untouched. Smart rules (including opt-in Wishlist Key Focus) and per-key overrides apply to cataloged keys inside the pool (`0.0` zeroes excluded keys while shifting intra-key share across multi-key mixed pools), and total cataloged key weight clamps to `<= W_catKey_orig` (zero GPU, LedX, or `QuestItem` displacement; single-key mixed spots stay `1.0x`). Setting `enableLooseKeyBoost: false` leaves all loose world spawns untouched.

### Worked world-spawn examples (pure key spot, `avgMod = 1.0`)

| Vanilla Spot Chance | Hardcore (`3x`, cap `15%`) | Balanced (`4x`, cap `15%`) | Casual / Maniac (`8x`, cap `25%`) |
| :---: | :---: | :---: | :---: |
| 0.06% | 0.18% | 0.24% | 0.47% |
| 0.30% | 0.87% | 1.13% | 2.21% |
| 2.00% | 4.74% | 5.71% | 10.26% |
| 6.00% | 10.00% | 10.91% | 17.91% |
| 15.00% | 15.00% *(at cap)* | 15.00% *(at cap)* | 23.08% |

## 5. Solo vs. FIKA co-op raid snapshots

`SessionRouteTracker` (passive `Singleton`, `TypePriority = 0`) watches `/client/match/local/start`, `/client/match/local/end`, `/fika/raid/create`, `/fika/raid/join`, `/fika/raid/leave`, `/client/game/start`, and `/client/game/logout` alongside SPT's `ProfileActivityService.GetActiveProfileIdsWithinMinutes(20)`:

- Solo isolation: A standalone non-Headless `/client/match/local/start` within `30s` isolates that single profile immediately.
- FIKA squad mode: Player-hosted FIKA (`/fika/raid/create` followed by the host's `/client/match/local/start`), guest joins (`/fika/raid/join` and `sptSkipLootGeneration: true` starts), and server-hosted/Headless FIKA (`/fika/raid/create` or Headless `/client/match/local/start`) combine all player profiles active in the last 20 minutes, excluding Headless hosts (`PartyLevel = round(average)`).
- Map-to-map transits and cleanup: Active FIKA matches persist across chained transits (up to 6 hours) via `/client/match/local/end` (`locationTransit` or `ExitStatus.TRANSIT`), non-zero `transitionType`/`transition` payloads on `/client/match/local/start`, or SPT's pending `ProfileActivityRaidData.LocationTransit` fallback. Normal `/client/match/local/end`, `/fika/raid/leave` (host leave clears all sessions on that `serverId`), `/client/game/start`, and `/client/game/logout` clear active FIKA state so subsequent solo raids isolate cleanly.
- Exclusions: Logged-out profiles (cleared on `/client/game/start`, truncated to whole Unix seconds, evicted after 20 minutes, failing open if per-player timestamps are unavailable), uninitialized PMCs, and FIKA Headless hosts (`MemberCategory == 128` or `headless_` username prefix) are excluded.

## 6. Custom mode, Flea/Fence blacklists, schemas, and debug receipts

- JSON Schemas and validation: `config.jsonc` and `data/key_catalog.jsonc` ship with Draft 2020-12 JSON Schemas (`schemas/config.schema.json`, `schemas/key_catalog.schema.json`). Startup warnings flag unrecognized keys (`[JsonExtensionData]`), clamped out-of-range or whole-number percentage values, and non-null Section 3 fields overriding `"preset": "Custom"`.
- User overrides (`config.user.jsonc`): Optional JSONC file next to `config.jsonc` merged at the JSON object level before deserialization. Omitted fields inherit `config.jsonc`, nested objects (`mapMultipliers`, `containerMultipliers`, `keyMultipliers`, `custom`) merge key by key (removing any trimmed case-insensitive base matches before applying the override on map/container/MongoId keys), arrays (`excludedKeys`, `*ItemCounts`) replace wholesale, and explicit `null` resets nullable Section 3/`custom.*` fields or clears a `keyMultipliers` entry back to `1.0x` (use `1.0`, not `null`, to reset `mapMultipliers` or `containerMultipliers`). `configVersion` is optional (must be `4` if included); malformed or wrong-version override files warn, stay untouched on disk, and fall back to `config.jsonc`.
- Per-key overrides (`excludedKeys` and `keyMultipliers`): Additive across all presets using strict 24-hex EFT template `MongoId`s (copy `"id"`, not `"questIds"`, from `data/key_catalog.jsonc`), with `keyMultipliers` clamped to `[0.0, 1000.0]`. Resolution folds `0.0` multipliers into exclusions, gives `excludedKeys` precedence on overlap with a one-time warning, and warns once on malformed or case-duplicate hex IDs.
- Per-key startup diagnostics (`PostLoad` `1,000,000`): Logs active overrides with resolved `<Name> (<Id>)` labels and warns on IDs absent from the hydrated catalog (including copied `questIds`, `<= 1 RUB` puzzle keys, or unloaded mods), boosted keys with `0.0` container tier ratios on the active preset, boosted single-copy (`LootMaxSpawnLimits == 1`) world keys under `protectCappedWorldKeySpawns: true`, excluded quest keys, and overrides configured while `enableLooseKeyBoost: false`.
- `Custom` mode and `customContainerTargets`: When `"preset": "Custom"` is active, leave Section 3 Smart Dynamic Rules set to `null` (any non-null Section 3 value overrides the matching `"custom"` field). Inside `"custom"`, `customContainerTargets` maps extra 24-hex container template IDs (such as Shturman's Stash or modded crates) to target `keys/100` without modifying their grid dimensions.
- Opt-in Flea and Fence blacklisting (`EconomyFeature`): With both flags `false` (default), `EconomyFeature` makes zero database or config edits. When `banKeysFromFlea` is `true`, `EarlyPlugin` (`499,900`) and `LatePlugin` (`1,000,000`) add all cataloged and late-loaded keys/keycards to `RagfairConfig.Dynamic.Blacklist.Custom` and set `TemplateItem.Properties.CanSellOnRagfair = false`. When `banKeysFromFence` is `true`, both phases sync those keys into `TraderConfig.Fence.Blacklist`.
- Conditional pre-raid loot receipt (`RaidLootReceiptFeature`):
  - Default (`debugLogs: false`): `KeysInLootDiagnosticPlugin` (`TypePriority = int.MaxValue`) exits early unless both `enabled` and `debugLogs` are `true`. All `HarmonyLib` calls live inside non-inlined `HarmonyReceiptBridge` helpers so `0Harmony.dll` never loads unless `debugLogs` is enabled.
  - Enabled (`debugLogs: true`): Hooks `LocationLootGenerator.GenerateLocationLoot(string)` (`Priority.First` prefix, `Priority.Last` postfix, finalizer) in read-only mode via a `[ThreadStatic]` `RaidReceiptContext` and passive `StaticContainers` observers to log one `<= 25`-line receipt per raid (skipping `hideout` and clamping `shownCount` against remaining line budget so copy accounting stays exact), reporting effective config (including inline `| overrides=X excl, Y mult` when active) and SPT multipliers, session resolution, PMC nicknames, active smart rules (including inline `WISH` status and skipping excluded keys) and native quest floor status, observed vs. expected `keys/100` per container family, loose spawn stats, and up to 12 prioritized spawned keys (tagged with target-aware `, WISH-X.XXx` against `Safe`, non-Safe, or `Loose` sources and `, User-X.XXx` when `userMult != 1.0`). Outside `GenerateLocationLoot`, container and loose loot modules emit standalone summary lines.
