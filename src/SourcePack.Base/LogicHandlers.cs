using SourcePacks;
using SourcePacks.Logic;

namespace SourcePack.Base;

// Logic entities. Semantics from alliedmodders/hl2sdk sdk2013 game/server/logicrelay.cpp, logicentities.cpp and logicauto.cpp.

public partial class LogicRelayHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = PortDocs.Describe(Fgd.Inputs,
        new("Trigger", "Fires OnTrigger unless disabled or waiting for refire. Without 'Allow fast retrigger' (2) it then ignores Trigger until its last OnTrigger event has fired; with 'Only trigger once' (1) it removes itself.", ["OnTrigger"]),
        new("Enable", "Allows Trigger."),
        new("Disable", "Ignores Trigger (pending outputs still fire)."),
        new("Toggle", "Flips enabled/disabled."),
        new("CancelPending", "Drops queued events this relay fired and ends the refire wait."),
        new("EnableRefire", "Posted by the relay to itself after its longest OnTrigger delay + 1 ms; ends the refire wait."));
    public override IReadOnlyList<IoPort> Outputs { get; } = PortDocs.Describe(Fgd.Outputs,
        new("OnTrigger", "Fired by Trigger; activator is the Trigger's activator."),
        new("OnSpawn", "Fired 0.01 s after map spawn when connected (self-starts templates); removes the relay with flag 1."));
    public override EntityLogic CreateLogic(SimEntity entity) => new LogicRelayLogic();
    public override SceneEntity Convert(HandlerContext context) => context.WithFeature("relay", "StartDisabled", "spawnflags");
}

public sealed class LogicRelayLogic : EntityLogic
{
    const int RemoveOnFire = 1, AllowFastRetrigger = 2;
    bool disabled, waitForRefire;

    protected override void Spawn() => disabled = Bool("StartDisabled");

    protected override void Activate()
    {
        if (Self.Connections.Any(c => c.Output.Equals("OnSpawn", StringComparison.OrdinalIgnoreCase)))
            Think(0.01, () =>
            {
                Fire("OnSpawn", Self);
                if (Flag(RemoveOnFire)) Remove();
            });
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "enable": disabled = false; return true;
            case "disable": disabled = true; return true;
            case "toggle": disabled = !disabled; return true;
            case "enablerefire": waitForRefire = false; return true;
            case "cancelpending": World.CancelEvents(Self); waitForRefire = false; return true;
            case "trigger":
                if (disabled || waitForRefire) return true;
                Fire("OnTrigger", d.Activator);
                if (Flag(RemoveOnFire)) Remove();
                else if (!Flag(AllowFastRetrigger))
                {
                    waitForRefire = true;
                    World.AddEvent(Self, "EnableRefire", IoValue.Void, World.MaxDelay(Self, "OnTrigger") + 0.001, Self, Self);
                }
                return true;
        }
        return false;
    }

    public bool Enabled => !disabled;
    public override IReadOnlyDictionary<string, string> State =>
        new Dictionary<string, string> { ["enabled"] = (!disabled).ToString(), ["waitForRefire"] = waitForRefire.ToString() };
}

public partial class LogicTimerHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = PortDocs.Describe(Fgd.Inputs,
        new("Enable", "Starts the timer: next OnTimer after RefireTime (or a random time in [LowerRandomBound, UpperRandomBound])."),
        new("Disable", "Stops the timer."),
        new("Toggle", "Enable when disabled, else Disable."),
        new("FireTimer", "Fires the timer now (if enabled) and restarts the interval.", ["OnTimer", "OnTimerHigh", "OnTimerLow"]),
        new("RefireTime", "Sets the interval (min 0.01 s) and restarts it when it changed.", Type: "float"),
        new("ResetTimer", "Restarts the interval if enabled."),
        new("AddToTimer", "Delays the pending fire if enabled.", Type: "float"),
        new("SubtractFromTimer", "Brings the pending fire closer (to now at most) if enabled.", Type: "float"),
        new("UseRandomTime", "Sets the random-interval mode (applies at the next restart).", Type: "integer"),
        new("LowerRandomBound", "Sets the random interval's lower bound.", Type: "float"),
        new("UpperRandomBound", "Sets the random interval's upper bound.", Type: "float"));
    public override IReadOnlyList<IoPort> Outputs { get; } = PortDocs.Describe(Fgd.Outputs,
        new("OnTimer", "Fired every interval while enabled (activator: the timer)."),
        new("OnTimerHigh", "Up/down mode (flag 1): fired on alternate intervals, starting with OnTimerLow."),
        new("OnTimerLow", "Up/down mode (flag 1): fired on the first and every other interval."));
    public override EntityLogic CreateLogic(SimEntity entity) => new LogicTimerLogic();
    public override SceneEntity Convert(HandlerContext context) =>
        context.WithFeature("timer", "RefireTime", "StartDisabled", "UseRandomTime", "LowerRandomBound", "UpperRandomBound", "spawnflags");
}

