using System.Buffers.Binary;
using NLayer;

namespace SourceFormats.Audio;

/// <summary>
/// A sound file decoded to 16-bit PCM: RIFF WAVE (PCM, float, MS-ADPCM) or MP3. The engine loops a .wav when it holds a loop point, a "cue " or "smpl" chunk, and
/// then from that sample to the end; nothing in the map says so.
/// </summary>
public sealed class SoundWave
{
    public required int Channels { get; init; }
    public required int Rate { get; init; }
    /// <summary>Interleaved.</summary>
    public required short[] Samples { get; init; }
    /// <summary>Frame a looping sound returns to; null = plays once.</summary>
    public int? LoopStart { get; init; }

    public int Frames => Samples.Length / Channels;
    public double Seconds => (double)Frames / Rate;

    public static SoundWave Read(byte[] data) => data.AsSpan().StartsWith("RIFF"u8) ? ReadRiff(data) : ReadMp3(data);

    static SoundWave ReadMp3(byte[] data)
    {
        try
        {
            using var file = new MpegFile(new MemoryStream(data));
            var samples = new List<short>();
            var buffer = new float[1 << 14];
            for (int n; (n = file.ReadSamples(buffer, 0, buffer.Length)) > 0;)
                for (var i = 0; i < n; i++) samples.Add(Sample(buffer[i]));
            if (samples.Count == 0 || file.Channels is < 1 or > 2 || file.SampleRate <= 0) throw new InvalidDataException("no MP3 audio");
            return new() { Channels = file.Channels, Rate = file.SampleRate, Samples = [.. samples] };
        }
        catch (Exception e) when (e is not InvalidDataException and not OutOfMemoryException) { throw new InvalidDataException($"MP3: {e.Message}", e); }
    }

    static short Sample(double v) => (short)Math.Clamp(Math.Round(v * 32767), short.MinValue, short.MaxValue);

