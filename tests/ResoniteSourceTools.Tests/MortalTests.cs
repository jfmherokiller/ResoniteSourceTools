using System.Numerics;
using SourceEntities;
using SourceImport;
using SourcePack.Base;
using SourcePack.HalfLife2;
using SourcePacks;
using SourcePacks.Logic;
using SourceGltf;

/// <summary>d1_canals_01a: the man at the grate (owner, 2027-01-01: "this npc cant run his next scene").</summary>
public class MortalTests
{
    static readonly PackSet Packs = PackSet.Create([new BasePack(), new HalfLife2Pack()]);
    static string E(string cls, string name, params string[] more) =>
        $"{{\n\"classname\" \"{cls}\"\n\"targetname\" \"{name}\"\n" + string.Concat(more.Chunk(2).Select(p => $"\"{p[0]}\" \"{p[1]}\"\n")) + "}\n";
    static LogicWorld World(string map)
    {
        var w = new LogicWorld(EntityLump.Parse(map), Packs, null);
        w.Start();
        return w;
    }
    static string Of(LogicWorld w, string name, string key) => w.Find(name)!.Logic!.State[key];
    const string Man = "man", Count = "count,Add,1,0,-1";
    static string Pipe => E("npc_citizen", Man, "origin", "500 0 0", "damagefilter", "nothing", "OnDeath", Count) + E("filter_activator_class", "nothing", "filterclass", "nothing") + E("math_counter", "count")
        + E("npc_bullseye", "aim", "origin", "520 0 40", "damagefilter", "nothing")
        + E("ai_relationship", "hate", "subject", "cop", "target", "aim", "disposition", "1", "rank", "99", "StartActive", "0")
        + E("ai_relationship", "mind", "subject", "cop", "target", Man, "disposition", "4", "rank", "99", "StartActive", "1");
    static string Cop => E("npc_metropolice", "cop", "origin", "0 0 0", "additionalequipment", "weapon_pistol");

    [Fact]
    public void AFilterKeepsSomebodyAliveUntilTheMapTakesItOff()
    {
        var w = World(Pipe);
        w.Input(Man, "SetHealth", "0");
        w.RunFor(0.5);
        Assert.Equal("0", Of(w, "count", "value"));
        w.Input(Man, "SetDamageFilter");
        w.Input(Man, "SetHealth", "0", 0.1);
        w.RunFor(0.5);
        Assert.Equal("1", Of(w, "count", "value"));
        Assert.Null(w.Find(Man)); // there is no clip of falling here
    }

    [Fact]
    public void ACopShootsWhoIsReadyToDieAndNobodyElse()
    {
        var w = World(Pipe + Cop + E("npc_citizen", "other", "origin", "480 20 0"));
        w.Input("hate", "ApplyRelationship");
        w.RunFor(3);
        Assert.Equal("0", Of(w, "count", "value"));
        w.Input(Man, "SetDamageFilter");
        w.Input(Man, "SetHealth", "1", 0.1);
        w.RunFor(2);
        Assert.Equal("1", Of(w, "count", "value"));
        Assert.Contains(w.Sounds, s => s.Sound == "Weapon_Pistol.NPC_Single");
        Assert.NotNull(w.Find("other"));
    }

    /// <summary>The script that kept him in his pose had him sit there scared after he was shot.</summary>
    [Fact]
    public void NobodyGetsUpAgain()
    {
        var map = E("npc_citizen", Man, "origin", "0 0 0", "model", "m.mdl") + E("scripted_sequence", "hold", "m_iszEntity", Man, "m_fMoveTo", "0", "m_iszPostIdle", "scared", "spawnflags", "352") + E("scripted_sequence", "again", "m_iszEntity", Man, "m_fMoveTo", "1", "origin", "300 0 0");
        var w = new LogicWorld(EntityLump.Parse(map), Packs, new LogicOptions { Sequence = (_, s) => s is "scared" or CharacterLogic.Collapse ? new(2, s == "scared", default, 0) : null });
        w.Start();
        w.Input("hold", "BeginSequence");
        w.RunFor(1);
        Assert.Equal("scared", Of(w, Man, "sequence"));
        w.Input(Man, "SetHealth", "0");
        w.Input("again", "BeginSequence", "", 0.5);
        w.RunFor(5);
        Assert.Equal((CharacterLogic.Collapse, "0 0 0"), (Of(w, Man, "sequence"), Of(w, Man, "at")));
        w.RunFor(30);
        Assert.Null(w.Find(Man));
    }

    [Fact]
    public void AnAssaultGoesPointByPointAndWaitsForItsCue()
    {
        var w = World(Cop + E("ai_goal_assault", "go", "actor", "cop", "rallypoint", "rally*", "AssaultCue", "1", "StartActive", "0") + E("math_counter", "count")
            + E("assault_rallypoint", "rally1", "origin", "200 0 0", "assaultpoint", "one", "OnArrival", Count)
            + E("assault_assaultpoint", "one", "origin", "400 0 0", "nextassaultpoint", "two", "spawnflags", "1", "OnArrival", Count) + E("assault_assaultpoint", "two", "origin", "400 300 0", "nevertimeout", "1", "angles", "0 180 0", "OnArrival", Count));
        w.RunFor(3);
        Assert.Equal("0 0 0", Of(w, "cop", "at"));
        w.Input("go", "Activate");
        w.RunFor(5);
        Assert.Equal(("200 0 0", "1"), (Of(w, "cop", "at"), Of(w, "count", "value")));
        w.Input("go", "BeginAssault");
        w.RunFor(6);
        Assert.Equal(("400 300 0", "3", "180"), (Of(w, "cop", "at"), Of(w, "count", "value"), Of(w, "cop", "yaw")));
    }

    [Fact]
    public void TheWayDownIsSeen()
    {
        static Vector3[] Box(Vector3 a, Vector3 b) => [.. Enumerable.Range(0, 8).Select(i => new Vector3((i & 1) == 0 ? a.X : b.X, (i & 2) == 0 ? a.Y : b.Y, (i & 4) == 0 ? a.Z : b.Z))];
        var body = new LimpBody([new([Box(new(-4, -4, 0), new(4, 4, 30))], 20, new(0, 0, 0), Quaternion.Identity), new([Box(new(-4, -4, 0), new(4, 4, 30))], 20, new(0, 0, 30), Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.2f))],
            [new(0, 1, new(0, 0, 30), Quaternion.Identity, new(-60), new(60))], [Box(new(-300, -300, -20), new(300, 300, 0))], []);
        var frames = Ragdolls.Falling(body, 1 / 30f)!;
        Assert.InRange(frames.Count, 10, 121);
        Assert.InRange(frames[0][1].At.Z, 28, 31);
        Assert.InRange(frames[^1][1].At.Z, 0, 10);
    }
}
