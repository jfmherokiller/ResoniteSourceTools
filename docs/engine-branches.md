# Engine branches: what differs

Measured locally (2026-10-12) with header probes (the CLI `probe` command and scratch scripts) over loose maps and VPK contents, except where marked unverified.

## Observed matrix
| Game (install) | gameinfo dialect | VPK | BSP | lump_t layout | sprp (static props) | MDL | VTF |
|---|---|---|---|---|---|---|---|
| SDK Base 2013 SP/MP | Sdk2013 (explicit VPKs, `\|all_source_engine_paths\|`, `custom/*`) | v2 | 20 (19 old maps) | standard | 4-6 | 44-45 | 7.0-7.4 |
| Half-Life 2 / ep1 / ep2 | Sdk2013 | v2 | 19-20 | standard | 4-6 | 44-48 | 7.1-7.4 |
| Portal | Sdk2013 | v2 | 20 | standard | 5-6 | 44-48 | 7.1-7.4 |
| Garry's Mod | Sdk2013 (+ `mount.cfg`/`mountdepots.txt`, read by `MountConfig`) | v2 | 20 | standard | 6 | 44-48 | 7.0-7.5 |
| Black Mesa | Sdk2013 | v2 | 20 | standard | **11** | 44-49 (mostly 48) | 7.0 |
| Left 4 Dead 2 | Modern (`Game` dirs, implicit pak01) | v1 | 21 | **version-first** | 8-9 | 44-49 (mostly 49) | 7.4 |
| Portal 2 | Modern | v1 | 21 | standard | 9 | 49 | 7.2-7.5 |
| INFRA | Modern (implicit `pak01` **and `pak02`**: maps are in pak02) | v2 | **22** (one map v21) | standard | 9 | 48-49 | 7.2 |
| Portal 2 CE (Strata) | mixed (`Game` dirs + explicit VPK) | v2 | 21 (mounted Portal 2 maps) | standard | 9 | 44-49 | up to **7.6** |
| Portal Revolution (Strata) | Modern | v2 | **25** | standard | **13** | 44, 49 | 7.1-7.5 |
| Source Filmmaker | Modern (`Game` dirs; no VPKs installed, all loose) | none shipped | 21 (73), 20 (8) | standard | 5, 6, 8, 9, **10** | 44-49 (mostly 49) | 7.0-7.5 |

## INFRA notes (checked 2026-10-12)
- gameinfo lists only `Game |gameinfo_path|.` and `Game infra`, which are the same folder. The resolver now mounts it once and merges path IDs.
- Content: `pak01_dir.vpk` holds models/materials/sounds and `pak02_dir.vpk` holds the 49 maps, so implicit mounting must take every `pakNN_dir.vpk`.
- `infra_dlc1/pak01_dir.vpk` (10 models, all overriding base `pak01` copies, e.g. `models/items/keys_001.mdl`) and `infra_<language>/pak01_dir.vpk`
  (`infra_german`: 1081 translated VTFs) now mount through the implicit DLC and language rules (see Implicit mounts).
- v22 `infra_c1_m1_office.bsp`: the per-lump version fields match Portal 2's v21 exactly, and `lump_t` is standard. **LDR lighting is empty**:
  only `LIGHTING_HDR`/`FACES_HDR` are filled, so the lighting import must fall back to HDR (Portal 2, L4D2, Black Mesa and Revolution
  maps mostly do the same). The only struct v22 changes is `dprimitive_t` (10 → 16 bytes); see "BSP geometry lumps".

## BSP geometry lumps (checked 2026-11-15, `BspGeometryTests`, CLI `bsp --scan`)
`SourceFormats.BspFile` holds a whole map with lumps decompressed (LZMA) and replaced by lump files; `BspGeometry` decodes each lump by
its own `lump_t` version (the BSP version only decides the brush-side `thin` byte and breaks the primitive tie). Every lump version and
stride was surveyed over all 64 lumps of every installed map before writing the readers.
| Lump | v19/v20 (HL2, Portal, GMod, BMS) | v21 (Portal 2, L4D2, P2CE) | v22 (INFRA) | v25 (Revolution) |
|---|---|---|---|---|
| 7 faces / 58 faces_hdr / 27 original faces | v1 (faces_hdr v0 where absent), 56 | v1, 56 | v1, 56 | **v2, 72** (int fields; original faces still say v0 but use 72) |
| 12 edges | v0, 2 x ushort | same | same | **v1, 2 x uint** |
| 19 brush sides | v0, 8: ushort plane, short texinfo, short dispinfo, **short bevel** | v0, 8: ..., byte bevel, **byte thin** | same as v21 | **v1, 16**: uint plane, int texinfo, int dispinfo, byte bevel, byte thin, pad |
| 37 primitives | v0, 10: byte type + 4 ushort | v0, 10 | **v0, 16**: int type, int firstIndex, int indexCount, ushort firstVert, ushort vertCount | **v1, 20**: 5 ints |
| 39 prim indices | v0, ushort | v0, ushort | v0, ushort | v1, uint |
| 1 planes 20, 3 vertices 12, 6 texinfo 72, 2 texdata 32, 13 surfedges 4, 14 models 48, 18 brushes 12, 44 string table 4 | v0 | v0 | v0 | v0 |
| 26 dispinfo | 176 | 176 | 176 | **v1, 232** |
| 22/23 face brushes / list | — | Portal 2 + P2CE (not L4D2): ushort brush ids, {ushort count, ushort first} per face | same (not in the v21 map) | v1: uint, {uint, uint} |

Strata also bumps nodes (v1, 48), leafs (v2, 56), leaf faces/brushes (v1, uint), area portals (v1, 20), overlays (v1, 356), leaf ambient
index (v1, 8) and lump 28 (v2); those aren't read yet. Layouts for v25 match sourcepp bsppp `LumpData.h` and bsp_tool `strata.py` (references only).
- **v22 (INFRA) vs v21 (Portal 2):** all 64 lump versions are identical and every stride matches except `dprimitive_t`, which widens
  firstIndex/indexCount to 32 bits (16 bytes; the stride survey gives 16 in all 47 INFRA maps with primitives vs 10 in Portal 2). INFRA's maps need it:
  `infra_c1_m1_office` has 66,618 primitive indices, past ushort. The indices themselves stay ushort. `dprimitive_t` has no version bump, so the
  reader tries the stride the BSP version suggests (16 on v22, 10 otherwise) and keeps the first one that tiles the lump with every primitive inside
  the index lump. INFRA also fills lump 63 (Alien Swarm displacement multiblend, 80 bytes) in 7 maps (no HL2, Portal 2 or L4D2 map does; one Revolution map).
  `infra_ee_cubes` is the v21 INFRA map (no primitives, no face-brush lumps).
- **Primitives** are vbsp's t-junction fix (`faces.cpp` FixFaceEdges, world faces only): one `PRIM_TRILIST` per face with `vertCount` 0
  whose indices point into the face's own vertex list. Every installed primitive has that shape (indices < numEdges) and lump 38 (prim verts) is empty
  everywhere, so `TriangulateFace` uses the primitive when present and a fan otherwise. `dface_t` v1 keeps `m_NumPrims` in 15 bits (the top bit
  disables dynamic shadows); v2 has `enableShadows : 1, numPrims : 31`.
- **Winding:** `side` is just `planenum & 1` (vbsp writebsp.cpp EmitFace), so the face's plane normal already faces front. Surfedge order is clockwise
  seen from the front in 99.95-100% of drawn faces in every game (the rest are slivers with an unreliable area normal). The OBJ writer reverses it.
  The glTF exporter used to negate the normal again for `side` 1, which pointed 29-40% of HL2 brush triangles backwards (background01 476/1645
  drawn faces are side 1); it now uses the plane normal as stored (`GltfNormalTests`, 2026-12-27). After the fix every exported non-sliver
  brush triangle's normal agrees with its counter-clockwise winding except the file's own flipped triangles (t-junction vertices off the plane or
  twisted faces, same count in the file and the export: background01 4/3986, d1_trainstation_01 7/21388 in `func_train` cars, d2_coast_08 3/14702).
  Displacement normals come from the tessellated triangles, not the plane, so `side` never applied there; their only disagreements are triangles
  folded against their own base plane (d2_coast_08: 4 of 25697 world triangles together with the 3 brush ones).
- **Lighting:** lightofs is a byte offset into the lighting lump; vrad stores one average colour per style just before it, then
  (w+1)(h+1) ColorRGBExp32 samples per style, x4 for `SURF_BUMPLIGHT` faces. A client takes FACES_HDR + LIGHTING_HDR when HDR is on and the lump exists;
  with LDR stripped, LUMP_FACES can hold junk (Portal 2 `sp_a5_credits`: every face styles 0,0,0,0 at offset 0), so offsets are checked only for
  the pairs a client loads (`BspGeometry.LitFaces`).
  `BspLightmaps` (2026-12-29, `BspLightingTests`, docs/lighting.md) decodes them. HL2 observations:
  - `background01` has both lumps, style 0 only, and 528 of 1404 lit faces bumped.
  - `d1_trainstation_01` adds switchable styles 32-37 on 519 faces. The light entities carry the `style` key; 33, 34 and 36 are spawnflags 1, initially dark.
  - Lightmap sides reach 65 (trainstation) and 97 (d2_coast_08 displacements), over the 32 brush cap.
  - Displacement luxels: the face's `LightmapSizeX` runs along base corner edge 0→3 (grid columns) in 300/308 coast_08 and 38/38 canals_01 disps.
    That matches vrad's `CalcLuxelCoords`, with none swapped; the rest differ by rounding.

  Every lit face of trainstation reads with no bounds problem.
