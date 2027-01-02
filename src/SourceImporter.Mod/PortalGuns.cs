using Elements.Core;
using FrooxEngine;

namespace SourceImporter.Mod;

static partial class MapLogicRunner
{
    /// <summary>
    /// Portal guns as tools of Resonite's own kind (<see cref="RawDataTool"/>): equipped, put down and picked up again like any other. Here it's only seen when somebody presses its buttons; where
    /// a portal goes is up to SourceImport.MapLogic.
    /// </summary>
    sealed class Guns(Slot map, string name, World world, Axes axes, Dictionary<int, Rest> slots)
    {
        const string GunSlot = "source portal gun";
        /// <summary>From the hand to the muzzle, in meters.</summary>
        static readonly float3 Muzzle = new(0, 0.03f, 0.45f);

        sealed class Gun
        {
            public required int Player;
            public required Slot Root;
            public required RawDataTool Tool;
            public bool Blue, Orange;
        }

        readonly List<Gun> guns = [];

        public void Apply(float[][]? given)
        {
            foreach (var g in given ?? [])
            {
                var player = (int)g[0];
                if (guns.Any(x => x.Player == player && !x.Root.IsRemoved) || world.AllUsers.FirstOrDefault(u => u.AllocationID == player) is not { Root: not null } user) continue;
                try { guns.Add(Make(user, (int)g[2], g[3..7])); }
                catch (Exception e) { Plugin.Log.LogWarning($"{name}: CHECK: no portal gun for user {player}: {e}"); }
            }
        }

        Gun Make(User user, int like, float[] turn)
        {
            // One from the map before, or from when this one was dropped the last time.
            foreach (var old in user.Root.Slot.GetAllChildren().Concat(world.RootSlot.Children).Where(s => s.Name == GunSlot).ToList()) if (!guns.Any(x => x.Root == old)) old.Destroy();
            var root = world.RootSlot.AddSlot(GunSlot);
            root.PersistentSelf = false;
            var (eyes, way) = (user.Root.HeadPosition, user.Root.HeadRotation);
            root.GlobalPosition = eyes + way * new float3(0, -0.2f, 0.6f);
            root.GlobalRotation = way;
            var tip = root.AddSlot("muzzle");
            tip.LocalPosition = Muzzle;
            var seen = false;
            if (slots.TryGetValue(like, out var rest) && !rest.Slot.IsRemoved)
            {
                var look = rest.Slot.Duplicate(root);
                look.ActiveSelf = true;
                foreach (var c in look.GetComponentsInChildren<Collider>().ToList()) c.Destroy();
                // As it lies along the axes of Source (its muzzle is at its origin), and those along the tool's.
                var along = floatQ.LookRotation(axes.Vector([1, 0, 0]).Normalized, axes.Vector([0, 0, 1]).Normalized);
                look.LocalRotation = along.Inverted * axes.Rotation(turn).Inverted * rest.Home.Rotation;
                look.LocalPosition = Muzzle;
                look.LocalScale = rest.Slot.LocalScale;
                seen = look.GetComponentInChildren<MeshRenderer>() is not null;
            }
            var box = root.AttachComponent<BoxCollider>();
            (box.Size.Value, box.Offset.Value) = (new float3(0.2f, 0.2f, 0.6f), new float3(0, 0, 0.15f));
            box.Type.Value = ColliderType.NoCollision;
            var tool = root.AttachComponent<RawDataTool>();
            tool.TipReference.Target = tip;
            tool.UseLaser.Value = true; // or the hand with the gun couldn't grab cubes from afar
            tool.EquipName.Value = "Portal gun";
            tool.PrimaryActionDescription.Value = "Blue portal";
            tool.SecondaryActionDescription.Value = "Orange portal";
            map.AttachComponent<DestroyProxy>().DestroyTarget.Target = root;
            // Only one's own hands can be told to take something; guests find it before them.
            var taken = user == world.LocalUser && user.GetInteractionHandler(user.Primaryhand) is { } hand && hand.Equip(tool, true);
            Plugin.Log.LogInfo($"{name}: portal gun for user {user.AllocationID}, {(seen ? "" : "without a picture, ")}{(taken ? "in the hand" : "lies before them")}");
            return new() { Player = (int)user.AllocationID, Root = root, Tool = tool };
        }

        /// <summary>Buttons pressed since the last time: (player, colour, from, direction).</summary>
        public float[][] Shots()
        {
            if (guns.Count == 0) return [];
            var shots = new List<float[]>();
            foreach (var g in guns)
            {
                if (g.Root.IsRemoved || g.Tool.IsRemoved) continue;
                var user = g.Tool.ActiveHandler?.Slot.ActiveUser;
                bool blue = user is not null && g.Tool.Primary.Value, orange = user is not null && g.Tool.Secondary.Value;
                if (blue && !g.Blue) shots.Add(Shot(g, user!, 0));
                if (orange && !g.Orange) shots.Add(Shot(g, user!, 1));
                (g.Blue, g.Orange) = (blue, orange);
            }
            return [.. shots];
        }

        float[] Shot(Gun g, User user, int colour)
        {
            // At a desk the middle of the screen aims, as in the game; else the gun.
            var (from, way) = user.VR_Active ? (g.Tool.Tip, g.Tool.TipForward)
                : user == world.LocalUser ? (world.LocalUserViewPosition, world.LocalUserViewRotation * float3.Forward) : (user.Root.HeadPosition, user.Root.HeadRotation * float3.Forward);
            float[] a = axes.ToSource(map.GlobalPointToLocal(from)), b = axes.ToSource(map.GlobalPointToLocal(from + way));
            return [g.Player, colour, .. a, b[0] - a[0], b[1] - a[1], b[2] - a[2]];
        }
    }
}
