using System.Runtime.InteropServices;
using Elements.Assets;
using Elements.Core;
using FrooxEngine;

namespace SourceImporter.Mod;

static partial class MapLogicRunner
{
    // Shapes of SourceImport.MapLogic's JSON.
    sealed record Clip(string Set, string Sequence, float Duration, bool Looping, int[] Bones, byte[][] Positions, byte[][] Rotations);
    sealed record Animate(int E, int Clip, float Rate, bool Start);
    sealed record Attach(int E, int To, string? Point, bool Snap);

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
            public required Animator Animator;
            public Animate? Pending;
        }

        readonly Dictionary<int, Actor> actors = [];
        readonly IAssetProvider<Animation>?[] providers;
        readonly Clip[] clips;

        Animations(Clip[] clips) { this.clips = clips; providers = new IAssetProvider<Animation>?[clips.Length]; }

        public static async Task<Animations?> Load(Slot map, string name, Clip[] clips, Dictionary<int, string> animated, Dictionary<int, Rest> slots)
        {
            if (clips.Length == 0) return null;
            if (Axes.Local(map) is not { } axes) return null;
            var result = new Animations(clips);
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
                var bones = any.Bones.Select(b => rest.Slot.Children.FirstOrDefault(s => s.Name == $"{BoneNode}{b}")).ToArray();
                if (bones.Contains(null)) { missing++; continue; }
                var animator = rest.Slot.AttachComponent<Animator>();
                // Field n shows track n; Build writes a position and a rotation per bone.
                foreach (var bone in bones)
                {
                    animator.Fields.Add().Target = bone!.Position_Field;
                    animator.Fields.Add().Target = bone.Rotation_Field;
                }
                result.actors[index] = new() { Animator = animator };
            }
            Plugin.Log.LogInfo($"{name}: {clips.Length} animations for {result.actors.Count} entities{(missing > 0 ? $"; {missing} more lost their '{BoneNode}' nodes in the import" : "")}");
            return result;
        }

        static AnimX Build(Clip clip, Axes axes)
        {
            var anim = new AnimX(MathF.Max(clip.Duration, 0.1f), clip.Sequence); // single poses have no length, which a player might divide by
            for (var b = 0; b < clip.Bones.Length; b++)
            {
                var node = $"{BoneNode}{clip.Bones[b]}";
                var position = anim.AddTrack<CurveFloat3AnimationTrack>();
                (position.Node, position.Property) = (node, "Position");
                var p = MemoryMarshal.Cast<byte, float>(clip.Positions[b]);
                for (var i = 0; i + 3 < p.Length; i += 4) position.InsertKeyFrame(axes.Vector([p[i + 1], p[i + 2], p[i + 3]]), p[i], KeyframeInterpolation.Linear);
                var rotation = anim.AddTrack<CurveFloatQAnimationTrack>();
                (rotation.Node, rotation.Property) = (node, "Rotation");
                var r = MemoryMarshal.Cast<byte, float>(clip.Rotations[b]);
                for (var i = 0; i + 4 < r.Length; i += 5) rotation.InsertKeyFrame(axes.Rotation([r[i + 1], r[i + 2], r[i + 3], r[i + 4]]), r[i], KeyframeInterpolation.Linear);
            }
            return anim;
        }

        public void Play(Animate a)
        {
            if (!actors.TryGetValue(a.E, out var actor) || actor.Animator.IsRemoved) return;
            if (a.Start)
            {
                if (providers[a.Clip] is not { } provider) return;
                actor.Animator.Clip.Target = provider;
                actor.Pending = a; // started by Update once the clip is there
            }
            else if (actor.Pending is { } waiting) actor.Pending = waiting with { Rate = a.Rate };
            else Rate(actor.Animator, a.Rate);
        }

        static void Rate(Animator animator, float rate)
        {
            if (rate <= 0) { animator.Pause(); return; }
            animator.Speed = rate;
            if (!animator.IsPlaying) animator.Resume();
        }

        public void Update()
        {
            foreach (var actor in actors.Values)
            {
                if (actor.Pending is not { } a || actor.Animator.IsRemoved || !actor.Animator.Clip.IsAssetAvailable) continue;
                actor.Pending = null;
                actor.Animator.Loop = clips[a.Clip].Looping;
                actor.Animator.Speed = a.Rate > 0 ? a.Rate : 1;
                actor.Animator.Play();
                if (a.Rate <= 0) actor.Animator.Pause();
            }
        }
    }

    /// <summary>SetParent and SetParentAttachment. Later moves of the entity itself count from here.</summary>
    static void Reparent(Slot map, Dictionary<int, Rest> slots, Attach a)
    {
        if (!slots.TryGetValue(a.E, out var rest) || rest.Slot.IsRemoved) return;
        var to = a.To >= 0 && slots.TryGetValue(a.To, out var parent) && !parent.Slot.IsRemoved ? parent.Slot : map;
        var point = a.Point is null ? null : to.Children.Where(c => c.Name?.StartsWith(BoneNode, StringComparison.Ordinal) == true)
            .SelectMany(c => c.Children).FirstOrDefault(c => c.Name == AttachmentNode + a.Point);
        rest.Slot.SetParent(point ?? to);
        if (a.Snap && point is not null)
        {
            rest.Slot.LocalPosition = float3.Zero;
            rest.Slot.LocalRotation = floatQ.Identity;
        }
        slots[a.E] = new(rest.Slot, rest.Slot.LocalPosition, rest.Slot.LocalRotation, map.GlobalRotation.Inverted * rest.Slot.Parent.GlobalRotation);
    }
}
