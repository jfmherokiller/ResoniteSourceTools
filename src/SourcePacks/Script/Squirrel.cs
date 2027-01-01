using System.Globalization;
using System.Text;

namespace SourcePacks.Script;

enum Flow { Next, Break, Continue, Return }

/// <summary>A table of a script: what it says of a name, and another table to ask when it says nothing.</summary>
public class SqTable
{
    public Dictionary<object, object?> Slots { get; } = new(SqKey.Comparer);
    /// <summary>Order of adding, for foreach.</summary>
    public SqTable? Above { get; set; }
    public object? this[string name] { get => Slots.GetValueOrDefault(name); set => Slots[name] = value; }
    public bool Find(object key, out object? value)
    {
        for (var t = this; t is not null; t = t.Above) if (t.Slots.TryGetValue(key, out value)) return true;
        value = null;
        return false;
    }
}

/// <summary>1 and 1.0 are the same key, as they are equal.</summary>
sealed class SqKey : IEqualityComparer<object>
{
    public static readonly SqKey Comparer = new();
    public new bool Equals(object? a, object? b) => Squirrel.Same(a, b);
    public int GetHashCode(object o) => o switch { int i => i.GetHashCode(), float f when f == MathF.Floor(f) && MathF.Abs(f) < 1e9f => ((int)f).GetHashCode(), _ => o.GetHashCode() };
}

public sealed class SqArray(IEnumerable<object?> items) { public List<object?> Items { get; } = [.. items]; }

public sealed class SqClass(string name, SqClass? above)
{
    public string Name => name;
    public SqClass? Above => above;
    public Dictionary<object, object?> Members { get; } = new(SqKey.Comparer);
    public bool Find(object key, out object? value)
    {
        for (var c = this; c is not null; c = c.Above) if (c.Members.TryGetValue(key, out value)) return true;
        value = null;
        return false;
    }
}

public sealed class SqInstance(SqClass of)
{
    public SqClass Class => of;
    public Dictionary<object, object?> Fields { get; } = new(SqKey.Comparer);
    /// <summary>What it stands for outside of scripts, such as an entity.</summary>
    public object? Host { get; init; }
}

/// <param name="Run">this, arguments → result.</param>
public sealed record SqNative(string Name, Func<object?, object?[], object?> Run);

sealed record SqClosure(FunctionNode Code, Scope Outside, object? Bound, SqClass? Owner);

/// <summary>Names inside a block.</summary>
sealed class Scope(Scope? outside)
{
    readonly Dictionary<string, object?> names = new(StringComparer.Ordinal);
    public Scope? Outside => outside;
    public void Add(string name, object? value) => names[name] = value;
    public Scope? Having(string name) { for (var s = this; s is not null; s = s.Outside) if (s.names.ContainsKey(name)) return s; return null; }
    public object? this[string name] { get => names[name]; set => names[name] = value; }
}

sealed class Frame(Squirrel vm, object? self, SqClass? owner)
{
    public Squirrel Vm => vm;
    public object? This => self;
    public SqClass? Owner => owner;
    public object? Result;
}

/// <summary>
/// Runs scripts. They only reach what is put into <see cref="Root"/>: no files, no network. A call may take so many steps and go so deep, then it is stopped, since scripts come with maps from
/// anywhere.
/// </summary>
public sealed class Squirrel
{
    public const int MostSteps = 3_000_000, Deepest = 120;
    const int MostItems = 1_000_000;

    public SqTable Root { get; } = new();
    readonly Dictionary<string, object?> constants = new(StringComparer.Ordinal);
    int steps, depth;
    Random random = new(1);

    /// <summary>Asked for a function nobody has: what it should answer. Null = it's an error.</summary>
    public Func<object?, string, SqNative?>? Unknown { get; set; }
    public Action<string>? Print { get; set; }

