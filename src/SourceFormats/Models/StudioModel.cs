using System.Numerics;

namespace SourceFormats.Models;

// Layouts follow public/studio.h (alliedmodders/hl2sdk sdk2013 and portal2 branches); offsets are documented per struct.

/// <summary>mstudiobone_t (216 bytes). Pose is local to the parent; <see cref="PoseToBone"/> is the inverse bind matrix.</summary>
public sealed record StudioBone(
    string Name, int Parent, Vector3 Position, Quaternion Rotation, Vector3 EulerRotation, Vector3 PositionScale, Vector3 RotationScale,
    Matrix4x4 PoseToBone, int Flags, int ProcType, int PhysicsBone, string SurfaceProp, int Contents);

/// <summary>mstudiobodyparts_t: one bodygroup; exactly one of its <see cref="Models"/> is shown (index = body / Base % count).</summary>
public sealed record StudioBodyPart(string Name, int Base, IReadOnlyList<StudioSubModel> Models);

/// <summary>mstudiomodel_t. <see cref="VertexStart"/> indexes the VVD LOD0 (fixed-up) vertex array.</summary>
public sealed record StudioSubModel(
    string Name, float BoundingRadius, int VertexCount, int VertexStart, int TangentStart, int EyeballCount, IReadOnlyList<StudioMesh> Meshes)
{
    public IReadOnlyList<StudioEyeball> Eyeballs { get; init; } = [];
}

/// <summary>mstudiomesh_t. <see cref="Material"/> is a skin reference (column of the skin table); vertices are model-relative.</summary>
public sealed record StudioMesh(
    int Material, int VertexCount, int VertexOffset, int MaterialType, int MaterialParam, int Id, Vector3 Center,
    IReadOnlyList<int> LodVertexCounts, IReadOnlyList<StudioFlex> Flexes);

/// <summary>mstudioflex_t: a blendshape on one mesh; vertex indices are mesh-relative.</summary>
public sealed record StudioFlex(int FlexDesc, int FlexPair, Vector4 Targets, bool Wrinkle, IReadOnlyList<StudioVertAnim> Vertices);

/// <summary>mstudiovertanim_t (16 bytes; 18 with a wrinkle delta). Deltas are float16 in the file.</summary>
public readonly record struct StudioVertAnim(int Index, byte Speed, byte Side, Vector3 PositionDelta, Vector3 NormalDelta, float WrinkleDelta);

/// <summary>mstudiotexture_t: a material name, searched in each <see cref="StudioModel.TextureDirs"/> entry in order.</summary>
public sealed record StudioTexture(string Name, int Flags);

/// <summary>mstudioattachment_t: a named transform relative to <see cref="Bone"/>.</summary>
public sealed record StudioAttachment(string Name, int Flags, int Bone, Matrix4x4 Local);

/// <summary>mstudioflexcontroller_t: a slider (type = group, e.g. "phoneme"/"eyes") mapped to flexes through the flex rules.</summary>
public sealed record StudioFlexController(string Type, string Name, int LocalToGlobal, float Min, float Max);

/// <summary>mstudioflexop_t: a step of a little stack machine; the operand is an index or, for constants, a float.</summary>
public readonly record struct StudioFlexOp(int Op, int Operand)
{
    public float Value => BitConverter.Int32BitsToSingle(Operand);
}

/// <summary>mstudioflexrule_t: works out one flex.</summary>
public sealed record StudioFlexRule(int Flex, IReadOnlyList<StudioFlexOp> Ops);

/// <summary>mstudioposeparamdesc_t.</summary>
public sealed record StudioPoseParameter(string Name, int Flags, float Start, float End, float Loop);

/// <summary>mstudioevent_t.</summary>
public sealed record StudioEvent(float Cycle, int Event, int Type, string Options, string Name);

/// <summary>mstudioseqdesc_t (212 bytes): a playable sequence blending <see cref="Animations"/> (local anim desc indices, groupsize[0] x groupsize[1]).</summary>
public sealed record StudioSequence(
    string Label, string Activity, int ActivityWeight, int Flags, Vector3 BoundsMin, Vector3 BoundsMax,
    int BlendWidth, int BlendHeight, IReadOnlyList<int> Animations, float FadeIn, float FadeOut, IReadOnlyList<StudioEvent> Events)
{
    public bool Looping => (Flags & 0x0001) != 0; // STUDIO_LOOPING
    public bool Delta => (Flags & 0x0004) != 0; // STUDIO_DELTA
    /// <summary>File offset of this mstudioseqdesc_t.</summary>
    public long Offset { get; init; }
    /// <summary>weightlistindex: one float per bone of this model (0 = the sequence doesn't pose that bone); read by the animation decoder.</summary>
    public int WeightListIndex { get; init; }
    /// <summary>Pose parameter index driving each blend axis (paramindex[2]; -1 = none).</summary>
    public (int X, int Y) BlendParameters { get; init; } = (-1, -1);
    public int AutoLayerCount { get; init; }
    public int IkRuleCount { get; init; }
}

