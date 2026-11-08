using SourceFormats;
using SourceFs;

/// <summary>Checks against locally installed games; each test is a no-op when its game isn't installed.</summary>
public class InstalledGameTests
{
    // Same disk on both OSes: E:\ on Windows, /mnt/steamdrive on Linux.
    static readonly string Common = Environment.GetEnvironmentVariable("SOURCE_GAMES_DIR")
        ?? (OperatingSystem.IsWindows() ? @"E:\SteamLibrary\steamapps\common" : "/mnt/steamdrive/SteamLibrary/steamapps/common");

    [Theory]
    [InlineData("Half-Life 2/hl2/maps/background01.bsp", 20, BspLumpLayout.Standard, 6)]
    [InlineData("Left 4 Dead 2/left4dead2/maps/c1m1_hotel.bsp", 21, BspLumpLayout.VersionFirst, 9)]
    [InlineData("Portal 2/portal2/maps/e1912.bsp", 21, BspLumpLayout.Standard, 9)]
    [InlineData("Portal Revolution/revolution/maps/menu_act1.bsp", 25, BspLumpLayout.Standard, 13)]
    public void BspProbeDetectsBranch(string relative, int version, BspLumpLayout layout, int sprp)
    {
        var path = Path.Combine(Common, relative);
        if (!File.Exists(path)) return;
        using var s = File.OpenRead(path);
        var info = BspProbe.Read(s);
        Assert.Equal((version, layout, sprp), (info.Version, info.Layout, info.StaticPropVersion));
    }

    // Every installed map's pakfile holds its cubemaps under materials/maps/<map>/ (cubemapdefault.vtf + c<x>_<y>_<z>.vtf).
    [Theory]
    [InlineData("Half-Life 2/hl2/maps/d1_trainstation_01.bsp")]
    [InlineData("Left 4 Dead 2/left4dead2/maps/c1m1_hotel.bsp")] // version-first lump_t
    [InlineData("Portal 2/portal2/maps/e1912.bsp")]
    [InlineData("Portal Revolution/revolution/maps/menu_act1.bsp")] // v25
    public void PakfileHoldsCubemaps(string relative)
    {
        var path = Path.Combine(Common, relative);
        if (!File.Exists(path)) return;
        using var s = File.OpenRead(path);
        using var pak = BspPakfileProvider.FromBsp(s, relative)!;
        var dir = "materials/maps/" + Path.GetFileNameWithoutExtension(path);
        Assert.True(pak.Exists(dir + "/cubemapdefault.vtf"));
        Assert.Contains(pak.Enumerate(dir, "vtf"), f => Path.GetFileName(f).StartsWith('c') && f.EndsWith(".vtf"));
        Assert.NotEmpty(pak.Enumerate(dir, "vmt"));
    }

    [Fact]
    public void Hl2MapPakfileOverridesWithPatchedVmts()
    {
        var gi = Path.Combine(Common, "Half-Life 2", "hl2", "gameinfo.txt");
        if (!File.Exists(gi)) return;
        using var fs = SearchPathResolver.Mount(GameInfo.Load(gi), Path.Combine(Common, "Half-Life 2"), GameProfiles.ByKey("hl2"));
        var before = fs.Mounts.Count;
        using (BspPakfileProvider.MountMap(fs, "maps/d1_trainstation_01.bsp"))
        {
            const string vmt = "materials/maps/d1_trainstation_01/brick/brickwall034b_-7104_-1440_736.vmt";
            Assert.IsType<BspPakfileProvider>(fs.Find(vmt)!.Provider);
            using var r = new StreamReader(fs.Open(vmt)!);
            var text = r.ReadToEnd();
            Assert.Contains("patch", text, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("include", text, StringComparison.OrdinalIgnoreCase);
        }
        Assert.Equal(before, fs.Mounts.Count);
    }

    [Fact]
    public void InfraMapPakfileLoadsFromPak02()
    {
        var gi = Path.Combine(Common, "infra", "infra", "gameinfo.txt");
        if (!File.Exists(gi)) return;
        using var fs = SearchPathResolver.Mount(GameInfo.Load(gi), Path.Combine(Common, "infra"), GameProfiles.ByKey("infra"));
        using var map = BspPakfileProvider.MountMap(fs, "maps/infra_c1_m1_office.bsp");
        Assert.NotNull(map);
        Assert.IsType<BspPakfileProvider>(fs.Mounts[0].Provider);
        var cubemaps = fs.Enumerate("materials/maps/infra_c1_m1_office", "vtf").ToList();
        Assert.Contains("materials/maps/infra_c1_m1_office/cubemapdefault.vtf", cubemaps);
        Assert.True(cubemaps.Count > 1);
        Assert.IsType<BspPakfileProvider>(fs.Find(cubemaps[0])!.Provider);
    }

    [Fact]
    public void LooseLookupFindsMixedCaseInstallFiles()
    {
        // INFRA ships resource/BaseActionPauseDialog.res; the engine asks for lowercase paths (ntfs3 on Linux is case-sensitive).
        var dir = Path.Combine(Common, "infra", "infra");
        if (!File.Exists(Path.Combine(dir, "resource", "BaseActionPauseDialog.res"))) return;
        var p = new LooseDirectoryProvider(dir);
        Assert.True(p.Exists("resource/baseactionpausedialog.res"));
        Assert.Contains("resource/baseactionpausedialog.res", p.Enumerate("RESOURCE", "RES"));
    }

    [Fact]
    public void InfraMountsImplicitPak02MapsOnce()
    {
        var gi = Path.Combine(Common, "infra", "infra", "gameinfo.txt");
        if (!File.Exists(gi)) return;
        using var fs = SearchPathResolver.Mount(GameInfo.Load(gi), Path.Combine(Common, "infra"), GameProfiles.ByKey("infra"));
        Assert.Equal(fs.Mounts.Count, fs.Mounts.Select(m => m.Provider.Name).Distinct().Count());
        Assert.EndsWith("pak02_dir.vpk", fs.Find("maps/infra_c1_m1_office.bsp")!.Provider.Name);
    }

    [Fact]
    public void Hl2GameInfoMountsVpksAndFindsAModel()
    {
        var gi = Path.Combine(Common, "Half-Life 2", "hl2", "gameinfo.txt");
        if (!File.Exists(gi)) return;
        var info = GameInfo.Load(gi);
        Assert.Equal(220, info.SteamAppId);
        using var fs = SearchPathResolver.Mount(info, Path.Combine(Common, "Half-Life 2"), GameProfiles.ByKey("hl2"));
        Assert.Contains(fs.Mounts, m => m.Provider is VpkProvider);
        // "mod" (|gameinfo_path|.) and "game" (hl2) name the same dir; both IDs must reach it.
        Assert.Contains(fs.Mounts, m => m.Provider is LooseDirectoryProvider l && l.Root.EndsWith("hl2") && m.PathIds.Contains("game") && m.PathIds.Contains("mod"));
        var hit = fs.Find("models/props_c17/oildrum001.mdl");
        Assert.NotNull(hit);
        using var stream = fs.Open("models/props_c17/oildrum001.mdl")!;
        var header = new byte[8]; stream.ReadExactly(header);
        Assert.Equal(44, HeaderProbes.MdlVersion(header));
    }
}
