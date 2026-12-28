using System.Numerics;
using SharpGLTF.Schema2;
using SourceFormats;
using SourceFormats.Models;
using SourceGltf;
using SourceFormats.Textures;
using SourceFs;

/// <summary>Source Filmmaker (app 1840) mounts and per-file formats; every case returns early when SFM isn't installed.</summary>
/// <remarks>Assets only: DMX sessions/animation sets under elements/ are out of scope here.</remarks>
public class SfmTests
{
    static readonly string Common = Environment.GetEnvironmentVariable("SOURCE_GAMES_DIR")
        ?? (OperatingSystem.IsWindows() ? @"E:\SteamLibrary\steamapps\common" : "/mnt/steamdrive/SteamLibrary/steamapps/common");

    // sfm.exe sits in SourceFilmmaker/game; search paths are relative to it.
    static readonly string Game = Path.Combine(Common, "SourceFilmmaker", "game");

    static GameInfo? Load(string mod)
    {
        var gi = Path.Combine(Game, mod, "gameinfo.txt");
        return File.Exists(gi) ? GameInfo.Load(gi) : null;
    }

    static MountedFileSystem? MountUsermod() =>
        Load("usermod") is { } info ? SearchPathResolver.Mount(info, Game, GameProfiles.Detect(info)) : null;

    // Every shipped SFM gameinfo says SteamAppId 1840, so the AppId wins over titles like "Left 4 Dead 2" (left4dead2_movies).
    [Theory]
    [InlineData("usermod", "Source Filmmaker [Beta]")]
    [InlineData("tf", "Team Fortress 2")]
    [InlineData("tf_movies", "Team Fortress Source")]
    [InlineData("hl2", "HALF-LIFE 2")]
    [InlineData("left4dead2_movies", "Left 4 Dead 2")]
    public void EveryGameInfoDetectsSfmByAppId(string mod, string title)
    {
        if (Load(mod) is not { } info) return;
        Assert.Equal((1840, title), (info.SteamAppId, info.Game));
        var p = GameProfiles.Detect(info);
        Assert.Equal(("sfm", ProfileMatch.SteamAppId, GameInfoDialect.Modern, EngineBranch.Portal2), (p.Key, p.MatchedBy, p.Dialect, p.Branch));
        Assert.Equal(ImplicitMounts.None, p.Implicit);
    }

    // usermod lists |gameinfo_path|., tf_movies, tf, left4dead2_movies, hl2, workshop; workshop isn't created until workshop content
    // is downloaded, and no SFM dir ships a pakNN_dir.vpk, so the mount is five loose dirs in listed order.
    [Fact]
    public void UsermodMountsListedLooseDirsInOrder()
    {
        using var fs = MountUsermod();
        if (fs is null) return;
        var dirs = fs.Mounts.Select(m => Path.GetFileName(m.Provider.Name.TrimEnd('/', '\\'))).ToList();
        var expected = new List<string> { "usermod", "tf_movies", "tf", "left4dead2_movies", "hl2" };
        if (Directory.Exists(Path.Combine(Game, "workshop"))) expected.Add("workshop");
        Assert.Equal(expected, dirs);
        Assert.All(fs.Mounts, m => Assert.IsType<LooseDirectoryProvider>(m.Provider));
        Assert.EndsWith("tf", fs.Find("maps/ctf_2fort.bsp")!.Provider.Name.TrimEnd('/', '\\'));
        Assert.EndsWith("tf_movies", fs.Find("maps/stage.bsp")!.Provider.Name.TrimEnd('/', '\\'));
        Assert.EndsWith("hl2", fs.Find("models/props_c17/oildrum001.mdl")!.Provider.Name.TrimEnd('/', '\\'));
    }

    // tf/gameinfo.txt mixes Modern dirs with |all_source_engine_paths|hl2; the profile keeps it Modern (the heuristic said Sdk2013).
    [Fact]
    public void TfGameInfoResolvesAllSourceEnginePathsAgainstGameDir()
    {
        if (Load("tf") is not { } info) return;
        Assert.Equal(GameInfoDialect.Sdk2013, GameProfiles.GuessDialect(info));
        using var fs = SearchPathResolver.Mount(info, Game, GameProfiles.Detect(info));
        Assert.Equal(["tf", "hl2"], fs.Mounts.Select(m => Path.GetFileName(m.Provider.Name.TrimEnd('/', '\\'))));
    }

