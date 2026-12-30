using System.Buffers.Binary;
using System.Numerics;

namespace SourceFormats.Models;

/// <summary>A local (parent-space) bone transform in Source units, as the engine's CalcAnimation produces it.</summary>
public readonly record struct BonePose(Vector3 Position, Quaternion Rotation);

/// <summary>An animation variant the decoder deliberately doesn't handle; the message names it and what to do instead.</summary>
public sealed class UnsupportedAnimationException(string message) : NotSupportedException(message);

/// <summary>
/// One animdesc decoded per frame over its own model's skeleton. <see cref="Frames"/>[frame][bone] is null where the frame's track list has
/// no entry for that bone (the engine then uses the sequence model's bind pose, or identity for delta animations).
/// </summary>
public sealed record DecodedAnimation(StudioAnimation Desc, BonePose?[][] Frames, IReadOnlySet<int> TrackFlags, int Sections, int ExternalBlocks)
{
    /// <summary>Per-bone STUDIO_FRAME_* flags seen in frame-major (STUDIO_FRAMEANIM) data; <see cref="TrackFlags"/> is empty for those.</summary>
    public IReadOnlySet<int> FrameFlags { get; init; } = new HashSet<int>();
    /// <summary>Frame-major bone poses stored as NaN or infinity (baked simulations in Portal 2 ship some); each holds the bone's previous pose.</summary>
    public int NonFinitePoses { get; init; }
}

/// <summary>
/// Decodes compressed per-bone animation tracks (studio.h mstudioanim_t, bone_setup.cpp CalcBoneQuaternion/CalcBonePosition/ExtractAnimValue):
/// RLE `mstudioanimvalue_t` channels scaled by the bone's rot/pos scale, constant Quaternion48/Quaternion64/Vector48 tracks,
/// frame sections (`sectionframes`, last frame of long animations stored separately) and external `.ani` blocks. Animations flagged
/// STUDIO_FRAMEANIM store whole frames of per-bone Quaternion48/Vector48/Vector values instead (Portal 2 studio.h mstudio_frame_anim_t).
/// Every read is bounds-checked; malformed data throws <see cref="InvalidDataException"/>, unhandled variants <see cref="UnsupportedAnimationException"/>.
/// </summary>
public static class StudioAnimationDecoder
{
    public const int MaxFrames = 100_000;
    const int RawPos = 0x01, RawRot = 0x02, AnimPos = 0x04, AnimRot = 0x08, TrackDelta = 0x10, RawRot2 = 0x20; // STUDIO_ANIM_*
    const int FrameRawPos = 0x01, FrameRawRot = 0x02, FrameAnimPos = 0x04, FrameAnimRot = 0x08, FrameFullAnimPos = 0x10; // STUDIO_FRAME_*
    const int FrameConstPos2 = 0x20, FrameConstRot2 = 0x40, FrameAnimRot2 = 0x80; // later studiomdl (CS:GO, current L4D2); absent from the public headers
    const int FrameHeaderSize = 24;

