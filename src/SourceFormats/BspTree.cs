using System.Numerics;
using SourceFormats.Models;

namespace SourceFormats;

/// <summary>dnode_t: children are node indices, or -(leaf + 1).</summary>
public readonly record struct BspNode(int PlaneNum, int Front, int Back);

/// <summary>dleaf_t: what lighting and area queries need.</summary>
public readonly record struct BspLeaf(int Contents, int Cluster, int Area, Vector3 Mins, Vector3 Maxs, int FirstBrush, int BrushCount)
{
    public const int ContentsSolid = 1;
    public bool IsSolid => (Contents & ContentsSolid) != 0;
}

/// <summary>dworldlight_t types (emittype_t).</summary>
public enum WorldLightType { Surface, Point, Spot, Sky, Quake, SkyAmbient }

/// <summary>dworldlight_t: a light vrad left for models; intensity is on the lightmap scale (1 = full).</summary>
public readonly record struct WorldLight(Vector3 Origin, Vector3 Intensity, Vector3 Normal, WorldLightType Type, int Style, float StopDot, float StopDot2,
    float Exponent, float Radius, float Constant, float Linear, float Quadratic, bool InAmbientCube)
{
    /// <summary>From here on styles aren't vrad's but a host's own lamps, which fade out towards their <see cref="Radius"/> instead of ending there.</summary>
    public const int OwnStyles = 1000;
}

/// <summary>Light from six directions (Source +x, -x, +y, -y, +z, -z), linear RGB.</summary>
public sealed class AmbientCube
{
    public Vector3[] Sides { get; } = new Vector3[6];

    public Vector3 Mean => (Sides[0] + Sides[1] + Sides[2] + Sides[3] + Sides[4] + Sides[5]) / 6;

    /// <summary>Engine evaluation: each axis' side weighted by the squared normal component.</summary>
    public Vector3 Evaluate(Vector3 n) =>
        n.X * n.X * Sides[n.X >= 0 ? 0 : 1] + n.Y * n.Y * Sides[n.Y >= 0 ? 2 : 3] + n.Z * n.Z * Sides[n.Z >= 0 ? 4 : 5];
}

/// <summary>
/// The BSP tree of a map: point → leaf/area, line-of-sight against world brushes, and the light vrad stored for models (leaf ambient cubes and
/// world lights). Layouts: SDK 2013 public/bspfile.h; Strata's wide nodes (48 bytes) and leaves (56 bytes, lump v2) per bsp_tool strata.py.
/// </summary>
public sealed class BspTree
{
    public required BspPlane[] Planes { get; init; }
    public required BspNode[] Nodes { get; init; }
    public required BspLeaf[] Leaves { get; init; }
    /// <summary>LUMP_LEAFBRUSHES: brush indices, in runs per leaf.</summary>
    public required int[] LeafBrushes { get; init; }
    public required WorldLight[] Lights { get; set; }
    /// <summary>Ambient samples per leaf: world position and cube.</summary>
    public required (Vector3 Position, AmbientCube Cube)[][] Ambient { get; init; }
    /// <summary>Polygons of the sky-textured world faces; the sun shines in through them.</summary>
    public required (BspPlane Plane, Vector3[] Points)[] SkyFaces { get; init; }

    public bool HasLight => Lights.Length > 0 || Ambient.Any(a => a.Length > 0);

