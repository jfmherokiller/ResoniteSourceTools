using System.Numerics;
using System.Text;
using SourceFormats.Models;

namespace SourceFormats;

/// <summary>dplane_t (20 bytes in every version).</summary>
public readonly record struct BspPlane(Vector3 Normal, float Distance, int Type);

/// <summary>dedge_t: two vertex indices (ushort in lump v0, uint in Strata's v1).</summary>
public readonly record struct BspEdge(int V0, int V1);

/// <summary>dface_t, widened to ints (v1 = 56 bytes, Strata v2 = 72 bytes). Styles are the four light style bytes (255 = unused).</summary>
public readonly record struct BspFace(
    int PlaneNum, byte Side, byte OnNode, int FirstEdge, int NumEdges, int TexInfo, int DispInfo, int SurfaceFogVolumeId,
    uint Styles, int LightOffset, float Area, int LightmapMinsX, int LightmapMinsY, int LightmapSizeX, int LightmapSizeY,
    int OriginalFace, int NumPrims, int FirstPrim, uint SmoothingGroups, bool EnableShadows)
{
    /// <summary>Light styles in use (bytes before the first 255).</summary>
    public int StyleCount { get { var n = 0; while (n < 4 && (byte)(Styles >> (n * 8)) != 255) n++; return n; } }
}

/// <summary>texinfo_t (72 bytes): texture and lightmap projection vectors (xyz + offset), SURF_* flags, texdata index.</summary>
public readonly record struct BspTexInfo(Vector4 S, Vector4 T, Vector4 LightmapS, Vector4 LightmapT, int Flags, int TexData)
{
    public const int SurfSky2D = 0x2, SurfSky = 0x4, SurfNoDraw = 0x80, SurfHint = 0x100, SurfSkip = 0x200, SurfNoLight = 0x400, SurfBumpLight = 0x800;
}

/// <summary>dtexdata_t (32 bytes); <see cref="Name"/> resolved through the texdata string table.</summary>
public readonly record struct BspTexData(Vector3 Reflectivity, int NameStringTableId, int Width, int Height, int ViewWidth, int ViewHeight, string Name);

/// <summary>dbrush_t (12 bytes): a run of brush sides and CONTENTS_* flags.</summary>
public readonly record struct BspBrush(int FirstSide, int NumSides, int Contents);

/// <summary>dbrushside_t: 8 bytes in v0 (Portal 2 branch splits SDK 2013's short bevel into bevel + thin bytes), 16 in Strata's v1.</summary>
public readonly record struct BspBrushSide(int PlaneNum, int TexInfo, int DispInfo, bool Bevel, bool Thin);

/// <summary>dprimitive_t: a face's replacement triangulation (vbsp t-junction fix). Type 0 = triangle list, 1 = strip.</summary>
public readonly record struct BspPrimitive(int Type, int FirstIndex, int IndexCount, int FirstVert, int VertCount);

/// <summary>A lighting lump (8 = LDR, 53 = HDR): ColorRGBExp32 samples, 4 bytes each; faces point into it by byte offset.</summary>
public sealed record BspLighting(int Lump, int Version, byte[] Data)
{
    public int SampleCount => Data.Length / 4;
    public bool IsEmpty => Data.Length == 0;
}

/// <summary>
/// Brush geometry lumps of one BSP, each decoded by its own lump version (plus the BSP version where the lump version
/// doesn't say; see docs/engine-branches.md "BSP geometry lumps"). Read with <see cref="Read(BspFile)"/>, check with <see cref="Validate"/>.
/// </summary>
public sealed class BspGeometry
{
    public required int Version { get; init; }
    public required BspPlane[] Planes { get; init; }
    public required Vector3[] Vertices { get; init; }
    public required BspEdge[] Edges { get; init; }
    public required int[] SurfEdges { get; init; }
    public required BspFace[] Faces { get; init; }
    /// <summary>LUMP_FACES_HDR: same faces with HDR light offsets; empty in maps compiled without HDR.</summary>
    public required BspFace[] FacesHdr { get; init; }
    public required BspFace[] OriginalFaces { get; init; }
    public required BspTexInfo[] TexInfos { get; init; }
    public required BspTexData[] TexDatas { get; init; }
    public required IReadOnlyList<BspModel> Models { get; init; }
    public required BspBrush[] Brushes { get; init; }
    public required BspBrushSide[] BrushSides { get; init; }
    public required BspPrimitive[] Primitives { get; init; }
    public required int[] PrimIndices { get; init; }
    public required int DispInfoCount { get; init; }
    public required BspLighting LightingLdr { get; init; }
    public required BspLighting LightingHdr { get; init; }
    /// <summary>Byte size of one record per lump, as picked for this file (lump index → stride).</summary>
    public required IReadOnlyDictionary<int, int> Strides { get; init; }

