using System.Globalization;
using SourcePacks;
using SourcePacks.Logic;

namespace SourcePack.Base;

// Instance proxies, globals, value mapping, spawning, breaking and screen text. Semantics from hl2sdk portal2 func_instance_io_proxy.cpp and sdk2013
// logicentities.cpp, env_entity_maker.cpp, func_break.cpp, pointteleport.cpp, maprules.cpp and particle_system.cpp (game/server).

/// <summary>
/// CFuncInstanceIoProxy: vbsp turns an instance's ProxyRelay links into numbered OnProxyRelay1-16 inputs, and each fires the output of the same name
/// with the proxy as activator and caller. The input's value is dropped.
/// </summary>
public sealed class InstanceIoProxyLogic : EntityLogic
{
    public const int Relays = 16;

    /// <summary>"OnProxyRelay7" → 7; 0 when it isn't one of the engine's relays.</summary>
    public static int Relay(string name) =>
        name.StartsWith("OnProxyRelay", StringComparison.OrdinalIgnoreCase) && int.TryParse(name.AsSpan(12), NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n is >= 1 and <= Relays ? n : 0;

    protected override bool Input(string input, InputData d)
    {
        if (Relay(input) is not (> 0 and var n)) return false;
        Fire($"OnProxyRelay{n}", Self);
        return true;
    }
}

public partial class FuncInstanceIoProxyHandler
{
    static readonly PortDoc[] In = [.. Enumerable.Range(1, InstanceIoProxyLogic.Relays).Select(n => new PortDoc($"OnProxyRelay{n}", $"Fires OnProxyRelay{n} (vbsp numbers the instance's links).", [$"OnProxyRelay{n}"], "string"))];
    static readonly PortDoc[] Out = [.. Enumerable.Range(1, InstanceIoProxyLogic.Relays).Select(n => new PortDoc($"OnProxyRelay{n}", $"The OnProxyRelay{n} input arrived; the activator is the proxy itself."))];
    public override IReadOnlyList<IoPort> Inputs { get; } = PortDocs.Describe(Fgd.Inputs, In);
    public override IReadOnlyList<IoPort> Outputs { get; } = PortDocs.Describe(Fgd.Outputs, Out);
    public override EntityLogic CreateLogic(SimEntity entity) => new InstanceIoProxyLogic();
}

/// <summary>CEnvGlobal: sets a named state (off, on or dead) shared by the whole campaign, with a counter.</summary>
public sealed class EnvGlobalLogic : EntityLogic
{
    const int SetInitialState = 1, On = 1;
    string state => Key("globalstate") ?? ""; // scripts give it to one that is there already

    protected override void Spawn()
    {
        if (state.Length == 0) { Remove(); return; }
        if (!Flag(SetInitialState)) return;
        if (!World.Globals.ContainsKey(state)) World.Globals[state] = Int("initialstate") == On; // a state carried over from another map wins
        if (Int("counter") is var c and not 0) World.GlobalCounters[state] = c;
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "turnon": World.Globals[state] = true; return true;
            case "turnoff": World.Globals[state] = false; return true;
            case "remove": World.Globals[state] = false; dead = true; return true; // GLOBAL_DEAD: off, and Toggle no longer works
            case "toggle": if (!dead) World.Globals[state] = !World.Globals.GetValueOrDefault(state); return true;
            case "setcounter": World.Globals.TryAdd(state, true); World.GlobalCounters[state] = d.Value.AsInt; return true;
            case "addtocounter": World.Globals.TryAdd(state, true); World.GlobalCounters[state] = World.GlobalCounters.GetValueOrDefault(state) + d.Value.AsInt; return true;
            case "getcounter": World.Globals.TryAdd(state, true); Fire("Counter", d.Activator, IoValue.Integer(World.GlobalCounters.GetValueOrDefault(state))); return true;
        }
        return false;
    }
    bool dead;
}

