using System.Globalization;
using System.Numerics;
using SourcePacks;
using SourcePacks.Logic;

namespace SourcePack.Base;

// Props, sound, screen effects, info entities and templates. Semantics from hl2sdk sdk2013 game/server/props.cpp, sound.cpp, EnvFade.cpp,
// EnvShake.cpp, game/shared/sprite.cpp, soundscape.cpp, fogcontroller.cpp, env_tonemap_controller.cpp, subs.cpp and point_template.cpp.
// Presentation (sound, fades, fog) is traced as effects for the host; the logic keeps the state outputs depend on.

/// <summary>
/// CDynamicProp: SetAnimation plays a sequence at normal rate (OnAnimationBegun now, OnAnimationDone when it ends, if its length is known through
/// <see cref="LogicOptions.SequenceDuration"/>), then DefaultAnim, over and over. SetPlaybackRate pauses or speeds up what plays now. Skin/bodygroup/visibility
/// are host state.
/// </summary>
public sealed class DynamicPropLogic : EntityLogic, IAnimatedLogic, ISkinnedLogic, ISoundLogic
{
    public IEnumerable<string?> Sounds => [BreakingProp.SoundOf(Self)];
    double progress, since; // seconds of the sequence shown before the last rate change, and when that was

    public string? Sequence { get; private set; }
    public int Plays { get; private set; }
    public float PlaybackRate { get; private set; } = 1;
    public int Skin { get; private set; }
    public bool Visible { get; private set; } = true;

    protected override void Spawn()
    {
        Skin = Int("skin");
        Sequence = Key("DefaultAnim") is { Length: > 0 } a ? a : null;
        Visible = !Bool("StartDisabled");
    }

    protected override void Activate() { if (Sequence is not null) Start(Sequence); }

    void Start(string sequence)
    {
        Sequence = sequence;
        Plays++;
        PlaybackRate = 1; // CBaseAnimating::ResetSequenceInfo
        progress = 0;
        since = Now;
        Effect("animation", sequence);
        PlanEnd();
    }

    void Play(string sequence, SimEntity? activator)
    {
        Start(sequence);
        Fire("OnAnimationBegun", activator);
    }

    void PlanEnd()
    {
        if (PlaybackRate <= 0 || World.Options.SequenceDuration?.Invoke(Key("model") ?? "", Sequence ?? "") is not { } length) { CancelThink("anim"); return; }
        Think(Math.Max(0, length - progress) / PlaybackRate, () =>
        {
            Fire("OnAnimationDone", null);
            // Never sooner than the engine's think, so an empty default sequence can't loop without time passing.
            if (Key("DefaultAnim") is { Length: > 0 } def && !Bool("HoldAnimation")) Think(0.1, () => Play(def, null), "anim");
        }, "anim");
    }

    void SetRate(float rate)
    {
        progress += (Now - since) * PlaybackRate;
        since = Now;
        PlaybackRate = rate;
        PlanEnd();
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "setanimation": Play(d.Value.Text, d.Activator); return true;
            case "setanimationnoreset": if (!string.Equals(Sequence, d.Value.Text, StringComparison.OrdinalIgnoreCase)) Play(d.Value.Text, d.Activator); return true;
            case "setdefaultanimation": Self.Set("DefaultAnim", d.Value.Text); return true;
            case "setplaybackrate": SetRate(d.Value.AsFloat); return true;
            case "skin": Skin = d.Value.AsInt; Effect("skin", Skin.ToString(CultureInfo.InvariantCulture)); return true;
            case "setbodygroup": Effect("bodygroup", d.Value.ToString()); return true;
            case "turnon" or "enable": Visible = true; Effect("visible", "on"); return true;
            case "turnoff" or "disable": Visible = false; Effect("visible", "off"); return true;
            case "setscalex" or "setscaley" or "setscalez" or "setlightingorigin" or "setlightingoriginhack": return true; // the converter stretches it as it will be
            case "enablecollision" or "disablecollision": Effect("collision", input); return true;
            case "break": BreakingProp.Break(World, Self, d.Activator); return true;
        }
        if (Burning.Takes(World, Self, input, d, false)) return true;
        if (health.Takes(input, d, this) is not { } broke) return false;
        if (broke) BreakingProp.Break(World, Self, d.Activator);
        return true;
    }

    protected override void Signal(string signal, SimEntity? by)
    {
        if (Damage.Read(signal) is var (points, _) && health.Hurt(points, by, this)) BreakingProp.Break(World, Self, by);
    }

    PropHealth health;

    public override IReadOnlyDictionary<string, string> State => new Dictionary<string, string>
    {
        ["sequence"] = Sequence ?? "", ["skin"] = Skin.ToString(CultureInfo.InvariantCulture), ["visible"] = Visible.ToString(),
    };
}

/// <summary>CBreakableProp's health inputs. What neither the map nor the model gives a health isn't known to break; taking some away from that changes nothing.</summary>
struct PropHealth
{
    int? now;
    int most;

    /// <summary>Null = not such an input; true = it broke.</summary>
    public bool? Takes(string input, InputData d, EntityLogic of)
    {
        var had = Left(of);
        switch (input.ToLowerInvariant())
        {
            case "sethealth": return Change(d.Value.AsInt, d.Activator, of);
            case "addhealth": return Change(had + d.Value.AsInt, d.Activator, of);
            case "removehealth": return Change(had - d.Value.AsInt, d.Activator, of);
            default: return null;
        }
    }

