namespace SourceEntities;

public enum TargetResolution
{
    /// <summary>One or more entities whose targetname matches.</summary>
    ByName,
    /// <summary>No targetname matched, so the engine retried the target as a classname (CEventQueue::ServiceEvents) and found some.</summary>
    ByClassname,
    /// <summary>!self: the entity that owns the output.</summary>
    Self,
    /// <summary>!activator, !caller, player names, !picker and AI-context names, or the "player" classname: known only while the game runs.</summary>
    Runtime,
    /// <summary>Nothing in the map matches (empty target, unknown '!' name, or a name no entity carries).</summary>
    Unresolved,
}

/// <summary>A connection with the entities it reaches in this map.</summary>
public sealed record IoEdge(EntityConnection Connection, TargetResolution Resolution, IReadOnlyList<Entity> Targets)
{
    public override string ToString() => $"{Connection} [{Resolution}{(Targets.Count > 1 ? $" x{Targets.Count}" : "")}]";
}

/// <summary>
/// The map's I/O graph: every output connection resolved against the map's entities the way the event queue does it
/// (targetname first, wildcards by prefix, then classname). Entities spawned at runtime aren't known here.
/// </summary>
public sealed class IoGraph
{
    readonly IReadOnlyList<Entity> entities;
    readonly Dictionary<string, List<Entity>> byName = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, List<Entity>> byClass = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<Entity, List<IoEdge>> incoming = [];
    readonly Dictionary<Entity, List<IoEdge>> outgoing = [];

    /// <summary>Classnames the engine creates at runtime that outputs target by classname.</summary>
    public static readonly IReadOnlySet<string> RuntimeClassnames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "player" };

    public IoGraph(IReadOnlyList<Entity> entities)
    {
        this.entities = entities;
        foreach (var e in entities)
        {
            if (e.TargetName is { } n) Add(byName, n, e);
            Add(byClass, e.ClassName, e);
        }
        var edges = new List<IoEdge>();
        foreach (var e in entities)
        foreach (var c in e.Outputs)
        {
            var edge = Resolve(c);
            edges.Add(edge);
            Add(outgoing, e, edge);
            foreach (var t in edge.Targets) Add(incoming, t, edge);
        }
        Edges = edges;
    }

    public IoGraph(EntityLump lump) : this(lump.Entities) { }

    public IReadOnlyList<Entity> Entities => entities;
    public IReadOnlyList<IoEdge> Edges { get; }
    public IEnumerable<IoEdge> Unresolved => Edges.Where(e => e.Resolution == TargetResolution.Unresolved);

    public IReadOnlyList<IoEdge> Outgoing(Entity e) => outgoing.TryGetValue(e, out var l) ? l : [];
    public IReadOnlyList<IoEdge> Incoming(Entity e) => incoming.TryGetValue(e, out var l) ? l : [];

    /// <summary>Entities whose targetname matches <paramref name="query"/> (exact, case-insensitive, or a trailing-'*' wildcard), in lump order.</summary>
    public IReadOnlyList<Entity> FindByName(string query) => Find(byName, query, e => e.TargetName);

    /// <summary>Entities whose classname matches <paramref name="query"/>, with the same matching rules.</summary>
    public IReadOnlyList<Entity> FindByClassname(string query) => Find(byClass, query, e => e.ClassName);

    IReadOnlyList<Entity> Find(Dictionary<string, List<Entity>> index, string query, Func<Entity, string?> key)
    {
        if (!query.Contains('*')) return index.TryGetValue(query, out var l) ? l : [];
        return entities.Where(e => EntityTarget.NamesMatch(query, key(e))).ToList();
    }

    public IoEdge Resolve(EntityConnection c)
    {
        var target = c.TargetKind;
        switch (target.Kind)
        {
            case TargetKind.Empty or TargetKind.UnknownProcedural:
                return new(c, TargetResolution.Unresolved, []);
            case TargetKind.Self:
                return new(c, TargetResolution.Self, [c.Source]);
            case var _ when target.IsDynamic:
                return new(c, TargetResolution.Runtime, []);
        }
        var named = FindByName(c.Target);
        if (named.Count > 0) return new(c, TargetResolution.ByName, named);
        var classed = FindByClassname(c.Target);
        if (classed.Count > 0) return new(c, TargetResolution.ByClassname, classed);
        if (RuntimeClassnames.Contains(c.Target)) return new(c, TargetResolution.Runtime, []);
        return new(c, TargetResolution.Unresolved, []);
    }

    static void Add<TKey>(Dictionary<TKey, List<Entity>> d, TKey key, Entity e) where TKey : notnull
    {
        if (!d.TryGetValue(key, out var l)) d[key] = l = [];
        l.Add(e);
    }

    static void Add(Dictionary<Entity, List<IoEdge>> d, Entity key, IoEdge e)
    {
        if (!d.TryGetValue(key, out var l)) d[key] = l = [];
        l.Add(e);
    }
}
