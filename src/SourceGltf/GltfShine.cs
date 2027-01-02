using System.Globalization;
using System.Numerics;
using SharpGLTF.Materials;
using SourceFormats.Materials;

namespace SourceGltf;

/// <summary>What a material reflects. The host draws it over the surface, with the pictures of its surroundings (<see cref="Reflection"/>).</summary>
/// <param name="Material">Name of the material in the .glb.</param>
/// <param name="Map">File: share of the light it reflects (sRGB) and how smooth it is (alpha). Null: the same everywhere.</param>
/// <param name="Color">Share of the light, linear, without a map.</param>
/// <param name="Smoothness">0-1, without a map.</param>
public sealed record MaterialShine(string Material, string? Map, float[] Color, float Smoothness)
{
    /// <summary>Not a reflection: it bends what is behind it by this much of the picture's size, and Map is its normal map. 0 = it reflects.</summary>
    public float Bend { get; init; }
}

/// <summary>
/// $envmap with its masks, $phong and $rimlight as one reflecting layer. The engine adds the cubemap at full sharpness and one highlight per lamp; a layer that reflects what's
/// around, blurred by its roughness, gives both, and is brighter at the edges as $rimlight has it. Numbers marked "by eye" have no counterpart in the engine.
/// </summary>
public sealed partial class GltfMaterials
{
    const int ShineSize = 256;
    /// <summary>Any surface sends back 4%. Less can't be told from none, but the host's material still turns into a mirror at flat angles: grey edges on Black Mesa's rocks (1 to 3%).</summary>
    const float LeastShine = 0.04f;

    readonly List<(MaterialShine Shine, ImageBuilder? Map)> shines = [];

    static readonly string[] Shiny = ["lightmappedgeneric", "vertexlitgeneric", "worldvertextransition", "lightmapped_4wayblend"];

    static readonly byte[] White = [255, 255, 255, 255];

    enum MaskOf { Nothing, Picture, BaseAlpha, BaseAlphaTurned, BumpAlpha, BaseBrightness }

    internal sealed record ShineLook(Vector3 Environment, float EnvironmentSmooth, Vector3 Highlight, float HighlightSmooth, float Rim)
    {
        public float Peak => MathF.Max(Largest(Environment), Largest(Highlight));

        /// <summary>
        /// Resonite's reflecting materials also catch the lamps of the world the map stands in, and its sun shines right through the walls: on smooth floors a white streak (the owner's picture of
        /// bm_c1a0a, 2026-12-31). So unless that sun is off, everything is half as bright and the brighter it reflects the more it is blurred, until the sun adds no more than a faint sheen: the
        /// peak of the highlight is about colour / (4 a^4), a being the roughness (1 - smoothness).
        /// </summary>
        public bool Sharp { get; init; } = true;
        const float Sheen = 0.12f;

        (Vector3, float) Bounded(Vector3 color, float smooth)
        {
            if (Sharp) return (color, smooth);
            color *= 0.5f;
            var peak = MathF.Min(1, Largest(color) / (4 * Sheen));
            // At flat angles the host's material reflects color + smoothness, which the engine doesn't: dull things would get bright edges.
            return (color, MathF.Min(MathF.Min(smooth, 1 - MathF.Pow(peak, 0.25f)), 0.1f + 5 * Largest(color)));
        }

        /// <param name="env">Mask of the reflection.</param>
        /// <param name="lit">Mask of the highlight.</param>
        /// <param name="smooth">Smoothness where a texture says so.</param>
        public (Vector3 Color, float Smooth) At(float env, float lit, float? smooth)
        {
            Vector3 e = Environment * env, h = Highlight * lit;
            float we = Largest(e), wh = Largest(h), all = we + wh;
            if (all < 1e-4f) return (Vector3.Zero, 0);
            var s = (we * EnvironmentSmooth + wh * (smooth ?? HighlightSmooth)) / all;
            // Smooth surfaces mirror everything at a flat angle; masked parts mustn't.
            return Bounded(Vector3.Clamp(e + h, Vector3.Zero, new(0.9f)), Math.Clamp((s + Rim) * Math.Min(1, 3 * all / Math.Max(Peak, 1e-3f)), 0, 0.92f));
        }

