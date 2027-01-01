using System.Numerics;
using SharpGLTF.Schema2;
using SourceFormats;
using SourceFormats.Materials;
using SourceFormats.Textures;
using SourceGltf;
using SourceImporter.Mod;

/// <summary>Grain, relief, reflections and glowing flows of materials (owner's list from Black Mesa, 2026-12-31).</summary>
public class SurfaceTests
{
    const string Material = "materials/dev/dev_measuregeneric01.vmt";

    /// <summary>VTF 7.2, BGRA8888, one mip, from RGBA.</summary>
    static byte[] Vtf(int size, Func<int, int, (int R, int G, int B, int A)> at)
    {
        var data = GlowTests.Vtf((ushort)size, (ushort)size, 255);
        for (var i = 0; i < size * size; i++)
        {
            var (r, g, b, a) = at(i % size, i / size);
            (data[80 + i * 4], data[81 + i * 4], data[82 + i * 4], data[83 + i * 4]) = ((byte)b, (byte)g, (byte)r, (byte)a);
        }
        return data;
    }

    static byte[] Flat(int r, int g, int b, int a = 255) => Vtf(8, (_, _) => (r, g, b, a));

    static T With<T>(string vmt, Dictionary<string, byte[]> textures, Func<ModelRoot, GltfExporter, T> look, Dictionary<int, (int, byte[])>? lumps = null, string material = "", bool sharp = true)
    {
        var files = textures.ToDictionary(t => $"materials/{t.Key}", t => t.Value);
        files[Material] = System.Text.Encoding.ASCII.GetBytes(vmt);
        files["maps/quad.bsp"] = BspGeometryTests.QuadBsp(20, extra: lumps);
        using var fs = ModelTests.MountMemory(files);
        var exporter = new GltfExporter(fs, new() { Lighting = BakedLighting.VertexColors, SplitTransparent = true, Motions = true, Shine = true, SharpShine = sharp });
        Assert.True(exporter.AddMap("maps/quad.bsp"));
        var path = Path.Combine(Path.GetTempPath(), $"rst-{Guid.NewGuid():N}.glb");
        try { exporter.Save(path); return look(ModelRoot.Load(path), exporter); }
        finally { File.Delete(path); }
    }

    static (byte[] Rgba, int Width) Pixels(ReadOnlyMemory<byte> file) { var i = StbImageSharp.ImageResult.FromMemory(file.ToArray(), StbImageSharp.ColorComponents.RedGreenBlueAlpha); return (i.Data, i.Width); }
    static (byte[] Rgba, int Width) Picture(ModelRoot g, string material = "(baked)") => Pixels(g.LogicalMaterials.Single(m => m.Name.Contains(material)).FindChannel("BaseColor")!.Value.Texture.PrimaryImage.Content.Content);

    [Fact]
    public void GrainIsWorkedIntoThePicture()
    {
        // Half dark, half bright, three times over 96 texels; 3.2 becomes 3.
        var textures = new Dictionary<string, byte[]> { ["a.vtf"] = Vtf(96, (_, _) => (188, 188, 188, 255)), ["d.vtf"] = Vtf(32, (x, _) => x < 16 ? (64, 64, 64, 255) : (191, 191, 191, 255)) };
        const string Start = "LightmappedGeneric { $basetexture a $detail d $detailscale 3.2 ";
        var (px, w) = With(Start + "}", textures, (g, _) => Picture(g));
        Assert.Equal(96, w);
        // Linear 0.503 x 2 x 0.25 and x 2 x 0.75.
        foreach (var x in new[] { 8, 40, 72 }) Assert.InRange(px[(48 * w + x) * 4], 132, 142);
        foreach (var x in new[] { 24, 56, 88 }) Assert.InRange(px[(48 * w + x) * 4], 221, 231);
        (px, w) = With(Start + "$detailblendfactor 0 }", textures, (g, _) => Picture(g));
        Assert.InRange(px[8 * 4], 186, 190);
        // Every reader of the same texture has it its own way.
        Assert.Null(GltfMaterials.DetailRepeats(VmtMaterial("LightmappedGeneric { $detail d $detailscale .1 }")));
        Assert.Equal((4, 4), GltfMaterials.DetailRepeats(VmtMaterial("LightmappedGeneric { $detail d }")));
        Assert.Equal((2, 7), GltfMaterials.DetailRepeats(VmtMaterial("LightmappedGeneric { $detail d $detailscale \"[2 7.3]\" }")));
        Assert.Null(GltfMaterials.DetailRepeats(VmtMaterial("LightmappedGeneric { $basetexture a }")));
    }

