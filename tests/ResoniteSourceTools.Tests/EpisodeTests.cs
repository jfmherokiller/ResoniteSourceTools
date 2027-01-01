using System.Numerics;
using SourceEntities;
using SourceGltf;
using SourceImport;
using SourcePack.HalfLife2;
using SourcePacks.Logic;

/// <summary>Found in Lost Coast and the two episodes (owner, 2027-01-01: "heres more maps from other hl2 games").</summary>
public class EpisodeTests
{
    static string E(string cls, string name, params string[] more) =>
        $"{{\n\"classname\" \"{cls}\"\n\"targetname\" \"{name}\"\n" + string.Concat(more.Chunk(2).Select(p => $"\"{p[0]}\" \"{p[1]}\"\n")) + "}\n";
    static LogicWorld World(string map, LogicOptions? options = null) { var w = new LogicWorld(EntityLump.Parse(map), MapLogicData.PacksOf(["hl2"]), options); w.Start(); return w; }

    static readonly LogicOptions Walks = new() { Sequence = (_, s) => s is "ACT_RUN" or "ACT_WALK" ? new SequenceInfo(1, true, new(s == "ACT_RUN" ? 200 : 80, 0, 0), 0) : s == "ACT_IDLE" ? new SequenceInfo(1, true, default, 0) : null };

    /// <summary>follow_alyx of ep1_citadel_01 names her class.</summary>
    [Fact]
    public void AlyxFollowsUntilAScriptWantsHer()
    {
        var w = World(E("npc_alyx", "alyx", "model", "models/alyx.mdl", "origin", "0 0 0") + E("ai_goal_follow", "follow", "actor", "npc_alyx", "SearchType", "1", "Formation", "6", "StartActive", "0"), Walks);
        var alyx = (CharacterLogic)w.Find("alyx")!.Logic!;
        void Player(float x, double seconds) { for (var t = 0.0; t < seconds; t += 0.05) { w.Watchers.Clear(); w.Watchers.Add((w.Player, new(x, 0, 0), new(x, 0, 64), default)); w.RunFor(0.05); } }
        Player(1000, 1);
        Assert.Equal(0, alyx.Position.X);
        w.Input("follow", "Activate");
        Player(1000, 1);
        Assert.Equal("ACT_RUN", alyx.Sequence, true);
        Player(1000, 9);
        Assert.InRange(alyx.Position.X, 830, 900); // not into the player
        Assert.Equal("ACT_IDLE", alyx.Sequence, true);
        var stood = alyx.Position.X;
        Player(stood + 150, 2);
        Assert.Equal(stood, alyx.Position.X); // near enough
        w.Input("follow", "Deactivate");
        Player(3000, 2);
        Assert.Equal(stood, alyx.Position.X);
    }

    /// <summary>d2_lostcoast: cannister_1 is shot from the gun in an arc; the ones at the gun lie there from the start and wait to be opened.</summary>
    [Fact]
    public void CanistersComeDown()
    {
        var w = World(E("env_headcrabcanister", "one", "origin", "3000 0 0", "angles", "-70 180 0", "FlightTime", "4", "LaunchPositionName", "gun", "spawnflags", "270336", "OnImpacted", "hits,Add,1,0,-1", "OnLaunched", "hits,Add,10,0,-1") + E("info_target", "gun", "origin", "0 0 500")
            + E("env_headcrabcanister", "lies", "origin", "9 9 9", "spawnflags", "118784", "OnOpened", "hits,Add,100,0,-1") + E("env_headcrabcanister", "sky", "angles", "-90 0 0", "FlightTime", "2", "FlightSpeed", "1000") + E("math_counter", "hits"));
        var (one, lies, sky) = ((CanisterLogic)w.Find("one")!.Logic!, (CanisterLogic)w.Find("lies")!.Logic!, (CanisterLogic)w.Find("sky")!.Logic!);
        Assert.Equal((false, true, false), (one.Visible, lies.Visible, sky.Visible));
        w.Input("one", "FireCanister");
        w.Input("sky", "FireCanister");
        w.RunFor(0.001);
        Assert.True(Vector3.Distance(one.Position, new(0, 0, 500)) < 5);
        Assert.True(Vector3.Distance(sky.Position, new(0, 0, 2000)) < 5);
        w.RunFor(2);
        Assert.Equal(1500, one.Position.X, 5f);
        Assert.InRange(one.Position.Z, 800, 2500); // up first
        w.RunFor(1.9);
        Assert.True(Vector3.Distance(one.Position, new(3000, 0, 0)) < 400);
        Assert.InRange(one.Angles.X, -45, -40); // nose down; the engine only takes the height of its direction for the arc
        w.Input("lies", "OpenCanister");
        w.RunFor(3);
        Assert.Equal("111", w.Find("hits")!.Logic!.State["value"]);
        Assert.Null(w.Find("one"));
        Assert.Equal(Vector3.Zero, sky.Position);
        Assert.Equal("open", lies.Sequence);
        Assert.Equal(1, w.Particles.Count(p => p.Entity.Name == "one" && p.Effect == CanisterLogic.Blast));
    }

