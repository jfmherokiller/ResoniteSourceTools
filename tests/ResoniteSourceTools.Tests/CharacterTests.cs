using System.Runtime.InteropServices;
using System.Numerics;
using SharpGLTF.Schema2;
using SourceEntities;
using SourceFormats;
using SourceFormats.Models;
using SourceGltf;
using SourceImport;
using SourcePack.HalfLife2;
using SourcePacks.Logic;
using Xunit.Abstractions;

/// <summary>People and creatures: skinned export, scripted_sequence and walking.</summary>
public sealed class CharacterTests(ITestOutputHelper output)
{
    const string Someone = "\"classname\" \"generic_actor\" \"targetname\" \"joe\" \"model\" \"models/synth/quad.mdl\"";

    static MapLogic Logic(string entities, params MapLogicData.Length[] lengths)
    {
        var bsp = MapWorldTests.World(MapWorldTests.Worldspawn + entities);
        return new(MapLogicData.Create(BspFile.Read(new MemoryStream(bsp)), EntityLump.Read(new MemoryStream(bsp)), ["hl2"], _ => null) with { Lengths = lengths });
    }

    static MapLogicData.Length Length(string sequence, float seconds, bool loops, float x = 0, float turn = 0) => new("models/synth/quad.mdl", sequence, seconds, loops, [x, 0, 0, turn]);

    static CharacterLogic Joe(MapLogic l) => l.World.Entities.Select(e => e.Logic).OfType<CharacterLogic>().First();

    static List<MapLogic.Output> Run(MapLogic l, double seconds)
    {
        var all = new List<MapLogic.Output>();
        for (var t = 0.0; t < seconds - 1e-9; t += 0.02) all.Add(l.Step(new(0.02, [[1, -900, -900, 0]], [])));
        return all;
    }

    static void Near(Vector3 want, Vector3 got, float off = 0.5f) => Assert.True(Vector3.Distance(want, got) < off, $"expected {want}, got {got}");

    [Fact]
    public void WalksToTheMarkTurnsAndPlays()
    {
        var l = Logic($$"""
            { {{Someone}} "origin" "0 0 0" "angles" "0 90 0" }
            { "classname" "scripted_sequence" "targetname" "go" "m_iszEntity" "joe" "m_fMoveTo" "1" "origin" "200 0 0" "angles" "0 180 0" "m_iszPlay" "wave" "spawnflags" "0" "OnEndSequence" "lamp,Disable,,0,-1" }
            { "classname" "logic_auto" "OnMapSpawn" "go,BeginSequence,,1,-1" }
            { "classname" "func_brush" "targetname" "lamp" "model" "*1" }
            """, Length("act_walk", 1, true, 50), Length("wave", 2, false, 10, 90));
        var joe = Joe(l);
        Run(l, 3);
        Near(new(90, 0, 0), joe.Position, 3); // logic_auto takes 0.2 s; 50 units/s is the walk's own pace
        Assert.Equal(("ACT_WALK", 0f), (joe.Sequence, joe.Yaw));
        Assert.Empty(Run(l, 3.5).SelectMany(o => o.Hide));
        Assert.Equal(("wave", 180f), (joe.Sequence, joe.Yaw));
        Near(new(200, 0, 0), joe.Position);
        Assert.Equal([4], Run(l, 2).SelectMany(o => o.Hide));
        // The animation took them 10 units ahead and a quarter turn round.
        Near(new(190, 0, 0), joe.Position);
        Assert.Equal((CharacterLogic.Idle, 270f), (joe.Sequence, joe.Yaw));
    }

    [Fact]
    public void SitsAtOnceLoopsAndLetsTheNextScriptHaveThem()
    {
        var l = Logic($$"""
            { {{Someone}} "origin" "0 0 0" }
            { "classname" "scripted_sequence" "m_iszEntity" "joe" "m_fMoveTo" "4" "origin" "50 60 7" "angles" "0 90 0" "m_iszPlay" "sit" "m_bLoopActionSequence" "1" }
            { "classname" "scripted_sequence" "targetname" "up" "m_iszEntity" "joe" "m_fMoveTo" "0" "m_iszPlay" "stand" "m_iszPostIdle" "lean" "spawnflags" "256" }
            { "classname" "logic_auto" "OnMapSpawn" "up,BeginSequence,,5,-1" }
            """, Length("sit", 1, true), Length("stand", 2, false), Length("lean", 1, false));
        var joe = Joe(l);
        var moved = Run(l, 1.5).SelectMany(o => o.Moves).Last();
        Near(new(50, 60, 7), new(moved.T));
        Run(l, 3);
        Assert.Equal(("sit", 90f), (joe.Sequence, joe.Yaw));
        Run(l, 1);
        Assert.Equal("stand", joe.Sequence);
        Run(l, 4);
        var plays = joe.Plays;
        Run(l, 3);
        Assert.Equal("lean", joe.Sequence);
        Assert.True(joe.Plays > plays); // a post idle that isn't made to loop starts over
        Near(new(50, 60, 7), joe.Position);
    }

