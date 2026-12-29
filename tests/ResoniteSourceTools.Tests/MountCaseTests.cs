using SourceFs;
using static ImplicitMountTests;

/// <summary>Case-insensitive search-path resolution (PhysicalPath + SearchPathResolver) on synthetic mixed-case trees.</summary>
public class MountCaseTests
{
    static readonly string Common = Environment.GetEnvironmentVariable("SOURCE_GAMES_DIR")
        ?? (OperatingSystem.IsWindows() ? @"E:\SteamLibrary\steamapps\common" : "/mnt/steamdrive/SteamLibrary/steamapps/common");

    // Collision tests need a filesystem that keeps "a" and "A" apart (Linux, ntfs3 included; not Windows).
    static bool CaseSensitive(string root)
    {
        var probe = Path.Combine(root, "case_probe");
        Directory.CreateDirectory(probe);
        var sensitive = !Directory.Exists(Path.Combine(root, "CASE_PROBE"));
        Directory.Delete(probe);
        return sensitive;
    }

    // Windows keeps the spelling it was given (its filesystem ignores case), so compare names case-insensitively there.
    static string Name(MountedFileSystem.Mount m)
    {
        var name = m.Provider is VpkProvider ? Tail(m.Provider) : Tail(m.Provider, 1);
        return OperatingSystem.IsWindows() ? name.ToLowerInvariant() : name;
    }

    static void AssertNames(string[] expected, IEnumerable<string> actual) =>
        Assert.Equal(OperatingSystem.IsWindows() ? expected.Select(e => e.ToLowerInvariant()) : expected, actual);

    [Fact]
    public void PhysicalPathResolvesMixedCaseChainsAndMisses()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            Dir(root.FullName, "A/b", ("C.txt", "c"));
            var exact = Path.Combine(root.FullName, "A", "b", "C.txt");
            Assert.Equal(exact, PhysicalPath.File(Path.Combine(root.FullName, "a", "B", "c.TXT"), caseFolding: true), ignoreCase: OperatingSystem.IsWindows());
            Assert.Equal(Path.Combine(root.FullName, "A", "b"), PhysicalPath.Directory(Path.Combine(root.FullName, "a", "B") + "/", caseFolding: true), ignoreCase: OperatingSystem.IsWindows());
            Assert.Equal(exact, PhysicalPath.File(exact, caseFolding: false));
            Assert.Null(PhysicalPath.File(Path.Combine(root.FullName, "a", "B", "missing.txt"), caseFolding: true));
            Assert.Null(PhysicalPath.Directory(Path.Combine(root.FullName, "a", "B", "c.txt"), caseFolding: true)); // a file, not a dir
            Assert.Null(PhysicalPath.File(Path.Combine(root.FullName, "a", "B"), caseFolding: true));
            if (CaseSensitive(root.FullName)) Assert.Null(PhysicalPath.File(Path.Combine(root.FullName, "a", "B", "c.TXT"), caseFolding: false));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void PhysicalPathPrefersExactAndReportsCollisions()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            if (!CaseSensitive(root.FullName)) return;
            Dir(root.FullName, "Ab");                    // dead end: the walk backtracks into aB
            Dir(root.FullName, "aB", ("y.txt", "y"));
            Dir(root.FullName, "Hl2"); Dir(root.FullName, "hL2");
            var warnings = new List<string>();

            Assert.Equal(Path.Combine(root.FullName, "aB", "y.txt"), PhysicalPath.File(Path.Combine(root.FullName, "ab", "Y.TXT"), true, warnings.Add));
            Assert.Empty(warnings);
            // No exact name: ordinal-first wins ('H' < 'h') and the collision is reported.
            Assert.Equal(Path.Combine(root.FullName, "Hl2"), PhysicalPath.Directory(Path.Combine(root.FullName, "hl2"), true, warnings.Add));
            var w = Assert.Single(warnings);
            Assert.Contains("2 case variants", w);
            Assert.Contains(Path.Combine(root.FullName, "hL2"), w);
            // An exact name is used as is.
            Assert.Equal(Path.Combine(root.FullName, "hL2"), PhysicalPath.Directory(Path.Combine(root.FullName, "hL2"), true, warnings.Add));
            Assert.Single(warnings);
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void Sdk2013MountsMixedCaseDirsVpksAndWildcards()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var mod = Dir(root.FullName, "Game", ("gameinfo.txt", """
                "GameInfo" { game "Test" FileSystem { SteamAppId 1 SearchPaths {
                    game                |gameinfo_path|.
                    game+mod            |gameinfo_path|custom/*
                    game                |all_source_engine_paths|hl2/hl2_textures.vpk
                    game                HL2/HL2_Misc.vpk
                    game+game_write     hl2
                    mod                 Hl2
                    game                missing_dir
                    game                hl2/missing.vpk
                } } }
                """));
            Dir(mod, "Custom/MyStuff", ("Materials/Mine.vmt", "custom loose"));
            WriteVpk(Path.Combine(mod, "Custom", "Extra.VPK"), ("scripts/extra.txt", "custom vpk"));
            File.WriteAllText(Path.Combine(mod, "Custom", "Extra_000.vpk"), "numbered archive, never mounted");
            Dir(root.FullName, "HL2", ("Materials/A.vmt", "hl2 loose"));
            WriteVpk(Path.Combine(root.FullName, "HL2", "HL2_Textures_Dir.VPK"), ("materials/t.vmt", "textures"));
            WriteVpk(Path.Combine(root.FullName, "HL2", "hl2_misc_dir.vpk"), ("scripts/misc.txt", "misc"));
            var info = GameInfo.Load(Path.Combine(mod, "gameinfo.txt"));
            var profile = GameProfiles.ByKey("hl2")!;

