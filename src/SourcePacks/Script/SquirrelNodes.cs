namespace SourcePacks.Script;

// The tree of a script. Statements Do something and say how it goes on; expressions have a value.

abstract record Node
{
    public int Line { get; init; }
    public virtual object? Get(Frame f, Scope s) { Do(f, s); return null; }
    public virtual Flow Do(Frame f, Scope s) { Get(f, s); return Flow.Next; }
}

sealed record Block(Node[] All, bool Own) : Node
{
    public override Flow Do(Frame f, Scope s)
    {
        if (Own) s = new(s);
        foreach (var n in All)
        {
            f.Vm.Tick(n.Line);
            if (n.Do(f, s) is var how && how != Flow.Next) return how;
        }
        return Flow.Next;
    }
}

sealed record Expr(Node Value) : Node { public override object? Get(Frame f, Scope s) => Value.Get(f, s); }

/// <summary>Also a ? b : c.</summary>
sealed record If(Node Test, Node Yes, Node? No) : Node
{
    public override Flow Do(Frame f, Scope s) => Holds(f, s) ? Yes.Do(f, s) : No?.Do(f, s) ?? Flow.Next;
    bool Holds(Frame f, Scope s) { f.Vm.Tick(Line); return Squirrel.Truth(Test.Get(f, s)); }
    public override object? Get(Frame f, Scope s) => Holds(f, s) ? Yes.Get(f, s) : No?.Get(f, s);
}

sealed record Loop(Node? First, Node? Test, Node? Step, Node Body, bool After) : Node
{
    public override Flow Do(Frame f, Scope s)
    {
        s = new(s);
        First?.Do(f, s);
        for (var once = After; once || Test is null || Squirrel.Truth(Test.Get(f, s)); Step?.Get(f, s))
        {
            once = false;
            f.Vm.Tick(Line);
            var how = Body.Do(f, s);
            if (how == Flow.Break) break;
            if (how == Flow.Return) return how;
        }
        return Flow.Next;
    }
}

sealed record ForEach(string? Key, string Value, Node Over, Node Body) : Node
{
    public override Flow Do(Frame f, Scope s)
    {
        // What is added or taken away meanwhile doesn't matter.
        IEnumerable<(object? K, object? V)> all = Over.Get(f, s) switch
        {
            SqArray a => a.Items.ToList().Select((v, i) => ((object?)i, v)),
            SqTable t => t.Slots.ToList().Select(p => ((object?)p.Key, p.Value)),
            string text => text.Select((c, i) => ((object?)i, (object?)(int)c)),
            SqClass c => c.Members.ToList().Select(p => ((object?)p.Key, p.Value)),
            SqInstance one => one.Fields.ToList().Select(p => ((object?)p.Key, p.Value)),
            var other => throw new ScriptException($"foreach over a {Squirrel.TypeOf(other)}", Line),
        };
        foreach (var (k, v) in all)
        {
            f.Vm.Tick(Line);
            var mine = new Scope(s);
            if (Key is not null) mine.Add(Key, k);
            mine.Add(Value, v);
            var how = Body.Do(f, mine);
            if (how == Flow.Break) break;
            if (how == Flow.Return) return how;
        }
        return Flow.Next;
    }
}

sealed record Switch(Node On, (Node? Is, Node[] Does)[] Cases) : Node
{
    public override Flow Do(Frame f, Scope s)
    {
        var v = On.Get(f, s);
        var from = Array.FindIndex(Cases, c => c.Is is not null && Squirrel.Same(c.Is.Get(f, s), v));
        if (from < 0) from = Array.FindIndex(Cases, c => c.Is is null);
        s = new(s);
        for (; from >= 0 && from < Cases.Length; from++)
            foreach (var n in Cases[from].Does)
            {
                f.Vm.Tick(n.Line);
                var how = n.Do(f, s);
                if (how == Flow.Break) return Flow.Next;
                if (how != Flow.Next) return how;
            }
        return Flow.Next;
    }
}

sealed record Jump(Flow How, Node? Value) : Node { public override Flow Do(Frame f, Scope s) { if (How == Flow.Return) f.Result = Value?.Get(f, s); return How; } }

sealed record Throw(Node Value) : Node { public override Flow Do(Frame f, Scope s) => Value.Get(f, s) is var v ? throw new ScriptException(Squirrel.Text(v), Line) { Thrown = v } : Flow.Next; }

sealed record Try(Node Body, string Name, Node Catch) : Node
{
    public override Flow Do(Frame f, Scope s)
    {
        try { return Body.Do(f, s); }
        catch (ScriptException e) when (!e.Plain.StartsWith("stopped after", StringComparison.Ordinal))
        {
            s = new(s);
            s.Add(Name, e.Thrown ?? e.Plain);
            return Catch.Do(f, s);
        }
    }
}

