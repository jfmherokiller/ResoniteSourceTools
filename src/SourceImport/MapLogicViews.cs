using System.Numerics;
using SourcePack.Base;
using SourcePack.HalfLife2;
using SourcePacks.Logic;

namespace SourceImport;

// Cameras that show somebody the map from somewhere else (point_viewcontrol). The logic says where they are and what they hang on or look at; animated bones only the host knows.
public sealed partial class MapLogic
{
    /// <summary>Where somebody sees the map from. Comes again whenever something about it changes.</summary>
    /// <param name="On">False = from their own eyes again; the rest doesn't matter then.</param>
    /// <param name="Camera">The entity; another one is a cut, not a move.</param>
    /// <param name="E">As in <see cref="Effect"/>: what it hangs on and where on that, or -1 and the place on the map. At a <paramref name="Point"/> it is exactly there and faces as that does.</param>
    /// <param name="Snap">It looks at <paramref name="Look"/> from the start, instead of turning there slowly.</param>
    /// <param name="Hold">They can't walk meanwhile.</param>
    public sealed record View(int Player, bool On, int Camera = -1, int E = -1, string? Point = null, float[]? At = null, float[]? Turn = null, float[]? Map = null, float[]? MapTurn = null, ViewTarget? Look = null, bool Snap = false, float Fov = 0, bool Hold = false)
    {
        /// <summary>Degrees across that an env_zoom asks for right now; 0 = none does.</summary>
        public float Zoom { get; init; }
        public Second? Second { get; init; }
    }
    /// <summary>script_intro: another camera's picture, added to this one.</summary>
    /// <param name="Map">Where it is; null = that picture is black.</param>
    /// <param name="Mix">How much shows of the second picture and of the first, and how much of the first is without colours and turned into a negative.</param>
    /// <param name="Fade">Red, green, blue (sRGB) and how much of it covers everything.</param>
    public sealed record Second(float[]? Map, float[]? Turn, float Fov, float[] Mix, float[] Fade);
    /// <summary>What a view looks at: a point of an entity's model, if it has that, else a place on the map.</summary>
    public sealed record ViewTarget(int E, string? Point, float[] Map);

    const float FaceHeight = 64, ViewNews = 0.05f;
    readonly Dictionary<Tracked, string> pinned = [];
    List<(SimEntity E, IViewLogic Logic)>? views;
    readonly Dictionary<int, (View View, string Key)> viewing = [];
    List<ScriptIntroLogic>? intros;
    bool zooms;
    /// <summary>What a camera rides on that everybody looks through: it has to turn smoothly.</summary>
    readonly HashSet<Tracked> steady = [];
    SimEntity? second;

    void UpdateViews(Output o)
    {
        views ??= [.. world.Entities.Where(e => e.Logic is IViewLogic).Select(e => (e, (IViewLogic)e.Logic!))];
        if (views.Count == 0) return;
        if (intros is null) (intros, zooms) = ([.. world.Entities.Select(e => e.Logic).OfType<ScriptIntroLogic>()], world.Entities.Any(e => e.Logic is ZoomLogic));
        var intro = intros.Find(i => i.Active && !i.Self.Removed);
        foreach (var (id, who) in players)
        {
            var (e, logic) = views.FirstOrDefault(v => v.Logic.On && !v.E.Removed && ReferenceEquals(v.Logic.Viewer ?? world.Player, who));
            if (e is null)
            {
                if (viewing.Remove(id, out var was) && intro is not null && intro.Fade > 0.05f) o.Veils.Add(new(id, Three(intro.FadeColor), [[0.4f, intro.Fade, intro.Fade], [0.6f, intro.Fade, 0]])); // the rest of its fade
                if (was.View is not null) { o.Views.Add(new(id, false)); o.Log.Add($"player {id} sees through their own eyes again, after {was.View.Camera}"); }
                continue;
            }
            var view = Seen(id, e, logic) with { Zoom = zooms ? ZoomLogic.Of(world) ?? 0 : 0, Second = intro is null ? null : SecondOf(intro, o) };
            var key = string.Join(' ', new[] { view.Camera, view.E, view.Look?.E ?? -2 }) + $" {view.Point} {view.Look?.Point} {view.Hold} {view.Fov:0}";
            var old = viewing.TryGetValue(id, out var last) ? last.View : null;
            if (old is null || old.Camera != view.Camera) o.Log.Add($"player {id} sees through {e.Source} at {At(new(view.Map![0], view.Map[1], view.Map[2]))}{(view.E >= 0 ? $", on {Called(view.E)}{(view.Point is null ? "" : $" at '{view.Point}'")}" : "")}{(logic.LookAt is { } to ? $", looking at {to}{(logic.LookPoint is { } p ? $" '{p}'" : "")}" : "")}");
            if (old is not null && last.Key == key && Same(old.Map!, view.Map!, ViewNews) && Same(old.MapTurn!, view.MapTurn!, 0.0005f) && MathF.Abs(old.Zoom - view.Zoom) < 0.01f && Alike(old.Second, view.Second) && (view.Look is null || Same(old.Look!.Map, view.Look.Map, 0.5f))) continue;
            viewing[id] = (view, key);
            o.Views.Add(view);
        }
        foreach (var gone in viewing.Keys.Where(k => !players.ContainsKey(k)).ToList()) viewing.Remove(gone);

        static bool Alike(Second? a, Second? b) => a is null || b is null ? a == b : (a.Map is null) == (b.Map is null) && (a.Map is null || Same(a.Map, b.Map!, ViewNews) && Same(a.Turn!, b.Turn!, 0.0002f))
            && MathF.Abs(a.Fov - b.Fov) < 0.01f && Same(a.Mix, b.Mix, 0.003f) && Same(a.Fade, b.Fade, 0.003f);
        static bool Same(float[] a, float[] b, float by) { for (var i = 0; i < a.Length; i++) if (MathF.Abs(a[i] - b[i]) > by) return false; return true; }
    }

