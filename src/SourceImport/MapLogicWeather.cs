using System.Numerics;
using SourcePack.Base;
using SourcePacks.Logic;

namespace SourceImport;

// Fog, colour correction, rain, pushes and flares: what the engine works out for each pair of eyes.
public sealed partial class MapLogic
{
    /// <summary>
    /// The air as one player sees it: balls around their eyes, each laying a bit of <paramref name="Color"/> over everything behind it. Together they are as dense as the fog at every distance.
    /// (A host's own fog needs to know how far everything is, which Resonite's doesn't for materials without lighting.)
    /// </summary>
    /// <param name="Color">sRGB.</param>
    /// <param name="Shells">(radius in units, opacity), from the inside out; empty = clear.</param>
    public sealed record Fog(int Player, float[] Color, float[][] Shells);

    /// <summary>The picture's colours go through two tables (index into <see cref="Setup.Grades"/>, -1 = as they are), <paramref name="Mix"/> of the second.</summary>
    public sealed record Grade(int Player, int A, int B, float Mix);

    /// <summary>A box that moves players along with a speed (units per second, along the map's axes).</summary>
    /// <param name="On">The entity it hangs on, -1 = none.</param>
    public sealed record Push(int E, int On, float[] Mins, float[] Maxs, float[] Velocity);

    const float ShellStep = 0.05f, NearestShell = 16;
    const int MostShells = 20;
    const double AirPause = 0.2;

    sealed class Air
    {
        public FogLogic? Source;
        public FogLook From;
        public double Since = double.NegativeInfinity;
        public FogLook Shown;
        public float[] Color = [];
        public float[][] Shells = [];
        public (int, int, float) Grade = (-1, -1, 0);
        public double Outside = double.NegativeInfinity;
    }

    List<FogLogic>? fogs;
    readonly List<(ColorCorrectionLogic Logic, int File)> grades = [];
    readonly Dictionary<int, Air> airs = [];
    double airAt = double.NegativeInfinity;

    /// <summary>
    /// Radii and opacities that come closest to the fog, in steps of no more than about 5%. common_ps_fxc.h BlendPixelFog mixes by the square of CalcPixelFogFactor, which the map's
    /// greatest density has limited before: 0.1 is 1% in the end.
    /// </summary>
    internal static float[][] ShellsOf(FogLook f)
    {
        var most = f.Most * f.Most;
        if (!f.On || most <= 0.002f || f.End <= f.Start) return [];
        var count = Math.Clamp((int)MathF.Ceiling(most / ShellStep), 1, MostShells);
        float Where(float step) => f.Start + (f.End - f.Start) * MathF.Sqrt(most * step / count);
        var shells = new List<float[]>();
        var behind = 0f;
        for (var k = 1; k <= count; k++)
        {
            var total = most * k / count;
            var at = Where(k - 0.5f);
            // Fog that begins behind the eyes: what is there already lies on the nearest one.
            if (at < NearestShell && k < count && Where(k + 0.5f) < NearestShell) continue;
            shells.Add([MathF.Max(at, NearestShell), 1 - (1 - total) / (1 - behind)]);
            behind = MathF.Min(total, 0.9999f);
        }
        return [.. shells];
    }

    /// <summary>CFogSystem: the one a player was given, else the map's master, else what was switched on last.</summary>
    FogLogic? FogOf()
    {
        fogs ??= [.. world.Entities.Select(e => e.Logic).OfType<FogLogic>()];
        var there = fogs.Where(f => !f.Gone).ToList();
        if (world.FogController is { } name && world.Find(name)?.Logic is FogLogic given) return given;
        return there.Find(f => f.IsMaster) ?? there.Where(f => f.Since is not null).MaxBy(f => f.Since) ?? there.FirstOrDefault();
    }

    bool TwoColouredFog => world.Entities.Any(e => e.Logic is FogLogic { TwoColours: true });

