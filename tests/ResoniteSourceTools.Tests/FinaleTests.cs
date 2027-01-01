using System.Numerics;
using SourceEntities;
using SourceFormats;
using SourceGltf;
using SourceImport;
using SourcePack.Base;
using SourcePack.HalfLife2;
using SourcePacks.Logic;

/// <summary>Vehicles, INFRA's slides, and what d3_breen_01 is made of (owner, 2027-01-01: "yes please keep going", "this map also has a lot of hl2 entities").</summary>
public class FinaleTests
{
    static string E(string cls, string name, params string[] more) =>
        $"{{\n\"classname\" \"{cls}\"\n\"targetname\" \"{name}\"\n" + string.Concat(more.Chunk(2).Select(p => $"\"{p[0]}\" \"{p[1]}\"\n")) + "}\n";
    static LogicWorld World(string map, LogicOptions? options = null, string pack = "hl2") { var w = new LogicWorld(EntityLump.Parse(map), MapLogicData.PacksOf([pack]), options); w.Start(); return w; }
    static MapLogic Map(string map) => new(new(["hl2"], [.. EntityLump.Parse(map).Entities.Select(e => e.KeyValues.SelectMany(k => new[] { k.Key, k.Value }).ToArray())], [], []));

    /// <summary>d1_trainstation_04: the police car drops onto the street, drives round the corners and is switched off at the end.</summary>
    [Fact]
    public void APoliceCarDrivesItsRoute()
    {
        var w = World(E("prop_vehicle_jeep", "apc", "origin", "0 0 20", "angles", "0 -90 0", "model", "a.mdl", VehicleLogic.SpeedKey, "500", VehicleLogic.SteerKey, "30") + E("npc_vehicledriver", "driver", "vehicle", "apc", "spawnflags", "65536", "driverminspeed", "0.4", "drivermaxspeed", "1")
            + E("path_track", "p1", "origin", "800 0 50", "target", "p2") + E("path_track", "p2", "origin", "2400 0 50", "target", "p3", "OnPass", "driver,SetDriversMaxSpeed,0.5,0,-1") + E("path_track", "p3", "origin", "2400 2000 50", "OnPass", "apc,TurnOff,,0.5,-1", "OnPass", "driver,Kill,,0.5,-1"),
            new() { Floor = (p, deep) => p.X > 1500 ? 30 : 0 });
        var car = (VehicleLogic)w.Find("apc")!.Logic!;
        w.RunFor(1);
        Assert.Equal(0, car.Position.Z);
        Assert.Equal(0, car.Speed);
        w.Input("driver", "GotoPathCorner", "p1");
        w.RunFor(3);
        Assert.InRange(car.Speed, 480, 500);
        Assert.InRange(car.Position.X, 900, 1400);
        Assert.InRange(car.Position.Y, -20, 20);
        w.RunFor(7);
        Assert.Equal(30, car.Position.Z); // up the kerb
        Assert.InRange(car.Position.X, 2200, 2600);
        Assert.InRange(car.Angles.Y, -20, 20); // now north; its nose is a quarter turn from that
        Assert.InRange(car.Speed, 100, 250);
        w.RunFor(20);
        Assert.Null(w.Find("driver"));
        Assert.Equal(0, car.Speed);
        Assert.InRange(car.Position.Y, 1900, 2200);
    }

    [Fact]
    public void AVehiclesScriptSaysHowItDrivesAndSounds()
    {
        var found = MapVehicles.Parse("""
            "vehicle" { "engine" { "horsepower" "300" "maxspeed" "50" } "steering" { "degreesSlow" "40" "degreesFast" "15" } }
            "vehicle_sounds" { "gear" { "max_speed" "0.3" } "gear" { "max_speed" "0.8" }
              "state" { "name" "SS_START_IDLE" "sound" "apc_engine_start" } "state" { "name" "SS_IDLE" "sound" "apc_idle" } "state" { "name" "SS_GEAR_0" "sound" "apc_first" } "state" { "name" "SS_SHUTDOWN" "sound" "apc_engine_stop" } }
            """);
        Assert.Equal(("880", "40", "apc_engine_start", "apc_idle", "apc_first", "apc_engine_stop"),
            (found[VehicleLogic.SpeedKey], found[VehicleLogic.SteerKey], found[VehicleLogic.StartKey], found[VehicleLogic.IdleKey], found[VehicleLogic.GoKey], found[VehicleLogic.StopKey]));
    }