    public Squirrel()
    {
        void Add(string name, Func<object?[], object?> run) => Root[name] = new SqNative(name, (_, a) => run(a));
        void Math1(string name, Func<double, double> f) => Add(name, a => (float)f(Number(At(a, 0))));
        Math1("sin", Math.Sin); Math1("cos", Math.Cos); Math1("tan", Math.Tan); Math1("asin", Math.Asin); Math1("acos", Math.Acos); Math1("atan", Math.Atan); Math1("sqrt", Math.Sqrt);
        Math1("exp", Math.Exp); Math1("log", Math.Log); Math1("log10", Math.Log10); Math1("floor", Math.Floor); Math1("ceil", Math.Ceiling); Math1("fabs", Math.Abs);
        Add("atan2", a => (float)Math.Atan2(Number(At(a, 0)), Number(At(a, 1))));
        Add("pow", a => (float)Math.Pow(Number(At(a, 0)), Number(At(a, 1))));
        Add("abs", a => Math.Abs((int)Number(At(a, 0))));
        Add("rand", _ => random.Next(0x8000));
        Add("srand", a => { random = new((int)Number(At(a, 0))); return null; });
        (Root["PI"], Root["RAND_MAX"]) = (MathF.PI, 0x7FFF);
        Add("print", a => { Print?.Invoke(Text(At(a, 0))); return null; });
        Add("error", a => { Print?.Invoke(Text(At(a, 0))); return null; });
        Add("type", a => TypeOf(At(a, 0)));
        Add("array", a => new SqArray(Enumerable.Repeat(At(a, 1), Math.Clamp((int)Number(At(a, 0)), 0, MostItems))));
        Add("getroottable", _ => Root);
        Add("assert", a => Truth(At(a, 0)) ? null : throw new ScriptException("assertion failed"));
        Add("format", a => Format(a));
        Add("split", a => new SqArray(Text(At(a, 0)).Split([.. Text(At(a, 1))], StringSplitOptions.RemoveEmptyEntries)));
        Add("strip", a => Text(At(a, 0)).Trim()); Add("lstrip", a => Text(At(a, 0)).TrimStart()); Add("rstrip", a => Text(At(a, 0)).TrimEnd());
        Add("compilestring", a => new SqClosure(SquirrelParser.Parse(Text(At(a, 0)), "compiled"), new(null), null, null));
        Root["_version_"] = "Squirrel 2.2 (ResoniteSourceTools)";
    }

    public static object? At(object?[] a, int i) => i < a.Length ? a[i] : null;

    // ---- running ----

    /// <summary>Runs a script with <paramref name="self"/> as its "this".</summary>
    public object? Run(string text, string file, SqTable self) => Start(() =>
    {
        // Maps say the same few lines again and again.
        if (!read.TryGetValue((file, text), out var code)) { code = SquirrelParser.Parse(text, file); if (read.Count < 2000) read[(file, text)] = code; }
        return Invoke(new SqClosure(code, new(null), null, null), self, []);
    });
    readonly Dictionary<(string, string), FunctionNode> read = [];

    public object? Call(object function, object? self, params object?[] with) => Start(() => Invoke(function, self, with));

    object? Start(Func<object?> run)
    {
        // A script that calls out and is called back counts on.
        if (depth > 0) return run();
        steps = 0;
        try { return run(); }
        finally { depth = 0; }
    }

    internal void Tick(int line)
    {
        if (++steps > MostSteps) throw new ScriptException($"stopped after {MostSteps} steps", line);
        Room(line);
    }

    /// <summary>A stack overflow would take all of Resonite along.</summary>
    internal static void Room(int line) { if (!System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack()) throw new ScriptException("too much within each other", line); }

    internal object? Invoke(object? f, object? self, object?[] with, int line = 0)
    {
        switch (f)
        {
            case SqNative native: return native.Run(self, with);
            case SqClass type: return Make(type, with);
            case SqInstance one when one.Class.Find("_call", out var call): return Invoke(call, one, [self, .. with], line);
            case SqClosure c:
                if (++depth > Deepest) { depth--; throw new ScriptException("functions call each other too deep", line); }
                try
                {
                    var (code, scope) = (c.Code, new Scope(c.Outside));
                    var frame = new Frame(this, c.Bound ?? self ?? Root, c.Owner);
                    for (var i = 0; i < code.Names.Length; i++)
                        scope.Add(code.Names[i], i < with.Length ? with[i] : code.Otherwise[i] is { } d ? d.Get(frame, scope) : throw new ScriptException($"{code.Name} wants {code.Names.Length} values and got {with.Length}", line));
                    if (code.More) scope.Add("vargv", new SqArray(with.Skip(code.Names.Length)));
                    else if (with.Length > code.Names.Length && code.Names.Length > 0) throw new ScriptException($"{code.Name} wants {code.Names.Length} values and got {with.Length}", line);
                    return code.Body.Do(frame, scope) == Flow.Return ? frame.Result : null;
                }
                catch (ScriptException e) when (e.Line == 0 && line > 0) { throw new ScriptException(e.Plain, line) { Thrown = e.Thrown }; }
                finally { depth--; }
            default: throw new ScriptException($"a {TypeOf(f)} can't be called", line);
        }
    }

