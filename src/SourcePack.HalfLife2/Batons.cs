using System.Numerics;
using SourceEntities;
using SourcePack.Base;
using SourcePacks.Logic;

namespace SourcePack.HalfLife2;

/// <summary>CAI_Relationship: who hates whom. Only batons mind it here.</summary>
public sealed class RelationshipLogic : EntityLogic
{
    const int Hate = 1;
    public bool Hates => Int("disposition") == Hate;
    public int Rank => Int("rank");
    static bool Is(string? name, SimEntity who) => name is { Length: > 0 } && (who.Name is { } n && EntityTarget.NamesMatch(name, n) || name.Equals(who.ClassName, StringComparison.OrdinalIgnoreCase));
    public bool Between(SimEntity who, SimEntity other) => Is(Key("subject"), who) && Is(Key("target"), other);
    public bool Active { get; private set; }
    protected override void Spawn() => Active = Bool("StartActive");

    /// <summary>It is about that one and players.</summary>
    public bool Concerns(SimEntity who) => Int("disposition") == Hate && Key("target") is { } t && (t.Equals("!player", StringComparison.OrdinalIgnoreCase) || t.Equals("player", StringComparison.OrdinalIgnoreCase))
        && Key("subject") is { Length: > 0 } s && (who.Name is { } n && EntityTarget.NamesMatch(s, n) || s.Equals(who.ClassName, StringComparison.OrdinalIgnoreCase));

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "applyrelationship": Active = true; return true;
            case "revertrelationship" or "reverttodefaultrelationship": Active = false; return true;
        }
        return false;
    }

    public override IReadOnlyDictionary<string, string> State => new Dictionary<string, string> { ["active"] = Active.ToString() };
}

/// <summary>
/// Metrocops who hit players with their batons (npc_metropolice.cpp, weapon_stunstick.cpp), but only those of whom the map waits to hear about it ("OnStunnedPlayer"): in d1_trainstation_04
/// two hits knock the player out, and that is how Alyx comes in. Anywhere else they leave people alone, who have no health here and nothing to fight back with.
/// </summary>
public sealed partial class CharacterLogic
{
    const string Swing = "ACT_MELEE_ATTACK1", Angry = "ACT_IDLE_ANGRY_MELEE", HitSound = "Weapon_StunStick.Melee_Hit", MissSound = "Weapon_StunStick.Melee_Miss";
    /// <summary>MeleeAttack1Conditions, and how far the swing of the stick itself reaches.</summary>
    const float InReach = 70, Hits = 90, Notices = 1500, Level = 72;
    const double Beat = 0.2, UsualSwing = 0.9;

    /// <summary>What one of them does besides what every person does; none = this one never hits.</summary>
    public static IEnumerable<string> Fights(SimEntity who) => HasBaton(who) ? [Run, Swing, Angry] : [];
    static bool HasBaton(SimEntity who) => who.ClassName.Equals("npc_metropolice", StringComparison.OrdinalIgnoreCase) && who.Get("additionalequipment")?.Contains("stunstick", StringComparison.OrdinalIgnoreCase) == true
        && who.Connections.Any(c => c.Output.Equals("OnStunnedPlayer", StringComparison.OrdinalIgnoreCase));

    bool roused;
    Vector3 chased;
    double swings;
    SimEntity? post;

    /// <summary>A relationship the map made decides; then that of their squad; then what metrocops think of everybody who isn't just passing through.</summary>
    bool HatesPlayers()
    {
        var all = World.Entities.Where(e => !e.Removed).Select(e => e.Logic).OfType<RelationshipLogic>().ToList();
        if (all.Where(r => r.Concerns(Self)).ToList() is { Count: > 0 } mine) return mine.Any(r => r.Active);
        if (Key("squadname") is not { Length: > 0 } squad) return true;
        var theirs = World.Entities.Where(e => !e.Removed && squad.Equals(e.Get("squadname"), StringComparison.OrdinalIgnoreCase)).SelectMany(e => all.Where(r => r.Concerns(e))).ToList();
        return theirs.Count == 0 || theirs.Any(r => r.Active);
    }

    void StartFighting() { if (HasBaton(Self)) Think(Beat, Fight, "fight"); }