    /// <summary>infra_c1_m1_office: each slide is shown and the one before hidden, in either order.</summary>
    [Fact]
    public void SlidesFollowEachOther()
    {
        var lump = EntityLump.Parse(E("vgui_screen", "slides", "panelname", "infra_office_slides", "width", "70", "height", "60")
            + E("logic_relay", "next", "OnTrigger", "slides,HidePanel,slide1,0,-1", "OnTrigger", "slides,ShowPanel,slide2,0,-1"));
        using var fs = ModelTests.MountMemory(new()
        {
            ["scripts/vgui_screens.txt"] = "\"VGUI_Screens\" { \"infra_office_slides\" { \"type\" \"infra_screen_panel\" \"pixelswide\" \"700\" \"pixelshigh\" \"600\" \"resfile\" \"scripts/screens/s.res\" } }"u8.ToArray(),
            ["scripts/screens/s.res"] = """
                "s.res" { "slide1" { "ControlName" "MaterialImage" "xpos" "0" "ypos" "-60" "zpos" "-1" "wide" "720" "tall" "720" "material" "vgui/slide_001" "visible" "1" }
                "slide2" { "ControlName" "MaterialImage" "xpos" "0" "ypos" "-60" "zpos" "-1" "wide" "720" "tall" "720" "material" "vgui/slide_002" "visible" "0" }
                "back" { "ControlName" "Panel" "xpos" "0" "ypos" "0" "zpos" "-2" "wide" "700" "tall" "600" "bgColor_override" "0 0 0 255" } "words" { "ControlName" "Label" } }
                """u8.ToArray(),
        });
        var gaps = new GapList();
        var panels = MapPanels.Read(lump, fs, "m", gaps);
        var screen = panels.Of(lump.Entities[0])!;
        Assert.Equal((700, 600), (screen.Wide, screen.High));
        Assert.Equal(["vgui/white vgui/slide_001", "vgui/white vgui/slide_002", "vgui/white"], screen.Looks.Select(l => string.Join(' ', l.Select(p => p.Material))));

        var data = new MapLogicData(["hl2"], panels.Fill([.. lump.Entities.Select(e => e.KeyValues.SelectMany(k => new[] { k.Key, k.Value }).ToArray())], lump), [], []) { Skinned = [0] };
        var l = new MapLogic(data);
        Assert.Equal([0, 0], Assert.Single(l.Describe().Skins));
        l.World.Input("next", "Trigger");
        Assert.Equal([0, 1], l.Step(new(0.1, [[7, 0, 0, 0]], [])).Skins.Single());
        l.World.Input("slides", "HidePanel", "slide2");
        Assert.Equal([0, 2], l.Step(new(0.1, [[7, 0, 0, 0]], [])).Skins.Single());
    }

