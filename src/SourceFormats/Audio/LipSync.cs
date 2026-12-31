using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using SourceFormats.Choreo;

namespace SourceFormats.Audio;

/// <summary>What Valve's tools wrote into a spoken .wav (chunk "VDAT", CSentence): which phoneme is said when, and how strongly.</summary>
public sealed record LipSync(LipSync.Phoneme[] Phonemes, (float Time, float Value)[] Emphasis)
{
    public readonly record struct Phoneme(int Code, float Start, float End);

    /// <summary>Null = the file has none, like every .mp3.</summary>
    public static LipSync? Read(byte[] wave)
    {
        if (wave.Length < 12 || !wave.AsSpan().StartsWith("RIFF"u8)) return null;
        for (long at = 12; at + 8 <= wave.Length;)
        {
            var size = (long)BinaryPrimitives.ReadUInt32LittleEndian(wave.AsSpan((int)at + 4));
            if (wave.AsSpan((int)at, 4).SequenceEqual("VDAT"u8))
                return Parse(Encoding.Latin1.GetString(wave, (int)at + 8, (int)Math.Min(size, wave.Length - at - 8)));
            at += 8 + size + (size & 1);
        }
        return null;
    }

    static readonly char[] Blank = [' ', '\t', '\r', '\n', '\0'];

    static LipSync? Parse(string text)
    {
        // Subtitles in there are arbitrary bytes of a given length, so only the sections that matter are read.
        static float Number(string s) => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && float.IsFinite(v) ? v : 0;
        var phonemes = new List<Phoneme>();
        var emphasis = new List<(float, float)>();
        var at = 0;
        string Next()
        {
            while (at < text.Length && Blank.Contains(text[at])) at++;
            var from = at;
            while (at < text.Length && !Blank.Contains(text[at])) at++;
            return text[from..at];
        }
        bool Section(string name)
        {
            for (at = 0; (at = text.IndexOf(name, at, StringComparison.Ordinal)) >= 0;)
            {
                var alone = (at == 0 || Blank.Contains(text[at - 1])) && at + name.Length < text.Length && Blank.Contains(text[at + name.Length]);
                at += name.Length;
                if (!alone) continue;
                var after = at;
                if (Next() == "{") return true;
                at = after;
            }
            return false;
        }
        if (Section("WORDS"))
            while (Next() == "WORD")
            {
                // The word itself may have spaces.
                while (at < text.Length && Next() != "{") { }
                for (string code; (code = Next()) is not ("}" or "");)
                {
                    Next(); // its name
                    float start = Number(Next()), end = Number(Next());
                    Next(); // volume
                    if (int.TryParse(code, out var c) && end > start) phonemes.Add(new(c, start, end));
                }
            }
        if (Section("EMPHASIS")) for (string t; (t = Next()) is not ("}" or "");) emphasis.Add((Number(t), Number(Next())));
        return phonemes.Count == 0 ? null : new([.. phonemes.OrderBy(p => p.Start)], [.. emphasis.OrderBy(e => e.Item1)]);
    }

    /// <summary>CSentence::GetIntensity: 0.5 is ordinary speech.</summary>
    public float Strength(float time, float length)
    {
        if (Emphasis.Length == 0) return 0.5f;
        (float Time, float Value) Get(int i) => i < 0 ? (0, 0.5f) : i >= Emphasis.Length ? (length, 0.5f) : Emphasis[i];
        var i = -1;
        while (i + 1 < Emphasis.Length && Emphasis[i + 1].Time < time) i++;
        var (a, b) = (Get(i), Get(i + 1));
        var f = Math.Clamp((time - a.Time) / Math.Clamp(b.Time - a.Time, 0.01f, 1), 0, 1);
        return Math.Clamp(ChoreoTrack.Spline(Get(Math.Max(-1, i - 1)).Value, a.Value, b.Value, Get(Math.Min(Emphasis.Length, i + 2)).Value, f), 0, 1);
    }
}
