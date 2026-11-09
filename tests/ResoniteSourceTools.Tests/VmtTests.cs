using SourceFormats;
using SourceFormats.Materials;
using SourceFs;

/// <summary>VMT parsing (patch, fallbacks, conditions) and texture resolution; installed-game cases return early when missing.</summary>
public class VmtTests
{
    static readonly string Common = Environment.GetEnvironmentVariable("SOURCE_GAMES_DIR")
        ?? (OperatingSystem.IsWindows() ? @"E:\SteamLibrary\steamapps\common" : "/mnt/steamdrive/SteamLibrary/steamapps/common");

    static MountedFileSystem? Mount(string gameDir, string key)
    {
        var gi = Path.Combine(Common, gameDir, "gameinfo.txt");
        if (!File.Exists(gi)) return null;
        var info = GameInfo.Load(gi);
        return SearchPathResolver.Mount(info, Path.GetDirectoryName(info.GameInfoDirectory)!, GameProfiles.ByKey(key));
    }

    static VmtMaterial Parse(string text, MaterialOptions? options = null, Dictionary<string, string>? files = null) =>
        Vmt.Parse(text, p => files?.GetValueOrDefault(p), options);

    [Fact]
    public void TokenizesLikeEngineKeyValues()
    {
        // Engine KeyValues only knows `//` comments: `/* */` becomes key/value pairs (HL2 headcrabsheet.vmt, Portal 2
        // ball_catcher_sheet.vmt, INFRA minitrack.vmt), so what follows still parses. Backslashes are not escapes.
        var m = Parse("""
            VertexLitGeneric // comment
            {
            $baseTexture "models\props/Ball_Catcher_sheet"
            /*
            $bumpmap "models\props\Ball_Catcher_sheet_normal"
            $phong 1
            */
            "$color" [1 0.5 0]
            $alpha .5 [$X360]
            $nocull 1 [!$X360]
            "$model" "1"
            }
            """);
        Assert.Equal("VertexLitGeneric", m.Shader);
        Assert.Equal(@"models\props/Ball_Catcher_sheet", m["$basetexture"]);
        Assert.Null(m["$bumpmap"]); // swallowed as the value of key "/*"
        Assert.Equal("[1 0.5 0]", m["$color"]);
        Assert.Null(m["$alpha"]);
        Assert.Equal("1", m["$nocull"]);
        Assert.True(m.GetBool("$model"));
        Assert.Empty(m.Warnings);
    }

    [Fact]
    public void UnclosedBlockIsTolerated()
    {
        // HL2 tank_glass001_dx60.vmt is missing its final brace.
        var m = Parse("UnlitTwoTexture { $basetexture dev/water Proxies { AnimatedTexture { animatedtexturevar $basetexture } }");
        Assert.Equal("dev/water", m["$basetexture"]);
        Assert.NotNull(m.Block("proxies"));
        Assert.Contains(m.Warnings, w => w.Contains("end of file"));
    }

    [Fact]
    public void PicksDx9AndHdrFallbacks()
    {
        const string vmt = """
            "LightmappedGeneric"
            {
                "$basetexture" "Tile/tilefloor001b"
                "$envmap" "env_cubemap"
                "LightmappedGeneric_DX9" { "$envmaptint" "[ .1 .1 .1 ]" "$fresnelreflection" ".25" }
                "LightmappedGeneric_HDR_DX9" { "$envmaptint" "[ .05 .05 .05 ]" }
                "LightmappedGeneric_DX8" { "$envmap" "" "$basetexture" "Tile/dx8" }
                "LightmappedGeneric_NoBump_DX8" { "$envmap" "" }
                "Water_DX9" { "$basetexture" "wrong/shader" }
                "Proxies" { }
            }
            """;
        var hdr = Parse(vmt);
        Assert.Equal(["LightmappedGeneric_DX9", "LightmappedGeneric_HDR_DX9"], hdr.AppliedBlocks);
        Assert.Equal("[ .05 .05 .05 ]", hdr["$envmaptint"]);
        Assert.Equal("env_cubemap", hdr["$envmap"]);
        Assert.Equal("Tile/tilefloor001b", hdr["$basetexture"]);
        Assert.Contains("Water_DX9", hdr.SkippedBlocks);
        Assert.Single(hdr.Blocks, b => b.Key == "Proxies");

        var ldr = Parse(vmt, new MaterialOptions { Hdr = false });
        Assert.Equal(["LightmappedGeneric_DX9"], ldr.AppliedBlocks);
        Assert.Equal("[ .1 .1 .1 ]", ldr["$envmaptint"]);

        var dx8 = Parse(vmt, new MaterialOptions { DxLevel = 80 });
        Assert.Equal(["LightmappedGeneric_DX8"], dx8.AppliedBlocks);
        Assert.Null(dx8["$envmap"]); // "" unsets
        Assert.Equal("Tile/dx8", dx8["$basetexture"]);
    }

