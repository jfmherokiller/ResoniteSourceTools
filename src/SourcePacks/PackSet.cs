using SourceFs;

namespace SourcePacks;

/// <summary>
/// The packs active for one game, registered in dependency order (dependencies first, ties by id) so later packs override earlier
/// handlers. Problems (missing dependency, cycle, duplicate id, a throwing Register) skip the pack and land in <see cref="Diagnostics"/>.
/// </summary>
public sealed class PackSet
{
    readonly Dictionary<string, HandlerRegistration> handlers = new(StringComparer.OrdinalIgnoreCase);
    readonly List<IGamePack> packs = [];
    readonly Dictionary<string, PackMatchKind> matches = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, IoPort> commonInputs = new(StringComparer.OrdinalIgnoreCase);
    readonly List<(IGamePack Pack, PlayerStateDeclaration State)> playerState = [];
    readonly List<(IGamePack Pack, PrefabDeclaration Prefab)> prefabs = [];

    PackSet() { }

    public static PackSet Empty => new();

    /// <summary>Packs in registration order (dependencies first).</summary>
    public IReadOnlyList<IGamePack> Packs => packs;
    /// <summary>Why each registered pack is active, by id.</summary>
    public IReadOnlyDictionary<string, PackMatchKind> Matches => matches;
    public IReadOnlyDictionary<string, HandlerRegistration> Handlers => handlers;
    public IReadOnlyCollection<IoPort> CommonInputs => commonInputs.Values;
    public IReadOnlyList<(IGamePack Pack, PlayerStateDeclaration State)> PlayerState => playerState;
    public IReadOnlyList<(IGamePack Pack, PrefabDeclaration Prefab)> Prefabs => prefabs;
    public List<string> Diagnostics { get; } = [];

    public HandlerRegistration? Find(string className) => handlers.GetValueOrDefault(className);
    public bool IsCommonInput(string input) => commonInputs.ContainsKey(input);

    /// <summary>Activates every pack in <paramref name="selected"/> plus its dependencies, looked up in <paramref name="available"/>.</summary>
    public static PackSet Create(IEnumerable<IGamePack> selected, IEnumerable<IGamePack>? available = null) =>
        Build([.. selected.Select(p => (p, PackMatchKind.Explicit))], available);

    /// <summary>Activates the packs whose <see cref="GameDetection"/> matches <paramref name="info"/>, plus their dependencies.</summary>
    public static PackSet ForGame(IEnumerable<IGamePack> available, GameInfo info)
    {
        var all = available.ToList();
        var roots = new List<(IGamePack, PackMatchKind)>();
        foreach (var p in all)
            if (p.Detection.Match(info) is { } m) roots.Add((p, m));
        return Build(roots, all);
    }

    static PackSet Build(List<(IGamePack Pack, PackMatchKind Match)> roots, IEnumerable<IGamePack>? available)
    {
        var set = new PackSet();
        var byId = new Dictionary<string, IGamePack>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in roots.Select(r => r.Pack).Concat(available ?? []))
        {
            if (!byId.TryGetValue(p.Id, out var have)) byId[p.Id] = p;
            else if (!ReferenceEquals(have, p) && have.GetType() != p.GetType())
                set.Diagnostics.Add($"pack id '{p.Id}' is declared by {have.GetType().FullName} and {p.GetType().FullName}; keeping the first");
        }

        // Depth-first with dependencies before dependents; roots in id order so the result doesn't depend on folder order.
        var done = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase); // id -> loaded ok; absent while visiting
        var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var order = new List<IGamePack>();
        var why = new Dictionary<string, PackMatchKind>(StringComparer.OrdinalIgnoreCase);
        bool Visit(IGamePack p, string chain)
        {
            if (done.TryGetValue(p.Id, out var ok)) return ok;
            if (!visiting.Add(p.Id)) { set.Diagnostics.Add($"pack '{p.Id}': dependency cycle {chain} -> {p.Id}"); return false; }
            ok = true;
            foreach (var dep in p.DependsOn.Order(StringComparer.OrdinalIgnoreCase))
            {
                if (!byId.TryGetValue(dep, out var d)) { set.Diagnostics.Add($"pack '{p.Id}' needs missing pack '{dep}'; skipped"); ok = false; }
                else if (!Visit(d, $"{chain} -> {p.Id}")) ok = false;
                else why.TryAdd(d.Id, PackMatchKind.Dependency);
            }
            visiting.Remove(p.Id);
            done[p.Id] = ok;
            if (ok) order.Add(p);
            return ok;
        }
        foreach (var (pack, match) in roots.OrderBy(r => r.Pack.Id, StringComparer.OrdinalIgnoreCase))
            if (Visit(byId[pack.Id], "")) why[pack.Id] = match;

        foreach (var p in order)
        {
            try
            {
                p.Register(new PackRegistrar(p, set));
                set.packs.Add(p);
                set.matches[p.Id] = why.GetValueOrDefault(p.Id, PackMatchKind.Dependency);
            }
            catch (Exception e)
            {
                // Roll back a half-registered pack so it leaves no stray overrides.
                foreach (var (k, v) in set.handlers.ToList())
                {
                    var r = v;
                    while (r is not null && ReferenceEquals(r.Pack, p)) r = r.Overridden;
                    if (r is null) set.handlers.Remove(k); else set.handlers[k] = r;
                }
                set.playerState.RemoveAll(x => ReferenceEquals(x.Pack, p));
                set.prefabs.RemoveAll(x => ReferenceEquals(x.Pack, p));
                set.Diagnostics.Add($"pack '{p.Id}' failed to register: {e.GetType().Name}: {e.Message}");
            }
        }
        return set;
    }

    internal void AddHandler(HandlerRegistration r) => handlers[r.ClassName] = r;
    internal void AddCommonInputs(IEnumerable<IoPort> inputs) { foreach (var i in inputs) commonInputs[i.Name] = i; }
    internal void AddPlayerState(IGamePack p, PlayerStateDeclaration s) => playerState.Add((p, s));
    internal void AddPrefab(IGamePack p, PrefabDeclaration d) => prefabs.Add((p, d));
}
