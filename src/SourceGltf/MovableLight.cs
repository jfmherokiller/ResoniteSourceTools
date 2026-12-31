using System.Numerics;
using SourceFormats;

namespace SourceGltf;

/// <summary>How something that may move was lit where the map has it, so its light can follow it: the host multiplies its materials by (light there now) / <see cref="Base"/>.</summary>
/// <param name="Centre">Where its light is taken, in its own axes, Source units.</param>
/// <param name="Base">Linear light its vertex colours stand for on average.</param>
public sealed record MovableLight(Vector3 Centre, Vector3 Base)
{
    const float Least = 0.06f, LeastShare = 0.12f, Darkest = 0.3f, Brightest = 2.5f;

    /// <summary>
    /// What to bake: the light of its place, but never so dark or so strongly coloured that no factor could make it look right elsewhere, and without the hardest contrasts, which
    /// would turn with it.
    /// </summary>
    public static AmbientCube Bake(AmbientCube light, out Vector3 mean)
    {
        var now = light.Mean;
        var most = MathF.Max(now.X, MathF.Max(now.Y, now.Z));
        var goal = MathF.Max(most, Least);
        var gain = most > 0.01f ? goal / most : 0;
        var more = Vector3.Max(Vector3.Zero, new Vector3(gain > 0 ? goal * LeastShare : goal) - now * gain);
        mean = now * gain + more;
        var cube = new AmbientCube();
        for (var i = 0; i < 6; i++) cube.Sides[i] = Vector3.Clamp(light.Sides[i] * gain + more, mean * Darkest, mean * Brightest);
        mean = cube.Mean;
        return cube;
    }
}
