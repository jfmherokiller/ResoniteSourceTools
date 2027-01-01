using System.Numerics;
using SourcePacks;
using SourcePacks.Logic;

namespace SourcePack.Base;

/// <summary>
/// CLight (lights.cpp): only lamps with a name do anything, and what they switch is their light style, which all lamps of that name share. "a" is dark, "m" is normal.
/// </summary>
public sealed class LampLogic : EntityLogic
{
    const int StartsOff = 1;
    string pattern = "m";

    public int Style => Int("style");
    public bool On { get; private set; }

    protected override void Spawn()
    {
        if (Key("pattern") is { Length: > 0 } p) pattern = p;
        On = !Flag(StartsOff);
        Tell();
    }

    void Tell() { if (Style >= 32) World.LightStyles[Style] = On; }

    void Turn(bool on)
    {
        On = on;
        Tell();
        Effect("light", on ? "on" : "off");
    }

    // Flickering ones are on; only one that is dark all along is off.
    static bool Shines(string pattern) => pattern.Any(c => char.ToLowerInvariant(c) > 'a');

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "turnon": Turn(true); return true;
            case "turnoff": Turn(false); return true;
            case "toggle": Turn(!On); return true;
            case "setpattern" or "fadetopattern":
                if (d.Value.Text is { Length: > 0 } p) { pattern = p; Turn(Shines(p)); }
                return true;
        }
        return false;
    }

    public override IReadOnlyDictionary<string, string> State => new Dictionary<string, string> { ["on"] = On.ToString(), ["pattern"] = pattern };
}

/// <summary>CEnvProjectedTexture: a lamp that throws a picture. Its colour goes to a new one over 'colortransitiontime'.</summary>
public sealed class ProjectorLogic : EntityLogic
{
    const int StartOn = 1;
    public bool On { get; private set; }
    Vector3 from, to;
    double since;

    /// <summary>Linear, with the strength the fourth number gives; 1 = white at 255.</summary>
    static Vector3 Read(string? text)
    {
        static float Linear(float c) => c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
        var c = Words.Color(text, Vector3.One);
        var n = (text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return new Vector3(Linear(c.X), Linear(c.Y), Linear(c.Z)) * (n.Length > 3 && IoValue.Atof(n[3]) is > 0 and var strong ? (float)strong / 255 : 1);
    }

    /// <summary>How its light is now, against white as strong as the map has it: what the converter makes of a lamp that changes colour.</summary>
    public Vector3 Light
    {
        get
        {
            var takes = Float("colortransitiontime", 0.5f);
            var now = takes <= 0 ? to : Vector3.Lerp(from, to, (float)Math.Clamp((Now - since) / takes, 0, 1));
            var n = (Key("lightcolor") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return now / (n.Length > 3 && IoValue.Atof(n[3]) is > 0 and var strong ? (float)strong / 255 : 1);
        }
    }

    /// <summary>Whether the map's outputs ever give it another colour.</summary>
    public static bool Changes(LogicWorld world, SimEntity lamp) => lamp.Logic is ProjectorLogic
        && world.Entities.Any(e => e.Source is { } s && s.Outputs.Any(c => c.Input.Equals("LightColor", StringComparison.OrdinalIgnoreCase) && world.Find(c.Target, null, e).Contains(lamp)));

    protected override void Spawn()
    {
        On = Flag(StartOn);
        from = to = Read(Key("lightcolor"));
        since = double.MinValue / 2;
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "turnon": On = true; Effect("TurnOn"); return true;
            case "turnoff": On = false; Effect("TurnOff"); return true;
            case "lightcolor":
                var takes = Float("colortransitiontime", 0.5f);
                from = takes <= 0 ? to : Vector3.Lerp(from, to, (float)Math.Clamp((Now - since) / takes, 0, 1));
                (to, since) = (Read(d.Value.ToString()), Now);
                Effect("colour", d.Value.ToString());
                return true;
            case "alwaysupdateon" or "alwaysupdateoff" or "alwaysdrawon" or "alwaysdrawoff" or "stopfollowingtarget" or "enableshadows": return true;
        }
        return false;
    }

    public override IReadOnlyDictionary<string, string> State => new Dictionary<string, string> { ["on"] = On.ToString() };
}

/// <summary>Black Mesa's newLight_*: on by 'Enabled', and as good as off at an intensity of 0. Other intensities than the first aren't shown, and the rays around it neither.</summary>
public sealed class NewLightLogic : EntityLogic
{
    bool enabled;
    float strong;
    public bool On => enabled && strong > 0;

    protected override void Spawn() => (enabled, strong) = (Key("Enabled") is null || Bool("Enabled"), Float("Intensity"));

    protected override bool Input(string input, InputData d)
    {
        var was = On;
        switch (input.ToLowerInvariant())
        {
            case "turnon" or "enable": enabled = true; break;
            case "turnoff" or "disable": enabled = false; break;
            case "toggle": enabled = !enabled; break;
            case "setintensityforlight": strong = d.Value.AsFloat; break;
            case "turnongodrays" or "turnoffgodrays" or "setlightcolor" or "setrange": return true;
            default: return false;
        }
        if (On != was) Effect("light", On ? "on" : "off");
        return true;
    }

    public override IReadOnlyDictionary<string, string> State => new Dictionary<string, string> { ["on"] = On.ToString() };
}

public partial class LightHandler { public override EntityLogic CreateLogic(SimEntity entity) => new LampLogic(); }
public partial class LightSpotHandler { public override EntityLogic CreateLogic(SimEntity entity) => new LampLogic(); }
