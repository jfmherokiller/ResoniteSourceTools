using SharpGLTF.Geometry;
using SharpGLTF.Geometry.VertexTypes;
using SharpGLTF.Materials;
using SharpGLTF.Scenes;

namespace SourceGltf;

/// <summary>One drawn thing as up to four meshes by how it blends. Resonite's importer ignores glTF alpha modes, so the mod sets them by node name.</summary>
internal abstract class MeshParts
{
    public abstract IEnumerable<(string? Node, IMeshBuilder<MaterialBuilder> Mesh)> Meshes { get; }

    /// <summary>The opaque part on <paramref name="node"/> itself, the others on child nodes named after their blending.</summary>
    public void AddTo(SceneBuilder scene, NodeBuilder node)
    {
        foreach (var (name, mesh) in Meshes) scene.AddRigidMesh(mesh, name is null ? node : node.CreateNode(name));
    }
}

internal sealed class MeshParts<TM>(string name, GltfMaterials materials, bool split) : MeshParts where TM : struct, IVertexMaterial
{
    readonly SortedDictionary<string, MeshBuilder<VertexPositionNormal, TM, VertexEmpty>> parts = new(StringComparer.Ordinal);

    public PrimitiveBuilder<MaterialBuilder, VertexPositionNormal, TM, VertexEmpty> UsePrimitive(MaterialBuilder mat)
    {
        var node = split ? materials.BlendNode(mat) ?? "" : "";
        if (!parts.TryGetValue(node, out var mesh)) parts[node] = mesh = new(node.Length == 0 ? name : $"{name} {node}");
        return mesh.UsePrimitive(mat);
    }

    public override IEnumerable<(string? Node, IMeshBuilder<MaterialBuilder> Mesh)> Meshes =>
        parts.Select(p => (p.Key.Length == 0 ? null : p.Key, (IMeshBuilder<MaterialBuilder>)p.Value));
}
