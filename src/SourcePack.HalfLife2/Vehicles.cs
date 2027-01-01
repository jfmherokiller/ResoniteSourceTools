using System.Numerics;
using SourcePack.Base;
using SourcePacks;
using SourcePacks.Logic;

namespace SourcePack.HalfLife2;

/// <summary>
/// prop_vehicle_*: stands on its wheels and goes where an npc_vehicledriver steers it. Nobody can get in. The engine has real wheels and springs; here it keeps to the ground under its two axles
/// and turns no tighter than its steering lets it. Its nose is the model's +y, a quarter turn from everything else's.
/// The converter writes what its script says into these keys (MapVehicles): top speed in units/s, and the engine's sounds.
/// </summary>
public sealed class VehicleLogic : EntityLogic, ISoundLogic, IPlacedLogic
{
    public const string SpeedKey = "script_maxspeed", SteerKey = "script_steering", StartKey = "script_start", IdleKey = "script_idle", GoKey = "script_gear", StopKey = "script_stop";
    public static readonly string[] Classes = ["prop_vehicle", "prop_vehicle_driveable", "prop_vehicle_jeep", "prop_vehicle_airboat", "prop_vehicle_apc"];

    const double Tick = 0.05;
    const float Pull = 250, Brakes = 350, Axle = 70, AxleBase = 170, HighStep = 48, Deep = 128;
    /// <summary>From its middle to its front bumper, about.</summary>
    public const float HalfLength = 100;

    Vector3 at, was;
    Vector3 angles, turned;
    double since;
    string? engine;
    bool on = true;

    /// <summary>How fast it goes, units/s.</summary>
    public float Speed { get; private set; }
    /// <summary>Where the driver wants it to be and how fast; null = nobody steers.</summary>
    public (Vector3 Point, float Speed)? Wanted { get; set; }

    float Share => (float)Math.Clamp((Now - since) / Tick, 0, 1);
    public Vector3 Position => Vector3.Lerp(was, at, Share);
    public Vector3 Angles => turned + (angles - turned) * Share;
    /// <summary>Whether it was ever moved from where the map put it.</summary>
    public bool Moved { get; private set; }
    public float TopSpeed => Float(SpeedKey) is var v and > 0 ? v : 30 * 17.6f;
    public static Vector3 Nose(float yaw) => Forward(new(0, yaw + 90, 0));

    IEnumerable<string?> ISoundLogic.Sounds => [Key(StartKey), Key(IdleKey), Key(GoKey), Key(StopKey)];

    protected override void Spawn()
    {
        at = was = Self.Vector("origin");
        angles = turned = Self.Vector("angles");
        since = Now - 1;
    }

    // It drops onto its wheels; maps put them a little above the street.
    protected override void Activate()
    {
        if (Self.Get("parentname") is { Length: > 0 } || !Stand(at, angles.Y, out var ground)) return;
        (at, angles) = ground;
        (was, turned, Moved) = (at, angles, true);
    }

    bool Stand(Vector3 place, float yaw, out (Vector3 At, Vector3 Angles) to)
    {
        var nose = Nose(yaw);
        float? Under(Vector3 p) => World.Options.Floor?.Invoke(p + new Vector3(0, 0, HighStep), HighStep + Deep);
        to = (place, new(0, yaw, angles.Z));
        if (Under(place + nose * Axle) is not { } front || Under(place - nose * Axle) is not { } back) return false;
        to = (place with { Z = (front + back) / 2 }, new(0, yaw, MathF.Atan2(front - back, 2 * Axle) * 180 / MathF.PI));
        return true;
    }

    internal void Drive()
    {
        if (!on || NextThink("drive") is not null) return;
        if (Key(StartKey) is { Length: > 0 } start) Play("engine start", start);
        Think(0, Roll, "drive");
    }

    void Sound(string? key)
    {
        if (key == engine) return;
        engine = key;
        if (key is not null && Key(key) is { Length: > 0 } sound) Play("engine", sound); else StopSound("engine", 0.5f);
    }

    void Roll()
    {
        var goal = on && Wanted is { } w ? w : (Point: at + Nose(angles.Y), Speed: 0f);
        Speed = Speed < goal.Speed ? MathF.Min(goal.Speed, Speed + Pull * (float)Tick) : MathF.Max(goal.Speed, Speed - Brakes * (float)Tick);
        var to = goal.Point - at;
        float off = new Vector2(to.X, to.Y).Length() < 1 ? 0 : Turn(MathF.Atan2(to.Y, to.X) * 180 / MathF.PI - 90 - angles.Y);
        var tightest = AxleBase / MathF.Tan(Math.Clamp(Float(SteerKey) is var s and > 0 ? s : 30, 5, 60) * MathF.PI / 180);
        var most = Speed / tightest * 180 / MathF.PI * (float)Tick;
        var yaw = angles.Y + Math.Clamp(off, -most, most);
        (was, turned, since) = (Position, Angles, Now);
        var next = at + Nose(yaw) * Speed * (float)Tick;
        if (Stand(next, yaw, out var on2)) (at, angles) = (on2.At with { Z = at.Z + Math.Clamp(on2.At.Z - at.Z, -12, 12) }, on2.Angles with { Z = angles.Z + Math.Clamp(on2.Angles.Z - angles.Z, -2, 2) });
        else (at, angles) = (next, angles with { Y = yaw });
        Moved = true;
        Sound(!on ? null : Speed > 20 ? GoKey : IdleKey);
        if (Speed > 0 || on && Wanted is not null) Think(Tick, Roll, "drive");

        static float Turn(float a) => a - 360 * MathF.Round(a / 360);
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "turnon": on = true; return true;
            case "turnoff":
                if (!on) return true;
                on = false;
                Sound(null);
                if (Key(StopKey) is { Length: > 0 } stop) Play("engine start", stop);
                return true;
            case "action" or "lock" or "unlock" or "handbrakeon" or "handbrakeoff" or "startremoveguns" or "removegun" or "showhudhint" or "hidehudhint" or "enablegun" or "setcargohopperheight" or "startfiring" or "stopfiring":
                return true; // nobody gets in
        }
        return false;
    }
}

