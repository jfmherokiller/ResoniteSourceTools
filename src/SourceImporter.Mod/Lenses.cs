using Elements.Assets;
using Elements.Core;
using FrooxEngine;
using FrooxEngine.Store;
using Renderite.Shared;

namespace SourceImporter.Mod;

static partial class MapLogicRunner
{
    // Shapes of SourceImport.MapLogic's JSON.
    sealed record LensPart(string File, float Toward, bool Flat, float Wide, float High, float Lift, bool Turns, float[] Sizes, float[] Strengths, float[] Color);
    sealed record Lens(int Player, int E, float Strength, float[] At, float Scale, float[]? Color);

    /// <summary>
    /// env_lensflare: light in the lens, on a line from the lamp through the middle of the picture. It has to be laid out anew with every move of the head, which other users would get too late,
    /// so only whoever runs the mod has it: everything is on a slot that isn't sent to anyone.
    /// </summary>
    sealed class Lenses(Slot map, string name, World world, Axes axes, string folder, Dictionary<int, LensPart[]> lenses)
    {
        const int Most = 6, Queue = 4300; // the strongest at a time; under the fades
        const float Away = 10;  // meters to the sheet they lie on: far enough for both eyes of a headset
        const float Nearest = 1.5f; // from nearer than this they don't get any larger
        const float Quick = 8; // a second, for coming and going

        sealed class Shown { public required Lens Lens; public float Strength; public (Slot Slot, FresnelMaterial Material, LensPart Part)[]? Parts; }

        readonly Dictionary<int, Shown> shown = [];
        readonly Dictionary<string, StaticTexture2D?> textures = [];
        Slot? home;
        QuadMesh? sheet;
        bool failed, told;

        public void Apply(Lens[]? changes)
        {
            if (failed) return;
            foreach (var l in changes ?? [])
                if (l.Player == world.LocalUser.AllocationID && lenses.ContainsKey(l.E))
                {
                    if (shown.TryGetValue(l.E, out var s)) s.Lens = l; else if (l.Strength > 0) shown[l.E] = new() { Lens = l };
                }
        }

        public void Update(float dt)
        {
            if (failed || shown.Count == 0) return;
            try { Draw(Math.Clamp(dt, 0, 0.1f)); }
            catch (Exception e)
            {
                failed = true;
                if (home is { IsRemoved: false }) home.Destroy();
                Plugin.Log.LogWarning($"{name}: CHECK: no lens flares from now on: {e}");
            }
        }

        void Draw(float dt)
        {
            var (eyes, turn) = (world.LocalUserViewPosition, world.LocalUserViewRotation);
            float3 ahead = turn * float3.Forward, right = turn * float3.Right, up = turn * float3.Up;
            var unit = MetersPerUnit * map.GlobalScale.x;
            var few = shown.Values.OrderByDescending(s => s.Lens.Strength).Take(Most).ToHashSet();
            foreach (var (e, s) in shown.ToList())
            {
                var lamp = map.LocalPointToGlobal(axes.Point(s.Lens.At)) - eyes;
                var depth = MathX.Dot(lamp, ahead);
                // Behind them, or so far to the side that it can't be in the picture.
                var x = depth > 0.05f ? MathX.Dot(lamp, right) / depth : 9;
                var y = depth > 0.05f ? MathX.Dot(lamp, up) / depth : 9;
                var beside = MathF.Sqrt(x * x + y * y);
                var goal = few.Contains(s) ? s.Lens.Strength * Math.Clamp((1.6f - beside) / 0.4f, 0, 1) : 0;
                s.Strength += (goal - s.Strength) * Math.Min(1, Quick * dt);
                if (s.Strength < 0.01f)
                {
                    s.Strength = 0;
                    if (s.Parts is not null) { foreach (var p in s.Parts) if (!p.Slot.IsRemoved) p.Slot.Destroy(); s.Parts = null; }
                    if (s.Lens.Strength <= 0) shown.Remove(e);
                    if (goal <= 0) continue;
                }
                if (depth <= 0.05f) { foreach (var p in s.Parts ?? []) p.Slot.ActiveSelf = false; continue; }
                s.Parts ??= Make(lenses[e]);
                if (s.Parts is null) { s.Strength = 0; continue; } // pictures on their way
                var distance = MathF.Max(lamp.Magnitude, Nearest);
                foreach (var (slot, material, part) in s.Parts)
                {
                    var strength = s.Strength * Between(part.Strengths, beside);
                    if (slot.ActiveSelf != strength > 0.004f) slot.ActiveSelf = strength > 0.004f;
                    if (strength <= 0.004f) continue;
                    var size = Between(part.Sizes, beside) * s.Lens.Scale * unit / distance * Away;
                    var (px, py) = (x * (1 - part.Toward), part.Flat ? y : y * (1 - part.Toward));
                    slot.GlobalPosition = eyes + (ahead + right * px + up * py) * Away + up * (part.Lift * unit / distance * Away);
                    slot.GlobalRotation = part.Turns && beside > 0.01f ? turn * floatQ.AxisAngle(float3.Forward, MathF.Atan2(-y, -x) * 180 / MathF.PI) : turn;
                    slot.GlobalScale = new float3(MathF.Max(part.Wide * size, 0.001f), MathF.Max(part.High * size, 0.001f), 1);
                    var c = s.Lens.Color ?? part.Color;
                    // Light adds up in linear space.
                    var by = MathF.Pow(strength, 1 / 2.2f);
                    material.NearColor.Value = material.FarColor.Value = new colorX(c[0] * by, c[1] * by, c[2] * by, 1, ColorProfile.sRGB);
                }
            }
        }