    // Steam discovery: appmanifest_1840.acf installdir "SourceFilmmaker", content in game/usermod.
    [Fact]
    public void SteamAppMountFindsUsermod()
    {
        var steamRoot = Environment.GetEnvironmentVariable("STEAM_ROOT") ?? SteamLibrary.DefaultSteamRoot();
        if (steamRoot is null || SteamLibrary.FindApp(steamRoot, 1840) is null) return;
        using var fs = new MountedFileSystem();
        var r = GameMounter.MountApp(fs, steamRoot, 1840);
        Assert.Equal(("usermod", MountStatus.Mounted), (r.Name, r.Status));
        Assert.Equal(5 + (Directory.Exists(Path.Combine(Game, "workshop")) ? 1 : 0), r.SearchPaths);
        Assert.NotNull(fs.Find("models/player/heavy.mdl"));
    }

    // SFM recompiled most TF2 maps to v21 (standard lump_t) but kept their TF2 sprp versions; a few stay v20.
    [Theory]
    [InlineData("maps/ctf_2fort.bsp", 21, 6, 64, 2265, 318, 15791, 1518)]
    [InlineData("maps/pl_upward.bsp", 21, 10, 72, -1, 233, -1, -1)]   // sprp v10 = SDK 2013 MP layout
    [InlineData("maps/cp_badlands.bsp", 20, 6, 64, -1, -1, -1, -1)]
    [InlineData("maps/stage.bsp", 20, 6, 64, -1, -1, -1, -1)]         // tf_movies
    [InlineData("maps/stage_big.bsp", 21, 9, 72, -1, -1, -1, -1)]     // tf_movies
    public void MapsReadPerFileVersion(string map, int version, int sprpVersion, int stride, int props, int models, int faces, int withPrims)
    {
        using var fs = MountUsermod();
        if (fs is null) return;
        using (var s = fs.Open(map)!)
        {
            var probe = BspProbe.Read(s);
            Assert.Equal((version, BspLumpLayout.Standard, sprpVersion), (probe.Version, probe.Layout, probe.StaticPropVersion));
        }
        var bsp = BspFile.Load(fs, map)!;
        var g = BspGeometry.Read(bsp);
        Assert.Empty(g.Validate());
        if (faces >= 0) Assert.Equal((faces, withPrims), (g.Faces.Length, g.Faces.Count(f => f.NumPrims > 0)));
        var sprp = StaticPropLump.Read(GameLumps.Read(bsp))!;
        Assert.Equal((sprpVersion, stride), (sprp.Version, sprp.Stride));
        if (props >= 0) Assert.Equal(props, sprp.Props.Length);
        if (models >= 0) Assert.Equal(models, sprp.Models.Length);
        var world = BspModels.Parse(bsp.Lump(BspLumpId.Models))[0];
        Assert.Empty(sprp.Validate(StaticPropLump.BspLeafCount(bsp), (world.Mins, world.Maxs)));
    }

    // SFM's hl2 dir ships v49 rebuilds (oildrum001 is v44 in retail HL2); tf ships v44-49 in one dir.
    [Theory]
    [InlineData("models/props_c17/oildrum001.mdl", 49, true, 1)]
    [InlineData("models/player/heavy.mdl", 49, true, 79)]
    public void ModelsDecodePerFileVersion(string path, int version, bool extendedVtx, int bones)
    {
        using var fs = MountUsermod();
        if (fs is null) return;
        var model = SourceModel.Load(fs, path)!;
        Assert.Equal((version, extendedVtx, bones), (model.Mdl.Version, model.Vtx!.ExtendedHeaders, model.Mdl.Bones.Count));
        Assert.Empty(model.Warnings);
        var geometry = model.BuildGeometry();
        Assert.True(geometry.Sum(g => g.TriangleCount) > 0);
        Assert.All(geometry.SelectMany(g => g.Meshes.Select(m => (g, m))), p => Assert.All(p.m.Indices, i => Assert.InRange(i, 0, p.g.Vertices.Count - 1)));
    }