- **Brush sides:** vbsp leaves `dispinfo` 0 instead of -1 in maps without displacements (Portal 2 co-op, Revolution); the engine never reads it.

Full pass (`bsp <gameinfo> --scan --no-mounts`: every face's edges/plane/texinfo/dispinfo/original face/primitives in range, every surfedge → edge →
vertex, texinfo → texdata → string table, models → faces, brushes → sides → planes/texinfo, light offsets inside the lump):
| Game | Maps | Faces (with primitives) | BSP / prims stride | LDR / HDR lighting | Failed |
|---|---|---|---|---|---|
| HL2 | 78 | 512,245 (46,591) | v19 2 (no prims), v20 76 / 10 | LDR all, HDR 75 | 0-byte `d2_coast_02` |
| ep2 (+ep1, HL2) | 118 | 880,627 (77,379) | v19 2, v20 116 / 10 | LDR all, HDR 115 | `d2_coast_02`, `ep1_citadel_00_demo` (corrupt lump table) |
| SDK 2013 SP `ep2` | 41 | 368,398 (30,788) | v19 1, v20 40 / 10 | LDR all, HDR 40 | `ep1_citadel_00_demo` |
| Portal | 26 | 172,207 (18,276) | v20 / 10 | both in all | 0 |
| GMod | 2 | 12,382 (718) | v20 / 10 | both | 0 |
| Black Mesa | 110 | 939,773 (85,501) | v20 / 10 | **HDR only** in all | 0 |
| L4D2 | 62 | 529,048 (42,958) | v21 version-first / 10 | HDR only 60, LDR only 1, none 1 | 0 (`c11m3_garage` brushes come from `_l_1.lmp`) |
| Portal 2 | 131 | 453,604 (39,808) | v21 / 10 | HDR only 121, both 8, LDR only 2 | 0 |
| P2CE (Portal 2 maps) | 117 | 362,827 (32,089) | v21 / 10, **every lump LZMA** | HDR only 116, both 1 | 0 |
| INFRA | 49 | 709,205 (94,560) | v22 48 / **16**, v21 1 | HDR only 48, none 1 (`infra_ee_binary`) | 0 |
| Portal Revolution | 46 | 203,971 (20,621) | v25 / **20** | HDR only in all | 0 |

Spot-check OBJs (temp dir, world model only, rendered with `blender -b` and backface culling) of HL2 `background01` and `intro` (v19), L4D2 `c1m1_hotel`,
Portal 2 `sp_a2_laser_intro`, INFRA `infra_c1_m1_office` and Revolution `menu_act2` show intact rooms with floors facing up and ceilings culled.

### Displacements (checked 2026-11-15, `BspDisplacementTests`, CLI `bsp --scan`)
`BspDisplacements` (lumps 26/33/48) and `Tessellate`, following `public/builddisp.cpp` (sdk2013):
- **`ddispinfo_t`** is 176 bytes (lump v0) in every branch, INFRA's v22 included, and 232 in Strata's v1, where `m_iMapFace` widens from ushort+pad to
  uint and the neighbour records grow to 144 bytes (bsp_tool `strata.py` "3f4ifiI2i144B10I"). `CDispVert` (20 bytes) and the ushort tri tags stay v0 everywhere.
- **Grid:** the base face's four surfedge-order corners are rotated so the one nearest `startPosition` comes first (`FindSurfPointStartIndex`).
  Post `i * n + j` lerps along edge 0→1 by `i`, then toward edge 3→2 by `j` (`GenerateDispSurf`), plus `vec * dist`. Quads alternate their diagonal
  by post parity (`GenerateCollisionSurface`), which gives exactly 2 x (2^power)^2 triangles in DISP_TRIS order. Those triangles are clockwise from the base face front
  (100% of 13.7M installed triangles), like brush faces.
- **Orientation check:** boundary posts that coincide with another displacement's boundary on the flat base also coincide after displacement in 96.6-100%
  per game (98.9% Black Mesa, 99.4% INFRA). With rows and columns transposed it falls to 10% on `d2_coast_01`. The misses happen between same-power
  neighbours too, so they're unsewn Hammer edges and not a T-junction artefact.
- **Alpha** (WorldVertexTransition blend) is 0-255 by convention, but Hammer's paint overshoots: `d2_coast_01` has 6782 and 13181. `Tessellate` clamps to 0-1.
- Every installed displacement has power 2-4, every dispinfo ↔ face link is mutual, every base face is a quad, and vertex/triangle ranges tile their lumps in order.

| Game | Maps with disps | Displacements (power 2 / 3 / 4) | Vertices | Triangles | Seams matched |
|---|---|---|---|---|---|
| ep2 (+ep1, HL2) | 109 | 23,925 (16,948 / 6,813 / 164) | 1,022,949 | 1,498,368 | 99.09% |
| SDK 2013 SP `ep2` | 39 | 13,046 (7,984 / 5,029 / 33) | 616,486 | 916,096 | 99.34% |
| Lost Coast (+HL2) | 74 | 12,766 (10,756 / 1,873 / 137) | 460,206 | 654,080 | 98.64% |
| Portal | 2 | 9 (0 / 5 / 4) | 1,561 | 2,688 | 100% |
| GMod | 2 | 126 (4 / 87 / 35) | 17,262 | 29,184 | 100% |
| Black Mesa | 81 | 62,792 (8,107 / 54,628 / 57) | 4,644,016 | 7,280,992 | 98.89% |
| L4D2 | 60 | 16,306 (14,154 / 1,992 / 160) | 561,442 | 789,824 | 98.87% |
| Portal 2 | 35 | 1,327 (979 / 246 / 102) | 73,879 | 115,040 | 96.66% |
| P2CE | 31 | 1,198 (904 / 219 / 75) | 62,014 | 95,360 | 96.63% |
| INFRA | 46 | 13,095 (1,611 / 11,332 / 152) | 1,002,095 | 1,579,872 | 99.38% |
| Portal Revolution (dispinfo v1) | 32 | 6,333 (365 / 5,900 / 68) | 506,677 | 801,696 | 99.59% |

Spot-check OBJs (temp dir, `blender -b` with backface culling) of INFRA `infra_c2_m2_reserve2` and L4D2 `c2m1_highway` show continuous terrain facing up.