public sealed class LogicTimerLogic : EntityLogic
{
    const float MinInterval = 0.01f;
    const int UpDown = 1;
    bool disabled, upDownState;
    float refire, lower, upper;
    int useRandom;

    protected override void Spawn()
    {
        disabled = Bool("StartDisabled");
        refire = Float("RefireTime");
        useRandom = Int("UseRandomTime");
        lower = Float("LowerRandomBound");
        upper = Float("UpperRandomBound");
        if (useRandom == 0 && refire < MinInterval) refire = MinInterval;
        if (!disabled && (refire > 0 || useRandom != 0)) Enable(); else Disable();
    }

    void Enable() { disabled = false; ResetTimer(); }
    void Disable() { disabled = true; CancelThink(); }

    void ResetTimer()
    {
        if (disabled) return;
        if (useRandom != 0) refire = lower + (float)World.Random.NextDouble() * (upper - lower);
        Think(refire, FireTimer);
    }

    void FireTimer()
    {
        if (disabled) return;
        if (Flag(UpDown))
        {
            Fire(upDownState ? "OnTimerHigh" : "OnTimerLow", Self);
            upDownState = !upDownState;
        }
        else Fire("OnTimer", Self);
        ResetTimer();
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "enable": Enable(); return true;
            case "disable": Disable(); return true;
            case "toggle": if (disabled) Enable(); else Disable(); return true;
            case "firetimer": FireTimer(); return true;
            case "resettimer": ResetTimer(); return true;
            case "refiretime":
                var t = Math.Max(MinInterval, d.Value.AsFloat);
                if (refire != t) { refire = t; ResetTimer(); }
                return true;
            case "addtotimer":
                if (!disabled && NextThink() is { } next) Think(next - Now + d.Value.AsFloat, FireTimer);
                return true;
            case "subtractfromtimer":
                if (!disabled && NextThink() is { } n) Think(n - Now <= d.Value.AsFloat ? 0 : n - Now - d.Value.AsFloat, FireTimer);
                return true;
            case "userandomtime": useRandom = d.Value.AsInt; return true;
            case "lowerrandombound": lower = d.Value.AsFloat; return true;
            case "upperrandombound": upper = d.Value.AsFloat; return true;
        }
        return false;
    }

    public bool Enabled => !disabled;
    public double? NextFire => NextThink();
    public override IReadOnlyDictionary<string, string> State =>
        new Dictionary<string, string> { ["enabled"] = (!disabled).ToString(), ["refire"] = refire.ToString(System.Globalization.CultureInfo.InvariantCulture) };
}

