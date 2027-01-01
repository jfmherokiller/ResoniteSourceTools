using System.Numerics;
using SharpGLTF.Geometry;
using SharpGLTF.Geometry.VertexTypes;
using SharpGLTF.Scenes;
using SourceEntities;
using SourceFormats.Models;
using SourceFs;

namespace SourceGltf;

/// <summary>Where one bone is over a sequence, in the entity's own space: position, and turn from its place in the exported file. Keys are linear and sparse.</summary>
public sealed record ClipBone(int Bone, IReadOnlyList<(float Time, Vector3 Value)> Position, IReadOnlyList<(float Time, Quaternion Value)> Rotation);

/// <summary>One sequence for every entity that shares <see cref="Set"/> (same model, same starting pose). All clips of a set list the same bones in the same order.</summary>
public sealed record AnimationClip(string Set, string Sequence, float Duration, bool Looping, IReadOnlyList<ClipBone> Bones);

/// <summary>
/// Entities that play sequences: instead of one mesh they get one node per bone that carries geometry ("source bone N", at the bone, unrotated), so a host can
/// animate plain nodes. Each triangle goes with the bone that moves it most: exact for doors, lifts and machines, creased at the joints of soft models.
/// </summary>
public sealed partial class GltfExporter
{
    public const string BoneNode = "source bone ", AttachmentNode = "source attachment ";

    readonly List<AnimationClip> clips = [];
    readonly Dictionary<int, string> animated = [];
    readonly Dictionary<(string, string), (float, bool, Vector3, float, (float At, int Number)[], AnimationCue[])> lengths = [];
    readonly Dictionary<string, PropRig?> rigs = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<int, List<(NodeBuilder Node, Vector3 Pivot, List<(ModelGeometry G, int A, int B, int C)> Triangles)>> pieces = [];

    public IReadOnlyList<AnimationClip> Clips => clips;
    /// <summary>Length of every sequence asked for, also of those that show no movement and so have no clip.</summary>
    public IReadOnlyDictionary<(string Model, string Sequence), (float Seconds, bool Looping, Vector3 Travel, float Turn, (float At, int Number)[] Events, AnimationCue[] Cues)> SequenceLengths => lengths;

    /// <summary>What a script gets told while the sequence plays, and what it starts by itself (npcevent.h, scriptevent.h).</summary>
    ((float At, int Number)[], AnimationCue[]) Events(SampledSequence s, StudioModel model, string mdl, Matrix4x4[] rest)
    {
        const int FireEvent = 1003;
        var told = new List<(float, int)>();
        var cues = new List<AnimationCue>();
        foreach (var e in s.Sequence.Sequence.Events)
        {
            var at = Math.Clamp(e.Cycle, 0, 1) * s.Duration;
            if (e.Event == FireEvent) told.Add((at, int.TryParse(e.Options.Trim(), out var n) ? n : 0)); // the number is in the options
            else if (AnimationCue.Of(e, at, model) is { } cue)
            {
                var a = cue.Point is null ? null : model.Attachments.FirstOrDefault(a => a.Name.Equals(cue.Point, StringComparison.OrdinalIgnoreCase));
                if (a is not null && a.Bone >= 0 && a.Bone < rest.Length && Matrix4x4.Decompose(a.Local * rest[a.Bone], out _, out var turn, out var place)) cue = cue with { Place = [place.X, place.Y, place.Z, turn.X, turn.Y, turn.Z, turn.W] };
                // A sprite is as large as its material says.
                if (cue.Kind == AnimationCue.Particles && cue.What.StartsWith(AnimationCue.Picture + " ", StringComparison.Ordinal) && cue.What.Split(' ')[2] is var picture && materials.SpriteSize(picture) is { } size)
                    cue = cue with { What = FormattableString.Invariant($"{AnimationCue.Picture} {size:0.#} {picture}") };
                cues.Add(cue);
            }
            else Gaps.Add("animation event", e.Name.Length > 0 ? e.Name.ToLowerInvariant() : $"{e.Event}", $"{Path.GetFileNameWithoutExtension(mdl)} {s.Sequence.Name} at {e.Cycle:0.00}: {e.Options}", SourcePath.Normalize(mdl));
        }
        return ([.. told], [.. cues]);
    }

