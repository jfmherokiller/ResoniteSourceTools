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

    readonly Dictionary<string, List<(Vector3[] Look, MeshParts? Mesh, Vector3 Base)>> variants = new(StringComparer.OrdinalIgnoreCase);
    long built;

    /// <param name="mean">With <paramref name="moves"/>: <see cref="MovableLight.Base"/> of the mesh.</param>
    public MeshParts? Mesh(string key, int triangles, Vector3 centre, Vector3 origin, Func<Vector3, Vector3> rotate, Func<Func<Vector3, Vector4>, MeshParts?> build, bool moves, out Vector3 mean)
    {
        var world = Shader(centre, origin, moves, out mean);
        if (moves) key += "|moves";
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
        if (best >= 0 && (difference <= Tolerance || built + triangles > TriangleBudget)) { mean = list[best].Base; return list[best].Mesh; }
        built += triangles;
        var mesh = build(Shade);
        list.Add((look, mesh, mean));
        return mesh;
    }

    public Vector4 Encode(Vector3 linear) => light.Encode(linear);

    /// <summary>What the lamps of one style add to a prop, by world normal; null when it's less than <paramref name="least"/>.</summary>
    public Func<Vector3, Vector4>? Lamp(Vector3 centre, int style, float least)
    {
        if (tree.LampsAt(centre, s => s == style) is not { } cube || cube.Sides.Max(s => MathF.Max(s.X, MathF.Max(s.Y, s.Z))) * options.LightingScale < least) return null;
        return n => light.Encode(cube.Evaluate(n));
    }

    /// <summary>Linear light at a place, from all sides, as it ends up on the screen.</summary>
    public Vector3 Mean(Vector3 centre, Vector3 origin) => (tree.LightOf(centre, origin, light.StyleOn)?.Mean ?? Vector3.One) * options.LightingScale;

    /// <summary>COLOR_0 by world normal for a prop.</summary>
    public Func<Vector3, Vector4> Shader(Vector3 centre, Vector3 origin) => Shader(centre, origin, false, out _);

    /// <param name="moves">Its light will follow it (<see cref="MovableLight"/>).</param>
    public Func<Vector3, Vector4> Shader(Vector3 centre, Vector3 origin, bool moves, out Vector3 mean)
    {
        var cube = tree.LightOf(centre, origin, light.StyleOn);
        mean = Vector3.One;
        if (moves && cube is not null) cube = MovableLight.Bake(cube, out mean);
        return n => cube is null ? MapLighting.FullBright(options) : light.Encode(cube.Evaluate(n));
    }
}
