using System.Numerics;
using SourcePacks;
using SourcePacks.Logic;

namespace SourcePack.Base;

// Triggers and filters. Semantics from hl2sdk sdk2013 game/server/triggers.cpp and filters.cpp. The host reports who is inside a volume
// (LogicWorld.StartTouch/EndTouch); the logic decides what the engine would fire.

/// <summary>
/// CBaseTrigger: a touch list of the entities that pass the filters. Disable ends every touch (the engine drops FSOLID_TRIGGER and re-runs
/// touch links), Enable starts touches for whoever is still inside.
/// </summary>
public class TriggerLogic : EntityLogic
{
    const int AllowClients = 1, AllowNpcs = 2, AllowPushables = 4, AllowPhysics = 8, AllowAll = 64;
    readonly List<SimEntity> inside = [];
    protected readonly List<SimEntity> Touching = [];
    protected bool Disabled;

    public bool Enabled => !Disabled;
    public IReadOnlyList<SimEntity> Touchers => Touching;

    protected override void Spawn() => Disabled = Bool("StartDisabled");

    public virtual bool PassesFilters(SimEntity other)
    {
        var isPlayer = ReferenceEquals(other, World.Player) || other.ClassName == "player";
        var allowed = Flag(AllowAll) || (Flag(AllowClients) && isPlayer) || (Flag(AllowNpcs) && (other.Logic is ICharacterLogic || other.ClassName.StartsWith("npc_", StringComparison.OrdinalIgnoreCase)))
                      || (Flag(AllowPushables) && other.ClassName == "func_pushable")
                      || (Flag(AllowPhysics) && (other.Logic is PhysicsPropLogic || other.ClassName == SourceEntities.Pellets.ClassName || other.ClassName.StartsWith("prop_physics", StringComparison.OrdinalIgnoreCase)));
        if (!allowed) return false;
        if (Key("filtername") is { Length: > 0 } f && World.Find(f) is { Logic: FilterLogic filter }) return filter.Passes(other);
        return true;
    }

    protected sealed override void StartTouch(SimEntity other)
    {
        if (!inside.Contains(other)) inside.Add(other);
        if (!Disabled) BeginTouch(other);
    }

    protected sealed override void EndTouch(SimEntity other)
    {
        inside.Remove(other);
        FinishTouch(other);
    }

    void BeginTouch(SimEntity other)
    {
        if (!PassesFilters(other)) return;
        var added = !Touching.Contains(other);
        if (added) Touching.Add(other);
        Fire("OnStartTouch", other);
        if (added && Touching.Count == 1) Fire("OnStartTouchAll", other);
        OnTouched(other);
    }

    void FinishTouch(SimEntity other)
    {
        if (!Touching.Remove(other)) return;
        Fire("OnEndTouch", other);
        if (Touching.Count == 0) Fire("OnEndTouchAll", other);
        OnUntouched(other);
    }

    /// <summary>Called after the touch outputs, for the subclass's own behaviour (fire OnTrigger, start hurting).</summary>
    protected virtual void OnTouched(SimEntity other) { }
    protected virtual void OnUntouched(SimEntity other) { }

    protected void SetEnabled(bool on)
    {
        if (on == !Disabled) return;
        Disabled = !on;
        if (on) foreach (var other in inside.Where(i => !i.Removed).ToList()) BeginTouch(other);
        else foreach (var e in Touching.ToList()) FinishTouch(e);
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "enable": SetEnabled(true); return true;
            case "disable": SetEnabled(false); return true;
            case "toggle": SetEnabled(Disabled); return true;
            case "touchtest": if (!Disabled) Fire(Touching.Count > 0 ? "OnTouching" : "OnNotTouching", Self); return true;
            case "starttouch": if (d.Caller is { } c) StartTouch(c); return true;
            case "endtouch": if (d.Caller is { } e) EndTouch(e); return true;
        }
        return false;
    }

    public override IReadOnlyDictionary<string, string> State =>
        new Dictionary<string, string> { ["enabled"] = (!Disabled).ToString(), ["touching"] = Touching.Count.ToString() };
}

/// <summary>Port docs every trigger shares (CBaseTrigger datadesc).</summary>
static class TriggerDocs
{
    public static readonly PortDoc[] Inputs =
    [
        new("Enable", "Turns the trigger on; whoever is already inside starts touching.", ["OnStartTouch", "OnStartTouchAll"]),
        new("Disable", "Turns the trigger off; every toucher ends its touch.", ["OnEndTouch", "OnEndTouchAll"]),
        new("Toggle", "Enable when off, else Disable.", ["OnStartTouch", "OnStartTouchAll", "OnEndTouch", "OnEndTouchAll"]),
        new("TouchTest", "Fires OnTouching or OnNotTouching (only while enabled).", ["OnTouching", "OnNotTouching"]),
        new("StartTouch", "Starts a touch by the caller.", ["OnStartTouch", "OnStartTouchAll"]),
        new("EndTouch", "Ends the caller's touch.", ["OnEndTouch", "OnEndTouchAll"]),
    ];

