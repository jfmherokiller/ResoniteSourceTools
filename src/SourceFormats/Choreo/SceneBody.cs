using System.Numerics;

namespace SourceFormats.Choreo;

/// <summary>What one person's body does in a scene: whole sequences and gestures that hold some of the bones, in the order they lie on each other, and how the head turns.</summary>
/// <param name="Layers">Events "sequence" and "gesture".</param>
/// <param name="Head">Pitch (down), yaw (left) and roll in degrees, 30 times a second; empty = it doesn't.</param>
public sealed record SceneBody(float Seconds, ChoreoEvent[] Layers, Vector3[] Head)
{
    const int Rate = 30;

    /// <summary>Null = nothing to do for the body.</summary>
    public static SceneBody? Of(ChoreoScene scene, string actor)
    {
        var mine = scene.Events.Where(e => e.Actor.Equals(actor, StringComparison.OrdinalIgnoreCase) && e.End > e.Start).ToList();
        // Faceposer's "posture" events and "NULL" hold nothing.
        ChoreoEvent[] layers = [.. mine.Where(e => e.Type is "sequence" or "gesture" && e.Param.Length > 0 && !e.Param.Equals("NULL", StringComparison.OrdinalIgnoreCase))];
        var curves = mine.SelectMany(e => e.Tracks.Select(t => (Event: e, Track: t, Axis: t.Name.ToLowerInvariant() switch { "head_updown" => 0, "head_rightleft" => 1, "head_tilt" => 2, _ => -1 })))
            .Where(c => c.Axis >= 0 && c.Track.Balance is null).ToList();
        if (layers.Length == 0 && curves.Count == 0) return null;
        var seconds = layers.Select(l => l.End).Concat(curves.Select(c => c.Event.End)).Max() + 0.5f;
        if (seconds > 1200) return null;
        var head = new Vector3[curves.Count == 0 ? 0 : (int)MathF.Ceiling(seconds * Rate) + 1];
        Vector3 now = default;
        for (var f = 0; f < head.Length; f++)
        {
            var t = (float)f / Rate;
            now *= 0.9f; // the engine lets go by 0.95 a frame at 60
            foreach (var (e, track, axis) in curves)
            {
                if (t < e.Start || t > e.End) continue;
                float at = t - e.Start, length = e.End - e.Start, share = ChoreoTrack.Intensity(e.Ramp, at, length);
                now[axis] = now[axis] * (1 - share) + track.At(at, length) * share;
            }
            head[f] = f == head.Length - 1 ? default : now;
        }
        return new(seconds, layers, head.Any(h => h.LengthSquared() > 0.25f) ? head : []);
    }
}
