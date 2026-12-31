using System.Buffers.Binary;
using System.Text;

namespace SourceFormats.Choreo;

/// <summary>A compiled .vfe (flexsettinghdr_t, studio.h): named expressions, each a list of sliders. The phoneme files give one per phoneme code.</summary>
public sealed class ExpressionFile
{
    /// <summary>How far an expression moves one slider; <paramref name="Influence"/> is how much of what was there before gives way.</summary>
    public readonly record struct Setting(string Slider, float Weight, float Influence);

    readonly Dictionary<string, Setting[]> named = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<int, Setting[]> coded = [];

    public Setting[]? Find(string name) => named.GetValueOrDefault(name);
    public Setting[]? Find(int code) => coded.GetValueOrDefault(code);
    public int Count => named.Count;

    public static ExpressionFile Read(byte[] data)
    {
        int I32(long at) => at >= 0 && at <= data.Length - 4 ? BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan((int)at)) : throw new InvalidDataException("expression file ends early");
        string Text(long at)
        {
            if (at < 0 || at >= data.Length) throw new InvalidDataException("expression file: text outside the file");
            var end = Array.IndexOf(data, (byte)0, (int)at);
            return Encoding.UTF8.GetString(data, (int)at, (end < 0 ? data.Length : end) - (int)at);
        }
        int Count(long at) => I32(at) is var n and >= 0 and < 100_000 ? n : throw new InvalidDataException("expression file: bad count");
        if (I32(0) != ('V' << 16 | 'F' << 8 | 'E')) throw new InvalidDataException("not an expression file");
        int settings = Count(76), first = I32(80), codes = Count(88), code = I32(92), keys = Count(96), names = I32(100);
        var sliders = new string[keys];
        for (var i = 0; i < keys; i++) sliders[i] = Text(I32(names + 4L * i));
        var all = new Setting[settings][];
        var file = new ExpressionFile();
        for (var i = 0; i < settings; i++)
        {
            var at = first + 24L * i;
            int count = Count(at + 8), from = I32(at + 20);
            all[i] = new Setting[count];
            for (var k = 0; k < count; k++)
            {
                var w = at + from + 12L * k;
                if (I32(w) is not (>= 0 and var key) || key >= keys) throw new InvalidDataException("expression file: bad slider");
                all[i][k] = new(sliders[key], BitConverter.Int32BitsToSingle(I32(w + 4)), BitConverter.Int32BitsToSingle(I32(w + 8)));
            }
            file.named.TryAdd(Text(at + I32(at)), all[i]);
        }
        for (var i = 0; i < codes; i++) if (I32(code + 4L * i) is >= 0 and var n && n < settings) file.coded[i] = all[n];
        return file;
    }
}
