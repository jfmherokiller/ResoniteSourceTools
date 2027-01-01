using System.Numerics;
using SourcePacks.Logic;

namespace SourcePack.HalfLife2;

/// <summary>
/// CSceneEntity (logic_choreographed_scene): plays a .vcd. Done: speech, walking, turning, sequences, gestures, triggers, loops and waiting for walkers. Not done: looking at
/// things, and interrupting one scene by another. Characters a scripted_sequence holds talk and gesture but stay where they are.
/// </summary>
public sealed class SceneLogic : EntityLogic, ISoundLogic, ISceneLogic
{
    IReadOnlyList<SceneCue>? cues;
    SceneCue[] order = [];
    int next;
    double zero, end;
    double? paused;
    bool held; // by the input Pause, which only Resume ends
    readonly Dictionary<SceneCue, int> loops = [];

    public bool Playing { get; private set; }
    public double Length => Cues.Select(c => Math.Max(c.Start, c.End)).DefaultIfEmpty(0).Max();
    public bool Speaks(SimEntity who) => Cues.Any(c => c.Type == "speak" && ReferenceEquals(Speaker(c.Actor), who));
    /// <summary>Seconds into the scene; it stands still while paused.</summary>
    public double Time => Playing ? stands ?? (paused ?? Now) - zero : 0;
    public bool Talking => Playing && !Paused && Time is var t && Cues.Any(c => c.Type == "speak" && c.Start <= t && t < c.End);
    public bool Paused => paused is not null || stands is not null;
    double? stands; // waits here for somebody to arrive
    /// <summary>Times it was started.</summary>
    public int Starts { get; private set; }

    /// <summary>Normalized path of the .vcd.</summary>
    public string? File => Key("SceneFile") is { Length: > 0 } file ? file.Replace('\\', '/').ToLowerInvariant() : null;

    IReadOnlyList<SceneCue> Cues => cues ??= Key("SceneFile") is { Length: > 0 } file ? World.Options.Scene?.Invoke(file) ?? [] : [];
    public IEnumerable<string?> Sounds => Cues.Where(c => c.Type == "speak").Select(c => c.Param);

