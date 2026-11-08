# Engine branches: what differs

Measured locally (2026-10-12) with header probes (the CLI `probe` command and scratch scripts) over loose maps and VPK contents, except where marked unverified.

## Observed matrix
| Game (install) | gameinfo dialect | VPK | BSP | lump_t layout | sprp (static props) | MDL | VTF |
|---|---|---|---|---|---|---|---|
| SDK Base 2013 SP/MP | Sdk2013 (explicit VPKs, `\|all_source_engine_paths\|`, `custom/*`) | v2 | 20 (19 old maps) | standard | 6 | 44-45 | 7.0-7.4 |
| Half-Life 2 / ep1 / ep2 | Sdk2013 | v2 | 19-20 | standard | 4-6 | 44-48 | 7.1-7.4 |
| Portal | Sdk2013 | v2 | 20 | standard | 5 | 44-48 | 7.1-7.4 |
| Garry's Mod | Sdk2013 (+ `mount.cfg`, not yet handled) | v2 | 20 | standard | 6 | 44-48 | 7.0-7.5 |
| Black Mesa | Sdk2013 | v2 | 20 | standard | **11** | 48 | 7.0 |
| Left 4 Dead 2 | Modern (`Game` dirs, implicit pak01) | v1 | 21 | **version-first** | 9 | 48-49 | 7.4 |
| Portal 2 | Modern | v1 | 21 | standard | 9 | 49 | 7.2-7.5 |
| INFRA | Modern (implicit `pak01` **and `pak02`**: maps are in pak02) | v2 | **22** (one map v21) | standard | 9 | 48-49 | 7.2 |
| Portal 2 CE (Strata) | mixed (`Game` dirs + explicit VPK) | v2 | 21 (mounted Portal 2 maps) | standard | 9 | 44-49 | up to **7.6** |
| Portal Revolution (Strata) | Modern | v2 | **25** | standard | **13** | 49 | 7.1-7.5 |
| Source Filmmaker | Modern (unverified: not installed) | unverified | mounts TF2/HL2 content → v20 and v21 | per file | per file | 48-49 expected | ≤7.5 expected |

## INFRA notes (checked 2026-10-12)
- gameinfo lists only `Game |gameinfo_path|.` and `Game infra`, which are the same folder. The resolver now mounts it once and merges path IDs.
- Content: `pak01_dir.vpk` holds models/materials/sounds and `pak02_dir.vpk` holds the 49 maps, so implicit mounting must take every `pakNN_dir.vpk`.
- Not mounted yet: `infra_dlc1` (10 models) and `infra_<language>` (translated textures). These are the implicit DLC and language rules.
- v22 `infra_c1_m1_office.bsp`: the per-lump version fields match Portal 2's v21 exactly, and `lump_t` is standard. **LDR lighting is empty**:
  only `LIGHTING_HDR`/`FACES_HDR` are filled, so the lighting import must fall back to HDR. What v22 changes inside lump
  structs is unknown. Diff struct sizes against a v21 map when writing the face and brush readers.

## Consequences for the readers
- **BSP:** v21 is ambiguous. L4D2 swaps `lump_t` to `{version, fileofs, filelen, fourCC}` and Portal 2 doesn't.
  `BspProbe` decides by checking that the entity lump starts with `{`. Lump contents also change per version (faces,
  brushsides, displacements, static props). Lumps must be read by version, not by game.
- **Static props:** sprp versions 4, 5, 6, 9, 11, 13 all occur locally. Each has a different `StaticPropLump_t` size and fields.
  Version 11 (Black Mesa) and 13 (Strata) need their own layouts.
- **MDL:** v44-49 occur. v44-48 share most of the studiohdr layout, and v49 adds fields (studiohdr2, bone flags).
  ep2 alone ships 44-48, so the reader must handle the whole range in one game.
- **VTF:** 7.0-7.5 Valve and 7.6 Strata. sourcepp `vtfpp` covers these (verify 7.6 in the spike).
- **BSP pakfile (lump 40, checked 2026-11-08):** a plain zip whose offsets are relative to the lump start, every entry stored
  (method 0), lump fourCC 0 (never LZMA). Surveyed every loose map in HL2 (78 of 79 have a pakfile), ep2 22, Portal 26, Portal 2 106,
  L4D2 28 (version-first `lump_t`), Portal Revolution 46 (v25), GMod 2, plus all 49 INFRA maps from `pak02_dir.vpk` (185k entries). .NET
  `ZipArchive` reads all of them. Contents: cubemaps `materials/maps/<map>/c<x>_<y>_<z>[.hdr].vtf` + `cubemapdefault.vtf`, cubemap-patched
  VMTs (`patch { include ... }`) and `_wvt_patch.vmt` blend patches; Portal 2 branch maps add `.vhv` per-prop vertex lighting and sometimes
  `.mdl/.vvd/.vtx`. `infra_c1_m1_office`: 9127 entries (288 vtf, 452 vmt). Black Mesa and SDK 2013 have no loose maps to survey.
  CS:GO-era LZMA zip entries (method 14) aren't in any installed game; `ZipArchive` would throw on them.
- **Case:** INFRA and GMod ship mixed-case loose files (`resource/BaseActionPauseDialog.res`); engine paths are lowercase, so loose
  lookups on Linux go through a case-folding index.
