using System.Numerics;

namespace SourceFormats.Models;

/// <summary>mstudiovertex_t (48 bytes): up to 3 bone weights, position, normal, UV (Source units, Z-up, V down).</summary>
public readonly record struct StudioVertex(
    Vector3 Position, Vector3 Normal, Vector2 UV, int BoneCount, byte Bone0, byte Bone1, byte Bone2, Vector3 Weights)
{
    public float WeightSum
    {
        get
        {
            var sum = 0f;
            for (var i = 0; i < BoneCount && i < 3; i++) sum += Weights[i];
            return sum;
        }
    }
}

/// <summary>
/// Vertex data (.vvd, IDSV v4). <see cref="Vertices"/> and <see cref="Tangents"/> hold the LOD0 order the MDL and VTX index into,
/// with the fixup table already applied (public/studio.h `Studio_LoadVertexes`).
/// </summary>
public sealed class VvdFile
{
    public int Version { get; private init; }
    public int Checksum { get; private init; }
    public int LodCount { get; private init; }
    public IReadOnlyList<int> LodVertexCounts { get; private init; } = [];
    public int FixupCount { get; private init; }
    public StudioVertex[] Vertices { get; private init; } = [];
    /// <summary>xyz tangent, w = bitangent sign. Empty when the file has no tangent block.</summary>
    public Vector4[] Tangents { get; private init; } = [];

    public static VvdFile Load(byte[] data, string what = "vvd", int lod = 0)
    {
        var b = new BinaryView(data, what);
        if (data.Length < 64 || !data.AsSpan(0, 4).SequenceEqual("IDSV"u8)) throw new InvalidDataException($"{what}: not an IDSV vertex file");
        var version = b.I32(4);
        if (version != 4) throw new InvalidDataException($"{what}: unsupported VVD version {version}");
        var lodCount = b.I32(12);
        var lodCounts = Enumerable.Range(0, 8).Select(i => b.I32(16 + 4 * i)).ToArray();
        var numFixups = b.I32(48);
        var fixupStart = b.I32(52);
        var vertexStart = b.I32(56);
        var tangentStart = b.I32(60);
        if (lod < 0 || lod >= Math.Max(1, lodCount)) throw new ArgumentOutOfRangeException(nameof(lod));

        // The file stores numLODVertexes[0] vertices (and as many tangents); fixups only reorder/drop them.
        var rawCount = lodCounts[0];
        b.Check(vertexStart, rawCount, 48, "vertices");
        var hasTangents = tangentStart > 0 && tangentStart + (long)rawCount * 16 <= data.Length;

        // Fixups copy ranges of the raw array in order, keeping those used by the requested LOD.
        var order = new List<(int Start, int Count)>();
        if (numFixups == 0) order.Add((0, lodCounts[lod]));
        else
        {
            b.Check(fixupStart, numFixups, 12, "fixups");
            for (var i = 0; i < numFixups; i++)
            {
                var f = fixupStart + 12 * i;
                if (b.I32(f) >= lod) order.Add((b.I32(f + 4), b.I32(f + 8)));
            }
        }
        var total = order.Sum(r => r.Count);
        if (order.Any(r => r.Start < 0 || r.Count < 0 || r.Start + r.Count > rawCount))
            throw new InvalidDataException($"{what}: vertex range outside the {rawCount} stored vertices");

        var verts = new StudioVertex[total];
        var tangents = hasTangents ? new Vector4[total] : [];
        var n = 0;
        foreach (var (start, count) in order)
            for (var i = start; i < start + count; i++, n++)
            {
                var o = vertexStart + 48L * i;
                verts[n] = new StudioVertex(b.Vec3(o + 16), b.Vec3(o + 28), b.Vec2(o + 40), b.U8(o + 15),
                    b.U8(o + 12), b.U8(o + 13), b.U8(o + 14), b.Vec3(o));
                if (hasTangents) tangents[n] = b.Vec4(tangentStart + 16L * i);
            }

        return new VvdFile
        {
            Version = version, Checksum = b.I32(8), LodCount = lodCount, LodVertexCounts = lodCounts, FixupCount = numFixups,
            Vertices = verts, Tangents = tangents,
        };
    }
}
