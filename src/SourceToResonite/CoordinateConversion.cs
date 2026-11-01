using System.Numerics;

namespace SourceToResonite;

/// <summary>Source (Z-up, right-handed, inches) to Resonite (Y-up, left-handed, meters).</summary>
public static class CoordinateConversion
{
    /// <summary>1 inch. Valve's "player scale" (0.01905) is the other common choice; keep configurable.</summary>
    public const float DefaultScale = 0.0254f;

    // Source (x fwd, y left, z up) -> Resonite (x right, y up, z fwd): swaps handedness, so callers must flip triangle winding.
    public static Vector3 Position(Vector3 source, float scale = DefaultScale) => new(-source.Y * scale, source.Z * scale, source.X * scale);

    public static Vector3 Direction(Vector3 source) => new(-source.Y, source.Z, source.X);
}