/// <summary>
/// CNPC_VehicleDriver: unseen, drives 'vehicle' along path_tracks. It slows for turns (not as much as the game, which steers better at a crawl), between 'driverminspeed' and 'drivermaxspeed' of what the vehicle can do, and stops at the last one.
/// It shoots at nobody.
/// </summary>
public sealed class VehicleDriverLogic : EntityLogic
{
    const int Inactive = 0x10000;
    const double Tick = 0.1;
    const float Ahead = 220;
    float low, high;
    bool stopped;
    Vector3 from;
    SimEntity? goal;

    VehicleLogic? Vehicle => Key("vehicle") is { Length: > 0 } name ? World.Find(name) is { Removed: false, Logic: VehicleLogic v } ? v : null : null;

    protected override void Spawn()
    {
        high = Key("drivermaxspeed") is null ? 1 : Float("drivermaxspeed");
        low = Float("driverminspeed");
    }

    protected override void Activate() { if (!Flag(Inactive) && Key("target") is { Length: > 0 } first) Go(World.Find(first)); }

    protected override void OnRemove() { if (Vehicle is { } v) v.Wanted = null; }

    void Go(SimEntity? to)
    {
        if (to is null || Vehicle is not { } v) return;
        (goal, from, stopped) = (to, v.Position, false);
        Effect("drives", $"to {to}");
        Think(0, Steer, "steer");
        v.Drive();
    }

    void Steer()
    {
        if (goal is null || Vehicle is not { } v) return;
        var at = v.Position;
        // Past the plane through the corner, with its nose.
        while (goal is { } g && Flat(g.Vector("origin") - from) is var leg && (leg.LengthSquared() < 1 || Vector2.Dot(Flat(g.Vector("origin") - at), Vector2.Normalize(leg)) < VehicleLogic.HalfLength))
        {
            from = g.Vector("origin");
            if (g.Float("speed") is > 0 and <= 1 and var s) high = s;
            goal = g.Get("target") is { Length: > 0 } n ? World.Find(n) : null;
            World.FireOutput(g, "OnPass", IoValue.Void, Self);
        }
        if (goal is null) { v.Wanted = null; Effect("arrives"); return; }
        // Where the road is a little ahead of it: round the corners instead of up to them.
        var left = Ahead;
        Vector3 a = from, b = goal.Vector("origin");
        var along = b - a;
        var t = along.LengthSquared() < 1 ? 1 : Math.Clamp(Vector3.Dot(at - a, along) / along.LengthSquared(), 0, 1);
        a += along * t;
        for (SimEntity? next = goal; ;)
        {
            var far = Vector3.Distance(a, b);
            if (far >= left || next!.Get("target") is not { Length: > 0 } n || World.Find(n) is not { } after) { if (far > 1) a = Vector3.Lerp(a, b, Math.Min(1, left / far)); else a = b; break; }
            left -= far;
            (a, b, next) = (b, after.Vector("origin"), after);
        }
        var way = Flat(a - at);
        var right = Flat(EntityLogic.Forward(new(0, v.Angles.Y, 0)));
        var share = way.LengthSquared() < 1 ? 1 : Math.Clamp(1 - MathF.Abs(Vector2.Dot(Vector2.Normalize(way), right)), Math.Max(low, 0.4f), 1);
        v.Wanted = (a, stopped ? 0 : share * v.TopSpeed * high);
        Think(Tick, Steer, "steer");
        static Vector2 Flat(Vector3 p) => new(p.X, p.Y);
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "gotopathcorner": Go(d.Value.Text is { Length: > 0 } name ? World.Find(name, d.Activator, d.Caller).FirstOrDefault() : null); return true;
            case "setdriversmaxspeed": high = d.Value.AsFloat; return true;
            case "setdriversminspeed": low = d.Value.AsFloat; return true;
            case "stop": stopped = true; return true;
            case "startforward": stopped = false; if (goal is null && Key("target") is { Length: > 0 } first) Go(World.Find(first)); return true;
            case "startfiring" or "stopfiring": return true;
        }
        return false;
    }
}
