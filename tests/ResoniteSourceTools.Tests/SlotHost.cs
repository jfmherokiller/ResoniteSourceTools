using System.Numerics;
using SourceEntities;
using SourceImport;

/// <summary>Stands in for the mod: entities as nested slots, placed the way MapLogicRunner.Place, Reparent and Apply do it (Source axes, no scale). Keep them alike.</summary>
sealed class SlotHost
{
    sealed class Slot { public Slot? Parent; public Vector3 At; public Quaternion Turn = Quaternion.Identity; }
    sealed record Rest(Slot Slot, Vector3 At, Quaternion Turn, Quaternion Parent);

    readonly Dictionary<int, Rest> slots = [];
    readonly Dictionary<int, MapLogic.Move> placed = [];
    readonly Dictionary<int, (Vector3, Quaternion)> homes = [];
    readonly Slot map = new();

    static (Vector3 At, Quaternion Turn) World(Slot? s)
    {
        if (s is null) return (Vector3.Zero, Quaternion.Identity);
        var (at, turn) = World(s.Parent);
        return (at + Vector3.Transform(s.At, turn), turn * s.Turn);
    }

    static void SetParent(Slot s, Slot to)
    {
        var ((at, turn), (from, under)) = (World(s), World(to));
        (s.Parent, s.At, s.Turn) = (to, Vector3.Transform(at - from, Quaternion.Conjugate(under)), Quaternion.Conjugate(under) * turn);
    }

    public int[] Check { get; private set; } = [];
    /// <summary>What the mod sends once a second.</summary>
    public float[][] Places() => [.. Check.Where(slots.ContainsKey).Select(e => Where(e).At is var p ? new[] { e, p.X, p.Y, p.Z } : [])];

    /// <param name="has">Entities the converted file has a node for; null = all of them.</param>
    public SlotHost(EntityLump lump, MapLogic logic, IReadOnlySet<int>? has = null)
    {
        Slot Make(Entity e)
        {
            if (slots.TryGetValue(e.Index, out var have)) return have.Slot;
            e.TryGetVector("origin", out var origin);
            e.TryGetVector("angles", out var angles);
            var s = new Slot { Parent = map, At = origin, Turn = MapLogic.Rotation(angles) };
            if (e.Get("parentname")?.Split(',')[0] is { Length: > 0 } p && lump.Entities.FirstOrDefault(x => p.Equals(x.TargetName, StringComparison.OrdinalIgnoreCase)) is { } parent) SetParent(s, Make(parent));
            homes[e.Index] = World(s);
            slots[e.Index] = new(s, s.At, s.Turn, World(s.Parent).Turn);
            return s;
        }
        foreach (var e in lump.Entities) if (has?.Contains(e.Index) != false) Make(e);
        var setup = logic.Describe();
        Check = setup.Check;
        foreach (var m in setup.Moves) Place(m);
    }

    void Place(MapLogic.Move m)
    {
        if (!slots.TryGetValue(m.E, out var rest)) return;
        var (t, r) = Read(m);
        placed[m.E] = m;
        rest.Slot.At = rest.At + Vector3.Transform(t, Quaternion.Conjugate(rest.Parent));
        rest.Slot.Turn = Quaternion.Conjugate(rest.Parent) * r * rest.Parent * rest.Turn;
    }

    static (Vector3, Quaternion) Read(MapLogic.Move m) => (new(m.T[0], m.T[1], m.T[2]), new(m.R[0], m.R[1], m.R[2], m.R[3]));

    public void Apply(MapLogic.Output o)
    {
        foreach (var c in o.Copies) if (slots.TryGetValue(c[1], out var like)) { slots[c[0]] = like with { Slot = new() { Parent = like.Slot.Parent, At = like.At, Turn = like.Turn } }; homes[c[0]] = homes[c[1]]; }
        var boarding = o.Attached.Where(a => a.FromRest).Select(a => a.E).ToHashSet();
        foreach (var m in o.Moves) if (!boarding.Contains(m.E)) Place(m);
        foreach (var a in o.Attached)
        {
            if (a.Point is not null) continue; // attachments aren't covered here
            if (!slots.TryGetValue(a.E, out var rest)) continue;
            if (a.FromRest && a.To < 0)
            {
                rest.Slot.Parent = map;
                (rest.Slot.At, rest.Slot.Turn) = homes[a.E];
                slots[a.E] = new(rest.Slot, rest.Slot.At, rest.Slot.Turn, Quaternion.Identity);
                continue;
            }
            if (a.FromRest)
            {
                var vehicle = slots.GetValueOrDefault(a.To);
                var to = vehicle?.Slot ?? map;
                var (now, turned) = (to.At, to.Turn);
                Home(rest.Slot, a.E);
                if (vehicle is not null) Home(to, a.To);
                SetParent(rest.Slot, to);
                (to.At, to.Turn) = (now, turned);
                slots[a.E] = new(rest.Slot, rest.Slot.At, rest.Slot.Turn, vehicle is null ? Quaternion.Identity : homes[a.To].Item2);
                continue;

                void Home(Slot s, int e) { var ((at, turn), (from, under)) = (homes[e], World(s.Parent)); (s.At, s.Turn) = (Vector3.Transform(at - from, Quaternion.Conjugate(under)), Quaternion.Conjugate(under) * turn); }
            }
            SetParent(rest.Slot, slots.GetValueOrDefault(a.To)?.Slot ?? map);
            var under = World(rest.Slot.Parent).Turn;
            var (t, r) = placed.TryGetValue(a.E, out var m) ? Read(m) : (Vector3.Zero, Quaternion.Identity);
            slots[a.E] = new(rest.Slot, rest.Slot.At - Vector3.Transform(t, Quaternion.Conjugate(under)), Quaternion.Conjugate(under) * Quaternion.Conjugate(r) * under * rest.Slot.Turn, under);
        }
        foreach (var m in o.Moves) if (boarding.Contains(m.E)) Place(m);
    }

    public (Vector3 At, Quaternion Turn) Where(int entity) => World(slots[entity].Slot);
}
