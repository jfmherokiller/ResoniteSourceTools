using System.Globalization;
using System.Numerics;
using SharpGLTF.Materials;
using SharpGLTF.Memory;
using SourceFormats;
using SourceFormats.Materials;
using SourceFormats.Textures;
using SourceFs;

namespace SourceGltf;

/// <summary>Decoded RGBA8 pixels (sRGB) of one texture, with box-filtered smaller levels for baking.</summary>
internal sealed class AlbedoPyramid
{
    public required List<(byte[] Rgba, int Width, int Height)> Levels { get; init; }

    public static AlbedoPyramid From(byte[] rgba, int w, int h)
    {
        var levels = new List<(byte[], int, int)> { (rgba, w, h) };
        while (w > 1 || h > 1)
        {
            int nw = Math.Max(1, w / 2), nh = Math.Max(1, h / 2);
            var next = new byte[nw * nh * 4];
            for (var y = 0; y < nh; y++)
                for (var x = 0; x < nw; x++)
                    for (var c = 0; c < 4; c++)
                    {
                        int x0 = Math.Min(2 * x, w - 1), x1 = Math.Min(2 * x + 1, w - 1), y0 = Math.Min(2 * y, h - 1), y1 = Math.Min(2 * y + 1, h - 1);
                        next[(y * nw + x) * 4 + c] = (byte)((rgba[(y0 * w + x0) * 4 + c] + rgba[(y0 * w + x1) * 4 + c] + rgba[(y1 * w + x0) * 4 + c] + rgba[(y1 * w + x1) * 4 + c] + 2) / 4);
                    }
            levels.Add((next, nw, nh));
            (rgba, w, h) = (next, nw, nh);
        }
        return new AlbedoPyramid { Levels = levels };
    }

    /// <summary>Bilinear, wrapping sample at texture UV (0-1 per repeat) from the level whose texel best matches <paramref name="texelsPerSample"/> (level-0 texels per output texel).</summary>
    public Vector3 SampleSrgb(Vector2 uv, float texelsPerSample)
    {
        var level = texelsPerSample > 1 ? Math.Min(Levels.Count - 1, (int)MathF.Round(MathF.Log2(texelsPerSample))) : 0;
        var (px, w, h) = Levels[level];
        float x = (uv.X - MathF.Floor(uv.X)) * w - 0.5f, y = (uv.Y - MathF.Floor(uv.Y)) * h - 0.5f;
        if (!float.IsFinite(x) || !float.IsFinite(y)) return Vector3.One;
        int x0 = (int)MathF.Floor(x), y0 = (int)MathF.Floor(y);
        float fx = x - x0, fy = y - y0;
        Vector3 Texel(int tx, int ty)
        {
            tx = ((tx % w) + w) % w; ty = ((ty % h) + h) % h;
            var o = (ty * w + tx) * 4;
            return new Vector3(px[o], px[o + 1], px[o + 2]) / 255f;
        }
        return Vector3.Lerp(Vector3.Lerp(Texel(x0, y0), Texel(x0 + 1, y0), fx), Vector3.Lerp(Texel(x0, y0 + 1), Texel(x0 + 1, y0 + 1), fx), fy);
    }
}

/// <summary>What a lightmap atlas needs from an opaque material: linear tint and the base texture (null = flat tint).</summary>
internal sealed record BakeAlbedo(Vector3 LinearTint, AlbedoPyramid? Texture);

/// <summary>VMT → glTF PBR material, with VTFs re-encoded as JPEG (opaque) or PNG (alpha). One instance caches per material name and VTF.</summary>
public sealed partial class GltfMaterials(MountedFileSystem fs, GltfExportOptions options)
{
    internal static Vector3 Linear(Vector3 srgb)
    {
        static float To(float v) => v <= 0.04045f ? v / 12.92f : MathF.Pow((v + 0.055f) / 1.055f, 2.4f);
        return new(To(srgb.X), To(srgb.Y), To(srgb.Z));
    }

    readonly MaterialLoader loader = new(fs);
    readonly Dictionary<string, MaterialBuilder?> materials = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, MaterialBuilder?> baked = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, BakeAlbedo?> albedos = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>What the materials show; finish it before looking at a picture or writing the file.</summary>
    internal Pictures Pictures { get; } = new(options.JpegQuality);
    /// <summary>Time spent reading and decoding textures.</summary>
    internal System.Diagnostics.Stopwatch Decoding { get; } = new();
    readonly Dictionary<string, ImageBuilder?> images = new(StringComparer.OrdinalIgnoreCase);

