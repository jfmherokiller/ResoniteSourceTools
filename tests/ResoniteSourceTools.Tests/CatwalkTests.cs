using System.Text.Json;
using SourceImport;
using Xunit.Abstractions;

namespace ResoniteSourceTools.Tests;

public class CatwalkTests(ITestOutputHelper output)
{
    /// <summary>Owner, 2027-01-01, of bm_c1a1d: "these boxes NEED to explode and destroy the catwalk".</summary>
    [Fact]
    public void TheCratesBlowUpBlackMesasCatwalk()
    {
        var games = Environment.GetEnvironmentVariable("SOURCE_GAMES_DIR") ?? (OperatingSystem.IsWindows() ? @"E:\SteamLibrary\steamapps\common" : "/mnt/steamdrive/SteamLibrary/steamapps/common");
        var near = Path.Combine(games, "Black Mesa", "bms", "maps", "bm_c1a1a.bsp"); // the map itself is in a .vpk
        if (!File.Exists(near)) return;
        var cache = Path.Combine(Path.GetTempPath(), $"rst-{Guid.NewGuid():N}");
        try
        {
            var item = Assert.Single(DropImporter.Convert(near, new() { CacheDirectory = cache, MaxTextureSize = 64, Map = "bm_c1a1d" }).Items);
            var data = JsonSerializer.Deserialize<MapLogicData>(File.ReadAllText(item.File + ".logic.json"))!;
            var l = new MapLogic(data);
            int[] Of(string name) => [.. l.World.Entities.Where(e => e.Name == name).Select(e => e.Source!.Index)];
            int[] crates = [.. Of("uc_bridge_crate"), .. Of("crates")], floor = [.. Of("floor_brush_01"), .. Of("floor_brush_02"), .. Of("floor_brush_03")], bridge = Of("uc_bridge");
            Assert.Equal((3, 5, 2), (crates.Length, floor.Length, bridge.Length));
            var gone = new HashSet<int>();
            var moving = new HashSet<int>();
            var blasts = new List<MapLogic.Effect>();
            var sounds = 0;
            void Run(double seconds, float[] at)
            {
                for (var t = 0.0; t < seconds; t += 1 / 30.0)
                {
                    var o = l.Step(new(1 / 30.0, [at], []));
                    foreach (var x in o.Log.Where(x => x.Contains("crate") || x.Contains("bridge") || x.Contains("CHECK"))) output.WriteLine($"{l.World.Time:0.0} {x}");
                    gone.UnionWith(o.Hide);
                    moving.UnionWith(o.Animated.Select(a => a.E));
                    blasts.AddRange(o.Effects.Where(x => x.Start && data.Particles.Systems[x.System].Name == "env_explosion 42 0"));
                    sounds += o.Sounds.Count(s => s.Start && s.E < 0 && data.Sounds.Files[s.File].Name.Contains("explo", StringComparison.OrdinalIgnoreCase));
                }
            }
            Run(3, [7, -3700, -4300, -3552]);
            Assert.DoesNotContain(crates, gone.Contains);
            Run(2, [7, -3721, -4000, -3552]); // through the trigger; they burn 3 s after
            Run(4, [7, -3706, -4300, -3552]);
            Assert.Superset(crates.ToHashSet(), gone);
            Assert.Superset(floor.ToHashSet(), gone); // what people stand on
            Assert.Superset(bridge.ToHashSet(), moving);
            Assert.NotEmpty(blasts);
            Assert.All(blasts, b => Assert.True(b.E < 0)); // not on the crates, which are hidden
            output.WriteLine($"{blasts.Count} effects, {sounds} sounds, {data.Entities.Count(e => e.Contains("model_health"))} props with health, {data.Entities.Count(e => e.Contains("model_explosive_damage"))} that explode");
            Assert.True(sounds > 0);
        }
        finally { if (Directory.Exists(cache)) Directory.Delete(cache, true); }
    }
}
