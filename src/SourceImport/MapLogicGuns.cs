using System.Numerics;
using SourcePack.Portal2;
using SourcePacks.Logic;

namespace SourceImport;

/// <summary>Portal guns: who has one, where a shot ends, and whether a portal fits there (CWeaponPortalgun::FirePortal, VerifyPortalPlacement).</summary>
public sealed partial class MapLogic
{
    readonly Dictionary<int, int> armed = [];
    readonly List<Tracked> guns = [], fizzlers = [], noPortals = [], detectors = [];
    int brought;

    void ReadGuns(NextMap? from)
    {
        brought = from is { Fresh: false } ? from.Gun : 0;
        foreach (var t in tracked.Values)
            (t.Sim.Logic switch { PortalGunLogic => guns, FizzlerLogic => fizzlers, NoPortalLogic => noPortals, PortalDetectorLogic => detectors, _ => null })?.Add(t);
        // One that waits in a template has its logic only once it's there.
        foreach (var t in tracked.Values) if (t.Sim.ClassName.Equals("weapon_portalgun", StringComparison.OrdinalIgnoreCase) && !guns.Contains(t)) guns.Add(t);
    }

    void StepGuns(Input input, Output o)
    {
        foreach (var t in detectors)
            if (t.Sim.Logic is PortalDetectorLogic d && !t.Sim.Removed && BoxOf(t) is var (low, high))
                d.See([.. gates.Where(g => g.Works && g.Hung is not null && Meet(low, high, AroundPortal(g.At, g.Turn, g.Logic))).Select(g => (g.Logic.Second, g.Other is not null))]);
        foreach (var t in fizzlers)
            while (t.Sim.Logic is FizzlerLogic f && f.Walked.TryDequeue(out var who))
                if (players.FirstOrDefault(p => ReferenceEquals(p.Value, who)) is { Value: not null } p && armed.TryGetValue(p.Key, out var colours))
                    foreach (var second in new[] { false, true })
                        if ((colours & Colour(second)) != 0 && Own(second) is { Works: true } g)
                        {
                            g.Logic.Close();
                            o.Log.Add($"{t.Sim.Source} closed {g.T.Sim.Source}");
                        }
        if (guns.Count == 0 && brought == 0) return;
        foreach (var gone in armed.Keys.Where(k => !players.ContainsKey(k)).ToList()) armed.Remove(gone);
        foreach (var t in guns)
        {
            if (t.Sim.Logic is not PortalGunLogic gun) continue;
            if (gun.Taken is { } who && handed.Add(t.Sim) && players.FirstOrDefault(p => ReferenceEquals(p.Value, who)) is { Value: not null } p) Arm(p.Key, gun.Colours, o);
            while (gun.Shots.TryDequeue(out var second))
                if (!t.Sim.Removed && Now(t) is var (at, turn)) Shoot(at, Vector3.Transform(Vector3.UnitX, turn), second, null, gun, $"{t.Sim.Source}", o);
        }
        if (brought != 0) foreach (var id in players.Keys) if (!armed.ContainsKey(id)) Arm(id, brought, o);
        foreach (var s in input.Shots)
        {
            if (s is not [var id, var which, var x, var y, var z, var dx, var dy, var dz] || !armed.TryGetValue((int)id, out var colours) || new Vector3(dx, dy, dz) is var way && way.Length() < 1e-4f) continue;
            var second = which != 0;
            if ((colours & Colour(second)) == 0) second = !second; // with only one colour both buttons make that, as in the game
            Shoot(new(x, y, z), Vector3.Normalize(new(dx, dy, dz)), second, players.GetValueOrDefault((int)id), guns.Select(g => g.Sim.Logic).OfType<PortalGunLogic>().FirstOrDefault(), $"player {id}", o);
        }
    }

    readonly HashSet<SimEntity> handed = [];
    static int Colour(bool second) => second ? PortalGunLogic.Orange : PortalGunLogic.Blue;

