namespace SourceFs;

public sealed class LooseDirectoryProvider(string root) : IFileProvider
{
    public string Root { get; } = Path.GetFullPath(root);
    public string Name => Root;

    // Windows installs are case-insensitive; Linux installs need a case-folding lookup (TODO when targeting Proton/Linux).
    string Full(string path) => Path.Combine(Root, SourcePath.Normalize(path));

    public bool Exists(string path) => File.Exists(Full(path));
    public Stream? Open(string path) => Exists(path) ? File.OpenRead(Full(path)) : null;

    public IEnumerable<string> Enumerate(string directory, string? extension = null)
    {
        var dir = Full(directory);
        if (!Directory.Exists(dir)) yield break;
        foreach (var f in Directory.EnumerateFiles(dir, extension is null ? "*" : "*." + extension.TrimStart('.'), SearchOption.AllDirectories))
            yield return SourcePath.Normalize(Path.GetRelativePath(Root, f));
    }

    public void Dispose() { }
}
