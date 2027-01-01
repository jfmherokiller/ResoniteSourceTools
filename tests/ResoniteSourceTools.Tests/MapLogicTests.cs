using System.Numerics;
using System.Text.Json;
using SharpGLTF.Schema2;
using SourceEntities;
using SourceFormats;
using SourceGltf;
using SourceImport;
using SourcePack.Base;

/// <summary>The live logic behind a dropped map (<see cref="MapLogic"/>) and the nodes it moves.</summary>
public partial class MapWorldTests
{
    static MapLogic Logic(string entities, params string[] packs) => Logic(World(entities), packs);

    static MapLogic Logic(byte[] bsp, params string[] packs)
    {
        var file = BspFile.Read(new MemoryStream(bsp));
        var data = MapLogicData.Create(file, EntityLump.Read(new MemoryStream(bsp)), packs, _ => new Vector3(0, -20, 0));
        return new(JsonSerializer.Deserialize<MapLogicData>(JsonSerializer.Serialize(data))!); // as saved and loaded
    }

    static readonly Vector3 Nowhere = new(-900, -900, 0);

    /// <summary>Runs in 1/50 s steps with one player and returns everything reported, the last pose per entity winning.</summary>
    static (Dictionary<int, MapLogic.Move> Moves, List<int> Shown, List<int> Hidden, List<MapLogic.Jump> Jumps, List<string> Log) Play(MapLogic l, double seconds, Vector3 at, params int[] use)
    {
        var moves = new Dictionary<int, MapLogic.Move>();
        var (shown, hidden, jumps, log) = (new List<int>(), new List<int>(), new List<MapLogic.Jump>(), new List<string>());
        for (var t = 0.0; t < seconds - 1e-9; t += 0.02)
        {
            var o = l.Step(new(0.02, [[1, at.X, at.Y, at.Z]], t == 0 ? [.. use.Select(u => new[] { u, 1 })] : []));
            foreach (var m in o.Moves) moves[m.E] = m;
            shown.AddRange(o.Show); hidden.AddRange(o.Hide); jumps.AddRange(o.Jumps); log.AddRange(o.Log);
        }
        return (moves, shown, hidden, jumps, log);
    }

    static Vector3 T(MapLogic.Move m) => new(m.T);
    static Vector3 Turn(MapLogic.Move m, Vector3 v) => Vector3.Transform(v, new Quaternion(m.R[0], m.R[1], m.R[2], m.R[3]));

    [Fact]
    public void WalkingIntoATriggerOpensADoor()
    {
        // Model *1 spans (100,0,0)-(110,64,128). The door slides up 128 - 2 - lip units.
        var l = Logic(Worldspawn + """
            { "classname" "trigger_once" "model" "*1" "origin" "0 0 0" "spawnflags" "1" "OnTrigger" "gate,Open,,0.5,-1" }
            { "classname" "func_door" "targetname" "gate" "model" "*1" "origin" "0 300 0" "movedir" "-90 0 0" "speed" "63" "wait" "-1" "lip" "0" }
            """);
        Assert.Empty(Play(l, 1, Nowhere).Moves);
        Assert.Empty(Play(l, 0.4, new(80, 30, 0)).Moves); // 16 units wide: still 4 short of the trigger, and the delay
        var r = Play(l, 1.5, new(90, 30, 0));
        Near(new(0, 0, 63), T(r.Moves[2]), 2f);
        Near(new(0, 0, 126), T(Play(l, 3, Nowhere).Moves[2]), 0.01f);
    }

    [Theory]
    [InlineData(-40, 1)]  // hinge at x = 100, y = 0; the leaf runs along +y. Pushed from -x it swings to +x (clockwise = negative yaw), and the other way round
    [InlineData(40, -1)]
    public void RotatingDoorsSwingAwayFromWhoeverUsesThem(float side, float towards)
    {
        var l = Logic(Worldspawn + "{ \"classname\" \"func_door_rotating\" \"model\" \"*1\" \"origin\" \"-100 0 0\" \"spawnflags\" \"256\" \"distance\" \"90\" \"speed\" \"90\" \"wait\" \"-1\" }\n");
        Assert.Equal([1], l.Describe().Usable);
        var m = Play(l, 2, new(side, 30, 0), 1).Moves[1];
        Assert.Equal(towards, MathF.Sign(Turn(m, Vector3.UnitY).X));
        Assert.Equal(1, MathF.Abs(Turn(m, Vector3.UnitY).X), 3);
    }

    [Theory]
    [InlineData(40, 0, -1)]   // in front (+x): opens backward
    [InlineData(-40, 0, 1)]
    [InlineData(40, 1, 1)]    // opendir 1: forward only
    [InlineData(-40, 2, -1)]
    public void PropDoorsOpenForwardOrBack(float side, int direction, float towards)
    {
        // The test model centre is at y < 0: hinge on the left, leaf along -y.
        var l = Logic(Worldspawn + $"{{ \"classname\" \"prop_door_rotating\" \"model\" \"models/synth/quad.mdl\" \"origin\" \"0 0 0\" \"spawnflags\" \"8192\" \"distance\" \"90\" \"speed\" \"100\" \"returndelay\" \"-1\" \"opendir\" \"{direction}\" }}\n");
        var m = Play(l, 2, new(side, -20, 0), 1).Moves[1];
        Assert.Equal(towards, Turn(m, -Vector3.UnitY).X, 3);
        Near(-Vector3.UnitY, Turn(Play(l, 2, new(side, -20, 0), 1).Moves[1], -Vector3.UnitY)); // used again: closed
    }

    [Fact]
    public void ElevatorRidesItsPathAndItsButtonComesAlong()
    {
        var l = Logic(Worldspawn + """
            { "classname" "func_tracktrain" "targetname" "lift" "model" "*1" "origin" "0 0 0" "target" "low" "startspeed" "50" "spawnflags" "16" "height" "4" }
            { "classname" "path_track" "targetname" "low" "origin" "0 0 0" "target" "high" }
            { "classname" "path_track" "targetname" "high" "origin" "0 0 100" "OnPass" "lamp,Enable,,0,-1" }
            { "classname" "func_button" "model" "*1" "parentname" "lift" "spawnflags" "1025" "wait" "0.1" "OnPressed" "lift,StartForward,,0,-1" }
            { "classname" "func_button" "model" "*1" "spawnflags" "1025" "wait" "0.1" "OnPressed" "lift,StartBackward,,0,-1" }
            { "classname" "func_brush" "targetname" "lamp" "model" "*1" "StartDisabled" "1" }
            { "classname" "trigger_multiple" "model" "*1" "parentname" "lift" "spawnflags" "1" "wait" "0.5" "OnStartTouch" "lamp,Disable,,0,-1" }
            """);
        var first = Play(l, 0.1, Nowhere);
        Assert.Equal([6], first.Hidden);
        Near(new(0, 0, 4), T(first.Moves[1]), 0.01f);
        var up = Play(l, 3, Nowhere, 4);
        Near(new(0, 0, 104), T(up.Moves[1]), 0.01f);
        Assert.DoesNotContain(4, up.Moves.Keys); // the button moves as the lift's child
        Assert.Equal([6], up.Shown);
        // The trigger rode up too: nobody is in it on the ground (its bottom is at 104, a player reaches 72), but upstairs they are.
        Assert.Empty(Play(l, 0.5, new(105, 30, 0)).Hidden);
        Assert.Equal([6], Play(l, 0.5, new(105, 30, 104)).Hidden);
        Near(new(0, 0, 4), T(Play(l, 3, Nowhere, 5).Moves[1]), 0.01f);
        Near(new(0, 0, 104), T(Play(l, 3, Nowhere, 4).Moves[1]), 0.01f); // and forward again after going back
    }

