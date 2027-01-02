using System.Numerics;
using SourceGltf;
using SourcePacks.Logic;

namespace SourceImport;

// Which particle effects run, and where. Entities start them, and so do animations while they play; the host builds what it's told.
public sealed partial class MapLogic
{
    /// <summary>Start one system of an effect, or stop it.</summary>
    /// <param name="System">Index into <see cref="Setup.Particles"/>.</param>
    /// <param name="E">The entity it goes along with, in whose own axes <paramref name="At"/> and <paramref name="Turn"/> are; -1 = none.</param>
    /// <param name="Point">The attachment of that entity it sits on, if the host has it; the place is where that is when nothing plays.</param>
    /// <param name="Map">Where it is on the map, for effects without an entity.</param>
    /// <param name="Delay">Seconds until it joins in.</param>
    /// <param name="AtOnce">Stop: what is in the air goes too.</param>
    public sealed record Effect(int Id, int System, int E, string? Point, float[] At, float[] Turn, float[] Map, float[] MapTurn, float Delay, bool Start, bool AtOnce)
    {
        /// <summary>It stays where it started, whatever the entity does.</summary>
        public bool Stays { get; init; }
    }

    const int MostRunning = 300;

    readonly List<Tracked> acting = [];
    readonly Dictionary<Tracked, (int Plays, double At)> phases = [];
    /// <summary>Those that go on until they are stopped.</summary>
    readonly List<(SimEntity Entity, string Name, string? Point, Effect[] Parts)> running = [];
    int lastEffect;
    Vector3[] viewers = [];
    const float InSight = 4000;

    /// <summary>Starts what the animations bring along, as the engine does when a sequence passes an event (CBaseAnimating::DoAnimationEvents).</summary>
    void PlayCues(double dt, Output o)
    {
        foreach (var t in acting)
        {
            var logic = (IAnimatedLogic)t.Sim.Logic!;
            if (t.Sim.Removed || logic.Sequence is not { } name || ModelOf(t.Sim) is not { } model || !lengths.TryGetValue((model, name.ToLowerInvariant()), out var length)) continue;
            // So a report shows whether something missing on the screen should have come from here.
            if (t.Sim.Logic is not ICharacterLogic && told.Count < 200 && told.Add($"cues {model} {name}"))
                o.Log.Add($"{t.Sim.Source} plays '{name}', {length.Seconds:0.0} s; by itself it starts {(length.Cues.Length == 0 ? "nothing" : string.Join(", ", length.Cues.Select(c => $"{c.Kind} '{c.What}' at {c.At:0.0} s")))}");
            if (length.Cues.Length == 0) continue;
            var (plays, from) = phases.GetValueOrDefault(t);
            if (plays != logic.Plays) from = 0;
            var to = from + dt * Math.Max(0, logic.PlaybackRate);
            phases[t] = (logic.Plays, to);
            if (!t.Sim.Drawn) continue;
            foreach (var cue in length.Cues)
            {
                // Once for every time round; a step is shorter than any animation worth looping.
                var at = (double)cue.At;
                if (length.Looping && length.Seconds > 0.1f) at += Math.Ceiling((from - at) / length.Seconds) * length.Seconds;
                if (at < from || at >= to) continue;
                switch (cue.Kind)
                {
                    case AnimationCue.Sound: world.Sounds.Enqueue(new(t.Sim, $"animation {cue.What}", SoundAction.Play, cue.What)); break;
                    case AnimationCue.StopSound: world.Sounds.Enqueue(new(t.Sim, $"animation {cue.What}", SoundAction.Stop)); break;
                    case AnimationCue.Particles: cues.Enqueue((t, cue)); break;
                    case AnimationCue.StopParticles: cues.Enqueue((t, cue)); break;
                }
            }
        }
    }

    readonly Queue<(Tracked On, AnimationCue Cue)> cues = new();

    static string? ModelOf(SimEntity e) => (e.Get("model") is { Length: > 0 } m ? m : e.Source is { } s ? MapLogicData.DefaultModel(s) : null) is { } model ? SourceFs.SourcePath.Normalize(model) : null;

    void UpdateEffects(Input input, Output o)
    {
        viewers = [.. input.Players.Select(p => new Vector3(p[1], p[2], p[3]))];
        while (world.Particles.TryDequeue(out var r))
        {
            StopEffect(o, r.Entity, r.Effect, r.AtOnce); // an entity shows one at a time
            if (r.Start) StartEffect(o, r.Entity, r.Effect, null);
        }
        while (cues.TryDequeue(out var c))
            if (c.Cue.Kind == AnimationCue.StopParticles) StopEffect(o, c.On.Sim, c.Cue.What, c.Cue.What == AnimationCue.All, c.Cue.Point);
            // A loop would add another endless one every time round.
            else if (!running.Any(x => x.Entity == c.On.Sim && x.Name == MapParticles.Key(c.Cue.What) && x.Point == c.Cue.Point)) StartEffect(o, c.On.Sim, c.Cue.What, c.Cue);
        foreach (var gone in running.Where(x => x.Entity.Removed).ToList()) End(o, gone, true);
    }

