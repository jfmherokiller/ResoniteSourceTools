using Elements.Core;
using FrooxEngine;

namespace SourceImporter.Mod;

static partial class MapLogicRunner
{
    /// <summary>
    /// Portal guns, crowbars and gravity guns as tools of Resonite's own kind (<see cref="RawDataTool"/>): equipped, put down and picked up again like any other. Here it's only seen when somebody presses its buttons; where
    /// a portal goes, or what a hit breaks, is up to SourceImport.MapLogic.
    /// </summary>
    sealed class Guns(Slot map, string name, World world, Axes axes, Dictionary<int, Rest> slots)
    {
        const int Portal = 0, Crowbar = 1, Gravity = 2;
        const string Belt = "source weapons";

        /// <summary>Tip: from the hand, in meters. Ahead, Up and Point are of the model, in Source's axes and units: how it lies in the hand, and which point of it is at Held.</summary>
        sealed record Spec(string Name, string Slot, float3 Tip, float3 Held, float[] Ahead, float[] Up, float[] Point, string First, string? Second);
        static readonly Spec[] Specs =
        [
            new("Portal gun", "source portal gun", new(0, 0.03f, 0.45f), new(0, 0.03f, 0.45f), [1, 0, 0], [0, 0, 1], [0, 0, 0], "Blue portal", "Orange portal"),
            new("Crowbar", "source crowbar", new(0, 0, 0.7f), new(0, 0, 0.02f), [0, 1, 0], [0, 0, -1], [-0.2f, -11, -0.5f], "Swing", null),
            new("Gravity gun", "source gravity gun", new(0, 0.03f, 0.5f), new(0, 0.03f, 0.5f), [0, -1, 0], [0, 0, 1], [0.5f, -24, 2.5f], "Launch", "Grab / drop"),
        ];

        sealed class Gun
        {
            public required int Player;
            public required Slot Root;
            public required RawDataTool Tool;
            public required int Kind;
            public Slot? Swinging;
            public bool Blue, Orange;
            /// <summary>Where the tip was from whoever holds it, and since when a swing is shown.</summary>
            public float3? Was;
            public double Swung = -1;
        }

        readonly List<Gun> guns = [];

        public void Apply(float[][]? portal, float[][]? weapons)
        {
            foreach (var g in portal ?? []) Give(Portal, g);
            foreach (var g in weapons ?? []) Give((int)g[1], g);
            Choose();

            void Give(int kind, float[] g)
            {
                var player = (int)g[0];
                if (kind < 0 || kind >= Specs.Length || guns.Any(x => x.Player == player && x.Kind == kind && !x.Root.IsRemoved) || world.AllUsers.FirstOrDefault(u => u.AllocationID == player) is not { Root: not null } user) return;
                try { guns.Add(Make(user, kind, (int)g[2], g[3..7])); Offer(user); }
                catch (Exception e) { Plugin.Log.LogWarning($"{name}: CHECK: no {Specs[kind].Name} for user {player}: {e}"); }
            }
        }

