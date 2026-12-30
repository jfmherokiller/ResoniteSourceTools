using System.Numerics;
using SourceFormats.Models;

namespace SourceFormats;

/// <summary>
/// info_overlay as vbsp stores it (doverlay_t, 352 bytes): a quad around <see cref="Origin"/> projected along <see cref="Normal"/> onto <see cref="Faces"/>.
/// <see cref="Corners"/> are along (<see cref="BasisU"/>, <see cref="BasisV"/>) and take texture coordinates (U0,V0) (U0,V1) (U1,V1) (U1,V0).
/// </summary>
public sealed record BspOverlay(int Id, int TexInfo, int RenderOrder, int[] Faces, Vector2 U, Vector2 V, Vector2[] Corners, Vector3 Origin, Vector3 Normal, Vector3 BasisU, Vector3 BasisV)
{
    const int Lump = 45, Size = 352;

    public static IReadOnlyList<BspOverlay> Read(BspFile bsp)
    {
        var data = bsp.Lump(Lump);
        if (data.Length > 0 && bsp.LumpVersion(Lump) != 0) throw new InvalidDataException($"overlays: lump version {bsp.LumpVersion(Lump)} (Strata) isn't supported yet");
        if (data.Length % Size != 0) throw new InvalidDataException($"overlays: lump is {data.Length} bytes, not a multiple of {Size}");
        var b = new BinaryView(data, $"{bsp.Name} overlays");
        var list = new List<BspOverlay>();
        for (var o = 0; o < data.Length; o += Size)
        {
            var packed = b.U16(o + 6); // render order in the top two bits
            var count = packed & 0x3FFF;
            if (count > 64) throw new InvalidDataException($"overlay {o / Size}: {count} faces");
            var points = Enumerable.Range(0, 4).Select(i => b.Vec3(o + 280 + 12 * i)).ToArray();
            // vbsp hides BasisU, and whether V is flipped, in the unused z of the four points (overlay.cpp Overlay_EmitOverlayFace).
            Vector3 normal = b.Vec3(o + 340), u = new(points[0].Z, points[1].Z, points[2].Z);
            var v = Vector3.Cross(normal, u) * (points[3].Z == 1 ? -1 : 1);
            list.Add(new(b.I32(o), b.I16(o + 4), packed >> 14, [.. Enumerable.Range(0, count).Select(i => b.I32(o + 8 + 4 * i))], new(b.F32(o + 264), b.F32(o + 268)), new(b.F32(o + 272), b.F32(o + 276)),
                [.. points.Select(p => new Vector2(p.X, p.Y))], b.Vec3(o + 328), normal, u, v));
        }
        return list;
    }
}
