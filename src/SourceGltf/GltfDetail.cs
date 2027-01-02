using System.Globalization;
using System.Numerics;
using SharpGLTF.Materials;
using SourceFormats.Materials;

namespace SourceGltf;

/// <summary>
/// What a second texture does to the first one's colour: fine grain ($detail, common_ps_fxc.h TextureCombine) and the relief of a self-shadowing bump map ($ssbump). It's worked
/// into the picture, so it costs nothing to draw. The grain therefore repeats a whole number of times per picture (6 instead of 6.283).
/// </summary>
public sealed partial class GltfMaterials
{
    sealed record Grain(AlbedoPyramid Texture, int Across, int Down, float Factor, int Mode, Vector3 Tint);

    readonly Dictionary<string, AlbedoPyramid?> overlays = new(StringComparer.OrdinalIgnoreCase);

    AlbedoPyramid? Overlay(string parameter, string texture)
    {
        if (overlays.TryGetValue(texture, out var known)) return known;
        var (f, s) = (frame, sizeLimit);
        (frame, sizeLimit) = (0, 1024);
        var made = loader.Resolve(parameter, texture) is { Path: not null } r && Decode(r) is var (px, w, h) ? AlbedoPyramid.From(px, w, h) : null;
        (frame, sizeLimit) = (f, s);
        return overlays[texture] = made;
    }

    /// <summary>How often a $detail repeats over the base texture, null when that can't be worked into the base's picture.</summary>
    internal static (int Across, int Down)? DetailRepeats(VmtMaterial vmt)
    {
        if (vmt["$detail"] is null) return null;
        var parts = (vmt["$detailscale"] ?? "4").Trim('[', ']', ' ').Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        float At(int i) => i < parts.Length && float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && float.IsFinite(v) ? MathF.Abs(v) : 0;
        var (x, y) = (At(0), parts.Length > 1 ? At(1) : At(0));
        return x < 0.75f || y < 0.75f || x > 64 || y > 64 || DetailMode(vmt) is < 0 or 6 or > 10 ? null : ((int)MathF.Round(x), (int)MathF.Round(y));
    }

    static int DetailMode(VmtMaterial vmt) => vmt.TryGetFloat("$detailblendmode", out var m) ? (int)m : 0;

    Grain? GrainOf(VmtMaterial vmt)
    {
        if (DetailRepeats(vmt) is not var (across, down) || Overlay("$detail", vmt["$detail"]!) is not { } texture) return null;
        var factor = vmt.TryGetFloat("$detailblendfactor", out var f) ? Math.Clamp(f, 0, 2) : 1;
        return factor < 0.01f ? null : new(texture, across, down, factor, DetailMode(vmt), ParseColor(vmt["$detailtint"]) ?? Vector3.One);
    }

    /// <summary>A material's $basetexture (or the second one) as it's shown: with its grain and relief.</summary>
    ImageBuilder? BaseImage(VmtMaterial vmt, string texture, string parameter, bool keepAlpha, bool modulate = false, (string Key, Action<byte[], int, int> Do)? last = null)
    {
        var grain = modulate ? null : GrainOf(vmt);
        var bump = parameter == "$basetexture2" ? "$bumpmap2" : "$bumpmap";
        var relief = !modulate && vmt.GetBool("$ssbump") && vmt[bump] is { } b ? Overlay(bump, b) : null;
        if (grain is null && relief is null && last is null) return Image(texture, parameter, keepAlpha, flipGreen: false, modulate);
        var resolved = loader.Resolve(parameter, texture);
        if (resolved.Path is null) return Image(texture, parameter, keepAlpha, flipGreen: false);
        var key = FormattableString.Invariant($"{resolved.Path}|{keepAlpha}|{frame}|{sizeLimit}|{(grain is null ? "" : $"{vmt["$detail"]} {grain.Across} {grain.Down} {grain.Factor} {grain.Mode} {grain.Tint}")}|{(relief is null ? "" : vmt[bump])}|{last?.Key}");
        if (images.TryGetValue(key, out var cached)) return cached;
        if (Decode(resolved) is not var (rgba, w, h)) return images[key] = null;
        return images[key] = Pictures.Add(rgba, w, h, Path.GetFileNameWithoutExtension(resolved.Path) + " detailed", pixels =>
        {
            if (relief is not null) Shape(pixels, w, h, relief);
            if (grain is not null) Roughen(pixels, w, h, grain);
            last?.Do(pixels, w, h);
            var see = false;
            for (var i = 3; i < pixels.Length; i += 4) if (!keepAlpha) pixels[i] = 255; else see |= pixels[i] != 255;
            return see;
        });
    }

