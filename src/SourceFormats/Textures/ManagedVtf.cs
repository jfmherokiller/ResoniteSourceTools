using System.Buffers.Binary;
using System.Numerics;

namespace SourceFormats.Textures;

/// <summary>
/// Managed decoder for the formats nearly every VTF uses (DXT1/3/5 and plain 8-bit layouts), 7.0-7.5, first face. It stands in when vtfpp's
/// native library can't load (sourcepp 2026.11.1 needs glibc 2.43 on Linux and the VC++ runtime on Windows); <see cref="VtfTexture"/> stays the full reader.
/// </summary>
public static class ManagedVtf
{
    // vtf.h ImageFormat values.
    enum Format { Rgba8888 = 0, Abgr8888 = 1, Rgb888 = 2, Bgr888 = 3, I8 = 5, Ia88 = 6, A8 = 8, Bgra8888 = 12, Dxt1 = 13, Dxt3 = 14, Dxt5 = 15, Bgrx8888 = 16, Dxt1OneBitAlpha = 20, Rgba16161616F = 24 }

    /// <summary>
    /// RGBA8 of the largest mip whose sides are at most <paramref name="maxSize"/> (the smallest mip if none is).
    /// Throws <see cref="InvalidDataException"/> for broken files and <see cref="NotSupportedException"/> for formats it doesn't know.
    /// </summary>
    public static (byte[] Rgba, int Width, int Height) Decode(ReadOnlySpan<byte> d, int maxSize = int.MaxValue, int frame = 0)
    {
        if (d.Length >= 63 && BinaryPrimitives.ReadInt32LittleEndian(d[52..]) == (int)Format.Rgba16161616F) throw new NotSupportedException("VTF image format 24 needs vtfpp's native library");
        var src = Find(d, maxSize, frame, 0, out var format, out var w, out var h);
        return (Unpack(src, w, h, format), w, h);
    }

    /// <summary>The six sides of a cubemap as linear light, in the order of the file (+X, -X, +Y, -Y, +Z, -Z of the map); null when it isn't one.</summary>
    public static (Vector3[][] Sides, int Size)? DecodeCube(ReadOnlySpan<byte> d, int maxSize = int.MaxValue)
    {
        if (HeaderProbes.VtfVersion(d) is not (7, _) || d.Length < 63 || (BinaryPrimitives.ReadUInt32LittleEndian(d[20..]) & 0x4000) == 0 || U16(d, 16) != U16(d, 18)) return null;
        var sides = new Vector3[6][];
        var broken = new bool[6];
        var size = 0;
        for (var side = 0; side < 6; side++)
        {
            var src = Find(d, maxSize, 0, side, out var format, out size, out _);
            var to = sides[side] = new Vector3[size * size];
            if (format == Format.Rgba16161616F)
            {
                // Some of Black Mesa's have a side of leftover memory (bm_c0a0b: the one facing down in 16 of 57). Real ones stay below 16.
                float At(ReadOnlySpan<byte> s, int o)
                {
                    var v = (float)BinaryPrimitives.ReadHalfLittleEndian(s[o..]);
                    if (v is >= 0 and <= 16) return v;
                    broken[side] = true;
                    return 0;
                }
                for (var i = 0; i < to.Length; i++) to[i] = new(At(src, i * 8), At(src, i * 8 + 2), At(src, i * 8 + 4));
                continue;
            }
            var px = Unpack(src, size, size, format);
            static float Linear(byte b) => b / 255f is var c && c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
            for (var i = 0; i < to.Length; i++) to[i] = new(Linear(px[i * 4]), Linear(px[i * 4 + 1]), Linear(px[i * 4 + 2]));
        }
        if (broken.Contains(true))
        {
            var whole = sides.Where((_, i) => !broken[i]).SelectMany(s => s).ToList();
            if (whole.Count == 0) return null;
            var mean = whole.Aggregate(Vector3.Zero, (a, b) => a + b) / whole.Count;
            for (var i = 0; i < 6; i++) if (broken[i]) Array.Fill(sides[i], mean);
        }
        return (sides, size);
    }

    static byte[] Unpack(ReadOnlySpan<byte> src, int w, int h, Format format)
    {
        var rgba = new byte[w * h * 4];
        if (format is Format.Dxt1 or Format.Dxt1OneBitAlpha or Format.Dxt3 or Format.Dxt5) Blocks(src, rgba, w, h, format);
        else Pixels(src, rgba, format);
        return rgba;
    }

