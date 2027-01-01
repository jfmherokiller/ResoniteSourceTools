# Baked BSP lighting in glTF exports

Prototype from card `t_d298e8b9` (2026-12-29). `export --lighting none|vertex|atlas` (`GltfExportOptions.Lighting`) bakes vrad's lightmaps
into map exports. The default is `none`, which writes the same PBR-only output as before: no `COLOR_0` and no `KHR_materials_unlit`
(`BspLightingTests.DefaultExportHasNoVertexColoursOrUnlitMaterials`). HL2 background01 and d2_coast_08 default exports are byte-identical to
ones from the pre-lighting commit 4407de2. Never commit or share the exports or renders (game content).

## What is read (SourceFormats `BspLightmaps`)
- **Lump pair:** `BspGeometry.LitFaces(hdr)` picks what a client loads: FACES_HDR + LIGHTING_HDR when HDR is on and the lump exists, else
  LUMP_FACES + LIGHTING, else HDR again (Portal 2-branch, INFRA and Black Mesa maps are HDR-only). The default is HDR; `--ldr` picks the LDR lump.
- **Samples:** ColorRGBExp32 → linear `c * 2^exp / 255` (mathlib `TexLightToLinear`). Per style there are (w+1)(h+1) samples at `lightofs`,
  and `SURF_BUMPLIGHT` faces add three bump-basis blocks after each style. Only the first (unbumped) block is used.
- **Bounds:** sizes outside 0..512 luxels, or `lightofs + styles × block` past the lump end (computed in 64 bits), return a problem string and no
  lightmap, never an exception. The exporter then writes white and records a warning. Faces with `lightofs` -1 or no styles are unlit (white).
- **Styles** (`--light-styles`):
  - `initial` (default) is the map-start state: style 0, the pattern styles 1-31, and switchable styles 32+ unless every light entity carrying
    that `style` key has spawnflags 1 ("initially dark"). vrad writes the `style` key on named lights.
  - `static` is style 0 only.
  - `all` sums every stored style at full brightness.

  Patterns and runtime switching aren't animated.
- **Brush faces:** luxel = `dot(lightmapVecs, p) + offset - LightmapTextureMinsInLuxels`; sample centres sit at integer luxels.
- **Displacements:** vrad spans the base face's luxels over the disp grid (builddisp.cpp `CalcLuxelCoords` / `CalcDispSurfCoords`). Post
  (row i, column j) gets luxel (`SizeX · j/(n-1)`, `SizeY · i/(n-1)`), with columns along corner edge 0→3. On HL2 maps 300 of 308 (d2_coast_08) and 38 of 38
  (d1_canals_01) disp faces' stored sizes match vrad's U/V formula in that orientation; none are swapped. The rest differ by vrad rounding
  (one luxel) or by a lightmap-scale mismatch.

## Modes
| Mode | Geometry | Material | Light detail | Albedo detail |
|---|---|---|---|---|
| `none` | as before | PBR (`GltfMaterials.Get`) | none (realtime only) | full |
| `vertex` | + `COLOR_0` = light × `--light-scale`, clamped to 1, per world/brush-entity/displacement vertex | unlit variant, same textures, no normal map (`GetBaked`) | one sample per face corner (displacements: per post) | full, tiling kept |
| `atlas` | `TEXCOORD_0` → atlas page; `COLOR_0` white | one unlit material per page: sRGB(albedo_lin × tint × light), JPEG | luxel-accurate | `--atlas-density` texels per luxel (default 4 = 4 units/texel at 16-unit luxels) |

Atlas details:
- Shelf packing (tallest first) into `--atlas-size` (default 4096) wide pages whose height is rounded up to a power of two. Each face gets a
  2-texel edge-extended border.
- The albedo is sampled from a box-filtered pyramid at the level matching the texel footprint.
- Faces whose material is translucent, alpha-tested, `$alpha` < 1, missing, or textured but undecodable keep their own (unlit) material with vertex colours.
- WorldVertexTransition blends bake `$basetexture` only; `GltfExportOptions.TerrainLayers` (on in the mod) draws the second texture as a see-through layer.

