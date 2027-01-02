using System.Globalization;
using System.Numerics;
using SourceEntities;

namespace SourcePacks.Logic;

public enum TraceKind
{
    /// <summary>An output fired (Detail: value).</summary>
    Output,
    /// <summary>An input reached an entity (Detail: value and caller).</summary>
    Input,
    /// <summary>The value couldn't convert to the input's type; the engine drops these ("bad input/output link").</summary>
    Rejected,
    /// <summary>The input arrived but nothing simulates it (no logic for the class, or an input the logic doesn't model).</summary>
    Unhandled,
    /// <summary>No entity matched the target (name, then classname).</summary>
    NotFound,
    /// <summary>Something the host would show or do (sound, fade, teleport, changelevel); Name is the effect.</summary>
    Effect,
    Removed,
    Spawned,
    /// <summary>A host stimulus: touch, use, look.</summary>
    Stimulus,
}

public sealed record TraceEntry(double Time, TraceKind Kind, string Entity, string Name, string Detail = "")
{
    public override string ToString() => $"{Time.ToString("0.000", CultureInfo.InvariantCulture),8} {Kind,-9} {Entity}.{Name}{(Detail.Length > 0 ? $" {Detail}" : "")}";
}

/// <summary>How the map was loaded, for logic_auto's OnNewGame/OnLoadGame/OnMapTransition/OnBackgroundMap.</summary>
public enum MapLoadKind { NewGame, LoadGame, Transition, Background }

/// <summary>An entry of scripts/actbusy.txt: sequences or activities, and how long at least and at most (0 = for ever).</summary>
public sealed record BusyAct(string Name, string Busy, string? Entry, string? Exit, double Least, double Most);

public sealed class LogicOptions
{
    /// <summary>Bounds of BSP brush model N (dmodel_t mins/maxs); doors and buttons derive their travel from them.</summary>
    public Func<int, (Vector3 Mins, Vector3 Maxs)?>? BrushBounds { get; init; }
    /// <summary>Travel used when a brush mover's bounds are unknown (reported once per entity as an "estimated" effect).</summary>
    public float FallbackMoveDistance { get; init; } = 100;
    /// <summary>Seconds a model's sequence plays (model path, sequence name), for prop_dynamic's OnAnimationDone; null = unknown.</summary>
    public Func<string, string, float?>? SequenceDuration { get; init; }
    /// <summary>What a sequence does (model path, sequence or activity name), looping ones too; null = the model hasn't got it.</summary>
    public Func<string, string, SequenceInfo?>? Sequence { get; init; }
    /// <summary>Points to walk through between two places; empty = straight there.</summary>
    public Func<Vector3, Vector3, IReadOnlyList<Vector3>>? Route { get; init; }
    /// <summary>Height of the ground under a place, at most this far down; null = not known.</summary>
    public Func<Vector3, float, float?>? Floor { get; init; }
    /// <summary>What a choreographed scene's file holds (its name as the map has it); null = not found.</summary>
    public Func<string, IReadOnlyList<SceneCue>?>? Scene { get; init; }
    /// <summary>What people do at a hint node, by the name the node gives (scripts/actbusy.txt); null = nothing of that name.</summary>
    public Func<string, BusyAct?>? Act { get; init; }
    /// <summary>Where something is by now; null = where the map put it.</summary>
    public Func<SimEntity, Vector3>? Place { get; init; }
    /// <summary>Whether no wall is between two points; null = not known.</summary>
    public Func<Vector3, Vector3, bool>? Clear { get; init; }
    /// <summary>Whether somebody can walk from one place to another; unlike Route, which always says some way. Null = always.</summary>
    public Func<Vector3, Vector3, bool>? Reaches { get; init; }
    /// <summary>A way through the air, the goal included; null = there is none.</summary>
    public Func<Vector3, Vector3, IReadOnlyList<Vector3>?>? FlyRoute { get; init; }
    /// <summary>The map's nodes in the air.</summary>
    public Func<IReadOnlyList<Vector3>>? AirNodes { get; init; }
    /// <summary>Angles something has by now; null = those the map gave it.</summary>
    public Func<SimEntity, Vector3>? Facing { get; init; }
    /// <summary>Puts something somewhere or turns it (angles), for scripts.</summary>
    public Action<SimEntity, Vector3?, Vector3?>? Put { get; init; }
    /// <summary>How fast something goes (units a second) and turns (degrees a second about x, y and z); null = it doesn't.</summary>
    public Func<SimEntity, (Vector3 Way, Vector3 Turn)?>? Motion { get; init; }
    /// <summary>A script's SetVelocity and SetAngularVelocity, the same way.</summary>
    public Action<SimEntity, Vector3?, Vector3?>? Drive { get; init; }
    /// <summary>A text of scripts/titles.txt by its name; null = not found.</summary>
    public Func<string, ScreenTitle?>? Title { get; init; }
    /// <summary>The words for a name like "#BMS_Hint_Use", with or without the #; null = not found.</summary>
    public Func<string, string?>? Words { get; init; }
    public GameCredits? Credits { get; init; }
    /// <summary>A rule file of scripts/talker by its name; null = not found.</summary>
    public Func<string, ResponseRules?>? Rules { get; init; }
    /// <summary>The text of a VScript file by its name under scripts/vscripts; null = not found.</summary>
    public Func<string, string?>? Script { get; init; }
    public string MapName { get; init; } = "";
    public MapLoadKind Load { get; init; } = MapLoadKind.NewGame;
    public int Seed { get; init; }
    /// <summary>Guard against I/O loops that never advance time.</summary>
    public int MaxStepsPerRun { get; init; } = 1_000_000;
}

