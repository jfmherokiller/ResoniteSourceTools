using System.Numerics;
using System.Text;
using System.Text.Json;
using SourceFormats;
using SourceFormats.Audio;
using SourceFs;
using SourceImport;
using Xunit.Abstractions;

public sealed class SoundTests(ITestOutputHelper output) : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("rst-sounds").FullName;
    public void Dispose() => Directory.Delete(root, true);

    static byte[] Riff(int tag, int channels, int rate, int align, int bits, byte[] extra, byte[] audio, params (string Id, byte[] Body)[] more)
    {
        using var m = new MemoryStream();
        using var w = new BinaryWriter(m);
        void Chunk(string id, byte[] body) { w.Write(Encoding.ASCII.GetBytes(id)); w.Write(body.Length); w.Write(body); if (body.Length % 2 == 1) w.Write((byte)0); }
        w.Write("RIFF"u8); w.Write(0); w.Write("WAVE"u8);
        Chunk("fmt ", [.. Shorts(tag, channels), .. BitConverter.GetBytes(rate), .. BitConverter.GetBytes(rate * align), .. Shorts(align, bits), .. extra]);
        foreach (var (id, body) in more) Chunk(id, body);
        Chunk("data", audio);
        return m.ToArray();
    }
    static byte[] Shorts(params int[] v) => [.. v.SelectMany(x => BitConverter.GetBytes((short)x))];
    static byte[] Ints(params int[] v) => [.. v.SelectMany(BitConverter.GetBytes)];
    static byte[] Wave(int frames = 1000, int? loop = null) =>
        Riff(1, 1, 1000, 2, 16, [], Shorts([.. Enumerable.Range(0, frames)]), loop is { } l ? [("cue ", Ints(1, 1, l, 0, 0, 0, l))] : []);

    [Fact]
    public void ReadsPcmAndLoopPoints()
    {
        var a = SoundWave.Read(Riff(1, 1, 8000, 1, 8, [], [128, 255, 0], ("LIST", [1, 2, 3])));
        Assert.Equal([0, 127 << 8, -32768], a.Samples);
        Assert.Null(a.LoopStart);
        Assert.Equal(400, SoundWave.Read(Wave(1000, 400)).LoopStart);
        var smpl = new byte[60];
        smpl[28] = 1; smpl[44] = 7;
        var b = SoundWave.Read(Riff(1, 2, 8000, 4, 16, [], Shorts([.. Enumerable.Range(0, 40)]), ("smpl", smpl)));
        Assert.Equal((2, 20, 7), (b.Channels, b.Frames, b.LoopStart));

        using var m = new MemoryStream();
        b.Write(m, 7);
        var back = SoundWave.Read(m.ToArray());
        Assert.Equal((2, 13, 14), (back.Channels, back.Frames, back.Samples[0]));
        Assert.Throws<InvalidDataException>(() => SoundWave.Read("RIFF1234WAVEfmt "u8.ToArray()));
        Assert.Throws<InvalidDataException>(() => SoundWave.Read([1, 2, 3, 4]));
    }

    [Fact]
    public void ReadsAdpcm()
    {
        // Predictor 0 repeats the last sample; +1 adds one delta (16), -1 takes one away, and the delta never drops below 16.
        byte[] format = [.. Shorts(32, 6, 7), .. Shorts(256, 0, 512, -256, 0, 0, 192, 64, 240, 0, 460, -208, 392, -232)], block = [0, .. Shorts(16, 100, 50), 0x1F, 0x00];
        Assert.Equal([50, 100, 116, 100, 100, 100], SoundWave.Read(Riff(2, 1, 22050, 9, 4, format, block)).Samples);
        Assert.Equal([50, 100, 116], SoundWave.Read(Riff(2, 1, 22050, 9, 4, format, block, ("fact", Ints(3)))).Samples);
    }

    void Write(string path, byte[] data) { var full = Path.Combine(root, path); Directory.CreateDirectory(Path.GetDirectoryName(full)!); File.WriteAllBytes(full, data); }
    void Write(string path, string text) => Write(path, Encoding.ASCII.GetBytes(text));

    void Game()
    {
        Write("game/gameinfo.txt", "\"GameInfo\"\n{\n game \"Synth\"\n FileSystem\n {\n  SteamAppId 220\n  SearchPaths\n  {\n   game+mod |gameinfo_path|.\n  }\n }\n}\n");
        Write("game/scripts/game_sounds_manifest.txt", "game_sounds_manifest\n{\n \"precache_file\" \"scripts/doors.txt\"\n}\n");
        Write("game/scripts/doors.txt", """
            "Door.Move" { "channel" "CHAN_STATIC" "volume" "0.5" "soundlevel" "SNDLVL_80dB" "pitch" "PITCH_LOW" "wave" ")doors\move.wav" }
            "Door.Lock" { "volume" "0.2, 0.4" "attenuation" "ATTN_NORM" "rndwave" { "wave" "*lock1.wav" "wave" "gone.wav" } }
            "Quiet" { "wave" "common/null.wav" }
            "Ouch" { "wave" "vo/$gender01/ouch.wav" }
            "Buttons.snd9" { "wave" "press.wav" }
            """);
        Write("game/scripts/soundscapes_manifest.txt", "soundscapes_manifest\n{\n \"file\" \"scripts/scapes.txt\"\n}\n");
        Write("game/scripts/scapes.txt", """
            "hall"
            {
                "dsp" "1"
                "playlooping" { "volume" "0.4" "wave" "hum.wav" }
                "playlooping" { "volume" "1" "position" "0" "soundlevel" "SNDLVL_70dB" "wave" "hum.wav" }
                "playlooping" { "volume" "1" "position" "3" "wave" "hum.wav" }
                "playsoundscape" { "name" "drips" "volume" "0.5" }
            }
            "drips" { "playrandom" { "time" "2,2" "volume" "0.8" "position" "random" "rndwave" { "wave" "drip.wav" } } }
            "yard" { "playlooping" { "volume" "0.3" "wave" "wind.wav" } }
            """);
        foreach (var w in new[] { "doors/move", "lock1", "press", "drip", "step" }) Write($"game/sound/{w}.wav", Wave());
        foreach (var w in new[] { "hum", "wind" }) Write($"game/sound/{w}.wav", Wave(1000, 250));
    }

    (MapLogic Logic, MapSounds Sounds, DropItem Item) Drop(string entities, byte[]? model = null)
    {
        Game();
        if (model is not null) foreach (var (p, d) in SyntheticModel.Files("models/synth/quad")) Write($"game/{p}", p.EndsWith(".mdl") ? model : d);
        Write("game/maps/synth.bsp", MapWorldTests.World(MapWorldTests.Worldspawn + entities));
        var item = Assert.Single(DropImporter.Convert(Path.Combine(root, "game/maps/synth.bsp"), new() { CacheDirectory = Path.Combine(root, "cache"), SteamRoot = Path.Combine(root, "none"), Mounts = "" }).Items);
        var data = JsonSerializer.Deserialize<MapLogicData>(File.ReadAllText(item.Logic!))!;
        return (new(data), data.Sounds, item);
    }

    static List<MapLogic.Sound> Hear(MapLogic l, double seconds, Vector3 at, params int[] use)
    {
        var heard = new List<MapLogic.Sound>();
        for (var t = 0.0; t < seconds - 1e-9; t += 0.02) heard.AddRange(l.Step(new(0.02, [[1, at.X, at.Y, at.Z]], t == 0 ? [.. use.Select(u => new[] { u, 1 })] : [])).Sounds);
        return heard;
    }

    static readonly Vector3 Nowhere = new(-900, -900, 0);

    [Fact]
    public void VoicesFollowTheSpeakersModel()
    {
        foreach (var g in new[] { "male", "female" }) Write($"game/sound/vo/{g}01/ouch.wav", Wave());
        var (l, s, _) = Drop("""
            { "classname" "func_door" "targetname" "his" "model" "*1" "movedir" "-90 0 0" "wait" "-1" "noise1" "Ouch" }
            """);
        Assert.DoesNotContain(s.Missing, m => m.Contains("$gender"));
        string Voice(string key) => s.Files[Assert.Single(s.Entries[key].Files)].Name;
        Assert.Equal(("vo/male01/ouch.wav", "vo/female01/ouch.wav"), (Voice("ouch"), Voice("ouch" + MapSounds.Female)));
        l.World.Input("his", "Open");
        Assert.Contains(Hear(l, 0.5, Nowhere), h => s.Files[h.File].Name == "vo/male01/ouch.wav");
        l.World.Input("his", "Close");
        l.World.Find("his")!.Set("model", "models/humans/group01/female_01.mdl");
        l.World.Sounds.Enqueue(new(l.World.Find("his")!, "voice", SourcePacks.Logic.SoundAction.Play, "Ouch", 1, 100, 80));
        Assert.Contains(Hear(l, 0.2, Nowhere), h => s.Files[h.File].Name == "vo/female01/ouch.wav");
    }

    [Fact]
    public void DoorsAndButtonsSound()
    {
        var (l, s, item) = Drop("""
            { "classname" "func_door" "model" "*1" "origin" "0 300 0" "spawnflags" "256" "movedir" "-90 0 0" "speed" "126" "wait" "-1" "lip" "0" "noise1" "Door.Move" "noise2" "step.wav" }
            { "classname" "func_door" "model" "*1" "spawnflags" "2304" "movedir" "-90 0 0" "locked_sound" "Door.Lock" "noise1" "Quiet" "noise2" "0" }
            { "classname" "func_button" "model" "*1" "spawnflags" "1025" "sounds" "9" "wait" "0.1" }
            """);
        string File(MapLogic.Sound x) => Path.GetFileName(s.Files[x.File].Name);
        Assert.All(s.Files, f => Assert.True(System.IO.File.Exists(Path.Combine(MapLogic.SoundFolder(item.Logic!), f.Stored))));
        Assert.Contains("sound/gone.wav", s.Missing);
        Assert.Contains("doorsound.defaultarrive", s.Missing); // the default isn't in this made-up game
        Assert.Contains(item.Warnings, w => w.Contains("sound/gone.wav"));

        var door = Hear(l, 1.5, Nowhere, 1);
        Assert.Equal([("move.wav", true), ("move.wav", false), ("step.wav", true)], door.Select(d => (File(d), d.Start)));
        Assert.Equal((0.5f, 0.95f, 1, null), (door[0].Volume, door[0].Pitch, door[0].E, door[0].Hearers)); // the script's
        Assert.Equal(360f, door[0].Near, 0.5f); // 80 dB
        Assert.InRange(door[0].Far, 4000, 9000);
        Assert.Equal(new[] { 105f, 32, 64 }, door[0].At); // the middle of model *1
        Assert.Equal(new[] { 105f, 332, 64 }, door[0].Map);
        Assert.True(door[1].Stop);
        Assert.Equal((1f, 1f), (door[2].Volume, door[2].Pitch));
        Assert.Equal(202.4f, door[2].Near, 0.5f); // 75 dB

        var rattle = Hear(l, 0.5, Nowhere, 2);
        Assert.Equal("lock1.wav", File(Assert.Single(rattle)));
        Assert.InRange(rattle[0].Volume, 0.2f, 0.4f);
        Assert.Empty(Hear(l, 0.4, Nowhere, 2)); // once a second
        Assert.Equal("press.wav", File(Assert.Single(Hear(l, 0.5, Nowhere, 3))));
    }

    [Fact]
    public void EverySoundIsStoredOnceForAllMaps()
    {
        const string door = """{ "classname" "func_door" "model" "*1" "spawnflags" "256" "movedir" "-90 0 0" "wait" "-1" "noise1" "doors/move.wav" "noise2" "step.wav" }""";
        var (_, s, first) = Drop(door);
        var folder = MapLogic.SoundFolder(first.Logic!);
        var kept = Directory.GetFiles(folder).Select(Path.GetFileName).ToList();
        Assert.Equal(s.Files.Select(f => f.Stored).Distinct().Order(), kept.Order()!);
        Assert.Single(kept); // two names, the same recording
        Assert.Equal(first.Sounds, kept);
        var options = new DropOptions { CacheDirectory = Path.Combine(root, "cache"), SteamRoot = Path.Combine(root, "none"), Mounts = "" };
        Write("game/maps/other.bsp", MapWorldTests.World(MapWorldTests.Worldspawn + door + door));
        var second = Assert.Single(DropImporter.Convert(Path.Combine(root, "game/maps/other.bsp"), options).Items);
        Assert.Equal(kept, Directory.GetFiles(folder).Select(Path.GetFileName));

        // Unused ones go, though not at once: another window may be converting.
        File.WriteAllText(Path.Combine(folder, "new.wav"), "x");
        File.WriteAllText(Path.Combine(folder, "old.wav"), "x");
        File.SetLastWriteTimeUtc(Path.Combine(folder, "old.wav"), DateTime.UtcNow.AddHours(-2));
        File.SetLastWriteTimeUtc(Path.Combine(folder, kept[0]!), DateTime.UtcNow.AddHours(-2));
        DropItem Again() => Assert.Single(DropImporter.Convert(Path.Combine(root, "game/maps/other.bsp"), options).Items);
        Assert.True(Again().Cached);
        Assert.Equal(kept.Append("new.wav").Order(), Directory.GetFiles(folder).Select(Path.GetFileName).Order());
        // A map whose sounds were deleted is converted again.
        File.Delete(Path.Combine(folder, kept[0]!));
        Assert.False(Again().Cached);
        Assert.True(File.Exists(Path.Combine(folder, kept[0]!)));
    }

    [Fact]
    public void PropDoorsTakeTheirModelsSounds()
    {
        var model = SyntheticModel.Files("models/synth/quad").Single(f => f.Key.EndsWith(".mdl")).Value;
        var text = "mdlkeyvalue\n{\n door_options\n {\n  \"defaults\" { \"move\" \"Door.Move\" \"open\" \"step.wav\" \"locked\" \"Door.Lock\" }\n  \"skin0\" { \"open\" \"press.wav\" }\n }\n}\n\0"u8.ToArray();
        byte[] withOptions = [.. model, .. text];
        BitConverter.GetBytes(model.Length).CopyTo(withOptions, 312);
        BitConverter.GetBytes(text.Length).CopyTo(withOptions, 316);
        BitConverter.GetBytes(withOptions.Length).CopyTo(withOptions, 76);
        var (l, s, _) = Drop("""
            { "classname" "prop_door_rotating" "model" "models/synth/quad.mdl" "distance" "90" "speed" "180" "returndelay" "-1" "spawnflags" "8192" "soundcloseoverride" "drip.wav" }
            { "classname" "prop_door_rotating" "model" "models/synth/quad.mdl" "spawnflags" "2048" }
            """, withOptions);
        string[] Starts(int door, double seconds) => [.. Hear(l, seconds, Nowhere, door).Where(x => x.Start).Select(x => Path.GetFileName(s.Files[x.File].Name))];
        Assert.Equal(["move.wav", "press.wav"], Starts(1, 1));
        Assert.Equal(["move.wav", "drip.wav"], Starts(1, 1));
        Assert.Equal(["lock1.wav"], Starts(2, 1));
    }

    [Fact]
    public void AmbientSoundsStartChangeAndStop()
    {
        var (l, s, _) = Drop("""
            { "classname" "ambient_generic" "message" "hum.wav" "health" "5" "pitch" "50" "radius" "360" "spawnflags" "0" "origin" "1 2 3" }
            { "classname" "ambient_generic" "targetname" "steps" "message" "step.wav" "health" "10" "spawnflags" "49" "radius" "500" }
            { "classname" "ambient_generic" "targetname" "wind" "message" "wind.wav" "health" "10" "spawnflags" "17" "SourceEntityName" "crate" }
            { "classname" "prop_dynamic" "targetname" "crate" "model" "models/synth/quad.mdl" "origin" "7 0 0" }
            { "classname" "func_button" "model" "*1" "spawnflags" "1025" "wait" "0.1" "OnPressed" "steps,PlaySound,,0,-1" "OnPressed" "wind,PlaySound,,0,-1" "OnPressed" "wind,Volume,4,0.1,-1" "OnPressed" "wind,FadeOut,2,0.2,-1" }
            """);
        Assert.Equal([(false, 1f), (true, 0.75f)], s.Files.OrderBy(f => f.Loops).DistinctBy(f => f.Loops).Select(f => (f.Loops, f.Seconds))); // loops lose the part before the loop
        var first = Hear(l, 0.1, Nowhere);
        Assert.Equal((-1, 0.5f, 0.5f), (first[^1].E, first[^1].Volume, first[^1].Pitch));
        Assert.Equal(new[] { 1f, 2, 3 }, first[0].Map);
        Assert.Equal(36, first[0].Near, 0.5f); // 60 dB: 40 dB at the radius
        var r = Hear(l, 0.5, Nowhere, 5);
        Assert.Equal([(-1, 0f), (4, 0f)], r.Where(x => x.Start).Select(x => (x.E, x.Near)));
        Assert.Equal([0.4f, 0f], r.Where(x => !x.Start).Select(x => x.Volume));
        Assert.Equal((2f, true), (r[^1].Fade, r[^1].Stop));
    }

    [Fact]
    public void OneOffSoundsNobodyIsNearAreSkipped()
    {
        var (l, _, _) = Drop("""
            { "classname" "ambient_generic" "targetname" "tick" "message" "step.wav" "spawnflags" "48" "radius" "100" }
            { "classname" "logic_timer" "RefireTime" "1" "OnTimer" "tick,PlaySound,,0,-1" }
            """);
        Assert.Empty(Hear(l, 2.5, new(9000, 0, 0)));
        Assert.NotEmpty(Hear(l, 2.5, new(100, 0, 0)));
    }

    [Fact]
    public void SoundscapesFollowEachPlayer()
    {
        var (l, s, _) = Drop("""
            { "classname" "env_soundscape" "soundscape" "hall" "radius" "300" "origin" "0 0 64" "position0" "there" }
            { "classname" "info_target" "targetname" "there" "origin" "9 9 9" }
            { "classname" "env_soundscape" "soundscape" "yard" "radius" "300" "origin" "1000 0 64" }
            """);
        List<MapLogic.Sound> Both(double seconds, float first, float second)
        {
            var heard = new List<MapLogic.Sound>();
            for (var t = 0.0; t < seconds - 1e-9; t += 0.05) heard.AddRange(l.Step(new(0.05, [[1, first, 0, 0], [2, second, 0, 0]], [])).Sounds);
            return heard;
        }
        var begin = Both(0.2, 0, 1000);
        // The third loop's position3 isn't set on the entity.
        Assert.Equal([(0.4f, 0f, 1), (1f, 113.8f, 1), (0.3f, 0f, 2)], begin.Select(x => (x.Volume, MathF.Round(x.Near, 1), Assert.Single(x.Hearers!))));
        Assert.Equal(new[] { 9f, 9, 9 }, begin[1].Map);
        Assert.All(begin, x => Assert.Equal(3, x.Fade));
        var drip = Assert.Single(Both(2, 0, 1000));
        Assert.Equal((0.4f, 1), (drip.Volume, drip.Hearers![0]));
        Assert.Equal(36, new Vector2(drip.Map[0], drip.Map[1]).Length(), 0.01f);
        // Out of every range the last one stays; then the first player joins the second one's.
        Assert.DoesNotContain(Both(0.5, 500, 1000), x => x.Stop);
        var moved = Both(0.5, 1000, 1000).Where(x => !x.Start || x.Hearers!.Length == 2).ToList();
        Assert.Equal(2, moved.Count(x => x.Stop));
        Assert.Equal([1, 2], Assert.Single(moved, x => !x.Stop).Hearers!);
    }

    [Fact]
    public void WallsStopSoundscapes()
    {
        // One splitting plane at x = 500, solid behind it.
        var data = new MapLogicData([], [], [], []) { Nodes = [.. new[] { 1f, 0, 0, 500 }.SelectMany(BitConverter.GetBytes), .. Ints(-2, -1)] };
        var walls = data.Walls()!;
        Assert.Equal(1, walls.Trace(new(0, 0, 0), new(400, 50, 0)));
        Assert.True(walls.Trace(new(0, 0, 0), new(600, 0, 0)) < 1);
    }

    /// <summary>What the installed games' maps ask for, and whether it can be read. Prints what's missing.</summary>
    [Theory]
    [InlineData("Half-Life 2/hl2", "hl2", "maps/d1_trainstation_01.bsp")]
    [InlineData("Half-Life 2/hl2", "hl2", "maps/d1_canals_01.bsp")]
    [InlineData("Portal 2/portal2", "portal2", "maps/sp_a1_intro1.bsp")]
    [InlineData("infra/infra", "infra", "maps/infra_c1_m1_office.bsp")]
    [InlineData("Black Mesa/bms", "bms", "maps/bm_c0a0a.bsp")]
    public void InstalledMapsHaveTheirSounds(string gameDir, string key, string map)
    {
        using var fs = BspGeometryTests.Mount(gameDir, key);
        if (fs is null || SourceEntities.EntityLump.Load(fs, map) is not { } lump) return;
        var name = Path.GetFileNameWithoutExtension(map);
        var scripts = SoundScripts.Load(fs, name);
        Assert.NotEmpty(scripts.Sounds);
        Assert.NotEmpty(scripts.Soundscapes);
        var bsp = BspFile.Load(fs, map)!;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var data = MapSounds.Add(MapLogicData.Create(bsp, lump, [key], _ => null), fs, name, Path.Combine(root, "out")).Sounds;
        var bytes = data.Files.Sum(f => new FileInfo(Path.Combine(root, "out", f.Stored)).Length);
        output.WriteLine($"{map}: {scripts.Sounds.Count} script sounds, {scripts.Soundscapes.Count} soundscapes; the map uses {data.Entries.Count} sounds and {data.Scapes.Count} soundscapes, "
            + $"{data.Files.Length} files ({data.Files.Count(f => f.Loops)} loop), {bytes / 1048576.0:0.0} MB, {clock.Elapsed.TotalSeconds:0.0} s");
        foreach (var w in scripts.Warnings) output.WriteLine($"  {w}");
        foreach (var m in data.Missing) output.WriteLine($"  missing: {m}");
        Assert.NotEmpty(data.Files);
        Assert.All(data.Files, f => Assert.True(f.Seconds > 0));
        Assert.DoesNotContain(data.Missing, m => m.Contains("audio format"));
    }
}