/// <summary><c>env_global</c>: halflife2.fgd lists it, but the class is shared engine code (logicentities.cpp) that INFRA's maps use too, so it lives in Base.</summary>
public sealed class EnvGlobalHandler : EntityHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = PortDocs.Describe([],
        new("TurnOn", "Sets the global state on."), new("TurnOff", "Sets it off."), new("Remove", "Marks it dead: off, and Toggle stops working."),
        new("Toggle", "Flips on/off."), new("SetCounter", "Sets the state's counter.", Type: "integer"), new("AddToCounter", "Adds to the counter.", Type: "integer"),
        new("GetCounter", "Reports the counter.", ["Counter"]));
    public override IReadOnlyList<IoPort> Outputs { get; } = PortDocs.Describe([], new PortDoc("Counter", "The counter's value, after GetCounter.", Type: "integer"));
    public override EntityLogic CreateLogic(SimEntity entity) => new EnvGlobalLogic();
    public override SceneEntity Convert(HandlerContext context) => context.WithFeature("global_state", "globalstate", "initialstate", "counter", "spawnflags");
}

/// <summary>CMathRemap (<paramref name="color"/> false: float) and CMathColorBlend (true: colour): maps [min, max] onto two output values.</summary>
public sealed class RemapLogic(bool color) : EntityLogic
{
    const int IgnoreOutOfRange = 1, ClampOutput = 2;
    float min, max;
    bool enabled = true; // both classes always start enabled; math_remap ignores its FGD StartDisabled key

    protected override void Spawn()
    {
        (min, max) = color ? (Float("inmin"), Float("inmax")) : (Float("in1"), Float("in2"));
        if (min == max) (min, max) = (0, 1);
        if (min > max) (min, max) = (max, min);
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "enable" when !color: enabled = true; return true;
            case "disable" when !color: enabled = false; return true;
            case "invalue": break;
            default: return false;
        }
        var value = d.Value.AsFloat;
        var clamped = Math.Clamp(value, min, max);
        if (!enabled || (value != clamped && Flag(IgnoreOutOfRange))) return true;
        if (color)
        {
            var from = Self.Vector("colormin"); var to = Self.Vector("colormax");
            var c = from + (to - from) * ((clamped - min) / (max - min));
            Fire("OutColor", d.Activator, new IoValue(IoValueKind.Color, FormattableString.Invariant($"{(int)c.X} {(int)c.Y} {(int)c.Z}")));
            return true;
        }
        float o1 = Float("out1"), o2 = Float("out2"), result = o1 + (value - min) * (o2 - o1) / (max - min);
        // The engine's clamp(v, out1, out2) with out1 > out2 returns out2 or out1 by its first failed test.
        if (Flag(ClampOutput)) result = result < o1 ? o1 : result > o2 ? o2 : result;
        Fire("OutValue", d.Activator, IoValue.Float(result));
        return true;
    }
}

public partial class MathRemapHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = PortDocs.Describe(Fgd.Inputs,
        new("InValue", "Maps [in1, in2] to [out1, out2]; flag 1 ignores values outside the range, flag 2 clamps the output.", ["OutValue"], "float"),
        new("Enable", "Lets InValue fire OutValue."), new("Disable", "Stops OutValue."));
    public override IReadOnlyList<IoPort> Outputs { get; } = PortDocs.Describe(Fgd.Outputs, new PortDoc("OutValue", "The mapped value.", Type: "float"));
    public override EntityLogic CreateLogic(SimEntity entity) => new RemapLogic(false);
}

public partial class MathColorblendHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = PortDocs.Describe(Fgd.Inputs,
        new PortDoc("InValue", "Blends colormin → colormax over [inmin, inmax] (clamped; flag 1 ignores values outside).", ["OutColor"], "float"));
    public override IReadOnlyList<IoPort> Outputs { get; } = PortDocs.Describe(Fgd.Outputs, new PortDoc("OutColor", "The blended colour.", Type: "color255"));
    public override EntityLogic CreateLogic(SimEntity entity) => new RemapLogic(true);
}

