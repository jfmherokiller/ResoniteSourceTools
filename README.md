# ResoniteSourceTools: Source engine map and model importer for Resonite

A [Resonite](https://resonite.com) mod that lets you **drag and drop Source engine maps (`.bsp`), models (`.mdl`) and addons (`.vpk`)** into your world.
Made for games such as Half-Life 2, Black Mesa, Portal 2 and INFRA, and for Source mods. The game a file belongs to must be installed.

**What you get:** walkable maps with baked lighting, props, skybox and particles; working doors, buttons, lifts, trains and level changes; characters with
animations, voices and scenes; loose props with physics; and models with skeletons and facial blend shapes. It is an **early version**: expect rough edges.
What works and what doesn't is in [packaging/README.md](packaging/README.md), what changed in [packaging/CHANGELOG.md](packaging/CHANGELOG.md).

**Download:** [GitHub releases](https://github.com/jfmherokiller/ResoniteSourceTools/releases) (for BepisLoader). Entries named "Build" are made after every change and are the newest, but less tested. To build it yourself, see below.

It also has a command line tool that converts Source maps and models to glTF (`.glb`) without Resonite, and .NET libraries that read BSP, MDL, VTF, VMT, VPK and FGD files.

How it works: games are mounted like the engine does it (`gameinfo.txt` search paths), files are converted to `.glb`, the mod builds maps from that directly and Resonite's own importer loads models, and the mod
([docs/mod.md](docs/mod.md)) adds what glTF can't hold. Open work is in [TASKS.md](TASKS.md).

## Layout
- `src/SourceFs`: mount system. `GameInfo`, `SearchPathResolver`, `MountedFileSystem`, `VpkProvider` (ValvePak), `SteamLibrary`, `GameMounter` + `MountConfig` (cross-game mounts).
- `src/SourceFormats`: format readers. `BspProbe` (version, lump layout, static prop version), `HeaderProbes` (MDL, VTF), `EngineProfile`,
  `Textures.VtfTexture` (VTF 7.0-7.6 decode via sourcepp vtfpp), `Materials` (VMT patch/fallback expansion, texture resolution), `Models` (MDL v44-49 + VVD + VTX), `Fgd`,
  `BspLumps` (lump bytes with Valve LZMA undone, `maps/<map>_l_N.lmp` lump files), `BspModels` (brush model bounds),
  `BspFile` + `BspGeometry` (planes, vertices, edges, faces + HDR/original faces, texinfo/texdata, brushes, primitives, lighting lumps; v19-25),
  `GameLumps` + `StaticPropLump` (sprp v4-13) + `DetailPropLump` (dprp v4).
- `src/SourceEntities`: entity lump → `Entity` (ordered keyvalues, duplicates kept) + `EntityConnection` outputs (comma and ESC separators),
  and `IoGraph` (targets resolved by name, trailing-`*` wildcard, classname fallback, `!self`; runtime `!activator`/`!caller`/players).
- `src/SourcePacks`: game pack contract (`IGamePack`, handler registry with dependency override order, game detection), the generic
  fallback, `MapConverter` → Resonite-free `SceneEntity`s + an unhandled-class report, `PackLoader` (pack DLLs from a folder), FGD handler stub generator,
  and `Logic.LogicWorld` (headless run of a map's I/O through the handlers' `EntityLogic`).
- `src/SourcePack.Base`: the Base pack (base.fgd + engine classes): I/O semantics, runtime logic and scene features (docs/architecture.md).
- `src/SourceGltf`: `GltfExporter` (models with skeletons; maps with world, displacements, brush entities, static props, model entities) and `GltfMaterials` (VMT → PBR, VTF → JPEG/PNG).
- `src/SourceImport`: what happens to a dropped file: find its game, mount, export, cache. CLI `drop` runs it without Resonite.
- `src/SourceImporter.Mod`: the BepisLoader plugin (.NET 11, built separately; [docs/mod.md](docs/mod.md)). `tests/PluginSmoke` + `scripts/test-plugin.sh` check its package.
- `src/SourceToResonite`: conversion to Resonite over ResoniteLink (`YellowDogMan.ResoniteLink`). Currently only `CoordinateConversion`.
- `src/SourceImporter.Cli`: dev CLI.
- `tests/`: unit tests plus installed-game checks (`SOURCE_GAMES_DIR` overrides `E:\SteamLibrary\steamapps\common`).
- `docs/`: `research.md` (feasibility), `engine-branches.md` (version matrix), `architecture.md` (core + game packs), `infra-port.md` (first pack, INFRA), `mount-config.md` (user mount config), `reference-mod-notes.md` (lessons from ResoniteMario64; mod is the primary import path), `testing-linux.md` (running Resonite on Linux).

## Install the mod (Linux)
```
scripts/install-mod.sh
```
Downloads BepisLoader and its dependencies, fixes the startup files, builds the mod and installs it. Options and details: [docs/mod.md](docs/mod.md).

## Usage
```
dotnet build
dotnet test
dotnet run --project src/SourceImporter.Cli -- probe "<game>/hl2/gameinfo.txt"
dotnet run --project src/SourceImporter.Cli -- find  "<game>/hl2/gameinfo.txt" models/props_c17/oildrum001.mdl
dotnet run --project src/SourceImporter.Cli -- material "<game>/hl2/gameinfo.txt" maps/d1_trainstation_01/brick/brickwall034b_-7104_-1440_736 --map maps/d1_trainstation_01.bsp
dotnet run --project src/SourceImporter.Cli -- vtf "<game>/hl2/gameinfo.txt" materials/tools/toolsnodraw.vtf
dotnet run --project src/SourceImporter.Cli -- mdl "<game>/hl2/gameinfo.txt" models/alyx.mdl /tmp/alyx.obj   # summary + spot-check OBJ (temp only)
dotnet run --project src/SourceImporter.Cli -- entities "<game>/infra/gameinfo.txt" infra_c1_m1_office   # class counts + unresolved I/O targets
dotnet run --project src/SourceImporter.Cli -- entities "<game>/infra/gameinfo.txt" --scan               # parse every map
dotnet run --project src/SourceImporter.Cli -- bsp "<game>/infra/gameinfo.txt" infra_c1_m1_office /tmp/office.obj   # geometry + displacement summary, spot-check OBJ (temp only)
dotnet run --project src/SourceImporter.Cli -- bsp "<game>/infra/gameinfo.txt" --scan                    # read + cross-check every map's geometry
dotnet run --project src/SourceImporter.Cli -- props "<game>/infra/gameinfo.txt" --scan                  # static/detail prop lumps of every map
dotnet run --project src/SourceImporter.Cli -- packs "<game>/infra/gameinfo.txt" infra_c1_m1_office --packs <dir>   # handled/unhandled classes
dotnet run --project src/SourceImporter.Cli -- packgen "<game>/infra/gameinfo.txt" INFRA.fgd /tmp/InfraStubs.cs --used   # handler stubs from the FGD
dotnet run --project src/SourceImporter.Cli -- coverage "<game>/infra/gameinfo.txt" --own --out /tmp/infra.md   # every map through the whole pipeline
dotnet run --project src/SourceImporter.Cli -- drop ~/Downloads/some_map.bsp --default-game 220   # what the mod does with a dropped file
dotnet run --project src/SourceImporter.Cli -- profiles
```
`coverage` runs each map through every reader, the packs and 30 s of map logic, and reports failures vs crashes per stage;
`scripts/coverage.sh <out dir>` regenerates the sections of docs/coverage.md.
The game profile is detected from gameinfo (SteamAppId, then `game` name, then a heuristic). Override it with
`--profile <key>` (see `profiles`) or just the dialect with `--dialect Sdk2013|Modern`.
`--language <name>` mounts that language's dirs (e.g. `infra_german`) and `--no-addons` skips L4D2 addon VPKs.
`--mounts <cfg>` mounts other installed games (by AppId) or folders below the game, GMod `mount.cfg` style
(docs/mount-config.md; the default `~/.config/ResoniteSourceTools/mounts.cfg` loads when present, `--no-mounts` skips it).
`entities` and `bsp` apply lump files like the engine; `--lump-tag s|h` picks L4D2's scavenge/survival ones.
`packs` reads the FGD roots in `<game>/bin` (or `--fgd <path>`) and loads pack DLLs from `--packs <dir>` (default `packs/` next to the CLI,
where the build puts `SourcePack.Base.dll`). `packgen --merge-fgd <root>` unions another branch's FGD chain into the stubs and `--used-in <gameinfo>`
counts other games' maps for `--used` (how `src/SourcePack.Base/Generated` is made; see `BasePack`).
`ls <gameinfo> <dir> [ext]` lists files with the mount serving each, and `find --all` shows every mount holding a file.

## Importing into Resonite
```
dotnet run --project src/SourceImporter.Cli -- export "<game>/hl2/gameinfo.txt" models/alyx.mdl ~/SourceExports/alyx.glb
dotnet run --project src/SourceImporter.Cli -- export "<game>/hl2/gameinfo.txt" d1_trainstation_01 ~/SourceExports/d1_trainstation_01.glb
dotnet run --project src/SourceImporter.Cli -- export "<game>/infra/gameinfo.txt" infra_c1_m1_office ~/SourceExports/office.glb --max-texture 512
```
Then drag the `.glb` into the Resonite window (or open it from Resonite's file browser) and pick "3D model" in the import dialog.
The file is already in meters and Y-up, so keep the importer's scale at 1 (not auto-scale) for maps.
- Models export skinned with their skeleton (`--static` bakes a plain mesh; `--skin <n>`, `--bodygroup <n>` pick variants).
- `--sequence <label>` (repeatable, `'*'` for all) adds MDL sequences as glTF animations sampled per source frame (`--blend x,y` picks a
  blend-grid cell); CLI `anim <gameinfo> <model>` lists the sequences and which export. Checked with SharpGLTF and Blender, not yet inside
  Resonite. Delta gestures aren't exported; see [docs/animation.md](docs/animation.md).
- Maps export world brushes, displacements, brush entities (doors, func_brush...), static props and model entities (prop_dynamic,
  prop_physics, items) as named nodes: `world`, `brush entities`, `model entities`, `static props`. `--no-props` / `--no-entities` trim it.
- Textures use the largest VTF mip within `--max-texture` (default 1024); big maps import faster at 512. `--no-normals` drops normal maps.
- `--lighting vertex` bakes vrad's lightmaps into `COLOR_0` on unlit material variants. In Resonite's import dialog, use the "Vertex Color Model"
  preset (or enable Vertex Colors) and pick the Unlit material (unverified in-client; `--srgb-colors` if it looks too dark). `--lighting atlas` bakes
  albedo × lightmap textures instead: the light is accurate but the albedo blurry. See [docs/lighting.md](docs/lighting.md). The default is off: no baked light, so add a light or use the world's.
- `--flexes` adds a model's flexes as named blend shapes; `--lights` adds a map's light entities.
- Not exported yet: map entity animations, the 2D skybox,
  decals/overlays, ropes, particles, and any map logic.
- Write exports outside the repo. They're game content: keep them out of git and out of public/cloud saves.

## Working on it with Claude Code
`scripts/claude.sh` starts Claude Code with Opus 5.6 and this project's context, alone or from Hermes; `scripts/claude.sh --help` lists the ways. It needs Claude Code 2.1.354 or newer, signed in.
The model itself runs at Anthropic, not on your computer.

## Content
Never commit game content (`.gitignore` blocks the usual extensions). Converted Valve assets belong in live sessions or
local saves, not the Resonite cloud. See docs/research.md.

## Licence

MIT, see [LICENSE](LICENSE). Game content you import with it stays its owners'; the libraries the mod ships are listed in [packaging/THIRD-PARTY-NOTICES.txt](packaging/THIRD-PARTY-NOTICES.txt).