    [Fact]
    public void EvaluatesConditionalBlocksAndParameters()
    {
        // Seen in Portal 2 (GPU>=1, hdr, gameconsole?), HL2 (>=dx90_20b, 360?, srgb?) and P2CE (lowfill?).
        const string vmt = """
            Water
            {
                $basetexture liquids/toxicslime_color
                "<dx90" { $basetexture old/dx8 }
                ">=dx90_20b" { $bumpframe 1 }
                "<dx90_20b" { $bumpframe 2 }
                "GPU>=1" { $forceexpensive 1 }
                "GPU<1" { $forceexpensive 0 $cheap 1 }
                hdr { $fogcolor "{ 58 35 20 }" }
                ldr { $fogcolor "{ 1 1 1 }" }
                "!gameconsole?$reflecttexture" _rt_WaterReflection
                "gameconsole?$envmap" nature/console_envmap
                "360?$detail" detail/console
                "srgb?$alpha" .5
                "!srgb?$alpha" .25
                "gpu<2?$lowquality" 1
                "lowfill?$overbrightfactor" 2
                "nosuchcond?$x" 1
            }
            """;
        var m = Parse(vmt);
        Assert.Equal([">=dx90_20b", "GPU>=1", "hdr"], m.AppliedBlocks); // file order
        Assert.Equal("liquids/toxicslime_color", m["$basetexture"]);
        Assert.Equal("1", m["$bumpframe"]);
        Assert.Equal("1", m["$forceexpensive"]);
        Assert.Null(m["$cheap"]);
        Assert.Equal("{ 58 35 20 }", m["$fogcolor"]);
        Assert.Equal("_rt_WaterReflection", m["$reflecttexture"]);
        Assert.Null(m["$envmap"]);
        Assert.Null(m["$detail"]);
        Assert.Equal(".5", m["$alpha"]);
        Assert.Null(m["$lowquality"]);
        Assert.Null(m["$overbrightfactor"]);
        Assert.Contains(m.Warnings, w => w.Contains("nosuchcond"));

        var low = Parse(vmt, new MaterialOptions { GpuLevel = 0, DxLevel = 81, Hdr = false });
        Assert.Equal("old/dx8", low["$basetexture"]);
        Assert.Equal("1", low["$cheap"]);
        Assert.Equal("1", low["$lowquality"]);
        Assert.Equal("{ 1 1 1 }", low["$fogcolor"]);
    }