sealed record Locals((string Name, Node? Value)[] All) : Node
{
    public override Flow Do(Frame f, Scope s)
    {
        foreach (var (name, value) in All)
        {
            if (value is FunctionNode) s.Add(name, null); // it may call itself
            s.Add(name, value?.Get(f, s));
        }
        return Flow.Next;
    }
}

sealed record Const(string Name, Node Value) : Node { public override Flow Do(Frame f, Scope s) { f.Vm.AddConstant(Name, Value.Get(f, s)); return Flow.Next; } }

sealed record Enum(string Name, (string Name, Node? Value)[] All) : Node
{
    public override Flow Do(Frame f, Scope s)
    {
        var t = new SqTable();
        var next = 0;
        foreach (var (name, value) in All) t[name] = value?.Get(f, s) ?? next++;
        f.Vm.AddConstant(Name, t);
        return Flow.Next;
    }
}

sealed record Literal(object? Value) : Node { public override object? Get(Frame f, Scope s) => Value; }
sealed record This : Node { public override object? Get(Frame f, Scope s) => f.This; }
sealed record Root : Node { public override object? Get(Frame f, Scope s) => f.Vm.Root; }
sealed record Base : Node { public override object? Get(Frame f, Scope s) => f.Owner?.Above ?? throw new ScriptException("there is no base here", Line); }
sealed record Both(Node First, Node Second) : Node { public override object? Get(Frame f, Scope s) { f.Vm.Tick(Line); First.Get(f, s); return Second.Get(f, s); } }

sealed record FunctionNode(string Name, string[] Names, Node?[] Otherwise, bool More, Node Body) : Node
{
    public string File { get; init; } = "";
    public override object? Get(Frame f, Scope s) => new SqClosure(this, s, null, f.Owner);
}

sealed record ArrayNode(Node[] All) : Node { public override object? Get(Frame f, Scope s) => new SqArray(All.Select(n => n.Get(f, s)).ToList()); }

sealed record TableNode((Node Key, Node Value)[] All) : Node
{
    public override object? Get(Frame f, Scope s)
    {
        var t = new SqTable();
        foreach (var (k, v) in All) { f.Vm.Tick(Line); t.Slots[k.Get(f, s) ?? throw new ScriptException("null can't be a name", Line)] = v.Get(f, s); }
        return t;
    }
}

sealed record ClassNode(string Name, Node? Above, (Node Key, Node Value, bool Static)[] All) : Node
{
    public override object? Get(Frame f, Scope s)
    {
        var c = new SqClass(Name, Above?.Get(f, s) as SqClass);
        foreach (var (k, v, _) in All) c.Members[k.Get(f, s)!] = v.Get(f, s) is SqClosure made ? made with { Owner = c } : v.Get(f, s);
        return c;
    }
}

/// <summary>A name: of the block, then of "this", then of everybody.</summary>
sealed record Variable(string Name) : Node
{
    public override object? Get(Frame f, Scope s) => Find(f, s, out var v) ? v : throw new ScriptException($"the index '{Name}' does not exist", Line);

    public bool Find(Frame f, Scope s, out object? v)
    {
        v = null;
        if (s.Having(Name) is { } has) { v = has[Name]; return true; }
        return f.Vm.Look(f.This, Name, out v, own: false) || f.Vm.Constant(Name, out v) || f.Vm.Root.Find(Name, out v);
    }
}

sealed record Member(Node Of, Node Key, bool Brackets) : Node
{
    public override object? Get(Frame f, Scope s) { f.Vm.Tick(Line); return f.Vm.Get(Of.Get(f, s), Key.Get(f, s), Line); }
}

sealed record Call(Node What, Node[] With) : Node
{
    public override object? Get(Frame f, Scope s)
    {
        f.Vm.Tick(Line);
        object? self = f.This, function;
        if (What is Member m)
        {
            self = m.Of.Get(f, s);
            function = f.Vm.GetToCall(self, m.Key.Get(f, s), Line);
            if (m.Of is Base) self = f.This;
        }
        else if (What is Base) function = f.Owner?.Above is { } above && above.Find("constructor", out var build) ? build : throw new ScriptException("there is no base here", Line);
        else if (What is Variable v) function = v.Find(f, s, out var known) ? known : f.Vm.GetToCall(f.Vm.Root, v.Name, Line);
        else function = What.Get(f, s);
        var with = new object?[With.Length];
        for (var i = 0; i < with.Length; i++) with[i] = With[i].Get(f, s);
        return f.Vm.Invoke(function, self, with, Line);
    }
}

