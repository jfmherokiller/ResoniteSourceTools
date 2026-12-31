using System.Numerics;
using SourcePack.Base;

namespace SourceImport;

// trigger_look: something happens once someone who stands in it looks at a thing, like the company car in INFRA's garage that beeps and flashes.
public sealed partial class MapLogic
{
    readonly HashSet<(LookTriggerLogic Trigger, int Player)> looking = [];
    readonly Dictionary<int, Vector3> stood = [];

    void Looks(Input input)
    {
        if (input.Views.Length == 0 && looking.Count == 0) return;
        foreach (var (t, _, _) in volumes)
        {
            if (t.Sim.Logic is not LookTriggerLogic trigger) continue;
            foreach (var v in input.Views)
            {
                var id = (int)v[0];
                if (!players.TryGetValue(id, out var who)) continue;
                var eyes = new Vector3(v[1], v[2], v[3]);
                var way = trigger.Moving ? stood.TryGetValue(id, out var was) ? eyes - was : default : new(v[4], v[5], v[6]);
                var sees = !t.Sim.Removed && trigger.Enabled && trigger.Touchers.Contains(who) && way.LengthSquared() > 1e-6f && trigger.Target is { } target
                    && Vector3.Dot(Vector3.Normalize(way), Vector3.Normalize((target.Source is { } s && tracked.TryGetValue(s.Index, out var shown) ? Now(shown).At : target.Vector("origin")) - eyes)) > trigger.Cone;
                if (sees && looking.Add((trigger, id))) world.Signal(t.Sim, "Look", who);
                else if (!sees && looking.Remove((trigger, id)) && !t.Sim.Removed) world.Signal(t.Sim, "LookAway", who);
            }
        }
        foreach (var v in input.Views) stood[(int)v[0]] = new(v[1], v[2], v[3]);
    }
}