public partial class MathCounterHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = PortDocs.Describe(Fgd.Inputs,
        new("Add", "Adds to the value (ignored while disabled), then updates it.", ["OutValue", "OnHitMin", "OnHitMax"], "float"),
        new("Subtract", "Subtracts from the value (ignored while disabled), then updates it.", ["OutValue", "OnHitMin", "OnHitMax"], "float"),
        new("Multiply", "Multiplies the value (ignored while disabled), then updates it.", ["OutValue", "OnHitMin", "OnHitMax"], "float"),
        new("Divide", "Divides the value (a zero divisor keeps it); ignored while disabled.", ["OutValue", "OnHitMin", "OnHitMax"], "float"),
        new("SetValue", "Sets the value (ignored while disabled), then updates it.", ["OutValue", "OnHitMin", "OnHitMax"], "float"),
        new("SetValueNoFire", "Sets the value, clamped, without firing anything (ignored while disabled).", Type: "float"),
        new("SetHitMax", "Sets max (min follows when it ends up larger), then re-updates the current value.", ["OutValue", "OnHitMin", "OnHitMax"], "float"),
        new("SetHitMin", "Sets min (max follows when it ends up smaller), then re-updates the current value.", ["OutValue", "OnHitMin", "OnHitMax"], "float"),
        new("GetValue", "Fires OnGetValue with the value (works while disabled).", ["OnGetValue"]),
        new("Enable", "Accepts arithmetic inputs again."),
        new("Disable", "Ignores arithmetic inputs."));
    public override IReadOnlyList<IoPort> Outputs { get; } = PortDocs.Describe(Fgd.Outputs,
        new("OutValue", "Fired on every update with the new (clamped) value.", Type: "float"),
        new("OnHitMax", "Fired once when an update reaches max (when min or max is non-zero); re-arms after the value drops below max."),
        new("OnHitMin", "Fired once when an update reaches min; re-arms after the value rises above min."),
        new("OnGetValue", "Fired by GetValue with the value.", Type: "float"));
    public override EntityLogic CreateLogic(SimEntity entity) => new MathCounterLogic();
    public override SceneEntity Convert(HandlerContext context) => context.WithFeature("counter", "startvalue", "min", "max", "StartDisabled");
}

public sealed class MathCounterLogic : EntityLogic
{
    float min, max, value;
    bool disabled, hitMin, hitMax;

    public float Value => value;
    protected override void Spawn()
    {
        value = Int("startvalue"); // CMathCounter::KeyValue reads startvalue with atoi
        min = Float("min");
        max = Float("max");
        disabled = Bool("StartDisabled");
        if (min > max) (min, max) = (max, min);
        if (min != 0 || max != 0) value = Math.Clamp(value, min, max);
    }

    void Update(SimEntity? activator, float v)
    {
        if (min != 0 || max != 0)
        {
            if (v >= max) { if (!hitMax) { hitMax = true; Fire("OnHitMax", activator); } }
            else hitMax = false;
            if (v <= min) { if (!hitMin) { hitMin = true; Fire("OnHitMin", activator); } }
            else hitMin = false;
            v = Math.Clamp(v, min, max);
        }
        value = v;
        Fire("OutValue", activator, IoValue.Float(v));
    }

    protected override bool Input(string input, InputData d)
    {
        var x = d.Value.AsFloat;
        switch (input.ToLowerInvariant())
        {
            case "enable": disabled = false; return true;
            case "disable": disabled = true; return true;
            case "getvalue": Fire("OnGetValue", d.Activator, IoValue.Float(value)); return true;
            case "sethitmax": max = x; if (max < min) min = max; Update(d.Activator, value); return true;
            case "sethitmin": min = x; if (max < min) max = min; Update(d.Activator, value); return true;
        }
        if (disabled) return input.ToLowerInvariant() is "add" or "subtract" or "multiply" or "divide" or "setvalue" or "setvaluenofire";
        switch (input.ToLowerInvariant())
        {
            case "add": Update(d.Activator, value + x); return true;
            case "subtract": Update(d.Activator, value - x); return true;
            case "multiply": Update(d.Activator, value * x); return true;
            case "divide": Update(d.Activator, x != 0 ? value / x : value); return true;
            case "setvalue": Update(d.Activator, x); return true;
            case "setvaluenofire": value = min != 0 || max != 0 ? Math.Clamp(x, min, max) : x; return true;
        }
        return false;
    }

    public override IReadOnlyDictionary<string, string> State =>
        new Dictionary<string, string> { ["value"] = value.ToString(System.Globalization.CultureInfo.InvariantCulture), ["enabled"] = (!disabled).ToString() };
}

