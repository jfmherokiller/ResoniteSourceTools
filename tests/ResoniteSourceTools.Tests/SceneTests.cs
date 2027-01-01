using System.Numerics;
using System.Text;
using SourceEntities;
using SourceFormats;
using SourceFormats.Choreo;
using SourceFormats.Models;
using SourceImport;
using SourcePack.HalfLife2;
using SourcePacks.Logic;
using Xunit.Abstractions;

/// <summary>Choreographed scenes: both file formats, gestures over other animations, and logic_choreographed_scene.</summary>
public sealed class SceneTests(ITestOutputHelper output)
{
    const string Talk = """
        // Choreo version 1
        event stoppoint "end"
        {
          time 9.000000 -1.000000
        }
        actor "!target1"
        {
          channel "speech"
          {
            event speak "hello } there"
            {
              time 0.500000 2.000000
              param "vo.hello"
              param2 "80dB"
              fixedlength
              cctype "cc_master"
              cctoken ""
            }
            event gesture "off"
            {
              time 0.1 0.2
              param "never"
              active "0"
            }
          }
          channel "body"
          {
            event gesture "wave"
            {
              time 0.750000 1.750000
              param "g_wave"
              event_ramp
              {
                0.1000 0.5000
              }
              tags
              {
                "apex" 0.500000
              }
              sequenceduration 2.0
            }
            event moveto "over there"
            {
              time 2.000000 3.000000
              param "mark"
              param2 "Walk"
              resumecondition
            }
            event flexanimation "face"
            {
              time 0 1
              param ""
              flexanimations samples_use_time
              {
                "jaw_drop"
                {
                  0.1 0.2
                }
              }
            }
          }
          channel "off"
          {
            event gesture "x"
            {
              time 0 1
              param "never"
            }
            active "0"
          }
        }
        actor "gone"
        {
          channel "c"
          {
            event gesture "x"
            {
              time 0 1
              param "never"
            }
          }
          active "0"
        }
        fps 60
        snap off
        """;

    static readonly ChoreoEvent[] Said =
    [
        new("", "stoppoint", 9, -1, "", ""), new("!target1", "speak", 0.5f, 2, "vo.hello", "80dB"), new("!target1", "gesture", 0.1f, 0.2f, "never", ""), new("!target1", "gesture", 0.75f, 1.75f, "g_wave", ""),
        new("!target1", "moveto", 2, 3, "mark", "Walk", true), new("!target1", "flexanimation", 0, 1, "", ""),
        // Marked inactive, which only the editor minds.
        new("!target1", "gesture", 0, 1, "never", ""), new("gone", "gesture", 0, 1, "never", ""),
    ];

    [Fact]
    public void ReadsText()
    {
        var events = ChoreoScene.Parse(Talk).Events;
        Assert.Equal(Said, Plain(events));
        Assert.Equal([0.1f, 0.5f], events.Single(e => e.Param == "g_wave").Ramp);
    }

    // Records compare arrays by reference.
    static IEnumerable<ChoreoEvent> Plain(IEnumerable<ChoreoEvent> events) => events.Select(e => e with { Ramp = [], Marks = [], Tracks = [] });

    [Fact]
    public void ReadsLoopsAndRefusesHalfAFile()
    {
        var loop = Assert.Single(ChoreoScene.Parse("event loop \"l\"\n{\n time 4 -1\n param \"1.5\"\n loopcount \"-1\"\n}\n").Events);
        Assert.Equal([new("", "loop", 4, -1, "1.5", "", false, -1)], Plain([loop]));
        Assert.Throws<InvalidDataException>(() => ChoreoScene.Parse(Talk[..900]));
    }

