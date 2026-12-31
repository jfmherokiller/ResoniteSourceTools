using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using SharpGLTF.Schema2;
using SourceEntities;
using SourceFormats;
using SourceGltf;
using SourceImport;

/// <summary>env_sun, and the light of things that move.</summary>
public sealed class LightTests
{
    static readonly byte[] Sheet = "\"UnlitGeneric\" { \"$basetexture\" \"sprites/glow\" \"$additive\" \"1\" }"u8.ToArray();

    static (IReadOnlyList<Glow> Glows, Vector3 Low, Vector3 High) Sun(string more, bool sky = true)
    {
        var files = new Dictionary<string, byte[]>
        {
            ["maps/world.bsp"] = MapWorldTests.World(MapWorldTests.Worldspawn + $$"""{ "classname" "env_sun" "origin" "0 0 50" {{more}} }"""),
            ["materials/sprites/light_glow02_add_noz.vmt"] = Sheet, ["materials/sprites/own.vmt"] = Sheet, ["materials/sprites/glow.vtf"] = GlowTests.Vtf(8, 8, 255),
        };
        if (sky) foreach (var side in new[] { "rt", "lf", "bk", "ft", "up", "dn" }) files[$"materials/skybox/test{side}.vmt"] = Encoding.ASCII.GetBytes("\"UnlitGeneric\"\n{\n}\n");
        using var fs = ModelTests.MountMemory(files);
        var exporter = new GltfExporter(fs, new() { Glows = true, Skybox = true, EntityNodes = true, Lighting = BakedLighting.VertexColors });
        Assert.True(exporter.AddMap("maps/world.bsp"));
        var path = Path.Combine(Path.GetTempPath(), $"rst-{Guid.NewGuid():N}.glb");
        try
        {
            exporter.Save(path);
            var corners = ModelRoot.Load(path).LogicalNodes.Where(n => n.Name == "skybox").SelectMany(n => n.Mesh.Primitives.SelectMany(p => p.GetVertexAccessor("POSITION").AsVector3Array().Select(v => Vector3.Transform(v, n.WorldMatrix)))).Select(v => new Vector3(v.X, -v.Z, v.Y) / 0.0254f).DefaultIfEmpty().ToList();
            return (exporter.Glows, corners.Aggregate(Vector3.Min), corners.Aggregate(Vector3.Max));
        }
        finally { File.Delete(path); }
    }

    /// <summary>As d1_canals_01 has it: the light goes down at 30 degrees towards 165.</summary>
    [Fact]
    public void TheSunHangsInTheSkyWhereItsLightComesFrom()
    {
        var (glows, low, high) = Sun("\"use_angles\" \"1\" \"angles\" \"0 165 0\" \"pitch\" \"-30\" \"size\" \"10\" \"rendercolor\" \"124 117 62\" \"overlaysize\" \"-1\" \"material\" \"sprites/own.vmt\"");
        Assert.Equal(2, glows.Count);
        var centre = (low + high) / 2;
        var half = (high.X - low.X) / 2;
        foreach (var g in glows)
        {
            Assert.True(g is { Lead: 1, On: true, Additive: true });
            var to = new Vector3(g.Points[0], g.Points[1], g.Points[2]) - centre;
            var (sin, cos) = MathF.SinCos(-15 * MathF.PI / 180); // opposite of 165
            Assert.True(Vector3.Distance(Vector3.Normalize(to), new Vector3(cos * 0.866f, sin * 0.866f, 0.5f)) < 0.002f, $"{Vector3.Normalize(to)}");
            // Whichever way the sheet turns, none of it is outside the box.
            Assert.InRange(MathF.Sqrt(to.LengthSquared() + g.Sizes[0] * g.Sizes[0] / 4), half * 0.6f, half);
        }
        // "size" at 100 units is half of it.
        float Wide(Glow g) => g.Sizes[0] / 2 / Vector3.Distance(new(g.Points[0], g.Points[1], g.Points[2]), centre);
        Assert.Equal((0.6f, 0.1f), (MathF.Round(Wide(glows[0]), 3), MathF.Round(Wide(glows[1]), 3)));
        Assert.Equal(1f, glows[1].Colors[0]); // as bright as it gets, whatever the map says
        Assert.Equal(0.5f, glows[1].Colors[2], 2);
        Assert.True(glows[0].Colors[0] < 0.8f);
    }

    [Fact]
    public void SunsWithoutAnglesOrSky()
    {
        var (glows, low, high) = Sun("");
        Assert.All(glows, g => Assert.True(g.Points[2] > high.Z / 2 && MathF.Abs(g.Points[0] - (low.X + high.X) / 2) < 1)); // straight up
        Assert.Empty(Sun("", sky: false).Glows);
        Assert.Equal(0.02f, Assert.Single(Sun("\"size\" \"2\" \"overlaysize\" \"0\"").Glows) is var g ? MathF.Round(g.Sizes[0] / 2 / Vector3.Distance(new(g.Points[0], g.Points[1], g.Points[2]), (low + high) / 2), 3) : 0);
    }

    [Fact]
    public void BakedLightNeverIsTooDarkToBrighten()
    {
        static AmbientCube Of(params Vector3[] sides) { var c = new AmbientCube(); for (var i = 0; i < 6; i++) c.Sides[i] = sides[i % sides.Length]; return c; }
        Assert.Equal(new Vector3(0.5f), MovableLight.Bake(Of(new Vector3(0.5f)), out var mean).Sides[0]); // left as it is
        Assert.Equal(new Vector3(0.5f), mean);
        var black = MovableLight.Bake(Of(Vector3.Zero), out mean);
        Assert.True(mean.X > 0.05f && black.Sides[3] == mean);
        MovableLight.Bake(Of(new Vector3(1, 0, 0)), out mean); // red light: green and blue have to be there to come back
        Assert.True(mean is { X: > 0.99f, Y: > 0.1f, Z: > 0.1f });
    }

