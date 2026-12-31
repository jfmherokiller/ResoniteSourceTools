using System.Numerics;
using System.Text;
using SourceFormats.Models;
using SourceGltf;

/// <summary>Irises: projected from the front, drawn into the white.</summary>
public sealed class EyeTests
{
    /// <summary>The made-up quad (facing +X, 10 wide, 20 high) as an eyeball.</summary>
    static byte[] Eyeball()
    {
        var mdl = SyntheticModel.Build().Mdl;
        var data = mdl.Concat(new byte[172]).ToArray();
        int I(int o) => BitConverter.ToInt32(data, o);
        void Set(int o, object v) => (v is int i ? BitConverter.GetBytes(i) : BitConverter.GetBytes(Convert.ToSingle(v))).CopyTo(data, o);
        var part = I(236);
        var model = part + I(part + 12);
        var mesh = model + I(model + 76);
        Set(mesh + 24, 1);
        Set(model + 100, 1);
        Set(model + 104, mdl.Length - model);
        foreach (var (o, v) in new (int, float)[] { (12, 5), (16, 10), (24, 1), (36, 1), (40, 1), (60, 0.1f) }) Set(mdl.Length + o, v); // at 0 5 10, up z, forward x, ten units per texture
        foreach (var d in new[] { 96, 116, 136 }) Set(I(160) + d, 1f); // bone 0 rests at the origin
        Set(76, data.Length);
        return data;
    }

    [Fact]
    public void TheIrisIsProjectedFromTheFront()
    {
        var model = StudioModel.Load(Eyeball());
        var part = model.BodyParts[0].Models[0];
        var eye = EyeProjection.Of(model, part, part.Meshes[0])!;
        Assert.Equal(new Vector2(0.5f, 0.5f), eye.Map(new(3, 5, 10))); // depth doesn't matter
        var side = eye.Map(new(0, 10, 10)); // their left is the viewer's right
        Assert.Equal((0.75f, 0.5f), (side.X, side.Y));
        Assert.Equal(0.25f, eye.Map(new(0, 5, 15)).Y, 5); // up is up
        Assert.Null(EyeProjection.Of(model, part, part.Meshes[0] with { MaterialType = 0 }));
        Assert.Null(EyeProjection.Of(model, part, part.Meshes[0] with { MaterialParam = 3 }));
    }

    static byte[] Solid(int size, byte r, byte g, byte b, byte a) => [.. Enumerable.Repeat(new[] { r, g, b, a }, size * size).SelectMany(x => x)];

    [Fact]
    public void WhiteAndIrisBecomeOnePicture()
    {
        // The white covers the left half of the front, showing the right half of its own texture.
        var white = new byte[4 * 4 * 4];
        for (var i = 0; i < 16; i++) (white[i * 4], white[i * 4 + 1], white[i * 4 + 3]) = (200, (byte)(i % 4 >= 2 ? 100 : 0), 255);
        var shape = new GltfMaterials.EyeShape([(new(0, 0), new(0.6f, 0)), (new(0.5f, 0), new(0.9f, 0)), (new(0, 1), new(0.6f, 1)), (new(0.5f, 0), new(0.9f, 0)), (new(0.5f, 1), new(0.9f, 1)), (new(0, 1), new(0.6f, 1))]);
        var picture = GltfMaterials.DrawEye(shape, (white, 4, 4), Solid(32, 0, 0, 250, 255), 32, 32, out var size);
        Assert.Equal(64, size);
        (int, int, int) At(int x, int y) => (picture[(y * size + x) * 4], picture[(y * size + x) * 4 + 1], picture[(y * size + x) * 4 + 2]);
        Assert.Equal((0, 0, 250), At(32, 32));
        Assert.Equal((0, 0, 250), At(17, 17)); // the iris texture is the middle half
        Assert.Equal((200, 100, 0), At(8, 32));
        Assert.Equal((200, 50, 0), At(60, 32)); // no eyeball there: the white's average
        // Half see-through lets the white show.
        Assert.InRange(GltfMaterials.DrawEye(shape, (white, 4, 4), Solid(32, 0, 0, 250, 128), 32, 32, out _)[(32 * 64 + 20) * 4], 95, 105);
    }

    [Theory]
    [InlineData("Eyes", true)]
    [InlineData("EyeRefract", true)]
    [InlineData("VertexLitGeneric", false)] // some models have an ordinary texture there
    public void EyeballsGetTheirIris(string shader, bool projected)
    {
        var files = SyntheticModel.Files("models/synth/quad");
        files["models/synth/quad.mdl"] = Eyeball();
        files["materials/synth/quad.vmt"] = Encoding.ASCII.GetBytes($"\"{shader}\"\n{{\n \"$basetexture\" \"white\"\n \"$iris\" \"iris\"\n}}\n");
        files["materials/white.vtf"] = ManagedVtfTests.Vtf(2, 0, 4, 4, 1, (_, _) => Solid(4, 240, 240, 240, 255));
        files["materials/iris.vtf"] = ManagedVtfTests.Vtf(2, 0, 16, 16, 1, (_, _) => Solid(16, 0, 0, 250, 255));
        using var fs = ModelTests.MountMemory(files);
        var exporter = new GltfExporter(fs, new GltfExportOptions { Flexes = false });
        Assert.True(exporter.AddModel("models/synth/quad.mdl"));
        var path = Path.Combine(Path.GetTempPath(), $"rst-{Guid.NewGuid():N}.glb");
        try
        {
            exporter.Save(path);
            var gltf = SharpGLTF.Schema2.ModelRoot.Load(path);
            var uv = gltf.LogicalMeshes.SelectMany(m => m.Primitives).SelectMany(p => p.GetVertexAccessor("TEXCOORD_0").AsVector2Array()).ToList();
            Assert.Equal(projected, uv.Any(v => MathF.Abs(v.X - 0.25f) < 1e-3f) && uv.Any(v => MathF.Abs(v.X - 0.75f) < 1e-3f));
            Assert.Single(gltf.LogicalImages);
        }
        finally { File.Delete(path); }
    }
}
