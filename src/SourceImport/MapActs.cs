using SourceEntities;
using SourceFormats.Materials;
using SourceFs;
using SourcePack.HalfLife2;
using SourcePacks.Logic;

namespace SourceImport;

/// <summary>scripts/actbusy.txt: what people do at the places a map marks for them (CActBusyAnimData). Only the entries the map's hints name.</summary>
public static class MapActs
{
    public static BusyAct[] Read(EntityLump lump, MountedFileSystem fs)
    {
        var wanted = lump.Entities.Select(e => ActBusyLogic.ActOf(e.Get("hintactivity"))).Where(n => n.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (wanted.Count == 0 || fs.Open("scripts/actbusy.txt") is not { } file) return [];
        using var text = new StreamReader(file, System.Text.Encoding.Latin1);
        return [.. Parse(text.ReadToEnd()).Where(a => wanted.Contains(a.Name) || wanted.Contains(a.Busy))];
    }

    public static IEnumerable<BusyAct> Parse(string text)
    {
        foreach (var act in KeyValuesText.Parse(text).Where(n => n.IsBlock).SelectMany(n => n.Children).Where(n => n.IsBlock))
        {
            string? Name(string part) => new[] { $"{part}_sequence", $"{part}_anim" }.Select(k => act.Find(k)?.Value).FirstOrDefault(v => !string.IsNullOrEmpty(v) && v != "ACT_INVALID");
            double Seconds(string key, double otherwise) => act.Find(key)?.Value is { } v ? IoValue.Atof(v) : otherwise;
            if (Name("busy") is { } busy) yield return new(act.Key, busy, Name("entry"), Name("exit"), Seconds("min_time", 10), Seconds("max_time", 20));
        }
    }

    public static BusyAct? Find(IEnumerable<BusyAct> acts, string name) => acts.FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase) || a.Busy.Equals(name, StringComparison.OrdinalIgnoreCase));
}