## Static and detail props (checked 2026-11-15, `StaticPropTests`, CLI `props --scan`)
`SourceFormats.GameLumps` reads LUMP_GAME_LUMP (35): `int count` + 16-byte `dgamelump_t {int id, ushort flags, ushort version, int fileofs, int filelen}`.
`fileofs` is absolute in the file that holds the lump (the BSP, or a `_l_35.lmp` whose data starts at its header's lumpOffset). In P2CE every
sub-lump is LZMA (flag 1); a compressed sub-lump's stored size runs to the next entry's offset, and the zero-id terminator entry that compressed
directories end with (per gamebspfile.h) bounds the last one. `StaticPropLump` ('sprp') is
`{int dictCount; char[128] names} {int leafCount; leaves} {int propCount; props}`. Leaves are ushort up to v11 and uint in Strata v12/v13. The prop stride
is (bytes left) / propCount and must equal the version's size. Unknown versions keep only the shared 56-byte prefix.
| sprp | Size | Layout after the v4 prefix (offsets) | Seen in |
|---|---|---|---|
| 4 | 56 | prefix: origin 0, angles 12, ushort model 24, ushort firstLeaf 26, ushort leafCount 28, byte solid 30, byte flags 31, int skin 32, fadeMin 36, fadeMax 40, lightingOrigin 44 | HL2/ep2/SDK 2013 v19 maps |
| 5 | 60 | + float forcedFadeScale 56 | HL2, ep1/ep2, Portal |
| 6 | 64 | v5 + ushort min/max DX level 60 | HL2, ep2, Portal, GMod |
| 7 | 68 | v6 + color32 diffuse 64 (from gamebspfile.h, not seen locally) | — |
| 8 | 68 | v5 + byte min/max CPU, min/max GPU level 60, color32 diffuse 64 | L4D2 (3 maps) |
| 9 | 72 | v8 + bool disableX360 68 (padded to 4) | Portal 2, L4D2, P2CE, INFRA |
| 10 | 72 | SDK 2013 MP: v6 + uint flags 64, ushort lightmap res x/y 68 (byte 31 is padding) | SFM v21 TF2 maps (7) |
| 11 | 80 | Black Mesa: v10 + color32 diffuse 72; bytes 76-79 not decoded | Black Mesa (all 110 maps) |
| 13 | 88 | Strata: v9 (disableX360 as int) + uint flagsEx 72 + Vector scale 76 | Portal Revolution |

Field checks over every prop: BMS v11 flags (the uint at 64) union is 0x1DB with 0x100 = `STATIC_PROP_NO_PER_TEXEL_LIGHTING`, colour at 72 is opaque
white in all 102,600 props and lightmap res is 0 in all of them. Revolution v13 has 1,759 non-unit scales and flagsEx bits 0x5. Tinted props: Portal 2 3,070,
INFRA 40,771, L4D2 2,170. `dprp` (detail props) is v4 everywhere: 128-byte model names, 32-byte sprite dict, 52-byte `DetailObjectLump_t`; `dplt`/`dplh`
entries are 5 bytes. Only HL2-branch and L4D2/Portal 2 maps place detail objects (INFRA and Revolution have none).

`Validate`: model index in the dictionary, leaf run inside the leaf list, leaf ids below the LUMP_LEAFS count (`dleaf_t` 56 bytes in v0 and Strata v2, 32 in v1),
finite transforms, |origin| ≤ 32768, solid 0/2/6. An origin outside the world model's bounds counts only when the prop also touches no leaf: ep2
`ep2_outland_03` prop 358 (`props_mining/track_1664_01`, a 1664-unit track) has its origin 208 units outside the world but vbsp found leaves for it.
| Game | Maps | Static props | Detail objects | sprp versions | Failed |
|---|---|---|---|---|---|
| HL2 | 78 | 18,545 | 469,369 | v4 2, v5 1, v6 75 | 0-byte `d2_coast_02` |
| ep2 (+ep1, HL2) | 118 | 34,137 | 644,626 | v4 2, v5 38, v6 78 | `d2_coast_02`, `ep1_citadel_00_demo` (corrupt lump table) |
| SDK 2013 SP `ep2` | 41 | 15,592 | 175,257 | v4 1, v5 37, v6 3 | `ep1_citadel_00_demo` |
| Portal | 26 | 4,681 | 208 | v5 23, v6 3 | 0 |
| GMod | 2 | 183 | 0 | v6 | 0 |
| Black Mesa | 110 | 102,600 | 13,964 | v11 | 0 |
| L4D2 | 62 | 85,785 | 891,116 | v8 3, v9 59 | 0 |
| Portal 2 | 131 | 72,572 | 45,405 | v9 | 0 |
| P2CE (Portal 2 maps) | 117 | 63,157 | 45,405 | v9, LZMA | 0 |
| INFRA | 49 | 162,528 | 0 | v9 (v21 and v22 maps) | 0 |
| Portal Revolution | 46 | 66,691 | 0 | v13, uint leaves | 0 |

## Whole-pipeline coverage (checked 2026-11-15, `CoverageTests`, CLI `coverage`, docs/coverage.md)
Every map of HL2 (79), ep1 (20), ep2 (22), Lost Coast (4), SDK 2013 SP (`sourcetest` 2, `episodic` 20, `ep2` 22, `hl2` none) and INFRA (49)
through every reader plus Base conversion and 30 s of map logic: 0 crashes, and every referenced model, VMT and VTF that exists decodes.
Findings that change outcomes:
- Shipped broken maps: HL2's loose `maps/d2_coast_02.bsp` is 0 bytes (shadows the VPK copy); `ep1_citadel_00_demo.bsp` (HL2 and SDK copies)
  has a corrupt lump table: lump 58 at 1.37 GB in a 36.8 MB file, entity lump of `0xFF` bytes, lump 40 not a zip. Readers must fail per lump.
- A map's pakfile can be unreadable while its other lumps are fine, so mount it in its own try (the pipeline's `pakfile` stage).
- MDL skin tables have spare columns: `boot_001_a.mdl` (INFRA) has 3 skin refs but one mesh using ref 0, and refs 1-2 name VMTs that never
  shipped. Resolve only the skin refs meshes use (`StudioMesh.Material`), for the families the map uses (prop `Skin`, entity `skin`). Taking
  every column reported 1,766 false missing materials in INFRA.
- Animation-only models (`$includemodel` targets such as `combine_soldier_anims.mdl`) have no vertices and ship no VVD/VTX.
- SDK 2013 SP's `episodic`/`ep2` maps are copies of the retail HL2 ones (same entity/triangle/class counts), so only `sourcetest` is SDK-specific.
  This SDK 2013 SP install ships only `bin/portal.fgd` (its `halflife2.fgd` include is gone); SDK 2013 MP's `base.fgd` + `halflife2.fgd`
  give the same class counts, so tests and `scripts/coverage.sh` use those.
- INFRA's compiled maps send numbered `OnProxyRelay1`-`5` inputs to `func_instance_io_proxy` (the FGD lists only `ProxyRelay`), and a few
  INFRA VMTs give texture values ending in `.vmt` (`props_cinematic/glass_break_00*`).

## Consequences for the readers
- **BSP:** v21 is ambiguous. L4D2 swaps `lump_t` to `{version, fileofs, filelen, fourCC}` and Portal 2 doesn't.
  `BspProbe` decides by checking that the entity lump starts with `{`. Lump contents also change per version (faces,
  brushsides, displacements, static props). Lumps must be read by version, not by game.
- **Static props:** sprp versions 4, 5, 6, 8, 9, 10 (SFM), 11, 13 all occur locally. Each has a different `StaticPropLump_t` size and fields.
  Version 11 (Black Mesa) and 13 (Strata) need their own layouts; see "Static and detail props".
- **MDL:** v44-49 occur, and all share the struct sizes; the VTX strip headers are what changes (per file). See "MDL, VVD and VTX" below.
  ep2 alone ships 44-48, so the reader must handle the whole range in one game.
- **VTF:** 7.0-7.5 Valve and 7.6 Strata. sourcepp `vtfpp` decodes all of them; see "VTF and VMT" below.
- **BSP pakfile (lump 40, checked 2026-11-08):** a plain zip whose offsets are relative to the lump start, every entry stored
  (method 0), lump fourCC 0 (never LZMA). Surveyed every loose map in HL2 (78 of 79 have a pakfile), ep2 22, Portal 26, Portal 2 106,
  L4D2 28 (version-first `lump_t`), Portal Revolution 46 (v25), GMod 2, plus all 49 INFRA maps from `pak02_dir.vpk` (185k entries). .NET
  `ZipArchive` reads all of them. Contents: cubemaps `materials/maps/<map>/c<x>_<y>_<z>[.hdr].vtf` + `cubemapdefault.vtf`, cubemap-patched
  VMTs (`patch { include ... }`) and `_wvt_patch.vmt` blend patches; Portal 2 branch maps add `.vhv` per-prop vertex lighting and sometimes
  `.mdl/.vvd/.vtx`. `infra_c1_m1_office`: 9127 entries (288 vtf, 452 vmt). Black Mesa and SDK 2013 have no loose maps to survey.
  CS:GO-era LZMA zip entries (method 14) aren't in any installed game; `ZipArchive` would throw on them.
- **`.vhv`** (`PropVertexLight`): version 2, vertex flags 4, 4-byte BGRA vertices, observed in Portal 2 (294 of 294 props fit in `sp_a2_laser_intro`) and INFRA (`sp_hdr_<prop>.vhv`, 8,386 in `infra_c1_m1_office`). Colour decodes as (2c)^2.2; other vertex sizes are refused, except
  Black Mesa's: vertex flags 2 with 12 bytes in `sp_hdr_<prop>.vhv` (three BGRA colours, one per bump direction) and flags 0x100000 with 16 bytes in `sp_rgbe_<prop>.vhv` (three times BGR + exponent, x 2^(e-128) / 256,
  and an unused fourth). Both files hold the same light: over all 1,810 pairs of `bm_c0a0a` and `bm_c0a0b` their sums are 0.996-1.003 of each other. The finer one is used.
