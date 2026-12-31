using System.Numerics;
using System.Text.Json;
using SourceEntities;
using SourceFormats;
using SourceImport;

namespace ResoniteSourceTools.Tests;

public class LadderTests
{
    /// <summary>A body that does what the host's character does: walks, falls, and goes where a ladder takes it.</summary>
    internal sealed class Body(MapLogic logic, Vector3 at, Func<Vector3, float> floor)
    {
        public Vector3 At = at, View = Vector3.UnitX, Move;
        public bool Jump, Holding;
        public Vector3 Velocity;
        public readonly List<string> Log = [];
        public readonly List<int[]> Switched = [];

        public Body Walk(double seconds, Vector3 view, float forward, float side = 0)
        {
            View = Vector3.Normalize(view);
            var facing = Vector3.Normalize(View with { Z = 0 });
            Move = facing * forward + new Vector3(facing.Y, -facing.X, 0) * side;
            for (var t = 0.0; t < seconds; t += 0.02) Step(facing);
            return this;
        }

        void Step(Vector3 facing)
        {
            const float Dt = 0.02f;
            var o = logic.Step(new(Dt, [[1, At.X, At.Y, At.Z]], []) { Walkers = [new(1, F(View), F(facing), F(Move), Jump)] });
            Log.AddRange(o.Log);
            Switched.AddRange(o.Ladders);
            foreach (var c in o.Climbs) (Holding, Velocity) = (c.On, c.Velocity is { } v ? new(v) : c.On ? default : Velocity);
            foreach (var j in o.Jumps) (At, Velocity) = (new(j.To), default);
            if (!Holding && At.Z <= floor(At)) Velocity = Move * 190;
            else if (!Holding) Velocity.Z -= 600 * Dt;
            At += Velocity * Dt;
            if (At.Z < floor(At)) At.Z = floor(At);
        }

        static float[] F(Vector3 v) => [v.X, v.Y, v.Z];
    }

    internal static MapLogic Logic(byte[] bsp, Func<MapLogicData, MapLogicData>? change = null)
    {
        var data = MapLogicData.Create(BspFile.Read(new MemoryStream(bsp)), EntityLump.Read(new MemoryStream(bsp)), ["hl2"], _ => null);
        return new(JsonSerializer.Deserialize<MapLogicData>(JsonSerializer.Serialize(change?.Invoke(data) ?? data))!);
    }

    // The ladder is at x = 100, its wall behind it; upstairs starts at x = 110.
    const string Line = """
        { "classname" "func_useableladder" "targetname" "l" "point0" "100 0 200" "point1" "100 0 4" "origin" "100 0 100" "OnPlayerGotOnLadder" "c,Add,1,0,-1" "OnPlayerGotOffLadder" "c,Add,100,0,-1" }
        { "classname" "math_counter" "targetname" "c" "max" "0" }
        { "classname" "info_ladder_dismount" "origin" "140 0 200" }
        { "classname" "info_ladder_dismount" "origin" "60 0 0" }
        { "classname" "info_ladder_dismount" "origin" "100 40 200" "target" "other" }
        """;

    static float Stairs(Vector3 p) => p.X > 118 && p.Z > 190 ? 200 : 0;
    static MapLogic Map(string entities, Func<MapLogicData, MapLogicData>? change = null) => Logic(MapWorldTests.World(MapWorldTests.Worldspawn + entities), change);

    [Fact]
    public void WalkingIntoALadderClimbsItAndStepsOffUpstairs()
    {
        var b = new Body(Map(Line), new(20, 0, 0), Stairs);
        b.Walk(0.7, new(1, 0, 0), 1);
        Assert.True(b.Holding);
        b.Walk(1.6, new(1, 0, 0), 1);
        Assert.False(b.Holding);
        Assert.True(b.At.Z >= 199 && b.At.X > 135, $"{b.At}");
        Assert.Contains(b.Log, l => l.Contains("takes hold of #1 func_useableladder"));
    }

    /// <summary>Upstairs is behind the climber: the step off turns nobody round, and whoever keeps walking must not go back on at once.</summary>
    [Fact]
    public void NobodyIsPutBackOnWhileStillWalking()
    {
        var b = new Body(Map("""
            { "classname" "func_useableladder" "point0" "100 0 200" "point1" "100 0 4" }
            { "classname" "info_ladder_dismount" "origin" "146 0 200" }
            """), new(120, 0, 0), Stairs);
        b.Walk(2, new(-1, 0, 0), 1);
        Assert.Single(b.Log, l => l.Contains("takes hold"));
    }

