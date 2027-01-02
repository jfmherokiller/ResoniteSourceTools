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
    /// <summary>Lets jointed bodies (prop_ragdoll) drop and says where their parts come to rest; null = that isn't known. Without it they stand as the map holds them.</summary>
    public Func<LimpBody, (Vector3 At, Quaternion Turn)[]?>? Fall { get; init; }
    /// <summary>The same, but where the parts are every so many seconds until it lies still.</summary>
    public Func<LimpBody, float, IReadOnlyList<(Vector3 At, Quaternion Turn)[]>?>? Falling { get; init; }
    /// <summary>
    /// Models: sequence labels to export as glTF animations (case-insensitive; "*" = every supported sequence). Each is sampled at its
    /// source frames (linear keys at frame / fps seconds) over the model's skeleton, includes resolved like the engine's virtual model.
    /// </summary>
    public IReadOnlyList<string> Sequences { get; init; } = [];
    /// <summary>Blend grid cell sampled for sequences that blend several animations; null = each axis' middle cell.</summary>
    public (int X, int Y)? BlendCell { get; init; }
    /// <summary>
    /// Model entities are skinned to the first frame of their DefaultAnim or sequence 0, as the engine draws them (<see cref="ModelPose"/>). Single models only when
    /// their bind pose isn't Z-up (that frame tips them over 45°, e.g. SFM TF2 players), and then moved rigidly (<see cref="ModelOrientation"/>) to keep the skeleton.
    /// False keeps the raw bind pose. Static props stay bind-posed.
    /// </summary>
    public bool EnginePose { get; init; } = true;

    /// <summary>Models: export flexes as named morph targets (blend shapes). Off by default: every target stores a delta per vertex.</summary>
    public bool Flexes { get; init; }

    /// <summary>Maps: light entities as KHR_lights_punctual (<see cref="SourceLights"/>). Off by default: big maps hold hundreds.</summary>
    public bool Lights { get; init; }

    /// <summary>Maps: overlays and decals as thin sheets on the surfaces they cover, and ropes as tubes hanging where the game's simulation settles.</summary>
    public bool Decals { get; init; }
    /// <summary>Maps: light sprites and spotlight beams (<see cref="Glow"/>); they need an importer that knows them.</summary>
    public bool Glows { get; init; }
    /// <summary>Level water, polished floors and mirrors go on nodes of its own (<see cref="GltfExporter.Waters"/>), for hosts that can draw mirrors.</summary>
    public bool WaterMirrors { get; init; }
    /// <summary>Screens that show a camera's picture go on nodes named <see cref="GltfMaterials.ScreenNode"/> in the colour they give it, for hosts that can film; else they are dark.</summary>
    public bool Screens { get; init; }
    /// <summary>The host plays <see cref="GltfExporter.Motions"/>; else moving materials show a still of their middle.</summary>
    public bool Motions { get; init; }
    /// <summary>The host draws <see cref="GltfExporter.Shines"/> and <see cref="GltfExporter.Reflections"/>. With baked light.</summary>
    public bool Shine { get; init; }
    /// <summary>No lamps but the map's own will shine on it, so reflections may be as clear as the game's.</summary>
    public bool SharpShine { get; init; }
    /// <summary>With <see cref="EntityNodes"/> and collision: <see cref="GltfExporter.Solids"/>, and something to grab on every loose thing.</summary>
    public bool Physics { get; init; }
    /// <summary>Models of static props to treat as loose (<see cref="SourceGltf.LooseStatics"/>); whoever reads the entities has to use the same.</summary>
    public IReadOnlyList<string> LooseStatics { get; init; } = [];
    /// <summary>Maps with baked light: the second texture of blended terrain, as a see-through layer over the first.</summary>
    public bool TerrainLayers { get; init; }
    /// <summary>Maps with baked light: light props from the leaf ambient cubes and world lights (<see cref="BspTree.LightAt"/>).</summary>
    public bool PropLighting { get; init; } = true;
    /// <summary>Maps: the 2D sky as an inward-facing box, and the sky_camera room as a full-size "3d skybox" node instead of a miniature.</summary>
    public bool Skybox { get; init; }
    /// <summary>Maps: a <see cref="GltfExporter.CollisionNode"/> node with what a player collides with (brushes, displacements, solid props), untextured.</summary>
    public bool Collision { get; init; }
    /// <summary>
    /// Maps: every drawn or solid entity as one node named "... #&lt;lump index&gt;" with its collider below it (<see cref="GltfExporter.ColliderNode"/>), nested under its
    /// 'parentname', so whoever runs the map's logic can move, hide and use it. Doors and switchable brushes get collision too.
    /// </summary>
    public bool EntityNodes { get; init; }
    /// <summary>Entities that are people or creatures: posed like their idle animation, not like the model's first sequence, which is often a T-pose.</summary>
    public Func<Entity, bool>? IsCharacter { get; init; }
    /// <summary>With <see cref="EntityNodes"/>: characters get a skinned mesh and clips for their <see cref="EntitySequences"/> (GltfCharacters.cs).</summary>
    public bool SkinnedCharacters { get; init; }
    /// <summary>Maps with <see cref="EntityNodes"/>: sequences an entity may play; null or empty = it never animates (GltfAnimatedProps.cs).</summary>
    public Func<Entity, IReadOnlyCollection<string>?>? EntitySequences { get; init; }
    /// <summary>What names in <see cref="EntitySequences"/> that are whole scenes stand for, and the gait underneath (null = standing).</summary>
    public Func<string, (SourceFormats.Choreo.SceneBody Body, string? Gait)?>? Scenes { get; init; }
    /// <summary>The shapes a character's face takes in scenes (<see cref="FaceShape.Name"/>): morph targets, on a mesh of their own (<see cref="GltfExporter.FaceNode"/>), since every vertex of a mesh stores all of them.</summary>
    public Func<Entity, IReadOnlySet<string>?>? EntityFaces { get; init; }
    /// <summary>With <see cref="EntityNodes"/>: the skins an entity will be asked for. What differs between them is under it once per look, as "source skin 2 5" (<see cref="GltfExporter.SkinNode"/>).</summary>
    public Func<Entity, IReadOnlyCollection<int>?>? EntitySkins { get; init; }
    /// <summary>With <see cref="EntityNodes"/>: the pictures an env_texturetoggle shows on a brush or overlay; for a rope that the map breaks, whole (0) and broken (1).</summary>
    public Func<Entity, IReadOnlyCollection<int>?>? EntityLooks { get; init; }
    /// <summary>With <see cref="EntityNodes"/>: what a screen shows, if the game draws it with panels (GltfPanels.cs).</summary>
    public Func<Entity, ScreenPanels?>? Panels { get; init; }
    /// <summary>A projector whose light is made white, because the host colours it.</summary>
    public Func<Entity, bool>? Recolored { get; init; }
    /// <summary>With <see cref="EntityNodes"/>: a material of an entity's model whose picture is shown in these frames, each as a look like its skins. Look = the number of (skin, frame), from 1000 on.</summary>
    public Func<Entity, (string Material, IReadOnlyCollection<int> Frames, IReadOnlyList<(int First, int Last, float Rate)> Runs)?>? EntityFrames { get; init; }
    /// <summary>Attachment points other entities get tied to at runtime; animated props get a node for each they have.</summary>
    public IReadOnlyCollection<string> AttachmentNames { get; init; } = [];
    /// <summary>The model of an entity whose map entry names none, because the game's code picks it (Portal 2's doors and cubes).</summary>
    public Func<Entity, string?>? DefaultModel { get; init; }
    /// <summary>The skin the game's code gives a class whatever the map's "skin" says; null = it doesn't.</summary>
    public Func<Entity, int?>? DefaultSkin { get; init; }
    /// <summary>Collision of models from their .phy convex pieces, as in the game; false uses the visible triangles.</summary>
    public bool CollisionHulls { get; init; } = true;
    /// <summary>Collision: closed doors block the way. Off by default, since nothing opens them.</summary>
    public bool SolidDoors { get; init; }
    /// <summary>
    /// Maps with baked light: bake static props (and their collision) into one mesh per grid cell instead of a node each, cheapest models first, until this
    /// many triangles; the rest stay instances. INFRA maps hold 8000+ props and importers pay per node. 0 = never.
    /// </summary>
    public int MergeTriangles { get; init; }
    /// <summary>Put see-through materials on child nodes named <see cref="GltfMaterials.CutoutNode"/> etc. (<see cref="MeshParts"/>).</summary>
    public bool SplitTransparent { get; init; }
    /// <summary>Maps: split the world mesh on a grid of this many units so it can be culled; 0 = one mesh.</summary>
    public int SplitUnits { get; init; }

    /// <summary>Maps: baked vrad light (docs/lighting.md). <see cref="BakedLighting.None"/> keeps the PBR-only output.</summary>
    public BakedLighting Lighting { get; init; } = BakedLighting.None;
    /// <summary>Prefer FACES_HDR + LIGHTING_HDR when the map has them, as an HDR client does (<see cref="BspGeometry.LitFaces"/>).</summary>
    public bool LightingHdr { get; init; } = true;
    public LightStyleSelection LightStyles { get; init; } = LightStyleSelection.Initial;
    /// <summary>Multiplier on the decoded linear light before clamping/encoding (exposure).</summary>
    public float LightingScale { get; init; } = 1f;
    /// <summary>
    /// Baked light is divided by this so values above 1 (sunlight reaches 2-3) survive the 0-1 range of COLOR_0; whoever shows the file multiplies the
    /// lit materials by it again. The sky box isn't divided.
    /// </summary>
    public float LightHeadroom { get; init; } = 1f;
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
    IReadOnlyList<GltfLightingStats>? Lighting = null, int MorphTargets = 0, int Lights = 0,
    int CollisionTriangles = 0, MapSpawn? Spawn = null, float? Bottom = null, int BakedProps = 0);