    SqInstance Make(SqClass type, object?[] with)
    {
        var one = new SqInstance(type);
        for (var c = type; c is not null; c = c.Above) foreach (var (k, v) in c.Members) if (v is not (SqClosure or SqNative)) one.Fields.TryAdd(k, v);
        if (type.Find("constructor", out var build)) Invoke(build, one, with);
        return one;
    }

    // ---- members ----

    public object? Get(object? of, object? key, int line = 0) =>
        Look(of, key, out var value) ? value : throw new ScriptException($"the index '{Text(key)}' does not exist", line);

    /// <summary>A member that is about to be called.</summary>
    internal object? GetToCall(object? of, object? key, int line) => Look(of, key, out var value) ? value : key is string name && Unknown?.Invoke(of, name) is { } made ? made : throw new ScriptException($"the index '{Text(key)}' does not exist", line);

    /// <param name="own">Also what every table, array and so on can do.</param>
    internal bool Look(object? of, object? key, out object? value, bool own = true)
    {
        value = null;
        if (key is null) return false;
        switch (of)
        {
            case SqTable t: if (t.Find(key, out value)) return true; break;
            case SqArray a when key is int or float:
                var i = (int)Number(key);
                if ((uint)i >= (uint)a.Items.Count) return false;
                value = a.Items[i];
                return true;
            case string s when key is int or float:
                i = (int)Number(key);
                if (i < 0) i += s.Length;
                if ((uint)i >= (uint)s.Length) return false;
                value = (int)s[i];
                return true;
            case SqInstance one:
                if (one.Fields.TryGetValue(key, out value) || one.Class.Find(key, out value)) return true;
                if (one.Class.Find("_get", out var get))
                    try { value = Invoke(get, one, [key]); return true; } catch (ScriptException e) when (e.Thrown is null && e.Plain.Contains("does not exist")) { return false; }
                break;
            case SqClass c: if (c.Find(key, out value)) return true; break;
        }
        return own && key is string name && (value = Builtin(of, name)) is not null;
    }

    /// <param name="adds">The slot may be new.</param>
    internal void Put(object? of, object? key, object? value, bool adds, int line)
    {
        if (key is null) throw new ScriptException("null can't be a name", line);
        switch (of)
        {
            case SqTable t:
                if (t.Slots.Count > MostItems) throw new ScriptException("the table is too large", line);
                if (adds) { t.Slots[key] = value; return; }
                for (var at = t; at is not null; at = at.Above) if (at.Slots.ContainsKey(key)) { at.Slots[key] = value; return; }
                break;
            case SqArray a when key is int or float && (int)Number(key) is var i && (uint)i < (uint)a.Items.Count: a.Items[i] = value; return;
            case SqInstance one:
                if (one.Fields.ContainsKey(key)) { one.Fields[key] = value; return; }
                if (one.Class.Find("_set", out var set)) { Invoke(set, one, [key, value]); return; }
                break;
            case SqClass c: if (adds) { c.Members[key] = value; return; } break;
        }
        throw new ScriptException($"the index '{Text(key)}' does not exist", line);
    }

