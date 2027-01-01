using SourceEntities;
using SourcePack.Base;
using SourcePack.HalfLife2;
using SourcePacks;
using SourcePacks.Logic;
using System.Numerics;

/// <summary>d1_trainstation_04 (owner, 2027-01-01: "you need to get "Hurt" by the metrocops and that is what triggers alyx").</summary>
public class BatonTests
{
    static readonly PackSet Packs = PackSet.Create([new BasePack(), new HalfLife2Pack()]);
    static string E(string cls, string name, params string[] more) =>
        $"{{\n\"classname\" \"{cls}\"\n\"targetname\" \"{name}\"\n" + string.Concat(more.Chunk(2).Select(p => $"\"{p[0]}\" \"{p[1]}\"\n")) + "}\n";
    const string Waits = "count,Add,1,0,-1";
    static string Cop(string name, params string[] more) => E("npc_metropolice", name, ["origin", "0 0 0", "additionalequipment", "weapon_stunstick", "squadname", "s", "OnStunnedPlayer", Waits, .. more]);

    static LogicWorld World(string map)
    {
        var w = new LogicWorld(EntityLump.Parse(map + E("math_counter", "count")), Packs, null);
        w.Start();
        return w;
    }

    static int HitsAfter(LogicWorld w, double seconds, Vector3 player)
    {
        for (var t = 0.0; t < seconds; t += 0.05)
        {
            w.Watchers.Clear();
            w.Watchers.Add((w.Player, player, player + new Vector3(0, 0, 64), Vector3.UnitX));
            w.RunFor(0.05);
        }
        return (int)double.Parse(w.Find("count")!.Logic!.State["value"]);
    }

    [Fact]
    public void TheyRunAndHitWhereTheMapWaitsForIt()
    {
        var w = World(Cop("cop"));
        Assert.Equal(0, HitsAfter(w, 1, new(600, 0, 0)));
        Assert.InRange(HitsAfter(w, 5, new(600, 0, 0)), 1, 4);
        Assert.Contains(w.Screen, s => s is FadeRequest { In: true });
        Assert.Contains(w.Screen, s => s is ShakeRequest);
    }

    [Theory]
    [InlineData("additionalequipment", "weapon_pistol")]
    [InlineData("OnStunnedPlayer", "")]
    public void OthersLeavePeopleAlone(string key, string value)
    {
        var cop = key == "OnStunnedPlayer" ? E("npc_metropolice", "cop", "origin", "0 0 0", "additionalequipment", "weapon_stunstick") : Cop("cop", key, value);
        var w = World(cop);
        Assert.Equal(0, HitsAfter(w, 5, new(50, 0, 0)));
        Assert.Equal("0 0 0", w.Find("cop")!.Logic!.State["at"]);
    }

    [Fact]
    public void AClosedDoorStopsThem()
    {
        var w = World(Cop("cop") + E("prop_door_rotating", "door", "origin", "100 -24 50", "angles", "0 0 0", "distance", "90", "speed", "400", "returndelay", "-1", "spawnflags", "8192"));
        Assert.Equal(0, HitsAfter(w, 3, new(300, 0, 0)));
        w.Input("door", "Open");
        Assert.InRange(HitsAfter(w, 5, new(300, 0, 0)), 1, 5);
    }

    [Fact]
    public void RelationshipsAndPostsCount()
    {
        string Hate(string active) => E("ai_relationship", "hate", "target", "!player", "subject", "cop*", "disposition", "1", "StartActive", active);
        var w = World(Cop("cop1") + Hate("0"));
        Assert.Equal(0, HitsAfter(w, 3, new(50, 0, 0)));
        w.Input("hate", "ApplyRelationship");
        var hits = HitsAfter(w, 3, new(50, 0, 0));
        Assert.InRange(hits, 1, 4);
        w.Input("hate", "RevertRelationship");
        Assert.Equal(hits, HitsAfter(w, 3, new(50, 0, 0)));
        Assert.Equal(0, HitsAfter(World(Cop("other") + E("npc_citizen", "cop9", "squadname", "s") + Hate("0")), 3, new(50, 0, 0))); // one of their squad is meant
        w = World(Cop("cop") + E("ai_goal_police", "post", "origin", "0 0 0", "policeradius", "64"));
        w.Input("cop", "SetPoliceGoal", "post");
        Assert.Equal(0, HitsAfter(w, 4, new(600, 0, 0)));
        Assert.InRange(HitsAfter(w, 4, new(110, 0, 0)), 1, 4);
    }
}