    /// <summary>dface_t size by LUMP_FACES version: 56 (v1, and v0 in v19 maps), 72 (Strata v2).</summary>
    public static int FaceStride(int lumpVersion) => lumpVersion >= 2 ? 72 : 56;
    /// <summary>ddispinfo_t size: 176, Strata's v1 232.</summary>
    public static int DispInfoStride(int lumpVersion) => lumpVersion >= 1 ? 232 : 176;

    public static BspGeometry Read(BspFile bsp)
    {
        var name = bsp.Name;
        var strides = new Dictionary<int, int>();
        var faceVersion = bsp.LumpVersion(BspLumpId.Faces);
        // LUMP_ORIGINALFACES stays at version 0 on Strata but uses the same dface_t as LUMP_FACES (sourcepp bsppp does the same).
        var faces = ReadFaces(bsp.Lump(BspLumpId.Faces), faceVersion, $"{name} faces", strides, BspLumpId.Faces);
        var facesHdr = ReadFaces(bsp.Lump(BspLumpId.FacesHdr), Math.Max(faceVersion, bsp.LumpVersion(BspLumpId.FacesHdr)), $"{name} faces_hdr", strides, BspLumpId.FacesHdr);
        var original = ReadFaces(bsp.Lump(BspLumpId.OriginalFaces), faceVersion, $"{name} original faces", strides, BspLumpId.OriginalFaces);

        var edgeVersion = bsp.LumpVersion(BspLumpId.Edges);
        var edges = Records(bsp.Lump(BspLumpId.Edges), edgeVersion >= 1 ? 8 : 4, $"{name} edges", strides, BspLumpId.Edges,
            (v, o) => edgeVersion >= 1 ? new BspEdge(v.I32(o), v.I32(o + 4)) : new BspEdge(v.U16(o), v.U16(o + 2)));

        var sideVersion = bsp.LumpVersion(BspLumpId.BrushSides);
        var portal2Sides = bsp.Version >= 21;
        var sides = Records(bsp.Lump(BspLumpId.BrushSides), sideVersion >= 1 ? 16 : 8, $"{name} brush sides", strides, BspLumpId.BrushSides,
            (v, o) => sideVersion >= 1
                ? new BspBrushSide(v.I32(o), v.I32(o + 4), v.I32(o + 8), v.U8(o + 12) != 0, v.U8(o + 13) != 0) // bsp_tool strata.py "I2i2bh"
                : new BspBrushSide(v.U16(o), v.I16(o + 2), v.I16(o + 4), v.U8(o + 6) != 0, portal2Sides && v.U8(o + 7) != 0));

        var stringData = bsp.Lump(BspLumpId.TexDataStringData);
        var stringTable = Records(bsp.Lump(BspLumpId.TexDataStringTable), 4, $"{name} texdata string table", strides, BspLumpId.TexDataStringTable, (v, o) => v.I32(o));
        var texdata = Records(bsp.Lump(BspLumpId.TexData), 32, $"{name} texdata", strides, BspLumpId.TexData, (v, o) =>
        {
            var id = v.I32(o + 12);
            return new BspTexData(v.Vec3(o), id, v.I32(o + 16), v.I32(o + 20), v.I32(o + 24), v.I32(o + 28), TexDataName(stringData, stringTable, id));
        });

        var (prims, primIndices) = ReadPrimitives(bsp, name, strides);
        var dispVersion = bsp.LumpVersion(BspLumpId.DispInfo);
        return new BspGeometry
        {
            Version = bsp.Version,
            Planes = Records(bsp.Lump(BspLumpId.Planes), 20, $"{name} planes", strides, BspLumpId.Planes, (v, o) => new BspPlane(v.Vec3(o), v.F32(o + 12), v.I32(o + 16))),
            Vertices = Records(bsp.Lump(BspLumpId.Vertices), 12, $"{name} vertices", strides, BspLumpId.Vertices, (v, o) => v.Vec3(o)),
            Edges = edges,
            SurfEdges = Records(bsp.Lump(BspLumpId.SurfEdges), 4, $"{name} surfedges", strides, BspLumpId.SurfEdges, (v, o) => v.I32(o)),
            Faces = faces,
            FacesHdr = facesHdr,
            OriginalFaces = original,
            TexInfos = Records(bsp.Lump(BspLumpId.TexInfo), 72, $"{name} texinfo", strides, BspLumpId.TexInfo,
                (v, o) => new BspTexInfo(v.Vec4(o), v.Vec4(o + 16), v.Vec4(o + 32), v.Vec4(o + 48), v.I32(o + 64), v.I32(o + 68))),
            TexDatas = texdata,
            Models = BspModels.Parse(bsp.Lump(BspLumpId.Models), $"{name} models"),
            Brushes = Records(bsp.Lump(BspLumpId.Brushes), 12, $"{name} brushes", strides, BspLumpId.Brushes, (v, o) => new BspBrush(v.I32(o), v.I32(o + 4), v.I32(o + 8))),
            BrushSides = sides,
            Primitives = prims,
            PrimIndices = primIndices,
            DispInfoCount = bsp.LumpLength(BspLumpId.DispInfo) / DispInfoStride(dispVersion),
            LightingLdr = new BspLighting(BspLumpId.Lighting, bsp.LumpVersion(BspLumpId.Lighting), bsp.Lump(BspLumpId.Lighting)),
            LightingHdr = new BspLighting(BspLumpId.LightingHdr, bsp.LumpVersion(BspLumpId.LightingHdr), bsp.Lump(BspLumpId.LightingHdr)),
            Strides = strides,
        };
    }

