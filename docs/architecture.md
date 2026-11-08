# Architecture: core + game packs

The tooling is **not INFRA-specific**. INFRA is the first, hardest target because it uses many entity types and is
puzzle-heavy. The goal is a base that can play HL2-style single-player campaigns co-op (HL2, episodes, SDK 2013 mods, custom maps).
Each game or mod adds only an extension for its own entities.

## Layers
| Layer | Project | Depends on | Knows about |
|---|---|---|---|
| Mount + formats | `SourceFs`, `SourceFormats` | nothing Resonite | files, BSP/MDL/VTF/VMT/entity lump |
| Entity model | `SourceEntities` (planned) | SourceFormats | entity lump → typed entities, keyvalues, the I/O graph (outputs, delays, `times`, targets, wildcards, `!activator`/`!self`/`!caller`) |
| World conversion | `SourceToResonite` | the above + Resonite | geometry, materials, models, lighting, generic entity → slot |
| **Base pack** | `SourcePack.Base` (planned) | SourceToResonite | engine/SDK 2013 shared entities: `logic_*`, `math_*`, `trigger_*`, `func_*`, `prop_*`, `env_*` (fade/shake/fog/sprite/soundscape), `ambient_generic`, `point_*`, `path_*`, info entities, changelevel/landmark |
| **Game packs** | `SourcePack.HL2` (on Base), `SourcePack.Infra` (on HL2), ... | parent pack | only that game's entities and gameplay items |
| Host | `SourceImporter.Mod` (BepisLoader), `SourceImporter.Cli` | all | loads packs, drag-and-drop, UI |

## Game packs
- A pack is its own DLL. In-client, it's a separate BepisLoader plugin with a hard dependency on the core plugin (Thunderstore
  dependency too), so users install only the packs they want.
- It registers:
  - **entity handlers** keyed by classname (`infra_camera_target` → handler). A pack may override a base handler (a mod's custom `func_door`);
    the last registered handler wins, ordered by plugin dependency;
  - **I/O inputs/outputs** its entities expose, so the I/O compiler can wire them;
  - **gameplay items/prefabs** (INFRA camera, HL2 HEV/suit, weapons) and per-player state (stats, ammo, batteries);
  - **game detection:** which gameinfo `game`/SteamAppId/search-path signatures it serves (INFRA 251110, HL2 220, ep1 380, ep2 420).
    Mods resolve through their `SteamAppId` base game: an SDK 2013 SP mod on 243730 gets Base + HL2;
  - optional **material/shader overrides** for game-specific shaders.
- Unknown classnames still convert generically (model/brush + keyvalues kept on a slot with their raw I/O). Nothing is silently
  dropped, and a report lists unhandled classes per map, which serves as the to-do list for a pack.
- Handlers emit only stock Resonite components + ProtoFlux, so worlds stay playable for co-op guests without the mod
  (docs/reference-mod-notes.md).

## Sharing rules
- Anything two games would both need goes in Base, not a game pack. Example: `logic_relay` belongs in Base, while `infra_button` subclasses Base's `func_button`
  handler and adds the lock sentences.
- **FGDs define the layering.** Games ship them in `bin/`. Checked locally:
  - `infra/bin/INFRA.fgd` (27 classes, all `infra_*`/`item_*`) does `@include "portal2.fgd"`;
  - `portal2.fgd` builds on `halflife2.fgd`, which builds on `base.fgd`;
  - HL2, SDK 2013 SP and Portal 2 ship `base.fgd` + `halflife2.fgd` (299 + 232 classes in the Portal copies).

  Packs mirror that chain: Base pack ≈ `base.fgd`, HL2 pack ≈ `halflife2.fgd`, INFRA pack ≈ `INFRA.fgd`. The INFRA pack depends on the
  HL2 pack, and a Portal 2 pack could slot between them later.
- Use FGDs to generate handler stubs, keyvalue schemas, defaults and declared inputs/outputs, so packs don't hand-type schemas.
  `SourceFormats.Fgd.FgdSchema` reads the chain (sourcepp's C# bindings lack `toolpp`). A generated stub per class doubles as the coverage list for that pack.

## HL2 co-op baseline: what it needs beyond INFRA
- **Weapons and combat:** player weapons, ammo, damage, health/HEV, item pickups. These are per-player items in the HL2 pack.
- **NPC AI:** combine/zombies/citizens (`npc_*`, `ai_*`, nodes). This is the largest gap. Plan scripted or simplified AI. The navmesh
  comes from `info_node` graphs (AIN files ship next to maps).
- **Physics:** gravity gun, physics puzzles, vehicles. Resonite has no rigid bodies (build 2026.9.18), so HL2's physics-centric
  design is the biggest blocker. Track it and recheck each Resonite update. Until then, physics props stay grabbable or static.
- **Co-op campaign flow:** changelevel moves the whole session together, respawn on death, late-join spawn at the last checkpoint.