    // CPropData::ParsePropFromKV: what the model says goes before the map's.
    public readonly int? Left(EntityLogic of) => now ?? (of.Self.Int(BreakingProp.HealthKey) is > 0 and var own ? own : of.Self.Int("health") is > 0 and var h ? h : null);

    /// <summary>True = it broke.</summary>
    public bool Hurt(int points, SimEntity? by, EntityLogic of) => points > 0 && Left(of) is { } had && Change(had - points, by, of);

    bool Change(int? to, SimEntity? by, EntityLogic of)
    {
        var had = Left(of);
        if (most == 0) most = Math.Max(1, had ?? 1);
        now = to;
        if (to is { } left && left != had) of.World.FireOutput(of.Self, "OnHealthChanged", IoValue.Float(Math.Clamp((float)left / most, 0, 1)), by);
        return to <= 0;
    }
}

/// <summary>CBreakableProp::Break: what it says, the explosion of those that have one, and it's gone. Its pieces aren't made, and the explosion hurts nothing.</summary>
public static class BreakingProp
{
    /// <summary>Keys the converter adds from the model's prop_data.</summary>
    public const string HealthKey = "model_health", TableKey = "model_damage_table", DamageKey = "model_explosive_damage", RadiusKey = "model_explosive_radius", ClubKey = "model_dmg_club", SoundKey = "model_break_sound";
    public const string Sound = "BaseExplosionEffect.Sound";

    /// <summary>What is heard when it breaks: its explosion, or its model's surface.</summary>
    public static string? SoundOf(SimEntity e) => Blast(e.ClassName, e.Get) is not null ? Sound
        : e.ClassName.StartsWith("func_physbox", StringComparison.OrdinalIgnoreCase) ? BreakableLogic.SoundOf(e) : e.Get(SoundKey);

    /// <summary>How strong its explosion is and how far it goes; null = it doesn't explode.</summary>
    public static (float Damage, float Radius)? BlastOf(Func<string, string?> key)
    {
        float Of(string model, string map) => float.TryParse(key(model) ?? key(map), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && float.IsFinite(v) ? v : 0;
        var (damage, radius) = (Of(DamageKey, "ExplodeDamage"), Of(RadiusKey, "ExplodeRadius"));
        return damage <= 0 && radius <= 0 ? null : (damage, radius > 0 ? radius : damage * 2.5f);
    }

    /// <summary>The effect of that explosion (ExplosionCreate makes an env_explosion).</summary>
    public static string? Blast(string className, Func<string, string?> key) =>
        className.StartsWith("prop_", StringComparison.OrdinalIgnoreCase) && BlastOf(key) is { } b ? EngineEffects.Name("env_explosion", k => k == "iMagnitude" ? b.Damage.ToString(CultureInfo.InvariantCulture) : null) : null;

    public static void Break(LogicWorld world, SimEntity prop, SimEntity? by)
    {
        if (prop.Removed) return;
        world.FireOutput(prop, "OnBreak", IoValue.Void, by);
        if (Blast(prop.ClassName, prop.Get) is { } effect)
        {
            world.Effect(prop, "explode");
            world.Particles.Enqueue(new(prop, effect, true));
            world.Sounds.Enqueue(new(prop, "explosion", SoundAction.Play, Sound));
            world.Pushes.Enqueue(prop);
        }
        else if (SoundOf(prop) is { } sound && !SoundRequest.IsSilent(sound)) world.Sounds.Enqueue(new(prop, "break", SoundAction.Play, sound));
        world.Remove(prop);
    }
}

static class PropDocs
{
    public static readonly PortDoc[] DynamicIn =
    [
        new("SetAnimation", "Plays the named sequence now.", ["OnAnimationBegun", "OnAnimationDone"], "string"),
        new("SetAnimationNoReset", "Plays the sequence unless it is already playing.", ["OnAnimationBegun", "OnAnimationDone"], "string"),
        new("SetDefaultAnimation", "Sets the sequence to return to after one finishes.", Type: "string"),
        new("SetPlaybackRate", "Sets the animation rate.", Type: "float"),
        new("Skin", "Sets the skin.", Type: "integer"),
        new("SetBodyGroup", "Sets the body group.", Type: "integer"),
        new("TurnOn", "Shows the prop."),
        new("TurnOff", "Hides the prop."),
        new("EnableCollision", "Makes it solid."),
        new("DisableCollision", "Makes it non-solid."),
        new("Break", "Breaks the prop (gibs) and removes it.", ["OnBreak"]),
    ];

    public static readonly PortDoc[] DynamicOut =
    [
        new("OnAnimationBegun", "A sequence started through an input."),
        new("OnAnimationDone", "That sequence finished (not for looping sequences)."),
        new("OnBreak", "The prop broke."),
    ];

    public static readonly PortDoc[] PhysicsIn =
    [
        new("EnableMotion", "Lets physics move it.", ["OnMotionEnabled"]),
        new("DisableMotion", "Freezes it in place."),
        new("Wake", "Wakes the physics object.", ["OnAwakened"]),
        new("Sleep", "Puts the physics object to sleep."),
        new("Break", "Breaks it and removes it.", ["OnBreak"]),
        new("Skin", "Sets the skin.", Type: "integer"),
    ];

