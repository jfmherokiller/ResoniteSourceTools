using System.Numerics;

namespace SourceFormats.Models;

/// <summary>mstudioeyeball_t: places in <see cref="Bone"/>'s space. <see cref="Scale"/> is textures per unit, <see cref="Outward"/> how far an eye turns to its side.</summary>
public sealed record StudioEyeball(int Bone, Vector3 Origin, float Outward, float Radius, Vector3 Up, Vector3 Forward, float Scale)
{
    /// <summary>Flexes for the lid raised, neutral and lowered, and how high it is then.</summary>
    public int[] UpperFlexes { get; init; } = [];
    public int[] LowerFlexes { get; init; } = [];
    public Vector3 UpperTargets { get; init; }
    public Vector3 LowerTargets { get; init; }
    /// <summary>Flexes that take the height of the lids.</summary>
    public int UpperLid { get; init; } = -1;
    public int LowerLid { get; init; } = -1;
    /// <summary>m_bNonFACS: the lids are ordinary flexes.</summary>
    public bool NoLids { get; init; }
}

/// <summary>
/// The engine draws irises by projecting them onto the eyeball from the front (shaders "eyes" and "eyerefract"), so that eyes can turn. Here they look straight ahead, and
/// the projection becomes the eyeball's texture coordinates: half size around the middle, so a texture covers half an iris texture more on every side, as eyerefract's do.
/// </summary>
public sealed class EyeProjection
{
    readonly Vector3 origin, right, up;
    readonly float scale;

    public EyeProjection(StudioModel model, StudioEyeball eye)
    {
        Matrix4x4.Invert(model.Bones[eye.Bone].PoseToBone, out var place);
        origin = Vector3.Transform(eye.Origin, place);
        var forward = Vector3.Normalize(Vector3.TransformNormal(eye.Forward, place));
        var above = Vector3.TransformNormal(eye.Up, place);
        forward = Vector3.Normalize(forward + eye.Outward * Vector3.Normalize(Vector3.Cross(forward, above)));
        right = Vector3.Normalize(Vector3.Cross(forward, above));
        up = Vector3.Cross(right, forward);
        Forward = forward;
        scale = eye.Scale;
    }

    public Vector3 Forward { get; }

    /// <summary>For a vertex in the bind pose. 0.5, 0.5 is the pupil; the iris texture covers 0.25 to 0.75.</summary>
    public Vector2 Map(Vector3 p) => new(0.5f - 0.5f * scale * Vector3.Dot(p - origin, right), 0.5f - 0.5f * scale * Vector3.Dot(p - origin, up));

    /// <summary>The eyeball of a mesh, or null when it isn't one.</summary>
    public static EyeProjection? Of(StudioModel model, StudioSubModel part, StudioMesh mesh) =>
        mesh.MaterialType == 1 && mesh.MaterialParam >= 0 && mesh.MaterialParam < part.Eyeballs.Count && part.Eyeballs[mesh.MaterialParam] is { Scale: > 0 and < 1000 } eye
            && eye.Bone >= 0 && eye.Bone < model.Bones.Count && eye.Forward.LengthSquared() > 0.1f && eye.Up.LengthSquared() > 0.1f && Matrix4x4.Invert(model.Bones[eye.Bone].PoseToBone, out _) ? new(model, eye) : null;
}
