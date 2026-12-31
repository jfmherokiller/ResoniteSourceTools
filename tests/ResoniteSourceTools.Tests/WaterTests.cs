using System.Numerics;
using System.Text;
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
        Assert.True(water.Areas.Length >= 4 && water.Areas[0] < water.Areas[2] && water.Areas[1] < water.Areas[3]);
        // The mirror's slot has to lie on the surface, and every corner with it.
        var mirror = gltf.LogicalNodes.Single(n => n.Name == water.Mirror);
        Assert.Equal(water.Height * 0.0254f, mirror.WorldMatrix.Translation.Y, 0.001f);
        var part = mirror.Mesh.Primitives.Single();
        Assert.All(part.GetVertexAccessor("POSITION").AsVector3Array(), p => Assert.Equal(0, p.Y, 0.001f));
        Assert.All(part.GetVertexAccessor("NORMAL").AsVector3Array(), n => Assert.Equal(Vector3.UnitY, n));
        Assert.NotNull(part.Material.FindChannel("Normal")?.Texture);
        // The colour is there once: on its own node, as often as the mirror and nowhere else.
        var plain = gltf.LogicalNodes.Single(n => n.Name == water.Node).VisualChildren.Single();
        Assert.Equal(GltfMaterials.WaterBlendNode, plain.Name); // seen from above only
        Assert.All(plain.Mesh.Primitives, p => Assert.Null(p.Material.FindChannel("BaseColor")?.Texture)); // foam, see-through nearly everywhere
        Assert.Equal(part.GetIndices().Count, plain.Mesh.Primitives.Sum(p => p.GetIndices().Count));
        var level = gltf.LogicalNodes.Where(n => n.Mesh is not null && n != mirror).SelectMany(n => n.Mesh.Primitives.SelectMany(p =>
        {
            var (at, up) = (p.GetVertexAccessor("POSITION").AsVector3Array(), p.GetVertexAccessor("NORMAL").AsVector3Array());
            return p.GetTriangleIndices().Where(t => up[t.A].Y > 0.99f && MathF.Abs(Vector3.Transform(at[t.A], n.WorldMatrix).Y - water.Height * 0.0254f) < 0.001f);
        })).Count();
        Assert.Equal(part.GetIndices().Count / 3, level);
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
}
