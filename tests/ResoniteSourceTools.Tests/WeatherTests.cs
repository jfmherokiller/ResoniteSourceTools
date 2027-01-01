using System.Numerics;
using System.Text;
using SharpGLTF.Schema2;
using SourceEntities;
using SourceFormats;
using SourceGltf;
using SourceImport;
using SourcePack.Base;
using SourcePacks.Logic;

/// <summary>Fog, colour correction, wind, rain, pushes and flares (owner, 2026-12-31 18:48).</summary>
public class WeatherTests
{
    static MapLogicData Data(string entities)
    {
        var bsp = MapWorldTests.World(MapWorldTests.Worldspawn + entities);
        return MapLogicData.Create(BspFile.Read(new MemoryStream(bsp)), EntityLump.Read(new MemoryStream(bsp)), ["hl2"], _ => null) with { Nodes = [] };
    }

    static MapLogic Map(string entities) { var l = new MapLogic(Data(entities)); l.Describe(); return l; }

    static List<MapLogic.Output> Run(MapLogic l, double seconds, Vector3 at = default, Vector3? look = null)
    {
        var all = new List<MapLogic.Output>();
        for (var t = 0.0; t < seconds - 1e-6; t += 0.1)
            all.Add(l.Step(new(0.1, [[7, at.X, at.Y, at.Z]], []) { Views = look is { } w ? [[7, at.X, at.Y, at.Z + 64, w.X, w.Y, w.Z]] : [] }));
        return all;
    }

    static float Density(float[][] shells, float at) => 1 - shells.Where(s => s[0] <= at).Aggregate(1f, (left, s) => left * (1 - s[1]));

    [Theory]
    [InlineData(500, 4000, 1)]
    [InlineData(1, 15000, 0.3f)]
    [InlineData(-2000, 1200, 1)] // begins behind the eyes
    [InlineData(400, 20000, 0.6f)] // bm_c0a0b
    public void ShellsAreAsDenseAsTheFog(float start, float end, float most)
    {
        var shells = MapLogic.ShellsOf(new(true, start, end, most, Vector3.One, Vector3.One));
        Assert.InRange(shells.Length, 1, 20);
        // The engine squares it at the very end.
        static float Engine(float factor) => factor * factor;
        Assert.Equal(Engine(most), Density(shells, 1e6f), 2);
        for (var d = 20f; d < 20000; d *= 1.3f)
            Assert.InRange(Density(shells, d) - Engine(MathF.Min(most, Math.Clamp((d - start) / (end - start), 0, 1))), -0.03f, 0.03f);
        Assert.Empty(MapLogic.ShellsOf(new(false, start, end, most, default, default)));
        Assert.Empty(MapLogic.ShellsOf(new(true, start, end, 0, default, default)));
        Assert.Equal(0.01f, Density(MapLogic.ShellsOf(new(true, 1536, 6144, 0.1f, default, default)), 1e6f), 0.001f); // bm_c0a0a: 1%, not 10
    }

    [Fact]
    public void FogIsTheMastersAndCanBeChanged()
    {
        const string Kind = "\"classname\" \"env_fog_controller\" \"fogenable\" \"1\" \"fogmaxdensity\" \"1\" \"fogstart\" \"100\"";
        var l = Map("{ " + Kind + """ "targetname" "a" "fogend" "1000" "fogcolor" "255 0 0" }""" + "\n{ " + Kind + """ "targetname" "b" "fogend" "2000" "fogcolor" "0 255 0" "spawnflags" "1" "foglerptime" "2" }""");
        var first = Assert.Single(Run(l, 1).SelectMany(o => o.Fogs));
        Assert.Equal((7, 0f, 1f), (first.Player, first.Color[0], first.Color[1]));
        Assert.InRange(first.Shells[^1][0], 1900, 2000);

        l.World.Input("b", "SetEndDistLerpTo", "500");
        l.World.Input("b", "StartFogTransition");
        var moving = Run(l, 3).SelectMany(o => o.Fogs).ToList();
        Assert.InRange(moving.Count, 5, 12); // five times a second at most
        Assert.InRange(moving[^1].Shells[^1][0], 480, 500);

        l.World.Input("!player", "SetFogController", "a");
        Assert.Equal(1, Run(l, 1).SelectMany(o => o.Fogs).Last().Color[0]);
        l.World.Input("a", "TurnOff");
        Assert.Empty(Run(l, 1).SelectMany(o => o.Fogs).Last().Shells);
    }