    /// <summary>The points things get tied to: those the map names, and those the model's own animations put effects on.</summary>
    List<(string Name, int Bone, Matrix4x4 Place)> Points(StudioModel model, IEnumerable<StudioSequence> plays, int bones)
    {
        var own = plays.SelectMany(q => q.Events).Select(e => AnimationCue.Of(e, 0, model)?.Point).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. model.Attachments.Where(a => (options.AttachmentNames.Contains(a.Name, StringComparer.OrdinalIgnoreCase) || own.Contains(a.Name)) && a.Bone >= 0 && a.Bone < bones).Select(a => (a.Name, a.Bone, a.Local))];
    }
    /// <summary>Lump index → <see cref="AnimationClip.Set"/>.</summary>
    public IReadOnlyDictionary<int, string> Animated => animated;

    sealed record PropRig(string Set, Matrix4x4[] Rest, int[] Bones, IReadOnlyList<(string Name, int Bone, Matrix4x4 Place)> Attachments);

    /// <summary>Bone each triangle follows: the largest summed weight of its corners.</summary>
    static int Follows(ModelGeometry g, int a, int b, int c, int bones)
    {
        Span<(int Bone, float Weight)> sum = stackalloc (int, float)[9];
        var n = 0;
        foreach (var i in (ReadOnlySpan<int>)[a, b, c])
        {
            var v = g.Vertices[i];
            for (var k = 0; k < Math.Clamp(v.BoneCount, 1, 3); k++)
            {
                int bone = k switch { 0 => v.Bone0, 1 => v.Bone1, _ => v.Bone2 }, at = 0;
                while (at < n && sum[at].Bone != bone) at++;
                if (at == n) sum[n++] = (bone, 0);
                sum[at].Weight += MathF.Max(0, v.Weights[k]);
            }
        }
        var best = 0;
        for (var i = 1; i < n; i++) if (sum[i].Weight > sum[best].Weight) best = i;
        return Math.Min(sum[best].Bone, bones - 1);
    }

    PropRig? Rig(string mdl, string? start, PropModel prop, IReadOnlyCollection<string> sequences)
    {
        var set = $"{SourcePath.Normalize(mdl)}|{start}|{(prop.Triangles == 0 ? "bare|" : "")}{string.Join(',', sequences.Order(StringComparer.OrdinalIgnoreCase))}".ToLowerInvariant();
        if (rigs.TryGetValue(set, out var known)) return known;
        rigs[set] = null;
        var model = prop.Model.Mdl;
        var animations = ModelAnimations.Load(fs, model, mdl);
        if (!options.EnginePose || animations.Sequences.Count == 0 || ModelPose.Skinning(animations, start) is null) return null; // Prop posed it the same way
        var first = (start is null ? null : animations.Find(start)) ?? animations.Sequences[0];
        var rest = ModelPose.Bones(model, animations.SampleFrame(first, 0));
        var attachments = Points(model, sequences.Select(animations.Find).OfType<VirtualSequence>().Select(q => q.Sequence), rest.Length);
        var bones = prop.Geometry.SelectMany(g => g.Meshes.SelectMany(m => m.Indices.Chunk(3).Where(t => t.Length == 3).Select(t => Follows(g, t[0], t[1], t[2], rest.Length))))
            .Concat(attachments.Select(a => a.Bone)).Distinct().Order().ToArray();
        var made = new List<AnimationClip>();
        foreach (var name in sequences)
        {
            if (animations.Find(name) is not { } sequence) { warnings.Add($"{mdl}: no sequence '{name}'"); continue; }
            try
            {
                var sampled = animations.Sample(sequence);
                lengths[(SourcePath.Normalize(mdl), name.ToLowerInvariant())] = Events(sampled, model, mdl, rest) is var (told, cues) ? (sampled.Duration, sampled.Looping, default, 0, told, cues) : default;
                made.Add(Clip(set, name, sampled, model, rest, bones));
            }
            catch (Exception e) when (e is InvalidDataException or UnsupportedAnimationException or ArgumentOutOfRangeException) { warnings.Add($"{mdl}: sequence '{name}' can't be played: {e.Message}"); }
        }
        if (prop.Triangles == 0 && attachments.Count == 0) return null;
        // Many props "play" an idle that stands still: those stay ordinary props.
        if (!made.Any(c => c.Bones.Any(b => b.Position.Any(k => Vector3.Distance(k.Value, rest[b.Bone].Translation) > 0.05f) || b.Rotation.Any(k => MathF.Abs(k.Value.W) < 0.999998f))))
        {
            if (attachments.Count == 0) return null;
            made.Clear();
        }
        clips.AddRange(made);
        return rigs[set] = new(set, rest, bones, attachments);
    }

    internal const int ClipKeys = 40_000;

    static AnimationClip Clip(string set, string name, SampledSequence s, StudioModel model, Matrix4x4[] rest, int[] bones)
    {
        var worlds = s.Frames.Select(f => ModelPose.Bones(model, f)).ToArray();
        // Whoever jumps or stands up goes along with the clip; walking in place is moved by the logic instead.
        if (!s.Looping)
            for (var f = 0; f < Math.Min(worlds.Length, s.Movement.Length); f++)
            {
                var moved = Matrix4x4.CreateRotationZ(s.Movement[f].Yaw * MathF.PI / 180) * Matrix4x4.CreateTranslation(s.Movement[f].Offset);
                for (var b = 0; b < worlds[f].Length; b++) worlds[f][b] *= moved;
            }
        var tracks = new List<(int Bone, Vector3[] Places, Quaternion[] Turns)>();
        foreach (var b in bones)
        {
            var back = Quaternion.Conjugate(Turn(rest[b]));
            var turns = worlds.Select(w => Quaternion.Normalize(Turn(w[b]) * back)).ToArray();
            for (var i = 1; i < turns.Length; i++) if (Quaternion.Dot(turns[i], turns[i - 1]) < 0) turns[i] = -turns[i];
            tracks.Add((b, worlds.Select(w => w[b].Translation).ToArray(), turns));
        }
        var result = new List<ClipBone>();
        // 0.02 units and 0.1 degrees off at most; Portal 2's container ride (hundreds of shards, over two minutes each) gets coarser until it fits.
        foreach (var slack in (ReadOnlySpan<float>)[1, 4, 16, 32])
        {
            float far = 0.02f * slack, close = MathF.Cos(0.05f * MathF.Min(slack, 8) * MathF.PI / 180);
            result = [.. tracks.AsParallel().AsOrdered().Select(t => new ClipBone(t.Bone,
                Sparse(t.Places, s.Fps, Vector3.Lerp, (x, y) => Vector3.Distance(x, y) < far),
                // No step over 45 degrees, so it doesn't matter how a player interpolates turns.
                Sparse(t.Turns, s.Fps, Quaternion.Slerp, (x, y) => MathF.Abs(Quaternion.Dot(x, y)) >= close, (x, y) => MathF.Abs(Quaternion.Dot(x, y)) > 0.9238f)))];
            if (result.Sum(b => b.Position.Count + b.Rotation.Count) <= ClipKeys) break;
        }
        return new(set, name, s.Duration, s.Looping, result);
        // Animations don't scale bones, so the rotation is the matrix itself.
        static Quaternion Turn(Matrix4x4 m) => Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(m));
    }

    /// <summary>Drops frames that a straight line between the kept ones already gives.</summary>
    internal static List<(float Time, T Value)> Sparse<T>(T[] frames, float fps, Func<T, T, float, T> blend, Func<T, T, bool> same, Func<T, T, bool>? near = null)
    {
        var keys = new List<(float, T)> { (0, frames[0]) };
        var last = 0;
        for (var i = 1; i < frames.Length; i++)
        {
            var end = i == frames.Length - 1;
            if (!end)
            {
                var fits = i + 1 - last <= 120 && near?.Invoke(frames[last], frames[i + 1]) != false;
                for (var k = last + 1; k <= i && fits; k++) fits = same(blend(frames[last], frames[i + 1], (float)(k - last) / (i + 1 - last)), frames[k]);
                if (fits) continue;
            }
            keys.Add((i / fps, frames[i]));
            last = i;
        }
        return keys;
    }

    /// <summary>The entity as animatable pieces under its node; false when its model can't be played, and it is then exported like any other.</summary>
    bool AddAnimatedProp(Entity e, string mdl, int skin, PropLight? light, Vector3 origin, Vector3 angles, Vector3 scale, bool hidden)
    {
        if (!options.EntityNodes || options.EntitySequences?.Invoke(e) is not { } sequences) return false;
        var prop = Prop(mdl, true, DefaultAnim(e));
        // Undrawn props and models without a mesh still carry what is tied to them.
        if ((prop is null || hidden) && options.AttachmentNames.Count > 0 && !missingModels.Contains(SourcePath.Normalize(mdl)))
            try { prop = SourceModel.Load(fs, mdl) is { } bare ? new(bare, default, 0, 0, [], default, default) : null; }
            catch (InvalidDataException) { } // Prop reported it
        else if (hidden) return false;
        if (prop is null) return false;
        if (sequences.Count == 0 && !prop.Model.Mdl.Attachments.Any(a => options.AttachmentNames.Contains(a.Name, StringComparer.OrdinalIgnoreCase))) return false;
        if (Rig(mdl, DefaultAnim(e), prop, sequences) is not { } rig) return false;
        var mats = prop.Model.ResolveMaterials(fs, skin);
        var shade = light?.Shader(origin + Rotate(angles, prop.Centre * scale), origin);
        var node = EntityNode(e);
        var tint = RenderColor(e);
        var found = new SortedDictionary<int, List<(ModelGeometry, int, int, int)>>();
        var parts = new SortedDictionary<int, MeshParts<VertexColor1Texture1>>();
        var looks = LooksOf(e, prop.Model, prop.Geometry, skin);
        var changing = new SortedDictionary<(int Bone, string Skins), MeshParts<VertexColor1Texture1>>();
        foreach (var g in prop.Geometry)
            foreach (var m in g.Meshes)
            {
                if (looks?.Changing.Contains(m.Material) == true) foreach (var (skins, theirs, _) in looks.Each) Add(m, theirs, skins, skins == looks.Each[0].Skins);
                else Add(m, mats, null, true);

            void Add(MeshTriangles m, IReadOnlyList<string> mats, string? skins, bool solid)
            {
                var known = m.Material >= 0 && m.Material < mats.Count;
                var mat = !known ? fallback : shade is null ? materials.Get(mats[m.Material]) : materials.GetBaked(mats[m.Material]);
                var fullbright = shade is not null && known && materials.IsUnlit(mats[m.Material]);
                var colour = known && shade is not null ? TintOf(mats[m.Material], tint) : Vector4.One;
                var glow = known && shade is not null && !fullbright ? materials.GetGlow(mats[m.Material]) : null;
                for (var i = 0; i + 2 < m.Indices.Length; i += 3)
                {
                    int a = m.Indices[i], b = m.Indices[i + 1], c = m.Indices[i + 2], bone = Follows(g, a, b, c, rig.Rest.Length);
                    if (!found.TryGetValue(bone, out var list)) found[bone] = list = [];
                    if (solid) list.Add((g, a, b, c));
                    if (mat is null) continue;
                    MeshParts<VertexColor1Texture1> New() => new($"{Path.GetFileNameWithoutExtension(mdl)} {bone}{(skins is null ? "" : $" skin {skins}")}", materials, options.SplitTransparent);
                    MeshParts<VertexColor1Texture1>? mesh;
                    if (skins is null) { if (!parts.TryGetValue(bone, out mesh)) parts[bone] = mesh = New(); }
                    else if (!changing.TryGetValue((bone, skins), out mesh)) changing[(bone, skins)] = mesh = New();
                    var pivot = rig.Rest[bone].Translation;
                    VertexBuilder<VertexPositionNormal, VertexColor1Texture1, VertexEmpty> Vert(int k, bool full)
                    {
                        var v = g.Vertices[k];
                        return V<VertexColor1Texture1>(Pos(v.Position - pivot), Dir(v.Normal), materials.Uv(mat, v.UV), (full ? FullBright : shade?.Invoke(Rotate(angles, v.Normal)) ?? Vector4.One) * colour);
                    }
                    mesh.UsePrimitive(mat).AddTriangle(Vert(a, fullbright), Vert(c, fullbright), Vert(b, fullbright));
                    triangles++;
                    if (glow is null) continue;
                    mesh.UsePrimitive(glow).AddTriangle(Vert(a, true), Vert(c, true), Vert(b, true));
                    triangles++;
                }
            }
            }
        if (looks is not null) skinned.Add(e.Index);
        var mine = pieces[e.Index] = [];
        foreach (var bone in rig.Bones)
        {
            var pivot = rig.Rest[bone].Translation;
            var at = Placed(node, $"{BoneNode}{bone}", Matrix4x4.CreateTranslation(Pos(pivot)));
            if (parts.TryGetValue(bone, out var mesh)) { mesh.AddTo(scene, at); meshes++; }
            else scene.AddNode(at);
            foreach (var ((_, skins), look) in changing.Where(c => c.Key.Bone == bone)) { look.AddTo(scene, at.CreateNode(SkinNode + skins)); meshes++; }
            if (found.TryGetValue(bone, out var tris)) mine.Add((at, pivot, tris));
            foreach (var a in rig.Attachments.Where(a => a.Bone == bone)) AddAttachment(at, a.Name, a.Place * rig.Rest[bone], pivot);
        }
        animated[e.Index] = rig.Set;
        instances++;
        return true;
    }

    /// <summary>Colliders that move with the pieces: the visible triangles, since a jointed .phy isn't read per bone.</summary>
    bool AddPieceCollision(Entity e, string called)
    {
        if (!pieces.TryGetValue(e.Index, out var mine)) return false;
        foreach (var (node, pivot, tris) in mine)
        {
            var hull = new Hull($"collision {node.Name}", collisionMaterial);
            foreach (var (g, a, b, c) in tris) hull.Add(Pos(g.Vertices[a].Position - pivot), Pos(g.Vertices[c].Position - pivot), Pos(g.Vertices[b].Position - pivot));
            if (hull.Triangles == 0) continue;
            collisionTriangles += hull.Triangles;
            scene.AddRigidMesh(hull.Mesh, node.CreateNode(called));
        }
        return true;
    }
}
