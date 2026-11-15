using System.Text;
using SourceFormats;
using SourceFs;

namespace SourceEntities;

/// <summary>The parsed entity lump (lump 0) of one map.</summary>
public sealed class EntityLump
{
    public EntityLump(IReadOnlyList<Entity> entities, IReadOnlyList<string> warnings, bool latin1)
    {
        Entities = entities;
        Warnings = warnings;
        Latin1 = latin1;
    }

    public IReadOnlyList<Entity> Entities { get; }
    /// <summary>Recoverable oddities the engine also tolerates (missing closing brace, malformed connections, overlong tokens).
    /// Junk where an entity's '{' belongs throws, as the engine's Error() does.</summary>
    public IReadOnlyList<string> Warnings { get; }
    /// <summary>True when the text wasn't valid UTF-8 and was decoded byte-for-byte as Latin-1.</summary>
    public bool Latin1 { get; }
    /// <summary>Header of the BSP it came from; null when parsed from text.</summary>
    public BspInfo? Bsp { get; init; }

    public IEnumerable<EntityConnection> Connections => Entities.SelectMany(e => e.Outputs);

    /// <summary>Lump file that replaced the BSP's lump 0 (see <see cref="Load"/>); null when the BSP's own lump was used.</summary>
    public BspLumpFile? LumpFile { get; init; }

    /// <summary>Reads and parses lump 0 from a whole-BSP stream (loose file or VPK entry); lump_t layout per <see cref="BspProbe"/>, LZMA undone.</summary>
    public static EntityLump Read(Stream bsp, string name = "bsp")
    {
        bsp = Seekable(bsp);
        var info = BspProbe.Read(bsp);
        var parsed = Parse(BspLumps.Read(bsp, info, 0, name), name);
        return new EntityLump(parsed.Entities, parsed.Warnings, parsed.Latin1) { Bsp = info };
    }

    /// <summary>
    /// Opens <paramref name="mapPath"/> through the mounted filesystem the way the engine loads a map: the BSP's lump 0, unless a
    /// lump file (maps/&lt;map&gt;_&lt;tag&gt;_N.lmp, e.g. L4D2's update/maps) replaces it. Null when the map isn't mounted.
    /// </summary>
    public static EntityLump? Load(MountedFileSystem fs, string mapPath, string lumpFileTag = "l")
    {
        using var s = fs.Open(mapPath);
        if (s is null) return null;
        if (BspLumps.ReadLumpFile(fs, mapPath, 0, lumpFileTag) is not var (file, data)) return Read(s, mapPath);
        // The BSP's own lump 0 is never read then, so only its header matters.
        var info = BspProbe.Read(Seekable(s));
        var parsed = Parse(data, file.Path);
        var warnings = parsed.Warnings.ToList();
        if (file.Length != data.Length) warnings.Insert(0, $"{file.Path}: header says {file.Length} bytes, file holds {data.Length}");
        return new EntityLump(parsed.Entities, warnings, parsed.Latin1) { Bsp = info, LumpFile = file };
    }

    static Stream Seekable(Stream s)
    {
        if (s.CanSeek) { s.Position = 0; return s; }
        var ms = new MemoryStream();
        s.CopyTo(ms);
        ms.Position = 0;
        return ms;
    }

    /// <summary>Parses raw lump bytes; text stops at the first NUL like the engine's C string.</summary>
    public static EntityLump Parse(ReadOnlySpan<byte> data, string name = "entities")
    {
        var nul = data.IndexOf((byte)0);
        if (nul >= 0) data = data[..nul];
        string text;
        var latin1 = false;
        try { text = new UTF8Encoding(false, true).GetString(data); }
        catch (DecoderFallbackException) { text = Encoding.Latin1.GetString(data); latin1 = true; }
        var lump = Parse(text, name);
        return new EntityLump(lump.Entities, lump.Warnings, latin1);
    }

