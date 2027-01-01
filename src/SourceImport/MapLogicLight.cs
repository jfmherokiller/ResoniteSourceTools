using System.Numerics;
using System.Runtime.InteropServices;
using SourceFormats;
using SourceGltf;
using SourcePack.Base;
using SourcePacks.Logic;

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
        /// <summary>The map's own light there.</summary>
        public Vector3? Around;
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

    // ---- light_dynamic ----

    List<(SimEntity E, DynamicLightLogic Logic)>? dynamic;
    readonly List<(Vector3 At, float Reach, Vector3 Light)> lights = [];
    readonly Dictionary<SimEntity, (Vector3 At, bool On, Vector3 Light)> lightsTold = [];

    /// <summary>Those that shine now go to <see cref="lights"/>; returned are the places where something has changed.</summary>
    List<(Vector3 At, float Reach)> DynamicLights()
    {
        dynamic ??= [.. world.Entities.Where(e => e.Logic is DynamicLightLogic).Select(e => (e, (DynamicLightLogic)e.Logic!))];
        lights.Clear();
        var news = new List<(Vector3, float)>();
        foreach (var (e, logic) in dynamic)
        {
            var (at, on) = (PlaceOf(e), logic.On && !e.Removed);
            if (on) lights.Add((at, logic.Reach, logic.Light));
            var was = lightsTold.GetValueOrDefault(e);
            if (was.On == on && (!on || Vector3.Distance(was.At, at) < 4 && was.Light == logic.Light)) continue;
            lightsTold[e] = (at, on, logic.Light);
            news.Add((at, logic.Reach));
            if (was.On && Vector3.Distance(was.At, at) >= 4) news.Add((was.At, logic.Reach));
        }
        return news;
    }

    /// <summary>What they add to somebody there. It fades evenly to nothing where they end, whichever way they point: they follow whom they light.</summary>
    Vector3 Added(Vector3 at)
    {
        var sum = Vector3.Zero;
        foreach (var l in lights) if (Vector3.Distance(l.At, at) is var d && d < l.Reach) sum += l.Light * (1 - d / l.Reach);
        return sum;
    }

    // ---- colours ----

    readonly Dictionary<Tracked, Vector3> paints = [];

    /// <summary>The input Color. What was painted before the map ran is in its vertex colours, so this is how much it differs.</summary>
    void UpdatePaint(Output o)
    {
        while (world.Painted.TryDequeue(out var e))
        {
            if (e.Source is not { } s || !tracked.TryGetValue(s.Index, out var t) || !HasShape(e)) continue;
            static Vector3 Linear(Vector3 c) => new(MathF.Pow(c.X / 255, 2.2f), MathF.Pow(c.Y / 255, 2.2f), MathF.Pow(c.Z / 255, 2.2f));
            static Vector3 Of(string? text) => (text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(x => float.TryParse(x, System.Globalization.CultureInfo.InvariantCulture, out var v) ? Math.Clamp(v, 0, 255) : 255).ToArray() is [var r, var g, var b, ..] ? new(r, g, b) : new(255);
            const float Dark = 0.02f; // what was black can't be made brighter than this allows
            var (want, was) = (Linear(Of(e.Paint)), Linear(Of(s.Get("rendercolor"))));
            static float By(float want, float was) => want < Dark && was < Dark ? 1 : want / MathF.Max(was, Dark);
            var paint = new Vector3(By(want.X, was.X), By(want.Y, was.Y), By(want.Z, was.Z));
            if (paints.GetValueOrDefault(t, Vector3.One) == paint) continue;
            paints[t] = paint;
            var lit = litThings.Find(l => l.T == t);
            o.Shades.RemoveAll(x => x.E == s.Index);
            o.Shades.Add(new(s.Index, Three((lit?.Is ?? Vector3.One) * paint)));
        }
    }

    readonly Dictionary<int, bool> lampsTold = [];
    List<(int Style, ProjectorLogic Logic, Vector3 Told)>? projectors;

    bool Shines(int style) => style >= GltfExporter.ProjectedStyles ? tracked.TryGetValue(style - GltfExporter.ProjectedStyles, out var t) && Shines(t) : style < 32 || world.LightStyles.GetValueOrDefault(style, true);

    int[][] DescribeLamps()
    {
        foreach (var style in data.Lamps) lampsTold[style] = Shines(style);
        return [.. lampsTold.Select(l => new[] { l.Key, l.Value ? 1 : 0 })];
    }

    /// <summary>Lamps that were switched. People and loose things near them are looked at again.</summary>
    void UpdateLamps(Output o)
    {
        projectors ??= [.. data.Lamps.Where(s => s >= GltfExporter.ProjectedStyles).Select(s => (s, Sim: tracked.GetValueOrDefault(s - GltfExporter.ProjectedStyles)?.Sim))
            .Where(p => p.Sim is not null && ProjectorLogic.Changes(world, p.Sim)).Select(p => (p.s, (ProjectorLogic)p.Sim!.Logic!, new Vector3(-1)))];
        for (var i = 0; i < projectors.Count; i++)
        {
            var (style, logic, was) = projectors[i];
            if (logic.Light is var now && Vector3.Distance(now, was) < 0.004f) continue;
            projectors[i] = (style, logic, now);
            o.LampColors.Add(new(style, Three(now)));
        }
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
        var news = DynamicLights();
        // One after the other, so that nobody waits for ever; whoever is somewhere else altogether goes first.
        List<(LitThing L, Vector3 At, bool Far)>? due = null;
        for (var i = 0; i < litThings.Count; i++)
        {
            var l = litThings[(nextLit + i) % litThings.Count];
            if (l.T.Sim.Removed || !Chain(l.T).All(up => up.Pose.Visible)) continue;
            var (origin, turn) = Now(l.T);
            var at = origin + Vector3.Transform(l.Centre, turn);
            var away = Vector3.Distance(at, l.At);
            if (!l.Known || away > LightStep || news.Any(n => Vector3.Distance(n.At, at) < n.Reach + 32)) (due ??= []).Add((l, at, !l.Known || away > LightJump));
        }
        foreach (var (l, at, far) in due?.OrderByDescending(d => d.Far) ?? Enumerable.Empty<(LitThing, Vector3, bool)>())
        {
            nextLit = (litThings.IndexOf(l) + 1) % litThings.Count;
            l.At = at;
            l.Known = true;
            // Nothing known there, such as inside a wall: it keeps what it has.
            if (lightMap.LightOf(at, Now(l.T).At, Shines) is { } cube) l.Around = cube.Mean;
            if (l.Around is { } around || lights.Count > 0 && (around = Vector3.Zero) == around) l.Want = Vector3.Clamp((around + Added(at)) / l.Base, Vector3.Zero, new(20));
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
            o.Shades.Add(new(l.T.Sim.Source!.Index, Three(l.Is * paints.GetValueOrDefault(l.T, Vector3.One))));
        }
    }
}
