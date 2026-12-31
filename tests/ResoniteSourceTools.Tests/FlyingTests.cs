using System.Numerics;
using SourceEntities;
using SourceFormats;
using SourceGltf;
using SourceImport;
using SourcePack.HalfLife2;

/// <summary>Birds and scanners, and the game's node graph (owner, 2026-12-31).</summary>
public sealed class FlyingTests
{
    static byte[] Node(float x, float y, float d, int front, int back) => [.. new[] { x, y, 0, d }.SelectMany(BitConverter.GetBytes), .. new[] { front, back }.SelectMany(BitConverter.GetBytes)];
    // Solid from x = 500 to 700 where y < 1000.
    static readonly byte[] Wall = [.. Node(1, 0, 500, 1, -1), .. Node(1, 0, 700, -1, 2), .. Node(0, 1, 1000, -1, -2)];

    static MapLogic Map(string entities, bool wall = false, MapGraph? graph = null)
    {
        var bsp = MapWorldTests.World(MapWorldTests.Worldspawn + entities);
        return new(MapLogicData.Create(BspFile.Read(new MemoryStream(bsp)), EntityLump.Read(new MemoryStream(bsp)), ["hl2"], _ => null) with { Nodes = wall ? Wall : [], Graph = graph ?? MapGraph.None });
    }

    static List<MapLogic.Output> Run(MapLogic l, double seconds, float x = 5000, float y = 5000)
    {
        var all = new List<MapLogic.Output>();
        for (var t = 0.0; t < seconds - 1e-9; t += 0.05) all.Add(l.Step(new(0.05, [[0, x, y, 0]], [])));
        return all;
    }

    static CharacterLogic Who(MapLogic l, string name = "who") => (CharacterLogic)l.World.Find(name)!.Logic!;
    static bool Gone(MapLogic l, string name) => l.World.Entities.All(e => e.Removed || e.Name != name);
    static string Corner(string name, string at, string more = "") => $$"""{ "classname" "path_corner" "targetname" "{{name}}" "origin" "{{at}}" {{more}} }""" + "\n";
    const string Crow = """{ "classname" "npc_crow" "targetname" "who" "origin" "0 0 0" "spawnflags" "4" }""" + "\n";
    const string Scanner = """{ "classname" "npc_cscanner" "targetname" "who" "origin" "0 0 200" "ShouldInspect" "0" "spawnflags" "4" "OnPhotographPlayer" "seen,Kill,,0,-1" }""" + "\n" + """{ "classname" "info_target" "targetname" "seen" }""" + "\n";

    [Fact]
    public void ABirdFliesItsPathWhenItIsTold()
    {
        var l = Map(Crow + Corner("a", "600 0 200", "\"target\" \"b\" \"OnPass\" \"first,Kill,,0,-1\"") + Corner("b", "600 900 300", "\"OnPass\" \"who,Kill,,0,-1\"") + """{ "classname" "info_target" "targetname" "first" }""");
        Run(l, 1);
        Assert.False(Who(l).Walking);
        l.World.Input("who", "FlyAway", "a");
        var (last, fastest, sharpest, heading) = (Vector3.Zero, 0f, 0f, 0f);
        for (var i = 0; i < 100 && !Gone(l, "first"); i++)
        {
            Run(l, 0.05);
            var p = Who(l).Position;
            if (i > 1) { fastest = MathF.Max(fastest, Vector3.Distance(p, last) / 0.05f); }
            last = p;
        }
        Assert.Equal("ACT_FLY", Who(l).Sequence);
        Assert.InRange(fastest, 200, 240);
        Assert.InRange(Vector3.Distance(last, new(600, 0, 200)), 1, 110); // cuts the corner a little
        for (var i = 0; i < 30; i++)
        {
            Run(l, 0.05);
            var p = Who(l).Position;
            var now = MathF.Atan2(p.Y - last.Y, p.X - last.X);
            if (i > 0) sharpest = MathF.Max(sharpest, MathF.Abs(MathF.IEEERemainder(now - heading, MathF.Tau)));
            (heading, last) = (now, p);
        }
        Assert.True(sharpest < 0.5f, $"turns by {sharpest} at once");
        Run(l, 5);
        Assert.True(Gone(l, "who"));
    }

