using System.Numerics;
using System.Text.Json;
using SourceImport;
using SourcePack.Portal2;
using Xunit.Abstractions;

namespace ResoniteSourceTools.Tests;

public class PortalGunTests(ITestOutputHelper output)
{
    static readonly string Maps = Path.Combine(Environment.GetEnvironmentVariable("SOURCE_GAMES_DIR") ?? (OperatingSystem.IsWindows() ? @"E:\SteamLibrary\steamapps\common" : "/mnt/steamdrive/SteamLibrary/steamapps/common"), "Portal", "portal", "maps");

    sealed class Play(MapLogic l, ITestOutputHelper output)
    {
        public readonly List<string> Log = [];
        public readonly Dictionary<int, MapLogic.Portal> Portals = [];
        public readonly List<float[]> Guns = [];
        public MapLogic.NextMap? Next;
        public double Time;
        public MapLogic.Portal Of(string name) => Portals[l.World.Find(name)!.Source!.Index];
        public Play Run(double seconds, Vector3 feet, params float[][] shots)
        {
            for (var t = 0.0; t < seconds; t += 0.05, Time += 0.05)
            {
                var o = l.Step(new(0.05, [[7, feet.X, feet.Y, feet.Z]], []) { Shots = t == 0 ? shots : [] });
                foreach (var line in o.Log.Where(x => x.Contains("portal", StringComparison.OrdinalIgnoreCase))) { Log.Add(line); output.WriteLine($"{Time:0.0} {line}"); }
                foreach (var p in o.Portals) Portals[p.E] = p;
                Guns.AddRange(o.Guns);
                Next ??= o.Next;
            }
            return this;
        }
    }

    static void With(string map, MapLogic.NextMap? from, Action<MapLogic, string> test)
    {
        var file = Path.Combine(Maps, map + ".bsp");
        if (!File.Exists(file)) return;
        var cache = Path.Combine(Path.GetTempPath(), $"rst-{Guid.NewGuid():N}");
        try
        {
            var item = Assert.Single(DropImporter.Convert(file, new() { CacheDirectory = cache, MaxTextureSize = 64 }).Items);
            test(new MapLogic(JsonSerializer.Deserialize<MapLogicData>(File.ReadAllText(item.File + ".logic.json"))!, from), item.File);
        }
        finally { if (Directory.Exists(cache)) Directory.Delete(cache, true); }
    }

    static float[] Shot(int colour, Vector3 from, Vector3 to) => Vector3.Normalize(to - from) is var d ? [7, colour, from.X, from.Y, from.Z, d.X, d.Y, d.Z] : [];

    /// <summary>Owner, 2027-01-01: "in terms of portal we are stopped here", before the gun on its pedestal.</summary>
    [Fact]
    public void TheGunOnThePedestalShootsAndIsTaken() => With("testchmb_a_01", null, (l, file) =>
    {
        var p = new Play(l, output);
        p.Run(30, new(600, 64, 0));
        foreach (var x in p.Portals) output.WriteLine($"{x.Key} {JsonSerializer.Serialize(x.Value)}");
        var made = p.Log.Where(x => x.Contains("made")).ToList();
        Assert.True(made.Select(x => x.Split(" at ")[1]).Distinct().Count() >= 3, "it turns and shoots different walls");
        Assert.DoesNotContain(p.Log, x => x.Contains("no portal:"));
        Assert.True(p.Of("portal_fixed_a01_0").To >= 0);
        // Nobody has one yet.
        p.Run(1, new(600, 64, 0), Shot(0, new(0, 0, 0), new(0, 400, 0)));
        Assert.DoesNotContain(p.Log, x => x.StartsWith("player 7 "));
        p.Run(1, new(96, 110, -116));
        Assert.Equal(PortalGunLogic.Blue, (int)Assert.Single(p.Guns)[1]);
        Assert.Contains(SharpGLTF.Schema2.ModelRoot.Load(file).LogicalNodes, n => n.Name?.EndsWith($"#{(int)p.Guns[0][2]}") == true && Node(n).Any(x => x.Mesh is not null));
        Assert.False(p.Of("portal_moveable_rm2").Open); // the map fizzles it
    });