/// <summary>
/// A headless run of a map's entity I/O: the engine's event queue (CEventQueue in game/server/cbase.cpp) plus entity thinks, driving the
/// <see cref="EntityLogic"/> each pack handler supplies. Events fire in time order and, at equal times, in the order they were added; targets
/// resolve when the event fires (name, wildcard or procedural, then classname). Time is continuous (no 15 ms tick rounding).
/// </summary>
public sealed class LogicWorld
{
    sealed class Item
    {
        public double Time;
        public string? TargetName;
        public SimEntity? Target;
        public string Input = "";
        public IoValue Value;
        public SimEntity? Activator, Caller;
        public SimEntity? Owner;
        public string? Context;
        public Action? Think;
        public bool Cancelled;
    }

    readonly List<SimEntity> entities = [];
    readonly PriorityQueue<Item, (double Time, long Seq)> queue = new();
    readonly Dictionary<(SimEntity, string), Item> thinks = [];
    readonly PackSet packs;
    long seq;
    bool started;

    public LogicWorld(IEnumerable<Entity> lumpEntities, PackSet packs, LogicOptions? options = null)
    {
        this.packs = packs;
        Options = options ?? new LogicOptions();
        Random = new Random(Options.Seed);
        Player = new SimEntity(-1, null, "player", []);
        if (Options.Script is { } read) Scripts = new(this, read) { MapName = Options.MapName };
        foreach (var e in lumpEntities) Add(e, e.ClassName, e.KeyValues, e.Outputs.Select(SimConnection.From));
    }

    public LogicWorld(EntityLump lump, PackSet packs, LogicOptions? options = null) : this(lump.Entities, packs, options) { }

