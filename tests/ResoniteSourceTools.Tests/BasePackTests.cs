using System.Numerics;
using SourceEntities;
using SourceFormats;
using SourceFormats.Fgd;
using SourceFs;
using SourcePack.Base;
using SourcePacks;
using SourcePacks.Logic;

/// <summary>
/// The Base pack: I/O semantics run in a LogicWorld (synthetic maps and real INFRA chains) and the unhandled-class reports for INFRA,
/// HL2 and SDK 2013 maps. Installed-game cases return early when the game is missing.
/// </summary>
public class BasePackTests
{
    static readonly string Common = Environment.GetEnvironmentVariable("SOURCE_GAMES_DIR")
        ?? (OperatingSystem.IsWindows() ? @"E:\SteamLibrary\steamapps\common" : "/mnt/steamdrive/SteamLibrary/steamapps/common");

    static readonly PackSet Packs = PackSet.Create([new BasePack()]);

    static (GameInfo Info, MountedFileSystem Fs)? Mount(params string[] gameinfo)
    {
        var gi = Path.Combine([Common, .. gameinfo, "gameinfo.txt"]);
        if (!File.Exists(gi)) return null;
        var info = GameInfo.Load(gi);
        return (info, SearchPathResolver.Mount(info, Path.GetDirectoryName(info.GameInfoDirectory)!, GameProfiles.Resolve(info, null, null)));
    }

    static LogicWorld World(string entities, LogicOptions? options = null)
    {
        var w = new LogicWorld(EntityLump.Parse(entities), Packs, options);
        w.Start();
        return w;
    }

    static IEnumerable<TraceEntry> Outputs(LogicWorld w, string entity, string output) =>
        w.Trace.Where(t => t.Kind == TraceKind.Output && t.Entity.Contains($"'{entity}'") && t.Name == output);

    static IEnumerable<TraceEntry> Inputs(LogicWorld w, string entity, string input) =>
        w.Trace.Where(t => t.Kind == TraceKind.Input && t.Entity.Contains($"'{entity}'") && t.Name == input);

    // --- synthetic maps ------------------------------------------------------------------------------------------------------

    [Fact]
    public void RelayTimerDoorChainRunsOnEngineTimes()
    {
        // 64 x 64 x 128 door brush moving up: travel = 128 - 2 - lip 6 = 120 units at 60 u/s = 2 s, back after wait 3.
        var w = World("""
            { "classname" "logic_relay" "targetname" "start" "OnTrigger" "tmr,Enable,,0.5,-1" }
            { "classname" "logic_timer" "targetname" "tmr" "StartDisabled" "1" "RefireTime" "1.5" "OnTimer" "door,Open,,0,1" "OnTimer" "tmr,Disable,,0,-1" }
            { "classname" "func_door" "targetname" "door" "model" "*1" "movedir" "-90 0 0" "speed" "60" "lip" "6" "wait" "3"
              "OnFullyOpen" "done,Trigger,,0,-1" "OnFullyClosed" "done,Trigger,,0,-1" }
            { "classname" "logic_relay" "targetname" "done" "spawnflags" "2" }
            """, new LogicOptions { BrushBounds = i => i == 1 ? (new Vector3(-32, -32, 0), new Vector3(32, 32, 128)) : null });
        w.Input("start", "Trigger");
        w.RunUntil(10);

        Assert.Equal(2.0, Assert.Single(Outputs(w, "tmr", "OnTimer")).Time, 6); // enabled at 0.5, fires 1.5 s later, then disabled
        Assert.Equal(2.0, Assert.Single(Outputs(w, "door", "OnOpen")).Time, 6);
        Assert.Equal(4.0, Assert.Single(Outputs(w, "door", "OnFullyOpen")).Time, 4);
        Assert.Equal(7.0, Assert.Single(Outputs(w, "door", "OnClose")).Time, 4); // wait 3 after fully open
        Assert.Equal(9.0, Assert.Single(Outputs(w, "door", "OnFullyClosed")).Time, 4);
        Assert.Equal([4.0, 9.0], Inputs(w, "done", "Trigger").Select(t => Math.Round(t.Time, 4)));
        var door = (DoorLogic)w.Find("door")!.Logic!;
        Assert.Equal((ToggleState.AtBottom, 120.0), (door.Toggle, door.Distance));
        Assert.DoesNotContain(w.Trace, t => t.Kind is TraceKind.Rejected or TraceKind.NotFound or TraceKind.Unhandled);
    }

