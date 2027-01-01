using System.Numerics;
using System.Text;
using SharpGLTF.Schema2;
using SourceFormats;
using SourceFormats.Models;
using SourceGltf;

/// <summary>Decals, ropes, terrain layers, vrad's per-vertex prop light and .phy collision on the synthetic map.</summary>
public partial class MapWorldTests
{
    static readonly GltfExportOptions Detailed = new() { Lighting = BakedLighting.VertexColors, LightHeadroom = 4, SplitTransparent = true, Decals = true, TerrainLayers = true };

    static Dictionary<string, byte[]> Decal(string shader = "LightmappedGeneric", string more = "\"$translucent\" \"1\"", byte blue = 0) => new()
    {
        ["materials/decals/sign.vmt"] = Encoding.ASCII.GetBytes($"\"{shader}\"\n{{\n\"$basetexture\" \"decals/sign\"\n{more}\n}}\n"),
        ["materials/decals/sign.vtf"] = ManagedVtfTests.Vtf(2, 0, 32, 16, 1, (n, _) => [.. Enumerable.Range(0, n).Select(i => i % 4 == 0 ? (byte)128 : blue)]),
    };

    /// <summary>World-space corners (Source units) and texture coordinates of the parts a material draws.</summary>
    static List<(Vector3 P, Vector2 Uv, Vector4 Colour, Vector3 Normal)> Drawn(ModelRoot gltf, string material) =>
        gltf.LogicalNodes.Where(n => n.Mesh is not null).SelectMany(n => n.Mesh.Primitives.Where(p => p.Material.Name.StartsWith(material, StringComparison.Ordinal)).SelectMany(p =>
        {
            var pos = p.GetVertexAccessor("POSITION").AsVector3Array(); var uv = p.GetVertexAccessor("TEXCOORD_0").AsVector2Array(); var c = p.GetVertexAccessor("COLOR_0").AsColorArray();
            Vector3 At(int i) { var v = Vector3.Transform(pos[i], n.WorldMatrix) / 0.0254f; return new(v.X, -v.Z, v.Y); }
            return p.GetTriangleIndices().SelectMany(t => { var normal = Normal([At(t.A), At(t.B), At(t.C)]); return new[] { t.A, t.B, t.C }.Select(i => (At(i), uv[i], c[i], normal)); });
        })).ToList();

    [Fact]
    public void InfodecalsLandOnTheirSurfaceUprightAndClipped()
    {
        // 32x16 units on the 64x64 floor, hanging over the x = 0 edge; the named one waits for a trigger and the far one touches nothing.
        var entities = Worldspawn + """
            { "classname" "infodecal" "texture" "decals/sign" "origin" "10 30 2" }
            { "classname" "infodecal" "texture" "decals/sign" "origin" "40 30 0" "targetname" "later" }
            { "classname" "infodecal" "texture" "decals/sign" "origin" "500 30 0" }
            """;
        var (gltf, r) = Export(World(entities), Detailed, Decal());
        var drawn = Drawn(gltf, "decals/sign");
        Assert.NotEmpty(drawn);
        Assert.All(drawn, v => { Near(Vector3.UnitZ, v.Normal); Assert.Equal(0.25f, v.P.Z, 3); });
        Assert.Equal((0f, 26f, 22f, 38f), (MathF.Round(drawn.Min(v => v.P.X), 2), MathF.Round(drawn.Max(v => v.P.X), 2), MathF.Round(drawn.Min(v => v.P.Y), 2), MathF.Round(drawn.Max(v => v.P.Y), 2)));
        // Texture right = +x, down = -y seen from above.
        Assert.All(drawn, v => { Assert.Equal((v.P.X + 6) / 32, v.Uv.X, 3); Assert.Equal((38 - v.P.Y) / 16, v.Uv.Y, 3); });
        Assert.All(gltf.LogicalNodes.Where(n => n.Mesh?.Primitives.Any(p => p.Material.Name.StartsWith("decals/sign", StringComparison.Ordinal)) == true), n => Assert.Equal(GltfMaterials.BlendedNode, n.Name));
        Assert.Contains(r.Warnings, w => w.StartsWith("1 decal(s) aren't on a flat surface", StringComparison.Ordinal));
        Assert.Empty(Drawn(Export(World(entities), Detailed with { Decals = false }, Decal()).Gltf, "decals/sign"));
    }

