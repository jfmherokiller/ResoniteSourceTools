using System.Numerics;
using System.Text;
using SourceGltf;
using SourceImporter.Mod;

/// <summary>What keeps an import going when Resonite's importer trips over a material.</summary>
public class RescueTests
{
    // Like Resonite's MaterialMapper: a class, a class and a list of structs in, an interface out.
    struct Mapping { public string? Provider; }
    delegate IComparable<string> Mapper(StringBuilder slot, Version material, List<Mapping> textures);

    [Fact]
    public void AThrowingFunctionIsAnsweredFor()
    {
        Mapper mapper = (slot, _, textures) => { slot.Append('x'); return textures[0].Provider!.Trim(); };
        object?[]? got = null;
        var guarded = (Mapper)Rescue.Guard(mapper, (arguments, error) => { Assert.IsType<NullReferenceException>(error); got = arguments; return "saved"; });
        var slot = new StringBuilder();
        Assert.Equal("fine", guarded(slot, new(1, 0), [new() { Provider = " fine " }]));
        Assert.Null(got);
        Assert.Equal("saved", guarded(slot, null!, [new()]));
        Assert.Same(slot, got![0]);
        Assert.Null(got[1]);
        Assert.IsType<List<Mapping>>(got[2]);
        Assert.Equal("xx", slot.ToString());
        // A rescue that fails too isn't hidden.
        Assert.Throws<InvalidOperationException>(() => ((Mapper)Rescue.Guard(mapper, (_, _) => throw new InvalidOperationException()))(slot, null!, [new()]));
    }

    [Fact]
    public void MaterialsAreFoundInTheGlbWithTheirPicture()
    {
        var files = new Dictionary<string, byte[]>(SyntheticModel.Files("models/synth/quad"))
        {
            ["materials/synth/quad.vmt"] = Encoding.ASCII.GetBytes("VertexLitGeneric { $basetexture tex $color2 \"[.5 .25 1]\" }"),
            ["materials/tex.vtf"] = ManagedVtfTests.Vtf(2, 12, 8, 8, 1, (_, _) => [.. Enumerable.Repeat(new byte[] { 10, 20, 30, 255 }, 64).SelectMany(b => b)]),
        };
        using var fs = ModelTests.MountMemory(files);
        var path = Path.Combine(Path.GetTempPath(), $"rst-{Guid.NewGuid():N}.glb");
        try
        {
            var exporter = new GltfExporter(fs, new());
            Assert.True(exporter.AddModel("models/synth/quad.mdl"));
            exporter.Save(path);
            var glb = new GlbMaterials(path);
            var found = glb.Find("synth/quad")!;
            Assert.True(Vector4.Distance(new(0.5f, 0.25f, 1, 1), found.Color) < 1e-4f);
            Assert.Equal(".jpg", found.Extension);
            var picture = glb.Picture(found);
            Assert.Equal([0xFF, 0xD8], picture[..2]); // a whole JPEG, start to end
            Assert.Contains("FF-D9", BitConverter.ToString(picture[^6..]));
            Assert.Equal(SharpGLTF.Schema2.ModelRoot.Load(path).LogicalImages[0].Content.Content.ToArray(), picture);
            Assert.Null(glb.Find("synth/other"));
            Assert.Null(glb.Find(null));
        }
        finally { File.Delete(path); }
    }
}