    public static readonly PortDoc[] PhysicsOut =
    [
        new("OnBreak", "It broke."),
        new("OnMotionEnabled", "Motion was enabled (input or a damage/pickup that enables it)."),
        new("OnAwakened", "The physics object woke up."),
        new("OnPhysGunPickup", "A player picked it up (+use or physics gun)."),
        new("OnPlayerPickup", "A player picked it up, by hand or with the gravity gun."),
        new("OnPhysGunDrop", "A player dropped it."),
        new("OnOutOfWorld", "It fell out of the map."),
        new("OnPlayerUse", "A player used it."),
    ];
}

public partial class PropDynamicHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = PortDocs.Describe(Fgd.Inputs, PropDocs.DynamicIn);
    public override IReadOnlyList<IoPort> Outputs { get; } = PortDocs.Describe(Fgd.Outputs, PropDocs.DynamicOut);
    public override EntityLogic CreateLogic(SimEntity entity) => new DynamicPropLogic();
    public override SceneEntity Convert(HandlerContext context) =>
        context.WithFeature("dynamic_prop", "model", "skin", "DefaultAnim", "RandomAnimation", "solid", "StartDisabled", "SetBodyGroup", "modelscale", "spawnflags");
}

public partial class PropDynamicOverrideHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = PortDocs.Describe(Fgd.Inputs, PropDocs.DynamicIn);
    public override IReadOnlyList<IoPort> Outputs { get; } = PortDocs.Describe(Fgd.Outputs, PropDocs.DynamicOut);
    public override EntityLogic CreateLogic(SimEntity entity) => new DynamicPropLogic();
    public override SceneEntity Convert(HandlerContext context) =>
        context.WithFeature("dynamic_prop", "model", "skin", "DefaultAnim", "RandomAnimation", "solid", "StartDisabled", "SetBodyGroup", "health", "spawnflags");
}

/// <summary>CPhysicsProp: rigid body state the host owns; the logic tracks motion enabled/asleep and breaking.</summary>
public class PhysicsPropLogic(int startAsleep = 0x1, int motionDisabled = 0x8, int enableOnPickup = 0x40, int preventPickup = 0x200) : EntityLogic, ISkinnedLogic, ISoundLogic
{
    public IEnumerable<string?> Sounds => [BreakingProp.SoundOf(Self)];
    /// <summary>func_physbox has the same behaviour behind other flags (SF_PHYSBOX_*).</summary>
    public static PhysicsPropLogic Box() => new(0x1000, 0x8000, 0x20000, 0x200000);

    public bool MotionEnabled { get; private set; }
    public bool Asleep { get; private set; }
    double slips = -1; // out of any hand until then (ForceDrop)
    int? skin;
    public virtual int Skin => skin ?? Int("skin");

    /// <summary>Whether it can be lifted as things are now.</summary>
    public bool CanPickUp => !Flag(preventPickup) && Now >= slips && (MotionEnabled || Flag(enableOnPickup));

    // Held until something hits them hard enough, see Signal.
    protected override void Spawn() { MotionEnabled = !Flag(motionDisabled) && Self.Float("damagetoenablemotion") <= 0 && Self.Float("forcetoenablemotion") <= 0; Asleep = Flag(startAsleep); }

    /// <summary>Out of any hand for a moment.</summary>
    public void SlipAway() => slips = Now + 0.3;

    public void PickUp(SimEntity? by)
    {
        if (!MotionEnabled && Flag(enableOnPickup)) { MotionEnabled = true; Fire("OnMotionEnabled", by); }
        Asleep = false;
        Use(by, by);
    }

    /// <summary>CPhysicsProp::OnPhysGunPickup, by a gravity gun: taken, or only knocked away.</summary>
    public void PickUpByGun(SimEntity? by, bool punted)
    {
        if (!MotionEnabled && Flag(enableOnPickup)) { MotionEnabled = true; Fire("OnMotionEnabled", by); }
        Asleep = false;
        if (!MotionEnabled) return;
        Fire("OnPhysGunPickup", by);
        Fire(punted ? "OnPhysGunPunt" : "OnPhysGunOnlyPickup", by);
        if (!punted) Fire("OnPlayerPickup", by);
    }

    /// <summary>Below everything there is. Portal's maps send another cube then.</summary>
    public void FallOut() => Fire("OnOutOfWorld", Self);

