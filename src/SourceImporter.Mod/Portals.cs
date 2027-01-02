using Elements.Core;
using FrooxEngine;
using Renderite.Shared;
using Window = FrooxEngine.CameraPortal; // the renderer has a CameraPortal of its own

namespace SourceImporter.Mod;

static partial class MapLogicRunner
{
    // A shape of SourceImport.MapLogic's JSON.
    sealed record Portal(int E, bool Open, bool Second, int To, float[] At, float[] Ahead, float[] Up, float HalfWidth, float HalfHeight, float Lift, bool Walk);

    /// <summary>
    /// Portal's portals, made of what Resonite has: <see cref="Window"/> shows what is on the other side and <see cref="CharacterTeleporter"/> takes people there, so guests need no mod.
    /// The renderer (Renderite.Unity's CameraPortal.cs) lays the target's space over the portal's own. So the target is the other portal turned half round, as large as this one is.
    /// </summary>
    sealed class Portals(Slot map, string name, World world, Axes axes, int size)
    {
        /// <summary>Meters from which somebody has to be to see through it: every window draws the map once more.</summary>
        const float Far = 20;
        /// <summary>A little in front of the wall, and how deep the space is that takes people. They come out far enough not to touch that of the other side.</summary>
        const float Above = 0.012f, Deep = 0.05f, Out = 0.75f;

        sealed class Gate
        {
            public required Portal Now;
            public required Slot Root, Rim, Filling, View, Behind, Door, Arrive;
            public required Window? Window;
            public required CharacterTeleporter Teleporter;
        }

        readonly Dictionary<int, Gate> gates = [];
        double looked;

        public void Apply(Portal[]? changes)
        {
            if (changes is null or []) return;
            foreach (var p in changes)
            {
                if (!gates.TryGetValue(p.E, out var g)) gates[p.E] = g = Make(p);
                if (g.Root.IsRemoved) continue;
                g.Now = p;
                float3 ahead = axes.Vector(p.Ahead).Normalized, up = axes.Vector(p.Up).Normalized;
                g.Root.LocalPosition = axes.Point(p.At);
                g.Root.LocalRotation = floatQ.LookRotation(ahead, up);
                var oval = new float3(p.HalfWidth * MetersPerUnit, p.HalfHeight * MetersPerUnit, 1);
                foreach (var s in new[] { g.Rim, g.Filling, g.View, g.Behind }) s.LocalScale = oval;
                g.Root.ActiveSelf = p.Open;
            }
            foreach (var p in changes)
            {
                var (g, to) = (gates[p.E], gates.GetValueOrDefault(p.To));
                if (g.Root.IsRemoved) continue;
                if (to is { Root.IsRemoved: false })
                {
                    if (g.Window is not null) g.Window.PortalTarget.Target = to.Behind;
                    to.Arrive.LocalPosition = new float3(0, p.Lift * MetersPerUnit, Out);
                    g.Teleporter.Exits[0].TeleportExit.Target = to.Arrive;
                }
                g.Door.ActiveSelf = to is not null && p.Walk;
                Look(g);
            }
        }

        /// <summary>Twice a second: who is near enough to see something?</summary>
        public void Step()
        {
            if (gates.Count == 0 || world.Time.WorldTime - looked < 0.5) return;
            looked = world.Time.WorldTime;
            foreach (var g in gates.Values) if (!g.Root.IsRemoved && g.Root.ActiveSelf) Look(g);
        }

        void Look(Gate g)
        {
            var see = g.Window is not null && g.Now.Open && g.Window.PortalTarget.Target is not null && gates.ContainsKey(g.Now.To)
                && world.AllUsers.Any(u => u.Root is { } body && g.Root.GlobalPointToLocal(body.HeadPosition) is { z: > 0 } eye && eye.Magnitude < Far);
            if (g.View.ActiveSelf != see) g.View.ActiveSelf = see;
            if (g.Filling.ActiveSelf == see) g.Filling.ActiveSelf = !see;
        }

