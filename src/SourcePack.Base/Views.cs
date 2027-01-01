using System.Numerics;
using SourcePacks;
using SourcePacks.Logic;

namespace SourcePack.Base;

/// <summary>An entity that shows a player the map from somewhere else. Only one at a time does.</summary>
public interface IViewLogic
{
    bool On { get; }
    /// <summary>Whoever set it off; null = the player.</summary>
    SimEntity? Viewer { get; }
    /// <summary>They can't walk meanwhile.</summary>
    bool Holds { get; }
    /// <summary>Degrees across; 0 = as they usually see.</summary>
    float Fov { get; }
    /// <summary>A place of its own on the map, wherever the entity is; null = <see cref="Offset"/> from there, and its angles.</summary>
    (Vector3 At, Quaternion Turn)? Flight { get; }
    Vector3 Offset { get; }
    /// <summary>It keeps turning to this, at a point of its model if that has it.</summary>
    SimEntity? LookAt { get; }
    string? LookPoint { get; }
    /// <summary>A point of its own model it sees from, if it has one and the host knows where that is.</summary>
    string? EyePoint => null;
    /// <summary>Its viewer was just sent to where it is. The host may know that place better than the logic, when it rides on a model's bone; it sets this back.</summary>
    bool Landing { get => false; set { } }
    /// <summary>Looks straight there when it starts, instead of turning there slowly.</summary>
    bool Snaps { get; }
    void Disable();
}

public static class Views
{
    public const float EyeHeight = 64;

    /// <summary>mathlib AngleQuaternion.</summary>
    public static Quaternion Rotation(Vector3 angles)
    {
        static Quaternion About(Vector3 axis, float degrees) => Quaternion.CreateFromAxisAngle(axis, degrees * MathF.PI / 180);
        return About(Vector3.UnitZ, angles.Y) * About(Vector3.UnitY, angles.X) * About(Vector3.UnitX, angles.Z);
    }

    public static (Vector3 Eyes, Vector3 Look) Of(LogicWorld world, SimEntity? who)
    {
        who ??= world.Player;
        foreach (var w in world.Watchers) if (ReferenceEquals(w.Who, who)) return (w.Eyes, w.Look);
        return (who.Vector("origin") + new Vector3(0, 0, EyeHeight), default);
    }

    /// <summary>Whoever takes a view over ends the one before.</summary>
    public static void EndOthers(LogicWorld world, EntityLogic but)
    {
        foreach (var other in world.Entities.Select(e => e.Logic).OfType<IViewLogic>().Where(v => v.On && !ReferenceEquals(v, but)).ToList()) other.Disable();
    }
}

/// <summary>CTriggerCamera (point_viewcontrol, triggers.cpp). It follows its 'target' and, while it has one, goes along the corners from 'moveto'.</summary>
public sealed class ViewControlLogic : EntityLogic, IViewLogic
{
    const int FromPlayer = 1, AtPlayer = 2, TakesControl = 4, ForEver = 8, Snap = 16;
    const double Tick = 0.03;
    SimEntity? corner;
    double until, stop;
    float speed, wanted, left;
    Vector3 way, velocity;

    public bool On { get; private set; }
    public SimEntity? Viewer { get; private set; }
    public bool Holds => Flag(TakesControl);
    public float Fov => Float("fov");
    public (Vector3, Quaternion)? Flight => null;
    public Vector3 Offset { get; private set; }
    public bool Landing { get; set; }
    public SimEntity? LookAt { get; private set; }
    public string? LookPoint => Key("targetattachment") is { Length: > 0 } p ? p : null;
    public bool Snaps => Flag(Snap);

    Vector3 Base => World.Options.Place?.Invoke(Self) ?? Self.Vector("origin");

    void Enable(SimEntity? by)
    {
        if (On) return;
        Views.EndOthers(World, this);
        On = true;
        Viewer = by?.ClassName == "player" ? by : null;
        until = Now + Float("wait", 10);
        speed = wanted = Float("speed");
        LookAt = Flag(AtPlayer) ? Viewer ?? World.Player : Key("target") is { Length: > 0 } t ? World.Find(t, by, Self).FirstOrDefault() : null;
        corner = Key("moveto") is { Length: > 0 } m ? World.Find(m, by, Self).FirstOrDefault() : null;
        stop = Now;
        if (corner is not null) { if (corner.Float("speed") is var s and not 0) wanted = s; stop += corner.Float("wait"); }
        if (Flag(FromPlayer)) Offset = Views.Of(World, Viewer).Eyes - Base;
        (left, velocity, way) = (0, default, default);
        Effect("view.on");
        if (LookAt is not null) Think(Tick, Follow, "view");
    }

