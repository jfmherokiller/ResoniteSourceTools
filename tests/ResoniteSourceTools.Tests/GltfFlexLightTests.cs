using System.Numerics;
using System.Text;
using SharpGLTF.Schema2;
using SourceEntities;
using SourceFormats;
using SourceFs;
using SourceGltf;

/// <summary>Flexes as morph targets and light entities as KHR_lights_punctual, on synthetic files plus installed HL2 (returns early without it).</summary>
public class GltfFlexLightTests
{
    static (ModelRoot Gltf, GltfExportResult Result) Export(MountedFileSystem fs, Func<GltfExporter, bool> add, GltfExportOptions options)
    {
        var path = Path.Combine(Path.GetTempPath(), $"rst-{Guid.NewGuid():N}.glb");
        try
        {
            var exporter = new GltfExporter(fs, options);
            Assert.True(add(exporter));
            var r = exporter.Save(path);
            return (ModelRoot.Load(path), r);
        }
        finally { File.Delete(path); }
    }

    static void Near(Vector3 expected, Vector3 actual, float tolerance = 1e-3f) =>
        Assert.True(Vector3.Distance(expected, actual) <= tolerance, $"expected {expected}, got {actual}");

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void FlexesBecomeNamedMorphTargets(int bones)
    {
        using var fs = ModelTests.MountMemory(SyntheticModel.Files("models/synth/quad", bones));
        var (gltf, r) = Export(fs, e => e.AddModel("models/synth/quad.mdl"), new GltfExportOptions { Flexes = true });
        Assert.Equal(4, r.MorphTargets);
        var mesh = Assert.Single(gltf.LogicalMeshes);
        Assert.Equal(["smile", "left", "right", "lid [-11 -10 -2 0]"], mesh.Extras["targetNames"]!.AsArray().Select(n => n!.GetValue<string>()));
        var prim = Assert.Single(mesh.Primitives);
        Assert.Equal(4, prim.MorphTargetsCount);
        var positions = prim.GetVertexAccessor("POSITION").AsVector3Array().ToList();
        Vector3 Delta(int target, int corner) =>
            prim.GetMorphTargetAccessors(target)["POSITION"].AsVector3Array()[positions.FindIndex(p => Vector3.Distance(p, SyntheticModel.Corners[corner]) < 1e-4f)];
        Near(new(1, 0, 0), Delta(0, 1)); // deltas stay in Source space, like the skinned vertices under the converting root
        Near(new(0, 0, 2), Delta(0, 2));
        Near(Vector3.Zero, Delta(0, 0));
        // Side byte 0 is all desc, 255 all pair.
        Near(new(0, 1, 0), Delta(1, 0)); Near(Vector3.Zero, Delta(1, 3));
        Near(Vector3.Zero, Delta(2, 0)); Near(new(0, 4, 0), Delta(2, 3));
        Near(new(0, 0, -5), Delta(3, 2));
    }

    [Fact]
    public void FlexesAreOptIn()
    {
        using var fs = ModelTests.MountMemory(SyntheticModel.Files("models/synth/quad"));
        var (gltf, r) = Export(fs, e => e.AddModel("models/synth/quad.mdl"), new GltfExportOptions());
        Assert.Equal(0, r.MorphTargets);
        Assert.Equal(0, Assert.Single(Assert.Single(gltf.LogicalMeshes).Primitives).MorphTargetsCount);
        Assert.Equal((2, 1), (r.Triangles, r.Meshes));
    }

    [Fact]
    public void InstalledFacesExportTheirFlexes()
    {
        using var fs = BspGeometryTests.Mount("Half-Life 2/hl2", "hl2");
        if (fs is null) return;
        var (gltf, r) = Export(fs, e => e.AddModel("models/alyx.mdl"), new GltfExportOptions { Flexes = true, MaxTextureSize = 16 });
        Assert.True(r.MorphTargets > 20, $"{r.MorphTargets} targets");
        var names = gltf.LogicalMeshes.Single().Extras["targetNames"]!.AsArray().Select(n => n!.GetValue<string>()).ToList();
        Assert.Equal(r.MorphTargets, names.Count);
        Assert.Equal(names.Count, names.Distinct().Count());
        // Eyelids come as several ramps of one descriptor ("upper_right [-11 -10 ...]"); the other flexes use the plain 0-1 ramp and keep their bare name.
        Assert.Contains(names, n => n.StartsWith("upper_right [", StringComparison.Ordinal));
        var known = SourceFormats.Models.SourceModel.Load(fs, "models/alyx.mdl")!.Mdl.FlexDescriptors;
        Assert.All(names, n => Assert.Contains(n.Split(" [")[0], known));
    }

