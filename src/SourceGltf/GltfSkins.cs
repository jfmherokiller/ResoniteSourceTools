using System.Numerics;
using SourceEntities;
using SourceFormats.Models;
using SourceFs;

namespace SourceGltf;

// Props that change their skin while the map runs (GltfExportOptions.EntitySkins). A skin swaps some of a model's materials. What stays the same is exported as ever; the parts
// that change are there once for each look, and whoever runs the logic shows one of them.
public sealed partial class GltfExporter
{
    /// <summary>Followed by the skins that look like this: "source skin 2 5".</summary>
    public const string SkinNode = "source skin ";
    const int MostSkins = 72, MostSkinTriangles = 40_000; // of one entity

    readonly HashSet<int> skinned = [];
    /// <summary>Entities with <see cref="SkinNode"/> nodes.</summary>
    public IReadOnlyCollection<int> Skinned => skinned;

    sealed record Looks(HashSet<int> Changing, List<(string Skins, IReadOnlyList<string> Materials, int First)> Each);

    /// <summary>From here on a skin's number stands for a frame too: this times (skin + 1), plus the frame.</summary>
    const int Framed = 1000;
    /// <summary>And a frame from here on for a film that plays by itself.</summary>
    const int FirstRun = 500;

    static string Bare(string material) => SourcePath.Normalize(material.EndsWith(".vmt", StringComparison.OrdinalIgnoreCase) ? material[..^4] : material);
    string At(string material, int frame, IReadOnlyList<(int First, int Last, float Rate)> runs) => frame < FirstRun ? materials.AtFrame(material, frame) : frame - FirstRun < runs.Count ? materials.Film(material, runs[frame - FirstRun]) : material;

    readonly Dictionary<SourceModel, (string Material, IReadOnlyList<(int First, int Last, float Rate)> Runs)> framed = new(ReferenceEqualityComparer.Instance);

    IReadOnlyList<string> MaterialsOf(SourceModel model, int skin) => skin < Framed || !framed.TryGetValue(model, out var playing) ? model.ResolveMaterials(fs, skin)
        : [.. model.ResolveMaterials(fs, skin / Framed - 1).Select(m => SourcePath.Normalize(m).Equals(playing.Material, StringComparison.OrdinalIgnoreCase) ? At(m, skin % Framed, playing.Runs) : m)];

    /// <summary>Null = there's only one look.</summary>
    Looks? LooksOf(Entity e, SourceModel model, IEnumerable<ModelGeometry> geometry, int skin)
    {
        if (!options.EntityNodes) return null;
        var wanted = options.EntitySkins?.Invoke(e) is { Count: > 1 } its ? its.Append(skin) : null;
        if (wanted is null && options.EntityFrames?.Invoke(e) is var (material, frames, runs))
        {
            framed[model] = (Bare(material), runs);
            wanted = frames.Concat(Enumerable.Range(FirstRun, runs.Count)).Select(f => Framed * (skin + 1) + f);
        }
        if (wanted is null) return null;
        var used = geometry.SelectMany(g => g.Meshes).Where(m => m.Material >= 0).ToList();
        var each = new List<(List<int> Skins, IReadOnlyList<string> Materials)>();
        foreach (var s in wanted.Distinct().Take(MostSkins))
        {
            var mats = MaterialsOf(model, s);
            if (each.Find(l => l.Materials.SequenceEqual(mats, StringComparer.OrdinalIgnoreCase)) is { Skins: { } same }) same.Add(s); else each.Add(([s], mats));
        }
        if (each.Count < 2) return null;
        var changing = used.Select(m => m.Material).Where(m => each.Select(l => m < l.Materials.Count ? l.Materials[m] : "").Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any()).ToHashSet();
        if (changing.Count == 0) return null;
        if (used.Where(m => changing.Contains(m.Material)).Sum(m => (long)m.Indices.Length / 3) * each.Count > MostSkinTriangles)
        {
            Gaps.Add("skins too heavy", model.Mdl.Name.ToLowerInvariant(), $"{each.Count} looks");
            return null;
        }
        return new(changing, [.. each.Select(l => (string.Join(' ', l.Skins.Order()), l.Materials, l.Skins[0]))]);
    }

    /// <summary>False = it has one look and is exported like any other.</summary>
    bool AddSkinnedProp(Entity e, string mdl, int skin, PropLight? light, Vector3 origin, Vector3 angles, Vector3 scale)
    {
        if (Prop(mdl, true, DefaultAnim(e)) is not { } prop || LooksOf(e, prop.Model, prop.Geometry, skin) is not { } looks) return false;
        int? moves = options.Physics && IsLoose(e) ? e.Index : null;
        MeshParts? Mesh(int s, string name, Func<int, bool> takes) => PropMesh(mdl, s, true, light, origin, angles, scale, null, DefaultAnim(e), RenderColor(e), moves, (name, takes));
        var node = EntityNode(e);
        Mesh(skin, "same", m => !looks.Changing.Contains(m))?.AddTo(scene, node);
        foreach (var (skins, _, first) in looks.Each) Mesh(first, "changing", looks.Changing.Contains)?.AddTo(scene, node.CreateNode(SkinNode + skins));
        skinned.Add(e.Index);
        return true;
    }
}
