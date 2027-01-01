using System.Numerics;
using SourcePack.Base;
using SourcePacks;
using SourcePacks.Logic;

namespace SourcePack.HalfLife2;

/// <summary>
/// Someone busy at an info_node_hint: walks there (or is put there), plays the entry, stays in the busy animation for its time, plays the exit (CAI_ActBusyBehavior).
/// Scripts and scenes come first: they end it.
/// </summary>
sealed class BusyState(CharacterLogic who, ActBusyLogic goal, SimEntity hint, BusyAct act)
{
    public SimEntity Hint => hint;
    public ActBusyLogic Goal => goal;
    public BusyAct Act => act;
    /// <summary>There, and not only on the way.</summary>
    public bool Busy { get; internal set; }
    public bool Leaving { get; internal set; }
    public CharacterLogic Who => who;
}

/// <summary>ai_goal_actbusy (ai_behavior_actbusy.cpp): sends its actors to work positions (info_node_hint of type 12) whose 'hintactivity' is an entry of scripts/actbusy.txt.</summary>
public class ActBusyLogic : EntityLogic
{
    protected const string WorkPosition = "12"; // HINT_WORLD_WORK_POSITION
    const double Search = 10; // ai_actbusy_search_time
    const string Next = "busy next", Over = "busy over";

    protected bool Active { get; private set; }

    /// <summary>What a map's ForceNPCToActBusy says: "who [hint] [teleport] [nearest] [see:who] [$movement] [seconds]".</summary>
    public readonly record struct Order(string Who, string? Hint, bool Teleport, bool Nearest, string? Movement, double? Seconds)
    {
        public static Order Parse(string text, Func<string, bool> isHint)
        {
            var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var order = new Order(words.Length > 0 ? words[0] : "", null, false, false, null, null);
            for (var i = 1; i < words.Length; i++)
                if (i == 1 && isHint(words[i])) order = order with { Hint = words[i] };
                else if (words[i].StartsWith("teleport", StringComparison.OrdinalIgnoreCase)) order = order with { Teleport = true };
                else if (words[i].StartsWith("nearest", StringComparison.OrdinalIgnoreCase)) order = order with { Nearest = true };
                else if (words[i][0] == '$') order = order with { Movement = words[i][1..] };
                else if (i > 1 && !words[i].StartsWith("see:", StringComparison.OrdinalIgnoreCase)) order = order with { Seconds = IoValue.Atof(words[i]) };
            return order;
        }
    }

    protected override void Activate() { if (Bool("StartActive")) Enable(); }

    protected virtual void Enable()
    {
        if (Active) return;
        Active = true;
        foreach (var c in Actors()) Later(c, Search);
    }

    IEnumerable<CharacterLogic> Actors() => Key("actor") is { Length: > 0 } a ? World.Find(a, null, Self).Select(e => e.Logic).OfType<CharacterLogic>().ToList() : [];

    /// <summary>Looks for something to do by themselves every now and then.</summary>
    void Later(CharacterLogic c, double after) => World.Schedule(c.Self, after * (1 + World.Random.NextDouble()), Next, () =>
    {
        if (!Active || Self.Removed || c.Self.Removed || c.Busy is not null) return;
        if (c.Script is null && !c.Walking && Find(c, false) is { } place) Send(c, place.Hint, place.Act, false, null, null);
        else Later(c, Search);
    });

    static bool Taken(LogicWorld world, SimEntity hint) => world.Entities.Any(e => !e.Removed && e.Logic is CharacterLogic { Busy: { } b } && ReferenceEquals(b.Hint, hint));
    protected bool Taken(SimEntity hint) => Taken(World, hint);

    /// <summary>What a hint is for: the name of its act, and whether people appear there instead of walking up.</summary>
    static (string Name, bool Teleport) Work(string? activity) =>
        (activity ?? "").Split(' ', 2) is var p && p.Length > 1 ? (p[0], p[1].StartsWith("teleport", StringComparison.OrdinalIgnoreCase)) : (p[0], false);

    /// <summary>For choosing animations before the map runs: does a hint suit a character by its group?</summary>
    public static bool Suits(SourceEntities.Entity hint, SourceEntities.Entity who, string? group = null) =>
        hint.Get("hinttype") == WorkPosition && ((group ?? who.Get("hintgroup")) is not { Length: > 0 } g || g.Equals(hint.Get("Group"), StringComparison.OrdinalIgnoreCase));
    public static string ActOf(string? hintActivity) => Work(hintActivity).Name;

