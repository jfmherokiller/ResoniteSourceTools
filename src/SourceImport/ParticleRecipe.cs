using System.Numerics;
using SourceFormats.Particles;

namespace SourceImport;

/// <summary>
/// A Source particle system in the terms hosts have: how many, from where, how fast, and how they change over their life. Source's systems are small programs; the parts
/// nearly all of them use fit here, chance becomes a range or an average, and <see cref="Read"/> names what doesn't. Lengths are Source units, times seconds, colours sRGB from 0 to 1.
/// </summary>
public sealed record ParticleRecipe(string Name)
{
    /// <summary>File in the sounds' folder; null until the texture is written.</summary>
    public string? Texture { get; init; }
    public bool Additive { get; init; }
    /// <summary>For games without <see cref="Material"/>.</summary>
    public string? Otherwise { get; init; }
    /// <summary>The texture's grid: a row is an animation, one is picked for each particle.</summary>
    public int Columns { get; init; } = 1;
    public int Rows { get; init; } = 1;
    /// <summary>How often the animation runs in a life.</summary>
    public float Cycles { get; init; }

    public int Most { get; init; } = 1000;
    /// <summary>New ones per second, and all at once at the start (least, most).</summary>
    public float Rate { get; init; }
    public int[] Burst { get; init; } = [0, 0];
    /// <summary>Seconds before the first one, and for how long there are new ones; null = until it's stopped.</summary>
    public float Delay { get; init; }
    public float? For { get; init; }

    /// <summary>They start within <see cref="Radius"/> of the middle (on it with <see cref="Shell"/>), or in a box when that is 0, or at the point.</summary>
    public float[] Middle { get; init; } = [0, 0, 0];
    public float Radius { get; init; }
    public bool Shell { get; init; }
    public float[] Box { get; init; } = [0, 0, 0];
    /// <summary>Middle and box turn with the effect; else they stay along the map's axes.</summary>
    public bool Turns { get; init; }

    /// <summary>Straight out from the middle; else along <see cref="Direction"/> (the effect's own axes) with a share of chance from 0 to 1.</summary>
    public bool Outward { get; init; }
    public float[] Direction { get; init; } = [0, 0, 1];
    public float Chance { get; init; } = 1;
    public float[] Speed { get; init; } = [0, 0];
    /// <summary>Acceleration along the map's axes.</summary>
    public float[] Gravity { get; init; } = [0, 0, 0];
    /// <summary>Share of the speed that is lost per second.</summary>
    public float Drag { get; init; }
    /// <summary>They go where the effect goes, instead of staying behind.</summary>
    public bool Follows { get; init; }

    public float[] Life { get; init; } = [1, 1];
    /// <summary>Width (least, most), and what it is multiplied by at birth and at death.</summary>
    public float[] Size { get; init; } = [10, 10];
    public float[] Grow { get; init; } = [1, 1];
    /// <summary>Degrees, and degrees per second.</summary>
    public float[] Angle { get; init; } = [0, 0];
    public float[] Spin { get; init; } = [0, 0];
    public float[] ColorA { get; init; } = [1, 1, 1, 1];
    public float[] ColorB { get; init; } = [1, 1, 1, 1];
    /// <summary>(share of the life, factor) and (share of the life, factors for red, green, blue).</summary>
    public float[][] Alpha { get; init; } = [];
    public float[][] Tint { get; init; } = [];
    /// <summary>Drawn as a streak: as long as what it covers in this many seconds (least, most).</summary>
    public float[]? Trail { get; init; }

    /// <summary>What <see cref="Life"/> says of things that only go when the effect is stopped.</summary>
    public const float Forever = 1e5f;

    /// <summary>Which control point (cpoint1, cpoint2, ...) it sits on; 0 = the effect itself.</summary>
    public int Point { get; init; }

    static readonly HashSet<string> Harmless = new(StringComparer.Ordinal)
    {
        // Read below, or without anything to see.
        "lifespan decay", "movement basic", "rotation basic", "movement lock to control point", "collision via traces", "sequence random", "sequence two random", "rotation yaw flip random", "lifetime from sequence",
        "movement max velocity", "set control point to particles' center", "cull when crossing plane", "cull relative to model",
    };

