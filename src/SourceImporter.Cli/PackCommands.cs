using SourceEntities;
using SourceFormats.Fgd;
using SourceFs;
using SourcePacks;

/// <summary>CLI `packs` (unhandled-class report through the active game packs) and `packgen` (handler stubs from the FGD chain).</summary>
static class PackCommands
{
    /// <summary>Default pack folder: packs/ next to the CLI.</summary>
    public static string DefaultPackDir => Path.Combine(AppContext.BaseDirectory, "packs");

    public static PackSet LoadPacks(GameInfo info, string? packDir, TextWriter log)
    {
        var dir = packDir ?? DefaultPackDir;
        if (packDir is null && !Directory.Exists(dir)) { log.WriteLine("packs: none (no packs/ folder next to the CLI)"); return PackSet.Empty; }
        var loaded = PackLoader.LoadFolder(dir);
        foreach (var d in loaded.Diagnostics) log.WriteLine($"packs: warning {d}");
        var set = PackSet.ForGame(loaded.Packs, info);
        log.WriteLine($"packs: {loaded.Packs.Count} in {dir}, active {(set.Packs.Count == 0 ? "none" : string.Join(", ", set.Packs.Select(p => $"{p.Id} ({set.Matches[p.Id]}, {set.Handlers.Values.Count(h => ReferenceEquals(h.Pack, p))} handlers)")))}");
        foreach (var d in set.Diagnostics) log.WriteLine($"packs: warning {d}");
        return set;
    }

    /// <summary>The game's FGD chain: <paramref name="fgdPaths"/> when given, else the root FGDs in &lt;game&gt;/bin.</summary>
    public static FgdSchema? LoadFgd(string baseDir, IReadOnlyList<string> fgdPaths, TextWriter log)
    {
        var roots = fgdPaths.Count > 0 ? fgdPaths : FgdSchema.FindRoots(Path.Combine(baseDir, "bin"));
        if (roots.Count == 0) { log.WriteLine($"fgd: none (no .fgd in {Path.Combine(baseDir, "bin")}; pass --fgd)"); return null; }
        var s = FgdSchema.Load(roots);
        log.WriteLine($"fgd: {string.Join(", ", s.Files.Select(Path.GetFileName))} ({s.Classes.Count} classes{(s.Diagnostics.Count > 0 ? $", {s.Diagnostics.Count} problems" : "")})");
        foreach (var m in s.MissingIncludes) log.WriteLine($"fgd: missing {m}");
        return s;
    }

    public static int Report(MountedFileSystem fs, PackSet packs, FgdSchema? fgd, string map, string lumpFileTag)
    {
        var path = EntityCommands.MapPath(map);
        EntityLump? lump;
        try { lump = File.Exists(map) ? Read(map) : EntityLump.Load(fs, path, lumpFileTag); }
        catch (Exception e) when (e is InvalidDataException or NotSupportedException or EndOfStreamException)
        { Console.Error.WriteLine($"{map}: {e.Message}"); return 1; }
        if (lump is null) { Console.Error.WriteLine($"{path}: not found"); return 2; }
        MapConverter.Convert(lump, packs, fgd, File.Exists(map) ? map : path).Report.Write(Console.Out);
        return 0;
    }

    public static int Scan(MountedFileSystem fs, PackSet packs, FgdSchema? fgd, string dir, string lumpFileTag)
    {
        var reports = new List<ClassReport>();
        var failures = 0;
        foreach (var path in fs.Enumerate(dir, "bsp").Order(StringComparer.Ordinal))
        {
            try { reports.Add(MapConverter.Convert(EntityLump.Load(fs, path, lumpFileTag)!, packs, fgd, path).Report); }
            catch (Exception e) when (e is InvalidDataException or NotSupportedException or EndOfStreamException)
            { Console.WriteLine($"  failed {path}: {e.Message}"); failures++; }
        }
        ClassReport.Merge(reports).Write(Console.Out);
        return failures == 0 ? 0 : 1;
    }

    /// <summary>
    /// Writes stubs for the classes defined in <paramref name="fgdFile"/> (optionally only those the maps use). <paramref name="merged"/> chains
    /// add their own classes from a file of the same name and widen every schema; <paramref name="usedIn"/> adds other games' maps to --used.
    /// </summary>
    public static int Generate(MountedFileSystem fs, FgdSchema? fgd, IReadOnlyList<FgdSchema> merged, string fgdFile, string output, string? ns,
        bool usedOnly, bool redefinitions, string lumpTag, IReadOnlyList<string> usedIn)
    {
        if (fgd is null) return 2;
        if (!fgd.Files.Any(f => Path.GetFileName(f).Equals(Path.GetFileName(fgdFile), StringComparison.OrdinalIgnoreCase)))
        { Console.Error.WriteLine($"{fgdFile} is not in the FGD chain ({string.Join(", ", fgd.Files.Select(Path.GetFileName))})"); return 2; }
        List<FgdSchema> schemas = [fgd, .. merged];
        IEnumerable<string> classes = schemas.SelectMany(s => HandlerStubGenerator.ClassesDefinedIn(s, fgdFile, redefinitions)).Distinct(StringComparer.OrdinalIgnoreCase);
        if (usedOnly)
        {
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            AddUsed(fs, lumpTag, used);
            foreach (var gi in usedIn)
            {
                var info = GameInfo.Load(gi);
                using var other = SearchPathResolver.Mount(info, Path.GetDirectoryName(info.GameInfoDirectory)!, GameProfiles.Resolve(info, null, null), MountOptions.Default);
                AddUsed(other, lumpTag, used);
            }
            classes = classes.Where(used.Contains);
        }
        var list = classes.ToList();
        var name = Path.GetFileNameWithoutExtension(fgdFile);
        var code = HandlerStubGenerator.Generate(schemas, list, new StubOptions(ns ?? $"SourcePack.{char.ToUpperInvariant(name[0])}{name[1..]}", Source: Path.GetFileName(fgdFile)));
        File.WriteAllText(output, code);
        Console.WriteLine($"{output}: {list.Count} handler stubs from {Path.GetFileName(fgdFile)}{(usedOnly ? $" (used by maps of {1 + usedIn.Count} games)" : "")}");
        return 0;
    }

    static void AddUsed(MountedFileSystem fs, string lumpTag, HashSet<string> used)
    {
        foreach (var path in fs.Enumerate("maps", "bsp"))
            try { foreach (var e in EntityLump.Load(fs, path, lumpTag)!.Entities) used.Add(e.ClassName); }
            catch (Exception e) when (e is InvalidDataException or NotSupportedException or EndOfStreamException) { Console.Error.WriteLine($"skipped {path}: {e.Message}"); }
    }

    static EntityLump Read(string file) { using var s = File.OpenRead(file); return EntityLump.Read(s, file); }
}
