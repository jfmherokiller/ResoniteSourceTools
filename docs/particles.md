# Particle files (.pcf)

Status (2026-12-31): done outside Resonite, waiting for the owner's look. The owner's 14 sample files (183 systems) read to the last byte and translate. The files are game content and aren't in the repository;
tests use made-up ones (`ParticleTests.cs`).

## How it works
1. `SourceFormats/Particles/ParticleFile.cs` reads a `.pcf`; `Textures/ParticleSheet.cs` the frames in its textures (`.vtf` resource 0x10).
2. `MapParticles` (SourceImport) takes the effects a map can start: `effect_name` of its entities, and the events in its models' animations. It finds them by name, the game's own lists first.
3. `ParticleRecipe.Read` turns each system into ranges and curves. Chance that a host can't express is averaged; the starting speed, a sum of several rolls, is measured on 2,000 throws. What is left out becomes a
   gap ("particle part") with the `.pcf` as a sample.
4. `ParticleTexture` lays a sheet out again as a grid, a row per sequence, because that is what `TextureSheetAnimator` takes. The pictures lie with the sounds in the cache.
5. `MapLogicParticles.cs` says which system starts and stops where and when (`Output.Effects`). `Particles` in the mod builds it from PhotonDust components.

Sparks, steam jets and explosions have no `.pcf`: `EngineEffects.Name` puts their numbers into a name, `EngineRecipes.Of` turns it into recipes after the client's code. Short ones are kept asleep and woken up again.

Assumptions to check in Resonite: the `...OverLifetime` modules multiply what a particle was born with; rotation is in degrees; `BurstOnStart` throws the burst once; additive materials are weakened by the vertex alpha.
From memory, not from source (the SDK has no particle library): `drag` is a share per 1/30 s; a streak is as wide as its radius, a sprite twice; `fade out time` with `proportional` is when the fade starts.

## Which effects maps use
`info_particle_system` names a system in `effect_name`. INFRA has about 1,400 of them (docs/infra-port.md); of the baseline maps, its office uses `Infra_Toilet_Flush` and `sp_a1_intro1` uses
`Dust_Ceiling_Rumble_256Line` (6 times); `d1_canals_01` and `d1_trainstation_01` use none. A system's file is in `particles/particles_manifest.txt` and the
map's own `maps/<map>_particles.txt` (from the engine's conventions, not checked on installed games).

## Layout: DMX, `<!-- dmx encoding binary 2 format pcf 1 -->\n\0`
Little-endian, no padding.
1. `uint16` count, then that many zero-terminated strings: the dictionary.
2. `int32` element count, then per element: `uint16` type name (dictionary index), zero-terminated name (inline), 16-byte GUID.
3. Per element, in the same order: `int32` attribute count, then per attribute `uint16` name (dictionary index), `byte` type, value.

| Type | Value | | Type | Value |
|---|---|---|---|---|
| 1 | element: `int32` index | | 8 | colour: 4 bytes r g b a |
| 2 | `int32` | | 9, 10, 11 | 2, 3, 4 floats |
| 3 | float | | 12 | angles: 3 floats |
| 4 | bool: 1 byte | | 13 | quaternion: 4 floats |
| 5 | string: zero-terminated, inline | | 14 | matrix: 16 floats |
| 6 | binary: `int32` length, bytes | | 15-28 | array of type - 14: `int32` count, values |

Seen here: 1, 2, 3, 4, 5, 8, 10 and element arrays; the other rows follow the general DMX format. Encodings 4 and 5 (newer games) keep names and strings in the dictionary and
widen its counts and indices: written from the general format, not checked on a real file yet.

## Contents
Root `DmeElement` → `particleSystemDefinitions` → `DmeParticleSystemDefinition`. Each has scalars (`max_particles`, `material`, `radius`, `color`, ...), the arrays `renderers`, `operators`,
`initializers`, `emitters`, `forces`, `constraints` of `DmeParticleOperator` (its kind is the string `functionName`), and `children` (`DmeParticleChild.child`). Attributes left out have the engine's defaults.
Attribute names and capitals are inconsistent (`fade_start_time`, `fade in time max`, `Time Noise Coordinate Scale`), so compare without case.

## Mapping to Resonite (PhotonDust)
| Source | Resonite |
|---|---|
| `emit_continuously` | an emitter's rate |
| `Position Within Sphere Random` | `SphereEmitter` |
| `Position on Model Random` | `MeshEmitter` / `SkinnedMeshEmitter`; an ordinary map effect has no model |
| `Lifetime Random`, `Radius Random`, `Rotation Random`, `Color Random` | `LifetimeRangeInitializer`, `UniformSizeRangeInitializer` (diameter = 2 x radius), `RotationRangeInitializer`, `ColorRangeInitializer` |
| `Alpha Random` | the alpha of `ColorRangeInitializer` |
| `Movement Basic` (gravity, drag) | `LinearForce`, `VelocityDrag` |
| `random force`, `Velocity Noise` | roughly `SimplexTurbulentForce` / `SpeedRangeInitializer` |
| `Radius Scale` | `UniformSizeOverLifetimeStartEnd` |
| `Color Fade` | `ColorOverLifetimeStartEnd` or `ColorOverLifetimeGradient` |
| `Alpha Fade In/Out Random` | `AlphaOverLifetimeLinearGradient` |
| `render_animated_sprites`, `Sequence Random` | `TextureSheetAnimator`; the sheet is in the VTF's own resource |
| `render_sprite_trail`, `Trail Length Random` | `ParticleTrailsModule`, `TrailLifetimeRangeInitializer`: a streak is what a particle passed in that time |
| `children` | one more system on the same slot |
| `Remap ...`, `Position Modify Warp`, `Movement Lock to Bone/Control Point`, `lifetime from sequence` | no direct match: use the average, or skip and report |

## The owner's Black Mesa files (2026-12-30: all 137 .pcf, scanned once with a throwaway script, not in the repo)

All are binary 2 and decode with the layout above. 2,966 systems, 754 with children, 295 materials. How often each part is used decides what to do first (names come with spaces or underscores):

| Kind | Uses | |
|---|---:|---|
| renderers | 2,921 | `render_animated_sprites` 2,382, `render_sprite_trail` 376, `render_rope` 163 |
| emitters | 3,152 | `emit_continuously` 2,376, `emit_instantaneously` 744, `emit noise` 32 |
| initializers | 18,985 | `Lifetime Random`, `Radius Random`, `Color Random`, `Position Within Sphere Random`, `Rotation Random`, `Alpha Random` (2,000 or more each), `Position Modify Offset Random` 971, `Sequence Random` 503, `Velocity Noise` 301, `Trail Length Random` 206 |
| operators | 13,626 | `Movement Basic` 2,113, `Radius Scale` 1,855, `Lifespan Decay` 1,416, `Alpha Fade Out Random` 1,343, `Alpha Fade and Decay` 1,177, `Alpha Fade In Random` 1,053, `Color Fade` 623, `Rotation Spin Roll` 570, `Movement Lock to Control Point` 519 |
| forces | 853 | `random force` 378, `Pull towards control point` 266, `twist around axis` 209 |
| constraints | 371 | `Collision via traces` 247 |

One renderer, two emitters and about 15 initializers and operators cover most of it, and nearly all have a match in the table above. `bm_c0a0b`'s `inbound_rotorwash` is in `npc_apache.pcf`: a good first one to try.
