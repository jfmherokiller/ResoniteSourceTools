using SourceFs;

/// <summary>Cross-game mounts through Steam AppIds and the user mount config. Synthetic trees always run; installed cases return early.</summary>
public class CrossGameMountTests
{
    static readonly string Common = Environment.GetEnvironmentVariable("SOURCE_GAMES_DIR")
        ?? (OperatingSystem.IsWindows() ? @"E:\SteamLibrary\steamapps\common" : "/mnt/steamdrive/SteamLibrary/steamapps/common");

    static readonly string? SteamRoot = Environment.GetEnvironmentVariable("STEAM_ROOT") ?? SteamLibrary.DefaultSteamRoot();

    static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    static string Read(MountedFileSystem fs, string path, string? pathId = "game") { using var s = fs.Open(path, pathId)!; return new StreamReader(s).ReadToEnd(); }

    // Fake Steam: root library + a second library holding app 220 in a folder whose case differs from the manifest's installdir.
    static (string SteamRoot, string HostGameInfo) FakeSteam(string root)
    {
        var steam = Path.Combine(root, "steam");
        var lib = Path.Combine(root, "library2");
        Write(Path.Combine(steam, "steamapps", "libraryfolders.vdf"), $$"""
            "libraryfolders" { "0" { "path" "{{steam.Replace("\\", "\\\\")}}" } "1" { "path" "{{lib.Replace("\\", "\\\\")}}" } }
            """);
        Write(Path.Combine(lib, "steamapps", "appmanifest_220.acf"), "\"AppState\" { \"appid\" \"220\" \"installdir\" \"Half-Life 2\" }");
        var hl2 = Path.Combine(lib, "steamapps", "common", OperatingSystem.IsWindows() ? "Half-Life 2" : "half-life 2", "hl2");
        Write(Path.Combine(hl2, "gameinfo.txt"), """
            "GameInfo" { game "HALF-LIFE 2" FileSystem { SteamAppId 220 SearchPaths {
                mod+mod_write+default_write_path |gameinfo_path|.
                game+game_write hl2
                platform |all_source_engine_paths|platform } } }
            """);
        Write(Path.Combine(hl2, "materials", "hl2only.vmt"), "hl2");
        Write(Path.Combine(hl2, "materials", "shared.vmt"), "hl2");
        Write(Path.Combine(hl2, "..", "platform", "resource", "platform.txt"), "hl2 platform");
        var host = Path.Combine(root, "host", "mygame");
        Write(Path.Combine(host, "gameinfo.txt"), "\"GameInfo\" { game \"Host\" FileSystem { SteamAppId 1 SearchPaths { game+mod |gameinfo_path|. } } }");
        Write(Path.Combine(host, "materials", "shared.vmt"), "host");
        return (steam, Path.Combine(host, "gameinfo.txt"));
    }

    [Fact]
    public void ConfigMountsAppsBelowHostAndReportsMissingOnes()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var (steam, hostGi) = FakeSteam(root.FullName);
            var extra = Path.Combine(root.FullName, "loose");
            Write(Path.Combine(extra, "models", "extra.mdl"), "loose");
            var cfg = MountConfig.Parse($$"""
                "mounts"
                {
                    "hl2"    { "appid" "220" "enabled" "1" }
                    "tf"     "440"
                    "portal" { "appid" "400" "enabled" "0" }
                    "loose"  "{{extra.Replace("\\", "\\\\")}}"
                    "gone"   { "path" "{{Path.Combine(root.FullName, "nope").Replace("\\", "\\\\")}}" }
                    "broken" { "appid" "abc" }
                }
                """);
            Assert.Equal(["hl2", "tf", "portal", "loose", "gone"], cfg.Entries.Select(e => e.Name));
            Assert.Contains(cfg.Warnings, w => w.StartsWith("broken"));

            var info = GameInfo.Load(hostGi);
            using var fs = SearchPathResolver.Mount(info, Path.GetDirectoryName(info.GameInfoDirectory)!);
            var results = cfg.Apply(fs, steam);
            Assert.Equal([MountStatus.Mounted, MountStatus.NotInstalled, MountStatus.Disabled, MountStatus.Mounted, MountStatus.NotFound],
                results.Select(r => r.Status));
            Assert.Equal(1, results[0].SearchPaths); // hl2 dir only: mod/platform paths stay with the host

