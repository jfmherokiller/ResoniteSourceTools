using System.Globalization;
using System.Numerics;
using SharpGLTF.Geometry.VertexTypes;
using SharpGLTF.Materials;
using SharpGLTF.Scenes;
using SourceEntities;
using SourceFormats;
using SourceFormats.Materials;

namespace SourceGltf;

/// <summary>One flat surface that mirrors what is in front of it: water, a polished floor or a mirror on a wall. The host draws the picture; without one, water keeps its plain colour.</summary>
/// <param name="Node">The node with the coloured surface; null = there is nothing but the mirror.</param>
/// <param name="Mirror">The node with the surface to mirror on, carrying its bumps (a normal map in place of its colours); its origin lies on the surface.</param>
/// <param name="At">A place on it, Source units.</param>
/// <param name="Normal">The way it faces.</param>
/// <param name="Areas">Where it is, six numbers each: least x, y, z and greatest x, y, z.</param>
/// <param name="Tint">Colour of the reflection, sRGB.</param>
/// <param name="Strength">How much of what is seen is reflection. The games let it grow towards the horizon; hosts have one strength for all of it.</param>
/// <param name="Ripple">How far bumps bend the reflection: the part of the picture that a normal lying flat would move it by. 0 = still.</param>
/// <param name="Water">Its ripples drift.</param>
public sealed record WaterMirror(string? Node, string Mirror, float[] At, float[] Normal, float[] Areas, float[] Tint, float Strength, float Ripple, bool Water);

public sealed partial class GltfExporter
{
    public const string WaterNode = "source water ", WaterMirrorNode = "source mirror ";

    readonly List<WaterMirror> waters = [];

    public IReadOnlyList<WaterMirror> Waters => waters;

    /// <summary>More than any map needs; the rest looks as it does without mirrors.</summary>
    const int MostWaters = 8;

    /// <summary>Source units; 5 cm.</summary>
    internal const float UndersideDrop = 2;

    /// <param name="Look">Of its first face; those on one plane look alike.</param>
    sealed class MirrorSurface(Vector3 normal, GltfMaterials.WaterLook look)
    {
        public Vector3 Normal => normal;
        public GltfMaterials.WaterLook Look => look;
        public List<(int Face, Vector3 Origin)> Faces { get; } = [];
        public float Area { get; set; }
        public Dictionary<(int, int), (Vector3 Min, Vector3 Max)> Areas { get; } = [];
    }

    /// <summary>What reflects the scene in the game, by the plane it lies on; one mirror shows one plane, whatever the number of faces. Water of the world counts when it's level, and
    /// polished floors and mirrors also when they are func_reflective_glass, which never moves.</summary>
    IReadOnlyList<MirrorSurface> FindMirrors(BspGeometry g, EntityLump? lump, SkyRoom? sky)
    {
        var found = new Dictionary<(int, int, int, int), MirrorSurface>();
        Look(0, Vector3.Zero);
        foreach (var e in lump?.Entities ?? [])
            if (IsGlass(e) && int.TryParse(e.Get("model").AsSpan(1), out var index) && index > 0 && index < g.Models.Count) Look(index, e.TryGetVector("origin", out var origin) ? origin : default);
        return [.. found.Values.OrderByDescending(w => w.Area).ThenBy(w => w.Faces[0].Face).Take(MostWaters)];

        void Look(int model, Vector3 origin)
        {
            for (var fi = g.Models[model].FirstFace; fi < g.Models[model].FirstFace + g.Models[model].NumFaces && fi < g.Faces.Length; fi++)
            {
                var face = g.Faces[fi];
                if (!g.IsDrawn(face) || g.TexInfos[face.TexInfo].TexData is var td && (td < 0 || td >= g.TexDatas.Length) || materials.Reflection(g.TexDatas[td].Name) is not { } look) continue;
                var normal = g.Planes[face.PlaneNum].Normal;
                if (look.Water && (normal.Z < 0.999f || model != 0)) continue;
                var corners = g.FaceVertices(face).Select(v => g.Vertices[v] + origin).ToArray();
                if (corners.Length < 3) continue;
                var middle = corners.Aggregate(Vector3.Zero, (sum, v) => sum + v) / corners.Length;
                if (sky?.Contains(middle + normal) == true) continue;
                var key = ((int)MathF.Round(normal.X * 500), (int)MathF.Round(normal.Y * 500), (int)MathF.Round(normal.Z * 500), (int)MathF.Round(Vector3.Dot(normal, corners[0]) * 4));
                if (!found.TryGetValue(key, out var surface)) found[key] = surface = new(normal, look);
                surface.Faces.Add((fi, origin));
                for (var i = 2; i < corners.Length; i++) surface.Area += Vector3.Cross(corners[i - 1] - corners[0], corners[i] - corners[0]).Length() / 2;
                var cell = ((int)MathF.Floor(middle.X / 1024), (int)MathF.Floor(middle.Y / 1024));
                var box = surface.Areas.GetValueOrDefault(cell, (new(float.MaxValue), new(float.MinValue)));
                foreach (var c in corners) box = (Vector3.Min(box.Item1, c), Vector3.Max(box.Item2, c));
                surface.Areas[cell] = box;
            }
        }
    }