        Gun Make(User user, int kind, int like, float[] turn)
        {
            var spec = Specs[kind];
            // One from the map before, or from when this one was dropped the last time.
            foreach (var old in user.Root.Slot.GetAllChildren().Concat(world.RootSlot.Children).Where(s => s.Name == spec.Slot).ToList()) if (!guns.Any(x => x.Root == old)) old.Destroy();
            var root = world.RootSlot.AddSlot(spec.Slot);
            root.PersistentSelf = false;
            var (eyes, way) = (user.Root.HeadPosition, user.Root.HeadRotation);
            root.GlobalPosition = eyes + way * new float3(0, -0.2f, 0.6f);
            root.GlobalRotation = way;
            var tip = root.AddSlot("muzzle");
            tip.LocalPosition = spec.Tip;
            var seen = false;
            var swinging = root.AddSlot("look");
            if (slots.TryGetValue(like, out var rest) && !rest.Slot.IsRemoved)
            {
                var look = rest.Slot.Duplicate(swinging);
                look.ActiveSelf = true;
                foreach (var c in look.GetComponentsInChildren<Collider>().ToList()) c.Destroy();
                // As it lies along the axes of Source, and those along the tool's.
                var along = floatQ.LookRotation(axes.Vector(spec.Ahead).Normalized, axes.Vector(spec.Up).Normalized);
                look.LocalRotation = along.Inverted * axes.Rotation(turn).Inverted * rest.Home.Rotation;
                look.LocalPosition = spec.Held - along.Inverted * axes.Vector(spec.Point);
                look.LocalScale = rest.Slot.LocalScale;
                seen = look.GetComponentInChildren<MeshRenderer>() is not null;
            }
            var box = root.AttachComponent<BoxCollider>();
            (box.Size.Value, box.Offset.Value) = (new float3(0.2f, 0.2f, 0.6f), new float3(0, 0, 0.15f));
            box.Type.Value = ColliderType.NoCollision;
            var tool = root.AttachComponent<RawDataTool>();
            tool.TipReference.Target = tip;
            tool.UseLaser.Value = true; // or the hand with the gun couldn't grab cubes from afar
            tool.EquipName.Value = spec.Name;
            tool.PrimaryActionDescription.Value = spec.First;
            if (spec.Second is { } second) tool.SecondaryActionDescription.Value = second;
            map.AttachComponent<DestroyProxy>().DestroyTarget.Target = root;
            // Only one's own hands can be told to take something; guests find it before them.
            var made = new Gun { Player = (int)user.AllocationID, Kind = kind, Root = root, Tool = tool, Swinging = swinging };
            var taken = user == world.LocalUser && Take(user, made);
            Plugin.Log.LogInfo($"{name}: {spec.Name} for user {user.AllocationID}, {(seen ? "" : "without a picture, ")}{(taken ? "in the hand" : "lies before them")}");
            return made;
        }

        Slot? belt;
        ValueField<int>? choice;

        /// <summary>Puts one into the hand, and the one that was there on the belt. Null = only puts away.</summary>
        bool Take(User user, Gun? gun)
        {
            if (user.GetInteractionHandler(user.Primaryhand) is not { } hand) return false;
            var mine = guns.FirstOrDefault(g => !g.Tool.IsRemoved && ReferenceEquals(hand.ActiveTool, g.Tool));
            if (mine is not null && mine == gun) return true;
            if (mine is not null)
            {
                hand.Dequip(false);
                mine.Root.SetParent(belt is { IsRemoved: false } ? belt : user.Root.Slot);
                mine.Root.ActiveSelf = false;
                (mine.Blue, mine.Orange, mine.Was) = (false, false, null);
            }
            if (gun is null) return true;
            gun.Root.ActiveSelf = true;
            return hand.Equip(gun.Tool, true);
        }

        /// <summary>The host's weapons are in their context menu, to change between them or get one back that was put down. Made of stock parts.</summary>
        void Offer(User user)
        {
            if (user != world.LocalUser) return;
            if (belt is not { IsRemoved: false })
            {
                foreach (var old in user.Root.Slot.Children.Where(s => s.Name == Belt).ToList()) old.Destroy();
                belt = user.Root.Slot.AddSlot(Belt);
                belt.PersistentSelf = false;
                choice = belt.AttachComponent<ValueField<int>>();
                map.AttachComponent<DestroyProxy>().DestroyTarget.Target = belt;
                Item("Put weapon away", -1, new colorX(0.6f, 0.6f, 0.6f));
            }
            foreach (var g in guns.Where(g => g.Player == (int)user.AllocationID && !g.Root.IsRemoved))
                if (belt.FindChild(Specs[g.Kind].Name) is null) Item(Specs[g.Kind].Name, g.Kind + 1, new colorX(1, 0.6f, 0.2f));

            void Item(string label, int value, colorX color)
            {
                var slot = belt!.AddSlot(label);
                var item = slot.AttachComponent<ContextMenuItemSource>();
                (item.Label.Value, item.Color.Value, item.CloseMenuOnPress.Value) = (label, color, true);
                var set = slot.AttachComponent<ButtonValueSet<int>>();
                set.TargetValue.Target = choice!.Value;
                set.SetValue.Value = value;
                slot.AttachComponent<RootContextMenuItem>().Item.Target = item;
            }
        }

