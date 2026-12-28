using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace SourceFormats.Models;

/// <summary>Bounds-checked little-endian reads at absolute offsets; every bad offset becomes an <see cref="InvalidDataException"/>.</summary>
readonly struct BinaryView(byte[] data, string what, int dataStart = 0, int? dataEnd = null)
{
    public readonly byte[] Data = data;
    public int Length => Data.Length;
    int End => dataEnd ?? Data.Length;

    public ReadOnlySpan<byte> Span(long offset, long length)
    {
        if (offset < dataStart || length < 0 || offset > End || length > End - offset)
            throw new InvalidDataException($"{what}: read of {length} bytes at {offset} is outside the range [{dataStart}, {End})");
        return Data.AsSpan((int)offset, (int)length);
    }

    public void Check(long offset, long count, int stride, string field)
    {
        if (count < 0 || count > 1_000_000 || offset < dataStart || offset + count * stride > End)
            throw new InvalidDataException($"{what}: {field} ({count} x {stride} bytes at {offset}) is outside the range [{dataStart}, {End})");
    }

    public int I32(long o) => BinaryPrimitives.ReadInt32LittleEndian(Span(o, 4));
    public short I16(long o) => BinaryPrimitives.ReadInt16LittleEndian(Span(o, 2));
    public ushort U16(long o) => BinaryPrimitives.ReadUInt16LittleEndian(Span(o, 2));
    public byte U8(long o) => Span(o, 1)[0];
    public float F32(long o) => BinaryPrimitives.ReadSingleLittleEndian(Span(o, 4));
    public float F16(long o) => (float)BitConverter.Int16BitsToHalf(I16(o));
    public Vector2 Vec2(long o) => new(F32(o), F32(o + 4));
    public Vector3 Vec3(long o) => new(F32(o), F32(o + 4), F32(o + 8));
    public Vector4 Vec4(long o) => new(F32(o), F32(o + 4), F32(o + 8), F32(o + 12));
    public Quaternion Quat(long o) => new(F32(o), F32(o + 4), F32(o + 8), F32(o + 12));

    /// <summary>matrix3x4_t (row-major 3x4, translation in column 3) as a System.Numerics matrix (row vectors, translation in M41-M43).</summary>
    public Matrix4x4 Mat3x4(long o) => new(
        F32(o), F32(o + 16), F32(o + 32), 0,
        F32(o + 4), F32(o + 20), F32(o + 36), 0,
        F32(o + 8), F32(o + 24), F32(o + 40), 0,
        F32(o + 12), F32(o + 28), F32(o + 44), 1);

    /// <summary>Null-terminated string at an absolute offset; offset 0 relative to a struct means "none" for the callers.</summary>
    public string CString(long o)
    {
        if (o < dataStart || o >= End) throw new InvalidDataException($"{what}: string offset {o} is outside the range [{dataStart}, {End})");
        var end = Array.IndexOf(Data, (byte)0, (int)o, End - (int)o);
        if (end < 0) end = End;
        return Encoding.UTF8.GetString(Data, (int)o, end - (int)o);
    }

    /// <summary>A string referenced by an `sz*index` field relative to <paramref name="structStart"/>; 0 means empty.</summary>
    public string RelString(long structStart, int index) => index == 0 ? "" : CString(structStart + index);

    public string FixedString(long o, int length)
    {
        var s = Span(o, length);
        var end = s.IndexOf((byte)0);
        return Encoding.UTF8.GetString(end < 0 ? s : s[..end]);
    }
}
