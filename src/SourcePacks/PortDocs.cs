namespace SourcePacks;

/// <summary>
/// What one input does or when one output fires, written by a pack from the engine's server code. <see cref="Type"/> overrides the
/// FGD parameter type when the FGD disagrees with the datadesc (the engine converts by the datadesc type).
/// </summary>
public sealed record PortDoc(string Name, string Description, IReadOnlyList<string>? Fires = null, string? Type = null);

public static class PortDocs
{
    /// <summary>
    /// Applies <paramref name="docs"/> to the FGD-declared <paramref name="declared"/> ports by name (case-insensitive) and appends the
    /// documented ports the FGD lacks, so a handler declares everything maps send while keeping its own semantics.
    /// </summary>
    public static IReadOnlyList<IoPort> Describe(IReadOnlyList<IoPort> declared, params PortDoc[] docs)
    {
        var byName = docs.ToDictionary(d => d.Name, StringComparer.OrdinalIgnoreCase);
        var list = declared.Select(p => byName.Remove(p.Name, out var d)
            ? p with { Description = d.Description, Fires = d.Fires, ParamType = d.Type ?? p.ParamType }
            : p).ToList();
        list.AddRange(docs.Where(d => byName.ContainsKey(d.Name)).Select(d => new IoPort(d.Name, d.Type ?? "void", d.Description, d.Fires)));
        return list;
    }

    /// <summary>Ports of several schemas merged by name (first wins), for one handler serving related classes.</summary>
    public static IReadOnlyList<IoPort> Merge(params IReadOnlyList<IoPort>[] lists)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return [.. lists.SelectMany(l => l).Where(p => seen.Add(p.Name))];
    }
}
