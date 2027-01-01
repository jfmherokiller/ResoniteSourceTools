using System.Globalization;
using System.Numerics;
using SourcePacks;
using SourcePacks.Logic;

namespace SourcePack.Base;

// Small classes, most of them rare. From game/server: logic_measure_movement.cpp, bmodels.cpp, effects.cpp, logicentities.cpp, maprules.cpp, triggers.cpp, tanktrain.cpp, EntityFlame.cpp, soundscape.cpp.

/// <summary>CLogicMeasureMovement: how 'MeasureTarget' is from 'MeasureReference', 'target' is from 'TargetReference', made smaller by 'TargetScale'. For models of a place that show what moves in it.</summary>
public sealed class MeasureMovementLogic : WatchingLogic
{
    const int Eyes = 1;
    readonly Dictionary<string, SimEntity?> found = new(StringComparer.OrdinalIgnoreCase);
    (Vector3, Quaternion)? last;
    float scale;

    protected override void Spawn() => scale = Float("TargetScale", 1) is var s and not 0 ? s : 1;
    protected override void Activate() => Think(Often, Measure, "measure");

    SimEntity? One(string key)
    {
        if (found.TryGetValue(key, out var e) && e is { Removed: false }) return e;
        return found[key] = Key(key) is { Length: > 0 } name ? World.Find(name) : null;
    }

    (Vector3 At, Quaternion Turn) Where(SimEntity e, bool eyes)
    {
        if (e.ClassName == "player" && World.Watchers.FirstOrDefault(w => ReferenceEquals(w.Who, e)) is { Who: not null } who)
        {
            var look = who.Look.LengthSquared() > 1e-6f ? who.Look : Vector3.UnitX;
            return (eyes ? who.Eyes : who.Feet, Views.Rotation(new(eyes ? -MathF.Atan2(look.Z, new Vector2(look.X, look.Y).Length()) * 180 / MathF.PI : 0, MathF.Atan2(look.Y, look.X) * 180 / MathF.PI, 0)));
        }
        return (Place(e), Views.Rotation(World.Options.Facing?.Invoke(e) ?? e.Vector("angles")));
    }

    void Measure()
    {
        Think(Often, Measure, "measure");
        if (One("MeasureTarget") is not { } what || One("MeasureReference") is not { } from || One("target") is not { } copy || One("TargetReference") is not { } there) return;
        var (at, turn) = Where(what, Int("MeasureType") == Eyes);
        var (zero, level) = Where(from, false);
        var (base_, tilt) = Where(there, false);
        // Its place and facing in the reference's own axes, put into the other one's.
        var off = Vector3.Transform(at - zero, Quaternion.Conjugate(level));
        var to = (base_ + Vector3.Transform(off / scale, tilt), Quaternion.Normalize(tilt * Quaternion.Conjugate(level) * turn));
        if (last is var (was, faced) && Vector3.Distance(was, to.Item1) < 0.05f && MathF.Abs(Quaternion.Dot(faced, to.Item2)) > 0.99999f) return;
        last = to;
        World.Options.Put?.Invoke(copy, to.Item1, Angles(to.Item2));
    }

    /// <summary>MatrixAngles.</summary>
    public static Vector3 Angles(Quaternion q)
    {
        Vector3 ahead = Vector3.Transform(Vector3.UnitX, q), left = Vector3.Transform(Vector3.UnitY, q), up = Vector3.Transform(Vector3.UnitZ, q);
        var flat = new Vector2(ahead.X, ahead.Y).Length();
        return 180 / MathF.PI * (flat > 0.001f
            ? new Vector3(MathF.Atan2(-ahead.Z, flat), MathF.Atan2(ahead.Y, ahead.X), MathF.Atan2(left.Z, up.Z))
            : new Vector3(MathF.Atan2(-ahead.Z, flat), MathF.Atan2(-left.X, left.Y), 0));
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "setmeasuretarget" or "setmeasurereference" or "settarget" or "settargetreference":
                var key = input.Equals("SetTarget", StringComparison.OrdinalIgnoreCase) ? "target" : input[3..];
                Self.Set(key, d.Value.Text ?? "");
                found.Remove(key);
                last = null;
                return true;
            case "settargetscale": scale = d.Value.AsFloat is var s and not 0 ? s : 1; return true;
            case "enable": Think(Often, Measure, "measure"); return true;
            case "disable": CancelThink("measure"); return true;
        }
        return false;
    }
}