    static IEnumerable<SharpGLTF.Schema2.Node> Node(SharpGLTF.Schema2.Node n) => n.VisualChildren.SelectMany(Node).Prepend(n);

    /// <summary>With the blue gun in the first room: concrete takes a portal, the metal and glass of this room don't, and the floor does.</summary>
    [Fact]
    public void ShotsMakePortalsWhereTheGameDoes() => With("testchmb_a_01", null, (l, _) =>
    {
        var p = new Play(l, output);
        Vector3 middle = new(0, 300, -126), eyes = middle + new Vector3(0, 0, 64);
        p.Run(6, new(96, 110, -116)).Run(1, middle);
        string Fire(Vector3 at, int colour = 0) { p.Log.Clear(); p.Run(0.3, middle, Shot(colour, eyes, at)); return string.Join(" | ", p.Log.Where(x => x.StartsWith("player 7"))); }

        Assert.Contains("made", Fire(eyes + new Vector3(0, 400, 0)));
        var wall = p.Of("portal_moveable_rm2");
        Assert.True(wall.Open && wall.Walk && wall.To == l.World.Find("portal_fixed_a01_0")!.Source!.Index);
        // Near the floor it moves up until it fits; the other button makes the same one.
        Assert.Contains("beside", Fire(new(-40, 384, -125), 1));
        Assert.InRange(p.Of("portal_moveable_rm2").At[2], -76, -72);
        // In the floor, with its top away from whoever shot; people fall in and step out of the orange one.
        Assert.Contains("made", Fire(new(0, 200, -128)));
        var floor = p.Of("portal_moveable_rm2");
        Assert.Equal((1f, 1f), (MathF.Round(floor.Ahead[2], 3), MathF.Round(floor.Up[1], 3) * -1));
        Assert.False(floor.Walk);
        Assert.InRange(floor.Feet![2], -2, 6);
        Assert.InRange(floor.Feet[0], -360, -345);
        var fixedOne = p.Of("portal_fixed_a01_0");
        Assert.InRange(fixedOne.Feet![2] - floor.At[2], 6, 10);
        // A miss leaves it where it was.
        foreach (var t in new[] { new Vector3(-100, 300, 200), new(200, 300, 220), new(0, 300, 400) }) output.WriteLine(Fire(t));
    });

    /// <summary>From the map before people bring their gun along. A fizzler takes their portals, and shots don't go through.</summary>
    [Fact]
    public void TheGunComesAlongAndFizzlersCloseItsPortals() => With("testchmb_a_02", new("testchmb_a_02", "", null, 7) { Gun = PortalGunLogic.Blue }, (l, _) =>
    {
        var p = new Play(l, output);
        p.Run(1, new(0, 192, 2));
        Assert.Equal(PortalGunLogic.Blue, (int)Assert.Single(p.Guns)[1]);
        foreach (var to in new[] { new Vector3(0, 384, 60), new(0, 0, 60), new(200, 384, 60), new(-200, 384, 60) })
        {
            p.Run(0.3, new(0, 192, 2), Shot(0, new(0, 192, 66), to));
            if (p.Of("portal_blue_a02").Open) break;
        }
        Assert.True(p.Of("portal_blue_a02").Open);
        p.Run(0.5, new(694, 192, 2));
        Assert.False(p.Of("portal_blue_a02").Open);
        Assert.Contains(p.Log, x => x.Contains("closed #") && x.Contains("trigger_portal_cleanser"));
        p.Log.Clear();
        p.Run(0.3, new(600, 192, 2), Shot(0, new(600, 192, 66), new(800, 192, 66)));
        Assert.Contains(p.Log, x => x.Contains("trigger_portal_cleanser") && x.Contains("is in the way"));
    });

