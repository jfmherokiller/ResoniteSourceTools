using System.Numerics;
using SourceEntities;
using SourceGltf;
using SourceImport;
using SourcePack.Base;

/// <summary>Black Mesa's portals, and the smaller classes that came with them (owner, 2027-01-01: "keep going with the entities").</summary>
public class PortalTests
{
    static string E(string cls, string name, params string[] more) =>
        $"{{\n\"classname\" \"{cls}\"\n" + (name.Length > 0 ? $"\"targetname\" \"{name}\"\n" : "") + string.Concat(more.Chunk(2).Select(p => $"\"{p[0]}\" \"{p[1]}\"\n")) + "}\n";
    static MapLogicData Data(string map, string game = "bms")
    {
        var lump = LooseStatics.With(EntityLump.Parse(map), null, [LooseStatics.Makers]);
        return new([game], [.. lump.Entities.Select(e => e.KeyValues.SelectMany(k => new[] { k.Key, k.Value }).ToArray())], [], []);
    }
    static void Run(MapLogic l, double seconds) { for (var i = 0; i < (int)Math.Round(seconds / 0.05); i++) l.Step(new(0.05, [[7, 500, 0, 0]], [])); }
    static string Of(MapLogic l, string name, string key) => l.World.Find(name)!.Logic!.State[key];

    [Fact]
    public void APortalLeavesSomebodyBehind()
    {
        var data = Data(E("env_xen_portal", "gate", "NPCType", "npc_headcrab", "NPCTargetname", "crab", "StartDisabled", "1", "size", "40", "origin", "10 20 30", "angles", "0 90 0", "OnStartPortal", "start,Add,1,0,-1", "OnFinishPortal", "done,Add,1,0,-1")
            + E("math_counter", "start") + E("math_counter", "done"));
        Assert.Superset(new HashSet<string> { "xen_portal", "xen_portal_burst" }, MapParticles.Wanted(data).ToHashSet());
        var l = new MapLogic(data);
        Run(l, 3);
        Assert.Equal(("0", "0"), (Of(l, "start", "value"), Of(l, "done", "value")));
        l.World.Input("gate", "StartPortal");
        Run(l, 1);
        Assert.Equal(("1", "0"), (Of(l, "start", "value"), Of(l, "done", "value")));
        Assert.Null(l.World.Find("crab"));
        Run(l, 1);
        Assert.Equal(("1", "npc_headcrab", "10 20 30"), (Of(l, "done", "value"), l.World.Find("crab")!.ClassName, Of(l, "crab", "at")));
        l.World.Input("gate", "StartPortal"); // it opens again, but the one it had is out
        Run(l, 2);
        Assert.Equal("2", Of(l, "done", "value"));
        Assert.Single(l.World.Find("crab", null, null));
    }

    [Fact]
    public void APortalTakesAPatternOfTheMap()
    {
        var l = new MapLogic(Data(E("env_xen_portal_template", "gate", "TemplateName", "crab", "StartDisabled", "1", "origin", "1 2 3") + E("npc_headcrab", "crab", "spawnflags", "2048")));
        Run(l, 0.5);
        Assert.Null(l.World.Find("crab"));
        l.World.Input("gate", "StartPortal");
        Run(l, 2);
        Assert.NotNull(l.World.Find("crab"));
    }

    /// <summary>A filter nobody knew let everything into INFRA's fuse boxes.</summary>
    [Fact]
    public void AFuseBoxTakesOnlyFuses()
    {
        var l = new MapLogic(Data(E("filter_activator_model", "fuses", "model", "models/props_electric/industrial_fuse.mdl", "Negated", "Allow entities that match criteria")
            + E("prop_physics", "fuse", "model", "Models\\props_electric/industrial_fuse.mdl") + E("prop_physics", "box", "model", "models/box.mdl"), "infra"));
        Run(l, 0.1);
        var filter = (FilterLogic)l.World.Find("fuses")!.Logic!;
        Assert.Equal((true, false), (filter.Passes(l.World.Find("fuse")!), filter.Passes(l.World.Find("box")!)));
    }

    [Fact]
    public void MusicStartsAndStops()
    {
        var l = new MapLogic(Data(E("infra_music", "song", "sound", "Music.reactor1_loop"), "infra"));
        Run(l, 0.1);
        Assert.Equal("False", Of(l, "song", "playing"));
        l.World.Input("song", "FadeIn");
        Run(l, 0.1);
        Assert.Equal("True", Of(l, "song", "playing"));
        l.World.Input("song", "Stop");
        Run(l, 0.1);
        Assert.Equal("False", Of(l, "song", "playing"));
    }

    [Fact]
    public void OwnLampsAreSwitched()
    {
        var l = new MapLogic(Data(E("newLight_Point", "red", "Enabled", "0", "Intensity", "500") + E("newLight_Spot", "dark", "Enabled", "1", "Intensity", "0")) with { Lamps = [1000, 1001] });
        Assert.Equal([[1000, 0], [1001, 0]], l.Describe().Lamps);
        l.World.Input("red", "TurnOn");
        l.World.Input("dark", "SetIntensityForLight", "65000");
        var o = l.Step(new(0.05, [[7, 500, 0, 0]], []));
        Assert.Equal([[1000, 1], [1001, 1]], o.Lamps);
        l.World.Input("dark", "SetIntensityForLight", "0");
        Assert.Equal([[1001, 0]], l.Step(new(0.05, [[7, 500, 0, 0]], [])).Lamps);
    }

    [Fact]
    public void BlindsAreStretchedAsTheMapSaysAtItsStart()
    {
        var lump = EntityLump.Parse(E("prop_scalable", "blind") + E("prop_dynamic", "other") + E("logic_auto", "", "OnMapSpawn", "blind,SetScaleX,0.54,1,-1", "OnMapSpawn", "other,SetScaleX,2,1,-1"));
        Assert.Equal(new Vector3(0.54f, 1, 1), GltfExporter.Stretch(lump, lump.Entities[0]));
        Assert.Equal(Vector3.One, GltfExporter.Stretch(lump, lump.Entities[1]));
        Assert.Equal("prop_dynamic", lump.Entities[0].ClassName);
    }
}
