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
            public required Grabbable Grab;
            public required List<Collider> Solid;
            public bool Held;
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
                props[g[0]] = new() { Entity = g[0], Rest = rest, Home = home, Grab = grab, Solid = [.. rest.Slot.GetComponentsInChildren<Collider>().Where(c => c.CharacterCollider.Value)] };
            }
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
                    // Or people would stand on, and be pushed about by, what they carry.
                    foreach (var c in p.Solid) if (!c.IsRemoved) c.CharacterCollider.Value = !now;
                    if (!now && p.Rest.Slot.Parent != p.Home) p.Rest.Slot.SetParent(p.Home);
                }
                if (!now) continue;
                var at = axes.ToSource(map.GlobalPointToLocal(p.Rest.Slot.GlobalPosition));
                var turn = axes.ToSource(map.GlobalRotation.Inverted * p.Rest.Slot.GlobalRotation * p.Rest.Home.Rotation.Inverted);
                var by = p.Grab.Grabber?.Slot.ActiveUser?.AllocationID ?? world.LocalUser.AllocationID;
                held.Add([p.Entity, by, .. at, .. turn]);
            }
            return held;
        }

        public void Allow(int[][]? grabs)
        {
            foreach (var g in grabs ?? []) if (props.TryGetValue(g[0], out var p) && !p.Grab.IsRemoved) p.Grab.Enabled = g[1] != 0;
        }
    }
}