    /// <summary>Parses entity lump text with the engine's tokenizer rules (mapentities_shared.cpp MapEntity_ParseToken).</summary>
    public static EntityLump Parse(string text, string name = "entities")
    {
        var tokens = new Tokenizer(text);
        var entities = new List<Entity>();
        var warnings = new List<string>();
        while (tokens.Next() is { } open)
        {
            if (open.Text != "{" || open.Quoted)
                throw new InvalidDataException($"{name}: line {open.Line}: expected '{{', found '{Clip(open.Text)}'");
            var kvs = new List<KeyValuePair<string, string>>();
            // CEntityMapData::GetNextKey only warns at EOF or a '}' value, and the entity still spawns with the keys read so far.
            var eof = false;
            while (true)
            {
                var key = tokens.Next();
                if (key is null) { warnings.Add($"{name}: line {open.Line}: EOF without closing brace"); eof = true; break; }
                if (key is { Text: "}", Quoted: false }) break;
                var value = tokens.Next();
                if (value is null) { warnings.Add($"{name}: line {key.Value.Line}: EOF without closing brace"); eof = true; break; }
                if (value is { Text: "}", Quoted: false })
                {
                    warnings.Add($"{name}: line {value.Value.Line}: closing brace without data (key '{Clip(key.Value.Text)}')");
                    break;
                }
                if (value.Value.Text.Length >= MapKeyMaxLength)
                    warnings.Add($"{name}: line {value.Value.Line}: value of '{key.Value.Text}' is {value.Value.Text.Length} chars; the engine keeps {MapKeyMaxLength - 1}");
                // GetNextKey trims trailing spaces from key names.
                kvs.Add(new(key.Value.Text.TrimEnd(' '), value.Value.Text));
            }
            var entity = new Entity(entities.Count, kvs);
            foreach (var (k, v) in entity.KeyValues)
            {
                if (EntityConnection.TryParse(entity, k, v, out var c, out var problem)) entity.AddOutput(c!);
                if (problem is not null) warnings.Add($"{name}: {entity}: {problem}");
            }
            if (entity.Get("classname") is null) warnings.Add($"{name}: line {open.Line}: entity without classname");
            entities.Add(entity);
            if (eof) break;
        }
        return new EntityLump(entities, warnings, false);
    }

    /// <summary>mapentities_shared.h MAPKEY_MAXLENGTH (token buffer, NUL included).</summary>
    public const int MapKeyMaxLength = 2048;

    static string Clip(string s) => s.Length > 40 ? s[..40] + "..." : s;

    readonly record struct Token(string Text, bool Quoted, int Line);

    /// <summary>Whitespace is every char &lt;= ' ', "//" comments run to end of line, quoted strings have no escapes, and "{}()'" are single-char tokens.</summary>
    struct Tokenizer(string text)
    {
        int pos;
        int line = 1;

        public Token? Next()
        {
            while (true)
            {
                while (pos < text.Length && text[pos] <= ' ') { if (text[pos] == '\n') line++; pos++; }
                if (pos >= text.Length) return null;
                if (text[pos] == '/' && pos + 1 < text.Length && text[pos + 1] == '/')
                {
                    while (pos < text.Length && text[pos] != '\n') pos++;
                    continue;
                }
                break;
            }
            var startLine = line;
            var c = text[pos];
            if (c == '"')
            {
                var end = text.IndexOf('"', pos + 1);
                if (end < 0) end = text.Length;
                var s = text.Substring(pos + 1, end - pos - 1);
                foreach (var ch in s) if (ch == '\n') line++;
                pos = Math.Min(end + 1, text.Length);
                return new Token(s, true, startLine);
            }
            if (IsBrace(c)) { pos++; return new Token(c.ToString(), false, startLine); }
            var start = pos;
            while (pos < text.Length && text[pos] > ' ' && !IsBrace(text[pos])) pos++;
            return new Token(text[start..pos], false, startLine);
        }

        static bool IsBrace(char c) => c is '{' or '}' or '(' or ')' or '\'';
    }
}