    readonly Dictionary<int, Vector3> inPod = [];

    /// <summary>Whoever is carried in something is where that is, not where they stood when they got in: the pods of Half-Life 2 go through triggers.</summary>
    Input WithRiders(Input input)
    {
        inPod.Clear();
        foreach (var (id, seen) in viewing)
            if (tracked.TryGetValue(seen.View.Camera, out var t) && !t.Sim.Removed && t.Sim.Logic is IViewLogic { On: true, EyePoint: not null } on)
                inPod[id] = Array.Find(input.Riders, r => (int)r[0] == id) is { Length: >= 4 } r ? new Vector3(r[1], r[2], r[3]) - on.Offset : Now(t).At;
        return inPod.Count == 0 ? input : input with { Players = [.. input.Players.Select(p => inPod.TryGetValue((int)p[0], out var at) ? (float[])[p[0], at.X, at.Y, at.Z, .. p[4..]] : p)] };
    }

    Second SecondOf(ScriptIntroLogic intro, Output o)
    {
        float[]? at = null, turn = null;
        if (intro.Camera is { Removed: false, Source: { } source } on && tracked.TryGetValue(source.Index, out var t))
        {
            if (second != on)
            {
                second = on;
                steady.Clear();
                steady.UnionWith(Chain(t));
                o.Log.Add($"{intro.Self.Source} lays what {source} sees over it");
            }
            var (place, facing) = Now(t);
            (at, turn) = (Three(place), [facing.X, facing.Y, facing.Z, facing.W]);
        }
        var m = intro.Mix;
        return new(at, turn, intro.Fov, [m.Scene, m.Front, m.Grey, m.Inverted], [.. Three(intro.FadeColor), intro.Fade]);
    }

    View Seen(int id, SimEntity e, IViewLogic logic)
    {
        static float[] Four(Quaternion q) => [q.X, q.Y, q.Z, q.W];
        ViewTarget? look = null;
        if (logic.LookAt is { Removed: false } to)
        {
            var person = to.Logic is ICharacterLogic || ReferenceEquals(to, world.Player) || to.ClassName == "player";
            look = new(to.Source is { } s ? s.Index : -1, logic.LookPoint?.ToLowerInvariant(), Three(PlaceOf(to) + (person ? new Vector3(0, 0, FaceHeight) : default)));
        }
        if (logic.Flight is var (at, turn)) return new(id, true, e.Source!.Index, Map: Three(at), MapTurn: Four(turn), Look: look, Snap: logic.Snaps, Fov: logic.Fov, Hold: logic.Holds) { At = [0, 0, 0], Turn = [0, 0, 0, 1] };
        var t = tracked[e.Source!.Index];
        if (logic.EyePoint is { } eye)
        {
            // Off the model's own point, which is somewhere above its feet, when the host can't tell.
            var (own, itsTurn) = Now(t);
            return new(id, true, e.Source.Index, e.Source.Index, eye, Three(logic.Offset), [0, 0, 0, 1], Three(own + Vector3.Transform(logic.Offset, itsTurn)), Four(itsTurn), look, logic.Snaps, logic.Fov, logic.Holds);
        }
        if (pinned.TryGetValue(t, out var point) && t.Parent is { Sim.Source: { } on })
        {
            var (there, facing) = Now(t.Parent);
            return new(id, true, e.Source.Index, on.Index, point, [0, 0, 0], [0, 0, 0, 1], Three(there), Four(facing), look, logic.Snaps, logic.Fov, logic.Holds);
        }
        var place = Whereabouts(e, Vector3.Transform(logic.Offset, Quaternion.Conjugate(Rotation(t.Angles))), Quaternion.Identity);
        return new(id, true, e.Source.Index, place.E, null, Three(place.At), Four(place.Turn), Three(place.Map), Four(place.MapTurn), look, logic.Snaps, logic.Fov, logic.Holds);
    }
}