    static VmtMaterial VmtMaterial(string text)
    {
        using var fs = ModelTests.MountMemory(new() { ["materials/x.vmt"] = System.Text.Encoding.ASCII.GetBytes(text) });
        return new MaterialLoader(fs).Load("x")!;
    }

    [Theory]
    [InlineData(0, 255, 0.5f)] // 2 x 0.5 x (1 + ...): see below
    [InlineData(3, 255, 1)]
    [InlineData(8, 0, 1)]
    public void EveryKindOfGrain(int mode, byte detail, float factor)
    {
        byte[] texel = [188, 188, 188, 255];
        GltfMaterials.Combine(texel, [detail, detail, detail, 255], factor, mode, Vector3.One);
        // 0: 0.503 x lerp(1, 2, 0.5) = 0.754; 3: only the grain; 8: times nothing.
        Assert.InRange(texel[0], mode switch { 0 => 224, 3 => 255, _ => 0 }, mode switch { 0 => 228, 3 => 255, _ => 0 });
        Assert.Equal(255, texel[3]);
    }

    [Fact]
    public void SelfShadowedBumpsMakeDentsDarkerAndKeepTheBrightness()
    {
        var textures = new Dictionary<string, byte[]> { ["a.vtf"] = Vtf(64, (_, _) => (128, 128, 128, 255)), ["b.vtf"] = Vtf(64, (x, _) => x < 32 ? (100, 100, 100, 255) : (156, 156, 156, 255)) };
        var (px, w) = With("LightmappedGeneric { $basetexture a $bumpmap b $ssbump 1 }", textures, (g, _) => Picture(g));
        Assert.InRange(px[(32 * w + 10) * 4], 108, 118);
        Assert.InRange(px[(32 * w + 50) * 4], 136, 146);
        (px, w) = With("LightmappedGeneric { $basetexture a $bumpmap b }", textures, (g, _) => Picture(g)); // an ordinary one
        Assert.InRange(px[(32 * w + 10) * 4], 126, 130);
    }

    static (MaterialShine Shine, (byte[] Rgba, int Width)? Map)? ShineOf(string vmt, Dictionary<string, byte[]> textures) => With(vmt, textures, (_, e) =>
    {
        byte[]? file = null;
        var all = e.Shines((bytes, _) => { file = bytes; return "f"; });
        return all.Count == 0 ? ((MaterialShine, (byte[], int)?)?)null : (Assert.Single(all), file is null ? null : Pixels(file));
    });

    [Theory]
    [InlineData("LightmappedGeneric { $basetexture a $envmap env_cubemap }")]
    [InlineData("LightmappedGeneric { $basetexture a $envmap env_cubemap $envmaptint \"[.3 .3 .3]\" }")]
    [InlineData("VertexLitGeneric { $basetexture a $phong 1 $phongboost 3 $phongexponent 60 }")]
    public void TheWorldsSunMakesNoWhiteStreaks(string vmt)
    {
        var textures = new Dictionary<string, byte[]> { ["a.vtf"] = Flat(200, 200, 200) };
        var (sharp, soft) = (ShineOf(vmt, textures)!.Value.Shine, With(vmt, textures, (_, e) => e.Shines((_, _) => "f")[0], sharp: false));
        static float Peak(MaterialShine s) => s.Color.Max() / (4 * MathF.Pow(1 - s.Smoothness, 4));
        Assert.InRange(Peak(soft), 0, 0.125f);
        Assert.True(Peak(sharp) > 0.5f, $"{Peak(sharp)}"); // what it was
        Assert.Equal(sharp.Color[0] / 2, soft.Color[0], 3);
    }