    /// <summary>Black Mesa's lift into the test chamber (bm_c1a0b): "down" is up, and it turns a quarter on the way.</summary>
    [Fact]
    public void PlatformsRiseAndTurn()
    {
        var l = Logic(Worldspawn + """
            { "classname" "func_platrot" "targetname" "lift" "model" "*1" "origin" "0 0 0" "height" "-200" "rotation" "90" "speed" "100" "spawnflags" "1" }
            { "classname" "func_button" "model" "*1" "spawnflags" "1025" "wait" "0.1" "OnPressed" "lift,GoDown,,0,-1" }
            { "classname" "func_button" "model" "*1" "spawnflags" "1025" "wait" "0.1" "OnPressed" "lift,GoUp,,0,-1" }
            { "classname" "func_brush" "model" "*1" "parentname" "lift" }
            """);
        var rest = Assert.Single(l.Describe().Moves, m => m.E == 1);
        Near(Vector3.UnitY, Turn(rest, Vector3.UnitX)); // named: waits at its "top", turned already
        Assert.Equal(0, rest.T[2], 0.01f);
        var half = Play(l, 1, Nowhere, 2).Moves[1];
        Assert.Equal(100, T(half).Z, 8f);
        var up = Play(l, 2, Nowhere).Moves[1];
        Near(new(0, 0, 200), T(up), 0.01f);
        Near(Vector3.UnitX, Turn(up, Vector3.UnitX));
        Assert.Empty(Play(l, 1, Nowhere, 2).Moves); // there already
        Near(new(0, 0, 0), T(Play(l, 3, Nowhere, 3).Moves[1]), 0.01f);
    }

    [Fact]
    public void KillHidesTeleportJumpsAndInfraButtonsWork()
    {
        var l = Logic(Worldspawn + """
            { "classname" "infra_button" "model" "*1" "spawnflags" "256" "OnPressed" "crate,Kill,,0,-1" "OnPressed" "fan,Start,,0,-1" }
            { "classname" "prop_dynamic" "targetname" "crate" "model" "models/synth/quad.mdl" }
            { "classname" "func_rotating" "targetname" "fan" "model" "*1" "maxspeed" "90" }
            { "classname" "trigger_teleport" "model" "*1" "origin" "0 500 0" "spawnflags" "1" "target" "there" }
            { "classname" "info_teleport_destination" "targetname" "there" "origin" "7 8 9" "angles" "0 45 0" }
            """, "infra");
        var r = Play(l, 1.02, Nowhere, 1);
        Assert.Equal([2], r.Hidden);
        Near(Vector3.UnitY, Turn(r.Moves[3], Vector3.UnitX), 0.05f); // a quarter turn, counter-clockwise from above
        var jump = Assert.Single(Play(l, 0.1, new(105, 530, 0)).Jumps);
        Assert.Equal((1, 45f), (jump.Player, jump.Yaw));
        Near(new(7, 8, 9), new(jump.To));
        Assert.Empty(Logic(Worldspawn + "{ \"classname\" \"infra_button\" \"model\" \"*1\" \"spawnflags\" \"256\" }\n").Describe().Usable); // other games don't have it
    }

    [Fact]
    public void InfraPapersPickupsAndCameraFlights()
    {
        const string entities = """
            { "classname" "infra_document" "model" "models/synth/quad.mdl" "OnRead" "proof,Trigger,,0,-1" }
            { "classname" "infra_corruption_target" "targetname" "proof" "OnTriggered" "door,Open,,0,-1" }
            { "classname" "func_door" "targetname" "door" "model" "*1" "movedir" "-90 0 0" "speed" "100" "wait" "0" }
            { "classname" "infra_geocache" "origin" "0 0 50" }
            { "classname" "point_viewcontrol" "targetname" "view" "pathlengthinseconds" "2" "OnEndFollow" "wall,Disable,,0,-1" }
            { "classname" "func_brush" "targetname" "wall" "model" "*1" }
            { "classname" "logic_auto" "OnMapSpawn" "view,SetTargetNode,n1,0,-1" "OnMapSpawn" "view,Enable,,0,-1" }
            """;
        var l = Logic(Worldspawn + entities, "infra");
        Assert.Equal([1, 4], l.Describe().Usable);
        var r = Play(l, 1.5, Nowhere, 1, 4);
        Assert.Equal([4], r.Hidden); // picked up; the camera is still flying
        Assert.Contains(3, r.Moves.Keys);
        Assert.Equal([6], Play(Logic(Worldspawn + entities, "infra"), 3, Nowhere).Hidden);

        // No .phy: they still need something to point at, but nobody trips over paper.
        var files = SyntheticModel.Files("models/synth/quad", 1);
        foreach (var (name, data) in SyntheticModel.Files("models/props_clutter/geo_cache_001", 1)) files[name] = data;
        var (gltf, _) = Export(World(Worldspawn + entities), new() { EntityNodes = true, Collision = true, DefaultModel = MapLogicData.DefaultModel }, files);
        foreach (var name in new[] { "infra_document #1", "infra_geocache #4" })
        {
            var node = gltf.LogicalNodes.Single(n => n.Name == name);
            Assert.NotNull(node.Mesh);
            Assert.Contains(node.VisualChildren, n => n.Name == GltfExporter.TouchNode);
        }
    }

    /// <summary>Black Mesa's lift: the button is a thin plate on a post, so the pointer hits the post.</summary>
    [Fact]
    public void ButtonsCanBePressedNextToTheirSurface()
    {
        const string Entities = """
            { "classname" "func_button" "targetname" "up" "model" "*1" "spawnflags" "1025" }
            { "classname" "func_button" "targetname" "down" "model" "*1" "spawnflags" "1025" "origin" "0 0 200" }
            { "classname" "func_button" "targetname" "near" "model" "*1" "spawnflags" "1025" "origin" "14 0 0" }
            { "classname" "func_button" "targetname" "never" "model" "*1" "spawnflags" "1" "origin" "0 900 0" }
            """;
        var bytes = World(Worldspawn + Entities);
        var model = BspGeometry.Read(BspFile.Read(new MemoryStream(bytes))).Models[1];
        var (gltf, _) = Export(bytes, new() { EntityNodes = true, Collision = true }, []);
        float Wide(string name) => gltf.LogicalNodes.Single(n => n.Name.StartsWith($"func_button {name} #")).VisualChildren.Where(n => n.Name == GltfExporter.TouchNode && n.Mesh is not null)
            .SelectMany(n => n.Mesh.Primitives).SelectMany(p => p.GetVertexAccessor("POSITION").AsVector3Array()).Select(v => v.X).ToArray() is { Length: > 0 } x ? (x.Max() - x.Min()) / 0.0254f : 0;
        var own = model.Maxs.X - model.Mins.X;
        Assert.Equal(own + 12, Wide("down"), 0.1f);
        Assert.Equal(own + (14 - own), Wide("near"), 0.1f); // they meet halfway
        Assert.Equal(0, Wide("never"));
    }

    /// <summary>Someone stopped by the cart itself a little before its trigger still pushes it; other triggers keep their size.</summary>
    [Fact]
    public void ACartsHandleReachesALittleFurther()
    {
        const string Entities = """
            { "classname" "func_tracktrain" "targetname" "cart" "target" "a" "startspeed" "100" "speed" "0" "spawnflags" "2" "origin" "0 0 0" }
            { "classname" "path_track" "targetname" "a" "target" "b" "origin" "0 0 0" }
            { "classname" "path_track" "targetname" "b" "origin" "0 500 0" }
            { "classname" "trigger_multiple" "model" "*1" "parentname" "cart" "spawnflags" "1" "wait" ".1" "OnStartTouch" "TARGET,StartForward,,0,-1" }
            """;
        var bytes = World(Worldspawn + Entities);
        var box = BspGeometry.Read(BspFile.Read(new MemoryStream(bytes))).Models[1];
        var beside = new Vector3(box.Maxs.X + 16 + 5, 0, box.Mins.Z);
        bool Touches(string target) { var l = Logic(Worldspawn + Entities.Replace("TARGET", target)); return l.Step(new(0.02, [[1, beside.X, beside.Y, beside.Z]], [], true)).Report.Any(x => x.Contains("trigger_multiple") && x.Contains("StartTouch by player")); }
        Assert.True(Touches("cart"));
        Assert.False(Touches("other"));
    }

