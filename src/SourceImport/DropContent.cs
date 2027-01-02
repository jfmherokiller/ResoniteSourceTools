using SourceFormats;
using SourceFs;

namespace SourceImport;

/// <summary>The dropped file's own content mounted over its game: <see cref="Items"/> are game paths to export.</summary>
public sealed class DropContent : IDisposable
{
    public required MountedFileSystem Files { get; init; }
    public required IReadOnlyList<string> Items { get; init; }
    /// <summary>Mounted game, for messages; null when none was found.</summary>
    public string? Game { get; init; }
    public string? GameInfoPath { get; init; }
    public List<string> Notes { get; } = [];

    public void Dispose() => Files.Dispose();

    // Tried in order for files outside a game: most SDK 2013-era content needs HL2; v21+ maps and v49 models come from the Portal 2 branch.
    static readonly int[] OrangeBox = [220, 4000, 243730, 243750, 420, 380, 440, 240, 400, 362890];
    static readonly int[] Portal2Branch = [620, 550, 440000, 601360, 251110, 1840];

    /// <summary>
    /// Finds the game that owns <paramref name="path"/>: the nearest gameinfo.txt above it, else <see cref="DropOptions.DefaultGame"/>, else an
    /// installed game of the file's engine branch. The dropped file's content folder (the one holding models/ or maps/) mounts first, so addons
    /// and loose downloads find their own materials.
    /// </summary>
    public static DropContent Open(string path, DropOptions options)
    {
        path = Path.GetFullPath(path);
        var other = options.Map;
        if (other.Length > 0)
        {
            // The name comes out of a map.
            if (!other.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.' or '/') || other.Contains("..") || other[0] == '/') throw new InvalidDataException($"'{other}' is not a map name");
            if (PhysicalPath.File(Path.Combine(Path.GetDirectoryName(path)!, other + ".bsp")) is { } sibling) (path, other) = (sibling, "");
        }
        var kind = DropSniffer.Classify(path);
        if (kind == DropKind.None) throw new InvalidDataException($"{Path.GetFileName(path)} is not a Source map, model or VPK");
        if (kind == DropKind.Archive) path = DropSniffer.DirectoryVpk(path);

        var notes = new List<string>();
        var gameInfo = FindGameInfo(path);
        if (gameInfo is null)
        {
            gameInfo = Fallback(path, kind, options);
            notes.Add(gameInfo is null
                ? "no Source game found for this file, so shared materials and props will be missing (set DefaultGame)"
                : $"file is outside any game folder; using {Path.GetFileName(Path.GetDirectoryName(gameInfo))} for shared content");
        }

        MountedFileSystem fs;
        string? game = null;
        if (gameInfo is null) fs = new MountedFileSystem();
        else
        {
            var steam = options.SteamRoot ?? SteamLibrary.DefaultSteamRoot();
            var info = Load(ref gameInfo, path, kind, options, notes);
            var roots = EngineRoots.Of(info, steam, out var installs);
            fs = SearchPathResolver.Mount(info, roots, GameProfiles.Resolve(info, null, null), MountOptions.Default with { Language = options.Tongue });
            game = info.Game ?? Path.GetFileName(info.GameInfoDirectory);
            if (roots.Count > 1 || Path.GetFileName(roots[0]).Equals("sourcemods", StringComparison.OrdinalIgnoreCase)) BaseGame(fs, info, steam, installs, notes);
        }
        try
        {
            var mounts = options.Mounts ?? (File.Exists(MountConfig.DefaultPath) ? MountConfig.DefaultPath : "");
            if (mounts.Length > 0)
                try
                {
                    foreach (var r in MountConfig.Load(mounts).Apply(fs, options.SteamRoot))
                        if (r.Status is not (MountStatus.Mounted or MountStatus.Disabled)) notes.Add($"mount {r}");
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ValveKeyValue.KeyValueException) { notes.Add($"mount config {mounts}: {e.Message}"); }

            var items = kind == DropKind.Archive ? MountArchive(fs, path, options, notes) : [MountLoose(fs, path, kind)];
            if (other.Length > 0) items = Has(fs, $"maps/{other}.bsp") ? [SourcePath.Normalize($"maps/{other}.bsp")] : throw new InvalidDataException($"the next map, {other}.bsp, is neither next to {Path.GetFileName(path)} nor in the game");
            var content = new DropContent { Files = fs, Items = items, Game = game, GameInfoPath = gameInfo };
            content.Notes.AddRange(notes);
            return content;
        }
        catch { fs.Dispose(); throw; }
    }

    /// <summary>Mods' gameinfo files are written by hand; one that can't be read isn't a reason to give up.</summary>
    static GameInfo Load(ref string gameInfo, string path, DropKind kind, DropOptions options, List<string> notes)
    {
        try { return GameInfo.Load(gameInfo); }
        catch (Exception e) when (e is ValveKeyValue.KeyValueException or InvalidDataException or IndexOutOfRangeException && Fallback(path, kind, options) is not null)
        {
            notes.Add($"{gameInfo} can't be read ({e.Message}); using an installed game's instead");
            gameInfo = Fallback(path, kind, options)!;
            return GameInfo.Load(gameInfo);
        }
    }

    /// <summary>A mod without Half-Life 2 under it shows next to nothing, whatever its search paths say.</summary>
    static void BaseGame(MountedFileSystem fs, GameInfo info, string? steam, IReadOnlyList<string> installs, List<string> notes)
    {
        const string Common = "scripts/game_sounds_manifest.txt";
        var name = Path.GetFileName(info.GameInfoDirectory);
        // The mod may bring a manifest of its own: what counts is whether anything outside its folder has one.
        bool Found() => fs.Mounts.Any(m => !m.Provider.Name.StartsWith(info.GameInfoDirectory, StringComparison.OrdinalIgnoreCase) && m.Provider.Exists(Common));
        if (Found()) return;
        foreach (var install in installs)
            if (PhysicalPath.Directory(Path.Combine(install, "hl2")) is { } hl2 && GameMounter.MountPath(fs, hl2, "hl2") is { Status: MountStatus.Mounted } && Found())
            {
                notes.Add($"{name} doesn't list the game it builds on; added {hl2}");
                return;
            }
        notes.Add($"{name} is a mod, and the game it builds on wasn't found{(steam is null ? " (no Steam folder)" : "")}: most materials and models will be missing. Install Half-Life 2 or Source SDK Base 2013 Singleplayer");
    }

    static bool Has(MountedFileSystem fs, string path) { using var s = fs.Open(path); return s is not null; }

    static string? FindGameInfo(string path)
    {
        for (var dir = Path.GetDirectoryName(path); dir is not null; dir = Path.GetDirectoryName(dir))
            if (PhysicalPath.File(Path.Combine(dir, "gameinfo.txt")) is { } found) return found;
        return null;
    }

    static string? Fallback(string path, DropKind kind, DropOptions options)
    {
        var steam = options.SteamRoot ?? SteamLibrary.DefaultSteamRoot();
        if (options.DefaultGame.Length > 0)
        {
            if (!int.TryParse(options.DefaultGame, out var id)) return File.Exists(options.DefaultGame) ? options.DefaultGame : Path.Combine(options.DefaultGame, "gameinfo.txt") is var gi && File.Exists(gi) ? gi : null;
            return steam is null ? null : Installed(steam, id);
        }
        if (steam is null) return null;
        var modern = false;
        if (kind != DropKind.Archive)
        {
            using var s = File.OpenRead(path);
            Span<byte> h = stackalloc byte[8];
            s.ReadExactly(h);
            var version = BitConverter.ToInt32(h[4..]);
            modern = kind == DropKind.Map ? version >= 21 : version >= 49;
        }
        return (modern ? Portal2Branch.Concat(OrangeBox) : OrangeBox.Concat(Portal2Branch)).Select(id => Installed(steam, id)).FirstOrDefault(p => p is not null);
    }

    static string? Installed(string steam, int appId)
    {
        try
        {
            return SteamLibrary.FindApp(steam, appId) is { } install && GameMounter.ContentDirs.TryGetValue(appId, out var dir)
                ? PhysicalPath.File(Path.Combine(install, dir, "gameinfo.txt")) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or InvalidDataException or ValveKeyValue.KeyValueException) { return null; }
    }

    static string MountLoose(MountedFileSystem fs, string path, DropKind kind)
    {
        var folder = kind == DropKind.Map ? "maps" : "models";
        for (var dir = Path.GetDirectoryName(path); dir is not null; dir = Path.GetDirectoryName(dir))
            if (string.Equals(Path.GetFileName(dir), folder, StringComparison.OrdinalIgnoreCase) && Path.GetDirectoryName(dir) is { } root)
            {
                AddFirst(fs, new LooseDirectoryProvider(root));
                return SourcePath.Normalize(Path.GetRelativePath(root, path));
            }
        // A bare file (Downloads/x.mdl): serve it and its companions under the folder the engine expects, plus any materials/ next to it.
        var parent = Path.GetDirectoryName(path)!;
        if (Directory.EnumerateDirectories(parent).Any(d => Path.GetFileName(d).ToLowerInvariant() is "materials" or "models")) AddFirst(fs, new LooseDirectoryProvider(parent));
        var files = new SiblingProvider(path, folder);
        AddFirst(fs, files);
        return files.Main;
    }

    static List<string> MountArchive(MountedFileSystem fs, string path, DropOptions options, List<string> notes)
    {
        var vpk = new VpkProvider(path);
        AddFirst(fs, vpk);
        var maps = vpk.Enumerate("maps", "bsp").Order(StringComparer.Ordinal).ToList();
        if (maps.Count == 1) return maps;
        if (maps.Count > 1) throw new InvalidDataException($"{Path.GetFileName(path)} holds {maps.Count} maps; extract the one you want and drop that ({string.Join(", ", maps.Take(5).Select(Path.GetFileNameWithoutExtension))}...)");
        // Animation-only $includemodels have no .vvd and nothing to show.
        var models = vpk.Enumerate("models", "mdl").Where(m => vpk.Exists(Path.ChangeExtension(m, ".vvd"))).Order(StringComparer.Ordinal).ToList();
        if (models.Count == 0) throw new InvalidDataException($"{Path.GetFileName(path)} holds no maps or models");
        if (models.Count > options.MaxArchiveModels) notes.Add($"{models.Count} models in the VPK, importing the first {options.MaxArchiveModels}");
        return models.Take(options.MaxArchiveModels).ToList();
    }

    static void AddFirst(MountedFileSystem fs, IFileProvider provider) => fs.AddFirst(provider, ["game", "drop"], $"dropped: {provider.Name}");

    /// <summary>Serves files next to a dropped one (same stem: .vvd, .vtx, .ani, .phy, lump files) as if they sat in models/ or maps/.</summary>
    sealed class SiblingProvider : IFileProvider
    {
        readonly Dictionary<string, string> files = [];
        public string Name { get; }
        public string Main { get; }

        public SiblingProvider(string path, string folder)
        {
            Name = path;
            Main = SourcePath.Normalize($"{folder}/{Path.GetFileName(path)}");
            var stem = Path.GetFileNameWithoutExtension(path);
            foreach (var f in Directory.EnumerateFiles(Path.GetDirectoryName(path)!))
                if (Path.GetFileName(f) is var n && n.StartsWith(stem, StringComparison.OrdinalIgnoreCase) && n.Length > stem.Length && n[stem.Length] is '.' or '_')
                    files.TryAdd(SourcePath.Normalize($"{folder}/{n}"), f);
        }

        // An .ani is looked up by the full path compiled into the model (models/props/x.ani), so match those by file name.
        string? Resolve(string path)
        {
            path = SourcePath.Normalize(path);
            if (files.TryGetValue(path, out var f)) return f;
            return path.EndsWith(".ani", StringComparison.Ordinal) ? files.GetValueOrDefault($"models/{Path.GetFileName(path)}") : null;
        }

        public bool Exists(string path) => Resolve(path) is not null;
        public Stream? Open(string path) => Resolve(path) is { } f ? File.OpenRead(f) : null;
        public IEnumerable<string> Enumerate(string directory, string? extension = null)
        {
            var dir = SourcePath.Normalize(directory).TrimEnd('/');
            return files.Keys.Where(k => (dir.Length == 0 || k.StartsWith(dir + "/", StringComparison.Ordinal)) && (extension is null || k.EndsWith("." + extension.TrimStart('.'), StringComparison.OrdinalIgnoreCase)));
        }
        public void Dispose() { }
    }
}
