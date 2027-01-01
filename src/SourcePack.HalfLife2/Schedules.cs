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
            PathCornerLogic.Send(c, goal, movement, Int("schedule") is WalkPath or RunPath);
        }
    }
}

sealed class ScheduleHandler : EntityHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = [new("StartSchedule", "void"), new("StopSchedule", "void")];
    public override IReadOnlyList<IoPort> Outputs { get; } = [];
    public override EntityLogic CreateLogic(SimEntity entity) => new ScheduleLogic();
}
