using SourceEntities;
using SourceFormats;
using SourceImport;

/// <summary>The checks and the report that make test runs in Resonite tell what went wrong.</summary>
public sealed class ReportTests
{
    static (MapLogic Logic, SlotHost Host, int Tram) Start()
    {
        var bsp = MapWorldTests.World(MapWorldTests.Worldspawn + """
            { "classname" "func_tracktrain" "targetname" "train" "target" "a1" "startspeed" "100" "spawnflags" "17" "origin" "0 0 0" }
            { "classname" "path_track" "targetname" "a1" "target" "a2" "origin" "0 0 0" }
            { "classname" "path_track" "targetname" "a2" "origin" "300 0 0" }
            { "classname" "prop_dynamic" "targetname" "tram" "parentname" "train" "model" "models/tram.mdl" "origin" "0 0 0" }
            """);
        var lump = EntityLump.Read(new MemoryStream(bsp));
        var tram = lump.Entities.Single(e => e.TargetName == "tram").Index;
        var l = new MapLogic(MapLogicData.Create(BspFile.Read(new MemoryStream(bsp)), lump, ["hl2"], _ => null) with { Attached = new() { [tram] = [-60, -100, 0, 60, 100, 100] } });
        return (l, new SlotHost(lump, l), tram);
    }

    [Fact]
    public void SaysWhenSomethingIsntWhereItBelongs()
    {
        var (l, host, tram) = Start();
        float[][] wrong = [.. host.Places().Select(p => (int)p[0] == tram ? new[] { p[0], p[1], p[2], p[3] - 50 } : p)];
        Assert.NotEmpty(wrong);
        Assert.DoesNotContain(l.Step(new(0.1, [], [], Places: host.Places())).Log, x => x.StartsWith("CHECK"));
        Assert.Contains("50 units off", Assert.Single(l.Step(new(0.1, [], [], Places: wrong)).Log));
        Assert.Empty(l.Step(new(0.1, [], [], Places: wrong)).Log); // once
        Assert.Contains("back in place", Assert.Single(l.Step(new(0.1, [], [], Places: host.Places())).Log));
    }

    [Fact]
    public void FollowsPassengersAndTellsWhenTheyAreLostOrStuck()
    {
        var (l, _, tram) = Start();
        List<string> Run(double seconds, Func<double, float[]> player, int aboard)
        {
            var log = new List<string>();
            for (var t = 0.0; t < seconds - 1e-9; t += 0.1) log.AddRange(l.Step(new(0.1, [player(t)], [], Aboard: [[7, aboard]])).Log);
            return log;
        }
        float[] Sits(double _) => [7, 0, 0, 20];
        Assert.Contains("isn't carried", Assert.Single(Run(3, Sits, -1))); // in the box, not under its slot
        Assert.Contains("boards", Assert.Single(Run(2, Sits, tram)));
        Assert.Contains("stood still for 60 s", Assert.Single(Run(70, Sits, tram)));
        var fall = Run(1, t => [7, 0, 300, (float)(20 - 500 * t)], -1);
        Assert.Contains(fall, x => x.Contains("leaves") && x.Contains("tram"));
        Assert.Contains(fall, x => x.Contains("CHECK") && x.Contains("falling") && x.Contains("after leaving"));
        Assert.Contains("stopped falling", Assert.Single(Run(1, _ => [7, 0, 300, -480], -1)));
    }

    /// <summary>Found by the checks on d1_trainstation_01: whoever is let off a vehicle that has moved was put that much further on.</summary>
    [Fact]
    public void PeopleLetOffAMovingVehicleStayThere()
    {
        var bsp = MapWorldTests.World(MapWorldTests.Worldspawn + """
            { "classname" "func_tracktrain" "targetname" "car" "target" "a1" "startspeed" "100" "speed" "100" "spawnflags" "18" "origin" "0 0 0" }
            { "classname" "path_track" "targetname" "a1" "target" "a2" "origin" "0 0 0" }
            { "classname" "path_track" "targetname" "a2" "origin" "900 0 0" }
            { "classname" "generic_actor" "targetname" "joe" "parentname" "car" "model" "models/joe.mdl" "origin" "10 5 0" }
            { "classname" "logic_auto" "OnMapSpawn" "joe,ClearParent,,3,-1" }
            """);
        var lump = EntityLump.Read(new MemoryStream(bsp));
        var l = new MapLogic(MapLogicData.Create(BspFile.Read(new MemoryStream(bsp)), lump, ["hl2"], _ => null));
        var host = new SlotHost(lump, l);
        for (var i = 0; i < 60; i++)
        {
            var o = l.Step(new(0.1, [], [], Places: host.Places()));
            Assert.DoesNotContain(o.Log, x => x.StartsWith("CHECK"));
            host.Apply(o);
        }
        Assert.InRange(host.Where(lump.Entities.Single(e => e.TargetName == "joe").Index).At.X, 310, 350);
    }

    [Fact]
    public void TheReportHoldsWhatTheMapDidWhenAskedFor()
    {
        var (l, _, _) = Start();
        l.World.Input("train", "StartForward");
        var lines = new List<string>();
        for (var i = 0; i < 350; i++) lines.AddRange(l.Step(new(0.1, [[7, 0, 0, 20]], [], Report: true)).Report);
        Assert.Contains(lines, x => x.Contains("StartForward"));
        Assert.InRange(lines.Count(x => x.Contains("player 7 at 0 0 20")), 6, 8);
        Assert.Contains(lines, x => x.Contains("10 updates/s"));
        Assert.Empty(l.Step(new(0.1, [], [])).Report);
        for (var i = 0; i < 30; i++) l.World.Input("train", "Toggle", "", 0.1 * i);
        Assert.Equal(10, Enumerable.Range(0, 40).SelectMany(_ => l.Step(new(0.1, [], [], Report: true)).Report).Count(x => x.Contains("Input") && x.Contains("Toggle")));
    }
}