    void Arm(int player, int colours, Output o)
    {
        armed[player] = armed.GetValueOrDefault(player) | colours;
        var turn = guns.Count > 0 ? Rotation(guns[0].Angles) : Quaternion.Identity;
        o.Guns.Add([player, armed[player], guns.Count > 0 ? guns[0].Sim.Source!.Index : -1, turn.X, turn.Y, turn.Z, turn.W]);
        o.Log.Add($"player {player} has a portal gun: {(armed[player] switch { 1 => "blue", 2 => "orange", _ => "both colours" })}");
    }

    /// <summary>The portal a gun moves: the map's first of that colour (CProp_Portal::FindPortal).</summary>
    Gate? Own(bool second) => gates.FirstOrDefault(g => g.Logic.Group == 0 && g.Logic.Second == second && !g.T.Sim.Removed);

    void Shoot(Vector3 from, Vector3 way, bool second, SimEntity? by, PortalGunLogic? gun, string who, Output o)
    {
        const float Far = 8192;
        var colour = second ? "orange" : "blue";
        gun?.Fired(second);
        string? Try()
        {
            if (Own(second) is not { } g) return "there's no portal to move";
            if (walls is null || physics is null) return "the map's walls or Maps.Physics are missing";
            var to = from + way * Far;
            var wall = walls.Trace(from, to) * Far;
            if (physics.Ray(from, to, true) is not { } hit) return "nothing there";
            var near = hit.Share * Far;
            foreach (var f in fizzlers)
                if (!f.Sim.Removed && f.Sim.Logic is FizzlerLogic { Enabled: true } && BoxOf(f) is var (low, high) && Crosses(from, way, MathF.Min(near, wall), low, high)) return $"{f.Sim.Source} is in the way";
            var ahead = Vector3.Normalize(Vector3.Dot(hit.Normal, way) > 0 ? -hit.Normal : hit.Normal);
            var mover = hit.Hit is null ? null : movers.FirstOrDefault(m => m.Body == hit.Hit).T;
            var moving = mover is null ? null : SurfacesAt(hit.At, ahead);
            if (hit.Hit is not null ? moving is null or [] : near < wall - 3) return $"something else is in the way at {At(hit.At)}{(mover is null ? "" : $", {mover.Sim.Source}")}"; // glass, props, doors
            // On floors and ceilings its top points away from whoever shoots.
            var up = MathF.Abs(ahead.Z) > 0.7f ? way : Vector3.UnitZ;
            up -= ahead * Vector3.Dot(up, ahead);
            if (up.Length() < 0.01f) up = MathF.Abs(ahead.X) < 0.9f ? Vector3.UnitX - ahead * ahead.X : Vector3.UnitY - ahead * ahead.Y;
            up = Vector3.Normalize(up);
            var left = Vector3.Cross(up, ahead);
            var angles = AnglesOf(ahead, left, up);
            var turn = Rotation(angles);
            var flat = data.NoPortal.Where(n => MathF.Abs(Vector3.Dot(new(n[0], n[1], n[2]), ahead)) > 0.99f && MathF.Abs(Vector3.Dot(new(n[0], n[1], n[2]), hit.At) - n[3]) < 1).ToList();
            string? why = null;
            foreach (var (y, z) in Nudges)
            {
                var at = hit.At + left * y + up * z;
                if (Misfit(at, turn, g, flat, moving) is { } no) { why ??= no; continue; }
                g.Logic.Place(at, angles, by);
                g.On = null;
                if (mover is not null && Now(mover) is var (under, turned) && Quaternion.Conjugate(turned) is var back) g.On = (mover, Vector3.Transform(at - under, back), back * turn);
                o.Log.Add($"{who} made {g.T.Sim.Source}, {colour}, at {At(at)}{(y == 0 && z == 0 ? "" : FormattableString.Invariant($", {MathF.Sqrt(y * y + z * z):0} beside where it was aimed"))}{(mover is null ? "" : $", on {mover.Sim.Source}")}");
                return null;
            }
            return $"{why} at {At(hit.At)}";
        }
        if (Try() is not { } reason) return;
        gun?.Missed();
        o.Log.Add($"{who} shot {colour}, no portal: {reason}");
    }

