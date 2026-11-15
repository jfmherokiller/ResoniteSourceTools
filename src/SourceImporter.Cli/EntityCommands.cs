using SourceEntities;
using SourceFs;

/// <summary>CLI `entities`: one map's class counts and unresolved targets, or a parse pass over every map.</summary>
static class EntityCommands
{
    public static int Show(MountedFileSystem fs, string map, string lumpFileTag)
    {
        EntityLump lump;
        string origin;
        try
        {
            if (File.Exists(map)) { using var s = File.OpenRead(map); lump = EntityLump.Read(s, map); origin = "disk"; }
            else
            {
                var path = MapPath(map);
                var loaded = EntityLump.Load(fs, path, lumpFileTag);
                if (loaded is null) { Console.Error.WriteLine($"{path}: not found"); return 2; }
                lump = loaded;
                origin = fs.Find(path)?.Provider.Name ?? "?";
                if (lump.LumpFile is { } lf) origin += $", entities from {lf.Path} ({fs.Find(lf.Path)?.Provider.Name}, revision {lf.MapRevision} vs {lump.Bsp!.MapRevision})";
                map = path;
            }
        }
        catch (Exception e) when (e is InvalidDataException or NotSupportedException or EndOfStreamException)
        { Console.Error.WriteLine($"{map}: {e.Message}"); return 1; }

        var graph = new IoGraph(lump);
        var b = lump.Bsp!;
        Console.WriteLine($"{map} ({origin}) v{b.Version} {b.Layout}{(lump.Latin1 ? " latin1" : "")}");
        Console.WriteLine($"  entities {lump.Entities.Count}, classes {lump.Entities.Select(e => e.ClassName).Distinct(StringComparer.OrdinalIgnoreCase).Count()}, " +
                          $"named {lump.Entities.Count(e => e.TargetName is not null)}, connections {graph.Edges.Count} " +
                          $"(ESC {graph.Edges.Count(e => e.Connection.Separator == EntityConnection.Escape)})");
        Console.WriteLine($"  resolution {string.Join(", ", graph.Edges.GroupBy(e => e.Resolution).OrderBy(g => g.Key).Select(g => $"{g.Key} {g.Count()}"))}");
        foreach (var g in lump.Entities.GroupBy(e => e.ClassName, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal))
            Console.WriteLine($"  {g.Count(),6} {g.Key}");
        var unresolved = graph.Unresolved.GroupBy(e => e.Connection.Target, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase).ToList();
        Console.WriteLine($"  unresolved targets {unresolved.Count} ({unresolved.Sum(g => g.Count())} connections)");
        foreach (var g in unresolved)
            Console.WriteLine($"    \"{g.Key}\" x{g.Count()}: {string.Join("; ", g.Take(3).Select(e => $"{e.Connection.Source} {e.Connection.Output} -> {e.Connection.Input}"))}{(g.Count() > 3 ? "; ..." : "")}");
        foreach (var w in lump.Warnings) Console.WriteLine($"  warning {w}");
        return 0;
    }

