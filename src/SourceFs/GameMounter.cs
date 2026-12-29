namespace SourceFs;

/// <summary>Outcome of one cross-game mount; failures are reported here instead of thrown.</summary>
public enum MountStatus { Mounted, Disabled, NotInstalled, NotFound, Unknown, Failed }

public sealed record MountResult(string Name, MountStatus Status, string? Path = null, int SearchPaths = 0, string? Message = null)
{
    public override string ToString() =>
        $"{Name}: {Status}{(SearchPaths > 0 ? $" ({SearchPaths} search paths)" : "")}{(Path is null ? "" : $" {Path}")}{(Message is null ? "" : $" - {Message}")}";
}

/// <summary>Mounts other games' content below a game's own search paths, like GMod's mounted games (path IDs "game" + the mount name).</summary>
public static class GameMounter
{
    // Content dir per AppId inside the app's install. Several apps share one install (HL2 220/340/380/420 → "Half-Life 2").
    public static readonly IReadOnlyDictionary<int, string> ContentDirs = new Dictionary<int, string>
    {
        [220] = "hl2", [240] = "cstrike", [300] = "dod", [320] = "hl2mp", [340] = "lostcoast", [380] = "episodic", [400] = "portal",
        [420] = "ep2", [440] = "tf", [550] = "left4dead2", [620] = "portal2", [4000] = "garrysmod", [243730] = "hl2", [243750] = "hl2",
        [251110] = "infra", [362890] = "bms", [440000] = "p2ce", [601360] = "revolution",
        [1840] = "game/usermod", // SFM: sfm.exe and its mods sit one level down, in SourceFilmmaker/game
    };

    /// <summary>AppId for a content dir name (GMod mountdepots.txt keys: "hl2", "cstrike", "tf"...).</summary>
    public static int? AppIdFor(string contentDir)
    {
        // 243730/243750 also map to "hl2"; the lowest id is the game itself.
        foreach (var (id, dir) in ContentDirs.OrderBy(p => p.Key))
            if (string.Equals(dir, contentDir, StringComparison.OrdinalIgnoreCase)) return id;
        return null;
    }

    /// <summary>Finds an installed app through Steam and appends its content search paths to <paramref name="fs"/>.</summary>
    /// <param name="contentDir">Dir under the install holding gameinfo.txt; null uses <see cref="ContentDirs"/>, then a gameinfo whose SteamAppId matches.</param>
    public static MountResult MountApp(MountedFileSystem fs, string? steamRoot, int appId, string? name = null, string? contentDir = null, MountOptions? options = null)
    {
        name ??= ContentDirs.TryGetValue(appId, out var dir) ? System.IO.Path.GetFileName(dir) : appId.ToString();
        if (steamRoot is null) return new(name, MountStatus.NotInstalled, Message: $"appid {appId}: no Steam install found");
        string? install;
        try { install = SteamLibrary.FindApp(steamRoot, appId); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or InvalidDataException or ValveKeyValue.KeyValueException)
        { return new(name, MountStatus.Failed, Message: $"appid {appId}: {e.Message}"); }
        if (install is null) return new(name, MountStatus.NotInstalled, Message: $"appid {appId} is not installed in any Steam library of {steamRoot}");
        var gameInfo = FindGameInfo(install, appId, contentDir);
        if (gameInfo is null)
            return new(name, MountStatus.NotFound, install, Message: $"appid {appId}: no gameinfo.txt{(contentDir is null ? "" : $" in '{contentDir}'")}");
        return MountGameInfo(fs, gameInfo, name, options);
    }

    /// <summary>Mounts a folder: a game dir with gameinfo.txt goes through its search paths, else its *_dir.vpk files then the folder (GMod mount.cfg).</summary>
    public static MountResult MountPath(MountedFileSystem fs, string path, string name, MountOptions? options = null)
    {
        var dir = System.IO.Path.GetFullPath(path);
        if (!Directory.Exists(dir)) return new(name, MountStatus.NotFound, dir, Message: "folder does not exist");
        var gameInfo = System.IO.Path.Combine(dir, "gameinfo.txt");
        if (File.Exists(gameInfo)) return MountGameInfo(fs, gameInfo, name, options);
        var added = 0;
        try
        {
            // GMod mount.cfg: "must contain either one or more *_dir.vpk files or the usual models/materials/etc folders".
            foreach (var vpk in Directory.EnumerateFiles(dir, "*_dir.vpk").Order(StringComparer.OrdinalIgnoreCase))
                added += Append(fs, new VpkProvider(vpk), name, $"mount {name}");
            added += Append(fs, new LooseDirectoryProvider(dir), name, $"mount {name}");
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        { return new(name, MountStatus.Failed, dir, added, e.Message); }
        return new(name, MountStatus.Mounted, dir, added);
    }

    static MountResult MountGameInfo(MountedFileSystem fs, string gameInfoPath, string name, MountOptions? options)
    {
        MountedFileSystem other;
        try
        {
            var info = GameInfo.Load(gameInfoPath);
            // The mounted game uses its own rules (its profile's dialect, DLC dirs, VPK order).
            other = SearchPathResolver.Mount(info, System.IO.Path.GetDirectoryName(info.GameInfoDirectory)!, null, options);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or ValveKeyValue.KeyValueException)
        { return new(name, MountStatus.Failed, gameInfoPath, Message: e.Message); }
        var added = 0;
        foreach (var w in other.Warnings) fs.AddWarning($"mount {name}: {w}");
        // Only content ("game") paths: mod/write/platform/gamebin belong to the host game.
        foreach (var m in other.Mounts)
            if (m.PathIds.Contains("game")) added += Append(fs, m.Provider, name, $"mount {name}: {m.Origin}");
            else m.Provider.Dispose();
        return new(name, MountStatus.Mounted, System.IO.Path.GetDirectoryName(gameInfoPath), added);
    }

    // A dir or VPK the host already mounts (e.g. HL2 mounting HL2) keeps its position and gains the mount's path ID.
    static int Append(MountedFileSystem fs, IFileProvider provider, string name, string origin)
    {
        var key = System.IO.Path.TrimEndingDirectorySeparator(provider.Name);
        if (fs.Mounts.FirstOrDefault(m => string.Equals(System.IO.Path.TrimEndingDirectorySeparator(m.Provider.Name), key, StringComparison.OrdinalIgnoreCase)) is { } existing)
        {
            fs.AddPathIds(existing.Provider, [name]);
            provider.Dispose();
            return 0;
        }
        fs.Add(provider, ["game", name], origin);
        return 1;
    }

    static string? FindGameInfo(string install, int appId, string? contentDir)
    {
        if (contentDir is not null) return Existing(System.IO.Path.Combine(install, contentDir, "gameinfo.txt"));
        if (ContentDirs.TryGetValue(appId, out var known) && Existing(System.IO.Path.Combine(install, known, "gameinfo.txt")) is { } k) return k;
        // Unknown app: the first subdir (alphabetical) whose gameinfo names this AppId.
        foreach (var dir in Directory.EnumerateDirectories(install).Order(StringComparer.OrdinalIgnoreCase))
        {
            var gi = System.IO.Path.Combine(dir, "gameinfo.txt");
            if (!File.Exists(gi)) continue;
            try { if (GameInfo.Load(gi).SteamAppId == appId) return gi; }
            catch (Exception e) when (e is IOException or InvalidDataException or ValveKeyValue.KeyValueException) { }
        }
        return null;
    }

    static string? Existing(string path) => PhysicalPath.File(path);
}
