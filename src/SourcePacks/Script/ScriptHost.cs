using System.Globalization;
using System.Numerics;
using SourcePacks.Logic;

namespace SourcePacks.Script;

/// <summary>
/// VScript: what the engine offers to a map's scripts (vscript_server.cpp and the DEFINE_SCRIPTFUNCs of baseentity.cpp, as the Portal 2 SDK documents them), on a <see cref="LogicWorld"/>.
/// Every entity with scripts has a table of its own, with "self" in it, in which its files run and the map's RunScriptCode lines too.
/// What nobody knows answers null and is noted once: half a script is better than none.
/// </summary>
public sealed class ScriptHost
{
    /// <summary>A "thinkfunction" that says nothing else is called again after this.</summary>
    const double ThinkAgain = 0.1;

    readonly LogicWorld world;
    readonly Func<string, string?> read;
    readonly Squirrel vm = new();
    readonly SqClass vectors, entities;
    readonly Dictionary<SimEntity, SqTable> scopes = [];
    readonly Dictionary<SimEntity, SqInstance> handles = [];
    readonly Dictionary<(SimEntity, string), List<string>> connected = [];
    readonly HashSet<string> told = new(StringComparer.Ordinal);
    /// <summary>Whose files weren't found: that their functions aren't there either is no news.</summary>
    readonly HashSet<SqTable> lacking = [];
    /// <summary>Those that had to be stopped; they don't think any more.</summary>
    readonly HashSet<SqTable> endless = [];
    int unique;

    /// <summary>What went wrong or is missing, each thing once.</summary>
    public Queue<string> Notes { get; } = new();
    /// <summary>What scripts print; only for looking into them.</summary>
    public Queue<string> Printed { get; } = new();
    public string MapName { get; init; } = "";

    /// <param name="read">The text of a script by its name under scripts/vscripts, with .nut; null = there is none.</param>
    public ScriptHost(LogicWorld world, Func<string, string?> read)
    {
        (this.world, this.read) = (world, read);
        vectors = Vectors();
        entities = Entities();
        vm.Print = text => { if (Printed.Count < 1000) Printed.Enqueue(text.TrimEnd('\n')); };
        vm.Unknown = (of, name) =>
        {
            // Names of functions begin with a capital in the engine; anything else is a mistake or a question the script asks itself.
            if (!(of is SqInstance { Host: not null } || ReferenceEquals(of, vm.Root) && char.IsUpper(name[0]))) return null;
            // When a file is missing it may well have been in there.
            return new(name, (_, _) => { if (of is SqInstance || lacking.Count == 0) Note($"a script wants '{name}'{(of is SqInstance ? " of an entity" : "")}, which isn't done"); return null; });
        };
        Engine();
    }

    void Note(string text) { if (told.Count < 300 && told.Add(text)) Notes.Enqueue(text); }

    // ---- life of an entity ----

