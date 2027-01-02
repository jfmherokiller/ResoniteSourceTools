using System.Numerics;
using System.Text.Json;
using SourceImport;
using SourcePack.Base;
using SourcePack.HalfLife2;
using SourcePacks.Logic;
using Xunit.Abstractions;

namespace ResoniteSourceTools.Tests;

/// <summary>Owner, 2027-01-01: "implement the crowbar and gravitygun because a lot of hl2 maps have things like boards that you need to break to progress".</summary>
public class WeaponTests(ITestOutputHelper output)
{
    static readonly string Maps = Path.Combine(Environment.GetEnvironmentVariable("SOURCE_GAMES_DIR") ?? (OperatingSystem.IsWindows() ? @"E:\SteamLibrary\steamapps\common" : "/mnt/steamdrive/SteamLibrary/steamapps/common"), "Half-Life 2", "hl2", "maps");

    sealed class Play(MapLogic l, MapLogicData data, ITestOutputHelper output)
    {
        public readonly List<string> Log = [], Heard = [];
        public readonly List<float[]> Given = [];
        public readonly Dictionary<int, MapLogic.Move> Moves = [];
        public Vector3 Feet;
        public (Vector3 From, Vector3 Way)? Aim;
        public SimEntity Of(int e) => l.World.Entities.Last(x => x.Source?.Index == e);
        public void Run(double seconds, params float[][] swings)
        {
            for (var t = 0.0; t < seconds; t += 1 / 30.0)
            {
                var o = l.Step(new(1 / 30.0, [[7, Feet.X, Feet.Y, Feet.Z]], [])
                {
                    Swings = t == 0 ? swings : [], Aims = Aim is var (f, w) ? [[7, f.X, f.Y, f.Z, w.X, w.Y, w.Z]] : [],
                });
                foreach (var x in o.Log.Where(x => x.Contains("player 7") || x.Contains("damage") || x.Contains("CHECK"))) { Log.Add(x); output.WriteLine($"{l.World.Time:0.0} {x}"); }
                foreach (var m in o.Moves) Moves[m.E] = m;
                Given.AddRange(o.Weapons);
                Heard.AddRange(o.Sounds.Where(s => s.Start).Select(s => data.Sounds.Files[s.File].Name));
            }
        }
        public float[] Do(MapLogic.Act act, Vector3 from, Vector3 to) => Vector3.Normalize(to - from) is var d ? [7, (int)act, from.X, from.Y, from.Z, d.X, d.Y, d.Z, 0] : [];
    }

    void With(string map, MapLogic.NextMap? from, Action<MapLogic, Play> test)
    {
        var file = Path.Combine(Maps, map + ".bsp");
        if (!File.Exists(file)) return;
        var cache = Path.Combine(Path.GetTempPath(), $"rst-{Guid.NewGuid():N}");
        try
        {
            var item = Assert.Single(DropImporter.Convert(file, new() { CacheDirectory = cache, MaxTextureSize = 64 }).Items);
            var data = JsonSerializer.Deserialize<MapLogicData>(File.ReadAllText(item.File + ".logic.json"))!;
            var l = new MapLogic(data, from);
            test(l, new(l, data, output));
        }
        finally { if (Directory.Exists(cache)) Directory.Delete(cache, true); }
    }