    BusyAct? Act(CharacterLogic c, SimEntity hint) => World.Options.Act?.Invoke(Work(hint.Get("hintactivity")).Name) is { } act && c.Info(act.Busy) is not null ? act : null;

    (SimEntity Hint, BusyAct Act)? Find(CharacterLogic c, bool nearest)
    {
        var range = Float("busysearchrange") is var r and > 0 ? r : 2048;
        var found = new List<(SimEntity Hint, BusyAct Act, float Away)>();
        foreach (var h in World.Entities)
        {
            if (h.Removed || h.Source is not { } s || h.Get("hinttype") != WorkPosition || HintLogic.IsOff(h) || !Suits(s, c.Self.Source ?? s, c.Self.Get("hintgroup"))) continue;
            var away = Vector3.Distance(h.Vector("origin"), c.Position);
            if (away <= range && !Taken(h) && Act(c, h) is { } act) found.Add((h, act, away));
        }
        if (found.Count == 0) return null;
        var pick = nearest ? found.MinBy(f => f.Away) : found[World.Random.Next(found.Count)];
        return (pick.Hint, pick.Act);
    }

    protected bool Force(CharacterLogic c, SimEntity? hint, bool teleport = false, bool nearest = false, string? movement = null, double? seconds = null)
    {
        // Whoever has to stand up first can't be sent on (the engine ignores that as well).
        if (c.Busy is { Busy: true, Act.Exit: { } exit } && c.Info(exit) is not null) return false;
        if (c.Script is not null)
        {
            World.Schedule(c.Self, 0.5, Next, () => Force(c, hint, teleport, nearest, movement, seconds));
            return true;
        }
        BusyAct? act = null;
        if (hint is null) { if (Find(c, nearest) is { } place) (hint, act) = place; }
        // Sent to a certain place, somebody without the animation (or whose animation couldn't be read) still goes there: INFRA's meeting starts when the boss has sat down.
        else if ((act = Act(c, hint)) is null)
        {
            Effect("warning", $"{c.Self} can't do '{hint.Get("hintactivity")}': stands there instead");
            act = new(ActOf(hint.Get("hintactivity")), CharacterLogic.Idle, null, null, 0, 0);
        }
        if (hint is null || act is null)
        {
            Effect("warning", $"no free place for {c.Self}");
            World.Schedule(c.Self, 2, Next, () => Force(c, null, teleport, nearest, movement, seconds));
            return false;
        }
        Send(c, hint, act, teleport, movement, seconds);
        return true;
    }

    void Send(CharacterLogic c, SimEntity hint, BusyAct act, bool teleport, string? movement, double? seconds)
    {
        c.Unbusy();
        World.CancelThink(c.Self, Next);
        var state = c.Busy = new(c, this, hint, act);
        c.Show();
        var at = hint.Vector("origin");
        if (World.Options.Floor?.Invoke(at, 160) is { } ground) at.Z = ground;
        var facing = hint.Vector("angles").Y;
        Moving(c);
        if (teleport || Work(hint.Get("hintactivity")).Teleport) { c.Place(at, facing); Arrived(); return; }
        c.GoTo(at, movement is not null && c.Info(movement) is not null ? movement : CharacterLogic.Walk, false, () =>
        {
            if (!ReferenceEquals(c.Busy, state)) return;
            var turn = c.Face(facing);
            c.Keep(CharacterLogic.Idle);
            if (turn > 0.01) World.Schedule(c.Self, turn, Over, Arrived); else Arrived();
        });

        void Arrived()
        {
            if (!ReferenceEquals(c.Busy, state)) return;
            Fire("OnNPCStartedEntry", c.Self); // INFRA's: chairs that move along
            Once(c, act.Entry, () =>
            {
                state.Busy = true;
                c.Play(act.Busy);
                World.FireOutput(hint, "OnNPCStartedUsing", IoValue.Void, c.Self);
                Fire("OnNPCStartedBusy", c.Self);
                Started(c);
                var most = seconds ?? act.Most;
                if (most > 0 && !Forever) World.Schedule(c.Self, Math.Min(act.Least, most) is var least ? least + World.Random.NextDouble() * (most - least) : 0, Over, () => Finish(c));
            });
        }
    }