    /// <summary>The poster on d1_trainstation_04's secret door (owner, 2027-01-01: "this wall is missing a decal").</summary>
    [Theory, InlineData("0 0 0", "30 230 1", 14f, 46f, 222f, 238f), InlineData("0 90 0", "-30 230 1", -38f, -22f, 214f, 246f)]
    public void DecalsGoWithTheDoorTheyAreOn(string angles, string at, float x0, float x1, float y0, float y1)
    {
        // The brush entity's only face is the floor again, 200 units along.
        var more = new Dictionary<int, (int, byte[])> { [BspLumpId.Models] = (0, Pack(0f, 0f, -16f, 110f, 64f, 128f, 0f, 0f, 0f, 0, 0, 1, 0f, 0f, 0f, 64f, 64f, 1f, 0f, 0f, 0f, 2, 0, 1)) };
        var entities = Worldspawn + $$"""
            { "classname" "func_tracktrain" "targetname" "secret_door" "model" "*1" "origin" "0 200 0" "angles" "{{angles}}" }
            { "classname" "infodecal" "texture" "decals/sign" "origin" "{{at}}" }
            """;
        var (gltf, r) = Export(World(entities, more: more), Detailed with { EntityNodes = true }, Decal());
        var drawn = Drawn(gltf, "decals/sign");
        Assert.NotEmpty(drawn);
        Assert.Equal((x0, x1, y0, y1), (MathF.Round(drawn.Min(v => v.P.X), 1), MathF.Round(drawn.Max(v => v.P.X), 1), MathF.Round(drawn.Min(v => v.P.Y), 1), MathF.Round(drawn.Max(v => v.P.Y), 1)));
        Assert.All(drawn, v => { Assert.Equal(0.25f, v.P.Z, 2); Near(Vector3.UnitZ, v.Normal); });
        var door = gltf.LogicalNodes.Single(n => n.Name.StartsWith("func_tracktrain secret_door", StringComparison.Ordinal));
        Assert.All(gltf.LogicalNodes.Where(n => n.Mesh?.Primitives.Any(p => p.Material.Name.StartsWith("decals/sign", StringComparison.Ordinal)) == true), n =>
        {
            var p = n;
            while (p is not null && p != door) p = p.VisualParent;
            Assert.NotNull(p);
        });
        Assert.DoesNotContain(r.Warnings, w => w.Contains("decal", StringComparison.Ordinal));
    }

    [Fact]
    public void NamedDecalsAreOnTheirEntity()
    {
        var entities = Worldspawn + """
            { "classname" "info_projecteddecal" "texture" "decals/sign" "origin" "30 30 0" "angles" "0 90 0" "targetname" "later" }
            { "classname" "info_projecteddecal" "texture" "decals/sign" "origin" "30 30 0" }
            """;
        var (gltf, _) = Export(World(entities), Detailed with { EntityNodes = true }, Decal());
        var node = gltf.LogicalNodes.Single(n => n.Name == "info_projecteddecal later #1");
        Assert.Contains(gltf.LogicalNodes, n => n.Mesh is not null && Under(n, node));
        // Both lie in the same place, the one with a name on a node that is turned.
        var drawn = Drawn(gltf, "decals/sign");
        Assert.Equal((14f, 46f, 22f, 38f), (MathF.Round(drawn.Min(v => v.P.X), 2), MathF.Round(drawn.Max(v => v.P.X), 2), MathF.Round(drawn.Min(v => v.P.Y), 2), MathF.Round(drawn.Max(v => v.P.Y), 2)));
        Assert.All(drawn, v => Assert.Equal(0.25f, v.P.Z, 3));

        static bool Under(SharpGLTF.Schema2.Node n, SharpGLTF.Schema2.Node of) { for (var p = n; p is not null; p = p.VisualParent) if (p == of) return true; return false; }
    }

