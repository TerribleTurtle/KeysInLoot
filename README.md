# Keys In Loot (KIL)

![SPT 5.0.x](https://img.shields.io/badge/SPT-5.0.x-2ea043?style=flat-square)
![SPT 4.1.x Legacy](https://img.shields.io/badge/SPT_4.1.x-v2.2.0-57606a?style=flat-square)
![FIKA Host Only](https://img.shields.io/badge/FIKA_Co--op-Host_Only-0969da?style=flat-square)
![Mid-Wipe Safe](https://img.shields.io/badge/Save_Files-Mid--Wipe_Safe-1f883d?style=flat-square)
[![License: MIT](https://img.shields.io/badge/License-MIT-6e7781?style=flat-square)](LICENSE)

> **SPT `5.0.x` Server Mod (`v3.1.0`).** Still on **SPT `4.1.x`**? Download [`v2.2.0`](https://github.com/TerribleTurtle/KeysInLoot/releases/tag/2.2.0) from [GitHub Releases](https://github.com/TerribleTurtle/KeysInLoot/releases) or the **Versions** tab on [The Forge](https://sp-mod.com/mod/1248/keys-in-loot-kil) (SPT `3.11` `v1.7.0` is also under **Versions** on The Forge).

In vanilla Tarkov, 30 tradable keys and keycards never spawn in any static container, each map's Jackets cover only a fraction of the pool, standard Safes drop zero keys, and dozens of loose world spawns sit below 0.3%. Built for SPT `5.0.x` (EFT `1.0`), Keys In Loot makes all 231 tradable keys and keycards findable across all 15 playable maps (including Labyrinth, Icebreaker, and The Lab Dark) while keeping EFT 1.0 non-Flea story, Terminal, and Hideout-crafted keys out of random loot pools. You can also switch to the `Maniac` preset for the classic v1.7.0 3x3 Jacket drop feel.

## What it does

- Adaptive container drops: Jackets, Filing Cabinets, Duffle Bags, Safes, and Dead Scavs scale rarity with your PMC level, favor keys for your current map, cut repeats of standard keys you own, and boost unowned active quest keys.
- Lifted world key spawns: Static world spawns below 0.3% rise along a smooth curve toward each preset's cap. Generous spawns are never boosted higher, and mixed GPU or LedX spots keep 100% of their non-key drop share.
- Protected key spawns: Focused vanilla container quest spawns (like Customs Dead Scav's *Unknown key*) stay active while unowned, even at 0x global or map multipliers (unless you explicitly exclude that key). Single-copy (1-per-raid) world keys (*Relaxation*, *Skybridge*, *Labs residential*) stay out of containers so a container roll never eats their world spawn.
- Solo and FIKA co-op: Install on the server only. Solo raids isolate your profile automatically; FIKA co-op raids (including Headless hosts and transits) combine all active players in your squad.
- Optional key-hunting helpers (off by default): Focus unowned keys starred on your in-game EFT Wishlist (with an 8-key cap) or ramp odds for stubborn active quest keys across dry raids while leaving Marked keys and UltraRare Keycards untouched by default.
- Server Information Center (SIC) web UI: Open **KeysInLoot** (`/keys-in-loot`) from SPT's web dashboard (or edit raw JSON under `/configs` → **Mods**) to switch presets, tweak rules, adjust containers/maps, search keys by name, turn on `debugLogs`, and apply changes live on your next raid. Saves minimal overrides to `config.user.jsonc` without touching `config.jsonc` comments, warns before and after saving startup-only changes, flags `/configs` drift, and clears `config.user.jsonc` via a confirmed **Reset Overrides** action.

## Install (SPT `5.0.x`)

1. Stop your SPT `5.0.x` server.
2. Download `KeysInLoot-3.1.0.zip` from [The Forge](https://sp-mod.com/mod/1248/keys-in-loot-kil) or [GitHub Releases](https://github.com/TerribleTurtle/KeysInLoot/releases). *(On SPT `4.1.x`? Use [`v2.2.0`](https://github.com/TerribleTurtle/KeysInLoot/releases/tag/2.2.0) instead — `v3.x` targets `SPT ~5.0.0` only.)*
3. Extract the archive into your SPT root folder (the folder containing `EscapeFromTarkov.exe` and `SPT_Runtime/`):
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
4. Start the server and confirm this line in the console:
   ```text
   [KeysInLoot] Ready v3.1.0 (preset: Balanced, catalog: 231 keys/keycards across 17 locations).
   ```

> [!NOTE]
> FIKA Co-op: Install on the SPT server host only. Player clients and Headless machines don't need this mod.

## Pick a preset

`Balanced` is active by default and fits most playthroughs out of the box. Switch presets live in the **SPT Server Information Center** (`/keys-in-loot`)—or change `"preset"` in `config.user.jsonc` / `config.jsonc` and restart the server. Switching to or from `Casual` or `Maniac` also updates container grid/item-count caps on the next server restart.

| Preset | Jackets | Drawers / Duffles / Safes / Scavs | Full rare odds by | Owned duplicates |
| :--- | :---: | :---: | :---: | :---: |
| Hardcore | ~1 in 10 | ~1 in 21 / 40 / 40 / 50 | Level 32 | Kept (cash & Cultist Circle) |
| **Balanced** *(Default)* | ~1 in 7 | ~1 in 18 / 29 / 29 / 40 | Level 22 | 35% fewer |
| Casual | ~1 in 4 | ~1 in 11 / 13 / 13 / 17 | Level 16 | 55% fewer |
| Maniac | ~1.2 per Jacket | ~1 in 18 / ~2 in 3 / ~1 in 13 / ~1 per Scav | Level 1 | Kept (cash & Cultist Circle) |
| Custom | Custom | Custom | Configurable | Configurable |

*Vanilla rates vary by map: Customs Jackets sit near ~1 in 6, while most other maps sit around ~1 in 17, Drawers ~1 in 19, and standard Safes at 0.*

How the presets differ:

- Level scaling keeps total keys per 100 containers flat from Level 1 onward, while rare keys, Marked keys, and keycards ramp up to full drop rates by the level listed above (`Maniac` gives full odds immediately at Level 1)—bridging self-found key progression ahead of EFT 1.0's native Flea Market locks (Level 25 for mechanical keys, Level 30 for keycards, and Level 35 for Marked keys).
- `Balanced` and `Casual` cut repeat drops of standard multi-use keys in your stash while sparing keycards, 1-use keys, and rare limited-use keys. `Hardcore` and `Maniac` leave duplicates on for Therapist sales and Cultist Circle sacrifices; current-map doors get boosted on every preset (2.2x Hardcore, 1.6x Balanced and Maniac, 3x Casual), as do active unowned quest keys (2x Hardcore, 3x Balanced and Maniac, 4x Casual; stops once a quest finishes or you turn in a handover key mid-quest).
- `Casual` adds a 28% chance of 2-item Jacket rolls on the standard 2x2 grid and unlocks all 10 UltraRare keycards (Colored Labs cards, TerraGroup Storage, Blank RFID, and Boreas Compartment C-1/C-3) in all containers. `Maniac` is a classic 1.7.0 tribute: it expands Jackets to 3x3 and uses multi-item rolls across Jackets, Duffle Bags, and 5x5 Dead Scavs so its ~1.2 keys per Jacket (~6.2% keycards and ~4% top-tier rare/Marked keys) keep 90% to 101% of standard barter loot while leaving Drawers at ~1 in 18.
- Loose world spawns multiply ultra-low odds (3x Hardcore, 4x Balanced, 8x Casual and Maniac) up to a saturation cap (15% Hardcore and Balanced, 25% Casual and Maniac). A 0.06% spot moves to 0.18% on Hardcore, 0.24% on Balanced, and 0.47% on Casual and Maniac. Spots already at or above the cap are never boosted higher, though early-level scaling and duplicate reduction still apply to non-guaranteed spots.

## Common tweaks (SIC web UI or `config.jsonc`)

Use the **KeysInLoot** page (`/keys-in-loot`) in SPT's Server Information Center (**General & Rules**, **Containers & Maps**, and **Key Overrides**) to adjust presets, smart rules, maps, containers, `debugLogs`, and per-key overrides live (startup-only Flea/Fence and container-grid changes surface inline callouts, **Save (Restart Needed)**, and a post-save banner that clears automatically if reverted to boot settings), or edit `config.user.jsonc` / `config.jsonc` directly:

| Setting | Default | What it does |
| :--- | :---: | :--- |
| `enabled` | `true` | Turns the mod off without uninstalling. |
| `preset` | `"Balanced"` | `"Hardcore"`, `"Balanced"`, `"Casual"`, `"Maniac"`, or `"Custom"`. |
| `spawnWeightMultiplier` | `1.0` | Scales container key odds globally (`1.5` gives about 35% to 48% more keys; `0.5` cuts them roughly in half). |
| `banKeysFromFlea` / `banKeysFromFence` | `false` | Blocks all cataloged keys and keycards from the Flea Market or Fence for self-found runs without disabling the rest of the Flea. |
| `enableWishlistKeyBoost` / `wishlistKeyBoostMultiplier` | `false` / `2.5` | Boosts unowned keys and keycards starred on your in-game EFT Wishlist (pauses once owned, wakes back up at 2 or fewer uses, and tapers past 8 keys). |
| `enableBadLuckProtection` / `badLuck*` | `false` | Ramps odds for active quest keys after 3 dry raids (+0.5x per raid up to 5.0x; see options below). |
| `mapMultipliers` | `customs: 1.20`, `laboratory: 1.25`, `labyrinth: 1.25`, `icebreaker: 1.25` | Per-map container multipliers using map slugs, EFT internal IDs, or modded map IDs (`laboratory_dark` inherits `laboratory` unless overridden). |
| `excludedKeys` / `keyMultipliers` | `[]` / `{}` | Exclude specific keys or scale their odds (`0.0` to `1000.0`) across containers and random world spawns. |
| `debugLogs` | `false` | Logs a short per-raid loot receipt (session mode, active rules, container/loose stats, and spawned keys). |

Open `config.jsonc` for inline comments and editor autocomplete covering all 15 playable map slugs (plus seasonal event variants), per-container multipliers, per-key overrides, smart-rule overrides, and `Custom` mode.

### Focus your in-game Wishlist keys (optional)

If you'd rather star target keys in-game instead of copying 24-character IDs by hand, turn on Wishlist Key Focus in `config.user.jsonc` (or `config.jsonc`):

```jsonc
{ "enableWishlistKeyBoost": true }
```

Any cataloged key or keycard on your EFT Wishlist (including Marked keys) gets boosted by `wishlistKeyBoostMultiplier` (2.5x default) until you own a usable copy. The boost pauses once you have one, then wakes back up if a multi-use key drops to 2 uses left.

Because EFT shares one wishlist across Flea, Handbook, and Hideout items, non-key barter items are ignored. Starring more than 8 unowned keys tapers each bonus down so a huge wishlist won't flood containers or drown out your FIKA squadmates' picks. Preset limits still apply: UltraRare Keycards stay in Safes and world spawns on `Hardcore` and `Balanced`, single-copy (1-per-raid) world keys stay out of containers, and mixed valuable spots shift key-to-key odds without replacing GPUs or LedXs.

### Active Quest Bad-Luck Protection (optional)

If a quest key refuses to drop across several raids, turn on Bad-Luck Protection in `config.user.jsonc` (or `config.jsonc`):

```jsonc
{ "enableBadLuckProtection": true }
```

After 3 eligible dry raids without getting the key (`badLuckGraceRaids`), each dry raid after that adds +0.5x (`badLuckStepPerRaid`) up to 5.0x (`badLuckMaxMultiplier`). Boosted keys also get a higher combined multiplier cap (at least 30x instead of 15x) so stacked quest, wishlist, and bad-luck boosts don't get clipped early. Dry-raid counters persist across server restarts in `state/bad_luck_state.json`, and nothing is written while it's off.

- What counts: Survived and Transit raids always count. Killed and MIA raids count once you spend at least 3 minutes in raid (Left, Runner, quick deaths, non-extractive Ground Zero tutorial or Terminal raids, FIKA spectators, and Headless hosts are ignored). Player Scav raids count toward your active PMC quests by default (`badLuckIncludeScavRaids: true`).
- What resets a streak: Extracting a Found-in-Raid copy, shipping one via BTR or Transit, dying with a newly found copy in your secure container (for quests that don't require Found-in-Raid), already owning enough copies before raid start, finishing the quest, or handing the key in mid-quest.
- Marked keys & Keycards: All 10 UltraRare Keycards (Colored Labs, TerraGroup Storage, Blank RFID, and Boreas Compartment C-1/C-3) plus all 7 Marked keys stay excluded by default (`badLuckIncludeMarkedAndKeycards: false`). All 76 other quest keys stay covered, including *Chekannaya 15* and 1-use progression keys (*Rusted bloody*, *Car dealership closed*, *Labrys*, and *Labs access*).
- FIKA co-op: Uses the highest dry streak among squadmates who need the key. The boost pauses (without wiping personal streaks) if another active teammate owns a usable copy, unless the player who needs it still has an incomplete Found-in-Raid quest condition.

### Exclude or boost specific keys

The easiest way is the **Key Overrides** tab in SPT's Server Information Center (`/keys-in-loot`), where you can search every vanilla and modded key by name, map, rarity, or ID to exclude or multiply it live.

If you prefer editing files by hand, open `data/key_catalog.jsonc`, find the key by name, and copy its 24-character `"id"` field (not `"questIds"`):

```jsonc
"excludedKeys": ["5914578086f774123569ffa4"], // Dorm room 108 key
"keyMultipliers": {
  "5780cf7f2459777de4559322": 25.0 // Dorm room 314 marked key (25x)
}
```

Overrides work on every preset without shifting other keys' odds or touching 100% guaranteed world spawns. Use values below `1.0` to make a key rarer, `0.0` to exclude it, or values above `1.0` to boost it; boosts cannot unlock keys in containers where your preset blocks them (for example, UltraRare Keycards outside Safes on `Hardcore` or `Balanced`).

Because all 231 keys share the pool and rare tiers start much lower, the same multiplier affects Common keys, Marked keys, and world spawns differently (typical 1.0x map Jacket on `Balanced`, Level 22+):

| Multiplier | Common key (typical Jacket) | Marked / Ultra Rare key (typical Jacket) | 0.30% world spawn (15% cap) |
| :---: | :---: | :---: | :---: |
| `1.0` *(default)* | ~1 in 760 (0.13%) | ~1 in 15,100 (0.007%) | 1.1% |
| `5.0` | ~1 in 155 (0.65%) | ~1 in 3,030 (0.03%) | 4.4% |
| `25.0` | ~1 in 32 (3.2%) | ~1 in 610 (0.16%) | 10.1% |
| `100.0` | ~1 in 9 (11.4%) | ~1 in 155 (0.65%) | 13.4% |
| `1000.0` *(max)* | ~3 in 5 (57%) | ~1 in 16 (6.1%) | 14.8% |

Keys on their own home map drop roughly 1.6x more often (and slightly higher on Customs, Labs, Labyrinth, and Icebreaker). Rarer keys need higher multipliers than Common keys in containers: use `2.0` to `10.0` for Common or Rare keys and loose world spawns, or `25.0` to `100.0` for a Marked key or keycard (which start 20x rarer). Avoid stacking `100+` boosts on Common keys unless you want them taking over Jackets (containers always keep at least 5% non-key loot even at `1000.0`).

### Keep your settings across updates (`config.user.jsonc`)

Extracting a new release zip overwrites `config.jsonc`. Saving from SPT's Server Information Center (`/keys-in-loot` or `/configs` → **Mods**) automatically writes only your changed overrides to `SPT_Runtime/user/mods/KeysInLoot/config.user.jsonc` while leaving `config.jsonc` comments untouched. You can also create or edit `config.user.jsonc` by hand (on Windows, make sure Notepad doesn't save it as `config.user.jsonc.txt`):

```jsonc
{
  "preset": "Hardcore",
  "banKeysFromFlea": true,
  "mapMultipliers": { "woods": 1.5 },
  "keyMultipliers": { "5780cf7f2459777de4559322": 25.0 }
}
```

Restart the server and look for `[KeysInLoot] Applied user overrides from config.user.jsonc.` in the console. Anything listed here overrides `config.jsonc`; anything you omit inherits `config.jsonc` (and deleting `config.jsonc` regenerates a clean default file on startup).

How overrides merge (comments and trailing commas work; `configVersion` is optional and must be `4` if included; omit `"$schema"` so editors don't flag omitted base fields):

- Nested objects (`mapMultipliers`, `containerMultipliers`, `keyMultipliers`, `custom`) merge key by key, so adding `"woods": 1.5` keeps Customs, Labs, Labyrinth, and Icebreaker at their defaults. Set a key ID to `null` in `keyMultipliers` to clear a base entry; use `1.0` instead of `null` in `mapMultipliers` or `containerMultipliers`.
- Arrays like `excludedKeys` replace the base list wholesale (use `"excludedKeys": []` to clear base exclusions).
- Setting a Section 3 smart-rule option (like `enableLevelScaling` or `ownedKeyMultiplier`) to `null` resets it to your active preset's default. Section 1 and Section 2 settings need explicit values, not `null`.

If `config.user.jsonc` has a syntax or type error, the server logs a warning, leaves both files untouched, and falls back to `config.jsonc`.

## Mod compatibility

- Works out of the box: SVM, UnbreakableKeys, Live Flea Prices, Cultist Circle mods, Item Limits Begone, Gilded Key Storage, Keymaster, WTT-CommonLib (custom maps and keys), SAIN, BigBrain, Waypoints, Questing Bots, Acid's Bot Systems, BetterKeys, UI Fixes, MoreCheckmarks, Show Me The Money, and Dynamic Maps.
- Quick notes:
  - *Project FIKA:* Server host only. Combines players active in the last 20 minutes (ignoring Headless hosts and logged-out profiles), averages party level, cuts duplicates only when everyone owns a usable copy, and boosts active quest, opt-in wishlist (with an 8-key per-player cap), or opt-in Bad-Luck Protection keys needed by any active player. Returns to solo isolation after leaving co-op.
  - *PityLoot:* Works alongside Keys In Loot. If you use PityLoot, leave `enableBadLuckProtection` set to `false` (default), or turn off key scaling in PityLoot so both mods don't double-stack dry-streak bonuses on the same keys.
  - *Loot overhauls (LotsOfLootRedux, CustomLootPool, UltimateLootEditor):* Keys scale alongside global loot multipliers; lower `spawnWeightMultiplier` (e.g. `0.5`) or pick `Hardcore` if you want extra general loot without extra keys. On LotsOfLootRedux, keep `NormalizedStaticLootConfig` and `NormalizedLooseLootConfig` at `false` so custom rarity weights don't get flattened.
- Not compatible: Other mods that directly overwrite container key tables, such as KeyHunter.

## FAQ

### Safe mid-wipe?
Yes. Loot pools change in memory per raid and never write custom data to your profile. If you enable optional Bad-Luck Protection, dry-raid counters are stored separately inside the mod folder at `state/bad_luck_state.json` (nothing is written while it's off).

### Does this replace GPU, LedX, or barter loot?
Mixed valuable world spawns (Giving Tree, Marked Rooms) keep 100% of their non-key share. In containers, `Casual` and `Maniac` add extra item rolls to stay additive (`Maniac` keeps 90% to 101% of vanilla non-key loot across Jackets, Duffle Bags, and 5x5 Dead Scavs while leaving Drawers ~94.5% non-key and Safes ~97.3% valuables); `Hardcore` and `Balanced` keep vanilla roll counts, so added keys replace a small fraction of standard draws (mostly in non-Customs Jackets).

### What if I make a typo in `config.jsonc` or `config.user.jsonc`?
Your files stay untouched on disk. If `config.jsonc` can't be parsed, the server logs a startup warning and falls back to `Balanced` defaults; if `config.user.jsonc` has an error, it falls back to `config.jsonc`.

### How do I inspect raid loot or report a bug?
Set `"debugLogs": true` for a compact server log summary per raid, or use the [Bug Report Form](https://github.com/TerribleTurtle/KeysInLoot/issues/new?template=bug_report.yml).

## How this is built

AI writes the code; I handle the design, testing, and maintenance.

## Credits, license, and deeper docs

Big thanks to [MusicManiac](https://github.com/MusicManiac/KeysInLoot) for creating the original [*Keys In Loot (KIL)*](https://sp-mod.com/mod/1248/keys-in-loot-kil) mod and showing how much better SPT feels when keys turn up naturally in raid, and to Solethia for the SPT 3.11 per-location and rarity-tier work that preceded the SPT 4.1 and 5.0 releases.

Licensed under the [MIT License](LICENSE). This is an unofficial SPT mod and is not affiliated with or endorsed by Battlestate Games.

If you'd like to support ongoing SPT 5.0 updates and maintenance, tips are always optional on [Ko-fi](https://ko-fi.com/terribleturtles).

- [How It Works & Math Reference](docs/how-it-works.md): full preset parameter matrix, calibration formulas, worked world-spawn table, FIKA session rules, `Custom` mode, and debug receipt details.
- [Building, Testing & Releasing](CONTRIBUTING.md): `.NET 10` build/test commands, live `SPT_Data` parity checks, and release automation.
