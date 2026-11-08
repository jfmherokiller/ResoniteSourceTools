using System.Text;

namespace SourceFormats.Fgd;

/// <summary>Parses one FGD file's text (no include resolution; see <see cref="FgdSchema"/>). Grammar: VDC "FGD", SDK 2013 fgdlib/gamedata.cpp.</summary>
public sealed class FgdParser
{
    enum T { Word, Str, Punct, End }
    readonly record struct Tok(T Kind, string Text, int Line);

    readonly List<Tok> toks;
    readonly string file;
    int pos;

    public List<FgdClass> Classes { get; } = [];
    /// <summary><c>@include</c> targets in file order, as written.</summary>
    public List<string> Includes { get; } = [];
    /// <summary>Interleaved order of includes and classes, so the loader can apply them in sequence.</summary>
    public List<object> Items { get; } = [];
    public (int Min, int Max)? MapSize { get; private set; }
    public List<FgdDiagnostic> Diagnostics { get; } = [];

    FgdParser(string text, string file)
    {
        this.file = file;
        toks = Tokenize(text);
    }

    public static FgdParser Parse(string text, string file = "<memory>")
    {
        var p = new FgdParser(text, file);
        p.Run();
        return p;
    }

    static List<Tok> Tokenize(string s)
    {
        var list = new List<Tok>();
        int i = 0, line = 1;
        while (i < s.Length)
        {
            char c = s[i];
            if (c == '\n') { line++; i++; continue; }
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c == '/' && i + 1 < s.Length && s[i + 1] == '/')
            {
                while (i < s.Length && s[i] != '\n') i++;
                continue;
            }
            if (c == '"')
            {
                int start = ++i, l = line;
                while (i < s.Length && s[i] != '"') { if (s[i] == '\n') line++; i++; }
                list.Add(new Tok(T.Str, s[start..Math.Min(i, s.Length)], l));
                i++;
                continue;
            }
            if ("@()[]:=,+".IndexOf(c) >= 0) { list.Add(new Tok(T.Punct, c.ToString(), line)); i++; continue; }
            int w = i;
            while (i < s.Length && !char.IsWhiteSpace(s[i]) && "@()[]:=,+\"".IndexOf(s[i]) < 0 &&
                   !(s[i] == '/' && i + 1 < s.Length && s[i + 1] == '/')) i++;
            list.Add(new Tok(T.Word, s[w..i], line));
        }
        list.Add(new Tok(T.End, "", line));
        return list;
    }

    Tok Peek(int o = 0) => toks[Math.Min(pos + o, toks.Count - 1)];
    Tok Next() => toks[Math.Min(pos++, toks.Count - 1)];
    bool IsP(string p, int o = 0) => Peek(o) is { Kind: T.Punct } t && t.Text == p;
    bool Accept(string p) { if (!IsP(p)) return false; pos++; return true; }

    void Expect(string p)
    {
        if (!Accept(p)) throw new FormatException($"expected '{p}' but found '{Peek().Text}'");
    }

    string ExpectName()
    {
        var t = Next();
        if (t.Kind is T.Word or T.Str) return t.Text;
        throw new FormatException($"expected a name but found '{t.Text}'");
    }

    /// <summary>A string, possibly concatenated with <c>+</c> across lines.</summary>
    string ReadString()
    {
        var sb = new StringBuilder(Next().Text);
        // HL2's halflife2.fgd has a dangling "+" before the next member; drop it.
        while (Accept("+")) if (Peek().Kind == T.Str) sb.Append(Next().Text);
        return sb.ToString();
    }

    void Run()
    {
        while (Peek().Kind != T.End)
        {
            if (!IsP("@"))
            {
                Diagnostics.Add(new(file, Peek().Line, $"unexpected '{Peek().Text}' at top level"));
                SkipToNextDirective();
                continue;
            }
            int line = Peek().Line;
            try { ParseDirective(); }
            catch (FormatException e)
            {
                Diagnostics.Add(new(file, line, e.Message));
                SkipToNextDirective();
            }
        }
    }

    void SkipToNextDirective()
    {
        pos++;
        while (Peek().Kind != T.End && !IsP("@")) pos++;
    }

    void ParseDirective()
    {
        Expect("@");
        var type = ExpectName();
        switch (type.ToLowerInvariant())
        {
            case "include":
                var inc = Next().Text;
                Includes.Add(inc);
                Items.Add(inc);
                return;
            case "mapsize":
                var args = ReadHelperArgs();
                if (args.Count == 2 && int.TryParse(args[0], out var a) && int.TryParse(args[1], out var b)) MapSize = (a, b);
                return;
        }
        if (!type.EndsWith("Class", StringComparison.OrdinalIgnoreCase))
        {
            // @MaterialExclusion, @AutoVisGroup, ...: skip their bracket blocks.
            while (Peek().Kind != T.End && !IsP("[") && !IsP("@")) pos++;
            if (IsP("[")) SkipBlock();
            return;
        }
        Classes.Add(ParseClass(type));
        Items.Add(Classes[^1]);
    }

    void SkipBlock()
    {
        int depth = 0;
        do
        {
            if (IsP("[")) depth++;
            else if (IsP("]")) depth--;
            pos++;
        } while (depth > 0 && Peek().Kind != T.End);
    }

    FgdClass ParseClass(string classType)
    {
        int line = Peek().Line;
        var helpers = new List<FgdHelper>();
        var bases = new List<string>();
        while (!IsP("="))
        {
            var t = Next();
            if (t.Kind != T.Word) throw new FormatException($"expected a helper or '=' but found '{t.Text}'");
            var args = IsP("(") ? ReadHelperArgs() : [];
            if (t.Text.Equals("base", StringComparison.OrdinalIgnoreCase)) bases.AddRange(args);
            else helpers.Add(new FgdHelper(t.Text, args));
        }
        Expect("=");
        var name = ExpectName();
        string? desc = null;
        if (Accept(":")) desc = ReadString();
        var kvs = new List<FgdKeyValue>();
        var inputs = new List<FgdIo>();
        var outputs = new List<FgdIo>();
        if (Accept("["))
        {
            while (!Accept("]"))
            {
                if (Peek().Kind == T.End) throw new FormatException($"unterminated class body for {name}");
                ParseMember(kvs, inputs, outputs);
            }
        }
        return new FgdClass(FgdClass.KindOf(classType), classType, name, desc, bases, helpers, kvs, inputs, outputs, file, line);
    }

    /// <summary>Reads <c>( a b, c, "d" )</c> into ["a b", "c", "d"].</summary>
    List<string> ReadHelperArgs()
    {
        Expect("(");
        var args = new List<string>();
        var cur = new List<string>();
        while (!Accept(")"))
        {
            var t = Next();
            if (t.Kind == T.End) throw new FormatException("unterminated helper arguments");
            if (t.Kind == T.Punct && t.Text == ",") { args.Add(string.Join(' ', cur)); cur.Clear(); }
            else cur.Add(t.Text);
        }
        if (cur.Count > 0 || args.Count > 0) args.Add(string.Join(' ', cur));
        return args;
    }

    void ParseMember(List<FgdKeyValue> kvs, List<FgdIo> inputs, List<FgdIo> outputs)
    {
        var name = ExpectName();
        bool isIo = Peek().Kind == T.Word && (name.Equals("input", StringComparison.OrdinalIgnoreCase) ||
                                              name.Equals("output", StringComparison.OrdinalIgnoreCase));
        if (isIo)
        {
            var ioName = ExpectName();
            Expect("(");
            var ptype = ExpectName().ToLowerInvariant();
            Expect(")");
            string? d = Accept(":") ? ReadString() : null;
            (name.Equals("input", StringComparison.OrdinalIgnoreCase) ? inputs : outputs).Add(new FgdIo(ioName, ptype, d));
            return;
        }

        Expect("(");
        var type = ExpectName().ToLowerInvariant();
        Expect(")");
        bool ro = false, report = false;
        while (Peek().Kind == T.Word && Peek().Text.ToLowerInvariant() is "readonly" or "report")
        {
            if (Next().Text.Equals("readonly", StringComparison.OrdinalIgnoreCase)) ro = true;
            else report = true;
        }
        // name(type) : "display" : default : "description"; any field may be empty.
        var fields = new List<string?>();
        while (Accept(":"))
        {
            if (IsP(":") || IsP("=") || IsP("]")) { fields.Add(null); continue; }
            var t = Peek();
            if (t.Kind == T.Str) fields.Add(ReadString());
            else if (t.Kind == T.Word && !LooksLikeNextMember()) fields.Add(Next().Text);
            else fields.Add(null);
        }
        var choices = new List<FgdChoice>();
        if (Accept("="))
        {
            Expect("[");
            while (!Accept("]"))
            {
                var t = Next();
                if (t.Kind is not (T.Word or T.Str)) throw new FormatException($"bad choice '{t.Text}' in {name}");
                var display = "";
                bool? on = null;
                if (Accept(":")) display = ReadString();
                if (Accept(":")) on = Next().Text.Trim() is "1";
                choices.Add(new FgdChoice(t.Text, display, on));
            }
        }
        string? F(int i) => i < fields.Count ? fields[i] : null;
        kvs.Add(new FgdKeyValue(name, type, F(0), F(1), F(2), ro, report, choices));
    }

    // A bare word after ':' that is really the next member's name (e.g. "key(type) :" then "next(type)").
    bool LooksLikeNextMember() => IsP("(", 1) || (Peek(1).Kind == T.Word && IsP("(", 2) &&
        (Peek().Text.Equals("input", StringComparison.OrdinalIgnoreCase) || Peek().Text.Equals("output", StringComparison.OrdinalIgnoreCase)));
}
