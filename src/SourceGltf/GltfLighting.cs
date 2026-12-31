using System.Numerics;
using SharpGLTF.Materials;
using SharpGLTF.Memory;
using SourceEntities;
using SourceFormats;

namespace SourceGltf;

/// <summary>How map exports carry vrad's baked light (docs/lighting.md).</summary>
public enum BakedLighting
{
    /// <summary>No baked light: PBR materials, no COLOR_0 (the output of earlier versions).</summary>
    None,
    /// <summary>Lightmap sampled at each world/brush/displacement vertex into COLOR_0, on unlit material variants.</summary>
    VertexColors,
    /// <summary>
    /// Opaque lit faces get one unlit material per atlas page whose texture is albedo x lightmap baked at
    /// <see cref="GltfExportOptions.AtlasTexelsPerLuxel"/>; translucent/alpha-tested faces fall back to <see cref="VertexColors"/>.
    /// </summary>
    Atlas,
}

/// <summary>Which light styles (dface_t styles[4]) are summed into the baked light.</summary>
public enum LightStyleSelection
{
    /// <summary>The map-start state: style 0, animated pattern styles 1-31, and switchable styles (32+) unless every light entity using the style is "initially dark" (spawnflags 1).</summary>
    Initial,
    /// <summary>Style 0 only (lights that can't be switched).</summary>
    Static,
    /// <summary>Every stored style at full brightness.</summary>
    All,
}

/// <summary>Light styles a map starts with, from its light entities' "style" keys (vrad writes them on named lights) and spawnflags.</summary>
public static class LightStyles
{
    public static Func<int, bool> Selector(LightStyleSelection selection, EntityLump? entities)
    {
        if (selection == LightStyleSelection.All) return _ => true;
        if (selection == LightStyleSelection.Static) return s => s == 0;
        var on = new HashSet<int>();
        var seen = new HashSet<int>();
        foreach (var e in entities?.Entities ?? [])
        {
            if (!e.ClassName.StartsWith("light", StringComparison.OrdinalIgnoreCase) || !int.TryParse(e.Get("style"), out var style) || style < 32) continue;
            seen.Add(style);
            var flags = int.TryParse(e.Get("spawnflags"), out var f) ? f : 0;
            if ((flags & 1) == 0) on.Add(style);
        }
        return s => s < 32 || on.Contains(s) || !seen.Contains(s);
    }
}

/// <summary>Per-map baked light for <see cref="GltfExporter"/>: vertex colours and, in atlas mode, the packed albedo x lightmap pages.</summary>
internal sealed class MapLighting
{
    readonly BspGeometry g;
    readonly BspFace[] litFaces;
    readonly BspLighting lighting;
    readonly Func<int, bool> styleOn;
    readonly GltfExportOptions options;
    readonly GltfMaterials materials;
    readonly string mapName;
    readonly Dictionary<int, FaceLightmap?> cache = [];
    readonly Dictionary<int, (int Page, int X, int Y)> placements = [];
    readonly List<AtlasPage> pages = [];
    readonly HashSet<int> baked = [];
    public List<string> Warnings { get; } = [];
    public long Vertices, ClippedVertices, AtlasFaces, FallbackFaces;

    sealed class AtlasPage(int width, string name)
    {
        public int Width = width, Height;
        public byte[]? Rgba;
        public readonly MaterialBuilder Material = new MaterialBuilder(name).WithUnlitShader().WithBaseColor(Vector4.One);
    }

    /// <param name="lamps">Light styles that are left out: <see cref="Only"/> has them.</param>
    public MapLighting(BspGeometry g, EntityLump? entities, string mapName, GltfExportOptions options, GltfMaterials materials, IReadOnlyList<int>? lamps = null)
    {
        this.g = g;
        this.options = options;
        this.materials = materials;
        this.mapName = mapName;
        (litFaces, lighting) = g.LitFaces(options.LightingHdr);
        if (litFaces.Length != g.Faces.Length) { Warnings.Add($"{mapName}: {litFaces.Length} lit faces for {g.Faces.Length} faces; using LUMP_FACES offsets"); litFaces = g.Faces; }
        if (lighting.IsEmpty) Warnings.Add($"{mapName}: no lighting lump (fullbright map)");
        var start = LightStyles.Selector(options.LightStyles, entities);
        styleOn = lamps is { Count: > 0 } ? s => !lamps.Contains(s) && start(s) : start;
    }

