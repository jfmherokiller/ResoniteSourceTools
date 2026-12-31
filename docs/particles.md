# Particle files (.pcf)

Status (2026-12-30): not read by any code yet. These are notes from one real file the owner shared, `burning_fx.pcf` (19,068 bytes: 5 systems, 103 operators), decoded to its last byte.
The file is game content and isn't in the repository.

## Which effects maps use
`info_particle_system` names a system in `effect_name`. INFRA has about 1,400 of them (docs/infra-port.md); of the baseline maps, its office uses `Infra_Toilet_Flush` and `sp_a1_intro1` uses
`Dust_Ceiling_Rumble_256Line` (6 times); `d1_canals_01` and `d1_trainstation_01` use none. The logic pack already starts and stops them. To find a system's file, read `particles/particles_manifest.txt` and the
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

Seen here: 1, 2, 3, 4, 5, 8, 10 and element arrays; the other rows follow the general DMX format. Later encodings (4, 5, used by newer games) keep names and strings in the dictionary and
widen its counts and indices. Check them on a real file before trusting this page.

## Contents
Root `DmeElement` → `particleSystemDefinitions` → `DmeParticleSystemDefinition`. Each has scalars (`max_particles`, `material`, `radius`, `color`, ...), the arrays `renderers`, `operators`,
`initializers`, `emitters`, `forces`, `constraints` of `DmeParticleOperator` (its kind is the string `functionName`), and `children` (`DmeParticleChild.child`). Attributes left out have the engine's defaults.
Attribute names and capitals are inconsistent (`fade_start_time`, `fade in time max`, `Time Noise Coordinate Scale`), so compare without case.

## Mapping to Resonite (PhotonDust; class names checked in Resonite.GameLibs, nothing built or tried)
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
| `render_animated_sprites`, `Sequence Random` | `TextureSheetAnimator`; the sheet is in the VTF's own resource, which nothing reads yet |
| `children` | one more system on the same slot |
| `Remap ...`, `Position Modify Warp`, `Movement Lock to Bone/Control Point`, `lifetime from sequence` | no direct match: use the average, or skip and report |

## Suggested order
1. A bounded DMX reader in `SourceFormats` with synthetic tests and an installed-game scan (encodings met, operators by count: that decides which mappings matter).
2. The VTF sheet resource (frame rectangles per sequence).
3. Export the used systems beside the map as JSON, like `logic.json`, and build them in the mod; start and stop them from `info_particle_system`'s logic.
