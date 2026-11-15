using System.Numerics;
using SourceFormats.Models;

namespace SourceFormats;

/// <summary>
/// ddispinfo_t (public/bspfile.h): 176 bytes in lump v0, 232 in Strata's v1 (uint map face, wider neighbour records).
/// Vertices are <see cref="VertexCount"/> = (2^power + 1)^2 rows from <see cref="DispVertStart"/>, triangles 2 x (2^power)^2 from <see cref="DispTriStart"/>.
/// </summary>
public readonly record struct BspDispInfo(
    Vector3 StartPosition, int DispVertStart, int DispTriStart, int Power, int MinTess, float SmoothingAngle, int Contents, int MapFace,
    int LightmapAlphaStart, int LightmapSamplePositionStart)
{
    /// <summary>Grid posts per side (postSpacing in builddisp.cpp).</summary>
    public int Resolution => (1 << Power) + 1;
    public int VertexCount => Resolution * Resolution;
    public int TriangleCount => 2 << (2 * Power);
}

/// <summary>CDispVert (20 bytes): normalized offset direction, distance, and the WorldVertexTransition blend alpha (0-255).</summary>
public readonly record struct BspDispVert(Vector3 Vector, float Distance, float Alpha);

/// <summary>DISPTRI_TAG_* bits in LUMP_DISP_TRIS (one ushort per triangle).</summary>
public static class BspDispTriTag
{
    public const ushort Surface = 0x1, Walkable = 0x2, Buildable = 0x4, SurfProp1 = 0x8, SurfProp2 = 0x10;
}

/// <summary>
/// One tessellated displacement, built like CCoreDispInfo::GenerateDispSurf / GenerateCollisionSurface (public/builddisp.cpp).
/// Index n = row * <see cref="Resolution"/> + column. Rows step from corner 0 toward corner 1, and columns run from the 0→1 edge to the 3→2 edge.
/// <see cref="Indices"/> are clockwise seen from the face front, the same as <see cref="BspGeometry.TriangulateFace"/>.
/// </summary>
public sealed class DisplacementSurface
{
    public required int Index { get; init; }
    public required BspDispInfo Info { get; init; }
    public int Resolution => Info.Resolution;
    /// <summary>Base face corners in surfedge order, rotated so corner 0 is the one nearest <see cref="BspDispInfo.StartPosition"/>.</summary>
    public required Vector3[] Corners { get; init; }
    /// <summary>Undisplaced grid positions on the base face; texture and lightmap coordinates project from these.</summary>
    public required Vector3[] FlatPositions { get; init; }
    /// <summary>Flat position + vector x distance.</summary>
    public required Vector3[] Positions { get; init; }
    /// <summary>Blend weight 0-1 (alpha / 255): 0 = $basetexture, 1 = $basetexture2 in WorldVertexTransition.</summary>
    public required float[] Alphas { get; init; }
    public required int[] Indices { get; init; }
    /// <summary>DISPTRI_TAG_* per triangle, in <see cref="Indices"/> order.</summary>
    public required ushort[] TriTags { get; init; }

    public (Vector3 Min, Vector3 Max) Bounds()
    {
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        foreach (var p in Positions) { min = Vector3.Min(min, p); max = Vector3.Max(max, p); }
        return (min, max);
    }
}

/// <summary>Displacement lumps of one BSP (26 DISPINFO, 33 DISP_VERTS, 48 DISP_TRIS); each stride is picked by its lump version.</summary>
public sealed class BspDisplacements
{
    public required BspDispInfo[] Infos { get; init; }
    public required BspDispVert[] Verts { get; init; }
    public required ushort[] TriTags { get; init; }
    /// <summary>Byte size of one record per lump (lump index → stride).</summary>
    public required IReadOnlyDictionary<int, int> Strides { get; init; }

