using System.Numerics;
using SourcePack.Base;
using SourcePacks.Logic;

namespace SourceImport;

// How characters get about: along the map's info_nodes, like the engine's, but with links worked out here because the compiled graph isn't in the map.
public sealed partial class MapLogic
{
    const float Waist = 36, LongestLink = 720; // MAX_NODE_LINK_DIST

    readonly List<Vector3> stops = [];
    readonly Dictionary<(int, int), bool> links = [];

    /// <summary>Nothing solid between two standing places; without wall data everything is open.</summary>
    bool Open(Vector3 a, Vector3 b) => walls is null || walls.Trace(a + new Vector3(0, 0, Waist), b + new Vector3(0, 0, Waist)) >= 1;

    static bool Walkable(Vector3 a, Vector3 b) => MathF.Abs(b.Z - a.Z) <= 24 + 0.9f * new Vector2(b.X - a.X, b.Y - a.Y).Length();

    /// <summary>Shortest way over the nodes when the straight one is blocked; empty when there is none, and they then walk through what's in between.</summary>
    IReadOnlyList<Vector3> Route(Vector3 from, Vector3 to)
    {
        if (Open(from, to) || stops.Count == 0) return [];
        const int Start = -1;
        var cost = new Dictionary<int, float> { [Start] = 0 };
        var before = new Dictionary<int, int>();
        var queue = new PriorityQueue<int, float>();
        var done = new HashSet<int>();
        queue.Enqueue(Start, 0);
        while (queue.TryDequeue(out var n, out _))
        {
            if (!done.Add(n)) continue;
            var here = n == Start ? from : stops[n];
            if (n != Start && Vector3.Distance(here, to) <= LongestLink && Walkable(here, to) && Open(here, to))
            {
                var way = new List<Vector3>();
                for (var at = n; at != Start; at = before[at]) way.Add(stops[at]);
                way.Reverse();
                return way;
            }
            for (var i = 0; i < stops.Count; i++)
            {
                if (done.Contains(i) || Vector3.Distance(here, stops[i]) is var length && length > LongestLink || !Walkable(here, stops[i])) continue;
                var total = cost[n] + length;
                if (cost.TryGetValue(i, out var known) && known <= total) continue;
                bool open;
                if (n == Start) open = Open(here, stops[i]);
                else if (!links.TryGetValue((Math.Min(n, i), Math.Max(n, i)), out open)) links[(Math.Min(n, i), Math.Max(n, i))] = open = Open(here, stops[i]);
                if (!open) continue;
                (cost[i], before[i]) = (total, n);
                queue.Enqueue(i, total + Vector3.Distance(stops[i], to));
            }
        }
        return [];
    }

    readonly Dictionary<Tracked, Vector3> walkers = [];

    /// <summary>Characters set off triggers too, those that care for them; only looked at while they move.</summary>
    void TouchByCharacters()
    {
        foreach (var t in watched)
        {
            if (t.Sim.Logic is not ICharacterLogic c || t.Sim.Removed) continue;
            var at = c.Position;
            if (walkers.TryGetValue(t, out var last) && last == at) continue;
            walkers[t] = at;
            var id = -2 - t.Sim.Source!.Index; // players have the numbers from 0
            foreach (var (trigger, volume, _) in volumes)
            {
                if (trigger.Sim.Logic is not TriggerLogic) continue;
                var isIn = !trigger.Sim.Removed && Inside(trigger, volume, at, 0);
                if (isIn && inside.Add((trigger.Sim, id))) world.StartTouch(trigger.Sim, t.Sim);
                else if (!isIn && inside.Remove((trigger.Sim, id))) world.EndTouch(trigger.Sim, t.Sim);
            }
        }
    }
}