    public static BspTree Read(BspFile bsp, BspGeometry g, bool hdr = true)
    {
        var name = bsp.Name;
        var nodeData = bsp.Lump(BspLumpId.Nodes);
        var nodeStride = bsp.LumpVersion(BspLumpId.Nodes) >= 1 ? 48 : 32;
        var nodes = Records(nodeData, nodeStride, $"{name} nodes", (v, o) => new BspNode(v.I32(o), v.I32(o + 4), v.I32(o + 8)));
        var leafVersion = bsp.LumpVersion(BspLumpId.Leafs);
        var leafData = bsp.Lump(BspLumpId.Leafs);
        var leaves = leafVersion >= 2
            ? Records(leafData, 56, $"{name} leaves", (v, o) => new BspLeaf(v.I32(o), v.I32(o + 4), v.I32(o + 8) & 0x1FFFF, v.Vec3(o + 12), v.Vec3(o + 24), v.I32(o + 44), v.I32(o + 48)))
            : Records(leafData, leafVersion == 0 ? 56 : 32, $"{name} leaves", (v, o) => new BspLeaf(v.I32(o), v.I16(o + 4), v.U16(o + 6) & 0x1FF, Short3(v, o + 8), Short3(v, o + 14), v.U16(o + 24), v.U16(o + 26)));

        // Follow the lightmaps: HDR-only maps (INFRA) still carry an LDR ambient lump, but it is all zeros.
        if (!g.LightingLdr.IsEmpty || !g.LightingHdr.IsEmpty) hdr = g.LitFaces(hdr).Lighting.Lump == BspLumpId.LightingHdr;
        bool Has(int lump) => bsp.LumpLength(lump) > 0;
        var ambient = leafVersion == 0
            // v19 maps keep one cube inside each leaf.
            ? leaves.Select((l, i) => l.IsSolid ? [] : new[] { ((l.Mins + l.Maxs) / 2, Cube(new BinaryView(leafData, $"{name} leaves"), i * 56L + 30)) }).ToArray()
            : Has(BspLumpId.LeafAmbientHdr) && (hdr || !Has(BspLumpId.LeafAmbient)) ? ReadAmbient(bsp, leaves, BspLumpId.LeafAmbientIndexHdr, BspLumpId.LeafAmbientHdr)
            : ReadAmbient(bsp, leaves, BspLumpId.LeafAmbientIndex, BspLumpId.LeafAmbient);
        var lights = Has(BspLumpId.WorldLightsHdr) && (hdr || !Has(BspLumpId.WorldLights)) ? BspLumpId.WorldLightsHdr : BspLumpId.WorldLights;

        var wideBrushes = bsp.LumpVersion(BspLumpId.LeafBrushes) >= 1;
        var leafBrushes = Records(bsp.Lump(BspLumpId.LeafBrushes), wideBrushes ? 4 : 2, $"{name} leaf brushes", (v, o) => wideBrushes ? v.I32(o) : v.U16(o));

        var world = g.Models.Count > 0 ? g.Models[0] : default;
        var sky = new List<(BspPlane, Vector3[])>();
        for (var i = world?.FirstFace ?? 0; world is not null && i < world.FirstFace + world.NumFaces && i < g.Faces.Length; i++)
        {
            var f = g.Faces[i];
            if (f.TexInfo < 0 || f.TexInfo >= g.TexInfos.Length || (g.TexInfos[f.TexInfo].Flags & (BspTexInfo.SurfSky | BspTexInfo.SurfSky2D)) == 0) continue;
            sky.Add((g.Planes[f.PlaneNum], g.FaceVertices(f).Select(v => g.Vertices[v]).ToArray()));
        }
        return new BspTree { Planes = g.Planes, Nodes = nodes, Leaves = leaves, LeafBrushes = leafBrushes, Ambient = ambient, Lights = ReadLights(bsp, lights), SkyFaces = [.. sky] };
    }

    static Vector3 Short3(BinaryView v, long o) => new(v.I16(o), v.I16(o + 2), v.I16(o + 4));

    static AmbientCube Cube(BinaryView v, long o)
    {
        var cube = new AmbientCube();
        for (var i = 0; i < 6; i++) cube.Sides[i] = BspLightmaps.Decode(v.Span(o + i * 4, 4)) * 255; // vrad writes cubes on a 0-1 scale, lightmaps on 0-255 (ColorRGBExp32ToVector)
        return cube;
    }

    static T[] Records<T>(byte[] data, int stride, string what, Func<BinaryView, long, T> read)
    {
        if (data.Length % stride != 0) throw new InvalidDataException($"{what}: lump is {data.Length} bytes, not a multiple of {stride}");
        var view = new BinaryView(data, what);
        var result = new T[data.Length / stride];
        for (var i = 0; i < result.Length; i++) result[i] = read(view, (long)i * stride);
        return result;
    }