    /// <summary>Where else a portal may go that doesn't fit where it was aimed, nearest first.</summary>
    static readonly (float Y, float Z)[] Nudges = [.. from y in Enumerable.Range(-8, 17) from z in Enumerable.Range(-14, 29) let d = y * y + z * z where d <= 14 * 14 orderby d select (y * 4f, z * 4f)];

    /// <summary>What takes portals in the plane of a point on something that moves, as it stands now. Platforms can lie side by side, so it's that of all of them.</summary>
    List<float[]> SurfacesAt(Vector3 at, Vector3 ahead)
    {
        var found = new List<float[]>();
        foreach (var (t, _) in movers)
        {
            if (t.Sim.Source?.Get("model") is not ['*', ..] key || !int.TryParse(key.AsSpan(1), out var model) || !data.TakesPortal.TryGetValue(model, out var faces) || !Solid(t)) continue;
            var (under, turn) = Now(t);
            foreach (var f in faces)
            {
                var normal = Vector3.Transform(new(f[0], f[1], f[2]), turn);
                if (MathF.Abs(Vector3.Dot(normal, ahead)) < 0.99f) continue;
                var placed = new List<float> { normal.X, normal.Y, normal.Z, f[3] + Vector3.Dot(normal, under) };
                if (MathF.Abs(Vector3.Dot(normal, at) - placed[3]) >= 1) continue;
                for (var i = 4; i + 2 < f.Length; i += 3) { var v = under + Vector3.Transform(new(f[i], f[i + 1], f[i + 2]), turn); placed.AddRange([v.X, v.Y, v.Z]); }
                found.Add([.. placed]);
            }
        }
        return found;
    }

    string? Misfit(Vector3 at, Quaternion turn, Gate own, List<float[]> flat, List<float[]>? moving)
    {
        const float Skin = 1.5f, Edge = 0.97f;
        float wide = own.Logic.HalfWidth, high = own.Logic.HalfHeight;
        var ahead = Vector3.Transform(Vector3.UnitX, turn);
        for (var y = -2; y <= 2; y++)
            for (var z = -4; z <= 4; z++)
            {
                var p = at + Vector3.Transform(new(0, y * wide * Edge / 2, z * high * Edge / 4), turn);
                if (moving is not null)
                {
                    if (!moving.Any(f => Within(f, p)) || walls!.IsSolid(p + ahead * Skin) || physics!.Ray(p + ahead * 6, p + ahead * Skin, true) is not null) return "it doesn't fit";
                    continue;
                }
                if (!walls!.IsSolid(p - ahead * Skin) || walls.IsSolid(p + ahead * Skin)) return "it doesn't fit";
                if (flat.Any(f => Within(f, p))) return "no portal holds on that";
            }
        foreach (var g in gates)
            if (g != own && g.Works && g.Hung is not null && Vector3.Dot(g.Ahead, ahead) > 0.99f && g.Local(at) is var p && MathF.Abs(p.X) < 4 && MathF.Abs(p.Y) < wide + g.Logic.HalfWidth && MathF.Abs(p.Z) < high + g.Logic.HalfHeight)
                return "the other portal is there";
        var box = AroundPortal(at, turn, own.Logic);
        foreach (var t in noPortals)
            if (t.Sim is { Removed: false, Logic: NoPortalLogic { Active: true } } && BoxOf(t) is var (from, to) && Meet(from, to, box)) return "the map allows none there";
        return null;
    }

    /// <summary>Whether a point of its plane is on a surface.</summary>
    static bool Within(float[] f, Vector3 p)
    {
        var (normal, count) = (new Vector3(f[0], f[1], f[2]), (f.Length - 4) / 3);
        Vector3 Corner(int i) => new(f.AsSpan(4 + i % count * 3, 3));
        bool left = false, right = false;
        for (var i = 0; i < count; i++)
        {
            var side = Vector3.Cross(Corner(i + 1) - Corner(i), normal);
            if (side.Length() < 1e-3f) continue;
            var d = Vector3.Dot(Vector3.Normalize(side), p - Corner(i));
            left |= d > 0.1f;
            right |= d < -0.1f;
        }
        return !(left && right);
    }

