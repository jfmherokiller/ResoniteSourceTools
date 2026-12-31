# MDL skeletal animation → glTF (first slice)

Status (2026-12-30): sequences decode from MDL/`.ani` data and export as sampled glTF animations on the existing skinned-model export.
Checked with SharpGLTF and Blender renders of sampled frames. **Resonite itself has not imported an animated export yet**: the owner checked
static GLB geometry only, so animation import in Resonite is untested.

Code: `SourceFormats.Models.StudioAnimationDecoder` (per-animdesc decoding), `ModelAnimations` (virtual model: includes, sequence → animation
resolution, sampling), `SourceGltf.GltfExporter` (`GltfExportOptions.Sequences`/`BlendCell`), CLI `anim` and `export --sequence`. Tests:
`AnimationTests` (synthetic models for every encoding and the malformed cases; HL2 Alyx for the installed case, skipped when HL2 is missing).

## Usage
```sh
cli anim   "<game>/hl2/gameinfo.txt" models/alyx.mdl          # every sequence (with includes): frames, fps, flags, support status
cli anim   "<game>/hl2/gameinfo.txt" --scan [dir]             # decode every animation under dir: layouts, track flags, failures
cli export "<game>/hl2/gameinfo.txt" models/alyx.mdl ~/SourceExports/alyx.glb --sequence ButtonPush --sequence Idle_subtle
cli export ".../usermod/gameinfo.txt" models/player/heavy.mdl out.glb --sequence run_PRIMARY --blend 1,2
```
`--sequence '*'` exports every supported sequence (unsupported ones are counted in one warning). Each exported sequence gets the notes the
sampler produced (blend cell, include source, ignored IK/layers/movement) as warnings.

## What is decoded
Layouts from SDK 2013 `public/studio.h`, `studio.cpp` (`mstudioanimdesc_t::pAnim`), `bone_setup.cpp` (`CalcBoneQuaternion`, `CalcBonePosition`,
`ExtractAnimValue`) and `mathlib/compressed_vector.h`. Detected per file and per track, never per game.
- **Tracks** (`mstudioanim_t`, linked by `nextoffset`, ended by bone 255 or offset 0): `ANIMROT`/`ANIMPOS` RLE channels (`mstudioanimvalue_t`
  runs of valid/total, scaled by the bone's `rotscale`/`posscale`, added to the bind euler/position unless the track is `DELTA`),
  constant `RAWROT` (Quaternion48), `RAWROT2` (Quaternion64) and `RAWPOS` (Vector48). Euler → quaternion uses mathlib `AngleQuaternion(RadianEuler)`;
  `AnimationTests` checks it reproduces every bind quaternion of Alyx, the gunship and the buggy.
- **Sections** (`sectionframes`): `numframes / sectionframes + 2` entries; the last frame of a long animation is stored in its own section.
- **External blocks** (`animblock > 0`): read from the model's `szanimblockname` file (`models/x.ani`) at `datastart + index`, bounded by `dataend`. A model that sits elsewhere than the name says was moved or copied; the `.ani` beside it goes first then (Portal 2's `container_ride_360`).
- **Frame-major data** (`STUDIO_FRAMEANIM`): 24-byte header (`constantsoffset`, `frameoffset`, `framelength`), one flag byte per bone, a block of constants (order: ROT2, POS2, RAWROT, RAWPOS), then
  `framelength`-byte frames. Both list bones in order, rotation (Quaternion48) before position (Vector48, or a float Vector with `FULLANIMPOS`). The header
  doesn't state that order; it follows Crowbar's reader. Values are absolute, not added to the bind pose. Bones with flags 0 keep the bind pose.
- **Single frames:** `ModelAnimations.SampleFrame` decodes one source frame without touching the others (`ModelOrientation` uses it for sequence 0 frame 0).
- **Whole frames only:** keys are the source frames; players interpolate between them linearly (rotation slerp), like the engine's blend.
- **Bounds:** every read is checked against the file (or the animblock). Bad data throws `InvalidDataException` naming the model, animation, frame and
  offset; deliberate gaps throw `UnsupportedAnimationException` saying what to do instead. Non-finite results are rejected (Portal 2 ships
  `a4_destruction/laserplat_dest_b.mdl` with a NaN bind euler on one bone).

