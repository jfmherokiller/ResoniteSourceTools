namespace SourceFs;

/// <summary>One mounted content source (loose dir, VPK, BSP pakfile...). Paths are <see cref="SourcePath"/>-normalized.</summary>
public interface IFileProvider : IDisposable
{
    string Name { get; }
    bool Exists(string path);
    Stream? Open(string path);
    IEnumerable<string> Enumerate(string directory, string? extension = null);
}
