using SourceFormats.Materials;
using SourceFormats.Textures;

namespace SourceGltf;

/// <summary>
/// A particle material as one picture. Source's sheets hold their frames anywhere and in any size; hosts want a regular grid, so the sequences a system uses are laid out
/// again: a row each, their frames from left to right.
/// </summary>
/// <param name="Stops">The animation stays on its last frame.</param>
public sealed record ParticleTexture(byte[] Png, int Width, int Height, int Columns, int Rows, bool Additive, float Bright, bool Stops)
{
    /// <summary>The material's own $alpha. SpriteCard doesn't have it, the plain shaders do (Black Mesa's dust is drawn at 0.27).</summary>
    public float Opacity { get; init; } = 1;
    /// <summary>$startfadesize and $endfadesize: the game fades it out where it would fill the view. Resonite's particles can't.</summary>
    public bool FadesNear { get; init; }

    /// <summary>Shaders that bend what is behind them; nothing to draw as a picture.</summary>
    static bool Bends(VmtMaterial m) => m.Shader.StartsWith("Refract", StringComparison.OrdinalIgnoreCase);

    /// <param name="problem">Why there is none.</param>
    public static ParticleTexture? Load(MaterialLoader loader, string material, int first, int last, int maxSize, out string? problem)
    {
        problem = null;
        var name = material.Replace('\\', '/').Trim();
        if (name.EndsWith(".vmt", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        if (loader.Load(name) is not { } vmt) { problem = $"material {name} not found"; return null; }
        if (Bends(vmt) || vmt["$basetexture"] is not { Length: > 0 } value) { problem = $"shader {vmt.Shader.ToLowerInvariant()}{(Bends(vmt) ? "" : " without a picture")}"; return null; }
        if (loader.ReadTexture(loader.Resolve("$basetexture", value)) is not { } bytes) { problem = $"texture {value} not found"; return null; }
        var sheet = ParticleSheet.Read(bytes);
        var used = sheet is null ? [] : Used(sheet, first, last);
        var (rgba, w, h) = Decode(bytes, used.Count > 0 ? 4096 : maxSize);
        var additive = vmt.GetBool("$additive");
        if (!additive && !vmt.GetBool("$translucent") && !vmt.GetBool("$alphatest") && !vmt.Shader.StartsWith("Sprite", StringComparison.OrdinalIgnoreCase))
            for (var i = 3; i < rgba.Length; i += 4) rgba[i] = 255;
        var (columns, rows) = (1, 1);
        if (used.Count > 0) (rgba, w, h, columns, rows) = Grid(rgba, w, h, used, maxSize);
        return new(Pictures.Png(rgba, w, h), w, h, columns, rows, additive, vmt.TryGetFloat("$overbrightfactor", out var bright) && bright > 0 ? Math.Min(bright, 8) : 1, used.Count > 0 && used.All(s => s.Stops))
        {
            Opacity = !vmt.Shader.StartsWith("Sprite", StringComparison.OrdinalIgnoreCase) && vmt.TryGetFloat("$alpha", out var opacity) && opacity is > 0 and < 1 ? opacity : 1, // at 0 a proxy moves it
            FadesNear = vmt.TryGetFloat("$endfadesize", out var near) && near is > 0 and < 10,
        };
    }

    /// <summary>A picture made of light: its opacity is multiplied into its colours, as it's only ever added to what is behind it.</summary>
    public static byte[]? Light(MaterialLoader loader, string material, int maxSize, out string? problem)
    {
        problem = null;
        if (loader.Load(material.Replace('\\', '/').Trim()) is not { } vmt) { problem = $"material {material} not found"; return null; }
        if (vmt["$basetexture"] is not { Length: > 0 } value || loader.ReadTexture(loader.Resolve("$basetexture", value)) is not { } bytes) { problem = $"no texture in {material}"; return null; }
        var (rgba, w, h) = Decode(bytes, maxSize);
        for (var i = 0; i < rgba.Length; i += 4)
        {
            if (rgba[i + 3] is var a and < 255) for (var c = 0; c < 3; c++) rgba[i + c] = (byte)MathF.Round(rgba[i + c] * MathF.Pow(a / 255f, 1 / 2.2f));
            rgba[i + 3] = 255;
        }
        return Pictures.Png(rgba, w, h);
    }

    static IReadOnlyList<SheetSequence> Used(IReadOnlyList<SheetSequence> sheet, int first, int last)
    {
        if (first > last) (first, last) = (last, first);
        var found = sheet.Where(s => s.Number >= first && s.Number <= last).ToList();
        return found.Count > 0 ? found : [sheet[0]];
    }

    static (byte[] Rgba, int W, int H) Decode(byte[] bytes, int maxSize)
    {
        if (!VtfTexture.NativeAvailable) return ManagedVtf.Decode(bytes, maxSize) is var (rgba, w, h) ? (rgba, w, h) : throw new InvalidDataException("the texture can't be read");
        using var vtf = VtfTexture.Load(bytes);
        if (!vtf.HasImageData) throw new InvalidDataException("the texture has no picture");
        var mip = 0;
        while (mip + 1 < vtf.MipCount && Math.Max(vtf.MipWidth(mip), vtf.MipHeight(mip)) > maxSize) mip++;
        return (vtf.DecodeRgba8(mip), vtf.MipWidth(mip), vtf.MipHeight(mip));
    }

    /// <summary>Every row gets as many cells as the longest sequence has frames: short loops repeat, those that stop hold their last frame.</summary>
    internal static (byte[] Rgba, int W, int H, int Columns, int Rows) Grid(byte[] rgba, int w, int h, IReadOnlyList<SheetSequence> used, int maxSize)
    {
        const int MostColumns = 64;
        var columns = Math.Min(used.Max(s => s.Frames.Count), MostColumns);
        var rows = used.Count;
        float Wide(SheetFrame f) => MathF.Abs(f.Right - f.Left) * w;
        float High(SheetFrame f) => MathF.Abs(f.Bottom - f.Top) * h;
        var frames = used.SelectMany(s => s.Frames).ToList();
        var scale = MathF.Min(1, MathF.Min(maxSize / (frames.Max(Wide) * columns), maxSize / (frames.Max(High) * rows)));
        int cw = Math.Max(1, (int)(frames.Max(Wide) * scale)), ch = Math.Max(1, (int)(frames.Max(High) * scale));
        var result = new byte[cw * columns * ch * rows * 4];
        for (var r = 0; r < rows; r++)
            for (var c = 0; c < columns; c++)
            {
                var s = used[r];
                var n = s.Frames.Count > MostColumns ? c * s.Frames.Count / MostColumns : c;
                var f = s.Frames[s.Stops ? Math.Min(n, s.Frames.Count - 1) : n % s.Frames.Count];
                for (var y = 0; y < ch; y++)
                    for (var x = 0; x < cw; x++)
                        Sample((f.Left + (f.Right - f.Left) * (x + 0.5f) / cw) * w, (f.Top + (f.Bottom - f.Top) * (y + 0.5f) / ch) * h, f, result.AsSpan(((r * ch + y) * cw * columns + c * cw + x) * 4, 4));
            }
        return (result, cw * columns, ch * rows, columns, rows);

        // The average of the texels under the new one; never any of the frame next door.
        void Sample(float px, float py, SheetFrame f, Span<byte> to)
        {
            float halfW = MathF.Max(0.5f, Wide(f) / cw / 2), halfH = MathF.Max(0.5f, High(f) / ch / 2);
            int left = (int)MathF.Floor(MathF.Min(f.Left, f.Right) * w), right = (int)MathF.Ceiling(MathF.Max(f.Left, f.Right) * w) - 1;
            int top = (int)MathF.Floor(MathF.Min(f.Top, f.Bottom) * h), bottom = (int)MathF.Ceiling(MathF.Max(f.Top, f.Bottom) * h) - 1;
            int x0 = Within((int)MathF.Round(px - halfW), left, right, w), x1 = Math.Max(x0, Within((int)MathF.Round(px + halfW) - 1, left, right, w));
            int y0 = Within((int)MathF.Round(py - halfH), top, bottom, h), y1 = Math.Max(y0, Within((int)MathF.Round(py + halfH) - 1, top, bottom, h));
            Span<int> sum = stackalloc int[4];
            var n = 0;
            for (var y = y0; y <= y1; y++)
                for (var x = x0; x <= x1; x++, n++)
                    for (var k = 0; k < 4; k++) sum[k] += rgba[(y * w + x) * 4 + k];
            for (var k = 0; k < 4; k++) to[k] = (byte)(sum[k] / n);
        }
        static int Within(int v, int low, int high, int size) => Math.Clamp(Math.Clamp(v, low, Math.Max(low, high)), 0, size - 1);
    }
}
