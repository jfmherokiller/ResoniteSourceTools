using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using SharpGLTF.Schema2;
using SourceEntities;
using SourceFormats;
using SourceGltf;
using Xunit.Abstractions;

/// <summary>
/// Baked BSP light: ColorRGBExp32 decoding, per-face lightmap bounds and styles (BspLightmaps), and the opt-in glTF lighting modes.
/// Synthetic quads use BspGeometryTests.QuadBsp: one 64x64 face, lightmap vecs 1/16 → 5x5 luxels, lightofs 4 after one average colour.
/// </summary>
public partial class BspLightingTests(ITestOutputHelper output)
{
    // dface_t v1 (56 bytes), the QuadBsp face with its light fields replaced.
    static byte[] Face(uint styles, int lightOffset, int sizeX = 4, int sizeY = 4)
    {
        var ms = new MemoryStream(); var w = new BinaryWriter(ms);
        w.Write((ushort)0); w.Write((byte)0); w.Write((byte)0); w.Write(0); w.Write((short)4); w.Write((short)0); w.Write((short)-1); w.Write((short)-1);
        w.Write(styles); w.Write(lightOffset); w.Write(4096f); w.Write(0); w.Write(0); w.Write(sizeX); w.Write(sizeY); w.Write(0); w.Write((ushort)0); w.Write((ushort)0); w.Write(0);
        return ms.ToArray();
    }

    // texinfo_t with the QuadBsp projections and the given SURF_* flags.
    static byte[] TexInfo(int flags)
    {
        var ms = new MemoryStream(); var w = new BinaryWriter(ms);
        foreach (var f in new[] { 1f, 0, 0, 0, 0, 1, 0, 0, 0.0625f, 0, 0, 0, 0, 0.0625f, 0, 0 }) w.Write(f);
        w.Write(flags); w.Write(0);
        return ms.ToArray();
    }

    // Lighting lump: average colours (one per style), then per style `blocks` x 25 samples of value(style, block, x, y) as RGBExp32 bytes.
    static byte[] Lighting(int styles, Func<int, int, int, int, (byte R, byte G, byte B, sbyte E)> value, int blocks = 1)
    {
        var data = new List<byte>();
        for (var s = 0; s < styles; s++) data.AddRange([9, 9, 9, 0]);
        for (var s = 0; s < styles; s++)
            for (var b = 0; b < blocks; b++)
                for (var y = 0; y < 5; y++)
                    for (var x = 0; x < 5; x++) { var (r, g, bl, e) = value(s, b, x, y); data.AddRange([r, g, bl, (byte)e]); }
        return [.. data];
    }

    static BspGeometry Geometry(byte[] bsp) => BspGeometry.Read(BspFile.Read(new MemoryStream(bsp)));

    static byte[] LitQuad(uint styles, int offset, byte[] ldr, byte[]? hdr = null, int texFlags = 0, int sizeX = 4, int sizeY = 4, string? entities = null)
    {
        var extra = new Dictionary<int, (int, byte[])>
        {
            [BspLumpId.Faces] = (1, Face(styles, offset, sizeX, sizeY)),
            [BspLumpId.Lighting] = (1, ldr),
            [BspLumpId.TexInfo] = (0, TexInfo(texFlags)),
        };
        if (hdr is not null) { extra[BspLumpId.LightingHdr] = (1, hdr); extra[BspLumpId.FacesHdr] = (1, Face(styles, offset, sizeX, sizeY)); }
        if (entities is not null) extra[BspLumpId.Entities] = (0, Encoding.ASCII.GetBytes(entities + "\0"));
        return BspGeometryTests.QuadBsp(20, extra: extra);
    }

    static void Near(Vector3 expected, Vector3 actual) => Assert.True(Vector3.Distance(expected, actual) < 1e-5f, $"{actual} vs {expected}");

