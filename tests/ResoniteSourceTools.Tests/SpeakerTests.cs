using System.Numerics;
using SourceEntities;
using SourceFormats;
using SourceImport;
using SourcePack.HalfLife2;
using SourcePacks.Logic;

/// <summary>env_speaker, player_speedmod, ai_goal_lead, ai_ally_manager, env_cascade_light (owner's coverage.md, 2026-12-31).</summary>
public class SpeakerTests
{
    const string Talk = """
        criterion IsAnnouncement "concept" "announcement" required // comment
        criterion HereA "map" "map_a" required weight 2
        criterion HereB "map" "map_b" required weight 2
        response "all"
        {
            //sequential
            speak "A1"
            speak "A2"
            speak "A3"
        }
        response "twice" { sequential
            norepeat
            speak "B1"
            speak B2
        }
        rule "a" { criteria IsAnnouncement HereA
            response all
        }
        rule "b"
        {
            criteria IsAnnouncement HereB
            response twice
        }
        rule "nag"
        {
            criteria "Nagging"
            scene "scenes/never.vcd"
        }
        """;

    static Dictionary<string, string> Facts(string map, string concept = "announcement") => new() { ["map"] = map, ["concept"] = concept };

    [Fact]
    public void RulesSayTheRightThing()
    {
        var rules = ResponseRules.Parse(Talk);
        var talker = new ResponseRules.Talker(rules, new Random(1));
        string?[] said = [.. Enumerable.Range(0, 6).Select(_ => talker.Next(Facts("map_a"))?.What)];
        Assert.Equal(["A1", "A2", "A3"], said.Take(3).Order()); // nothing twice until all have been said
        Assert.Equal(["A1", "A2", "A3"], said.Skip(3).Order());
        Assert.Equal(["B1", "B2", null], Enumerable.Range(0, 3).Select(_ => talker.Next(Facts("map_b"))?.What));
        Assert.Null(talker.Next(Facts("map_a", "other")));
        Assert.Equal(["a", "nag"], rules.For(new Dictionary<string, string> { ["map"] = "map_a" }).Rules.Select(r => r.Name)); // what a map needs
        Assert.True(ResponseRules.Fits("[0,50]", "50"));
        Assert.False(ResponseRules.Fits(">=5", null));
        Assert.True(ResponseRules.Fits("!=1", null));
        Assert.Equal(["X"], ResponseRules.Parse("#include \"talker/more.txt\"", n => n == "talker/more.txt" ? "rule r { speak \"X\" }" : null).Groups.Values.Single().Lines.Select(l => l.What));
    }

    static MapLogic Logic(string entities, Func<MapLogicData, MapLogicData>? with = null)
    {
        var bsp = MapWorldTests.World(MapWorldTests.Worldspawn + entities);
        var data = MapLogicData.Create(BspFile.Read(new MemoryStream(bsp)), EntityLump.Read(new MemoryStream(bsp)), ["hl2", "bms"], _ => null) with { Nodes = [], Map = "map_a" };
        return new(with?.Invoke(data) ?? data);
    }

    static List<MapLogic.Output> Run(MapLogic l, double seconds, params float[][] players)
    {
        var all = new List<MapLogic.Output>();
        for (var t = 0.0; t < seconds - 1e-9; t += 0.1) all.Add(l.Step(new(0.1, players.Length > 0 ? players : [[1, 0, 0, 0]], [])));
        return all;
    }

    [Fact]
    public void SpeakersSpeakNowAndThenAndEverywhere()
    {
        MapSounds.Entry Entry() => new([0], [1, 1], [100, 100], [75, 75], true);
        var l = Logic("""{ "classname" "env_speaker" "targetname" "s" "spawnflags" "1" "rulescript" "Scripts\talker\a.txt" "delaymin" "4" "delaymax" "4" "concept" "announcement" }""" + "\n", d => d with
        {
            Responses = new() { ["scripts/talker/a.txt"] = ResponseRules.Parse(Talk) },
            Sounds = new() { Files = [new("x.wav", 1, false, "x.wav")], Entries = new() { ["a1"] = Entry(), ["a2"] = Entry(), ["a3"] = Entry() } },
        });
        List<MapLogic.Sound> Heard(double seconds) => [.. Run(l, seconds).SelectMany(o => o.Sounds).Where(s => s.Start)];
        Assert.Empty(Heard(20)); // flag 1: silent at first
        l.World.Input("s", "TurnOn");
        var heard = Heard(10);
        Assert.Equal(3, heard.Count); // now, after 4 and after 8 seconds
        Assert.All(heard, s => Assert.Equal(0, s.Far));
        l.World.Input("s", "TurnOff");
        Assert.Empty(Heard(10));
        Assert.Equal(["A1", "A2", "A3"], ((SpeakerLogic)l.World.Find("s")!.Logic!).Sounds.Order());
    }