Static props and model entities take one light sample each from the leaf ambient cubes and world lights (`GltfExportOptions.PropLighting`, 2026-12-30; details in
docs/mod.md) and use the unlit variants with `COLOR_0`. Measurements below predate that: props were PBR and unlit then.

## Evidence (HL2, `MaxTextureSize` 1024, JPEG q90, all props included)
Blender 5.3.1 renders (`render_glb.py … view`, Steam Blender, EEVEE; files under `~/SourceExports/lighting`, outside the repo).
`background01` is shot from its `point_viewcontrol` (Source -2856 -1656 64, looking +X); `d2_coast_08` from above its densest
displacement cluster.
- **background01:**
  - `none` shows only Blender's sun.
  - `vertex` keeps sharp cobbles and brick and adds warm pools under the street lamps, but no shadow shapes inside big faces.
  - `atlas` shows the lamp-post and building shadows and the light pools correctly placed on the street (which also checks the luxel→UV mapping), but the
    albedo is visibly blurred (cobbles and brick become smears).
- **d2_coast_08 displacements** (close and wide shots):
  - `vertex` shades terrain smoothly with no black patches or tile seams; the bridge pillar's shadow lands on the sand right under the pillar.
  - `atlas` shows the same shadows plus the walkway's shadow on the cliff, again with no garbage or seams. It is very blurry, though: disp lightmaps here are
    24-32 units per luxel, so 4 texels/luxel is 6-8 units/texel, stretched on steep cliffs because vrad lays luxels over the flat base face.
- Blender's importer wired `COLOR_0` into every unlit variant (MATERIALS/VERTEX_COLOR/UNLIT counts printed by the script: background01 vertex 116/70/70).

| Export | File | Triangles | Materials / images | Lighting stats |
|---|---|---|---|---|
| background01 none | 11.8 MB | 41,969 | 116 / 126 | — |
| background01 vertex | 11.1 MB | 41,969 | 116 / 112 | 7,427 vertex samples, 654 (8.8%) clipped above 1 |
| background01 atlas ×4 | 7.1 MB | 41,969 | 57 / 54 | 1,369 faces, 35 fallbacks, 1 page 4096×512 (2.1 Mtexel), 0.4 MB JPEG |
| background01 atlas ×8 | 8.1 MB | | | 1 page, 8.4 Mtexel, 1.3 MB |
| background01 atlas ×16 | 11.8 MB | | | 2 pages, 33.6 Mtexel, 5.0 MB (still 4× coarser than HL2 albedo at ~0.25 units/texel) |
| d2_coast_08 none / vertex / atlas | 22.0 / 20.5 / 15.4 MB | 78,908 | 151 / 151 / 84 materials | atlas: 4,323 faces, 816 fallbacks, 1 page 16.8 Mtexel, 1.6 MB |
| d1_trainstation_01 atlas | 24.5 MB | 185,930 | 166 | 7,704 faces (767k luxels), 321 fallbacks, 1 page 16.8 Mtexel, 2.0 MB |

Atlas files are smaller because the world's tiling textures and normal maps drop out. Vertex mode clips overbright light (Source lightmaps exceed 1);
`--light-scale` below 1 trades overall brightness for headroom.

## Decision
**`vertex` is the supported mode** for Resonite imports. It keeps full texture detail and tiling, stays no larger than the PBR export (dropped world normal maps offset `COLOR_0`), needs no new material
features, and is what Resonite's stock importer maps natively (below). Its limit is lighting resolution: one sample per face corner, so
shadows inside large faces vanish. **`atlas` is an opt-in comparison mode**: it has the right lighting but blurry albedo, and adding detail costs file size fast.
Getting both needs one of:
- luxel-grid subdivision of lit faces for vertex colours (more triangles, stock importer);
- a two-UV material (albedo on UV0 × lightmap on UV1) built through ResoniteLink or the mod; the stock importer can't make one.