public partial class LogicCompareHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = PortDocs.Describe(Fgd.Inputs,
        new("SetValue", "Stores the input value without comparing.", Type: "float"),
        new("SetValueCompare", "Stores the input value and compares it.", ["OnEqualTo", "OnNotEqualTo", "OnLessThan", "OnGreaterThan"], "float"),
        new("SetCompareValue", "Sets the value compared against.", Type: "float"),
        new("Compare", "Compares the stored input value.", ["OnEqualTo", "OnNotEqualTo", "OnLessThan", "OnGreaterThan"]));
    public override IReadOnlyList<IoPort> Outputs { get; } = PortDocs.Describe(Fgd.Outputs,
        new("OnEqualTo", "Input value == compare value (carries the input value).", Type: "float"),
        new("OnNotEqualTo", "Input value != compare value; fired before OnLessThan/OnGreaterThan.", Type: "float"),
        new("OnLessThan", "Input value < compare value.", Type: "float"),
        new("OnGreaterThan", "Input value > compare value.", Type: "float"));
    public override EntityLogic CreateLogic(SimEntity entity) => new LogicCompareLogic();
    public override SceneEntity Convert(HandlerContext context) => context.WithFeature("compare", "InitialValue", "CompareValue");
}

public sealed class LogicCompareLogic : EntityLogic
{
    float input, compare;
    protected override void Spawn() { input = Float("InitialValue"); compare = Float("CompareValue"); }

    void DoCompare(SimEntity? activator)
    {
        var v = IoValue.Float(input);
        if (input == compare) { Fire("OnEqualTo", activator, v); return; }
        Fire("OnNotEqualTo", activator, v);
        Fire(input > compare ? "OnGreaterThan" : "OnLessThan", activator, v);
    }

    protected override bool Input(string name, InputData d)
    {
        switch (name.ToLowerInvariant())
        {
            case "setvalue": input = d.Value.AsFloat; return true;
            case "setvaluecompare": input = d.Value.AsFloat; DoCompare(d.Activator); return true;
            case "setcomparevalue": compare = d.Value.AsFloat; return true;
            case "compare": DoCompare(d.Activator); return true;
        }
        return false;
    }
}

public partial class LogicBranchHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = PortDocs.Describe(Fgd.Inputs,
        new("SetValue", "Stores a boolean without firing; listeners re-test when it changes.", Type: "bool"),
        new("SetValueTest", "Stores a boolean and fires OnTrue/OnFalse.", ["OnTrue", "OnFalse"], "bool"),
        new("Toggle", "Inverts the value without firing."),
        new("ToggleTest", "Inverts the value and fires OnTrue/OnFalse.", ["OnTrue", "OnFalse"]),
        new("Test", "Fires OnTrue or OnFalse for the current value.", ["OnTrue", "OnFalse"]));
    public override IReadOnlyList<IoPort> Outputs { get; } = PortDocs.Describe(Fgd.Outputs,
        new("OnTrue", "Fired by a test while the value is true."),
        new("OnFalse", "Fired by a test while the value is false."));
    public override EntityLogic CreateLogic(SimEntity entity) => new LogicBranchLogic();
    public override SceneEntity Convert(HandlerContext context) => context.WithFeature("branch", "InitialValue");
}

public sealed class LogicBranchLogic : EntityLogic
{
    readonly List<SimEntity> listeners = [];
    public bool Value { get; private set; }

    protected override void Spawn() => Value = Bool("InitialValue");
    internal void AddListener(SimEntity e) { if (!listeners.Contains(e)) listeners.Add(e); }

    void Update(bool v, SimEntity? activator, bool fire)
    {
        if (Value != v)
        {
            Value = v;
            foreach (var l in listeners) World.AddEvent(l, "_OnLogicBranchChanged", IoValue.Void, 0, Self, Self);
        }
        if (fire) Fire(Value ? "OnTrue" : "OnFalse", activator);
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "setvalue": Update(d.Value.AsBool, d.Activator, false); return true;
            case "setvaluetest": Update(d.Value.AsBool, d.Activator, true); return true;
            case "toggle": Update(!Value, d.Activator, false); return true;
            case "toggletest": Update(!Value, d.Activator, true); return true;
            case "test": Update(Value, d.Activator, true); return true;
        }
        return false;
    }

    protected override void OnRemove()
    {
        foreach (var l in listeners) World.AddEvent(l, "_OnLogicBranchRemoved", IoValue.Void, 0, Self, Self);
    }

    public override IReadOnlyDictionary<string, string> State => new Dictionary<string, string> { ["value"] = Value.ToString() };
}

