using System.Numerics;
using SourceEntities;
using SourceFormats;
using SourceImport;
using SourcePack.Portal2;
using SourcePacks.Logic;

/// <summary>Portal 2's cubes, fizzlers and way to the next map.</summary>
public sealed class CubeTests
{
    const string Cube = """{ "classname" "prop_weighted_cube" "targetname" "box" "model" "models/crate.mdl" "SkinType" "1" "NewSkins" "1" """;

    static MapLogic Map(string entities, MapLogic.NextMap? from = null) => new(PhysicsTests.MapWith(entities) with { Packs = ["base", "hl2", "portal2"] }, from);

    static List<MapLogic.Output> Run(MapLogic l, double seconds, float[]? held = null)
    {
        var all = new List<MapLogic.Output>();
        for (var t = 0.0; t < seconds - 1e-9; t += 1 / 30.0) all.Add(l.Step(new(1 / 30.0, [[7, 900, 900, 0]], []) { Held = held is null ? [] : [held] }));
        return all;
    }

    [Fact]
    public void ACubeHoldsAButtonDownAndLightsUp()
    {
        var l = Map($$"""
            {{Cube}} "origin" "0 0 80" }
            { "classname" "prop_floor_button" "targetname" "button" "origin" "0 0 0" "OnPressed" "lamp,TurnOn,,0,-1" "OnUnPressed" "lamp,TurnOff,,0,-1" }
            { "classname" "light" "targetname" "lamp" }
            { "classname" "prop_physics" "targetname" "chair" "model" "models/crate.mdl" "origin" "600 0 20" }
            { "classname" "prop_floor_button" "targetname" "other" "origin" "600 0 0" }
            """);
        var button = (FloorButtonLogic)l.World.Find("button")!.Logic!;
        var cube = (CubeLogic)l.World.Find("box")!.Logic!;
        Assert.Equal(3, cube.Skin);
        Run(l, 3);
        Assert.True(button.Pressed);
        Assert.Equal(5, cube.Skin);
        Assert.False(((FloorButtonLogic)l.World.Find("other")!.Logic!).Pressed); // only people and cubes
        // Taken off again by hand.
        Run(l, 0.5, [1, 7, 300, 0, 60, 0, 0, 0, 1]);
        Assert.False(button.Pressed);
        Assert.Equal(3, cube.Skin);
    }

    [Fact]
    public void AFizzledCubeIsReplaced()
    {
        var l = Map($$"""
            {{Cube}} "origin" "0 0 80" "OnFizzled" "count,Add,1,0,-1" "OnPlayerPickup" "count,Add,100,0,-1" }
            { "classname" "point_template" "targetname" "dropper" "Template01" "box" "spawnflags" "2" }
            { "classname" "trigger_portal_cleanser" "targetname" "grid" "model" "*1" "origin" "-105 -32 0" "spawnflags" "9" "StartDisabled" "1" "OnDissolveBox" "count,Add,10,0,-1" }
            { "classname" "math_counter" "targetname" "count" "max" "1000" }
            """);
        float Count() => ((SourcePack.Base.MathCounterLogic)l.World.Find("count")!.Logic!).Value;
        Run(l, 0.2);
        Assert.Null(l.World.Find("box")); // waits in its dropper
        l.World.Input("dropper", "ForceSpawn");
        Run(l, 1);
        Assert.NotNull(l.World.Find("box"));
        l.World.Input("box", "Dissolve");
        Run(l, 0.2);
        Assert.Null(l.World.Find("box"));
        Assert.Equal(1, Count());
        l.World.Input("grid", "Enable");
        l.World.Input("dropper", "ForceSpawn");
        Run(l, 1);
        Assert.Null(l.World.Find("box"));
        Assert.Equal(12, Count()); // OnFizzled and OnDissolveBox
        l.World.Input("grid", "Disable");
        l.World.Input("dropper", "ForceSpawn");
        Run(l, 0.2);
        Run(l, 0.2, [1, 7, 300, 0, 60, 0, 0, 0, 1]);
        Assert.Equal(112, Count());
    }

    [Theory]
    [InlineData("\"CubeType\" \"0\" \"NewSkins\" \"1\"", "models/props/metal_box.mdl", 0)]
    [InlineData("\"SkinType\" \"1\" \"NewSkins\" \"1\"", "models/props/metal_box.mdl", 3)]
    [InlineData("\"CubeType\" \"1\" \"NewSkins\" \"1\"", "models/props/metal_box.mdl", 1)]
    [InlineData("\"CubeType\" \"2\" \"SkinType\" \"1\" \"NewSkins\" \"1\"", "models/props/reflection_cube.mdl", 1)]
    [InlineData("\"skin\" \"3\" \"NewSkins\" \"0\"", "models/props/reflection_cube.mdl", 0)]
    [InlineData("\"skin\" \"5\"", "models/props_underground/underground_weighted_cube.mdl", 0)]
    public void CubesLookAsTheMapSays(string keys, string model, int skin)
    {
        var e = EntityLump.Parse($$"""{ "classname" "prop_weighted_cube" {{keys}} }""").Entities[0];
        Assert.Equal(model, Portal2Pack.DefaultModel(e));
        Assert.Equal(skin, Portal2Pack.Skins(e)!.Value.Plain);
    }

    [Fact]
    public void TheNextMapIsNamedWhenItIsTime()
    {
        const string Leave = """{ "classname" "point_changelevel" "targetname" "@changelevel" }""";
        var l = Map(Leave + """{ "classname" "info_landmark_exit" "origin" "890 900 10" }""");
        Assert.All(Run(l, 0.2), o => Assert.Null(o.Next));
        l.World.Input("@changelevel", "Changelevel", "sp_next");
        var next = Run(l, 0.2).Select(o => o.Next).OfType<MapLogic.NextMap>().First();
        Assert.Equal("sp_next", next.Map);
        Assert.Equal([890f, 900, 10], next.Mark!);
        Assert.Equal([10f, 0, -10], next.Offset!);
        // There they stand as far from that map's own landmark; the exit's is another one.
        var there = Map("""{ "classname" "info_landmark_exit" "origin" "1 1 1" } { "classname" "info_landmark_entry" "origin" "100 0 50" }""", next);
        Assert.Equal([110f, 0, 40], there.Describe().Arrive!);

        var bare = Map(Leave);
        bare.World.Input("@changelevel", "ChangeLevel", "sp_next");
        next = Run(bare, 0.2).Select(o => o.Next).OfType<MapLogic.NextMap>().First();
        Assert.Equal(("", null), (next.Landmark, next.Mark)); // the next map's own start
    }
}
