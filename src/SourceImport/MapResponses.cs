using System.Text;
using SourceEntities;
using SourceFormats;
using SourceFs;
using SourcePacks.Logic;

namespace SourceImport;

/// <summary>The rule files (scripts/talker) a map's env_speaker use, by name, as far as they can matter on this map.</summary>
public static class MapResponses
{
    static string Key(string file) => file.Trim().Replace('\\', '/').ToLowerInvariant();

    public static ResponseRules? Find(Dictionary<string, ResponseRules> rules, string file) => rules.GetValueOrDefault(Key(file));

    public static Dictionary<string, ResponseRules> Read(EntityLump lump, MountedFileSystem fs, string map, GapList? gaps)
    {
        var found = new Dictionary<string, ResponseRules>(StringComparer.Ordinal);
        foreach (var file in lump.Entities.Where(e => e.ClassName.Equals("env_speaker", StringComparison.OrdinalIgnoreCase)).Select(e => e.Get("rulescript")).OfType<string>().Where(f => f.Trim().Length > 0).Select(Key).Distinct())
        {
            if (Load(file) is not { } text) { gaps?.Add("speaker", "file not found", $"{map}: {file}"); continue; }
            found[file] = ResponseRules.Parse(text, n => Load(Key(n)) ?? Load("scripts/" + Key(n))).For(new Dictionary<string, string> { ["map"] = map, ["classname"] = "env_speaker" });
        }
        return found;

        string? Load(string path)
        {
            using var s = fs.Open(path);
            if (s is null) return null;
            using var r = new StreamReader(s, Encoding.Latin1);
            return r.ReadToEnd();
        }
    }

    /// <summary>The scenes they may start.</summary>
    public static IEnumerable<string> Scenes(Dictionary<string, ResponseRules> rules) => rules.Values.SelectMany(r => r.Groups.Values).SelectMany(g => g.Lines).Where(l => l.Kind == "scene").Select(l => l.What).Distinct(StringComparer.OrdinalIgnoreCase);
}
