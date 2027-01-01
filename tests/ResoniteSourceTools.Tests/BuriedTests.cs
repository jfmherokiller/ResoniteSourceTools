using System.Numerics;
using SourceFormats;

/// <summary>d1_trainstation_04 (owner, 2026-12-31: "you fall through the map here"): a floor slab under thick walls with a narrow stairwell between them.</summary>
public class BuriedTests
{
    /// <summary>Solid above the floor everywhere but between <paramref name="from"/> and <paramref name="to"/>.</summary>
    static BspTree Walls(float from, float to)
    {
        BspLeaf Leaf(int contents) => new(contents, 0, 0, default, default, 0, 0);
        return new()
        {
            Planes = [new(Vector3.UnitX, from, 0), new(Vector3.UnitX, to, 0)], Nodes = [new(0, 1, -2), new(1, -2, -1)], Leaves = [Leaf(0), Leaf(BspLeaf.ContentsSolid)],
            LeafBrushes = [], Lights = [], Ambient = [], SkyFaces = [],
        };
    }
    static readonly Vector3[] Slab = [new(0, 0, 0), new(1000, 0, 0), new(1000, 200, 0), new(0, 200, 0)];

    [Theory]
    [InlineData(600, 640, false)]
    [InlineData(600, 604, false)]
    [InlineData(600, 600.0005f, true)]
    [InlineData(1100, 1200, true)]
    public void NarrowGapsAreFound(float from, float to, bool buried) => Assert.Equal(buried, BspCollision.IsBuried(Walls(from, to), Vector3.UnitZ, Slab));
}