    /// <summary>
    /// Decodes animation <paramref name="animIndex"/> of <paramref name="mdl"/>. <paramref name="aniData"/> is the model's
    /// <see cref="StudioModel.AnimBlockName"/> file, needed only when the animation lives in blocks &gt; 0.
    /// </summary>
    /// <param name="onlyFrame">Decode just this source frame (the result then holds one frame); other frames aren't read or validated.</param>
    public static DecodedAnimation Decode(StudioModel mdl, int animIndex, byte[]? aniData = null, int? onlyFrame = null)
    {
        if (animIndex < 0 || animIndex >= mdl.Animations.Count)
            throw new InvalidDataException($"{mdl.What}: animation {animIndex} is out of range (the model has {mdl.Animations.Count})");
        var d = mdl.Animations[animIndex];
        var label = $"{mdl.What}: animation '{d.Name}'";
        if (d.FrameCount <= 0 || d.FrameCount > MaxFrames) throw new InvalidDataException($"{label}: frame count {d.FrameCount}");
        if (onlyFrame is { } only && (only < 0 || only >= d.FrameCount))
            throw new ArgumentOutOfRangeException(nameof(onlyFrame), $"{label}: frame {only} of {d.FrameCount}");
        if (d.SectionFrames < 0) throw new InvalidDataException($"{label}: sectionframes {d.SectionFrames}");

        var view = new BinaryView(mdl.Data, mdl.What);
        int sections = 0;
        if (d.SectionFrames > 0)
        {
            sections = d.FrameCount / d.SectionFrames + 2; // studio.cpp pAnim: count = numframes / sectionframes + 2
            view.Check(d.Offset + d.SectionIndex, sections, 8, $"animation '{d.Name}' sections");
        }
        BinaryView? ani = aniData is null ? null : new BinaryView(aniData, mdl.AnimBlockName);
        var bones = mdl.Bones;
        int first = onlyFrame ?? 0, count = onlyFrame is null ? d.FrameCount : 1;
        var frames = new BonePose?[count][];
        var flagsSeen = new HashSet<int>();
        var frameFlags = new HashSet<int>();
        var blocks = new HashSet<long>();
        var nonFinite = 0;
        for (var f = first; f < first + count; f++)
        {
            var (data, start, local) = Locate(mdl, d, view, ani, f, label);
            if (data.Data != mdl.Data) blocks.Add(start);
            var pose = frames[f - first] = new BonePose?[bones.Count];
            if (d.FrameAnim) { nonFinite += FrameMajor(data, start, local, bones, d.Delta, pose, f > first ? frames[f - first - 1] : null, frameFlags, $"{label} frame {f}"); continue; }
            var p = start;
            for (var guard = 0; ; guard++)
            {
                int bone = data.U8(p), flags = data.U8(p + 1);
                if (bone == 255) break; // bone_setup.cpp: "bone -1" terminates the list
                if (bone >= bones.Count) throw new InvalidDataException($"{label} frame {f}: track for bone {bone} at {p}, but the model has {bones.Count} bones");
                if (guard >= bones.Count) throw new InvalidDataException($"{label} frame {f}: track list at {start} is longer than the {bones.Count}-bone skeleton");
                if (pose[bone] is not null) throw new InvalidDataException($"{label} frame {f}: bone {bone} has two tracks");
                flagsSeen.Add(flags);
                pose[bone] = Track(data, p, flags, bones[bone], local, d.FrameCount, label);
                var next = data.I16(p + 2);
                if (next == 0) break;
                if (next < 4) throw new InvalidDataException($"{label} frame {f}: track at {p} links to offset {next}");
                p += next;
            }
        }
        return new DecodedAnimation(d, frames, flagsSeen, sections, blocks.Count) { FrameFlags = frameFlags, NonFinitePoses = nonFinite };
    }

    // mstudio_frame_anim_t: { constantsoffset, frameoffset, framelength, unused[3] }, one flag byte per bone, then a block of constants and
    // framelength-byte frames. Both list the bones in order, rotation before position (Crowbar reads shipped files in that order).
    // Returns how many bones had non-finite values: those keep their pose from `previous` (null = bind pose), so one bad float doesn't lose the animation.
    static int FrameMajor(BinaryView v, long start, int frame, IReadOnlyList<StudioBone> bones, bool delta, BonePose?[] pose, BonePose?[]? previous, HashSet<int> flagsSeen, string label)
    {
        int constantsOffset = v.I32(start), frameOffset = v.I32(start + 4), frameLength = v.I32(start + 8);
        if (frameLength < 0) throw new InvalidDataException($"{label}: frame length {frameLength}");
        var flags = v.Span(start + FrameHeaderSize, bones.Count);
        long constant = start + constantsOffset, value = start + frameOffset + (long)frame * frameLength, frameEnd = value + frameLength;
        var nonFinite = 0;
        for (var b = 0; b < bones.Count; b++)
        {
            int f = flags[b];
            if (f == 0) continue; // no data: the sampler's bind pose
            flagsSeen.Add(f);
            if ((f & (FrameRawPos | FrameRawRot | FrameConstPos2 | FrameConstRot2)) != 0 && constantsOffset <= 0) throw new InvalidDataException($"{label}: bone '{bones[b].Name}' uses constants, but the offset is {constantsOffset}");
            if ((f & (FrameAnimPos | FrameAnimRot | FrameFullAnimPos | FrameAnimRot2)) != 0 && frameOffset <= 0) throw new InvalidDataException($"{label}: bone '{bones[b].Name}' is animated, but the frame offset is {frameOffset}");
            var q = delta ? Quaternion.Identity : bones[b].Rotation;
            var pos = delta ? Vector3.Zero : bones[b].Position;
            if ((f & FrameConstRot2) != 0) { q = Quat48S(v, constant); constant += 6; }
            if ((f & FrameConstPos2) != 0) { pos = v.Vec3(constant); constant += 12; }
            if ((f & FrameRawRot) != 0) { q = Quat48(v, constant); constant += 6; }
            if ((f & FrameRawPos) != 0) { pos = Vec48(v, constant); constant += 6; }
            if ((f & FrameAnimRot2) != 0) { q = Quat48S(v, value); value += 6; }
            if ((f & FrameAnimRot) != 0) { q = Quat48(v, value); value += 6; }
            if ((f & FrameAnimPos) != 0) { pos = Vec48(v, value); value += 6; }
            if ((f & FrameFullAnimPos) != 0) { pos = v.Vec3(value); value += 12; }
            if (value > frameEnd) throw new InvalidDataException($"{label}: bone data runs past the {frameLength}-byte frame at bone '{bones[b].Name}'");
            if (!float.IsFinite(pos.X + pos.Y + pos.Z) || !float.IsFinite(q.X + q.Y + q.Z + q.W))
            {
                nonFinite++;
                pose[b] = previous?[b];
                continue;
            }
            pose[b] = new BonePose(pos, q);
        }
        return nonFinite;
    }

