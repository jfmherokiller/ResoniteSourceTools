using System.Numerics;
using System.Text;

/// <summary>
/// A minimal drawable studio model (IDST v48 + IDSV v4 + VTX v7) with matching checksums: one quad (two triangles) on bone 0 of a two-bone skeleton,
/// material "synth/quad", and three flexes: a plain one, a left/right pair and one with an eyelid-style ramp. Generated data, no game content.
/// </summary>
static class SyntheticModel
{
    public const string Material = "synth/quad";
    public static readonly Vector3[] Corners = [new(0, 0, 0), new(0, 10, 0), new(0, 10, 20), new(0, 0, 20)]; // facing +X

    public static (byte[] Mdl, byte[] Vvd, byte[] Vtx) Build(int bones = 2, bool flexes = true, int checksum = 0x1234, params string[] otherSkins)
    {
        var b = new List<byte>();
        int Reserve(int n) { var p = b.Count; b.AddRange(new byte[n]); return p; }
        Span<byte> At(int o, int n) => System.Runtime.InteropServices.CollectionsMarshal.AsSpan(b).Slice(o, n);
        void I32(int o, int v) => BitConverter.TryWriteBytes(At(o, 4), v);
        void F32(int o, float v) => BitConverter.TryWriteBytes(At(o, 4), v);
        void F16(int o, float v) => BitConverter.TryWriteBytes(At(o, 2), (Half)v);
        int Str(string s) { var p = Reserve(s.Length + 1); Encoding.ASCII.GetBytes(s).CopyTo(At(p, s.Length)); return p; }

        Reserve(408);
        Encoding.ASCII.GetBytes("IDST").CopyTo(At(0, 4));
        I32(4, 48); I32(8, checksum);
        Encoding.ASCII.GetBytes("synth/quad.mdl").CopyTo(At(12, 14));
        var bone = Reserve(216 * bones);
        I32(156, bones); I32(160, bone);
        for (var i = 0; i < bones; i++) { var o = bone + 216 * i; I32(o + 4, i - 1); F32(o + 40, i * 10); F32(o + 56, 1); foreach (var d in new[] { 96, 116, 136 }) F32(o + d, 1); I32(o, Str($"bone{i}") - o); }
        string[] textures = ["quad", .. otherSkins];
        var texture = Reserve(64 * textures.Length); I32(204, textures.Length); I32(208, texture);
        for (var i = 0; i < textures.Length; i++) I32(texture + 64 * i, Str(textures[i]) - (texture + 64 * i));
        var dirs = Reserve(4); I32(212, 1); I32(216, dirs); I32(dirs, Str(@"synth\"));
        var skins = Reserve((2 * textures.Length + 3) / 4 * 4); I32(220, 1); I32(224, textures.Length); I32(228, skins);
        for (var i = 0; i < textures.Length; i++) BitConverter.TryWriteBytes(At(skins + 2 * i, 2), (short)i);
        string[] names = ["smile", "left", "right", "lid"];
        var descs = Reserve(4 * names.Length); I32(260, names.Length); I32(264, descs);
        for (var i = 0; i < names.Length; i++) I32(descs + 4 * i, Str(names[i]) - (descs + 4 * i));

        var part = Reserve(16); I32(232, 1); I32(236, part);
        I32(part, Str("body") - part); I32(part + 4, 1); I32(part + 8, 1);
        var model = Reserve(148); I32(part + 12, model - part);
        Encoding.ASCII.GetBytes("quad.smd").CopyTo(At(model, 8));
        I32(model + 72, 1); I32(model + 80, 4);
        var mesh = Reserve(116); I32(model + 76, mesh - model);
        I32(mesh + 8, 4);
        if (flexes)
        {
            // (desc, pair, ramp, (vertex, side, delta)[])
            (int Desc, int Pair, Vector4 Ramp, (int V, byte Side, Vector3 D)[] Verts)[] list =
            [
                (0, 0, new(0, 1, 10, 11), [(1, 0, new(1, 0, 0)), (2, 0, new(0, 0, 2))]),
                (1, 2, new(0, 1, 10, 11), [(0, 0, new(0, 1, 0)), (3, 255, new(0, 4, 0))]),
                (3, 0, new(-11, -10, -2, 0), [(2, 0, new(0, 0, -5))]),
            ];
            var flex = Reserve(60 * list.Length); I32(mesh + 16, list.Length); I32(mesh + 20, flex - mesh);
            for (var i = 0; i < list.Length; i++)
            {
                var o = flex + 60 * i; var f = list[i];
                I32(o, f.Desc); F32(o + 4, f.Ramp.X); F32(o + 8, f.Ramp.Y); F32(o + 12, f.Ramp.Z); F32(o + 16, f.Ramp.W); I32(o + 28, f.Pair);
                var verts = Reserve(16 * f.Verts.Length); I32(o + 20, f.Verts.Length); I32(o + 24, verts - o);
                for (var k = 0; k < f.Verts.Length; k++)
                {
                    var v = verts + 16 * k;
                    BitConverter.TryWriteBytes(At(v, 2), (ushort)f.Verts[k].V); b[v + 2] = 255; b[v + 3] = f.Verts[k].Side;
                    F16(v + 4, f.Verts[k].D.X); F16(v + 6, f.Verts[k].D.Y); F16(v + 8, f.Verts[k].D.Z);
                }
            }
        }
        var mdl = b.ToArray();

        b.Clear();
        Reserve(64);
        Encoding.ASCII.GetBytes("IDSV").CopyTo(At(0, 4));
        I32(4, 4); I32(8, checksum); I32(12, 1); I32(16, 4); I32(56, 64);
        foreach (var c in Corners)
        {
            var o = Reserve(48);
            F32(o, 1); b[o + 15] = 1; // weight 1 on bone 0
            F32(o + 16, c.X); F32(o + 20, c.Y); F32(o + 24, c.Z); F32(o + 28, 1);
            F32(o + 40, c.Y / 10); F32(o + 44, 1 - c.Z / 20);
        }
        var vvd = b.ToArray();

        b.Clear();
        Reserve(36);
        I32(0, 7); I32(12, 3); I32(16, checksum); I32(20, 1); I32(28, 1); I32(32, 36);
        int bp = Reserve(8), mo = Reserve(8), lod = Reserve(12), me = Reserve(9), sg = Reserve(25), strip = Reserve(27);
        I32(bp, 1); I32(bp + 4, mo - bp); I32(mo, 1); I32(mo + 4, lod - mo); I32(lod, 1); I32(lod + 4, me - lod); I32(me, 1); I32(me + 4, sg - me);
        int[] order = [0, 2, 1, 0, 3, 2]; // clockwise seen from the front, like the engine's files
        int vertices = Reserve(9 * 4), indices = Reserve(2 * order.Length);
        for (var i = 0; i < 4; i++) BitConverter.TryWriteBytes(At(vertices + 9 * i + 4, 2), (ushort)i);
        for (var i = 0; i < order.Length; i++) BitConverter.TryWriteBytes(At(indices + 2 * i, 2), (ushort)order[i]);
        I32(sg, 4); I32(sg + 4, vertices - sg); I32(sg + 8, order.Length); I32(sg + 12, indices - sg); I32(sg + 16, 1); I32(sg + 20, strip - sg);
        I32(strip, order.Length); I32(strip + 8, 4); b[strip + 18] = 1;
        return (mdl, vvd, b.ToArray());
    }

    /// <summary>The three files under <paramref name="stem"/> (e.g. models/synth/quad), as a game would ship them.</summary>
    public static Dictionary<string, byte[]> Files(string stem, int bones = 2, bool flexes = true, params string[] otherSkins)
    {
        var (mdl, vvd, vtx) = Build(bones, flexes, 0x1234, otherSkins);
        return new() { [stem + ".mdl"] = mdl, [stem + ".vvd"] = vvd, [stem + ".dx90.vtx"] = vtx };
    }
}
