using SourceImport;
using SourceEntities;
using SourceFormats;

/// <summary>trigger_changelevel: when it asks for the next map, and how that map is found.</summary>
public sealed class LevelChangeTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("rst-level-").FullName;
    public void Dispose() => Directory.Delete(root, true);

    // Brush model 1 of the test world is the trigger.
    static MapLogic Logic(string flags, bool arriving = false)
    {
        var bsp = MapWorldTests.World(MapWorldTests.Worldspawn + $$"""
            { "classname" "trigger_changelevel" "targetname" "exit" "model" "*1" "map" "d1_next" "landmark" "Door" {{flags}} }
            { "classname" "info_landmark" "targetname" "door" "origin" "10 20 30" }
            """);
        return new(MapLogicData.Create(BspFile.Read(new MemoryStream(bsp)), EntityLump.Read(new MemoryStream(bsp)), ["hl2"], _ => null), arriving ? new("w", "door", null, 7, [5, 0, 0]) : null);
    }

    static float[] Middle(MapLogic l)
    {
        var b = l.Data.Brushes[1];
        return [7, (b.Mins[0] + b.Maxs[0]) / 2, (b.Mins[1] + b.Maxs[1]) / 2, (b.Mins[2] + b.Maxs[2]) / 2];
    }

    static MapLogic.NextMap? Run(MapLogic l, double seconds, float[] player)
    {
        MapLogic.NextMap? next = null;
        for (var t = 0.0; t < seconds - 1e-9; t += 0.1) next ??= l.Step(new(0.1, [player], [])).Next;
        return next;
    }

    static readonly float[] Away = [7, -900, -900, 0];

    [Fact]
    public void WalkingInAsksForTheNextMapWithTheSharedLandmark()
    {
        var l = Logic(""); // Half-Life 2's have no spawnflags at all
        Assert.Null(Run(l, 4, Away));
        var next = Run(l, 0.5, Middle(l));
        Assert.NotNull(next);
        Assert.Equal(("d1_next", "Door", 7), (next.Map, next.Landmark, next.Player));
        Assert.Equal([10f, 20, 30], next.Mark!);
    }

    [Fact]
    public void PlayersKeepTheirDistanceFromTheLandmarkAndDontFallOut()
    {
        var l = Logic("", arriving: true);
        var setup = l.Describe();
        Assert.Equal([15f, 20, 30], setup.Arrive!);
        Assert.Equal(["d1_next"], setup.Next);
        Assert.Empty(l.Step(new(0.1, [[7, 15, 20, 0]], [])).Jumps);
        var jump = Assert.Single(l.Step(new(0.1, [[7, 15, 20, -100]], [])).Jumps);
        Assert.Equal([15f, 20, 30], jump.To);
        Run(l, 4, Away);
        Assert.Empty(l.Step(new(0.1, [[7, 15, 20, -100]], [])).Jumps); // later they fall because they jumped
        Assert.Null(Logic("").Describe().Arrive);
    }

    // A model with room on a carrier without, as Black Mesa's tram; the second carrier takes it over.
    static MapLogic Tram(string entities, MapLogic.NextMap? from = null)
    {
        var bsp = MapWorldTests.World(MapWorldTests.Worldspawn + entities);
        var lump = EntityLump.Read(new MemoryStream(bsp));
        var data = MapLogicData.Create(BspFile.Read(new MemoryStream(bsp)), lump, ["hl2"], _ => null);
        return new(data with { Attached = lump.Entities.Where(e => e.ClassName == "prop_dynamic").ToDictionary(e => e.Index, _ => new[] { -60f, -100, 0, 60, 100, 100 }) }, from);
    }

    const string Track = """
        { "classname" "func_tracktrain" "targetname" "train" "globalname" "train" "target" "a1" "startspeed" "100" "spawnflags" "1" "orientationtype" "1" "origin" "0 0 0" }
        { "classname" "path_track" "targetname" "a1" "target" "a2" "origin" "0 0 0" }
        { "classname" "path_track" "targetname" "a2" "target" "a3" "origin" "200 0 0" "OnPass" "train,Stop,,0,-1" }
        { "classname" "path_track" "targetname" "a3" "origin" "900 0 0" }
        { "classname" "func_tracktrain" "targetname" "train2" "globalname" "train2" "target" "b1" "startspeed" "100" "spawnflags" "1" "orientationtype" "1" "origin" "300 0 0" }
        { "classname" "path_track" "targetname" "b1" "target" "b2" "origin" "300 0 0" }
        { "classname" "path_track" "targetname" "b2" "origin" "300 900 0" }
        { "classname" "trigger_changelevel" "targetname" "exit" "spawnflags" "2" "map" "next" "landmark" "mark" }
        { "classname" "info_landmark" "targetname" "mark" "origin" "0 0 0" }
        """;
    const string Body = "\"classname\" \"prop_dynamic\" \"targetname\" \"body\" \"globalname\" \"body\" \"parentname\" \"train\" \"model\" \"models/tram.mdl\"";

    [Fact]
    public void PassengersBelongToTheModelAndStayWithItWhenItChangesTrains()
    {
        var l = Tram(Track + $$"""{ {{Body}} "origin" "0 0 5" "angles" "0 270 0" }""");
        var body = l.World.Find("body")!.Source!.Index;
        var setup = l.Describe();
        Assert.Equal(body, Assert.Single(setup.Rides).E);
        Assert.Contains(setup.Moves, m => m.E == l.World.Find("train2")!.Source!.Index); // turned to its track from the start
        l.World.Input("train", "StartForward");
        Run(l, 3, [7, 200, 0, 10]);
        l.World.Input("body", "SetParent", "train2");
        Run(l, 0.2, [7, 200, 0, 10]);
        l.World.Input("train2", "StartForward");
        for (var t = 0; t < 10; t++) Assert.DoesNotContain(l.Step(new(0.1, [[7, 200, 0, 10]], [])).Moves, m => m.E == body); // its slot goes along; it doesn't move on it
        l.World.Input("exit", "ChangeLevel");
        // A hundred units on, 30 units to the side of its middle.
        var y = (float)((TrackY(l) - 0) + 30);
        var next = l.Step(new(0.001, [[7, 200, y, 5]], [])).Next!;
        Assert.Equal("body", next.Vehicle);
        // The model lies across the train: its own -x is the map's +y... turned 270, map +y is its -x.
        Assert.InRange(next.Seat![0], -31, -29);
        Assert.InRange(next.Seat[1], -1, 1);
        Assert.Contains("body on train2", next.Carried.Keys);
    }

    static double TrackY(MapLogic l) => ((SourcePack.Base.TrackTrainLogic)l.World.Find("train2")!.Logic!).Position!.Value.Y;

    /// <summary>A lift arrives and is hooked onto a turntable in the same step, as in bm_c0a0b: its way down mustn't count twice, and later moves must fit too.</summary>
    [Fact]
    public void WhatArrivesAndChangesHandsInOneStepStaysPut()
    {
        const string entities = MapWorldTests.Worldspawn + """
            { "classname" "func_tracktrain" "targetname" "lift" "target" "a1" "startspeed" "100" "spawnflags" "17" "origin" "50 0 0" }
            { "classname" "path_track" "targetname" "a1" "target" "a2" "origin" "50 0 0" }
            { "classname" "path_track" "targetname" "a2" "target" "a3" "origin" "50 0 -100" "OnPass" "lift,Stop,,0,-1" "OnPass" "lift,SetParent,table,0,-1" }
            { "classname" "path_track" "targetname" "a3" "origin" "50 0 -200" }
            { "classname" "func_door_rotating" "targetname" "table" "model" "*1" "origin" "0 0 -100" "speed" "90" "distance" "90" "wait" "-1" "spawnflags" "8" }
            { "classname" "prop_dynamic" "targetname" "tram" "parentname" "lift" "model" "models/tram.mdl" "origin" "50 10 0" }
            """;
        var bsp = MapWorldTests.World(entities);
        var lump = EntityLump.Read(new MemoryStream(bsp));
        var l = new MapLogic(MapLogicData.Create(BspFile.Read(new MemoryStream(bsp)), lump, ["hl2"], _ => null));
        var host = new SlotHost(lump, l);
        var tram = l.World.Find("tram")!.Source!.Index;
        void Steps(int n) { for (var i = 0; i < n; i++) { var o = l.Step(new(0.1, [Away], [], Places: host.Places())); Assert.DoesNotContain(o.Log, x => x.StartsWith("CHECK")); host.Apply(o); } }
        void Near(float x, float y, float z) => Assert.True(System.Numerics.Vector3.Distance(new(x, y, z), host.Where(tram).At) < 0.5f, $"expected {x} {y} {z}, is {host.Where(tram).At}");
        l.World.Input("lift", "StartForward");
        Steps(15);
        Near(50, 10, -100);
        l.World.Input("table", "Open");
        Steps(20);
        Near(-10, 50, -100); // a quarter turn round the table
        l.World.Input("lift", "StartForward");
        Steps(5);
        Near(-10, 50, -150);
    }

    [Fact]
    public void TheNextMapsVehicleSitsOnItsTrainAsBefore()
    {
        var first = Tram(Track + $$"""{ {{Body}} "origin" "0 0 5" "angles" "0 270 0" }""");
        first.World.Input("exit", "ChangeLevel");
        var next = first.Step(new(0.1, [[7, 20, 40, 5]], [])).Next!;
        // This one's track leads the other way and its model was placed facing that way, so turning the train would turn it wrong.
        var second = Tram("""
            { "classname" "func_tracktrain" "targetname" "train" "globalname" "train" "target" "a1" "startspeed" "100" "spawnflags" "1" "orientationtype" "1" "origin" "500 0 0" }
            { "classname" "path_track" "targetname" "a1" "target" "a2" "origin" "500 0 0" }
            { "classname" "path_track" "targetname" "a2" "origin" "-500 0 0" }
            { "classname" "info_landmark" "targetname" "mark" "origin" "480 0 0" }
            """ + $$"""{ {{Body}} "origin" "500 0 5" "angles" "0 90 0" }""", next);
        var setup = second.Describe();
        foreach (var e in new[] { "train", "body" }) Assert.Equal(1, MathF.Abs(setup.Moves.Single(m => m.E == second.World.Find(e)!.Source!.Index).R[2]), 3); // two half turns cancel out
        Assert.Equal(480, setup.Arrive![0], 1); // the same seat, going the other way
        Assert.Equal(-40, setup.Arrive[1], 1);
    }

    /// <summary>The owner's pair: the tram crosses with its passengers although the next map's stands elsewhere.</summary>
    [Fact]
    public void BlackMesasTramKeepsItsPassengers()
    {
        using var fs = BspGeometryTests.Mount("Black Mesa/bms", "bms");
        if (fs is not null) Pair(m => (BspFile.Load(fs, m)!, EntityLump.Load(fs, m)!));
    }

    internal static void Pair(Func<string, (BspFile, EntityLump)> open)
    {
        MapLogic Load(string map, MapLogic.NextMap? from)
        {
            var (bsp, lump) = open(map);
            // The tram's model is what has room; its size here is made up.
            var data = MapLogicData.Create(bsp, lump, ["bms", "hl2"], _ => null);
            return new(data with { Attached = lump.Entities.Where(e => e.Get("parentname")?.Split(',')[0] == "train" && e.Get("model")?.Contains("tram") == true).ToDictionary(e => e.Index, _ => new[] { -150f, -60, -100, 150, 60, 100 }) }, from);
        }
        var first = Load("maps/bm_c0a0a.bsp", null);
        first.World.Input("map_transition", "ChangeLevel");
        // Standing 40 units ahead of the tram's middle, wherever it is.
        var tram = first.World.Find("train")!;
        var at = tram.Vector("origin");
        var next = first.Step(new(0.1, [[7, at.X + 40, at.Y, at.Z]], [])).Next;
        Assert.NotNull(next);
        Assert.Equal(("bm_c0a0b", "train_model"), (next.Map, next.Vehicle));
        var second = Load("maps/bm_c0a0b.bsp", next);
        var arrive = second.Describe().Arrive!;
        var there = second.World.Find("train")!.Vector("origin");
        Assert.InRange(MathF.Sqrt(MathF.Pow(arrive[0] - there.X, 2) + MathF.Pow(arrive[1] - there.Y, 2)), 0, 60);
    }

    [Fact]
    public void ArrivingInsideTheWayBackDoesntSendYouBack()
    {
        var l = Logic("", arriving: true);
        Assert.Null(Run(l, 6, Middle(l)));
        Assert.Null(Run(l, 1, Away));
        Assert.NotNull(Run(l, 1, Middle(l)));
    }

    [Fact]
    public void FlagsAndInputs()
    {
        var touchless = Logic("\"spawnflags\" \"2\"");
        Assert.Null(Run(touchless, 4, Away));
        Assert.Null(Run(touchless, 1, Middle(touchless)));
        touchless.World.Input("exit", "ChangeLevel");
        Assert.NotNull(Run(touchless, 0.3, Away));
        // The way back to the previous chapter is shut in a map you started in.
        foreach (var arriving in new[] { false, true })
        {
            var chapter = Logic("\"spawnflags\" \"4\"", arriving);
            Run(chapter, 4, Away);
            Assert.Equal(arriving, Run(chapter, 1, Middle(chapter)) is not null);
        }
        var off = Logic("\"StartDisabled\" \"1\"");
        Run(off, 4, Away);
        Assert.Null(Run(off, 1, Middle(off)));
        off.World.Input("exit", "Enable");
        Assert.NotNull(Run(off, 0.3, Middle(off)));
    }

    [Theory]
    [InlineData("maps/", true)]   // in a game's or addon's maps folder
    [InlineData("", true)]        // loose downloads
    [InlineData("maps/", false)]  // not next to it: from the game
    public void FindsTheNextMap(string folder, bool beside)
    {
        var bsp = MapWorldTests.World(MapWorldTests.Worldspawn + "{ \"classname\" \"info_landmark\" \"targetname\" \"door\" \"origin\" \"1 2 3\" }");
        void Write(string path, byte[] data) { path = Path.Combine(root, path); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllBytes(path, data); }
        Write("game/hl2/gameinfo.txt", "\"GameInfo\"\n{\n game \"T\"\n FileSystem\n {\n  SteamAppId 220\n  SearchPaths\n  {\n   game |gameinfo_path|.\n  }\n }\n}\n"u8.ToArray());
        var mine = beside ? $"files/{folder}" : "game/hl2/addon/maps/";
        Write(mine + "first.bsp", bsp);
        Write(beside ? mine + "D1_Next.bsp" : "game/hl2/maps/d1_next.bsp", bsp);
        var options = new DropOptions { CacheDirectory = Path.Combine(root, "cache"), SteamRoot = Path.Combine(root, "none"), Mounts = "", Map = "d1_next", Landmark = "DOOR" };
        var r = DropImporter.Convert(Path.Combine(root, mine, "first.bsp"), options);
        Assert.Equal("d1_next", Assert.Single(r.Items).Name, ignoreCase: true);
        Assert.Equal([1f, 2, 3], r.Landmark!);
        Assert.Null(DropImporter.Convert(Path.Combine(root, mine, "first.bsp"), options with { Landmark = "window" }).Landmark);
        Assert.Contains("neither next to", Assert.Throws<InvalidDataException>(() => DropImporter.Convert(Path.Combine(root, mine, "first.bsp"), options with { Map = "gone" })).Message);
        Assert.Throws<InvalidDataException>(() => DropImporter.Convert(Path.Combine(root, mine, "first.bsp"), options with { Map = "../first" }));
    }
}
