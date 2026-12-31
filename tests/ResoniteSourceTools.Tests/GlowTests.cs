using System.Numerics;
using SharpGLTF.Schema2;
using SourceEntities;
using SourceFormats;
using SourceGltf;
using SourceImport;

/// <summary>Light sprites and spotlight beams.</summary>
public class GlowTests
{
    static (ModelRoot Gltf, IReadOnlyList<Glow> Glows, List<string> Warnings) Export(string entities, GltfExportOptions? options = null, byte alpha = 255)
    {
        var files = new Dictionary<string, byte[]>
        {
            ["maps/world.bsp"] = MapWorldTests.World(MapWorldTests.Worldspawn + entities),
            ["materials/sprites/glow.vmt"] = "\"UnlitGeneric\" { \"$basetexture\" \"sprites/glow\" \"$additive\" \"1\" }"u8.ToArray(),
            ["materials/sprites/smoke.vmt"] = "\"UnlitGeneric\" { \"$basetexture\" \"sprites/glow\" \"$translucent\" \"1\" }"u8.ToArray(),
            ["materials/sprites/light_glow03.vmt"] = "\"UnlitGeneric\" { \"$basetexture\" \"sprites/glow\" \"$additive\" \"1\" }"u8.ToArray(),
            ["materials/sprites/glow.vtf"] = Vtf(64, 32, alpha),
            ["materials/synth/quad.vmt"] = "\"UnlitGeneric\" { }"u8.ToArray(),
        };
        foreach (var (name, data) in SyntheticModel.Files("models/plate")) files[name] = data;
        using var fs = ModelTests.MountMemory(files);
        var exporter = new GltfExporter(fs, options ?? new() { Glows = true, EntityNodes = true });
        Assert.True(exporter.AddMap("maps/world.bsp"));
        var path = Path.Combine(Path.GetTempPath(), $"rst-{Guid.NewGuid():N}.glb");
        try { var r = exporter.Save(path); return (ModelRoot.Load(path), exporter.Glows, [.. r.Warnings]); }
        finally { File.Delete(path); }
    }

    // VTF 7.2, BGRA8888, one mip: a solid colour.
    internal static byte[] Vtf(ushort width, ushort height, byte alpha)
    {
        var ms = new MemoryStream();
        var w = new BinaryWriter(ms);
        w.Write("VTF\0"u8); w.Write(7); w.Write(2); w.Write(80);
        w.Write(width); w.Write(height); w.Write(0); w.Write((ushort)1); w.Write((ushort)0); w.Write(0);
        w.Write(1f); w.Write(1f); w.Write(1f); w.Write(0); w.Write(1f);
        w.Write(12); w.Write((byte)1);
        w.Write(-1); w.Write((byte)0); w.Write((byte)0); w.Write((ushort)1);
        w.Write(new byte[80 - ms.Length]);
        for (var i = 0; i < width * height; i++) w.Write([200, 200, 200, alpha]);
        return ms.ToArray();
    }

    static string Sprite(string at, string more) => $$"""{ "classname" "env_sprite" "origin" "{{at}}" "model" "sprites/glow.spr" "rendermode" "9" {{more}} }""" + "\n";

    // A square of 8 units before the point (0, 0, 0), seen from +x, cut off at y = edge.
    static GltfExporter.Hider Plate(float edge, float x = 4, bool facing = true)
    {
        Vector3 a = new(x, -40, -40), b = new(x, -40, 40), c = new(x, edge, 40), d = new(x, edge, -40);
        return new(new(x, 0, 0), 60, () => facing ? [(a, b, c), (a, c, d)] : [(c, b, a), (d, c, a)]);
    }

    [Fact]
    public void GlowsAreDimmedByWhatHidesThem()
    {
        Assert.Equal(1, GltfExporter.Seen(default, 10, [], null));
        Assert.Equal(1, GltfExporter.Seen(new(500, 0, 0), 10, [Plate(40)], null)); // elsewhere
        // Somebody looks from where it can be seen: a wall on one side takes nothing away.
        Assert.InRange(GltfExporter.Seen(default, 2, [Plate(40)], null), 0.8f, 1);
        // Walls on five sides and close: seen from the front only, and there past the rims.
        GltfExporter.Hider Box(float size)
        {
            (Vector3, Vector3, Vector3)[] Side(Vector3 n, Vector3 u)
            {
                var v = Vector3.Cross(n, u);
                Vector3 m = n * size, p = m - u * 60 - v * 60, q = m - u * 60 + v * 60, r = m + u * 60 + v * 60, s = m + u * 60 - v * 60;
                return [(p, q, r), (p, r, s), (r, q, p), (s, r, p)];
            }
            return new(default, 60, () => [.. Side(Vector3.UnitX, Vector3.UnitY), .. Side(-Vector3.UnitX, Vector3.UnitY), .. Side(Vector3.UnitY, Vector3.UnitZ),
                .. Side(-Vector3.UnitY, Vector3.UnitZ), .. Side(-Vector3.UnitZ, Vector3.UnitX)]);
        }
        var sunk = GltfExporter.Seen(default, 10, [Box(2)], null);
        Assert.InRange(sunk, 0.01f, 0.5f);
        Assert.True(GltfExporter.Seen(default, 10, [Box(8)], null) > sunk);
    }