    SqNative? Builtin(object? of, string name)
    {
        SqNative N(Func<object?[], object?> run) => new(name, (_, a) => run(a));
        switch (of)
        {
            case SqArray { Items: var l } me:
                int Place(object? v, int count) => (int)Number(v) is var i && i < 0 ? Math.Max(0, i + count) : Math.Min(i, count);
                return name switch
                {
                    "len" => N(_ => l.Count),
                    "append" or "push" => N(a => { if (l.Count >= MostItems) throw new ScriptException("the array is too large"); l.Add(At(a, 0)); return null; }),
                    "extend" => N(a => { if (At(a, 0) is SqArray more) { if (l.Count + more.Items.Count > MostItems) throw new ScriptException("the array is too large"); l.AddRange(more.Items.ToList()); } return null; }),
                    "pop" => N(_ => { if (l.Count == 0) throw new ScriptException("pop() on an empty array"); var last = l[^1]; l.RemoveAt(l.Count - 1); return last; }),
                    "top" => N(_ => l.Count > 0 ? l[^1] : throw new ScriptException("top() on an empty array")),
                    "insert" => N(a => { l.Insert(Place(At(a, 0), l.Count), At(a, 1)); return null; }),
                    "remove" => N(a => { var i = (int)Number(At(a, 0)); if ((uint)i >= (uint)l.Count) throw new ScriptException("idx out of range"); var v = l[i]; l.RemoveAt(i); return v; }),
                    "resize" => N(a => { var n = Math.Clamp((int)Number(At(a, 0)), 0, MostItems); while (l.Count > n) l.RemoveAt(l.Count - 1); while (l.Count < n) l.Add(At(a, 1)); return null; }),
                    "reverse" => N(_ => { l.Reverse(); return null; }),
                    "clear" => N(_ => { l.Clear(); return null; }),
                    "find" => N(a => l.FindIndex(x => Same(x, At(a, 0))) is >= 0 and var i ? i : null),
                    "slice" => N(a => { int from = Place(At(a, 0), l.Count), to = a.Length > 1 ? Place(a[1], l.Count) : l.Count; return new SqArray(l.Skip(from).Take(Math.Max(0, to - from))); }),
                    "sort" => N(a => { var sorted = Sorted(l, a.Length > 0 ? (x, y) => (int)Number(Invoke(a[0], null, [x, y])) : Compare); l.Clear(); l.AddRange(sorted); return null; }),
                    "map" => N(a => new SqArray(l.ToList().Select(x => Invoke(At(a, 0), me, [x])).ToList())),
                    "filter" => N(a => new SqArray(l.ToList().Where((x, i) => Truth(Invoke(At(a, 0), me, [i, x]))).ToList())),
                    "tostring" => N(_ => Text(me)),
                    "weakref" => N(_ => me),
                    _ => null,
                };
            case SqTable t:
                return name switch
                {
                    "len" => N(_ => t.Slots.Count),
                    "rawget" => N(a => t.Slots.TryGetValue(At(a, 0) ?? "", out var v) ? v : throw new ScriptException($"the index '{Text(At(a, 0))}' does not exist")),
                    "rawset" => N(a => { t.Slots[At(a, 0) ?? ""] = At(a, 1); return t; }),
                    "rawin" => N(a => t.Slots.ContainsKey(At(a, 0) ?? "")),
                    "rawdelete" => N(a => { t.Slots.Remove(At(a, 0) ?? "", out var v); return v; }),
                    "clear" => N(_ => { t.Slots.Clear(); return null; }),
                    "setdelegate" => N(a => { t.Above = At(a, 0) as SqTable; return t; }),
                    "getdelegate" => N(_ => t.Above),
                    "tostring" => N(_ => Text(t)),
                    "weakref" => N(_ => t),
                    _ => null,
                };
            case string s:
                return name switch
                {
                    "len" => N(_ => s.Length),
                    "tointeger" => N(a => (int)Whole(s, a.Length > 0 ? (int)Number(a[0]) : 10)),
                    "tofloat" => N(_ => (float)SourcePacks.Logic.IoValue.Atof(s)),
                    "tostring" => N(_ => s),
                    "tolower" => N(_ => s.ToLowerInvariant()),
                    "toupper" => N(_ => s.ToUpperInvariant()),
                    "find" => N(a => s.IndexOf(Text(At(a, 0)), Math.Clamp(a.Length > 1 ? (int)Number(a[1]) : 0, 0, s.Length), StringComparison.Ordinal) is >= 0 and var i ? i : null),
                    "slice" => N(a =>
                    {
                        int from = (int)Number(At(a, 0)), to = a.Length > 1 ? (int)Number(a[1]) : s.Length;
                        if (from < 0) from += s.Length;
                        if (to < 0) to += s.Length;
                        return from < 0 || to > s.Length || to < from ? throw new ScriptException("slice out of range") : s[from..to];
                    }),
                    "weakref" => N(_ => s),
                    _ => null,
                };
            case int or float or bool:
                return name switch
                {
                    "tointeger" => N(_ => (int)Number(of)),
                    "tofloat" => N(_ => (float)Number(of)),
                    "tostring" => N(_ => Text(of)),
                    "tochar" => N(_ => ((char)(int)Number(of)).ToString()),
                    "weakref" => N(_ => of),
                    _ => null,
                };
            case SqClosure c:
                return name switch
                {
                    "call" => N(a => Invoke(c, At(a, 0), [.. a.Skip(1)])),
                    "pcall" => N(a => Invoke(c, At(a, 0), [.. a.Skip(1)])),
                    "acall" or "pacall" => N(a => At(a, 0) is SqArray { Items: [var self, .. var more] } ? Invoke(c, self, [.. more]) : null),
                    "bindenv" => N(a => c with { Bound = At(a, 0) }),
                    "weakref" => N(_ => c),
                    "tostring" => N(_ => Text(c)),
                    _ => null,
                };
            case SqInstance one:
                return name switch { "getclass" => N(_ => one.Class), "tostring" => N(_ => Text(one)), "weakref" => N(_ => one), "rawin" => N(a => one.Fields.ContainsKey(At(a, 0) ?? "")), _ => null };
            case SqClass type: return name == "instance" ? N(_ => new SqInstance(type)) : null;
        }
        return null;
    }