    /// <summary>Later maps have no portals of their own for the gun to move.</summary>
    [Fact]
    public void AGunWithBothColoursMakesItsOwnPair() => With("testchmb_a_09", new("testchmb_a_09", "", null, 7) { Gun = 3 }, (l, _) =>
    {
        Vector3 start = new(700, 512, 32); // in front of the lift
        var p = new Play(l, output);
        p.Run(1, start);
        for (var turn = 0; turn < 32; turn++)
            p.Run(0.1, start, Shot(turn % 2, start + new Vector3(0, 0, 64), start + new Vector3(MathF.Cos(turn * 0.2f) * 100, MathF.Sin(turn * 0.2f) * 100, 64)));
        Assert.Equal(2, p.Portals.Values.Count(x => x.Open && x.To >= 0));
    });

    /// <summary>Owner, 2027-01-01: "movable surfaces need to allow portals testchmb_a_06". The pillars there are brushes on hidden doors; their fronts take portals, their sides don't.</summary>
    [Fact]
    public void PortalsHoldOnPillarsThatMove() => With("testchmb_a_06", new("testchmb_a_06", "", null, 7) { Gun = PortalGunLogic.Blue }, (l, _) =>
    {
        var p = new Play(l, output);
        Vector3 feet = new(503, 132, 128), eyes = feet + new Vector3(0, 0, 64);
        string Fire(Vector3 from, Vector3 at) { p.Log.Clear(); p.Run(0.3, feet, Shot(0, from, at)); return string.Join(" | ", p.Log.Where(x => x.StartsWith("player 7"))); }
        p.Run(1, feet);
        foreach (var n in new[] { 2, 3 }) l.World.Input($"fling_pillar{n}_door_bottom_bottom_a2", "Close");
        p.Run(8, feet);
        // The same spots his shots hit.
        foreach (var z in new[] { 582, 530, 456, 406 }) { var said = Fire(eyes, new(324, 131, z)); output.WriteLine(said); Assert.Contains("made", said); }
        var on = p.Of("prop_portal_player_a06");
        Assert.True(on.Open);
        Assert.Equal(1, on.Ahead[0], 0.01f);
        var was = on.At;
        // The next step of the pillars takes it along.
        foreach (var n in new[] { 2, 3 }) l.World.Input($"fling_pillar{n}_door_bottom_a2", "Open");
        foreach (var n in new[] { 2, 3 }) l.World.Input($"fling_pillar{n}_door_bottom_a2", "Close");
        p.Run(8, feet);
        var now = p.Of("prop_portal_player_a06");
        output.WriteLine($"{string.Join(' ', was)} to {string.Join(' ', now.At)}");
        Assert.True(now.Open);
        Assert.True(MathF.Abs(now.At[0] - was[0]) > 20);
        Assert.Equal(was[1], now.At[1], 0.5f);
        // Back on a wall it stays there.
        Assert.Contains("made", Fire(new(-694, 111, 0), new(-694, 111, -128)));
        p.Run(1, feet);
        Assert.Equal(-128, p.Of("prop_portal_player_a06").At[2], 1f);
    });

    /// <summary>Entropy: Zero 2's intro ends with the console's "map ez2_c1_1" (owner: "seems to hang on snow").</summary>
    [Fact]
    public void AMapCommandStartsTheNextMap()
    {
        Assert.Equal("ez2_c1_1", SourcePack.Base.CommandLogic.MapOf("map ez2_c1_1"));
        foreach (var other in new[] { "disconnect; map_background x", "map a;quit", "quit", "map ../x", "", null }) Assert.Null(SourcePack.Base.CommandLogic.MapOf(other));
        var l = new MapLogic(new MapLogicData(["base"], [["classname", "point_clientcommand", "targetname", "c"], ["classname", "logic_relay", "targetname", "r", "OnTrigger", "c,Command,map next_one,0,-1"]], [], []));
        Assert.Equal(["next_one"], l.Describe().Next);
        l.World.Input("r", "Trigger");
        var next = l.Step(new(0.05, [[7, 0, 0, 0]], [])).Next!;
        Assert.Equal(("next_one", true), (next.Map, next.Fresh));
    }
}
