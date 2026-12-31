using System.Numerics;
using SourceFs;

namespace SourceFormats.Models;

/// <summary>
/// One model of a virtual model: the root (group 0) or an `$includemodel`. <see cref="MasterBone"/> maps this model's bones to the
/// root's by name, <see cref="BoneMap"/> the other way (-1 = no match), as studio_virtualmodel.cpp AppendBonemap does.
/// </summary>
public sealed record AnimationGroup(string Path, StudioModel Model, int[] MasterBone, int[] BoneMap);

/// <summary>A sequence of the virtual model: <see cref="LocalIndex"/> indexes <see cref="AnimationGroup.Model"/>'s own sequences.</summary>
public sealed record VirtualSequence(int Index, int Group, int LocalIndex, StudioSequence Sequence)
{
    /// <summary>The label, or `sequence{Index}` when the file leaves it empty.</summary>
    public string Name => Sequence.Label.Length > 0 ? Sequence.Label : $"sequence{Index}";
}

/// <summary>Blend grid cell to sample (sequences blending several animations by pose parameters); null = the middle cell of that axis.</summary>
public sealed record SequenceSampleOptions(int? BlendX = null, int? BlendY = null);

/// <summary>
/// A sequence sampled at each whole source frame over the root skeleton: <see cref="Frames"/>[frame][root bone] is a local pose.
/// Frame f plays at f / <see cref="Fps"/> seconds; looping sequences repeat after <see cref="Duration"/> (studiomdl makes their last frame match the first).
/// </summary>
public sealed record SampledSequence(
    VirtualSequence Sequence, string AnimationName, int AnimationGroup, float Fps, BonePose[][] Frames, (int X, int Y) BlendCell, IReadOnlyList<string> Notes)
{
    /// <summary>Per frame: how far the character has moved and turned (degrees), which the poses leave out; empty = not at all.</summary>
    public (Vector3 Offset, float Yaw)[] Movement { get; init; } = [];
    public int FrameCount => Frames.Length;
    public bool Looping => Sequence.Sequence.Looping;
    public float Duration => FrameCount <= 1 ? 0 : (FrameCount - 1) / Fps;
}

/// <summary>
/// Sequences and animations of a model merged with its `$includemodel`s like the engine's virtual model (studio_virtualmodel.cpp):
/// groups append depth-first, the first sequence with a label wins unless it is a STUDIO_OVERRIDE forward declaration, animations
/// resolve by name (first wins), and bones map by name onto the root skeleton. Sequence and animation references are range-checked.
/// </summary>
public sealed class ModelAnimations
{
    public const int MaxIncludeDepth = 8;
    public const float FallbackFps = 30;
    const int StudioOverride = 0x0800;

    readonly List<AnimationGroup> groups = [];
    readonly List<VirtualSequence> sequences = [];
    readonly List<(int Group, int Index)> anims = [];
    readonly List<int[]> masterAnim = [];
    readonly List<string> warnings = [];
    readonly Dictionary<int, byte[]?> aniCache = [];
    readonly Func<string, byte[]?> open;

    public IReadOnlyList<AnimationGroup> Groups => groups;
    public IReadOnlyList<VirtualSequence> Sequences => sequences;
    /// <summary>Includes that were missing, unreadable, cyclic or too deep, and mismatched bone parents.</summary>
    public IReadOnlyList<string> Warnings => warnings;
    public StudioModel Root => groups[0].Model;

    ModelAnimations(Func<string, byte[]?> open) => this.open = open;

    /// <summary>Resolves includes and `.ani` blocks through a mounted file system.</summary>
    public static ModelAnimations Load(MountedFileSystem fs, StudioModel root, string rootPath) => Build(root, rootPath, path =>
    {
        using var s = fs.Open(path);
        if (s is null) return null;
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    });

    /// <summary>Builds the virtual model; <paramref name="open"/> returns a file's bytes by game path (null = missing).</summary>
    public static ModelAnimations Build(StudioModel root, string rootPath, Func<string, byte[]?> open)
    {
        var set = new ModelAnimations(open);
        set.Append(SourcePath.Normalize(rootPath), root, 0);
        return set;
    }