    public void Disable()
    {
        if (!On) return;
        On = false;
        CancelThink("view");
        Effect("view.off");
        Fire("OnEndFollow", Self);
    }

    protected override void OnRemove() => On = false;

    void Follow()
    {
        if (LookAt is null or { Removed: true } || !Flag(ForEver) && until < Now) { Disable(); return; }
        Move((float)Tick);
        Think(Tick, Follow, "view");
    }

    /// <summary>CTriggerCamera::Move, per tick of the engine's own length.</summary>
    void Move(float seconds)
    {
        if (corner is null && velocity.LengthSquared() < 1) return;
        const float EngineTick = 0.015f;
        for (var t = 0f; t < seconds - 1e-4f; t += EngineTick)
        {
            if (corner is not null)
            {
                left -= speed * EngineTick;
                if (left <= 0)
                {
                    World.Accept(corner, "InPass", IoValue.Void, Self, Self);
                    corner = corner.Get("target") is { Length: > 0 } n ? World.Find(n) : null;
                    if (corner is null) velocity = default;
                    else
                    {
                        if (corner.Float("speed") is var s and not 0) wanted = s;
                        way = corner.Vector("origin") - (Base + Offset);
                        left = way.Length();
                        way = left > 1e-3f ? way / left : default;
                        stop = Now + corner.Float("wait");
                    }
                }
                float Key(string key) => Float(key) is var v and not 0 ? v : 500;
                static float Toward(float to, float from, float by) => MathF.Abs(to - from) <= by ? to : from + MathF.Sign(to - from) * by;
                speed = stop > Now ? Toward(0, speed, Key("deceleration") * EngineTick) : Toward(wanted, speed, Key("acceleration") * EngineTick);
                const float Fraction = 2 * EngineTick;
                if (corner is not null) velocity = way * speed * Fraction + velocity * (1 - Fraction);
            }
            if (!Flag(TakesControl)) velocity *= 0.8f;
            Offset += velocity * EngineTick;
        }
    }

    protected override void Use(SimEntity? activator, SimEntity? caller) { if (On) Disable(); else Enable(activator); }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "enable": Enable(d.Activator); return true;
            case "disable": Disable(); return true;
            // Portal 2. Whoever watched goes on from there with their own eyes: nothing else ends the camera that gets you out of bed in sp_a1_intro1.
            case "teleporttoview":
                World.Teleport(Viewer ?? World.Player, Base + Offset - new Vector3(0, 0, Views.EyeHeight), World.Options.Facing?.Invoke(Self) ?? Self.Vector("angles"));
                Landing = On;
                Disable();
                return true;
        }
        return false;
    }

    public override IReadOnlyDictionary<string, string> State => new Dictionary<string, string> { ["on"] = On.ToString() };
}

public partial class PointViewcontrolHandler { public override EntityLogic CreateLogic(SimEntity entity) => new ViewControlLogic(); }

/// <summary>CFuncTrain (trains.cpp): the older kind of train, whose middle goes from path_corner to path_corner. One without a name starts by itself.</summary>
public sealed class FuncTrainLogic : EntityLogic, ISoundLogic
{
    const int Waits = 1, Teleports = 2; // SF_TRAIN_WAIT_RETRIGGER, SF_CORNER_TELEPORT
    SimEntity? corner;
    Vector3 from, to;
    double since, takes;
    float speed, wait;
    bool waiting, moving;

    string MoveSound => Self.Get("noise1") is { Length: > 0 } s ? s : "Plat.DefaultMoving";
    string StopSoundName => Self.Get("noise2") is { Length: > 0 } s ? s : "Plat.DefaultArrive";
    public IEnumerable<string?> Sounds => [MoveSound, StopSoundName];

    Vector3 Middle => World.BrushBounds(Self) is var (a, b) ? (a + b) / 2 : default;

    /// <summary>Of its origin; null = it has no track.</summary>
    public Vector3? Position => corner is null ? null : takes <= 0 ? to : Vector3.Lerp(from, to, (float)Math.Clamp((Now - since) / takes, 0, 1));

    protected override void Spawn() => speed = Float("speed") is var s and not 0 ? s : 100;

    protected override void Activate()
    {
        if (Key("target") is not { Length: > 0 } t || World.Find(t) is not { } first) return;
        corner = first;
        Self.Set("target", first.Get("target") ?? "");
        from = to = first.Vector("origin") - Middle;
        waiting = Self.Name is { Length: > 0 };
        if (!waiting) Think(0.1, Next, "train");
    }