    public static readonly PortDoc[] Outputs =
    [
        new("OnStartTouch", "An entity passing the filters entered (activator: it)."),
        new("OnStartTouchAll", "The first entity entered an empty trigger."),
        new("OnEndTouch", "A touching entity left, or the trigger was disabled."),
        new("OnEndTouchAll", "The last touching entity left."),
        new("OnTouching", "TouchTest found touchers."),
        new("OnNotTouching", "TouchTest found none."),
    ];

    public static IReadOnlyList<IoPort> In(SourcePacks.EntitySchema fgd, params PortDoc[] more) => PortDocs.Describe(fgd.Inputs, [.. Inputs, .. more]);
    public static IReadOnlyList<IoPort> Out(SourcePacks.EntitySchema fgd, params PortDoc[] more) => PortDocs.Describe(fgd.Outputs, [.. Outputs, .. more]);
}

/// <summary>
/// CTriggerMultiple: fires OnTrigger on touch, then waits <c>wait</c> seconds (0 means 0.2); the engine's Touch runs every frame, so a
/// toucher still inside fires it again when the wait ends. A wait below 0 (trigger_once) removes the trigger 0.1 s after it fires.
/// </summary>
public class MultipleTriggerLogic(bool once) : TriggerLogic
{
    protected float Wait;
    bool waiting, done;

    protected override void Spawn()
    {
        base.Spawn();
        Wait = once ? -1 : Float("wait");
        if (Wait == 0) Wait = 0.2f;
    }

    protected override void OnTouched(SimEntity other) => ActivateMultiTrigger(other);

    void ActivateMultiTrigger(SimEntity activator)
    {
        if (waiting || done) return;
        Fire("OnTrigger", activator);
        if (Wait > 0)
        {
            waiting = true;
            Think(Wait, () =>
            {
                waiting = false;
                if (!Disabled && Touching.FirstOrDefault() is { } still) ActivateMultiTrigger(still);
            }, "wait");
        }
        else
        {
            done = true;
            Think(0.1, Remove, "wait");
        }
    }
}

public partial class TriggerMultipleHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = TriggerDocs.In(Fgd);
    public override IReadOnlyList<IoPort> Outputs { get; } = TriggerDocs.Out(Fgd,
        new PortDoc("OnTrigger", "Fired on touch by an entity passing the filters, then at most once per 'wait' seconds while something stays inside."));
    public override EntityLogic CreateLogic(SimEntity entity) => new MultipleTriggerLogic(false);
    public override SceneEntity Convert(HandlerContext context) => context.WithFeature("trigger", "spawnflags", "StartDisabled", "filtername", "wait");
}

/// <summary>
/// CTriggerRemove: whatever passes the filters and touches it is gone. INFRA's slots work this way: the fuse in your hand goes and the map shows one in its place.
/// </summary>
public sealed class RemoveTriggerLogic : TriggerLogic
{
    protected override void OnTouched(SimEntity other)
    {
        if (ReferenceEquals(other, World.Player) || other.ClassName == "player") return; // UTIL_Remove refuses players
        Fire("OnRemove", other);
        World.Remove(other);
    }
}

public partial class TriggerRemoveHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = TriggerDocs.In(Fgd);
    public override IReadOnlyList<IoPort> Outputs { get; } = TriggerDocs.Out(Fgd, new PortDoc("OnRemove", "Something was removed (activator: it)."));
    public override EntityLogic CreateLogic(SimEntity entity) => new RemoveTriggerLogic();
    public override SceneEntity Convert(HandlerContext context) => context.WithFeature("trigger", "spawnflags", "StartDisabled", "filtername");
}

public partial class TriggerOnceHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = TriggerDocs.In(Fgd);
    public override IReadOnlyList<IoPort> Outputs { get; } = TriggerDocs.Out(Fgd,
        new PortDoc("OnTrigger", "Fired on the first touch by an entity passing the filters; the trigger removes itself 0.1 s later."));
    public override EntityLogic CreateLogic(SimEntity entity) => new MultipleTriggerLogic(true);
    public override SceneEntity Convert(HandlerContext context) => context.WithFeature("trigger", "spawnflags", "StartDisabled", "filtername");
}

