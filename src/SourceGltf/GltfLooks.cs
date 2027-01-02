using System.Numerics;
using SharpGLTF.Scenes;
using SourceEntities;
using SourceFormats;
using SourceFs;

namespace SourceGltf;

// Brushes and overlays whose texture shows another of its pictures when the map says so (env_texturetoggle), and ropes that break. Like skins, each look is there on its own node.
public sealed partial class GltfExporter
{
    Func<string, string>? dress; // what the look that is being made shows instead of a material

    string Dress(string material) => dress?.Invoke(material) ?? material;

    readonly Dictionary<int, int> pictures = [];
    /// <summary>After how many pictures a brush or overlay that an env_texturetoggle counts on begins again.</summary>
    public IReadOnlyDictionary<int, int> Pictures => pictures;

    IReadOnlyCollection<int>? PicturesOf(Entity e) => options.EntityNodes && options.EntityLooks?.Invoke(e) is { Count: > 1 } looks ? looks : null;

    /// <summary>One node for every picture, under the entity's. False = nothing in it changes.</summary>
    bool AddLooks(Entity e, IReadOnlyCollection<int> looks, IEnumerable<string> shown, Func<MeshParts?> make, Matrix4x4? at = null)
    {
        var most = shown.Select(materials.Toggles).DefaultIfEmpty(0).Max();
        if (most < 2) return false;
        foreach (var same in looks.GroupBy(l => l % most))
        {
            dress = m => materials.Toggles(m) is > 1 and var count ? materials.AtFrame(m, same.Key % count) : m;
            try { if (make() is { } mesh) AddLook(e, $"{same.Key}", mesh, at); }
            finally { dress = null; }
        }
        pictures[e.Index] = most;
        return true;
    }

    void AddLook(Entity e, string numbers, MeshParts mesh, Matrix4x4? at)
    {
        var node = EntityNode(e).CreateNode(SkinNode + numbers);
        mesh.AddTo(scene, at is { } place ? Placed(node, "look", place) : node);
        meshes++; instances++;
        skinned.Add(e.Index);
    }

    bool AddBrushLooks(Entity e, BspGeometry g, int model, Func<MeshParts?> make)
    {
        var (looks, screen) = (PicturesOf(e), options.EntityNodes ? options.EntityFrames?.Invoke(e) : null);
        if (looks is null && screen is null) return false;
        var faces = Enumerable.Range(g.Models[model].FirstFace, g.Models[model].NumFaces).Where(f => f < g.Faces.Length && (uint)g.Faces[f].TexInfo < (uint)g.TexInfos.Length);
        string[] shown = [.. faces.Select(f => g.TexInfos[g.Faces[f].TexInfo].TexData).Where(t => (uint)t < (uint)g.TexDatas.Length).Distinct().Select(t => g.TexDatas[t].Name)];
        if (looks is not null && AddLooks(e, looks, shown, make)) return true;
        if (screen is not var (named, frames, runs)) return false;
        var material = Bare(named);
        bool Is(string m) => SourcePath.Normalize(m).Equals(material, StringComparison.OrdinalIgnoreCase);
        if (!shown.Any(m => Is(m) && materials.AtFrame(m, 0) != m)) return false;
        foreach (var look in frames.Concat(Enumerable.Range(FirstRun, runs.Count)))
        {
            dress = m => Is(m) ? At(m, look, runs) : m;
            try { if (make() is { } mesh) AddLook(e, $"{Framed + look}", mesh, null); }
            finally { dress = null; }
        }
        return true;
    }

    /// <summary>Overlays that an info_overlay_accessor makes an entity of.</summary>
    readonly List<(Entity E, DecalQuad Quad)> switched = [];

    Dictionary<int, Entity> Accessors(EntityLump? lump)
    {
        var found = new Dictionary<int, Entity>();
        switched.Clear();
        foreach (var e in lump?.Entities ?? [])
            if (e.ClassName.Equals("info_overlay_accessor", StringComparison.OrdinalIgnoreCase) && int.TryParse(e.Get("OverlayID"), out var id) && PicturesOf(e) is not null) found.TryAdd(id, e);
        return found;
    }

    void AddSwitchedOverlays(BspGeometry g, BspDisplacements? disps, MapLighting? light)
    {
        foreach (var (e, quad) in switched) AddLooks(e, PicturesOf(e)!, [quad.Material], () => DecalMesh(g, disps, light, $"overlay {e.Index}", [quad with { Material = Dress(quad.Material) }]), BackFrom(e));
    }

    /// <summary>From the map's own place into an entity's node.</summary>
    Matrix4x4? BackFrom(Entity e)
    {
        e.TryGetVector("origin", out var origin);
        e.TryGetVector("angles", out var angles);
        return Matrix4x4.Invert(Placement(origin, angles, Vector3.One), out var back) ? back : null;
    }
}
