using System.Numerics;
using SourcePacks;
using SourcePacks.Logic;

namespace SourcePack.HalfLife2;

/// <summary>
/// Helicopters, gunships and dropships (cbasehelicopter.cpp, ai_trackpather.cpp): they hang in the air with their engine running and fly along path_tracks when the map says so. They hunt and
/// shoot nobody, and don't lean into their turns.
/// </summary>
public sealed partial class CharacterLogic
{
    /// <summary>Class → model, sound of its engine, units/s at most.</summary>
    static readonly Dictionary<string, (string Model, string Engine, float Speed)> Aircraft = new(StringComparer.OrdinalIgnoreCase)
    {
        ["npc_helicopter"] = ("models/combine_helicopter.mdl", "NPC_AttackHelicopter.Rotors", 60 * 17.6f),
        ["npc_combinegunship"] = ("models/gunship.mdl", "NPC_CombineGunship.RotorSound", 60 * 17.6f),
        ["npc_combinedropship"] = ("models/combine_dropship.mdl", "NPC_CombineDropship.RotorLoop", 35 * 17.6f),
    };
    public static string[] AircraftClasses => [.. Aircraft.Keys];
    public static string? AircraftModel(string className) => Aircraft.TryGetValue(className, out var a) ? a.Model : null;

    const int LoudRotors = 0x10000;
    const float AircraftPull = 500;
    bool IsAircraft => Aircraft.ContainsKey(Self.ClassName);
    string Engine => Self.ClassName.Equals("npc_helicopter", StringComparison.OrdinalIgnoreCase) && Flag(LoudRotors) ? "NPC_AttackHelicopter.RotorsLoud" : Aircraft[Self.ClassName].Engine;
    float top;
    bool atOnce; // MoveTopSpeed: no time to gather speed
    SimEntity? last, aim;

    void StartEngine()
    {
        top = Aircraft[Self.ClassName].Speed;
        if (Visible) Play("engine", Engine);
    }

    bool AircraftInput(string input, InputData d)
    {
        if (!IsAircraft) return false;
        switch (input.ToLowerInvariant())
        {
            case "flytospecifictrackviapath" or "flytopathtrack":
                if (d.Value.Text is { Length: > 0 } name && World.Find(name, d.Activator, Self).FirstOrDefault() is { } goal) FlyTracks(goal);
                return true;
            case "settrack": last = d.Value.Text is { Length: > 0 } track ? World.Find(track, d.Activator, Self).FirstOrDefault() : null; return true;
            case "movetopspeed":
                atOnce = true;
                if (aim is { } on) FlyTracks(on);
                return true;
            case "movespecifiedspeed":
                if (d.Value.AsFloat is > 0 and var v) { (top, atOnce) = (v, true); if (aim is { } to) FlyTracks(to); }
                return true;
            case "enablerotorsound": Play("engine", Engine); return true;
            case "disablerotorsound": StopSound("engine"); return true;
            // Hunting, shooting and wind.
            case "activate" or "startpatrol" or "stoppatrol" or "gunon" or "gunoff" or "missileon" or "missileoff" or "enablerotorwash" or "disablerotorwash" or "startbreakablemovement" or "stopbreakablemovement"
                or "choosefarthestpathpoint" or "choosenearestpathpoint" or "enabledeadlyshooting" or "disabledeadlyshooting" or "startnormalshooting" or "startlongcycleshooting" or "startcontinuousshooting"
                or "startfastshooting" or "enablepathvisibilitytests" or "disablepathvisibilitytests" or "becomeindestructible" or "startdefaultbehavior" or "startbullrushbehavior" or "omniscienton" or "omniscientoff"
                or "blindfireon" or "blindfireoff" or "setpenetrationdepth" or "setdockingbone":
                return true;
        }
        return false;
    }

    /// <summary>CAI_TrackPather::MoveToTrackPoint: from the nearest point of the same path to the one asked for, one after the other.</summary>
    void FlyTracks(SimEntity goal)
    {
        var way = Tracks(goal);
        aim = goal;
        var speed = top;
        Effect("flies", $"to {goal} over {way.Count} points");
        FlyThrough([.. way.Select(t => t.Vector("origin"))], speed, atOnce ? speed : Speed(), false, i =>
        {
            last = way[i];
            World.FireOutput(way[i], "OnPass", IoValue.Void, Self);
        }, () => aim = null, AircraftPull);
        atOnce = false;
    }

    List<SimEntity> Tracks(SimEntity goal)
    {
        SimEntity? Next(SimEntity t, string key) => t.Get(key) is { Length: > 0 } n ? World.Find(n) : null;
        // Everything joined to the goal, whichever way the map drew it, and how to get there from each.
        var all = World.Entities.Where(e => !e.Removed && e.ClassName.Equals("path_track", StringComparison.OrdinalIgnoreCase)).ToList();
        var next = new Dictionary<SimEntity, List<SimEntity>>();
        void Join(SimEntity a, SimEntity b) { (next.TryGetValue(a, out var l) ? l : next[a] = []).Add(b); }
        foreach (var t in all) foreach (var key in new[] { "target", "altpath" }) if (Next(t, key) is { } n) { Join(t, n); Join(n, t); }
        var onward = new Dictionary<SimEntity, SimEntity?> { [goal] = null };
        var queue = new Queue<SimEntity>([goal]);
        while (queue.TryDequeue(out var t)) foreach (var n in next.GetValueOrDefault(t) ?? []) if (onward.TryAdd(n, t)) queue.Enqueue(n);

        var here = Position;
        var start = last is { Removed: false } l && onward.ContainsKey(l) ? l : onward.Keys.MinBy(t => Vector3.DistanceSquared(t.Vector("origin"), here))!;
        var way = new List<SimEntity>();
        for (SimEntity? t = start; t is not null; t = onward[t]) way.Add(t);
        // Not back to one it has passed already or hangs beside.
        if (way.Count > 1 && (ReferenceEquals(way[0], last) || Vector3.Dot(way[1].Vector("origin") - way[0].Vector("origin"), here - way[0].Vector("origin")) > 0)) way.RemoveAt(0);
        return way;
    }
}