    [Fact]
    public void OverlaysFollowTheirBasis()
    {
        // Rotated a quarter turn, u along +y; vbsp hides that axis in the points' unused z. Texinfo 1 names the decal.
        var overlay = Pack(7, (short)1, (ushort)(1 | 2 << 14), 0, new byte[63 * 4], 0f, 1f, 1f, 0f, -16f, -8f, 0f, -16f, 8f, 1f, 16f, 8f, 0f, 16f, -8f, 0f, 32f, 32f, 0f, 0f, 0f, 1f);
        Assert.Equal(352, overlay.Length);
        var more = new Dictionary<int, (int, byte[])>
        {
            [45] = (0, overlay),
            [BspLumpId.TexInfo] = (0, Cat([Pack(1f, 0f, 0f, 0f, 0f, 1f, 0f, 0f, 0.0625f, 0f, 0f, 0f, 0f, 0.0625f, 0f, 0f, 0, 0), Pack(new byte[68], 1)])),
            [BspLumpId.TexData] = (0, Pack(0.5f, 0.5f, 0.5f, 0, 64, 64, 64, 64, 0.5f, 0.5f, 0.5f, 1, 32, 16, 32, 16)),
            [BspLumpId.TexDataStringData] = (0, Encoding.ASCII.GetBytes("DEV/FLOOR\0decals/sign\0")), [BspLumpId.TexDataStringTable] = (0, Pack(0, 10)),
        };
        var bsp = World(Worldspawn, more: more);
        var o = Assert.Single(BspOverlay.Read(BspFile.Read(new MemoryStream(bsp))));
        Assert.Equal((2, 1), (o.RenderOrder, o.Faces.Length));
        Assert.Equal((Vector3.UnitY, -Vector3.UnitX), (o.BasisU, o.BasisV));
        var drawn = Drawn(Export(bsp, Detailed, Decal()).Gltf, "decals/sign");
        Assert.Equal((24f, 40f, 16f, 48f), (MathF.Round(drawn.Min(v => v.P.X), 2), MathF.Round(drawn.Max(v => v.P.X), 2), MathF.Round(drawn.Min(v => v.P.Y), 2), MathF.Round(drawn.Max(v => v.P.Y), 2)));
        Assert.All(drawn, v => { Assert.Equal((v.P.Y - 16) / 32, v.Uv.X, 3); Assert.Equal((v.P.X - 24) / 16, v.Uv.Y, 3); Assert.Equal(0.75f, v.P.Z, 3); Near(Vector3.UnitZ, v.Normal); });
    }

    [Theory]
    [InlineData(128, 128, 128)] [InlineData(0, 0, 0)] [InlineData(255, 255, 255)] [InlineData(60, 90, 100)] [InlineData(40, 128, 128)]
    public void ModulatingDecalsKeepTheirEffectOnGrey(byte r, byte g, byte b)
    {
        byte[] texel = [r, g, b, 255];
        GltfMaterials.Modulate(texel);
        float a = texel[3] / 255f;
        foreach (var (before, after) in new[] { (r, texel[0]), (g, texel[1]), (b, texel[2]) })
            Assert.Equal(before / 255f, 0.5f * (1 - a) + after / 255f * a, 0.011f); // 2 x texture x 0.5
    }

    [Fact]
    public void RopesSagLikeTheGameAndJoinTheirKeys()
    {
        Vector3 a = new(0, 0, 500), b = new(400, 0, 500);
        float Sag(float slack) => 500 - GltfExporter.Hang(a, b, slack, 5).Min(p => p.Z);
        Assert.True(Sag(200) > Sag(100) && Sag(100) > Sag(25), $"{Sag(25)} {Sag(100)} {Sag(200)}");
        Assert.InRange(Sag(200), 90, 140); // 100 units longer than the gap (200 - the game's 100): an arc about 122 deep
        Assert.InRange(Sag(25), 0, 30);
        var path = GltfExporter.Hang(a, b, 200, 5);
        Near(a, path[0]); Near(b, path[^1]);

        var entities = Worldspawn + """
            { "classname" "move_rope" "origin" "10 10 100" "NextKey" "end" "Slack" "120" "Width" "4" "RopeMaterial" "decals/sign.vmt" }
            { "classname" "keyframe_rope" "targetname" "end" "origin" "60 10 100" "RopeMaterial" "decals/sign.vmt" }
            """;
        var (gltf, _) = Export(World(entities), Detailed, Decal(more: ""));
        Assert.Equal("ropes", Assert.Single(gltf.LogicalNodes, n => n.Mesh?.Primitives.Any(p => p.Material.Name.StartsWith("decals/sign", StringComparison.Ordinal)) == true).Name);
        var tube = Drawn(gltf, "decals/sign");
        Assert.True(tube.Count == 4 * 4 * 4 * 6 && tube.Max(v => v.P.X) > 59 && tube.Min(v => v.P.Z) < 98);
        // Faces outward: away from the tube's middle, which has y = 10.
        Assert.All(tube.Chunk(3), t => Assert.True(t[0].Normal.Y * ((t[0].P.Y + t[1].P.Y + t[2].P.Y) / 3 - 10) >= -1e-3f));
    }