public partial class LogicBranchListenerHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = PortDocs.Describe(Fgd.Inputs,
        new("Test", "Re-tests all branches and fires the matching output even if the state didn't change.", ["OnAllTrue", "OnAllFalse", "OnMixed"]),
        new("_OnLogicBranchChanged", "Posted by a watched logic_branch when its value changes; fires an output when the combined state changed.", ["OnAllTrue", "OnAllFalse", "OnMixed"]),
        new("_OnLogicBranchRemoved", "Posted by a watched logic_branch when it is removed; drops it and re-tests.", ["OnAllTrue", "OnAllFalse", "OnMixed"]));
    public override IReadOnlyList<IoPort> Outputs { get; } = PortDocs.Describe(Fgd.Outputs,
        new("OnAllTrue", "Every watched branch is true (fired on change of the combined state; activator: the branch that changed)."),
        new("OnAllFalse", "Every watched branch is false."),
        new("OnMixed", "Watched branches disagree."));
    public override EntityLogic CreateLogic(SimEntity entity) => new LogicBranchListenerLogic();
    public override SceneEntity Convert(HandlerContext context) =>
        context.WithFeature("branch_listener", [.. Enumerable.Range(1, 16).Select(i => $"Branch{i:00}")]);
}

public sealed class LogicBranchListenerLogic : EntityLogic
{
    enum Last { NotInit, AllTrue, AllFalse, Mixed }
    readonly List<SimEntity> branches = [];
    Last last;

    protected override void Activate()
    {
        for (var i = 1; i <= 16; i++)
        {
            if (Key($"Branch{i:00}") is not { Length: > 0 } name) continue;
            // FindEntityGeneric: by name, then by classname.
            var found = World.Find(name, null, Self);
            if (found.Count == 0) found = [.. World.Entities.Where(e => !e.Removed && SourceEntities.EntityTarget.NamesMatch(name, e.ClassName))];
            foreach (var e in found)
                if (e.Logic is LogicBranchLogic b) { b.AddListener(Self); branches.Add(e); }
        }
    }

    void DoTest(SimEntity? activator)
    {
        bool anyTrue = false, anyFalse = false;
        foreach (var b in branches)
            if (!b.Removed && b.Logic is LogicBranchLogic { Value: true }) anyTrue = true; else anyFalse = true;
        var state = anyTrue && !anyFalse ? Last.AllTrue : anyFalse && !anyTrue ? Last.AllFalse : Last.Mixed;
        if (state == last) return;
        last = state;
        Fire(state switch { Last.AllTrue => "OnAllTrue", Last.AllFalse => "OnAllFalse", _ => "OnMixed" }, activator);
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "test": last = Last.NotInit; DoTest(d.Activator); return true;
            case "_onlogicbranchchanged": DoTest(d.Activator); return true;
            case "_onlogicbranchremoved": if (d.Activator is { } a) branches.Remove(a); DoTest(d.Activator); return true;
        }
        return false;
    }
}

public partial class LogicCaseHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = PortDocs.Describe(Fgd.Inputs,
        new("InValue", "Compares the value as text (case-insensitive) with Case01..16 and fires the first match's OnCaseNN, else OnDefault with the value.",
            [.. Enumerable.Range(1, 16).Select(i => $"OnCase{i:00}"), "OnDefault"], "any"), // the FGD says string, but logicentities.cpp takes FIELD_INPUT: math_counters pick cases by number
        new("PickRandom", "Fires a random OnCaseNN among the connected ones.", [.. Enumerable.Range(1, 16).Select(i => $"OnCase{i:00}")]),
        new("PickRandomShuffle", "Fires a random connected OnCaseNN without repeats until all were used (and not the last one again).", [.. Enumerable.Range(1, 16).Select(i => $"OnCase{i:00}")]));
    public override IReadOnlyList<IoPort> Outputs { get; } = PortDocs.Describe(Fgd.Outputs,
        new PortDoc("OnDefault", "InValue matched no case; carries the value.", Type: "string"));
    public override EntityLogic CreateLogic(SimEntity entity) => new LogicCaseLogic();
    public override SceneEntity Convert(HandlerContext context) => context.WithFeature("case", [.. Enumerable.Range(1, 16).Select(i => $"Case{i:00}")]);
}

