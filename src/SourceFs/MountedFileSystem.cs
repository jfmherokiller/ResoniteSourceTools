namespace SourceFs;

/// <summary>Ordered search paths, first match wins (IFileSystem semantics). Path IDs mirror gameinfo keys ("game", "mod", "platform").</summary>
public sealed class MountedFileSystem : IDisposable
{
    public sealed record Mount(IFileProvider Provider, IReadOnlySet<string> PathIds, string Origin);

    readonly List<Mount> mounts = [];
    readonly List<string> warnings = [];
    public IReadOnlyList<Mount> Mounts => mounts;

    /// <summary>Mount-time problems that didn't stop mounting (e.g. ambiguous case variants of a search path).</summary>
    public IReadOnlyList<string> Warnings => warnings;

    /// <summary>Records a mount warning once.</summary>
    public void AddWarning(string warning) { if (!warnings.Contains(warning)) warnings.Add(warning); }

    public void Add(IFileProvider provider, IEnumerable<string> pathIds, string origin) =>
        mounts.Add(new(provider, new HashSet<string>(pathIds, StringComparer.OrdinalIgnoreCase), origin));

    /// <summary>Highest priority, e.g. a loaded map's pakfile.</summary>
    public void AddFirst(IFileProvider provider, IEnumerable<string> pathIds, string origin) =>
        mounts.Insert(0, new(provider, new HashSet<string>(pathIds, StringComparer.OrdinalIgnoreCase), origin));

    public void AddPathIds(IFileProvider provider, IEnumerable<string> pathIds)
    {
        for (var i = 0; i < mounts.Count; i++)
            if (mounts[i].Provider == provider)
                mounts[i] = mounts[i] with { PathIds = new HashSet<string>(mounts[i].PathIds.Concat(pathIds), StringComparer.OrdinalIgnoreCase) };
    }

    public bool Remove(IFileProvider provider) => mounts.RemoveAll(m => m.Provider == provider) > 0;

    IEnumerable<Mount> For(string? pathId) => pathId is null ? mounts : mounts.Where(m => m.PathIds.Contains(pathId));

    public Mount? Find(string path, string? pathId = "game") => For(pathId).FirstOrDefault(m => m.Provider.Exists(path));

    public Stream? Open(string path, string? pathId = "game")
    {
        foreach (var m in For(pathId))
            if (m.Provider.Open(path) is { } s) return s;
        return null;
    }

    /// <summary>Union of all mounts, deduplicated; the first provider wins for each path.</summary>
    public IEnumerable<string> Enumerate(string directory, string? extension = null, string? pathId = "game")
    {
        var seen = new HashSet<string>();
        foreach (var m in For(pathId))
            foreach (var f in m.Provider.Enumerate(directory, extension))
                if (seen.Add(f)) yield return f;
    }

    public void Dispose()
    {
        foreach (var m in mounts) m.Provider.Dispose();
        mounts.Clear();
    }
}
