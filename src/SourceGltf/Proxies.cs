using System.Globalization;
using System.Numerics;
using SourceFormats.Materials;

namespace SourceGltf;

/// <summary>
/// Runs a material's "Proxies" block like the engine (SDK 2013 game/client/functionproxy.cpp, mathproxy.cpp, texturescrollmaterialproxy.cpp, baseanimatedtextureproxy.cpp, matrixproxy.cpp):
/// one after the other, each frame, on the material's own variables. <see cref="Record"/> writes down what a variable does over time.
/// </summary>
sealed class Proxies
{
    public const float Step = 1 / 60f;
    /// <summary>Sines faster than this only show the frame rate beating against them in the games. They stay at their middle: no flicker in a headset.</summary>
    const float FastestSine = 1 / 15f;
    /// <summary>PlayerProximity: how far away everybody is taken to be.</summary>
    const float Distance = 200;

    sealed class Var { public float[]? V; public Matrix3x2? M; }

    readonly Dictionary<string, Var> vars = new(StringComparer.OrdinalIgnoreCase);
    readonly List<Action<float>> steps = [];
    readonly HashSet<string> written = new(StringComparer.OrdinalIgnoreCase);
    readonly List<float> periods = [];
    readonly Random random;
    bool noise;

    /// <summary>Texture variable → frames per second.</summary>
    public Dictionary<string, float> Animated { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The variables that say which frame is shown, when something else than <see cref="Animated"/> decides.</summary>
    public bool Writes(string variable) => written.Contains(variable);
    /// <summary>Proxies that aren't done.</summary>
    public List<string> Unknown { get; } = [];
    /// <summary>Seconds after which it may start over.</summary>
    public float Length { get; private set; }

    public Proxies(VmtMaterial vmt)
    {
        random = new Random(1); // the same every time a map is converted
        foreach (var (name, value) in vmt.Parameters) if (name.StartsWith('$') && Parse(name, value) is { } v) vars[name] = v;
        foreach (var name in new[] { "$basetexturetransform", "$texture2transform", "$bumptransform" }) if (!vars.TryGetValue(name, out var v) || v.M is null) vars[name] = new() { M = Matrix3x2.Identity };
        foreach (var name in new[] { "$color", "$color2", "$selfillumtint", "$envmaptint" }) if (!vars.TryGetValue(name, out var v) || v.V is not { Length: 3 }) vars[name] = new() { V = v?.V is [var one] ? [one, one, one] : [1, 1, 1] };
        vars.TryAdd("$alpha", new() { V = [1] });
        foreach (var p in vmt.Block("Proxies")?.Children ?? []) Add(p);
        Length = FindLength();
    }

    static Var? Parse(string name, string text)
    {
        if (name.EndsWith("transform", StringComparison.OrdinalIgnoreCase)) return GltfMaterials.ParseTransform(text) is { } m ? new() { M = m } : null;
        var t = text.Trim();
        if (t.StartsWith('[') || t.StartsWith('{'))
        {
            var parts = t.Trim('[', ']', '{', '}', ' ').Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries).Select(p => Number(p) ?? 0).ToArray();
            return parts.Length == 0 ? null : new() { V = t.StartsWith('{') ? [.. parts.Select(p => p / 255)] : parts };
        }
        return Number(t) is { } f ? new() { V = [f] } : null;
    }

    /// <summary>Like atof: as far as it is a number.</summary>
    static float? Number(string text)
    {
        var n = 0;
        while (n < text.Length && (char.IsAsciiDigit(text[n]) || text[n] is '.' or '-' or '+')) n++;
        return n > 0 && float.TryParse(text.AsSpan(0, n), NumberStyles.Float, CultureInfo.InvariantCulture, out var f) && float.IsFinite(f) ? f : null;
    }

    static (string Name, int Part) Split(string text)
    {
        var at = text.IndexOf('[');
        return at > 0 && Number(text[(at + 1)..]) is { } i ? (text[..at], (int)i) : (text, -1);
    }

    float Get(string name, int part = 0) => vars.TryGetValue(name, out var v) && v.V is { } f && (uint)Math.Max(part, 0) < f.Length ? f[Math.Max(part, 0)] : 0;

