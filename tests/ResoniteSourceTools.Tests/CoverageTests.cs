using SourceFormats.Fgd;
using SourceFs;
using SourcePack.Base;
using SourcePacks;
using SourcePacks.Coverage;

/// <summary>The whole Resonite-free pipeline (MapPipeline) on real maps; returns early when the game is missing. Full runs: CLI `coverage`, docs/coverage.md.</summary>
public class CoverageTests
{
    static readonly string Common = Environment.GetEnvironmentVariable("SOURCE_GAMES_DIR")
        ?? (OperatingSystem.IsWindows() ? @"E:\SteamLibrary\steamapps\common" : "/mnt/steamdrive/SteamLibrary/steamapps/common");

    [Theory]
    [InlineData("Half-Life 2/hl2", "maps/background01.bsp", "Source SDK Base 2013 Multiplayer/bin/halflife2.fgd")]
    [InlineData("Half-Life 2/ep2", "maps/ep2_outland_01.bsp", "Source SDK Base 2013 Multiplayer/bin/halflife2.fgd")]
    [InlineData("Source SDK Base 2013 Singleplayer/sourcetest", "maps/test_hardware.bsp", "Source SDK Base 2013 Multiplayer/bin/halflife2.fgd")]
    [InlineData("infra/infra", "maps/infra_c1_m1_office.bsp", "infra/bin/INFRA.fgd")]
    public void RunsEveryStageOnAMap(string game, string map, string fgdPath)
    {
        var gi = Path.Combine(Common, game, "gameinfo.txt");
        if (!File.Exists(gi)) return;
        var info = GameInfo.Load(gi);
        using var fs = SearchPathResolver.Mount(info, Path.GetDirectoryName(info.GameInfoDirectory)!, GameProfiles.Resolve(info, null, null));
        var fgdFile = Path.Combine(Common, fgdPath);
        var fgd = File.Exists(fgdFile) ? FgdSchema.Load([fgdFile]) : null;
        var p = new MapPipeline(fs, PackSet.Create([new BasePack()]), fgd, new PipelineOptions { DecodeTextures = false, LogicSeconds = 5 });
        var r = p.Run(map);

        Assert.Equal(PipelineStages.All, r.Stages.Select(s => s.Stage));
        Assert.All(r.Stages, s => Assert.True(s.Outcome == StageOutcome.Ok, $"{s.Stage}: {s.Error}"));
        Assert.Empty(p.AssetCrashes);
        Assert.True(r["brush triangles"] > 0 && r["entities"] > 0 && r["materials loaded"] > 0 && r["models loaded"] > 0);
        // Nearly every referenced material and model resolves through the mounts (a few maps reference content that never shipped).
        Assert.True(r["materials loaded"] >= 0.9 * r["materials"], $"{r["materials loaded"]}/{r["materials"]} materials");
        Assert.True(r["models loaded"] >= 0.9 * r["models"], $"{r["models loaded"]}/{r["models"]} models");
        Assert.NotNull(r.Classes);
        Assert.Contains("BSP version/lump_t layout", p.Versions.Keys);

        var md = new StringWriter();
        CoverageReport.WriteMarkdown(md, game, p);
        Assert.Contains("| logic | 1 | 0 | 0 |", md.ToString());
    }

    [Fact]
    public void ReportsBrokenMapsInsteadOfThrowing()
    {
        // d2_coast_02 ships as a 0-byte loose BSP in this HL2 install; the pipeline must record it as a load failure.
        var gi = Path.Combine(Common, "Half-Life 2/hl2/gameinfo.txt");
        if (!File.Exists(gi)) return;
        var info = GameInfo.Load(gi);
        using var fs = SearchPathResolver.Mount(info, Path.GetDirectoryName(info.GameInfoDirectory)!, GameProfiles.Resolve(info, null, null));
        var p = new MapPipeline(fs, PackSet.Empty, null);
        var r = p.Run("maps/d2_coast_02.bsp");
        var load = Assert.Single(r.Stages);
        Assert.Equal(PipelineStages.Load, load.Stage);
        Assert.NotEqual(StageOutcome.Crashed, load.Outcome);
        Assert.False(r.Crashed);
    }
}