    static BspFace[] ReadFaces(byte[] data, int version, string what, Dictionary<int, int> strides, int lump) =>
        version >= 2
            ? Records(data, 72, what, strides, lump, (v, o) =>
            {
                var bits = (uint)v.I32(o + 60); // enableShadows : 1, numPrims : 31 (bit 0 first, MSVC)
                return new BspFace(v.I32(o), v.U8(o + 4), v.U8(o + 5), v.I32(o + 8), v.I32(o + 12), v.I32(o + 16), v.I32(o + 20), v.I32(o + 24),
                    (uint)v.I32(o + 28), v.I32(o + 32), v.F32(o + 36), v.I32(o + 40), v.I32(o + 44), v.I32(o + 48), v.I32(o + 52), v.I32(o + 56),
                    (int)(bits >> 1), v.I32(o + 64), (uint)v.I32(o + 68), (bits & 1) != 0);
            })
            : Records(data, 56, what, strides, lump, (v, o) =>
            {
                var numPrims = v.U16(o + 48); // m_NumPrims: top bit set disables dynamic shadows (bspfile.h dface_t::GetNumPrims)
                return new BspFace(v.U16(o), v.U8(o + 2), v.U8(o + 3), v.I32(o + 4), v.I16(o + 8), v.I16(o + 10), v.I16(o + 12), v.I16(o + 14),
                    (uint)v.I32(o + 16), v.I32(o + 20), v.F32(o + 24), v.I32(o + 28), v.I32(o + 32), v.I32(o + 36), v.I32(o + 40), v.I32(o + 44),
                    numPrims & 0x7FFF, v.U16(o + 50), (uint)v.I32(o + 52), (numPrims & 0x8000) == 0);
            });

