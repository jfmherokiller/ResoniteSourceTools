using System.Text;
using SourceFs;

/// <summary>Implicit update/DLC/language/addon mounts: synthetic trees always run, installed-game cases return early when missing.</summary>
public class ImplicitMountTests
{
    static readonly string Common = Environment.GetEnvironmentVariable("SOURCE_GAMES_DIR")
        ?? (OperatingSystem.IsWindows() ? @"E:\SteamLibrary\steamapps\common" : "/mnt/steamdrive/SteamLibrary/steamapps/common");

    internal static string Tail(IFileProvider p, int parts = 2) => string.Join('/', p.Name.Replace('\\', '/').Split('/')[^parts..]);

    static MountedFileSystem MountInstalled(string gameDir, string key, MountOptions? options = null)
    {
        var info = GameInfo.Load(Path.Combine(Common, gameDir, "gameinfo.txt"));
        return SearchPathResolver.Mount(info, Path.GetDirectoryName(info.GameInfoDirectory)!, GameProfiles.ByKey(key), options);
    }

    // Single-file VPK v1 (ValvePak reads it): every entry is preload data, archive index 0x7fff.
    internal static void WriteVpk(string path, params (string File, string Text)[] files)
    {
        var tree = new MemoryStream();
        var w = new BinaryWriter(tree);
        void Str(string s) { w.Write(Encoding.ASCII.GetBytes(s)); w.Write((byte)0); }
        foreach (var byExt in files.GroupBy(f => Path.GetExtension(f.File).TrimStart('.')))
        {
            Str(byExt.Key);
            foreach (var byDir in byExt.GroupBy(f => Path.GetDirectoryName(f.File)!.Replace('\\', '/')))
            {
                Str(byDir.Key.Length == 0 ? " " : byDir.Key);
                foreach (var (file, text) in byDir)
                {
                    var data = Encoding.ASCII.GetBytes(text);
                    Str(Path.GetFileNameWithoutExtension(file));
                    w.Write(Crc32(data)); w.Write((ushort)data.Length); w.Write((ushort)0x7fff); w.Write(0u); w.Write(0u); w.Write((ushort)0xffff);
                    w.Write(data);
                }
                w.Write((byte)0);
            }
            w.Write((byte)0);
        }
        w.Write((byte)0);
        using var f = new BinaryWriter(File.Create(path));
        f.Write(0x55aa1234u); f.Write(1u); f.Write((uint)tree.Length); f.Write(tree.ToArray());
    }