        static float Largest(Vector3 v) => MathF.Max(v.X, MathF.Max(v.Y, v.Z));
    }

    /// <summary>A Phong exponent as Unity's smoothness: the same width of the highlight.</summary>
    internal static float Smoothness(float exponent) => 1 - MathF.Pow(2 / (Math.Clamp(exponent, 1, 2000) + 2), 0.25f);

    internal static ShineLook? LookOf(VmtMaterial vmt)
    {
        float Number(string name, float otherwise) => vmt.TryGetFloat(name, out var v) && float.IsFinite(v) ? v : otherwise;
        var (env, highlight) = (Vector3.Zero, Vector3.Zero);
        if (vmt["$envmap"] is { Length: > 0 } picture && picture.Trim() != "0")
        {
            env = Vector3.Clamp(ParseColor(vmt["$envmaptint"]) ?? Vector3.One, Vector3.Zero, new(2));
            // Contrast 1 squares the reflection: seen on what is bright in it, that's the tint once more.
            env *= Vector3.Lerp(Vector3.One, Vector3.Min(env, Vector3.One), Math.Clamp(Number("$envmapcontrast", 0), 0, 1));
        }
        float exponent = 0, rim = 0;
        if (vmt.GetBool("$phong"))
        {
            exponent = Number("$phongexponent", 5);
            // By eye: a real surface sends back 4%; boosts go from 0.5 to 13 and more, mostly to make up for dark masks.
            highlight = (ParseColor(vmt["$phongtint"]) ?? Vector3.One) * Math.Clamp(0.03f * Number("$phongboost", 1), 0, 0.2f);
            if (vmt.GetBool("$rimlight")) rim = 0.06f * Math.Clamp(Number("$rimlightboost", 1), 0, 2); // by eye
        }
        // By eye: polished things have high tints and mirror clearly, concrete has low ones and only shimmers.
        var look = new ShineLook(env, float.Lerp(0.25f, 0.8f, Math.Clamp(2.5f * MathF.Max(env.X, MathF.Max(env.Y, env.Z)), 0, 1)), highlight, exponent > 0 ? Smoothness(exponent) : 0, rim);
        return look.Peak < LeastShine ? null : look;
    }