    [Fact]
    public void WaitsOnTheMarkUntilToldAndScriptsOfOneNameStartTogether()
    {
        var l = Logic($$"""
            { {{Someone}} "origin" "0 0 0" }
            { "classname" "npc_citizen" "targetname" "ann" "model" "models/synth/quad.mdl" "origin" "0 500 0" }
            { "classname" "scripted_sequence" "targetname" "duo" "m_iszEntity" "joe" "m_fMoveTo" "1" "origin" "80 0 0" "m_iszPlay" "talk" "m_iszIdle" "ready" }
            { "classname" "scripted_sequence" "targetname" "duo" "m_iszEntity" "ann" "m_fMoveTo" "1" "origin" "320 500 0" "m_iszPlay" "talk" "m_iszIdle" "ready" }
            { "classname" "logic_auto" "OnMapSpawn" "duo,MoveToPosition,,0,-1" "OnMapSpawn" "duo,BeginSequence,,2,-1" }
            """, Length("act_walk", 1, true, 80), Length("talk", 5, false));
        var joe = Joe(l);
        Run(l, 1.5);
        Assert.Equal("ready", joe.Sequence);
        Run(l, 2);
        Assert.Equal("ready", joe.Sequence); // the other one still walks
        var ann = l.World.Entities.Select(e => e.Logic).OfType<CharacterLogic>().Last();
        Run(l, 1);
        Assert.Equal(("talk", "talk"), (joe.Sequence, ann.Sequence));
    }

    /// <summary>No node graph and no nodes in the map either: the ways come from the floors.</summary>
    [Fact]
    public void MakesItsOwnWaysWhereAMapHasNone()
    {
        static byte[] Node(float x, float y, float d, int front, int back) => [.. new[] { x, y, 0, d }.SelectMany(BitConverter.GetBytes), .. new[] { front, back }.SelectMany(BitConverter.GetBytes)];
        // Solid where x is 500 to 700 and y < 1000; a table at x 900 to 1000, y < 1200; and an island nobody gets to.
        var data = OnFloors($$"""{ {{Someone}} "origin" "100 100 0" }""", (0, 0, 1500, 1500, 0), (900, 0, 1000, 1200, 30), (3000, 0, 3500, 500, 0)).Data
            with { Nodes = [.. Node(1, 0, 500, 1, -1), .. Node(1, 0, 700, -1, 2), .. Node(0, 1, 1000, -1, -2)] };
        Vector3 from = new(100, 100, 0), to = new(1300, 100, 0), island = new(3200, 200, 0);
        Assert.Equal([to], new MapLogic(data).World.Options.Route!(from, to)); // as it was: through the wall

        var made = MapLogic.MakeWays(data, [from]);
        var l = new MapLogic(data with { Ways = made });
        var way = l.World.Options.Route!(from, to);
        Assert.Equal(to, way[^1]);
        Assert.InRange(way.Count, 3, 8); // no zigzag from point to point
        var at = from;
        foreach (var p in way)
        {
            for (var i = 0; i <= 50; i++)
            {
                var q = Vector3.Lerp(at, p, i / 50f);
                Assert.False(q.X is > 500 and < 700 && q.Y < 1000, $"in the wall at {q}");
                Assert.False(q.X is > 900 and < 1000 && q.Y < 1200, $"in the table at {q}");
            }
            at = p;
        }
        Assert.True(l.World.Options.Reaches!(from, to));
        Assert.False(l.World.Options.Reaches!(from, island));
        Assert.DoesNotContain(MemoryMarshal.Cast<byte, Vector3>(made.Places).ToArray(), p => p.X > 2000);
        Assert.Empty(MapLogic.MakeWays(data with { Floors = [] }, [from]).Places);
    }