    void Append(string path, StudioModel model, int depth)
    {
        var group = groups.Count;
        var bones = group == 0 ? Enumerable.Range(0, model.Bones.Count).ToArray() : MapBones(path, model);
        groups.Add(new AnimationGroup(path, model, bones, []));
        groups[group] = groups[group] with { BoneMap = Inverse(bones) };

        for (var j = 0; j < model.Sequences.Count; j++)
        {
            var s = model.Sequences[j];
            var k = sequences.FindIndex(v => string.Equals(v.Sequence.Label, s.Label, StringComparison.OrdinalIgnoreCase));
            if (k < 0) sequences.Add(new VirtualSequence(sequences.Count, group, j, s));
            else if ((sequences[k].Sequence.Flags & StudioOverride) != 0) sequences[k] = new VirtualSequence(k, group, j, s);
        }
        var master = new int[model.Animations.Count];
        for (var j = 0; j < master.Length; j++)
        {
            var name = model.Animations[j].Name;
            var k = anims.FindIndex(a => string.Equals(groups[a.Group].Model.Animations[a.Index].Name, name, StringComparison.OrdinalIgnoreCase));
            if (k < 0) { k = anims.Count; anims.Add((group, j)); }
            master[j] = k;
        }
        masterAnim.Add(master);

        foreach (var inc in model.IncludeModels)
        {
            var incPath = SourcePath.Normalize(inc.Name);
            if (depth + 1 > MaxIncludeDepth) { warnings.Add($"{path}: include {inc.Name} is deeper than {MaxIncludeDepth} levels, skipped"); continue; }
            if (groups.Any(g => g.Path == incPath)) { warnings.Add($"{path}: include {inc.Name} is already part of this model (cycle or repeat), skipped"); continue; }
            if (open(incPath) is not { } bytes) { warnings.Add($"{path}: include {inc.Name} not found, its sequences are missing"); continue; }
            StudioModel included;
            try { included = StudioModel.Load(bytes, incPath); }
            catch (InvalidDataException e) { warnings.Add($"{path}: include {inc.Name} unreadable ({e.Message})"); continue; }
            Append(incPath, included, depth + 1);
        }
    }

    // Group 0 maps to itself; includes map by case-insensitive bone name (first match), warning on mismatched parents like the engine.
    int[] MapBones(string path, StudioModel model)
    {
        var map = new int[model.Bones.Count];
        var root = groups[0].Model.Bones;
        for (var j = 0; j < map.Length; j++)
        {
            map[j] = -1;
            for (var k = 0; k < root.Count; k++)
                if (string.Equals(root[k].Name, model.Bones[j].Name, StringComparison.OrdinalIgnoreCase)) { map[j] = k; break; }
            if (map[j] < 0) continue;
            int p = model.Bones[j].Parent, rp = root[map[j]].Parent;
            var mapped = p >= 0 && p < j ? map[p] : -1;
            if (mapped != rp) warnings.Add($"{path}: bone '{model.Bones[j].Name}' has a different parent than in {groups[0].Path}");
        }
        return map;
    }

    int[] Inverse(int[] master)
    {
        var map = Enumerable.Repeat(-1, groups[0].Model.Bones.Count).ToArray();
        for (var j = 0; j < master.Length; j++) if (master[j] >= 0 && map[master[j]] < 0) map[master[j]] = j;
        return map;
    }

    /// <summary>Finds a sequence by label, case-insensitively (or `sequenceN` for an unlabeled one).</summary>
    public VirtualSequence? Find(string label) =>
        sequences.FirstOrDefault(s => string.Equals(s.Name, label, StringComparison.OrdinalIgnoreCase));

    /// <summary>A sequence by name, or the likeliest one of an activity ("ACT_WALK"). The engine rolls dice by weight; this always takes the same.</summary>
    public VirtualSequence? FindOrActivity(string name) => Find(name) ??
        sequences.Where(s => !s.Sequence.Delta && string.Equals(s.Sequence.Activity, name, StringComparison.OrdinalIgnoreCase)).MaxBy(s => Math.Abs(s.Sequence.ActivityWeight))
        ?? (name.Equals("ACT_IDLE", StringComparison.OrdinalIgnoreCase) ? sequences.FirstOrDefault(s => !s.Sequence.Delta && s.Name.Contains("idle", StringComparison.OrdinalIgnoreCase)) : null);

