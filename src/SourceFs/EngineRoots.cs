namespace SourceFs;

/// <summary>
/// Where a gameinfo's search paths start. For a game that's the folder its own folder is in, next to the exe. A mod in steamapps/sourcemods has neither engine nor base game there:
/// Steam starts it with the engine its SteamAppId names, and that brings Half-Life 2's folders along.
/// </summary>
public static class EngineRoots
{
    // Source SDK Base 2013 SP and MP, then the game itself. The anniversary update put the episodes into Half-Life 2's folder.
    static readonly (int App, string Folder)[] Bases = [(243730, "Source SDK Base 2013 Singleplayer"), (243750, "Source SDK Base 2013 Multiplayer"), (220, "Half-Life 2")];
    static readonly string[] BaseGames = ["hl2", "episodic", "ep2", "lostcoast", "hl2mp", "platform"];

    /// <param name="found">The installs used besides the mod's surroundings, for messages.</param>
    public static IReadOnlyList<string> Of(GameInfo info, string? steamRoot, out IReadOnlyList<string> found)
    {
        var beside = Path.GetDirectoryName(info.GameInfoDirectory)!;
        found = [];
        if (!IsMod(info, beside)) return [beside];
        var roots = new List<string>();
        foreach (var steam in Libraries(beside, steamRoot))
        {
            if (info.SteamAppId is { } own && Install(steam, own) is { } first) roots.Add(first);
            foreach (var (app, folder) in Bases)
                if ((Install(steam, app) ?? PhysicalPath.Directory(Path.Combine(steam, "steamapps", "common", folder))) is { } install) roots.Add(install);
        }
        found = [.. roots.Distinct(StringComparer.Ordinal)];
        return [beside, .. found];
    }

    /// <summary>In sourcemods, or anywhere else where none of the base games it asks for is beside it.</summary>
    static bool IsMod(GameInfo info, string beside)
    {
        if (Path.GetFileName(beside).Equals("sourcemods", StringComparison.OrdinalIgnoreCase)) return true;
        if (BaseGames.Contains(Path.GetFileName(info.GameInfoDirectory), StringComparer.OrdinalIgnoreCase)) return false;
        var asked = info.SearchPaths.Select(p => Game(p.RawValue)).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return asked.Count > 0 && asked.All(g => PhysicalPath.Directory(Path.Combine(beside, g)) is null);
    }

    static string? Game(string raw)
    {
        var v = raw.Replace('\\', '/');
        if (v.StartsWith("|gameinfo_path|", StringComparison.OrdinalIgnoreCase)) return null;
        if (v.StartsWith("|all_source_engine_paths|", StringComparison.OrdinalIgnoreCase)) v = v["|all_source_engine_paths|".Length..];
        var first = v.TrimStart('/').Split('/')[0];
        return BaseGames.Contains(first, StringComparer.OrdinalIgnoreCase) ? first : null;
    }

    // The library the mod is in counts as well: Steam's own folder may not be where it's usually found.
    static IEnumerable<string> Libraries(string beside, string? steamRoot)
    {
        if (steamRoot is not null) yield return steamRoot;
        if (Path.GetDirectoryName(beside) is { } apps && Path.GetFileName(apps).Equals("steamapps", StringComparison.OrdinalIgnoreCase) && Path.GetDirectoryName(apps) is { } library && library != steamRoot) yield return library;
    }

    static string? Install(string steam, int app)
    {
        try { return SteamLibrary.FindApp(steam, app); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or InvalidDataException or ValveKeyValue.KeyValueException) { return null; }
    }
}
