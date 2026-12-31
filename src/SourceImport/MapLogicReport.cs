using System.Globalization;
using System.Numerics;
using SourceFormats;
using SourcePack.Base;
using SourcePacks.Logic;

namespace SourceImport;

/// <summary>
/// What a test run needs to find bugs: everything the map does and where players are (<see cref="Output.Report"/>), and checks that the host shows what the logic
/// means (<see cref="Output.Log"/>, "CHECK: ..."), each said when it starts and when it's over.
/// </summary>
public sealed partial class MapLogic
{
    const float Tolerance = 4;    // units a part may be off
    const double Patience = 1.5;  // seconds something has to be wrong
    const double Stuck = 60;
    const int Repeats = 10, MostParts = 20;

    sealed class Watched
    {
        public Vector3 At;
        public double Falling, Wrong, Still, Boarded;
        public bool Fell, Told, ToldStill;
        public int On = -1, Last = -1;
        public double Left = double.NegativeInfinity;
        public Vector3 VehicleAt;
    }

    readonly Dictionary<int, Watched> passengers = [];
    readonly Dictionary<string, int> said = new(StringComparer.Ordinal);
    readonly HashSet<int> misplaced = [];
    /// <summary>Entities whose place only the host knows: they hang on bones, or drive although the map hooked them to something.</summary>
    readonly HashSet<Tracked> unsure = [];
    List<Ride>? boxes;
    double nextPlaces, nextSpeed = 30, slowest, slowestStep, stepTime;
    int updates, moved;

    static string At(Vector3 v) => string.Create(CultureInfo.InvariantCulture, $"{v.X:0} {v.Y:0} {v.Z:0}");
    string Called(int entity) => tracked.TryGetValue(entity, out var t) ? $"{t.Sim.Source}" : $"#{entity}";
    readonly GapList gaps = new();
    readonly HashSet<string> gapsNoted = new(StringComparer.Ordinal);
    int kinds;

    /// <summary>Effects the host shows, or that need nothing shown. All others end up in the coverage list.</summary>
    static readonly string[] Shown = ["scene.speak", "scene.starts", "teleport", "changelevel", "train.", "sound", "estimated", "animation", "areaportal", "brush", "physics", "ShowSprite", "HideSprite", "collision", "rotate", "visible"];

    void NoteGaps(Output o)
    {
        void Gap(string kind, string name, string example)
        {
            gaps.Add(kind, name, example);
            if (gapsNoted.Add($"{kind} {name}")) kinds++;
        }
        foreach (var e in world.Trace)
            if (e.Kind == TraceKind.Unhandled) Gap("input", $"{ClassOf(e.Entity)}.{e.Name}", e.ToString().Trim());
            else if (e.Kind == TraceKind.Effect && !Shown.Any(s => e.Name.StartsWith(s, StringComparison.Ordinal))) Gap("effect", e.Name, e.ToString().Trim());
            else if (e.Kind == TraceKind.Rejected) Gap("rejected input", $"{ClassOf(e.Entity)}.{e.Name}", e.ToString().Trim());
        foreach (var line in o.Log.Where(l => l.StartsWith("CHECK", StringComparison.Ordinal) && !l.EndsWith("back in place", StringComparison.Ordinal))) gaps.AddWarning(line);
    }

    /// <summary>"#12 func_door 'name'" or "func_door 'name'" → func_door.</summary>
    static string ClassOf(string entity) => entity.Split(' ').FirstOrDefault(p => p.Length > 0 && p[0] is not ('#' or '\'')) ?? entity;

    void Check(Output o, string text) => o.Log.Add($"CHECK: {text}");