    void Set(string text, float value)
    {
        var (name, part) = Split(text);
        if (!vars.TryGetValue(name, out var v) || v.V is null) vars[name] = v = new() { V = new float[Math.Max(part, 0) + 1] };
        if (part >= v.V!.Length) return;
        if (part >= 0) v.V[part] = value; else Array.Fill(v.V, value);
    }

    void Add(KvNode p)
    {
        string? Key(string key) => p.Find(key)?.Value?.Trim() is { Length: > 0 } v ? v : null;
        // A number, or a variable to take it from.
        Func<float> Input(string key, float otherwise)
        {
            if (Key(key) is not { } text) return () => otherwise;
            if (!text.StartsWith('$')) { var f = Number(text) ?? 0; return () => f; }
            var (name, part) = Split(text);
            return () => Get(name, part);
        }
        var result = Key("resultVar");
        void Does(Func<float, float> value)
        {
            if (result is null) return;
            written.Add(Split(result).Name);
            steps.Add(t => Set(result, value(t)));
        }
        // Whole vectors go through one part at a time.
        void Maths(Func<float, float, float> f)
        {
            if (result is null || Key("srcVar1") is not { } first) return;
            written.Add(Split(result).Name);
            var (a, pa) = Split(first);
            var (b, pb) = Split(Key("srcVar2") ?? "");
            steps.Add(_ =>
            {
                var (to, part) = Split(result);
                if (part < 0 && vars.TryGetValue(to, out var v) && v.V is { Length: > 1 } many)
                    for (var i = 0; i < many.Length; i++) many[i] = f(Of(a, pa, i), Of(b, pb, i));
                else Set(result, f(Get(a, pa), Get(b, pb)));
                float Of(string name, int at, int i) => Get(name, at >= 0 ? at : vars.TryGetValue(name, out var s) && s.V is { Length: 1 } ? 0 : i);
            });
        }

        switch (p.Key.ToLowerInvariant())
        {
            case "sine":
            {
                var (period, low, high, offset) = (Input("sinePeriod", 1), Input("sineMin", 0), Input("sineMax", 1), Input("timeOffset", 0));
                var length = period() is 0 ? 1 : MathF.Abs(period());
                if (length >= FastestSine) periods.Add(length);
                Does(t => low() + (high() - low()) * (length < FastestSine ? 0.5f : 0.5f * MathF.Sin(2 * MathF.PI * (t - offset()) / length) + 0.5f));
                break;
            }
            case "linearramp": { var (rate, from) = (Input("rate", 1), Input("initialValue", 0)); Does(t => rate() * t + from()); break; }
            case "currenttime": Does(t => t); break;
            case "gaussiannoise":
            {
                noise = true;
                var (mean, width, low, high) = (Input("mean", 0), Input("halfwidth", 1), Input("minVal", float.MinValue), Input("maxVal", float.MaxValue));
                Does(_ => Math.Min(Math.Max(mean() + width() * MathF.Sqrt(-2 * MathF.Log(1 - random.NextSingle())) * MathF.Cos(2 * MathF.PI * random.NextSingle()), low()), high()));
                break;
            }
            case "uniformnoise": { noise = true; var (low, high) = (Input("minVal", 0), Input("maxVal", 1)); Does(_ => low() + (high() - low()) * random.NextSingle()); break; }
            case "abs": Maths((a, _) => MathF.Abs(a)); break;
            case "equals": Maths((a, _) => a); break;
            case "frac": Maths((a, _) => a - MathF.Truncate(a)); break;
            case "int": Maths((a, _) => MathF.Truncate(a)); break;
            case "add": Maths((a, b) => a + b); break;
            case "subtract": Maths((a, b) => a - b); break;
            case "multiply": Maths((a, b) => a * b); break;
            case "divide": Maths((a, b) => b != 0 ? a / b : a); break;
            case "selectfirstifnonzero": Maths((a, b) => a != 0 ? a : b); break;
            case "clamp":
            {
                var (low, high) = (Input("min", 0), Input("max", 1));
                Maths((a, _) => Math.Min(Math.Max(a, Math.Min(low(), high())), Math.Max(low(), high())));
                break;
            }
            case "wrapminmax":
            {
                var (low, high) = (Input("minVal", 0), Input("maxVal", 1));
                Maths((a, _) => high() <= low() ? low() : low() + (a - low() - MathF.Floor((a - low()) / (high() - low())) * (high() - low())));
                break;
            }
            case "exponential":
            {
                var (scale, offset, low, high) = (Input("scale", 1), Input("offset", 0), Input("minVal", float.MinValue), Input("maxVal", float.MaxValue));
                Maths((a, _) => Math.Min(Math.Max(scale() * MathF.Exp(a + offset()), low()), high()));
                break;
            }
            case "lessorequal":
            {
                if (Key("lessEqualVar") is not { } less || Key("greaterVar") is not { } greater) break;
                var ((l, pl), (g, pg)) = (Split(less), Split(greater));
                Maths((a, b) => a <= b ? Get(l, pl) : Get(g, pg));
                break;
            }
            case "playerproximity": { var scale = Input("scale", 0.002f); Does(_ => Distance * scale()); break; }
            case "texturescroll":
            {
                if (Key("textureScrollVar") is not { } to) break;
                written.Add(to);
                var (rate, angle, scale) = (Input("textureScrollRate", 1), Input("textureScrollAngle", 0), Input("textureScale", 1));
                steps.Add(t =>
                {
                    // Not wrapped into one tile as the engine does, so that a steady scroll can be told from one that isn't.
                    var (sin, cos) = MathF.SinCos(angle() * MathF.PI / 180);
                    var by = new Vector2(cos, sin) * rate() * t;
                    if (vars.TryGetValue(to, out var v) && v.M is not null) v.M = Matrix3x2.CreateScale(scale()) * Matrix3x2.CreateTranslation(by);
                    else { Set(to + "[0]", by.X); Set(to + "[1]", by.Y); }
                });
                break;
            }
            case "texturetransform":
            {
                if (result is null) break;
                written.Add(result);
                var (centre, scale, rotate, translate) = (Key("centerVar"), Key("scaleVar"), Key("rotateVar"), Key("translateVar"));
                Vector2 Two(string? name, float otherwise) => name is null || !vars.TryGetValue(Split(name).Name, out var v) || v.V is not { } f ? new(otherwise) : f.Length > 1 ? new(f[0], f[1]) : new(f[0]);
                steps.Add(_ =>
                {
                    var c = Two(centre, 0.5f);
                    vars[result] = new()
                    {
                        M = Matrix3x2.CreateTranslation(-c) * Matrix3x2.CreateScale(Two(scale, 1)) * Matrix3x2.CreateRotation((rotate is null ? 0 : Get(rotate)) * MathF.PI / 180) * Matrix3x2.CreateTranslation(c + Two(translate, 0)),
                    };
                });
                break;
            }
            case "animatedtexture":
                if (Key("animatedTextureVar") is { } texture) Animated[texture] = Number(Key("animatedTextureFrameRate") ?? "") ?? 15;
                break;
            // Only saves the engine work.
            case "waterlod" or "empty" or "dummy": break;
            // GltfHighlights.cs
            case "usehighlight": break;
            default: Unknown.Add(p.Key.ToLowerInvariant()); break;
        }
    }