    /// <summary>The same scene the way the games pack it.</summary>
    static byte[] Image(string path)
    {
        List<string> strings = [];
        short S(string s) { if (!strings.Contains(s)) strings.Add(s); return (short)strings.IndexOf(s); }
        using var scene = new MemoryStream();
        using (var w = new BinaryWriter(scene, Encoding.ASCII, true))
        {
            w.Write("bvcd"u8); w.Write((byte)4); w.Write(1234);
            void Event(int type, float start, float end, string p, string p2, int flags)
            {
                w.Write((byte)type); w.Write(S("label")); w.Write(start); w.Write(end); w.Write(S(p)); w.Write(S(p2)); w.Write(S(""));
                w.Write((byte)1); w.Write(0.1f); w.Write((byte)128); // ramp
                w.Write((byte)flags); w.Write(0f);
                w.Write((byte)1); w.Write(S("apex")); w.Write((byte)100); w.Write((byte)0); w.Write((byte)1); w.Write(S("abs")); w.Write((short)5); w.Write((byte)0);
                if (type == 6) w.Write(2f);
                w.Write((byte)0);
                if (type != 10) w.Write((byte)0);
                else
                {
                    w.Write((byte)1); w.Write(S("jaw_drop")); w.Write((byte)3); w.Write(0f); w.Write(1f);
                    for (var side = 0; side < 2; side++) { w.Write((short)1); w.Write(0.1f); w.Write((byte)51); w.Write((short)0); }
                }
                if (type == 5) { w.Write((byte)0); w.Write(S("")); w.Write((byte)0); }
            }
            w.Write((byte)1); Event(14, 9, -1, "", "", 8);
            w.Write((byte)2);
            w.Write(S("!target1")); w.Write((byte)3);
            w.Write(S("speech")); w.Write((byte)2); Event(5, 0.5f, 2, "vo.hello", "80dB", 12); Event(6, 0.1f, 0.2f, "never", "", 0); w.Write((byte)1);
            w.Write(S("body")); w.Write((byte)3); Event(6, 0.75f, 1.75f, "g_wave", "", 8); Event(4, 2, 3, "mark", "Walk", 9); Event(10, 0, 1, "", "", 8); w.Write((byte)1);
            w.Write(S("off")); w.Write((byte)1); Event(6, 0, 1, "never", "", 8); w.Write((byte)0);
            w.Write((byte)1);
            w.Write(S("gone")); w.Write((byte)1); w.Write(S("c")); w.Write((byte)1); Event(6, 0, 1, "never", "", 8); w.Write((byte)1); w.Write((byte)0);
            w.Write((byte)0); w.Write((byte)0);
        }
        using var file = new MemoryStream();
        using var f = new BinaryWriter(file);
        var texts = strings.Select(s => Encoding.ASCII.GetBytes(s + "\0")).ToList();
        int first = 20 + 4 * strings.Count, entries = first + texts.Sum(t => t.Length);
        f.Write("VSIF"u8); f.Write(2); f.Write(2); f.Write(strings.Count); f.Write(entries);
        foreach (var t in texts) { f.Write(first); first += t.Length; }
        foreach (var t in texts) f.Write(t);
        f.Write(1u); f.Write(0); f.Write(0); f.Write(0);
        f.Write(ChoreoScene.Crc32(Encoding.ASCII.GetBytes(path))); f.Write(entries + 32); f.Write((int)scene.Length); f.Write(0);
        f.Write(scene.ToArray());
        return file.ToArray();
    }

    [Fact]
    public void ReadsCompiledScenes()
    {
        Assert.Equal(0xCBF43926u, ChoreoScene.Crc32("123456789"u8)); // the CRC everybody knows
        var image = Image(@"scenes\a\talk.vcd");
        using var fs = ModelTests.MountMemory(new() { ["scenes/scenes.image"] = image, ["scenes/loose.vcd"] = Encoding.UTF8.GetBytes(Talk) });
        var files = new SceneFiles(fs);
        var packed = files.Load(@"Scenes\a/Talk.vcd")!.Events;
        Assert.Equal(Said, Plain(packed));
        Assert.Equal([0.1f, 128 / 255f], packed.Single(e => e.Param == "g_wave").Ramp);
        Assert.Equal(Said, Plain(files.Load("scenes/loose.vcd")!.Events));
        Assert.Null(files.Load("scenes/a/other.vcd"));
        Assert.Throws<InvalidDataException>(() => ChoreoScene.FromImage(image[..^20], "scenes/a/talk.vcd"));
        Assert.Throws<InvalidDataException>(() => ChoreoScene.FromImage(new byte[64], "x"));
    }