    /// <summary>The pod carries its rider, wherever the host says its seat is, and lets them out there.</summary>
    [Fact]
    public void APodTakesItsRiderAlong()
    {
        var data = new MapLogicData(["hl2"], [.. EntityLump.Parse(E("prop_vehicle_prisoner_pod", "pod", "model", "pod.mdl", "origin", "0 0 100") + E("trigger_once", "scene", "model", "*1", "origin", "500 0 300", "spawnflags", "1", "OnTrigger", "started,Add,1,0,-1")
            + E("math_counter", "started") + E("logic_auto", "", "OnMapSpawn", "pod,EnterVehicleImmediate,,0,-1")).Entities.Select(e => e.KeyValues.SelectMany(k => new[] { k.Key, k.Value }).ToArray())],
            new() { [1] = new([-50, -50, -50], [50, 50, 50], [[1, 0, 0, 50, -1, 0, 0, 50, 0, 1, 0, 50, 0, -1, 0, 50, 0, 0, 1, 50, 0, 0, -1, 50]]) }, []);
        var l = new MapLogic(data);
        l.Describe();
        MapLogic.Output Step(float x, float z) => l.Step(new(0.1, [[7, -900, 0, 0]], []) { Riders = [[7, x, 0, z]] });
        var views = Enumerable.Range(0, 5).SelectMany(_ => Step(0, 148).Views).ToList();
        var view = Assert.Single(views);
        Assert.Equal((true, 0, 0, "vehicle_driver_eyes", true), (view.On, view.Camera, view.E, view.Point, view.Hold));
        Assert.Equal("0", l.World.Find("started")!.Logic!.State["value"]);
        for (var i = 0; i < 3; i++) Step(500, 348);
        Assert.Equal("1", l.World.Find("started")!.Logic!.State["value"]);
        l.World.Input("pod", "ExitVehicle");
        var o = Step(600, 348);
        Assert.Equal([600, 0, 300], Assert.Single(o.Jumps).To);
        Assert.Equal("vehicle_driver_eyes", o.Jumps[0].From!.Point);
        Assert.Contains(o.Views, v => !v.On);
    }

    [Fact]
    public void StarsFlyAtWhateverCameraHasTheView()
    {
        var w = World(E("env_starfield", "stars") + E("point_viewcontrol", "one", "spawnflags", "12") + E("point_viewcontrol", "two", "spawnflags", "12"));
        List<(string, string, bool)> New() { var all = w.Particles.Select(p => (p.Entity.Name!, p.Effect, p.Start)).ToList(); w.Particles.Clear(); return all; }
        w.Input("stars", "TurnOn");
        w.Input("stars", "SetDensity", "0.14");
        w.RunFor(1);
        Assert.Empty(New());
        w.Input("one", "Enable");
        w.RunFor(1);
        Assert.Equal([("one", "env_starfield 0.15", true)], New());
        w.Input("two", "Enable");
        w.Input("stars", "SetDensity", "1");
        w.RunFor(1);
        Assert.Equal([("one", "env_starfield 0.15", false), ("two", "env_starfield 1", true)], New());
        w.Input("stars", "TurnOff");
        w.RunFor(0.1);
        Assert.Equal([("two", "env_starfield 1", false)], New());
        Assert.All(StarfieldLogic.Steps, s => Assert.NotNull(EngineRecipes.Of(StarfieldLogic.Name(s))));
    }

    [Fact]
    public void EnergyCoresChargeAndShine()
    {
        var w = World(E("env_citadel_energy_core", "core", "scale", "3") + E("env_citadel_energy_core", "lit", "spawnflags", "3") + E("env_alyxemp", "emp"));
        Assert.Equal(["env_citadel_energy_core 1 1 1"], w.Particles.Select(p => p.Effect));
        w.Particles.Clear();
        foreach (var i in new[] { "StartCharge", "StartDischarge", "Stop" }) { w.Input("core", i, "1"); w.Input("emp", i, "1"); w.RunFor(0.1); }
        Assert.Equal(["env_citadel_energy_core 3 0 0+", "env_citadel_energy_core 3 0 0-", "env_citadel_energy_core 3 0 1+", "env_citadel_energy_core 3 0 1-"], w.Particles.Where(p => p.Entity.Name == "core").Select(p => p.Effect + (p.Start ? "+" : "-")));
        Assert.Equal(3, EngineRecipes.Of("env_citadel_energy_core 3 0 1")!.Length);
        Assert.Equal(4, w.Particles.Count(p => p.Entity.Name == "emp"));
        Assert.DoesNotContain(w.Trace, t => t.Kind == TraceKind.Unhandled);
    }

    [Fact]
    public void PeopleTakeHintsOfAnotherGroup()
    {
        var w = World(E("npc_citizen", "joe", "hintgroup", "a") + E("ai_changehintgroup", "change", "SearchType", "0", "SearchName", "joe", "NewHintGroup", "b"));
        w.Input("change", "Activate");
        w.RunFor(0.1);
        Assert.Equal("b", w.Find("joe")!.Get("hintgroup"));
    }
}