    [Fact]
    public void TakesTheNodesRoundAWallAndSetsOffTriggers()
    {
        // Solid where x > 500 and y < 1000: nodes: plane x = 500 → behind it nothing; in front plane y = 1000 → open / solid. Beyond x = 700 it's open again.
        static byte[] Node(float x, float y, float d, int front, int back) => [.. new[] { x, y, 0, d }.SelectMany(BitConverter.GetBytes), .. new[] { front, back }.SelectMany(BitConverter.GetBytes)];
        var bsp = MapWorldTests.World(MapWorldTests.Worldspawn + $$"""
            { {{Someone}} "origin" "0 900 0" }
            { "classname" "scripted_sequence" "m_iszEntity" "joe" "m_fMoveTo" "2" "origin" "1200 900 0" }
            { "classname" "info_node" "origin" "300 1100 0" }
            { "classname" "info_node" "origin" "900 1100 0" }
            { "classname" "info_node_air" "origin" "600 3000 0" }
            { "classname" "trigger_once" "model" "*1" "origin" "495 1070 0" "spawnflags" "2" "OnStartTouch" "lamp,Disable,,0,-1" }
            { "classname" "func_brush" "targetname" "lamp" "model" "*1" }
            """);
        var data = MapLogicData.Create(BspFile.Read(new MemoryStream(bsp)), EntityLump.Read(new MemoryStream(bsp)), ["hl2"], _ => null);
        var l = new MapLogic(data with { Nodes = [.. Node(1, 0, 500, 1, -1), .. Node(1, 0, 700, -1, 2), .. Node(0, 1, 1000, -1, -2)], Lengths = [Length("act_run", 1, true, 200)] });
        var joe = Joe(l);
        float highest = 0;
        var hidden = new List<int>();
        for (var i = 0; i < 100; i++) { hidden.AddRange(Run(l, 0.1).SelectMany(o => o.Hide)); highest = MathF.Max(highest, joe.Position.Y); }
        Assert.Equal(1100, highest, 5f);
        Near(new(1200, 900, 0), joe.Position);
        Assert.Contains(7, hidden);
    }

    static MapLogic OnFloors(string entities, params (float X0, float Y0, float X1, float Y1, float Z)[] floors)
    {
        var bsp = MapWorldTests.World(MapWorldTests.Worldspawn + entities);
        var data = MapLogicData.Create(BspFile.Read(new MemoryStream(bsp)), EntityLump.Read(new MemoryStream(bsp)), ["hl2"], _ => null);
        return new(data with
        {
            Nodes = [], Lengths = [Length("act_walk", 1, true, 200)],
            Floors = [.. floors.SelectMany(f => new[] { f.X0, f.Y0, f.Z, f.X1, f.Y0, f.Z, f.X1, f.Y1, f.Z, f.X0, f.Y0, f.Z, f.X1, f.Y1, f.Z, f.X0, f.Y1, f.Z }).SelectMany(BitConverter.GetBytes)],
        });
    }

    const string Guard = "\"classname\" \"npc_citizen\" \"targetname\" \"guard\" \"model\" \"models/synth/quad.mdl\" \"spawnflags\" \"2052\"";
    const string GuardMaker = """
        { "classname" "npc_template_maker" "targetname" "maker" "TemplateName" "guard" "StartDisabled" "1" "MaxNPCCount" "2" "MaxLiveChildren" "5" "origin" "300 40 0" "angles" "0 90 0" "OnSpawnNPC" "lamp,Disable,,0,-1" "OnAllSpawned" "lamp,Enable,,0.1,-1" }
        { "classname" "func_brush" "targetname" "lamp" "model" "*1" }
        """;

    /// <summary>bm_c1a0a's guard was invisible (owner, 2026-12-31): only a pattern stands in the map, and a maker or the last map brings the man.</summary>
    [Fact]
    public void PatternsAreNobodyUntilSomeoneIsMadeFromThem()
    {
        var l = Logic($$"""
            { {{Guard}} "origin" "0 0 0" }
            {{GuardMaker}}
            { "classname" "trigger_multiple" "model" "*1" "origin" "0 0 0" "spawnflags" "2" "OnStartTouch" "lamp,Kill,,0,-1" }
            """);
        Assert.Null(l.World.Find("guard"));
        Assert.Contains(1, Run(l, 1).SelectMany(o => o.Hide));
        Assert.NotNull(l.World.Find("lamp")); // he doesn't touch what he stands in
        l.World.Input("maker", "Spawn");
        var made = Run(l, 0.5);
        Assert.Contains(1, made.SelectMany(o => o.Show));
        Assert.Contains(3, made.SelectMany(o => o.Hide)); // OnSpawnNPC
        Near(new(300, 40, 0), new(made.SelectMany(o => o.Moves).Last(m => m.E == 1).T));
        Assert.Equal(90, ((CharacterLogic)l.World.Find("guard")!.Logic!).Yaw, 0.1f);
        l.World.Input("maker", "Spawn");
        Run(l, 0.5);
        Assert.Single(l.World.Find("guard", null, null)); // one body, one person
        l.World.Input("guard", "Kill");
        Assert.Contains(1, Run(l, 0.5).SelectMany(o => o.Hide));
        l.World.Input("maker", "Spawn");
        made = Run(l, 0.5);
        Assert.Contains(1, made.SelectMany(o => o.Show));
        Assert.Contains(3, made.SelectMany(o => o.Show)); // OnAllSpawned: that was the second and last
        l.World.Input("guard", "Kill");
        l.World.Input("maker", "Spawn", "", 0.1);
        Run(l, 0.5);
        Assert.Null(l.World.Find("guard"));
    }

