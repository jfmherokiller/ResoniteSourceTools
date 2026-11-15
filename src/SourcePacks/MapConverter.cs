using SourceEntities;
using SourceFormats.Fgd;

namespace SourcePacks;

/// <summary>An input the map sends to a handled class that its handler doesn't declare (and no pack lists as common).</summary>
public sealed record InputUse(string Input, int Count);

/// <summary>
/// One classname in a report: how many entities (and maps) use it, which pack handles it, and where its FGD definition lives.
/// <see cref="FgdFile"/> holds the definition in effect; <see cref="FgdOrigin"/> the first file that defined it (portal2.fgd redefines
/// base.fgd's prop_physics, which still belongs to the Base pack).
/// </summary>
public sealed record ClassCoverage(
    string ClassName, int Entities, int Maps, string? HandledBy, string? FgdFile, FgdClassKind? FgdKind, int BrushEntities,
    IReadOnlyList<InputUse> UndeclaredInputs, string? FgdOrigin = null)
{
    public bool Handled => HandledBy is not null;
    /// <summary>The FGD layer (and so the pack) a class belongs to.</summary>
    public string? Layer => FgdOrigin ?? FgdFile;
}

/// <summary>
/// Handled/unhandled classes for one map or a merged scan. Unhandled classes still convert generically; this is the to-do list for a
/// pack, grouped by the FGD file that defines each class (base.fgd → Base pack, INFRA.fgd → INFRA pack).
/// </summary>
public sealed class ClassReport(IReadOnlyList<string> maps, IReadOnlyList<ClassCoverage> classes, IReadOnlyList<string> diagnostics)
{
    public IReadOnlyList<string> Maps { get; } = maps;
    /// <summary>Most-used first, then by name.</summary>
    public IReadOnlyList<ClassCoverage> Classes { get; } =
        [.. classes.OrderByDescending(c => c.Entities).ThenBy(c => c.ClassName, StringComparer.OrdinalIgnoreCase)];
    public IReadOnlyList<string> Diagnostics { get; } = diagnostics;
    public IEnumerable<ClassCoverage> Handled => Classes.Where(c => c.Handled);
    public IEnumerable<ClassCoverage> Unhandled => Classes.Where(c => !c.Handled);
    public ClassCoverage? this[string className] => Classes.FirstOrDefault(c => c.ClassName.Equals(className, StringComparison.OrdinalIgnoreCase));

    public static ClassReport Merge(IEnumerable<ClassReport> reports)
    {
        var list = reports.ToList();
        var merged = list.SelectMany(r => r.Classes).GroupBy(c => c.ClassName, StringComparer.OrdinalIgnoreCase).Select(g => new ClassCoverage(
            g.First().ClassName, g.Sum(c => c.Entities), g.Sum(c => c.Maps), g.Select(c => c.HandledBy).FirstOrDefault(h => h is not null),
            g.Select(c => c.FgdFile).FirstOrDefault(f => f is not null), g.Select(c => c.FgdKind).FirstOrDefault(k => k is not null),
            g.Sum(c => c.BrushEntities),
            [.. g.SelectMany(c => c.UndeclaredInputs).GroupBy(i => i.Input, StringComparer.OrdinalIgnoreCase)
                .Select(i => new InputUse(i.First().Input, i.Sum(x => x.Count))).OrderByDescending(i => i.Count).ThenBy(i => i.Input, StringComparer.OrdinalIgnoreCase)],
            g.Select(c => c.FgdOrigin).FirstOrDefault(f => f is not null)));
        return new ClassReport([.. list.SelectMany(r => r.Maps)], [.. merged], [.. list.SelectMany(r => r.Diagnostics).Distinct()]);
    }

    public void Write(TextWriter w)
    {
        int Sum(IEnumerable<ClassCoverage> c) => c.Sum(x => x.Entities);
        var title = Maps.Count == 1 ? Maps[0] : $"{Maps.Count} maps";
        w.WriteLine($"{title}: {Sum(Classes)} entities, {Classes.Count} classes; handled {Handled.Count()} classes ({Sum(Handled)} entities), " +
                    $"unhandled {Unhandled.Count()} classes ({Sum(Unhandled)} entities)");
        foreach (var c in Classes)
        {
            var where = c.FgdFile is null ? "not in FGD" : $"{c.FgdFile}{(c.FgdOrigin is { } o ? $" from {o}" : "")}{(c.FgdKind is { } k ? $" {k}" : "")}";
            var maps = Maps.Count > 1 ? $" in {c.Maps} maps" : "";
            var brush = c.BrushEntities > 0 ? $", {c.BrushEntities} brush" : "";
            w.WriteLine($"  {c.Entities,6} {c.ClassName,-36} {(c.Handled ? $"handled by {c.HandledBy}" : "unhandled")} ({where}{brush}){maps}");
            if (c.UndeclaredInputs.Count > 0)
                w.WriteLine($"         undeclared inputs: {string.Join(", ", c.UndeclaredInputs.Select(i => $"{i.Input} x{i.Count}"))}");
        }
        var byFile = Unhandled.GroupBy(c => c.Layer ?? "(not in FGD)").OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase).ToList();
        if (byFile.Count > 0)
        {
            w.WriteLine("  unhandled by FGD file (first definition):");
            foreach (var g in byFile) w.WriteLine($"    {g.Key}: {g.Count()} classes, {Sum(g)} entities");
        }
        foreach (var d in Diagnostics) w.WriteLine($"  warning {d}");
    }
}