    /// <summary>
    /// dprimitive_t is 10 bytes in lump v0 (byte type + 4 ushorts), 16 bytes in INFRA's v22 (32-bit first/count indices: its maps
    /// exceed 65535 prim indices) and 20 in Strata's v1 (5 ints). Prim indices are ushort in v0 and uint in v1.
    /// The stride is picked per file: the first candidate that tiles the lump and keeps every primitive inside the index lump.
    /// </summary>
    static (BspPrimitive[], int[]) ReadPrimitives(BspFile bsp, string name, Dictionary<int, int> strides)
    {
        var indexVersion = bsp.LumpVersion(BspLumpId.PrimIndices);
        var indices = Records(bsp.Lump(BspLumpId.PrimIndices), indexVersion >= 1 ? 4 : 2, $"{name} prim indices", strides, BspLumpId.PrimIndices,
            (v, o) => indexVersion >= 1 ? v.I32(o) : v.U16(o));
        var data = bsp.Lump(BspLumpId.Primitives);
        if (data.Length == 0) return ([], indices);
        int[] candidates = bsp.LumpVersion(BspLumpId.Primitives) >= 1 ? [20] : bsp.Version == 22 ? [16, 10] : [10, 16];
        foreach (var stride in candidates)
        {
            if (data.Length % stride != 0) continue;
            var view = new BinaryView(data, $"{name} primitives");
            var prims = new BspPrimitive[data.Length / stride];
            for (var i = 0; i < prims.Length; i++)
            {
                var o = i * stride;
                prims[i] = stride switch
                {
                    10 => new BspPrimitive(view.U8(o), view.U16(o + 2), view.U16(o + 4), view.U16(o + 6), view.U16(o + 8)),
                    16 => new BspPrimitive(view.I32(o), view.I32(o + 4), view.I32(o + 8), view.U16(o + 12), view.U16(o + 14)),
                    _ => new BspPrimitive(view.I32(o), view.I32(o + 4), view.I32(o + 8), view.I32(o + 12), view.I32(o + 16)),
                };
            }
            if (prims.All(p => p.FirstIndex >= 0 && p.IndexCount >= 0 && (long)p.FirstIndex + p.IndexCount <= indices.Length))
            {
                strides[BspLumpId.Primitives] = stride;
                return (prims, indices);
            }
        }
        throw new InvalidDataException($"{name}: primitives lump ({data.Length} bytes, lump v{bsp.LumpVersion(BspLumpId.Primitives)}) matches no known dprimitive_t layout");
    }

    static string TexDataName(byte[] stringData, int[] table, int id)
    {
        if (id < 0 || id >= table.Length || table[id] < 0 || table[id] >= stringData.Length) return "";
        var start = table[id];
        var end = Array.IndexOf(stringData, (byte)0, start);
        return Encoding.UTF8.GetString(stringData, start, (end < 0 ? stringData.Length : end) - start);
    }

    static T[] Records<T>(byte[] data, int stride, string what, Dictionary<int, int> strides, int lump, Func<BinaryView, int, T> read)
    {
        if (data.Length % stride != 0)
            throw new InvalidDataException($"{what}: lump is {data.Length} bytes, not a multiple of {stride}");
        strides[lump] = stride;
        var view = new BinaryView(data, what);
        var result = new T[data.Length / stride];
        for (var i = 0; i < result.Length; i++) result[i] = read(view, i * stride);
        return result;
    }

    /// <summary>The face's vertex indices in surfedge order (clockwise seen from the front side).</summary>
    public int[] FaceVertices(in BspFace face)
    {
        var result = new int[face.NumEdges];
        for (var k = 0; k < face.NumEdges; k++)
        {
            var se = SurfEdges[face.FirstEdge + k];
            result[k] = se >= 0 ? Edges[se].V0 : Edges[-se].V1;
        }
        return result;
    }

    /// <summary>
    /// Triangles as positions into <see cref="FaceVertices"/>, in the file's clockwise order. Uses the face's primitive when vbsp wrote
    /// one (t-junction fix: a triangle list over the face's own vertices, vbsp faces.cpp FixFaceEdges), else a fan from vertex 0.
    /// </summary>
    public int[] TriangulateFace(in BspFace face)
    {
        if (face.NumPrims > 0 && face.FirstPrim >= 0 && face.FirstPrim + face.NumPrims <= Primitives.Length)
        {
            var list = new List<int>();
            for (var p = face.FirstPrim; p < face.FirstPrim + face.NumPrims; p++)
            {
                var prim = Primitives[p];
                if (prim.VertCount != 0) { list.Clear(); break; } // water subdivision with its own prim verts: never seen locally
                var idx = PrimIndices.AsSpan(prim.FirstIndex, prim.IndexCount);
                if (prim.Type == 0) foreach (var i in idx) list.Add(i);
                else for (var i = 2; i < idx.Length; i++)
                    if ((i & 1) == 0) list.AddRange([idx[i - 2], idx[i - 1], idx[i]]); else list.AddRange([idx[i - 1], idx[i - 2], idx[i]]);
            }
            if (list.Count > 0) return [.. list];
        }
        var fan = new int[Math.Max(0, face.NumEdges - 2) * 3];
        for (var i = 0; i < face.NumEdges - 2; i++) { fan[i * 3] = 0; fan[i * 3 + 1] = i + 1; fan[i * 3 + 2] = i + 2; }
        return fan;
    }