    void UpdateAir(Input input, Output o)
    {
        if (world.Time - airAt < AirPause) return;
        airAt = world.Time;
        var source = FogOf();
        if (source is null && grades.Count == 0) return;
        foreach (var gone in airs.Keys.Where(k => input.Players.All(p => (int)p[0] != k)).ToList()) airs.Remove(gone);
        foreach (var p in input.Players)
        {
            var id = (int)p[0];
            var view = Array.Find(input.Views, v => (int)v[0] == id);
            var eyes = view is null ? new Vector3(p[1], p[2], p[3] + EyeHeight) : new(view[1], view[2], view[3]);
            if (!airs.TryGetValue(id, out var air)) airs[id] = air = new();
            // Around the map is nothing but solid. A head in a wall for a moment doesn't count.
            var outside = walls?.IsSolid(eyes) == true;
            if (!outside) air.Outside = double.PositiveInfinity; else if (double.IsPositiveInfinity(air.Outside)) air.Outside = world.Time;
            outside &= world.Time - air.Outside > 1 || double.IsNegativeInfinity(air.Outside);

            if (source is not null)
            {
                if (!ReferenceEquals(source, air.Source))
                {
                    (air.From, air.Since) = (air.Shown, air.Source is null ? double.NegativeInfinity : world.Time);
                    air.Source = source;
                }
                air.Shown = FogLook.Between(air.From, source.Look, source.Takes <= 0 || double.IsInfinity(air.Since) ? 1 : (float)Math.Clamp((world.Time - air.Since) / source.Takes, 0, 1));
                var color = air.Shown.Color;
                // GetFogColor: by where they look, in steps, so that turning the head isn't news all the time.
                if (source.TwoColours && view is not null && new Vector3(view[4], view[5], view[6]) is var way && way.LengthSquared() > 1e-6f && source.Direction.LengthSquared() > 1e-6f)
                    color = Vector3.Lerp(air.Shown.Second, color, MathF.Round((0.5f + 0.5f * Vector3.Dot(Vector3.Normalize(way), Vector3.Normalize(source.Direction))) * 12) / 12);
                var shells = outside ? [] : ShellsOf(air.Shown);
                float[] shown = shells.Length == 0 ? air.Color : [color.X, color.Y, color.Z];
                if (!Alike(shells, air.Shells) || !shown.AsSpan().SequenceEqual(air.Color))
                {
                    (air.Color, air.Shells) = (shown, shells);
                    o.Fogs.Add(new(id, shown.Length == 0 ? [0, 0, 0] : shown, shells));
                }
            }
            if (grades.Count > 0)
            {
                var grade = outside ? (-1, -1, 0) : GradeAt(new(p[1], p[2], p[3]));
                if (grade.Item1 != air.Grade.Item1 || grade.Item2 != air.Grade.Item2 || MathF.Abs(grade.Item3 - air.Grade.Item3) > 0.02f || grade.Item3 is 0 or 1 && grade.Item3 != air.Grade.Item3)
                {
                    air.Grade = grade;
                    o.Grades.Add(new(id, grade.Item1, grade.Item2, grade.Item3));
                }
            }
        }

        static bool Alike(float[][] a, float[][] b)
        {
            if (a.Length != b.Length) return false;
            for (var i = 0; i < a.Length; i++) if (MathF.Abs(a[i][0] - b[i][0]) > 0.03f * b[i][0] || MathF.Abs(a[i][1] - b[i][1]) > 0.004f) return false;
            return true;
        }
    }

    /// <summary>The engine mixes all tables by their weights and leaves the rest as it is. Here the two heaviest of them, that rest included, do.</summary>
    (int, int, float) GradeAt(Vector3 feet)
    {
        var weights = new Dictionary<int, float>();
        var shares = grades.Where(g => !g.Logic.Gone).Select(g => (g.File, g.Logic.Exclusive, Share: g.Logic.At(feet))).Where(g => g.Share > 0.01f).ToList();
        var alone = shares.Where(s => s.Exclusive).Select(s => s.Share).DefaultIfEmpty(0).Max();
        foreach (var (file, exclusive, share) in shares) weights[file] = weights.GetValueOrDefault(file) + (exclusive ? share : share * (1 - alone));
        if (weights.Count == 0) return (-1, -1, 0);
        if (weights.Values.Sum() is var all && all < 0.99f) weights[-1] = 1 - all;
        // In a fixed order, so that two that change places don't swap the tables.
        var two = weights.OrderByDescending(w => w.Value).Take(2).OrderBy(w => w.Key).ToList();
        return two.Count == 1 ? (two[0].Key, two[0].Key, 0) : (two[0].Key, two[1].Key, MathF.Round(two[1].Value / (two[0].Value + two[1].Value), 3));
    }

    // ---- pushes ----

    readonly List<(Tracked T, PushTriggerLogic Logic)> pushes = [];
    readonly Dictionary<Tracked, bool> pushing = [];
    readonly List<(Tracked T, ConveyorLogic Logic)> belts = [];
    readonly Dictionary<Tracked, Vector3> carrying = [];
    /// <summary>How far above a conveyor something still stands on it.</summary>
    const float OnBelt = 12;