    [Fact]
    public void TheCrowbarBreaksBoards() => With("d1_canals_01", null, (l, p) =>
    {
        int[] boards = [604, 605, 607, 608, 609, 610, 611, 612, 613, 614, 615];
        p.Feet = new(1300, -8290, 5);
        p.Run(1);
        Assert.Empty(p.Given);
        p.Run(0.5, p.Do(MapLogic.Act.Swing, new(615, -6480, 594), new(615, -6519, 594))); // nobody has one yet
        Assert.Empty(p.Log);
        p.Feet = new(1003, -8290, 5);
        p.Run(1);
        Assert.Equal(ItemLogic.Crowbar, (int)Assert.Single(p.Given)[1]);
        foreach (var b in boards)
        {
            var at = p.Of(b).Vector("origin");
            p.Feet = at + new Vector3(0, 0, 10);
            var swings = 0;
            // From above, and from the sides for those that stand.
            foreach (var side in new[] { new Vector3(0, 0, 50), new(50, 0, 0), new(0, 50, 0), new(-50, 0, 0), new(0, -50, 0) })
                for (var i = 0; i < 4 && !p.Of(b).Removed; i++, swings++) p.Run(0.5, p.Do(MapLogic.Act.Swing, at + side, at));
            output.WriteLine($"{p.Of(b).Source} {p.Of(b).Get("model")} health {p.Of(b).Get("model_health")}: {(p.Of(b).Removed ? "broken" : "WHOLE")} after {swings}");
        }
        Assert.All(boards, b => Assert.True(p.Of(b).Removed));
        Assert.Contains(p.Heard, h => h.Contains("crowbar", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(p.Heard, h => h.Contains("wood", StringComparison.OrdinalIgnoreCase));
    });

    [Fact]
    public void TheGravityGunTakesThrowsAndBreaks() => With("d1_town_01", new("d1_town_01", "", null, 7) { Weapons = 3 }, (l, p) =>
    {
        const int Crate = 732; // on the floor at 2680 -1043 -3820
        p.Feet = new(2680, -1160, -3839);
        p.Run(2);
        Assert.Equal([1, 2], p.Given.Select(g => (int)g[1]));
        Assert.All(p.Given, g => Assert.True(g[2] >= 0)); // both have something that looks like them
        var eyes = p.Feet + new Vector3(0, 0, 64);
        var crate = p.Of(Crate).Vector("origin");
        p.Aim = (eyes, Vector3.Normalize(crate - eyes));
        p.Run(0.5, p.Do(MapLogic.Act.Pull, eyes, crate));
        Assert.Contains(p.Log, x => x.Contains("took") && x.Contains($"#{Crate}"));
        // It hangs before whoever holds it, and goes where they look.
        p.Aim = (eyes, Vector3.UnitY);
        p.Run(1.5);
        var at = crate + new Vector3(p.Moves[Crate].T[0], p.Moves[Crate].T[1], p.Moves[Crate].T[2]);
        output.WriteLine($"held at {at}, eyes {eyes}");
        Assert.InRange(at.Z, eyes.Z - 30, eyes.Z + 30);
        Assert.InRange(at.Y - eyes.Y, 50, 130);
        // Shot off it flies, and breaks on what it meets (it takes ten times the damage then).
        p.Run(3, p.Do(MapLogic.Act.Punt, eyes, eyes + Vector3.UnitY * 100));
        Assert.Contains(p.Log, x => x.Contains("shot off"));
        output.WriteLine($"crate {(p.Of(Crate).Removed ? "broken" : "whole")}");
        Assert.True(p.Of(Crate).Removed);
        Assert.Contains(p.Heard, h => h.Contains("physcannon", StringComparison.OrdinalIgnoreCase));
    });

    /// <summary>A crate is carried to nailed boards on the other side of the yard and shot at them.</summary>
    [Fact]
    public void WhatIsThrownBreaksBoards() => With("d1_town_01", new("d1_town_01", "", null, 7) { Weapons = 2 }, (l, p) =>
    {
        const int Crate = 732;
        int[] boards = [1404, 1405, 1406];
        p.Feet = new(2680, -1160, -3839);
        p.Run(2);
        var eyes = p.Feet + new Vector3(0, 0, 64);
        var crate = p.Of(Crate).Vector("origin");
        p.Aim = (eyes, Vector3.Normalize(crate - eyes));
        p.Run(0.5, p.Do(MapLogic.Act.Pull, eyes, crate));
        var middle = boards.Select(b => p.Of(b).Vector("origin")).Aggregate((a, b) => a + b) / boards.Length;
        // A side from which they can be seen.
        var side = new[] { Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY }.First(d => Enumerable.Range(2, 18).All(n => !l.InSolid(middle + d * n * 10)));
        eyes = middle + side * 190;
        output.WriteLine($"boards at {middle}, from {side}");
        p.Feet = eyes - new Vector3(0, 0, 64);
        p.Aim = (eyes, -side);
        p.Run(3);
        var at = crate + new Vector3(p.Moves[Crate].T[0], p.Moves[Crate].T[1], p.Moves[Crate].T[2]);
        output.WriteLine($"carried to {at}");
        Assert.True(Vector3.Distance(at, eyes) < 140);
        p.Run(2, p.Do(MapLogic.Act.Punt, eyes, middle));
        Assert.Contains(p.Log, x => x.Contains("damage"));
        Assert.Contains(boards, b => p.Of(b).Removed);
    });

    /// <summary>Owner, 2027-01-02: "you need a prop to break this window", the way out of KAYF-LIFE's storage room. 347 is the suitcase (10 kg) the map offers for it, 412 a crate.</summary>
    [Fact]
    public void GlassBreaksFromWhatIsThrownOrRammedIntoIt()
    {
        const int Window = 345;
        var file = Path.Combine(Maps, "../../../KAYF-LIFE Complete Edition/klall/maps/d1_trainstation_01.bsp");
        if (!File.Exists(file)) return;
        var cache = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var item = Assert.Single(DropImporter.Convert(file, new() { CacheDirectory = cache, MaxTextureSize = 64, Sounds = false }).Items);
            var json = File.ReadAllText(item.File + ".logic.json");
            bool Breaks(int thing, bool letGo, float speed)
            {
                var l = new MapLogic(JsonSerializer.Deserialize<MapLogicData>(json)!);
                var window = l.World.Entities.Last(x => x.Source?.Index == Window);
                void Step(Vector3? hand) => l.Step(new(1 / 60.0, [[7, -3390, 96, 126]], []) { Held = hand is { } h ? [[thing, 7, h.X, h.Y, h.Z, 0, 0, 0, 1]] : [] });
                for (var i = 0; i < 60; i++) Step(null);
                var at = new Vector3(-3345, 96, 190);
                for (var i = 0; i < 40; i++) Step(at);
                while (at.X < (letGo ? -3320 : -3230)) { at.X += speed / 60; Step(at); }
                for (var i = 0; i < 90; i++) Step(letGo ? null : at);
                return window.Removed;
            }
            foreach (var thing in new[] { 347, 412 })
            {
                Assert.True(Breaks(thing, true, 300));
                Assert.True(Breaks(thing, false, 200));
                Assert.False(Breaks(thing, false, 60)); // only leaned against it
            }
        }
        finally { Directory.Delete(cache, true); }
    }
}
