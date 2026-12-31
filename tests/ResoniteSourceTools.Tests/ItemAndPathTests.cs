using System.Numerics;
using SourceEntities;
using SourceFormats;
using SourceImport;
using SourcePack.HalfLife2;

/// <summary>Things taken by walking into them, and people who walk along path_corner (owner, Black Mesa's suit, 2026-12-31).</summary>
public sealed class ItemAndPathTests
{
    static MapLogic Map(string entities)
    {
        var bsp = MapWorldTests.World(MapWorldTests.Worldspawn + entities);
        return new(MapLogicData.Create(BspFile.Read(new MemoryStream(bsp)), EntityLump.Read(new MemoryStream(bsp)), ["bms"], _ => null) with { Nodes = [] });
    }

    static void Run(MapLogic l, double seconds, float x = 900, float y = 900) { for (var t = 0.0; t < seconds - 1e-9; t += 0.05) l.Step(new(0.05, [[0, x, y, 0]], [])); }

    static bool There(MapLogic l, string name) => l.World.Entities.Any(e => !e.Removed && e.Name == name);

    const string Suit = """
        { "classname" "point_template" "targetname" "maker" "Template01" "HEV" "spawnflags" "2" }
        { "classname" "item_suit" "targetname" "HEV" "origin" "0 0 10" "OnPlayerPickup" "gman,Kill,,0,-1" }
        { "classname" "info_target" "targetname" "gman" }
        """;

    [Fact]
    public void TheSuitIsTakenOnceItsContainerLetsItOut()
    {
        var l = Map(Suit);
        Run(l, 1, 0, 0); // standing in the empty container
        Assert.True(There(l, "gman"));
        Run(l, 0.2);
        l.World.Input("maker", "ForceSpawn");
        Run(l, 1);
        Assert.True(There(l, "HEV"));
        Assert.True(There(l, "gman"));
        Run(l, 0.3, 0, -65); // in front of it
        Assert.False(There(l, "HEV"));
        Assert.False(There(l, "gman"));
    }

    [Fact]
    public void OnlyWhatTheMapWaitsForIsTaken()
    {
        var l = Map("""
            { "classname" "item_battery" "targetname" "wired" "origin" "0 0 5" "OnPlayerPickup" "seen,Kill,,0,-1" }
            { "classname" "item_battery" "targetname" "plain" "origin" "0 0 5" }
            { "classname" "item_healthkit" "targetname" "upstairs" "origin" "0 0 200" "OnPlayerTouch" "seen,Kill,,0,-1" }
            { "classname" "info_target" "targetname" "seen" }
            """);
        Run(l, 0.5, 60, 0);
        Assert.True(There(l, "wired")); // too far for something this small
        Run(l, 0.5, 30, 0);
        Assert.False(There(l, "wired"));
        Assert.False(There(l, "seen"));
        Assert.True(There(l, "plain"));
        Assert.True(There(l, "upstairs"));
    }

    static string Corner(string name, string at, string more) => $$"""{ "classname" "path_corner" "targetname" "{{name}}" "origin" "{{at}}" {{more}} }""" + "\n";
    static CharacterLogic Who(MapLogic l) => (CharacterLogic)l.World.Find("who")!.Logic!;

    [Fact]
    public void PeopleWalkTheirPathFromTheStart()
    {
        var l = Map("""{ "classname" "npc_human_scientist" "targetname" "who" "target" "a" "origin" "0 0 0" }""" + "\n" + Corner("a", "160 0 0", "\"target\" \"b\"") + Corner("b", "160 160 0", "\"OnPass\" \"seen,Kill,,0,-1\"")
            + """{ "classname" "info_target" "targetname" "seen" }""");
        Run(l, 1);
        Assert.Equal(CharacterLogic.Walk, Who(l).Sequence);
        var plays = Who(l).Plays;
        Run(l, 2);
        Assert.InRange(Who(l).Position.Y, 40, 120); // past the corner
        Assert.Equal(plays, Who(l).Plays); // without starting the walk over
        Run(l, 2);
        Assert.False(There(l, "seen"));
        Assert.Equal(CharacterLogic.Idle, Who(l).Sequence);
        Assert.Equal(new Vector2(160, 160), new Vector2(Who(l).Position.X, Who(l).Position.Y));
    }

    [Fact]
    public void ARingIsWalkedForEverAndCanBeLeft()
    {
        var l = Map("""{ "classname" "npc_human_scientist" "targetname" "who" "target" "a" "origin" "0 0 0" }""" + "\n" + Corner("a", "80 0 0", "\"target\" \"b\"") + Corner("b", "0 0 0", "\"target\" \"a\"") + Corner("out", "0 400 0", ""));
        Run(l, 200);
        Assert.True(Who(l).Walking);
        l.World.Input("b", "SetNextPathCorner", "out");
        Run(l, 12);
        Assert.False(Who(l).Walking);
        Assert.Equal(400, Who(l).Position.Y);
    }

    [Fact]
    public void CornersInOnePlaceEndIt()
    {
        var l = Map("""{ "classname" "npc_human_scientist" "targetname" "who" "target" "a" "origin" "0 0 0" }""" + "\n" + Corner("a", "0 0 0", "\"target\" \"b\"") + Corner("b", "0 0 0", "\"target\" \"a\""));
        Run(l, 2);
        Assert.False(Who(l).Walking);
    }

    [Fact]
    public void ScannersFlyAndBirdsWait()
    {
        var l = Map("""{ "classname" "npc_cscanner" "targetname" "who" "target" "a" "origin" "0 0 300" }""" + "\n" + """{ "classname" "npc_crow" "targetname" "crow" "target" "a" "origin" "0 0 100" }""" + "\n" + Corner("a", "0 500 800", ""));
        Run(l, 3.5);
        Assert.InRange(Who(l).Position.Z, 350, 799);
        Assert.False(((CharacterLogic)l.World.Find("crow")!.Logic!).Walking);
        Run(l, 5);
        Assert.Equal(new Vector3(0, 500, 800), Who(l).Position);
    }
}
