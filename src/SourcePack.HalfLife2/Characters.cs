using System.Numerics;
using SourcePack.Base;
using SourcePacks;
using SourcePacks.Logic;

namespace SourcePack.HalfLife2;

/// <summary>
/// Someone scripts can place, walk and animate. Between scripts they stand in their idle animation. Sequences are names or activities ("ACT_IDLE"), which the
/// host resolves against the model.
/// </summary>
public sealed partial class CharacterLogic : EntityLogic, IAnimatedLogic, ICharacterLogic
{
    public const string Idle = "ACT_IDLE", Walk = "ACT_WALK", Run = "ACT_RUN";
    const int Template = 2048; // an npc_template_maker's pattern, not a person
    const int StaysUp = 4; // SF_NPC_FALL_TO_GROUND
    static readonly HashSet<string> Flies = new(StringComparer.OrdinalIgnoreCase) { "npc_strider", "npc_barnacle", "npc_combine_camera", "npc_crow", "infra_crow", "npc_cscanner", "npc_clawscanner", "npc_manhack", "npc_pigeon", "npc_seagull" };
    const float TurnRate = 300, FallbackWalk = 80, FallbackRun = 200; // degrees/s, units/s

    Vector3[] path = [];
    double[] marks = []; // time at each point of the path
    double turnStart;
    float turnFrom, yaw;

    public bool Visible { get; private set; }
    public string? Sequence { get; private set; }
    public int Plays { get; private set; }
    public float PlaybackRate { get; private set; } = 1;
    public float From { get; private set; }
    double since; // when it was started, or its rate last changed
    float cycle;  // where it was then, 0-1
    /// <summary>What they do apart from a scene's gestures.</summary>
    string basis = Idle;
    /// <summary>A scene's sequence, for as long as its event lasts: gestures go over this one then (CBaseFlex::ProcessSequenceSceneEvent).</summary>
    string? over;
    double overDone; // when it has got to its end, where it stays
    string Under => over ?? basis;
    /// <summary>Seconds until a scene's sequence is only held; gestures wait for that, because clips have them over a pose or a loop.</summary>
    internal double OverMoves => over is null ? 0 : Math.Max(0, overDone - Now);
    /// <summary>Sequences this character may be asked for without a script naming them.</summary>
    public static readonly string[] Always = [Idle];

    internal ScriptedSequenceLogic? Script;
    internal BusyState? Busy;
    public bool Scripted => Script is not null;

    /// <summary>Stops being busy where they are, without the exit animation.</summary>
    internal void Unbusy()
    {
        if (Busy is not { } state) return;
        Busy = null;
        World.CancelThink(Self, "busy over");
        CancelThink("walk");
        Place(Position, Yaw);
        World.FireOutput(state.Hint, "OnNPCStoppedUsing", IoValue.Void, Self);
        if (!state.Leaving) state.Goal.Lost(this);
    }

