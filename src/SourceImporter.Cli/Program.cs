using SourceFormats;
using SourceFs;

// Usage:
//   probe <gameinfo.txt> [base dir]   mount a game and report search paths + content format versions
//   find  <gameinfo.txt> <path>       show which mount serves a file
if (args.Length < 2) { Console.Error.WriteLine("usage: probe|find <gameinfo.txt> [args]"); return 1; }

var gameInfoPath = args[1];
var info = GameInfo.Load(gameInfoPath);
var baseDir = args.Length > 2 && args[0] == "probe" ? args[2] : Path.GetDirectoryName(info.GameInfoDirectory)!;
var dialect = info.SearchPaths.Any(p => p.RawValue.Contains("|all_source_engine_paths|") || p.RawValue.EndsWith(".vpk"))
    ? GameInfoDialect.Sdk2013 : GameInfoDialect.Modern;
using var fs = SearchPathResolver.Mount(info, baseDir, dialect);

switch (args[0])
{
    case "probe":
        Console.WriteLine($"{info.Game} appid={info.SteamAppId} dialect={dialect}");
        foreach (var m in fs.Mounts) Console.WriteLine($"  [{string.Join('+', m.PathIds)}] {m.Provider.Name}");
        var bsps = fs.Enumerate("maps", "bsp").Take(50).ToList();
        foreach (var g in bsps.Select(b => { using var s = fs.Open(b)!; using var ms = new MemoryStream(); s.CopyTo(ms); ms.Position = 0; return BspProbe.Read(ms); })
                     .GroupBy(i => $"v{i.Version} {i.Layout} sprp={i.StaticPropVersion}"))
            Console.WriteLine($"  bsp {g.Key}: {g.Count()}");
        foreach (var g in fs.Enumerate("models", "mdl").Take(200).Select(p => { using var s = fs.Open(p)!; var h = new byte[8]; s.ReadExactly(h); return HeaderProbes.MdlVersion(h); }).GroupBy(v => v))
            Console.WriteLine($"  mdl v{g.Key}: {g.Count()}");
        return 0;
    case "find" when args.Length > 2:
        var hit = fs.Find(args[2]);
        Console.WriteLine(hit is null ? "not found" : $"{hit.Provider.Name} ({hit.Origin})");
        return hit is null ? 2 : 0;
    default:
        Console.Error.WriteLine("unknown command"); return 1;
}