/// <summary>CFuncConveyor: what stands on it goes along.</summary>
public sealed class ConveyorLogic : EntityLogic
{
    const int OnlyLooks = 1;
    float speed;

    public Vector3 Velocity => Flag(OnlyLooks) ? Vector3.Zero : Forward(Self.Vector("movedir")) * speed;

    protected override void Spawn() => speed = Float("speed") is var s and not 0 ? s : 100;
    protected override void Use(SimEntity? activator, SimEntity? caller) => speed = -speed;

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "toggledirection": speed = -speed; return true;
            case "setspeed": speed = d.Value.AsFloat; return true;
        }
        return false;
    }

    public override IReadOnlyDictionary<string, string> State => new Dictionary<string, string> { ["speed"] = MoverMath.F(speed) };
}

/// <summary>CEnvViewPunch: one nudge to the view. It is shown as a short shake: nobody's head is turned in a headset.</summary>
public sealed class ViewPunchLogic : EntityLogic
{
    const int Everyone = 1;

    protected override bool Input(string input, InputData d)
    {
        if (!input.Equals("ViewPunch", StringComparison.OrdinalIgnoreCase)) return false;
        var strength = Self.Vector("punchangle").Length() * 0.5f;
        World.Screen.Enqueue(new ShakeRequest(Self, ShakeCommand.Start, Math.Min(strength, ShakeRequest.Strongest), 4, 0.5f, Flag(Everyone) ? 0 : Float("radius"), true, false));
        Effect("punch");
        return true;
    }
}

/// <summary>Shows its <see cref="EngineEffects"/> once for an input, and is gone after it if it is meant for one time.</summary>
public sealed class PuffLogic(string on, bool once = false) : EntityLogic
{
    void Puff()
    {
        if (EngineEffects.Name(Self) is { } name) World.Particles.Enqueue(new(Self, name, true));
        Effect(on);
        if (once) Remove();
    }

    protected override void Use(SimEntity? activator, SimEntity? caller) { if (on == "Use") Puff(); }
    protected override bool Input(string input, InputData d) { if (!input.Equals(on, StringComparison.OrdinalIgnoreCase)) return false; Puff(); return true; }
}

/// <summary>CLogicCollisionPair: two things go through each other while it is on. The host's physics looks at <see cref="Apart"/>.</summary>
public sealed class CollisionPairLogic : EntityLogic
{
    public bool Apart { get; private set; }
    public SimEntity? One => Key("attach1") is { Length: > 0 } n ? World.Find(n) : null;
    public SimEntity? Two => Key("attach2") is { Length: > 0 } n ? World.Find(n) : null;

    protected override void Spawn() => Apart = Bool("startdisabled");

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "disablecollisions": Apart = true; return true;
            case "enablecollisions": Apart = false; return true;
        }
        return false;
    }

    public override IReadOnlyDictionary<string, string> State => new Dictionary<string, string> { ["apart"] = Apart.ToString() };
}

/// <summary>CGamePlayerZone: counts who is in it when asked.</summary>
public sealed class PlayerZoneLogic : TriggerLogic
{
    public override bool PassesFilters(SimEntity other) => ReferenceEquals(other, World.Player) || other.ClassName == "player";

    protected override bool Input(string input, InputData d)
    {
        if (!input.Equals("CountPlayersInZone", StringComparison.OrdinalIgnoreCase)) return base.Input(input, d);
        var all = World.Watchers.Select(w => w.Who).ToList();
        foreach (var p in all) Fire(Touching.Contains(p) ? "OnPlayerInZone" : "OnPlayerOutZone", p);
        var within = all.Count(Touching.Contains);
        Fire("PlayersInCount", d.Activator, IoValue.Integer(within));
        Fire("PlayersOutCount", d.Activator, IoValue.Integer(all.Count - within));
        return true;
    }
}

/// <summary>CAI_ChangeTarget ("Activate") and CTankTargetChange ("Use"): gives others something else to go to or aim at.</summary>
public sealed class ChangeTargetLogic : EntityLogic
{
    protected override void Use(SimEntity? by, SimEntity? caller)
    {
        if (Key("newtarget") is { } to && Key("target") is { Length: > 0 } whom) World.Input(whom, "TargetEntity", to);
    }

