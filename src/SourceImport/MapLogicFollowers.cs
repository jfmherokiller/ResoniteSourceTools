using System.Numerics;
using System.Runtime.InteropServices;
using SourcePacks.Logic;

namespace SourceImport;

/// <summary>
/// The solid parts of things that play sequences (hatches, machines, big doors) go where their bones go, so that loose things lie on them and get pushed (CBoneFollowerManager).
/// The host plays the same clips from the same moment on; people touch what is seen there.
/// </summary>
public sealed partial class MapLogic
{
    sealed class Playing
    {
        public required Tracked T;
        public required string Set;
        public int Plays, Clip = -1;
        public double At;
        public readonly List<(PhysicsWorld.Body Body, int Bone, Vector3 Start)> Parts = [];
    }

    readonly List<Playing> followed = [];
    readonly Dictionary<(int Clip, int Bone), (float[] Places, float[] Turns)> tracks = [];

    void ReadFollowers(PhysicsData d)
    {
        foreach (var of in d.Followers.GroupBy(f => f.Entity))
        {
            if (!tracked.TryGetValue(of.Key, out var t) || t.Sim.Logic is not IAnimatedLogic || !data.Animated.TryGetValue(of.Key, out var set)) continue;
            var p = new Playing { T = t, Set = set };
            foreach (var f in of)
            {
                if ((uint)f.Shape >= (uint)d.Shapes.Length || physics!.AddShape([.. d.Shapes[f.Shape].Hulls.Select(PhysicsData.Read)], ScaleOf(t), d.Shapes[f.Shape].Mass) is not { } s) continue;
                p.Parts.Add((new() { Kind = PhysicsWorld.Kind.Mover, Mass = s.Mass, Shape = s.Shape, Centre = s.Centre, Inertia = s.Inertia }, f.Bone, new(f.At)));
            }
            if (p.Parts.Count > 0) followed.Add(p);
        }
    }

    bool followersTold;

    void Follow(float dt, Output o)
    {
        if (!followersTold && followed.Count > 0) o.Log.Add($"{followed.Sum(p => p.Parts.Count)} solid parts of {followed.Count} things move with their animations: {string.Join(", ", followed.Take(6).Select(p => p.T.Sim.Source))}");
        followersTold = true;
        foreach (var p in followed)
        {
            if (!Solid(p.T)) { foreach (var x in p.Parts) physics!.Leave(x.Body); continue; }
            var logic = (IAnimatedLogic)p.T.Sim.Logic!;
            if (logic.Plays != p.Plays)
            {
                p.Plays = logic.Plays;
                // One it doesn't have: it stays as it is, as what is seen does.
                if (logic.Sequence is { } name && clips.TryGetValue((p.Set, name.ToLowerInvariant()), out var clip)) (p.Clip, p.At) = (clip, logic.From);
            }
            else p.At += dt * logic.PlaybackRate;
            var (at, turn) = Now(p.T);
            var scale = ScaleOf(p.T);
            foreach (var (body, bone, rest) in p.Parts)
            {
                var (place, turned) = p.Clip < 0 ? (rest, Quaternion.Identity) : Bone(p.Clip, bone, p.At) ?? (rest, Quaternion.Identity);
                var (to, way) = (at + Vector3.Transform(place * scale, turn), Quaternion.Normalize(turn * turned));
                if (body.Handle is null) { physics!.Put(body, to, way); physics.Enter(body, true, false); }
                else physics!.Drive(body, to, way, dt);
            }
        }
    }

    /// <summary>Where a bone is at a moment of a clip; null = the clip doesn't have it.</summary>
    (Vector3 At, Quaternion Turn)? Bone(int clip, int bone, double at)
    {
        var c = data.Clips[clip];
        if (!tracks.TryGetValue((clip, bone), out var t))
        {
            var i = Array.IndexOf(c.Bones, bone);
            tracks[(clip, bone)] = t = i < 0 ? ([], []) : (MemoryMarshal.Cast<byte, float>(c.Positions[i]).ToArray(), MemoryMarshal.Cast<byte, float>(c.Rotations[i]).ToArray());
        }
        if (t.Places.Length < 4 || t.Turns.Length < 5) return null;
        var now = (float)(c.Duration <= 0 ? 0 : c.Looping ? (at % c.Duration + c.Duration) % c.Duration : Math.Clamp(at, 0, c.Duration));
        var (a, b, share) = Between(t.Places, 4, now);
        var place = Vector3.Lerp(new(t.Places.AsSpan(a + 1, 3)), new(t.Places.AsSpan(b + 1, 3)), share);
        (a, b, share) = Between(t.Turns, 5, now);
        Quaternion Key(int k) => new(t.Turns[k + 1], t.Turns[k + 2], t.Turns[k + 3], t.Turns[k + 4]);
        return (place, Quaternion.Slerp(Key(a), Key(b), share));

        static (int A, int B, float Share) Between(float[] keys, int size, float at)
        {
            int low = 0, high = keys.Length / size - 1;
            if (at >= keys[high * size]) return (high * size, high * size, 0);
            while (high - low > 1) { var middle = (low + high) / 2; if (keys[middle * size] <= at) low = middle; else high = middle; }
            var (from, to) = (keys[low * size], keys[high * size]);
            return (low * size, high * size, to > from ? Math.Clamp((at - from) / (to - from), 0, 1) : 0);
        }
    }
}
