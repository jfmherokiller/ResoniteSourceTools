using System.Numerics;
using SourcePack.Base;
using SourcePacks;
using SourcePacks.Logic;

namespace SourcePack.HalfLife2;

// Found in the maps of Lost Coast and the two episodes.

/// <summary>
/// ai_goal_follow (ai_behavior_follow.cpp): 'actor' stays near somebody, the player as a rule, until they are told otherwise or a script or scene wants them. Nobody looks for cover or for a
/// place to stand here: they come as near as their formation says and stop.
/// </summary>
public sealed class FollowLogic : EntityLogic
{
    const double Tick = 0.25;
    const float WalkWithin = 190, TargetMoved = 36; // walkTolerance, targetMoveTolerance
    const int Tight = 4;
    bool active;
    Vector3 bound;
    readonly Dictionary<CharacterLogic, bool> coming = [];

    public static IEnumerable<string> Sequences => [CharacterLogic.Walk, CharacterLogic.Run];

    (float Near, float Far) Range => Int("Formation") == Tight ? (40, 60) : (120, 160);

    /// <summary>'SearchType' 1 takes 'actor' as a class.</summary>
    public static IEnumerable<SimEntity> Actors(LogicWorld world, SimEntity goal) => goal.Get("actor") is not { Length: > 0 } name ? []
        : goal.Int("SearchType") == 1 ? world.Entities.Where(e => !e.Removed && e.ClassName.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList() : CharacterLogic.Called(world, name, null, goal);

    protected override void Activate() { if (Bool("StartActive")) Start(); }

    void Start()
    {
        if (active) return;
        active = true;
        Effect("follow", $"{Key("actor")} after {Key("goal") ?? "the player"}");
        Think(0.1, Go, "follow");
    }

    void Stop()
    {
        active = false;
        CancelThink("follow");
        foreach (var (c, _) in coming.Where(x => x.Value)) Halt(c);
        coming.Clear();
    }

    static void Halt(CharacterLogic c)
    {
        if (c is not { Script: null, Busy: null, Self.Removed: false, Dead: false }) return;
        c.Face(c.Yaw);
        c.Keep(CharacterLogic.Idle);
    }

    void Go()
    {
        Think(Tick, Go, "follow");
        if (World.Watchers.Count == 0) return;
        foreach (var c in Actors(World, Self).Select(e => e.Logic).OfType<CharacterLogic>().Where(c => !c.Dead).ToList())
        {
            // A script or a scene has them: that comes first.
            if (c.Script is not null || c.Busy is not null) { coming.Remove(c); continue; }
            var at = c.Position;
            var goal = Key("goal") is { Length: > 0 } g && g[0] != '!' && World.Find(g, null, Self).FirstOrDefault() is { } other && other.ClassName != "player" ? other.Logic is CharacterLogic whom ? whom.Position : World.Options.Place?.Invoke(other) ?? other.Vector("origin")
                : World.Watchers.MinBy(w => Vector3.Distance(w.Feet, at)).Feet;
            var away = Vector3.Distance(goal, at);
            var (near, far) = Range;
            var comes = coming.GetValueOrDefault(c);
            if (comes ? away <= near : away <= far) { if (comes) Halt(c); coming[c] = false; continue; }
            if (comes && c.Walking && Vector3.Distance(goal, bound) < TargetMoved) continue;
            if (World.Options.Reaches?.Invoke(at, goal) == false) continue; // on a ledge or behind a door: they wait
            (coming[c], bound) = (true, goal);
            var run = away > near + WalkWithin && c.Info(CharacterLogic.Run) is not null;
            c.GoTo(goal, run ? CharacterLogic.Run : CharacterLogic.Walk, run, () => c.Keep(CharacterLogic.Idle));
        }
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "activate": Start(); return true;
            case "deactivate": Stop(); return true;
            case "updateactors" or "outsidetransition": return true;
        }
        return false;
    }

    public override IReadOnlyDictionary<string, string> State => new Dictionary<string, string> { ["active"] = active.ToString() };
}

