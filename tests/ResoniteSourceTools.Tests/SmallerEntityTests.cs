using System.Numerics;
using SourceEntities;
using SourceImport;
using SourcePack.Base;
using SourcePacks.Logic;

/// <summary>Valves, conveyors, lasers and the other small classes of the engine's entity list (owner, 2026-12-31: "do more of the easy entities").</summary>
public class SmallerEntityTests
{
    static string E(string cls, string name, params string[] more) =>
        $"{{\n\"classname\" \"{cls}\"\n" + (name.Length > 0 ? $"\"targetname\" \"{name}\"\n" : "") + string.Concat(more.Chunk(2).Select(p => $"\"{p[0]}\" \"{p[1]}\"\n")) + "}\n";
    static MapLogic Map(string map) => new(new(["hl2"], [.. EntityLump.Parse(map).Entities.Select(e => e.KeyValues.SelectMany(k => new[] { k.Key, k.Value }).ToArray())],
        new() { [1] = new([-50, -50, 0], [50, 50, 10], [[0, 0, 1, 10, 0, 0, -1, 0, 1, 0, 0, 50, -1, 0, 0, 50, 0, 1, 0, 50, 0, -1, 0, 50]]) }, []));
    static List<MapLogic.Output> Run(MapLogic l, double seconds, int[]? pressed = null, int[][]? uses = null, params float[] at)
    {
        var all = new List<MapLogic.Output>();
        for (var i = 0; i < (int)Math.Round(seconds / 0.05); i++) all.Add(l.Step(new(0.05, [[7, .. at.Length == 3 ? at : [500, 0, 0]]], i == 0 && uses is not null ? uses : []) { Pressed = pressed ?? [] }));
        return all;
    }
    static ValveLogic Valve(MapLogic l) => (ValveLogic)l.World.Find("valve")!.Logic!;
    static string Of(MapLogic l, string name, string key) => l.World.Find(name)!.Logic!.State[key];

    static MapLogic WithValve(params string[] more) => Map(E("momentary_rot_button", "valve", ["model", "*1", "spawnflags", "1024", "distance", "90", "speed", "45", "Position", "gate,SetPosition,,0,-1", "OnFullyClosed", "closed,Add,1,0,-1", "OnUnpressed", "let,Add,1,0,-1", .. more])
        + E("func_movelinear", "gate", "model", "*1", "speed", "1000", "movedistance", "100", "movedir", "-90 0 0") + E("math_counter", "closed") + E("math_counter", "let"));

    [Fact]
    public void AValveTurnsWhileItIsHeld()
    {
        var l = WithValve();
        Assert.Contains(0, l.Describe().Usable);
        Assert.Contains(0, l.Describe().Holds);
        Run(l, 0.1);
        Run(l, 1, pressed: [0], uses: [[0, 7]]);
        Assert.InRange(Valve(l).Position, 0.45, 0.55);
        Run(l, 1); // let go: it stays where it is
        Assert.InRange(Valve(l).Position, 0.45, 0.65);
        Assert.Equal("1", Of(l, "let", "value"));
        Assert.InRange(float.Parse(Of(l, "gate", "position")), 40, 65);
        // The other way next time.
        Run(l, 3, pressed: [0], uses: [[0, 7]]);
        Assert.Equal(0, Valve(l).Position);
        Run(l, 0.5);
        var moved = Run(l, 3, pressed: [0], uses: [[0, 7]]);
        Assert.Equal(1, Valve(l).Position);
        Assert.Equal("1", Of(l, "closed", "value"));
        Assert.Equal(MathF.Sin(MathF.PI / 4), MathF.Abs(moved.SelectMany(o => o.Moves).Last(m => m.E == 0).R[2]), 2);
    }

    [Fact]
    public void AValveCanTurnBackAndBeSent()
    {
        var l = WithValve("returnspeed", "90");
        Run(l, 0.1);
        Run(l, 1, pressed: [0], uses: [[0, 7]]);
        Run(l, 2);
        Assert.Equal(0, Valve(l).Position);
        l.World.Input("valve", "SetPosition", "1");
        Run(l, 2.5);
        Assert.Equal(1, Valve(l).Position);
        Assert.Equal("1", Of(l, "closed", "value"));
        l.World.Input("valve", "Lock");
        Run(l, 1, pressed: [0], uses: [[0, 7]]);
        Assert.Equal(1, Valve(l).Position);
    }

    [Fact]
    public void OneThingMovesAsAnother()
    {
        var l = Map(E("logic_measure_movement", "copier", "MeasureTarget", "real", "MeasureReference", "zero", "target", "small", "TargetReference", "table", "TargetScale", "10")
            + E("func_movelinear", "real", "model", "*1", "origin", "100 0 0", "speed", "100", "movedistance", "100", "movedir", "0 0 0") + E("info_target", "zero", "origin", "0 0 0")
            + E("prop_dynamic", "small", "model", "models/a.mdl", "origin", "1000 0 0") + E("info_target", "table", "origin", "1000 0 50", "angles", "0 90 0"));
        Run(l, 0.2);
        l.World.Input("real", "Open");
        var m = Run(l, 2).SelectMany(o => o.Moves).Last(x => x.E == 3);
        Assert.Equal(0, m.T[0], 1);
        Assert.Equal(20, m.T[1], 1); // 200 units away, a tenth of that, along the table's own forward
        Assert.Equal(50, m.T[2], 1);
        Assert.Equal(MathF.Sin(MathF.PI / 4), m.R[2], 2);
    }