    [Fact]
    public void DoorReversesFromWhereItIsAndHonoursLocks()
    {
        var w = World("""
            { "classname" "func_door" "targetname" "door" "model" "*1" "movedir" "0 0 0" "speed" "10" "wait" "-1" }
            """, new LogicOptions { BrushBounds = _ => (Vector3.Zero, new Vector3(102, 10, 10)) });
        w.Input("door", "Open");
        w.RunUntil(4); // 40 of 100 units
        var door = (DoorLogic)w.Find("door")!.Logic!;
        Assert.Equal(40, door.Position, 3);
        w.Input("door", "Close");
        w.RunUntil(10);
        Assert.Equal(8.0, Outputs(w, "door", "OnFullyClosed").Single().Time, 4); // 40 units back at 10 u/s
        w.Input("door", "Lock");
        w.Input("door", "Open");
        w.RunUntil(30);
        Assert.Single(Outputs(w, "door", "OnOpen")); // the locked Open did nothing
        w.Input("door", "SetSpeed", "100");
        w.Input("door", "Unlock");
        w.Input("door", "Toggle");
        w.RunUntil(40);
        Assert.Equal(31.0, Outputs(w, "door", "OnFullyOpen").Single().Time, 4); // new speed for the next move, wait -1 = stays
    }

    [Fact]
    public void RelayBlocksRetriggerUntilItsLastOutputFired()
    {
        var w = World("""
            { "classname" "logic_relay" "targetname" "r" "OnTrigger" "c,Add,1,2,-1" }
            { "classname" "logic_relay" "targetname" "fast" "spawnflags" "2" "OnTrigger" "c,Add,10,2,-1" }
            { "classname" "logic_relay" "targetname" "once" "spawnflags" "1" "OnTrigger" "c,Add,100,0,-1" }
            { "classname" "math_counter" "targetname" "c" }
            """);
        w.Input("r", "Trigger");
        w.Input("r", "Trigger", delay: 1);     // ignored: waiting for refire until 2.001
        w.Input("r", "Trigger", delay: 2.5);   // accepted
        w.Input("fast", "Trigger");
        w.Input("fast", "Trigger", delay: 0.1); // fast retrigger allowed
        w.Input("once", "Trigger");
        w.Input("once", "Trigger", delay: 0.1); // removed after the first
        w.RunUntil(10);
        Assert.Equal(2, Outputs(w, "r", "OnTrigger").Count());
        Assert.Equal(1 + 1 + 10 + 10 + 100, ((MathCounterLogic)w.Find("c")!.Logic!).Value);
        Assert.True(w.Entities.Single(e => e.Name == "once").Removed);
    }

    [Fact]
    public void InstanceProxyRelaysByNumber()
    {
        // What vbsp leaves after collapsing an instance: numbered inputs from outside, numbered outputs inside.
        var w = World("""
            { "classname" "func_instance_io_proxy" "targetname" "inst-proxy"
              "OnProxyRelay1" "inst-a,Trigger,,0,-1" "OnProxyRelay2" "inst-b,Trigger,,0.5,-1" "OnProxyRelay16" "!activator,Kill,,1,-1" }
            { "classname" "logic_relay" "targetname" "inst-a" }
            { "classname" "logic_relay" "targetname" "inst-b" }
            """);
        w.Input("inst-proxy", "OnProxyRelay2", "ignored");
        w.Input("inst-proxy", "onproxyrelay1");
        w.Input("inst-proxy", "OnProxyRelay17"); // the engine has 16
        w.RunUntil(0.9);
        Assert.Equal(0.5, Assert.Single(Outputs(w, "inst-b", "OnTrigger")).Time, 6);
        Assert.Equal(0, Assert.Single(Outputs(w, "inst-a", "OnTrigger")).Time, 6);
        Assert.Equal("OnProxyRelay17", Assert.Single(w.Trace, t => t.Kind == TraceKind.Unhandled).Name);
        w.Input("inst-proxy", "OnProxyRelay16");
        w.RunUntil(3);
        Assert.True(w.Entities.Single(e => e.Name == "inst-proxy").Removed); // !activator is the proxy, not the player
        var handler = Packs.Find("func_instance_io_proxy")!.Handler;
        Assert.Equal(16, handler.Inputs.Count(p => InstanceIoProxyLogic.Relay(p.Name) > 0));
        Assert.Equal(["OnProxyRelay3"], handler.Inputs.Single(p => p.Name == "OnProxyRelay3").Fires!);
    }

    [Fact]
    public void GlobalsAndCounters()
    {
        var w = World("""
            { "classname" "env_global" "targetname" "g" "globalstate" "power" "initialstate" "1" "spawnflags" "1" "Counter" "c,SetValue,,0,-1" }
            { "classname" "env_global" "targetname" "none" }
            { "classname" "math_counter" "targetname" "c" }
            """);
        Assert.True(w.Globals["power"]);
        Assert.True(w.Entities.Single(e => e.Name == "none").Removed);
        w.Input("g", "SetCounter", "3");
        w.Input("g", "AddToCounter", "4");
        w.Input("g", "GetCounter");
        w.Input("g", "Toggle");
        w.RunUntil(1);
        Assert.Equal(7, ((MathCounterLogic)w.Find("c")!.Logic!).Value);
        Assert.False(w.Globals["power"]);
        w.Input("g", "Remove");
        w.Input("g", "Toggle");
        w.RunUntil(2);
        Assert.False(w.Globals["power"]); // dead states don't toggle
    }

