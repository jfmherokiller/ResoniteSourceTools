using SourceEntities;
using SourcePack.HalfLife2;
using SourcePack.Portal2;
using SourcePacks;
using SourcePacks.Logic;

namespace SourceImport;

/// <summary>Which entities of a map can animate, with which sequences, and which attachment points things get tied to: read from the map's outputs before the export.</summary>
public sealed class MapSequences
{
    readonly Dictionary<int, HashSet<string>> sequences = [];
    readonly HashSet<string> attachments = new(StringComparer.OrdinalIgnoreCase);

    readonly Dictionary<int, SortedSet<int>> skins = [];

    public IReadOnlyCollection<string> Attachments => attachments;
    /// <summary>The skins an entity has at one time or another; null = always the same.</summary>
    public IReadOnlyCollection<int>? SkinsOf(Entity e) => skins.GetValueOrDefault(e.Index);
    /// <summary>Null = nothing animates it.</summary>
    public IReadOnlyCollection<string>? Of(Entity e) => sequences.GetValueOrDefault(e.Index);

    public static MapSequences Read(EntityLump lump, PackSet packs, MapScenes? scenes = null, BusyAct[]? acts = null)
    {
        var found = new MapSequences();
        var world = new LogicWorld(lump, packs, new LogicOptions { Scene = scenes is null ? null : scenes.Find }); // never started: only for names and behaviours
        void Attachment(string? point) { if (!string.IsNullOrEmpty(point)) found.attachments.Add(point); }
        foreach (var sim in world.Entities)
        {
            if (sim.Source is not { } e) continue;
            Attachment(e.Get("parentname")?.Split(',').ElementAtOrDefault(1));
            if (sim.Logic is IAnimatedLogic)
            {
                var mine = found.sequences[e.Index] = new(StringComparer.OrdinalIgnoreCase);
                if (e.Get("DefaultAnim") is { Length: > 0 } a) mine.Add(a);
                mine.UnionWith(Portal2Pack.Sequences(e));
                if (sim.Logic is CharacterLogic) mine.UnionWith(CharacterLogic.Always);
            }
        }
        foreach (var sim in world.Entities)
            foreach (var c in sim.Source?.Outputs ?? [])
                switch (c.Input.ToLowerInvariant())
                {
                    case "setanimation" or "setanimationnoreset" or "setdefaultanimation" when c.Parameter is { Length: > 0 } name:
                        foreach (var t in world.Find(c.Target, null, sim))
                            if (t.Source is { } to && found.sequences.TryGetValue(to.Index, out var set)) set.Add(name);
                        break;
                    case "skin":
                        foreach (var t in world.Find(c.Target, null, sim))
                            if (t.Source is { } to && t.Logic is ISkinnedLogic)
                                (found.skins.TryGetValue(to.Index, out var shown) ? shown : found.skins[to.Index] = [t.Int("skin")]).Add((int)IoValue.Atof(c.Parameter ?? ""));
                        break;
                    case "setparentattachment" or "setparentattachmentmaintainoffset": Attachment(c.Parameter); break;
                    case "setparent": Attachment(c.Parameter?.Split(',').ElementAtOrDefault(1)); break;
                }
        foreach (var sim in world.Entities)
            if (sim.Logic is ScriptedSequenceLogic && sim.Source is { } script && script.Get("m_iszEntity") is { Length: > 0 } actor)
                foreach (var t in CharacterLogic.Called(world, actor, null, sim))
                    if (t.Logic is CharacterLogic && t.Source is { } to) found.sequences[to.Index].UnionWith(ScriptedSequenceLogic.Sequences(script));
        foreach (var sim in world.Entities)
            if (sim.Logic is ScheduleLogic && ScheduleLogic.Movement(sim.Get("schedule")) is { } movement && sim.Get("m_iszEntity") is { Length: > 0 } sent)
                foreach (var t in CharacterLogic.Called(world, sent, null, sim))
                    if (t.Logic is CharacterLogic && t.Source is { } to) found.sequences[to.Index].Add(movement);
        AddActs(found, world, acts ?? []);
        // Gestures come last: each is blended with whatever else its actor may be doing.
        foreach (var gestures in new[] { false, true })
            foreach (var scene in world.Entities.Select(e => e.Logic).OfType<SceneLogic>())
                foreach (var (who, names) in scene.Sequences(gestures))
                    if (who.Source is { } to && found.sequences.TryGetValue(to.Index, out var set))
                        set.UnionWith(gestures ? [.. set.Where(b => !b.Contains('+') && b is not (CharacterLogic.Walk or CharacterLogic.Run)).SelectMany(b => names.Select(g => $"{b}+{g}"))] : names);
        // One set of clips per model, however many people wear it.
        foreach (var model in world.Entities.Where(s => s.Logic is CharacterLogic && s.Source is not null).GroupBy(s => (s.Get("model") is { Length: > 0 } m ? m : MapLogicData.DefaultModel(s.Source!) ?? "").ToLowerInvariant()))
        {
            var all = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in model) all.UnionWith(found.sequences[s.Source!.Index]);
            foreach (var s in model) found.sequences[s.Source!.Index] = all;
        }
        return found;
    }

    /// <summary>What the map's ai_goal_actbusy may have its people do.</summary>
    static void AddActs(MapSequences found, LogicWorld world, BusyAct[] acts)
    {
        if (acts.Length == 0) return;
        var hints = world.Entities.Where(e => e.Source?.Get("hintactivity") is { Length: > 0 }).ToList();
        void Add(SimEntity who, SimEntity hint)
        {
            if (who.Logic is not CharacterLogic || who.Source is not { } to || MapActs.Find(acts, ActBusyLogic.ActOf(hint.Get("hintactivity"))) is not { } act) return;
            var set = found.sequences[to.Index];
            set.UnionWith(new[] { CharacterLogic.Walk, act.Busy, act.Entry, act.Exit }.OfType<string>());
        }
        foreach (var goal in world.Entities.Where(e => e.Logic is ActBusyLogic && e.Source is not null))
        {
            void Anywhere(IEnumerable<SimEntity> people) { foreach (var who in people) if (who.Source is { } s) foreach (var h in hints) if (ActBusyLogic.Suits(h.Source!, s)) Add(who, h); }
            if (goal.Get("actor") is { Length: > 0 } actor) Anywhere(world.Find(actor, null, goal));
            foreach (var c in world.Entities.SelectMany(e => e.Source?.Outputs ?? []).Where(c => c.Input.Equals("ForceNPCToActBusy", StringComparison.OrdinalIgnoreCase) && world.Find(c.Target, null, null).Contains(goal)))
            {
                var order = ActBusyLogic.Order.Parse(c.Parameter, n => world.Find(n) is { } h && h.ClassName.StartsWith("info_", StringComparison.OrdinalIgnoreCase));
                foreach (var who in world.Find(order.Who, null, null))
                {
                    if (order.Movement is { } m && who.Logic is CharacterLogic && who.Source is { } to) found.sequences[to.Index].Add(m);
                    if (goal.Logic is ActBusyQueueLogic) { foreach (var h in Enumerable.Range(1, 20).Select(i => goal.Get($"node{i:00}")).OfType<string>().Where(n => n.Length > 0).Select(n => world.Find(n)).OfType<SimEntity>()) Add(who, h); }
                    if (order.Hint is { } named && world.Find(named) is { } hint) Add(who, hint);
                    else Anywhere([who]);
                }
            }
        }
    }
}
