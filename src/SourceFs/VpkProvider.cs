using ValvePak;

namespace SourceFs;

/// <summary>VPK v1/v2 (pass the *_dir.vpk or a single-file VPK).</summary>
public sealed class VpkProvider : IFileProvider
{
    readonly Package package = new();
    public string Name { get; }
    public uint Version => package.Version;

    public VpkProvider(string path)
    {
        Name = path;
        package.Read(path);
    }

    public bool Exists(string path) => package.FindEntry(SourcePath.Normalize(path)) is not null;

    public Stream? Open(string path)
    {
        var entry = package.FindEntry(SourcePath.Normalize(path));
        if (entry is null) return null;
        package.ReadEntry(entry, out byte[] data);
        return new MemoryStream(data, writable: false);
    }

    public IEnumerable<string> Enumerate(string directory, string? extension = null)
    {
        var dir = SourcePath.Normalize(directory).TrimEnd('/');
        foreach (var (ext, list) in package.Entries ?? [])
        {
            if (extension is not null && !string.Equals(ext, extension.TrimStart('.'), StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var e in list)
            {
                var full = SourcePath.Normalize(e.GetFullPath());
                if (dir.Length == 0 || full.StartsWith(dir + "/")) yield return full;
            }
        }
    }

    public void Dispose() => package.Dispose();
}
