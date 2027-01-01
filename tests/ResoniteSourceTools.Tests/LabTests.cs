using System.Numerics;
using SourceEntities;
using SourceGltf;
using SourceImport;
using SourcePack.Base;
using SourcePacks.Logic;

/// <summary>What Kleiner's lab needs (d1_trainstation_05; owner, 2027-01-01): chargers, people a map makes, arcs, pictures over the view.</summary>
public class LabTests
{
    static string E(string cls, string name, params string[] more) =>
        $"{{\n\"classname\" \"{cls}\"\n" + (name.Length > 0 ? $"\"targetname\" \"{name}\"\n" : "") + string.Concat(more.Chunk(2).Select(p => $"\"{p[0]}\" \"{p[1]}\"\n")) + "}\n";
    static MapLogic Map(string map, MapPictures? pictures = null)
    {
        var lump = EntityLump.Parse(map);
        lump = LooseStatics.With(lump, null, [LooseStatics.Makers]);
        return new(new(["hl2"], [.. lump.Entities.Select(e => e.KeyValues.SelectMany(k => new[] { k.Key, k.Value }).ToArray())], [], []) { Pictures = pictures ?? MapPictures.None });
    }
    static List<MapLogic.Output> Run(MapLogic l, double seconds, int[]? pressed = null, int[][]? uses = null, params float[] at)
    {
        var all = new List<MapLogic.Output>();
        for (var i = 0; i < (int)Math.Round(seconds / 0.05); i++) all.Add(l.Step(new(0.05, [[7, .. at.Length == 3 ? at : [500, 0, 0]]], i == 0 && uses is not null ? uses : []) { Pressed = pressed ?? [] }));
        return all;
    }
    static string Of(MapLogic l, string name, string key) => l.World.Find(name)!.Logic!.State[key];

    [Fact]
    public void AChargerRunsDryWhileHeldAndWantsASuit()
    {
        var l = Map(E("item_suitcharger", "box", "spawnflags", "16384", "OnHalfEmpty", "half,Add,1,0,-1", "OnEmpty", "empty,Add,1,0,-1", "OnPlayerUse", "used,Add,1,0,-1") + E("item_suit", "suit", "origin", "0 2000 0") + E("math_counter", "half") + E("math_counter", "empty") + E("math_counter", "used"));
        Assert.Contains(0, l.Describe().Holds);
        Run(l, 0.1);
        Run(l, 1, [0], [[0, 7]]);
        Assert.Equal("25", Of(l, "box", "left"));
        Run(l, 0.3, at: [0, 2000, 0]); // put it on
        Run(l, 1, [0], [[0, 7]]);
        Assert.InRange(int.Parse(Of(l, "box", "left")), 13, 17);
        Run(l, 1);
        Assert.InRange(int.Parse(Of(l, "box", "left")), 13, 17);
        Run(l, 3, [0], [[0, 7]]);
        Assert.Equal(("0", "1", "1", "2"), (Of(l, "box", "left"), Of(l, "half", "value"), Of(l, "empty", "value"), Of(l, "used", "value")));
    }

    [Fact]
    public void AMakerMakesWhomItNames()
    {
        var l = Map(E("npc_maker", "maker", "NPCType", "npc_barney", "NPCTargetname", "barney", "StartDisabled", "1", "MaxNPCCount", "1", "origin", "10 20 30", "angles", "0 90 0", "spawnflags", "64", "OnSpawnNPC", "made,Add,1,0,-1") + E("math_counter", "made"));
        Run(l, 0.5);
        Assert.Null(l.World.Find("barney"));
        l.World.Input("maker", "Spawn");
        Run(l, 0.5);
        var barney = l.World.Find("barney")!;
        Assert.Equal(("npc_barney", "10 20 30", "90", "1"), (barney.ClassName, Of(l, "barney", "at"), Of(l, "barney", "yaw"), Of(l, "made", "value")));
        l.World.Input("maker", "Spawn"); // only ever one
        Run(l, 0.5);
        Assert.Single(l.World.Find("barney", null, null));
    }