    /// <summary>Faces drawn by the engine: not displacement bases (see <see cref="BspDisplacements.Tessellate"/>), not sky/nodraw/hint/skip tool faces.</summary>
    public bool IsDrawn(in BspFace face) =>
        face.DispInfo < 0 && face.TexInfo >= 0 && face.TexInfo < TexInfos.Length &&
        (TexInfos[face.TexInfo].Flags & (BspTexInfo.SurfSky2D | BspTexInfo.SurfSky | BspTexInfo.SurfNoDraw | BspTexInfo.SurfHint | BspTexInfo.SurfSkip)) == 0;

    /// <summary>
    /// Spot-check OBJ (never commit the output): one object per model (*0 = world), usemtl per texdata name, texture UVs from texinfo.
    /// Same axes as <see cref="Models.SourceModel.WriteObj"/> (Source units, Z-up → Y-up as x, z, -y); triangles reversed to counter-clockwise.
    /// </summary>
    /// <param name="displacements">When given, appends object "disp" with every tessellated displacement (UVs from the flat base positions).</param>
    public void WriteObj(TextWriter w, bool drawnOnly = true, BspDisplacements? displacements = null)
    {
        var ci = System.Globalization.CultureInfo.InvariantCulture;
        w.WriteLine($"# BSP v{Version}: {Faces.Length} faces, {Models.Count} models");
        foreach (var v in Vertices) w.WriteLine(string.Format(ci, "v {0} {1} {2}", v.X, v.Z, -v.Y));
        var vt = 1;
        for (var m = 0; m < Models.Count; m++)
        {
            var model = Models[m];
            var groups = Enumerable.Range(model.FirstFace, model.NumFaces).Where(i => !drawnOnly || IsDrawn(Faces[i]))
                .GroupBy(i => TexInfos[Faces[i].TexInfo].TexData).OrderBy(g => g.Key);
            w.WriteLine($"o *{m}");
            foreach (var g in groups)
            {
                var td = g.Key >= 0 && g.Key < TexDatas.Length ? TexDatas[g.Key] : default;
                w.WriteLine($"usemtl {(td.Name is { Length: > 0 } n ? n : "notexdata")}");
                foreach (var fi in g)
                {
                    var face = Faces[fi];
                    var verts = FaceVertices(face);
                    var ti = TexInfos[face.TexInfo];
                    foreach (var vi in verts)
                    {
                        var p = new Vector4(Vertices[vi], 1);
                        float u = Vector4.Dot(ti.S, p) / Math.Max(1, td.Width), t = Vector4.Dot(ti.T, p) / Math.Max(1, td.Height);
                        w.WriteLine(string.Format(ci, "vt {0} {1}", u, 1 - t));
                    }
                    var tris = TriangulateFace(face);
                    for (var i = 0; i < tris.Length; i += 3)
                    {
                        int a = tris[i], b = tris[i + 1], c = tris[i + 2];
                        w.WriteLine($"f {verts[a] + 1}/{vt + a} {verts[c] + 1}/{vt + c} {verts[b] + 1}/{vt + b}");
                    }
                    vt += verts.Length;
                }
            }
        }
        if (displacements is null || displacements.Infos.Length == 0) return;
        w.WriteLine("o disp");
        var vbase = Vertices.Length + 1;
        for (var d = 0; d < displacements.Infos.Length; d++)
        {
            var s = displacements.Tessellate(this, d);
            var ti = TexInfos[Faces[s.Info.MapFace].TexInfo];
            var td = ti.TexData >= 0 && ti.TexData < TexDatas.Length ? TexDatas[ti.TexData] : default;
            w.WriteLine($"usemtl {(td.Name is { Length: > 0 } n ? n : "notexdata")}");
            for (var k = 0; k < s.Positions.Length; k++)
            {
                var p = s.Positions[k];
                var f = new Vector4(s.FlatPositions[k], 1);
                w.WriteLine(string.Format(ci, "v {0} {1} {2}", p.X, p.Z, -p.Y));
                w.WriteLine(string.Format(ci, "vt {0} {1}", Vector4.Dot(ti.S, f) / Math.Max(1, td.Width), 1 - Vector4.Dot(ti.T, f) / Math.Max(1, td.Height)));
            }
            for (var i = 0; i < s.Indices.Length; i += 3)
            {
                int a = s.Indices[i], b = s.Indices[i + 1], c = s.Indices[i + 2];
                w.WriteLine($"f {vbase + a}/{vt + a} {vbase + c}/{vt + c} {vbase + b}/{vt + b}");
            }
            vbase += s.Positions.Length;
            vt += s.Positions.Length;
        }
    }