    /// <summary>Notes what a material reflects. <paramref name="mat"/> has its final name by now.</summary>
    void Shine(MaterialBuilder mat, VmtMaterial vmt, string name)
    {
        if (!options.Shine) return;
        if (eyes.ContainsKey(name)) { shines.Add((new(mat.Name, null, [0.05f, 0.05f, 0.05f], 0.85f), null)); return; } // wet: the cornea's normal map and glint
        if (!Array.Exists(Shiny, s => s.Equals(vmt.Shader, StringComparison.OrdinalIgnoreCase)) || screens.Contains(mat) || additive.Contains(mat) || LookOf(vmt) is not { } found) return;
        var look = found with { Sharp = options.SharpShine };

        var (f, s) = (frame, sizeLimit);
        (frame, sizeLimit) = (0, ShineSize);
        try
        {
            var bump = vmt["$bumpmap"] ?? vmt["$normalmap"];
            var env = vmt["$envmapmask"] is { Length: > 0 } ? MaskOf.Picture : vmt.GetBool("$basealphaenvmapmask") ? MaskOf.BaseAlphaTurned : vmt.GetBool("$alphaenvmapmask") ? MaskOf.BaseAlpha
                : bump is not null && (vmt.GetBool("$normalmapalphaenvmapmask") || vmt.GetBool("$normalalphaenvmapmask") || vmt.GetBool("$normalmapenvmapmask")) ? MaskOf.BumpAlpha : MaskOf.Nothing;
            var lit = vmt.GetBool("$basemapalphaphongmask") ? MaskOf.BaseAlpha : vmt.GetBool("$basemapluminancephongmask") ? MaskOf.BaseBrightness : bump is not null ? MaskOf.BumpAlpha : MaskOf.Nothing;
            var hasEnv = look.Environment != Vector3.Zero;
            var hasLit = look.Highlight != Vector3.Zero;
            var holes = vmt.GetBool("$alphatest") || Translucent(vmt);
            var turned = vmt.GetBool("$invertphongmask");

            bool Needs(MaskOf m) => hasEnv && env == m || hasLit && lit == m;
            var pixels = holes || Needs(MaskOf.BaseAlpha) || Needs(MaskOf.BaseAlphaTurned) || Needs(MaskOf.BaseBrightness) ? Read("$basetexture", vmt["$basetexture"]) : null;
            var normal = Needs(MaskOf.BumpAlpha) ? Read("$bumpmap", bump) : null;
            var mask = hasEnv && env == MaskOf.Picture ? Read("$envmapmask", vmt["$envmapmask"]) : null;
            // Red is the exponent, from 1 to 150; alpha with $rimmask where the rim shows.
            var rough = hasLit && vmt["$phongexponenttexture"] is { } e ? Read("$phongexponenttexture", e) : null;
            var rimmed = rough is not null && vmt.GetBool("$rimmask");
            (byte[] Px, int W, int H)?[] all = [pixels, normal, mask, rough];
            if (all.All(a => a is null))
            {
                var (colour, smooth) = look.At(1, 1, null);
                shines.Add((new(mat.Name, null, [colour.X, colour.Y, colour.Z], smooth), null));
                return;
            }
            var (w, h) = (all.Max(a => a?.W ?? 1), all.Max(a => a?.H ?? 1));
            var map = Pictures.Add(new byte[w * h * 4], w, h, $"{Path.GetFileName(name)} shine", to =>
            {
                ReadOnlySpan<byte> At((byte[] Px, int W, int H)? t, int x, int y) => t is var (px, tw, th) ? px.AsSpan((y * th / h * tw + x * tw / w) * 4, 4) : White;
                for (var y = 0; y < h; y++)
                    for (var x = 0; x < w; x++)
                    {
                        ReadOnlySpan<byte> b = At(pixels, x, y), n = At(normal, x, y), m = At(mask, x, y), r = At(rough, x, y);
                        float a = b[3] / 255f, bright = 0.3f * ToLinear[b[0]] + 0.59f * ToLinear[b[1]] + 0.11f * ToLinear[b[2]], raised = n[3] / 255f, given = (m[0] + m[1] + m[2]) / 765f;
                        float Of(MaskOf which) => which switch { MaskOf.Picture => given, MaskOf.BaseAlpha => a, MaskOf.BaseAlphaTurned => 1 - a, MaskOf.BumpAlpha => raised, MaskOf.BaseBrightness => bright, _ => 1 };
                        var (colour, smooth) = (rimmed ? look with { Rim = look.Rim * r[3] / 255f } : look).At(Of(env), turned ? 1 - Of(lit) : Of(lit), rough is null ? null : Smoothness(1 + 149 * r[0] / 255f));
                        if (holes) (colour, smooth) = (colour * a, smooth * a);
                        var o = (y * w + x) * 4;
                        (to[o], to[o + 1], to[o + 2], to[o + 3]) = (Byte(colour.X), Byte(colour.Y), Byte(colour.Z), (byte)MathF.Round(smooth * 255));
                    }
                return true;
            });
            shines.Add((new(mat.Name, null, [1, 1, 1], 1), map));
        }
        finally { (frame, sizeLimit) = (f, s); }

        (byte[] Px, int W, int H)? Read(string parameter, string? texture) => texture is not null && loader.Resolve(parameter, texture) is { Path: not null } r ? Decode(r) : null;
    }

    /// <summary>What shines, after the pictures are ready.</summary>
    internal IReadOnlyList<MaterialShine> Shines(Func<byte[], string, string> store)
    {
        Pictures.Finish();
        return [.. shines.Select(s => s.Map is null ? s.Shine : s.Shine with { Map = store(s.Map.Content.Content.ToArray(), ".png") })];
    }