    /// <summary>Scripts compare as they like; .NET's own sorting throws when that makes no sense.</summary>
    static List<object?> Sorted(List<object?> l, Comparison<object?> by)
    {
        if (l.Count < 2) return [.. l];
        var (a, b) = (Sorted(l[..(l.Count / 2)], by), Sorted(l[(l.Count / 2)..], by));
        var all = new List<object?>(l.Count);
        for (int i = 0, j = 0; i < a.Count || j < b.Count;) all.Add(j >= b.Count || i < a.Count && by(a[i], b[j]) <= 0 ? a[i++] : b[j++]);
        return all;
    }

    // ---- values ----

    public static bool Truth(object? v) => v switch { null => false, bool b => b, int i => i != 0, float f => f != 0, _ => true };

    public static bool Same(object? a, object? b) => (a, b) switch
    {
        (int x, int y) => x == y,
        (int or float, int or float) => Number(a) == Number(b),
        (string x, string y) => x == y,
        (bool x, bool y) => x == y,
        (SqInstance { Host: { } x }, SqInstance { Host: { } y }) => ReferenceEquals(x, y),
        _ => a is null ? b is null : ReferenceEquals(a, b),
    };

    public static double Number(object? v) => v switch { int i => i, float f => f, bool b => b ? 1 : 0, _ => throw new ScriptException($"a {TypeOf(v)} isn't a number") };

    public static string TypeOf(object? v) => v switch
    {
        null => "null", bool => "bool", int => "integer", float => "float", string => "string", SqArray => "array", SqTable => "table", SqClosure or SqNative => "function", SqClass => "class",
        SqInstance => "instance", _ => "userdata",
    };

    public static string Text(object? v) => v switch
    {
        null => "null",
        bool b => b ? "true" : "false",
        int i => i.ToString(CultureInfo.InvariantCulture),
        float f => Short(f),
        string s => s,
        SqInstance one when one.Class.Find("_tostring", out var t) && t is SqNative n => (string)n.Run(one, [])!,
        _ => $"({TypeOf(v)} : 0x{System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(v):X8})",
    };

    /// <summary>"%g": six digits, without zeros at the end.</summary>
    static string Short(float f) => float.IsFinite(f) ? ((double)f).ToString(MathF.Abs(f) is >= 1e6f or < 1e-4f and > 0 ? "0.#####e+00" : "G6", CultureInfo.InvariantCulture).Replace("E", "e") : f > 0 ? "inf" : f < 0 ? "-inf" : "nan";

    static long Whole(string s, int numberBase)
    {
        if (numberBase == 10) return (long)SourcePacks.Logic.IoValue.Atof(s);
        try { return System.Convert.ToInt64(s.Trim(), numberBase); } catch (Exception e) when (e is FormatException or ArgumentException or OverflowException) { return 0; }
    }

    internal static int Compare(object? a, object? b) => (a, b) switch
    {
        (int x, int y) => x.CompareTo(y),
        (int or float or bool, int or float or bool) => Number(a).CompareTo(Number(b)),
        (string x, string y) => string.CompareOrdinal(x, y),
        (null, null) => 0,
        (null, _) => -1,
        (_, null) => 1,
        _ => throw new ScriptException($"a {TypeOf(a)} and a {TypeOf(b)} can't be compared"),
    };

