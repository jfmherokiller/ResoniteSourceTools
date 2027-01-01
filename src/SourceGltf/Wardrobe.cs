using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using SourceFormats.Materials;
using SourceFs;

namespace SourceGltf;

/// <summary>What one person wears: the choice of each body part, the face, other textures, and the colour of each kind of clothes.</summary>
/// <param name="Parts">Body part → model in it ("" = nothing).</param>
/// <param name="Face">Sliders that shape the head and the hair.</param>
/// <param name="Materials">Material → parameters of it that differ.</param>
/// <param name="Colours">Material, kind of clothes (the colour file's name: "formal_suits") and colour (0 to 1, as written). Later ones win.</param>
public sealed record Outfit(IReadOnlyDictionary<string, string> Parts, IReadOnlyDictionary<string, float> Face, IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> Materials,
    IReadOnlyList<(string Material, string Kind, Vector3 Colour)> Colours);

/// <summary>
/// INFRA dresses its people (infra_person) from <c>scripts/npc_appearances</c>: a group belongs to some models and says which parts, faces, eyes, skins and colours they may have, with odds.
/// The game rolls the dice anew each time; here everyone keeps what their place in the map's list gives them, so that all players see the same. Other games have no such folder.
/// </summary>
public sealed partial class Wardrobe
{
    const string Folder = "scripts/npc_appearances/";

    readonly MountedFileSystem fs;
    readonly Dictionary<string, KvNode?> files = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, KvNode> groups = new(StringComparer.Ordinal); // by model

    public Wardrobe(MountedFileSystem fs)
    {
        this.fs = fs;
        foreach (var file in fs.Enumerate(Folder + "groups", "txt").Order(StringComparer.Ordinal))
            if (Read(file) is { } group)
                foreach (var model in group.Find("models")?.Children ?? []) groups.TryAdd(SourcePath.Normalize(model.Key), group);
    }

    public bool IsEmpty => groups.Count == 0;
    public bool Knows(string mdl) => groups.ContainsKey(SourcePath.Normalize(mdl));

