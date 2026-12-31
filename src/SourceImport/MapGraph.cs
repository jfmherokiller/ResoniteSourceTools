using System.Numerics;
using SourceFormats;
using SourceFs;
using SourceGltf;

namespace SourceImport;

/// <summary>What <see cref="MapLogic"/> keeps of the game's node graph.</summary>
/// <param name="Stops">x, y, z of every node people stand on.</param>
/// <param name="Ways">Pairs of stops with a way on foot.</param>
/// <param name="Air">x, y, z of every node in the air.</param>
/// <param name="Flights">Pairs of those with a way through the air.</param>
public sealed record MapGraph(float[] Stops, int[] Ways, float[] Air, int[] Flights)
{
    public static readonly MapGraph None = new([], [], [], []);

    /// <summary>Reads maps/graphs/&lt;map&gt;.ain when the game has one; <see cref="None"/> = work the ways out from the walls.</summary>
    public static MapGraph Read(MountedFileSystem fs, string map, int revision, GapList gaps, out string? note)
    {
        note = null;
        var path = NodeGraph.PathOf(map);
        foreach (var mesh in new[] { $"maps/{map}.nav" })
            if (fs.Find(mesh) is not null) gaps.Add("navigation", "a .nav file", $"{map}: areas for bots; not used, since the game's own people go by the node graph", mesh);
        using var file = fs.Open(path);
        if (file is null) { note = "no node graph; ways are worked out from the walls"; return None; }
        using var data = new MemoryStream();
        file.CopyTo(data);
        try
        {
            var g = NodeGraph.Read(data.ToArray());
            var (ground, stops) = Pick(g, NodeGraph.Ground);
            var (air, sky) = Pick(g, NodeGraph.Air);
            int[] Links(Dictionary<int, int> of, Func<GraphLink, bool> can) => [.. g.Links.Where(l => can(l) && of.ContainsKey(l.From) && of.ContainsKey(l.To)).SelectMany(l => new[] { of[l.From], of[l.To] })];
            var made = new MapGraph(stops, Links(ground, l => (l.Walk & 1) != 0), sky, Links(air, l => (l.Fly & 4) != 0));
            // The engine throws an older one away and makes a new one, but not Half-Life 2's own. A way that isn't there any more is checked against the walls anyway.
            note = $"node graph version {g.Version}, {g.Hulls} body sizes{(g.MapRevision == revision ? "" : $", made for revision {g.MapRevision} of the map instead of {revision}")}: {ground.Count} places to stand and {made.Ways.Length / 2} ways, {air.Count} in the air and {made.Flights.Length / 2} ways";
            return made;
        }
        catch (InvalidDataException e)
        {
            note = $"{path}: {e.Message}";
            gaps.Add("navigation", "node graph that can't be read", e.Message, path);
            return None;
        }

        static (Dictionary<int, int> Of, float[] At) Pick(NodeGraph g, byte type)
        {
            var of = new Dictionary<int, int>();
            var at = new List<float>();
            for (var i = 0; i < g.Nodes.Length; i++)
                if (g.Nodes[i].Type == type) { of[i] = of.Count; at.AddRange([g.Nodes[i].Position.X, g.Nodes[i].Position.Y, g.Nodes[i].Position.Z]); }
            return (of, [.. at]);
        }
    }
}