    static bool IsGlass(Entity e) => e.ClassName.Equals("func_reflective_glass", StringComparison.OrdinalIgnoreCase) && e.Get("model") is ['*', ..] && e.Get("parentname") is not { Length: > 0 }
        && (!e.TryGetVector("angles", out var turned) || turned == Vector3.Zero);

    /// <summary>The surfaces as nodes of their own: water once in colour, and everything once to mirror. The world and its entities are drawn without these faces.</summary>
    void AddMirrors(BspGeometry g, IReadOnlyList<MirrorSurface> surfaces, MapLighting? light, NodeBuilder root)
    {
        foreach (var surface in surfaces)
        {
            var (id, look) = (waters.Count, surface.Look);
            var mirror = $"{WaterMirrorNode}{id}";
            var plain = look.Water ? $"{WaterNode}{id}" : null;
            if (plain is not null) if (light is null) Plain<VertexTexture1>(); else Plain<VertexColor1Texture1>();

            // The mirror's node sits on the surface: a mirror is a plane through its slot.
            Vector3 Corner(int v, Vector3 origin) => g.Vertices[v] + origin;
            var middle = new Vector3(surface.Areas.Values.Average(a => (a.Min.X + a.Max.X) / 2), surface.Areas.Values.Average(a => (a.Min.Y + a.Max.Y) / 2), surface.Areas.Values.Average(a => (a.Min.Z + a.Max.Z) / 2));
            var (first, from) = surface.Faces[0];
            middle -= surface.Normal * Vector3.Dot(surface.Normal, middle - Corner(g.FaceVertices(g.Faces[first])[0], from));
            var mesh = new MeshParts<VertexTexture1>(mirror, materials, options.SplitTransparent);
            var prim = mesh.UsePrimitive(look.Ripples);
            foreach (var (fi, origin) in surface.Faces)
            {
                var ti = g.TexInfos[g.Faces[fi].TexInfo];
                var td = g.TexDatas[ti.TexData];
                var built = g.FaceVertices(g.Faces[fi]).Select(v => (P: Corner(v, origin), Uv: TexCoord(ti, td, g.Vertices[v]) * look.Repeat))
                    .Select(v => V<VertexTexture1>(Pos(v.P - middle), Dir(surface.Normal), look.UnitsPerTile > 0 ? new Vector2(v.P.X, -v.P.Y) / look.UnitsPerTile : v.Uv, Vector4.One)).ToArray();
                var tris = g.TriangulateFace(g.Faces[fi]);
                for (var i = 0; i + 2 < tris.Length; i += 3) { prim.AddTriangle(built[tris[i]], built[tris[i + 2]], built[tris[i + 1]]); triangles++; }
            }
            mesh.AddTo(scene, Placed(root, mirror, Matrix4x4.CreateTranslation(Pos(middle))));
            meshes++; instances++;
            waters.Add(new(plain, mirror, [middle.X, middle.Y, middle.Z], [surface.Normal.X, surface.Normal.Y, surface.Normal.Z],
                [.. surface.Areas.Values.SelectMany(a => new[] { a.Min.X, a.Min.Y, a.Min.Z, a.Max.X, a.Max.Y, a.Max.Z })], [look.Tint.X, look.Tint.Y, look.Tint.Z], look.Strength, look.Ripple, look.Water));

            void Plain<TM>() where TM : struct, IVertexMaterial
            {
                var parts = new MeshParts<TM>(plain, materials, options.SplitTransparent);
                triangles += BrushFaces(g, surface.Faces.Select(f => f.Face), _ => parts, light);
                parts.AddTo(scene, root.CreateNode(plain));
                meshes++; instances++;
            }
        }
    }
}