    static readonly float[] ToLinear = [.. Enumerable.Range(0, 256).Select(i => Linear(new Vector3(i / 255f)).X)];
    static readonly byte[] ToSrgb = [.. Enumerable.Range(0, 4097).Select(i => { var c = i / 4096f; return (byte)MathF.Round(255 * (c <= 0.0031308f ? c * 12.92f : 1.055f * MathF.Pow(c, 1 / 2.4f) - 0.055f)); })];

    /// <summary>Linear light, 0-1, as an sRGB byte.</summary>
    internal static byte Byte(float linear) => ToSrgb[(int)(Math.Clamp(linear, 0, 1) * 4096 + 0.5f)];

    /// <summary>For every texel of a side, where in the other texture's side it reads.</summary>
    static int[] Steps(int size, int other, int repeats)
    {
        var at = new int[size];
        for (var i = 0; i < size; i++) at[i] = (int)((i + 0.5f) * repeats / size * other) % other;
        return at;
    }

    static (byte[] Rgba, int Width, int Height) Fitting(AlbedoPyramid texture, int w, int h, int across, int down)
    {
        var l = 0;
        while (l + 1 < texture.Levels.Count && (texture.Levels[l].Width * across > w * 1.5f || texture.Levels[l].Height * down > h * 1.5f)) l++;
        return texture.Levels[l];
    }

    static void Roughen(byte[] pixels, int w, int h, Grain grain)
    {
        var (px, ow, oh) = Fitting(grain.Texture, w, h, grain.Across, grain.Down);
        int[] xs = Steps(w, ow, grain.Across), ys = Steps(h, oh, grain.Down);
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var t = pixels.AsSpan((y * w + x) * 4, 4);
                Combine(t, px.AsSpan((ys[y] * ow + xs[x]) * 4, 4), grain.Factor, grain.Mode, grain.Tint);
            }
    }

    /// <summary>TextureCombine. Only the modes that aren't a colour (0, 7, 10) read the detail texture without sRGB.</summary>
    internal static void Combine(Span<byte> texel, ReadOnlySpan<byte> detail, float factor, int mode, Vector3 tint)
    {
        Vector3 b = new(ToLinear[texel[0]], ToLinear[texel[1]], ToLinear[texel[2]]);
        var d = (mode is 0 or 7 or 10 ? new Vector3(detail[0], detail[1], detail[2]) / 255 : new(ToLinear[detail[0]], ToLinear[detail[1]], ToLinear[detail[2]])) * tint;
        float alpha = texel[3] / 255f, over = detail[3] / 255f;
        b = mode switch
        {
            0 => b * Vector3.Lerp(Vector3.One, 2 * d, factor),
            1 or 5 => b + factor * d,
            2 => Vector3.Lerp(b, d, Math.Min(1, factor * over)),
            3 => Vector3.Lerp(b, d, Math.Min(1, factor)),
            4 => Vector3.Lerp(b, d, Math.Min(1, factor * (1 - alpha))),
            7 => b * float.Lerp(1, 2 * float.Lerp(detail[0] / 255f, over, alpha), factor),
            8 => Vector3.Lerp(b, b * d, Math.Min(1, factor)),
            10 => b * ((d.X + d.Y + d.Z) * 2 / 3),
            _ => b,
        };
        if (mode == 9) texel[3] = (byte)MathF.Round(texel[3] * float.Lerp(1, over, Math.Min(1, factor)));
        (texel[0], texel[1], texel[2]) = (Byte(b.X), Byte(b.Y), Byte(b.Z));
    }

    /// <summary>The three channels say how much light gets there from three sides. Baked light here has no sides, so what's left is their sum: dents are darker. Its middle changes nothing.</summary>
    static void Shape(byte[] pixels, int w, int h, AlbedoPyramid relief)
    {
        var (px, ow, oh) = Fitting(relief, w, h, 1, 1);
        double sum = 0;
        for (var i = 0; i + 3 < px.Length; i += 4) sum += px[i] + px[i + 1] + px[i + 2];
        var mean = (float)(sum / (px.Length / 4));
        if (mean < 1) return;
        int[] xs = Steps(w, ow, 1), ys = Steps(h, oh, 1);
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                int o = (ys[y] * ow + xs[x]) * 4, t = (y * w + x) * 4;
                var by = Math.Clamp((px[o] + px[o + 1] + px[o + 2]) / mean, 0.4f, 1.8f);
                for (var c = 0; c < 3; c++) pixels[t + c] = Byte(ToLinear[pixels[t + c]] * by);
            }
    }
}