    readonly Dictionary<string, MaterialBuilder?> flows = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Light that flows over a surface ($emissiveblendenabled: glowing strips, a vortigaunt's shackles): one texture says where, a second one drifts through it, and the product is added
    /// (emissive_scroll_blended_pass). The third, which bends the drift, isn't used. Null for other materials.
    /// </summary>
    internal MaterialBuilder? GetFlow(string name) => Cached(flows, name, n =>
    {
        if (IsToolMaterial(n) || LoadVmt(n) is not { } vmt || Array.Exists(["$no_draw", "%compilenodraw"], vmt.GetBool)) return null;
        // Black Mesa's $selfillumtexture is a picture of the light itself; the same picture as the surface's own is GetGlow's business.
        var alone = vmt.GetBool("$selfillum") && vmt["$selfillumtexture"] is { } own && !SameTexture(own, vmt["$basetexture"]) ? own : null;
        var flowing = vmt.GetBool("$emissiveblendenabled");
        if ((flowing ? vmt["$emissiveblendbasetexture"] : alone) is not { } where || Image(where, "$emissiveblendbasetexture", keepAlpha: false, flipGreen: false) is not { } image) return null;
        var tint = flowing ? (ParseColor(vmt["$emissiveblendtint"]) ?? Vector3.One) * (vmt.TryGetFloat("$emissiveblendstrength", out var strength) ? Math.Clamp(strength, 0, 8) : 1) : ParseColor(vmt["$selfillumtint"]) ?? Vector3.One;
        var hue = Vector3.One;
        ImageBuilder? drift = null;
        if (flowing && vmt["$emissiveblendtexture"] is { } through && loader.Resolve("$emissiveblendtexture", through) is { Path: not null } second && Mean(second) is { } mean)
        {
            hue = mean;
            if (options.Motions && Scroll(vmt) != Vector2.Zero && (mean.X + mean.Y + mean.Z) / 3 > 0.001f) drift = Image(through, "$emissiveblendtexture", keepAlpha: false, flipGreen: false);
        }
        var mat = new MaterialBuilder(n + " (flow)").WithUnlitShader();
        mat.WithBaseColor(new Vector4(Vector3.Clamp(tint * hue, Vector3.Zero, Vector3.One), 1)).WithChannelImage(KnownChannel.BaseColor, image);
        if (drift is not null)
        {
            var times = Enumerable.Range(0, 101).Select(i => i * 0.1f).ToArray();
            var grey = (hue.X + hue.Y + hue.Z) / 3;
            // The tint has the second texture's middle in it already.
            motions.Add((new MaterialMotion(mat.Name) { MaskTexture = TextureMotion.From([.. times.Select(t => Matrix3x2.CreateTranslation(Scroll(vmt) * t))], times, Matrix3x2.Identity), MaskTint = [1 / grey, 1 / grey, 1 / grey] }, [], null, drift));
        }
        additive.Add(mat);
        return mat.WithAlpha(AlphaMode.BLEND);
    });

    /// <summary>What lies over a lit surface at full brightness.</summary>
    internal IReadOnlyList<MaterialBuilder> Shining(string name) => (GetGlow(name), GetFlow(name)) switch
    {
        (null, null) => [], ({ } glow, null) => [glow], (null, { } flow) => [flow], ({ } glow, { } flow) => [glow, flow],
    };

    static Vector2 Scroll(VmtMaterial vmt)
    {
        var parts = (vmt["$emissiveblendscrollvector"] ?? "").Trim('[', ']', ' ').Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        float At(int i) => i < parts.Length && float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && float.IsFinite(v) ? v : 0;
        return new(At(0), At(1));
    }

    static bool SameTexture(string a, string? b) => b is not null && Plain(a).Equals(Plain(b), StringComparison.OrdinalIgnoreCase);
    static string Plain(string texture) => texture.Replace('\\', '/').Trim('/', ' ');
}
