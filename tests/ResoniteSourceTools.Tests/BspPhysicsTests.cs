using System.Text;
using SourceFormats;

/// <summary>How heavy the map says its brush models are (LUMP_PHYSCOLLIDE).</summary>
public sealed class BspPhysicsTests
{
    static byte[] Entry(int model, int shapes, string text) => [.. new[] { model, shapes, text.Length, 1 }.SelectMany(BitConverter.GetBytes), .. new byte[shapes], .. Encoding.ASCII.GetBytes(text)];

    static Dictionary<int, float> Read(params byte[][] entries)
    {
        // The lump goes at the end of a small map; its place is entry 29 of the header.
        var map = MapWorldTests.World(MapWorldTests.Worldspawn);
        byte[] lump = [.. entries.SelectMany(e => e)], bsp = [.. map, .. lump];
        BitConverter.GetBytes(map.Length).CopyTo(bsp, 8 + 29 * 16);
        BitConverter.GetBytes(lump.Length).CopyTo(bsp, 12 + 29 * 16);
        return BspPhysics.Masses(BspFile.Read(new MemoryStream(bsp)));
    }

    [Fact]
    public void ReadsWeights()
    {
        // As d1_trainstation_01 has its turnstile.
        var end = Entry(-1, 0, "");
        var m = Read(Entry(0, 7, "staticsolid {\n\"index\" \"0\"\n}\n\0"), Entry(61, 12, "solid {\n\"index\" \"0\"\n\"mass\" \"35.188103\"\n\"surfaceprop\" \"metal\"\n}\n\0"), end, Entry(5, 0, "\"mass\" \"9\""));
        Assert.Equal(35.188103f, Assert.Single(m).Value);
        Assert.Equal(61, m.Keys.Single());
    }

    [Fact]
    public void StopsAtBrokenEntries() => Assert.Equal([3], Read(Entry(3, 4, "\"mass\" \"2\""), [.. new[] { 4, 1 << 30, 10, 1 }.SelectMany(BitConverter.GetBytes)]).Keys);
}
