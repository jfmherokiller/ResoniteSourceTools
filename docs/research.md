# Source engine (HL2 / SDK 2013) content in Resonite — feasibility research

Date: 2026-10-12. Resonite build checked: 2026.9.18.82 (BepisLoader + RML installed locally).
Local content available: Half-Life 2 (+ep1/ep2/lostcoast/hl2mp), GMod, Portal, Portal 2, SDK Base 2007/2013 SP+MP.

## Verdict
Feasible. Static maps (brushes, displacements, static props, materials, cubemaps, sounds) and
props/models (skinned, bodygroups, skins, flexes) can be converted with off-the-shelf
parsers plus moderate custom code. A Source-style **mount system** (ordered search paths over loose
dirs + VPKs + BSP pakfile, driven by gameinfo.txt and Steam library discovery) is straightforward.

The hard limits are on the Resonite side, not the parsing:
1. **No lightmap material.** Resonite has no lightmap slot and no lightbaking (Resonite-Issues #220 open).
   Source maps rely on lightmaps for almost all lighting.
2. **"Mount" semantics differ.** In Source, each client loads assets from its own install. In Resonite, the host's
   imported assets are `local://` and replicated peer-to-peer inside the session; saving to the cloud uploads them
   to resdb. A true per-client mount needs a custom asset scheme handled by a mod on every client.
3. **Copyright.** Saving or publishing a converted world to the Resonite cloud means you're redistributing Valve's assets.
   Keep conversions session-only or local-saved. Don't publish them. Uploading content you lack rights to breaks the ToS.
4. **Gameplay entities** (doors, triggers, NPCs, I/O logic) don't map onto Resonite. Treat them as out of scope or as
   ProtoFlux work later.

## Integration options (Resonite side)
- **A. External tool over ResoniteLink (recommended first).** This is the official WebSocket API in Resonite (MIT, NuGet
  `YellowDogMan.ResoniteLink`). It supports `ImportMeshRawData` (bones, blendshapes, submeshes),
  `ImportTexture2DRawData`(+HDR), `ImportCubemapRawData`(+HDR), `ImportAudioClipRawData`, and full data-model operations
  (slots, components, materials). The client stays unmodded, so the mod policy isn't an issue. The same pattern is used by the
  official Unity SDK (`Resonite.UnitySDK`, already in this workspace). The tool owns the mount system and UI.
  Caveat: it's still in beta, so expect protocol churn.
- **B. In-client mod (BepisLoader/RML).** Hook `UniversalImporter` / `AssetHelper` (AssetClass) with a Harmony prefix,
  the same way the installed ZipImporter/MTLImporter mods do. This lets you drop a .bsp/.mdl/.vpk into Resonite, or add a
  "Source content" browser. It's more integrated, but it breaks on engine updates and is tied to the .NET 10 FrooxEngine host.
- **C. Per-client mount (stretch).** A mod resolves a custom URI (e.g. `source://hl2/models/x.mdl`) from each user's local
  install. Non-modded clients see missing assets. The saver uploads only `local://` assets, so check how it treats
  unknown schemes before relying on this. The mod must not touch asset protection (policy: "Anything that circumvents our
  asset protections is not allowed").
- Zero-code baseline for comparison: SourceIO (Blender) → glTF → normal Resonite import, or Blender_ResoniteLink.
  Use it to compare conversion quality.

## Format libraries (.NET)
- VPK v1/v2 (Source 1 `*_dir.vpk` + `_NNN.vpk`): **ValvePak** (NuGet, MIT, ValveResourceFormat). sourcepp `vpkpp` also has C# bindings.
- VTF (all versions, DXT/BC, mips, cubemaps, HDR): **sourcepp `vtfpp`** C# bindings (NuGet `sourcepp`, net9+). Sledge.Formats.Texture is an alternative.
- KeyValues (gameinfo.txt, VMT, libraryfolders.vdf, appmanifest, entity lump): **ValveKeyValue** (NuGet, MIT).
  VMT `include`/patch and `$`-param semantics need a small layer on top.
- Steam install + game discovery: sourcepp `steampp` (C# bindings).
- BSP v19-21: no maintained C# reader. sourcepp `bsppp` is C++/Python only. antim0118/SourceFormatParser (C#, v17-21) is archived
  and unlicensed, so use it as a reference only. Write a C# reader (the lump spec is on VDC "BSP (Source)"). The work is small for geometry lumps,
  medium for displacements, game lump static props (sprp v4-11), pakfile (zip), and lighting.
- MDL v44-49 / VVD v4 / VTX v7 / PHY: no C# library. sourcepp `mdlpp` has no bindings. TAServers/source-parsers (C++, MIT)
  and SourceIO (Python) are references. This is the biggest custom parser.
- Audio: WAV/MP3 in VPKs → ImportAudioClip. Soundscripts are KeyValues.

## Mount system design (mirrors SDK 2013 IFileSystem)
- Steam discovery → AppId → install dir. A user mount config (GMod `mount.cfg`-style) lists games to mount: hl2, episodic, ep2,
  lostcoast, hl2mp, portal, cstrike, ...
- Per game, parse `gameinfo.txt` `FileSystem/SearchPaths` in order. Support `game`, `mod`, `game_lv`, `platform` keys, the `|gameinfo_path|`
  and `|all_source_engine_paths|` tokens, `custom/*` wildcard mounting (folders + VPKs, alphabetical), and `_dir.vpk` resolution.
  HL2's current gameinfo uses exactly these (checked locally).
- VFS = ordered providers: loose dir, VPK, map pakfile (pushed on top while a BSP is loaded). Normalize paths (lowercase, `/`)
  so they match the engine; ValvePak 7.2 already normalizes. First match wins. Expose `Exists/Open/Enumerate` for the UI browser.
- Cache converted assets by (path, source file hash) so re-imports reuse Resonite assets.

## Conversion details / risks
- Coordinates: Source is Z-up, right-handed, in inches → Resonite is Y-up, left-handed, in meters. Map units ≈ 0.0254 m (Valve's player-scale figure is 0.01905);
  make the scale configurable. Fix triangle winding after the handedness flip.
- Brushes: faces → per-material submeshes. Merge faces by material and drop `nodraw`/`tools*` (keep tool brushes as collider
  sources). Brush entities (`func_*` models) become separate slots.
- Displacements: tessellate from DISPINFO/DISP_VERTS. Their blend alpha drives WorldVertexTransition → **PBS_ColorSplat** or
  vertex-colour blending.
- Lighting: Resonite has no lightmap slot, so test these in a spike:
  (a) bake lightmap × albedo into per-face-group atlases (exact look, but costs a lot of VRAM and loses texture tiling);
  (b) convert lightmaps to vertex colours via PBS_VertexColor (cheap, but blotchy on big faces unless you subdivide);
  (c) put realtime Resonite lights from `light`/`light_spot`/`light_environment` entities (costly, looks different);
  (d) use PBS_MultiUV with the lightmap in the secondary layer on UV1, if its blend can multiply (unverified).
  HDR lightmaps (LIGHTING_HDR) need tonemapping.
- Materials: map VMT shaders to Resonite materials. LightmappedGeneric/VertexLitGeneric → PBS_Specular/Metallic;
  UnlitGeneric → Unlit; `$translucent`/`$alphatest` → AlphaHandling. `$bumpmap` needs the green channel checked (DX vs GL).
  `$envmap` + env_cubemap → ReflectionProbe with cubemaps from the pakfile. Water, refract, and sprites get approximations.
  Material proxies (animated textures, scrolling) → Resonite components or ProtoFlux.
- Static props: game lump → instance the converted MDL. Many props share one mesh/material asset (dedupe).
- Models: skinning (≤3 weights/vertex), LOD0 only at first, bodygroups → child slots, skin families → material sets,
  flexes → blendshapes. Animation sequences (compressed anim data) are a later phase. Check whether ResoniteLink can import
  animations; it currently exposes no animation asset type.
- Collision: BSP collide lump/solid brushes → MeshCollider. PHY → convex colliders on props.
- Skybox: 2D sky (`skyname` 6 VTFs) → cubemap skybox. 3D skybox = `sky_camera` area copied at 16× scale.
- Size: HL2 maps have tens of thousands of faces and hundreds of materials. Batch ResoniteLink calls and prefer binary
  raw-data payloads.

## Suggested phases (kanban seeds)
1. Spike: mount VFS (Steam discovery + gameinfo + ValvePak) as a CLI that lists/extracts a file from HL2.
2. Spike: VTF → ResoniteLink texture import, VMT → PBS material on a quad.
3. BSP brush geometry + materials for one map (`background01`) via ResoniteLink. Validate scale/orientation.
4. Lighting spike comparing options a–d on one map. Pick the default.
5. Displacements + WorldVertexTransition blending.
6. MDL/VVD/VTX reader (static props first), then the static prop game lump.
7. Skinned models (bones, weights, bodygroups, skins, flexes).
8. Entities: lights, cubemaps/reflection probes, skybox/3D skybox, sounds/soundscapes, spawn points.
9. Collision (brushes, PHY).
10. UX: in-world or external content browser over the VFS, import presets, asset cache.
11. Optional: Harmony mod for drag-drop import and/or per-client `source://` mount (option C).
12. Optional: animations, gameplay entities via ProtoFlux.

## Key sources
- ResoniteLink: https://github.com/Yellow-Dog-Man/ResoniteLink (asset import messages under Models/Assets)
- Mod policy: https://policies.resonite.com/ModAndPlugin
- Asset saving/upload behaviour: https://wiki.resonite.com/Asset , https://wiki.resonite.com/Architecture_Overview
- gameinfo.txt: https://developer.valvesoftware.com/wiki/Gameinfo.txt ; IFileSystem: https://developer.valvesoftware.com/wiki/IFileSystem
- BSP spec: https://developer.valvesoftware.com/wiki/BSP_(Source)
- sourcepp: https://github.com/craftablescience/sourcepp ; ValvePak: https://github.com/ValveResourceFormat/ValvePak ;
  ValveKeyValue: https://github.com/ValveResourceFormat/ValveKeyValue
- References: SourceIO (Python) https://github.com/REDxEYE/SourceIO ; uSource (Unity C#) https://github.com/DeadZoneLuna/uSource ;
  TAServers/source-parsers (C++ MDL/BSP/VTF)
