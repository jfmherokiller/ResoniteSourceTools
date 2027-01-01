using System.Numerics;
using SourcePack.Infra;
using SourcePacks.Logic;

namespace SourceImport;

// INFRA shows what can be used: its surface lights up when someone is near (the UseHighlight proxy of its material) and stands out more while they look at it (the "selection outline").
// Which entity is used and which one shows it are often two: a button is an invisible brush over a prop. infra_use_highlight_hint says so, or they lie at the same place.
// How near and how bright the game does it isn't known.
public sealed partial class MapLogic
{
    const float SeenFrom = 160, UsedFrom = 100, Aim = 0.94f, HighlightPause = 0.1f; // units; the cosine of 20 degrees

    sealed class Lit(Tracked shown)
    {
        public readonly Tracked Shown = shown;
        public readonly List<Tracked> Uses = [];
        public readonly List<InfraHighlightControlLogic> Controls = [];
        public int Level;
    }

    List<Lit>? lit;
    double litAt = -1;

    Tracked? TrackedOf(SimEntity? e) => e?.Source is { } s ? tracked.GetValueOrDefault(s.Index) : null;

    /// <summary>The middle of what it looks like: brushes often have their origin elsewhere.</summary>
    Vector3 MiddleOf(Tracked t)
    {
        var (at, turn) = Now(t);
        return BrushOf(t) is { } b ? at + Vector3.Transform((new Vector3(b.Mins[0], b.Mins[1], b.Mins[2]) + new Vector3(b.Maxs[0], b.Maxs[1], b.Maxs[2])) / 2, turn) : at;
    }

    List<Lit> FindLit()
    {
        var all = new Dictionary<Tracked, Lit>();
        if (!data.Packs.Contains("infra", StringComparer.OrdinalIgnoreCase)) return [];
        Lit Of(Tracked t) => all.TryGetValue(t, out var l) ? l : all[t] = new(t);
        static bool IsModel(Tracked t) => t.Sim.Get("model")?.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase) == true;
        var props = tracked.Values.Where(t => t.Sim.ClassName.StartsWith("prop_dynamic", StringComparison.OrdinalIgnoreCase) && IsModel(t)).ToList();
        foreach (var t in tracked.Values)
        {
            if (!Usable(t.Sim) && !loose.ContainsKey(t)) continue;
            Of(t).Uses.Add(t);
            foreach (var p in props)
            {
                var close = ReferenceEquals(p.Parent, t);
                if (!close && BrushOf(t) is { } b)
                {
                    var (at, turn) = Now(t);
                    var inside = Vector3.Transform(Now(p).At - at, Quaternion.Conjugate(turn));
                    close = Enumerable.Range(0, 3).All(i => inside[i] > b.Mins[i] - 8 && inside[i] < b.Maxs[i] + 8);
                }
                if (close) Of(p).Uses.Add(t);
            }
        }
        foreach (var e in world.Entities)
        {
            if (e.Logic is InfraHighlightHintLogic && TrackedOf(world.Find(e.Get("Target") ?? "")) is { } shows && TrackedOf(world.Find(e.Get("UseEntity") ?? "")) is { } used) Of(shows).Uses.Add(used);
            if (e.Logic is InfraHighlightControlLogic control && TrackedOf(world.Find(e.Get("Target") ?? "")) is { } controlled) Of(controlled).Controls.Add(control);
        }
        return [.. all.Values];
    }

    void UpdateHighlights(Input input, Output o)
    {
        lit ??= FindLit();
        if (lit.Count == 0 || world.Time - litAt < HighlightPause && litAt >= 0) return;
        litAt = world.Time;
        // One thing for each pair of eyes.
        var chosen = new HashSet<Lit>();
        foreach (var v in input.Views)
        {
            Vector3 eyes = new(v[1], v[2], v[3]), way = new(v[4], v[5], v[6]);
            if (way.LengthSquared() < 1e-6f) continue;
            way = Vector3.Normalize(way);
            (Lit? One, float Fit) best = (null, Aim);
            foreach (var l in lit)
            {
                if (!Seen(l) || l.Controls.Exists(c => !c.Outline)) continue;
                var to = MiddleOf(l.Shown) - eyes;
                var far = to.Length();
                if (far > UsedFrom || far < 1e-3f || Vector3.Dot(to / far, way) is var fit && fit <= best.Fit || Hidden(eyes, eyes + to)) continue;
                best = (l, fit);
            }
            if (best.One is { } one) chosen.Add(one);
        }
        foreach (var l in lit)
        {
            var level = chosen.Contains(l) ? 2 : Seen(l) && l.Controls.TrueForAll(c => c.Highlights) && MiddleOf(l.Shown) is var m
                && input.Players.Any(p => Vector3.Distance(new(p[1], p[2], p[3] + Waist), m) < SeenFrom && !Hidden(new(p[1], p[2], p[3] + 64), m)) ? 1 : 0;
            if (level == l.Level) continue;
            l.Level = level;
            o.Highlights.Add([l.Shown.Sim.Source!.Index, level]);
        }

        // What a control names may light up without being usable itself, like the company car.
        static bool Seen(Lit l) => !l.Shown.Sim.Removed && l.Shown.Pose is { Visible: true, Drawn: true } && (l.Uses.Exists(u => !u.Sim.Removed) || l.Uses.Count == 0 && l.Controls.Count > 0);
        // Things hang on walls and lie in niches: nearly there is there.
        bool Hidden(Vector3 from, Vector3 to) => walls is not null && walls.Trace(from, to) * Vector3.Distance(from, to) < Vector3.Distance(from, to) - 24;
    }
}
