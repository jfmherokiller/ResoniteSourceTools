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
}
