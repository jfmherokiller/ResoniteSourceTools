using System.Globalization;
using SourceFormats.Materials;
using SourceFs;
using SourceFormats;
using SourcePack.HalfLife2;

namespace SourceImport;

/// <summary>Puts what a vehicle's script (scripts/vehicles/*.txt) says about its engine into the entity's own keys, where <see cref="VehicleLogic"/> reads them.</summary>
static class MapVehicles
{
    public static string[][] Fill(string[][] entities, MountedFileSystem fs, string map, GapList gaps) => [.. entities.Select(e =>
    {
        string? Get(string key) { for (var i = 0; i + 1 < e.Length; i += 2) if (e[i].Equals(key, StringComparison.OrdinalIgnoreCase)) return e[i + 1]; return null; }
        if (Get("classname") is not { } c || !VehicleLogic.Classes.Contains(c, StringComparer.OrdinalIgnoreCase) || Get("vehiclescript") is not { Length: > 0 } script) return e;
        var more = Read(fs, script);
        if (more is null) gaps.Add("vehicle", "its script isn't there", $"{map}: {script}");
        return more is null ? e : [.. e, .. more.SelectMany(p => new[] { p.Key, p.Value })];
    })];

    static Dictionary<string, string>? Read(MountedFileSystem fs, string path)
    {
        using var s = fs.Open(SourcePath.Normalize(path));
        return s is null ? null : Parse(new StreamReader(s).ReadToEnd());
    }

    internal static Dictionary<string, string> Parse(string text)
    {
        var all = new List<KvNode>();
        void Walk(KvNode n) { all.Add(n); foreach (var c in n.Children) Walk(c); }
        foreach (var n in KeyValuesText.Parse(text)) Walk(n);
        KvNode? Block(string name) => all.FirstOrDefault(n => n.IsBlock && n.Key.Equals(name, StringComparison.OrdinalIgnoreCase));
        static float Number(KvNode? n) => float.TryParse(n?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : 0;
        var found = new Dictionary<string, string>();
        void Put(string key, string? value) { if (value is { Length: > 0 }) found[key] = value; }
        if (Number(Block("engine")?.Find("maxspeed")) is > 0 and var mph) Put(VehicleLogic.SpeedKey, (mph * 17.6f).ToString("0.#", CultureInfo.InvariantCulture)); // miles an hour
        if (Number(Block("steering")?.Find("degreesSlow")) is > 0 and var steer) Put(VehicleLogic.SteerKey, steer.ToString(CultureInfo.InvariantCulture));
        string? Sound(params string[] states) => states.Select(name => all.FirstOrDefault(n => n.IsBlock && n.Key.Equals("state", StringComparison.OrdinalIgnoreCase) && string.Equals(n.Find("name")?.Value, name, StringComparison.OrdinalIgnoreCase))?.Find("sound")?.Value).FirstOrDefault(v => v is { Length: > 0 });
        Put(VehicleLogic.StartKey, Sound("SS_START_IDLE"));
        Put(VehicleLogic.IdleKey, Sound("SS_IDLE"));
        Put(VehicleLogic.GoKey, Sound("SS_GEAR_1", "SS_GEAR_0"));
        Put(VehicleLogic.StopKey, Sound("SS_SHUTDOWN"));
        return found;
    }
}
