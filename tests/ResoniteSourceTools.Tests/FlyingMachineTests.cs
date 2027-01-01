using System.Numerics;
using SourceEntities;
using SourceImport;
using SourcePack.Base;
using SourcePack.HalfLife2;
using SourcePacks;
using SourcePacks.Logic;

/// <summary>Found by sending every input of the owner's 16 maps (2027-01-01: "keep going on the simple entities").</summary>
public class FlyingMachineTests
{
    static string E(string cls, string name, params string[] more) =>
        $"{{\n\"classname\" \"{cls}\"\n\"targetname\" \"{name}\"\n" + string.Concat(more.Chunk(2).Select(p => $"\"{p[0]}\" \"{p[1]}\"\n")) + "}\n";
    static LogicWorld World(string map, string pack = "hl2", LogicOptions? options = null) { var w = new LogicWorld(EntityLump.Parse(map), MapLogicData.PacksOf([pack]), options); w.Start(); return w; }
    static string Of(LogicWorld w, string name, string key) => w.Find(name)!.Logic!.State[key];

    /// <summary>d1_canals_01a: it is told to go, and only then to go fast; every point of its way tells the map, the last one takes it away.</summary>
    [Fact]
    public void AHelicopterFliesTheTracks()
    {
        var w = World(E("npc_helicopter", "chopper", "origin", "-300 0 1000", "spawnflags", "192")
            + E("path_track", "t1", "origin", "0 0 1000", "target", "t2", "OnPass", "passed,Add,1,0,-1") + E("path_track", "t2", "origin", "3000 0 1000", "target", "t3", "OnPass", "passed,Add,1,0,-1")
            + E("path_track", "t3", "origin", "3000 4000 1000", "OnPass", "passed,Add,1,0,-1", "OnPass", "chopper,Kill,,0,-1") + E("math_counter", "passed"));
        w.RunFor(5);
        Assert.Equal("-300 0 1000", Of(w, "chopper", "at"));
        foreach (var i in new[] { "Activate", "StartPatrol" }) w.Input("chopper", i);
        w.Input("chopper", "FlyToSpecificTrackViaPath", "t3");
        w.Input("chopper", "MoveTopSpeed");
        w.RunFor(1);
        Assert.InRange(float.Parse(Of(w, "chopper", "at").Split(' ')[0]), 500, 900); // 60 miles an hour at once
        w.RunFor(4);
        Assert.Equal("2", Of(w, "passed", "value"));
        Assert.InRange(float.Parse(Of(w, "chopper", "yaw")), 80, 100);
        w.RunFor(3);
        Assert.Equal("3", Of(w, "passed", "value"));
        Assert.Null(w.Find("chopper"));
    }

    [Fact]
    public void ThingsBurnForAWhile()
    {
        var w = World(E("prop_physics", "barrel", "model", "models/a.mdl", "OnIgnite", "lit,Add,1,0,-1") + E("npc_citizen", "man", "model", "models/b.mdl") + E("math_counter", "lit"));
        w.Input("barrel", "Ignite");
        w.Input("man", "IgniteLifetime", "5");
        w.RunFor(6);
        Assert.Equal("1", Of(w, "lit", "value"));
        Assert.Equal([("barrel", true), ("man", true), ("man", false)], w.Particles.Select(p => (p.Entity.Name!, p.Start)));
        w.RunFor(25);
        Assert.Equal(("barrel", false), w.Particles.Select(p => (p.Entity.Name!, p.Start)).Last());
        Assert.DoesNotContain(w.Trace, t => t.Kind == TraceKind.Unhandled);
    }

    [Fact]
    public void AFlareBurnsOut()
    {
        var w = World(E("env_flare", "f", "scale", "1.5", "spawnflags", "13"));
        Assert.Equal("False", Of(w, "f", "on"));
        w.Input("f", "Start", "10");
        w.RunFor(9);
        Assert.Equal("True", Of(w, "f", "on"));
        w.RunFor(2);
        Assert.Equal("False", Of(w, "f", "on"));
        Assert.Equal(3, EngineRecipes.Of("env_flare 1.5 0")!.Length);
    }

    [Fact]
    public void HintsAreSwitchedAndContextsKept()
    {
        var w = World(E("info_node_hint", "seat", "StartHintDisabled", "1") + E("npc_citizen", "man", "model", "m.mdl", "ResponseContext", "a:1"));
        Assert.True(HintLogic.IsOff(w.Find("seat")!));
        w.Input("seat", "EnableHint");
        w.Input("man", "AddContext", "b:2");
        w.Input("man", "AddContext", "a:3");
        w.RunFor(0.1);
        Assert.False(HintLogic.IsOff(w.Find("seat")!));
        Assert.Equal("b:2,a:3", w.Find("man")!.Get("ResponseContext"));
    }

    [Fact]
    public void AnInstructorHintShowsItsKeyAndGoes()
    {
        var w = World(E("env_instructor_hint", "h", "hint_caption", "#Talk", "hint_binding", "jump", "hint_icon_onscreen", "use_binding"), "portal2", new LogicOptions { Words = n => n == "#Talk" ? "to talk" : null });
        w.Input("h", "ShowHint");
        w.Input("h", "EndHint", "", 1);
        w.RunFor(2);
        var texts = w.Screen.OfType<TextRequest>().ToList();
        Assert.Equal(["[SPACE]  to talk", null], texts.Select(t => t.Title?.Text));
    }

    /// <summary>INFRA's art piece in the hall: a case picks one of six colours every few seconds.</summary>
    [Fact]
    public void AProjectorFadesToAnotherColour()
    {
        var w = World(E("env_projectedtexture", "p", "lightcolor", "255 0 0 400", "spawnflags", "1", "colortransitiontime", "0.5") + E("logic_relay", "r", "OnTrigger", "p,LightColor,0 255 0 200,0,-1"));
        var p = (ProjectorLogic)w.Find("p")!.Logic!;
        Assert.True(ProjectorLogic.Changes(w, p.Self));
        Assert.Equal(Vector3.UnitX, p.Light);
        w.Input("r", "Trigger");
        w.RunFor(0.25);
        Assert.Equal(new Vector3(0.5f, 0.25f, 0), p.Light);
        w.RunFor(1);
        Assert.Equal(new Vector3(0, 0.5f, 0), p.Light);
    }
}
