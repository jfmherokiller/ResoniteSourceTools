using System.Runtime.InteropServices;
using Elements.Assets;
using Elements.Core;
using FrooxEngine;

namespace SourceImporter.Mod;

static partial class MapLogicRunner
{
    // Shapes of SourceImport.MapLogic's JSON.
    sealed record Clip(string Set, string Sequence, float Duration, bool Looping, int[] Bones, byte[][] Positions, byte[][] Rotations);
    sealed record Animate(int E, int Clip, float Rate, bool Start, float From);
    sealed record Attach(int E, int To, string? Point, bool Snap, bool FromRest);

    // Node names written by SourceGltf.GltfExporter.
    const string BoneNode = "source bone ", AttachmentNode = "source attachment ";

    /// <summary>
    /// Plays entity sequences with Resonite's own Animator on the "source bone N" slots: everyone in the session runs the clip themselves, so only starts and
    /// rate changes are synced.
    /// </summary>
    sealed class Animations
    {
        sealed class Actor
        {
            // An Animator holds its fields at zero until a clip plays (INFRA's parked car and lift doors, 2026-12-30), so it only comes with the first clip.
            public Animator? Animator;
            public required Slot Slot;
            public required Slot[] Bones;
            public Animate? Pending;
            public Clip? Playing;
        }

        // The wiki's notes disagree on what a clip shows past its end, last pose or zeros, so nothing gets there: clips that don't loop hold their last pose for
        // a while, and Update pauses them in that stretch.
        const float Hold = 10;

        readonly Dictionary<int, Actor> actors = [];
        readonly HashSet<(Clip, bool)> verified = [], suspects = [];
        readonly Axes axes;
        readonly string name;
        readonly IAssetProvider<Animation>?[] providers;
        readonly Clip[] clips;

        Animations(Clip[] clips, Axes axes, string name) { this.axes = axes; this.name = name; this.clips = clips; providers = new IAssetProvider<Animation>?[clips.Length]; }

        public static async Task<Animations?> Load(Slot map, string name, Clip[] clips, Dictionary<int, string> animated, Dictionary<int, Rest> slots)
        {
            if (clips.Length == 0) return null;
            if (Axes.Local(map) is not { } axes) return null;
            var result = new Animations(clips, axes, name);
            var home = map.AddSlot("source animations");
            var db = map.Engine.LocalDB;
            await default(ToBackground);
            var urls = new Uri?[clips.Length];
            for (var i = 0; i < clips.Length; i++)
                try { urls[i] = await db.SaveAssetAsync(Build(clips[i], axes), AnimX.Encoding.LZ4).ConfigureAwait(false); }
                catch (Exception e) { Plugin.Log.LogWarning($"{name}: animation '{clips[i].Sequence}' couldn't be saved: {e.Message}"); }
            await default(ToWorld);
            if (map.IsRemoved) return null;
            for (var i = 0; i < clips.Length; i++)
            {
                if (urls[i] is not { } url) continue;
                var slot = home.AddSlot(clips[i].Sequence);
                var provider = slot.AttachComponent<StaticAnimationProvider>();
                provider.URL.Value = url;
                // Keeps the clip in memory, so a door doesn't wait for it.
                slot.AttachComponent<AssetLoader<Animation>>().Asset.Target = provider;
                result.providers[i] = provider;
            }
            var missing = 0;
            foreach (var (index, set) in animated)
            {
                if (!slots.TryGetValue(index, out var rest) || rest.Slot.IsRemoved || Array.Find(clips, c => c.Set == set) is not { } any) continue;
                var bones = any.Bones.Select(b => rest.Slot.Children.FirstOrDefault(s => s.Name == $"{BoneNode}{b}" || s.Name?.StartsWith($"{BoneNode}{b} ", StringComparison.Ordinal) == true)).ToArray();
                if (bones.Contains(null)) { missing++; continue; }
                result.actors[index] = new() { Slot = rest.Slot, Bones = bones! };
            }
            Plugin.Log.LogInfo($"{name}: {clips.Length} animations for {result.actors.Count} entities{(missing > 0 ? $"; {missing} more lost their '{BoneNode}' nodes in the import" : "")}");
            return result;
        }

