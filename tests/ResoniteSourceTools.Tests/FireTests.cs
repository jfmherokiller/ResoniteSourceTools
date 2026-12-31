using SourceImport;
using SourcePack.Base;
using SourcePacks.Logic;

/// <summary>env_fire: which effect it is, how long it burns, and how it spreads.</summary>
public sealed class FireTests
{
    static LogicWorld World(string entities)
    {
        var w = new LogicWorld(SourceEntities.EntityLump.Parse(entities), MapLogicData.PacksOf(["hl2"]), new LogicOptions());
        w.Start();
        return w;
    }

    static bool Burns(LogicWorld w, string name) => w.Find(name)?.Logic is FireLogic { Burning: true };

    [Theory]
    [InlineData("32", "13", "env_fire_tiny_smoke")]
    [InlineData("64", "2", "env_fire_small")]
    [InlineData("100", "0", "env_fire_medium_smoke")]
    [InlineData("300", "0", "env_fire_large_smoke")]
    public void HeightPicksTheEffect(string size, string flags, string effect) =>
        Assert.Equal(effect, EngineEffects.Name("env_fire", k => k == "firesize" ? size : k == "spawnflags" ? flags : null));

    [Fact]
    public void BurnsUntilItsFuelIsGoneOrForEver()
    {
        var w = World("""
            { "classname" "env_fire" "targetname" "short" "spawnflags" "132" "health" "3" "OnExtinguished" "later,StartFire,,0,-1" }
            { "classname" "env_fire" "targetname" "long" "spawnflags" "5" "health" "3" "origin" "900 0 0" }
            { "classname" "env_fire" "targetname" "later" "spawnflags" "1" "origin" "1800 0 0" }
            { "classname" "env_fire" "targetname" "off" "spawnflags" "4" "StartDisabled" "1" "origin" "2700 0 0" }
            """);
        Assert.Equal((true, true, false, false), (Burns(w, "short"), Burns(w, "long"), Burns(w, "later"), Burns(w, "off")));
        Assert.Equal(["env_fire_small_smoke", "env_fire_small_smoke"], w.Particles.Select(p => p.Effect));
        w.RunFor(4.2);
        Assert.Null(w.Find("short")); // "die permanently"
        Assert.True(Burns(w, "long") && Burns(w, "later"));
        w.Input("later", "Disable");
        w.RunFor(0.1);
        Assert.False(Burns(w, "later"));
        Assert.False(w.Particles.Last().Start);
    }

    /// <summary>bm_c1a1a: one fire is lit and a trail of small ones, 30 units apart, catches on from it.</summary>
    [Fact]
    public void SpreadsToWhatIsClose()
    {
        var trail = string.Concat(Enumerable.Range(1, 4).Select(i => $$"""{ "classname" "env_fire" "targetname" "t{{i}}" "spawnflags" "130" "ignitionpoint" "0" "health" "3" "firesize" "56" "fireattack" "2" "origin" "{{i * 28}} 0 0" }"""));
        var w = World(trail + """
            { "classname" "env_fire" "targetname" "first" "spawnflags" "130" "health" "4" "firesize" "72" "fireattack" "1" }
            { "classname" "env_fire" "targetname" "far" "spawnflags" "130" "ignitionpoint" "0" "origin" "0 300 0" }
            """);
        w.RunFor(3);
        Assert.False(Burns(w, "t1"));
        w.Input("first", "StartFire");
        w.RunFor(1.5);
        Assert.True(Burns(w, "t1"));
        Assert.False(Burns(w, "t4"));
        var reached = false;
        for (var t = 0; t < 100 && !reached; t++) { w.RunFor(0.1); reached = Burns(w, "t4"); }
        Assert.True(reached);
        Assert.False(Burns(w, "far"));
        w.RunFor(20);
        Assert.Null(w.Find("t4"));
    }
}