    static SoundWave ReadRiff(byte[] d)
    {
        if (d.Length < 12 || !d.AsSpan(8, 4).SequenceEqual("WAVE"u8)) throw new InvalidDataException("not a WAVE file");
        ReadOnlySpan<byte> format = default, audio = default;
        int? cue = null, loop = null, frames = null;
        for (var at = 12; at + 8 <= d.Length;)
        {
            var id = d.AsSpan(at, 4);
            var size = (long)BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(at + 4));
            var body = d.AsSpan(at + 8, (int)Math.Min(size, d.Length - at - 8)); // some files say more than they hold
            if (id.SequenceEqual("fmt "u8)) format = body;
            else if (id.SequenceEqual("data"u8) && audio.IsEmpty) audio = body;
            else if (id.SequenceEqual("fact"u8) && body.Length >= 4) frames = BinaryPrimitives.ReadInt32LittleEndian(body);
            else if (id.SequenceEqual("cue "u8) && body.Length >= 28 && BinaryPrimitives.ReadInt32LittleEndian(body) > 0) cue = BinaryPrimitives.ReadInt32LittleEndian(body[24..]);
            else if (id.SequenceEqual("smpl"u8) && body.Length >= 52 && BinaryPrimitives.ReadInt32LittleEndian(body[28..]) > 0) loop = BinaryPrimitives.ReadInt32LittleEndian(body[44..]);
            var next = at + 8 + size + (size & 1);
            if (next > int.MaxValue) break;
            at = (int)next;
        }
        if (format.Length < 16) throw new InvalidDataException("no format chunk");
        int tag = BinaryPrimitives.ReadUInt16LittleEndian(format), channels = BinaryPrimitives.ReadUInt16LittleEndian(format[2..]), rate = BinaryPrimitives.ReadInt32LittleEndian(format[4..]),
            align = BinaryPrimitives.ReadUInt16LittleEndian(format[12..]), bits = BinaryPrimitives.ReadUInt16LittleEndian(format[14..]);
        if (tag == 0xFFFE && format.Length >= 26) tag = BinaryPrimitives.ReadUInt16LittleEndian(format[24..]);
        if (channels is < 1 or > 2 || rate is < 1000 or > 400_000) throw new InvalidDataException($"{channels} channels at {rate} Hz");
        var samples = (tag, bits) switch
        {
            (1, 8 or 16 or 24 or 32) or (3, 32) => Pcm(audio, tag == 3, bits / 8),
            (2, 4) => Adpcm(audio, format, channels, align),
            _ => throw new InvalidDataException($"audio format {tag} with {bits} bits"),
        };
        var count = samples.Length / channels;
        if (tag == 2 && frames is > 0 and var said && said < count) count = said; // the last block is padded
        if (count == 0) throw new InvalidDataException("no audio");
        return new() { Channels = channels, Rate = rate, Samples = samples[..(count * channels)], LoopStart = (loop ?? cue) is { } start ? start >= 0 && start < count ? start : 0 : null };
    }

    static short[] Pcm(ReadOnlySpan<byte> audio, bool real, int size)
    {
        var samples = new short[audio.Length / size];
        for (var i = 0; i < samples.Length; i++)
        {
            var s = audio.Slice(i * size, size);
            samples[i] = real ? BinaryPrimitives.ReadSingleLittleEndian(s) is var f && float.IsFinite(f) ? Sample(f) : (short)0
                : size == 1 ? (short)((s[0] - 128) << 8) : BinaryPrimitives.ReadInt16LittleEndian(s[(size - 2)..]);
        }
        return samples;
    }

    static readonly int[] Adaptation = [230, 230, 230, 230, 307, 409, 512, 614, 768, 614, 512, 409, 307, 230, 230, 230];

    /// <summary>Microsoft ADPCM: blocks of a header per channel (predictor, delta, two samples) and 4-bit steps.</summary>
    static short[] Adpcm(ReadOnlySpan<byte> audio, ReadOnlySpan<byte> format, int channels, int align)
    {
        var header = 7 * channels;
        if (align <= header || format.Length < 22) throw new InvalidDataException("bad ADPCM format");
        int perBlock = BinaryPrimitives.ReadUInt16LittleEndian(format[18..]), sets = BinaryPrimitives.ReadUInt16LittleEndian(format[20..]);
        if (sets == 0 || format.Length < 22 + sets * 4) throw new InvalidDataException("bad ADPCM coefficients");
        var output = new List<short>(audio.Length * 2);
        Span<int> c1 = stackalloc int[2], c2 = stackalloc int[2], delta = stackalloc int[2], s1 = stackalloc int[2], s2 = stackalloc int[2];
        for (var at = 0; at + header <= audio.Length; at += align)
        {
            var block = audio.Slice(at, Math.Min(align, audio.Length - at));
            for (var c = 0; c < channels; c++)
            {
                var set = Math.Min(block[c], sets - 1);
                c1[c] = BinaryPrimitives.ReadInt16LittleEndian(format[(22 + set * 4)..]);
                c2[c] = BinaryPrimitives.ReadInt16LittleEndian(format[(24 + set * 4)..]);
                delta[c] = BinaryPrimitives.ReadInt16LittleEndian(block[(channels + c * 2)..]);
                s1[c] = BinaryPrimitives.ReadInt16LittleEndian(block[(channels * 3 + c * 2)..]);
                s2[c] = BinaryPrimitives.ReadInt16LittleEndian(block[(channels * 5 + c * 2)..]);
            }
            for (var c = 0; c < channels; c++) output.Add((short)s2[c]);
            for (var c = 0; c < channels; c++) output.Add((short)s1[c]);
            var steps = Math.Min((block.Length - header) * 2, perBlock > 2 ? (perBlock - 2) * channels : int.MaxValue);
            for (var i = 0; i < steps; i++)
            {
                var c = i % channels;
                int nibble = (i & 1) == 0 ? block[header + i / 2] >> 4 : block[header + i / 2] & 15, signed = nibble > 7 ? nibble - 16 : nibble;
                var value = Math.Clamp((s1[c] * c1[c] + s2[c] * c2[c]) / 256 + signed * delta[c], short.MinValue, short.MaxValue);
                (s2[c], s1[c]) = (s1[c], value);
                delta[c] = Math.Max(16, Adaptation[nibble] * delta[c] / 256);
                output.Add((short)value);
            }
        }
        return [.. output];
    }

    /// <summary>16-bit PCM. Players that can only repeat a whole file need <paramref name="from"/> = <see cref="LoopStart"/>, which loses the part before the loop.</summary>
    public void Write(Stream s, int from = 0)
    {
        var bytes = (Frames - from) * Channels * 2;
        using var w = new BinaryWriter(s, System.Text.Encoding.ASCII, leaveOpen: true);
        w.Write("RIFF"u8); w.Write(36 + bytes); w.Write("WAVEfmt "u8);
        w.Write(16); w.Write((short)1); w.Write((short)Channels); w.Write(Rate); w.Write(Rate * Channels * 2); w.Write((short)(Channels * 2)); w.Write((short)16);
        w.Write("data"u8); w.Write(bytes);
        for (var i = from * Channels; i < Samples.Length; i++) w.Write(Samples[i]);
    }
}
