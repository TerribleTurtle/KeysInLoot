# Changelog

## [2.0.0]

> **SPT `4.1.x` (`.NET 10`) · Server-Only *(FIKA Host Only)* · Mid-Wipe Safe**
> Extract `KeysInLoot-2.0.0.zip` into your SPT root folder (next to `EscapeFromTarkov.exe`, creating `SPT_Runtime/user/mods/KeysInLoot/`).

Complete SPT `4.1.x` release continuing from `v1.7.0`. Makes all 217 tradable keys and keycards findable across all 13 maps (including Labyrinth) while pacing progression naturally across your wipe.

### What's New
- Adaptive container drops: Jackets, Filing Cabinets, Duffle Bags, Safes, and Dead Scavs scale rarity with your PMC level, favor keys for your current map, cut repeats of standard keys you own, and boost unowned active quest keys.
- Lifted loose spawns: Ultra-low static world key spawns (below 0.3%) rise smoothly toward each preset's cap without reducing GPU, LedX, or mixed non-key loot.
- Protected quest & single-copy keys: Vanilla container quest spawns (like Customs Dead Scav's *Unknown key*) stay active while unowned, and single-copy world keys (*Relaxation*, *Skybridge*, *Labs residential*) stay out of containers so their world spawns are never blocked.
- Solo & FIKA co-op: Server-side only. Isolates your profile in solo raids and combines active human squadmates in FIKA co-op (ignoring Headless hosts and carrying across map transits).
- Update-safe & self-found friendly: Supports an optional `config.user.jsonc` override file that survives updates, per-key `excludedKeys` / `keyMultipliers` overrides, optional `banKeysFromFlea` / `banKeysFromFence` toggles, automatic modded key/map discovery, and safe fallback without overwriting config files on typos.

### Presets (`config.jsonc`)

| Preset | Jackets | Drawers / Duffles / Safes / Scavs | Full rare odds by | Owned duplicates |
| :--- | :---: | :---: | :---: | :---: |
| Hardcore | ~1 in 10 | ~1 in 21 / 40 / 40 / 50 | Level 32 | Kept (cash & Cultist Circle) |
| **Balanced** *(Default)* | ~1 in 7 | ~1 in 18 / 29 / 29 / 40 | Level 22 | 35% fewer |
| Casual | ~1 in 4 | ~1 in 11 / 13 / 13 / 17 | Level 16 | 55% fewer |
| Maniac *(v1.7.0 Tribute)* | ~1.2 per Jacket (3x3) | ~1 in 18 / ~2 in 3 / ~1 in 13 / ~1 per Scav | Level 1 | Kept (cash & Cultist Circle) |
| Custom | Custom | Custom | Configurable | Configurable |

See the [README](https://github.com/TerribleTurtle/KeysInLoot#readme) for common settings and compatibility notes, or [How It Works](https://github.com/TerribleTurtle/KeysInLoot/blob/main/docs/how-it-works.md) for the full math and preset reference.
