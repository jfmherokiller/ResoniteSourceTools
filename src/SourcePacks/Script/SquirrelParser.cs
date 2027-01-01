using System.Globalization;
using System.Text;

namespace SourcePacks.Script;

/// <summary>Something a script did wrong, or that it asked for and isn't there.</summary>
public sealed class ScriptException(string message, int line = 0) : Exception(line > 0 ? $"{message} (line {line})" : message)
{
    public string Plain { get; } = message;
    public int Line { get; } = line;
    /// <summary>What was thrown by the script itself.</summary>
    public object? Thrown { get; init; }
}

/// <summary>
/// Squirrel 2 as Source's VScript uses it (with the @(x) functions, # comments and "key": value tables of Squirrel 3): text to a tree. Written from the language's reference manual.
/// Generators and threads aren't there.
/// </summary>
sealed class SquirrelParser
{
    enum T { End, Name, Int, Float, String, Op }
    readonly record struct Token(T Type, string Text, object? Value, int Line, bool NewLine);

    static readonly string[] Operators = [">>>", "<=>", "...", "<-", "==", "!=", "<=", ">=", "&&", "||", "++", "--", "+=", "-=", "*=", "/=", "%=", "<<", ">>", "::", "</", "/>"];
    static readonly HashSet<string> Words = new(StringComparer.Ordinal)
    {
        "base", "break", "case", "catch", "class", "clone", "continue", "const", "default", "delete", "else", "enum", "extends", "for", "foreach", "function", "if", "in", "local", "null", "resume",
        "return", "switch", "this", "throw", "try", "typeof", "while", "yield", "constructor", "instanceof", "true", "false", "static", "do", "vargc", "vargv", "__LINE__", "__FILE__",
    };

    readonly string file;
    readonly List<Token> tokens = [];
    int at;

    SquirrelParser(string text, string file) { this.file = file; Lex(text); }

    public static FunctionNode Parse(string text, string file)
    {
        var p = new SquirrelParser(text, file);
        var body = new List<Node>();
        while (p.Now.Type != T.End) body.Add(p.Statement());
        return new(file, [], [], false, new Block([.. body], false) { Line = 1 }) { Line = 1, File = file };
    }

    // ---- words ----