## Virtual model: includes and references
`ModelAnimations` follows `studio_virtualmodel.cpp`:
- Groups append depth-first: the root, then each `$includemodel` (recursively). Missing or unreadable includes, cycles/repeats and depth > 8 are warnings.
- The first sequence with a label wins (case-insensitive), unless it's a `STUDIO_OVERRIDE` forward declaration, which a later one replaces.
- A sequence's animation indices are **local to its own model** and range-checked against that model's animdesc count (shipped files reference past it:
  HL2/GMod/SFM `props_animated_breakable/smokestack` "fall", Black Mesa `props_lab/labcupboard_*_door` and `gibs/houndeye/head*` "ragdoll",
  L4D2 `c5m3_overpass_explosion/smalldebris_part_baked_setsexp`). The animation then resolves **by name** (first group with that name wins).
- Bones map onto the root skeleton by name. Bones the sequence weights 0 (`weightlistindex`), or that its model lacks, keep the root bind pose;
  unanimated bones take the sequence model's bind pose; tracks for bones the root lacks are dropped.

## Timing and loop policy
- Frame `f` is a key at `f / fps` seconds (fps ≤ 0 or ≥ 1000 → 30, with a note); duration `(numframes - 1) / fps`, like the engine's
  `cycle * (numframes - 1)`. Translation + rotation keys for every joint at every frame, `LINEAR` interpolation, one glTF animation per sequence
  named after it. Quaternion signs are made continuous between frames.
- glTF has no loop flag. Each animation's `extras` records `loop` (STUDIO_LOOPING), `fps`, `frames`, `sourceSequence`, `sourceAnimation`
  and `blendCell`. studiomdl makes a looping sequence's last frame equal its first, so a player looping `[0, duration]` loops seamlessly.
- The node rest transforms stay the bind pose: inverse bind × joint world equals the Source → glTF root matrix (tested), so an unanimated skin
  draws exactly like the static export.

## Supported vs. not (yet)
| Variant | Status |
|---|---|
| RLE `ANIMROT`/`ANIMPOS`, `RAWROT`/`RAWROT2`/`RAWPOS`, per-track `DELTA` | decoded |
| Sections, external `.ani` blocks, includes, bone remapping | decoded |
| Blend grids (`groupsize` > 1, pose parameters) | one cell: middle of each axis by default, `--blend x,y` / `SequenceSampleOptions` to pick another. TF2 `run_*` 3×3 grids put the zero-velocity pose in the middle, so pick an edge cell for a run cycle |
| Delta (additive) sequences/animations (`STUDIO_DELTA`: gestures, aim matrices, idle noise) | rejected (`UnsupportedAnimationException`): they need a base pose |
| `STUDIO_FRAMEANIM` (0x40) frame-major encoding (`mstudio_frame_anim_t`, Portal 2/CS:GO studio.h) | decoded (2026-12-30), incl. sections and `.ani` blocks |
| Frame flags 0x20/0x40/0x80 (`CONST_POS2` Vector, `CONST_ROT2`/`ANIM_ROT2` Quaternion48S) | decoded; current L4D2 files use them (survivor pelvis: 0x41). Not in the public headers: layout from Crowbar, which quotes Valve, and SourceIO agrees. Confirmed on installed L4D2 and SFM (2026-12-30, first 300 frame-major animations each) |
| NaN/infinity in frame-major data (Portal 2 `@anim1`, bone `wallTileDebris_148`, frame 37, flags 0x90: a baked debris simulation) | the bone holds its previous pose; counted in `DecodedAnimation.NonFinitePoses` and noted on the sequence |
| `animblock -1` (stripped data) | rejected, as in the engine |
| Zero-frame cache (`zeroframeindex`) | not needed: it only stands in while a block streams in; every block is read directly |
| Movement (`nummovements`, extracted root motion) | `SampledSequence.Movement` per frame (2026-12-30); map characters use it (docs/mod.md "Characters"), dropped models still play in place |
| IK rules/locks, auto layers, local hierarchy overrides, bone controllers | ignored (noted per sequence) |
| Procedural bones (jiggle, quatinterp, aimat) | keep their decoded/bind pose |
| Pose-parameter blending, sequence transitions, layering several sequences, events | not baked |
| Flexes / facial animation | map characters in scenes (docs/mod.md "Faces"); dropped models get the blend shapes only |
| DMX animation sets (SFM sessions) | out of scope |

## Census (`anim --scan`, 2026-12-27, no cross-game mounts)
Taken **before** frame-major support: "Unsupported" is all `STUDIO_FRAMEANIM` and should drop to about 0 on a re-scan. "Bad" is out-of-range sequence references (above) plus Portal 2/P2CE `laserplat_dest_b` "@domayhem" (NaN bind euler).