        void Choose()
        {
            if (choice is not { IsRemoved: false } || choice.Value.Value == 0) return;
            var what = choice.Value.Value - 1;
            choice.Value.Value = 0;
            if (world.LocalUser is not { Root: not null } user) return;
            var gun = guns.FirstOrDefault(g => g.Player == (int)user.AllocationID && g.Kind == what && !g.Root.IsRemoved);
            if (what >= 0 && gun is null) { Plugin.Log.LogInfo($"{name}: that weapon is gone"); return; }
            Take(user, gun);
        }

        /// <summary>Buttons pressed since the last time: (player, colour, from, direction).</summary>
        public float[][] Shots()
        {
            if (guns.Count == 0) return [];
            var shots = new List<float[]>();
            foreach (var g in guns)
            {
                if (g.Kind != Portal || g.Root.IsRemoved || g.Tool.IsRemoved) continue;
                var user = g.Tool.ActiveHandler?.Slot.ActiveUser;
                bool blue = user is not null && g.Tool.Primary.Value, orange = user is not null && g.Tool.Secondary.Value;
                if (blue && !g.Blue) shots.Add(Shot(g, user!, 0));
                if (orange && !g.Orange) shots.Add(Shot(g, user!, 1));
                (g.Blue, g.Orange) = (blue, orange);
            }
            return [.. shots];
        }

        /// <summary>SourceImport.MapLogic.Act.</summary>
        const int Swing = 1, Punt = 2, Pull = 3, Pulling = 4;

        /// <summary>What crowbars and gravity guns are doing, and where gravity guns point: (player, what, from, direction, how far) and (player, from, direction).</summary>
        public (float[][] Swings, float[][] Aims) Swings()
        {
            const float ByHand = 3, Shown = 0.3f, Back = 0.15f; // m/s that count as a swing in VR, seconds, meters
            if (guns.Count == 0) return ([], []);
            List<float[]> swings = [], aims = [];
            foreach (var g in guns)
            {
                if (g.Kind == Portal || g.Root.IsRemoved || g.Tool.IsRemoved) continue;
                var user = g.Tool.ActiveHandler?.Slot.ActiveUser;
                if (user?.Root is not { } body) { (g.Blue, g.Orange, g.Was) = (false, false, null); continue; }
                bool first = g.Tool.Primary.Value, second = g.Tool.Secondary.Value;
                if (g.Kind == Gravity)
                {
                    if (first && !g.Blue) swings.Add([.. Shot(g, user, Punt), 0]);
                    if (second) swings.Add([.. Shot(g, user, g.Orange ? Pulling : Pull), 0]);
                    var aim = Shot(g, user, 0);
                    aims.Add([aim[0], .. aim[2..]]);
                }
                else
                {
                    if (first) swings.Add([.. Shot(g, user, Swing), 0]); // goes on as long as it's held; the logic knows how often
                    if (first && !user.VR_Active && world.Time.WorldTime - g.Swung > 0.4) g.Swung = world.Time.WorldTime;
                    if (g.Swinging is { IsRemoved: false } look)
                    {
                        var part = (float)((world.Time.WorldTime - g.Swung) / Shown);
                        var turn = part is >= 0 and < 1 ? floatQ.Euler(70 * MathF.Sin(part * MathF.PI), 0, 0) : floatQ.Identity;
                        if (MathF.Abs((turn * look.LocalRotation.Inverted).w) < 0.99999f) look.LocalRotation = turn;
                    }
                    // Swung by hand: what the hook passes through.
                    var at = g.Tool.Tip;
                    var inBody = body.Slot.GlobalPointToLocal(at);
                    if (user.VR_Active && g.Was is { } was && world.Time.Delta is > 0 and var dt)
                    {
                        var from = body.Slot.LocalPointToGlobal(was);
                        var way = at - from;
                        if (way.Magnitude is < 1 and var far && far / dt > ByHand)
                        {
                            float[] a = axes.ToSource(map.GlobalPointToLocal(from - way.Normalized * Back)), b = axes.ToSource(map.GlobalPointToLocal(at));
                            float[] d = [b[0] - a[0], b[1] - a[1], b[2] - a[2]];
                            swings.Add([g.Player, Swing, .. a, .. d, MathF.Sqrt(d[0] * d[0] + d[1] * d[1] + d[2] * d[2]) + 6]);
                        }
                    }
                    g.Was = inBody;
                }
                (g.Blue, g.Orange) = (first, second);
            }
            return ([.. swings], [.. aims]);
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