/// <summary>mstudioanimdesc_t (100 bytes). Per-bone data is decoded by <see cref="StudioAnimationDecoder"/>; its offsets are relative to <see cref="Offset"/>.</summary>
public sealed record StudioAnimation(string Name, float Fps, int Flags, int FrameCount, int AnimBlock, int SectionFrames)
{
    /// <summary>File offset of this mstudioanimdesc_t (every *index field is relative to it).</summary>
    public long Offset { get; init; }
    public int AnimIndex { get; init; }
    public int SectionIndex { get; init; }
    public int MovementCount { get; init; }
    /// <summary>movementindex: mstudiomovement_t[], from <see cref="Offset"/>.</summary>
    public int MovementIndex { get; init; }
    public int IkRuleCount { get; init; }
    public int LocalHierarchyCount { get; init; }
    public int ZeroFrameCount { get; init; }
    public bool Delta => (Flags & 0x0004) != 0;     // STUDIO_DELTA
    public bool AllZeros => (Flags & 0x0020) != 0;  // STUDIO_ALLZEROS
    public bool FrameAnim => (Flags & 0x0040) != 0; // STUDIO_FRAMEANIM (Portal 2/CS:GO studio.h: frame-major encoding)
}

/// <summary>mstudioanimblock_t: byte range of one external block in the model's .ani file.</summary>
public readonly record struct StudioAnimBlock(int DataStart, int DataEnd);

/// <summary>mstudiomodelgroup_t: an `$includemodel` (usually shared animations).</summary>
public sealed record StudioIncludeModel(string Label, string Name);

/// <summary>
/// A studio model header (.mdl, IDST v44-49): skeleton, bodygroups, materials, skins, flexes, attachments and sequence headers.
/// Geometry lives in the VVD/VTX companions (<see cref="SourceModel"/>).
/// </summary>
public sealed class StudioModel
{
    public const int HeaderSize = 408;
    public int Version { get; private init; }
    public int Checksum { get; private init; }
    public string Name { get; private init; } = "";
    public int Flags { get; private init; }
    public Vector3 EyePosition { get; private init; }
    public Vector3 IllumPosition { get; private init; }
    public Vector3 HullMin { get; private init; }
    public Vector3 HullMax { get; private init; }
    public Vector3 ViewMin { get; private init; }
    public Vector3 ViewMax { get; private init; }
    public float Mass { get; private init; }
    public int Contents { get; private init; }
    public string SurfaceProp { get; private init; } = "";
    public string KeyValues { get; private init; } = "";
    public int RootLod { get; private init; }
    public int AllowedRootLods { get; private init; }
    public IReadOnlyList<StudioBone> Bones { get; private init; } = [];
    public IReadOnlyList<StudioBodyPart> BodyParts { get; private init; } = [];
    public IReadOnlyList<StudioTexture> Textures { get; private init; } = [];
    /// <summary>`$cdmaterials` dirs under materials/, with forward slashes and a trailing slash (or empty).</summary>
    public IReadOnlyList<string> TextureDirs { get; private init; } = [];
    public int SkinReferenceCount { get; private init; }
    /// <summary>Skin families: each row maps a skin reference (<see cref="StudioMesh.Material"/>) to a <see cref="Textures"/> index.</summary>
    public IReadOnlyList<IReadOnlyList<int>> SkinFamilies { get; private init; } = [];
    public IReadOnlyList<StudioAttachment> Attachments { get; private init; } = [];
    public IReadOnlyList<string> FlexDescriptors { get; private init; } = [];
    public IReadOnlyList<StudioFlexController> FlexControllers { get; private init; } = [];
    public int FlexRuleCount { get; private init; }
    /// <summary>How sliders become flexes; read when first asked for, since only faces that move need it.</summary>
    public IReadOnlyList<StudioFlexRule> FlexRules => flexRules ??= List(new BinaryView(Data, What), 276, 12, (o, _) =>
        new StudioFlexRule(new BinaryView(Data, What).I32(o), List(new BinaryView(Data, What), new BinaryView(Data, What).I32(o + 4), o + new BinaryView(Data, What).I32(o + 8), 8,
            (p, _) => new StudioFlexOp(new BinaryView(Data, What).I32(p), new BinaryView(Data, What).I32(p + 4)), "flex ops")));
    IReadOnlyList<StudioFlexRule>? flexRules;
    public IReadOnlyList<StudioPoseParameter> PoseParameters { get; private init; } = [];
    public IReadOnlyList<StudioSequence> Sequences { get; private init; } = [];
    public IReadOnlyList<StudioAnimation> Animations { get; private init; } = [];
    public IReadOnlyList<StudioIncludeModel> IncludeModels { get; private init; } = [];
    /// <summary>External animation block file (`$animblocksize` models, e.g. `models/x.ani`), or empty.</summary>
    public string AnimBlockName { get; private init; } = "";
    /// <summary>Block 0 is unused (animblock 0 = data inside the .mdl).</summary>
    public IReadOnlyList<StudioAnimBlock> AnimBlocks { get; private init; } = [];
    /// <summary>The .mdl bytes; animation data is decoded from them on demand.</summary>
    internal byte[] Data { get; private init; } = [];
    internal string What { get; private init; } = "mdl";
    public int HitboxSetCount { get; private init; }
    /// <summary>studiohdr2_t was present (offset 400 non-zero and in range).</summary>
    public bool HasHeader2 { get; private init; }
    public int IllumPositionAttachment { get; private init; }
    public float MaxEyeDeflection { get; private init; }