    MapLighting(MapLighting of, int style)
    {
        (g, options, materials, mapName, litFaces, lighting) = (of.g, of.options, of.materials, of.mapName, of.litFaces, of.lighting);
        (Lamp, styleOn) = (style, s => s == style);
    }

    readonly Dictionary<int, MapLighting> only = [];
    /// <summary>The light of one style alone.</summary>
    public MapLighting Only(int style) => only.TryGetValue(style, out var l) ? l : only[style] = new(this, style);
    /// <summary>Set for <see cref="Only"/>.</summary>
    public int? Lamp { get; }

    /// <summary>For <see cref="Only"/>: whether any of its light falls on a face.</summary>
    public bool Shines(int face) => BspLightmaps.Styles(litFaces[face]).Contains(Lamp ?? 0) && Lightmap(face) is { } lm && lm.Samples.Any(s => MathF.Max(s.X, MathF.Max(s.Y, s.Z)) > 0.002f);

    public bool IsHdr => lighting.Lump == BspLumpId.LightingHdr;
    public string LumpName => lighting.Lump == BspLumpId.LightingHdr ? "LIGHTING_HDR" : "LIGHTING";

    FaceLightmap? Lightmap(int face)
    {
        if (cache.TryGetValue(face, out var cached)) return cached;
        var lm = BspLightmaps.Read(g, lighting, litFaces[face], styleOn, out var problem);
        if (problem is not null) Warnings.Add($"{mapName} face {face}: {problem}");
        return cache[face] = lm;
    }

    public bool IsLit(int face) => Lightmap(face) is not null;

    /// <summary>Lightmap coordinate of a brush-face point (engine: dot(lightmapVecs, p) + offset - mins; sample centres at integers).</summary>
    public Vector2 BrushLuxel(int face, Vector3 p)
    {
        var f = litFaces[face];
        var ti = g.TexInfos[f.TexInfo];
        return new(Vector4.Dot(ti.LightmapS, new Vector4(p, 1)) - f.LightmapMinsX, Vector4.Dot(ti.LightmapT, new Vector4(p, 1)) - f.LightmapMinsY);
    }

    /// <summary>Lightmap coordinate of displacement post (row, column): vrad spans the grid's corners over the face's luxels (builddisp.cpp CalcLuxelCoords/CalcDispSurfCoords).</summary>
    public Vector2 DispLuxel(int face, int row, int column, int resolution)
    {
        var f = litFaces[face];
        float step = 1f / (resolution - 1);
        return new(f.LightmapSizeX * column * step, f.LightmapSizeY * row * step);
    }

    /// <summary>Inverse of <see cref="BrushLuxel"/> on the face's plane; null when the lightmap vecs are degenerate against the plane.</summary>
    public Func<Vector2, Vector3>? BrushLuxelToWorld(int face)
    {
        var f = litFaces[face];
        var ti = g.TexInfos[f.TexInfo];
        var plane = g.Planes[g.Faces[face].PlaneNum];
        Vector3 s = new(ti.LightmapS.X, ti.LightmapS.Y, ti.LightmapS.Z), t = new(ti.LightmapT.X, ti.LightmapT.Y, ti.LightmapT.Z), n = plane.Normal;
        // Rows (s, t, n) of the projection; the inverse's columns are (t x n, n x s, s x t) / det.
        var det = Vector3.Dot(s, Vector3.Cross(t, n));
        if (MathF.Abs(det) < 1e-12f || !float.IsFinite(det)) return null;
        Vector3 cs = Vector3.Cross(t, n) / det, ct = Vector3.Cross(n, s) / det, cn = Vector3.Cross(s, t) / det;
        float s0 = f.LightmapMinsX - ti.LightmapS.W, t0 = f.LightmapMinsY - ti.LightmapT.W;
        return l => cs * (l.X + s0) + ct * (l.Y + t0) + cn * plane.Distance;
    }