    public virtual void Drop(SimEntity? by) => Fire("OnPhysGunDrop", by);

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "enablemotion": MotionEnabled = true; Effect("physics", "motion on"); Fire("OnMotionEnabled", d.Activator); return true;
            case "disablemotion": MotionEnabled = false; Effect("physics", "motion off"); return true;
            case "forcedrop": SlipAway(); return true;
            case "enablephyscannonpickup" or "disablephyscannonpickup": refused = input.StartsWith("disable", StringComparison.OrdinalIgnoreCase); return true;
            case "wake": if (Asleep) { Asleep = false; Fire("OnAwakened", d.Activator); } return true;
            case "sleep": Asleep = true; return true;
            case "break": BreakingProp.Break(World, Self, d.Activator); return true;
            case "skin": skin = d.Value.AsInt; Effect("skin", d.Value.ToString()); return true;
        }
        if (Burning.Takes(World, Self, input, d, false)) return true;
        if (health.Takes(input, d, this) is not { } broke) return false;
        if (broke) BreakingProp.Break(World, Self, d.Activator);
        return true;
    }

    bool loosened, refused;
    /// <summary>Whether a gravity gun may take or knock it.</summary>
    public bool AllowsGun => !refused;

    /// <summary>CPhysicsProp::OnTakeDamage: boards that are only held until somebody hits them.</summary>
    protected override void Signal(string signal, SimEntity? by)
    {
        if (Damage.Read(signal) is not var (points, force)) return;
        var broke = health.Hurt(points, by, this);
        if (points > 0) Fire("OnTakeDamage", by);
        float needs = Self.Float("forcetoenablemotion"), below = Self.Float("damagetoenablemotion");
        if (!broke && !loosened && !MotionEnabled && (needs > 0 && force >= needs || below > 0 && points > 0 && (health.Left(this) ?? 0) < below))
        {
            (loosened, MotionEnabled, Asleep) = (true, true, false);
            Fire("OnMotionEnabled", by);
        }
        if (broke) BreakingProp.Break(World, Self, by);
    }

    PropHealth health;

    protected override void Use(SimEntity? activator, SimEntity? caller)
    {
        Fire("OnPlayerUse", activator);
        Fire("OnPhysGunPickup", activator);
        Fire("OnPlayerPickup", activator); // props.cpp, CPhysicsProp::OnPhysGunPickup
    }
}

public partial class PropPhysicsHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = PortDocs.Describe(Fgd.Inputs, PropDocs.PhysicsIn);
    public override IReadOnlyList<IoPort> Outputs { get; } = PortDocs.Describe(Fgd.Outputs, PropDocs.PhysicsOut);
    public override EntityLogic CreateLogic(SimEntity entity) => new PhysicsPropLogic();
    public override SceneEntity Convert(HandlerContext context) =>
        context.WithFeature("physics_prop", "model", "skin", "massScale", "inertiaScale", "damagetoenablemotion", "forcetoenablemotion", "health", "spawnflags", "physdamagescale");
}

/// <summary>Pushes things once when told to; <see cref="LogicWorld.Pushes"/> has them for whoever runs the physics.</summary>
public sealed class PushLogic(string on) : EntityLogic
{
    protected override bool Input(string input, InputData d)
    {
        if (!input.Equals(on, StringComparison.OrdinalIgnoreCase)) return false;
        World.Pushes.Enqueue(Self);
        return true;
    }
}

public partial class EnvPhysimpactHandler { public override EntityLogic CreateLogic(SimEntity entity) => new PushLogic("Impact"); }
public partial class EnvPhysexplosionHandler { public override EntityLogic CreateLogic(SimEntity entity) => new PushLogic("Explode"); }
public partial class FuncClipVphysicsHandler { public override EntityLogic CreateLogic(SimEntity entity) => new ToggleBrushLogic(); }

public partial class FuncPhysboxHandler
{
    public override EntityLogic CreateLogic(SimEntity entity) => PhysicsPropLogic.Box();
}

public partial class PropPhysicsOverrideHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = PortDocs.Describe(Fgd.Inputs, PropDocs.PhysicsIn);
    public override IReadOnlyList<IoPort> Outputs { get; } = PortDocs.Describe(Fgd.Outputs, PropDocs.PhysicsOut);
    public override EntityLogic CreateLogic(SimEntity entity) => new PhysicsPropLogic();
    public override SceneEntity Convert(HandlerContext context) =>
        context.WithFeature("physics_prop", "model", "skin", "massScale", "health", "spawnflags");
}

/// <summary>
/// CAmbientGeneric: plays 'message' (a sound or soundscript) at 'health' volume (0-10) and 'pitch'. Looping sounds start at spawn unless
/// 'Start silent' (16); 'Is NOT looped' (32) sounds play once per PlaySound.
/// </summary>
public sealed class AmbientLogic : EntityLogic, ISoundLogic
{
    const int Everywhere = 1, StartSilent = 16, NotLooping = 32;
    const string Channel = "ambient";
    public bool Playing { get; private set; }
    public float Volume { get; private set; }
    public IEnumerable<string?> Sounds => [Key("message")];

    float Pitch => Float("pitch") is var p and > 0 ? Math.Min(p, 255) : 100;
    /// <summary>ComputeSoundlevel: 40 dB is left at 'radius'. Only for files; a script entry has its own.</summary>
    float Level => Flag(Everywhere) || Float("radius", 1250) is not (> 0 and var r) ? 0 : MathF.Max(1, (int)(40 + 20 * MathF.Log10(r / 36)));

    protected override void Spawn() => Volume = Math.Clamp(Float("health", 10), 0, 10);

    protected override void Activate()
    {
        if (Flag(StartSilent) || Flag(NotLooping)) return;
        Start(0);
        // Black Mesa's maps can say not to.
        if (!Bool("m_bDontModifyPitchVolOnSpawn")) ChangeSound(Channel, Volume / 10, Pitch); // sounds that play from the start take the map's values over the script's
    }

