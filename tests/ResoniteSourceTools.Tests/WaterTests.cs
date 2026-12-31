using System.Numerics;
using System.Text;
using SourceFormats;
using SourceGltf;



public partial class MapWorldTests
{
    const string Reflecting = "\"$reflecttexture\" \"_rt_WaterReflection\"\n\"$normalmap\" \"ripples\"\n\"$basetexture\" \"foam\"\n";

    static Dictionary<string, byte[]> Watery(string more) => new()
    {
        ["materials/dev/dev_measuregeneric01.vmt"] = Encoding.ASCII.GetBytes($"\"Water\"\n{{\n{more}\n}}\n"),
        ["materials/foam.vtf"] = ManagedVtfTests.Vtf(2, 12, 1, 1, 1, (_, _) => [255, 255, 255, 10]),
        ["materials/ripples.vtf"] = ManagedVtfTests.Vtf(2, 12, 1, 1, 1, (_, _) => [128, 128, 255, 255]),
    };

    [Theory]
    [InlineData(Reflecting + "\"$reflectamount\" \"0.4\"\n\"$reflecttint\" \"{190 190 190}\"\n\"$flowmap\" \"f\"\n\"$flow_bumpstrength\" \"0.5\"", 0.2f, 0.745f)] // INFRA's rivers
    [InlineData(Reflecting + "\"$reflectamount\" \"1\"", 1, 1)]
    public void ReflectingWaterComesReadyForAMirror(string vmt, float ripple, float tint)
    {
        GltfExporter? used = null;
        var (gltf, _) = Export(World(Worldspawn), new() { WaterMirrors = true, SplitTransparent = true }, Watery(vmt), x => used = x);
        var water = used!.Waters[0];
        Assert.Equal(ripple, water.Ripple, 0.001f);
        Assert.Equal(tint, water.Tint[0], 0.001f);
        Assert.True(water.Areas.Length >= 6 && water.Areas[0] < water.Areas[3] && water.Areas[1] < water.Areas[4]);
        // The mirror's slot has to lie on the surface, and every corner with it.
        var mirror = gltf.LogicalNodes.Single(n => n.Name == water.Mirror);
        Assert.Equal(water.At[2] * 0.0254f, mirror.WorldMatrix.Translation.Y, 0.001f);
        var part = mirror.Mesh.Primitives.Single();
        Assert.All(part.GetVertexAccessor("POSITION").AsVector3Array(), p => Assert.Equal(0, p.Y, 0.001f));
        Assert.All(part.GetVertexAccessor("NORMAL").AsVector3Array(), n => Assert.Equal(Vector3.UnitY, n));
        // As its colour: the importer drops normal maps when light is baked.
        Assert.NotNull(part.Material.FindChannel("BaseColor")?.Texture);
        // The colour is there once: on its own node, as often as the mirror and nowhere else.
        var plain = gltf.LogicalNodes.Single(n => n.Name == water.Node).VisualChildren.Single();
        Assert.Equal(GltfMaterials.WaterBlendNode, plain.Name); // seen from above only
        Assert.All(plain.Mesh.Primitives, p => Assert.Null(p.Material.FindChannel("BaseColor")?.Texture)); // foam, see-through nearly everywhere
        Assert.Equal(part.GetIndices().Count, plain.Mesh.Primitives.Sum(p => p.GetIndices().Count));
        var level = gltf.LogicalNodes.Where(n => n.Mesh is not null && n != mirror).SelectMany(n => n.Mesh.Primitives.SelectMany(p =>
        {
            var (at, up) = (p.GetVertexAccessor("POSITION").AsVector3Array(), p.GetVertexAccessor("NORMAL").AsVector3Array());
            return p.GetTriangleIndices().Where(t => up[t.A].Y > 0.99f && MathF.Abs(Vector3.Transform(at[t.A], n.WorldMatrix).Y - water.At[2] * 0.0254f) < 0.001f);
        })).Count();
        Assert.Equal(part.GetIndices().Count / 3, level);
    }

    /// <summary>The surface that maps lay below water, facing down, mustn't lie where a mirror cuts the world off.</summary>
    [Fact]
    public void TheSurfaceFacingDownLiesALittleLower()
    {
        var bsp = World(Worldspawn);
        BitConverter.GetBytes(-1f).CopyTo(bsp, bsp.AsSpan().IndexOf(Pack(0f, 0f, 1f, 0f, 2)) + 8); // the floor's plane, turned over
        float[] Heights(bool mirrors)
        {
            var (gltf, _) = Export(bsp, new() { WaterMirrors = mirrors, SplitTransparent = true }, Watery(Reflecting));
            return [.. gltf.LogicalNodes.Where(n => n.Mesh is not null).SelectMany(n => n.Mesh.Primitives.SelectMany(p => p.GetVertexAccessor("POSITION").AsVector3Array()
                .Zip(p.GetVertexAccessor("NORMAL").AsVector3Array()).Where(v => v.Second.Y < -0.99f).Select(v => Vector3.Transform(v.First, n.WorldMatrix).Y))).Order()];
        }
        var (plain, lowered) = (Heights(false), Heights(true));
        Assert.NotEmpty(plain);
        Assert.Equal(plain.Length, lowered.Length);
        Assert.All(plain.Zip(lowered), h => Assert.Equal(h.First - 2 * 0.0254f, h.Second, 0.0005f));
    }

    [Theory]
    [InlineData("\"$normalmap\" \"ripples\"\n\"$envmap\" \"env_cubemap\"")] // only the surroundings' picture
    [InlineData(Reflecting + "\"$forcecheap\" \"1\"")]
    public void OtherWaterKeepsJustItsColour(string vmt)
    {
        GltfExporter? used = null;
        var (gltf, _) = Export(World(Worldspawn), new() { WaterMirrors = true, SplitTransparent = true }, Watery(vmt), x => used = x);
        Assert.Empty(used!.Waters);
        Assert.DoesNotContain(gltf.LogicalNodes, n => n.Name?.StartsWith(GltfExporter.WaterNode, StringComparison.Ordinal) == true);
    }

