using System.Globalization;
using System.Numerics;
using SourcePacks;
using SourcePacks.Logic;

namespace SourcePack.Base;

// Small classes that watch something and tell. From game/server/pointanglesensor.cpp, logicentities.cpp, triggers.cpp, modelentities.cpp and filters.cpp.

/// <summary>Looks at something over and over; the engine does it every tick.</summary>
public abstract class WatchingLogic : EntityLogic
{
    protected const double Often = 0.05;

    protected Vector3 Place(SimEntity e) => World.Options.Place?.Invoke(e) ?? e.Vector("origin");
    protected Vector3 Facing(SimEntity e) => Forward(World.Options.Facing?.Invoke(e) ?? e.Vector("angles"));
    protected static IoValue Value(Vector3 v) => IoValue.String(string.Create(CultureInfo.InvariantCulture, $"{v.X:0.###} {v.Y:0.###} {v.Z:0.###}"));
}

/// <summary>Watches 'target' while it is on.</summary>
public abstract class SensorLogic : WatchingLogic
{
    bool disabled;
    protected SimEntity? Target { get; private set; }

    protected override void Spawn() => disabled = Bool("StartDisabled");
    protected override void Activate() => Aim(Key("target"), null, null);

    void Aim(string? name, SimEntity? activator, SimEntity? caller)
    {
        Target = name is { Length: > 0 } ? World.Find(name, activator, caller).FirstOrDefault() : null;
        Go();
    }

    void Go()
    {
        if (disabled || Target is not { Removed: false }) { CancelThink("watch"); return; }
        Think(Often, () => { if (Target is { Removed: false }) Watch(Target); Go(); }, "watch");
    }

    protected abstract void Watch(SimEntity target);

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "enable": disabled = false; break;
            case "disable": disabled = true; break;
            case "toggle": disabled = !disabled; break;
            case "settargetentity": Aim(d.Value.Text, d.Activator, d.Caller); return true;
            default: return false;
        }
        Go();
        return true;
    }
}

/// <summary>CPointAngleSensor: whether 'target' has pointed at 'lookatname' for 'duration' seconds, within 'tolerance' degrees.</summary>
public sealed class AngleSensorLogic : SensorLogic
{
    const int UseTargetFacing = 1;
    double? since;
    bool told;

    float Limit => MathF.Cos(Float("tolerance") * MathF.PI / 180);

    /// <summary>1 = straight at it; null = there is nothing to look at.</summary>
    float? Dot()
    {
        if (Target is not { } who || World.Find(Key("lookatname") ?? "") is not { } at) return null;
        var way = Flag(UseTargetFacing) ? Facing(at) : Place(at) - Place(who);
        return way.LengthSquared() < 1e-6f ? null : Vector3.Dot(Vector3.Normalize(way), Facing(who));
    }

    protected override void Watch(SimEntity target)
    {
        Fire("TargetDir", Self, Value(Facing(target)));
        if (Dot() is not { } dot) return;
        if (dot < Limit) (since, told) = (null, false);
        else if (!told && Now >= (since ??= Now) + Float("duration") - 1e-6) { told = true; Fire("OnFacingLookat", Self); }
        Fire("FacingPercentage", Self, IoValue.Float(Limit >= 1 ? dot >= 1 ? 1 : 0 : Math.Clamp((dot - Limit) / (1 - Limit), 0, 1)));
    }

    protected override bool Input(string input, InputData d)
    {
        if (!input.Equals("Test", StringComparison.OrdinalIgnoreCase)) return base.Input(input, d);
        Fire(Dot() >= Limit ? "OnFacingLookat" : "OnNotFacingLookat", d.Activator);
        return true;
    }
}

/// <summary>CPointProximitySensor: how far 'target' is, or how far along the way this points (flag 1).</summary>
public sealed class ProximitySensorLogic : SensorLogic
{
    const int AlongAxis = 1;

    protected override void Watch(SimEntity target)
    {
        var way = Place(target) - Place(Self);
        Fire("Distance", Self, IoValue.Float(Flag(AlongAxis) ? MathF.Abs(Vector3.Dot(Facing(Self), way)) : way.Length()));
    }
}

/// <summary>CLogicLineToEntity: the way from 'source' to 'target'.</summary>
public sealed class LineToLogic : WatchingLogic
{
    protected override void Activate() => Think(Often, Tell, "watch");

    void Tell()
    {
        SimEntity End(string key) => Key(key) is { Length: > 0 } n && World.Find(n) is { } e ? e : Self;
        Fire("Line", Self, Value(Place(End("target")) - Place(End("source"))));
        Think(Often, Tell, "watch");
    }
}

/// <summary>CLogicCompareInteger: whether all the numbers it was given are the same, or the same as its own. Each sender has one place.</summary>
public sealed class MultiCompareLogic : EntityLogic
{
    readonly Dictionary<SimEntity, int> values = [];

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "inputvalue":
                values[d.Caller ?? Self] = d.Value.AsInt;
                if (NextThink("compare") is null) Think(0, () => Compare(d.Activator), "compare");
                return true;
            case "comparevalues": Compare(d.Activator); return true;
        }
        return false;
    }

    void Compare(SimEntity? activator)
    {
        var want = Bool("ShouldComparetoValue") || values.Count == 0 ? Int("IntegerValue") : values.Values.First();
        Fire(values.Values.All(v => v == want) ? "OnEqual" : "OnNotEqual", activator);
    }
}

