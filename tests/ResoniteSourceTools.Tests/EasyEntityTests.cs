using System.Numerics;
using SourceEntities;
using SourcePack.Base;
using SourcePack.HalfLife2;
using SourcePacks;
using SourcePacks.Logic;

/// <summary>The easy ones of the engine's entity list (docs/entity-list.md).</summary>
public class EasyEntityTests
{
    static readonly PackSet Packs = PackSet.Create([new BasePack(), new HalfLife2Pack()]);

    static LogicWorld World(string map, LogicOptions? options = null)
    {
        var w = new LogicWorld(EntityLump.Parse(map), Packs, options);
        w.Start();
        return w;
    }

    static string E(string cls, string name, params string[] more) =>
        $"{{\n\"classname\" \"{cls}\"\n\"targetname\" \"{name}\"\n" + string.Concat(more.Chunk(2).Select(p => $"\"{p[0]}\" \"{p[1]}\"\n")) + "}\n";

    static List<string> Fired(LogicWorld w, string of) => [.. w.Trace.Where(t => t.Kind == TraceKind.Output && t.Entity.Contains($"'{of}'")).Select(t => t.Name)];

    [Theory, InlineData("Shatter", "0.5 0.5 1000"), InlineData("Break", ""), InlineData("SetHealth", "0")]
    public void GlassBreaks(string input, string with)
    {
        var w = World(E("func_breakable_surf", "glass", "health", "5", "OnBreak", "lift,StartForward,,0,-1") + E("logic_relay", "lift"));
        w.Input("glass", input, with);
        w.RunFor(0.5);
        Assert.Contains("OnBreak", Fired(w, "glass"));
        Assert.Null(w.Find("glass"));
        Assert.Contains(w.Sounds, s => s.Sound == "Glass.Break");
    }

    [Fact]
    public void TheLastConnectionGoesFirst()
    {
        // CBaseEntityOutput::AddEventAction. Maps count on it: this is how bm_c1a1a puts its camera on a falling head.
        var w = World(E("logic_relay", "start", "OnTrigger", "c,SetValueTest,1,0,-1", "OnTrigger", "c,SetValueTest,0,0,-1", "OnTrigger", "c,SetValueTest,1,0.1,-1") + E("logic_branch", "c", "OnTrue", "x,Kill,,0,-1", "OnFalse", "x,Kill,,0,-1"));
        w.Input("start", "Trigger");
        w.RunFor(0.05);
        Assert.Equal(["OnFalse", "OnTrue"], Fired(w, "c"));
    }

    [Fact]
    public void TankTrainsRunOnTracks()
    {
        var w = World(E("func_tanktrain", "lift", "target", "a", "startspeed", "350", "speed", "0", "origin", "0 0 100", "spawnflags", "530")
            + E("path_track", "a", "target", "b", "origin", "0 0 100") + E("path_track", "b", "origin", "0 0 -600", "OnPass", "done,Trigger,,0,-1") + E("logic_relay", "done", "OnTrigger", "x,Kill,,0,-1"));
        w.Input("lift", "StartForward");
        w.RunFor(4);
        Assert.Contains("OnTrigger", Fired(w, "done"));
    }

    /// <summary>Owner, 2027-01-01: "these boxes in bm_c1a1d NEED to explode and destroy the catwalk". Their health and their explosion are only in the model.</summary>
    [Fact]
    public void PropsBreakByTheirModelsHealthAndExplode()
    {
        var w = World(E("prop_physics", "crate", BreakingProp.HealthKey, "40", BreakingProp.DamageKey, "120", BreakingProp.RadiusKey, "256", "OnBreak", "floor,Kill,,0,-1") + E("prop_physics", "box", BreakingProp.HealthKey, "40") + E("func_brush", "floor"));
        w.Input("crate", "RemoveHealth", "39");
        w.Input("box", "RemoveHealth", "40");
        w.RunFor(0.1);
        Assert.NotNull(w.Find("floor"));
        Assert.Null(w.Find("box"));
        Assert.Empty(w.Particles); // that one only breaks
        w.Input("crate", "RemoveHealth", "1");
        w.RunFor(0.1);
        Assert.Null(w.Find("crate"));
        Assert.Null(w.Find("floor"));
        Assert.Equal("env_explosion 42 0", Assert.Single(w.Particles).Effect);
        Assert.Equal(BreakingProp.Sound, Assert.Single(w.Sounds).Sound);
    }

