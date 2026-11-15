using System.Buffers.Binary;

namespace SourceFormats;

/// <summary>dgamelump_t (public/gamebspfile.h): a FourCC-tagged sub-lump of LUMP_GAME_LUMP with its own version.</summary>
public readonly record struct GameLumpEntry(int Id, ushort Flags, ushort Version, int FileOffset, int FileLength)
{
    /// <summary>GAMELUMPFLAG_COMPRESSED: the data is Valve LZMA; <see cref="FileLength"/> is then the uncompressed size.</summary>
    public bool Compressed => (Flags & 1) != 0;
    /// <summary>The id as text, e.g. "sprp" (stored big-endian-as-int, so 'sprp' reads 0x73707270).</summary>
    public string Tag => Id == 0 ? "" : new string([(char)(Id >> 24 & 0xFF), (char)(Id >> 16 & 0xFF), (char)(Id >> 8 & 0xFF), (char)(Id & 0xFF)]);
    public static int MakeId(string tag) => tag[0] << 24 | tag[1] << 16 | tag[2] << 8 | tag[3];
}

/// <summary>
/// LUMP_GAME_LUMP (35): { int count; dgamelump_t[count] } then the sub-lump data. Offsets are absolute in the file that holds the
/// lump (the BSP, or a lump file whose data starts after its 20-byte header); this resolves them against the lump's own bytes.
/// </summary>
public sealed class GameLumps
{
    public const int EntrySize = 16;
    public const int StaticProps = 0x73707270;   // 'sprp'
    public const int DetailProps = 0x64707270;   // 'dprp'
    public const int DetailLighting = 0x64706C74; // 'dplt'
    public const int DetailLightingHdr = 0x64706C68; // 'dplh'

    readonly byte[] lump;
    readonly int baseOffset;

    GameLumps(string name, byte[] lump, int baseOffset, GameLumpEntry[] entries)
    {
        Name = name; this.lump = lump; this.baseOffset = baseOffset; Entries = entries;
    }

    public string Name { get; }
    /// <summary>Directory entries, minus the zero-id terminator compressed lumps end with.</summary>
    public IReadOnlyList<GameLumpEntry> Entries { get; }
    /// <summary>File offset of the game lump's first byte as its directory sees it (subtracted from every fileofs).</summary>
    public int BaseOffset => baseOffset;

    public GameLumpEntry? Find(int id) => Entries.FirstOrDefault(e => e.Id == id) is { Id: not 0 } e ? e : null;

    public static GameLumps Read(BspFile bsp)
    {
        var data = bsp.Lump(BspLumpId.GameLump);
        // A lump file's data starts at its header's lumpOffset; a BSP lump at its lump_t offset. Fall back to 0 (offsets
        // relative to the lump) when neither fits, which no shipped map needs but costs nothing to accept.
        int[] bases = bsp.LumpFiles.TryGetValue(BspLumpId.GameLump, out var lf) ? [lf.Offset, 0] : [bsp.Info.Lumps[BspLumpId.GameLump].Offset, 0];
        return Parse(data, bases, bsp.Name);
    }

    public static GameLumps Parse(byte[] data, IReadOnlyList<int> candidateBases, string name = "bsp")
    {
        if (data.Length == 0) return new GameLumps(name, data, 0, []);
        if (data.Length < 4) throw new InvalidDataException($"{name}: game lump is {data.Length} bytes");
        var count = BinaryPrimitives.ReadInt32LittleEndian(data);
        if (count < 0 || 4L + (long)count * EntrySize > data.Length)
            throw new InvalidDataException($"{name}: game lump directory of {count} entries doesn't fit the {data.Length}-byte lump");
        var entries = new GameLumpEntry[count];
        for (var i = 0; i < count; i++)
        {
            var e = data.AsSpan(4 + i * EntrySize);
            entries[i] = new GameLumpEntry(BinaryPrimitives.ReadInt32LittleEndian(e), BinaryPrimitives.ReadUInt16LittleEndian(e[4..]),
                BinaryPrimitives.ReadUInt16LittleEndian(e[6..]), BinaryPrimitives.ReadInt32LittleEndian(e[8..]), BinaryPrimitives.ReadInt32LittleEndian(e[12..]));
        }
        var real = entries.Where(e => e.Id != 0).ToArray();
        foreach (var b in candidateBases)
            if (real.All(e => Fits(e, b, data.Length, entries)))
                return new GameLumps(name, data, b, real);
        var bad = real.First(e => !Fits(e, candidateBases[0], data.Length, entries));
        throw new InvalidDataException($"{name}: game lump '{bad.Tag}' ({bad.FileLength} bytes at {bad.FileOffset}) is outside the {data.Length}-byte lump at {candidateBases[0]}");
    }

    static bool Fits(GameLumpEntry e, int baseOffset, int length, GameLumpEntry[] all)
    {
        var start = (long)e.FileOffset - baseOffset;
        return start >= 4 + all.Length * EntrySize && e.FileLength >= 0 && start + StoredLength(e, baseOffset, length, all) <= length;
    }

    /// <summary>Bytes the entry occupies in the lump: compressed sizes run to the next entry's offset (the terminator bounds the last).</summary>
    static long StoredLength(GameLumpEntry e, int baseOffset, int length, GameLumpEntry[] all)
    {
        if (!e.Compressed) return e.FileLength;
        var next = all.Where(o => o.FileOffset > e.FileOffset).Select(o => (long)o.FileOffset).DefaultIfEmpty(baseOffset + (long)length).Min();
        return next - e.FileOffset;
    }

    /// <summary>The entry's bytes, decompressed when flagged.</summary>
    public byte[] Data(GameLumpEntry e)
    {
        var start = e.FileOffset - baseOffset;
        if (!e.Compressed) return lump.AsSpan(start, e.FileLength).ToArray();
        var span = lump.AsSpan(start);
        if (span.Length < 8) throw new InvalidDataException($"{Name}: compressed game lump '{e.Tag}' has no LZMA header");
        return BspLumps.Decompress(span, BinaryPrimitives.ReadInt32LittleEndian(span[4..]), $"{Name} game lump '{e.Tag}'");
    }
}
