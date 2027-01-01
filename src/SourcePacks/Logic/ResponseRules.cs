using System.Globalization;
using System.Text;

namespace SourcePacks.Logic;

/// <summary>
/// A file of scripts/talker: what to say about something, depending on facts (AI_ResponseSystem.cpp). Facts here are the "concept", the map, the class and name of whoever speaks, and
/// numbers drawn by lot; a rule that needs to know more than that never fits.
/// </summary>
public sealed class ResponseRules
{
    /// <param name="Value">"word", "!=word", "&gt;5", "[0,50]".</param>
    public sealed record Criterion(string Key, string Value, float Weight, bool Required);
    /// <param name="Kind">speak (a sound), scene, or others that say nothing here.</param>
    public sealed record Line(string Kind, string What, float Weight);
    /// <param name="Sequential">One after the other.</param>
    /// <param name="Once">When all have been said, that's it ("norepeat").</param>
    public sealed record Group(Line[] Lines, bool Sequential, bool Once);
    public sealed record Rule(string Name, Criterion[] Criteria, string[] Groups, bool Once);

    public Rule[] Rules { get; init; } = [];
    public Dictionary<string, Group> Groups { get; init; } = [];

    /// <summary>Only the rules that can fit when these facts never change, and what they need.</summary>
    public ResponseRules For(IReadOnlyDictionary<string, string> facts)
    {
        var rules = Rules.Where(r => r.Criteria.All(c => !c.Required || !facts.TryGetValue(c.Key, out var v) || Fits(c.Value, v))).ToArray();
        return new() { Rules = rules, Groups = Groups.Where(g => rules.Any(r => r.Groups.Contains(g.Key))).ToDictionary(g => g.Key, g => g.Value) };
    }