    protected override bool Input(string input, InputData d)
    {
        if (!input.Equals("Activate", StringComparison.OrdinalIgnoreCase)) return false;
        if (Key("target") is { Length: > 0 } name) foreach (var e in World.Find(name, d.Activator, d.Caller).ToList()) e.Set("target", Key("m_iszNewTarget") ?? "");
        return true;
    }
}

/// <summary>CEnvEntityIgniter: sets 'target' on fire for 'lifetime' seconds. It hurts nobody.</summary>
public sealed class IgniterLogic : EntityLogic
{
    protected override bool Input(string input, InputData d)
    {
        if (!input.Equals("Ignite", StringComparison.OrdinalIgnoreCase)) return false;
        if (Key("target") is not { Length: > 0 } name || EngineEffects.Name(Self) is not { } fire) return true;
        foreach (var e in World.Find(name, d.Activator, d.Caller).ToList())
        {
            World.Particles.Enqueue(new(e, fire, true));
            World.Schedule(e, Math.Max(0.1, Float("lifetime", 10)), "burns", () => World.Particles.Enqueue(new(e, fire, false)));
        }
        Effect("ignite", name);
        return true;
    }
}

/// <summary>CTriggerSoundscape: whoever is in it hears the soundscape of an env_soundscape_triggerable, before all that are only near.</summary>
public sealed class SoundscapeTriggerLogic : TriggerLogic
{
    public override bool PassesFilters(SimEntity other) => ReferenceEquals(other, World.Player) || other.ClassName == "player";
    public SimEntity? Soundscape => Key("soundscape") is { Length: > 0 } name && World.Find(name) is { Logic: SoundscapeLogic } e ? e : null;
}

/// <summary>env_bubbles and env_embers: particles in a brush.</summary>
public sealed class VolumeEffectLogic : EntityLogic
{
    const int First = 1; // bubbles start off with it, embers on
    bool on;
    bool Smoke => Self.ClassName.Equals("func_smokevolume", StringComparison.OrdinalIgnoreCase);
    bool Bubbles => Self.ClassName.Equals("env_bubbles", StringComparison.OrdinalIgnoreCase);

    string? Name => World.BrushBounds(Self) is var (a, b) ? EngineEffects.Volume(Self.ClassName, Self.Get, a, b) : null;
    protected override void Activate() { if (Smoke ? Float("Density", 1) > 0 : Bubbles ? !Flag(First) : Flag(First) || Self.Name is null) Set(true); }

    void Set(bool to)
    {
        if (on == to || Name is not { } name) return;
        on = to;
        World.Particles.Enqueue(new(Self, name, on));
    }

    protected override void Use(SimEntity? activator, SimEntity? caller) => Set(!on);

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "activate" or "turnon": Set(true); return true;
            case "deactivate" or "turnoff": Set(false); return true;
            case "toggle": Set(!on); return true;
            case "setdensity" when Smoke: Set(d.Value.AsFloat > 0); return true;
            case "setcurrent" or "setdensity" or "setfrequency": return true; // the effect is made at conversion
        }
        return false;
    }
}

public partial class LogicMeasureMovementHandler { public override EntityLogic CreateLogic(SimEntity entity) => new MeasureMovementLogic(); }
public partial class EnvViewpunchHandler { public override EntityLogic CreateLogic(SimEntity entity) => new ViewPunchLogic(); }
public partial class EnvLaserHandler { public override EntityLogic CreateLogic(SimEntity entity) => new BeamLogic(); }
public partial class EnvFunnelHandler { public override EntityLogic CreateLogic(SimEntity entity) => new PuffLogic("Use", once: true); }
public partial class EnvDustpuffHandler { public override EntityLogic CreateLogic(SimEntity entity) => new PuffLogic("SpawnDust"); }
public partial class EnvSplashHandler { public override EntityLogic CreateLogic(SimEntity entity) => new PuffLogic("Splash"); }
public partial class EnvBubblesHandler { public override EntityLogic CreateLogic(SimEntity entity) => new VolumeEffectLogic(); }
public partial class EnvRotorshooterHandler { public override EntityLogic CreateLogic(SimEntity entity) => new ShooterLogic(); }
public partial class EnvEntityIgniterHandler { public override EntityLogic CreateLogic(SimEntity entity) => new IgniterLogic(); }
public partial class LogicCollisionPairHandler { public override EntityLogic CreateLogic(SimEntity entity) => new CollisionPairLogic(); }

