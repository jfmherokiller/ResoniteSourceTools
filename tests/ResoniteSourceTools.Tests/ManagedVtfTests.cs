using SourceFormats.Textures;

/// <summary>The managed VTF fallback: exact values for hand-made blocks, and agreement with vtfpp where its native library loads.</summary>
public class ManagedVtfTests
{
    /// <summary>A VTF with <paramref name="mips"/> levels whose bytes come from <paramref name="fill"/>(mip size in bytes, mip).</summary>
    internal static byte[] Vtf(int minor, int format, int width, int height, int mips, Func<int, int, byte[]> fill, bool thumbnail = false)
    {
        var ms = new MemoryStream();
        var w = new BinaryWriter(ms);
        var header = minor >= 3 ? 80 + 8 * (thumbnail ? 2 : 1) : minor == 2 ? 80 : 64;
        w.Write("VTF\0"u8); w.Write(7); w.Write(minor); w.Write(header);
        w.Write((ushort)width); w.Write((ushort)height); w.Write(0); w.Write((ushort)1); w.Write((ushort)0); w.Write(0);
        w.Write(1f); w.Write(1f); w.Write(1f); w.Write(0); w.Write(1f);
        w.Write(format); w.Write((byte)mips);
        w.Write(thumbnail ? 13 : -1); w.Write((byte)(thumbnail ? 4 : 0)); w.Write((byte)(thumbnail ? 4 : 0));
        if (minor >= 2) w.Write((ushort)1);
        if (minor >= 3)
        {
            w.Write(new byte[68 - ms.Length]);
            w.Write(thumbnail ? 2 : 1); w.Write(0L);
            if (thumbnail) { w.Write(0x01); w.Write(header); }
            w.Write(0x30); w.Write(header + (thumbnail ? 8 : 0));
        }
        w.Write(new byte[header - ms.Length]);
        if (thumbnail) w.Write(new byte[8]);
        for (var m = mips - 1; m >= 0; m--)
        {
            int mw = Math.Max(1, width >> m), mh = Math.Max(1, height >> m), blocks = (mw + 3) / 4 * ((mh + 3) / 4);
            w.Write(fill(format switch { 13 or 20 => 8 * blocks, 14 or 15 => 16 * blocks, 2 or 3 => 3 * mw * mh, 6 => 2 * mw * mh, 5 or 8 => mw * mh, _ => 4 * mw * mh }, m));
        }
        return ms.ToArray();
    }

    static byte[] Pixel(byte[] rgba, int i) => rgba[(4 * i)..(4 * i + 4)];

    [Fact]
    public void DecodesDxt1Blocks()
    {
        // Red and blue endpoints; indices 0, 1, 2, 3 along each row. c0 > c1 = four colours, c0 < c1 = three + transparent black.
        byte[] four = [0x00, 0xF8, 0x1F, 0x00, 0xE4, 0xE4, 0xE4, 0xE4], three = [0x1F, 0x00, 0x00, 0xF8, 0xE4, 0xE4, 0xE4, 0xE4];
        var a = ManagedVtf.Decode(Vtf(2, 13, 4, 4, 1, (_, _) => four)).Rgba;
        Assert.Equal([255, 0, 0, 255], Pixel(a, 0));
        Assert.Equal([0, 0, 255, 255], Pixel(a, 1));
        Assert.Equal([170, 0, 85, 255], Pixel(a, 2));
        Assert.Equal([85, 0, 170, 255], Pixel(a, 7));
        var b = ManagedVtf.Decode(Vtf(2, 13, 4, 4, 1, (_, _) => three)).Rgba;
        Assert.Equal([127, 0, 127, 255], Pixel(b, 2));
        Assert.Equal([0, 0, 0, 0], Pixel(b, 3));
    }

    [Theory]
    [InlineData(0, new byte[] { 1, 2, 3, 4 }, new byte[] { 1, 2, 3, 4 })]
    [InlineData(1, new byte[] { 4, 3, 2, 1 }, new byte[] { 1, 2, 3, 4 })]
    [InlineData(2, new byte[] { 1, 2, 3 }, new byte[] { 1, 2, 3, 255 })]
    [InlineData(3, new byte[] { 3, 2, 1 }, new byte[] { 1, 2, 3, 255 })]
    [InlineData(5, new byte[] { 9 }, new byte[] { 9, 9, 9, 255 })]
    [InlineData(6, new byte[] { 9, 7 }, new byte[] { 9, 9, 9, 7 })]
    [InlineData(12, new byte[] { 3, 2, 1, 4 }, new byte[] { 1, 2, 3, 4 })]
    [InlineData(16, new byte[] { 3, 2, 1, 0 }, new byte[] { 1, 2, 3, 255 })]
    public void DecodesPlainFormats(int format, byte[] stored, byte[] rgba) =>
        Assert.Equal(rgba, Pixel(ManagedVtf.Decode(Vtf(2, format, 2, 2, 1, (n, _) => [.. Enumerable.Range(0, n).Select(i => stored[i % stored.Length])])).Rgba, 3));

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(4, false)]
    [InlineData(4, true)]
    [InlineData(5, true)]
    public void PicksTheRequestedMip(int minor, bool thumbnail)
    {
        var data = Vtf(minor, 12, 16, 8, 5, (n, m) => [.. Enumerable.Repeat((byte)(10 * m + 1), n)], thumbnail);
        foreach (var (max, w, h, value) in new[] { (1024, 16, 8, 1), (16, 16, 8, 1), (8, 8, 4, 11), (7, 4, 2, 21), (1, 1, 1, 41), (0, 1, 1, 41) })
        {
            var (rgba, width, height) = ManagedVtf.Decode(data, max);
            Assert.Equal((w, h), (width, height));
            Assert.All(rgba, b => Assert.Equal(value, b));
        }
        for (var n = 0; n < data.Length; n += 13) Assert.Throws<InvalidDataException>(() => ManagedVtf.Decode(data.AsSpan(0, n)));
        Assert.Throws<NotSupportedException>(() => ManagedVtf.Decode(Vtf(2, 24, 4, 4, 1, (n, _) => new byte[n]))); // RGBA16161616F
    }

    // vtfpp rounds interpolated colours its own way, so compressed formats may differ by a few steps.
    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 0)]
    [InlineData(2, 0)]
    [InlineData(3, 0)]
    [InlineData(5, 0)]
    [InlineData(6, 0)]
    [InlineData(12, 0)]
    [InlineData(13, 3)]
    [InlineData(14, 3)]
    [InlineData(15, 3)]
    public void AgreesWithVtfpp(int format, int tolerance)
    {
        if (!VtfTexture.NativeAvailable) return;
        var random = new Random(format);
        var data = Vtf(4, format, 32, 12, 4, (n, _) => { var b = new byte[n]; random.NextBytes(b); return b; }, thumbnail: true);
        using var native = VtfTexture.Load(data);
        for (var mip = 0; mip < 4; mip++)
        {
            var (rgba, w, h) = ManagedVtf.Decode(data, 32 >> mip);
            Assert.Equal((native.MipWidth(mip), native.MipHeight(mip)), (w, h));
            var expected = native.DecodeRgba8(mip);
            for (var i = 0; i < rgba.Length; i++) Assert.True(Math.Abs(rgba[i] - expected[i]) <= tolerance, $"mip {mip} byte {i}: {rgba[i]} vs vtfpp {expected[i]}");
        }
    }
}
