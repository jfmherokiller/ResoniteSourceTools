using System.Buffers.Binary;

namespace SourceFormats.Textures;

/// <summary>A picture of a particle's animation, as parts (0 to 1) of the texture.</summary>
public readonly record struct SheetFrame(float Seconds, float Left, float Top, float Right, float Bottom);

/// <param name="Stops">Stays on its last picture instead of starting over.</param>
public sealed record SheetSequence(int Number, bool Stops, IReadOnlyList<SheetFrame> Frames);

/// <summary>The sheet in a particle texture (.vtf resource 0x10, from 7.3 on): which pieces of it are the frames of which sequence.</summary>
public static class ParticleSheet
{
    const int Resource = 0x10, MostSequences = 64, MostFrames = 4096;

    /// <summary>Null = the texture has no sheet.</summary>
    public static IReadOnlyList<SheetSequence>? Read(ReadOnlySpan<byte> vtf)
    {
        static int Int(ReadOnlySpan<byte> s, int at) => at >= 0 && at <= s.Length - 4 ? BinaryPrimitives.ReadInt32LittleEndian(s[at..]) : throw new InvalidDataException("the texture's particle sheet is cut off");
        static float Float(ReadOnlySpan<byte> s, int at) => BitConverter.Int32BitsToSingle(Int(s, at));
        if (vtf.Length < 80 || !vtf[..4].SequenceEqual("VTF\0"u8) || Int(vtf, 4) != 7 || Int(vtf, 8) < 3) return null;
        for (int i = 0, n = Math.Min(Int(vtf, 68), 32); i < n; i++)
        {
            var entry = 80 + i * 8;
            if ((Int(vtf, entry) & 0xFFFFFF) != Resource) continue;
            var start = Int(vtf, entry + 4);
            var size = Int(vtf, start);
            if (size < 8 || size > vtf.Length - start - 4) throw new InvalidDataException("the texture's particle sheet is cut off");
            var s = vtf.Slice(start + 4, size);
            // Version 1 has room for four pictures per frame; the first is the one that shows.
            var pictures = Int(s, 0) switch { 0 => 1, 1 => 4, var v => throw new InvalidDataException($"particle sheet version {v} is unknown") };
            var count = Int(s, 4);
            if (count is < 0 or > MostSequences) throw new InvalidDataException($"a particle sheet with {count} sequences");
            var found = new List<SheetSequence>();
            var at = 8;
            for (var q = 0; q < count; q++)
            {
                var (number, stops, frames) = (Int(s, at), Int(s, at + 4) != 0, Int(s, at + 8));
                if (frames is < 0 or > MostFrames) throw new InvalidDataException($"a particle sheet sequence with {frames} frames");
                at += 16;
                var list = new List<SheetFrame>();
                for (var f = 0; f < frames; f++, at += 4 + 16 * pictures)
                    list.Add(new(Float(s, at), Float(s, at + 4), Float(s, at + 8), Float(s, at + 12), Float(s, at + 16)));
                if (list.Count > 0) found.Add(new(number, stops, list));
            }
            return found.Count > 0 ? found : null;
        }
        return null;
    }
}
