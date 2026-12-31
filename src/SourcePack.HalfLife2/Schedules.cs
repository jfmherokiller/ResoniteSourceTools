using System.Numerics;
using SourcePacks;
using SourcePacks.Logic;

namespace SourcePack.HalfLife2;

/// <summary>aiscripted_schedule (CAI_ScriptedSchedule): sends people to a place, or along a chain of path_corner. Its fighting kinds do nothing: nobody fights here.</summary>
public sealed class ScheduleLogic : EntityLogic
{
    const int Repeatable = 4;
    const int WalkTo = 1, RunTo = 2, WalkPath = 4, RunPath = 5;
    bool done;

    /// <summary>What someone sent by it needs to be able to do; null = it moves nobody.</summary>
    public static string? Movement(string? schedule) => (int)IoValue.Atof(schedule ?? "") switch { WalkTo or WalkPath => CharacterLogic.Walk, RunTo or RunPath => CharacterLogic.Run, _ => null };

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "startschedule": if (!done || Flag(Repeatable)) Think(0, () => Try(d.Activator)); return true;
            case "stopschedule": CancelThink(); return true;
        }
        return false;
    }

    void Try(SimEntity? activator)
    {
        if (Key("m_iszEntity") is not { Length: > 0 } name || Movement(Key("schedule")) is not { } movement) return;
        var (here, radius) = (Self.Vector("origin"), Float("m_flRadius"));
        var able = CharacterLogic.Called(World, name, activator, Self).Select(e => e.Logic).OfType<CharacterLogic>().Where(c => c.Script is null && (radius <= 0 || Vector3.Distance(c.Position, here) <= radius)).ToList();
        if (able.Count == 0) { Think(1, () => Try(activator)); return; } // the engine keeps looking as well
        done = true;
        if (Key("goalent") is not { Length: > 0 } g || World.Find(g, activator, Self).FirstOrDefault() is not { } goal) { Effect("warning", $"no goal '{Key("goalent")}'"); return; }
        foreach (var c in Bool("graball") ? able : [.. able.Take(1)])
        {
            c.Unbusy();
            c.Show();
            Send(c, goal, movement, Int("schedule") is WalkPath or RunPath, 64);
        }
    }

    static void Send(CharacterLogic c, SimEntity goal, string movement, bool path, int most) => c.GoTo(goal.Vector("origin") is var at && c.World.Options.Floor?.Invoke(at, 160) is { } ground ? at with { Z = ground } : goal.Vector("origin"), movement, movement == CharacterLogic.Run, () =>
    {
        // The next stretch comes first: what the corner does may take them away.
        if (path && most > 0 && goal.Get("target") is { Length: > 0 } t && c.World.Find(t) is { } next) Send(c, next, movement, true, most - 1);
        else c.Keep(CharacterLogic.Idle);
        if (path) c.World.FireOutput(goal, "OnPass", IoValue.Void, c.Self);
    });
}

sealed class ScheduleHandler : EntityHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = [new("StartSchedule", "void"), new("StopSchedule", "void")];
    public override IReadOnlyList<IoPort> Outputs { get; } = [];
    public override EntityLogic CreateLogic(SimEntity entity) => new ScheduleLogic();
}

/// <summary>
/// prop_vehicle_choreo_generic: a seat for a scene. Here nobody is held in it: getting in puts the player there, and they may get up. One that rides on something else moves nobody,
/// since only its place on the map is known here.
/// </summary>
public sealed class ChoreoVehicleLogic : EntityLogic
{
    bool taken;

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "entervehicle" or "entervehicleimmediate":
                if (Key("parentname") is not { Length: > 0 }) World.Teleport(World.Player, Self.Vector("origin"), Self.Vector("angles"));
                taken = true;
                Fire("PlayerOn", World.Player);
                return true;
            case "exitvehicle":
                if (taken) Fire("PlayerOff", World.Player);
                taken = false;
                return true;
            case "lock" or "unlock" or "open" or "close" or "viewlock": return true;
        }
        return false;
    }
}

sealed class ChoreoVehicleHandler : EntityHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = [new("EnterVehicle", "void"), new("EnterVehicleImmediate", "void"), new("ExitVehicle", "void"), new("Lock", "void"), new("Unlock", "void"), new("Open", "void"), new("Close", "void"), new("Viewlock", "bool")];
    public override IReadOnlyList<IoPort> Outputs { get; } = [new("PlayerOn", "void"), new("PlayerOff", "void"), new("OnOpen", "void"), new("OnClose", "void")];
    public override EntityLogic CreateLogic(SimEntity entity) => new ChoreoVehicleLogic();
}