    static string Format(object?[] a)
    {
        var (text, to, next) = (Text(At(a, 0)), new StringBuilder(), 1);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != '%') { to.Append(text[i]); continue; }
            if (i + 1 < text.Length && text[i + 1] == '%') { to.Append('%'); i++; continue; }
            var from = ++i;
            while (i < text.Length && !char.IsLetter(text[i])) i++;
            if (i >= text.Length) break;
            var flags = text[from..i];
            var (left, zero, plus) = (flags.Contains('-'), flags.TrimStart('-', '+', ' ').StartsWith('0'), flags.Contains('+'));
            var parts = flags.TrimStart('-', '+', ' ', '0', '#').Split('.');
            _ = int.TryParse(parts[0], out var width);
            var digits = parts.Length > 1 ? int.TryParse(parts[1], out var p) ? Math.Min(p, 20) : 0 : -1;
            var v = next < a.Length ? a[next++] : throw new ScriptException("not enough values for the format");
            var one = text[i] switch
            {
                's' => digits >= 0 && Text(v) is var s && s.Length > digits ? s[..digits] : Text(v),
                'd' or 'i' or 'u' => ((int)Number(v)).ToString(CultureInfo.InvariantCulture).PadLeft(Math.Max(digits, 0), '0'),
                'x' => ((int)Number(v)).ToString("x"), 'X' => ((int)Number(v)).ToString("X"), 'c' => ((char)(int)Number(v)).ToString(),
                'f' => Number(v).ToString("F" + (digits < 0 ? 6 : digits), CultureInfo.InvariantCulture),
                'e' => Number(v).ToString("0." + new string('0', digits < 0 ? 6 : digits) + "e+00", CultureInfo.InvariantCulture),
                _ => Short((float)Number(v)),
            };
            if (plus && text[i] != 's' && Number(v) >= 0) one = "+" + one;
            width = Math.Min(width, 200);
            to.Append(left ? one.PadRight(width) : zero && text[i] != 's' ? one.StartsWith('-') ? "-" + one[1..].PadLeft(width - 1, '0') : one.PadLeft(width, '0') : one.PadLeft(width));
        }
        return to.ToString();
    }

    internal object? Calculate(string op, object? a, object? b, int line)
    {
        switch (op)
        {
            case "==": return Same(a, b);
            case "!=": return !Same(a, b);
            case "in": return b is SqTable t && a is not null ? t.Find(a, out _) : b is SqArray l && a is int i ? (uint)i < (uint)l.Items.Count : b is SqInstance or SqClass && a is not null && Look(b, a, out _);
            case "instanceof":
                if (a is not SqInstance one || b is not SqClass type) return false;
                for (var c = one.Class; c is not null; c = c.Above) if (ReferenceEquals(c, type)) return true;
                return false;
        }
        var meta = op switch { "+" => "_add", "-" => "_sub", "*" => "_mul", "/" => "_div", "%" => "_modulo", _ => "_cmp" };
        if (a is SqInstance left && left.Class.Find(meta, out var f) && Invoke(f, left, [b], line) is var made)
            return meta != "_cmp" ? made : Decide(op, (int)Number(made));
        if (op is "<" or ">" or "<=" or ">=" or "<=>") return Decide(op, Compare(a, b));
        if (op == "+" && (a is string || b is string)) return Text(a) is var x1 && Text(b) is var x2 && x1.Length + x2.Length <= MostItems ? x1 + x2 : throw new ScriptException("the text is too long", line);
        if (a is not (int or float or bool) || b is not (int or float or bool)) throw new ScriptException($"{op} doesn't work with a {TypeOf(a)} and a {TypeOf(b)}", line);
        if (a is float || b is float)
        {
            var (x, y) = ((float)Number(a), (float)Number(b));
            return op switch { "+" => x + y, "-" => x - y, "*" => x * y, "/" => x / y, "%" => x % y, _ => throw new ScriptException($"{op} only works with whole numbers", line) };
        }
        unchecked
        {
            var (x, y) = ((int)Number(a), (int)Number(b));
            if (y == 0 && op is "/" or "%" && y == 0) throw new ScriptException("division by zero", line);
            if (y == -1 && op is "/" or "%" && y == -1) return op == "/" ? -x : 0;
            return op switch
            {
                "+" => x + y, "-" => x - y, "*" => x * y, "/" => x / y, "%" => x % y, "&" => x & y, "|" => x | y, "^" => x ^ y, "<<" => x << y, ">>" => x >> y, ">>>" => (int)((uint)x >> y),
                _ => throw new ScriptException($"{op}?", line),
            };
        }

        static object Decide(string op, int c) => op switch { "<" => c < 0, ">" => c > 0, "<=" => c <= 0, ">=" => c >= 0, _ => Math.Sign(c) };
    }

    internal bool Constant(string name, out object? value) => constants.TryGetValue(name, out value);
    internal void AddConstant(string name, object? value) => constants[name] = value;
}