    [Fact]
    public void WaterStaysInTheWorldWithoutMirrors()
    {
        GltfExporter? used = null;
        Export(World(Worldspawn), new() { SplitTransparent = true }, Watery(Reflecting), x => used = x);
        Assert.Empty(used!.Waters);
    }

    /// <summary>INFRA's reserve hangs grey sheets of mist across the river: white brushes that only their entity colours.</summary>
    [Fact]
    public void BrushEntitiesTakeTheirColour()
    {
        // Both models draw the only face; the first is the world.
        var models = Pack(0f, 0f, -16f, 110f, 64f, 128f, 0f, 0f, 0f, 0, 0, 1, 100f, 0f, 0f, 110f, 64f, 128f, 0f, 0f, 0f, 2, 0, 1);
        Vector3 Colour(string more)
        {
            var bsp = World(Worldspawn + $"{{ \"classname\" \"func_brush\" \"model\" \"*1\" {more} }}\n", more: new() { [BspLumpId.Models] = (0, models), [BspLumpId.Lighting] = (1, Cat(Enumerable.Repeat(Rgbe(128, 0), 26))) });
            var (gltf, _) = Export(bsp, new() { Lighting = BakedLighting.VertexColors });
            var node = gltf.LogicalNodes.Single(n => n.Name == "func_brush");
            return node.Mesh.Primitives.SelectMany(p => p.GetVertexAccessor("COLOR_0").AsColorArray()).Select(c => new Vector3(c.X, c.Y, c.Z)).Aggregate(Vector3.Max);
        }
        var (white, grey) = (Colour("\"rendercolor\" \"255 255 255\""), Colour("\"rendercolor\" \"158 169 169\""));
        Assert.True(white.X > 0);
        Assert.Equal(white, Colour(""));
        Assert.Equal(MathF.Pow(158 / 255f, 2.2f), grey.X / white.X, 0.02f);
        Assert.Equal(MathF.Pow(169 / 255f, 2.2f), grey.Y / white.Y, 0.02f);
    }

    /// <summary>Black Mesa's lobby has a polished floor, INFRA's office two mirrors on a wall: func_reflective_glass. Here the entity's face looks up, or, with its plane turned, sideways.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PolishedFloorsAndMirrorsReflect(bool wall)
    {
        var models = Pack(0f, 0f, -16f, 110f, 64f, 128f, 0f, 0f, 0f, 0, 0, 0, 100f, 0f, 0f, 110f, 64f, 128f, 0f, 0f, 0f, 2, 0, 1);
        var bsp = World(Worldspawn + "{ \"classname\" \"func_reflective_glass\" \"model\" \"*1\" \"origin\" \"300 200 40\" }\n", more: new() { [BspLumpId.Models] = (0, models) });
        if (wall)
        {
            // The face and its plane stood up: x stays, y becomes z.
            Pack(0f, -1f, 0f, 0f, 1).CopyTo(bsp, bsp.AsSpan().IndexOf(Pack(0f, 0f, 1f, 0f, 2)));
            Pack(0f, 0f, 0f, 0f, 0f, 64f, 64f, 0f, 64f, 64f, 0f, 0f).CopyTo(bsp, bsp.AsSpan().IndexOf(Pack(0f, 0f, 0f, 0f, 64f, 0f, 64f, 64f, 0f, 64f, 0f, 0f)));
        }
        var files = Watery("");
        files["materials/dev/dev_measuregeneric01.vmt"] = Encoding.ASCII.GetBytes("\"lightmappedreflective\"\n{\n\"$translucent\" \"1\"\n\"$maxreflectivity\" \".1\"\n\"$reflectamount\" \".08\"\n" + Reflecting + "}\n");
        GltfExporter? used = null;
        var (gltf, _) = Export(bsp, new() { WaterMirrors = true, SplitTransparent = true }, files, x => used = x);
        var mirror = Assert.Single(used!.Waters);
        Assert.Equal((null, false), (mirror.Node, mirror.Water));
        Assert.Equal((0.1f, 0.08f), (mirror.Strength, mirror.Ripple));
        Assert.Equal(wall ? [332f, 200f, 72f] : [332f, 232f, 40f], mirror.At);
        Assert.Equal(wall ? [0f, -1f, 0f] : [0f, 0f, 1f], mirror.Normal);
        var node = gltf.LogicalNodes.Single(n => n.Name == mirror.Mirror);
        Assert.True(Vector3.Distance(new Vector3(mirror.At[0], mirror.At[2], -mirror.At[1]) * 0.0254f, node.WorldMatrix.Translation) < 0.001f);
        var facing = wall ? Vector3.UnitZ : Vector3.UnitY;
        Assert.All(node.Mesh.Primitives.SelectMany(p => p.GetVertexAccessor("NORMAL").AsVector3Array()), n => Assert.Equal(facing, n));
        Assert.All(node.Mesh.Primitives.SelectMany(p => p.GetVertexAccessor("POSITION").AsVector3Array()), p => Assert.Equal(0, Vector3.Dot(p, facing), 0.001f));
        Assert.DoesNotContain(gltf.LogicalNodes, n => n.Mesh is not null && n != node); // the faint sheen it had instead is gone

        // Without mirrors it stays that sheen.
        var (without, _) = Export(bsp, new() { SplitTransparent = true }, files);
        Assert.Contains(without.LogicalNodes, n => n.Mesh is not null);
    }
}
