using System.Numerics;
using SourcePack.Base;
using SourcePacks.Logic;

namespace SourceImport;

// In the engine whoever stands on something goes with it (their ground entity). Maps count on it: two scientists walk onto a lift in bm_c0a0b, the gates close and it
// leaves; nothing in the map ties them to it (owner's screenshot, 2026-12-31: they stood in the empty shaft). So people are hooked onto a floor when it starts to
// move and let go when it has stopped, or when they are sent somewhere: places are counted from the map then, not from the lift.
public sealed partial class MapLogic
{
    sealed class Passenger { public required Tracked On; public double Moved; }

    readonly Dictionary<Tracked, Passenger> riding = [];
    readonly Dictionary<Tracked, (Vector3 At, Quaternion Turn)> floors = [];
    List<Tracked>? standers, platforms;

    const double Rested = 0.3; // seconds of standing still before people get off: some lifts stop for a frame at every path_track

    static bool Carries(Tracked t) => t.Sim.Logic is not (ICharacterLogic or TriggerLogic or ButtonLogic);

    void StepPassengers(Output o)
    {
        standers ??= [.. watched.Where(t => t.Sim.Logic is ICharacterLogic)];
        if (standers.Count == 0) return;
        platforms ??= [.. watched.Where(t => Carries(t) && BrushOf(t) is { Solid.Length: > 0 })];
        foreach (var on in platforms)
        {
            var now = Now(on);
            var moved = floors.TryGetValue(on, out var was) && (Vector3.DistanceSquared(was.At, now.At) > 1e-4f || MathF.Abs(Quaternion.Dot(was.Turn, now.Turn)) < 0.9999999f);
            floors[on] = now;
            if (!moved) continue;
            foreach (var p in riding.Values) if (p.On == on) p.Moved = world.Time;
            if (on.Sim.Removed || !on.Pose.Visible) continue;
            foreach (var t in standers)
            {
                // Those the map ties to something go with that; whoever walks isn't stopped for it.
                if (t.Parent is not null || t.Sim.Removed || t.Sim.Logic is not ICharacterLogic { Visible: true, Walking: false } who || !StandsOn(on, was, who.Position)) continue;
                // Their place as if the floor were still where the map put it, which is how everything aboard is counted.
                var back = Rotation(on.Angles) * Quaternion.Conjugate(was.Turn);
                who.Place(on.Origin + Vector3.Transform(who.Position - was.At, back), Heading(back * Rotation(new(0, who.Yaw, 0))));
                t.Pose = Current(t) with { Drawn = t.Sim.Drawn };
                o.Moves.RemoveAll(m => m.E == t.Sim.Source!.Index);
                riding[t] = new() { On = on, Moved = world.Time };
                who.Leaving = () => StepOff(t);
                world.Attachments.Enqueue((t.Sim, on.Sim, null, false));
                o.Log.Add($"{t.Sim.Source} rides on {on.Sim.Source}");
            }
        }
        foreach (var (t, p) in riding.ToList())
            if (t.Sim.Removed || t.Parent is not null && t.Parent != p.On) Forget(t);
            else if (t.Parent == p.On && world.Time - p.Moved > Rested && t.Sim.Logic is ICharacterLogic { Walking: false }) StepOff(t);
    }

    /// <summary>They stay where the floor has taken them, and are counted from the map again.</summary>
    void StepOff(Tracked t)
    {
        if (!riding.ContainsKey(t)) return;
        Forget(t);
        if (t.Parent is null || t.Sim.Logic is not ICharacterLogic who) return;
        var (at, turn) = Carried(t.Parent, who.Position, Rotation(new(0, who.Yaw, 0)));
        t.Parent = null;
        who.Place(at, Heading(turn));
        t.Pose = Current(t) with { Drawn = t.Sim.Drawn };
        world.Attachments.Enqueue((t.Sim, null, null, false));
    }

    void Forget(Tracked t)
    {
        riding.Remove(t);
        if (t.Sim.Logic is ICharacterLogic who) who.Leaving = null;
    }

    static float Heading(Quaternion turn) => Vector3.Transform(Vector3.UnitX, turn) is var f ? MathF.Atan2(f.Y, f.X) * 180 / MathF.PI : 0;

    /// <summary>Whether something solid of it is right under these feet, when it is where <paramref name="place"/> says.</summary>
    bool StandsOn(Tracked on, (Vector3 At, Quaternion Turn) place, Vector3 feet)
    {
        const float Above = 10, Below = 6; // marks hang a little over the floor or sink into it
        if (BrushOf(on) is not { } brush) return false;
        var c = Vector3.Transform(feet - place.At, Quaternion.Conjugate(place.Turn));
        for (var i = 0; i < 2; i++) if (c[i] < brush.Mins[i] || c[i] > brush.Maxs[i]) return false;
        if (c.Z < brush.Mins[2] - Below || c.Z > brush.Maxs[2] + Above) return false;
        bool In(float[] hull, float z)
        {
            for (var i = 0; i + 3 < hull.Length; i += 4) if (hull[i] * c.X + hull[i + 1] * c.Y + hull[i + 2] * z > hull[i + 3]) return false;
            return true;
        }
        // Solid somewhere from just below the feet up to where they may have sunk in, and air at the knees: no wall or door they happen to stand in.
        var under = false;
        foreach (var h in brush.Solid)
        {
            if (In(brush.Hulls[h], c.Z + 24)) return false;
            for (var z = -Above; z <= Below && !under; z += 2) under = In(brush.Hulls[h], c.Z + z);
        }
        return under;
    }
}
