using System.Numerics;
using SourceEntities;
using SourceFormats;
using SourceImport;
using SourcePack.HalfLife2;
using SourcePacks.Logic;

/// <summary>Spawned people, ai_goal_actbusy and turnstiles: what d1_trainstation_01 missed (owner, 2026-12-30).</summary>
public class BusyTests
{
    const string Model = "models/synth/quad.mdl";
    const string Acts = """
        "ActBusy.txt"
        {
            "lean" { "busy_anim" "ACT_LEAN" "entry_sequence" "lean_in" "exit_sequence" "lean_out" "min_time" "3" "max_time" "3" "interrupts" "BA_INT_NONE" }
            "stand" { "busy_sequence" "stand_there" "max_time" "0" "min_time" "0" }
            "broken" { "min_time" "1" }
        }
        """;

    static string Person(string name, string at, string more = "") => $$"""{ "classname" "npc_citizen" "targetname" "{{name}}" "model" "{{Model}}" "origin" "{{at}}" {{more}} }""" + "\n";
    static string Hint(string name, string at, string act, string more = "") => $$"""{ "classname" "info_node_hint" "targetname" "{{name}}" "origin" "{{at}}" "angles" "0 90 0" "hinttype" "12" "hintactivity" "{{act}}" {{more}} }""" + "\n";

    static MapLogicData Data(string entities)
    {
        var bsp = MapWorldTests.World(MapWorldTests.Worldspawn + entities);
        MapLogicData.Length L(string s, float seconds, bool loops, float x = 0) => new(Model, s, seconds, loops, [x, 0, 0, 0]);
        return MapLogicData.Create(BspFile.Read(new MemoryStream(bsp)), EntityLump.Read(new MemoryStream(bsp)), ["hl2"], _ => null) with
        {
            Nodes = [], Acts = [.. MapActs.Parse(Acts)],
            Lengths = [L("act_idle", 1, true), L("act_walk", 1, true, 100), L("act_lean", 2, true), L("lean_in", 1, false), L("lean_out", 1, false), L("stand_there", 1, true)],
        };
    }

    static List<MapLogic.Output> Run(MapLogic l, double seconds, params float[][] players)
    {
        var all = new List<MapLogic.Output>();
        for (var t = 0.0; t < seconds - 1e-9; t += 0.1) all.Add(l.Step(new(0.1, players, [])));
        return all;
    }

    static CharacterLogic Who(MapLogic l, string name) => (CharacterLogic)l.World.Find(name)!.Logic!;

    [Fact]
    public void SpawnedPeopleTakeTheirModelsPlace()
    {
        var l = new MapLogic(Data("""{ "classname" "point_template" "targetname" "maker" "Template01" "girl" "spawnflags" "2" "OnEntitySpawned" "goal,ForceNPCToActBusy,girl fence teleport 0,0.1,-1" }""" + "\n"
            + Person("girl", "10 20 0") + Hint("fence", "300 0 0", "stand") + """{ "classname" "ai_goal_actbusy" "targetname" "goal" }"""));
        Assert.Equal([2], Run(l, 0.5).SelectMany(o => o.Hide));
        l.World.Input("maker", "ForceSpawn");
        var after = Run(l, 0.5);
        Assert.Equal([2], after.SelectMany(o => o.Show));
        Assert.Equal([290f, -20, 0], after.SelectMany(o => o.Moves).Last(m => m.E == 2).T);
        Assert.Equal("stand_there", Who(l, "girl").Sequence);
        l.World.Input("maker", "ForceSpawn"); // there's only one model to show
        Assert.Empty(Run(l, 0.5).SelectMany(o => o.Show));
        l.World.Input("girl", "Kill");
        Assert.Equal([2], Run(l, 0.5).SelectMany(o => o.Hide));
        l.World.Input("maker", "ForceSpawn");
        Assert.Equal([2], Run(l, 0.5).SelectMany(o => o.Show));
    }

