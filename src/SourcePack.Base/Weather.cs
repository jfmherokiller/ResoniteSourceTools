using System.Globalization;
using System.Numerics;
using SourcePacks;
using SourcePacks.Logic;

namespace SourcePack.Base;

// What lies over the whole picture: fog, colour correction and wind. Semantics from SDK 2013: fogcontroller.cpp, colorcorrection.cpp with its client side, env_wind_shared.cpp, c_lightglow.cpp.

public static class Words
{
    public static float[] Numbers(string? text) => [.. (text ?? "").Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries).Select(w => float.TryParse(w, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && float.IsFinite(v) ? v : 0)];
    /// <summary>"r g b" from 0 to 255, as 0 to 1.</summary>
    public static Vector3 Color(string? text, Vector3 otherwise) => Numbers(text) is [var r, var g, var b, ..] ? Vector3.Clamp(new Vector3(r, g, b) / 255, Vector3.Zero, Vector3.One) : otherwise;
    public static Vector3 Ahead(Vector3 angles)
    {
        var (sp, cp) = MathF.SinCos(angles.X * MathF.PI / 180);
        var (sy, cy) = MathF.SinCos(angles.Y * MathF.PI / 180);
        return new(cp * cy, cp * sy, -sp);
    }
}

/// <summary>How thick the air is: none up to <see cref="Start"/>, then evenly more, as if <see cref="End"/> were nothing but fog, but never more than <see cref="Most"/>.</summary>
/// <param name="Second">The colour looking along the fog's direction turned round; only with two colours.</param>
public readonly record struct FogLook(bool On, float Start, float End, float Most, Vector3 Color, Vector3 Second)
{
    public static FogLook Between(FogLook a, FogLook b, float share) => share >= 1 ? b : new(a.On || b.On, float.Lerp(a.Start, b.Start, share), float.Lerp(a.End, b.End, share),
        float.Lerp(a.On ? a.Most : 0, b.On ? b.Most : 0, share), Vector3.Lerp(a.On ? a.Color : b.Color, b.On ? b.Color : a.Color, share), Vector3.Lerp(a.On ? a.Second : b.Second, b.On ? b.Second : a.Second, share));
}

/// <summary>CFogController.</summary>
public sealed class FogLogic : EntityLogic
{
    FogLook from, to;
    double changed = double.NegativeInfinity, takes;
    bool blends;

    public bool Gone => Self.Removed;
    /// <summary>SF_FOG_MASTER: the map's own fog, whatever else is switched on.</summary>
    public bool IsMaster => Flag(1);
    /// <summary>When it was switched on last; 0 = the map began with it, null = it's off.</summary>
    public double? Since { get; private set; }
    /// <summary>Seconds it takes to change to this one.</summary>
    public float Takes { get; private set; }
    public Vector3 Direction { get; private set; }
    public bool TwoColours => blends;
    public FogLook Look => FogLook.Between(from, to, takes <= 0 ? 1 : (float)Math.Clamp((World.Time - changed) / takes, 0, 1));

    FogLook next;

    protected override void Spawn()
    {
        var color = Words.Color(Key("fogcolor"), Vector3.One);
        blends = Bool("fogblend");
        from = to = next = new(Bool("fogenable"), Float("fogstart"), Float("fogend"), Key("fogmaxdensity") is { Length: > 0 } ? Math.Clamp(Float("fogmaxdensity"), 0, 1) : 1, color, blends ? Words.Color(Key("fogcolor2"), color) : color);
        Takes = MathF.Max(0, Float("foglerptime"));
        Direction = Bool("use_angles") ? -Words.Ahead(Self.Vector("angles")) : Words.Numbers(Key("fogdir")) is [var x, var y, var z, ..] ? new(x, y, z) : Vector3.UnitX;
        if (to.On) Since = 0;
    }

    void Set(FogLook look) { from = to = next = look; takes = 0; }