    static ReadOnlySpan<byte> Find(ReadOnlySpan<byte> d, int maxSize, int frame, int side, out Format format, out int w, out int h)
    {
        if (HeaderProbes.VtfVersion(d) is not (7, var minor)) throw new InvalidDataException("not a VTF 7.x file");
        if (minor > 5) throw new NotSupportedException($"VTF 7.{minor} needs vtfpp's native library");
        if (d.Length < 63) throw new InvalidDataException("truncated VTF header");
        int headerSize = BinaryPrimitives.ReadInt32LittleEndian(d[12..]), width = U16(d, 16), height = U16(d, 18), frames = Math.Max(1, (int)U16(d, 24)), start = U16(d, 26);
        var envmap = (BinaryPrimitives.ReadUInt32LittleEndian(d[20..]) & 0x4000) != 0; // TEXTUREFLAGS_ENVMAP
        format = (Format)BinaryPrimitives.ReadInt32LittleEndian(d[52..]);
        int mips = d[56], depth = minor >= 2 && d.Length >= 65 ? Math.Max(1, (int)U16(d, 63)) : 1;
        if (!Enum.IsDefined(format)) throw new NotSupportedException($"VTF image format {(int)format} needs vtfpp's native library");
        if (width == 0 || height == 0 || width > 16384 || height > 16384 || mips is 0 or > 15) throw new InvalidDataException($"VTF size {width} x {height}, {mips} mips");
        var faces = envmap ? minor < 5 && start != 0xFFFF ? 7 : 6 : 1; // old cubemaps append a spheremap

        long image = -1;
        if (minor >= 3)
        {
            var count = d.Length >= 80 ? BinaryPrimitives.ReadInt32LittleEndian(d[68..]) : 0;
            for (var i = 0; i < count && i < 64 && 88 + 8 * i <= d.Length; i++)
                if (d[80 + 8 * i] == 0x30 && d[81 + 8 * i] == 0 && d[82 + 8 * i] == 0) image = BinaryPrimitives.ReadUInt32LittleEndian(d[(84 + 8 * i)..]); // VTF_LEGACY_RSRC_IMAGE
        }
        else image = headerSize + (d[61] == 0 || d[62] == 0 ? 0 : Size(Format.Dxt1, d[61], d[62])); // after the DXT1 thumbnail
        if (image < 0) throw new InvalidDataException("VTF has no image data");

        // Mips are stored smallest first; each holds every frame, face and slice.
        var mip = 0;
        while (mip + 1 < mips && Math.Max(width >> mip, height >> mip) > maxSize) mip++;
        for (var m = mips - 1; m > mip; m--) image += Size(format, Dim(width, m), Dim(height, m)) * frames * faces * Dim(depth, m);
        (w, h) = (Dim(width, mip), Dim(height, mip));
        var size = Size(format, w, h);
        image += size * (Math.Clamp(frame, 0, frames - 1) * faces + Math.Clamp(side, 0, faces - 1)) * Dim(depth, mip);
        if (image + size > d.Length) throw new InvalidDataException($"truncated image data: {size} bytes at {image} of {d.Length}");
        return d.Slice((int)image, (int)size);
    }

    /// <summary>The longer side as the game has it.</summary>
    public static int Side(ReadOnlySpan<byte> d) => d.Length >= 20 ? Math.Max((int)U16(d, 16), U16(d, 18)) : 0;

    /// <summary>Frames of an animated texture; 1 when it isn't a VTF.</summary>
    public static int FrameCount(ReadOnlySpan<byte> d) => HeaderProbes.VtfVersion(d) is (7, _) && d.Length >= 26 ? Math.Max(1, (int)U16(d, 24)) : 1;

    static ushort U16(ReadOnlySpan<byte> d, int o) => BinaryPrimitives.ReadUInt16LittleEndian(d[o..]);
    static int Dim(int size, int mip) => Math.Max(1, size >> mip);

    static long Size(Format f, int w, int h) => f switch
    {
        Format.Dxt1 or Format.Dxt1OneBitAlpha => (w + 3L) / 4 * ((h + 3) / 4) * 8,
        Format.Dxt3 or Format.Dxt5 => (w + 3L) / 4 * ((h + 3) / 4) * 16,
        Format.Rgb888 or Format.Bgr888 => 3L * w * h,
        Format.Ia88 => 2L * w * h,
        Format.I8 or Format.A8 => (long)w * h,
        Format.Rgba16161616F => 8L * w * h,
        _ => 4L * w * h,
    };