    void StopEffect(Output o, SimEntity e, string name, bool atOnce, string? point = null)
    {
        foreach (var x in running.Where(x => x.Entity == e && (name == AnimationCue.All ? point is null || x.Point == point : x.Name == MapParticles.Key(name))).ToList()) End(o, x, atOnce);
    }

    void End(Output o, (SimEntity, string, string?, Effect[] Parts) x, bool atOnce)
    {
        running.Remove(x);
        foreach (var p in x.Parts) o.Effects.Add(p with { Start = false, AtOnce = atOnce });
    }

    void StartEffect(Output o, SimEntity e, string name, AnimationCue? cue)
    {
        name = MapParticles.Key(name);
        if (!data.Particles.Effects.TryGetValue(name, out var parts))
        {
            if (told.Add($"effect {name}")) o.Log.Add($"{e} wants the effect '{name}', which {(data.Particles.Missing.Contains(name) ? "is in no particle file" : "can't be shown yet")}");
            return;
        }
        if (running.Count >= MostRunning) { if (told.Add("effects")) o.Log.Add($"more than {MostRunning} effects at the same time; the rest is left out"); return; }
        var started = new List<Effect>();
        foreach (var part in parts)
        {
            var recipe = data.Particles.Systems[part.System];
            // cpoint1 and so on name other entities; an effect that sits on one nobody gave has nowhere to be but here.
            var on = cue is null && recipe.Point > 0 && e.Get($"cpoint{recipe.Point}") is { Length: > 0 } point && world.Find(point) is { } other ? other : e;
            var (at, turn) = (Vector3.Zero, Quaternion.Identity);
            if (cue?.Place is { } p) (at, turn) = (new(p[0], p[1], p[2]), new(p[3], p[4], p[5], p[6]));
            var (carrier, inIt, itsTurn, onMap, mapTurn) = Whereabouts(on, at, turn);
            started.Add(new(++lastEffect, part.System, carrier, cue is null ? null : cue.Point, V(inIt), V(itsTurn), V(onMap), V(mapTurn), part.Delay, true, false) { Stays = cue is { Follows: false } });
        }
        var endless = started.Where(s => data.Particles.Systems[s.System] is { For: null } or { Life: [ParticleRecipe.Forever, ..] }).ToArray();
        // Sparks in an empty hall are network traffic for nobody.
        if (endless.Length == 0 && started.All(s => viewers.All(v => Vector3.Distance(v, new(s.Map)) > InSight))) return;
        o.Effects.AddRange(started);
        if (endless.Length > 0) running.Add((e, name, cue?.Point, endless));
        if (told.Add($"first {name}")) o.Log.Add($"{e} starts the effect '{name}' ({parts.Length} parts{(cue is null ? "" : $", {cue.At:0.0} s into its animation{(cue.Point is null ? "" : $", at '{cue.Point}'")}")})");

        static float[] V<T>(T v) => v switch { Vector3 p => [p.X, p.Y, p.Z], Quaternion q => [q.X, q.Y, q.Z, q.W], _ => [] };
    }

    /// <summary>A place on an entity, for a host that moves the slots of things with a shape.</summary>
    (int E, Vector3 At, Quaternion Turn, Vector3 Map, Quaternion MapTurn) Whereabouts(SimEntity sim, Vector3 at, Quaternion turn)
    {
        if (sim.Source is not { } source || !tracked.TryGetValue(source.Index, out var t)) return (-1, at, turn, sim.Vector("origin") + at, Rotation(sim.Vector("angles")) * turn);
        var own = Rotation(t.Angles);
        var place = t.Origin + Vector3.Transform(at, own);
        var whole = own * turn;
        var (now, facing) = Now(t);
        var (map, mapTurn) = (now + Vector3.Transform(at, facing), facing * turn);
        if (sim.Removed || Chain(t).FirstOrDefault(c => HasShape(c.Sim)) is not { } carrier) return (-1, place, whole, map, mapTurn); // what is gone carries nothing
        var back = Quaternion.Conjugate(Rotation(carrier.Angles));
        return (carrier.Sim.Source!.Index, Vector3.Transform(place - carrier.Origin, back), back * whole, map, mapTurn);
    }
}
