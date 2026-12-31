using System.Numerics;
using SourcePack.Base;
using SourcePacks.Logic;

namespace SourceImport;

// How characters get about: along the map's info_nodes, like the engine's, but with links worked out here because the compiled graph isn't in the map. The ground
// comes from the converter's collision (MapLogicData.Floors); the walls are only the world's own.
public sealed partial class MapLogic
{
    const float Waist = 36, LongestLink = 720; // MAX_NODE_LINK_DIST

    readonly List<Vector3> stops = [];
    readonly Dictionary<(int, int), bool> links = [];

    /// <summary>Nothing solid between two standing places; without wall data everything is open.</summary>
    bool Open(Vector3 a, Vector3 b) => walls is null || walls.Trace(a + new Vector3(0, 0, Waist), b + new Vector3(0, 0, Waist)) >= 1;

    static bool Walkable(Vector3 a, Vector3 b) => MathF.Abs(b.Z - a.Z) <= 24 + 0.9f * new Vector2(b.X - a.X, b.Y - a.Y).Length();

    // ---- the ground ----

    const float Pace = 16, StepHeight = 36, Tile = 128;

    Vector3[] ground = [];
    readonly Dictionary<(int, int), List<int>> tiles = [];

    void ReadFloors()
    {
        ground = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, Vector3>(data.Floors).ToArray();
        for (var t = 0; t + 2 < ground.Length; t += 3)
        {
            Vector3 low = Vector3.Min(ground[t], Vector3.Min(ground[t + 1], ground[t + 2])), high = Vector3.Max(ground[t], Vector3.Max(ground[t + 1], ground[t + 2]));
            for (var x = (int)MathF.Floor(low.X / Tile); x <= (int)MathF.Floor(high.X / Tile); x++)
                for (var y = (int)MathF.Floor(low.Y / Tile); y <= (int)MathF.Floor(high.Y / Tile); y++)
                    if (tiles.TryGetValue((x, y), out var list)) list.Add(t); else tiles[(x, y)] = [t];
        }
    }

    float? FloorUnder(Vector3 p, float down) => FloorBetween(p, StepHeight / 2, down);

    /// <summary>The highest ground from <paramref name="up"/> above a place to <paramref name="down"/> below it.</summary>
    float? FloorBetween(Vector3 p, float up, float down)
    {
        if (!tiles.TryGetValue(((int)MathF.Floor(p.X / Tile), (int)MathF.Floor(p.Y / Tile)), out var list)) return null;
        float? best = null;
        foreach (var t in list)
        {
            var (a, b, c) = (ground[t], ground[t + 1], ground[t + 2]);
            var area = (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y);
            if (MathF.Abs(area) < 1e-3f) continue;
            var v = ((p.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (p.Y - a.Y)) / area;
            var w = ((b.X - a.X) * (p.Y - a.Y) - (p.X - a.X) * (b.Y - a.Y)) / area;
            if (v < -1e-3f || w < -1e-3f || v + w > 1.002f) continue;
            var z = a.Z + v * (b.Z - a.Z) + w * (c.Z - a.Z);
            if (z <= p.Z + up && z >= p.Z - down && (best is null || z > best)) best = z;
        }
        return best;
    }

    /// <summary>Follows the ground from one place to another. False = there's a gap or a step too high. Places without known ground prove nothing, so those pass.</summary>
    bool Follow(Vector3 a, Vector3 b, List<Vector3>? points = null)
    {
        if (ground.Length == 0 || FloorBetween(a, StepHeight, StepHeight) is not { } z || FloorBetween(b, StepHeight, StepHeight) is not { } end) return true;
        var flat = new Vector2(b.X - a.X, b.Y - a.Y);
        var steps = (int)MathF.Ceiling(flat.Length() / Pace);
        for (var i = 1; i < steps; i++)
        {
            var at = new Vector3(a.X + flat.X * i / steps, a.Y + flat.Y * i / steps, z);
            if (FloorBetween(at, StepHeight, StepHeight) is not { } next) return false;
            z = next;
            points?.Add(at with { Z = z });
        }
        return MathF.Abs(end - z) <= StepHeight;
    }

    bool Clear(Vector3 a, Vector3 b) => Open(a, b) && Follow(a, b);

    readonly List<string> lost = [];

    /// <summary>
    /// The way to a place, that place included and set on the ground: straight if there's ground all along and no wall between, else over the nodes. When there is none, straight
    /// anyway, through what's in between; the log says so.
    /// </summary>
    IReadOnlyList<Vector3> Route(Vector3 from, Vector3 to)
    {
        // Marks can hang in the air. But if the ground under the walker isn't known, neither is that under the mark: they'd sink through a floor that wasn't saved.
        if (FloorBetween(from, StepHeight, StepHeight) is not null && FloorUnder(to, 160) is { } z) to = to with { Z = z };
        if (Clear(from, to)) return OnGround([from, to]);
        if (stops.Count > 0 && Search(from, to, Clear, links) is { } way) return OnGround([from, .. way, to]);
        if (ground.Length > 0) lost.Add($"CHECK: nobody can walk from {At(from)} to {At(to)}, so they go straight there");
        return stops.Count > 0 && !Open(from, to) && Search(from, to, Open, openLinks) is { } old ? [.. old, to] : [to];
    }

    readonly Dictionary<(int, int), bool> openLinks = [];

    List<Vector3>? Search(Vector3 from, Vector3 to, Func<Vector3, Vector3, bool> free, Dictionary<(int, int), bool> known)
    {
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
            if (n != Start && Vector3.Distance(here, to) <= LongestLink && Walkable(here, to) && free(here, to))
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
                if (cost.TryGetValue(i, out var least) && least <= total) continue;
                bool open;
                if (n == Start) open = free(here, stops[i]);
                else if (!known.TryGetValue((Math.Min(n, i), Math.Max(n, i)), out open)) known[(Math.Min(n, i), Math.Max(n, i))] = open = free(here, stops[i]);
                if (!open) continue;
                (cost[i], before[i]) = (total, n);
                queue.Enqueue(i, total + Vector3.Distance(stops[i], to));
            }
        }
        return null;
    }

    /// <summary>Adds the ups and downs between the corners of a way; the first corner is where they are already.</summary>
    List<Vector3> OnGround(List<Vector3> corners)
    {
        var way = new List<Vector3>();
        for (var i = 1; i < corners.Count; i++)
        {
            var points = new List<Vector3>();
            Follow(corners[i - 1], corners[i], points);
            points.Add(corners[i]);
            var last = corners[i - 1];
            for (var k = 0; k < points.Count - 1; k++)
            {
                // Only where the ground bends.
                var (p, next) = (points[k], points[k + 1]);
                var share = Vector2.Distance(new(p.X, p.Y), new(last.X, last.Y)) / MathF.Max(Vector2.Distance(new(next.X, next.Y), new(last.X, last.Y)), 1e-3f);
                if (MathF.Abs(last.Z + (next.Z - last.Z) * share - p.Z) < 1) continue;
                way.Add(p);
                last = p;
            }
            way.Add(corners[i]);
        }
        return way;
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
