using System.Numerics;
using SharpGLTF.Geometry;
using SharpGLTF.Geometry.VertexTypes;
using SharpGLTF.Materials;
using SourceFormats.Models;

namespace SourceGltf;

/// <summary>
/// MDL flexes (facial/shape vertex deltas) → named glTF morph targets. A target at weight 1 is the flex fully on.
/// studiorender r_studioflex.cpp: a flex with a pair blends desc → pair by each vertex's side byte (left/right), so it becomes two targets.
/// Wrinkle deltas and flex rules (controllers → flexes) aren't exported.
/// </summary>
static class GltfFlexes
{
    /// <summary>(descriptor, activation ramp): flexes sharing both add up in one target.</summary>
    readonly record struct Key(int Desc, Vector4 Targets);

    /// <summary>Weight ramp 0 → 1 → stays on: the flex's strength is the descriptor's weight. Others (eyelids) peak at another weight.</summary>
    static bool Standard(Vector4 t) => t.X == 0 && t.Y == 1 && t.Z >= 1;

    static string Name(StudioModel mdl, Key k)
    {
        var name = k.Desc >= 0 && k.Desc < mdl.FlexDescriptors.Count ? mdl.FlexDescriptors[k.Desc] : $"flex{k.Desc}";
        return Standard(k.Targets) ? name : FormattableString.Invariant($"{name} [{k.Targets.X} {k.Targets.Y} {k.Targets.Z} {k.Targets.W}]");
    }

    /// <summary>
    /// Adds the chosen bodygroups' flexes to <paramref name="mesh"/>, whose vertices were built by <paramref name="vertex"/> (vertex index within the
    /// geometry → position + normal). Returns the number of targets.
    /// </summary>
    public static int Add<TvM, TvS>(MeshBuilder<MaterialBuilder, VertexPositionNormal, TvM, TvS> mesh, StudioModel mdl, IEnumerable<ModelGeometry> geometry,
        Func<ModelGeometry, int, VertexPositionNormal> vertex, Func<Vector3, Vector3> positionDelta, Func<Vector3, Vector3> normalDelta, List<string> warnings, string what)
        where TvM : struct, IVertexMaterial where TvS : struct, IVertexSkinning
    {
        var order = new List<Key>();
        var deltas = new Dictionary<Key, Dictionary<(ModelGeometry G, int Vertex), (Vector3 P, Vector3 N)>>();
        var bad = 0;
        foreach (var g in geometry)
        {
            var model = mdl.BodyParts[g.BodyPartIndex].Models[g.ModelIndex];
            foreach (var sm in model.Meshes)
                foreach (var f in sm.Flexes)
                    foreach (var v in f.Vertices)
                    {
                        var index = sm.VertexOffset + v.Index;
                        if (v.Index >= sm.VertexCount || index < 0 || index >= g.Vertices.Count) { bad++; continue; }
                        var side = f.FlexPair != 0 ? v.Side / 255f : 0;
                        Accumulate(f.FlexDesc, 1 - side);
                        if (f.FlexPair != 0) Accumulate(f.FlexPair, side);

                        void Accumulate(int desc, float weight)
                        {
                            var key = new Key(desc, f.Targets);
                            if (!deltas.TryGetValue(key, out var d)) { deltas[key] = d = []; order.Add(key); }
                            if (weight == 0) return;
                            var old = d.GetValueOrDefault((g, index));
                            d[(g, index)] = (old.P + v.PositionDelta * weight, old.N + v.NormalDelta * weight);
                        }
                    }
        }
        if (bad > 0) warnings.Add($"{what}: {bad} flex vertices point outside their mesh, skipped");
        for (var i = 0; i < order.Count; i++)
        {
            var target = mesh.UseMorphTarget(i);
            foreach (var ((g, index), (p, n)) in deltas[order[i]])
                target.SetVertexDelta(vertex(g, index), new VertexGeometryDelta(positionDelta(p), normalDelta(n), Vector3.Zero));
        }
        if (order.Count > 0)
            // Loader convention for morph target names (glTF 2.0 spec, 3.7.2.2 implementation note).
            mesh.Extras = new System.Text.Json.Nodes.JsonObject { ["targetNames"] = new System.Text.Json.Nodes.JsonArray([.. order.Select(k => (System.Text.Json.Nodes.JsonNode)Name(mdl, k))]) };
        return order.Count;
    }
}