    protected override bool Input(string input, InputData d)
    {
        Effect(input, d.Value.Kind == IoValueKind.Void ? null : d.Value.ToString());
        switch (input.ToLowerInvariant())
        {
            case "turnon": Set(Look with { On = true }); Since = World.Time; return true;
            case "turnoff": Set(Look with { On = false }); Since = null; return true;
            case "setstartdist": Set(Look with { Start = d.Value.AsFloat }); return true;
            case "setenddist": Set(Look with { End = d.Value.AsFloat }); return true;
            case "setmaxdensity": Set(Look with { Most = Math.Clamp(d.Value.AsFloat, 0, 1) }); return true;
            case "setcolor": var color = Words.Color(d.Value.ToString(), to.Color); Set(Look with { Color = color, Second = blends ? to.Second : color }); return true;
            case "setcolorsecondary": if (blends) Set(Look with { Second = Words.Color(d.Value.ToString(), to.Second) }); return true;
            case "setangles": if (Words.Numbers(d.Value.ToString()) is [var p, var y, var r, ..]) Direction = -Words.Ahead(new(p, y, r)); return true;
            case "setfarz": return true; // everything is always drawn
            case "setcolorlerpto": var later = Words.Color(d.Value.ToString(), next.Color); next = next with { Color = later, Second = blends ? next.Second : later }; return true;
            case "setcolorsecondarylerpto": if (blends) next = next with { Second = Words.Color(d.Value.ToString(), next.Second) }; return true;
            case "setstartdistlerpto": next = next with { Start = d.Value.AsFloat }; return true;
            case "setenddistlerpto": next = next with { End = d.Value.AsFloat }; return true;
            case "setmaxdensitylerpto": next = next with { Most = Math.Clamp(d.Value.AsFloat, 0, 1) }; return true;
            case "startfogtransition": (from, to) = (Look, next with { On = Look.On }); (changed, takes) = (World.Time, Takes); return true;
        }
        return false;
    }

    public override IReadOnlyDictionary<string, string> State => new Dictionary<string, string> { ["on"] = Look.On.ToString() };
}

/// <summary>CColorCorrection: how much of its table is mixed into the picture, everywhere or around it.</summary>
public sealed class ColorCorrectionLogic : EntityLogic
{
    float from, to;
    double changed;
    float takes, fadeIn, fadeOut;

    public string? File => Key("filename") is { Length: > 0 } f ? f : null;
    public bool Gone => Self.Removed;
    public bool Exclusive => Bool("exclusive");

    float Now => takes <= 0 ? to : float.Lerp(from, to, (float)Math.Clamp((World.Time - changed) / takes, 0, 1));

    protected override void Spawn()
    {
        (fadeIn, fadeOut) = (Float("fadeInDuration"), Float("fadeOutDuration"));
        from = to = Bool("StartDisabled") ? 0 : 1; // not maxweight: the engine only looks at that later on
    }

    /// <summary>Its share for someone who stands there, 0 to 1.</summary>
    public float At(Vector3 place)
    {
        float min = Key("minfalloff") is { Length: > 0 } ? Float("minfalloff") : 0, max = Key("maxfalloff") is { Length: > 0 } ? Float("maxfalloff") : 1000;
        var far = min == -1 || max == -1 || min == max ? 0 : Math.Clamp((Vector3.Distance(place, World.Options.Place?.Invoke(Self) ?? Self.Vector("origin")) - min) / (max - min), 0, 1);
        return Math.Clamp(Now, 0, 1) * (1 - far);
    }

    void Fade(float want, float seconds)
    {
        var full = MathF.Max(Key("maxweight") is { Length: > 0 } ? Float("maxweight") : 1, 1e-3f);
        // Half way there takes half the time.
        (from, to, changed, takes) = (Now, want, World.Time, seconds * Math.Clamp(MathF.Abs(want - Now) / full, 0.01f, 1));
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "enable": Effect("enable"); Fade(Key("maxweight") is { Length: > 0 } ? Float("maxweight") : 1, fadeIn); return true;
            case "disable": Effect("disable"); Fade(0, fadeOut); return true;
            case "setfadeinduration": fadeIn = d.Value.AsFloat; return true;
            case "setfadeoutduration": fadeOut = d.Value.AsFloat; return true;
        }
        return false;
    }

    public override IReadOnlyDictionary<string, string> State => new Dictionary<string, string> { ["on"] = (to > 0).ToString() };
}

/// <summary>CEnvWindShared::WindThink: a steady wind with gusts that turn it. It leans the rain.</summary>
public sealed class WindLogic : EntityLogic
{
    const float Gains = 150, Loses = 15; // units per second, each second
    float speed, goal, yaw;
    double at;

    public Vector3 Velocity
    {
        get
        {
            Blow();
            var (sin, cos) = MathF.SinCos(yaw * MathF.PI / 180);
            return new Vector3(cos, sin, 0) * speed;
        }
    }

    float Any(string low, string high) => float.Lerp(Float(low), MathF.Max(Float(low), Float(high)), (float)World.Random.NextDouble());

    void Blow()
    {
        var dt = (float)(World.Time - at);
        at = World.Time;
        speed = goal > speed ? MathF.Min(goal, speed + Gains * dt) : MathF.Max(goal, speed - Loses * dt);
    }

