using System.Numerics;

namespace SourceFormats.Models;

/// <summary>
/// The convex pieces of a model's collision (.phy): solids of IVP "compact surfaces", a tree whose leaves are convex triangle hulls. Layout after SourceIO's
/// phy.py; points are meters with Source (x, y, z) stored as (x, -z, y), in model space for single-solid models.
/// </summary>
public sealed class PhyFile
{
    public required int Checksum { get; init; }
    public required int SolidCount { get; init; }
    /// <summary>Solid 0, which is what static props and non-ragdoll entities collide with: triangles in Source units, counter-clockwise from outside.</summary>
    public required IReadOnlyList<Vector3[]> Hulls { get; init; }

    /// <summary>One jointed part: its pieces in the axes of the bone it's named after.</summary>
    public sealed record Part(string Bone, float Mass, IReadOnlyList<Vector3[]> Hulls);
    /// <summary>How far a child may turn from where it is in the bind pose, in degrees about each of its own axes; both are indices into <see cref="Parts"/>.</summary>
    public sealed record Joint(int Parent, int Child, Vector3 Min, Vector3 Max);
    /// <summary>All solids of something that falls limp (ragdolls); empty for the rest.</summary>
    public IReadOnlyList<Part> Parts { get; init; } = [];
    public IReadOnlyList<Joint> Joints { get; init; } = [];

    /// <summary>Solid 0's weight in kg from the text behind the solids; 0 = it doesn't say.</summary>
    public float Mass { get; init; }

    const float UnitsPerMeter = 1 / 0.0254f;

    public static PhyFile Load(byte[] data, string what = "phy")
    {
        var b = new BinaryView(data, what);
        b.Check(0, 1, 24, "header");
        int header = b.I32(0), solids = b.I32(8);
        if (header < 16 || solids is < 1 or > 1024) throw new InvalidDataException($"{what}: header of {header} bytes, {solids} solids");
        var text = Text(b, header, solids);
        var hulls = Surface(b, header + 4L, what);
        var (parts, joints) = solids > 1 ? Jointed(b, header, solids, text, hulls, what) : ([], []);
        return new() { Checksum = b.I32(12), SolidCount = solids, Hulls = hulls, Mass = Number(text, "mass"), Parts = parts, Joints = joints };
    }

    static (List<Part>, List<Joint>) Jointed(BinaryView b, long at, int solids, string text, List<Vector3[]> first, string what)
    {
        var blocks = System.Text.RegularExpressions.Regex.Matches(text, @"(\w+)\s*\{([^}]*)\}").Select(m => (Kind: m.Groups[1].Value.ToLowerInvariant(), Body: m.Groups[2].Value)).ToList();
        var parts = new List<Part>();
        for (var i = 0; i < solids; i++)
        {
            var body = blocks.FirstOrDefault(x => x.Kind == "solid" && (int)Number(x.Body, "index", -1) == i).Body;
            if (body is null) return ([], []);
            parts.Add(new(System.Text.RegularExpressions.Regex.Match(body, "\"name\"\\s+\"([^\"]*)\"").Groups[1].Value, Number(body, "mass"), i == 0 ? first : Surface(b, at + 4, what)));
            at += 4L + b.I32(at);
        }
        Vector3 Three(string body, string end) => new(Number(body, "x" + end), Number(body, "y" + end), Number(body, "z" + end));
        var joints = blocks.Where(x => x.Kind == "ragdollconstraint").Select(x => new Joint((int)Number(x.Body, "parent", -1), (int)Number(x.Body, "child", -1), Three(x.Body, "min"), Three(x.Body, "max")))
            .Where(j => j.Parent != j.Child && (uint)j.Parent < (uint)solids && (uint)j.Child < (uint)solids).ToList();
        return (parts, joints);
    }

    static List<Vector3[]> Surface(BinaryView b, long surface, string what)
    {
        b.Check(surface, 1, 8, "solid");
        // Newer files put a 28-byte "VPHY" header first; type 0 is a compact surface, the others aren't triangles.
        if (b.I32(surface) == 0x59485056)
        {
            if (b.I16(surface + 6) != 0) throw new InvalidDataException($"{what}: collision type {b.I16(surface + 6)} isn't supported");
            surface += 28;
        }
        b.Check(surface, 1, 48, "surface");
        if (b.I32(surface + 44) is not (0x53505649 or 0)) throw new InvalidDataException($"{what}: no IVP surface");
        var hulls = new List<Vector3[]>();
        var stack = new Stack<long>([surface + b.I32(surface + 32)]);
        for (var visited = 0; stack.TryPop(out var node); visited++)
        {
            if (visited > 100_000) throw new InvalidDataException($"{what}: the hull tree loops");
            b.Check(node, 1, 28, "hull tree");
            int right = b.I32(node), ledge = b.I32(node + 4);
            if (right == 0) { hulls.Add(Hull(b, node + ledge, what)); continue; }
            stack.Push(node + right);
            stack.Push(node + 28);
        }
        return hulls;
    }

    /// <summary>The key-values behind the solids.</summary>
    static string Text(BinaryView b, long at, int solids)
    {
        for (var i = 0; i < solids; i++)
        {
            if (at + 4 > b.Data.Length || b.I32(at) is var size && size < 0) return "";
            at += 4L + size;
        }
        if (at >= b.Data.Length) return "";
        return System.Text.Encoding.Latin1.GetString(b.Data, (int)at, b.Data.Length - (int)at);
    }

    static float Number(string text, string key, float otherwise = 0) => System.Text.RegularExpressions.Regex.Match(text, $"\"{key}\"\\s+\"(-?[0-9.]+)\"") is { Success: true } m
        && float.TryParse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture, out var v) && float.IsFinite(v) ? v : otherwise;

    static Vector3[] Hull(BinaryView b, long o, string what)
    {
        b.Check(o, 1, 16, "hull");
        long points = o + b.I32(o);
        int count = b.I16(o + 12);
        if (count is < 1) throw new InvalidDataException($"{what}: hull of {count} triangles");
        b.Check(o + 16, count, 16, "hull triangles");
        var t = new Vector3[count * 3];
        for (var i = 0; i < t.Length; i++)
        {
            var p = points + 16L * b.U16(o + 16 + 16L * (i / 3) + 4 + 4 * (i % 3));
            b.Check(p, 1, 16, "hull point");
            var v = b.Vec3(p);
            t[i] = new Vector3(v.X, v.Z, -v.Y) * UnitsPerMeter;
            if (!float.IsFinite(t[i].LengthSquared())) throw new InvalidDataException($"{what}: hull point isn't a number");
        }
        // Convex, so outside is away from the middle.
        var middle = t.Aggregate(Vector3.Zero, (s, p) => s + p) / t.Length;
        for (var i = 0; i < t.Length; i += 3)
            if (Vector3.Dot(Vector3.Cross(t[i + 1] - t[i], t[i + 2] - t[i]), t[i] - middle) < 0) (t[i + 1], t[i + 2]) = (t[i + 2], t[i + 1]);
        return t;
    }
}