    // studio.cpp mstudioanimdesc_t::pAnim + pAnimBlock: the data source, list start and the frame within the section.
    static (BinaryView Data, long Start, int Frame) Locate(StudioModel mdl, StudioAnimation d, BinaryView view, BinaryView? ani, int frame, string label)
    {
        int block = d.AnimBlock, index = d.AnimIndex, local = frame;
        if (d.SectionFrames > 0)
        {
            int section;
            if (d.FrameCount > d.SectionFrames && frame == d.FrameCount - 1) { local = 0; section = d.FrameCount / d.SectionFrames + 1; }
            else { section = frame / d.SectionFrames; local = frame - section * d.SectionFrames; }
            var at = d.Offset + d.SectionIndex + 8L * section;
            block = view.I32(at);
            index = view.I32(at + 4);
        }
        if (block == -1)
            throw new UnsupportedAnimationException($"{label}: animation data was stripped (animblock -1); the engine can't play it either until the model is recompiled");
        if (block == 0)
        {
            var start = d.Offset + index;
            if (start < 0 || start + 4 > view.Length) throw new InvalidDataException($"{label} frame {frame}: track list at {start} is outside the {view.Length}-byte file");
            return (view, start, local);
        }
        if (block < 0 || block >= mdl.AnimBlocks.Count)
            throw new InvalidDataException($"{label} frame {frame}: animblock {block}, but the model has {mdl.AnimBlocks.Count} blocks");
        if (ani is not { } a)
            throw new UnsupportedAnimationException($"{label}: stored in block {block} of '{mdl.AnimBlockName}', which isn't loaded; mount the game or mod that ships it");
        var b = mdl.AnimBlocks[block];
        if (b.DataStart < 0 || b.DataEnd < b.DataStart || b.DataEnd > a.Length)
            throw new InvalidDataException($"{label}: animblock {block} ({b.DataStart}..{b.DataEnd}) is outside the {a.Length}-byte '{mdl.AnimBlockName}'");
        // mdlcache loads [datastart, dataend) into a buffer and pAnimBlock adds the index to its start.
        var s = (long)b.DataStart + index;
        if (index < 0 || s + 4 > b.DataEnd) throw new InvalidDataException($"{label} frame {frame}: index {index} is outside animblock {block}");
        return (new BinaryView(a.Data, $"{label}: animblock {block}", b.DataStart, b.DataEnd), s, local);
    }

    static BonePose Track(BinaryView v, long p, int flags, StudioBone bone, int frame, int frames, string label)
    {
        var data = p + 4;
        var delta = (flags & TrackDelta) != 0;
        Quaternion q;
        if ((flags & RawRot) != 0) q = Quat48(v, data);
        else if ((flags & RawRot2) != 0) q = Quat64(v, data);
        else if ((flags & AnimRot) != 0)
        {
            var e = new Vector3(Value(v, data, 0, frame, frames, label), Value(v, data, 1, frame, frames, label), Value(v, data, 2, frame, frames, label))
                * bone.RotationScale;
            if (!delta) e += bone.EulerRotation;
            q = AngleQuaternion(e);
        }
        else q = delta ? Quaternion.Identity : bone.Rotation;

        Vector3 pos;
        if ((flags & RawPos) != 0) pos = Vec48(v, data + ((flags & RawRot) != 0 ? 6 : 0) + ((flags & RawRot2) != 0 ? 8 : 0));
        else if ((flags & AnimPos) != 0)
        {
            var vp = data + ((flags & AnimRot) != 0 ? 6 : 0); // studio.h pPosV skips only an ANIMROT value pointer
            pos = new Vector3(Value(v, vp, 0, frame, frames, label), Value(v, vp, 1, frame, frames, label), Value(v, vp, 2, frame, frames, label))
                * bone.PositionScale;
            if (!delta) pos += bone.Position;
        }
        else pos = delta ? Vector3.Zero : bone.Position;
        if (!float.IsFinite(pos.X + pos.Y + pos.Z) || !float.IsFinite(q.X + q.Y + q.Z + q.W))
            throw new InvalidDataException($"{label}: bone '{bone.Name}' decodes to a non-finite transform (track at {p}, flags 0x{flags:x2}, " +
                $"posscale {bone.PositionScale}, rotscale {bone.RotationScale}, bind euler {bone.EulerRotation})");
        return new BonePose(pos, q);
    }

