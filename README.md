# ResoniteSourceTools

Load Source engine (SDK 2013 through the Portal 2 / SFM branch and Strata) maps and models into Resonite,
with a mount system modelled on the engine's `IFileSystem` + `gameinfo.txt` search paths.

Status: scaffold. The mount system (Steam discovery, gameinfo search paths, loose dirs + VPKs) and header probes work
and are tested against locally installed games. There are no geometry/model readers or Resonite import yet; see `TASKS.md`.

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
- `src/SourceToResonite`: conversion to Resonite over ResoniteLink (`YellowDogMan.ResoniteLink`). Currently only `CoordinateConversion`.
- `src/SourceImporter.Cli`: dev CLI.
- `tests/`: unit tests plus installed-game checks (`SOURCE_GAMES_DIR` overrides `E:\SteamLibrary\steamapps\common`).
- `docs/`: `research.md` (feasibility), `engine-branches.md` (version matrix), `architecture.md` (core + game packs), `infra-port.md` (first pack, INFRA), `mount-config.md` (user mount config), `reference-mod-notes.md` (lessons from ResoniteMario64; mod is the primary import path), `testing-linux.md` (running Resonite on Linux).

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

## Content
Never commit game content (`.gitignore` blocks the usual extensions). Converted Valve assets belong in live sessions or
local saves, not the Resonite cloud. See docs/research.md.
