using SourceEntities;
using SourceFormats.Choreo;
using SourcePack.Base;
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
    readonly Dictionary<int, IReadOnlyCollection<int>> looks = [];
    /// <summary>The pictures of a brush or overlay that an env_texturetoggle switches; 0 and 1 for a rope that may break.</summary>
    public IReadOnlyCollection<int>? LooksOf(Entity e) => looks.GetValueOrDefault(e.Index);
    readonly HashSet<int> recolored = [];
    /// <summary>A projector whose colour the map changes.</summary>
    public bool Recolors(Entity e) => recolored.Contains(e.Index);
    readonly Dictionary<int, (string Material, IReadOnlyCollection<int> Frames, IReadOnlyList<(int First, int Last, float Rate)> Runs)> frames = [];
    /// <summary>What a material_modify_control shows on it.</summary>
    public (string Material, IReadOnlyCollection<int> Frames, IReadOnlyList<(int First, int Last, float Rate)> Runs)? FramesOf(Entity e) => frames.TryGetValue(e.Index, out var f) ? f : null;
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
            if (sim.Logic is IViewLogic view) { Attachment(view.LookPoint); Attachment(view.EyePoint); }
            if (sim.Logic is IAnimatedLogic)
            {
                var mine = found.sequences[e.Index] = new(StringComparer.OrdinalIgnoreCase);
                if (e.Get("DefaultAnim") is { Length: > 0 } a) mine.Add(a);
                mine.UnionWith(Portal2Pack.Sequences(e));
                if (sim.Logic is CharacterLogic) mine.UnionWith([.. CharacterLogic.Always, .. CharacterLogic.Sequences(e.ClassName), .. CharacterLogic.Fights(sim), .. CharacterLogic.Shoots(sim)]);
            }
        }
        foreach (var sim in world.Entities)
            if (sim.Source is { } cube && Portal2Pack.Skins(cube) is var (plain, lit) && plain != lit) found.skins[cube.Index] = [plain, lit];
        foreach (var sim in world.Entities)
            foreach (var c in sim.Source?.Outputs ?? [])
                switch (c.Input.ToLowerInvariant())
                {
                    case "setanimation" or "setanimationnoreset" or "setdefaultanimation" or "setsequence" when c.Parameter is { Length: > 0 } name:
                        foreach (var t in world.Find(c.Target, null, sim))
                            if (t.Source is { } to && found.sequences.TryGetValue(to.Index, out var set)) set.Add(name);
                        break;
                    // Who may die falls over.
                    case "sethealth" or "becomeragdoll":
                        foreach (var t in world.Find(c.Target, null, sim))
                            if (t.Source is { } to && t.Logic is CharacterLogic && found.sequences.TryGetValue(to.Index, out var its)) its.Add(CharacterLogic.Collapse);
                        break;
                    case "break":
                        foreach (var t in world.Find(c.Target, null, sim)) if (t.Source is { } rope && t.Logic is RopeLogic && t.Get("Breakable") is not (null or "0")) found.looks[rope.Index] = [RopeLogic.Whole, RopeLogic.Broken];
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
            if (TextureToggleLogic.Shows(world, sim) is { } pictures && sim.Get("target") is { Length: > 0 } sign)
                foreach (var t in world.Find(sign, null, null)) if (t.Source is { } at) found.looks[at.Index] = found.looks.TryGetValue(at.Index, out var more) ? [.. more.Union(pictures)] : pictures;
        foreach (var sim in world.Entities) if (sim.Source is { } lamp && ProjectorLogic.Changes(world, sim)) found.recolored.Add(lamp.Index);
        foreach (var sim in world.Entities)
            if (MaterialControlLogic.Shows(world, sim) is var (on, material, shown, runs) && on.Source is { } screen) found.frames.TryAdd(screen.Index, (material, shown, [.. runs.Select(r => (r.First, r.Last, r.Rate))]));
        foreach (var sim in world.Entities)
            if (sim.Logic is ScriptedSequenceLogic && sim.Source is { } script && script.Get("m_iszEntity") is { Length: > 0 } actor)
                foreach (var t in CharacterLogic.Called(world, actor, null, sim))
                    if (t.Logic is CharacterLogic && t.Source is { } to) found.sequences[to.Index].UnionWith(ScriptedSequenceLogic.Sequences(script));
        foreach (var sim in world.Entities)
            if (sim.Logic is ScheduleLogic && ScheduleLogic.Movement(sim.Get("schedule")) is { } movement && sim.Get("m_iszEntity") is { Length: > 0 } sent)
                foreach (var t in CharacterLogic.Called(world, sent, null, sim))
                    if (t.Logic is CharacterLogic && t.Source is { } to) found.sequences[to.Index].Add(movement);
        foreach (var sim in world.Entities)
            if (sim.Logic is CharacterLogic && sim.Source is { } to && CharacterLogic.Sequences(to.ClassName).Any() == false && CharacterLogic.FirstCorner(world, sim) is not null) found.sequences[to.Index].Add(CharacterLogic.Walk);
        foreach (var sim in world.Entities)
            if (sim.Logic is AssaultLogic && sim.Get("actor") is { Length: > 0 } troop)
                foreach (var t in CharacterLogic.Called(world, troop, null, sim))
                    if (t.Logic is CharacterLogic && t.Source is { } to) found.sequences[to.Index].UnionWith(AssaultLogic.Sequences);
        foreach (var sim in world.Entities)
            if (sim.Logic is LeadLogic && sim.Get("actor") is { Length: > 0 } leader)
                foreach (var t in CharacterLogic.Called(world, leader, null, sim))
                    if (t.Logic is CharacterLogic && t.Source is { } to) found.sequences[to.Index].UnionWith(LeadLogic.Sequences(sim.Get));
        foreach (var sim in world.Entities)
            if (sim.Logic is FollowLogic)
                foreach (var t in FollowLogic.Actors(world, sim))
                    if (t.Logic is CharacterLogic && t.Source is { } to) found.sequences[to.Index].UnionWith(FollowLogic.Sequences);
            else if (sim is { Logic: CanisterLogic, Source: { } canister }) found.sequences[canister.Index].Add("open");
        AddActs(found, world, acts ?? []);
        // Gestures come last: each is blended with whatever else its actor may be doing.
        foreach (var gestures in new[] { false, true })
            foreach (var scene in world.Entities.Select(e => e.Logic).OfType<SceneLogic>())
                foreach (var (who, names) in scene.Sequences(gestures))
                    if (who.Source is { } to && found.sequences.TryGetValue(to.Index, out var set))
                        set.UnionWith(gestures ? [.. set.Where(b => !b.Contains('+') && b is not (CharacterLogic.Walk or CharacterLogic.Run)).SelectMany(b => names.Select(g => $"{b}+{g}"))] : names);
        AddScenes(found, world, scenes);
        // One set of clips per model, however many people wear it.
        foreach (var model in world.Entities.Where(s => s.Logic is CharacterLogic && s.Source is not null).GroupBy(s => (s.Get("model") is { Length: > 0 } m ? m : MapLogicData.DefaultModel(s.Source!) ?? "").ToLowerInvariant()))
        {
            var all = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var s in model) all.UnionWith(found.sequences[s.Source!.Index]);
            foreach (var s in model) found.sequences[s.Source!.Index] = all;
        }
        return found;
    }

    readonly Dictionary<string, (SceneBody, string?)> bodies = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>What a name among the sequences stands for when it's a whole scene.</summary>
    public (SceneBody Body, string? Gait)? Scene(string name) => bodies.TryGetValue(name, out var b) ? b : null;

    /// <summary>One clip per scene and role with everything that goes on at the same time, standing and walking. Single gestures are only left for those a script has in another pose.</summary>
    static void AddScenes(MapSequences found, LogicWorld world, MapScenes? scenes)
    {
        if (scenes is null) return;
        // Where somebody gets up or walks as part of a sequence, that is played by itself with single gestures around it (SceneLogic.Body).
        var single = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var scene in world.Entities.Select(e => e.Logic).OfType<SceneLogic>())
        {
            if (scene.File is not { } file || !scenes.Whole.TryGetValue(file, out var whole)) continue;
            foreach (var (role, who, gaits) in scene.Roles())
            {
                if (who.Source is not { } to || !found.sequences.TryGetValue(to.Index, out var set) || SceneBody.Of(whole, role) is not { } body) continue;
                if (body.Layers.Any(l => l.Type == "sequence")) single.UnionWith(scene.Sequences(true).Where(s => s.Who == who).SelectMany(s => s.Names));
                foreach (var gait in gaits.Cast<string?>().Prepend(null))
                {
                    // Walking with nothing but whole-body sequences is just walking.
                    if (gait is not null && body.Head.Length == 0 && !body.Layers.Any(l => l.Type == "gesture")) continue;
                    var name = SceneLogic.BodyClip(file, role, gait);
                    found.bodies[name] = (body, gait);
                    set.Add(name);
                }
            }
        }
        // Clips of a scene take the place of gestures over standing still.
        foreach (var set in found.sequences.Values) if (set.Any(found.bodies.ContainsKey)) set.RemoveWhere(n => n.StartsWith(CharacterLogic.Idle + "+", StringComparison.OrdinalIgnoreCase) && !single.Contains(n[(CharacterLogic.Idle.Length + 1)..]));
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