    float FindLength()
    {
        var least = noise ? 8f : 1f;
        if (periods.Count == 0) return 10;
        var longest = Math.Min(periods.Max(), 60);
        var (best, off) = (longest, float.MaxValue);
        for (var k = MathF.Ceiling(least / longest); k * longest <= Math.Max(20, longest); k++)
        {
            var miss = periods.Max(p => MathF.Abs(k * longest / p - MathF.Round(k * longest / p)));
            if (miss < off - 0.02f) (best, off) = (k * longest, miss);
        }
        return best;
    }

    /// <summary>Everything that can be seen, over <see cref="Length"/> seconds, every other step.</summary>
    public (float[] Times, Dictionary<string, float[][]> Vectors, Dictionary<string, Matrix3x2[]> Transforms) Record(params string[] names)
    {
        var count = (int)MathF.Round(Length / (2 * Step)) + 1;
        var times = new float[count];
        var vectors = names.Where(n => vars.TryGetValue(n, out var v) && v.M is null && written.Contains(n)).ToDictionary(n => n, _ => new float[count][], StringComparer.OrdinalIgnoreCase);
        var transforms = names.Where(n => vars.TryGetValue(n, out var v) && v.M is not null && written.Contains(n)).ToDictionary(n => n, _ => new Matrix3x2[count], StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < count * 2; i++)
        {
            foreach (var s in steps) s(i * Step);
            if (i % 2 != 0) continue;
            times[i / 2] = i * Step;
            foreach (var (n, list) in vectors) list[i / 2] = [.. vars[n].V!];
            foreach (var (n, list) in transforms) list[i / 2] = vars[n].M ?? Matrix3x2.Identity;
        }
        return (times, vectors, transforms);
    }
}

