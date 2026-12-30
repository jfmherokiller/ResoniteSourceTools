# The drag-and-drop mod (`src/SourceImporter.Mod`)

Goal: drop a Source `.bsp`, `.mdl` or `.vpk` onto Resonite and get the map or model, with no command line.

**Status (2026-12-30): runs in Resonite.** The owner installed it with `scripts/install-mod.sh` on Linux (Resonite 2026.12.24.1224, BepisLoader 1.8.0) and dropped HL2's
`intro` (68k triangles) and `d1_trainstation_02` (110k): both imported without errors, but could only be explored by flying, because Resonite colliders ignore players
unless `CharacterCollider` is set. The walkable collision, prop light, skies and start placement added after that run are tested outside Resonite only.

## How it works
```
drop → UniversalImporter.Import (Harmony prefix) → DropSniffer: ours? ── no → stock importer, untouched
                                                      │ yes
        background: SourceImport.DropImporter.ConvertJson → find game → mount → GltfExporter → cached .glb
                                                      │
        world thread: ModelImporter.ImportModelAsync(.glb) → slot, colliders, player start, undo point (+ Grabbable for models)
```
- **Patches** (`ImportPatches.cs`): the batch overload `Import(AssetClass, IEnumerable<string>, World, float3, floatQ, bool)` and the single-file overload
  `Import(string, World, float3, floatQ, bool, bool)`. Files that aren't ours pass through, including Quake/GoldSrc `.bsp`/`.mdl` (told apart by header, not extension).
- **Two load contexts** (`Converter.cs`): the plugin DLL only references Resonite and BepInEx. Everything else (`SourceImport` and its packages) sits in `pipeline/` and
  loads in its own `AssemblyLoadContext`, so SharpCompress, ValvePak etc. can't clash with Resonite's or other mods' copies. Only strings and one delegate cross
  over: settings go in as JSON (`DropOptions`), results come back as JSON (`DropResult`).
- **Threading:** the converter runs after `await default(ToBackground)`. Don't `await` other tasks there with `ConfigureAwait(false)`: `ToWorld` needs the engine's
  synchronization context. One conversion runs at a time.
- **SourceImport** (`src/SourceImport`, net10, no Resonite references) does all the deciding, so it's covered by `DropImportTests` and the CLI's `drop` command.

## What a map becomes
- **Collision** (`GltfMapExtras.AddCollision`, `BspCollision`): built from the brushes, not the visible faces. World brushes with MASK_PLAYERSOLID contents (so invisible player
  clips count and water doesn't), minus faces buried in solid; displacements; brush entities that are solid at map start; props that are solid and ship a `.phy` (their render
  mesh is used, the `.phy` hulls aren't read yet). Triggers, illusionary brushes, `func_brush` with Solidity 1 and doors are left out (`Maps.SolidDoors` puts doors back).
  The meshes sit under the node `source collision` in 2048-unit cells. `SourceDrop.SetupCollision` turns each into a Static, dual-sided `MeshCollider` with
  **`CharacterCollider` on** and removes its renderer. If the node is missing, the visible meshes become the colliders and the log says so.
- **Player start**: the empty node `source player start` marks the feet of `info_player_start` (or the multiplayer starts); the mod moves the map so it lands at your feet.
  Maps are level but not turned to the start's yaw. The world's own ground still exists at that height and blocks stairs going down; remove it for a clean map.
- **Prop light** (`BspTree.LightAt`, `PropLight`): each prop gets one light sample like the engine's (leaf ambient cube + world lights with line of sight), shaded per normal
  into `COLOR_0`. Props of one model that look alike share a mesh; after 600k extra triangles new props reuse the closest existing one.
- **Skies**: node `skybox` is an inward box with the six `skybox/<skyname>` textures (at most 1800 m to a side's middle); node `3d skybox` holds the `sky_camera` room at full size.
  Delete either slot if it gets in the way.
- The visible world is split on a 2048-unit grid so Resonite can cull it.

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
| Import.Colliders | true | walkable collision for maps, a mesh collider for models |
| Maps.Lighting | VertexColors | `VertexColors` / `Atlas` / `None` (docs/lighting.md) |
| Maps.RealtimeLights | false | light entities as Resonite lights; use with Lighting = None |
| Maps.StaticProps | true | |
| Maps.SolidDoors | false | closed doors block the way (nothing opens them) |
| Maps.Skybox | true | sky box and full-size 3D sky |
| Maps.PlaceAtSpawn | true | put the player start at your feet; false = map origin at the drop point |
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

Used on the owner's install. Steam updates and file verification restore the stock `LinuxBootstrap.sh`; the mod then silently doesn't load until `--repair`.

## Build by hand (and Windows)
Needs the **.NET 11 SDK**: Resonite 2026.11.30+ runs .NET 11, and the mod isn't in `ResoniteSourceTools.slnx` so the rest still builds with .NET 10.
```sh
dotnet build src/SourceImporter.Mod -c Release                 # → src/SourceImporter.Mod/bin/plugin/ResoniteSourceImporter/
dotnet build src/SourceImporter.Mod -c Release -p:Deploy=true  # also copies it to <Resonite>/BepInEx/plugins (-p:ResonitePath=<dir> if it isn't found)
scripts/test-plugin.sh                                         # builds, then runs the packaged converter outside Resonite
```
Without a Resonite install the build uses the stripped `Resonite.GameLibs` package from nuget.org. Raise its version in the csproj after big updates.

On Windows, install **BepisLoader 1.8.0+** and **BepInExResoniteShim 0.10.0+** (both needed; a mod manager adds the shim by itself), then deploy as above.

## Checklist for the next run
Done in-client: the mod loads, two maps convert and import, no errors. To check:
1. `d1_trainstation_02`: you stand at the start with the **Walk/Run** locomotion, on the floor, and walls stop you. The log has a line `N colliders`.
2. Closed doors can be walked through; railings and clip brushes stop you.
3. Props are shaded like their surroundings, not full-bright.
4. The sky is a box around the map: upright, no mirrored text or broken corners. `d2_coast_08` has a big 3D sky.
5. Colours: if the map looks washed out or too dark, that is the sRGB question in docs/lighting.md (`DropOptions.VertexColorsSrgb`, true in the mod).
6. `hl2/models/props_c17/oildrum001.mdl` at real size and grabbable; `hl2/models/alyx.mdl` with rig and blend shapes.
7. A `.png` and a `.glb` behave as before. A guest without the mod sees everything (stock components only).

Harmless log lines: `FieldDrive ... already linked` from the context menu, yt-dlp errors and `Failed gather` are Resonite's own.

## Known gaps
- Props use one light sample each. vrad's per-vertex prop light (`sp_*.vhv` in the pakfile) isn't read, so big props lack shadow gradients.
- WorldVertexTransition terrain shows its first texture only. No decals, ropes, particles, sounds, water effects, ladders or map logic yet.
- 3D sky geometry the engine hides behind the map can poke into it.
- No Thunderstore package yet (needs an icon and `thunderstore.toml`; dependency `ResoniteModding-BepisLoader` 1.8.0).
