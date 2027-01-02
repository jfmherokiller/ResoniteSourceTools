using System.Globalization;
using System.Numerics;
using SharpGLTF.Materials;
using SourceFormats.Materials;

namespace SourceGltf;

/// <summary>Terrain whose second texture comes through in a pattern ($blendmodulatetexture), $detail that is larger than the texture under it, and glass (Refract).</summary>
public sealed partial class GltfMaterials
{
    /// <summary>A see-through layer over the first texture: its weight goes from 0 to 1 while the terrain's own blend goes from <paramref name="From"/> to <paramref name="To"/>.</summary>
    internal sealed record BlendLayer(MaterialBuilder Material, float From, float To);

    const int BlendSteps = 4;
    readonly Dictionary<string, IReadOnlyList<BlendLayer>> patterns = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether the pattern lies exactly on the second texture; only then can it be worked into that.</summary>
    internal static bool PatternFits(VmtMaterial vmt) =>
        vmt["$blendmodulatetexture"] is not null && new[] { "$basetexturetransform2", "$blendmasktransform" }.All(t => ParseTransform(vmt[t]) is null or { IsIdentity: true });

    /// <summary>
    /// lightmappedgeneric_ps2_3_x.h: blend = smoothstep(g - r, g + r, blend), g and r from the pattern. Drawing can only multiply the terrain's blend with a texture, so the result is
    /// worked out for a few blends, and each layer adds what is missing to the one before: over S1, a layer of (S2 - S1) / (1 - S1) gives exactly S2. In between it's faded. Empty = no pattern.
    /// </summary>
    internal IReadOnlyList<BlendLayer> PatternLayers(string name)
    {
        if (patterns.TryGetValue(name, out var known)) return known;
        if (Original(name) is { } original) return patterns[name] = PatternLayers(original);
        var found = new List<BlendLayer>();
        if (!IsToolMaterial(name) && LoadVmt(name) is { } vmt && vmt["$basetexture2"] is { } second && PatternFits(vmt) && Overlay("$blendmodulatetexture", vmt["$blendmodulatetexture"]!) is { } pattern)
            for (var k = 0; k < BlendSteps; k++)
            {
                float from = k / (float)BlendSteps, to = (k + 1) / (float)BlendSteps;
                var image = BaseImage(vmt, second, "$basetexture2", keepAlpha: true, last: (FormattableString.Invariant($"{vmt["$blendmodulatetexture"]} {k}"), (pixels, w, h) =>
                {
                    var (px, ow, oh) = Fitting(pattern, w, h, 1, 1);
                    int[] xs = Steps(w, ow, 1), ys = Steps(h, oh, 1);
                    for (var y = 0; y < h; y++)
                        for (var x = 0; x < w; x++)
                        {
                            var o = (ys[y] * ow + xs[x]) * 4;
                            float before = Blend(px[o], px[o + 1], from), now = Blend(px[o], px[o + 1], to);
                            pixels[(y * w + x) * 4 + 3] = (byte)MathF.Round(255 * (before >= 1 ? 1 : (now - before) / (1 - before)));
                        }
                }));
                if (image is null) { found.Clear(); break; }
                var mat = new MaterialBuilder(FormattableString.Invariant($"{name} (layer 2, {k + 1} of {BlendSteps})")).WithUnlitShader().WithBaseColor(new Vector4(Colour(vmt), 1));
                mat.WithChannelImage(KnownChannel.BaseColor, image);
                found.Add(new(mat.WithAlpha(AlphaMode.BLEND), from, to));
            }
        return patterns[name] = found;
    }

    /// <summary>How much of the second texture shows where the pattern has this red and green.</summary>
    internal static float Blend(byte red, byte green, float blend)
    {
        float r = red / 255f, g = green / 255f, low = Math.Clamp(g - r, 0, 1), high = Math.Clamp(g + r, 0, 1);
        if (blend <= 0) return 0;
        if (high - low < 1e-4f) return blend >= high ? 1 : 0;
        var t = Math.Clamp((blend - low) / (high - low), 0, 1);
        return t * t * (3 - 2 * t);
    }

    /// <summary>$detail that is larger than the texture it lies on (HL2's coast: overlays/macro01a over ten of them): what it does to the light at a point, for materials that only multiply.</summary>
    internal sealed record LargeDetail(AlbedoPyramid Texture, Vector2 Scale, float Factor, int Mode, Vector3 Tint)
    {
        /// <param name="uv">Of the base texture.</param>
        /// <param name="apart">How far the next point is, in the same measure: what is finer than that is averaged.</param>
        public Vector3 At(Vector2 uv, float apart)
        {
            var d = Texture.SampleSrgb(uv * Scale, apart * MathF.Max(Scale.X, Scale.Y) * MathF.Max(Texture.Levels[0].Width, Texture.Levels[0].Height));
            return Mode == 8 ? Vector3.Lerp(Vector3.One, Linear(d) * Tint, Math.Min(1, Factor)) : Vector3.Lerp(Vector3.One, 2 * d * Tint, Factor);
        }
    }

