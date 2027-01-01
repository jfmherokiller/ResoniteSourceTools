using System.Numerics;
using SharpGLTF.Geometry;
using SharpGLTF.Geometry.VertexTypes;
using SharpGLTF.Scenes;
using SourceEntities;
using SourceFormats.Models;
using SourceFs;

namespace SourceGltf;

/// <summary>
/// Characters: one skinned mesh over flat bones. The bones are the "source bone N" nodes that animated props have too, at the place the idle pose puts them and
/// unrotated, so the same clips move both. Importers find a mesh's bones by name in the whole file, so here the names end in the entity's number.
/// </summary>
public sealed partial class GltfExporter
{
    /// <summary>The mesh's node, followed by the entity's lump index; see-through parts have their blending in front.</summary>
    public const string CharacterNode = "source character ";

    /// <summary>In front of <see cref="CharacterNode"/>: the part with <see cref="GltfExportOptions.EntityFaces"/>.</summary>
    public const string FaceNode = "source face ";

    /// <summary>What a character does until a script says otherwise.</summary>
    const string IdleActivity = "ACT_IDLE";

    int characters;
    /// <summary>Skinned characters in the file.</summary>
    public int Characters => characters;

    bool IsCharacter(Entity e) => options.IsCharacter?.Invoke(e) == true;

    /// <summary>Clips of one character model, made once: every bone that moves a vertex or carries an attachment.</summary>
    /// <param name="all">Everything anyone with this model may wear.</param>
    PropRig? CharacterRig(string mdl, PropModel prop, IReadOnlyList<ModelGeometry> all, ModelAnimations animations, IReadOnlyCollection<string> sequences)
    {
        var set = $"{SourcePath.Normalize(mdl)}|character|{string.Join(',', sequences.Order(StringComparer.OrdinalIgnoreCase))}".ToLowerInvariant();
        if (rigs.TryGetValue(set, out var known)) return known;
        rigs[set] = null;
        var model = prop.Model.Mdl;
        // npc_furniture plays scripts on models that never stand about: the arms of the Citadel, and bare bones that carry a camera or a van.
        if ((animations.FindOrActivity(IdleActivity) ?? animations.Sequences.FirstOrDefault()) is not { } idle) { warnings.Add($"{mdl}: no animations"); return null; }
        Matrix4x4[] rest;
        try { rest = ModelPose.Bones(model, animations.SampleFrame(idle, 0)); }
        catch (Exception e) when (e is InvalidDataException or UnsupportedAnimationException or ArgumentOutOfRangeException) { warnings.Add($"{mdl}: idle animation can't be read: {e.Message}"); return null; }
        var attachments = Points(model, sequences.Select(n => animations.FindOrActivity(n.Split('+')[0])).OfType<VirtualSequence>().Select(q => q.Sequence), rest.Length);
        var used = new SortedSet<int>(attachments.Select(a => a.Bone));
        foreach (var v in all.SelectMany(g => g.Vertices))
            foreach (var (bone, weight) in Weights(v, rest.Length)) if (weight > 0) used.Add(bone);
        int[] bones = [.. used];
        foreach (var name in sequences)
        {
            try
            {
                if (name.Equals(Collapse, StringComparison.OrdinalIgnoreCase))
                {
                    if (CollapseClip(set, mdl, model, rest, bones) is not { } falls) continue; // then they just vanish
                    lengths[(SourcePath.Normalize(mdl), name.ToLowerInvariant())] = (falls.Duration, false, default, 0, [], []);
                    clips.Add(falls);
                    continue;
                }
                if ((options.Scenes?.Invoke(name) is { } played ? GestureLayers.Bake(animations, played.Body, played.Gait) : animations.SampleNamed(name)) is not { } sampled)
                {
                    if (options.Scenes?.Invoke(name) is null) warnings.Add($"{mdl}: no sequence '{name}'"); // the parts of a scene are reported by themselves
                    continue;
                }
                var (travel, turn) = sampled.Movement is [.., var last] ? last : default;
                lengths[(SourcePath.Normalize(mdl), name.ToLowerInvariant())] = Events(sampled, model, mdl, rest) is var (told, cues) ? (sampled.Duration, sampled.Looping, travel, turn, told, cues) : default;
                clips.Add(Clip(set, name, sampled, model, rest, bones));
            }
            catch (Exception e) when (e is InvalidDataException or UnsupportedAnimationException or ArgumentOutOfRangeException) { warnings.Add($"{mdl}: sequence '{name}' can't be played: {e.Message}"); }
        }
        return rigs[set] = new(set, rest, bones, attachments);
    }

