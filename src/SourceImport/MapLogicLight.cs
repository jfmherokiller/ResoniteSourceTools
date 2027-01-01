using System.Numerics;
using System.Runtime.InteropServices;
using SourceFormats;
using SourceGltf;

namespace SourceImport;

/// <summary>What <see cref="BspTree.LightAt"/> needs, as saved with a map, and the things whose light changes when they move.</summary>
/// <param name="Children">Of <see cref="MapLogicData.Nodes"/>: front, back; -(leaf + 1) for leaves.</param>
/// <param name="Starts">Leaf → its first sample; one more at the end.</param>
/// <param name="Solid">One byte per leaf.</param>
/// <param name="Things">Entity → middle (x, y, z, own axes) and <see cref="MovableLight.Base"/>.</param>
public sealed record LightData(byte[] Children, byte[] Solid, int[] Starts, byte[] Samples, byte[] Lights, byte[] SkyPlanes, int[] SkyCorners, byte[] SkyPoints, Dictionary<int, float[]> Things)
{
    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    struct Sample { public Vector3 At; public Colour A, B, C, D, E, F; }
    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    struct Colour { public Half R, G, B; }

    static byte[] Pack<T>(T[] v) where T : unmanaged => MemoryMarshal.AsBytes<T>(v).ToArray();
    static T[] Unpack<T>(byte[] b) where T : unmanaged => MemoryMarshal.Cast<byte, T>(b).ToArray();

    public static LightData Of(BspTree tree, Func<int, bool> styleOn, IReadOnlyDictionary<int, MovableLight> things)
    {
        static Colour Small(Vector3 v) => new() { R = (Half)v.X, G = (Half)v.Y, B = (Half)v.Z };
        var starts = new int[tree.Leaves.Length + 1];
        var samples = new List<Sample>();
        for (var i = 0; i < tree.Leaves.Length; i++)
        {
            starts[i] = samples.Count;
            if (i < tree.Ambient.Length)
                foreach (var (at, cube) in tree.Ambient[i])
                    samples.Add(new() { At = at, A = Small(cube.Sides[0]), B = Small(cube.Sides[1]), C = Small(cube.Sides[2]), D = Small(cube.Sides[3]), E = Small(cube.Sides[4]), F = Small(cube.Sides[5]) });
        }
        starts[^1] = samples.Count;
        // The ones LightAt would leave out anyway aren't kept.
        var lights = tree.Lights.Where(l => !l.InAmbientCube && l.Type is not (WorldLightType.SkyAmbient or WorldLightType.Quake) && styleOn(l.Style)).ToArray();
        var sky = tree.SkyFaces;
        return new(Pack(tree.Nodes.SelectMany(n => new[] { n.Front, n.Back }).ToArray()), [.. tree.Leaves.Select(l => (byte)(l.IsSolid ? 1 : 0))], starts, Pack(samples.ToArray()), Pack(lights.Select(Flat).ToArray()),
            Pack(sky.Select(f => new Vector4(f.Plane.Normal, f.Plane.Distance)).ToArray()), [.. sky.Select(f => f.Points.Length)], Pack(sky.SelectMany(f => f.Points).ToArray()),
            things.ToDictionary(t => t.Key, t => new[] { t.Value.Centre.X, t.Value.Centre.Y, t.Value.Centre.Z, t.Value.Base.X, t.Value.Base.Y, t.Value.Base.Z }));
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Lamp { public Vector3 Origin, Intensity, Normal; public int Type, Style; public float StopDot, StopDot2, Exponent, Radius, Constant, Linear, Quadratic; }

    static Lamp Flat(WorldLight l) => new() { Origin = l.Origin, Intensity = l.Intensity, Normal = l.Normal, Type = (int)l.Type, Style = l.Style, StopDot = l.StopDot, StopDot2 = l.StopDot2, Exponent = l.Exponent, Radius = l.Radius, Constant = l.Constant, Linear = l.Linear, Quadratic = l.Quadratic };

    /// <summary>Null = the saved data doesn't fit together.</summary>
    internal BspTree? Tree(BspTree walls)
    {
        static Vector3 Big(Colour c) => new((float)c.R, (float)c.G, (float)c.B);
        var children = Unpack<int>(Children);
        if (children.Length != walls.Nodes.Length * 2 || Starts.Length != Solid.Length + 1) return null;
        var samples = Unpack<Sample>(Samples);
        var points = Unpack<Vector3>(SkyPoints);
        var ambient = new (Vector3, AmbientCube)[Solid.Length][];
        for (var i = 0; i < ambient.Length; i++)
            ambient[i] = [.. samples[Starts[i]..Starts[i + 1]].Select(s =>
            {
                var cube = new AmbientCube();
                Colour[] sides = [s.A, s.B, s.C, s.D, s.E, s.F];
                for (var k = 0; k < 6; k++) cube.Sides[k] = Big(sides[k]);
                return (s.At, cube);
            })];
        var sky = new List<(BspPlane, Vector3[])>();
        var next = 0;
        foreach (var (p, count) in Unpack<Vector4>(SkyPlanes).Zip(SkyCorners)) { sky.Add((new(new(p.X, p.Y, p.Z), p.W, 0), points[next..(next + count)])); next += count; }
        return new()
        {
            Planes = walls.Planes, Nodes = [.. walls.Nodes.Select((n, i) => new BspNode(n.PlaneNum, children[i * 2], children[i * 2 + 1]))],
            Leaves = [.. Solid.Select(s => new BspLeaf(s != 0 ? BspLeaf.ContentsSolid : 0, 0, 0, default, default, 0, 0))], LeafBrushes = [], Ambient = ambient, SkyFaces = [.. sky],
            Lights = [.. Unpack<Lamp>(Lights).Select(l => new WorldLight(l.Origin, l.Intensity, l.Normal, (WorldLightType)l.Type, l.Style, l.StopDot, l.StopDot2, l.Exponent, l.Radius, l.Constant, l.Linear, l.Quadratic, false))],
        };
    }
}

// People and loose things get the light of where they are. The map's own light is baked; lamps that are switched have theirs on nodes of its own (UpdateLamps), so only what moves is looked at.
public sealed partial class MapLogic
{
    /// <summary>What an entity's materials are to be multiplied with (linear), from how it was imported.</summary>
    public sealed record Shade(int E, float[] Color);