    /// <param name="include">Reads another file, named as in #include.</param>
    public static ResponseRules Parse(string text, Func<string, string?>? include = null)
    {
        var (rules, groups, criteria) = (new List<Rule>(), new Dictionary<string, Group>(StringComparer.Ordinal), new Dictionary<string, Criterion[]>(StringComparer.OrdinalIgnoreCase));
        var read = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Read(text);
        return new() { Rules = [.. rules], Groups = groups };

        void Read(string file)
        {
            var t = Tokens(file);
            for (var i = 0; i < t.Count;)
                switch (t[i].Text.ToLowerInvariant())
                {
                    case "#include" when i + 1 < t.Count:
                        if (read.Add(t[i + 1].Text) && read.Count < 50 && include?.Invoke(t[i + 1].Text) is { } more) Read(more);
                        i += 2;
                        break;
                    case "criterion" or "criteria" when i + 2 < t.Count:
                    {
                        var name = t[i + 1].Text;
                        var line = t[i].Line;
                        var rest = t.Skip(i + 2).TakeWhile(x => x.Line == line).ToList();
                        i += 2 + rest.Count;
                        if (Criteria(rest.Select(r => r.Text).ToList()) is { } made) criteria[name] = made;
                        break;
                    }
                    case "response" when i + 2 < t.Count:
                    {
                        var name = t[i + 1].Text;
                        i += 2;
                        var (lines, sequential, once) = (new List<Line>(), false, false);
                        void One(List<string> w)
                        {
                            switch (w[0].ToLowerInvariant())
                            {
                                case "sequential": sequential = true; break;
                                case "norepeat": once = true; break;
                                case "speak" or "scene" or "sentence" or "response" or "print" when w.Count > 1:
                                    var weight = w.FindIndex(2, x => x.Equals("weight", StringComparison.OrdinalIgnoreCase)) is var at and > 0 && at + 1 < w.Count ? Number(w[at + 1]) : 1;
                                    lines.Add(new(w[0].ToLowerInvariant(), w[1], Math.Max(weight, 0)));
                                    break;
                            }
                        }
                        foreach (var w in Block(t, ref i)) One(w);
                        groups[name.ToLowerInvariant()] = new([.. lines], sequential, once);
                        break;
                    }
                    case "rule" when i + 2 < t.Count:
                    {
                        var name = t[i + 1].Text;
                        i += 2;
                        var (needs, says, own, once) = (new List<Criterion>(), new List<string>(), new List<Line>(), false);
                        foreach (var w in Block(t, ref i))
                            switch (w[0].ToLowerInvariant())
                            {
                                case "matchonce": once = true; break;
                                case "criteria":
                                    // A name nobody explained can't be fulfilled.
                                    foreach (var c in w.Skip(1)) needs.AddRange(criteria.GetValueOrDefault(c) ?? [new($"unknown {c}", "1", 1, true)]);
                                    break;
                                case "criterion" when Criteria(w.Skip(1).ToList()) is { } made: needs.AddRange(made); break;
                                case "response": says.AddRange(w.Skip(1).Select(s => s.ToLowerInvariant())); break;
                                case "speak" or "scene" or "sentence" when w.Count > 1: own.Add(new(w[0].ToLowerInvariant(), w[1], 1)); break;
                            }
                        if (own.Count > 0) { groups[$"rule {name}"] = new([.. own], false, false); says.Add($"rule {name}"); }
                        if (says.Count > 0) rules.Add(new(name, [.. needs], [.. says], once));
                        break;
                    }
                    case "enumeration" when i + 2 < t.Count: i += 2; Block(t, ref i); break;
                    default: i++; break;
                }
        }

        // "key" "value" [weight n] [required], or the names of others.
        Criterion[]? Criteria(List<string> w)
        {
            if (w.Count == 0) return null;
            if (w.All(criteria.ContainsKey)) return [.. w.SelectMany(n => criteria[n])];
            if (w.Count < 2) return null;
            var at = w.FindIndex(2, x => x.Equals("weight", StringComparison.OrdinalIgnoreCase));
            return [new(w[0].ToLowerInvariant(), w[1], at > 0 && at + 1 < w.Count ? Number(w[at + 1]) : 1, w.Skip(2).Any(x => x.Equals("required", StringComparison.OrdinalIgnoreCase)))];
        }

        // What is between { and }, line by line; all on one line counts as one.
        static List<List<string>> Block(List<(string Text, int Line)> t, ref int i)
        {
            var found = new List<List<string>>();
            if (i >= t.Count) return found;
            if (t[i].Text != "{") { var only = t[i].Line; var w = new List<string>(); while (i < t.Count && t[i].Line == only) w.Add(t[i++].Text); found.Add(w); return found; }
            var line = -1;
            for (i++; i < t.Count && t[i].Text != "}"; i++)
            {
                if (t[i].Line != line) { found.Add([]); line = t[i].Line; }
                found[^1].Add(t[i].Text);
            }
            i++;
            return found;
        }
    }

    static float Number(string s) => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;

    static List<(string Text, int Line)> Tokens(string s)
    {
        var (found, line) = (new List<(string, int)>(), 0);
        for (var i = 0; i < s.Length;)
        {
            var c = s[i];
            if (c == '\n') { line++; i++; }
            else if (char.IsWhiteSpace(c)) i++;
            else if (c == '/' && i + 1 < s.Length && s[i + 1] == '/') while (i < s.Length && s[i] != '\n') i++;
            else if (c is '{' or '}') { found.Add((c.ToString(), line)); i++; }
            else if (c == '"')
            {
                var end = s.IndexOf('"', i + 1);
                if (end < 0) end = s.Length;
                found.Add((s[(i + 1)..end], line));
                i = end + 1;
            }
            else
            {
                var word = new StringBuilder();
                while (i < s.Length && !char.IsWhiteSpace(s[i]) && s[i] is not ('{' or '}' or '"')) word.Append(s[i++]);
                found.Add((word.ToString(), line));
            }
        }
        return found;
    }