/// <summary>CTriggerHurt: damages touchers every 0.5 s (damage × 0.5 per tick), firing OnHurtPlayer/OnHurt each time.</summary>
public sealed class HurtTriggerLogic : TriggerLogic
{
    protected override void OnTouched(SimEntity other) { if (NextThink("hurt") is null) Think(0, Hurt, "hurt"); }

    void Hurt()
    {
        if (Disabled || Touching.Count == 0) return;
        var damage = Float("damage") * 0.5f;
        foreach (var e in Touching.ToList())
        {
            Effect("damage", $"{e} {damage.ToString(System.Globalization.CultureInfo.InvariantCulture)} type {Int("damagetype")}");
            Fire(ReferenceEquals(e, World.Player) ? "OnHurtPlayer" : "OnHurt", e);
        }
        Think(0.5, Hurt, "hurt");
    }

    protected override bool Input(string input, InputData d)
    {
        if (input.Equals("SetDamage", StringComparison.OrdinalIgnoreCase)) { Self.Set("damage", d.Value.ToString()); return true; }
        return base.Input(input, d);
    }
}

public partial class TriggerHurtHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = TriggerDocs.In(Fgd, new PortDoc("SetDamage", "Sets the damage per second.", Type: "float"));
    public override IReadOnlyList<IoPort> Outputs { get; } = TriggerDocs.Out(Fgd,
        new PortDoc("OnHurt", "A non-player toucher took damage (every 0.5 s while inside)."),
        new PortDoc("OnHurtPlayer", "A player toucher took damage (every 0.5 s while inside)."));
    public override EntityLogic CreateLogic(SimEntity entity) => new HurtTriggerLogic();
    public override SceneEntity Convert(HandlerContext context) =>
        context.WithFeature("hurt", "spawnflags", "StartDisabled", "filtername", "damage", "damagecap", "damagetype", "damagemodel", "nodmgforce");
}

/// <summary>CTriggerPush: pushes touchers along pushdir at speed while enabled (a host effect; no outputs of its own).</summary>
public sealed class PushTriggerLogic : TriggerLogic
{
    const int Clients = 1, Physics = 8, Once = 128, Everything = 64;
    const double OnceFor = 0.15;

    /// <summary>Where to and how fast, units per second.</summary>
    public Vector3 Velocity => Wind ? Forward(Self.Vector("angles")) * Float("speed", 200) : Words.Ahead(Self.Vector("pushdir")) * (Float("speed") is var s && s != 0 ? s : 100);
    /// <summary>It moves players who are in it right now. One that pushes once waits for somebody.</summary>
    public bool PushesPlayers => Enabled && !Wind && Flag(Clients | Everything) && (!Flag(Once) || pushing);
    public bool PushesThings => Enabled && Flag(Physics | Everything);
    /// <summary>CTriggerWind: blows loose things along, here without its gusts, and nobody else.</summary>
    bool Wind => Self.ClassName.Equals("trigger_wind", StringComparison.OrdinalIgnoreCase);

    protected override bool Input(string input, InputData d)
    {
        if (Wind && input.Equals("SetSpeed", StringComparison.OrdinalIgnoreCase)) { Self.Set("speed", d.Value.ToString()); return true; }
        return base.Input(input, d);
    }

    bool pushing;

    protected override void OnTouched(SimEntity other)
    {
        Effect("push.start", $"{other} dir {Key("pushdir")} speed {Key("speed")}");
        if (!Flag(Once) || pushing) return;
        pushing = true;
        Think(OnceFor, Remove, "pushed");
    }
    protected override void OnUntouched(SimEntity other) => Effect("push.stop", other.ToString());
}

public partial class TriggerPushHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = TriggerDocs.In(Fgd);
    public override IReadOnlyList<IoPort> Outputs { get; } = TriggerDocs.Out(Fgd);
    public override EntityLogic CreateLogic(SimEntity entity) => new PushTriggerLogic();
    public override SceneEntity Convert(HandlerContext context) => context.WithFeature("push", "spawnflags", "StartDisabled", "filtername", "pushdir", "speed", "alternateticksfix");
}

/// <summary>CTriggerTeleport: moves a toucher to the 'target' entity (keeping its offset from 'landmark' when set).</summary>
public sealed class TeleportTriggerLogic : TriggerLogic
{
    const int PreserveAngles = 0x20;

