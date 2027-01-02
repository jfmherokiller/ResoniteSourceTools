using Elements.Assets;
using Elements.Core;
using FrooxEngine;
using FrooxEngine.Store;
using Renderite.Shared;

namespace SourceImporter.Mod;

static partial class MapLogicRunner
{
    // Shapes of SourceImport.MapLogic's JSON.
    sealed record Veil(int Player, float[] Color, float[][] Steps);
    sealed record Title(string Text, float X, float Y, float[] Color, float[] Color2, int Effect, float FadeIn, float FadeOut, float Hold, float Fx, float Size);
    sealed record Caption(int Player, string Channel, Title? Title);
    sealed record Picture(string File, int Columns, bool Additive);
    sealed record Shake(int Player, int Command, float Amplitude, float Frequency, float Duration);

    /// <summary>
    /// What lies over somebody's picture: fades and texts. As with <see cref="Air"/> everyone has a slot of their own that follows their eyes and that only they see, made of stock components,
    /// so guests have it without the mod. Shaking the picture is left to <see cref="ScreenShaker"/>, for whoever runs the mod.
    /// </summary>
    sealed class Overlays(Slot map, string name, World world, string folder, Picture[] pictures)
    {
        const int MostUsers = 8, VeilQueue = 4500, TextQueue = 4600;
        // The game's screen, a meter away: small enough to take in with a headset on.
        const float Away = 1, Wide = 1.3f, High = 0.85f, VeilSize = 0.12f; // the fade is right at the eyes: UnlitMaterial only covers what is behind it
        const double Often = 1 / 30.0;
        /// <summary>Of Poppins, which Resonite's default font looks like, in ems. TextRenderer.Size is ten times an em in meters.</summary>
        internal const float LineHeight = 1.5f;

        sealed class Words
        {
            public required Title Title;
            public required TextRenderer Renderer;
            public required double Since;
            public int Written = -1;
            public float Shown = -1;
        }

        sealed class View
        {
            public required Slot Slot, Shown;
            public UnlitMaterial? Veil;
            public Slot? VeilSlot;
            public Veil? Fade;
            public double FadeSince;
            public float Opacity = -1;
            public Slot? Sheet;
            public UnlitMaterial? Look;
            public int Picture = -1, Frame;
            public double PictureSince;
            public readonly Dictionary<string, Words> Texts = [];
        }

        readonly Dictionary<int, View> views = [];
        readonly System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
        Slot? home;
        TextUnlitMaterial? ink;
        double updated;
        bool failed;

        View? Of(int player)
        {
            if (views.TryGetValue(player, out var view) && !view.Slot.IsRemoved) return view;
            if (views.Count >= MostUsers || world.AllUsers.FirstOrDefault(u => u.AllocationID == player) is not { } user) return null;
            if (home is null)
            {
                home = map.AddSlot("source overlays");
                home.PersistentSelf = false; // nothing would follow anyone in a saved copy
            }
            if (home.IsRemoved) return null;
            var slot = home.AddSlot("view");
            slot.GlobalScale = float3.One;
            var follow = slot.AttachComponent<PositionAtUser>();
            follow.TargetUser.Target = user;
            follow.PositionSource.Value = UserRoot.UserNode.View;
            follow.RotationSource.Value = UserRoot.UserNode.View;
            if (!follow.PositionDrive.IsLinkValid) follow.PositionDrive.Target = slot.Position_Field;
            if (!follow.RotationDrive.IsLinkValid) follow.RotationDrive.Target = slot.Rotation_Field;
            follow.RunAfterFinalPoseUpdate.Value = true;
            var shown = slot.AddSlot("shown");
            shown.ActiveSelf = false;
            var only = shown.ActiveSelf_Field.OverrideForUser(user, true);
            only.Default.Value = false;
            only.ClearOnUserLeave.Value = true;
            return views[player] = new() { Slot = slot, Shown = shown };
        }

        // ---- pictures (env_screenoverlay) ----

        const int PictureQueue = 4400; // under fades and texts
        const float PictureAway = 0.16f, Across = 1.3f, FramesPerSecond = 15; // tangent of half of what it covers: 105 degrees, more than most see at once
        readonly Dictionary<int, StaticTexture2D?> films = [];
        readonly HashSet<int> fetching = [];

