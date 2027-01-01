using System.Numerics;
using SourcePack.Base;
using SourcePacks;
using SourcePacks.Logic;

namespace SourcePack.HalfLife2;

/// <summary>CSpeaker (env_speaker.cpp): says something from a rule file now and then, when nobody else is talking. Announcements, and people who get impatient.</summary>
public sealed class SpeakerLogic : EntityLogic, ISoundLogic
{
    const int StartSilent = 1, Everywhere = 2;
    readonly Dictionary<string, SimEntity> scenes = new(StringComparer.OrdinalIgnoreCase);
    ResponseRules.Talker? talker;

    /// <summary>What never changes about it.</summary>
    Dictionary<string, string> Facts() => new(StringComparer.OrdinalIgnoreCase) { ["concept"] = Key("concept") ?? "", ["map"] = World.Options.MapName, ["classname"] = Self.ClassName, ["name"] = Self.Name ?? "" };
    ResponseRules? Rules => Key("rulescript") is { Length: > 0 } file ? World.Options.Rules?.Invoke(file) : null;

    public IEnumerable<ResponseRules.Line> Lines => Rules?.For(Facts()).Groups.Values.SelectMany(g => g.Lines) ?? [];
    public IEnumerable<string?> Sounds => Lines.Where(l => l.Kind == "speak").Select(l => l.What);

    protected override void Activate()
    {
        if (!Flag(StartSilent)) Think(5 + 10 * World.Random.NextDouble(), Speak, "speaker");
    }

    void Speak()
    {
        // The talking semaphores: after whoever is talking, with a pause.
        if (World.Entities.Any(e => e is { Removed: false, Logic: ISceneLogic { Talking: true } })) { Think(0.3 + 0.7 * World.Random.NextDouble(), Speak, "speaker"); return; }
        float least = Math.Max(0, Float("delaymin", 15)), most = Math.Max(least, Float("delaymax", 135));
        Think(Math.Max(1, least + (most - least) * World.Random.NextDouble()), Speak, "speaker");
        if (Rules is not { } rules) { Effect("warning", $"no rules '{Key("rulescript")}'"); CancelThink("speaker"); return; }
        if ((talker ??= new(rules, World.Random)).Next(Facts()) is not { } line) { Effect("speaker.silent", Key("concept")); return; }
        Effect("speaker", $"{line.Kind} {line.What}");
        switch (line.Kind)
        {
            // One loudspeaker of the building stands for all of them: its sounds have the level of ordinary talk, which would only reach the next room.
            case "speak": World.Sounds.Enqueue(new(Self, "voice", SoundAction.Play, line.What) { Everywhere = Flag(Everywhere) || (Key("concept") ?? "").StartsWith("announcement", StringComparison.OrdinalIgnoreCase) }); break;
            case "scene":
                if (!scenes.TryGetValue(line.What, out var scene) || scene.Removed) scenes[line.What] = scene = World.Create([new("classname", "logic_choreographed_scene"), new("targetname", $"speaker_scene_{Self.Name}_{scenes.Count}"), new("SceneFile", line.What)]);
                World.AddEvent(scene, "Start", IoValue.Void, 0, Self, Self);
                break;
        }
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "turnon": Think(0.1, Speak, "speaker"); break;
            case "turnoff": CancelThink("speaker"); break;
            case "toggle": if (NextThink("speaker") is null) Think(0.1, Speak, "speaker"); else CancelThink("speaker"); break;
            default: return false;
        }
        return true;
    }

    public override IReadOnlyDictionary<string, string> State => new Dictionary<string, string> { ["on"] = (NextThink("speaker") is not null).ToString() };
}

/// <summary>CMovementSpeedMod (player.cpp). Taking away weapons and keys means nothing here.</summary>
public sealed class SpeedModLogic : EntityLogic
{
    protected override bool Input(string input, InputData d)
    {
        if (!input.Equals("ModifySpeed", StringComparison.OrdinalIgnoreCase)) return false;
        World.Screen.Enqueue(new SpeedRequest(d.Activator is { ClassName: "player" } who && !ReferenceEquals(who, World.Player) ? who : null, Math.Clamp(d.Value.AsFloat, 0, 10)));
        Effect("speed", d.Value.ToString());
        return true;
    }
}