    [Fact]
    public void PeopleWalkOverIntoTheNextMap()
    {
        var first = Logic("""
            { "classname" "npc_citizen" "targetname" "guard" "model" "models/synth/quad.mdl" "origin" "120 0 0" "angles" "0 45 0" }
            { "classname" "npc_citizen" "targetname" "distant" "model" "models/synth/quad.mdl" "origin" "9000 0 0" }
            { "classname" "info_landmark" "targetname" "mark" "origin" "100 0 0" }
            { "classname" "trigger_changelevel" "targetname" "exit" "spawnflags" "2" "map" "next" "landmark" "mark" }
            """);
        Run(first, 0.1);
        first.World.Input("exit", "ChangeLevel");
        var next = Run(first, 0.1).Select(o => o.Next).OfType<MapLogic.NextMap>().Single();
        Assert.Equal(["npc_citizen guard"], next.People.Keys);
        var bsp = MapWorldTests.World(MapWorldTests.Worldspawn + $$"""
            { {{Guard}} "origin" "0 0 0" }
            {{GuardMaker}}
            { "classname" "info_landmark" "targetname" "mark" "origin" "-500 0 0" }
            { "classname" "logic_auto" "OnNewGame" "maker,Spawn,,0,-1" }
            """);
        // Through JSON, as the mod hands it over.
        var inMod = System.Text.Json.JsonSerializer.Deserialize<SourceImporter.Mod.NextMap>(System.Text.Json.JsonSerializer.Serialize(next));
        next = System.Text.Json.JsonSerializer.Deserialize<MapLogic.NextMap>(System.Text.Json.JsonSerializer.Serialize(inMod));
        var second = new MapLogic(MapLogicData.Create(BspFile.Read(new MemoryStream(bsp)), EntityLump.Read(new MemoryStream(bsp)), ["hl2"], _ => null) with { Faces = new() { Clips = [new("scenes/s.vcd", "guard", "models/synth/quad.mdl", 1, ["smile"], [[]])] } }, next);
        Assert.Single(second.Describe().Faced); // his template has the same number
        Run(second, 1);
        var guard = (CharacterLogic)second.World.Find("guard")!.Logic!;
        Assert.True(guard.Visible);
        Near(new(-480, 0, 0), guard.Position);
        Assert.Equal(45, guard.Yaw, 0.1f);
    }

    /// <summary>The owner's guard in bm_c0a0a: no wall between him and his mark, but a pit.</summary>
    [Fact]
    public void WalksRoundAPitAndNotOverIt()
    {
        // A platform like a U: two arms and the far side; nodes at its corners hang above it. The mark hangs too.
        var l = OnFloors($$"""
            { {{Someone}} "origin" "50 50 9" }
            { "classname" "info_node" "origin" "50 550 40" }
            { "classname" "info_node" "origin" "550 550 40" }
            { "classname" "scripted_sequence" "m_iszEntity" "joe" "m_fMoveTo" "1" "origin" "550 50 90" }
            """, (0, 0, 100, 600, 0), (500, 0, 600, 600, 0), (0, 500, 600, 600, 0), (0, 0, 600, 600, -200));
        var joe = Joe(l);
        Near(new(50, 50, 0), joe.Position); // set down on the floor
        var farthest = 0f;
        for (var i = 0; i < 90; i++)
        {
            Assert.DoesNotContain(Run(l, 0.1).SelectMany(o => o.Log), x => x.StartsWith("CHECK"));
            var p = joe.Position;
            farthest = MathF.Max(farthest, p.Y);
            Assert.Equal(0, p.Z, 1f);
            Assert.True(p.X <= 100 || p.X >= 500 || p.Y >= 500, $"over the pit at {p}");
        }
        Assert.Equal(550, farthest, 5f);
        Near(new(550, 50, 0), joe.Position);
    }