- **Portal 2 `sp_a1_intro1`** (v21, HDR only): 1,080 static props with 1,080 `.vhv`, 75 overlays, no geometry problems (owner's copy, 2026-12-30).
- **Overlays** (`BspOverlay`, lump 45): lump v0, 352 bytes, read in HL2 v20 and INFRA v22 maps. Strata's v1 (356 bytes) is refused.
- **`.phy`** (`PhyFile`): layout from SourceIO. Owner's run 2026-12-30: all 55 in HL2 `d1_canals_01` and all 27 in Portal 2 `sp_a2_laser_intro` read and fit their models (`InstalledMapsReadOverlaysPropLightAndPhy`).
- **Case:** INFRA and GMod ship mixed-case loose files (`resource/BaseActionPauseDialog.res`); engine paths are lowercase, so loose
  lookups on Linux go through a case-folding index. Mount discovery (search-path dirs, VPK names, DLC/update/language/addon dirs) goes
  through `PhysicalPath`: the exact name wins, else the walk matches each missing component below the deepest existing ancestor
  case-insensitively; several matches pick the ordinal-first and warn. Checked 2026-12-29: HL2 mounts identically from a `HALF-LIFE 2`
  base dir. ValvePak still opens numbered archives (`x_000.vpk`) by exact name.
- **VPK:** v1 (Portal 2, L4D2) and v2 (everything else). ValvePak reads both (tested: HL2 v2, L4D2/Portal 2 mount through it).
- **gameinfo:** two dialects.
  - *Sdk2013* lists VPKs explicitly (`hl2_pak.vpk` → `hl2_pak_dir.vpk`), uses `|all_source_engine_paths|` and `custom/*`.
  - *Modern* lists `Game` directories, and the engine mounts each dir's `pak01_dir.vpk`, `pak02_dir.vpk`... implicitly.
    L4D2 lists `update` and the DLC dirs explicitly, but Portal 2 and INFRA list only their own dir and still load
    `update/` and `<mod>_dlcN`. See "Implicit mounts" below.
  - The dialect comes from a `GameProfile` (see Profiles below), not from guessing.
- **SFM:** profile `sfm` (AppId 1840, Modern, Portal2 branch, no implicit mounts). See "Source Filmmaker" below.

## Source Filmmaker (checked 2026-12-15, buildid 489744, `SfmTests`)
Scope: install `SteamLibrary/steamapps/common/SourceFilmmaker` (appmanifest_1840, installdir `SourceFilmmaker`, 16 GB). `sfm.exe` and every mod dir
sit in `game/`, which is the base dir for search paths. Assets only: the 19 `.dmx` files under `tf_movies/elements` and every DMX session or
animation set are out of scope (not read, not validated).
- **gameinfos:** `usermod` (`Source Filmmaker [Beta]`, `ToolsEnvironment Engine "SFM"`), `tf` ("Team Fortress 2"), `tf_movies` ("Team Fortress
  Source"), `hl2` ("HALF-LIFE 2"), `left4dead2_movies` ("Left 4 Dead 2"). **All five say SteamAppId 1840**, so `sfm` matches by AppId;
  without it `left4dead2_movies` would match `l4d2` by title and `tf` would guess Sdk2013 (it lists `|all_source_engine_paths|hl2`).
- **Mount order (usermod):** `usermod`, `tf_movies`, `tf`, `left4dead2_movies`, `hl2`, as listed. The listed `workshop` dir doesn't exist in
  this install (it's optional and skipped). No `pakNN_dir.vpk` or other `.vpk` anywhere under `game/`: everything is loose.
  `tf/gameinfo.txt` gives `tf`, `hl2` (`|all_source_engine_paths|` resolves against `game/`). `platform/` (PLATFORM path, not listed) isn't mounted, as for every game.
- **Implicit rules:** `bin/filesystem_stdio.dll` has `%s/pak%02d_dir.vpk` but no `update`/`_dlc`/language-DLC strings, so the profile sets no
  `Implicit` flags. `bin/engine.dll` has `addons/*.vdf` and `addonlist.txt`, but no installed dir has an `addons/` folder, so addon order is unverified.
- **Steam discovery:** `GameMounter.ContentDirs[1840] = "game/usermod"`. `MountApp(1840)` names the mount `usermod` and adds 5 search paths.

Census (`python3` header probe over every physical file per dir, and the CLI scans over the usermod mount with `--no-mounts`, first match wins):
| Dir | BSP | MDL | VTF |
|---|---|---|---|
| usermod | — | — | 7.5 4 |
| tf_movies | v20 6, v21 4 | v49 57 | 7.2 52, 7.3 105, 7.4 72, 7.5 56 |
| tf | v20 2, v21 69 | v44 105, v45 3, v48 281, v49 5757 | 7.1 133, 7.2 1032, 7.3 2261, 7.4 11079, 7.5 1 |
| left4dead2_movies | — | v49 8 | 7.4 45 |
| hl2 | — | v49 2188 | 7.0 24, 7.1 4159, 7.2 135, 7.3 570, 7.4 78, 7.5 4 |
| **mounted (usermod)** | **81: v20 8, v21 73** | **8385: v44 105, v45 3, v48 281, v49 7996** | **19,643: 7.0 24, 7.1 4218, 7.2 1212, 7.3 2874, 7.4 11250, 7.5 65** |

- **BSP (`bsp --scan`, `props --scan`, `entities --scan`):** 81 maps, 0 failed, 0 with problems. All standard `lump_t`. SFM rebuilt most TF2 maps as **v21 but
  kept TF2 prop lumps**: v21 maps carry sprp v5 (3), v6 (50), v9 (13), **v10/72** (7: `ctf_foundry`, `ctf_gorge`, `koth_lakeside_event`, `pl_cactuscanyon`,
  `pl_upward`, `rd_asteroid`, `sd_doomsday_event`; SDK 2013 MP layout, first local sighting, 147 props with lightmap res set, flags 0x1DB); v20 maps carry v5/v6/v8.
  925,208 faces (107,548 with primitives, prim stride 10), 35,681 displacements (seams 98.95%), 86,929 static props, 654,191 detail objects,
  57,009 entities in 175 classes, 10,509 connections (260 ESC-separated). LDR lighting is empty in 6 maps, HDR in 2.
- **MDL (`mdl --scan`):** 8385 decode, 98 without geometry (animation includes), 11.1M triangles, 0 bad weights/bones. VTX: v44-48 standard strip headers,
  v49 extended (7908). SFM's `hl2/` holds **v49 rebuilds** of HL2 models (`props_c17/oildrum001.mdl` is v44 in retail HL2, v49 here); `tf/` has v44-49 side by side.
- **VTF (scratch decode pass over `materials`, smallest mip, every face):** 19,643 decode, 0 failures. Formats: DXT5 11,806, DXT1 6,872, BGRA8888 570,
  BGR888 327, UV88 31, RGBA16161616F 27, RGB888_BLUESCREEN 5, BGRA8888 HDR 5.
- **Bind pose frame (per file):** all 9 `tf/models/player/*.mdl` (and the 9 `tf_movies/models/player/hwm/*.mdl`) keep VVD vertices **standing along +Y** (heavy: Y 0..88,
  Z -15..12) while the studiohdr hull stands along +Z (0..89). Their sequence 0 ("ref") frame 0 tips them 90° upright, into the hull; the export now applies that
  (MDL section below, `t_d5b42091`). 3615 of SFM's 8385 models tilt this way, nearly all TF2 content.
- **Spot checks:** `export usermod ctf_2fort` → 441,829 triangles, 2378 instances, 385 materials (Blender render: intact, floors up);
  `export usermod models/player/heavy.mdl` → 7,188 triangles, 79 bones, textured; upright since `t_d5b42091` (Blender: Z 0..2.22 m, skinned and `--static`).
  Exports live in `~/SourceExports/sfm` and `~/SourceExports/upright`, outside the repo.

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
| sfm | 1840 (every SFM gameinfo) | Modern | Portal2 |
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
- Root FGDs per install (checked 2026-11-14, `FgdSchema.FindRoots`, the files in `bin/` nothing else includes): INFRA `INFRA.fgd`, Portal 2 `portal2.fgd`,
  SDK 2013 SP `portal.fgd` (it includes `halflife2.fgd`), Portal `portal.fgd`, Black Mesa `bms.fgd`, GMod `garrysmod.fgd`. The current HL2 install has
  no `bin/*.fgd` (the HL2 row above predates that; `FgdTests` skips it), so pass SDK 2013 SP's `halflife2.fgd` with `--fgd`. L4D2 and Revolution
  ship none; P2CE keeps `p2ce/p2ce.fgd` outside `bin/`.
- HL2 maps use classes no SDK 2013 FGD declares (`packs --scan`, 78 maps): `item_ar2_grenade`, `item_box_srounds`/`lrounds`/`mrounds`, `func_train`,
  `multisource`, `info_ladder`, and `info_lighting_relative` (only in `portal.fgd`). ep2 (118 maps) has 8 such classes too.

## Pack coverage baseline (checked 2026-11-14, CLI `packs --scan`, no packs loaded)
Classes are attributed to the FGD that first defines them (the pack layer); "not in FGD" needs a hand-written handler.
| Game | Maps | Entities | Classes | base.fgd | halflife2.fgd | portal/portal2.fgd | game FGD | not in FGD |
|---|---|---|---|---|---|---|---|---|
| INFRA (`INFRA.fgd` chain) | 49 | 76,512 | 161 | 119 | 14 | 1 + 2 | 24 (`INFRA.fgd`) | 1 |
| HL2 (SDK 2013 `halflife2.fgd`) | 78 | 79,099 | 324 | 167 | 149 | | | 8 |
| ep2 (same FGD) | 118 | 136,988 | 375 | 192 | 175 | | | 8 |

`infra_c1_m1_office` alone: 3,919 entities in 81 classes (61 base, 7 halflife2, 1 portal2, 12 INFRA by defining file).

## Pack coverage with SourcePack.Base (checked 2026-11-14, CLI `packs --scan`, `BasePackTests.UnhandledReportShrinksToGameClasses`)
Base handles every class whose layer is `base.fgd` (205 FGD stubs: SDK 2013 SP `base.fgd` unioned with INFRA's Portal 2-branch copy) plus
five engine classes no FGD lists (`func_train`, `multisource`, `info_ladder`, `info_lighting_relative`, `info_overlay_accessor`).
What stays unhandled is game-specific: the HL2 pack's `halflife2.fgd` classes and `item_*` boxes, and INFRA's own classes.
| Game | Maps | Classes | Unhandled before | Unhandled after | Left (layer: classes) |
|---|---|---|---|---|---|
| INFRA (`INFRA.fgd` chain) | 49 | 161 | 161 (76,512 entities) | 39 (5,157) | halflife2 14, portal2 2, INFRA 23 |
| HL2 (SDK 2013 `halflife2.fgd`) | 78 | 324 | 324 (79,099) | 153 (11,133) | halflife2 149, not in FGD 4 (`item_ar2_grenade`, `item_box_*rounds`) |
| HL2 ep2 (+ep1, same FGD) | 118 | 375 | 375 (136,988) | 179 (19,458) | halflife2 175, not in FGD 4 (`item_*`) |
| SDK 2013 SP `ep2` | 41 | 321 | 321 (57,901) | 148 (8,326) | halflife2 148 |
| SDK 2013 SP `episodic` | 19 | 271 | 271 (25,189) | 116 (3,585) | halflife2 116 |
| SDK 2013 SP `sourcetest` | 2 | 121 | 121 (1,656) | 45 (352) | halflife2 45 |

INFRA's `point_viewcontrol` counts as Base-handled (SDK `base.fgd` defines it); `INFRA.fgd` redefines it and the INFRA pack will override.
`info_lighting_relative` is `portal.fgd` in the SDK chain but an engine class, so Base handles it too.

**Inputs maps send that the target class doesn't accept** (the "undeclared inputs" lines of the report; the engine rejects them
with "unhandled input"). Mostly mapper slips kept in shipped maps: commented-out inputs (`//TurnOn`, `//Enable`, `//PlaySound`,
`//Trigger` in HL2/ep2), truncated names (`Tr` on an INFRA logic_timer), inputs sent to the wrong class through a shared name
(INFRA `Lock` to prop_dynamic x37 and logic_relay x4, `Stop`/`StartForward` to path_track x42, `CancelPending` to a func_door,
`Skin` to env_sprite x44; ep2 `Start`/`Stop` to info_target) and NPC inputs on non-NPCs (`SetRelationship`, `StopScripting`).
FGD gaps are rarer: `SetLightingOriginHack` (prop_dynamic, CBaseAnimating), `SetScale` (env_lightglow), `SetColorHDR` (env_fog_controller).

## Entity I/O semantics (checked 2026-11-14 against hl2sdk sdk2013 game/server, `BasePackTests`)
`SourcePacks.Logic.LogicWorld` runs a map's I/O headless with each Base handler's `EntityLogic`. Engine behaviour it reproduces:
- **Event queue** (`CEventQueue`, cbase.cpp): ordered by fire time, ties in insertion order; targets resolve when the event fires (name or
  wildcard, procedural `!activator`/`!caller`/`!self`/`!player`, then classname). A connection's parameter replaces the output's value as a
  string *and drops the extra fire delay*; finite `times` count down per fire.
- **Type conversion** (`variant_t::Convert`): strings → numbers via atoi/atof, number ↔ number, void → empty string only. A void
  output wired to a float input (e.g. `OnTrigger` → `math_counter.Add` with no parameter) is **rejected**, not 0.
- **logic_relay**: without flag 2 a Trigger blocks retriggers until `EnableRefire`, posted to itself at its longest OnTrigger delay + 1 ms.
- **math_counter**: `startvalue` is read with `atoi` (1.9 → 1); OnHitMax/OnHitMin fire once until the value leaves the bound; OutValue fires on every update.
- **logic_timer**: minimum interval 0.01 s; Spawn with StartDisabled 0 schedules the first fire one interval after map start.
- **trigger_multiple**: Touch runs every frame, so OnTrigger repeats every `wait` (0 → 0.2) while something stays inside; trigger_once
  removes itself 0.1 s after firing. `Disable` ends every touch (OnEndTouch/OnEndTouchAll fire), `Enable` restarts touches for whoever is inside.
- **func_door**: travel = |movedir · (brush OBB size − 2)| − lip (`BspModels`, lump 14); `SetSpeed` only affects the next move; OnOpen/OnClose
  fire with the door as activator, OnFullyClosed with the last user; `wait` −1 or flag 32 means no auto-return.
- **Bind pose vs shown pose**: entities show sequence 0, which can turn the model about Z without tilting it. INFRA's `props_door/*_anim.mdl` do (seen through their `.phy`, which didn't fit
  the stored vertices). Owner's run 2026-12-30 (`InstalledEntityModelsFitTheirCollisionOncePosed`), models whose collision fits as stored → posed: INFRA office 29 → 48 of 50,
  Portal 2 `sp_a1_intro1` 14 → 20 of 24, HL2 `d1_trainstation_02` 28 → 30 of 31. Of the 7 left, only INFRA's `button_003` fits slightly worse posed (39% → 47% off). Static props have no sequence and use the stored pose.
- **prop_door_rotating**: the Open and Close *inputs* fire OnOpen/OnClose twice (once in `InputOpen`, once in `DoorOpen`); auto-close at returndelay + 0.1 s.
- **func_movelinear**: `SetSpeed` re-plans a move in progress toward its destination (INFRA's helicopter accelerates this way through a math_counter).
- Real chains in tests: INFRA `infra_c8_m6_business` alarm (trigger → 3 s timer → relay → func_door; disarm relay → timer off, door closes 2 s later)
  and `infra_c10_m3_roof` helicopter (relay → 0.1 s timer → counter → movelinear SetSpeed, fully open after 750 units).
- `BspModels` (lump 14): dmodel_t is 48 bytes in every map of HL2/ep2 (v19-20), Portal, Black Mesa, GMod (v20), Portal 2, L4D2, P2CE (v21),
  INFRA (v21-22) and Portal Revolution (v25): 740 maps read, the only failure is HL2's 0-byte `d2_coast_02`.

## Entity lump (checked 2026-11-14, `EntityTests`, CLI `entities --scan`)
`SourceEntities.EntityLump` parses lump 0 with the engine's tokenizer (mapentities_shared.cpp `MapEntity_ParseToken`: chars <= `' '` are
whitespace, `//` comments, quoted strings without escapes, `{}()'` are single-char tokens, values truncated at 2047 chars), keeping keyvalues
in order with duplicates. `IoGraph` resolves targets like `CEventQueue::ServiceEvents` (alliedmodders/hl2sdk sdk2013 + portal2 `cbase.cpp`, `entitylist.cpp`,
`baseentity.cpp`).
| Game (every map it mounts) | Maps | Entities | Classes | Connections | Separator | Lump storage |
|---|---|---|---|---|---|---|
| HL2 | 78 (+ 0-byte `d2_coast_02`) | 79,099 | 324 | 27,044 | comma | plain |
| ep2 (with ep1 + HL2) | 118 (+ 2 bad) | 136,988 | 375 | 53,585 | comma | 20 `_l_0.lmp` lump files in `ep1_pak`/`ep2_pak` |
| Portal | 26 | 10,761 | 121 | 6,079 | comma | 3 lump files |
| HL2 RTX | 10 | 13,189 | 193 | 2,872 | comma | 10 lump files |
| GMod | 2 | 1,444 | 35 | 28 | comma | plain (+ 3 loose `.lmp` for maps it doesn't ship) |
| Black Mesa | 110 | 185,630 | 356 | 51,079 | **ESC** (v20 BSPs) | plain; `bm_c2a2c` isn't valid UTF-8 (a `¨` byte), so it decodes as Latin-1 |
| Portal 2 | 131 | 82,099 | 219 | 80,219 | ESC | plain |
| L4D2 | 62 | 70,250 | 231 | 21,649 | ESC, except `credits`/`tutorial_standards(_vs)` (comma) | version-first `lump_t`; 57 maps use `update/maps/<map>_l_0.lmp` |
| P2CE | 117 | 68,172 | 200 | 68,302 | ESC | **LZMA-compressed lump 0 in every map** |
| Portal Revolution | 46 | 32,196 | 158 | 19,319 | ESC | plain (v25) |
| INFRA | 49 | 76,512 | 161 | 39,618 | ESC | plain (v22, one v21) |

- **Separator per value, not per game:** the Portal 2-branch engine uses ESC (0x1B) when the value contains one, else comma, so L4D2 and
  Black Mesa mix both. The separator says nothing about the BSP version.
- **LZMA lumps (P2CE):** a lump with a non-zero `fourCC` (the uncompressed size) holds Valve's `lzma_header_t` (`LZMA`, actualSize,
  lzmaSize, 5 property bytes, 17 bytes) and a raw LZMA stream. `SourceFormats.BspLumps.Read` undoes it with SharpCompress (NuGet, MIT).
  P2CE's `portal2/portal2` copies of the Portal 2 maps are recompressed, with identical entities (`sp_a2_laser_intro`: 376 entities, 319 connections).
- **Lump files:** engines format `%s_l_%d.lmp` (strings in HL2/GMod `engine.so`, Portal 2/INFRA/P2CE `engine.dll`). Header
  `lumpfileheader_t` = {lumpOffset 20, lumpID, version, lumpLength, mapRevision}, standard order even on L4D2. `BspLumps.ReadLumpFile` scans
  `_l_0` .. `_l_127` and takes the one whose lumpID matches. L4D2 also ships `_s_0` (scavenge, 20 maps) and `_h_0` (survival/holdout, 44 maps)
  entity lumps, plus `c11m3_garage_l_1.lmp` for lump 18 (brushes). Their `mapRevision` often doesn't match the BSP (placeholders 1234, 0, 1),
  so revisions aren't checked. Engine source for the lookup isn't public; mode tags are from Tsuey/L4D2-BSP-Lump-Editing.
- **Broken shipped files:** ep1 `ep1_c17_00_l_0.lmp` is one byte (the NUL) shorter than its `lumpLength`; ep1 `ep1_citadel_01_l_0.lmp`'s
  `lumpLength` is 23 bytes short, cutting the last entity's `hammerid` and `}`. The engine's `CEntityMapData::GetNextKey` only warns at EOF and still
  spawns the entity, so the parser warns and keeps it. `episodic/maps/ep1_citadel_00_demo.bsp` has a corrupt lump table (lump 0 points at
  binary data, lumps 55-60 have garbage offsets) and doesn't parse.
- **Disabled outputs:** mappers disable a connection by renaming its key (`_OnTrigger`, `//OnPass`, empty key; HL2, ep2, Portal 2, L4D2).
  The engine finds no datamap output with that name, so keys that don't start with a letter aren't outputs. Off-shape values under
  `On*`/`Out*` keys (ep1 `rot_spinners,color,1`) parse with the engine's defaults (empty input = `Use`, times 0 = always) and a warning.
- **Output names that aren't On*/Out*:** `Position`, `Velocity`, `PlayerOn/Off`, `Pressed*`/`Unpressed*` (game_ui), HL2 `SpawnAlly0..3`,
  `SpawnMedicAlly`, L4D2 `UseStart`, `Finale*`, BMS `CrystalKilled`: all declared as outputs in the shipped FGDs. BMS has one stray
  connection-shaped `wd` key.
- **Procedural targets** (`FStrEq` is case-insensitive, so `!Activator` works): base `!activator`, `!caller`, `!self`, `!player`, `!pvsplayer`,
  `!picker`. The Portal 2-branch `server.dll`s (Portal 2, INFRA, P2CE, Revolution) also contain `player_blue`/`player_orange` (Portal 2 co-op: 1,143
  connections), `speechtarget`, `friend`, `enemy`; L4D2's has the eight survivor names (`!francis`, `!zoey` ... 45 connections). Black Mesa's
  `!npc_human_grunt`/`_commander`/`_medic` (6) aren't known names.
- **Wildcards:** `EntityNamesMatch` compares case-insensitively and succeeds once the query reaches a `*` (only the prefix counts; `*` alone
  matches unnamed entities too). INFRA has 226 wildcard targets, all resolving; HL2 101, Portal 2 269, L4D2 169, BMS 426; Revolution none.
- **Classname fallback:** when no targetname matches, the event queue retries the target as a classname (ep2 80, Portal 2 33, L4D2 20
  connections). `player` targets exist only at runtime.
- **Unresolved** (no entity in the map carries the name): INFRA 612, Portal 2 3,872 (instance leftovers like `InstanceAuto10-*`, `@entry_door`
  in maps without one), P2CE 3,650, L4D2 946, BMS 2,467, HL2 543. `entities <gameinfo> <map>` lists them per map.

## Implicit mounts (checked 2026-11-08, `ImplicitMountTests`)
Decoded from the installed binaries (rizin + rz-ghidra on `bin/filesystem_stdio.dll` / `engine.dll`) and alliedmodders/hl2sdk
`public/filesystem_init.cpp` (branches portal2, l4d2, sdk2013). `GameProfile.Implicit` + `ContentName` turn them on per game.
- **Portal 2 / INFRA `CBaseFileSystem::AddSearchPath`:** for a GAME/MOD/PLATFORM path whose name contains a hardcoded content name
  (`"portal2"`, `"infra"`), the filesystem first adds `../xlsppatch` (Xbox, ignored), then `../update`, then for GAME/MOD the DLC dirs
  `../<content>_dlcN`, probing N = 1..99 and stopping at the first missing dir or one holding `dlc_disabled.txt`, mounted **highest N first**,
  then the path itself. Every dir mounts `pakNN_dir.vpk` for NN = 01.. up to the first gap. A path that's already mounted is skipped,
  so the first position wins (the resolver dedupes the same way). Portal 2's copy also has `<content>_dlcN_<language>` for language dirs;
  INFRA's doesn't. INFRA's adds `update/` without its paks and has an extra `COMPAT:` path ID (`infra/compatibility/%s/`, `pakxv_%s.vpk`),
  which isn't handled.
- **Language (filesystem_init.cpp):** Modern branches add `<dir>_<language>` just above every `game` dir. That language path goes through
  the same AddSearchPath, so for INFRA german the order is `infra_dlc1` > `infra_german` > `infra`. Sdk2013 instead copies any path
  containing `_english` with `_<language>` above it (`hl2_sound_vo_english.vpk` → `hl2_sound_vo_french.vpk`). `MountOptions.Language`
  (CLI `--language`) picks it; the default is english, which adds nothing.
- **VPKs before loose dirs:** on the L4D/AS/Portal 2 branch every VPK is searched before any loose dir (VDC Gameinfo.txt load order; pak
  files go through `AddVPKFile`). The resolver applies that to `Branch == Portal2` Modern profiles. Strata keeps the listed order.
- **L4D2 addons (`engine.dll` FileSystem_UpdateAddonSearchPaths):** `left4dead2/addons/*.vpk` and `addons/workshop/*.vpk`, minus entries
  set to `"0"` in `addonlist.txt`, mount above all game content. Unverified: the order between addons (the resolver uses alphabetical, loose
  before workshop). `MountOptions.Addons` (CLI `--no-addons`) turns this off. Tools like Hammer don't load addons. L4D2's
  `filesystem_stdio.dll` has no update/DLC strings: its gameinfo lists them.
- **Strata (P2CE, Revolution):** `bin/win64/filesystem_stdio.dll` has none of these strings, so they get no implicit update/DLC/addons.

Probe output (`probe <gameinfo>`, loose dirs and paks; full paths trimmed):
```
Portal 2 (portal2):  update/pak01_dir.vpk, portal2_dlc2/pak01_dir.vpk, portal2_dlc1/pak01_dir.vpk, portal2/pak01_dir.vpk,
                     update, portal2_dlc2, portal2_dlc1, portal2          maps: 119 portal2, 10 portal2_dlc1, 2 portal2_dlc2
INFRA --language german: infra_dlc1/pak01, infra_german/pak01, infra/pak01, infra/pak02, infra_dlc1, infra_german, infra
L4D2:                update/pak01, left4dead2_dlc3..1/pak01, left4dead2/pak01, update, left4dead2_dlc3..1, left4dead2, hl2
```
- Portal 2 overrides seen: `scripts/vscripts/choreo/glados.nut` is in both `portal2/` and `update/`, and update wins. The DLC maps
  (`mp_coop_paint_conversion` from dlc1, `puzzlemaker/newchamber` from dlc2) resolve only through the implicit DLC dirs.
- Portal 2's `portal2_<language>` and `portal2_dlc1_<language>` dirs are empty in this install, so the language-DLC variant can't be
  checked against real content.

## Cross-game mounts (checked 2026-11-08, `CrossGameMountTests`)
`MountConfig` + `GameMounter` (docs/mount-config.md) mount other installed apps below a game, found through Steam's libraries.
- Linux: `~/.steam/steam` is a symlink to `~/.local/share/Steam`; its `libraryfolders.vdf` lists that root and `/mnt/steamdrive/SteamLibrary`.
- AppIds 220, 340, 380 and 420 all have their own `appmanifest_*.acf` with `installdir` "Half-Life 2": the episodes and Lost Coast share
  the HL2 install, so an AppId needs a content-dir table (`hl2`, `lostcoast`, `episodic`, `ep2`) on top of `FindApp`.
  Inside that install the `hl2`, `hl2_complete` and `lostcoast` gameinfos all say SteamAppId 220.
- **Mods in `steamapps/sourcemods`** have neither engine nor base game beside them. `EngineRoots` looks for their search paths beside the mod, then in the install of their `SteamAppId`, Source SDK Base 2013 SP and MP, and
  Half-Life 2 (by manifest, else by folder name in the mod's own library). If Half-Life 2 still isn't mounted, because the mod doesn't list it, it is added at the end; if it isn't installed, a note says so. Seen: Half-Life 2 Alone
  (243730; lists `hl2`, `episodic`, `ep2`, and its own `vpk/portal`, `vpk/lostcoast`).
- No installed gameinfo uses `|appid_N|`-style tokens; only `|gameinfo_path|` and `|all_source_engine_paths|` appear.
- GMod ships `cfg/mount.cfg` (root `"mountcfg"`, only commented examples) and `cfg/mountdepots.txt` (root `"gamedepotsystem"`:
  `hl2`, `cstrike`, `tf` set to `1`). Single backslashes in mount.cfg paths parse as-is with ValveKeyValue.
- Portal 2 + config `hl2`/`ep2`: HL2 adds 6 search paths (5 VPKs + `hl2/`). Ep2's gameinfo re-lists the HL2 VPKs, which stay at
  HL2's position, so ep2 adds 4 (`ep2_pak`, `episodic/ep1_pak`, `ep2/`, `episodic/`). `maps/d1_trainstation_01.bsp` then resolves from `Half-Life 2/hl2`.

## VTF and VMT (checked 2026-11-08, `VtfTests`, `VmtTests`)
`SourceFormats.Textures.VtfTexture` wraps sourcepp `vtfpp` (NuGet `sourcepp` 2026.11.1, MIT; managed `sourcepp.dll` + native
`sourcepp_vtfppc` and `sourcepp_sourceppc` under `runtimes/{win-x64,linux-x64,osx-arm64}/native`).
- **Native runtime:** loads on linux-x64 (CachyOS, glibc 2.44; the `.so` needs **GLIBC_2.43** and libstdc++, RUNPATH `$ORIGIN`).
  win-x64 loads and decodes under Wine 11.21 (self-contained `dotnet publish -r win-x64`). It imports MSVCP140, MSVCP140_ATOMIC_WAIT and
  VCRUNTIME140(_1), so real Windows needs the VC++ 2015-2022 redistributable (unverified on real Windows). (Since 2026-12-30 `ManagedVtf` stands in for DXT1/3/5 and 8-bit formats when the native library doesn't load.) Earlier note: no managed fallback decoder
  was written since every installed VTF decodes. `VtfTexture.NativeAvailable` reports whether the library loads.
- **Crash hazard:** vtfpp's `BufferStream` throws `std::overflow_error` on short reads and the C API doesn't catch it, so a truncated VTF
  aborts the whole process (would take FrooxEngine down). Its AXC length getter is also off by one at the end of the resource, and
  `getImageDataRaw` slices the image resource without a bounds check. `VtfTexture.Load` mirrors vtfpp's header reads in C# first
  (header/resource table/thumbnail/AXC lengths) and checks the image resource against `ImageFormatDetails.GetDataLength` after
  opening. `TruncatedFilesThrowInsteadOfCrashing` cuts real 7.0/7.2/7.4/7.6 files at ~360 lengths each.
- **Full decode pass** (every VTF the game mounts, smallest mip, every face):

  | Game | VTFs | Versions |
  |---|---|---|
  | HL2 | 5232 | 7.0 40, 7.1 4217, 7.2 197, 7.3 515, 7.4 261, 7.5 2 |
  | Portal 2 | 3771 | 7.1 218, 7.2 109, 7.3 287, 7.4 203, 7.5 2954 |
  | P2CE | 4576 | 7.1 379, 7.2 406, 7.3 113, 7.4 91, 7.5 257, 7.6 3330 |
  | INFRA | 7612 | 7.1 53, 7.2 6635, 7.3 21, 7.4 323, 7.5 580 |

  Formats seen: DXT1/3/5, BGR888, BGRA8888, BGRX8888, RGBA8888, ABGR8888, RGB888, BGRA5551, UV88, I8, IA88, RGBA16161616F, and
  STRATA_BC7 (P2CE, e.g. a 1440x1080 single-mip `console/portal2_product_2.vtf`). All 3330 P2CE 7.6 files carry an AXC resource with zstd (method 93) compressed image data.
- **Cubemaps:** HL2's 7.4 map cubemaps have **7 faces** (6 + spheremap); Portal 2/INFRA 7.5 ones have 6. `.hdr.vtf` map cubemaps are
  RGBA16161616F with junk in alpha (NaN/inf halfs), so use RGB only. vtfpp treats BGRA8888/RGBA16161616 in a `.hdr.vtf` as
  HDR-compressed only when told (`Load(stream, path)` sets it from the name).
- **VMT text:** ValveKeyValue throws on 7 shipped VMTs: 6 use `/* ... */` (HL2 `headcrabsheet`, Portal 2/P2CE `ball_catcher_sheet` and
  `combine_ball_launcher`, INFRA `minitrack`), which engine KeyValues doesn't treat as a comment (only `//`), and one is unclosed. So `Materials.KeyValuesText` tokenizes like `KeyValues::ReadToken`: no escapes (paths keep `\`), `[$COND]` suffixes,
  unquoted `[1 1 1]` values, unclosed blocks tolerated (HL2 `tank_glass001_dx60.vmt`).
- **Fallback blocks seen:** shader-named `<Shader>_DX9`, `<Shader>_HDR_DX9` (any case), `_DX8`, `_NoBump_DX8`, `_DX6/7/60/80/81/90`
  (HL2 has all; INFRA none); conditional `<dx90`, `>=dx90`, `>=dx90_20b`, `<dx90_20b`, `GPU>=1`, `GPU<1`, `GPU<2`, `hdr` (Portal 2/P2CE
  110+). Parameter conditions `cond?$param` in every game, HL2 included: `360`, `srgb`, `!srgb`, `lowfill`, `gameconsole`, `sonyps3`,
  `srgb_pc`, `gpu<N`, `gpu>=N`. The default `MaterialOptions` is a DX9 PC client (dxlevel 95, HDR, gpu_level 3, sRGB): it merges
  conditional blocks, then `<Shader>_DX9`, then `<Shader>_HDR_DX9`.
- **Patch:** Portal 2 43, P2CE 43, INFRA 64 patch VMTs in the game content (plus every map's cubemap patches). `replace` reaches into
  fallback blocks: HL2 `d1_trainstation_01` cubemap patches replace `$envmap` inside `LightmappedGeneric_DX9`. HDR clients load
  `<envmap>.hdr.vtf` first. Patches with an include the game doesn't ship: Portal 2/P2CE `urban_trees_branches02_dry.vmt`,
  INFRA `leaves_bushes.vmt` (one each).
- **Texture resolution** (`$basetexture` found / materials that set one): HL2 4902/4918, Portal 2 3360/3384, P2CE 4217/4270,
  INFRA 6829/6904. The misses name textures the game doesn't ship (Portal 2's TF2 store icons, INFRA's unused `skin1` vehicle variants).

## MDL, VVD and VTX (checked 2026-11-14, `ModelTests`, CLI `mdl --scan`)
`SourceFormats.Models`: `StudioModel` (MDL v44-49), `VvdFile` (IDSV v4), `VtxFile` (v7), combined by `SourceModel` into indexed
triangle lists per bodypart/model/mesh. C# only (sourcepp has no MDL bindings); layouts from `public/studio.h` and `optimize.h`.
- **Full decode pass** (`mdl <gameinfo> --scan`, every .mdl the game mounts, no cross-game mounts): every index in range, every
  vertex weight sum within 0.01 of 1, every bone index valid, every bone parent earlier in the list, flex vertex indices inside their mesh.

  | Game | MDLs | Versions | No geometry | Triangles |
  |---|---|---|---|---|
  | HL2 | 2209 | 44 2114, 45 6, 46 9, 47 2, 48 78 | 38 | 1.77M |
  | ep2 (with ep1 + HL2) | 3142 | 44 2803, 45 87, 46 23, 47 132, 48 97 | 51 | 3.94M |
  | Portal | 2407 | 44-48 | 39 | 2.37M |
  | SDK 2013 SP | 2201 | 44-48 | 38 | 1.75M |
  | GMod | 4078 | 44-48 | 63 | 3.40M |
  | Black Mesa | 16480 | 44 2815, 45 6, 46 8, 47 3, **48 13620**, 49 27 | 75 | 67.0M |
  | Portal 2 | 2186 | 49 | 9 | 7.06M |
  | L4D2 | 5547 | 44 158, 45 2, 48 96, 49 5291 | 44 | 10.8M |
  | INFRA | 4339 | 48 275, 49 4064 | 1 | 6.97M |
  | P2CE | 2241 | 44 6, 46 1, 48 13, 49 2221 | 9 | 7.21M |
  | Portal Revolution | 2630 | 44 86, 49 2544 | 5 | 6.03M |

  "No geometry" = `$includemodel` animation files (`*_animations.mdl`, `*_anims.mdl`, gestures) with no VVD/VTX.
- **Struct sizes are the same for v44-49:** studiohdr 408, bone 216, bodypart 16, model 148, mesh 116, texture 64, attachment 92,
  flex 60, seqdesc 212, animdesc 100. studiohdr2 (offset 400) is present in every v45+ file and in some v44 ones; its `sznameindex` is relative to studiohdr2.
- **VTX strip headers grew on the Portal 2 branch without a version bump:** strip group 25 → 33 bytes and strip 27 → 35
  (`numTopologyIndices`, `topologyOffset`). It's per file, not per MDL version: L4D2 has 69 v49 models with the old 25-byte layout
  (e.g. `survivors/survivor_biker`). `VtxFile.Load` tries the layout suggested by the MDL version, then the other, and keeps the one
  whose strips tile their strip groups.
- **Strip flags:** every installed strip is `STRIP_IS_TRILIST` (1) except v49 `hybridphysx/*` models in L4D2 (271 strips) and Black Mesa,
  plus Portal 2's `effects/urban_puddle_model02a`, which have flags 0 and index counts divisible by 3: they're triangle lists. No file uses tristrips.
  On v49, 0x02/0x04 mean sub-d quad lists (skipped), not tristrips.
- **Winding:** VTX triangles are clockwise seen from the front (D3D): on every game >98% of triangles disagree with the right-hand rule
  against the vertex normals. The OBJ writer reverses them; the Resonite converter must do the same together with its handedness flip.
- **LODs:** VVD fixups (`lod >= n` ranges) build one LOD0 array, and every VTX LOD indexes it through `origMeshVertID`
  (`mstudio_meshvertexdata_t::GetModelVertexIndex`), so `BuildGeometry(lod)` reuses the same vertices.
- **Quirks in shipped files:** some sequences have an empty label (HL2 `props_debris/walldestroyed*`). Some sequences reference an
  animdesc past `numlocalanim` without `$includemodel`s (GMod `props_animated_breakable/smokestack` "fall", Black Mesa `props_lab/*_door`
  "ragdoll", L4D2 `c5m3_overpass_explosion/*`), so animation import must range-check. Black Mesa ships a 0-byte
  `props_xen/interloper/c4a3b1_cavity_ribs009.mdl`, zero-filled VTXs (`qe_grunt_tank_door_gib15`), a `.dx90.vtx` with a stale checksum where the
  `.dx80.vtx` matches (3 models at the 2026-10 scan), and `humans/guard_anims.vvd` with a stale checksum. `SourceModel.Load(fs, path)` skips mismatched or
  unreadable companions with a warning and tries the next VTX suffix (`.dx90.vtx`, `.vtx`, `.dx80.vtx`, `.sw.vtx`).
  **Asset drift (2026-12-15, buildid 26768221, `bms_models_dir.vpk` dated 2026-11-17):** `props_xen/instances/bm_c4a2c/water_cave_basalt009`
  now ships a matching `.dx90.vtx` (checksum `9c2b21f9`, 41,577 verts, 33,277 tris), so it no longer exercises the fallback. The loader didn't
  change; the fallback is tested with checksum-flipped copies of HL2 `oildrum001` in memory (`ModelTests.FallsBackPastStaleOrUnreadableVtx`),
  and the Black Mesa model is a smoke test that doesn't pin the suffix. Don't pin shipped corruption in tests.
- **Animation data (2026-12-27, `AnimationTests`, CLI `anim --scan`; details and census in [animation.md](animation.md)):** animdesc and seqdesc
  are 100/212 bytes on every branch. RLE/raw tracks, sections and external `.ani` blocks decode on all 11 installs; HL2, ep2, Portal, SDK 2013 SP,
  GMod, Black Mesa and INFRA decode 100%. **`STUDIO_FRAMEANIM` (animdesc flag 0x40, frame-major `mstudio_frame_anim_t`) is per file**: 76% of L4D2's
  animations, 14% of Portal 2's/P2CE's, 3% of Revolution's and 24% of SFM's, none in the other games; it isn't decoded yet.
  Sequence animation indices are local to the sequence's own model (includes resolve by name like `studio_virtualmodel.cpp`).
  External track reads stay inside each block's `[DataStart, DataEnd)` range, including raw payloads, RLE and linked tracks;
  `AnimationTests.SamplesAnIncludedSequenceFromAnAniBlock` checks the bounded reader against HL2's installed `alyx_animations` (v44–48 branch).
- **Bind pose frame is per file (2026-12-27, `ModelOrientation`, `SfmTests.Tf2PlayerBindPoseStandsAlongY`, `GltfExportTests.BindPoseIsPosedOnlyWhenSequenceZeroTiltsIt`):**
  the engine draws an animating model in its sequence's pose, never the raw bind pose, and some files store a bind pose that isn't Z-up. Measure: rigid move of
  bone 0 from bind to virtual sequence 0 frame 0 (what CBaseAnimating/hlmv show by default), and the angle it tips +Z. Tilts are **bimodal** (24,524 files < 1°,
  4764 at 80-100°, 40 > 100°, only 10 between 30° and 60°), so 45° separates them. Check: the tipped vertex box vs studiohdr `hull_min/max`.

  | Game | Models | Tilt > 45° | Tipped box = hull (±10%) | Tipped box closer to hull | Bind box closer or tie | Seq 0 not sampleable |
  |---|---|---|---|---|---|---|
  | SFM (usermod) | 8385 | 3615 | 1591 | 1969 | 10 | 19 |
  | HL2 | 2209 | 19 | 15 | 3 | 1 | 5 |
  | ep2 | 3142 | 280 | 243 | 36 | 1 | 5 |
  | GMod | 4078 | 27 | 20 | 6 | 1 | 11 |
  | L4D2 | 5547 | 379 | 113 | 262 | 4 | 268 |
  | Portal 2 | 2186 | 515 | 338 | 168 | 4 | 62 |
  | INFRA | 4339 | 2 | 1 | 1 | 0 | 1 |

  SFM's tilted files are TF2 content compiled from Maya Y-up references: `player/items` 1545, `workshop/player` 1314, `weapons/c_models` 241, the 9 players
  (heavy: VVD Y 0..88, Z -15..12; "ref" tips it 90° to Z 0..89, the hull's top) and `player/hwm`. Elsewhere it's props/gibs/viewmodels (HL2 `props_combine/combine_tptimer`,
  `props_junk/cardboard_box*_gib01`, `manhack`). HL2 characters tilt less: Alyx 0°, zombies 11-25°, headcrab 35° (sequence 0 only turns or leans them).
  Bind-closer files are animated set pieces (`breen_arm`, L4D2 `boomer`, `hybridphysx/*_destruction`) whose sequence 0 moves them anyway.
  "Not sampleable" = delta or `STUDIO_FRAMEANIM` sequence 0 (L4D2 mostly); those keep the bind pose. The glTF export applies the move when the tilt is > 45°
  (models and model entities; static props stay bind-posed, unverified against `CStaticProp`); `--bind-pose` turns it off. Untilted files are unchanged
  (Alyx exports byte-identical with and without it).
- **Not decoded yet:** frame-major animations, flex rules, hitboxes, eyeballs, IK, bone controllers, PHY. Sequences, animdesc headers, events,
  pose parameters and include models are read.

## Sounds (written 2026-12-30, `SoundTests`)

`SoundWave` and `SoundScripts` are checked against made-up files and, for MS-ADPCM and MP3, against ffmpeg's decoding (ADPCM identical, MP3 within one 16-bit step).
`InstalledMapsHaveTheirSounds` covers HL2, Portal 2 and INFRA but hasn't run on the installed games yet; it prints missing names and unread formats.

- Files: RIFF PCM 8/16/24/32, float, MS-ADPCM, and MP3 (NLayer, NuGet, MIT). Loop point: `smpl` first, else the first `cue `. Consoles' XMA isn't read.
- `scripts/game_sounds_manifest.txt` and `scripts/soundscapes_manifest.txt` list the script files; `maps/<map>_level_sounds.txt` and `scripts/soundscapes_<map>.txt` are the map's own.
  The first definition of a name wins. Keys: `wave`/`rndwave`, `volume`, `pitch`, `soundlevel` or `attenuation`, each a number, a `low,high` range or a constant.
  Operator stacks (Portal 2 and later) are ignored.
- Leading characters in wave names (`)`, `*`, `#`, `^` ...) are mixer hints (soundchars.h) and are dropped. Names ending in `.Null` and `common/null.wav` are silence.
- The distance formula in `MapLogic.Reach` uses the engine's snd_* defaults as known from the console; the mixer isn't part of the SDK.

## Choreographed scenes (written 2026-12-30, `SceneTests`)

`ChoreoScene` reads text `.vcd` files (Black Mesa ships these) and version 2 `scenes/scenes.image` with version 4 "bvcd" data (what SDK 2013 reads). Portal 2's and L4D2's images may be
newer versions; those are refused with a message, not misread. `InstalledMapsHaveTheirScenes` covers Black Mesa and HL2 and hasn't run on the installed games yet.

## Eyes and shaders (2026-12-30)

- **Eyes**: `mstudioeyeball_t` (172 bytes, from the submodel's offset 100/104; its name index is 0 in Alyx, so names aren't read). Shaders `eyes` and `eyerefract` project `$iris` from the front:
  u = 0.5 - scale * dot(right, p - origin), v the same with up, the eye turned `zoffset` to its side. `eyes` lays it over `$basetexture` by its alpha; `eyerefract`'s iris texture includes the white and is
  drawn at half size around the middle (`eye_refract_ps2x.fxc`). `EyeProjection` makes that the texture coordinates, `GltfEyes` draws one texture. The projection's formula is from memory (studiorender isn't
  public); Alyx's eyes came out centred, upright and the right size with it, with a made-up iris texture. Black Mesa's own eye shaders, if any, show up in the coverage list as `shader`.
- **Compiled shaders** (`shaders/fxc/*.vcs`; the owner's HL2 folder: 557 files): all 126 fxc shaders have their source in SDK 2013's `stdshaders`, so read that instead; the other 104 are older ones for
  cards before DirectX 9. Resonite can't run any of them.
