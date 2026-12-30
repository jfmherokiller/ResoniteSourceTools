using System.Buffers.Binary;
using System.Runtime.InteropServices;
using sourcepp.vtfpp;

namespace SourceFormats.Textures;

/// <summary>
/// A decoded-on-demand VTF (7.0-7.5 Valve, 7.6 Strata) backed by sourcepp vtfpp (native, MIT).
/// Formats are remapped per file by vtfpp (pre-7.5 enum shift, DXT1 one-bit alpha, HDR-compressed BGRA8888/RGBA16161616).
/// </summary>
public sealed class VtfTexture : IDisposable
{
    readonly VTF vtf;

    VtfTexture(VTF vtf) => this.vtf = vtf;

    /// <summary>
    /// Parses a VTF. <paramref name="hdr"/> marks `.hdr.vtf` files, whose BGRA8888/RGBA16161616 data is
    /// HDR-compressed (vtfpp VTF.cpp postHeaderReadTransform); <see cref="Load(Stream, string)"/> sets it from the name.
    /// </summary>
    public static VtfTexture Load(ReadOnlySpan<byte> data, bool hdr = false)
    {
        CheckHeader(data);
        var v = new VTF(data, false, hdr);
        if (!v) { v.Dispose(); throw new InvalidDataException("vtfpp rejected the VTF"); }
        // vtfpp slices mips out of the image resource without a bounds check (VTF::getImageDataRaw → span::subspan).
        var have = v.GetResourceWithType(Resource.Type.IMAGE_DATA)?.Data.Length ?? 0;
        var need = v.HasImageData
            ? ImageFormatDetails.GetDataLength(v.Format, v.MipCount, v.FrameCount, v.FaceCount, v.Width(), v.Height(), v.Depth())
            : 0;
        if (have < need) { v.Dispose(); throw new InvalidDataException($"truncated image data: {have} of {need} bytes"); }
        return new(v);
    }

    // vtfpp's BufferStream throws std::overflow_error on a short read, and nothing in the C API catches it, so the process
    // aborts. Mirror every header read it does (VTF.cpp `VTF::VTF`, PC branch) before handing the bytes over.
    static void CheckHeader(ReadOnlySpan<byte> d)
    {
        if (HeaderProbes.VtfVersion(d) is not (7, var minor)) throw new InvalidDataException("not a VTF 7.x file");
        if (minor > 6) throw new InvalidDataException($"unsupported VTF 7.{minor}");
        var headerSize = d.Length >= 16 ? BinaryPrimitives.ReadUInt32LittleEndian(d[12..]) : uint.MaxValue;
        var fixedEnd = minor < 2 ? 63 : 65; // through depth
        if (d.Length < fixedEnd || headerSize > d.Length) throw new InvalidDataException("truncated VTF header");
        if (minor >= 3)
        {
            if (d.Length < 80) throw new InvalidDataException("truncated VTF header");
            var count = BinaryPrimitives.ReadUInt32LittleEndian(d[68..]);
            if (count > 64 || 80 + 8 * count > d.Length) throw new InvalidDataException($"bad VTF resource count {count}");
            var spans = new List<(uint Type, uint Offset)>();
            for (var i = 0; i < count; i++)
            {
                var entry = d.Slice(80 + 8 * i, 8);
                if ((entry[3] & 0x02) != 0) continue; // LOCAL_DATA: the 4 bytes are the value
                var offset = BinaryPrimitives.ReadUInt32LittleEndian(entry[4..]);
                if (offset > d.Length) throw new InvalidDataException("VTF resource offset past the end of the file");
                spans.Add((BinaryPrimitives.ReadUInt32LittleEndian(entry) & 0xffffff, offset));
            }
            // vtfpp sorts resources by offset; each one runs to the next, the last to the end of the file.
            spans.Sort((a, b) => a.Offset.CompareTo(b.Offset));
            var fileLength = (uint)d.Length;
            int Length(int i) => (int)((i + 1 < spans.Count ? spans[i + 1].Offset : fileLength) - spans[i].Offset);
            var aux = spans.FindIndex(r => r.Type == (uint)Resource.Type.AUX_COMPRESSION);
            var image = spans.FindIndex(r => r.Type == (uint)Resource.Type.IMAGE_DATA);
            if (minor >= 6 && aux >= 0 && image >= 0 && Length(aux) >= 8)
            {
                // Strata AXC: u32 size, u32 level|method<<16, then one compressed length per mip/frame/face (slices share one),
                // read against the image span. vtfpp's length getter is off by one at the end of the resource, so require all of them.
                var a = d.Slice((int)spans[aux].Offset, Length(aux));
                if ((BinaryPrimitives.ReadUInt32LittleEndian(a[4..]) & 0xffff) != 0)
                {
                    var faces = (BinaryPrimitives.ReadUInt32LittleEndian(d[20..]) & 0x4000) != 0 ? 6 : 1; // TEXTUREFLAGS_ENVMAP; 7.6 has no spheremap
                    var entries = d[56] * BinaryPrimitives.ReadUInt16LittleEndian(d[24..]) * faces;
                    if (a.Length < 8 + 4 * entries) throw new InvalidDataException("truncated VTF compression info");
                    long total = 0;
                    for (var i = 0; i < entries; i++) total += BinaryPrimitives.ReadUInt32LittleEndian(a[(8 + 4 * i)..]);
                    if (total > Length(image)) throw new InvalidDataException("VTF compressed image data past the end of the file");
                }
            }
        }
        else
        {
            // Header padded to 16 bytes, then the DXT1 thumbnail.
            var pos = (fixedEnd + 15) & ~15;
            int tw = d[61], th = d[62];
            var thumb = tw == 0 || th == 0 ? 0 : Math.Max(1, (tw + 3) / 4) * Math.Max(1, (th + 3) / 4) * 8;
            if (pos + thumb > d.Length) throw new InvalidDataException("truncated VTF thumbnail");
        }
    }