public sealed class LogicCaseLogic : EntityLogic
{
    readonly List<int> shuffle = [];
    int lastShuffle = -1;

    List<int> Connected() => [.. Enumerable.Range(1, 16).Where(i => Self.Connections.Any(c => c.Output.Equals($"OnCase{i:00}", StringComparison.OrdinalIgnoreCase)))];

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "invalue":
                var text = d.Value.ToString();
                for (var i = 1; i <= 16; i++)
                    if (Key($"Case{i:00}") is { Length: > 0 } c && c.Equals(text, StringComparison.OrdinalIgnoreCase))
                    { Fire($"OnCase{i:00}", d.Activator); return true; }
                Fire("OnDefault", d.Activator, d.Value);
                return true;
            case "pickrandom":
                var cases = Connected();
                if (cases.Count > 0) Fire($"OnCase{cases[World.Random.Next(cases.Count)]:00}", d.Activator);
                return true;
            case "pickrandomshuffle":
                var count = shuffle.Count;
                if (count == 0)
                {
                    shuffle.AddRange(Connected());
                    count = shuffle.Count;
                    // Don't repeat the last case right after a reshuffle: move it to the end and leave it out of this pick.
                    if (shuffle.Count > 1 && shuffle.IndexOf(lastShuffle) is var at and >= 0)
                    { (shuffle[at], shuffle[^1]) = (shuffle[^1], shuffle[at]); count--; }
                }
                if (count > 0)
                {
                    var r = World.Random.Next(count);
                    var pick = shuffle[r];
                    Fire($"OnCase{pick:00}", d.Activator);
                    shuffle[r] = shuffle[^1];
                    shuffle.RemoveAt(shuffle.Count - 1);
                    lastShuffle = pick;
                }
                return true;
        }
        return false;
    }
}

public partial class LogicAutoHandler
{
    public override IReadOnlyList<IoPort> Outputs { get; } = PortDocs.Describe(Fgd.Outputs,
        new("OnMapSpawn", "Fired 0.2 s after the map loads, every load type (unless globalstate names an off global)."),
        new("OnNewGame", "Fired with OnMapSpawn when the map starts a new game (map command)."),
        new("OnLoadGame", "Fired with OnMapSpawn when loaded from a save."),
        new("OnMapTransition", "Fired with OnMapSpawn after a changelevel into this map."),
        new("OnBackgroundMap", "Fired with OnMapSpawn when loaded as a menu background."),
        new("OnMultiNewMap", "Multiplayer only: first round of the map."),
        new("OnMultiNewRound", "Multiplayer only: a round restart."));
    public override EntityLogic CreateLogic(SimEntity entity) => new LogicAutoLogic();
    public override SceneEntity Convert(HandlerContext context) => context.WithFeature("auto", "globalstate", "spawnflags");
}

public sealed class LogicAutoLogic : EntityLogic
{
    const int FireOnce = 1;
    protected override void Activate() => Think(0.2, () =>
    {
        if (Key("globalstate") is { Length: > 0 } g && !World.Globals.GetValueOrDefault(g)) return;
        var load = World.Options.Load switch
        {
            MapLoadKind.Transition => "OnMapTransition",
            MapLoadKind.LoadGame => "OnLoadGame",
            MapLoadKind.Background => "OnBackgroundMap",
            _ => "OnNewGame",
        };
        Fire(load, null);
        Fire("OnMapSpawn", null);
        if (Flag(FireOnce)) Remove();
    });
}
