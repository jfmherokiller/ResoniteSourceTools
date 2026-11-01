namespace SourceFormats;

public enum BspLumpLayout
{
    /// <summary>lump_t = { fileofs, filelen, version, fourCC }.</summary>
    Standard,
    /// <summary>L4D2 (and some v21 branches): { version, fileofs, filelen, fourCC }.</summary>
    VersionFirst,
}

public sealed record BspInfo(string Ident, int Version, int MapRevision, BspLumpLayout Layout, int? StaticPropVersion);

/// <summary>Reads just enough of a VBSP header to pick a reader: version, lump_t layout, static prop (sprp) version.</summary>
public static class BspProbe
{
    public const int LumpCount = 64;
    const int GameLump = 35;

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

        var (ofs, len) = layout == BspLumpLayout.Standard ? (raw[GameLump].A, raw[GameLump].B) : (raw[GameLump].B, raw[GameLump].C);
        return new BspInfo(ident, version, revision, layout, ReadSprpVersion(s, ofs, len));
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
