using System.Numerics;
using SourceEntities;
using SourceFormats;
using SourceGltf;
using SourceImport;
using SourcePack.Infra;

/// <summary>infra_button as the door it is, buttons that are held, ropes on what they move, and brightness. From infra_c2_m1_reserve1 (owner, 2026-12-31).</summary>
public sealed class InfraButtonTests
{
    static MapLogic Map(string entities, GltfExporter.MovingRope[]? ropes = null)
    {
        var bsp = MapWorldTests.World(MapWorldTests.Worldspawn + entities);
        return new(MapLogicData.Create(BspFile.Read(new MemoryStream(bsp)), EntityLump.Read(new MemoryStream(bsp)), ["infra"], _ => null) with { Nodes = [], Ropes = ropes ?? [] });
    }

    static List<MapLogic.Output> Run(MapLogic l, double seconds, int[]? pressed = null, params int[][] uses)
    {
        var all = new List<MapLogic.Output>();
        for (var t = 0.0; t < seconds - 1e-9; t += 0.05) all.Add(l.Step(new(0.05, [[0, 900, 900, 0]], t == 0 ? uses : [], Pressed: pressed)));
        return all;
    }

    const string Ferry = """
        { "classname" "infra_button" "model" "*1" "spawnflags" "24864" "wait" "3" "OnPressed" "forth,Trigger,,0,-1" "OnPressed" "back,Trigger,,0,-1" "OnStopPressing" "stop,Trigger,,0,-1" }
        { "classname" "logic_relay" "targetname" "forth" "OnTrigger" "raft,StartForward,,0,-1" }
        { "classname" "logic_relay" "targetname" "back" "StartDisabled" "1" "OnTrigger" "raft,StartBackward,,0,-1" }
        { "classname" "logic_relay" "targetname" "stop" "spawnflags" "2" "OnTrigger" "raft,Stop,,0,-1" "OnTrigger" "forth,Toggle,,0,-1" "OnTrigger" "back,Toggle,,0,-1" }
        { "classname" "func_tracktrain" "targetname" "raft" "model" "*1" "target" "near" "startspeed" "30" "origin" "0 0 100" }
        { "classname" "path_track" "targetname" "near" "target" "far" "origin" "0 0 100" }
        { "classname" "path_track" "targetname" "far" "origin" "300 0 100" }
        { "classname" "move_rope" "origin" "-50 0 120" }
        { "classname" "keyframe_rope" "origin" "10 0 120" "parentname" "raft" }
        { "classname" "keyframe_rope" "origin" "30 0 120" "parentname" "raft" }
        """;

    [Fact]
    public void AFerryRunsAsLongAsItsWheelIsHeldAndTurnsRoundEachTime()
    {
        var l = Map(Ferry);
        Assert.Equal([1], l.Describe().Holds);
        float X(List<MapLogic.Output> o) => o.SelectMany(s => s.Moves).Last(m => m.E == 5).T[0];
        Run(l, 1, []);
        Assert.Equal(120, X(Run(l, 4, [1], [1, 0])), 4f);
        Assert.Empty(Run(l, 2, []).Skip(5).SelectMany(s => s.Moves));
        Assert.Equal(60, X(Run(l, 2, [1], [1, 0])), 8f); // the map's own idea: let go and press again to go back
        Run(l, 1, []);
        Assert.Equal(300, X(Run(l, 15, [1], [1, 0])), 1f);
    }

    [Fact]
    public void WithoutNewsOfHoldingAPressIsShort()
    {
        var l = Map(Ferry);
        Run(l, 1);
        Assert.InRange(Run(l, 3, null, [1, 0]).SelectMany(s => s.Moves).Last(m => m.E == 5).T[0], 10, 20);
    }

