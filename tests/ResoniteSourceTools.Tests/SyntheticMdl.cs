using System.Numerics;
using System.Text;

/// <summary>
/// Builds small in-memory studio models (IDST v48) whose animation data exercises every decoder path: RLE channels with several runs,
/// constant Quaternion48/64 + Vector48 tracks, frame sections with the separately stored last frame, an external `.ani` block and
/// `$includemodel`s. <see cref="Layout"/> records offsets so tests can corrupt single fields. Generated data, no game content.
/// </summary>
sealed class SyntheticMdl
{
    public sealed record Layout(int BoneIndex, int AnimDescs, int SeqDescs, int MoveList, int MoveZStream, int SectionTable, int[] SeqAnimIndex)
    {
        public int AnimDesc(int i) => AnimDescs + 100 * i;
    }

    public byte[] Data = [];
    public byte[] Ani = [];
    public Layout L = null!;
    public const string AniName = "models/synth.ani";
    public static readonly Quaternion ChildRaw = Quaternion.Normalize(new(0.5f, 0.25f, -0.125f, 0.8f));

    readonly List<byte> b = [];
    int Reserve(int n) { var p = b.Count; b.AddRange(new byte[n]); return p; }
    void I32(int o, int v) => BitConverter.GetBytes(v).CopyTo(Span(o, 4));
    void I16(int o, int v) => BitConverter.GetBytes((short)v).CopyTo(Span(o, 2));
    void F32(int o, float v) => BitConverter.GetBytes(v).CopyTo(Span(o, 4));
    void Vec(int o, Vector3 v) { F32(o, v.X); F32(o + 4, v.Y); F32(o + 8, v.Z); }
    Span<byte> Span(int o, int n) => System.Runtime.InteropServices.CollectionsMarshal.AsSpan(b).Slice(o, n);
    int Str(string s) { var p = Reserve(s.Length + 1); Encoding.ASCII.GetBytes(s).CopyTo(Span(p, s.Length)); return p; }
    int Shorts(params int[] v) { var p = Reserve(2 * v.Length); for (var i = 0; i < v.Length; i++) I16(p + 2 * i, v[i]); return p; }