    [Fact]
    public void GesturesAddToWhatsBelowAndEndInIt()
    {
        using var fs = ModelTests.MountMemory(new());
        var set = ModelAnimations.Load(fs, StudioModel.Load(SyntheticMdl.Build().Data), "models/synth.mdl");
        var below = set.Sample(set.Find("move")!);
        var both = set.SampleNamed("move+delta")!; // the same animation once more, on top
        Assert.False(both.Looping);
        Assert.Equal(below.FrameCount, both.FrameCount);
        var raw = set.Layer(set.Find("delta")!).Frames;
        void Near(Vector3 a, Vector3 b) => Assert.True(Vector3.Distance(a, b) < 1e-3f, $"{a} {b}");
        for (var j = 0; j < 2; j++)
        {
            Near(below.Frames[0][j].Position, both.Frames[0][j].Position);
            Assert.Equal(1, MathF.Abs(Quaternion.Dot(below.Frames[0][j].Rotation, both.Frames[0][j].Rotation)), 4);
            var (under, on) = (below.Frames[1][j], raw[1][j]!.Value);
            Near(under.Position + on.Position, both.Frames[1][j].Position);
            Assert.Equal(1, MathF.Abs(Quaternion.Dot(Quaternion.Normalize(on.Rotation * under.Rotation), both.Frames[1][j].Rotation)), 4);
        }
        // Held at one moment there is no time to fade in: the gesture is all there from the first frame.
        var held = set.SampleNamed("move+=delta")!;
        Near(below.Frames[0][1].Position + raw[0][1]!.Value.Position, held.Frames[0][1].Position);
        Assert.Null(set.SampleNamed("move+nothing"));
        Assert.Null(set.SampleNamed("nothing+delta"));
    }

    const string Someone = "\"classname\" \"generic_actor\" \"targetname\" \"joe\" \"model\" \"models/synth/quad.mdl\"";

    static MapLogic Logic(string entities, string scene, params (string Name, float Seconds, bool Loops, float X)[] lengths)
    {
        var files = new Dictionary<string, byte[]> { ["scenes/s.vcd"] = Encoding.UTF8.GetBytes(scene) };
        files["maps/w.bsp"] = MapWorldTests.World(MapWorldTests.Worldspawn + entities);
        using var fs = ModelTests.MountMemory(files);
        var lump = EntityLump.Load(fs, "maps/w.bsp")!;
        var scenes = MapScenes.Read(lump, fs);
        Assert.Empty(scenes.Missing);
        return new(MapLogicData.Create(BspFile.Load(fs, "maps/w.bsp")!, lump, ["hl2"], _ => null) with
        {
            Scenes = scenes.Scenes, Lengths = [.. lengths.Select(l => new MapLogicData.Length("models/synth/quad.mdl", l.Name, l.Seconds, l.Loops, [l.X, 0, 0, 0]))],
            Sounds = new() { Files = [new("a.wav", 1, false, "a.wav")], Entries = new() { ["vo.hello"] = new([0], [1, 1], [100, 100], [80, 80], true) } },
        });
    }

    static CharacterLogic Joe(MapLogic l) => l.World.Entities.Select(e => e.Logic).OfType<CharacterLogic>().First();

    static List<MapLogic.Output> Run(MapLogic l, double seconds)
    {
        var all = new List<MapLogic.Output>();
        for (var t = 0.0; t < seconds - 1e-9; t += 0.02) all.Add(l.Step(new(0.02, [[1, 0, 0, 0]], [])));
        return all;
    }

    const string Stage = $$"""
        { {{Someone}} "origin" "0 0 0" "angles" "0 0 0" }
        { "classname" "info_target" "targetname" "mark" "origin" "200 0 0" }
        { "classname" "info_target" "targetname" "window" "origin" "200 100 0" }
        { "classname" "logic_auto" "OnMapSpawn" "talk,Start,,0,-1" }
        { "classname" "func_brush" "targetname" "lamp" "model" "*1" }
        """;

