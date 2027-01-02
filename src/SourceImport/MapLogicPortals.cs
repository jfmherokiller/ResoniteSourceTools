using System.Numerics;
using SourcePack.Portal2;
using SourcePacks.Logic;

namespace SourceImport;

/// <summary>
/// Portals that come in pairs. The host shows them and takes people through with what Resonite has for both, so that it works for guests too; here it's found out which belong together,
/// and loose things go through.
/// </summary>
public sealed partial class MapLogic
{
    /// <summary>A portal as it is from now on.</summary>
    /// <param name="Second">The orange one.</param>
    /// <param name="To">The entity of the other end; -1 = it leads nowhere.</param>
    /// <param name="Ahead">Away from its wall.</param>
    /// <param name="Lift">How much higher than they went in people come out of <paramref name="To"/>, where the floor lies nearer to that one's middle: they would end up below it.</param>
    /// <param name="Walk">People can walk through: both stand upright.</param>
    public sealed record Portal(int E, bool Open, bool Second, int To, float[] At, float[] Ahead, float[] Up, float HalfWidth, float HalfHeight, float Lift, bool Walk)
    {
        /// <summary>When one of them lies in a floor or ceiling: where the feet of people come out of <paramref name="To"/>. They stay upright.</summary>
        public float[]? Feet { get; init; }
    }

