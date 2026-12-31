using System.Numerics;
using SourceFormats;
using SourceImport;

/// <summary>ai_script_conditions, which starts what is only worth showing to somebody who looks: Half-Life 2's officer and the man with the suitcases.</summary>
public class ConditionTests
{
    const string People = """
        { "classname" "generic_actor" "targetname" "joe" "origin" "300 0 0" "angles" "0 180 0" }
        { "classname" "info_target" "targetname" "swing" "origin" "0 300 40" }
        { "classname" "math_counter" "targetname" "yes" "max" "0" }
        { "classname" "math_counter" "targetname" "late" "max" "0" }
        { "classname" "math_counter" "targetname" "nobody" "max" "0" }
        """;

    /// <summary>With FGD defaults, then what the test wants.</summary>
    static MapLogic Map(string keys)
    {
        var bsp = MapWorldTests.World(MapWorldTests.Worldspawn + People + "\n{ \"classname\" \"ai_script_conditions\" \"targetname\" \"c\" \"PlayerActorFOV\" \"360\" \"PlayerTargetFOV\" \"360\" \"PlayerActorLOS\" \"2\" \"PlayerTargetLOS\" \"2\" \"ActorSeePlayer\" \"2\" "
            + "\"ActorSeeTarget\" \"2\" \"PlayerInVehicle\" \"2\" \"ActorInVehicle\" \"2\" \"PlayerBlockingActor\" \"2\" \"ScriptStatus\" \"2\" \"MinimumState\" \"1\" \"MaximumState\" \"3\" "
            + "\"OnConditionsSatisfied\" \"yes,Add,1,0,-1\" \"OnConditionsTimeout\" \"late,Add,1,0,-1\" \"NoValidActors\" \"nobody,Add,1,0,-1\" " + keys + " }\n");
        return new(MapLogicData.Create(BspFile.Read(new MemoryStream(bsp)), SourceEntities.EntityLump.Read(new MemoryStream(bsp)), ["hl2"], _ => null));
    }

    static string Value(MapLogic l, string counter) => l.World.Find(counter)!.Logic!.State.Values.First();

    static void Stand(MapLogic l, double seconds, Vector3 at, Vector3 look)
    {
        for (var t = 0.0; t < seconds - 1e-9; t += 0.05) l.Step(new(0.05, [[0, at.X, at.Y, at.Z]], []) { Views = [[0, at.X, at.Y, at.Z + 64, look.X, look.Y, look.Z]] });
    }

    static bool Happened(MapLogic l, string counter) => float.Parse(Value(l, counter), System.Globalization.CultureInfo.InvariantCulture) > 0;

    [Fact]
    public void WaitsForSomebodyNearWhoLooks()
    {
        var l = Map("\"StartDisabled\" \"1\" \"Actor\" \"joe\" \"PlayerActorProximity\" \"500\" \"PlayerActorLOS\" \"1\" \"PlayerActorFOV\" \"50\" \"PlayerActorFOVTrueCone\" \"1\"");
        Assert.True(l.Describe().Looks);
        Stand(l, 1, default, Vector3.UnitX);
        Assert.False(Happened(l, "yes")); // not switched on yet
        l.World.Input("c", "Enable");
        Stand(l, 1, default, Vector3.UnitY); // looks elsewhere
        Stand(l, 1, new(-300, 0, 0), Vector3.UnitX); // too far away
        Stand(l, 1, default, Vector3.Normalize(new(1, 0, 1))); // over his head
        Assert.False(Happened(l, "yes"));
        Stand(l, 0.5, default, Vector3.Normalize(new(1, 0.3f, 0)));
        Assert.True(Happened(l, "yes"));
        var once = Value(l, "yes");
        Stand(l, 2, default, Vector3.UnitX);
        Assert.Equal(once, Value(l, "yes"));
    }

    [Theory]
    [InlineData("\"target\" \"swing\" \"PlayerTargetProximity\" \"400\" \"PlayerTargetFOV\" \"30\"", false)] // looks the other way
    [InlineData("\"target\" \"swing\" \"PlayerTargetProximity\" \"400\" \"PlayerTargetFOV\" \"-30\"", true)] // which is just what this one wants
    [InlineData("\"target\" \"swing\" \"PlayerTargetProximity\" \"-200\"", true)] // farther away than that
    [InlineData("\"target\" \"swing\" \"PlayerTargetProximity\" \"-400\"", false)]
    [InlineData("\"Actor\" \"joe\" \"ActorSeePlayer\" \"1\"", true)]
    [InlineData("\"Actor\" \"joe\" \"ActorSeePlayer\" \"0\"", false)]
    [InlineData("\"Actor\" \"joe\" \"target\" \"swing\" \"ActorSeeTarget\" \"1\"", true)]
    [InlineData("\"Actor\" \"joe\" \"target\" \"swing\" \"ActorTargetProximity\" \"100\"", false)]
    [InlineData("\"Actor\" \"joe\" \"MinimumState\" \"3\"", false)] // nobody fights here
    [InlineData("\"RequiredTime\" \"5\"", false)]
    public void ChecksWhatTheMapAsksFor(string keys, bool met)
    {
        var l = Map(keys);
        Stand(l, 1, default, Vector3.UnitX);
        Assert.Equal(met, Happened(l, "yes"));
    }

    [Fact]
    public void GivesUpInTimeOrWithoutAnybody()
    {
        var l = Map("\"Actor\" \"joe\" \"PlayerActorProximity\" \"10\" \"MinTimeout\" \"2\"");
        Stand(l, 1.5, default, Vector3.UnitX);
        Assert.False(Happened(l, "late"));
        Stand(l, 1, default, Vector3.UnitX);
        Assert.True(Happened(l, "late") && !Happened(l, "yes"));
        l = Map("\"Actor\" \"ann\"");
        Stand(l, 1, default, Vector3.UnitX);
        Assert.True(Happened(l, "nobody") && !Happened(l, "yes"));
    }
}
