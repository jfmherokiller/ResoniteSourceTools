using System.Numerics;
using SourceEntities;
using SourceFormats;
using SourceGltf;
using SourceImport;

/// <summary>Loose things on a floor whose top is z = 0. Crates are 32 wide with their origin in the middle.</summary>
public class PhysicsTests
{
    static Vector3[] Box(Vector3 low, Vector3 high) => [.. Enumerable.Range(0, 8).Select(i => new Vector3((i & 1) == 0 ? low.X : high.X, (i & 2) == 0 ? low.Y : high.Y, (i & 4) == 0 ? low.Z : high.Z))];
    static readonly Vector3[] Crate = Box(new(-16), new(16));
    static readonly Vector3[][] Stile = [Box(new(-40, -1, -40), new(40, 1, 40)), Box(new(-1, -40, -40), new(1, 40, 40))];

    static string Prop(string name, string origin, int flags = 0, string more = "") => $$"""{ "classname" "prop_physics" "targetname" "{{name}}" "model" "models/crate.mdl" "origin" "{{origin}}" "spawnflags" "{{flags}}" {{more}} }""" + "\n";

    static MapLogic Map(string entities, float mass = 20, params Vector3[][] walls) => new(MapWith(entities, mass, walls));

    internal static MapLogicData MapWith(string entities, float mass = 20, params Vector3[][] walls)
    {
        var bsp = MapWorldTests.World(MapWorldTests.Worldspawn + entities);
        var lump = EntityLump.Read(new MemoryStream(bsp));
        // Brush model 1 is a slab 128 wide and 8 thick.
        Solids.Shape[] shapes = [new([Crate], mass), new(Stile, 0), new([Box(new(-64, -64, -8), new(64, 64, 0))], 0)];
        var solids = new Solids([Box(new(-2000, -2000, -64), new(2000, 2000, 0)), .. walls], [], shapes, lump.Entities.Where(e => e.Get("model") is not null)
            .ToDictionary(e => e.Index, e => e.ClassName == "func_physbox" ? 1 : e.Get("model")![0] == '*' ? 2 : 0));
        return MapLogicData.Create(BspFile.Read(new MemoryStream(bsp)), lump, ["hl2"], _ => null) with { Nodes = [], Physics = PhysicsData.Of(solids) };
    }

    sealed class Watch(MapLogic l)
    {
        public readonly Dictionary<int, (Vector3 T, Quaternion R)> At = [];
        public readonly List<MapLogic.Output> All = [];
        public int Moves;

        public Watch Run(double seconds, Func<double, float[][]>? players = null, Func<double, float[][]>? held = null, double dt = 1 / 60.0)
        {
            Moves = 0;
            for (var t = 0.0; t < seconds - 1e-9; t += dt)
            {
                var o = l.Step(new(dt, players?.Invoke(t) ?? [[7, 900, 900, 0]], []) { Held = held?.Invoke(t) ?? [] });
                All.Add(o);
                Moves += o.Moves.Count;
                foreach (var m in o.Moves) At[m.E] = (new(m.T[0], m.T[1], m.T[2]), new(m.R[0], m.R[1], m.R[2], m.R[3]));
            }
            return this;
        }
        public Vector3 Off(string name) => At.GetValueOrDefault(l.World.Find(name)!.Source!.Index).T;
        public Quaternion Turn(string name) => At.TryGetValue(l.World.Find(name)!.Source!.Index, out var p) ? p.R : Quaternion.Identity;
    }

    [Fact]
    public void PeopleWalkAroundFurniture()
    {
        const string Nodes = "{ \"classname\" \"info_node\" \"origin\" \"300 200 0\" }\n{ \"classname\" \"info_node\" \"origin\" \"700 200 0\" }\n";
        Vector3[] desk = Box(new(400, -60, 0), new(600, 60, 40));
        float Farthest(string entities, float to = 1000, params Vector3[][] things) =>
            Map(Prop("can", "0 900 16") + entities, 20, things).World.Options.Route!(Vector3.Zero, new(to, 0, 0)).Max(p => p.Y);
        Assert.Equal(0, Farthest(Nodes));
        Assert.Equal(200, Farthest(Nodes, 1000, desk));
        Assert.Equal(0, Farthest("", 1000, desk)); // no other way: through it, as before
        Assert.Equal(0, Farthest(Nodes, 420, desk)); // a place at the desk itself
        Assert.Equal(0, Farthest(Nodes + Prop("crate", "500 0 16"))); // loose things give way
    }

    [Fact]
    public void AConveyorTakesCratesAlong()
    {
        // The belt's brush is 10 x 64 x 128; here its top is half a crate under the crate's middle.
        var l = Map(Prop("crate", "0 0 16") + """{ "classname" "func_conveyor" "targetname" "belt" "model" "*1" "origin" "-105 -32 -128" "speed" "40" "movedir" "0 90 0" }""");
        Assert.InRange(new Watch(l).Run(1).Off("crate").Y, 20, 60);
    }

    /// <summary>The plug of Kleiner's teleporter: it hangs on a cord, and its socket takes it out of the hand.</summary>
    [Fact]
    public void APlugGoesFromTheHandIntoItsSocket()
    {
        var l = Map(Prop("plug", "0 0 16") + """
            { "classname" "filter_activator_name" "targetname" "only" "filtername" "plug" }
            { "classname" "info_target" "targetname" "socket" "origin" "300 0 100" }
            { "classname" "trigger_teleport" "targetname" "hole" "model" "*1" "origin" "150 -32 0" "spawnflags" "8" "filtername" "only" "target" "socket" "OnStartTouch" "plug,DisableMotion,,0.05,-1" "OnStartTouch" "plug,ForceDrop,,0,-1" }
            """);
        var plug = l.World.Find("plug")!.Source!.Index;
        var w = new Watch(l).Run(0.2);
        var holding = true;
        w.Run(2, held: t =>
        {
            if (w.All[^1].Grabs.Any(g => g[0] == plug && g[1] == 0)) holding = false;
            return holding ? [[plug, 7, (float)Math.Min(t, 1) * 255, 0, 50, 0, 0, 0, 1]] : [];
        });
        Assert.False(holding);
        Assert.Equal(new Vector3(300, 0, 84), Vector3.Round(w.Off("plug")));
    }

