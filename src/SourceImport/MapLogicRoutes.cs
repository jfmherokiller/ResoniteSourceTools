using System.Numerics;
using SourceEntities;
using SourcePack.Base;
using SourcePacks.Logic;

namespace SourceImport;

// How characters get about: along the map's info_nodes, like the engine's, but with links worked out here because the compiled graph isn't in the map. The ground
// comes from the converter's collision (MapLogicData.Floors); the walls are only the world's own. Trains and platforms count as both, where they are at that moment.
public sealed partial class MapLogic
{
    const float Waist = 36, LongestLink = 720; // MAX_NODE_LINK_DIST

    readonly List<Vector3> stops = [];
    readonly Dictionary<(int, int), bool> links = [];

    /// <summary>Nothing solid between two standing places; without wall data everything is open.</summary>
    bool Open(Vector3 a, Vector3 b) => (walls is null || walls.Trace(a + new Vector3(0, 0, Waist), b + new Vector3(0, 0, Waist)) >= 1) && !VehicleBetween(a + new Vector3(0, 0, Waist), b + new Vector3(0, 0, Waist));

    static bool Walkable(Vector3 a, Vector3 b) => MathF.Abs(b.Z - a.Z) <= 24 + 0.9f * new Vector2(b.X - a.X, b.Y - a.Y).Length();

    // ---- vehicles ----

    /// <summary>A solid brush entity that is, or hangs on, a train or platform: where it is now and the box around it.</summary>
    readonly record struct Vehicle(MapLogicData.Brush Brush, Vector3 At, Quaternion Turn, Vector3 Low, Vector3 High);

    readonly List<Tracked> carriers = [];
    readonly List<Vehicle> vehicles = [];
    readonly HashSet<int> aboard = []; // nodes that stand on one while it's where the map put it

    void ReadNodes(EntityLump lump)
    {
        const int Passable = 8; // SF_TRACKTRAIN_PASSABLE, SF_MOVELINEAR_NOTSOLID
        foreach (var t in tracked.Values)
            // Not doors: they're about to open when someone is sent through.
            if (BrushOf(t) is { Solid.Length: > 0 } && t.Sim.Logic is not (TriggerLogic or DoorLogic or ButtonLogic) && !(t.Sim.Logic is ToggleBrushLogic && t.Sim.Int("Solidity") == 1)
                && Chain(t).Any(up => up.Sim.Logic is TrackTrainLogic or MoveLinearLogic) && !(t.Sim.Logic is TrackTrainLogic or MoveLinearLogic && t.Sim.HasSpawnFlag(Passable))) carriers.Add(t);
        PlaceVehicles();
        var graph = data.Graph;
        foreach (var e in lump.Entities)
            if (graph.Air.Length == 0 && e.ClassName.StartsWith("info_node_air", StringComparison.OrdinalIgnoreCase) && e.TryGetVector("origin", out var up)) airNodes.Add(up);
        for (var i = 0; i + 2 < graph.Air.Length; i += 3) airNodes.Add(new(graph.Air[i], graph.Air[i + 1], graph.Air[i + 2]));
        flights = Pairs(graph.Flights, airNodes.Count);
        if (graph.Stops.Length > 0)
        {
            for (var i = 0; i + 2 < graph.Stops.Length; i += 3) Stop(new(graph.Stops[i], graph.Stops[i + 1], graph.Stops[i + 2]));
            linked = Pairs(graph.Ways, stops.Count);
            return;
        }
        foreach (var e in lump.Entities)
        {
            if (!e.ClassName.StartsWith("info_node", StringComparison.OrdinalIgnoreCase) || e.ClassName.Contains("air", StringComparison.OrdinalIgnoreCase) || !e.TryGetVector("origin", out var at)) continue;
            Stop(at);
        }

        void Stop(Vector3 at)
        {
            // The engine works its nodes out with everything where the map put it, so those in a waiting train stand on its floor.
            if (FloorUnder(at, 384) is { } z)
            {
                if (VehicleFloor(at, StepHeight / 2, 384) == z) aboard.Add(stops.Count);
                at.Z = z;
            }
            stops.Add(at);
        }
    }

    // The game's node graph, when there is one: who is next to whom.
    HashSet<int>[]? linked, flights;
    readonly List<Vector3> airNodes = [];

    static HashSet<int>[]? Pairs(int[] pairs, int count)
    {
        if (pairs.Length == 0) return null;
        var next = new HashSet<int>[count];
        for (var i = 0; i < count; i++) next[i] = [];
        for (var i = 0; i + 1 < pairs.Length; i += 2)
            if ((uint)pairs[i] < (uint)count && (uint)pairs[i + 1] < (uint)count) { next[pairs[i]].Add(pairs[i + 1]); next[pairs[i + 1]].Add(pairs[i]); }
        return next;
    }

