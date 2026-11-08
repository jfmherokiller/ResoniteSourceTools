namespace SourceFormats;

public enum BspLumpLayout
{
    /// <summary>lump_t = { fileofs, filelen, version, fourCC }.</summary>
    Standard,
    /// <summary>L4D2 (and some v21 branches): { version, fileofs, filelen, fourCC }.</summary>
    VersionFirst,
}

/// <summary>One lump_t, already un-swizzled for the file's layout. FourCC is the uncompressed size when the lump is LZMA-compressed, else 0.</summary>
public readonly record struct BspLump(int Offset, int Length, int Version, int FourCC);

public sealed record BspInfo(string Ident, int Version, int MapRevision, BspLumpLayout Layout, int? StaticPropVersion, IReadOnlyList<BspLump> Lumps);

/// <summary>Reads just enough of a VBSP header to pick a reader: version, lump_t layout, static prop (sprp) version.</summary>
public static class BspProbe
{
    public const int LumpCount = 64;
    public const int GameLump = 35;
    public const int PakfileLump = 40;

    public static BspInfo Read(Stream s)
    {
        using var r = new BinaryReader(s, System.Text.Encoding.ASCII, leaveOpen: true);
        var ident = new string(r.ReadChars(4));
        if (ident is not ("VBSP" or "rBSP")) throw new InvalidDataException($"Not a Source BSP (ident '{ident}')");
        var version = r.ReadInt32();
        var raw = new (int A, int B, int C, int D)[LumpCount];
        for (var i = 0; i < LumpCount; i++) raw[i] = (r.ReadInt32(), r.ReadInt32(), r.ReadInt32(), r.ReadInt32());
        var revision = r.ReadInt32();

        // v21 is ambiguous (Portal 2 = standard, L4D2 = version-first); the entity lump must start with '{'.
        var layout = BspLumpLayout.Standard;
        if (version >= 21 && !StartsWithBrace(s, raw[0].A, raw[0].B) && StartsWithBrace(s, raw[0].B, raw[0].C))
            layout = BspLumpLayout.VersionFirst;

        var lumps = raw.Select(l => layout == BspLumpLayout.Standard ? new BspLump(l.A, l.B, l.C, l.D) : new BspLump(l.B, l.C, l.A, l.D)).ToArray();
        return new BspInfo(ident, version, revision, layout, ReadSprpVersion(s, lumps[GameLump].Offset, lumps[GameLump].Length), lumps);
    }

    static bool StartsWithBrace(Stream s, int ofs, int len)
    {
        if (len <= 0 || ofs <= 0 || ofs >= s.Length) return false;
        s.Position = ofs;
        int b;
        while ((b = s.ReadByte()) is ' ' or '\n' or '\r' or '\t') { }
        return b == '{';
    }

    static int? ReadSprpVersion(Stream s, int ofs, int len)
    {
        if (len < 4 || ofs <= 0 || ofs + len > s.Length) return null;
        s.Position = ofs;
        using var r = new BinaryReader(s, System.Text.Encoding.ASCII, leaveOpen: true);
        var count = r.ReadInt32();
        if (count is < 0 or > 128) return null;
        for (var i = 0; i < count; i++)
        {
            var id = r.ReadInt32(); r.ReadUInt16(); var ver = r.ReadUInt16(); r.ReadInt32(); r.ReadInt32();
            if (id == 0x73707270) return ver; // 'sprp'
        }
        return null;
    }
}