    /// <summary>Inverse of <see cref="DispLuxel"/> on the flat base face: the grid's bilinear corner blend (builddisp.cpp GenerateDispSurf).</summary>
    public Func<Vector2, Vector3> DispLuxelToWorld(int face, Vector3[] corners)
    {
        var f = litFaces[face];
        float sx = Math.Max(1, f.LightmapSizeX), sy = Math.Max(1, f.LightmapSizeY);
        return l =>
        {
            float column = l.X / sx, row = l.Y / sy;
            Vector3 a = corners[0] + (corners[1] - corners[0]) * row, b = corners[3] + (corners[2] - corners[3]) * row;
            return a + (b - a) * column;
        };
    }

    /// <summary>COLOR_0 for a vertex: light x <see cref="GltfExportOptions.LightingScale"/>, clamped to 1 (white when the face has no lightmap).</summary>
    public Vector4 VertexColor(int face, Vector2 luxel)
    {
        Vertices++;
        if (Lightmap(face) is not { } lm) return FullBright(options);
        var c = lm.Sample(luxel.X, luxel.Y);
        if (MathF.Max(c.X, MathF.Max(c.Y, c.Z)) * options.LightingScale > options.LightHeadroom) ClippedVertices++;
        return Encode(c);
    }

    /// <summary>COLOR_0 of something without baked light: exactly its texture once <see cref="GltfExportOptions.LightHeadroom"/> is undone.</summary>
    public static Vector4 FullBright(GltfExportOptions options)
    {
        var v = 1 / options.LightHeadroom;
        return new(new Vector3(options.VertexColorsSrgb ? LinearToSrgb(v) : v), 1);
    }

    public bool StyleOn(int style) => styleOn(style);

    /// <summary>Linear light → COLOR_0: scaled, clamped to 1, sRGB-encoded when asked.</summary>
    public Vector4 Encode(Vector3 c)
    {
        c *= options.LightingScale / options.LightHeadroom;
        c = Vector3.Clamp(c, Vector3.Zero, Vector3.One);
        if (options.VertexColorsSrgb) c = new(LinearToSrgb(c.X), LinearToSrgb(c.Y), LinearToSrgb(c.Z));
        return new Vector4(c, 1);
    }

    // ---- atlas ----

    /// <summary>Shelf-packs every lit face with an opaque albedo (tallest first) into pages of <see cref="GltfExportOptions.AtlasSize"/>.</summary>
    public void Pack(IEnumerable<(int Face, string Material)> faces)
    {
        int d = options.AtlasTexelsPerLuxel, size = options.AtlasSize;
        var rects = new List<(int Face, int W, int H)>();
        foreach (var (fi, material) in faces.DistinctBy(f => f.Face))
            if (Lightmap(fi) is { } lm && materials.Albedo(material) is not null)
            {
                int w = lm.Width * d + 2 * Pad, h = lm.Height * d + 2 * Pad;
                if (w <= size && h <= size) rects.Add((fi, w, h));
                else Warnings.Add($"{mapName} face {fi}: {lm.Width}x{lm.Height} luxels exceed the {size} atlas; vertex colours instead");
            }
        int x = 0, y = 0, shelf = 0;
        AtlasPage? page = null;
        foreach (var (fi, w, h) in rects.OrderByDescending(r => r.H).ThenByDescending(r => r.W))
        {
            if (page is not null && x + w > size) { x = 0; y += shelf; shelf = 0; }
            if (page is null || y + h > size)
            {
                page = new AtlasPage(size, $"{mapName}_lightmap_atlas_{pages.Count}");
                pages.Add(page);
                x = y = shelf = 0;
            }
            placements[fi] = (pages.Count - 1, x, y);
            page.Height = Math.Max(page.Height, y + h);
            x += w;
            shelf = Math.Max(shelf, h);
        }
        foreach (var p in pages) p.Rgba = new byte[p.Width * PowerOfTwo(p.Height) * 4];
    }

    /// <summary>Edge texels repeated around each face so bilinear filtering and the first mips don't bleed between faces.</summary>
    const int Pad = 2;

    static int PowerOfTwo(int v) { var p = 1; while (p < v) p <<= 1; return p; }