    [Fact]
    public void DecodesColorRgbExp32()
    {
        Near(new Vector3(1, 128 / 255f, 0), BspLightmaps.Decode([255, 128, 0, 0]));
        Near(new Vector3(100 / 255f * 4, 0, 50 / 255f * 4), BspLightmaps.Decode([100, 0, 50, 2]));
        Near(new Vector3(200 / 255f / 8, 0, 0), BspLightmaps.Decode([200, 0, 0, unchecked((byte)-3)]));
    }

    [Fact]
    public void ReadsStyleZeroSamplesAndSamplesBilinearly()
    {
        var g = Geometry(LitQuad(0xFFFFFF00, 4, Lighting(1, (_, _, x, y) => ((byte)(x * 50), (byte)(y * 50), 0, 0))));
        var (faces, lit) = g.LitFaces();
        Assert.Equal(BspLumpId.Lighting, lit.Lump); // no HDR lump: LDR
        var lm = BspLightmaps.Read(g, lit, faces[0], s => s == 0, out var problem);
        Assert.Null(problem);
        Assert.NotNull(lm);
        Assert.Equal((5, 5), (lm.Width, lm.Height));
        Near(new Vector3(150 / 255f, 100 / 255f, 0), lm.Samples[2 * 5 + 3]);
        var mid = lm.Sample(1.5f, 2.25f);
        Assert.Equal(75 / 255f, mid.X, 5);
        Assert.Equal(112.5f / 255f, mid.Y, 5);
        Assert.Equal(lm.Sample(4, 4), lm.Sample(99, 99)); // clamped
    }

    [Fact]
    public void BumpedFacesReadTheUnbumpedBlockAndStylesStrideOverBumpBlocks()
    {
        // Two styles (0, 32), each 4 blocks; only block 0 of each style carries light.
        var data = Lighting(2, (s, b, _, _) => b == 0 ? ((byte)(s == 0 ? 40 : 10), (byte)0, (byte)0, (sbyte)0) : ((byte)255, (byte)255, (byte)255, (sbyte)0), blocks: 4);
        var g = Geometry(LitQuad(0xFFFF2000, 8, data, texFlags: BspTexInfo.SurfBumpLight));
        var (faces, lit) = g.LitFaces();
        Assert.Equal(50 / 255f, BspLightmaps.Read(g, lit, faces[0], _ => true, out _)!.Samples[12].X, 5);
        Assert.Equal(40 / 255f, BspLightmaps.Read(g, lit, faces[0], s => s == 0, out _)!.Samples[12].X, 5);
        Assert.Equal(10 / 255f, BspLightmaps.Read(g, lit, faces[0], s => s == 32, out _)!.Samples[12].X, 5);
    }

    [Theory]
    [InlineData(4, 4, 4, 1 + 24, "outside lump")]       // lump one sample short
    [InlineData(100000, 4, 4, 1 + 25, "outside lump")]  // offset past the end
    [InlineData(int.MaxValue - 8, 4, 4, 1 + 25, "outside lump")] // offset + size overflows int
    [InlineData(4, -1, 4, 1 + 25, "out of range")]
    [InlineData(4, 4, 100000, 1 + 25, "out of range")]
    public void RejectsMalformedOffsetsAndSizesWithoutThrowing(int offset, int sizeX, int sizeY, int samples, string expected)
    {
        var g = Geometry(LitQuad(0xFFFFFF00, offset, new byte[samples * 4], sizeX: sizeX, sizeY: sizeY));
        var (faces, lit) = g.LitFaces();
        Assert.Null(BspLightmaps.Read(g, lit, faces[0], _ => true, out var problem));
        Assert.Contains(expected, problem);
    }

    [Fact]
    public void UnlitFacesHaveNoLightmapAndNoProblem()
    {
        var g = Geometry(LitQuad(0xFFFFFFFF, -1, new byte[104]));
        var (faces, lit) = g.LitFaces();
        Assert.Null(BspLightmaps.Read(g, lit, faces[0], _ => true, out var problem));
        Assert.Null(problem);
    }