    [Fact]
    public void WalksThereGetsBusyAndGetsUpAgain()
    {
        var l = new MapLogic(Data(Person("joe", "0 0 0") + Hint("wall", "200 0 0", "lean")
            + """{ "classname" "ai_goal_actbusy" "targetname" "goal" "OnNPCStartedBusy" "on,Add,1,0,-1" "OnNPCFinishedBusy" "off,Add,1,0,-1" }""" + "\n"
            + """{ "classname" "math_counter" "targetname" "on" }""" + "\n" + """{ "classname" "math_counter" "targetname" "off" }""" + "\n"
            + """{ "classname" "scripted_sequence" "targetname" "away" "m_iszEntity" "joe" "m_fMoveTo" "1" "origin" "0 0 0" }"""));
        string Value(string counter) => l.World.Find(counter)!.Logic!.State["value"];
        l.World.Input("goal", "ForceNPCToActBusy", "joe wall");
        Run(l, 1);
        Assert.Equal(CharacterLogic.Walk, Who(l, "joe").Sequence);
        Run(l, 1.7);
        Assert.Equal("lean_in", Who(l, "joe").Sequence);
        Assert.Equal(90, Who(l, "joe").Yaw, 1f);
        Run(l, 1.5);
        Assert.Equal("ACT_LEAN", Who(l, "joe").Sequence);
        Assert.Equal(("1", "0"), (Value("on"), Value("off")));
        l.World.Input("goal", "ForceNPCToActBusy", "joe wall"); // has to stand up first
        Run(l, 2.5);
        Assert.Equal("lean_out", Who(l, "joe").Sequence);
        Run(l, 2);
        Assert.Equal((CharacterLogic.Idle, "1"), (Who(l, "joe").Sequence, Value("off")));
        // A script takes them away from it.
        l.World.Input("goal", "ForceNPCToActBusy", "joe wall");
        Run(l, 1.5);
        l.World.Input("away", "BeginSequence");
        Run(l, 4);
        Assert.Equal(0, Who(l, "joe").Position.X, 1f);
    }

    /// <summary>d1_trainstation_01's man at the table sat beside his bench (owner, 2026-12-31): sitting down moves people, getting up moves them back.</summary>
    [Fact]
    public void SittingDownTakesThemOntoTheSeat()
    {
        var data = Data(Person("joe", "0 0 0") + Hint("bench", "200 0 0", "lean") + """{ "classname" "ai_goal_actbusy" "targetname" "goal" }""");
        // 30 ahead and 10 to the left while turning round; the hint looks along +y.
        data = data with { Lengths = [.. data.Lengths.Select(l => l.Sequence == "lean_in" ? l with { Travel = [30, 10, 0, 180] } : l.Sequence == "lean_out" ? l with { Travel = [30, 10, 0, 180] } : l)] };
        var l = new MapLogic(data);
        l.World.Input("goal", "ForceNPCToActBusy", "joe bench teleport");
        Run(l, 0.5);
        Assert.Equal(new Vector3(200, 0, 0), Who(l, "joe").Position); // the animation itself shows the way there
        Run(l, 1);
        Assert.Equal("ACT_LEAN", Who(l, "joe").Sequence);
        Assert.True(Vector3.Distance(new(190, 30, 0), Who(l, "joe").Position) < 0.1f, Who(l, "joe").Position.ToString());
        Assert.Equal(-90, MathF.IEEERemainder(Who(l, "joe").Yaw, 360), 1f);
        Run(l, 4.5);
        Assert.Equal(CharacterLogic.Idle, Who(l, "joe").Sequence);
        Assert.True(Vector3.Distance(new(200, 0, 0), Who(l, "joe").Position) < 0.1f, Who(l, "joe").Position.ToString());
    }

    [Fact]
    public void AQueueMovesUpButNotPastAPlayer()
    {
        var l = new MapLogic(Data(Person("a", "100 0 0") + Person("b", "200 0 0") + Person("c", "300 0 0") + Hint("n1", "100 0 0", "stand") + Hint("n2", "200 0 0", "stand") + Hint("n3", "300 0 0", "stand") + Hint("n4", "400 0 0", "stand")
            + """{ "classname" "ai_goal_actbusy_queue" "targetname" "line" "node01" "n1" "node02" "n2" "node03" "n3" "node04" "n4" "node_exit" "out" }""" + "\n" + """{ "classname" "info_target" "targetname" "out" "origin" "0 500 0" }"""));
        l.World.Input("line", "Activate");
        foreach (var (who, node) in new[] { ("a", "n1"), ("b", "n2"), ("c", "n3") }) l.World.Input("line", "ForceNPCToActBusy", $"{who} {node}");
        Run(l, 1);
        l.World.Input("line", "PlayerStartedBlocking", "3"); // c has to go behind the player
        Run(l, 3);
        Assert.Equal(400, Who(l, "c").Position.X, 1f);
        l.World.Input("line", "MoveQueueUp");
        Run(l, 8);
        Assert.Equal([0f, 100, 400], new[] { "a", "b", "c" }.Select(n => MathF.Round(Who(l, n).Position.X)));
        l.World.Input("line", "PlayerStoppedBlocking", "3");
        Run(l, 5);
        Assert.Equal(200, Who(l, "c").Position.X, 1f);
    }

