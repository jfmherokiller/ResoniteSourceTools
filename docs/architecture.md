# Architecture: core + game packs

The tooling is **not INFRA-specific**. INFRA is the first, hardest target because it uses many entity types and is
puzzle-heavy. The goal is a base that can play HL2-style single-player campaigns co-op (HL2, episodes, SDK 2013 mods, custom maps).
Each game or mod adds only an extension for its own entities.

## Layers
| Layer | Project | Depends on | Knows about |
|---|---|---|---|
| Mount + formats | `SourceFs`, `SourceFormats` | nothing Resonite | files, BSP/MDL/VTF/VMT/entity lump |
| Entity model | `SourceEntities` | SourceFormats | entity lump → typed entities, keyvalues, the I/O graph (outputs, delays, `times`, targets, wildcards, `!activator`/`!self`/`!caller`) |
| World conversion | `SourceToResonite` | the above + Resonite | geometry, materials, models, lighting, generic entity → slot |
| **Base pack** | `SourcePack.Base` | SourcePacks (Resonite-free) | engine/SDK 2013 shared entities: `logic_*`, `math_*`, `trigger_*`, `func_*`, `prop_*`, `env_*` (fade/shake/fog/sprite/soundscape), `ambient_generic`, `point_*`, `path_*`, info entities, changelevel/landmark |
| **HL2 / Black Mesa packs** | `SourcePack.HalfLife2` | SourcePacks, Base | characters (`npc_*`, `generic_actor`), `scripted_sequence` and `logic_choreographed_scene` (docs/scenes.md); INFRA's pack builds on it; `bms` adds Black Mesa's own characters |
| **Game packs** | `SourcePack.HL2` (on Base), `SourcePack.Infra` (on HL2), ... | parent pack | only that game's entities and gameplay items |
| Drop handling | `SourceImport` | SourceGltf + the packs (Resonite-free) | dropped file → owning game → cached `.glb`; runs map logic live (`MapLogic`, docs/mod.md) |
| Host | `SourceImporter.Mod` (BepisLoader), `SourceImporter.Cli` | all | drag-and-drop today; loading packs and UI later |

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

## Pack contract (implemented in `src/SourcePacks`, Resonite-free)
- `IGamePack`: `Id`, `DependsOn` (pack ids), `Detection` (`GameDetection`: SteamAppIds, gameinfo `game` names, search-path signatures,
  or `Any` for Base) and `Register(PackRegistrar)`. The registrar takes `Handle(classname, EntityHandler)`, `CommonInputs` (CBaseEntity inputs
  such as `Kill`/`AddOutput`), `PlayerState` (per-player values) and `Prefab` declarations.
- `PackSet.ForGame(packs, gameinfo)` activates the matching packs plus their dependencies and registers them dependencies-first (ties by id),
  so the last registration for a classname wins and keeps the one it replaced in `HandlerRegistration.Overridden`. A handler reaches it with
  `HandlerContext.Base()`; C# subclassing of another pack's handler works too. A missing dependency, a cycle or a throwing `Register` skips the
  pack (rolled back) and adds a diagnostic.
- `EntityHandler`: `Schema`/`Inputs`/`Outputs` (declared I/O for the later ProtoFlux compiler), `Scope` (`World` or `PerPlayer`) and
  `Convert(HandlerContext) → SceneEntity`. The default `Convert` is the generic description, so an empty handler already counts as handled.
- `SceneEntity` is the abstract output that SourceToResonite will consume: origin/angles in Source space, `ModelRef` (brush `*N`, studio,
  sprite), every keyvalue, raw outputs as `IoEdge`s, declared ports, scope, `SceneFeature`s added by handlers, and an optional `OmitReason`.
  The generic fallback (`GenericEntity`) produces the same shape for unhandled classes, so nothing is dropped. A throwing handler falls back to it too.
