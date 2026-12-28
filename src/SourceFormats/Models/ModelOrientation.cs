using System.Numerics;

namespace SourceFormats.Models;

/// <summary>
/// How the engine's default pose (virtual sequence 0, frame 0: what CBaseAnimating and hlmv draw before anything picks a sequence) moves the
/// whole model relative to its bind pose, measured on bone 0 (studiomdl always writes a root there). <see cref="Correction"/> is that rigid
/// move in Source model space (row-vector: v' = v × Correction); <see cref="TiltDegrees"/> is how far it tips the model's up axis (+Z).
/// </summary>
/// <remarks>
/// Tilts are bimodal across 7 installed games (~24.5k files under 1°, ~4.8k at 80-100°, 10 between 30° and 60°). Most files keep a Z-up bind
/// pose and sequence 0 at most turns them about Z (HL2 Alyx: 90° yaw, 0° tilt). SFM's TF2 players and cosmetics keep the Maya Y-up reference pose
/// and their "ref" sequence tips them 90° upright; the tipped box matches studiohdr hull_min/max in &gt; 99% of tilted files.
/// See docs/engine-branches.md (MDL, bind pose frame).
/// </remarks>
public sealed record ModelOrientation(string Sequence, Matrix4x4 Correction, float TiltDegrees)
{
    /// <summary>Tilts above this mean the bind pose isn't Z-up; smaller ones are a sequence leaning the model (left alone).</summary>
    public const float UprightToleranceDegrees = 45;

    public bool TiltsUp => TiltDegrees > UprightToleranceDegrees;

    /// <summary>
    /// Measures sequence 0 of <paramref name="set"/>. Null when the model has no bones or sequences, or sequence 0 can't be sampled (delta,
    /// FRAMEANIM, bad references): the bind pose is then the only pose available.
    /// </summary>
    public static ModelOrientation? Measure(ModelAnimations set)
    {
        var bones = set.Root.Bones;
        if (bones.Count == 0 || set.Sequences.Count == 0) return null;
        var vs = set.Sequences[0];
        BonePose pose;
        try { pose = set.Sample(vs).Frames[0][0]; }
        catch (Exception e) when (e is InvalidDataException or UnsupportedAnimationException or ArgumentOutOfRangeException) { return null; }
        var bind = Matrix(bones[0].Position, bones[0].Rotation);
        if (!Matrix4x4.Invert(bind, out var inverse)) return null;
        var correction = inverse * Matrix(pose.Position, pose.Rotation);
        var up = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitZ, correction));
        var tilt = MathF.Acos(Math.Clamp(up.Z, -1, 1)) * 180 / MathF.PI;
        return float.IsFinite(tilt) ? new ModelOrientation(vs.Name, correction, tilt) : null;
    }

    static Matrix4x4 Matrix(Vector3 position, Quaternion rotation) =>
        Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(rotation)) * Matrix4x4.CreateTranslation(position);
}
