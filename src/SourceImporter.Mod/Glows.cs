using Elements.Assets;
using Elements.Core;
using FrooxEngine;
using Renderite.Shared;

namespace SourceImporter.Mod;

/// <summary>SourceGltf.Glow as JSON: light sprites that go on and off together. Points and sizes are in Source units, colours sRGB.</summary>
sealed record Glow(string Node, int Lead, bool On, bool Additive, float[] Points, float[] Sizes, float[] Colors);

/// <summary>
/// Light sprites: one PointMesh per group, and a stock UnlitMaterial that draws each point as a square facing whoever looks. Nothing runs per glow, and guests see them
/// without the mod.
/// </summary>
static class Glows
{
    /// <summary>Makes the glows; call it before anything on the map moves. Returns what to switch, by the entity that leads each group.</summary>
    public static Dictionary<int, List<MeshRenderer>> Setup(Slot map, string name, Glow[] glows)
    {
        var found = new Dictionary<int, List<MeshRenderer>>();
        if (glows.Length == 0) return found;
        var nodes = map.GetAllChildren().Where(s => s.Name?.StartsWith("source glow ", StringComparison.Ordinal) == true).GroupBy(s => s.Name!).ToDictionary(g => g.Key, g => g.First());
        var (points, missing) = (0, 0);
        var ready = new Dictionary<IWorldElement, UnlitMaterial>();
        foreach (var g in glows)
        {
            // The importer may put the mesh on a slot of its own below the node.
            if (!nodes.TryGetValue(g.Node, out var node) || node.GetComponentsInChildren<MeshRenderer>().FirstOrDefault() is not { } renderer || renderer.Materials.Count == 0 || renderer.Materials[0] is not { } imported) { missing++; continue; }
            if (!ready.TryGetValue(imported, out var material))
            {
                // Without baked light everything comes with PBS materials.
                material = imported as UnlitMaterial ?? node.AttachComponent<UnlitMaterial>();
                if (imported is PBS_Material pbs) material.Texture.Target = pbs.AlbedoTexture.Target;
                material.TintColor.Value = colorX.White;
                material.BlendMode.Value = g.Additive ? BlendMode.Additive : BlendMode.Alpha;
                material.Sidedness.Value = Sidedness.Double;
                material.ZWrite.Value = ZWrite.Off;
                material.UseVertexColors.Value = true;
                material.VertexColorInterpolationSpace.Value = ColorProfile.Linear;
                material.UseBillboardGeometry.Value = true;
                material.UsePerBillboardScale.Value = true;
                material.BillboardSize.Value = float2.One; // meters; each point has its own size on top
                // The engine draws them over everything. Here they come forward a little, about 2% of the way to the viewer, so that the lamp they sit in doesn't cut them.
                (material.OffsetFactor.Value, material.OffsetUnits.Value) = (0, -150000);
                ready[imported] = material;
            }
            var count = g.Points.Length / 3;
            var (at, size, tint) = (new float3[count], new float2[count], new color[count]);
            for (var i = 0; i < count; i++)
            {
                if (MapLogicRunner.Place(map, g.Points[(i * 3)..(i * 3 + 3)]) is not { } p) { missing++; count = 0; break; }
                at[i] = renderer.Slot.GlobalPointToLocal(p);
                size[i] = new float2(g.Sizes[i * 2], g.Sizes[i * 2 + 1]) * MapLogicRunner.MetersPerUnit;
                tint[i] = new color(g.Colors[i * 3], g.Colors[i * 3 + 1], g.Colors[i * 3 + 2]);
            }
            if (count == 0) continue;
            var mesh = renderer.Slot.AttachComponent<PointMesh>();
            mesh.ColorsProfile.Value = ColorProfile.sRGB;
            mesh.Points.Append(at);
            mesh.Sizes.Append(size);
            mesh.Colors.Append(tint);
            renderer.Mesh.Target = mesh;
            renderer.Materials[0] = material;
            renderer.ShadowCastMode.Value = ShadowCastMode.Off;
            renderer.Enabled = g.On;
            if (found.TryGetValue(g.Lead, out var list)) list.Add(renderer); else found[g.Lead] = [renderer];
            points += count;
        }
        if (missing > 0) Plugin.Log.LogWarning($"{name}: CHECK: {missing} of {glows.Length} glow groups couldn't be made (the importer dropped their nodes)");
        Plugin.Log.LogInfo($"{name}: {points} glows in {glows.Length - missing} groups, {ready.Count} materials");
        return found;
    }

    /// <summary>Changes the colour or size of a group; both count from what the map gave it.</summary>
    public static void Tint(Dictionary<int, List<MeshRenderer>> glows, Glow[] all, int lead, float[]? colour, float size)
    {
        if (!glows.TryGetValue(lead, out var renderers)) return;
        foreach (var (renderer, g) in renderers.Zip(all.Where(g => g.Lead == lead)))
        {
            if (renderer.IsRemoved || renderer.Mesh.Target is not PointMesh mesh || mesh.Points.Count * 3 != g.Points.Length) continue;
            var (tints, sizes) = (new color[mesh.Points.Count], new float2[mesh.Points.Count]);
            for (var i = 0; i < tints.Length; i++)
            {
                float r = g.Colors[i * 3], gr = g.Colors[i * 3 + 1], b = g.Colors[i * 3 + 2], bright = MathF.Max(r, MathF.Max(gr, b));
                tints[i] = colour is null ? new color(r, gr, b) : new color(colour[0] * bright, colour[1] * bright, colour[2] * bright);
                sizes[i] = new float2(g.Sizes[i * 2], g.Sizes[i * 2 + 1]) * MapLogicRunner.MetersPerUnit * size;
            }
            mesh.Colors.Clear();
            mesh.Colors.Append(tints);
            mesh.Sizes.Clear();
            mesh.Sizes.Append(sizes);
        }
    }

    public static void Switch(Dictionary<int, List<MeshRenderer>> glows, int[]? which, bool on)
    {
        foreach (var e in which ?? [])
            if (glows.TryGetValue(e, out var renderers))
                foreach (var r in renderers) if (!r.IsRemoved && r.Enabled != on) r.Enabled = on;
    }
}