    sealed class Gate
    {
        public required Tracked T;
        public required PortalLogic Logic;
        public Gate? Other;
        public Vector3 At;
        public Quaternion Turn;
        /// <summary>Where the map has it, and where it really hangs.</summary>
        public ((Vector3 At, Quaternion Turn) Map, (Vector3 At, Quaternion Turn) Wall)? Hung;
        public Portal? Told;
        /// <summary>The moving surface a gun put it on, and its place on that.</summary>
        public (Tracked By, Vector3 At, Quaternion Turn)? On;
        public Vector3 Ahead => Vector3.Transform(Vector3.UnitX, Turn);
        public Vector3 Up => Vector3.Transform(Vector3.UnitZ, Turn);
        public bool Works => Logic.Open && !T.Sim.Removed;
        public bool Upright => Up.Z > 0.99f;
        /// <summary>From in front of this one: ahead, to the left, up.</summary>
        public Vector3 Local(Vector3 p) => Vector3.Transform(p - At, Quaternion.Conjugate(Turn));
        /// <summary>What goes in comes out turned half round.</summary>
        public Quaternion Through => Other!.Turn * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI) * Quaternion.Conjugate(Turn);
    }

    readonly List<Gate> gates = [];
    readonly Dictionary<int, Vector3> walked = [];

    void ReadPortals()
    {
        foreach (var t in tracked.Values) if (t.Sim.Logic is PortalLogic p) gates.Add(new() { T = t, Logic = p });
    }

    void StepPortals(Input input, Output o)
    {
        if (gates.Count == 0) return;
        foreach (var g in gates)
        {
            (g.At, g.Turn) = Now(g.T);
            if (g.Logic.Placed is var (at, angles)) (g.At, g.Turn) = (at, Rotation(angles));
            if (g.On is { } on)
            {
                if (g.Works && !Solid(on.By))
                {
                    g.Logic.Close();
                    o.Log.Add($"{on.By.Sim.Source} is gone, and {g.T.Sim.Source} with it");
                }
                var (under, turned) = Now(on.By);
                (g.At, g.Turn) = (under + Vector3.Transform(on.At, turned), Quaternion.Normalize(turned * on.Turn));
                g.Hung = ((g.At, g.Turn), (g.At, g.Turn));
                continue;
            }
            if (g.Hung is not { } hung || hung.Map != (g.At, g.Turn))
            {
                g.Hung = hung = ((g.At, g.Turn), OnWall(g));
                if (MathF.Abs(Quaternion.Dot(hung.Map.Turn, hung.Wall.Turn)) < 0.999f) o.Log.Add($"{g.T.Sim.Source} stands across its wall in the map; turned to lie on it");
            }
            (g.At, g.Turn) = hung.Wall;
        }
        bool Fit(Gate a, Gate b) => a.Works && b.Works && a.Logic.Second != b.Logic.Second && a.Logic.Group == b.Logic.Group;
        foreach (var g in gates)
            if (g.Other is { } other && !Fit(g, other)) g.Other = other.Other = null;
        foreach (var g in gates)
            if (g.Works && g.Other is null && gates.FirstOrDefault(x => x.Other is null && Fit(g, x)) is { } found) (g.Other, found.Other) = (found, g);
        foreach (var g in gates) Tell(g, o);
        ThingsThrough((float)input.Dt, o);
        foreach (var p in input.Players)
        {
            var (id, at) = ((int)p[0], new Vector3(p[1], p[2], p[3]));
            // The host took them through. Out of one they stand close to the other, and were close to the first just before.
            if (walked.TryGetValue(id, out var was) && Vector3.Distance(was, at) > PortalReach / 2)
                foreach (var g in gates)
                    if (g.Other is { } to && Vector3.Distance(was, g.At) < PortalReach && Vector3.Distance(at, to.At) < PortalReach && Vector3.Distance(at, g.At) > Vector3.Distance(at, to.At))
                    {
                        o.Log.Add(FormattableString.Invariant($"player {id} went through {g.T.Sim.Source} to {to.T.Sim.Source}, {At(at)}"));
                        g.Logic.Took(players[id], true, to.Logic);
                        break;
                    }
            walked[id] = at;
        }
    }

    /// <summary>
    /// A map's portals can be a little in the floor, or look the wrong way: portal_blue_2 of testchmb_a_00 stands across its wall, while the frame around it lies on it.
    /// One that fits nowhere, such as on a moving brush, stays as it is.
    /// </summary>
    (Vector3 At, Quaternion Turn) OnWall(Gate g)
    {
        const float Before = 4, Behind = 8, Skin = 2, Most = 16;
        if (walls is null) return (g.At, g.Turn);
        (Vector3 At, int Fits) Try(Quaternion turn)
        {
            Vector3 Way(Vector3 v) => Vector3.Transform(v, turn);
            var (ahead, at) = (Way(Vector3.UnitX), g.At);
            if (walls.Trace(at + ahead * Before, at - ahead * Behind) is > 0 and < 1 and var share) at += ahead * (Before - share * (Before + Behind));
            var fits = 0;
            for (var y = -1; y <= 1; y++)
                for (var z = -1; z <= 1; z++)
                    if (at + Way(new(0, y * g.Logic.HalfWidth * 0.75f, z * g.Logic.HalfHeight * 0.75f)) is var p && walls.IsSolid(p - ahead * Skin) && !walls.IsSolid(p + ahead * Skin)) fits++;
            return (at, fits);
        }
        const int All = 9;
        var (best, turned) = (Try(g.Turn), g.Turn);
        for (var quarter = 1; quarter < 4 && best.Fits < All; quarter++)
        {
            var turn = Quaternion.Normalize(g.Turn * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, quarter * MathF.PI / 2));
            if (Try(turn) is { Fits: All } found) (best, turned) = (found, turn);
        }
        if (best.Fits < All) return (g.At, g.Turn);
        if (Vector3.Transform(Vector3.UnitZ, turned).Z > 0.99f)
        {
            var from = best.At + Vector3.Transform(Vector3.UnitX, turned) * Skin;
            var low = walls.Trace(from, from - new Vector3(0, 0, g.Logic.HalfHeight)) * g.Logic.HalfHeight;
            if (g.Logic.HalfHeight - low is > 0 and < Most and var sunk) best.At.Z += sunk;
        }
        return (best.At, turned);
    }

    const float PortalReach = 130;

    void Tell(Gate g, Output o)
    {
        float[] V(Vector3 v) => [v.X, v.Y, v.Z];
        float Floor(Gate x)
        {
            const float Deep = 200;
            var from = x.At + x.Ahead * 20;
            return walls?.Trace(from, from - new Vector3(0, 0, Deep)) is < 1 and var share ? share * Deep : x.Logic.HalfHeight;
        }
        var upright = g.Other is { } other && g.Upright && other.Upright;
        var now = new Portal(g.T.Sim.Source!.Index, g.Works, g.Logic.Second, g.Other?.T.Sim.Source!.Index ?? -1, V(g.At), V(g.Ahead), V(g.Up), g.Logic.HalfWidth, g.Logic.HalfHeight,
            upright ? MathF.Max(0, Floor(g) - Floor(g.Other!)) + 1 : 0, upright) { Feet = g.Other is { } end && !upright ? V(FeetOutOf(end)) : null };
        if (g.Told is { } told ? told.Open == now.Open && told.To == now.To && told.HalfWidth == now.HalfWidth && told.HalfHeight == now.HalfHeight && Near(told.At, now.At, 0.5f) && Near(told.Ahead, now.Ahead, 0.01f) && (told.Feet is null) == (now.Feet is null) && (told.Feet is null || Near(told.Feet, now.Feet!, 1)) && Near(told.Up, now.Up, 0.01f) : !now.Open) return;
        if (g.Told?.To != now.To || g.Told?.Open != now.Open)
            o.Log.Add(FormattableString.Invariant($"{g.T.Sim.Source} {(!now.Open ? "closed" : g.Other is null ? "open, leads nowhere" : $"leads to {g.Other.T.Sim.Source}{(upright ? $", {now.Lift:0} up" : ", people stay upright")}")}"));
        g.Told = now;
        o.Portals.Add(now);
        static bool Near(float[] a, float[] b, float by) => a.Zip(b).All(p => MathF.Abs(p.First - p.Second) < by);
    }

    /// <summary>In a hand that reaches through: it stays there, as whoever holds it may be about to follow. Let go, it comes out on the other side.</summary>
    void Carry(Loose l)
    {
        const float Jump = 60; // somebody went through with it
        var at = PlaceOf(l);
        var was = l.Carried;
        l.Carried = at;
        if (l.Beyond is { } b && (b.Local(at).X > 0 || was is { } w && Vector3.Distance(w, at) > Jump)) l.Beyond = null;
        if (l.Beyond is not null || was is not { } before || Vector3.Distance(before, at) > Jump) return;
        l.Beyond = gates.FirstOrDefault(g => g.Other is not null && g.Local(before).X > 0 && g.Local(at) is { X: <= 0 } p && MathF.Abs(p.Y) < g.Logic.HalfWidth && MathF.Abs(p.Z) < g.Logic.HalfHeight);
    }

    /// <summary>Let go where it would be lost: through a portal, or inside a wall or outside the map. Null = it's fine where it is.</summary>
    (Vector3 At, Quaternion Turn)? Rescue(Loose l, Output o)
    {
        const float Out = 24;
        var (at, turn) = (PlaceOf(l), Now(l.T).Turn);
        if (l.Beyond is { } g)
        {
            l.Beyond = null;
            var p = g.Local(at);
            float y = Math.Clamp(p.Y, -g.Logic.HalfWidth / 2, g.Logic.HalfWidth / 2), z = Math.Clamp(p.Z, -g.Logic.HalfHeight / 2, g.Logic.HalfHeight / 2);
            if (g.Other is not { } to) // closed meanwhile
            {
                o.Log.Add($"{l.T.Sim.Source} was let go behind {g.T.Sim.Source}, which has closed: back in front of it");
                return (g.At + Vector3.Transform(new Vector3(Out, y, z), g.Turn), turn);
            }
            o.Log.Add($"{l.T.Sim.Source} was put through {g.T.Sim.Source} to {to.T.Sim.Source}");
            g.Logic.Took(l.T.Sim, false, to.Logic);
            return (to.At + Vector3.Transform(new Vector3(Out, -y, z), to.Turn), Quaternion.Normalize(g.Through * turn));
        }
        if (l.Free is not { } free || !InWall(l)) return null;
        o.Log.Add($"{l.T.Sim.Source} was let go inside a wall at {At(at)}: back to {At(free.At)}");
        return free;
    }

    bool InWall(Loose l) => walls?.IsSolid(PlaceOf(l) + Vector3.Transform(l.Middle, Now(l.T).Turn)) == true;

    /// <summary>Loose things go through whole as soon as they are about to touch the wall; in the game they are in both places for a moment.</summary>
    void ThingsThrough(float dt, Output o)
    {
        const float Half = 20, Slow = 15;
        if (physics is null) return;
        foreach (var l in loose.Values)
        {
            if (l.Holder is null) l.Carried = null;
            else Carry(l);
            if (l.Holder is not null || !l.Moves || l.Lost || l.T.Sim.Removed || l.Body.Handle is null) continue;
            var at = PlaceOf(l);
            foreach (var g in gates)
            {
                if (g.Other is not { } to) continue;
                var (from, (way, spin)) = (g.Local(at), physics.Motion(l.Body));
                var speed = -Vector3.Dot(way, g.Ahead);
                if (speed < Slow || from.X < -Half || from.X - speed * dt * 1.5f > Half + 2 || MathF.Abs(from.Y) > g.Logic.HalfWidth || MathF.Abs(from.Z) > g.Logic.HalfHeight) continue;
                var through = g.Through;
                var there = to.At + Vector3.Transform(new Vector3(Half + 4, -from.Y, from.Z), to.Turn);
                var turned = Quaternion.Normalize(through * Now(l.T).Turn);
                physics.Put(l.Body, there, turned);
                physics.Move(l.Body, Vector3.Transform(way, through), Vector3.Transform(spin, through));
                l.Pose = Posed(l.T, there, turned);
                o.Log.Add($"{l.T.Sim.Source} went through {g.T.Sim.Source} to {to.T.Sim.Source}");
                g.Logic.Took(l.T.Sim, false, to.Logic);
                break;
            }
        }
    }
}