    /// <summary>
    /// The animation a sequence plays at a blend cell: (group, local animdesc index). Throws <see cref="InvalidDataException"/> when the
    /// sequence references an animation its own model doesn't have (shipped files do this; the engine reads past the array).
    /// </summary>
    public (int Group, int Index) ResolveAnimation(VirtualSequence vs, int cellX, int cellY)
    {
        var s = vs.Sequence;
        var g = groups[vs.Group];
        if (s.BlendWidth <= 0 || s.BlendHeight <= 0 || s.Animations.Count != s.BlendWidth * s.BlendHeight)
            throw new InvalidDataException($"sequence '{vs.Name}' ({g.Path}): blend grid {s.BlendWidth} x {s.BlendHeight} with {s.Animations.Count} animations");
        if (cellX < 0 || cellX >= s.BlendWidth || cellY < 0 || cellY >= s.BlendHeight)
            throw new ArgumentOutOfRangeException(nameof(cellX), $"sequence '{vs.Name}': blend cell ({cellX}, {cellY}) is outside its {s.BlendWidth} x {s.BlendHeight} grid");
        var local = s.Animations[cellY * s.BlendWidth + cellX];
        var master = masterAnim[vs.Group];
        if (local < 0 || local >= master.Length)
            throw new InvalidDataException($"sequence '{vs.Name}' ({g.Path}) references animation {local}, but that model has {master.Length} (the engine would read garbage)");
        return anims[master[local]];
    }

    /// <summary>Decodes one animation of a group, loading that model's `.ani` file when the animation needs it.</summary>
    public DecodedAnimation Decode(int group, int index, int? onlyFrame = null)
    {
        var model = groups[group].Model;
        var d = model.Animations[index];
        byte[]? ani = null;
        // Sections may point into blocks even when the animdesc's own animblock is 0.
        if (model.AnimBlockName.Length > 0 && (d.AnimBlock > 0 || d.SectionFrames > 0) && !aniCache.TryGetValue(group, out ani))
            aniCache[group] = ani = AniData(groups[group].Path, model);
        return StudioAnimationDecoder.Decode(model, index, ani, onlyFrame);
    }

    /// <summary>
    /// A model's `.ani` file. studiomdl writes it next to the model under the same name, so when the model sits somewhere else than the name inside it says, it was moved
    /// or copied (Portal 2's container_ride/lowres and container_ride_360) and the named file may be that of the original, whose blocks don't fit. The one beside it does.
    /// </summary>
    byte[]? AniData(string path, StudioModel model)
    {
        string named = SourcePath.Normalize(model.AnimBlockName), beside = Path.ChangeExtension(path, ".ani");
        return (named.Equals(beside, StringComparison.OrdinalIgnoreCase) ? null : open(beside)) ?? open(named);
    }

    /// <summary>
    /// Samples a sequence over the root skeleton at every source frame of its animation (one blend cell; see <see cref="SequenceSampleOptions"/>).
    /// Bones the sequence doesn't weight, or the animation doesn't map, keep the root bind pose. Delta (additive) sequences are rejected.
    /// </summary>
    public SampledSequence Sample(VirtualSequence vs, SequenceSampleOptions? options = null) => Sample(vs, options, null);

    /// <summary>The pose <see cref="Sample(VirtualSequence, SequenceSampleOptions?)"/> gives at one source frame, decoding only that frame.</summary>
    public BonePose[] SampleFrame(VirtualSequence vs, int frame, SequenceSampleOptions? options = null) => Sample(vs, options, frame).Frames[0];

