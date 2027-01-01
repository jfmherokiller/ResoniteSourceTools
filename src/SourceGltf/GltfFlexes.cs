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
    /// <summary>The geometry with these sliders of the face pushed for good. A name that isn't a slider may be a flex itself.</summary>
    public static IReadOnlyList<ModelGeometry> Shape(IReadOnlyList<ModelGeometry> geometry, StudioModel mdl, IReadOnlyDictionary<string, float> sliders)
    {
        var rig = new FaceRig(mdl);
        var at = new float[rig.Sliders.Count];
        var rest = rig.Weights(at);
        foreach (var (name, weight) in sliders) if (rig.Slider(name) is >= 0 and var i) at[i] = weight;
        var pushed = rig.Weights(at);
        var weights = new Dictionary<FaceShape, float>();
        for (var i = 0; i < pushed.Length; i++)
        {
            var w = pushed[i] - rest[i];
            if (sliders.TryGetValue(rig.NameOf(i), out var direct) && rig.Slider(rig.NameOf(i)) < 0) w = direct;
            if (MathF.Abs(w) > 1e-3f) weights[rig.Shapes[i]] = w;
        }
        if (weights.Count == 0) return geometry;
        return [.. geometry.Select(g =>
        {
            StudioVertex[]? vertices = null;
            foreach (var sm in mdl.BodyParts[g.BodyPartIndex].Models[g.ModelIndex].Meshes)
                foreach (var f in sm.Flexes)
                {
                    var (one, two) = (weights.GetValueOrDefault(new(f.FlexDesc, f.Targets)), f.FlexPair != 0 ? weights.GetValueOrDefault(new(f.FlexPair, f.Targets)) : 0);
                    if (one == 0 && two == 0) continue;
                    vertices ??= [.. g.Vertices];
                    foreach (var v in f.Vertices)
                    {
                        var index = sm.VertexOffset + v.Index;
                        if (v.Index >= sm.VertexCount || index < 0 || index >= vertices.Length) continue;
                        var side = f.FlexPair != 0 ? v.Side / 255f : 0;
                        var w = one * (1 - side) + two * side;
                        vertices[index] = vertices[index] with { Position = vertices[index].Position + v.PositionDelta * w, Normal = vertices[index].Normal + v.NormalDelta * w };
                    }
                }
            if (vertices is null) return g;
            for (var i = 0; i < vertices.Length; i++) if (vertices[i].Normal.LengthSquared() > 1e-9f) vertices[i] = vertices[i] with { Normal = Vector3.Normalize(vertices[i].Normal) };
            return g with { Vertices = new(vertices) };
        })];
    }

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