    public bool IsStaticProp => (Flags & 0x10) != 0; // STUDIOHDR_FLAGS_STATIC_PROP

    public static StudioModel Load(Stream s)
    {
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return Load(ms.ToArray());
    }

    public static StudioModel Load(byte[] data, string what = "mdl")
    {
        var b = new BinaryView(data, what);
        if (HeaderProbes.MdlVersion(data) is not { } version) throw new InvalidDataException($"{what}: not an IDST studio model");
        if (version is < 44 or > 49) throw new InvalidDataException($"{what}: unsupported MDL version {version}");
        if (data.Length < HeaderSize) throw new InvalidDataException($"{what}: truncated header");

        var textures = List(b, 204, 64, (o, _) => new StudioTexture(b.RelString(o, b.I32(o)).Replace('\\', '/'), b.I32(o + 4)));
        var dirs = List(b, 212, 4, (o, _) => NormalizeDir(b.CString(b.I32(o))));
        var numSkinRef = b.I32(220);
        var numFamilies = b.I32(224);
        var skinIndex = b.I32(228);
        if (numSkinRef < 0 || numFamilies < 0) throw new InvalidDataException($"{what}: bad skin table size {numFamilies} x {numSkinRef}");
        b.Check(skinIndex, (long)numSkinRef * numFamilies, 2, "skin table");
        var families = new List<IReadOnlyList<int>>();
        for (var f = 0; f < numFamilies; f++)
            families.Add(Enumerable.Range(0, numSkinRef).Select(r => (int)b.I16(skinIndex + 2L * (f * numSkinRef + r))).ToArray());

        var anims = List(b, 180, 100, (o, _) => new StudioAnimation(b.RelString(o, b.I32(o + 4)), b.F32(o + 8), b.I32(o + 12), b.I32(o + 16),
            b.I32(o + 52), b.I32(o + 84))
        {
            Offset = o, MovementCount = b.I32(o + 20), MovementIndex = b.I32(o + 24), AnimIndex = b.I32(o + 56), IkRuleCount = b.I32(o + 60), LocalHierarchyCount = b.I32(o + 72),
            SectionIndex = b.I32(o + 80), ZeroFrameCount = b.I16(o + 90),
        });

        var hdr2 = b.I32(400);
        var hasHdr2 = hdr2 > 0 && hdr2 + 64 <= data.Length;
        var name = b.FixedString(12, 64);
        // studiohdr2 sznameindex (offset 20, relative to studiohdr2) carries names longer than 64 chars.
        if (hasHdr2 && b.I32(hdr2 + 20) is var longName and > 0 && hdr2 + longName < data.Length) name = b.CString(hdr2 + longName);

        return new StudioModel
        {
            Version = version,
            Checksum = b.I32(8),
            Name = name.Replace('\\', '/'),
            EyePosition = b.Vec3(80), IllumPosition = b.Vec3(92),
            HullMin = b.Vec3(104), HullMax = b.Vec3(116), ViewMin = b.Vec3(128), ViewMax = b.Vec3(140),
            Flags = b.I32(152),
            Bones = List(b, 156, 216, ReadBone(b)),
            HitboxSetCount = b.I32(172),
            Animations = anims,
            Sequences = List(b, 188, 212, ReadSequence(b)),
            Textures = textures,
            TextureDirs = dirs,
            SkinReferenceCount = numSkinRef,
            SkinFamilies = families,
            BodyParts = List(b, 232, 16, ReadBodyPart(b)),
            Attachments = List(b, 240, 92, (o, _) => new StudioAttachment(b.RelString(o, b.I32(o)), b.I32(o + 4), b.I32(o + 8), b.Mat3x4(o + 12))),
            FlexDescriptors = List(b, 260, 4, (o, _) => b.RelString(o, b.I32(o))),
            FlexControllers = List(b, 268, 20, (o, _) => new StudioFlexController(b.RelString(o, b.I32(o)), b.RelString(o, b.I32(o + 4)),
                b.I32(o + 8), b.F32(o + 12), b.F32(o + 16))),
            FlexRuleCount = b.I32(276),
            PoseParameters = List(b, 300, 20, (o, _) => new StudioPoseParameter(b.RelString(o, b.I32(o)), b.I32(o + 4), b.F32(o + 8), b.F32(o + 12), b.F32(o + 16))),
            SurfaceProp = b.I32(308) is var sp and > 0 ? b.CString(sp) : "",
            KeyValues = b.I32(316) is var kvSize and > 0 ? b.FixedString(b.I32(312), kvSize) : "",
            Mass = b.F32(328),
            Contents = b.I32(332),
            IncludeModels = List(b, 336, 8, (o, _) => new StudioIncludeModel(b.RelString(o, b.I32(o)), b.RelString(o, b.I32(o + 4)).Replace('\\', '/'))),
            AnimBlockName = b.I32(348) is var abn and > 0 ? b.CString(abn).Replace('\\', '/') : "",
            AnimBlocks = List(b, 352, 8, (o, _) => new StudioAnimBlock(b.I32(o), b.I32(o + 4))),
            Data = data,
            What = what,
            RootLod = b.U8(377),
            AllowedRootLods = b.U8(378),
            HasHeader2 = hasHdr2,
            IllumPositionAttachment = hasHdr2 ? b.I32(hdr2 + 8) : 0,
            MaxEyeDeflection = hasHdr2 ? b.F32(hdr2 + 12) : 0,
        };
    }

