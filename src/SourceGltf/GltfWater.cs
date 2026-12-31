using System.Globalization;
using System.Numerics;
using SharpGLTF.Geometry.VertexTypes;
using SharpGLTF.Materials;
using SharpGLTF.Scenes;
using SourceFormats;

namespace SourceGltf;

/// <summary>One flat water surface that mirrors the world above it. The host draws the mirror; without one the surface keeps its plain colour.</summary>
/// <param name="Node">The node with the coloured surface.</param>
/// <param name="Mirror">The node with the same surface once more, carrying the ripples (a normal map in place of its colours); its origin lies on the surface.</param>
/// <param name="Height">Of the surface, Source units.</param>
/// <param name="Areas">Where it is, four numbers each: least x and y, greatest x and y.</param>
/// <param name="Tint">Colour of the reflection, sRGB.</param>
/// <param name="Ripple">How far ripples bend the reflection: the part of the picture that a normal lying flat would move it by. 0 = still.</param>
public sealed record WaterMirror(string Node, string Mirror, float Height, float[] Areas, float[] Tint, float Ripple);

public sealed partial class GltfExporter
{
    public const string WaterNode = "source water ", WaterMirrorNode = "source mirror ";

    readonly List<WaterMirror> waters = [];

    public IReadOnlyList<WaterMirror> Waters => waters;

    /// <summary>More than any map needs; the rest keeps its colour.</summary>
    const int MostWaters = 8;

    /// <summary>Source units; 5 cm.</summary>
    internal const float UndersideDrop = 2;

    sealed class WaterSurface(float height)
    {
        public float Height => height;
        public List<int> Faces { get; } = [];
        public float Area { get; set; }
        public Dictionary<(int, int), (Vector2 Min, Vector2 Max)> Areas { get; } = [];
    }

    /// <summary>The world's level water that reflects in the game, by height. One mirror shows one height, whatever the number of faces.</summary>
    IReadOnlyList<WaterSurface> FindWaters(BspGeometry g, SkyRoom? sky)
    {
        var found = new Dictionary<int, WaterSurface>();
        var world = g.Models[0];
        for (var fi = world.FirstFace; fi < world.FirstFace + world.NumFaces && fi < g.Faces.Length; fi++)
        {
            var face = g.Faces[fi];
            if (!g.IsDrawn(face) || g.TexInfos[face.TexInfo].TexData is var td && (td < 0 || td >= g.TexDatas.Length)) continue;
            var plane = g.Planes[face.PlaneNum];
            if (plane.Normal.Z < 0.999f || materials.Reflection(g.TexDatas[td].Name) is null) continue;
            var corners = g.FaceVertices(face).Select(v => g.Vertices[v]).ToArray();
            if (corners.Length < 3 || sky?.Contains(corners.Aggregate(Vector3.Zero, (sum, v) => sum + v) / corners.Length + plane.Normal) == true) continue;
            var height = corners[0].Z;
            var key = (int)MathF.Round(height * 4);
            if (!found.TryGetValue(key, out var water)) found[key] = water = new(height);
            water.Faces.Add(fi);
            for (var i = 2; i < corners.Length; i++) water.Area += Vector3.Cross(corners[i - 1] - corners[0], corners[i] - corners[0]).Length() / 2;
            var middle = corners.Aggregate(Vector3.Zero, (sum, v) => sum + v) / corners.Length;
            var cell = ((int)MathF.Floor(middle.X / 1024), (int)MathF.Floor(middle.Y / 1024));
            var box = water.Areas.GetValueOrDefault(cell, (new(float.MaxValue), new(float.MinValue)));
            foreach (var c in corners) box = (Vector2.Min(box.Item1, new(c.X, c.Y)), Vector2.Max(box.Item2, new(c.X, c.Y)));
            water.Areas[cell] = box;
        }
        return [.. found.Values.OrderByDescending(w => w.Area).ThenBy(w => w.Height).Take(MostWaters)];
    }

