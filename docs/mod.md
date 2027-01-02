# The drag-and-drop mod (`src/SourceImporter.Mod`)

Goal: drop a Source `.bsp`, `.mdl` or `.vpk` onto Resonite and get the map or model, with no command line.

**Status (2026-12-30): runs in Resonite; HL2 maps are walkable and look right, and logic moves things.** The owner saw the trains move in `d1_canals_01` and doors
move in INFRA's office (33 s and 90 s until in the world; no crash). Confirmed by the owner on `d1_canals_01`: walking, player start, sky, baked light at the default
brightness, shaded props, see-through fences. INFRA's `infra_c1_m1_office` (HDR-only, 8,400 static props)
imported very slowly and was seen underground and dark while loading, because placement and light are only finished at the end; props are merged since.

## How it works
```
drop → UniversalImporter.Import (Harmony prefix) → DropSniffer: ours? ── no → stock importer, untouched
                                                      │ yes
        background: SourceImport.DropImporter.ConvertJson → find game → mount → GltfExporter → cached .glb
                                                      │
        world thread: maps FastImport.Import(.glb), models ModelImporter.ImportModelAsync(.glb) → slot, colliders, player start, undo point (+ Grabbable for models)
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
  clips count and water doesn't), minus faces buried in solid; displacements; brush entities that are solid at map start; props that are solid and ship a `.phy` (`PhyFile`: its
  convex pieces, as in the game; the visible mesh when the model is jointed or the file is unreadable or doesn't fit the model; under 16 units they get none). Triggers, illusionary brushes, `func_brush` with Solidity 1 and doors are left out (`Maps.SolidDoors` puts doors back).
  The meshes sit under the node `source collision` in 2048-unit cells. `SourceDrop.SetupCollision` turns each into a Static, dual-sided `MeshCollider` with
  **`CharacterCollider` on** and removes its renderer. If the node is missing, the visible meshes become the colliders and the log says so.
- **Merged props**: only the map's static props (`prop_static`, the `sprp` lump). `prop_physics`, `prop_dynamic`, doors and every other entity must keep their own node and
  collider, because they will move or be simulated later (owner's rule). Static props and their collision are baked into one mesh per 2048-unit cell, cheapest models first up to 1.5M triangles each; the rest stay instances
  (`MergeTriangles`). INFRA's office with stand-in models: 15,757 nodes and 36 s of conversion without, 591 nodes and 2 s with. The log gives seconds until the file is ready and
  until it is in the world.
- **Placement**: empty nodes mark the player start (`source player start`), one meter ahead of it (`source player aim`) and the lowest drawn point (`source map bottom`). The mod
  puts the lowest point 10 cm above the ground you stand on and moves you to the start, facing its way. (`d1_canals_01` reaches 8.2 m below its start.) Respawning still
  goes to the world's own spawn, under the map.
- **Brightness**: the light made for fixed exposure (LDR lumps) is used when a map has it, because Resonite has no auto exposure. Sunlit luxels reach 2-3 while `COLOR_0` stops at 1, so
  the converter divides by `LightHeadroom` (4) and `SourceDrop.SetupMaterials` multiplies the `UnlitMaterial` tints back. A map that is evenly 4x too dark means that step failed (see the log). The renderer gamma-corrects tints,
  so the tint is the sRGB value of 4 (1.82): a linear 4 showed as 21 (owner's screenshots against the map's luxels and reflectivities, 2026-12-30). Vertex colours are read correctly.
- **Transparency**: the importer makes every material opaque. See-through parts sit on child nodes `source cutout`, `source blend` and `source additive`, and the mod sets
  `BlendMode` from those names (`SetBlends`), on maps and dropped models.
- **Decals** (`GltfDecals`): overlays (lump 45) and unnamed `infodecal`s are cut to the faces under them and float 0.25 units above, more per render order. `DecalModulate` textures
  become a darkening/brightening layer. On INFRA's office all 186 overlays read upright and unmirrored, and their 1,349 faces all face the same way.
- **Terrain blends**: the second texture of WorldVertexTransition is a see-through layer over the first, with the blend weight in `COLOR_0`'s alpha.
- **Ropes**: tubes hanging where the game's own rope simulation settles (5 nodes, slack minus 100). They don't sway.
- **Prop colours**: an entity prop's `rendercolor` and a static prop's stored colour are multiplied into `COLOR_0` (INFRA's office: 1,695 of 8,386 static props, plus post-its, pins and two cars). `Color` inputs at runtime aren't done.
- Haze cards (`effects/fog_*`) aren't drawn: without the engine's blending they are solid rectangles.
- **Prop light, baked** (`PropVertexLight`): merged static props use vrad's colour per vertex (`sp_<n>.vhv`, `sp_hdr_<n>.vhv` in the map) when the file fits the installed model, so
  they get shadows and gradients. INFRA's office has 8,386 of these; their average is 0.37 against 0.32 for the estimate below. HL2's 2004 maps have none.
  Black Mesa's have three colours per vertex, which are averaged (docs/engine-branches.md).
- **Material proxies** (`Proxies.cs`, `GltfMotions.cs`, `Motions.cs` in the mod, 2026-12-31): the converter runs a material's `Proxies` block like the engine (60 steps a second, on the material's variables) and records `$basetexturetransform`, `$texture2transform`, `$color`,
  `$color2`, `$alpha`, `$selfillumtint` and `$frame`. A steady drift becomes a `Panner2D`, a changing brightness a 0..1 track on an `Animator` that drives a `ValueGradientDriver` (so `Shades` can still change the tint: always go through `Motions.Tint`), frames a `TimeIntDriver` with an
  `AssetMultiplexer` (at most 64, over 8 of them 512 px). `UnlitTwoTexture` that is additive or see-through gets its moving second texture as `MaskTexture`, which only counts as grey, so its hue goes into the tint; opaque ones keep the product of both, which stands still.
  Copies of a material need `Motions.Copy`. Limits: `PlayerProximity` takes everybody to be 200 units away; sines over 15 a second stay at their middle (no flicker in a headset); no turning textures; nothing moves with the stock importer. Materials are found by slot name under "source assets".
  Not done: `ToggleTexture` and `MaterialModify` (need one material per entity), `Person`, `ModelDetailFx`.
  `UseHighlight` is `GltfHighlights.cs` (which materials, masks) → `MapLogicHighlights.cs` (who is near or looks; buttons to their props) → the mod's `Highlights.cs` (a second renderer that adds the surface's own picture again, only while it shows). Brightness, tint and pulse are the game's; distances are by eye.
- **Glowing parts** (`GltfMaterials.GetGlow`): `$selfillum` surfaces get a second, see-through copy at full brightness whose alpha is the mask (`$selfillummask` or the base alpha), which is the shader's own formula. A mask
  that is full everywhere (screens) makes the whole surface full bright instead. Not for characters, nor for dropped models (they use lit PBS materials); `$emissiveblend*` and flickering `$selfillumtint` aren't done.
- **Surfaces** (owner's list from Black Mesa, 2026-12-31; not seen in Resonite yet):
  - `$detail` and `$ssbump` are worked into the picture (`GltfDetail.cs`, `TextureCombine` of common_ps_fxc.h, modes 0-5 and 7-10), so they cost nothing to draw. The grain repeats a whole number of times (6 for 6.283). Below 0.75 repeats it can't be done and stays in coverage.md.
  - `$envmap` with its masks, `$phong` (exponent, exponent texture, boost, tint, masks) and `$rimlight` become one reflecting layer (`GltfShine.cs`, `Shines.cs` in the mod): a stock `PBS_Specular`, black but for its reflection, on an extra part of the same mesh, so it bends and talks along. Shiny things are therefore drawn twice.
    What it reflects are stock `ReflectionProbe`s (Baked) with the map's own `env_cubemap` pictures (`GltfReflections.cs`), blurred for rough surfaces, HDR where the map's light is. Each reaches as far as the faces vbsp gave it. Maps that only have HDR light (Black Mesa, INFRA) use the HDR pictures. Maps without any, or with only black ones, reflect nothing. `Maps.Reflections` turns it off.
    Different from the engine: a probe counts for a whole mesh, not a face; no bump maps in the reflection; everything mirrors a little more at a flat angle; how strong highlights are is chosen by eye (`LookOf`); dropped single models don't reflect.
  - Eyes: the shade of the lids (`$ambientoccltexture`) is in the picture, and they are wet (a fixed reflection instead of `$corneatexture`).
  - `$emissiveblend*` is an additive layer, "(flow)", with the drift as a moving mask; the texture that bends the drift isn't used. `$selfillumtexture` is a layer of its own unless it's the surface's own picture.
  - Without effect here: `$lightwarptexture` and `$phongwarptexture` bend the light of single lamps, which is baked; `$specmap_texture` is only for Black Mesa's own lights; `$treesway` had strength 0 in all 11 materials.
  - Not done: `Lightmapped_4WayBlend` (`$basetexture3`, `$basetexture4`) shows its first texture. Its weights must be in a lump none of the maps here has.
- **Special surfaces**: water takes its colour from `$fogcolor`, `UnlitTwoTexture` (Black Mesa's light shafts) is the product of both textures without the scrolling, and `LightmappedReflective` floors are a faint sheen when mirrors are off.
- **Items** (`HalfLife2Pack.DefaultModel`): Half-Life 2's medkits, batteries, ammo and chargers show the model from the game's code. They only lie there. Black Mesa's chargers aren't known: "model not known" in the
  coverage list names the files that could be it.
- **Light that follows** (`MapLogicLight.cs`, `MovableLight.cs`, `Shades.cs` in the mod): characters and loose props are multiplied by (light there now) / (light baked in), taken with the same `BspTree.LightOf` as at conversion; the map's light data is saved with its logic (0.6-1.8 MB).
  Looked at again after 12 units, 0.4 ms per step at most, fades over 0.25 s, sent from 6% change on and at most 8 times a second. Whatever changes gets its own copies of its materials then, not before. Limits: one factor per thing, so the bright side turns along with a person; self-lit
  parts dim too; lamps that are switched count while they are on; things on vehicles that aren't loose (the tram itself) keep their light. Checked outside Resonite on seven maps: the saved light is the same as the map's.
- **The sun** (`GltfSun.cs`): `env_sun` as two glows inside the sky box, core and halo, sized like the engine's (`c_sun.cpp`). Buildings cover it by depth. It stays put like the painted sky, so on a big map it shifts a little as you walk; the halo doesn't fade with the view's direction.
- **Prop light, estimated** (`BspTree.LightAt`, `PropLight`), for everything else: each prop gets one light sample like the engine's (leaf ambient cube + world lights with line of sight), shaded per normal
  into `COLOR_0`. Props of one model that look alike share a mesh; after 600k extra triangles new props reuse the closest existing one.
- **Skies**: node `skybox` is an inward box with the six `skybox/<skyname>` textures (at most 1800 m to a side's middle); node `3d skybox` holds the `sky_camera` room at full size.
  Delete either slot if it gets in the way.
- The visible world is split on a 2048-unit grid so Resonite can cull it.

## Logic (`Maps.Logic`)
The map's entity I/O runs live on the importer's machine; Resonite syncs what it does, so guests need no mod.
```
converter: <map>.glb + <map>.glb.logic.json (entities, trigger brushes, packs, clips)   MapLogicData, written by DropImporter
mod, every update: player feet + presses → JSON → SourceImport.MapLogic → LogicWorld (Base + INFRA packs) → JSON: moves, show/hide, animations, sounds, teleports → slots
```
- **Nodes** (`GltfExportOptions.EntityNodes`): each drawn or solid entity is one slot named `<class> <name> #<lump index>` holding its mesh and its collider (`source collider`, or
  `source touch` when players walk through it; blocks that only stop people are `source collider clip`, and `source clip x y` in the world: lasers go through), nested under its `parentname`. A prop that changes its skin has what differs under it once per look, `source skin 2 5` (`GltfSkins.cs`; `Output.Skins` says which one shows). An elevator carries its buttons and doors along. This is also what physics props will need.
  Entities that something is hooked onto later (`SetParent`) get a node even when nothing of them is visible (`GltfExporter.LaterParents`): `bm_c0a0b`'s tram changes to the invisible `train2`
  on the turntable, and stood still there while that had none (owner, 2026-12-30). In tests, give `SlotHost` the indexes the exported file really has.