    /// <summary>Up to three bones with weights that add up to one.</summary>
    static (int Bone, float Weight)[] Weights(in StudioVertex v, int bones)
    {
        var n = Math.Clamp(v.BoneCount, 1, 3);
        var found = new (int, float)[n];
        float sum = 0;
        for (var k = 0; k < n; k++) sum += MathF.Max(0, v.Weights[k]);
        for (var k = 0; k < n; k++)
            found[k] = (Math.Min(k switch { 0 => v.Bone0, 1 => v.Bone1, _ => v.Bone2 }, bones - 1), sum > 1e-6f ? MathF.Max(0, v.Weights[k]) / sum : k == 0 ? 1 : 0);
        return found;
    }

    /// <summary>False when the model can't be animated: it's then a statue in its idle pose.</summary>
    bool AddCharacter(Entity e, string mdl, int skin, PropLight? light, Vector3 origin, Vector3 angles, Vector3 scale)
    {
        if (!options.EntityNodes || !options.SkinnedCharacters || options.EntitySequences?.Invoke(e) is not { Count: > 0 } sequences) return false;
        // The bind pose, which is what the weights are made for.
        var prop = Prop(mdl, false);
        if (prop is null && !missingModels.Contains(SourcePath.Normalize(mdl)))
            try { prop = SourceModel.Load(fs, mdl) is { } bare ? new(bare, default, 0, 0, [], default, default) : null; }
            catch (InvalidDataException) { } // Prop reported it
        if (prop is null) return false;
        var bind = prop.Model.Mdl.Bones;
        wardrobe ??= new(fs);
        var outfit = wardrobe.For(mdl, e.Get("customization"), e.Index);
        var all = outfit is null ? prop.Geometry : Everything(mdl, prop.Model);
        if (outfit is not null) prop = Dressed(mdl, prop, outfit);
        NoteHead(mdl, prop);
        if (!characterAnimations.TryGetValue(SourcePath.Normalize(mdl), out var animations)) characterAnimations[SourcePath.Normalize(mdl)] = animations = ModelAnimations.Load(fs, prop.Model.Mdl, mdl);
        if (CharacterRig(mdl, prop, all, animations, sequences) is not { } rig) return false;

        var node = EntityNode(e);
        var joints = new (NodeBuilder Joint, Matrix4x4 InverseBind)[rig.Bones.Length];
        var index = new Dictionary<int, int>();
        // Source axes and units → glTF's, for matrices of row vectors.
        var s = options.Scale;
        Matrix4x4 to = new(s, 0, 0, 0, 0, 0, -s, 0, 0, s, 0, 0, 0, 0, 0, 1);
        Matrix4x4.Invert(to, out var from);
        for (var i = 0; i < rig.Bones.Length; i++)
        {
            var bone = rig.Bones[i];
            var pivot = rig.Rest[bone].Translation;
            var at = Placed(node, $"{BoneNode}{bone} {e.Index}", Matrix4x4.CreateTranslation(Pos(pivot)));
            // The node stands for (rest without its turn), so the turn goes in here.
            var turn = rig.Rest[bone];
            turn.Translation = default;
            joints[i] = (at, from * bind[bone].PoseToBone * turn * to);
            index[bone] = i;
            foreach (var a in rig.Attachments.Where(a => a.Bone == bone)) AddAttachment(at, a.Name, a.Place * rig.Rest[bone], pivot);
        }

        var mats = prop.Model.ResolveMaterials(fs, skin);
        if (outfit is not null) mats = [.. mats.Select(m => Varied(m, outfit))];
        var mean = Vector3.One;
        var shade = light?.Shader(origin + Rotate(angles, prop.Centre * scale), origin, true, out mean);
        if (shade is not null) movable[e.Index] = new(prop.Centre * scale, mean);
        var tint = RenderColor(e);
        var posed = new Matrix4x4[bind.Count];
        for (var b = 0; b < posed.Length; b++) posed[b] = bind[b].PoseToBone * rig.Rest[b];
        var parts = new SortedDictionary<string, MeshBuilder<VertexPositionNormal, VertexColor1Texture1, VertexJoints4>>(StringComparer.Ordinal);
        var face = options.EntityFaces?.Invoke(e) is { Count: > 0 } wanted ? wanted : null;
        var moving = face is null ? null : FaceVertices(prop, face);
        var held = new Dictionary<string, HashSet<(ModelGeometry, int)>>(StringComparer.Ordinal);
        VertexPositionNormal Placed3(ModelGeometry g, int i) => new(Pos(g.Vertices[i].Position), SafeNormal(Dir(g.Vertices[i].Normal)));
        foreach (var g in prop.Geometry)
            foreach (var m in g.Meshes)
            {
                var known = m.Material >= 0 && m.Material < mats.Count;
                if ((!known ? fallback : shade is null ? materials.Get(mats[m.Material]) : materials.GetBaked(mats[m.Material])) is not { } mat) continue;
                var fullbright = shade is not null && known && materials.IsUnlit(mats[m.Material]);
                var colour = known && shade is not null ? TintOf(mats[m.Material], tint) : Vector4.One;
                if (known && outfit is not null && Wardrobe.ColourOf(outfit, mats[m.Material], g.Model) is { } cloth && RenderColor(cloth * 255) is { } dyed) colour *= dyed;
                var blend = options.SplitTransparent ? materials.BlendNode(mat) : null;
                var moves = moving is not null && m.Indices.Any(i => moving.Contains((g, i)));
                var name = $"{(blend is null ? "" : blend + " ")}{(moves ? FaceNode : "")}{CharacterNode}{e.Index}";
                if (moves)
                {
                    if (!held.TryGetValue(name, out var its)) held[name] = its = [];
                    foreach (var i in m.Indices) its.Add((g, i));
                }
                if (!parts.TryGetValue(name, out var mesh)) parts[name] = mesh = new(name);
                var prim = mesh.UsePrimitive(mat);
                VertexBuilder<VertexPositionNormal, VertexColor1Texture1, VertexJoints4> Vert(int i)
                {
                    var v = g.Vertices[i];
                    var weights = Weights(v, bind.Count);
                    var normal = Vector3.Zero;
                    foreach (var (bone, weight) in weights) normal += Vector3.TransformNormal(v.Normal, posed[bone]) * weight;
                    var lit = fullbright ? FullBright : shade?.Invoke(Rotate(angles, normal.LengthSquared() > 1e-9f ? Vector3.Normalize(normal) : Vector3.UnitZ)) ?? Vector4.One;
                    return new(Placed3(g, i), new VertexColor1Texture1(lit * colour, Finite(materials.Uv(mat, v.UV))),
                        new VertexJoints4([.. weights.Where(w => w.Weight > 0).Select(w => (index[w.Bone], w.Weight))]));
                }
                for (var i = 0; i + 2 < m.Indices.Length; i += 3)
                {
                    prim.AddTriangle(Vert(m.Indices[i]), Vert(m.Indices[i + 2]), Vert(m.Indices[i + 1]));
                    triangles++;
                }
            }
        foreach (var (name, its) in held)
            morphTargets += GltfFlexes.Add(parts[name], prop.Model.Mdl, prop.Geometry, Placed3, d => Dir(d) * options.Scale, Dir, warnings, mdl, face, (g, i) => its.Contains((g, i)));
        foreach (var (name, mesh) in parts) { scene.AddSkinnedMesh(mesh, joints).WithName(name); meshes++; }
        animated[e.Index] = rig.Set;
        characters++;
        instances++;
        return true;
    }

