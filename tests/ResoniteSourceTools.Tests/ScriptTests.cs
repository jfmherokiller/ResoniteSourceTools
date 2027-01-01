using System.Numerics;
using SourceEntities;
using SourceFs;
using SourceImport;
using SourcePack.Base;
using SourcePacks;
using SourcePacks.Logic;
using SourcePacks.Script;

/// <summary>VScript: the language, what the engine offers to it, and scripts that do something to a map. All scripts here are made up.</summary>
public class ScriptTests
{
    static object? Run(string text)
    {
        var vm = new Squirrel();
        return vm.Run(text, "test", vm.Root);
    }

    [Theory]
    [InlineData("return 7 / 2", 3)]
    [InlineData("return 7 / 2.0", 3.5f)]
    [InlineData("return 1 + 2 * 3 - 4 % 3", 6)]
    [InlineData("return 0x10 | 1 << 1", 18)]
    [InlineData("return -7 % 3", -1)]
    [InlineData("return 2147483647 + 1", int.MinValue)]
    [InlineData("return \"a\" + 1 + 2.5", "a12.5")]
    [InlineData("return 10.0 + \"\"", "10")]
    [InlineData("return 1 == 1.0 && !0 && !0.0 && !null && \"\" ? \"yes\" : \"no\"", "yes")]
    [InlineData("return null || 5", 5)]
    [InlineData("return 1.5 <=> 2", -1)]
    [InlineData("return 'A'", 65)]
    [InlineData("return format(\"%02d:%05.2f %s %x|%-4d|%4d\", 7, 3.14159, \"x\", 255, 5, -5)", "07:03.14 x ff|5   |  -5")]
    [InlineData("local a = 1; a++; ++a; a += 4; a -= 1; return a--", 6)]
    [InlineData("local t = { a = 1 b = 2, [\"c d\"] = 3, \"e\": 4 }; t.f <- 5; t[\"a\"] = 10; return t.a + t.b + t[\"c d\"] + t.e + t.f", 24)]
    [InlineData("local a = [1, 2\n3]; a.push(4); a.remove(0); return a.len() * 100 + a.top() * 10 + a[0]", 342)]
    [InlineData("local s = 0; for (local i = 0; i < 10; i++) { if (i == 3) continue; if (i > 5) break; s += i } return s", 12)]
    [InlineData("local s = \"\"; foreach (i, v in [5, 6]) s += i + \":\" + v + \" \"; return s", "0:5 1:6 ")]
    [InlineData("local n = 5, f = 1; while (n > 1) f *= n--; return f", 120)]
    [InlineData("local n = 0; do n++ while (n < 3) return n", 3)]
    [InlineData("switch (2) { case 1: return \"a\"; case 2: local x = 1; case 3: return \"c\"; default: return \"d\" }", "c")]
    [InlineData("switch (9) { case 1: return \"a\" default: return \"d\" }", "d")]
    [InlineData("function f(a, b = 10, ...) { return a + b + vargv.len() } return f(1) + f(1, 2, 3, 4)", 16)]
    [InlineData("local f = @(x) x * 2; return f(4)", 8)]
    [InlineData("local fact; fact = function(n) { return n < 2 ? 1 : n * fact(n - 1) }; return fact(6)", 720)]
    [InlineData("const K = 3; enum E { A, B = 7, C } return K + E.B + E.A", 10)]
    [InlineData("try { throw \"oh\" } catch (e) { return e }", "oh")]
    [InlineData("try { return nothing } catch (e) { return e }", "the index 'nothing' does not exist")]
    [InlineData("class A { x = 1; constructor(v) { x = v } function get() { return x } } class B extends A { constructor() { base.constructor(5) } function get() { return base.get() + 1 } } return B().get()", 6)]
    [InlineData("class V { v = 0; constructor(n) { v = n } function _add(o) { return V(v + o.v) } } return (V(2) + V(3)).v", 5)]
    [InlineData("x <- 5; function g() { ::x = 6; return x } return g() + (\"x\" in this ? 1 : 0)", 7)]
    [InlineData("local t = { n = 1, function up() { n++; return this } }; return t.up().up().n", 3)]
    [InlineData("local d = { z = 9 }; local t = {}.setdelegate(d); return t.z", 9)]
    [InlineData("local a = [3, 1, 2]; a.sort(@(x, y) y <=> x); return a[0] * 100 + a[1] * 10 + a[2]", 321)]
    [InlineData("return \"Hello\".slice(1, 3) + \"abc\".find(\"c\") + \"12\".tointeger() + typeof 1.0 + typeof [] + typeof missing", "el212floatarraynull")]
    [InlineData("local a = clone [1]; a.append(2); delete this.q; return a.len()", null)]
    [InlineData("// a\n/* b\n */ # c\nreturn @\"raw\\\"", "raw\\")]
    [InlineData("local a = 1\n(function() { return 2 })()\nreturn a", 1)]
    public void The_language(string text, object? expected)
    {
        if (expected is null) { Assert.ThrowsAny<ScriptException>(() => Run(text)); return; }
        Assert.Equal(expected, Run(text));
    }