        Gate Make(Portal p)
        {
            var color = p.Second ? new colorX(1, 0.45f, 0.08f) : new colorX(0.1f, 0.45f, 1);
            var root = map.AddSlot($"source portal #{p.E}");
            Slot Part(string called, float z, bool turned = false)
            {
                var s = root.AddSlot(called);
                s.LocalPosition = new float3(0, 0, z);
                if (turned) s.LocalRotation = floatQ.AxisAngle(float3.Up, 180);
                return s;
            }

            var rim = Part("rim", Above * 1.5f); // in front of the picture, which it overlaps
            var ring = rim.AttachComponent<RingMesh>();
            (ring.InnerRadius.Value, ring.OuterRadius.Value, ring.Segments.Value) = (0.96f, 1.08f, 48);
            Plain(rim, ring, color);

            CircleMesh Disc(Slot s)
            {
                var mesh = s.AttachComponent<CircleMesh>();
                (mesh.Radius.Value, mesh.Segments.Value) = (1, 48);
                return mesh;
            }
            var filling = Part("closed", Above);
            Plain(filling, Disc(filling), color.MulRGB(0.25f));

            var view = Part("view", Above);
            var behind = Part("behind", Above, true);
            Window? window = null;
            if (size > 0)
            {
                var renderer = view.AttachComponent<MeshRenderer>();
                renderer.Mesh.Target = Disc(view);
                renderer.ShadowCastMode.Value = ShadowCastMode.Off;
                var picture = view.AttachComponent<RenderTextureProvider>();
                picture.Size.Value = new int2(size, size);
                var material = view.AttachComponent<ReflectionMaterial>();
                material.ReflectionTexture.Target = picture;
                material.Sidedness.Value = Sidedness.Double; // which way the disc faces is documented nowhere; from behind it's off anyway
                renderer.Materials.Add(material);
                window = view.AttachComponent<Window>();
                window.RenderMode.Value = Window.Mode.Portal;
                window.PlaneNormal.Value = float3.Forward;
                window.Renderer.Target = renderer;
                window.ReflectionTexture.Target = picture;
                window.DisableShadows.Value = true;
            }
            view.ActiveSelf = false;

            var door = Part("door", Deep / 2);
            var box = door.AttachComponent<BoxCollider>();
            // Narrower than it looks: whoever touches it has their middle in front of the hole.
            box.Size.Value = new float3(p.HalfWidth * MetersPerUnit, p.HalfHeight * 2 * MetersPerUnit, Deep);
            box.Type.Value = ColliderType.Trigger;
            box.CharacterCollider.Value = true;
            box.IgnoreRaycasts.Value = true;
            var arrive = Part("arrive", Out, true);
            var teleporter = door.AttachComponent<CharacterTeleporter>();
            teleporter.MinimumVelocity.Value = 0;
            teleporter.MaxDirectionAngle.Value = 180;
            var exit = teleporter.Exits.Add();
            (exit.Weight.Value, exit.TransformRotation.Value, exit.TransformScale.Value, exit.RelativeExitPoint.Value) = (1, true, false, true);
            door.ActiveSelf = false;
            Plugin.Log.LogInfo($"{name}: portal #{p.E}, {(p.Second ? "orange" : "blue")}, at {p.At[0]:0} {p.At[1]:0} {p.At[2]:0}{(size > 0 ? $", window {size}x{size}" : ", no window (Maps.WaterReflections is 0)")}");
            return new() { Now = p, Root = root, Rim = rim, Filling = filling, View = view, Behind = behind, Door = door, Arrive = arrive, Window = window, Teleporter = teleporter };
        }

        static void Plain(Slot s, IAssetProvider<Mesh> mesh, colorX color)
        {
            var renderer = s.AttachComponent<MeshRenderer>();
            renderer.Mesh.Target = mesh;
            renderer.ShadowCastMode.Value = ShadowCastMode.Off;
            var material = s.AttachComponent<UnlitMaterial>();
            material.TintColor.Value = color;
            material.Sidedness.Value = Sidedness.Double;
            renderer.Materials.Add(material);
        }
    }
}