    [Fact]
    public void BlendedTerrainGetsItsSecondTexture()
    {
        var files = Decal();
        files["maps/world.bsp"] = BspDisplacementTests.DispBsp(20);
        files["materials/dev/dev_measuregeneric01.vmt"] = Encoding.ASCII.GetBytes("\"WorldVertexTransition\"\n{\n\"$basetexture\" \"decals/sign\"\n\"$basetexture2\" \"decals/sign\"\n}\n");
        var (gltf, _) = Export(files["maps/world.bsp"], Detailed, files);
        var layer = Drawn(gltf, "DEV/DEV_MEASUREGENERIC01 (layer 2)");
        Assert.Equal(32 * 3, layer.Count);
        Assert.Equal(1f, layer.Max(v => v.Colour.W), 2);
        // Post k has alpha 10k / 255 and sits k units up.
        Assert.All(layer.Where(v => v.P.Z < 23), v => Assert.Equal(MathF.Round(v.P.Z) * 10 / 255, v.Colour.W, 1.5f / 255 + 0.004f));
        Assert.All(gltf.LogicalMaterials.Where(m => m.Name.EndsWith("(layer 2)", StringComparison.Ordinal)), m => Assert.Equal(AlphaMode.BLEND, m.Alpha));
        Assert.Empty(Drawn(Export(files["maps/world.bsp"], Detailed with { TerrainLayers = false }, files).Gltf, "DEV/DEV_MEASUREGENERIC01 (layer 2)"));
    }

    // One LOD 0 mesh of four BGRA colours, as vrad writes for the synthetic quad.
    static byte[] Vhv(int checksum, params byte[] greys) => Pack(2, checksum, 4, 4, greys.Length, 1, new byte[16], 0, greys.Length, 512, new byte[16],
        new byte[512 - 68], greys.SelectMany(g => new[] { g, g, g, (byte)255 }).ToArray());

    [Fact]
    public void StaticPropsUseVradsVertexLight()
    {
        var bsp = WithStaticProps(Worldspawn, (new(10, 0, 50), default, 6), (new(200, 0, 50), default, 6));
        var options = Detailed with { MergeTriangles = 1000 };
        var files = Prop();
        files["sp_0.vhv"] = Vhv(0x1234, 0, 64, 128, 255);
        var (gltf, r) = Export(bsp, options, files);
        Assert.Equal(1, r.BakedProps);
        var drawn = Drawn(gltf, "synth/quad");
        // Corner order of SyntheticModel; decoded (2c)^2.2, then divided by the headroom of 4.
        float[] expected = [0, MathF.Pow(128 / 255f, 2.2f), MathF.Pow(256 / 255f, 2.2f), MathF.Pow(2, 2.2f)];
        for (var i = 0; i < 4; i++)
        {
            var at = SyntheticModel.Corners[i] + new Vector3(10, 0, 50);
            Assert.All(drawn.Where(v => Vector3.Distance(v.P, at) < 0.1f), v => Assert.Equal(MathF.Min(1, expected[i] / 4), v.Colour.X, 0.01f));
        }
        Assert.All(drawn.Where(v => v.P.X > 150), v => Assert.Equal(0.125f, v.Colour.X, 0.01f)); // no file: the ambient cube, 0.5 / 4
        files["sp_0.vhv"] = Vhv(1, 0, 64, 128, 255);
        var (other, r2) = Export(bsp, options, files);
        Assert.Equal(0, r2.BakedProps);
        Assert.Contains(r2.Warnings, w => w.Contains("another version of the model"));
        Assert.All(Drawn(other, "synth/quad"), v => Assert.Equal(0.125f, v.Colour.X, 0.01f));
    }

    /// <summary>Black Mesa: three bump directions per vertex, coarse (BGRA) and fine (BGR and an exponent); the fine file wins.</summary>
    [Fact]
    public void BlackMesasPropLightHasThreeDirections()
    {
        static byte[] File(int size, params byte[][] vertices) => Pack(2, 0x1234, 4, size, vertices.Length, 1, new byte[16], 0, vertices.Length, 512, new byte[16], new byte[512 - 68], Cat(vertices));
        var bsp = WithStaticProps(Worldspawn, (new(10, 0, 50), default, 6));
        var options = Detailed with { MergeTriangles = 1000 };
        byte[] coarse = [0, 0, 255, 0, 0, 0, 0, 0, 0, 0, 0, 0], fine = [0, 192, 0, 129, 0, 192, 0, 129, 0, 192, 0, 129, 0, 0, 0, 128];
        var files = Prop();
        files["sp_hdr_0.vhv"] = File(12, coarse, coarse, coarse, coarse);
        var model = SourceModel.Load(ModelTests.MountMemory(files), "models/synth/quad.mdl")!;
        var red = PropVertexLight.Read(files["sp_hdr_0.vhv"], model, out var problem)![(0, 0)];
        Assert.Null(problem);
        Assert.All(red, c => Assert.True(Vector3.Distance(c, new(MathF.Pow(2, 2.2f) / 3, 0, 0)) < 0.001f));
        var green = PropVertexLight.Read(File(16, fine, fine, fine, fine), model, out _)![(0, 0)];
        Assert.All(green, c => Assert.True(Vector3.Distance(c, new(0, 1.5f, 0)) < 0.001f)); // 192 / 256 x 2
        Assert.Equal(["sp_rgbe_7.vhv", "sp_hdr_7.vhv"], PropVertexLight.FileNames(7, true));
    }