    (Vector3 Low, Vector3 High)? BoxOf(Tracked t)
    {
        if (BrushOf(t) is not { } b) return null;
        var (at, turn) = Now(t);
        // Brushes of the world are made where they stand; those with an origin around that.
        Vector3 low = new(float.MaxValue), high = new(float.MinValue);
        for (var i = 0; i < 8; i++)
        {
            var p = at + Vector3.Transform(new Vector3((i & 1) == 0 ? b.Mins[0] : b.Maxs[0], (i & 2) == 0 ? b.Mins[1] : b.Maxs[1], (i & 4) == 0 ? b.Mins[2] : b.Maxs[2]), turn);
            (low, high) = (Vector3.Min(low, p), Vector3.Max(high, p));
        }
        return (low, high);
    }

    static (Vector3 Low, Vector3 High) AroundPortal(Vector3 at, Quaternion turn, PortalLogic p)
    {
        Vector3 y = Vector3.Abs(Vector3.Transform(Vector3.UnitY, turn)) * p.HalfWidth, z = Vector3.Abs(Vector3.Transform(Vector3.UnitZ, turn)) * p.HalfHeight, x = Vector3.Abs(Vector3.Transform(Vector3.UnitX, turn)) * 2;
        return (at - x - y - z, at + x + y + z);
    }

    static bool Meet(Vector3 low, Vector3 high, (Vector3 Low, Vector3 High) b) =>
        low.X < b.High.X && high.X > b.Low.X && low.Y < b.High.Y && high.Y > b.Low.Y && low.Z < b.High.Z && high.Z > b.Low.Z;

    static bool Crosses(Vector3 from, Vector3 way, float far, Vector3 low, Vector3 high)
    {
        float enter = 0, leave = far;
        for (var i = 0; i < 3; i++)
        {
            if (MathF.Abs(way[i]) < 1e-6f) { if (from[i] < low[i] || from[i] > high[i]) return false; continue; }
            float a = (low[i] - from[i]) / way[i], b = (high[i] - from[i]) / way[i];
            (enter, leave) = (MathF.Max(enter, MathF.Min(a, b)), MathF.Min(leave, MathF.Max(a, b)));
        }
        return enter <= leave;
    }

    /// <summary>MatrixAngles (mathlib_base.cpp).</summary>
    static Vector3 AnglesOf(Vector3 ahead, Vector3 left, Vector3 up)
    {
        const float Degrees = 180 / MathF.PI;
        var flat = MathF.Sqrt(ahead.X * ahead.X + ahead.Y * ahead.Y);
        return flat > 0.001f ? new(MathF.Atan2(-ahead.Z, flat) * Degrees, MathF.Atan2(ahead.Y, ahead.X) * Degrees, MathF.Atan2(left.Z, up.Z) * Degrees)
            : new(MathF.Atan2(-ahead.Z, flat) * Degrees, MathF.Atan2(-left.X, left.Y) * Degrees, 0);
    }

    /// <summary>Where somebody's feet are who comes out of a portal and stays upright.</summary>
    Vector3 FeetOutOf(Gate to)
    {
        const float Tall = 72, Air = 8, Deep = 200;
        if (to.Ahead.Z > 0.7f) return to.At + new Vector3(0, 0, Air);
        if (to.Ahead.Z < -0.7f) return to.At - new Vector3(0, 0, Tall + Air);
        var at = to.At + to.Ahead * 32;
        var floor = (walls?.Trace(at, at - new Vector3(0, 0, Deep)) ?? 1) * Deep;
        return at - new Vector3(0, 0, MathF.Min(floor, to.Logic.HalfHeight) - 2);
    }
}