    /// <summary>
    /// Material paths (no extension, under materials/) for a skin reference in a skin family, in `$cdmaterials` search order.
    /// The engine takes the first that exists; out-of-range families fall back to family 0 like the engine.
    /// </summary>
    public IEnumerable<string> MaterialCandidates(int skinReference, int skinFamily = 0)
    {
        if (SkinFamilies.Count == 0) yield break;
        var family = SkinFamilies[skinFamily >= 0 && skinFamily < SkinFamilies.Count ? skinFamily : 0];
        if (skinReference < 0 || skinReference >= family.Count) yield break;
        var tex = family[skinReference];
        if (tex < 0 || tex >= Textures.Count) yield break;
        var name = Textures[tex].Name.TrimStart('/');
        foreach (var dir in TextureDirs.Count == 0 ? [""] : TextureDirs)
            yield return (dir + name).ToLowerInvariant();
    }

    static string NormalizeDir(string d)
    {
        d = d.Replace('\\', '/').Trim('/');
        return d.Length == 0 ? "" : d + "/";
    }

    // A (count, offset) pair in the header at `countAt`, offset at countAt + 4.
    static IReadOnlyList<T> List<T>(BinaryView b, int countAt, int stride, Func<long, int, T> read) =>
        List(b, b.I32(countAt), b.I32(countAt + 4), stride, read, $"header field {countAt}");

    static IReadOnlyList<T> List<T>(BinaryView b, int count, long offset, int stride, Func<long, int, T> read, string field)
    {
        if (count == 0) return [];
        b.Check(offset, count, stride, field);
        var list = new T[count];
        for (var i = 0; i < count; i++) list[i] = read(offset + (long)i * stride, i);
        return list;
    }

    static Func<long, int, StudioBone> ReadBone(BinaryView b) => (o, _) => new StudioBone(
        b.RelString(o, b.I32(o)), b.I32(o + 4), b.Vec3(o + 32), b.Quat(o + 44), b.Vec3(o + 60), b.Vec3(o + 72), b.Vec3(o + 84),
        b.Mat3x4(o + 96), b.I32(o + 160), b.I32(o + 164), b.I32(o + 172), b.RelString(o, b.I32(o + 176)), b.I32(o + 180));

