using System.Numerics;
using SourcePack.Base;
using SourcePacks;
using SourcePacks.Logic;

namespace SourcePack.HalfLife2;

/// <summary>
/// Birds (npc_crow.cpp) and scanners (npc_scanner.cpp, npc_basescanner.cpp). Birds sit until they are told to fly or somebody comes too close, then follow their path, or fly to a hint made for
/// it, or away. Scanners are always in the air: they patrol, take pictures and go along with what they are told to follow. Their light isn't shown.
/// </summary>
public sealed partial class CharacterLogic : ISoundLogic
{
    static readonly HashSet<string> Birds = new(StringComparer.OrdinalIgnoreCase) { "npc_crow", "infra_crow", "npc_pigeon", "npc_seagull" };
    static readonly HashSet<string> Scanners = new(StringComparer.OrdinalIgnoreCase) { "npc_cscanner", "npc_clawscanner" };
    static readonly HashSet<string> Fliers = new([.. Birds, .. Scanners], StringComparer.OrdinalIgnoreCase);
    public static readonly string[] FlyingClasses = [.. Fliers.Where(c => c.StartsWith("npc_", StringComparison.Ordinal))];

    const string Fly = "ACT_FLY", TakeOff = "ACT_CROW_TAKEOFF", Land = "ACT_CROW_LAND", Flare = "ACT_SCANNER_FLARE_START";
    const float BirdSpeed = 220, BirdStart = 170, ScannerSpeed = 250, EscortSpeed = 150, Pull = 250; // units/s, and what they gain in a second
    const float TooClose = 512, PatrolRange = 2000, PhotoDistance = 96, PhotoHeight = 32, EyeHeight = 64;
    const int WaitsForScript = 128, HintFlyTo = 700;

    bool IsBird => Birds.Contains(Self.ClassName);
    bool IsScanner => Scanners.Contains(Self.ClassName);
    /// <summary>In the air for good, or goes at the height the map says: the strider's place is its body, far above the street.</summary>
    internal bool Flying => IsScanner || IsAircraft || Self.ClassName.Equals("npc_strider", StringComparison.OrdinalIgnoreCase) || Self.ClassName.Equals("npc_furniture", StringComparison.OrdinalIgnoreCase);

    /// <summary>What a class does by itself.</summary>
    public static IEnumerable<string> Sequences(string className) => Birds.Contains(className) ? [Fly, TakeOff, Land] : Scanners.Contains(className) ? [Flare] : className.Equals("npc_strider", StringComparison.OrdinalIgnoreCase) ? [Walk] : [];

    string Voice => Self.ClassName.ToLowerInvariant() switch { "npc_pigeon" => "NPC_Pigeon", "npc_seagull" => "NPC_Seagull", "npc_clawscanner" => "NPC_SScanner", _ => IsBird ? "NPC_Crow" : "NPC_CScanner" };

    IEnumerable<string?> ISoundLogic.Sounds => IsAircraft ? [Engine] : HasBaton(Self) ? [HitSound, MissSound] : HasPistol(Self) ? [Shot] : IsBird ? [$"{Voice}.Alert", "NPC_Crow.Flap"] : IsScanner ? [$"{Voice}.FlyLoop", $"{Voice}.TakePhoto", $"{Voice}.Attention"] : [];

    // ---- the way through the air ----

    double pace = ScannerSpeed;
    Func<Vector3?>? watching; // what they look at while they hover or fly

    float Now2D(Vector3 to) => Vector3.Distance(Position, to);

    /// <summary>How fast they are at the moment.</summary>
    float Speed()
    {
        if (!Walking) return 0;
        var i = Segment();
        return i < path.Length - 1 && marks[i + 1] > marks[i] ? Vector3.Distance(path[i], path[i + 1]) / (float)(marks[i + 1] - marks[i]) : 0;
    }