    [Theory, InlineData("1", 300, -200, 200), InlineData("1", 60, 58, 62), InlineData("0", 60, 62, 110)]
    public void SpringsPullAndPush(string flags, int from, int least, int most)
    {
        var l = Map(Prop("ball", $"{from} 0 16") + $$"""
            { "classname" "info_target" "targetname" "anchor" "origin" "0 0 16" }
            { "classname" "phys_spring" "attach1" "anchor" "attach2" "ball" "origin" "0 0 16" "springaxis" "{{from}} 0 16" "length" "100" "constant" "900" "damping" "2" "spawnflags" "{{flags}}" }
            """);
        Assert.InRange(from + new Watch(l).Run(3).Off("ball").X, least, most);
    }

    /// <summary>phys_lengthconstraint: the chains of d1_trainstation_02's swings.</summary>
    [Fact]
    public void SwingsHangOnTheirChains()
    {
        var l = Map(Prop("seat", "100 0 200") + """
            { "classname" "phys_lengthconstraint" "attach2" "seat" "origin" "0 0 300" "attachpoint" "100 0 200" }
            """);
        var w = new Watch(l);
        var lowest = 1000f;
        for (var i = 0; i < 40; i++)
        {
            var at = new Vector3(100, 0, 200) + w.Run(0.1).Off("seat");
            Assert.InRange(Vector3.Distance(at, new(0, 0, 300)), 60, 147);
            lowest = MathF.Min(lowest, at.Z);
        }
        Assert.InRange(lowest, 150, 175); // swung down, and not to the floor
    }

    /// <summary>logic_collision_pair: d1_trainstation_02's seesaw and what it stands on.</summary>
    [Fact]
    public void PairsGoThroughEachOther()
    {
        float Falls(string more, string? input = null)
        {
            var l = Map(Prop("high", "0 0 60") + Prop("low", "0 0 16", 8) + more);
            if (input is not null) l.World.Input("pair", input);
            return new Watch(l).Run(2).Off("high").Z;
        }
        const string Pair = """{ "classname" "logic_collision_pair" "targetname" "pair" "attach1" "high" "attach2" "low" "startdisabled" "1" }""";
        Assert.InRange(Falls(""), -20, -8);
        Assert.InRange(Falls(Pair), -48, -40);
        Assert.InRange(Falls(Pair, "EnableCollisions"), -20, -8);
    }

    /// <summary>INFRA's reserve: two empty slots that share one place. Each takes one fuse out of the hand and shows its own.</summary>
    [Fact]
    public void FusesGoIntoTheirSlotsOneByOne()
    {
        var zone = """ "model" "*1" "spawnflags" "8" "filtername" "only" "origin" "0 0 100" "classname" "trigger_remove" """;
        var l = Map(Prop("fuse1", "300 0 16") + Prop("fuse2", "300 100 16") + Prop("other", "300 200 16") + $$"""
            { "classname" "filter_activator_name" "targetname" "only" "filtername" "fuse*" }
            { "targetname" "t1" {{zone}} "OnStartTouch" "a,Enable,,0,-1" "OnStartTouch" "t1,Disable,,0.01,-1" "OnStartTouch" "t2,Enable,,0.01,-1" }
            { "targetname" "t2" "StartDisabled" "1" {{zone}} "OnStartTouch" "b,Enable,,0,-1" }
            { "classname" "prop_dynamic" "targetname" "a" "StartDisabled" "1" }
            { "classname" "prop_dynamic" "targetname" "b" "StartDisabled" "1" }
            """);
        var w = new Watch(l);
        bool Shown(string name) => l.World.Find(name)!.Logic!.State["visible"] == "True";
        bool Gone(string name) => w.All.SelectMany(o => o.Grabs).Any(g => g[0] == Index(name) && g[1] == 0);
        var numbers = new[] { "fuse1", "fuse2", "other" }.ToDictionary(n => n, n => l.World.Find(n)!.Source!.Index);
        int Index(string name) => numbers[name];
        void Carry(string name) => w.Run(0.5, held: t => [[Index(name), 7, 300 - (float)t * 600, 0, 96, 0, 0, 0, 1]]);

        w.Run(0.5);
        Carry("other");
        Assert.False(Gone("other")); // only fuses fit
        w.Run(1);
        Carry("fuse1");
        w.Run(0.2);
        Assert.True(Gone("fuse1"));
        Assert.True(Shown("a"));
        Assert.False(Shown("b")); // one fuse doesn't fill both
        Carry("fuse2");
        w.Run(0.2);
        Assert.True(Gone("fuse2"));
        Assert.True(Shown("b"));
    }

    [Fact]
    public void ThingsFallStackAndComeToRest()
    {
        var w = new Watch(Map(Prop("low", "0 0 60") + Prop("high", "4 0 120") + Prop("asleep", "300 0 90", 1) + Prop("bolted", "-300 0 90", 8))).Run(4);
        Assert.InRange(w.Off("low").Z, -45, -43);   // its middle ends 16 above the floor
        Assert.InRange(w.Off("high").Z, -73, -71);
        Assert.Equal(Vector3.Zero, w.Off("asleep")); // until something touches it, as in the engine
        Assert.Equal(Vector3.Zero, w.Off("bolted"));
        Assert.Equal(0, w.Run(2).Moves); // nothing to send while they lie there
    }