    [Fact]
    public void SpeaksGesturesAndWaitsForTheWalker()
    {
        var scene = Talk.Replace("actor \"gone\"", "actor \"!target1\"\n{\n channel \"late\"\n {\n event face \"f\"\n {\n time 2.5 9\n param \"window\"\n }\n event firetrigger \"t\"\n {\n time 3.5 -1\n param \"2\"\n }\n }\n}\nactor \"gone\"").Replace("time 9.0", "time 4.0");
        var l = Logic(Stage + """{ "classname" "logic_choreographed_scene" "targetname" "talk" "SceneFile" "Scenes\s.vcd" "target1" "joe" "OnTrigger2" "lamp,Disable,,0,-1" "OnCompletion" "lamp,Enable,,0,-1" }""",
            scene, ("act_walk", 1, true, 50), ("act_idle+g_wave", 2, false, 0));
        var joe = Joe(l);
        var said = Run(l, 1.2).SelectMany(o => o.Sounds).ToList(); // logic_auto takes 0.2 s
        Assert.Equal(64, Assert.Single(said).Map[2]); // out of their mouth
        Assert.Equal(("ACT_IDLE+g_wave", 2f), (joe.Sequence, joe.PlaybackRate)); // two seconds squeezed into one
        Run(l, 0.9);
        Assert.Equal((CharacterLogic.Idle, 1f), (joe.Sequence, joe.PlaybackRate));
        Run(l, 0.4);
        Assert.Equal(CharacterLogic.Walk, joe.Sequence);
        // Walking takes four seconds where the scene planned one; what comes after waits.
        Assert.Empty(Run(l, 3.4).SelectMany(o => o.Hide));
        var after = Run(l, 1.5);
        Assert.Equal([5], after.SelectMany(o => o.Hide));
        Assert.Equal((new Vector3(200, 0, 0), 90f, CharacterLogic.Idle), (joe.Position, joe.Yaw, joe.Sequence)); // and they turned to the window when they got there
        Assert.Equal([5], Run(l, 6).SelectMany(o => o.Show));
        Assert.DoesNotContain(l.World.Entities.Select(e => e.Logic).OfType<SceneLogic>(), s => s.Playing);
    }

    /// <summary>HL2's Barney at the gate: "noaction" only lets walkers arrive (security_pen_01.vcd). It used to stop him for ever.</summary>
    [Fact]
    public void ASectionWithoutActionGoesOnOnceWalkersHaveArrived()
    {
        var l = Logic(Stage + """{ "classname" "logic_choreographed_scene" "targetname" "talk" "SceneFile" "scenes/s.vcd" "OnTrigger1" "count,Add,1,0,-1" } { "classname" "math_counter" "targetname" "count" }""",
            "actor \"joe\"\n{\n channel \"c\"\n {\n" + Event("moveto", "time 0 1\nparam \"mark\"\nresumecondition") + " }\n}\n" + Event("section", "time 0.2 -1\nparam \"noaction\"") + Event("firetrigger", "time 0.3 -1\nparam \"1\""), ("act_walk", 1, true, 100));
        string Count() => l.World.Find("count")!.Logic!.State["value"];
        Run(l, 1.5);
        Assert.Equal("0", Count()); // still on the way
        Run(l, 1.5);
        Assert.Equal((200f, "1"), (MathF.Round(Joe(l).Position.X), Count()));
    }

    [Fact]
    public void AReportSaysWhomASceneWaitsFor()
    {
        var l = Logic(Stage + """{ "classname" "logic_choreographed_scene" "targetname" "talk" "SceneFile" "scenes/s.vcd" }""",
            "actor \"joe\"\n{\n channel \"c\"\n {\n" + Event("moveto", "time 0 1\nparam \"mark\"\nresumecondition") + " }\n}\n" + Event("firetrigger", "time 1.3 -1\nparam \"1\""), ("act_walk", 1, true, 15));
        var log = new List<string>();
        for (var i = 0; i < 200; i++) log.AddRange(l.Step(new(0.05, [], [])).Log);
        Assert.Contains("joe on the way to mark", Assert.Single(log, x => x.Contains("waits", StringComparison.Ordinal)));
    }

    static string Event(string type, string body) => $"event {type} \"e\"\n{{\n{body}\n}}\n";

    [Fact]
    public void SectionsPauseForAWhileAndOnlyTheInputHoldsAScene()
    {
        var scene = Event("section", "time 0.5 -1\nparam \"noaction\"") + Event("firetrigger", "time 0.6 -1\nparam \"1\"")
            + Event("section", "time 1 -1\nparam \"automate Resume 2\"") + Event("firetrigger", "time 1.1 -1\nparam \"2\"");
        var l = Logic(Stage + """{ "classname" "logic_choreographed_scene" "targetname" "talk" "SceneFile" "scenes/s.vcd" "OnTrigger1" "count,Add,1,0,-1" "OnTrigger2" "count,Add,100,0,-1" } { "classname" "math_counter" "targetname" "count" }""", scene);
        string Count() => l.World.Find("count")!.Logic!.State["value"];
        Run(l, 0.45);
        l.World.Input("talk", "Pause", delay: 0.1);
        Run(l, 5);
        Assert.Equal("0", Count());
        l.World.Input("talk", "Resume");
        Run(l, 1.5);
        Assert.Equal("1", Count());
        Run(l, 2);
        Assert.Equal("101", Count());
        Assert.False(l.World.Entities.Select(e => e.Logic).OfType<SceneLogic>().Single().Playing);
    }

