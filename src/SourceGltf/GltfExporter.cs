using System.Globalization;
using System.Numerics;
using SharpGLTF.Geometry;
using SharpGLTF.Geometry.VertexTypes;
using SharpGLTF.Materials;
using SharpGLTF.Scenes;
using SourceEntities;
using SourceFormats;
using SourceFormats.Models;
using SourceFs;

namespace SourceGltf;

public sealed record GltfExportOptions
{
    /// <summary>Meters per Source unit (1 inch).</summary>
    public float Scale { get; init; } = 0.0254f;
    /// <summary>Largest texture side; smaller VTF mips are used above it.</summary>
    public int MaxTextureSize { get; init; } = 1024;
    public int JpegQuality { get; init; } = 90;
    public bool NormalMaps { get; init; } = true;
    public bool StaticProps { get; init; } = true;
    /// <summary>Entities with a studio model (prop_dynamic, prop_physics, items...).</summary>
    public bool ModelEntities { get; init; } = true;
    public bool BrushEntities { get; init; } = true;
    public bool Displacements { get; init; } = true;
    /// <summary>Models: export bones and skin weights (false bakes a static mesh).</summary>
    public bool Skinning { get; init; } = true;
    public int Skin { get; init; }
    public int Bodygroup { get; init; }
}

public sealed record GltfExportResult(int Triangles, int Meshes, int Instances, int Materials, int Textures, IReadOnlyList<string> Warnings);

/// <summary>
/// Source models and maps → glTF 2.0 (.glb) for Resonite's stock importer. Output is Y-up, right-handed, meters, counter-clockwise:
/// Source (x, y, z) → (x, z, -y) × scale. No lightmaps, animations or flexes yet. Never commit or share the output (game content).
/// </summary>
public sealed class GltfExporter
{
    readonly MountedFileSystem fs;
    readonly GltfExportOptions options;
    readonly GltfMaterials materials;
    readonly SceneBuilder scene = new();
    readonly Dictionary<string, MeshBuilder<VertexPositionNormal, VertexTexture1, VertexEmpty>?> propMeshes = new(StringComparer.OrdinalIgnoreCase);
    readonly List<string> warnings = [];
    readonly MaterialBuilder fallback = new MaterialBuilder("missing").WithMetallicRoughnessShader().WithBaseColor(new Vector4(1, 0, 1, 1));
    int triangles, meshes, instances;

    public GltfExporter(MountedFileSystem fs, GltfExportOptions? options = null)
    {
        this.fs = fs;
        this.options = options ?? new();
        materials = new GltfMaterials(fs, this.options);
    }

    public GltfExportResult Save(string path)
    {
        var model = scene.ToGltf2(new SceneBuilderSchema2Settings { AllowArmatureDuplicatedNames = true });
        model.Asset.Generator = "ResoniteSourceTools";
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        model.SaveGLB(path);
        return new(triangles, meshes, instances, model.LogicalMaterials.Count, model.LogicalImages.Count,
            [.. warnings, .. materials.Warnings.Distinct()]);
    }

    // ---- coordinate helpers ----

    Vector3 Pos(Vector3 v) => new(v.X * options.Scale, v.Z * options.Scale, -v.Y * options.Scale);
    static Vector3 Dir(Vector3 v) => new(v.X, v.Z, -v.Y);

    static Vector3 SafeNormal(Vector3 n) => n.LengthSquared() > 1e-12f && float.IsFinite(n.LengthSquared()) ? Vector3.Normalize(n) : Vector3.UnitY;

    /// <summary>Source AngleMatrix (mathlib): QAngle (pitch, yaw, roll) degrees → rotation applied to a Source-space vector.</summary>
    static Vector3 Rotate(Vector3 angles, Vector3 v)
    {
        float p = angles.X * MathF.PI / 180, y = angles.Y * MathF.PI / 180, r = angles.Z * MathF.PI / 180;
        float sp = MathF.Sin(p), cp = MathF.Cos(p), sy = MathF.Sin(y), cy = MathF.Cos(y), sr = MathF.Sin(r), cr = MathF.Cos(r);
        return new Vector3(
            cp * cy * v.X + (sr * sp * cy - cr * sy) * v.Y + (cr * sp * cy + sr * sy) * v.Z,
            cp * sy * v.X + (sr * sp * sy + cr * cy) * v.Y + (cr * sp * sy - sr * cy) * v.Z,
            -sp * v.X + sr * cp * v.Y + cr * cp * v.Z);
    }

