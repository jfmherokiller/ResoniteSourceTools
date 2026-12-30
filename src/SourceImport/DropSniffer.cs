namespace SourceImport;

public enum DropKind { None, Map, Model, Archive }

/// <summary>
/// Decides from a few header bytes whether a dropped file is ours. Other engines share the extensions (Quake `.bsp` is IBSP, GoldSrc `.mdl` is IDST v10),
/// and those must fall through to Resonite's own importer. Also compiled into the mod, so it has no dependencies.
/// </summary>
public static class DropSniffer
{
    public static DropKind Classify(string? path)
    {
        if (string.IsNullOrEmpty(path)) return DropKind.None;
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is not (".bsp" or ".mdl" or ".vpk")) return DropKind.None;
        try
        {
            using var s = File.OpenRead(path);
            Span<byte> h = stackalloc byte[8];
            if (s.ReadAtLeast(h, 8, throwOnEndOfStream: false) < 8) return DropKind.None;
            var version = BitConverter.ToInt32(h[4..]);
            return ext switch
            {
                ".bsp" when h[..4].SequenceEqual("VBSP"u8) => DropKind.Map,
                ".mdl" when h[..4].SequenceEqual("IDST"u8) && version is >= 44 and <= 49 => DropKind.Model,
                ".vpk" when BitConverter.ToUInt32(h) == 0x55AA1234 || IsVolume(path) => DropKind.Archive,
                _ => DropKind.None,
            };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return DropKind.None; }
    }

    /// <summary>Numbered volumes (pak01_003.vpk) hold raw data; their directory is pak01_dir.vpk.</summary>
    public static bool IsVolume(string path) => DirectoryVpk(path) != path;

    public static string DirectoryVpk(string path)
    {
        var stem = Path.GetFileNameWithoutExtension(path);
        if (stem.Length < 5 || stem[^4] != '_' || !stem[^3..].All(char.IsAsciiDigit)) return path;
        var dir = Path.Combine(Path.GetDirectoryName(path) ?? "", stem[..^3] + "dir.vpk");
        return File.Exists(dir) ? dir : path;
    }
}