    [Fact]
    public void ReflectionsFollowTheirMask()
    {
        var textures = new Dictionary<string, byte[]> { ["a.vtf"] = Flat(200, 200, 200, 64), ["n.vtf"] = Vtf(8, (x, _) => (128, 128, 255, x < 4 ? 0 : 255)), ["m.vtf"] = Vtf(8, (x, _) => x < 4 ? (255, 255, 255, 255) : (0, 0, 0, 255)) };
        const string Start = "LightmappedGeneric { $basetexture a $bumpmap n $envmap env_cubemap $envmaptint \"[.5 .5 .5]\" ";
        var plain = ShineOf(Start + "}", textures)!.Value;
        Assert.Null(plain.Map);
        Assert.Equal("DEV/DEV_MEASUREGENERIC01 (baked)", plain.Shine.Material);
        Assert.Equal(0.5f, plain.Shine.Color[0], 3);
        Assert.InRange(plain.Shine.Smoothness, 0.5f, 0.85f);

        (int Left, int Right) Sides(string more) { var (px, w) = ShineOf(Start + more + "}", textures)!.Value.Map!.Value; return (px[4 * 1], px[4 * (w - 2)]); }
        Assert.Equal((0, 188), Sides("$normalmapalphaenvmapmask 1 "));
        Assert.Equal((188, 0), Sides("$envmapmask m "));
        var (inverted, _) = Sides("$basealphaenvmapmask 1 "); // 0.5 x (1 - 0.25)
        Assert.InRange(inverted, 160, 168);
        // Masked away: not even at a flat angle.
        Assert.Equal(0, ShineOf(Start + "$normalmapalphaenvmapmask 1 }", textures)!.Value.Map!.Value.Rgba[4 + 3]);

        // Contrast squares it; what's too faint to see isn't drawn at all.
        Assert.Equal(0.25f, ShineOf(Start + "$envmapcontrast 1 }", textures)!.Value.Shine.Color[0], 3);
        Assert.Null(ShineOf("LightmappedGeneric { $basetexture a $envmap env_cubemap $envmaptint \"[.1 .1 .1]\" $envmapcontrast 1 }", textures));
        Assert.Null(ShineOf("LightmappedGeneric { $basetexture a }", textures));
        Assert.Null(ShineOf("UnlitGeneric { $basetexture a $envmap env_cubemap }", textures));
        // Nothing in the holes of a fence.
        Assert.InRange(ShineOf(Start + "$alphatest 1 }", textures)!.Value.Map!.Value.Rgba[0], 90, 105);
    }

    [Fact]
    public void HighlightsAreAsWideAsTheirExponentSays()
    {
        var textures = new Dictionary<string, byte[]> { ["a.vtf"] = Flat(200, 200, 200), ["e.vtf"] = Vtf(8, (x, _) => x < 4 ? (0, 0, 0, 255) : (255, 0, 0, 255)) };
        MaterialShine Of(string more) => ShineOf("VertexLitGeneric { $basetexture a $phong 1 $phongboost 2 " + more + "}", textures)!.Value.Shine;
        Assert.Equal(0.06f, Of("$phongexponent 20 ").Color[0], 3);
        Assert.True(Of("$phongexponent 100 ").Smoothness > Of("$phongexponent 5 ").Smoothness + 0.2f);
        Assert.True(Of("$phongexponent 5 $rimlight 1 $rimlightboost 2 ").Smoothness > Of("$phongexponent 5 ").Smoothness);
        var (px, w) = ShineOf("VertexLitGeneric { $basetexture a $phong 1 $phongboost 2 $phongexponenttexture e }", textures)!.Value.Map!.Value;
        Assert.True(px[(w - 2) * 4 + 3] > px[4 + 3] + 80);
        Assert.Equal(0.5f, GltfMaterials.Smoothness(30), 2);
    }