    /// <summary>From Black Mesa's own files: what the crate says itself, and what another prop has from propdata.txt.</summary>
    [Fact]
    public void ModelsSayHowPropsBreak()
    {
        var games = Environment.GetEnvironmentVariable("SOURCE_GAMES_DIR") ?? (OperatingSystem.IsWindows() ? @"E:\SteamLibrary\steamapps\common" : "/mnt/steamdrive/SteamLibrary/steamapps/common");
        var info = Path.Combine(games, "Black Mesa", "bms", "gameinfo.txt");
        if (!File.Exists(info)) return;
        var game = SourceFs.GameInfo.Load(info);
        using var fs = SourceFs.SearchPathResolver.Mount(game, Path.Combine(games, "Black Mesa"), SourceFs.GameProfiles.Resolve(game, null, null), SourceFs.MountOptions.Default);
        string[] crate = ["classname", "prop_physics", "model", "models/props_junk/wood_crate01_explosive.mdl"], plain = ["classname", "prop_physics", "model", "models/props_junk/wood_crate001a.mdl"];
        var filled = SourceImport.MapProps.Fill([crate, plain, [.. crate.Select(x => x == "prop_physics" ? "prop_physics_override" : x)]], fs);
        Assert.Equal([BreakingProp.HealthKey, "40", BreakingProp.DamageKey, "120", BreakingProp.RadiusKey, "256"], filled[0][4..10]);
        Assert.Contains(BreakingProp.ClubKey, filled[0]);
        Assert.Contains(BreakingProp.SoundKey, filled[0]);
        Assert.Equal(BreakingProp.HealthKey, filled[1][4]);
        Assert.DoesNotContain(BreakingProp.DamageKey, filled[1]);
        Assert.Equal(4, filled[2].Length);
    }

    /// <summary>sk_plr_dmg_crowbar is 10; wood takes twice that from clubs, brushes one and a half times.</summary>
    [Fact]
    public void CrowbarsDamageAsInTheGame()
    {
        var w = World(E("prop_physics", "board", BreakingProp.HealthKey, "50", BreakingProp.ClubKey, "2.0", BreakingProp.SoundKey, "Wood.Break")
            + E("func_breakable", "planks", "health", "20", "material", "1") + E("func_breakable", "only triggers", "health", "1", "spawnflags", "1")
            + E("func_breakable", "blasts", "health", "1", "damagefilter", "blast") + E("filter_damage_type", "blast", "damagetype", "64")
            + E("func_breakable", "strong", "health", "20", "minhealthdmg", "12")
            + E("prop_physics", "nailed", "forcetoenablemotion", "2500", "OnMotionEnabled", "free,Kill,,0,-1") + E("info_target", "free")
            + E("prop_physics", "nailed harder", "forcetoenablemotion", "5000"));
        int Hits(string name)
        {
            for (var n = 1; n < 10; n++)
            {
                if (w.Find(name) is { } e) Damage.Deal(w, e, 10, Damage.Club, w.Player, 3000);
                w.RunFor(0.3);
                if (w.Find(name) is null) return n;
            }
            return 0;
        }
        Assert.Equal((3, 2, 0, 0, 0), (Hits("board"), Hits("planks"), Hits("only triggers"), Hits("blasts"), Hits("strong")));
        Assert.Contains(w.Sounds, s => s.Sound == "Wood.Break");
        Assert.Contains(w.Sounds, s => s.Sound == "Breakable.Crate");
        Assert.Equal(0, Hits("nailed"));
        Assert.True(((PhysicsPropLogic)w.Find("nailed")!.Logic!).MotionEnabled);
        Assert.Null(w.Find("free"));
        Assert.Equal(0, Hits("nailed harder"));
        Assert.False(((PhysicsPropLogic)w.Find("nailed harder")!.Logic!).MotionEnabled);
    }

    [Fact]
    public void PropsTakeHealthInputs()
    {
        var w = World(E("prop_physics", "crate", "health", "10") + E("prop_physics", "unknown") + E("prop_dynamic", "pane", "health", "5"));
        w.Input("crate", "RemoveHealth", "4");
        w.Input("unknown", "RemoveHealth", "400");
        w.Input("pane", "SetHealth", "1");
        w.RunFor(0.2);
        Assert.NotNull(w.Find("crate"));
        Assert.NotNull(w.Find("unknown"));
        Assert.NotNull(w.Find("pane"));
        w.Input("crate", "RemoveHealth", "6");
        w.Input("pane", "RemoveHealth", "1");
        w.RunFor(0.2);
        Assert.Null(w.Find("crate"));
        Assert.Null(w.Find("pane"));
        Assert.DoesNotContain(w.Trace, t => t.Kind == TraceKind.Unhandled);
    }