    protected override void Activate()
    {
        (at, yaw) = (World.Time, Self.Vector("angles").Y);
        speed = goal = Any("minwind", "maxwind");
        Think(Float("mingustdelay") + World.Random.NextDouble() * Math.Max(0, Float("maxgustdelay")), Gust, "wind");
    }

    void Gust()
    {
        Blow();
        goal = Any("mingust", "maxgust");
        var turns = Float("gustdirchange");
        yaw += float.Lerp(-turns, turns, (float)World.Random.NextDouble());
        Fire("OnGustStart", Self);
        Think(Math.Max(0.1, Float("gustduration")), () =>
        {
            Blow();
            goal = Any("minwind", "maxwind");
            Fire("OnGustEnd", Self);
            Think(Math.Max(0.1, Float("mingustdelay") + World.Random.NextDouble() * Math.Max(0, Float("maxgustdelay"))), Gust, "wind");
        }, "wind");
    }

    protected override bool Input(string input, InputData d) => false;
}

/// <summary>env_lightglow: a flare that always looks as big, and fades in and out with the distance.</summary>
public sealed class LightGlowLogic : EntityLogic
{
    const int OneSided = 1;
    public Vector3 Color { get; private set; } = Vector3.One;
    protected override void Spawn() => Color = Words.Color(Key("rendercolor"), Vector3.One);

    /// <summary>C_LightGlowOverlay::CalcSpriteColorAndSize, 0 to 1.</summary>
    public float At(Vector3 eyes, Vector3 place, Vector3 angles)
    {
        if (Flag(OneSided) && Vector3.Dot(eyes - place, Words.Ahead(angles)) < 0) return 0;
        float d = Vector3.Distance(eyes, place), min = Float("MinDist"), max = Float("MaxDist"), outer = Float("OuterMaxDist");
        if (outer > max && d > max) return Math.Clamp(1 - (d - max) / (outer - max), 0, 1);
        return max <= min ? d >= max ? 1 : 0 : Math.Clamp((d - min) / (max - min), 0, 1);
    }

    protected override bool Input(string input, InputData d)
    {
        if (!input.Equals("Color", StringComparison.OrdinalIgnoreCase)) return false;
        Color = Words.Color(d.Value.ToString(), Color);
        return true;
    }
}

public partial class ColorCorrectionHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = PortDocs.Describe(Fgd.Inputs,
        new("Enable", "Mixes its colours in, over 'fadeInDuration'."), new("Disable", "Takes them out, over 'fadeOutDuration'."),
        new("SetFadeInDuration", "Changes 'fadeInDuration'.", Type: "float"), new("SetFadeOutDuration", "Changes 'fadeOutDuration'.", Type: "float"));
    public override EntityLogic CreateLogic(SimEntity entity) => new ColorCorrectionLogic();
    public override SceneEntity Convert(HandlerContext context) => context.WithFeature("color_correction", "filename", "minfalloff", "maxfalloff", "maxweight", "fadeInDuration", "fadeOutDuration", "StartDisabled", "exclusive");
}

public partial class EnvWindHandler
{
    public override IReadOnlyList<IoPort> Outputs { get; } = PortDocs.Describe(Fgd.Outputs, new PortDoc("OnGustStart", "A gust begins."), new PortDoc("OnGustEnd", "It is over."));
    public override EntityLogic CreateLogic(SimEntity entity) => new WindLogic();
    public override SceneEntity Convert(HandlerContext context) => context.WithFeature("wind", "minwind", "maxwind", "mingust", "maxgust", "mingustdelay", "maxgustdelay", "gustduration", "gustdirchange");
}

public partial class EnvLightglowHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = PortDocs.Describe(Fgd.Inputs, new PortDoc("Color", "Changes its colour.", Type: "color255"));
    public override EntityLogic CreateLogic(SimEntity entity) => new LightGlowLogic();
    public override SceneEntity Convert(HandlerContext context) => context.WithFeature("lightglow", "rendercolor", "VerticalGlowSize", "HorizontalGlowSize", "MinDist", "MaxDist", "OuterMaxDist", "GlowProxySize", "HDRColorScale");
}

public partial class EnvProjectedtextureHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = PortDocs.Describe(Fgd.Inputs, new("TurnOn", "Turns the light on."), new("TurnOff", "Turns it off."), new("LightColor", "Gives it another colour, \"r g b strength\", over 'colortransitiontime'.", Type: "string"));
    public override EntityLogic CreateLogic(SimEntity entity) => new ProjectorLogic();
    public override SceneEntity Convert(HandlerContext context) => context.WithFeature("projected_texture", "texturename", "lightfov", "nearz", "farz", "lightcolor", "brightnessscale", "enableshadows");
}
