# Changelog

## [3.1.0]

> **SPT `5.0.x` (`.NET 10`) · Server-Only *(FIKA Host Only)* · Mid-Wipe Safe**
> Extract `KeysInLoot-3.1.0.zip` directly into your SPT `5.0` root folder (the folder containing `EscapeFromTarkov.exe` and `SPT_Runtime/`, creating `SPT_Runtime/user/mods/KeysInLoot/`).
> **On SPT `4.1.x`?** Stay on [`2.2.0`](https://github.com/TerribleTurtle/KeysInLoot/releases/tag/2.2.0) — `3.x` targets `SPT ~5.0.0` and will not load on `4.1.x`.

Adds a built-in SPT `5.0` Server Information Center (SIC) web configuration UI and live next-raid config reload—no extra mods or setup required.

### What's New
- Built-in Server Information Center web UI (`/keys-in-loot`): Automatically appears in SPT's SIC sidebar and Mod Pages after install, organized into three tabs (**General & Rules**, **Containers & Maps**, and **Key Overrides**) styled to match SPT `5.0` across desktop and mobile viewports.
- Live next-raid reload & comment-preserving overrides: Switch presets (`Balanced` ↔ `Hardcore`), adjust Smart Dynamic Rules, Wishlist Key Focus, Bad-Luck Protection, `debugLogs` raid receipts, container/map multipliers, or searchable per-key exclusions and multipliers without restarting SPT. Saves only minimal diffs to `config.user.jsonc` while keeping `config.jsonc` comments and any hand-edited Section 5 `custom` overrides untouched.
- Built-in `/configs` integration & safety guards: Registers KeysInLoot under `/configs` → **Mods** for raw JSON and `custom` table editing, detects runtime-vs-disk drift, warns automatically before and after saving startup-only Flea, Fence, or container-grid changes (clearing immediately if reverted to boot-matching settings), and requires confirmation before **Reset Overrides** deletes `config.user.jsonc`.

### Upgrading from 3.0.0
- Drop-in update: `configVersion` stays `4` and all drop-rate math and presets are unchanged. Existing `config.user.jsonc` overrides carry over cleanly.

See the [README](https://github.com/TerribleTurtle/KeysInLoot#readme) for setup examples and helper details, or [How It Works](https://github.com/TerribleTurtle/KeysInLoot/blob/main/docs/how-it-works.md) for the full preset and calibration reference.

## [3.0.0]

> **SPT `5.0.x` (`.NET 10`) · Server-Only *(FIKA Host Only)* · Official SPT `5.0` Release**
> Extract `KeysInLoot-3.0.0.zip` directly into your SPT `5.0` root folder (the folder containing `SPT_Runtime/`, creating `SPT_Runtime/user/mods/KeysInLoot/`).
> **On SPT `4.1.x`?** Stay on [`2.2.0`](https://github.com/TerribleTurtle/KeysInLoot/releases/tag/2.2.0) — `3.0.0` targets `SPT ~5.0.0` and will not load on `4.1.x`.

Official SPT `5.0.0` release (Unity 6) compiled against stable `SPTushonka.*` `5.0.0` packages, with all 231 tradable keys and keycards curated, 10 target containers, 15 playable maps, and guards for SPT `5.0` story items, retired quests, and non-extractive raids.

### What's New
- Full SPT `5.0.x` support: Targets `SPT ~5.0.0` across 231 curated keys and keycards (52 Common, 87 Rare, 67 SuperRare, 25 UltraRare; 18 keycards including Safe-only *Blank RFID*; 78 quest keys / 76 default Bad-Luck Protection), removes deleted/deprecated 4.1 keys, and syncs renamed and updated SPT `5.0` quest keys.
- New containers & maps: Adds the Ground Zero Lift Safe (10 target containers total), adds `icebreaker` (`1.25x` default map multiplier), routes seasonal/dark Labs and Factory variants (`laboratory_dark`, `laboratory_event`, `factory_event`) to inherit parent home-map and multiplier defaults without overriding explicit per-variant config, and retunes `Maniac` Dead Scavs for SPT `5.0`'s expanded `5x5` grids.
- Story, retired-quest, & non-extractive raid protection: Blocks SPT `5.0` special-slot story keycards, Terminal-only keys, crafted A.P. keycards, and withheld/retired quests from random loot pools; skips loot injection, Bad-Luck streak updates, and `debugLogs` raid receipts on `sandbox_start` tutorial and `SaveItems = false` Terminal raids; and resolves SPT `5.0` story chapter names cleanly in `debugLogs` raid receipts.

### Upgrading from 2.x (SPT 4.1.x) or 3.0.0 Pre-Releases
- Requires SPT `5.0.x`: SPT `4.1.x` users should stay on [`2.2.0`](https://github.com/TerribleTurtle/KeysInLoot/releases/tag/2.2.0); SPT `5.0.x` requires `3.0.0`.
- Drop-in config compatibility: `configVersion` stays `4`, so existing `config.user.jsonc` files (presets, multipliers, opt-in Wishlist Key Focus, opt-in Bad-Luck Protection, and per-key overrides) carry over untouched. Note that SPT `5.0` introduces native Flea level locks (Lvl 25 keys, Lvl 30 keycards, Lvl 35 Marked keys), while `banKeysFromFlea` and `banKeysFromFence` remain `false` by default.

See the [README](https://github.com/TerribleTurtle/KeysInLoot#readme) for setup examples and helper details, or [How It Works](https://github.com/TerribleTurtle/KeysInLoot/blob/main/docs/how-it-works.md) for the full preset and calibration reference.

## [3.0.0-pre.2]

> **Pre-Release · SPT `5.0` Bleeding Edge (`5.0.0-pre.*`, `.NET 10`) · Server-Only · Not for SPT `4.1.x`**
> Extract `KeysInLoot-3.0.0-pre.2.zip` directly into your SPT `5.0` root folder (the folder containing `EscapeFromTarkov.exe` and `SPT_Runtime/`, creating `SPT_Runtime/user/mods/KeysInLoot/`).
> **On SPT `4.1.x`?** Stay on [`2.2.0`](https://github.com/TerribleTurtle/KeysInLoot/releases/tag/2.2.0) — this pre-release targets `SPT ~5.0.0` and will not load on `4.1.x`.

Updated SPT `5.0` Bleeding Edge preview build compiled and verified against `SPTushonka.*` `5.0.0-pre.202612152000` ahead of the stable `3.0.0` release.

### Changes
- SPT `5.0` BE package sync: Rebuilt against `SPTushonka.*` `5.0.0-pre.202612152000` and verified across all 231 curated keys/keycards, 10 target containers, 15 playable maps, and updated Dec 15 `SPT_Data` loot dumps.
- Live test parity: Updated the Streets *Rusted bloody key* loose-loot matrix assertions to verify exact dampening and cap-invariance directly against live `SPT_Data` probabilities.

### Notes for Bleeding Edge Testers
- Drop-in update from `3.0.0-pre.1`: `configVersion` stays `4`, so existing `config.user.jsonc` files carry over untouched. FIKA `5.0` co-op verification remains pending FIKA's `5.0` release.

See the [README](https://github.com/TerribleTurtle/KeysInLoot/blob/main/README.md) for SPT `5.0` setup details, or [How It Works](https://github.com/TerribleTurtle/KeysInLoot/blob/main/docs/how-it-works.md) for the full preset and calibration reference.

## [3.0.0-pre.1]

> **Pre-Release · SPT `5.0` Bleeding Edge (`5.0.0-pre.*`, `.NET 10`) · Server-Only · Not for SPT `4.1.x`**
> Extract `KeysInLoot-3.0.0-pre.1.zip` directly into your SPT `5.0` root folder (the folder containing `EscapeFromTarkov.exe` and `SPT_Runtime/`, creating `SPT_Runtime/user/mods/KeysInLoot/`).
> **On SPT `4.1.x`?** Stay on [`2.2.0`](https://github.com/TerribleTurtle/KeysInLoot/releases/tag/2.2.0) — this pre-release targets `SPT ~5.0.0` and will not load on `4.1.x`.

Early preview build migrating Keys In Loot to SPT `5.0` Bleeding Edge (compiled against `SPTushonka.*` `5.0.0-pre.202612031808`) for Escape from Tarkov `1.0` / Unity 6 testing ahead of the stable `3.0.0` release.

### What's New
- Full SPT `5.0` & EFT `1.0` support: Targets `SPT ~5.0.0` across 231 curated keys and keycards (52 Common, 87 Rare, 67 SuperRare, 25 UltraRare; 18 keycards including Safe-only *Blank RFID*; 78 quest keys / 76 default Bad-Luck Protection), removes deleted/deprecated 4.1 keys, and syncs renamed and updated EFT `1.0` quest keys.
- New containers & maps: Adds the Ground Zero Lift Safe (10 target containers total), adds `icebreaker` (`1.25x` default map multiplier), routes seasonal/dark Labs and Factory variants (`laboratory_dark`, `laboratory_event`, `factory_event`) to inherit parent home-map and multiplier defaults without overriding explicit per-variant config, and retunes `Maniac` Dead Scavs for SPT `5.0`'s expanded `5x5` grids.
- Story & non-extractive raid protection: Blocks EFT `1.0` special-slot story keycards, Terminal-only keys, crafted A.P. keycards, and withheld quests from random loot pools, skips loot injection and Bad-Luck streak updates on `sandbox_start` tutorial and `SaveItems = false` Terminal raids, and resolves EFT `1.0` story chapter names cleanly in `debugLogs` raid receipts.

### Notes for Bleeding Edge Testers
- Pre-release scope: Built and verified against SPT `5.0.0-pre.202612031808` and SPT `5.0` `SPT_Data` whole-raid simulations; late upstream BE changes before SPT `5.0.0` stable may require an updated build. FIKA `5.0` co-op verification is pending FIKA's `5.0` release.
- Existing `config.user.jsonc` files carry over cleanly: `configVersion` stays `4`, so your preset, multipliers, wishlist/bad-luck settings, and per-key overrides still work without rewriting your config. Note that SPT `5.0` introduces native Flea level locks (Lvl 25 keys, Lvl 30 keycards, Lvl 35 Marked keys), while `banKeysFromFlea` and `banKeysFromFence` remain `false` by default.

See the [README](https://github.com/TerribleTurtle/KeysInLoot/blob/main/README.md) for SPT `5.0` setup details, or [How It Works](https://github.com/TerribleTurtle/KeysInLoot/blob/main/docs/how-it-works.md) for the full preset and calibration reference.

## [2.2.0]

> **SPT `4.1.x` (`.NET 10`) · Server-Only *(FIKA Host Only)* · Mid-Wipe Safe**
> Extract `KeysInLoot-2.2.0.zip` into your SPT root folder (next to `EscapeFromTarkov.exe`, creating `SPT_Runtime/user/mods/KeysInLoot/`).

Adds two opt-in key-hunting helpers (Active Quest Bad-Luck Protection and in-game Wishlist Key Focus) while keeping all existing presets and drop rates unchanged unless you enable them.

### What's New
- Active Quest Bad-Luck Protection (`enableBadLuckProtection` and `badLuck*`, off by default): After 3 dry raids, adds `+0.5x` per raid up to `5.0x` on active quest keys (raising the combined cap to at least `30x`); covers 67 quest keys including *Chekannaya 15* and 1-use progression keys, while Colored/Storage Keycards and all 7 Marked keys stay off unless `badLuckIncludeJackpotKeys` is `true`. Counts Survived, Transit, 3+ minute Killed/MIA, and Player Scav raids toward PMC quests, and skips Left, Runner, quick deaths, FIKA spectators, and Headless hosts. Saves in `state/bad_luck_state.json` (nothing written while off) and resets when you extract a Found-in-Raid copy, ship one via BTR/Transit, die with a new copy in your secure container on a non-FiR quest, own enough copies, finish the quest, or hand it in mid-quest.
- In-game Wishlist Key Focus (`enableWishlistKeyBoost`, `wishlistKeyBoostMultiplier`, off by default): Boosts unowned cataloged keys and keycards starred on your EFT Wishlist (default `2.5x`, including Marked keys). Pauses once you own a usable copy, wakes back up at 2 or fewer uses left, ignores non-key Flea/Hideout wishlist items, and tapers past 8 unowned keys so large wishlists don't flood containers or drown out FIKA teammates.
- Debug receipts & FIKA improvements: Keeps `debugLogs` raid receipts within 25 lines with inline `WISH` and `BLP` tags, excludes host and guest FIKA spectators from loot snapshots and streak tracking, and preserves raid-start tracking when a player leaves a FIKA lobby early.

### Upgrading from 2.1.0
- Mid-wipe safe with no config break: `configVersion` stays `4`, existing `config.user.jsonc` files keep working as-is, and both new helpers default to `false` so existing presets behave the same out of the box.
- Quick opt-in via `config.user.jsonc`: Add `{ "enableBadLuckProtection": true }`, `{ "enableWishlistKeyBoost": true }`, or both to `SPT_Runtime/user/mods/KeysInLoot/config.user.jsonc` and restart the server. If you edited `config.jsonc` directly in 2.1.0, move your tweaks into `config.user.jsonc` before extracting `KeysInLoot-2.2.0.zip`.
- Using PityLoot: PityLoot works alongside Keys In Loot. If you use PityLoot, leave `enableBadLuckProtection` set to `false` (default) or turn off key scaling in PityLoot so both mods don't double-stack dry-streak bonuses on the same keys.

See the [README](https://github.com/TerribleTurtle/KeysInLoot#readme) for setup examples and helper details, or [How It Works](https://github.com/TerribleTurtle/KeysInLoot/blob/main/docs/how-it-works.md) for the full preset and calibration reference.

## [2.1.0]

> **SPT `4.1.x` (`.NET 10`) · Server-Only *(FIKA Host Only)* · Mid-Wipe Safe**
> Extract `KeysInLoot-2.1.0.zip` into your SPT root folder (next to `EscapeFromTarkov.exe`, creating `SPT_Runtime/user/mods/KeysInLoot/`).

Adds per-key drop controls and update-safe user config files while keeping all existing presets and drop rates the same.

### What's New
- Per-key drop controls (`excludedKeys` and `keyMultipliers`): Exclude specific keys or scale individual key odds (`0.0` to `1000.0`) across containers and random world spawns on any preset. Active overrides show up in the server console on startup (and in `debugLogs` raid receipts).
- Update-safe user config (`config.user.jsonc`): Put just the settings you want to change in `SPT_Runtime/user/mods/KeysInLoot/config.user.jsonc` so future updates can replace `config.jsonc` without wiping your edits. Nested sections like `mapMultipliers` merge key by key, and if there's a typo, the server leaves your files untouched and falls back to `config.jsonc`.
- Clearer setup docs: Added a per-key scaling guide and `config.user.jsonc` examples in the README and `config.jsonc` comments.

### Upgrading from 2.0.0
- Mid-wipe safe and ready out of the box: `Balanced` is still the default preset (with `Hardcore`, `Casual`, `Maniac`, and `Custom` available anytime), so no changes are needed if you use the defaults.
- If you edited `config.jsonc` in 2.0.0: Extracting `KeysInLoot-2.1.0.zip` overwrites `config.jsonc`, so copy your changes into a new `config.user.jsonc` file and future updates will keep them automatically.

See the [README](https://github.com/TerribleTurtle/KeysInLoot#readme) for setup examples and the per-key scaling table, or [How It Works](https://github.com/TerribleTurtle/KeysInLoot/blob/main/docs/how-it-works.md) for the full preset reference.

## [2.0.0]

> **SPT `4.1.x` (`.NET 10`) · Server-Only *(FIKA Host Only)* · Mid-Wipe Safe**
> Extract `KeysInLoot-2.0.0.zip` into your SPT root folder (next to `EscapeFromTarkov.exe`, creating `SPT_Runtime/user/mods/KeysInLoot/`).

Complete SPT `4.1.x` release continuing from `v1.7.0`. Makes all 217 tradable keys and keycards findable across all 13 maps (including Labyrinth) while pacing progression naturally across your wipe.

### What's New
- Adaptive container drops: Jackets, Filing Cabinets, Duffle Bags, Safes, and Dead Scavs scale rarity with your PMC level, favor keys for your current map, cut repeats of standard keys you own, and boost unowned active quest keys.
- Lifted loose spawns: Ultra-low static world key spawns (below 0.3%) rise smoothly toward each preset's cap without reducing GPU, LedX, or mixed non-key loot.
- Protected quest & single-copy keys: Vanilla container quest spawns (like Customs Dead Scav's *Unknown key*) stay active while unowned, and single-copy world keys (*Relaxation*, *Skybridge*, *Labs residential*) stay out of containers so their world spawns are never blocked.
- Solo & FIKA co-op: Server-side only. Isolates your profile in solo raids and combines active human squadmates in FIKA co-op (ignoring Headless hosts and carrying across map transits).
- Mod & self-found friendly: Picks up modded keys, maps, and durability overrides (such as UnbreakableKeys) automatically, includes optional `banKeysFromFlea` / `banKeysFromFence` toggles, and never overwrites `config.jsonc` on typos.

### Presets (`config.jsonc`)

| Preset | Jackets | Drawers / Duffles / Safes / Scavs | Full rare odds by | Owned duplicates |
| :--- | :---: | :---: | :---: | :---: |
| Hardcore | ~1 in 10 | ~1 in 21 / 40 / 40 / 50 | Level 32 | Kept (cash & Cultist Circle) |
| **Balanced** *(Default)* | ~1 in 7 | ~1 in 18 / 29 / 29 / 40 | Level 22 | 35% fewer |
| Casual | ~1 in 4 | ~1 in 11 / 13 / 13 / 17 | Level 16 | 55% fewer |
| Maniac *(v1.7.0 Tribute)* | ~1.2 per Jacket (3x3) | ~1 in 18 / ~2 in 3 / ~1 in 13 / ~1 per Scav | Level 1 | Kept (cash & Cultist Circle) |
| Custom | Custom | Custom | Configurable | Configurable |

See the [README](https://github.com/TerribleTurtle/KeysInLoot#readme) for common settings and compatibility notes, or [How It Works](https://github.com/TerribleTurtle/KeysInLoot/blob/main/docs/how-it-works.md) for the full math and preset reference.