    [Theory]
    [InlineData(20, 0, true)]
    [InlineData(400, 0, false)] // too heavy
    [InlineData(20, 4, false)]  // rubbish; people step over it
    public void PeoplePushWhatTheyCould(float mass, int flags, bool gives)
    {
        var w = new Watch(Map(Prop("crate", "0 0 16.2", flags), mass)).Run(1);
        w.Run(1, t => [[7, (float)(-90 + 100 * t), 0, 0]]);
        if (gives) Assert.InRange(w.Off("crate").X, 42, 52); // 18 + 16 ahead of them
         else Assert.InRange(w.Off("crate").Length(), 0, 1);
    }

    [Fact]
    public void HeldThingsFollowTheHandAndCanBeThrown()
    {
        var l = Map(Prop("crate", "0 0 16.2", 256, "\"OnPhysGunPickup\" \"up,Kill,,0,-1\" \"OnPhysGunDrop\" \"down,Kill,,0,-1\"") + Prop("other", "100 0 16.2")
            + """{ "classname" "info_target" "targetname" "up" }""" + "\n" + """{ "classname" "info_target" "targetname" "down" }""");
        var crate = l.World.Find("crate")!.Source!.Index;
        Assert.Contains(l.Describe().Grabs, g => g[0] == crate && g[1] == 1);
        var w = new Watch(l).Run(1);
        var before = w.Off("crate");
        float[] Hand(double t) => [crate, 7, (float)(100 * t), 0, 80, 0, 0, 0, 1];
        w.Run(1, t => [[7, -60, 0, 0]], t => [Hand(t)]);
        Assert.Equal(before, w.Off("crate")); // the hand has it; nothing is sent
        Assert.Null(l.World.Find("up"));
        Assert.NotNull(l.World.Find("down"));
        w.Run(0.2, t => [[7, -60, 0, 0]]);
        Assert.Null(l.World.Find("down"));
        Assert.InRange(w.Off("crate").X, 112, 125); // still flying on at 100 units/s
        w.Run(3);
        Assert.Equal(0, w.Run(1).Moves);
    }

    [Fact]
    public void SomethingLetGoInsideItsHolderIsNotShotAway()
    {
        var l = Map(Prop("crate", "0 0 16.2"));
        var crate = l.World.Find("crate")!.Source!.Index;
        var w = new Watch(l).Run(0.5).Run(0.5, t => [[7, 0, 0, 0]], t => [[crate, 7, 5, 0, 40, 0, 0, 0, 1]]);
        w.Run(2, t => [[7, 0, 0, 0]]);
        Assert.InRange(new Vector2(w.Off("crate").X, w.Off("crate").Y).Length(), 0, 12);
        // Once they step out it's solid for them again.
        w.Run(1, t => [[7, (float)(-100 * t), 0, 0]]);
        w.Run(1.2, t => [[7, (float)(-100 + 100 * t), 0, 0]]);
        Assert.InRange(w.Off("crate").X, 45, 90);
    }

    [Fact]
    public void MotionCanBeSwitchedOnAndByPickingUp()
    {
        var l = Map(Prop("a", "0 0 90", 8) + Prop("b", "200 0 90", 8 + 64) + """{ "classname" "logic_timer" "RefireTime" "1" "OnTimer" "a,EnableMotion,,0,1" }""");
        int a = l.World.Find("a")!.Source!.Index, b = l.World.Find("b")!.Source!.Index;
        Assert.Equal(["0", "1"], l.Describe().Grabs.OrderBy(g => g[0]).Select(g => $"{g[1]}"));
        var w = new Watch(l).Run(0.5);
        Assert.Equal(Vector3.Zero, w.Off("a"));
        w.Run(2);
        Assert.InRange(w.Off("a").Z, -75, -73);
        Assert.Equal([a, 1], Assert.Single(w.All.SelectMany(o => o.Grabs)));
        Assert.Equal(Vector3.Zero, w.Off("b"));
        w.Run(0.2, held: _ => [[b, 7, 200, 0, 95, 0, 0, 0, 1]]).Run(2);
        Assert.InRange(w.Off("b").Z, -75, -73);
    }

    /// <summary>ep2_outland_01's boulders above the tunnel: the report says whether they fell.</summary>
    [Fact]
    public void WhatTheMapLetsGoIsReported()
    {
        var l = Map(Prop("rock", "0 0 300", 8) + Prop("other", "200 0 90", 8));
        var w = new Watch(l).Run(1);
        Assert.Empty(w.All.SelectMany(o => o.Log));
        l.World.Input("rock", "EnableMotion");
        w.Run(20);
        var line = Assert.Single(w.All.SelectMany(o => o.Log));
        Assert.Contains("'rock' was let go at 0 0 300 and lies at", line);
    }

    /// <summary>d1_trainstation_01's soda machine: every press brings another can, as long as the first ones are still there.</summary>
    [Fact]
    public void TemplatesGiveMoreThanOne()
    {
        var l = Map(Prop("can", "0 0 60") + """{ "classname" "point_template" "targetname" "cans" "Template01" "can" }""" + "\n" + """{ "classname" "logic_timer" "RefireTime" "1.5" "OnTimer" "cans,ForceSpawn,,0,3" }""");
        var original = l.Data.Lump().Entities.Single(e => e.TargetName == "can").Index;
        var w = new Watch(l).Run(8);
        var copies = w.All.SelectMany(o => o.Copies).ToList();
        Assert.Equal([original, original], copies.Select(c => c[1]));
        int[] all = [original, .. copies.Select(c => c[0])];
        Assert.Equal(3, all.Distinct().Count());
        Assert.DoesNotContain(copies, c => c[0] < l.Data.Lump().Entities.Count);
        // They fell onto each other instead of being in one place, and each can be picked up.
        Assert.Equal(3, all.Select(e => MathF.Round(w.At[e].T.Z / 16)).Distinct().Count());
        foreach (var e in all) Assert.Equal(1, w.All.SelectMany(o => o.Grabs).Last(g => g[0] == e)[1]);
        // One that is taken away makes room: no third copy, and it starts from the top again.
        l.World.Remove(l.World.Entities.Single(e => !e.Removed && e.Source?.Index == all[1]));
        w.Run(0.5);
        l.World.Logic<SourcePack.Base.PointTemplateLogic>("cans")!.CreateInstance();
        w.Run(0.1);
        Assert.Equal(2, w.All.SelectMany(o => o.Copies).Count());
        Assert.InRange(w.At[all[1]].T.Z, -10, 10); // it was lying at -12 or lower
    }

