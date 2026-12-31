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

public partial class LightHandler { public override EntityLogic CreateLogic(SimEntity entity) => new LampLogic(); }
public partial class LightSpotHandler { public override EntityLogic CreateLogic(SimEntity entity) => new LampLogic(); }