    [Theory]
    [InlineData("param \"!player\"\nparam2 \"Walk_All_Moderate\"\ndistancetotarget 100", "Walk_All_Moderate", 200)]
    [InlineData("param \"!player\"", "ACT_WALK", 252)] // not into their face
    [InlineData("param \"mark\"\nparam2 \"Walk_All_Moderate Close_Distance_Once\"", "Walk_All_Moderate", 200)]
    [InlineData("param \"mark\"\nparam2 \"Limp\"\ndistancetotarget 20", "ACT_WALK", 180)] // the model can't
    public void WalksTheirOwnWayAndStopsShort(string how, string gait, float stop)
    {
        var l = Logic(Stage + """{ "classname" "logic_choreographed_scene" "targetname" "talk" "SceneFile" "scenes/s.vcd" }""",
            "actor \"joe\"\n{\n channel \"c\"\n {\n" + Event("moveto", "time 0 1\n" + how) + " }\n}\n", ("act_walk", 1, true, 100), ("walk_all_moderate", 1, true, 100));
        void Steps(double seconds) { for (var t = 0.0; t < seconds; t += 0.02) l.Step(new(0.02, [[1, 300, 0, 0]], [])); }
        Steps(1);
        Assert.Equal(gait, Joe(l).Sequence);
        Steps(4);
        Assert.Equal((stop, CharacterLogic.Idle), (MathF.Round(Joe(l).Position.X), Joe(l).Sequence));
    }

    [Fact]
    public void ThePlayerThinksAloudWithoutAPlace()
    {
        var l = Logic(Stage + """{ "classname" "logic_choreographed_scene" "targetname" "talk" "SceneFile" "scenes/s.vcd" }""",
            "actor \"!player\"\n{\n channel \"c\"\n {\n event speak \"s\"\n {\n time 0 1\n param \"vo.hello\"\n }\n }\n}\n");
        Assert.Equal((0f, 0f), Assert.Single(Run(l, 1).SelectMany(o => o.Sounds)) is var s ? (s.Near, s.Far) : default);
    }

    /// <summary>
    /// bm_c1a1a: a guard is revived. He lies there for one long gesture that starts before the point the scene loops back to, held at its first moment by its marks; he used to
    /// stand up after the first round. Whoever revives him has short pushes on top of a long kneeling.
    /// </summary>
    [Fact]
    public void LongGesturesOutlastLoopsAndShortOnesGoOnTop()
    {
        const string Scene = """
            event loop "l"
            {
              time 4 -1
              param "1"
              loopcount "-1"
            }
            actor "joe"
            {
              channel "a"
              {
                event gesture "lie"
                {
                  time 0 20
                  param "g_lie"
                  absolutetags playback_time
                  {
                    "a" 0.05
                    "b" 0.9
                  }
                  absolutetags shifted_time
                  {
                    "a" 0.1
                    "b" 0.1
                  }
                  sequenceduration 10
                }
                event gesture "push"
                {
                  time 2 12
                  param "g_push"
                  event_ramp
                  {
                    0.0 0.0
                    1.0 1.0 "curve_easein_to_curve_easeout"
                    2.0 0.0
                  }
                }
              }
            }
            """;
        var l = Logic(Stage + """{ "classname" "logic_choreographed_scene" "targetname" "talk" "SceneFile" "scenes/s.vcd" }""", Scene, ("act_idle+=g_lie", 10, false, 0), ("act_idle+g_push", 10, false, 0));
        var joe = Joe(l);
        Run(l, 1.4); // logic_auto takes 0.2 s
        Assert.Equal(("ACT_IDLE+=g_lie", 0f), (joe.Sequence, joe.PlaybackRate));
        var plays = joe.Plays;
        Run(l, 1.2); // 2.4 s: the push is less than half there
        Assert.Equal(plays, joe.Plays);
        Run(l, 0.4);
        Assert.Equal(("ACT_IDLE+g_push", 1f), (joe.Sequence, MathF.Round(joe.PlaybackRate, 3)));
        Assert.Equal(0.5f, joe.From, 0.05f);
        for (var round = 0; round < 4; round++)
        {
            Run(l, 0.8); // 3.6 s
            Assert.Equal("ACT_IDLE+=g_lie", joe.Sequence);
            Assert.Equal(1f, joe.From, 0.01f); // held at a tenth of ten seconds
            Run(l, 1.2); // 4 s is 1 s again; now 1.8 s
            Assert.Equal("ACT_IDLE+=g_lie", joe.Sequence);
            Run(l, 1);
            Assert.Equal("ACT_IDLE+g_push", joe.Sequence);
        }
    }