        static AnimX Build(Clip clip, Axes axes)
        {
            var anim = new AnimX(clip.Looping ? MathF.Max(clip.Duration, 0.1f) : clip.Duration + Hold, clip.Sequence);
            var after = clip.Duration + 2 * Hold; // one more key, past any time that can be asked for
            for (var b = 0; b < clip.Bones.Length; b++)
            {
                var node = $"{BoneNode}{clip.Bones[b]}";
                var position = anim.AddTrack<CurveFloat3AnimationTrack>();
                (position.Node, position.Property) = (node, "Position");
                var p = MemoryMarshal.Cast<byte, float>(clip.Positions[b]);
                for (var i = 0; i + 3 < p.Length; i += 4) position.InsertKeyFrame(axes.Vector([p[i + 1], p[i + 2], p[i + 3]]), p[i], KeyframeInterpolation.Linear);
                position.InsertKeyFrame(axes.Vector([p[^3], p[^2], p[^1]]), after, KeyframeInterpolation.Linear);
                var rotation = anim.AddTrack<CurveFloatQAnimationTrack>();
                (rotation.Node, rotation.Property) = (node, "Rotation");
                var r = MemoryMarshal.Cast<byte, float>(clip.Rotations[b]);
                for (var i = 0; i + 4 < r.Length; i += 5) rotation.InsertKeyFrame(axes.Rotation([r[i + 1], r[i + 2], r[i + 3], r[i + 4]]), r[i], KeyframeInterpolation.Linear);
                rotation.InsertKeyFrame(axes.Rotation([r[^4], r[^3], r[^2], r[^1]]), after, KeyframeInterpolation.Linear);
            }
            return anim;
        }

        public void Play(Animate a)
        {
            if (!actors.TryGetValue(a.E, out var actor)) return;
            if (a.Start)
            {
                if (providers[a.Clip] is not null) actor.Pending = a; // started by Update once the clip is loaded
            }
            else if (actor.Pending is { } waiting) actor.Pending = waiting with { Rate = a.Rate };
            else if (actor.Animator is { IsRemoved: false } animator) Rate(animator, a.Rate);
        }

        static void Rate(Animator animator, float rate)
        {
            if (rate == 0) { animator.Pause(); return; }
            animator.Speed = rate;
            if (!animator.IsPlaying) animator.Resume();
        }

        /// <summary>Once per clip, while it runs and once it's over: are the bones where the clip has them? Nothing outside Resonite can tell.</summary>
        void Verify(Actor actor, Clip clip, float at, bool over)
        {
            if (verified.Contains((clip, over))) return;
            float worst = 0;
            var text = "";
            for (var b = 0; b < actor.Bones.Length; b++)
            {
                if (actor.Bones[b].IsRemoved) return;
                var p = MemoryMarshal.Cast<byte, float>(clip.Positions[b]);
                var i = 0;
                while (i + 8 <= p.Length && p[i + 4] <= at) i += 4;
                float3 want = axes.Vector([p[i + 1], p[i + 2], p[i + 3]]), next = i + 8 <= p.Length ? axes.Vector([p[i + 5], p[i + 6], p[i + 7]]) : want, got = actor.Bones[b].LocalPosition;
                // The slots may be a frame behind, so anywhere between the two keys will do.
                float3 along = next - want;
                var t = along.SqrMagnitude > 0 ? Math.Clamp(MathX.Dot(got - want, along) / along.SqrMagnitude, 0, 1) : 0;
                var off = (got - (want + along * t)).Magnitude;
                if (off <= worst) continue;
                worst = off;
                text = $"bone {clip.Bones[b]} is at {got}, expected {want} to {next}";
            }
            // After a hitch the bones are a frame behind; only what is still wrong the next time is.
            if (worst > 0.05f && !suspects.Remove((clip, over))) { suspects.Add((clip, over)); return; }
            verified.Add((clip, over));
            var when = over ? "after its end" : $"at {at:0.0} s";
            if (worst > 0.05f) Plugin.Log.LogWarning($"{name}: animation '{clip.Sequence}' of {clip.Set.Split('|')[0]} is wrong {when}: {text}");
            else if (verified.Count <= 10) Plugin.Log.LogInfo($"{name}: animation '{clip.Sequence}' of {clip.Set.Split('|')[0]} is right {when}");
        }