    void Arrive()
    {
        moving = false;
        World.Accept(corner!, "InPass", IoValue.Void, Self, Self);
        if (waiting || corner!.HasSpawnFlag(Waits)) { waiting = true; Quiet(); return; }
        // -1 waits for ever.
        if (wait != 0) { Quiet(); if (wait > 0) Think(wait, Next, "train"); }
        else Next();
    }

    void Quiet()
    {
        StopSound("move");
        Play("stop", StopSoundName, Float("volume", 0.85f));
    }

    void Next()
    {
        if (Key("target") is not { Length: > 0 } t || World.Find(t) is not { } next) { Quiet(); return; }
        Self.Set("target", next.Get("target") ?? "");
        wait = next.Float("wait");
        if (corner?.Float("speed") is { } s and not 0) speed = s;
        corner = next;
        (from, to, since) = (Position ?? to, next.Vector("origin") - Middle, Now);
        if (next.HasSpawnFlag(Teleports)) from = to;
        takes = Vector3.Distance(from, to) / MathF.Max(speed, 1);
        moving = true;
        if (takes > 0) Play("move", MoveSound, Float("volume", 0.85f));
        // A ring of corners in one place would never end.
        Think(Math.Max(takes, 0.015), Arrive, "train");
    }

    void Start()
    {
        if (!waiting || corner is null) return;
        waiting = false;
        Next();
    }

    void Stop()
    {
        if (waiting) return;
        waiting = true;
        if (moving && corner is not null) { Self.Set("target", corner.Name ?? ""); to = from = Position!.Value; takes = 0; }
        moving = false;
        CancelThink("train");
        Quiet();
    }

    protected override void Use(SimEntity? activator, SimEntity? caller) { if (waiting) Start(); else Stop(); }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "start": Start(); return true;
            case "stop": Stop(); return true;
            case "toggle": if (waiting) Start(); else Stop(); return true;
        }
        return false;
    }
}

/// <summary>CDynamicLight: a light the game adds to what is baked. 'brightness' is a power of two, 'distance' how far it reaches.</summary>
public sealed class DynamicLightLogic : EntityLogic
{
    public bool On { get; private set; } = true;
    /// <summary>Linear.</summary>
    public Vector3 Light { get; private set; }
    public float Reach => Float("distance");

    protected override void Spawn()
    {
        var c = Words.Color(Key("_light"), Vector3.One);
        Light = new Vector3(MathF.Pow(c.X, 2.2f), MathF.Pow(c.Y, 2.2f), MathF.Pow(c.Z, 2.2f)) * MathF.Pow(2, Math.Clamp(Float("brightness"), -15, 15));
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "turnon": On = true; return true;
            case "turnoff": On = false; return true;
            case "toggle": On = !On; return true;
            case "distance" or "brightness" or "_inner_cone" or "_cone" or "spotlight_radius" or "style": Self.Set(input.ToLowerInvariant(), d.Value.ToString()); Spawn(); return true;
            case "color": Self.Set("_light", d.Value.ToString()); Spawn(); return true;
        }
        return false;
    }
}

public partial class LightDynamicHandler { public override EntityLogic CreateLogic(SimEntity entity) => new DynamicLightLogic(); }

/// <summary>CDecal and CProjectedDecal (world.cpp) with a name: there once somebody asks for it.</summary>
public sealed class DecalLogic : EntityLogic
{
    /// <summary>Those without a name are part of the map.</summary>
    public bool On { get; private set; }
    protected override void Spawn() => On = Self.Name is null;
    protected override void Use(SimEntity? activator, SimEntity? caller) => On = true;
    protected override bool Input(string input, InputData d) { if (!input.Equals("Activate", StringComparison.OrdinalIgnoreCase)) return false; On = true; return true; }
}

public partial class InfodecalHandler { public override EntityLogic CreateLogic(SimEntity entity) => new DecalLogic(); }

/// <summary>
/// CGibShooter and CEnvShooter (effects.cpp): throws copies of a model. The converter has put one loose prop on the map for each shooter, named after it (<see cref="SourceEntities.Gibs"/>), which is
/// taken away at the start and is what gets copied.
/// </summary>
public sealed class ShooterLogic : EntityLogic
{
    const int Repeats = 1;
    const double Longest = 25;
    SourceEntities.Entity? gib;
    int thrown;

    protected override void Activate()
    {
        if (Self.Source is not { } s || World.Find(SourceEntities.Gibs.Name(s.Index)) is not { } there) return;
        gib = there.Source;
        World.Remove(there);
    }