    [Fact]
    public void GlowsWithoutASizeAreNotDimmed()
    {
        // Four plates of 10 x 20 units, close round (0, 0, 50), facing outward: a narrow shaft, open above and below.
        var housing = string.Concat(new[] { 0, 90, 180, 270 }.Select(yaw =>
        {
            var (sin, cos) = MathF.SinCos(yaw * MathF.PI / 180);
            Vector3 n = new(cos, sin, 0), side = new(-sin, cos, 0), at = new Vector3(0, 0, 40) + n - side * 5;
            return FormattableString.Invariant($"{{ \"classname\" \"prop_dynamic\" \"model\" \"models/plate.mdl\" \"origin\" \"{at.X} {at.Y} {at.Z}\" \"angles\" \"0 {yaw} 0\" }}\n");
        }));
        float Bright(string size) => Assert.Single(Export(housing + Sprite("0 0 50", $"\"GlowProxySize\" \"{size}\"")).Glows).Colors[0];
        Assert.True(Bright("10") < Bright("0") * 0.7f, $"{Bright("10")} and {Bright("0")}");
        Assert.Equal(Assert.Single(Export(Sprite("0 0 50", "")).Glows).Colors[0], Bright("0"));
    }

    [Fact]
    public void WhatSwitchesTogetherIsOneGroup()
    {
        var (gltf, glows, warnings) = Export(
            Sprite("10 0 50", "\"scale\" \"0.5\"") + Sprite("20 0 50", "\"scale\" \"0.5\" \"rendercolor\" \"255 0 0\" \"renderamt\" \"128\"") // always on
            + Sprite("30 0 50", "\"targetname\" \"Lamp\"") + Sprite("40 0 50", "\"targetname\" \"lamp\" \"rendermode\" \"3\"") // off until told
            + Sprite("50 0 50", "\"targetname\" \"on\" \"spawnflags\" \"1\"")
            + """{ "classname" "env_sprite" "origin" "60 0 50" "model" "materials/Sprites/smoke.vmt" "rendermode" "2" }""" + "\n"
            + Sprite("70 0 50", "\"rendermode\" \"10\"") + """{ "classname" "env_sprite" "origin" "80 0 50" "model" "sprites/gone.vmt" }""");
        Assert.Equal([(1, true, true, 2), (3, false, true, 2), (5, true, true, 1), (6, true, false, 1)], glows.Select(g => (g.Lead, g.On, g.Additive, g.Points.Length / 3)));
        Assert.Equal([10f, 0, 50, 20, 0, 50], glows[0].Points);
        Assert.Equal([32f, 16, 32, 16], glows[0].Sizes); // texels x scale, in units
        Assert.Equal([64f, 32, 16, 8], glows[1].Sizes); // the screen-sized kind as it looks from 50 units
        // However large the map wants them: big sheets fill rooms with haze that walls cut in hard lines.
        Assert.Equal([48f, 24, 96, 48], Assert.Single(Export(Sprite("10 0 50", "\"scale\" \"6\"").Replace("\"9\"", "\"3\"") + Sprite("10 0 90", "\"scale\" \"6\"")).Glows).Sizes);
        Assert.Equal([1f, 1, 1], glows[0].Colors[..3]);
        Assert.Equal(0.737f, glows[0].Colors[3], 2); // half the light, not half the number
        Assert.Equal([0f, 0], glows[0].Colors[4..]);
        foreach (var g in glows) Assert.NotNull(gltf.LogicalNodes.Single(n => n.Name == g.Node).Mesh);
        Assert.Equal(2, glows.Select(g => gltf.LogicalNodes.Single(n => n.Name == g.Node).Mesh.Primitives[0].Material.LogicalIndex).Distinct().Count()); // one per look, not per group
        Assert.Contains(gltf.LogicalNodes, n => n.Name == GltfExporter.AxisNode + "x");
        Assert.Empty(Export(Sprite("10 0 50", ""), new() { EntityNodes = true }).Glows);
    }

