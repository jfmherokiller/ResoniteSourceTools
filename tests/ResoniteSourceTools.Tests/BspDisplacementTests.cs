using System.Numerics;
using SourceFormats;

/// <summary>Displacement lumps (26/33/48) and tessellation; installed-game cases return early when the game is missing.</summary>
public class BspDisplacementTests
{
    // Power 2 displacement on BspGeometryTests' 64x64 quad (corners 0,0 / 0,64 / 64,64 / 64,0, clockwise from +z).
    // Start position sits at corner 2 (64,64), post k rises k units along +z with alpha 10k; post 24 overshoots 255 like Hammer paint can.
    internal static byte[] DispBsp(int version)
    {
        var strata = version >= 25;
        var info = new byte[strata ? 232 : 176];
        var w = new BinaryWriter(new MemoryStream(info));
        w.Write(64f); w.Write(64f); w.Write(0f); // startPosition
        w.Write(0); w.Write(0); w.Write(2); w.Write(0); w.Write(0f); w.Write(1); // vert start, tri start, power, minTess, smoothing, contents
        if (strata) w.Write(0); else { w.Write((ushort)0); w.Write((ushort)0); } // m_iMapFace (+ pad in v0)
        var verts = new MemoryStream();
        var vw = new BinaryWriter(verts);
        for (var k = 0; k < 25; k++) { vw.Write(0f); vw.Write(0f); vw.Write(1f); vw.Write((float)k); vw.Write(k == 24 ? 300f : 10f * k); }
        var tris = new MemoryStream();
        var tw = new BinaryWriter(tris);
        for (var t = 0; t < 32; t++) tw.Write((ushort)(t % 2 == 0 ? BspDispTriTag.Surface | BspDispTriTag.Walkable : BspDispTriTag.Surface));
        return BspGeometryTests.QuadBsp(version, 0, new Dictionary<int, (int, byte[])>
        {
            [BspLumpId.DispInfo] = (strata ? 1 : 0, info), [BspLumpId.DispVerts] = (0, verts.ToArray()), [BspLumpId.DispTris] = (0, tris.ToArray()),
        });
    }

    [Theory]
    [InlineData(20, 176)]
    [InlineData(25, 232)]
    public void TessellatesPowerTwoGrid(int version, int infoStride)
    {
        var bsp = BspFile.Read(new MemoryStream(DispBsp(version)));
        var g = BspGeometry.Read(bsp);
        var d = BspDisplacements.Read(bsp);
        Assert.Empty(g.Validate());
        Assert.Empty(d.Validate(g));
        Assert.Equal(infoStride, d.Strides[BspLumpId.DispInfo]);
        var info = Assert.Single(d.Infos);
        Assert.Equal((2, 5, 25, 32, 0, 1), (info.Power, info.Resolution, info.VertexCount, info.TriangleCount, info.MapFace, info.Contents));
        Assert.False(g.IsDrawn(g.Faces[0])); // the base face is replaced by the displacement

        var s = d.Tessellate(g, 0);
        // Corner 0 is the base corner nearest the start position; rows walk toward corner 1, columns toward the 3→2 edge.
        Assert.Equal([new(64, 64, 0), new(64, 0, 0), new(0, 0, 0), new(0, 64, 0)], s.Corners);
        for (var i = 0; i < 5; i++)
            for (var j = 0; j < 5; j++)
            {
                var k = i * 5 + j;
                Assert.Equal(new Vector3(64 - 16 * j, 64 - 16 * i, 0), s.FlatPositions[k]);
                Assert.Equal(s.FlatPositions[k] + new Vector3(0, 0, k), s.Positions[k]);
            }
        Assert.Equal(10f / 255, s.Alphas[1], 5);
        Assert.Equal(1f, s.Alphas[24]); // clamped
        Assert.Equal((new Vector3(0, 0, 0), new Vector3(64, 64, 24)), s.Bounds());
        Assert.Equal(96, s.Indices.Length);
        // builddisp.cpp GenerateCollisionSurface: even posts BLtoTR, odd posts TLtoBR.
        Assert.Equal([0, 5, 6, 0, 6, 1, 1, 6, 2, 2, 6, 7], s.Indices[..12]);
        for (var t = 0; t < s.Indices.Length; t += 3)
        {
            Vector3 a = s.FlatPositions[s.Indices[t]], b = s.FlatPositions[s.Indices[t + 1]], c = s.FlatPositions[s.Indices[t + 2]];
            Assert.True(Vector3.Cross(b - a, c - a).Z < 0, $"triangle {t / 3} not clockwise from +z");
        }
        Assert.Equal(BspDispTriTag.Surface | BspDispTriTag.Walkable, s.TriTags[0]);
        Assert.Equal(32, s.TriTags.Length);

        // Spot-check OBJ: the base face is skipped, the displacement follows as object "disp" (written to memory only).
        var obj = new StringWriter();
        g.WriteObj(obj, displacements: d);
        var lines = obj.ToString().Split('\n');
        Assert.Contains("o disp", lines.Select(l => l.TrimEnd()));
        Assert.Equal((4 + 25, 32), (lines.Count(l => l.StartsWith("v ")), lines.Count(l => l.StartsWith("f "))));
    }