    void Start(float fade)
    {
        if (Playing) return; // CAmbientGeneric::InputPlaySound
        Playing = !Flag(NotLooping);
        Effect("sound.play", $"{Key("message")} vol {MoverMath.F(Volume)} pitch {Key("pitch")}");
        Play(Channel, Key("message"), Volume / 10, Pitch, Level, fade > 0 ? fade : Float("fadeinsecs"), Key("SourceEntityName") is { Length: > 0 } source ? World.Find(source) : null);
    }

    void Stop(float fade)
    {
        if (!Playing && !Flag(NotLooping)) return;
        Playing = false;
        Effect("sound.stop", Key("message"));
        StopSound(Channel, fade > 0 ? fade : Float("fadeoutsecs"));
    }

    protected override void OnRemove() { if (Playing) StopSound(Channel); }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "playsound": Start(0); return true;
            case "stopsound": Stop(0); return true;
            case "togglesound": if (Playing) Stop(0); else Start(0); return true;
            case "volume":
                Volume = Math.Clamp(d.Value.AsFloat, 0, 10);
                Effect("sound.volume", MoverMath.F(Volume));
                ChangeSound(Channel, Volume / 10);
                return true;
            case "pitch":
                Effect("sound.pitch", d.Value.ToString());
                ChangeSound(Channel, null, Math.Clamp(d.Value.AsFloat, 1, 255));
                return true;
            case "fadein": Effect("sound.fadein", d.Value.ToString()); Start(d.Value.AsFloat); return true;
            case "fadeout": Effect("sound.fadeout", d.Value.ToString()); Stop(d.Value.AsFloat); return true;
        }
        return false;
    }

    public override IReadOnlyDictionary<string, string> State =>
        new Dictionary<string, string> { ["playing"] = Playing.ToString(), ["volume"] = MoverMath.F(Volume) };
}

public partial class AmbientGenericHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = PortDocs.Describe(Fgd.Inputs,
        new("PlaySound", "Starts the sound; one that isn't looped starts over."),
        new("StopSound", "Stops the sound."),
        new("ToggleSound", "Stops a playing looped sound, else starts it."),
        new("Volume", "Sets volume 0-10.", Type: "float"),
        new("Pitch", "Sets pitch 1-255.", Type: "float"),
        new("FadeIn", "Fades in over the given seconds.", Type: "float"),
        new("FadeOut", "Fades out over the given seconds.", Type: "float"));
    public override EntityLogic CreateLogic(SimEntity entity) => new AmbientLogic();
    public override SceneEntity Convert(HandlerContext context) =>
        context.WithFeature("sound", "message", "health", "pitch", "pitchstart", "radius", "spawnflags", "SourceEntityName", "fadeinsecs", "fadeoutsecs");
}

/// <summary>Effect-only entities: each listed input becomes a trace effect for the host, optionally firing outputs.</summary>
public sealed class EffectLogic(IReadOnlyDictionary<string, string[]> fires, bool startsOn = false) : EntityLogic
{
    public bool On { get; private set; } = startsOn;
    /// <summary>What Color ("r g b") and SetScale last said; null = nothing.</summary>
    public string? Color { get; private set; }
    public string? Size { get; private set; }

    protected override bool Input(string input, InputData d)
    {
        if (input.Equals("Color", StringComparison.OrdinalIgnoreCase) || input.Equals("SetColor", StringComparison.OrdinalIgnoreCase)) Color = d.Value.ToString();
        else if (input.Equals("SetScale", StringComparison.OrdinalIgnoreCase)) Size = d.Value.ToString();
        var key = fires.Keys.FirstOrDefault(k => k.Equals(input, StringComparison.OrdinalIgnoreCase));
        if (key is null) return false;
        if (input.StartsWith("TurnOn", StringComparison.OrdinalIgnoreCase) || input.Equals("LightOn", StringComparison.OrdinalIgnoreCase) || input.StartsWith("Show", StringComparison.OrdinalIgnoreCase) || input.Equals("Enable", StringComparison.OrdinalIgnoreCase) || input.StartsWith("Start", StringComparison.OrdinalIgnoreCase)) On = true;
        else if (input.StartsWith("TurnOff", StringComparison.OrdinalIgnoreCase) || input.Equals("LightOff", StringComparison.OrdinalIgnoreCase) || input.StartsWith("Hide", StringComparison.OrdinalIgnoreCase) || input.Equals("Disable", StringComparison.OrdinalIgnoreCase) || input.StartsWith("Stop", StringComparison.OrdinalIgnoreCase)) On = false;
        else if (input.StartsWith("Toggle", StringComparison.OrdinalIgnoreCase)) On = !On;
        Effect(input, d.Value.Kind == IoValueKind.Void ? null : d.Value.ToString());
        foreach (var o in fires[key]) Fire(o, d.Activator);
        return true;
    }

    public override IReadOnlyDictionary<string, string> State => new Dictionary<string, string> { ["on"] = On.ToString() };
}

