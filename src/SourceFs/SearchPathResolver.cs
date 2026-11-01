namespace SourceFs;

/// <summary>Expands gameinfo search paths into mounts, following the engine rules each branch uses.</summary>
public static class SearchPathResolver
{
    /// <param name="baseDirectory">Folder holding the game exe (hl2.exe, portal2.exe...); search paths are relative to it.</param>
    public static MountedFileSystem Mount(GameInfo info, string baseDirectory, GameInfoDialect dialect)
    {
        var fs = new MountedFileSystem();
        foreach (var entry in info.SearchPaths)
        {
            if (entry.PathIds.Contains("gamebin")) continue;
            foreach (var target in Expand(entry.RawValue, info.GameInfoDirectory, baseDirectory))
                MountTarget(fs, target, entry.PathIds, entry.RawValue, dialect);
        }
        return fs;
    }

    static IEnumerable<string> Expand(string raw, string gameInfoDir, string baseDir)
    {
        var v = raw.Replace('\\', '/');
        string root;
        if (v.StartsWith("|gameinfo_path|", StringComparison.OrdinalIgnoreCase)) { root = gameInfoDir; v = v["|gameinfo_path|".Length..]; }
        // SDK 2013: "all source engine paths" = the base dir plus mounted app dirs; the base dir covers local installs.
        else if (v.StartsWith("|all_source_engine_paths|", StringComparison.OrdinalIgnoreCase)) { root = baseDir; v = v["|all_source_engine_paths|".Length..]; }
        else root = baseDir;

        var full = Path.GetFullPath(Path.Combine(root, v.TrimStart('/')));
        if (v.EndsWith("/*"))
        {
            // custom/*: every subfolder and VPK, alphabetical.
            var dir = full[..^2];
            if (!Directory.Exists(dir)) yield break;
            foreach (var e in Directory.EnumerateFileSystemEntries(dir).Order(StringComparer.OrdinalIgnoreCase))
                if (Directory.Exists(e) || e.EndsWith(".vpk", StringComparison.OrdinalIgnoreCase)) yield return e;
        }
        else yield return full;
    }

    static void MountTarget(MountedFileSystem fs, string target, IReadOnlyList<string> ids, string origin, GameInfoDialect dialect)
    {
        if (target.EndsWith(".vpk", StringComparison.OrdinalIgnoreCase))
        {
            // "hl2_textures.vpk" refers to hl2_textures_dir.vpk + numbered archives.
            var dirVpk = target.EndsWith("_dir.vpk", StringComparison.OrdinalIgnoreCase) ? target : target[..^4] + "_dir.vpk";
            var path = File.Exists(dirVpk) ? dirVpk : File.Exists(target) ? target : null;
            if (path is not null) fs.Add(new VpkProvider(path), ids, origin);
            return;
        }
        if (!Directory.Exists(target)) return;

        if (dialect == GameInfoDialect.Modern)
        {
            // Portal 2/L4D2/CS:GO branch: a Game dir implicitly mounts its pak01 VPK ahead of loose files.
            // TODO verify against the engine: implicit <mod>_dlcN, update/, and addons/ handling.
            var pak = Path.Combine(target, "pak01_dir.vpk");
            if (File.Exists(pak)) fs.Add(new VpkProvider(pak), ids, origin + " (implicit pak01)");
        }
        fs.Add(new LooseDirectoryProvider(target), ids, origin);
    }
}