public sealed partial class GltfMaterials
{
    /// <param name="Ripples">Carries the normal map as its base colour, if the game has it.</param>
    /// <param name="UnitsPerTile">How much of the map one tile of the normal map covers; 0 = as the map's own texture, <paramref name="Repeat"/> times.</param>
    internal sealed record WaterLook(MaterialBuilder Ripples, Vector3 Tint, float Strength, float Ripple, float UnitsPerTile, float Repeat, bool Water);

    /// <summary>Between a little below one's feet and nearly all at the horizon.</summary>
    const float WaterStrength = 0.6f;

    internal bool IsWater(string name) => LoadVmt(name)?.Shader.Equals("water", StringComparison.OrdinalIgnoreCase) == true;

    readonly Dictionary<string, WaterLook?> reflections = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// What a material reflects, null when it doesn't reflect the scene: only `_rt_WaterReflection` does, and the engine draws none for water marked cheap.
    /// $reflectamount is no strength: it says how far the bumps bend the picture (SDK 2013 Water_ps2x.fxc), and flowing water takes $flow_bumpstrength of its normals.
    /// LightmappedReflective (polished floors, mirrors) says how strong it gets at a flat angle.
    /// </summary>
    internal WaterLook? Reflection(string name)
    {
        if (reflections.TryGetValue(name, out var known)) return known;
        if (LoadVmt(name) is not { } vmt || vmt["$reflecttexture"]?.StartsWith("_rt_", StringComparison.OrdinalIgnoreCase) != true) return reflections[name] = null;
        float Number(string key, float fallback) => vmt.TryGetFloat(key, out var v) ? v : fallback;
        var water = vmt.Shader.Equals("water", StringComparison.OrdinalIgnoreCase);
        if (water ? vmt.GetBool("$forcecheap") || vmt["$abovewater"] == "0" : !IsReflective(vmt)) return reflections[name] = null;
        var flows = water && vmt["$flowmap"] is not null;
        var ripple = Math.Clamp(Number("$reflectamount", 0.8f) * (flows ? Number("$flow_bumpstrength", 1) : 1), 0, 2);
        var ripples = new MaterialBuilder($"{name} (ripples)").WithMetallicRoughnessShader().WithMetallicRoughness(0f, 0.9f);
        // Resonite's import without lit materials drops normal maps, so it comes as an ordinary texture.
        if (ripple > 0 && vmt["$normalmap"] is { } map && Image(map, "$normalmap", keepAlpha: false, flipGreen: true) is { } image) ripples.WithChannelImage(KnownChannel.BaseColor, image);
        var scale = vmt["$scale"]?.Trim('[', ']', '"', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries) is [var first, ..] && float.TryParse(first, NumberStyles.Float, CultureInfo.InvariantCulture, out var s) && s > 0 ? s : 1;
        return reflections[name] = new(ripples, ParseColor(vmt["$reflecttint"]) ?? Vector3.One, water ? WaterStrength : Math.Clamp(Number("$maxreflectivity", 0.2f), 0.02f, 0.95f), ripple,
            flows ? Math.Max(0, Number("$flow_normaluvscale", 0)) : 0, scale, water);
    }
}
