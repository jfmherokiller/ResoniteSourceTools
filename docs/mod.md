# The drag-and-drop mod (`src/SourceImporter.Mod`)

Goal: drop a Source `.bsp`, `.mdl` or `.vpk` onto Resonite and get the map or model, with no command line.

**Status (2026-12-30):** builds against the current Resonite assemblies (`Resonite.GameLibs` 2026.12.24.1224). The packaged converter passes outside
Resonite, in the mod's own loader, on .NET 11 (`scripts/test-plugin.sh`). **It has not been run inside Resonite yet**; see "First run checklist".

## How it works
```
drop → UniversalImporter.Import (Harmony prefix) → DropSniffer: ours? ── no → stock importer, untouched
                                                      │ yes
        background: SourceImport.DropImporter.ConvertJson → find game → mount → GltfExporter → cached .glb
                                                      │
        world thread: ModelImporter.ImportModelAsync(.glb) → slot, colliders, undo point (+ Grabbable for models)
```
- **Patches** (`ImportPatches.cs`): the batch overload `Import(AssetClass, IEnumerable<string>, World, float3, floatQ, bool)` and the single-file overload
  `Import(string, World, float3, floatQ, bool, bool)`. Files that aren't ours pass through, including Quake/GoldSrc `.bsp`/`.mdl` (told apart by header, not extension).
- **Two load contexts** (`Converter.cs`): the plugin DLL only references Resonite and BepInEx. Everything else (`SourceImport` and its packages) sits in `pipeline/` and
  loads in its own `AssemblyLoadContext`, so SharpCompress, ValvePak etc. can't clash with Resonite's or other mods' copies. Only strings and one delegate cross
  over: settings go in as JSON (`DropOptions`), results come back as JSON (`DropResult`).
- **Threading:** the converter runs after `await default(ToBackground)`. Don't `await` other tasks there with `ConfigureAwait(false)`: `ToWorld` needs the engine's
  synchronization context. One conversion runs at a time.
- **SourceImport** (`src/SourceImport`, net10, no Resonite references) does all the deciding, so it's covered by `DropImportTests` and the CLI's `drop` command.

## Which game a file belongs to (`DropContent.Open`)
1. The nearest `gameinfo.txt` in the folders above the file.
2. Else the `DefaultGame` setting (AppId or gameinfo path).
3. Else an installed game of the file's engine branch: maps v21+ and models v49 try Portal 2, L4D2, P2CE, Revolution, INFRA, SFM first; the rest try HL2, GMod, SDK 2013...

The folder holding `models/` or `maps/` mounts **first**, so addons and downloads use their own materials. A bare `Downloads/x.mdl` finds its `.vvd`/`.vtx`/`.ani` next to it.
A VPK imports its only map, else its models (first 8); several maps give an error naming them. `mounts.cfg` applies too (docs/mount-config.md).

## Settings (`BepInEx/config/jfmherokiller.ResoniteSourceImporter.cfg`, created on first start)
| Key | Default | Meaning |
|---|---|---|
| General.Enabled | true | |
| General.UseImportDialog | false | open Resonite's 3D model dialog on the converted file instead (keep scale at 1) |
| General.DefaultGame | empty | game for files outside any game folder |
| Import.MaxTextureSize | 1024 | 256-4096 |
| Import.Colliders | true | mesh colliders |
| Maps.Lighting | VertexColors | `VertexColors` / `Atlas` / `None` (docs/lighting.md) |
| Maps.RealtimeLights | false | light entities as Resonite lights; use with Lighting = None |
| Maps.StaticProps | true | |
| Models.BlendShapes | true | flexes |
| Models.Animations | empty | sequence names, comma-separated, or `*` |
| Cache.LimitMegabytes | 4096 | `%LOCALAPPDATA%/ResoniteSourceTools/cache`, `~/.local/share/ResoniteSourceTools/cache` |