static class Effects
{
    public static Dictionary<string, string[]> Of(params string[] inputs) => inputs.ToDictionary(i => i, _ => Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
}

public partial class EnvSunHandler { public override EntityLogic CreateLogic(SimEntity entity) => new EffectLogic(Effects.Of("TurnOn", "TurnOff", "SetColor"), startsOn: true); }

public partial class EnvFadeHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = PortDocs.Describe(Fgd.Inputs,
        new PortDoc("Fade", "Fades the screen of the activator (or everyone, unless flag 4 'activator only') to rendercolor/renderamt over 'duration', holding 'holdtime'; flag 1 fades in, 8 stays out.", ["OnBeginFade"]),
        new PortDoc("FadeReverse", "The other way round, over 'ReverseFadeDuration'.", ["OnBeginFade"]));
    public override IReadOnlyList<IoPort> Outputs { get; } = PortDocs.Describe(Fgd.Outputs, new PortDoc("OnBeginFade", "The fade started."));
    public override EntityLogic CreateLogic(SimEntity entity) => new FadeLogic();
    public override SceneEntity Convert(HandlerContext context) => context.WithFeature("fade", "duration", "holdtime", "renderamt", "rendercolor", "spawnflags", "ReverseFadeDuration");
}

public partial class EnvShakeHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = PortDocs.Describe(Fgd.Inputs,
        new("StartShake", "Shakes players within 'radius' (everyone with flag 1) for 'duration' at 'amplitude'/'frequency'."),
        new("StopShake", "Stops the shake."),
        new("Amplitude", "Changes the amplitude of a running shake.", Type: "float"),
        new("Frequency", "Changes the frequency of a running shake.", Type: "float"));
    public override EntityLogic CreateLogic(SimEntity entity) => new ShakeLogic();
    public override SceneEntity Convert(HandlerContext context) => context.WithFeature("shake", "amplitude", "radius", "duration", "frequency", "spawnflags");
}

public partial class PointSpotlightHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = PortDocs.Describe(Fgd.Inputs, new("LightOn", "Turns the beam on."), new("LightOff", "Turns the beam off."));
    public override EntityLogic CreateLogic(SimEntity entity) => new EffectLogic(Effects.Of("LightOn", "LightOff"), startsOn: entity.HasSpawnFlag(1));
}

public partial class EnvSpriteHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = PortDocs.Describe(Fgd.Inputs,
        new("ShowSprite", "Makes the sprite visible."),
        new("HideSprite", "Hides the sprite."),
        new("ToggleSprite", "Flips visibility."));
    public override EntityLogic CreateLogic(SimEntity entity) =>
        new EffectLogic(Effects.Of("ShowSprite", "HideSprite", "ToggleSprite", "ColorRedValue", "ColorGreenValue", "ColorBlueValue", "SetScale", "Alpha", "Color"),
            startsOn: entity.HasSpawnFlag(1) || string.IsNullOrEmpty(entity.Name));
    public override SceneEntity Convert(HandlerContext context) =>
        context.WithFeature("sprite", "model", "scale", "rendermode", "renderamt", "rendercolor", "framerate", "GlowProxySize", "HDRColorScale", "spawnflags");
}

/// <summary>CEnvSoundscape: while enabled, the player in its radius (and in view) hears its soundscape; becoming the active one fires OnPlay.</summary>
public sealed class SoundscapeLogic : EntityLogic
{
    public bool Enabled { get; private set; }
    /// <summary>The entity that names the soundscape and its positions: a proxy points at another one.</summary>
    public SimEntity Main => Key("MainSoundscapeName") is { Length: > 0 } main && World.Find(main) is { } e ? e : Self;
    public string? Soundscape => Main.Get("soundscape") is { Length: > 0 } s ? s : null;
    /// <summary>Units; negative = anywhere in sight.</summary>
    public float Radius => Float("radius", 128);
    /// <summary>Becomes active by its trigger_soundscape, not by being near.</summary>
    public bool ByTrigger => Self.ClassName.Equals("env_soundscape_triggerable", StringComparison.OrdinalIgnoreCase);
    protected override void Spawn() => Enabled = !Bool("StartDisabled");

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "enable": Enabled = true; return true;
            case "disable": Enabled = false; return true;
            case "toggleenabled": Enabled = !Enabled; return true;
        }
        return false;
    }

    /// <summary>Host signal "Hear": the player is in range; an enabled soundscape becomes active.</summary>
    protected override void Signal(string signal, SimEntity? activator)
    {
        if (!Enabled || !signal.Equals("Hear", StringComparison.OrdinalIgnoreCase)) return;
        Effect("soundscape", Soundscape);
        Fire("OnPlay", activator);
    }
}

static class SoundscapeDocs
{
    public static readonly PortDoc[] In =
    [
        new("Enable", "Lets the soundscape become active."),
        new("Disable", "Stops it from becoming active."),
        new("ToggleEnabled", "Flips Enable/Disable."),
    ];
    public static readonly PortDoc[] Out = [new("OnPlay", "This soundscape became the player's active one.")];
}

public partial class EnvSoundscapeHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = PortDocs.Describe(Fgd.Inputs, SoundscapeDocs.In);
    public override IReadOnlyList<IoPort> Outputs { get; } = PortDocs.Describe(Fgd.Outputs, SoundscapeDocs.Out);
    public override EntityLogic CreateLogic(SimEntity entity) => new SoundscapeLogic();
    public override SceneEntity Convert(HandlerContext context) =>
        context.WithFeature("soundscape", "soundscape", "radius", "StartDisabled", "position0", "position1", "position2", "position3", "position4", "position5", "position6", "position7");
}

public partial class EnvSoundscapeTriggerableHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = PortDocs.Describe(Fgd.Inputs, SoundscapeDocs.In);
    public override IReadOnlyList<IoPort> Outputs { get; } = PortDocs.Describe(Fgd.Outputs, SoundscapeDocs.Out);
    public override EntityLogic CreateLogic(SimEntity entity) => new SoundscapeLogic();
    public override SceneEntity Convert(HandlerContext context) => context.WithFeature("soundscape", "soundscape", "radius", "StartDisabled");
}

public partial class EnvSoundscapeProxyHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = PortDocs.Describe(Fgd.Inputs, SoundscapeDocs.In);
    public override IReadOnlyList<IoPort> Outputs { get; } = PortDocs.Describe(Fgd.Outputs, SoundscapeDocs.Out);
    public override EntityLogic CreateLogic(SimEntity entity) => new SoundscapeLogic();
    public override SceneEntity Convert(HandlerContext context) => context.WithFeature("soundscape_proxy", "MainSoundscapeName", "radius");
}

public partial class EnvFogControllerHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = PortDocs.Describe(Fgd.Inputs,
        new("TurnOn", "Enables fog."), new("TurnOff", "Disables fog."),
        new("SetStartDist", "Sets the fog start distance.", Type: "float"), new("SetEndDist", "Sets the fog end distance.", Type: "float"),
        new("SetMaxDensity", "Sets the maximum density.", Type: "float"), new("SetColor", "Sets the primary colour.", Type: "color255"),
        new("SetColorSecondary", "Sets the secondary (blend) colour.", Type: "color255"), new("SetFarZ", "Sets the far clip plane.", Type: "integer"),
        new("SetAngles", "Sets the blend direction.", Type: "string"),
        new("SetColorLerpTo", "Colour to blend to on StartFogTransition.", Type: "color255"),
        new("SetColorSecondaryLerpTo", "Secondary colour to blend to.", Type: "color255"),
        new("SetStartDistLerpTo", "Start distance to blend to.", Type: "float"), new("SetEndDistLerpTo", "End distance to blend to.", Type: "float"),
        new("StartFogTransition", "Blends to the *LerpTo values over 'foglerptime'."));
    public override EntityLogic CreateLogic(SimEntity entity) => new FogLogic();
    public override SceneEntity Convert(HandlerContext context) =>
        context.WithFeature("fog", "fogenable", "fogblend", "fogcolor", "fogcolor2", "fogdir", "fogstart", "fogend", "fogmaxdensity", "farz", "foglerptime", "use_angles");
}

public partial class EnvTonemapControllerHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = PortDocs.Describe(Fgd.Inputs,
        new("SetTonemapScale", "Sets the tonemap scale.", Type: "float"), new("BlendTonemapScale", "\"<scale> <seconds>\": blends to a scale.", Type: "string"),
        new("SetTonemapRate", "Sets the auto-exposure adaptation rate.", Type: "float"),
        new("SetAutoExposureMin", "Sets the minimum exposure.", Type: "float"), new("SetAutoExposureMax", "Sets the maximum exposure.", Type: "float"),
        new("UseDefaultAutoExposure", "Reverts exposure limits."), new("UseDefaultBloomScale", "Reverts bloom."),
        new("SetBloomScale", "Sets bloom.", Type: "float"), new("SetBloomScaleRange", "Sets bloom min/max.", Type: "float"));
    public override EntityLogic CreateLogic(SimEntity entity) =>
        new EffectLogic(Effects.Of("SetTonemapScale", "BlendTonemapScale", "SetTonemapRate", "SetAutoExposureMin", "SetAutoExposureMax",
            "UseDefaultAutoExposure", "UseDefaultBloomScale", "SetBloomScale", "SetBloomScaleRange", "SetBloomExponent", "SetBloomSaturation", "SetTonemapPercentTarget", "SetTonemapPercentBrightPixels", "SetTonemapMinAvgLum"));
}

public partial class InfoPlayerStartHandler
{
    // A spawn point; flag 1 marks the master start when a map has several. Co-op hosts spawn every player around it.
    public override SceneEntity Convert(HandlerContext context) => context.WithFeature("spawn_point", "spawnflags", "angles");
}

public partial class InfoLandmarkHandler
{
    // Shared origin between two maps for trigger_changelevel: positions carry over relative to the landmark of the same name.
    public override SceneEntity Convert(HandlerContext context) => context.WithFeature("landmark", "targetname");
}

public partial class InfoTargetHandler
{
    // A named point other entities aim at (cameras, beams, teleports, scripts); no behaviour of its own.
    public override SceneEntity Convert(HandlerContext context) => context.WithFeature("target_point", "targetname");
}

public partial class InfoTeleportDestinationHandler
{
    public override SceneEntity Convert(HandlerContext context) => context.WithFeature("teleport_destination", "targetname");
}

/// <summary>
/// CPointTemplate: Template01..16 name entities captured at spawn and removed (unless flag 1). ForceSpawn creates copies; without flag 2
/// ('Preserve entity names') names that something else in the same template refers to, and those references, get a unique &amp;NNNN suffix; other names stay.
/// </summary>
public sealed class PointTemplateLogic : EntityLogic
{
    const int DontRemove = 1, PreserveNames = 2;
    readonly List<(IReadOnlyList<KeyValuePair<string, string>> Keys, SourceEntities.Entity? Original)> templates = [];
    int instance;

