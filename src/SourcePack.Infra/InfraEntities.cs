using SourcePack.Base;
using System.Numerics;
using SourceEntities;
using SourcePacks;
using SourcePacks.Logic;

namespace SourcePack.Infra;

/// <summary>Things a player presses that aren't doors or buttons.</summary>
public interface IInfraUsable;

/// <summary>infra_document: read it (OnUsed), put it away (OnRead). There is no reading view here, so both come at once; the page is on the model.</summary>
public sealed class InfraDocumentLogic : EntityLogic, IInfraUsable
{
    bool enabled;
    protected override void Spawn() => enabled = !Bool("StartDisabled");
    protected override void Use(SimEntity? activator, SimEntity? caller) { if (enabled) { Fire("OnUsed", activator); Fire("OnRead", activator); } }
    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant()) { case "enable": enabled = true; return true; case "disable": enabled = false; return true; }
        return false;
    }
}

/// <summary>Geocaches and batteries: using one takes it away.</summary>
public sealed class InfraPickupLogic : EntityLogic, IInfraUsable
{
    protected override void Use(SimEntity? activator, SimEntity? caller) { Fire("OnPickedUp", activator); Remove(); }
}

/// <summary>Corruption, repair, water flow meter and mistake targets: a stat that Trigger marks once and Untrigger (not for corruption) takes back. Nothing while disabled.</summary>
public sealed class InfraTargetLogic : EntityLogic
{
    bool enabled;
    public bool Triggered { get; private set; }
    protected override void Spawn() => enabled = !Bool("StartDisabled");

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "enable": enabled = true; return true;
            case "disable": enabled = false; return true;
            case "trigger": if (enabled && !Triggered) { Triggered = true; Fire("OnTriggered", d.Activator); } return true;
            case "untrigger" when !Self.ClassName.Equals("infra_corruption_target", StringComparison.OrdinalIgnoreCase):
                if (enabled && Triggered) { Triggered = false; Fire("OnUntriggered", d.Activator); }
                return true;
        }
        return false;
    }

    public override IReadOnlyDictionary<string, string> State => new Dictionary<string, string> { ["triggered"] = Triggered.ToString() };
}

/// <summary>infra_use_highlight_control: whether its target lights up for those near it, and stands out for who looks at it.</summary>
public sealed class InfraHighlightControlLogic : EntityLogic
{
    public bool Highlights { get; private set; }
    public bool Outline { get; private set; }
    protected override void Spawn() => (Highlights, Outline) = (Self.Get("HighlightsEnabled") is not "0", Self.Get("SelectionOutlineEnabled") is not "0");

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "enabletargetusehighlights": Highlights = true; return true;
            case "disabletargetusehighlights": Highlights = false; return true;
            case "enabletargetselectionoutline": Outline = true; return true;
            case "disabletargetselectionoutline": Outline = false; return true;
        }
        return false;
    }
}

/// <summary>infra_use_highlight_hint: its Target shows that its UseEntity can be used.</summary>
public sealed class InfraHighlightHintLogic : EntityLogic;

/// <summary>INFRA's point_viewcontrol flies the player's view along nodes in 'pathlengthinseconds'. With 'teleportplayertoend' the player stands where it ended: that's how the office's
/// meeting lets them out of its room.</summary>
public sealed class InfraViewControlLogic : EntityLogic, IViewLogic
{
    string? path;
    double since;
    List<(Vector3 At, Quaternion Turn)> stops = [];

    public bool On { get; private set; }
    public SimEntity? Viewer { get; private set; }
    public bool Holds => !Bool("allowcontrols");
    public float Fov => Float("fov");
    public Vector3 Offset => default;
    public SimEntity? LookAt => null;
    public string? LookPoint => null;
    public bool Snaps => true;

    static (Vector3, Quaternion) Spot(SimEntity e) => (e.Vector("origin"), Views.Rotation(e.Vector("angles")));

    IEnumerable<SimEntity> Nodes()
    {
        var next = path;
        for (var i = 0; i < 256 && next is { Length: > 0 } && World.Find(next) is { } node; i++) { yield return node; next = node.Get("nextnode"); }
    }

    public (Vector3 At, Quaternion Turn)? Flight
    {
        get
        {
            if (stops.Count == 0) return Spot(Self);
            var share = (float)Math.Clamp((Now - since) / Math.Max(0.01, Float("pathlengthinseconds", 5)), 0, 1);
            if (Bool("smoothspeed")) share = share * share * (3 - 2 * share);
            var at = share * (stops.Count - 1);
            var i = Math.Min((int)at, stops.Count - 2);
            if (i < 0) return stops[0];
            var t = at - i;
            Vector3 b = stops[i].At, c = stops[i + 1].At, a = i > 0 ? stops[i - 1].At : 2 * b - c, d = i + 2 < stops.Count ? stops[i + 2].At : 2 * c - b;
            return (0.5f * (2 * b + (c - a) * t + (2 * a - 5 * b + 4 * c - d) * (t * t) + (3 * b - a - 3 * c + d) * (t * t * t)), Quaternion.Slerp(stops[i].Turn, stops[i + 1].Turn, t));
        }
    }

    void Fly()
    {
        CancelThink("path");
        stops = [];
        if (!On || path is null) return;
        since = Now;
        if (Bool("startatplayer") && Views.Of(World, Viewer) is var (eyes, look)) stops.Add((eyes, look.LengthSquared() > 1e-6f ? Views.Rotation(new(MathF.Atan2(-look.Z, new Vector2(look.X, look.Y).Length()) * 180 / MathF.PI, MathF.Atan2(look.Y, look.X) * 180 / MathF.PI, 0)) : Views.Rotation(Self.Vector("angles"))));
        stops.AddRange(Nodes().Select(Spot));
        Think(Math.Max(0, Float("pathlengthinseconds", 5)), () =>
        {
            var last = Nodes().LastOrDefault();
            if (Bool("disableatend")) On = false;
            Fire("OnEndFollow", null);
            if (Bool("teleportplayertoend") && last is not null) World.Teleport(Viewer ?? World.Player, last.Vector("origin") - new Vector3(0, 0, Views.EyeHeight), last.Vector("angles"));
        }, "path");
    }

    public void Disable() { On = false; Fly(); }
    protected override void OnRemove() => On = false;

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "enable":
                if (On) return true;
                Views.EndOthers(World, this);
                (On, Viewer) = (true, d.Activator?.ClassName == "player" ? d.Activator : null);
                Fly();
                return true;
            case "disable": Disable(); return true;
            case "settargetnode": path = d.Value.Text is { Length: > 0 } n ? n : null; Fly(); return true;
            case "reverse": Fly(); return true;
        }
        return false;
    }
}

public sealed class InfraHandler<T>(string[] inputs, string[] outputs) : EntityHandler where T : EntityLogic, new()
{
    public override IReadOnlyList<IoPort> Inputs { get; } = [.. inputs.Select(i => new IoPort(i, i == "SetTargetNode" ? "string" : "void", ""))];
    public override IReadOnlyList<IoPort> Outputs { get; } = [.. outputs.Select(o => new IoPort(o, "void", ""))];
    public override EntityLogic CreateLogic(SimEntity entity) => new T();
}