    public static int Scan(MountedFileSystem fs, string dir, string lumpFileTag)
    {
        var classes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var outputs = new Dictionary<string, int>(StringComparer.Ordinal);
        var resolutions = new SortedDictionary<TargetResolution, int>();
        var kinds = new SortedDictionary<TargetKind, int>();
        var unknownProcedural = new SortedDictionary<string, int>(StringComparer.Ordinal);
        int wildcardHits = 0, wildcardEdges = 0;
        var versions = new SortedDictionary<string, int>();
        var failures = new List<string>();
        var warnings = new List<string>();
        int maps = 0, entities = 0, connections = 0, esc = 0, latin1 = 0, lumpFiles = 0, compressed = 0;
        foreach (var path in fs.Enumerate(dir, "bsp").Order(StringComparer.Ordinal))
        {
            EntityLump lump;
            try { lump = EntityLump.Load(fs, path, lumpFileTag)!; }
            catch (Exception e) when (e is InvalidDataException or NotSupportedException or EndOfStreamException)
            { failures.Add($"{path}: {e.Message}"); continue; }
            maps++;
            var b = lump.Bsp!;
            versions[$"v{b.Version} {b.Layout}"] = versions.GetValueOrDefault($"v{b.Version} {b.Layout}") + 1;
            if (lump.Latin1) latin1++;
            if (lump.LumpFile is not null) lumpFiles++;
            if (b.Lumps[0].FourCC != 0) compressed++;
            entities += lump.Entities.Count;
            foreach (var e in lump.Entities) classes[e.ClassName] = classes.GetValueOrDefault(e.ClassName) + 1;
            var graph = new IoGraph(lump);
            foreach (var edge in graph.Edges)
            {
                connections++;
                if (edge.Connection.Separator == EntityConnection.Escape) esc++;
                outputs[edge.Connection.Output] = outputs.GetValueOrDefault(edge.Connection.Output) + 1;
                resolutions[edge.Resolution] = resolutions.GetValueOrDefault(edge.Resolution) + 1;
                var kind = edge.Connection.TargetKind.Kind;
                kinds[kind] = kinds.GetValueOrDefault(kind) + 1;
                if (kind == TargetKind.UnknownProcedural) unknownProcedural[edge.Connection.Target] = unknownProcedural.GetValueOrDefault(edge.Connection.Target) + 1;
                if (kind == TargetKind.Wildcard) { wildcardEdges++; if (edge.Targets.Count > 0) wildcardHits++; }
            }
            warnings.AddRange(lump.Warnings);
        }
        Console.WriteLine($"maps {maps}, failed {failures.Count}, entities {entities}, classes {classes.Count}, connections {connections} (ESC {esc}), latin1 maps {latin1}, LZMA {compressed}, from lump files {lumpFiles}");
        Console.WriteLine($"  bsp {string.Join(", ", versions.Select(v => $"{v.Key}: {v.Value}"))}");
        Console.WriteLine($"  resolution {string.Join(", ", resolutions.Select(r => $"{r.Key} {r.Value}"))}");
        Console.WriteLine($"  target kinds {string.Join(", ", kinds.Select(r => $"{r.Key} {r.Value}"))}; wildcards resolved {wildcardHits}/{wildcardEdges}");
        if (unknownProcedural.Count > 0) Console.WriteLine($"  unknown '!' targets {string.Join(", ", unknownProcedural.Select(u => $"{u.Key} {u.Value}"))}");
        Console.WriteLine($"  top classes {string.Join(", ", classes.OrderByDescending(c => c.Value).Take(20).Select(c => $"{c.Key} {c.Value}"))}");
        Console.WriteLine($"  top outputs {string.Join(", ", outputs.OrderByDescending(c => c.Value).Take(20).Select(c => $"{c.Key} {c.Value}"))}");
        // Connections are detected by value shape, so list output keys that aren't named like outputs (possible false positives).
        var odd = outputs.Where(o => !o.Key.StartsWith("On", StringComparison.OrdinalIgnoreCase) && !o.Key.StartsWith("Out", StringComparison.OrdinalIgnoreCase)).ToList();
        if (odd.Count > 0) Console.WriteLine($"  outputs not named On*/Out* {string.Join(", ", odd.OrderByDescending(c => c.Value).Select(c => $"{c.Key} {c.Value}"))}");
        Console.WriteLine($"  warnings {warnings.Count}");
        foreach (var w in warnings.Take(40)) Console.WriteLine($"    {w}");
        foreach (var f in failures) Console.WriteLine($"  failed {f}");
        return failures.Count == 0 ? 0 : 1;
    }

    /// <summary>"x", "x.bsp" and "maps/x.bsp" all name maps/x.bsp.</summary>
    public static string MapPath(string map)
    {
        var p = SourcePath.Normalize(map);
        if (!p.EndsWith(".bsp", StringComparison.Ordinal)) p += ".bsp";
        return p.StartsWith("maps/", StringComparison.Ordinal) ? p : "maps/" + p;
    }
}