    [Fact]
    public void WithoutAMasterTheLastOneSwitchedOnCounts()
    {
        var l = Map("""
            { "classname" "env_fog_controller" "targetname" "a" "fogenable" "1" "fogend" "1000" "fogcolor" "255 0 0" }
            { "classname" "env_fog_controller" "targetname" "b" "fogenable" "0" "fogend" "1000" "fogcolor" "0 0 255" }
            """);
        Assert.Equal(1, Run(l, 1).SelectMany(o => o.Fogs).Last().Color[0]);
        l.World.Input("b", "TurnOn");
        Assert.Equal(1, Run(l, 1).SelectMany(o => o.Fogs).Last().Color[2]);
    }

    [Fact]
    public void FogWithTwoColoursDependsOnWhereOneLooks()
    {
        var l = Map("""{ "classname" "env_fog_controller" "fogenable" "1" "fogend" "1000" "fogblend" "1" "fogdir" "1 0 0" "fogcolor" "255 0 0" "fogcolor2" "0 0 255" }""");
        Assert.True(l.Describe().Looks);
        Assert.Equal([1, 0, 0], Run(l, 0.5, look: Vector3.UnitX).SelectMany(o => o.Fogs).Last().Color);
        Assert.Equal([0, 0, 1], Run(l, 0.5, look: -Vector3.UnitX).SelectMany(o => o.Fogs).Last().Color);
        Assert.Empty(Run(l, 1, look: new(-1, 0.05f, 0)).SelectMany(o => o.Fogs)); // hardly turned
    }

    static byte[] Table(Func<int, int, int, (int, int, int)> of, bool blueFirst = false)
    {
        var t = new List<byte>();
        for (var c = 0; c < 32; c++) for (var b = 0; b < 32; b++) for (var a = 0; a < 32; a++)
        {
            var (x, y, z) = blueFirst ? of(c, b, a) : of(a, b, c);
            t.AddRange([(byte)x, (byte)y, (byte)z]);
        }
        return [.. t];
    }

