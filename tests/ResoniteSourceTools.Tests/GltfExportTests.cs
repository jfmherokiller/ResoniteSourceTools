using SharpGLTF.Schema2;
using SourceFs;
using SourceGltf;

/// <summary>glTF export against installed HL2; each test returns early when the game is missing. Output goes to temp and is deleted.</summary>
public class GltfExportTests
{
    static readonly string Common = Environment.GetEnvironmentVariable("SOURCE_GAMES_DIR")
        ?? (OperatingSystem.IsWindows() ? @"E:\SteamLibrary\steamapps\common" : "/mnt/steamdrive/SteamLibrary/steamapps/common");

    static MountedFileSystem? MountHl2()
    {
        var gi = Path.Combine(Common, "Half-Life 2", "hl2", "gameinfo.txt");
        if (!File.Exists(gi)) return null;
        var info = GameInfo.Load(gi);
        return SearchPathResolver.Mount(info, Path.Combine(Common, "Half-Life 2"), GameProfiles.Resolve(info, null, null), MountOptions.Default);
    }

    static ModelRoot Export(MountedFileSystem fs, Func<GltfExporter, bool> add, out GltfExportResult result)
    {
        var path = Path.Combine(Path.GetTempPath(), $"rst-{Guid.NewGuid():N}.glb");
        try
        {
            var exporter = new GltfExporter(fs, new GltfExportOptions { MaxTextureSize = 64 });
            Assert.True(add(exporter));
            result = exporter.Save(path);
            return ModelRoot.Load(path); // validates the file
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void SkinnedModelExportsWithSkeletonAndTextures()
    {
        using var fs = MountHl2();
        if (fs is null) return;
        var gltf = Export(fs, e => e.AddModel("models/alyx.mdl"), out var r);
        Assert.Single(gltf.LogicalSkins);
        Assert.True(gltf.LogicalSkins[0].JointsCount > 50);
        Assert.True(r.Triangles > 5000);
        Assert.True(r.Textures > 0);
        // Upright and human-sized in meters (Y-up).
        var skin = gltf.LogicalSkins[0];
        var heights = Enumerable.Range(0, skin.JointsCount).Select(i => skin.GetJoint(i).Joint.WorldMatrix.Translation.Y).ToList();
        Assert.InRange(heights.Max() - heights.Min(), 1.2f, 2.2f);
    }

    // Per file: Alyx's sequence 0 only turns her about Z, so her export stays bind-posed; combine_tptimer's bind pose lies along +Y and
    // its "idle" frame 0 stands it up into exactly its hull (19 of 2209 HL2 models tilt like this; docs/engine-branches.md).
    [Theory]
    [InlineData("models/alyx.mdl", false)]
    [InlineData("models/props_combine/combine_tptimer.mdl", true)]
    public void BindPoseIsPosedOnlyWhenSequenceZeroTiltsIt(string path, bool tilts)
    {
        using var fs = MountHl2();
        if (fs is null) return;
        var model = SourceFormats.Models.SourceModel.Load(fs, path)!;
        var o = SourceFormats.Models.ModelOrientation.Measure(SourceFormats.Models.ModelAnimations.Load(fs, model.Mdl, path))!;
        Assert.Equal(tilts, o.TiltsUp);
        Assert.InRange(o.TiltDegrees, tilts ? 89 : 0, tilts ? 91 : 1);
        var gltf = Export(fs, e => e.AddModel(path), out var r);
        Assert.Equal(tilts, r.Warnings.Any(w => w.Contains("bind pose tilts")));
        // Rest-pose glTF height (Y) equals the hull's Source Z extent once posed; Alyx stays as stored.
        var ys = gltf.DefaultScene.EvaluateTriangles().SelectMany(t => new[] { t.A, t.B, t.C }).Select(v => v.GetGeometry().GetPosition().Y).ToList();
        var hull = (model.Mdl.HullMax.Z - model.Mdl.HullMin.Z) * 0.0254f;
        if (tilts) Assert.InRange(ys.Max() - ys.Min(), hull - 0.05f, hull + 0.05f);
        else Assert.InRange(ys.Max() - ys.Min(), 1.6f, 1.9f);
    }

    [Fact]
    public void MapExportsWorldPropsAndBrushEntities()
    {
        using var fs = MountHl2();
        if (fs is null) return;
        var gltf = Export(fs, e => e.AddMap("maps/background01.bsp"), out var r);
        Assert.True(r.Triangles > 20000);
        Assert.True(r.Instances > 50);
        Assert.Contains(gltf.LogicalNodes, n => n.Name == "static props" && n.VisualChildren.Any());
        Assert.Contains(gltf.LogicalNodes, n => n.Name == "world" && n.Mesh is not null);
        Assert.DoesNotContain(gltf.LogicalMaterials, m => GltfMaterials.IsToolMaterial(m.Name)); // black and white ones are drawn
    }
}
