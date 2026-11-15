# Porting INFRA to Resonite

INFRA is the **first game pack and the baseline test**, not the target architecture. Everything generic (I/O compiler, `logic_*`/`func_*`/
`trigger_*`, props, doors, map travel, co-op flow) goes in the core and Base/HL2 packs so HL2 and SDK 2013 mods reuse it. Only `infra_*`
entities, the camera/stats gameplay and INFRA set pieces belong in `SourcePack.Infra`. See docs/architecture.md.

Goal: play through INFRA (Loiste Interactive, 2016, app 251110) in Resonite with as much of the game working as practical.
Inventory below was measured from the local install on 2026-10-12 (entity lumps of all 49 maps in `infra/pak02_dir.vpk`).
Design decisions marked **(decide)** need your call.

## Goals (confirmed by the user, 2026-11-08)
- **Playable levels**, not just explorable: interactables (buttons, doors, pickups, puzzles) and **animations** (props, NPCs, scripted
  sequences) should work eventually.
- **Co-op and solo:** the same converted world plays alone or with others. Guests should not need the mod (see docs/reference-mod-notes.md):
  gameplay is built from stock components and ProtoFlux so Resonite syncs it.
- **Drag-and-drop:** dropping a Source model or map into Resonite imports it, with animations and interactables where the model defines them.

## Ground rules
- **Personal use only.** INFRA is commercial. Converted worlds stay in local saves or private sessions with people who own the game.
  Never publish them or save them to a public cloud location. The tooling repo contains no INFRA content.
- **Game code is closed.** Logic in `server.dll`/`client.dll` (the `infra_*` entities, camera, flashlight, stats) must be re-implemented.
  Use observed behaviour, entity keyvalues/I/O, and RE of `bin/server.dll` where needed, and keep RE findings local.
- **Map logic is data.** Most puzzles are Hammer I/O wiring (~40k output connections) plus 25 VScript (`.nut`) scripts.
  Converting I/O mechanically gets most of the game working without per-puzzle work.

## Content inventory
- 49 maps (BSP v22, one v21), 76.5k entities, 161 classes. Largest: `infra_c1_m1_office` (3.9k entities).
  Geometry (`BspGeometry`, 2026-11-15): 709,205 faces over the 49 maps; v22 differs from Portal 2's v21 only in its 16-byte `dprimitive_t`
  (docs/engine-branches.md "BSP geometry lumps"). `infra_ee_binary` has no lighting at all.
  `SourceEntities` reproduces these (2026-11-14): 76,512 entities, 161 classes, 39,618 output connections, all ESC-separated; 38,708 resolve
  by name, 167 `!self`, 131 at runtime (`!activator`/`!player`), and 612 name no entity in the map (CLI `entities <gameinfo> <map>` lists them).
- Assets in `pak01`: 7.6k VTF, 7.1k VMT, 4.3k MDL (+VVD/VTX, 3.5k PHY), 5.4k WAV, 26 particle files. HDR-only lighting.
- Top classes: env_sprite 12.5k, prop_dynamic 12.2k, light_spot 8.1k (baked), infodecal 6.2k, light 3k, ambient_generic 3k,
  logic_relay 2.7k, rope 2.4k+1k, path_track 2.3k, infra_button 1.7k, info_particle_system 1.4k, env_soundscape 1.4k,
  prop_door_rotating 1.2k, prop_physics 1.2k, infra_camera_target 1.1k.
- Top outputs: OnTrigger 18.6k, OnPressed 5.7k, door OnFullyClosed/Open/Open/Close ~4.3k, OnMapSpawn 1k, OnStartTouch 0.9k, OnTimer 0.9k,
  logic_branch/compare OnTrue/False/AllTrue/... ~2.4k, logic_case OnCaseNN ~1.3k.

INFRA-specific entities (need custom implementations):
| Entity | Count | Role | Key data |
|---|---|---|---|
| infra_camera_target | 1079 | photo objectives (cracks, damage) | `type`, `range`, `IncludedInTotalCount`, OnPictureTaken, OnSpotted |
| infra_button | 1671 | usable button with lock sentences | func_button keys + `locked_sentence`/`unlocked_sentence`, OnPressed |
| infra_document | 199 | readable documents | model/skin, OnUsed, OnRead |
| infra_corruption_target | 197 | evidence of corruption (stat) | `range`, `photographable`, `needsplayernearby`, OnTriggered |
| infra_repair_target | 31 | repairs (stat) | OnTriggered/OnUntriggered |
| infra_mistake_target | 50 | mistakes (stat) | OnTriggered/OnUntriggered |
| infra_geocache | 37 | collectible | OnPickedUp |
| infra_use_highlight_control/hint | 134/101 | outline highlight on usables | `HighlightsEnabled`, `UseEntity` |
| infra_music | 42 | music tracks | `sound`, `loop`, OnFinishedPlaying |
| infra_phone_signal | 40 | phone signal zones | origin only |
| infra_person | 150 | scripted NPCs | model, `customization` |
| infra_crow / walter / boss | 40/2/3 | NPCs | AI sleep/wake keys |
| infra_boat / crane | 1/2 | drivable vehicles | `vehiclescript`, crane move outputs |
| infra_water_flow_meter_target, infra_flowmap_modify | 4/1 | water puzzle, flowmap swap | material/flowmap names |
| item_d_batteries / item_aa_batteries | 152/123 | flashlight and camera batteries | pickups |
`mapdata.txt` holds per-map totals (camera/corruption/repair targets...) for the stats screen.