    [Fact]
    public void LightFlowsOverTheSurface()
    {
        var textures = new Dictionary<string, byte[]> { ["a.vtf"] = Flat(200, 200, 200), ["where.vtf"] = Flat(255, 0, 0), ["through.vtf"] = Flat(128, 128, 128) };
        const string Start = "VertexLitGeneric { $basetexture a $emissiveblendenabled 1 $emissiveblendbasetexture where $emissiveblendtexture through $emissiveblendtint \"[1 1 1]\" $emissiveblendstrength 2 ";
        var (nodes, tint) = With(Start + "}", textures, (g, e) =>
        {
            Assert.Empty(e.Motions((_, _) => "f"));
            return (g.LogicalNodes.Count(n => n.Name?.StartsWith(GltfMaterials.AdditiveNode) == true), g.LogicalMaterials.Single(m => m.Name.Contains("(flow)")).FindChannel("BaseColor")!.Value.Color);
        });
        Assert.Equal(1, nodes);
        Assert.InRange(tint.X, 0.42f, 0.45f); // 2 x 0.216
        var motion = With(Start + "$emissiveblendscrollvector \"[0.5 0]\" }", textures, (_, e) => Assert.Single(e.Motions((_, _) => "f")));
        Assert.Contains("(flow)", motion.Material);
        Assert.NotNull(motion.Mask);
        Assert.Equal(0.5f, motion.MaskTexture!.Speed![0], 3);
        Assert.InRange(motion.MaskTint[0], 4.5f, 4.8f);
    }

    [Fact]
    public void APictureOfTheLightItself()
    {
        var textures = new Dictionary<string, byte[]> { ["a.vtf"] = Flat(200, 200, 200, 0), ["l.vtf"] = Flat(255, 0, 0) };
        string[] Names(string light) => With($"VertexLitGeneric {{ $basetexture a $selfillum 1 $selfillumtexture {light} }}", textures, (g, _) => g.LogicalMaterials.Select(m => m.Name[(m.Name.IndexOf('(') is var i and > 0 ? i : 0)..]).Order().ToArray());
        Assert.Contains("(flow)", Names("l"));
        Assert.DoesNotContain("(glow)", Names("l"));
        Assert.Contains("(glow)", Names("a"));
        Assert.DoesNotContain("(flow)", Names("a"));
    }

    static byte[] Cubemap(Func<int, (int, int, int)> side, int size = 8)
    {
        var one = GlowTests.Vtf((ushort)size, (ushort)size, 255);
        var data = new byte[80 + 6 * size * size * 4];
        one.AsSpan(0, 80).CopyTo(data);
        BitConverter.TryWriteBytes(data.AsSpan(20), 0x4000);
        BitConverter.TryWriteBytes(data.AsSpan(26), (ushort)0xFFFF); // no sphere map after the sides
        for (var i = 0; i < 6 * size * size; i++)
        {
            var (r, g, b) = side(i / (size * size));
            (data[80 + i * 4], data[81 + i * 4], data[82 + i * 4], data[83 + i * 4]) = ((byte)b, (byte)g, (byte)r, 255);
        }
        return data;
    }