    /// <summary>d1_trainstation_01's two passengers went through the side of their train (owner, 2026-12-30): it moves, so it counted neither as wall nor as floor.</summary>
    [Fact]
    public void LeavesATrainThroughItsDoor()
    {
        // A car over a deep track bed, 400 long and 100 wide, floor at 16; the side toward the platform is open only from x = 300 to 360.
        static float[] Box(float x0, float y0, float z0, float x1, float y1, float z1) => [1, 0, 0, x1, -1, 0, 0, -x0, 0, 1, 0, y1, 0, -1, 0, -y0, 0, 0, 1, z1, 0, 0, -1, -z0];
        var car = new MapLogicData.Brush([0, 0, 0], [400, 100, 120], [Box(0, 0, 0, 400, 100, 16), Box(0, 96, 16, 300, 100, 120), Box(360, 96, 16, 400, 100, 120), Box(0, 0, 16, 400, 4, 120)]) { Solid = [0, 1, 2, 3] };
        MapLogic Station(string start, string where) => new(OnFloors($$"""
            { {{Someone}} "origin" "{{where}}" }
            { "classname" "func_tracktrain" "targetname" "car" "model" "*1" "origin" "0 0 0" "target" "{{start}}" "startspeed" "2000" "spawnflags" "2" }
            { "classname" "path_track" "targetname" "a" "target" "b" "origin" "-3000 0 0" }
            { "classname" "path_track" "targetname" "b" "target" "c" "origin" "0 0 0" }
            { "classname" "path_track" "targetname" "c" "origin" "3000 0 0" }
            { "classname" "info_node" "origin" "330 50 21" }
            { "classname" "info_node" "origin" "330 200 21" }
            { "classname" "scripted_sequence" "targetname" "out" "m_iszEntity" "joe" "m_fMoveTo" "1" "origin" "50 200 16" }
            """, (-500, 100, 1000, 400, 16), (-500, -300, 1000, 0, 16), (-4000, 0, 4000, 100, -200)).Data with { Brushes = new() { [1] = car } });
        var l = Station("b", "50 50 16");
        l.World.Input("out", "BeginSequence");
        Vector3 last = Joe(l).Position;
        for (var i = 0; i < 60; i++)
        {
            Assert.DoesNotContain(Run(l, 0.1).SelectMany(o => o.Log), x => x.StartsWith("CHECK"));
            var p = Joe(l).Position;
            Assert.Equal(16, p.Z, 0.5f);
            if (last.Y < 98 && p.Y >= 98) Assert.InRange(p.X, 300, 360);
            last = p;
        }
        Near(new(50, 200, 16), last);

        // The train is somewhere else: the node on its floor is in the air now, and nobody can cross the track there.
        var gone = Station("a", "50 200 16");
        gone.World.Entities.First(e => e.Name == "out").Set("origin", "330 -100 16");
        gone.World.Input("out", "BeginSequence");
        Assert.Contains(Run(gone, 3).SelectMany(o => o.Log), x => x.StartsWith("CHECK: nobody can walk"));
    }

    [Fact]
    public void FollowsTheGroundAndSaysWhenThereIsNoWay()
    {
        // Steps of 20 up to a landing.
        var l = OnFloors($$"""
            { {{Someone}} "origin" "50 50 0" }
            { "classname" "generic_actor" "targetname" "up" "spawnflags" "4" "model" "models/synth/quad.mdl" "origin" "50 50 90" }
            { "classname" "scripted_sequence" "m_iszEntity" "joe" "m_fMoveTo" "1" "origin" "350 50 40" }
            """, (0, 0, 100, 100, 0), (100, 0, 200, 100, 20), (200, 0, 400, 100, 40));
        Run(l, 1.6); // half a second under way
        Assert.InRange(Joe(l).Position.X, 110, 190);
        Assert.InRange(Joe(l).Position.Z, 15, 22);
        Assert.Contains(l.World.Entities.Select(e => e.Logic).OfType<CharacterLogic>(), c => c.Position.Z == 90); // flag 4: stays up
        var gap = OnFloors($$"""
            { {{Someone}} "origin" "50 50 0" }
            { "classname" "scripted_sequence" "m_iszEntity" "joe" "m_fMoveTo" "1" "origin" "350 50 0" }
            """, (0, 0, 100, 100, 0), (300, 0, 400, 100, 0));
        Assert.Contains("nobody can walk", Assert.Single(Run(gap, 4).SelectMany(o => o.Log), x => x.StartsWith("CHECK")));
        Near(new(350, 50, 0), Joe(gap).Position); // the scene goes on all the same
    }

    [Fact]
    public void RidesWithTheScriptsVehicleAndStaysWhereItLetsThemOff()
    {
        var l = Logic($$"""
            { {{Someone}} "origin" "0 0 0" }
            { "classname" "func_tracktrain" "targetname" "car" "model" "*1" "origin" "300 0 0" "target" "a" "startspeed" "100" "speed" "100" "spawnflags" "18" }
            { "classname" "path_track" "targetname" "a" "origin" "300 0 0" "target" "b" }
            { "classname" "path_track" "targetname" "b" "origin" "300 800 0" }
            { "classname" "scripted_sequence" "m_iszEntity" "joe" "m_fMoveTo" "4" "origin" "310 0 5" "m_iszPlay" "sit" "m_bLoopActionSequence" "1" "parentname" "car" }
            { "classname" "logic_auto" "OnMapSpawn" "joe,ClearParent,,4,-1" }
            """, Length("sit", 1, true));
        var first = Run(l, 1.5);
        Assert.Equal((1, 2, true), Assert.Single(first.SelectMany(o => o.Attached)) is var a ? (a.E, a.To, a.FromRest) : default);
        Near(new(310, 0, 5), new(first.SelectMany(o => o.Moves).Last(m => m.E == 1).T)); // the train adds its own way
        var off = Run(l, 3);
        Assert.Equal(-1, Assert.Single(off.SelectMany(o => o.Attached)).To);
        Near(new(310, 420, 5), new(off.SelectMany(o => o.Moves).Last(m => m.E == 1).T), 6);
    }