    [Fact]
    public void RemapsValuesAndColours()
    {
        var w = World("""
            { "classname" "math_remap" "targetname" "r" "in1" "0" "in2" "10" "out1" "100" "out2" "200" "OutValue" "c,SetValue,,0,-1" }
            { "classname" "math_remap" "targetname" "strict" "spawnflags" "1" "in1" "0" "in2" "10" "out1" "0" "out2" "1" }
            { "classname" "math_colorblend" "targetname" "b" "inmin" "0" "inmax" "2" "colormin" "0 0 0" "colormax" "200 100 50" }
            { "classname" "math_counter" "targetname" "c" }
            """);
        w.Input("r", "InValue", "15"); // out of range extrapolates without flag 2
        w.Input("strict", "InValue", "15");
        w.Input("b", "InValue", "1");
        w.RunUntil(1);
        Assert.Equal(250, ((MathCounterLogic)w.Find("c")!.Logic!).Value);
        Assert.Empty(Outputs(w, "strict", "OutValue"));
        Assert.Equal("100 50 25", Assert.Single(Outputs(w, "b", "OutColor")).Detail);
        w.Input("r", "Disable");
        w.Input("r", "InValue", "5");
        w.RunUntil(2);
        Assert.Single(Outputs(w, "r", "OutValue"));
    }

    [Fact]
    public void EntityMakerSpawnsItsTemplate()
    {
        var w = World("""
            { "classname" "env_entity_maker" "targetname" "maker" "EntityTemplate" "tpl" "OnEntitySpawned" "done,Trigger,,0,-1" }
            { "classname" "point_template" "targetname" "tpl" "Template01" "box" }
            { "classname" "func_breakable" "targetname" "box" "health" "5" }
            { "classname" "logic_relay" "targetname" "done" "spawnflags" "2" }
            """);
        Assert.Null(w.Find("box"));
        w.Input("maker", "ForceSpawn");
        w.Input("maker", "ForceSpawn");
        w.RunUntil(1);
        Assert.Equal(["box", "box"], w.Entities.Where(e => !e.Removed && e.ClassName == "func_breakable").Select(e => e.Name)); // nothing in the template refers to it, so it keeps its name
        Assert.Equal(2, Outputs(w, "done", "OnTrigger").Count());
        Assert.Empty(Outputs(w, "tpl", "OnEntitySpawned")); // only the maker's own output fires
    }

    [Fact]
    public void BreakablesTrackHealth()
    {
        var w = World("""
            { "classname" "func_breakable" "targetname" "crate" "health" "20" }
            { "classname" "func_breakable" "targetname" "wall" "health" "20" "spawnflags" "1" }
            { "classname" "func_breakable" "targetname" "glass" "health" "20" "material" "7" }
            { "classname" "func_breakable" "targetname" "plank" "health" "20" "spawnflags" "4" "pressuredelay" "1.5" }
            """);
        w.Signal("crate", "Damage:5");
        w.Signal("wall", "Damage:500");
        w.Input("glass", "Break");
        w.Signal("plank", "Stand");
        w.RunUntil(1);
        Assert.Equal("0.75", Assert.Single(Outputs(w, "crate", "OnHealthChanged")).Detail);
        w.Input("crate", "RemoveHealth", "15");
        w.Input("wall", "Break");
        w.RunUntil(3);
        Assert.Single(Outputs(w, "crate", "OnBreak"));
        Assert.Single(Outputs(w, "wall", "OnBreak"));
        Assert.Empty(Outputs(w, "glass", "OnBreak"));
        Assert.Equal(1.5, Assert.Single(Outputs(w, "plank", "OnBreak")).Time, 4);
        Assert.Equal(["glass"], w.Entities.Where(e => !e.Removed).Select(e => e.Name));
    }

    [Fact]
    public void TeleportersAndParticles()
    {
        var w = World("""
            { "classname" "point_teleport" "targetname" "here" "origin" "1 2 3" "target" "ball" }
            { "classname" "point_teleport" "targetname" "home" "origin" "9 9 9" "target" "ball" "spawnflags" "1" }
            { "classname" "prop_physics" "targetname" "ball" "origin" "5 5 5" }
            { "classname" "info_particle_system" "targetname" "smoke" "effect_name" "steam" "start_active" "1" }
            """);
        w.Input("here", "Teleport");
        w.RunUntil(1);
        Assert.Equal("1 2 3", w.Find("ball")!.Get("origin"));
        w.Input("home", "Teleport");
        w.Input("smoke", "Start"); // already running
        w.Input("smoke", "Stop");
        w.RunUntil(2);
        Assert.Equal("5 5 5", w.Find("ball")!.Get("origin"));
        Assert.Equal(["particles.start", "particles.stop"], w.Trace.Where(t => t.Kind == TraceKind.Effect && t.Entity.Contains("smoke")).Select(t => t.Name));
        Assert.DoesNotContain(w.Trace, t => t.Kind is TraceKind.Rejected or TraceKind.Unhandled);
    }

