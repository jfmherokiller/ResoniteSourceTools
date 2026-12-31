using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace SourceFormats.Particles;

/// <summary>A particle system as its author wrote it: everything it does is a list of parts with settings.</summary>
public sealed record ParticleDefinition(string Name, ParticlePart Settings, IReadOnlyList<ParticlePart> Renderers, IReadOnlyList<ParticlePart> Emitters, IReadOnlyList<ParticlePart> Initializers,
    IReadOnlyList<ParticlePart> Operators, IReadOnlyList<ParticlePart> Forces, IReadOnlyList<ParticlePart> Constraints, IReadOnlyList<(string Name, float Delay)> Children);

/// <summary>
/// One renderer, emitter, initializer or operator. Files write the same names with spaces, underscores and any capitals, so all of them are compared in lower case with
/// spaces. What a file leaves out has the engine's default, which the caller gives.
/// </summary>
public sealed class ParticlePart(string function, IReadOnlyDictionary<string, object> values)
{
    public string Function { get; } = Key(function);

    public static string Key(string name) => name.Trim().Replace('_', ' ').ToLowerInvariant();

    public float Number(string name, float otherwise) => values.GetValueOrDefault(name) switch { float f when float.IsFinite(f) => f, int i => i, bool b => b ? 1 : 0, _ => otherwise };
    public bool Flag(string name, bool otherwise = false) => values.GetValueOrDefault(name) switch { bool b => b, int i => i != 0, _ => otherwise };
    public string Text(string name) => values.GetValueOrDefault(name) as string ?? "";
    public Vector3 Vector(string name, Vector3 otherwise = default) =>
        values.GetValueOrDefault(name) is Vector4 v && float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z) ? new(v.X, v.Y, v.Z) : otherwise;
    /// <summary>Colour and opacity, 0 to 1 as stored (sRGB).</summary>
    public Vector4 Color(string name, Vector4 otherwise) => values.GetValueOrDefault(name) is uint c ? new Vector4(c & 255, c >> 8 & 255, c >> 16 & 255, c >> 24) / 255 : otherwise;
}

/// <summary>.pcf: particle systems in Valve's binary DMX. docs/particles.md has the layout.</summary>
public static class ParticleFile
{
    const int MostElements = 1_000_000;

    sealed record Element(string Type, string Name)
    {
        public Dictionary<string, object> Values { get; } = new(StringComparer.Ordinal);
    }

    /// <summary>Another element of the file.</summary>
    readonly record struct Link(int Element);

