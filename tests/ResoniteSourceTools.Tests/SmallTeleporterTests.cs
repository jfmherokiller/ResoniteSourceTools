using System.Numerics;
using System.Text;
using SourceEntities;
using SourceFormats;
using SourceGltf;
using SourceImport;
using SourcePack.Base;

/// <summary>The small teleporter in Kleiner's lab (d1_trainstation_05; owner, 2027-01-01: "can you get this thing to work").</summary>
public partial class MapWorldTests
{
    [Fact]
    public void AScreenShowsTheFrameTheMapAsksFor()
    {
        var bsp = World(Worldspawn + """
            { "classname" "prop_dynamic" "targetname" "machine" "model" "models/synth/quad.mdl" "origin" "0 0 50" }
            { "classname" "prop_dynamic" "targetname" "other" "model" "models/synth/quad.mdl" "origin" "0 0 90" }
            { "classname" "material_modify_control" "targetname" "screen" "parentname" "machine" "materialName" "models/Synth/quad.vmt" "materialVar" "$frame" }
            { "classname" "logic_auto" "OnMapSpawn" "screen,SetMaterialVar,1,0.5,-1" "OnMapSpawn" "screen,SetMaterialVar,0,1,-1" "OnMapSpawn" "screen,StartAnimSequence,0 2 5 0,1.5,-1" }
            """);
        var files = SyntheticModel.Files("models/synth/quad", 1, false);
        files["models/synth/quad.phy"] = [0];
        var name = files.Keys.Any(k => k.StartsWith("materials/models", StringComparison.Ordinal)) ? "models/synth/quad" : "synth/quad";
        files[$"materials/{name}.vmt"] = Encoding.ASCII.GetBytes("UnlitGeneric\n{\n$basetexture a\n$frame 0\n}\n");
        files["materials/a.vtf"] = MotionTests.Picture(3, 100, 20, 20, 255);
        bsp = World(Encoding.ASCII.GetString(EntityText(bsp)).Replace("models/Synth/quad.vmt", name.Replace('s', 'S') + ".vmt"));
        var lump = EntityLump.Read(new MemoryStream(bsp));
        var wanted = MapSequences.Read(lump, MapLogicData.PacksOf(["base"]));
        MapLogicData data = null!;
        var (gltf, _) = Export(bsp, new() { EntityNodes = true, Lighting = BakedLighting.VertexColors, EntitySkins = wanted.SkinsOf, EntityFrames = wanted.FramesOf }, files,
            x => data = MapLogicData.Create(BspFile.Read(new MemoryStream(bsp)), lump, ["base"], _ => null).With(x));
        var looks = gltf.LogicalNodes.Where(n => n.Name.StartsWith(GltfExporter.SkinNode, StringComparison.Ordinal)).ToList();
        Assert.Equal(["source skin 1000", "source skin 1001", "source skin 1002"], looks.Select(n => n.Name).Order());
        Assert.Equal(3, looks.Select(n => n.Mesh.Primitives.First().Material.FindChannel("BaseColor")!.Value.Texture.PrimaryImage.LogicalIndex).Distinct().Count());
        Assert.Equal([1], data.Skinned);

        var l = new MapLogic(data);
        Assert.Equal([1, 1000], Assert.Single(l.Describe().Skins));
        var told = new List<int>();
        for (var i = 0; i < 80; i++) told.AddRange(l.Step(new(0.05, [[0, 900, 900, 0]], [])).Skins.Select(s => s[1]));
        Assert.Equal([1001, 1000, 1001, 1002], told); // the film plays once and stops at its end
    }

    static byte[] EntityText(byte[] bsp) => [.. bsp.AsSpan(BitConverter.ToInt32(bsp, 8), BitConverter.ToInt32(bsp, 12)).ToArray().TakeWhile(b => b != 0)];

    [Theory]
    [InlineData(208, "StopAtStartPos", 0)] // spins up and down, and ends where it began
    [InlineData(192, "StopAtStartPos", 0)]
    [InlineData(208, "Stop", null)]
    public void RingsSpinUpAndStop(int flags, string stop, int? end)
    {
        var w = new SourcePacks.Logic.LogicWorld(EntityLump.Parse($$"""{ "classname" "func_rotating" "targetname" "ring" "maxspeed" "3000" "fanfriction" "20" "spawnflags" "{{flags}}" }"""), MapLogicData.PacksOf(["base"]), null);
        w.Start();
        var ring = (RotatingLogic)w.Find("ring")!.Logic!;
        w.Input("ring", "Toggle");
        w.RunFor(1);
        Assert.Equal(flags == 208 ? 1200 : 3000, ring.Speed, 5f);
        if (flags == 208) Assert.Equal(600 % 360, ring.Angle, 5.0);
        w.RunFor(3);
        Assert.Equal(3000, ring.Speed, 1f);
        w.Input("ring", stop);
        w.RunFor(stop == "Stop" ? 3 : 1.05);
        Assert.Equal(stop == "Stop" ? 1200 : 0, ring.Speed, 1f);
        w.RunFor(6);
        Assert.Equal(0, ring.Speed);
        if (end is not null) Assert.Equal(0, Math.Min(ring.Angle, 360 - ring.Angle), 0.01);
    }

    [Fact]
    public void ABlastWhereSomethingJustWasLeavesItAlone()
    {
        // The cactus is sent back from the hidden room a moment before a blast clears that room. The old place still counted, and the cactus came out like a shot.
        var l = new MapLogic(PhysicsTests.MapWith($$"""
            { "classname" "prop_physics" "targetname" "plant" "model" "models/crate.mdl" "origin" "0 0 16.2" }
            { "classname" "info_target" "targetname" "pad" "origin" "600 0 16.2" }
            { "classname" "env_physexplosion" "targetname" "blast" "origin" "0 30 10" "magnitude" "100" "radius" "200" "spawnflags" "1" }
            """));
        for (var i = 0; i < 10; i++) l.Step(new(0.05, [], []));
        l.World.Teleport(l.World.Find("plant")!, new(600, 0, 16.2f), Vector3.Zero);
        l.Step(new(0.05, [], []));
        l.World.Input("blast", "Explode");
        var log = new List<string>();
        for (var i = 0; i < 20; i++) log.AddRange(l.Step(new(0.05, [], [])).Log);
        Assert.Contains(log, x => x.Contains("pushes 0 loose"));
    }
}