    /// <summary>
    /// Bakes the face's texels (albedo x light) into its atlas rect and returns the page material, or null when the face isn't packed or
    /// its material isn't an opaque albedo (the caller then uses <see cref="VertexColor"/> on the face's own material).
    /// <paramref name="textureUv"/> maps a lightmap coordinate to the material's texture UV.
    /// </summary>
    public MaterialBuilder? AtlasMaterial(int face, string materialName, Func<Vector2, Vector2> textureUv)
    {
        if (!placements.TryGetValue(face, out var place) || Lightmap(face) is not { } lm || materials.Albedo(materialName) is not { } albedo) { FallbackFaces++; return null; }
        var page = pages[place.Page];
        if (baked.Add(face))
        {
            AtlasFaces++;
            int d = options.AtlasTexelsPerLuxel, w = lm.Width * d + 2 * Pad, h = lm.Height * d + 2 * Pad;
            // Texture texels per atlas texel, for the albedo level: length of the UV step of one atlas texel, in level-0 texels.
            var t0 = textureUv(Vector2.Zero);
            var tex = albedo.Texture?.Levels[0];
            float footprint = tex is { } l0 ? MathF.Max(((textureUv(Vector2.UnitX) - t0) * new Vector2(l0.Width, l0.Height)).Length(), ((textureUv(Vector2.UnitY) - t0) * new Vector2(l0.Width, l0.Height)).Length()) / d : 1;
            for (var ty = 0; ty < h; ty++)
                for (var tx = 0; tx < w; tx++)
                {
                    // Texel centre → lightmap coordinate; padding texels clamp the light and extend the albedo.
                    var luxel = new Vector2((tx - Pad + 0.5f) / d - 0.5f, (ty - Pad + 0.5f) / d - 0.5f);
                    var light = lm.Sample(luxel.X, luxel.Y) * options.LightingScale / options.LightHeadroom;
                    var srgb = albedo.Texture?.SampleSrgb(textureUv(luxel), footprint) ?? Vector3.One;
                    var lin = new Vector3(SrgbToLinear(srgb.X), SrgbToLinear(srgb.Y), SrgbToLinear(srgb.Z)) * albedo.LinearTint * light;
                    var o = ((place.Y + ty) * page.Width + place.X + tx) * 4;
                    page.Rgba![o] = Byte(LinearToSrgb(lin.X)); page.Rgba[o + 1] = Byte(LinearToSrgb(lin.Y)); page.Rgba[o + 2] = Byte(LinearToSrgb(lin.Z)); page.Rgba[o + 3] = 255;
                }
        }
        return page.Material;
    }

    /// <summary>Unencoded RGBA8 of an atlas page before <see cref="Finish"/> (tests).</summary>
    internal (byte[]? Rgba, int Width, int Height) Page(int index) => (pages[index].Rgba, pages[index].Width, PowerOfTwo(pages[index].Height));

    /// <summary>Atlas UV (glTF, 0-1 over the page) of a lightmap coordinate on a packed face.</summary>
    public Vector2 AtlasUv(int face, Vector2 luxel)
    {
        var place = placements[face];
        var page = pages[place.Page];
        float d = options.AtlasTexelsPerLuxel;
        var lm = Lightmap(face)!;
        luxel = Vector2.Clamp(luxel, new Vector2(-0.5f), new Vector2(lm.Width - 0.5f, lm.Height - 0.5f));
        return new((place.X + Pad + (luxel.X + 0.5f) * d) / page.Width, (place.Y + Pad + (luxel.Y + 0.5f) * d) / PowerOfTwo(page.Height));
    }

    /// <summary>Encodes the used pages (JPEG) onto their materials. Returns (pages, texels, encoded bytes).</summary>
    public (int Pages, long Texels, long Bytes) Finish()
    {
        long texels = 0, bytes = 0;
        var used = 0;
        foreach (var p in pages)
        {
            if (p.Rgba is null) continue;
            var h = PowerOfTwo(p.Height);
            var jpg = Pictures.Encode(p.Rgba, p.Width, h, false, options.JpegQuality);
            p.Material.WithChannelImage(KnownChannel.BaseColor, ImageBuilder.From(new MemoryImage(jpg), p.Material.Name));
            texels += (long)p.Width * h; bytes += jpg.Length; used++;
            p.Rgba = null;
        }
        return (used, texels, bytes);
    }

    static byte Byte(float v) => (byte)Math.Clamp((int)MathF.Round(v * 255f), 0, 255);
    internal static float SrgbToLinear(float c) => c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
    internal static float LinearToSrgb(float c) { c = Math.Clamp(c, 0, 1); return c <= 0.0031308f ? c * 12.92f : 1.055f * MathF.Pow(c, 1 / 2.4f) - 0.055f; }
}
