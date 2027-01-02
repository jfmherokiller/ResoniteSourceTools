using System.Globalization;
using System.Numerics;
using System.Text.Json;
using SourceImport;
using SourcePacks.Logic;

namespace ResoniteSourceTools.Tests;

/// <summary>Plays a real map's logic without Resonite. Started by scripts/replay.sh; does nothing in a normal test run.</summary>
public class MapReplay
{
    const double Step = 0.05;

    [Fact]
    public void Replay()
    {
        static string? Set(string name) => Environment.GetEnvironmentVariable("REPLAY_" + name) is { Length: > 0 } v ? v : null;
        static float[] Numbers(string s) => [.. s.Split(',').Select(x => float.Parse(x, CultureInfo.InvariantCulture))];
        static (double At, string What)[] Timed(string? s) =>
            [.. (s ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(x => x.Split(':', 2)).Select(x => (double.Parse(x[0], CultureInfo.InvariantCulture), x[1]))];
        if (Set("MAP") is not { } map) return;
        using var log = new StreamWriter(Set("LOG") ?? "replay.log") { AutoFlush = true }; // what a crash or a hang leaves behind is the interesting part
        string At(Vector3 v) => FormattableString.Invariant($"{v.X:0} {v.Y:0} {v.Z:0}");

        var cache = Path.Combine(Path.GetTempPath(), "rst-replay"); // not the mod's: a build that is being tried must not leave its output there
        if (Directory.Exists(cache)) Directory.Delete(cache, true);
        try
        {
            var item = Assert.Single(DropImporter.Convert(map, new() { CacheDirectory = cache }).Items);
            var l = new MapLogic(JsonSerializer.Deserialize<MapLogicData>(File.ReadAllText(item.File + ".logic.json"))!);
            var moved = l.Describe().Moves.ToDictionary(m => m.E, m => m.T);
            var walk = Timed(Set("WALK")).Select(w => (w.At, To: Numbers(w.What))).ToArray();
            var inputs = new Queue<(double At, string What)>(Timed(Set("INPUT")).OrderBy(x => x.At));
            var follow = (Set("FOLLOW") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var start = l.World.Entities.FirstOrDefault(e => e.ClassName == "info_player_start")?.Source is { } s ? Vector3From(s.Get("origin")) : Vector3.Zero;
            var seen = new Dictionary<SimEntity, string>();
            var (player, stage) = (start, -1);
            var seconds = Numbers(Set("SECONDS") ?? "60")[0];
            for (var i = 0; i * Step < seconds; i++)
            {
                var now = i * Step;
                var stamp = now.ToString("0.0", CultureInfo.InvariantCulture);
                var next = Array.FindIndex(walk, w => now < w.At) is var n and >= 0 ? n : walk.Length - 1;
                if (next != stage && next >= 0) { (stage, player) = (next, new(walk[next].To)); log.WriteLine($"{stamp} player goes to {At(player)}"); }
                while (inputs.TryPeek(out var due) && due.At <= now)
                {
                    var p = inputs.Dequeue().What.Split(',', 3);
                    log.WriteLine($"{stamp} input {string.Join(' ', p)}");
                    l.World.Input(p[0], p[1], p.Length > 2 ? p[2] : "");
                }
                var o = l.Step(new(Step, [[7, player.X, player.Y, player.Z]], []) { Riders = [[7, player.X, player.Y, player.Z]] });
                foreach (var line in o.Log) log.WriteLine($"{stamp} {line}");
                foreach (var c in o.Captions) if (c.Title is { } t) log.WriteLine($"{stamp} {c.Channel}: {t.Text.Replace('\n', '/')}");
                foreach (var j in o.Jumps) { player = new(j.To); log.WriteLine($"{stamp} player is moved to {At(player)}"); }
                foreach (var m in o.Moves) moved[m.E] = m.T;
                if (o.Next is { } to) log.WriteLine($"{stamp} goes on in {to.Map}, landmark '{to.Landmark}'");
                if (i % 20 == 0)
                    foreach (var e in l.World.Entities.Where(x => !x.Removed && follow.Contains(x.Name, StringComparer.OrdinalIgnoreCase)).ToList())
                    {
                        var place = At(e.Logic is ICharacterLogic c ? c.Position : Vector3From(e.Source?.Get("origin")) + (e.Source is { } own && moved.TryGetValue(own.Index, out var by) ? new Vector3(by) : default));
                        if (!seen.TryGetValue(e, out var last) || last != place) log.WriteLine($"{stamp}   {(e.Source is { } which ? $"#{which.Index} " : "")}{e.Name} at {place}");
                        seen[e] = place;
                    }
            }
            log.WriteLine($"done, {seconds.ToString(CultureInfo.InvariantCulture)} s");
        }
        finally { if (Directory.Exists(cache)) Directory.Delete(cache, true); }

        static Vector3 Vector3From(string? s) => s?.Split(' ', StringSplitOptions.RemoveEmptyEntries) is { Length: 3 } p ? new([.. p.Select(x => float.Parse(x, CultureInfo.InvariantCulture))]) : default;
    }
}