    /// <summary>x &gt; 0 is lit, x &lt; 0 nearly dark, below z = 0 is solid.</summary>
    static LightData Rooms(float bright, params (int Entity, Vector3 Base)[] things)
    {
        static AmbientCube Of(float v) { var c = new AmbientCube(); for (var i = 0; i < 6; i++) c.Sides[i] = new(v); return c; }
        BspLeaf Leaf(int contents) => new(contents, 0, 0, default, default, 0, 0);
        var tree = new BspTree
        {
            Planes = Planes, Nodes = Nodes, Leaves = [Leaf(0), Leaf(0), Leaf(BspLeaf.ContentsSolid)], LeafBrushes = [], Lights = [], SkyFaces = [],
            Ambient = [[(new(500, 0, 50), Of(bright))], [(new(-500, 0, 50), Of(0.1f))], []],
        };
        return LightData.Of(tree, _ => true, things.ToDictionary(t => t.Entity, t => new MovableLight(new(0, 0, 16), t.Base)));
    }

    static readonly BspPlane[] Planes = [new(Vector3.UnitZ, 0, 2), new(Vector3.UnitX, 0, 0)];
    static readonly BspNode[] Nodes = [new(0, 1, -3), new(1, -1, -2)];

    [Fact]
    public void ThingsTakeTheLightOfWhereTheyAre()
    {
        var bsp = MapWorldTests.World(MapWorldTests.Worldspawn + """{ "classname" "prop_physics" "targetname" "crate" "model" "models/crate.mdl" "origin" "300 0 16.1" }""");
        var lump = EntityLump.Read(new MemoryStream(bsp));
        Vector3[] Box(Vector3 low, Vector3 high) => [.. Enumerable.Range(0, 8).Select(i => new Vector3((i & 1) == 0 ? low.X : high.X, (i & 2) == 0 ? low.Y : high.Y, (i & 4) == 0 ? low.Z : high.Z))];
        var solids = new Solids([Box(new(-2000, -2000, -64), new(2000, 2000, 0))], [], [new([Box(new(-16), new(16))], 20)], new Dictionary<int, int> { [1] = 0 });
        // MapLogicData.Node: plane, distance, children (-1 = open, -2 = solid).
        byte[] Node(Vector3 n, int front, int back) => [.. new[] { n.X, n.Y, n.Z, 0 }.SelectMany(BitConverter.GetBytes), .. BitConverter.GetBytes(front), .. BitConverter.GetBytes(back)];
        var data = MapLogicData.Create(BspFile.Read(new MemoryStream(bsp)), lump, ["hl2"], _ => null) with
        {
            Nodes = [.. Node(Vector3.UnitZ, 1, -2), .. Node(Vector3.UnitX, -1, -1)], Physics = PhysicsData.Of(solids), Light = Rooms(0.8f, (1, new(0.8f))),
        };
        var l = new MapLogic(data);
        List<MapLogic.Shade> Run(double seconds, Func<double, float[][]>? held = null)
        {
            var all = new List<MapLogic.Shade>();
            for (var t = 0.0; t < seconds; t += 1 / 60.0) all.AddRange(l.Step(new(1 / 60.0, [[7, 900, 900, 0]], []) { Held = held?.Invoke(t) ?? [] }).Shades);
            return all;
        }
        Assert.Empty(Run(2)); // it's where it was lit
        var into = Run(3, t => [[1, 7, (float)(300 - 300 * Math.Min(t, 2)), 0, 40, 0, 0, 0, 1]]);
        Assert.All(into, s => Assert.Equal(1, s.E));
        Assert.Equal(0.125f, into[^1].Color[0], 0.02f); // 0.1 instead of 0.8
        Assert.True(into.Zip(into.Skip(1)).All(p => p.Second.Color[0] < p.First.Color[0]) && into.Count is > 3 and < 15, $"fades, without a message for every frame: {into.Count}");
        Assert.Empty(Run(2, _ => [[1, 7, -300, 0, 40, 0, 0, 0, 1]]));
        Assert.Equal(1f, Run(1, _ => [[1, 7, 300, 0, 40, 0, 0, 0, 1]]).Single().Color[0], 0.02f); // far away at once: no fading
        Assert.Empty(Run(1, _ => [[1, 7, 300, 0, -40, 0, 0, 0, 1]])); // in the ground nothing is known: stays
    }

    [Fact]
    public void SavedLightIsTheSameLight()
    {
        var light = Rooms(0.8f);
        var walls = new BspTree { Planes = Planes, Nodes = Nodes, Leaves = [], LeafBrushes = [], Lights = [], Ambient = [], SkyFaces = [] };
        var back = System.Text.Json.JsonSerializer.Deserialize<LightData>(System.Text.Json.JsonSerializer.Serialize(light))!.Tree(walls)!;
        Assert.Equal(0.8f, back.LightAt(new(10, 5, 5), _ => true)!.Mean.X, 3);
        Assert.Equal(0.1f, back.LightAt(new(-10, 5, 5), _ => true)!.Mean.X, 3);
        Assert.True(back.IsSolid(new(0, 0, -5)));
        Assert.Null((light with { Children = [] }).Tree(walls));
    }
}
