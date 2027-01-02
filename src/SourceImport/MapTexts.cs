using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using SourceEntities;
using SourceFormats.Materials;
using SourceFs;
using SourceFormats;
using SourcePack.Base;
using SourcePacks.Logic;

namespace SourceImport;

/// <summary>What the game writes over the picture on this map, in the chosen language and else in English: the texts its entities name, and the credits.</summary>
/// <param name="Titles">scripts/titles.txt, by name.</param>
/// <param name="Words">Words of resource/*_(language).txt, by name without the #.</param>
public sealed partial record MapTexts(Dictionary<string, ScreenTitle> Titles, Dictionary<string, string> Words, GameCredits? Credits)
{
    /// <summary>What is said, by its sound (<see cref="MapSubtitles"/>).</summary>
    public Dictionary<string, string> Subtitles { get; init; } = [];

    /// <summary>Fonts of resource/*scheme.res that texts in the map use: pixels a line is high.</summary>
    public Dictionary<string, int> Fonts { get; init; } = [];

    /// <summary>What the scheme doesn't say may be in the name (Trebuchet24).</summary>
    public float Tall(string font) => Fonts.TryGetValue(font.ToLowerInvariant(), out var tall) ? tall
        : int.TryParse(font.AsSpan(font.AsSpan().TrimEnd("0123456789").Length), out var n) && n is >= 6 and <= 200 ? n : 18;

    static Dictionary<string, int> ReadFonts(MountedFileSystem fs, HashSet<string> wanted)
    {
        var found = new Dictionary<string, int>();
        foreach (var file in wanted.Count == 0 ? [] : new[] { "resource/sourcescheme.res", "resource/clientscheme.res" })
            foreach (var f in KeyValuesText.Parse(Load(fs, file) ?? "").FirstOrDefault(n => n.IsBlock)?.Find("Fonts")?.Children ?? [])
                if (wanted.Contains(f.Key) && f.Children.FirstOrDefault(c => c.IsBlock)?.Find("tall")?.Value is { } v && int.TryParse(v, out var tall) && tall > 0) found.TryAdd(f.Key.ToLowerInvariant(), tall);
        return found;
    }

    public static readonly MapTexts None = new([], [], null);

    public static MapTexts Read(EntityLump lump, MountedFileSystem fs, string map, GapList gaps, string language = MountOptions.English)
    {
        bool Any(string name) => lump.Entities.Any(e => e.ClassName.Equals(name, StringComparison.OrdinalIgnoreCase));
        IEnumerable<string> Messages(string name) => lump.Entities.Where(e => e.ClassName.Equals(name, StringComparison.OrdinalIgnoreCase)).Select(e => e.Get("message")).OfType<string>().Where(m => m.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase);

        var titles = new Dictionary<string, ScreenTitle>(StringComparer.OrdinalIgnoreCase);
        if (Any("env_message") && Load(fs, "scripts/titles.txt") is { } text)
        {
            var all = Parse(text);
            foreach (var m in Messages("env_message"))
                if (all.TryGetValue(m.TrimStart('#'), out var t)) titles[m] = t; else gaps.Add("text", "not in scripts/titles.txt", $"{map}: {m}");
        }
        var credits = (Any("env_credits") || Any("env_introcredits")) && Load(fs, "scripts/credits.txt") is { } list ? ReadCredits(list) : null;

        var wanted = titles.Values.Select(t => t.Text).Concat(Messages("env_hudhint")).Concat(Messages("game_text")).Concat(Messages(WorldTextLogic.Class)).Concat(lump.Entities.SelectMany(e => e.Outputs).Where(c => c.Input.Equals("SetMessage", StringComparison.OrdinalIgnoreCase)).Select(c => c.Parameter)).Concat(lump.Entities.Select(e => e.Get("hint_caption")).OfType<string>()).Concat(credits is null ? [] : [.. credits.Intro, .. credits.Outro, .. credits.Maps.Values.SelectMany(m => m.Names)])
            .Select(w => w.Trim().TrimStart('#')).Where(w => w.Length > 0 && !w.Contains(' ')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var words = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (wanted.Count > 0)
            foreach (var tongue in new[] { language, MountOptions.English }.Distinct(StringComparer.OrdinalIgnoreCase)) // what isn't translated stays English
                foreach (var file in fs.Enumerate("resource", "txt").Where(f => f.EndsWith($"_{tongue}.txt", StringComparison.OrdinalIgnoreCase) && !Path.GetFileName(f).Contains("caption", StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase))
                    foreach (var (name, value) in ReadWords(Load(fs, file) ?? "", wanted)) words.TryAdd(name, value);
        foreach (var (name, t) in titles.ToList()) titles[name] = t with { Text = words.GetValueOrDefault(t.Text.Trim().TrimStart('#')) ?? t.Text };
        // Names of the credits that have no words are left out without a fuss: there are hundreds.
        foreach (var m in Messages("env_hudhint").Where(m => !m.Contains(' ') && !words.ContainsKey(m.TrimStart('#')))) gaps.Add("text", "no words for it", $"{map}: {m}");
        return new(titles, words, credits) { Fonts = ReadFonts(fs, lump.Entities.Where(e => e.ClassName.Equals(WorldTextLogic.Class, StringComparison.OrdinalIgnoreCase)).Select(e => e.Get("font")).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase)) };
    }

    /// <summary>TextMessageParse: $settings go for everything after them, then NAME { text }.</summary>
    internal static Dictionary<string, ScreenTitle> Parse(string text)
    {
        var found = new Dictionary<string, ScreenTitle>(StringComparer.OrdinalIgnoreCase);
        var now = new ScreenTitle("", -1, -1, [1, 1, 1], [1, 1, 1], 0, 0.5f, 0.5f, 3, 0.25f);
        string? name = null;
        List<string>? lines = null;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var bare = line.Trim();
            if (lines is not null)
            {
                if (!bare.StartsWith('}')) { lines.Add(line); continue; }
                if (name is not null) found[name] = now with { Text = string.Join('\n', lines).Trim('\n') };
                (name, lines) = (null, null);
                continue;
            }
            if (bare.Length == 0 || bare.StartsWith("//", StringComparison.Ordinal)) continue;
            if (bare.StartsWith('{')) { lines = []; continue; }
            if (bare[0] != '$') { name = bare.Split([' ', '\t'], 2)[0].Trim('"'); continue; }
            var parts = bare.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            var v = parts.Skip(1).TakeWhile(p => !p.StartsWith("//", StringComparison.Ordinal)).Select(p => float.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f : 0).ToArray();
            float[] Colour() => v.Length >= 3 ? [v[0] / 255, v[1] / 255, v[2] / 255] : [1, 1, 1];
            if (v.Length == 0) continue;
            now = parts[0].ToLowerInvariant() switch
            {
                "$position" when v.Length >= 2 => now with { X = v[0], Y = v[1] }, "$effect" => now with { Effect = (int)v[0] }, "$color" => now with { Color = Colour() }, "$color2" => now with { Color2 = Colour() },
                "$fadein" => now with { FadeIn = v[0] }, "$fadeout" => now with { FadeOut = v[0] }, "$holdtime" => now with { Hold = v[0] }, "$fxtime" => now with { Fx = v[0] }, _ => now,
            };
        }
        return found;
    }

