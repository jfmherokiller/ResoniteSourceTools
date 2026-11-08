using System.Collections.Concurrent;

namespace SourceFs;

/// <summary>
/// A loose content folder. Engine paths are case-insensitive; Linux filesystems (ntfs3 included) are not, so off Windows
/// lookups go through a lazily built per-directory index (lowercase name → on-disk name). Call <see cref="Refresh"/> after files change.
/// </summary>
public sealed class LooseDirectoryProvider : IFileProvider
{
    sealed class DirIndex(string fullPath)
    {
        public string FullPath { get; } = fullPath;
        public Dictionary<string, string> Files { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, string> Dirs { get; } = new(StringComparer.Ordinal);
    }

    static readonly EnumerationOptions Recursive = new() { RecurseSubdirectories = true, MatchCasing = MatchCasing.CaseInsensitive, IgnoreInaccessible = true };

    // Key: normalized (lowercase) relative directory, "" = root. Null value = no such directory.
    readonly ConcurrentDictionary<string, DirIndex?> index = new(StringComparer.Ordinal);

    public LooseDirectoryProvider(string root, bool? caseFolding = null)
    {
        Root = Path.GetFullPath(root);
        CaseFolding = caseFolding ?? !OperatingSystem.IsWindows();
    }

    public string Root { get; }
    public string Name => Root;

    /// <summary>True when lookups go through the case-folding index (default everywhere but Windows).</summary>
    public bool CaseFolding { get; }

    /// <summary>Drops the cached directory index (call after files were added/renamed on disk).</summary>
    public void Refresh() => index.Clear();

    /// <summary>On-disk full path for an engine path, or null when no file matches.</summary>
    public string? Resolve(string path)
    {
        var rel = SourcePath.Normalize(path);
        if (!CaseFolding)
        {
            var full = Path.Combine(Root, rel);
            return File.Exists(full) ? full : null;
        }
        var slash = rel.LastIndexOf('/');
        var dir = GetDir(slash < 0 ? "" : rel[..slash]);
        return dir is not null && dir.Files.TryGetValue(rel[(slash + 1)..], out var name) ? Path.Combine(dir.FullPath, name) : null;
    }

    public bool Exists(string path) => Resolve(path) is not null;
    public Stream? Open(string path) => Resolve(path) is { } full ? File.OpenRead(full) : null;

    public IEnumerable<string> Enumerate(string directory, string? extension = null)
    {
        var rel = SourcePath.Normalize(directory).TrimEnd('/');
        var dir = CaseFolding ? GetDir(rel)?.FullPath : Path.Combine(Root, rel);
        if (dir is null || !Directory.Exists(dir)) yield break;
        var pattern = extension is null ? "*" : "*." + extension.TrimStart('.');
        foreach (var f in Directory.EnumerateFiles(dir, pattern, Recursive))
            yield return SourcePath.Normalize(Path.GetRelativePath(Root, f));
    }

    DirIndex? GetDir(string rel) => index.GetOrAdd(rel, Build);

    DirIndex? Build(string rel)
    {
        string full;
        if (rel.Length == 0) full = Root;
        else
        {
            var slash = rel.LastIndexOf('/');
            var parent = GetDir(slash < 0 ? "" : rel[..slash]);
            if (parent is null || !parent.Dirs.TryGetValue(rel[(slash + 1)..], out var name)) return null;
            full = Path.Combine(parent.FullPath, name);
        }
        if (!Directory.Exists(full)) return null;

        var d = new DirIndex(full);
        // Names that differ only by case: keep the ordinal-first so the pick is stable.
        foreach (var e in new DirectoryInfo(full).EnumerateFileSystemInfos().OrderBy(e => e.Name, StringComparer.Ordinal))
            (e is DirectoryInfo ? d.Dirs : d.Files).TryAdd(e.Name.ToLowerInvariant(), e.Name);
        return d;
    }

    public void Dispose() { }
}
