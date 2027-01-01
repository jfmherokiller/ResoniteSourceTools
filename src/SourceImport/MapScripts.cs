using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using SourceEntities;
using SourceFormats;
using SourceFs;
using SourcePack.Base;
using SourcePacks.Logic;
using SourcePacks.Script;

namespace SourceImport;

/// <summary>The VScript files a map's entities run, with those they include, by name under scripts/vscripts.</summary>
public static partial class MapScripts
{
    const string Folder = "scripts/vscripts/";
    const int MostBytes = 4 << 20, MostFiles = 300;

    // Written by hand in many ways: IncludeScript("a/b"), DoIncludeScript( "a/b.nut", getroottable() ).
    [GeneratedRegex(@"IncludeScript\s*\(\s*(?:""|'')([^""']+)", RegexOptions.IgnoreCase)]
    private static partial Regex Include();

    public static Dictionary<string, string> Read(EntityLump lump, MountedFileSystem fs, GapList? gaps, out IReadOnlyList<string> missing)
    {
        var scripts = new Dictionary<string, string>(StringComparer.Ordinal);
        var (lacking, wanted, bytes) = (new List<string>(), new Queue<string>(), 0);
        var asked = new HashSet<string>(StringComparer.Ordinal);
        void Want(string name) { if (name.Trim().Length > 0 && ScriptHost.FileOf(name) is var f && !f.Contains("..", StringComparison.Ordinal) && asked.Add(f)) wanted.Enqueue(f); }
        void Look(string text) { foreach (Match m in Include().Matches(text)) Want(m.Groups[1].Value); }
        foreach (var e in lump.Entities)
        {
            foreach (var name in (e.Get("vscripts") ?? "").Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries)) Want(name);
            foreach (var o in e.Outputs)
                if (o.Input.Equals("RunScriptFile", StringComparison.OrdinalIgnoreCase)) Want(o.Parameter);
                else if (o.Input.Equals("RunScriptCode", StringComparison.OrdinalIgnoreCase)) Look(o.Parameter);
        }
        if (wanted.Count == 0) { missing = []; return scripts; }
        // The game's own, run before any of the map's; it's no news when there is none.
        foreach (var own in new[] { "mapspawn.nut" }) if (Load(own) is { } first) { scripts[own] = first; Look(first); }
        while (wanted.TryDequeue(out var file) && scripts.Count < MostFiles)
        {
            if (Load(file) is not { } text) { lacking.Add(file); continue; }
            if ((bytes += text.Length) > MostBytes) { lacking.Add($"{file} (too much script)"); break; }
            scripts[file] = text;
            gaps?.Add("script", file, "read; here so that it can be checked", Folder + file);
            Look(text);
        }
        missing = lacking;
        return scripts;