    [Fact]
    public void InitialStylesFollowLightEntitySpawnflags()
    {
        var lump = EntityLump.Parse("{\n\"classname\" \"light\"\n\"style\" \"32\"\n\"spawnflags\" \"1\"\n}\n{\n\"classname\" \"light_spot\"\n\"style\" \"33\"\n\"spawnflags\" \"0\"\n}\n");
        var on = LightStyles.Selector(LightStyleSelection.Initial, lump);
        Assert.True(on(0)); Assert.True(on(5)); Assert.False(on(32)); Assert.True(on(33)); Assert.True(on(40)); // 40: no light entity → assume on
        Assert.False(LightStyles.Selector(LightStyleSelection.Static, lump)(33));
        Assert.True(LightStyles.Selector(LightStyleSelection.All, lump)(32));
    }

    static ModelRoot Export(byte[] bsp, GltfExportOptions options, out GltfExportResult result, Dictionary<string, byte[]>? files = null)
    {
        var all = new Dictionary<string, byte[]>(files ?? []) { ["maps/quad.bsp"] = bsp };
        using var fs = ModelTests.MountMemory(all);
        var path = Path.Combine(Path.GetTempPath(), $"rst-{Guid.NewGuid():N}.glb");
        try
        {
            var exporter = new GltfExporter(fs, options);
            Assert.True(exporter.AddMap("maps/quad.bsp"));
            result = exporter.Save(path);
            return ModelRoot.Load(path); // SharpGLTF validates the file
        }
        finally { File.Delete(path); }
    }

    static IEnumerable<MeshPrimitive> Primitives(ModelRoot m) => m.LogicalMeshes.SelectMany(x => x.Primitives);

