using System.Numerics;
using SourceFormats.Models;

namespace SourceFormats;

/// <summary>
/// vrad's light per static prop vertex: sp_&lt;index&gt;.vhv / sp_hdr_&lt;index&gt;.vhv in the map's pakfile (public/materialsystem/hardwareverts.h).
/// Meshes are written per bodypart, model, LOD, mesh and strip group, one BGRA colour per strip group vertex (vradstaticprops.cpp ApplyLightingToStaticProp).
/// Black Mesa stores three, one per bump direction: 12-byte vertices (BGRA each) in sp_hdr_&lt;index&gt;.vhv and 16-byte ones (BGR + exponent each, the last unused) in sp_rgbe_&lt;index&gt;.vhv.
/// </summary>
public static class PropVertexLight
{
    const int HeaderSize = 40, MeshSize = 28;

    public static string FileName(int prop, bool hdr) => hdr ? $"sp_hdr_{prop}.vhv" : $"sp_{prop}.vhv";

    /// <summary>The files a prop's light can be in, finest first.</summary>
    public static IEnumerable<string> FileNames(int prop, bool hdr) => hdr ? [$"sp_rgbe_{prop}.vhv", FileName(prop, true)] : [FileName(prop, false)];

    /// <summary>
    /// Linear light by (bodypart, model, model vertex), on the scale of the lightmaps; null with a <paramref name="problem"/> when the file belongs to another
    /// build of the model. Vertices no LOD 0 strip uses stay black.
    /// </summary>
    public static Dictionary<(int BodyPart, int Model), Vector3[]>? Read(byte[] data, SourceModel model, out string? problem)
    {
        problem = null;
        if (model.Vtx is not { } vtx) { problem = "the model has no .vtx"; return null; }
        if (data.Length < HeaderSize) { problem = "truncated"; return null; }
        var b = new BinaryView(data, "vhv");
        int version = b.I32(0), checksum = b.I32(4), vertexSize = b.I32(12), meshes = b.I32(20);
        if (version != 2 || vertexSize is not (4 or 12 or 16)) { problem = $"version {version} with {vertexSize}-byte vertices isn't supported"; return null; }
        if (checksum != model.Mdl.Checksum) { problem = "made for another version of the model"; return null; }
        if (meshes < 0 || HeaderSize + (long)meshes * MeshSize > data.Length) { problem = "truncated"; return null; }

        var result = new Dictionary<(int, int), Vector3[]>();
        var at = 0;
        for (var bp = 0; bp < vtx.BodyParts.Count; bp++)
            for (var mi = 0; mi < vtx.BodyParts[bp].Models.Count; mi++)
            {
                var studio = model.Mdl.BodyParts[bp].Models[mi];
                var light = result[(bp, mi)] = new Vector3[studio.VertexCount];
                var lods = vtx.BodyParts[bp].Models[mi].Lods;
                for (var lod = 0; lod < lods.Count; lod++)
                    for (var me = 0; me < lods[lod].Meshes.Count; me++)
                        foreach (var group in lods[lod].Meshes[me].StripGroups)
                        {
                            // A file may stop after the LODs it was made for, but what it holds has to line up.
                            if (at >= meshes) { if (lod == 0) { problem = "fewer meshes than the model"; return null; } continue; }
                            var o = HeaderSize + at++ * MeshSize;
                            int fileLod = b.I32(o), count = b.I32(o + 4), offset = b.I32(o + 8);
                            if (fileLod != lod || count != group.MeshVertexIds.Length || offset < 0 || offset + (long)vertexSize * count > data.Length) { problem = "meshes don't match the model"; return null; }
                            if (lod != 0) continue;
                            for (var v = 0; v < count; v++)
                            {
                                var to = studio.Meshes[me].VertexOffset + group.MeshVertexIds[v];
                                if ((uint)to >= (uint)light.Length) { problem = "vertices don't match the model"; return null; }
                                var c = offset + vertexSize * v;
                                // A flat surface sees the three bump directions equally.
                                light[to] = vertexSize == 4 ? Bgra(c) : vertexSize == 12 ? (Bgra(c) + Bgra(c + 4) + Bgra(c + 8)) / 3 : (Bgre(c) + Bgre(c + 4) + Bgre(c + 8)) / 3;
                            }
                        }
            }
        return result;

        Vector3 Bgra(int c) => new(Linear(data[c + 2]), Linear(data[c + 1]), Linear(data[c]));
        Vector3 Bgre(int c) => new Vector3(data[c + 2], data[c + 1], data[c]) * MathF.ScaleB(1 / 256f, data[c + 3] - 128);
    }

    /// <summary>The shader's decode: GammaToLinear(colour x cOverbright), gamma 2.2 and overbright 2 (common_vs_fxc.h).</summary>
    static float Linear(byte c) => MathF.Pow(c / 255f * 2, 2.2f);
}