## Resonite import behaviour (static check only; in-client behaviour pending owner review)
Decompiled FrooxEngine 2026.12.17.1160 (`ModelImporter`, `ModelImportSettings`, `ModelImportDialog`, `AssimpExtensions`; Assimp-based):
- The material type comes from the import dialog, not the file. The importer never reads `KHR_materials_unlit`. Pick **Unlit** for a Source-like
  baked look; the PBS types light the baked colours again in realtime.
- **COLOR_0 is used only when "Vertex Colors" is enabled.** The "Vertex Color Model" preset turns it on. The default "3D Model" preset doesn't set
  it. With it on, PBS_Metallic becomes PBS_VertexColorMetallic (albedo × colour, still lit), and Unlit gets `UseVertexColors`.
- Vertex colours arrive as `new colorX(r, g, b, a)`, whose default profile is sRGB, and are then linearised (`.LinearColor`). glTF `COLOR_0` is linear,
  so linear lightmap values would import darker than intended. `--srgb-colors` writes sRGB-encoded colours for that path. Which encoding looks right
  in-client is unverified.
- `occlusionTexture` / TEXCOORD_1 can't carry a lightmap: Assimp reports glTF occlusion as a lightmap texture type, which the PBS mapper
  doesn't handle, and the occlusion map would use UV0 anyway.

## Limitations
- No in-client Resonite verification of either mode (material choice, vertex-colour gamma, performance).
- Light styles are baked statically. Styles 1-31 count as fully on. In maps imported by the mod, lamps that something switches are apart and do switch (docs/mod.md "Lamps that are switched").
- Bump-mapped (`SURF_BUMPLIGHT`) faces use the flat block, so normal-mapped directional light is lost. Unlit variants drop normal maps.
- Scales differ: lightmaps store 0-255 (`c * 2^e / 255`), leaf ambient cubes store 0-1 (`c * 2^e`; the engine's `ColorRGBExp32ToVector` multiplies by 255).
  In d1_canals_01 ambient sides reach about 0.7 outdoors and LDR luxels have a median of 0.09 and a 95th percentile of 3.2.
- HDR-only maps (INFRA's office) still ship an LDR ambient lump, all zeros: `BspTree` takes ambient and world lights from the same set as the lightmaps.
- Props: one sample per prop, no shadows across a prop. Displacements and other props don't block world lights.
- Atlas mode has no seam stitching between faces (it relies on the 2-texel borders), loses WorldVertexTransition second textures, and uses its own
  mip (box) filter.

## Light entities (`export --lights`, 2026-12-30)
`SourceLights` reads `light`, `light_spot`, `light_environment` (first one only) and `light_directional` like vrad (SDK 2013 `utils/vrad/lightmap.cpp`): `_light`/`_lightHDR`
colour with gamma 2.2 and brightness, `_lightscaleHDR`, `target` or `angle`/`pitch` direction (+pitch is up), cones, and the 100-unit or 50%-distance falloff
normalisation. They export as `KHR_lights_punctual`. Intensity is chosen so a white wall at the reference distance gets the lightmap value vrad would give
(E = π × L); linear and constant falloff become inverse-square, so they only match at that distance. Lights that start dark are skipped. Style patterns are
ignored. Resonite's importer has an `ImportLights` setting; how it scales candela is unverified.

## `lights.rad`

Half-Life 2's list for vrad (owner's copy, looked through 2027-01-01): 46 textures with the colour and strength of the light they give, for LDR and HDR, and which props' textures cast shadows (`forcetextureshadow`, `noshadow`). vrad reads it while it compiles a map, so its light is already in the lightmaps, the props' vertex light and the ambient cubes that we import. Applying it again would count it twice. It is no use for how the lamps' own textures look either: that is `$selfillum` in their `.vmt`.
It would only matter for lighting a map anew, for instance a `.vmf` that was never compiled.
