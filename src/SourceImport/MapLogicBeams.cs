using System.Numerics;
using SourcePack.Base;
using SourcePacks.Logic;

namespace SourceImport;

// Beams between two things, and sprites that change colour and size.
public sealed partial class MapLogic
{
    /// <summary>A beam to draw or change; everything is repeated.</summary>
    /// <param name="A">One end, on the map.</param>
    /// <param name="Noise">How far it strays from a straight line, in units; 0 = it's straight.</param>
    /// <param name="Color">sRGB 0-1, then brightness.</param>
    /// <param name="For">Seconds until it goes by itself; 0 = when it's told.</param>
    public sealed record Beam(int Id, float[] A, float[] B, float Width, float Noise, float[] Color, float For, bool On);

    /// <summary>A sprite (or its whole group, by <see cref="SourceGltf.Glow.Lead"/>) that got another colour or size, both as a share of what the map gave it: the colour of its brightest channel.</summary>
    public sealed record Tint(int Lead, float[]? Color, float Size);

    const double BeamPause = 0.1;
    const int MostBeams = 200;

    readonly List<(Tracked T, BeamLogic Logic)> beams = [];
    readonly Dictionary<BeamLogic, (Beam? Shown, int Strikes, double Next)> beamStates = [];
    readonly Dictionary<Tracked, (string?, string?)> tints = [];
    int lastBeam;

    readonly List<TeslaLogic> teslas = [];
    readonly Dictionary<TeslaLogic, int> arced = [];

    /// <summary>FX_Tesla (fx.cpp): most arcs go around the point, some anywhere, each a few tries towards something solid.</summary>
    void UpdateTeslas(Output o)
    {
        const int MostArcs = 12, Tries = 3;
        foreach (var t in teslas)
        {
            if (arced.GetValueOrDefault(t) == t.Bundles) continue;
            arced[t] = t.Bundles;
            if (t.Self.Removed) continue;
            var from = Whereabouts(t.From, Vector3.Zero, Quaternion.Identity).Map;
            var (count, width, life, first) = (Math.Clamp(t.Arcs, 1, MostArcs), t.Width, t.Life, random.NextSingle() * 360);
            for (var i = 0; i < count; i++)
            {
                var (way, share) = (Vector3.UnitX, 1f);
                for (var k = 0; k <= Tries; k++)
                {
                    var around = (first + 360f / count * i) * MathF.PI / 180;
                    way = i < count * 2 / 3 ? new(MathF.Cos(around), MathF.Sin(around), random.NextSingle() * 2 - 1) : new(random.NextSingle() * 2 - 1, random.NextSingle() * 2 - 1, random.NextSingle() * 2 - 1);
                    way = way.LengthSquared() > 1e-4f ? Vector3.Normalize(way) : Vector3.UnitZ;
                    share = walls?.Trace(from, from + way * t.Radius) ?? 1;
                    if (share < 1) break;
                }
                var end = from + way * (t.Radius * share);
                o.Beams.Add(new(++lastBeam, [from.X, from.Y, from.Z], [end.X, end.Y, end.Z], width, MathF.Min(16, t.Radius / 4), [t.Color.X, t.Color.Y, t.Color.Z, 200 / 255f], life, true));
            }
        }
    }

