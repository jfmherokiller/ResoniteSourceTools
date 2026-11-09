using System.Text;

namespace SourceFormats.Materials;

/// <summary>One KeyValues1 entry: a string value or a block of children (duplicates and order kept).</summary>
public sealed class KvNode(string key, string? value = null)
{
    public string Key { get; set; } = key;
    public string? Value { get; set; } = value;
    public List<KvNode> Children { get; } = [];
    public bool IsBlock => Value is null;

    public KvNode? Find(string key) => Children.FirstOrDefault(c => string.Equals(c.Key, key, StringComparison.OrdinalIgnoreCase));

    public KvNode Clone()
    {
        var n = new KvNode(Key, Value);
        foreach (var c in Children) n.Children.Add(c.Clone());
        return n;
    }

    public override string ToString() => IsBlock ? $"\"{Key}\" {{ {Children.Count} }}" : $"\"{Key}\" \"{Value}\"";
}

/// <summary>
/// Lenient KeyValues1 text reader that tokenizes like the engine's KeyValues::ReadToken (tier1/KeyValues.cpp):
/// only `//` starts a comment (so `/* ... */` becomes plain tokens, which ValveKeyValue rejects), no escape sequences
/// (VMT paths keep their backslashes), and `[$COND]` after a value or block keeps or drops it.
/// </summary>
public static class KeyValuesText
{
    /// <summary>Symbols that are true for a Windows PC client, as in KeyValues::EvaluateConditional.</summary>
    public static readonly IReadOnlySet<string> PcSymbols = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "$WIN32", "$WINDOWS" };

    /// <summary>Parses every top-level entry; a truncated file closes its open blocks instead of failing.</summary>
    public static List<KvNode> Parse(string text, IReadOnlySet<string>? symbols = null, List<string>? warnings = null)
    {
        var t = new Tokenizer(text);
        var root = new KvNode("");
        ReadBlock(t, root, symbols ?? PcSymbols, warnings, topLevel: true);
        return root.Children;
    }

    static void ReadBlock(Tokenizer t, KvNode parent, IReadOnlySet<string> symbols, List<string>? warnings, bool topLevel)
    {
        while (t.Next() is { } tok)
        {
            if (tok.Kind == TokenKind.Close)
            {
                if (topLevel) { warnings?.Add($"line {tok.Line}: stray '}}'"); continue; }
                return;
            }
            if (tok.Kind is TokenKind.Conditional) { warnings?.Add($"line {tok.Line}: conditional without a key"); continue; }
            if (tok.Kind == TokenKind.Open) { warnings?.Add($"line {tok.Line}: block without a key"); SkipBlock(t); continue; }
            // #include / #base: VMTs don't use them; skip the file name.
            if (!tok.Quoted && tok.Text.StartsWith('#')) { t.Next(); continue; }

            var key = tok.Text;
            var next = t.Next();
            if (next is null) { warnings?.Add($"line {tok.Line}: '{key}' has no value"); return; }
            if (next.Value.Kind == TokenKind.Conditional && t.PeekKind() == TokenKind.Open)
            {
                // "key" [$COND] { ... }
                var keep = Evaluate(next.Value.Text, symbols);
                t.Next();
                var block = new KvNode(key);
                ReadBlock(t, block, symbols, warnings, topLevel: false);
                if (keep) parent.Children.Add(block);
                continue;
            }
            switch (next.Value.Kind)
            {
                case TokenKind.Open:
                {
                    var block = new KvNode(key);
                    ReadBlock(t, block, symbols, warnings, topLevel: false);
                    if (t.PeekKind() == TokenKind.Conditional && !Evaluate(t.Next()!.Value.Text, symbols)) continue;
                    parent.Children.Add(block);
                    break;
                }
                case TokenKind.Close:
                    warnings?.Add($"line {tok.Line}: '{key}' has no value");
                    if (topLevel) continue;
                    return;
                default:
                    if (t.PeekKind() == TokenKind.Conditional && !Evaluate(t.Next()!.Value.Text, symbols)) continue;
                    parent.Children.Add(new KvNode(key, next.Value.Text));
                    break;
            }
        }
        if (!topLevel) warnings?.Add("end of file inside a block");
    }

    static void SkipBlock(Tokenizer t)
    {
        var depth = 1;
        while (depth > 0 && t.Next() is { } tok)
            depth += tok.Kind switch { TokenKind.Open => 1, TokenKind.Close => -1, _ => 0 };
    }

    /// <summary>`$X360`, `!$X360`, joined with `||` or `&&` (left to right, no precedence).</summary>
    public static bool Evaluate(string condition, IReadOnlySet<string> symbols)
    {
        bool? result = null; var op = "||";
        foreach (var part in System.Text.RegularExpressions.Regex.Split(condition, @"(\|\||&&)"))
        {
            var p = part.Trim();
            if (p is "||" or "&&") { op = p; continue; }
            if (p.Length == 0) continue;
            var neg = p.StartsWith('!');
            var v = symbols.Contains(neg ? p[1..] : p) != neg;
            result = result is null ? v : op == "&&" ? result.Value && v : result.Value || v;
        }
        return result ?? true;
    }

    enum TokenKind { String, Open, Close, Conditional }

    readonly record struct Token(TokenKind Kind, string Text, bool Quoted, int Line);

    sealed class Tokenizer(string s)
    {
        int pos, line = 1;
        Token? peeked;

        public TokenKind? PeekKind() => (peeked ??= Read())?.Kind;

        public Token? Next()
        {
            if (peeked is { } p) { peeked = null; return p; }
            return Read();
        }

        Token? Read()
        {
            while (true)
            {
                while (pos < s.Length && char.IsWhiteSpace(s[pos])) { if (s[pos] == '\n') line++; pos++; }
                if (pos >= s.Length) return null;
                if (s[pos] == '/' && pos + 1 < s.Length && s[pos + 1] == '/')
                {
                    while (pos < s.Length && s[pos] != '\n') pos++;
                    continue;
                }
                break;
            }
            var c = s[pos];
            if (c == '{') { pos++; return new(TokenKind.Open, "{", false, line); }
            if (c == '}') { pos++; return new(TokenKind.Close, "}", false, line); }
            if (c == '"')
            {
                var start = ++pos;
                while (pos < s.Length && s[pos] != '"') { if (s[pos] == '\n') line++; pos++; }
                var text = s[start..pos];
                if (pos < s.Length) pos++;
                return new(TokenKind.String, text, true, line);
            }
            // [$COND] / [!$COND]; anything else in brackets (an unquoted "[1 1 1]") is a value.
            if (c == '[' && s.IndexOf(']', pos) is var end and > 0 && s.AsSpan(pos + 1, end - pos - 1).TrimStart().TrimStart('!').StartsWith("$"))
            {
                var text = s[(pos + 1)..end];
                pos = end + 1;
                return new(TokenKind.Conditional, text, false, line);
            }
            var sb = new StringBuilder();
            if (c == '[')
            {
                while (pos < s.Length && s[pos] != ']' && s[pos] != '\n') sb.Append(s[pos++]);
                if (pos < s.Length && s[pos] == ']') sb.Append(s[pos++]);
                return new(TokenKind.String, sb.ToString(), false, line);
            }
            while (pos < s.Length && !char.IsWhiteSpace(s[pos]) && s[pos] is not ('"' or '{' or '}')) sb.Append(s[pos++]);
            return new(TokenKind.String, sb.ToString(), false, line);
        }
    }
}
