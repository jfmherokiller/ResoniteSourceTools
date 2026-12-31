using Elements.Assets;
using Elements.Core;
using FrooxEngine;
using Renderite.Shared;

namespace SourceImporter.Mod;

/// <summary>
/// People and loose things in the light of where they are (SourceImport.MapLogic.Shade). Imported materials are shared by everything that looks alike, so whatever changes gets its own copies,
/// the first time it does. Stock components: guests see it too.
/// </summary>
sealed class Shades(string name)
{
    readonly Dictionary<Slot, List<(UnlitMaterial Material, colorX First)>> own = [];
    int copies;

    public void Apply(Slot entity, float[] color)
    {
        if (entity.IsRemoved) return;
        if (!own.TryGetValue(entity, out var mine)) own[entity] = mine = Copy(entity);
        foreach (var (material, rest) in mine)
        {
            if (material.IsRemoved) continue;
            material.TintColor.Value = new colorX(Srgb(Linear(rest.r) * color[0]), Srgb(Linear(rest.g) * color[1]), Srgb(Linear(rest.b) * color[2]), rest.a, ColorProfile.sRGB);
        }
    }

    List<(UnlitMaterial, colorX)> Copy(Slot entity)
    {
        var made = new Dictionary<UnlitMaterial, UnlitMaterial>();
        var home = entity.AddSlot("source light");
        foreach (var renderer in Renderers(entity))
            for (var i = 0; i < renderer.Materials.Count; i++)
            {
                if (renderer.Materials[i] is not UnlitMaterial shared) continue;
                if (!made.TryGetValue(shared, out var copy)) made[shared] = copy = home.DuplicateComponent(shared);
                renderer.Materials[i] = copy;
            }
        copies += made.Count;
        if (own.Count == 0) Plugin.Log.LogInfo($"{name}: first change of light, on {entity.Name}: {made.Count} materials");
        return [.. made.Values.Select(m => (m, Rest(m.TintColor.Value)))];

        // SourceDrop.SetupMaterials leaves sRGB values above 1; those aren't converted, in case that cuts them off.
        static colorX Rest(colorX c) => c.profile == ColorProfile.sRGB ? c : c.ToProfile(ColorProfile.sRGB) is var v ? new colorX(v.r, v.g, v.b, v.a, ColorProfile.sRGB) : c;
    }

    /// <summary>Its own, not those of other entities that hang on it, or its glow.</summary>
    static IEnumerable<MeshRenderer> Renderers(Slot slot)
    {
        foreach (var r in slot.GetComponents<MeshRenderer>()) yield return r;
        foreach (var child in slot.Children)
        {
            if (child.Name is { } n && (n.StartsWith("source glow ", StringComparison.Ordinal) || n.LastIndexOf('#') is var at && at >= 0 && at + 1 < n.Length && n.AsSpan(at + 1).IndexOfAnyExceptInRange('0', '9') < 0)) continue;
            foreach (var r in Renderers(child)) yield return r;
        }
    }

    // Neither curve is cut off at 1.
    static float Srgb(float c) => c <= 0.0031308f ? c * 12.92f : 1.055f * MathF.Pow(c, 1 / 2.4f) - 0.055f;
    static float Linear(float c) => c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
}