    [Theory]
    [InlineData("while (true) {}")]
    [InlineData("for (;;) try { while (true) ; } catch (e) {}")]
    [InlineData("function f() { return f() } f()")]
    [InlineData("local a = []; while (true) a.extend(a.len() ? a : [1])")]
    [InlineData("local s = \"a\"; while (true) s += s")]
    public void Nothing_runs_away(string text) => Assert.ThrowsAny<ScriptException>(() => Run(text));

    [Theory]
    [InlineData("local = 3")]
    [InlineData("if (")]
    [InlineData("\"open")]
    [InlineData("{ { {")]
    [InlineData("}")]
    [InlineData("a.b.")]
    public void Nonsense_is_an_error_and_nothing_worse(string text) => Assert.ThrowsAny<ScriptException>(() => Run(text));

    [Fact]
    public void Brackets_within_brackets_dont_bring_the_program_down() => Assert.ThrowsAny<ScriptException>(() => Run(new string('(', 200_000)));

    // ---- in a map ----

    static LogicWorld World(string entities, Dictionary<string, string> scripts)
    {
        var w = new LogicWorld(EntityLump.Parse(entities), MapLogicData.PacksOf(["base"]), new LogicOptions { Script = scripts.GetValueOrDefault, MapName = "some_map" });
        w.Start();
        return w;
    }

    static int Value(LogicWorld w, string counter) => (int)((MathCounterLogic)w.Find(counter)!.Logic!).Value;

    const string Counter = """
        { "classname" "math_counter" "targetname" "count" "max" "1000" }
        """;

    [Fact]
    public void Scripts_belong_to_their_entity_and_maps_call_them()
    {
        var w = World($$"""
            { "classname" "logic_script" "targetname" "pump" "vscripts" "puzzles/pump" "thinkfunction" "Think" }
            { "classname" "logic_script" "targetname" "other" "vscripts" "puzzles/pump.nut" }
            {{Counter}}
            """, new()
        {
            ["puzzles/pump.nut"] = """
                DoIncludeScript("puzzles/shared", self.GetScriptScope())
                power <- 0.0
                function OnPostSpawn() { Say(1) }
                function adjust(by) { power += by; if (power > 0.99) EntFire("count", "Add", "100", 0.5) }
                function Think() { Say(1); return 1.0 }
                """,
            ["puzzles/shared.nut"] = "function Say(n) { EntFireByHandle(Entities.FindByName(null, \"count\"), \"Add\", n.tostring(), 0, self, self) }",
        });
        w.RunFor(0.05);
        Assert.Equal(2, Value(w, "count")); // both spawned
        for (var i = 0; i < 3; i++) w.Input("pump", "RunScriptCode", "adjust(0.5)");
        w.RunFor(1);
        Assert.Equal(203, Value(w, "count")); // the second and third time, and one thought
        w.RunFor(1);
        Assert.Equal(204, Value(w, "count"));
        w.Input("other", "RunScriptCode", "Say(''5'')");
        w.Input("other", "CallScriptFunction", "OnPostSpawn");
        w.RunFor(0.1);
        Assert.Equal(211, Value(w, "count")); // and another thought
        Assert.Empty(w.Scripts!.Notes);
    }

    [Fact]
    public void A_broken_or_missing_script_doesnt_stop_the_map()
    {
        var w = World($$"""
            { "classname" "logic_script" "targetname" "broken" "vscripts" "broken missing" }
            {{Counter}}
            """, new() { ["broken.nut"] = "function go() { self.Dance(); EntFire(\"count\", \"Add\", 1); local a = null; a.b(); EntFire(\"count\", \"Add\", 1) }" });
        w.Input("broken", "RunScriptCode", "go()");
        w.Input("broken", "RunScriptCode", "go()");
        w.Input("broken", "RunScriptCode", "gone()"); // may be in the missing one: no news
        w.RunFor(0.1);
        Assert.Equal(2, Value(w, "count"));
        var notes = w.Scripts!.Notes.ToList();
        Assert.Equal(3, notes.Count);
        Assert.Contains(notes, n => n.Contains("'missing.nut', which wasn't found"));
        Assert.Contains(notes, n => n.Contains("'Dance' of an entity"));
        Assert.Contains(notes, n => n.StartsWith("CHECK: script of") && n.Contains("line 1"));
    }