/// <summary>How a texture lies on a surface over time, for a host that puts V upside down: scale, and an offset that starts at <see cref="Offset"/> and either drifts or follows keys.</summary>
/// <param name="Speed">Per second; null when it doesn't drift.</param>
/// <param name="Keys">Offsets (u, v) every 1/30 s; null when it doesn't jump about.</param>
public sealed record TextureMotion(float[] Scale, float[] Offset, float[]? Speed, float[]? Keys)
{
    internal bool Moves => Speed is not null || Keys is not null;

    /// <param name="fixedPart">What the mesh's own coordinates already went through.</param>
    internal static TextureMotion From(Matrix3x2[] path, float[] times, Matrix3x2 fixedPart)
    {
        if (!Matrix3x2.Invert(fixedPart, out var undo)) undo = Matrix3x2.Identity;
        path = [.. path.Select(m => undo * m)];
        var (scale, count) = (new Vector2(path[0].M11, path[0].M22), path.Length);
        // V counts from the bottom there: v' = 1 - (s (1 - v) + t).
        var at = path.Select(m => new Vector2(m.M31, 1 - scale.Y - m.M32)).ToArray();
        var speed = (at[^1] - at[0]) / Math.Max(times[^1], 1e-3f);
        float[]? drift = speed.Length() > 1e-4f ? [speed.X, speed.Y] : null, keys = null;
        if (Enumerable.Range(0, count).Any(i => Vector2.Distance(at[i], at[0] + speed * times[i]) > 1e-3f * (1 + speed.Length())))
        {
            // It starts over at the end: what has gone a good part of a tile by then goes a whole number of them.
            var gone = at[^1] - at[0];
            Vector2 whole = new(Whole(gone.X), Whole(gone.Y));
            static float Whole(float g) => MathF.Abs(g) < 0.25f ? g : MathF.Abs(g) < 1 ? MathF.Sign(g) : MathF.Round(g);
            (drift, keys) = (null, [.. Enumerable.Range(0, count).SelectMany(i => { var p = at[i] + (whole - gone) * i / (count - 1); return new[] { p.X, p.Y }; })]);
        }
        return new([scale.X, scale.Y], [at[0].X, at[0].Y], drift, keys);
    }
}

/// <summary>What a material does by itself. Files are in the shared folder next to the map.</summary>
/// <param name="Material">Its name in the .glb.</param>
public sealed record MaterialMotion(string Material)
{
    public TextureMotion? Texture { get; init; }
    /// <summary>With <see cref="Mask"/>: the picture without the second one in it.</summary>
    public string? Picture { get; init; }
    /// <summary>A second texture over the first; its brightness and alpha multiply the opacity.</summary>
    public string? Mask { get; init; }
    public TextureMotion? MaskTexture { get; init; }
    /// <summary>With <see cref="Mask"/>: the hue that is lost that way, and for a screen what its colour had of the mask already; multiplied into the tint (linear).</summary>
    public float[] MaskTint { get; init; } = [1, 1, 1];
    /// <summary>Shown one after the other.</summary>
    public string[] Frames { get; init; } = [];
    public float FramesPerSecond { get; init; }
    /// <summary>Brightness and opacity (r, g, b, a) relative to the material's own, at its least and most.</summary>
    public float[]? Low { get; init; }
    public float[]? High { get; init; }
    /// <summary>0 = low, 1 = high, every 1/30 s.</summary>
    public float[]? Pulse { get; init; }
}