    /// <summary>CResponseSystem's Matcher: whole numbers and words, limits, and "not".</summary>
    public static bool Fits(string wanted, string? fact)
    {
        var w = wanted.Trim();
        var has = fact ?? "";
        if (w.StartsWith('[') || w.StartsWith('('))
        {
            var parts = w[1..].TrimEnd(']', ')').Split(',');
            if (parts.Length != 2 || fact is null) return false;
            float low = Number(parts[0]), high = Number(parts[1]), v = Number(has);
            return (w[0] == '[' ? v >= low : v > low) && (w.EndsWith(']') ? v <= high : v < high);
        }
        if (w.StartsWith("!=", StringComparison.Ordinal)) return !Same(w[2..], has);
        if (w.StartsWith(">=", StringComparison.Ordinal)) return fact is not null && Number(has) >= Number(w[2..]);
        if (w.StartsWith("<=", StringComparison.Ordinal)) return fact is not null && Number(has) <= Number(w[2..]);
        if (w.StartsWith('>')) return fact is not null && Number(has) > Number(w[1..]);
        if (w.StartsWith('<')) return fact is not null && Number(has) < Number(w[1..]);
        return Same(w, has);

        static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase)
            || float.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture, out var x) && float.TryParse(b, NumberStyles.Float, CultureInfo.InvariantCulture, out var y) && x == y;
    }

    /// <summary>What has been said of a file's lines; everyone who speaks from it has their own.</summary>
    public sealed class Talker(ResponseRules rules, Random random)
    {
        readonly Dictionary<string, HashSet<int>> said = [];
        readonly HashSet<string> done = [];

        /// <summary>The best rule's next line; null = nothing to say.</summary>
        public Line? Next(IReadOnlyDictionary<string, string> facts)
        {
            var draw = new Dictionary<string, string>(facts, StringComparer.OrdinalIgnoreCase) { ["randomnum"] = random.Next(0, 101).ToString(CultureInfo.InvariantCulture) };
            for (var guard = 0; guard < 20; guard++)
            {
                var best = rules.Rules.Where(r => !done.Contains(r.Name)).Select(r => (Rule: r, Score: Score(r, draw))).Where(r => r.Score is not null).ToList();
                if (best.Count == 0) return null;
                var top = best.Max(b => b.Score);
                var ties = best.Where(b => b.Score == top).ToList();
                var rule = ties[random.Next(ties.Count)].Rule;
                var name = rule.Groups[random.Next(rule.Groups.Length)];
                if (Take(name, 0) is { } line) { if (rule.Once) done.Add(rule.Name); return line; }
                done.Add(rule.Name); // nothing left
            }
            return null;
        }

        float? Score(Rule r, Dictionary<string, string> facts)
        {
            var sum = 0f;
            foreach (var c in r.Criteria)
                if (Fits(c.Value, facts.GetValueOrDefault(c.Key))) sum += c.Weight; else if (c.Required) return null;
            return sum;
        }

        Line? Take(string name, int depth)
        {
            if (depth > 8 || !rules.Groups.TryGetValue(name, out var g) || g.Lines.Length == 0) return null;
            if (!said.TryGetValue(name, out var gone)) said[name] = gone = [];
            if (gone.Count >= g.Lines.Length) { if (g.Once) return null; gone.Clear(); }
            var left = Enumerable.Range(0, g.Lines.Length).Where(i => !gone.Contains(i)).ToList();
            var pick = left[0];
            if (!g.Sequential)
            {
                var at = random.NextSingle() * left.Sum(i => g.Lines[i].Weight);
                foreach (var i in left) { pick = i; if ((at -= g.Lines[i].Weight) < 0) break; }
            }
            gone.Add(pick);
            return g.Lines[pick] is { Kind: "response" } other ? Take(other.What.ToLowerInvariant(), depth + 1) : g.Lines[pick];
        }
    }
}
