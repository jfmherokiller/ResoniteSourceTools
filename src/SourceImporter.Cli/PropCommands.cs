using System.Numerics;
using SourceFormats;
using SourceFs;

/// <summary>CLI `props`: static and detail prop game lumps of one map, and a read-every-map scan with per-version strides.</summary>
static class PropCommands
{
    sealed record MapProps(BspFile Bsp, GameLumps Lumps, StaticPropLump? Static, DetailPropLump? Detail, int? DetailLighting, int? DetailLightingHdr, List<string> Problems);

    static MapProps Load(BspFile bsp)
    {
        var lumps = GameLumps.Read(bsp);
        var sprp = StaticPropLump.Read(lumps);
        var dprp = DetailPropLump.Read(lumps);
        int? Styles(int id) => lumps.Find(id) is { } e ? DetailPropLump.LightStyleCount(lumps.Data(e), $"{bsp.Name} {e.Tag}") : null;
        var leafCount = StaticPropLump.BspLeafCount(bsp);
        var world = BspModels.Parse(bsp.Lump(BspLumpId.Models)) is { Count: > 0 } m ? (m[0].Mins, m[0].Maxs) : ((Vector3, Vector3)?)null;
        var problems = new List<string>();
        if (leafCount is null) problems.Add($"leaf lump v{bsp.LumpVersion(BspLumpId.Leafs)} ({bsp.LumpLength(BspLumpId.Leafs)} bytes) has an unknown stride");
        if (sprp is not null)
        {
            if (!sprp.KnownLayout) problems.Add($"sprp v{sprp.Version} layout unknown ({sprp.Stride}-byte props, v4 prefix only)");
            problems.AddRange(sprp.Validate(leafCount, world));
        }
        if (dprp is not null) problems.AddRange(dprp.Validate(leafCount));
        return new MapProps(bsp, lumps, sprp, dprp, Styles(GameLumps.DetailLighting), Styles(GameLumps.DetailLightingHdr), problems);
    }

    public static int Show(MountedFileSystem fs, string map, string lumpFileTag)
    {
        MapProps m;
        try
        {
            BspFile? bsp;
            if (File.Exists(map)) { using var s = File.OpenRead(map); bsp = BspFile.Read(s, map); }
            else bsp = BspFile.Load(fs, EntityCommands.MapPath(map), lumpFileTag);
            if (bsp is null) { Console.Error.WriteLine($"{EntityCommands.MapPath(map)}: not found"); return 2; }
            m = Load(bsp);
        }
        catch (Exception e) when (e is InvalidDataException or EndOfStreamException) { Console.Error.WriteLine($"{map}: {e.Message}"); return 1; }
        Console.WriteLine($"{m.Bsp.Name} v{m.Bsp.Version}: game lumps {string.Join(", ", m.Lumps.Entries.Select(e => $"{e.Tag} v{e.Version}{(e.Compressed ? " (lzma)" : "")} {e.FileLength}"))}");
        if (m.Static is { } sp)
        {
            Console.WriteLine($"  sprp v{sp.Version}: {sp.Props.Length} props x {sp.Stride} bytes, {sp.Models.Length} models, {sp.Leaves.Length} leaf refs");
            foreach (var g in sp.Props.GroupBy(p => sp.ModelName(p)).OrderByDescending(g => g.Count()).Take(15))
                Console.WriteLine($"    {g.Count(),5} {g.Key}");
            foreach (var p in sp.Props.Take(3))
                Console.WriteLine($"    e.g. {sp.ModelName(p)} at {p.Origin} angles {p.Angles} skin {p.Skin} solid {p.Solid} flags 0x{p.Flags:X} scale {p.Scale} color {p.Color}");
        }
        if (m.Detail is { } d)
            Console.WriteLine($"  dprp v{d.Version}: {d.Objects.Length} objects ({string.Join(", ", d.Objects.GroupBy(o => o.Type).OrderBy(g => g.Key).Select(g => $"type {g.Key} x{g.Count()}"))}), {d.Models.Length} models, {d.Sprites.Length} sprites; light styles ldr {m.DetailLighting?.ToString() ?? "-"} hdr {m.DetailLightingHdr?.ToString() ?? "-"}");
        foreach (var p in m.Problems) Console.WriteLine($"  problem {p}");
        return m.Problems.Count == 0 ? 0 : 3;
    }

    public static int Scan(MountedFileSystem fs, string dir, string lumpFileTag)
    {
        var layouts = new SortedDictionary<string, int>();
        var fields = new SortedDictionary<int, (int Tinted, int Scaled, uint FlagsEx, uint Flags, int Lightmapped)>();
        var failures = new List<string>();
        var problems = new List<string>();
        int maps = 0;
        long props = 0, details = 0;
        foreach (var path in fs.Enumerate(dir, "bsp").Order(StringComparer.Ordinal))
        {
            try
            {
                var m = Load(BspFile.Load(fs, path, lumpFileTag)!);
                maps++;
                props += m.Static?.Props.Length ?? 0;
                details += m.Detail?.Objects.Length ?? 0;
                foreach (var p in m.Static?.Props ?? [])
                {
                    var f = fields.GetValueOrDefault(m.Static!.Version);
                    fields[m.Static.Version] = (f.Tinted + (p.DiffuseModulation != 0xFFFFFFFF ? 1 : 0), f.Scaled + (p.Scale != Vector3.One ? 1 : 0),
                        f.FlagsEx | p.FlagsEx, f.Flags | p.Flags, f.Lightmapped + (p.LightmapResolutionX != 0 ? 1 : 0));
                }
                var key = $"v{m.Bsp.Version} sprp {(m.Static is { } s ? $"v{s.Version}/{s.Stride}" : "none")}{(m.Static?.Version >= 12 ? " uint leaves" : "")}" +
                          $" dprp {(m.Detail is { } d ? $"v{d.Version}" : "none")}{(m.Lumps.Entries.Any(e => e.Compressed) ? " lzma" : "")}";
                layouts[key] = layouts.GetValueOrDefault(key) + 1;
                problems.AddRange(m.Problems.Select(p => $"{path}: {p}"));
            }
            catch (Exception e) when (e is InvalidDataException or EndOfStreamException)
            { failures.Add($"{path}: {e.Message}"); }
        }
        Console.WriteLine($"maps {maps}, failed {failures.Count}, with problems {problems.Select(p => p[..p.IndexOf(':')]).Distinct().Count()}, static props {props}, detail objects {details}");
        foreach (var l in layouts) Console.WriteLine($"  {l.Key}: {l.Value}");
        foreach (var (v, f) in fields)
            Console.WriteLine($"  sprp v{v} fields: tinted {f.Tinted}, scaled {f.Scaled}, lightmap res set {f.Lightmapped}, flags 0x{f.Flags:X}, flagsEx 0x{f.FlagsEx:X}");
        foreach (var p in problems.Take(60)) Console.WriteLine($"  problem {p}");
        foreach (var f in failures) Console.WriteLine($"  failed {f}");
        return failures.Count == 0 && problems.Count == 0 ? 0 : 1;
    }
}