    /// <summary>
    /// The faces and lighting lump a client uses, as the engine picks them (Mod_LoadFaces/Mod_LoadLighting): an HDR client takes
    /// FACES_HDR + LIGHTING_HDR when present; LUMP_FACES offsets point into LIGHTING_HDR when the LDR lump is empty (Portal 2, INFRA, Revolution).
    /// </summary>
    public (BspFace[] Faces, BspLighting Lighting) LitFaces(bool hdr = true) =>
        hdr && !LightingHdr.IsEmpty ? (FacesHdr.Length > 0 ? FacesHdr : Faces, LightingHdr)
        : !LightingLdr.IsEmpty ? (Faces, LightingLdr) : (FacesHdr.Length > 0 ? FacesHdr : Faces, LightingHdr);

    /// <summary>Lighting samples (4 bytes each) one face needs: luxels x styles, x4 for bump-mapped faces.</summary>
    public int LightSamples(in BspFace face)
    {
        var bumped = face.TexInfo >= 0 && face.TexInfo < TexInfos.Length && (TexInfos[face.TexInfo].Flags & BspTexInfo.SurfBumpLight) != 0;
        return (face.LightmapSizeX + 1) * (face.LightmapSizeY + 1) * face.StyleCount * (bumped ? 4 : 1);
    }

    /// <summary>
    /// Cross-reference checks: face edges/planes/texinfo/primitives/light offsets, texinfo → texdata → string table, models → faces,
    /// brushes → sides → planes/texinfo. Returns one line per problem kind with a count and first example; empty when consistent.
    /// </summary>
    public IReadOnlyList<string> Validate()
    {
        var problems = new Dictionary<string, (int Count, string First)>();
        void Bad(string kind, string example)
        {
            problems[kind] = problems.TryGetValue(kind, out var p) ? (p.Count + 1, p.First) : (1, example);
        }

        // Light offsets are checked only for the faces/lump pairs a client loads (LitFaces): with LDR stripped, LUMP_FACES can carry
        // junk offsets (Portal 2 sp_a5_credits: every face styles 0,0,0,0 at offset 0), and a map with no lighting at all is fullbright.
        CheckFaces(Faces, "face", LightingLdr.IsEmpty ? null : LightingLdr, Bad);
        if (FacesHdr.Length > 0)
        {
            if (FacesHdr.Length != Faces.Length) Bad("faces_hdr count", $"{FacesHdr.Length} vs {Faces.Length} faces");
            CheckFaces(FacesHdr, "hdr face", null, Bad);
        }
        if (!LightingHdr.IsEmpty) CheckFaces(FacesHdr.Length > 0 ? FacesHdr : Faces, "hdr-lit face", LightingHdr, Bad);
        for (var i = 0; i < OriginalFaces.Length; i++)
        {
            var f = OriginalFaces[i];
            if (f.NumEdges < 3 || f.FirstEdge < 0 || (long)f.FirstEdge + f.NumEdges > SurfEdges.Length) Bad("original face edges", $"original face {i}");
            if (f.PlaneNum < 0 || f.PlaneNum >= Planes.Length) Bad("original face plane", $"original face {i}");
        }
        for (var i = 0; i < SurfEdges.Length; i++)
            if (SurfEdges[i] == int.MinValue || Math.Abs(SurfEdges[i]) >= Edges.Length) Bad("surfedge → edge", $"surfedge {i} = {SurfEdges[i]}");
        for (var i = 0; i < Edges.Length; i++)
            if (Edges[i].V0 < 0 || Edges[i].V0 >= Vertices.Length || Edges[i].V1 < 0 || Edges[i].V1 >= Vertices.Length) Bad("edge → vertex", $"edge {i}");
        for (var i = 0; i < TexInfos.Length; i++)
            if (TexInfos[i].TexData < -1 || TexInfos[i].TexData >= TexDatas.Length) Bad("texinfo → texdata", $"texinfo {i} → {TexInfos[i].TexData}");
        for (var i = 0; i < TexDatas.Length; i++)
            if (TexDatas[i].Name.Length == 0) Bad("texdata → string table", $"texdata {i} → {TexDatas[i].NameStringTableId}");
        for (var i = 0; i < Models.Count; i++)
            if (Models[i].FirstFace < 0 || Models[i].NumFaces < 0 || (long)Models[i].FirstFace + Models[i].NumFaces > Faces.Length) Bad("model → faces", $"model {i}");
        for (var i = 0; i < Brushes.Length; i++)
            if (Brushes[i].FirstSide < 0 || Brushes[i].NumSides < 0 || (long)Brushes[i].FirstSide + Brushes[i].NumSides > BrushSides.Length) Bad("brush → sides", $"brush {i}");
        for (var i = 0; i < BrushSides.Length; i++)
        {
            var s = BrushSides[i];
            if (s.PlaneNum < 0 || s.PlaneNum >= Planes.Length) Bad("brush side → plane", $"side {i} → {s.PlaneNum}");
            if (s.TexInfo < -1 || s.TexInfo >= TexInfos.Length) Bad("brush side → texinfo", $"side {i} → {s.TexInfo}");
            // vbsp leaves 0 (not -1) in maps without displacements (Portal 2 branch, Revolution); the engine never reads it.
            if (s.DispInfo < -1 || (s.DispInfo >= DispInfoCount && s.DispInfo != 0)) Bad("brush side → dispinfo", $"side {i} → {s.DispInfo}");
        }
        return [.. problems.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}: {p.Value.Count} (first {p.Value.First})")];
    }