    [Fact]
    public void PatchInsertsAndReplaces()
    {
        var files = new Dictionary<string, string>
        {
            ["materials/brick/brickwall034b.vmt"] = """
                "LightmappedGeneric"
                {
                    "$basetexture" "Brick/brickwall034b"
                    "$detail" "detail\noise_detail_01"
                    "LightmappedGeneric_DX9" { "$envmap" "env_cubemap" "$envmaptint" "[ .6 .6 .6]" }
                }
                """,
            ["materials/models/shared.vmt"] = """
                patch { include "materials/brick/brickwall034b.vmt" insert { $surfaceprop metal } }
                """,
            ["materials/loop_a.vmt"] = "patch { include materials/loop_b.vmt }",
            ["materials/loop_b.vmt"] = "patch { include materials\\loop_a.vmt }",
        };
        // vbsp's cubemap patch: `replace` reaches into the fallback block (HL2 d1_trainstation_01 pakfile).
        var cube = Parse("""
            "patch"
            {
                "include" "materials/BRICK/BRICKWALL034B.vmt"
                "replace" { "LightmappedGeneric_DX9" { "$envmap" "maps/d1_trainstation_01/c-7104_-1440_736" } "$nosuchparam" 1 }
            }
            """, files: files);
        Assert.Equal("LightmappedGeneric", cube.Shader);
        Assert.Equal(["materials/brick/brickwall034b.vmt"], cube.Includes);
        Assert.Equal("maps/d1_trainstation_01/c-7104_-1440_736", cube["$envmap"]);
        Assert.Null(cube["$nosuchparam"]); // replace never adds

        // Patch of a patch (Portal 2/L4D2), insert adds and overrides, "" unsets.
        var chain = Parse("""
            patch { include materials/models/shared.vmt insert { $basetexture models/new $detail "" $phong 1 } }
            """, files: files);
        Assert.Equal(["materials/models/shared.vmt", "materials/brick/brickwall034b.vmt"], chain.Includes);
        Assert.Equal("models/new", chain["$basetexture"]);
        Assert.Equal("metal", chain["$surfaceprop"]);
        Assert.Equal("1", chain["$phong"]);
        Assert.Null(chain["$detail"]);

        Assert.Throws<InvalidDataException>(() => Parse(files["materials/loop_a.vmt"], files: files));
        Assert.Throws<InvalidDataException>(() => Parse("patch { include materials/missing.vmt }", files: files));
    }

    [Fact]
    public void NormalizesMaterialAndTexturePaths()
    {
        Assert.Equal("materials/brick/brickwall034b.vmt", Vmt.MaterialPath(@"materials\BRICK\BRICKWALL034B.vmt"));
        Assert.Equal("materials/brick/brickwall034b.vmt", Vmt.MaterialPath("Brick/brickwall034b"));
        Assert.Equal("materials/models/props/ball_catcher_sheet.vtf", Vmt.TexturePath(@"models\props/Ball_Catcher_sheet"));
        Assert.Equal("materials/maps/x/c0_0_0.hdr.vtf", Vmt.TexturePath("maps/x/c0_0_0.vtf", hdr: true));
    }

    // Every VMT a game can see parses; the only failures are patches whose include the game doesn't ship, and almost every
    // $basetexture resolves (the rest name textures the game doesn't ship either, e.g. Portal 2's TF2 store icons).
    [Theory]
    [InlineData("Half-Life 2/hl2", "hl2", 0.99)]
    [InlineData("Portal 2/portal2", "portal2", 0.99)]
    [InlineData("Portal 2 Community Edition/p2ce", "p2ce", 0.98)]
    [InlineData("infra/infra", "infra", 0.98)]
    public void AllMaterialsParseAndResolve(string gameDir, string key, double minResolved)
    {
        using var fs = Mount(gameDir, key);
        if (fs is null) return;
        var loader = new MaterialLoader(fs);
        var failures = new List<string>();
        int withBase = 0, resolved = 0, patches = 0;
        foreach (var path in fs.Enumerate("materials", "vmt"))
        {
            VmtMaterial m;
            try { m = Vmt.Parse(loader.ReadText(path)!, loader.ReadText, loader.Options); }
            catch (InvalidDataException e) { failures.Add($"{path}: {e.Message}"); continue; }
            if (m.Includes.Count > 0) patches++;
            Assert.DoesNotContain(m.Warnings, w => w.StartsWith("unknown condition"));
            if (m["$basetexture"] is not { } bt || bt.StartsWith("_rt_")) continue;
            withBase++;
            if (loader.Resolve("$basetexture", bt).Resolution == TextureResolution.File) resolved++;
        }
        Assert.All(failures, f => Assert.Contains("include not found", f));
        Assert.True(failures.Count <= 2, string.Join("\n", failures));
        Assert.True(resolved >= withBase * minResolved, $"{resolved}/{withBase} $basetexture resolved");
        if (key != "hl2") Assert.True(patches > 40, $"{patches} patch materials");
    }

