using System.Numerics;

namespace SourceFormats.Models;

/// <summary>
/// Gestures over another sequence, as CBoneSetup::AccumulatePose does it: additive ("delta") animations add to the pose, others replace the bones they weigh, and a
/// sequence's auto layers follow the same way. IK is left out.
/// </summary>
public static class GestureLayers
{
    const int Post = 0x10; // STUDIO_POST
    const int Spline = 0x40, CrossFade = 0x80, NoBlend = 0x200, Local = 0x1000, ByPose = 0x4000; // STUDIO_AL_*
    const float Fade = 0.2f;

    /// <summary><paramref name="gesture"/> played once while <paramref name="under"/> goes on, faded in and out so that it starts and ends in the pose below; unless it's <paramref name="held"/> at some moment of it.</summary>
    public static SampledSequence Bake(ModelAnimations set, VirtualSequence under, VirtualSequence gesture, bool held = false)
    {
        var below = set.Sample(under);
        // A sequence that ends is held in its last pose, and gestures go over that; an idle starts again.
        var ends = !below.Looping && !under.Sequence.Activity.Equals("ACT_IDLE", StringComparison.OrdinalIgnoreCase);
        var raw = new Dictionary<int, (BonePose?[][] Frames, float[] Weights, float Fps)>();
        (BonePose?[][] Frames, float[] Weights, float Fps) Raw(VirtualSequence s) => raw.TryGetValue(s.Index, out var r) ? r : raw[s.Index] = set.Layer(s);
        var main = Raw(gesture);
        var fps = main.Fps;
        // Some gestures are only a list of layers over one frame; their length is then the longest layer's.
        var frames = Math.Max(main.Frames.Length, set.AutoLayers(gesture).Select(l => (int)MathF.Ceiling((Raw(l.Sequence).Frames.Length - 1) / Raw(l.Sequence).Fps * fps) + 1).DefaultIfEmpty(1).Max());
        frames = Math.Clamp(frames, 2, 3000);
        var seconds = (frames - 1) / fps;
        var result = new BonePose[frames][];
        for (var f = 0; f < frames; f++)
        {
            var time = f / fps;
            var pose = result[f] = At(below, ends ? float.MaxValue : time);
            var weight = held ? 1 : MathF.Min(1, MathF.Min(time, seconds - time) / MathF.Min(Fade, seconds / 2));
            Accumulate(pose, gesture, (float)f / (frames - 1), Smooth(MathF.Max(0, weight)), 0);
            if (f == 0) continue;
            for (var b = 0; b < pose.Length; b++) if (Quaternion.Dot(pose[b].Rotation, result[f - 1][b].Rotation) < 0) pose[b] = pose[b] with { Rotation = -pose[b].Rotation };
        }
        return new(gesture with { Sequence = gesture.Sequence with { Flags = gesture.Sequence.Flags & ~1 } }, gesture.Name, gesture.Group, fps, result, (0, 0), [$"over '{under.Name}'"]);

        void Accumulate(BonePose[] pose, VirtualSequence s, float cycle, float weight, int depth)
        {
            if (weight <= 0 || depth > 4) return;
            var (layer, weights, _) = Raw(s);
            var place = Math.Clamp(cycle, 0, 1) * (layer.Length - 1);
            var i = Math.Min((int)place, layer.Length - 1);
            BonePose?[] a = layer[i], b = layer[Math.Min(i + 1, layer.Length - 1)];
            for (var k = 0; k < pose.Length; k++)
            {
                var w = weight * weights[k];
                if (w <= 0 || a[k] is not { } from) continue;
                var to = b[k] ?? from;
                var at = Vector3.Lerp(from.Position, to.Position, place - i);
                var turn = Quaternion.Slerp(from.Rotation, to.Rotation, place - i);
                pose[k] = !s.Sequence.Delta ? new(Vector3.Lerp(pose[k].Position, at, w), Quaternion.Slerp(pose[k].Rotation, turn, w))
                    : new(pose[k].Position + at * w, Quaternion.Normalize((s.Sequence.Flags & Post) != 0 ? pose[k].Rotation * Quaternion.Slerp(Quaternion.Identity, turn, w) : Quaternion.Slerp(Quaternion.Identity, turn, w) * pose[k].Rotation));
            }
            foreach (var l in set.AutoLayers(s))
            {
                if ((l.Flags & (Local | ByPose)) != 0) continue;
                float share = 1, into = cycle, strength = weight;
                if (l.Start != l.End)
                {
                    if (cycle < l.Start || cycle >= l.End) continue;
                    if (cycle < l.Peak && l.Start != l.Peak) share = (cycle - l.Start) / (l.Peak - l.Start);
                    else if (cycle > l.Tail && l.End != l.Tail) share = (l.End - cycle) / (l.End - l.Tail);
                    if ((l.Flags & Spline) != 0) share = Smooth(share);
                    strength = (l.Flags & CrossFade) != 0 && cycle > l.Tail ? share * weight / (1 - weight + share * weight) : (l.Flags & NoBlend) != 0 ? share : weight * share;
                    into = (cycle - l.Start) / (l.End - l.Start);
                }
                Accumulate(pose, l.Sequence, into, strength, depth + 1);
            }
        }
    }

    static float Smooth(float x) => x * x * (3 - 2 * x);

    static BonePose[] At(SampledSequence s, float time)
    {
        var last = s.FrameCount - 1;
        var place = last == 0 ? 0 : s.Looping ? time * s.Fps % last : MathF.Min(time * s.Fps, last);
        var i = Math.Min((int)place, last);
        var (a, b) = (s.Frames[i], s.Frames[Math.Min(i + 1, last)]);
        return [.. a.Select((p, k) => new BonePose(Vector3.Lerp(p.Position, b[k].Position, place - i), Quaternion.Slerp(p.Rotation, b[k].Rotation, place - i)))];
    }
}
