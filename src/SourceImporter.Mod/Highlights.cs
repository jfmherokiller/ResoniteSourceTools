using Elements.Assets;
using Elements.Core;
using FrooxEngine;
using Renderite.Shared;

namespace SourceImporter.Mod;

// As SourceGltf writes it.
sealed record MaterialHighlight(string Material, string? Mask, float Strength);

/// <summary>
/// What can be used lights up (SourceImport.MapLogic.Output.Highlights): a second renderer on the same mesh with a stock FresnelMaterial that only adds light, brighter at the edges. It is
/// there only while it shows. Stock components: guests see it too.
/// </summary>
sealed class Highlights(string name, MaterialHighlight[] highlights)
{
    readonly Dictionary<string, MaterialHighlight> looks = highlights.GroupBy(h => h.Material, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
    readonly Dictionary<Slot, List<(MeshRenderer Renderer, string[] Materials)>> parts = [];
    readonly Dictionary<Slot, List<MeshRenderer>> shown = [];
    readonly Dictionary<(string, int), FresnelMaterial> made = [];
    readonly Dictionary<string, StaticTexture2D> masks = [];
    Dictionary<string, Uri> files = [];
    Slot? home;
    FresnelMaterial? nothing;
    bool told;

    /// <param name="materials">Names of all its parts, in order.</param>
    public void Add(MeshRenderer renderer, string[] materials)
    {
        if (!Array.Exists(materials, looks.ContainsKey)) return;
        if (!parts.TryGetValue(renderer.Slot, out var list)) parts[renderer.Slot] = list = [];
        list.Add((renderer, materials));
    }

    public async Task Setup(Slot map, string folder)
    {
        if (parts.Count == 0) return;
        home = map.AddSlot("source highlights");
        try
        {
            var found = new Dictionary<string, Uri>();
            foreach (var f in looks.Values.Select(l => l.Mask).OfType<string>().Distinct())
                if (await map.Engine.LocalDB.ImportLocalAssetAsync(Path.Combine(folder, f), FrooxEngine.Store.LocalDB.ImportLocation.Copy) is { } url) found[f] = url;
            await default(ToWorld);
            files = found;
        }
        catch (Exception e)
        {
            await default(ToWorld);
            Plugin.Log.LogWarning($"{name}: CHECK: masks of highlights are missing, so whole things light up: {e.Message}");
        }
        Plugin.Log.LogInfo($"{name}: {looks.Count} materials light up when something can be used, on {parts.Values.Sum(p => p.Count)} meshes, {files.Count} masks");
    }

    /// <param name="level">0 off, 1 someone is near, 2 someone looks at it.</param>
    public void Show(Slot entity, int level)
    {
        if (shown.Remove(entity, out var old)) foreach (var r in old) if (!r.IsRemoved) r.Destroy();
        if (level <= 0 || home is null || home.IsRemoved || entity.IsRemoved) return;
        var now = new List<MeshRenderer>();
        foreach (var slot in Own(entity))
            foreach (var (renderer, materials) in parts.GetValueOrDefault(slot) ?? [])
            {
                if (renderer.IsRemoved || !renderer.Enabled) continue;
                var copy = slot.DuplicateComponent(renderer); // keeps the bones of what has some
                copy.Materials.Clear();
                foreach (var m in materials) copy.Materials.Add(looks.TryGetValue(m, out var look) ? Material(look, level) : Nothing());
                now.Add(copy);
            }
        if (now.Count == 0) return;
        shown[entity] = now;
        if (told) return;
        told = true;
        Plugin.Log.LogInfo($"{name}: first highlight, on {entity.Name}");
    }

    /// <summary>Its slots without those of other entities that hang on it.</summary>
    static IEnumerable<Slot> Own(Slot slot)
    {
        yield return slot;
        foreach (var child in slot.Children.ToList())
            if (child.Name is not { } n || n.LastIndexOf('#') is not (> 0 and var at) || !int.TryParse(n.AsSpan(at + 1), out _))
                foreach (var s in Own(child)) yield return s;
    }

    FresnelMaterial Nothing() => nothing ??= Make(0, 0, null);

    FresnelMaterial Material(MaterialHighlight look, int level)
    {
        if (made.TryGetValue((look.Material, level), out var material)) return material;
        // By eye. Strengths go from 0.35 for doors and paper to 10 for dark batteries: the brighter the surface, the less it needs.
        var by = Math.Clamp(1 + 0.5f * MathF.Log10(MathF.Max(look.Strength, 1e-3f)), 0.5f, 1.5f);
        StaticTexture2D? mask = null;
        if (look.Mask is { } file && !masks.TryGetValue(file, out mask) && files.TryGetValue(file, out var url))
        {
            masks[file] = mask = home!.AttachComponent<StaticTexture2D>();
            mask.URL.Value = url;
        }
        return made[(look.Material, level)] = level == 1 ? Make(0.03f * by, 0.15f * by, mask) : Make(0.1f * by, 0.6f * by, mask);
    }

    FresnelMaterial Make(float facing, float edge, StaticTexture2D? mask)
    {
        var m = home!.AttachComponent<FresnelMaterial>();
        m.BlendMode.Value = BlendMode.Additive;
        m.NearColor.Value = new colorX(facing, facing, facing, 1, ColorProfile.Linear);
        m.FarColor.Value = new colorX(edge, edge, edge, 1, ColorProfile.Linear);
        m.Exponent.Value = 2;
        (m.OffsetFactor.Value, m.OffsetUnits.Value) = (-1, -1);
        if (mask is not null) { m.NearTexture.Target = mask; m.FarTexture.Target = mask; }
        return m;
    }
}