    [Fact]
    public void ColourTablesAreMixedByWeight()
    {
        // More red everywhere; written both ways round it ends up the same.
        static (int, int, int) Warm(int r, int g, int b) => (Math.Min(255, r * 8 + 20), g * 8, b * 7);
        Assert.Equal(Table(Warm), MapGrades.InOrder(Table(Warm)));
        Assert.Equal(Table(Warm), MapGrades.InOrder(Table(Warm, blueFirst: true)));

        var folder = Path.Combine(Path.GetTempPath(), $"rst-{Guid.NewGuid():N}");
        try
        {
            using var fs = ModelTests.MountMemory(new() { ["materials/colorcorrection/warm.raw"] = Table(Warm), ["scripts/colorcorrection/office_cc.raw"] = Table((r, g, b) => (r * 8, g * 8, b * 8)), ["scripts/bad.raw"] = [1, 2, 3] });
            var data = Data("""
                { "classname" "color_correction" "targetname" "all" "filename" "materials\ColorCorrection\warm.raw" "minfalloff" "-1" "maxfalloff" "-1" "fadeInDuration" "2" "fadeOutDuration" "2" "StartDisabled" "1" "maxweight" "1" }
                { "classname" "color_correction" "targetname" "room" "filename" "office_cc" "minfalloff" "100" "maxfalloff" "300" "maxweight" "1" "origin" "5000 0 0" }
                { "classname" "color_correction" "filename" "scripts/bad.raw" }
                { "classname" "color_correction" "filename" "nowhere.raw" }
                """);
            var gaps = new GapList();
            var grades = MapGrades.Read(data.Lump(), fs, "m", folder, gaps);
            Assert.Equal(2, grades.Files.Length);
            Assert.All(grades.Files, f => Assert.True(File.Exists(Path.Combine(folder, f))));
            Assert.Equal(2, gaps.All.Count);

            var l = new MapLogic(data with { Grades = grades });
            Assert.Equal(grades.Files, l.Describe().Grades);
            Assert.Empty(Run(l, 1).SelectMany(o => o.Grades));
            l.World.Input("all", "Enable");
            var seen = Run(l, 3).SelectMany(o => o.Grades).ToList();
            Assert.Contains(seen, g => g is { A: -1, B: 0, Mix: > 0.4f and < 0.6f }); // half way: half as it is, half warm
            Assert.Equal((0, 0), (seen[^1].A, seen[^1].B));
            // In the middle of the other one's edge the two weigh 1 and 0.5.
            var both = Run(l, 0.5, new(5200, 0, 0)).SelectMany(o => o.Grades).Last();
            Assert.Equal((0, 1), (both.A, both.B));
            Assert.Equal(0.333f, both.Mix, 2);
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }

    [Fact]
    public void WindBlowsInGusts()
    {
        var l = Map("""
            { "classname" "env_wind" "angles" "0 90 0" "minwind" "20" "maxwind" "20" "mingust" "100" "maxgust" "100" "mingustdelay" "2" "maxgustdelay" "0" "gustduration" "3" "gustdirchange" "0" "OnGustStart" "lamp,Disable,,0,-1" "OnGustEnd" "lamp,Enable,,0,-1" }
            { "classname" "func_brush" "targetname" "lamp" "model" "*1" }
            """);
        var wind = l.World.Entities.Select(e => e.Logic).OfType<WindLogic>().Single();
        Run(l, 1);
        Assert.Equal(new Vector3(0, 20, 0), wind.Velocity, (a, b) => Vector3.Distance(a, b) < 0.1f);
        Assert.Contains(l.World.Find("lamp")!.Source!.Index, Run(l, 2.5).SelectMany(o => o.Hide));
        Assert.Equal(100, wind.Velocity.Length(), 1f);
        Run(l, 2);
        Assert.InRange(wind.Velocity.Length(), 60, 99); // it dies down slowly
    }

    [Fact]
    public void RainFallsOnlyAroundPeople()
    {
        // Brush model 1 is 10 x 64 x 128 here, so the cloud is made bigger by hand.
        var data = Data("""{ "classname" "func_precipitation" "targetname" "rain" "model" "*1" "preciptype" "4" "renderamt" "50" }""" + "\n" + """{ "classname" "env_wind" "minwind" "300" "maxwind" "300" "mingustdelay" "100" }""");
        data = data with { Brushes = new() { [1] = data.Brushes[1] with { Mins = [-3000, -3000, 0], Maxs = [3000, 3000, 1000] } } };
        var wanted = MapParticles.Wanted(data).ToList();
        Assert.Contains("precipitation 0 50 400", wanted);
        var l = new MapLogic(data with { Particles = new() { Systems = [new("x") { Life = [1, 1] }], Effects = wanted.ToDictionary(w => w, _ => new[] { new MapParticles.Part(0, 0) }) } });
        l.Describe();
        var started = Run(l, 1, new(0, 0, 10)).SelectMany(o => o.Effects).ToList();
        Assert.InRange(started.Count, 6, 16);
        Assert.All(started, e => Assert.Equal((true, 410f), (e.Start, e.Map[2])));
        var down = Vector3.Transform(-Vector3.UnitZ, new Quaternion(started[0].MapTurn[0], started[0].MapTurn[1], started[0].MapTurn[2], started[0].MapTurn[3]));
        Assert.InRange(down.X / -down.Z, 0.45f, 0.55f); // 300 to the side for every 600 down
        var later = Run(l, 1, new(2800, 2800, 10)).SelectMany(o => o.Effects).ToList();
        Assert.Equal(started.Count, later.Count(e => !e.Start));
        Assert.Contains(later, e => e.Start);
        l.World.Input("rain", "Kill");
        Assert.All(Run(l, 1, new(2800, 2800, 10)).SelectMany(o => o.Effects), e => Assert.False(e.Start));
    }

    [Fact]
    public void PushesAreForPlayersAndThings()
    {
        var l = Map("""
            { "classname" "trigger_push" "targetname" "always" "model" "*1" "origin" "1000 0 0" "pushdir" "0 90 0" "speed" "40" "spawnflags" "1" "StartDisabled" "1" }
            { "classname" "trigger_push" "targetname" "once" "model" "*1" "pushdir" "-90 0 0" "speed" "125" "spawnflags" "129" }
            { "classname" "trigger_push" "targetname" "things" "model" "*1" "spawnflags" "8" }
            """);
        int Index(string name) => l.World.Entities.First(e => e.Get("targetname") == name).Source!.Index;
        var (always, once) = (Index("always"), Index("once"));
        var p = l.Describe().Pushes.ToDictionary(x => x.E);
        Assert.Equal(new Vector3(0, 40, 0), new Vector3(p[always].Velocity), (a, b) => Vector3.Distance(a, b) < 0.01f);
        Assert.Equal(new Vector3(0, 0, 125), new Vector3(p[once].Velocity), (a, b) => Vector3.Distance(a, b) < 0.01f);
        Assert.Equal([1100, 0, 0], p[always].Mins);
        Assert.Empty(Run(l, 1, new(0, 0, 500)).SelectMany(o => o.Pushes)); // off, waiting, and not for players
        l.World.Input("always", "Enable");
        Assert.Equal([always, 1], Assert.Single(Run(l, 0.5, new(0, 0, 500)).SelectMany(o => o.Pushes)));
        var walked = Run(l, 1, new(105, 30, 10)).SelectMany(o => o.Pushes).ToList();
        Assert.Equal([[once, 1], [once, 0]], walked); // and it's gone
    }

    [Fact]
    public void FlaresLookAsBigFromEverywhereAndFade()
    {
        var data = Data("""{ "classname" "env_lightglow" "targetname" "f" "origin" "0 0 64" "HorizontalGlowSize" "10" "VerticalGlowSize" "10" "MinDist" "0" "MaxDist" "100" "OuterMaxDist" "500" "rendercolor" "255 128 0" }""");
        var index = data.Lump().Entities.Single(e => e.ClassName == "env_lightglow").Index;
        var l = new MapLogic(data with { Glows = [index] });
        l.Describe();
        Assert.Empty(Run(l, 1, new(900, 0, 0)).SelectMany(o => o.Lit.Concat(o.Tints.Select(t => t.Lead)))); // too far
        var near = Run(l, 1, new(100, 0, 0));
        Assert.Contains(index, near.SelectMany(o => o.Lit));
        var tint = near.SelectMany(o => o.Tints).Last();
        Assert.Equal((1f, 1f), (tint.Size, tint.Color![0]));
        tint = Run(l, 1, new(300, 0, 0)).SelectMany(o => o.Tints).Last();
        Assert.Equal(3, tint.Size, 2);
        Assert.Equal(MathF.Pow(0.5f, 1 / 2.2f), tint.Color![0], 2);
        Assert.Contains(index, Run(l, 1, new(900, 0, 0)).SelectMany(o => o.Unlit));
    }
}

/// <summary>env_projectedtexture.</summary>
public partial class BspLightingTests
{
    static (Vector3 At, float Light)[] Spotted(string more, out IReadOnlyList<int> styles, string? entities = null)
    {
        var data = Lighting(1, (_, _, _, _) => ((byte)0, (byte)0, (byte)0, (sbyte)0));
        var lamp = """{ "classname" "env_projectedtexture" "origin" "20 32 40" "angles" "90 0 0" "lightfov" "40" "farz" "200" "lightcolor" "255 255 255 255" """ + more + " }\n";
        if (entities is not null) lamp = entities;
        using var fs = ModelTests.MountMemory(new() { ["maps/quad.bsp"] = LitQuad(0xFFFFFF00, 8, data, entities: lamp) });
        var path = Path.Combine(Path.GetTempPath(), $"rst-{Guid.NewGuid():N}.glb");
        try
        {
            var exporter = new GltfExporter(fs, new() { MaxTextureSize = 64, Lighting = BakedLighting.VertexColors, EntityNodes = true, Scale = 1 });
            Assert.True(exporter.AddMap("maps/quad.bsp"));
            exporter.Save(path);
            styles = entities is null ? exporter.Projected : exporter.Lamps;
            bool IsLamp(Node? n) => n is not null && ((n.Name?.StartsWith(GltfExporter.LampNode) == true || n.Name == "lamps") || IsLamp(n.VisualParent));
            return [.. ModelRoot.Load(path).LogicalNodes.Where(n => n.Mesh is not null && IsLamp(n)).SelectMany(n => n.Mesh.Primitives).SelectMany(p =>
                p.GetVertexAccessor("POSITION").AsVector3Array().Zip(p.GetVertexAccessor("COLOR_0").AsColorArray(), (v, c) => (new Vector3(v.X, -v.Z, v.Y), c.X)))];
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void ProjectedLightsMakeASpotOnTheFloor()
    {
        var spot = Spotted("", out var styles);
        Assert.InRange(Assert.Single(styles), GltfExporter.ProjectedStyles, GltfExporter.ProjectedStyles + 10);
        var bright = spot.Where(v => v.Light > 0.1f).ToList();
        Assert.NotEmpty(bright);
        // 40 above the floor and 20 degrees to each side: within 14.6 units.
        Assert.All(bright, v => Assert.InRange(Vector2.Distance(new(v.At.X, v.At.Y), new(20, 32)), 0, 21));
        Assert.Contains(bright, v => Vector2.Distance(new(v.At.X, v.At.Y), new(20, 32)) < 8);
        Assert.Empty(Spotted("\"farz\" \"30\"", out styles)); // doesn't get there
        Assert.Empty(styles);
        Assert.Empty(Spotted("\"parentname\" \"lift\"", out _)); // moving ones aren't done
    }

    /// <summary>newLight_*: what Black Mesa's rooms have besides the light baked into the map.</summary>
    [Fact]
    public void BlackMesasOwnLampsLightTheFloor()
    {
        static string Lamp(string cls, string more) => $$"""{ "classname" "{{cls}}" "origin" "20 32 40" "Range" "100" "Intensity" "800" "LightColor" "255 0 0 1" {{more}} }""" + "\n";
        const string Switch = """{ "classname" "logic_relay" "OnTrigger" "lamp,TurnOn,,0,-1" }""" + "\n";
        var always = Spotted("", out var styles, Lamp("newLight_Point", "\"Enabled\" \"1\""));
        Assert.Empty(styles); // nobody switches it
        var below = always.MinBy(v => Vector2.Distance(new(v.At.X, v.At.Y), new(20, 32)));
        // 800 / (40² + 24²), nearly unfaded.
        Assert.InRange(below.Light, 0.25f, 0.38f);
        Assert.All(always, v => Assert.True(v.Light <= below.Light + 0.05f));
        Assert.Empty(Spotted("", out styles, Lamp("newLight_Point", "\"Enabled\" \"0\""))); // off for good
        var switched = Spotted("", out styles, Lamp("newLight_Point", "\"Enabled\" \"0\" \"targetname\" \"lamp\"") + Switch);
        Assert.NotEmpty(switched);
        Assert.True(Assert.Single(styles) >= GltfExporter.ProjectedStyles);
        // A spot of 40 degrees pointing down, which is -90 for these.
        var spot = Spotted("", out _, Lamp("newLight_Spot", "\"Enabled\" \"1\" \"angles\" \"-90 0 0\" \"theta\" \"30\" \"phi\" \"40\""));
        Assert.NotEmpty(spot);
        Assert.All(spot.Where(v => v.Light > 0.02f), v => Assert.InRange(Vector2.Distance(new(v.At.X, v.At.Y), new(20, 32)), 0, 15));
        Assert.Empty(Spotted("", out _, Lamp("newLight_Spot", "\"Enabled\" \"1\" \"angles\" \"90 0 0\"")));
    }
}