    void Shoot()
    {
        float Chance() => (float)World.Random.NextDouble() * 2 - 1;
        var turn = Views.Rotation(World.Options.Facing?.Invoke(Self) ?? Self.Vector("angles"));
        Vector3 ahead = Vector3.Transform(Vector3.UnitX, turn), right = Vector3.Transform(-Vector3.UnitY, turn), up = Vector3.Transform(Vector3.UnitZ, turn);
        var spread = Float("m_flVariance");
        var way = ahead * (1 + Chance() * spread) + right * (Chance() * spread) + up * (Chance() * spread);
        way = way.LengthSquared() > 1e-6f ? Vector3.Normalize(way) : ahead;
        if (gib is not null)
        {
            // The map's own one first, if none is in the air; then as many more as the host makes.
            var source = World.Entities.All(e => e.Removed || !ReferenceEquals(e.Source, gib)) ? gib : World.Another?.Invoke(gib);
            if (source is not null)
            {
                var piece = World.Create(gib.KeyValues, source);
                var spin = Float("gibanglevelocity") is var s and not 0 ? s : 200;
                World.Throws.Enqueue((piece, way * Float("m_flVelocity", 200), new Vector3(Chance(), Chance(), 0) * spin));
                var life = Float("m_flGibLife", 25);
                World.Schedule(piece, life is > 0 and < (float)Longest ? life * (0.95 + 0.1 * World.Random.NextDouble()) : Longest, "gib", () => World.Remove(piece));
            }
        }
        Effect("shoot");
        if (++thrown < Int("m_iGibs", 3)) { Think(Math.Max(0, Float("delay")), Shoot, "shoot"); return; }
        thrown = 0;
        if (!Flag(Repeats)) Remove();
    }

    protected override bool Input(string input, InputData d)
    {
        if (!input.Equals("Shoot", StringComparison.OrdinalIgnoreCase)) return false;
        Think(0, Shoot, "shoot");
        return true;
    }
}

public partial class EnvShooterHandler { public override EntityLogic CreateLogic(SimEntity entity) => new ShooterLogic(); }

/// <summary>CFunc_Dust: specks of dust in a brush.</summary>
public sealed class DustLogic : EntityLogic
{
    bool on;

    string? Name => World.BrushBounds(Self) is var (a, b) ? EngineEffects.Dust(Self.ClassName, Self.Get, a, b) : null;

    protected override void Activate() { if (!Bool("StartDisabled")) Set(true); }

    void Set(bool to)
    {
        if (on == to || Name is not { } name) return;
        on = to;
        World.Particles.Enqueue(new(Self, name, on));
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "turnon": Set(true); return true;
            case "turnoff": Set(false); return true;
        }
        return false;
    }
}

public partial class FuncDustmotesHandler { public override EntityLogic CreateLogic(SimEntity entity) => new DustLogic(); }
public partial class FuncDustcloudHandler { public override EntityLogic CreateLogic(SimEntity entity) => new DustLogic(); }
/// <summary>Its inputs for speed, rate and length do nothing: the effect is made at conversion.</summary>
public partial class EnvSmokestackHandler { public override EntityLogic CreateLogic(SimEntity entity) => new SteamLogic(); }

/// <summary>CEnvZoom (env_zoom.cpp) and CBasePlayer::GetFOV: how wide the player sees, going there in 'Rate' seconds. The last one counts.</summary>
public sealed class ZoomLogic : EntityLogic
{
    /// <summary>default_fov.</summary>
    public const float Usual = 75;
    double since = -1;
    float from, to;

    float Value => Float("Rate") is > 0 and var takes && (float)Math.Clamp((Now - since) / takes, 0, 1) is var t ? float.Lerp(from, to, t * t * (3 - 2 * t)) : to;

    /// <summary>Degrees across; null = as they usually see.</summary>
    public static float? Of(LogicWorld world)
    {
        ZoomLogic? last = null;
        foreach (var e in world.Entities) if (e.Logic is ZoomLogic { since: >= 0 } z && (last is null || z.since >= last.since)) last = z;
        return last is null || last.to == Usual && last.Value == Usual ? null : last.Value;
    }

    void Set(float fov)
    {
        var now = Of(World) ?? Usual;
        foreach (var e in World.Entities) if (e.Logic is ZoomLogic z) z.since = -1;
        (from, to, since) = (now, fov > 0 ? fov : Usual, Now);
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "zoom": Set(Float("FOV")); return true;
            case "unzoom": Set(0); return true;
        }
        return false;
    }
}

public partial class EnvZoomHandler { public override EntityLogic CreateLogic(SimEntity entity) => new ZoomLogic(); }