    Push[] DescribePushes() => [.. pushes.Where(p => BrushOf(p.T) is not null).Select(p =>
    {
        var (b, at, v) = (BrushOf(p.T)!, Now(p.T).At, p.Logic.Velocity);
        return new Push(p.T.Sim.Source!.Index, p.T.Parent?.Sim.Source!.Index ?? -1, [at.X + b.Mins[0], at.Y + b.Mins[1], at.Z + b.Mins[2]], [at.X + b.Maxs[0], at.Y + b.Maxs[1], at.Z + b.Maxs[2]], [v.X, v.Y, v.Z]);
    }), .. belts.Where(p => BrushOf(p.T) is not null).Select(p =>
    {
        // func_conveyor: the space right above it.
        var (b, at, v) = (BrushOf(p.T)!, Now(p.T).At, p.Logic.Velocity);
        return new Push(p.T.Sim.Source!.Index, p.T.Parent?.Sim.Source!.Index ?? -1, [at.X + b.Mins[0], at.Y + b.Mins[1], at.Z + b.Maxs[2]], [at.X + b.Maxs[0], at.Y + b.Maxs[1], at.Z + b.Maxs[2] + OnBelt], [v.X, v.Y, v.Z]);
    })];

    void UpdatePushes(Input input, Output o)
    {
        foreach (var (t, logic) in belts)
        {
            var v = t.Sim.Removed ? Vector3.Zero : logic.Velocity;
            if (v != carrying.GetValueOrDefault(t))
            {
                carrying[t] = v;
                o.Pushes.Add([t.Sim.Source!.Index, v == Vector3.Zero ? 0 : 1, (int)MathF.Round(v.X), (int)MathF.Round(v.Y), (int)MathF.Round(v.Z)]);
            }
            if (physics is null || v == Vector3.Zero || BrushOf(t) is not { } b) continue;
            var (at, _) = Now(t);
            Vector3 low = at + new Vector3(b.Mins[0], b.Mins[1], b.Maxs[2] - 1), high = at + new Vector3(b.Maxs[0], b.Maxs[1], b.Maxs[2] + 40);
            foreach (var l in loose.Values)
                if (!l.T.Sim.Removed && l.Holder is null && l.Moves && Now(l.T).At is var spot && Vector3.Clamp(spot, low, high) == spot && physics.Motion(l.Body).Way is var way && MathF.Abs(way.Z) < 60)
                    physics.Move(l.Body, v with { Z = v.Z + way.Z }, null);
        }
        foreach (var (t, logic) in pushes)
        {
            var on = !t.Sim.Removed && logic.PushesPlayers;
            if (on != pushing.GetValueOrDefault(t)) { pushing[t] = on; o.Pushes.Add([t.Sim.Source!.Index, on ? 1 : 0]); }
            // CTriggerPush::Touch: as if it weighed 100 kg.
            if (physics is not null && !t.Sim.Removed && logic.PushesThings)
                foreach (var who in logic.Touchers)
                    if (who.Source is { } s && tracked.TryGetValue(s.Index, out var thing) && loose.TryGetValue(thing, out var l) && l.Holder is null && l.Moves)
                        physics.Push(l.Body, logic.Velocity * 100 * (float)Math.Clamp(input.Dt, 0, 0.1), Now(thing).At);
        }
    }

    // ---- flares ----

    /// <summary>The size it looks is the same from everywhere: so many units at 100 units away, which is also what the converter gave it.</summary>
    const float FlareAt = 100, LargestFlare = 96;
    readonly List<(Tracked T, LightGlowLogic Logic)> flares = [];
    readonly Dictionary<Tracked, (float Fade, float Size, Vector3 Color)> flared = [];
    double flaresAt = double.NegativeInfinity;

    void UpdateFlares(Input input, Output o)
    {
        if (flares.Count == 0 || input.Players.Length == 0 || world.Time - flaresAt < AirPause) return;
        flaresAt = world.Time;
        foreach (var (t, logic) in flares)
        {
            var (at, _) = Now(t);
            // Everyone sees the same one, so it's as whoever is nearest should see it.
            var eyes = input.Players.Select(p => new Vector3(p[1], p[2], p[3] + EyeHeight)).MinBy(e => Vector3.Distance(e, at));
            var fade = t.Sim.Removed ? 0 : MathF.Round(logic.At(eyes, at, t.Angles) * 12) / 12;
            var widest = 2 * MathF.Max(1, MathF.Max(t.Sim.Float("HorizontalGlowSize"), t.Sim.Float("VerticalGlowSize")));
            var size = MathF.Min(widest * Vector3.Distance(eyes, at) / FlareAt, LargestFlare) / MathF.Min(widest, LargestFlare);
            var was = flared.GetValueOrDefault(t, (-1, 1, default));
            if (fade == was.Item1 && logic.Color == was.Item3 && (fade == 0 || MathF.Abs(MathF.Log(size / was.Item2)) < 0.15f)) continue;
            flared[t] = (fade, size, logic.Color); // none at all switches it off (Shines)
            if (fade == 0) continue;
            var first = t.Sim.Source!.TryGetVector("rendercolor", out var c) ? c / 255 : Vector3.One;
            var most = MathF.Max(first.X, MathF.Max(first.Y, first.Z));
            if (most > 0) o.Tints.Add(new(t.Sim.Source!.Index, [.. new[] { logic.Color.X, logic.Color.Y, logic.Color.Z }.Select(x => x / most * MathF.Pow(fade, 1 / 2.2f))], size));
        }
    }

