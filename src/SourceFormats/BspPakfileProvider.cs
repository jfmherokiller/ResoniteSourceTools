using System.IO.Compression;
using SourceFs;

namespace SourceFormats;

/// <summary>
/// The BSP pakfile lump (40): a zip of map-specific content (cubemap VTFs, patched VMTs, custom models).
/// Zip offsets are lump-relative, so the lump bytes form a self-contained archive. Mount with <see cref="MountMap"/>.
/// </summary>
public sealed class BspPakfileProvider : IFileProvider
{
    readonly ZipArchive zip;
    readonly Dictionary<string, ZipArchiveEntry> entries = new(StringComparer.Ordinal);
    readonly Lock gate = new();

    public string Name { get; }
    public int Count => entries.Count;

    public BspPakfileProvider(byte[] lump, string name)
    {
        Name = name;
        zip = new ZipArchive(new MemoryStream(lump, writable: false), ZipArchiveMode.Read);
        foreach (var e in zip.Entries)
            if (!e.FullName.EndsWith('/')) entries.TryAdd(SourcePath.Normalize(e.FullName), e);
    }

    /// <summary>Reads lump 40 from a whole-BSP stream (layout per <see cref="BspProbe"/>). Null when the map has no pakfile.</summary>
    public static BspPakfileProvider? FromBsp(Stream bsp, string name)
    {
        bsp.Position = 0;
        var info = BspProbe.Read(bsp);
        var lump = info.Lumps[BspProbe.PakfileLump];
        if (lump.Length <= 0) return null;
        // vbsp never LZMA-compresses the pakfile (it is the one exempt lump); fail loudly if a branch does.
        if (lump.FourCC != 0) throw new NotSupportedException($"{name}: compressed pakfile lump");
        if ((long)lump.Offset + lump.Length > bsp.Length) throw new InvalidDataException($"{name}: pakfile lump past end of file");
        var data = new byte[lump.Length];
        bsp.Position = lump.Offset;
        bsp.ReadExactly(data);
        return new BspPakfileProvider(data, name);
    }

    /// <summary>
    /// Opens <paramref name="mapPath"/> through <paramref name="fs"/> and pushes its pakfile to the front of "GAME"
    /// (SDK 2013 modelloader.cpp: AddSearchPath(bsp, "GAME", PATH_ADD_TO_HEAD)), plus a "bsp" ID for pakfile-only lookups. Dispose the result to unmount when the map unloads. Null when the map is missing or has no pakfile.
    /// </summary>
    public static IDisposable? MountMap(MountedFileSystem fs, string mapPath, IEnumerable<string>? pathIds = null)
    {
        using var raw = fs.Open(mapPath);
        if (raw is null) return null;
        using var seekable = raw.CanSeek ? null : new MemoryStream();
        if (seekable is not null) { raw.CopyTo(seekable); seekable.Position = 0; }
        var pak = FromBsp(seekable ?? raw, SourcePath.Normalize(mapPath) + " (pakfile)");
        if (pak is null) return null;
        fs.AddFirst(pak, pathIds ?? ["game", "bsp"], pak.Name);
        return new Unmount(fs, pak);
    }

    sealed class Unmount(MountedFileSystem fs, BspPakfileProvider pak) : IDisposable
    {
        public void Dispose() { if (fs.Remove(pak)) pak.Dispose(); }
    }

    public bool Exists(string path) => entries.ContainsKey(SourcePath.Normalize(path));

    public Stream? Open(string path)
    {
        if (!entries.TryGetValue(SourcePath.Normalize(path), out var e)) return null;
        // Entries share the archive stream, so copy out under a lock.
        lock (gate)
        {
            var ms = new MemoryStream((int)e.Length);
            using (var s = e.Open()) s.CopyTo(ms);
            ms.Position = 0;
            return ms;
        }
    }

    public IEnumerable<string> Enumerate(string directory, string? extension = null)
    {
        var dir = SourcePath.Normalize(directory).TrimEnd('/');
        var ext = extension is null ? null : "." + extension.TrimStart('.').ToLowerInvariant();
        foreach (var p in entries.Keys)
            if ((dir.Length == 0 || p.StartsWith(dir + "/", StringComparison.Ordinal)) && (ext is null || p.EndsWith(ext, StringComparison.Ordinal)))
                yield return p;
    }

    public void Dispose() => zip.Dispose();
}
