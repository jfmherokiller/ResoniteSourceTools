namespace SourceFs;

/// <summary>
/// Finds the on-disk path for an engine-cased name (gameinfo search paths, DLC dirs, VPK names). The exact path wins; with
/// case folding (default everywhere but Windows) missing components below the deepest existing ancestor match case-insensitively.
/// </summary>
public static class PhysicalPath
{
    /// <summary>Case folding default: Windows filesystems already ignore case.</summary>
    public static bool DefaultCaseFolding => !OperatingSystem.IsWindows();

    /// <summary>Comparer for resolved physical paths: ordinal when the filesystem is case-sensitive.</summary>
    public static StringComparer Comparer(bool caseFolding) => caseFolding ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

    /// <summary>On-disk directory, or null. <paramref name="warn"/> gets a message when several case variants match.</summary>
    public static string? Directory(string path, bool? caseFolding = null, Action<string>? warn = null) => Resolve(path, true, caseFolding, warn);

    /// <summary>On-disk file, or null. <paramref name="warn"/> gets a message when several case variants match.</summary>
    public static string? File(string path, bool? caseFolding = null, Action<string>? warn = null) => Resolve(path, false, caseFolding, warn);

    static string? Resolve(string path, bool dir, bool? caseFolding, Action<string>? warn)
    {
        var full = Path.GetFullPath(path);
        if (Path.GetPathRoot(full) != full) full = Path.TrimEndingDirectorySeparator(full);
        if (Exists(full, dir)) return full;
        if (!(caseFolding ?? DefaultCaseFolding)) return null;

        // Components below the deepest ancestor that exists exactly; exact ancestors are never second-guessed.
        var missing = new List<string>();
        var cur = full;
        while (!System.IO.Directory.Exists(cur))
        {
            if (Path.GetDirectoryName(cur) is not { } parent) return null;
            missing.Insert(0, Path.GetFileName(cur));
            cur = parent;
        }
        var found = new List<string>();
        Walk(cur, missing, 0, dir, found);
        if (found.Count > 1)
            warn?.Invoke($"{full}: {found.Count} case variants on disk ({string.Join(", ", found)}); using {found[0]}");
        return found.Count > 0 ? found[0] : null;
    }

    // Every case-insensitive match of parts[i..] under dir, ordinal order (the same pick LooseDirectoryProvider makes).
    static void Walk(string dir, List<string> parts, int i, bool wantDir, List<string> found)
    {
        var last = i == parts.Count - 1;
        IEnumerable<string> names;
        try { names = System.IO.Directory.EnumerateFileSystemEntries(dir).Select(Path.GetFileName).OfType<string>().ToList(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
        foreach (var name in names.Where(n => string.Equals(n, parts[i], StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal))
        {
            var next = Path.Combine(dir, name);
            if (last) { if (Exists(next, wantDir)) found.Add(next); }
            else if (System.IO.Directory.Exists(next)) Walk(next, parts, i + 1, wantDir, found);
        }
    }

    static bool Exists(string path, bool dir) => dir ? System.IO.Directory.Exists(path) : System.IO.File.Exists(path);
}