/// <summary>
/// CEnvEntityMaker: spawns its point_template on ForceSpawn. The host answers space and view checks, so flags 8/16 (check first) spawn here as if clear.
/// Auto-spawn (flag 1) spawns at map start; its respawn loop needs positions and isn't simulated.
/// </summary>
public sealed class EntityMakerLogic : EntityLogic
{
    const int AutoSpawn = 1;

    protected override void Activate()
    {
        if (Key("EntityTemplate") is not { Length: > 0 }) { Remove(); return; }
        // point_template captures its entities in its own Activate, which may run after this one.
        if (Flag(AutoSpawn)) Think(0, () => Spawner());
    }

    /// <param name="at">CEnvEntityMaker::InputForceSpawnAtEntityOrigin: there instead of here.</param>
    void Spawner(SimEntity? at = null)
    {
        if (World.Find(Key("EntityTemplate")!)?.Logic is not PointTemplateLogic template) { Effect("warning", $"no point_template '{Key("EntityTemplate")}'"); return; }
        if (template.CreateInstance(at ?? Self).Count > 0) Fire("OnEntitySpawned", Self);
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "forcespawn": Spawner(); return true;
            case "forcespawnatentityorigin": if (World.Find(d.Value.Text, d.Activator, d.Caller).FirstOrDefault() is { } there) Spawner(there); return true;
        }
        return false;
    }
}

public partial class EnvEntityMakerHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = PortDocs.Describe(Fgd.Inputs,
        new("ForceSpawn", "Spawns the template here; with flags 8 (space) or 16 (player looking) it fires OnEntityFailedSpawn when blocked.", ["OnEntitySpawned", "OnEntityFailedSpawn"]),
        new("ForceSpawnAtEntityOrigin", "Spawns the template at the named entity.", ["OnEntitySpawned"], "string"));
    public override IReadOnlyList<IoPort> Outputs { get; } = PortDocs.Describe(Fgd.Outputs,
        new("OnEntitySpawned", "A copy was spawned; the activator is the maker."), new("OnEntityFailedSpawn", "ForceSpawn was blocked."));
    public override EntityLogic CreateLogic(SimEntity entity) => new EntityMakerLogic();
    public override SceneEntity Convert(HandlerContext context) =>
        context.WithFeature("entity_maker", "EntityTemplate", "PostSpawnSpeed", "PostSpawnDirection", "PostSpawnDirectionVariance", "PostSpawnInheritAngles", "spawnflags");
}

/// <summary>CBreakable: health inputs and damage; at 0 it fires OnBreak, spawns its item and is removed 0.1 s later. Health 0 at spawn = takes no damage.</summary>
public sealed class BreakableLogic : EntityLogic, ISoundLogic
{
    const int TriggerOnly = 1, Touch = 2, Pressure = 4, UnbreakableGlass = 7;
    int max;
    bool takesDamage, dying;
    public int Health { get; private set; }

    /// <summary>CBreakable::Die, by 'material'. func_breakable_surf has only glass (0) and tiles (1), and goes by its surface.</summary>
    public static string? SoundOf(SimEntity e) => e.ClassName.Equals("func_breakable_surf", StringComparison.OrdinalIgnoreCase) ? e.Int("surfacetype") == 1 ? "Breakable.Concrete" : "Glass.Break" : e.Int("material") switch
    {
        0 => "Breakable.Glass", 1 => "Breakable.Crate", 2 => "Breakable.Metal", 3 or 9 => "Breakable.Flesh", 4 or 8 => "Breakable.Concrete", 5 => "Breakable.Ceiling", 6 => "Breakable.Computer", _ => null,
    };
    string? Sound => SoundOf(Self);
    public IEnumerable<string?> Sounds => [Sound];

    protected override void Spawn()
    {
        Health = Int("health");
        takesDamage = Health != 0 && !Flag(TriggerOnly);
        max = Math.Max(1, Health);
    }

