using System.Numerics;
using System.Runtime.CompilerServices;
using SharpGLTF.Materials;
using SourceFormats.Materials;
using SourceFormats.Textures;

namespace SourceGltf;

/// <summary>Materials that move by themselves: scrolling, flickering, films made of frames, dust drifting through light shafts.</summary>
public sealed partial class GltfMaterials
{
    /// <summary>More frames than this are thinned out; more than <see cref="FullSizeFrames"/> are made smaller.</summary>
    const int MostFrames = 64, FullSizeFrames = 8, SmallFrame = 512;
    /// <summary>Changes of brightness below this aren't worth sending to the renderer every frame.</summary>
    const float LeastPulse = 0.03f;

    sealed record Played(Proxies Proxies, float[] Times, Dictionary<string, float[][]> Vectors, Dictionary<string, Matrix3x2[]> Transforms);
    readonly ConditionalWeakTable<VmtMaterial, Played> played = [];
    readonly List<(MaterialMotion Motion, List<ImageBuilder> Frames, ImageBuilder? Picture, ImageBuilder? Mask)> motions = [];

    // What Decode reads: which frame of a texture, and how large at most.
    int frame, sizeLimit = int.MaxValue;

    Played? Play(VmtMaterial vmt)
    {
        if (vmt.Block("Proxies") is null) return null;
        return played.GetValue(vmt, v =>
        {
            var p = new Proxies(v);
            var (times, vectors, transforms) = p.Record("$basetexturetransform", "$texture2transform", "$color", "$color2", "$alpha", "$selfillumtint", "$frame");
            return new(p, times, vectors, transforms);
        });
    }

    /// <summary>The frame a texture stays at when nothing plays it.</summary>
    int StillFrame(VmtMaterial vmt)
    {
        if (Play(vmt) is { } p)
        {
            if (p.Proxies.Animated.ContainsKey("$basetexture")) return 0;
            if (p.Vectors.TryGetValue("$frame", out var f)) return Math.Max(0, (int)MathF.Round(f.Average(v => v[0])));
        }
        return vmt.TryGetFloat("$frame", out var still) ? Math.Max(0, (int)still) : 0;
    }

    int FrameCount(string texture)
    {
        if (loader.Resolve("$basetexture", texture) is not { Path: not null } resolved) return 1;
        if (!VtfTexture.NativeAvailable) return loader.ReadTexture(resolved) is { } bytes ? ManagedVtf.FrameCount(bytes) : 1;
        try { using var vtf = loader.OpenTexture(resolved); return vtf is { HasImageData: true } ? Math.Max(1, vtf.FrameCount) : 1; }
        catch (Exception e) when (e is InvalidDataException or IOException or OverflowException or ArgumentException or NotSupportedException) { return 1; } // Decode reports it
    }

    /// <summary>$color and $color2 without what proxies write there.</summary>
    Vector3 SteadyColour(VmtMaterial vmt)
    {
        if (DressedByGame(vmt)) return Vector3.One;
        var p = Play(vmt);
        foreach (var name in new[] { "$color2", "$color" })
            if (vmt[name] is not null) return p?.Vectors.ContainsKey(name) == true ? Vector3.One : ParseColor(vmt[name]) ?? Vector3.One;
        return Vector3.One;
    }