    /// <summary>Plays something once and goes on; at once if they haven't got it.</summary>
    void Once(CharacterLogic c, string? sequence, Action then)
    {
        if (sequence is null || c.Info(sequence) is not { Seconds: > 0 } info) { then(); return; }
        c.Play(sequence);
        // Sitting down takes them from where they stood onto the seat, getting up takes them off it again (AutoMovement in TASK_ACTBUSY_PLAY_ENTRY and _EXIT).
        World.Schedule(c.Self, info.Seconds, Over, () => { if (!info.Looping) c.Moved(info); then(); });
    }

    /// <summary>They get up; <see cref="Finished"/> follows.</summary>
    protected void Finish(CharacterLogic c)
    {
        if (c.Busy is not { Leaving: false } state) return;
        state.Leaving = true;
        StartedLeaving(c);
        Once(c, state.Busy ? state.Act.Exit : null, () =>
        {
            if (!ReferenceEquals(c.Busy, state)) return;
            c.Unbusy();
            c.Keep(CharacterLogic.Idle);
            if (!state.Busy) return;
            Fire("OnNPCFinishedBusy", c.Self);
            Finished(c);
            if (Active && !Forever) Later(c, Search);
        });
    }

    protected virtual bool Forever => false;
    protected virtual void Moving(CharacterLogic c) { }
    protected virtual void Started(CharacterLogic c) { }
    protected virtual void StartedLeaving(CharacterLogic c) { }
    protected virtual void Finished(CharacterLogic c) { }
    /// <summary>Something else took them away.</summary>
    protected internal virtual void Lost(CharacterLogic c) { }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "activate": Enable(); return true;
            case "deactivate":
                Active = false;
                foreach (var c in World.Entities.Select(e => e.Logic).OfType<CharacterLogic>().Where(c => ReferenceEquals(c.Busy?.Goal, this)).ToList()) Finish(c);
                return true;
            case "setbusysearchrange": Self.Set("busysearchrange", d.Value.Text); return true;
            case "forcethisnpctoactbusy":
                if (World.Find(d.Value.Text, d.Activator, d.Caller).Select(e => e.Logic).OfType<CharacterLogic>().FirstOrDefault() is { } person) Force(person, null, false, false, null, null);
                else Effect("warning", $"nobody called '{d.Value.Text}'");
                return true;
            case "forcethisnpctoleave":
                if ((World.Find(d.Value.Text, d.Activator, d.Caller).FirstOrDefault() ?? d.Activator)?.Logic is CharacterLogic leaver && ReferenceEquals(leaver.Busy?.Goal, this)) Finish(leaver);
                return true;
            case "forcenpctoactbusy":
                var order = Order.Parse(d.Value.Text, n => World.Find(n) is { } e && e.ClassName.StartsWith("info_", StringComparison.OrdinalIgnoreCase));
                if (World.Find(order.Who, d.Activator, d.Caller).Select(e => e.Logic).OfType<CharacterLogic>().FirstOrDefault() is not { } who) { Effect("warning", $"nobody called '{order.Who}'"); return true; }
                Force(who, order.Hint is { } h ? World.Find(h) : null, order.Teleport, order.Nearest, order.Movement, order.Seconds);
                return true;
        }
        return false;
    }

    public override IReadOnlyDictionary<string, string> State => new Dictionary<string, string> { ["active"] = Active ? "1" : "0" };
}

/// <summary>ai_goal_actbusy_queue: people in line at node01, node02, ...; "MoveQueueUp" sends the first one to 'node_exit' and the others move up, but not past a player standing in the line.</summary>
public sealed class ActBusyQueueLogic : ActBusyLogic
{
    const int Most = 20;
    readonly SimEntity?[] nodes = new SimEntity?[Most];
    readonly bool[] blocked = new bool[Most];
    CharacterLogic? exiting;
    int count = -1;

    protected override bool Forever => true;

    protected override void Enable()
    {
        if (Active) return;
        for (var i = 0; i < Most; i++) nodes[i] = Key($"node{i + 1:00}") is { Length: > 0 } n ? World.Find(n) : null;
        base.Enable();
        Recount();
        Think(5, Check, "queue");
    }

    void Check()
    {
        if (On(0) is null) MoveUp();
        Think(5, Check, "queue");
    }