    /// <summary>The surfaces as nodes of their own: once in colour, once to mirror. <see cref="BrushFaces"/> leaves these faces out of the world.</summary>
    void AddWaters(BspGeometry g, IReadOnlyList<WaterSurface> surfaces, MapLighting? light, NodeBuilder root)
    {
        foreach (var water in surfaces)
        {
            var (id, first) = (waters.Count, g.TexInfos[g.Faces[water.Faces[0]].TexInfo]);
            if (materials.Reflection(g.TexDatas[first.TexData].Name) is not { } look) continue;
            var (plain, mirror) = ($"{WaterNode}{id}", $"{WaterMirrorNode}{id}");
            if (light is null) Plain<VertexTexture1>(); else Plain<VertexColor1Texture1>();

            // The mirror's node sits on the surface: a mirror is a plane through its slot.
            var middle = new Vector3(water.Areas.Values.Average(a => (a.Min.X + a.Max.X) / 2), water.Areas.Values.Average(a => (a.Min.Y + a.Max.Y) / 2), water.Height);
            var mesh = new MeshParts<VertexTexture1>(mirror, materials, options.SplitTransparent);
            var prim = mesh.UsePrimitive(look.Ripples);
            foreach (var fi in water.Faces)
            {
                var ti = g.TexInfos[g.Faces[fi].TexInfo];
                var td = g.TexDatas[ti.TexData];
                var built = g.FaceVertices(g.Faces[fi]).Select(v => g.Vertices[v])
                    .Select(p => V<VertexTexture1>(Pos(p - middle), Vector3.UnitY, look.UnitsPerTile > 0 ? new Vector2(p.X, -p.Y) / look.UnitsPerTile : TexCoord(ti, td, p) * look.Repeat, Vector4.One)).ToArray();
                var tris = g.TriangulateFace(g.Faces[fi]);
                for (var i = 0; i + 2 < tris.Length; i += 3) { prim.AddTriangle(built[tris[i]], built[tris[i + 2]], built[tris[i + 1]]); triangles++; }
            }
            mesh.AddTo(scene, Placed(root, mirror, Matrix4x4.CreateTranslation(Pos(middle))));
            meshes += 2; instances += 2;
            waters.Add(new(plain, mirror, water.Height, [.. water.Areas.Values.SelectMany(a => new[] { a.Min.X, a.Min.Y, a.Max.X, a.Max.Y })], [look.Tint.X, look.Tint.Y, look.Tint.Z], look.Ripple));

            void Plain<TM>() where TM : struct, IVertexMaterial
            {
                var parts = new MeshParts<TM>(plain, materials, options.SplitTransparent);
                triangles += BrushFaces(g, water.Faces, _ => parts, light);
                parts.AddTo(scene, root.CreateNode(plain));
            }
        }
    }
}

public sealed partial class GltfMaterials
{
    /// <param name="Ripples">Carries the normal map as its base colour, if the game has it.</param>
    /// <param name="UnitsPerTile">How much of the map one tile of the normal map covers; 0 = as the map's own texture, <paramref name="Repeat"/> times.</param>
    internal sealed record WaterLook(MaterialBuilder Ripples, Vector3 Tint, float Ripple, float UnitsPerTile, float Repeat);

    internal bool IsWater(string name) => LoadVmt(name)?.Shader.Equals("water", StringComparison.OrdinalIgnoreCase) == true;

    readonly Dictionary<string, WaterLook?> reflections = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// What a water material reflects, null when it doesn't reflect the scene: only `_rt_WaterReflection` does, and the engine draws none for water marked cheap.
    /// $reflectamount is no strength: it says how far the ripples bend the picture (SDK 2013 Water_ps2x.fxc), and flowing water takes $flow_bumpstrength of its normals.
    /// </summary>
    internal WaterLook? Reflection(string name)
    {
        if (reflections.TryGetValue(name, out var known)) return known;
        if (LoadVmt(name) is not { } vmt || !vmt.Shader.Equals("water", StringComparison.OrdinalIgnoreCase)
            || vmt["$reflecttexture"]?.StartsWith("_rt_", StringComparison.OrdinalIgnoreCase) != true || vmt.GetBool("$forcecheap") || vmt["$abovewater"] == "0") return reflections[name] = null;
        float Number(string key, float fallback) => vmt.TryGetFloat(key, out var v) ? v : fallback;
        var flows = vmt["$flowmap"] is not null;
        var ripples = new MaterialBuilder($"{name} (ripples)").WithMetallicRoughnessShader().WithMetallicRoughness(0f, 0.9f);
        if (vmt["$normalmap"] is { } map && Image(map, "$normalmap", keepAlpha: false, flipGreen: true) is { } image) ripples.WithChannelImage(KnownChannel.BaseColor, image); // Resonite's import without lit materials drops normal maps
        var scale = vmt["$scale"]?.Trim('[', ']', '"', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries) is [var first, ..] && float.TryParse(first, NumberStyles.Float, CultureInfo.InvariantCulture, out var s) && s > 0 ? s : 1;
        return reflections[name] = new(ripples, ParseColor(vmt["$reflecttint"]) ?? Vector3.One, Math.Clamp(Number("$reflectamount", 0.8f) * (flows ? Number("$flow_bumpstrength", 1) : 1), 0, 2),
            flows ? Math.Max(0, Number("$flow_normaluvscale", 0)) : 0, scale);
    }
}
