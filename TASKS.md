# Tasks

Phases in rough order. Each task should land with installed-game tests (they skip when the game isn't installed).
`[x]` = done in the scaffold.

## Start here (2026-12-30)

**Goal (owner):** a full add-on that lets users drag and drop Source maps or models into Resonite. The mod is written and builds: docs/mod.md.

It runs in Resonite (docs/mod.md "Status"): two HL2 maps imported. Walkable collision is confirmed in-client (owner, 2026-12-30).

Next, in order:
1. Light, prop light, placement and transparency are confirmed on HL2 (2026-12-30). **Check INFRA's office map in Resonite** (docs/mod.md "Checklist for the next run") and fix what that shows.
   The same run should check the 2026-12-30 additions that were only tested outside Resonite (checklist item 6).
2. **Check logic in Resonite** (docs/mod.md "Logic", checklist items 7 and 8: prop animations play; idle animated props, riding the HL2 intro train and being moved by INFRA's elevator are confirmed by the owner, 2026-12-30; sounds play on Black Mesa's `bm_c0a0a`; so do its tram riding and voice lines), then runtime `Color` (103 uses in INFRA's office, car paint) and `Skin`,
   and INFRA's elevators once the owner has played the original (parked 2026-12-30).
   (`.phy` hulls done and checked on installed HL2 and Portal 2 models.)
   Resonite's importer sometimes hangs on a material (docs/mod.md "When Resonite's importer hangs"): the mod now sets that material up itself. Look for "couldn't set up material" in the next report, then report the bug to Resonite.
3. Physics props: done outside Resonite (docs/mod.md "Physics"), waiting for the owner's look.
4. Respawn inside the map (`CommonSpawnArea` or moving the world's spawn), then upload the Thunderstore package (`scripts/package-mod.sh`).
5. `anim --scan` on L4D2/Portal 2/P2CE/SFM and refresh the census in docs/animation.md. Frame-major decoding is confirmed on the first 300 animations of L4D2 and SFM;
   Portal 2 has NaN positions in a debris animation, now held at the previous pose (needs one more run there).
6. Logic that survives without the importer: entity logic → ProtoFlux (the INFRA section below), with `MapLogic` as the reference.

## Missing features (2026-12-30)

What the owner's maps and files showed; counts are from `d1_canals_01`, `bm_c0a0a`, `bm_c0a0b` and `infra_c1_m1_office` together unless noted. `coverage.md` in the owner's report (docs/mod.md
"Coverage list") has the current numbers, including materials, which can't be counted without the games. In the order proposed to the owner:

**The owner's report of 2026-12-30** (commit `cb427bd`; `sp_a1_intro1`, `d1_trainstation_01`, `infra_c1_m1_office`; imports of the next maps too):
- Runs well: 111-165 updates/s with slowest frames of 15-78 ms, logic 0.1-0.35 ms per step. INFRA moves 390-610 parts/s (clocks, lights, cars): a guest's network would feel that.
- Loading is slow, mostly Resonite's own import: Portal 2 23 s + 118 s, HL2 15 + 75, INFRA 53 + 235. Fewer and smaller textures and meshes would help; not looked into.
- [x] `d1_trainstation_01` ended at Barney (template names), "Walk Close_Distance_Once", voices with `$gender`, false CHECKs for things in the 3D sky.
- [ ] **Thunderstore lists the package as rejected** (`review_status` of `NoahsMods-ResoniteSourceImporter`, seen 2026-12-31): uploads succeed but the page is a 404. The reason isn't in the API; the owner has to ask. Link it in README.md once it is approved.
- [ ] `aiscripted_schedule` (49 calls), `npc_maker`/`npc_template_maker` (48), INFRA's 19 `infra_person`; `func_monitor` + `point_camera` (Breen's screens, 26); `script_intro` and its cameras (HL2's opening);
      `prop_dynamic` `Color` (45); `func_train`; `env_physimpact`; `logic_coop_manager`; sprites (815, switched 100,000 times in INFRA's server room: switch them on this side, not one message each).

**Look**
- [x] Light sprites and spotlight beams (docs/mod.md "Glows"), waiting for the owner's look.
- [ ] Black Mesa's light shafts (`models/effects/volumetric_light_*`, 13 in `bm_c0a0b`): what their material needs isn't known; ask for a sample if they look wrong.
- [ ] More glows: `env_lightglow` (402, INFRA; seen only within 200-250 units and from the front, so it needs a fade by distance), `env_lensflare` (20, Black Mesa), `env_sun`, `renderfx`, `renderfx`.
- [x] Particle files (`info_particle_system`, effects and sounds that animations start), 2026-12-31, waiting for the owner's look: the microwave and `am_airlock_steam` in `bm_c1a0a`, `inbound_rotorwash` in `bm_c0a0b`.
      Left out so far, and listed in `coverage.md` as "particle part": `render_rope`, forces (pull, twist, random), oscillating, flat sprites, moving control points.
- [ ] Body groups and skins that animations switch (`AE_CL_BODYGROUP_SET_VALUE`): in `coverage.md` as "animation event". The microwave's casserole may need them; its model wasn't among the samples.
- [x] `env_beam` (LightningMesh), `env_spark`, `env_steam`, `env_explosion` (recipes in `EngineRecipes.cs`), `Color` and `SetScale` of sprites, 2026-12-31, waiting for the owner's look.
- [ ] More effects the engine draws by itself: `env_smokestack`, `func_dustmotes`, `point_tesla`, `env_laser`, `env_xen_portal`.
- [ ] Still missing in Black Mesa's disaster (`bm_c1a0b`; the logic runs to the end): `env_xen_portal`, `point_tesla`, `env_lensflare`, `point_viewcontrol` (the camera), `info_projecteddecal`, `Break` on ropes,
      `BecomeRagdoll`, monitors, `newLight_*` (the walls' light is baked), `Skin` of props (console, lamps along the rails).
- [ ] Heads turn to what they look at, eyes too (3,337 `lookat` events in Black Mesa's scenes); then faces and lips (5,313 `expression`, 2,458 `flexanimation`, `speak`): flexes on skinned characters,
      flex rules, `expressions/*.vfe`, phonemes in the `.wav`.
- [ ] Blending between animations; several gestures at once, and while walking; animation events (`OnScriptEvent`); weapons in hands; the glint on eyes.
- [ ] Runtime `Color` and `Skin` inputs (INFRA's cars; 640 skin changes).
- [x] `$selfillum` on maps, water colour, `UnlitTwoTexture`, reflective floors (from the samples of 2026-12-31), waiting for the owner's look.
- [ ] `$selfillum` on dropped models (glTF emissive) and characters; `$emissiveblend*`; `Lightmapped_4WayBlend` terrain (one use; textures 3 and 4 need the map's multiblend lump).
- [ ] Materials: `$envmap` reflections, `$detail`, animated textures and other proxies, `$ssbump`, water with `$flowmap`, `eyes` glint, Black Mesa's own shaders.
- [x] Baked light of static props with 12- and 16-byte vertices (Black Mesa, 2,397 props in three maps).
- [ ] Fog (`env_fog_controller`), `color_correction`, exposure and bloom (`env_tonemap_controller`), `env_projectedtexture` (28, INFRA), `env_sun`, Black Mesa's `newlight_*`, `env_cascade_light` and `newxog_settings`.
- [ ] Screens: `func_monitor` + `point_camera`, `vgui_screen`; `func_reflective_glass`.
- [ ] `env_fade`, `env_shake`, `env_message`, `game_text`, `env_credits`, `env_introcredits`, `env_hudhint`.

**People**
- [ ] From the owner's run of 2026-12-31 (`bm_c1a0a`, `bm_c1a0b`): `StartScripting`, `GagEnable`/`GagDisable`, `EnableSpeakWhileScripting` on Black Mesa's people; `info_node_hint.EnableHint`; `npc_alien_slave_dummy`, `env_xen_portal`.
      For `bm_c1a1a`: `env_shooter`, `func_breakable_surf`, `info_projecteddecal`, `point_tesla`.
- [x] `env_fire` (`Fires.cs`), 2026-12-31: size, fuel, inputs and spreading as in the game, waiting for the owner's look. It stands at full size at once instead of growing, and hurts nobody.
- [x] Kleiner is `models/humans/scientist_kliener.mdl` (misspelt in the game); zombie and item models from the samples of 2026-12-31. Still unknown: the model of `item_ammo_glock`.
- The `uc.ele.*` and `bang_on_window.hit1/hit2` sounds that `coverage.md` lists for `bm_c1a1a` weren't in the game's sound scripts we have either: its own leftovers, as far as we can tell.
- [x] `npc_template_maker` and people who walk over into the next map (2026-12-31), one at a time per template (a second body needs copying slots).
- [ ] Spawned people: `npc_maker` (needs a body in the `.glb`), then `aiscripted_schedule` (27), `infra_person` (19), `infra_boss`, `infra_crow`: INFRA's office has nobody without them.
- [ ] Act busy: sounds, `BA_INT_PLAYER`, `ForceThisNPCToLeave`, `EnableHint` (docs/mod.md "Busy people"). Several copies of one template at a time (needs copying slots; also for `npc_maker`).
- [ ] `assault_*`, `ai_goal_assault`, `ai_script_conditions`, `ai_relationship`; `npc_crow`'s `FlyAway`; `path_corner` walks. No combat AI.
- [ ] Characters and carried props take the light of where they are now, not where the map put them (owner's screenshot 2026-12-30: a citizen stands black in a lit hall). Characters block the way (no collision now).
- [ ] Scenes: `interrupt` (117 in Black Mesa), `subscene`, `generic` (`AI_DISABLEAI`...), subtitles.

**World**
- [x] Physics props and the turnstile: rigid bodies, pushing, grabbing, hinges, ball joints (docs/mod.md "Physics"), waiting for the owner's look.
- [ ] The cop at the bin (`d1_trainstation_02`): `ai_goal_police`/`SetPoliceGoal` (he should stand in the way and push the player back). The can itself is done.
- [ ] Sounds in animations (events 1004 and 1008, "animation event" in the coverage list): the baton on the can, footsteps in scripts.
- [ ] After each Resonite update: is there a rigid body component? The owner prefers the built-in physics (docs/mod.md "Physics").
- [ ] More physics: breaking (`Break`, health, gibs), impact sounds, `phys_spring` and other constraints, `item_item_crate`; `trigger_push`, `trigger_hurt`.
- [ ] Ladders are written, waiting for the owner's test (docs/mod.md "Ladders"). Missing: climbing for guests on a desktop (idea: a steep invisible ramp with `ConstantCharacterControllerModifier` on `MaximumTractionSlope`, stock and for everyone), step sounds, people on ladders.
- [ ] Swimming; respawning inside the map.
- [ ] Items and chargers: Half-Life 2's are shown (2026-12-31) but do nothing. Black Mesa's models for `item_healthcharger` (6), `item_suitcharger` (5), `item_suit`, `item_battery`: names come with the next
      report ("model not known" in `coverage.md`). `weapon_*`; Black Mesa's `env_tram_screen`, `trigger_lift`, `music_track`.
- [ ] `point_viewcontrol` cameras, `prop_vehicle_choreo_generic` (INFRA's drive at the start), `point_clientcommand`.
- [ ] Sound: `infra_music`, triggerable soundscapes, `env_speaker`, NPC sentences, footsteps, physics impacts, Portal 2 doors and buttons.
- [ ] VScript: a small Squirrel interpreter (docs/vscript.md, planned from the owner's scripts). Starts `sp_a1_intro1`'s container ride, voices and map order; also for INFRA's 25 scripts.
- [ ] Portal 2: portals, cubes, `point_changelevel`, films on screens.

**Several players, and keeping things**
- [ ] Guests can't be moved on a level change or by teleports; a run with a guest hasn't been reported at all.
- [ ] Carry over between maps: `env_global`, doors, people, held things.
- [ ] Logic that goes on without the importer (ProtoFlux). **Parked by the owner (2026-12-30): only a compatibility idea, for later.** Notes for then:
      convert the simple things (relays, timers, triggers, buttons, sounds, on/off) and doors; keep trains, people and scenes in `LogicWorld`. Gain: saved worlds work and logic outlives the importer; no speed
      gain expected (0.1-0.35 ms now). Watch for: triggers firing once and not per player, cancelling delayed events (a third of all connections have a delay), import time with thousands of nodes.
      Start with a trial: button -> relay -> delay -> door + sound, then save and reload the world without the mod. Untested: creating the nodes from the mod.
- [ ] Share textures between cached maps (section 6). Thunderstore upload: `scripts/release.sh` (owner's call).

**Written, waiting for the owner's test** (TESTING.md "What to test now"): irises, scenes and gestures, level changes, the tram on `bm_c0a0b`'s lift and its last gate, people let off moving vehicles.

The 2026-12-30 work was done in a cloud session without games or Resonite. The owner's second run with games passed 400 of 401 (the Portal 2 case above). The
HL2/episodic/SDK rows of `UnhandledReportShrinksToGameClasses` passed with two different expected counts, so they are skipping: they need Source SDK Base 2013
Multiplayer's `bin/halflife2.fgd`. Their +1 for `env_global` is inferred.

## Queued Kanban work

Create and manage this project’s cards only on board `resonite-source` (Resonite Source Tools); pass the board explicitly. All cards below were created blocked for manual release; no workers start automatically. Commit completed, verified code/tests/docs on `main` with explicit task-owned paths and record commit SHAs in card handoffs. Do not push unless separately authorized.

| Card | Scope |
|---|---|
| `t_d35f32dc` | Stabilize stale-companion model regression tests against changing installed assets. |
| `t_39765a5e` | Validate installed SFM mounts, profile detection and per-file format variants (done locally). |
| `t_d5b42091` | Orient Y-up bind-pose models (SFM TF2 players) in glTF export (done locally). |
| `t_5fd49be9` | Investigate brush normal/face-side mismatch and verify GLB winding (done locally: exporter no longer flips by `side`). |
| `t_d298e8b9` | Prototype baked BSP lighting in GLB (done locally: `--lighting vertex` / `atlas`, docs/lighting.md). |
| `t_a0b32ff8` | Decode a bounded MDL skeletal-animation slice and export glTF tracks (done locally; docs/animation.md). |
| `t_7f50187d` | Implement numbered instance I/O proxy relays with runtime tests (done: relays 1-16, `MiscHandlers.cs`). |
| `t_1e99de09` | Resolve mount directories and VPK names case-insensitively on Linux (done locally: `PhysicalPath`). |
| `t_39608f64` | Sample one animation frame for default orientation instead of decoding the whole sequence (done: `ModelAnimations.SampleFrame`). |
| `t_689f63e1` | Decode frame-major animations; follows the shared frame-sampling work (done, incl. L4D2's Quaternion48S flags; re-scan installed games). |
| `t_eadd832b` | Export supported flex vertex deltas as named morph targets; follows lighting to serialize exporter edits (done: `--flexes`, on by default in the mod). |

## 0. Mount system (SourceFs)
- [x] Path normalization, ordered mounts with path IDs, first match wins, `AddFirst` for pakfiles.
- [x] Loose dir + VPK v1/v2 providers (ValvePak).
- [x] gameinfo.txt parsing (SteamAppId, ToolsAppId, SearchPaths with `+` path IDs).
- [x] Sdk2013 expansion: `|gameinfo_path|`, `|all_source_engine_paths|`, `custom/*`, `x.vpk` → `x_dir.vpk`.
- [x] Steam library + appmanifest discovery.
- [x] Explicit per-game dialect/profile (replace the CLI heuristic), with user override. `GameProfiles` (SourceFs) + `EngineProfile.For`; CLI `--profile`/`--dialect`/`profiles`.
- [x] Modern dialect: implicit `pakNN_dir.vpk` (all of them; INFRA maps are in pak02). Duplicate dirs mount once with merged path IDs.
- [x] Modern dialect: implicit `<mod>_dlcN`, `<mod>_<language>`, `update/`, `addons/` (L4D2 addon VPKs) rules. Check that Portal 2's and INFRA's DLC folders load.
  `GameProfile.Implicit`/`ContentName` + `MountOptions` (language, addons); VPKs before loose dirs on the Portal 2 branch; CLI `--language`, `--no-addons`, `ls`, `find --all`.
- [ ] L4D2 addon order: check `show_addon_load_order` in game against the resolver's alphabetical order (needs an installed addon).
- [ ] INFRA `COMPAT:` path ID (`infra/compatibility/<x>/`, `pakxv_*.vpk` in FileSystem_Stdio.dll): find what uses it.
- [x] SteamAppId-based cross-game mounting resolved through `SteamLibrary.FindApp` (`GameMounter.MountApp`; no installed gameinfo uses `|appid_N|`-style tokens).
- [x] User mount config (which games to mount, order, enable flags), a GMod `mount.cfg` equivalent. `MountConfig` (also reads GMod's
  mount.cfg/mountdepots.txt), CLI `--mounts`/`--no-mounts`/`--steam-root`; docs/mount-config.md.
- [x] BSP pakfile provider (zip lump 40) pushed with `AddFirst` while a map is loaded (`BspPakfileProvider.MountMap`, dispose to unmount).
- [x] Case-insensitive lookup for Linux installs (`LooseDirectoryProvider` per-directory index, `Refresh()` to rebuild).
- [x] Case-insensitive resolution of gameinfo search-path dirs and VPK names in `SearchPathResolver` (`t_1e99de09`): `PhysicalPath`
  resolves listed dirs, explicit VPKs (`x.vpk` → `x_dir.vpk`), `custom/*` roots, `pakNN_dir.vpk`, `update/`, `<mod>_dlcN[_lang]`,
  `dlc_disabled.txt`, `<dir>_<language>`, `addons/`, `addons/workshop/`, `addonlist.txt` and cross-mount `gameinfo.txt` case-insensitively
  off Windows. Exact names win; case collisions pick the ordinal-first variant and land in `MountedFileSystem.Warnings`.
  `MountOptions.CaseFolding` overrides the OS default. Not covered: numbered VPK archives (`x_000.vpk`) are opened by ValvePak by exact name.
- [x] Install SFM (app 1840): owner installed `SourceFilmmaker`; `game/usermod/gameinfo.txt` confirms AppId 1840.
- [x] Probe installed SFM mounts and formats (`t_39765a5e`): profile `sfm` (AppId 1840 in all five gameinfos, Modern, no implicit mounts),
  `GameMounter.ContentDirs[1840] = "game/usermod"`, `SfmTests`; census of 81 BSP / 8385 MDL / 19,643 VTF with 0 failures in docs/engine-branches.md.
  No VPKs installed and the listed `workshop` dir is absent. DMX sessions/animation sets stay out of scope.
- [x] Orient Y-up bind-pose models in glTF export (`t_d5b42091`, done locally): `ModelOrientation` measures sequence 0 frame 0 per file and the export
  applies it when it tips +Z over 45° (3615 SFM files, mostly TF2; 19 HL2 props); `--bind-pose` opts out. Census in docs/engine-branches.md (MDL).

## 1. Textures and materials
- [x] VTF decode via sourcepp `vtfpp` (7.0-7.6, DXT/BC, mips, cubemaps, HDR). `SourceFormats.Textures.VtfTexture`; native loads on
      linux-x64 and on win-x64 under Wine (real Windows needs the VC++ 2015-2022 redist, unverified). A managed header check stops
      truncated files from aborting the process (vtfpp throws C++ exceptions through its C API). CLI `vtf`.
- [x] VMT parsing: `patch` (`include`, `insert`, `replace`), `$`-params, shader fallbacks (`_DX9`, `_HDR_DX9`), conditional blocks
      (`<dx90`, `GPU>=1`, `hdr`) and `cond?$param`; textures resolved through the mounted VFS (`SourceFormats.Materials`). CLI `material`.
- [x] Managed fallback (`ManagedVtf`: DXT1/3/5, 8-bit formats) when vtfpp's native library doesn't load, so missing textures never stop an import.
- [ ] Real-Windows check of the sourcepp native libs (VC++ redist present in a stock Resonite install?). The mod works either way; the fallback adds one warning.
- [ ] Shader map: LightmappedGeneric/VertexLitGeneric → PBS, UnlitGeneric → Unlit, translucent/alphatest, `$bumpmap`
      (check the green channel), `$envmap`. Portal 2/Strata shader names differ, so map them per name, not per game.
- [ ] Spike: push one texture and one material onto a quad through ResoniteLink.

## 2. BSP geometry
- [x] Header probe: version, lump layout (L4D2 version-first), sprp version.
- [x] Versioned lump readers v19-v25 (find what v22/INFRA changes vs v21): planes, vertices, edges, surfedges, faces, texinfo, texdata, models.
      `BspFile` (lumps with LZMA + lump files, per-lump versions) + `BspGeometry` (also FACES_HDR/original faces, brushes/brush sides, primitives,
      LDR/HDR lighting lumps; `Validate()` cross-checks, `TriangulateFace` uses vbsp's t-junction primitives, spot-check `WriteObj`). CLI `bsp`/`bsp --scan`:
      every installed map of 11 games reads with no problems (docs/engine-branches.md "BSP geometry lumps"). v22 = 16-byte primitives only.
- [ ] Brush faces → per-material submeshes, skip tools/nodraw, brush entities as separate slots.
- [ ] Coordinates/scale (`CoordinateConversion`) and winding flip, checked on `background01`.
- [ ] First map into Resonite through ResoniteLink.

## 3. Lighting (spike, then implement)
- [x] Compare baked albedo×lightmap atlases and lightmap → vertex colour (`t_d298e8b9`, docs/lighting.md): opt-in `export --lighting vertex|atlas`
      (default none, output unchanged). Vertex colours are the supported mode (full albedo detail, mapped by Resonite's importer when "Vertex Colors"
      is on); atlases have luxel-accurate light but blurry albedo. Rendered in Blender on HL2 background01 and d2_coast_08; Resonite in-client behaviour
      pending owner review (static decompile notes in the doc).
- [x] Light entities → `KHR_lights_punctual` (`--lights`, `SourceLights`; Resonite's intensity scaling unverified).
- [ ] The `PBS_MultiUV` secondary layer (two-UV lightmap) is still unexplored.
- [ ] Luxel-grid subdivision of lit faces so vertex colours carry shadow detail inside large faces.
- [x] HDR vs LDR lighting lumps, per version. INFRA ships HDR only (LDR lump empty). Measured per game in docs/engine-branches.md
      "BSP geometry lumps" (most Portal 2-branch, Black Mesa and Strata maps are HDR-only too); `BspGeometry.LitFaces` picks the pair a client loads,
      `BspLightmaps` decodes RGBExp32 per face with style selection (initial/static/all) and bounds checks.

## 4. Displacements
- [x] DISPINFO/DISP_VERTS/DISP_TRIS reader and tessellation (`SourceFormats.BspDisplacements`: dispinfo v0 176 / Strata v1 232 bytes,
      `Tessellate` → `DisplacementSurface` with flat + displaced positions, 0-1 blend alpha, clockwise indices, tri tags; `Validate()`; disps in
      `WriteObj`). CLI `bsp`/`bsp --scan` report powers, vertex/triangle totals, winding and seams: every installed displacement (11 games) reads with
      no problems (docs/engine-branches.md "Displacements").
- [ ] Blend alpha → `PBS_ColorSplat`/vertex colour for WorldVertexTransition materials; per-vertex normals across sewn neighbours.
- [ ] Lump 63 multiblend (INFRA 7 maps, Revolution 1): 4-layer `Lightmapped_4WayBlend` weights per disp vertex.

## 5. Models (SourceFormats)
- [x] MDL v44-49 + VVD v4 + VTX v7 reader (`SourceFormats.Models`: `StudioModel`, `VvdFile`, `VtxFile`, `SourceModel`): bones, bodygroups, skins,
      cdmaterials, LODs, flexes (vertex deltas), attachments, pose parameters, include models, sequence/animdesc headers; triangle lists per mesh;
      spot-check OBJ (`SourceModel.WriteObj`). CLI `mdl` (summary, OBJ) and `mdl --scan` (decode every model; ~47k across 11 installs).
- [x] Deterministic stale/unreadable-companion fallback tests (in-memory checksum-flipped HL2 bytes) instead of pinning Black Mesa's shipped
      stale `.dx90.vtx`, which a later Black Mesa update fixed (asset drift, not a loader change; docs/engine-branches.md).
- [x] MDL animation data (`t_a0b32ff8`): RLE/raw per-bone tracks, sections, external `.ani` blocks, sequence → animdesc range checks and
      `$includemodel` resolution by name (`StudioAnimationDecoder`, `ModelAnimations`; CLI `anim`, `anim --scan`; docs/animation.md).
- [x] `STUDIO_FRAMEANIM` (frame-major) animations (decoder done, not yet run on installed games): 76% of L4D2's, 14% of Portal 2's, 24% of SFM's animations (docs/animation.md census).
- [x] Static prop game lump reader v4-13 (`GameLumps`, `StaticPropLump`, `DetailPropLump` dprp v4): model dictionary, leaf list, props with
      per-version layouts (4, 5, 6, 8, 9, 11, 13 seen locally; 7/10 from gamebspfile.h), stride check, `Validate`. CLI `props` and `props --scan`.
- [x] Static props → merged per grid cell, big ones as instances (`MergeTriangles`).
- [ ] Skinned: bones, ≤3 weights/vertex, bodygroups, skin families, flexes → blendshapes.
- [ ] PHY → convex colliders.

## 6. Entities and world
- [x] 2D skybox, 3D skybox (sky_camera ×16), player start, lights (`--lights`); confirmed in-client 2026-12-30 (`--lights` not tried).
- [ ] env_cubemap → reflection probes.
- [ ] Level changes load the next map in place (docs/mod.md "From map to map"; owner's idea, 2026-12-30): written, not seen in Resonite yet. Then: moving guests, `env_global` states,
      Portal 2's `point_changelevel`.
- [ ] Cache: sounds are stored once for all maps (2026-12-30). Textures still sit inside each `.glb`, so maps that use the same ones each have a copy. Sharing them needs `.gltf` with outside
      images; check first that Resonite's importer reads those.
- [ ] Characters, next steps: idle poses, skinning and `scripted_sequence` are confirmed (owner, 2026-12-30). `logic_choreographed_scene` is written, not seen in Resonite yet
      (docs/scenes.md). Then `npc_maker`, `npc_template_maker`, `ai_goal_actbusy` and `aiscripted_schedule` for INFRA's walkers; blending; heads that look; faces. No AI.
- [ ] Black Mesa pack: characters are in. The owner's bms.fgd (2026-12-30: 196 classes) also has `music_track`, `env_tram_screen`, `trigger_lift`, chargers look useful).
- [x] Sounds/soundscapes (docs/mod.md "Sounds"; heard on `bm_c0a0a`). Left: `infra_music`, triggerable soundscapes, Portal 2 doors and buttons, speech.
- [x] Brush collision → MeshCollider (`BspCollision`, `GltfExporter.AddCollision`, `SourceDrop.SetupCollision`); confirmed in-client 2026-12-30.

## 7. Tooling and UX
- [ ] CLI `import <map|model>` into a live ResoniteLink session, batched binary payloads.
- [x] Converted-asset cache keyed by content hash, game, mounts and settings (`DropImporter`, least recently used files pruned).
- [ ] Content browser over the mounted VFS (external UI or in-world).

## Core entity system and packs (see docs/architecture.md)
- [x] `SourceEntities`: entity lump parser + typed I/O graph (outputs, delay, times, targets, wildcards, `!activator`/`!self`/`!caller`).
      `EntityLump` (loose/VPK BSPs, both `lump_t` layouts, LZMA, lump files), `EntityConnection`, `IoGraph`; CLI `entities <gameinfo> <map>`/`--scan`.
- [ ] Optional FGD check for output keys: connections are detected by value shape + key name, so a stray keyvalue shaped like a
      connection (Black Mesa's single `wd`) counts as an output. Validate keys against the class's FGD outputs when a schema is loaded.
- [x] FGD reader (C#; sourcepp's C# bindings lack `toolpp`) with `@include` resolution, base() flattening and a classname coverage report
      (`SourceFormats.Fgd.FgdSchema`).
- [x] Generate handler stubs, keyvalue schemas and I/O declarations per pack from the FGD chain. `SourcePacks.HandlerStubGenerator`
      (classes first defined in one FGD, flattened `EntitySchema`), CLI `packgen <gameinfo> <x.fgd> <out.cs> [--used] [--redefined]`.
- [x] Pack contract: handler registry by classname with override order, game detection (gameinfo `game`/SteamAppId/search paths), per-player state,
      gameplay prefabs. Generic fallback for unknown classes plus an unhandled-class report per map. `src/SourcePacks` (`IGamePack`, `PackSet`,
      `EntityHandler` → abstract `SceneEntity`, `MapConverter` + `ClassReport`, `PackLoader`); CLI `packs <gameinfo> <map>|--scan [--packs dir]`.
      Baseline counts in docs/engine-branches.md "Pack coverage baseline". Prefabs/player state are declarations only until SourceToResonite consumes them.
- [x] `SourcePack.Base`: the shared engine entities (logic, math, triggers, func_*, props, env_*, ambient, path, changelevel).
      205 base.fgd stubs (SDK 2013 + Portal 2-branch union) + 5 engine classes; I/O docs and runtime logic for the logic/trigger/door/mover/
      prop/env set; `SourcePacks.Logic.LogicWorld` simulates map I/O (INFRA alarm and helicopter chains in `BasePackTests`). With Base loaded the
      unhandled report of INFRA/HL2/ep2/SDK 2013 maps holds only halflife2/portal2/INFRA classes and HL2 item boxes (docs/engine-branches.md).
- [x] Base pack logic: info_particle_system, env_global, env_entity_maker, math_remap/colorblend, func_breakable, point_teleport, game_text.
- [ ] Base pack logic for the remaining stubs that maps drive by I/O: point_viewcontrol, logic_measure_movement, phys_* (motion), env_message.
- [ ] `SourcePack.HL2`: HL2 items/pickups first. Weapons, NPC AI and physics come later (see the architecture doc's HL2 baseline section).
- [ ] Pack loading in the BepisLoader host (one plugin per pack, hard dependency on core). In the CLI, load packs from a folder
      (CLI part done: `PackLoader.LoadFolder`, `--packs <dir>`, default `packs/` next to the CLI).
- [ ] Validate the generality: one SDK 2013 SP mod map plus one HL2 map convert with only Base + HL2.
- [x] Coverage pass of the whole Resonite-free pipeline (mount → geometry → displacements → props → models → materials/VTF decode → entities →
      packs → logic) over every map of HL2/ep1/ep2/Lost Coast, SDK 2013 SP and INFRA: `SourcePacks.Coverage.MapPipeline`, CLI `coverage`,
      `scripts/coverage.sh`; report in docs/coverage.md (218 maps, 0 crashes; failures are the 0-byte `d2_coast_02` and the corrupt `ep1_citadel_00_demo`).
- [x] Base (numbering confirmed in hl2sdk portal2 `func_instance_io_proxy.cpp`: 1-16, activator = the proxy): `func_instance_io_proxy` must accept the numbered `OnProxyRelay1`..`N` **inputs** compiled maps send (vbsp instance collapsing; INFRA
      sends at least 52) and fire the matching numbered output. The FGD only lists `ProxyRelay`/`OnProxyRelay`; confirm the numbering against a Portal 2-branch server.
- [x] INFRA's pack builds on the HL2 pack (2026-12-30) for the halflife2.fgd classes it shares: `logic_choreographed_scene`, `scripted_sequence`, characters. Still missing there: `func_monitor`,
      `logic_achievement`, `point_camera`, ...
- [ ] Re-run `scripts/coverage.sh` after reader or pack changes and refresh docs/coverage.md; extend it to Portal, Portal 2, L4D2, BMS, P2CE, Revolution.

## INFRA pack (`SourcePack.Infra`; see docs/infra-port.md)
- [ ] M1: `infra_c1_m1_office` explorable (geometry, materials, props, HDR lighting, sound, sky).
- [x] Entity lump parser (C#) + I/O connection model (outputs, delays, `times`, `!activator`, wildcards). All 49 maps: 76,512 entities,
      161 classes, 39,618 connections (all ESC), 612 unresolved targets (`EntityTests.ParsesEveryInfraMap`).
- [ ] Spike: generate ProtoFlux + Dynamic Impulses over ResoniteLink for a relay → door chain.
- [ ] Entity prefab library: logic_*, math_counter, triggers, func_door/movelinear/tracktrain, buttons, prop_door_rotating, ambient_generic.
- [ ] INFRA gameplay: camera + camera targets, flashlight + batteries, documents, use highlights, stats vs mapdata.txt, geocaches, music.
- [ ] Map-to-map travel (changelevel/landmark) with persisted stats; autosave respawn.
- [x] Physics substitute for prop_physics puzzles: our own BepuPhysics world (docs/mod.md "Physics").
- [x] MDL sequence → `AnimX` → `Animator` for animated props on maps, rigid per bone (docs/mod.md "Logic"); not yet seen in Resonite. NPCs need skinned playback.
- [ ] Hand-port the 25 VScript scripts, plus the boss, crane and boat set pieces.
- [ ] Tier 3: projected textures, particles (.pcf: format and plan in docs/particles.md), water/flowmaps, color correction/fog.

## glTF export (works today; `export` CLI command)
- [x] Models → .glb with skeleton, skin weights, materials and textures.
- [x] Maps → .glb with world, displacements, brush entities, static props, model entities.
- [x] Basic GLB geometry import into Resonite: owner reports exported GLBs loaded and geometry appeared.
- [x] Brush normals and winding (`t_5fd49be9`): `dface_t.planenum` is already the front plane, so the exporter no longer negates it for `side` 1
      (29-40% of HL2 brush triangles had backward normals). `GltfNormalTests`: synthetic quads with side 0/1 (v20, v25), a synthetic displacement,
      and HL2 background01/d1_trainstation_01/d2_coast_08 checked through SharpGLTF against each triangle's counter-clockwise normal
      (docs/engine-branches.md "Winding"). Not re-imported into Resonite after the fix.
- [ ] Verify remaining in-Resonite behavior: import dialog settings, scale, material mapping, skeletons and performance of big maps (INFRA office = 9.4k nodes). Geometry loading alone does not verify these.
- [x] Lighting: lightmap → vertex colours or baked atlases (`--lighting vertex|atlas`, docs/lighting.md; not imported into Resonite yet).
- [x] Light entities as KHR_lights_punctual (`--lights`).
- [x] Animations (MDL sequences) in the .glb: `export --sequence <label>|'*'` [--blend x,y], sampled per source frame, loop/fps in extras;
      checked with SharpGLTF and Blender frame renders, not yet imported into Resonite. Delta, blend sweeps, root motion and IK are gaps (docs/animation.md).
- [x] Flexes (morph targets) in the .glb (`--flexes`): left/right pairs split, odd ramps named `name [t0 t1 t2 t3]`. Flex rules/controllers aren't exported.
- [x] WorldVertexTransition blend (second texture by displacement alpha), overlays/decals, ropes (2026-12-30, `GltfDecals`).
- [x] Split the world mesh on a grid so Resonite can cull it (`SplitUnits`, `--split`).

## Mod (primary import path; see docs/reference-mod-notes.md)
- [x] `src/SourceImporter.Mod` builds and stages (docs/mod.md); Thunderstore pack and an in-client run are still open. Original plan: BepisLoader plugin following ResoniteMario64's csproj (modding NuGet feed, publicizer, GameLibs fallback,
      GamePath for `/mnt/steamdrive/...` and `E:\...` Resonite installs, post-build copy, Thunderstore pack). Fatal-load panel.
- [ ] Tag/component vocabulary for converted entities (interactables, triggers, ladders, water) shared by converted maps, dropped models and user-built prefabs.
- [ ] Co-op test: two clients, one without the mod, play a converted map (doors, buttons, a relay chain, per-user pickups).

## Physics (research)
- [x] (Done 2026-12-30, docs/mod.md "Physics"; kept for the reasoning.) Research: emulate Source/Havok rigid bodies with a mod-side physics engine. Resonite **already ships BepuPhysics 2.4** (`BepuPhysics.dll`,
      used for its colliders). BEPU v2 is a full 3D rigid-body engine, so a mod could run its own BEPU simulation for converted props instead of pulling in another engine.
      Box2D is 2D only, so it wouldn't fit. Jolt (via bindings) is the alternative if BEPU falls short. Questions:
      - one authority simulates and writes synced transforms (the ResoniteMario64 model);
      - interaction with Resonite grabbing and colliders;
      - PHY → convex hulls, constraints (`phys_*`);
      - cost with ~1k props;
      - non-modded guests see synced results only.

## Testing on Linux (see docs/testing-linux.md)
- [x] Linux client runs with mods (owner, 2026-12-30).
- [x] Enable BepisLoader on Linux (hookfxr) and load our plugin (`scripts/install-mod.sh`, confirmed 2026-12-30).
- [ ] Decide on headless: install the headless branch to a second dir for co-op tests, or test with the desktop client.

## 8. Later
- [x] **Drag-and-drop import (wanted by the user)**, written but not run in Resonite yet (docs/mod.md). Original plan: a BepisLoader mod so dropping a Source `.bsp` or `.mdl` (or a `.vpk`) into Resonite imports it like any supported file. Hook `UniversalImporter` with a Harmony prefix (same hook as the installed ZipImporter/MTLImporter mods) and reuse SourceFs/SourceFormats/SourceToResonite in-process. Dropped loose files need their game mounted to resolve materials/models: auto-detect the owning game from the path (walk up to `gameinfo.txt`), else fall back to the user mount config.
- [ ] Per-client `source://` mount (each client resolves from its own install; see the research doc's caveats).
- [ ] Animations (MDL sequences → AnimJ/Animator; SFM DMX). This is a stated goal: needed for playable levels and for animated dropped models.