    CharacterLogic? On(int i) => nodes[i] is { } n ? World.Entities.Where(e => !e.Removed).Select(e => e.Logic).OfType<CharacterLogic>().FirstOrDefault(c => ReferenceEquals(c.Busy?.Hint, n)) : null;

    void Recount()
    {
        var last = 0;
        for (var i = 0; i < Most; i++) if (blocked[i] || On(i) is not null) last = i + 1;
        if (last == count) return;
        count = last;
        Fire("OnQueueMoved", Self, IoValue.Integer(count));
    }

    void MoveUp() { if (NextThink("up") is null) Think(0.3 + 0.2 * World.Random.NextDouble(), MoveUpNow, "up"); }

    void MoveUpNow()
    {
        for (var gap = 0; gap < Most - 1; gap++)
        {
            if (nodes[gap] is null || blocked[gap] || On(gap) is not null) continue;
            for (var i = gap + 1; i < Most && !blocked[i]; i++)
                if (On(i) is { Busy.Leaving: false } c) { Force(c, nodes[gap]); break; }
        }
        Recount();
    }

    protected override void Moving(CharacterLogic c) => Recount();
    protected override void Started(CharacterLogic c) => MoveUp();
    protected override void StartedLeaving(CharacterLogic c) { if (ReferenceEquals(c, exiting)) Fire("OnNPCStartedLeavingQueue", c.Self); }

    protected override void Finished(CharacterLogic c)
    {
        if (ReferenceEquals(c, exiting))
        {
            exiting = null;
            if (Key("node_exit") is { Length: > 0 } n && World.Find(n) is { } exit) c.GoTo(exit.Vector("origin"), CharacterLogic.Walk, false, () => c.Keep(CharacterLogic.Idle));
            Fire("OnNPCLeftQueue", c.Self);
        }
        Recount();
        MoveUp();
    }

    protected internal override void Lost(CharacterLogic c) { if (Active) { Recount(); MoveUp(); } }

    protected override bool Input(string input, InputData d)
    {
        var node = d.Value.AsInt - 1;
        switch (input.ToLowerInvariant())
        {
            case "movequeueup":
                for (var i = 0; i < Most; i++)
                {
                    if (On(i) is { } c && (c.Busy!.Busy || !Bool("mustreachfront"))) { exiting = c; if (c.Busy.Busy) Finish(c); else { c.Unbusy(); Finished(c); } break; }
                    if (Bool("mustreachfront")) break;
                }
                return true;
            case "playerstartedblocking" when node is >= 0 and < Most:
                blocked[node] = true;
                PushBack(On(node), node);
                Recount();
                return true;
            case "playerstoppedblocking" when node is >= 0 and < Most:
                blocked[node] = false;
                Recount();
                MoveUp();
                return true;
        }
        return base.Input(input, d);
    }

    /// <summary>Whoever stood where the player is now takes the next place, and so does whoever stood there.</summary>
    void PushBack(CharacterLogic? c, int from)
    {
        while (c is not null)
        {
            var next = from + 1;
            while (next < Most && (nodes[next] is null || blocked[next])) next++;
            if (next >= Most) return;
            var displaced = On(next);
            if (!Force(c, nodes[next])) return;
            (c, from) = (displaced, next);
        }
    }
}

sealed class ActBusyHandler(bool queue) : EntityHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = [new("Activate", "void"), new("Deactivate", "void"), new("SetBusySearchRange", "float"), new("ForceNPCToActBusy", "string"), new("ForceThisNPCToActBusy", "string"),
        .. queue ? [new IoPort("MoveQueueUp", "void"), new IoPort("PlayerStartedBlocking", "integer"), new IoPort("PlayerStoppedBlocking", "integer")] : Array.Empty<IoPort>()];
    public override IReadOnlyList<IoPort> Outputs { get; } = [new("OnNPCStartedEntry", "void"), new("OnNPCStartedBusy", "void"), new("OnNPCFinishedBusy", "void"), new("OnNPCLeft", "void"),
        .. queue ? [new IoPort("OnQueueMoved", "integer"), new IoPort("OnNPCLeftQueue", "void"), new IoPort("OnNPCStartedLeavingQueue", "void")] : Array.Empty<IoPort>()];
    public override EntityLogic CreateLogic(SimEntity entity) => queue ? new ActBusyQueueLogic() : new ActBusyLogic();
}