    static (Vector3, AmbientCube)[][] ReadAmbient(BspFile bsp, BspLeaf[] leaves, int indexLump, int sampleLump)
    {
        var result = new (Vector3, AmbientCube)[leaves.Length][];
        Array.Fill(result, []);
        byte[] index = bsp.Lump(indexLump), samples = bsp.Lump(sampleLump);
        if (index.Length == 0 || samples.Length == 0 || leaves.Length == 0) return result;
        var stride = index.Length / leaves.Length; // two ushorts, or two uints on Strata
        if (index.Length % leaves.Length != 0 || stride is not (4 or 8)) throw new InvalidDataException($"{bsp.Name}: ambient index ({index.Length} bytes) doesn't fit {leaves.Length} leaves");
        var iv = new BinaryView(index, $"{bsp.Name} ambient index");
        var sv = new BinaryView(samples, $"{bsp.Name} ambient samples");
        for (var i = 0; i < leaves.Length; i++)
        {
            // Solid leaves point at a neighbour's samples (vrad leaf_ambient_lighting.cpp).
            var (count, first) = stride == 4 ? (iv.U16(i * 4L), iv.U16(i * 4L + 2)) : (iv.I32(i * 8L), iv.I32(i * 8L + 4));
            if (count <= 0 || first < 0 || ((long)first + count) * 28 > samples.Length) continue;
            var leaf = leaves[i];
            var list = new (Vector3, AmbientCube)[count];
            for (var k = 0; k < count; k++)
            {
                var o = (first + k) * 28L;
                list[k] = (leaf.Mins + (leaf.Maxs - leaf.Mins) * new Vector3(sv.U8(o + 24), sv.U8(o + 25), sv.U8(o + 26)) / 255f, Cube(sv, o));
            }
            result[i] = list;
        }
        return result;
    }

    static WorldLight[] ReadLights(BspFile bsp, int lump)
    {
        var data = bsp.Lump(lump);
        // The Portal 2 branch adds a shadow offset after the normal and marks it with lump version 1.
        var wide = bsp.LumpVersion(lump) >= 1;
        var stride = wide ? 100 : 88;
        if (data.Length % stride != 0 && data.Length % (188 - stride) == 0) { wide = !wide; stride = 188 - stride; }
        return Records(data, stride, $"{bsp.Name} world lights", (v, o) =>
        {
            var p = o + (wide ? 48 : 36);
            return new WorldLight(v.Vec3(o), v.Vec3(o + 12), v.Vec3(o + 24), (WorldLightType)v.I32(p + 4), v.I32(p + 8), v.F32(p + 12), v.F32(p + 16),
                v.F32(p + 20), v.F32(p + 24), v.F32(p + 28), v.F32(p + 32), v.F32(p + 36), (v.I32(p + 40) & 1) != 0);
        });
    }

    // ---- queries ----

    /// <summary>Leaf index at a point; -1 without a usable tree.</summary>
    public int FindLeaf(Vector3 p)
    {
        if (Nodes.Length == 0) return -1;
        var n = 0;
        for (var guard = 0; guard <= Nodes.Length; guard++)
        {
            if (n < 0) return -(n + 1) < Leaves.Length ? -(n + 1) : -1;
            if (n >= Nodes.Length || (uint)Nodes[n].PlaneNum >= (uint)Planes.Length) return -1;
            var plane = Planes[Nodes[n].PlaneNum];
            n = Vector3.Dot(plane.Normal, p) - plane.Distance >= 0 ? Nodes[n].Front : Nodes[n].Back;
        }
        return -1;
    }

    public bool IsSolid(Vector3 p) => FindLeaf(p) is var l && l >= 0 && Leaves[l].IsSolid;

    /// <summary>Fraction of the way from <paramref name="a"/> to <paramref name="b"/> where the line enters solid; 1 = clear. Displacements and props don't block.</summary>
    public float Trace(Vector3 a, Vector3 b) => Nodes.Length == 0 ? 1 : Trace(0, a, b, 0, 1, 0);