    protected override void OnTouched(SimEntity other)
    {
        Effect("teleport", $"{other} to {Key("target")}{(Key("landmark") is { Length: > 0 } l ? $" via landmark {l}" : "")}");
        if (World.Find(Key("target") ?? "", other, other).FirstOrDefault() is not { } target) return;
        // 'other' must know where it is (the host keeps a player's "origin" up to date) for the landmark offset.
        var mark = Key("landmark") is { Length: > 0 } name ? World.Find(name, other, other).FirstOrDefault() : null;
        World.Teleport(other, target.Vector("origin") + (mark is null ? default : other.Vector("origin") - mark.Vector("origin")), mark is null && !Flag(PreserveAngles) ? target.Vector("angles") : null);
    }
}

public partial class TriggerTeleportHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = TriggerDocs.In(Fgd);
    public override IReadOnlyList<IoPort> Outputs { get; } = TriggerDocs.Out(Fgd);
    public override EntityLogic CreateLogic(SimEntity entity) => new TeleportTriggerLogic();
    public override SceneEntity Convert(HandlerContext context) => context.WithFeature("teleport", "spawnflags", "StartDisabled", "filtername", "target", "landmark");
}

/// <summary>
/// CTriggerLook: while a player is inside and looking at 'target' (host signal "Look"/"LookAway"), LookTime seconds of looking fire OnTrigger, and again after as long,
/// unless flag 128 makes it once; 'timeout' seconds after entering without that, OnTimeout fires and there's no OnTrigger until they come in again.
/// </summary>
public sealed class LookTriggerLogic : TriggerLogic
{
    const int Once = 128, ByMovement = 256;
    bool late;

    /// <summary>What to look at; null = it isn't there.</summary>
    public SimEntity? Target => Key("target") is { Length: > 0 } t ? World.Find(t, null, Self).FirstOrDefault() : null;
    /// <summary>Cosine of the angle that still counts as looking at it.</summary>
    public float Cone => Float("FieldOfView", 0.9f);
    /// <summary>The way they move counts, not where they look.</summary>
    public bool Moving => Flag(ByMovement);

    /// <summary>Its Touch never asks who may: any player counts, also without the flag for them (INFRA's garage).</summary>
    public override bool PassesFilters(SimEntity other) => ReferenceEquals(other, World.Player) || other.ClassName == "player";

    protected override void OnTouched(SimEntity other)
    {
        late = false;
        if (Float("timeout") is var t and > 0) Think(t, () => { late = true; CancelThink("look"); Fire("OnTimeout", other); Done(); }, "timeout");
    }

    void Done() { if (Flag(Once)) Think(0, Remove, "remove"); }

    void Look(SimEntity by) => Think(Float("LookTime", 0.5f), () => { CancelThink("timeout"); Fire("OnTrigger", by); if (Flag(Once)) Done(); else Look(by); }, "look");

    protected override void Signal(string signal, SimEntity? activator)
    {
        if (late || Disabled || activator is null || !Touching.Contains(activator)) return;
        if (signal.Equals("Look", StringComparison.OrdinalIgnoreCase)) Look(activator);
        else if (signal.Equals("LookAway", StringComparison.OrdinalIgnoreCase)) CancelThink("look");
    }

    protected override void OnUntouched(SimEntity other) { CancelThink("look"); CancelThink("timeout"); }
}

public partial class TriggerLookHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = TriggerDocs.In(Fgd,
        new PortDoc("FieldOfView", "Sets the view cone (dot product) that counts as looking.", Type: "float"),
        new PortDoc("LookTime", "Sets how long the player must look.", Type: "float"));
    public override IReadOnlyList<IoPort> Outputs { get; } = TriggerDocs.Out(Fgd,
        new PortDoc("OnTrigger", "A player inside looked at 'target' for LookTime seconds; with flag 128 the trigger then removes itself."),
        new PortDoc("OnTimeout", "'timeout' seconds passed after a player entered without OnTrigger."));
    public override EntityLogic CreateLogic(SimEntity entity) => new LookTriggerLogic();
    public override SceneEntity Convert(HandlerContext context) =>
        context.WithFeature("look", "spawnflags", "StartDisabled", "filtername", "target", "LookTime", "FieldOfView", "timeout");
}

/// <summary>CChangeLevel: touching (unless flag 2 'disable touch') or the ChangeLevel input moves the session to 'map' through 'landmark'.</summary>
public sealed class ChangeLevelLogic : TriggerLogic
{
    const int NoTouch = 2, Chapter = 4;

    /// <summary>TouchChangeLevel takes any player; maps don't set the usual "who may touch" flags. A chapter's way back is shut unless you came from there.</summary>
    public override bool PassesFilters(SimEntity other) => ReferenceEquals(other, World.Player) || other.ClassName == "player";
    protected override void OnTouched(SimEntity other) { if (!Flag(NoTouch) && !(Flag(Chapter) && World.Options.Load == MapLoadKind.NewGame)) Change(other); }