    [Fact]
    public void AnimationsForActsAreExported()
    {
        var bsp = MapWorldTests.World(MapWorldTests.Worldspawn + Person("joe", "0 0 0", "\"hintgroup\" \"g\"") + Hint("one", "0 0 0", "lean", "\"Group\" \"g\"") + Hint("two", "0 0 0", "stand")
            + """{ "classname" "ai_goal_actbusy" "targetname" "goal" "actor" "j*" }""");
        var lump = EntityLump.Read(new MemoryStream(bsp));
        var acts = MapActs.Parse(Acts).ToArray();
        Assert.Equal(["lean", "stand"], acts.Select(a => a.Name));
        IEnumerable<string> Of(EntityLump map) => MapSequences.Read(map, MapLogicData.PacksOf(["hl2"]), null, acts).Of(map.Entities.First(e => e.TargetName == "joe"))!.Order(StringComparer.Ordinal);
        Assert.Equal(["ACT_IDLE", "ACT_LEAN", "ACT_WALK", "lean_in", "lean_out"], Of(lump)); // the other one is for another group
        var forced = EntityLump.Read(new MemoryStream(MapWorldTests.World(MapWorldTests.Worldspawn + Person("joe", "0 0 0") + Hint("two", "0 0 0", "stand") + Hint("one", "0 0 0", "lean")
            + """{ "classname" "ai_goal_actbusy" "targetname" "goal" }""" + "\n" + """{ "classname" "logic_auto" "OnMapSpawn" "goal,ForceNPCToActBusy,joe two $plaza_walk 0,0,-1" }""")));
        Assert.Equal(["ACT_IDLE", "ACT_WALK", "plaza_walk", "stand_there"], Of(forced));
    }

    /// <summary>The way out of the station's first hall. Four arms, 40 long, round a post.</summary>
    [Fact]
    public void TurnstilesGiveWay()
    {
        static float[] Box(float x0, float y0, float x1, float y1) => [1, 0, 0, x1, -1, 0, 0, -x0, 0, 1, 0, y1, 0, -1, 0, -y0, 0, 0, 1, 80, 0, 0, -1, 0];
        var data = Data("""{ "classname" "func_physbox" "targetname" "stile" "model" "*1" "origin" "500 500 0" }""" + "\n"
            + """{ "classname" "phys_hinge" "origin" "500 500 40" "hingeaxis" "500 500 10" "attach1" "stile" }""");
        var l = new MapLogic(data with { Brushes = new() { [1] = new([-40, -40, 0], [40, 40, 80], [Box(-40, -1, 40, 1), Box(-1, -40, 1, 40)]) } });
        Assert.Empty(Run(l, 1, [7, 700, 500, 0]).SelectMany(o => o.Moves));
        // Half way round, a quarter circle at a time in the gap between two arms.
        Quaternion last = Quaternion.Identity;
        double turned = 0;
        for (var a = 45; a <= 225; a += 3)
        {
            var (sin, cos) = MathF.SinCos(a * MathF.PI / 180);
            foreach (var m in l.Step(new(0.05, [[7, 500 + 26 * cos, 500 + 26 * sin, 0]], [])).Moves)
            {
                var now = new Quaternion(m.R[0], m.R[1], m.R[2], m.R[3]);
                var by = now * Quaternion.Conjugate(last);
                turned += 2 * Math.Atan2(by.W < 0 ? -by.Z : by.Z, Math.Abs(by.W)) * 180 / Math.PI;
                last = now;
                Assert.Equal(0, new Vector3(m.T[0], m.T[1], m.T[2]).Length(), 0.01f); // it stays on its hinge
            }
        }
        Assert.InRange(turned, 165, 195);
        Run(l, 5, [7, 700, 500, 0]);
        Assert.Empty(Run(l, 1, [7, 700, 500, 0]).SelectMany(o => o.Moves)); // and comes to rest
    }
}
