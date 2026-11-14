namespace SourceFormats.Models;

/// <summary>OptimizedModel::StripHeader_t. Indices are a range of the strip group's index list. Flag meanings depend on the branch (see <see cref="SourceModel"/>).</summary>
public readonly record struct VtxStrip(int IndexOffset, int IndexCount, int VertexOffset, int VertexCount, int BoneCount, int Flags);

/// <summary>OptimizedModel::StripGroupHeader_t: <see cref="MeshVertexIds"/> maps each group vertex to its mesh-relative VVD vertex.</summary>
public sealed record VtxStripGroup(int Flags, ushort[] MeshVertexIds, ushort[] Indices, IReadOnlyList<VtxStrip> Strips);

public sealed record VtxMesh(int Flags, IReadOnlyList<VtxStripGroup> StripGroups);
public sealed record VtxLod(float SwitchPoint, IReadOnlyList<VtxMesh> Meshes);
public sealed record VtxModel(IReadOnlyList<VtxLod> Lods);
public sealed record VtxBodyPart(IReadOnlyList<VtxModel> Models);

/// <summary>
/// Optimized strip data (.dx90.vtx / .vtx, version 7). The strip group and strip headers grew by 8 bytes on the
/// Portal 2 branch (topology fields) without a version bump, so the layout is picked per file (<see cref="ExtendedHeaders"/>).
/// </summary>
public sealed class VtxFile
{
    public int Version { get; private init; }
    public int Checksum { get; private init; }
    public int LodCount { get; private init; }
    public int MaxBonesPerVertex { get; private init; }
    /// <summary>True for 33-byte strip groups / 35-byte strips (numTopologyIndices + topologyOffset), false for 25/27.</summary>
    public bool ExtendedHeaders { get; private init; }
    public IReadOnlyList<VtxBodyPart> BodyParts { get; private init; } = [];

    /// <param name="preferExtended">Layout tried first (MDL v49 → true); the other is tried when the first doesn't validate.</param>
    public static VtxFile Load(byte[] data, string what = "vtx", bool preferExtended = false)
    {
        var b = new BinaryView(data, what);
        if (data.Length < 36) throw new InvalidDataException($"{what}: truncated header");
        var version = b.I32(0);
        if (version != 7) throw new InvalidDataException($"{what}: unsupported VTX version {version}");
        InvalidDataException? first = null;
        foreach (var extended in new[] { preferExtended, !preferExtended })
        {
            try
            {
                return new VtxFile
                {
                    Version = version, MaxBonesPerVertex = b.I32(12), Checksum = b.I32(16), LodCount = b.I32(20),
                    ExtendedHeaders = extended, BodyParts = ReadBodyParts(b, extended),
                };
            }
            catch (InvalidDataException e) { first ??= e; }
        }
        throw first!;
    }

    static IReadOnlyList<VtxBodyPart> ReadBodyParts(BinaryView b, bool ext) =>
        Array(b, b.I32(28), b.I32(32), 8, o => new VtxBodyPart(
            Array(b, b.I32(o), o + b.I32(o + 4), 8, m => new VtxModel(
                Array(b, b.I32(m), m + b.I32(m + 4), 12, l => new VtxLod(b.F32(l + 8),
                    Array(b, b.I32(l), l + b.I32(l + 4), 9, me => new VtxMesh(b.U8(me + 8),
                        Array(b, b.I32(me), me + b.I32(me + 4), ext ? 33 : 25, sg => ReadStripGroup(b, sg, ext))))))))));

    static VtxStripGroup ReadStripGroup(BinaryView b, long o, bool ext)
    {
        int numVerts = b.I32(o), vertOffset = b.I32(o + 4), numIndices = b.I32(o + 8), indexOffset = b.I32(o + 12);
        int numStrips = b.I32(o + 16), stripOffset = b.I32(o + 20);
        b.Check(o + vertOffset, numVerts, 9, "strip group vertices");
        b.Check(o + indexOffset, numIndices, 2, "strip group indices");
        var ids = new ushort[numVerts];
        for (var i = 0; i < numVerts; i++) ids[i] = b.U16(o + vertOffset + 9L * i + 4); // Vertex_t.origMeshVertID
        var indices = new ushort[numIndices];
        for (var i = 0; i < numIndices; i++)
        {
            indices[i] = b.U16(o + indexOffset + 2L * i);
            if (indices[i] >= numVerts) throw new InvalidDataException($"index {indices[i]} past {numVerts} strip group vertices");
        }
        var strips = Array(b, numStrips, o + stripOffset, ext ? 35 : 27, s => new VtxStrip(
            b.I32(s + 4), b.I32(s), b.I32(s + 12), b.I32(s + 8), b.I16(s + 16), b.U8(s + 18)));
        // Strips tile the group's index list; a wrong header size shows up as ranges that don't fit.
        foreach (var s in strips)
            if (s.IndexOffset < 0 || s.IndexCount < 0 || s.IndexOffset + s.IndexCount > numIndices || s.VertexOffset < 0 || s.VertexOffset + s.VertexCount > numVerts)
                throw new InvalidDataException("strip range outside its strip group");
        if (strips.Sum(s => s.IndexCount) != numIndices) throw new InvalidDataException("strips don't cover their strip group");
        return new VtxStripGroup(b.U8(o + 24), ids, indices, strips);
    }

    static IReadOnlyList<T> Array<T>(BinaryView b, int count, long offset, int stride, Func<long, T> read)
    {
        if (count == 0) return [];
        b.Check(offset, count, stride, "vtx array");
        var list = new T[count];
        for (var i = 0; i < count; i++) list[i] = read(offset + (long)i * stride);
        return list;
    }
}