    /// <summary>People by name, or by class when nobody is called that (FindEntityGeneric).</summary>
    public static IEnumerable<SimEntity> Called(LogicWorld world, string name, SimEntity? activator, SimEntity? self) =>
        world.Find(name, activator, self) is { Count: > 0 } named ? named.Where(e => e.Logic is not CharacterLogic { Dead: true }) : world.Entities.Where(e => !e.Removed && e.Logic is CharacterLogic { Dead: false } && e.ClassName.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The engine never spawns a pattern (mapentities.cpp): nobody finds, hears or bumps into it.</summary>
    protected override void Activate()
    {
        if (Flag(Template)) { World.Remove(Self); return; }
        if (Fliers.Contains(Self.ClassName) || IsAircraft) StartFlying();
        if (IsBird) return;
        StartFighting();
        StartAiming();
        // CAI_BaseNPC::StartTargetHandling: they set out along a path at once, unless something else has got them by then.
        if (FirstCorner(World, Self) is not null) Think(0.1, () => { if (Script is null && Busy is null && !Walking && FirstCorner(World, Self) is { } corner && Reaches(corner.Vector("origin"))) PathCornerLogic.Send(this, corner, Walk, true); }, "path");
    }

    /// <summary>Where the path starts that somebody has: people set out at once, birds when they are startled.</summary>
    public static SimEntity? FirstCorner(LogicWorld world, SimEntity who) =>
        who.Get("target") is { Length: > 0 } t && world.Find(t) is { Logic: PathCornerLogic } corner ? corner : null;

    /// <summary>Without a way there the engine leaves them where they are: INFRA spawns the same person on three floors, with a path on one.</summary>
    bool Reaches(Vector3 goal) => Flying || World.Options.Reaches?.Invoke(Position, goal) != false;



    protected override void OnRemove() { var state = Busy; Busy = null; state?.Goal.Lost(this); }

    protected override void Spawn()
    {
        var at = Self.Vector("origin");
        // CAI_BaseNPC::StartNPC sets them on the ground.
        if (!Flag(StaysUp) && !IsAircraft && !Flies.Contains(Self.ClassName) && Key("parentname") is not { Length: > 0 } && World.Options.Floor?.Invoke(at, 512) is { } ground) at.Z = ground;
        path = [at];
        marks = [0];
        yaw = turnFrom = Self.Vector("angles").Y;
        // Asleep "waiting for input": not drawn until woken (CAI_BaseNPC::Sleep).
        Visible = !Flag(Template) && Int("sleepstate") != 3;
        Play(Idle);
    }

    /// <summary>In the axes of whatever carries them, as the map placed it.</summary>
    public Vector3 Position
    {
        get
        {
            var i = Segment();
            if (i >= path.Length - 1) return path[^1];
            var share = marks[i + 1] > marks[i] ? (Now - marks[i]) / (marks[i + 1] - marks[i]) : 1;
            return Vector3.Lerp(path[i], path[i + 1], (float)Math.Clamp(share, 0, 1));
        }
    }

    public float Yaw
    {
        get
        {
            if (watching?.Invoke() is { } seen && seen - Position is var d && MathF.Abs(d.X) + MathF.Abs(d.Y) > 1) return MathF.Atan2(d.Y, d.X) * 180 / MathF.PI;
            // While walking, each stretch of the path turns them.
            var (from, to, since) = (turnFrom, yaw, turnStart);
            for (var i = 0; i < path.Length - 1 && Now >= marks[i]; i++)
            {
                from = Turned(from, to, marks[i] - since);
                (to, since) = (Heading(path[i], path[i + 1], to), marks[i]);
            }
            return Turned(from, to, Now - since);
        }
    }

    int Segment() { var i = 0; while (i < path.Length - 1 && Now >= marks[i + 1]) i++; return i; }
    static float Heading(Vector3 a, Vector3 b, float same) => MathF.Abs(b.X - a.X) + MathF.Abs(b.Y - a.Y) < 0.1f ? same : MathF.Atan2(b.Y - a.Y, b.X - a.X) * 180 / MathF.PI;
    static float Difference(float from, float to) => MathF.IEEERemainder(to - from, 360);
    static float Turned(float from, float to, double seconds) => Difference(from, to) is var d && MathF.Abs(d) <= TurnRate * seconds ? to : from + MathF.Sign(d) * (float)(TurnRate * Math.Max(0, seconds));

    internal void Play(string sequence)
    {
        if (Dead && sequence != Collapse) return;
        CancelThink("over");
        over = null;
        (Sequence, basis, PlaybackRate, From) = (sequence, sequence, 1, 0);
        Plays++;
    }

    /// <summary>Only when they aren't at it already: an idle needn't start over.</summary>
    internal void Keep(string sequence) { if (!string.Equals(basis, sequence, StringComparison.OrdinalIgnoreCase)) Play(sequence); }

    public Action? Leaving { get; set; }
    public bool Walking => NextThink("walk") is not null;

    /// <summary>The scene whose clip they play.</summary>
    internal SceneLogic? Scene;
    string? inScene;

    /// <summary>Plays the clip for how they stand or walk, from where the scene has got to; goes on with it when it's at the right place already.</summary>
    internal void InScene(Func<string?, string> clip, double at, float rate, double slack)
    {
        if (Dead) return;
        // Held by a script, or busy with something: that comes first, as it did before.
        var wanted = Script is not null || Busy is not null ? null : clip(Walking ? basis : basis.Equals(Idle, StringComparison.OrdinalIgnoreCase) ? null : "-");
        if (wanted is null || Info(wanted) is not { Seconds: > 0 } info || at > info.Seconds) { LeaveClip(); return; }
        if (Sequence == wanted && PlaybackRate == rate && Math.Abs(cycle + (Now - since) * rate - at) <= slack) return;
        CancelThink("over");
        over = null;
        // The place in seconds, not a share: the clip is as long as the scene.
        (Sequence, inScene, PlaybackRate, From, since, cycle) = (wanted, wanted, rate, (float)at, Now, (float)at);
        Plays++;
    }

    internal void LeaveScene() { Scene = null; LeaveClip(); }

    internal void LeaveClip()
    {
        if (inScene is null) return;
        var showing = Sequence == inScene;
        inScene = null;
        if (!showing) return;
        (Sequence, PlaybackRate, From) = (basis, 1, 0);
        Plays++;
    }

    /// <summary>A scene's gesture over what they are doing, from a point of its animation on; false = can't. <paramref name="speed"/> = share of the animation per second.</summary>
    internal bool Gesture(string gesture, float at, double speed)
    {
        if (Walking || Dead) return false;
        var name = $"{Under}+{gesture}";
        if (Info(name) is not { Seconds: > 0 } info) return false;
        var goesOn = string.Equals(Sequence, name, StringComparison.OrdinalIgnoreCase) && Math.Abs(cycle + (Now - since) * PlaybackRate / info.Seconds - at) < 0.02;
        PlaybackRate = (float)Math.Clamp(speed * info.Seconds, 0, 4);
        (since, cycle) = (Now, at);
        if (goesOn) return true;
        (Sequence, From) = (name, at * info.Seconds);
        Plays++;
        return true;
    }

    internal void EndGesture()
    {
        if (Sequence is null || !Sequence.StartsWith(Under + "+", StringComparison.OrdinalIgnoreCase)) return;
        // One that doesn't loop has got to its end by now.
        (Sequence, PlaybackRate, From) = (Under, 1, over is { } o && Info(o) is { Looping: false } info ? info.Seconds : 0);
        Plays++;
    }

    /// <summary>The scene that asked for this sequence is off.</summary>
    internal void EndOver(string sequence)
    {
        if (over is null || !over.Equals(sequence, StringComparison.OrdinalIgnoreCase)) return;
        CancelThink("over");
        over = null;
        (Sequence, PlaybackRate, From) = (basis, 1, 0);
        Plays++;
    }

    /// <summary>Plays something for a while and then goes on with what they were doing; false = can't.</summary>
    internal bool Over(string sequence, double seconds)
    {
        if (Walking || Dead || seconds <= 0) return false;
        if (Info(sequence) is not { Seconds: > 0 } info) return false;
        (Sequence, PlaybackRate, From) = (sequence, 1, 0);
        (over, overDone) = (sequence, info.Looping ? Now : Now + info.Seconds);
        Plays++;
        Think(seconds, () =>
        {
            if (!info.Looping && seconds >= info.Seconds) Moved(info);
            // A gesture that outlasts it goes on over what they did before.
            var gesture = Sequence is { } now && now.StartsWith(sequence + "+", StringComparison.OrdinalIgnoreCase) ? now[(sequence.Length + 1)..] : null;
            var (at, speed) = gesture is not null && Info(Sequence!) is { Seconds: > 0 } g ? ((float)Math.Min(1, cycle + (Now - since) * PlaybackRate / g.Seconds), PlaybackRate / g.Seconds) : (0, 0);
            over = null;
            if (gesture is not null && Gesture(gesture, at, speed)) return;
            (Sequence, PlaybackRate, From) = (basis, 1, 0);
            Plays++;
        }, "over");
        return true;
    }

    internal SequenceInfo? Info(string sequence) => World.Options.Sequence?.Invoke(Key("model") ?? "", sequence);

    internal void Show() => Visible = !Flag(Template);

    public void Place(Vector3 at, float facing)
    {
        if (Dead && Sequence == Collapse) return;
        CancelThink("walk");
        CancelThink("corner");
        (path, marks) = ([at], [Now]);
        (turnFrom, yaw, turnStart) = (facing, facing, Now);
    }

    /// <summary>Turns on the spot; returns the seconds it takes.</summary>
    internal double Face(float facing)
    {
        var from = Yaw;
        Place(Position, facing);
        turnFrom = from;
        return Math.Abs(Difference(from, facing)) / TurnRate;
    }

    internal void GoTo(Vector3 goal, string sequence, bool run, Action arrived)
    {
        if (Dead) return;
        Leaving?.Invoke();
        var from = Position;
        if (Vector3.Distance(from, goal) < 1) { arrived(); return; }
        // Sent by a script or a scene: no curves, and there at a set time.
        var flying = Flying;
        if (IsScanner) sequence = Idle;
        var speed = IsScanner ? ScannerSpeed : Info(sequence) is { Seconds: > 0 } i && new Vector2(i.Travel.X, i.Travel.Y).Length() is var d && d > 1 ? d / i.Seconds : run ? FallbackRun : FallbackWalk;
        var facing = Yaw;
        // On a vehicle places are counted from where the map put it, so its ground isn't there.
        IReadOnlyList<Vector3> way = flying || Key("parentname") is { Length: > 0 } ? [] : World.Options.Route?.Invoke(from, goal) ?? [];
        path = way.Count > 0 ? [from, .. way] : [from, goal];
        marks = new double[path.Length];
        marks[0] = Now;
        for (var k = 1; k < path.Length; k++) marks[k] = marks[k - 1] + Vector3.Distance(path[k - 1], path[k]) / speed;
        (turnFrom, yaw, turnStart) = (facing, facing, Now);
        // Past a corner they walk on; the steps don't start over.
        if (Sequence != sequence || PlaybackRate != 1) Play(sequence);
        Think(marks[^1] - Now, () => { var last = Yaw; Place(path[^1], last); arrived(); }, "walk");
    }

    /// <summary>What a sequence with movement of its own did to them, once it's over.</summary>
    internal void Moved(SequenceInfo by)
    {
        var facing = Yaw;
        var (sin, cos) = MathF.SinCos(facing * MathF.PI / 180);
        Place(Position + new Vector3(by.Travel.X * cos - by.Travel.Y * sin, by.Travel.X * sin + by.Travel.Y * cos, by.Travel.Z), facing + by.Turn);
    }

    protected override bool Input(string input, InputData d)
    {
        if (!input.Equals("Wake", StringComparison.OrdinalIgnoreCase)) return FightingInput(input, d) || FlyingInput(input, d) || AircraftInput(input, d) || ChatInput(input, d) || Burning.Takes(World, Self, input, d, true);
        Show();
        return true;
    }

    /// <summary>What they say by themselves and may answer: nobody does either here. What a map lets someone remember is kept, for a report to show.</summary>
    bool ChatInput(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "addcontext": Self.Set("ResponseContext", string.Join(',', (Key("ResponseContext") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Where(c => c.Split(':')[0] != d.Value.ToString().Split(':')[0]).Append(d.Value.ToString()))); return true;
            case "removecontext": Self.Set("ResponseContext", string.Join(',', (Key("ResponseContext") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Where(c => c.Split(':')[0] != d.Value.ToString().Split(':')[0]))); return true;
            case "clearcontext": Self.Set("ResponseContext", ""); return true;
            case "gagenable" or "gagdisable" or "enablespeakwhilescripting" or "disablespeakwhilescripting" or "forgetentity" or "updateenemymemory" or "enablereceivingflashlight" or "disablereceivingflashlight"
                or "enablearmorrecharge" or "disablearmorrecharge": return true;
            case "holsterweapon" or "unholsterweapon" or "holsteranddestroyweapon" or "setreadinesspanic" or "setreadinesslow" or "setreadinessmedium" or "setreadinesshigh" or "lockreadiness" or "enablearmorrecharge" or "disablearmorrecharge": return true; // no weapons in hands
            case "enableplayercollision" or "disableplayercollision": return true;
            case "turnbonefollowerson" or "turnbonefollowersoff" or "setthrowtarget" or "setpickuptarget" or "startwaitandcatch" or "stopwaitandcatch" or "setthrowarcmodifier" or "startcatchthrowbehavior" or "stopcatchthrowbehavior" or "playerpickupdog": return true; // Dog throws nothing by himself
            case "toggle" or "enable" or "disable" or "setangry" or "setidle" when Self.ClassName.Equals("npc_combine_camera", StringComparison.OrdinalIgnoreCase): return true; // it watches nobody
            // CBaseAnimating::BecomeRagdollOnClient: they drop where they stand, and nobody calls it dying.
            case "becomeragdoll": Die(Self, false); return true;
        }
        return false;
    }

    public override IReadOnlyDictionary<string, string> State => new Dictionary<string, string>
    {
        ["sequence"] = Sequence ?? "", ["at"] = FormattableString.Invariant($"{Position.X:0} {Position.Y:0} {Position.Z:0}"), ["yaw"] = FormattableString.Invariant($"{Yaw:0}"),
    };
}

/// <summary>
/// CAI_ScriptedSequence (scripted.cpp): takes a character ('m_iszEntity', by name or class), brings it here the way 'm_fMoveTo' says, plays 'm_iszPlay' and maybe a
/// "post idle", then lets go. Scripts of one name wait for each other; a second script for the same character waits its turn.
/// </summary>
public sealed class ScriptedSequenceLogic : EntityLogic
{
    const int Repeatable = 4, StartOnSpawn = 16, LoopInPostIdle = 256, HighPriority = 512;
    enum MoveTo { None, Walk, Run, Custom, Instant, Face }
    enum Step { Free, Moving, Ready, Playing, PostIdle }

    CharacterLogic? who;
    ScriptedSequenceLogic? next;
    Step step;
    bool waitForBegin, over;

    /// <summary>Every sequence it may ask a character for.</summary>
    public static IEnumerable<string> Sequences(SourceEntities.Entity e)
    {
        foreach (var key in new[] { "m_iszPlay", "m_iszIdle", "m_iszPostIdle", "m_iszEntry" }) if (e.Get(key) is { Length: > 0 } s) yield return s;
        switch (e.Get("m_fMoveTo"))
        {
            case "1": yield return CharacterLogic.Walk; break;
            case "2": yield return CharacterLogic.Run; break;
            case "3": yield return e.Get("m_iszCustomMove") is { Length: > 0 } custom ? custom : CharacterLogic.Walk; break;
        }
    }

    bool Named => Self.Name is { Length: > 0 };

    protected override void Spawn()
    {
        if (Named && !Flag(StartOnSpawn)) return;
        waitForBegin = Named;
        Think(1, Grab, "grab");
    }

    void Grab()
    {
        if (who is not null || over) return;
        if (Find() is { } found) Start(found);
        else Think(1, Grab, "grab");
    }

    CharacterLogic? Find()
    {
        if (Key("m_iszEntity") is not { Length: > 0 } name) return null;
        var here = Self.Vector("origin");
        var radius = Float("m_flRadius");
        var able = CharacterLogic.Called(World, name, null, Self).Where(e => !e.Removed).Select(e => e.Logic).OfType<CharacterLogic>().Where(c => radius <= 0 || Vector3.Distance(c.Position, here) <= radius).ToList();
        return able.Find(c => c.Script is null) ?? able.Find(c => c.Script!.next is null || !c.Script.next.Flag(HighPriority));
    }

    void Start(CharacterLogic c)
    {
        who = c;
        if (c.Script is { } busy && !ReferenceEquals(busy, this))
        {
            if (busy.next is { } pushed && !ReferenceEquals(pushed, this)) pushed.who = null;
            busy.next = this;
            // Something that goes round and round makes room at once.
            if (busy.step == Step.PostIdle || (busy.step == Step.Playing && busy.Bool("m_bLoopActionSequence"))) busy.Finish();
            return;
        }
        c.Unbusy();
        c.Script = this;
        next = Key("m_iszNextScript") is { Length: > 0 } n ? World.Find(n)?.Logic as ScriptedSequenceLogic : null;
        step = Step.Moving;
        c.Show();
        c.Leaving?.Invoke();
        Carry();
        var here = Self.Vector("origin");
        var facing = Self.Vector("angles").Y;
        switch ((MoveTo)Int("m_fMoveTo"))
        {
            case MoveTo.Walk: c.GoTo(here, CharacterLogic.Walk, false, Arrived); break;
            case MoveTo.Run: c.GoTo(here, CharacterLogic.Run, true, Arrived); break;
            case MoveTo.Custom: c.GoTo(here, Key("m_iszCustomMove") is { Length: > 0 } custom ? custom : CharacterLogic.Walk, false, Arrived); break;
            case MoveTo.Instant: c.Place(here, facing); Ready(); break;
            case MoveTo.Face: Arrived(); break;
            default: Ready(); break;
        }
    }

    /// <summary>In the engine whoever stands on a train goes with it; here they go with whatever carries the script.</summary>
    void Carry()
    {
        if (Key("parentname")?.Split(',')[0] is { Length: > 0 } p && World.Find(p) is { } carrier && !string.Equals(who!.Self.Get("parentname")?.Split(',')[0], p, StringComparison.OrdinalIgnoreCase))
        {
            who.Self.Set("parentname", p);
            World.Attachments.Enqueue((who.Self, carrier, null, false));
        }
    }

    void Arrived()
    {
        var turn = who!.Face(Self.Vector("angles").Y);
        who.Keep(Key("m_iszIdle") is { Length: > 0 } idle ? idle : CharacterLogic.Idle);
        if (turn > 0.01) Think(turn, Ready, "act"); else Ready();
    }

    void Ready()
    {
        step = Step.Ready;
        if (waitForBegin) { who!.Keep(Key("m_iszIdle") is { Length: > 0 } idle ? idle : CharacterLogic.Idle); return; }
        // DelayStart: everyone in scripts of this name has to be on their mark.
        var group = Named ? World.Entities.Where(e => !e.Removed && string.Equals(e.Name, Self.Name, StringComparison.OrdinalIgnoreCase)).Select(e => e.Logic).OfType<ScriptedSequenceLogic>().Where(s => s.who is not null).ToList() : [this];
        if (group.Any(s => s.step == Step.Moving)) { who!.Keep(Key("m_iszIdle") is { Length: > 0 } idle ? idle : CharacterLogic.Idle); return; }
        foreach (var s in group) if (s.step == Step.Ready) s.Act();
    }

    void Act()
    {
        step = Step.Playing;
        if (Key("m_iszEntry") is { Length: > 0 } entry) Run(entry, Action);
        else Action();
    }

    void Action()
    {
        Fire("OnBeginSequence", Self);
        if (Key("m_iszPlay") is { Length: > 0 } play) Run(play, Done);
        else Done();
    }

    void Run(string sequence, Action after)
    {
        who!.Play(sequence);
        var info = who.Info(sequence);
        Moments(sequence, info);
        Think(Math.Max(info?.Seconds ?? 1, 0.05), () =>
        {
            if (info is { Looping: false } i) who.Moved(i);
            after();
        }, "act");
    }

    const int MostEvents = 8; // MAX_SCRIPT_EVENTS

    /// <summary>The animation says when a baton hits; the script has outputs for that.</summary>
    void Moments(string sequence, SequenceInfo? info)
    {
        var events = (info?.Events ?? []).Where(e => e.Number is >= 1 and <= MostEvents).ToList();
        var seconds = info?.Seconds ?? 1;
        // An animation that couldn't be read mustn't stop the map.
        if (sequence == Key("m_iszPlay"))
            foreach (var n in Self.Source?.Outputs.Select(o => o.Output).Distinct(StringComparer.OrdinalIgnoreCase) ?? [])
                if (n.StartsWith("OnScriptEvent", StringComparison.OrdinalIgnoreCase) && int.TryParse(n.AsSpan(13), out var number) && events.All(e => e.Number != number))
                {
                    events.Add((seconds / 2, number));
                    Effect("estimated", $"'{sequence}' doesn't say when {n} comes; halfway");
                }
        for (var i = 0; i < events.Count; i++)
        {
            var output = $"OnScriptEvent{events[i].Number:00}";
            Think(Math.Clamp(events[i].At, 0, seconds), () => Fire(output, Self), $"event {i}");
        }
    }

    void Done()
    {
        if (Bool("m_bLoopActionSequence") && next is null && Key("m_iszPlay") is { Length: > 0 } play)
        {
            if (who!.Info(play) is { Looping: true }) return; // plays on by itself
            Run(play, Done);
            return;
        }
        var post = Key("m_iszPostIdle") is { Length: > 0 } idle && next is null ? idle : null;
        if (post is not null) { step = Step.PostIdle; Run(post, PostIdleDone); }
        Fire("OnEndSequence", null);
        if (post is null) PostIdleDone();
    }

    void PostIdleDone()
    {
        if (step == Step.PostIdle && Flag(LoopInPostIdle) && next is null && Key("m_iszPostIdle") is { Length: > 0 } post)
        {
            if (who!.Info(post) is { Looping: true }) return;
            Run(post, PostIdleDone);
            return;
        }
        Fire("OnPostIdleEndSequence", null);
        Finish();
    }

    void Finish()
    {
        CancelThink("act");
        for (var i = 0; i < MostEvents; i++) CancelThink($"event {i}");
        var (c, then) = (who!, next);
        Release();
        if (!Flag(Repeatable)) { over = true; Think(0.1, Remove, "remove"); }
        if (then is { over: false } && !then.Self.Removed) then.Start(c);
        else c.Keep(CharacterLogic.Idle);
    }

    void Release()
    {
        if (who is { } c && ReferenceEquals(c.Script, this)) c.Script = null;
        (who, next, step) = (null, null, Step.Free);
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "beginsequence":
                if (over) return true;
                waitForBegin = false;
                if (who is null) { CancelThink("grab"); Grab(); }
                else if (step == Step.Ready && ReferenceEquals(who.Script, this)) Ready();
                return true;
            case "movetoposition":
                if (over || who is not null) return true;
                waitForBegin = true;
                CancelThink("grab");
                Grab();
                return true;
            case "cancelsequence":
                CancelThink("grab");
                CancelThink("act");
                if (who is null) return true;
                Fire("OnCancelSequence", null);
                if (step is Step.Moving or Step.Ready) Fire("OnCancelFailedSequence", null);
                var c = who;
                var mine = ReferenceEquals(c.Script, this);
                if (!mine && c.Script?.next is { } queued && ReferenceEquals(queued, this)) c.Script.next = null;
                if (mine) c.Place(c.Position, c.Yaw);
                Release();
                if (mine) c.Keep(CharacterLogic.Idle);
                return true;
        }
        return false;
    }

    protected override void OnRemove()
    {
        if (who is not { } c || !ReferenceEquals(c.Script, this)) return;
        c.Place(c.Position, c.Yaw);
        Release();
        c.Keep(CharacterLogic.Idle);
    }

    public override IReadOnlyDictionary<string, string> State => new Dictionary<string, string> { ["step"] = step.ToString(), ["who"] = who?.Self.ToString() ?? "" };
}