    [Fact]
    public void LoopsPausesAndCancels()
    {
        const string round = "event loop \"l\"\n{\n time 1 -1\n param \"0.25\"\n loopcount \"2\"\n}\nevent firetrigger \"t\"\n{\n time 0.5 -1\n param \"1\"\n}\nevent firetrigger \"t\"\n{\n time 1.5 -1\n param \"2\"\n}\n";
        SceneLogic At(string extra, out MapLogic l)
        {
            l = Logic(Stage + extra + """{ "classname" "logic_choreographed_scene" "targetname" "talk" "SceneFile" "scenes/s.vcd" "OnTrigger1" "count,Add,1,0,-1" "OnTrigger2" "count,Add,100,0,-1" "OnCanceled" "count,Add,1000,0,-1" } { "classname" "math_counter" "targetname" "count" }""", round);
            return l.World.Entities.Select(e => e.Logic).OfType<SceneLogic>().Single();
        }
        string Count(MapLogic l) => l.World.Find("count")!.Logic!.State["value"];
        var s = At("", out var a);
        Run(a, 5);
        Assert.False(s.Playing);
        Assert.Equal("103", Count(a)); // once, and twice again
        s = At("""{ "classname" "logic_auto" "OnMapSpawn" "talk,Pause,,0.3,-1" "OnMapSpawn" "talk,Resume,,2,-1" "OnMapSpawn" "talk,Cancel,,2.5,-1" }""", out var b);
        Run(b, 2);
        Assert.Equal("0", Count(b));
        Run(b, 0.6);
        Assert.Equal("1", Count(b));
        Run(b, 3);
        Assert.Equal(("1001", false), (Count(b), s.Playing));
    }

    /// <summary>Scenes of installed games: that they're found (loose in Black Mesa, compiled in Half-Life 2) and that their actors have the gestures.</summary>
    [Theory]
    [InlineData("Black Mesa/bms", "bms", "maps/bm_c0a0a.bsp")]
    [InlineData("Half-Life 2/hl2", "hl2", "maps/d1_trainstation_01.bsp")]
    public void InstalledMapsHaveTheirScenes(string gameDir, string key, string map)
    {
        using var fs = BspGeometryTests.Mount(gameDir, key);
        if (fs is null || EntityLump.Load(fs, map) is not { } lump) return;
        var scenes = MapScenes.Read(lump, fs);
        foreach (var m in scenes.Missing) output.WriteLine($"  missing: {m}");
        foreach (var (name, cues) in scenes.Scenes) output.WriteLine($"  {name}: {cues[^1].End:0.0} s, {string.Join(", ", cues.GroupBy(c => c.Type).Select(g => $"{g.Count()} {g.Key}"))}");
        Assert.NotEmpty(scenes.Scenes);
        Assert.All(scenes.Scenes.Values, c => Assert.InRange(c[^1].End, 0, 3600));
        var sequences = MapSequences.Read(lump, MapLogicData.PacksOf(["hl2", key]), scenes);
        foreach (var g in lump.Entities.Where(HalfLife2Pack.IsCharacter).GroupBy(e => (e.Get("model") is { Length: > 0 } m ? m : MapLogicData.DefaultModel(e) ?? "?").ToLowerInvariant()))
        {
            var gestures = (sequences.Of(g.First()) ?? []).Where(s => s.Contains('+')).ToList();
            if (gestures.Count == 0 || SourceModel.Load(fs, g.Key) is not { } model) continue;
            var set = ModelAnimations.Load(fs, model.Mdl, g.Key);
            var bad = new List<string>();
            foreach (var s in gestures) try { if (set.SampleNamed(s) is null) bad.Add($"{s}: none"); } catch (Exception e) when (e is InvalidDataException or UnsupportedAnimationException) { bad.Add($"{s}: {e.Message}"); }
            output.WriteLine($"  {g.Key}: {gestures.Count} gestures, {bad.Count} not playable {string.Join("; ", bad.Take(6))}");
        }
    }

