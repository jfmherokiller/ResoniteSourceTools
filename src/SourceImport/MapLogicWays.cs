using System.Numerics;
using System.Runtime.InteropServices;

namespace SourceImport;

/// <summary>Ways on foot worked out from the floors while converting, for maps the game has no node graph of and places it doesn't reach.</summary>
/// <param name="Places">x, y, z on the ground, as floats.</param>
/// <param name="Links">Pairs of places next to each other, as ints.</param>
public sealed record MadeWays(byte[] Places, byte[] Links)
{
    public static readonly MadeWays None = new([], []);
}

// The engine only joins the nodes a map has (ai_networkmanager.cpp, ComputeConnection) and never makes any for its people; for bots it does, with a grid of points it steps along
// (nav_generate.cpp, SampleStep). This does as the latter, with a person's size: points on all known ground where one fits, each linked to its neighbours when nothing is between.
// The engine's points are 25 apart; 32 is enough here, since they move into the middle of doors.
public sealed partial class MapLogic
{
    const float Grid = 32, Shoulders = 13, Head = 72; // HUMAN_HULL
    const int MostPlaces = 60000, MostSteps = 60000;

    Vector3[] places = [];
    int[][] nextTo = [];
    Dictionary<(int, int), List<int>> placesAt = [];

    static (int, int) Cell(Vector3 p) => ((int)MathF.Floor(p.X / Grid), (int)MathF.Floor(p.Y / Grid));

    void ReadWays()
    {
        places = MemoryMarshal.Cast<byte, Vector3>(data.Ways.Places).ToArray();
        var pairs = MemoryMarshal.Cast<byte, int>(data.Ways.Links);
        var next = new List<int>[places.Length];
        for (var i = 0; i < next.Length; i++) next[i] = [];
        for (var i = 0; i + 1 < pairs.Length; i += 2)
            if ((uint)pairs[i] < (uint)places.Length && (uint)pairs[i + 1] < (uint)places.Length) { next[pairs[i]].Add(pairs[i + 1]); next[pairs[i + 1]].Add(pairs[i]); }
        nextTo = [.. next.Select(n => n.ToArray())];
        placesAt = Enumerable.Range(0, places.Length).GroupBy(i => Cell(places[i])).ToDictionary(g => g.Key, g => g.ToList());
    }

    /// <summary>For the converter: the ways over the ground that is saved with the map.</summary>
    /// <param name="wanted">Where people are or are sent; patches of ground none of these is near are left out.</param>
    public static MadeWays MakeWays(MapLogicData data, IEnumerable<Vector3> wanted) =>
        data.Floors.Length == 0 ? MadeWays.None : new MapLogic(data with { Ways = MadeWays.None }).MakeWays(wanted);

    MadeWays MakeWays(IEnumerable<Vector3> wanted)
    {
        vehicles.Clear(); // they come and go
        var found = new List<Vector3>();
        var at = new Dictionary<(int, int), List<int>>();
        var cells = new HashSet<(int, int)>();
        foreach (var (x, y) in tiles.Keys)
            for (var i = 0; i < Tile / Grid; i++) for (var j = 0; j < Tile / Grid; j++) cells.Add((x * (int)(Tile / Grid) + i, y * (int)(Tile / Grid) + j));
        foreach (var cell in cells.Order())
        {
            if (found.Count >= MostPlaces) break;
            var middle = new Vector2((cell.Item1 + 0.5f) * Grid, (cell.Item2 + 0.5f) * Grid);
            foreach (var z in Heights(middle))
            {
                if (Fit(new(middle, z)) is not { } p) continue;
                if (!at.TryGetValue(cell, out var here)) at[cell] = here = [];
                here.Add(found.Count);
                found.Add(p);
            }
        }

        var links = new List<(int A, int B)>();
        foreach (var (cell, here) in at)
            foreach (var (dx, dy) in new[] { (1, 0), (0, 1), (1, 1), (1, -1) })
                if (at.TryGetValue((cell.Item1 + dx, cell.Item2 + dy), out var there))
                    foreach (var a in here) foreach (var b in there)
                        if (MathF.Abs(found[a].Z - found[b].Z) <= 2 * Grid && Passes(found[a], found[b], 0)) links.Add((a, b));

        // Only what hangs together with a place someone is at or goes to: no roofs, no ground outside.
        var group = Enumerable.Range(0, found.Count).ToArray();
        int Root(int i) { while (group[i] != i) i = group[i] = group[group[i]]; return i; }
        foreach (var (a, b) in links) group[Root(a)] = Root(b);
        var kept = new HashSet<int>();
        foreach (var w in wanted)
        {
            var (x, y) = Cell(w);
            for (var i = -2; i <= 2; i++) for (var j = -2; j <= 2; j++)
                if (at.TryGetValue((x + i, y + j), out var near)) foreach (var n in near) if (found[n].Z - w.Z is > -160 and < 2 * StepHeight) kept.Add(Root(n));
        }
        var number = new int[found.Count];
        var used = new List<Vector3>();
        for (var i = 0; i < found.Count; i++) if (kept.Contains(Root(i))) { number[i] = used.Count; used.Add(found[i]); } else number[i] = -1;
        return new(MemoryMarshal.AsBytes<Vector3>(used.ToArray()).ToArray(),
            MemoryMarshal.AsBytes<int>(links.Where(l => number[l.A] >= 0).SelectMany(l => new[] { number[l.A], number[l.B] }).ToArray()).ToArray());
    }