    SampledSequence Sample(VirtualSequence vs, SequenceSampleOptions? options, int? onlyFrame)
    {
        options ??= new();
        var s = vs.Sequence;
        var g = groups[vs.Group];
        var cell = (X: options.BlendX ?? (s.BlendWidth - 1) / 2, Y: options.BlendY ?? (s.BlendHeight - 1) / 2);
        var (ag, ai) = ResolveAnimation(vs, cell.X, cell.Y);
        var agroup = groups[ag];
        var desc = agroup.Model.Animations[ai];
        if (s.Delta || desc.Delta)
            throw new UnsupportedAnimationException($"sequence '{vs.Name}' is a delta (additive) animation, which only makes sense on top of a base sequence; export a non-delta sequence");
        var notes = new List<string>();
        if (s.BlendWidth * s.BlendHeight > 1)
            notes.Add($"blend grid {s.BlendWidth} x {s.BlendHeight}: exported cell ({cell.X}, {cell.Y}) only (pose parameter blending isn't baked)");
        if (vs.Group != 0) notes.Add($"from include {g.Path}");
        if (ag != vs.Group) notes.Add($"animation '{desc.Name}' resolved by name in {agroup.Path}");
        if (desc.MovementCount > 0) notes.Add($"{desc.MovementCount} movement block(s): extracted root motion isn't re-applied (plays in place)");
        if (desc.IkRuleCount > 0 || s.IkRuleCount > 0) notes.Add("IK rules ignored");
        if (s.AutoLayerCount > 0) notes.Add($"{s.AutoLayerCount} auto layer(s) ignored");
        if (desc.LocalHierarchyCount > 0) notes.Add($"{desc.LocalHierarchyCount} local hierarchy override(s) ignored");
        var fps = desc.Fps;
        if (!(fps > 0 && fps < 1000)) { notes.Add($"fps {desc.Fps} replaced by {FallbackFps}"); fps = FallbackFps; }

        var weights = Weights(vs);
        var decoded = Decode(ag, ai, onlyFrame);
        if (decoded.NonFinitePoses > 0) notes.Add($"{decoded.NonFinitePoses} bone pose(s) are stored as NaN or infinity and hold the previous frame's pose");
        var root = groups[0].Model.Bones;
        var seqBones = g.Model.Bones;
        var frames = new BonePose[decoded.Frames.Length][];
        for (var f = 0; f < frames.Length; f++)
        {
            var pose = frames[f] = new BonePose[root.Count];
            for (var j = 0; j < root.Count; j++)
            {
                var k = g.BoneMap[j];
                var b = k >= 0 && weights[k] > 0 ? seqBones[k] : root[j];
                pose[j] = new BonePose(b.Position, b.Rotation);
            }
            var src = decoded.Frames[f];
            for (var b = 0; b < src.Length; b++)
            {
                if (src[b] is not { } p) continue;
                var j = agroup.MasterBone[b];
                if (j < 0) continue;
                var k = g.BoneMap[j];
                if (k >= 0 && weights[k] > 0) pose[j] = p;
            }
            // Keep quaternion signs continuous so linear keyframe interpolation takes the short way.
            if (f > 0)
                for (var j = 0; j < root.Count; j++)
                    if (Quaternion.Dot(pose[j].Rotation, frames[f - 1][j].Rotation) < 0) pose[j] = pose[j] with { Rotation = -pose[j].Rotation };
        }
        var procedural = root.Count(b => b.ProcType != 0);
        if (procedural > 0) notes.Add($"{procedural} procedural bone(s) (jiggle/quatinterp) keep their decoded pose");
        return new SampledSequence(vs, desc.Name, ag, fps, frames, cell, notes) { Movement = onlyFrame is null ? Movement(agroup.Model, desc, frames.Length) : [] };
    }

    /// <summary>Studio_AnimPosition (bone_setup.cpp): motion taken out of the root bone, as offset and yaw per frame; empty = none.</summary>
    static (Vector3 Offset, float Yaw)[] Movement(StudioModel m, StudioAnimation desc, int frames)
    {
        if (desc.MovementCount is <= 0 or > 10_000 || desc.MovementIndex == 0) return [];
        const int Size = 44;
        var view = new BinaryView(m.Data, m.What);
        var at = desc.Offset + desc.MovementIndex;
        view.Check(at, desc.MovementCount, Size, $"animation '{desc.Name}' movement");
        var result = new (Vector3, float)[frames];
        for (var f = 0; f < frames; f++)
        {
            float previous = 0, yaw = 0;
            var position = Vector3.Zero;
            for (var i = 0; i < desc.MovementCount; i++)
            {
                var o = at + (long)i * Size;
                float end = view.I32(o), v0 = view.F32(o + 8), v1 = view.F32(o + 12), angle = view.F32(o + 16);
                if (end >= f)
                {
                    var share = end > previous ? (f - previous) / (end - previous) : 0;
                    position += view.Vec3(o + 20) * (v0 * share + 0.5f * (v1 - v0) * share * share);
                    yaw = yaw * (1 - share) + angle * share;
                    break;
                }
                (previous, position, yaw) = (end, view.Vec3(o + 32), angle);
            }
            result[f] = float.IsFinite(position.LengthSquared()) && float.IsFinite(yaw) ? (position, yaw) : default;
        }
        return result;
    }

