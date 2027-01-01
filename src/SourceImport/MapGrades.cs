using SourceFormats;
using SourceEntities;
using SourceFs;
using SourceGltf;

namespace SourceImport;

/// <summary>The tables of a map's color_correction entities: 32 x 32 x 32 colours, three bytes each.</summary>
/// <param name="Files">In the folder of the sounds.</param>
/// <param name="Of">File name as the entity has it (<see cref="Key"/>) → index.</param>
public sealed record MapGrades(string[] Files, Dictionary<string, int> Of)
{
    public static readonly MapGrades None = new([], []);
    public const int Side = 32;

    public static string Key(string name) => name.Trim().Replace('\\', '/').TrimStart('/').ToLowerInvariant();

    public static MapGrades Read(EntityLump lump, MountedFileSystem fs, string map, string folder, GapList gaps)
    {
        var files = new List<string>();
        var of = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var e in lump.Entities)
        {
            if (!e.ClassName.Equals("color_correction", StringComparison.OrdinalIgnoreCase) || e.Get("filename") is not { Length: > 0 } name || Key(name) is var key && of.ContainsKey(key)) continue;
            var (path, bytes) = Candidates(key).Select(p => (p, Load(fs, p))).FirstOrDefault(f => f.Item2 is not null);
            if (bytes is null) { gaps.Add("colour correction", "file not found", $"{map}: {name}"); continue; }
            if (bytes.Length != Side * Side * Side * 3) { gaps.Add("colour correction", $"{bytes.Length} bytes instead of {Side * Side * Side * 3}", $"{map}: {name}", path); continue; }
            var stored = MapSounds.Store(InOrder(bytes), ".raw", folder);
            if (!files.Contains(stored)) files.Add(stored);
            of[key] = files.IndexOf(stored);
        }
        return new([.. files], of);
    }

    // Some maps only give the name (INFRA's office: "office_firstroom_cc").
    static IEnumerable<string> Candidates(string key)
    {
        foreach (var k in key.EndsWith(".raw", StringComparison.Ordinal) ? new[] { key } : [key + ".raw", key])
            foreach (var folder in new[] { "", "scripts/colorcorrection/", "materials/colorcorrection/", "materials/correction/", "scripts/", "materials/" }) yield return folder + k;
    }

    static byte[]? Load(MountedFileSystem fs, string path)
    {
        using var s = fs.Open(path);
        if (s is null) return null;
        using var m = new MemoryStream();
        s.CopyTo(m);
        return m.ToArray();
    }

    /// <summary>Red changes fastest. No table turns a picture's colours upside down, so if the other order is closer to changing nothing, it's that one.</summary>
    internal static byte[] InOrder(byte[] table)
    {
        long red = 0, blue = 0;
        for (var i = 0; i < Side * Side * Side; i++)
        {
            int a = i % Side, b = i / Side % Side, c = i / Side / Side;
            red += Far(a, b, c, i);
            blue += Far(c, b, a, i);
        }
        if (red <= blue) return table;
        var turned = new byte[table.Length];
        for (var i = 0; i < Side * Side * Side; i++) table.AsSpan(i * 3, 3).CopyTo(turned.AsSpan((i % Side * Side * Side + i / Side % Side * Side + i / Side / Side) * 3));
        return turned;

        long Far(int r, int g, int b, int i) => Math.Abs(table[i * 3] - r * 255 / 31) + Math.Abs(table[i * 3 + 1] - g * 255 / 31) + Math.Abs(table[i * 3 + 2] - b * 255 / 31);
    }
}