    /// <summary>glTF-space instance matrix for a mesh baked with <see cref="Pos"/>, placed at a Source origin/angles/scale.</summary>
    Matrix4x4 Placement(Vector3 origin, Vector3 angles, Vector3 scale)
    {
        // Rows are the images of the glTF basis vectors: glTF (a, b, c) is Source (a, -c, b).
        Vector3 Image(Vector3 g) => Dir(Rotate(angles, new Vector3(g.X, -g.Z, g.Y) * scale));
        Vector3 x = Image(Vector3.UnitX), y = Image(Vector3.UnitY), z = Image(Vector3.UnitZ), t = Pos(origin);
        return new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, t.X, t.Y, t.Z, 1);
    }

    static NodeBuilder Placed(NodeBuilder parent, string name, Matrix4x4 matrix)
    {
        var node = parent.CreateNode(name);
        node.LocalMatrix = matrix;
        return node;
    }

    static VertexBuilder<VertexPositionNormal, VertexTexture1, VertexEmpty> V(Vector3 p, Vector3 n, Vector2 uv) =>
        new(new VertexPositionNormal(p, SafeNormal(n)), new VertexTexture1(Finite(uv)));

    static Vector2 Finite(Vector2 uv) => float.IsFinite(uv.X) && float.IsFinite(uv.Y) ? uv : Vector2.Zero;

    // ---- models ----

    /// <summary>Adds one studio model at the scene origin: skinned with its skeleton when it has more than one bone, else a static mesh.</summary>
    public bool AddModel(string mdlPath)
    {
        var model = SourceModel.Load(fs, mdlPath);
        if (model is null) { warnings.Add($"{mdlPath}: not found"); return false; }
        warnings.AddRange(model.Warnings);
        if (!model.HasGeometry) { warnings.Add($"{mdlPath}: no geometry (missing .vvd/.vtx)"); return false; }
        var name = Path.GetFileNameWithoutExtension(mdlPath);
        if (!options.Skinning || model.Mdl.Bones.Count <= 1)
        {
            if (StaticMesh(model, mdlPath, options.Skin, options.Bodygroup) is not { } mesh) return false;
            scene.AddRigidMesh(mesh, new NodeBuilder(name));
            instances++;
            return true;
        }

        // Skeleton and vertices stay in Source space under a root that converts axes and units.
        var s = options.Scale;
        var root = new NodeBuilder(name) { LocalMatrix = new Matrix4x4(s, 0, 0, 0, 0, 0, -s, 0, 0, s, 0, 0, 0, 0, 0, 1) };
        var bones = model.Mdl.Bones;
        var nodes = new NodeBuilder[bones.Count];
        for (var i = 0; i < bones.Count; i++)
        {
            var b = bones[i];
            var parent = b.Parent >= 0 && b.Parent < i ? nodes[b.Parent] : root;
            nodes[i] = parent.CreateNode(b.Name);
            nodes[i].LocalTransform = new SharpGLTF.Transforms.AffineTransform(Vector3.One, Quaternion.Normalize(b.Rotation), b.Position);
        }
        var mats = model.ResolveMaterials(fs, options.Skin);
        var skinned = new MeshBuilder<VertexPositionNormal, VertexTexture1, VertexJoints4>(name);
        var any = false;
        foreach (var g in Chosen(model, options.Bodygroup))
            foreach (var m in g.Meshes)
            {
                if (MaterialFor(mats, m.Material) is not { } mat) continue;
                var prim = skinned.UsePrimitive(mat);
                VertexBuilder<VertexPositionNormal, VertexTexture1, VertexJoints4> Vert(int i)
                {
                    var v = g.Vertices[i];
                    var n = Math.Clamp(v.BoneCount, 1, 3);
                    var w = new (int, float)[n];
                    byte[] ids = [v.Bone0, v.Bone1, v.Bone2];
                    var sum = 0f;
                    for (var k = 0; k < n; k++) sum += MathF.Max(0, v.Weights[k]);
                    for (var k = 0; k < n; k++) w[k] = (Math.Min(ids[k], bones.Count - 1), sum > 1e-6f ? MathF.Max(0, v.Weights[k]) / sum : (k == 0 ? 1 : 0));
                    return new(new VertexPositionNormal(v.Position, SafeNormal(v.Normal)), new VertexTexture1(Finite(v.UV)), new VertexJoints4(w));
                }
                for (var i = 0; i < m.Indices.Length; i += 3)
                {
                    prim.AddTriangle(Vert(m.Indices[i]), Vert(m.Indices[i + 2]), Vert(m.Indices[i + 1]));
                    triangles++;
                }
                any = true;
            }
        if (!any) { warnings.Add($"{mdlPath}: nothing to draw"); return false; }
        scene.AddSkinnedMesh(skinned, root.WorldMatrix, nodes);
        meshes++; instances++;
        return true;
    }

    static IEnumerable<ModelGeometry> Chosen(SourceModel model, int bodygroup) =>
        model.BuildGeometry().Where(g =>
        {
            var part = model.Mdl.BodyParts[g.BodyPartIndex];
            return part.Models.Count > 0 && g.ModelIndex == bodygroup / Math.Max(1, part.Base) % part.Models.Count && g.Meshes.Count > 0;
        });

    MaterialBuilder? MaterialFor(IReadOnlyList<string> mats, int skinRef) =>
        skinRef >= 0 && skinRef < mats.Count ? materials.Get(mats[skinRef]) : fallback;

    /// <summary>The model baked to glTF space in its bind pose (how static props and unanimated prop entities draw).</summary>
    MeshBuilder<VertexPositionNormal, VertexTexture1, VertexEmpty>? StaticMesh(SourceModel model, string name, int skin, int bodygroup)
    {
        var mesh = new MeshBuilder<VertexPositionNormal, VertexTexture1, VertexEmpty>(Path.GetFileNameWithoutExtension(name));
        var mats = model.ResolveMaterials(fs, skin);
        var count = 0;
        foreach (var g in Chosen(model, bodygroup))
            foreach (var m in g.Meshes)
            {
                if (MaterialFor(mats, m.Material) is not { } mat) continue;
                var prim = mesh.UsePrimitive(mat);
                VertexBuilder<VertexPositionNormal, VertexTexture1, VertexEmpty> Vert(int i)
                {
                    var v = g.Vertices[i];
                    return V(Pos(v.Position), Dir(v.Normal), v.UV);
                }
                for (var i = 0; i < m.Indices.Length; i += 3)
                {
                    prim.AddTriangle(Vert(m.Indices[i]), Vert(m.Indices[i + 2]), Vert(m.Indices[i + 1]));
                    count++;
                }
            }
        if (count == 0) return null;
        triangles += count; meshes++;
        return mesh;
    }

    MeshBuilder<VertexPositionNormal, VertexTexture1, VertexEmpty>? PropMesh(string mdlPath, int skin)
    {
        var key = $"{SourcePath.Normalize(mdlPath)}|{skin}";
        if (propMeshes.TryGetValue(key, out var cached)) return cached;
        MeshBuilder<VertexPositionNormal, VertexTexture1, VertexEmpty>? mesh = null;
        try
        {
            var model = SourceModel.Load(fs, mdlPath);
            if (model is null) warnings.Add($"{mdlPath}: not found");
            else if (model.HasGeometry) mesh = StaticMesh(model, mdlPath, skin, 0);
        }
        catch (InvalidDataException e) { warnings.Add($"{mdlPath}: {e.Message}"); }
        return propMeshes[key] = mesh;
    }

    // ---- maps ----

    /// <summary>Adds a map: world brushes, displacements, brush entities, static props and model entities. Mounts the map's pakfile while reading.</summary>
    public bool AddMap(string mapPath)
    {
        var bsp = BspFile.Load(fs, mapPath);
        if (bsp is null) { warnings.Add($"{mapPath}: not found"); return false; }
        using var pak = BspPakfileProvider.MountMap(fs, mapPath);
        var g = BspGeometry.Read(bsp);
        var mapName = Path.GetFileNameWithoutExtension(mapPath);
        var root = new NodeBuilder(mapName);

        var world = BrushModelMesh(g, 0, $"{mapName}_world", Vector3.Zero);
        if (options.Displacements && g.DispInfoCount > 0)
        {
            world ??= new MeshBuilder<VertexPositionNormal, VertexTexture1, VertexEmpty>($"{mapName}_world");
            AddDisplacements(g, BspDisplacements.Read(bsp), world);
        }
        if (world is not null) { scene.AddRigidMesh(world, root.CreateNode("world")); meshes++; instances++; }

        EntityLump? lump = null;
        try { lump = EntityLump.Load(fs, mapPath); }
        catch (InvalidDataException e) { warnings.Add($"{mapPath} entities: {e.Message}"); }
        if (lump is not null)
        {
            var brushRoot = root.CreateNode("brush entities");
            var modelRoot = root.CreateNode("model entities");
            foreach (var e in lump.Entities)
            {
                if (e.Get("rendermode") == "10" || e.Get("model") is not { Length: > 0 } modelKey) continue;
                e.TryGetVector("origin", out var origin);
                e.TryGetVector("angles", out var angles);
                var label = e.TargetName is { } tn ? $"{e.ClassName} {tn}" : e.ClassName;
                if (modelKey[0] == '*')
                {
                    if (!options.BrushEntities || !int.TryParse(modelKey.AsSpan(1), out var index) || index <= 0 || index >= g.Models.Count) continue;
                    if (BrushModelMesh(g, index, $"{mapName}_{modelKey}", Vector3.Zero) is not { } mesh) continue;
                    scene.AddRigidMesh(mesh, Placed(brushRoot, label, Placement(origin, angles, Vector3.One)));
                    meshes++; instances++;
                }
                else if (options.ModelEntities && modelKey.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase))
                {
                    var skin = int.TryParse(e.Get("skin"), out var sk) ? sk : 0;
                    if (PropMesh(modelKey, skin) is not { } mesh) continue;
                    var scale = float.TryParse(e.Get("modelscale"), NumberStyles.Float, CultureInfo.InvariantCulture, out var ms) && ms > 0 ? ms : 1f;
                    scene.AddRigidMesh(mesh, Placed(modelRoot, label, Placement(origin, angles, new Vector3(scale))));
                    instances++;
                }
            }
        }

        if (options.StaticProps)
        {
            StaticPropLump? props = null;
            try { props = StaticPropLump.Read(bsp); }
            catch (InvalidDataException e) { warnings.Add($"{mapPath} static props: {e.Message}"); }
            if (props is not null)
            {
                var propRoot = root.CreateNode("static props");
                foreach (var p in props.Props)
                {
                    if ((p.Flags & StaticProp.FlagNoDraw) != 0) continue;
                    var name = props.ModelName(p);
                    if (name.Length == 0 || PropMesh(name, p.Skin) is not { } mesh) continue;
                    var scale = p.Scale == Vector3.Zero ? Vector3.One : p.Scale;
                    scene.AddRigidMesh(mesh, Placed(propRoot, Path.GetFileNameWithoutExtension(name), Placement(p.Origin, p.Angles, scale)));
                    instances++;
                }
            }
        }
        return true;
    }

    /// <summary>Drawn faces of one brush model, one primitive per material, in the model's local space. Null when nothing is drawn.</summary>
    MeshBuilder<VertexPositionNormal, VertexTexture1, VertexEmpty>? BrushModelMesh(BspGeometry g, int modelIndex, string name, Vector3 offset)
    {
        var model = g.Models[modelIndex];
        var mesh = new MeshBuilder<VertexPositionNormal, VertexTexture1, VertexEmpty>(name);
        var count = 0;
        for (var fi = model.FirstFace; fi < model.FirstFace + model.NumFaces && fi < g.Faces.Length; fi++)
        {
            var face = g.Faces[fi];
            if (!g.IsDrawn(face)) continue;
            var ti = g.TexInfos[face.TexInfo];
            if (ti.TexData < 0 || ti.TexData >= g.TexDatas.Length) continue;
            var td = g.TexDatas[ti.TexData];
            if (materials.Get(td.Name) is not { } mat) continue;
            var prim = mesh.UsePrimitive(mat);
            var plane = g.Planes[face.PlaneNum];
            var normal = Dir(face.Side != 0 ? -plane.Normal : plane.Normal);
            var verts = g.FaceVertices(face);
            var built = new VertexBuilder<VertexPositionNormal, VertexTexture1, VertexEmpty>[verts.Length];
            for (var k = 0; k < verts.Length; k++)
            {
                var p = g.Vertices[verts[k]];
                built[k] = V(Pos(p - offset), normal, TexCoord(ti, td, p));
            }
            var tris = g.TriangulateFace(face);
            for (var i = 0; i + 2 < tris.Length; i += 3)
            {
                prim.AddTriangle(built[tris[i]], built[tris[i + 2]], built[tris[i + 1]]);
                count++;
            }
        }
        triangles += count;
        return count == 0 ? null : mesh;
    }

    static Vector2 TexCoord(in BspTexInfo ti, in BspTexData td, Vector3 p)
    {
        var v = new Vector4(p, 1);
        return new Vector2(Vector4.Dot(ti.S, v) / Math.Max(1, td.Width), Vector4.Dot(ti.T, v) / Math.Max(1, td.Height));
    }

    void AddDisplacements(BspGeometry g, BspDisplacements disps, MeshBuilder<VertexPositionNormal, VertexTexture1, VertexEmpty> mesh)
    {
        for (var d = 0; d < disps.Infos.Length; d++)
        {
            DisplacementSurface s;
            try { s = disps.Tessellate(g, d); }
            catch (InvalidDataException e) { warnings.Add($"displacement {d}: {e.Message}"); continue; }
            var face = g.Faces[s.Info.MapFace];
            if (face.TexInfo < 0 || face.TexInfo >= g.TexInfos.Length) continue;
            var ti = g.TexInfos[face.TexInfo];
            if (ti.TexData < 0 || ti.TexData >= g.TexDatas.Length) continue;
            var td = g.TexDatas[ti.TexData];
            if (materials.Get(td.Name) is not { } mat) continue;

            // Smooth normals from the tessellated triangles (clockwise in Source space, so the front normal is (c - a) x (b - a)).
            var normals = new Vector3[s.Positions.Length];
            for (var i = 0; i + 2 < s.Indices.Length; i += 3)
            {
                int a = s.Indices[i], b = s.Indices[i + 1], c = s.Indices[i + 2];
                var n = Vector3.Cross(s.Positions[c] - s.Positions[a], s.Positions[b] - s.Positions[a]);
                normals[a] += n; normals[b] += n; normals[c] += n;
            }
            var built = new VertexBuilder<VertexPositionNormal, VertexTexture1, VertexEmpty>[s.Positions.Length];
            for (var k = 0; k < built.Length; k++)
                built[k] = V(Pos(s.Positions[k]), Dir(normals[k]), TexCoord(ti, td, s.FlatPositions[k]));
            var prim = mesh.UsePrimitive(mat);
            for (var i = 0; i + 2 < s.Indices.Length; i += 3)
            {
                prim.AddTriangle(built[s.Indices[i]], built[s.Indices[i + 2]], built[s.Indices[i + 1]]);
                triangles++;
            }
        }
    }
}
