using System.Numerics;
using System.Text.RegularExpressions;
using SharpGLTF.Scenes;
using SourceFormats;
using SourceFormats.Textures;

namespace SourceGltf;

/// <summary>A picture of the surroundings that the map's author placed (env_cubemap) and that comes inside the map.</summary>
/// <param name="Node">Its node, in the middle of where it counts.</param>
/// <param name="Size">Extent of that place, map units and axes.</param>
/// <param name="Side">Texels along a side of the first level.</param>
/// <param name="Light">Every level from sharp to blurred (each half the size), six sides (+X, -X, +Y, -Y, +Z, -Z of the map, as Direct3D lays them out), rows, texels: linear light as RGBE.</param>
public sealed record Reflection(string Node, float[] Size, int Side, byte[] Light);

public sealed partial class GltfExporter
{
    public const string ReflectionNode = "source reflection ";
    const int CubemapLump = 42, LargestCube = 64;

    /// <summary>The last map's pictures of the surroundings, for what shines.</summary>
    public IReadOnlyList<Reflection> Reflections { get; private set; } = [];

    [GeneratedRegex(@"_(-?\d+)_(-?\d+)_(-?\d+)$")]
    private static partial Regex PatchedFor();

    void FindReflections(BspFile bsp, BspGeometry g, string mapName, bool hdr, NodeBuilder root)
    {
        var data = bsp.Lump(CubemapLump);
        var places = new List<Vector3>();
        for (var i = 0; i + 16 <= data.Length && places.Count < 1024; i += 16) places.Add(new(BitConverter.ToInt32(data, i), BitConverter.ToInt32(data, i + 4), BitConverter.ToInt32(data, i + 8)));
        places = [.. places.Distinct()];
        // vbsp says for every shiny face which one it chose: in the name of its material.
        var reach = new Dictionary<Vector3, (Vector3 Low, Vector3 High)>();
        for (var f = 0; f < g.Models[0].NumFaces; f++)
        {
            var face = g.Faces[g.Models[0].FirstFace + f];
            if (face.TexInfo < 0 || face.TexInfo >= g.TexInfos.Length || PatchedFor().Match(g.TexDatas[g.TexInfos[face.TexInfo].TexData].Name) is not { Success: true } m) continue;
            var at = new Vector3(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value));
            foreach (var v in g.FaceVertices(face))
                reach[at] = reach.TryGetValue(at, out var r) ? (Vector3.Min(r.Low, g.Vertices[v]), Vector3.Max(r.High, g.Vertices[v])) : (g.Vertices[v], g.Vertices[v]);
        }
        var found = new Reflection?[places.Count];
        var names = places.Select(p => $"materials/maps/{mapName}/c{(int)p.X}_{(int)p.Y}_{(int)p.Z}").ToArray();
        // The pictures that go with the light that's used. Black Mesa and INFRA only have HDR light, and black LDR pictures.
        var files = names.Select(n => (hdr ? Read(n + ".hdr.vtf") : null) ?? Read(n + ".vtf")).ToArray();
        Parallel.For(0, places.Count, i =>
        {
            if (files[i] is not { } file) return;
            try
            {
                if (ManagedVtf.DecodeCube(file, LargestCube) is not var (sides, size) || size < 4) return;
                var p = places[i];
                // Nobody chose it: props may still be near.
                var (low, high) = reach.TryGetValue(p, out var r) ? (Vector3.Min(r.Low, p - new Vector3(32)), Vector3.Max(r.High, p + new Vector3(32))) : (p - new Vector3(128), p + new Vector3(128));
                (low, high) = (Vector3.Max(low, p - new Vector3(1024)), Vector3.Min(high, p + new Vector3(1024)));
                var middle = (low + high) / 2;
                lock (found) root.CreateNode(FormattableString.Invariant($"{ReflectionNode}{i}")).WithLocalTranslation(Pos(middle));
                found[i] = new($"{ReflectionNode}{i}", [high.X - low.X, high.Y - low.Y, high.Z - low.Z], size, CubeLight.Pack(CubeLight.Blur(sides, size)));
            }
            catch (Exception e) when (e is InvalidDataException or NotSupportedException) { lock (found) warnings.Add($"{names[i]}: {e.Message}"); }
        });
        // All black: never built. Nothing to reflect then, and what reflects would only catch the lights of the world the map stands in.
        Reflections = found.OfType<Reflection>().Any(r => r.Light.AsSpan().ContainsAnyExcept((byte)0)) ? [.. found.OfType<Reflection>()] : [];

