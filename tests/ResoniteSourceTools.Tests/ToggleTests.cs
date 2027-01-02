using System.Text;
using SourceEntities;
using SourceFormats;
using SourceGltf;
using SourceImport;
using SourcePack.Base;
using SourcePacks.Logic;

/// <summary>Signs that change their picture, ropes that break, steam whose numbers change (owner, 2027-01-01: "keep going on the easy targets").</summary>
public partial class MapWorldTests
{
    [Fact]
    public void ASignByTheDoorChangesItsPictureAndARopeBreaks()
    {
        var bsp = World(Worldspawn + """
            { "classname" "func_brush" "targetname" "sign" "model" "*1" "origin" "0 0 0" }
            { "classname" "env_texturetoggle" "targetname" "toggle" "target" "sign" }
            { "classname" "move_rope" "targetname" "rope" "NextKey" "end" "origin" "10 10 60" "Breakable" "1" "Slack" "150" "RopeMaterial" "a" }
            { "classname" "keyframe_rope" "targetname" "end" "origin" "50 10 60" }
            { "classname" "logic_auto" "OnMapSpawn" "toggle,SetTextureIndex,1,0.5,-1" "OnMapSpawn" "toggle,SetTextureIndex,0,1,-1" "OnMapSpawn" "rope,Break,,1.5,-1" }
            """, more: new() { [BspLumpId.Models] = (0, Pack(0f, 0f, -16f, 110f, 64f, 128f, 0f, 0f, 0f, 0, 0, 0, 100f, 0f, 0f, 110f, 64f, 128f, 0f, 0f, 0f, 2, 0, 1)) }); // the face is the brush's
        // Every texture of the map is one a toggle has a say in.
        var g = BspGeometry.Read(BspFile.Read(new MemoryStream(bsp)));
        var files = g.TexDatas.Select(t => t.Name.ToLowerInvariant()).Distinct().ToDictionary(n => $"materials/{n}.vmt", _ => Encoding.ASCII.GetBytes(
            "LightmappedGeneric\n{\n$basetexture a\nProxies\n{\nToggleTexture\n{\ntoggleTextureVar $basetexture\ntoggleTextureFrameNumVar $frame\n}\n}\n}\n"));
        files["materials/a.vmt"] = "UnlitGeneric\n{\n$basetexture a\n}\n"u8.ToArray();
        files["materials/a.vtf"] = MotionTests.Picture(2, 100, 20, 20, 255);
        var lump = EntityLump.Read(new MemoryStream(bsp));
        var wanted = MapSequences.Read(lump, MapLogicData.PacksOf(["base"]));
        Assert.Equal([0, 1], wanted.LooksOf(lump.Entities[1])!);
        MapLogicData data = null!;
        var (gltf, _) = Export(bsp, new() { EntityNodes = true, Decals = true, Lighting = BakedLighting.VertexColors, EntityLooks = wanted.LooksOf }, files,
            x => data = MapLogicData.Create(BspFile.Read(new MemoryStream(bsp)), lump, ["base"], _ => null).With(x));
        var looks = gltf.LogicalNodes.Where(n => n.Name?.StartsWith(GltfExporter.SkinNode, StringComparison.Ordinal) == true).Select(n => $"{n.VisualParent.Name.Split('#')[1]}: {n.Name}").Order();
        Assert.Equal(["1: source skin 0", "1: source skin 1", "3: source skin 0", "3: source skin 1"], looks);

        var l = new MapLogic(data);
        Assert.Equal(2, l.Describe().Skins.Length);
        var told = new List<string>();
        for (var i = 0; i < 60; i++) told.AddRange(l.Step(new(0.05, [[0, 900, 900, 0]], [])).Skins.Select(s => $"{s[0]} {s[1]}"));
        Assert.Equal(["1 1", "1 0", "3 1"], told);
    }

    [Fact]
    public void SteamChangesAllItsNumbersAtOnce()
    {
        var map = """
            { "classname" "env_steam" "targetname" "jet" "InitialState" "1" "Speed" "120" }
            { "classname" "logic_auto" "OnMapSpawn" "jet,Speed,80,1,-1" "OnMapSpawn" "jet,JetLength,50,1,-1" }
            """;
        var lump = EntityLump.Parse(map);
        var later = SteamLogic.Later("env_steam", "jet", lump.Entities[0].Get, lump.Entities)!;
        Assert.Contains(" 80 ", later);
        Assert.Contains(" 50 ", later);
        var w = new LogicWorld(lump, MapLogicData.PacksOf(["base"]), null);
        w.Start();
        w.RunFor(2);
        Assert.Equal([(EngineEffects.Name("env_steam", lump.Entities[0].Get)!, true), (EngineEffects.Name("env_steam", lump.Entities[0].Get)!, false), (later, true)], w.Particles.Select(p => (p.Effect, p.Start)));
    }