            Assert.Equal("host", Read(fs, "materials/shared.vmt"));   // host content wins
            Assert.Equal("hl2", Read(fs, "materials/hl2only.vmt"));   // mounted below it
            Assert.Equal("hl2", Read(fs, "materials/shared.vmt", "hl2")); // GMod-style path ID per mount
            Assert.Null(fs.Open("resource/platform.txt"));
            Assert.Equal("loose", Read(fs, "models/extra.mdl"));
            Assert.Equal(["hl2", "loose"], fs.Mounts.Skip(1).Select(m => m.PathIds.Single(i => i != "game")));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void NoSteamRootIsReportedNotThrown()
    {
        using var fs = new MountedFileSystem();
        var r = GameMounter.MountApp(fs, null, 220);
        Assert.Equal((MountStatus.NotInstalled, "hl2"), (r.Status, r.Name));
        var root = Directory.CreateTempSubdirectory();
        try { Assert.Equal(MountStatus.NotInstalled, GameMounter.MountApp(fs, root.FullName, 220).Status); }
        finally { root.Delete(true); }
        Assert.Empty(fs.Mounts);
    }

    [Fact]
    public void ReadsGModMountCfgAndMountDepots()
    {
        var cfg = MountConfig.Parse("""
            "mountcfg"
            {
            	"cstrike"	"C:\steamcmd\steamapps\common\Counter-Strike Source Dedicated Server\cstrike"
            }
            """);
        Assert.Equal(@"C:\steamcmd\steamapps\common\Counter-Strike Source Dedicated Server\cstrike", Assert.Single(cfg.Entries).Path);

        var depots = MountConfig.Parse("\"gamedepotsystem\" { \"hl2\" \"1\" \"cstrike\" \"0\" \"tf\" \"1\" \"zzz\" \"1\" }");
        Assert.Equal([("hl2", 220, true), ("cstrike", 240, false), ("tf", 440, true)],
            depots.Entries.Select(e => (e.Name, e.AppId!.Value, e.Enabled)));
        Assert.Contains(depots.Warnings, w => w.StartsWith("zzz"));
    }

    [Fact]
    public void GModShippedConfigsParse()
    {
        var cfgDir = Path.Combine(Common, "GarrysMod", "garrysmod", "cfg");
        if (!File.Exists(Path.Combine(cfgDir, "mountdepots.txt"))) return;
        Assert.Empty(MountConfig.Load(Path.Combine(cfgDir, "mount.cfg")).Entries); // only commented examples
        Assert.Contains(MountConfig.Load(Path.Combine(cfgDir, "mountdepots.txt")).Entries, e => e.AppId == 220);
    }

    // Done-when: HL2 content resolves inside Portal 2's filesystem through the config, found via the real Steam libraries.
    [Fact]
    public void InstalledHl2MountsIntoPortal2ViaConfig()
    {
        var gi = Path.Combine(Common, "Portal 2", "portal2", "gameinfo.txt");
        if (SteamRoot is null || !File.Exists(gi) || SteamLibrary.FindApp(SteamRoot, 220) is not { } hl2Install) return;
        var info = GameInfo.Load(gi);
        using var fs = SearchPathResolver.Mount(info, Path.GetDirectoryName(info.GameInfoDirectory)!);
        var own = fs.Mounts.Count;
        Assert.Null(fs.Find("maps/d1_trainstation_01.bsp"));

        var results = MountConfig.Parse("\"mounts\" { \"hl2\" \"220\" \"notagame\" \"1\" }").Apply(fs, SteamRoot);
        Assert.Equal(MountStatus.Mounted, results[0].Status);
        Assert.Equal(MountStatus.NotInstalled, results[1].Status);
        Assert.True(results[0].SearchPaths >= 2); // hl2 VPKs + the loose dir

        var map = fs.Find("maps/d1_trainstation_01.bsp")!;
        Assert.StartsWith(Path.GetFullPath(hl2Install), map.Provider.Name);
        Assert.True(fs.Mounts.ToList().IndexOf(map) >= own); // below all of Portal 2's own paths
        Assert.Contains(fs.Mounts, m => m.PathIds.Contains("hl2") && m.Provider is VpkProvider);
        // A VPK-only HL2 file reachable through the hl2 path ID.
        var vpk = fs.Mounts.First(m => m.Provider.Name.EndsWith("hl2_textures_dir.vpk", StringComparison.OrdinalIgnoreCase)).Provider;
        var texture = vpk.Enumerate("materials/concrete", "vtf").First();
        Assert.NotNull(fs.Open(texture, "hl2"));
    }

    [Fact]
    public void InstalledEpisodesShareTheHl2Install()
    {
        if (SteamRoot is null || SteamLibrary.FindApp(SteamRoot, 420) is not { } install) return;
        using var fs = new MountedFileSystem();
        var r = GameMounter.MountApp(fs, SteamRoot, 420);
        Assert.Equal((MountStatus.Mounted, "ep2"), (r.Status, r.Name));
        Assert.Equal(Path.Combine(install, "ep2"), r.Path);
        Assert.NotNull(fs.Find("maps/ep2_outland_01.bsp", "ep2"));
    }
}
