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
    /// <summary>
    /// Models: sequence labels to export as glTF animations (case-insensitive; "*" = every supported sequence). Each is sampled at its
    /// source frames (linear keys at frame / fps seconds) over the model's skeleton, includes resolved like the engine's virtual model.
    /// </summary>
    public IReadOnlyList<string> Sequences { get; init; } = [];
    /// <summary>Blend grid cell sampled for sequences that blend several animations; null = each axis' middle cell.</summary>
    public (int X, int Y)? BlendCell { get; init; }
    /// <summary>
    /// Models and model entities whose bind pose isn't Z-up (sequence 0 frame 0 tips them over 45°, e.g. SFM TF2 players) are moved rigidly
    /// to where that frame puts them, as the engine draws them (<see cref="ModelOrientation"/>). False keeps the raw bind pose. Static props stay bind-posed.
    /// </summary>
    public bool EnginePose { get; init; } = true;

    /// <summary>Models: export flexes as named morph targets (blend shapes). Off by default: every target stores a delta per vertex.</summary>
    public bool Flexes { get; init; }

    /// <summary>Maps: light entities as KHR_lights_punctual (<see cref="SourceLights"/>). Off by default: big maps hold hundreds.</summary>
    public bool Lights { get; init; }

    /// <summary>Maps: baked vrad light (docs/lighting.md). <see cref="BakedLighting.None"/> keeps the PBR-only output.</summary>
    public BakedLighting Lighting { get; init; } = BakedLighting.None;
    /// <summary>Prefer FACES_HDR + LIGHTING_HDR when the map has them, as an HDR client does (<see cref="BspGeometry.LitFaces"/>).</summary>
    public bool LightingHdr { get; init; } = true;
    public LightStyleSelection LightStyles { get; init; } = LightStyleSelection.Initial;
    /// <summary>Multiplier on the decoded linear light before clamping/encoding (exposure).</summary>
    public float LightingScale { get; init; } = 1f;
    /// <summary>
    /// Write COLOR_0 sRGB-encoded instead of linear (glTF says linear). Resonite's importer reads Assimp colours as sRGB colorX and linearises
    /// them (FrooxEngine ModelImporter, checked by decompiling 2026.12.17.1160), so linear values import darker there; unverified in-client.
    /// </summary>
    public bool VertexColorsSrgb { get; init; }
    /// <summary>Atlas texels along one luxel (luxels are usually 16 units, so 4 = 4 units per texel).</summary>
    public int AtlasTexelsPerLuxel { get; init; } = 4;
    /// <summary>Atlas page width and maximum height.</summary>
    public int AtlasSize { get; init; } = 4096;
}

/// <summary>What baked lighting produced: lump used, vertex counts (clipped = light above 1 after scaling), atlas faces/pages/texels/bytes.</summary>
public sealed record GltfLightingStats(string Lump, long Vertices, long ClippedVertices, long AtlasFaces, long FallbackFaces, int AtlasPages, long AtlasTexels, long AtlasBytes);

public sealed record GltfExportResult(int Triangles, int Meshes, int Instances, int Materials, int Textures, IReadOnlyList<string> Warnings, int Animations = 0,
    IReadOnlyList<GltfLightingStats>? Lighting = null, int MorphTargets = 0, int Lights = 0);

/// <summary>
/// Source models and maps → glTF 2.0 (.glb) for Resonite's stock importer. Output is Y-up, right-handed, meters, counter-clockwise:
/// Source (x, y, z) → (x, z, -y) × scale. Models can carry sampled skeletal animations (<see cref="GltfExportOptions.Sequences"/>);
/// maps can carry baked light (<see cref="GltfExportOptions.Lighting"/>, off by default) and light entities. Never commit or share the output (game content).
/// </summary>
public sealed class GltfExporter
{
    readonly MountedFileSystem fs;
    readonly GltfExportOptions options;
    readonly GltfMaterials materials;
    readonly SceneBuilder scene = new();
    readonly Dictionary<string, MeshBuilder<VertexPositionNormal, VertexTexture1, VertexEmpty>?> propMeshes = new(StringComparer.OrdinalIgnoreCase);
    readonly List<string> warnings = [];
    readonly Dictionary<string, SampledSequence> animationInfo = new(StringComparer.Ordinal);
    readonly List<MapLighting> lightings = [];
    readonly MaterialBuilder fallback = new MaterialBuilder("missing").WithMetallicRoughnessShader().WithBaseColor(new Vector4(1, 0, 1, 1));
    int triangles, meshes, instances, morphTargets, lights;