- **Pose**: entity models are skinned to the first frame of their `DefaultAnim` or sequence 0 (`ModelPose`), as the engine draws them. INFRA's `_anim` doors are stored a quarter turn off,
  so in the first in-client run every closed door looked open.
- **Direct import** (`GlbFile.cs`, `FastImport.cs`, 2026-12-31): Resonite's `ModelImporter` took 39 to 386 s for a map while the mod's own setup took 1 to 2 s (owner's logs), and the time doesn't follow the triangles (1.0 M: 386 s, 2.7 M: 120 s); the slowest has the most
  materials, so it's probably those and their textures. Maps with baked light are built from the .glb instead: `MeshX` and pictures on all processors but two into `LocalDB`, slots and materials 8 ms per update on the world's thread meanwhile. Node names stay, so all later steps work on either.
  Read like the stock importer reads it: tints and `COLOR_0` as sRGB (stored linear), V upside down, Z mirrored and triangles turned. What the interface doesn't tell (which side of a triangle is the front, how bind poses count) `Conventions` asks Resonite with one triangle and one bone, and logs `CHECK` when
  the answer is unexpected. Any exception, or 90 s without progress, logs `CHECK` and falls back to `ModelImporter`. Models, `Lighting = None` and `RealtimeLights` always use `ModelImporter`. The log line "built directly in ..." has the times. Not measured in Resonite yet.
- **Solid first** (`SourceDrop.Solid`, 2026-12-31): colliders need seconds after the map is built. Before anyone is placed, an old map goes away or the logic starts, it polls `Collider._registeredType` (private; `IsBoundingBoxAvailable` if it's gone) of all map colliders and casts a ray at the start. Limits: 5 s without progress with a floor, 20 s without, 120 s in all.
- **Converter speed** (2026-12-31): pictures are encoded on the other processors (`SourceGltf/Pictures.cs`) with an own PNG writer (1024x1024: 88 ms instead of 350 ms, and a third smaller). The log's "conversion:" line says where the rest goes.
- **Axes**: `source axis o/x/y/z` nodes tell the mod where Source's axes went, so nothing assumes how the importer mirrors them.
- **Holding** (`InfraButtonLogic`, `Setup.Holds`, `Input.Pressed`): `infra_button` with flag 16384 runs from `OnPressed` to `OnStopPressing` while somebody keeps `TouchButton.IsPressed` (synced, so guests can too). It is a door by its FGD: `OnOpen`, `OnClose`, `OnFullyOpen`, `OnFullyClosed`,
  flag 32 and 'wait' work, but the brush doesn't move. INFRA's raft (`infra_c2_m1_reserve1`) crosses its 550 units in 18 s of holding and turns round after each letting go, as the map wires it; checked outside Resonite.
- **Ropes on things that move** (`MapLogicView.cs`, `Ropes.cs` in the mod): a stock `SegmentMesh` per piece, straight (no slack). Other ropes are still part of the map's mesh.
- **Exposure** (`MapLogicView.cs`): the picture is shown sqrt(min x max) times as bright as baked, with the limits `env_tonemap_controller` was given, 1 to 4 times; changes fade. Half-Life 2 (0.5-2) stays at 1. The engine measures what each player sees instead. The sky isn't changed.
  In INFRA (light made for auto exposure only) it also goes by the place: where no sky is in view, up to the map's maximum, so that surfaces come out at about 0.6 (`LookRound`: the light at the eyes, 32 rays for the sky). With several people it's the middle of what each would get, because all see the same materials.
- **Lamps that are switched** (`GltfLamps.cs`, `Lamps.cs` in SourcePack.Base, `SwitchLamps` in the mod): vrad keeps the light of named lamps apart (styles from 32). If something in the map switches them, the map is baked without them and what they add is a second, additive copy of the surfaces they reach
  (`source lightstyle <n>`: world, brush entities, static props and those that don't move). The logic says when a style is on (`Output.Lamps`) and the mod shows or hides the slots. Patterns count as on unless all dark; people and loose things near a switched lamp are lit again.
- **Lamps a game adds while it draws** (`GltfOwnLamps.cs`, Black Mesa's `newLight_*`): nothing of them is in the map's light. They become lights of the BSP tree with styles from 1000 on, where props, people and loose things find them, and additive layers on the world
  and its brushes, cut small because the map's own corners are too far apart. Groups that are switched together share a layer and a style (1000 + the number of their first lamp); those nobody switches are always shown.
- **Using things**: doors, buttons and INFRA's `infra_button` get stock `TouchButton` + `ButtonToggle` + a synced bool. The runner watches the bool and takes the nearest player as the user.
- **Items** (`Items.cs` in SourcePack.HalfLife2): `item_suit`, and other items that have an output connected, are taken by walking into them (`OnPlayerTouch`, Black Mesa's `OnPlayerPickup`, `OnCacheInteraction`). Nothing is given: there is no health or ammunition. The suit is reached from 72 units, others from 44.
- **`path_corner`** (same file): people with one as their `target` set out along it when they appear, if they can get there on foot (the engine gives up otherwise; INFRA uses one pattern on three floors), and `aiscripted_schedule` sends them too. A ring goes on for ever.
- **Flying** (`Flying.cs`, after npc_crow.cpp and npc_scanner.cpp): crows, pigeons and seagulls sit until `FlyAway` or until somebody they can see comes within 512 units, then take off along their path, to the nearest hint of type 700, or up and away for good. Scanners are always in the air: they patrol between the map's air nodes, take pictures
  (`InspectTargetPhoto`, and by themselves of citizens and players nearby unless `ShouldInspect` is 0; `OnPhotographPlayer`, `OnPhotographNPC`, a flash from `EngineRecipes`), follow (`SetFollowTarget`) and are sent along paths. They round corners and gain speed at 250 units/s². The strider walks at the height of its path. Not done: the scanner's light, the white screen after a photo, mines, fighting, banking and pitch in turns.
- **Node graph** (`NodeGraph.cs`, `MapGraph.cs`): `maps/graphs/<map>.ain` of the game, if there is one, says which nodes people can walk between (and scanners fly), instead of our guess from the walls. Without a way in it the guess is tried as before. The number of body sizes isn't in the file; it's the one that makes its length come out even (Half-Life 2 has 10, Black Mesa 15; Black Mesa's version 38 also has one more number after the revision). On maps with physics, `Free` in `MapLogicRoutes.cs` also keeps people out of furniture. Made ways (`MapLogicWays.cs`, `MapLogicData.Ways`) come last: points every 32 units on the saved floors, made while converting from the floors, the walls and a person's size (26 wide, 72 high). Maps without nodes keep floors from farther around for it. The conversion line in the log says what was found.
  Only read with made-up files so far. `.nav` files (bots) aren't used, the game's people don't go by them; one that exists is listed in coverage.md.
- **Triggers**: every user's 32x32x72 box against the trigger's brushes, moved along with whatever the trigger is attached to.
- **INFRA** (`SourcePack.Infra`, from INFRA.fgd): `infra_button`; documents (a press is `OnUsed` + `OnRead`, there is no reading view); geocaches and batteries (a press takes them); corruption,
  repair, flow meter and mistake targets. Not done: photo targets (no camera), music, phone, crows, people, crane, boat.
- **Portal 2** (`SourcePack.Portal2`): test chamber doors, floor and pedestal buttons, and the models the game's code picks for them and for cubes. A test chamber door without a usable
  "open" sequence is hidden while open. Floor buttons only notice players.
- **Animated props** (`GltfAnimatedProps`, `MapAnimations`): entities that a `DefaultAnim`, a `SetAnimation`-like output or the game's own code (doors, buttons) can animate are exported as
  one node per bone (`source bone <n>`, at the bone, unrotated), with the visible triangles as collider when solid, so collision moves too. Each triangle follows its strongest bone: right for
  doors, lifts and machines, creased at the joints of soft models. Props whose sequences don't move stay one mesh. The clips are in `logic.json`; the mod saves each as a Resonite `AnimX`
  asset and plays it with a stock `Animator` on the entity's slot. Everyone's machine runs the clip itself, so only starts, pauses and speeds are synced.
  An `Animator` holds its fields at zero until a clip plays: INFRA's lift doors and parked car collapsed onto their origins in the first two in-client runs. So a prop gets its
  `Animator` with its first clip. Clips that don't loop hold their last pose for 10 s and are paused there, because the wiki's notes disagree on what comes after a clip's end.
  The log says for the first ones whether the bones are where they should be; all 11 that played in-client were (2026-12-30).
- **Particles** (`MapParticles.cs`, `ParticleRecipe.cs`, `MapLogicParticles.cs`; `MapParticles.cs` in the mod; not seen in Resonite yet): docs/particles.md. Started by `info_particle_system` and by
  events in the animations of props and people (`AnimationCue.cs`), which also play sounds. The log says once per animation of a prop what it starts by itself.
- **Beams** (`EngineEffects.cs`, `MapLogicBeams.cs`; `Beams.cs` in the mod; not seen in Resonite yet): `env_beam` between two entities, lasting or as strikes. The logic reports the ends when they move, at most 10
  times a second; the mod draws a core and a sleeve with Resonite's `LightningMesh`, and one shared number makes all of them flicker. The beam's texture isn't used. How far noise bends a beam is a guess (its amplitude in units).
- **What sets off triggers**: players, characters (flag 2), loose props (8, 64), and with flag 64 also everything that moves by itself or hangs on it (`TouchByMovers`). The filter decides, as for Black Mesa's cart.
- **Reflections** (`GltfWater.cs`, `Waters.cs` in the mod): level world water with `$reflecttexture _rt_...` unless `$forcecheap`, and `LightmappedReflective` (polished floors, mirrors) in the world or on `func_reflective_glass`. All faces on
  one plane are one surface (at most 8, by size): "source mirror N", carrying `$normalmap` as an ordinary texture because the import for baked light drops normal maps; its origin lies on the surface, since a mirror is a plane through its
  slot. Water also has "source water N" with its colour. `DropItem.Waters` has place, normal, areas, tint, strength and ripple. The mod puts `CameraPortal`, `RenderTextureProvider` and `ReflectionMaterial` on it, all stock, and keeps
  the one nearest to each user on. The surface facing down below water lies 5 cm lower, or it gets into the picture. Drawing order: colour 2900 (writes depth), mirror 2910, everything else see-through 3000. `$reflectamount` bends the picture and is no strength.
- **Bodies in scenes**: `MapSequences.AddScenes` adds a clip "scene <path>|<role>" (and "...|<gait>" for those who walk) to a character's sequences; the exporter bakes it with `GestureLayers.Bake(SceneBody)`: idle or gait below, then the scene's sequences and gestures in channel order,
  each on its own bones, weighted by its ramp and timed by its tags, and the head by `head_rightleft`/`_updown`/`_tilt` (half neck, half head; the engine blends pose parameters). `SceneLogic.Body` keeps the clip in step ten times a second: walking, waiting, pausing, looping, and who has
  the person when scenes overlap (the last one started). Someone whose sequence moves them, or who is held by a script or act busy, plays single sequences and gestures as before ("base+gesture").
- **Faces** (`MapFaces`): for every scene, role and model a clip of blend shape weights at 30 Hz, thinned to straight lines. Order as in `C_BaseFlex::SetupGlobalWeights`: curves of "flexanimation", "expression" (`expressions/<param>.vfe`), blinks, then phonemes from the `.wav`'s
  VDAT chunk through `expressions/phonemes[_weak|_strong].vfe`; `FaceRig` runs the model's flex rules and sets the lids (`R_StudioEyelidFACS`, checked on Alyx: rest is 0, a blink exactly 1). The exporter puts those shapes on a mesh of its own, "source face source character N", since each
  vertex of a mesh stores all its shapes. `Setup.Faces`/`Faced` are the clips and who has such a face; `Output.Faces` is {entity, clip (-1 = rest), from, rate}. A scene that pauses, waits or loops sends its new place. The mod plays them with a second stock `Animator` on the person's slot.
- **Screens**: materials on `_rt_Camera` go on nodes "source screen" / "source screen additive", coloured by their own tint (animated colours and `$texture2` as their mean). `MapLogic.Setup` lists cameras (`Films`) and which monitor shows which (`Screens`);
  `Output.Films` is {camera, field of view, 0 = stop} and `Output.Screens` {monitor, camera}. The mod uses a stock `Camera`, `RenderTextureProvider` (512; the owner's screenshot of 2026-12-31 13:47 suggests that it isn't repeated whatever its wrap mode, so the exporter moves each face's coordinates to the first tile) and an `UnlitMaterial` per look and camera, which isn't exposed again.
  A camera films only while somebody is within 3000 units of an enabled monitor that shows it; the last picture stays. `env_microphone` repeats what sounds near it at its speaker. With the test report on, what each camera sees 5 and 25 s after it starts is kept in `logs/cameras`.
- **Glows** (`GltfGlows.cs`, `Glows.cs` in the mod; not seen in Resonite yet): `env_sprite`, `env_glow`, `point_spotlight`. Those with the same name, carrier and texture are one group: a `PointMesh`
  whose `UnlitMaterial` draws every point as a square facing the viewer (`UseBillboardGeometry`), so nothing runs per glow. The .glb has only a speck with the material (`source glow <n>`); places,
  sizes and colours are in `DropItem.Glows`. The logic tells about a group once (`Output.Lit`/`Unlit`, by its first entity): INFRA's 688 are 57 groups and 7.5 switches/s instead of over 200.
  How strong the screen-sized kinds are depends on how much of the lamp can be seen past its housing (`GltfGlowSight.cs`; the engine counts visible pixels, here once at import), at least 0.1; those with GlowProxySize 0 (161 of 259 in `bm_c0a0a`) stay as they are.
  Differences from the engine: they hide behind walls by depth instead of fading as a whole; world glows don't fade beyond 1,200 units; the kind that keeps its size on the screen (rendermode 3) has the size it would have at 50 units, at most 48 units, at half brightness, and world glows are at most 96 units: at full size (400 units' worth until 2026-12-30) they filled
  Black Mesa's rooms with overlapping sheets that walls cut in hard lines; beams are a row of soft glows; only the first frame of animated sprites; no `renderfx` (pulse, flicker), `SetScale`, `Color` inputs, or glows in the 3D sky.
- **Physics** (`GltfSolids.cs`, `PhysicsWorld.cs`, `MapLogicPhysics.cs`, `LooseProps.cs` in the mod; not seen in Resonite yet): `prop_physics*` and `func_physbox` are rigid bodies in a BepuPhysics 2.4 world
  of our own, inside the converter's load context (Resonite ships the same engine, but only for colliders). It runs on the importer's machine; the slots it moves are synced like doors. Sleeping things send nothing.
  - Why a world of our own: the owner wants Resonite's built-in physics wherever that's possible (2026-12-30). In GameLibs 2026.12.24 it isn't for falling things: there is no rigid body component, only colliders and
    `CharacterController` (an upright capsule for people). The game's simulation (`PhysicsManager.MainSimulation`) is internal and keeps a collider for every body, so slipping bodies in would mean patching its internals.
    What Resonite does have is used: its colliders stop people, its `Grabbable` does the hands, and BepuPhysics is the same engine. Look again for a rigid body component after Resonite updates; `PhysicsWorld` is the one class to replace.
  - World: brushes and static props as convex hulls (from `.phy`), terrain as triangles, `func_clip_vphysics`. Doors, trains, lifts and solid props push and carry things and never give way.
  - People: players, and characters while they walk, push up to 250 kg (upright cylinder of 18 units, so they reach what Resonite's collider stops them at). Rubbish (spawnflag 4) and small things are walked over.
  - Hands: every loose prop up to 250 kg has a stock `Grabbable`, so guests can use it too. `Input.Held` tells the logic where it is; let go, it keeps the hand's speed (at most 600 units/s). `OnPhysGunPickup`, `OnPhysGunDrop`,
    `EnableMotion`/`DisableMotion`, start-asleep, motion-disabled and enabled-by-pickup flags work; triggers that allow physics objects feel them.
  - Bolted-down things: static props of the models in `Maps.LooseStatics` (`LooseStatics.cs`) become `prop_physics` entities behind the map's own, asleep until touched. Empty by default: the station's bin has to stand still for its puzzle.
  - Pushes: `env_physimpact` (a ray; without falloff if flagged; hits the named target even if the ray just misses) and `env_physexplosion` (radius, target, radial, line of sight; doesn't push players). They reach the physics through `LogicWorld.Pushes`.
    Scripts fire them at a moment in an animation: `SCRIPT_EVENT_FIREEVENT` (1003) in the sequence → `OnScriptEvent01`-`08`; when the animation has no such moment, halfway ("estimated" in the report).
  - `func_clip_vphysics` with a filter stops only what passes it. Rubbish sets off triggers once somebody has picked it up.
  - Joints: `phys_hinge`, `phys_ballsocket`. What another `phys_*` constraint holds stays put, or it would fall.
  - Missing: breaking and damage, impact sounds, explosions, springs and ropes, buoyancy, ragdolls, friction per material, standing on something doesn't push it down.
  - Cost: 0.1-0.5 ms per update on the six test maps at rest, 20-200 ms once when the logic starts. The 30 s line in the report has "physics ... ms, n of m loose things awake".
- **Turnstiles** are a `func_physbox` on a `phys_hinge` in that world. Checked 2026-12-31 with the real one of `d1_trainstation_01` (4 arms of 40 units, 35 kg from the map's own data, `BspPhysics.cs`) and a stand-in for Resonite's body: 756 walks (both ways, 14 lines,
  3 widths, 3 speeds, 30-144 fps), 755 get through (the other is the widest body, slowest, dead centre at the post); without `PhysicsWorld.HoldPosts` the post gave 5 units, and without `MapLogic.Lean` people got wedged between two arms. In Resonite it isn't confirmed. With physics off (`MapLogicHinges.cs`): a `func_physbox` that a `phys_hinge` ties to the world turns to where it is least in the way of the players and people near it, and runs on a little. No physics:
  nothing else pushes it, and boxes hinged to other things, models on hinges and `phys_ballsocket` don't move.
- **Riding**: trains, lifts and other movers with room to stand (`MapLogic.Rides`) get a trigger box with a stock `CharacterParenter`, a little inside their walls, which puts riders under the
- **Black Mesa's disaster, checked outside Resonite** (2026-12-31, `bm_c1a0b`, stand-ins for the .vcd triggers; also with stops, 0.1 and 0.25 s frames): contact → 34 s of disaster → 5 teleports → `bm_c1a1a` 71 s after contact. `disaster_timeout` kills the player after 75 s and disables the rest; `MapLogic.LetLive` leaves such relays out. `MapLogic.IsHandle` gives triggers that start their own vehicle 8 units more, since Resonite's bodies stop at the cart's collider before the trigger.
- **Buttons' margin**: usable brush buttons also get a `source touch` box 6 units larger on every side, at most halfway to the next button (`GltfMapExtras`, `Reach`). The engine searches around where a player aims; a Resonite pointer hits one exact thing. The panel in `bm_c1a0b`'s lift (#483) is 1 unit thick on the car model `props_am/elev01_am.mdl`, whose collision most likely covers it (that model wasn't available to check). In the logic a press on it moves the lift.
- **Pods** (`PodLogic`, `IViewLogic.EyePoint`): whoever is in one sees from a point of its model. The host sends where that is (`Riders`), and the logic treats the player as being there, for triggers and for getting out.
- **Keys of our own**: the converter writes what scripts say about an entity into keys that start with `script_` (vehicles: `MapVehicles`; screens: `MapPanels`).
- **Signs that change** (`TextureToggleLogic`, `RopeLogic`, `GltfLooks.cs`): brushes and overlays an `env_texturetoggle` can reach, and ropes that break, are exported once per picture under `source skin <n>` nodes; `SimEntity.Look` says which one shows. Only materials with the `ToggleTexture` proxy and more than one frame; overlays need an `info_overlay_accessor`.
- **Pictures with frames** (`MaterialControlLogic`): `material_modify_control` picks the frame of one material on the prop it hangs on. Every frame the map's outputs ask for is exported as a look of that prop, like a skin, numbered 1000 x (skin + 1) + frame. Brushes too. Fast ones that repeat (over 20 a second) are one look from 1500 on, a film that plays by itself.
- **Lamps that change colour** (`ProjectorLogic`): a projector whose `LightColor` the map ever sends is made with white light; `Output.LampColors` tells the host its colour against that, also once at the start.
- **Bodies** (`GltfRagdolls.cs`, `Ragdolls.cs`): `prop_ragdoll` drops while the map is converted, with the parts and joint limits from its `.phy` and the map around it as walls; only the pose it ends in is exported. Resonite has nothing for jointed bodies. Checked with HL2's Alyx in the places of `bm_c1a1a`'s six scientists (their model isn't available here): all come to rest on the floor, joints within 9 degrees of their limits. "angleOverride", asleep and motion-disabled ones aren't dropped. Not done: bodies that fall while playing (`BecomeRagdoll`), and pushing them.
- **Gestures in scenes** (`SceneLogic.Gesture`): the engine lays them over each other by their ramps; here the last one that is at least half there shows, else the longest running. They follow scene time, so one that began before the point a loop goes back to goes on. Their "absolutetags" say which moment of the animation shows; clips of gestures held at one moment are named "doing+=gesture" and don't fade in.
- **Ladders** (`MapLogicLadders.cs`, `Ladders.cs` in the mod): `func_useableladder`, pairs of `func_ladderendpoint`, and brushes with `CONTENTS_LADDER` where a map has neither (INFRA). The rules are the engine's (`hl_gamemovement.cpp`): forward within 32 units, facing it; 200 units/s; off at an `info_ladder_dismount` ahead. Changed: 30 degrees instead of 15, and since there is no "use" key, pressing on at an end for 0.35 s steps off anyway.
  - Hands: `LocomotionGrip` on a static box around the ladder that characters pass through. Stock, for everyone.
  - Walking: the logic returns a velocity, the mod sets it on the importer's `CharacterController` with `OverrideGravity` = 0. Resonite has nothing stock for climbing without hands, and everyone simulates their own character, so guests can't.
  - Not known from the reference DLLs: whether `MoveDirection` is in the world's or the user's space. The mod compares both with where you really go and logs the result once ("first ladder; ...").
  vehicle's slot. Before that, moving colliders took the owner along to the station in HL2's intro, but he fell out on the way.
- When a mover's brushes leave no room to stand, solid models attached to it count too (`MapLogicData.Attached`): Black Mesa's tram is a model on a 20-unit brush, and the owner fell out
  of it once; since then it carries him (confirmed 2026-12-30). Its voice lines are fired by triggers along the track, so they need a player aboard.
- **Letting go**: people who had left a lift on foot sometimes stayed under its slot (owner's report, `bm_c1a0b`, up to 5800 units away; why isn't known). Once a second `MapLogicRunner.LetGo` takes out whoever is more than 1.5 m outside the box: `PopOutOfSpace`, and if that doesn't help, `SetParent`. The report has "walked off" lines.
- **Order**: a step's moves are applied before its re-parenting (`MapLogicRunner.Apply`; `tests/SlotHost.cs` mirrors it). The other way round the lift in `bm_c0a0b` went down twice and the tram
  drove on under the map (owner, 2026-12-30; fix checked outside Resonite only).
- **People on moving floors** (`MapLogicPassengers.cs`): whoever stands still on a brush of something that starts to move is hooked onto it, and let go 0.3 s after it stopped or when a script sends them off (`ICharacterLogic.Leaving`).
  Their place is then counted from the map again. Only brush floors count, not models, and whoever is walking at that moment stays behind.
- When that model has room by itself, the box goes on the model, not its carrier: at the elevator in `bm_c0a0b` the map hooks the tram model from `train` to `train2`, and the owner was left
  behind (reported 2026-12-30; fix not seen in Resonite yet). Where two boxes meet (tram on a lift), `OneAtATime` lets only the carried or moving one take passengers. Trains take their
  track's direction before the first step (`Setup.Moves`), so they don't swing round with someone inside.
- **Attachments**: `SetParentAttachment*` and `parentname "x,point"` put the entity's slot under `source attachment <name>` of that prop, so it rides along. Undrawn carriers are exported as
  bare nodes for this. Measured on the owner's games (2026-12-30): INFRA's office has 24 small clips. `sp_a1_intro1` has 101, and its container ride (about 1,700 pieces, clips up to 135 s) needed
  4.6 million keys at full precision, so clips over 40,000 keys are thinned to at most 0.64 units and 0.8 degrees off. Triggers tied to an animated prop don't follow it yet, nor do clips blend into each other.
- **Works**: doors, prop doors (both ways, double doors), buttons, `func_movelinear`, `func_rotating`, `func_tracktrain`, `func_brush`/`prop_dynamic` on/off, Kill, relays, timers,
  counters, cases, branches, `trigger_once/multiple/teleport`, `DisableDraw`/`EnableDraw`, trains driving to a named node. The log lists each input nothing handles yet as `not done yet: ...`, once.
- **HL2's intro** (`d1_trainstation_01`): the train carries the player in-client (owner, 2026-12-30). It stopped after 600 units because trains didn't pass their first node at map load
  (`CFuncTrackTrain::Find`); fixed, and played outside Resonite it now runs to the station, slows as the map asks and opens its doors at 92 s.
- **Checked outside Resonite** by playing both maps: INFRA's office moves 29 of its 106 doors (77 start locked), 14 trains (elevators, cars) and its clocks at about 1 ms per step.
- **Why live and not ProtoFlux yet**: `LogicWorld` is tested against real maps here, generated ProtoFlux can't be. The price: logic stops when the importer leaves, and a saved world keeps
  only the current state. The ProtoFlux compiler (docs/infra-port.md) can reuse the same nodes and buttons.

**Weather** (`SourcePack.Base/Weather.cs`, `MapLogicWeather.cs`, the mod's `Air.cs`):
- *How dense*: the square of `min(fogmaxdensity, (distance - start) / (end - start))`, as `BlendPixelFog` in the engine's shaders does it at the very end. Black Mesa's 0.1 is 1%.
- *Fog*: Resonite's `FogBoxVolumeMaterial` reads the camera's depth, and unlit materials (all of a map) don't write any, so everything would be fogged as if it were infinitely far. Instead each user has up to 20
  see-through balls around their eyes, whose opacities add up to Source's linear fog; nearer walls hide the farther ones by themselves. Render queues: map (default), reflections 2900, fog 2950, sky 2960, see-through things.
- Each user's slot follows them (`PositionAtUser`) and is active for them only (`ValueUserOverride<bool>` on its active state).
- *Colour correction*: `MapGrades.cs` stores the `.raw` tables (either order of colours), the logic picks the two heaviest for each player, and a ball of 0.3 m around the eyes with a stock `LUT_Material` mixes them.
- *Projected lights* (`GltfProjected.cs`): an additive, finely cut copy of what they reach, like the lamps, under light style 1000 + entity. *Flares*: `env_lightglow` keeps its size on the screen through `Output.Tints`.
- *Rain*: clouds of 512 units near players, each a particle effect. *Pushes*: `CharacterForceField` in a trigger box; loose things are pushed by our physics.

**Spawned people** (`NpcMakers.cs`): an NPC with spawnflag 2048 is only a pattern, so it's taken out of the logic at the start and its body hidden. `npc_template_maker` makes the person from it (by `Spawn`, or on a timer), at
the maker or an `info_npc_spawn_destination`; the body is the pattern's own, so there's one at a time. Makers wired to `OnNewGame` do nothing after a level change: there the engine brings the person along from the last map, which
is `NextMap.People` (everyone visible with a name within 2,000 units of the player; the engine asks `trigger_transition` or what the landmark sees) and `MapLogic.WalkOver`. Only people the next map has a pattern for can cross.

### Test report (`Debug.Report`)

**Ask for `~/.local/share/ResoniteSourceTools/logs/latest.log` after a test run.** It has this mod's log lines and, per map, every input, output and effect (ten of each kind), where players are every
5 s and in which vehicle, and updates/s and logic time every 30 s (`MapLogicReport.cs`, `Report.cs`). Never sent anywhere; at most 50 MB.

Lines with `CHECK` (also warnings in the normal log) mean something is wrong, whether or not anyone noticed:
- `X is at ... but belongs at ...`: once a second the mod reports where its slots are (`Setup.Check`, `Input.Places`) and the logic compares. Things on bones are left out.
  Trains that were hooked onto something else count too since 2026-12-31 (`Tracked.Hooked`). Before trusting a change here, run the real maps through `tests/SlotHost.cs`: 0 checks on the owner's six maps, and the bug that put the tram under the map gives one at once.
- `stands in X but isn't carried by it`, `is carried by X from N units away`, `is falling ... after leaving X`, `X has stood still for 60 s with player aboard` (with the train's next node).

### When Resonite's importer hangs

Its importer is a chain of coroutines whose task never ends when one of them dies: the bar stays at "Importing Item *471" for good. Resonite's own logs of 2026-12-30 and 2026-12-31 have the same error for both hangs on
`bm_c1a0a`: a `NullReferenceException` in `ModelImportSettings.Unlit`'s material function (`ModelImportSettings.cs:233`), after 356 textures the first time and 734 the second, so it's random and likelier with many textures. Which
value is null isn't known; the warning below says. It looks like Resonite's issue #2683 (the same crash with PBS materials); reported there on 2026-12-31 (issuecomment-8246974633). Add which value was null once a report has the "couldn't set up material" line.
- `SourceDrop.GuardMaterials` wraps that function (`ModelImportSettings.MaterialMapper`): when it throws, the mod sets up the material itself, with the colour and picture read from the `.glb` (`Rescue.cs`), logs "Resonite couldn't set
  up material ..." and the import goes on. Not seen working in Resonite yet.
- `SourceDrop.ImportWatched` is for any other death: 5 s after an error in the importer's coroutines, or after 90 s without progress or new slots (240 s before the first one; only time in which the world runs counts), it starts over
  with a fresh slot, three tries, then fails: a level change then leaves the old map in place. It noticed the second hang above and started over; the second try went through (356 s in all, 2026-12-31).
- During an import Resonite's own errors go into the test report as `[Resonite]`; `scripts/collect-report.sh --resonite-log` packs its log files too.

### Coverage list (what isn't done yet)

**Ask for `scripts/collect-report.sh`'s file**: it packs `logs/` (test reports, `coverage.md`, `coverage.json`, `samples/`) into `resonite-report.tar.gz`.

- Every import and every running map adds what it needs that isn't done: shaders, ignored material parameters and proxies, entity classes, scene events, particle effects and their `.pcf`, inputs and
  effects nothing answers, and every warning, grouped by what it says. Kept per map, most widespread first; it's in the cache entry too, so cached maps count.
- `samples/`: up to two game files per gap, each once, 4 MB each and 60 MB in all. Game content: look at it, never commit it.
- `samples/failed-maps/` (`FailedMaps.cs`, `Failures.cs` in the mod; the owner allowed it, 2026-12-31): the whole map, gzipped, when converting or importing it failed, its logic crashed, or Resonite died. The last two maps; the `.txt`
  beside each lists when and why. Dying can't be caught: `logs/importing-*.json` exists while a map loads and for 30 s after, and one found at the next start means the session ended in it (also when somebody closed a hanging Resonite).
  Files that are missing, and imports somebody cancelled, don't count. `Debug.KeepFailedMaps`; `collect-report.sh --no-maps` leaves the maps out. The marker part isn't tested in Resonite.
- **To cover more**: one line, `gaps.Add(kind, name, example, file)` on a `GapList` (`GltfExporter.Gaps`, `MapGaps`, `MaterialGaps`, `MapLogic.NoteGaps`); a new kind needs nothing else. Parameters and
  classes the lists don't know show up as "unknown". When something gets done, take it out of `MaterialGaps` or `MapGaps.NotShown`.

### Characters (`Maps.Characters`)

Confirmed by the owner in `bm_c0a0a` (2026-12-30): people look right when sitting and walking. Scenes (talking, gestures) are newer and not seen yet: docs/scenes.md.

- **Who**: `HalfLife2Pack.IsCharacter` (HL2's and Black Mesa's `npc_*`, `generic_actor`); classes without a `model` key get the one their code picks. Template NPCs (flag 2048) aren't there,
  sleepers waiting for input (`sleepstate` 3) appear when woken.
- **Convert** (`GltfCharacters.cs`): one skinned mesh per person (bind-pose vertices, `source character <index>`) over flat bones `source bone <n> <index>`, resting in the idle pose; importers
  find bones by name, so the names are unique. Clips are the ones animated props use, once per model. Names or activities: `ACT_IDLE` always, `ACT_WALK`/`ACT_RUN` and named sequences when a
  script asks. Clips that don't loop include the animation's own movement (`mstudiomovement_t`); looping ones stay in place and the logic moves the slot at the walk's pace.
- **Scripts** (`SourcePack.HalfLife2/Characters.cs`): `scripted_sequence` after scripted.cpp: walk/run/custom/instant/turn, wait on the mark, same-named scripts start together, looping actions,
  post idles, queueing, next script. A script on a vehicle takes its character aboard. Missing: interrupting by damage, animation events (`OnScriptEvent`), blending between animations.
- **Spawned people**: `point_template` takes its entities away at the start and `ForceSpawn` makes copies. The first copy takes the original's place (`LogicWorld.Returned` → the same slot is shown
  again), later ones only once that is gone; more than one at a time isn't shown. Names get a `&0001` only when something
  in the same template refers to them (as in the engine): before, HL2's Barney came as `barney&0001` and his scene ran without him. Until 2026-12-30 no copy was: most people of `d1_trainstation_01` were missing.
- **Subtitles** (`MapSubtitles`, `MapLogicSubtitles.cs`): captions of the sounds a map can make, by the CRC of their script name; they go out as `Output.Captions` on channels "subtitle 0" to "subtitle 8".
- **Texts in the map** (`Signs.cs` of the pack and the mod, `MapLogicSigns.cs`): Mapbase's `vgui_text_display` on the entity's own slot. `General.Language` picks the words for these and for everything over the picture (`MapTexts`).
- **Over the picture** (`OnScreen.cs`): fades, texts and shakes go into `LogicWorld.Screen`; `MapLogicScreen.cs` turns them into `Output.Veils`/`Captions`/`Shakes` for each player. Texts are read at conversion (`MapTexts`: scripts/titles.txt,
  credits.txt, resource/*_english.txt). `Overlays.cs` shows them on a slot that follows each user's eyes (stock components, so guests have them). A fade that stays (flag 8) is opened after 15 s, since no saved game gets loaded here.
  `ScreenShaker.cs` moves the camera in `RenderManager.CollectRenderUpdate`'s answer: nothing in the world moves. It is a Harmony patch of its own, applied at the first shake; if Resonite changes there, only the shaking is lost.
- **Lens flares** (Black Mesa): `MapLenses` reads the up to 20 pictures of each `env_lensflare`; `MapLogicLenses.cs` says ten times a second how bright each is for whom (distance, light style, walls); `Lenses.cs` lays the parts out every frame on a sheet
  10 m ahead, between the lamp and the middle of the picture, on a local slot (not sent to anyone), drawn over everything (`FresnelMaterial`, which has a depth test that can be switched off).
- **Cameras that take the view over** (`Views.cs`): `IViewLogic` is an entity that shows a player the map from elsewhere (`point_viewcontrol`, and INFRA's own along its nodes). `MapLogicViews` says what it hangs on and looks at; the mod works out the place each frame, because
  attachments move with bones only it has. On a monitor `UserRoot.OverrideView`, in a headset a local camera and a screen. `Pace.Hold` stops the user's feet meanwhile. Portal 2's `TeleportToView` ends the view and sends the player to where the camera is (`Jump.From`).
- **Two pictures at once** (`Sheets` in `Views.cs`): `script_intro` lays what a second camera sees over the first, and `env_zoom` narrows the view, neither of which Resonite's own view can do. Two `Camera`s film into `RenderTextureProvider`s on local slots; sheets one just in front of the other show black, the first picture (added), `GrayscaleMaterial`, `InvertMaterial`, the second picture (added) and the fade. On a monitor the sheets stand 0.13 m before the overridden view, exactly as large as the window is there (`LocalUserDesktopFOV`, `WindowResolution`). `View.Second` and `View.Zoom` carry what the logic says; what the second camera rides on turns without the usual threshold (`steady`).
- **Order of outputs**: an output's connections fire last first, as in the engine (`CBaseEntityOutput::AddEventAction`).
- **Speakers** (`Speakers.cs`): `env_speaker` picks lines from a rule file (`ResponseRules`, after AI_ResponseSystem.cpp; read at conversion by `MapResponses`, only the rules that can fit this map), waits while a scene has somebody talking, and plays announcements equally loud
  everywhere. Lines can be scenes, which are then made at run time as scripts do. `ai_goal_lead` walks people ahead of the player. `player_speedmod` → `Output.Speeds` → `Pace.cs`, which changes the local user's `CharacterController` and puts it back.
- **Busy people** (`Busy.cs`, after ai_behavior_actbusy.cpp): `ai_goal_actbusy` and its queue send people to `info_node_hint`s of type 12, where they do what `scripts/actbusy.txt` says
  (`MapActs`, `MapLogicData.Acts`): entry, busy for a while or for ever, exit. `ForceNPCToActBusy`, `Activate` (a free place now and then), `MoveQueueUp`, `PlayerStartedBlocking`. Scripts and scenes
  take them away from it. Missing: sounds of an act, `see:`, `ForceThisNPCToLeave`, breaking off when a player comes (`BA_INT_PLAYER`), `EnableHint`.
- **Ways** (`MapLogicRoutes.cs`): straight if nothing solid is between and there is ground all the way (paces of 8 units, steps up to 20), else over the `info_node`s, always on the ground.
  Ground is `MapLogicData.Floors`: up-facing collision triangles near characters, marks and nodes (world, terrain, static props, brushes that stay put). Spawning characters are set down on it, except
  with flag 4, flyers and those with a parent. Without a way they go straight and the log says "CHECK: nobody can walk from ...".
  Trains and platforms (`func_tracktrain`, `func_movelinear` and brushes on them; not doors) are walls and floors where they stand at that moment, from their brushes; nodes inside one only count
  while it's there. Without that, `d1_trainstation_01`'s passengers went through the side of their train (owner, 2026-12-30). Until 2026-12-30 only walls counted: a guard crossed `bm_c0a0a`'s pit.
- **Mod**: imports with bones, then `SetupCharacters` puts the skinned renderers under their entities. The log says `<n> characters, <n> skinned meshes, <n> bones` and warns when the
  importer lost a skeleton. No collision, faces, weapons, or light that changes as they walk. If FPS suffers, `Maps.Characters = false` leaves statues in their idle pose.
- **Dying and assaults** (`Mortals.cs`, `GltfCollapse.cs`): `SetHealth` to 0 or a shot ends an NPC unless its `SetDamageFilter` protects it: `OnDeath` fires, scripts and scenes lose their hold on it, it plays the clip "source collapse" (worked out at conversion by letting the model's `.phy` ragdoll fall) and is gone after 30 s. Policemen with a pistol shoot whom `ai_relationship` set them on, or a citizen near them, but only those the map made frail (health up to 10), and never players. `ai_goal_assault` sends actors to a rally point, waits for its cue, then to the assault points.
- **Aircraft** (`Helicopters.cs`): characters that stay in the air; `FlyToSpecificTrackViaPath` finds the way over joined `path_track`s, either way round, and fires `OnPass` on each.

### From map to map (`Maps.NextMap`)

The owner's idea; written 2026-12-30, **not seen in Resonite yet**. Checked by riding the tram through his `bm_c0a0a` into his `bm_c0a0b` outside Resonite.

- `trigger_changelevel` (a player walks in, unless flag 2; or the input `ChangeLevel`, as from Black Mesa's track) → `MapLogic.Output.Next` → `SourceDrop.Travel`. The old map stops stepping
  while the next one loads, as in the engine, or the tram would drive on. If loading fails, the old map goes on.
- **Finding it**: `DropOptions.Map`: next to the dropped file, else in the mounted game. Its name comes from a map, so only plain names are taken.
- **Lining up**: both maps have an `info_landmark` of one name. The next map is put where the two coincide, hidden until its collision has loaded; then the old one is deleted. If the next
  map goes deeper than the world's ground, it is lifted and the importer with it. Without a shared landmark you start at its player start.
- **Vehicles**: a mover with a `globalname` goes on in the next map, which has its own that may stand elsewhere (Black Mesa's tram: 122 units back). Riders keep their seat in it
  (`NextMap.Vehicle`, `Seat`). During the first 4 s anyone who falls 60 units below their place is put back, in case the floor wasn't solid yet.
- How things with a `globalname` sat on each other carries over too (`NextMap.Carried`). Dropped on its own, `bm_c0a0b` shows its tram backwards, as in the engine; ridden into, it's right.
- Someone who arrives inside the trigger leading back isn't sent back until they've left it. Chapter ends (flag 4) don't lead back from a map you started in.
- Missing: nothing else carries over (`env_global` states, doors, people, held things); guests can't be moved from here, so they arrive only where maps line up and no lift was needed;
  `trigger_transition` isn't checked.
- Portal 2's `point_changelevel` takes its map from the game's script; `info_landmark_exit` and the next map's `info_landmark_entry` are its landmarks.

### Sounds (`Maps.Sounds`)

Written 2026-12-30; the owner heard them the same day on Black Mesa's `bm_c0a0a` ("kinda works"), details unchecked.

- **Convert** (`SourceImport.MapSounds.Add`): every `ISoundLogic` lists the names it can play. A name is a file under `sound/` or a soundscript entry (`SoundScripts`,
  docs/engine-branches.md). Files become 16-bit PCM in the cache's `sounds/`, named after their content, so all maps share one copy; those no map uses any more are deleted; the table goes into `.logic.json`. Missing names are listed in the
  import warnings. `prop_door_rotating` gets its sounds from its model's `door_options`, by skin and hardware, unless the map overrides them.
- **Decide** (`EntityLogic.Play`/`StopSound`/`ChangeSound` → `LogicWorld.Sounds` → `MapLogicSounds.cs`): doors, buttons, `func_movelinear`, `func_rotating`, trains (pitch follows
  speed), `ambient_generic`, `infra_button`. A script entry's own volume, pitch and level win over the entity's, except for ambients that play from map load, as in the engine.
  One-off sounds out of everyone's earshot aren't sent.
- **Soundscapes**: each player hears the nearest `env_soundscape` in range and in sight (traced through the world's BSP nodes; props and detail brushes don't block). Others are
  excluded on the `AudioOutput`. Loops cross-fade in 3 s. Room echo (`dsp`) is ignored.
- **Play** (mod `MapSounds.cs`): one non-saved slot with stock `AudioOutput` + `AudioClipPlayer` per sound, under the entity's slot when it has one. A file is imported into the
  LocalDB when it first plays, so the first time may lag. Loudness: `MinDistance` = 36 × 10^((level − 60) / 20) units, silent where the engine's gain drops below 1%.
- Whether a sound loops is up to the .wav (its `cue `/`smpl` chunk), not the map. Resonite repeats whole files, so a loop is written from its loop point and loses what comes before.

## Which game a file belongs to (`DropContent.Open`)
1. The nearest `gameinfo.txt` in the folders above the file.
2. Else the `DefaultGame` setting (AppId or gameinfo path).
3. Else an installed game of the file's engine branch: maps v21+ and models v49 try Portal 2, L4D2, P2CE, Revolution, INFRA, SFM first; the rest try HL2, GMod, SDK 2013...

The folder holding `models/` or `maps/` mounts **first**, so addons and downloads use their own materials. A bare `Downloads/x.mdl` finds its `.vvd`/`.vtx`/`.ani` next to it.
A VPK imports its only map, else its models (first 8); several maps give an error naming them. `mounts.cfg` applies too (docs/mount-config.md).

## Settings (`BepInEx/config/NoahGooder.ResoniteSourceImporter.cfg`, created on first start)
| Key | Default | Meaning |
|---|---|---|
| General.Enabled | true | |
| General.UseImportDialog | false | open Resonite's 3D model dialog on the converted file instead (keep scale at 1) |
| General.DefaultGame | empty | game for files outside any game folder |
| Import.MaxTextureSize | 1024 | 256-4096; textures are never made larger than the game has them. The log line "N textures, longer sides in the game: ..." tells how many it cut; Resonite's own graphics settings are logged by `Graphics.cs` at every import and on every change. Default lighting (`VertexColors`) isn't in textures, so they can't hurt it; `Atlas` pages get `MinSize` 4096 (not yet checked in Resonite) |
| Maps.Reflections | true | metal, glass, floors and skin reflect; needs `Import.FastImport` and `Maps.Logic`; shiny things are drawn twice; switching it converts the map again |
| Maps.MovingTextures | true | material proxies; needs `Import.FastImport`; switching it converts the map again |
| Import.FastImport | true | maps with baked light are built directly (`FastImport.cs`); off = Resonite's model importer |
| Import.Colliders | true | walkable collision for maps, a mesh collider for models |
| Maps.Lighting | VertexColors | `VertexColors` / `Atlas` / `None` (docs/lighting.md) |
| Maps.RealtimeLights | false | light entities as Resonite lights; use with Lighting = None |
| Maps.StaticProps | true | |
| Maps.Logic | true | doors, buttons, triggers, elevators and trains work; closed doors then block the way |
| Maps.Sounds | true | with Logic on: sounds of doors, buttons, trains and machines, and background noise |
| Maps.Characters | true | with Logic on: people and creatures are animated and follow scripts; off = statues, faster |
| Maps.Particles | true | with Logic on: smoke, steam, sparks and splashes; changing it converts the map again |
| Maps.Glows | true | glow of lamps and beams of spotlights; changing it converts the map again |
| Maps.Faces | true | faces and lips move in scenes; needs Logic and Characters. Changing it converts the map again |
| Maps.Screens | true | monitors show what cameras on the map film; needs Logic. Changing it converts the map again |
| Maps.WaterReflections | 1024 | size of the picture in water, floors and mirrors, 0 = off; near them the scene is drawn once more. Switching it on or off converts the map again |
| Maps.Physics | true | loose props fall, get pushed, and can be picked up and thrown; changing it converts the map again |
| Maps.LooseStatics | | static props that give way too although the map bolts them down: file names without .mdl, comma-separated, `*` at the end for anything |
| Maps.NextMap | true | with Logic on: walking into a level change loads the next map in place of this one |
| Maps.PrepareNextMap | true | with NextMap on: neighbouring maps are converted in the background, so changing is quicker |
| Maps.SolidDoors | false | with Logic off: closed doors block the way although nothing opens them |
| Maps.Decals | true | overlays, decals and ropes |
| Maps.Skybox | true | sky box and full-size 3D sky |
| Maps.PlaceAtSpawn | true | map above your ground, you at its player start; false = map origin at the drop point |
| Maps.Brightness | 1 | brightness of baked light, 0.1-10 |
| Models.BlendShapes | true | flexes |
| Models.Animations | `*` | `*` = all, up to about 60 MB a model, or sequence names, comma-separated; empty = none |
| Debug.Report | true | writes `ResoniteSourceTools/logs/latest.log` (next to the cache folder; the run before is `previous.log`); takes effect after a restart |
| Cache.LimitMegabytes | 4096 | converted files in `%LOCALAPPDATA%/ResoniteSourceTools/cache`, `~/.local/share/ResoniteSourceTools/cache`; safe to delete. Every import removes what other converter versions wrote, then the least recently used above the limit |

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
Done in-client: loading, conversion, import, walking, start placement, sky, light, transparency (all on HL2 maps); staying in HL2's intro train and stepping off,
INFRA's elevator carrying its rider, its elevator doors and the garage's red car whole (owner, 2026-12-30). To check:
1. `infra_c1_m1_office`: import time (both numbers in the log), collider count and FPS (thousands of props), props not black, overall brightness (the map expects up to 1.5x auto exposure).
2. Railings and clip brushes stop you.
3. No lines at the sky's edges.
4. `hl2/models/props_c17/oildrum001.mdl` at real size and grabbable; `hl2/models/alyx.mdl` with rig and blend shapes.
5. A `.png` and a `.glb` behave as before. A guest without the mod sees everything (stock components only).
6. New on 2026-12-30, checked only outside Resonite: signs and stains on walls (upright, no flicker at a distance), blended ground, cables in `d1_canals_01`, shadows on INFRA's props,
   hair and fences on dropped models, props' collision (you can stand on them and nothing invisible is in the way). `Maps.Decals = false` turns decals and cables off.
7. INFRA office doors stand closed until used, and open away from you (77 of 106 are locked and do nothing); the elevator buttons move the elevator and its doors, and you ride along; clocks turn; a guest can open doors. `Maps.Logic = false` turns it off.
8. Prop animations (2026-12-30, first run: they load): INFRA's elevator doors slide open and shut and stay whole afterwards (confirmed 2026-12-30), as does the red car in the garage (confirmed), windmills and fans turn, and none of them is mirrored, displaced or in pieces.
   The log says `<n> animations for <n> entities`. `sp_a1_intro1`: the container ride's walls and debris move, the lift's tube opens. A guest sees the same.
9. Sounds: INFRA's locked office doors rattle, unlocked ones creak and shut, air conditioners hum near them and fade with distance, the background changes between
   lobby and hallway; HL2's intro train rumbles and brakes. The log names every sound the first time it plays, and any that is missing or couldn't be loaded. A guest should hear them too.
10. Characters (`bm_c0a0a`): nobody is T-posed; people sit, lean and walk without tearing, sliding or facing backwards; two scientists ride the second tram. Compare FPS with
    `Maps.Characters = false`. Eyes have irises that look straight ahead (new 2026-12-30). In `d1_trainstation_01` two citizens ride the intro train. (Sitting and walking confirmed; FPS and the rest open.)
11. Scenes (`bm_c0a0a`): from the tram, scientists behind the glass gesture, one walks over to the other, a guard knocks on a door. `d1_trainstation_01`: guards point, Barney talks after he takes
    you aside. Movements start and end in the idle pose. The log has a line per scene: `starts`, `speak`, `skips`.
12. Level change (`bm_c0a0a`, ride to the end; `d1_trainstation_01` or `d1_canals_01`, walk to the end): the tram stops, a progress bar shows, then the tunnel looks the same and the tram drives
    on with you in it, stays with you on the big elevator and drives on at the bottom; at the last gate a guard's scene (`lockguard_inbound2_openlock`) has to let it through. The log says `goes on in`, `lined up`, `arriving at`, and `converted in advance` earlier. Then: is the old map gone, do buttons and sounds of the new one work?

Harmless log lines: `FieldDrive ... already linked` from the context menu, yt-dlp errors and `Failed gather` are Resonite's own.

## Known gaps
- Static props past the merge budget, and all movable ones, use one light sample each.
- Decals on brush entities and Strata overlays (lump v1) are skipped; infodecals on displacements too. With `Lighting = None` terrain shows its first texture only.
- Portal 2's `sp_a1_intro1` reads and runs (420 of 598 entities have logic), but its opening has a camera rig and Wheatley, so expect it to run
  only in parts. Its scripts run (docs/vscript.md). Cubes, floor buttons, fizzlers and the change to the next map work; no portals.
- Logic has no skins/colours, sprites, AI, spawned NPCs (`npc_maker`), physics or pushing/hurting triggers, and only the importer can be teleported.
- People don't look at things or move their faces, and animations change without blending (docs/scenes.md).
- No sound yet from: NPCs' own speech, sprites and sparks, Portal 2's test chamber doors and buttons (their code and animations play it),
  `env_soundscape_triggerable`, sentences (`!NAME`), footsteps and physics impacts.
- Water can't be swum in, and it drifts one way instead of following its flow map. Respawning goes to the world's own spawn.
- 3D sky geometry the engine hides behind the map can poke into it.
- **Releases** (`.github/workflows`): every push to main is tested and packed (`build.yml`) and becomes a pre-release `build-<number>` on GitHub with the zip (`main.yml`); never on Thunderstore. The mod in it still has the last version's number. A tag `v<version>` also makes a GitHub release and uploads to Thunderstore (`release.yml`, with `tcli`
  and `packaging/thunderstore.toml`). `scripts/release.sh <version> "what's new"` sets the version, writes `packaging/CHANGELOG.md`, tags and pushes; the owner runs it. The button does the same on GitHub: Actions > New release > Run workflow (`new-release.yml`, nothing to fill in: the notes are what `packaging/CHANGELOG.md` has under `## Unreleased`; tests first, then `release.sh --yes`, then starts `release.yml` on the tag;
  Two workflows can be started by hand there. "New release" makes the next version; the other one publishes an existing tag and is started by it. Started on main it now starts "New release" itself (the owner had pressed it on 2026-12-31 and got a failure).
  rehearsed locally, not used for a real release yet). Needs the variable `THUNDERSTORE_TEAM` and the secret
  `TCLI_AUTH_TOKEN` (never in the repository). Uploads can't be deleted, only deprecated, and team names are final. `scripts/package-mod.sh` makes the same zip by hand. A new library needs its licence in `THIRD-PARTY-NOTICES.txt`.
  The mod is under the MIT licence (owner's choice, 2026-12-30); the package includes `LICENSE`.