    [Fact]
    public void DefaultExportHasNoVertexColoursOrUnlitMaterials()
    {
        var gltf = Export(LitQuad(0xFFFFFF00, 4, Lighting(1, (_, _, _, _) => (10, 10, 10, 0))), new GltfExportOptions { MaxTextureSize = 64 }, out var r);
        var prim = Assert.Single(Primitives(gltf));
        Assert.Equal(new[] { "NORMAL", "POSITION", "TEXCOORD_0" }, prim.VertexAccessors.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());
        Assert.DoesNotContain("KHR_materials_unlit", gltf.ExtensionsUsed);
        Assert.Null(r.Lighting);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void VertexColoursSampleTheChosenLumpAtEachCorner(bool hdr)
    {
        var ldr = Lighting(1, (_, _, x, y) => ((byte)(x * 50), (byte)(y * 50), 0, 0));
        var hdrData = Lighting(1, (_, _, x, y) => (0, (byte)(x * 25), (byte)(y * 25), 0));
        var gltf = Export(LitQuad(0xFFFFFF00, 4, ldr, hdrData), new GltfExportOptions { MaxTextureSize = 64, Lighting = BakedLighting.VertexColors, LightingHdr = hdr }, out var r);
        Assert.Equal(hdr ? "LIGHTING_HDR" : "LIGHTING", Assert.Single(r.Lighting!).Lump);
        Assert.Contains("KHR_materials_unlit", gltf.ExtensionsUsed);
        var prim = Assert.Single(Primitives(gltf));
        var pos = prim.GetVertexAccessor("POSITION").AsVector3Array();
        var col = prim.GetVertexAccessor("COLOR_0").AsColorArray();
        Assert.Equal(4, pos.Count);
        for (var i = 0; i < pos.Count; i++)
        {
            // glTF (x, y, z) = Source (x, z, -y) x 0.0254; luxel = Source xy / 16.
            int x = (int)MathF.Round(pos[i].X / 0.0254f / 16), y = (int)MathF.Round(-pos[i].Z / 0.0254f / 16);
            var expected = hdr ? new Vector4(0, x * 25 / 255f, y * 25 / 255f, 1) : new Vector4(x * 50 / 255f, y * 50 / 255f, 0, 1);
            Assert.True(Vector4.Distance(expected, col[i]) < 0.6f / 255, $"vertex {i} luxel ({x}, {y}): {col[i]} vs {expected}");
        }
    }

    [Fact]
    public void MalformedLightOffsetExportsWhiteWithAWarning()
    {
        var gltf = Export(LitQuad(0xFFFFFF00, 4000, new byte[104]), new GltfExportOptions { MaxTextureSize = 64, Lighting = BakedLighting.VertexColors }, out var r);
        Assert.All(Assert.Single(Primitives(gltf)).GetVertexAccessor("COLOR_0").AsColorArray(), c => Assert.Equal(Vector4.One, c));
        Assert.Contains(r.Warnings, w => w.Contains("outside lump"));
    }

    [Fact]
    public void AtlasBakesAlbedoTimesLightAtTheVertexUvs()
    {
        // Untextured material with a 0.5 tint: texel = sRGB(0.5 x light).
        var vmt = Encoding.ASCII.GetBytes("\"LightmappedGeneric\"\n{\n\"$color\" \"[0.5 0.5 0.5]\"\n}\n");
        var bsp = LitQuad(0xFFFFFF00, 4, Lighting(1, (_, _, x, _) => ((byte)(x * 60), (byte)(x * 60), (byte)(x * 60), 0)));
        var files = new Dictionary<string, byte[]> { ["maps/quad.bsp"] = bsp, ["materials/dev/dev_measuregeneric01.vmt"] = vmt };
        var options = new GltfExportOptions { MaxTextureSize = 64, Lighting = BakedLighting.Atlas, AtlasSize = 64, AtlasTexelsPerLuxel = 4 };

        using var fs = ModelTests.MountMemory(files);
        var g = Geometry(bsp);
        var light = new MapLighting(g, null, "quad", options, new GltfMaterials(fs, options));
        light.Pack([(0, g.TexDatas[0].Name)]);
        var world = light.BrushLuxelToWorld(0)!;
        Assert.True(Vector3.Distance(new Vector3(32, 48, 0), world(new Vector2(2, 3))) < 1e-3f);
        Assert.NotNull(light.AtlasMaterial(0, g.TexDatas[0].Name, l => new Vector2(world(l).X / 64, world(l).Y / 64)));
        var (rgba, w, h) = light.Page(0);
        Assert.Equal((64, 32), (w, h)); // 5 luxels x 4 + 2 x 2 padding = 24 → 32 rows
        for (var x = 0; x < 5; x++)
        {
            // The vertex UV of luxel x lands on the texel whose centre is luxel x + 1/8 (4 texels per luxel), clamped at the last luxel.
            var uv = light.AtlasUv(0, new Vector2(x, 2));
            int px = (int)(uv.X * w), py = (int)(uv.Y * h);
            var expected = MapLighting.LinearToSrgb(0.5f * MathF.Min(x + 0.125f, 4) * 60 / 255f) * 255;
            Assert.InRange(rgba![(py * w + px) * 4], expected - 1.5f, expected + 1.5f);
        }

        var gltf = Export(bsp, options, out var r, files);
        var stats = Assert.Single(r.Lighting!);
        Assert.Equal((1L, 0L, 1), (stats.AtlasFaces, stats.FallbackFaces, stats.AtlasPages));
        var prim = Assert.Single(Primitives(gltf));
        Assert.StartsWith("quad_lightmap_atlas_0", prim.Material.Name);
        Assert.NotNull(prim.Material.FindChannel("BaseColor")?.Texture);
        Assert.All(prim.GetVertexAccessor("TEXCOORD_0").AsVector2Array(), uv => Assert.True(uv.X is > 0 and < 1 && uv.Y is > 0 and < 1, $"{uv}"));
    }

    [Fact]
    public void AtlasFallsBackToVertexColoursForTranslucentMaterials()
    {
        var vmt = Encoding.ASCII.GetBytes("\"LightmappedGeneric\"\n{\n\"$translucent\" \"1\"\n}\n");
        var bsp = LitQuad(0xFFFFFF00, 4, Lighting(1, (_, _, _, _) => (100, 100, 100, 0)));
        var gltf = Export(bsp, new GltfExportOptions { MaxTextureSize = 64, Lighting = BakedLighting.Atlas }, out var r,
            new() { ["materials/dev/dev_measuregeneric01.vmt"] = vmt });
        Assert.Equal((0L, 0), (r.Lighting![0].AtlasFaces, r.Lighting[0].AtlasPages));
        Assert.All(Assert.Single(Primitives(gltf)).GetVertexAccessor("COLOR_0").AsColorArray(), c => Assert.Equal(100 / 255f, c.X, 4));
    }

    // ---- installed games (return early when missing) ----

    [Fact]
    public void Hl2Background01LightingModesValidate()
    {
        using var fs = BspGeometryTests.Mount("Half-Life 2/hl2", "hl2");
        if (fs is null) return;
        foreach (var mode in new[] { BakedLighting.VertexColors, BakedLighting.Atlas })
        {
            var path = Path.Combine(Path.GetTempPath(), $"rst-{Guid.NewGuid():N}.glb");
            try
            {
                var exporter = new GltfExporter(fs, new GltfExportOptions { MaxTextureSize = 256, Lighting = mode, StaticProps = false, ModelEntities = false });
                Assert.True(exporter.AddMap("maps/background01.bsp"));
                var r = exporter.Save(path);
                var gltf = ModelRoot.Load(path);
                var stats = Assert.Single(r.Lighting!);
                output.WriteLine($"{mode}: {new FileInfo(path).Length / 1048576.0:F1} MB, {r.Triangles} triangles, {stats}");
                Assert.Equal("LIGHTING_HDR", stats.Lump);
                Assert.DoesNotContain(r.Warnings, w => w.Contains("outside lump") || w.Contains("out of range"));
                var colours = Primitives(gltf).Where(p => p.GetVertexAccessor("COLOR_0") is not null).SelectMany(p => p.GetVertexAccessor("COLOR_0").AsColorArray()).ToList();
                Assert.All(Primitives(gltf), p => Assert.NotNull(p.GetVertexAccessor("COLOR_0")));
                // Lit interiors: most vertex light is neither black nor saturated white.
                if (mode == BakedLighting.VertexColors) Assert.True(colours.Count(c => c.X is > 0.01f and < 0.99f) > colours.Count / 2);
                else Assert.True(stats.AtlasFaces > 1000 && stats.AtlasPages >= 1 && stats.AtlasBytes > 0);
            }
            finally { File.Delete(path); }
        }
    }

    [Fact]
    public void Hl2TrainstationSwitchableStylesStartAsTheirLights()
    {
        using var fs = BspGeometryTests.Mount("Half-Life 2/hl2", "hl2");
        if (fs is null) return;
        var bsp = BspFile.Load(fs, "maps/d1_trainstation_01.bsp")!;
        var g = BspGeometry.Read(bsp);
        var lump = EntityLump.Load(fs, "maps/d1_trainstation_01.bsp");
        var initial = LightStyles.Selector(LightStyleSelection.Initial, lump);
        var styles = g.LitFaces().Faces.SelectMany(f => BspLightmaps.Styles(f)).Where(s => s != 0).Distinct().Order().ToArray();
        Assert.Equal(new[] { 32, 33, 34, 35, 36, 37 }, styles);
        // se_l / se (33, 34) and start_disaster_red_lights (36) are "initially dark".
        Assert.Equal(new[] { 32, 35, 37 }, styles.Where(initial).ToArray());
        var (faces, lit) = g.LitFaces();
        int read = 0, problems = 0;
        for (var i = 0; i < faces.Length; i++)
        {
            if (BspLightmaps.Read(g, lit, faces[i], initial, out var p) is not null) read++;
            if (p is not null) problems++;
        }
        output.WriteLine($"d1_trainstation_01: {read} lit faces read from {lit.Lump}, {problems} problems");
        Assert.Equal(0, problems);
        Assert.True(read > 8000);
    }
}
