using System.Numerics;

namespace SourceImport;

/// <summary>
/// Things in people's hands. Resonite puts them wherever the hand is, also into walls; here they are pulled after the hand as bodies (CGrabController does the same), and the host is told where they
/// got to.
/// </summary>
public sealed partial class MapLogic
{
    void Reach(Loose l, Input input, float dt, Output o)
    {
        const float Out = 24, Near = 24, Far = 80, AtOnce = 118, Wait = 0.25f, Long = 1;
        var (at, turn) = physics!.Where(l.Body);
        // The portal it was held through has closed.
        if (l.Beyond is { Other: null } closed)
        {
            l.Beyond = null;
            var p = closed.Local(at);
            at = closed.At + Vector3.Transform(new Vector3(Out, Math.Clamp(p.Y, -closed.Logic.HalfWidth / 2, closed.Logic.HalfWidth / 2), Math.Clamp(p.Z, -closed.Logic.HalfHeight / 2, closed.Logic.HalfHeight / 2)), closed.Turn);
            physics.Put(l.Body, at, turn);
            o.Log.Add($"{l.T.Sim.Source} was held through {closed.T.Sim.Source}, which has closed: back in front of it");
        }
        var hand = l.HeldAt;
        var gate = l.Beyond ?? gates.FirstOrDefault(g => g.Other is not null && g.Local(at) is var p && p.X > -l.Inner && p.X < l.Inner + Near && g.Local(l.HeldAt).X < l.Inner + 4 && MathF.Abs(p.Y) < g.Logic.HalfWidth && MathF.Abs(p.Z) < g.Logic.HalfHeight);
        l.Body.Passing = gate is not null;
        if (gate is not null)
        {
            // Nothing stops it in there but the rim.
            var p = gate.Local(hand);
            float wide = MathF.Max(0, gate.Logic.HalfWidth - l.Inner), high = MathF.Max(0, gate.Logic.HalfHeight - l.Inner);
            if (gate.Local(at).X < l.Inner + 2 || p.X < l.Inner + 2) hand = gate.At + Vector3.Transform(new Vector3(p.X, Math.Clamp(p.Y, -wide, wide), Math.Clamp(p.Z, -high, high)), gate.Turn);
        }
        else if (l.Free is { } free && InWall(l)) physics.Put(l.Body, (at = free.At), free.Turn);

        var far = Vector3.Distance(at, l.HeldAt);
        l.Away = far > Near ? l.Away + dt : 0;
        // A gravity gun draws things in from afar.
        if (!l.ByGun && far > AtOnce || l.Away > (l.ByGun ? Long : Wait))
        {
            // Around a corner, or whoever holds it was moved: it may go there as long as they could have carried it there.
            if (CanReach(l, input)) { physics.Put(l.Body, l.HeldAt, l.HeldTurn); (l.Away, l.Beyond, l.Body.Passing, hand) = (0, null, false, l.HeldAt); }
            else if (far > Far && l.Away > Long && l.CanGrab)
            {
                l.CanGrab = false; // for this step: that takes it out of the hand
                l.Stuck = true;
                l.Away = 0;
                o.Grabs.Add([l.T.Sim.Source!.Index, 0]);
                o.Log.Add($"{l.T.Sim.Source} got stuck at {At(at)}, too far from the hand that held it: dropped");
            }
        }
        physics.Pull(l.Body, (hand, l.HeldTurn));
    }

    /// <summary>Nothing solid between whoever holds it and their hand, and room for it there.</summary>
    bool CanReach(Loose l, Input input)
    {
        if (input.Players.FirstOrDefault(p => (int)p[0] == l.Holder) is not { } who) return false;
        var to = l.HeldAt + Vector3.Transform(l.Middle, l.HeldTurn);
        foreach (var side in new[] { Vector3.Zero, Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ })
            if (walls?.IsSolid(to + side * l.Inner * 0.8f) == true) return false;
        foreach (var eyes in new[] { 56, 28 })
        {
            var from = new Vector3(who[1], who[2], who[3] + eyes);
            if (walls?.Trace(from, to) is < 1) continue;
            if (physics!.Ray(from, to, true) is null) return true;
        }
        return false;
    }

    /// <summary>The host has it at the hand; only what is stopped is somewhere else.</summary>
    void ShowHeld(Loose l, Output o)
    {
        const float Same = 0.5f;
        var (at, turn) = physics!.Where(l.Body);
        var there = Vector3.Distance(at, l.HeldAt) < Same && MathF.Abs(Quaternion.Dot(turn, l.HeldTurn)) > 0.9998f;
        if (there) (at, turn) = (l.HeldAt, l.HeldTurn);
        l.Pose = Posed(l.T, at, turn);
        if (!l.Body.Passing && !InWall(l)) l.Free = (at, turn);
        if (l.ByGun) return; // no hand has it in the host, so it moves like all else
        l.T.Pose = l.T.Pose with { Offset = l.Pose.Offset, Turn = l.Pose.Turn }; // told here, not as a move
        o.Holds.Add([l.T.Sim.Source!.Index, at.X, at.Y, at.Z, l.Pose.Turn.X, l.Pose.Turn.Y, l.Pose.Turn.Z, l.Pose.Turn.W, there ? 1 : 0]);
    }
}
