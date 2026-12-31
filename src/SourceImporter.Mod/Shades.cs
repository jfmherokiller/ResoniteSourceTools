using Elements.Assets;
using Elements.Core;
using FrooxEngine;
using Renderite.Shared;

namespace SourceImporter.Mod;

/// <summary>
/// How bright things are shown: the whole map (SourceImport.MapLogic.Output.Exposure), and people and loose things by the light of where they are (Shade). Imported materials are shared by
/// everything that looks alike, so whatever changes on its own gets its own copies, the first time it does. Stock components: guests see it too.
/// </summary>
sealed class Shades
{
    sealed class Look { public required colorX Baked; public float[] Light = [1, 1, 1]; }

    readonly string name;
    readonly Dictionary<UnlitMaterial, Look> all = [];
    readonly Dictionary<Slot, List<UnlitMaterial>> own = [];
    float exposure = 1;

    /// <param name="materials">What carries the map's baked light, as imported.</param>
    public Shades(string name, IEnumerable<UnlitMaterial> materials)
    {
        this.name = name;
        foreach (var m in materials) all.TryAdd(m, new() { Baked = Srgb(Motions.Tint(m)) });
    }

    public void Expose(float by)
    {
        Plugin.Log.LogInfo($"{name}: shown {by:0.##} times as bright as baked ({all.Count} materials)");
        exposure = by;
        foreach (var m in all.Keys) Write(m);
    }

    /// <summary>For something of our own that is to look like a part of the map.</summary>
    public void Add(UnlitMaterial material, colorX baked) { all[material] = new() { Baked = Srgb(baked) }; Write(material); }

    public void Apply(Slot entity, float[] light)
    {
        if (entity.IsRemoved) return;
        if (!own.TryGetValue(entity, out var mine)) own[entity] = mine = Copy(entity);
        foreach (var m in mine) { all[m].Light = light; Write(m); }
    }

    /// <summary>A copy of an entity brought its own materials along, already in the light of where the first one was.</summary>
    public void Follow(Slot from, Slot copy)
    {
        if (!own.TryGetValue(from, out var theirs)) return;
        var mine = copy.Children.Where(c => c.Name == "source light").SelectMany(c => c.GetComponents<UnlitMaterial>()).ToList();
        var home = theirs.FirstOrDefault(m => !m.IsRemoved)?.Slot.GetComponents<UnlitMaterial>().ToList();
        if (home is null || home.Count != mine.Count) return;
        for (var i = 0; i < mine.Count; i++) { all[mine[i]] = new() { Baked = all[home[i]].Baked }; Write(mine[i]); }
        own[copy] = mine;
    }

    void Write(UnlitMaterial m)
    {
        if (m.IsRemoved) return;
        var (c, l) = (all[m].Baked, all[m].Light);
        Motions.Tint(m, new colorX(Srgb(Linear(c.r) * l[0] * exposure), Srgb(Linear(c.g) * l[1] * exposure), Srgb(Linear(c.b) * l[2] * exposure), c.a, ColorProfile.sRGB));
    }

    List<UnlitMaterial> Copy(Slot entity)
    {
        var made = new Dictionary<UnlitMaterial, UnlitMaterial>();
        var home = entity.AddSlot("source light");
        foreach (var renderer in Renderers(entity))
            for (var i = 0; i < renderer.Materials.Count; i++)
            {
                if (renderer.Materials[i] is not UnlitMaterial shared) continue;
                if (!made.TryGetValue(shared, out var copy))
                {
                    made[shared] = copy = home.DuplicateComponent(shared);
                    all[copy] = new() { Baked = all.TryGetValue(shared, out var look) ? look.Baked : Srgb(Motions.Tint(shared)) };
                    Motions.Copy(shared, copy);
                }
                renderer.Materials[i] = copy;
            }
        if (own.Count == 0) Plugin.Log.LogInfo($"{name}: first change of light, on {entity.Name}: {made.Count} materials");
        return [.. made.Values];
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

    // SourceDrop.SetupMaterials leaves sRGB values above 1; those aren't converted, in case that cuts them off.
    static colorX Srgb(colorX c) => c.profile == ColorProfile.sRGB ? c : c.ToProfile(ColorProfile.sRGB) is var v ? new colorX(v.r, v.g, v.b, v.a, ColorProfile.sRGB) : c;
    // Neither curve is cut off at 1.
    static float Srgb(float c) => c <= 0.0031308f ? c * 12.92f : 1.055f * MathF.Pow(c, 1 / 2.4f) - 0.055f;
    static float Linear(float c) => c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
}