    // KeyValues' own #base: what it says is added where the file itself says nothing.
    [GeneratedRegex(@"^\s*""?#base""?\s+""?([^""\r\n]+?)""?\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex Bases();

    KvNode? Read(string path, int depth = 0)
    {
        path = SourcePath.Normalize(path);
        if (files.TryGetValue(path, out var known)) return known;
        files[path] = null;
        using var s = fs.Open(path);
        if (s is null || depth > 8) return null;
        var text = new StreamReader(s).ReadToEnd();
        var root = KeyValuesText.Parse(Bases().Replace(text, "")).FirstOrDefault(n => n.IsBlock) ?? new("");
        foreach (Match m in Bases().Matches(text))
            if (Read($"{Path.GetDirectoryName(path)!.Replace('\\', '/')}/{m.Groups[1].Value}", depth + 1) is { } below) Merge(root, below);
        return files[path] = root;
    }

    static void Merge(KvNode into, KvNode from)
    {
        foreach (var c in from.Children)
            if (into.Find(c.Key) is not { } there) into.Children.Add(c.Clone());
            else if (there.IsBlock && c.IsBlock) Merge(there, c);
    }

    KvNode? List(string kind, string? name) => name is { Length: > 0 } ? Read($"{Folder}{kind}/{name}.txt") : null;

    /// <summary>One of them, by its "odds" (100 unless it says so).</summary>
    static KvNode? Pick(IEnumerable<KvNode> from, Random dice)
    {
        var all = from.Select(n => (Node: n, Odds: float.TryParse(n.Find("odds")?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var o) ? MathF.Max(o, 0) : 100)).ToList();
        var at = dice.NextSingle() * all.Sum(a => a.Odds);
        foreach (var (node, odds) in all) if ((at -= odds) < 0) return node;
        return all.Count > 0 ? all[^1].Node : null;
    }

    /// <param name="customization">The entity's key of that name, such as "no_suits".</param>
    /// <returns>Null when nothing says how this model dresses.</returns>
    public Outfit? For(string mdl, string? customization, int who)
    {
        if (!groups.TryGetValue(SourcePath.Normalize(mdl), out var group)) return null;
        var dice = new Random(who * 7919 + 17);
        var wishes = (customization ?? "").Split([' ', ',', ';'], StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var parts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var face = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
        var looks = new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);
        var colours = new List<(string, string, Vector3)>();

        void Colour(KvNode node)
        {
            foreach (var c in node.Children.Where(c => c.IsBlock && c.Key.StartsWith("randomize_", StringComparison.OrdinalIgnoreCase) && c.Key.EndsWith("color", StringComparison.OrdinalIgnoreCase)))
                if (c.Find("material")?.Value is { } material && c.Find("colors")?.Value is { } kind && Pick(List("colors", kind)?.Children ?? [], dice) is { } one && GltfMaterials.ParseColor(one.Find("color")?.Value) is { } rgb)
                    colours.Add((SourcePath.Normalize(material), kind.ToLowerInvariant(), rgb));
        }
        void Shape(KvNode? list, string? but = null) { foreach (var f in list?.Children ?? []) if (!f.IsBlock && f.Key != but && float.TryParse(f.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var w)) face[f.Key] = w; }

        Colour(group);
        var hairStays = true;
        var choices = group.Find("randomize_model_parts")?.Children.Where(c => c.IsBlock).ToList() ?? [];
        var todo = new Queue<KvNode>(choices.Where(c => c.Find("enabled_by_customizations")?.Children.Any(x => wishes.Contains(x.Key)) == true
            || c.Find("enabled")?.Value != "0" && !(wishes.Count > 0 && c.Find("disabled_by_customizations")?.Value == "1")));
        var done = new HashSet<KvNode>();
        while (todo.TryDequeue(out var choice))
        {
            if (!done.Add(choice) || choice.Find("bodygroup")?.Value is not { } part) continue;
            if (Pick(choice.Children.Where(c => c.IsBlock && c.Key != "enabled_by_customizations"), dice) is not { } worn) continue;
            parts[part] = worn.Key.Equals("blank", StringComparison.OrdinalIgnoreCase) ? "" : SourcePath.Normalize(worn.Key);
            if (worn.Find("disables_hairstyle_flexes")?.Value == "1") hairStays = false;
            Colour(worn);
            foreach (var next in worn.Children.Where(c => c.Key.Equals("enable", StringComparison.OrdinalIgnoreCase)))
                if (choices.Find(c => c.Key.Equals(next.Value, StringComparison.OrdinalIgnoreCase)) is { } also) todo.Enqueue(also);
        }

        if (group.Find("randomize_model_hairstyle_flexes")?.Find("hairstyles")?.Value is { } styles && hairStays && List("flexes", styles)?.Children.Where(c => !c.IsBlock).ToList() is { Count: > 0 } cuts)
            face[cuts[dice.Next(cuts.Count)].Key] = 1;
        if (group.Find("set_model_flexes")?.Find("flexes")?.Value is { } own) { face.Clear(); Shape(List("flexes", own)); }
        else if (Pick(List("flexes", group.Find("randomize_model_flexes")?.Find("base_faces")?.Value)?.Children.Where(c => c.IsBlock) ?? [], dice) is { } head)
        {
            face[head.Key] = 1;
            if (group.Find("randomize_eye_color") is not null && Pick(List("eyes", head.Find("eyes")?.Value)?.Children.Where(c => c.IsBlock) ?? [], dice) is { } eyes)
                foreach (var side in new[] { "left", "right" })
                    if (eyes.Find(side)?.Value is { } iris) looks["eye " + side] = new Dictionary<string, string> { ["$iris"] = iris.Replace('\\', '/') };
            if (group.Find("randomize_skin_texture")?.Find("materials") is { } materials && Pick(List("textures/skin", head.Find("skin")?.Value)?.Children.Where(c => c.IsBlock) ?? [], dice) is { } skin)
            {
                static Dictionary<string, string> Textures(KvNode n) => n.Children.Where(c => c is { IsBlock: false, Value: not null } && c.Key.StartsWith('$')).GroupBy(c => c.Key.ToLowerInvariant()).ToDictionary(g => g.Key, g => g.Last().Value!.Replace('\\', '/'));
                foreach (var material in materials.Children.Select(c => c.Value).OfType<string>().Select(SourcePath.Normalize))
                    if ((skin.Children.Find(c => c.IsBlock && SourcePath.Normalize(c.Key) == material) is { } its ? Textures(its) : Textures(skin)) is { Count: > 0 } other) looks[material] = other;
            }
        }
        return new(parts, face, looks, colours);
    }

    /// <summary>The colour of a piece of clothes, by what its name says it is: trousers, shoes, a tie, a jacket, a shirt.</summary>
    public static Vector3? ColourOf(Outfit outfit, string material, string model)
    {
        var name = Path.GetFileNameWithoutExtension(model.Replace('\\', '/')).ToLowerInvariant();
        bool Is(params ReadOnlySpan<string> words) { foreach (var w in words) if (name.Contains(w)) return true; return false; }
        string[] kinds = Is("pants", "jeans", "shorts", "dress", "legs") ? ["pants", "jeans"] : Is("shoe", "boot", "heel") ? ["shoes"] : Is("tie") ? ["ties"] : Is("hoodie") ? ["hoodies"]
            : Is("jacket") ? ["suits"] : Is("collar_shirt") ? ["collar_shirts"] : Is("shirt") ? ["shirts"] : [];
        foreach (var (m, kind, colour) in outfit.Colours.Reverse()) if (m == SourcePath.Normalize(material) && kinds.Any(k => kind.EndsWith(k, StringComparison.Ordinal))) return colour;
        return null;
    }
}