    // One material per game, resolved through the mounted filesystem down to a decoded texture.
    [Theory]
    [InlineData("Half-Life 2/hl2", "hl2", "tile/tilefloor001b", "LightmappedGeneric", null, "LightmappedGeneric_HDR_DX9", "$bumpmap", 1)]
    [InlineData("Portal 2/portal2", "portal2", "models/props_map_editor/arm_64x64", "VertexLitGeneric",
        "materials/models/props_map_editor/item_lighting_common.vmt", null, "$lightwarptexture", 5)]
    [InlineData("Portal 2/portal2", "portal2", "nature/toxicslime_coop_catapult_catch", "Water", null, "GPU>=1", "$flowmap", 5)]
    [InlineData("Portal 2 Community Edition/p2ce", "p2ce", "grass/hr_grass/4wb_grass_a", "Lightmapped_4WayBlend", null, null, "$basetexture4", 6)]
    [InlineData("infra/infra", "infra", "models/props_winter/pine_003_trunk", "VertexLitGeneric",
        "materials/models/props_foliage/tree_sway.vmt", null, "$basetexture", 2)]
    public void ResolvesSampleMaterial(string gameDir, string key, string name, string shader, string? include, string? applied,
        string textureParam, int vtfMinor)
    {
        using var fs = Mount(gameDir, key);
        if (fs is null) return;
        var loader = new MaterialLoader(fs);
        var m = loader.Load(name)!;
        Assert.Equal(shader, m.Shader);
        if (include is not null) Assert.Contains(include, m.Includes);
        if (applied is not null) Assert.Contains(applied, m.AppliedBlocks);
        var textures = loader.ResolveTextures(m);
        Assert.Contains(textures, t => t.Parameter == "$basetexture" && t.Resolution == TextureResolution.File);
        var tex = Assert.Single(textures, t => t.Parameter == textureParam);
        Assert.Equal(TextureResolution.File, tex.Resolution);
        using var vtf = loader.OpenTexture(tex)!;
        Assert.Equal(vtfMinor, vtf.MinorVersion);
        Assert.Equal(vtf.Width * vtf.Height * 4, vtf.DecodeRgba8().Length);
    }

    [Fact]
    public void Hl2CubemapPatchResolvesToPakfileHdrCubemap()
    {
        using var fs = Mount("Half-Life 2/hl2", "hl2");
        if (fs is null) return;
        using var map = BspPakfileProvider.MountMap(fs, "maps/d1_trainstation_01.bsp");
        var loader = new MaterialLoader(fs);
        var m = loader.Load("maps/d1_trainstation_01/brick/brickwall034b_-7104_-1440_736")!;
        Assert.Equal(["materials/brick/brickwall034b.vmt"], m.Includes);
        var env = loader.Resolve("$envmap", m["$envmap"]!);
        Assert.Equal("materials/maps/d1_trainstation_01/c-7104_-1440_736.hdr.vtf", env.Path);
        using (var vtf = loader.OpenTexture(env)!) Assert.True(vtf.IsCubemap && vtf.IsHdr);

        var ldr = new MaterialLoader(fs, new MaterialOptions { Hdr = false }).Resolve("$envmap", m["$envmap"]!);
        Assert.Equal("materials/maps/d1_trainstation_01/c-7104_-1440_736.vtf", ldr.Path);
        // Without the map mounted the base material's env_cubemap is all that's left.
        map!.Dispose();
        Assert.Null(loader.Load("maps/d1_trainstation_01/brick/brickwall034b_-7104_-1440_736"));
        Assert.Equal(TextureResolution.EnvCubemap, loader.Resolve("$envmap", loader.Load("brick/brickwall034b")!["$envmap"]!).Resolution);
    }
}