    public static BspDisplacements Read(BspFile bsp)
    {
        var name = bsp.Name;
        var infoVersion = bsp.LumpVersion(BspLumpId.DispInfo);
        var infoStride = BspGeometry.DispInfoStride(infoVersion);
        var infoData = bsp.Lump(BspLumpId.DispInfo);
        var vertData = bsp.Lump(BspLumpId.DispVerts);
        var triData = bsp.Lump(BspLumpId.DispTris);
        if (infoData.Length % infoStride != 0) throw new InvalidDataException($"{name} dispinfo: lump is {infoData.Length} bytes, not a multiple of {infoStride} (lump v{infoVersion})");
        if (vertData.Length % 20 != 0) throw new InvalidDataException($"{name} disp verts: lump is {vertData.Length} bytes, not a multiple of 20");
        if (triData.Length % 2 != 0) throw new InvalidDataException($"{name} disp tris: lump is {triData.Length} bytes, not a multiple of 2");

        var v = new BinaryView(infoData, $"{name} dispinfo");
        var infos = new BspDispInfo[infoData.Length / infoStride];
        for (var i = 0; i < infos.Length; i++)
        {
            var o = i * infoStride;
            // v0: m_iMapFace is a ushort at 36 (+2 pad); Strata v1 makes it a uint (bsp_tool strata.py "3f4ifiI2i144B10I").
            var mapFace = infoVersion >= 1 ? v.I32(o + 36) : v.U16(o + 36);
            infos[i] = new BspDispInfo(v.Vec3(o), v.I32(o + 12), v.I32(o + 16), v.I32(o + 20), v.I32(o + 24), v.F32(o + 28), v.I32(o + 32), mapFace,
                v.I32(o + 40), v.I32(o + 44));
        }
        var vv = new BinaryView(vertData, $"{name} disp verts");
        var verts = new BspDispVert[vertData.Length / 20];
        for (var i = 0; i < verts.Length; i++) verts[i] = new BspDispVert(vv.Vec3(i * 20), vv.F32(i * 20 + 12), vv.F32(i * 20 + 16));
        var tv = new BinaryView(triData, $"{name} disp tris");
        var tris = new ushort[triData.Length / 2];
        for (var i = 0; i < tris.Length; i++) tris[i] = tv.U16(i * 2);
        return new BspDisplacements
        {
            Infos = infos, Verts = verts, TriTags = tris,
            Strides = new Dictionary<int, int> { [BspLumpId.DispInfo] = infoStride, [BspLumpId.DispVerts] = 20, [BspLumpId.DispTris] = 2 },
        };
    }

    /// <summary>Tessellates displacement <paramref name="index"/> over its base face; throws when the lumps don't fit together.</summary>
    public DisplacementSurface Tessellate(BspGeometry g, int index)
    {
        var info = Infos[index];
        if (info.Power is < 1 or > 4) throw new InvalidDataException($"displacement {index}: power {info.Power}");
        if (info.MapFace < 0 || info.MapFace >= g.Faces.Length) throw new InvalidDataException($"displacement {index}: map face {info.MapFace} out of range");
        var face = g.Faces[info.MapFace];
        if (face.NumEdges != 4) throw new InvalidDataException($"displacement {index}: base face {info.MapFace} has {face.NumEdges} edges");
        int n = info.Resolution, count = info.VertexCount, triCount = info.TriangleCount;
        if (info.DispVertStart < 0 || (long)info.DispVertStart + count > Verts.Length) throw new InvalidDataException($"displacement {index}: verts {info.DispVertStart}+{count} outside {Verts.Length}");
        if (info.DispTriStart < 0 || (long)info.DispTriStart + triCount > TriTags.Length) throw new InvalidDataException($"displacement {index}: tris {info.DispTriStart}+{triCount} outside {TriTags.Length}");

        // CCoreDispSurface::FindSurfPointStartIndex + AdjustSurfPointData: rotate so the corner nearest the start position comes first.
        var faceVerts = g.FaceVertices(face);
        var start = 0;
        for (var i = 1; i < 4; i++)
            if (Vector3.DistanceSquared(g.Vertices[faceVerts[i]], info.StartPosition) < Vector3.DistanceSquared(g.Vertices[faceVerts[start]], info.StartPosition)) start = i;
        var c = new Vector3[4];
        for (var i = 0; i < 4; i++) c[i] = g.Vertices[faceVerts[(start + i) % 4]];

        var flat = new Vector3[count];
        var pos = new Vector3[count];
        var alpha = new float[count];
        var step = 1f / (n - 1);
        for (var i = 0; i < n; i++)
        {
            // GenerateDispSurf: endpoints walk edges 0→1 and 3→2, columns lerp between them.
            Vector3 a = c[0] + (c[1] - c[0]) * (step * i), b = c[3] + (c[2] - c[3]) * (step * i);
            for (var j = 0; j < n; j++)
            {
                var k = i * n + j;
                var dv = Verts[info.DispVertStart + k];
                flat[k] = a + (b - a) * (step * j);
                pos[k] = flat[k] + dv.Vector * dv.Distance;
                alpha[k] = Math.Clamp(dv.Alpha / 255f, 0f, 1f);
            }
        }

        // GenerateCollisionSurface: alternate the quad diagonal by index parity (BuildTriTLtoBR on odd, BuildTriBLtoTR on even).
        var idx = new int[triCount * 3];
        var t = 0;
        for (var y = 0; y < n - 1; y++)
            for (var x = 0; x < n - 1; x++)
            {
                var k = y * n + x;
                int[] quad = (k & 1) == 1 ? [k, k + n, k + 1, k + 1, k + n, k + n + 1] : [k, k + n, k + n + 1, k, k + n + 1, k + 1];
                quad.CopyTo(idx, t);
                t += 6;
            }
        return new DisplacementSurface
        {
            Index = index, Info = info, Corners = c, FlatPositions = flat, Positions = pos, Alphas = alpha, Indices = idx,
            TriTags = TriTags.AsSpan(info.DispTriStart, triCount).ToArray(),
        };
    }