    void Set(int health, SimEntity? activator)
    {
        if (health == Health || dying) return;
        Health = health;
        Fire("OnHealthChanged", activator, IoValue.Float(Math.Clamp((float)Health / max, 0, 1)));
        if (Health <= 0) Break(activator);
        else takesDamage = !Flag(TriggerOnly);
    }

    void Break(SimEntity? breaker)
    {
        if (dying || Int("material") == UnbreakableGlass) return;
        dying = true;
        Effect("break", Key("material"));
        Play("break", Sound);
        if (Int("explodemagnitude") is var m and > 0) Effect("explosion", m.ToString(CultureInfo.InvariantCulture));
        Fire("OnBreak", breaker);
        if (Int("spawnobject") is var item and > 0) Effect("spawn_item", item.ToString(CultureInfo.InvariantCulture));
        Think(0.1, Remove, "die");
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "break": Break(d.Activator); return true;
            case "shatter": Break(Self); return true; // func_breakable_surf
            case "sethealth": Set(d.Value.AsInt, d.Activator); return true;
            case "addhealth": Set(Health + d.Value.AsInt, d.Activator); return true;
            case "removehealth": Set(Health - d.Value.AsInt, d.Activator); return true;
            case "setmass" or "physdamagescale": Effect("physics", $"{input} {d.Value}"); return true;
        }
        return false;
    }

    /// <summary>Host signals: "Damage:&lt;points&gt;" from an attacker, "Stand" when a player stands on it (flag 4), "Ram:&lt;speed&gt;" when one runs into it (flag 2).</summary>
    protected override void Signal(string signal, SimEntity? activator)
    {
        var parts = signal.Split(':', 2);
        var amount = parts.Length > 1 ? (float)IoValue.Atof(parts[1]) : 0;
        switch (parts[0].ToLowerInvariant())
        {
            case "damage" when takesDamage && amount >= Int("minhealthdmg"): Set(Health - (int)amount, activator); break;
            case "ram" when Flag(Touch) && !Flag(TriggerOnly) && amount * 0.01f >= Health: Set(Health - Math.Max(1, (int)(amount * 0.01f)), activator); break;
            case "stand" when Flag(Pressure) && !Flag(TriggerOnly) && NextThink("die") is null: Think(Float("pressuredelay"), () => Break(activator), "die"); break;
        }
    }

    public override IReadOnlyDictionary<string, string> State => new Dictionary<string, string> { ["health"] = Health.ToString(CultureInfo.InvariantCulture), ["broken"] = dying.ToString() };
}

public partial class FuncBreakableHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = PortDocs.Describe(Fgd.Inputs,
        new("Break", "Breaks it now (unless material 7, unbreakable glass).", ["OnBreak"]),
        new("SetHealth", "Sets health; 0 or less breaks it.", ["OnHealthChanged", "OnBreak"], "integer"),
        new("AddHealth", "Adds health.", ["OnHealthChanged", "OnBreak"], "integer"),
        new("RemoveHealth", "Removes health.", ["OnHealthChanged", "OnBreak"], "integer"));
    public override IReadOnlyList<IoPort> Outputs { get; } = PortDocs.Describe(Fgd.Outputs,
        new("OnBreak", "It broke; the activator is the breaker."), new("OnHealthChanged", "Health changed; the value is health / initial health, 0-1.", Type: "float"));
    public override EntityLogic CreateLogic(SimEntity entity) => new BreakableLogic();
    public override SceneEntity Convert(HandlerContext context) =>
        context.WithFeature("breakable", "health", "material", "explosion", "gibdir", "gibmodel", "spawnobject", "explodemagnitude", "ExplodeRadius", "ExplodeDamage", "pressuredelay", "minhealthdmg", "spawnflags");
}

/// <summary>CPointTeleport: moves 'target' to this entity, or back to where the target spawned (flag 1). Parented targets can't be teleported.</summary>
public sealed class PointTeleportLogic : EntityLogic
{
    const int ToSpawnPosition = 1;
    string origin = "", angles = "";