    [Fact]
    public void RopesFollowWhatTheyHangOn()
    {
        var l = Map(Ferry, [new(8, 9, 1, [0, 0, 0]), new(9, 10, 1, [0, 0, 0])]);
        var ropes = l.Describe().Ropes;
        Assert.Equal([-1, 5], ropes.Select(r => r.On)); // from the shore to the raft, and along the raft
        Assert.Equal([-50f, 0, 120], ropes[0].A);
        Run(l, 1, []);
        var moves = Run(l, 4, [1], [1, 0]).SelectMany(s => s.Ropes).ToList();
        Assert.All(moves, m => Assert.Equal((0, -50f), (m.Id, m.A[0])));
        Assert.Equal(130, moves[^1].B[0], 4f);
        Assert.Empty(Run(l, 2, []).Skip(5).SelectMany(s => s.Ropes));
    }

    [Fact]
    public void SwitchesOpenAndClose()
    {
        // Its brush is 10 wide, of which it moves 8; at 8 units a second that takes one.
        string Switch(int flags, string wait) => $$"""{ "classname" "infra_button" "model" "*1" "spawnflags" "{{flags}}" "wait" "{{wait}}" "speed" "8" "OnOpen" "a,Add,1,0,-1" "OnFullyOpen" "a,Add,10,0,-1" "OnClose" "a,Add,100,0,-1" "OnFullyClosed" "a,Add,1000,0,-1" }"""
            + "\n" + """{ "classname" "math_counter" "targetname" "a" "max" "0" }""";
        static string Value(MapLogic l) => l.World.Find("a")!.Logic!.State["value"];
        var l = Map(Switch(288, "3"));
        Run(l, 1);
        Run(l, 0.5, null, [1, 0]);
        Assert.Equal("1", Value(l));
        Run(l, 5);
        Assert.Equal("11", Value(l)); // stays until it's pressed again
        Run(l, 3, null, [1, 0]);
        Assert.Equal("1111", Value(l));

        l = Map(Switch(256, "2"));
        Run(l, 1);
        Run(l, 2.5, null, [1, 0]);
        Assert.Equal("11", Value(l));
        Run(l, 4);
        Assert.Equal("1111", Value(l)); // comes back by itself
    }

    [Fact]
    public void LockedOnesSaySo()
    {
        var l = Map("""{ "classname" "infra_button" "targetname" "b" "model" "*1" "spawnflags" "2304" "OnLockedUse" "gone,Kill,,0,-1" "OnPressed" "b,Kill,,0,-1" }""" + "\n" + """{ "classname" "info_target" "targetname" "gone" }""");
        Run(l, 1, null, [1, 0]);
        Assert.Null(l.World.Find("gone"));
        Assert.NotNull(l.World.Find("b"));
        Assert.False(((InfraButtonLogic)l.World.Find("b")!.Logic!).CanHold);
    }

    [Theory]
    [InlineData("0.5", "2", null)]     // Half-Life 2: as baked
    [InlineData("0", ".6", null)]      // never darker
    [InlineData("1", "2.5", 1.58f)]    // INFRA's reserve
    public void PicturesAreAsBrightAsTheMapWants(string min, string max, float? expected)
    {
        var l = Map($$"""{ "classname" "env_tonemap_controller" "targetname" "t" }""" + "\n" + $$"""{ "classname" "logic_auto" "OnMapSpawn" "t,SetAutoExposureMin,{{min}},0,-1" "OnMapSpawn" "t,SetAutoExposureMax,{{max}},0,-1" "OnMapSpawn" "t,SetAutoExposureMax,{{(expected is null ? max : "9")}},4,-1" }""");
        var first = Run(l, 0.5).Select(o => o.Exposure).OfType<float>().ToList();
        if (expected is null) { Assert.Empty(first); return; }
        Assert.Equal(expected.Value, Assert.Single(first), 2);
        var later = Run(l, 12).Select(o => o.Exposure).OfType<float>().ToList(); // into a dark cave
        Assert.Equal(3, later[^1], 2);
        Assert.InRange(later.Count, 3, 9);
        Assert.Equal(later.Order(), later);
    }
}
