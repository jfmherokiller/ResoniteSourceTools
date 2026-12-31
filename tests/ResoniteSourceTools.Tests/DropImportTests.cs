using System.Text;
using System.Text.Json;
using SharpGLTF.Schema2;
using SourceFormats;
using SourceGltf;
using SourceImport;

/// <summary>
/// Drag-and-drop resolution on throwaway folders: files inside a game, addons, bare downloads, VPK addons and foreign formats.
/// Generated content only; everything is deleted afterwards.
/// </summary>
public sealed class DropImportTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("rst-drop-").FullName;
    public void Dispose() => Directory.Delete(root, true);

    string Write(string path, byte[] data)
    {
        var full = Path.Combine(root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, data);
        return full;
    }
    string Write(string path, string text) => Write(path, Encoding.ASCII.GetBytes(text));

    void WriteAll(string under, Dictionary<string, byte[]> files) { foreach (var (p, d) in files) Write($"{under}/{p}", d); }

    const string Vmt = "\"VertexLitGeneric\"\n{\n \"$color\" \"[1 0 0]\"\n}\n";

    /// <summary>A Steam library with one fake HL2 install (AppId 220) whose hl2/ holds the quad's material.</summary>
    string Steam(string material = Vmt)
    {
        Write("steam/steamapps/appmanifest_220.acf", "\"AppState\"\n{\n \"appid\" \"220\"\n \"installdir\" \"Half-Life 2\"\n}\n");
        Write("steam/steamapps/common/Half-Life 2/hl2/gameinfo.txt", "\"GameInfo\"\n{\n game \"HALF-LIFE 2\"\n FileSystem\n {\n  SteamAppId 220\n  SearchPaths\n  {\n   game+mod |gameinfo_path|.\n  }\n }\n}\n");
        if (material.Length > 0) Write("steam/steamapps/common/Half-Life 2/hl2/materials/synth/quad.vmt", material);
        return Path.Combine(root, "steam");
    }

    DropOptions Options(string? steam = null) => new() { CacheDirectory = Path.Combine(root, "cache"), SteamRoot = steam ?? Path.Combine(root, "no-steam"), Mounts = "" };

    static float Red(string glb) => ModelRoot.Load(glb).LogicalMaterials.Single().FindChannel("BaseColor")!.Value.Color.X;

    [Fact]
    public void ModelInsideAGameUsesThatGame()
    {
        Steam();
        WriteAll("steam/steamapps/common/Half-Life 2/hl2", SyntheticModel.Files("models/synth/quad"));
        var r = DropImporter.Convert(Path.Combine(root, "steam/steamapps/common/Half-Life 2/hl2/models/synth/quad.mdl"), Options());
        Assert.Equal("HALF-LIFE 2", r.Game);
        Assert.Empty(r.Notes);
        var item = Assert.Single(r.Items);
        Assert.Equal(("quad", false, 2, 4), (item.Name, item.IsMap, item.Triangles, item.MorphTargets));
        Assert.Empty(item.Warnings);
        Assert.Equal(1f, Red(item.File));
        Assert.Equal(0f, ModelRoot.Load(item.File).LogicalMaterials.Single().FindChannel("BaseColor")!.Value.Color.Y);
    }

    [Fact]
    public void AddonFolderContentWinsOverTheGame()
    {
        Steam();
        const string addon = "steam/steamapps/common/Half-Life 2/hl2/addons/mine";
        WriteAll(addon, SyntheticModel.Files("models/synth/quad"));
        Write($"{addon}/materials/synth/quad.vmt", "\"VertexLitGeneric\"\n{\n \"$color\" \"[0.25 1 0]\"\n}\n");
        var item = Assert.Single(DropImporter.Convert(Path.Combine(root, addon, "models/synth/quad.mdl"), Options()).Items);
        Assert.Equal(0.25f, Red(item.File));
    }

    [Theory]
    [InlineData("")]
    [InlineData("220")]
    [InlineData("gameinfo")]
    public void BareDownloadFindsAnInstalledGame(string defaultGame)
    {
        var steam = Steam();
        WriteAll("downloads", SyntheticModel.Files("My Quad")); // no models/ folder at all
        if (defaultGame == "gameinfo") defaultGame = Path.Combine(steam, "steamapps/common/Half-Life 2/hl2/gameinfo.txt");
        var r = DropImporter.Convert(Path.Combine(root, "downloads/My Quad.mdl"), Options(steam) with { DefaultGame = defaultGame });
        Assert.Contains("outside any game folder; using hl2", Assert.Single(r.Notes));
        var item = Assert.Single(r.Items);
        Assert.Equal(2, item.Triangles);
        Assert.Equal(1f, Red(item.File)); // material came from the game
    }

    [Fact]
    public void WorksWithoutAnyGame()
    {
        WriteAll("downloads", SyntheticModel.Files("quad"));
        var r = DropImporter.Convert(Path.Combine(root, "downloads/quad.mdl"), Options());
        Assert.Null(r.Game);
        Assert.Contains("no Source game found", Assert.Single(r.Notes));
        Assert.Contains(Assert.Single(r.Items).Warnings, w => w.Contains("material not found"));
    }

    [Fact]
    public void MapsConvertAndCache()
    {
        var path = Write("downloads/quad.bsp", BspGeometryTests.QuadBsp(20));
        var first = Assert.Single(DropImporter.Convert(path, Options()).Items);
        Assert.True(first.IsMap);
        Assert.False(first.Cached);
        Assert.Contains("COLOR_0", ModelRoot.Load(first.File).LogicalMeshes.Single().Primitives.Single().VertexAccessors.Keys); // vertex lighting by default
        var again = Assert.Single(DropImporter.Convert(path, Options()).Items);
        Assert.Equal((true, first.File, first.Triangles), (again.Cached, again.File, again.Triangles));
        // The logic data travels with the cached file and opens the way the mod opens it.
        Assert.Equal(first.File + ".logic.json", first.Logic);
        Assert.Equal(first.Logic, again.Logic);
        Assert.Contains("\"Entities\":1", MapLogic.Open(again.Logic!)(""));
        Assert.Null(Assert.Single(DropImporter.Convert(path, Options() with { Logic = false }).Items).Logic);
        // Other settings and other bytes are other entries.
        Assert.NotEqual(first.File, Assert.Single(DropImporter.Convert(path, Options() with { Lighting = BakedLighting.None }).Items).File);
        Write("downloads/quad.bsp", BspGeometryTests.QuadBsp(20, back: true));
        Assert.NotEqual(first.File, Assert.Single(DropImporter.Convert(path, Options()).Items).File);
        Assert.Empty(Directory.GetFiles(Path.Combine(root, "cache"), "*.tmp.glb"));
        // A zero limit keeps only what was just returned.
        var kept = Assert.Single(DropImporter.Convert(path, Options() with { CacheLimitMegabytes = 0 }).Items).File;
        Assert.Equal([kept], Directory.GetFiles(Path.Combine(root, "cache"), "*.glb"));
        Assert.Equal([kept + ".logic.json"], Directory.GetFiles(Path.Combine(root, "cache"), "*.logic.json"));
    }

    [Fact]
    public void ExportsOfOlderVersionsAreDeleted()
    {
        var path = Write("downloads/quad.bsp", BspGeometryTests.QuadBsp(20));
        var cache = Path.Combine(root, "cache");
        var first = Assert.Single(DropImporter.Convert(path, Options()).Items).File;
        var other = Assert.Single(DropImporter.Convert(path, Options() with { Exposure = 2 }).Items).File; // other settings: both stay
        void Entry(string name, string? meta, int hours = 0)
        {
            File.WriteAllText(Path.Combine(cache, name), "x");
            if (meta is not null) File.WriteAllText(Path.Combine(cache, name + ".json"), meta);
            File.WriteAllText(Path.Combine(cache, name + ".logic.json"), "{}");
            Directory.CreateDirectory(Path.Combine(cache, name + ".sounds"));
            File.WriteAllText(Path.Combine(cache, name + ".sounds", "0.wav"), "x");
            foreach (var f in new[] { name, name + ".logic.json" }) File.SetLastWriteTimeUtc(Path.Combine(cache, f), DateTime.UtcNow.AddHours(-hours));
            Directory.SetLastWriteTimeUtc(Path.Combine(cache, name + ".sounds"), DateTime.UtcNow.AddHours(-hours));
        }
        Entry("old.glb", File.ReadAllText(first + ".json").Replace("\"Version\":", "\"Before\":")); // as written before versions were noted
        Entry("crashed.glb", null, 2);
        Entry("busy.glb", null);
        Entry("orphan.glb", null, 2);
        File.Delete(Path.Combine(cache, "orphan.glb"));
        File.WriteAllText(Path.Combine(cache, "notes.txt"), "mine");
        Assert.True(Assert.Single(DropImporter.Convert(path, Options()).Items).Cached);
        Assert.Equal(new[] { first, other, Path.Combine(cache, "busy.glb") }.Order(), Directory.GetFiles(cache, "*.glb").Order());
        Assert.Equal(["busy.glb.sounds"], Directory.GetDirectories(cache).Select(Path.GetFileName));
        Assert.Empty(Directory.GetFiles(cache, "orphan*").Concat(Directory.GetFiles(cache, "old*")));
        Assert.True(File.Exists(Path.Combine(cache, "notes.txt")));
    }

    static void Vpk(string path, Dictionary<string, byte[]> files)
    {
        using var p = new ValvePak.Package();
        foreach (var (name, data) in files) p.AddFile(name, data);
        p.Write(path);
    }

    [Fact]
    public void VpkAddonsImportTheirMapOrModels()
    {
        Directory.CreateDirectory(Path.Combine(root, "downloads"));
        var files = SyntheticModel.Files("models/synth/quad");
        files["models/synth/quad_anims.mdl"] = SyntheticMdl.Build().Data; // no .vvd: animation-only include
        files["materials/synth/quad.vmt"] = Encoding.ASCII.GetBytes(Vmt);
        var addon = Path.Combine(root, "downloads/addon.vpk");
        Vpk(addon, files);
        var model = Assert.Single(DropImporter.Convert(addon, Options()).Items);
        Assert.Equal(("quad", false), (model.Name, model.IsMap));
        Assert.Equal(1f, Red(model.File));

        files["maps/quad.bsp"] = BspGeometryTests.QuadBsp(20);
        var campaign = Path.Combine(root, "downloads/map.vpk");
        Vpk(campaign, files);
        Assert.True(Assert.Single(DropImporter.Convert(campaign, Options()).Items).IsMap);

        files["maps/second.bsp"] = files["maps/quad.bsp"];
        Vpk(Path.Combine(root, "downloads/maps.vpk"), files);
        Assert.Contains("holds 2 maps", Assert.Throws<InvalidDataException>(() => DropImporter.Convert(Path.Combine(root, "downloads/maps.vpk"), Options())).Message);
    }

    [Fact]
    public void OtherEnginesFilesAreLeftToResonite()
    {
        Assert.Equal(DropKind.None, DropSniffer.Classify(Write("q3.bsp", "IBSP\x2e\0\0\0rest")));
        Assert.Equal(DropKind.None, DropSniffer.Classify(Write("hl1.mdl", "IDST\x0a\0\0\0rest")));
        Assert.Equal(DropKind.None, DropSniffer.Classify(Write("quake.mdl", "IDPO\x06\0\0\0rest")));
        Assert.Equal(DropKind.None, DropSniffer.Classify(Write("tiny.bsp", "VB")));
        Assert.Equal(DropKind.None, DropSniffer.Classify(Write("model.glb", "glTF\x02\0\0\0")));
        Assert.Equal(DropKind.None, DropSniffer.Classify("https://example.com/x.bsp"));
        Assert.Equal(DropKind.None, DropSniffer.Classify(null));
        Assert.Equal(DropKind.Map, DropSniffer.Classify(Write("source.BSP", "VBSP\x14\0\0\0")));
        Assert.Equal(DropKind.Model, DropSniffer.Classify(Write("source.mdl", "IDST\x30\0\0\0")));
        // A numbered volume stands for its directory; a lone one is nothing we can read.
        var volume = Write("pak01_003.vpk", "raw file data");
        Assert.Equal(DropKind.None, DropSniffer.Classify(volume));
        var dir = Write("pak01_dir.vpk", [0x34, 0x12, 0xAA, 0x55, 1, 0, 0, 0]);
        Assert.Equal((DropKind.Archive, dir), (DropSniffer.Classify(volume), DropSniffer.DirectoryVpk(volume)));
    }

    [Fact]
    public void JsonEntryPointMatchesTheTypedOne()
    {
        var path = Write("downloads/quad.bsp", BspGeometryTests.QuadBsp(20));
        var steps = new List<(float, string)>();
        var options = JsonSerializer.Serialize(new { CacheDirectory = Path.Combine(root, "cache"), Lighting = "none", SteamRoot = "", Mounts = "" });
        using var doc = JsonDocument.Parse(DropImporter.ConvertJson(path, options, (p, s) => steps.Add((p, s))));
        var item = doc.RootElement.GetProperty("Items")[0];
        Assert.True(File.Exists(item.GetProperty("File").GetString()));
        Assert.True(item.GetProperty("IsMap").GetBoolean());
        Assert.Equal(1f, steps[^1].Item1);
    }

    // The owner's installs: a stock map dropped from HL2's own maps folder.
    [Fact]
    public void InstalledMapDrops()
    {
        var common = Environment.GetEnvironmentVariable("SOURCE_GAMES_DIR") ?? (OperatingSystem.IsWindows() ? @"E:\SteamLibrary\steamapps\common" : "/mnt/steamdrive/SteamLibrary/steamapps/common");
        var map = Path.Combine(common, "Half-Life 2", "hl2", "maps", "background01.bsp");
        if (!File.Exists(map)) return;
        var item = Assert.Single(DropImporter.Convert(map, Options() with { MaxTextureSize = 64 }).Items);
        Assert.True(item.IsMap && item.Triangles > 10_000, $"{item.Triangles} triangles");
    }

    // The search paths of a real mod (Half-Life 2 Alone); its engine and base games are installed elsewhere.
    const string ModPaths = """
        game+mod hl2/custom/*
        game+mod ep2/custom/*
        game+mod+mod_write+default_write_path |gameinfo_path|.
        gamebin |gameinfo_path|bin
        game |all_source_engine_paths|hl2/hl2_misc.vpk
        game+mod |gameinfo_path|vpk/portal/portal_dir.vpk
        platform |all_source_engine_paths|platform/platform_misc.vpk
        game+game_write ep2
        game |all_source_engine_paths|hl2
        game |all_source_engine_paths|episodic
        """;

    string Mod(string library, string paths = ModPaths)
    {
        var mod = $"{library}/steamapps/sourcemods/HL2_AloneMod";
        Write($"{mod}/gameinfo.txt", $"\"GameInfo\"\n{{\n game \"Half-Life 2 Alone\"\n type singleplayer_only\n FileSystem\n {{\n  SteamAppId 243730 // SDK Base\n  SearchPaths\n  {{\n{paths}\n  }}\n }}\n}}\n");
        WriteAll(mod, SyntheticModel.Files("models/synth/quad"));
        return Path.Combine(root, mod, "models/synth/quad.mdl");
    }

    [Theory]
    [InlineData("sdk")]      // the engine the mod names has the content
    [InlineData("hl2")]      // only the game is installed
    [InlineData("folder")]   // Steam's list of installs is elsewhere; the folder is in the mod's own library
    public void SourceModsFindTheGameTheyBuildOn(string installed)
    {
        const string Common = "lib/steamapps/common";
        if (installed == "sdk") Write("lib/steamapps/appmanifest_243730.acf", "\"AppState\"\n{\n \"appid\" \"243730\"\n \"installdir\" \"Source SDK Base 2013 Singleplayer\"\n}\n");
        if (installed == "hl2") Write("lib/steamapps/appmanifest_220.acf", "\"AppState\"\n{\n \"appid\" \"220\"\n \"installdir\" \"Half-Life 2\"\n}\n");
        var game = installed == "sdk" ? "Source SDK Base 2013 Singleplayer" : "Half-Life 2";
        Write($"{Common}/{game}/hl2/materials/synth/quad.vmt", Vmt);
        Write($"{Common}/{game}/hl2/scripts/game_sounds_manifest.txt", "x {}");
        var r = DropImporter.Convert(Mod("lib"), Options(installed == "folder" ? null : Path.Combine(root, "lib")));
        Assert.Equal("Half-Life 2 Alone", r.Game);
        Assert.Empty(r.Notes);
        Assert.Equal(1f, Red(Assert.Single(r.Items).File));
        Assert.Equal(0f, ModelRoot.Load(r.Items[0].File).LogicalMaterials.Single().FindChannel("BaseColor")!.Value.Color.Y);
    }

    [Fact]
    public void ModsContentWinsAndMissingGamesAreSaid()
    {
        var model = Mod("lib");
        Assert.Contains("wasn't found", Assert.Single(DropImporter.Convert(model, Options()).Notes));
        Write("lib/steamapps/common/Half-Life 2/hl2/materials/synth/quad.vmt", Vmt);
        Write("lib/steamapps/common/Half-Life 2/hl2/scripts/game_sounds_manifest.txt", "x {}");
        Write("lib/steamapps/sourcemods/HL2_AloneMod/materials/synth/quad.vmt", "\"VertexLitGeneric\"\n{\n \"$color\" \"[0.25 1 0]\"\n}\n");
        Assert.Equal(0.25f, Red(DropImporter.Convert(model, Options()).Items[0].File));
        // A gameinfo that forgets the game, and one that can't be read.
        File.Delete(Path.Combine(root, "lib/steamapps/sourcemods/HL2_AloneMod/materials/synth/quad.vmt"));
        var r = DropImporter.Convert(Mod("lib", "game |gameinfo_path|."), Options() with { CacheDirectory = Path.Combine(root, "second") }); // materials aren't part of the cache's key
        Assert.Contains("doesn't list the game", Assert.Single(r.Notes));
        Assert.Equal(1f, Red(r.Items[0].File));
        Steam();
        Write("lib/steamapps/sourcemods/HL2_AloneMod/gameinfo.txt", "\"GameInfo\" { { \"");
        r = DropImporter.Convert(model, Options(Path.Combine(root, "steam")) with { CacheDirectory = Path.Combine(root, "third") });
        Assert.Contains("can't be read", Assert.Single(r.Notes));
        Assert.Equal(1f, Red(r.Items[0].File));
    }
}