    [Fact]
    public void Engine_functions_nobody_knows_are_told_once()
    {
        var w = World("""{ "classname" "logic_script" "targetname" "a" "vscripts" "a" }""" + Counter, new() { ["a.nut"] = "if (FlyToTheMoon(3) == null) EntFire(\"count\", \"Add\", 1); FlyToTheMoon(4); SendToConsole(\"quit\")" });
        w.RunFor(0.1);
        Assert.Equal(1, Value(w, "count"));
        Assert.Equal(2, w.Scripts!.Notes.Count);
    }

    [Fact]
    public void Scripts_hear_outputs_and_can_keep_inputs_away()
    {
        var w = World($$"""
            { "classname" "logic_relay" "targetname" "relay" "vscripts" "relay" "OnTrigger" "count,Add,1,0,-1" }
            {{Counter}}
            """, new() { ["relay.nut"] = "open <- false\nself.ConnectOutput(\"OnTrigger\", \"Heard\")\nfunction Heard() { EntFire(\"count\", \"Add\", 10) }\nfunction InputTrigger() { return open }" });
        w.Input("relay", "Trigger");
        w.RunFor(0.1);
        Assert.Equal(0, Value(w, "count"));
        w.Input("relay", "RunScriptCode", "open = true");
        w.Input("relay", "Trigger");
        w.RunFor(0.1);
        Assert.Equal(11, Value(w, "count"));
    }

    /// <summary>Portal 2's voices: a script makes scenes, starts one, hears from the scene itself that it is over and starts the next.</summary>
    [Fact]
    public void A_script_plays_scenes_one_after_the_other()
    {
        SceneCue[] Said(string line) => [new("@voice", "speak", 0, 1, line, "", false, 0), new("", "end", 1, 1, "", "", false, 0)];
        var script = """
            lines <- []
            foreach (n in ["one", "two"]) lines.push(CreateSceneEntity("scenes/" + n + ".vcd"))
            at <- 0
            function Next()
            {
                if ("owninginstance" in getroottable() && owninginstance != self && owninginstance.GetCurrentScene() == null) EntFire("count", "Add", 1)
                if (at >= lines.len()) return
                local scene = lines[at++]
                scene.ValidateScriptScope()
                scene.GetScriptScope().Next <- Next.bindenv(this)
                scene.ConnectOutput("OnCompletion", "Next")
                EntFireByHandle(scene, "Start", "", 0, null, null)
            }
            function busy() { if (self.GetCurrentScene() != null) EntFire("count", "Add", 100) }
            """;
        var w = new LogicWorld(EntityLump.Parse("""{ "classname" "generic_actor" "targetname" "@voice" "vscripts" "voice" }""" + Counter), MapLogicData.PacksOf(["base", "hl2", "portal2"]),
            new LogicOptions { Script = n => n == "voice.nut" ? script : null, Scene = n => n.EndsWith("one.vcd") ? Said("first") : Said("second") });
        w.Start();
        w.Input("@voice", "RunScriptCode", "Next()");
        w.RunFor(0.5);
        w.Input("@voice", "RunScriptCode", "busy()");
        w.RunFor(3);
        w.Input("@voice", "RunScriptCode", "busy()");
        w.RunFor(0.1);
        Assert.Equal(["first", "second"], w.Sounds.Where(s => s.Action == SoundAction.Play).Select(s => s.Sound));
        Assert.Equal(102, Value(w, "count"));
        Assert.Empty(w.Scripts!.Notes);
    }

