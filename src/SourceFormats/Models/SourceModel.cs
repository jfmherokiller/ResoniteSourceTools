using System.Globalization;
using System.Numerics;
using SourceFs;

namespace SourceFormats.Models;

/// <summary>Triangles of one mesh, indexing the owning <see cref="ModelGeometry.Vertices"/>; <see cref="Material"/> is a skin reference.</summary>
public sealed record MeshTriangles(int MeshIndex, int Material, int[] Indices);

/// <summary>One bodygroup choice (mstudiomodel_t) as an indexed triangle list in Source units (Z-up, right-handed, inches).</summary>
public sealed record ModelGeometry(
    int BodyPartIndex, int ModelIndex, string BodyPart, string Model, ArraySegment<StudioVertex> Vertices, ArraySegment<Vector4> Tangents,
    IReadOnlyList<MeshTriangles> Meshes)
{
    public int TriangleCount => Meshes.Sum(m => m.Indices.Length / 3);
}

/// <summary>
/// A studio model with its geometry companions: .mdl + .vvd + .vtx (.dx90.vtx first, as the DX9 engine does).
/// Triangles keep the file's order, which is clockwise seen from the front (D3D); flip it for a counter-clockwise target.
/// </summary>
public sealed class SourceModel
{
    /// <summary>VTX names the engine tries, in order (Strata and CS:GO-era builds ship plain `.vtx`).</summary>
    public static readonly string[] VtxSuffixes = [".dx90.vtx", ".vtx", ".dx80.vtx", ".sw.vtx"];

    public StudioModel Mdl { get; }
    public VvdFile? Vvd { get; }
    public VtxFile? Vtx { get; }
    public string? VtxPath { get; init; }

    public SourceModel(StudioModel mdl, VvdFile? vvd, VtxFile? vtx)
    {
        if (vvd is not null && vvd.Checksum != mdl.Checksum) throw new InvalidDataException($"VVD checksum {vvd.Checksum} doesn't match the MDL's {mdl.Checksum}");
        if (vtx is not null && vtx.Checksum != mdl.Checksum) throw new InvalidDataException($"VTX checksum {vtx.Checksum} doesn't match the MDL's {mdl.Checksum}");
        (Mdl, Vvd, Vtx) = (mdl, vvd, vtx);
    }

    /// <summary>True when there are meshes to draw (animation-only `$includemodel` files have none and ship no VVD/VTX).</summary>
    public bool HasGeometry => Vvd is not null && Vtx is not null;

    public static SourceModel Load(byte[] mdl, byte[]? vvd, byte[]? vtx, string name = "model")
    {
        var studio = StudioModel.Load(mdl, name);
        return new SourceModel(studio, vvd is null ? null : VvdFile.Load(vvd, name + " vvd"),
            vtx is null ? null : VtxFile.Load(vtx, name + " vtx", studio.Version >= 49));
    }