    [Fact]
    public void LookingDownClimbsDownAndLetsGoAtTheFloor()
    {
        var b = new Body(Map(Line), new(140, 0, 200), Stairs);
        b.Walk(0.4, new(-1, 0, -1), 1); // over the edge, looking down into the hatch
        Assert.True(b.Holding);
        b.Walk(2, new(-1, 0, -1), 1);
        Assert.False(b.Holding);
        Assert.InRange(b.At.Z, 0, 8);
        // Backwards goes down too, when looking up at it.
        b = new Body(Map(Line), new(80, 0, 0), Stairs);
        b.Walk(0.5, new(1, 0, 0.5f), 1);
        var high = b.At.Z;
        b.Walk(0.2, new(1, 0, 0.5f), -1);
        Assert.True(b.Holding && b.At.Z < high - 20, $"{high} {b.At}");
        // Nothing pressed: hangs on.
        var z = b.At.Z;
        b.Walk(1, new(1, 0, 0), 0);
        Assert.True(b.Holding && MathF.Abs(b.At.Z - z) < 1);
    }

    [Fact]
    public void JumpingLetsGoAndWalkingPastDoesNotTakeHold()
    {
        var b = new Body(Map(Line), new(80, 0, 0), Stairs);
        b.Walk(0.5, new(1, 0, 0), 1);
        b.Jump = true;
        b.Walk(0.1, new(-1, 0, 0), 0);
        Assert.False(b.Holding);
        Assert.True(b.At.X < 95, $"{b.At}");
        b = new Body(Map(Line), new(76, -100, 0), Stairs);
        b.Walk(1.2, new(0, 1, 0), 1);
        Assert.DoesNotContain(b.Log, l => l.Contains("takes hold"));
    }

    [Fact]
    public void ADisabledLadderHoldsNobodyUntilItIsEnabled()
    {
        var l = Map(Line.Replace("\"targetname\" \"l\"", "\"targetname\" \"l\" \"StartDisabled\" \"1\"") + """{ "classname" "logic_relay" "targetname" "r" "OnTrigger" "l,Enable,,0,-1" }""");
        Assert.False(Assert.Single(l.Describe().Ladders).On);
        var b = new Body(l, new(80, 0, 0), Stairs);
        b.Walk(0.3, new(1, 0, 0), 1);
        Assert.False(b.Holding);
        b.At = new(80, 0, 0);
        l.World.Input("r", "Trigger");
        b.Walk(0.4, new(1, 0, 0), 1);
        Assert.True(b.Holding);
        Assert.Equal([0, 1], Assert.Single(b.Switched));
    }

    [Fact]
    public void TwoEndPointsMakeOneLadder()
    {
        var l = Map("""
            { "classname" "func_ladderendpoint" "targetname" "top" "target" "base" "origin" "100 0 200" }
            { "classname" "func_ladderendpoint" "targetname" "base" "target" "top" "origin" "100 0 4" }
            """);
        Assert.Single(l.Describe().Ladders);
        Assert.True(new Body(l, new(80, 0, 0), Stairs).Walk(0.5, new(1, 0, 0), 1).Holding);
    }

    [Fact]
    public void BrushesAreClimbedOverTheTop()
    {
        var l = Map("", d => d with { Ladders = [[100, -16, 0, 102, 16, 200]] });
        // A ledge behind it, and the brush itself can't be walked through.
        var b = new Body(l, new(60, 5, 0), p => p.X > 104 ? 200 : 0);
        for (var i = 0; i < 150 && b.At.Z < 199; i++) { b.Walk(0.02, new(1, 0, 0), 1); if (b.At.Z < 198) b.At.X = MathF.Min(b.At.X, 86); }
        b.Walk(1, new(1, 0, 0), 1);
        Assert.True(b.At.X > 104 && b.At.Z >= 199, $"{b.At}\n{string.Join('\n', b.Log)}");
        Assert.Empty(Map(Line, d => d with { Ladders = [[900, -16, 0, 902, 16, 200]] }).Describe().Ladders.Skip(1)); // Half-Life 2 has no use for them
    }
}