| Game | Models (with includes) | Animations | Decoded | Sectioned | External .ani | Unsupported | Bad seq refs | Bad anims |
|---|---|---|---|---|---|---|---|---|
| HL2 | 2209 (95) | 10,344 | 10,344 | 440 | 7199 | 0 | 1 | 0 |
| ep2 | 3142 (111) | 15,827 | 15,827 | 826 | 11,391 | 0 | 1 | 0 |
| Portal | 2407 (96) | 10,749 | 10,749 | 462 | 7206 | 0 | 1 | 0 |
| SDK 2013 SP | 2371 (96) | 10,669 | 10,669 | 432 | 7398 | 0 | 1 | 0 |
| GMod | 4078 (199) | 19,034 | 19,034 | 780 | 13,546 | 0 | 1 | 0 |
| Black Mesa | 16,510 (139) | 31,656 | 31,656 | 1258 | 8247 | 0 | 8 | 0 |
| Portal 2 | 2186 (25) | 8247 | 7118 | 1215 | 410 | 1128 | 0 | 1 |
| L4D2 | 5547 (91) | 32,436 | 7691 | 280 | 0 | 24,745 | 4 | 0 |
| INFRA | 4339 (8) | 5405 | 5405 | 234 | 0 | 0 | 0 | 0 |
| P2CE | 2243 (25) | 8347 | 7218 | 1220 | 410 | 1128 | 0 | 1 |
| Portal Revolution | 2630 (12) | 6429 | 6251 | 912 | 274 | 178 | 0 | 0 |
| SFM (usermod) | 8385 (151) | 37,864 | 28,804 | 1136 | 7225 | 9060 | 1 | 0 |

- Track flag combinations seen: 0x01, 0x02, 0x03, 0x08, 0x0C, 0x11, 0x12, 0x13, 0x18, 0x1C, 0x20, 0x21, 0x30, 0x31. `RAWROT` with `ANIMPOS`
  (where studio.h's `pPosV` would overlap the Quaternion48) never occurs.
- Animdesc flags: 0x40 (FRAMEANIM) appears on L4D2, Portal 2, P2CE, Revolution and SFM; 0x8000 only on the Portal 2 branch (Portal 2, P2CE, Revolution).
- Include warnings without cross-game mounts are expected: INFRA's player includes HL2 `humans/male_*`, GMod's hostages include CS:S `m_*`, Portal 2's
  `props_lab/bot_male` includes files that don't ship. GMod and L4D2 have include repeats (`eli_gest_ep*`, `police_fem`, `jockey`).

## Validation done
- `AnimationTests`: synthetic RLE/raw/section/`.ani`/include cases with exact expected values, 8 malformed variants, a truncation sweep, bind
  euler ↔ quaternion on installed models, Alyx `ButtonPush` from `alyx_animations.ani` (right hand rises > 10 in and reaches > 15 in forward),
  and a GLB round trip (bind pose, durations, extras, curve samples at keys equal the decoded poses).
- Blender 5.3 (`render_glb.py` animation mode) on exports in `~/SourceExports/anim`: Alyx `ButtonPush` (right hand 0.92 → 1.29 m, arm extended),
  `walk_all` (stride), SFM heavy `stand_PRIMARY`/`run_PRIMARY` (mesh intact). The SFM TF2 heavy's bind pose lies on its back; since `t_d5b42091` the
  export poses it like sequence 0 frame 0 (`ModelOrientation`, engine-branches.md MDL section), so the rest pose stands upright and animations play unchanged
  (`stand_PRIMARY` frame 0: Z -0.01..2.12 m, same as before).
- Drop path (`DropImporter`, 2026-12-30) on the owner's `alyx.mdl` + `alyx_animations`: all 56 animations decode (9,049 frames), 54 of 59 sequences export (5 are additive), 35.7 MB with `*`
  against 1.6 MB without. Rendered idle, flips, weapon draw and climbing frames look right, joints included. Her flips and climbs leave the origin or play in place (root motion, below).

## Next steps
- Re-run `anim --scan` on L4D2, Portal 2, P2CE, Revolution and SFM to confirm frame-major decoding (and refresh the census). It prints the frame flags seen;
  a wrong field order would show as non-finite or huge positions. Then render one L4D2 survivor sequence in Blender.
- Delta sequences on top of a chosen base; baked blend-grid sweeps (one glTF animation per cell, or per pose-parameter value).
- Root motion as a translation track on the root of dropped models (`SampledSequence.Movement` has it).
- Maps don't use glTF animations: their props are split per bone and driven by `Animator` clips (docs/mod.md "Animated props", `GltfAnimatedProps`).
- Import an animated export into Resonite and record what the importer keeps (animation clips, loop handling).