    const string Lights = """
        { "classname" "worldspawn" }
        { "classname" "light" "origin" "10 20 30" "_light" "255 255 255 255" "_quadratic_attn" "1" "_distance" "500" }
        { "classname" "light_spot" "targetname" "lamp" "origin" "0 0 100" "angles" "-90 0 0" "pitch" "-90" "_light" "255 0 0 510" "_lightHDR" "-1 -1 -1 1" "_inner_cone" "30" "_cone" "45" }
        { "classname" "light_spot" "origin" "0 0 0" "target" "aim" "_light" "0 0 255 255" "_fifty_percent_distance" "64" "_zero_percent_distance" "256" }
        { "classname" "light_environment" "angles" "0 90 0" "pitch" "-45" "_light" "255 255 255 255" "_lightHDR" "255 255 255 1020" "_lightscaleHDR" "0.5" }
        { "classname" "light_environment" "_light" "1 2 3 4" }
        { "classname" "light" "targetname" "off" "spawnflags" "1" "_light" "255 255 255 255" }
        { "classname" "light" "_light" "255 255 255 0" }
        { "classname" "info_target" "targetname" "aim" "origin" "50 0 0" }
        """;

    [Fact]
    public void ReadsLightsLikeVrad()
    {
        var lights = SourceLights.Read(EntityLump.Parse(Lights), true, out var skipped);
        Assert.Equal(2, skipped);
        Assert.Equal([SourceLightKind.Point, SourceLightKind.Spot, SourceLightKind.Spot, SourceLightKind.Directional], lights.Select(l => l.Kind));
        Assert.Equal((100f, 500f), (lights[0].ReferenceDistance, lights[0].Range));
        Near(Vector3.One, lights[0].Color);
        Near(-Vector3.UnitZ, lights[1].Direction);          // pitch -90 = straight down
        Near(new(2, 0, 0), lights[1].Color);                // the -1 HDR colour falls back to _light
        Near(Vector3.UnitX, lights[2].Direction);           // aimed at its target
        Near(new(0, 0, 0.5f), lights[2].Color);             // half brightness at the 50% distance
        Assert.Equal((64f, 256f), (lights[2].ReferenceDistance, lights[2].Range));
        Near(Vector3.Normalize(new(0, 1, -1)), lights[3].Direction);
        Near(new(2, 2, 2), lights[3].Color);                // HDR 1020/255 × _lightscaleHDR
        Near(Vector3.One, SourceLights.Read(EntityLump.Parse(Lights), false, out _)[3].Color);
    }

    [Fact]
    public void LightsExportAsPunctualLights()
    {
        var bsp = BspGeometryTests.QuadBsp(20, extra: new Dictionary<int, (int, byte[])> { [BspLumpId.Entities] = (0, Encoding.ASCII.GetBytes(Lights + "\0")) });
        using var fs = ModelTests.MountMemory(new() { ["maps/lit.bsp"] = bsp });
        var (gltf, r) = Export(fs, e => e.AddMap("maps/lit.bsp"), new GltfExportOptions { Lights = true });
        Assert.Equal(4, r.Lights);
        var nodes = gltf.LogicalNodes.Where(n => n.PunctualLight is not null).ToList();
        Assert.Equal(4, nodes.Count);
        var lamp = nodes.Single(n => n.Name == "light_spot lamp");
        Near(new(0, 100 * 0.0254f, 0), lamp.WorldMatrix.Translation);
        Near(-Vector3.UnitY, Vector3.TransformNormal(-Vector3.UnitZ, lamp.WorldMatrix)); // glTF lights shine along -Z; Source down is glTF -Y
        Assert.Equal(PunctualLightType.Spot, lamp.PunctualLight.LightType);
        Assert.Equal(45, lamp.PunctualLight.OuterConeAngle * 180 / MathF.PI, 2);
        Near(new(1, 0, 0), lamp.PunctualLight.Color);
        Assert.Equal(MathF.PI * 2 * 2.54f * 2.54f, lamp.PunctualLight.Intensity, 2);
        Assert.Equal(500 * 0.0254f, nodes[0].PunctualLight.Range, 3);
        Assert.Equal(0, Export(fs, e => e.AddMap("maps/lit.bsp"), new GltfExportOptions()).Result.Lights);
    }
}
