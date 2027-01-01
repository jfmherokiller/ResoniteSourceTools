using System.Globalization;
using System.Numerics;
using SharpGLTF.Geometry;
using SharpGLTF.Geometry.VertexTypes;
using SharpGLTF.Scenes;
using SourceEntities;
using SourceFormats;

namespace SourceGltf;

/// <summary>
/// env_projectedtexture: a lamp with a picture in front of it. Like <see cref="LampNode"/>'s lamps, what it adds is an additive copy of the surfaces it reaches, cut into small pieces, since
/// the map's own points are too far apart for a spot of light. Lights that are carried along aren't done.
/// </summary>
public sealed partial class GltfExporter
{
    /// <summary>Their "light style" is this plus the entity's number.</summary>
    public const int ProjectedStyles = WorldLight.OwnStyles;
    public IReadOnlyList<int> Projected { get; private set; } = [];

    const int MostPieces = 12000, MostLights = 40;
    const float LeastSpot = 0.004f;

    interface IBeam
    {
        /// <summary>Linear light on a surface that faces <paramref name="normal"/>.</summary>
        Vector3 On(Vector3 p, Vector3 normal);
        /// <summary>It may reach something within <paramref name="radius"/> of a place.</summary>
        bool Reaches(Vector3 p, float radius);
        /// <summary>It is on the side that a surface faces.</summary>
        bool Before(Vector3 point, Vector3 normal);
        /// <summary>Longest edge of the pieces that surfaces are cut into.</summary>
        float Side { get; }
    }

    sealed class Spot(Vector3 at, Vector3 ahead, Vector3 right, Vector3 up, float spread, float near, float far, Vector3 color, bool shadows, Func<Vector2, Vector3> picture, BspTree? tree) : IBeam
    {
        // So that the whole spot has some hundred points, and small lamps have sharp edges.
        public float Side { get; } = Math.Clamp(far / 16, 6, 28);
        public bool Before(Vector3 point, Vector3 normal) => Vector3.Dot(at - point, normal) > 0;
        public Vector3 At => at;
        public float Far => far;

        /// <summary>Linear light on a surface that faces <paramref name="normal"/>; null = the light's direction is all the same (for props, which are lit at one place).</summary>
        public Vector3 On(Vector3 p, Vector3 normal)
        {
            var way = p - at;
            var depth = Vector3.Dot(way, ahead);
            if (depth < near || depth > far) return Vector3.Zero;
            var facing = -Vector3.Dot(Vector3.Normalize(way), normal);
            if (facing <= 0) return Vector3.Zero;
            float x = Vector3.Dot(way, right) / (depth * spread), y = Vector3.Dot(way, up) / (depth * spread);
            if (MathF.Abs(x) >= 1 || MathF.Abs(y) >= 1) return Vector3.Zero;
            // FlashlightState_t of C_EnvProjectedTexture: 100 / distance, and gone between 60% and all of farz (common_flashlight_fxc.h).
            var length = way.Length();
            var light = color * picture(new(0.5f + x / 2, 0.5f - y / 2)) * (MathF.Min(1, 100 / length) * Math.Clamp((far - length) / (0.4f * far), 0, 1) * facing);
            if (light.X + light.Y + light.Z < LeastSpot) return Vector3.Zero;
            return shadows && tree is not null && tree.Trace(at, p + normal * 2) < 0.99f ? Vector3.Zero : light;
        }

        /// <summary>It may reach something within <paramref name="radius"/> of a place.</summary>
        public bool Reaches(Vector3 p, float radius)
        {
            var way = p - at;
            var depth = Vector3.Dot(way, ahead);
            if (depth < near - radius || way.Length() > far + radius) return false;
            var side = MathF.Max(depth, 0) * spread + radius * MathF.Sqrt(1 + spread * spread);
            return MathF.Abs(Vector3.Dot(way, right)) <= side && MathF.Abs(Vector3.Dot(way, up)) <= side;
        }
    }