    protected override void Activate()
    {
        SimEntity? from = Self;
        if (Flag(ToSpawnPosition) && (from = World.Find(Key("target") ?? "", null, Self).FirstOrDefault()) is null) { Remove(); return; }
        origin = from.Get("origin") ?? "0 0 0";
        angles = from.Get("angles") ?? "0 0 0";
    }

    void Teleport(string target, InputData d)
    {
        if (World.Find(target, d.Activator, d.Caller).FirstOrDefault() is not { } t) return;
        if (t.Get("parentname") is { Length: > 0 }) { Effect("warning", $"can't teleport {t}, it has a parent"); return; }
        t.Set("origin", origin);
        t.Set("angles", angles);
        Effect("teleport", $"{t} to {origin} angles {angles}");
        World.Teleport(t, t.Vector("origin"), t.Vector("angles"));
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "teleport": Teleport(Key("target") ?? "", d); return true;
            case "teleportentity": Teleport(d.Value.Text, d); return true; // Portal 2 branch
        }
        return false;
    }
}

public partial class PointTeleportHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = PortDocs.Describe(Fgd.Inputs,
        new("Teleport", "Moves 'target' here (flag 1: to where the target spawned). Does nothing to parented entities."),
        new("TeleportEntity", "Portal 2 branch: the same for the named entity.", Type: "string"));
    public override EntityLogic CreateLogic(SimEntity entity) => new PointTeleportLogic();
    public override SceneEntity Convert(HandlerContext context) => context.WithFeature("teleporter", "target", "spawnflags");
}

public partial class GameTextHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = PortDocs.Describe(Fgd.Inputs,
        new PortDoc("Display", "Shows 'message' to the activating player (everyone with flag 1) for fadein + holdtime + fadeout seconds."),
        new PortDoc("SetText", "Changes 'message'.", Type: "string"), new PortDoc("SetPosX", "Changes 'x'.", Type: "float"), new PortDoc("SetPosY", "Changes 'y'.", Type: "float"),
        new PortDoc("SetTextColor", "Changes 'color'.", Type: "color255"), new PortDoc("SetTextColor2", "Changes 'color2'.", Type: "color255"));
    public override EntityLogic CreateLogic(SimEntity entity) => new GameTextLogic();
    public override SceneEntity Convert(HandlerContext context) =>
        context.WithFeature("screen_text", "message", "x", "y", "effect", "color", "color2", "fadein", "fadeout", "holdtime", "fxtime", "channel", "spawnflags");
}

/// <summary>CParticleSystem: starts once until stopped; start_active starts it at map load.</summary>
public sealed class ParticleSystemLogic : EntityLogic
{
    public bool Active { get; private set; }
    protected override void Activate() { if (Bool("start_active")) Start(); }
    void Start() { if (!Active) Tell(true); }

    void Tell(bool start, bool atOnce = false)
    {
        Active = start;
        Effect(start ? "particles.start" : "particles.stop", Key("effect_name"));
        if (Key("effect_name") is { Length: > 0 } name) World.Particles.Enqueue(new(Self, name, start, atOnce));
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "start": Start(); return true;
            case "stop" or "stopplayendcap" or "destroyimmediately": if (Active) Tell(false, input.StartsWith("d", StringComparison.OrdinalIgnoreCase)); return true;
        }
        return false;
    }

    public override IReadOnlyDictionary<string, string> State => new Dictionary<string, string> { ["active"] = Active.ToString() };
}

public partial class InfoParticleSystemHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = PortDocs.Describe(Fgd.Inputs,
        new("Start", "Starts the effect if it isn't running."), new("Stop", "Stops emitting."));
    public override EntityLogic CreateLogic(SimEntity entity) => new ParticleSystemLogic();
    public override SceneEntity Convert(HandlerContext context) =>
        context.WithFeature("particles", [.. new[] { "effect_name", "start_active", "flag_as_weather" }, .. Enumerable.Range(1, 63).Select(i => $"cpoint{i}")]);
}