    const string Turnstile = """{ "classname" "func_physbox" "targetname" "stile" "model" "*1" "origin" "500 500 44" }""" + "\n" + """{ "classname" "phys_hinge" "origin" "500 500 44" "hingeaxis" "500 500 10" "attach1" "stile" }""" + "\n";

    /// <summary>Someone who is stopped by what they walk into, as Resonite does it, gets through between two rails that leave only the way through the arms.</summary>
    [Theory]
    [InlineData(28)]
    [InlineData(-28)]
    [InlineData(12)]
    [InlineData(-3)] // nearly straight at the post: the arm that points at them has to give way
    public void TurnstilesLetPeopleThrough(float beside)
    {
        var l = Map(Turnstile, 20);
        var w = new Watch(l);
        var at = new Vector2(500 + beside, 420);
        for (var i = 0; i < 60 * 15 && at.Y < 580; i++)
        {
            w.Run(1 / 60.0, _ => [[7, at.X, at.Y, 0]]);
            at.Y += 90 / 60f;
            // Their own size is 16; the arms are 2 thick and 40 long. What touches them pushes them out of the way, as Resonite does with people.
            var yaw = 2 * MathF.Atan2(w.Turn("stile").Z, w.Turn("stile").W);
            for (var k = 0; k < 16; k++)
            {
                var (sin, cos) = MathF.SinCos(yaw + k * MathF.PI / 2);
                var arm = new Vector2(cos, sin);
                var off = at - new Vector2(500);
                off -= arm * Math.Clamp(Vector2.Dot(off, arm), 0, 40);
                if (off.Length() < 17) at += Vector2.Normalize(off) * (17 - off.Length());
                at.X = Math.Clamp(at.X, 450, 550); // rails
            }
            Assert.InRange(w.Off("stile").Length(), 0, 0.1f); // whoever leans on it, it stays on its post
        }
        Assert.True(at.Y >= 580, $"stuck at {at} {string.Join(" ", w.All.Select(o => o.Moves.FirstOrDefault()).Where(m => m is not null).Select(m => $"{2 * MathF.Atan2(m!.R[2], m.R[3]) * 57.3f:0}/{m.R[0]:0.00}").Where((_, i) => i % 6 == 0).Take(60))}");
        w.Run(8);
        Assert.Equal(0, w.Run(1).Moves);
    }

    [Fact]
    public void LiftsCarryThingsAndDoorsPushThem()
    {
        var l = Map(Prop("crate", "0 0 32.2") + """{ "classname" "func_movelinear" "model" "*1" "origin" "0 0 16" "movedir" "-90 0 0" "movedistance" "100" "speed" "50" "targetname" "lift" }""" + "\n"
            + """{ "classname" "logic_timer" "RefireTime" "1" "OnTimer" "lift,Open,,0,1" }""");
        var w = new Watch(l).Run(5);
        Assert.InRange(w.Off("lift").Z, 99, 101);
        Assert.InRange(w.Off("crate").Z, 98, 101);
    }

    [Theory]
    [InlineData(8, true)]
    [InlineData(1, false)]
    public void TriggersFeelThings(int flags, bool feels)
    {
        // The brush model spans x 100-110, y 0-64, z 0-128.
        var l = Map(Prop("crate", "105 32 200") + $$"""{ "classname" "trigger_multiple" "model" "*1" "spawnflags" "{{flags}}" "OnStartTouch" "gone,Kill,,0,-1" }""" + "\n" + """{ "classname" "info_target" "targetname" "gone" }""");
        new Watch(l).Run(2);
        Assert.Equal(feels, l.World.Find("gone") is null);
    }

    [Fact]
    public void ThingsHangOnBallJoints()
    {
        var w = new Watch(Map(Prop("load", "60 0 200") + """{ "classname" "phys_ballsocket" "origin" "0 0 300" "attach1" "load" }""")).Run(20);
        var from = new Vector3(60, 0, 200) + w.Off("load") - new Vector3(0, 0, 300);
        Assert.Equal(new Vector3(60, 0, -100).Length(), from.Length(), 2f);
        // Held in ways that aren't simulated: stays.
        w = new Watch(Map(Prop("load", "60 0 200") + """{ "classname" "phys_slideconstraint" "origin" "0 0 300" "attach1" "load" }""")).Run(2);
        Assert.Equal(Vector3.Zero, w.Off("load"));
    }

