using System.Numerics;
using SourcePack.Base;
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
    public sealed record View(int Player, bool On, int Camera = -1, int E = -1, string? Point = null, float[]? At = null, float[]? Turn = null, float[]? Map = null, float[]? MapTurn = null, ViewTarget? Look = null, bool Snap = false, float Fov = 0, bool Hold = false);
    /// <summary>What a view looks at: a point of an entity's model, if it has that, else a place on the map.</summary>
    public sealed record ViewTarget(int E, string? Point, float[] Map);

    const float FaceHeight = 64, ViewNews = 0.05f;
    readonly Dictionary<Tracked, string> pinned = [];
    List<(SimEntity E, IViewLogic Logic)>? views;
    readonly Dictionary<int, (View View, string Key)> viewing = [];

    void UpdateViews(Output o)
    {
        views ??= [.. world.Entities.Where(e => e.Logic is IViewLogic).Select(e => (e, (IViewLogic)e.Logic!))];
        if (views.Count == 0) return;
        foreach (var (id, who) in players)
        {
            var (e, logic) = views.FirstOrDefault(v => v.Logic.On && !v.E.Removed && ReferenceEquals(v.Logic.Viewer ?? world.Player, who));
            if (e is null)
            {
                if (viewing.Remove(id, out var was)) { o.Views.Add(new(id, false)); o.Log.Add($"player {id} sees through their own eyes again, after {was.View.Camera}"); }
                continue;
            }
            var view = Seen(id, e, logic);
            var key = string.Join(' ', new[] { view.Camera, view.E, view.Look?.E ?? -2 }) + $" {view.Point} {view.Look?.Point} {view.Hold} {view.Fov:0}";
            var old = viewing.TryGetValue(id, out var last) ? last.View : null;
            if (old is null || old.Camera != view.Camera) o.Log.Add($"player {id} sees through {e.Source} at {At(new(view.Map![0], view.Map[1], view.Map[2]))}{(view.E >= 0 ? $", on {Called(view.E)}{(view.Point is null ? "" : $" at '{view.Point}'")}" : "")}{(logic.LookAt is { } to ? $", looking at {to}{(logic.LookPoint is { } p ? $" '{p}'" : "")}" : "")}");
            if (old is not null && last.Key == key && Same(old.Map!, view.Map!, ViewNews) && Same(old.MapTurn!, view.MapTurn!, 0.0005f) && (view.Look is null || Same(old.Look!.Map, view.Look.Map, 0.5f))) continue;
            viewing[id] = (view, key);
            o.Views.Add(view);
        }
        foreach (var gone in viewing.Keys.Where(k => !players.ContainsKey(k)).ToList()) viewing.Remove(gone);

        static bool Same(float[] a, float[] b, float by) { for (var i = 0; i < a.Length; i++) if (MathF.Abs(a[i] - b[i]) > by) return false; return true; }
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
        if (pinned.TryGetValue(t, out var point) && t.Parent is { Sim.Source: { } on })
        {
            var (there, facing) = Now(t.Parent);
            return new(id, true, e.Source.Index, on.Index, point, [0, 0, 0], [0, 0, 0, 1], Three(there), Four(facing), look, logic.Snaps, logic.Fov, logic.Holds);
        }
        var place = Whereabouts(e, Vector3.Transform(logic.Offset, Quaternion.Conjugate(Rotation(t.Angles))), Quaternion.Identity);
        return new(id, true, e.Source.Index, place.E, null, Three(place.At), Four(place.Turn), Three(place.Map), Four(place.MapTurn), look, logic.Snaps, logic.Fov, logic.Holds);
    }
}