    Wardrobe? wardrobe;
    readonly Dictionary<string, IReadOnlyList<ModelGeometry>> everything = new(StringComparer.Ordinal);
    readonly Dictionary<string, PropModel> dressed = new(StringComparer.Ordinal);

    IReadOnlyList<ModelGeometry> Everything(string mdl, SourceModel model) => everything.TryGetValue(SourcePath.Normalize(mdl), out var all) ? all : everything[SourcePath.Normalize(mdl)] = model.BuildGeometry();

    string Varied(string material, Outfit outfit)
    {
        var name = SourcePath.Normalize(material);
        if (outfit.Materials.TryGetValue(name, out var skin)) return materials.Vary(material, skin);
        var file = Path.GetFileName(name);
        return file.StartsWith("eyeball_", StringComparison.Ordinal) && outfit.Materials.TryGetValue(file.StartsWith("eyeball_l", StringComparison.Ordinal) ? "eye left" : "eye right", out var eye) && materials.IsEye(material) ? materials.Vary(material, eye) : material;
    }

    /// <summary>The model with this person's choice of parts, and the head in its shape for good: scenes only move the rest of the face.</summary>
    PropModel Dressed(string mdl, PropModel prop, Outfit outfit)
    {
        var key = $"{SourcePath.Normalize(mdl)}|{string.Join(',', outfit.Parts.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={p.Value}"))}|{string.Join(',', outfit.Face.OrderBy(f => f.Key, StringComparer.Ordinal))}".ToLowerInvariant();
        if (dressed.TryGetValue(key, out var known)) return known;
        var model = prop.Model;
        var body = 0;
        foreach (var (part, want) in outfit.Parts)
        {
            if (model.Mdl.BodyParts.FirstOrDefault(p => p.Name.Equals(part, StringComparison.OrdinalIgnoreCase)) is not { } p) continue;
            var i = p.Models.ToList().FindIndex(m => want.Length == 0 ? m.Meshes.Count == 0 : SourcePath.Normalize(m.Name) == want);
            if (i < 0) { warnings.Add($"{mdl}: body part '{part}' has no '{(want.Length == 0 ? "blank" : want)}'"); continue; }
            body += i * Math.Max(1, p.Base);
        }
        IReadOnlyList<ModelGeometry> geometry = [.. Chosen(model, body)];
        if (outfit.Face.Count > 0) geometry = GltfFlexes.Shape(geometry, model.Mdl, outfit.Face);
        return dressed[key] = prop with { Geometry = geometry, Triangles = geometry.Sum(g => g.TriangleCount) };
    }

    static HashSet<(ModelGeometry, int)> FaceVertices(PropModel prop, IReadOnlySet<string> shapes)
    {
        var mdl = prop.Model.Mdl;
        var found = new HashSet<(ModelGeometry, int)>();
        foreach (var g in prop.Geometry)
            foreach (var m in mdl.BodyParts[g.BodyPartIndex].Models[g.ModelIndex].Meshes)
                foreach (var f in m.Flexes)
                    if (shapes.Contains(new FaceShape(f.FlexDesc, f.Targets).Name(mdl)) || f.FlexPair != 0 && shapes.Contains(new FaceShape(f.FlexPair, f.Targets).Name(mdl)))
                        foreach (var v in f.Vertices) if (v.Index < m.VertexCount) found.Add((g, m.VertexOffset + v.Index));
        return found;
    }

    /// <summary>Someone without a head is a mistake of ours; the report then says what the model has to choose from, and brings it along.</summary>
    void NoteHead(string mdl, PropModel prop)
    {
        var bones = prop.Model.Mdl.Bones;
        var heads = Enumerable.Range(0, bones.Count).Where(b => bones[b].Name.EndsWith("Head1", StringComparison.OrdinalIgnoreCase)).ToHashSet();
        if (heads.Count == 0 || prop.Geometry.Any(g => g.Meshes.Any(m => m.Indices.Any(i => heads.Contains(g.Vertices[i].Bone0))))) return;
        Gaps.Add("person without a head", SourcePath.Normalize(mdl), string.Join("; ", prop.Model.Mdl.BodyParts.Select(p => $"{p.Name}: {string.Join(", ", p.Models.Select(m => $"{m.Name} ({m.Meshes.Count})"))}")), SourcePath.Normalize(mdl));
    }

    readonly Dictionary<string, ModelAnimations> characterAnimations = new(StringComparer.Ordinal);

    void AddAttachment(NodeBuilder at, string name, Matrix4x4 place, Vector3 pivot)
    {
        // Attachment → entity space, seen from the bone's node, which isn't rotated.
        Vector3 X(Vector3 v) => Dir(Vector3.TransformNormal(v, place)); // rows: images of glTF's axes, (a, b, c) being Source (a, -c, b)
        Vector3 x = X(Vector3.UnitX), y = X(Vector3.UnitZ), z = X(-Vector3.UnitY), t = Pos(place.Translation - pivot);
        scene.AddNode(Placed(at, AttachmentNode + name.ToLowerInvariant(), new(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, t.X, t.Y, t.Z, 1)));
    }
}
