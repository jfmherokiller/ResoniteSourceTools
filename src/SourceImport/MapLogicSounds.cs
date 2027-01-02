using System.Numerics;
using SourceFormats;
using SourceFormats.Audio;
using SourcePack.Base;
using SourcePacks.Logic;

namespace SourceImport;

// Which sounds play, where, how loud and for whom. The host only starts, changes and stops what it's told.
public sealed partial class MapLogic
{
    /// <summary>
    /// Start a sound, or change (everything is repeated) or stop one that plays. One that doesn't loop ends by itself.
    /// </summary>
    /// <param name="File">Index into <see cref="Setup.SoundFiles"/>.</param>
    /// <param name="E">The entity it moves with, at <paramref name="At"/> in that entity's own axes; -1 = none.</param>
    /// <param name="Map">Where it is in the map, for sounds without an entity.</param>
    /// <param name="Pitch">1 = as recorded.</param>
    /// <param name="Near">Full volume up to here, then halving with each doubling of distance; 0 = the same everywhere.</param>
    /// <param name="Far">Not heard from here on.</param>
    /// <param name="Fade">Seconds until the volume is reached, or until it's silent.</param>
    /// <param name="Hearers">Players who hear it; null = everyone.</param>
    public sealed record Sound(int Id, int File, int E, float[] At, float[] Map, float Volume, float Pitch, float Near, float Far, float Fade, bool Start, bool Stop, int[]? Hearers);

    const float EyeHeight = 64, ScapeFade = 3; // soundscape_fadetime

    readonly BspTree? walls;
    readonly Random random = new();
    readonly Dictionary<(SimEntity, string), Sound> channels = [];
    readonly List<SimEntity> soundscapes = [], microphones = [];
    readonly Dictionary<int, Listener> listeners = [];
    readonly Dictionary<string, Scape> scapes = new(StringComparer.Ordinal);
    int lastSound;
    double nextListen;

    sealed class Listener { public SimEntity? At; public string? Hears; public readonly List<SimEntity> Zones = []; }

    sealed class Scape
    {
        public required int[] Hearers;
        public readonly List<Sound> Loops = [];
        public readonly List<(MapSounds.Scape Part, Vector3? Place, double Next)> Randoms = [];
    }

    void UpdateSounds(Input input, Output o)
    {
        while (world.Sounds.TryDequeue(out var r))
        {
            Request(r, input, o);
            Relay(r, input, o);
        }
        if (soundscapes.Count == 0 && !world.Entities.Any(e => e.Logic is SoundscapeTriggerLogic) || data.Sounds.Scapes.Count == 0) return;
        if (world.Time >= nextListen)
        {
            nextListen = world.Time + 0.25;
            foreach (var gone in listeners.Keys.Where(k => input.Players.All(p => (int)p[0] != k)).ToList()) listeners.Remove(gone);
            foreach (var p in input.Players) Listen((int)p[0], new Vector3(p[1], p[2], p[3] + EyeHeight));
            foreach (var (name, scape) in scapes.ToList())
            {
                if (listeners.Values.Any(l => l.Hears == name)) continue;
                foreach (var loop in scape.Loops) o.Sounds.Add(loop with { Volume = 0, Fade = ScapeFade, Start = false, Stop = true });
                scapes.Remove(name);
            }
            foreach (var group in listeners.Where(l => l.Value.Hears is not null).GroupBy(l => l.Value.Hears!))
            {
                int[] hearers = [.. group.Select(l => l.Key).Order()];
                if (!scapes.TryGetValue(group.Key, out var scape)) scapes[group.Key] = Begin(group.First().Value.At!, hearers, o);
                else if (!scape.Hearers.SequenceEqual(hearers))
                {
                    scape.Hearers = hearers;
                    for (var i = 0; i < scape.Loops.Count; i++) o.Sounds.Add(scape.Loops[i] = scape.Loops[i] with { Hearers = hearers, Fade = 0, Start = false });
                }
            }
        }
        foreach (var scape in scapes.Values)
            for (var i = 0; i < scape.Randoms.Count; i++)
            {
                var (part, place, next) = scape.Randoms[i];
                if (world.Time < next) continue;
                scape.Randoms[i] = (part, place, world.Time + Math.Max(0.1, Pick(part.Every!)));
                if (part.Position == ScapeSound.Random && input.Players.FirstOrDefault(p => (int)p[0] == scape.Hearers[0]) is { } p)
                {
                    var angle = random.NextSingle() * MathF.Tau;
                    place = new Vector3(p[1] + 36 * MathF.Cos(angle), p[2] + 36 * MathF.Sin(angle), p[3] + EyeHeight);
                }
                o.Sounds.Add(Make(part.Sound, place, 0, scape.Hearers));
            }
    }