    /// <summary>
    /// d1_canals_01a's mud bridge: boards with their motion off, each on a constraint that the map breaks a moment after it frees them. The joint was solved between two things that can't move,
    /// and the numbers that made brought the whole process down (found by replaying the map, 2027-01-01).
    /// </summary>
    [Theory, InlineData("phys_hinge"), InlineData("phys_ballsocket"), InlineData("phys_constraint"), InlineData("phys_lengthconstraint")]
    public void ABrokenConstraintLetsGo(string kind)
    {
        var l = Map(Prop("load", "60 0 400", 8, "\"OnMotionEnabled\" \"tie,Break,,1,-1\"")
            + $$"""{ "classname" "{{kind}}" "targetname" "tie" "origin" "0 0 400" "attachpoint" "60 0 400" "hingeaxis" "0 10 400" "attach1" "load" "OnBreak" "broke,Add,1,0,-1" }""" + """{ "classname" "math_counter" "targetname" "broke" }""");
        var w = new Watch(l).Run(2);
        Assert.Equal(Vector3.Zero, w.Off("load"));
        l.World.Input("load", "EnableMotion");
        w.Run(0.9);
        var held = new Vector3(60, 0, 0) + w.Off("load");
        Assert.InRange(held.Length(), 55, kind == "phys_lengthconstraint" ? 135 : 65); // swings, or stays where it is; a chain is tied to the load 60 units beside its middle
        w.Run(4);
        Assert.InRange(w.Off("load").Z, -400, -350); // on the floor
        Assert.Equal("1", l.World.Find("broke")!.Logic!.State["value"]);
    }

    [Fact]
    public void WhatFallsOutOfTheWorldIsReportedOnce()
    {
        var w = new Watch(Map(Prop("crate", "3000 0 60"))).Run(8);
        Assert.Contains("fell out of the world", Assert.Single(w.All.SelectMany(o => o.Log)));
        Assert.Single(w.All.SelectMany(o => o.Hide));
    }

    [Fact]
    public void TheConverterWritesShapesOnlyForMapsWithLooseThings()
    {
        Solids? Of(string entities, bool phy = true)
        {
            var files = new Dictionary<string, byte[]>(SyntheticModel.Files("models/synth/quad", 1)) { ["maps/a.bsp"] = MapWorldTests.World(MapWorldTests.Worldspawn + entities) };
            if (phy) files["models/synth/quad.phy"] = [.. MapWorldTests.Phy(1, false, new Vector3(0, 0, 0)), .. "solid {\n\"index\" \"0\"\n\"mass\" \"12.5\"\n}\n\0"u8];
            using var fs = ModelTests.MountMemory(files);
            var e = new GltfExporter(fs, new() { Collision = true, EntityNodes = true, Physics = true });
            e.AddMap("maps/a.bsp");
            return e.Solids;
        }
        const string Quad = """{ "classname" "prop_physics" "model" "models/synth/quad.mdl" "origin" "300 200 40" }""" + "\n";
        var s = Of(Quad)!;
        Assert.Equal((0, 12.5f), (s.Entities[1], s.Shapes[0].Mass));
        Assert.Equal(4, Assert.Single(s.Shapes[0].Hulls).Length);
        Assert.Contains(s.World, h => h.Length == 8 && h.Contains(new(64, 64, 0)));
        Assert.Null(Of(Quad, false)); // no .phy, no physics
        Assert.Null(Of("""{ "classname" "prop_dynamic" "model" "models/synth/quad.mdl" "origin" "300 200 40" }"""));
    }

    /// <summary>The station's green bins are static props; named in the settings, they become loose ones, and only they.</summary>
    [Fact]
    public void ChosenStaticPropsComeLoose()
    {
        var files = new Dictionary<string, byte[]>(SyntheticModel.Files("models/synth/quad", 1))
        {
            ["models/synth/quad.phy"] = MapWorldTests.Phy(1, false, new Vector3(0, 0, 0)),
            ["maps/a.bsp"] = MapWorldTests.WithStaticProps(MapWorldTests.Worldspawn, (new(300, 200, 40), new(0, 90, 0), 6), (new(400, 200, 40), default, 0)),
        };
        using var fs = ModelTests.MountMemory(files);
        (GltfExporter, EntityLump) Of(params string[] names)
        {
            var e = new GltfExporter(fs, new() { Collision = true, EntityNodes = true, Physics = true, LooseStatics = names });
            e.AddMap("maps/a.bsp");
            return (e, LooseStatics.Load(fs, "maps/a.bsp", names)!);
        }
        var (none, plain) = Of("chair");
        Assert.Null(none.Solids);
        foreach (var name in new[] { "Quad", "qu*" })
        {
            var (some, lump) = Of(name);
            Assert.Equal(plain.Entities.Count + 1, lump.Entities.Count); // not the one without collision
            var bin = lump.Entities[^1];
            Assert.Equal(("prop_physics", "300 200 40", "0 90 0"), (bin.ClassName, bin.Get("origin"), bin.Get("angles")));
            Assert.Equal([bin.Index], some.Solids!.Entities.Keys);
            Assert.DoesNotContain(some.Solids.World, h => h.Length == 4); // it isn't a wall any more
            var l = new MapLogic(MapLogicData.Create(BspFile.Load(fs, "maps/a.bsp")!, lump, ["hl2"], _ => null).With(some));
            Assert.Equal([bin.Index, 1], Assert.Single(l.Describe().Grabs));
        }
    }

    const string Impact = """{ "classname" "env_physimpact" "targetname" "hit" "origin" "-60 0 20" "magnitude" "MAG" "spawnflags" "1" "directionentityname" "crate" }""" + "\n"
        + """{ "classname" "logic_timer" "RefireTime" "1" "OnTimer" "hit,Impact,,0,1" }""" + "\n";

    [Theory]
    [InlineData("2000", 100)]
    [InlineData("0.001", 0)]
    public void ImpactsKnockThings(string magnitude, float speed)
    {
        var w = new Watch(Map(Prop("crate", "0 0 16.2", 5) + Impact.Replace("MAG", magnitude))).Run(1.1);
        Assert.Contains(w.All.SelectMany(o => o.Log), x => x.Contains("env_physimpact") && x.Contains("pushes #") && x.Contains("20 kg"));
        var x = w.Off("crate").X;
        if (speed > 0) Assert.InRange(x, 3, speed * 0.12f); else Assert.InRange(x, -0.5f, 0.5f);
    }