    /// <summary>A sequence played on top of others: only the bones it holds, additive ones as they are, and how much it weighs each root bone.</summary>
    internal (BonePose?[][] Frames, float[] Weights, float Fps) Layer(VirtualSequence vs)
    {
        var s = vs.Sequence;
        var (ag, ai) = ResolveAnimation(vs, (s.BlendWidth - 1) / 2, (s.BlendHeight - 1) / 2);
        var desc = groups[ag].Model.Animations[ai];
        var g = groups[vs.Group];
        var decoded = Decode(ag, ai);
        var own = Weights(vs);
        var root = groups[0].Model.Bones;
        var weights = new float[root.Count];
        for (var j = 0; j < weights.Length; j++) if (g.BoneMap[j] is >= 0 and var k) weights[j] = own[k];
        var frames = decoded.Frames.Select(src =>
        {
            // Bones without a track are in their bind pose; for an additive animation that means unchanged.
            var pose = new BonePose?[root.Count];
            if (!s.Delta && !desc.Delta) for (var j = 0; j < pose.Length; j++) if (g.BoneMap[j] is >= 0 and var k) pose[j] = new(g.Model.Bones[k].Position, g.Model.Bones[k].Rotation);
            for (var b = 0; b < src.Length; b++) if (src[b] is { } p && groups[ag].MasterBone[b] is >= 0 and var j) pose[j] = p;
            return pose;
        }).ToArray();
        return (frames, weights, desc.Fps is > 0 and < 1000 ? desc.Fps : FallbackFps);
    }

    internal readonly record struct AutoLayer(VirtualSequence Sequence, int Flags, float Start, float Peak, float Tail, float End);

    /// <summary>mstudioautolayer_t: sequences that always play along with this one.</summary>
    internal IReadOnlyList<AutoLayer> AutoLayers(VirtualSequence vs)
    {
        var (s, m) = (vs.Sequence, groups[vs.Group].Model);
        if (s.AutoLayerCount is <= 0 or > 64) return [];
        var view = new BinaryView(m.Data, m.What);
        var at = s.Offset + view.I32(s.Offset + 152);
        view.Check(at, s.AutoLayerCount, 24, $"sequence '{vs.Name}' layers");
        var found = new List<AutoLayer>();
        for (var i = 0; i < s.AutoLayerCount; i++)
        {
            var o = at + 24L * i;
            if (view.I16(o) is >= 0 and var n && n < m.Sequences.Count && Find(m.Sequences[n].Label) is { } layer)
                found.Add(new(layer, view.I32(o + 4), view.F32(o + 8), view.F32(o + 12), view.F32(o + 16), view.F32(o + 20)));
        }
        return found;
    }

    /// <summary>"base+gesture": the gesture on top of the base (<see cref="GestureLayers"/>), "base+=gesture" without fading in and out; anything else as <see cref="FindOrActivity"/>. Null = the model hasn't got it.</summary>
    public SampledSequence? SampleNamed(string name)
    {
        if (FindOrActivity(name) is { } plain) return Sample(plain);
        if (name.IndexOf('+') is not (> 0 and var plus) || FindOrActivity(name[..plus]) is not { } under) return null;
        var top = name[(plus + 1)..];
        var held = top.StartsWith('=');
        if (held) top = top[1..];
        return FindLayer(top) is { } gesture ? GestureLayers.Bake(this, under, gesture, held) : null;
    }

    /// <summary>Like <see cref="FindOrActivity"/>, but also additive ones, which only make sense on top of others.</summary>
    internal VirtualSequence? FindLayer(string name) =>
        Find(name) ?? sequences.Where(s => string.Equals(s.Sequence.Activity, name, StringComparison.OrdinalIgnoreCase)).MaxBy(s => Math.Abs(s.Sequence.ActivityWeight));

    float[] Weights(VirtualSequence vs)
    {
        var m = groups[vs.Group].Model;
        var s = vs.Sequence;
        var n = m.Bones.Count;
        if (s.WeightListIndex == 0) return Enumerable.Repeat(1f, n).ToArray();
        var view = new BinaryView(m.Data, m.What);
        var at = s.Offset + s.WeightListIndex;
        view.Check(at, n, 4, $"sequence '{vs.Name}' bone weights");
        var w = new float[n];
        for (var i = 0; i < n; i++) w[i] = view.F32(at + 4L * i);
        return w;
    }
}
