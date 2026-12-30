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

    /// <summary>A one-bone model whose only sequence, "idle", turns it a quarter left of how its vertices are stored, like INFRA's "_anim" doors.</summary>
    static Dictionary<string, byte[]> TurnedModel()
    {
        var files = SyntheticModel.Files("models/synth/quad", 1, false);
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
