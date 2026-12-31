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

/// <summary>INFRA's point_viewcontrol flies the player's view along nodes in 'pathlengthinseconds'. The view isn't taken over here, but what waits for the flight to end still happens,
/// and with 'teleportplayertoend' the player stands where it ended: that's how the office's meeting lets them out of its room.</summary>
public sealed class InfraViewControlLogic : EntityLogic
{
    const float EyeHeight = 64;
    bool enabled;
    string? path;

    SimEntity? Last()
    {
        SimEntity? last = null;
        var next = path;
        for (var i = 0; i < 256 && next is { Length: > 0 } && World.Find(next) is { } node; i++) (last, next) = (node, node.Get("nextnode"));
        return last;
    }

    void Fly()
    {
        CancelThink("path");
        if (!enabled || path is null) return;
        Think(Math.Max(0, Float("pathlengthinseconds", 5)), () =>
        {
            if (Bool("disableatend")) enabled = false;
            Fire("OnEndFollow", null);
            if (Bool("teleportplayertoend") && Last() is { } end) World.Teleport(World.Player, end.Vector("origin") - new System.Numerics.Vector3(0, 0, EyeHeight), end.Vector("angles"));
        }, "path");
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "enable": if (!enabled) { enabled = true; Fly(); } return true;
            case "disable": enabled = false; Fly(); return true;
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
