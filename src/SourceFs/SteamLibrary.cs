using ValveKeyValue;

namespace SourceFs;

/// <summary>Finds Steam library folders and installed app directories.</summary>
public static class SteamLibrary
{
    public static IEnumerable<string> LibraryFolders(string steamRoot)
    {
        var vdf = Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf");
        if (!File.Exists(vdf)) { yield return steamRoot; yield break; }
        using var s = File.OpenRead(vdf);
        var root = (KVObject)KVSerializer.Create(KVSerializationFormat.KeyValues1Text).Deserialize(s);
        foreach (var (_, folder) in root.Children)
            if (folder.Children.FirstOrDefault(c => c.Key == "path").Value?.ToString() is { } p)
                yield return p.Replace(@"\\", @"\");
    }

    /// <summary>Install dir for an app id, from steamapps/appmanifest_&lt;id&gt;.acf.</summary>
    public static string? FindApp(string steamRoot, int appId)
    {
        foreach (var lib in LibraryFolders(steamRoot))
        {
            var acf = Path.Combine(lib, "steamapps", $"appmanifest_{appId}.acf");
            if (!File.Exists(acf)) continue;
            using var s = File.OpenRead(acf);
            var root = (KVObject)KVSerializer.Create(KVSerializationFormat.KeyValues1Text).Deserialize(s);
            var dir = root.Children.FirstOrDefault(c => c.Key == "installdir").Value?.ToString();
            if (dir is not null) return Path.Combine(lib, "steamapps", "common", dir);
        }
        return null;
    }

    public static string? DefaultSteamRoot()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string[] candidates = [@"C:\Program Files (x86)\Steam", Path.Combine(home, ".steam", "steam"), Path.Combine(home, ".local", "share", "Steam")];
        return candidates.FirstOrDefault(Directory.Exists);
    }
}