    /// <summary>
    /// Flies through a row of points: round the corners, gaining and losing speed. <paramref name="passed"/> is called for each.
    /// </summary>
    void FlyThrough(IReadOnlyList<Vector3> points, float speed, float start, bool stop, Action<int>? passed, Action arrived, float pull = Pull)
    {
        var from = Position;
        var facing = Yaw;
        List<Vector3> way = [from];
        var at = new int[points.Count]; // where in the way each point is
        for (var i = 0; i < points.Count; i++)
        {
            var (before, here) = (i == 0 ? from : points[i - 1], points[i]);
            if (i + 1 == points.Count) { Stretch(way, here); at[i] = way.Count - 1; break; }
            var next = points[i + 1];
            float back = MathF.Min(160, Vector3.Distance(before, here) * 0.45f), on = MathF.Min(160, Vector3.Distance(here, next) * 0.45f);
            if (back < 8 || on < 8) { Stretch(way, here); at[i] = way.Count - 1; continue; }
            // A curve that stays inside the corner, so it can't leave the way the map laid out.
            Vector3 a = here + Vector3.Normalize(before - here) * back, b = here + Vector3.Normalize(next - here) * on;
            Stretch(way, a);
            for (var k = 1; k <= 6; k++)
            {
                var t = k / 6f;
                way.Add(Vector3.Lerp(Vector3.Lerp(a, here, t), Vector3.Lerp(here, b, t), t));
                if (k == 3) at[i] = way.Count - 1;
            }
        }
        path = [.. way];
        var gone = new float[path.Length];
        for (var i = 1; i < path.Length; i++) gone[i] = gone[i - 1] + Vector3.Distance(path[i - 1], path[i]);
        var whole = gone[^1];
        // v^2 = v0^2 + 2 a s, from either end.
        float Pace(float s) => MathF.Max(20, MathF.Min(speed, MathF.Min(MathF.Sqrt(start * start + 2 * pull * s), stop ? MathF.Sqrt(2 * pull * MathF.Max(0, whole - s)) : speed)));
        marks = new double[path.Length];
        marks[0] = Now;
        for (var i = 1; i < path.Length; i++) marks[i] = marks[i - 1] + (gone[i] - gone[i - 1]) / ((Pace(gone[i - 1]) + Pace(gone[i])) / 2);
        (turnFrom, yaw, turnStart) = (facing, facing, Now);
        void Next(int i) { if (passed is not null && i < points.Count - 1) Think(Math.Max(0, marks[at[i]] - Now), () => { Next(i + 1); passed(i); }, "corner"); }
        Next(0);
        Think(marks[^1] - Now, () => { var last = Yaw; Place(path[^1], last); passed?.Invoke(points.Count - 1); if (!Self.Removed) arrived(); }, "walk");

        static void Stretch(List<Vector3> way, Vector3 to)
        {
            const float Step = 32;
            var from = way[^1];
            var far = Vector3.Distance(from, to);
            // Fine where speed may change, coarse in between.
            for (var s = Step; s < far - 1; s += s < 160 || s > far - 160 - Step ? Step : MathF.Max(Step, MathF.Min(far - 160 - s, 256))) way.Add(Vector3.Lerp(from, to, s / far));
            way.Add(to);
        }
    }

    /// <summary>Over the map's nodes in the air when something is between; straight when there is no such way.</summary>
    IReadOnlyList<Vector3> Through(Vector3 to) => World.Options.FlyRoute?.Invoke(Position, to) ?? [to];

    bool Sees(Vector3 from, Vector3 to) => World.Options.Clear?.Invoke(from, to) != false;

    /// <summary>Follows path_corners through the air. The chain is read when it sets out; a ring goes on.</summary>
    internal void FlyAlong(SimEntity first, float speed, Action end)
    {
        var corners = new List<SimEntity>();
        for (SimEntity? c = first; c is not null && corners.Count < 64 && !corners.Contains(c); c = c.Get("target") is { Length: > 0 } t ? World.Find(t) : null) corners.Add(c);
        var more = corners[^1].Get("target") is { Length: > 0 } n ? World.Find(n) : null;
        List<Vector3> points = [.. Through(corners[0].Vector("origin"))];
        var lead = points.Count - 1; // those on the way to the first corner
        points.AddRange(corners.Skip(1).Select(c => c.Vector("origin")));
        var began = Now;
        FlyThrough(points, speed, Math.Max(Speed(), IsBird ? BirdStart : 0), more is null, i => { if (i >= lead) World.FireOutput(corners[i - lead], "OnPass", IoValue.Void, Self); },
            () => { if (more is not null && Now > began) FlyAlong(more, speed, end); else end(); });
    }