/// <summary>
/// env_headcrabcanister (env_headcrabcanister.cpp, its shared half for the flight): comes out of the sky, or in an arc from 'LaunchPositionName', hits the ground with a bang and opens. No
/// headcrabs come out, and it has no trail of smoke.
/// </summary>
public sealed class CanisterLogic : EntityLogic, IPlacedLogic, IAnimatedLogic, ISoundLogic
{
    /// <summary>The one that has landed; it is used in the air too.</summary>
    public const string Model = "models/props_combine/headcrabcannister01b.mdl", Blast = "env_explosion 50 0";
    const int NoImpactSound = 1, NoLaunchSound = 2, Impacted = 0x1000, WaitToOpen = 0x4000, NoShake = 0x20000, RemoveOnImpact = 0x40000, NoEffects = 0x80000;
    const float Turning = 360; // degrees a second, about its own axis

    double launched = -1;
    Vector3 from, way;
    float rise, pull, horizontal;
    bool arc, landed, opened;

    public string? Sequence { get; private set; }
    public int Plays { get; private set; }
    public float PlaybackRate => 1;
    IEnumerable<string?> ISoundLogic.Sounds => ["HeadcrabCanister.LaunchSound", "HeadcrabCanister.IncomingSound", "HeadcrabCanister.Explosion", "HeadcrabCanister.AfterLanding", "HeadcrabCanister.Open"];

    Vector3 Place => Self.Vector("origin");
    float FlightTime => MathF.Max(Float("FlightTime", 5), 0.1f);
    float Gone => (float)Math.Clamp(Now - launched, 0, FlightTime);
    public bool Visible => landed || launched >= 0;
    public bool Moved => launched >= 0 && !landed;
    public Vector3 Position => !Moved ? Place : arc ? from + way * (horizontal * Gone) + new Vector3(0, 0, rise * Gone + 0.5f * pull * Gone * Gone) : Vector3.Lerp(from, Place, Gone / FlightTime);
    public Vector3 Angles
    {
        get
        {
            var still = Self.Vector("angles");
            if (!Moved) return still;
            // Its nose, the model's -x, goes ahead.
            if (arc) still = new(MathF.Atan2(rise + pull * Gone, horizontal) * 180 / MathF.PI, MathF.Atan2(-way.Y, -way.X) * 180 / MathF.PI, 0);
            return still with { Z = still.Z + Gone * Turning };
        }
    }

    protected override void Spawn() => landed = Flag(Impacted);

    void Launch()
    {
        if (launched >= 0 || landed) return;
        launched = Now;
        var nose = -Forward(Self.Vector("angles"));
        var start = Key("LaunchPositionName") is { Length: > 0 } name ? World.Find(name) : null;
        if (arc = start is not null)
        {
            from = start!.Vector("origin");
            var flat = (Place - from) with { Z = 0 };
            way = flat.LengthSquared() > 1 ? Vector3.Normalize(flat) : Vector3.UnitX;
            horizontal = MathF.Max(flat.Length() / FlightTime, 1);
            var final = nose.Z * horizontal;
            rise = (2 * (Place.Z - from.Z) - final * FlightTime) / FlightTime;
            pull = (final - rise) / FlightTime;
        }
        else from = Place - nose * (FlightTime * MathF.Max(Float("FlightSpeed", 3000), 100));
        if (!Flag(NoLaunchSound)) Play("launch", "HeadcrabCanister.LaunchSound", level: 0);
        Fire("OnLaunched", Self);
        Effect("launched");
        if (!Flag(NoImpactSound)) Think(Math.Max(0, FlightTime - 1), () => Play("incoming", "HeadcrabCanister.IncomingSound", level: 0), "incoming");
        Think(FlightTime, Land, "flight");
    }

    void Land()
    {
        landed = true;
        StopSound("incoming");
        Fire("OnImpacted", Self);
        if (!Flag(NoImpactSound)) Play("impact", "HeadcrabCanister.Explosion", level: 0);
        if (!Flag(NoShake)) World.Screen.Enqueue(new ShakeRequest(Self, ShakeCommand.Start, ShakeRequest.Strongest, 150, 1, 1024, true, false));
        if (!Flag(NoEffects)) World.Particles.Enqueue(new(Self, Blast, true));
        Effect("landed");
        if (Flag(RemoveOnImpact)) { Self.Set("solid", "0"); Think(0.3, Remove, "gone"); return; }
        Play("after", "HeadcrabCanister.AfterLanding");
        if (!Flag(WaitToOpen)) Think(3, Open, "open");
    }

