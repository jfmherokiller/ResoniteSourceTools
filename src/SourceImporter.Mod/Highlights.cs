using Elements.Assets;
using Elements.Core;
using FrooxEngine;
using Renderite.Shared;

namespace SourceImporter.Mod;

// As SourceGltf writes it.
sealed record MaterialHighlight(string Material, string? Mask, float Strength);

/// <summary>
/// What can be used lights up (SourceImport.MapLogic.Output.Highlights). INFRA's shaders multiply the surface by 1 + tint x scale x mask, so what lies in the dark stays dark; here a second
/// renderer on the same mesh adds the surface's own picture and light once more, that much weaker. It is there only while it shows. Stock components: guests see it too.
/// </summary>
sealed class Highlights(string name, MaterialHighlight[] highlights)
{
    readonly Dictionary<string, MaterialHighlight> looks = highlights.GroupBy(h => h.Material, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
    readonly Dictionary<Slot, List<(MeshRenderer Renderer, string[] Materials)>> parts = [];
    readonly Dictionary<Slot, List<MeshRenderer>> shown = [];
    readonly Dictionary<(string, UnlitMaterial, int), UnlitMaterial> made = [];
    readonly Dictionary<string, StaticTexture2D> masks = [];
    Dictionary<string, Uri> files = [];
    Slot? home;
    UnlitMaterial? nothing;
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
                for (var i = 0; i < materials.Length; i++)
                    copy.Materials.Add(looks.TryGetValue(materials[i], out var look) && i < renderer.Materials.Count && renderer.Materials[i] is UnlitMaterial under ? Material(look, under, level) : Nothing());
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

    UnlitMaterial Nothing()
    {
        if (nothing is not null) return nothing;
        nothing = Make();
        nothing.TintColor.Value = new colorX(0, 0, 0, 0);
        return nothing;
    }

    /// <summary>CINFRAUseHighlightProxy::OnBind in the game's client.dll: strength x (1 + sin(3.75 t)) / 2, tint {255 255 200}. Looked at, it stays at its brightest: the game draws an outline then.</summary>
    UnlitMaterial Material(MaterialHighlight look, UnlitMaterial under, int level)
    {
        const float Speed = 3.75f, Blue = 0.578f; // 200 of 255, linear
        if (made.TryGetValue((look.Material, under, level), out var material)) return material;
        material = Make();
        material.Texture.Target = under.Texture.Target;
        (material.TextureScale.Value, material.TextureOffset.Value) = (under.TextureScale.Value, under.TextureOffset.Value);
        material.UseVertexColors.Value = under.UseVertexColors.Value;
        material.VertexColorInterpolationSpace.Value = under.VertexColorInterpolationSpace.Value;
        material.Sidedness.Value = under.Sidedness.Value;
        if (look.Mask is { } file)
        {
            if (!masks.TryGetValue(file, out var mask) && files.TryGetValue(file, out var url))
            {
                masks[file] = mask = home!.AttachComponent<StaticTexture2D>();
                mask.URL.Value = url;
            }
            if (mask is not null) { material.MaskTexture.Target = mask; material.MaskMode.Value = MaskTextureMode.MultiplyAlpha; }
        }
        var c = under.TintColor.Value;
        float By(float srgb, float tint) => SourceDrop.Srgb(SourceDrop.Linear(srgb) * look.Strength * tint);
        var full = new colorX(By(c.r, 1), By(c.g, 1), By(c.b, Blue), c.a, ColorProfile.sRGB);
        if (level > 1) material.TintColor.Value = full;
        else
        {
            var blend = home!.AttachComponent<ValueGradientDriver<colorX>>();
            blend.Points.Clear();
            blend.AddPoint(0, new colorX(0, 0, 0, c.a, ColorProfile.sRGB));
            blend.AddPoint(1, full);
            blend.Target.Target = material.TintColor;
            var wave = home.AttachComponent<TimeSineDriver>();
            (wave.Speed.Value, wave.Min.Value, wave.Max.Value) = (Speed, 0, 1);
            wave.Target.Target = blend.Progress;
        }
        return made[(look.Material, under, level)] = material;
    }

    UnlitMaterial Make()
    {
        var m = home!.AttachComponent<UnlitMaterial>();
        m.BlendMode.Value = BlendMode.Additive;
        (m.OffsetFactor.Value, m.OffsetUnits.Value) = (-1, -1);
        return m;
    }
}
