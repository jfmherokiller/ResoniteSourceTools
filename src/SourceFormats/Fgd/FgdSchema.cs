namespace SourceFormats.Fgd;

/// <summary>
/// A loaded FGD chain: <c>@include</c>s resolved relative to the including file's folder, each file loaded once
/// (portal2.fgd includes base.fgd three times via portal.fgd/halflife2.fgd), later class definitions replace earlier ones.
/// </summary>
public sealed class FgdSchema
{
    readonly Dictionary<string, FgdClass> classes = new(StringComparer.OrdinalIgnoreCase);
    // base() binds when the class is defined (fgdlib GDclass::InitFromTokens), so base.fgd's "light : base(Light)"
    // keeps the @BaseClass Light even though the point class then replaces it in the case-insensitive table.
    readonly Dictionary<FgdClass, FgdClass?[]> baseLinks = new(ReferenceEqualityComparer.Instance);
    readonly Dictionary<FgdClass, FgdResolvedClass> resolved = new(ReferenceEqualityComparer.Instance);
    readonly HashSet<string> loaded = new(StringComparer.OrdinalIgnoreCase);
    readonly Func<string, string?> read;

    /// <summary>Files in the order their parsing finished (includes before includers: base.fgd first, the root last).</summary>
    public List<string> Files { get; } = [];
    public IReadOnlyDictionary<string, FgdClass> Classes => classes;
    public List<FgdOverride> Overrides { get; } = [];
    public List<FgdDiagnostic> Diagnostics { get; } = [];
    public List<string> MissingIncludes { get; } = [];
    public (int Min, int Max)? MapSize { get; private set; }

    FgdSchema(Func<string, string?> read) => this.read = read;

    /// <summary>Loads <paramref name="path"/> and its includes from disk (case-insensitive fallback for Linux).</summary>
    public static FgdSchema Load(string path) => Load(path, ReadDisk);

    /// <summary>Loads through a custom reader that returns file text for a full path, or null when missing.</summary>
    public static FgdSchema Load(string path, Func<string, string?> read)
    {
        var s = new FgdSchema(read);
        if (!s.LoadFile(Path.GetFullPath(path))) s.MissingIncludes.Add(path);
        return s;
    }

    /// <summary>Loads several roots into one schema (e.g. a game FGD plus a user's extra FGD).</summary>
    public static FgdSchema Load(IEnumerable<string> paths, Func<string, string?>? read = null)
    {
        var s = new FgdSchema(read ?? ReadDisk);
        foreach (var p in paths)
            if (!s.LoadFile(Path.GetFullPath(p))) s.MissingIncludes.Add(p);
        return s;
    }

    /// <summary>
    /// The top FGDs in a game's <c>bin/</c>: files no other file there includes (INFRA.fgd for INFRA; halflife2.fgd and portal.fgd for
    /// SDK 2013 SP). Empty when the folder is missing.
    /// </summary>
    public static IReadOnlyList<string> FindRoots(string dir)
    {
        if (!Directory.Exists(dir)) return [];
        var files = Directory.EnumerateFiles(dir).Where(f => f.EndsWith(".fgd", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.OrdinalIgnoreCase).ToList();
        var included = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in files)
            foreach (var inc in FgdParser.Parse(File.ReadAllText(f), f).Includes)
                included.Add(Path.GetFileName(inc.Replace('\\', '/')));
        return [.. files.Where(f => !included.Contains(Path.GetFileName(f)))];
    }

    bool LoadFile(string full)
    {
        if (loaded.Contains(full)) return true;
        var text = read(full);
        if (text is null) return false;
        loaded.Add(full);
        var p = FgdParser.Parse(text, full);
        Diagnostics.AddRange(p.Diagnostics);
        if (p.MapSize is { } ms) MapSize = ms;
        var dir = Path.GetDirectoryName(full) ?? "";
        foreach (var item in p.Items)
        {
            if (item is string inc)
            {
                var target = Path.GetFullPath(Path.Combine(dir, inc.Replace('\\', '/')));
                if (!LoadFile(target)) MissingIncludes.Add(target);
            }
            else if (item is FgdClass c)
            {
                baseLinks[c] = c.Bases.Select(b => classes.GetValueOrDefault(b)).ToArray();
                if (classes.TryGetValue(c.Name, out var prev)) Overrides.Add(new FgdOverride(c.Name, prev.SourceFile, c.SourceFile));
                classes[c.Name] = c;
            }
        }
        Files.Add(full);
        return true;
    }

    static string? ReadDisk(string full)
    {
        if (File.Exists(full)) return File.ReadAllText(full);
        // ntfs3/ext4 are case-sensitive: "@include \"Base.fgd\"" must still find base.fgd.
        var dir = Path.GetDirectoryName(full);
        if (dir is null || !Directory.Exists(dir)) return null;
        var name = Path.GetFileName(full);
        var hit = Directory.EnumerateFiles(dir).FirstOrDefault(f => Path.GetFileName(f).Equals(name, StringComparison.OrdinalIgnoreCase));
        return hit is null ? null : File.ReadAllText(hit);
    }