    void Open()
    {
        if (opened || !landed) return;
        opened = true;
        Play("open", "HeadcrabCanister.Open");
        (Sequence, Plays) = ("open", Plays + 1);
        Think(World.Options.SequenceDuration?.Invoke(Model, "open") ?? 1, () => Fire("OnOpened", Self), "opened");
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "firecanister": Launch(); return true;
            case "opencanister": Open(); return true;
            case "spawnheadcrabs" or "stopsmoke": return true;
        }
        return false;
    }
}

/// <summary>env_entity_dissolver: things and people fall to dust. Here they are gone after a moment, without the glow.</summary>
public sealed class DissolverLogic : EntityLogic
{
    protected override bool Input(string input, InputData d)
    {
        if (!input.Equals("Dissolve", StringComparison.OrdinalIgnoreCase)) return false;
        var name = d.Value.Text is { Length: > 0 } given ? given : Key("target");
        if (name is not { Length: > 0 }) return true;
        foreach (var e in World.Find(name, d.Activator, d.Caller).Where(e => e.ClassName != "player").ToList())
        {
            Effect("dissolves", e.ToString());
            World.Schedule(e, 1, "dissolve", () => World.Remove(e));
        }
        return true;
    }
}

/// <summary>
/// phys_convert (physobj.cpp): makes something of the map fall down. The converter has put a loose copy of each thing on the map (<see cref="SourceEntities.Converted"/>), which is taken away at
/// the start and takes its place.
/// </summary>
public sealed class ConvertLogic : EntityLogic
{
    readonly Dictionary<SimEntity, SourceEntities.Entity> copies = [];

    protected override void Activate()
    {
        foreach (var e in World.Entities.ToList())
            if (e.Source is { } s && s.Index >= 0 && World.Find(SourceEntities.Converted.Name(Self.Source?.Index ?? -1, s.Index)) is { Source: { } copy } there)
            {
                copies[e] = copy;
                World.Remove(there);
            }
    }

    protected override bool Input(string input, InputData d)
    {
        if (!input.Equals("ConvertTarget", StringComparison.OrdinalIgnoreCase)) return false;
        Fire("OnConvert", d.Activator);
        foreach (var (e, copy) in copies.Where(c => !c.Key.Removed).ToList())
        {
            static string Text(Vector3 v) => FormattableString.Invariant($"{v.X:0.###} {v.Y:0.###} {v.Z:0.###}");
            var (at, turned) = (World.Options.Place?.Invoke(e) ?? e.Vector("origin"), World.Options.Facing?.Invoke(e) ?? e.Vector("angles"));
            World.Create([.. copy.KeyValues.Where(k => k.Key.ToLowerInvariant() is not ("origin" or "angles" or "targetname")), new("targetname", e.Name ?? ""), new("origin", Text(at)), new("angles", Text(turned))], copy);
            Effect("loose", e.ToString());
            World.Remove(e);
        }
        return true;
    }
}

/// <summary>logic_playerproxy: here a player's health is only a number the map has set; nothing takes any away.</summary>
public sealed class PlayerProxyLogic : EntityLogic
{
    int health = 100;

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "requestplayerhealth": Fire("PlayerHealth", World.Player, World.Player, IoValue.Integer(health)); return true;
            case "setplayerhealth": health = d.Value.AsInt; return true;
            case "setflashlightslowdrain" or "setflashlightnormaldrain" or "lowercrosshair" or "suppresscrosshair" or "disablecappedphysicsdamage" or "enablecappedphysicsdamage" or "setlocatortargetentity" or "requestammostate": return true;
        }
        return false;
    }
}

/// <summary>item_item_crate: a loose box like any other. What is in it isn't given out.</summary>
sealed class CrateHandler : EntityHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = [new("Break", "void"), new("EnableMotion", "void"), new("DisableMotion", "void"), new("Wake", "void"), new("Sleep", "void"), new("Kill", "void")];
    public override IReadOnlyList<IoPort> Outputs { get; } = [new("OnBreak", "void"), new("OnPhysGunPickup", "void"), new("OnPhysGunDrop", "void"), new("OnPlayerUse", "void")];
    public override EntityLogic CreateLogic(SimEntity entity) => new PhysicsPropLogic();
}
