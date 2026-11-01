using SourceFs;

public class MountedFileSystemTests
{
    [Fact]
    public void NormalizesLikeTheEngine() =>
        Assert.Equal("materials/brick/wall.vmt", SourcePath.Normalize(@"\\Materials\Brick//Wall.VMT"));

    [Fact]
    public void FirstMountWinsAndAddFirstOverrides()
    {
        var a = Directory.CreateTempSubdirectory(); var b = Directory.CreateTempSubdirectory(); var c = Directory.CreateTempSubdirectory();
        try
        {
            foreach (var (d, text) in new[] { (a, "a"), (b, "b"), (c, "c") })
            {
                Directory.CreateDirectory(Path.Combine(d.FullName, "scripts"));
                File.WriteAllText(Path.Combine(d.FullName, "scripts", "x.txt"), text);
            }
            using var fs = new MountedFileSystem();
            fs.Add(new LooseDirectoryProvider(a.FullName), ["game"], "a");
            fs.Add(new LooseDirectoryProvider(b.FullName), ["game"], "b");
            Assert.Equal("a", Read(fs, "Scripts/X.txt"));

            fs.AddFirst(new LooseDirectoryProvider(c.FullName), ["game"], "pakfile");
            Assert.Equal("c", Read(fs, "scripts/x.txt"));
            Assert.Single(fs.Enumerate("scripts"));
        }
        finally { a.Delete(true); b.Delete(true); c.Delete(true); }
    }

    static string Read(MountedFileSystem fs, string path)
    {
        using var s = fs.Open(path)!;
        return new StreamReader(s).ReadToEnd();
    }
}
