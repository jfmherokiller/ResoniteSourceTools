using System.Buffers.Binary;
using System.Numerics;

namespace SourceFormats;

/// <param name="Type">0 any, 1 deleted, 2 ground, 3 air, 4 climb, 5 water (NodeType_e).</param>
/// <param name="Editor">The 'nodeid' of its info_node.</param>
public readonly record struct GraphNode(Vector3 Position, float Yaw, byte Type, int Zone, int Editor);

/// <param name="Walk">How a person may go from one to the other: 1 on foot, 2 jumping, 4 flying, 8 climbing.</param>
/// <param name="Fly">The same for something small in the air, such as a scanner.</param>
public readonly record struct GraphLink(int From, int To, byte Walk, byte Fly);

/// <summary>
/// maps/graphs/&lt;map&gt;.ain, the node graph the engine works out for its people from a map's info_node entities (ai_networkmanager.cpp, SaveNetworkGraph): which points they can walk, jump,
/// climb or fly between. How many body sizes it was made for differs between games (Half-Life 2 has 10, Black Mesa 15) and isn't in the file, so it's found by what makes the file
/// come out even. Black Mesa's version 38 has one more
/// number after the revision, 147456 in all of its 109 maps.
/// </summary>
public sealed record NodeGraph(int Version, int MapRevision, int Hulls, GraphNode[] Nodes, GraphLink[] Links)
{
    public const byte Ground = 2, Air = 3;
    const int MostNodes = 16384;
    const int Human = 0, Scanner = 1; // Hull_t

    public static string PathOf(string map) => $"maps/graphs/{map}.ain";

    /// <exception cref="InvalidDataException">It isn't one, or of a kind not known.</exception>
    public static NodeGraph Read(ReadOnlySpan<byte> d)
    {
        if (d.Length < 16) throw new InvalidDataException("node graph: too short");
        if (d.StartsWith("Ver"u8)) throw new InvalidDataException("node graph: the old text format");
        int version = Int(d, 0), revision = Int(d, 4);
        foreach (var head in new[] { 12, 16 })
            foreach (var hulls in Enumerable.Range(1, 32).OrderBy(h => Math.Abs(h - 10)))
                if (Try(d, version, revision, head, hulls) is { } graph) return graph;
        throw new InvalidDataException($"node graph: version {version}, {d.Length} bytes don't add up ({Int(d, 8)}, {Int(d, 12)})");
    }

    static NodeGraph? Try(ReadOnlySpan<byte> d, int version, int revision, int head, int hulls)
    {
        if (Int(d, head - 4) is < 0 or > MostNodes || head > d.Length) return null;
        var count = Int(d, head - 4);
        long node = 16 + 4 * hulls + 1 + 2 + 2, link = 4 + hulls, at = head + node * count;
        if (at + 4 > d.Length) return null;
        var links = Int(d, (int)at);
        if (links < 0 || at + 4 + link * links + 4L * count != d.Length) return null;
        var nodes = new GraphNode[count];
        for (var i = 0; i < count; i++)
        {
            var o = head + (int)node * i;
            var p = new Vector3(Float(d, o), Float(d, o + 4), Float(d, o + 8));
            var type = d[o + 16 + 4 * hulls];
            if (!float.IsFinite(p.X + p.Y + p.Z) || type > 5) return null;
            // Up or down to where a person stands there.
            if (type == Ground && Float(d, o + 16) is var lift && MathF.Abs(lift) < 256) p.Z += lift;
            nodes[i] = new(p, Float(d, o + 12), type, BinaryPrimitives.ReadInt16LittleEndian(d[(o + 16 + 4 * hulls + 3)..]), Int(d, (int)(at + 4 + link * links + 4L * i)));
        }
        var found = new GraphLink[links];
        for (var i = 0; i < links; i++)
        {
            var o = (int)(at + 4 + link * i);
            int from = BinaryPrimitives.ReadInt16LittleEndian(d[o..]), to = BinaryPrimitives.ReadInt16LittleEndian(d[(o + 2)..]);
            if ((uint)from >= (uint)count || (uint)to >= (uint)count) return null;
            found[i] = new(from, to, d[o + 4 + Human], hulls > Scanner ? d[o + 4 + Scanner] : (byte)0);
        }
        return new(version, revision, hulls, nodes, found);
    }

    static int Int(ReadOnlySpan<byte> d, int o) => BinaryPrimitives.ReadInt32LittleEndian(d[o..]);
    static float Float(ReadOnlySpan<byte> d, int o) => BinaryPrimitives.ReadSingleLittleEndian(d[o..]);
}