    float Trace(int n, Vector3 a, Vector3 b, float t0, float t1, int depth)
    {
        while (true)
        {
            if (n < 0) return -(n + 1) < Leaves.Length && Leaves[-(n + 1)].IsSolid ? t0 : 1;
            if (n >= Nodes.Length || (uint)Nodes[n].PlaneNum >= (uint)Planes.Length || depth++ > 4096) return 1;
            var node = Nodes[n];
            var plane = Planes[node.PlaneNum];
            float da = Vector3.Dot(plane.Normal, a) - plane.Distance, db = Vector3.Dot(plane.Normal, b) - plane.Distance;
            float d0 = da + (db - da) * t0, d1 = da + (db - da) * t1;
            if (d0 >= 0 && d1 >= 0) { n = node.Front; continue; }
            if (d0 < 0 && d1 < 0) { n = node.Back; continue; }
            var mid = Math.Clamp(da / (da - db), t0, t1);
            var near = Trace(d0 >= 0 ? node.Front : node.Back, a, b, t0, mid, depth);
            if (near < 1) return near;
            (n, t0) = (d0 >= 0 ? node.Back : node.Front, mid);
        }
    }

    bool Visible(Vector3 from, Vector3 to)
    {
        var length = Vector3.Distance(from, to);
        return length < 1 || Trace(from, to) * length >= length - 1; // lights sit on surfaces
    }

    public bool SeesSky(Vector3 from, Vector3 toward)
    {
        var end = from + toward * 65536;
        var t = Trace(from, end);
        if (t >= 1) return true;
        var hit = Vector3.Lerp(from, end, t);
        foreach (var (plane, pts) in SkyFaces)
        {
            if (MathF.Abs(Vector3.Dot(plane.Normal, hit) - plane.Distance) > 2) continue;
            bool pos = false, neg = false;
            for (var i = 0; i < pts.Length; i++)
            {
                var edge = pts[(i + 1) % pts.Length] - pts[i];
                var side = Vector3.Dot(Vector3.Cross(edge, hit - pts[i]), plane.Normal) / MathF.Max(edge.Length(), 1e-3f);
                pos |= side > 1; neg |= side < -1;
            }
            if (!(pos && neg)) return true;
        }
        return false;
    }

    /// <summary>
    /// Light at a point as the engine gathers it for a prop: the leaf's ambient samples weighted by inverse squared distance, plus every world light that
    /// reaches the point, folded into the cube. Null when the point's leaf carries no ambient data and no light reaches it.
    /// </summary>
    public AmbientCube? LightAt(Vector3 p, Func<int, bool> styleOn)
    {
        var cube = new AmbientCube();
        var leaf = FindLeaf(p);
        var any = false;
        if (leaf >= 0 && Ambient[leaf] is { Length: > 0 } samples)
        {
            float total = 0;
            foreach (var (position, c) in samples)
            {
                var w = 1 / (Vector3.DistanceSquared(position, p) + 1);
                total += w;
                for (var i = 0; i < 6; i++) cube.Sides[i] += c.Sides[i] * w;
            }
            for (var i = 0; i < 6; i++) cube.Sides[i] /= total;
            any = true;
        }
        return AddLamps(cube, p, styleOn) || any ? cube : null;
    }

    /// <summary>As <see cref="LightAt"/>, but only the lamps, without the light that is everywhere.</summary>
    public AmbientCube? LampsAt(Vector3 p, Func<int, bool> styleOn) => new AmbientCube() is var cube && AddLamps(cube, p, styleOn) ? cube : null;

    bool AddLamps(AmbientCube cube, Vector3 p, Func<int, bool> styleOn)
    {
        var any = false;
        foreach (var l in Lights)
        {
            if (l.InAmbientCube || l.Type is WorldLightType.SkyAmbient or WorldLightType.Quake || !styleOn(l.Style)) continue;
            Vector3 dir;
            float falloff;
            if (l.Type == WorldLightType.Sky) { dir = -l.Normal; falloff = 1; }
            else
            {
                var delta = l.Origin - p;
                var dist = MathF.Max(delta.Length(), 1);
                if (l.Radius > 0 && dist > l.Radius) continue;
                dir = delta / dist;
                falloff = Falloff(l, dir, dist);
            }
            if (!(falloff > 0) || !float.IsFinite(falloff)) continue;
            var color = l.Intensity * falloff;
            if (MathF.Max(color.X, MathF.Max(color.Y, color.Z)) < 1 / 512f) continue; // below one 8-bit step even in the dark
            if (!(l.Type == WorldLightType.Sky ? SeesSky(p, dir) : Visible(p, l.Origin))) continue;
            Span<float> d = [dir.X, -dir.X, dir.Y, -dir.Y, dir.Z, -dir.Z];
            for (var i = 0; i < 6; i++) if (d[i] > 0) cube.Sides[i] += color * d[i];
            any = true;
        }
        return any;
    }