    [Fact]
    public void Scripts_and_what_they_include_come_from_the_game()
    {
        var folder = Directory.CreateTempSubdirectory("scripts").FullName;
        try
        {
            void Put(string name, string text) { var f = Path.Combine(folder, "scripts/vscripts", name); Directory.CreateDirectory(Path.GetDirectoryName(f)!); File.WriteAllText(f, text); }
            Put("a.nut", "DoIncludeScript( \"sub/b\", getroottable() )\nIncludeScript(\"../../secret\")\nself.EmitSound(\"Some.Sound\")");
            Put("sub/b.nut", "v <- CreateSceneEntity(\"scenes/x.vcd\"); if (GetMapName() == \"other\") CreateSceneEntity(\"scenes/\" + \"y.vcd\"); function later() { CreateSceneEntity( \"scenes/z.vcd\" ) }");
            File.WriteAllText(Path.Combine(folder, "secret.nut"), "1");
            using var fs = new MountedFileSystem();
            fs.Add(new LooseDirectoryProvider(folder), ["game"], "game");
            var lump = EntityLump.Parse("""
                { "classname" "logic_script" "vscripts" "a gone" }
                { "classname" "logic_relay" "OnTrigger" "x,RunScriptFile,late,0,-1" }
                """);
            var scripts = MapScripts.Read(lump, fs, null, out var missing);
            Assert.Equal(["a.nut", "sub/b.nut"], scripts.Keys.Order());
            Assert.Equal(["gone.nut", "late.nut"], missing.Order());
            Assert.Equal(["Some.Sound"], MapScripts.Sounds(scripts.Values));
            Assert.Equal(["scenes/x.vcd", "scenes/z.vcd"], MapScripts.Scenes(lump, MapLogicData.PacksOf(["base"]), fs, "this", null));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Fact]
    public void A_script_that_never_ends_thinks_only_once()
    {
        var w = World("""{ "classname" "logic_script" "vscripts" "a" "thinkfunction" "Think" }""" + Counter, new() { ["a.nut"] = "function Think() { EntFire(\"count\", \"Add\", 1); while (true) {} }" });
        w.RunFor(5);
        Assert.Equal(1, Value(w, "count"));
        Assert.Contains("stopped after", Assert.Single(w.Scripts!.Notes));
    }

    /// <summary>As INFRA's ending is chosen.</summary>
    [Fact]
    public void Scripts_make_global_states_and_read_them()
    {
        var w = World("""{ "classname" "logic_script" "targetname" "a" "vscripts" "a" }""" + Counter, new()
        {
            ["a.nut"] = """
                made <- 0
                function DispatchPrecache() { made = WasNewGame() && !WasTransition() && !WasLoadGame() ? 1 : 0 }
                function decide()
                {
                    local g = Entities.CreateByClassname("env_global")
                    EntFireByHandle(g, "addoutput", "globalstate good_end", 0, null, null)
                    EntFireByHandle(g, "TurnOn", "", 0, null, null)
                    EntFireByHandle(g, "Kill", "", 0.1, null, null)
                }
                function tell() { EntFire("count", "Add", made * 100 + 10 * GetGlobalState("good_end") + GetGlobalState("never_heard_of") + GetGlobalCounter("none")) }
                """,
        });
        w.Input("a", "RunScriptCode", "decide()");
        w.RunFor(1);
        Assert.True(w.Globals["good_end"]);
        w.Input("a", "RunScriptCode", "tell()");
        w.RunFor(0.1);
        Assert.Equal(109, Value(w, "count"));
        Assert.Empty(w.Scripts!.Notes);
    }

    /// <summary>As INFRA's generators are brought into step: the needle's speed is read, changed a little and set again.</summary>
    [Fact]
    public void A_needle_is_sped_up_step_by_step()
    {
        var data = new MapLogicData(["base"], [], new() { [1] = new([-1, -8, -8], [1, 8, 8], []) }, [])
        {
            Scripts = new()
            {
                ["needle.nut"] = """
                    function faster() { local v = self.GetAngularVelocity().x; if (v < 100) EntFire("needle", "SetSpeed", (v + 10) * 0.001) }
                    function wrap() { local z = self.GetAngles().z; if (z > 90) { self.SetAngles(0, 0, z - 90); EntFire("count", "Add", 1) } }
                    """,
            },
        };
        var lump = EntityLump.Parse("""{ "classname" "func_rotating" "targetname" "needle" "model" "*1" "spawnflags" "4" "maxspeed" "1000" "vscripts" "needle" "thinkfunction" "wrap" }""" + Counter);
        var map = new MapLogic(data with { Entities = [.. lump.Entities.Select(e => e.KeyValues.SelectMany(k => new[] { k.Key, k.Value }).ToArray())] });
        for (var i = 0; i < 20; i++) { map.World.Input("needle", "RunScriptCode", "faster()"); map.Step(new(0.1, [], [])); }
        Assert.Equal(100, ((RotatingLogic)map.World.Find("needle")!.Logic!).TargetSpeed, 0.01f);
        for (var i = 0; i < 40; i++) map.Step(new(0.1, [], []));
        Assert.InRange(Value(map.World, "count"), 5, 6);
        Assert.InRange(((RotatingLogic)map.World.Find("needle")!.Logic!).Angle, 0, 101);
    }

    /// <summary>As INFRA's raft is steered.</summary>
    [Fact]
    public void A_script_drives_something_loose()
    {
        var map = new MapLogic(PhysicsTests.MapWith("""{ "classname" "prop_physics" "targetname" "raft" "model" "models/box.mdl" "origin" "0 0 500" "vscripts" "raft" "thinkfunction" "Think" }""" + Counter) with
        {
            Scripts = new() { ["raft.nut"] = "function Think() { self.SetVelocity(Vector(0, -100, 0)); if (self.GetVelocity().y < -90) EntFire(\"count\", \"Add\", 1); return 0.05 }" },
        });
        map.Describe();
        float[]? last = null;
        for (var i = 0; i < 40; i++) foreach (var m in map.Step(new(0.05, [[0, 0, 0, 480]], [])).Moves) if (m.E == 1) last = m.T;
        Assert.NotNull(last);
        Assert.InRange(last![1], -230, -140);
        Assert.True(Value(map.World, "count") > 10);
    }

    [Fact]
    public void Vectors_count()
    {
        var vm = World("""{ "classname" "info_target" "targetname" "a" "origin" "1 2 3" "vscripts" "a" }""" + Counter, new()
        {
            ["a.nut"] = "local v = self.GetOrigin() + Vector(1, 0, 0) * 2; self.SetOrigin(v); if ((self.GetOrigin() - Vector(3, 2, 3)).Length() < 0.01) EntFire(\"count\", \"Add\", v.Dot(Vector(1, 1, 1)))",
        });
        vm.RunFor(0.1);
        Assert.Equal(8, Value(vm, "count"));
        Assert.Empty(vm.Scripts!.Notes);
    }

    [Fact]
    public void A_script_moves_things_where_the_host_shows_them()
    {
        var data = new MapLogicData(["base"], [], new() { [1] = new([-8, -8, -8], [8, 8, 8], []) }, [])
        {
            Map = "m",
            Scripts = new() { ["needle.nut"] = "function turn(a) { self.SetAngles(0, 0, self.GetAngles().z + a) }\nfunction go() { self.SetOrigin(Vector(5, 0, 0)) }" },
        };
        var lump = EntityLump.Parse("""
            { "classname" "prop_dynamic" "targetname" "needle" "model" "models/needle.mdl" "origin" "1 0 0" "angles" "0 0 0" "vscripts" "needle" }
            { "classname" "func_rotating" "targetname" "wheel" "model" "*1" "spawnflags" "4" "maxspeed" "90" "origin" "0 0 0" "vscripts" "needle" }
            { "classname" "prop_dynamic" "targetname" "rider" "model" "models/needle.mdl" "origin" "1 0 10" "parentname" "needle" }
            """);
        data = data with { Entities = [.. lump.Entities.Select(e => e.KeyValues.SelectMany(k => new[] { k.Key, k.Value }).ToArray())] };
        var map = new MapLogic(data);
        map.Describe();
        foreach (var who in new[] { "needle", "wheel" }) for (var i = 0; i < 3; i++) map.World.Input(who, "RunScriptCode", "turn(30)"); // adds up within one step
        var o = map.Step(new(0.1, [], []));
        foreach (var e in new[] { 0, 1 })
        {
            var q = Assert.Single(o.Moves, m => m.E == e).R;
            Assert.Equal(90, MathF.Acos(MathF.Abs(q[3])) * 2 * 180 / MathF.PI, 1f);
            Assert.True(MathF.Abs(q[0]) > 0.7f, "a roll");
        }
        map.World.Input("needle", "RunScriptCode", "go()");
        o = map.Step(new(0.1, [], []));
        Assert.Equal([4f, 0, 0], Assert.Single(o.Moves).T);
        // What rolls by itself goes on from where it was put.
        map.World.Input("wheel", "Start");
        o = map.Step(new(0.25, [], []));
        o = map.Step(new(0.25, [], []));
        Assert.Contains(o.Moves, m => m.E == 1);
    }

    [Theory]
    [InlineData(10, 20, 30)]
    [InlineData(-45, 170, -100)]
    [InlineData(90, 40, 0)]
    public void Angles_come_back(float p, float y, float r)
    {
        var q = MapLogic.Rotation(new(p, y, r));
        Assert.True(MathF.Abs(Quaternion.Dot(q, MapLogic.Rotation(MapLogic.ToAngles(q)))) > 0.9999f);
    }
}
