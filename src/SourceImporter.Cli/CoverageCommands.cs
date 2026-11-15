using System.Diagnostics;
using SourceFormats.Fgd;
using SourceFormats.Materials;
using SourceFs;
using SourcePacks;
using SourcePacks.Coverage;

/// <summary>CLI `coverage`: every map of a game through the whole Resonite-free pipeline; writes a markdown section (docs/coverage.md).</summary>
static class CoverageCommands
{
    public static int Run(MountedFileSystem fs, PackSet packs, FgdSchema? fgd, string dir, string? title, string? outPath, MaterialOptions materials,
        string lumpFileTag, bool decode, double logicSeconds, string? ownDir)
    {
        var pipeline = new MapPipeline(fs, packs, fgd, new PipelineOptions { Materials = materials, LumpFileTag = lumpFileTag, DecodeTextures = decode, LogicSeconds = logicSeconds });
        var sw = Stopwatch.StartNew();
        // --own: only maps served from the game's own directory, so a mod that mounts hl2 doesn't re-run HL2's maps.
        var maps = pipeline.Maps(dir).Where(m => ownDir is null || fs.Find(m)?.Provider.Name.StartsWith(ownDir, StringComparison.Ordinal) == true).ToList();
        foreach (var map in maps)
        {
            var r = pipeline.Run(map);
            var bad = r.Stages.Where(s => s.Outcome != StageOutcome.Ok).ToList();
            Console.WriteLine($"{sw.Elapsed:hh\\:mm\\:ss} {map}: {(bad.Count == 0 ? "ok" : string.Join("; ", bad.Select(s => $"{s.Stage} {s.Outcome}: {s.Error}")))}" +
                              $"{(r.Problems.Count > 0 ? $" ({r.Problems.Count} problems)" : "")}");
        }
        var writer = outPath is null ? Console.Out : new StreamWriter(outPath);
        try { CoverageReport.WriteMarkdown(writer, title ?? fs.Mounts.FirstOrDefault()?.Provider.Name ?? "game", pipeline); }
        finally { if (outPath is not null) writer.Dispose(); }
        if (outPath is not null) Console.WriteLine($"wrote {outPath}");
        var crashed = pipeline.Results.Count(r => r.Crashed) + pipeline.AssetCrashes.Count;
        Console.WriteLine($"maps {pipeline.Results.Count}, crashed maps {pipeline.Results.Count(r => r.Crashed)}, asset crashes {pipeline.AssetCrashes.Count}, failed maps {pipeline.Results.Count(r => r.Failed)}, {sw.Elapsed.TotalSeconds:F0} s");
        return crashed == 0 ? 0 : 1;
    }
}