    void AddProjected(EntityLump lump, BspGeometry g, MapLighting light, BspTree? tree, BspDisplacements? disps, StaticPropLump? statics, SkyRoom? sky, NodeBuilder root)
    {
        var styles = new List<int>();
        foreach (var e in lump.Entities)
        {
            if (!e.ClassName.Equals("env_projectedtexture", StringComparison.OrdinalIgnoreCase) || !e.TryGetVector("origin", out var at) || sky?.Contains(at) == true) continue;
            if (e.Get("parentname") is { Length: > 0 }) { Gaps.Add("projected light", "carried along by something else", $"{e}"); continue; }
            if (e.Get("lightworld") == "0" || styles.Count >= MostLights) continue;
            float Number(string key, float otherwise) => float.TryParse(e.Get(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && float.IsFinite(v) ? v : otherwise;
            e.TryGetVector("angles", out var angles);
            var words = (e.Get("lightcolor") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(w => float.TryParse(w, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 255).ToArray();
            var color = words is [var r, var gr, var b, ..] ? new Vector3(MapLighting.SrgbToLinear(r / 255), MapLighting.SrgbToLinear(gr / 255), MapLighting.SrgbToLinear(b / 255)) : Vector3.One;
            if (options.Recolored?.Invoke(e) == true) color = Vector3.One;
            color *= (words is [_, _, _, > 0 and var strong, ..] ? strong / 255 : 1) * Math.Clamp(Number("brightnessscale", 1), 0, 20);
            var spot = new Spot(at, Rotate(angles, Vector3.UnitX), Rotate(angles, -Vector3.UnitY), Rotate(angles, Vector3.UnitZ), MathF.Tan(Math.Clamp(Number("lightfov", 90), 1, 170) * MathF.PI / 360),
                MathF.Max(0.1f, Number("nearz", 4)), Math.Clamp(Number("farz", 750), 8, 3000), color, e.Get("enableshadows") == "1", materials.Picture(e.Get("texturename") ?? "effects/flashlight001"), tree);
            var style = ProjectedStyles + e.Index;
            if (Spotlight(spot, g, light, disps, $"spot {e.Index}") is { } mesh)
            {
                mesh.AddTo(scene, root.CreateNode($"{LampNode}{style}"));
                meshes++; instances++;
                styles.Add(style);
            }
            SpotProps(spot, light, lump, statics, style, root, styles);
        }
        Projected = [.. styles.Distinct()];
    }

    MeshParts<VertexColor1Texture1>? Spotlight(IBeam spot, BspGeometry g, MapLighting light, BspDisplacements? disps, string name, int model = 0)
    {
        var mesh = new MeshParts<VertexColor1Texture1>(name, materials, options.SplitTransparent);
        var side = spot.Side;
        var (pieces, count) = (0, 0);
        void Surface(Vector3 a, Vector3 b, Vector3 c, Vector3 normal, BspTexInfo ti, BspTexData td, SharpGLTF.Materials.MaterialBuilder mat, int depth)
        {
            var middle = (a + b + c) / 3;
            float ab = Vector3.Distance(a, b), bc = Vector3.Distance(b, c), ca = Vector3.Distance(c, a), longest = MathF.Max(ab, MathF.Max(bc, ca));
            if (pieces > MostPieces || !spot.Reaches(middle, longest)) return;
            if (longest > side && depth < 24)
            {
                // The longest edge in two keeps the pieces from getting thin.
                if (ab == longest) { var m = (a + b) / 2; Surface(a, m, c, normal, ti, td, mat, depth + 1); Surface(m, b, c, normal, ti, td, mat, depth + 1); }
                else if (bc == longest) { var m = (b + c) / 2; Surface(a, b, m, normal, ti, td, mat, depth + 1); Surface(a, m, c, normal, ti, td, mat, depth + 1); }
                else { var m = (c + a) / 2; Surface(a, b, m, normal, ti, td, mat, depth + 1); Surface(m, b, c, normal, ti, td, mat, depth + 1); }
                return;
            }
            pieces++;
            Vector3 la = spot.On(a, normal), lb = spot.On(b, normal), lc = spot.On(c, normal);
            if (la + lb + lc == Vector3.Zero) return;
            VertexBuilder<VertexPositionNormal, VertexColor1Texture1, VertexEmpty> At(Vector3 p, Vector3 l) =>
                V<VertexColor1Texture1>(Pos(p + normal * DecalLift), Dir(normal), materials.Uv(mat, TexCoord(ti, td, p)), light.Encode(l));
            mesh.UsePrimitive(mat).AddTriangle(At(a, la), At(c, lc), At(b, lb));
            count++;
        }

        var world = g.Models[model];
        for (var fi = world.FirstFace; fi < world.FirstFace + world.NumFaces && fi < g.Faces.Length; fi++)
        {
            var face = g.Faces[fi];
            if (!g.IsDrawn(face) || face.TexInfo < 0 || face.TexInfo >= g.TexInfos.Length || g.TexInfos[face.TexInfo] is var ti && (ti.TexData < 0 || ti.TexData >= g.TexDatas.Length)) continue;
            var normal = g.Planes[face.PlaneNum].Normal;
            var verts = g.FaceVertices(face);
            if (verts.Length < 3 || !spot.Before(g.Vertices[verts[0]], normal)) continue;
            var td = g.TexDatas[ti.TexData];
            var middle = verts.Aggregate(Vector3.Zero, (sum, v) => sum + g.Vertices[v]) / verts.Length;
            if (!spot.Reaches(middle, verts.Max(v => Vector3.Distance(middle, g.Vertices[v]))) || materials.GetLamp(td.Name) is not { } mat) continue;
            var tris = g.TriangulateFace(face);
            for (var i = 0; i + 2 < tris.Length; i += 3) Surface(g.Vertices[verts[tris[i]]], g.Vertices[verts[tris[i + 1]]], g.Vertices[verts[tris[i + 2]]], normal, ti, td, mat, 0);
        }
        for (var d = 0; model == 0 && disps is not null && d < disps.Infos.Length; d++)
        {
            DisplacementSurface s;
            try { s = disps.Tessellate(g, d); }
            catch (InvalidDataException) { continue; }
            var face = g.Faces[s.Info.MapFace];
            var middle = (s.Corners[0] + s.Corners[1] + s.Corners[2] + s.Corners[3]) / 4;
            if (face.TexInfo < 0 || face.TexInfo >= g.TexInfos.Length || !spot.Reaches(middle, s.Positions.Max(p => Vector3.Distance(p, middle)))) continue;
            var ti = g.TexInfos[face.TexInfo];
            if (ti.TexData < 0 || ti.TexData >= g.TexDatas.Length || materials.GetLamp(g.TexDatas[ti.TexData].Name) is not { } mat) continue;
            var td = g.TexDatas[ti.TexData];
            for (var i = 0; i + 2 < s.Indices.Length; i += 3)
            {
                int a = s.Indices[i], b = s.Indices[i + 1], c = s.Indices[i + 2];
                var n = SafeNormal(Vector3.Cross(s.Positions[c] - s.Positions[a], s.Positions[b] - s.Positions[a]));
                Vector3 la = spot.On(s.Positions[a], n), lb = spot.On(s.Positions[b], n), lc = spot.On(s.Positions[c], n);
                if (la + lb + lc == Vector3.Zero) continue;
                VertexBuilder<VertexPositionNormal, VertexColor1Texture1, VertexEmpty> At(int k, Vector3 l) =>
                    V<VertexColor1Texture1>(Pos(s.Positions[k] + n * DecalLift), Dir(n), materials.Uv(mat, TexCoord(ti, td, s.FlatPositions[k])), light.Encode(l));
                mesh.UsePrimitive(mat).AddTriangle(At(a, la), At(c, lc), At(b, lb));
                count++;
            }
        }
        if (pieces > MostPieces) warnings.Add($"{name}: reaches more than {MostPieces} pieces; the rest isn't lit");
        return count == 0 ? null : mesh;
    }

    /// <summary>Props get one light for all of them, like the engine's baked one.</summary>
    void SpotProps(Spot spot, MapLighting light, EntityLump lump, StaticPropLump? statics, int style, NodeBuilder root, List<int> styles)
    {
        void Add(string mdl, int skin, Vector3 origin, Vector3 angles, Vector3 scale, Vector4? tint, string? sequence, Func<NodeBuilder> parent, bool placed)
        {
            if (Vector3.Distance(origin, spot.At) > spot.Far + 512 || Prop(mdl, true, sequence) is not { } prop) return;
            var centre = origin + Rotate(angles, prop.Centre * scale);
            var towards = Vector3.Normalize(spot.At - centre);
            if (!spot.Reaches(centre, 0) || spot.On(centre, towards) is var full && full == Vector3.Zero) return;
            lampLook = true;
            try
            {
                if (StaticMesh<VertexColor1Texture1>(prop.Model, prop.Geometry, mdl, skin, Matrix4x4.Identity, n => light.Encode(full * MathF.Max(0, Vector3.Dot(Rotate(angles, n), towards))), tint) is not { } mesh) return;
                var node = parent().CreateNode($"{LampNode}{style}");
                mesh.AddTo(scene, placed ? Placed(node, "prop", Placement(origin, angles, scale)) : node);
                instances++;
                styles.Add(style);
            }
            finally { lampLook = false; }
        }

        foreach (var p in statics?.Props ?? [])
            if ((p.Flags & StaticProp.FlagNoDraw) == 0 && statics!.ModelName(p) is { Length: > 0 } name)
                Add(name, p.Skin, p.Origin, p.Angles, p.Scale == Vector3.Zero ? Vector3.One : p.Scale, RenderColor(p), null, () => root, true);
        foreach (var e in lump.Entities)
        {
            if (ModelKey(e) is not { } key || !key.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase) || IsCharacter(e) || movable.ContainsKey(e.Index) || e.Get("rendermode") == "10" || !e.TryGetVector("origin", out var origin)) continue;
            e.TryGetVector("angles", out var angles);
            var scale = float.TryParse(e.Get("modelscale"), NumberStyles.Float, CultureInfo.InvariantCulture, out var s) && s > 0 ? s : 1;
            Add(key, int.TryParse(e.Get("skin"), out var skin) ? skin : 0, origin, angles, new(scale), RenderColor(e), DefaultAnim(e), () => EntityNode(e), false);
        }
    }
}

public sealed partial class GltfMaterials
{
    /// <summary>The colours of a texture, linear, from its top left corner; without one, a round spot.</summary>
    internal Func<Vector2, Vector3> Picture(string texture)
    {
        var (f, limit) = (frame, sizeLimit);
        (frame, sizeLimit) = (0, 128);
        try
        {
            if (loader.Resolve("$basetexture", texture) is { Path: not null } r && Decode(r) is var (px, w, h) && w > 0 && h > 0)
                return uv =>
                {
                    var o = (Math.Clamp((int)(uv.Y * h), 0, h - 1) * w + Math.Clamp((int)(uv.X * w), 0, w - 1)) * 4;
                    return new(ToLinear[px[o]], ToLinear[px[o + 1]], ToLinear[px[o + 2]]);
                };
        }
        finally { (frame, sizeLimit) = (f, limit); }
        return uv => new(Math.Clamp(1.2f - 1.2f * (4 * Vector2.DistanceSquared(uv, new(0.5f))), 0, 1));
    }
}
