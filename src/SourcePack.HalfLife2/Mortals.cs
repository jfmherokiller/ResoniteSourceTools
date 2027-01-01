using System.Globalization;
using System.Numerics;
using SourceEntities;
using SourcePack.Base;
using SourcePacks.Logic;

namespace SourcePack.HalfLife2;

/// <summary>
/// People who die because the map says so (d1_canals_01a's man at the grate). Nobody has health to begin with; only the input SetHealth gives them some, and who has hardly any left is shot by
/// those who hate them. Players are never shot at.
/// </summary>
public sealed partial class CharacterLogic
{
    /// <summary>GltfExporter makes this clip from the model's own jointed body.</summary>
    public const string Collapse = "source collapse";
    const string Shooting = "ACT_RANGE_ATTACK_PISTOL", Shot = "Weapon_Pistol.NPC_Single";
    /// <summary>One bullet's worth.</summary>
    const int Frail = 10;
    /// <summary>How far they shoot at whom the map has set them on, and at citizens of their own accord: those elsewhere have their own business.</summary>
    const float Range = 2000, OfTheirOwn = 700;
    const double Aims = 0.5, Lies = 30;

    int? health;
    string? filter;
    public bool Dead { get; private set; }

    /// <summary>What dying and shooting on a map takes; the host looks these up.</summary>
    public static IEnumerable<string> Shoots(SimEntity who) => HasPistol(who) ? [Run, Shooting] : [];
    static bool HasPistol(SimEntity who) => who.ClassName.Equals("npc_metropolice", StringComparison.OrdinalIgnoreCase) && who.Get("additionalequipment")?.Contains("pistol", StringComparison.OrdinalIgnoreCase) == true;

    /// <summary>CAI_BaseNPC::InputSetHealth: less than before is damage by their own hand, which their damage filter may refuse.</summary>
    void SetHealth(int to)
    {
        if (Dead) return;
        if (to < (health ?? int.MaxValue) && Refuses(Self)) return;
        health = to;
        if (to <= 0) Die(Self);
    }

    bool Refuses(SimEntity by) => (filter ?? Key("damagefilter")) is { Length: > 0 } name && World.Find(name)?.Logic is FilterLogic f && !f.Passes(by);

    void Die(SimEntity by, bool dies = true)
    {
        if (Dead) return;
        Script = null;
        Leaving?.Invoke();
        Unbusy();
        LeaveScene();
        Place(Position, Yaw);
        Dead = true;
        foreach (var what in new[] { "fight", "path", "aim", "strike" }) CancelThink(what);
        Effect("dies", by.ToString());
        if (dies) Fire("OnDeath", by);
        if (Info(Collapse) is null) { World.Remove(Self); return; }
        Play(Collapse);
        Think(Lies, () => World.Remove(Self), "gone");
    }

    void StartAiming() { if (HasPistol(Self)) Think(Aims, Aim, "aim"); }

    void Aim()
    {
        Think(Aims, Aim, "aim");
        if (!Visible || Walking || Busy is not null || Scene is not null || Target() is not { } target) return;
        var at = PlaceOf(target) - Position;
        Face(MathF.Atan2(at.Y, at.X) * 180 / MathF.PI);
        Over(Shooting, Info(Shooting) is { Seconds: > 0 and var s } ? Math.Min(s, Aims) : 0);
        Play("gun", Shot);
        Effect("shoots", target.ToString());
        // A bullseye is where the map wants the bullets; who stands there gets them.
        var hit = target.Logic is CharacterLogic c ? c : World.Entities.Where(e => !e.Removed && e.Logic is CharacterLogic && !ReferenceEquals(e, Self)).Select(e => (CharacterLogic)e.Logic!)
            .Where(p => !p.Dead && p.health is <= Frail && Vector3.Distance(p.Position with { Z = 0 }, PlaceOf(target) with { Z = 0 }) < 64).FirstOrDefault();
        if (hit is not null && !hit.Refuses(Self)) hit.Die(Self);
        else if (target.Logic is BullseyeLogic b) b.Hit(Self);
    }

    static Vector3 PlaceOf(SimEntity e) => e.Logic is CharacterLogic c ? c.Position : e.Vector("origin");

    /// <summary>Only what they hate, can see, and the map has made ready to die: anyone else would be shot at for ever.</summary>
    SimEntity? Target()
    {
        var eyes = Position + new Vector3(0, 0, 60);
        return World.Entities.Where(e => !e.Removed && !ReferenceEquals(e, Self) && (e.Logic is CharacterLogic { Dead: false, health: <= Frail } || e.Logic is BullseyeLogic && Victim(e)))
            .Where(e => Vector3.Distance(PlaceOf(e), Position) < Range && Hates(e) && World.Options.Clear?.Invoke(eyes, PlaceOf(e) + new Vector3(0, 0, e.Logic is CharacterLogic ? 48 : 0)) != false)
            .OrderBy(e => Vector3.Distance(PlaceOf(e), Position)).FirstOrDefault();
    }

    bool Victim(SimEntity bullseye) => World.Entities.Any(e => !e.Removed && e.Logic is CharacterLogic { Dead: false, health: <= Frail } c && Vector3.Distance(c.Position with { Z = 0 }, PlaceOf(bullseye) with { Z = 0 }) < 64);

    /// <summary>The relationship that ranks highest; without one, metrocops hate citizens and nobody else here.</summary>
    bool Hates(SimEntity other) => World.Entities.Where(e => !e.Removed).Select(e => e.Logic).OfType<RelationshipLogic>().Where(r => r.Active && r.Between(Self, other)).MaxBy(r => r.Rank) is { } r ? r.Hates
        : other.ClassName.Equals("npc_citizen", StringComparison.OrdinalIgnoreCase) && Vector3.Distance(PlaceOf(other), Position) < OfTheirOwn;