    /// <summary>ep1_citadel_00: the van can't be entered until Dog has thrown it over the gate, and lets you out at the end of the ride.</summary>
    [Fact]
    public void YouRideInTheVan()
    {
        var w = World(E("npc_furniture", "shotput", "model", "models/ghostanim_van.mdl") + E("prop_vehicle_choreo_generic", "van", "model", "models/van.mdl", "VehicleLocked", "1", "PlayerOn", "count,Add,1,0,-1", "PlayerOff", "count,Add,10,0,-1", "PlayerOn", "van,Lock,,0.1,-1")
            + E("math_counter", "count") + E("logic_auto", "", "OnMapSpawn", "van,SetParent,shotput,0,-1", "OnMapSpawn", "van,SetParentAttachment,attachment_van,0.1,-1"));
        w.RunFor(1);
        var van = (PodLogic)w.Find("van")!.Logic!;
        void Do(string input) { w.Input("van", input); w.RunFor(0.3); }
        Do("Use");
        Assert.False(van.On);
        Do("Unlock");
        Do("Use");
        Assert.True(van.On);
        Assert.Equal("1", w.Find("count")!.Logic!.State["value"]);
        w.RunFor(5);
        Assert.True(van.On);
        Do("Unlock");
        Assert.True(van.On);
        w.RunFor(1);
        Assert.False(van.On);
        Assert.True(van.Landing);
        Assert.Equal("11", w.Find("count")!.Logic!.State["value"]);
    }

    /// <summary>ep1_citadel_00: vortigaunts come and go through a value of their materials.</summary>
    [Fact]
    public void VortigauntsBendOutOfSight()
    {
        var w = World(E("npc_vortigaunt", "vort", "model", "models/vortigaunt_blue.mdl") + E("material_modify_control", "warp", "parentname", "vort", "materialName", "models/v.vmt", "materialVar", "$WARPPARAM")
            + E("material_modify_control", "glow", "parentname", "vort", "materialName", "models/v.vmt", "materialVar", "$SELFILLUMTINT"));
        void Do(string who, string input, string value, double time) { w.Input(who, input, value); w.RunFor(time); }
        Do("glow", "StartFloatLerp", "0 1 1 0", 2);
        Do("warp", "SetMaterialVar", "1", 0.1);
        Do("warp", "StartFloatLerp", "0 1 2 0", 0.8);
        Assert.True(w.Find("vort")!.Drawn);
        w.RunFor(0.4);
        Assert.False(w.Find("vort")!.Drawn);
        Do("warp", "StartFloatLerp", "1 0 1 0", 0.6);
        Assert.True(w.Find("vort")!.Drawn);
        Assert.DoesNotContain(w.Trace, t => t.Kind == TraceKind.Unhandled);
    }

