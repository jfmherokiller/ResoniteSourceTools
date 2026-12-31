using System.Text.RegularExpressions;

namespace SourceFormats;

/// <summary>Something a map or model needs that isn't done yet, or couldn't be had.</summary>
/// <param name="Kind">A word to group by: "shader", "entity", "format"... New ones need no other change.</param>
/// <param name="Name">What is missing, the same words for the same gap on every map.</param>
/// <param name="Examples">A few places where it matters.</param>
/// <param name="Files">Game paths worth looking at to fill the gap; a few of them get copied for the report.</param>
public sealed record Gap(string Kind, string Name, int Count, string[] Examples, string[] Files);

/// <summary>Collects gaps. Anything that skips, approximates or doesn't know something should say so here in one line.</summary>
public sealed partial class GapList
{
    const int Most = 5;
    readonly Dictionary<(string, string), (int Count, List<string> Examples, List<string> Files)> found = [];

    public void Add(string kind, string name, string? example = null, params ReadOnlySpan<string?> files) => Add(kind, name, 1, example, files);

    public void Add(string kind, string name, int count, string? example = null, params ReadOnlySpan<string?> files)
    {
        var (n, examples, paths) = found.TryGetValue((kind, name), out var have) ? have : (0, [], []);
        if (example is not null && examples.Count < Most && !examples.Contains(example)) examples.Add(example);
        foreach (var f in files) if (f is not null && paths.Count < Most && !paths.Contains(f)) paths.Add(f);
        found[(kind, name)] = (n + count, examples, paths);
    }

    public IReadOnlyList<Gap> All => [.. found.Select(f => new Gap(f.Key.Item1, f.Key.Item2, f.Value.Count, [.. f.Value.Examples], [.. f.Value.Files]))];

    [GeneratedRegex(@"[\w\-+./\\]+\.(mdl|vmt|vtf|vvd|vtx|ani|phy|bsp|wav|mp3|vcd|pcf|txt)\b", RegexOptions.IgnoreCase)]
    private static partial Regex GamePath();
    [GeneratedRegex(@"(?<!\w)'[^']*'(?!\w)|""[^""]*""")]
    private static partial Regex Quoted();
    [GeneratedRegex(@"\d+(\.\d+)?")]
    private static partial Regex Number();

    /// <summary>A warning written for people, filed under what it says without names and numbers: whatever learns to warn is covered from then on.</summary>
    public void AddWarning(string text)
    {
        var path = GamePath().Match(text);
        var general = Number().Replace(Quoted().Replace(GamePath().Replace(text, "FILE"), "'...'"), "N");
        // "materials name: problem" and the like: the problem is what repeats.
        if (general.IndexOf(": ", StringComparison.Ordinal) is > 0 and var colon && !general[..colon].Contains(' ')) general = general[(colon + 2)..];
        if (general.Length > 160) general = general[..160] + "...";
        Add("warning", general, text.Length > 200 ? text[..200] + "..." : text, path.Success ? path.Value.Replace('\\', '/').ToLowerInvariant() : null);
    }
}
