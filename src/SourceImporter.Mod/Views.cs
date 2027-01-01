using Elements.Assets;
using Elements.Core;
using FrooxEngine;
using Renderite.Shared;

namespace SourceImporter.Mod;

/// <summary>What a map's cameras that take the view over (point_viewcontrol) do.</summary>
public enum ViewCameras
{
    /// <summary>On a monitor you see through them; in a headset they are on a screen in front of you.</summary>
    Auto,
    /// <summary>Always on a screen.</summary>
    Screen,
    Off,
}

static partial class MapLogicRunner
{
    // Shapes of SourceImport.MapLogic's JSON.
    sealed record ViewTarget(int E, string? Point, float[] Map);
    sealed record View(int Player, bool On, int Camera, int E, string? Point, float[]? At, float[]? Turn, float[]? Map, float[]? MapTurn, ViewTarget? Look, bool Snap, float Fov, bool Hold);

    /// <summary>
    /// Shows whoever runs the mod what a camera of the map sees. On a monitor by way of UserRoot.OverrideView, which is how avatars move their user's eyes, so fog, fades and texts come along. In a
    /// headset, where a view that moves by itself makes people sick, on a screen that floats in front of them; and there too when Resonite doesn't follow the override. Guests keep their own view.
    /// </summary>
    sealed class Views(Slot map, string name, World world, Axes axes, Dictionary<int, Rest> slots, Pace pace) : IDisposable
    {
        const double Longest = 300; // seconds; a map that never gives the view back
        const double Settling = 1.5;
        const float Turning = 0.6f; // CTriggerCamera::FollowTarget: the share of the way it turns per second
        const float ScreenAway = 1.8f, ScreenWide = 1.7f, ScreenHigh = ScreenWide * 9 / 16;
        static readonly int2 Picture = new(1280, 720);

        readonly Axes? local = Axes.Local(map);
        readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
        View? view;
        Slot? eye, home, screen;
        FrooxEngine.Camera? camera;
        SyncRef<Slot>? taken;
        Slot? before;
        int shown = -1;
        bool failed, followed, tooLong, ignored;
        double since, updated;
        floatQ? facing;

        /// <summary>The picture itself comes from the camera now.</summary>
        public bool Taken => taken is not null;

        public void Apply(View[]? changes)
        {
            foreach (var v in changes ?? [])
            {
                if (v.Player != world.LocalUser.AllocationID || failed || Plugin.Settings.Views.Value == ViewCameras.Off) continue;
                if (!v.On) { tooLong = false; End(); continue; }
                if (view is null) since = clock.Elapsed.TotalSeconds;
                view = v;
            }
        }

        public void Update()
        {
            if (failed || view is null || tooLong) return;
            try { Show(view); }
            catch (Exception e)
            {
                failed = true;
                End();
                Plugin.Log.LogWarning($"{name}: CHECK: no camera views from now on: {e}");
            }
        }

        void Show(View v)
        {
            var now = clock.Elapsed.TotalSeconds;
            var dt = (float)Math.Clamp(now - updated, 0, 0.1);
            updated = now;
            if (now - since > Longest)
            {
                Plugin.Log.LogWarning($"{name}: CHECK: a camera had your view for {Longest:0} seconds; you get it back");
                End();
                tooLong = true;
                return;
            }
            var cut = shown != v.Camera;
            if (cut) (shown, facing) = (v.Camera, null);
            var (at, turn) = Where(v);
            if (v.Look is { } look)
            {
                var way = Spot(look) - at;
                if (way.Magnitude > 0.01f)
                {
                    var wanted = floatQ.LookRotation(way.Normalized, map.LocalDirectionToGlobal(axes.Vector([0, 0, 1]).Normalized));
                    facing = facing is not { } old ? v.Snap ? wanted : turn : MathX.Slerp(old, wanted, 1 - MathF.Exp(-Turning * dt));
                }
                turn = facing ?? turn;
            }
            var onScreen = world.InputInterface.VR_Active || Plugin.Settings.Views.Value == ViewCameras.Screen || ignored;
            if (onScreen) { GiveBack(); ShowScreen(at, turn, v.Fov); }
            else Take(at, turn, cut);
            pace.Hold(v.Hold && !onScreen);
        }