    void UpdateBeams(Output o)
    {
        UpdateTeslas(o);
        foreach (var (t, logic) in beams)
        {
            var (shown, strikes, next) = beamStates.GetValueOrDefault(logic);
            if (shown is null && !logic.On && strikes == logic.Strikes) continue;
            if (logic.Strikes != strikes)
            {
                strikes = logic.Strikes;
                if (!t.Sim.Removed && Ends(logic, true) is var (a, b)) o.Beams.Add(Look(logic, ++lastBeam, a, b, MathF.Max(0.05f, logic.Life)));
            }
            if (!logic.On || t.Sim.Removed)
            {
                if (shown is not null) o.Beams.Add(shown with { On = false });
                shown = null;
            }
            else if (world.Time >= next)
            {
                // The ends of a beam on something that turns are news all the time.
                next = world.Time + BeamPause;
                if (Ends(logic, false) is var (a, b))
                {
                    var now = Look(logic, shown?.Id ?? ++lastBeam, a, b, 0);
                    if (shown is null || Vector3.Distance(new(shown.A), a) > 0.5f || Vector3.Distance(new(shown.B), b) > 0.5f || shown.Width != now.Width || shown.Noise != now.Noise || !shown.Color.SequenceEqual(now.Color))
                        o.Beams.Add(shown = now);
                }
                else if (told.Add($"beam {t.Sim}")) o.Log.Add($"{t.Sim} has no '{logic.From}' or '{logic.To}' to go between");
            }
            beamStates[logic] = (shown, strikes, next);
        }
        foreach (var (lead, _) in glowing)
        {
            if (lead.Sim.Logic is not EffectLogic { Color: var color, Size: var size } || color is null && size is null) continue;
            if (tints.TryGetValue(lead, out var before) && before == (color, size)) continue;
            tints[lead] = (color, size);
            // A sprite's own brightness is already in what the host shows.
            Vector3 was = Rgb(lead.Sim.Source!.Get("rendercolor")), want = color is null ? was : Rgb(color);
            var most = MathF.Max(was.X, MathF.Max(was.Y, was.Z));
            var first = lead.Sim.Source!.Get("scale") is { } s && float.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, out var x) && x > 0 ? x : 1;
            var scale = size is not null && float.TryParse(size, System.Globalization.CultureInfo.InvariantCulture, out var y) && y > 0 ? y / first : 1;
            o.Tints.Add(new(lead.Sim.Source!.Index, color is null || most <= 0 ? null : [want.X / most, want.Y / most, want.Z / most], scale));
        }

        static Vector3 Rgb(string? text) =>
            (text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(v => float.TryParse(v, System.Globalization.CultureInfo.InvariantCulture, out var f) ? f : 255).ToArray() is [var r, var g, var b, ..] ? new(r, g, b) : new(255);
    }

    static Beam Look(BeamLogic l, int id, Vector3 a, Vector3 b, float seconds) => new(id, [a.X, a.Y, a.Z], [b.X, b.Y, b.Z], l.Width, l.Noise, [l.Color.X, l.Color.Y, l.Color.Z, l.Color.W], seconds, true);

    /// <param name="any">Strikes pick any thing of that name (RandomTargetname); lasting beams stay with the first.</param>
    (Vector3, Vector3)? Ends(BeamLogic l, bool any)
    {
        Vector3? At(string? name)
        {
            if (name is null) return null;
            var found = world.Find(name, null, l.Self).Where(e => !e.Removed).ToList();
            if (found.Count == 0) return null;
            var e = found[any ? random.Next(found.Count) : 0];
            return Whereabouts(e, Vector3.Zero, Quaternion.Identity).Map;
        }
        if (l.Laser)
        {
            var (start, turn) = Whereabouts(l.Self, Vector3.Zero, Quaternion.Identity) is var here ? (here.Map, here.Turn) : default;
            if (At(l.To) is not { } aim) return null;
            return (start, walls is null ? aim : Vector3.Lerp(start, aim, walls.Trace(start, aim)));
        }
        if (At(l.From) is { } from && At(l.To) is { } to) return (from, to);
        if (l.To is not null || walls is null) return null;
        // CEnvBeam::RandomPoint and RandomArea: from one place, by itself, to a wall nearby.
        var at = At(l.From) ?? Whereabouts(l.Self, Vector3.Zero, Quaternion.Identity).Map;
        for (var i = 0; i < 10; i++)
        {
            var way = 2 * new Vector3(random.NextSingle(), random.NextSingle(), random.NextSingle()) - Vector3.One;
            if (way.LengthSquared() < 0.001f) continue;
            way = Vector3.Normalize(way) * l.Radius;
            if (walls.Trace(at, at + way) is var share && share < 1 && share > 0.1f) return (at, at + way * share);
        }
        return null;
    }
}
