using System.IO.Compression;
using System.Text;
using SourceFormats;
using SourceFs;

/// <summary>Pakfile (lump 40) provider on synthetic BSPs, plus case-folding loose lookups. No game install needed.</summary>
public class PakfileAndCaseTests
{
    // Minimal VBSP: header, entity lump "{ }", lump 40 = a zip with one patched VMT.
    static byte[] SyntheticBsp(int version, BspLumpLayout layout)
    {
        var zipBytes = new MemoryStream();
        using (var zip = new ZipArchive(zipBytes, ZipArchiveMode.Create, leaveOpen: true))
        {
            using (var w = new StreamWriter(zip.CreateEntry("Materials/Maps/Test/Wall_1_2_3.vmt", CompressionLevel.NoCompression).Open()))
                w.Write("patch { include \"materials/brick/wall.vmt\" }");
            using (var w = zip.CreateEntry("materials/maps/test/c1_2_3.vtf", CompressionLevel.NoCompression).Open())
                w.Write("VTF\0"u8);
        }
        var entities = "{\n\"classname\" \"worldspawn\"\n}\n\0"u8.ToArray();
        var pak = zipBytes.ToArray();

        const int headerSize = 8 + BspProbe.LumpCount * 16 + 4;
        var ms = new MemoryStream();
        var bw = new BinaryWriter(ms);
        bw.Write("VBSP"u8); bw.Write(version);
        for (var i = 0; i < BspProbe.LumpCount; i++)
        {
            var (ofs, len) = i switch { 0 => (headerSize, entities.Length), BspProbe.PakfileLump => (headerSize + entities.Length, pak.Length), _ => (0, 0) };
            if (layout == BspLumpLayout.Standard) { bw.Write(ofs); bw.Write(len); bw.Write(0); }
            else { bw.Write(0); bw.Write(ofs); bw.Write(len); }
            bw.Write(0);
        }
        bw.Write(1); bw.Write(entities); bw.Write(pak);
        return ms.ToArray();
    }

    [Theory]
    [InlineData(20, BspLumpLayout.Standard)]
    [InlineData(21, BspLumpLayout.VersionFirst)]
    public void PakfileReadsLumpForEitherLayout(int version, BspLumpLayout layout)
    {
        using var s = new MemoryStream(SyntheticBsp(version, layout));
        Assert.Equal(layout, BspProbe.Read(s).Layout);
        using var pak = BspPakfileProvider.FromBsp(s, "test")!;
        Assert.Equal(2, pak.Count);
        Assert.True(pak.Exists("MATERIALS\\maps\\test\\wall_1_2_3.VMT"));
        Assert.Equal(["materials/maps/test/c1_2_3.vtf"], pak.Enumerate("materials/maps", "vtf"));
        using var r = new StreamReader(pak.Open("materials/maps/test/wall_1_2_3.vmt")!);
        Assert.StartsWith("patch", r.ReadToEnd());
    }

    [Fact]
    public void MountMapOverridesThenUnmounts()
    {
        var game = Directory.CreateTempSubdirectory();
        try
        {
            Directory.CreateDirectory(Path.Combine(game.FullName, "maps"));
            File.WriteAllBytes(Path.Combine(game.FullName, "maps", "test.bsp"), SyntheticBsp(20, BspLumpLayout.Standard));
            Directory.CreateDirectory(Path.Combine(game.FullName, "materials", "maps", "test"));
            File.WriteAllText(Path.Combine(game.FullName, "materials", "maps", "test", "wall_1_2_3.vmt"), "loose");

            using var fs = new MountedFileSystem();
            fs.Add(new LooseDirectoryProvider(game.FullName), ["game", "mod"], "game");
            var map = BspPakfileProvider.MountMap(fs, "maps/test.bsp")!;
            Assert.IsType<BspPakfileProvider>(fs.Mounts[0].Provider);
            Assert.IsType<BspPakfileProvider>(fs.Find("materials/maps/test/wall_1_2_3.vmt")!.Provider);
            Assert.True(fs.Find("materials/maps/test/c1_2_3.vtf", "bsp") is not null);
            Assert.Null(fs.Find("materials/maps/test/wall_1_2_3.vmt", "mod")!.Provider as BspPakfileProvider);

            map.Dispose();
            Assert.Single(fs.Mounts);
            Assert.Null(fs.Find("materials/maps/test/c1_2_3.vtf"));
        }
        finally { game.Delete(true); }
    }

    [Fact]
    public void MountMapReturnsNullWithoutPakfileOrMap()
    {
        using var fs = new MountedFileSystem();
        Assert.Null(BspPakfileProvider.MountMap(fs, "maps/missing.bsp"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(null)] // OS default: index off Windows, the case-insensitive FS on Windows
    public void LooseLookupIgnoresCase(bool? caseFolding)
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var dir = Directory.CreateDirectory(Path.Combine(root.FullName, "Materials", "Brick"));
            File.WriteAllText(Path.Combine(dir.FullName, "Wall.VMT"), "wall");
            File.WriteAllText(Path.Combine(dir.FullName, "Wall.vtf"), "tex");
            var p = new LooseDirectoryProvider(root.FullName, caseFolding);

            Assert.True(p.Exists("materials/brick/wall.vmt"));
            Assert.False(p.Exists("materials/brick/nope.vmt"));
            Assert.False(p.Exists("materials/nope/wall.vmt"));
            using (var s = new StreamReader(p.Open("MATERIALS\\BRICK\\WALL.vmt")!)) Assert.Equal("wall", s.ReadToEnd());
            Assert.Equal(["materials/brick/wall.vmt"], p.Enumerate("materials/BRICK", "vmt"));
            Assert.Equal(2, p.Enumerate("MATERIALS").Count());
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void CaseFoldingIndexIsCachedUntilRefresh()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var dir = Directory.CreateDirectory(Path.Combine(root.FullName, "Scripts"));
            File.WriteAllText(Path.Combine(dir.FullName, "A.txt"), "a");
            var p = new LooseDirectoryProvider(root.FullName, caseFolding: true);
            Assert.True(p.Exists("scripts/a.txt"));

            File.WriteAllText(Path.Combine(dir.FullName, "B.txt"), "b");
            Assert.False(p.Exists("scripts/b.txt")); // served from the cached index
            p.Refresh();
            Assert.True(p.Exists("scripts/b.txt"));
            Assert.EndsWith(Path.Combine("Scripts", "B.txt"), p.Resolve("SCRIPTS/b.TXT"));
        }
        finally { root.Delete(true); }
    }
}
