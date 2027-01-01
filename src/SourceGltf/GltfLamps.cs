using System.Numerics;
using SharpGLTF.Geometry;
using SharpGLTF.Geometry.VertexTypes;
using SharpGLTF.Materials;
using SharpGLTF.Scenes;
using SourceEntities;
using SourceFormats;

namespace SourceGltf;

/// <summary>
/// Lamps that maps switch. vrad keeps the light of named lamps apart from the rest (light styles from 32 on), so the map is baked without them, and what each group of lamps adds is
/// a second, additive copy of the surfaces it reaches, under nodes named <see cref="LampNode"/> + style. The host shows a copy while its lamps are on.
/// </summary>
public sealed partial class GltfExporter
{
    public const string LampNode = "source lightstyle ";
    /// <summary>Light on a prop below this can't be seen.</summary>
    const float LeastLamp = 0.004f;

    /// <summary>The light styles of the last map that something on it switches.</summary>
    public IReadOnlyList<int> Lamps { get; private set; } = [];

    static readonly string[] LampInputs = ["TurnOn", "TurnOff", "Toggle", "SetPattern", "FadeToPattern"];

    static int[] FindLamps(EntityLump lump)
    {
        var lamps = lump.Entities.Where(e => e.ClassName.StartsWith("light", StringComparison.OrdinalIgnoreCase) && e.TargetName is { Length: > 0 })
            .Select(e => (Name: e.TargetName!, Style: int.TryParse(e.Get("style"), out var s) ? s : 0)).Where(l => l.Style is >= 32 and < 255).ToList();
        if (lamps.Count == 0) return [];
        var targets = lump.Entities.SelectMany(e => e.Outputs).Where(o => LampInputs.Contains(o.Input, StringComparer.OrdinalIgnoreCase)).Select(o => o.Target).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return [.. lamps.Where(l => targets.Exists(t => EntityTarget.NamesMatch(t, l.Name))).Select(l => l.Style).Distinct().Order()];
    }

    /// <summary>What the lamps add to the world.</summary>
    void AddWorldLamps(BspGeometry g, string mapName, MapLighting light, BspDisplacements? disps, SkyRoom? sky, HashSet<int> without, NodeBuilder parent)
    {
        foreach (var style in Lamps.Where(s => s < ProjectedStyles))
            foreach (var (cell, mesh) in WorldMeshes(g, $"{mapName}_lamps_{style}", light.Only(style), disps, sky, [], without))
                if (cell != SkyCell) { mesh.AddTo(scene, parent.CreateNode($"{LampNode}{style}")); meshes++; instances++; }
    }

    void AddBrushLamps(BspGeometry g, int model, string name, MapLighting light, Vector4? tint, HashSet<int> without, NodeBuilder node)
    {
        foreach (var style in Lamps.Where(s => s < ProjectedStyles))
            if (MapMesh(g, model, $"{name}_lamps_{style}", light.Only(style), tint, without) is { } mesh) { mesh.AddTo(scene, node.CreateNode($"{LampNode}{style}")); meshes++; instances++; }
    }

    /// <summary>While set, props are built as the light of a lamp on them.</summary>
    bool lampLook;

    MaterialBuilder? PropSurface(string material) => !lampLook ? materials.GetBaked(material) : materials.IsUnlit(material) ? null : materials.GetLamp(material);

    void AddPropLamps(PropLight props, PropModel prop, string mdl, int skin, Vector3 origin, Vector3 angles, Vector3 scale, Vector4? tint, NodeBuilder node)
    {
        foreach (var style in Lamps)
        {
            if (props.Lamp(origin + Rotate(angles, prop.Centre * scale), style, LeastLamp) is not { } shade) continue;
            lampLook = true;
            try
            {
                if (StaticMesh<VertexColor1Texture1>(prop.Model, prop.Geometry, mdl, skin, Matrix4x4.Identity, n => shade(Rotate(angles, n)), tint) is not { } mesh) continue;
                mesh.AddTo(scene, node.CreateNode($"{LampNode}{style}"));
                instances++;
            }
            finally { lampLook = false; }
        }
    }
}

public sealed partial class GltfMaterials
{
    readonly Dictionary<string, MaterialBuilder?> lampLit = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A material as what more light adds to it: the same picture, added on top. Null for what is see-through or shines by itself.</summary>
    internal MaterialBuilder? GetLamp(string name) => Cached(lampLit, name, n =>
    {
        if (GetBaked(n) is not { } lit || BlendNode(lit) is not (null or CutoutNode) || screens.Contains(lit)) return null;
        var mat = new MaterialBuilder(n + " (lamp)").WithUnlitShader();
        var channel = lit.GetChannel(KnownChannel.BaseColor);
        mat.WithBaseColor(channel is null ? Vector4.One : (Vector4)channel.Parameters[KnownProperty.RGBA]);
        if (channel?.Texture?.PrimaryImage is { } image) mat.WithChannelImage(KnownChannel.BaseColor, image);
        if (transforms.TryGetValue(lit, out var t)) transforms[mat] = t;
        if (lit.DoubleSided) mat.WithDoubleSide(true);
        additive.Add(mat);
        return mat.WithAlpha(AlphaMode.BLEND);
    });
}
