using ValveKeyValue;

namespace SourceFs;

/// <summary>One mount line: an installed app (by AppId) or a folder.</summary>
public sealed record MountEntry(string Name, int? AppId = null, string? Path = null, string? ContentDir = null, bool Enabled = true);

/// <summary>
/// User list of extra games to mount below the host game's own content, in priority order (first listed is searched first).
/// KeyValues text in the spirit of GMod's cfg/mount.cfg; see docs/mount-config.md. Also reads GMod's own mount.cfg and mountdepots.txt.
/// </summary>
public sealed class MountConfig
{
    public IReadOnlyList<MountEntry> Entries { get; init; } = [];

    /// <summary>Config problems (bad lines), reported instead of thrown.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>Default user file: %APPDATA%/ResoniteSourceTools/mounts.cfg on Windows, ~/.config/ResoniteSourceTools/mounts.cfg on Linux.</summary>
    public static string DefaultPath => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ResoniteSourceTools", "mounts.cfg");

    public static MountConfig Load(string path)
    {
        using var s = File.OpenRead(path);
        return Parse(s);
    }

    public static MountConfig Parse(string text) => Parse(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text)));

    // Roots: "mounts" (ours), "mountcfg" (GMod mount.cfg: name → folder), "gamedepotsystem" (GMod mountdepots.txt: content dir → 0/1).
    public static MountConfig Parse(Stream stream)
    {
        var doc = KVSerializer.Create(KVSerializationFormat.KeyValues1Text).Deserialize(stream);
        var entries = new List<MountEntry>();
        var warnings = new List<string>();
        var depots = string.Equals(doc.Name, "gamedepotsystem", StringComparison.OrdinalIgnoreCase);
        foreach (var (key, value) in ((KVObject)doc).Children)
        {
            var name = key ?? "";
            if (depots)
            {
                if (GameMounter.AppIdFor(name) is { } id) entries.Add(new(name, AppId: id, Enabled: Flag(value.ToString())));
                else warnings.Add($"{name}: unknown game depot (no AppId known for this content dir)");
                continue;
            }
            if (!value.IsCollection)
            {
                // Shorthand: "hl2" "220" mounts an AppId, "cstrike" "C:\srcds\cstrike" mounts a folder.
                var v = value.ToString() ?? "";
                entries.Add(int.TryParse(v, out var appId) ? new(name, AppId: appId) : new(name, Path: Unescape(v)));
                continue;
            }
            string? Get(string k) => value.Children.FirstOrDefault(c => string.Equals(c.Key, k, StringComparison.OrdinalIgnoreCase)).Value?.ToString();
            var app = Get("appid");
            int? parsed = int.TryParse(app, out var a) ? a : null;
            if (app is not null && parsed is null) { warnings.Add($"{name}: appid '{app}' is not a number"); continue; }
            var path = Get("path") is { } raw ? Unescape(raw) : null;
            if (parsed is null && path is null) { warnings.Add($"{name}: needs \"appid\" or \"path\""); continue; }
            entries.Add(new(name, parsed, path, Get("dir"), Get("enabled") is not { } e || Flag(e)));
        }
        return new() { Entries = entries, Warnings = warnings };
    }

    // Steam's own vdfs escape backslashes; GMod's mount.cfg example doesn't. Accept both.
    static string Unescape(string path) => path.Replace(@"\\", @"\");

    static bool Flag(string? v) => v?.Trim() is not ("0" or "false" or "no" or "off");

    /// <summary>Mounts every entry in order below the existing search paths. Disabled, missing and broken entries are reported, never thrown.</summary>
    /// <param name="steamRoot">Steam install (<see cref="SteamLibrary.DefaultSteamRoot"/> when null); its libraryfolders.vdf lists the other libraries.</param>
    public IReadOnlyList<MountResult> Apply(MountedFileSystem fs, string? steamRoot = null, MountOptions? options = null)
    {
        steamRoot ??= SteamLibrary.DefaultSteamRoot();
        var results = new List<MountResult>();
        foreach (var e in Entries)
        {
            if (!e.Enabled) results.Add(new(e.Name, MountStatus.Disabled));
            else if (e.AppId is { } id) results.Add(GameMounter.MountApp(fs, steamRoot, id, e.Name, e.ContentDir, options));
            else if (e.Path is { } p) results.Add(GameMounter.MountPath(fs, e.ContentDir is null ? p : System.IO.Path.Combine(p, e.ContentDir), e.Name, options));
            else results.Add(new(e.Name, MountStatus.Unknown, Message: "no appid or path"));
        }
        return results;
    }
}