    bool MortalInput(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "sethealth": SetHealth(d.Value.AsInt); return true;
            case "setdamagefilter": filter = d.Value.Text ?? ""; return true;
        }
        return Dead; // nothing else reaches them
    }
}

/// <summary>npc_bullseye: something to shoot at that nobody sees.</summary>
public sealed class BullseyeLogic : EntityLogic
{
    string? filter;
    int health;
    protected override void Spawn() => health = Math.Max(1, Int("health", 35));

    internal void Hit(SimEntity by) => Harm(health - 5, by);

    void Harm(int to, SimEntity by)
    {
        if (to < health && (filter ?? Key("damagefilter")) is { Length: > 0 } name && World.Find(name)?.Logic is FilterLogic f && !f.Passes(by)) return;
        var less = to < health;
        health = to;
        if (!less) return;
        Fire("OnDamaged", by);
        if (health > 0) return;
        Fire("OnDeath", by);
        Remove();
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "sethealth": Harm(d.Value.AsInt, Self); return true;
            case "setdamagefilter": filter = d.Value.Text ?? ""; return true;
        }
        return false;
    }
}

/// <summary>
/// ai_goal_assault with its assault_rallypoint and assault_assaultpoint (ai_behavior_assault.cpp): people run to a rally point, wait there for their cue, and go on from one assault point to the next.
/// Without enemies to hold them up, a point is clear 'assaulttimeout' seconds after they get there, or at once (flag 1), or never.
/// </summary>
public sealed class AssaultLogic : EntityLogic
{
    const int ByInput = 1, DontWait = 3, ClearAtOnce = 1;
    const double Looks = 0.5;
    bool active, called;
    readonly HashSet<SimEntity> sent = [];
    readonly Dictionary<SimEntity, SimEntity> waiting = [];
    readonly Dictionary<SimEntity, SimEntity> taken = []; // rally point → who

    /// <summary>What everyone it may send needs to be able to do.</summary>
    public static IEnumerable<string> Sequences => [CharacterLogic.Run];

    protected override void Activate() { if (Bool("StartActive")) Begin(); }

    void Begin() { active = true; Think(0.1, Gather, "gather"); }

    /// <summary>Those who are made later join in when they are there.</summary>
    void Gather()
    {
        if (!active) return;
        Think(Looks, Gather, "gather");
        if (Key("actor") is not { Length: > 0 } name) return;
        foreach (var e in CharacterLogic.Called(World, name, null, Self).ToList())
        {
            if (sent.Contains(e) || e.Logic is not CharacterLogic { Dead: false, Visible: true, Scripted: false, Walking: false } who) continue;
            foreach (var free in taken.Where(t => t.Value.Removed || t.Value.Logic is CharacterLogic { Dead: true }).Select(t => t.Key).ToList()) taken.Remove(free);
            var rallies = World.Find(Key("rallypoint") ?? "", null, Self).Where(r => r.ClassName.Equals("assault_rallypoint", StringComparison.OrdinalIgnoreCase)).ToList();
            if (rallies.Where(r => !taken.ContainsKey(r)).OrderByDescending(r => r.Int("priority", 1)).ThenBy(r => Vector3.Distance(r.Vector("origin"), who.Position)).FirstOrDefault() is not { } rally) continue;
            sent.Add(e);
            taken[rally] = e;
            Go(who, rally, () =>
            {
                World.FireOutput(rally, "OnArrival", IoValue.Void, e);
                if (Int("AssaultCue") == DontWait || called) Advance(who, rally); else waiting[e] = rally;
            });
        }
    }

    void Go(CharacterLogic who, SimEntity to, Action then)
    {
        who.Unbusy();
        var goal = to.Vector("origin");
        if (World.Options.Floor?.Invoke(goal, 128) is { } floor) goal.Z = floor;
        who.GoTo(goal, CharacterLogic.Run, true, () => { who.Place(who.Position, to.Vector("angles").Y); who.Keep(CharacterLogic.Idle); then(); });
    }

    void Advance(CharacterLogic who, SimEntity from, int steps = 0)
    {
        taken.Remove(from);
        var next = from.Get(steps == 0 ? "assaultpoint" : "nextassaultpoint");
        if (!active || who.Dead || who.Self.Removed || who.Scripted || steps > 20 || next is not { Length: > 0 } || World.Find(next, null, from).FirstOrDefault() is not { } point) return;
        Go(who, point, () =>
        {
            World.FireOutput(point, "OnArrival", IoValue.Void, who.Self);
            var atOnce = point.HasSpawnFlag(ClearAtOnce);
            if (!atOnce && point.Int("nevertimeout") != 0) return;
            World.Schedule(who.Self, atOnce ? 0.05 : Math.Max(0.05, point.Float("assaulttimeout", 3)), "assault", () =>
            {
                if (point.Removed || who.Dead) return;
                World.FireOutput(point, "OnAssaultClear", IoValue.Void, who.Self);
                Advance(who, point, steps + 1);
            });
        });
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "activate": if (!active) Begin(); return true;
            case "deactivate": active = false; CancelThink("gather"); waiting.Clear(); taken.Clear(); sent.Clear(); return true;
            case "beginassault":
                called = true;
                foreach (var (e, rally) in waiting.ToList()) { waiting.Remove(e); if (!e.Removed && e.Logic is CharacterLogic who) Advance(who, rally); }
                return true;
        }
        return false;
    }

    public override IReadOnlyDictionary<string, string> State => new Dictionary<string, string> { ["active"] = active.ToString(), ["sent"] = sent.Count.ToString(CultureInfo.InvariantCulture) };
}