    static IEnumerable<string> FilesOf(SimEntity e) => (e.Get("vscripts") ?? "").Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);

    /// <summary>"puzzles/pumps" → "puzzles/pumps.nut".</summary>
    public static string FileOf(string name)
    {
        name = name.Trim().Replace('\\', '/').TrimStart('/').ToLowerInvariant();
        return name.EndsWith(".nut", StringComparison.Ordinal) ? name : name + ".nut";
    }

    /// <summary>Before the map spawns: the game's own start-up script.</summary>
    public void Begin() { if (read("mapspawn.nut") is not null) Include("mapspawn", vm.Root, "mapspawn"); }

    /// <summary>CBaseEntity::RunVScripts.</summary>
    public void Spawn(SimEntity e)
    {
        if (!FilesOf(e).Any()) return;
        var scope = Scope(e);
        // logic_script's Group00 to Group15.
        var group = Enumerable.Range(0, 16).Select(i => e.Get($"group{i:00}") is { Length: > 0 } n ? Handle(world.Find(n)) : null).ToList();
        if (group.FindLastIndex(g => g is not null) is >= 0 and var last) scope["EntityGroup"] = new SqArray(group.Take(last + 1));
        foreach (var f in FilesOf(e)) Include(f, scope, e.ToString());
        // init.nut has both call the one the script wrote; INFRA's scripts write the first themselves.
        CallIf(e, Has(e, "DispatchPrecache") ? "DispatchPrecache" : "Precache");
    }

    public void Activate(SimEntity e)
    {
        if (!scopes.ContainsKey(e)) return;
        CallIf(e, Has(e, "DispatchOnPostSpawn") ? "DispatchOnPostSpawn" : "OnPostSpawn");
        if (e.Get("thinkfunction") is { Length: > 0 } think) world.Schedule(e, ThinkAgain, "vscript", () => Think(e, think));
    }

    void Think(SimEntity e, string name)
    {
        var said = CallIf(e, name);
        if (scopes.TryGetValue(e, out var s) && endless.Contains(s)) return; // or everything would stand still from now on
        world.Schedule(e, said is int or float ? Math.Max(0.01, Squirrel.Number(said)) : ThinkAgain, "vscript", () => Think(e, name));
    }

    bool Include(string name, SqTable scope, string who)
    {
        var file = FileOf(name);
        if (read(file) is not { } text) { lacking.Add(scope); Note($"{who} wants the script '{file}', which wasn't found"); return false; }
        return Guard(who, () => vm.Run(text, file, scope), out _);
    }

    SqTable Scope(SimEntity e)
    {
        if (scopes.TryGetValue(e, out var s)) return s;
        scopes[e] = s = new() { Above = vm.Root };
        s["self"] = Handle(e);
        s["__vname"] = $"{e.Name ?? e.ClassName}{e.Id}";
        return s;
    }

    /// <summary>A script's mistake is the script's alone.</summary>
    bool Guard(string who, Func<object?> run, out object? said, SqTable? scope = null, string code = "")
    {
        said = null;
        try { said = run(); return true; }
        catch (ScriptException e) when (scope is not null && lacking.Contains(scope) && e.Plain.Split('\'') is ["the index ", var gone, " does not exist"] && code.Contains(gone, StringComparison.Ordinal)) { }
        catch (ScriptException e) { if (scope is not null && e.Plain.StartsWith("stopped after", StringComparison.Ordinal)) endless.Add(scope); Note($"CHECK: script of {who}: {e.Message}"); }
        catch (Exception e) when (e is InvalidCastException or FormatException or ArgumentException or OverflowException or InvalidOperationException) { Note($"CHECK: script of {who}: {e.GetType().Name} {e.Message}"); }
        return false;
    }

    bool Has(SimEntity e, string function) => scopes.TryGetValue(e, out var s) && s.Find(function, out var f) && f is SqClosure;

    object? CallIf(SimEntity e, string function, params object?[] with)
    {
        if (!scopes.TryGetValue(e, out var s) || !s.Find(function, out var f) || f is not (SqClosure or SqNative)) return null;
        Guard($"{e} in {function}()", () => vm.Call(f, s, with), out var said, s);
        return said;
    }

    /// <summary>The three script inputs, and a script's own "Input&lt;Name&gt;()", which may keep an input from the entity. True = it is dealt with.</summary>
    public bool Input(SimEntity e, string input, string value, SimEntity? activator, SimEntity? caller)
    {
        var script = input.ToLowerInvariant() is "runscriptcode" or "runscriptfile" or "callscriptfunction";
        if (!script && !scopes.ContainsKey(e)) return false;
        var s = Scope(e);
        var before = About(e, activator, caller);
        try
        {
            switch (input.ToLowerInvariant())
            {
                // Hammer can't store quotation marks, so maps write two single ones.
                case "runscriptcode": Guard($"{e}: {value}", () => vm.Run(value.Replace("''", "\"").Replace('`', '"'), "RunScriptCode", s), out _, s, value); return true;
                case "runscriptfile": Include(value, s, e.ToString()); return true;
                case "callscriptfunction": if (s.Find(value.Trim(), out _)) CallIf(e, value.Trim()); else if (!lacking.Contains(s)) Note($"{e} has no script function '{value}'"); return true;
            }
            return s.Slots.Keys.OfType<string>().FirstOrDefault(k => k.StartsWith("Input", StringComparison.Ordinal) && k.AsSpan(5).Equals(input, StringComparison.OrdinalIgnoreCase)) is { } hook && CallIf(e, hook) is false;
        }
        finally { About(before); }
    }

    /// <summary>For everybody, since a function may be bound to another entity than the one it is called for.</summary>
    (object?, object?, object?) About(SimEntity e, SimEntity? activator, SimEntity? caller)
    {
        var before = (vm.Root["owninginstance"], vm.Root["activator"], vm.Root["caller"]);
        About((Handle(e), Handle(activator), Handle(caller)));
        return before;
    }
    void About((object? Owner, object? Activator, object? Caller) x) => (vm.Root["owninginstance"], vm.Root["activator"], vm.Root["caller"]) = x;

    /// <summary>ConnectOutput.</summary>
    public void Output(SimEntity e, string output, SimEntity? activator, SimEntity? caller)
    {
        if (connected.Count == 0 || !connected.TryGetValue((e, output.ToLowerInvariant()), out var functions)) return;
        var before = About(e, activator, caller);
        foreach (var f in functions.ToList()) CallIf(e, f);
        About(before);
    }

    // ---- what scripts can use ----

    static object? At(object?[] a, int i) => Squirrel.At(a, i);
    static string S(object?[] a, int i) => At(a, i) is { } v ? Squirrel.Text(v) : "";
    static float F(object?[] a, int i, float otherwise = 0) => At(a, i) is { } v ? (float)Squirrel.Number(v) : otherwise;
    static SimEntity? E(object? v) => v is SqInstance { Host: SimEntity e } ? e : null;
    static Vector3 V(object? v) => v is SqInstance one && one.Fields.TryGetValue("x", out var x) ? new((float)Squirrel.Number(x), (float)Squirrel.Number(one.Fields["y"]), (float)Squirrel.Number(one.Fields["z"])) : throw new ScriptException($"a {Squirrel.TypeOf(v)} isn't a Vector");

    SqInstance Make(Vector3 v) { var one = new SqInstance(vectors); (one.Fields["x"], one.Fields["y"], one.Fields["z"]) = (v.X, v.Y, v.Z); return one; }

    SqInstance? Handle(SimEntity? e) => e is null ? null : handles.TryGetValue(e, out var h) ? h : handles[e] = new(entities) { Host = e };

    SqClass Vectors()
    {
        var c = new SqClass("Vector", null);
        void Add(string name, Func<Vector3, object?[], object?> run) => c.Members[name] = new SqNative(name, (self, a) => run(V(self), a));
        c.Members["constructor"] = new SqNative("constructor", (self, a) => { var f = ((SqInstance)self!).Fields; (f["x"], f["y"], f["z"]) = (F(a, 0), F(a, 1), F(a, 2)); return null; });
        Add("_add", (v, a) => Make(v + V(At(a, 0)))); Add("_sub", (v, a) => Make(v - V(At(a, 0))));
        Add("_mul", (v, a) => At(a, 0) is SqInstance ? Vector3.Dot(v, V(At(a, 0))) : Make(v * F(a, 0)));
        Add("_div", (v, a) => Make(v / F(a, 0, 1))); Add("_unm", (v, _) => Make(-v));
        Add("Length", (v, _) => v.Length()); Add("LengthSqr", (v, _) => v.LengthSquared());
        Add("Length2D", (v, _) => new Vector2(v.X, v.Y).Length()); Add("Length2DSqr", (v, _) => new Vector2(v.X, v.Y).LengthSquared());
        Add("Dot", (v, a) => Vector3.Dot(v, V(At(a, 0)))); Add("Cross", (v, a) => Make(Vector3.Cross(v, V(At(a, 0)))));
        Add("ToKVString", (v, _) => FormattableString.Invariant($"{v.X} {v.Y} {v.Z}"));
        Add("_tostring", (v, _) => FormattableString.Invariant($"(vector : ({v.X:F6}, {v.Y:F6}, {v.Z:F6}))"));
        c.Members["Norm"] = new SqNative("Norm", (self, _) =>
        {
            var v = V(self);
            var length = v.Length();
            if (length > 0) { v /= length; var f = ((SqInstance)self!).Fields; (f["x"], f["y"], f["z"]) = (v.X, v.Y, v.Z); }
            return length;
        });
        return c;
    }

    Vector3 Origin(SimEntity e) => world.Options.Place?.Invoke(e) ?? e.Vector("origin");
    Vector3 Angles(SimEntity e) => world.Options.Facing?.Invoke(e) ?? e.Vector("angles");

    void Put(SimEntity e, Vector3? origin, Vector3? angles)
    {
        if (world.Options.Put is { } put) { put(e, origin, angles); return; }
        if (origin is { } at) e.Set("origin", FormattableString.Invariant($"{at.X} {at.Y} {at.Z}"));
        if (angles is { } a) e.Set("angles", FormattableString.Invariant($"{a.X} {a.Y} {a.Z}"));
    }

    static (Vector3 Ahead, Vector3 Left, Vector3 Up) Axes(Vector3 angles)
    {
        var (p, y, r) = (angles.X * MathF.PI / 180, angles.Y * MathF.PI / 180, angles.Z * MathF.PI / 180);
        var q = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, y) * Quaternion.CreateFromAxisAngle(Vector3.UnitY, p) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, r);
        return (Vector3.Transform(Vector3.UnitX, q), Vector3.Transform(Vector3.UnitY, q), Vector3.Transform(Vector3.UnitZ, q));
    }

    SqClass Entities()
    {
        var c = new SqClass("CBaseEntity", null);
        void Add(string name, Func<SimEntity, object?[], object?> run) => c.Members[name] = new SqNative(name, (self, a) => run(E(self) ?? throw new ScriptException($"{name} needs an entity"), a));
        void Also(string name, string of) => c.Members[name] = c.Members[of];
        Add("IsValid", (e, _) => !e.Removed);
        Add("GetName", (e, _) => e.Name ?? ""); Add("GetClassname", (e, _) => e.ClassName);
        Add("GetPreTemplateName", (e, _) => (e.Name ?? "").Split('&')[0]);
        Add("entindex", (e, _) => e.Id + 1);
        Add("GetOrigin", (e, _) => Make(Origin(e))); Also("GetLocalOrigin", "GetOrigin"); Also("EyePosition", "GetOrigin");
        Add("GetCenter", (e, _) => Make(Origin(e) + (Box(e) is var (low, high) ? (low + high) / 2 : default)));
        Add("GetAngles", (e, _) => Make(Angles(e))); Also("GetLocalAngles", "GetAngles"); Also("EyeAngles", "GetAngles");
        Add("SetOrigin", (e, a) => { Put(e, V(At(a, 0)), null); return null; }); Also("SetAbsOrigin", "SetOrigin"); Also("SetLocalOrigin", "SetOrigin");
        Add("SetAngles", (e, a) => { Put(e, null, At(a, 0) is SqInstance v ? V(v) : new(F(a, 0), F(a, 1), F(a, 2))); return null; }); Also("SetLocalAngles", "SetAngles"); Also("SetAbsAngles", "SetAngles");
        Add("GetForwardVector", (e, _) => Make(Axes(Angles(e)).Ahead)); Add("GetLeftVector", (e, _) => Make(Axes(Angles(e)).Left)); Add("GetUpVector", (e, _) => Make(Axes(Angles(e)).Up));
        Add("SetForwardVector", (e, a) =>
        {
            var v = V(At(a, 0));
            Put(e, null, new(-MathF.Atan2(v.Z, new Vector2(v.X, v.Y).Length()) * 180 / MathF.PI, MathF.Atan2(v.Y, v.X) * 180 / MathF.PI, 0));
            return null;
        });
        Add("GetVelocity", (e, _) => Make(world.Options.Motion?.Invoke(e)?.Way ?? default)); Add("GetAngularVelocity", (e, _) => Make(world.Options.Motion?.Invoke(e)?.Turn ?? default));
        Add("SetVelocity", (e, a) => { world.Options.Drive?.Invoke(e, V(At(a, 0)), null); return null; }); Also("SetAbsVelocity", "SetVelocity");
        Add("SetAngularVelocity", (e, a) => { world.Options.Drive?.Invoke(e, null, At(a, 0) is SqInstance v ? V(v) : new(F(a, 0), F(a, 1), F(a, 2))); return null; });
        Add("IsPhoneUp", (_, _) => false); // INFRA's player
        Add("GetSequence", (e, _) => (e.Logic as IAnimatedLogic)?.Sequence ?? "");
        foreach (var n in new[] { "GetKeyString", "GetKeyValue" }) Add(n, (e, a) => e.Get(S(a, 0)) ?? ""); Add("GetKeyInt", (e, a) => e.Int(S(a, 0))); Add("GetKeyFloat", (e, a) => e.Float(S(a, 0)));
        Add("GetModelName", (e, _) => e.Get("model") ?? "");
        Add("GetHealth", (e, _) => e.Int("health", 100)); Add("SetHealth", (e, a) => { e.Set("health", S(a, 0)); return null; });
        Add("GetMaxHealth", (e, _) => e.Int("max_health", 100)); Add("SetMaxHealth", (e, a) => { e.Set("max_health", S(a, 0)); return null; });
        Add("GetTeam", (e, _) => e.Int("teamnumber")); Add("SetTeam", (e, a) => { e.Set("teamnumber", S(a, 0)); return null; });
        Add("IsPlayer", (e, _) => ReferenceEquals(e, world.Player) || e.ClassName == "player");
        Add("Destroy", (e, _) => { world.Remove(e); return null; });
        Add("EmitSound", (e, a) => { world.Sounds.Enqueue(new(e, "script", SoundAction.Play, S(a, 0), 1, 100, SoundRequest.NormalLevel)); return null; });
        Add("StopSound", (e, a) => { world.Sounds.Enqueue(new(e, "script", SoundAction.Stop)); return null; });
        foreach (var n in new[] { "PrecacheSoundScript", "PrecacheScriptSound", "PrecacheModel" }) Add(n, (_, _) => null);
        Add("GetSoundDuration", (_, _) => 0f);
        Add("GetScriptScope", (e, _) => scopes.GetValueOrDefault(e)); Add("ValidateScriptScope", (e, _) => { Scope(e); return true; });
        Add("GetScriptId", (e, _) => e.Get("vscripts"));
        Add("ConnectOutput", (e, a) =>
        {
            Scope(e);
            var key = (e, S(a, 0).ToLowerInvariant());
            if (!connected.TryGetValue(key, out var list)) connected[key] = list = [];
            if (!list.Contains(S(a, 1))) list.Add(S(a, 1));
            return null;
        });
        Add("DisconnectOutput", (e, a) => { if (connected.TryGetValue((e, S(a, 0).ToLowerInvariant()), out var list)) list.Remove(S(a, 1)); return null; });
        // Actors: the scene they speak in. Scenes: about themselves.
        Add("GetCurrentScene", (e, _) => Handle(world.Entities.FirstOrDefault(s => s is { Removed: false, Logic: ISceneLogic { Playing: true } scene } && scene.Speaks(e))));
        Add("IsPlayingBack", (e, _) => e.Logic is ISceneLogic { Playing: true }); Add("IsPaused", (e, _) => e.Logic is ISceneLogic { Paused: true });
        Add("EstimateLength", (e, _) => e.Logic is ISceneLogic s ? (float)s.Length : 0f); Add("FindNamedEntity", (_, a) => Handle(world.Find(S(a, 0))));
        Add("GetMoveParent", (e, _) => e.Get("parentname")?.Split(',')[0] is { Length: > 0 } p ? Handle(world.Find(p)) : null); Also("GetRootMoveParent", "GetMoveParent");
        Add("GetBoundingMins", (e, _) => Make(Box(e)?.Mins ?? new(-16))); Add("GetBoundingMaxs", (e, _) => Make(Box(e)?.Maxs ?? new(16)));
        foreach (var n in new[] { "String", "Int", "Float" }) Add($"__KeyValueFrom{n}", (e, a) => { e.Set(S(a, 0), S(a, 1)); return null; });
        Add("__KeyValueFromVector", (e, a) => { var v = V(At(a, 1)); e.Set(S(a, 0), FormattableString.Invariant($"{v.X} {v.Y} {v.Z}")); return null; });
        Add("_tostring", (e, _) => $"([{e.Id}] {e.ClassName}{(e.Name is null ? "" : $": {e.Name}")})");
        return c;

        (Vector3 Mins, Vector3 Maxs)? Box(SimEntity e) => e.Get("model") is ['*', ..] m && int.TryParse(m.AsSpan(1), out var i) ? world.Options.BrushBounds?.Invoke(i) : null;
    }

    void Engine()
    {
        void Add(string name, Func<object?[], object?> run) => vm.Root[name] = new SqNative(name, (_, a) => run(a));
        static IoValue Value(object? v) => v is null || v is string { Length: 0 } ? IoValue.Void : IoValue.String(Squirrel.Text(v));

        vm.Root["Vector"] = vectors;
        vm.Root["CBaseEntity"] = entities;
        foreach (var name in new[] { "print", "error" }) vm.Root[name + "l"] = vm.Root[name];
        foreach (var name in new[] { "printl", "Msg", "Warning", "DevMsg" }) vm.Root[name] = vm.Root["print"];
        Add("Time", _ => (float)world.Time); Add("FrameTime", _ => 1 / 60f);
        Add("GetMapName", _ => MapName);
        Add("GetPlayer", _ => Handle(world.Player)); Add("GetListenServerHost", _ => Handle(world.Player));
        Add("RandomInt", a => { int low = (int)F(a, 0), high = (int)F(a, 1); return high <= low ? low : (int)world.Random.NextInt64(low, (long)high + 1); });
        Add("RandomFloat", a => a.Length == 0 ? (float)world.Random.NextDouble() : float.Lerp(F(a, 0), F(a, 1), (float)world.Random.NextDouble()));
        // init.nut: EntFire(target, action, value = null, delay = 0.0, activator = null).
        Add("EntFire", a => { world.AddEvent(S(a, 0), S(a, 1), Value(At(a, 2)), Math.Max(0, F(a, 3)), E(At(a, 4)) ?? world.Player, E(At(a, 5))); return null; });
        vm.Root["DoEntFire"] = vm.Root["EntFire"];
        Add("EntFireByHandle", a =>
        {
            if (E(At(a, 0)) is { } e) world.AddEvent(e, S(a, 1), Value(At(a, 2)), Math.Max(0, F(a, 3)), E(At(a, 4)), E(At(a, 5))); else Note("a script fires an input at nothing");
            return null;
        });
        foreach (var name in new[] { "IncludeScript", "DoIncludeScript" })
            vm.Root[name] = new SqNative(name, (self, a) => Include(S(a, 0), At(a, 1) as SqTable ?? self as SqTable ?? vm.Root, "a script"));
        var load = world.Options.Load;
        Add("WasLoadGame", _ => load == MapLoadKind.LoadGame); Add("WasTransition", _ => load == MapLoadKind.Transition); Add("WasNewGame", _ => load == MapLoadKind.NewGame);
        Add("GetSaveVersion", _ => ""); Add("RecordAchievementEvent", _ => null);
        Add("GetGlobalState", a => world.Globals.TryGetValue(S(a, 0), out var on) ? on ? 1 : 0 : -1); Add("GetGlobalCounter", a => world.GlobalCounters.GetValueOrDefault(S(a, 0)));
        Add("UniqueString", a => $"{S(a, 0)}{++unique}"); vm.Root["DoUniqueString"] = vm.Root["UniqueString"];
        Add("IsMultiplayer", _ => false); Add("IsServer", _ => true); Add("IsClient", _ => false); Add("IsDedicatedServer", _ => false); Add("GetDeveloperLevel", _ => 0); Add("LoopSinglePlayerMaps", _ => false);
        // They would do something to the computer or the game's own screen.
        foreach (var name in new[] { "SendToConsole", "SendToConsoleServer", "ShowMessage", "ScriptShowHudMessageAll", "DebugDrawLine", "DebugDrawBox", "DebugDrawText", "DebugDrawClear", "DebugDrawCircle" })
            Add(name, a => { if (name.StartsWith("SendTo", StringComparison.Ordinal)) Note($"a script wants to type '{S(a, 0).Split(' ')[0]}' into the console; it can't"); return null; });
        Add("CreateSceneEntity", a => Handle(world.Create([new("classname", "logic_choreographed_scene"), new("targetname", $"script_scene_{++unique}"), new("SceneFile", S(a, 0))])));
        Add("PrecacheSoundScript", _ => null); Add("PrecacheModel", _ => null);

        var all = new SqClass("CEntities", null);
        vm.Root["Entities"] = new SqInstance(all) { Host = this };
        void Find(string name, Func<object?[], IEnumerable<SimEntity>> which) => all.Members[name] = new SqNative(name, (_, a) => Handle(After(which(a), E(At(a, 0)))));
        void Nearest(string name, Func<object?[], IEnumerable<SimEntity>> which) => all.Members[name] = new SqNative(name, (_, a) =>
        {
            var (at, far) = (V(At(a, 1)), F(a, 2));
            return Handle(which(a).Where(e => far <= 0 || Vector3.Distance(Origin(e), at) <= far).MinBy(e => Vector3.Distance(Origin(e), at)));
        });
        IEnumerable<SimEntity> There() => world.Entities.Where(e => !e.Removed);
        // The first argument says after which one to look on.
        static SimEntity? After(IEnumerable<SimEntity> found, SimEntity? last) => last is null ? found.FirstOrDefault() : found.FirstOrDefault(e => e.Id > last.Id);
        IEnumerable<SimEntity> Named(string name) => name.StartsWith('!') ? world.Find(name, world.Player, null) : world.Find(name, null, null);
        IEnumerable<SimEntity> Kind(string name) => (name == "player" ? [world.Player] : Array.Empty<SimEntity>()).Concat(There().Where(e => SourceEntities.EntityTarget.NamesMatch(name, e.ClassName)));
        all.Members["CreateByClassname"] = new SqNative("CreateByClassname", (_, a) => Handle(world.Create([new("classname", S(a, 0))], spawn: false)));
        all.Members["First"] = new SqNative("First", (_, _) => Handle(There().FirstOrDefault()));
        Find("Next", _ => There());
        Find("FindByName", a => Named(S(a, 1))); Find("FindByClassname", a => Kind(S(a, 1)));
        Find("FindByModel", a => There().Where(e => S(a, 1).Equals(e.Get("model"), StringComparison.OrdinalIgnoreCase)));
        Find("FindByTarget", a => There().Where(e => S(a, 1).Equals(e.Get("target"), StringComparison.OrdinalIgnoreCase)));
        Find("FindInSphere", a => There().Where(e => Vector3.Distance(Origin(e), V(At(a, 1))) <= F(a, 2)));
        Find("FindByNameWithin", a => Named(S(a, 1)).Where(e => Vector3.Distance(Origin(e), V(At(a, 2))) <= F(a, 3)));
        Find("FindByClassnameWithin", a => Kind(S(a, 1)).Where(e => Vector3.Distance(Origin(e), V(At(a, 2))) <= F(a, 3)));
        Nearest("FindByNameNearest", a => Named(S(a, 0))); Nearest("FindByClassnameNearest", a => Kind(S(a, 0)));
    }
}