    [Fact]
    public void ACyclerPlaysWhatItIsTold()
    {
        var w = World(E("cycler", "c", "model", "a.mdl"));
        w.Input("c", "SetSequence", "gordon_grab_1");
        w.RunFor(0.1);
        Assert.Equal("gordon_grab_1", ((IAnimatedLogic)w.Find("c")!.Logic!).Sequence);
    }

    /// <summary>Moving the player while nobody was there never ended, and took Resonite along.</summary>
    [Fact]
    public void WhoeverComesLaterIsMovedThen()
    {
        var l = new MapLogic(new(["hl2"], [.. EntityLump.Parse(E("point_teleport", "send", "target", "!player", "origin", "1 2 3") + E("logic_auto", "", "OnMapSpawn", "send,Teleport,,0,-1")).Entities.Select(e => e.KeyValues.SelectMany(k => new[] { k.Key, k.Value }).ToArray())], [], []));
        l.Describe();
        for (var i = 0; i < 10; i++) Assert.Empty(l.Step(new(0.1, [], [])).Jumps);
        Assert.Equal([1, 2, 3], Assert.Single(l.Step(new(0.1, [[7, 0, 0, 0]], [])).Jumps).To);
        Assert.Empty(l.Step(new(0.1, [[7, 0, 0, 0]], [])).Jumps);
    }

    /// <summary>d2_lostcoast: the monastery's doors fly off their hinges.</summary>
    [Fact]
    public void DoorsComeLoose()
    {
        var lump = LooseStatics.With(EntityLump.Parse(E("prop_door_rotating", "doors", "model", "models/door.mdl", "origin", "10 20 30", "angles", "0 90 0", "skin", "2") + E("phys_convert", "convert", "target", "doors")), null, [LooseStatics.Gibs]);
        Assert.Equal(3, lump.Entities.Count);
        Assert.True(GltfExporter.IsLoose(lump.Entities[2]));
        var w = new LogicWorld(lump, MapLogicData.PacksOf(["hl2"]), null);
        w.Start();
        Assert.Single(w.Entities, e => !e.Removed && e.ClassName.StartsWith("prop_"));
        w.Input("convert", "ConvertTarget");
        w.RunFor(0.1);
        var door = Assert.Single(w.Entities, e => !e.Removed && e.ClassName.StartsWith("prop_"));
        Assert.Equal(("prop_physics", "doors", "10 20 30", "2"), (door.ClassName, door.Name, door.Get("origin"), door.Get("skin")));
    }

    [Fact]
    public void ClearBrushesShowWhenTheyAreTold()
    {
        var w = World(E("func_rotating", "spin", "model", "*1", "rendermode", "2", "renderamt", "0") + E("func_brush", "other", "model", "*2", "rendermode", "2", "renderamt", "0") + E("logic_relay", "on", "OnTrigger", "spin,Alpha,30,0,-1"));
        Assert.Equal((false, true), (w.Find("spin")!.Drawn, w.Find("other")!.Drawn)); // the other one isn't even in the file
        w.Input("on", "Trigger");
        w.RunFor(0.1);
        Assert.True(w.Find("spin")!.Drawn);
    }

    [Fact]
    public void ThePlayersHealthIsWhatTheMapSaid()
    {
        var w = World(E("logic_playerproxy", "proxy", "PlayerHealth", "is,SetValueCompare,,0,-1") + E("logic_compare", "is", "CompareValue", "72", "OnEqualTo", "same,Add,1,0,-1") + E("math_counter", "same") + E("prop_dynamic", "gone", "model", "a.mdl") + E("env_entity_dissolver", "d"));
        w.Input("proxy", "RequestPlayerHealth");
        w.RunFor(0.1);
        Assert.Equal("0", w.Find("same")!.Logic!.State["value"]);
        w.Input("proxy", "SetPlayerHealth", "72");
        w.Input("proxy", "RequestPlayerHealth");
        w.Input("d", "Dissolve", "gone");
        w.RunFor(1.5);
        Assert.Equal("1", w.Find("same")!.Logic!.State["value"]);
        Assert.Null(w.Find("gone"));
    }
}
