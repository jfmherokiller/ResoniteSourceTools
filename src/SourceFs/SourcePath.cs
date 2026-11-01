namespace SourceFs;

/// <summary>Engine-style path normalization: '/' separators, lowercase, no leading slash.</summary>
public static class SourcePath
{
    public static string Normalize(string path)
    {
        var p = path.Replace('\\', '/').Trim();
        while (p.Contains("//")) p = p.Replace("//", "/");
        p = p.TrimStart('/');
        if (p.StartsWith("./")) p = p[2..];
        return p.ToLowerInvariant();
    }
}
