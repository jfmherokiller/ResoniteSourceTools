using System.Numerics;
using SourcePack.Base;
using SourcePacks;
using SourcePacks.Logic;

namespace SourcePack.HalfLife2;

// Two of Black Mesa's own entities. There is no source for them: this follows the Valve Developer Community's pages on them and what the maps do.

/// <summary>env_introcredits: the names scripts/credits.txt has for this map, one after the other, spread evenly over its "totaltime".</summary>
public sealed class IntroCreditsLogic : EntityLogic
{
    const float Size = 0.045f;
    bool rolling;

    protected override void Activate() { if (Key("startactive") is { } s && (s == "1" || s.Equals("On", StringComparison.OrdinalIgnoreCase) || s.Equals("Yes", StringComparison.OrdinalIgnoreCase))) Roll(); }

    void Roll()
    {
        if (rolling) return;
        if (World.Options.Credits is not { } c || !c.Maps.TryGetValue(World.Options.MapName.ToLowerInvariant(), out var mine)) { Effect("warning", "scripts/credits.txt has no names for this map"); return; }
        var names = mine.Names.Select(n => n.StartsWith('#') ? World.Options.Words?.Invoke(n) : n).Where(n => !string.IsNullOrWhiteSpace(n)).ToList();
        if (names.Count == 0) return;
        rolling = true;
        var each = mine.Seconds > 0 ? mine.Seconds / names.Count : c.FadeIn + c.Hold + c.FadeOut;
        // What the file says for one name may be longer than its share.
        var (fadeIn, fadeOut) = (Math.Min(c.FadeIn, each / 3), Math.Min(c.FadeOut, each / 3));
        for (var i = 0; i < names.Count; i++)
        {
            // Down on the left, where the game has health and armor later on.
            var title = new ScreenTitle(names[i]!, 0.06f, 0.84f, c.Color, c.Color, 0, fadeIn, fadeOut, Math.Min(c.Hold, each - fadeIn - fadeOut), 0, Size);
            Think(i * each, () => World.Screen.Enqueue(new TextRequest(null, "intro credits", title)), $"name {i}");
        }
        Think(names.Count * each, () => rolling = false, "done");
        Effect("credits.names", $"{names.Count} in {names.Count * each:0} s");
    }

    protected override bool Input(string input, InputData d)
    {
        if (!input.Equals("Activate", StringComparison.OrdinalIgnoreCase)) return false;
        Roll();
        return true;
    }
}

/// <summary>env_lensflare: on or off, and how bright; what it looks like is the host's business.</summary>
public sealed class LensFlareLogic : EntityLogic
{
    const int StartOn = 1;
    const double Tick = 0.1; // light styles go at ten letters a second
    /// <summary>'FlareStyle'. a = dark, m = normal, z = twice that.</summary>
    static readonly string[] Styles =
    [
        "m", "mmnmmommommnonmmonqnmmo", "abcdefghijklmnopqrstuvwxyzyxwvutsrqponmlkjihgfedcba", "mmmmmaaaaammmmmaaaaaabcdefgabcdefg", "mamamamamama", "jklmnopqrstuvwxyzyxwvutsrqponmlkj", "nmonqnmomnmomomno",
        "mmmaaaabcdefgmmmmaaaammmaamm", "mmmaaammmaaammmabcdefaaaammmmabcdefmmmaaaa", "aaaaaaaazzzzzzzz", "mmamammmmammamamaaamammma", "abcdefghijklmnopqrrqponmlkjihgfedcba", "mmnnmmnnnmmnn",
    ];

    public bool On { get; private set; }
    public float Scale { get; private set; } = 1;
    /// <summary>Given by the map's inputs; null = every part has its own.</summary>
    public Vector3? Color { get; private set; }

    protected override void Spawn() => On = Flag(StartOn);

    /// <summary>How bright it is for someone that far away, if nothing is in between: 1 = as made.</summary>
    public float At(float distance)
    {
        if (!On || Self.Removed) return 0;
        var style = Styles[Int("FlareStyle") is var s && s >= 0 && s < Styles.Length ? s : 0];
        var fades = Float("FlareAttenuation");
        return (style[(int)(Now / Tick) % style.Length] - 'a') / 12f * (fades > 0 ? Math.Clamp(1 - distance / fades, 0, 1) : 1);
    }

    protected override bool Input(string input, InputData d)
    {
        var white = Color ?? Vector3.One;
        float Share() => Math.Clamp((float)IoValue.Atof(d.Value.ToString()) / 255, 0, 1);
        switch (input.ToLowerInvariant())
        {
            case "showlensflare": On = true; break;
            case "hidelensflare": On = false; break;
            case "togglelensflare": On = !On; break;
            case "setscale": Scale = Math.Clamp((float)IoValue.Atof(d.Value.ToString()), 0, 8); return true;
            case "colorredvalue": Color = white with { X = Share() }; return true;
            case "colorgreenvalue": Color = white with { Y = Share() }; return true;
            case "colorbluevalue": Color = white with { Z = Share() }; return true;
            default: return false;
        }
        Effect(On ? "flare.on" : "flare.off");
        return true;
    }

    public override IReadOnlyDictionary<string, string> State => new Dictionary<string, string> { ["on"] = On.ToString() };
}

sealed class IntroCreditsHandler : EntityHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = [new("Activate", "void")];
    public override EntityLogic CreateLogic(SimEntity entity) => new IntroCreditsLogic();
}

sealed class LensFlareHandler : EntityHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = [new("ShowLensFlare", "void"), new("HideLensFlare", "void"), new("ToggleLensFlare", "void"), new("SetScale", "float"), new("ColorRedValue", "float"), new("ColorGreenValue", "float"), new("ColorBlueValue", "float")];
    public override EntityLogic CreateLogic(SimEntity entity) => new LensFlareLogic();
}
