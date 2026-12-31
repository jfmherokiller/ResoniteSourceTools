using System.Numerics;
using SharpGLTF.Materials;
using SharpGLTF.Memory;
using SourceFormats.Materials;
using SourceFormats.Models;

namespace SourceGltf;

/// <summary>Eyes: white and iris as one texture for the eyeball's projected coordinates (<see cref="EyeProjection"/>). No glint, no looking around.</summary>
public sealed partial class GltfMaterials
{
    /// <summary>Corners of the eyeball's front: where they are in the projection, and in the white's own texture.</summary>
    internal sealed record EyeShape((Vector2 To, Vector2 From)[] Corners);

    readonly Dictionary<string, EyeShape> eyes = new(StringComparer.OrdinalIgnoreCase);

    internal bool IsEye(string name) => LoadVmt(name) is { } vmt && vmt["$iris"] is not null && vmt.Shader.StartsWith("eye", StringComparison.OrdinalIgnoreCase);

    /// <summary>Several models may share a material; their eyes hardly differ, so the first one's shape will do.</summary>
    internal void AddEye(string name, EyeShape shape) => eyes.TryAdd(name, shape);

    ImageBuilder? EyeImage(string name, VmtMaterial vmt)
    {
        var iris = vmt["$iris"]!;
        // The white is part of this one's iris texture.
        if (vmt.Shader.Equals("eyerefract", StringComparison.OrdinalIgnoreCase)) return Image(iris, "$iris", keepAlpha: false, flipGreen: false);
        if (loader.Resolve("$iris", iris) is not { Path: not null } irisAt || Decode(irisAt) is not var (irisPixels, iw, ih)) return null;
        var white = vmt["$basetexture"] is { } b && loader.Resolve("$basetexture", b) is { Path: not null } whiteAt ? Decode(whiteAt) : null;
        return ImageBuilder.From(new MemoryImage(Encode(DrawEye(eyes[name], white, irisPixels, iw, ih, out var size), size, size, false, options.JpegQuality)), Path.GetFileName(name) + " (eye)");
    }

    internal static byte[] DrawEye(EyeShape shape, (byte[] Rgba, int Width, int Height)? white, byte[] iris, int iw, int ih, out int size)
    {
        size = Math.Clamp(2 * Math.Max(iw, ih), 64, 1024);
        var picture = new Vector3[size * size];
        Vector3 rest = new(230);
        if (white is var (w, ww, wh))
        {
            // Where no eyeball is, the white's average, so nothing odd shows at the edges.
            var sum = Vector3.Zero;
            for (var i = 0; i < w.Length; i += 4) sum += new Vector3(w[i], w[i + 1], w[i + 2]);
            rest = sum / (ww * wh);
        }
        Array.Fill(picture, rest);
        if (white is var (px, pw, ph))
            for (var t = 0; t + 2 < shape.Corners.Length; t += 3)
            {
                var (a, b, c) = (shape.Corners[t], shape.Corners[t + 1], shape.Corners[t + 2]);
                var (pa, pb, pc) = (a.To * size, b.To * size, c.To * size);
                var area = Cross(pb - pa, pc - pa);
                if (!float.IsFinite(area) || MathF.Abs(area) < 1e-6f) continue;
                var low = Vector2.Clamp(Vector2.Min(pa, Vector2.Min(pb, pc)), Vector2.Zero, new(size - 1));
                var high = Vector2.Clamp(Vector2.Max(pa, Vector2.Max(pb, pc)) + Vector2.One, Vector2.Zero, new(size - 1));
                for (var y = (int)low.Y; y <= (int)high.Y; y++)
                    for (var x = (int)low.X; x <= (int)high.X; x++)
                    {
                        var p = new Vector2(x + 0.5f, y + 0.5f);
                        float u = Cross(pb - p, pc - p) / area, v = Cross(pc - p, pa - p) / area, s = 1 - u - v;
                        if (u < -0.01f || v < -0.01f || s < -0.01f) continue;
                        picture[y * size + x] = Sample(px, pw, ph, u * a.From + v * b.From + s * c.From, true) is var q ? new(q.X, q.Y, q.Z) : default;
                    }
            }
        var result = new byte[size * size * 4];
        for (var y = 0; y < size; y++)
            for (var x = 0; x < size; x++)
            {
                var at = new Vector2((x + 0.5f) / size, (y + 0.5f) / size) * 2 - new Vector2(0.5f);
                var i = at.X is >= 0 and <= 1 && at.Y is >= 0 and <= 1 ? Sample(iris, iw, ih, at, false) : default;
                var rgb = Vector3.Lerp(picture[y * size + x], new(i.X, i.Y, i.Z), i.W / 255);
                var o = (y * size + x) * 4;
                (result[o], result[o + 1], result[o + 2], result[o + 3]) = ((byte)Math.Clamp(rgb.X, 0, 255), (byte)Math.Clamp(rgb.Y, 0, 255), (byte)Math.Clamp(rgb.Z, 0, 255), 255);
            }
        return result;

        static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;
    }

    static Vector4 Sample(byte[] px, int w, int h, Vector2 uv, bool wrap)
    {
        if (!float.IsFinite(uv.X) || !float.IsFinite(uv.Y)) return default;
        if (wrap) uv -= new Vector2(MathF.Floor(uv.X), MathF.Floor(uv.Y));
        float x = uv.X * w - 0.5f, y = uv.Y * h - 0.5f;
        int x0 = (int)MathF.Floor(x), y0 = (int)MathF.Floor(y);
        Vector4 At(int a, int b)
        {
            (a, b) = wrap ? (((a % w) + w) % w, ((b % h) + h) % h) : (Math.Clamp(a, 0, w - 1), Math.Clamp(b, 0, h - 1));
            var o = (b * w + a) * 4;
            return new(px[o], px[o + 1], px[o + 2], px[o + 3]);
        }
        return Vector4.Lerp(Vector4.Lerp(At(x0, y0), At(x0 + 1, y0), x - x0), Vector4.Lerp(At(x0, y0 + 1), At(x0 + 1, y0 + 1), x - x0), y - y0);
    }
}
