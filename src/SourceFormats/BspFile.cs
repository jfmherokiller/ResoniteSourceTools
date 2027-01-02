using SourceFs;

namespace SourceFormats;

/// <summary>Lump indices (public/bspfile.h); the same slots in BSP v19-25.</summary>
public static class BspLumpId
{
    public const int Entities = 0, Planes = 1, TexData = 2, Vertices = 3, Visibility = 4, Nodes = 5, TexInfo = 6, Faces = 7,
        Lighting = 8, Leafs = 10, Edges = 12, SurfEdges = 13, Models = 14, WorldLights = 15, LeafBrushes = 17, Brushes = 18, BrushSides = 19,
        FaceBrushes = 22, FaceBrushList = 23, DispInfo = 26, OriginalFaces = 27, DispVerts = 33, GameLump = 35,
        Primitives = 37, PrimVerts = 38, PrimIndices = 39, Pakfile = 40, TexDataStringData = 43, TexDataStringTable = 44,
        DispTris = 48, LeafAmbientIndexHdr = 51, LeafAmbientIndex = 52, LightingHdr = 53, WorldLightsHdr = 54,
        LeafAmbientHdr = 55, LeafAmbient = 56, FacesHdr = 58, DispMultiblend = 63;
}

/// <summary>
/// A whole BSP in memory with its header: lumps come back decompressed (LZMA) and replaced by lump files
/// (maps/&lt;map&gt;_&lt;tag&gt;_N.lmp) the way the engine loads them, together with the version each lump was written with.
/// </summary>
public sealed class BspFile
{
    readonly MemoryStream data;
    readonly IReadOnlyDictionary<int, (BspLumpFile File, byte[] Data)> lumpFiles;

    BspFile(string name, byte[] bytes, IReadOnlyDictionary<int, (BspLumpFile, byte[])>? overrides)
    {
        Name = name;
        data = new MemoryStream(bytes, writable: false);
        Info = BspProbe.Read(data);
        lumpFiles = overrides ?? new Dictionary<int, (BspLumpFile, byte[])>();
    }

    public string Name { get; }
    public BspInfo Info { get; }
    public int Version => Info.Version;
    public long Length => data.Length;

    /// <summary>Lump files that replace BSP lumps, by lump index.</summary>
    public IReadOnlyDictionary<int, BspLumpFile> LumpFiles => lumpFiles.ToDictionary(p => p.Key, p => p.Value.File);

    /// <summary>The lump's format version: the lump file's when one replaces it, else the BSP header's.</summary>
    public int LumpVersion(int index) => lumpFiles.TryGetValue(index, out var f) ? f.File.Version : Info.Lumps[index].Version;

    /// <summary>Uncompressed lump bytes (empty when the lump is absent).</summary>
    public byte[] Lump(int index) => lumpFiles.TryGetValue(index, out var f) ? f.Data : BspLumps.Read(data, Info, index, Name);

    /// <summary>Uncompressed size of a lump without reading it.</summary>
    public int LumpLength(int index) =>
        lumpFiles.TryGetValue(index, out var f) ? f.Data.Length : Info.Lumps[index].FourCC != 0 ? Info.Lumps[index].FourCC : Info.Lumps[index].Length;

    public static BspFile Read(Stream bsp, string name = "bsp")
    {
        if (bsp.CanSeek) bsp.Position = 0;
        return new BspFile(name, All(bsp), null);
    }

    /// <summary>In one piece where the length is known: a stream that grows takes up to four times as much, and maps go up to 200 MB.</summary>
    static byte[] All(Stream s)
    {
        if (s.CanSeek)
        {
            var bytes = GC.AllocateUninitializedArray<byte>(checked((int)(s.Length - s.Position)));
            s.ReadExactly(bytes);
            return bytes;
        }
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    /// <summary>A mounted map plus the lump files the engine would apply; null when the map isn't mounted.</summary>
    public static BspFile? Load(MountedFileSystem fs, string mapPath, string lumpFileTag = "l")
    {
        using var s = fs.Open(mapPath);
        if (s is null) return null;
        return new BspFile(mapPath, All(s), BspLumps.ReadLumpFiles(fs, mapPath, lumpFileTag));
    }
}
