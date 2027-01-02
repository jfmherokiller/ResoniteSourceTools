using Elements.Assets;
using Elements.Core;
using FrooxEngine;
using Renderite.Shared;

namespace SourceImporter.Mod;

static partial class MapLogicRunner
{
    sealed record Sign(int E, string? Text, float Across, float Tall, int Alignment, float[] Color);

    /// <summary>Texts that stand in the map (SourceImport.MapLogic.Sign), with Resonite's own TextRenderer, so guests see them too.</summary>
    sealed class Signs(Slot map, string name, Dictionary<int, Rest> slots)
    {
        readonly Axes? axes = Axes.Local(map);
        readonly Dictionary<int, TextRenderer> made = [];

        public void Apply(Sign[]? signs)
        {
            foreach (var s in signs ?? [])
                try { Write(s); }
                catch (Exception e) { Plugin.Log.LogWarning($"{name}: CHECK: the text of #{s.E} couldn't be shown: {e.Message}"); }
        }

        void Write(Sign s)
        {
            if (made.Remove(s.E, out var old) && !old.IsRemoved) old.Slot.Destroy();
            if (s.Text is not { } words) return;
            if (axes is null || !slots.TryGetValue(s.E, out var on) || on.Slot.IsRemoved) { Plugin.Log.LogWarning($"{name}: CHECK: #{s.E} has no slot for its text"); return; }
            const float Letter = 0.5f, ToEm = 10 / Overlays.LineHeight; // a letter's width against a line's height
            var perLine = Math.Max(1, s.Across / (s.Tall * Letter));
            var lines = words.Split('\n').Sum(l => Math.Max(1, MathF.Ceiling(l.Length / perLine)));
            var high = lines * s.Tall;
            var row = Math.Clamp(s.Alignment, 0, 8) / 3;
            var middle = row switch { 0 => s.Across - high / 2, 1 => s.Across / 2, _ => high / 2 };
            var slot = on.Slot.AddSlot("text");
            slot.LocalPosition = axes.Vector([0, s.Across / 2, middle]);
            slot.LocalRotation = floatQ.LookRotation(axes.Vector([-1, 0, 0]).Normalized, axes.Vector([0, 0, 1]).Normalized);
            var text = made[s.E] = slot.AttachComponent<TextRenderer>();
            text.Font.Target = map.World.GetDefaultFont();
            text.ParseRichText.Value = false;
            text.Bounded.Value = true;
            text.BoundsSize.Value = new float2(s.Across, high) * MetersPerUnit;
            text.Size.Value = s.Tall * MetersPerUnit * ToEm;
            text.VerticalAutoSize.Value = true; // Resonite's letters may be wider than the game's: then they shrink
            text.HorizontalAlign.Value = (Math.Clamp(s.Alignment, 0, 8) % 3) switch { 0 => TextHorizontalAlignment.Left, 1 => TextHorizontalAlignment.Center, _ => TextHorizontalAlignment.Right };
            text.VerticalAlign.Value = row switch { 0 => TextVerticalAlignment.Top, 1 => TextVerticalAlignment.Middle, _ => TextVerticalAlignment.Bottom };
            text.Color.Value = new colorX(s.Color[0], s.Color[1], s.Color[2], s.Color[3], ColorProfile.sRGB);
            text.Text.Value = words;
            Plugin.Log.LogInfo($"{name}: text on #{s.E}, {s.Across * MetersPerUnit:0.00} m wide, {lines} lines of {s.Tall * MetersPerUnit:0.000} m: {(words.Length > 60 ? words[..60] + "..." : words).Replace('\n', ' ')}");
        }
    }
}