    /// <summary>A way through the air: straight, else over the nodes there; null = none.</summary>
    IReadOnlyList<Vector3>? FlyRoute(Vector3 from, Vector3 to)
    {
        bool Free(Vector3 a, Vector3 b) => walls is null || walls.Trace(a, b) >= 0.999f;
        if (Free(from, to)) return [to];
        const float Longest = 2048;
        var (cost, before, done) = (new Dictionary<int, float>(), new Dictionary<int, int>(), new HashSet<int>());
        var queue = new PriorityQueue<int, float>();
        for (var i = 0; i < airNodes.Count; i++)
            if (Vector3.Distance(from, airNodes[i]) is var d and < Longest && Free(from, airNodes[i])) { cost[i] = d; queue.Enqueue(i, d + Vector3.Distance(airNodes[i], to)); }
        while (queue.TryDequeue(out var n, out _))
        {
            if (!done.Add(n)) continue;
            if (Vector3.Distance(airNodes[n], to) < Longest && Free(airNodes[n], to))
            {
                var way = new List<Vector3> { to };
                for (int? at = n; at is { } k; at = before.TryGetValue(k, out var b) ? b : null) way.Add(airNodes[k]);
                way.Reverse();
                return way;
            }
            for (var i = 0; i < airNodes.Count; i++)
            {
                if (done.Contains(i) || flights is not null && !flights[n].Contains(i)) continue;
                var length = Vector3.Distance(airNodes[n], airNodes[i]);
                if (length > Longest || cost.TryGetValue(i, out var least) && least <= cost[n] + length || !Free(airNodes[n], airNodes[i])) continue;
                (cost[i], before[i]) = (cost[n] + length, n);
                queue.Enqueue(i, cost[i] + Vector3.Distance(airNodes[i], to));
            }
        }
        return null;
    }

    void PlaceVehicles()
    {
        vehicles.Clear();
        foreach (var t in carriers)
        {
            if (t.Sim.Removed || !t.Pose.Visible) continue;
            var (at, turn) = Now(t);
            var b = BrushOf(t)!;
            Vector3 low = new(float.MaxValue), high = new(float.MinValue);
            for (var i = 0; i < 8; i++)
            {
                var corner = at + Vector3.Transform(new((i & 1) == 0 ? b.Mins[0] : b.Maxs[0], (i & 2) == 0 ? b.Mins[1] : b.Maxs[1], (i & 4) == 0 ? b.Mins[2] : b.Maxs[2]), turn);
                (low, high) = (Vector3.Min(low, corner), Vector3.Max(high, corner));
            }
            vehicles.Add(new(b, at, turn, low, high));
        }
    }

    static bool Meets(in Vehicle v, Vector3 a, Vector3 b)
    {
        Vector3 low = Vector3.Min(a, b), high = Vector3.Max(a, b);
        return low.X <= v.High.X && low.Y <= v.High.Y && low.Z <= v.High.Z && high.X >= v.Low.X && high.Y >= v.Low.Y && high.Z >= v.Low.Z;
    }

    bool NearVehicle(Vector3 a, Vector3 b)
    {
        var room = new Vector3(StepHeight, StepHeight, 2 * StepHeight);
        foreach (var v in vehicles) if (Meets(v, Vector3.Min(a, b) - room, Vector3.Max(a, b) + room)) return true;
        return false;
    }

    /// <summary>Where a line first enters one of the vehicle's hulls, as a share of its length, and how much that face looks up; null = it doesn't, or starts inside.</summary>
    static (float Share, float Up)? Enter(in Vehicle v, Vector3 a, Vector3 b)
    {
        if (!Meets(v, a, b)) return null;
        var back = Quaternion.Conjugate(v.Turn);
        Vector3 from = Vector3.Transform(a - v.At, back), to = Vector3.Transform(b - v.At, back), up = Vector3.Transform(Vector3.UnitZ, back);
        (float Share, float Up)? first = null;
        foreach (var h in v.Brush.Solid)
        {
            var hull = v.Brush.Hulls[h];
            float enter = -1, leave = 1, face = 0;
            for (var i = 0; i + 3 < hull.Length && enter < leave; i += 4)
            {
                var n = new Vector3(hull[i], hull[i + 1], hull[i + 2]);
                float d1 = Vector3.Dot(n, from) - hull[i + 3], d2 = Vector3.Dot(n, to) - hull[i + 3];
                if (d1 > 0 && d2 > 0) { enter = 2; break; }
                if (d1 <= 0 && d2 <= 0) continue;
                var share = d1 / (d1 - d2);
                if (d1 > 0) { if (share > enter) (enter, face) = (share, Vector3.Dot(n, up)); }
                else leave = MathF.Min(leave, share);
            }
            if (enter >= 0 && enter < leave && (first is null || enter < first.Value.Share)) first = (enter, face);
        }
        return first;
    }