/// <summary>CTriggerProximity: how near whoever is inside has come to 'measuretarget', 0 to 1.</summary>
public sealed class ProximityTriggerLogic : TriggerLogic
{
    float last = -1;

    protected override void OnTouched(SimEntity other) { if (NextThink("measure") is null) Think(0, Measure, "measure"); }

    void Measure()
    {
        if (Disabled || Touching.Count == 0 || World.Find(Key("measuretarget") ?? "") is not { } to) return;
        Vector3 Place(SimEntity e) => World.Options.Place?.Invoke(e) ?? e.Vector("origin");
        var radius = Float("radius") is var r and not 0 ? r : 32;
        var nearest = Touching.MinBy(e => Vector3.Distance(Place(e), Place(to)))!;
        var share = Vector3.Distance(Place(nearest), Place(to)) / radius;
        if (share <= 1 && share != last) Fire("NearestEntityDistance", nearest, IoValue.Float(last = share));
        Think(0.05, Measure, "measure");
    }
}

/// <summary>CTriggerBrush: tells who touches it, all but those 'InputFilter' leaves out.</summary>
public sealed class TriggerBrushLogic : TriggerLogic
{
    const int NoPlayers = 1, NoNpcs = 2, NoPushables = 4, NoTouch = 8, NoUse = 16;

    bool Lets(SimEntity? e)
    {
        var not = Int("InputFilter");
        return e is null || !((not & NoPlayers) != 0 && (ReferenceEquals(e, World.Player) || e.ClassName == "player") || (not & NoNpcs) != 0 && e.Logic is ICharacterLogic || (not & NoPushables) != 0 && e.ClassName == "func_pushable");
    }

    public override bool PassesFilters(SimEntity other) => (Int("InputFilter") & NoTouch) == 0 && Lets(other);
    protected override void Use(SimEntity? activator, SimEntity? caller) { if ((Int("InputFilter") & NoUse) == 0 && Lets(activator)) Fire("OnUse", activator); }
}

/// <summary>FilterTeam. Everybody here is in no team, which is number 0.</summary>
public sealed class TeamFilterLogic : FilterLogic { protected override bool Matches(SimEntity e) => (int)e.Float("TeamNum") == Int("filterteam"); }

/// <summary>FilterDamageType: it is for damage. Whatever else asks passes, or doesn't when 'Negated'.</summary>
public sealed class DamageTypeFilterLogic : FilterLogic
{
    public bool Lets(int kind) => (Int("damagetype") == kind) != Bool("Negated");
    protected override bool Matches(SimEntity e) => true;
}

/// <summary>CFilterEnemy, as far as it goes without enemies: only the one it names can fail, by being too near or too far to be one. Nobody fights here, so all pass.</summary>
public sealed class EnemyFilterLogic : FilterLogic
{
    protected override bool Matches(SimEntity e) => true;
    public override bool Passes(SimEntity e) => true;
}

public partial class PointAnglesensorHandler { public override EntityLogic CreateLogic(SimEntity entity) => new AngleSensorLogic(); }
public partial class FilterDamageTypeHandler { public override EntityLogic CreateLogic(SimEntity entity) => new DamageTypeFilterLogic(); }
public partial class FilterEnemyHandler { public override EntityLogic CreateLogic(SimEntity entity) => new EnemyFilterLogic(); }
/// <summary>A train that can be shot to pieces, which nobody does here.</summary>
public partial class FuncTanktrainHandler { public override EntityLogic CreateLogic(SimEntity entity) => new TrackTrainLogic(); }
/// <summary>Glass and tiles. The engine breaks them pane by pane; here the whole of it goes at once.</summary>
public partial class FuncBreakableSurfHandler { public override EntityLogic CreateLogic(SimEntity entity) => new BreakableLogic(); }

static class SensorClasses
{
    static IoPort[] Named(params string[] names) => [.. names.Select(n => new IoPort(n, "void"))];

    public static void Register(PackRegistrar r) => r
        .Handle("point_proximity_sensor", new PlainHandler<ProximitySensorLogic>([.. Named("Enable", "Disable", "Toggle"), new("SetTargetEntity", "string")], ["Distance"]))
        .Handle("logic_lineto", new PlainHandler<LineToLogic>([], ["Line"]))
        .Handle("logic_multicompare", new PlainHandler<MultiCompareLogic>([new("InputValue", "integer"), new("CompareValues", "void")], ["OnEqual", "OnNotEqual"]))
        .Handle("trigger_proximity", new PlainHandler<ProximityTriggerLogic>(Named("Enable", "Disable", "Toggle", "TouchTest"), ["NearestEntityDistance", "OnStartTouch", "OnEndTouch", "OnStartTouchAll", "OnEndTouchAll"]))
        .Handle("trigger_brush", new PlainHandler<TriggerBrushLogic>(Named("Enable", "Disable"), ["OnStartTouch", "OnEndTouch", "OnUse"]))
        .Handle("filter_activator_team", new PlainHandler<TeamFilterLogic>(Named("TestActivator"), ["OnPass", "OnFail"]));
}
