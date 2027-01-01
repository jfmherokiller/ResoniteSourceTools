using System.Numerics;
using SourceImport;
using SourcePack.Portal2;

/// <summary>Portal's own things (testchmb_a_00, sent by the owner 2027-01-01).</summary>
public class PairTests
{
    static string P(string name, string origin, string angles, int two, int open = 0, string more = "") =>
        $$"""{ "classname" "prop_portal" "targetname" "{{name}}" "origin" "{{origin}}" "angles" "{{angles}}" "PortalTwo" "{{two}}" "Activated" "{{open}}" {{more}} }""" + "\n";
    static string Cube(string name, string origin, string more = "") => $$"""{ "classname" "prop_physics" "targetname" "{{name}}" "model" "models/props/metal_box.mdl" "origin" "{{origin}}" {{more}} }""" + "\n";
    static string Count(string name) => $$"""{ "classname" "math_counter" "targetname" "{{name}}" }""" + "\n";
    static MapLogic Map(string entities) => new(PhysicsTests.MapWith(entities) with { Packs = ["hl2", "portal"] });
    static string Value(MapLogic l, string counter) => l.World.Find(counter)!.Logic!.State["value"];

    static List<MapLogic.Output> Run(MapLogic l, double seconds, Vector3 player)
    {
        var all = new List<MapLogic.Output>();
        for (var i = 0; i < (int)Math.Round(seconds * 60); i++) all.Add(l.Step(new(1 / 60.0, [[7, player.X, player.Y, player.Z]], [])));
        return all;
    }

    [Fact]
    public void APortalLeadsToAnOpenOneOfTheOtherColour()
    {
        var l = Map(P("red", "0 0 54", "0 90 0", 1) + P("blue1", "500 0 54", "0 0 0", 0) + P("blue2", "900 0 54", "0 0 0", 0) + P("other", "0 900 54", "0 0 0", 0, 1, "\"LinkageGroupID\" \"3\""));
        int Of(string n) => l.World.Find(n)!.Source!.Index;
        // Only what is open is told.
        Assert.Equal((Of("other"), -1), Assert.Single(Run(l, 0.2, new(0, 500, 0)).SelectMany(o => o.Portals).Select(p => (p.E, p.To))));
        l.World.Input("red", "SetActivatedState", "1");
        Assert.Equal((Of("red"), -1), Assert.Single(Run(l, 0.2, new(0, 500, 0)).SelectMany(o => o.Portals).Select(p => (p.E, p.To))));
        l.World.Input("blue1", "SetActivatedState", "1");
        var told = Run(l, 0.2, new(0, 500, 0)).SelectMany(o => o.Portals).ToDictionary(p => p.E);
        Assert.Equal((Of("blue1"), Of("red"), true), (told[Of("red")].To, told[Of("blue1")].To, told[Of("red")].Walk));
        Assert.Equal((0, 1), (MathF.Round(told[Of("red")].Ahead[0]), MathF.Round(told[Of("red")].Ahead[1])));
        // As the second room of the first chamber does every five seconds.
        l.World.Input("blue1", "Fizzle");
        l.World.Input("blue2", "SetActivatedState", "1");
        told = Run(l, 0.2, new(0, 500, 0)).SelectMany(o => o.Portals).ToDictionary(p => p.E);
        Assert.Equal((Of("blue2"), false), (told[Of("red")].To, told[Of("blue1")].Open));
        Assert.Empty(Run(l, 1, new(0, 500, 0)).SelectMany(o => o.Portals));
    }

    [Fact]
    public void PeopleWhoWentThroughAreCounted()
    {
        var l = Map(P("red", "0 0 54", "0 0 0", 1, 1, "\"OnPlayerTeleportFromMe\" \"left,Add,1,0,-1\"") + P("blue", "900 0 54", "0 0 0", 0, 1, "\"OnPlayerTeleportToMe\" \"came,Add,1,0,-1\"") + Count("left") + Count("came"));
        Run(l, 0.3, new(30, 0, 0));
        Run(l, 0.3, new(930, 0, 0)); // the host took them there
        Assert.Equal(("1", "1"), (Value(l, "left"), Value(l, "came")));
        Run(l, 0.3, new(1500, 0, 0)); // and this is no way through
        Assert.Equal(("1", "1"), (Value(l, "left"), Value(l, "came")));
    }

    [Fact]
    public void AThrownCubeComesOutOfTheOtherOne()
    {
        // Into one that looks along +x, out of one that looks along +y.
        var l = Map(P("red", "0 0 100", "0 0 0", 1, 1) + P("blue", "900 0 100", "0 90 0", 0, 1) + Cube("box", "200 0 110"));
        Run(l, 0.02, new(0, 900, 0));
        l.World.Throws.Enqueue((l.World.Find("box")!, new Vector3(-500, 0, 150), Vector3.Zero));
        var at = Vector3.Zero;
        var through = false;
        foreach (var o in Run(l, 2, new(0, 900, 0)))
        {
            through |= o.Log.Any(x => x.Contains("went through"));
            foreach (var m in o.Moves) at = new Vector3(200, 0, 110) + new Vector3(m.T[0], m.T[1], m.T[2]);
        }
        Assert.True(through);
        Assert.InRange(at.X, 850, 950);
        Assert.InRange(at.Y, 60, 700); // went on the way it flew
    }

    [Fact]
    public void ASpawnerPutsItsCopiesWhereItIs()
    {
        // The pattern's cube lies 10 units beside its template, turned with the spawner.
        var l = Map(Cube("box", "10 0 300", "\"spawnflags\" \"8\"") + """{ "classname" "point_template" "targetname" "pattern" "Template01" "box" "origin" "0 0 300" "spawnflags" "3" }""" + "\n"
            + """{ "classname" "env_entity_maker" "targetname" "maker" "EntityTemplate" "pattern" "origin" "500 600 300" "angles" "0 90 0" }""" + "\n");
        Run(l, 0.1, new(0, 900, 0));
        l.World.Input("maker", "ForceSpawn");
        var all = Run(l, 0.2, new(0, 900, 0));
        var copy = Assert.Single(all.SelectMany(o => o.Copies))[0];
        var moved = all.SelectMany(o => o.Moves).Last(m => m.E == copy).T;
        Assert.Equal((500, 610, 300), (MathF.Round(10 + moved[0]), MathF.Round(moved[1]), MathF.Round(300 + moved[2])));
    }

    [Fact]
    public void AFizzlerIsPartOfPortal() => Assert.IsType<FizzlerLogic>(Map("""{ "classname" "trigger_portal_cleanser" "targetname" "f" "model" "*1" "spawnflags" "64" }""").World.Find("f")!.Logic);
}