    void Fight()
    {
        Think(Beat, Fight, "fight");
        if (!Visible || Script is not null || Busy is not null || Scene is not null || Now < swings) return;
        var here = Position;
        var (who, feet, eyes, _) = World.Watchers.Where(w => MathF.Abs(w.Feet.Z - here.Z) < 300).OrderBy(w => Vector3.Distance(w.Feet, here)).FirstOrDefault();
        if (who is null || Vector3.Distance(feet, here) > Notices || !HatesPlayers()) { if (roused) { roused = false; Halt(); } return; }
        // Somebody they have seen once they also follow around a corner, as long as no door is in the way.
        var open = NoDoor(here + new Vector3(0, 0, 60), eyes);
        if (!open || !roused && World.Options.Clear?.Invoke(here + new Vector3(0, 0, 60), eyes) == false) { if (roused && !open) Halt(); return; }
        if (!roused) Effect("fights", who.ToString());
        roused = true;
        Vector2 off = new(feet.X - here.X, feet.Y - here.Y);
        if (off.Length() <= InReach && MathF.Abs(feet.Z - here.Z) < Level) { Strike(who); return; }
        // ai_goal_police: one who keeps a post only goes as far from it as it says.
        if (post is { Removed: false } && Vector3.Distance(feet, post.Vector("origin")) > MathF.Max(post.Float("policeradius"), 64) + InReach)
        {
            if (Walking || Vector3.Distance(here, post.Vector("origin")) < 24) return;
            GoTo(post.Vector("origin"), Run, true, Halt);
            return;
        }
        if (Walking && Vector3.Distance(feet, chased) < 24) return;
        // Not quite into them.
        var goal = feet - new Vector3(off / MathF.Max(off.Length(), 1) * 40, 0);
        if (!Reaches(goal)) { Halt(); return; }
        chased = feet;
        GoTo(goal, Run, true, Halt);
    }

    void Halt()
    {
        if (Walking) Place(Position, Yaw);
        Keep(Info(Angry) is null ? Idle : Angry);
    }

    void Strike(SimEntity who)
    {
        Halt();
        var at = World.Watchers.First(w => ReferenceEquals(w.Who, who)).Feet - Position;
        Face(MathF.Atan2(at.Y, at.X) * 180 / MathF.PI);
        var seconds = Info(Swing) is { Seconds: > 0 and var s } ? s : UsualSwing;
        Over(Swing, seconds);
        swings = Now + seconds + 0.3 + 0.5 * World.Random.NextDouble();
        Think(seconds * 0.4, () =>
        {
            var struck = World.Watchers.FirstOrDefault(w => ReferenceEquals(w.Who, who));
            if (!HatesPlayers()) return; // knocked out by another one meanwhile
            if (Script is not null || struck.Who is null || Vector3.Distance(struck.Feet, Position) > Hits) { Play("baton", MissSound); return; }
            Play("baton", HitSound);
            // ViewPunch(-16, -48 to -24, 2), and red for a moment.
            World.Screen.Enqueue(new ShakeRequest(Self, ShakeCommand.Start, 12, 4, 0.5f, Hits * 2, true, false));
            World.Screen.Enqueue(new FadeRequest(ReferenceEquals(who, World.Player) ? null : who, new(0.5f, 0, 0), 0.5f, true, false, 0.5f, 0.1f));
            Effect("hits", who.ToString());
            Fire("OnStunnedPlayer", Self);
        }, "strike");
    }

    /// <summary>Whether a closed door with a model hangs between two places; walls are the host's to know.</summary>
    bool NoDoor(Vector3 a, Vector3 b)
    {
        const float Wide = 50, High = 60;
        foreach (var e in World.Entities)
        {
            if (e.Removed || e.Logic is not PropDoorLogic { DoorStateName: "Closed" }) continue;
            // They hang at their origin and reach to their left.
            var hinge = e.Vector("origin");
            var (sin, cos) = MathF.SinCos(e.Vector("angles").Y * MathF.PI / 180);
            Vector2 p = new(a.X, a.Y), d = new(b.X - a.X, b.Y - a.Y), q = new(hinge.X, hinge.Y), leaf = new Vector2(-sin, cos) * Wide;
            var cross = d.X * leaf.Y - d.Y * leaf.X;
            if (MathF.Abs(cross) < 1e-3f) continue;
            float along = ((q.X - p.X) * leaf.Y - (q.Y - p.Y) * leaf.X) / cross, across = ((q.X - p.X) * d.Y - (q.Y - p.Y) * d.X) / cross;
            if (along is > 0 and < 1 && across is > -0.1f and < 1.1f && MathF.Abs(a.Z + (b.Z - a.Z) * along - hinge.Z) < High) return false;
        }
        return true;
    }

    bool FightingInput(string input, InputData d)
    {
        if (MortalInput(input, d)) return true;
        if (input.Equals("StartScripting", StringComparison.OrdinalIgnoreCase) || input.Equals("StopScripting", StringComparison.OrdinalIgnoreCase)) return true; // whether they mind what happens around them
        if (!input.Equals("SetPoliceGoal", StringComparison.OrdinalIgnoreCase)) return false;
        post = d.Value.Text is { Length: > 0 } name ? World.Find(name, d.Activator, d.Caller).FirstOrDefault() : null;
        return true;
    }
}
