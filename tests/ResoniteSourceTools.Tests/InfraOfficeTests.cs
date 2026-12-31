using System.Numerics;
using SourceEntities;
using SourceFormats;
using SourceGltf;
using SourceImport;
using SourcePack.HalfLife2;
using SourcePacks.Logic;

/// <summary>How INFRA begins (infra_c1_m1_office; owner's screenshots, 2026-12-31): seated in a meeting that starts when the boss sits down, and let out into the corridor.</summary>
public sealed class InfraOfficeTests
{
    const string Start = """
        { "classname" "info_player_start" "origin" "0 0 0" }
        { "classname" "prop_vehicle_choreo_generic" "targetname" "seat" "origin" "300 0 0" "angles" "0 270 0" }
        { "classname" "logic_auto" "OnMapSpawn" "seat,EnterVehicleImmediate,,0,-1" "OnMapSpawn" "sit,ForceNPCToActBusy,boss chair,0.01,-1" }
        { "classname" "infra_boss" "targetname" "boss" "origin" "100 0 0" }
        { "classname" "info_node_hint" "targetname" "chair" "origin" "200 0 0" "hinttype" "12" "hintactivity" "sit_down" "OnNPCStartedUsing" "talk,Trigger,,0,-1" }
        { "classname" "ai_goal_actbusy" "targetname" "sit" "OnNPCStartedEntry" "moved,Trigger,,0,-1" }
        { "classname" "logic_relay" "targetname" "moved" "spawnflags" "1" }
        { "classname" "logic_relay" "targetname" "talk" "OnTrigger" "view,SetTargetNode,n1,0,-1" "OnTrigger" "view,Enable,,0,-1" }
        { "classname" "point_viewcontrol" "targetname" "view" "pathlengthinseconds" "2" "teleportplayertoend" "1" "disableatend" "1" }
        { "classname" "point_viewcontrol_node" "targetname" "n1" "nextnode" "n2" "origin" "300 0 64" }
        { "classname" "point_viewcontrol_node" "targetname" "n2" "origin" "500 100 64" "angles" "0 90 0" }
        """;

    static MapLogic Map(string entities, params BusyAct[] acts)
    {
        var bsp = MapWorldTests.World(MapWorldTests.Worldspawn + entities);
        MapLogicData.Length L(string s, float seconds, bool loops, float x = 0) => new("models/characters/boss.mdl", s, seconds, loops, [x, 0, 0, 0]);
        return new(MapLogicData.Create(BspFile.Read(new MemoryStream(bsp)), EntityLump.Read(new MemoryStream(bsp)), ["hl2", "infra"], _ => null) with
            { Nodes = [], Acts = acts, Lengths = [L("act_idle", 1, true), L("act_walk", 1, true, 100), L("sitting", 1, true), L("sits", 1, false)] });
    }

    static List<MapLogic.Output> Run(MapLogic l, double seconds)
    {
        var all = new List<MapLogic.Output>();
        for (var t = 0.0; t < seconds - 1e-9; t += 0.05) all.Add(l.Step(new(0.05, [[0, 900, 900, 0]], [])));
        return all;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)] // without the animation the meeting must still go on
    public void TheMeetingBeginsAndLetsThePlayerOut(bool can)
    {
        var l = Map(Start, can ? [new BusyAct("sit_down", "sitting", "sits", null, 0, 0)] : []);
        var start = SkyRoom.PlayerStart(l.Data.Lump())!.Value;
        Assert.Equal((new Vector3(300, 0, 0), 270f), start);
        var jump = Assert.Single(Run(l, 1).SelectMany(o => o.Jumps));
        Assert.Equal([300f, 0, 0], jump.To);
        Assert.NotNull(l.World.Find("moved"));
        jump = Assert.Single(Run(l, 5).SelectMany(o => o.Jumps));
        Assert.Equal([500f, 100, 0], jump.To);
        Assert.Equal(90, jump.Yaw);
        Assert.Equal(can ? "sitting" : CharacterLogic.Idle, ((CharacterLogic)l.World.Find("boss")!.Logic!).Sequence);
    }

    [Fact]
    public void SchedulesSendPeopleAlongAPath()
    {
        var l = Map("""
            { "classname" "infra_boss" "origin" "0 0 0" }
            { "classname" "aiscripted_schedule" "targetname" "go" "schedule" "4" "m_iszEntity" "infra_boss" "goalent" "a" "m_flRadius" "50" }
            { "classname" "path_corner" "targetname" "a" "target" "b" "origin" "100 0 0" "OnPass" "passed,Kill,,0,-1" }
            { "classname" "path_corner" "targetname" "b" "origin" "100 100 0" "OnPass" "!activator,Kill,,0,-1" }
            { "classname" "info_target" "targetname" "passed" }
            """);
        var boss = l.World.Entities.Single(e => e.ClassName == "infra_boss");
        l.World.Input("go", "StartSchedule");
        Run(l, 1.5);
        Assert.Null(l.World.Find("passed"));
        Assert.InRange(((CharacterLogic)boss.Logic!).Position.Y, 20, 80);
        Run(l, 1);
        Assert.True(boss.Removed);
    }
}