    /// <summary>
    /// Cross-reference checks: dispinfo ↔ face back-links, 4-sided base faces, power 2-4, vertex and triangle ranges tiling their lumps
    /// in order, finite verts (alpha can exceed 255: Hammer paint overshoots to 13181 in d2_coast_01; Tessellate clamps). One line per problem kind with a count and first example; empty when consistent.
    /// </summary>
    public IReadOnlyList<string> Validate(BspGeometry g)
    {
        var problems = new Dictionary<string, (int Count, string First)>();
        void Bad(string kind, string example) => problems[kind] = problems.TryGetValue(kind, out var p) ? (p.Count + 1, p.First) : (1, example);

        if (Infos.Length != g.DispInfoCount) Bad("dispinfo count", $"{Infos.Length} vs {g.DispInfoCount}");
        long vertNext = 0, triNext = 0;
        for (var i = 0; i < Infos.Length; i++)
        {
            var d = Infos[i];
            if (d.Power is < 2 or > 4) Bad("power outside 2-4", $"disp {i} power {d.Power}");
            if (d.MapFace < 0 || d.MapFace >= g.Faces.Length) Bad("dispinfo → face", $"disp {i} → {d.MapFace}");
            else
            {
                if (g.Faces[d.MapFace].DispInfo != i) Bad("face → dispinfo back-link", $"disp {i} face {d.MapFace} → {g.Faces[d.MapFace].DispInfo}");
                if (g.Faces[d.MapFace].NumEdges != 4) Bad("base face not a quad", $"disp {i} face {d.MapFace} has {g.Faces[d.MapFace].NumEdges} edges");
            }
            if (d.Power is < 1 or > 4) continue;
            if (d.DispVertStart != vertNext) Bad("disp verts not contiguous", $"disp {i} starts at {d.DispVertStart}, expected {vertNext}");
            if (d.DispTriStart != triNext) Bad("disp tris not contiguous", $"disp {i} starts at {d.DispTriStart}, expected {triNext}");
            vertNext = d.DispVertStart + (long)d.VertexCount;
            triNext = d.DispTriStart + (long)d.TriangleCount;
        }
        if (vertNext != Verts.Length) Bad("disp verts lump size", $"{Verts.Length} verts, dispinfo needs {vertNext}");
        if (triNext != TriTags.Length) Bad("disp tris lump size", $"{TriTags.Length} tris, dispinfo needs {triNext}");
        for (var i = 0; i < g.Faces.Length; i++)
            if (g.Faces[i].DispInfo >= 0 && g.Faces[i].DispInfo < Infos.Length && Infos[g.Faces[i].DispInfo].MapFace != i)
                Bad("face → dispinfo → other face", $"face {i} → disp {g.Faces[i].DispInfo}");
        for (var i = 0; i < Verts.Length; i++)
            if (!float.IsFinite(Verts[i].Alpha) || !float.IsFinite(Verts[i].Distance) || !float.IsFinite(Verts[i].Vector.X)) Bad("disp vert not finite", $"vert {i}");
        return [.. problems.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}: {p.Value.Count} (first {p.Value.First})")];
    }
}
