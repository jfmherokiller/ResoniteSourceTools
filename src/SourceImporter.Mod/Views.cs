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
    sealed record View(int Player, bool On, int Camera, int E, string? Point, float[]? At, float[]? Turn, float[]? Map, float[]? MapTurn, ViewTarget? Look, bool Snap, float Fov, bool Hold, float Zoom, Second? Second);
    sealed record Second(float[]? Map, float[]? Turn, float Fov, float[] Mix, float[] Fade);

    /// <summary>
    /// Shows whoever runs the mod what a camera of the map sees. On a monitor by way of UserRoot.OverrideView, which is how avatars move their user's eyes, so fog, fades and texts come along. In a
    /// headset, where a view that moves by itself makes people sick, on a screen that floats in front of them; and there too when Resonite doesn't follow the override. Guests keep their own view.
    /// </summary>
    sealed class Views(Slot map, string name, World world, Axes axes, Dictionary<int, Rest> slots, Pace pace) : IDisposable
    {
        const double Longest = 300, LongestRide = 1200; // seconds; a map that never gives the view back. In Breen's office you hang in a pod for minutes
        const double Settling = 1.5;
        const float Turning = 0.6f; // CTriggerCamera::FollowTarget: the share of the way it turns per second
        const float ScreenAway = 1.8f, ScreenWide = 1.7f, ScreenHigh = ScreenWide * 9 / 16;
        static readonly int2 Picture = new(1280, 720);

        readonly Axes? local = Axes.Local(map);
        readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
        View? view;
        Slot? eye, screen;
        bool filled;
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
            if (now - since > (v.E == v.Camera ? LongestRide : Longest))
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
            if (onScreen) { GiveBack(); ShowScreen(v, at, turn); }
            else
            {
                Take(at, turn);
                // By itself Resonite draws it best, but it can neither zoom nor mix two pictures.
                if (v.Second is not null || v.Zoom > 0) FillWindow(v, at, turn); else Unfilm();
            }
            pace.Hold(v.Hold && !onScreen);
        }

        // ---- where ----

        /// <summary>Whom a pod takes along, and where its eyes are by now: only here it is known where a model's bones are.</summary>
        public float[][] Riders() => view is { } v && v.E >= 0 && v.E == v.Camera && !failed && !tooLong ? [[v.Player, .. axes.ToSource(map.GlobalPointToLocal(Where(v).At))]] : [];

        static Slot? Point(Slot of, string? point) => point is null ? null : of.Children.Where(c => c.Name?.StartsWith(BoneNode, StringComparison.Ordinal) == true).SelectMany(c => c.Children).FirstOrDefault(c => c.Name == AttachmentNode + point);

        Slot? Body(int e) => e >= 0 && slots.TryGetValue(e, out var rest) && !rest.Slot.IsRemoved ? rest.Slot : null;

        /// <summary>q * (x, y, z) * conjugate(q)</summary>
        static float[] Turned(float[] q, float x, float y, float z)
        {
            var (a, b, c, w) = (q[0], q[1], q[2], q[3]);
            var (tx, ty, tz) = (2 * (b * z - c * y), 2 * (c * x - a * z), 2 * (a * y - b * x));
            return [x + w * tx + b * tz - c * ty, y + w * ty + c * tx - a * tz, z + w * tz + a * ty - b * tx];
        }

        public (float3 At, floatQ Turn) Where(View v)
        {
            static floatQ Look(float3 ahead, float3 up) => floatQ.LookRotation(ahead.Normalized, up.Normalized);
            if (local is not null && Body(v.E) is { } on)
            {
                if (Point(on, v.Point) is { } knob) return (knob.GlobalPosition, Look(knob.LocalDirectionToGlobal(local.Vector([1, 0, 0]).Normalized), knob.LocalDirectionToGlobal(local.Vector([0, 0, 1]).Normalized)));
                if (v.Point is null || v.E == v.Camera)
                    return (on.LocalPointToGlobal(local.Vector(v.At!)), Look(on.LocalDirectionToGlobal(local.Vector(Turned(v.Turn!, 1, 0, 0)).Normalized), on.LocalDirectionToGlobal(local.Vector(Turned(v.Turn!, 0, 0, 1)).Normalized)));
            }
            return (map.LocalPointToGlobal(axes.Point(v.Map!)), Look(map.LocalDirectionToGlobal(axes.Vector(Turned(v.MapTurn!, 1, 0, 0)).Normalized), map.LocalDirectionToGlobal(axes.Vector(Turned(v.MapTurn!, 0, 0, 1)).Normalized)));
        }

        float3 Spot(ViewTarget t) => (Body(t.E) is { } on ? Point(on, t.Point)?.GlobalPosition : null) ?? map.LocalPointToGlobal(axes.Point(t.Map));

        // ---- on a monitor ----

        void Take(float3 at, floatQ turn)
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

        // ---- pictures of cameras ----

        /// <summary>
        /// What one or two cameras see, on sheets one just in front of the other: the first picture, without its colours or as a negative if the map wants that, the second one added to it, and a fade
        /// over all (script_intro, IntroScreenSpaceEffect). Nothing of this is sent to others.
        /// </summary>
        sealed class Sheets
        {
            const int Queue = 3600; // above the map, under fades and texts of its own
            public readonly Slot Home, Board;
            readonly FrooxEngine.Camera front, behind;
            readonly RenderTextureProvider frontPicture, behindPicture;
            readonly UnlitMaterial frontLook, behindLook, fade;
            readonly GrayscaleMaterial grey;
            readonly InvertMaterial negative;
            readonly Slot greySheet, negativeSheet, behindSheet, fadeSheet;
            readonly Slot map;
            int2 size;
            int looked, told;
            float3 began;

            public Sheets(Slot map, World world)
            {
                this.map = map;
                Home = map.AddLocalSlot("source view pictures");
                Board = Home.AddSlot("board");
                var sheet = Board.AttachComponent<QuadMesh>();
                sheet.Size.Value = float2.One;
                sheet.DualSided.Value = false; // the materials show both sides; a second sheet adds a mirrored picture (owner's screenshot, 2026-12-31) and undoes the negative
                var order = 0;
                // Each a little nearer than the one before; the board is scaled, so these are shares of its height.
                (Slot, M) On<M>(string name) where M : MaterialProvider, new()
                {
                    var slot = Board.AddSlot(name);
                    slot.LocalPosition = float3.Backward * (0.002f * order);
                    var m = slot.AttachComponent<M>();
                    var r = slot.AttachComponent<MeshRenderer>();
                    r.Mesh.Target = sheet;
                    r.Materials.Add(m);
                    r.ShadowCastMode.Value = ShadowCastMode.Off;
                    r.SortingOrder.Value = order++;
                    return (slot, m);
                }
                void Plain(UnlitMaterial m, BlendMode mode, int queue)
                {
                    m.BlendMode.Value = mode;
                    m.Sidedness.Value = Sidedness.Double;
                    m.ZWrite.Value = mode == BlendMode.Opaque ? ZWrite.On : ZWrite.Off;
                    m.RenderQueue.Value = Queue + queue;
                }
                (_, var dark) = On<UnlitMaterial>("black");
                Plain(dark, BlendMode.Opaque, 0);
                dark.TintColor.Value = colorX.Black;
                (_, frontLook) = On<UnlitMaterial>("first");
                Plain(frontLook, BlendMode.Additive, 1);
                (greySheet, grey) = On<GrayscaleMaterial>("grey");
                (grey.Sidedness.Value, grey.ZWrite.Value, grey.RenderQueue.Value) = (Sidedness.Double, ZWrite.Off, Queue + 2);
                (negativeSheet, negative) = On<InvertMaterial>("negative");
                (negative.Sidedness.Value, negative.ZWrite.Value, negative.RenderQueue.Value) = (Sidedness.Double, ZWrite.Off, Queue + 3);
                (behindSheet, behindLook) = On<UnlitMaterial>("second");
                Plain(behindLook, BlendMode.Additive, 4);
                (fadeSheet, fade) = On<UnlitMaterial>("fade");
                Plain(fade, BlendMode.Alpha, 5);

                (FrooxEngine.Camera, RenderTextureProvider) Film(string name)
                {
                    var slot = Home.AddSlot(name);
                    var picture = slot.AttachComponent<RenderTextureProvider>();
                    var c = slot.AttachComponent<FrooxEngine.Camera>();
                    (c.NearClipping.Value, c.FarClipping.Value) = (0.02f, 1000);
                    c.Clear.Value = CameraClearMode.Color;
                    c.ClearColor.Value = colorX.Black;
                    c.Postprocessing.Value = false;
                    c.RenderShadows.Value = false;
                    c.RenderTexture.Target = picture;
                    c.ExcludeRender.Add(Board);
                    if (world.LocalUser.Root is { } me) c.ExcludeRender.Add(me.Slot); // the map's people are in the picture, whoever watches isn't
                    return (c, picture);
                }
                (front, frontPicture) = Film("first camera");
                (behind, behindPicture) = Film("second camera");
                (frontLook.Texture.Target, behindLook.Texture.Target) = (frontPicture, behindPicture);
            }

            /// <summary>A game's angle is across, for a 4:3 picture; Resonite counts up and down.</summary>
            static float Upright(float across) => MathF.Atan(MathF.Tan(Math.Clamp(across, 0.5f, 172) * MathF.PI / 360) * 0.75f) * 360 / MathF.PI;
            static colorX Share(float v) => new(v, v, v, 1, ColorProfile.sRGB);

            public void Show(int2 picture, float3 at, floatQ turn, float fov, (float3 At, floatQ Turn)? second, Second? mix)
            {
                if (picture != size) frontPicture.Size.Value = behindPicture.Size.Value = size = picture;
                // Texts, fog and flares hang before the user's eyes, which may be right where the camera is: they'd be in its picture too.
                if (looked++ % 60 == 0)
                    foreach (var s in map.Children)
                        if (s != Home && s.Name is "source overlays" or "source air" or "source lens flares" or "source view")
                            foreach (var c in new[] { front, behind }) if (!c.ExcludeRender.Contains(s)) c.ExcludeRender.Add(s);
                float[] m = mix?.Mix ?? [0, 1, 0, 0], f = mix?.Fade ?? [0, 0, 0, 0];
                if (fov <= 0) fov = 75;
                var covered = f[3] > 0.995f;
                front.Enabled = m[1] > 0.003f && !covered;
                behind.Enabled = second is not null && m[0] > 0.003f && !covered;
                (front.Slot.GlobalPosition, front.Slot.GlobalRotation) = (at, turn);
                front.FieldOfView.Value = Upright(fov);
                if (second is var (there, facing))
                {
                    (behind.Slot.GlobalPosition, behind.Slot.GlobalRotation) = (there, facing);
                    behind.FieldOfView.Value = Upright(mix!.Fov > 0 ? mix.Fov : fov);
                }
                // A cut of the second camera, and how it is doing a little later: nothing else tells whether its picture arrives.
                if (behind.Enabled && second is var (now, _))
                {
                    if (told == 0 || (now - began).Magnitude > 20) { told = 1; began = now; }
                    if (told++ == 90)
                        Plugin.Log.LogInfo($"second camera at {now}: {behind.FieldOfView.Value:0} degrees, picture {(behindPicture.IsAssetAvailable ? $"{size.x}x{size.y}" : "CHECK: missing")}, sheet {(behindSheet.IsActive ? "shown" : "CHECK: hidden")}, mix {string.Join(' ', m.Select(x => x.ToString("0.00")))}, fade {f[3]:0.00}");
                }
                frontLook.TintColor.Value = Share(m[1]);
                behindLook.TintColor.Value = Share(m[0]);
                behindSheet.ActiveSelf = behind.Enabled;
                (greySheet.ActiveSelf, grey.Lerp.Value) = (m[2] > 0.01f && !covered, m[2]);
                (negativeSheet.ActiveSelf, negative.Lerp.Value) = (m[3] > 0.01f && !covered, m[3]);
                fadeSheet.ActiveSelf = f[3] > 0.003f;
                fade.TintColor.Value = new colorX(f[0], f[1], f[2], f[3], ColorProfile.sRGB);
            }
        }

        Sheets? sheets;

        void Film(View v, int2 picture, float3 at, floatQ turn)
        {
            if (sheets is null || sheets.Home.IsRemoved) sheets = new(map, world);
            (float3, floatQ)? second = v.Second is { Map: { } there, Turn: { } facing }
                ? (map.LocalPointToGlobal(axes.Point(there)), floatQ.LookRotation(map.LocalDirectionToGlobal(axes.Vector(Turned(facing, 1, 0, 0)).Normalized), map.LocalDirectionToGlobal(axes.Vector(Turned(facing, 0, 0, 1)).Normalized))) : null;
            sheets.Show(picture, at, turn, v.Zoom > 0 ? v.Zoom : v.Fov, second, v.Second);
        }

        /// <summary>A monitor shows the sheets and nothing else: they are right before the eyes and exactly as large as the window is from there.</summary>
        void FillWindow(View v, float3 at, floatQ turn)
        {
            const float Near = 0.13f, Spare = 1.01f; // just outside the map's own fades
            var window = world.InputInterface.WindowResolution;
            if (window.x < 16 || window.y < 16) window = Picture;
            var shrink = Math.Min(1, 1440f / window.y);
            Film(v, new int2((int)(window.x * shrink), (int)(window.y * shrink)), at, turn);
            var high = 2 * Near * MathF.Tan(Math.Clamp(world.LocalUserDesktopFOV, 5, 170) * MathF.PI / 360) * Spare;
            var board = sheets!.Board;
            (board.GlobalPosition, board.GlobalRotation) = (at + turn * float3.Forward * Near, turn);
            board.GlobalScale = new float3(high * window.x / window.y, high, high);
            if (filled) return;
            filled = true;
            Plugin.Log.LogInfo($"{name}: pictures of cameras fill the window, {window.x}x{window.y}, {world.LocalUserDesktopFOV:0} degrees");
        }

        // ---- on a screen ----

        void ShowScreen(View v, float3 at, floatQ turn)
        {
            var first = screen is null || screen.IsRemoved;
            Film(v, Picture, at, turn);
            screen = sheets!.Board;
            if (first) Plugin.Log.LogInfo($"{name}: camera #{shown} is on a screen in front of you");
            Settle(first);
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
            screen.GlobalScale = new float3(ScreenWide, ScreenHigh, ScreenHigh) * scale;
        }

        // ---- the end ----

        void Unfilm()
        {
            if (sheets is { Home.IsRemoved: false } s) s.Home.Destroy();
            (sheets, screen, filled) = (null, null, false);
        }

        void End()
        {
            var was = view is not null;
            (view, shown, facing) = (null, -1, null);
            try
            {
                GiveBack();
                pace.Hold(false);
                Unfilm();
                if (eye is { IsRemoved: false }) eye.Destroy();
            }
            finally { (sheets, screen, eye) = (null, null, null); }
            if (was) Plugin.Log.LogInfo($"{name}: your own view again");
        }

        public void Dispose() { try { End(); } catch (Exception e) { Plugin.Log.LogWarning($"{name}: CHECK: the view wasn't given back: {e.Message}"); } }
    }
}