    public FgdClass? Find(string name) => classes.GetValueOrDefault(name);

    /// <summary>The file that first defined <paramref name="name"/> (base.fgd for Portal 2's redefined worldspawn), or null when unknown.</summary>
    public string? OriginFile(string name) =>
        Overrides.FirstOrDefault(o => o.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.PreviousFile ?? Find(name)?.SourceFile;

    /// <summary>Entity classes (everything but <c>@BaseClass</c>).</summary>
    public IEnumerable<FgdClass> EntityClasses => classes.Values.Where(c => c.Kind != FgdClassKind.Base);

    /// <summary>
    /// Flattens a class over base(): bases in listed order (depth-first), first base wins on duplicates, own members override; flags merge.
    /// Bases bind to the definition visible when the class was declared; a base not yet defined then is reported in MissingBases.
    /// </summary>
    public FgdResolvedClass? Resolve(string name) =>
        classes.TryGetValue(name, out var c) ? ResolveCore(c, new HashSet<FgdClass>(ReferenceEqualityComparer.Instance)) : null;

    FgdResolvedClass ResolveCore(FgdClass cls, HashSet<FgdClass> visiting)
    {
        if (resolved.TryGetValue(cls, out var cached)) return cached;
        visiting.Add(cls);
        var ancestors = new List<FgdClass>();
        var missing = new List<string>();
        var helpers = new List<FgdHelper>();
        var kvs = new List<FgdKeyValue>();
        var ins = new List<FgdIo>();
        var outs = new List<FgdIo>();
        var links = baseLinks[cls];
        for (int bi = 0; bi < links.Length; bi++)
        {
            var b = links[bi];
            if (b is null) { missing.Add(cls.Bases[bi]); continue; }
            if (visiting.Contains(b)) { missing.Add(cls.Bases[bi] + " (cycle)"); continue; }
            var r = ResolveCore(b, visiting);
            foreach (var a in r.Ancestors.Append(r.Class))
                if (!ancestors.Contains(a)) ancestors.Add(a);
            foreach (var m in r.MissingBases) if (!missing.Contains(m)) missing.Add(m);
            helpers.AddRange(r.Helpers);
            foreach (var kv in r.KeyValues) AddKeyValue(kvs, kv, overrideExisting: false);
            AddIo(ins, r.Inputs, false);
            AddIo(outs, r.Outputs, false);
        }
        helpers.AddRange(cls.Helpers);
        foreach (var kv in cls.KeyValues) AddKeyValue(kvs, kv, overrideExisting: true);
        AddIo(ins, cls.Inputs, true);
        AddIo(outs, cls.Outputs, true);
        visiting.Remove(cls);
        var res = new FgdResolvedClass(cls, ancestors, missing, helpers, kvs, ins, outs);
        resolved[cls] = res;
        return res;
    }

    static void AddKeyValue(List<FgdKeyValue> list, FgdKeyValue kv, bool overrideExisting)
    {
        int i = list.FindIndex(k => k.Name.Equals(kv.Name, StringComparison.OrdinalIgnoreCase));
        if (i < 0) { list.Add(kv); return; }
        if (kv.IsFlags && list[i].IsFlags)
        {
            // spawnflags from every level combine; the newer entry wins per bit.
            var (older, newer) = overrideExisting ? (list[i], kv) : (kv, list[i]);
            var merged = older.Choices.Where(o => !newer.Choices.Any(n => n.Value == o.Value)).Concat(newer.Choices)
                .OrderBy(c => long.TryParse(c.Value, out var v) ? v : long.MaxValue).ToList();
            list[i] = newer with { Choices = merged };
        }
        else if (overrideExisting) list[i] = kv;
    }

    static void AddIo(List<FgdIo> list, IEnumerable<FgdIo> items, bool overrideExisting)
    {
        foreach (var io in items)
        {
            int i = list.FindIndex(k => k.Name.Equals(io.Name, StringComparison.OrdinalIgnoreCase));
            if (i < 0) list.Add(io);
            else if (overrideExisting) list[i] = io;
        }
    }

    /// <summary>Splits classnames into resolved entity classes, missing ones, and names that only match a <c>@BaseClass</c>.</summary>
    public FgdCoverageReport Coverage(IEnumerable<string> classnames)
    {
        List<string> ok = [], miss = [], baseOnly = [];
        foreach (var n in classnames.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
        {
            var c = Find(n);
            (c is null ? miss : c.Kind == FgdClassKind.Base ? baseOnly : ok).Add(n);
        }
        return new FgdCoverageReport(ok, miss, baseOnly);
    }
}