    [Fact]
    public void ABirdIsStartledByWhoComesClose()
    {
        var l = Map(Crow);
        Run(l, 2, 700, 0);
        Assert.Equal(Vector3.Zero, Who(l).Position);
        Run(l, 1, 400, 0);
        Assert.True(Who(l).Position.Z > 20);
        Run(l, 20, 400, 0);
        Assert.True(Gone(l, "who")); // up and away

        // Not through a wall.
        l = Map(Crow.Replace("0 0 0", "450 0 0"), wall: true);
        Run(l, 2, 750, 0);
        Assert.False(Who(l).Walking);
    }

    [Fact]
    public void ABirdPrefersAPlaceMadeForIt()
    {
        var l = Map(Crow + """{ "classname" "info_hint" "hinttype" "700" "origin" "0 800 0" }""" + "\n" + """{ "classname" "info_hint" "hinttype" "700" "origin" "0 3000 0" }""");
        Run(l, 1);
        l.World.Input("who", "FlyAway");
        Run(l, 8);
        Assert.Equal(new Vector3(0, 800, 0), Who(l).Position);
        Assert.False(Who(l).Walking);
    }

    [Fact]
    public void AScannerComesUpToTheirEyesAndTakesAPicture()
    {
        var l = Map(Scanner);
        Run(l, 0.5, 800, 0);
        l.World.Input("who", "InspectTargetPhoto", "!player");
        Run(l, 1, 800, 0);
        Assert.False(Gone(l, "seen"));
        Run(l, 6, 800, 0);
        Assert.True(Gone(l, "seen"));
        Assert.InRange(Vector3.Distance(Who(l).Position, new(800, 0, 64)), 80, 140); // no nodes to patrol: it stays about there
        Assert.InRange(Who(l).Position.Z, 80, 110);
    }

    [Fact]
    public void AScannerGoesAfterSomebodyWhoWalksOn()
    {
        var l = Map(Scanner);
        Run(l, 0.5, 800, 0);
        l.World.Input("who", "InspectTargetPhoto", "!player");
        Run(l, 2, 800, 0);
        Assert.False(Gone(l, "seen"));
        Run(l, 8, 800, 1200);
        Assert.True(Gone(l, "seen"));
        Assert.InRange(Who(l).Position.Y, 1050, 1200);
        Assert.InRange(MathF.Abs(Who(l).Yaw), 0, 180);
    }

    [Fact]
    public void AScannerFollowsAndPatrols()
    {
        var l = Map(Scanner + """{ "classname" "npc_human_scientist" "targetname" "walker" "target" "a" "origin" "300 0 0" }""".Replace("npc_human_scientist", "npc_citizen") + "\n" + Corner("a", "300 700 0")
            + """{ "classname" "info_node_air" "origin" "-600 0 300" }""" + "\n" + """{ "classname" "info_node_air" "origin" "-600 900 300" }""");
        l.World.Input("who", "SetFollowTarget", "walker");
        Run(l, 12);
        Assert.InRange(Vector3.Distance(Who(l).Position, new(300, 700, 64)), 100, 230);
        l.World.Input("who", "ClearFollowTarget");
        var places = new List<Vector3>();
        for (var i = 0; i < 60; i++) { Run(l, 0.5); if (!Who(l).Walking) places.Add(Who(l).Position); }
        Assert.Contains(new(-600, 0, 300), places);
        Assert.Contains(new(-600, 900, 300), places);
    }

    [Fact]
    public void AWayThroughTheAirGoesRoundWalls()
    {
        const string Air = """{ "classname" "info_node_air" "origin" "300 1200 200" }""" + "\n" + """{ "classname" "info_node_air" "origin" "900 1200 200" }""" + "\n";
        var l = Map(Scanner + Air + Corner("far", "900 200 200"), wall: true);
        l.World.Input("who", "SetFollowTarget", "far");
        var highest = 0f;
        for (var i = 0; i < 400; i++)
        {
            Run(l, 0.05);
            var p = Who(l).Position;
            Assert.False(p.X is > 502 and < 698 && p.Y < 998, $"in the wall at {p}");
            highest = MathF.Max(highest, p.Y);
        }
        Assert.InRange(highest, 1000, 1200);
        Assert.InRange(Who(l).Position.X, 750, 1050);
    }