sealed record Assign(Node To, string? Op, Node Value) : Node
{
    public override object? Get(Frame f, Scope s)
    {
        f.Vm.Tick(Line);
        switch (To)
        {
            case Variable v:
                var value = Op is null ? Value.Get(f, s) : f.Vm.Calculate(Op, v.Get(f, s), Value.Get(f, s), Line);
                Store(f, s, v, value, Line);
                return value;
            case Member m:
                object? of = m.Of.Get(f, s), key = m.Key.Get(f, s);
                value = Op is null ? Value.Get(f, s) : f.Vm.Calculate(Op, f.Vm.Get(of, key, Line), Value.Get(f, s), Line);
                f.Vm.Put(of, key, value, false, Line);
                return value;
            default: throw new ScriptException("nothing can be stored there", Line);
        }
    }

    public static void Store(Frame f, Scope s, Variable v, object? value, int line)
    {
        if (s.Having(v.Name) is { } has) has[v.Name] = value;
        else if (f.This is not null && !ReferenceEquals(f.This, f.Vm.Root) && f.Vm.Look(f.This, v.Name, out _, own: false)) f.Vm.Put(f.This, v.Name, value, false, line);
        else f.Vm.Put(f.Vm.Root, v.Name, value, false, line);
    }
}

/// <summary>a.b &lt;- c, and everything declared with a name; without an owner it goes to "this".</summary>
sealed record Slot(Node? Of, Node Key, Node Value) : Node
{
    public override object? Get(Frame f, Scope s)
    {
        object? of = Of is null ? f.This : Of.Get(f, s), key = Key.Get(f, s), value = Value.Get(f, s);
        if (of is SqClass c && value is SqClosure made) value = made with { Owner = c };
        f.Vm.Put(of, key, value, true, Line);
        return value;
    }
}

sealed record Delete(Node Of, Node Key) : Node
{
    public override object? Get(Frame f, Scope s) =>
        Of.Get(f, s) is SqTable t && t.Slots.Remove(Key.Get(f, s) ?? "", out var was) ? was : throw new ScriptException($"the index '{Squirrel.Text(Key.Get(f, s))}' does not exist", Line);
}

/// <summary>++ and --.</summary>
sealed record Step(Node On, int By, bool Before) : Node
{
    public override object? Get(Frame f, Scope s)
    {
        object? was;
        if (On is Member m)
        {
            object? of = m.Of.Get(f, s), key = m.Key.Get(f, s);
            was = f.Vm.Get(of, key, Line);
            f.Vm.Put(of, key, f.Vm.Calculate("+", was, By, Line), false, Line);
        }
        else if (On is Variable v)
        {
            was = v.Get(f, s);
            Assign.Store(f, s, v, f.Vm.Calculate("+", was, By, Line), Line);
        }
        else throw new ScriptException("nothing can be stored there", Line);
        return Before ? f.Vm.Calculate("+", was, By, Line) : was;
    }
}

sealed record Logic(Node Left, Node Right, bool And) : Node
{
    public override object? Get(Frame f, Scope s) { f.Vm.Tick(Line); return Left.Get(f, s) is var l && Squirrel.Truth(l) == And ? Right.Get(f, s) : l; }
}

sealed record Binary(string Op, Node Left, Node Right) : Node
{
    public override object? Get(Frame f, Scope s)
    {
        f.Vm.Tick(Line);
        return f.Vm.Calculate(Op, Left.Get(f, s), Right.Get(f, s), Line);
    }
}

sealed record Unary(string Op, Node On) : Node
{
    public override object? Get(Frame f, Scope s)
    {
        f.Vm.Tick(Line);
        if (Op == "typeof" && On is Variable v && !v.Find(f, s, out _)) return "null";
        var value = On.Get(f, s);
        switch (Op)
        {
            case "!": return !Squirrel.Truth(value);
            case "typeof": return Squirrel.TypeOf(value);
            case "~": return ~(int)Squirrel.Number(value);
            case "-": return value switch { int i => unchecked(-i), float x => -x, SqInstance one when one.Class.Find("_unm", out var unm) => f.Vm.Invoke(unm, one, [], Line), _ => throw new ScriptException($"- doesn't work with a {Squirrel.TypeOf(value)}", Line) };
            default:
                switch (value)
                {
                    case SqArray a: return new SqArray(a.Items);
                    case SqTable t: var copy = new SqTable { Above = t.Above }; foreach (var (k, x) in t.Slots) copy.Slots[k] = x; return copy;
                    case SqInstance one: var twin = new SqInstance(one.Class) { Host = one.Host }; foreach (var (k, x) in one.Fields) twin.Fields[k] = x; return twin;
                    default: return value;
                }
        }
    }
}
