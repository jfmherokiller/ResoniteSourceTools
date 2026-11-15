namespace SourcePacks.Coverage;

/// <summary>Markdown section for one game's <see cref="MapPipeline"/> run (docs/coverage.md is stitched from these).</summary>
public static class CoverageReport
{
    public static void WriteMarkdown(TextWriter w, string title, MapPipeline p, int listLimit = 25)
    {
        var results = p.Results;
        var crashed = results.Count(r => r.Crashed);
        var failed = results.Count(r => r.Failed && !r.Crashed);
        w.WriteLine($"## {title}");
        w.WriteLine();
        w.WriteLine($"Maps processed: **{results.Count}**; all stages ok: {results.Count(r => !r.Failed)}; data failures: {failed}; crashes: {crashed}. " +
                    $"Unique-asset failures: {p.AssetFailures.Count}; unique-asset crashes: {p.AssetCrashes.Count}.");
        w.WriteLine();
        w.WriteLine("| Stage | ok | failed | crashed | seconds |");
        w.WriteLine("|---|---:|---:|---:|---:|");
        foreach (var stage in PipelineStages.All)
        {
            var s = results.SelectMany(r => r.Stages).Where(x => x.Stage == stage).ToList();
            if (s.Count == 0) continue;
            w.WriteLine($"| {stage} | {s.Count(x => x.Outcome == StageOutcome.Ok)} | {s.Count(x => x.Outcome == StageOutcome.Failed)} | {s.Count(x => x.Outcome == StageOutcome.Crashed)} | {s.Sum(x => x.Seconds):F1} |");
        }
        w.WriteLine();
        var totals = results.SelectMany(r => r.Counts).GroupBy(c => c.Key).OrderBy(g => g.Key, StringComparer.Ordinal);
        w.WriteLine($"Totals: {string.Join(", ", totals.Select(t => $"{t.Key} {t.Sum(x => x.Value):N0}"))}.");
        w.WriteLine();

        var bad = results.SelectMany(r => r.Stages.Where(s => s.Outcome != StageOutcome.Ok).Select(s => (r.Map, s))).ToList();
        if (bad.Count > 0)
        {
            w.WriteLine("Map failures:");
            w.WriteLine();
            foreach (var (map, s) in bad) w.WriteLine($"- `{map}` {s.Stage} {s.Outcome.ToString().ToLowerInvariant()}: {Escape(s.Error)}");
            w.WriteLine();
        }
        foreach (var (label, list) in new[] { ("Asset crashes", p.AssetCrashes), ("Asset failures", p.AssetFailures) })
        {
            if (list.Count == 0) continue;
            w.WriteLine($"{label} ({list.Count} unique files{(list.Count > listLimit ? $", first {listLimit}" : "")}):");
            w.WriteLine();
            foreach (var (path, why) in list.Take(listLimit)) w.WriteLine($"- `{path}`: {Escape(why)}");
            w.WriteLine();
        }
        if (p.Missing.Count > 0)
        {
            w.WriteLine("Missing references (unique paths; most-referenced first):");
            w.WriteLine();
            foreach (var (kind, paths) in p.Missing)
                w.WriteLine($"- {kind}: {paths.Count} ({string.Join(", ", paths.OrderByDescending(x => x.Value).ThenBy(x => x.Key, StringComparer.Ordinal).Take(8).Select(x => $"`{x.Key}` x{x.Value}"))}{(paths.Count > 8 ? ", ..." : "")})");
            w.WriteLine();
        }
        var problems = results.Where(r => r.Problems.Count > 0).ToList();
        if (problems.Count > 0)
        {
            w.WriteLine($"Validation problems in {problems.Count} maps ({problems.Sum(r => r.Problems.Count)} total, first {Math.Min(listLimit, problems.Sum(r => r.Problems.Count))}):");
            w.WriteLine();
            foreach (var (map, pr) in problems.SelectMany(r => r.Problems.Select(x => (r.Map, x))).Take(listLimit)) w.WriteLine($"- `{map}`: {Escape(pr)}");
            w.WriteLine();
        }

        w.WriteLine("Format versions (maps for map formats; unique files for MDL/VMT/VTF):");
        w.WriteLine();
        w.WriteLine("| Format | Seen |");
        w.WriteLine("|---|---|");
        foreach (var (cat, values) in p.Versions)
            w.WriteLine($"| {cat} | {string.Join(", ", values.OrderByDescending(v => v.Value).ThenBy(v => v.Key, StringComparer.Ordinal).Take(cat == "VMT shader" ? 20 : 50).Select(v => $"{v.Key} ×{v.Value}"))}{(cat == "VMT shader" && values.Count > 20 ? $", … ({values.Count} shaders)" : "")} |");
        w.WriteLine();

        var classes = ClassReport.Merge(results.Where(r => r.Classes is not null).Select(r => r.Classes!));
        var unhandled = classes.Unhandled.ToList();
        w.WriteLine($"Entity classes: {classes.Classes.Count} ({classes.Classes.Sum(c => c.Entities):N0} entities); handled {classes.Handled.Count()} " +
                    $"({classes.Handled.Sum(c => c.Entities):N0}); unhandled {unhandled.Count} ({unhandled.Sum(c => c.Entities):N0}).");
        w.WriteLine();
        foreach (var layer in unhandled.GroupBy(c => c.Layer ?? "not in FGD").OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            w.WriteLine($"Unhandled, {layer.Key} ({layer.Count()} classes, {layer.Sum(c => c.Entities):N0} entities): " +
                        string.Join(", ", layer.Select(c => $"`{c.ClassName}` {c.Entities}/{c.Maps}")));
            w.WriteLine();
        }
        var undeclared = classes.Handled.Where(c => c.UndeclaredInputs.Count > 0).ToList();
        if (undeclared.Count > 0)
        {
            w.WriteLine($"Inputs sent to handled classes that their handler doesn't declare ({undeclared.Count} classes): " +
                        string.Join("; ", undeclared.OrderByDescending(c => c.UndeclaredInputs.Sum(i => i.Count)).Take(listLimit)
                            .Select(c => $"`{c.ClassName}` {string.Join(", ", c.UndeclaredInputs.Take(5).Select(i => $"{i.Input} ×{i.Count}"))}")));
            w.WriteLine();
        }
    }

    static string Escape(string? s) => (s ?? "").Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");
}