/// <summary>A class without an FGD entry here, whose logic takes an argument.</summary>
sealed class MadeHandler(IoPort[] inputs, string[] outputs, Func<EntityLogic> make) : EntityHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = inputs;
    public override IReadOnlyList<IoPort> Outputs { get; } = [.. outputs.Select(o => new IoPort(o, "void"))];
    public override EntityLogic CreateLogic(SimEntity entity) => make();
}

static class SmallerClasses
{
    static IoPort[] Named(params string[] names) => [.. names.Select(n => new IoPort(n, "void"))];

    public static void Register(PackRegistrar r) => r
        .Handle("func_plat", new PlainHandler<PlatLogic>(Named("Toggle", "GoUp", "GoDown"), []))
        .Handle("func_conveyor", new PlainHandler<ConveyorLogic>([.. Named("ToggleDirection"), new("SetSpeed", "float")], []))
        .Handle("env_muzzleflash", new MadeHandler(Named("Fire"), [], () => new PuffLogic("Fire")))
        .Handle("env_embers", new PlainHandler<VolumeEffectLogic>(Named("TurnOn", "TurnOff", "Toggle"), []))
        .Handle("gibshooter", new PlainHandler<ShooterLogic>(Named("Shoot"), []))
        .Handle("game_zone_player", new PlainHandler<PlayerZoneLogic>(Named("CountPlayersInZone", "Enable", "Disable"), ["OnPlayerInZone", "OnPlayerOutZone", "PlayersInCount", "PlayersOutCount"]))
        .Handle("npc_maker", new PlainHandler<NpcTemplateMakerLogic>([.. Named("Spawn", "Enable", "Disable", "Toggle"), new("SetMaxChildren", "integer"), new("AddMaxChildren", "integer"), new("SetMaxLiveChildren", "integer"), new("SetSpawnFrequency", "float")], ["OnSpawnNPC", "OnAllSpawned", "OnAllLiveChildrenDead", "OnAllSpawnedDead"]))
        .Handle(["item_suitcharger", "item_healthcharger"], new PlainHandler<ChargerLogic>([new("Recharge", "void"), new("SetCharge", "integer")], ["OnPlayerUse", "OnHalfEmpty", "OnEmpty", "OnFull", "OutRemainingCharge", "OutRemainingHealth"]))
        // What dissolves things; they are simply gone.
        .Handle("trigger_physics_trap", new PlainHandler<RemoveTriggerLogic>(Named("Enable", "Disable", "Toggle"), ["OnRemove"]))
        .Handle("logic_achievement", new PlainHandler<KnownLogic>(Named("FireEvent", "Enable", "Disable", "Toggle"), ["OnFired"]))
        .Handle("env_ar2explosion", new MadeHandler(Named("Explode"), [], () => new PuffLogic("Explode")))
        .Handle("trigger_wind", new PlainHandler<PushTriggerLogic>([.. Named("Enable", "Disable", "Toggle"), new("SetSpeed", "integer")], []))
        .Handle("phys_lengthconstraint", new PlainHandler<ConstraintLogic>(Named("Break", "TurnOn", "TurnOff"), ["OnBreak"]))
        .Handle("phys_constraintsystem", new PlainHandler<KnownLogic>(Named("Break", "TurnOn", "TurnOff"), ["OnBreak"]))
        .Handle("env_instructor_hint", new PlainHandler<InstructorHintLogic>([new("ShowHint", "string"), new("EndHint", "void")], []))
        .Handle("ai_changehintgroup", new PlainHandler<ChangeHintGroupLogic>([new("Activate", "void")], []))
        .Handle("env_flare", new MadeHandler([new("Start", "float"), new("Die", "float"), new("Launch", "float")], [], () => new FlareLogic()))
        .Handle("ai_changetarget", new PlainHandler<ChangeTargetLogic>(Named("Activate"), []))
        .Handle("tanktrain_aitarget", new PlainHandler<ChangeTargetLogic>([], []))
        .Handle("trigger_soundscape", new PlainHandler<SoundscapeTriggerLogic>(Named("Enable", "Disable", "Toggle"), []));
}