    /// <summary>Portal's clock (owner, 2027-01-01: "figure out why this timer doesnt work"): seconds count through all 60 pictures and start over, the hundredths play by themselves.</summary>
    [Fact]
    public void TheClockInPortalsFirstChamberCountsDown()
    {
        var file = Path.Combine(Environment.GetEnvironmentVariable("SOURCE_GAMES_DIR") ?? (OperatingSystem.IsWindows() ? @"E:\SteamLibrary\steamapps\common" : "/mnt/steamdrive/SteamLibrary/steamapps/common"), "Portal", "portal", "maps", "testchmb_a_00.bsp");
        if (!File.Exists(file)) return;
        var cache = Path.Combine(Path.GetTempPath(), $"rst-{Guid.NewGuid():N}");
        try
        {
            var item = Assert.Single(DropImporter.Convert(file, new() { CacheDirectory = cache, MaxTextureSize = 64 }).Items);
            var l = new MapLogic(System.Text.Json.JsonSerializer.Deserialize<MapLogicData>(File.ReadAllText(item.File + ".logic.json"))!);
            var nodes = SharpGLTF.Schema2.ModelRoot.Load(item.File).LogicalNodes.Where(n => n.Name?.StartsWith(GltfExporter.SkinNode, StringComparison.Ordinal) == true && n.Mesh is not null)
                .ToLookup(n => int.Parse(n.VisualParent.Name.Split('#')[1].Split(' ')[0]), n => (Look: int.Parse(n.Name[GltfExporter.SkinNode.Length..].Split(' ')[0]), Material: n.Mesh.Primitives.Select(p => p.Material.Name).FirstOrDefault(m => m.Contains('=')) ?? ""));
            // Every layer of a digit changes: what shines lay over them as a copy that didn't (owner's second screenshot).
            var digits = SharpGLTF.Schema2.ModelRoot.Load(item.File);
            foreach (var n in digits.LogicalNodes.Where(n => n.Name?.StartsWith(GltfExporter.SkinNode, StringComparison.Ordinal) == true && n.Mesh is not null && n.VisualParent.Name.Contains("brush_clock_")))
                Assert.All(n.Mesh.Primitives.Select(p => p.Material.Name).Where(m => m.Contains("clock", StringComparison.OrdinalIgnoreCase)), m => Assert.Contains("frame=", m));
            foreach (var kind in new[] { "(baked)", "(glow)" })
                Assert.Equal(60, digits.LogicalMaterials.Where(m => m.Name.StartsWith("signage/clock/clock_seconds#") && m.Name.EndsWith(kind)).Select(m => Convert.ToHexString(System.Security.Cryptography.MD5.HashData(m.FindChannel("BaseColor")!.Value.Texture.PrimaryImage.Content.Content.Span))).Distinct().Count());
            var now = l.Describe().Skins.ToDictionary(s => s[0], s => s[1]);
            string Seen(string brush)
            {
                var of = l.World.Entities.Where(e => e.Name == brush).Select(e => nodes[e.Source!.Index].Single(n => n.Look == now[e.Source.Index]).Material).Distinct().ToList();
                return Assert.Single(of) is var m && m.Contains('=') ? m.Split(' ')[0][(m.IndexOf('#') + 1)..] : throw new Exception($"{brush}: {string.Join(" | ", nodes.Where(g => l.World.Entities.Any(e => e.Name == brush && e.Source!.Index == g.Key)).SelectMany(g => g).Take(5))}");
            }
            var changes = 0;
            void Run(double seconds) { for (var t = 0.0; t < seconds; t += 0.05) foreach (var s in l.Step(new(0.05, [[7, -700, -500, 300, 0]], [])).Skins) { now[s[0]] = s[1]; changes++; } }

            Run(1);
            Assert.Equal(("frame=0", "frame=59", "frame=59", "frame=9"), (Seen("brush_clock_minutes"), Seen("brush_clock_seconds"), Seen("brush_clock_centiseconds_wall"), Seen("brush_clock_milliseconds_cell")));
            // The timers start 6 s after the map does and count after 1 s more: picture n says 59 - n.
            l.World.Input("relay_start_map", "Trigger");
            Run(6.5);
            Run(1);
            var first = Seen("brush_clock_seconds");
            Assert.Equal("frame=1", Seen("brush_clock_minutes"));
            Assert.Equal("film=0_59_60+frame=0", Seen("brush_clock_centiseconds_wall"));
            Assert.Equal("film=0_9_100+frame=0", Seen("brush_clock_milliseconds_cell"));
            changes = 0;
            Run(10);
            Assert.Equal(int.Parse(first[6..]) + 10, int.Parse(Seen("brush_clock_seconds")[6..]));
            Assert.InRange(changes, 18, 30); // the seconds of both clocks, nothing for the hundredths
            Run(55);
            Assert.Equal(("frame=1", "frame=59"), (Seen("brush_clock_minutes"), Seen("brush_clock_seconds")));
            Assert.Equal(("frame=59", "frame=9"), (Seen("brush_clock_centiseconds_cell"), Seen("brush_clock_milliseconds_wall")));
            var film = Directory.GetFiles(Path.GetDirectoryName(item.File)!, "*.json").Select(File.ReadAllText).FirstOrDefault(t => t.Contains("film=0_59_60"))?.Replace("\\u002B", "+");
            Assert.NotNull(film);
            Assert.Contains("clock_centiseconds#film=0_59_60+frame=0 (glow)", film);
        }
        finally { if (Directory.Exists(cache)) Directory.Delete(cache, true); }
    }

    /// <summary>A train on nodes that lie in one place ended Resonite with a stack overflow (ez2_intro, owner 2027-01-01).</summary>
    [Fact]
    public void ATrainOnARingInOnePlaceDoesNotRunForEver()
    {
        var w = new LogicWorld(EntityLump.Parse("""
            { "classname" "path_track" "targetname" "a" "target" "b" "origin" "0 0 0" }
            { "classname" "path_track" "targetname" "b" "target" "a" "origin" "0 0 0" }
            { "classname" "func_tracktrain" "targetname" "train" "target" "a" "startspeed" "100" "speed" "100" }
            """), MapLogicData.PacksOf(["base"]), null);
        w.Start();
        w.RunFor(5);
        Assert.Equal(100, ((TrackTrainLogic)w.Find("train")!.Logic!).Speed);
        w.Input("train", "Stop");
        w.RunFor(1);
        Assert.Equal(0, ((TrackTrainLogic)w.Find("train")!.Logic!).Speed);
    }
}
