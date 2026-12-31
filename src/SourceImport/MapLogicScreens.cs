using System.Numerics;
using SourcePack.Base;
using SourcePacks.Logic;

namespace SourceImport;

// Screens that show what a camera on the map films. The host draws both; it films only while somebody is near a screen that shows it, because every camera draws the
// scene once more.
public sealed partial class MapLogic
{
    /// <summary>What a point_camera films, in Source units and axes.</summary>
    /// <param name="Fov">Degrees across; the picture is square.</param>
    public sealed record Film(int E, float[] At, float[] Forward, float[] Up, float Fov);

    const float ScreenReach = 3000;

    readonly Dictionary<Tracked, int> shows = [];
    readonly Dictionary<int, SimEntity> cameras = [];
    readonly Dictionary<int, float> filming = [];

    static int OnScreen(MonitorLogic m) => m.Camera?.Source?.Index ?? -1;

    /// <summary>All cameras that some screen may show, and the screens with their camera (-1 = none).</summary>
    (Film[] Films, int[][] Screens) DescribeScreens()
    {
        foreach (var t in tracked.Values) if (t.Sim.Logic is MonitorLogic m) shows[t] = OnScreen(m);
        if (shows.Count == 0) return ([], []);
        // Unless the map switches screens over, only the cameras they start with matter.
        var switches = world.Entities.Any(e => e.Connections.Any(c => c.Input.Equals("SetCamera", StringComparison.OrdinalIgnoreCase)));
        foreach (var e in world.Entities) if (e is { Logic: CameraLogic, Source: { } source } && (switches || shows.ContainsValue(source.Index))) cameras[source.Index] = e;
        static float[] V(Vector3 v) => [v.X, v.Y, v.Z];
        return ([.. cameras.Select(c => (c.Key, Turn: Rotation(c.Value.Vector("angles")), c.Value)).Select(c => new Film(c.Key, V(c.Value.Vector("origin")), V(Vector3.Transform(Vector3.UnitX, c.Turn)), V(Vector3.Transform(Vector3.UnitZ, c.Turn)), (float)((CameraLogic)c.Value.Logic!).Fov))],
            [.. shows.Select(s => new[] { s.Key.Sim.Source!.Index, s.Value })]);
    }

    void UpdateScreens(Input input, Output o)
    {
        if (shows.Count == 0) return;
        foreach (var (t, was) in shows.ToList())
            if (t.Sim.Logic is MonitorLogic m && OnScreen(m) is var now && now != was) o.Screens.Add([t.Sim.Source!.Index, shows[t] = now]);
        foreach (var (index, camera) in cameras)
        {
            var logic = (CameraLogic)camera.Logic!;
            var fov = logic.On && !camera.Removed && shows.Any(s => s.Value == index && !s.Key.Sim.Removed && s.Key.Sim.Logic is MonitorLogic { On: true }
                && Now(s.Key).At is var at && input.Players.Any(p => Vector3.Distance(new(p[1], p[2], p[3]), at) < ScreenReach)) ? (float)logic.Fov : 0;
            if (filming.TryGetValue(index, out var before) ? MathF.Abs(before - fov) < 0.05f : fov == 0) continue;
            if (before > 0 != fov > 0) o.Log.Add($"{camera.Source} {(fov > 0 ? "films" : "stops filming")}");
            filming[index] = fov;
            o.Films.Add([index, fov]);
        }
    }

    /// <summary>Sounds near a microphone come out of its speaker as well.</summary>
    void Relay(SoundRequest r, Input input, Output o)
    {
        if (r.Entity.Logic is MicrophoneLogic) return;
        foreach (var mic in microphones)
        {
            if (mic.Removed || mic.Logic is not MicrophoneLogic logic) continue;
            if (r.Action == SoundAction.Play && (logic.Ear is not { } ear || Vector3.Distance(Origin(ear), new(Source(r.From is { Removed: false } from ? from : r.Entity).Map)) > logic.Range)) continue;
            Request(r with { Entity = mic, Channel = $"{r.Entity} {r.Channel}", From = logic.Speaker }, input, o);
        }
    }
}