- `MapConverter.Convert(lump, packs, fgd)` returns the scene plus a `ClassReport`: per class, its entity and map counts, the handling pack, its FGD
  file and layer (the file that first defined it, since portal2.fgd redefines base.fgd's `worldspawn`/`prop_physics`), brush entity count, and inputs
  the map sends to a handled class that its handler doesn't declare. `ClassReport.Merge` sums a scan.
- `PackLoader.LoadFolder(dir)` loads every pack DLL in a folder into one `AssemblyLoadContext` (packs can reference each other) and takes
  the contract assemblies from the host. CLI: `packs <gameinfo> <map>|--scan [--packs dir] [--fgd x.fgd]`; the default folder is `packs/` next
  to the CLI and the default FGDs are the roots in `<game>/bin` (`FgdSchema.FindRoots`).
- `HandlerStubGenerator` (CLI `packgen <gameinfo> <x.fgd> <out.cs> [--namespace ns] [--used] [--redefined]`) writes one partial handler per
  class first defined in `x.fgd` (the same layer the report uses; `--redefined` adds classes it redefines), with its flattened keyvalue/I/O
  `EntitySchema` from the final definition, plus `GeneratedHandlers.Register`. Real logic goes in a second partial
  file so the stubs can be regenerated. `--used` keeps only the classes the game's maps place. In the INFRA chain base.fgd yields 267 stubs, INFRA.fgd 27.
- Tests: `PackTests` (override order, detection, broken packs, undeclared inputs, the `tests/SourcePacks.TestPack` folder load, the INFRA
  acceptance report, and Roslyn-compiled stubs for the whole INFRA chain).

## Base pack (`src/SourcePack.Base`)
- `Generated/BaseFgd.g.cs`: 205 stubs from `base.fgd`, generated with the SDK 2013 SP chain as primary and INFRA's Portal 2-branch chain
  merged in (`packgen ... --merge-fgd`), kept to classes the HL2, ep1, ep2, SDK 2013 SP and INFRA maps use (`--used-in`). Regenerate, don't edit.
- Hand-written partial classes (`LogicHandlers.cs`, `TriggerHandlers.cs`, `MoverHandlers.cs`, `PropAndEnvHandlers.cs`) add, per class:
  - **I/O semantics**: `Inputs`/`Outputs` with a `Description` (what an input does, when an output fires and with which activator) and,
    on inputs, `Fires` (the outputs it can fire directly). Port types follow the server datadesc where the FGD differs. `PortDocs.Describe`
    merges these docs onto the FGD ports;
  - **runtime logic** (`CreateLogic` → `EntityLogic`) written from the hl2sdk sdk2013 server code, run by `SourcePacks.Logic.LogicWorld`
    (event queue + thinks + touch/use/signal stimuli + a trace). It is the executable reference the ProtoFlux compiler must match, and tests
    use it on real maps;
  - **scene features** (`HandlerContext.WithFeature`): normalised keyvalues (FGD defaults filled in) for SourceToResonite.
- `MiscHandlers.cs`: instance I/O proxies, globals, remap/colorblend, entity maker, breakables, teleport, screen text, particles.
- `EngineHandlers.cs`: `env_global` (halflife2.fgd, but shared engine code) and classes no FGD lists (`func_train`, `multisource`, `info_ladder`, `info_lighting_relative`, `info_overlay_accessor`).
- `BasePack.CommonInputs`: CBaseEntity inputs (Kill, AddOutput, FireUser1-4, Use, parenting, render) plus Portal 2-branch VScript/transform inputs.
- The CLI build copies the pack to `packs/` next to the CLI, so `packs` loads it by default. Other classes in base.fgd that maps use are
  stubs: handled (described generically, FGD I/O declared) but without logic; the trace marks inputs they receive as unhandled.

## Portal 2 pack (`src/SourcePack.Portal2`)
- Doors, floor buttons and pedestal buttons, plus `Portal2Pack.DefaultModel`: maps give these classes and cubes no `model`, so the drop importer passes it to the exporter and adds the key to
  the saved logic data. All of those models exist in the owner's Portal 2 (`InstalledPortal2HasTheModelsItsCodePicks`). INFRA's pack (`src/SourcePack.Infra`) holds `infra_button`.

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
  design is the biggest blocker. Track it and recheck each Resonite update. Meanwhile the mod runs its own BepuPhysics world for loose props (docs/mod.md "Physics").
- **Co-op campaign flow:** changelevel moves the whole session together, respawn on death, late-join spawn at the last checkpoint.
