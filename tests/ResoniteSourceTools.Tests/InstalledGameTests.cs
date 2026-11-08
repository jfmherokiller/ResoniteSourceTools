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

    [Fact]
    public void InfraMountsImplicitPak02MapsOnce()
    {
        var gi = Path.Combine(Common, "infra", "infra", "gameinfo.txt");
        if (!File.Exists(gi)) return;
        using var fs = SearchPathResolver.Mount(GameInfo.Load(gi), Path.Combine(Common, "infra"), GameInfoDialect.Modern);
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
        using var fs = SearchPathResolver.Mount(info, Path.Combine(Common, "Half-Life 2"), GameInfoDialect.Sdk2013);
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
