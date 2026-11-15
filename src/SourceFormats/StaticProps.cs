using System.Numerics;
using SourceFormats.Models;

namespace SourceFormats;

/// <summary>
/// One static prop (StaticPropLump_t, public/gamebspfile.h) widened to a single shape. Fields a version lacks keep the engine's
/// defaults (forced fade scale 1, diffuse modulation opaque white, scale 1). <see cref="Flags"/> holds STATIC_PROP_* bits: the
/// byte at offset 31 in most versions, the uint at offset 64 in SDK 2013's v10 and Black Mesa's v11 (where byte 31 is padding).
/// </summary>
public readonly record struct StaticProp(
    Vector3 Origin, Vector3 Angles, int ModelIndex, int FirstLeaf, int LeafCount, byte Solid, uint Flags, int Skin,
    float FadeMinDist, float FadeMaxDist, Vector3 LightingOrigin, float ForcedFadeScale,
    ushort MinDxLevel, ushort MaxDxLevel, byte MinCpuLevel, byte MaxCpuLevel, byte MinGpuLevel, byte MaxGpuLevel,
    uint DiffuseModulation, bool DisableX360, uint FlagsEx, ushort LightmapResolutionX, ushort LightmapResolutionY, Vector3 Scale)
{
    public const uint FlagFades = 0x1, FlagUseLightingOrigin = 0x2, FlagNoDraw = 0x4, FlagIgnoreNormals = 0x8, FlagNoShadow = 0x10,
        FlagScreenSpaceFade = 0x20, FlagNoPerVertexLighting = 0x40, FlagNoSelfShadowing = 0x80, FlagNoPerTexelLighting = 0x100;
    /// <summary>SOLID_NONE / SOLID_BBOX / SOLID_VPHYSICS (the only values vbsp writes).</summary>
    public const byte SolidNone = 0, SolidBbox = 2, SolidVPhysics = 6;

    /// <summary>Diffuse modulation as RGBA bytes (color32 order r, g, b, a).</summary>
    public (byte R, byte G, byte B, byte A) Color =>
        ((byte)DiffuseModulation, (byte)(DiffuseModulation >> 8), (byte)(DiffuseModulation >> 16), (byte)(DiffuseModulation >> 24));
}

/// <summary>
/// The 'sprp' game lump: { int dictCount; char[128] names } { int leafCount; leaf indices } { int propCount; StaticPropLump_t[] }.
/// Leaf indices are ushort up to v11 and uint in Strata's v12/v13. The record stride comes from the bytes left after the prop count;
/// it must match the version's known size (docs/engine-branches.md "Static props"). Unknown versions are read up to the shared
/// 56-byte v4 prefix when the derived stride is at least that long.
/// </summary>
public sealed class StaticPropLump
{
    public const int NameLength = 128;
    /// <summary>Origin sanity limit: twice MAX_COORD_INTEGER (16384, worldsize.h), leaving room for branches that raise it.</summary>
    public const float MaxCoord = 32768f;

    public required int Version { get; init; }
    public required int Stride { get; init; }
    /// <summary>False when the version's layout isn't known and only the v4 prefix was decoded.</summary>
    public required bool KnownLayout { get; init; }
    public required string[] Models { get; init; }
    /// <summary>BSP leaf indices; props reference runs of them with FirstLeaf/LeafCount.</summary>
    public required int[] Leaves { get; init; }
    public required StaticProp[] Props { get; init; }

    public string ModelName(in StaticProp p) => (uint)p.ModelIndex < (uint)Models.Length ? Models[p.ModelIndex] : "";

    /// <summary>StaticPropLump_t size per version; null where the version wasn't seen locally (see docs for CS:GO's conflicting v10/v11).</summary>
    public static int? KnownStride(int version) => version switch
    {
        4 => 56, 5 => 60, 6 => 64, 7 => 68, 8 => 68, 9 => 72, 10 => 72, 11 => 80, 13 => 88, _ => null,
    };

    /// <summary>The map's sprp lump, or null when it has none.</summary>
    public static StaticPropLump? Read(BspFile bsp) => Read(GameLumps.Read(bsp));