    /// <summary>bm_c0a0b's scientists walk onto a lift that nothing ties them to. The floor here is *1's brush: x 100 to 110, y 0 to 64, z 0 to 128.</summary>
    [Fact]
    public void WhoeverStandsOnALiftGoesWithIt()
    {
        var l = Logic($$"""
            { {{Someone}} "origin" "105 32 128" "angles" "0 90 0" }
            { "classname" "generic_actor" "targetname" "beside" "model" "models/synth/quad.mdl" "origin" "60 32 128" }
            { "classname" "generic_actor" "targetname" "within" "model" "models/synth/quad.mdl" "origin" "105 32 60" }
            { "classname" "func_tracktrain" "targetname" "lift" "model" "*1" "origin" "0 0 0" "target" "a" "startspeed" "100" "speed" "0" "spawnflags" "18" "orientationtype" "1" }
            { "classname" "path_track" "targetname" "a" "origin" "0 0 0" "target" "b" "orientationtype" "1" }
            { "classname" "path_track" "targetname" "b" "origin" "0 0 200" "orientationtype" "1" }
            { "classname" "logic_auto" "OnMapSpawn" "lift,StartForward,,1,-1" "OnMapSpawn" "send,BeginSequence,,5,-1" }
            { "classname" "scripted_sequence" "targetname" "send" "m_iszEntity" "joe" "m_fMoveTo" "1" "origin" "305 32 328" }
            """);
        var lump = l.Data.Lump();
        var host = new SlotHost(lump, l);
        var log = new List<MapLogic.Output>();
        void On(double seconds) { foreach (var o in Run(l, seconds)) { host.Apply(o); log.Add(o); } }
        On(0.9);
        Assert.Empty(log.SelectMany(o => o.Attached));
        On(1);
        Assert.Equal((1, 4), Assert.Single(log.SelectMany(o => o.Attached)) is var a ? (a.E, a.To) : default); // only who stands on top: not beside it, nor inside a wall of it
        Near(host.Where(4).At + new Vector3(105, 32, 128), host.Where(1).At, 0.1f);
        Assert.InRange(host.Where(1).At.Z, 180, 240);
        On(2.5);
        Assert.Equal([4, -1], log.SelectMany(o => o.Attached).Select(x => x.To)); // it has stopped
        Near(new(105, 32, 328), host.Where(1).At, 0.1f);
        Near(new(105, 32, 328), Joe(l).Position, 0.1f); // counted from the map again
        On(4);
        Near(new(305, 32, 328), host.Where(1).At);
    }

    /// <summary>Someone sent off while the lift still moves goes from where it has taken them.</summary>
    [Fact]
    public void AScriptTakesThemOffAMovingLift()
    {
        var l = Logic($$"""
            { {{Someone}} "origin" "105 32 128" }
            { "classname" "func_tracktrain" "targetname" "lift" "model" "*1" "origin" "0 0 0" "target" "a" "startspeed" "100" "speed" "0" "spawnflags" "18" "orientationtype" "1" }
            { "classname" "path_track" "targetname" "a" "origin" "0 0 0" "target" "b" "orientationtype" "1" }
            { "classname" "path_track" "targetname" "b" "origin" "0 0 900" "orientationtype" "1" }
            { "classname" "logic_auto" "OnMapSpawn" "lift,StartForward,,0.5,-1" "OnMapSpawn" "send,BeginSequence,,1.5,-1" }
            { "classname" "scripted_sequence" "targetname" "send" "m_iszEntity" "joe" "m_fMoveTo" "1" "origin" "305 32 228" }
            """);
        var host = new SlotHost(l.Data.Lump(), l);
        void On(double seconds) { foreach (var o in Run(l, seconds)) host.Apply(o); }
        On(1.6);
        Assert.InRange(host.Where(1).At.Z, 215, 235);
        On(4);
        Near(new(305, 32, 228), host.Where(1).At);
    }

    [Fact]
    public void TemplatesAndSleepersArentThere()
    {
        var l = Logic($$"""
            { {{Someone}} "spawnflags" "2048" }
            { "classname" "npc_citizen" "targetname" "bed" "model" "models/synth/quad.mdl" "sleepstate" "3" }
            { "classname" "logic_auto" "OnMapSpawn" "bed,Wake,,1,-1" }
            """);
        Assert.Equal([1, 2], Run(l, 0.5).SelectMany(o => o.Hide));
        Assert.Equal([2], Run(l, 1).SelectMany(o => o.Show));
    }

    static readonly float ToMeters = 0.0254f;
    static Vector3 Pos(Vector3 v) => new Vector3(v.X, v.Z, -v.Y) * ToMeters;