    /// <summary>What one lamp gives a surface.</summary>
    public Vector3 LightOn(in WorldLight l, Vector3 p, Vector3 normal)
    {
        var delta = l.Origin - p;
        var dist = MathF.Max(delta.Length(), 1);
        var (dir, slant) = (delta / dist, Vector3.Dot(delta, normal) / dist);
        if (slant <= 0 || l.Radius > 0 && dist > l.Radius || Falloff(l, dir, dist) is not (> 0 and var f)) return Vector3.Zero;
        return Visible(p + normal * 2, l.Origin) ? l.Intensity * (f * slant) : Vector3.Zero;
    }

    /// <summary>Light of a thing: at its middle; when that is inside a wall, a little above its origin, else whatever leaf holds samples.</summary>
    public AmbientCube? LightOf(Vector3 centre, Vector3 origin, Func<int, bool> styleOn)
    {
        foreach (var p in (ReadOnlySpan<Vector3>)[centre, origin + new Vector3(0, 0, 8), origin + new Vector3(0, 0, 32), origin - new Vector3(0, 0, 16)])
            if (!IsSolid(p) && LightAt(p, styleOn) is { } cube) return cube;
        return LightAt(centre, styleOn);
    }

    /// <summary>vrad lightmap.cpp GatherSampleStandardLightSSE without the surface's own cosine.</summary>
    static float Falloff(in WorldLight l, Vector3 toLight, float dist)
    {
        var facing = -Vector3.Dot(toLight, l.Normal);
        if (l.Type == WorldLightType.Surface) return MathF.Max(facing, 0) / (dist * dist);
        var f = 1 / (l.Constant + l.Linear * dist + l.Quadratic * dist * dist);
        if (l.Style >= WorldLight.OwnStyles) { var rest = 1 - MathF.Pow(MathF.Min(dist / l.Radius, 1), 4); f *= rest * rest; }
        if (l.Type != WorldLightType.Spot) return f;
        if (facing <= l.StopDot2) return 0;
        f *= facing;
        if (facing > l.StopDot || l.StopDot <= l.StopDot2) return f;
        var fringe = Math.Clamp((facing - l.StopDot2) / (l.StopDot - l.StopDot2), 0, 1);
        return f * (l.Exponent is 0 or 1 ? fringe : MathF.Pow(fringe, l.Exponent));
    }

    /// <summary>Brushes of one model, from the leaves under its head node (brush entities have their own small trees).</summary>
    public IReadOnlyCollection<int> ModelBrushes(BspModel model)
    {
        var found = new SortedSet<int>();
        var seen = new HashSet<int>();
        var stack = new Stack<int>([model.HeadNode]);
        while (stack.TryPop(out var n))
        {
            if (!seen.Add(n)) continue;
            if (n >= 0)
            {
                if (n < Nodes.Length) { stack.Push(Nodes[n].Front); stack.Push(Nodes[n].Back); }
                continue;
            }
            if (-(n + 1) >= Leaves.Length) continue;
            var leaf = Leaves[-(n + 1)];
            for (var i = leaf.FirstBrush; i < leaf.FirstBrush + leaf.BrushCount && i < LeafBrushes.Length; i++) found.Add(LeafBrushes[i]);
        }
        return found;
    }

    /// <summary>Everything in one area (vbsp numbers disconnected rooms separately), for telling a 3D skybox room from the map.</summary>
    public Func<Vector3, bool> InArea(int area)
    {
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        foreach (var l in Leaves)
            if (l.Area == area && !l.IsSolid) { min = Vector3.Min(min, l.Mins); max = Vector3.Max(max, l.Maxs); }
        return p =>
        {
            var leaf = FindLeaf(p);
            if (leaf >= 0 && !Leaves[leaf].IsSolid) return Leaves[leaf].Area == area;
            // Points inside brushes (prop origins, displacement bases) have no area: go by the room's bounds.
            return Vector3.Clamp(p, min, max) == p;
        };
    }
}