    public static StaticPropLump? Read(GameLumps lumps) =>
        lumps.Find(GameLumps.StaticProps) is { } e ? Parse(lumps.Data(e), e.Version, $"{lumps.Name} sprp v{e.Version}") : null;

    public static StaticPropLump Parse(byte[] data, int version, string what = "sprp")
    {
        var v = new BinaryView(data, what);
        long o = 0;
        var dictCount = v.I32(o); o += 4;
        v.Check(o, dictCount, NameLength, "model dictionary");
        var models = new string[dictCount];
        for (var i = 0; i < dictCount; i++, o += NameLength) models[i] = v.FixedString(o, NameLength);

        var leafSize = version >= 12 ? 4 : 2;
        var leafCount = v.I32(o); o += 4;
        v.Check(o, leafCount, leafSize, "leaf list");
        var leaves = new int[leafCount];
        for (var i = 0; i < leafCount; i++, o += leafSize) leaves[i] = leafSize == 4 ? v.I32(o) : v.U16(o);

        var count = v.I32(o); o += 4;
        var remaining = data.Length - o;
        if (count < 0 || (count == 0 && remaining != 0))
            throw new InvalidDataException($"{what}: {count} props with {remaining} bytes left");
        var known = KnownStride(version);
        var stride = count == 0 ? known ?? 0 : (int)(remaining / count);
        if (count > 0 && remaining % count != 0)
            throw new InvalidDataException($"{what}: {remaining} prop bytes don't divide into {count} props");
        if (known is { } k && count > 0 && stride != k)
            throw new InvalidDataException($"{what}: props are {stride} bytes, version {version} should be {k}");
        if (known is null && count > 0 && stride < 56)
            throw new InvalidDataException($"{what}: unknown version with {stride}-byte props (shorter than the v4 prefix)");

        var props = new StaticProp[count];
        for (var i = 0; i < count; i++, o += stride) props[i] = ReadProp(v, o, version, known is not null);
        return new StaticPropLump { Version = version, Stride = stride, KnownLayout = known is not null, Models = models, Leaves = leaves, Props = props };
    }

    static StaticProp ReadProp(BinaryView v, long o, int version, bool known)
    {
        // Offsets 0-55 are shared by every version (StaticPropLumpV4_t).
        var sdk2013Flags = known && version is 10 or 11; // byte 31 is padding, flags are the uint at 64
        var p = new StaticProp(v.Vec3(o), v.Vec3(o + 12), v.U16(o + 24), v.U16(o + 26), v.U16(o + 28), v.U8(o + 30),
            sdk2013Flags ? 0u : v.U8(o + 31), v.I32(o + 32), v.F32(o + 36), v.F32(o + 40), v.Vec3(o + 44), 1f,
            0, 0, 0, 0, 0, 0, 0xFFFFFFFF, false, 0, 0, 0, Vector3.One);
        if (!known || version < 5) return p;
        p = p with { ForcedFadeScale = v.F32(o + 56) };
        switch (version)
        {
            case 6 or 7 or 10 or 11:
                p = p with { MinDxLevel = v.U16(o + 60), MaxDxLevel = v.U16(o + 62) };
                break;
            case 8 or 9 or 13:
                p = p with { MinCpuLevel = v.U8(o + 60), MaxCpuLevel = v.U8(o + 61), MinGpuLevel = v.U8(o + 62), MaxGpuLevel = v.U8(o + 63) };
                break;
        }
        switch (version)
        {
            case 7 or 8:
                p = p with { DiffuseModulation = (uint)v.I32(o + 64) };
                break;
            case 9:
                p = p with { DiffuseModulation = (uint)v.I32(o + 64), DisableX360 = v.U8(o + 68) != 0 };
                break;
            case 10 or 11: // SDK 2013 v10; Black Mesa's v11 appends color32 diffuse + 4 zero bytes
                p = p with { Flags = (uint)v.I32(o + 64), LightmapResolutionX = v.U16(o + 68), LightmapResolutionY = v.U16(o + 70) };
                if (version == 11) p = p with { DiffuseModulation = (uint)v.I32(o + 72) };
                break;
            case 13: // Strata: v9 + uint flagsEx + Vector scale (bsp_tool strata.py StaticPropv13)
                p = p with { DiffuseModulation = (uint)v.I32(o + 64), DisableX360 = v.I32(o + 68) != 0, FlagsEx = (uint)v.I32(o + 72), Scale = v.Vec3(o + 76) };
                break;
        }
        return p;
    }