    /// <summary>Before the step: what the host shows is what the last step left.</summary>
    void CheckHost(Input input, Output o)
    {
        foreach (var part in input.Places ?? [])
        {
            var index = (int)part[0];
            if (!tracked.TryGetValue(index, out var t) || t.Sim.Removed || Chain(t).Any(up => unsure.Contains(up) || loose.TryGetValue(up, out var l) && l.Holder is not null)) continue;
            var (want, _) = Now(t);
            var got = new Vector3(part[1], part[2], part[3]);
            var off = Vector3.Distance(want, got);
            if (off > Tolerance ? misplaced.Count < MostParts && misplaced.Add(index) : misplaced.Remove(index))
                Check(o, off > Tolerance ? $"{Called(index)} is at {At(got)} but belongs at {At(want)}, {off:0} units off" : $"{Called(index)} is back in place");
        }

        boxes ??= [.. Rides()];
        foreach (var gone in passengers.Keys.Where(k => input.Players.All(p => (int)p[0] != k)).ToList()) passengers.Remove(gone);
        foreach (var p in input.Players)
        {
            var id = (int)p[0];
            var at = new Vector3(p[1], p[2], p[3]);
            if (!passengers.TryGetValue(id, out var w)) { passengers[id] = new() { At = at }; continue; }
            var dt = Math.Max(input.Dt, 1e-3);

            // Aboard, as the host says; in a vehicle's box, as the logic sees it.
            var on = input.Aboard?.FirstOrDefault(a => a[0] == id) is { } a ? a[1] : -1;
            var within = boxes.FirstOrDefault(b => InBox(b, at));
            if (on != w.On)
            {
                o.Log.Add(on >= 0 ? $"player {id} boards {Called(on)} at {At(at)}" : $"player {id} leaves {Called(w.On)} at {At(at)}{(Seat(w.On, at) is { } seat ? $", {At(seat)} from its origin" : "")}, after {world.Time - w.Boarded:0} s");
                if (on >= 0) w.Boarded = world.Time; else (w.Last, w.Left) = (w.On, world.Time);
                (w.On, w.Still, w.ToldStill) = (on, 0, false);
            }
            var wrong = input.Aboard is null ? null
                : within is not null && on < 0 ? $"player {id} stands in {Called(within.E)} but isn't carried by it"
                : on >= 0 && Seat(on, at) is { } s && s.Length() > 1500 ? $"player {id} is carried by {Called(on)} from {s.Length():0} units away" : null;
            w.Wrong = wrong is null ? 0 : w.Wrong + dt;
            if (w.Wrong > Patience && !w.Told) { w.Told = true; Check(o, wrong!); }
            else if (wrong is null) w.Told = false;

            var speed = (at.Z - w.At.Z) / dt;
            var jumped = Vector3.Distance(at, w.At) > 400; // a teleport
            w.Falling = speed < -300 && !jumped ? w.Falling + dt : 0;
            if (w.Falling > 0.5 && !w.Fell && on < 0)
            {
                w.Fell = true;
                Check(o, $"player {id} is falling at {At(at)}{(world.Time - w.Left < 5 ? $", {world.Time - w.Left:0.0} s after leaving {Called(w.Last)}" : "")}");
            }
            else if (w.Falling == 0 && w.Fell) { w.Fell = false; o.Log.Add($"player {id} stopped falling at {At(at)}"); }

            if (on >= 0 && tracked.TryGetValue(on, out var vehicle))
            {
                var here = Now(vehicle).At;
                w.Still = Vector3.Distance(here, w.VehicleAt) < 0.5f ? w.Still + dt : 0;
                w.VehicleAt = here;
                if (w.Still == 0) w.ToldStill = false;
                if (w.Still > Stuck && !w.ToldStill)
                {
                    w.ToldStill = true;
                    var driver = Chain(vehicle).FirstOrDefault(c => c.Sim.Logic is TrackTrainLogic);
                    Check(o, $"{Called(on)} has stood still for {Stuck:0} s with player {id} aboard{(driver is null ? "" : $"; {driver.Sim.Source}: {string.Join(", ", driver.Sim.Logic!.State.Select(x => $"{x.Key} {x.Value}"))}")}");
                }
            }
            w.At = at;
        }
    }

    Vector3? Seat(int entity, Vector3 at) => tracked.TryGetValue(entity, out var t) && Now(t) is var (from, turn) ? Vector3.Transform(at - from, Quaternion.Conjugate(turn)) : null;

    bool InBox(Ride r, Vector3 at) => Seat(r.E, at) is { } s && s.X > r.Mins[0] && s.Y > r.Mins[1] && s.Z > r.Mins[2] && s.X < r.Maxs[0] && s.Y < r.Maxs[1] && s.Z < r.Maxs[2];

    /// <summary>After the step: the map's own events, and now and then where everybody is and how fast things run.</summary>
    void Tell(Input input, Output o, double milliseconds)
    {
        updates++;
        moved += o.Moves.Count;
        stepTime += milliseconds;
        slowestStep = Math.Max(slowestStep, milliseconds);
        slowest = Math.Max(slowest, input.Dt);
        if (!input.Report) return;
        foreach (var e in world.Trace)
        {
            var n = said[$"{e.Kind} {e.Entity}.{e.Name}"] = said.GetValueOrDefault($"{e.Kind} {e.Entity}.{e.Name}") + 1;
            if (n <= Repeats) o.Report.Add($"{e}{(n == Repeats ? " (not shown again)" : "")}");
        }
        if (world.Time >= nextPlaces)
        {
            nextPlaces = world.Time + 5;
            foreach (var (id, w) in passengers) o.Report.Add(string.Create(CultureInfo.InvariantCulture, $"{world.Time,8:0.000} player {id} at {At(w.At)}{(w.On >= 0 ? $" aboard {Called(w.On)}, seat {(Seat(w.On, w.At) is { } s ? At(s) : "?")}" : "")}"));
        }
        if (world.Time < nextSpeed) return;
        o.Report.Add(string.Create(CultureInfo.InvariantCulture, $"{world.Time,8:0.000} last 30 s: {updates / 30.0:0} updates/s, slowest {slowest * 1000:0} ms; logic {stepTime / updates:0.00} ms, slowest {slowestStep:0.0} ms; {moved / 30.0:0} moves/s{(physics is null ? "" : $"; physics {physicsTime / updates:0.00} ms, {physics.AwakeCount} of {loose.Count} loose things awake")}"));
        physicsTime = 0;
        (nextSpeed, updates, moved, stepTime, slowest, slowestStep) = (world.Time + 30, 0, 0, 0, 0, 0);
    }
}