        string? Load(string file)
        {
            using var s = fs.Open(Folder + file);
            if (s is null) return null;
            using var r = new StreamReader(s, Encoding.Latin1);
            return r.ReadToEnd();
        }
    }

    [GeneratedRegex(@"(?:EmitSound|PrecacheSoundScript|PrecacheScriptSound)\s*\(\s*""([^""]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex Sound();
    public static IEnumerable<string> Sounds(IEnumerable<string> scripts) => scripts.SelectMany(s => Sound().Matches(s).Select(m => m.Groups[1].Value));

    [GeneratedRegex(@"CreateSceneEntity\s*\(\s*""([^""]+\.vcd)""", RegexOptions.IgnoreCase)]
    private static partial Regex Scene();

    const int MostScenes = 200;

    /// <summary>
    /// Scenes the scripts make as they are read (Portal 2's glados.nut has tables of them, some for one map only, so they have to be run to know). A script that makes
    /// hundreds only gets the first: each brings its voice lines along.
    /// </summary>
    public static IReadOnlyList<string> Scenes(EntityLump lump, SourcePacks.PackSet packs, MountedFileSystem fs, string map, GapList? gaps)
    {
        var scripts = Read(lump, fs, null, out _);
        if (!scripts.Values.Any(s => s.Contains("CreateSceneEntity", StringComparison.Ordinal))) return [];
        var world = new LogicWorld(lump, packs, new LogicOptions { Script = scripts.GetValueOrDefault, MapName = map }); // never started
        world.Scripts!.Begin();
        foreach (var e in world.Entities.ToList()) world.Scripts.Spawn(e);
        // Those a script only makes when it is told to; not where the tables are for the whole game.
        var said = scripts.Values.SelectMany(s => Scene().Matches(s).Select(m => m.Groups[1].Value)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var all = world.Entities.Where(e => e.Source is null && e.ClassName == "logic_choreographed_scene").Select(e => e.Get("SceneFile")).OfType<string>().Where(n => n.Length > 0).Concat(said.Count <= MostScenes ? said : []).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (all.Count > MostScenes) gaps?.Add("script", "too many scenes", all.Count - MostScenes, $"{map}: scripts make {all.Count} scenes, the first {MostScenes} are taken along");
        return [.. all.Take(MostScenes)];
    }
}

public sealed partial class MapLogic
{
    /// <summary>What scripts want to know and do about places. In the entity's parent's space if they ask for that.</summary>
    Vector3 PlaceOf(SimEntity e) => e.Source is { } s && tracked.TryGetValue(s.Index, out var t) ? Now(t).At : e.Vector("origin");

    Vector3 FacingOf(SimEntity e)
    {
        if (e.Source is not { } s || !tracked.TryGetValue(s.Index, out var t)) return e.Vector("angles");
        // Scripts count with the numbers they gave and with those of what turns about one axis: not with any other that mean the same.
        if (t.Parent is null && e.Logic is RotatingLogic r) return t.Angles + TurnsAbout(e) * (float)r.Angle;
        if (t.Parent is null && t.Told is { } given) return given;
        return Now(t).Turn is var turn && turn == Rotation(t.Angles) ? t.Angles : ToAngles(turn);
    }

    // bmodels.cpp: 4 = roll, 8 = pitch, else yaw; as (pitch, yaw, roll).
    static Vector3 TurnsAbout(SimEntity e) => e.HasSpawnFlag(4) ? Vector3.UnitZ : e.HasSpawnFlag(8) ? Vector3.UnitX : Vector3.UnitY;

    /// <summary>SetOrigin, SetAngles.</summary>
    void Put(SimEntity e, Vector3? origin, Vector3? angles)
    {
        if (!(origin is null || Sane(origin.Value)) || !(angles is null || Sane(angles.Value))) return;
        if (ReferenceEquals(e, world.Player) || e.ClassName == "player")
        {
            world.Teleports.Enqueue((e, origin ?? e.Vector("origin"), angles));
            return;
        }
        if (e.Source is not { } s || !tracked.TryGetValue(s.Index, out var t))
        {
            if (origin is { } at) e.Set("origin", FormattableString.Invariant($"{at.X} {at.Y} {at.Z}"));
            if (angles is { } a) e.Set("angles", FormattableString.Invariant($"{a.X} {a.Y} {a.Z}"));
            return;
        }
        if (e.Logic is ICharacterLogic c)
        {
            c.Place(origin is { } to ? Uncarried(t.Parent, to, Quaternion.Identity).At : c.Position, angles?.Y ?? c.Yaw);
            return;
        }
        if (loose.TryGetValue(t, out var l) && physics is not null)
        {
            var (at, was) = physics.Where(l.Body);
            (at, was) = (origin ?? at, angles is { } a ? Rotation(a) : was);
            physics.Put(l.Body, at, was);
            l.Pose = Posed(t, at, was); // or a blast at the old place right after still gets it
            return;
        }
        if (origin is null && e.Logic is RotatingLogic r && t.Parent is null) { r.TurnTo(Vector3.Dot(angles!.Value - t.Angles, TurnsAbout(e))); return; }
        var now = Now(t);
        var (place, turn) = Uncarried(t.Parent, origin ?? now.At, angles is { } x ? Rotation(x) : now.Turn);
        t.Under = t.Moves ? Raw(t) : null;
        t.Set = Pose.Rest with { Offset = place - t.Origin, Turn = Quaternion.Normalize(turn * Quaternion.Conjugate(Rotation(t.Angles))) };
        t.Put = true;
        if (angles is { } told) t.Told = told;
        if (!watched.Contains(t)) watched.Add(t); // a mark or a light that something hangs on
    }

    (Vector3, Vector3)? MotionOf(SimEntity e)
    {
        if (e.Source is not { } s || !tracked.TryGetValue(s.Index, out var t)) return null;
        if (loose.TryGetValue(t, out var l)) return physics?.Motion(l.Body);
        return e.Logic switch
        {
            RotatingLogic r when TurnsAbout(e) is var a => (default, new Vector3(a.Z, a.X, a.Y) * r.Speed), // (pitch, yaw, roll) turn about y, z and x
            TrackTrainLogic { Speed: not 0, Position: { } at } train when train.Ahead(16) is { } ahead && ahead != at => (Vector3.Normalize(ahead - at) * (float)train.Speed, default),
            _ => null,
        };
    }

    void Drive(SimEntity e, Vector3? way, Vector3? turn)
    {
        if (!(way is null || Sane(way.Value)) || !(turn is null || Sane(turn.Value))) return;
        if (e.Source is { } s && tracked.TryGetValue(s.Index, out var t) && loose.TryGetValue(t, out var l)) physics?.Move(l.Body, way, turn);
    }

    static bool Sane(Vector3 v) => float.IsFinite(v.X + v.Y + v.Z) && v.Length() < 1e6f;

    /// <summary>(pitch, yaw, roll) of a turn.</summary>
    internal static Vector3 ToAngles(Quaternion q)
    {
        var (ahead, left, up) = (Vector3.Transform(Vector3.UnitX, q), Vector3.Transform(Vector3.UnitY, q), Vector3.Transform(Vector3.UnitZ, q));
        var flat = MathF.Sqrt(ahead.X * ahead.X + ahead.Y * ahead.Y);
        const float Degrees = 180 / MathF.PI;
        return flat > 0.001f ? new(MathF.Atan2(-ahead.Z, flat) * Degrees, MathF.Atan2(ahead.Y, ahead.X) * Degrees, MathF.Atan2(left.Z, up.Z) * Degrees)
            : new(MathF.Atan2(-ahead.Z, flat) * Degrees, MathF.Atan2(-left.X, left.Y) * Degrees, 0);
    }
}