    /// <param name="cannot">Told about every part that is left out.</param>
    /// <returns>Null when it draws nothing itself: some only carry others.</returns>
    public static ParticleRecipe? Read(ParticleDefinition d, Action<string> cannot)
    {
        var s = d.Settings;
        var draws = d.Renderers.FirstOrDefault(r => r.Function is "render animated sprites" or "render sprite trail");
        foreach (var r in d.Renderers.Where(r => r != draws)) cannot($"renderer '{r.Function}'");
        if (draws is null) return null;
        var trail = draws.Function == "render sprite trail";
        if (!trail && draws.Number("orientation type", 0) != 0) cannot("sprites that don't face the viewer");

        ParticlePart? Init(string name) => d.Initializers.FirstOrDefault(p => p.Function == name);
        ParticlePart? Op(string name) => d.Operators.FirstOrDefault(p => p.Function == name);
        static float[] Range(ParticlePart? p, string low, string high, float least, float most) => p is null ? [least, most] : [MathF.Min(p.Number(low, least), p.Number(high, most)), MathF.Max(p.Number(low, least), p.Number(high, most))];

        // ---- how long ----
        var life = Range(Init("lifetime random"), "lifetime min", "lifetime max", 1, 1);
        life = [MathF.Max(life[0], 0.01f), MathF.Max(life[1], 0.02f)];
        // Without one of these nothing takes them away; faded out they might as well be gone.
        var dies = d.Operators.Any(o => o.Function is "lifespan decay" or "alpha fade and decay" or "alpha fade out random" or "alpha fade out simple" or "cull random");
        var mean = (life[0] + life[1]) / 2;
        var part = dies ? 1 : mean / Forever; // of the life the host gives them

        // ---- how many ----
        var continuous = d.Emitters.Where(e => e.Function is "emit continuously" or "emit noise").ToList();
        var atOnce = d.Emitters.Where(e => e.Function == "emit instantaneously").ToList();
        foreach (var e in d.Emitters.Except(continuous).Except(atOnce)) cannot($"emitter '{e.Function}'");
        var most = Math.Clamp((int)s.Number("max particles", 1000), 1, 5000);
        var rate = continuous.Sum(e => e.Function == "emit noise" ? (e.Number("emission minimum", 0) + e.Number("emission maximum", 100)) / 2 : e.Number("emission rate", 100));
        var initial = Math.Max(0, (int)s.Number("initial particles", 0));
        int[] burst = [initial, initial];
        foreach (var e in atOnce)
        {
            var n = (int)Math.Clamp(e.Number("num to emit", 100), 0, most);
            var low = (int)e.Number("num to emit minimum", -1);
            burst = [burst[0] + (low < 0 ? n : Math.Min(low, n)), burst[1] + n];
        }
        burst = [Math.Min(burst[0], most), Math.Min(burst[1], most)];
        var delay = initial > 0 ? 0 : d.Emitters.Select(e => e.Number("emission start time", 0)).DefaultIfEmpty(0).Min();
        float? lasts = continuous.Count == 0 ? 0 : continuous.All(e => e.Number("emission duration", 0) > 0) ? continuous.Max(e => e.Number("emission duration", 0)) : null;

        // ---- where from ----
        var sphere = Init("position within sphere random");
        var offset = Init("position modify offset random");
        var crate = Init("position within box random");
        var radius = sphere is null ? 0 : MathF.Max(0, sphere.Number("distance max", 0));
        var inner = sphere is null ? 0 : MathF.Max(0, sphere.Number("distance min", 0));
        var bias = sphere?.Vector("distance bias", Vector3.One) ?? Vector3.One;
        Vector3 a = offset?.Vector("offset min") ?? default, b = offset?.Vector("offset max") ?? default;
        if (crate is not null) (a, b) = (a + crate.Vector("min"), b + crate.Vector("max"));
        var box = Vector3.Abs(b - a);
        var round = radius > 0 && box.Length() <= radius && bias == Vector3.One;
        if (!round) box += 2 * radius * Vector3.Abs(bias);

        // ---- how fast ----
        // The speeds add up from several rolls of dice; a host has one direction, some chance and a range, so that's measured on what the dice give.
        var moves = Op("movement basic");
        var noise = Init("velocity noise");
        var kick = Init("velocity random");
        float[] speed = [0, 0];
        var (outward, chance, direction) = (false, 1f, Vector3.UnitZ);
        if (moves is not null)
        {
            var radial = Range(sphere, "speed min", "speed max", 0, 0);
            Vector3 la = sphere?.Vector("speed in local coordinate system min") ?? default, lb = sphere?.Vector("speed in local coordinate system max") ?? default;
            Vector3 na = noise?.Vector("output minimum", default) ?? default, nb = noise?.Vector("output maximum", Vector3.One) ?? default;
            var kicked = Range(kick, "random speed min", "random speed max", 0, 0);
            Vector3 ka = kick?.Vector("speed in local coordinate system min") ?? default, kb = kick?.Vector("speed in local coordinate system max") ?? default;
            var always = sphere?.Vector("distance bias absolute value") ?? default;
            outward = round && la == default && lb == default && noise is null && kick is null;
            var random = new Random(1);
            float Roll() => random.NextSingle();
            Vector3 In(Vector3 p, Vector3 q) => p + (q - p) * new Vector3(Roll(), Roll(), Roll());
            Vector3 Any()
            {
                Vector3 v;
                do v = 2 * new Vector3(Roll(), Roll(), Roll()) - Vector3.One; while (v.LengthSquared() is > 1 or < 0.0001f);
                return Vector3.Normalize(v);
            }
            const int Throws = 2000;
            var speeds = new float[Throws];
            var sum = Vector3.Zero;
            for (var i = 0; i < Throws; i++)
            {
                var way = Any() * bias;
                way = new(always.X != 0 ? MathF.Abs(way.X) : way.X, always.Y != 0 ? MathF.Abs(way.Y) : way.Y, always.Z != 0 ? MathF.Abs(way.Z) : way.Z);
                if (way.LengthSquared() > 0) way = Vector3.Normalize(way);
                var v = way * (radial[0] + (radial[1] - radial[0]) * Roll()) + In(la, lb) + In(na, nb) + Any() * (kicked[0] + (kicked[1] - kicked[0]) * Roll()) + In(ka, kb);
                speeds[i] = v.Length();
                if (speeds[i] > 0) sum += v / speeds[i];
            }
            Array.Sort(speeds);
            speed = [speeds[Throws / 20], speeds[Throws - Throws / 20]];
            var together = sum.Length() / Throws; // 1 = all the same way, 0 = every way
            if (together > 0.1f) (direction, chance) = (Vector3.Normalize(sum), Math.Clamp(1 - together, 0, 1));
        }
        var drag = Math.Clamp(moves?.Number("drag", 0) ?? 0, 0, 0.99f);

        // ---- what they look like ----
        var size = Range(Init("radius random"), "radius min", "radius max", s.Number("radius", 5), s.Number("radius", 5));
        var plain = s.Color("color", Vector4.One);
        var tinted = Init("color random");
        Vector4 one = tinted?.Color("color1", Vector4.One) ?? plain, two = tinted?.Color("color2", Vector4.One) ?? plain;
        var see = Init("alpha random");
        var alpha = Range(see, "alpha min", "alpha max", see is null ? plain.W * 255 : 255, see is null ? plain.W * 255 : 255);
        (one.W, two.W) = (Math.Clamp(alpha[0] / 255, 0, 1), Math.Clamp(alpha[1] / 255, 0, 1));
        var turn = Init("rotation random");
        var angle = Range(turn, "rotation offset min", "rotation offset max", 0, turn is null ? 0 : 360);
        var from = turn?.Number("rotation initial", 0) ?? s.Number("rotation", 0);
        var spin = Op("rotation spin roll")?.Number("spin rate degrees", 0) ?? 0;
        float[] spins = [spin, spin];
        if (Init("rotation speed random") is { } turning && Op("rotation basic") is not null)
        {
            var steady = turning.Number("rotation speed constant", 0);
            var more = Range(turning, "rotation speed random min", "rotation speed random max", 0, 360);
            spins = turning.Flag("randomly flip direction", true) ? [-(steady + more[1]), steady + more[1]] : [steady + more[0], steady + more[1]];
        }

        // ---- how they change ----
        var grow = new[] { 1f, 1f };
        foreach (var g in d.Operators.Where(o => o.Function == "radius scale"))
            for (var i = 0; i < 2; i++)
            {
                float start = g.Number("start time", 0), stop = g.Number("end time", 1);
                grow[i] *= Between(g.Number("radius start scale", 1), g.Number("radius end scale", 1), i, start, stop);
            }
        if (!dies) size = [size[0] * grow[1], size[1] * grow[1]]; // they stand there at their final size

        var fades = new List<(float[] At, Func<float, float> Value)>();
        foreach (var o in d.Operators)
            switch (o.Function)
            {
                case "alpha fade and decay":
                {
                    float inA = o.Number("start fade in time", 0), inB = o.Number("end fade in time", 0.5f), outA = o.Number("start fade out time", 0.5f), outB = o.Number("end fade out time", 1);
                    float first = o.Number("start alpha", 1), final = o.Number("end alpha", 0);
                    fades.Add(([inA, inB, outA, outB], t => t < inB ? Between(first, 1, t, inA, inB) : Between(1, final, t, outA, outB)));
                    break;
                }
                case "alpha fade in random" or "alpha fade in simple":
                {
                    var time = o.Function.EndsWith("simple") ? o.Number("proportional fade in time", 0.25f) : (o.Number("fade in time min", 0.25f) + o.Number("fade in time max", 0.25f)) / 2 / (o.Flag("proportional 0/1", true) ? 1 : mean);
                    if (time > 0) fades.Add(([0, time], t => Between(0, 1, t, 0, time)));
                    break;
                }
                case "alpha fade out random" or "alpha fade out simple":
                {
                    var time = o.Function.EndsWith("simple") ? 1 - o.Number("proportional fade out time", 0.25f)
                        : (o.Number("fade out time min", 0.25f) + o.Number("fade out time max", 0.25f)) / 2 is var x && o.Flag("proportional 0/1", true) ? x : 1 - x / mean;
                    fades.Add(([time, 1], t => Between(1, 0, t, time, 1)));
                    break;
                }
            }
        var tints = new List<(float[] At, Func<float, Vector3> Value)>();
        if (d.Operators.FirstOrDefault(o => o.Function == "color fade") is { } fade)
        {
            var to = fade.Color("color fade", Vector4.One);
            var middle = (one + two) / 2;
            static float Factor(float want, float have) => Math.Clamp(want / MathF.Max(have, 0.02f), 0, 8);
            var final = new Vector3(Factor(to.X, middle.X), Factor(to.Y, middle.Y), Factor(to.Z, middle.Z));
            float start = fade.Number("fade start time", 0), stop = fade.Number("fade end time", 1);
            tints.Add(([start, stop], t => Vector3.Lerp(Vector3.One, final, Between(0, 1, t, start, stop))));
        }
        IEnumerable<float> Times(IEnumerable<float[]> at) => at.SelectMany(x => x).Append(0).Append(1).Where(t => t is >= 0 and <= 1).Distinct().Order();

        var known = new HashSet<string>(Harmless)
        {
            "lifetime random", "position within sphere random", "position modify offset random", "position within box random", "velocity noise", "velocity random", "radius random", "color random", "alpha random", "rotation random", "rotation speed random",
            "trail length random", "rotation spin roll", "radius scale", "alpha fade and decay", "alpha fade in random", "alpha fade in simple", "alpha fade out random", "alpha fade out simple", "color fade",
        };
        foreach (var p in d.Initializers.Concat(d.Operators).Concat(d.Forces).Concat(d.Constraints)) if (!known.Contains(p.Function)) cannot($"'{p.Function}'");

        var pick = Init("sequence random");
        // "animation rate" is in runs of the whole animation per second, or per life; or in frames per second, which the caller turns into runs.
        var runs = draws.Number("animation rate", 0.1f) * (draws.Flag("animation fit lifetime") ? 1 : dies ? mean : Forever);
        return new(d.Name)
        {
            Most = most, Rate = MathF.Max(0, rate), Burst = burst, Delay = MathF.Max(0, delay), For = lasts,
            Middle = V((a + b) / 2), Radius = round ? radius : 0, Shell = round && inner > radius * 0.8f, Box = V(box), Turns = offset?.Flag("offset in local space 0/1") ?? false,
            Outward = outward, Direction = V(direction), Chance = chance, Speed = speed, Gravity = V(moves?.Vector("gravity") ?? default), Drag = drag > 0 ? -30 * MathF.Log(1 - drag) : 0,
            Follows = Op("movement lock to control point") is not null,
            Life = dies ? life : [Forever, Forever], Size = trail ? size : [size[0] * 2, size[1] * 2], Grow = dies ? grow : [1, 1], Angle = [from + angle[0], from + angle[1]], Spin = spins,
            ColorA = [one.X, one.Y, one.Z, one.W], ColorB = [two.X, two.Y, two.Z, two.W],
            Alpha = fades.Count == 0 ? [] : [.. Times(fades.Select(f => f.At)).Select(t => new[] { t * part, Math.Clamp(fades.Aggregate(1f, (x, f) => x * f.Value(t)), 0, 1) })],
            Tint = tints.Count == 0 ? [] : [.. Times(tints.Select(f => f.At)).Select(t => tints[0].Value(t) is var c ? new[] { t * part, c.X, c.Y, c.Z } : [])],
            Trail = trail ? Range(Init("trail length random"), "length min", "length max", 0.1f, 0.1f) : null,
            Cycles = runs, FramesPerSecond = draws.Flag("use animation rate as fps"),
            Sequences = pick is null ? [(int)s.Number("sequence number", 0), (int)s.Number("sequence number", 0)] : [(int)pick.Number("sequence min", 0), (int)pick.Number("sequence max", 0)],
            Material = s.Text("material"), Point = (int)((sphere ?? crate ?? offset)?.Number("control point number", 0) ?? 0),
        };
    }

    internal bool FramesPerSecond { get; init; }
    internal int[] Sequences { get; init; } = [0, 0];
    internal string Material { get; init; } = "";

    static float[] V(Vector3 v) => [v.X, v.Y, v.Z];
    static float Between(float a, float b, float t, float from, float to) => to <= from ? t < from ? a : b : a + (b - a) * Math.Clamp((t - from) / (to - from), 0, 1);
}