    bool VehicleBetween(Vector3 a, Vector3 b)
    {
        foreach (var v in vehicles) if (Enter(v, a, b) is not null) return true;
        return false;
    }

    float? VehicleFloor(Vector3 p, float up, float down)
    {
        float? best = null;
        foreach (var v in vehicles)
            if (Enter(v, p + new Vector3(0, 0, up), p - new Vector3(0, 0, down)) is { Up: >= 0.6f } hit && p.Z + up - hit.Share * (up + down) is var z && (best is null || z > best)) best = z;
        return best;
    }

    // ---- the ground ----

    const float Pace = 8, StepHeight = 36, Climb = 20, Tile = 128; // places may hang StepHeight off the ground; people climb 18 (sv_stepsize) and a bit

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
        var best = VehicleFloor(p, up, down);
        if (!tiles.TryGetValue(((int)MathF.Floor(p.X / Tile), (int)MathF.Floor(p.Y / Tile)), out var list)) return best;
        foreach (var t in list)
        {
            if (HeightOn(t, p.X, p.Y) is not { } z) continue;
            if (z <= p.Z + up && z >= p.Z - down && (best is null || z > best)) best = z;
        }
        return best;
    }

    /// <summary>How high a triangle of the ground is there; null = it isn't there.</summary>
    float? HeightOn(int t, float x, float y)
    {
        var (a, b, c) = (ground[t], ground[t + 1], ground[t + 2]);
        var area = (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y);
        if (MathF.Abs(area) < 1e-3f) return null;
        var v = ((x - a.X) * (c.Y - a.Y) - (c.X - a.X) * (y - a.Y)) / area;
        var w = ((b.X - a.X) * (y - a.Y) - (x - a.X) * (b.Y - a.Y)) / area;
        return v < -1e-3f || w < -1e-3f || v + w > 1.002f ? null : a.Z + v * (b.Z - a.Z) + w * (c.Z - a.Z);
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
            if (FloorBetween(at, Climb, Climb) is not { } next) return false;
            z = next;
            points?.Add(at with { Z = z });
        }
        return MathF.Abs(end - z) <= Climb;
    }

    bool Clear(Vector3 a, Vector3 b) => Open(a, b) && Follow(a, b);

    const float NearMark = 40; // units from either end where things may stand in the way: people sit down on chairs and get up from desks
    static readonly float[] Shins = [20, 44];
    readonly Dictionary<(int, int), bool> freeLinks = [];

    /// <summary>
    /// As <see cref="Clear"/>, and no furniture either: desks, crates and machines are no part of the walls, but of what loose things bump into. Doors and loose things don't count; the
    /// first open and the others give way.
    /// </summary>
    bool Free(Vector3 a, Vector3 b) => FreeBeyond(a, b, NearMark);

    bool FreeBeyond(Vector3 a, Vector3 b, float near)
    {
        var points = new List<Vector3> { a };
        if (!Open(a, b) || !Follow(a, b, points)) return false;
        points.Add(b);
        if (physics is null) return true;
        for (var i = 1; i < points.Count; i++)
        {
            var (from, to) = (points[i - 1], points[i]);
            // Long stretches of unknown ground come as one piece.
            var pieces = Math.Max(1, (int)MathF.Ceiling(Vector3.Distance(from, to) / 32));
            for (var k = 0; k < pieces; k++)
            {
                Vector3 p = Vector3.Lerp(from, to, (float)k / pieces), q = Vector3.Lerp(from, to, (k + 1f) / pieces);
                if (Vector3.Distance(q, a) < near || Vector3.Distance(p, b) < near || Vector3.Distance(p, a) < near || Vector3.Distance(q, b) < near) continue;
                foreach (var up in Shins) if (Blocked(p with { Z = p.Z + up }, q with { Z = q.Z + up })) return false;
            }
        }
        return true;
    }

    bool Blocked(Vector3 from, Vector3 to)
    {
        for (var tries = 0; tries < 4 && physics!.Ray(from, to) is var (hit, at, _, share); tries++)
        {
            if (hit is null) return true;
            if (share > 0.95f) return false;
            from = at + Vector3.Normalize(to - from); // on behind it
        }
        return false;
    }

    /// <summary>The way without furniture in it, over the game's graph if there is one; null = none.</summary>
    List<Vector3>? FreeWay(Vector3 from, Vector3 to) =>
        stops.Count == 0 ? null : linked is not null && Search(from, to, Free, freeLinks, linked) is { } known ? known : Search(from, to, Free, freeLinks);

    readonly List<string> lost = [];

    /// <summary>
    /// The way to a place, that place included and set on the ground: straight if there's ground all along and neither wall nor furniture between, else over the nodes, else past the
    /// walls only. When there is none, straight anyway, through what's in between; the log says so.
    /// </summary>
    IReadOnlyList<Vector3> Route(Vector3 from, Vector3 to)
    {
        PlaceVehicles();
        // Marks can hang in the air. But if the ground under the walker isn't known, neither is that under the mark: they'd sink through a floor that wasn't saved.
        if (FloorBetween(from, StepHeight, StepHeight) is not null && FloorUnder(to, 160) is { } z) to = to with { Z = z };
        if (Free(from, to)) return OnGround([from, to]);
        if (physics is not null && (FreeWay(from, to) ?? MadeWay(from, to)) is { } round) return OnGround([from, .. round, to]);
        if (Clear(from, to)) return OnGround([from, to]);
        if (stops.Count > 0 && (Search(from, to, Clear, links, linked) ?? (linked is null ? null : Search(from, to, Clear, links))) is { } way) return OnGround([from, .. way, to]);
        if (MadeWay(from, to) is { } made) return OnGround([from, .. made, to]);
        if (ground.Length > 0) lost.Add($"CHECK: nobody can walk from {At(from)} to {At(to)}, so they go straight there");
        return stops.Count > 0 && !Open(from, to) && Search(from, to, Open, openLinks) is { } old ? [.. old, to] : [to];
    }

    bool Reaches(Vector3 from, Vector3 to)
    {
        PlaceVehicles();
        if (FloorUnder(to, 160) is { } z) to.Z = z;
        return Walkable(from, to) && Clear(from, to) || stops.Count > 0 && (Search(from, to, Clear, links, linked) ?? (linked is null ? null : Search(from, to, Clear, links))) is not null || MadeWay(from, to) is not null;
    }

    readonly Dictionary<(int, int), bool> openLinks = [];

    List<Vector3>? Search(Vector3 from, Vector3 to, Func<Vector3, Vector3, bool> free, Dictionary<(int, int), bool> known, HashSet<int>[]? graph = null)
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
                // What the game's graph says between two nodes counts: it knows stairs, ledges and how wide people are.
                var given = graph is not null && n != Start && graph[n].Contains(i);
                if (graph is not null && n != Start && !given) continue;
                if (done.Contains(i) || Vector3.Distance(here, stops[i]) is var length && length > LongestLink && !given || !given && !Walkable(here, stops[i])) continue;
                var total = cost[n] + length;
                if (cost.TryGetValue(i, out var least) && least <= total) continue;
                bool open;
                if (aboard.Contains(i) && FloorBetween(stops[i], StepHeight, StepHeight) is null) continue; // its train is away
                if (n == Start || NearVehicle(here, stops[i])) open = free(here, stops[i]); // that can be different next time
                else if (given) open = true;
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
    readonly Dictionary<Tracked, (Vector3, Quaternion)> arrivals = [];

    /// <summary>
    /// Carts, trains, lifts and doors set off triggers for "everything" (spawnflag 64), with all that hangs on them (CPhysicsPushedEntities::FinishPush). Black Mesa's
    /// disaster starts when the cart arrives. What physics moves is in StepPhysics.
    /// </summary>
    void TouchByMovers()
    {
        foreach (var t in watched)
        {
            if (t.Sim.Removed || t.Sim.Logic is ICharacterLogic or TriggerLogic || loose.ContainsKey(t) || !(t.Moves || t.Parent is not null) || ShapeOf(t) is not var (mins, maxs)) continue;
            var place = Now(t);
            if (arrivals.TryGetValue(t, out var last) && last == place) continue;
            var first = !arrivals.ContainsKey(t);
            arrivals[t] = place;
            if (first) continue; // standing where the map put it isn't arriving
            Vector3 low = new(mins), high = new(maxs), half = (high - low) / 2, centre = place.At + Vector3.Transform((low + high) / 2, place.Turn);
            var turn = Matrix4x4.CreateFromQuaternion(place.Turn);
            half = Vector3.Abs(new(turn.M11, turn.M12, turn.M13)) * half.X + Vector3.Abs(new(turn.M21, turn.M22, turn.M23)) * half.Y + Vector3.Abs(new(turn.M31, turn.M32, turn.M33)) * half.Z;
            var id = -2 - t.Sim.Source!.Index;
            foreach (var (trigger, volume, _) in volumes)
            {
                if (trigger.Sim.Logic is not TriggerLogic logic || !trigger.Sim.HasSpawnFlag(64) || Chain(trigger).Contains(t) || Chain(t).Contains(trigger)) continue;
                var isIn = !trigger.Sim.Removed && Meets(trigger, volume, centre, half);
                if (isIn && logic.PassesFilters(t.Sim) && inside.Add((trigger.Sim, id))) world.StartTouch(trigger.Sim, t.Sim);
                else if (!isIn && inside.Remove((trigger.Sim, id))) world.EndTouch(trigger.Sim, t.Sim);
            }
        }
    }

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
