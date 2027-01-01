using System.Numerics;
using SourceEntities;
using SourceGltf;
using SourceImport;
using SourcePack.Base;
using SourcePack.HalfLife2;
using SourcePacks.Logic;

/// <summary>Half-Life 2's opening: a second camera's picture over the first, zooms, a camera on a train, and a room that is black (owner, 2026-12-31: no "sweeping intro where you see the old set pieces", and the sky showed).</summary>
public class IntroTests
{
    static string E(string cls, string name, params string[] more) =>
        $"{{\n\"classname\" \"{cls}\"\n\"targetname\" \"{name}\"\n" + string.Concat(more.Chunk(2).Select(p => $"\"{p[0]}\" \"{p[1]}\"\n")) + "}\n";
    static MapLogic Map(string map) => new(new(["hl2"], [.. EntityLump.Parse(map).Entities.Select(e => e.KeyValues.SelectMany(k => new[] { k.Key, k.Value }).ToArray())], [], []));
    static List<MapLogic.View> Run(MapLogic l, double seconds) => [.. Enumerable.Range(0, (int)Math.Round(seconds / 0.1)).SelectMany(_ => l.Step(new(0.1, [[7, 0, 0, 0]], [])).Views)];

    static MapLogic Start(string more = "")
    {
        var l = Map(E("point_viewcontrol", "cam", "spawnflags", "8") + E("script_intro", "intro") + E("point_camera", "far", "origin", "500 0 0", "angles", "0 90 0") + more);
        Run(l, 0.1);
        l.World.Input("cam", "Enable");
        l.World.Input("intro", "Activate");
        return l;
    }

    [Fact]
    public void AnotherCameraIsLaidOverTheView()
    {
        var l = Start();
        var v = Run(l, 0.2)[^1];
        Assert.Null(v.Second!.Map);
        Assert.Equal([0, 1, 0, 0], v.Second.Mix);
        l.World.Input("intro", "SetCameraViewEntity", "far");
        l.World.Input("intro", "SetBlendMode", "6");
        v = Run(l, 0.2)[^1];
        Assert.Equal([500, 0, 0], v.Second!.Map!);
        Assert.Equal(MathF.Sin(MathF.PI / 4), v.Second.Turn![2], 3);
        Assert.Equal([1, 1, 0, 0], v.Second.Mix);
        l.World.Input("intro", "Deactivate");
        Assert.Null(Run(l, 0.2)[^1].Second);
    }

    [Fact]
    public void ModesBlendAndFadesRun()
    {
        var l = Start();
        l.World.Input("intro", "SetCameraViewEntity", "far");
        l.World.Input("intro", "SetBlendMode", "6");
        l.World.Input("intro", "SetFadeColor", "255 255 255");
        l.World.Input("intro", "FadeTo", "255 2");
        l.World.Input("intro", "SetNextBlendMode", "7");
        l.World.Input("intro", "SetNextBlendTime", "2");
        var half = Run(l, 1)[^1].Second!;
        Assert.InRange(half.Mix[1], 0.4f, 0.6f);
        Assert.InRange(half.Fade[3], 0.4f, 0.6f);
        var end = Run(l, 2)[^1].Second!;
        Assert.Equal((0f, 1f, 1f), (end.Mix[1], end.Fade[3], end.Fade[0]));
    }

    [Fact]
    public void ZoomsGoThereSmoothlyAndBack()
    {
        var l = Start(E("env_zoom", "near", "FOV", "15", "Rate", "2") + E("env_zoom", "usual", "FOV", "0", "Rate", "1"));
        Assert.Equal(0, Run(l, 0.2)[^1].Zoom);
        l.World.Input("near", "Zoom");
        Assert.InRange(Run(l, 1)[^1].Zoom, 35, 55);
        Assert.Equal(15, Run(l, 1.5)[^1].Zoom, 2);
        l.World.Input("usual", "Zoom");
        Assert.Equal(0, Run(l, 1.5)[^1].Zoom);
    }

    [Fact]
    public void ATrainTurnsBetweenTheAnglesOfItsNodes()
    {
        var l = Start(E("func_tracktrain", "train", "target", "a", "startspeed", "100", "speed", "100", "orientationtype", "3", "velocitytype", "1", "spawnflags", "2", "origin", "0 0 0")
            + E("path_track", "a", "target", "b", "origin", "0 0 0", "angles", "0 0 0", "orientationtype", "2") + E("path_track", "b", "origin", "1000 0 0", "angles", "0 90 0", "orientationtype", "2"));
        l.World.Input("intro", "SetCameraViewEntity", "train");
        l.World.Input("train", "StartForward");
        Run(l, 1);
        var train = (TrackTrainLogic)l.World.Find("train")!.Logic!;
        var yaws = new List<float>();
        for (var i = 0; i < 60; i++) { Run(l, 0.1); var q = train.Blended!.Value; yaws.Add(2 * MathF.Atan2(q.Z, q.W) * 180 / MathF.PI); }
        Assert.True(yaws.Zip(yaws.Skip(1)).All(p => p.Second >= p.First - 0.01f));
        Assert.True(yaws[^1] > yaws[0] + 20);
    }

    [Theory]
    [InlineData("TOOLS/TOOLSBLACK", false)]
    [InlineData("tools/toolsblack_noportal", false)]
    [InlineData("tools/toolswhite", false)]
    [InlineData("tools/toolsskybox", true)]
    [InlineData("tools/toolstrigger", true)]
    [InlineData("tools/toolsnodraw", true)]
    public void BlackWallsAreWalls(string name, bool tool) => Assert.Equal(tool, GltfMaterials.IsToolMaterial(name));
}