    [Fact]
    public void OpacityOfAddingSpritesIsPutIntoTheirColour()
    {
        static bool SeeThrough(bool additive)
        {
            var (gltf, _, _) = Export("""{ "classname" "env_sprite" "origin" "0 0 50" "model" "sprites/smoke.vmt" "rendermode" """ + (additive ? "\"5\" }" : "\"2\" }"), alpha: 64);
            return (gltf.LogicalImages.Single().Content.IsPng);
        }
        Assert.False(SeeThrough(true)); // opacity went into the colour, so no alpha channel is left (JPEG)
        Assert.True(SeeThrough(false));
    }

    [Fact]
    public void SpotlightsAreARowOfGlowsThatFadesAndStopsAtTheWall()
    {
        var beam = Assert.Single(Export("""{ "classname" "point_spotlight" "origin" "500 500 300" "angles" "90 0 0" "spotlightlength" "240" "spotlightwidth" "60" "spawnflags" "3" }""").Glows);
        Assert.True(beam.On);
        Assert.Equal(13, beam.Points.Length / 3);
        Assert.All(Enumerable.Range(0, 13), i => Assert.Equal((500f, 500f), (MathF.Round(beam.Points[i * 3]), MathF.Round(beam.Points[i * 3 + 1]))));
        Assert.Equal((290f, 70f), (MathF.Round(beam.Points[2]), MathF.Round(beam.Points[11 * 3 + 2]))); // straight down
        Assert.True(beam.Colors[0] > beam.Colors[11 * 3]);
        Assert.Equal((300f, 60f), (beam.Points[12 * 3 + 2], beam.Sizes[24])); // the halo at the lamp
        // 100 units above the floor, half the beam is under it.
        Assert.InRange(Assert.Single(Export("""{ "classname" "point_spotlight" "origin" "500 500 100" "angles" "90 0 0" "spotlightlength" "240" "spotlightwidth" "60" }""").Glows).Points.Length / 3, 5, 7);
    }

    [Fact]
    public void GroupsSwitchAsOneAndRideAlong()
    {
        var entities = Sprite("10 0 50", "\"targetname\" \"lamp\" \"parentname\" \"car\"") + Sprite("20 0 50", "\"targetname\" \"lamp\" \"parentname\" \"car\"")
            + """{ "classname" "func_tracktrain" "targetname" "car" "origin" "0 0 50" "target" "a" }""" + "\n" + """{ "classname" "path_track" "targetname" "a" "origin" "0 0 50" }""" + "\n"
            + """{ "classname" "point_spotlight" "targetname" "spot" "origin" "500 500 300" "spawnflags" "1" }""";
        var (gltf, glows, _) = Export(entities);
        Assert.StartsWith("func_tracktrain car", gltf.LogicalNodes.Single(n => n.Name == glows[0].Node).VisualParent.Name);
        var bsp = MapWorldTests.World(MapWorldTests.Worldspawn + entities);
        var l = new MapLogic(MapLogicData.Create(BspFile.Read(new MemoryStream(bsp)), EntityLump.Read(new MemoryStream(bsp)), ["hl2"], _ => null) with { Glows = [.. glows.Select(g => g.Lead)] });
        string After(string who, string input)
        {
            l.World.Input(who, input);
            var o = l.Step(new(0.1, [], []));
            return $"+{string.Join(",", o.Lit)} -{string.Join(",", o.Unlit)}";
        }
        Assert.Equal("+ -", After("lamp", "HideSprite")); // it was off
        Assert.Equal("+1 -", After("lamp", "ShowSprite")); // once for both
        Assert.Equal("+ -1", After("lamp", "ToggleSprite"));
        Assert.Equal("+ -5", After("spot", "LightOff"));
        Assert.Equal("+5 -", After("spot", "LightOn"));
        l.World.Input("lamp", "Color", "255 0 0");
        l.World.Input("lamp", "SetScale", "2");
        var tint = Assert.Single(l.Step(new(0.1, [], [])).Tints);
        Assert.Equal(1, tint.Lead);
        Assert.Equal([1, 0, 0], tint.Color!);
        Assert.Empty(l.Step(new(0.1, [], [])).Tints); // once
        Assert.Equal("+ -5", After("spot", "Kill"));
    }
}