/// <summary>Where players start: glTF-space feet position (meters) and the Source yaw.</summary>
public sealed record MapSpawn(float X, float Y, float Z, float Yaw);

/// <summary>
/// Source models and maps → glTF 2.0 (.glb) for Resonite's stock importer. Output is Y-up, right-handed, meters, counter-clockwise:
/// Source (x, y, z) → (x, z, -y) × scale. Models can carry sampled skeletal animations (<see cref="GltfExportOptions.Sequences"/>);
/// maps can carry baked light (<see cref="GltfExportOptions.Lighting"/>, off by default) and light entities. Never commit or share the output (game content).
/// </summary>
public sealed partial class GltfExporter
{
    readonly MountedFileSystem fs;
    readonly GltfExportOptions options;
    readonly GltfMaterials materials;
    readonly SceneBuilder scene = new();
    readonly Dictionary<string, MeshParts?> propMeshes = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, PropModel?> propModels = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> missingModels = new(StringComparer.OrdinalIgnoreCase);
    readonly List<string> warnings = [];
    readonly Dictionary<string, SampledSequence> animationInfo = new(StringComparer.Ordinal);
    readonly List<MapLighting> lightings = [];
    readonly MaterialBuilder fallback = new MaterialBuilder("missing").WithMetallicRoughnessShader().WithBaseColor(new Vector4(1, 0, 1, 1));
    int triangles, meshes, instances, morphTargets, lights, collisionTriangles;
    MapSpawn? spawn;
    float? bottom;

    sealed record PropModel(SourceModel Model, Vector3 Centre, float Size, int Triangles, IReadOnlyList<ModelGeometry> Geometry, Vector3 Mins, Vector3 Maxs);

    public GltfExporter(MountedFileSystem fs, GltfExportOptions? options = null)
    {
        this.fs = fs;
        this.options = options ?? new();
        materials = new GltfMaterials(fs, this.options);
    }

    /// <summary>Problems so far; <see cref="Save"/> returns them with the material warnings.</summary>
    public IReadOnlyList<string> PendingWarnings => warnings;
    /// <summary>What wasn't drawn as the game would; warnings aren't in it.</summary>
    public GapList Gaps => materials.Gaps;

    /// <summary>Materials that move by themselves, after <see cref="Save"/>.</summary>
    public IReadOnlyList<MaterialMotion> Motions(Func<byte[], string, string> store) => materials.Motions(store);
    /// <summary>What reflects, for hosts that draw it.</summary>
    public IReadOnlyList<MaterialHighlight> Highlights(Func<byte[], string, string> store) => materials.Highlights(store);
    public IReadOnlyList<MaterialShine> Shines(Func<byte[], string, string> store) => materials.Shines(store);

