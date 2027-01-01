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
    public sealed record Portal(int E, bool Open, bool Second, int To, float[] At, float[] Ahead, float[] Up, float HalfWidth, float HalfHeight, float Lift, bool Walk);

    sealed class Gate
    {
        public required Tracked T;
        public required PortalLogic Logic;
        public Gate? Other;
        public Vector3 At;
        public Quaternion Turn;
        public Portal? Told;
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
            upright ? MathF.Max(0, Floor(g) - Floor(g.Other!)) + 1 : 0, upright);
        if (g.Told is { } told ? told.Open == now.Open && told.To == now.To && told.HalfWidth == now.HalfWidth && told.HalfHeight == now.HalfHeight && Near(told.At, now.At, 0.5f) && Near(told.Ahead, now.Ahead, 0.01f) && Near(told.Up, now.Up, 0.01f) : !now.Open) return;
        if (g.Told?.To != now.To || g.Told?.Open != now.Open)
            o.Log.Add(FormattableString.Invariant($"{g.T.Sim.Source} {(!now.Open ? "closed" : g.Other is null ? "open, leads nowhere" : $"leads to {g.Other.T.Sim.Source}{(upright ? $", {now.Lift:0} up" : ", not for people yet: one of them doesn't stand upright")}")}"));
        g.Told = now;
        o.Portals.Add(now);
        static bool Near(float[] a, float[] b, float by) => a.Zip(b).All(p => MathF.Abs(p.First - p.Second) < by);
    }

    /// <summary>Loose things go through whole as soon as they are about to touch the wall; in the game they are in both places for a moment.</summary>
    void ThingsThrough(float dt, Output o)
    {
        const float Half = 20, Slow = 15;
        if (physics is null) return;
        foreach (var l in loose.Values)
        {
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