    /// <summary>Black Mesa's test chamber kills whoever waits too long, and switches off what would go on.</summary>
    [Fact]
    public void ARelayThatKillsThePlayerDoesNotEndTheMap()
    {
        var l = Logic(Worldspawn + """
            { "classname" "logic_relay" "targetname" "timeout" "OnTrigger" "cl,Command,kill,0,-1" "OnTrigger" "next,Disable,,0,-1" }
            { "classname" "logic_relay" "targetname" "next" "OnTrigger" "door,Open,,0,-1" }
            { "classname" "point_clientcommand" "targetname" "cl" }
            { "classname" "func_door" "targetname" "door" "model" "*1" "angles" "-90 0 0" "speed" "100" }
            """);
        l.World.Input("timeout", "Trigger");
        l.World.Input("next", "Trigger", "", 1);
        var r = Play(l, 3, Nowhere);
        Assert.Contains(4, r.Moves.Keys);
        Assert.Contains(r.Log, x => x.Contains("would kill the player"));
    }

    /// <summary>bm_c0a0b's tram changes to a second train that has no faces and carries nothing at first: without a node for it, the tram stayed on the turntable.</summary>
    [Fact]
    public void InvisibleCarriersGetANodeForWhatIsHookedOntoThemLater()
    {
        const string entities = Worldspawn + """
            { "classname" "prop_dynamic" "targetname" "tram" "model" "models/synth/quad.mdl" "origin" "0 0 50" }
            { "classname" "func_tracktrain" "targetname" "train2" "target" "b1" "startspeed" "100" "spawnflags" "17" "origin" "0 0 50" }
            { "classname" "path_track" "targetname" "b1" "target" "b2" "origin" "0 0 50" }
            { "classname" "path_track" "targetname" "b2" "origin" "300 0 50" }
            { "classname" "logic_relay" "targetname" "go" "OnTrigger" "tram,SetParent,train2,0,-1" "OnTrigger" "train2,StartForward,,0.1,-1" }
            { "classname" "func_tracktrain" "targetname" "other" "target" "b1" "origin" "0 0 50" }
            """;
        var bsp = World(entities);
        var (gltf, _) = Export(bsp, new() { EntityNodes = true }, Prop());
        var has = gltf.LogicalNodes.Select(n => n.Name ?? "").Where(n => n.Contains(" #")).Select(n => int.Parse(n[(n.IndexOf('#') + 1)..])).ToHashSet();
        Assert.Equal([1, 2], has.Order()); // the prop, and only the carrier that is needed
        var lump = EntityLump.Read(new MemoryStream(bsp));
        var l = new MapLogic(MapLogicData.Create(BspFile.Read(new MemoryStream(bsp)), lump, ["hl2"], _ => null));
        var host = new SlotHost(lump, l, has);
        l.World.Input("go", "Trigger");
        for (var i = 0; i < 40; i++) { var o = l.Step(new(0.1, [], [], Places: host.Places())); Assert.DoesNotContain(o.Log, x => x.StartsWith("CHECK")); host.Apply(o); }
        Assert.Equal(300, host.Where(1).At.X, 1f);
    }

    [Fact]
    public void MoversWithRoomToStandCarryPlayers()
    {
        // Model *1 spans (100,0,0)-(110,64,128): a door leaf on its own, room to stand together with the leaf attached 100 units along x.
        var l = Logic(Worldspawn + """
            { "classname" "func_door" "targetname" "leaf" "model" "*1" "movedir" "0 90 0" }
            { "classname" "func_tracktrain" "targetname" "car" "model" "*1" "origin" "0 0 10" "angles" "0 90 0" "target" "a" }
            { "classname" "func_door" "model" "*1" "origin" "0 100 10" "angles" "0 90 0" "parentname" "car" }
            { "classname" "path_track" "targetname" "a" "origin" "0 0 10" }
            """);
        var ride = Assert.Single(l.Describe().Rides);
        Assert.Equal(2, ride.E);
        Near(new(120, 16, 16), new(ride.Mins), 0.01f); // 20 units inside the walls, or a quarter
        Near(new(190, 48, 208), new(ride.Maxs), 0.01f);
    }

    [Fact]
    public void ModelsOnASmallMoverCarryPlayersToo()
    {
        // Black Mesa's tram is a model on a brush nobody could stand on. A lift with room of its own doesn't grow with its models, and passable models don't count.
        const string Tram = "\"classname\" \"prop_dynamic\" \"model\" \"models/synth/quad.mdl\" \"modelscale\" \"40\"";
        var (_, l, data, _) = Animated($$"""
            { "classname" "func_tracktrain" "targetname" "tram" "model" "*1" "origin" "0 0 0" "target" "a" }
            { {{Tram}} "origin" "0 0 0" "parentname" "tram" "solid" "6" }
            { "classname" "path_track" "targetname" "a" "origin" "0 0 0" }
            { "classname" "func_tracktrain" "targetname" "ghost" "model" "*1" "origin" "0 500 0" "target" "a" }
            { {{Tram}} "origin" "0 500 0" "parentname" "ghost" "solid" "0" }
            { "classname" "func_tracktrain" "targetname" "lift" "model" "*1" "origin" "0 900 0" "target" "a" }
            { "classname" "func_brush" "model" "*1" "origin" "100 900 0" "parentname" "lift" }
            { {{Tram}} "origin" "0 900 0" "parentname" "lift" "solid" "6" }
            """, SyntheticModel.Files("models/synth/quad"));
        var rides = l.Describe().Rides;
        Assert.Equal([1, 6], rides.Select(r => r.E));
        var model = data.Attached[2];
        Assert.DoesNotContain(5, data.Attached.Keys);
        Assert.Equal(MathF.Min(100, model[0]), rides[0].Mins[0] - 20, 0.01f);
        Assert.Equal(MathF.Max(110, model[3]), rides[0].Maxs[0] + 20, 0.01f);
        Assert.Equal([120f, 190f], [rides[1].Mins[0], rides[1].Maxs[0]]);
    }

    [Fact]
    public void EveryPlayerCountsAndLeavingEndsTheirTouch()
    {
        var l = Logic(Worldspawn + """
            { "classname" "trigger_multiple" "model" "*1" "spawnflags" "1" "wait" "1" "OnStartTouchAll" "wall,Disable,,0,-1" "OnEndTouchAll" "wall,Enable,,0,-1" }
            { "classname" "func_brush" "targetname" "wall" "model" "*1" }
            """);
        MapLogic.Output At(params float[][] players) => l.Step(new(0.02, players, []));
        float[] a = [1, 105, 30, 0], b = [2, 105, 40, 0], away = [1, -900, 0, 0];
        Assert.Equal([2], At(a, b).Hide);
        Assert.Empty(At(away, b).Show);
        Assert.Equal([2], At(away).Show); // the second player left the world
    }