    /// <summary>One texel per value: the alpha is what glows.</summary>
    static byte[] Striped(params byte[] alphas) => ManagedVtfTests.Vtf(2, 12, alphas.Length, 1, 1, (_, _) => [.. alphas.SelectMany(a => new byte[] { 40, 80, 120, a })]);

    [Theory]
    [InlineData("", new byte[] { 0, 255, 0, 255 }, true, false)] // half of it glows: a layer
    [InlineData("", new byte[] { 255, 255, 255, 255 }, true, true)] // a screen: all of it does
    [InlineData("", new byte[] { 0, 0, 0, 0 }, false, false)]
    [InlineData("\"$alphatest\" \"1\"", new byte[] { 0, 255, 0, 255 }, false, false)] // the alpha cuts holes
    [InlineData("\"$selfillummask\" \"mask\"", new byte[] { 255, 255, 255, 255 }, true, false)]
    public void GlowingPartsStayBright(string more, byte[] alphas, bool glows, bool all)
    {
        var bsp = WithStaticProps(Worldspawn, (new(10, 0, 50), default, 6));
        var files = Prop();
        files["materials/synth/quad.vmt"] = Encoding.ASCII.GetBytes($"\"VertexLitGeneric\"\n{{\n\"$basetexture\" \"screen\"\n\"$selfillum\" \"1\"\n{more}\n}}\n");
        files["materials/dev/dev_measuregeneric01.vmt"] = Encoding.ASCII.GetBytes(Encoding.ASCII.GetString(files["materials/synth/quad.vmt"]).Replace("VertexLit", "Lightmapped"));
        files["materials/screen.vtf"] = Striped(alphas);
        files["materials/mask.vtf"] = ManagedVtfTests.Vtf(2, 12, 1, 1, 1, (_, _) => [128, 128, 128, 255]);
        var (gltf, _) = Export(bsp, Detailed with { MergeTriangles = 1000 }, files);
        var lit = Drawn(gltf, "synth/quad (baked)");
        var glow = Drawn(gltf, "synth/quad (glow)");
        Assert.Equal(glows && !all ? lit.Count : 0, glow.Count);
        Assert.All(glow, v => Assert.Equal(0.25f, v.Colour.X, 0.01f)); // full brightness, headroom 4
        Assert.All(lit, v => Assert.Equal(all ? 0.25f : 0.125f, v.Colour.X, 0.01f));
        Assert.Equal(glows, Drawn(gltf, "DEV/DEV_MEASUREGENERIC01 (glow)").Count > 0); // the world's own surfaces too
        Assert.All(gltf.LogicalMaterials.Where(m => m.Name.EndsWith("(glow)", StringComparison.Ordinal)), m => Assert.Equal(AlphaMode.BLEND, m.Alpha));
    }

    [Theory]
    [InlineData("\"Water\" { \"$fogenable\" \"1\" \"$fogcolor\" \"{85 170 0}\" \"$fogend\" \"196\" }", 0.1f, 0.38f, 0.9f)] // Black Mesa's slime
    [InlineData("\"Water\" { }", 0.15f, 0.25f, 0.7f)]
    [InlineData("\"lightmappedreflective\" { \"$translucent\" \"1\" \"$reflectamount\" \".08\" }", 0.5f, 0.5f, 0.08f)]
    [InlineData("\"UnlitTwoTexture\" { \"$basetexture\" \"screen\" \"$texture2\" \"mask\" \"$additive\" \"1\" }", 1, 1, 1)]
    public void SpecialSurfacesKeepTheirLook(string vmt, float red, float green, float alpha)
    {
        using var fs = ModelTests.MountMemory(new Dictionary<string, byte[]>
        {
            ["materials/special.vmt"] = Encoding.ASCII.GetBytes(vmt), ["materials/screen.vtf"] = Striped(255, 255), ["materials/mask.vtf"] = ManagedVtfTests.Vtf(2, 12, 1, 1, 1, (_, _) => [128, 128, 128, 255]),
        });
        var mat = new GltfMaterials(fs, new()).GetBaked("special")!;
        var colour = (Vector4)mat.GetChannel(SharpGLTF.Materials.KnownChannel.BaseColor)!.Parameters[SharpGLTF.Materials.KnownProperty.RGBA];
        Assert.True(Vector2.Distance(new(red, green), new(colour.X, colour.Y)) < 0.02f, colour.ToString());
        Assert.Equal(alpha, colour.W, 0.02f);
        Assert.Equal(SharpGLTF.Materials.AlphaMode.BLEND, mat.AlphaMode);
    }