    [Fact]
    public void SpeedGoesToWhoeverSetItOffOrEveryone()
    {
        var l = Logic("""{ "classname" "player_speedmod" "targetname" "m" }""" + "\n" + """{ "classname" "env_cascade_light" "targetname" "c" }""" + "\n");
        l.World.Input("m", "ModifySpeed", ".3");
        Assert.Equal([[1, 0.3f], [2, 0.3f]], Run(l, 0.3, [1, 0, 0, 0], [2, 9, 0, 0]).SelectMany(o => o.Speeds));
        l.World.Input("c", "SetCSMVolume");
        Assert.DoesNotContain(Run(l, 0.3).SelectMany(o => o.Log), s => s.Contains("not done yet"));
    }

    const string Model = "models/synth/quad.mdl";
    static MapLogicData Walks(MapLogicData d) => d with { Lengths = [new(Model, "act_idle", 1, true, [0, 0, 0, 0]), new(Model, "act_walk", 1, true, [100, 0, 0, 0])] };

    [Fact]
    public void LeadersWaitForWhomTheyLead()
    {
        var l = Logic("""{ "classname" "npc_citizen" "targetname" "guide" "model" "models/synth/quad.mdl" "origin" "0 0 0" }""" + "\n" + """{ "classname" "info_target" "targetname" "goal" "origin" "1000 0 0" "angles" "0 90 0" }""" + "\n"
            + """{ "classname" "ai_goal_lead" "targetname" "lead" "actor" "guide" "goal" "goal" "LeadDistance" "64" "SuccessDistance" "32" "Retrieve" "0" "spawnflags" "2" "OnArrival" "here,Add,1,0,-1" "OnSuccess" "done,Add,1,0,-1" }""" + "\n"
            + """{ "classname" "math_counter" "targetname" "here" }""" + "\n" + """{ "classname" "math_counter" "targetname" "done" }""" + "\n", Walks);
        CharacterLogic Guide() => (CharacterLogic)l.World.Find("guide")!.Logic!;
        string Value(string c) => l.World.Find(c)!.Logic!.State["value"];
        l.World.Input("lead", "Activate");
        Run(l, 2, [1, 0, 0, 0]);
        Assert.InRange(Guide().Position.X, 100, 260);
        Run(l, 6, [1, 0, 0, 0]); // stays behind: more than four times 64
        var stopped = Guide().Position.X;
        Assert.InRange(stopped, 250, 320);
        Assert.Equal(CharacterLogic.Idle, Guide().Sequence);
        Run(l, 20, [1, 0, 0, 0]);
        Assert.Equal(stopped, Guide().Position.X);
        Run(l, 10, [1, 1200, 0, 0]); // overtaken: that isn't behind
        Assert.InRange(Guide().Position.X, 930, 1001);
        Assert.Equal("1", Value("here"));
        Assert.Equal("0", Value("done"));
        Run(l, 1, [1, 990, 30, 0]);
        Assert.Equal("1", Value("done"));
        Assert.Equal("False", l.World.Find("lead")!.Logic!.State["active"]);
    }

    [Fact]
    public void LeadersFetchWhoeverIsLost()
    {
        var l = Logic("""{ "classname" "npc_citizen" "targetname" "guide" "model" "models/synth/quad.mdl" "origin" "0 0 0" }""" + "\n" + """{ "classname" "info_target" "targetname" "goal" "origin" "1000 0 0" }""" + "\n"
            + """{ "classname" "ai_goal_lead" "targetname" "lead" "actor" "guide" "goal" "goal" "LeadDistance" "64" "StartActive" "1" }""" + "\n", Walks);
        Run(l, 25, [1, -600, 0, 0]);
        Assert.InRange(Vector3.Distance(((CharacterLogic)l.World.Find("guide")!.Logic!).Position, new(-600, 0, 0)), 40, 110);
        Run(l, 3, [1, -560, 0, 0]); // comes along
        Assert.InRange(((CharacterLogic)l.World.Find("guide")!.Logic!).Position.X, -460, -200);
    }

    [Fact]
    public void AllyManagerAsksForMore()
    {
        var l = Logic("""{ "classname" "npc_citizen" "targetname" "pal" "model" "models/synth/quad.mdl" "origin" "50 0 0" }""" + "\n"
            + """{ "classname" "ai_ally_manager" "targetname" "m" "maxallies" "3" "maxmedics" "1" "OnZeroAllies" "zero,Add,1,0,-1" "SpawnAlly0" "a,Add,1,0,-1" "SpawnAlly1" "b,Add,1,0,-1" "SpawnMedicAlly" "med,Add,1,0,-1" }""" + "\n"
            + string.Concat(new[] { "zero", "a", "b", "med" }.Select(n => $$"""{ "classname" "math_counter" "targetname" "{{n}}" }""" + "\n")), Walks);
        string[] Values() => [.. new[] { "zero", "a", "b", "med" }.Select(n => l.World.Find(n)!.Logic!.State["value"])];
        Run(l, 2.5);
        l.World.Input("m", "Replenish"); // one of three is here: a medic and one more
        Run(l, 0.5);
        Assert.Equal(["0", "1", "0", "1"], Values());
        l.World.Input("pal", "Kill");
        Run(l, 2);
        Assert.Equal("1", Values()[0]);
    }
}