    public LogicOptions Options { get; }
    public Random Random { get; }
    public double Time { get; private set; }
    /// <summary>The runtime player: the default activator of injected inputs, and what !player/!activator resolve to.</summary>
    public SimEntity Player { get; }
    /// <summary>The env_fog_controller that players were given (SetFogController).</summary>
    public string? FogController { get; private set; }
    public IReadOnlyList<SimEntity> Entities => entities;
    /// <summary>The next of LevelChanges starts as a new game, not as a way on from here.</summary>
    public bool StartsOver { get; set; }
    /// <summary>Everyone who plays: where they stand, their eyes and which way those look (zero = not known). The host keeps it up to date.</summary>
    public List<(SimEntity Who, Vector3 Feet, Vector3 Eyes, Vector3 Look)> Watchers { get; } = [];
    /// <summary>Another player in the same world (co-op); targets named !player still mean <see cref="Player"/>.</summary>
    public SimEntity NewPlayer() => new(-1, null, "player", []);
    /// <summary>Asks the host to move an entity or player; <see cref="Teleports"/> holds the requests until it does.</summary>
    public void Teleport(SimEntity who, Vector3 origin, Vector3? angles) => Teleports.Enqueue((who, origin, angles));
    public Queue<(SimEntity Who, Vector3 Origin, Vector3? Angles)> Teleports { get; } = new();
    /// <summary>Runs the map's scripts; null = nobody gave any.</summary>
    public Script.ScriptHost? Scripts { get; }
    /// <summary>Asks the host to go on in another map; a landmark of that name is in both.</summary>
    /// <summary>env_physimpact and env_physexplosion that went off; whoever has the physics reads the rest from the entity.</summary>
    public Queue<SimEntity> Pushes { get; } = new();
    /// <summary>Loose things that were just made and fly: how fast (units a second) and how they turn (degrees a second about x, y and z).</summary>
    public Queue<(SimEntity What, System.Numerics.Vector3 Way, System.Numerics.Vector3 Turn)> Throws { get; } = new();
    /// <summary>Things whose <see cref="SimEntity.Paint"/> changed.</summary>
    public Queue<SimEntity> Painted { get; } = new();
    /// <summary>Light styles that lamps switch (32 and up): on or off.</summary>
    public Dictionary<int, bool> LightStyles { get; } = [];
    public Queue<(string Map, string Landmark, SimEntity? By)> LevelChanges { get; } = new();
    /// <summary>SetParent and its variants, for the host: parent null = let go; Snap = move onto the attachment.</summary>
    public Queue<(SimEntity Child, SimEntity? Parent, string? Attachment, bool Snap)> Attachments { get; } = new();

    /// <summary>Copies that stand in for a map entity that is gone (point_template): the host shows that one again.</summary>
    public Queue<SimEntity> Returned { get; } = new();

    /// <summary>Particle effects to start or stop, for a host that shows them.</summary>
    public Queue<ParticleRequest> Particles { get; } = new();

    /// <summary>What people should see over the picture, or feel.</summary>
    public Queue<ScreenRequest> Screen { get; } = new();

    /// <summary>Sounds to start, stop or change, for a host that plays them.</summary>
    public Queue<SoundRequest> Sounds { get; } = new();