    /// <summary>CEnvSoundscape::UpdateForPlayer: the nearest one in range and in sight; the last one stays until another takes over.</summary>
    void Listen(int player, Vector3 ear)
    {
        if (!listeners.TryGetValue(player, out var l)) listeners[player] = l = new();
        // CTriggerSoundscape: those they are in come first, the one entered last before the others. Outside, it stays until they get near another.
        if (players.TryGetValue(player, out var sim))
        {
            var now = world.Entities.Where(e => e.Logic is SoundscapeTriggerLogic { Soundscape: not null } z && z.Touchers.Contains(sim)).ToList();
            l.Zones.RemoveAll(z => !now.Contains(z));
            l.Zones.AddRange(now.Where(z => !l.Zones.Contains(z)));
            if (l.Zones.Count > 0)
            {
                if (((SoundscapeTriggerLogic)l.Zones[^1].Logic!).Soundscape is not { Logic: SoundscapeLogic { Enabled: true } } there || ReferenceEquals(there, l.At)) return;
                l.At = there;
                world.Signal(there, "Hear", sim);
                l.Hears = ScapeKey(there);
                return;
            }
        }
        bool Reaches(SimEntity e, float range) =>
            e.Logic is SoundscapeLogic { Radius: var r } && (r > range || r < 0) && (walls is null || walls.Trace(Origin(e), ear) >= 1);
        var before = l.At;
        if (l.At is { } at && (at.Removed || at.Logic is not SoundscapeLogic { Enabled: true })) l.At = null;
        var distance = l.At is null ? 0 : Vector3.Distance(Origin(l.At), ear);
        var inRange = l.At is not null && Reaches(l.At, distance);
        foreach (var e in soundscapes)
        {
            if (ReferenceEquals(e, l.At) || e.Removed || e.Logic is not SoundscapeLogic { Enabled: true }) continue;
            var range = Vector3.Distance(Origin(e), ear);
            if ((inRange && range >= distance) || !Reaches(e, range)) continue;
            (l.At, distance, inRange) = (e, range, true);
        }
        if (l.At is null || ReferenceEquals(l.At, before)) return;
        world.Signal(l.At, "Hear", players[player]);
        l.Hears = ScapeKey(l.At);
    }

    Vector3 Origin(SimEntity e) => e.Vector("origin");

    static string? Name(SimEntity e) => (e.Logic as SoundscapeLogic)?.Soundscape is { } s ? MapSounds.Key(s) : null;

    Vector3? Place(SimEntity e, int position) =>
        ((SoundscapeLogic)e.Logic!).Main.Get($"position{position}") is { Length: > 0 } name && world.Find(name) is { } at ? Origin(at) : null;

    /// <summary>Two entities with the same soundscape sound the same unless its sounds come from different places.</summary>
    string? ScapeKey(SimEntity e) => Name(e) is { } name && data.Sounds.Scapes.TryGetValue(name, out var parts)
        ? string.Join('|', parts.Select(p => p.Position).Where(p => p >= 0).Distinct().Order().Select(p => $"{p} {Place(e, p)}").Prepend(name)) : null;

    Scape Begin(SimEntity e, int[] hearers, Output o)
    {
        var scape = new Scape { Hearers = hearers };
        foreach (var part in data.Sounds.Scapes[Name(e)!])
        {
            var place = part.Position >= 0 ? Place(e, part.Position) : null;
            if (part.Position >= 0 && place is null) continue; // "suppress sounds if the position isn't available"
            if (part.Every is { } every) scape.Randoms.Add((part, place, world.Time + Pick(every) / 2));
            else
            {
                scape.Loops.Add(Make(part.Sound, place, ScapeFade, hearers));
                o.Sounds.Add(scape.Loops[^1]);
            }
        }
        return scape;
    }

    Sound Make(MapSounds.Entry entry, Vector3? place, float fade, int[]? hearers)
    {
        var (near, far) = place is null ? (0, 0) : Reach(Pick(entry.Level));
        var p = place ?? Vector3.Zero;
        return new(++lastSound, entry.Files[random.Next(entry.Files.Length)], -1, [0, 0, 0], [p.X, p.Y, p.Z], Math.Clamp(Pick(entry.Volume), 0, 1), Math.Max(Pick(entry.Pitch), 1) / 100, near, far, fade, true, false, hearers);
    }

    float Pick(float[] range) => range[0] + (range[1] - range[0]) * random.NextSingle();

