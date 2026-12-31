using System.Numerics;
using SharpGLTF.Geometry;
using SharpGLTF.Geometry.VertexTypes;
using SharpGLTF.Materials;
using SourceFormats.Models;

namespace SourceGltf;

/// <summary>
/// MDL flexes (facial/shape vertex deltas) → named glTF morph targets. A target at weight 1 is the flex fully on.
/// studiorender r_studioflex.cpp: a flex with a pair blends desc → pair by each vertex's side byte (left/right), so it becomes two targets.
/// Wrinkle deltas aren't exported; <see cref="FaceRig"/> has the flex rules (controllers → flexes).
/// </summary>
static class GltfFlexes
{
    /// <summary>
    /// Adds the chosen bodygroups' flexes to <paramref name="mesh"/>, whose vertices were built by <paramref name="vertex"/> (vertex index within the
    /// geometry → position + normal). Returns the number of targets. With <paramref name="names"/> only those, and only at vertices <paramref name="has"/> says are in this mesh.
    /// </summary>
    public static int Add<TvM, TvS>(MeshBuilder<MaterialBuilder, VertexPositionNormal, TvM, TvS> mesh, StudioModel mdl, IEnumerable<ModelGeometry> geometry,
        Func<ModelGeometry, int, VertexPositionNormal> vertex, Func<Vector3, Vector3> positionDelta, Func<Vector3, Vector3> normalDelta, List<string> warnings, string what, IReadOnlySet<string>? names = null, Func<ModelGeometry, int, bool>? has = null)
        where TvM : struct, IVertexMaterial where TvS : struct, IVertexSkinning
    {
        var order = new List<FaceShape>();
        var deltas = new Dictionary<FaceShape, Dictionary<(ModelGeometry G, int Vertex), (Vector3 P, Vector3 N)>>();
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
                            var key = new FaceShape(desc, f.Targets);
                            if (names?.Contains(key.Name(mdl)) == false || has?.Invoke(g, index) == false) return;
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
            mesh.Extras = new System.Text.Json.Nodes.JsonObject { ["targetNames"] = new System.Text.Json.Nodes.JsonArray([.. order.Select(k => (System.Text.Json.Nodes.JsonNode)k.Name(mdl))]) };
        return order.Count;
    }
}