    /// <summary>Dr. Breen sits for his whole speech (breencast/welcome.vcd) and gestures meanwhile; the first gesture made him stand up, out of the camera's picture.</summary>
    [Fact]
    public void GesturesGoOverTheScenesOwnSequence()
    {
        const string Scene = """
            // Choreo version 1
            actor "joe"
            {
              channel "body"
              {
                event sequence "sit" { time 0.01 6 param "sitpose" }
                event gesture "palms" { time 1 2 param "g_palms" }
                event gesture "late" { time 5 7 param "g_palms" }
              }
            }
            """;
        const string Entity = """{ "classname" "logic_choreographed_scene" "targetname" "talk" "SceneFile" "scenes/s.vcd" }""";
        (string, float, bool, float)[] lengths = [("sitpose", 0.5f, false, 0), ("sitpose+g_palms", 1, false, 0), ("act_idle+g_palms", 1, false, 0)];
        var l = Logic(Stage + Entity, Scene.Replace("{ time", "{\ntime").Replace(" param", "\nparam").Replace("\" }", "\"\n}"), lengths);
        var joe = Joe(l);
        Run(l, 1); // logic_auto takes 0.2 s
        Assert.Equal("sitpose", joe.Sequence); // it's over after half a second, and held
        Run(l, 0.6);
        Assert.Equal("sitpose+g_palms", joe.Sequence);
        Run(l, 1);
        Assert.Equal(("sitpose", 0.5f), (joe.Sequence, joe.From)); // still down, not sitting down again
        Run(l, 3);
        Assert.Equal("sitpose+g_palms", joe.Sequence);
        Run(l, 1);
        Assert.Equal("ACT_IDLE+g_palms", joe.Sequence); // the gesture outlasts the sitting
        Assert.InRange(joe.From, 0.4f, 0.6f);
        Run(l, 1.5);
        Assert.Equal(CharacterLogic.Idle, joe.Sequence);
        // Called off in the middle.
        l.World.Input("talk", "Start");
        Run(l, 1.5);
        Assert.Equal("sitpose+g_palms", joe.Sequence);
        l.World.Input("talk", "Cancel");
        Run(l, 0.1);
        Assert.Equal(CharacterLogic.Idle, joe.Sequence);
        // Still on the way down: the gesture waits.
        lengths[0].Item2 = 1.5f;
        joe = Joe(l = Logic(Stage + Entity, Scene.Replace("{ time", "{\ntime").Replace(" param", "\nparam").Replace("\" }", "\"\n}"), lengths));
        Run(l, 1.4);
        Assert.Equal("sitpose", joe.Sequence);
        Run(l, 0.5);
        Assert.Equal("sitpose+g_palms", joe.Sequence);
    }

    static float Angle(Quaternion a, Quaternion b) => 2 * MathF.Acos(Math.Clamp(MathF.Abs(Quaternion.Dot(Quaternion.Normalize(a), Quaternion.Normalize(b))), 0, 1)) * 180 / MathF.PI;

    /// <summary>Several things at once, each as strong as its ramp says and only while it lasts.</summary>
    [Fact]
    public void ScenesLayEverythingOnTopOfEachOther()
    {
        using var fs = ModelTests.MountMemory(new());
        var set = ModelAnimations.Load(fs, StudioModel.Load(SyntheticMdl.Build().Data), "models/synth.mdl");
        static ChoreoEvent Gesture(float from, float to, params float[] ramp) => new("joe", "gesture", from, to, "delta", "") { Ramp = ramp, Marks = [0.5f, 0.999f] };
        BonePose[] At(float t, params ChoreoEvent[] layers) => GestureLayers.Bake(set, new(4, layers, []), "move")!.Frames[(int)MathF.Round(t * 30)];
        float[] on = [0.01f, 1, 1.99f, 1], half = [0.01f, 0.5f, 1.99f, 0.5f];
        var none = At(2, Gesture(3.2f, 3.4f));
        Vector3 one = At(2, Gesture(1, 3, on))[1].Position - none[1].Position, two = At(2, Gesture(1, 3, on), Gesture(1, 3, on))[1].Position - none[1].Position, weak = At(2, Gesture(1, 3, half))[1].Position - none[1].Position;
        Assert.True(one.Length() > 0.01f);
        Assert.True(Vector3.Distance(one * 2, two) < 1e-3f, $"{one} {two}");
        Assert.True(Vector3.Distance(one / 2, weak) < one.Length() * 0.1f, $"{one} {weak}");
        Assert.Equal(none[1], At(2, Gesture(0, 1.5f, on))[1]); // over by then
        Assert.Null(GestureLayers.Bake(set, new(4, [new("joe", "gesture", 0, 1, "nothing", "")], []), "move"));
    }