            using (var fs = SearchPathResolver.Mount(info, root.FullName, profile, new MountOptions { CaseFolding = true }))
            {
                AssertNames(["Game", "Custom/Extra.VPK", "MyStuff", "HL2/HL2_Textures_Dir.VPK", "HL2/hl2_misc_dir.vpk", "HL2"], fs.Mounts.Select(Name));
                Assert.Equal(["game", "game_write", "mod"], fs.Mounts.Single(m => string.Equals(Name(m), "HL2", StringComparison.OrdinalIgnoreCase)).PathIds.Order());
                Assert.Equal(["game", "mod"], fs.Mounts.Single(m => string.Equals(Name(m), "MyStuff", StringComparison.OrdinalIgnoreCase)).PathIds.Order());
                Assert.Equal("textures", Read(fs, "materials/t.vmt"));
                Assert.Equal("misc", Read(fs, "scripts/misc.txt"));
                Assert.Equal("custom vpk", Read(fs, "scripts/extra.txt"));
                Assert.Equal("custom loose", Read(fs, "materials/mine.vmt"));
                Assert.Equal("hl2 loose", Read(fs, "materials/a.vmt"));
                Assert.Empty(fs.Warnings);
            }
            // Without folding a case-sensitive filesystem finds only the exactly named mod dir (the old behaviour).
            if (CaseSensitive(root.FullName))
                using (var fs = SearchPathResolver.Mount(info, root.FullName, profile, new MountOptions { CaseFolding = false }))
                    AssertNames(["Game"], fs.Mounts.Select(Name));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void ModernImplicitMountsResolveMixedCaseNames()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var mod = Dir(root.FullName, "Game", ("gameinfo.txt", """
                "GameInfo" { game "Test" FileSystem { SteamAppId 1 SearchPaths { Game game  Mod GAME  Game missing_dir } } }
                """), ("Cfg/A.cfg", "base"), ("AddonList.TXT", "\"AddonList\" { \"off.vpk\" \"0\" }"));
            WriteVpk(Path.Combine(mod, "Pak01_Dir.vpk"), ("scripts/s.txt", "base pak01"));
            WriteVpk(Path.Combine(mod, "PAK02_dir.vpk"), ("scripts/p2.txt", "base pak02"));
            WriteVpk(Path.Combine(mod, "pak04_dir.vpk"), ("scripts/p4.txt", "after the gap, never mounted"));
            Dir(root.FullName, "UPDATE", ("cfg/a.cfg", "update"));
            Dir(root.FullName, "Game_DLC1", ("cfg/b.cfg", "dlc1"));
            Dir(root.FullName, "GAME_DLC2", ("cfg/c.cfg", "dlc2"));
            WriteVpk(Path.Combine(root.FullName, "GAME_DLC2", "PAK01_DIR.VPK"), ("scripts/s.txt", "dlc2 pak"));
            Dir(root.FullName, "game_Dlc3", ("Dlc_Disabled.TXT", ""), ("cfg/d.cfg", "dlc3"));
            Dir(root.FullName, "GAME_French", ("cfg/a.cfg", "french"));
            Dir(root.FullName, "Game_Dlc1_FRENCH", ("cfg/e.cfg", "dlc1 french"));
            Dir(mod, "Addons/Workshop");
            WriteVpk(Path.Combine(mod, "Addons", "B.VPK"), ("models/m.mdl", "addon b"));
            WriteVpk(Path.Combine(mod, "Addons", "OFF.vpk"), ("models/off.mdl", "disabled"));
            WriteVpk(Path.Combine(mod, "Addons", "Workshop", "123.vpk"), ("models/w.mdl", "workshop"));
            var info = GameInfo.Load(Path.Combine(mod, "gameinfo.txt"));
            var profile = new GameProfile("test", "Test", GameInfoDialect.Modern, EngineBranch.Portal2, [], [])
            { Implicit = ImplicitMounts.Update | ImplicitMounts.Dlc | ImplicitMounts.LanguageDlc | ImplicitMounts.Addons, ContentName = "game" };