        byte[]? Read(string path)
        {
            using var file = fs.Open(path);
            if (file is null) return null;
            using var all = new MemoryStream();
            file.CopyTo(all);
            return all.ToArray();
        }
    }
}

/// <summary>Blurs a cubemap for rough surfaces, as Unity expects it: level l is for the roughness r with 6 r (1.7 - 0.7 r) = l.</summary>
static class CubeLight
{
    /// <summary>Direction of a texel; the layout of Direct3D, in which Source looks its cubemaps up with directions of the map.</summary>
    public static Vector3 Direction(int side, float u, float v)
    {
        (u, v) = (2 * u - 1, 2 * v - 1);
        return Vector3.Normalize(side switch { 0 => new(1, -v, -u), 1 => new(-1, -v, u), 2 => new(u, 1, v), 3 => new(u, -1, -v), 4 => new(u, -v, 1), _ => new(-u, -v, -1) });
    }

    static Vector3[][] Half(Vector3[][] sides, int size)
    {
        var n = size / 2;
        return [.. sides.Select(s =>
        {
            var to = new Vector3[n * n];
            for (var y = 0; y < n; y++) for (var x = 0; x < n; x++) to[y * n + x] = (s[2 * y * size + 2 * x] + s[2 * y * size + 2 * x + 1] + s[(2 * y + 1) * size + 2 * x] + s[(2 * y + 1) * size + 2 * x + 1]) / 4;
            return to;
        })];
    }

    public static List<Vector3[][]> Blur(Vector3[][] sharp, int size)
    {
        var levels = new List<Vector3[][]> { sharp };
        // What a level gathers from doesn't need to be larger than 16 x 16.
        var (from, n) = (sharp, size);
        while (n > 16) (from, n) = (Half(from, n), n / 2);
        var rays = new (Vector3 Way, Vector3 Light, float Weight)[6 * n * n];
        for (var side = 0; side < 6; side++)
            for (var y = 0; y < n; y++)
                for (var x = 0; x < n; x++)
                {
                    float u = (x + 0.5f) / n, v = (y + 0.5f) / n;
                    var out2 = 1 + (2 * u - 1) * (2 * u - 1) + (2 * v - 1) * (2 * v - 1);
                    rays[(side * n + y) * n + x] = (Direction(side, u, v), from[side][y * n + x], 1 / (out2 * MathF.Sqrt(out2))); // solid angle
                }
        for (var level = 1; size >> level > 0; level++)
        {
            var share = Math.Min(1, level / 6f);
            var rough = (1.7f - MathF.Sqrt(1.7f * 1.7f - 2.8f * share)) / 1.4f;
            var alpha = MathF.Max(rough * rough, 0.02f);
            var a2 = alpha * alpha;
            var m = size >> level;
            var to = new Vector3[6][];
            for (var side = 0; side < 6; side++)
            {
                to[side] = new Vector3[m * m];
                for (var y = 0; y < m; y++)
                    for (var x = 0; x < m; x++)
                    {
                        var way = Direction(side, (x + 0.5f) / m, (y + 0.5f) / m);
                        var (sum, weight) = (Vector3.Zero, 0f);
                        foreach (var (w, light, solid) in rays)
                        {
                            var cos = Vector3.Dot(way, w);
                            if (cos <= 0) continue;
                            // Seen straight on: the half vector is half way, so its cosine squared is (1 + cos) / 2.
                            var d = (1 + cos) / 2 * (a2 - 1) + 1;
                            var by = a2 / (d * d) * cos * solid;
                            sum += light * by;
                            weight += by;
                        }
                        to[side][y * m + x] = sum / weight;
                    }
            }
            levels.Add(to);
        }
        return levels;
    }

    public static byte[] Pack(List<Vector3[][]> levels)
    {
        var data = new List<byte>();
        foreach (var level in levels)
            foreach (var side in level)
                foreach (var c in side)
                {
                    var most = MathF.Max(c.X, MathF.Max(c.Y, c.Z));
                    if (most < 1e-6f) { data.AddRange([0, 0, 0, 0]); continue; }
                    var e = Math.Clamp((int)MathF.Floor(MathF.Log2(most)) + 1, -100, 100);
                    var by = 255.99f / MathF.Pow(2, e);
                    data.AddRange([(byte)Math.Min(255, c.X * by), (byte)Math.Min(255, c.Y * by), (byte)Math.Min(255, c.Z * by), (byte)(e + 128)]);
                }
        return [.. data];
    }
}
