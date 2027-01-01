using System.Numerics;
using System.Text;
using SourcePacks;
using SourcePacks.Logic;

namespace SourcePack.Base;

// What the engine draws over the picture or does to it. Semantics from SDK 2013: EnvFade.cpp, EnvShake.cpp, EnvMessage.cpp, EnvHudHint.cpp, textstatsmgr/maprules.cpp (game_text)
// and their client sides view_effects.cpp, message.cpp, hud_credits.cpp, hud_hintdisplay.cpp.

static class Viewers
{
    /// <summary>"The local player" of a game for one is everybody here; whoever set it off, if that was a player.</summary>
    public static SimEntity? Of(SimEntity? activator, LogicWorld world) => activator is { ClassName: "player" } && !ReferenceEquals(activator, world.Player) ? activator : null;
}

/// <summary>CEnvFade.</summary>
public sealed class FadeLogic : EntityLogic
{
    const int In = 1, OnlyActivator = 4, StayOut = 8;

    protected override bool Input(string input, InputData d)
    {
        var back = input.Equals("FadeReverse", StringComparison.OrdinalIgnoreCase);
        if (!back && !input.Equals("Fade", StringComparison.OrdinalIgnoreCase)) return false;
        var who = Flag(OnlyActivator) ? Viewers.Of(d.Activator, World) : null;
        var fade = new FadeRequest(who, Words.Color(Key("rendercolor"), Vector3.Zero), Math.Clamp(Int("renderamt", 255), 0, 255) / 255f, Flag(In) != back, Flag(StayOut), Math.Max(0, Float(back ? "ReverseFadeDuration" : "duration")), Math.Max(0, Float("holdtime")));
        World.Screen.Enqueue(fade);
        Effect("fade", FormattableString.Invariant($"{(fade.In ? "in" : "out")} {fade.Duration:0.##} s{(fade.Stay ? ", stays" : "")}"));
        Fire("OnBeginFade", d.Activator);
        return true;
    }
}

/// <summary>CEnvShake.</summary>
public sealed class ShakeLogic : EntityLogic
{
    const int Everyone = 1, Physics = 8, NoView = 32;
    float amplitude, frequency;

    protected override void Spawn() => (amplitude, frequency) = (Float("amplitude", 4), Float("frequency", 2.5f));

    void Do(ShakeCommand command)
    {
        World.Screen.Enqueue(new ShakeRequest(Self, command, Math.Min(amplitude, ShakeRequest.Strongest), frequency, Float("duration", 1), Flag(Everyone) ? 0 : Float("radius", 500), !Flag(NoView), Flag(Physics)));
        Effect("shake", command.ToString());
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "startshake": Do(ShakeCommand.Start); return true;
            case "stopshake": Do(ShakeCommand.Stop); return true;
            case "amplitude": amplitude = (float)IoValue.Atof(d.Value.ToString()); Do(ShakeCommand.Amplitude); return true;
            case "frequency": frequency = (float)IoValue.Atof(d.Value.ToString()); Do(ShakeCommand.Frequency); return true;
        }
        return false;
    }
}

/// <summary>CMessage: a text of scripts/titles.txt.</summary>
public sealed class MessageLogic : EntityLogic, ISoundLogic
{
    const int Once = 1, All = 2;
    public IEnumerable<string?> Sounds => [Key("messagesound")];

    void Show(SimEntity? activator)
    {
        var name = Key("message") ?? "";
        if (World.Options.Title?.Invoke(name) is { } title)
        {
            // Several can be up at a time; the same one again only starts over.
            World.Screen.Enqueue(new TextRequest(Flag(All) ? null : Viewers.Of(activator, World), "message " + name.ToLowerInvariant(), title));
            Effect("message", title.Text.Replace("\n", " / "));
        }
        else if (name.Length > 0) Effect("warning", $"no text '{name}' in scripts/titles.txt");
        if (Key("messagesound") is { Length: > 0 } sound) Play("body", sound, Float("messagevolume", 10) is var v and > 0 ? Math.Min(v / 10, 1) : 1);
        Fire("OnShowMessage", activator);
        if (Flag(Once)) Remove();
    }

    protected override void Use(SimEntity? activator, SimEntity? caller) => Show(null);

    protected override bool Input(string input, InputData d)
    {
        if (!input.Equals("ShowMessage", StringComparison.OrdinalIgnoreCase)) return false;
        Show(d.Activator);
        return true;
    }
}

/// <summary>CEnvHudHint: which key does what, for a few seconds.</summary>
public sealed class HudHintLogic : EntityLogic
{
    const int All = 1;
    const float Seconds = 8; // HudAnimations.txt, "KeyHintMessageShow"; every game has its own
    static readonly float[] Color = [1, 1, 1];