    readonly Dictionary<string, LargeDetail?> large = new(StringComparer.OrdinalIgnoreCase);

    internal static Vector2? LargeDetailScale(VmtMaterial vmt)
    {
        if (vmt["$detail"] is null || DetailRepeats(vmt) is not null || DetailMode(vmt) is not (0 or 8)
            || !(vmt.Shader.Equals("LightmappedGeneric", StringComparison.OrdinalIgnoreCase) || vmt.Shader.Equals("WorldVertexTransition", StringComparison.OrdinalIgnoreCase))) return null;
        var parts = (vmt["$detailscale"] ?? "4").Trim('[', ']', ' ').Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        float At(int i) => i < parts.Length && float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && float.IsFinite(v) ? MathF.Abs(v) : 0;
        var (x, y) = (At(0), parts.Length > 1 ? At(1) : At(0));
        return x is > 0 and < 1 && y is > 0 and < 1 ? new(x, y) : null;
    }

    internal LargeDetail? Large(string name)
    {
        if (large.TryGetValue(name, out var known)) return known;
        if (Original(name) is { } original) return large[name] = Large(original);
        return large[name] = LoadVmt(name) is { } vmt && LargeDetailScale(vmt) is { } scale && Overlay("$detail", vmt["$detail"]!) is { } texture
            ? new(texture, scale, vmt.TryGetFloat("$detailblendfactor", out var f) ? Math.Clamp(f, 0, 2) : 1, DetailMode(vmt), ParseColor(vmt["$detailtint"]) ?? Vector3.One) : null;
    }

    // ---- Refract

    static bool IsRefract(VmtMaterial vmt) => vmt.Shader.Equals("refract", StringComparison.OrdinalIgnoreCase);

    /// <summary>refract_ps2x.fxc: what is behind it times $refracttint, and times twice $refracttinttexture.</summary>
    internal static Vector3 RefractTint(VmtMaterial vmt) => Linear(ParseColor(vmt["$refracttint"]) ?? Vector3.One);

    /// <summary>A colour and opacity that do to a mid-grey background what multiplying with this does: glass darkens, the brighter parts of a shield glow.</summary>
    internal static (Vector3 Color, float Alpha) Filter(Vector3 by)
    {
        const float Behind = 0.21f, Least = 0.03f; // mid-grey, linear; clean glass can still be made out
        var off = Vector3.Abs(by - Vector3.One);
        var alpha = Math.Clamp(MathF.Max(off.X, MathF.Max(off.Y, off.Z)), Least, 1);
        return (Vector3.Clamp((by * Behind - new Vector3(Behind * (1 - alpha))) / alpha, Vector3.Zero, Vector3.One), alpha);
    }

    ImageBuilder? RefractPicture(VmtMaterial vmt)
    {
        if (vmt["$refracttinttexture"] is not { } texture) return null;
        var tint = RefractTint(vmt);
        return Combined("tint", texture, null, (texel, _) =>
        {
            var (colour, alpha) = Filter(2 * tint * new Vector3(ToLinear[texel[0]], ToLinear[texel[1]], ToLinear[texel[2]]));
            (texel[0], texel[1], texel[2], texel[3]) = (Byte(colour.X), Byte(colour.Y), Byte(colour.Z), (byte)MathF.Round(alpha * 255));
        }, out _, out _);
    }

    /// <summary>How glass bends what is behind it: its normal map, for the host's own refracting material. The map's alpha says where it does.</summary>
    void Bend(MaterialBuilder mat, VmtMaterial vmt)
    {
        const float Most = 0.1f;
        if (!options.Shine || !IsRefract(vmt) || vmt["$normalmap"] is not { } bump) return;
        var amount = vmt.TryGetFloat("$refractamount", out var a) ? a : 0;
        if (MathF.Abs(amount) < 0.001f || loader.Resolve("$normalmap", bump) is not { Path: not null } resolved) return;
        var (f, s) = (frame, sizeLimit);
        (frame, sizeLimit) = (0, 512);
        var decoded = Decode(resolved);
        (frame, sizeLimit) = (f, s);
        if (decoded is not var (rgba, w, h)) return;
        var map = Pictures.Add(rgba, w, h, $"{Path.GetFileNameWithoutExtension(resolved.Path)} bend", pixels =>
        {
            for (var i = 0; i < pixels.Length; i += 4)
            {
                var where = pixels[i + 3] / 255f;
                pixels[i] = (byte)MathF.Round(127.5f + (pixels[i] - 127.5f) * where);
                pixels[i + 1] = (byte)MathF.Round(127.5f - (pixels[i + 1] - 127.5f) * where); // Source's are DirectX-style
                pixels[i + 3] = 255;
            }
            return false;
        });
        shines.Add((new(mat.Name, null, [0, 0, 0], 0) { Bend = Math.Clamp(amount, -Most, Most) }, map));
    }
}