    /// <summary>
    /// Cross-reference checks: model index in the dictionary, leaf run inside the leaf list, leaf indices below
    /// <paramref name="bspLeafCount"/> (when known), finite transforms, origin inside <paramref name="worldBounds"/> grown by
    /// <paramref name="margin"/>.
    /// </summary>
    public List<string> Validate(int? bspLeafCount = null, (Vector3 Mins, Vector3 Maxs)? worldBounds = null, float margin = 64f)
    {
        var problems = new List<string>();
        void Add(string p) { if (problems.Count < 50) problems.Add(p); }
        for (var i = 0; i < Models.Length; i++)
            if (!Models[i].EndsWith(".mdl", StringComparison.OrdinalIgnoreCase)) Add($"model {i} '{Models[i]}' is not an .mdl");
        if (bspLeafCount is { } n)
            for (var i = 0; i < Leaves.Length; i++)
                if ((uint)Leaves[i] >= (uint)n) Add($"leaf list {i}: leaf {Leaves[i]} >= {n}");
        for (var i = 0; i < Props.Length; i++)
        {
            var p = Props[i];
            if ((uint)p.ModelIndex >= (uint)Models.Length) Add($"prop {i}: model {p.ModelIndex} >= {Models.Length}");
            if (p.FirstLeaf + p.LeafCount > Leaves.Length) Add($"prop {i}: leaves {p.FirstLeaf}+{p.LeafCount} > {Leaves.Length}");
            if (!Finite(p.Origin) || !Finite(p.Angles) || !Finite(p.Scale) || !float.IsFinite(p.FadeMinDist) || !float.IsFinite(p.FadeMaxDist))
                Add($"prop {i}: non-finite transform or fade");
            else if (MathF.Max(MathF.Abs(p.Origin.X), MathF.Max(MathF.Abs(p.Origin.Y), MathF.Abs(p.Origin.Z))) > MaxCoord)
                Add($"prop {i} ({ModelName(p)}): origin {p.Origin} is past +-{MaxCoord}");
            // A long model can hang its origin outside the world (ep2_outland_03 track_1664_01, 208 units out) while vbsp still
            // found leaves for its bounds; only a prop outside the bounds that touches no leaf is misplaced.
            else if (p.LeafCount == 0 && worldBounds is { } b && (Vector3.Min(p.Origin, b.Mins - new Vector3(margin)) != b.Mins - new Vector3(margin) ||
                                                                  Vector3.Max(p.Origin, b.Maxs + new Vector3(margin)) != b.Maxs + new Vector3(margin)))
                Add($"prop {i} ({ModelName(p)}): origin {p.Origin} is outside the world bounds {b.Mins}..{b.Maxs} and in no leaf");
            if (p.Solid is not (StaticProp.SolidNone or StaticProp.SolidBbox or StaticProp.SolidVPhysics)) Add($"prop {i}: solid {p.Solid}");
        }
        return problems;
    }

    static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    /// <summary>Leaf count of LUMP_LEAFS: dleaf_t is 56 bytes in v0 (with the v19 ambient cube) and Strata's v2, 32 in v1.</summary>
    public static int? BspLeafCount(BspFile bsp)
    {
        var stride = bsp.LumpVersion(BspLumpId.Leafs) switch { 0 or 2 => 56, 1 => 32, _ => 0 };
        var length = bsp.LumpLength(BspLumpId.Leafs);
        return stride == 0 || length % stride != 0 ? null : length / stride;
    }
}

/// <summary>dprp sprite entry (DetailSpriteDictLump_t, 32 bytes): quad corners and texcoords in the detail sprite sheet.</summary>
public readonly record struct DetailSprite(Vector2 UpperLeft, Vector2 LowerRight, Vector2 TexUpperLeft, Vector2 TexLowerRight);