    [Fact]
    public void ValidateReportsBrokenDisplacements()
    {
        var bsp = BspFile.Read(new MemoryStream(DispBsp(20)));
        var g = BspGeometry.Read(bsp);
        var d = BspDisplacements.Read(bsp);
        var broken = new BspDisplacements
        {
            Infos = [d.Infos[0] with { DispVertStart = 3 }, d.Infos[0] with { Power = 5 }], Verts = d.Verts[..20], TriTags = d.TriTags, Strides = d.Strides,
        };
        var problems = broken.Validate(g);
        Assert.Contains(problems, p => p.StartsWith("power outside 2-4"));
        Assert.Contains(problems, p => p.StartsWith("disp verts not contiguous"));
        Assert.Contains(problems, p => p.StartsWith("face → dispinfo back-link")); // the second info claims face 0 too
        Assert.Throws<InvalidDataException>(() => broken.Tessellate(g, 0));
        Assert.Throws<InvalidDataException>(() => broken.Tessellate(g, 1));
        Assert.Throws<InvalidDataException>(() => new BspDisplacements { Infos = d.Infos, Verts = d.Verts[..20], TriTags = d.TriTags, Strides = d.Strides }.Tessellate(g, 0));
    }

    // Done criterion: one displacement map per branch tessellates with vertex/triangle counts that fill DISP_VERTS/DISP_TRIS exactly.
    [Theory]
    [InlineData("Half-Life 2/hl2", "hl2", "maps/d2_coast_01.bsp", 20, 176, 211, "2:171 3:40", 7515, 10592, -14378, -13312, -3040, 8160, 3307, 2452)]
    [InlineData("Left 4 Dead 2/left4dead2", "l4d2", "maps/c2m1_highway.bsp", 21, 176, 326, "2:236 3:89 4:1", 13398, 19456, -3648, -4096, -7427, 13312, 10752, -358)]
    [InlineData("Portal 2/portal2", "portal2", "maps/sp_a4_finale4.bsp", 21, 176, 43, "2:8 4:35", 10315, 18176, -5120, -800, -493, 1024, 4320, -2)]
    [InlineData("infra/infra", "infra", "maps/infra_c2_m2_reserve2.bsp", 22, 176, 566, "2:4 3:541 4:21", 49990, 80128, -7304, -3654, -3583, 3664, 9632, 36)]
    [InlineData("Portal Revolution/revolution", "revolution", "maps/menu_act2.bsp", 25, 232, 9, "3:9", 729, 1152, 192, 1632, -135, 576, 2272, 192)] // Strata dispinfo v1
    public void TessellatesSampleMaps(string gameDir, string key, string map, int version, int infoStride, int count, string powers, int verts, int tris,
        float minX, float minY, float minZ, float maxX, float maxY, float maxZ)
    {
        using var fs = BspGeometryTests.Mount(gameDir, key);
        if (fs is null) return;
        var bsp = BspFile.Load(fs, map)!;
        var g = BspGeometry.Read(bsp);
        var d = BspDisplacements.Read(bsp);
        Assert.Equal(version, bsp.Version);
        Assert.Empty(d.Validate(g));
        Assert.Equal((infoStride, count), (d.Strides[BspLumpId.DispInfo], d.Infos.Length));
        var surfaces = Enumerable.Range(0, count).Select(i => d.Tessellate(g, i)).ToList();
        Assert.Equal(powers, string.Join(" ", surfaces.GroupBy(s => s.Info.Power).OrderBy(p => p.Key).Select(p => $"{p.Key}:{p.Count()}")));
        Assert.Equal((verts, tris), (surfaces.Sum(s => s.Positions.Length), surfaces.Sum(s => s.Indices.Length / 3)));
        Assert.Equal((verts, tris), (d.Verts.Length, d.TriTags.Length));
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        foreach (var s in surfaces)
        {
            var (a, b) = s.Bounds();
            min = Vector3.Min(min, a); max = Vector3.Max(max, b);
            Assert.All(s.Alphas, x => Assert.InRange(x, 0f, 1f));
            // Clockwise from the base face front on the flat grid, like brush faces.
            var normal = g.Planes[g.Faces[s.Info.MapFace].PlaneNum].Normal;
            for (var t = 0; t < s.Indices.Length; t += 3)
            {
                Vector3 p0 = s.FlatPositions[s.Indices[t]], p1 = s.FlatPositions[s.Indices[t + 1]], p2 = s.FlatPositions[s.Indices[t + 2]];
                Assert.True(Vector3.Dot(Vector3.Cross(p1 - p0, p2 - p0), normal) < 0);
            }
        }
        float[] expected = [minX, minY, minZ, maxX, maxY, maxZ], actual = [min.X, min.Y, min.Z, max.X, max.Y, max.Z];
        for (var i = 0; i < 6; i++) Assert.InRange(actual[i], expected[i] - 0.5f, expected[i] + 0.5f);
    }

    [Fact]
    public void EveryInfraDisplacementTessellates()
    {
        using var fs = BspGeometryTests.Mount("infra/infra", "infra");
        if (fs is null) return;
        int maps = 0, disps = 0;
        long verts = 0;
        foreach (var map in fs.Enumerate("maps", "bsp"))
        {
            var bsp = BspFile.Load(fs, map)!;
            var g = BspGeometry.Read(bsp);
            var d = BspDisplacements.Read(bsp);
            Assert.Empty(d.Validate(g));
            if (d.Infos.Length == 0) continue;
            maps++;
            disps += d.Infos.Length;
            for (var i = 0; i < d.Infos.Length; i++) verts += d.Tessellate(g, i).Positions.Length;
        }
        Assert.Equal((46, 13095, 1002095L), (maps, disps, verts));
    }
}
