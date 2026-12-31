using System.Numerics;
using SourceEntities;
using SourceFormats;

namespace SourceGltf;

/// <summary>
/// How much of a glow the engine would show: it looks how many pixels of a small patch at the glow's middle (GlowProxySize) can be seen, and dims the whole glow by that
/// (StandardGlowBlend, PixelVisibility_FractionVisible). A lamp sunk into a housing, such as those of INFRA's fuses, only gives a faint one. Here it's worked out once, for somebody who
/// looks at it from a good side.
/// </summary>
public sealed partial class GltfExporter
{
    const float GlowSight = 24; // units around a glow in which things may hide it
    /// <summary>For glows nobody could see: a mistake here shouldn't make a lamp's glow vanish.</summary>
    const float LeastGlow = 0.1f;

    internal sealed record Hider(Vector3 Middle, float Size, Func<List<(Vector3 A, Vector3 B, Vector3 C)>> Triangles);

    static readonly Vector3[] Ways = [.. Enumerable.Range(0, 32).Select(i =>
    {
        var z = 1 - (i + 0.5f) * 2 / 32;
        var (sin, cos) = MathF.SinCos(i * 2.399963f);
        return new Vector3(MathF.Sqrt(1 - z * z) * cos, MathF.Sqrt(1 - z * z) * sin, z);
    })];

    List<Hider> Hiders(EntityLump lump, StaticPropLump? statics)
    {
        var found = new List<Hider>();
        void Add(string mdl, bool posed, string? sequence, int skin, Vector3 origin, Vector3 angles, Vector3 scale)
        {
            if (Prop(mdl, posed, sequence) is not { } prop) return;
            List<(Vector3, Vector3, Vector3)>? made = null;
            found.Add(new(origin + Rotate(angles, prop.Centre * scale), prop.Size * MathF.Max(scale.X, MathF.Max(scale.Y, scale.Z)), () =>
            {
                if (made is not null) return made;
                made = [];
                var mats = prop.Model.ResolveMaterials(fs, skin);
                foreach (var g in prop.Geometry)
                    foreach (var m in g.Meshes)
                    {
                        if (m.Material >= 0 && m.Material < mats.Count && (materials.GetBaked(mats[m.Material]) is not { } mat || materials.BlendNode(mat) is not null)) continue;
                        Vector3 At(int i) => origin + Rotate(angles, g.Vertices[i].Position * scale);
                        for (var i = 0; i + 2 < m.Indices.Length; i += 3) made.Add((At(m.Indices[i]), At(m.Indices[i + 1]), At(m.Indices[i + 2])));
                    }
                return made;
            }));
        }
        foreach (var e in lump.Entities)
            if (ModelKey(e) is { } key && key.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase) && !IsCharacter(e) && e.Get("rendermode") != "10" && e.Get("StartDisabled") != "1" && e.TryGetVector("origin", out var origin))
            {
                e.TryGetVector("angles", out var angles);
                Add(key, true, DefaultAnim(e), int.TryParse(e.Get("skin"), out var skin) ? skin : 0, origin, angles, Vector3.One);
            }
        foreach (var p in statics?.Props ?? [])
            if ((p.Flags & StaticProp.FlagNoDraw) == 0 && statics!.ModelName(p) is { Length: > 0 } name) Add(name, false, null, p.Skin, p.Origin, p.Angles, p.Scale == Vector3.Zero ? Vector3.One : p.Scale);
        return found;
    }

    internal static float Seen(Vector3 at, float patch, List<Hider> hiders, BspTree? tree)
    {
        var near = hiders.Where(h => Vector3.Distance(h.Middle, at) < h.Size + GlowSight).SelectMany(h => h.Triangles())
            .Where(t => Vector3.Distance(Nearest(t.A, t.B, t.C, at), at) < GlowSight + patch).ToArray();
        if (near.Length == 0) return 1;
        float sum = 0, squares = 0;
        foreach (var way in Ways)
        {
            if (tree is not null && tree.Trace(at, at + way * GlowSight) < 1) continue;
            var side = Vector3.Normalize(Vector3.Cross(way, MathF.Abs(way.Z) < 0.9f ? Vector3.UnitZ : Vector3.UnitX));
            var up = Vector3.Cross(side, way);
            int free = 0, all = 0;
            for (var y = -2; y <= 2; y++)
                for (var x = -2; x <= 2; x++)
                {
                    all++;
                    var from = at + (side * x + up * y) * (patch / 5);
                    if (!Array.Exists(near, t => Hides(from, way, t.A, t.B, t.C))) free++;
                }
            var share = (float)free / all;
            sum += share;
            squares += share * share;
        }
        return sum > 0 ? squares / sum : 0;
    }

    /// <summary>Whether a triangle lies before a point for somebody looking from <paramref name="way"/>. One seen from behind isn't drawn.</summary>
    static bool Hides(Vector3 from, Vector3 way, Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 e1 = b - a, e2 = c - a, h = Vector3.Cross(way, e2);
        var det = Vector3.Dot(e1, h);
        // Clockwise from the front.
        if (MathF.Abs(det) < 1e-9f || Vector3.Dot(Vector3.Cross(e2, e1), way) <= 0) return false;
        var s = from - a;
        var u = Vector3.Dot(s, h) / det;
        if (u is < 0 or > 1) return false;
        var q = Vector3.Cross(s, e1);
        var v = Vector3.Dot(way, q) / det;
        if (v < 0 || u + v > 1) return false;
        return Vector3.Dot(e2, q) / det is > 0.01f and < GlowSight;
    }

    /// <summary>Roughly: the nearest point of the triangle's box.</summary>
    static Vector3 Nearest(Vector3 a, Vector3 b, Vector3 c, Vector3 p) => Vector3.Clamp(p, Vector3.Min(a, Vector3.Min(b, c)), Vector3.Max(a, Vector3.Max(b, c)));
}