    static uint Crc32(byte[] data)
    {
        var crc = 0xffffffffu;
        foreach (var b in data)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++) crc = (crc >> 1) ^ (0xedb88320u & (uint)-(int)(crc & 1));
        }
        return ~crc;
    }

    internal static string Read(MountedFileSystem fs, string path) { using var s = fs.Open(path)!; return new StreamReader(s).ReadToEnd(); }

    internal static string Dir(string root, string rel, params (string File, string Text)[] files)
    {
        var d = Directory.CreateDirectory(Path.Combine(root, rel)).FullName;
        foreach (var (file, text) in files)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(d, file))!);
            File.WriteAllText(Path.Combine(d, file), text);
        }
        return d;
    }

    [Fact]
    public void DlcUpdateAndLanguageDirsMountInEngineOrder()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var mod = Dir(root.FullName, "game", ("gameinfo.txt", """
                "GameInfo" { game "Test" FileSystem { SteamAppId 1 SearchPaths { Game |gameinfo_path|. } } }
                """), ("cfg/a.cfg", "base"), ("cfg/only_base.cfg", "base"));
            WriteVpk(Path.Combine(mod, "pak01_dir.vpk"), ("scripts/s.txt", "base pak"));
            Dir(root.FullName, "game_dlc1", ("cfg/a.cfg", "dlc1"), ("cfg/b.cfg", "dlc1"));
            Dir(root.FullName, "game_dlc2", ("cfg/b.cfg", "dlc2"));
            WriteVpk(Path.Combine(root.FullName, "game_dlc2", "pak01_dir.vpk"), ("scripts/s.txt", "dlc2 pak"));
            Dir(root.FullName, "game_dlc3", ("dlc_disabled.txt", ""), ("cfg/b.cfg", "dlc3"));
            Dir(root.FullName, "game_dlc4", ("cfg/b.cfg", "dlc4 (after the disabled one, never probed)"));
            Dir(root.FullName, "update", ("cfg/a.cfg", "update"));
            Dir(root.FullName, "game_french", ("cfg/only_base.cfg", "french"));
            Dir(root.FullName, "game_dlc1_french", ("cfg/c.cfg", "dlc1 french"));

            var info = GameInfo.Load(Path.Combine(mod, "gameinfo.txt"));
            var profile = new GameProfile("test", "Test", GameInfoDialect.Modern, EngineBranch.Portal2, [], [])
            { Implicit = ImplicitMounts.Update | ImplicitMounts.Dlc | ImplicitMounts.LanguageDlc, ContentName = "game" };

            using (var fs = SearchPathResolver.Mount(info, root.FullName, profile))
            {
                Assert.Equal(["game_dlc2/pak01_dir.vpk", "game/pak01_dir.vpk", "update", "game_dlc2", "game_dlc1", "game"],
                    fs.Mounts.Select(m => m.Provider is VpkProvider ? Tail(m.Provider) : Tail(m.Provider, 1)));
                Assert.Equal("update", Read(fs, "cfg/a.cfg"));
                Assert.Equal("dlc2", Read(fs, "cfg/b.cfg"));
                Assert.Equal("dlc2 pak", Read(fs, "scripts/s.txt"));
                Assert.Equal("base", Read(fs, "cfg/only_base.cfg"));
                Assert.Null(fs.Find("cfg/c.cfg"));
            }

            // The language dir sits above its base dir and probes the _french DLC variant first.
            using (var fs = SearchPathResolver.Mount(info, root.FullName, profile, new MountOptions { Language = "French" }))
            {
                Assert.Equal(["update", "game_dlc1_french", "game_french", "game_dlc2", "game_dlc1", "game"],
                    fs.Mounts.Where(m => m.Provider is LooseDirectoryProvider).Select(m => Tail(m.Provider, 1)));
                Assert.Equal("french", Read(fs, "cfg/only_base.cfg"));
                Assert.Equal("dlc1 french", Read(fs, "cfg/c.cfg"));
            }

            // Without the profile flags only the listed dir (and its pak) mounts.
            using (var fs = SearchPathResolver.Mount(info, root.FullName, profile with { Implicit = ImplicitMounts.None }))
                Assert.Equal(["game/pak01_dir.vpk", "game"], fs.Mounts.Select(m => m.Provider is VpkProvider ? Tail(m.Provider) : Tail(m.Provider, 1)));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void AddonVpksMountFirstAndHonourAddonList()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var mod = Dir(root.FullName, "game", ("gameinfo.txt", """
                "GameInfo" { game "Test" FileSystem { SteamAppId 1 SearchPaths { Game |gameinfo_path|. Game hl2 } } }
                """), ("addonlist.txt", "\"AddonList\" { \"off.vpk\" \"0\" \"b.vpk\" \"1\" }"));
            WriteVpk(Path.Combine(mod, "pak01_dir.vpk"), ("models/m.mdl", "base"));
            Dir(root.FullName, "hl2", ("models/m.mdl", "hl2 loose"));
            Directory.CreateDirectory(Path.Combine(mod, "addons", "workshop"));
            WriteVpk(Path.Combine(mod, "addons", "b.vpk"), ("models/m.mdl", "addon b"));
            WriteVpk(Path.Combine(mod, "addons", "off.vpk"), ("models/m.mdl", "disabled"), ("models/off.mdl", "disabled"));
            WriteVpk(Path.Combine(mod, "addons", "workshop", "123.vpk"), ("models/w.mdl", "workshop"));

            var info = GameInfo.Load(Path.Combine(mod, "gameinfo.txt"));
            var profile = new GameProfile("test", "Test", GameInfoDialect.Modern, EngineBranch.Portal2, [], []) { Implicit = ImplicitMounts.Addons };
            using (var fs = SearchPathResolver.Mount(info, root.FullName, profile))
            {
                // Addons, then every pak, then loose dirs (VPKs before directories on this branch).
                Assert.Equal(["addons/b.vpk", "workshop/123.vpk", "game/pak01_dir.vpk", "root/game", "root/hl2"],
                    fs.Mounts.Select(m => Tail(m.Provider)).Select(t => t.StartsWith(root.Name) ? "root/" + t.Split('/')[1] : t));
                Assert.Equal("addon b", Read(fs, "models/m.mdl"));
                Assert.Equal("workshop", Read(fs, "models/w.mdl"));
                Assert.Null(fs.Find("models/off.mdl"));
            }
            using (var fs = SearchPathResolver.Mount(info, root.FullName, profile, new MountOptions { Addons = false }))
                Assert.Equal("base", Read(fs, "models/m.mdl"));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void Sdk2013SwapsEnglishPathsForTheLanguage()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var mod = Dir(root.FullName, "mod", ("gameinfo.txt", """
                "GameInfo" { game "Test" FileSystem { SteamAppId 1 SearchPaths {
                    game |gameinfo_path|vo_english
                    game |gameinfo_path|.
                } } }
                """));
            Dir(mod, "vo_english", ("sound/vo/a.wav", "en"));
            Dir(mod, "vo_german", ("sound/vo/a.wav", "de"));
            var info = GameInfo.Load(Path.Combine(mod, "gameinfo.txt"));
            var profile = GameProfiles.ByKey("hl2")!;
            using (var fs = SearchPathResolver.Mount(info, root.FullName, profile))
                Assert.Equal("en", Read(fs, "sound/vo/a.wav"));
            using (var fs = SearchPathResolver.Mount(info, root.FullName, profile, new MountOptions { Language = "german" }))
            {
                Assert.Equal("de", Read(fs, "sound/vo/a.wav"));
                Assert.Equal(["vo_german", "vo_english", "mod"], fs.Mounts.Select(m => Tail(m.Provider, 1)));
            }
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void Portal2ResolvesDlcMapsAndUpdateOverrides()
    {
        if (!File.Exists(Path.Combine(Common, "Portal 2", "portal2", "gameinfo.txt"))) return;
        using var fs = MountInstalled("Portal 2/portal2", "portal2");
        // gameinfo lists only |gameinfo_path|.; update, dlc2 and dlc1 are implicit and sit above portal2.
        Assert.Equal(["update", "portal2_dlc2", "portal2_dlc1", "portal2"],
            fs.Mounts.Where(m => m.Provider is LooseDirectoryProvider).Select(m => Tail(m.Provider, 1)));
        Assert.All(fs.Mounts.TakeWhile(m => m.Provider is VpkProvider), m => Assert.EndsWith("pak01_dir.vpk", m.Provider.Name));
        Assert.Equal("Portal 2/portal2_dlc1", Tail(fs.Find("maps/mp_coop_paint_conversion.bsp")!.Provider));
        Assert.Equal("Portal 2/portal2_dlc2", Tail(fs.Find("maps/puzzlemaker/newchamber.bsp")!.Provider));
        // glados.nut ships in both portal2/ and update/; the update copy wins.
        const string nut = "scripts/vscripts/choreo/glados.nut";
        Assert.Equal(2, fs.Mounts.Count(m => m.Provider.Exists(nut)));
        Assert.Equal("Portal 2/update", Tail(fs.Find(nut)!.Provider));
    }

    [Fact]
    public void InfraDlcModelsOverrideBaseAndLanguageTexturesMount()
    {
        if (!File.Exists(Path.Combine(Common, "infra", "infra", "gameinfo.txt"))) return;
        const string key = "models/items/keys_001.mdl";
        using (var fs = MountInstalled("infra/infra", "infra"))
        {
            Assert.Equal("infra_dlc1/pak01_dir.vpk", Tail(fs.Find(key)!.Provider));
            Assert.Contains(fs.Mounts, m => m.Provider.Name.Replace('\\', '/').EndsWith("infra/infra/pak01_dir.vpk") && m.Provider.Exists(key));
            Assert.Equal("infra/pak01_dir.vpk", Tail(fs.Find("materials/window/shop_window_001.vtf")!.Provider));
            Assert.DoesNotContain(fs.Mounts, m => m.Provider.Name.Contains("infra_german"));
        }
        if (!Directory.Exists(Path.Combine(Common, "infra", "infra_german"))) return;
        using (var fs = MountInstalled("infra/infra", "infra", new MountOptions { Language = "german" }))
        {
            // Engine order for a language: update, DLC and the language dir come from infra_german's own AddSearchPath, so dlc1 > german > infra.
            Assert.Equal(["infra_dlc1", "infra_german", "infra"],
                fs.Mounts.Where(m => m.Provider is LooseDirectoryProvider).Select(m => Tail(m.Provider, 1)));
            Assert.Equal("infra_german/pak01_dir.vpk", Tail(fs.Find("materials/window/shop_window_001.vtf")!.Provider));
            Assert.Equal("infra_dlc1/pak01_dir.vpk", Tail(fs.Find(key)!.Provider));
        }
    }

    [Fact]
    public void L4d2KeepsListedOrderAndMountsVpksBeforeLooseDirs()
    {
        if (!File.Exists(Path.Combine(Common, "Left 4 Dead 2", "left4dead2", "gameinfo.txt"))) return;
        using var fs = MountInstalled("Left 4 Dead 2/left4dead2", "l4d2");
        var vpks = fs.Mounts.TakeWhile(m => m.Provider is VpkProvider).Select(m => Tail(m.Provider)).ToList();
        Assert.Equal(["update/pak01_dir.vpk", "left4dead2_dlc3/pak01_dir.vpk", "left4dead2_dlc2/pak01_dir.vpk",
            "left4dead2_dlc1/pak01_dir.vpk", "left4dead2/pak01_dir.vpk"], vpks.Where(v => !v.StartsWith("addons/") && !v.StartsWith("workshop/")));
        Assert.All(fs.Mounts.Skip(vpks.Count), m => Assert.IsType<LooseDirectoryProvider>(m.Provider));
    }
}