    /// <summary>What it asks of each character: sequences, or gestures.</summary>
    public IEnumerable<(SimEntity Who, IReadOnlyList<string> Names)> Sequences(bool gestures) =>
        Cues.Where(c => gestures ? c.Type == "gesture" : c.Type is "sequence" or "moveto").GroupBy(c => c.Actor, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Who: Actor(g.Key)?.Self, Names: (IReadOnlyList<string>)[.. g.Select(c => c.Type != "moveto" ? c.Type == "gesture" && c.Param.Length > 0 ? c.Clip : c.Param : Gait(c)).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase)]))
            .Where(x => x.Who is not null).Select(x => (x.Who!, x.Names));

    /// <summary>The clip with all that this scene has someone do at once (SourceFormats.Choreo.SceneBody); <paramref name="gait"/> = while they walk like that.</summary>
    public static string BodyClip(string file, string role, string? gait) => $"scene {file}|{role}{(gait is null ? "" : "|" + gait)}".ToLowerInvariant();

    /// <summary>Everyone it moves or lets gesture, by their name in it, with the gaits it has them walk in.</summary>
    public IEnumerable<(string Role, SimEntity Who, IReadOnlyList<string> Gaits)> Roles() =>
        Cues.Where(c => c.Actor.Length > 0).GroupBy(c => c.Actor, StringComparer.OrdinalIgnoreCase)
            .Select(g => (g.Key, Who: Actor(g.Key)?.Self, Gaits: (IReadOnlyList<string>)[.. g.Where(c => c.Type == "moveto").Select(Gait).Distinct(StringComparer.OrdinalIgnoreCase)])).Where(r => r.Who is not null).Select(r => (r.Key, r.Who!, r.Gaits));

    static bool Runs(SceneCue c) => c.Param2.StartsWith("Run", StringComparison.OrdinalIgnoreCase);

    /// <summary>DetermineExpressionMoveActivity: "Walk", "Run", or a sequence or activity of their own ("Walk_All_Moderate").</summary>
    static string Gait(SceneCue c) => c.Param2.Split(' ')[0] is var gait ? gait.ToLowerInvariant() switch { "" or "walk" => CharacterLogic.Walk, "run" => CharacterLogic.Run, "crouchwalk" => "ACT_WALK_CROUCH", _ => gait } : ""; // "Close_Distance_Once" and such follow after a space

    /// <summary>Who a name in a scene means: a target key, or an entity.</summary>
    public static string? Named(string name, Func<string, string?> key) => name.StartsWith("!target", StringComparison.OrdinalIgnoreCase) ? key(name[1..].ToLowerInvariant()) : name;

    SimEntity? Find(string name) => name.Equals("player", StringComparison.OrdinalIgnoreCase) || name.Equals("!player", StringComparison.OrdinalIgnoreCase) ? World.Player
        : Named(name, Key) is { Length: > 0 } n ? World.Find(n, null, Self).FirstOrDefault(e => !e.Removed) : null;

    public CharacterLogic? Actor(string name) => Named(name, Key) is { Length: > 0 } n ? World.Find(n, null, Self).Where(e => !e.Removed).Select(e => e.Logic).OfType<CharacterLogic>().FirstOrDefault() : null;

    /// <summary>Also the player (INFRA's thinks aloud) and things that aren't people.</summary>
    SimEntity? Speaker(string name) => name.Length == 0 ? null : Actor(name)?.Self ?? Find(name);

    static Vector3 Place(SimEntity e) => e.Logic is ICharacterLogic c ? c.Position : e.Vector("origin");

    void Start()
    {
        if (Playing) return;
        if (Cues.Count == 0) { Effect("scene.missing", Key("SceneFile")); return; }
        order = [.. Cues.OrderBy(c => c.Start)];
        (Playing, next, zero, paused, held, stands) = (true, 0, Now, null, false, null);
        end = order.Max(c => Math.Max(c.Start, c.End));
        loops.Clear();
        Starts++;
        cancelSoon = false;
        foreach (var list in World.Entities.Where(e => !e.Removed).Select(e => e.Logic).OfType<SceneListLogic>().ToList()) list.Started(Self);
        claimed.Clear();
        Bodies();
        Effect("scene.starts", $"{Key("SceneFile")}, {end.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)} s{Absent()}");
        Fire("OnStart", Self);
        Go();
    }

    /// <summary>For the log: who has a part in it but isn't on the map.</summary>
    string Absent() => string.Join(", ", Cues.Select(c => c.Actor).Where(a => a.Length > 0 && Speaker(a) is null).Distinct(StringComparer.OrdinalIgnoreCase)) is { Length: > 0 } who ? $", without {who}" : "";

    /// <summary>Everything that's due, then sleep until the next thing.</summary>
    void Go()
    {
        if (!Playing || paused is not null) return;
        stands = null;
        for (var guard = 0; guard < 10_000 && next < order.Length && order[next].Start <= Now - zero + 1e-6; guard++)
        {
            // Whoever the scene waits for has to have arrived by the end of their event.
            if (order.Take(next).Any(Unfinished)) { Wait(); return; }
            Do(order[next++]);
            if (!Playing || paused is not null) return;
        }
        if (next < order.Length) Think(Math.Max(0, order[next].Start - (Now - zero)), Go, "scene");
        else if (end > Now - zero + 1e-6) Think(end - (Now - zero), Go, "scene");
        else if (order.Any(Unfinished)) Wait();
        else
        {
            Playing = false;
            LetGo();
            Fire("OnCompletion", Self);
        }
    }

    double since;
    bool late;

    /// <summary>For the log: a scene that waits for somebody for long, and for whom.</summary>
    void Late()
    {
        const double Long = 5;
        if (Now - since > 1) (first, late) = (Now, false);
        since = Now;
        if (late || Now - first < Long) return;
        late = true;
        var whom = order.Take(next).Where(c => c.Type == "moveto" && c.Resume && Actor(c.Actor) is { Walking: true }).Select(c => $"{c.Actor} on the way to {c.Param}").Distinct();
        Effect("scene.waits", FormattableString.Invariant($"{Key("SceneFile")} at {Time:0.0} of {end:0.0} s for {string.Join(", ", whom)}"));
    }
    double first;

    void Wait()
    {
        stands ??= Now - zero;
        zero += 0.1;
        Late();
        Think(0.1, Go, "scene");
    }

    /// <summary>All that are under way: also those that began before the point a loop went back to.</summary>
    void Gestures() { foreach (var actor in order.Where(c => c.Type == "gesture").Select(c => c.Actor).Distinct(StringComparer.OrdinalIgnoreCase)) Gesture(actor); }

    /// <summary>
    /// The engine lays an actor's gestures over each other, each faded by its ramp. One clip shows at a time here: the last one that is mostly there, else the one that has
    /// been there longest (someone lying down, under the pushes of who revives them). Looks again when that changes.
    /// </summary>
    void Gesture(string actor)
    {
        const double Soon = 1e-3;
        CancelThink($"gesture {actor}");
        if (Body(actor)) return;
        if (!Playing || paused is not null || Actor(actor) is not { } who) return;
        var t = Now - zero;
        var mine = order.Where(c => c.Type == "gesture" && c.Param.Length > 0 && c.End > c.Start && c.Actor.Equals(actor, StringComparison.OrdinalIgnoreCase)).ToList();
        var under = mine.Where(c => c.Start <= t + Soon && c.End > t + Soon).ToList();
        if (under.Count == 0) { who.EndGesture(); return; }
        var shown = under.LastOrDefault(c => c.Weight(t - c.Start + Soon) >= 0.5f) ?? under[0];
        IEnumerable<double> Changes()
        {
            foreach (var c in under)
            {
                yield return c.End;
                for (var i = 0; i + 3 < c.Ramp.Length; i += 2)
                    if ((c.Ramp[i + 1] < 0.5f) != (c.Ramp[i + 3] < 0.5f)) yield return c.Start + c.Ramp[i] + (0.5f - c.Ramp[i + 1]) / (c.Ramp[i + 3] - c.Ramp[i + 1]) * (c.Ramp[i + 2] - c.Ramp[i]);
            }
            for (var i = 0; i < shown.Marks.Length; i += 2) yield return shown.Start + shown.Marks[i] * (shown.End - shown.Start);
        }
        var until = Changes().Where(x => x > t + Soon).Min();
        float Cycle(double at) => shown.Cycle((at - shown.Start) / (shown.End - shown.Start));
        if (who.OverMoves is > Soon and var wait) until = Math.Min(until, t + wait);
        else if (!who.Gesture(shown.Clip, Cycle(t), (Cycle(until) - Cycle(t)) / (until - t)))
        {
            if (!who.Walking) Effect("scene.skips", $"gesture {shown.Param} of {who.Self} (no clip for it)");
            else until = Math.Min(until, t + 0.5); // once they've arrived
        }
        Think(until - t, () => Gesture(actor), $"gesture {actor}");
    }

    const double BodyCheck = 0.1;
    readonly HashSet<string> claimed = new(StringComparer.OrdinalIgnoreCase);
    IReadOnlyList<string>? actors;

    /// <summary>Keeps everyone's clip of the whole scene going: people begin and stop walking, and scenes wait and go back.</summary>
    void Bodies()
    {
        if (!Playing || World.Options.Sequence is null) return;
        var any = false;
        foreach (var actor in actors ??= [.. Cues.Where(c => c.Actor.Length > 0).Select(c => c.Actor).Distinct(StringComparer.OrdinalIgnoreCase)]) any |= Body(actor);
        if (any) Think(BodyCheck, Bodies, "bodies"); else CancelThink("bodies");
    }

    /// <summary>False = there is no such clip, so sequences and gestures play one at a time.</summary>
    bool Body(string actor)
    {
        if (!Playing || File is not { } file || Actor(actor) is not { } who || who.Info(BodyClip(file, actor, null)) is null) return false;
        // Someone who gets up or lies down moves; that only goes with the sequence itself.
        if (Cues.Any(c => c.Type == "sequence" && c.Actor.Equals(actor, StringComparison.OrdinalIgnoreCase) && who.Info(c.Param) is { } i && (i.Travel.Length() > 8 || Math.Abs(i.Turn) > 5))) return false;
        // Whoever began last has them; the others go on when that is over.
        if (who.Scene is { Playing: true } other && other != this && claimed.Contains(actor)) return true;
        claimed.Add(actor);
        who.Scene = this;
        var t = Time;
        // Stopped in the middle of something they hold it; otherwise they needn't stand like a statue.
        if (Paused && (who.Walking || !Cues.Any(c => c.Type is "sequence" or "gesture" && c.Param.Length > 0 && c.Start <= t && c.End > t && c.Actor.Equals(actor, StringComparison.OrdinalIgnoreCase)))) who.LeaveClip();
        else who.InScene(gait => BodyClip(file, actor, gait), t, Paused ? 0 : 1, BodyCheck);
        return true;
    }

    bool Unfinished(SceneCue c) => c.Resume && c.Type == "moveto" && c.End >= 0 && c.End <= Now - zero && Actor(c.Actor) is { Walking: true, Script: null };

    void Do(SceneCue c)
    {
        var seconds = c.End > c.Start ? c.End - c.Start : 0;
        switch (c.Type)
        {
            case "section": Section(c.Param); return;
            case "interrupt" when cancelSoon: Cancel(); return;
            case "firetrigger": Fire($"OnTrigger{c.Param.Trim()}", Self); return;
            case "loop":
                var left = loops.TryGetValue(c, out var n) ? n : c.Loops;
                if (left == 0 || !double.TryParse(c.Param, System.Globalization.CultureInfo.InvariantCulture, out var back) || back < 0 || back > c.Start - 0.05) return;
                loops[c] = left > 0 ? left - 1 : left;
                zero = Now - back;
                next = Array.FindIndex(order, e => e.Start >= back);
                Gestures();
                return;
        }
        if (c.Type == "speak" && !SoundRequest.IsSilent(c.Param) && Speaker(c.Actor) is { } voice)
        {
            Effect("scene.speak", $"{voice}: {c.Param}");
            World.Sounds.Enqueue(new(voice, "voice", SoundAction.Play, c.Param, 1, 100, 80));
        }
        if (Actor(c.Actor) is not { } who) return;
        switch (c.Type)
        {
            case "gesture": if (c.Param.Length > 0) Gesture(c.Actor); break;
            case "sequence": if (c.Param.Length > 0 && !Body(c.Actor) && !who.Over(c.Param, seconds) && !who.Walking) Effect("scene.skips", $"sequence {c.Param} of {who.Self} (no clip for it)"); break;
            case "moveto" when who.Script is null && Find(c.Param) is { } mark && !ReferenceEquals(mark, who.Self):
                var run = Runs(c);
                var (goal, near) = (Place(mark), ReferenceEquals(mark, World.Player) ? MathF.Max(c.Distance, Personal) : c.Distance);
                if (new Vector2(goal.X - who.Position.X, goal.Y - who.Position.Y) is var apart && near > 0)
                {
                    if (apart.Length() <= near) break; // near enough
                    var back = Vector2.Normalize(apart) * near;
                    goal -= new Vector3(back.X, back.Y, 0);
                }
                var gait = Gait(c);
                who.Unbusy();
                who.GoTo(goal, who.Info(gait) is null ? run ? CharacterLogic.Run : CharacterLogic.Walk : gait, run, () =>
                {
                    who.Keep(CharacterLogic.Idle);
                    // A turn that came up on the way.
                    if (Playing && order.Take(next).LastOrDefault(f => f.Type == "face" && f.Start >= c.Start && f.End >= Now - zero && f.Actor.Equals(c.Actor, StringComparison.OrdinalIgnoreCase)) is { } turn) Do(turn);
                });
                break;
            case "face" when who.Script is null && !who.Walking && Find(c.Param) is { } to && Place(to) - who.Position is var way && new Vector2(way.X, way.Y).Length() > 1:
                who.Face(MathF.Atan2(way.Y, way.X) * 180 / MathF.PI);
                break;
        }
    }

    /// <summary>How near people come to the player when the scene doesn't say.</summary>
    const float Personal = 48;

    /// <summary>
    /// DispatchPauseScene and PauseThink: "automate resume 2.5" goes on (or ends: "cancel") after a while. Everything else, "noaction" too, only waits for those who have to finish first and then goes on.
    /// The input Pause is what stops a scene until Resume.
    /// </summary>
    void Section(string what)
    {
        var words = what.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        (paused, held) = (Now, false);
        CancelThink("scene");
        var automate = words is [var first, _, ..] && first.Equals("automate", StringComparison.OrdinalIgnoreCase);
        Action then = automate && words[1].Equals("cancel", StringComparison.OrdinalIgnoreCase) ? Cancel : Resume;
        if (automate && words.Length > 2 && double.TryParse(words[2], System.Globalization.CultureInfo.InvariantCulture, out var delay) && delay > 0) { Think(delay, Unheld, "automate"); return; }
        Think(0.02, Ready, "automate");

        void Unheld() { if (held) Think(0.1, Unheld, "automate"); else then(); }
        void Ready()
        {
            if (held || order.Take(next).Any(c => c.Resume && c.Type == "moveto" && Actor(c.Actor) is { Walking: true, Script: null })) { if (!held) Late(); Think(0.1, Ready, "automate"); }
            else then();
        }
    }

    void LetGo()
    {
        CancelThink("bodies");
        foreach (var actor in claimed) if (Actor(actor) is { } who && who.Scene == this) who.LeaveScene();
        claimed.Clear();
    }

    void Resume()
    {
        CancelThink("automate");
        if (paused is not { } since) return;
        zero += Now - since;
        (paused, held) = (null, false);
        Gestures();
        Go();
    }

    void Cancel()
    {
        if (!Playing) return;
        Stop();
        Fire("OnCanceled", Self);
    }

    protected override bool Input(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "start": Start(); return true;
            case "pause": if (Playing) { paused ??= Now; held = true; CancelThink("scene"); } return true;
            case "resume": Resume(); return true;
            case "cancel": Cancel(); return true;
            // Now, when it is at a place where it may be interrupted, else at the next one.
            case "cancelatnextinterrupt":
                if (Playing && order.Any(c => c.Type == "interrupt" && c.Start <= Time && c.End > Time)) Cancel(); else cancelSoon = true;
                return true;
        }
        return false;
    }

    bool cancelSoon;

    void Stop()
    {
        Playing = false;
        LetGo();
        CancelThink("scene");
        CancelThink("automate");
        foreach (var actor in order.Where(c => c.Type == "gesture").Select(c => c.Actor).Distinct(StringComparer.OrdinalIgnoreCase)) { CancelThink($"gesture {actor}"); Actor(actor)?.EndGesture(); }
        foreach (var c in order.Take(next).Where(c => c.Type == "sequence")) Actor(c.Actor)?.EndOver(c.Param);
        foreach (var name in order.Where(c => c.Type == "speak").Select(c => c.Actor).Distinct())
            if (Speaker(name) is { } who) World.Sounds.Enqueue(new(who, "voice", SoundAction.Stop));
    }

    protected override void OnRemove() { if (Playing) Stop(); }

    public override IReadOnlyDictionary<string, string> State => new Dictionary<string, string> { ["playing"] = Playing.ToString(), ["time"] = FormattableString.Invariant($"{(Playing ? (paused ?? Now) - zero : 0):0.0}") };
}