    /// <summary>The engine puts in the player's own keys; these are Resonite's.</summary>
    static readonly Dictionary<string, string> Keys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["use"] = "CLICK", ["attack"] = "CLICK", ["attack2"] = "RIGHT CLICK", ["jump"] = "SPACE", ["duck"] = "C", ["speed"] = "SHIFT", ["forward"] = "W", ["back"] = "S", ["moveleft"] = "A", ["moveright"] = "D",
    };

    /// <summary>"%+use% PICK UP" → one line for each key.</summary>
    internal static string Lines(string text)
    {
        var parts = text.Split('%');
        if (parts.Length < 3) return text.Trim();
        var lines = new StringBuilder(parts[0].Trim());
        for (var i = 1; i < parts.Length; i += 2)
        {
            var key = parts[i].TrimStart('+');
            if (lines.Length > 0) lines.Append('\n');
            // Nothing here does what the others do ("impulse 100", the flashlight).
            if (Keys.TryGetValue(key, out var here)) lines.Append('[').Append(here).Append("]  ");
            lines.Append(parts.ElementAtOrDefault(i + 1)?.Trim());
        }
        return lines.ToString();
    }

    protected override bool Input(string input, InputData d)
    {
        var show = input.Equals("ShowHudHint", StringComparison.OrdinalIgnoreCase);
        if (!show && !input.Equals("HideHudHint", StringComparison.OrdinalIgnoreCase)) return false;
        var name = show ? Key("message") ?? "" : "";
        // A name nobody knows isn't for showing; plain words are.
        var words = name.Length == 0 ? null : World.Options.Words?.Invoke(name) ?? (name.Contains(' ') ? name : null);
        if (name.Length > 0 && words is null) Effect("warning", $"no words for '{name}'");
        World.Screen.Enqueue(new TextRequest(Flag(All) ? null : Viewers.Of(d.Activator, World), "hint", string.IsNullOrWhiteSpace(words) ? null : new(Lines(words), -1, 0.8f, Color, Color, 0, 0.5f, 1, Seconds, 0, 0.038f)));
        Effect(show ? "hint" : "hint.off", words);
        return true;
    }
}

/// <summary>env_instructor_hint (Left 4 Dead and later): a hint with a key, until it is ended or its time is up. The game hangs it in the room at its target; here it is where the other hints are.</summary>
public sealed class InstructorHintLogic : EntityLogic
{
    static readonly float[] White = [1, 1, 1];
    bool shown;

    void Show(SimEntity? activator, string? words)
    {
        World.Screen.Enqueue(new TextRequest(Viewers.Of(activator, World), "hint", words is null ? null : new(words, -1, 0.8f, White, White, 0, 0.5f, 0.5f, Float("hint_timeout") is > 0 and var t ? t : 3600, 0)));
        shown = words is not null;
        Effect(shown ? "hint" : "hint.off", words);
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "showhint":
                var name = Key("hint_caption") ?? "";
                if ((World.Options.Words?.Invoke(name) ?? (name.StartsWith('#') ? null : name)) is not { Length: > 0 } words) { Effect("warning", $"no words for '{name}'"); return true; }
                var key = Key("hint_icon_onscreen") is "use_binding" && Key("hint_binding") is { Length: > 0 } b ? b : null;
                Show(d.Activator, HudHintLogic.Lines(key is null ? words : $"%{key}%{words}"));
                return true;
            case "endhint":
                if (shown) Show(d.Activator, null); // another one may be up by now
                return true;
        }
        return false;
    }
}

/// <summary>CGameText.</summary>
public sealed class GameTextLogic : EntityLogic
{
    const int All = 1;
    string text = "";
    float x, y;
    Vector3 color, color2;

    protected override void Spawn() => (text, x, y, color, color2) = (Key("message") ?? "", Float("x", -1), Float("y", -1), Words.Color(Key("color"), new(0.4f)), Words.Color(Key("color2"), new(0.94f, 0.43f, 0)));

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "display":
                var words = (World.Options.Words?.Invoke(text) ?? text).Replace("\\n", "\n");
                World.Screen.Enqueue(new TextRequest(Flag(All) ? null : Viewers.Of(d.Activator, World), $"text {Int("channel", 1)}", string.IsNullOrWhiteSpace(words) ? null
                    : new(words, x, y, [color.X, color.Y, color.Z], [color2.X, color2.Y, color2.Z], Int("effect"), Float("fadein", 1.5f), Float("fadeout", 0.5f), Float("holdtime", 1.2f), Float("fxtime", 0.25f))));
                Effect("text", words);
                return true;
            case "settext": text = d.Value.ToString(); return true;
            case "setposx": x = d.Value.AsFloat; return true;
            case "setposy": y = d.Value.AsFloat; return true;
            case "settextcolor": color = Words.Color(d.Value.ToString(), color); return true;
            case "settextcolor2": color2 = Words.Color(d.Value.ToString(), color2); return true;
        }
        return false;
    }
}