    // ---- rain and snow ----

    const float Cloud = 512, RainFrom = 900, RainUntil = 1200, AboveEyes = 400;
    const int MostClouds = 16;
    List<(Tracked T, Vector3 Low, Vector3 High)>? clouds;
    readonly Dictionary<(Tracked, int, int), (Effect Effect, float Bottom)> raining = [];
    WindLogic? wind;
    double rainAt = double.NegativeInfinity;

    /// <summary>It only rains around people: a cloud over each 512 units, from a little above their heads down to the ground.</summary>
    void UpdateRain(Input input, Output o)
    {
        if (clouds is null)
        {
            clouds = [.. tracked.Values.Where(t => t.Sim.ClassName.Equals("func_precipitation", StringComparison.OrdinalIgnoreCase) && BrushOf(t) is not null)
                .Select(t => (t, t.Origin + new Vector3(BrushOf(t)!.Mins), t.Origin + new Vector3(BrushOf(t)!.Maxs)))];
            wind = world.Entities.Select(e => e.Logic).OfType<WindLogic>().FirstOrDefault();
        }
        if (clouds.Count == 0 || world.Time - rainAt < 0.5) return;
        rainAt = world.Time;
        foreach (var (key, (effect, _)) in raining.ToList())
        {
            var middle = Middle(key.Item2, key.Item3);
            if (!key.Item1.Sim.Removed && input.Players.Any(p => Vector2.Distance(new(p[1], p[2]), middle) < RainUntil && MathF.Abs(p[3] + AboveEyes - effect.Map[2]) < AboveEyes)) continue;
            o.Effects.Add(effect with { Start = false });
            raining.Remove(key);
        }
        foreach (var p in input.Players)
            foreach (var (t, low, high) in clouds)
            {
                if (t.Sim.Removed || p[3] > high.Z || p[1] + RainFrom < low.X || p[1] - RainFrom > high.X || p[2] + RainFrom < low.Y || p[2] - RainFrom > high.Y) continue;
                for (var x = (int)MathF.Floor((p[1] - RainFrom) / Cloud); x <= (int)MathF.Floor((p[1] + RainFrom) / Cloud); x++)
                    for (var y = (int)MathF.Floor((p[2] - RainFrom) / Cloud); y <= (int)MathF.Floor((p[2] + RainFrom) / Cloud); y++)
                    {
                        var middle = Middle(x, y);
                        if (raining.Count >= MostClouds || raining.ContainsKey((t, x, y)) || Vector2.Distance(new(p[1], p[2]), middle) > RainFrom
                            || middle.X < low.X || middle.X > high.X || middle.Y < low.Y || middle.Y > high.Y) continue;
                        var top = MathF.Min(high.Z, p[3] + AboveEyes);
                        var bottom = MathF.Max(low.Z, FloorUnder(new(middle, top), top - low.Z) ?? low.Z);
                        var name = EngineEffects.Rain(t.Sim.Get, top - bottom);
                        if (!data.Particles.Effects.TryGetValue(MapParticles.Key(name), out var parts) || parts.Length == 0) { if (told.Add("rain")) o.Log.Add($"CHECK: {t.Sim}: no picture for '{name}', so nothing falls"); return; }
                        // Leans with the wind: what falls at this speed is carried along at that one.
                        var blows = wind is { } w ? w.Velocity * EngineEffects.Carried(t.Sim.Get) : default;
                        var turn = blows.Length() < 0.01f ? Quaternion.Identity : Quaternion.CreateFromAxisAngle(Vector3.Normalize(Vector3.Cross(-Vector3.UnitZ, blows)), MathF.Min(MathF.Atan(blows.Length()), 1));
                        var e = new Effect(++lastEffect, parts[0].System, -1, null, [0, 0, 0], [0, 0, 0, 1], [middle.X, middle.Y, top], [turn.X, turn.Y, turn.Z, turn.W], 0, true, false);
                        raining[(t, x, y)] = (e, bottom);
                        o.Effects.Add(e);
                    }
            }

        static Vector2 Middle(int x, int y) => new((x + 0.5f) * Cloud, (y + 0.5f) * Cloud);
    }
}
