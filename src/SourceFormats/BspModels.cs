using System.Buffers.Binary;
using System.Numerics;
using SourceFs;

namespace SourceFormats;

/// <summary>One dmodel_t (bspfile.h): model 0 is the world, *N the brush entity models. Bounds are in the model's local space.</summary>
public sealed record BspModel(Vector3 Mins, Vector3 Maxs, Vector3 Origin, int HeadNode, int FirstFace, int NumFaces)
{
    public Vector3 Size => Maxs - Mins;
}

/// <summary>Lump 14 (LUMP_MODELS): 48-byte dmodel_t records, the same layout in BSP v19-25.</summary>
public static class BspModels
{
    public const int Lump = 14;
    public const int RecordSize = 48;

    public static IReadOnlyList<BspModel> Parse(ReadOnlySpan<byte> data, string name = "models")
    {
        if (data.Length % RecordSize != 0)
            throw new InvalidDataException($"{name}: models lump is {data.Length} bytes, not a multiple of {RecordSize}");
        var models = new BspModel[data.Length / RecordSize];
        for (var i = 0; i < models.Length; i++)
        {
            var r = data.Slice(i * RecordSize, RecordSize);
            models[i] = new BspModel(V(r, 0), V(r, 12), V(r, 24), I(r, 36), I(r, 40), I(r, 44));
        }
        return models;
    }

    /// <summary>Reads the models lump of a whole-BSP stream.</summary>
    public static IReadOnlyList<BspModel> Read(Stream bsp, string name = "bsp")
    {
        if (!bsp.CanSeek) { var ms = new MemoryStream(); bsp.CopyTo(ms); bsp = ms; }
        bsp.Position = 0;
        return Parse(BspLumps.Read(bsp, BspProbe.Read(bsp), Lump, name), name);
    }

    /// <summary>The models of a mounted map, honouring a lump file that replaces lump 14; null when the map isn't mounted.</summary>
    public static IReadOnlyList<BspModel>? Load(MountedFileSystem fs, string mapPath)
    {
        if (BspLumps.ReadLumpFile(fs, mapPath, Lump) is var (file, data)) return Parse(data, file.Path);
        using var s = fs.Open(mapPath);
        return s is null ? null : Read(s, mapPath);
    }

    static Vector3 V(ReadOnlySpan<byte> s, int o) => new(F(s, o), F(s, o + 4), F(s, o + 8));
    static float F(ReadOnlySpan<byte> s, int o) => BinaryPrimitives.ReadSingleLittleEndian(s[o..]);
    static int I(ReadOnlySpan<byte> s, int o) => BinaryPrimitives.ReadInt32LittleEndian(s[o..]);
}