    void Change(SimEntity? activator)
    {
        Fire("OnChangeLevel", activator);
        Effect("changelevel", $"{Key("map")} landmark {Key("landmark")}");
        if (Key("map") is { Length: > 0 } map) World.LevelChanges.Enqueue((map, Key("landmark") ?? "", activator));
    }

    protected override bool Input(string input, InputData d)
    {
        if (input.Equals("ChangeLevel", StringComparison.OrdinalIgnoreCase)) { Change(d.Activator); return true; }
        return base.Input(input, d);
    }
}

public partial class TriggerChangelevelHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = TriggerDocs.In(Fgd,
        new PortDoc("ChangeLevel", "Changes level now, as a touch would.", ["OnChangeLevel"]));
    public override IReadOnlyList<IoPort> Outputs { get; } = TriggerDocs.Out(Fgd,
        new PortDoc("OnChangeLevel", "Fired right before the level change."));
    public override EntityLogic CreateLogic(SimEntity entity) => new ChangeLevelLogic();
    public override SceneEntity Convert(HandlerContext context) => context.WithFeature("changelevel", "map", "landmark", "spawnflags", "StartDisabled");
}

public partial class TriggerTransitionHandler
{
    // CTriggerVolume is a passive volume: entities inside it (and the landmark's PVS) carry over on a changelevel. No I/O to simulate.
    public override SceneEntity Convert(HandlerContext context) => context.WithFeature("transition_volume");
}

/// <summary>CBaseFilter: PassesFilter for triggers, and TestActivator → OnPass/OnFail. 'Negated' inverts the result.</summary>
public abstract class FilterLogic : EntityLogic
{
    protected abstract bool Matches(SimEntity e);
    public virtual bool Passes(SimEntity e) => Matches(e) != Bool("Negated");

    protected override bool Input(string input, InputData d)
    {
        if (!input.Equals("TestActivator", StringComparison.OrdinalIgnoreCase)) return false;
        if (d.Activator is { } a) Fire(Passes(a) ? "OnPass" : "OnFail", a);
        return true;
    }
}

public sealed class NameFilterLogic : FilterLogic
{
    protected override bool Matches(SimEntity e) => e.Name is { } n && SourceEntities.EntityTarget.NamesMatch(Key("filtername") ?? "", n);
}

public sealed class ClassFilterLogic : FilterLogic
{
    protected override bool Matches(SimEntity e) => SourceEntities.EntityTarget.NamesMatch(Key("filterclass") ?? "", e.ClassName);
}

/// <summary>filter_multi: filtertype 0 = AND, 1 = OR over Filter01..05.</summary>
public sealed class MultiFilterLogic : FilterLogic
{
    protected override bool Matches(SimEntity e)
    {
        var filters = Enumerable.Range(1, 5).Select(i => Key($"Filter{i:00}")).OfType<string>().Where(n => n.Length > 0)
            .Select(n => World.Find(n)?.Logic).OfType<FilterLogic>().ToList();
        return Int("filtertype") == 1 ? filters.Count == 0 || filters.Any(f => f.Passes(e)) : filters.All(f => f.Passes(e));
    }
}

static class FilterDocs
{
    public static IReadOnlyList<IoPort> In(SourcePacks.EntitySchema fgd) => PortDocs.Describe(fgd.Inputs,
        new PortDoc("TestActivator", "Tests the activator against the filter.", ["OnPass", "OnFail"]));
    public static IReadOnlyList<IoPort> Out(SourcePacks.EntitySchema fgd) => PortDocs.Describe(fgd.Outputs,
        new PortDoc("OnPass", "TestActivator's activator passed."), new PortDoc("OnFail", "TestActivator's activator failed."));
}

public partial class FilterActivatorNameHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = FilterDocs.In(Fgd);
    public override IReadOnlyList<IoPort> Outputs { get; } = FilterDocs.Out(Fgd);
    public override EntityLogic CreateLogic(SimEntity entity) => new NameFilterLogic();
}

public partial class FilterActivatorClassHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = FilterDocs.In(Fgd);
    public override IReadOnlyList<IoPort> Outputs { get; } = FilterDocs.Out(Fgd);
    public override EntityLogic CreateLogic(SimEntity entity) => new ClassFilterLogic();
}

public partial class FilterMultiHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = FilterDocs.In(Fgd);
    public override IReadOnlyList<IoPort> Outputs { get; } = FilterDocs.Out(Fgd);
    public override EntityLogic CreateLogic(SimEntity entity) => new MultiFilterLogic();
}
