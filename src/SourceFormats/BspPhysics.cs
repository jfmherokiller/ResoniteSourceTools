using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace SourceFormats;

/// <summary>What LUMP_PHYSCOLLIDE says about brush models besides their shape: how heavy vbsp made them, from volume and surface.</summary>
public static partial class BspPhysics
{
    const int PhysCollide = 29;

    /// <summary>Brush model → kg. Broken entries end the list.</summary>
    public static Dictionary<int, float> Masses(BspFile bsp)
    {
        var masses = new Dictionary<int, float>();
        ReadOnlySpan<byte> b = bsp.Lump(PhysCollide);
        // dphysmodel_t: model, bytes of shapes, bytes of text, number of shapes; -1 ends it.
        while (b.Length >= 16)
        {
            int model = BinaryPrimitives.ReadInt32LittleEndian(b), shapes = BinaryPrimitives.ReadInt32LittleEndian(b[4..]), text = BinaryPrimitives.ReadInt32LittleEndian(b[8..]);
            if (model < 0 || shapes < 0 || text < 0 || 16L + shapes + text > b.Length) break;
            var sum = 0f;
            foreach (Match m in Mass().Matches(Encoding.Latin1.GetString(b.Slice(16 + shapes, text))))
                if (float.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var kg) && kg > 0) sum += kg;
            if (sum > 0) masses[model] = sum;
            b = b[(16 + shapes + text)..];
        }
        return masses;
    }

    [GeneratedRegex("\"mass\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase)]
    private static partial Regex Mass();
}