    [Fact]
    public void ExplosionsPushOnlyWhatTheyMean()
    {
        var w = new Watch(Map(Prop("near", "60 0 16.2") + Prop("other", "-60 0 16.2") + Prop("far", "900 0 16.2") + """{ "classname" "env_physexplosion" "targetname" "boom" "origin" "0 0 10" "magnitude" "50" "radius" "200" "targetentityname" "near" }""" + "\n"
            + """{ "classname" "logic_timer" "RefireTime" "1" "OnTimer" "boom,Explode,,0,1" }""")).Run(1.5);
        Assert.True(w.Off("near").X > 20, $"{w.Off("near")}");
        Assert.InRange(w.Off("other").Length(), 0, 1);
        Assert.InRange(w.Off("far").Length(), 0, 1);
    }

    [Fact]
    public void FilteredClipsStopOnlyTheirThing()
    {
        // The slab, 8 thick with its top at the entity's origin, hangs in the air for the can only.
        var w = new Watch(Map(Prop("can", "20 0 200") + Prop("box", "-20 0 200") + """{ "classname" "filter_activator_name" "targetname" "only" "filtername" "can" }""" + "\n"
            + """{ "classname" "func_clip_vphysics" "model" "*1" "origin" "0 0 100" "filtername" "only" }""")).Run(3);
        Assert.InRange(w.Off("can").Z, -86, -82);
        Assert.InRange(w.Off("box").Z, -200, -182);
    }

    /// <summary>The can on the floor sets nothing off; once somebody has picked it up it counts.</summary>
    [Fact]
    public void RubbishCountsOnceItWasInAHand()
    {
        var l = Map(Prop("can", "105 32 16.2", 5) + """{ "classname" "trigger_once" "model" "*1" "spawnflags" "8" "OnTrigger" "gone,Kill,,0,-1" }""" + "\n" + """{ "classname" "info_target" "targetname" "gone" }""");
        var can = l.World.Find("can")!.Source!.Index;
        var w = new Watch(l).Run(1);
        Assert.NotNull(l.World.Find("gone"));
        w.Run(0.3, held: _ => [[can, 7, 105, 32, 60, 0, 0, 0, 1]]).Run(1);
        Assert.Null(l.World.Find("gone"));
    }

    /// <summary>How the cop's baton gets the can off the bin: the animation says when.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ScriptsPushAtTheMomentTheirAnimationSays(bool known)
    {
        const string Cop = "models/police.mdl";
        var data = MapWith(Prop("crate", "0 0 16.2", 5) + Impact.Replace("MAG", "2000").Split('\n')[0] + "\n"
            + $$"""{ "classname" "npc_metropolice" "targetname" "cop" "model" "{{Cop}}" "origin" "-300 0 0" }""" + "\n"
            + """{ "classname" "scripted_sequence" "m_iszEntity" "cop" "m_iszPlay" "itemhit" "m_fMoveTo" "0" "origin" "-300 0 0" "OnScriptEvent01" "hit,Impact,,0,-1" }""");
        var l = new MapLogic(data with { Lengths = [new(Cop, "itemhit", 2, false, [0, 0, 0, 0]) { Events = known ? [[0.5f, 1]] : [] }] });
        var w = new Watch(l);
        double? started = null, pushed = null;
        for (var t = 0.0; t < 6; t += 1 / 60.0)
        {
            foreach (var e in l.World.Entities) if (e.Logic is SourcePack.HalfLife2.ScriptedSequenceLogic && started is null && l.World.Find("cop")!.Logic is SourcePack.HalfLife2.CharacterLogic { Sequence: "itemhit" }) started = t;
            w.Run(1 / 60.0);
            if (pushed is null && w.All[^1].Log.Any(x => x.Contains("pushes"))) pushed = t;
        }
        Assert.Equal(known ? 0.5 : 1, pushed!.Value - started!.Value, 0.06);
    }

    /// <summary>A hatch like that of Portal's cube dropper: a lid that lies under a crate and swings away when the map plays "open".</summary>
    [Theory]
    [InlineData("SetAnimation", false)]
    [InlineData("Kill", false)]
    [InlineData(null, true)]
    public void ThingsLieOnAnAnimatedHatchUntilItOpens(string? input, bool stays)
    {
        static byte[] B(params float[] f) => MapLogicData.Bytes(f);
        var data = MapWith(Prop("crate", "0 0 140") + """{ "classname" "prop_dynamic" "targetname" "hatch" "model" "models/hatch.mdl" "origin" "0 0 100" }""" + "\n");
        int Index(string n) => data.Lump().Entities.First(e => e.TargetName == n).Index;
        var lid = new PhysicsData.Shape([B([.. Box(new(-40, -40, -4), new(40, 40, 0)).SelectMany(v => new[] { v.X, v.Y, v.Z })])], 5);
        var physics = data.Physics!;
        data = data with
        {
            Animated = new() { [Index("hatch")] = "set" },
            // A second later it's 200 units further on, turned on its edge.
            Clips = [new("set", "open", 1, false, [3], [B(0, 0, 0, 0, 1, 200, 0, 0)], [B(0, 0, 0, 0, 1, 1, 0, 0.7071f, 0, 0.7071f)])],
            Physics = physics with { Shapes = [.. physics.Shapes, lid], Entities = physics.Entities.Where(e => e.Key != Index("hatch")).ToDictionary(), Followers = [new(Index("hatch"), physics.Shapes.Length, 3, [0, 0, 0])] },
        };
        var l = new MapLogic(data);
        var w = new Watch(l).Run(3);
        Assert.InRange(140 + w.Off("crate").Z, 112, 120); // on the lid, 16 above it
        if (input is not null) l.World.Input("hatch", input, "open");
        w.Run(4);
        Assert.Equal(stays, 140 + w.Off("crate").Z > 100);
    }