    [Fact]
    public void CounterHitsMaxOnceAndPassesItsValueOn()
    {
        var w = World("""
            { "classname" "math_counter" "targetname" "c" "startvalue" "1.9" "min" "0" "max" "3"
              "OnHitMax" "max,Trigger,,0,-1" "OutValue" "cmp,SetValueCompare,,0,-1" "OutValue" "lin,SetSpeed,,0,-1" }
            { "classname" "logic_relay" "targetname" "max" "spawnflags" "2" }
            { "classname" "logic_compare" "targetname" "cmp" "CompareValue" "2" "OnGreaterThan" "gt,Trigger,,0,-1" "OnEqualTo" "eq,Trigger,,0,-1" }
            { "classname" "logic_relay" "targetname" "gt" "spawnflags" "2" }
            { "classname" "logic_relay" "targetname" "eq" "spawnflags" "2" }
            { "classname" "func_movelinear" "targetname" "lin" "movedistance" "10" "speed" "1" }
            { "classname" "logic_relay" "targetname" "bad" "OnTrigger" "c,Add,,0,-1" }
            """);
        var c = (MathCounterLogic)w.Find("c")!.Logic!;
        Assert.Equal(1, c.Value); // startvalue is read with atoi
        w.Input("c", "Add", "1");      // 2 → OnEqualTo
        w.Input("c", "Add", "5");      // 7 clamps to 3 → OnHitMax, OnGreaterThan
        w.Input("c", "Add", "1");      // still max: OnHitMax doesn't repeat
        w.Input("bad", "Trigger");     // a void value can't become Add's float: the engine rejects it
        w.RunUntil(1);
        Assert.Equal(3, c.Value);
        Assert.Single(Outputs(w, "max", "OnTrigger"));
        Assert.Single(Outputs(w, "eq", "OnTrigger"));
        Assert.Equal(2, Outputs(w, "gt", "OnTrigger").Count());
        Assert.Equal(3, ((MoveLinearLogic)w.Find("lin")!.Logic!).Speed); // OutValue's float reached SetSpeed (no parameter override)
        Assert.Contains(w.Trace, t => t.Kind == TraceKind.Rejected && t.Name == "Add");
    }

    /// <summary>The alarm button in Black Mesa's lobby (bm_c1a0a): a counter's number picks what the guard says, the button stays locked until he's done.</summary>
    [Fact]
    public void ACountersNumberPicksACase()
    {
        var w = World("""
            { "classname" "math_counter" "targetname" "presses" "startvalue" "0" "min" "0" "max" "6" "OutValue" "which,InValue,,0,-1" }
            { "classname" "logic_case" "targetname" "which" "Case01" "1" "Case02" "2" "OnCase01" "first,Trigger,,0,-1" "OnCase02" "second,Trigger,,0,-1" "OnDefault" "other,Trigger,,0,-1" }
            { "classname" "logic_relay" "targetname" "first" "spawnflags" "2" }
            { "classname" "logic_relay" "targetname" "second" "spawnflags" "2" }
            { "classname" "logic_relay" "targetname" "other" "spawnflags" "2" }
            """);
        foreach (var (press, relay) in new[] { (1, "first"), (2, "second"), (3, "other") })
        {
            w.Input("presses", "Add", "1");
            w.RunUntil(press);
            Assert.Single(Outputs(w, relay, "OnTrigger"));
        }
        Assert.DoesNotContain(w.Trace, t => t.Kind == TraceKind.Rejected);
    }