    // ---- everybody who flies ----

    void StartFlying()
    {
        if (IsAircraft) { StartEngine(); return; }
        if (IsBird) { Think(0.3 + World.Random.NextDouble() * 0.2, Listen, "bird"); return; }
        if (!IsScanner) return;
        if (Visible) Play("engine", $"{Voice}.FlyLoop", 1, 95 + World.Random.Next(11));
        if (!Flag(WaitsForScript)) Think(1 + World.Random.NextDouble() * 2, Patrol, "scanner");
    }

    bool FlyingInput(string input, InputData d)
    {
        switch (input.ToLowerInvariant())
        {
            case "flyaway" when IsBird: Startle(d.Value.Text is { Length: > 0 } t ? World.Find(t, d.Activator, Self).FirstOrDefault() : null); return true;
            case "inspecttargetphoto" when IsScanner: Inspect(d, true); return true;
            case "inspecttargetspotlight" when IsScanner: Inspect(d, false); return true;
            case "setfollowtarget" when IsScanner: if (World.Find(d.Value.Text ?? "", d.Activator, Self).FirstOrDefault() is { } whom) Follow(whom); return true;
            case "clearfollowtarget" when IsScanner: CancelThink("scanner"); watching = null; Patrol(); return true;
            case "setflightspeed" when IsScanner: pace = IoValue.Atof(d.Value.Text ?? "") is var v and > 0 ? Math.Min(v, 2000) : ScannerSpeed; return true;
            case "disablespotlight" or "setdistanceoverride" or "inputshouldinspect" when IsScanner: return true;
        }
        return false;
    }

    // ---- birds ----

    bool aloft;

    void Listen()
    {
        if (!aloft && Visible && Script is null && Key("parentname") is not { Length: > 0 })
        {
            var at = Position + new Vector3(0, 0, 8);
            foreach (var (_, feet, eyes, _) in World.Watchers)
                if (Vector3.Distance(feet, at) < TooClose && Sees(eyes, at)) { Startle(null); break; }
        }
        Think(0.25, Listen, "bird");
    }

    /// <summary>Off it goes: along the given path, or its own, or to the nearest hint for birds, or just away.</summary>
    void Startle(SimEntity? goal)
    {
        if (aloft || Script is not null) return;
        goal ??= FirstCorner(World, Self);
        aloft = true;
        Unbusy();
        Leaving?.Invoke();
        if (World.Random.Next(4) == 0) Play("voice", $"{Voice}.Alert");
        Play("wings", "NPC_Crow.Flap");
        Effect("bird", "flies");
        if (goal is not null) FlyAlong(goal, BirdSpeed, () => Settle(false));
        else if (Hint() is { } hint) FlyThrough(Through(hint), BirdSpeed, BirdStart, true, null, () => Settle(true));
        else if (!Away()) { aloft = false; return; }
        Play(Info(TakeOff) is not null ? TakeOff : Fly);
        if (Info(TakeOff) is { } lift) Think(Math.Clamp(lift.Seconds, 0.05, 1.5), () => { if (aloft) Play(Fly); }, "wings");
    }

    Vector3? Hint()
    {
        var at = Position;
        return World.Entities.Where(e => !e.Removed && e.Get("hinttype") == "700" && !HintLogic.IsOff(e) && (Key("hintgroup") is not { Length: > 0 } g || g.Equals(e.Get("hintgroup"), StringComparison.OrdinalIgnoreCase)))
            .Select(e => e.Vector("origin")).Where(p => Vector3.Distance(p, at) is > 64 and < 10000).OrderBy(p => Vector3.Distance(p, at)).Select(p => (Vector3?)p).FirstOrDefault();
    }