    void Attach(SimEntity child, string? parent, string? attachment, bool snap, SimEntity? activator, SimEntity? caller)
    {
        var to = parent is { Length: > 0 } ? Find(parent, activator, caller).FirstOrDefault() : null;
        if (parent is { Length: > 0 } && to is null) return;
        child.Set("parentname", to?.Name ?? "");
        Attachments.Enqueue((child, to, attachment, snap));
    }
    public List<TraceEntry> Trace { get; } = [];
    /// <summary>env_global states (on/off) by name, read by logic_auto's globalstate and masters.</summary>
    public Dictionary<string, bool> Globals { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>env_global counters by state name.</summary>
    public Dictionary<string, int> GlobalCounters { get; } = new(StringComparer.OrdinalIgnoreCase);

    SimEntity Add(Entity? source, string className, IEnumerable<KeyValuePair<string, string>> kvs, IEnumerable<SimConnection> outputs)
    {
        var e = new SimEntity(entities.Count, source, className, kvs);
        e.Connections.AddRange(outputs);
        e.Handler = packs.Find(className)?.Handler;
        if (e.Handler?.CreateLogic(e) is { } logic)
        {
            logic.Self = e;
            logic.World = this;
            e.Logic = logic;
        }
        entities.Add(e);
        named = null;
        e.Renamed = () => named = null;
        return e;
    }

    /// <summary>Spawns then activates every entity (map load). Called by the first Run if not called explicitly.</summary>
    public void Start()
    {
        if (started) return;
        started = true;
        Scripts?.Begin();
        // Brushes that are clear until the map gives them an "Alpha": the converter has them, since they will be seen.
        foreach (var e in entities.Where(e => e.Name is not null && e.Get("rendermode") is not (null or "0") && e.Get("renderamt") is { } amount && IoValue.Atof(amount) <= 0))
            if (entities.Any(x => x.Connections.Any(c => c.Input.Equals("Alpha", StringComparison.OrdinalIgnoreCase) && c.Target.Equals(e.Name, StringComparison.OrdinalIgnoreCase)))) e.Drawn = false;
        foreach (var e in entities.ToList()) if (!e.Removed) { e.Logic?.Spawn(); Scripts?.Spawn(e); }
        foreach (var e in entities.ToList()) if (!e.Removed) { e.Logic?.Activate(); Scripts?.Activate(e); }
    }

    /// <summary>Asked for something to show when a template makes a second copy while the first is still there; null = it stays unseen.</summary>
    public Func<Entity, Entity?>? Another { get; set; }

    /// <summary>Creates an entity at runtime (point_template, env_entity_maker), spawned and activated immediately.</summary>
    /// <param name="spawn">A script's CreateByClassname only makes it: it gets its keys afterwards.</param>
    public SimEntity Create(IReadOnlyList<KeyValuePair<string, string>> kvs, Entity? source = null, bool spawn = true)
    {
        var entity = new Entity(-1, kvs);
        var outputs = new List<SimConnection>();
        foreach (var (k, v) in kvs)
            if (EntityConnection.TryParse(entity, k, v, out var c, out _)) outputs.Add(SimConnection.From(c!));
        var e = Add(source, entity.ClassName, kvs, outputs);
        if (source is not null) Returned.Enqueue(e);
        Trace.Add(new(Time, TraceKind.Spawned, e.ToString(), e.ClassName));
        if (!spawn) return e;
        e.Logic?.Spawn();
        Scripts?.Spawn(e);
        e.Logic?.Activate();
        Scripts?.Activate(e);
        return e;
    }

    public SimEntity? Find(string name) => Find(name, null, null).FirstOrDefault();
    public T? Logic<T>(string name) where T : EntityLogic => Find(name)?.Logic as T;

    /// <summary>FindEntityByName with procedural names (game/server/entitylist.cpp); no classname fallback.</summary>
    public IReadOnlyList<SimEntity> Find(string target, SimEntity? activator, SimEntity? caller)
    {
        var kind = EntityTarget.Classify(target).Kind;
        SimEntity?[] one = kind switch
        {
            TargetKind.Activator => [activator],
            TargetKind.Caller => [caller],
            TargetKind.Self => [caller], // the searching entity is the output's owner
            TargetKind.Player => [Player],
            TargetKind.Name or TargetKind.Wildcard => [],
            _ => [null],
        };
        if (kind is not (TargetKind.Name or TargetKind.Wildcard)) return [.. one.OfType<SimEntity>().Where(e => !e.Removed)];
        if (target.Contains('*')) return [.. entities.Where(e => !e.Removed && e.Name is not null && EntityTarget.NamesMatch(target, e.Name))];
        // Scripts fire dozens of inputs a second into maps of thousands.
        named ??= entities.Where(e => e is { Removed: false, Name: not null }).GroupBy(e => e.Name!, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.OrdinalIgnoreCase);
        return named.TryGetValue(target, out var all) ? [.. all.Where(e => !e.Removed)] : [];
    }
    Dictionary<string, SimEntity[]>? named;

    // --- event queue -------------------------------------------------------------------------------------------------------

    /// <summary>Queues an input by target name, resolved when it fires (CEventQueue::AddEvent).</summary>
    public void AddEvent(string target, string input, IoValue value, double delay, SimEntity? activator, SimEntity? caller) =>
        Enqueue(new Item { Time = Time + delay, TargetName = target, Input = input, Value = value, Activator = activator, Caller = caller });

    /// <summary>Queues an input to one entity.</summary>
    public void AddEvent(SimEntity target, string input, IoValue value, double delay, SimEntity? activator, SimEntity? caller) =>
        Enqueue(new Item { Time = Time + delay, Target = target, Input = input, Value = value, Activator = activator, Caller = caller });

    /// <summary>Injects an input like <c>ent_fire</c>: the player is activator and caller.</summary>
    public void Input(string target, string input, string parameter = "", double delay = 0) =>
        AddEvent(target, input, parameter.Length > 0 ? IoValue.String(parameter) : IoValue.Void, delay, Player, Player);

    /// <summary>Drops queued events this entity fired (CEventQueue::CancelEvents, used by logic_relay's CancelPending).</summary>
    public void CancelEvents(SimEntity caller)
    {
        foreach (var (item, _) in queue.UnorderedItems)
            if (item.Think is null && ReferenceEquals(item.Caller, caller)) item.Cancelled = true;
    }

    /// <summary>The largest delay among <paramref name="e"/>'s connections for <paramref name="output"/> (COutputEvent::GetMaxDelay).</summary>
    public float MaxDelay(SimEntity e, string output) =>
        e.Connections.Where(c => c.Output.Equals(output, StringComparison.OrdinalIgnoreCase)).Select(c => c.Delay).DefaultIfEmpty(0).Max();

    /// <summary>
    /// CBaseEntityOutput::FireOutput: queues every connection of <paramref name="output"/>. A connection's own parameter replaces the value
    /// (as a string), and finite connections count down and drop out at zero. The last one goes first: AddEventAction puts each new one at the head of the list, and what is due at
    /// the same time keeps that order. Maps count on it (SetParentAttachment stands before the SetParent it needs).
    /// </summary>
    public void FireOutput(SimEntity self, string output, IoValue value, SimEntity? activator, SimEntity? caller = null, double delay = 0)
    {
        caller ??= self;
        Trace.Add(new(Time, TraceKind.Output, self.ToString(), output, value.ToString()));
        Scripts?.Output(self, output, activator, caller);
        foreach (var c in Enumerable.Reverse(self.Connections).ToList())
        {
            if (!c.Output.Equals(output, StringComparison.OrdinalIgnoreCase)) continue;
            // The engine drops the extra fire delay when the connection has a parameter override.
            if (c.Parameter.Length == 0) AddEvent(c.Target, c.Input, value, c.Delay + delay, activator, caller);
            else AddEvent(c.Target, c.Input, IoValue.String(c.Parameter), c.Delay, activator, caller);
            if (c.TimesLeft == EntityConnection.FireAlways) continue;
            if (--c.TimesLeft == 0) self.Connections.Remove(c);
        }
    }

    // --- thinks ----------------------------------------------------------------------------------------------------------------

    public void Schedule(SimEntity owner, double delay, string context, Action action)
    {
        CancelThink(owner, context);
        var item = new Item { Time = Time + Math.Max(0, delay), Owner = owner, Context = context, Think = action };
        thinks[(owner, context)] = item;
        Enqueue(item);
    }

    public void CancelThink(SimEntity owner, string context)
    {
        if (thinks.Remove((owner, context), out var old)) old.Cancelled = true;
    }

    public double? NextThink(SimEntity owner, string context) => thinks.TryGetValue((owner, context), out var t) ? t.Time : null;

    void Enqueue(Item item) => queue.Enqueue(item, (item.Time, seq++));

    // --- running ---------------------------------------------------------------------------------------------------------------

    public void RunFor(double seconds) => RunUntil(Time + seconds);

    /// <summary>Services events and thinks up to <paramref name="time"/>, then sets the clock to it.</summary>
    public void RunUntil(double time)
    {
        Start();
        var steps = 0;
        while (queue.TryPeek(out var item, out var key) && key.Time <= time)
        {
            queue.Dequeue();
            if (item.Cancelled) continue;
            if (++steps > Options.MaxStepsPerRun)
                throw new InvalidOperationException($"more than {Options.MaxStepsPerRun} events before t={time}; an I/O loop doesn't advance time");
            Time = Math.Max(Time, item.Time);
            if (item.Think is not null)
            {
                thinks.Remove((item.Owner!, item.Context!));
                if (!item.Owner!.Removed) item.Think();
                continue;
            }
            Deliver(item);
        }
        Time = Math.Max(Time, time);
    }

    void Deliver(Item e)
    {
        if (e.Target is not null) { Accept(e.Target, e.Input, e.Value, e.Activator, e.Caller); return; }
        var targets = Find(e.TargetName!, e.Activator, e.Caller);
        if (targets.Count == 0 && EntityTarget.Classify(e.TargetName!).Kind is TargetKind.Name or TargetKind.Wildcard)
            targets = [.. entities.Where(x => !x.Removed && EntityTarget.NamesMatch(e.TargetName!, x.ClassName)),
                .. EntityTarget.NamesMatch(e.TargetName!, Player.ClassName) ? [Player] : Array.Empty<SimEntity>()];
        if (targets.Count == 0)
        {
            Trace.Add(new(Time, TraceKind.NotFound, e.TargetName!, e.Input, $"from {e.Caller}"));
            return;
        }
        foreach (var t in targets) Accept(t, e.Input, e.Value, e.Activator, e.Caller);
    }

    /// <summary>CBaseEntity::AcceptInput: converts the value to the declared parameter type, then runs the logic or a common input.</summary>
    public void Accept(SimEntity target, string input, IoValue value, SimEntity? activator, SimEntity? caller)
    {
        if (target.Removed) return;
        var port = target.Handler?.Inputs.FirstOrDefault(p => p.Name.Equals(input, StringComparison.OrdinalIgnoreCase))
                   ?? packs.CommonInputs.FirstOrDefault(p => p.Name.Equals(input, StringComparison.OrdinalIgnoreCase));
        if (port is not null && !value.TryConvert(port.ParamType, out value))
        {
            Trace.Add(new(Time, TraceKind.Rejected, target.ToString(), input, $"{value.Kind} '{value}' is not {port.ParamType}"));
            return;
        }
        Trace.Add(new(Time, TraceKind.Input, target.ToString(), input, $"{(value.Kind == IoValueKind.Void ? "" : $"'{value}' ")}from {caller?.ToString() ?? "?"}"));
        if (Scripts?.Input(target, input, value.Text, activator, caller) == true) return;
        if (target.Logic?.Input(input, new InputData(value, activator, caller)) == true) return;
        switch (input.ToLowerInvariant())
        {
            case "kill": Remove(target); return;
            case "killhierarchy": KillHierarchy(target); return;
            case "addoutput": AddOutput(target, value.Text); return;
            case "fireuser1" or "fireuser2" or "fireuser3" or "fireuser4":
                FireOutput(target, "OnUser" + input[^1], IoValue.Void, activator); return;
            case "setparent": Attach(target, value.Text.Split(',')[0], value.Text.Split(',').ElementAtOrDefault(1), false, activator, caller); return;
            case "setparentattachment" or "setparentattachmentmaintainoffset" when target.Get("parentname")?.Split(',')[0] is { Length: > 0 } now:
                Attach(target, now, value.Text, !input.EndsWith("offset", StringComparison.OrdinalIgnoreCase), activator, caller); return;
            case "clearparent": Attach(target, null, null, false, activator, caller); return;
            case "color": target.Paint = value.ToString(); Painted.Enqueue(target); return;
            case "setdamagefilter": return; // nothing hurts
            case "alpha": target.Drawn = value.AsFloat > 0; return; // in between isn't shown
            case "disabledraw": target.Drawn = false; return;
            case "enabledraw": target.Drawn = true; return;
            case "disableshadow" or "enableshadow" or "disablereceivingflashlight" or "enablereceivingflashlight": return; // shadows are baked, and nobody has a flashlight
            case "setfogcontroller" when target.ClassName == "player": FogController = value.Text; return;
            case "use" when target.Logic is not null: target.Logic.Use(activator, caller); return;
        }
        Trace.Add(new(Time, TraceKind.Unhandled, target.ToString(), input, target.Logic is null ? "no logic for this class" : "input not simulated"));
    }

    /// <summary>
    /// CBaseEntity::InputAddOutput: "&lt;key&gt; &lt;value&gt;" with ':' standing in for ',' becomes a keyvalue, which adds a connection when it
    /// is shaped like one (the engine checks the datamap for an output of that name).
    /// </summary>
    void AddOutput(SimEntity target, string text)
    {
        var space = text.IndexOf(' ');
        if (space < 0) { Trace.Add(new(Time, TraceKind.Rejected, target.ToString(), "AddOutput", $"bad string '{text}'")); return; }
        var key = text[..space];
        var value = text[(space + 1)..].Replace(':', ',');
        var probe = new Entity(-1, [new("classname", target.ClassName)]);
        if (EntityConnection.TryParse(probe, key, value, out var c, out _) && value.Contains(',')) target.Connections.Add(SimConnection.From(c!));
        else target.Set(key, value);
    }

    void KillHierarchy(SimEntity root)
    {
        if (root.Name is { } n)
            foreach (var child in entities.Where(e => !e.Removed && e.Get("parentname") is { } p && p.Split(',')[0].Equals(n, StringComparison.OrdinalIgnoreCase)).ToList())
                KillHierarchy(child);
        Remove(root);
    }

    /// <summary>UTIL_Remove: the entity stops receiving inputs and thinks; events it already queued still fire.</summary>
    public void Remove(SimEntity e)
    {
        if (e.Removed) return;
        e.Removed = true;
        foreach (var key in thinks.Keys.Where(k => ReferenceEquals(k.Item1, e)).ToList()) CancelThink(e, key.Item2);
        e.Logic?.OnRemove();
        Trace.Add(new(Time, TraceKind.Removed, e.ToString(), "Kill"));
    }

    public void Effect(SimEntity e, string name, string? detail = null) => Trace.Add(new(Time, TraceKind.Effect, e.ToString(), name, detail ?? ""));

    // --- host stimuli ----------------------------------------------------------------------------------------------------------

    public void StartTouch(string trigger, SimEntity? toucher = null) => Stimulus(trigger, "StartTouch", (l, a) => l.StartTouch(a!), toucher ?? Player);
    public void EndTouch(string trigger, SimEntity? toucher = null) => Stimulus(trigger, "EndTouch", (l, a) => l.EndTouch(a!), toucher ?? Player);
    /// <summary>A player +use on the entity.</summary>
    public void Use(string target, SimEntity? activator = null) => Stimulus(target, "Use", (l, a) => l.Use(a, a), activator ?? Player);
    public void Signal(string target, string signal, SimEntity? activator = null) => Stimulus(target, signal, (l, a) => l.Signal(signal, a), activator ?? Player);

    void Stimulus(string target, string what, Action<EntityLogic, SimEntity?> act, SimEntity? activator)
    {
        Start();
        foreach (var e in Find(target, activator, null)) Stimulus(e, what, act, activator);
    }

    void Stimulus(SimEntity e, string what, Action<EntityLogic, SimEntity?> act, SimEntity? activator)
    {
        Start();
        if (e.Removed) return;
        Trace.Add(new(Time, TraceKind.Stimulus, e.ToString(), what, $"by {activator}"));
        if (e.Logic is { } l) act(l, activator);
    }

    // For hosts that know the entity itself; most have no name.
    public void StartTouch(SimEntity trigger, SimEntity toucher) => Stimulus(trigger, "StartTouch", (l, a) => l.StartTouch(a!), toucher);
    public void EndTouch(SimEntity trigger, SimEntity toucher) => Stimulus(trigger, "EndTouch", (l, a) => l.EndTouch(a!), toucher);
    public void Signal(SimEntity target, string signal, SimEntity activator) => Stimulus(target, signal, (l, a) => l.Signal(signal, a), activator);
    public void Use(SimEntity target, SimEntity activator) => Stimulus(target, "Use", (l, a) => l.Use(a, a), activator);

    /// <summary>Bounds of the entity's brush model, when it has one and <see cref="LogicOptions.BrushBounds"/> knows it.</summary>
    public (Vector3 Mins, Vector3 Maxs)? BrushBounds(SimEntity e) =>
        ModelRef.Parse(e.Get("model")) is { Kind: ModelKind.Brush, BrushIndex: var i } ? Options.BrushBounds?.Invoke(i) : null;

    /// <summary>The trace as text, one line per entry.</summary>
    public string Dump(Func<TraceEntry, bool>? filter = null) => string.Join('\n', Trace.Where(filter ?? (_ => true)));
}