    /// <summary>Every vertex, moved by its bones as an importer would, against the engine's way of posing the model.</summary>
    static void CheckSkin(ModelRoot gltf, GltfExporter exporter, SourceModel model, ModelAnimations animations, int entity, string sequence, int frame)
    {
        var sampled = animations.Sample(animations.FindOrActivity(sequence)!);
        var clip = exporter.Clips.First(c => c.Set == exporter.Animated[entity] && c.Sequence.Equals(sequence, StringComparison.OrdinalIgnoreCase)); // every model has an idle clip
        var time = frame / sampled.Fps;
        var pose = ModelPose.Bones(model.Mdl, sampled.Frames[frame]);
        var worlds = clip.Bones.ToDictionary(b => b.Bone, b =>
        {
            T At<T>(IReadOnlyList<(float Time, T Value)> keys, Func<T, T, float, T> mix)
            {
                var i = 0;
                while (i + 1 < keys.Count && keys[i + 1].Time <= time) i++;
                return i + 1 == keys.Count ? keys[i].Value : mix(keys[i].Value, keys[i + 1].Value, (time - keys[i].Time) / (keys[i + 1].Time - keys[i].Time));
            }
            var turn = At(b.Rotation, Quaternion.Slerp);
            return Matrix4x4.CreateFromQuaternion(new(turn.X, turn.Z, -turn.Y, turn.W)) * Matrix4x4.CreateTranslation(Pos(At(b.Position, Vector3.Lerp)));
        });
        var want = ModelPose.Apply(model.BuildGeometry(), [.. model.Mdl.Bones.Select((b, i) => b.PoseToBone * pose[i])]).SelectMany(g => g.Vertices).Select(v => Pos(v.Position)).ToList();
        var checkedAny = false;
        foreach (var node in gltf.LogicalNodes.Where(n => n.Skin is not null && n.Name.EndsWith($"{GltfExporter.CharacterNode}{entity}")))
        {
            var bones = Enumerable.Range(0, node.Skin.JointsCount).Select(i => node.Skin.GetJoint(i)).Select(j => j.InverseBindMatrix * worlds[int.Parse(j.Joint.Name.Split(' ')[2])]).ToArray();
            foreach (var prim in node.Mesh.Primitives)
            {
                var (at, joints, weights) = (prim.GetVertexAccessor("POSITION").AsVector3Array(), prim.GetVertexAccessor("JOINTS_0").AsVector4Array(), prim.GetVertexAccessor("WEIGHTS_0").AsVector4Array());
                for (var i = 0; i < at.Count; i += 1 + at.Count / 300)
                {
                    var p = Vector3.Zero;
                    for (var k = 0; k < 4; k++) if (weights[i][k] > 0) p += Vector3.Transform(at[i], bones[(int)joints[i][k]]) * weights[i][k];
                    Assert.True(want.Min(w => Vector3.Distance(w, p)) < 0.004f, $"{sequence} frame {frame}: vertex {i} at {p}");
                    checkedAny = true;
                }
            }
        }
        Assert.True(checkedAny);
    }

    static (ModelRoot Gltf, GltfExporter Exporter, GltfExportResult Result) Export(SourceFs.MountedFileSystem fs, string map, MapSequences sequences)
    {
        var exporter = new GltfExporter(fs, new GltfExportOptions
        {
            Lighting = BakedLighting.VertexColors, StaticProps = false, Skybox = false, MaxTextureSize = 16, EntityNodes = true, EntitySequences = sequences.Of, DefaultModel = MapLogicData.DefaultModel,
            IsCharacter = HalfLife2Pack.IsCharacter, SkinnedCharacters = true, SplitTransparent = true,
        });
        Assert.True(exporter.AddMap(map));
        var path = Path.Combine(Path.GetTempPath(), $"rst-{Guid.NewGuid():N}.glb");
        try { var r = exporter.Save(path); return (ModelRoot.Load(path), exporter, r); }
        finally { File.Delete(path); }
    }

    [Fact]
    public void CharactersAreSkinnedAndShareTheirClips()
    {
        var files = MapWorldTests.SwingingModel(true);
        files["maps/w.bsp"] = MapWorldTests.World(MapWorldTests.Worldspawn + $$"""
            { {{Someone}} "origin" "100 200 0" "angles" "0 90 0" }
            { "classname" "generic_actor" "model" "models/synth/quad.mdl" "origin" "300 200 0" }
            { "classname" "scripted_sequence" "m_iszEntity" "joe" "m_iszPlay" "open" }
            """);
        using var fs = ModelTests.MountMemory(files);
        var sequences = MapSequences.Read(EntityLump.Load(fs, "maps/w.bsp")!, MapLogicData.PacksOf(["hl2"]));
        var (gltf, exporter, r) = Export(fs, "maps/w.bsp", sequences);
        foreach (var w in r.Warnings) output.WriteLine(w);
        Assert.Equal(2, exporter.Characters);
        Assert.Single(exporter.Animated.Values.Distinct());
        // Importers look bones up by name, so each character needs names of its own.
        var names = gltf.LogicalSkins.SelectMany(s => Enumerable.Range(0, s.JointsCount).Select(i => s.GetJoint(i).Joint.Name)).ToList();
        Assert.Equal(names.Count, names.Distinct().Count());
        var model = SourceModel.Load(fs, "models/synth/quad.mdl")!;
        var animations = ModelAnimations.Load(fs, model.Mdl, "models/synth/quad.mdl");
        foreach (var clip in exporter.Clips) CheckSkin(gltf, exporter, model, animations, 1, clip.Sequence, animations.Sample(animations.FindOrActivity(clip.Sequence)!).FrameCount - 1);
        Assert.Equal(2, exporter.Clips.Count);
    }