/// <summary>A converted map: one <see cref="SceneEntity"/> per lump entity (in lump order) plus its class report.</summary>
public sealed record MapConversion(string Map, EntityLump Lump, IoGraph Graph, IReadOnlyList<SceneEntity> Entities, ClassReport Report);

/// <summary>Runs every entity through its pack handler, or the generic fallback when no pack handles the class.</summary>
public static class MapConverter
{
    public static MapConversion Convert(EntityLump lump, PackSet packs, FgdSchema? fgd = null, string map = "map")
    {
        var graph = new IoGraph(lump);
        var schemas = new Dictionary<string, EntitySchema?>(StringComparer.OrdinalIgnoreCase);
        EntitySchema? SchemaOf(string cls)
        {
            if (fgd is null) return null;
            if (!schemas.TryGetValue(cls, out var s)) schemas[cls] = s = fgd.Resolve(cls) is { } r && r.Class.Kind != FgdClassKind.Base ? EntitySchema.FromFgd(r) : null;
            return s;
        }

        var diagnostics = new List<string>(packs.Diagnostics);
        var scene = new List<SceneEntity>(lump.Entities.Count);
        foreach (var e in lump.Entities)
        {
            if (packs.Find(e.ClassName) is not { } reg) { scene.Add(GenericEntity.Describe(e, graph)); continue; }
            try { scene.Add(reg.Handler.Convert(new HandlerContext(e, graph, reg, SchemaOf(e.ClassName)))); }
            catch (Exception ex)
            {
                // A broken handler must not drop the entity: keep it generic and say why.
                diagnostics.Add($"{e}: handler {reg.Handler.GetType().Name} ({reg.Pack.Id}) threw {ex.GetType().Name}: {ex.Message}; kept generic");
                scene.Add(GenericEntity.Describe(e, graph));
            }
        }

        // Inputs sent to handled classes that their handler doesn't declare: the I/O compiler would have nothing to wire them to.
        var undeclared = new Dictionary<string, Dictionary<string, int>>(StringComparer.OrdinalIgnoreCase);
        foreach (var edge in graph.Edges)
            foreach (var target in edge.Targets)
            {
                if (packs.Find(target.ClassName) is not { } reg) continue;
                var input = edge.Connection.Input;
                if (packs.IsCommonInput(input) || reg.Handler.Inputs.Any(i => i.Name.Equals(input, StringComparison.OrdinalIgnoreCase))) continue;
                if (!undeclared.TryGetValue(target.ClassName, out var d)) undeclared[target.ClassName] = d = new(StringComparer.OrdinalIgnoreCase);
                d[input] = d.GetValueOrDefault(input) + 1;
            }

        var classes = lump.Entities.GroupBy(e => e.ClassName, StringComparer.OrdinalIgnoreCase).Select(g =>
        {
            var def = fgd?.Find(g.Key);
            return new ClassCoverage(g.Key, g.Count(), 1, packs.Find(g.Key)?.Pack.Id,
                def is null ? null : Path.GetFileName(def.SourceFile), def?.Kind,
                g.Count(e => ModelRef.Parse(e.Get("model"))?.Kind == ModelKind.Brush),
                undeclared.TryGetValue(g.Key, out var u)
                    ? [.. u.Select(x => new InputUse(x.Key, x.Value)).OrderByDescending(x => x.Count).ThenBy(x => x.Input, StringComparer.OrdinalIgnoreCase)]
                    : [],
                def is not null && fgd!.OriginFile(g.Key) is { } origin && origin != def.SourceFile ? Path.GetFileName(origin) : null);
        }).ToList();
        diagnostics.AddRange(lump.Warnings);
        return new MapConversion(map, lump, graph, scene, new ClassReport([map], classes, diagnostics));
    }
}