        /// <summary>Null while it is being read, or for good when it can't be.</summary>
        StaticTexture2D? Film(int i)
        {
            if (films.TryGetValue(i, out var found) || home is null || !fetching.Add(i)) return found is { IsRemoved: false } ? found : null;
            map.StartGlobalTask(async () =>
            {
                StaticTexture2D? made = null;
                try
                {
                    await default(ToBackground);
                    var url = await map.Engine.LocalDB.ImportLocalAssetAsync(Path.Combine(folder, pictures[i].File), LocalDB.ImportLocation.Copy).ConfigureAwait(false);
                    await default(ToWorld);
                    if (home is not { IsRemoved: false } || url is null) return;
                    made = home.AttachComponent<StaticTexture2D>();
                    made.URL.Value = url;
                    made.WrapModeU.Value = made.WrapModeV.Value = TextureWrapMode.Clamp;
                }
                catch (Exception e) { Plugin.Log.LogWarning($"{name}: CHECK: a picture over the view couldn't be loaded: {e.Message}"); await default(ToWorld); }
                finally { films[i] = made; }
            });
            return null;
        }

        void Lay(View view, int picture)
        {
            (view.Picture, view.Frame, view.PictureSince) = (picture >= 0 && picture < pictures.Length ? picture : -1, -1, clock.Elapsed.TotalSeconds);
            if (view.Sheet is { IsRemoved: false }) view.Sheet.ActiveSelf = false;
            if (view.Picture >= 0) Plugin.Log.LogInfo($"{name}: picture {pictures[view.Picture].File} over the view");
            Roll(view, clock.Elapsed.TotalSeconds);
        }

        void Roll(View view, double now)
        {
            if (view.Picture < 0 || Film(view.Picture) is not { } film) return;
            var p = pictures[view.Picture];
            var frame = (int)((now - view.PictureSince) * FramesPerSecond) % p.Columns;
            if (frame == view.Frame) return;
            if (view.Sheet is null || view.Sheet.IsRemoved)
            {
                view.Sheet = view.Shown.AddSlot("picture");
                view.Sheet.LocalPosition = float3.Forward * PictureAway;
                var quad = view.Sheet.AttachComponent<QuadMesh>();
                quad.Size.Value = new float2(2 * Across * PictureAway * 16 / 9f, 2 * Across * PictureAway);
                var m = view.Look = view.Sheet.AttachComponent<UnlitMaterial>();
                (m.ZWrite.Value, m.Sidedness.Value, m.RenderQueue.Value) = (ZWrite.Off, Sidedness.Double, PictureQueue);
                var r = view.Sheet.AttachComponent<MeshRenderer>();
                r.Mesh.Target = quad;
                r.Materials.Add(m);
                r.ShadowCastMode.Value = ShadowCastMode.Off;
            }
            view.Frame = frame;
            var look = view.Look!;
            look.Texture.Target = film;
            look.BlendMode.Value = p.Additive ? BlendMode.Additive : BlendMode.Alpha;
            look.TintColor.Value = new colorX(1, 1, 1, p.Additive ? 1 : 0.7f, ColorProfile.sRGB); // nobody should be blind behind one that covers all
            look.TextureScale.Value = new float2(1f / p.Columns, 1);
            look.TextureOffset.Value = new float2((float)frame / p.Columns, 0);
            view.Sheet.ActiveSelf = true;
        }

        public void Apply(Veil[]? veils, Caption[]? captions, Shake[]? shakes, int[][]? laid, float scale)
        {
            if (failed) return;
            try
            {
                if (Plugin.Settings.ScreenShake.Value)
                    foreach (var s in shakes ?? [])
                        if (s.Player == world.LocalUser.AllocationID) ScreenShaker.Shake(world, s.Command, s.Amplitude * MetersPerUnit * scale, s.Frequency, s.Duration);
                if (Plugin.Settings.Fades.Value) foreach (var v in veils ?? []) if (Of(v.Player) is { } view) Fade(view, v);
                if (Plugin.Settings.Fades.Value) foreach (var p in laid ?? []) if (Of(p[0]) is { } view) Lay(view, p[1]);
                if (Plugin.Settings.Texts.Value) foreach (var c in captions ?? []) if ((Plugin.Settings.Subtitles.Value || !c.Channel.StartsWith("subtitle ", StringComparison.Ordinal)) && Of(c.Player) is { } view) Write(view, c);
            }
            catch (Exception e) { Fail(e); }
        }

