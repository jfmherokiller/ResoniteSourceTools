using System.Numerics;
using SourceFormats;

namespace SourceGltf;

/// <summary>
/// Props lit like the engine lights models without baked vertices: one light sample per prop, shaded per vertex normal into COLOR_0. Props of one model
/// whose light looks the same share a mesh; past <see cref="TriangleBudget"/> each new prop takes the closest mesh that exists.
/// </summary>
internal sealed class PropLight(BspTree tree, MapLighting light, GltfExportOptions options)
{
    /// <summary>Largest per-channel difference (sRGB, 0-1) between props that share a mesh.</summary>
    const float Tolerance = 0.04f;
    const int TriangleBudget = 600_000;

    static readonly Vector3[] Probes = [.. from x in new[] { -1f, 0, 1 } from y in new[] { -1f, 0, 1 } from z in new[] { -1f, 0, 1 }
                                            where x != 0 || y != 0 || z != 0 select Vector3.Normalize(new(x, y, z))];

    readonly Dictionary<string, List<(Vector3[] Look, MeshParts? Mesh)>> variants = new(StringComparer.OrdinalIgnoreCase);
    long built;

    public MeshParts? Mesh(string key, int triangles, Vector3 centre, Vector3 origin, Func<Vector3, Vector3> rotate, Func<Func<Vector3, Vector4>, MeshParts?> build)
    {
        var world = Shader(centre, origin);
        Vector4 Shade(Vector3 n) => world(rotate(n));
        var look = Probes.Select(p => { var c = Shade(p); return new Vector3(c.X, c.Y, c.Z); }).ToArray();
        if (!variants.TryGetValue(key, out var list)) variants[key] = list = [];
        var (best, difference) = (-1, float.MaxValue);
        for (var i = 0; i < list.Count; i++)
        {
            var d = 0f;
            for (var k = 0; k < look.Length && d < difference; k++) { var v = Vector3.Abs(list[i].Look[k] - look[k]); d = MathF.Max(d, MathF.Max(v.X, MathF.Max(v.Y, v.Z))); }
            if (d < difference) (best, difference) = (i, d);
        }
        if (best >= 0 && (difference <= Tolerance || built + triangles > TriangleBudget)) return list[best].Mesh;
        built += triangles;
        var mesh = build(Shade);
        list.Add((look, mesh));
        return mesh;
    }

    public Vector4 Encode(Vector3 linear) => light.Encode(linear);

    /// <summary>COLOR_0 by world normal for a prop.</summary>
    public Func<Vector3, Vector4> Shader(Vector3 centre, Vector3 origin)
    {
        var cube = Sample(centre, origin);
        return n => cube is null ? MapLighting.FullBright(options) : light.Encode(cube.Evaluate(n));
    }

    /// <summary>Light at the prop's middle; when that is inside a wall, a little above its origin, else whatever leaf holds samples.</summary>
    AmbientCube? Sample(Vector3 centre, Vector3 origin)
    {
        Vector3[] points = [centre, origin + new Vector3(0, 0, 8), origin + new Vector3(0, 0, 32), origin - new Vector3(0, 0, 16)];
        foreach (var p in points)
            if (!tree.IsSolid(p) && tree.LightAt(p, light.StyleOn) is { } cube) return cube;
        return tree.LightAt(centre, light.StyleOn);
    }
}
