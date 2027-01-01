using System.Numerics;
using SourceEntities;
using SourceImport;
using SourcePack.Base;
using SourcePack.HalfLife2;
using SourcePack.Infra;
using SourcePacks;
using SourcePacks.Logic;

/// <summary>Cameras that take the view over, func_train, light_dynamic, debris, and colours that change (owner, 2026-12-31: "work on the next easy ones").</summary>
public class ViewTests
{
    static string E(string cls, string name, params string[] more) =>
        $"{{\n\"classname\" \"{cls}\"\n" + (name.Length > 0 ? $"\"targetname\" \"{name}\"\n" : "") + string.Concat(more.Chunk(2).Select(p => $"\"{p[0]}\" \"{p[1]}\"\n")) + "}\n";

    static MapLogic Map(string map, params string[] packs) =>
        new(new(packs.Length > 0 ? packs : ["hl2"], [.. EntityLump.Parse(map).Entities.Select(e => e.KeyValues.SelectMany(k => new[] { k.Key, k.Value }).ToArray())], [], []));

    static MapLogic.Output Step(MapLogic l, double dt = 0.1, params float[] at) => l.Step(new(dt, [[7, .. at.Length == 3 ? at : [0, 0, 0]]], []));

    static List<MapLogic.Output> Run(MapLogic l, double seconds) => [.. Enumerable.Range(0, (int)Math.Round(seconds / 0.1)).Select(_ => Step(l))];

    [Fact]
    public void OneCameraAtATime()
    {
        var l = Map(E("point_viewcontrol", "one", "origin", "100 0 50", "angles", "0 90 0", "spawnflags", "12", "OnEndFollow", "told,Trigger,,0,-1") + E("point_viewcontrol", "two", "origin", "0 200 0", "spawnflags", "8") + E("logic_relay", "told"));
        Step(l);
        l.World.Input("one", "Enable");
        var v = Assert.Single(Step(l).Views);
        Assert.Equal((7, true, true), (v.Player, v.On, v.Hold));
        Assert.Equal([100, 0, 50], v.Map!);
        Assert.Equal(MathF.Sin(MathF.PI / 4), v.MapTurn![2], 3);
        Assert.Empty(Run(l, 1).SelectMany(o => o.Views)); // nothing new
        l.World.Input("two", "Enable");
        v = Assert.Single(Step(l).Views);
        Assert.Equal([0, 200, 0], v.Map!);
        Assert.False(v.Hold);
        l.World.Input("two", "Disable");
        Assert.False(Assert.Single(Step(l).Views).On);
    }

    /// <summary>sp_a1_intro1: the camera that gets you out of bed (owner, 2027-01-01: "your view gets stuck in one place"). Nothing but this input ever ends it.</summary>
    [Theory, InlineData(true), InlineData(false)]
    public void TeleportToViewHandsThePlayerOver(bool onBone)
    {
        var l = Map(E("point_viewcontrol", "cam", "origin", "100 0 90", "spawnflags", "32", "parentname", "ghost", "OnEndFollow", "told,Add,1,0,-1") + E("prop_dynamic", "ghost", "model", "models/a.mdl", "origin", "100 0 0") + E("math_counter", "told"), "portal2");
        Step(l);
        if (onBone) l.World.Input("cam", "SetParentAttachment", "attach_1");
        l.World.Input("cam", "Enable", "", 0.1);
        Assert.True(Run(l, 20).SelectMany(o => o.Views).Last().On); // never by itself
        l.World.Input("cam", "TeleportToView");
        var o = Step(l);
        Assert.False(Assert.Single(o.Views).On);
        var jump = Assert.Single(o.Jumps);
        Assert.Equal(onBone ? "attach_1" : null, jump.From?.Point);
        if (!onBone) Assert.Equal([100, 0, 90 - Views.EyeHeight], jump.To);
        Assert.Equal("1", l.World.Find("told")!.Logic!.State["value"]);
        Assert.Empty(Run(l, 2).SelectMany(r => r.Views));
    }