    /// <summary>INFRA's clothes come with place holders for colours, pure red first, which its code replaces for each person.</summary>
    [Theory]
    [InlineData("\"$morecolormasks\" \"1\"", 1)]
    [InlineData("\"Proxies\" { \"Person\" { } }", 1)]
    [InlineData("\"$phong\" \"1\"", 0)]
    public void PlaceHolderColoursOfClothesAreNotShown(string more, float green)
    {
        using var fs = ModelTests.MountMemory(new Dictionary<string, byte[]>
        {
            ["materials/shirt.vmt"] = Encoding.ASCII.GetBytes("\"VertexLitGeneric\" { \"$basetexture\" \"screen\" \"$color\" \"{255 0 0}\" " + more + " }"), ["materials/screen.vtf"] = Striped(255, 255),
        });
        var colour = (Vector4)new GltfMaterials(fs, new()).GetBaked("shirt")!.GetChannel(SharpGLTF.Materials.KnownChannel.BaseColor)!.Parameters[SharpGLTF.Materials.KnownProperty.RGBA];
        Assert.Equal(new Vector4(1, green, green, 1), colour);
    }

    [Theory]
    [InlineData("center 0 0 scale 0.25 0.125 rotate 0 translate 0.5 0.25", 1, 1, 0.75f, 0.375f)] // INFRA's office_sign_skin18
    [InlineData("center 1 1 scale 2 2 rotate 0 translate .50 0", 0, 1, -0.5f, 1)]               // Black Mesa's cinderblock1_stripes_2k
    [InlineData("center .5 .5 scale 1 1 rotate 90 translate 0 0", 1, 0.5f, 0.5f, 1)]
    [InlineData("SCALE 2 3", 1, 1, 2, 3)]
    public void TextureTransformsAreRead(string text, float u, float v, float toU, float toV) =>
        Assert.True(Vector2.Distance(new(toU, toV), Vector2.Transform(new(u, v), GltfMaterials.ParseTransform(text)!.Value)) < 1e-5f);

    /// <summary>One name plate out of a sheet of many, on a prop.</summary>
    [Fact]
    public void APropShowsOnlyItsPartOfASheet()
    {
        List<Vector2> Uvs(string more)
        {
            var files = new Dictionary<string, byte[]>(SyntheticModel.Files("models/synth/quad"))
            {
                ["materials/synth/quad.vmt"] = Encoding.ASCII.GetBytes("VertexLitGeneric { $basetexture screen " + more + " }"), ["materials/screen.vtf"] = Striped(255, 255),
            };
            using var fs = ModelTests.MountMemory(files);
            var path = Path.Combine(Path.GetTempPath(), $"rst-{Guid.NewGuid():N}.glb");
            try
            {
                var exporter = new GltfExporter(fs, new());
                Assert.True(exporter.AddModel("models/synth/quad.mdl"));
                exporter.Save(path);
                return [.. SharpGLTF.Schema2.ModelRoot.Load(path).LogicalMeshes[0].Primitives[0].GetVertexAccessor("TEXCOORD_0").AsVector2Array()];
            }
            finally { File.Delete(path); }
        }
        var (whole, part) = (Uvs(""), Uvs("$basetexturetransform \"center 0 0 scale 0.25 0.125 rotate 0 translate 0.5 0.25\""));
        Assert.Equal(whole.Count, part.Count);
        foreach (var uv in whole) Assert.Contains(part, p => Vector2.Distance(p, uv * new Vector2(0.25f, 0.125f) + new Vector2(0.5f, 0.25f)) < 1e-5f);
    }