    [Fact]
    public void BranchListenerCaseAndUserOutputs()
    {
        var w = World("""
            { "classname" "logic_branch" "targetname" "b1" "InitialValue" "0" }
            { "classname" "logic_branch" "targetname" "b2" "InitialValue" "1" }
            { "classname" "logic_branch_listener" "targetname" "l" "Branch01" "b1" "Branch02" "b2"
              "OnAllTrue" "c,InValue,yes,0,-1" "OnMixed" "c,InValue,MIXED,0,-1" }
            { "classname" "logic_case" "targetname" "c" "Case01" "yes" "Case02" "mixed" "OnCase01" "r,FireUser1,,0,-1" "OnDefault" "r,FireUser2,,0,-1" }
            { "classname" "logic_relay" "targetname" "r" }
            """);
        w.Input("l", "Test");          // b1 false, b2 true → OnMixed → case 2 (case-insensitive) → no default
        w.Input("b1", "SetValue", "1", delay: 1); // change posts _OnLogicBranchChanged → OnAllTrue → case 1 → OnUser1
        w.Input("c", "InValue", "other", delay: 2);
        w.RunUntil(3);
        Assert.Single(Outputs(w, "l", "OnMixed"));
        Assert.Equal(1.0, Outputs(w, "l", "OnAllTrue").Single().Time, 6);
        Assert.Single(Outputs(w, "c", "OnCase02"));
        Assert.Single(Outputs(w, "r", "OnUser1"));
        Assert.Single(Outputs(w, "r", "OnUser2"));
    }

    [Fact]
    public void TriggerRefiresWhileOccupiedAndDisableEndsTouches()
    {
        var w = World("""
            { "classname" "trigger_multiple" "targetname" "t" "spawnflags" "1" "wait" "1" "OnTrigger" "n,Add,1,0,-1" "OnEndTouchAll" "n,SetValue,100,0,-1" }
            { "classname" "trigger_once" "targetname" "o" "spawnflags" "1" "OnTrigger" "n,Add,10,0,-1" }
            { "classname" "math_counter" "targetname" "n" }
            """);
        w.StartTouch("t");
        w.StartTouch("o");
        w.RunUntil(2.5);   // fires at 0, 1, 2
        Assert.Equal(13, ((MathCounterLogic)w.Find("n")!.Logic!).Value);
        w.Input("t", "Disable");
        w.RunUntil(5);
        Assert.Equal(100, ((MathCounterLogic)w.Find("n")!.Logic!).Value);
        Assert.Single(Outputs(w, "t", "OnEndTouchAll"));
        Assert.True(w.Entities.Single(e => e.Name == "o").Removed); // trigger_once removed itself 0.1 s after firing
        w.Input("t", "Enable");      // the player is still inside: touch starts again
        w.RunUntil(5.5);
        Assert.Equal(101, ((MathCounterLogic)w.Find("n")!.Logic!).Value);
    }

    [Fact]
    public void AddOutputKillAndTemplateNameFixup()
    {
        var w = World("""
            { "classname" "logic_relay" "targetname" "a" }
            { "classname" "point_template" "targetname" "tpl" "Template01" "tmp_relay" "Template02" "tmp_counter" "OnEntitySpawned" "a,FireUser1,,0,-1" }
            { "classname" "logic_relay" "targetname" "tmp_relay" "OnTrigger" "tmp_counter,Add,1,0,-1" }
            { "classname" "math_counter" "targetname" "tmp_counter" }
            """);
        Assert.True(w.Entities.Single(e => e.Name == "tmp_relay").Removed); // templates leave the world at spawn
        w.Input("a", "AddOutput", "OnTrigger tpl:ForceSpawn::0:-1");
        w.Input("a", "Trigger", delay: 0.1);
        w.Input("tmp_relay", "Trigger", delay: 0.2); // nobody in the template asks for it, so it keeps its name (HL2's Barney)
        w.RunUntil(1);
        Assert.Equal(1, w.Logic<MathCounterLogic>("tmp_counter&0001")!.Value); // the copy's output was fixed up to the copy's counter
        Assert.Single(Outputs(w, "a", "OnUser1"));
        w.Input("a", "Kill");
        w.Input("a", "Trigger", delay: 0.1);
        w.RunUntil(2);
        Assert.Single(Outputs(w, "a", "OnTrigger"));
    }

    [Fact]
    public void PropDoorFiresOnOpenTwiceForTheInput()
    {
        var w = World("""
            { "classname" "prop_door_rotating" "targetname" "d" "distance" "90" "speed" "90" "returndelay" "2" }
            """);
        w.Input("d", "Open");
        w.RunUntil(10);
        Assert.Equal(2, Outputs(w, "d", "OnOpen").Count()); // CBasePropDoor::InputOpen and DoorOpen both fire it
        Assert.Equal(1.0, Outputs(w, "d", "OnFullyOpen").Single().Time, 4);
        Assert.Equal(4.1, Outputs(w, "d", "OnFullyClosed").Single().Time, 4); // returndelay + 0.1, then 1 s back
    }

