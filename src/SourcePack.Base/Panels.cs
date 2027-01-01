using SourcePacks;
using SourcePacks.Logic;

namespace SourcePack.Base;

/// <summary>
/// vgui_screen whose panels come from a layout file, such as the slides in INFRA's meeting. The converter makes a look for each panel the map shows and hides, writes their names into
/// <see cref="PanelsKey"/> (the one on top last, "+" in front of those that show from the start) and a last look with none of them.
/// </summary>
public sealed class PanelScreenLogic : EntityLogic
{
    public const string PanelsKey = "script_panels";
    string[] names = [];
    bool[] shown = [];

    protected override void Spawn()
    {
        var all = (Key(PanelsKey) ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        names = [.. all.Select(n => n.TrimStart('+'))];
        shown = [.. all.Select(n => n.StartsWith('+'))];
        Show();
    }

    void Show() => Self.Look = Array.LastIndexOf(shown, true) is >= 0 and var top ? top : shown.Length;

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "showpanel" or "hidepanel":
                var i = Array.FindIndex(names, n => n.Equals(d.Value.Text?.Trim(), StringComparison.OrdinalIgnoreCase));
                if (i >= 0) shown[i] = input.Equals("ShowPanel", StringComparison.OrdinalIgnoreCase);
                Show();
                Effect("panel", $"{(Self.Look < names.Length ? names[Self.Look] : "none")} on top");
                return true;
            // A screen that isn't active shows nothing.
            case "setactive": World.Accept(Self, "EnableDraw", IoValue.Void, null, null); return true;
            case "setinactive": World.Accept(Self, "DisableDraw", IoValue.Void, null, null); return true;
        }
        return false;
    }
}
public partial class VguiScreenHandler { public override EntityLogic CreateLogic(SimEntity entity) => new PanelScreenLogic(); }

/// <summary>cycler (h_cycler.cpp): a model that plays what it is told.</summary>
public sealed class CyclerLogic : EntityLogic, IAnimatedLogic
{
    public string? Sequence { get; private set; }
    public int Plays { get; private set; }
    public float PlaybackRate => 1;

    protected override bool Input(string input, InputData d)
    {
        if (!input.Equals("SetSequence", StringComparison.OrdinalIgnoreCase) || d.Value.Text is not { Length: > 0 } name) return false;
        (Sequence, Plays) = (name, Plays + 1);
        Effect("animation", name);
        return true;
    }
}
public partial class CyclerHandler { public override EntityLogic CreateLogic(SimEntity entity) => new CyclerLogic(); }
/// <summary>A blur of the whole picture; nobody's view is changed here.</summary>
public partial class EnvScreeneffectHandler { public override EntityLogic CreateLogic(SimEntity entity) => new KnownLogic(); }

/// <summary>
/// env_particlescript: a model that isn't drawn, whose moving points carry pictures, such as the scanners that circle the Citadel. Its animations say which picture goes where and when.
/// </summary>
public sealed class ParticleScriptLogic : EntityLogic, IAnimatedLogic
{
    public string? Sequence { get; private set; }
    public int Plays { get; private set; }
    public float PlaybackRate => 1;

    protected override bool Input(string input, InputData d)
    {
        if (!input.Equals("SetSequence", StringComparison.OrdinalIgnoreCase) || d.Value.Text is not { Length: > 0 } name) return false;
        World.Particles.Enqueue(new(Self, "*", false, true)); // C_EnvParticleScript::OnDataChanged
        Sequence = name;
        Plays++;
        Effect("animation", name);
        return true;
    }
}
public partial class EnvParticlescriptHandler { public override EntityLogic CreateLogic(SimEntity entity) => new ParticleScriptLogic(); }