    public GltfExporter(MountedFileSystem fs, GltfExportOptions? options = null)
    {
        this.fs = fs;
        this.options = options ?? new();
        materials = new GltfMaterials(fs, this.options);
    }

    /// <summary>Problems so far; <see cref="Save"/> returns them with the material warnings.</summary>
    public IReadOnlyList<string> PendingWarnings => warnings;

    public GltfExportResult Save(string path)
    {
        var lightingStats = new List<GltfLightingStats>();
        foreach (var l in lightings)
        {
            var (pages, texels, bytes) = l.Finish();
            lightingStats.Add(new(l.LumpName, l.Vertices, l.ClippedVertices, l.AtlasFaces, l.FallbackFaces, pages, texels, bytes));
            warnings.AddRange(l.Warnings);
        }
        lightings.Clear();
        var model = scene.ToGltf2(new SceneBuilderSchema2Settings { AllowArmatureDuplicatedNames = true });
        model.Asset.Generator = "ResoniteSourceTools";
        // glTF has no loop flag: record the sequence's playback policy in the animation's extras.
        foreach (var a in model.LogicalAnimations)
            if (animationInfo.TryGetValue(a.Name, out var info))
                a.Extras = new System.Text.Json.Nodes.JsonObject
                {
                    ["sourceSequence"] = info.Sequence.Name, ["sourceAnimation"] = info.AnimationName, ["loop"] = info.Looping,
                    ["fps"] = info.Fps, ["frames"] = info.FrameCount, ["blendCell"] = new System.Text.Json.Nodes.JsonArray(info.BlendCell.X, info.BlendCell.Y),
                };
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        model.SaveGLB(path);
        return new(triangles, meshes, instances, model.LogicalMaterials.Count, model.LogicalImages.Count,
            [.. warnings, .. materials.Warnings.Distinct()], model.LogicalAnimations.Count, lightingStats.Count > 0 ? lightingStats : null, morphTargets, lights);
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
        var animate = options.Skinning && options.Sequences.Count > 0;
        var set = animate || options.EnginePose ? ModelAnimations.Load(fs, model.Mdl, mdlPath) : null;
        var fix = Upright(set, mdlPath);
        var flexes = options.Flexes && Chosen(model, options.Bodygroup).Any(g => model.Mdl.BodyParts[g.BodyPartIndex].Models[g.ModelIndex].Meshes.Any(m => m.Flexes.Count > 0));
        if (!options.Skinning || model.Mdl.Bones.Count == 0 || (model.Mdl.Bones.Count == 1 && !animate && !flexes))
        {
            if (flexes) warnings.Add($"{mdlPath}: flexes need the skinned export, skipped");
            if (StaticMesh(model, mdlPath, options.Skin, options.Bodygroup, fix) is not { } mesh) return false;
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
            // Roots carry the upright correction; animation keys replace it (they are already in the engine's model space).
            if (parent == root && fix != Matrix4x4.Identity) nodes[i].LocalMatrix = nodes[i].LocalMatrix * fix;
        }
        var mats = model.ResolveMaterials(fs, options.Skin);
        var skinned = new MeshBuilder<VertexPositionNormal, VertexTexture1, VertexJoints4>(name);
        var any = false;
        VertexPositionNormal Geometry(ModelGeometry g, int i) =>
            new(Vector3.Transform(g.Vertices[i].Position, fix), SafeNormal(Vector3.TransformNormal(g.Vertices[i].Normal, fix)));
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
                    return new(Geometry(g, i), new VertexTexture1(Finite(v.UV)), new VertexJoints4(w));
                }
                for (var i = 0; i < m.Indices.Length; i += 3)
                {
                    prim.AddTriangle(Vert(m.Indices[i]), Vert(m.Indices[i + 2]), Vert(m.Indices[i + 1]));
                    triangles++;
                }
                any = true;
            }
        if (!any) { warnings.Add($"{mdlPath}: nothing to draw"); return false; }
        if (flexes)
            morphTargets += GltfFlexes.Add(skinned, model.Mdl, Chosen(model, options.Bodygroup), Geometry, d => Vector3.TransformNormal(d, fix), d => Vector3.TransformNormal(d, fix), warnings, mdlPath);
        if (animate) AddAnimations(set!, mdlPath, nodes);
        scene.AddSkinnedMesh(skinned, root.WorldMatrix, nodes);
        meshes++; instances++;
        return true;
    }

    /// <summary>
    /// Sequences → one glTF animation each (named after the sequence), translation + rotation keys for every bone at every source frame.
    /// Bones stay in Source space under the converting root, so the decoded local poses are written unchanged.
    /// </summary>
    void AddAnimations(ModelAnimations set, string mdlPath, NodeBuilder[] nodes)
    {
        warnings.AddRange(set.Warnings);
        var all = options.Sequences.Contains("*");
        var chosen = new List<VirtualSequence>();
        var unsupported = 0;
        if (all) chosen.AddRange(set.Sequences);
        foreach (var label in options.Sequences.Where(l => l != "*"))
        {
            if (set.Find(label) is { } vs) { if (!chosen.Contains(vs)) chosen.Add(vs); }
            else warnings.Add($"{mdlPath}: no sequence '{label}' (has {string.Join(", ", set.Sequences.Take(12).Select(s => s.Name))}{(set.Sequences.Count > 12 ? ", ..." : "")}; CLI `anim` lists them)");
        }
        foreach (var vs in chosen)
        {
            SampledSequence sampled;
            var single = vs.Sequence.BlendWidth * vs.Sequence.BlendHeight <= 1;
            try { sampled = set.Sample(vs, single || options.BlendCell is not { } c ? null : new SequenceSampleOptions(c.X, c.Y)); }
            catch (Exception e) when (e is InvalidDataException or UnsupportedAnimationException or ArgumentOutOfRangeException)
            {
                // With "*" only report the unsupported count, not every delta gesture.
                if (!all || e is not UnsupportedAnimationException) warnings.Add($"{mdlPath}: sequence '{vs.Name}' skipped: {e.Message}");
                else unsupported++;
                continue;
            }
            foreach (var note in all ? [] : sampled.Notes) warnings.Add($"{mdlPath}: sequence '{vs.Name}': {note}");
            var track = vs.Name;
            for (var j = 0; j < nodes.Length; j++)
            {
                var t = nodes[j].UseTranslation(track);
                var r = nodes[j].UseRotation(track);
                for (var f = 0; f < sampled.FrameCount; f++)
                {
                    var time = f / sampled.Fps;
                    t.SetPoint(time, sampled.Frames[f][j].Position, true);
                    r.SetPoint(time, Quaternion.Normalize(sampled.Frames[f][j].Rotation), true);
                }
            }
            animationInfo[track] = sampled;
        }
        if (unsupported > 0) warnings.Add($"{mdlPath}: {unsupported} unsupported sequence(s) skipped (delta/additive or stripped data; CLI `anim` lists why)");
    }

    /// <summary>Source model-space correction for a bind pose that isn't Z-up (identity otherwise, or with <see cref="GltfExportOptions.EnginePose"/> off).</summary>
    Matrix4x4 Upright(ModelAnimations? set, string mdlPath)
    {
        if (!options.EnginePose || set is null || ModelOrientation.Measure(set) is not { TiltsUp: true } o) return Matrix4x4.Identity;
        warnings.Add($"{mdlPath}: bind pose tilts {o.TiltDegrees:F0}° from sequence '{o.Sequence}' frame 0; exported upright in that placement (--bind-pose keeps the raw bind pose)");
        return o.Correction;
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
    MeshBuilder<VertexPositionNormal, VertexTexture1, VertexEmpty>? StaticMesh(SourceModel model, string name, int skin, int bodygroup, Matrix4x4 fix)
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
                    return V(Pos(Vector3.Transform(v.Position, fix)), Dir(Vector3.TransformNormal(v.Normal, fix)), v.UV);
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

    /// <summary>A map model baked once per (model, skin, posed): <paramref name="posed"/> = entity (engine pose), false = static prop (bind pose).</summary>
    MeshBuilder<VertexPositionNormal, VertexTexture1, VertexEmpty>? PropMesh(string mdlPath, int skin, bool posed)
    {
        var key = $"{SourcePath.Normalize(mdlPath)}|{skin}|{posed}";
        if (propMeshes.TryGetValue(key, out var cached)) return cached;
        MeshBuilder<VertexPositionNormal, VertexTexture1, VertexEmpty>? mesh = null;
        try
        {
            var model = SourceModel.Load(fs, mdlPath);
            if (model is null) warnings.Add($"{mdlPath}: not found");
            else if (model.HasGeometry)
                mesh = StaticMesh(model, mdlPath, skin, 0, posed && options.EnginePose ? Upright(ModelAnimations.Load(fs, model.Mdl, mdlPath), mdlPath) : Matrix4x4.Identity);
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

        EntityLump? lump = null;
        try { lump = EntityLump.Load(fs, mapPath); }
        catch (InvalidDataException e) { warnings.Add($"{mapPath} entities: {e.Message}"); }

        var disps = options.Displacements && g.DispInfoCount > 0 ? BspDisplacements.Read(bsp) : null;
        MapLighting? light = null;
        if (options.Lighting != BakedLighting.None)
        {
            light = new MapLighting(g, lump, mapName, options, materials);
            lightings.Add(light);
            if (options.Lighting == BakedLighting.Atlas) light.Pack(AtlasCandidates(g, disps));
        }

        var world = MapMesh(g, 0, $"{mapName}_world", light, disps);
        if (world is not null) { scene.AddRigidMesh(world, root.CreateNode("world")); meshes++; instances++; }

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
                    if (MapMesh(g, index, $"{mapName}_{modelKey}", light, null) is not { } mesh) continue;
                    scene.AddRigidMesh(mesh, Placed(brushRoot, label, Placement(origin, angles, Vector3.One)));
                    meshes++; instances++;
                }
                else if (options.ModelEntities && modelKey.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase))
                {
                    var skin = int.TryParse(e.Get("skin"), out var sk) ? sk : 0;
                    if (PropMesh(modelKey, skin, true) is not { } mesh) continue;
                    var scale = float.TryParse(e.Get("modelscale"), NumberStyles.Float, CultureInfo.InvariantCulture, out var ms) && ms > 0 ? ms : 1f;
                    scene.AddRigidMesh(mesh, Placed(modelRoot, label, Placement(origin, angles, new Vector3(scale))));
                    instances++;
                }
            }
        }

        if (options.Lights && lump is not null) AddLights(lump, root.CreateNode("lights"));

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
                    if (name.Length == 0 || PropMesh(name, p.Skin, false) is not { } mesh) continue;
                    var scale = p.Scale == Vector3.Zero ? Vector3.One : p.Scale;
                    scene.AddRigidMesh(mesh, Placed(propRoot, Path.GetFileNameWithoutExtension(name), Placement(p.Origin, p.Angles, scale)));
                    instances++;
                }
            }
        }
        return true;
    }

    void AddLights(EntityLump lump, NodeBuilder parent)
    {
        var found = SourceLights.Read(lump, options.LightingHdr, out var skipped);
        foreach (var l in found)
        {
            var peak = MathF.Max(l.Color.X, MathF.Max(l.Color.Y, l.Color.Z));
            var range = l.Range * options.Scale;
            var outer = MathF.Max(l.OuterConeDegrees, 0.1f) * MathF.PI / 180;
            LightBuilder light = l.Kind switch
            {
                SourceLightKind.Point => new LightBuilder.Point { Range = range },
                // The inner cone must stay below the outer one.
                SourceLightKind.Spot => new LightBuilder.Spot { Range = range, OuterConeAngle = outer, InnerConeAngle = MathF.Min(l.InnerConeDegrees * MathF.PI / 180, outer * 0.999f) },
                _ => new LightBuilder.Directional(),
            };
            light.Name = l.Name;
            light.Color = l.Color / peak;
            light.Intensity = l.Intensity(peak, options.Scale);
            // glTF lights shine along the node's -Z.
            var back = -Dir(l.Direction);
            var side = Vector3.Normalize(Vector3.Cross(MathF.Abs(back.Y) < 0.99f ? Vector3.UnitY : Vector3.UnitX, back));
            var up = Vector3.Cross(back, side);
            var t = Pos(l.Origin);
            scene.AddLight(light, Placed(parent, l.Name, new Matrix4x4(side.X, side.Y, side.Z, 0, up.X, up.Y, up.Z, 0, back.X, back.Y, back.Z, 0, t.X, t.Y, t.Z, 1)));
            lights++;
        }
        if (skipped > 0) warnings.Add($"{skipped} light(s) that start dark or have no brightness weren't exported");
    }

    /// <summary>
    /// Drawn faces of one brush model (and, for the world, the displacements), one primitive per material, in the model's local space.
    /// Null when nothing is drawn. Without lighting the vertices carry TEXCOORD_0 only (the pre-lighting output); with it they add COLOR_0.
    /// </summary>
    IMeshBuilder<MaterialBuilder>? MapMesh(BspGeometry g, int modelIndex, string name, MapLighting? light, BspDisplacements? disps) =>
        light is null ? MapMesh<VertexTexture1>(g, modelIndex, name, null, disps) : MapMesh<VertexColor1Texture1>(g, modelIndex, name, light, disps);

    MeshBuilder<VertexPositionNormal, TM, VertexEmpty>? MapMesh<TM>(BspGeometry g, int modelIndex, string name, MapLighting? light, BspDisplacements? disps)
        where TM : struct, IVertexMaterial
    {
        var mesh = new MeshBuilder<VertexPositionNormal, TM, VertexEmpty>(name);
        var count = BrushFaces(g, g.Models[modelIndex], mesh, light);
        if (disps is not null) count += AddDisplacements(g, disps, mesh, light);
        triangles += count;
        return count == 0 ? null : mesh;
    }

    static VertexBuilder<VertexPositionNormal, TM, VertexEmpty> V<TM>(Vector3 p, Vector3 n, Vector2 uv, Vector4 color) where TM : struct, IVertexMaterial
    {
        var m = default(TM);
        m.SetTexCoord(0, Finite(uv));
        if (m.MaxColors > 0) m.SetColor(0, color);
        return new(new VertexPositionNormal(p, SafeNormal(n)), m);
    }

    /// <summary>Material of a map face: its atlas page when baked there, else the unlit variant (light in COLOR_0) with lighting on, else the PBR material.</summary>
    (MaterialBuilder? Material, bool Atlas) FaceMaterial(int face, string name, MapLighting? light, Func<Func<Vector2, Vector2>?> textureUv)
    {
        if (light is null) return (materials.Get(name), false);
        if (options.Lighting == BakedLighting.Atlas && light.IsLit(face) && textureUv() is { } map && light.AtlasMaterial(face, name, map) is { } atlas) return (atlas, true);
        return (materials.GetBaked(name), false);
    }

    int BrushFaces<TM>(BspGeometry g, BspModel model, MeshBuilder<VertexPositionNormal, TM, VertexEmpty> mesh, MapLighting? light) where TM : struct, IVertexMaterial
    {
        var count = 0;
        for (var fi = model.FirstFace; fi < model.FirstFace + model.NumFaces && fi < g.Faces.Length; fi++)
        {
            var face = g.Faces[fi];
            if (!g.IsDrawn(face)) continue;
            var ti = g.TexInfos[face.TexInfo];
            if (ti.TexData < 0 || ti.TexData >= g.TexDatas.Length) continue;
            var td = g.TexDatas[ti.TexData];
            var index = fi;
            var (mat, atlas) = FaceMaterial(fi, td.Name, light, () => light!.BrushLuxelToWorld(index) is { } world ? l => TexCoord(ti, td, world(l)) : null);
            if (mat is null) continue;
            var prim = mesh.UsePrimitive(mat);
            var plane = g.Planes[face.PlaneNum];
            var normal = Dir(plane.Normal); // planenum is already the front plane; side = planenum & 1 (vbsp writebsp.cpp EmitFace)
            var verts = g.FaceVertices(face);
            var built = new VertexBuilder<VertexPositionNormal, TM, VertexEmpty>[verts.Length];
            for (var k = 0; k < verts.Length; k++)
            {
                var p = g.Vertices[verts[k]];
                var luxel = light?.BrushLuxel(fi, p) ?? default;
                built[k] = atlas ? V<TM>(Pos(p), normal, light!.AtlasUv(fi, luxel), Vector4.One)
                    : V<TM>(Pos(p), normal, TexCoord(ti, td, p), light?.VertexColor(fi, luxel) ?? Vector4.One);
            }
            var tris = g.TriangulateFace(face);
            for (var i = 0; i + 2 < tris.Length; i += 3)
            {
                prim.AddTriangle(built[tris[i]], built[tris[i + 2]], built[tris[i + 1]]);
                count++;
            }
        }
        return count;
    }

    static Vector2 TexCoord(in BspTexInfo ti, in BspTexData td, Vector3 p)
    {
        var v = new Vector4(p, 1);
        return new Vector2(Vector4.Dot(ti.S, v) / Math.Max(1, td.Width), Vector4.Dot(ti.T, v) / Math.Max(1, td.Height));
    }

    /// <summary>Faces an atlas may hold: every drawn face of every brush model plus the displacement base faces, with their material names.</summary>
    static IEnumerable<(int Face, string Material)> AtlasCandidates(BspGeometry g, BspDisplacements? disps)
    {
        string? Name(int fi)
        {
            var f = g.Faces[fi];
            if (f.TexInfo < 0 || f.TexInfo >= g.TexInfos.Length) return null;
            var td = g.TexInfos[f.TexInfo].TexData;
            return td >= 0 && td < g.TexDatas.Length ? g.TexDatas[td].Name : null;
        }
        for (var fi = 0; fi < g.Faces.Length; fi++)
            if (g.IsDrawn(g.Faces[fi]) && Name(fi) is { } n) yield return (fi, n);
        foreach (var info in disps?.Infos ?? [])
            if (info.MapFace >= 0 && info.MapFace < g.Faces.Length && Name(info.MapFace) is { } n) yield return (info.MapFace, n);
    }

    int AddDisplacements<TM>(BspGeometry g, BspDisplacements disps, MeshBuilder<VertexPositionNormal, TM, VertexEmpty> mesh, MapLighting? light) where TM : struct, IVertexMaterial
    {
        var count = 0;
        for (var d = 0; d < disps.Infos.Length; d++)
        {
            DisplacementSurface s;
            try { s = disps.Tessellate(g, d); }
            catch (InvalidDataException e) { warnings.Add($"displacement {d}: {e.Message}"); continue; }
            var fi = s.Info.MapFace;
            var face = g.Faces[fi];
            if (face.TexInfo < 0 || face.TexInfo >= g.TexInfos.Length) continue;
            var ti = g.TexInfos[face.TexInfo];
            if (ti.TexData < 0 || ti.TexData >= g.TexDatas.Length) continue;
            var td = g.TexDatas[ti.TexData];
            var (mat, atlas) = FaceMaterial(fi, td.Name, light, () => { var world = light!.DispLuxelToWorld(fi, s.Corners); return l => TexCoord(ti, td, world(l)); });
            if (mat is null) continue;

            // Smooth normals from the tessellated triangles (clockwise in Source space, so the front normal is (c - a) x (b - a)).
            var normals = new Vector3[s.Positions.Length];
            for (var i = 0; i + 2 < s.Indices.Length; i += 3)
            {
                int a = s.Indices[i], b = s.Indices[i + 1], c = s.Indices[i + 2];
                var n = Vector3.Cross(s.Positions[c] - s.Positions[a], s.Positions[b] - s.Positions[a]);
                normals[a] += n; normals[b] += n; normals[c] += n;
            }
            var built = new VertexBuilder<VertexPositionNormal, TM, VertexEmpty>[s.Positions.Length];
            for (var k = 0; k < built.Length; k++)
            {
                var luxel = light?.DispLuxel(fi, k / s.Resolution, k % s.Resolution, s.Resolution) ?? default;
                built[k] = atlas ? V<TM>(Pos(s.Positions[k]), Dir(normals[k]), light!.AtlasUv(fi, luxel), Vector4.One)
                    : V<TM>(Pos(s.Positions[k]), Dir(normals[k]), TexCoord(ti, td, s.FlatPositions[k]), light?.VertexColor(fi, luxel) ?? Vector4.One);
            }
            var prim = mesh.UsePrimitive(mat);
            for (var i = 0; i + 2 < s.Indices.Length; i += 3)
            {
                prim.AddTriangle(built[s.Indices[i]], built[s.Indices[i + 2]], built[s.Indices[i + 1]]);
                count++;
            }
        }
        return count;
    }
}