- **VPK:** v1 (Portal 2, L4D2) and v2 (everything else). ValvePak reads both (tested: HL2 v2, L4D2/Portal 2 mount through it).
- **gameinfo:** two dialects.
  - *Sdk2013* lists VPKs explicitly (`hl2_pak.vpk` → `hl2_pak_dir.vpk`), uses `|all_source_engine_paths|` and `custom/*`.
  - *Modern* lists `Game` directories, and the engine mounts each dir's `pak01_dir.vpk` implicitly.
    L4D2 lists `update` and the DLC dirs explicitly, but Portal 2 lists only `|gameinfo_path|.` and still loads
    `portal2_dlc1/2`, so DLC folders are implicit there. That rule isn't implemented yet (TASKS).
  - The dialect comes from a `GameProfile` (see Profiles below), not from guessing.
- **SFM (unverified, not installed):** `game/usermod/gameinfo.txt`, and content dirs (`tf`, `hl2`, `left4dead2` ...) live
  side by side under `game/`. Sessions and animations are DMX. ValveKeyValue has KV2 (DMX text) types; binary DMX needs another reader.
  Install SFM (app 1840) and probe it before relying on any of this.

## Profiles
`EngineProfile` groups expectations (`Sdk2013`, `Portal2Branch`, `Strata`) for UI defaults and validation only.
Readers always branch on the version found in each file.

`GameProfiles` (SourceFs) maps a gameinfo to a `GameProfile` (key, `GameInfoDialect`, `EngineBranch`); `EngineProfile.For(branch)`
gives the format expectations. Detection order: gameinfo `SteamAppId`, then the `game` title, then a heuristic
(`|all_source_engine_paths|` → Sdk2013; `pak01_dir.vpk` next to gameinfo → Modern; listed `.vpk` → Sdk2013; else Modern).
`GameProfiles.Resolve(info, key, dialect)` / CLI `--profile`, `--dialect` override it.

| Key | SteamAppId | Dialect | Branch |
|---|---|---|---|
| sdk2013sp / sdk2013mp | 243730 / 243750 (`sourcetest`) | Sdk2013 | Sdk2013 |
| hl2 / ep1 / ep2 | 220 / 380 / 420 | Sdk2013 | Sdk2013 |
| portal | 400 | Sdk2013 | Sdk2013 |
| gmod | 4000 | Sdk2013 | Sdk2013 |
| bms | 362890 | Sdk2013 | Sdk2013 |
| portal2 | 620 | Modern | Portal2 |
| l4d2 | 550 | Modern | Portal2 |
| infra | 251110 | Modern | Portal2 |
| p2ce | 440000 | Modern | Strata |
| revolution | 601360 | Modern | Strata |

Observed (2026-11-08, `GameProfileTests`):
- gameinfo `SteamAppId` is the **content** app, not the install: SDK 2013 SP's `hl2`/`episodic`/`ep2` folders say 220/380/420,
  Lost Coast and HL2 RTX's `hl2rtx` say 220, so they get the HL2/episode profiles (same dialect, which is what matters).
- L4D2's own `left4dead2_dlc1`/`dlc3`/`update` gameinfos say 870; the `game` title ("Left 4 Dead 2") still matches `l4d2`.
- Other installed Source games fall to the heuristic and mount: Alive & Kicking (270470), The Cleaning Game (3281900) and
  Thinking with Time Machine (286080) → Modern; Portal with RTX (2012840), Requiem of Science (1828210), HL2DM (320) → Sdk2013.
- Portal Revolution lists `|gameinfo_path|pak01_dir.vpk` explicitly **and** gets it implicitly from the Modern dir rule:
  the resolver dedupes per VPK/dir path, so it mounts once.
- Portal with RTX ships `custom/rtx_mod_dir.vpk` + `rtx_mod_000.vpk`: `custom/*` must skip numbered archives (`_NNN.vpk`).
- P2CE resolves Portal 2 content through `portal2/portal2/portal2.vpk` (→ `portal2_dir.vpk`) and the loose `portal2/portal2` dir
  inside its own install, not through the Portal 2 install.
- This HL2 install has a 0-byte loose `hl2/maps/d2_coast_02.bsp`; `probe` now reports such files as "unreadable" instead of crashing.

## FGD (checked 2026-11-08, `FgdTests`)
`SourceFormats.Fgd.FgdSchema` loads a game's FGD chain (sourcepp's C# bindings don't cover `toolpp`, so the parser is C#).
| Root | Files (load order) | Classes (entity) | Redefinitions |
|---|---|---|---|
| HL2 `halflife2.fgd` | base, halflife2 | 528 (461) | 1 |
| SDK 2013 SP `halflife2.fgd` | base, halflife2 | 527 (460) | 1 |
| Portal 2 `portal2.fgd` | base, halflife2, portal, portal2 | 493 (421) | 6 |
| INFRA `INFRA.fgd` | base, halflife2, portal, portal2, INFRA | 519 (447) | 6 |

- `portal2.fgd` includes `base.fgd`, `portal.fgd` (→ `halflife2.fgd` → `base.fgd`) and `halflife2.fgd` again: each file loads once.
  INFRA's copies are Portal 2's plus 27 INFRA classes (25 point, 1 NPC, 1 solid).
- Later definitions replace earlier ones (Portal 2: `worldspawn`, `info_target`, `prop_physics(_override)`; `npc_bullseye` in portal.fgd).
- `base()` binds at definition time, as in fgdlib: base.fgd's `@PointClass base(Targetname, Light) = light` replaces `@BaseClass = Light`
  in the case-insensitive table but still inherits it.
- Syntax quirks in the shipped files: helpers without parentheses (`halfgridsnap`), keyvalues with no `:` fields (`texture(decal)`),
  empty defaults (`: :`), multi-line `+` descriptions, and a dangling `+` before the next member (HL2 `halflife2.fgd` Item/Weapon).
- INFRA maps: 161 classnames over 49 maps. All resolve in the INFRA chain except `info_overlay_accessor` (vbsp emits it for named overlays).