    /// <summary>The engine moves a model's solid parts with its bones; here with Portal's own map and models.</summary>
    [Fact]
    public void PortalsCubeWaitsOnTheHatchOfItsDropper()
    {
        var file = Path.Combine(Environment.GetEnvironmentVariable("SOURCE_GAMES_DIR") ?? (OperatingSystem.IsWindows() ? @"E:\SteamLibrary\steamapps\common" : "/mnt/steamdrive/SteamLibrary/steamapps/common"), "Portal", "portal", "maps", "testchmb_a_00.bsp");
        if (!File.Exists(file)) return;
        var cache = Path.Combine(Path.GetTempPath(), $"rst-{Guid.NewGuid():N}");
        try
        {
            var item = Assert.Single(DropImporter.Convert(file, new() { CacheDirectory = cache, MaxTextureSize = 64 }).Items);
            var l = new MapLogic(System.Text.Json.JsonSerializer.Deserialize<MapLogicData>(File.ReadAllText(item.File + ".logic.json"))!);
            var places = new Dictionary<int, float>();
            void Run(double seconds) { for (var t = 0.0; t < seconds; t += 0.05) foreach (var m in l.Step(new(0.05, [[7, -3900, 1100, 0]], [])).Moves) places[m.E] = m.T[2]; }
            Run(5);
            // The map's own cube starts at 676, its copies are told from there; the hatch is at 276.
            bool OnTheHatch() => places.Any(p => l.World.Entities.Any(e => e.Name == "box" && !e.Removed && e.Source?.Index == p.Key) && 676.2f + p.Value is > 276 and < 320);
            Assert.True(OnTheHatch());
            var waiting = places.Where(p => 676.2f + p.Value is > 276 and < 320).Select(p => p.Key).ToList();
            l.World.Input("logic_drop_box", "Trigger");
            Run(4);
            Assert.Contains(waiting, k => 676.2f + places[k] < 200); // down
            Assert.True(OnTheHatch());                             // and the next one waits
        }
        finally { if (Directory.Exists(cache)) Directory.Delete(cache, true); }
    }

    /// <summary>A wall at x = 100, with a box (16 to each side) in a hand that goes into it.</summary>
    [Theory]
    [InlineData(110, 8)]   // just into it
    [InlineData(160, 8)]   // through it
    [InlineData(160, 2)]   // through a thin pane
    [InlineData(160, 8, 0.1)] // with one jerk
    public void WhatIsHeldStopsAtAWall(float to, float thick, double within = 1)
    {
        var l = Map(Prop("crate", "0 0 60"), 20, Box(new(100, -400, 0), new(100 + thick, 400, 300)));
        var crate = l.World.Find("crate")!.Source!.Index;
        float[][] In(double t, float y = 0) => [[crate, 7, (float)Math.Min(t / within, 1) * to, y, 60, 0, 0, 0, 1]];
        float[][] me = [[7, 0, -60, 0]];
        var w = new Watch(l).Run(2, _ => me, t => In(t));
        float[] Last() => w.All.Last(o => o.Holds.Count > 0).Holds[0];
        Assert.InRange(Last()[1], 82, 85);
        Assert.Equal(0, Last()[8]);
        Assert.InRange(Last()[3], 58, 62); // it doesn't sink
        // It slides along.
        w.Run(1, _ => me, t => In(9, (float)Math.Min(t / 0.8, 1) * 100));
        Assert.InRange(Last()[1], 82, 85);
        Assert.InRange(Last()[2], 95, 105);
        // Back with the hand it's in the hand.
        w.Run(0.5, _ => me, _ => [[crate, 7, 40, 100, 60, 0, 0, 0, 1]]);
        Assert.Equal([40, 100, 60, 1], new[] { Last()[1], Last()[2], Last()[3], Last()[8] });
        // Let go at the wall it falls on this side.
        w.Run(0.5, _ => me, _ => In(9)).Run(2, _ => me);
        Assert.InRange(w.Off("crate").X, 60, 86);
        Assert.InRange(60 + w.Off("crate").Z, 14, 18);
    }

    [Fact]
    public void WhatIsHeldFollowsAroundACornerOrIsDropped()
    {
        var l = Map(Prop("crate", "0 0 60"), 20, Box(new(100, -400, 0), new(108, 400, 300)));
        var crate = l.World.Find("crate")!.Source!.Index;
        float[][] beyond = [[crate, 7, 220, 0, 60, 0, 0, 0, 1]];
        var w = new Watch(l).Run(0.2, _ => [[7, 0, -60, 0]], _ => [[crate, 7, 0, 0, 60, 0, 0, 0, 1]]);
        // Whoever holds it walked around the wall: nothing is in between any more.
        w.Run(0.6, _ => [[7, 220, -60, 0]], _ => beyond);
        Assert.Equal(1, w.All[^1].Holds[0][8]);
        // With the wall in between it's dropped after a while, and can be picked up again.
        w.Run(0.5, _ => [[7, 300, -60, 0]], _ => [[crate, 7, 20, 0, 60, 0, 0, 0, 1]]);
        Assert.DoesNotContain(w.All, o => o.Grabs.Any(g => g[1] == 0));
        w.Run(1.5, _ => [[7, 300, -60, 0]], _ => [[crate, 7, 20, 0, 60, 0, 0, 0, 1]]);
        var drops = w.All.SelectMany(o => o.Grabs).Where(g => g[0] == crate).ToList();
        Assert.Contains(drops, g => g[1] == 0);
        Assert.Equal(1, drops[^1][1]);
    }

