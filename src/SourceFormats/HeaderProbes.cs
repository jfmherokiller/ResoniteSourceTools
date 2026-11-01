namespace SourceFormats;

/// <summary>Version sniffing for formats whose reader changes per branch.</summary>
public static class HeaderProbes
{
    /// <summary>Studio model version (IDST): 44-48 Orange Box/SDK 2013/GMod, 49 Portal 2/L4D2/CS:GO/SFM/Strata.</summary>
    public static int? MdlVersion(ReadOnlySpan<byte> h) =>
        h.Length >= 8 && h[..4].SequenceEqual("IDST"u8) ? BitConverter.ToInt32(h[4..8]) : null;

    /// <summary>VTF minor version (7.0-7.5 Valve, 7.6 Strata).</summary>
    public static (int Major, int Minor)? VtfVersion(ReadOnlySpan<byte> h) =>
        h.Length >= 12 && h[..4].SequenceEqual("VTF\0"u8) ? (BitConverter.ToInt32(h[4..8]), BitConverter.ToInt32(h[8..12])) : null;
}