    static Func<long, int, StudioSequence> ReadSequence(BinaryView b) => (o, _) =>
    {
        var w = b.I32(o + 68);
        var h = b.I32(o + 72);
        if (w < 0 || h < 0 || (long)w * h > 1_000_000) throw new InvalidDataException($"sequence at {o}: blend grid {w} x {h}");
        var animIndex = b.I32(o + 60);
        var anims = List(b, w * h, o + animIndex, 2, (a, _) => (int)b.I16(a), "sequence anims");
        var events = List(b, b.I32(o + 24), o + b.I32(o + 28), 80, (e, _) => new StudioEvent(b.F32(e), b.I32(e + 4), b.I32(e + 8),
            b.FixedString(e + 12, 64), b.RelString(e, b.I32(e + 76))), "sequence events");
        var weightIndex = b.I32(o + 156);
        return new StudioSequence(b.RelString(o, b.I32(o + 4)), b.RelString(o, b.I32(o + 8)), b.I32(o + 20), b.I32(o + 12),
            b.Vec3(o + 32), b.Vec3(o + 44), w, h, anims, b.F32(o + 104), b.F32(o + 108), events)
        {
            Offset = o, WeightListIndex = weightIndex, BlendParameters = (b.I32(o + 76), b.I32(o + 80)), IkRuleCount = b.I32(o + 144),
            AutoLayerCount = b.I32(o + 148),
        };
    };

    static Func<long, int, StudioBodyPart> ReadBodyPart(BinaryView b) => (o, _) =>
        new StudioBodyPart(b.RelString(o, b.I32(o)), b.I32(o + 8), List(b, b.I32(o + 4), o + b.I32(o + 12), 148, ReadModel(b), "models"));

    static Func<long, int, StudioSubModel> ReadModel(BinaryView b) => (o, _) =>
    {
        var vertexIndex = b.I32(o + 84);
        var tangentIndex = b.I32(o + 88);
        return new StudioSubModel(b.FixedString(o, 64), b.F32(o + 68), b.I32(o + 80), vertexIndex / 48, tangentIndex / 16, b.I32(o + 100),
            List(b, b.I32(o + 72), o + b.I32(o + 76), 116, ReadMesh(b), "meshes"))
        {
            Eyeballs = List(b, b.I32(o + 100), o + b.I32(o + 104), 172, (e, _) => new StudioEyeball(b.I32(e + 4), b.Vec3(e + 8), b.F32(e + 20), b.F32(e + 24), b.Vec3(e + 28), b.Vec3(e + 40), b.F32(e + 60))
            {
                UpperFlexes = [b.I32(e + 68), b.I32(e + 72), b.I32(e + 76)], LowerFlexes = [b.I32(e + 80), b.I32(e + 84), b.I32(e + 88)],
                UpperTargets = b.Vec3(e + 92), LowerTargets = b.Vec3(e + 104), UpperLid = b.I32(e + 116), LowerLid = b.I32(e + 120), NoLids = b.U8(e + 140) != 0,
            }, "eyeballs"),
        };
    };

    static Func<long, int, StudioMesh> ReadMesh(BinaryView b) => (o, _) =>
    {
        var lods = Enumerable.Range(0, 8).Select(i => b.I32(o + 52 + 4 * i)).ToArray();
        return new StudioMesh(b.I32(o), b.I32(o + 8), b.I32(o + 12), b.I32(o + 24), b.I32(o + 28), b.I32(o + 32), b.Vec3(o + 36), lods,
            List(b, b.I32(o + 16), o + b.I32(o + 20), 60, ReadFlex(b), "flexes"));
    };

    static Func<long, int, StudioFlex> ReadFlex(BinaryView b) => (o, _) =>
    {
        var wrinkle = b.U8(o + 32) == 1; // STUDIO_VERT_ANIM_WRINKLE
        var verts = List(b, b.I32(o + 20), o + b.I32(o + 24), wrinkle ? 18 : 16, (v, _) => new StudioVertAnim(
            b.U16(v), b.U8(v + 2), b.U8(v + 3),
            new(b.F16(v + 4), b.F16(v + 6), b.F16(v + 8)), new(b.F16(v + 10), b.F16(v + 12), b.F16(v + 14)),
            wrinkle ? b.I16(v + 16) / 32767f : 0), "flex vertices");
        return new StudioFlex(b.I32(o), b.I32(o + 28), b.Vec4(o + 4), wrinkle, verts);
    };
}