    [Fact]
    public void TrackTrainPassesPathNodes()
    {
        var w = World("""
            { "classname" "func_tracktrain" "targetname" "train" "target" "p1" "startspeed" "50" "spawnflags" "2" }
            { "classname" "path_track" "targetname" "p1" "origin" "0 0 0" "target" "p2" }
            { "classname" "path_track" "targetname" "p2" "origin" "100 0 0" "target" "p3" "speed" "25" "OnPass" "r,Trigger,,0,-1" }
            { "classname" "path_track" "targetname" "p3" "origin" "100 50 0" }
            { "classname" "logic_relay" "targetname" "r" }
            """);
        w.Input("train", "StartForward");
        w.RunUntil(10);
        Assert.Equal(2.0, Outputs(w, "p2", "OnPass").Single().Time, 4);   // 100 units at 50
        Assert.Equal(4.0, Outputs(w, "p3", "OnPass").Single().Time, 4);   // 50 units at p2's speed 25, then the path ends
        Assert.Equal(0, ((TrackTrainLogic)w.Find("train")!.Logic!).Speed);
    }

    [Fact]
    public void TrainsPassTheirFirstNodeWhenTheMapLoads()
    {
        // HL2's intro train (d1_trainstation_01): the first node's once-only "stop" must be spent before the last car drives over it.
        var w = World("""
            { "classname" "func_tracktrain" "targetname" "front" "target" "p1" "startspeed" "100" }
            { "classname" "func_tracktrain" "targetname" "back" "target" "p0" "startspeed" "100" }
            { "classname" "path_track" "targetname" "p0" "origin" "0 0 0" "target" "p1" }
            { "classname" "path_track" "targetname" "p1" "origin" "100 0 0" "target" "p2" "speed" "10" "OnPass" "front,SetSpeed,0,0,1" "OnPass" "back,SetSpeed,0,0,1" }
            { "classname" "path_track" "targetname" "p2" "origin" "200 0 0" "target" "p3" "speed" "10" "spawnflags" "8" }
            { "classname" "path_track" "targetname" "p3" "origin" "400 0 0" }
            """);
        w.RunUntil(1);
        w.Input("front", "StartForward");
        w.Input("back", "StartForward");
        w.RunUntil(3.5);
        // Without flag 2 p1's speed is ignored. "Disable train" (8) doesn't stop it: it takes the controls from players, and from there on node speeds count.
        Assert.Equal(215, ((TrackTrainLogic)w.Find("front")!.Logic!).Position!.Value.X, 1f);
        Assert.Equal(205, ((TrackTrainLogic)w.Find("back")!.Logic!).Position!.Value.X, 1f);
    }

    [Fact]
    public void EveryTaskClassHasDescribedPorts()
    {
        string[] classes =
        [
            "logic_relay", "logic_branch", "logic_branch_listener", "logic_case", "logic_compare", "logic_timer", "logic_auto", "math_counter",
            "trigger_once", "trigger_multiple", "trigger_hurt", "trigger_push", "trigger_teleport", "trigger_look", "trigger_changelevel", "trigger_transition",
            "func_door", "func_door_rotating", "func_button", "func_movelinear", "func_rotating", "func_tracktrain", "path_track", "func_brush", "func_areaportal",
            "prop_dynamic", "prop_physics", "prop_door_rotating", "ambient_generic", "env_fade", "env_shake", "env_sprite", "env_soundscape",
            "env_fog_controller", "env_tonemap_controller", "info_player_start", "info_landmark", "info_target", "point_template",
        ];
        foreach (var c in classes)
        {
            var reg = Packs.Find(c);
            Assert.True(reg is not null, c);
            var h = reg!.Handler;
            Assert.True(h.Schema is not null, c);
            // Classes with I/O describe what they do; the passive ones (info_*, trigger_transition) have a feature instead.
            var own = h.Inputs.Concat(h.Outputs).Where(p => !BasePack.CommonInputs.Any(ci => ci.Name == p.Name) && !p.Name.StartsWith("OnUser")).ToList();
            var simulated = h.GetType().GetMethod(nameof(EntityHandler.CreateLogic))!.DeclaringType != typeof(EntityHandler);
            if (simulated) Assert.True(own.Any(p => p.Description is { Length: > 0 }), c);
        }
        Assert.Equal(["OnTrigger"], Packs.Find("logic_relay")!.Handler.Inputs.Single(p => p.Name == "Trigger").Fires);
    }

    // --- real maps -----------------------------------------------------------------------------------------------------------