    [Fact]
    public void ArcsGoRoundTheirPoint()
    {
        var l = Map(E("point_tesla", "arc", "origin", "0 0 50", "m_flRadius", "40", "beamcount_min", "3", "beamcount_max", "3", "m_Color", "255 0 0", "interval_min", "0.2", "interval_max", "0.2"));
        Assert.Empty(Run(l, 1).SelectMany(o => o.Beams));
        l.World.Input("arc", "TurnOn");
        var beams = Run(l, 1).SelectMany(o => o.Beams).ToList();
        Assert.InRange(beams.Count, 9, 18);
        Assert.All(beams, b => { Assert.Equal([0, 0, 50], b.A); Assert.Equal(40, Vector3.Distance(new(b.B), new(b.A)), 1); Assert.True(b.For > 0); });
        l.World.Input("arc", "TurnOff");
        Assert.Empty(Run(l, 1).SelectMany(o => o.Beams));
    }

    [Fact]
    public void PicturesFollowEachOther()
    {
        var l = Map(E("env_screenoverlay", "one", "OverlayName1", "effects/a", "OverlayTime1", "0.5", "OverlayName2", "effects/B", "OverlayTime2", "-1") + E("env_screenoverlay", "two", "OverlayName1", "effects/c", "OverlayTime1", "-1"),
            new(new() { ["effects/a"] = new("a.png", 1, true), ["effects/b"] = new("b.png", 1, true) }));
        Assert.Equal(2, l.Describe().Pictures.Length);
        int[] Shown(string? name, string input, double seconds) { if (name is not null) l.World.Input(name, input); return [.. Run(l, seconds).SelectMany(o => o.Pictures).Select(p => p[1])]; }
        Assert.Equal([0, 1], Shown("one", "StartOverlays", 2));
        Assert.Equal([-1], Shown("two", "StartOverlays", 1)); // this one's picture couldn't be read
        Assert.Empty(Shown("one", "StopOverlays", 1)); // it isn't on any more
        Assert.Equal([-1], Shown("two", "StopOverlays", 1));
    }

    [Fact]
    public void GoingTooFarIsTold()
    {
        var l = Map(E("point_playermoveconstraint", "cord", "radius", "100", "width", "20", "OnConstraintBroken", "far,Add,1,0,-1") + E("math_counter", "far"));
        Run(l, 0.2, at: [50, 0, 0]);
        l.World.Input("cord", "TurnOn");
        Run(l, 0.5, at: [110, 0, 0]);
        Assert.Equal("0", Of(l, "far", "value"));
        Run(l, 0.5, at: [200, 0, 0]);
        Assert.Equal("1", Of(l, "far", "value"));
    }

    [Fact]
    public void PeopleAreSentToo()
    {
        var l = Map(E("point_teleport", "there", "origin", "300 0 0", "angles", "0 90 0", "target", "guy") + E("npc_citizen", "guy"));
        Run(l, 0.2);
        l.World.Input("there", "Teleport");
        Run(l, 0.2);
        Assert.Equal(("300 0 0", "90"), (Of(l, "guy", "at"), Of(l, "guy", "yaw")));
    }

    [Fact]
    public void SmokeFillsItsBrush()
    {
        var name = EngineEffects.InBrush("func_smokevolume", k => k switch { "Density" => "0.4", "ParticleDrawWidth" => "800", "ParticleSpacingDistance" => "500", "material" => "particle/x", _ => null }, new(0), new(1000, 1000, 400))!;
        var r = Assert.Single(EngineRecipes.Of(name)!);
        Assert.Equal(("particle/x", 800f, 1000f, 0.4f), (r.Material, r.Size[0], r.Box[0], MathF.Round(r.ColorA[3], 2)));
    }
}