    public int TemplateCount => templates.Count;

    protected override void Activate()
    {
        for (var i = 1; i <= 16; i++)
        {
            if (Key($"Template{i:00}") is not { Length: > 0 } name) continue;
            foreach (var e in World.Find(name, null, Self).ToList())
            {
                templates.Add((e.Source?.KeyValues ?? [.. e.KeyValues], e.Source));
                if (!Flag(DontRemove)) World.Remove(e);
            }
        }
    }

    protected override bool Input(string input, InputData d)
    {
        if (!input.Equals("ForceSpawn", StringComparison.OrdinalIgnoreCase)) return false;
        CreateInstance();
        Fire("OnEntitySpawned", Self);
        return true;
    }

    /// <summary>CPointTemplate::CreateInstance: one copy of every template entity (also called by env_entity_maker, which fires its own output).</summary>
    /// <param name="maker">What spawns them: they sit around it as the originals do around this template.</param>
    public IReadOnlyList<SimEntity> CreateInstance(SimEntity? maker = null)
    {
        var turn = maker is null ? Quaternion.Identity : Views.Rotation(maker.Vector("angles")) * Quaternion.Conjugate(Views.Rotation(Self.Vector("angles")));
        IEnumerable<KeyValuePair<string, string>> Around(IReadOnlyList<KeyValuePair<string, string>> keys)
        {
            if (maker is null || keys.LastOrDefault(k => k.Key.Equals("origin", StringComparison.OrdinalIgnoreCase)).Value is not { } from) return keys;
            Vector3 Three(string? s) => s?.Split(' ', StringSplitOptions.RemoveEmptyEntries) is { Length: 3 } p && p.Select(x => float.TryParse(x, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) ? n : 0).ToArray() is var v ? new(v[0], v[1], v[2]) : default;
            static string Text(Vector3 v) => FormattableString.Invariant($"{v.X:0.###} {v.Y:0.###} {v.Z:0.###}");
            var at = maker.Vector("origin") + Vector3.Transform(Three(from) - Self.Vector("origin"), turn);
            var others = keys.Where(k => !k.Key.Equals("origin", StringComparison.OrdinalIgnoreCase));
            if (MathF.Abs(turn.W) > 0.999999f) return [.. others, new("origin", Text(at))];
            var angles = MeasureMovementLogic.Angles(Quaternion.Normalize(turn * Views.Rotation(Three(keys.LastOrDefault(k => k.Key.Equals("angles", StringComparison.OrdinalIgnoreCase)).Value))));
            return [.. others.Where(k => !k.Key.Equals("angles", StringComparison.OrdinalIgnoreCase)), new("origin", Text(at)), new("angles", Text(angles))];
        }
        instance++;
        var names = templates.Select(t => t.Keys.LastOrDefault(kv => kv.Key.Equals("targetname", StringComparison.OrdinalIgnoreCase)).Value)
            .Where(n => !string.IsNullOrEmpty(n)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Templates_ReconnectIOForGroup: nobody inside asks for HL2's Barney, so he keeps the name the rest of the map calls him by.
        static bool Naming(KeyValuePair<string, string> kv) => kv.Key.Equals("targetname", StringComparison.OrdinalIgnoreCase);
        names.IntersectWith(templates.SelectMany(t => t.Keys).Where(kv => !Naming(kv)).Select(kv => kv.Value.Split(kv.Value.Contains('\x1B') ? '\x1B' : ',')[0]).ToList());
        string Fix(string value)
        {
            if (Flag(PreserveNames)) return value;
            if (names.Contains(value)) return $"{value}&{instance:0000}";
            // Connection values: fix the target field (comma or ESC separated).
            var sep = value.Contains('\x1B') ? '\x1B' : ',';
            var parts = value.Split(sep);
            if (parts.Length >= 2 && names.Contains(parts[0])) { parts[0] = $"{parts[0]}&{instance:0000}"; return string.Join(sep, parts); }
            return value;
        }
        // The first copy takes the original's place, so a host can show it; so does a later one once that is gone. For any others the host is asked; without it they are only there for the logic.
        SourceEntities.Entity? Free(SourceEntities.Entity? original) => original is not null && World.Entities.All(e => e.Removed || !ReferenceEquals(e.Source, original)) ? original : original is null ? null : World.Another?.Invoke(original);
        return [.. templates.Select(t => World.Create([.. Around(t.Keys).Select(kv => new KeyValuePair<string, string>(kv.Key, Fix(kv.Value)))], Free(t.Original)))];
    }
}

public partial class PointTemplateHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = PortDocs.Describe(Fgd.Inputs,
        new PortDoc("ForceSpawn", "Spawns a copy of every template entity (names fixed up unless flag 2).", ["OnEntitySpawned"]));
    public override IReadOnlyList<IoPort> Outputs { get; } = PortDocs.Describe(Fgd.Outputs,
        new PortDoc("OnEntitySpawned", "ForceSpawn created the copies."));
    public override EntityLogic CreateLogic(SimEntity entity) => new PointTemplateLogic();
    public override SceneEntity Convert(HandlerContext context) =>
        context.WithFeature("template", [.. Enumerable.Range(1, 16).Select(i => $"Template{i:00}"), "spawnflags"]);
}
