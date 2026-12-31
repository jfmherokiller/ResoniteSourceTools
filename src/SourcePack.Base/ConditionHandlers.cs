using System.Numerics;
using SourcePacks;
using SourcePacks.Logic;

namespace SourcePack.Base;

/// <summary>
/// ai_script_conditions (ai_scriptconditions.cpp): waits until a player, someone of the map ("Actor") and a "target" are as the map wants them: how near, who looks at whom and whether a wall is
/// between them. With several players one of them has to meet all of it. Nobody here is alert or fights, so whoever isn't held by a script is idle.
/// </summary>
public sealed class ScriptConditionsLogic : EntityLogic
{
    sealed class Watch { public SimEntity? Actor; public double? Since; public double Until = double.PositiveInfinity; }

    const int No = 0, Yes = 1, Any = 2;
    const double Every = 0.25;
    readonly List<Watch> watches = [];

    public bool Enabled { get; private set; }

    int Three(string key) => Int(key, Any);

    protected override void Activate() { if (!Bool("StartDisabled")) Enable(); }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "enable": Enable(); return true;
            case "disable": Disable(); return true;
        }
        return false;
    }

    void Enable()
    {
        var actors = Key("Actor") is { Length: > 0 } name ? World.Find(name, null, Self) : null;
        if (actors is { Count: 0 } && watches.Count == 0) { Fire("NoValidActors", Self); Disable(); return; }
        float shortest = Float("MinTimeout"), longest = Float("MaxTimeout");
        foreach (var actor in actors ?? [null!])
            if (!watches.Any(w => w.Actor == actor))
                watches.Add(new() { Actor = actor, Until = shortest > 0 ? Now + (longest > shortest ? shortest + (longest - shortest) * World.Random.NextDouble() : shortest) : double.PositiveInfinity });
        Enabled = true;
        Think(Every, Look);
    }

    void Disable() { Enabled = false; CancelThink(); }

    void Look()
    {
        var target = Key("target") is { Length: > 0 } name ? World.Find(name, null, Self).FirstOrDefault() : null;
        var done = 0;
        foreach (var w in watches.ToList())
        {
            if (w.Actor is { Removed: true })
            {
                if (watches.Count == 1) Fire("NoValidActors", Self);
                watches.Remove(w);
                continue;
            }
            if (Now >= w.Until) { done++; Fire("OnConditionsTimeout", Self); continue; }
            if (!Met(w.Actor, target)) { w.Since = null; continue; }
            w.Since ??= Now;
            if (Now - w.Since < Float("RequiredTime")) continue;
            done++;
            Effect("conditions.met", w.Actor?.ToString());
            Fire("OnConditionsSatisfied", Self);
        }
        // Until everyone has had their turn, those who are done go on being told, as in the engine.
        if (done == watches.Count) { Disable(); watches.Clear(); return; }
        if (Enabled) Think(Every, Look);
    }

    static Vector3 Eyes(Vector3 at, SimEntity e) => e.Logic is ICharacterLogic ? at + new Vector3(0, 0, 64) : at;
    Vector3 Place(SimEntity e) => World.Options.Place?.Invoke(e) ?? (e.Logic is ICharacterLogic c ? c.Position : e.Vector("origin"));
    bool Clear(Vector3 a, Vector3 b) => World.Options.Clear?.Invoke(a, b) ?? true;

    bool Met(SimEntity? actor, SimEntity? target)
    {
        if (actor?.Logic is ICharacterLogic someone)
        {
            // NPC_STATE_IDLE = 1, alert 2, combat 3.
            if (someone.Scripted ? Three("ScriptStatus") < Yes : Int("MinimumState", 1) > 1) return false;
        }
        if (Three("PlayerBlockingActor") == Yes) return false; // the engine never says so either
        if (Three("ActorInVehicle") == Yes && actor is not null || Three("PlayerInVehicle") == Yes) return false;
        Vector3 a = actor is null ? default : Place(actor), t = target is null ? default : Place(target);
        if (actor is not null && target is not null)
        {
            if (!Near(Float("ActorTargetProximity"), a, t)) return false;
            if (Three("ActorSeeTarget") is var sees and not Any && sees == Yes != Sees(actor, a, Eyes(t, target))) return false;
        }
        return World.Watchers.Any(p =>
        {
            foreach (var (thing, at, who) in new[] { (actor, a, "PlayerActor"), (target, t, "PlayerTarget") })
            {
                if (thing is null) continue;
                var eyes = Eyes(at, thing);
                if (!Near(Float(who + "Proximity"), p.Feet, at) || !Watches(p.Eyes, p.Look, eyes, Float(who + "FOV", 360), Bool(who + "FOVTrueCone"))) return false;
                if (Three(who + "LOS") is var line and not Any && line == Yes != Clear(p.Eyes, eyes)) return false;
            }
            return actor is null || Three("ActorSeePlayer") is var seen && (seen == Any || seen == Yes == Sees(actor, a, p.Eyes));
        });
    }

    /// <summary>CAI_ProxTester: closer than this; below 0 = farther away than that; 0 = wherever.</summary>
    static bool Near(float distance, Vector3 a, Vector3 b) => distance == 0 || distance > 0 == Vector3.DistanceSquared(a, b) < distance * distance;

    /// <summary>IsInFOV. The angle is the whole cone; below 0 = they mustn't look there.</summary>
    static bool Watches(Vector3 eyes, Vector3 look, Vector3 at, float fov, bool cone)
    {
        if (fov >= 360 || look.LengthSquared() < 1e-6f) return fov >= 0;
        var way = at - eyes;
        if (!cone) way.Z = look.Z = 0;
        // Straight up or down there is no direction on the map, and right in front of the eyes everything is in sight.
        var inside = way.LengthSquared() < 1 || look.LengthSquared() < 1e-6f || Vector3.Dot(Vector3.Normalize(way), Vector3.Normalize(look)) >= MathF.Cos(fov / 2 * MathF.PI / 180);
        return fov < 0 ? !inside : inside;
    }

    /// <summary>FInViewCone and FVisible: most people see 60 degrees to either side.</summary>
    bool Sees(SimEntity actor, Vector3 at, Vector3 what)
    {
        var eyes = Eyes(at, actor);
        var way = what - eyes;
        way.Z = 0;
        var facing = actor.Logic is ICharacterLogic c ? c.Yaw : actor.Vector("angles").Y;
        return (way.LengthSquared() < 1 || Vector3.Dot(Vector3.Normalize(way), Forward(new(0, facing, 0))) > 0.5f) && Clear(eyes, what);
    }

    public override IReadOnlyDictionary<string, string> State => new Dictionary<string, string> { ["enabled"] = Enabled.ToString() };
}

sealed class ScriptConditionsHandler : EntityHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } = [new("Enable", "void"), new("Disable", "void")];
    public override IReadOnlyList<IoPort> Outputs { get; } = [new("OnConditionsSatisfied", "void"), new("OnConditionsTimeout", "void"), new("NoValidActors", "void")];
    public override EntityLogic CreateLogic(SimEntity entity) => new ScriptConditionsLogic();
}