        // ---- where ----

        static Slot? Point(Slot of, string? point) => point is null ? null : of.Children.Where(c => c.Name?.StartsWith(BoneNode, StringComparison.Ordinal) == true).SelectMany(c => c.Children).FirstOrDefault(c => c.Name == AttachmentNode + point);

        Slot? Body(int e) => e >= 0 && slots.TryGetValue(e, out var rest) && !rest.Slot.IsRemoved ? rest.Slot : null;

        (float3, floatQ) Where(View v)
        {
            static floatQ Look(float3 ahead, float3 up) => floatQ.LookRotation(ahead.Normalized, up.Normalized);
            static float[] Turned(float[] q, float x, float y, float z)
            {
                // q * (x, y, z) * conjugate(q)
                var (a, b, c, w) = (q[0], q[1], q[2], q[3]);
                var (tx, ty, tz) = (2 * (b * z - c * y), 2 * (c * x - a * z), 2 * (a * y - b * x));
                return [x + w * tx + b * tz - c * ty, y + w * ty + c * tx - a * tz, z + w * tz + a * ty - b * tx];
            }
            if (local is not null && Body(v.E) is { } on)
            {
                if (Point(on, v.Point) is { } knob) return (knob.GlobalPosition, Look(knob.LocalDirectionToGlobal(local.Vector([1, 0, 0]).Normalized), knob.LocalDirectionToGlobal(local.Vector([0, 0, 1]).Normalized)));
                if (v.Point is null)
                    return (on.LocalPointToGlobal(local.Vector(v.At!)), Look(on.LocalDirectionToGlobal(local.Vector(Turned(v.Turn!, 1, 0, 0)).Normalized), on.LocalDirectionToGlobal(local.Vector(Turned(v.Turn!, 0, 0, 1)).Normalized)));
            }
            return (map.LocalPointToGlobal(axes.Point(v.Map!)), Look(map.LocalDirectionToGlobal(axes.Vector(Turned(v.MapTurn!, 1, 0, 0)).Normalized), map.LocalDirectionToGlobal(axes.Vector(Turned(v.MapTurn!, 0, 0, 1)).Normalized)));
        }

        float3 Spot(ViewTarget t) => (Body(t.E) is { } on ? Point(on, t.Point)?.GlobalPosition : null) ?? map.LocalPointToGlobal(axes.Point(t.Map));

        // ---- on a monitor ----

        void Take(float3 at, floatQ turn, bool cut)
        {
            if (eye is null || eye.IsRemoved)
            {
                // Not a local slot: what Resonite sends to others can't point at one of those.
                eye = map.AddSlot("source view");
                eye.PersistentSelf = false;
            }
            (eye.GlobalPosition, eye.GlobalRotation, eye.GlobalScale) = (at, turn, float3.One);
            if (taken is null)
            {
                if (world.LocalUser.Root?.OverrideView is not { } field) return;
                (taken, before, followed) = (field, field.Target, false);
                taken.Target = eye;
                since = clock.Elapsed.TotalSeconds;
                Plugin.Log.LogInfo($"{name}: you see through camera #{shown}");
                return;
            }
            if (taken.Target != eye) taken.Target = eye; // an avatar put on meanwhile
            if (followed) return;
            if ((world.LocalUserViewPosition - at).Magnitude < 0.5f) { followed = true; return; }
            if (clock.Elapsed.TotalSeconds - since < Settling) return;
            Plugin.Log.LogWarning($"{name}: CHECK: Resonite shows {world.LocalUserViewPosition} although the camera is at {at}; it goes onto a screen");
            ignored = true;
            GiveBack();
        }