    [Fact]
    public void CamerasFollowPeopleAndEndByThemselves()
    {
        var l = Map(E("point_viewcontrol", "cam", "target", "gman", "targetattachment", "CameraEye", "wait", "2", "spawnflags", "16", "origin", "0 -50 60") + E("npc_citizen", "gman", "origin", "0 0 0", "model", "models/a.mdl"));
        Step(l);
        l.World.Input("cam", "Enable");
        var v = Assert.Single(Step(l).Views);
        Assert.Equal((1, "cameraeye", true), (v.Look!.E, v.Look.Point, v.Snap));
        Assert.InRange(v.Look.Map[2], 40, 80); // his face, for hosts that don't know the attachment
        Assert.False(Assert.Single(Run(l, 3).SelectMany(o => o.Views)).On);
    }

    [Fact]
    public void CamerasRideOnAttachmentsAndTrains()
    {
        var l = Map(E("point_viewcontrol", "cam", "spawnflags", "8") + E("prop_dynamic", "body", "model", "models/a.mdl", "origin", "10 0 0"));
        Step(l);
        l.World.Input("cam", "SetParent", "body");
        l.World.Input("cam", "SetParentAttachment", "Vehicle_Driver_Eyes");
        l.World.Input("cam", "Enable");
        var v = Run(l, 0.3).SelectMany(o => o.Views).Last();
        Assert.Equal((1, "vehicle_driver_eyes"), (v.E, v.Point));
    }

    [Fact]
    public void CamerasGoAlongCorners()
    {
        var l = Map(E("point_viewcontrol", "cam", "target", "what", "moveto", "a", "speed", "100", "acceleration", "500", "deceleration", "500", "spawnflags", "12") + E("info_target", "what", "origin", "0 500 0")
            + E("path_corner", "a", "target", "b", "origin", "0 0 0", "OnPass", "told,Trigger,,0,-1") + E("path_corner", "b", "origin", "300 0 0") + E("logic_relay", "told"));
        Step(l);
        l.World.Input("cam", "Enable");
        var x = Run(l, 3).SelectMany(o => o.Views).Select(v => v.Map![0]).ToList();
        Assert.InRange(x[^1], 100, 320);
        Assert.True(x.Zip(x.Skip(1)).All(p => p.Second >= p.First));
    }

    [Fact]
    public void InfraFliesAlongNodes()
    {
        var l = Map(E("point_viewcontrol", "cam", "pathlengthinseconds", "4", "disableatend", "1", "teleportplayertoend", "1", "origin", "0 0 0", "allowcontrols", "0")
            + E("point_viewcontrol_node", "n1", "nextnode", "n2", "origin", "0 0 100") + E("point_viewcontrol_node", "n2", "nextnode", "n3", "origin", "100 0 100", "angles", "0 90 0") + E("point_viewcontrol_node", "n3", "origin", "200 0 100", "angles", "0 180 0"), "hl2", "infra");
        Step(l);
        l.World.Input("cam", "Enable");
        l.World.Input("cam", "SetTargetNode", "n1");
        var half = Run(l, 2.1);
        Assert.InRange(half.SelectMany(o => o.Views).Last().Map![0], 90, 115);
        var rest = Run(l, 2.5);
        Assert.False(rest.SelectMany(o => o.Views).Last().On);
        Assert.Equal([200, 0, 36], Assert.Single(rest.SelectMany(o => o.Jumps)).To);
    }

    [Fact]
    public void OldTrainsGoFromCornerToCorner()
    {
        var l = Map(E("func_train", "zap", "target", "a", "speed", "100", "origin", "5 0 0") + E("path_corner", "a", "target", "b", "origin", "0 0 0") + E("path_corner", "b", "target", "c", "origin", "100 0 0", "wait", "1")
            + E("path_corner", "c", "target", "a", "origin", "100 100 0"));
        Step(l);
        var zap = (FuncTrainLogic)l.World.Find("zap")!.Logic!;
        Run(l, 1);
        Assert.Equal(Vector3.Zero, zap.Position);
        l.World.Input("zap", "Start");
        Run(l, 0.5);
        Assert.InRange(zap.Position!.Value.X, 30, 60);
        Run(l, 1.2);
        Assert.Equal(new(100, 0, 0), zap.Position); // waits
        Run(l, 1);
        Assert.InRange(zap.Position!.Value.Y, 20, 95);
        l.World.Input("zap", "Stop");
        Step(l);
        var there = zap.Position;
        Run(l, 1);
        Assert.Equal(there, zap.Position);
        l.World.Input("zap", "Start");
        Run(l, 1.2);
        Assert.NotEqual(there, zap.Position);
    }