    /// <summary>Two models that both stand idle: each has a clip of its own under the same name.</summary>
    [Fact]
    public void ModelsKeepTheirOwnClips()
    {
        var files = MapWorldTests.SwingingModel(true);
        // The other one stands with its bone somewhere else, so that a mix-up would show.
        foreach (var (name, bytes) in MapWorldTests.SwingingModel(true)) if (name.Contains("synth/quad.")) files[name.Replace("synth/quad.", "synth/wide.")] = bytes;
        var wide = files["models/synth/wide.mdl"];
        BitConverter.GetBytes(50f).CopyTo(wide, BitConverter.ToInt32(wide, 160) + 32);
        files["maps/w.bsp"] = MapWorldTests.World(MapWorldTests.Worldspawn + $$"""
            { {{Someone}} "origin" "100 200 0" }
            { "classname" "generic_actor" "targetname" "eve" "model" "models/synth/wide.mdl" "origin" "300 200 0" }
            """);
        using var fs = ModelTests.MountMemory(files);
        var (gltf, exporter, _) = Export(fs, "maps/w.bsp", MapSequences.Read(EntityLump.Load(fs, "maps/w.bsp")!, MapLogicData.PacksOf(["hl2"])));
        Assert.Equal(2, exporter.Clips.Count(c => c.Sequence == "ACT_IDLE"));
        foreach (var (index, path) in new[] { (1, "models/synth/quad.mdl"), (2, "models/synth/wide.mdl") })
        {
            var model = SourceModel.Load(fs, path)!;
            CheckSkin(gltf, exporter, model, ModelAnimations.Load(fs, model.Mdl, path), index, "ACT_IDLE", 0);
        }
    }

    /// <summary>The characters of the installed games' maps: who they are, what they can play, and that a few poses come out as the engine's.</summary>
    [Theory]
    [InlineData("Black Mesa/bms", "bms", "maps/bm_c0a0a.bsp")]
    [InlineData("Half-Life 2/hl2", "hl2", "maps/d1_trainstation_01.bsp")]
    [InlineData("Half-Life 2/hl2", "hl2", "maps/d1_canals_01.bsp")]
    public void InstalledMapsHaveTheirCharacters(string gameDir, string key, string map)
    {
        using var fs = BspGeometryTests.Mount(gameDir, key);
        if (fs is null || EntityLump.Load(fs, map) is not { } lump) return;
        var packs = MapLogicData.PacksOf(["hl2", key]);
        var sequences = MapSequences.Read(lump, packs);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var (gltf, exporter, r) = Export(fs, map, sequences);
        var all = lump.Entities.Count(HalfLife2Pack.IsCharacter);
        output.WriteLine($"{map}: {exporter.Characters} of {all} characters animated, {exporter.Clips.Count} clips, {exporter.Clips.Sum(c => c.Bones.Sum(b => b.Position.Count + b.Rotation.Count))} keys, {clock.Elapsed.TotalSeconds:0} s");
        foreach (var g in lump.Entities.Where(HalfLife2Pack.IsCharacter).GroupBy(e => (Model: (e.Get("model") is { Length: > 0 } m ? m : MapLogicData.DefaultModel(e) ?? "?").ToLowerInvariant(), Known: exporter.Animated.ContainsKey(e.Index))))
            output.WriteLine($"  {g.Count()} x {g.Key.Model}{(g.Key.Known ? "" : " NOT ANIMATED")}: {string.Join(", ", sequences.Of(g.First()) ?? [])}");
        foreach (var ((model, sequence), l) in exporter.SequenceLengths) if (l.Travel.Length() > 1) output.WriteLine($"  {model} {sequence}: {l.Seconds:0.0} s, goes {l.Travel.Length():0} units ({l.Travel.Length() / Math.Max(l.Seconds, 0.01f):0}/s), turns {l.Turn:0}");
        foreach (var w in r.Warnings.Where(w => w.Contains(".mdl"))) output.WriteLine($"  {w}");
        Assert.True(exporter.Characters > 0);
        foreach (var (index, set) in exporter.Animated.Where(a => HalfLife2Pack.IsCharacter(lump.Entities.First(e => e.Index == a.Key))).DistinctBy(a => a.Value).Take(3))
        {
            var path = set.Split('|')[0];
            var model = SourceModel.Load(fs, path)!;
            CheckSkin(gltf, exporter, model, ModelAnimations.Load(fs, model.Mdl, path), index, "ACT_IDLE", 3);
        }
    }
}
