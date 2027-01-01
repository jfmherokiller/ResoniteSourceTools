using System.Globalization;
using SourceEntities;
using SourceFormats;
using SourceFormats.Materials;
using SourceFs;
using SourceGltf;

namespace SourceImport;

/// <summary>
/// The pictures a map's env_lensflare are made of, up to 20 each. What the numbers mean is from the Valve Developer Community's page on it; that sizes are units at the light's distance, and
/// that the first number of RAY goes sideways, is a guess (300 x 5 for a picture called "flare_band").
/// </summary>
/// <param name="Of">Entity → its parts.</param>
public sealed record MapLenses(Dictionary<int, MapLenses.Part[]> Of)
{
    public static readonly MapLenses None = new([]);
    const int MostParts = 20, MaxTexture = 512;

    /// <param name="File">In the folder of the sounds; its light is in its colours.</param>
    /// <param name="Toward">How far it is from the light to the middle of the picture: 0 = at the light, 1 = in the middle, 2 = on the other side.</param>
    /// <param name="Flat">It only goes sideways.</param>
    /// <param name="Wide">Units for a size of 1, as <paramref name="High"/>.</param>
    /// <param name="Lift">Units up.</param>
    /// <param name="Turns">Its picture is turned to the middle.</param>
    /// <param name="Sizes">Looking straight at it, a little beside it, far beside it.</param>
    /// <param name="Strengths">The same.</param>
    /// <param name="Color">sRGB.</param>
    public sealed record Part(string File, float Toward, bool Flat, float Wide, float High, float Lift, bool Turns, float[] Sizes, float[] Strengths, float[] Color);

    public static MapLenses Read(EntityLump lump, MountedFileSystem fs, string map, string folder, GapList gaps)
    {
        var of = new Dictionary<int, Part[]>();
        var files = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        MaterialLoader? loader = null;
        foreach (var e in lump.Entities.Where(e => e.ClassName.Equals("env_lensflare", StringComparison.OrdinalIgnoreCase)))
        {
            if (e.Get("FlareType")?.Trim() == "1") { gaps.Add("lens flare", "the sun's", map); continue; }
            var parts = new List<Part>();
            for (var i = 1; i <= MostParts; i++)
            {
                var n = $"Flare{i:00}_";
                if (e.Get(n + "texture") is not { Length: > 0 } picture || Shape(e.Get(n + "params") ?? "") is not { } shape) continue;
                var (sizes, strengths, color) = (Three(e.Get(n + "sizes")), Three(e.Get(n + "intensity")), Color(e.Get(n + "color")));
                // Some maps have "CLA 1.0 10 10" for a colour, which the game reads as next to black.
                if (color.Max() < 0.06f || strengths.Max() <= 0 || sizes.Max() <= 0) continue;
                if (!files.TryGetValue(picture, out var file)) files[picture] = file = Store(picture);
                if (file is not null) parts.Add(shape with { File = file, Sizes = sizes, Strengths = strengths, Color = color });
            }
            if (parts.Count > 0) of[e.Index] = [.. parts];
        }
        return new(of);

        string? Store(string picture)
        {
            string? problem;
            try
            {
                if (ParticleTexture.Light(loader ??= new(fs), picture, MaxTexture, out problem) is { } png) return MapSounds.Store(png, ".png", folder);
            }
            catch (Exception x) when (x is InvalidDataException or IOException or OverflowException or ArgumentException or NotSupportedException) { problem = x.Message; }
            gaps.Add("lens flare", $"picture: {problem}", map, Vmt.MaterialPath(picture));
            return null;
        }
    }

    static float Number(string s) => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && float.IsFinite(v) ? v : 0;
    static string[] Words(string? s) => (s ?? "").Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
    static float[] Color(string? s) => Words(s) is { Length: >= 3 } c ? [.. c.Take(3).Select(x => Math.Clamp(Number(x) / 255, 0, 1))] : [1, 1, 1];

    /// <summary>Most maps only give the first when all three are the same.</summary>
    internal static float[] Three(string? s)
    {
        var w = Words(s).Select(Number).Take(3).ToList();
        if (w.Count == 0) w.Add(1);
        while (w.Count < 3) w.Add(w[^1]);
        return [.. w.Select(v => Math.Clamp(v, 0, 1000))];
    }

    internal static Part? Shape(string parameters)
    {
        var w = Words(parameters);
        if (w.Length == 0) return null;
        float N(int i, float otherwise) => i < w.Length ? Math.Clamp(Number(w[i]), -1000, 1000) : otherwise;
        var blank = new Part("", 0, false, 1, 1, 0, false, [], [], []);
        return w[0].ToUpperInvariant() switch
        {
            "DISK" or "CLA" => blank with { Toward = N(1, 1), Wide = MathF.Abs(N(2, 1)), High = MathF.Abs(N(3, 1)) },
            "DISKH" => blank with { Toward = N(1, 1), Flat = true, Wide = MathF.Abs(N(2, 1)), High = MathF.Abs(N(3, 1)), Lift = N(4, 0) },
            "RAY" => blank with { Wide = MathF.Abs(N(1, 1)), High = MathF.Abs(N(2, 1)) },
            "BOW" => blank with { Wide = MathF.Abs(N(1, 1)), High = MathF.Abs(N(1, 1)), Turns = true },
            _ => null,
        };
    }
}