    /// <summary>Carried freely it's where the hand is, without a lag and without a word to the other players.</summary>
    [Fact]
    public void WhatIsHeldKeepsUpWithTheHand()
    {
        var l = Map(Prop("crate", "0 0 60"));
        var crate = l.World.Find("crate")!.Source!.Index;
        var w = new Watch(l).Run(2, held: t => [[crate, 7, 200 * MathF.Sin((float)t * 3), 200 * MathF.Cos((float)t * 3), 90, 0, 0, MathF.Sin((float)t), MathF.Cos((float)t)]], dt: 1 / 90.0);
        Assert.All(w.All.Skip(60), o => Assert.Equal(1, o.Holds[0][8]));
        Assert.DoesNotContain(w.All, o => o.Moves.Any(m => m.E == crate));
    }

    /// <summary>Portal's own first chamber: a wall stops the cube in a hand, an open portal in the same wall doesn't.</summary>
    [Fact]
    public void AHeldCubeGoesIntoAPortalButNotIntoTheWall()
    {
        var file = Path.Combine(Environment.GetEnvironmentVariable("SOURCE_GAMES_DIR") ?? (OperatingSystem.IsWindows() ? @"E:\SteamLibrary\steamapps\common" : "/mnt/steamdrive/SteamLibrary/steamapps/common"), "Portal", "portal", "maps", "testchmb_a_00.bsp");
        if (!File.Exists(file)) return;
        var cache = Path.Combine(Path.GetTempPath(), $"rst-{Guid.NewGuid():N}");
        try
        {
            var item = Assert.Single(DropImporter.Convert(file, new() { CacheDirectory = cache, MaxTextureSize = 64 }).Items);
            var l = new MapLogic(System.Text.Json.JsonSerializer.Deserialize<MapLogicData>(File.ReadAllText(item.File + ".logic.json"))!);
            float[][] me = [[7, -1088, -540, 576]];
            var log = new List<string>();
            var cube = 0;
            float[] at = [];
            void Run(double seconds, Func<double, Vector3>? hand)
            {
                for (var t = 0.0; t < seconds; t += 1 / 60.0)
                {
                    var o = l.Step(new(1 / 60.0, me, []) { Held = hand?.Invoke(t) is { } h ? [[cube, 7, h.X, h.Y, h.Z, 0, 0, 0, 1]] : [] });
                    log.AddRange(o.Log);
                    if (o.Holds.FirstOrDefault(x => x[0] == cube) is { } held) at = held;
                }
            }
            Run(3, null);
            cube = l.World.Entities.First(e => e.Name == "box" && !e.Removed && e.Source is not null).Source!.Index;
            foreach (var n in new[] { "portal_red_1", "portal_blue_1" }) l.World.Input(n, "SetActivatedState", "1");
            // The portal is at -1088 -632 628 and looks along +y; its frame is 40 to each side.
            Vector3 Into(float x, double t) => new(x, -560 - (float)Math.Min(t, 1) * 110, 610);
            Run(2, t => Into(-980, t));
            Assert.InRange(at[2], -621, -619); // the wall is at -640 there, the cube 20 to each side
            Assert.Equal(0, at[8]);
            Run(1, _ => new(-1088, -560, 610));
            Assert.Equal(1, at[8]);
            Run(1.2, t => Into(-1088, t));
            Assert.Equal((1, -670), (at[8], at[2]));
            Run(1, null);
            Assert.Contains(log, x => x.Contains("was put through") && x.Contains("portal_red_1"));
        }
        finally { if (Directory.Exists(cache)) Directory.Delete(cache, true); }
    }

    /// <summary>Owner, 2027-01-01: "standing on the button somtimes fails to trigger it". The sensor of Portal's button ends 1 unit above what people stand on.</summary>
    [Fact]
    public void StandingAnywhereOnPortalsButtonPressesIt()
    {
        var file = Path.Combine(Environment.GetEnvironmentVariable("SOURCE_GAMES_DIR") ?? (OperatingSystem.IsWindows() ? @"E:\SteamLibrary\steamapps\common" : "/mnt/steamdrive/SteamLibrary/steamapps/common"), "Portal", "portal", "maps", "testchmb_a_00.bsp");
        if (!File.Exists(file)) return;
        var cache = Path.Combine(Path.GetTempPath(), $"rst-{Guid.NewGuid():N}");
        try
        {
            var item = Assert.Single(DropImporter.Convert(file, new() { CacheDirectory = cache, MaxTextureSize = 64 }).Items);
            var l = new MapLogic(System.Text.Json.JsonSerializer.Deserialize<MapLogicData>(File.ReadAllText(item.File + ".logic.json"))!);
            var door = l.World.Find("floor_button_door_a00")!.Source!.Index;
            var down = 0f;
            void Run(Vector3 feet) { for (var t = 0.0; t < 3; t += 0.05) foreach (var m in l.Step(new(0.05, [[7, feet.X, feet.Y, feet.Z]], [])).Moves) if (m.E == door) down = m.T[2]; }
            var button = new Vector3(-511.9f, -928.8f, 137.56f + 13.64f); // its top
            Vector3 beside = button with { X = button.X - 80, Z = 128 };
            foreach (var (x, y, up) in new[] { (0, 0, 0f), (30, 0, 0.3f), (-30, 10, 0.3f), (0, 32, 1.2f), (20, -25, 1.2f) })
            {
                Run(beside);
                Assert.Equal(0, down, 0.1f);
                Run(button + new Vector3(x, y, up));
                Assert.True(down < -5, $"{x} {y} {up}: {down}");
                // A bump from stepping up doesn't let it go (his log: 154, a tenth of a second after the first touch).
                for (var t = 0; t < 3; t++) foreach (var m in l.Step(new(0.05, [[7, button.X + x, button.Y + y, 154]], [])).Moves) if (m.E == door) Assert.True(m.T[2] < -5);
                // It sinks under them, and they with it: still pressed.
                Run(button + new Vector3(x, y, up + down));
                Assert.True(down < -5, $"{x} {y} {up}, sunk: {down}");
            }
        }
        finally { if (Directory.Exists(cache)) Directory.Delete(cache, true); }
    }
}
