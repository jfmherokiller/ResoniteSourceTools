using Elements.Core;
using FrooxEngine;

namespace SourceImporter.Mod;

static partial class MapLogicRunner
{
    /// <summary>
    /// Loose things can be grabbed the stock way, also by guests without the mod. While someone holds one its slot belongs to their hand, and the logic is told where it is
    /// (SourceImport.MapLogicPhysics); let go, it goes back under the map and the physics takes over.
    /// </summary>
    sealed class LooseProps
    {
        sealed class Prop
        {
            public required int Entity;
            public required Rest Rest;
            public required Slot Home;
            public required float3 Scale;
            public required Grabbable Grab;
            public required List<Collider> Solid;
            public bool Held;
            /// <summary>The slot it hangs on in the hand, where the hand wants it there, and where it was put because something was in the way.</summary>
            public Slot? Hand;
            public (float3 At, floatQ Turn) Wish, Shown;
        }

        readonly Dictionary<int, Prop> props = [];
        readonly Slot map;
        readonly World world;
        readonly Axes axes;
        readonly List<float[]> held = [];

        public LooseProps(Slot map, World world, Axes axes, Dictionary<int, Rest> slots, int[][] grabs)
        {
            (this.map, this.world, this.axes) = (map, world, axes);
            foreach (var g in grabs)
            {
                if (!slots.TryGetValue(g[0], out var rest) || rest.Slot.IsRemoved || rest.Slot.Parent is not { } home) continue;
                var grab = rest.Slot.AttachComponent<Grabbable>();
                grab.Enabled = g[1] != 0;
                props[g[0]] = new() { Entity = g[0], Rest = rest, Home = home, Scale = rest.Slot.LocalScale, Grab = grab, Solid = [.. rest.Slot.GetComponentsInChildren<Collider>().Where(c => c.CharacterCollider.Value)] };
            }
        }

        /// <summary>Another one, where the map had the first; null = there is none to copy.</summary>
        public Rest? Copy(int from, int to, Rest like)
        {
            if (!props.TryGetValue(from, out var p) || like.Slot.IsRemoved || p.Home.IsRemoved) return null;
            var slot = like.Slot.Duplicate(p.Home);
            // It may have been in somebody's hand.
            if (slot.Parent != p.Home) slot.SetParent(p.Home);
            (slot.LocalPosition, slot.LocalRotation, slot.LocalScale, slot.ActiveSelf) = (like.Position, like.Rotation, p.Scale, true);
            slot.Name = $"{like.Slot.Name?.Split('#')[0]}#{to}";
            var grab = slot.GetComponent<Grabbable>() ?? slot.AttachComponent<Grabbable>();
            grab.Enabled = false; // until the logic says so
            var solid = slot.GetComponentsInChildren<Collider>().ToList();
            var original = like.Slot.GetComponentsInChildren<Collider>();
            for (var i = 0; i < solid.Count; i++) solid[i].CharacterCollider.Value = i < original.Count && p.Solid.Contains(original[i]);
            var rest = new Rest(slot, like.Position, like.Rotation, like.Parent) { Home = like.Home };
            props[to] = new() { Entity = to, Rest = rest, Home = p.Home, Scale = p.Scale, Grab = grab, Solid = [.. solid.Where(c => c.CharacterCollider.Value)] };
            return rest;
        }

        public int Count => props.Count;

        /// <summary>(entity, player, place, turn) of all that is in a hand right now, in Source units and axes.</summary>
        public List<float[]> Held()
        {
            held.Clear();
            foreach (var p in props.Values)
            {
                if (p.Rest.Slot.IsRemoved || p.Home.IsRemoved) continue;
                var now = p.Grab.IsGrabbed;
                if (now != p.Held)
                {
                    p.Held = now;
                    p.Hand = null;
                    // Or people would stand on, and be pushed about by, what they carry.
                    foreach (var c in p.Solid) if (!c.IsRemoved) c.CharacterCollider.Value = !now;
                    if (!now && p.Rest.Slot.Parent != p.Home) p.Rest.Slot.SetParent(p.Home);
                }
                if (!now) continue;
                var (slot, hand) = (p.Rest.Slot, p.Rest.Slot.Parent);
                if (hand is null) continue;
                if (hand != p.Hand) (p.Hand, p.Wish) = (hand, (slot.LocalPosition, slot.LocalRotation));
                else
                {
                    // Pushed away, pulled closer or turned in the hand since.
                    var (moved, turned) = (slot.LocalPosition - p.Shown.At, slot.LocalRotation * p.Shown.Turn.Inverted);
                    if (moved.Magnitude > 1e-4f) p.Wish.At += moved;
                    if (MathF.Abs(turned.w) < 0.99999f) p.Wish.Turn = (turned * p.Wish.Turn).Normalized;
                }
                p.Shown = (slot.LocalPosition, slot.LocalRotation);
                var at = axes.ToSource(map.GlobalPointToLocal(hand.LocalPointToGlobal(p.Wish.At)));
                var turn = axes.ToSource(map.GlobalRotation.Inverted * (hand.GlobalRotation * p.Wish.Turn) * p.Rest.Home.Rotation.Inverted);
                var by = p.Grab.Grabber?.Slot.ActiveUser?.AllocationID ?? world.LocalUser.AllocationID;
                held.Add([p.Entity, by, .. at, .. turn]);
            }
            return held;
        }

        /// <summary>Things in hands that a wall stops are shown where they are stopped.</summary>
        public void Show(float[][]? holds)
        {
            foreach (var h in holds ?? [])
            {
                if (!props.TryGetValue((int)h[0], out var p) || !p.Held || !p.Grab.IsGrabbed || p.Rest.Slot is not { IsRemoved: false } slot || p.Hand is not { IsRemoved: false } hand || slot.Parent != hand) continue;
                var (at, turn) = h[8] != 0 ? p.Wish
                    : (hand.GlobalPointToLocal(map.LocalPointToGlobal(axes.Point(h[1..4]))), hand.GlobalRotation.Inverted * (map.GlobalRotation * axes.Rotation(h[4..8]) * p.Rest.Home.Rotation));
                // Nothing is sent to others while it just lies in the hand.
                if ((at - slot.LocalPosition).Magnitude > 1e-4f) slot.LocalPosition = at;
                if (MathF.Abs((turn * slot.LocalRotation.Inverted).w) < 0.99999f) slot.LocalRotation = turn;
                p.Shown = (slot.LocalPosition, slot.LocalRotation);
            }
        }

        public void Allow(int[][]? grabs)
        {
            foreach (var g in grabs ?? [])
            {
                if (!props.TryGetValue(g[0], out var p) || p.Grab.IsRemoved) continue;
                // Taken out of somebody's hand: a fuse that went into its slot.
                if (g[1] == 0 && p.Grab.IsGrabbed) p.Grab.Grabber?.Release(p.Grab);
                p.Grab.Enabled = g[1] != 0;
            }
        }
    }
}
