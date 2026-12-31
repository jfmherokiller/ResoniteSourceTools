using System.Globalization;
using System.IO.Compression;
using System.Text;
using SourceFs;

namespace SourceImport;

/// <summary>
/// Keeps a copy of a map that broke badly (it couldn't be converted, Resonite gave up on it or died, or its logic crashed) for the report, since nothing says more about such a
/// failure than the map: logs/samples/failed-maps/&lt;game&gt;_&lt;map&gt;.bsp.gz, and a .txt beside it with every time it happened. The owner allowed this (2026-12-31). Nothing is sent anywhere.
/// </summary>
public static class FailedMaps
{
    public const string FolderName = "failed-maps";
    const int Most = 2;               // maps; the oldest goes
    const long Largest = 400L << 20;  // before packing; the biggest seen has 114 MB
    const int MostCauses = 20;

    static readonly Lock gate = new();

    /// <summary>Entry point for the mod. Never throws. Returns what happened, for the log; "" = there was no map to keep.</summary>
    /// <param name="path">What was dropped.</param>
    /// <param name="optionsJson">The <see cref="DropOptions"/> of the import; they name the map when it's a neighbour of the dropped one.</param>
    public static string Keep(string path, string? optionsJson, string cause)
    {
        try
        {
            var options = DropOptions.Parse(optionsJson);
            if (CoverageLog.FolderFor(options.CacheDirectory ?? DropImporter.DefaultCacheDirectory) is not { } logs) return "";
            lock (gate) return Keep(path, options, cause, Path.Combine(logs, "samples", FolderName));
        }
        catch (Exception e) { return $"the map couldn't be kept for the report: {e.Message}"; }
    }

    static string Keep(string path, DropOptions options, string cause, string folder)
    {
        using var content = Open(path, options);
        var (name, from) = Find(content, path, options);
        if (from is null) return "";
        using (from)
        {
            var size = from.Length;
            var file = Path.Combine(folder, name + ".bsp.gz");
            var note = Path.Combine(folder, name + ".txt");
            Directory.CreateDirectory(folder);
            var before = File.Exists(note) ? File.ReadAllLines(note) : [];
            var head = string.Create(CultureInfo.InvariantCulture, $"{name}.bsp, {size} bytes, from {path}");
            var kept = File.Exists(file) && before.Length > 0 && before[0] == head;
            if (!kept)
            {
                File.Delete(file); // an older version of the map
                if (size <= Largest)
                {
                    var temp = $"{file}.{Guid.NewGuid():N}.tmp";
                    try
                    {
                        using (var to = File.Create(temp)) using (var zip = new GZipStream(to, CompressionLevel.Optimal)) from.CopyTo(zip);
                        File.Move(temp, file, overwrite: true);
                    }
                    finally { File.Delete(temp); }
                }
            }
            string Line(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            var causes = before.Skip(1).Append($"{DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)} {Line(cause)}").TakeLast(MostCauses);
            File.WriteAllLines(note, [head, .. causes], Encoding.UTF8);
            foreach (var old in new DirectoryInfo(folder).GetFiles("*.txt").OrderByDescending(f => f.LastWriteTimeUtc).ThenByDescending(f => f.FullName == Path.GetFullPath(note)).Skip(Most))
            {
                File.Delete(Path.ChangeExtension(old.FullName, ".bsp.gz"));
                old.Delete();
            }
            return size > Largest ? $"{name}.bsp is too big ({size >> 20} MB) to keep a copy for the report"
                : kept ? $"{name}.bsp is already kept for the report" : $"kept {name}.bsp for the report ({Math.Max(1, new FileInfo(file).Length >> 20)} MB): {file}";
        }
    }

    // What broke may be the opening itself.
    static DropContent? Open(string path, DropOptions options)
    {
        try { return DropContent.Open(path, options); }
        catch (Exception e) when (e is not OutOfMemoryException) { return null; }
    }

    static (string Name, Stream? Data) Find(DropContent? content, string path, DropOptions options)
    {
        static string Safe(string s) => new([.. s.ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' ? c : '_')]);
        if (content?.Items.FirstOrDefault(i => i.EndsWith(".bsp", StringComparison.OrdinalIgnoreCase)) is { } item && content.Files.Open(SourcePath.Normalize(item)) is { } found)
            return ($"{Safe(content.GameInfoPath is { } g ? Path.GetFileName(Path.GetDirectoryName(g))! : "no game")}_{Safe(Path.GetFileNameWithoutExtension(item))}", found);
        if (content is not null || !path.EndsWith(".bsp", StringComparison.OrdinalIgnoreCase)) return ("", null);
        var file = options.Map is { Length: > 0 } other ? other.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-') ? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, other + ".bsp") : "" : path;
        return File.Exists(file) ? ($"no_game_{Safe(Path.GetFileNameWithoutExtension(file))}", File.OpenRead(file)) : ("", null);
    }
}