    [Fact]
    public void HeadsFollowTheirCurves()
    {
        ChoreoTrack Track(string name, float low, float high, float value) => new(name, low, high, [new(0.1f, value, 6 << 8 | 6), new(1.9f, value, 6 << 8 | 6)], null);
        var scene = new ChoreoScene { Events = [new("joe", "flexanimation", 1, 3, "", "") { Tracks = [Track("head_rightleft", 30, -30, 0), Track("head_updown", 15, -15, 1), Track("smile", 0, 1, 1)] }, new("ann", "gesture", 0, 9, "x", "")] };
        var body = SceneBody.Of(scene, "JOE")!;
        Assert.Empty(body.Layers);
        Assert.Equal(new Vector3(-15, 30, 0), body.Head[60]); // up and left
        Assert.Equal(Vector3.Zero, body.Head[15]);
        Assert.Equal(Vector3.Zero, body.Head[^1]);
        Assert.Null(SceneBody.Of(scene, "bob"));

        // With Half-Life 2 installed: the same angles come out at the head, and the hips don't notice.
        using var fs = BspGeometryTests.Mount("Half-Life 2/hl2", "hl2");
        if (fs is null) return;
        var mdl = SourceModel.Load(fs, "models/alyx.mdl")!.Mdl;
        var set = ModelAnimations.Load(fs, mdl, "models/alyx.mdl");
        var turned = ModelPose.Bones(mdl, GestureLayers.Bake(set, new(1, [], [.. Enumerable.Repeat(new Vector3(0, 30, 0), 40)]), null)!.Frames[0]);
        var ahead = ModelPose.Bones(mdl, set.SampleFrame(set.FindOrActivity("ACT_IDLE")!, 0));
        int Bone(string name) => mdl.Bones.Select((b, i) => (b.Name, i)).First(b => b.Name.EndsWith(name, StringComparison.Ordinal)).i;
        Assert.Equal(30, Angle(Quaternion.CreateFromRotationMatrix(turned[Bone("Head1")]), Quaternion.CreateFromRotationMatrix(ahead[Bone("Head1")])), 0.5f);
        Assert.Equal(ahead[Bone("Pelvis")], turned[Bone("Pelvis")]);
    }

    /// <summary>One clip has it all; it is kept in step with the scene, also while they walk, wait and lose the scene to another one.</summary>
    [Fact]
    public void PeoplePlayTheClipOfTheScene()
    {
        const string Scene = "// Choreo version 1\nactor \"joe\"\n{\nchannel \"a\"\n{\nevent gesture \"g\"\n{\ntime 0.5 5\nparam \"g_wave\"\n}\nevent moveto \"m\"\n{\ntime 1 2\nparam \"mark\"\nparam2 \"Walk\"\n}\n}\n}\n";
        const string Entity = """{ "classname" "logic_choreographed_scene" "targetname" "talk" "SceneFile" "scenes/s.vcd" }""";
        const string Standing = "scene scenes/s.vcd|joe", Walking = Standing + "|act_walk";
        var l = Logic(Stage + Entity, Scene, (Standing, 5.5f, false, 0), (Walking, 5.5f, false, 0), ("act_walk", 1, true, 100));
        var joe = Joe(l);
        Run(l, 0.9); // logic_auto takes 0.2 s
        Assert.Equal((Standing, 1f), (joe.Sequence, joe.PlaybackRate));
        var plays = joe.Plays;
        Run(l, 0.2);
        Assert.Equal(plays, joe.Plays); // it just goes on
        Run(l, 0.4);
        Assert.Equal(Walking, joe.Sequence);
        Assert.InRange(joe.From, 0.9f, 1.2f);
        Run(l, 2);
        Assert.Equal((Standing, new Vector3(200, 0, 0)), (joe.Sequence, joe.Position));
        Assert.InRange(joe.From, 2.9f, 3.2f);
        l.World.Input("talk", "Pause");
        Run(l, 0.2);
        Assert.Equal((Standing, 0f), (joe.Sequence, joe.PlaybackRate)); // in the middle of the gesture
        l.World.Input("talk", "Resume");
        Run(l, 0.2);
        Assert.Equal((Standing, 1f), (joe.Sequence, joe.PlaybackRate));
        l.World.Input("talk", "Cancel");
        Run(l, 0.1);
        Assert.Equal((CharacterLogic.Idle, 1f), (joe.Sequence, joe.PlaybackRate));
    }
}