        void GiveBack()
        {
            if (taken is null) return;
            try { if (!taken.IsRemoved && taken.Target == eye) taken.Target = before is { IsRemoved: false } ? before : null!; }
            finally { (taken, before) = (null, null); }
        }

        // ---- on a screen ----

        void ShowScreen(float3 at, floatQ turn, float fov)
        {
            if (home is null || home.IsRemoved)
            {
                home = map.AddLocalSlot("source view screen");
                var lens = home.AddSlot("camera");
                var picture = lens.AttachComponent<RenderTextureProvider>();
                picture.Size.Value = Picture;
                camera = lens.AttachComponent<FrooxEngine.Camera>();
                (camera.NearClipping.Value, camera.FarClipping.Value) = (0.02f, 500);
                camera.Clear.Value = CameraClearMode.Color;
                camera.ClearColor.Value = colorX.Black;
                camera.Postprocessing.Value = false;
                camera.RenderShadows.Value = false;
                camera.RenderTexture.Target = picture;
                screen = home.AddSlot("screen");
                var sheet = screen.AttachComponent<QuadMesh>();
                sheet.Size.Value = new float2(ScreenWide, ScreenHigh);
                sheet.DualSided.Value = true;
                var look = screen.AttachComponent<UnlitMaterial>();
                look.Texture.Target = picture;
                look.BlendMode.Value = BlendMode.Opaque;
                var r = screen.AttachComponent<MeshRenderer>();
                r.Mesh.Target = sheet;
                r.Materials.Add(look);
                r.ShadowCastMode.Value = ShadowCastMode.Off;
                camera.ExcludeRender.Add(screen);
                if (world.LocalUser.Root is { } me) camera.ExcludeRender.Add(me.Slot); // the map's people are in the picture, whoever watches isn't
                Settle(true);
                Plugin.Log.LogInfo($"{name}: camera #{shown} is on a screen in front of you");
            }
            (camera!.Slot.GlobalPosition, camera.Slot.GlobalRotation) = (at, turn);
            // A game's angle is across, for a 4:3 picture; Resonite counts up and down.
            camera.FieldOfView.Value = MathF.Atan(MathF.Tan(Math.Clamp(fov > 0 ? fov : 75, 10, 130) * MathF.PI / 360) * 0.75f) * 360 / MathF.PI;
            Settle(false);
        }

        /// <summary>It hangs still, and only comes after them when they have walked off or turned away.</summary>
        void Settle(bool first)
        {
            var (eyes, head) = (world.LocalUserViewPosition, world.LocalUserViewRotation);
            var ahead = head * float3.Forward;
            ahead = new float3(ahead.x, 0, ahead.z);
            if (ahead.Magnitude < 0.2f) return;
            var scale = world.LocalUserGlobalScale.x is > 0.01f and var s ? s : 1;
            var spot = eyes + ahead.Normalized * ScreenAway * scale;
            if (!first && (screen!.GlobalPosition - spot).Magnitude is var off && off < 1.1f * scale) return;
            // Smoothly, over some frames, once it has to move.
            screen!.GlobalPosition = first ? spot : MathX.Lerp(screen.GlobalPosition, spot, 0.12f);
            var way = screen.GlobalPosition - eyes;
            screen.GlobalRotation = floatQ.LookRotation(way.Normalized, float3.Up);
            screen.GlobalScale = float3.One * scale;
        }

        // ---- the end ----

        void End()
        {
            var was = view is not null;
            (view, shown, facing) = (null, -1, null);
            try
            {
                GiveBack();
                pace.Hold(false);
                if (home is { IsRemoved: false }) home.Destroy();
                if (eye is { IsRemoved: false }) eye.Destroy();
            }
            finally { (home, screen, camera, eye) = (null, null, null, null); }
            if (was) Plugin.Log.LogInfo($"{name}: your own view again");
        }

        public void Dispose() { try { End(); } catch (Exception e) { Plugin.Log.LogWarning($"{name}: CHECK: the view wasn't given back: {e.Message}"); } }
    }
}