    // TF2 player models in SFM keep their bind pose standing along +Y (VVD) while the hull stands along +Z, so a bind-pose export lies down.
    // Sequence 0 ("ref") frame 0 tips bone 0 by 90°, and the tipped vertex box is the hull: that's how the engine draws them.
    [Fact]
    public void Tf2PlayerBindPoseStandsAlongY()
    {
        using var fs = MountUsermod();
        if (fs is null) return;
        var model = SourceModel.Load(fs, "models/player/heavy.mdl")!;
        var verts = model.BuildGeometry().SelectMany(g => g.Vertices).Select(v => v.Position).ToList();
        static float Extent(IEnumerable<Vector3> v, Func<Vector3, float> axis) => v.Max(axis) - v.Min(axis);
        Assert.True(Extent(verts, v => v.Y) > 2 * Extent(verts, v => v.Z));
        Assert.True(model.Mdl.HullMax.Z > 80);

        var o = ModelOrientation.Measure(ModelAnimations.Load(fs, model.Mdl, "models/player/heavy.mdl"))!;
        Assert.Equal("ref", o.Sequence);
        Assert.InRange(o.TiltDegrees, 89, 91);
        Assert.True(o.TiltsUp);
        var upright = verts.Select(v => Vector3.Transform(v, o.Correction)).ToList();
        Assert.InRange(upright.Min(v => v.Z), -1, 1); // feet on the ground (the hull adds ~5.6 in below)
        Assert.InRange(upright.Max(v => v.Z), model.Mdl.HullMax.Z - 2, model.Mdl.HullMax.Z + 2);
    }

    // The glTF export poses Y-up bind poses like sequence 0 (default), skinned or static; --bind-pose keeps the raw data lying down.
    [Theory]
    [InlineData(true, true, 2.0f, 2.4f)]
    [InlineData(false, true, 2.0f, 2.4f)]
    [InlineData(true, false, 0.3f, 0.8f)]
    public void Tf2PlayerExportsUpright(bool skinning, bool enginePose, float minHeight, float maxHeight)
    {
        using var fs = MountUsermod();
        if (fs is null) return;
        var path = Path.Combine(Path.GetTempPath(), $"rst-{Guid.NewGuid():N}.glb");
        try
        {
            var exporter = new GltfExporter(fs, new GltfExportOptions { MaxTextureSize = 16, Skinning = skinning, EnginePose = enginePose });
            Assert.True(exporter.AddModel("models/player/heavy.mdl"));
            var r = exporter.Save(path);
            Assert.Equal(enginePose, r.Warnings.Any(w => w.Contains("sequence 'ref'")));
            var gltf = ModelRoot.Load(path);
            // Rest-pose vertices after skinning, glTF Y-up meters: feet at 0, head at ~2.2 m.
            var ys = gltf.DefaultScene.EvaluateTriangles().SelectMany(t => new[] { t.A, t.B, t.C }).Select(v => v.GetGeometry().GetPosition().Y).ToList();
            Assert.InRange(ys.Max() - ys.Min(), minHeight, maxHeight);
            if (enginePose) Assert.InRange(ys.Min(), -0.1f, 0.1f);
        }
        finally { File.Delete(path); }
    }

    // Every 10th VTF of the usermod mount decodes (the full pass, 19,643 files, is in docs/engine-branches.md).
    [Fact]
    public void SampledTexturesDecode()
    {
        using var fs = MountUsermod();
        if (fs is null) return;
        var all = fs.Enumerate("materials", "vtf").ToList();
        var failures = new List<string>();
        foreach (var path in all.Where((_, i) => i % 10 == 0))
        {
            try
            {
                using var s = fs.Open(path)!;
                using var vtf = VtfTexture.Load(s, path);
                for (var face = 0; face < vtf.FaceCount; face++) vtf.DecodeRgba8(vtf.MipCount - 1, 0, face);
            }
            catch (InvalidDataException e) { failures.Add($"{path}: {e.Message}"); }
        }
        Assert.True(failures.Count == 0, string.Join("\n", failures.Take(20)));
        Assert.True(all.Count > 10000, $"{all.Count} VTFs");
    }
}