    /// <summary>
    /// INFRA infra_c8_m6_business, the "greenwar" office alarm: a motion sensor trigger enables a 3 s logic_timer whose OnTimer triggers the
    /// relay that opens the security doors; the disarm relay disables the timer and closes the doors 2 s later.
    /// </summary>
    [Fact]
    public void InfraAlarmRelayTimerDoorChain()
    {
        if (Mount("infra", "infra") is not var (_, fs)) return;
        using var _fs = fs;
        const string map = "maps/infra_c8_m6_business.bsp";
        var models = BspModels.Load(fs, map)!;
        var w = new LogicWorld(EntityLump.Load(fs, map)!, Packs, new LogicOptions { BrushBounds = i => i < models.Count ? (models[i].Mins, models[i].Maxs) : null });
        w.RunUntil(1);

        // func_door *47 moves along movedir 90 0 0 (down) at 128 u/s; travel = |dir · (size - 2)| - lip 0.
        var doorEntity = w.Find("greenwar_alarm_securitydoor_1")!;
        var size = models[ModelRef.Parse(doorEntity.Get("model"))!.BrushIndex].Size;
        var travel = (size.Z - 2) / 128.0;
        var door = (DoorLogic)doorEntity.Logic!;
        Assert.Equal(size.Z - 2, door.Distance, 3);

        w.StartTouch("greenwar_motionsensor_t");
        w.RunUntil(8);
        Assert.Equal(4.0, Outputs(w, "greenwar_alarm_timer", "OnTimer").First().Time, 4);       // enabled at 1, RefireTime 3
        Assert.Equal(4.0, Outputs(w, "greenwar_#triggered", "OnTrigger").First().Time, 4);
        Assert.Equal(4.0, Outputs(w, "greenwar_alarm_securitydoor_1", "OnOpen").Single().Time, 4);
        Assert.Equal(4.0 + travel, Outputs(w, "greenwar_alarm_securitydoor_1", "OnFullyOpen").Single().Time, 3);
        Assert.Equal(4.35, Outputs(w, "greenwar_alarm_securitydoor_2", "OnOpen").Single().Time, 4); // the relay's 0.35 s delay
        Assert.Equal(ToggleState.AtTop, door.Toggle);                                             // wait -1: stays open
        Assert.True(((ToggleBrushLogic)w.Find("greenwar_alarm_securitydoor_1_brush")!.Logic!).On);
        Assert.Equal(7.0, Outputs(w, "greenwar_alarm_timer", "OnTimer").ElementAt(1).Time, 4);  // still inside: fires again

        w.Input("greenwar_disarmr", "Trigger");
        w.RunUntil(20);
        Assert.Equal(2, Outputs(w, "greenwar_alarm_timer", "OnTimer").Count());                    // disabled at 8
        Assert.False(((LogicTimerLogic)w.Find("greenwar_alarm_timer")!.Logic!).Enabled);
        Assert.Single(Outputs(w, "greenwar_motionsensor_t", "OnEndTouchAll"));                    // Disable ended the player's touch
        Assert.Equal(10.0, Outputs(w, "greenwar_alarm_securitydoor_1", "OnClose").Single().Time, 4);
        var closed = Outputs(w, "greenwar_alarm_securitydoor_1", "OnFullyClosed").Single().Time;
        Assert.Equal(10.0 + travel, closed, 3);
        Assert.Equal(closed, Inputs(w, "greenwar_alarm_securitydoor_1_brush", "Disable").Single().Time, 6);
        Assert.False(((ToggleBrushLogic)w.Find("greenwar_alarm_securitydoor_1_brush")!.Logic!).On);
        Assert.False(((LogicRelayLogic)w.Find("greenwar_#triggered")!.Logic!).Enabled);
        Assert.Equal(ToggleState.AtBottom, door.Toggle);
    }

    /// <summary>
    /// INFRA infra_c10_m3_roof, the helicopter take-off: a relay enables a 0.1 s timer that adds 0.5 to a math_counter, whose OutValue sets
    /// the speed of the func_movelinear lifting the helicopter, so it accelerates until it is fully open after 750 units.
    /// </summary>
    [Fact]
    public void InfraHelicopterRelayTimerCounterMover()
    {
        if (Mount("infra", "infra") is not var (_, fs)) return;
        using var _fs = fs;
        var w = new LogicWorld(EntityLump.Load(fs, "maps/infra_c10_m3_roof.bsp")!, Packs);
        w.RunUntil(1);
        w.Input("helicopter_leave_relay", "Trigger");
        w.RunUntil(60);

        // Independent integration: speed 1 from t=1, then 1 + 0.5k (counter clamps at 100) after the k-th tick at 1 + 0.1k.
        double pos = 0, speed = 1, t = 1, dt = 0.1f, expected = double.NaN;
        for (var k = 1; k < 10000 && double.IsNaN(expected); k++)
        {
            if (pos + speed * dt >= 750) expected = t + (750 - pos) / speed;
            pos += speed * dt;
            t += dt;
            speed = Math.Min(1 + 0.5 * k, 100);
        }
        var open = Outputs(w, "heli_move_1", "OnFullyOpen").Single().Time;
        Assert.Equal(expected, open, 2);
        Assert.Equal(750, ((MoveLinearLogic)w.Find("heli_move_1")!.Logic!).Position, 3);
        Assert.True(w.Entities.Single(e => e.Name == "helicopter_leave_relay").Removed); // spawnflags 1: removed on fire
        Assert.Contains(w.Trace, x => x.Kind == TraceKind.Input && x.Entity.Contains("'kiihdytystimer'") && x.Name == "Disable" && Math.Abs(x.Time - open) < 1e-6);
        Assert.Equal(100, w.Logic<MathCounterLogic>("copter_counters_s")!.Value);
    }

