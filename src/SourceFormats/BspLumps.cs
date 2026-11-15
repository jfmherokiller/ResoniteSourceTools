using System.Buffers.Binary;
using SharpCompress.Compressors.LZMA;
using SourceFs;

namespace SourceFormats;

/// <summary>
/// A lump file (maps/&lt;map&gt;_l_N.lmp) that replaced a BSP lump; header per bspfile.h lumpfileheader_t. <see cref="Length"/> is the
/// header's lumpLength (the data may be shorter when the file is truncated); <see cref="Offset"/> is lumpOffset, where the data starts
/// in the file (absolute offsets inside the lump, e.g. game lumps, count from the file start).
/// </summary>
public sealed record BspLumpFile(string Path, int LumpId, int Version, int Length, int MapRevision, int Offset = 20);

/// <summary>Reads lump bytes by index, undoing Valve LZMA compression and applying lump files.</summary>
public static class BspLumps
{
    /// <summary>'LZMA' little-endian (public/tier1/lzmaDecoder.h LZMA_ID).</summary>
    const uint LzmaId = 0x414D5A4C;
    const int LzmaHeaderSize = 17;
    /// <summary>lumpfileheader_t: lumpOffset, lumpID, lumpVersion, lumpLength, mapRevision.</summary>
    const int LumpFileHeaderSize = 20;
    /// <summary>engine MAX_LUMPFILES.</summary>
    public const int MaxLumpFiles = 128;

    /// <summary>Lump <paramref name="index"/> of a whole-BSP stream, decompressed when its fourCC (uncompressed size) is set.</summary>
    public static byte[] Read(Stream bsp, BspInfo info, int index, string name = "bsp")
    {
        var lump = info.Lumps[index];
        if (lump.Length == 0) return [];
        if (lump.Offset <= 0 || lump.Length < 0 || (long)lump.Offset + lump.Length > bsp.Length)
            throw new InvalidDataException($"{name}: lump {index} ({lump.Length} bytes at {lump.Offset}) is outside the {bsp.Length}-byte file");
        var data = new byte[lump.Length];
        bsp.Position = lump.Offset;
        bsp.ReadExactly(data);
        return lump.FourCC != 0 ? Decompress(data, lump.FourCC, $"{name} lump {index}") : data;
    }

    /// <summary>Valve LZMA: { id 'LZMA', actualSize, lzmaSize, properties[5] } then a raw LZMA stream (no end marker needed).</summary>
    public static byte[] Decompress(ReadOnlySpan<byte> data, int expectedSize, string name = "lump")
    {
        if (data.Length < LzmaHeaderSize || BinaryPrimitives.ReadUInt32LittleEndian(data) != LzmaId)
            throw new InvalidDataException($"{name}: fourCC says compressed but there is no LZMA header");
        var actual = BinaryPrimitives.ReadInt32LittleEndian(data[4..]);
        var packed = BinaryPrimitives.ReadInt32LittleEndian(data[8..]);
        if (actual != expectedSize || actual < 0 || packed < 0 || packed > data.Length - LzmaHeaderSize)
            throw new InvalidDataException($"{name}: LZMA header sizes {actual}/{packed} don't match the lump ({expectedSize}/{data.Length - LzmaHeaderSize})");
        var props = data.Slice(12, 5).ToArray();
        using var input = new MemoryStream(data.Slice(LzmaHeaderSize, packed).ToArray(), writable: false);
        using var lzma = LzmaStream.Create(props, input, packed, actual);
        var output = new byte[actual];
        try { lzma.ReadExactly(output); }
        catch (Exception e) when (e is not OutOfMemoryException) // SharpCompress throws its own internal DataErrorException
        { throw new InvalidDataException($"{name}: LZMA data is corrupt ({e.Message})", e); }
        return output;
    }

    /// <summary>
    /// The lump file overriding lump <paramref name="index"/> of <paramref name="mapPath"/>, if any: the engine scans
    /// maps/&lt;map&gt;_l_0.lmp .. _l_127.lmp (format "%s_l_%d.lmp" in engine.dll) and uses the one whose lumpID matches.
    /// L4D2 also ships per-mode files with tag "s" (scavenge) and "h" (survival). The map revision isn't checked:
    /// L4D2's update/ lump files carry placeholder revisions (1234, 0, 1) that differ from their BSPs.
    /// </summary>
    public static (BspLumpFile File, byte[] Data)? ReadLumpFile(MountedFileSystem fs, string mapPath, int index, string tag = "l") =>
        Scan(fs, mapPath, tag, index).TryGetValue(index, out var f) ? f : null;

    /// <summary>Every lump file of a map by lump index (a later _N wins for the same lump, as in <see cref="ReadLumpFile"/>).</summary>
    public static Dictionary<int, (BspLumpFile File, byte[] Data)> ReadLumpFiles(MountedFileSystem fs, string mapPath, string tag = "l") =>
        Scan(fs, mapPath, tag, null);

    static Dictionary<int, (BspLumpFile File, byte[] Data)> Scan(MountedFileSystem fs, string mapPath, string tag, int? only)
    {
        var stem = SourcePath.Normalize(mapPath);
        if (stem.EndsWith(".bsp", StringComparison.Ordinal)) stem = stem[..^4];
        var found = new Dictionary<int, (BspLumpFile, byte[])>();
        for (var i = 0; i < MaxLumpFiles; i++)
        {
            var path = $"{stem}_{tag}_{i}.lmp";
            using var s = fs.Open(path);
            if (s is null) continue;
            var header = new byte[LumpFileHeaderSize];
            if (s.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) < header.Length)
                throw new InvalidDataException($"{path}: shorter than the lump file header");
            var ofs = BinaryPrimitives.ReadInt32LittleEndian(header);
            var id = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4));
            if (only is { } index && id != index) continue;
            var version = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(8));
            var length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(12));
            var revision = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(16));
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            var rest = ms.GetBuffer().AsSpan(0, (int)ms.Length);
            var start = ofs - LumpFileHeaderSize;
            if (start < 0 || length < 0 || start > rest.Length)
                throw new InvalidDataException($"{path}: lump data ({length} bytes at {ofs}) is outside the file");
            // Use lumpLength like the engine, clamped: HL2 ep1's ep1_c17_00_l_0.lmp is one byte (its NUL) short.
            found[id] = (new BspLumpFile(path, id, version, length, revision, ofs), rest.Slice(start, Math.Min(length, rest.Length - start)).ToArray());
        }
        return found;
    }
}