    ref struct Cursor(ReadOnlySpan<byte> data)
    {
        readonly ReadOnlySpan<byte> data = data;
        public int At { get; private set; }
        public readonly int Left => data.Length - At;

        public ReadOnlySpan<byte> Take(int n)
        {
            if (n < 0 || n > Left) throw new InvalidDataException($"particle file ends in the middle of a value at {At}");
            var s = data.Slice(At, n);
            At += n;
            return s;
        }
        public byte Byte() => Take(1)[0];
        public int Short() => BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
        public int Int() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));
        public float Float() => BinaryPrimitives.ReadSingleLittleEndian(Take(4));
        public string Text()
        {
            var n = data[At..].IndexOf((byte)0);
            if (n < 0) throw new InvalidDataException("particle file has a string without an end");
            var s = Encoding.UTF8.GetString(Take(n));
            At++;
            return s;
        }
        /// <summary>A number of things that take at least <paramref name="size"/> bytes each.</summary>
        public int Count(int size) => Int() is var n && n >= 0 && (long)n * size <= Left ? n : throw new InvalidDataException($"particle file has an impossible count ({n}) at {At - 4}");
    }

    public static IReadOnlyList<ParticleDefinition> Read(ReadOnlySpan<byte> data)
    {
        var end = data[..Math.Min(data.Length, 256)].IndexOf((byte)0);
        var header = end < 0 ? "" : Encoding.ASCII.GetString(data[..end]);
        var words = header.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words is not ["<!--", "dmx", "encoding", var encoding, var number, "format", ..]) throw new InvalidDataException("not a particle file");
        if (encoding != "binary" || !int.TryParse(number, out var version) || version is < 2 or > 5) throw new InvalidDataException($"particle file in the encoding '{encoding} {number}', which can't be read yet");
        var elements = Elements(data[(end + 1)..], version);
        return [.. elements.Where(e => e.Type == "DmeParticleSystemDefinition").Select(e => Definition(e, elements))];
    }

    static List<Element> Elements(ReadOnlySpan<byte> data, int version)
    {
        var c = new Cursor(data);
        var names = new string[version >= 4 ? c.Count(1) : c.Short()];
        for (var i = 0; i < names.Length; i++) names[i] = c.Text();
        string Name(ref Cursor c) => (version >= 5 ? c.Int() : c.Short()) is var i && (uint)i < (uint)names.Length ? names[i] : throw new InvalidDataException($"particle file has no name {i}");
        string Text(ref Cursor c) => version >= 4 ? Name(ref c) : c.Text();

        var count = c.Count(19);
        if (count > MostElements) throw new InvalidDataException($"particle file with {count} elements");
        var elements = new List<Element>(count);
        for (var i = 0; i < count; i++)
        {
            var type = Name(ref c);
            elements.Add(new(type, Text(ref c)));
            c.Take(16); // GUID
        }
        foreach (var e in elements)
            for (var n = c.Count(3); n > 0; n--)
            {
                var name = ParticlePart.Key(Name(ref c));
                int type = c.Byte();
                if (type is < 1 or > 28) throw new InvalidDataException($"particle file has a value of unknown type {type}");
                if (type <= 14) { e.Values[name] = Value(ref c, type, false); continue; }
                var items = new object[c.Count(1)];
                for (var i = 0; i < items.Length; i++) items[i] = Value(ref c, type - 14, true);
                e.Values[name] = items;
            }
        return elements;

        object Value(ref Cursor c, int type, bool inArray)
        {
            switch (type)
            {
                case 1:
                    var link = c.Int();
                    if (link == -2) c.Text(); // an element of another file, by GUID
                    return new Link(link);
                case 2: return c.Int();
                case 3: return c.Float();
                case 4: return c.Byte() != 0;
                case 5: return inArray ? c.Text() : Text(ref c);
                case 6: return c.Take(c.Count(1)).ToArray();
                case 7: return c.Take(version < 3 ? 16 : 4).ToArray(); // a GUID, later a time
                case 8: return (uint)c.Int();
                case 9: return new Vector4(c.Float(), c.Float(), 0, 0);
                case 10 or 12: return new Vector4(c.Float(), c.Float(), c.Float(), 0);
                case 11 or 13: return new Vector4(c.Float(), c.Float(), c.Float(), c.Float());
                default: return c.Take(64).ToArray();
            }
        }
    }

    static ParticleDefinition Definition(Element e, List<Element> elements)
    {
        Element? At(object? link) => link is Link { Element: var i } && (uint)i < (uint)elements.Count ? elements[i] : null;
        IEnumerable<Element> List(string name) => (e.Values.GetValueOrDefault(name) as object[] ?? []).Select(At).OfType<Element>();
        ParticlePart[] Parts(string name) => [.. List(name).Select(p => new ParticlePart(p.Values.GetValueOrDefault("functionname") as string ?? p.Name, p.Values))];
        return new(e.Name, new("", e.Values), Parts("renderers"), Parts("emitters"), Parts("initializers"), Parts("operators"), Parts("forces"), Parts("constraints"),
            [.. List("children").Select(c => (Child: At(c.Values.GetValueOrDefault("child")), Delay: c.Values.GetValueOrDefault("delay") is float d && float.IsFinite(d) ? d : 0)).Where(c => c.Child is not null).Select(c => (c.Child!.Name, c.Delay))]);
    }
}