    static byte[] Graph(int hulls, (Vector3 At, byte Type)[] nodes, (int A, int B, byte Walk, byte Fly)[] links, float lift = 0, int? more = null)
    {
        var w = new List<byte>();
        void I(int v) => w.AddRange(BitConverter.GetBytes(v));
        void F(float v) => w.AddRange(BitConverter.GetBytes(v));
        void S(short v) => w.AddRange(BitConverter.GetBytes(v));
        I(more is null ? 37 : 38); I(1234); if (more is { } m) I(m); I(nodes.Length);
        foreach (var (at, type) in nodes)
        {
            F(at.X); F(at.Y); F(at.Z); F(90);
            for (var h = 0; h < hulls; h++) F(h == 0 ? lift : 99);
            w.Add(type); S(0); S(3);
        }
        I(links.Length);
        foreach (var (a, b, walk, fly) in links) { S((short)a); S((short)b); for (var h = 0; h < hulls; h++) w.Add(h == 0 ? walk : h == 1 ? fly : (byte)0); }
        for (var i = 0; i < nodes.Length; i++) I(100 + i);
        return [.. w];
    }

    static readonly (Vector3, byte)[] Square = [(new(300, 1100, 0), 2), (new(900, 1100, 0), 2), (new(300, 2000, 0), 2), (new(900, 2000, 0), 2), (new(1, 2, 3), 3)];
    static readonly (int, int, byte, byte)[] Round = [(0, 2, 1, 0), (2, 3, 1, 0), (3, 1, 1, 0), (0, 1, 2, 0)]; // from 0 to 1 one can only jump

    [Theory]
    [InlineData(10)]
    [InlineData(7)]
    [InlineData(17)]
    public void ReadsTheGamesNodeGraph(int hulls)
    {
        var g = NodeGraph.Read(Graph(hulls, Square, Round, lift: -4));
        Assert.Equal((37, 1234, hulls, 5, 4), (g.Version, g.MapRevision, g.Hulls, g.Nodes.Length, g.Links.Length));
        Assert.Equal(new(new(300, 2000, -4), 90, NodeGraph.Ground, 3, 102), g.Nodes[2]);
        Assert.Equal(new Vector3(1, 2, 3), g.Nodes[4].Position); // those in the air aren't lifted
        Assert.Equal(new(0, 1, 2, 0), g.Links[3]);
    }

    /// <summary>Black Mesa: one more number in front, and some of its maps have no nodes.</summary>
    [Fact]
    public void ReadsBlackMesasNodeGraph()
    {
        var g = NodeGraph.Read(Graph(15, Square, Round, more: 147456));
        Assert.Equal((38, 1234, 15, 5, 4), (g.Version, g.MapRevision, g.Hulls, g.Nodes.Length, g.Links.Length));
        Assert.Equal(102, g.Nodes[2].Editor);
        Assert.Empty(NodeGraph.Read(Graph(15, [], [], more: 147456)).Nodes);
    }

    [Fact]
    public void BrokenGraphsAreRefused()
    {
        var good = Graph(10, Square, Round);
        Assert.Throws<InvalidDataException>(() => NodeGraph.Read(good.AsSpan(0, good.Length - 3)));
        Assert.Throws<InvalidDataException>(() => NodeGraph.Read("Version 12"u8.ToArray()));
        Assert.Throws<InvalidDataException>(() => NodeGraph.Read(Graph(10, Square, [(0, 77, 1, 0)])));
        Assert.Throws<InvalidDataException>(() => NodeGraph.Read([]));
    }

    [Fact]
    public void PeopleGoByTheGraph()
    {
        using var fs = ModelTests.MountMemory(new() { ["maps/graphs/m.ain"] = Graph(10, Square, Round) });
        var graph = MapGraph.Read(fs, "m", 1234, new(), out var note);
        Assert.Contains("4 places to stand and 3 ways", note);
        Assert.Equal(MapGraph.None, MapGraph.Read(fs, "other", 1, new(), out note));
        Assert.Contains("no node graph", note);
        float Highest(MapGraph? by)
        {
            var l = Map("""{ "classname" "npc_citizen" "targetname" "who" "origin" "0 900 0" }""" + "\n" + """{ "classname" "scripted_sequence" "m_iszEntity" "who" "m_fMoveTo" "2" "origin" "1200 900 0" }""" + "\n"
                + """{ "classname" "info_node" "origin" "300 1100 0" }""" + "\n" + """{ "classname" "info_node" "origin" "900 1100 0" }""", wall: true, by);
            var highest = 0f;
            for (var i = 0; i < 400; i++) { Run(l, 0.05); highest = MathF.Max(highest, Who(l).Position.Y); }
            Assert.InRange(Who(l).Position.X, 1195, 1205);
            return highest;
        }
        Assert.InRange(Highest(null), 1095, 1105); // no wall there, so straight on
        Assert.InRange(Highest(graph), 1995, 2005); // the graph knows it better
    }
}