    /// <summary>
    /// Gives <paramref name="mat"/> what its proxies do: the middle of it for hosts that show a still, and a <see cref="MaterialMotion"/> for those that can play it.
    /// </summary>
    /// <param name="tints">The variables that colour it.</param>
    /// <param name="picture">Makes its picture of <see cref="frame"/>; null when it has none of its own.</param>
    void Animate(MaterialBuilder mat, VmtMaterial vmt, Vector4 steady, string[] tints, Func<ImageBuilder?>? picture)
    {
        var p = Play(vmt);
        var motion = new MaterialMotion(mat.Name);
        var frames = new List<ImageBuilder>();
        ImageBuilder? alone = null, mask = null;
        var move = options.Motions;

        // Where the texture lies. A turning one can't be done on the host's side; it stays as it starts.
        Matrix3x2[]? path = null;
        if (p?.Transforms.TryGetValue("$basetexturetransform", out path) == true && path is not null)
        {
            var motions = TextureMotion.From(path, p.Times, Matrix3x2.Identity);
            if (move && motions.Moves && Straight(path)) motion = motion with { Texture = motions };
            else if (!path[0].IsIdentity) transforms[mat] = path[0];
        }
        else Transformed(mat, vmt["$basetexturetransform"]);

        if (p is not null)
        {
            var series = Enumerable.Range(0, p.Times.Length).Select(i =>
            {
                var v = Vector4.One;
                foreach (var name in tints)
                    if (p.Vectors.TryGetValue(name, out var list) && list[i] is var f)
                        v *= name == "$alpha" ? new Vector4(1, 1, 1, Math.Clamp(f[0], 0, 1)) : f.Length > 2 ? new Vector4(Math.Clamp(f[0], 0, 8), Math.Clamp(f[1], 0, 8), Math.Clamp(f[2], 0, 8), 1) : new Vector4(new Vector3(Math.Clamp(f[0], 0, 8)), 1);
                return v;
            }).ToArray();
            var mean = series.Aggregate(Vector4.Zero, (a, b) => a + b) / series.Length;
            steady = Vector4.Clamp(steady * mean, Vector4.Zero, Vector4.One);
            var (low, high) = (series.MinBy(Sum), series.MaxBy(Sum));
            var span = high - low;
            if (move && Math.Max(Math.Max(MathF.Abs(span.X), MathF.Abs(span.Y)), Math.Max(MathF.Abs(span.Z), MathF.Abs(span.W))) > LeastPulse)
                motion = motion with
                {
                    Low = Over(low, mean), High = Over(high, mean),
                    Pulse = [.. series.Select(v => Math.Clamp(Vector4.Dot(v - low, span) / span.LengthSquared(), 0, 1))],
                };
        }
        if (tints.Length > 0) mat.WithBaseColor(steady);

        var baseName = vmt["$basetexture"];
        var two = vmt.Shader.Equals("UnlitTwoTexture", StringComparison.OrdinalIgnoreCase) && vmt["$texture2"] is { Length: > 0 };
        if (move && two && (vmt.GetBool("$additive") || vmt.GetBool("$translucent")) && p?.Transforms.TryGetValue("$texture2transform", out var over) == true && Straight(over)
            && TextureMotion.From(over, p.Times, transforms.TryGetValue(mat, out var fix) ? fix : Matrix3x2.Identity) is { Moves: true } drift
            && loader.Resolve("$texture2", vmt["$texture2"]!) is { Path: not null } second && Mean(second) is { } hue && (hue.X + hue.Y + hue.Z) / 3 is > 0.001f and var grey
            && Image(vmt["$texture2"]!, "$texture2", keepAlpha: true, flipGreen: false) is { } overlay)
        {
            var screen = screens.Contains(mat);
            if (screen || baseName is not null && (picture = () => Image(baseName, "$basetexture", keepAlpha: true, flipGreen: false))() is { } own && (alone = own) is not null)
            {
                mask = overlay;
                motion = motion with { MaskTexture = drift, MaskTint = screen ? [1 / grey, 1 / grey, 1 / grey] : [hue.X / grey, hue.Y / grey, hue.Z / grey] };
            }
        }

        if (move && picture is not null && baseName is not null && p is not null && p.Proxies.Animated.TryGetValue("$basetexture", out var rate) && rate > 0 && FrameCount(baseName) is > 1 and var count)
        {
            var every = (count + MostFrames - 1) / MostFrames;
            if (count > FullSizeFrames) sizeLimit = SmallFrame;
            for (frame = 0; frame < count; frame += every) if (picture() is { } one) frames.Add(one);
            (frame, sizeLimit) = (0, int.MaxValue);
            motion = motion with { FramesPerSecond = rate / every };
        }
        else if (move && picture is not null && baseName is not null && FilmOf(vmt) is var (first, last, speed) && FrameCount(baseName) is > 1 and var all)
        {
            for (var i = 0; i <= Math.Min(Math.Abs(last - first), MostFrames - 1); i++)
            {
                frame = Math.Min(first + Math.Sign(last - first) * i, all - 1);
                if (picture() is { } one) frames.Add(one);
            }
            frame = 0;
            motion = motion with { FramesPerSecond = speed };
        }
        if (motion.Texture is not null || motion.MaskTexture is not null || motion.Pulse is not null || frames.Count > 1) motions.Add((motion, frames.Count > 1 ? frames : [], alone, mask));

        static float Sum(Vector4 v) => v.X + v.Y + v.Z + 3 * v.W;
        static float[] Over(Vector4 v, Vector4 mean) => [Part(v.X, mean.X), Part(v.Y, mean.Y), Part(v.Z, mean.Z), Part(v.W, mean.W)];
        static float Part(float v, float mean) => mean > 1e-3f ? v / mean : 1;
        static bool Straight(Matrix3x2[] path) => path.All(m => MathF.Abs(m.M12) + MathF.Abs(m.M21) < 1e-3f) && MathF.Abs(path[0].M11) > 1e-3f && MathF.Abs(path[0].M22) > 1e-3f;
    }

    /// <summary>A texture's middle colour as light, weighed with its alpha.</summary>
    Vector3? Mean(ResolvedTexture texture)
    {
        if (Decode(texture) is not var (rgba, w, h) || w * h == 0) return null;
        var sum = Vector3.Zero;
        for (var i = 0; i + 3 < rgba.Length; i += 4) sum += new Vector3(MathF.Pow(rgba[i] / 255f, 2.2f), MathF.Pow(rgba[i + 1] / 255f, 2.2f), MathF.Pow(rgba[i + 2] / 255f, 2.2f)) * (rgba[i + 3] / 255f);
        return sum / (w * h);
    }

    /// <summary>What moves, after the pictures are ready.</summary>
    /// <param name="store">Keeps a file (bytes, extension) and returns its name.</param>
    internal IReadOnlyList<MaterialMotion> Motions(Func<byte[], string, string> store)
    {
        Pictures.Finish();
        string File(ImageBuilder i) => store(i.Content.Content.ToArray(), i.Content.IsPng ? ".png" : ".jpg");
        return [.. motions.Select(m => m.Motion with { Frames = [.. m.Frames.Select(File)], Picture = m.Picture is null ? null : File(m.Picture), Mask = m.Mask is null ? null : File(m.Mask) })];
    }
}
