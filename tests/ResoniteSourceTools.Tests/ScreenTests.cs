using System.Text;
using SourceFormats;
using SourceGltf;
using SourceImport;



/// <summary>Dr. Breen on the big screens of Half-Life 2's station: a camera in a small room below films him, func_monitors show it, and a microphone carries his voice there.</summary>
public partial class MapWorldTests
{
    const string Broadcast = """
        { "classname" "func_monitor" "targetname" "big" "model" "*1" "origin" "300 0 0" "target" "breen" }
        { "classname" "func_monitor" "targetname" "small" "model" "*1" "origin" "9000 0 0" "target" "lab" "StartDisabled" "1" }
        { "classname" "point_camera" "targetname" "breen" "origin" "0 0 -900" "angles" "0 90 0" "FOV" "20" }
        { "classname" "point_camera" "targetname" "lab" "origin" "0 500 -900" "FOV" "40" "spawnflags" "1" }
        { "classname" "env_microphone" "targetname" "mic" "origin" "300 0 100" "target" "desk" "SpeakerName" "loud" "MaxRange" "360" }
        { "classname" "info_target" "targetname" "desk" "origin" "0 50 -900" }
        { "classname" "info_target" "targetname" "loud" "origin" "320 0 90" }
        { "classname" "ambient_generic" "targetname" "voice" "origin" "0 80 -900" "message" "breen.wav" "spawnflags" "48" "health" "10" }
        { "classname" "ambient_generic" "targetname" "elsewhere" "origin" "0 5000 -900" "message" "breen.wav" "spawnflags" "49" "health" "10" }
        """;

    static MapLogic Station(string more = "")
    {
        var bsp = World(Worldspawn + Broadcast + more);
        var data = MapLogicData.Create(BspFile.Read(new MemoryStream(bsp)), SourceEntities.EntityLump.Read(new MemoryStream(bsp)), ["hl2"], _ => null);
        var sounds = data.Sounds with { Files = [new("breen.wav", 5, false, "x.wav")], Entries = new() { ["breen.wav"] = new([0], [1, 1], [100, 100], [75, 75], false) } };
        return new(data with { Sounds = sounds });
    }

    static List<MapLogic.Output> Watch(MapLogic l, double seconds, float x)
    {
        var all = new List<MapLogic.Output>();
        for (var t = 0.0; t < seconds - 1e-9; t += 0.05) all.Add(l.Step(new(0.05, [[0, x, 0, 0]], [])));
        return all;
    }

    [Fact]
    public void CamerasFilmWhileSomebodyIsNearAScreen()
    {
        var l = Station();
        var setup = l.Describe();
        Assert.Equal([(3, 20f), (4, 40f)], setup.Films.Select(f => (f.E, f.Fov)));
        Assert.True(MathF.Abs(setup.Films[0].Forward[1] - 1) < 0.001f && setup.Films[0].Up[2] > 0.999f);
        Assert.Equal([[1, 3], [2, 4]], setup.Screens);
        Assert.Empty(Watch(l, 0.5, -6000).SelectMany(o => o.Films)); // too far away to see it
        Assert.Equal([[3f, 20f]], Watch(l, 0.5, 0).SelectMany(o => o.Films));
        Assert.Equal([[3f, 0f]], Watch(l, 0.5, -6000).SelectMany(o => o.Films));
        // The other camera takes over, as when Barney's screen shows Kleiner's lab.
        Watch(l, 0.2, 0);
        l.World.Input("lab", "SetOnAndTurnOthersOff");
        l.World.Input("small", "Enable");
        var over = Watch(l, 0.5, 8000);
        Assert.Equal([[3f, 0f], [4f, 40f]], over.SelectMany(o => o.Films).OrderBy(f => f[0]));
        Assert.Contains(2, over.SelectMany(o => o.Show));
        l.World.Input("small", "SetCamera", "breen");
        l.World.Input("breen", "SetOn");
        l.World.Input("breen", "ChangeFOV", "60 1");
        over = Watch(l, 2, 8000);
        Assert.Equal([[2, 3]], over.SelectMany(o => o.Screens));
        Assert.Equal(60, over.SelectMany(o => o.Films).Last(f => f[0] == 3)[1], 0.1f);
    }

    [Fact]
    public void MicrophonesCarrySoundsToTheirSpeakers()
    {
        var l = Station();
        Watch(l, 0.2, 0);
        l.World.Input("voice", "PlaySound");
        var heard = Watch(l, 0.2, 300).SelectMany(o => o.Sounds).Where(s => s.Start).ToList();
        Assert.Contains(heard, s => s.Map is [320, 0, 90]);
        l.World.Input("voice", "StopSound");
        Assert.Contains(Watch(l, 0.2, 300).SelectMany(o => o.Sounds), s => s.Stop && s.Map is [320, 0, 90]);
        // Too far from the microphone, or it is off.
        l.World.Input("elsewhere", "PlaySound");
        l.World.Input("mic", "Disable");
        l.World.Input("voice", "PlaySound");
        Assert.DoesNotContain(Watch(l, 0.2, 300).SelectMany(o => o.Sounds), s => s.Map is [320, 0, 90]);
    }

    [Theory]
    [InlineData("\"$additive\" \"1\"", GltfMaterials.LightScreenNode)]
    [InlineData("", GltfMaterials.ScreenNode)]
    public void ScreensAreMarkedAndKeepTheirColour(string more, string node)
    {
        var models = Pack(0f, 0f, -16f, 110f, 64f, 128f, 0f, 0f, 0f, 0, 0, 0, 100f, 0f, 0f, 110f, 64f, 128f, 0f, 0f, 0f, 2, 0, 1);
        var bsp = World(Worldspawn + "{ \"classname\" \"func_monitor\" \"model\" \"*1\" }\n", more: new() { [BspLumpId.Models] = (0, models) });
        var files = new Dictionary<string, byte[]>
        {
            ["materials/dev/dev_measuregeneric01.vmt"] = Encoding.ASCII.GetBytes($$"""
                "UnlitTwoTexture"
                {
                "$basetexture" "_rt_Camera"
                {{more}}
                "Proxies" { "Sine" { "resultVar" "$color[0]" "sinemin" ".2" "sinemax" ".3" } }
                }
                """),
        };
        var (gltf, _) = Export(bsp, new() { Screens = true, SplitTransparent = true, Lighting = BakedLighting.VertexColors }, files);
        var screen = gltf.LogicalNodes.Single(n => n.Mesh is not null);
        Assert.Equal(node, screen.Name);
        Assert.Equal(0.25f, screen.Mesh.Primitives.Single().Material.FindChannel("BaseColor")!.Value.Color.X, 0.001f);
        // In the first tile, wherever the map put it.
        var uv = screen.Mesh.Primitives.Single().GetVertexAccessor("TEXCOORD_0").AsVector2Array();
        Assert.InRange((uv.Min(t => t.X) + uv.Max(t => t.X)) / 2, 0, 1);
        Assert.InRange((uv.Min(t => t.Y) + uv.Max(t => t.Y)) / 2, 0, 1);
        // Hosts that can't film get a dark one.
        (gltf, _) = Export(bsp, new() { SplitTransparent = true, Lighting = BakedLighting.VertexColors }, files);
        Assert.True(gltf.LogicalNodes.Single(n => n.Mesh is not null).Mesh.Primitives.Single().Material.FindChannel("BaseColor")!.Value.Color.X < 0.05f);
    }
}
