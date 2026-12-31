using System.Text;
using System.Text.Json;
using SourceFormats;
using SourceFs;

namespace SourceImport;

/// <summary>
/// What everything imported so far needs that isn't done: logs/coverage.json (kept per map), coverage.md (the same to read, most needed first) and samples/, a few of the
/// game files to look at, each copied once. Made to be sent to whoever fills the gaps; the samples are game content, so they don't belong in the repository.
/// </summary>
public static class CoverageLog
{
    const int SamplesPerGap = 2;
    const long LargestSample = 8 << 20, MostSamples = 60 << 20;

    static readonly Lock gate = new();

    /// <summary>Beside a folder named "cache"; null (nothing is written) for any other.</summary>
    public static string? FolderFor(string cache) =>
        Path.GetFullPath(cache).TrimEnd(Path.DirectorySeparatorChar) is var c && Path.GetFileName(c) == "cache" ? Path.Combine(Path.GetDirectoryName(c)!, "logs") : null;

    /// <summary>Replaces what is known about <paramref name="item"/>. Failing to write never fails an import.</summary>
    public static void Add(string? folder, string item, IEnumerable<Gap> gaps, MountedFileSystem? fs = null)
    {
        if (folder is null) return;
        try
        {
            lock (gate)
            {
                Directory.CreateDirectory(folder);
                var path = Path.Combine(folder, "coverage.json");
                SortedDictionary<string, Gap[]> all = new(StringComparer.Ordinal);
                try { if (File.Exists(path)) all = new(JsonSerializer.Deserialize<Dictionary<string, Gap[]>>(File.ReadAllText(path)) ?? [], StringComparer.Ordinal); }
                catch (JsonException) { }
                all[item] = [.. gaps];
                Replace(path, JsonSerializer.Serialize(all));
                if (fs is not null) Copy(folder, all[item], fs);
                Replace(Path.Combine(folder, "coverage.md"), Text(all, folder));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    static void Replace(string path, string text)
    {
        var temp = $"{path}.{Guid.NewGuid():N}.tmp";
        File.WriteAllText(temp, text);
        File.Move(temp, path, overwrite: true);
    }

    static string? Sample(string folder, string file)
    {
        var root = Path.Combine(Path.GetFullPath(folder), "samples") + Path.DirectorySeparatorChar;
        var path = Path.GetFullPath(Path.Combine(root, SourcePath.Normalize(file)));
        return path.StartsWith(root, StringComparison.Ordinal) ? path : null; // names come out of game files
    }

    static void Copy(string folder, Gap[] gaps, MountedFileSystem fs)
    {
        var samples = Path.Combine(folder, "samples");
        var total = Directory.Exists(samples) ? new DirectoryInfo(samples).EnumerateFiles("*", SearchOption.AllDirectories).Where(f => f.Directory!.Name != FailedMaps.FolderName).Sum(f => f.Length) : 0;
        foreach (var gap in gaps)
        {
            var have = 0;
            foreach (var file in gap.Files)
            {
                if (have >= SamplesPerGap) break;
                if (Sample(folder, file) is not { } to) continue;
                if (File.Exists(to)) { have++; continue; }
                using var from = fs.Open(SourcePath.Normalize(file));
                if (from is null || from.Length > LargestSample || total + from.Length > MostSamples) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                using (var s = File.Create(to)) from.CopyTo(s);
                total += from.Length;
                have++;
            }
        }
    }

    static string Text(SortedDictionary<string, Gap[]> all, string folder)
    {
        var b = new StringBuilder("# What isn't covered yet\n\n");
        b.Append($"From {all.Count} imports and runs: {string.Join(", ", all.Keys)}.\nCounts are uses; (n) is in how many of them. Files marked * are in samples/.\n");
        foreach (var kind in all.SelectMany(m => m.Value.Select(g => (Map: m.Key, Gap: g))).GroupBy(x => x.Gap.Kind).OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            b.Append($"\n## {kind.Key}\n\n");
            foreach (var g in kind.GroupBy(x => x.Gap.Name).OrderByDescending(g => g.Count()).ThenByDescending(g => g.Sum(x => x.Gap.Count)).ThenBy(g => g.Key, StringComparer.Ordinal))
            {
                b.Append($"- **{g.Key}**: {g.Sum(x => x.Gap.Count)} ({g.Count()})");
                if (g.SelectMany(x => x.Gap.Examples).Distinct().Take(3).ToList() is { Count: > 0 } examples) b.Append($"; e.g. {string.Join(" | ", examples)}");
                if (g.SelectMany(x => x.Gap.Files).Distinct().Take(4).ToList() is { Count: > 0 } files)
                    b.Append($" [{string.Join(", ", files.Select(f => f + (Sample(folder, f) is { } p && File.Exists(p) ? "*" : "")))}]");
                b.Append('\n');
            }
        }
        return b.ToString();
    }
}