    void Lex(string s)
    {
        var (i, line, fresh) = (0, 1, true);
        void Add(T type, string text, object? value = null) { tokens.Add(new(type, text, value, line, fresh)); fresh = false; }
        while (i < s.Length)
        {
            var c = s[i];
            if (c == '\n') { line++; i++; fresh = true; continue; }
            if (char.IsWhiteSpace(c) || c is '\uFEFF' or '\0') { i++; continue; }
            if (c == '#' || c == '/' && i + 1 < s.Length && s[i + 1] == '/') { while (i < s.Length && s[i] != '\n') i++; continue; }
            if (c == '/' && i + 1 < s.Length && s[i + 1] == '*')
            {
                for (i += 2; i < s.Length && !(s[i] == '*' && i + 1 < s.Length && s[i + 1] == '/'); i++) if (s[i] == '\n') { line++; fresh = true; }
                i += 2;
                continue;
            }
            if (c == '@' && i + 1 < s.Length && s[i + 1] == '"')
            {
                var raw = new StringBuilder();
                var from = line;
                for (i += 2; ; i++)
                {
                    if (i >= s.Length) throw new ScriptException("string without an end", from);
                    if (s[i] == '"') { if (i + 1 < s.Length && s[i + 1] == '"') i++; else break; }
                    if (s[i] == '\n') line++;
                    raw.Append(s[i]);
                }
                i++;
                Add(T.String, "", raw.ToString());
                continue;
            }
            if (c is '"' or '\'')
            {
                var text = new StringBuilder();
                for (i++; ; i++)
                {
                    if (i >= s.Length || s[i] == '\n') throw new ScriptException("string without an end", line);
                    if (s[i] == c) break;
                    if (s[i] != '\\') { text.Append(s[i]); continue; }
                    if (++i >= s.Length) continue;
                    if (s[i] == 'x')
                    {
                        var n = 0;
                        var digits = 0;
                        while (digits < 4 && i + 1 < s.Length && char.IsAsciiHexDigit(s[i + 1])) { n = n * 16 + System.Convert.ToInt32(s[++i].ToString(), 16); digits++; }
                        text.Append((char)n);
                    }
                    else text.Append(s[i] switch { 'n' => '\n', 't' => '\t', 'r' => '\r', 'a' => '\a', 'b' => '\b', 'f' => '\f', 'v' => '\v', '0' => '\0', var other => other });
                }
                i++;
                if (c == '"') Add(T.String, "", text.ToString()); else Add(T.Int, "", text.Length > 0 ? text[0] : 0);
                continue;
            }
            if (char.IsAsciiDigit(c) || c == '.' && i + 1 < s.Length && char.IsAsciiDigit(s[i + 1]))
            {
                var from = i;
                if (c == '0' && i + 1 < s.Length && s[i + 1] is 'x' or 'X')
                {
                    i += 2;
                    while (i < s.Length && char.IsAsciiHexDigit(s[i])) i++;
                    Add(T.Int, "", unchecked((int)ulong.Parse(s.AsSpan(from + 2, i - from - 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture)));
                    continue;
                }
                var whole = true;
                while (i < s.Length && (char.IsAsciiDigit(s[i]) || s[i] == '.' || s[i] is 'e' or 'E' || s[i] is '+' or '-' && s[i - 1] is 'e' or 'E' && !whole || s[i] is '+' or '-' && s[i - 1] is 'e' or 'E'))
                {
                    if (!char.IsAsciiDigit(s[i])) whole = false;
                    i++;
                }
                var number = s.AsSpan(from, i - from);
                if (whole) Add(T.Int, "", unchecked((int)(long.TryParse(number, out var n) ? n : 0)));
                else Add(T.Float, "", float.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f : throw new ScriptException($"'{number}' isn't a number", line));
                continue;
            }
            if (char.IsLetter(c) || c == '_')
            {
                var from = i;
                while (i < s.Length && (char.IsLetterOrDigit(s[i]) || s[i] == '_')) i++;
                Add(T.Name, s[from..i]);
                continue;
            }
            var op = Array.Find(Operators, o => string.CompareOrdinal(s, i, o, 0, o.Length) == 0) ?? c.ToString();
            i += op.Length;
            Add(T.Op, op);
        }
        tokens.Add(new(T.End, "the end", null, line, true));
    }

    Token Now => tokens[at];
    Token Next() => tokens[at++];
    bool Is(string text) => Now.Type is T.Op or T.Name && Now.Text == text;
    bool Take(string text) { if (!Is(text)) return false; at++; return true; }
    void Need(string text) { if (!Take(text)) throw Wrong($"'{text}'"); }
    ScriptException Wrong(string expected) => new($"{file}: expected {expected} instead of '{(Now.Type is T.String or T.Int or T.Float ? Now.Value : Now.Text)}'", Now.Line);
    string Name() => Now.Type == T.Name && (!Words.Contains(Now.Text) || Now.Text is "constructor") ? Next().Text : throw Wrong("a name");
    bool AtEnd => Now.Type == T.End || Is(";") || Is("}") || Now.NewLine;

    // ---- statements ----

    Node Body()
    {
        // One statement is a block of its own.
        var line = Now.Line;
        return Is("{") ? Braces() : new Block([Statement()], true) { Line = line };
    }

    Block Braces()
    {
        var line = Now.Line;
        Need("{");
        var all = new List<Node>();
        while (!Take("}")) { if (Now.Type == T.End) throw Wrong("'}'"); all.Add(Statement()); }
        return new([.. all], true) { Line = line };
    }

    Node Statement()
    {
        Squirrel.Room(Now.Line);
        if (Take(";") || Now.Type == T.End) return new Block([], false) { Line = Now.Line };
        var line = Now.Line;
        if (Is("{")) return Braces();
        if (Now.Type != T.Name) return Plain();
        switch (Now.Text)
        {
            case "if":
                at++;
                Need("("); var test = Commas(); Need(")");
                var yes = Body();
                Take(";");
                return new If(test, yes, Take("else") ? Body() : null) { Line = line };
            case "while":
                at++;
                Need("("); test = Commas(); Need(")");
                return new Loop(null, test, null, Body(), false) { Line = line };
            case "do":
                at++;
                var inner = Body();
                Need("while"); Need("("); test = Commas(); Need(")");
                return new Loop(null, test, null, inner, true) { Line = line };
            case "for":
                at++;
                Need("(");
                var first = Is(";") ? null : Is("local") ? Local() : Commas();
                Need(";");
                test = Is(";") ? null : Commas();
                Need(";");
                var step = Is(")") ? null : Commas();
                Need(")");
                return new Loop(first, test, step, Body(), false) { Line = line };
            case "foreach":
                at++;
                Need("(");
                var (key, value) = ((string?)null, Name());
                if (Take(",")) (key, value) = (value, Name());
                Need("in");
                var over = Expression();
                Need(")");
                return new ForEach(key, value, over, Body()) { Line = line };
            case "switch":
                at++;
                Need("("); test = Commas(); Need(")"); Need("{");
                var cases = new List<(Node?, Node[])>();
                while (!Take("}"))
                {
                    Node? on = null;
                    if (!Take("default")) { Need("case"); on = Expression(); }
                    Need(":");
                    var does = new List<Node>();
                    while (!Is("case") && !Is("default") && !Is("}")) { if (Now.Type == T.End) throw Wrong("'}'"); does.Add(Statement()); }
                    cases.Add((on, [.. does]));
                }
                return new Switch(test, [.. cases]) { Line = line };
            case "break": at++; return new Jump(Flow.Break, null) { Line = line };
            case "continue": at++; return new Jump(Flow.Continue, null) { Line = line };
            case "return": at++; return new Jump(Flow.Return, AtEnd ? null : Commas()) { Line = line };
            case "throw": at++; return new Throw(Commas()) { Line = line };
            case "local": return Local();
            case "const":
                at++;
                var name = Name();
                Need("=");
                return new Const(name, Expression()) { Line = line };
            case "enum":
                at++;
                name = Name();
                Need("{");
                var members = new List<(string, Node?)>();
                while (!Take("}")) { members.Add((Name(), Take("=") ? Expression() : null)); Take(","); }
                return new Enum(name, [.. members]) { Line = line };
            case "try":
                at++;
                var tries = Body();
                Need("catch"); Need("("); name = Name(); Need(")");
                return new Try(tries, name, Body()) { Line = line };
            case "function" when tokens[at + 1].Type == T.Name || tokens[at + 1].Text == "::":
                at++;
                // function A::B::c() {}
                Node? owner = Take("::") ? new Root { Line = line } : null;
                name = Name();
                while (Take("::")) { owner = owner is null ? new Variable(name) { Line = line } : new Member(owner, new Literal(name), false) { Line = line }; name = Name(); }
                return new Slot(owner, new Literal(name), Function(name)) { Line = line };
            case "class" when tokens[at + 1].Type == T.Name && tokens[at + 1].Text != "extends":
                at++;
                Node target = new Variable(Name()) { Line = line };
                while (Take(".") || Take("::")) target = new Member(target, new Literal(Name()), false) { Line = line };
                var made = Class(target is Variable v ? v.Name : "class");
                return target is Member m ? new Slot(m.Of, m.Key, made) { Line = line } : new Slot(null, new Literal(((Variable)target).Name), made) { Line = line };
            case "yield" or "resume": throw new ScriptException($"{file}: '{Now.Text}' isn't done", line);
        }
        return Plain();
    }

    Node Plain() => new Expr(Commas()) { Line = Now.Line };

    Node Local()
    {
        var line = Next().Line;
        if (Take("function")) { var name = Name(); return new Locals([(name, Function(name))]) { Line = line }; }
        var all = new List<(string, Node?)>();
        do { var name = Name(); all.Add((name, Take("=") ? Expression() : null)); } while (Take(","));
        return new Locals([.. all]) { Line = line };
    }

    FunctionNode Function(string name)
    {
        var line = Now.Line;
        Need("(");
        var names = new List<string>();
        var otherwise = new List<Node?>();
        var more = false;
        while (!Take(")"))
        {
            if (Take("...")) { more = true; Need(")"); break; }
            names.Add(Name());
            otherwise.Add(Take("=") ? Expression() : null);
            Take(",");
        }
        // Squirrel 2 names what it takes along from outside; here a function sees all of it.
        if (Take(":")) { Need("("); while (!Take(")")) { Name(); Take(","); } }
        return new(name, [.. names], [.. otherwise], more, Body()) { Line = line, File = file };
    }

    Node Class(string name)
    {
        var line = Now.Line;
        var above = Take("extends") ? Expression() : null;
        if (Take("</")) while (!Take("/>")) at++;
        Need("{");
        var members = new List<(Node, Node, bool)>();
        while (!Take("}"))
        {
            if (Take("</")) { while (!Take("/>")) at++; continue; }
            if (Take(";") || Take(",")) continue;
            var fixedOne = Take("static");
            members.Add(Entry(fixedOne));
        }
        return new ClassNode(name, above, [.. members]) { Line = line };
    }

    /// <summary>One member of a table or class.</summary>
    (Node Key, Node Value, bool Static) Entry(bool fixedOne = false)
    {
        var line = Now.Line;
        if (Take("function")) { var name = Name(); return (new Literal(name), Function(name), fixedOne); }
        if (Is("constructor") && tokens[at + 1].Text == "(") { at++; return (new Literal("constructor"), Function("constructor"), fixedOne); }
        Node key;
        if (Take("[")) { key = Expression(); Need("]"); }
        else if (Now.Type is T.String or T.Int or T.Float) { key = new Literal(Next().Value); if (Take(":")) return (key, Expression(), fixedOne); }
        else key = new Literal(Name());
        return (key, Take("=") ? Expression() : new Literal(null) { Line = line }, fixedOne);
    }

    // ---- expressions ----

    Node Commas()
    {
        var first = Expression();
        while (Is(",")) { at++; first = new Both(first, Expression()) { Line = first.Line }; }
        return first;
    }

    Node Expression()
    {
        var left = Or();
        var line = Now.Line;
        if (Now.Type != T.Op) return left;
        switch (Now.Text)
        {
            case "=": at++; return new Assign(left, null, Expression()) { Line = line };
            case "<-":
                at++;
                return left switch
                {
                    Member m => new Slot(m.Of, m.Key, Expression()) { Line = line },
                    Variable v => new Slot(null, new Literal(v.Name), Expression()) { Line = line },
                    _ => throw new ScriptException($"{file}: nothing can be added there", line),
                };
            case "+=" or "-=" or "*=" or "/=" or "%=": var op = Next().Text[..1]; return new Assign(left, op, Expression()) { Line = line };
            case "?":
                at++;
                var yes = Expression();
                Need(":");
                return new If(left, yes, Expression()) { Line = line };
        }
        return left;
    }

    static readonly string[][] Levels = [["|"], ["^"], ["&"], ["==", "!=", "<=>"], ["<", ">", "<=", ">=", "in", "instanceof"], ["<<", ">>", ">>>"], ["+", "-"], ["*", "/", "%"]];

    Node Or()
    {
        var left = And();
        while (Is("||")) { var line = Next().Line; left = new Logic(left, And(), false) { Line = line }; }
        return left;
    }

    Node And()
    {
        var left = Binary(0);
        while (Is("&&")) { var line = Next().Line; left = new Logic(left, Binary(0), true) { Line = line }; }
        return left;
    }

    Node Binary(int level)
    {
        if (level == Levels.Length) return Prefix();
        var left = Binary(level + 1);
        while (Now.Type != T.End && Array.Find(Levels[level], Is) is { } op) { var line = Next().Line; left = new Binary(op, left, Binary(level + 1)) { Line = line }; }
        return left;
    }

    Node Prefix()
    {
        var line = Now.Line;
        Squirrel.Room(line);
        foreach (var op in new[] { "-", "!", "~", "typeof", "clone" }) if (Take(op)) return new Unary(op, Prefix()) { Line = line };
        if (Take("++")) return new Step(Prefix(), 1, true) { Line = line };
        if (Take("--")) return new Step(Prefix(), -1, true) { Line = line };
        if (Take("delete")) return Prefix() is Member m ? new Delete(m.Of, m.Key) { Line = line } : throw new ScriptException($"{file}: that can't be deleted", line);
        return Postfix();
    }

    Node Postfix()
    {
        var e = Primary();
        while (true)
        {
            var line = Now.Line;
            if (Take(".")) e = new Member(e, new Literal(Now.Type == T.Name ? Next().Text : throw Wrong("a name")), false) { Line = line };
            else if (Is("[") && !Now.NewLine) { at++; e = new Member(e, Expression(), true) { Line = line }; Need("]"); }
            else if (Is("(") && !(Now.NewLine && e is Literal or FunctionNode or ClassNode))
            {
                at++;
                var with = new List<Node>();
                while (!Take(")")) { with.Add(Expression()); if (!Is(")")) Need(","); }
                e = new Call(e, [.. with]) { Line = line };
            }
            else if (!Now.NewLine && (Is("++") || Is("--"))) e = new Step(e, Next().Text == "++" ? 1 : -1, false) { Line = line };
            else return e;
        }
    }

    Node Primary()
    {
        var t = Now;
        var line = t.Line;
        if (t.Type is T.String or T.Int or T.Float) { at++; return new Literal(t.Value) { Line = line }; }
        if (t.Type == T.Name)
            switch (t.Text)
            {
                case "null": at++; return new Literal(null) { Line = line };
                case "true": at++; return new Literal(true) { Line = line };
                case "false": at++; return new Literal(false) { Line = line };
                case "this": at++; return new This { Line = line };
                case "base": at++; return new Base { Line = line };
                case "__LINE__": at++; return new Literal(line);
                case "__FILE__": at++; return new Literal(file);
                case "vargc": at++; return new Call(new Member(new Variable("vargv"), new Literal("len"), false), []) { Line = line };
                case "vargv": at++; return new Variable("vargv") { Line = line };
                case "function": at++; return Function("function");
                case "class": at++; return Class("class");
                default: return new Variable(Name()) { Line = line };
            }
        if (Take("::")) return new Member(new Root { Line = line }, new Literal(Name()), false) { Line = line };
        if (Take("(")) { var e = Commas(); Need(")"); return e; }
        if (Take("@"))
        {
            Need("(");
            var names = new List<string>();
            while (!Take(")")) { names.Add(Name()); Take(","); }
            return new FunctionNode("@", [.. names], new Node?[names.Count], false, new Jump(Flow.Return, Expression()) { Line = line }) { Line = line, File = file };
        }
        if (Take("["))
        {
            var all = new List<Node>();
            while (!Take("]")) { all.Add(Expression()); Take(","); }
            return new ArrayNode([.. all]) { Line = line };
        }
        if (Take("{"))
        {
            var all = new List<(Node, Node)>();
            while (!Take("}")) { var (key, value, _) = Entry(); all.Add((key, value)); if (!Take(",")) Take(";"); }
            return new TableNode([.. all]) { Line = line };
        }
        throw Wrong("a value");
    }
}