    const float LightStep = 12;        // units before it's looked at again
    const float LightJump = 100;       // spawned or teleported: no fading, and first in line
    const float LightFade = 0.25f;     // seconds
    const float LightNews = 0.06f;     // share of its brightness that's worth sending
    const double LightPause = 0.12;    // seconds between two changes of one thing
    const double LightBudget = 0.4, FirstLightBudget = 40; // ms

    sealed class LitThing
    {
        public required Tracked T;
        public required Vector3 Centre, Base;
        public Vector3 At, Want = Vector3.One, Is = Vector3.One, Sent = Vector3.One;
        public bool Known;
        public double Told = -1;
    }

    BspTree? lightMap;
    readonly List<LitThing> litThings = [];
    int nextLit;

    void ReadLight()
    {
        if (data.Light is not { } light || walls is null || (lightMap = light.Tree(walls)) is null) return;
        foreach (var (e, v) in light.Things.OrderBy(t => t.Key))
            if (v.Length == 6 && tracked.TryGetValue(e, out var t)) litThings.Add(new() { T = t, Centre = new(v[0], v[1], v[2]), Base = Vector3.Max(new(v[3], v[4], v[5]), new(0.01f)) });
    }

    readonly Dictionary<int, bool> lampsTold = [];

    bool Shines(int style) => style >= GltfExporter.ProjectedStyles ? tracked.TryGetValue(style - GltfExporter.ProjectedStyles, out var t) && Shines(t) : style < 32 || world.LightStyles.GetValueOrDefault(style, true);

    int[][] DescribeLamps()
    {
        foreach (var style in data.Lamps) lampsTold[style] = Shines(style);
        return [.. lampsTold.Select(l => new[] { l.Key, l.Value ? 1 : 0 })];
    }

    /// <summary>Lamps that were switched. People and loose things near them are looked at again.</summary>
    void UpdateLamps(Output o)
    {
        foreach (var style in data.Lamps)
        {
            if (Shines(style) is var on && lampsTold.TryGetValue(style, out var was) && was == on) continue;
            lampsTold[style] = on;
            o.Lamps.Add([style, on ? 1 : 0]);
            var lamps = lightMap?.Lights.Where(l => l.Style == style).ToList() ?? [];
            foreach (var l in litThings) if (lamps.Exists(a => a.Radius <= 0 || Vector3.Distance(a.Origin, l.At) < a.Radius + 64)) l.At = new(float.MaxValue / 4);
        }
    }

    void UpdateLight(float dt, Output o)
    {
        if (lightMap is null || litThings.Count == 0) return;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var budget = nextLit == 0 && !litThings[0].Known ? FirstLightBudget : LightBudget;
        // One after the other, so that nobody waits for ever; whoever is somewhere else altogether goes first.
        List<(LitThing L, Vector3 At, bool Far)>? due = null;
        for (var i = 0; i < litThings.Count; i++)
        {
            var l = litThings[(nextLit + i) % litThings.Count];
            if (l.T.Sim.Removed || !Chain(l.T).All(up => up.Pose.Visible)) continue;
            var (origin, turn) = Now(l.T);
            var at = origin + Vector3.Transform(l.Centre, turn);
            var away = Vector3.Distance(at, l.At);
            if (!l.Known || away > LightStep) (due ??= []).Add((l, at, !l.Known || away > LightJump));
        }
        foreach (var (l, at, far) in due?.OrderByDescending(d => d.Far) ?? Enumerable.Empty<(LitThing, Vector3, bool)>())
        {
            nextLit = (litThings.IndexOf(l) + 1) % litThings.Count;
            l.At = at;
            l.Known = true;
            // Nothing known there, such as inside a wall: it keeps what it has.
            if (lightMap.LightOf(at, Now(l.T).At, Shines) is { } cube) l.Want = Vector3.Clamp(cube.Mean / l.Base, Vector3.Zero, new(20));
            if (far) l.Is = l.Want;
            if (clock.Elapsed.TotalMilliseconds > budget) break;
        }
        foreach (var l in litThings)
        {
            if (l.Is != l.Want) l.Is = Vector3.Distance(l.Is, l.Want) < 0.01f ? l.Want : Vector3.Lerp(l.Is, l.Want, 1 - MathF.Exp(-dt / LightFade));
            if (l.Is == l.Sent || !l.Known) continue;
            var change = Vector3.Abs(l.Is - l.Sent);
            var bright = MathF.Max(0.05f, MathF.Max(l.Sent.X, MathF.Max(l.Sent.Y, l.Sent.Z)));
            if (MathF.Max(change.X, MathF.Max(change.Y, change.Z)) < bright * LightNews || world.Time - l.Told < LightPause && l.Told >= 0) continue;
            (l.Sent, l.Told) = (l.Is, world.Time);
            o.Shades.Add(new(l.T.Sim.Source!.Index, [l.Is.X, l.Is.Y, l.Is.Z]));
        }
    }
}
