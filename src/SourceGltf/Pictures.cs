using System.Buffers.Binary;
using System.IO.Compression;
using SharpGLTF.Materials;
using SharpGLTF.Memory;
using StbImageWriteSharp;

namespace SourceGltf;

/// <summary>Makes picture files on the other processors while the export goes on: they fill in when <see cref="Finish"/> is called, before the file is written.</summary>
sealed class Pictures(int jpegQuality)
{
    readonly List<Task> tasks = [];
    // Raw pixels are big: 4 MB for 1024x1024. No more than this many wait at a time.
    readonly SemaphoreSlim room = new(Math.Max(4, Environment.ProcessorCount * 2));

    public int Count => tasks.Count;

    /// <param name="prepare">Changes the pixels first and says whether any is see-through.</param>
    public ImageBuilder Add(byte[] rgba, int w, int h, string name, Func<byte[], bool> prepare)
    {
        var image = ImageBuilder.From(Blank, name);
        room.Wait();
        tasks.Add(Task.Run(() =>
        {
            try { var alpha = prepare(rgba); image.Content = new MemoryImage(Encode(rgba, w, h, alpha, jpegQuality)); }
            finally { room.Release(); }
        }));
        return image;
    }

    public void Finish() => Task.WhenAll(tasks).GetAwaiter().GetResult();

    /// <summary>PNG when any pixel is translucent, else JPEG at <paramref name="quality"/>.</summary>
    public static byte[] Encode(byte[] rgba, int w, int h, bool alpha, int quality)
    {
        if (alpha) return Png(rgba, w, h);
        using var ms = new MemoryStream();
        new ImageWriter().WriteJpg(rgba, w, h, ColorComponents.RedGreenBlueAlpha, ms, quality);
        return ms.ToArray();
    }

    static readonly uint[] Table = [.. Enumerable.Range(0, 256).Select(n => { var c = (uint)n; for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1; return c; })];

    // Stands in until the real one is ready; SharpGLTF looks at the first bytes.
    static readonly MemoryImage Blank = new(Png([0, 0, 0, 255], 1, 1));

    static uint Crc(ReadOnlySpan<byte> data)
    {
        var c = uint.MaxValue;
        foreach (var b in data) c = Table[(byte)(c ^ b)] ^ (c >> 8);
        return ~c;
    }

    /// <summary>RGBA8 as PNG: several times faster than StbImageWrite, which searches long for a few percent.</summary>
    public static byte[] Png(ReadOnlySpan<byte> rgba, int w, int h)
    {
        var stride = w * 4;
        using var packed = new MemoryStream();
        using (var z = new ZLibStream(packed, CompressionLevel.Fastest, leaveOpen: true))
        {
            byte[] none = new byte[stride], left = new byte[stride + 1], up = new byte[stride + 1];
            (left[0], up[0]) = (1, 2); // the row's filter
            for (var y = 0; y < h; y++)
            {
                var row = rgba.Slice(y * stride, stride);
                var above = y == 0 ? none : rgba.Slice((y - 1) * stride, stride);
                long a = 0, b = 0;
                for (var i = 0; i < stride; i++)
                {
                    var l = (byte)(row[i] - (i >= 4 ? row[i - 4] : 0));
                    var u = (byte)(row[i] - above[i]);
                    (left[i + 1], up[i + 1]) = (l, u);
                    a += Math.Abs((int)(sbyte)l);
                    b += Math.Abs((int)(sbyte)u);
                }
                z.Write(a < b ? left : up);
            }
        }
        using var ms = new MemoryStream();
        ms.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var head = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(head, w);
        BinaryPrimitives.WriteInt32BigEndian(head.AsSpan(4), h);
        (head[8], head[9]) = (8, 6); // 8 bits, RGBA
        Chunk("IHDR"u8, head);
        Chunk("IDAT"u8, packed.GetBuffer().AsSpan(0, (int)packed.Length));
        Chunk("IEND"u8, []);
        return ms.ToArray();

        void Chunk(ReadOnlySpan<byte> name, ReadOnlySpan<byte> data)
        {
            Span<byte> number = stackalloc byte[4];
            BinaryPrimitives.WriteInt32BigEndian(number, data.Length);
            ms.Write(number);
            var from = (int)ms.Length;
            ms.Write(name);
            ms.Write(data);
            BinaryPrimitives.WriteUInt32BigEndian(number, Crc(ms.GetBuffer().AsSpan(from, (int)ms.Length - from)));
            ms.Write(number);
        }
    }
}