/// <summary>DetailObjectLump_t (52 bytes). Type 0 = model (index into the model dictionary), 1 = sprite, 2/3 = shaped sprites.</summary>
public readonly record struct DetailObject(
    Vector3 Origin, Vector3 Angles, int DetailModel, int Leaf, uint Lighting, uint LightStyles, byte LightStyleCount,
    byte SwayAmount, byte ShapeAngle, byte ShapeSize, byte Orientation, byte Type, float Scale);

/// <summary>
/// The 'dprp' game lump (v4 everywhere locally): model names, sprite dictionary, detail objects. 'dplt'/'dplh' (detail prop
/// light styles, 5 bytes each: ColorRGBExp32 + style) are counted, not decoded.
/// </summary>
public sealed class DetailPropLump
{
    public const int SpriteStride = 32, ObjectStride = 52;

    public required int Version { get; init; }
    public required string[] Models { get; init; }
    public required DetailSprite[] Sprites { get; init; }
    public required DetailObject[] Objects { get; init; }

    public static DetailPropLump? Read(GameLumps lumps) =>
        lumps.Find(GameLumps.DetailProps) is { } e ? Parse(lumps.Data(e), e.Version, $"{lumps.Name} dprp v{e.Version}") : null;

    public static DetailPropLump Parse(byte[] data, int version, string what = "dprp")
    {
        if (version != 4) throw new InvalidDataException($"{what}: only version 4 is known");
        var v = new BinaryView(data, what);
        long o = 0;
        var n = v.I32(o); o += 4;
        v.Check(o, n, StaticPropLump.NameLength, "model dictionary");
        var models = new string[n];
        for (var i = 0; i < n; i++, o += StaticPropLump.NameLength) models[i] = v.FixedString(o, StaticPropLump.NameLength);
        n = v.I32(o); o += 4;
        v.Check(o, n, SpriteStride, "sprite dictionary");
        var sprites = new DetailSprite[n];
        for (var i = 0; i < n; i++, o += SpriteStride) sprites[i] = new DetailSprite(v.Vec2(o), v.Vec2(o + 8), v.Vec2(o + 16), v.Vec2(o + 24));
        n = v.I32(o); o += 4;
        v.Check(o, n, ObjectStride, "detail objects");
        if (o + (long)n * ObjectStride != data.Length)
            throw new InvalidDataException($"{what}: {n} detail objects leave {data.Length - o - (long)n * ObjectStride} trailing bytes");
        var objects = new DetailObject[n];
        for (var i = 0; i < n; i++, o += ObjectStride)
            objects[i] = new DetailObject(v.Vec3(o), v.Vec3(o + 12), v.U16(o + 24), v.U16(o + 26), (uint)v.I32(o + 28), (uint)v.I32(o + 32),
                v.U8(o + 36), v.U8(o + 37), v.U8(o + 38), v.U8(o + 39), v.U8(o + 40), v.U8(o + 44), v.F32(o + 48));
        return new DetailPropLump { Version = version, Models = models, Sprites = sprites, Objects = objects };
    }

    public List<string> Validate(int? bspLeafCount = null)
    {
        var problems = new List<string>();
        for (var i = 0; i < Objects.Length && problems.Count < 50; i++)
        {
            var d = Objects[i];
            var dict = d.Type == 0 ? Models.Length : Sprites.Length;
            if (d.DetailModel >= dict) problems.Add($"detail {i}: {(d.Type == 0 ? "model" : "sprite")} {d.DetailModel} >= {dict}");
            if (d.Type > 3) problems.Add($"detail {i}: type {d.Type}");
            if (bspLeafCount is { } n && d.Leaf >= n) problems.Add($"detail {i}: leaf {d.Leaf} >= {n}");
        }
        return problems;
    }

    /// <summary>Entries in a 'dplt'/'dplh' lump (int count + 5-byte DetailPropLightstylesLump_t).</summary>
    public static int LightStyleCount(byte[] data, string what = "dplt")
    {
        if (data.Length < 4) return 0;
        var n = BitConverter.ToInt32(data, 0);
        if (n < 0 || 4L + n * 5L != data.Length) throw new InvalidDataException($"{what}: {n} light styles don't fill {data.Length} bytes");
        return n;
    }
}