    /// <summary>Up and away, where the most room is; gone at the end of it. False = shut in.</summary>
    bool Away()
    {
        var from = Position + new Vector3(0, 0, 8);
        var turn = World.Random.NextDouble() * Math.PI * 2;
        foreach (var far in new[] { 3000f, 1500, 700 })
            for (var i = 0; i < 24; i++)
            {
                var (sin, cos) = Math.SinCos(turn + i * Math.PI / 6);
                var to = from + Vector3.Normalize(new((float)cos, (float)sin, i < 12 ? 0.25f : 0.6f)) * far;
                if (!Sees(from, to)) continue;
                FlyThrough([to], BirdSpeed, Math.Max(Speed(), BirdStart), false, null, Remove);
                return true;
            }
        return false;
    }

    /// <summary>The end of a path: down onto something close, else on and away.</summary>
    /// <param name="perch">A place made for sitting on.</param>
    void Settle(bool perch)
    {
        var floor = World.Options.Floor?.Invoke(Position, 48);
        if (floor is not null || perch)
        {
            Place(Position with { Z = floor ?? Position.Z }, Yaw);
            CancelThink("wings");
            if (Info(Land) is { } land) { Play(Land); Think(land.Seconds, () => { if (!aloft) Keep(Idle); }, "wings"); } else Play(Idle);
            aloft = false;
            return;
        }
        if (Away()) return;
        CancelThink("wings");
        Play(Idle);
        aloft = false;
    }

    // ---- scanners ----

    double nextLook;

    /// <summary>From one node in the air to another, with a look at people who happen to be near (BestInspectTarget).</summary>
    void Patrol()
    {
        if (Script is not null || Walking) { Think(1, Patrol, "scanner"); return; }
        var at = Position;
        if (Key("ShouldInspect") != "0" && Now >= nextLook)
        {
            nextLook = Now + 15 + World.Random.NextDouble() * 15;
            // The engine looks at citizens as far as it sees, and at players.
            var near = World.Watchers.Where(w => Key("NeverInspectPlayers") != "1" && Vector3.Distance(w.Feet, at) < TooClose && Sees(at, w.Eyes)).Select(w => w.Who).ToList();
            if (Key("OnlyInspectPlayers") != "1")
                near.AddRange(World.Entities.Where(e => !e.Removed && e.ClassName.Equals("npc_citizen", StringComparison.OrdinalIgnoreCase) && e.Logic is CharacterLogic { Visible: true } c && Vector3.Distance(c.Position, at) < 1500 && Sees(at, c.Position + new Vector3(0, 0, EyeHeight))));
            if (near.Count > 0) { Visit(near[World.Random.Next(near.Count)], true); return; }
        }
        var nodes = (World.Options.AirNodes?.Invoke() ?? []).Where(n => Vector3.Distance(n, at) is > 128 and < PatrolRange).ToList();
        for (var i = 0; i < 6 && nodes.Count > 0; i++)
        {
            var to = nodes[World.Random.Next(nodes.Count)];
            if (World.Options.FlyRoute?.Invoke(at, to) is not { } way) { nodes.Remove(to); continue; }
            FlyThrough(way, (float)pace, 0, true, null, () => Think(0.5 + World.Random.NextDouble() * 2, Patrol, "scanner"));
            return;
        }
        Think(3, Patrol, "scanner");
    }

    /// <summary>What a map's schedule sends along a path; after it they are on their own.</summary>
    internal void FlySent(SimEntity goal, bool path)
    {
        CancelThink("scanner");
        watching = null;
        void Done() => Think(1, Patrol, "scanner");
        if (path) FlyAlong(goal, (float)pace, Done);
        else FlyThrough(Through(goal.Vector("origin")), (float)pace, Speed(), true, null, Done);
    }

    void Inspect(InputData d, bool photo)
    {
        if (World.Find(d.Value.Text ?? "", d.Activator, Self).FirstOrDefault() is { } target) Visit(target, photo);
        else Effect("warning", $"nobody called '{d.Value.Text}' to look at");
    }

    /// <summary>Their eyes, or the middle of a thing.</summary>
    Vector3? EyesOf(SimEntity who)
    {
        if (who.Removed) return null;
        foreach (var (w, _, eyes, _) in World.Watchers) if (ReferenceEquals(w, who)) return eyes;
        if (who.Logic is CharacterLogic c) return c.Position + new Vector3(0, 0, EyeHeight);
        return World.Options.Place?.Invoke(who) ?? who.Vector("origin");
    }