    /// <summary>
    /// Bones are (name, parent). Animations: 0 "{prefix}move" (3 frames, RLE on bone 0, raw constants on bone 1), 1 "{prefix}sectioned"
    /// (5 frames, sectionframes 2), 2 "{prefix}external" (2 frames in animblock 1 of <see cref="AniName"/>). Sequences use the same names plus
    /// "{prefix}delta" (STUDIO_DELTA on anim 0) and "{prefix}bad" (references animation 7).
    /// </summary>
    public static SyntheticMdl Build((string Name, int Parent)[]? bones = null, string[]? includes = null, string prefix = "")
    {
        bones ??= [("root", -1), ("child", 0)];
        var m = new SyntheticMdl();
        var b = m.b;
        m.Reserve(408);
        Encoding.ASCII.GetBytes("IDST").CopyTo(m.Span(0, 4));
        m.I32(4, 48);
        m.I32(8, 0x1234);
        Encoding.ASCII.GetBytes("synth.mdl").CopyTo(m.Span(12, 9));

        var boneIndex = m.Reserve(216 * bones.Length);
        m.I32(156, bones.Length); m.I32(160, boneIndex);
        for (var i = 0; i < bones.Length; i++)
        {
            var o = boneIndex + 216 * i;
            m.I32(o + 4, bones[i].Parent);
            m.Vec(o + 32, i == 0 ? new Vector3(1, 2, 3) : new Vector3(0, 0, 10));
            m.F32(o + 56, 1); // quat w (identity), euler 0
            m.Vec(o + 72, new Vector3(0.01f)); // posscale
            m.Vec(o + 84, new Vector3(0.001f)); // rotscale
        }
        for (var i = 0; i < bones.Length; i++) { var o = boneIndex + 216 * i; m.I32(o, m.Str(bones[i].Name) - o); }

        var anims = m.Reserve(300);
        m.I32(180, 3); m.I32(184, anims);
        string[] names = [$"{prefix}move", $"{prefix}sectioned", $"{prefix}external"];
        int[] frames = [3, 5, 2];
        for (var i = 0; i < 3; i++)
        {
            var o = anims + 100 * i;
            m.I32(o, -o); m.I32(o + 4, m.Str(names[i]) - o); m.F32(o + 8, 30); m.I32(o + 16, frames[i]);
        }

        // Animation 0: bone 0 ANIMROT|ANIMPOS (yaw run of 2 valid over 3 frames; x position as two runs), bone 1 RAWROT|RAWPOS.
        var a0 = anims;
        var move = m.Reserve(4 + 12);
        m.I32(a0 + 56, move - a0);
        b[move] = 0; b[move + 1] = 0x0C;
        var zStream = m.Shorts(2 | 3 << 8, 0, 1000);               // valid 2, total 3: 0, 1000 (frame 2 repeats the last valid)
        var xStream = m.Shorts(1 | 1 << 8, 0, 2 | 2 << 8, 100, 200); // runs (1,1) [0] + (2,2) [100, 200]
        m.I16(move + 4 + 4, zStream - (move + 4));                   // rot valueptr z
        m.I16(move + 10, xStream - (move + 10));                     // pos valueptr x
        var raw = m.Reserve(4 + 6 + 6);
        m.I16(move + 2, raw - move);
        b[raw] = 1; b[raw + 1] = 0x03;
        WriteQuat48(m.Span(raw + 4, 6), ChildRaw);
        var half = m.Span(raw + 10, 6);
        BitConverter.GetBytes((Half)4f).CopyTo(half[..2]); BitConverter.GetBytes((Half)5f).CopyTo(half.Slice(2, 2)); BitConverter.GetBytes((Half)6f).CopyTo(half.Slice(4, 2));

        // Animation 1: sectionframes 2 over 5 frames → sections 0, 1, (2 unused), 3 = the separately stored last frame.
        var a1 = anims + 100;
        m.I32(a1 + 84, 2);
        var sections = m.Reserve(8 * 4);
        m.I32(a1 + 80, sections - a1);
        int[][] values = [[1000, 1100], [1200, 1300], [9999], [1400]];
        for (var s = 0; s < 4; s++)
        {
            var list = m.Reserve(4 + 6);
            b[list] = 0; b[list + 1] = 0x04;
            var stream = m.Shorts([values[s].Length | values[s].Length << 8, .. values[s]]);
            m.I16(list + 4, stream - (list + 4));
            m.I32(sections + 8 * s, 0); m.I32(sections + 8 * s + 4, list - a1);
        }

        // Animation 2: animblock 1 → bytes [16, 26) of the .ani: bone 0 RAWPOS (7, 8, 9).
        var a2 = anims + 200;
        m.I32(a2 + 52, 1); m.I32(a2 + 56, 0);
        var ani = new byte[26];
        ani[16] = 0; ani[17] = 0x01;
        BitConverter.GetBytes((Half)7f).CopyTo(ani, 20); BitConverter.GetBytes((Half)8f).CopyTo(ani, 22); BitConverter.GetBytes((Half)9f).CopyTo(ani, 24);
        m.Ani = ani;
        var blocks = m.Reserve(16);
        m.I32(blocks + 8, 16); m.I32(blocks + 12, 26);
        m.I32(348, m.Str(AniName)); m.I32(352, 2); m.I32(356, blocks);

        // Sequences: one per animation, plus delta and bad.
        string[] labels = [.. names, $"{prefix}delta", $"{prefix}bad"];
        int[] refs = [0, 1, 2, 0, 7];
        var seqs = m.Reserve(212 * labels.Length);
        m.I32(188, labels.Length); m.I32(192, seqs);
        var seqAnim = new int[labels.Length];
        for (var i = 0; i < labels.Length; i++)
        {
            var o = seqs + 212 * i;
            m.I32(o, -o); m.I32(o + 4, m.Str(labels[i]) - o); m.I32(o + 8, m.Str("") - o);
            m.I32(o + 12, i == 3 ? 0x4 : 0x1);
            m.I32(o + 68, 1); m.I32(o + 72, 1); m.I32(o + 76, -1); m.I32(o + 80, -1);
            seqAnim[i] = m.Shorts(refs[i]);
            m.I32(o + 60, seqAnim[i] - o);
            var w = m.Reserve(4 * bones.Length);
            for (var k = 0; k < bones.Length; k++) m.F32(w + 4 * k, 1);
            m.I32(o + 156, w - o);
        }

        if (includes is { Length: > 0 })
        {
            var inc = m.Reserve(8 * includes.Length);
            m.I32(336, includes.Length); m.I32(340, inc);
            for (var i = 0; i < includes.Length; i++)
            {
                var o = inc + 8 * i;
                m.I32(o, m.Str("") - o); m.I32(o + 4, m.Str(includes[i]) - o);
            }
        }
        m.Data = [.. b];
        m.L = new Layout(boneIndex, anims, seqs, move, zStream, sections, seqAnim);
        return m;
    }

    internal static void WriteQuat48(Span<byte> s, Quaternion q)
    {
        BitConverter.GetBytes((ushort)Math.Clamp((int)(q.X * 32768) + 32768, 0, 65535)).CopyTo(s[..2]);
        BitConverter.GetBytes((ushort)Math.Clamp((int)(q.Y * 32768) + 32768, 0, 65535)).CopyTo(s.Slice(2, 2));
        var z = (ushort)(Math.Clamp((int)(q.Z * 16384) + 16384, 0, 32767) | (q.W < 0 ? 0x8000 : 0));
        BitConverter.GetBytes(z).CopyTo(s.Slice(4, 2));
    }

    public byte[] With(Action<byte[]> edit) { var c = (byte[])Data.Clone(); edit(c); return c; }
}
