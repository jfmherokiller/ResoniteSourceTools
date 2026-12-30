using System.Globalization;
using System.Numerics;
using SourceEntities;

namespace SourceGltf;

public enum SourceLightKind { Point, Spot, Directional }

/// <summary>
/// One compile-time light entity as vrad reads it (SDK 2013 utils/vrad/lightmap.cpp). <see cref="Color"/> is linear RGB on the lightmap scale (1 = a
/// white surface shows at full brightness) at <see cref="ReferenceDistance"/> Source units; directional lights have no distance.
/// </summary>
public sealed record SourceLight(string Name, SourceLightKind Kind, Vector3 Origin, Vector3 Direction, Vector3 Color, float ReferenceDistance, float Range,
    float InnerConeDegrees, float OuterConeDegrees)
{
    /// <summary>
    /// glTF intensity (candela, or lux when directional) for a linear colour of <paramref name="peak"/>: a diffuse surface reflects albedo × E / π, so lightmap
    /// value L needs E = π L, and inverse-square falloff matches vrad's curve at the reference distance.
    /// </summary>
    public float Intensity(float peak, float metersPerUnit)
    {
        var d = Kind == SourceLightKind.Directional ? 1 : ReferenceDistance * metersPerUnit;
        return MathF.PI * peak * d * d;
    }
}

/// <summary>Reads light, light_spot, light_environment and light_directional entities.</summary>
public static class SourceLights
{
    const float DefaultReference = 100; // SetLightFalloffParams: "scale intensity for unit 100 distance"

    /// <summary>Lights a map starts with; <paramref name="skipped"/> counts ones that start dark (spawnflags 1) or have no brightness.</summary>
    public static IReadOnlyList<SourceLight> Read(EntityLump lump, bool hdr, out int skipped)
    {
        skipped = 0;
        var lights = new List<SourceLight>();
        var sun = false;
        foreach (var e in lump.Entities)
        {
            SourceLightKind kind;
            switch (e.ClassName.ToLowerInvariant())
            {
                case "light": kind = SourceLightKind.Point; break;
                case "light_spot": kind = SourceLightKind.Spot; break;
                case "light_environment" when !sun: kind = SourceLightKind.Directional; sun = true; break; // vrad keeps the first (gSkyLight)
                case "light_directional": kind = SourceLightKind.Directional; break;
                default: continue;
            }
            if (((int)Float(e, "spawnflags") & 1) != 0 || Color(e, hdr) is not { } color || color == Vector3.Zero) { skipped++; continue; }
            e.TryGetVector("origin", out var origin);
            float inner = 0, outer = 0;
            if (kind == SourceLightKind.Spot)
            {
                inner = Float(e, "_inner_cone") is var i and not 0 ? i : 10;
                outer = MathF.Max(inner, Float(e, "_cone") is var o and not 0 ? o : inner);
                if (inner == 180 && outer == 180) kind = SourceLightKind.Point;
                (inner, outer) = (MathF.Min(inner, 90), MathF.Min(outer, 90));
            }
            float reference = DefaultReference, range = float.PositiveInfinity;
            if (kind != SourceLightKind.Directional)
            {
                if (Float(e, "_fifty_percent_distance") is var d50 and > 0)
                {
                    reference = d50;
                    color /= 2;
                    var d0 = Float(e, "_zero_percent_distance");
                    range = d0 < d50 ? 2 * d50 : d0;
                }
                else if (Float(e, "_distance") is var radius and > 0) range = radius;
            }
            lights.Add(new(e.TargetName is { } n ? $"{e.ClassName} {n}" : e.ClassName, kind, origin, Direction(e, lump, origin), color, reference, range, inner, outer));
        }
        return lights;
    }

    /// <summary>LightForString: "r g b brightness" (gamma 2.2) → linear, 1 = full; a second 4-tuple is the HDR value. Negative values are invalid.</summary>
    static Vector3? Color(Entity e, bool hdr)
    {
        var color = hdr ? Parse(e.Get("_lightHDR"), hdr) : null;
        color ??= Parse(e.Get("_light"), hdr);
        if (color is { } c && hdr && e.Get("_lightscaleHDR") is { Length: > 0 }) color = c * Float(e, "_lightscaleHDR");
        return color;
    }

    static Vector3? Parse(string? text, bool hdr)
    {
        var v = (text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(p => float.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f : float.NaN).TakeWhile(float.IsFinite).ToArray();
        if (v.Length == 8) v = hdr ? v[4..] : v[..4];
        if (v.Length is not (1 or 3 or 4) || v.Any(x => x < 0)) return null;
        static float Linear(float x) => MathF.Pow(x / 255, 2.2f);
        var rgb = v.Length == 1 ? new Vector3(Linear(v[0])) : new Vector3(Linear(v[0]), Linear(v[1]), Linear(v[2]));
        return v.Length == 4 ? rgb * (v[3] / 255) : rgb;
    }

    /// <summary>ParseLightGeneric: toward 'target' when set, else SetupLightNormalFromProps ('angle'/'pitch' override the angles' yaw/pitch; +pitch is up).</summary>
    static Vector3 Direction(Entity e, EntityLump lump, Vector3 origin)
    {
        if (e.Get("target") is { Length: > 0 } target)
        {
            var to = lump.Entities.FirstOrDefault(x => string.Equals(x.TargetName, target, StringComparison.OrdinalIgnoreCase));
            if (to is not null && to.TryGetVector("origin", out var p) && p != origin) return Vector3.Normalize(p - origin);
        }
        e.TryGetVector("angles", out var angles);
        float angle = Float(e, "angle"), pitch = Float(e, "pitch");
        if (angle == -1) return Vector3.UnitZ;  // ANGLE_UP
        if (angle == -2) return -Vector3.UnitZ; // ANGLE_DOWN
        if (angle == 0) angle = angles.Y;
        if (pitch == 0) pitch = angles.X;
        var (sy, cy) = MathF.SinCos(angle * MathF.PI / 180);
        var (sp, cp) = MathF.SinCos(pitch * MathF.PI / 180);
        return new Vector3(cy * cp, sy * cp, sp);
    }

    static float Float(Entity e, string key) => float.TryParse(e.Get(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var f) && float.IsFinite(f) ? f : 0;
}