        // The map goes on without them, and nobody is left in the dark.
        void Fail(Exception e)
        {
            failed = true;
            if (home is { IsRemoved: false }) home.Destroy();
            Plugin.Log.LogWarning($"{name}: CHECK: no texts and fades from now on: {e}");
        }

        void Fade(View view, Veil veil)
        {
            (view.Fade, view.FadeSince, view.Opacity) = (veil.Steps.Length > 0 ? veil : null, clock.Elapsed.TotalSeconds, -1);
            if (view.Veil is null)
            {
                if (view.Fade is null) return;
                var slot = view.VeilSlot = view.Shown.AddSlot("fade");
                var ball = slot.AttachComponent<IcoSphereMesh>();
                ball.Radius.Value = VeilSize;
                ball.Subdivisions.Value = 2;
                var m = view.Veil = slot.AttachComponent<UnlitMaterial>();
                m.BlendMode.Value = BlendMode.Alpha;
                m.ZWrite.Value = ZWrite.Off;
                m.Sidedness.Value = Sidedness.Double;
                m.RenderQueue.Value = VeilQueue;
                var r = slot.AttachComponent<MeshRenderer>();
                r.Mesh.Target = ball;
                r.Materials.Add(m);
                r.ShadowCastMode.Value = ShadowCastMode.Off;
            }
            Show(view, clock.Elapsed.TotalSeconds);
        }

        static float OpacityAt(float[][] steps, double at)
        {
            foreach (var s in steps)
            {
                if (at < s[0]) return s[1] + (s[2] - s[1]) * (float)(at / s[0]);
                at -= s[0];
            }
            return 0;
        }

        static void Show(View view, double now)
        {
            if (view.VeilSlot is not { IsRemoved: false } slot) return;
            var opacity = view.Fade is { } f ? MathF.Round(OpacityAt(f.Steps, now - view.FadeSince), 3) : 0;
            if (opacity == view.Opacity) return;
            view.Opacity = opacity;
            slot.ActiveSelf = opacity > 0;
            if (opacity > 0 && view.Fade is { } fade) view.Veil!.TintColor.Value = new colorX(fade.Color[0], fade.Color[1], fade.Color[2], opacity, ColorProfile.sRGB);
            if (view.Fade is { } over && now - view.FadeSince > over.Steps.Sum(s => s[0])) view.Fade = null;
        }

        void Write(View view, Caption c)
        {
            if (view.Texts.Remove(c.Channel, out var old) && !old.Renderer.IsRemoved) old.Renderer.Slot.Destroy();
            if (c.Title is not { } t) return;
            if (ink is null)
            {
                ink = home!.AttachComponent<TextUnlitMaterial>();
                ink.BlendMode.Value = BlendMode.Alpha;
                ink.ZWrite.Value = ZWrite.Off;
                ink.ZTest.Value = ZTest.Always;
                ink.RenderQueue.Value = TextQueue;
                ink.OutlineThickness.Value = 0.1f;
                ink.OutlineColor.Value = new colorX(0, 0, 0, 0.6f, ColorProfile.sRGB);
            }
            var lines = t.Text.Count(l => l == '\n') + 1;
            var height = Math.Min(lines * t.Size * 1.2f, 1) * High;
            var slot = view.Shown.AddSlot(c.Channel);
            var text = slot.AttachComponent<TextRenderer>();
            text.Font.Target = world.GetDefaultFont();
            text.Material.Target = ink;
            // The size is worked out here, and the box has room to spare. Resonite's own fitting gives up after 12 tries and then may leave a text at a third of the size; it's only for what is still too long.
            var longest = t.Text.Split('\n').Max(l => l.Sum(c => c >= 0x2E80 ? 1.1f : 0.6f)); // in ems; Chinese and the like are wide
            text.Bounded.Value = true;
            text.BoundsSize.Value = new float2(Wide, height * 1.5f);
            text.Size.Value = 10 * Math.Min(height / lines / LineHeight, Wide / Math.Max(longest, 1));
            text.HorizontalAutoSize.Value = true;
            text.VerticalAutoSize.Value = true;
            text.HorizontalAlign.Value = t.X == -1 ? TextHorizontalAlignment.Center : t.X < 0 ? TextHorizontalAlignment.Right : TextHorizontalAlignment.Left;
            text.VerticalAlign.Value = TextVerticalAlignment.Middle;
            // CHudMessage::XPosition and YPosition: where the text begins, or ends when counted from the other side.
            var left = t.X == -1 ? 0 : t.X < 0 ? t.X * Wide : t.X * Wide;
            var top = t.Y == -1 ? (1 - height / High) / 2 : t.Y < 0 ? 1 + t.Y - height / High : Math.Min(t.Y, 1 - height / High);
            slot.LocalPosition = new float3(left, (0.5f - top) * High - height / 2, Away);
            var words = view.Texts[c.Channel] = new() { Title = t, Renderer = text, Since = clock.Elapsed.TotalSeconds };
            Show(words, 0);
            Plugin.Log.LogInfo($"{name}: text for user {view.Slot.GetComponent<PositionAtUser>()?.TargetUser.Target?.AllocationID}: {t.Text.Replace("\n", " / ")}");
        }