    public static VtfTexture Load(Stream stream, string path)
    {
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return Load(ms.GetBuffer().AsSpan(0, (int)ms.Length), IsHdrName(path));
    }

    public static bool IsHdrName(string path) => path.EndsWith(".hdr.vtf", StringComparison.OrdinalIgnoreCase);

    /// <summary>True when vtfpp's native library loads for this process (runtimes/&lt;rid&gt;/native in the sourcepp package).</summary>
    public static bool NativeAvailable => nativeAvailable.Value;

    static readonly Lazy<bool> nativeAvailable = new(() =>
    {
        try { return NativeLibrary.TryLoad("sourcepp_vtfppc", typeof(VTF).Assembly, null, out _); }
        catch (Exception e) when (e is DllNotFoundException or BadImageFormatException) { return false; } // thrown by custom load contexts
    });

    public int MinorVersion => (int)vtf.Version;
    public int Width => vtf.Width();
    public int Height => vtf.Height();
    public int Depth => vtf.Depth();
    public int MipCount => vtf.MipCount;
    public int FrameCount => vtf.FrameCount;
    /// <summary>1; 6 for cubemaps, 7 for pre-7.5 cubemaps that also store a spheremap face.</summary>
    public int FaceCount => vtf.FaceCount;
    public ImageFormat Format => vtf.Format;
    public VTF.Flags Flags => vtf.VtfFlags;
    public bool IsCubemap => FaceCount >= 6;
    public bool HasImageData => vtf.HasImageData;
    public bool IsSrgb => vtf.IsSrgb;
    public bool IsNormalMap => (Flags & VTF.Flags.V0_NORMAL) != 0;
    public (float R, float G, float B) Reflectivity => vtf.Reflectivity;

    /// <summary>Float formats and the HDR-compressed variants; decode these with <see cref="DecodeRgbaFloat"/>.</summary>
    public bool IsHdr => ImageFormatDetails.Decimal(Format) || Format is ImageFormat.SOURCEPP_BGRA8888_HDR
        or ImageFormat.SOURCEPP_RGBA16161616_HDR or ImageFormat.SOURCEPP_CONSOLE_RGBA16161616_HDR;

    public int MipWidth(int mip) => vtf.Width(checked((byte)mip));
    public int MipHeight(int mip) => vtf.Height(checked((byte)mip));

    /// <summary>RGBA8888, row-major from the top-left, MipWidth*MipHeight*4 bytes (one slice).</summary>
    public byte[] DecodeRgba8(int mip = 0, int frame = 0, int face = 0, int slice = 0) =>
        Check(vtf.GetImageDataAsRGBA8888(checked((byte)mip), checked((ushort)frame), checked((byte)face), checked((ushort)slice)), mip, 4);

    /// <summary>RGBA32F (linear for HDR sources), MipWidth*MipHeight*4 floats.</summary>
    public float[] DecodeRgbaFloat(int mip = 0, int frame = 0, int face = 0, int slice = 0)
    {
        var bytes = Check(vtf.GetImageDataAs(ImageFormat.RGBA32323232F, checked((byte)mip), checked((ushort)frame), checked((byte)face), checked((ushort)slice)), mip, 16);
        return MemoryMarshal.Cast<byte, float>(bytes).ToArray();
    }

    /// <summary>The stored bytes of one image (still compressed for DXT/BC formats).</summary>
    public ReadOnlySpan<byte> RawImage(int mip = 0, int frame = 0, int face = 0, int slice = 0) =>
        vtf.GetImageDataRaw(checked((byte)mip), checked((ushort)frame), checked((byte)face), checked((ushort)slice));

    byte[] Check(byte[] data, int mip, int bytesPerPixel)
    {
        var expected = MipWidth(mip) * MipHeight(mip) * bytesPerPixel;
        if (data.Length != expected) throw new InvalidDataException($"vtfpp decoded {data.Length} bytes, expected {expected} ({Format}, mip {mip})");
        return data;
    }

    public override string ToString() =>
        $"VTF 7.{MinorVersion} {Format} {Width}x{Height}{(Depth > 1 ? $"x{Depth}" : "")} mips={MipCount} frames={FrameCount}{(IsCubemap ? " cubemap" : "")}{(IsSrgb ? " srgb" : "")}";

    public void Dispose() => vtf.Dispose();
}