## Install (Linux)
```sh
scripts/install-mod.sh               # finds Resonite in the Steam libraries; --resonite DIR to name it
scripts/install-mod.sh --repair      # after a Resonite update: only the startup files, no build
scripts/install-mod.sh --check       # what's installed, plus mod lines and errors from the last run's log
scripts/install-mod.sh --uninstall   # removes this mod; the loader and other mods stay
```
Run it again after `git pull`. It needs bash, curl and one of unzip/bsdtar/python3, and refuses while Resonite is running. What it does:
1. Downloads the latest **BepisLoader** (BepInEx for Resonite) from Thunderstore and every package its manifest depends on. That includes **BepInExResoniteShim**, which the
   loader zip does not contain and this mod can't load without. `BepInEx/core` is replaced; `BepInEx/config` and other plugins are kept.
2. Replaces `LinuxBootstrap.sh` with the loader's. Resonite's own is kept as `LinuxBootstrap.sh.stock`; Resonite updates can put it back (`--repair`).
3. Sets `enable=true` and `target_assembly=BepisLoader.dll` in `hookfxr.ini` (old one: `hookfxr.ini.bak`). The bootstrap greps the whole file for `enable=false`, so
   comments containing it are changed too.
4. Uses an installed .NET 11 SDK, or puts a private one in `~/.local/share/ResoniteSourceTools/dotnet`.
5. Builds the mod against that Resonite and copies it to `BepInEx/plugins/ResoniteSourceImporter`.

To go back to unmodded Resonite, add `--hookfxr-disable` to the launch options, or set `enable=false`.

Tested on a mock Resonite folder only (install, rerun, stock files put back, repair, running game, uninstall), not on a real install yet.

## Build by hand (and Windows)
Needs the **.NET 11 SDK**: Resonite 2026.11.30+ runs .NET 11, and the mod isn't in `ResoniteSourceTools.slnx` so the rest still builds with .NET 10.
```sh
dotnet build src/SourceImporter.Mod -c Release                 # → src/SourceImporter.Mod/bin/plugin/ResoniteSourceImporter/
dotnet build src/SourceImporter.Mod -c Release -p:Deploy=true  # also copies it to <Resonite>/BepInEx/plugins (-p:ResonitePath=<dir> if it isn't found)
scripts/test-plugin.sh                                         # builds, then runs the packaged converter outside Resonite
```
Without a Resonite install the build uses the stripped `Resonite.GameLibs` package from nuget.org. Raise its version in the csproj after big updates.

On Windows, install **BepisLoader 1.8.0+** and **BepInExResoniteShim 0.10.0+** (both needed; a mod manager adds the shim by itself), then deploy as above.

## First run checklist (nothing below is verified in-client)
1. `BepInEx/LogOutput.log` says `ResoniteSourceImporter 0.1.0 is loaded` (`scripts/install-mod.sh --check` shows it).
2. Drop a small model from a game folder (`hl2/models/props_c17/oildrum001.mdl`): progress bar, then the prop at real oil-drum size, textured, grabbable.
3. Drop `hl2/maps/background01.bsp`: level, walkable, baked light. If colours look washed out or too dark, that is the sRGB question in docs/lighting.md
   (`DropOptions.VertexColorsSrgb`, true in the mod).
4. Drop `hl2/models/alyx.mdl`: rig and blend shapes.
5. Drop a `.png` and a `.glb`: both must behave as before.
6. Try as a guest without the mod in the session: imported slots are stock components, so they should see everything.

If direct import misbehaves, `UseImportDialog` takes the route the owner already confirmed loads (2026-12: exported GLBs through the stock dialog).

## Known gaps
- Static props and prop entities in maps have no baked light. With `VertexColors` they use the same unlit importer settings and look full-bright.
- A map lands with its origin at the drop point, not its player start. No skybox, decals, particles, sounds or map logic yet.
- The whole world is one mesh, so big maps can't be culled well (TASKS.md: split by cluster or grid).
- No Thunderstore package yet (needs an icon and `thunderstore.toml`; dependency `ResoniteModding-BepisLoader` 1.8.0).