    void CheckFaces(BspFace[] faces, string what, BspLighting? lighting, Action<string, string> bad)
    {
        for (var i = 0; i < faces.Length; i++)
        {
            var f = faces[i];
            if (f.NumEdges < 3 || f.FirstEdge < 0 || (long)f.FirstEdge + f.NumEdges > SurfEdges.Length) { bad($"{what} → surfedges", $"{what} {i}"); continue; }
            if (f.PlaneNum < 0 || f.PlaneNum >= Planes.Length) bad($"{what} → plane", $"{what} {i} → {f.PlaneNum}");
            if (f.TexInfo < 0 || f.TexInfo >= TexInfos.Length) bad($"{what} → texinfo", $"{what} {i} → {f.TexInfo}");
            if (f.DispInfo < -1 || f.DispInfo >= DispInfoCount) bad($"{what} → dispinfo", $"{what} {i} → {f.DispInfo}");
            if (f.OriginalFace < -1 || f.OriginalFace >= OriginalFaces.Length) bad($"{what} → original face", $"{what} {i} → {f.OriginalFace}");
            for (var k = 0; k < f.NumEdges; k++)
            {
                var se = SurfEdges[f.FirstEdge + k];
                if (se == int.MinValue || Math.Abs(se) >= Edges.Length) { bad($"{what} → edge", $"{what} {i}"); break; }
            }
            if (f.NumPrims > 0)
            {
                if (f.FirstPrim < 0 || (long)f.FirstPrim + f.NumPrims > Primitives.Length) bad($"{what} → primitives", $"{what} {i}");
                else
                    for (var p = f.FirstPrim; p < f.FirstPrim + f.NumPrims; p++)
                    {
                        var prim = Primitives[p];
                        if (prim.VertCount != 0) { bad($"{what} primitive with prim verts", $"{what} {i}"); continue; }
                        for (var k = prim.FirstIndex; k < prim.FirstIndex + prim.IndexCount; k++)
                            if (PrimIndices[k] >= f.NumEdges) { bad($"{what} primitive index → face vertex", $"{what} {i}"); break; }
                    }
            }
            if (lighting is not null && f.LightOffset >= 0 && f.StyleCount > 0)
            {
                // vrad stores one average colour per style just before the offset (4 bytes each).
                if (f.LightOffset < f.StyleCount * 4) bad($"{what} light offset leaves no room for average colours", $"{what} {i} at {f.LightOffset}");
                else if (f.LightOffset % 4 != 0 || (long)f.LightOffset + LightSamples(f) * 4L > lighting.Data.Length)
                    bad($"{what} light offset outside lump {lighting.Lump}", $"{what} {i} at {f.LightOffset} + {LightSamples(f)} samples");
            }
        }
    }
}