    /// <summary>A .phy of tetrahedra: IVP stores meters with Source (x, y, z) as (x, -z, y).</summary>
    internal static byte[] Phy(int solids, bool flip, params Vector3[] corners)
    {
        var points = Cat(corners.SelectMany(c => new[] { c, c + new Vector3(8, 0, 0), c + new Vector3(0, 8, 0), c + new Vector3(0, 0, 8) }).Select(p => Pack(p.X * 0.0254f, -p.Z * 0.0254f, p.Y * 0.0254f, 0f)));
        int n = corners.Length, ledgeSize = 16 + 4 * 16;
        int nodes = 2 * n - 1, tree = 48 + points.Length + n * ledgeSize;
        var ledges = Cat(Enumerable.Range(0, n).Select(i => Cat([Pack(-points.Length + 64 * i - ledgeSize * i, 0, 0, (short)4, (short)0),
            .. new[] { (0, 2, 1), (0, 1, 3), (0, 3, 2), (1, 2, 3) }.Select(t => flip ? (t.Item1, t.Item3, t.Item2) : t).Select(t => Pack(0, (ushort)t.Item1, (short)0, (ushort)t.Item2, (short)0, (ushort)t.Item3, (short)0))])));
        // A chain: inner node, its left leaf right behind it, then the next inner node on the right.
        var tail = new List<byte[]>();
        for (var i = 0; i < nodes; i++)
        {
            var leaf = i % 2 == 1 || i == nodes - 1;
            var ledge = i == nodes - 1 ? n - 1 : i / 2;
            tail.Add(leaf ? Pack(0, 48 + points.Length + ledge * ledgeSize - (tree + 28 * i), new byte[20]) : Pack(56, 0, new byte[20]));
        }
        var surface = Cat([Pack(new byte[28], 0, tree, 0, 0, 0x53505649), points, ledges, Cat(tail)]);
        return Cat([Pack(16, 0, solids, 0x1234, surface.Length + 28, 0x59485056, (short)0x100, (short)0, surface.Length, new byte[16]), surface]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PhyPiecesComeOutInSourceSpaceFacingOut(bool flip)
    {
        Vector3[] corners = [new(0, 0, 0), new(0, 10, 12), new(-5, 3, 2)];
        var phy = PhyFile.Load(Phy(1, flip, corners));
        Assert.Equal(3, phy.Hulls.Count);
        for (var i = 0; i < 3; i++)
        {
            var hull = phy.Hulls.Single(h => h.Any(p => Vector3.Distance(p, corners[i]) < 1e-3f));
            var middle = corners[i] + new Vector3(2);
            Assert.Equal(12, hull.Length);
            Assert.Equal(4, hull.Select(p => (MathF.Round(p.X), MathF.Round(p.Y), MathF.Round(p.Z))).Distinct().Count());
            Assert.All(hull.Chunk(3), t => Assert.True(Vector3.Dot(Normal(t), t[0] - middle) > 0));
        }
    }

    [Fact]
    public void PropsCollideAsTheirPhyPieces()
    {
        var bsp = WithStaticProps(Worldspawn, (new(300, 200, 40), new(0, 90, 0), 6));
        var options = new GltfExportOptions { Lighting = BakedLighting.VertexColors, Collision = true };
        List<Vector3[]> Collide(byte[] phy, out GltfExportResult r)
        {
            var files = Prop(); files["models/synth/quad.phy"] = phy;
            (var gltf, r) = Export(bsp, options, files);
            return Triangles(gltf.LogicalNodes.Single(n => n.Name == "collision quad"));
        }
        var hulls = Collide(Phy(1, false, new(0, 0, 0), new(0, 2, 10)), out var r);
        Assert.Equal(8, hulls.Count);
        Assert.Contains(hulls.SelectMany(t => t), p => Vector3.Distance(p, new(298, 200, 50)) < 0.01f); // (0, 2, 10) turned 90 degrees
        Assert.DoesNotContain(r.Warnings, w => w.Contains(".phy"));
        // Jointed, damaged or misplaced pieces: the visible quad.
        Assert.Equal(2, Collide(Phy(2, false, new Vector3(0, 0, 0)), out _).Count);
        Assert.Equal(2, Collide([.. Phy(1, false, new Vector3(0, 0, 0)).Take(150)], out r).Count);
        Assert.Contains(r.Warnings, w => w.Contains("quad.phy"));
        Assert.Equal(2, Collide(Phy(1, false, new Vector3(0, 0, 900)), out r).Count);
        Assert.Contains(r.Warnings, w => w.Contains("outside the model"));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void DroppedModelsKeepSeeThroughPartsApart(int bones)
    {
        var files = new Dictionary<string, byte[]>(SyntheticModel.Files("models/synth/quad", bones)) { ["materials/synth/quad.vmt"] = Encoding.ASCII.GetBytes("\"VertexLitGeneric\"\n{\n\"$alphatest\" \"1\"\n}\n") };
        using var fs = ModelTests.MountMemory(files);
        var path = Path.Combine(Path.GetTempPath(), $"rst-{Guid.NewGuid():N}.glb");
        try
        {
            var exporter = new GltfExporter(fs, new GltfExportOptions { SplitTransparent = true, Flexes = bones > 1 });
            Assert.True(exporter.AddModel("models/synth/quad.mdl"));
            exporter.Save(path);
            var node = Assert.Single(ModelRoot.Load(path).LogicalNodes, n => n.Mesh is not null);
            Assert.StartsWith(GltfMaterials.CutoutNode, node.Name);
            Assert.Equal(bones > 1, node.Skin is not null);
        }
        finally { File.Delete(path); }
    }

    // ---- installed games (return early when missing) ----

    [Theory]
    [InlineData("Half-Life 2/hl2", "hl2", "maps/d1_canals_01.bsp")]
    [InlineData("Portal 2/portal2", "portal2", "maps/sp_a2_laser_intro.bsp")]
    [InlineData("infra/infra", "infra", "maps/infra_c1_m1_office.bsp")]
    [InlineData("Black Mesa/bms", "bms", "maps/bm_c0a0a.bsp")]
    public void InstalledMapsReadOverlaysPropLightAndPhy(string gameDir, string key, string map)
    {
        using var fs = BspGeometryTests.Mount(gameDir, key);
        if (fs is null || BspFile.Load(fs, map) is not { } bsp) return;
        using var pak = BspPakfileProvider.MountMap(fs, map);
        var g = BspGeometry.Read(bsp);
        var overlays = BspOverlay.Read(bsp);
        Assert.All(overlays.SelectMany(o => o.Faces.Select(f => (o, f))), x => Assert.True(Vector3.Dot(g.Planes[g.Faces[x.f].PlaneNum].Normal, x.o.Normal) > 0));
        if (StaticPropLump.Read(bsp) is not { } lump) return;
        byte[]? Bytes(string path) { using var s = fs.Open(path); if (s is null) return null; var ms = new MemoryStream(); s.CopyTo(ms); return ms.ToArray(); }
        int lit = 0, unlit = 0, hulls = 0, jointed = 0;
        var problems = new List<string>();
        // INFRA lists some models twice, in different case.
        var models = lump.Models.Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(m => m, m => SourceModel.Load(fs, m), StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < lump.Props.Length; i++)
        {
            if (models[lump.ModelName(lump.Props[i])] is not { HasGeometry: true } model || PropVertexLight.FileNames(i, true).Concat(PropVertexLight.FileNames(i, false)).Select(Bytes).FirstOrDefault(b => b is not null) is not { } vhv) continue;
            if (PropVertexLight.Read(vhv, model, out var problem) is not null) lit++;
            else { unlit++; problems.Add($"{lump.ModelName(lump.Props[i])}: {problem}"); }
        }
        foreach (var (name, model) in models)
        {
            if (model is not { HasGeometry: true } || Bytes(Path.ChangeExtension(name, ".phy")) is not { } data) continue;
            try
            {
                var phy = PhyFile.Load(data, name);
                if (phy.SolidCount != 1) { jointed++; continue; }
                var points = model.BuildGeometry().SelectMany(b => b.Vertices).Select(v => v.Position).ToList();
                Vector3 min = points.Aggregate(Vector3.Min), max = points.Aggregate(Vector3.Max), slack = new(MathF.Max(8, (max - min).Length() / 4));
                if (phy.Hulls.SelectMany(h => h).All(p => Vector3.Clamp(p, min - slack, max + slack) == p)) hulls++;
                else problems.Add($"{name}: pieces outside the model");
            }
            catch (InvalidDataException e) { problems.Add(e.Message); }
        }
        output.WriteLine($"{map}: {overlays.Count} overlays, vertex light {lit} read / {unlit} not, .phy {hulls} read / {jointed} jointed");
        foreach (var p in problems.Distinct().Take(20)) output.WriteLine($"  {p}");
        Assert.True(lit >= unlit * 9, "most vertex light should fit its model");
        Assert.True(hulls > 0 && hulls >= problems.Count(p => p.Contains("pieces") || p.Contains("phy")) * 9, "most .phy files should read");
    }
}