    /// <summary>IdealGoalForMovement: before their eyes, on the side it comes from; round to another side where a wall is in between.</summary>
    Vector3 Before(Vector3 eyes, float distance, float height)
    {
        var way = Position - eyes;
        var angle = MathF.Atan2(way.Y, way.X);
        foreach (var turn in new[] { 0, 0.6f, -0.6f, 1.2f, -1.2f, 2, -2, 3.1f })
        {
            var (sin, cos) = MathF.SinCos(angle + turn);
            var spot = eyes + new Vector3(cos * distance, sin * distance, height);
            if (Sees(eyes, spot)) return spot;
        }
        return eyes + new Vector3(0, 0, height);
    }

    /// <summary>Flies up to somebody and looks at them; with <paramref name="photo"/> there's a flash.</summary>
    void Visit(SimEntity target, bool photo)
    {
        CancelThink("scanner");
        Place(Position, Yaw);
        watching = () => EyesOf(target);
        Play("voice", $"{Voice}.Attention");
        var until = Now + 15;
        double? there = null;
        Vector3? bound = null;
        Step();

        void Step()
        {
            if (EyesOf(target) is not { } eyes || Now > until || Script is not null) { Leave(); return; }
            var spot = Before(eyes, photo ? PhotoDistance : PhotoDistance * 1.6f, photo ? PhotoHeight : EyeHeight);
            var off = Vector3.Distance(Position, spot);
            // People move on: a new course when the old one ends somewhere else.
            if (off > 24 && (!Walking || bound is { } b && Vector3.Distance(b, spot) > 32)) { bound = spot; FlyThrough(Through(spot), (float)pace, Speed(), true, null, () => { }); }
            if (off < 64 && Sees(Position, eyes)) there ??= Now; else there = null;
            if (there is { } since && Now - since > (photo ? 0.8 : 5))
            {
                if (photo) Shoot(target);
                Think(photo ? 1.5 : 0.1, Leave, "scanner");
                return;
            }
            Think(0.2, Step, "scanner");
        }

        void Leave() { watching = null; nextLook = Now + 20; Patrol(); }
    }

    void Shoot(SimEntity target)
    {
        Play("photo", $"{Voice}.TakePhoto");
        World.Particles.Enqueue(new(Self, "scanner_flash", true));
        Effect("scanner", $"photographs {target}");
        if (World.Watchers.Exists(w => ReferenceEquals(w.Who, target))) Fire("OnPhotographPlayer", target); else if (target.Logic is CharacterLogic) Fire("OnPhotographNPC", target);
        if (Info(Flare) is { } flare) { Play(Flare); Think(flare.Seconds, () => Keep(Idle), "flare"); }
    }

    /// <summary>Beside something that moves, such as the strider in the plaza.</summary>
    void Follow(SimEntity whom)
    {
        CancelThink("scanner");
        Vector3? bound = null;
        Step();
        void Step()
        {
            if (whom.Removed) { Patrol(); return; }
            var at = whom.Logic is CharacterLogic c ? c.Position : World.Options.Place?.Invoke(whom) ?? whom.Vector("origin");
            var spot = Before(at, 128, 64);
            if (Vector3.Distance(Position, spot) > 48 && (!Walking || bound is { } b && Vector3.Distance(b, spot) > 48)) { bound = spot; FlyThrough(Through(spot), EscortSpeed, Speed(), true, null, () => { }); }
            Think(0.5, Step, "scanner");
        }
    }
}

public sealed class FlyingHandler : EntityHandler
{
    public override IReadOnlyList<IoPort> Inputs { get; } =
        [new("Wake", "void"), new("FlyAway", "string"), new("InspectTargetPhoto", "string"), new("InspectTargetSpotlight", "string"), new("SetFollowTarget", "string"), new("ClearFollowTarget", "void"),
         new("SetFlightSpeed", "string"), new("DisableSpotlight", "void"), new("SetDistanceOverride", "string"), new("InputShouldInspect", "string")];
    public override IReadOnlyList<IoPort> Outputs { get; } = [new("OnPhotographPlayer", "void"), new("OnPhotographNPC", "void")];
    public override EntityLogic CreateLogic(SimEntity entity) => new CharacterLogic();
}
