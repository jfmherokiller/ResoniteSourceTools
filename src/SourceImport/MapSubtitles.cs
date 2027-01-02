using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using SourceFormats.Choreo;
using SourceFs;

namespace SourceImport;

/// <summary>resource/closecaption_(language).dat: what is said, by the name of its sound (captioncompiler.h, hud_closecaption.cpp).</summary>
static partial class MapSubtitles
{
    /// <summary>Of these sounds (MapSounds.Key). Every folder of the game may have a file; the first that knows a sound counts, and the chosen language comes before English.</summary>
    public static Dictionary<string, string> Read(MountedFileSystem fs, IEnumerable<string> sounds, string language)
    {
        var wanted = sounds.Where(s => !s.EndsWith(MapSounds.Female, StringComparison.Ordinal)).GroupBy(s => ChoreoScene.Crc32(Encoding.UTF8.GetBytes(s))).ToDictionary(g => g.Key, g => g.First());
        var found = new Dictionary<string, string>(StringComparer.Ordinal);
        if (wanted.Count == 0) return found;
        foreach (var tongue in new[] { language, MountOptions.English }.Distinct(StringComparer.OrdinalIgnoreCase))
            foreach (var m in fs.Mounts.Where(m => m.PathIds.Contains("game")))
            {
                using var s = m.Provider.Open($"resource/closecaption_{tongue}.dat");
                if (s is null) continue;
                using var all = new MemoryStream();
                s.CopyTo(all);
                foreach (var (hash, text) in Parse(all.ToArray(), wanted.ContainsKey)) found.TryAdd(wanted[hash], text);
            }
        return found;
    }

    internal static IEnumerable<(uint Hash, string Text)> Parse(byte[] b, Func<uint, bool> wanted)
    {
        const int Header = 24, Entry = 12;
        int I(int at) => BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(at));
        if (b.Length < Header || I(0) != 0x44434356 || I(4) != 1) yield break; // "VCCD"
        int block = I(12), count = I(16), data = I(20);
        for (var i = 0; i < count && Header + (i + 1) * Entry <= b.Length; i++)
        {
            var at = Header + i * Entry;
            var hash = (uint)I(at);
            if (!wanted(hash)) continue;
            long from = data + (long)I(at + 4) * block + BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(at + 8));
            int length = BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(at + 10));
            if (from < 0 || from + length > b.Length) continue;
            yield return (hash, Encoding.Unicode.GetString(b, (int)from, length).TrimEnd('\0'));
        }
    }

    /// <param name="After">Seconds after the sound has started.</param>
    /// <param name="Length">Seconds it stays; null = as long as the sound.</param>
    public sealed record Line(string Text, float After, float? Length, float[] Color);

    [GeneratedRegex(@"<(\w+)(?::([^>]*))?>")]
    private static partial Regex Tag();

    /// <summary>The tags of a caption. Empty for noises (sfx), which the games' "subtitles" leave out too.</summary>
    /// <param name="pause">Seconds in which the same one isn't shown again.</param>
    public static List<Line> Lines(string caption, out float pause)
    {
        static float F(string s) => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v is >= 0 and < 600 ? v : 0;
        static float[]? Colour(string s) => s.Split(',') is { Length: 3 } p ? [.. p.Select(x => Math.Clamp(F(x) / 255, 0, 1))] : null;
        var lines = new List<Line>();
        var text = new StringBuilder();
        float[] color = [1, 1, 1];
        float after = 0;
        float? length = null;
        pause = 0;
        void End()
        {
            if (text.ToString().Trim() is { Length: > 0 } t) lines.Add(new(t, after, length, color));
            text.Clear();
        }
        var read = 0;
        foreach (Match m in Tag().Matches(caption))
        {
            text.Append(caption, read, m.Index - read);
            read = m.Index + m.Length;
            var value = m.Groups[2].Value;
            switch (m.Groups[1].Value.ToLowerInvariant())
            {
                case "sfx": return [];
                case "clr": color = Colour(value) ?? color; break;
                case "playerclr": color = Colour(value.Split(':')[^1]) ?? color; break;
                case "len": length = F(value); break;
                case "norepeat": pause = F(value); break;
                case "cr": text.Append('\n'); break;
                case "delay": End(); after += F(value); break;
            }
        }
        text.Append(caption, read, caption.Length - read);
        End();
        return lines;
    }

    /// <summary>Breaks lines at words.</summary>
    public static string Wrap(string text, int width)
    {
        var all = new List<string>();
        foreach (var part in text.Split('\n'))
        {
            var line = new StringBuilder();
            foreach (var word in part.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (line.Length > 0 && line.Length + 1 + word.Length > width) { all.Add(line.ToString()); line.Clear(); }
                if (line.Length > 0) line.Append(' ');
                line.Append(word);
            }
            all.Add(line.ToString());
        }
        return string.Join('\n', all);
    }
}