        /// <summary>Straight at the light, about half way out, at the edge of the picture.</summary>
        static float Between(float[] v, float beside) => beside < 0.4f ? v[0] + (v[1] - v[0]) * (beside / 0.4f) : v[1] + (v[2] - v[1]) * Math.Min((beside - 0.4f) / 0.4f, 1);

        (Slot, FresnelMaterial, LensPart)[]? Make(LensPart[] parts)
        {
            if (home is null)
            {
                home = map.AddLocalSlot("source lens flares");
                sheet = home.AttachComponent<QuadMesh>();
                sheet.Size.Value = float2.One;
                sheet.DualSided.Value = false; // the material shows both sides; with two sheets everything would be added twice
            }
            var ready = true;
            foreach (var p in parts) ready &= Fetched(p.File);
            if (!ready) return null;
            if (!told) { told = true; Plugin.Log.LogInfo($"{name}: first lens flare, {parts.Length} parts, {lenses.Count} flares on the map"); }
            return [.. parts.Where(p => textures[p.File] is not null).Select(p =>
            {
                var slot = home.AddSlot("part");
                var m = slot.AttachComponent<FresnelMaterial>();
                m.BlendMode.Value = BlendMode.Additive;
                m.ZWrite.Value = ZWrite.Off;
                m.ZTest.Value = ZTest.Always;
                m.Sidedness.Value = Sidedness.Double;
                m.RenderQueue.Value = Queue;
                m.NearTexture.Target = m.FarTexture.Target = textures[p.File]!;
                var r = slot.AttachComponent<MeshRenderer>();
                r.Mesh.Target = sheet!;
                r.Materials.Add(m);
                r.ShadowCastMode.Value = ShadowCastMode.Off;
                return (slot, m, p);
            })];
        }

        readonly HashSet<string> fetching = [];

        /// <summary>False while a picture is being read; one that can't be read counts as there, as null.</summary>
        bool Fetched(string file)
        {
            if (textures.ContainsKey(file)) return true;
            if (!fetching.Add(file)) return false;
            map.StartGlobalTask(async () =>
            {
                StaticTexture2D? made = null;
                try
                {
                    await default(ToBackground);
                    var url = await map.Engine.LocalDB.ImportLocalAssetAsync(Path.Combine(folder, file), LocalDB.ImportLocation.Copy).ConfigureAwait(false);
                    await default(ToWorld);
                    if (home is not { IsRemoved: false } || url is null) return;
                    made = home.AttachComponent<StaticTexture2D>();
                    made.URL.Value = url;
                    made.WrapModeU.Value = made.WrapModeV.Value = TextureWrapMode.Clamp;
                }
                catch (Exception e) { Plugin.Log.LogWarning($"{name}: CHECK: a lens flare's picture couldn't be loaded: {e.Message}"); await default(ToWorld); }
                finally { textures[file] = made; }
            });
            return false;
        }
    }
}