    /// <summary>The heights of all ground at a place, from below.</summary>
    List<float> Heights(Vector2 p)
    {
        var all = new List<float>();
        if (!tiles.TryGetValue(((int)MathF.Floor(p.X / Tile), (int)MathF.Floor(p.Y / Tile)), out var list)) return all;
        foreach (var t in list) if (HeightOn(t, p.X, p.Y) is { } z) all.Add(z);
        all.Sort();
        for (var i = all.Count - 1; i > 0; i--) if (all[i] - all[i - 1] < 1) all.RemoveAt(i - 1);
        return all;
    }

    /// <summary>Something flat over the ground too high to step on and too low to walk under, such as a desk.</summary>
    bool Low(Vector3 p)
    {
        if (!tiles.TryGetValue(((int)MathF.Floor(p.X / Tile), (int)MathF.Floor(p.Y / Tile)), out var list)) return false;
        foreach (var t in list) if (HeightOn(t, p.X, p.Y) is { } z && z > p.Z + Climb && z < p.Z + Head) return true;
        return false;
    }

    /// <summary>Where a person fits near a place on the ground, moved away from walls; null = nowhere.</summary>
    Vector3? Fit(Vector3 p)
    {
        if (walls is not null && walls.Trace(p + new Vector3(0, 0, 8), p + new Vector3(0, 0, Head - 1)) < 1) return null;
        foreach (var way in new[] { Vector3.UnitX, Vector3.UnitY })
        {
            float right = Room(way), left = Room(-way);
            if (left + right < 2 * Shoulders) return null;
            p += way * (left + right < 32 ? (right - left) / 2 : left < 16 ? 16 - left : right < 16 ? right - 16 : 0);
        }
        if (FloorBetween(p, Climb, Climb) is not { } z) return null;
        p.Z = z;
        return Low(p) ? null : p;

        float Room(Vector3 way) => walls is null ? Grid : walls.Trace(p + new Vector3(0, 0, Waist), p + new Vector3(0, 0, Waist) + way * Grid) * Grid;
    }

    /// <summary>Ground all along, no wall, and nothing too low to walk under, except within <paramref name="near"/> of either end.</summary>
    bool Passes(Vector3 a, Vector3 b, float near)
    {
        var points = new List<Vector3>();
        // Shoulders don't go through corners. At a mark they may: it can be right at a wall.
        if (near == 0 && walls is not null && Vector2.Normalize(new(b.Y - a.Y, a.X - b.X)) * (Shoulders - 1) is var s)
            foreach (var side in new[] { new Vector3(s, Waist), new Vector3(-s, Waist) }) if (walls.Trace(a + side, b + side) < 1) return false;
        if (!FreeBeyond(a, b, near) || FloorBetween(a, StepHeight, StepHeight) is null || !Follow(a, b, points)) return false;
        for (var i = 0; i < points.Count; i++)
            if (i % 2 == 0 && Vector3.Distance(points[i], a) >= near && Vector3.Distance(points[i], b) >= near && Low(points[i])) return false;
        return true;
    }

    /// <summary>A way over the places the converter made, without needless corners; null = none.</summary>
    List<Vector3>? MadeWay(Vector3 from, Vector3 to)
    {
        if (places.Length == 0) return null;
        var ends = Around(to).ToHashSet();
        if (ends.Count == 0) return null;
        var (cost, before, done) = (new Dictionary<int, float>(), new Dictionary<int, int>(), new HashSet<int>());
        var queue = new PriorityQueue<int, float>();
        foreach (var i in Around(from)) { cost[i] = Vector3.Distance(from, places[i]); queue.Enqueue(i, cost[i] + Vector3.Distance(places[i], to)); }
        while (queue.TryDequeue(out var n, out _) && done.Count < MostSteps)
        {
            if (!done.Add(n)) continue;
            if (ends.Contains(n))
            {
                var all = new List<Vector3> { to, places[n] };
                for (var at = n; before.TryGetValue(at, out var b); at = b) all.Add(places[b]);
                all.Add(from);
                all.Reverse();
                return Straighten(all);
            }
            foreach (var i in nextTo[n])
            {
                var total = cost[n] + Vector3.Distance(places[n], places[i]);
                if (done.Contains(i) || cost.TryGetValue(i, out var least) && least <= total || NearVehicle(places[n], places[i]) && !Clear(places[n], places[i])) continue;
                (cost[i], before[i]) = (total, n);
                queue.Enqueue(i, total + Vector3.Distance(places[i], to));
            }
        }
        return null;

        IEnumerable<int> Around(Vector3 p)
        {
            var (x, y) = Cell(p);
            for (var i = -3; i <= 3; i++) for (var j = -3; j <= 3; j++)
                if (placesAt.TryGetValue((x + i, y + j), out var near))
                    foreach (var n in near) if (MathF.Abs(places[n].Z - p.Z) <= StepHeight + Grid && Clear(p, places[n])) yield return n;
        }

        // The corners between the two ends. Farther and farther ahead until something is between.
        List<Vector3> Straighten(List<Vector3> all)
        {
            var way = new List<Vector3>();
            for (var i = 0; i < all.Count - 1;)
            {
                var next = i + 1;
                for (var step = 1; next + step < all.Count;)
                {
                    if (Vector3.Distance(all[i], all[next + step]) <= LongestLink && Passes(all[i], all[next + step], i == 0 || next + step == all.Count - 1 ? NearMark : 0)) { next += step; step *= 2; }
                    else if (step > 1) step = 1;
                    else break;
                }
                i = next;
                if (i < all.Count - 1) way.Add(all[i]);
            }
            return way;
        }
    }
}