    [Fact]
    public void TheSurroundingsComeFromTheMap()
    {
        // Only the side upwards is lit, red; the cubemap stands at 10 20 30.
        var cube = Cubemap(s => s == 4 ? (255, 0, 0) : (0, 0, 0));
        Assert.Equal(1, ManagedVtf.DecodeCube(cube)!.Value.Sides[4][0].X, 3);
        Assert.Null(ManagedVtf.DecodeCube(GlowTests.Vtf(8, 8, 255)));
        var lump = new[] { 10, 20, 30, 0 }.SelectMany(BitConverter.GetBytes).ToArray();
        var (one, at) = With("LightmappedGeneric { $basetexture a }", new() { ["maps/quad/c10_20_30.vtf"] = cube, ["a.vtf"] = Flat(9, 9, 9) },
            (g, e) => (Assert.Single(e.Reflections), g.LogicalNodes.Single(n => n.Name.StartsWith(GltfExporter.ReflectionNode)).WorldMatrix.Translation), new() { [42] = (0, lump) });
        Assert.True(at.X > 0 && at.Y > 0 && at.Z < 0); // y up, north is -z
        var read = new CubeReader(one.Light, one.Side);
        Assert.Equal(4, read.Levels);
        Assert.Equal(1, read.Look(Vector3.UnitZ, 0).X, 1);
        Assert.Equal(0, read.Look(Vector3.UnitX, 0).X);
        Assert.Equal(0, read.Look(Vector3.UnitZ, 0).Y);
        // Blurred: some of it gets round the corner, none to the far side of a clear one.
        Assert.True(read.Look(Vector3.UnitZ, 3).X is > 0.3f and < 1);
        Assert.Equal(one.Light.Length, 4 * 6 * (64 + 16 + 4 + 1));
    }

    [Fact]
    public void ACubemapKeepsItsLightAboveWhite()
    {
        var sides = Enumerable.Range(0, 6).Select(_ => Enumerable.Repeat(new Vector3(20, 5, 0.25f), 16 * 16).ToArray()).ToArray();
        var read = new CubeReader(CubeLight.Pack(CubeLight.Blur(sides, 16)), 16);
        for (var level = 0; level < read.Levels; level++)
        {
            var c = read.Look(new(0.3f, -0.8f, 0.5f), level);
            Assert.InRange(c.X, 19.5f, 20.1f);
            Assert.InRange(c.Y, 4.8f, 5.1f);
            Assert.InRange(c.Z, 0.1f, 0.26f);
        }
    }

    /// <summary>MaxTextureSize: the picture in the file is the game's own size up to there, never larger.</summary>
    [Theory]
    [InlineData(4096, 256, 256)]
    [InlineData(4096, 4096, 4096)]
    [InlineData(4096, 2048, 2048)]
    [InlineData(4096, 1024, 1024)]
    [InlineData(1024, 2048, 1024)]
    [InlineData(1024, 4096, 1024)]
    [InlineData(4096, 8192, 4096)]
    public void TexturesAreAsLargeAsAskedFor(int most, int game, int wanted)
    {
        var mips = (int)Math.Log2(game) + 1;
        var files = SyntheticModel.Files("models/synth/quad");
        files["materials/synth/quad.vmt"] = "VertexLitGeneric { $basetexture synth/quad }"u8.ToArray();
        files["materials/synth/quad.vtf"] = ManagedVtfTests.Vtf(2, 13, game, game, mips, (size, _) => new byte[size]);
        var folder = Directory.CreateTempSubdirectory("size").FullName;
        try
        {
            foreach (var (name, bytes) in files) { var f = Path.Combine(folder, "game", name); Directory.CreateDirectory(Path.GetDirectoryName(f)!); File.WriteAllBytes(f, bytes); }
            File.WriteAllText(Path.Combine(folder, "game/gameinfo.txt"), "\"GameInfo\" { game \"T\" FileSystem { SteamAppId 220 SearchPaths { game |gameinfo_path|. } } }");
            var item = Assert.Single(SourceImport.DropImporter.Convert(Path.Combine(folder, "game/models/synth/quad.mdl"), new() { CacheDirectory = Path.Combine(folder, "cache"), SteamRoot = Path.Combine(folder, "none"), Mounts = "", MaxTextureSize = most }).Items);
            var image = SharpGLTF.Schema2.ModelRoot.Load(item.File).LogicalImages.Max(i => StbImageSharp.ImageResult.FromMemory(i.Content.Content.ToArray()).Width);
            Assert.Equal(wanted, image);
            Assert.Contains($"{game} (1)", item.Textures);
            Assert.Contains(game > most ? "1 made smaller" : "none made smaller", item.Textures);
        }
        finally { Directory.Delete(folder, true); }
    }
}
