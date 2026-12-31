using System.Numerics;
using SourceFormats.Choreo;

namespace SourceFormats.Models;

/// <summary>
/// Gestures over another sequence, as CBoneSetup::AccumulatePose does it: additive ("delta") animations add to the pose, others replace the bones they weigh, and a
/// sequence's auto layers follow the same way. IK is left out, and so are layers that follow a pose parameter.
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
        var layers = new Layers(set);
        var fps = layers.Raw(gesture).Fps;
        var frames = Math.Clamp((int)MathF.Ceiling(layers.Seconds(gesture) * fps - 0.001f) + 1, 2, 3000);
        var seconds = (frames - 1) / fps;
        var result = new BonePose[frames][];
        for (var f = 0; f < frames; f++)
        {
            var time = f / fps;
            var pose = result[f] = At(below, ends ? float.MaxValue : time);
            var weight = held ? 1 : MathF.Min(1, MathF.Min(time, seconds - time) / MathF.Min(Fade, seconds / 2));
            layers.Accumulate(pose, gesture, (float)f / (frames - 1), Smooth(MathF.Max(0, weight)));
            if (f > 0) Continue(pose, result[f - 1]);
        }
        return new(gesture with { Sequence = gesture.Sequence with { Flags = gesture.Sequence.Flags & ~1 } }, gesture.Name, gesture.Group, fps, result, (0, 0), [$"over '{under.Name}'"]);
    }

    /// <summary>Frames per second of a baked scene; the players draw straight lines between.</summary>
    const float SceneRate = 30;

    /// <summary>
    /// All a scene has one person do, on top of each other as the engine layers them (CBaseFlex::ProcessSequenceSceneEvent, ProcessGestureSceneEvent): each holds only the bones it is made
    /// for, as strongly as its ramp says; later channels go over earlier ones, and the head turns last. With <paramref name="gait"/> over walking: whole-body sequences wait then.
    /// </summary>
    public static SampledSequence? Bake(ModelAnimations set, SceneBody scene, string? gait)
    {
        if (set.FindOrActivity(gait ?? "ACT_IDLE") is not { } under) return null;
        var below = set.Sample(under);
        var layers = new Layers(set);
        var plays = new List<(ChoreoEvent Event, VirtualSequence Sequence, bool Whole)>();
        foreach (var e in scene.Layers)
        {
            var whole = e.Type == "sequence";
            if (whole && gait is not null || e.End <= e.Start || set.FindLayer(e.Param) is not { } found) continue;
            layers.Raw(found); // throws for what can't be read, before anything is made
            plays.Add((e, found, whole));
        }
        var head = Bones(set.Root, scene);
        if (plays.Count == 0 && head is null) return null;
        var frames = Math.Max(2, (int)MathF.Ceiling(scene.Seconds * SceneRate) + 1);
        var result = new BonePose[frames][];
        for (var f = 0; f < frames; f++)
        {
            var time = f / SceneRate;
            var pose = result[f] = At(below, time);
            foreach (var (e, s, whole) in plays)
            {
                float at = time - e.Start, length = e.End - e.Start, fade = whole ? 0.5f : e.Ramp.Length > 0 ? 0 : Fade, after = whole ? 0.3f : 0.1f;
                if (at < 0 || at > length + after) continue;
                var weight = at > length ? ChoreoTrack.Intensity(e.Ramp, length, length) * (1 - (at - length) / after) : ChoreoTrack.Intensity(e.Ramp, at, length);
                if (fade > 0) weight *= Smooth(MathF.Min(1, at / fade));
                if (fade > 0 && !whole) weight *= Smooth(Math.Clamp((length - at) / fade, 0, 1));
                var seconds = layers.Seconds(s);
                // A gesture is stretched over its event; a sequence goes at its own pace and stays in its last pose.
                var cycle = !whole ? e.Cycle(Math.Clamp(at / length, 0, 1)) : seconds <= 0 ? 0 : s.Sequence.Looping ? at / seconds % 1 : MathF.Min(at / seconds, 1);
                layers.Accumulate(pose, s, cycle, weight);
            }
            if (head is { } bones) Turn(set.Root, pose, bones, scene.Head, f);
            if (f > 0) Continue(pose, result[f - 1]);
        }
        var total = (frames - 1) / SceneRate;
        // Steps, sounds and effects of everything in it, where they come by.
        var events = new List<StudioEvent>();
        void Tell(VirtualSequence s, float from, float to, float seconds, bool loops)
        {
            if (seconds <= 0) return;
            foreach (var e in s.Sequence.Events)
                for (var t = from + Math.Clamp(e.Cycle, 0, 1) * seconds; t < MathF.Min(to, total); t += seconds)
                {
                    events.Add(e with { Cycle = t / total });
                    if (!loops) break;
                }
        }
        if (gait is not null || !plays.Any(p => p.Whole)) Tell(under, 0, total, below.Duration, below.Looping);
        foreach (var (e, s, whole) in plays) Tell(s, e.Start, e.End, whole ? layers.Seconds(s) : e.End - e.Start, whole && s.Sequence.Looping);
        var name = under.Sequence with { Label = "scene", Flags = under.Sequence.Flags & ~1, Events = events };
        return new(under with { Sequence = name }, "scene", under.Group, SceneRate, result, (0, 0), [$"{plays.Count} layers over '{under.Name}'"]);
    }

    /// <summary>Quaternion signs that let straight lines between frames take the short way.</summary>
    static void Continue(BonePose[] pose, BonePose[] before)
    {
        for (var b = 0; b < pose.Length; b++) if (Quaternion.Dot(pose[b].Rotation, before[b].Rotation) < 0) pose[b] = pose[b] with { Rotation = -pose[b].Rotation };
    }

    static (int Neck, int Head)? Bones(StudioModel model, SceneBody scene)
    {
        if (scene.Head.Length == 0) return null;
        int Find(string name) => Enumerable.Range(0, model.Bones.Count).FirstOrDefault(b => model.Bones[b].Name.EndsWith(name, StringComparison.OrdinalIgnoreCase), -1);
        return Find("Bip01_Head1") is >= 0 and var head ? (Find("Bip01_Neck1"), head) : null;
    }

    /// <summary>"head_yaw", "head_pitch" and "head_roll" are blends of neck and head in the games' models; here each takes half of the turn, about the person's own axes.</summary>
    static void Turn(StudioModel model, BonePose[] pose, (int Neck, int Head) bones, Vector3[] turns, int frame)
    {
        var angles = turns[Math.Min(frame, turns.Length - 1)];
        if (angles.LengthSquared() < 1e-4f) return;
        if (bones.Neck >= 0) angles /= 2;
        const float Rad = MathF.PI / 180;
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, angles.Y * Rad) * Quaternion.CreateFromAxisAngle(Vector3.UnitY, angles.X * Rad) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, angles.Z * Rad);
        foreach (var bone in (ReadOnlySpan<int>)[bones.Neck, bones.Head])
        {
            if (bone < 0) continue;
            var above = Quaternion.Identity;
            for (var p = model.Bones[bone].Parent; p >= 0; p = model.Bones[p].Parent) above = pose[p].Rotation * above;
            above = Quaternion.Normalize(above);
            pose[bone] = pose[bone] with { Rotation = Quaternion.Normalize(Quaternion.Conjugate(above) * turn * above * pose[bone].Rotation) };
        }
    }

    sealed class Layers(ModelAnimations set)
    {
        readonly Dictionary<int, (BonePose?[][] Frames, float[] Weights, float Fps)> raw = [];
        public (BonePose?[][] Frames, float[] Weights, float Fps) Raw(VirtualSequence s) => raw.TryGetValue(s.Index, out var r) ? r : raw[s.Index] = set.Layer(s);

        /// <summary>Some gestures are only a list of layers over one frame; their length is then the longest layer's.</summary>
        public float Seconds(VirtualSequence s) => set.AutoLayers(s).Select(l => l.Sequence).Append(s).Max(q => (Raw(q).Frames.Length - 1) / Raw(q).Fps);

        public void Accumulate(BonePose[] pose, VirtualSequence s, float cycle, float weight, int depth = 0)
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
