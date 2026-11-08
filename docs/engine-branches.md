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
  - The CLI currently guesses the dialect from the file. Replace that with an explicit per-game profile plus override.
- **SFM (unverified, not installed):** `game/usermod/gameinfo.txt`, and content dirs (`tf`, `hl2`, `left4dead2` ...) live
  side by side under `game/`. Sessions and animations are DMX. ValveKeyValue has KV2 (DMX text) types; binary DMX needs another reader.
  Install SFM (app 1840) and probe it before relying on any of this.

## Profiles
`EngineProfile` groups expectations (`Sdk2013`, `Portal2Branch`, `Strata`) for UI defaults and validation only.
Readers always branch on the version found in each file.
