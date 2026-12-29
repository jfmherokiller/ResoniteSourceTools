using System.Numerics;

namespace SourceFormats;

/// <summary>
/// One face's baked light: (LightmapSizeX + 1) x (LightmapSizeY + 1) linear RGB samples, the chosen styles summed. Sample (s, t) is the
/// luxel at lightmap coordinate (s, t) measured from the face's lightmap mins (texinfo lightmap vecs; displacements map their grid onto it).
/// </summary>
public sealed class FaceLightmap(int width, int height, Vector3[] samples)
{
    public int Width { get; } = width;
    public int Height { get; } = height;
    public Vector3[] Samples { get; } = samples;

    /// <summary>Bilinear sample at lightmap coordinate (s, t), clamped to the face's luxels.</summary>
    public Vector3 Sample(float s, float t)
    {
        if (!float.IsFinite(s)) s = 0;
        if (!float.IsFinite(t)) t = 0;
        s = Math.Clamp(s, 0, Width - 1);
        t = Math.Clamp(t, 0, Height - 1);
        int x0 = Math.Min((int)s, Width - 1), y0 = Math.Min((int)t, Height - 1);
        int x1 = Math.Min(x0 + 1, Width - 1), y1 = Math.Min(y0 + 1, Height - 1);
        float fx = s - x0, fy = t - y0;
        var top = Vector3.Lerp(Samples[y0 * Width + x0], Samples[y0 * Width + x1], fx);
        var bottom = Vector3.Lerp(Samples[y1 * Width + x0], Samples[y1 * Width + x1], fx);
        return Vector3.Lerp(top, bottom, fy);
    }
}

/// <summary>Lighting lump samples per face (vrad lightmap layout; docs/engine-branches.md "BSP geometry lumps", Lighting).</summary>
public static class BspLightmaps
{
    /// <summary>Largest lightmap side (luxels) accepted: SDK 2013 caps brush faces at 32 and displacements at 125 (bspfile.h); larger is a bound, not a format.</summary>
    public const int MaxDimension = 512;

    /// <summary>ColorRGBExp32 → linear RGB: c * 2^exponent / 255 (mathlib TexLightToLinear).</summary>
    public static Vector3 Decode(ReadOnlySpan<byte> rgbe)
    {
        var scale = MathF.ScaleB(1f / 255f, (sbyte)rgbe[3]);
        return new Vector3(rgbe[0], rgbe[1], rgbe[2]) * scale;
    }

    /// <summary>Light style bytes in use (until the first 255).</summary>
    public static IEnumerable<int> Styles(BspFace face)
    {
        for (var k = 0; k < face.StyleCount; k++) yield return (byte)(face.Styles >> (k * 8));
    }

    /// <summary>
    /// The face's lightmap with the styles <paramref name="styleOn"/> accepts summed (each at full brightness). Per style vrad writes
    /// (w+1)(h+1) samples, then three more blocks for SURF_BUMPLIGHT faces (bump basis); only the first, unbumped block is read.
    /// Null without a problem when the face carries no lighting (offset -1 or no styles); null with a problem when its sizes or
    /// offset don't fit the lump.
    /// </summary>
    public static FaceLightmap? Read(BspGeometry g, BspLighting lighting, in BspFace face, Func<int, bool> styleOn, out string? problem)
    {
        problem = null;
        if (face.LightOffset < 0 || face.StyleCount == 0 || lighting.IsEmpty) return null;
        if (face.LightmapSizeX is < 0 or > MaxDimension || face.LightmapSizeY is < 0 or > MaxDimension)
        {
            problem = $"lightmap size {face.LightmapSizeX}x{face.LightmapSizeY} out of range";
            return null;
        }
        int w = face.LightmapSizeX + 1, h = face.LightmapSizeY + 1, luxels = w * h;
        var bumped = face.TexInfo >= 0 && face.TexInfo < g.TexInfos.Length && (g.TexInfos[face.TexInfo].Flags & BspTexInfo.SurfBumpLight) != 0;
        long block = (long)luxels * (bumped ? 4 : 1) * 4;
        if ((long)face.LightOffset + block * face.StyleCount > lighting.Data.Length)
        {
            problem = $"light offset {face.LightOffset} + {face.StyleCount} style(s) x {block} bytes outside lump {lighting.Lump} ({lighting.Data.Length} bytes)";
            return null;
        }
        var samples = new Vector3[luxels];
        var k = 0;
        foreach (var style in Styles(face))
        {
            if (styleOn(style))
            {
                var span = lighting.Data.AsSpan((int)(face.LightOffset + block * k));
                for (var i = 0; i < luxels; i++) samples[i] += Decode(span.Slice(i * 4, 4));
            }
            k++;
        }
        return new FaceLightmap(w, h, samples);
    }
}
