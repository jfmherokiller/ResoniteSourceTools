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
}
