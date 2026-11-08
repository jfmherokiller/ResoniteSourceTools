using SourceFormats;
using SourceFs;

// Usage:
//   probe <gameinfo.txt> [base dir]   mount a game and report search paths + content format versions
//   find  <gameinfo.txt> <path>       show which mount serves a file (--all: every mount holding it, first wins)
//   ls    <gameinfo.txt> <dir> [ext]  list files under a dir with the mount serving each
//   profiles                          list built-in game profiles
// Options: --profile <key> forces a game profile, --dialect Sdk2013|Modern forces the gameinfo dialect,
//          --language <name> mounts that language's dirs (default english), --no-addons skips addon VPKs,
//          --mounts <cfg> mounts other games below this one (default: MountConfig.DefaultPath if it exists), --no-mounts skips it,
//          --steam-root <dir> is the Steam install whose libraries the config's AppIds are looked up in.
string? profileKey = null; GameInfoDialect? dialectOverride = null;
string? mountsPath = null, steamRoot = null; var noMounts = false;
var options = MountOptions.Default; var all = false;
var rest = new List<string>();
for (var i = 0; i < args.Length; i++)
{
    if (args[i] == "--profile" && i + 1 < args.Length) profileKey = args[++i];
    else if (args[i] == "--language" && i + 1 < args.Length) options = options with { Language = args[++i] };
    else if (args[i] == "--no-addons") options = options with { Addons = false };
    else if (args[i] == "--all") all = true;
    else if (args[i] == "--mounts" && i + 1 < args.Length) mountsPath = args[++i];
    else if (args[i] == "--no-mounts") noMounts = true;
    else if (args[i] == "--steam-root" && i + 1 < args.Length) steamRoot = args[++i];
    else if (args[i] == "--dialect" && i + 1 < args.Length)
    {
        if (!Enum.TryParse<GameInfoDialect>(args[++i], true, out var d)) { Console.Error.WriteLine($"unknown dialect '{args[i]}'"); return 1; }
        dialectOverride = d;
    }
    else rest.Add(args[i]);
}

if (rest is ["profiles", ..])
{
    foreach (var p in GameProfiles.All)
        Console.WriteLine($"{p.Key,-12} {p.Dialect,-8} {p.Branch,-8} appid={string.Join(',', p.AppIds)}  {p.Name}");
    return 0;
}
if (rest.Count < 2) { Console.Error.WriteLine("usage: probe|find <gameinfo.txt> [args] [--profile key] [--dialect Sdk2013|Modern] [--language name] [--no-addons] [--all] [--mounts cfg|--no-mounts] [--steam-root dir] | profiles"); return 1; }

var info = GameInfo.Load(rest[1]);
var baseDir = rest.Count > 2 && rest[0] == "probe" ? rest[2] : Path.GetDirectoryName(info.GameInfoDirectory)!;
GameProfile profile;
try { profile = GameProfiles.Resolve(info, profileKey, dialectOverride); }
catch (ArgumentException e) { Console.Error.WriteLine(e.Message); return 1; }
using var fs = SearchPathResolver.Mount(info, baseDir, profile, options);

// Cross-game mounts: problems are reported, never fatal (a missing app just doesn't mount).
var mountReport = new List<string>();
if (!noMounts && (mountsPath ?? (File.Exists(MountConfig.DefaultPath) ? MountConfig.DefaultPath : null)) is { } cfgPath)
{
    try
    {
        var cfg = MountConfig.Load(cfgPath);
        mountReport.AddRange(cfg.Warnings.Select(w => $"warning: {w}"));
        mountReport.AddRange(cfg.Apply(fs, steamRoot, options).Select(r => r.ToString()));
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException or ValveKeyValue.KeyValueException)
    { mountReport.Add($"mount config {cfgPath}: {e.Message}"); }
    foreach (var line in mountReport) Console.Error.WriteLine($"mount {line}");
}

switch (rest[0])
{
    case "probe":
        Console.WriteLine($"{info.Game} appid={info.SteamAppId} profile={profile.Key} ({profile.MatchedBy}) dialect={profile.Dialect} engine={EngineProfile.For(profile).Name}");
        foreach (var m in fs.Mounts) Console.WriteLine($"  [{string.Join('+', m.PathIds)}] {m.Provider.Name}");
        var bsps = fs.Enumerate("maps", "bsp").Take(50).ToList();
        // Bad files (e.g. a 0-byte loose map) count as "unreadable" instead of aborting the probe.
        foreach (var g in bsps.Select(b =>
                     {
                         using var s = fs.Open(b)!; using var ms = new MemoryStream(); s.CopyTo(ms); ms.Position = 0;
                         try { var i = BspProbe.Read(ms); return $"v{i.Version} {i.Layout} sprp={i.StaticPropVersion}"; }
                         catch (Exception e) when (e is InvalidDataException or EndOfStreamException) { return "unreadable"; }
                     })
                     .GroupBy(k => k))
            Console.WriteLine($"  bsp {g.Key}: {g.Count()}");
        foreach (var g in fs.Enumerate("models", "mdl").Take(200).Select(p => { using var s = fs.Open(p)!; var h = new byte[8]; s.ReadExactly(h); return HeaderProbes.MdlVersion(h); }).GroupBy(v => v))
            Console.WriteLine($"  mdl v{g.Key}: {g.Count()}");
        return 0;
    case "ls" when rest.Count > 2:
        foreach (var f in fs.Enumerate(rest[2], rest.Count > 3 ? rest[3] : null))
            Console.WriteLine($"{f}\t{fs.Find(f)?.Provider.Name}");
        return 0;
    case "find" when rest.Count > 2 && all:
        var holders = fs.Mounts.Where(m => m.Provider.Exists(rest[2])).ToList();
        foreach (var m in holders) Console.WriteLine($"{m.Provider.Name} ({m.Origin})");
        return holders.Count == 0 ? 2 : 0;
    case "find" when rest.Count > 2:
        var hit = fs.Find(rest[2]);
        Console.WriteLine(hit is null ? "not found" : $"{hit.Provider.Name} ({hit.Origin})");
        return hit is null ? 2 : 0;
    default:
        Console.Error.WriteLine("unknown command"); return 1;
}