    [Fact]
    public void ReadsBrushModelBounds()
    {
        if (Mount("infra", "infra") is var (_, fs))
            using (fs)
            {
                var models = BspModels.Load(fs, "maps/infra_c8_m6_business.bsp")!;
                Assert.True(models.Count > 121);
                Assert.All(models, m => Assert.True(m.Maxs.X >= m.Mins.X && m.Maxs.Z >= m.Mins.Z));
            }
        if (Mount("Half-Life 2", "hl2") is var (_, hl2))
            using (hl2)
            {
                var lump = EntityLump.Load(hl2, "maps/d1_trainstation_01.bsp")!;
                var models = BspModels.Load(hl2, "maps/d1_trainstation_01.bsp")!;
                var maxRef = lump.Entities.Select(e => ModelRef.Parse(e.Get("model"))).Where(m => m?.Kind == ModelKind.Brush).Max(m => m!.BrushIndex);
                Assert.True(models.Count > maxRef); // every brush entity's *N exists
            }
    }

    /// <summary>With Base loaded, the unhandled report of every map lists only game-specific classes (halflife2/portal2/INFRA FGD layers and HL2 items).</summary>
    // SDK 2013 SP now ships only bin/portal.fgd (its halflife2.fgd include is gone); MP's base + halflife2 chain gives the same counts.
    [Theory]
    [InlineData("infra/infra", "infra/bin/INFRA.fgd", 160, 128)] // logic_coop_manager since 2026-12-31; 161 names, prop_scalable counts as prop_dynamic
    [InlineData("Half-Life 2/hl2", "Source SDK Base 2013 Multiplayer/bin/halflife2.fgd", 324, 172)]
    [InlineData("Half-Life 2/ep2", "Source SDK Base 2013 Multiplayer/bin/halflife2.fgd", 375, 197)]
    [InlineData("Source SDK Base 2013 Singleplayer/ep2", "Source SDK Base 2013 Multiplayer/bin/halflife2.fgd", 321, 174)]
    [InlineData("Source SDK Base 2013 Singleplayer/episodic", "Source SDK Base 2013 Multiplayer/bin/halflife2.fgd", 271, 156)]
    [InlineData("Source SDK Base 2013 Singleplayer/sourcetest", "Source SDK Base 2013 Multiplayer/bin/halflife2.fgd", 121, 76)]
    public void UnhandledReportShrinksToGameClasses(string game, string fgdPath, int classes, int handled)
    {
        if (Mount(game.Split('/')) is not var (info, fs) || !File.Exists(Path.Combine(Common, fgdPath))) return;
        using var _fs = fs;
        var fgd = FgdSchema.Load(Path.Combine(Common, fgdPath));
        var packs = PackSet.ForGame([new BasePack()], info);
        var reports = new List<ClassReport>();
        foreach (var m in fs.Enumerate("maps", "bsp"))
            try { reports.Add(MapConverter.Convert(EntityLump.Load(fs, m)!, packs, fgd, m).Report); }
            catch (InvalidDataException) { } // shipped broken maps (HL2's 0-byte d2_coast_02, ep1 demo stubs), as in CLI `packs --scan`
        var report = ClassReport.Merge(reports);
        Assert.Equal(classes, report.Classes.Count);
        Assert.Equal(handled, report.Handled.Count());
        Assert.DoesNotContain(report.Unhandled, c => c.Layer == "base.fgd");
        Assert.All(report.Unhandled.Where(c => c.Layer is null), c => Assert.StartsWith("item_", c.ClassName));
        Assert.All(report.Handled, c => Assert.Equal("base", c.HandledBy));
        Assert.DoesNotContain(report.Diagnostics, d => d.Contains("threw"));
    }

    [Fact]
    public void ConvertsFeaturesWithFgdDefaults()
    {
        var conv = MapConverter.Convert(EntityLump.Parse("""
            { "classname" "func_door" "targetname" "d" "model" "*3" "speed" "50" }
            { "classname" "info_ladder" "mins.x" "0" }
            """), Packs);
        var feature = conv.Entities[0].Features.Single();
        Assert.Equal("door", feature.Name);
        Assert.Equal("50", feature.Properties["speed"]);
        Assert.Equal("4", feature.Properties["wait"]); // FGD default when the map omits it
        Assert.Equal("base", conv.Entities[1].HandledBy);
        Assert.Contains(conv.Entities[0].DeclaredInputs, p => p.Name == "Open" && p.Description is not null);
    }
}