    [Fact]
    public void NumbersAreCompared()
    {
        var w = World(E("logic_multicompare", "same", "OnEqual", "x,Kill,,0,-1") + E("math_counter", "a", "max", "9", "OutValue", "same,InputValue,,0,-1") + E("math_counter", "b", "max", "9", "OutValue", "same,InputValue,,0,-1"));
        w.Input("a", "SetValue", "3");
        w.Input("b", "SetValue", "4");
        w.RunFor(0.2);
        Assert.Equal("OnNotEqual", Fired(w, "same").Last());
        w.Input("b", "SetValue", "3");
        w.RunFor(0.2);
        Assert.Equal("OnEqual", Fired(w, "same").Last());
    }

    [Fact]
    public void SensorsWatch()
    {
        var at = new Dictionary<string, Vector3> { ["it"] = new(100, 0, 0), ["goal"] = new(200, 0, 0), ["far"] = default, ["angle"] = default, ["line"] = default };
        var facing = new Vector3(0, 90, 0);
        var w = World(E("info_target", "it") + E("info_target", "goal") + E("point_proximity_sensor", "far", "target", "it") + E("logic_lineto", "line", "source", "it", "target", "goal")
            + E("point_anglesensor", "angle", "target", "it", "lookatname", "goal", "tolerance", "10", "duration", "0.5"),
            new() { Place = e => at[e.Name!], Facing = e => e.Name == "it" ? facing : default });
        w.RunFor(1);
        Assert.Contains(w.Trace, t => t.Name == "Distance" && t.Detail.Contains("100"));
        Assert.Contains(w.Trace, t => t.Name == "Line" && t.Detail.Contains("100 0 0"));
        Assert.DoesNotContain("OnFacingLookat", Fired(w, "angle"));
        facing = default;
        w.RunFor(0.4);
        Assert.DoesNotContain("OnFacingLookat", Fired(w, "angle"));
        w.RunFor(1);
        Assert.Single(Fired(w, "angle"), "OnFacingLookat");
    }

    [Fact]
    public void BrushTriggersLeaveSomeOut()
    {
        var w = World(E("trigger_brush", "all") + E("trigger_brush", "nobody", "InputFilter", "1") + E("trigger_proximity", "near", "spawnflags", "1", "measuretarget", "goal", "radius", "200") + E("info_target", "goal"),
            new() { Place = e => e.Name == "goal" ? new(50, 0, 0) : default });
        foreach (var n in new[] { "all", "nobody", "near" }) w.StartTouch(n, w.Player);
        w.RunFor(0.2);
        Assert.Equal(["OnStartTouch"], Fired(w, "all").Where(o => o == "OnStartTouch"));
        Assert.Empty(Fired(w, "nobody"));
        Assert.Contains(w.Trace, t => t.Name == "NearestEntityDistance" && t.Detail.Contains("0.25"));
    }

    [Fact]
    public void ScenesBeforeTheOneThatStartsAreGone()
    {
        SceneCue[] cues = [new("", "firetrigger", 1, 1, "1", "", false, 0), new("", "interrupt", 2, 4, "", "", false, 0), new("", "firetrigger", 5, 5, "2", "", false, 0)];
        var w = World(E("logic_choreographed_scene", "a", "SceneFile", "a") + E("scripted_scene", "b", "SceneFile", "b") + E("logic_choreographed_scene", "c", "SceneFile", "c")
            + E("logic_scene_list_manager", "list", "scene0", "a", "scene1", "b", "scene2", "c"), new() { Scene = _ => cues });
        w.Input("b", "Start");
        w.RunFor(0.5);
        Assert.Null(w.Find("a"));
        Assert.NotNull(w.Find("c"));
        w.Input("b", "CancelAtNextInterrupt");
        w.RunFor(1);
        Assert.DoesNotContain("OnCanceled", Fired(w, "b"));
        w.RunFor(5);
        Assert.Contains("OnCanceled", Fired(w, "b"));
        Assert.DoesNotContain("OnTrigger2", Fired(w, "b"));
        w.Input("list", "Shutdown");
        w.RunFor(0.1);
        Assert.Null(w.Find("c"));
    }

    [Fact]
    public void WhatHasNothingToDoSaysNothing()
    {
        string[] silent = ["logic_autosave", "trigger_autosave", "point_clientcommand", "point_servercommand", "func_occluder", "water_lod_control", "shadow_control", "player_weaponstrip", "game_end", "trigger_cdaudio"];
        var w = World(string.Concat(silent.Select(c => E(c, c))) + E("info_null", "gone"));
        foreach (var c in silent) w.Input(c, "Command", "quit");
        w.RunFor(0.1);
        Assert.DoesNotContain(w.Trace, t => t.Kind == TraceKind.Unhandled);
        Assert.Null(w.Find("gone"));
    }
}