    [Theory]
    [InlineData(0, 0, 0)] [InlineData(20, 130, 0)] [InlineData(-35, 200, 50)]
    public void AnglesTurnTheSameWayInTheFileAndTheLogic(float pitch, float yaw, float roll)
    {
        var angles = new Vector3(pitch, yaw, roll);
        var (gltf, _) = Export(World(Worldspawn + FormattableString.Invariant($"{{ \"classname\" \"prop_dynamic\" \"model\" \"models/synth/quad.mdl\" \"origin\" \"0 0 50\" \"angles\" \"{pitch} {yaw} {roll}\" }}\n")), new() { EntityNodes = true }, Prop());
        var node = gltf.LogicalNodes.Single(n => n.Name == "prop_dynamic #1");
        foreach (var axis in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ })
        {
            var g = Vector3.TransformNormal(new(axis.X, axis.Z, -axis.Y), node.WorldMatrix);
            Near(new(g.X, -g.Z, g.Y), Vector3.Transform(axis, MapLogic.Rotation(angles)), 1e-4f);
        }
    }

    [Fact]
    public void EntityNodesNestUnderTheirParentsWithTheirColliders()
    {
        var entities = Worldspawn + """
            { "classname" "func_door" "targetname" "lift" "model" "*1" "origin" "0 200 0" "angles" "0 90 0" "spawnflags" "8" }
            { "classname" "prop_dynamic" "targetname" "lamp" "model" "models/synth/quad.mdl" "origin" "10 20 30" "parentname" "lift" }
            { "classname" "func_button" "model" "*1" "origin" "0 0 9" "rendermode" "10" "parentname" "lamp" }
            { "classname" "func_brush" "model" "*1" "StartDisabled" "1" }
            { "classname" "func_rotating" "model" "*1" "spawnflags" "64" }
            { "classname" "trigger_once" "model" "*1" }
            """;
        var (gltf, r) = Export(World(entities), new() { EntityNodes = true, Collision = true, Lighting = BakedLighting.VertexColors }, Prop());
        Node Find(string name) => gltf.LogicalNodes.Single(n => n.Name == name);
        var lamp = Find("prop_dynamic lamp #2");
        Assert.Equal("func_door lift #1", lamp.VisualParent.Name);
        Near(new(10, 30, -20), lamp.WorldMatrix.Translation / 0.0254f, 0.01f);
        var button = Find("func_button #3");
        Assert.Equal(lamp, button.VisualParent);
        Near(new(0, 9, 0), button.WorldMatrix.Translation / 0.0254f, 0.01f);
        // Passable doors can still be touched, invisible buttons too; a switched-off brush has its collider ready; passable fans and triggers have none.
        Assert.Contains(Find("func_door lift #1").VisualChildren, n => n.Name == GltfExporter.TouchNode);
        Assert.Contains(button.VisualChildren, n => n.Name == GltfExporter.ColliderNode && n.Mesh is not null);
        Assert.Contains(Find("func_brush #4").VisualChildren, n => n.Name == GltfExporter.ColliderNode);
        Assert.DoesNotContain(gltf.LogicalNodes, n => n.Name.StartsWith("trigger_once", StringComparison.Ordinal) || n.Name.StartsWith("func_rotating", StringComparison.Ordinal));
        Near(new(0, 0, -1), Find("source axis y").WorldMatrix.Translation - Find("source axis o").WorldMatrix.Translation);
        Assert.True(r.CollisionTriangles > 0);
    }

    /// <summary>A one-bone model whose only sequence, "idle", turns it a quarter left of how its vertices are stored, like INFRA's "_anim" doors.</summary>
    static Dictionary<string, byte[]> TurnedModel(params string[] otherSkins)
    {
        var files = SyntheticModel.Files("models/synth/quad", 1, false, otherSkins);
        var mdl = files["models/synth/quad.mdl"].ToList();
        int Add(byte[] data) { var at = mdl.Count; mdl.AddRange(data); return at; }
        void I32(int o, int v) { var d = BitConverter.GetBytes(v); for (var i = 0; i < 4; i++) mdl[o + i] = d[i]; }
        var bone = BitConverter.ToInt32([.. mdl.Skip(160).Take(4)]);
        for (var i = 0; i < 3; i++) I32(bone + 96 + 20 * i, BitConverter.SingleToInt32Bits(1)); // poseToBone = identity
        var name = Add("idle\0"u8.ToArray());
        var turn = new byte[6];
        SyntheticMdl.WriteQuat48(turn, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2));
        var track = Add([0, 0x02, 0, 0, .. turn]); // bone 0, RAWROT
        var anim = Add(new byte[100]);
        I32(anim, -anim); I32(anim + 4, name - anim); I32(anim + 8, BitConverter.SingleToInt32Bits(30)); I32(anim + 16, 1); I32(anim + 56, track - anim);
        int cell = Add(new byte[4]), weight = Add(BitConverter.GetBytes(1f)), seq = Add(new byte[212]);
        I32(seq, -seq); I32(seq + 4, name - seq); I32(seq + 8, name - seq); I32(seq + 60, cell - seq); I32(seq + 68, 1); I32(seq + 72, 1); I32(seq + 76, -1); I32(seq + 80, -1); I32(seq + 156, weight - seq);
        I32(180, 1); I32(184, anim); I32(188, 1); I32(192, seq);
        files["models/synth/quad.mdl"] = [.. mdl];
        return files;
    }

    [Fact]
    public void DoorsStandAsTheirFirstAnimationFrameNotAsStored()
    {
        // Stored along +y; the engine shows it along -x. The .phy fits only the shown one.
        var files = TurnedModel();
        files["models/synth/quad.phy"] = Phy(1, false, new Vector3(-9, -1, 0));
        var bsp = WithStaticProps(Worldspawn + "{ \"classname\" \"prop_door_rotating\" \"model\" \"models/synth/quad.mdl\" \"origin\" \"100 300 50\" }\n", (new(10, 0, 50), default, 0));
        var options = new GltfExportOptions { Lighting = BakedLighting.VertexColors, EntityNodes = true, Collision = true };
        var (gltf, r) = Export(bsp, options, files);
        var door = gltf.LogicalNodes.Single(n => n.Name == "prop_door_rotating #1");
        var corners = SyntheticModel.Corners.Select(c => new Vector3(100 - c.Y, 300 + c.X, 50 + c.Z)).ToList();
        var drawn = door.Mesh.Primitives.SelectMany(p => p.GetVertexAccessor("POSITION").AsVector3Array()).Select(p => Vector3.Transform(p, door.WorldMatrix) / 0.0254f).Select(v => new Vector3(v.X, -v.Z, v.Y)).ToList();
        Assert.All(drawn, p => Assert.Contains(corners, c => Vector3.Distance(c, p) < 0.02f));
        Assert.Equal(4, Triangles(door.VisualChildren.Single(n => n.Name == GltfExporter.ColliderNode)).Count);
        Assert.DoesNotContain(r.Warnings, w => w.Contains(".phy"));
        // Static props have no animation and stay as stored; so does everything with EnginePose off.
        var prop = gltf.LogicalNodes.Single(n => n.Name == "quad");
        Assert.Contains(prop.Mesh.Primitives.SelectMany(p => p.GetVertexAccessor("POSITION").AsVector3Array()), p => p.Z < -9 * 0.0254f);
        Assert.Contains(Export(bsp, options with { EnginePose = false }, files).Gltf.LogicalNodes.Single(n => n.Name == "prop_door_rotating #1").Mesh.Primitives.SelectMany(p => p.GetVertexAccessor("POSITION").AsVector3Array()), p => p.Z < -9 * 0.0254f);
    }

    /// <summary><see cref="TurnedModel"/> plus "open", which turns from 0 to 90 degrees over 3 frames at 30 fps, and the attachment "hook", 10 units up its bone.</summary>
    internal static Dictionary<string, byte[]> SwingingModel(bool looping = false, params string[] otherSkins)
    {
        var files = TurnedModel(otherSkins);
        var mdl = files["models/synth/quad.mdl"].ToList();
        int Add(byte[] data) { var at = mdl.Count; mdl.AddRange(data); return at; }
        int Get(int o) => BitConverter.ToInt32([.. mdl.Skip(o).Take(4)]);
        void I32(int o, int v) { var d = BitConverter.GetBytes(v); for (var i = 0; i < 4; i++) mdl[o + i] = d[i]; }
        void F32(int o, float v) => I32(o, BitConverter.SingleToInt32Bits(v));
        F32(Get(160) + 92, MathF.PI / 2 / 1000); // the bone's rotscale.z
        // ANIMROT: offsets to x, y, z curves (0 = none); z is one run of 3 values.
        var track = Add([0, 0x08, 0, 0, 0, 0, 0, 0, 6, 0, 3, 3, 0, 0, .. BitConverter.GetBytes((short)500), .. BitConverter.GetBytes((short)1000)]);
        var name = Add("open\0"u8.ToArray());
        int oldAnim = Get(184), oldSeq = Get(192);
        var anims = Add([.. mdl.Skip(oldAnim).Take(100), .. mdl.Skip(oldAnim).Take(100)]);
        // Offsets are relative to each record, so the copied ones move.
        foreach (var f in new[] { 0, 4, 56 }) I32(anims + f, Get(anims + f) + oldAnim - anims);
        I32(anims + 100, -anims - 100); I32(anims + 104, name - anims - 100); I32(anims + 116, 3); I32(anims + 156, track - anims - 100);
        var cell = Add([1, 0, 0, 0]);
        var seqs = Add([.. mdl.Skip(oldSeq).Take(212), .. mdl.Skip(oldSeq).Take(212)]);
        foreach (var f in new[] { 0, 4, 8, 60, 156 }) { I32(seqs + f, Get(seqs + f) + oldSeq - seqs); I32(seqs + 212 + f, Get(seqs + 212 + f) + oldSeq - seqs - 212); }
        I32(seqs + 216, name - seqs - 212); I32(seqs + 220, name - seqs - 212); I32(seqs + 224, looping ? 1 : 0); I32(seqs + 272, cell - seqs - 212);
        I32(180, 2); I32(184, anims); I32(188, 2); I32(192, seqs);
        var hook = Add(new byte[92]);
        I32(hook, Add("Hook\0"u8.ToArray()) - hook);
        for (var i = 0; i < 3; i++) F32(hook + 12 + 20 * i, 1);
        F32(hook + 12 + 44, 10);
        I32(240, 1); I32(244, hook);
        files["models/synth/quad.mdl"] = [.. mdl];
        files["models/synth/quad.phy"] = [0]; // solid
        return files;
    }

    /// <summary>The way the drop importer does it: sequences from the map's outputs, export, saved logic.</summary>
    static (ModelRoot Gltf, MapLogic Logic, MapLogicData Data, GltfExportResult Result) Animated(string entities, Dictionary<string, byte[]> files)
    {
        var bsp = World(Worldspawn + entities);
        var lump = EntityLump.Read(new MemoryStream(bsp));
        var sequences = MapSequences.Read(lump, MapLogicData.PacksOf(["portal2"]));
        GltfExporter? exporter = null;
        var (gltf, r) = Export(bsp, new GltfExportOptions { Lighting = BakedLighting.VertexColors, EntityNodes = true, Collision = true, EntitySequences = sequences.Of, AttachmentNames = sequences.Attachments }, files, e => exporter = e);
        var data = JsonSerializer.Deserialize<MapLogicData>(JsonSerializer.Serialize(MapLogicData.Create(BspFile.Read(new MemoryStream(bsp)), lump, ["portal2"], exporter!.ModelCentre).With(exporter)))!;
        return (gltf, new(data), data, r);
    }

    [Fact]
    public void EntitiesPlaySequencesOnTheirBones()
    {
        var (gltf, l, data, r) = Animated("""
            { "classname" "prop_dynamic" "targetname" "gate" "model" "models/synth/quad.mdl" "origin" "100 300 50" "angles" "0 90 0" "DefaultAnim" "idle" "solid" "6" "HoldAnimation" "1" "OnAnimationDone" "far,Disable,,0,-1" }
            { "classname" "func_brush" "targetname" "far" "model" "*1" "origin" "0 0 0" }
            { "classname" "func_brush" "targetname" "tied" "model" "*1" "origin" "0 0 0" "parentname" "gate" }
            { "classname" "func_button" "model" "*1" "origin" "0 0 0" "spawnflags" "1025" "OnPressed" "gate,SetAnimation,open,0,-1" }
            { "classname" "func_button" "model" "*1" "origin" "0 0 0" "spawnflags" "1025" "wait" "0.1" "OnPressed" "gate,SetPlaybackRate,0,0,-1" }
            { "classname" "func_button" "model" "*1" "origin" "0 0 0" "spawnflags" "1025" "OnPressed" "tied,SetParentAttachment,hook,0,-1" }
            """, SwingingModel());
        Assert.DoesNotContain(r.Warnings, w => w.Contains("quad.mdl"));
        var entity = gltf.LogicalNodes.Single(n => n.Name == "prop_dynamic gate #1");
        Assert.Null(entity.Mesh);
        var bone = entity.VisualChildren.Single(n => n.Name == GltfExporter.BoneNode + "0");
        Assert.Equal(2, Triangles(bone.VisualChildren.Single(n => n.Name == GltfExporter.ColliderNode)).Count);
        Near(new(0, 10 * 0.0254f, 0), bone.VisualChildren.Single(n => n.Name == GltfExporter.AttachmentNode + "hook").LocalMatrix.Translation);

        // Put the bone where the clip says and compare with what the engine shows: the entity's yaw (90) on top of the sequence's own turn.
        var open = data.Clips.Single(c => c.Sequence == "open");
        Assert.Equal((3 - 1) / 30f, open.Duration, 4);
        float[] p = Floats(open.Positions[0]), q = Floats(open.Rotations[0]);
        List<Vector3> Shown(int key)
        {
            var turn = new Quaternion(q[key * 5 + 1], q[key * 5 + 3], -q[key * 5 + 2], q[key * 5 + 4]); // Source (x, y, z) is glTF (x, z, -y)
            var local = Matrix4x4.CreateFromQuaternion(turn) * Matrix4x4.CreateTranslation(new Vector3(p[1], p[3], -p[2]) * 0.0254f);
            return [.. bone.Mesh.Primitives.SelectMany(m => m.GetVertexAccessor("POSITION").AsVector3Array()).Select(v => Vector3.Transform(v, local * entity.WorldMatrix) / 0.0254f).Select(v => new Vector3(v.X, -v.Z, v.Y))];
        }
        var last = q.Length / 5 - 1;
        Assert.All(Shown(0), v => Assert.Contains(SyntheticModel.Corners, c => Vector3.Distance(new Vector3(100 - c.Y, 300 + c.X, 50 + c.Z), v) < 0.03f));
        Assert.All(Shown(last), v => Assert.Contains(SyntheticModel.Corners, c => Vector3.Distance(new Vector3(100 - c.X, 300 - c.Y, 50 + c.Z), v) < 0.03f));

        MapLogic.Output Step(params int[] use) => l.Step(new(0.05, [[1, -900, -900, 0]], [.. use.Select(u => new[] { u, 1 })]));
        Assert.Equal("idle", data.Clips[Step().Animated.Single().Clip].Sequence);
        Assert.Empty(Step().Animated);
        var played = Step(4);
        Assert.Equal(new(1, Array.IndexOf(data.Clips, open), 1, true), played.Animated.Single());
        var paused = Step(5);
        Assert.Equal((0f, false), (paused.Animated.Single().Rate, paused.Animated.Single().Start));
        for (var i = 0; i < 10; i++) Assert.Empty(Step().Hide); // paused before its end: OnAnimationDone waits
        Assert.Equal(new MapLogic.Attach(3, 1, "hook", true), Step(6).Attached.Single());
    }

    static float[] Floats(byte[] b) => System.Runtime.InteropServices.MemoryMarshal.Cast<byte, float>(b).ToArray();

    [Fact]
    public void KeysStayCloseToEveryFrameAndNeverTurnFar()
    {
        var spin = Enumerable.Range(0, 100).Select(i => Quaternion.CreateFromAxisAngle(Vector3.UnitZ, i * 0.2f)).ToArray();
        float Off(Quaternion a, Quaternion b) => 2 * MathF.Acos(MathF.Min(1, MathF.Abs(Quaternion.Dot(a, b)))) * 180 / MathF.PI;
        var keys = GltfExporter.Sparse(spin, 30, Quaternion.Slerp, (a, b) => Off(a, b) < 0.2f, (a, b) => Off(a, b) < 45);
        Assert.InRange(keys.Count, 26, 50); // 1134 degrees
        for (var i = 1; i < keys.Count; i++) Assert.True(Off(keys[i - 1].Value, keys[i].Value) < 45);
        for (var f = 0; f < spin.Length; f++)
        {
            var i = Math.Max(1, keys.FindIndex(k => k.Time >= f / 30f - 1e-5f));
            Assert.True(Off(spin[f], Quaternion.Slerp(keys[i - 1].Value, keys[i].Value, (f / 30f - keys[i - 1].Time) / (keys[i].Time - keys[i - 1].Time))) < 0.3f);
        }
    }

    [Fact]
    public void AnimationsReportTheirEndAndLoopsDoNot()
    {
        foreach (var looping in new[] { false, true })
        {
            var (_, l, data, _) = Animated("""
                { "classname" "prop_dynamic" "targetname" "gate" "model" "models/synth/quad.mdl" "origin" "0 0 0" "DefaultAnim" "open" "HoldAnimation" "1" "OnAnimationDone" "far,Disable,,0,-1" }
                { "classname" "func_brush" "targetname" "far" "model" "*1" "origin" "0 0 0" }
                """, SwingingModel(looping));
            Assert.Equal(looping, data.Clips.Single().Looping);
            Assert.Equal(looping ? [] : [2], Play(l, 1, Nowhere).Hidden);
        }
    }

    /// <summary>The white windows of d1_trainstation_04 (owner, 2026-12-31).</summary>
    [Fact]
    public void WhatIsEntirelyClearIsntDrawn()
    {
        static string Prop(string name, string more) => $$"""{ "classname" "prop_dynamic" "targetname" "{{name}}" "model" "models/synth/quad.mdl" "origin" "0 0 50" {{more}} }""" + "\n";
        var (gltf, _) = Export(World(Worldspawn + Prop("clear", "\"rendermode\" \"1\" \"renderamt\" \"0\"") + Prop("usual", "\"rendermode\" \"0\" \"renderamt\" \"0\"") + Prop("half", "\"rendermode\" \"1\" \"renderamt\" \"100\"")
            + Prop("later", "\"rendermode\" \"1\" \"renderamt\" \"0\"") + """{ "classname" "logic_auto" "OnMapSpawn" "later,Alpha,255,1,-1" }"""), new() { EntityNodes = true }, SyntheticModel.Files("models/synth/quad", 1));
        bool Drawn(string name) => gltf.LogicalNodes.Any(n => n.Mesh is not null && n.Name.Contains(name));
        Assert.Equal([false, true, true, true], new[] { "clear", "usual", "half", "later" }.Select(Drawn));
    }

    [Fact]
    public void EntityPropsTakeTheirRenderColour()
    {
        var bsp = World(Worldspawn + """
            { "classname" "prop_dynamic" "targetname" "plain" "model" "models/synth/quad.mdl" "origin" "0 0 50" "rendercolor" "255 255 255" }
            { "classname" "prop_dynamic" "targetname" "tinted" "model" "models/synth/quad.mdl" "origin" "0 0 50" "rendercolor" "255 128 0" }
            """);
        Vector4 Colour(ModelRoot gltf, string name) => gltf.LogicalNodes.Single(n => n.Name.Contains(name)).Mesh.Primitives.First().GetVertexAccessor("COLOR_0").AsColorArray()[0];
        foreach (var notint in new[] { false, true })
        {
            var files = SyntheticModel.Files("models/synth/quad", 1);
            files["materials/synth/quad.vmt"] = System.Text.Encoding.ASCII.GetBytes($"VertexLitGeneric {{ $notint {(notint ? 1 : 0)} }}");
            var (gltf, _) = Export(bsp, new() { Lighting = BakedLighting.VertexColors, EntityNodes = true }, files);
            Vector4 plain = Colour(gltf, "plain"), tinted = Colour(gltf, "tinted");
            Assert.True(plain.X > 0);
            Assert.Equal(plain.X, tinted.X, 0.01f);
            Assert.Equal(notint ? plain.Y : plain.Y * MathF.Pow(128 / 255f, 2.2f), tinted.Y, 0.01f);
            Assert.Equal(notint ? plain.Z : 0, tinted.Z, 0.01f);
        }
    }

    [Theory]
    [InlineData(0)]          // each its own mesh
    [InlineData(1_000_000)]  // merged
    public void StaticPropsTakeTheirColour(int merge)
    {
        var bsp = WithStaticProps([0xFFFFFFFF, 0xFF0080FF, 0], Worldspawn, (new(0, 0, 50), default, 0), (new(300, 0, 50), default, 0), (new(600, 0, 50), default, 0));
        var (gltf, _) = Export(bsp, new() { Lighting = BakedLighting.VertexColors, MergeTriangles = merge }, SyntheticModel.Files("models/synth/quad", 1));
        var root = gltf.LogicalNodes.Single(n => n.Name == "static props");
        var seen = root.VisualChildren.Where(n => n.Mesh is not null).SelectMany(n => n.Mesh.Primitives.SelectMany(p => p.GetVertexAccessor("POSITION").AsVector3Array().Zip(p.GetVertexAccessor("COLOR_0").AsColorArray(), (v, c) => (X: Vector3.Transform(v, n.WorldMatrix).X / 0.0254f, c)))).ToList();
        Vector4 At(float x) => seen.First(s => MathF.Abs(s.X - x) < 20).c;
        Vector4 white = At(0), orange = At(300);
        Assert.True(white.Y > 0 && At(600).Z > 0); // no colour stored: not black
        Assert.Equal(white.X, orange.X, 0.02f);
        Assert.Equal(white.Y * MathF.Pow(128 / 255f, 2.2f), orange.Y, 0.02f);
        Assert.Equal(0, orange.Z, 0.02f);
    }

    /// <summary>Black Mesa's cart: the player can't set it off, only what is pushed.</summary>
    [Theory]
    [InlineData(64, "cart", true)]
    [InlineData(64, "other", false)]
    [InlineData(1, "cart", false)]
    public void MovingThingsSetOffTriggersForEverything(int flags, string wanted, bool fires)
    {
        var l = Logic(Worldspawn + $$"""
            { "classname" "func_movelinear" "targetname" "cart" "model" "*1" "origin" "300 0 0" "movedir" "0 180 0" "movedistance" "300" "speed" "300" }
            { "classname" "trigger_once" "targetname" "t" "model" "*1" "origin" "0 0 0" "spawnflags" "{{flags}}" "filtername" "f" "OnTrigger" "r,Trigger,,0,-1" }
            { "classname" "filter_activator_name" "targetname" "f" "filtername" "{{wanted}}" }
            { "classname" "logic_relay" "targetname" "r" "OnTrigger" "c,Add,1,0,-1" }
            { "classname" "math_counter" "targetname" "c" }
            { "classname" "logic_auto" "OnMapSpawn" "cart,Open,,0.5,-1" }
            """);
        Play(l, 0.5, new(105, 20, 0)); // the player stands in it
        Assert.Equal("0", l.World.Find("c")!.Logic!.State["value"]);
        Play(l, 2, new(105, 20, 0));
        Assert.Equal(fires ? "1" : "0", l.World.Find("c")!.Logic!.State["value"]);
    }

    [Fact]
    public void BeamsFollowTheirEndsAndStrike()
    {
        var l = Logic(Worldspawn + """
            { "classname" "env_beam" "targetname" "b" "life" "0" "spawnflags" "1" "LightningStart" "from" "LightningEnd" "to" "BoltWidth" "4" "NoiseAmplitude" "5" "rendercolor" "255 0 0" "renderamt" "51" }
            { "classname" "env_beam" "targetname" "zap" "life" "0.2" "StrikeTime" "0.3" "LightningStart" "from" "LightningEnd" "to" }
            { "classname" "info_target" "targetname" "from" "origin" "0 0 10" }
            { "classname" "func_movelinear" "targetname" "lift" "model" "*1" "movedir" "-90 0 0" "movedistance" "100" "speed" "100" }
            { "classname" "info_target" "targetname" "to" "origin" "0 0 500" "parentname" "lift" }
            { "classname" "logic_auto" "OnMapSpawn" "lift,Open,,0.5,-1" "OnMapSpawn" "b,Color,0 255 0,2,-1" "OnMapSpawn" "zap,TurnOn,,2,-1" "OnMapSpawn" "zap,TurnOff,,3.2,-1" "OnMapSpawn" "b,TurnOff,,4,-1" }
            """);
        var seen = new List<(double At, MapLogic.Beam Beam)>();
        for (var t = 0.0; t < 5; t += 0.02) seen.AddRange(l.Step(new(0.02, [[1, -900, -900, 0]], [])).Beams.Select(b => (t, b)));
        var (at, first) = seen[0];
        Assert.True(at < 0.1);
        Assert.Equal((4f, 5f, 0f, true), (first.Width, first.Noise, first.For, first.On));
        Assert.Equal([1, 0, 0, 0.2f], first.Color);
        Assert.Equal([0, 0, 500], first.B);
        var lasting = seen.Where(b => b.Beam.Id == first.Id).ToList();
        Assert.InRange(lasting.Count, 8, 20); // a second of moving, not every step
        Assert.Contains(lasting, b => MathF.Abs(b.Beam.B[2] - 600) < 1);
        Assert.Contains(lasting, b => b.Beam.On && b.Beam.Color[1] == 1 && b.Beam.Color[0] == 0);
        Assert.False(lasting[^1].Beam.On);
        var strikes = seen.Where(b => b.Beam.Id != first.Id).ToList();
        Assert.Equal(3, strikes.Count);
        Assert.All(strikes, s => Assert.Equal(0.2f, s.Beam.For));
    }

    [Theory]
    [InlineData("0", false)]
    [InlineData("1", true)]
    public void BlackCoversOfDistantDoorwaysAreLeftOut(string limit, bool drawn)
    {
        var (gltf, _) = Export(World(Worldspawn + $$"""
            { "classname" "func_brush" "targetname" "cover" "model" "*1" }
            { "classname" "func_areaportalwindow" "target" "Cover" "FadeStartDist" "850" "FadeDist" "850" "TranslucencyLimit" "{{limit}}" }
            """, more: new() { [BspLumpId.Models] = (0, Pack(0f, 0f, -16f, 110f, 64f, 128f, 0f, 0f, 0f, 0, 0, 1, 100f, 0f, 0f, 110f, 64f, 128f, 0f, 0f, 0f, 2, 0, 1)) }), new() { Lighting = BakedLighting.None }, []);
        Assert.Equal(drawn, gltf.LogicalNodes.Any(n => n.Name.StartsWith("func_brush cover") && n.Mesh is not null));
    }

    [Fact]
    public void UndrawnPropsStillCarryWhatIsTiedToThem()
    {
        var (gltf, l, data, _) = Animated("""
            { "classname" "prop_dynamic" "targetname" "mover" "model" "models/synth/quad.mdl" "origin" "0 0 0" "DefaultAnim" "open" "rendermode" "10" }
            { "classname" "func_brush" "model" "*1" "origin" "0 0 0" "parentname" "mover,hook" }
            { "classname" "prop_dynamic" "model" "models/synth/quad.mdl" "origin" "0 0 0" "rendermode" "10" }
            """, SwingingModel());
        var bone = gltf.LogicalNodes.Single(n => n.Name == "prop_dynamic mover #1").VisualChildren.Single(n => n.Name == GltfExporter.BoneNode + "0");
        Assert.Null(bone.Mesh);
        Assert.Contains(bone.VisualChildren, n => n.Name == GltfExporter.AttachmentNode + "hook");
        Assert.DoesNotContain(gltf.LogicalNodes, n => n.Name == "prop_dynamic #3" && n.Mesh is not null);
        Assert.Single(data.Clips);
        var first = l.Step(new(0.05, [], []));
        Assert.Equal(new MapLogic.Attach(2, 1, "hook", false), first.Attached.Single());
        Assert.Contains(first.Animated, a => a.E == 1 && a.Start);
    }

    [Fact]
    public void PropsThatStandStillAreNotSplit()
    {
        var (gltf, l, data, _) = Animated("{ \"classname\" \"prop_dynamic\" \"model\" \"models/synth/quad.mdl\" \"origin\" \"0 0 0\" \"DefaultAnim\" \"idle\" }\n", SwingingModel());
        Assert.NotNull(gltf.LogicalNodes.Single(n => n.Name == "prop_dynamic #1").Mesh);
        Assert.Empty(data.Clips);
        Assert.Empty(l.Step(new(0.05, [], [])).Animated);
    }

    [Fact]
    public void SkinningFollowsTheWholeBoneChain()
    {
        // Bind: root at (1,2,3), child 10 above it. "move" frame 0: root there too, child at (4,5,6) from it, turned by ChildRaw.
        var m = SyntheticMdl.Build();
        var data = m.With(d =>
        {
            for (var i = 0; i < 2; i++)
                for (var row = 0; row < 3; row++)
                {
                    BitConverter.GetBytes(1f).CopyTo(d, m.L.BoneIndex + 216 * i + 96 + 16 * row + 4 * row);
                    BitConverter.GetBytes(-(row + 1f) - (i == 1 && row == 2 ? 10 : 0)).CopyTo(d, m.L.BoneIndex + 216 * i + 96 + 16 * row + 12);
                }
        });
        var skin = SourceFormats.Models.ModelPose.Skinning(SourceFormats.Models.ModelAnimations.Build(SourceFormats.Models.StudioModel.Load(data, "synth.mdl"), "models/synth.mdl", _ => null))!;
        Near(new(7, 7, 7), Vector3.Transform(new Vector3(7, 7, 7), skin[0]), 0.01f);
        Near(new Vector3(5, 7, 9) + Vector3.Transform(Vector3.UnitX, SyntheticMdl.ChildRaw), Vector3.Transform(new Vector3(2, 2, 13), skin[1]), 0.01f);
    }

    [Fact]
    public void AjarDoorsStartAtTheirAngle()
    {
        var l = Logic(Worldspawn + "{ \"classname\" \"prop_door_rotating\" \"model\" \"models/synth/quad.mdl\" \"spawnpos\" \"3\" \"ajarangles\" \"0 105 0\" \"angles\" \"0 90 0\" }\n");
        Near(new(MathF.Cos(MathF.PI / 12), MathF.Sin(MathF.PI / 12), 0), Turn(Play(l, 0.1, Nowhere).Moves[1], Vector3.UnitX));
    }

    [Fact]
    public void Portal2ButtonsOpenPortal2Doors()
    {
        const string entities = """
            { "classname" "prop_floor_button" "origin" "0 0 0" "OnPressed" "door,Open,,0,-1" "OnUnPressed" "door,Close,,0,-1" }
            { "classname" "prop_testchamber_door" "targetname" "door" "origin" "200 0 0" "OnFullyClosed" "lamp,DisableDraw,,0,-1" }
            { "classname" "func_brush" "targetname" "lamp" "model" "*1" }
            { "classname" "prop_button" "origin" "0 100 0" "Delay" "1" "OnPressed" "door,Open,,0,-1" "OnButtonReset" "door,Close,,0,-1" }
            """;
        var l = Logic(Worldspawn + entities, "portal2");
        Assert.Equal([4], l.Describe().Usable);
        Assert.Empty(Play(l, 1, new(80, 0, 0)).Hidden);
        Assert.Equal([2], Play(l, 1, new(10, 0, 2)).Hidden);
        Assert.Equal([2], Play(l, 0.1, new(80, 0, 0)).Shown); // solid again as soon as it closes
        var log = l.Step(new(1, [[1, 80, 0, 0]], [])); // steps are cut to 0.25 s
        for (var i = 0; i < 3; i++) log = l.Step(new(0.25, [[1, 80, 0, 0]], [])) is { Undraw.Count: > 0 } o ? o : log;
        Assert.Equal([3], log.Undraw);
        Assert.Empty(log.Hide); // still solid
        var pressed = Play(l, 3, new(80, 0, 0), 4);
        Assert.Equal([2], pressed.Hidden);
        Assert.Equal([2], pressed.Shown);

        // The game's code picks these models, so the map names none.
        var files = new Dictionary<string, byte[]>();
        foreach (var (name, data) in SyntheticModel.Files("models/props/portal_door_combined", 1)) files[name] = data;
        files["models/props/portal_door_combined.phy"] = [0];
        var (gltf, r) = Export(World(Worldspawn + entities), new() { EntityNodes = true, Collision = true, DefaultModel = SourcePack.Portal2.Portal2Pack.DefaultModel }, files);
        var door = gltf.LogicalNodes.Single(n => n.Name == "prop_testchamber_door door #2");
        Assert.NotNull(door.Mesh);
        Assert.Contains(door.VisualChildren, n => n.Name == GltfExporter.ColliderNode);
        Assert.Contains(r.Warnings, w => w == "models/props/portal_button.mdl: not found");
    }

    [Fact]
    public void TrainsDriveToANamedNodeInEitherDirection()
    {
        var l = Logic(Worldspawn + """
            { "classname" "func_tracktrain" "targetname" "t" "model" "*1" "target" "a" "startspeed" "100" "spawnflags" "16" }
            { "classname" "path_track" "targetname" "a" "origin" "0 0 0" "target" "b" }
            { "classname" "path_track" "targetname" "b" "origin" "100 0 0" "target" "c" }
            { "classname" "path_track" "targetname" "c" "origin" "200 0 0" "target" "d" }
            { "classname" "path_track" "targetname" "d" "origin" "300 0 0" }
            """);
        Vector3 Go(string node, double seconds) { l.World.Input("t", "MoveToPathNode", node); return Play(l, seconds, Nowhere).Moves.TryGetValue(1, out var m) ? T(m) : new(float.NaN); }
        Near(new(200, 0, 0), Go("c", 4), 0.01f); // past b, and no further than c
        Near(new(100, 0, 0), Go("b", 4), 0.01f);
        Near(new(150, 0, 0), Go("d", 0.5), 3f);
        Near(new(100, 0, 0), Go("b", 2), 0.01f); // turns round between nodes
        Assert.True(float.IsNaN(Go("b", 1).X)); // already there
        Assert.True(float.IsNaN(Go("nowhere", 1).X));
    }

    // ---- installed games (return early when missing) ----

    [Theory]
    [InlineData("Half-Life 2/hl2", "hl2", "maps/d1_trainstation_02.bsp")]
    [InlineData("Portal 2/portal2", "portal2", "maps/sp_a1_intro1.bsp")]
    [InlineData("infra/infra", "infra", "maps/infra_c1_m1_office.bsp")]
    public void InstalledEntityModelsFitTheirCollisionOncePosed(string gameDir, string key, string map)
    {
        using var fs = BspGeometryTests.Mount(gameDir, key);
        if (fs is null || EntityLump.Load(fs, map) is not { } lump) return;
        using var pak = BspPakfileProvider.MountMap(fs, map);
        int stored = 0, posed = 0, all = 0;
        foreach (var name in lump.Entities.Where(e => e.ClassName.StartsWith("prop_", StringComparison.OrdinalIgnoreCase)).Select(e => e.Get("model") ?? "").Where(m => m.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            using var file = fs.Open(Path.ChangeExtension(name, ".phy"));
            if (file is null || SourceFormats.Models.SourceModel.Load(fs, name) is not { HasGeometry: true } model) continue;
            var ms = new MemoryStream(); file.CopyTo(ms);
            SourceFormats.Models.PhyFile phy;
            try { phy = SourceFormats.Models.PhyFile.Load(ms.ToArray(), name); } catch (InvalidDataException) { continue; }
            if (phy.SolidCount != 1) continue;
            // How far the collision's box and the drawn box are apart, against the model's size.
            float Miss(IEnumerable<SourceFormats.Models.ModelGeometry> g)
            {
                var v = g.SelectMany(x => x.Vertices).Select(x => x.Position).ToList(); var h = phy.Hulls.SelectMany(x => x).ToList();
                Vector3 a = v.Aggregate(Vector3.Min), b = v.Aggregate(Vector3.Max);
                return MathF.Max(Vector3.Distance(a, h.Aggregate(Vector3.Min)), Vector3.Distance(b, h.Aggregate(Vector3.Max))) / MathF.Max(1, Vector3.Distance(a, b));
            }
            var geometry = model.BuildGeometry();
            var pose = SourceFormats.Models.ModelPose.Skinning(SourceFormats.Models.ModelAnimations.Load(fs, model.Mdl, name));
            float before = Miss(geometry), after = pose is null ? before : Miss(SourceFormats.Models.ModelPose.Apply(geometry, pose));
            all++; if (before < 0.25f) stored++; if (after < 0.25f) posed++;
            if (MathF.Abs(before - after) > 0.1f || after >= 0.25f) output.WriteLine($"  {name}: off by {before:P0} as stored, {after:P0} posed");
            if (name.Contains("_anim", StringComparison.OrdinalIgnoreCase) && name.Contains("door", StringComparison.OrdinalIgnoreCase)) Assert.True(after < 0.25f, name);
        }
        output.WriteLine($"{map}: {all} entity models with one solid; collision fits {stored} as stored, {posed} posed");
        Assert.True(posed >= stored, "posing should never make the fit worse overall");
    }

    [Theory]
    [InlineData("Portal 2/portal2", "portal2", "maps/sp_a1_intro1.bsp")]
    [InlineData("infra/infra", "infra", "maps/infra_c1_m1_office.bsp")]
    public void InstalledMapsAnimateTheirProps(string gameDir, string key, string map)
    {
        using var fs = BspGeometryTests.Mount(gameDir, key);
        if (fs is null || EntityLump.Load(fs, map) is not { } lump) return;
        var sequences = MapSequences.Read(lump, MapLogicData.PacksOf([key]));
        var exporter = new GltfExporter(fs, new GltfExportOptions
        {
            Lighting = BakedLighting.None, StaticProps = false, Skybox = false, MaxTextureSize = 16, EntityNodes = true, EntitySequences = sequences.Of,
            AttachmentNames = sequences.Attachments, DefaultModel = SourcePack.Portal2.Portal2Pack.DefaultModel,
        });
        Assert.True(exporter.AddMap(map));
        Assert.NotEmpty(exporter.Clips);
        foreach (var clip in exporter.Clips)
        {
            Assert.All(clip.Bones, b => Assert.True(b.Position.All(k => float.IsFinite(k.Value.LengthSquared())) && b.Rotation.All(k => MathF.Abs(k.Value.Length() - 1) < 0.01f)));
            var travel = clip.Bones.Select(b => b.Position.Max(k => Vector3.Distance(k.Value, b.Position[0].Value))).DefaultIfEmpty(0).Max();
            output.WriteLine($"  {clip.Set} {clip.Sequence}: {clip.Duration:0.00} s{(clip.Looping ? " looping" : "")}, {clip.Bones.Count} bones, {clip.Bones.Sum(b => b.Position.Count + b.Rotation.Count)} keys, moves up to {travel:0} units");
        }
        foreach (var model in exporter.Clips.Select(c => c.Set.Split('|')[0]).Distinct())
        {
            // Triangles whose corners don't all sit on one bone get creased or torn by the split.
            int soft = 0, all = 0;
            foreach (var g in SourceFormats.Models.SourceModel.Load(fs, model)!.BuildGeometry())
                foreach (var t in g.Meshes.SelectMany(m => m.Indices.Chunk(3)).Where(t => t.Length == 3))
                {
                    all++;
                    if (t.Any(i => g.Vertices[i].BoneCount != 1 || g.Vertices[i].Bone0 != g.Vertices[t[0]].Bone0)) soft++;
                }
            if (soft > 0) output.WriteLine($"  {model}: {soft} of {all} triangles are shared between bones");
        }
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new MapLogicData([], [], [], []).With(exporter)).Length;
        output.WriteLine($"{map}: {exporter.Animated.Count} animated entities, {exporter.Clips.Count} clips, {exporter.Clips.Sum(c => c.Bones.Sum(b => b.Position.Count + b.Rotation.Count))} keys, {bytes / 1048576.0:0.0} MB saved");
        Assert.True(bytes < 150 << 20);
        foreach (var w in exporter.PendingWarnings.Where(w => w.Contains("sequence"))) output.WriteLine($"  {w}");
    }

    [Fact]
    public void InstalledPortal2HasTheModelsItsCodePicks()
    {
        using var fs = BspGeometryTests.Mount("Portal 2/portal2", "portal2");
        if (fs is null) return;
        string[] classes = ["prop_testchamber_door", "prop_floor_button", "prop_under_floor_button", "prop_floor_cube_button", "prop_floor_ball_button", "prop_button", "prop_under_button", "prop_weighted_cube"];
        var missing = classes.Select(c => new Entity(1, [new("classname", c)])).Concat(new[] { "2", "3", "4" }.Select(t => new Entity(1, [new("classname", "prop_weighted_cube"), new("CubeType", t)])))
            .Select(e => SourcePack.Portal2.Portal2Pack.DefaultModel(e)!).Where(m => fs.Find(m) is null).ToList();
        Assert.True(missing.Count == 0, $"not in Portal 2: {string.Join(", ", missing)}");
    }
}