    /// <summary>Where the time went, after <see cref="Save"/>.</summary>
    public string Stages { get; private set; } = "";
    /// <summary>What the game's textures are like, and what became of them.</summary>
    public string TextureSizes => materials.Sizes();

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
        var clock = System.Diagnostics.Stopwatch.StartNew();
        materials.Pictures.Finish();
        var waited = clock.Elapsed.TotalSeconds;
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
        Stages = FormattableString.Invariant($"{materials.Decoding.Elapsed.TotalSeconds:0.0} s of it reading {materials.Pictures.Count} textures; {waited:0.0} s more until they were encoded, {clock.Elapsed.TotalSeconds - waited:0.0} s to write the file");
        return new(triangles, meshes, instances, model.LogicalMaterials.Count, model.LogicalImages.Count,
            [.. warnings, .. materials.Warnings.Distinct()], model.LogicalAnimations.Count, lightingStats.Count > 0 ? lightingStats : null, morphTargets, lights,
            collisionTriangles, spawn, bottom, bakedProps);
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
            if (StaticMesh<VertexTexture1>(model, Chosen(model, options.Bodygroup), mdlPath, options.Skin, fix, null) is not { } mesh) return false;
            mesh.AddTo(scene, new NodeBuilder(name));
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
        // See-through parts on their own nodes, as MeshParts does for rigid meshes.
        var skins = new SortedDictionary<string, MeshBuilder<VertexPositionNormal, VertexTexture1, VertexJoints4>>(StringComparer.Ordinal);
        VertexPositionNormal Geometry(ModelGeometry g, int i) =>
            new(Vector3.Transform(g.Vertices[i].Position, fix), SafeNormal(Vector3.TransformNormal(g.Vertices[i].Normal, fix)));
        foreach (var g in Chosen(model, options.Bodygroup))
            foreach (var m in g.Meshes)
            {
                if (MaterialFor(mats, m.Material) is not { } mat) continue;
                var node = options.SplitTransparent ? materials.BlendNode(mat) ?? "" : "";
                if (!skins.TryGetValue(node, out var skinned)) skins[node] = skinned = new(node.Length == 0 ? name : $"{node} {name}");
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
                    return new(Geometry(g, i), new VertexTexture1(Finite(materials.Uv(mat, v.UV))), new VertexJoints4(w));
                }
                for (var i = 0; i < m.Indices.Length; i += 3)
                {
                    prim.AddTriangle(Vert(m.Indices[i]), Vert(m.Indices[i + 2]), Vert(m.Indices[i + 1]));
                    triangles++;
                }
            }
        if (skins.Count == 0) { warnings.Add($"{mdlPath}: nothing to draw"); return false; }
        if (flexes)
            foreach (var skinned in skins.Values)
                morphTargets += GltfFlexes.Add(skinned, model.Mdl, Chosen(model, options.Bodygroup), Geometry, d => Vector3.TransformNormal(d, fix), d => Vector3.TransformNormal(d, fix), warnings, mdlPath);
        if (animate) AddAnimations(set!, mdlPath, nodes);
        foreach (var (node, skinned) in skins)
        {
            var instance = scene.AddSkinnedMesh(skinned, root.WorldMatrix, nodes);
            if (node.Length > 0) instance.WithName(node);
            meshes++; instances++;
        }
        return true;
    }

    /// <summary>
    /// Sequences → one glTF animation each (named after the sequence), translation + rotation keys for every bone at every source frame.
    /// Bones stay in Source space under the converting root, so the decoded local poses are written unchanged.
    /// </summary>
    internal static long MostKeys = 3_000_000; // about 60 MB in the file
    static readonly string[] Basics = ["ACT_IDLE", "ACT_WALK", "ACT_RUN", "ACT_CROUCHIDLE", "ACT_WALK_CROUCH", "ACT_JUMP"];

    void AddAnimations(ModelAnimations set, string mdlPath, NodeBuilder[] nodes)
    {
        warnings.AddRange(set.Warnings);
        var all = options.Sequences.Contains("*");
        var chosen = new List<VirtualSequence>();
        var unsupported = 0;
        // Standing, walking and running first, in case there are too many.
        static int Rank(VirtualSequence s) => Array.FindIndex(Basics, b => s.Sequence.Activity.Equals(b, StringComparison.OrdinalIgnoreCase)) is >= 0 and var i ? i : Basics.Length;
        if (all) chosen.AddRange(set.Sequences.OrderBy(Rank));
        long keys = 0;
        var (left, leftNames) = (0, new List<string>());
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
            // Five of six tracks don't change: their first and last key say it all.
            var moves = new (bool T, bool R)[nodes.Length];
            for (var j = 0; j < nodes.Length; j++)
            {
                var first = sampled.Frames[0][j];
                for (var f = 1; f < sampled.FrameCount && moves[j] != (true, true); f++)
                    moves[j] = (moves[j].T || sampled.Frames[f][j].Position != first.Position, moves[j].R || sampled.Frames[f][j].Rotation != first.Rotation);
            }
            var cost = moves.Sum(m => (long)(m.T ? sampled.FrameCount : 2) + (m.R ? sampled.FrameCount : 2));
            if (all && keys + cost > MostKeys) { left++; if (leftNames.Count < 8) leftNames.Add(vs.Name); continue; }
            keys += cost;
            for (var j = 0; j < nodes.Length; j++)
            {
                var t = nodes[j].UseTranslation(track);
                var r = nodes[j].UseRotation(track);
                for (var f = 0; f < sampled.FrameCount; f++)
                {
                    var (time, end) = (f / sampled.Fps, f == 0 || f == sampled.FrameCount - 1);
                    if (end || moves[j].T) t.SetPoint(time, sampled.Frames[f][j].Position, true);
                    if (end || moves[j].R) r.SetPoint(time, Quaternion.Normalize(sampled.Frames[f][j].Rotation), true);
                }
            }
            animationInfo[track] = sampled;
        }
        if (left > 0) warnings.Add($"{mdlPath}: too much animation for one file; {left} sequence(s) left out, such as {string.Join(", ", leftNames)}. Name those you want instead of *");
        if (unsupported > 0) warnings.Add($"{mdlPath}: {unsupported} unsupported sequence(s) skipped (delta/additive or stripped data; CLI `anim` lists why)");
    }

    /// <summary>Source model-space correction for a bind pose that isn't Z-up (identity otherwise, or with <see cref="GltfExportOptions.EnginePose"/> off).</summary>
    Matrix4x4 Upright(ModelAnimations? set, string mdlPath)
    {
        if (!options.EnginePose || set is null || ModelOrientation.Measure(set) is not { TiltsUp: true } o) return Matrix4x4.Identity;
        warnings.Add($"{mdlPath}: bind pose tilts {o.TiltDegrees:F0}° from sequence '{o.Sequence}' frame 0; exported upright in that placement (--bind-pose keeps the raw bind pose)");
        return o.Correction;
    }

    IEnumerable<ModelGeometry> Chosen(SourceModel model, int bodygroup) =>
        model.BuildGeometry().Where(g =>
        {
            var part = model.Mdl.BodyParts[g.BodyPartIndex];
            if (part.Models.Count == 0 || g.Meshes.Count == 0) return false;
            var wanted = bodygroup / Math.Max(1, part.Base) % part.Models.Count;
            // Some people have "no head" as the first choice, and the game's code picks one of the others.
            if (part.Name.Contains("head", StringComparison.OrdinalIgnoreCase) && part.Models[wanted].Meshes.Count == 0) wanted = part.Models.ToList().FindIndex(m => m.Meshes.Count > 0);
            return g.ModelIndex == wanted;
        }).Select(g => WithEyes(model, g));

    /// <summary>Gives eyeballs the coordinates their iris is projected with.</summary>
    ModelGeometry WithEyes(SourceModel model, ModelGeometry g)
    {
        var part = model.Mdl.BodyParts[g.BodyPartIndex].Models[g.ModelIndex];
        StudioVertex[]? vertices = null;
        foreach (var m in g.Meshes)
        {
            var mesh = part.Meshes[m.MeshIndex];
            if (EyeProjection.Of(model.Mdl, part, mesh) is not { } eye) continue;
            var names = Enumerable.Range(0, Math.Max(1, model.Mdl.SkinFamilies.Count)).Select(f => model.ResolveMaterials(fs, f)).Where(l => m.Material >= 0 && m.Material < l.Count).Select(l => l[m.Material]).Distinct().ToList();
            if (names.Count == 0 || !names.All(materials.IsEye)) continue; // some models have ordinary textures there
            var front = new List<(Vector2, Vector2)>();
            for (var i = 0; i + 2 < m.Indices.Length; i += 3)
            {
                var corners = new[] { g.Vertices[m.Indices[i]], g.Vertices[m.Indices[i + 1]], g.Vertices[m.Indices[i + 2]] };
                if (corners.All(c => Vector3.Dot(c.Normal, eye.Forward) > 0)) front.AddRange(corners.Select(c => (eye.Map(c.Position), c.UV)));
            }
            foreach (var n in names) materials.AddEye(n, new([.. front]));
            vertices ??= [.. g.Vertices];
            foreach (var i in m.Indices.Distinct()) vertices[i] = vertices[i] with { UV = eye.Map(vertices[i].Position) };
        }
        return vertices is null ? g : g with { Vertices = new(vertices) };
    }

    MaterialBuilder? MaterialFor(IReadOnlyList<string> mats, int skinRef) =>
        skinRef >= 0 && skinRef < mats.Count ? materials.Get(mats[skinRef]) : fallback;

    /// <summary>Geometry baked to glTF space as it is, without a skeleton. <paramref name="light"/> (model-space normal → COLOR_0) switches to the unlit materials.</summary>
    MeshParts<TM>? StaticMesh<TM>(SourceModel model, IEnumerable<ModelGeometry> geometry, string name, int skin, Matrix4x4 fix, Func<Vector3, Vector4>? light, Vector4? tint = null, Func<int, bool>? only = null)
        where TM : struct, IVertexMaterial
    {
        var mesh = new MeshParts<TM>(Path.GetFileNameWithoutExtension(name), materials, options.SplitTransparent);
        var mats = MaterialsOf(model, skin);
        var count = 0;
        foreach (var g in geometry)
            foreach (var m in g.Meshes)
            {
                if (only?.Invoke(m.Material) == false) continue;
                if ((light is null || m.Material < 0 || m.Material >= mats.Count ? MaterialFor(mats, m.Material) : PropSurface(mats[m.Material])) is not { } mat) continue;
                var fullbright = light is not null && m.Material >= 0 && m.Material < mats.Count && materials.IsUnlit(mats[m.Material]);
                var colour = m.Material >= 0 && m.Material < mats.Count ? TintOf(mats[m.Material], tint) : Vector4.One;
                var prim = mesh.UsePrimitive(mat);
                VertexBuilder<VertexPositionNormal, TM, VertexEmpty> Vert(int i)
                {
                    var v = g.Vertices[i];
                    var n = SafeNormal(Vector3.TransformNormal(v.Normal, fix));
                    return V<TM>(Pos(Vector3.Transform(v.Position, fix)), Dir(n), materials.Uv(mat, v.UV), (fullbright ? FullBright : light?.Invoke(n) ?? Vector4.One) * colour);
                }
                Add();
                if (light is null || lampLook || fullbright || m.Material < 0 || m.Material >= mats.Count) continue;
                foreach (var glow in materials.Shining(mats[m.Material]))
                {
                    (prim, fullbright) = (mesh.UsePrimitive(glow), true);
                    Add();
                }

                void Add()
                {
                    for (var i = 0; i + 2 < m.Indices.Length; i += 3)
                    {
                        prim.AddTriangle(Vert(m.Indices[i]), Vert(m.Indices[i + 2]), Vert(m.Indices[i + 1]));
                        count++;
                    }
                }
            }
        if (count == 0) return null;
        triangles += count; meshes++;
        return mesh;
    }

    /// <summary>
    /// A map model baked once per (model, skin, posed), or per light when <paramref name="light"/> is given.
    /// <paramref name="posed"/> = entity (engine pose), false = static prop (bind pose).
    /// </summary>
    MeshParts? PropMesh(string mdlPath, int skin, bool posed, PropLight? light, Vector3 origin, Vector3 angles, Vector3 scale, Vector3? lightingOrigin, string? sequence = null, Vector4? tint = null, int? moves = null, (string Name, Func<int, bool> Takes)? only = null)
    {
        if (Prop(mdlPath, posed, sequence) is not { } prop) return null;
        var key = $"{SourcePath.Normalize(mdlPath)}|{skin}|{posed}|{sequence}|{tint}|{only?.Name}";
        if (light is not null)
        {
            var made = light.Mesh(key, prop.Triangles, lightingOrigin ?? origin + Rotate(angles, prop.Centre * scale), origin, v => Rotate(angles, v),
                shade => StaticMesh<VertexColor1Texture1>(prop.Model, prop.Geometry, mdlPath, skin, Matrix4x4.Identity, shade, tint, only?.Takes), moves is not null, out var mean);
            if (moves is { } index && made is not null) movable[index] = new(prop.Centre * scale, mean);
            return made;
        }
        if (propMeshes.TryGetValue(key, out var cached)) return cached;
        return propMeshes[key] = StaticMesh<VertexTexture1>(prop.Model, prop.Geometry, mdlPath, skin, Matrix4x4.Identity, null, null, only?.Takes);
    }

    readonly Dictionary<int, MovableLight> movable = [];
    /// <summary>Characters and loose things of maps with baked light, by entity.</summary>
    public IReadOnlyDictionary<int, MovableLight> Movable => movable;
    /// <summary>The light of the last map, when something on it can move (<see cref="Movable"/>), and which light styles are on.</summary>
    public (BspTree Tree, Func<int, bool> StyleOn)? LightSource { get; private set; }
    /// <summary>The last map's light is the one made for automatic exposure; it has no other.</summary>
    public bool HdrLight { get; private set; }

    /// <summary>An entity's 'rendercolor' as a factor for COLOR_0; null = white. The shaders multiply with it in linear space (CBaseVSShader::ComputeModulationColor + GammaToLinear).</summary>
    /// <summary>
    /// Entirely see-through by its 'renderamt' (every mode but 0 minds that; glows aside), and nothing on the map ever changes it: panes that only light a room while the map is compiled
    /// (LIGHTS/WHITE005 in the windows of d1_trainstation_04, which stood there white).
    /// </summary>
    static bool IsClear(Entity e, EntityLump lump) => e.Get("renderamt") is { } amount && float.TryParse(amount, NumberStyles.Float, CultureInfo.InvariantCulture, out var a) && a <= 0 && e.Get("rendermode") is not (null or "" or "0" or "3" or "9")
        && (e.TargetName is not { } name || !lump.Entities.Any(x => x.Outputs.Any(o => o.Input.Equals("Alpha", StringComparison.OrdinalIgnoreCase) && o.Target.Equals(name, StringComparison.OrdinalIgnoreCase))));

    Vector4? RenderColor(Entity e)
    {
        return e.TryGetVector("rendercolor", out var c) ? RenderColor(c) : null;
    }

    Vector4? RenderColor(StaticProp p) => p.DiffuseModulation == 0 ? null : RenderColor(new Vector3(p.Color.R, p.Color.G, p.Color.B));

    Vector4? RenderColor(Vector3 c)
    {
        if (c == new Vector3(255)) return null;
        float To(float v) => MathF.Pow(Math.Clamp(v / 255, 0, 1), options.VertexColorsSrgb ? 1 : 2.2f);
        return new(To(c.X), To(c.Y), To(c.Z), 1);
    }

    Vector4 TintOf(string material, Vector4? tint) => tint is { } t && materials.TakesTint(material) ? t : Vector4.One;

    string? ModelKey(Entity e) => e.Get("model") is { Length: > 0 } m ? m : options.DefaultModel?.Invoke(e);

    /// <summary>The sequence an entity starts in, when it isn't the model's first.</summary>
    string? DefaultAnim(Entity e) => e.Get("DefaultAnim") is { Length: > 0 } a ? a : IsCharacter(e) ? IdleActivity : null;

    /// <summary>A map model with geometry; missing ones are reported once.</summary>
    PropModel? Prop(string mdlPath, bool posed, string? sequence = null)
    {
        var key = $"{SourcePath.Normalize(mdlPath)}|{posed}|{sequence}";
        if (propModels.TryGetValue(key, out var cached)) return cached;
        PropModel? result = null;
        try
        {
            var model = SourceModel.Load(fs, mdlPath);
            if (model is null) { if (missingModels.Add(SourcePath.Normalize(mdlPath))) warnings.Add($"{mdlPath}: not found"); }
            else if (model.HasGeometry)
            {
                Vector3 min = new(float.MaxValue), max = new(float.MinValue);
                var count = 0;
                IReadOnlyList<ModelGeometry> geometry = [.. Chosen(model, 0)];
                if (posed && options.EnginePose && ModelPose.Skinning(ModelAnimations.Load(fs, model.Mdl, mdlPath), sequence) is { } pose) geometry = ModelPose.Apply(geometry, pose);
                foreach (var g in geometry)
                {
                    foreach (var v in g.Vertices) { min = Vector3.Min(min, v.Position); max = Vector3.Max(max, v.Position); }
                    count += g.Meshes.Sum(m => m.Indices.Length / 3);
                }
                if (count > 0) result = new(model, (min + max) / 2, MathF.Max(max.X - min.X, MathF.Max(max.Y - min.Y, max.Z - min.Z)), count, geometry, min, max);
            }
        }
        catch (InvalidDataException e) { warnings.Add($"{mdlPath}: {e.Message}"); }
        return propModels[key] = result;
    }

    /// <summary>Middle of a map model's bounds in its own space, if it was loaded.</summary>
    public Vector3? ModelCentre(string mdlPath) => propModels.GetValueOrDefault($"{SourcePath.Normalize(mdlPath)}|True|")?.Centre;

    /// <summary>Bounds of an entity's model in its own space, as posed on the map, if it was loaded.</summary>
    public (Vector3 Mins, Vector3 Maxs)? ModelBounds(Entity e) =>
        ModelKey(e) is { } key && key[0] != '*' && propModels.GetValueOrDefault($"{SourcePath.Normalize(key)}|True|{DefaultAnim(e)}") is { } p ? (p.Mins, p.Maxs) : null;

    // ---- maps ----

    /// <summary>Adds a map: world brushes, displacements, brush entities, static props and model entities. Mounts the map's pakfile while reading.</summary>
    public bool AddMap(string mapPath)
    {
        var bsp = BspFile.Load(fs, mapPath);
        if (bsp is null) { warnings.Add($"{mapPath}: not found"); return false; }
        using var pak = BspPakfileProvider.MountMap(fs, mapPath);
        var g = BspGeometry.Read(bsp);
        for (var i = 0; i < g.TexDatas.Length; i++)
            if (g.TexDatas[i] is { Width: <= 0 } or { Height: <= 0 } && materials.MappingSize(g.TexDatas[i].Name) is var (wide, high)) g.TexDatas[i] = g.TexDatas[i] with { Width = wide, Height = high };
        var mapName = Path.GetFileNameWithoutExtension(mapPath);
        var root = new NodeBuilder(mapName);

        EntityLump? lump = null;
        try { lump = LooseStatics.Load(fs, mapPath, options.LooseStatics); }
        catch (InvalidDataException e) { warnings.Add($"{mapPath} entities: {e.Message}"); }

        var disps = options.Displacements && g.DispInfoCount > 0 ? BspDisplacements.Read(bsp) : null;
        MapLighting? light = null;
        ownLamps = [];
        if (options.Lighting != BakedLighting.None)
        {
            Lamps = options.EntityNodes && options.Lighting == BakedLighting.VertexColors && lump is not null ? FindLamps(lump) : [];
            ownLamps = options.EntityNodes && options.Lighting == BakedLighting.VertexColors && lump is not null ? FindOwnLamps(lump) : [];
            Lamps = [.. Lamps, .. ownLamps.Where(l => l.Switched).Select(l => l.Style)];
            light = new MapLighting(g, lump, mapName, options, materials, Lamps);
            lightings.Add(light);
            if (options.Lighting == BakedLighting.Atlas) light.Pack(AtlasCandidates(g, disps));
        }

        BspTree? tree = null;
        if (options.Collision || options.Skybox || options.Glows || (light is not null && options.PropLighting))
            try { tree = BspTree.Read(bsp, g, options.LightingHdr); }
            catch (InvalidDataException e) { warnings.Add($"{e.Message}; no collision, prop light or 3D sky"); }
        if (tree is not null && ownLamps.Count > 0) tree.Lights = [.. tree.Lights, .. ownLamps.SelectMany(l => l.Lights)];
        if (options.Shine && light is not null) FindReflections(bsp, g, mapName, light.IsHdr, root);
        var sky = options.Skybox && tree is not null ? SkyRoom.Find(tree, lump) : null;
        var skyRoot = sky is null ? null : Placed(root, "3d skybox", Matrix4x4.CreateScale(sky.Scale) with { Translation = -Pos(sky.Origin) * sky.Scale });
        spawn = PlayerStart(lump);
        var drawn = DrawnBounds(g, disps, sky);
        if (drawn.Min.Z <= drawn.Max.Z) bottom = MathF.Min(spawn?.Y ?? float.MaxValue, drawn.Min.Z * options.Scale);
        if (options.Collision && spawn is { } start) AddMarkers(start, drawn.Min.Z, root);

        var worldRoot = root.CreateNode("world");
        var surfaces = options.WaterMirrors ? FindMirrors(g, lump, sky) : [];
        AddMirrors(g, surfaces, light, root);
        var mirrored = surfaces.SelectMany(w => w.Faces).Select(f => f.Face).ToHashSet();
        foreach (var (cell, mesh) in WorldMeshes(g, $"{mapName}_world", light, disps, sky, Decals(bsp, g, lump), mirrored))
        {
            mesh.AddTo(scene, cell.Length == 0 ? worldRoot : cell == SkyCell ? skyRoot!.CreateNode("sky world") : worldRoot.CreateNode($"world {cell}"));
            meshes++; instances++;
        }
        if (light is not null) AddWorldLamps(g, mapName, light, disps, sky, mirrored, worldRoot);
        var props = light is not null && options.PropLighting && tree is { HasLight: true } ? new PropLight(tree, light, options) : null;
        if (light is not null && options.PropLighting && tree is { HasLight: false }) warnings.Add($"{mapName}: no light data for props, so they're full-bright");

        var limp = options.Fall is not null && options.EntityNodes && options.ModelEntities && options.EnginePose && tree is not null && lump?.Entities.Any(IsLimp) == true;
        if (lump is not null)
        {
            if (options.EntityNodes) StartEntityNodes(lump, sky, skyRoot, root);
            AddNamedDecals(g, disps, light, lump);
            AddSwitchedOverlays(g, disps, light);
            AddPanels(lump);
            var brushRoot = root.CreateNode("brush entities");
            var modelRoot = root.CreateNode("model entities");
            AddCarriedDecals(g, light, brushRoot);
            var curtains = Curtains(lump);
            foreach (var e in lump.Entities)
            {
                if (ModelKey(e) is not { Length: > 0 } modelKey || curtains.Contains(e.Index) || limp && IsLimp(e)) continue;
                var hidden = e.Get("rendermode") == "10" || IsClear(e, lump);
                if (hidden && modelKey[0] == '*') continue;
                e.TryGetVector("origin", out var origin);
                e.TryGetVector("angles", out var angles);
                var label = e.TargetName is { } tn ? $"{e.ClassName} {tn}" : e.ClassName;
                if (modelKey[0] == '*')
                {
                    if (!options.BrushEntities || !int.TryParse(modelKey.AsSpan(1), out var index) || index <= 0 || index >= g.Models.Count) continue;
                    if (AddBrushLooks(e, g, index, () => MapMesh(g, index, $"{mapName}_{modelKey}", light, RenderColor(e), mirrored))) continue;
                    if (MapMesh(g, index, $"{mapName}_{modelKey}", light, RenderColor(e), mirrored) is not { } mesh) continue;
                    mesh.AddTo(scene, options.EntityNodes ? EntityNode(e) : Placed(sky?.Contains(origin) == true ? skyRoot! : brushRoot, label, Placement(origin, angles, Vector3.One)));
                    meshes++; instances++;
                    if (light is not null && Lamps.Count > 0) AddBrushLamps(g, index, $"{mapName}_{modelKey}", light, RenderColor(e), mirrored, EntityNode(e));
                }
                else if (options.ModelEntities && modelKey.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase))
                {
                    var skin = options.DefaultSkin?.Invoke(e) ?? (int.TryParse(e.Get("skin"), out var sk) ? sk : 0);
                    var scale = float.TryParse(e.Get("modelscale"), NumberStyles.Float, CultureInfo.InvariantCulture, out var ms) && ms > 0 ? ms : 1f;
                    if (IsCharacter(e) ? !hidden && AddCharacter(e, modelKey, skin, props, origin, angles, new Vector3(scale)) :
                        AddAnimatedProp(e, modelKey, skin, props, origin, angles, new Vector3(scale), hidden) || hidden) continue;
                    if (hidden) continue;
                    var changes = AddSkinnedProp(e, modelKey, skin, props, origin, angles, new Vector3(scale));
                    if (!changes)
                    {
                        if (PropMesh(modelKey, skin, true, props, origin, angles, new Vector3(scale), null, DefaultAnim(e), RenderColor(e), options.EntityNodes && options.Physics && IsLoose(e) ? e.Index : null) is not { } mesh) continue;
                        mesh.AddTo(scene, options.EntityNodes ? EntityNode(e) : Placed(sky?.Contains(origin) == true ? skyRoot! : modelRoot, label, Placement(origin, angles, new Vector3(scale))));
                    }
                    instances++;
                    if (props is not null && Lamps.Count > 0 && !movable.ContainsKey(e.Index) && Prop(modelKey, true, DefaultAnim(e)) is { } shape) AddPropLamps(props, shape, modelKey, skin, origin, angles, new Vector3(scale), RenderColor(e), EntityNode(e));
                }
            }
        }

        if (options.Decals && lump is not null) AddRopes(lump, props, sky, skyRoot, root);
        if (options.Lights && lump is not null) AddLights(lump, root.CreateNode("lights"));

        StaticPropLump? staticProps = null;
        if (options.StaticProps)
        {
            try { staticProps = StaticPropLump.Read(bsp); }
            catch (InvalidDataException e) { warnings.Add($"{mapPath} static props: {e.Message}"); }
            if (staticProps is not null)
            {
                if (lump is not null) LooseStatics.TakeOut(staticProps, options.LooseStatics);
                var propRoot = root.CreateNode("static props");
                var merged = props is null ? [] : MergeProps(staticProps, props, light!.IsHdr, sky, skyRoot, propRoot);
                for (var i = 0; i < staticProps.Props.Length; i++)
                {
                    var p = staticProps.Props[i];
                    if (merged.Contains(i) || (p.Flags & StaticProp.FlagNoDraw) != 0) continue;
                    var name = staticProps.ModelName(p);
                    var scale = p.Scale == Vector3.Zero ? Vector3.One : p.Scale;
                    if (name.Length == 0 || PropMesh(name, p.Skin, false, props, p.Origin, p.Angles, scale,
                        (p.Flags & StaticProp.FlagUseLightingOrigin) != 0 ? p.LightingOrigin : null, tint: RenderColor(p)) is not { } mesh) continue;
                    mesh.AddTo(scene, Placed(sky?.Contains(p.Origin) == true ? skyRoot! : propRoot, Path.GetFileNameWithoutExtension(name), Placement(p.Origin, p.Angles, scale)));
                    instances++;
                }
            }
        }

        Projected = [];
        if (light is not null && lump is not null && options.EntityNodes && options.Lighting == BakedLighting.VertexColors) AddProjected(lump, g, light, tree, disps, staticProps, sky, worldRoot);
        if (light is not null && lump is not null && tree is not null && ownLamps.Count > 0) AddOwnLamps(lump, g, light, tree, disps, sky, worldRoot);
        if (options.Glows && lump is not null) AddGlows(lump, tree, sky, root, staticProps);
        if (options.Collision && tree is not null) AddCollision(g, tree, lump, disps, staticProps, sky, root.CreateNode(CollisionNode));
        if (tree is not null && lump is not null && (options.Collision && options.Physics && options.EntityNodes || limp))
        {
            var solids = ReadSolids(g, tree, lump, disps, staticProps, sky, limp, BspPhysics.Masses(bsp), out var loose);
            if (loose && options.Collision && options.Physics && options.EntityNodes) Solids = solids;
            if (limp) AddRagdolls(lump, solids!, props, sky);
        }
        HdrLight = light?.IsHdr == true;
        if ((movable.Count > 0 || HdrLight && options.EntityNodes) && tree is not null && light is not null) LightSource = (tree, s => light.StyleOn(s) || Lamps.Contains(s));
        if (options.Skybox) AddSkyBox(lump?.Entities.FirstOrDefault(e => e.ClassName.Equals("worldspawn", StringComparison.OrdinalIgnoreCase))?.Get("skyname"), g, sky, drawn, lump, root);
        return true;
    }

    /// <summary>
    /// func_areaportalwindow borrows the brush it names: a black cover for a doorway, seen only from afar so that the rooms behind needn't be drawn. Up close it fades to
    /// "TranslucencyLimit". Here the rooms are always drawn, so it's left out unless it would stay mostly visible.
    /// </summary>
    static HashSet<int> Curtains(EntityLump lump)
    {
        var named = lump.Entities.Where(e => e.ClassName.Equals("func_areaportalwindow", StringComparison.OrdinalIgnoreCase)
            && !(float.TryParse(e.Get("TranslucencyLimit"), NumberStyles.Float, CultureInfo.InvariantCulture, out var least) && least >= 0.5f)).Select(e => e.Get("target")).OfType<string>().Where(t => t.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return named.Count == 0 ? [] : [.. named.Select(n => lump.Entities.FirstOrDefault(e => n.Equals(e.TargetName, StringComparison.OrdinalIgnoreCase))).OfType<Entity>().Select(e => e.Index)];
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
    /// Drawn faces of one brush model, one primitive per material, in the model's local space. Null when nothing is drawn. Without lighting the vertices
    /// carry TEXCOORD_0 only (the pre-lighting output); with it they add COLOR_0.
    /// </summary>
    /// <param name="tint">The entity's 'rendercolor'; the engine draws brush models with it too (INFRA's grey sheets of mist are white without it).</param>
    MeshParts? MapMesh(BspGeometry g, int modelIndex, string name, MapLighting? light, Vector4? tint, HashSet<int> without) =>
        (light is null && tint is null ? MapMeshes<VertexTexture1>(g, modelIndex, name, null, null, _ => "", without: without) : MapMeshes<VertexColor1Texture1>(g, modelIndex, name, light, null, _ => "", without: without, tint: tint))
            .Select(m => m.Mesh).FirstOrDefault();

    /// <summary>The world and its displacements by grid cell ("" when not split), with the 3D sky room's faces under <see cref="SkyCell"/>.</summary>
    IEnumerable<(string Cell, MeshParts Mesh)> WorldMeshes(BspGeometry g, string name, MapLighting? light, BspDisplacements? disps, SkyRoom? sky, IReadOnlyList<DecalQuad> decals, HashSet<int>? without)
    {
        string Cell(Vector3 p) => sky?.Contains(p) == true ? SkyCell
            : options.SplitUnits <= 0 ? "" : $"{(int)MathF.Floor(p.X / options.SplitUnits)} {(int)MathF.Floor(p.Y / options.SplitUnits)}";
        return light is null ? MapMeshes<VertexTexture1>(g, 0, name, null, disps, Cell, decals, without) : MapMeshes<VertexColor1Texture1>(g, 0, name, light, disps, Cell, decals, without);
    }

    List<(string Cell, MeshParts Mesh)> MapMeshes<TM>(BspGeometry g, int modelIndex, string name, MapLighting? light, BspDisplacements? disps, Func<Vector3, string> cell, IReadOnlyList<DecalQuad>? decals = null, HashSet<int>? without = null, Vector4? tint = null)
        where TM : struct, IVertexMaterial
    {
        var found = new Dictionary<string, MeshParts<TM>>(StringComparer.Ordinal);
        MeshParts<TM> At(Vector3 p)
        {
            var key = cell(p);
            return found.TryGetValue(key, out var m) ? m : found[key] = new(key.Length == 0 ? name : $"{name} {key}", materials, options.SplitTransparent);
        }
        var (first, faces) = (g.Models[modelIndex].FirstFace, g.Models[modelIndex].NumFaces);
        triangles += BrushFaces(g, Enumerable.Range(first, faces).Where(f => without?.Contains(f) != true), At, light, tint);
        if (disps is not null) triangles += AddDisplacements(g, disps, At, light);
        if (decals is { Count: > 0 }) triangles += AddDecals(g, disps, decals, At, light);
        return found.Select(m => (m.Key, (MeshParts)m.Value)).ToList();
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
        if (light.Lamp is not null) return (materials.GetLamp(name), false);
        if (options.Lighting == BakedLighting.Atlas && light.IsLit(face) && textureUv() is { } map && light.AtlasMaterial(face, name, map) is { } atlas) return (atlas, true);
        return (materials.GetBaked(name), false);
    }

    int BrushFaces<TM>(BspGeometry g, IEnumerable<int> faces, Func<Vector3, MeshParts<TM>> meshAt, MapLighting? light, Vector4? tint = null) where TM : struct, IVertexMaterial
    {
        var count = 0;
        foreach (var fi in faces)
        {
            if (fi >= g.Faces.Length) break;
            var face = g.Faces[fi];
            if (!g.IsDrawn(face) || light is { Lamp: not null } && !light.Shines(fi)) continue;
            var ti = g.TexInfos[face.TexInfo];
            if (ti.TexData < 0 || ti.TexData >= g.TexDatas.Length) continue;
            var td = g.TexDatas[ti.TexData];
            var index = fi;
            var (mat, atlas) = FaceMaterial(fi, Dress(td.Name), light, () => light!.BrushLuxelToWorld(index) is { } world ? l => materials.Uv(materials.GetBaked(td.Name), TexCoord(ti, td, world(l))) : null);
            var colour = TintOf(td.Name, tint);
            if (mat is null) continue;
            var plane = g.Planes[face.PlaneNum];
            var normal = Dir(plane.Normal); // planenum is already the front plane; side = planenum & 1 (vbsp writebsp.cpp EmitFace)
            var verts = g.FaceVertices(face);
            // A mirror cuts the world off at the water's height. The surface that faces down there lies right on the cut, and some of its triangles got into the picture.
            var lower = options.WaterMirrors && plane.Normal.Z < -0.999f && materials.IsWater(td.Name) ? new Vector3(0, 0, -UndersideDrop) : default;
            var mesh = meshAt(verts.Aggregate(Vector3.Zero, (sum, v) => sum + g.Vertices[v]) / Math.Max(1, verts.Length) + plane.Normal);
            var prim = mesh.UsePrimitive(mat);
            // Maps lay a camera's picture out anywhere on an endless grid, and a host may not repeat what a camera films: move it to the first tile.
            var tile = default(Vector2);
            if (materials.IsScreen(mat) && verts.Length > 0)
            {
                var uvs = verts.Select(v => materials.Uv(mat, TexCoord(ti, td, g.Vertices[v]))).ToList();
                tile = new(MathF.Floor((uvs.Min(t => t.X) + uvs.Max(t => t.X)) / 2), MathF.Floor((uvs.Min(t => t.Y) + uvs.Max(t => t.Y)) / 2));
            }
            var grain = light is null || light.Lamp is not null || atlas ? null : materials.Large(td.Name);
            var built = new VertexBuilder<VertexPositionNormal, TM, VertexEmpty>[verts.Length];
            for (var k = 0; k < verts.Length; k++)
            {
                var p = g.Vertices[verts[k]];
                var luxel = light?.BrushLuxel(fi, p) ?? default;
                built[k] = atlas ? V<TM>(Pos(p), normal, light!.AtlasUv(fi, luxel), colour)
                    : V<TM>(Pos(p + lower), normal, materials.Uv(mat, TexCoord(ti, td, p)) - tile, Grained((light?.VertexColor(fi, luxel) ?? Vector4.One) * colour, k));
            }
            var tris = g.TriangulateFace(face);
            Add();
            if (light is null || light.Lamp is not null || materials.Shining(Dress(td.Name)) is not { Count: > 0 } shining) continue;
            for (var k = 0; k < verts.Length; k++) built[k] = V<TM>(Pos(g.Vertices[verts[k]]), normal, materials.Uv(mat, TexCoord(ti, td, g.Vertices[verts[k]])), FullBright * colour);
            foreach (var glow in shining) { prim = mesh.UsePrimitive(glow); Add(); }

            Vector4 Grained(Vector4 c, int k)
            {
                if (grain is null) return c;
                Vector2 At(int i) => materials.Uv(mat, TexCoord(ti, td, g.Vertices[verts[i]]));
                return Times(c, grain.At(At(k), Vector2.Distance(At(k), At((k + 1) % verts.Length))));
            }

            void Add()
            {
                for (var i = 0; i + 2 < tris.Length; i += 3)
                {
                    prim.AddTriangle(built[tris[i]], built[tris[i + 2]], built[tris[i + 1]]);
                    count++;
                }
            }
        }
        return count;
    }

    /// <summary>Light in COLOR_0 times something linear.</summary>
    Vector4 Times(Vector4 colour, Vector3 by)
    {
        if (options.VertexColorsSrgb) by = new(MathF.Pow(by.X, 1 / 2.2f), MathF.Pow(by.Y, 1 / 2.2f), MathF.Pow(by.Z, 1 / 2.2f));
        return Vector4.Min(colour * new Vector4(by, 1), Vector4.One);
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

    int AddDisplacements<TM>(BspGeometry g, BspDisplacements disps, Func<Vector3, MeshParts<TM>> meshAt, MapLighting? light, Vector4? tint = null) where TM : struct, IVertexMaterial
    {
        var count = 0;
        for (var d = 0; d < disps.Infos.Length; d++)
        {
            DisplacementSurface s;
            try { s = disps.Tessellate(g, d); }
            catch (InvalidDataException e) { warnings.Add($"displacement {d}: {e.Message}"); continue; }
            var fi = s.Info.MapFace;
            var face = g.Faces[fi];
            if (face.TexInfo < 0 || face.TexInfo >= g.TexInfos.Length || light is { Lamp: not null } && !light.Shines(fi)) continue;
            var ti = g.TexInfos[face.TexInfo];
            if (ti.TexData < 0 || ti.TexData >= g.TexDatas.Length) continue;
            var td = g.TexDatas[ti.TexData];
            var (mat, atlas) = FaceMaterial(fi, td.Name, light, () => { var world = light!.DispLuxelToWorld(fi, s.Corners); return l => materials.Uv(materials.GetBaked(td.Name), TexCoord(ti, td, world(l))); });
            if (mat is null) continue;

            // Smooth normals from the tessellated triangles (clockwise in Source space, so the front normal is (c - a) x (b - a)).
            var normals = new Vector3[s.Positions.Length];
            for (var i = 0; i + 2 < s.Indices.Length; i += 3)
            {
                int a = s.Indices[i], b = s.Indices[i + 1], c = s.Indices[i + 2];
                var n = Vector3.Cross(s.Positions[c] - s.Positions[a], s.Positions[b] - s.Positions[a]);
                normals[a] += n; normals[b] += n; normals[c] += n;
            }
            // What a large $detail does to the light of each post.
            var grain = light is null || light.Lamp is not null || atlas ? null : materials.Large(td.Name);
            var apart = s.Resolution < 2 ? 0 : Vector2.Distance(TexCoord(ti, td, s.FlatPositions[0]), TexCoord(ti, td, s.FlatPositions[1]));
            Vector4 Grained(Vector4 colour, int k) => grain is null ? colour : Times(colour, grain.At(materials.Uv(mat, TexCoord(ti, td, s.FlatPositions[k])), apart));
            var built = new VertexBuilder<VertexPositionNormal, TM, VertexEmpty>[s.Positions.Length];
            for (var k = 0; k < built.Length; k++)
            {
                var luxel = light?.DispLuxel(fi, k / s.Resolution, k % s.Resolution, s.Resolution) ?? default;
                built[k] = atlas ? V<TM>(Pos(s.Positions[k]), Dir(normals[k]), light!.AtlasUv(fi, luxel), Vector4.One)
                    : V<TM>(Pos(s.Positions[k]), Dir(normals[k]), materials.Uv(mat, TexCoord(ti, td, s.FlatPositions[k])), Grained(light?.VertexColor(fi, luxel) ?? Vector4.One, k));
            }
            var mesh = meshAt((s.Corners[0] + s.Corners[1] + s.Corners[2] + s.Corners[3]) / 4 + g.Planes[face.PlaneNum].Normal);
            var prim = mesh.UsePrimitive(mat);
            for (var i = 0; i + 2 < s.Indices.Length; i += 3)
            {
                prim.AddTriangle(built[s.Indices[i]], built[s.Indices[i + 2]], built[s.Indices[i + 1]]);
                count++;
            }
            if (light is null || light.Lamp is not null || !options.TerrainLayers || !s.Alphas.Any(a => a > 0) || materials.GetSecondLayer(td.Name) is not { } second) continue;
            var pattern = materials.PatternLayers(td.Name);
            // Where nothing but the second texture shows, one layer is enough.
            bool Whole(int a, int b, int c) => s.Alphas[a] > 0.999f && s.Alphas[b] > 0.999f && s.Alphas[c] > 0.999f;
            Layer(second, 0, 1, pattern.Count == 0 ? (_, _, _) => true : Whole);
            foreach (var step in pattern) Layer(step.Material, step.From, step.To, (a, b, c) => !Whole(a, b, c));

            void Layer(MaterialBuilder over, float from, float to, Func<int, int, int, bool> takes)
            {
                float Weight(int k) => Math.Clamp((s.Alphas[k] - from) / (to - from), 0, 1);
                var made = false;
                for (var i = 0; i + 2 < s.Indices.Length; i += 3)
                {
                    int a = s.Indices[i], b = s.Indices[i + 1], c = s.Indices[i + 2];
                    if (Weight(a) + Weight(b) + Weight(c) <= 0 || !takes(a, b, c)) continue;
                    if (!made)
                    {
                        for (var k = 0; k < built.Length; k++)
                        {
                            var colour = Grained(light.VertexColor(fi, light.DispLuxel(fi, k / s.Resolution, k % s.Resolution, s.Resolution)), k);
                            built[k] = V<TM>(Pos(s.Positions[k] + SafeNormal(normals[k]) * (DecalLift / 2)), Dir(normals[k]), materials.Uv(over, TexCoord(ti, td, s.FlatPositions[k])), colour with { W = Weight(k) });
                        }
                        made = true;
                    }
                    mesh.UsePrimitive(over).AddTriangle(built[a], built[c], built[b]);
                    count++;
                }
            }
        }
        return count;
    }
}
