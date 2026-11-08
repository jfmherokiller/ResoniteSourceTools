namespace SourceFs;

/// <summary>Expands gameinfo search paths into mounts, following the engine rules each branch uses.</summary>
public static class SearchPathResolver
{
    /// <param name="baseDirectory">Folder holding the game exe (hl2.exe, portal2.exe...); search paths are relative to it.</param>
    /// <param name="profile">From <see cref="GameProfiles.Resolve"/>; null detects it from the gameinfo.</param>
    public static MountedFileSystem Mount(GameInfo info, string baseDirectory, GameProfile? profile = null)
    {
        var dialect = (profile ?? GameProfiles.Detect(info)).Dialect;
        var fs = new MountedFileSystem();
        // Keyed by the dir or _dir.vpk a provider reads: "|gameinfo_path|." and "infra" can name the same dir, and Revolution
        // lists pak01_dir.vpk that the Modern dir rule already mounted. Mount once at the first position, merge path IDs.
        var mounted = new Dictionary<string, IFileProvider>(StringComparer.OrdinalIgnoreCase);
        void AddOnce(string path, Func<IFileProvider> create, IReadOnlyList<string> ids, string origin)
        {
            var key = Path.TrimEndingDirectorySeparator(path);
            if (mounted.TryGetValue(key, out var existing)) { fs.AddPathIds(existing, ids); return; }
            var provider = create();
            mounted[key] = provider;
            fs.Add(provider, ids, origin);
        }

        foreach (var entry in info.SearchPaths)
        {
            if (entry.PathIds.Contains("gamebin")) continue;
            foreach (var target in Expand(entry.RawValue, info.GameInfoDirectory, baseDirectory))
                MountTarget(target, entry.PathIds, entry.RawValue, dialect, AddOnce);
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
            // custom/*: every subfolder and VPK, alphabetical. Numbered archives (x_000.vpk) belong to x_dir.vpk.
            var dir = full[..^2];
            if (!Directory.Exists(dir)) yield break;
            foreach (var e in Directory.EnumerateFileSystemEntries(dir).Order(StringComparer.OrdinalIgnoreCase))
                if (Directory.Exists(e) || (e.EndsWith(".vpk", StringComparison.OrdinalIgnoreCase) && !IsVpkArchive(e))) yield return e;
        }
        else yield return full;
    }

    static bool IsVpkArchive(string path) =>
        System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(path), @"_\d{3}\.vpk$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    static void MountTarget(string target, IReadOnlyList<string> ids, string origin, GameInfoDialect dialect,
        Action<string, Func<IFileProvider>, IReadOnlyList<string>, string> add)
    {
        if (target.EndsWith(".vpk", StringComparison.OrdinalIgnoreCase))
        {
            // "hl2_textures.vpk" refers to hl2_textures_dir.vpk + numbered archives.
            var dirVpk = target.EndsWith("_dir.vpk", StringComparison.OrdinalIgnoreCase) ? target : target[..^4] + "_dir.vpk";
            var path = File.Exists(dirVpk) ? dirVpk : File.Exists(target) ? target : null;
            if (path is not null) add(path, () => new VpkProvider(path), ids, origin);
            return;
        }
        if (!Directory.Exists(target)) return;

        if (dialect == GameInfoDialect.Modern)
        {
            // Portal 2/L4D2/CS:GO branch: a Game dir implicitly mounts its pakNN VPKs ahead of loose files
            // (INFRA keeps its maps in pak02_dir.vpk).
            // TODO verify against the engine: implicit <mod>_dlcN, <mod>_<language>, update/, and addons/ handling.
            foreach (var pak in Directory.EnumerateFiles(target, "pak*_dir.vpk").Order(StringComparer.OrdinalIgnoreCase))
                add(pak, () => new VpkProvider(pak), ids, origin + " (implicit " + Path.GetFileName(pak) + ")");
        }
        add(target, () => new LooseDirectoryProvider(target), ids, origin);
    }
}
