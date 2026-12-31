using System.IO.Compression;
using System.Text;
using System.Text.Json;
using SourceImport;

/// <summary>Maps that broke are kept for the report, whatever broke them.</summary>
public sealed class FailedMapsTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("rst-failed-").FullName;
    public void Dispose() => Directory.Delete(root, true);
    string Folder => Path.Combine(root, "logs/samples/failed-maps");

    string Put(string file, byte[] data, bool game = true)
    {
        var path = Path.Combine(root, game ? "hl2" : "loose", "maps", file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (game) File.WriteAllText(Path.Combine(root, "hl2/gameinfo.txt"), "\"GameInfo\"\n{\n game \"T\"\n FileSystem\n {\n  SteamAppId 220\n  SearchPaths\n  {\n   game |gameinfo_path|.\n  }\n }\n}\n");
        File.WriteAllBytes(path, data);
        return path;
    }

    string Options(string map = "", string cache = "cache") => JsonSerializer.Serialize(new { CacheDirectory = Path.Combine(root, cache), SteamRoot = Path.Combine(root, "none"), Mounts = "", Map = map });

    static byte[] Unpack(string file) { using var z = new GZipStream(File.OpenRead(file), CompressionMode.Decompress); var m = new MemoryStream(); z.CopyTo(m); return m.ToArray(); }

    [Fact]
    public void KeepsTheMapOnceAndEveryCause()
    {
        var map = MapWorldTests.World(MapWorldTests.Worldspawn);
        var path = Put("good.bsp", map);
        Assert.StartsWith("kept good", FailedMaps.Keep(path, Options(), "its logic\n   stopped: boom").Replace("hl2_", ""));
        Assert.Contains("already kept", FailedMaps.Keep(path, Options(), "again"));
        Assert.Equal(map, Unpack(Path.Combine(Folder, "hl2_good.bsp.gz")));
        var lines = File.ReadAllLines(Path.Combine(Folder, "hl2_good.txt"));
        Assert.Equal(3, lines.Length);
        Assert.Contains($"{map.Length} bytes", lines[0]);
        Assert.EndsWith("its logic stopped: boom", lines[1]);
        Assert.EndsWith("again", lines[2]);
        // The map was changed since: the copy has to be of what failed last.
        byte[] other = [.. map, 1, 2, 3];
        Put("good.bsp", other);
        FailedMaps.Keep(path, Options(), "still");
        Assert.Equal(other, Unpack(Path.Combine(Folder, "hl2_good.bsp.gz")));
        Assert.DoesNotContain(Directory.GetFiles(Folder), f => f.EndsWith(".tmp"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // no game around it: nothing can be mounted
    public void KeepsWhatCantBeRead(bool game)
    {
        var junk = Encoding.ASCII.GetBytes("VBSP and then nothing");
        var path = Put("junk.bsp", junk, game);
        Assert.ThrowsAny<Exception>(() => DropImporter.ConvertJson(path, Options(), null));
        FailedMaps.Keep(path, Options(), "x");
        Assert.Equal(junk, Unpack(Assert.Single(Directory.GetFiles(Folder, "*junk.bsp.gz"))));
    }

    [Fact]
    public void KeepsTheNextMapWhenThatIsTheOne()
    {
        var path = Put("first.bsp", MapWorldTests.World(MapWorldTests.Worldspawn));
        Put("second.bsp", MapWorldTests.World(MapWorldTests.Worldspawn + """{ "classname" "info_target" }"""));
        FailedMaps.Keep(path, Options("second"), "x");
        Assert.EndsWith("hl2_second.bsp.gz", Assert.Single(Directory.GetFiles(Folder, "*.gz")));
    }

    [Fact]
    public void KeepsOnlyTheLastTwo()
    {
        foreach (var n in new[] { "a", "b", "c" })
        {
            FailedMaps.Keep(Put(n + ".bsp", MapWorldTests.World(MapWorldTests.Worldspawn)), Options(), "x");
            foreach (var f in Directory.GetFiles(Folder)) File.SetLastWriteTimeUtc(f, File.GetLastWriteTimeUtc(f).AddMinutes(-1));
        }
        Assert.Equal(["hl2_b.bsp.gz", "hl2_b.txt", "hl2_c.bsp.gz", "hl2_c.txt"], Directory.GetFiles(Folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void LeavesEverythingElseAlone()
    {
        Assert.Equal("", FailedMaps.Keep(Path.Combine(root, "gone.bsp"), Options(), "x"));
        Assert.Equal("", FailedMaps.Keep(Path.Combine(root, "a.mdl"), Options(), "x"));
        Assert.Equal("", FailedMaps.Keep(Put("good.bsp", MapWorldTests.World(MapWorldTests.Worldspawn)), Options("../../etc/passwd"), "x"));
        Assert.Equal("", FailedMaps.Keep(Put("good.bsp", MapWorldTests.World(MapWorldTests.Worldspawn)), Options(cache: "elsewhere"), "x")); // not the mod's own folder
        Assert.False(Directory.Exists(Folder));
        Assert.NotEqual("", FailedMaps.Keep("x.bsp", "{ not json", "x")); // says so, doesn't throw
    }
}