    [System.Text.RegularExpressions.GeneratedRegex(@"^maps/[^/]+/(.+)_-?\d+_-?\d+_-?\d+$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex CubemapPatch();

    bool fallbackReported;
    public List<string> Warnings { get; } = [];
    internal GapList Gaps { get; } = new();
    readonly HashSet<string> noted = new(StringComparer.OrdinalIgnoreCase);
    public int TextureCount => images.Values.Count(i => i is not null);

    /// <summary>Tool textures (nodraw, clip, trigger, skybox...) are never drawn by the engine.</summary>
    /// <summary>Only for the map's tools: triggers, clips and the like. Black and white ones are ordinary walls, which shut the sky out of rooms that are to be dark (Half-Life 2's opening).</summary>
    public static bool IsToolMaterial(string name)
    {
        var n = name.Replace('\\', '/').TrimStart('/');
        return n.StartsWith("tools/", StringComparison.OrdinalIgnoreCase) && !n.StartsWith("tools/toolsblack", StringComparison.OrdinalIgnoreCase) && !n.StartsWith("tools/toolswhite", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The glTF material for `materials/&lt;name&gt;.vmt`; null when it shouldn't be drawn.</summary>
    public MaterialBuilder? Get(string name) => Cached(materials, name, n => Build(n, false));

    /// <summary>
    /// Variant for surfaces whose light is baked into COLOR_0 or the texture: KHR_materials_unlit (base colour x vertex colour, no
    /// realtime shading) and no normal map. Same textures as <see cref="Get"/>.
    /// </summary>
    public MaterialBuilder? GetBaked(string name) => Cached(baked, name, n => Build(n, true));

    readonly Dictionary<string, MaterialBuilder?> layers = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// $basetexture2 of a WorldVertexTransition terrain material as its own see-through layer: drawn over the first texture with the blend weight in COLOR_0's
    /// alpha. Null for other materials.
    /// </summary>
    internal MaterialBuilder? GetSecondLayer(string name) => Cached(layers, name, n =>
    {
        if (IsToolMaterial(n) || LoadVmt(n) is not { } vmt || !vmt.Shader.Contains("WorldVertexTransition", StringComparison.OrdinalIgnoreCase)
            || vmt["$basetexture2"] is not { } second || BaseImage(vmt, second, "$basetexture2", keepAlpha: false) is not { } image) return null;
        var mat = new MaterialBuilder(n + " (layer 2)").WithUnlitShader().WithBaseColor(new Vector4(Colour(vmt), 1));
        mat.WithChannelImage(KnownChannel.BaseColor, image);
        Transformed(mat, vmt["$basetexturetransform2"]);
        return mat.WithAlpha(AlphaMode.BLEND);
    });

    readonly Dictionary<string, MaterialBuilder?> selfLit = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> glowing = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The parts of a $selfillum material that shine by themselves, as a see-through layer for a second copy of the surface at full brightness. The shader does
    /// lerp(lit texture, texture x $selfillumtint, mask), which is what drawing this over the lit surface gives. Null when nothing glows.
    /// </summary>
    internal MaterialBuilder? GetGlow(string name) => Cached(selfLit, name, n =>
    {
        if (IsToolMaterial(n) || LoadVmt(n) is not { } vmt || !vmt.GetBool("$selfillum") || vmt["$basetexture"] is not { } baseName) return null;
        var mask = vmt["$selfillummask"];
        var whole = false;
        // The same alpha then says where there is a surface at all.
        if (mask is null && (Translucent(vmt) || vmt.GetBool("$alphatest"))) return null;
        // Black Mesa: $selfillumtexture is a picture of the light. Its surface's own picture means all of it shines; another one is GetFlow's.
        if (vmt["$selfillumtexture"] is { } light) { if (!SameTexture(light, baseName)) return null; whole = true; }
        frame = StillFrame(vmt);
        var image = Combined("glow", baseName, mask, (texel, by) => texel[3] = whole ? (byte)255 : mask is null ? texel[3] : by[0], out var least, out var most);
        frame = 0;
        if (image is null || most < 8) return null;
        if (least > 247) glowing.Add(n);
        var tint = SteadyColour(vmt) * (Play(vmt)?.Vectors.ContainsKey("$selfillumtint") == true ? Vector3.One : ParseColor(vmt["$selfillumtint"]) ?? Vector3.One);
        var mat = new MaterialBuilder(n + " (glow)").WithUnlitShader().WithBaseColor(new Vector4(tint, 1));
        mat.WithChannelImage(KnownChannel.BaseColor, image);
        if (vmt.GetBool("$nocull")) mat.WithDoubleSide(true);
        Animate(mat, vmt, new Vector4(tint, 1), ["$color", "$color2", "$selfillumtint"], () => Combined("glow", baseName, mask, (texel, by) => texel[3] = whole ? (byte)255 : mask is null ? texel[3] : by[0], out _, out _));
        return mat.WithAlpha(AlphaMode.BLEND);
    });

    /// <summary>For finding out why something looks wrong: what the game says about a material, and what becomes of it here.</summary>
    public IEnumerable<string> Explain(string name)
    {
        if (LoadVmt(name) is not { } vmt) { yield return $"{name}: not found"; yield break; }
        yield return $"{name}: {vmt.Shader}";
        foreach (var (k, v) in vmt.Parameters.OrderBy(p => p.Key, StringComparer.Ordinal)) yield return $"    {k} = {v}";
        if (vmt.SkippedBlocks.Count > 0) yield return $"    not used: {string.Join(", ", vmt.SkippedBlocks)}";
        foreach (var b in vmt.Blocks) yield return $"    block {b.Key}: {string.Join("; ", b.Children.Select(c => c.ToString()))}";
        if (vmt["$basetexture"] is { } texture)
        {
            if (loader.Resolve("$basetexture", texture) is not { Path: not null } resolved || Decode(resolved) is not var (rgba, w, h)) yield return $"    texture {texture}: can't be read";
            else
            {
                double r = 0, g = 0, b = 0, a = 0, shines = 0; byte least = 255, most = 0;
                for (var i = 0; i < rgba.Length; i += 4) { (r, g, b, a) = (r + rgba[i], g + rgba[i + 1], b + rgba[i + 2], a + rgba[i + 3]); (least, most) = (Math.Min(least, rgba[i + 3]), Math.Max(most, rgba[i + 3])); if (rgba[i + 3] > 127) shines++; }
                var n = rgba.Length / 4.0;
                yield return FormattableString.Invariant($"    texture {w} x {h}, mean colour {r / n:0} {g / n:0} {b / n:0}; alpha {least} to {most}, mean {a / n:0}, over half in {shines / n:P0}");
            }
        }
        var glow = GetGlow(name);
        yield return $"    here: {(IsUnlit(name) ? "always at full brightness" : glow is not null ? "lit, with a self-lit layer over it" : "lit, nothing shines by itself")}; {(GetBaked(name) is { } mat ? BlendNode(mat) ?? "opaque" : "not drawn")}";
    }

    delegate void Mix(Span<byte> texel, ReadOnlySpan<byte> other);

    /// <summary>A texture changed texel by texel with a second one laid over it; the second repeats and is sampled at the first one's size. Also the least and most alpha of the result.</summary>
    ImageBuilder? Combined(string how, string first, string? second, Mix mix, out byte least, out byte most)
    {
        (least, most) = (255, 0);
        if (Load(first) is not var (rgba, w, h)) return null;
        var other = second is null ? null : Load(second);
        if (second is not null && other is null) return null;
        for (var y = 0; y < h; y++)
            for (var x = 0; x < w; x++)
            {
                var texel = rgba.AsSpan((y * w + x) * 4, 4);
                if (other is var (px, ow, oh)) mix(texel, px.AsSpan((y * oh / h * ow + x * ow / w) * 4, 4)); else mix(texel, texel);
                (least, most) = (Math.Min(least, texel[3]), Math.Max(most, texel[3]));
            }
        var see = least < 255;
        return Pictures.Add(rgba, w, h, $"{Path.GetFileNameWithoutExtension(first.Replace('\\', '/'))} {how}", _ => see);

        (byte[], int, int)? Load(string texture) => loader.Resolve("$basetexture", texture) is { Path: not null } r ? Decode(r) : null;
    }

    /// <summary>Full size of a material's $basetexture in texels.</summary>
    internal Vector2? TextureSize(string name)
    {
        if (LoadVmt(name)?["$basetexture"] is not { } texture || loader.Resolve("$basetexture", texture) is not { Path: not null } resolved || loader.ReadTexture(resolved) is not { Length: > 20 } vtf) return null;
        return new(BitConverter.ToUInt16(vtf, 16), BitConverter.ToUInt16(vtf, 18));
    }

    /// <summary>
    /// What a map's texture coordinates are divided by when its compiler didn't find the material and wrote 0 x 0 (KAYF-LIFE: 868 of them). The engine asks the material itself
    /// (IMaterial::GetMappingWidth); a camera's picture is 256 (baseclientrendertargets.h).
    /// </summary>
    internal (int Width, int Height)? MappingSize(string name)
    {
        if (LoadVmt(name) is not { } vmt) return null;
        if (vmt["$basetexture"]?.StartsWith("_rt_", StringComparison.OrdinalIgnoreCase) == true) return (256, 256);
        foreach (var parameter in new[] { "$basetexture", "$normalmap", "$bumpmap", "%tooltexture" })
            if (vmt[parameter] is { Length: > 0 } texture && loader.Resolve(parameter, texture) is { Path: not null } resolved && loader.ReadTexture(resolved) is { Length: > 20 } vtf
                && (BitConverter.ToUInt16(vtf, 16), BitConverter.ToUInt16(vtf, 18)) is ( > 0, > 0) size) return size;
        return null;
    }

    /// <summary>World units per texel of a decal material.</summary>
    internal float DecalScale(string name) => LoadVmt(name)?.TryGetFloat("$decalscale", out var scale) == true && scale > 0 ? scale : 1;

    MaterialBuilder? Cached(Dictionary<string, MaterialBuilder?> cache, string name, Func<string, MaterialBuilder?> build)
    {
        if (cache.TryGetValue(name, out var cached)) return cached;
        // vbsp's per-cubemap patches (maps/<map>/<material>_<x>_<y>_<z>) only swap $envmap: share the original material.
        if (Original(name) is { } original) return cache[name] = Cached(cache, original, build);
        return cache[name] = build(name);
    }

    string? Original(string name)
    {
        var patch = CubemapPatch().Match(name.Replace('\\', '/'));
        return patch.Success && fs.Find(Vmt.MaterialPath(patch.Groups[1].Value)) is not null ? patch.Groups[1].Value : null;
    }

    VmtMaterial? LoadVmt(string name)
    {
        try { return loader.Load(name); }
        catch (Exception e) when (e is InvalidDataException or FormatException) { Warnings.Add($"{name}: {e.Message}"); return null; }
    }

    /// <summary>Child node names for see-through parts; importers set the blend mode from them.</summary>
    public const string CutoutNode = "source cutout", BlendedNode = "source blend", AdditiveNode = "source additive", WaterBlendNode = "source blend water", ScreenNode = "source screen", LightScreenNode = "source screen additive";

    readonly HashSet<MaterialBuilder> additive = new(ReferenceEqualityComparer.Instance);

    /// <summary>What shows a camera's picture (`_rt_Camera`), when the host can draw one.</summary>
    readonly HashSet<MaterialBuilder> screens = new(ReferenceEqualityComparer.Instance);

    internal bool IsScreen(MaterialBuilder mat) => screens.Contains(mat);

    readonly HashSet<MaterialBuilder> water = new(ReferenceEqualityComparer.Instance);

    /// <summary>Water has a node name of its own: maps put a second surface facing down at the same height, so it may only be seen from its own side.</summary>
    internal string? BlendNode(MaterialBuilder mat) =>
        screens.Contains(mat) ? additive.Contains(mat) ? LightScreenNode : ScreenNode : water.Contains(mat) ? WaterBlendNode : additive.Contains(mat) ? AdditiveNode : mat.AlphaMode switch { AlphaMode.MASK => CutoutNode, AlphaMode.BLEND => BlendedNode, _ => null };

    /// <summary>A material with other textures, for one person; as it was when one of them can't be had.</summary>
    internal string Vary(string name, IReadOnlyDictionary<string, string> parameters)
    {
        if (parameters.Any(p => loader.Resolve(p.Key, p.Value) is not { Path: not null })) return name;
        var varied = loader.Vary(name, parameters);
        if (eyes.TryGetValue(name, out var eye)) eyes.TryAdd(varied, eye);
        return varied;
    }

    /// <summary>How many pictures an env_texturetoggle can choose from (the proxy ToggleTexture); 0 = it has no say.</summary>
    internal int Toggles(string name) => LoadVmt(name) is { } vmt && vmt.Block("Proxies")?.Children.Any(p => p.Key.Equals("ToggleTexture", StringComparison.OrdinalIgnoreCase)) == true && vmt["$basetexture"] is { } picture ? FrameCount(picture) : 0;

    internal float? SpriteSize(string name) => LoadVmt(name)?["$spritesize"] is { } s && float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v > 0 ? v : null;

    /// <summary>A material whose picture stays at one of its frames.</summary>
    internal string AtFrame(string name, int frame) =>
        LoadVmt(name)?["$basetexture"] is { } picture && FrameCount(picture) is > 1 and var count ? loader.Vary(name, new Dictionary<string, string> { ["$frame"] = Math.Min(frame, count - 1).ToString(CultureInfo.InvariantCulture) }) : name;

    /// <summary>A material that plays some of its frames over and over (<see cref="Animate"/>); also backwards.</summary>
    internal string Film(string name, (int First, int Last, float Rate) run) =>
        loader.Vary(name, new Dictionary<string, string> { ["$frame"] = run.First.ToString(CultureInfo.InvariantCulture), ["$film"] = FormattableString.Invariant($"{run.First}_{run.Last}_{run.Rate}") });

    static (int First, int Last, float Rate)? FilmOf(VmtMaterial vmt) =>
        vmt["$film"]?.Split('_') is [var a, var b, var c] && int.TryParse(a, out var first) && int.TryParse(b, out var last) && float.TryParse(c, NumberStyles.Float, CultureInfo.InvariantCulture, out var rate) ? (first, last, rate) : null;

    /// <summary>Whether `materials/&lt;name&gt;.vmt` is mounted.</summary>
    internal bool Exists(string name) => fs.Find(Vmt.MaterialPath(name)) is not null;

    /// <summary>Drawn at full brightness whatever the light (UnlitGeneric, screens, sprites).</summary>
    internal bool IsUnlit(string name) => LoadVmt(name)?.Shader.StartsWith("unlit", StringComparison.OrdinalIgnoreCase) == true || GetGlow(name) is not null && glowing.Contains(Original(name) ?? name);

    /// <summary>$notint keeps an entity's render colour off. $blendtintbybasealpha (tint only where the texture's alpha says) can't be told apart per vertex, so all of it is tinted.</summary>
    internal bool TakesTint(string name) => LoadVmt(name)?.GetBool("$notint") != true;

    /// <summary>
    /// The colour of a material. INFRA's people have clothes whose $color to $quinarycolor are only place holders (red, green, blue, yellow, magenta): the game's Person proxy sets them for each
    /// person, and two alpha channels say which part gets which. Here each piece of clothes is dyed as a whole instead (Wardrobe.ColourOf), over the texture's own colour.
    /// </summary>
    static Vector3 Colour(VmtMaterial vmt) =>
        DressedByGame(vmt) ? Vector3.One : ParseColor(vmt["$color2"] ?? vmt["$color"]) ?? Vector3.One;

    internal static bool DressedByGame(VmtMaterial vmt) => vmt.GetBool("$morecolormasks") || vmt.Block("Proxies")?.Children.Any(p => p.Key.Equals("Person", StringComparison.OrdinalIgnoreCase)) == true;

    readonly Dictionary<MaterialBuilder, Matrix3x2> transforms = new(ReferenceEqualityComparer.Instance);

    void Transformed(MaterialBuilder mat, string? transform) { if (ParseTransform(transform) is { IsIdentity: false } t) transforms[mat] = t; }

    /// <summary>Texture coordinates as the material turns, moves and scales them: one name plate out of a sheet of them (INFRA's `office_sign_skin18`), concrete at half its size.</summary>
    internal Vector2 Uv(MaterialBuilder? mat, Vector2 uv) => mat is not null && transforms.TryGetValue(mat, out var t) ? Vector2.Transform(uv, t) : uv;

    /// <summary>"center x y scale x y rotate degrees translate x y": scaled, then turned about the centre, then moved.</summary>
    internal static Matrix3x2? ParseTransform(string? value)
    {
        var t = (value ?? "").Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        float? At(string word, int offset) =>
            Array.FindIndex(t, w => w.Equals(word, StringComparison.OrdinalIgnoreCase)) is >= 0 and var i && i + offset < t.Length && float.TryParse(t[i + offset], NumberStyles.Float, CultureInfo.InvariantCulture, out var f) && float.IsFinite(f) ? f : null;
        Vector2 Pair(string word, float otherwise) => new(At(word, 1) ?? otherwise, At(word, 2) ?? otherwise);
        if (At("scale", 1) is null && At("rotate", 1) is null && At("translate", 1) is null) return null;
        var centre = Pair("center", 0);
        return Matrix3x2.CreateTranslation(-centre) * Matrix3x2.CreateScale(Pair("scale", 1)) * Matrix3x2.CreateRotation((At("rotate", 1) ?? 0) * MathF.PI / 180) * Matrix3x2.CreateTranslation(centre + Pair("translate", 0));
    }

    /// <summary>Haze cards (effects/fog_*): faint gradients in the engine, solid rectangles when only their texture is drawn.</summary>
    static bool IsFogCard(string name) => name.Replace('\\', '/').StartsWith("effects/fog", StringComparison.OrdinalIgnoreCase);

    internal string? Parameter(string name, string parameter) => LoadVmt(name)?[parameter];

    static bool Translucent(VmtMaterial vmt) => vmt.GetBool("$translucent") || vmt.GetBool("$additive") || vmt.Shader.Equals("water", StringComparison.OrdinalIgnoreCase)
        || vmt.Shader.Equals("refract", StringComparison.OrdinalIgnoreCase) || IsReflective(vmt);

    /// <summary>Black Mesa's polished floors: nothing but a reflection over whatever lies below.</summary>
    static bool IsReflective(VmtMaterial vmt) => vmt.Shader.Equals("LightmappedReflective", StringComparison.OrdinalIgnoreCase);

    MaterialBuilder? Build(string name, bool unlit)
    {
        if (IsToolMaterial(name) || IsFogCard(name)) return null;
        var mat = new MaterialBuilder(unlit ? name + " (baked)" : name);
        if (unlit) mat.WithUnlitShader(); else mat.WithMetallicRoughnessShader().WithMetallicRoughness(0f, 0.9f);
        var vmt = LoadVmt(name);
        if (vmt is null)
        {
            if (!unlit) Warnings.Add($"{name}: material not found");
            return mat.WithBaseColor(new Vector4(0.5f, 0.5f, 0.5f, 1));
        }
        if (vmt.GetBool("$no_draw") || vmt.GetBool("%compilenodraw")) return null;
        if (noted.Add(name)) MaterialGaps.Note(Gaps, name, vmt);

        // 2 x texture x surface: grey changes nothing. Shown as a layer that darkens or brightens instead.
        var modulate = vmt.Shader.Equals("DecalModulate", StringComparison.OrdinalIgnoreCase);
        var translucent = Translucent(vmt) || modulate;
        var alphaTest = vmt.GetBool("$alphatest");
        var color = SteadyColour(vmt);
        var alpha = vmt.TryGetFloat("$alpha", out var a) && Play(vmt)?.Vectors.ContainsKey("$alpha") != true ? Math.Clamp(a, 0, 1) : 1f;

        // Water that flows has foam there, which is see-through nearly everywhere.
        var isWater = vmt.Shader.Equals("water", StringComparison.OrdinalIgnoreCase);
        var baseName = isWater ? null : vmt["$basetexture"];
        // Light shafts and the like: the product of both textures (which scroll in the game).
        ImageBuilder? Picture() =>
            (vmt.Shader.Equals("UnlitTwoTexture", StringComparison.OrdinalIgnoreCase) && baseName is not null && vmt["$texture2"] is { } other
                ? Combined("x2", baseName, other, (texel, by) => { for (var c = 0; c < 4; c++) texel[c] = (byte)(texel[c] * by[c] / 255); }, out _, out _) : null)
            ?? (eyes.ContainsKey(name) && EyeImage(name, vmt) is { } eye ? eye : baseName is null ? null : BaseImage(vmt, baseName, "$basetexture", keepAlpha: translucent || alphaTest, modulate));
        frame = StillFrame(vmt);
        var image = Picture();
        frame = 0;
        if (image is not null) mat.WithChannelImage(KnownChannel.BaseColor, image);
        else if (options.Screens && baseName?.StartsWith("_rt_camera", StringComparison.OrdinalIgnoreCase) == true) { screens.Add(mat); color = ScreenTint(vmt); }
        else if (baseName?.StartsWith("_rt_", StringComparison.OrdinalIgnoreCase) == true) color = new Vector3(0.02f); // a screen that's off
        else if (isWater) (color, alpha) = Water(vmt);
        else if (baseName is null && IsReflective(vmt)) (color, alpha) = (new Vector3(0.5f), vmt.TryGetFloat("$reflectamount", out var shine) ? Math.Clamp(shine, 0.02f, 0.3f) : 0.08f);
        else if (baseName is null && IsRefract(vmt))
        {
            if (RefractPicture(vmt) is { } filter) { mat.WithChannelImage(KnownChannel.BaseColor, filter); (color, alpha) = (Vector3.One, 1); }
            else (color, alpha) = Filter(RefractTint(vmt));
        }
        mat.WithBaseColor(new Vector4(color, alpha));

        // Self-shadowed bump maps aren't tangent-space normals; skip them.
        if (!unlit && options.NormalMaps && vmt["$bumpmap"] is { } bump && !vmt.GetBool("$ssbump") && Image(bump, "$bumpmap", keepAlpha: false, flipGreen: true) is { } normal)
            mat.WithChannelImage(KnownChannel.Normal, normal);

        if (alphaTest) mat.WithAlpha(AlphaMode.MASK, vmt.TryGetFloat("$alphatestreference", out var r) && r > 0 ? r : 0.5f);
        else if (translucent || alpha < 1) mat.WithAlpha(AlphaMode.BLEND);
        if (vmt.GetBool("$additive")) additive.Add(mat);
        if (isWater) water.Add(mat);
        if (vmt.GetBool("$nocull")) mat.WithDoubleSide(true);
        // A screen's own colour has its flicker in it already; water has a look of its own.
        Animate(mat, vmt, new Vector4(color, alpha), image is null ? [] : ["$color", "$color2", "$alpha"], image is null ? null : Picture);
        // A picture that drifts would leave its reflection behind.
        if (unlit && !motions.Exists(m => m.Motion.Material == mat.Name && m.Motion.Texture is not null)) Shine(mat, vmt, name);
        if (unlit) Bend(mat, vmt);
        if (unlit) Highlight(mat.Name, vmt);
        return mat;
    }

    /// <summary>
    /// The colour a screen gives its picture: the material's own, which proxies keep flickering a little (their middle), and the middle of the scan lines over it. The shader
    /// (UnlitTwoTexture) multiplies all of them as they are.
    /// </summary>
    Vector3 ScreenTint(VmtMaterial vmt)
    {
        var color = ParseColor(vmt["$color"]) ?? Vector3.One;
        foreach (var wave in vmt.Block("Proxies")?.Children.Where(p => p.Key.Equals("Sine", StringComparison.OrdinalIgnoreCase)) ?? [])
            if (wave.Find("resultVar")?.Value is { } to && to.StartsWith("$color[", StringComparison.OrdinalIgnoreCase) && to.Length > 7 && to[7] - '0' is >= 0 and < 3 and var channel
                && float.TryParse(wave.Find("sinemin")?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var low) && float.TryParse(wave.Find("sinemax")?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var high))
                color[channel] = (low + high) / 2;
        if (vmt["$tint"] is { } tint && ParseColor(tint) is { } over) color *= over;
        if (vmt["$color2"] is { } more && more.Trim('[', ']', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries) is { Length: 3 } parts)
            for (var i = 0; i < 3; i++) if (float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var f)) color[i] *= f;
        if (vmt["$texture2"] is { } lines && loader.Resolve("$basetexture", lines) is { Path: not null } resolved && Decode(resolved) is var (rgba, w, h) && w * h > 0)
        {
            var sum = Vector3.Zero;
            for (var i = 0; i + 3 < rgba.Length; i += 4) sum += new Vector3(MathF.Pow(rgba[i] / 255f, 2.2f), MathF.Pow(rgba[i + 1] / 255f, 2.2f), MathF.Pow(rgba[i + 2] / 255f, 2.2f));
            color *= sum / (w * h);
        }
        return Vector3.Clamp(color, Vector3.Zero, Vector3.One);
    }

    /// <summary>What water looks like without its reflection: the colour of its fog, denser when the fog ends sooner, with a little sky on it.</summary>
    static (Vector3 Color, float Alpha) Water(VmtMaterial vmt)
    {
        var sheen = new Vector3(0.15f, 0.25f, 0.3f);
        if (!vmt.GetBool("$fogenable") || ParseColor(vmt["$fogcolor"]) is not { } fog) return (sheen, 0.7f);
        var end = vmt.TryGetFloat("$fogend", out var e) && e > 0 ? e : 1000;
        return (Vector3.Lerp(new(MathF.Pow(fog.X, 2.2f), MathF.Pow(fog.Y, 2.2f), MathF.Pow(fog.Z, 2.2f)), sheen, 0.2f), Math.Clamp(1 - end / 2000, 0.6f, 0.92f));
    }

    /// <summary>
    /// Albedo of an opaque, drawn material for lightmap atlases; null for tool/no-draw, translucent, alpha-tested or missing materials
    /// (those keep their own material with vertex-colour light).
    /// </summary>
    internal BakeAlbedo? Albedo(string name)
    {
        if (albedos.TryGetValue(name, out var cached)) return cached;
        if (Original(name) is { } original) return albedos[name] = Albedo(original);
        BakeAlbedo? result = null;
        if (!IsToolMaterial(name) && LoadVmt(name) is { } vmt && !vmt.GetBool("$no_draw") && !vmt.GetBool("%compilenodraw") && !Translucent(vmt)
            && !vmt.GetBool("$alphatest") && !(vmt.TryGetFloat("$alpha", out var a) && a < 1))
        {
            var tint = Colour(vmt);
            AlbedoPyramid? texture = null;
            if (vmt["$basetexture"] is { } baseName)
            {
                var resolved = loader.Resolve("$basetexture", baseName);
                if (resolved.Path is not null && Decode(resolved) is { } px) texture = AlbedoPyramid.From(px.Rgba, px.Width, px.Height);
            }
            if (texture is not null || vmt["$basetexture"] is null) result = new BakeAlbedo(tint, texture);
        }
        return albedos[name] = result;
    }

    /// <summary>The largest VTF mip not above <see cref="GltfExportOptions.MaxTextureSize"/>, decoded to RGBA8.</summary>
    (byte[] Rgba, int Width, int Height)? Decode(ResolvedTexture resolved)
    {
        Decoding.Start();
        try
        {
            if (!VtfTexture.NativeAvailable)
            {
                if (!fallbackReported) Warnings.Add("vtfpp's native library didn't load; using the built-in decoder (DXT and 8-bit textures only)");
                fallbackReported = true;
                if (loader.ReadTexture(resolved) is not { } bytes) return null;
                Measured(ManagedVtf.Side(bytes));
                return ManagedVtf.Decode(bytes, Math.Min(sizeLimit, options.MaxTextureSize), frame);
            }
            using var vtf = loader.OpenTexture(resolved);
            if (vtf is null || !vtf.HasImageData) return null;
            Measured(Math.Max(vtf.MipWidth(0), vtf.MipHeight(0)));
            var mip = 0;
            while (mip + 1 < vtf.MipCount && Math.Max(vtf.MipWidth(mip), vtf.MipHeight(mip)) > Math.Min(sizeLimit, options.MaxTextureSize)) mip++;
            return (vtf.DecodeRgba8(mip, Math.Clamp(frame, 0, Math.Max(0, vtf.FrameCount - 1))), vtf.MipWidth(mip), vtf.MipHeight(mip));
        }
        catch (Exception e) when (e is InvalidDataException or IOException or OverflowException or ArgumentException or NotSupportedException)
        {
            Warnings.Add($"texture {resolved.Path}: {e.Message}");
            return null;
        }
        finally { Decoding.Stop(); }

        // Those that are kept small whatever the setting (glows, masks) don't count.
        void Measured(int side) { if (sizeLimit == int.MaxValue && resolved.Path is { } path) sides[path] = side; }
    }

    readonly Dictionary<string, int> sides = new(StringComparer.Ordinal);

    /// <summary>How large the game's own textures are, and how many were too large for the setting.</summary>
    internal string Sizes()
    {
        if (sides.Count == 0) return "";
        var cut = sides.Values.Count(s => s > options.MaxTextureSize);
        return $"{sides.Count} textures, longer sides in the game: {string.Join(", ", sides.Values.GroupBy(s => s).OrderByDescending(g => g.Key).Take(6).Select(g => $"{g.Key} ({g.Count()})"))}; "
            + (cut > 0 ? $"{cut} made smaller, MaxTextureSize is {options.MaxTextureSize}" : $"none made smaller, MaxTextureSize is {options.MaxTextureSize}");
    }

    /// <summary>Stops the sky's edges from sampling the opposite side.</summary>
    internal static void Clamp(MaterialBuilder mat) =>
        mat.GetChannel(KnownChannel.BaseColor)?.Texture?.WithSampler(SharpGLTF.Schema2.TextureWrapMode.CLAMP_TO_EDGE, SharpGLTF.Schema2.TextureWrapMode.CLAMP_TO_EDGE);

    ImageBuilder? Image(string value, string parameter, bool keepAlpha, bool flipGreen, bool modulate = false)
    {
        var resolved = loader.Resolve(parameter, value);
        if (resolved.Resolution == TextureResolution.RenderTarget) return null; // drawn at runtime (monitors, mirrors, water); nothing to load
        if (resolved.Path is null) { Warnings.Add($"texture {value}: {resolved.Resolution}"); return null; }
        var key = $"{resolved.Path}|{keepAlpha}|{flipGreen}|{modulate}|{frame}|{sizeLimit}";
        if (images.TryGetValue(key, out var cached)) return cached;
        ImageBuilder? result = null;
        if (Decode(resolved) is var (rgba, w, h))
        {
            result = Pictures.Add(rgba, w, h, Path.GetFileNameWithoutExtension(resolved.Path), pixels =>
            {
                var hasAlpha = false;
                for (var i = 0; i < pixels.Length; i += 4)
                {
                    if (modulate) Modulate(pixels.AsSpan(i, 4));
                    if (flipGreen) pixels[i + 1] = (byte)(255 - pixels[i + 1]); // Source normal maps are DirectX-style (Y down)
                    if (!keepAlpha) pixels[i + 3] = 255; else if (pixels[i + 3] != 255) hasAlpha = true;
                }
                return hasAlpha;
            });
        }
        return images[key] = result;
    }

    /// <summary>
    /// A "2 x texture x surface" texel as a colour and opacity that give the same result on a mid-grey surface: opacity is how far the texel is from neutral.
    /// </summary>
    internal static void Modulate(Span<byte> texel)
    {
        Vector3 t = new Vector3(texel[0], texel[1], texel[2]) / 255f, off = Vector3.Abs(2 * t - Vector3.One);
        var alpha = MathF.Max(off.X, MathF.Max(off.Y, off.Z));
        if (alpha < 0.02f) alpha = 0; // compression noise around neutral
        var colour = alpha == 0 ? Vector3.Zero : Vector3.Clamp((t - new Vector3(0.5f * (1 - alpha))) / alpha, Vector3.Zero, Vector3.One);
        for (var c = 0; c < 3; c++) texel[c] = (byte)MathF.Round(colour[c] * 255);
        texel[3] = (byte)MathF.Round(alpha * 255);
    }

    // "[r g b]" floats 0-1 or "{r g b}" bytes 0-255.
    internal static Vector3? ParseColor(string? value)
    {
        if (value is null) return null;
        var t = value.Trim();
        var bytes = t.StartsWith('{');
        var parts = t.Trim('[', ']', '{', '}', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var f = new float[3];
        if (parts.Length == 1 && float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var single)) f[0] = f[1] = f[2] = single;
        else if (parts.Length < 3) return null;
        else for (var i = 0; i < 3; i++)
            if (!float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out f[i])) return null;
        var v = new Vector3(f[0], f[1], f[2]);
        if (bytes) v /= 255f;
        return Vector3.Clamp(v, Vector3.Zero, Vector3.One);
    }
}
