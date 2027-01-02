using SourceFs;
using SourceGltf;
using SourceImport;

namespace ResoniteSourceTools.Tests;

public class ParticleOpacityTests
{
    /// <summary>Owner, 2027-01-01: an effect in bm_c1a1a fills the screen. The dust of its lift has "srgb?$alpha" ".27" in a material without SpriteCard, which was left out.</summary>
    [Fact]
    public void TheMaterialsOwnOpacityCounts()
    {
        var games = Environment.GetEnvironmentVariable("SOURCE_GAMES_DIR") ?? (OperatingSystem.IsWindows() ? @"E:\SteamLibrary\steamapps\common" : "/mnt/steamdrive/SteamLibrary/steamapps/common");
        var info = Path.Combine(games, "Black Mesa", "bms", "gameinfo.txt");
        if (!File.Exists(info)) return;
        var folder = Path.Combine(Path.GetTempPath(), $"rst-{Guid.NewGuid():N}");
        try
        {
            var game = GameInfo.Load(info);
            using var fs = SearchPathResolver.Mount(game, Path.Combine(games, "Black Mesa"), GameProfiles.Resolve(game, null, null), MountOptions.Default);
            var gaps = new SourceFormats.GapList();
            var dust = MapParticles.Read(["crash_explosion"], fs, "bm_c1a1a", folder, 64, gaps).Systems.Single();
            Assert.Equal(50 / 255f * 0.27f, dust.ColorA[3], 3);
            Assert.Equal(100 / 255f * 0.27f, dust.ColorB[3], 3);
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }
}
