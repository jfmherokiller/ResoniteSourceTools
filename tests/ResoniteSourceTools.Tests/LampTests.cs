using System.Numerics;
using System.Text.Json;
using SharpGLTF.Schema2;
using SourceEntities;
using SourceFormats;
using SourceGltf;
using SourceImport;

/// <summary>Lamps that a map switches: what they light is apart from the rest, and the logic says when it shows. From infra_c2_m1_reserve1 (owner, 2026-12-31).</summary>
public partial class BspLightingTests
{
    const string Named = """{ "classname" "light" "targetname" "plant_lights" "style" "32" "spawnflags" "1" "origin" "0 0 50" }""" + "\n";
    const string Switch = """{ "classname" "logic_relay" "OnTrigger" "plant_*,TurnOn,,0,-1" }""";

    static (float Base, float[] Lamps, IReadOnlyList<int> Styles) Baked(string entities, bool nodes = true)
    {
        // Style 0 gives 40, the lamp 100 on top.
        var data = Lighting(2, (s, _, _, _) => s == 0 ? ((byte)40, (byte)40, (byte)40, (sbyte)0) : ((byte)100, (byte)100, (byte)100, (sbyte)0));
        using var fs = ModelTests.MountMemory(new() { ["maps/quad.bsp"] = LitQuad(0xFFFF2000, 8, data, entities: entities) });
        var path = Path.Combine(Path.GetTempPath(), $"rst-{Guid.NewGuid():N}.glb");
        try
        {
            var exporter = new GltfExporter(fs, new() { MaxTextureSize = 64, Lighting = BakedLighting.VertexColors, EntityNodes = nodes });
            Assert.True(exporter.AddMap("maps/quad.bsp"));
            exporter.Save(path);
            var gltf = ModelRoot.Load(path);
            float Light(Node n) => n.Mesh.Primitives.SelectMany(p => p.GetVertexAccessor("COLOR_0").AsColorArray()).Max(c => c.X);
            bool IsLamp(Node? n) => n is not null && (n.Name?.StartsWith(GltfExporter.LampNode) == true || IsLamp(n.VisualParent));
            var lit = gltf.LogicalNodes.Where(n => n.Mesh is not null).ToLookup(IsLamp, Light);
            return (Assert.Single(lit[false]), [.. lit[true]], exporter.Lamps);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void LightThatIsSwitchedIsApart()
    {
        var (always, lamps, styles) = Baked(Named + Switch);
        Assert.Equal([32], styles);
        var lamp = Assert.Single(lamps);
        Assert.True(lamp > always * 1.5f, $"{lamp} over {always}");
        // The same without the lamp's own spawnflag: only what shows at first differs, and the logic says that.
        Assert.Equal(always, Baked(Named.Replace("\"spawnflags\" \"1\"", "\"spawnflags\" \"0\"") + Switch).Base);
    }

    [Fact]
    public void LightNothingSwitchesStaysInTheMap()
    {
        var off = Baked(Named);
        Assert.Empty(off.Styles);
        Assert.Empty(off.Lamps);
        var on = Baked(Named.Replace("\"spawnflags\" \"1\"", "\"spawnflags\" \"0\""));
        Assert.Empty(on.Lamps);
        Assert.True(on.Base > off.Base);
        Assert.Empty(Baked(Named + Switch, nodes: false).Lamps); // a file for elsewhere, where nothing would switch it
    }
}

public sealed class LampTests
{
    // A closed room of 64 x 64 x 128 units at the origin: past each of its six sides is solid.
    static readonly byte[] Room = [.. new[] { 2, 3, 4, 5, 12, 13 }.SelectMany((plane, i) =>
        new[] { plane, -1, i == 5 ? -2 : i + 1, 0, 0, 0, 0, 0 }.SelectMany(BitConverter.GetBytes))];

    static MapLogic Map(string entities, bool hdr = false, string pack = "infra", int[]? lamps = null, bool room = false)
    {
        var bsp = MapWorldTests.World(MapWorldTests.Worldspawn + entities, more: room ? new() { [BspLumpId.Nodes] = (0, Room) } : null);
        var file = BspFile.Read(new MemoryStream(bsp));
        var data = MapLogicData.Create(file, EntityLump.Read(new MemoryStream(bsp)), [pack], _ => null);
        return new(data with { Lamps = lamps ?? [], HdrLight = hdr, Light = LightData.Of(BspTree.Read(file, BspGeometry.Read(file)), _ => true, new Dictionary<int, MovableLight>()) });
    }

    static List<MapLogic.Output> Run(MapLogic l, double seconds)
    {
        var all = new List<MapLogic.Output>();
        for (var t = 0.0; t < seconds - 1e-9; t += 0.05) all.Add(l.Step(new(0.05, [[0, 32, 32, 0]], [])));
        return all;
    }

    [Fact]
    public void LampsAreTurnedOnAndOff()
    {
        var l = Map("""
            { "classname" "light" "targetname" "hall" "style" "32" "spawnflags" "1" }
            { "classname" "light_spot" "targetname" "hall" "style" "32" "spawnflags" "1" }
            { "classname" "light" "targetname" "desk" "style" "33" }
            """, lamps: [32, 33]);
        Assert.Equal([(32, 0), (33, 1)], l.Describe().Lamps.Select(a => (a[0], a[1])));
        (int, int)[] After(string target, string input, string value = "")
        {
            l.World.Input(target, input, value);
            return [.. Run(l, 0.2).SelectMany(o => o.Lamps).Select(a => (a[0], a[1]))];
        }
        Assert.Equal([(32, 1)], After("hall", "TurnOn"));
        Assert.Empty(After("hall", "TurnOn")); // already is
        Assert.Equal([(33, 0)], After("desk", "Toggle"));
        Assert.Equal([(33, 1)], After("desk", "SetPattern", "mmamm")); // flickering counts as on
        Assert.Equal([(33, 0)], After("desk", "FadeToPattern", "a"));
    }

    const string Reserve = """
        { "classname" "env_tonemap_controller" "targetname" "t" }
        { "classname" "logic_auto" "OnMapSpawn" "t,SetAutoExposureMin,1,0,-1" "OnMapSpawn" "t,SetAutoExposureMax,2.5,0,-1" }
        """;

    [Theory]
    [InlineData(true, "infra", true, 2.5f)]  // little light and no sky: as bright as the map allows
    [InlineData(true, "infra", false, 1.58f)] // under the open sky
    [InlineData(false, "infra", true, 1.58f)] // light for screens is as it should look
    [InlineData(true, "bms", true, 1.58f)]
    public void DarkRoomsAreShownBrighter(bool hdr, string pack, bool room, float expected)
    {
        var l = Map(Reserve, hdr, pack, room: room);
        Assert.Equal(expected, Run(l, 6).Select(o => o.Exposure).OfType<float>().Last(), 2);
    }

    [Fact]
    public void ExposureSurvivesOddLimits()
    {
        var l = Map(Reserve.Replace("Min,1", "Min,0").Replace("Max,2.5", "Max,0"), true, room: true);
        var told = Run(l, 6).Select(o => o.Exposure).OfType<float>().ToList();
        Assert.All(told, e => Assert.InRange(e, 1, 4)); // not NaN
        Assert.Equal(1, told[^1], 2);
    }

    [Fact]
    public void LogicOfLampsSurvivesTheFile()
    {
        var l = JsonSerializer.Deserialize<MapLogicData>(JsonSerializer.Serialize(new MapLogicData([], [], [], []) { Lamps = [32, 40], HdrLight = true }))!;
        Assert.Equal([32, 40], l.Lamps);
        Assert.True(l.HdrLight);
    }
}