    [GeneratedRegex("""^[ \t]*"([^"\r\n]+)"[ \t]+"((?:[^"\\]|\\.)*)"[ \t]*(\[[^\]\r\n]*\])?""", RegexOptions.Multiline)]
    private static partial Regex Word();

    internal static IEnumerable<(string Name, string Value)> ReadWords(string text, HashSet<string> wanted)
    {
        foreach (Match m in Word().Matches(text))
        {
            if (!wanted.Contains(m.Groups[1].Value)) continue;
            // [$X360] and the like are other machines' words.
            if (m.Groups[3].Value is { Length: > 0 } when && !when.Contains("WIN32", StringComparison.OrdinalIgnoreCase) && !when.Contains("!$", StringComparison.Ordinal)) continue;
            yield return (m.Groups[1].Value, m.Groups[2].Value.Replace("\\n", "\n").Replace("\\\"", "\"").Replace("\\\\", "\\"));
        }
    }

    internal static GameCredits? ReadCredits(string text)
    {
        if (KeyValuesText.Parse(text).FirstOrDefault(n => n.IsBlock) is not { } root) return null;
        var p = root.Find("CreditsParams");
        float F(string key, float otherwise) => float.TryParse(p?.Find(key)?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : otherwise;
        var c = (p?.Find("color")?.Value ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(x => float.TryParse(x, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v / 255 : 1).ToArray();
        string[] Names(string block) => [.. root.Find(block)?.Children.Select(n => n.Key) ?? []];
        return new(Logo(p?.Find("logo")?.Value ?? "HALF-LIFE'"), Logo(p?.Find("logo2")?.Value ?? ""), c.Length >= 3 ? c[..3] : [1, 1, 1], F("fadeintime", 1), F("fadeholdtime", 3), F("fadeouttime", 2), F("nextfadetime", 2), F("pausebetweenwaves", 2), F("logotime", 2),
            F("posx", 2) / 640, F("posy", 2) / 480, F("scrolltime", 57), Names("IntroCreditsNames"), Names("OutroCreditsNames"))
        {
            Maps = (root.Find("IntroCredits")?.Children ?? []).Where(m => m.IsBlock).GroupBy(m => m.Key.ToLowerInvariant())
                .ToDictionary(g => g.Key, g => new MapCredits(float.TryParse(g.First().Find("totaltime")?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var s) ? s : 0, [.. g.First().Find("credits")?.Children.Select(n => n.Key) ?? []])),
        };
    }

    /// <summary>The logo's letters are signs of a font of the game's own.</summary>
    static string Logo(string s) => s.Replace("HALF-LIFE'", "HλLF-LIFE²").Replace('@', 'Λ');

    static string? Load(MountedFileSystem fs, string path)
    {
        using var s = fs.Open(path);
        if (s is null) return null;
        using var m = new MemoryStream();
        s.CopyTo(m);
        return Decode(m.ToArray());
    }

    /// <summary>These come as UTF-16 or UTF-8, with or without a mark, and as plain Latin text.</summary>
    internal static string Decode(byte[] b)
    {
        if (b is [0xFF, 0xFE, ..]) return Encoding.Unicode.GetString(b, 2, b.Length - 2);
        if (b is [0xEF, 0xBB, 0xBF, ..]) return Encoding.UTF8.GetString(b, 3, b.Length - 3);
        if (b.Length > 3 && b[1] == 0 && b[3] == 0) return Encoding.Unicode.GetString(b);
        try { return new UTF8Encoding(false, true).GetString(b); }
        catch (DecoderFallbackException) { return Encoding.Latin1.GetString(b); }
    }
}
