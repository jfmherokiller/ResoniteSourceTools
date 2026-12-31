using System.Numerics;
using SourcePacks.Logic;

namespace SourceImport;

// Only without physics (MapLogicPhysics.cs). Turnstiles and the like: a func_physbox that a phys_hinge ties to the world. The engine leaves them to its physics; here they give way to whoever pushes, which needs no
// physics engine: the box turns to where it's least in anyone's way, and runs on a little.
public sealed partial class MapLogic
{
    sealed class Hinge
    {
        public required Vector3 Pivot, Axis;
        public required MapLogicData.Brush Brush;
        public float Angle, Speed; // degrees, degrees/s

        public Quaternion Turn(float angle) => Quaternion.CreateFromAxisAngle(Axis, angle * MathF.PI / 180);
        public Pose Pose(Tracked t) => MapLogic.Pose.Rest with { Offset = Angle == 0 ? Vector3.Zero : Pivot + Vector3.Transform(t.Origin - Pivot, Turn(Angle)) - t.Origin, Turn = Turn(Angle) };
    }

    readonly Dictionary<Tracked, Hinge> hinges = [];

    void ReadHinges()
    {
        if (physics is not null) return;
        foreach (var h in tracked.Values.Where(t => t.Sim.ClassName.Equals("phys_hinge", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            var (one, two) = (h.Sim.Get("attach1") ?? "", h.Sim.Get("attach2") ?? "");
            if (one.Length > 0 == two.Length > 0 || world.Find(one.Length > 0 ? one : two)?.Source is not { } source) continue; // only what hangs on the world
            var t = tracked[source.Index];
            if (!t.Sim.ClassName.Equals("func_physbox", StringComparison.OrdinalIgnoreCase) || t.Parent is not null || BrushOf(t) is not { Hulls.Length: > 0 } brush) continue;
            // 'hingeaxis' is a second point on the axis.
            var axis = h.Sim.Vector("hingeaxis") - h.Origin;
            hinges[t] = new() { Pivot = h.Origin, Axis = axis.LengthSquared() > 1e-4f ? Vector3.Normalize(axis) : Vector3.UnitZ, Brush = brush };
            t.Moves = true;
        }
    }

    void Swing(double seconds)
    {
        if (hinges.Count == 0 || seconds <= 0) return;
        const float Fastest = 240, Reach = 45, Enough = 0.25f;
        foreach (var (t, h) in hinges)
        {
            if (t.Sim.Removed) continue;
            var size = MathF.Max(new Vector3(h.Brush.Mins).Length(), new Vector3(h.Brush.Maxs).Length()) + 100;
            var people = players.Values.Select(p => p.Vector("origin")).Concat(watched.Where(w => w.Sim.Logic is ICharacterLogic && w.Pose.Visible).Select(w => Now(w).At)).Where(p => Vector3.Distance(p, h.Pivot) < size).ToList();
            float InTheWay(float angle) => people.Sum(p => Overlap(t, h, p, angle));
            var now = people.Count > 0 ? InTheWay(h.Angle) : 0;
            if (now <= Enough)
            {
                if (h.Speed == 0) continue;
                var next = h.Angle + h.Speed * (float)seconds;
                h.Speed *= MathF.Exp(-2 * (float)seconds);
                if (MathF.Abs(h.Speed) < 4 || people.Count > 0 && InTheWay(next) > Enough) h.Speed = 0; // comes to rest, or against somebody
                else h.Angle = next;
                continue;
            }
            var (best, least) = (0f, now);
            for (var a = 1f; a <= Reach; a++)
                foreach (var way in new[] { a, -a })
                    if (InTheWay(h.Angle + way) is var there && there < least - Enough) (best, least) = (way, there);
            if (best == 0) { h.Speed = 0; continue; }
            var turn = MathF.Sign(best) * MathF.Min(MathF.Abs(best), Fastest * (float)seconds);
            h.Angle += turn;
            h.Speed = Math.Clamp(turn / (float)seconds, -90, 90);
        }
    }

    /// <summary>How far somebody standing at a place is inside the box if it were turned that far, summed over its parts.</summary>
    static float Overlap(Tracked t, Hinge h, Vector3 feet, float angle)
    {
        const float Around = 20, Tall = 36; // a player is 16 around; touching has to count
        var rest = Vector3.Transform(feet + new Vector3(0, 0, Tall) - h.Pivot, Quaternion.Conjugate(h.Turn(angle))) + h.Pivot - t.Origin;
        var back = Quaternion.Conjugate(Rotation(t.Angles));
        var p = Vector3.Transform(rest, back);
        var up = Vector3.Transform(Vector3.Transform(Vector3.UnitZ, Quaternion.Conjugate(h.Turn(angle))), back);
        var total = 0f;
        foreach (var hull in h.Brush.Hulls)
        {
            var depth = float.MaxValue;
            for (var i = 0; i + 3 < hull.Length && depth > 0; i += 4)
            {
                var n = new Vector3(hull[i], hull[i + 1], hull[i + 2]);
                var along = Vector3.Dot(n, up);
                depth = MathF.Min(depth, hull[i + 3] - Vector3.Dot(n, p) + Tall * MathF.Abs(along) + Around * MathF.Sqrt(MathF.Max(0, 1 - along * along)));
            }
            if (depth > 0) total += depth;
        }
        return total;
    }
}
