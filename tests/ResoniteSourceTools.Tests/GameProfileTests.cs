using SourceFormats;
using SourceFs;

/// <summary>Game profile detection and overrides; installed-game cases are no-ops when the game is missing.</summary>
public class GameProfileTests
{
    static readonly string Common = Environment.GetEnvironmentVariable("SOURCE_GAMES_DIR")
        ?? (OperatingSystem.IsWindows() ? @"E:\SteamLibrary\steamapps\common" : "/mnt/steamdrive/SteamLibrary/steamapps/common");

    // gameinfo dir, expected profile, a file that game itself ships, and the mount that must serve it.
    [Theory]
    [InlineData("Source SDK Base 2013 Singleplayer/sourcetest", "sdk2013sp", GameInfoDialect.Sdk2013, "maps/test_hardware.bsp", "sourcetest")]
    [InlineData("Source SDK Base 2013 Multiplayer/sourcetest", "sdk2013mp", GameInfoDialect.Sdk2013, "maps/test_hardware.bsp", "sourcetest")]
    [InlineData("Source SDK Base 2013 Singleplayer/hl2", "hl2", GameInfoDialect.Sdk2013, "models/props_c17/oildrum001.mdl", "hl2_misc_dir.vpk")]
    [InlineData("Half-Life 2/hl2", "hl2", GameInfoDialect.Sdk2013, "maps/d1_trainstation_01.bsp", "Half-Life 2/hl2")]
    [InlineData("Half-Life 2/lostcoast", "hl2", GameInfoDialect.Sdk2013, "maps/d2_lostcoast.bsp", "lostcoast")]
    [InlineData("Half-Life 2/episodic", "ep1", GameInfoDialect.Sdk2013, "maps/ep1_citadel_00.bsp", "episodic")]
    [InlineData("Half-Life 2/ep2", "ep2", GameInfoDialect.Sdk2013, "maps/ep2_outland_01.bsp", "Half-Life 2/ep2")]
    [InlineData("Portal/portal", "portal", GameInfoDialect.Sdk2013, "maps/testchmb_a_00.bsp", "Portal/portal")]
    [InlineData("Portal 2/portal2", "portal2", GameInfoDialect.Modern, "maps/sp_a1_intro1.bsp", "Portal 2/portal2")]
    [InlineData("Left 4 Dead 2/left4dead2", "l4d2", GameInfoDialect.Modern, "maps/c1m1_hotel.bsp", "left4dead2")]
    [InlineData("GarrysMod/garrysmod", "gmod", GameInfoDialect.Sdk2013, "maps/gm_construct.bsp", "garrysmod")]
    [InlineData("Black Mesa/bms", "bms", GameInfoDialect.Sdk2013, "maps/bm_c1a0a.bsp", "bms_maps_dir.vpk")]
    [InlineData("infra/infra", "infra", GameInfoDialect.Modern, "maps/infra_c1_m1_office.bsp", "pak02_dir.vpk")]
    [InlineData("Portal 2 Community Edition/p2ce", "p2ce", GameInfoDialect.Modern, "maps/sp_a1_intro1.bsp", "portal2/portal2")]
    [InlineData("Portal 2 Community Edition/p2ce", "p2ce", GameInfoDialect.Modern, "p2ce.fgd", "p2ce")]
    [InlineData("Portal Revolution/revolution", "revolution", GameInfoDialect.Modern, "maps/menu_act1.bsp", "revolution")]
    public void KnownGameMountsAndResolvesItsOwnFile(string gameDir, string key, GameInfoDialect dialect, string file, string providerSuffix)
    {
        var gi = Path.Combine(Common, gameDir, "gameinfo.txt");
        if (!File.Exists(gi)) return;
        var info = GameInfo.Load(gi);
        var profile = GameProfiles.Detect(info);
        Assert.Equal((key, dialect, ProfileMatch.SteamAppId), (profile.Key, profile.Dialect, profile.MatchedBy));
        Assert.Equal(profile.Branch, EngineProfile.For(profile).Branch);

        using var fs = SearchPathResolver.Mount(info, Path.GetDirectoryName(info.GameInfoDirectory)!, profile);
        Assert.NotEmpty(fs.Mounts);
        Assert.Equal(fs.Mounts.Count, fs.Mounts.Select(m => m.Provider.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        var hit = fs.Find(file);
        Assert.NotNull(hit);
        Assert.EndsWith(providerSuffix, hit.Provider.Name.Replace('\\', '/'));
    }

    [Fact]
    public void EveryInstalledGameInfoResolvesAProfileAndMounts()
    {
        if (!Directory.Exists(Common)) return;
        // Depth 2 = <install>/<mod>/gameinfo.txt. GoldSrc gameinfo files have no SearchPaths and are skipped.
        var files = Directory.EnumerateDirectories(Common).SelectMany(Directory.EnumerateDirectories)
            .SelectMany(d => Directory.EnumerateFiles(d, "*.txt").Where(f => Path.GetFileName(f).Equals("gameinfo.txt", StringComparison.OrdinalIgnoreCase)))
            .Where(f => File.ReadAllText(f).Contains("SearchPaths", StringComparison.OrdinalIgnoreCase));
        foreach (var gi in files)
        {
            var info = GameInfo.Load(gi);
            var profile = GameProfiles.Resolve(info);
            MountedFileSystem fs;
            try { fs = SearchPathResolver.Mount(info, Path.GetDirectoryName(info.GameInfoDirectory)!, profile); }
            catch (Exception e) { throw new Exception($"{gi} ({profile.Key}): {e.Message}", e); }
            using var _ = fs;
            Assert.True(fs.Mounts.Count > 0, $"{gi} ({profile.Key}) mounted nothing");
        }
    }

    [Fact]
    public void UnknownModFallsBackToHeuristicAndHonoursOverrides()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var mod = Directory.CreateDirectory(Path.Combine(dir.FullName, "mymod")).FullName;
            File.WriteAllText(Path.Combine(mod, "gameinfo.txt"), """
                "GameInfo" { game "My Mod" FileSystem { SteamAppId 999999 SearchPaths {
                    game+mod |gameinfo_path|.
                    game |all_source_engine_paths|hl2/hl2_misc.vpk
                } } }
                """);
            var info = GameInfo.Load(Path.Combine(mod, "gameinfo.txt"));

            var guessed = GameProfiles.Resolve(info);
            Assert.Equal(("unknown", GameInfoDialect.Sdk2013, ProfileMatch.Heuristic), (guessed.Key, guessed.Dialect, guessed.MatchedBy));

            var forced = GameProfiles.Resolve(info, "infra");
            Assert.Equal(("infra", EngineBranch.Portal2, ProfileMatch.Override), (forced.Key, forced.Branch, forced.MatchedBy));

            var dialect = GameProfiles.Resolve(info, dialect: GameInfoDialect.Modern);
            Assert.Equal((GameInfoDialect.Modern, ProfileMatch.Override), (dialect.Dialect, dialect.MatchedBy));

            Assert.Throws<ArgumentException>(() => GameProfiles.Resolve(info, "nope"));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void GameNameMatchesWhenAppIdIsUnknown()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            // L4D2's own DLC gameinfos use SteamAppId 870 but keep the "Left 4 Dead 2" title.
            File.WriteAllText(Path.Combine(dir.FullName, "gameinfo.txt"), """
                "GameInfo" { game "Left 4 Dead 2" FileSystem { SteamAppId 870 SearchPaths { Game |gameinfo_path|. } } }
                """);
            var p = GameProfiles.Detect(GameInfo.Load(Path.Combine(dir.FullName, "gameinfo.txt")));
            Assert.Equal(("l4d2", ProfileMatch.GameName), (p.Key, p.MatchedBy));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void ProfileKeysAndAppIdsAreUnique()
    {
        Assert.Equal(GameProfiles.All.Count, GameProfiles.All.Select(p => p.Key).Distinct().Count());
        var ids = GameProfiles.All.SelectMany(p => p.AppIds).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
    }
}