    void Request(SoundRequest r, Input input, Output o)
    {
        var channel = (r.Entity, r.Channel);
        channels.TryGetValue(channel, out var playing);
        switch (r.Action)
        {
            case SoundAction.Stop when playing is not null:
                channels.Remove(channel);
                o.Sounds.Add(playing with { Volume = 0, Fade = r.Fade, Start = false, Stop = true });
                break;
            case SoundAction.Change when playing is not null:
                o.Sounds.Add(channels[channel] = playing with { Volume = Math.Clamp(r.Volume ?? playing.Volume, 0, 1), Pitch = (r.Pitch ?? playing.Pitch * 100) / 100, Fade = r.Fade, Start = false });
                break;
            case SoundAction.Play:
                if (playing is not null) o.Sounds.Add(playing with { Volume = 0, Fade = 0, Start = false, Stop = true });
                channels.Remove(channel);
                var wanted = MapSounds.Key(r.Sound!);
                if (!(r.Entity.Get("model")?.Contains("female", StringComparison.OrdinalIgnoreCase) == true && data.Sounds.Entries.TryGetValue(wanted + MapSounds.Female, out var entry)) && !data.Sounds.Entries.TryGetValue(wanted, out entry))
                {
                    if (told.Add($"sound {r.Sound}")) o.Log.Add($"{r.Entity} wants the sound '{r.Sound}', which wasn't found");
                    break;
                }
                var level = entry.Script ? Pick(entry.Level) : r.Level ?? SoundRequest.NormalLevel;
                var volume = entry.Script ? Pick(entry.Volume) : r.Volume ?? 1;
                var pitch = entry.Script ? Pick(entry.Pitch) : r.Pitch ?? 100;
                var (near, far) = Reach(r.Entity == world.Player || r.Everywhere ? 0 : level); // the player's own voice is in their head
                var (e, at, map) = Source(r.From is { Removed: false } from ? from : r.Entity);
                var sound = new Sound(++lastSound, entry.Files[random.Next(entry.Files.Length)], e, at, map, Math.Clamp(volume, 0, 1), Math.Max(pitch, 1) / 100, near, far, r.Fade, true, false, null);
                // Clocks tick on every floor; each start is network traffic.
                if (e < 0 && far > 0 && !data.Sounds.Files[sound.File].Loops && !input.Players.Any(p => Vector3.Distance(new(p[1], p[2], p[3]), new(map)) < far * 1.2f)) break;
                channels[channel] = sound;
                o.Sounds.Add(sound);
                Subtitle(wanted, data.Sounds.Files[sound.File].Seconds / sound.Pitch, new(map), far > 0 ? level : 0, input);
                break;
        }
    }

    /// <summary>The nearest thing with a shape that the entity hangs on carries its sounds; brushes sound from their middle.</summary>
    (int E, float[] At, float[] Map) Source(SimEntity sim)
    {
        static float[] V(Vector3 v) => [v.X, v.Y, v.Z];
        if (sim.Source is not { } source || !tracked.TryGetValue(source.Index, out var t)) return (-1, [0, 0, 0], V(sim.Vector("origin")));
        if (sim.Removed) return (-1, [0, 0, 0], V(Now(t).At)); // what is gone carries nothing
        var place = t.Origin;
        if (BrushOf(t) is { } b) place += Vector3.Transform((new Vector3(b.Mins) + new Vector3(b.Maxs)) / 2, Rotation(t.Angles));
        if (sim.Logic is ICharacterLogic) place += new Vector3(0, 0, EyeHeight); // from the mouth, not the feet
        return Chain(t).FirstOrDefault(c => HasShape(c.Sim)) is { } carrier
            ? (carrier.Sim.Source!.Index, V(Vector3.Transform(place - carrier.Origin, Quaternion.Conjugate(Rotation(carrier.Angles)))), V(place)) : (-1, [0, 0, 0], V(place));
    }

    /// <summary>
    /// The engine's mixer: a sound level L is at full volume 36 * 10^((L - 60) / 20) units away (snd_refdist, snd_refdb) and falls with distance; air takes another
    /// 4 dB per 1200 units, and below 1% nothing is mixed (snd_gain_min).
    /// </summary>
    internal static (float Near, float Far) Reach(float level)
    {
        if (level <= 0) return (0, 0);
        var near = 36 * MathF.Pow(10, (level - 60) / 20);
        float low = near, high = near * 100;
        for (var i = 0; i < 24; i++)
        {
            var d = (low + high) / 2;
            if (near / d * MathF.Pow(10, -4 * d / 1200 / 20) > 0.01f) low = d; else high = d;
        }
        return (near, high);
    }
}