## Architecture
1. **World conversion** (existing plan): mount → BSP geometry, displacements, materials, static/dynamic props, lighting (HDR only), skybox/3D sky, cubemaps,
   soundscapes, decals/overlays, ropes. One Resonite world per map **(decide: or merge adjacent maps by `trigger_transition`/`info_landmark` pairs)**.
2. **Entity I/O compiler.** Each named entity becomes a slot. Each input becomes a Dynamic Impulse receiver, and each output connection
   becomes a sender with delay, parameter, `!activator`/`!self` targeting and once-only (`times 1`) handling. Generate it via ResoniteLink as
   ProtoFlux, using a small library of hand-built "entity prefab" node groups:
   logic_relay/branch/branch_listener/case/compare/timer/auto, math_counter, trigger_once/multiple/look/hurt/push/teleport,
   func_door/rotating/movelinear/tracktrain+path_track, buttons, prop_door_rotating, ambient_generic, env_fade/shake/global.
   Targetname wildcards (`door*`) and multiple same-named entities must fan out.
   Prototype this before committing to it, since ProtoFlux generation over ResoniteLink is the main unproven piece.
   The Base pack now holds the reference semantics for these prefabs: each handler's documented ports plus an `EntityLogic` that
   `SourcePacks.Logic.LogicWorld` runs on real maps (docs/architecture.md "Base pack"); a generated graph should reproduce its trace.
   Co-op semantics: `!activator` = the user who triggered, so per-user state (stats, carried batteries, the camera item) lives per user.
   World state (doors, relays, counters) is shared. Pick one authority per world (the host) for timers and once-only outputs, so they
   don't fire on every client.
3. **INFRA gameplay layer** (built in Resonite, ProtoFlux + items):
   - Camera item: in-world camera that checks `infra_camera_target`/`infra_corruption_target` in view and range and fires OnPictureTaken. Uses camera batteries.
   - Flashlight item with battery drain and pickups.
   - Document reader UI (OnUsed/OnRead), use-highlight outlines, geocache pickups.
   - Stats tracker (camera/corruption/repair/mistake/geocache counts vs `mapdata.txt` totals) persisted across map worlds.
   - Phone-signal zones, music player.
4. **Co-op specifics:** changelevel needs every player to move to the next map world together (host-driven session world switch),
   or a lobby/hub. Stats are per player. Autosave respawn applies per player.
5. **Player-facing Source mechanics:** Resonite locomotion replaces the player. Ladders, `trigger_playermovement`, crouch-only spaces, and
   fall damage (`trigger_hurt`) need mapping. Deaths respawn at the last autosave point (`trigger_autosave`/`logic_autosave`).
6. **Hand ports:** 25 VScript `.nut` files (ending, elevators, fog, hot-plate puzzle...), plus a few unique set pieces (boss, crane, boat).

## Feature tiers
- **Tier 1, explorable worlds:** geometry, materials, props, lighting, sound, skybox, doors and buttons that move. Uses the existing pipeline.
- **Tier 2, playable puzzles:** I/O compiler, triggers, movers/trains, physics props, camera/flashlight/batteries, documents, stats, map-to-map travel.
- **Tier 3, fidelity:** dynamic lights (273 `env_projectedtexture`), particles (1.4k systems → PhotonDust), water/flowmaps, color correction/tonemap/fog,
  choreographed scenes (355) and NPCs, VScript set pieces, vehicles, ropes with physics.

## Known gaps and risks
- **Animation:** NPCs, scripted sequences, choreography and animated props need skeletal animation. ResoniteLink can't import animations yet.
  Resonite does have an `Animator` component and an `AnimJ` importer (strings in FrooxEngine.dll, build 2026.9.18). Spike: convert MDL sequences to
  AnimJ files and import them. Fallback: glTF through Resonite's importer.
- **Physics:** FrooxEngine.dll (2026.9.18) contains no rigid-body component, only BEPU colliders and character constraints. This matches Resonite having
  no general rigid-body simulation. The 1.2k `prop_physics` become grabbable/static objects, and physics puzzles (weights, stacking, constraints) need a
  scripted substitute or a redesign. Recheck on each Resonite update.
- **Scale/perf:** 12.5k sprites, 8k baked spot lights (drop at runtime), large maps. Resonite has no areaportal/visleaf culling, so plan LODs and
  hide sections by trigger.
- **v22 BSP internals:** the header and the entity lump (plain text, same format as v21) are verified; struct lumps aren't yet.
- **Particles (.pcf), choreography (.vcd in scenes.image), VScript:** each needs its own reader.

## Milestones
1. `infra_c1_m1_office` explorable (Tier 1) in a local world.
2. I/O compiler prototype on that map: doors, buttons, relays, triggers work.
3. Camera, flashlight, batteries, documents, stats on that map. It's playable start to finish.
4. Chapter 1 maps with map-to-map travel and persisted stats.
5. Remaining chapters, then Tier 3 features by impact.