/// <summary>CAI_AllyManager: notices when nobody is left who goes along with the player, and asks the map for more.</summary>
public sealed class AllyManagerLogic : EntityLogic
{
    const int MostAllies = 10, NotCommandable = 1 << 20, Medic = 1 << 17;
    const float Near = 1500; // the engine takes whoever is in sight, or nearly
    int allies, medics, mostAllies, mostMedics;

    protected override void Spawn() => (mostAllies, mostMedics) = (Int("maxallies", 5), Int("maxmedics", 1));
    protected override void Activate() => Think(1, Watch, "count");

    (int All, int Medics) Count()
    {
        int all = 0, healing = 0;
        foreach (var e in World.Entities)
        {
            if (e.Removed || e.Logic is not CharacterLogic { Visible: true } c || e.ClassName.ToLowerInvariant() is not ("npc_citizen" or "npc_human_scientist" or "npc_human_scientist_female" or "npc_human_security")) continue;
            if (e.HasSpawnFlag(NotCommandable) || !World.Watchers.Any(w => Vector3.Distance(w.Feet, c.Position) < Near)) continue;
            all++;
            if (e.ClassName.Equals("npc_citizen", StringComparison.OrdinalIgnoreCase) && e.HasSpawnFlag(Medic)) healing++;
        }
        return (all, healing);
    }

    void Watch()
    {
        var (all, healing) = Count();
        if (all == 0 && allies > 0) Fire("OnZeroAllies", Self);
        if (healing == 0 && medics > 0) Fire("OnZeroMedicAllies", Self);
        (allies, medics) = (all, healing);
        Think(1, Watch, "count");
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "setmaxallies": mostAllies = (int)d.Value.AsFloat; return true;
            case "setmaxmedics": mostMedics = (int)d.Value.AsFloat; return true;
            case "replenish":
                var (all, healing) = Count();
                var wanted = mostAllies - all;
                var healers = mostMedics > 0 ? Math.Clamp(mostMedics - healing, 0, Math.Clamp(wanted, 0, MostAllies)) : 0;
                for (var i = 0; i < healers; i++, wanted--) Fire("SpawnMedicAlly", Self);
                for (var i = 0; i < Math.Min(wanted, MostAllies); i++) Fire($"SpawnAlly{i}", Self);
                return true;
        }
        return false;
    }
}

/// <summary>
/// CAI_LeadGoal with CAI_LeadBehavior (ai_behavior_lead.cpp): somebody walks ahead to a place, stands still when the player falls behind, fetches them if told to, and is done when both are
/// there. What they would say about it isn't said.
/// </summary>
public sealed class LeadLogic : EntityLogic
{
    const double Tick = 0.2, LostAfter = 10;
    const int NoSuccess = 1, UseFacing = 2;
    const float There = 64;
    bool active, arrived, success;
    double? behindSince;
    Vector3 mark; // where the one they fetched stood
    string doing = "";

    /// <summary>What whoever leads has to be able to do.</summary>
    public static IEnumerable<string> Sequences(Func<string, string?> key) => key("Run") == "1" ? [CharacterLogic.Walk, CharacterLogic.Run] : [CharacterLogic.Walk];

    protected override void Activate() { if (Bool("StartActive")) Start(); }

    void Start()
    {
        if (active) return;
        (active, arrived, success, behindSince, doing) = (true, false, false, null, "");
        Effect("lead", $"{Key("actor")} to {Key("goal")}");
        Think(0.1, Go, "lead");
    }

    void Stop()
    {
        active = false;
        CancelThink("lead");
        if (doing is "goal" or "fetch" && Leader is { Script: null, Busy: null } c) Halt(c, c.Yaw);
        doing = "";
    }

    CharacterLogic? Leader => Key("actor") is { Length: > 0 } name ? CharacterLogic.Called(World, name, null, Self).Select(e => e.Logic).OfType<CharacterLogic>().FirstOrDefault() : null;

    static void Halt(CharacterLogic c, float facing)
    {
        c.Face(facing);
        c.Keep(CharacterLogic.Idle);
    }