/// <summary>CCredits with CHudCredits, which knows all the rest: the game's name, names at the beginning in threes, and the long list at the end.</summary>
public sealed class CreditsLogic : EntityLogic
{
    const int Together = 3, PageLines = 12;
    const float NameSize = 0.042f;
    float logoLength;

    void Text(string channel, ScreenTitle title) => World.Screen.Enqueue(new TextRequest(null, channel, title));
    string Name(string name) => (name.StartsWith('#') ? World.Options.Words?.Invoke(name) : name) ?? "";

    void Logo(GameCredits c)
    {
        // It rises from -128 to 255 in 5 seconds.
        const float Rise = 5, Unseen = Rise * 128 / 383;
        var hold = logoLength > 0 ? logoLength : 5;
        Think(Unseen, () => Text("logo", new(c.Logo2.Length > 0 ? $"{c.Logo}\n{c.Logo2}" : c.Logo, -1, -1, c.Color, c.Color, 0, Rise - Unseen, 2, hold, 0, 0.13f)), "logo");
        Effect("credits.logo", c.Logo);
    }

    void Intro(GameCredits c)
    {
        var ends = new double[c.Intro.Length];
        var life = c.FadeIn + c.Hold + c.FadeOut;
        for (var i = 0; i < c.Intro.Length; i++)
        {
            double start = 0;
            var more = 0f;
            if (i >= Together)
            {
                start = Math.Max(life + c.LogoTime, ends[i - Together] - c.Next);
                more = i < 2 * Together ? i - Together + 1 : c.Pause;
            }
            ends[i] = start + life + more;
            if (Name(c.Intro[i]) is not { Length: > 0 } name) continue;
            var title = new ScreenTitle(name, c.X, c.Y + i % Together * NameSize * 1.2f, c.Color, c.Color, 0, c.FadeIn, c.FadeOut, c.Hold + more, 0, NameSize);
            var slot = $"credits {i % Together}";
            Think(start, () => Text(slot, title), $"name {i}");
        }
        Effect("credits.names", c.Intro.Length.ToString());
    }

    /// <summary>The engine rolls them over the picture; here they come page by page in the same time.</summary>
    void Outro(GameCredits c)
    {
        var pages = c.Outro.Select(Name).Where(n => n.Length > 0).Chunk(PageLines).ToList();
        var each = pages.Count == 0 ? 0 : Math.Max(4, c.Scroll / pages.Count);
        for (var i = 0; i < pages.Count; i++)
        {
            var title = new ScreenTitle(string.Join('\n', pages[i]), -1, -1, c.Color, c.Color, 0, 0.7f, 0.7f, each - 1.5f, 0, NameSize);
            Think(i * each, () => Text("credits 0", title), $"page {i}");
        }
        Think(pages.Count * each, () => Fire("OnCreditsDone", Self), "done");
        Effect("credits.end", $"{pages.Count} pages");
    }

    protected override bool Input(string input, InputData d)
    {
        var show = input.ToLowerInvariant() switch { "showlogo" => Logo, "rollcredits" => Intro, "rolloutrocredits" => Outro, _ => (Action<GameCredits>?)null };
        if (show is not null)
        {
            if (World.Options.Credits is { } c) show(c);
            else Effect("warning", "no scripts/credits.txt");
            return true;
        }
        if (!input.Equals("SetLogoLength", StringComparison.OrdinalIgnoreCase)) return false;
        logoLength = d.Value.AsFloat;
        return true;
    }
}

public partial class EnvMessageHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = PortDocs.Describe(Fgd.Inputs, new PortDoc("ShowMessage", "Shows the text 'message' of scripts/titles.txt and plays 'messagesound'; with flag 1 only once.", ["OnShowMessage"]));
    public override IReadOnlyList<IoPort> Outputs { get; } = PortDocs.Describe(Fgd.Outputs, new PortDoc("OnShowMessage", "It was shown."));
    public override EntityLogic CreateLogic(SimEntity entity) => new MessageLogic();
}

public partial class EnvHudhintHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = PortDocs.Describe(Fgd.Inputs, new("ShowHudHint", "Shows which key does what, as 'message' says."), new("HideHudHint", "Takes it away."));
    public override EntityLogic CreateLogic(SimEntity entity) => new HudHintLogic();
}

public partial class EnvCreditsHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = PortDocs.Describe(Fgd.Inputs,
        new("ShowLogo", "Shows the game's name."), new("RollCredits", "Shows the names of the beginning, three at a time."), new("RollOutroCredits", "Shows the names of the end.", ["OnCreditsDone"]),
        new("SetLogoLength", "Seconds the name stays from now on.", Type: "float"));
    public override IReadOnlyList<IoPort> Outputs { get; } = PortDocs.Describe(Fgd.Outputs, new PortDoc("OnCreditsDone", "The names of the end are through."));
    public override EntityLogic CreateLogic(SimEntity entity) => new CreditsLogic();
}