    /// <summary>bone_setup.cpp ExtractAnimValue (whole frames): RLE runs of (valid, total) headers followed by `valid` shorts.</summary>
    static float Value(BinaryView v, long valuePtr, int axis, int frame, int frames, string label)
    {
        var offset = v.I16(valuePtr + 2 * axis);
        if (offset <= 0) return 0; // mstudioanim_valueptr_t::pAnimvalue: no channel
        var a = valuePtr + offset;
        var k = frame;
        for (var runs = 0; ; runs++)
        {
            int valid = v.U8(a), total = v.U8(a + 1);
            if (total == 0 || runs > frames)
                throw new InvalidDataException($"{label}: value stream at {valuePtr + offset} ends before frame {frame} (run {runs} has total {total})");
            if (total > k) return v.I16(a + 2L * (valid > k ? k + 1 : valid));
            k -= total;
            a += 2L * (valid + 1);
        }
    }

    // compressed_vector.h: Quaternion48 = x:16 y:16 z:15 wneg:1, Quaternion64 = x:21 y:21 z:21 wneg:1, Vector48 = 3 x float16.
    static Quaternion Quat48(BinaryView v, long o)
    {
        int zw = v.U16(o + 4);
        return WithW((v.U16(o) - 32768) / 32768f, (v.U16(o + 2) - 32768) / 32768f, ((zw & 0x7FFF) - 16384) / 16384f, (zw & 0x8000) != 0);
    }

    // Quaternion48S (Valve's definition, quoted in Crowbar's SourceQuaternion48bitsViaBytes.vb): the three smaller components as 15-bit values, starting at
    // x + offset and wrapping; the top bits hold offset (high, low) and the sign of the largest, which is rebuilt from the unit length.
    static Quaternion Quat48S(BinaryView v, long o)
    {
        int a = v.U16(o), b = v.U16(o + 2), c = v.U16(o + 4), offset = (a >> 15) * 2 + (b >> 15);
        static float Part(int s) => ((s & 0x7FFF) - 16384) / 23168f;
        float x = Part(a), y = Part(b), z = Part(c), largest = MathF.Sqrt(MathF.Max(0, 1 - x * x - y * y - z * z));
        if ((c & 0x8000) != 0) largest = -largest;
        return offset switch
        {
            0 => new(x, y, z, largest),
            1 => new(largest, x, y, z),
            2 => new(z, largest, x, y),
            _ => new(y, z, largest, x),
        };
    }

    static Quaternion Quat64(BinaryView v, long o)
    {
        var bits = BinaryPrimitives.ReadUInt64LittleEndian(v.Span(o, 8));
        const double scale = 1 / 1048576.5;
        return WithW((float)(((long)(bits & 0x1FFFFF) - 1048576) * scale), (float)(((long)((bits >> 21) & 0x1FFFFF) - 1048576) * scale),
            (float)(((long)((bits >> 42) & 0x1FFFFF) - 1048576) * scale), (bits >> 63) != 0);
    }

    static Quaternion WithW(float x, float y, float z, bool negative)
    {
        var w = MathF.Sqrt(MathF.Max(0, 1 - x * x - y * y - z * z));
        return new Quaternion(x, y, z, negative ? -w : w);
    }

    static Vector3 Vec48(BinaryView v, long o) => new(v.F16(o), v.F16(o + 2), v.F16(o + 4));

    /// <summary>mathlib AngleQuaternion(RadianEuler): x = roll, y = pitch, z = yaw, radians.</summary>
    public static Quaternion AngleQuaternion(Vector3 angles)
    {
        var (sy, cy) = MathF.SinCos(angles.Z * 0.5f);
        var (sp, cp) = MathF.SinCos(angles.Y * 0.5f);
        var (sr, cr) = MathF.SinCos(angles.X * 0.5f);
        float srXcp = sr * cp, crXsp = cr * sp, crXcp = cr * cp, srXsp = sr * sp;
        return new Quaternion(srXcp * cy - crXsp * sy, crXsp * cy + srXcp * sy, crXcp * sy - srXsp * cy, crXcp * cy + srXsp * sy);
    }
}