    void Go()
    {
        if (!active) return;
        Think(Tick, Go, "lead");
        if (Leader is not { } c || World.Watchers.Count == 0) return;
        // A script or a scene has them: that comes first.
        if (c.Script is not null || c.Busy is not null) { doing = ""; return; }
        if (Key("goal") is not { Length: > 0 } g || World.Find(g, null, Self).FirstOrDefault() is not { } target) { Effect("warning", $"no goal '{Key("goal")}'"); Stop(); return; }
        var goal = target.Vector("origin");
        if (World.Options.Floor?.Invoke(goal, 160) is { } ground) goal.Z = ground;
        var at = c.Position;
        var lead = Float("LeadDistance") is var l and > 0 ? l : 64;
        var fetch = MathF.Max(Float("RetrieveDistance"), lead + 24);
        var follower = World.Watchers.MinBy(w => Vector3.Distance(w.Feet, at)).Feet;
        var away = Vector3.Distance(follower, at);
        static float Flat(Vector3 a, Vector3 b) => new Vector2(a.X - b.X, a.Y - b.Y).Length();
        float Toward(Vector3 p) => MathF.Atan2(p.Y - at.Y, p.X - at.X) * 180 / MathF.PI;
        var there = Flat(at, goal) <= There && MathF.Abs(at.Z - goal.Z) < There;

        // PlayerIsAheadOfMe: the place on the way to the goal that is nearest to them is further on. Here the way is a straight line.
        var ahead = !there && (Vector3.Distance(follower, goal) < Vector3.Distance(at, goal) || Vector3.Dot(follower - at, Vector3.Normalize(goal - at)) > 32);
        var behind = away > lead * 4 && !ahead;
        if (!behind) behindSince = null; else behindSince ??= Now;
        var lost = Now - behindSince > LostAfter;

        if (there && !arrived)
        {
            arrived = true;
            Halt(c, Flag(UseFacing) ? target.Vector("angles").Y : Toward(follower));
            doing = "wait";
            Fire("OnArrival", Self);
            Fire("OnArrivalDone", Self);
        }
        if (success || there && !Flag(NoSuccess) && (away < lead || Float("SuccessDistance") is var near and > 0 && Flat(follower, at) < near))
        {
            Effect("lead.done");
            Stop();
            Fire("OnSuccess", Self);
            Fire("OnDone", Self);
            return;
        }
        // On the way to fetch them until they are there, and then until they come along.
        if (doing == "fetch" && c.Walking && away > lead) return;
        if (doing == "fetched" && away > lead && Vector3.Distance(mark, follower) < 24) return;
        if (behind)
        {
            if (lost && Int("Retrieve", 1) != 0)
            {
                if (away <= fetch) return;
                // They move on, so look again where they are.
                if (doing != "fetch" || !c.Walking) { doing = "fetch"; c.GoTo(Near(follower, at, fetch * 0.8f), CharacterLogic.Walk, false, () => { doing = "fetched"; mark = follower; c.Keep(CharacterLogic.Idle); }); }
            }
            else if (doing != "wait") { doing = "wait"; Halt(c, Toward(follower)); }
            return;
        }
        if (there) return;
        if (doing == "goal" && c.Walking) return;
        doing = "goal";
        var run = Bool("Run") && c.Info(CharacterLogic.Run) is not null;
        c.GoTo(goal, run ? CharacterLogic.Run : CharacterLogic.Walk, run, () => c.Keep(CharacterLogic.Idle));
    }

    static Vector3 Near(Vector3 whom, Vector3 from, float distance) => whom + Vector3.Normalize(from - whom) * MathF.Min(distance, Vector3.Distance(from, whom));

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "activate": Start(); return true;
            case "deactivate": Stop(); return true;
            case "updateactors" or "setfailure": return true;
            case "setsuccess": success = true; return true;
        }
        return false;
    }

    public override IReadOnlyDictionary<string, string> State => new Dictionary<string, string> { ["active"] = active.ToString(), ["doing"] = doing };
}

/// <summary>An entity that is known and has nothing to do here; its inputs are no news.</summary>
sealed class KnownLogic : EntityLogic { protected override bool Input(string input, InputData d) => true; }

/// <summary>A class with its inputs and outputs, and the behaviour that goes with it.</summary>
sealed class PlainHandler<T>(IoPort[] inputs, string[] outputs) : EntityHandler where T : EntityLogic, new()
{
    public override IReadOnlyList<IoPort> Inputs { get; } = inputs;
    public override IReadOnlyList<IoPort> Outputs { get; } = [.. outputs.Select(o => new IoPort(o, "void"))];
    public override EntityLogic CreateLogic(SimEntity entity) => new T();
}