    [Fact]
    public void ColoursAreMultipliedWithWhatTheMapHas()
    {
        var l = Map(E("prop_dynamic", "car", "model", "models/car.mdl", "rendercolor", "255 255 255") + E("prop_dynamic", "red", "model", "models/car.mdl", "rendercolor", "255 0 0"));
        Step(l);
        l.World.Input("car", "Color", "255 0 128");
        l.World.Input("red", "Color", "255 0 0");
        var s = Assert.Single(Step(l).Shades);
        Assert.Equal(0, s.E);
        Assert.Equal([1, 0, MathF.Pow(128 / 255f, 2.2f)], s.Color);
        l.World.Input("car", "Color", "255 255 255");
        Assert.Equal([1, 1, 1], Assert.Single(Step(l).Shades).Color);
    }

    [Fact]
    public void ShootersThrowCopiesAndStop()
    {
        var lump = SourceGltf.LooseStatics.With(EntityLump.Parse(E("env_shooter", "s", "shootmodel", "models/gib.mdl", "m_iGibs", "3", "delay", "0.1", "m_flVelocity", "100", "m_flVariance", "0", "m_flGibLife", "2", "spawnflags", "1", "angles", "0 90 0")), null, [SourceGltf.LooseStatics.Gibs]);
        Assert.Equal(2, lump.Entities.Count);
        var w = new LogicWorld(lump, PackSet.Create([new BasePack(), new HalfLife2Pack()]));
        var copies = 0;
        w.Another = e => { copies++; return new Entity(99 + copies, e.KeyValues); };
        w.Start();
        Assert.Null(w.Find(Gibs.Name(0)));
        w.Input("s", "Shoot");
        w.RunFor(1);
        Assert.Equal(2, copies);
        Assert.Equal(3, w.Throws.Count);
        Assert.Equal(100, w.Throws.Peek().Way.Y, 2);
        Assert.Equal(3, w.Find(Gibs.Name(0), null, null).Count);
        w.RunFor(3);
        Assert.Null(w.Find(Gibs.Name(0)));
        Assert.NotNull(w.Find("s"));
    }

    [Fact]
    public void DecalsWaitUntilTheyAreAskedFor()
    {
        var l = Map(E("info_projecteddecal", "burn", "texture", "decals/x") + E("infodecal", "", "texture", "decals/y"));
        var first = Run(l, 0.3);
        Assert.Equal([0], first.SelectMany(o => o.Hide));
        l.World.Input("burn", "Activate");
        Assert.Equal([0], Run(l, 0.3).SelectMany(o => o.Show));
    }

    [Fact]
    public void DustAndSmokeAreKnownEffects()
    {
        var dust = EngineEffects.Dust("func_dustmotes", k => k switch { "SpawnRate" => "300", "Alpha" => "50", "Color" => "232 250 255", _ => null }, new(0, 0, 0), new(100, 200, 50));
        Assert.Equal([100, 200, 50], Assert.Single(EngineRecipes.Of(dust)!).Box);
        var smoke = EngineEffects.Name("env_smokestack", k => k switch { "SmokeMaterial" => "particle/SmokeStack.vmt", "JetLength" => "80", "Speed" => "40", _ => null })!;
        var r = Assert.Single(EngineRecipes.Of(smoke)!);
        Assert.Equal(("particle/smokestack", 2f), (r.Material, r.Life[0]));
        Assert.Equal(smoke, MapParticles.Key(smoke));
        Assert.Equal(dust, MapParticles.Key(dust));
    }
}