    static void Pixels(ReadOnlySpan<byte> s, byte[] o, Format f)
    {
        for (int i = 0, p = 0; i < o.Length; i += 4)
        {
            var (r, g, b, a, n) = f switch
            {
                Format.Rgba8888 => (s[p], s[p + 1], s[p + 2], s[p + 3], 4),
                Format.Abgr8888 => (s[p + 3], s[p + 2], s[p + 1], s[p], 4),
                Format.Bgra8888 => (s[p + 2], s[p + 1], s[p], s[p + 3], 4),
                Format.Bgrx8888 => (s[p + 2], s[p + 1], s[p], (byte)255, 4),
                Format.Rgb888 => (s[p], s[p + 1], s[p + 2], (byte)255, 3),
                Format.Bgr888 => (s[p + 2], s[p + 1], s[p], (byte)255, 3),
                Format.Ia88 => (s[p], s[p], s[p], s[p + 1], 2),
                Format.A8 => ((byte)0, (byte)0, (byte)0, s[p], 1),
                _ => (s[p], s[p], s[p], (byte)255, 1),
            };
            (o[i], o[i + 1], o[i + 2], o[i + 3]) = (r, g, b, a);
            p += n;
        }
    }

    // S3TC blocks (EXT_texture_compression_s3tc).
    static void Blocks(ReadOnlySpan<byte> s, byte[] o, int w, int h, Format f)
    {
        var dxt1 = f is Format.Dxt1 or Format.Dxt1OneBitAlpha;
        Span<int> color = stackalloc int[16];
        Span<int> alpha = stackalloc int[8];
        var p = 0;
        for (var by = 0; by < h; by += 4)
            for (var bx = 0; bx < w; bx += 4, p += dxt1 ? 8 : 16)
            {
                var c = s[(dxt1 ? p : p + 8)..];
                int c0 = U16(c, 0), c1 = U16(c, 2);
                var bits = BinaryPrimitives.ReadUInt32LittleEndian(c[4..]);
                var fourColors = !dxt1 || c0 > c1;
                Expand(c0, color); Expand(c1, color[4..]);
                for (var k = 0; k < 3; k++)
                {
                    color[8 + k] = fourColors ? (2 * color[k] + color[4 + k] + 1) / 3 : (color[k] + color[4 + k]) / 2;
                    color[12 + k] = fourColors ? (color[k] + 2 * color[4 + k] + 1) / 3 : 0;
                }
                color[3] = color[7] = color[11] = 255;
                color[15] = fourColors ? 255 : 0;
                var a = dxt1 ? 0 : BinaryPrimitives.ReadUInt64LittleEndian(s[p..]);
                if (f == Format.Dxt5)
                {
                    int a0 = alpha[0] = s[p], a1 = alpha[1] = s[p + 1];
                    for (var k = 2; k < 8; k++) alpha[k] = a0 > a1 ? ((8 - k) * a0 + (k - 1) * a1 + 3) / 7 : k < 6 ? ((6 - k) * a0 + (k - 1) * a1 + 2) / 5 : k == 6 ? 0 : 255;
                }
                for (var i = 0; i < 16; i++)
                {
                    int x = bx + (i & 3), y = by + (i >> 2);
                    if (x >= w || y >= h) continue;
                    var e = color.Slice((int)(bits >> (2 * i) & 3) * 4, 4);
                    var t = (y * w + x) * 4;
                    (o[t], o[t + 1], o[t + 2]) = ((byte)e[0], (byte)e[1], (byte)e[2]);
                    o[t + 3] = f switch
                    {
                        Format.Dxt3 => (byte)((a >> (4 * i) & 15) * 17),
                        Format.Dxt5 => (byte)alpha[(int)(a >> (16 + 3 * i) & 7)],
                        _ => (byte)e[3],
                    };
                }
            }
    }

    static void Expand(int c, Span<int> o)
    {
        int r = c >> 11 & 31, g = c >> 5 & 63, b = c & 31;
        (o[0], o[1], o[2]) = (r << 3 | r >> 2, g << 2 | g >> 4, b << 3 | b >> 2);
    }
}
