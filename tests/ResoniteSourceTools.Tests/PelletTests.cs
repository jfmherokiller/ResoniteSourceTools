using System.Numerics;
using System.Text.Json;
using SourceImport;
using SourcePack.Portal2;
using Xunit.Abstractions;

namespace ResoniteSourceTools.Tests;

public class PelletTests(ITestOutputHelper output)
{
    /// <summary>Owner, 2027-01-01: "testchmb_a_03 needs the high envergy pellet".</summary>
    [Fact]
    public void TheFirstRoomOfChamberThree()
    {
        var file = Path.Combine(Environment.GetEnvironmentVariable("SOURCE_GAMES_DIR") ?? (OperatingSystem.IsWindows() ? @"E:\SteamLibrary\steamapps\common" : "/mnt/steamdrive/SteamLibrary/steamapps/common"), "Portal", "portal", "maps", "testchmb_a_03.bsp");
        if (!File.Exists(file)) return;
        var cache = Path.Combine(Path.GetTempPath(), $"rst-{Guid.NewGuid():N}");
        try
        {
            var item = Assert.Single(DropImporter.Convert(file, new() { CacheDirectory = cache, MaxTextureSize = 64 }).Items);
            var l = new MapLogic(JsonSerializer.Deserialize<MapLogicData>(File.ReadAllText(item.File + ".logic.json"))!, new("testchmb_a_03", "", null, 7) { Gun = PortalGunLogic.Blue });
            var log = new List<string>();
            PelletLogic? Ball() => l.World.Entities.FirstOrDefault(e => !e.Removed && e.Logic is PelletLogic { Moved: true })?.Logic as PelletLogic;
            void Run(double seconds, Vector3 feet, params float[][] shots)
            {
                for (var t = 0.0; t < seconds; t += 1 / 30.0)
                {
                    var o = l.Step(new(1 / 30.0, [[7, feet.X, feet.Y, feet.Z]], []) { Shots = t == 0 ? shots : [] });
                    foreach (var x in o.Log.Where(x => x.Contains("energy ball") || x.Contains("made") || x.Contains("no portal") || x.Contains("EnergyBall"))) { log.Add(x); output.WriteLine($"{l.World.Time:0.0} {x}"); }
                }
            }
            float[] Shot(Vector3 from, Vector3 to) => Vector3.Normalize(to - from) is var d ? [7, 0, from.X, from.Y, from.Z, d.X, d.Y, d.Z] : [];
            bool Caught(string trap) => l.World.Find(trap + "_ball&0001")!.Logic is SourcePack.Base.DynamicPropLogic { Visible: true };

            // The first room: down from the launcher, up and down between floor and ceiling, for 12 s; then a new one.
            Vector3 beside = new(-300, 0, -120);
            Run(3, beside);
            Assert.Equal(200, Ball()!.Way.Length(), 0.1);
            Assert.True(Ball()!.Way.Z > 0);
            Run(10, beside);
            Assert.Null(Ball());
            Run(2, beside);
            Assert.NotNull(Ball());
            Assert.False(Caught("ball_trap_10"));
            // The orange portal lies under the launcher, the catcher on the floor beside it: the blue one goes above that.
            l.World.Input("portal_a_rm4", "SetActivatedState", "1");
            Run(8, beside, Shot(new(-40, -60, -56), new(-3, -126, 256)));
            Assert.Contains(log, x => x.Contains("went through") && x.Contains("portal_a_rm4"));
            Assert.True(Caught("ball_trap_10"));
            Run(5, beside);
            Assert.Null(Ball()); // the catcher has it, and the launcher is off

            // The second: straight on into the wall across, out of the floor, up into the catcher.
            l.World.Input("portal_a_rm4", "SetActivatedState", "0");
            l.World.Input("portal_b_rm4", "SetActivatedState", "1");
            l.World.Input("energy_ball_launcher_a03_2", "Enable");
            Vector3 above = new(300, 0, 1290);
            Run(9, above, Shot(new(200, 0, 1354), new(64, 320, 1403)));
            Assert.True(Caught("catcher2_ball_trap_10"));
        }
        finally { if (Directory.Exists(cache)) Directory.Delete(cache, true); }
    }

    /// <summary>Every launcher that isn't off or waiting for the map sends one out, and it stays in its room.</summary>
    [Theory]
    [InlineData("testchmb_a_07")]
    [InlineData("testchmb_a_08")]
    [InlineData("testchmb_a_09")]
    [InlineData("testchmb_a_10")]
    [InlineData("testchmb_a_13")]
    [InlineData("testchmb_a_14")]
    [InlineData("testchmb_a_15")]
    public void OtherChambersLaunchThemToo(string map)
    {
        var file = Path.Combine(Environment.GetEnvironmentVariable("SOURCE_GAMES_DIR") ?? (OperatingSystem.IsWindows() ? @"E:\SteamLibrary\steamapps\common" : "/mnt/steamdrive/SteamLibrary/steamapps/common"), "Portal", "portal", "maps", map + ".bsp");
        if (!File.Exists(file)) return;
        var cache = Path.Combine(Path.GetTempPath(), $"rst-{Guid.NewGuid():N}");
        try
        {
            var item = Assert.Single(DropImporter.Convert(file, new() { CacheDirectory = cache, MaxTextureSize = 64 }).Items);
            var data = JsonSerializer.Deserialize<MapLogicData>(File.ReadAllText(item.File + ".logic.json"))!;
            var l = new MapLogic(data);
            var start = l.World.Entities.First(e => e.ClassName == "info_player_start").Vector("origin");
            var launchers = l.World.Entities.Where(e => e.ClassName == "point_energy_ball_launcher").ToList();
            var (stuck, seen) = (new List<string>(), new HashSet<int>());
            l.World.Input("lab4_energy_ball_launcher1", "LaunchBall"); // the map asks for these
            for (var t = 0.0; t < 12; t += 1 / 30.0)
            {
                foreach (var x in l.Step(new(1 / 30.0, [[7, start.X, start.Y, start.Z]], [])).Log.Where(x => x.Contains("energy ball") || x.Contains("EnergyBall"))) output.WriteLine($"{t:0.0} {x}");
                foreach (var e in l.World.Entities.Where(e => !e.Removed && e.Logic is PelletLogic { Moved: true }))
                {
                    seen.Add(e.Source!.Index);
                    if (l.InSolid(((PelletLogic)e.Logic!).Position)) stuck.Add($"{t:0.0} {e.Source} {((PelletLogic)e.Logic).Position}");
                }
            }
            Assert.Empty(stuck);
            Assert.Equal(launchers.Count(e => !e.HasSpawnFlag(0x1000) && (e.Int("ballcount") > 0 || e.Name == "lab4_energy_ball_launcher1")), seen.Count);
        }
        finally { if (Directory.Exists(cache)) Directory.Delete(cache, true); }
    }
}