    [Fact]
    public void AConveyorCarries()
    {
        var l = Map(E("func_conveyor", "belt", "model", "*1", "speed", "80", "movedir", "0 90 0"));
        var push = Assert.Single(l.Describe().Pushes);
        Assert.Equal((10f, 80f), (push.Mins[2], MathF.Round(push.Velocity[1])));
        Assert.Equal([0, 1, 0, 80, 0], Assert.Single(Run(l, 0.2).SelectMany(o => o.Pushes)));
        l.World.Input("belt", "ToggleDirection");
        Assert.Equal([0, 1, 0, -80, 0], Assert.Single(Run(l, 0.2).SelectMany(o => o.Pushes)));
        l.World.Input("belt", "SetSpeed", "0");
        Assert.Equal([0, 0, 0, 0, 0], Assert.Single(Run(l, 0.2).SelectMany(o => o.Pushes)));
    }

    [Fact]
    public void ALaserGoesFromItselfToItsTarget()
    {
        var l = Map(E("env_laser", "beam", "origin", "0 0 50", "LaserTarget", "aim", "width", "3", "rendercolor", "255 0 0", "spawnflags", "1", "life", "9") + E("info_target", "aim", "origin", "300 0 50"));
        var b = Run(l, 0.3).SelectMany(o => o.Beams).First();
        Assert.Equal(([0, 0, 50], [300, 0, 50], 3f, 0f), (b.A, b.B, b.Width, b.For), (a, c) => a.Item1.SequenceEqual(c.Item1) && a.Item2.SequenceEqual(c.Item2) && a.Item3 == c.Item3 && a.Item4 == c.Item4);
        l.World.Input("beam", "TurnOff");
        Assert.False(Run(l, 0.3).SelectMany(o => o.Beams).Last().On);
    }

    [Fact]
    public void PlayersInAZoneAreCounted()
    {
        var l = Map(E("game_zone_player", "zone", "model", "*1", "PlayersInCount", "in,SetValue,,0,-1", "PlayersOutCount", "out,SetValue,,0,-1") + E("math_counter", "in") + E("math_counter", "out"));
        Run(l, 0.2, at: [0, 0, 2]);
        l.World.Input("zone", "CountPlayersInZone");
        Run(l, 0.2, at: [0, 0, 2]);
        Assert.Equal(("1", "0"), (Of(l, "in", "value"), Of(l, "out", "value")));
        Run(l, 0.2);
        l.World.Input("zone", "CountPlayersInZone");
        Run(l, 0.2);
        Assert.Equal(("0", "1"), (Of(l, "in", "value"), Of(l, "out", "value")));
    }

    [Fact]
    public void AnOldLiftGoesUpWithWhoeverStepsOn()
    {
        var l = Map(E("func_plat", "", "model", "*1", "height", "100", "speed", "100"));
        Assert.Equal(-100, l.Describe().Moves.Single().T[2], 1);
        Assert.Equal(0, Run(l, 2, at: [0, 0, -90]).SelectMany(o => o.Moves).Last().T[2], 1);
    }

    [Fact]
    public void TargetsChange()
    {
        var l = Map(E("ai_changetarget", "change", "target", "guard", "m_iszNewTarget", "b") + E("npc_citizen", "guard", "target", "a"));
        Run(l, 0.1);
        l.World.Input("change", "Activate");
        Run(l, 0.1);
        Assert.Equal("b", l.World.Find("guard")!.Get("target"));
    }

    [Theory]
    [InlineData("env_muzzleflash", "Fire", 4)]
    [InlineData("env_splash", "Splash", 2)]
    [InlineData("env_dustpuff", "SpawnDust", 1)]
    [InlineData("env_entity_igniter", "Ignite", 1)]
    public void PuffsHaveARecipe(string cls, string input, int parts)
    {
        var map = E(cls, "puff", "scale", "2", "target", "box") + E("prop_dynamic", "box", "model", "models/a.mdl");
        var l = Map(map);
        var name = EngineEffects.Name(EntityLump.Parse(map).Entities[0].ClassName, EntityLump.Parse(map).Entities[0].Get)!;
        Assert.Contains(name, MapParticles.Wanted(l.Data));
        if (cls != "env_entity_igniter") Assert.Equal(parts, EngineRecipes.Of(name)!.Length);
        l.World.Input("puff", input);
        l.World.RunFor(0.1);
        Assert.Contains(l.World.Particles, p => p.Effect == name && p.Entity.Name == (cls == "env_entity_igniter" ? "box" : "puff"));
    }

    [Theory, InlineData("env_bubbles"), InlineData("env_embers")]
    public void ParticlesFillABrush(string cls)
    {
        var l = Map(E(cls, "", "model", "*1", "density", "20", "lifetime", "3", "speed", "20"));
        l.World.RunFor(0.1);
        var name = Assert.Single(l.World.Particles).Effect;
        Assert.Contains(name, MapParticles.Wanted(l.Data));
        Assert.Equal(100, Assert.Single(EngineRecipes.Of(name)!).Box[0]);
    }

    [Theory, InlineData(0, 0, 0), InlineData(30, 120, 0), InlineData(-60, -45, 20), InlineData(0, 180, 0)]
    public void AnglesComeBack(float pitch, float yaw, float roll)
    {
        var q = Views.Rotation(new(pitch, yaw, roll));
        Assert.True(MathF.Abs(Quaternion.Dot(q, Views.Rotation(MeasureMovementLogic.Angles(q)))) > 0.9999f);
    }
}
