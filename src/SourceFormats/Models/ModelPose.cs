using System.Numerics;

namespace SourceFormats.Models;

/// <summary>
/// Vertices as the engine shows an entity's model: skinned to the first frame of its sequence (sequence 0 unless told otherwise), not in the bind pose the
/// files store. The two often differ by a turn: INFRA's "_anim" doors are stored 90 degrees open.
/// </summary>
public static class ModelPose
{
    /// <summary>Per bone: bind-pose model space → posed model space (row vectors). Null when there is no usable sequence, so the bind pose is all there is.</summary>
    public static Matrix4x4[]? Skinning(ModelAnimations set, string? sequence = null)
    {
        var bones = set.Root.Bones;
        if (bones.Count == 0 || set.Sequences.Count == 0) return null;
        BonePose[] pose;
        try { pose = set.SampleFrame((string.IsNullOrEmpty(sequence) ? null : set.FindOrActivity(sequence)) ?? set.Sequences[0], 0); }
        catch (Exception e) when (e is InvalidDataException or UnsupportedAnimationException or ArgumentOutOfRangeException) { return null; }
        var world = Bones(set.Root, pose);
        var skin = new Matrix4x4[bones.Count];
        for (var i = 0; i < bones.Count; i++)
        {
            skin[i] = bones[i].PoseToBone * world[i];
            var d = skin[i].GetDeterminant();
            if (!float.IsFinite(d) || MathF.Abs(d) < 1e-6f || !float.IsFinite(skin[i].Translation.LengthSquared())) return null;
        }
        return skin;
    }

    /// <summary>Bone → model space for a pose.</summary>
    public static Matrix4x4[] Bones(StudioModel model, BonePose[] pose)
    {
        var world = new Matrix4x4[pose.Length];
        for (var i = 0; i < pose.Length; i++)
        {
            var local = Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(pose[i].Rotation)) * Matrix4x4.CreateTranslation(pose[i].Position);
            var parent = model.Bones[i].Parent;
            world[i] = parent >= 0 && parent < i ? local * world[parent] : local;
        }
        return world;
    }

    public static IReadOnlyList<ModelGeometry> Apply(IReadOnlyList<ModelGeometry> geometry, Matrix4x4[] skinning) =>
        [.. geometry.Select(g => g with { Vertices = new ArraySegment<StudioVertex>([.. g.Vertices.Select(v => Pose(v, skinning))]) })];

    static StudioVertex Pose(in StudioVertex v, Matrix4x4[] skinning)
    {
        Vector3 position = default, normal = default;
        var total = 0f;
        for (var k = 0; k < Math.Clamp(v.BoneCount, 1, 3); k++)
        {
            var bone = k switch { 0 => v.Bone0, 1 => v.Bone1, _ => v.Bone2 };
            var weight = MathF.Max(0, v.Weights[k]);
            if (weight == 0 || bone >= skinning.Length) continue;
            position += Vector3.Transform(v.Position, skinning[bone]) * weight;
            normal += Vector3.TransformNormal(v.Normal, skinning[bone]) * weight;
            total += weight;
        }
        if (total <= 0) return v with { Position = Vector3.Transform(v.Position, skinning[0]), Normal = Vector3.TransformNormal(v.Normal, skinning[0]) };
        return v with { Position = position / total, Normal = normal.LengthSquared() > 1e-12f ? Vector3.Normalize(normal) : v.Normal };
    }
}