        public void Update()
        {
            foreach (var actor in actors.Values)
            {
                if (actor.Slot.IsRemoved || actor.Animator is { IsRemoved: true }) continue;
                if (actor.Pending is not { } a)
                {
                    if (actor.Playing is not { } playing || actor.Animator is not { IsPlaying: true } running) continue;
                    if (running.Speed < 0) continue; // nothing to compare, and it ends at its start
                    var at = running.Position;
                    var over = !playing.Looping && at > playing.Duration + 0.2f;
                    if (over || at > playing.Duration * 0.4f) Verify(actor, playing, at, over);
                    if (over && !suspects.Contains((playing, true))) running.Pause(); // else one more look
                    continue;
                }
                if (providers[a.Clip] is not { IsAssetAvailable: true } provider) continue;
                actor.Pending = null;
                actor.Playing = clips[a.Clip];
                var first = actor.Animator is null;
                var animator = actor.Animator ??= actor.Slot.AttachComponent<Animator>();
                animator.Clip.Target = provider;
                animator.Loop = clips[a.Clip].Looping;
                animator.Speed = a.Rate != 0 ? a.Rate : 1;
                animator.Play();
                if (a.From > 0) animator.Position = a.From;
                else if (a.Rate < 0) animator.Position = clips[a.Clip].Duration; // backwards, from its end
                if (a.Rate == 0) animator.Pause();
                if (!first) continue;
                // Field n shows track n; Build writes a position and a rotation per bone.
                foreach (var bone in actor.Bones)
                {
                    animator.Fields.Add().Target = bone.Position_Field;
                    animator.Fields.Add().Target = bone.Rotation_Field;
                }
            }
        }
    }

    /// <summary>SetParent and SetParentAttachment. Later moves of the entity itself count from here.</summary>
    static void Reparent(Slot map, Dictionary<int, Rest> slots, Axes axes, Attach a)
    {
        if (!slots.TryGetValue(a.E, out var rest) || rest.Slot.IsRemoved) return;
        var to = a.To >= 0 && slots.TryGetValue(a.To, out var parent) && !parent.Slot.IsRemoved ? parent.Slot : map;
        if (a.To >= 0 && to == map) Plugin.Log.LogWarning($"CHECK: {rest.Slot.Name} was hooked onto entity #{a.To}, which has no slot, so it stays behind");
        var point = a.Point is null ? null : to.Children.Where(c => c.Name?.StartsWith(BoneNode, StringComparison.Ordinal) == true)
            .SelectMany(c => c.Children).FirstOrDefault(c => c.Name == AttachmentNode + a.Point);
        if (a.FromRest && a.To < 0)
        {
            // Let off: from here on their places are counted from where the map put them, not from where the vehicle has got to.
            rest.Slot.SetParent(map);
            (rest.Slot.LocalPosition, rest.Slot.LocalRotation) = rest.Home;
            slots[a.E] = new(rest.Slot, rest.Home.Position, rest.Home.Rotation, floatQ.Identity) { Home = rest.Home };
            return;
        }
        if (a.FromRest)
        {
            // A character steps aboard: their places are counted from where the map put them and the vehicle.
            var vehicle = slots.GetValueOrDefault(a.To);
            var (now, turned) = (to.LocalPosition, to.LocalRotation);
            Home(rest);
            if (vehicle is not null) Home(vehicle);
            rest.Slot.SetParent(to);
            if (vehicle is not null) (to.LocalPosition, to.LocalRotation) = (now, turned);
            slots[a.E] = new(rest.Slot, rest.Slot.LocalPosition, rest.Slot.LocalRotation, vehicle is null ? floatQ.Identity : vehicle.Home.Rotation) { Home = rest.Home };
            return;

            void Home(Rest r) => (r.Slot.GlobalPosition, r.Slot.GlobalRotation) = (map.LocalPointToGlobal(r.Home.Position), map.GlobalRotation * r.Home.Rotation);
        }
        rest.Slot.SetParent(point ?? to);
        if (a.Snap && point is not null)
        {
            rest.Slot.LocalPosition = float3.Zero;
            rest.Slot.LocalRotation = floatQ.Identity;
        }
        var under = map.GlobalRotation.Inverted * rest.Slot.Parent.GlobalRotation;
        // What moves by itself goes on counting from where it started, so its rest is where it would be without that.
        slots[a.E] = rest.Now is { } m && !(a.Snap && point is not null)
            ? new(rest.Slot, rest.Slot.LocalPosition - under.Inverted * axes.Vector(m.T), under.Inverted * axes.Rotation(m.R).Inverted * under * rest.Slot.LocalRotation, under) { Now = m, Home = rest.Home }
            : new(rest.Slot, rest.Slot.LocalPosition, rest.Slot.LocalRotation, under) { Home = rest.Home };
    }
}