            using (var fs = SearchPathResolver.Mount(info, root.FullName, profile, new MountOptions { CaseFolding = true }))
            {
                // "game" and "GAME" are one physical dir: it mounts once, at the first position, with both path IDs.
                AssertNames(["Addons/B.VPK", "Workshop/123.vpk", "GAME_DLC2/PAK01_DIR.VPK", "Game/Pak01_Dir.vpk", "Game/PAK02_dir.vpk",
                              "UPDATE", "GAME_DLC2", "Game_DLC1", "Game"], fs.Mounts.Select(Name));
                Assert.All(fs.Mounts.Where(m => m.Provider is LooseDirectoryProvider), m => Assert.Equal(["game", "mod"], m.PathIds.Order()));
                Assert.Equal("update", Read(fs, "cfg/a.cfg"));
                Assert.Equal("dlc2 pak", Read(fs, "scripts/s.txt"));
                Assert.Equal("base pak02", Read(fs, "scripts/p2.txt"));
                Assert.Null(fs.Find("scripts/p4.txt"));
                Assert.Null(fs.Find("cfg/d.cfg"));
                Assert.Null(fs.Find("models/off.mdl"));
                Assert.Equal("workshop", Read(fs, "models/w.mdl"));
                Assert.Empty(fs.Warnings);
            }
            using (var fs = SearchPathResolver.Mount(info, root.FullName, profile, new MountOptions { CaseFolding = true, Language = "french", Addons = false }))
            {
                AssertNames(["UPDATE", "Game_Dlc1_FRENCH", "GAME_French", "GAME_DLC2", "Game_DLC1", "Game"],
                    fs.Mounts.Where(m => m.Provider is LooseDirectoryProvider).Select(Name));
                Assert.Equal("dlc1 french", Read(fs, "cfg/e.cfg"));
            }
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void CaseCollisionsMountDeterministicallyAndWarn()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            if (!CaseSensitive(root.FullName)) return;
            var mod = Dir(root.FullName, "mod", ("gameinfo.txt", """
                "GameInfo" { game "Test" FileSystem { SteamAppId 1 SearchPaths { game hl2  game HL2  game |gameinfo_path|custom/* } } }
                """));
            Dir(root.FullName, "Hl2", ("a.txt", "Hl2")); Dir(root.FullName, "hL2", ("a.txt", "hL2"));
            // Exact "custom" wins over "Custom"; inside it "Foo" and "foo" are different dirs and both mount.
            Dir(mod, "custom/Foo", ("f.txt", "Foo")); Dir(mod, "custom/foo", ("f.txt", "foo")); Dir(mod, "Custom/Other");
            var info = GameInfo.Load(Path.Combine(mod, "gameinfo.txt"));

            using var fs = SearchPathResolver.Mount(info, root.FullName, GameProfiles.ByKey("hl2"), new MountOptions { CaseFolding = true });
            Assert.Equal(["Hl2", "Foo", "foo"], fs.Mounts.Select(Name));
            Assert.Equal("Hl2", Read(fs, "a.txt"));
            Assert.Equal("Foo", Read(fs, "f.txt"));
            Assert.Equal(2, fs.Warnings.Count); // once per listed spelling
            Assert.All(fs.Warnings, w => Assert.Contains($"using {Path.Combine(root.FullName, "Hl2")}", w));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void InstalledHl2MountsTheSameFromAMiscasedBaseDir()
    {
        var gameDir = Path.Combine(Common, "Half-Life 2");
        var gameInfo = Path.Combine(gameDir, "hl2", "gameinfo.txt");
        if (!File.Exists(gameInfo)) return;
        var info = GameInfo.Load(gameInfo);
        static string[] Mounts(MountedFileSystem fs) => [.. fs.Mounts.Select(m => $"{string.Join('+', m.PathIds.Order())} {m.Provider.Name.ToLowerInvariant()}")];

        using var exact = SearchPathResolver.Mount(info, gameDir);
        using var miscased = SearchPathResolver.Mount(info, Path.Combine(Common, "HALF-LIFE 2"));
        Assert.NotEmpty(exact.Mounts);
        Assert.Contains(exact.Mounts, m => m.Provider is VpkProvider);
        Assert.Equal(Mounts(exact), Mounts(miscased));
        Assert.Empty(miscased.Warnings);
        Assert.NotNull(miscased.Find("materials/console/background01.vmt") ?? miscased.Find("scripts/game_sounds_manifest.txt"));
    }
}