        /// <summary>CHudMessage::MessageScanStart and MessageScanNextChar. False = it's over.</summary>
        static bool Show(Words w, double at)
        {
            var (t, full) = (w.Title, w.Title.Text.Length);
            var byLetter = t.Effect == 2 && t.FadeIn > 0;
            var until = (byLetter ? t.FadeIn * full : t.FadeIn) + t.Hold;
            if (at > until + Math.Max(t.FadeOut, 0)) return false;
            var shown = at > until ? 1 - (float)((at - until) / Math.Max(t.FadeOut, 1e-3f)) : !byLetter && at < t.FadeIn ? (float)(at / t.FadeIn) : 1;
            if (t.Effect == 1 && at <= until && Random.Shared.Next(10) == 0) shown *= 0.6f;
            if (MathF.Abs(shown - w.Shown) > 0.01f || shown is 0 or 1 && shown != w.Shown)
            {
                w.Shown = shown;
                w.Renderer.Color.Value = new colorX(t.Color[0], t.Color[1], t.Color[2], shown, ColorProfile.sRGB);
            }
            // Letters still to come are there but can't be seen, so that the line doesn't wander.
            var written = byLetter ? (int)Math.Clamp(at / t.FadeIn, 0, full) : full;
            var old = byLetter ? (int)Math.Clamp((at - t.Fx) / t.FadeIn, 0, written) : full;
            var state = written * 10000 + old;
            if (state == w.Written) return true;
            w.Written = state;
            static string Plain(string s) => s.Replace('<', '‹').Replace('>', '›');
            static int Part(float v) => Math.Clamp((int)MathF.Round(v * 255), 0, 255);
            w.Renderer.Text.Value = old == full ? Plain(t.Text)
                : $"{Plain(t.Text[..old])}<color=#{Part(t.Color2[0]):x2}{Part(t.Color2[1]):x2}{Part(t.Color2[2]):x2}ff>{Plain(t.Text[old..written])}</color><color=#00000000>{Plain(t.Text[written..])}</color>";
            return true;
        }

        public void Update()
        {
            var now = clock.Elapsed.TotalSeconds;
            if (failed || views.Count == 0 || now - updated < Often) return;
            updated = now;
            try
            {
                foreach (var (id, v) in views.ToList())
                {
                    if (v.Slot.IsRemoved || world.AllUsers.All(u => u.AllocationID != id)) { if (!v.Slot.IsRemoved) v.Slot.Destroy(); views.Remove(id); continue; }
                    if (v.Fade is not null) Show(v, now);
                    if (v.Picture >= 0) Roll(v, now);
                    foreach (var (channel, w) in v.Texts.ToList())
                    {
                        if (!w.Renderer.IsRemoved && Show(w, now - w.Since)) continue;
                        if (!w.Renderer.IsRemoved) w.Renderer.Slot.Destroy();
                        v.Texts.Remove(channel);
                    }
                }
            }
            catch (Exception e) { Fail(e); }
        }
    }
}