    /// <summary>
    /// Loads `models/x.mdl` and its companions from a mounted file system. Returns null when the .mdl isn't found.
    /// A VTX that's unreadable or has a stale checksum is skipped for the next suffix, and a bad VVD leaves the model without
    /// geometry; both are reported in <see cref="Warnings"/> (Black Mesa ships such files).
    /// </summary>
    public static SourceModel? Load(MountedFileSystem fs, string mdlPath)
    {
        var mdl = ReadAll(fs, mdlPath);
        if (mdl is null) return null;
        var studio = StudioModel.Load(mdl, mdlPath);
        var warnings = new List<string>();
        var stem = mdlPath.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase) ? mdlPath[..^4] : mdlPath;
        VvdFile? vvd = null;
        if (ReadAll(fs, stem + ".vvd") is { } vvdData)
        {
            try
            {
                vvd = VvdFile.Load(vvdData, stem + ".vvd");
                if (vvd.Checksum != studio.Checksum) { warnings.Add($"{stem}.vvd: checksum doesn't match the MDL, ignored"); vvd = null; }
            }
            catch (InvalidDataException e) { warnings.Add(e.Message); }
        }
        VtxFile? vtx = null;
        string? vtxPath = null;
        foreach (var path in VtxSuffixes.Select(s => stem + s))
        {
            if (vvd is null || ReadAll(fs, path) is not { } data) continue;
            try
            {
                var candidate = VtxFile.Load(data, path, studio.Version >= 49);
                if (candidate.Checksum != studio.Checksum) { warnings.Add($"{path}: checksum doesn't match the MDL, ignored"); continue; }
                (vtx, vtxPath) = (candidate, path);
                break;
            }
            catch (InvalidDataException e) { warnings.Add(e.Message); }
        }
        return new SourceModel(studio, vtx is null ? null : vvd, vtx) { VtxPath = vtxPath, Warnings = warnings };
    }

    /// <summary>Companion files that were skipped while loading through a file system.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    static byte[]? ReadAll(MountedFileSystem fs, string path)
    {
        using var s = fs.Open(path);
        if (s is null) return null;
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    /// <summary>
    /// Triangle lists for every bodypart/model at a VTX LOD. Every LOD indexes the same LOD0 vertex array
    /// (studio.h mstudio_meshvertexdata_t::GetModelVertexIndex), so <see cref="ModelGeometry.Vertices"/> doesn't change with <paramref name="lod"/>.
    /// </summary>
    public IReadOnlyList<ModelGeometry> BuildGeometry(int lod = 0)
    {
        var result = new List<ModelGeometry>();
        if (Vvd is null || Vtx is null) return result;
        if (Vtx.BodyParts.Count != Mdl.BodyParts.Count) throw new InvalidDataException($"VTX has {Vtx.BodyParts.Count} bodyparts, MDL {Mdl.BodyParts.Count}");
        for (var bp = 0; bp < Mdl.BodyParts.Count; bp++)
        {
            var part = Mdl.BodyParts[bp];
            if (Vtx.BodyParts[bp].Models.Count != part.Models.Count) throw new InvalidDataException($"bodypart {part.Name}: VTX/MDL model counts differ");
            for (var mi = 0; mi < part.Models.Count; mi++)
            {
                var model = part.Models[mi];
                if (model.VertexStart < 0 || model.VertexCount < 0 || model.VertexStart + model.VertexCount > Vvd.Vertices.Length)
                    throw new InvalidDataException($"model {model.Name}: vertices {model.VertexStart}+{model.VertexCount} past the VVD's {Vvd.Vertices.Length}");
                var vertices = new ArraySegment<StudioVertex>(Vvd.Vertices, model.VertexStart, model.VertexCount);
                var tangents = Vvd.Tangents.Length == 0 ? ArraySegment<Vector4>.Empty : new ArraySegment<Vector4>(Vvd.Tangents, model.VertexStart, model.VertexCount);
                var lods = Vtx.BodyParts[bp].Models[mi].Lods;
                var meshes = new List<MeshTriangles>();
                if (lods.Count > 0)
                {
                    var vtxLod = lods[Math.Clamp(lod, 0, lods.Count - 1)];
                    if (vtxLod.Meshes.Count != model.Meshes.Count) throw new InvalidDataException($"model {model.Name}: VTX/MDL mesh counts differ");
                    for (var me = 0; me < model.Meshes.Count; me++)
                        meshes.Add(new MeshTriangles(me, model.Meshes[me].Material, MeshIndices(model, model.Meshes[me], vtxLod.Meshes[me], Mdl.Version)));
                }
                result.Add(new ModelGeometry(bp, mi, part.Name, model.Name, vertices, tangents, meshes));
            }
        }
        return result;
    }

    // Strip flags: 0x01 STRIP_IS_TRILIST everywhere; 0x02 is STRIP_IS_TRISTRIP up to v48 but STRIP_IS_QUADLIST_REG (0x04 _EXTRA) on the
    // Portal 2 branch (optimize.h). No installed file uses tristrips, and v49 hybridphysx models (L4D2, Black Mesa) ship flags 0 strips
    // whose index counts are multiples of 3, so anything that isn't a strip or a quad list is read as a triangle list.
    static int[] MeshIndices(StudioSubModel model, StudioMesh mesh, VtxMesh vtx, int mdlVersion)
    {
        var tris = new List<int>();
        foreach (var group in vtx.StripGroups)
        {
            int Map(int i)
            {
                var v = mesh.VertexOffset + group.MeshVertexIds[group.Indices[i]];
                if (v < 0 || v >= model.VertexCount) throw new InvalidDataException($"model {model.Name}: vertex {v} past its {model.VertexCount}");
                return v;
            }
            foreach (var strip in group.Strips)
            {
                if (mdlVersion >= 49 && (strip.Flags & 0x06) != 0) continue; // sub-d quad lists: the DX9 path doesn't draw them either
                if (mdlVersion < 49 && (strip.Flags & 0x02) != 0)
                {
                    for (var i = 0; i + 2 < strip.IndexCount; i++)
                    {
                        int a = Map(strip.IndexOffset + i), b = Map(strip.IndexOffset + i + 1), c = Map(strip.IndexOffset + i + 2);
                        if (a == b || b == c || a == c) continue;
                        if ((i & 1) == 0) tris.AddRange([a, b, c]); else tris.AddRange([b, a, c]);
                    }
                }
                else
                    for (var i = 0; i + 2 < strip.IndexCount; i += 3)
                        tris.AddRange([Map(strip.IndexOffset + i), Map(strip.IndexOffset + i + 1), Map(strip.IndexOffset + i + 2)]);
            }
        }
        return tris.ToArray();
    }

    /// <summary>
    /// First existing material per skin reference for a skin family (materials/&lt;dir&gt;&lt;name&gt;.vmt), or the first candidate when none exists.
    /// </summary>
    public IReadOnlyList<string> ResolveMaterials(MountedFileSystem? fs, int skinFamily = 0) =>
        Enumerable.Range(0, Mdl.SkinReferenceCount).Select(r =>
        {
            var candidates = Mdl.MaterialCandidates(r, skinFamily).ToList();
            return candidates.FirstOrDefault(c => fs?.Find($"materials/{c}.vmt") is not null) ?? candidates.FirstOrDefault() ?? $"skinref{r}";
        }).ToList();

    /// <summary>
    /// Spot-check OBJ (Y-up: Source (x, y, z) → (x, z, -y), V flipped, faces reversed to counter-clockwise). For temp files only:
    /// converted game assets must not be committed or shared.
    /// </summary>
    public void WriteObj(TextWriter w, IReadOnlyList<string>? materials = null, int lod = 0, int bodygroup = 0)
    {
        var ci = CultureInfo.InvariantCulture;
        w.WriteLine($"# {Mdl.Name} (MDL v{Mdl.Version}), LOD {lod}");
        var baseIndex = 1;
        foreach (var g in BuildGeometry(lod))
        {
            var part = Mdl.BodyParts[g.BodyPartIndex];
            var chosen = part.Models.Count == 0 ? 0 : bodygroup / Math.Max(1, part.Base) % part.Models.Count;
            if (g.ModelIndex != chosen || g.Meshes.Count == 0) continue;
            w.WriteLine($"o {g.BodyPart}_{g.Model}");
            foreach (var v in g.Vertices) w.WriteLine(string.Format(ci, "v {0} {1} {2}", v.Position.X, v.Position.Z, -v.Position.Y));
            foreach (var v in g.Vertices) w.WriteLine(string.Format(ci, "vt {0} {1}", v.UV.X, 1 - v.UV.Y));
            foreach (var v in g.Vertices) w.WriteLine(string.Format(ci, "vn {0} {1} {2}", v.Normal.X, v.Normal.Z, -v.Normal.Y));
            foreach (var m in g.Meshes)
            {
                w.WriteLine($"usemtl {(materials is not null && m.Material < materials.Count ? materials[m.Material] : $"skinref{m.Material}")}");
                for (var i = 0; i < m.Indices.Length; i += 3)
                {
                    int a = m.Indices[i] + baseIndex, b = m.Indices[i + 1] + baseIndex, c = m.Indices[i + 2] + baseIndex;
                    w.WriteLine($"f {a}/{a}/{a} {c}/{c}/{c} {b}/{b}/{b}");
                }
            }
            baseIndex += g.Vertices.Count;
        }
    }
}
