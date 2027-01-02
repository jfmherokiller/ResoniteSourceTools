using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using SourceFormats;
using SourceFs;

/// <summary>BSP geometry lumps per version (v19-25); installed-game cases return early when the game is missing.</summary>
public class BspGeometryTests
{
    static readonly string Common = Environment.GetEnvironmentVariable("SOURCE_GAMES_DIR")
        ?? (OperatingSystem.IsWindows() ? @"E:\SteamLibrary\steamapps\common" : "/mnt/steamdrive/SteamLibrary/steamapps/common");

    internal static MountedFileSystem? Mount(string gameDir, string key)
    {
        var gi = Path.Combine(Common, gameDir, "gameinfo.txt");
        if (!File.Exists(gi)) return null;
        var info = GameInfo.Load(gi);
        return SearchPathResolver.Mount(info, Path.GetDirectoryName(info.GameInfoDirectory)!, GameProfiles.ByKey(key));
    }

    // One quad on z = 0 facing +z, wound clockwise from above like vbsp; v20 = SDK layouts, v25 = Strata lump versions.
    // dispInfo/extra let BspDisplacementTests turn the quad into a displacement base face.
    // back: the quad faces -z instead, on vbsp's odd plane 1 (side 1), wound clockwise from below (0→3→2→1).
    internal static byte[] QuadBsp(int version, int dispInfo = -1, IReadOnlyDictionary<int, (int Version, byte[] Data)>? extra = null, bool back = false)
    {
        var strata = version >= 25;
        var lumps = new Dictionary<int, (int Version, byte[] Data)>();
        byte[] Pack(params object[] fields)
        {
            var ms = new MemoryStream(); var w = new BinaryWriter(ms);
            foreach (var f in fields)
                switch (f) { case int i: w.Write(i); break; case float x: w.Write(x); break; case short s: w.Write(s); break; case ushort u: w.Write(u); break; case byte b: w.Write(b); break; }
            return ms.ToArray();
        }
        byte[] Cat(params byte[][] parts) => parts.SelectMany(p => p).ToArray();
        lumps[BspLumpId.Planes] = (0, back ? Pack(0f, 0f, 1f, 0f, 2, 0f, 0f, -1f, 0f, 2) : Pack(0f, 0f, 1f, 0f, 2));
        lumps[BspLumpId.Vertices] = (0, Pack(0f, 0f, 0f, 0f, 64f, 0f, 64f, 64f, 0f, 64f, 0f, 0f));
        // Edge 0 is the unused dummy; the face walks 0→1→2→3 (clockwise seen from +z).
        int[][] edges = [[0, 0], [0, 1], [1, 2], [3, 2], [3, 0]];
        lumps[BspLumpId.Edges] = (strata ? 1 : 0, Cat(edges.Select(e => strata ? Pack(e[0], e[1]) : Pack((ushort)e[0], (ushort)e[1])).ToArray()));
        lumps[BspLumpId.SurfEdges] = (0, back ? Pack(-4, 3, -2, -1) : Pack(1, 2, -3, 4));
        var side = (byte)(back ? 1 : 0);
        lumps[BspLumpId.TexInfo] = (0, Pack(1f, 0f, 0f, 0f, 0f, 1f, 0f, 0f, 0.0625f, 0f, 0f, 0f, 0f, 0.0625f, 0f, 0f, 0, 0));
        lumps[BspLumpId.TexData] = (0, Pack(0.5f, 0.5f, 0.5f, 0, 64, 64, 64, 64));
        lumps[BspLumpId.TexDataStringData] = (0, Encoding.ASCII.GetBytes("DEV/DEV_MEASUREGENERIC01\0"));
        lumps[BspLumpId.TexDataStringTable] = (0, Pack(0));
        // Lit with style 0: one average colour (4 bytes) then 5x5 luxels.
        var face = strata
            ? Pack((int)side, side, (byte)0, (short)0, 0, 4, 0, dispInfo, -1, unchecked((int)0xFFFFFF00), 4, 4096f, 0, 0, 4, 4, 0, 0, 0, 0)
            : Pack((ushort)side, side, (byte)0, 0, (short)4, (short)0, (short)dispInfo, (short)-1, unchecked((int)0xFFFFFF00), 4, 4096f, 0, 0, 4, 4, 0, (ushort)0, (ushort)0, 0);
        lumps[BspLumpId.Faces] = (strata ? 2 : 1, face);
        lumps[BspLumpId.OriginalFaces] = (0, face);
        lumps[BspLumpId.Lighting] = (1, new byte[4 + 25 * 4]);
        lumps[BspLumpId.Models] = (0, Pack(0f, 0f, 0f, 64f, 64f, 0f, 0f, 0f, 0f, 0, 0, 1));
        lumps[BspLumpId.Brushes] = (0, Pack(0, 1, 1));
        lumps[BspLumpId.BrushSides] = (strata ? 1 : 0, strata ? Pack(0, 0, -1, (byte)0, (byte)0, (short)0) : Pack((ushort)0, (short)0, (short)-1, (short)0));
        lumps[BspLumpId.Entities] = (0, Encoding.ASCII.GetBytes("{\n\"classname\" \"worldspawn\"\n}\n\0"));
        foreach (var (id, l) in extra ?? new Dictionary<int, (int, byte[])>()) lumps[id] = l;

        var header = 8 + 64 * 16 + 4;
        var file = new byte[header + lumps.Values.Sum(l => (l.Data.Length + 3) & ~3)];
        Encoding.ASCII.GetBytes("VBSP").CopyTo(file, 0);
        BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(4), version);
        var ofs = header;
        foreach (var (id, (v, data)) in lumps)
        {
            var at = 8 + id * 16;
            BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(at), ofs);
            BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(at + 4), data.Length);
            BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(at + 8), v);
            data.CopyTo(file, ofs);
            ofs += (data.Length + 3) & ~3;
        }
        return file;
    }

    [Theory]
    [InlineData(20)]
    [InlineData(25)]
    public void ReadsEachFaceAndEdgeLayout(int version)
    {
        var g = BspGeometry.Read(BspFile.Read(new MemoryStream(QuadBsp(version))));
        Assert.Empty(g.Validate());
        Assert.Equal(version >= 25 ? (72, 8, 16) : (56, 4, 8), (g.Strides[BspLumpId.Faces], g.Strides[BspLumpId.Edges], g.Strides[BspLumpId.BrushSides]));
        var face = Assert.Single(g.Faces);
        Assert.Equal((4, 0, -1, 1, 4), (face.NumEdges, face.TexInfo, face.DispInfo, face.StyleCount, face.LightOffset));
        Assert.Equal([0, 1, 2, 3], g.FaceVertices(face));
        Assert.Equal([0, 1, 2, 0, 2, 3], g.TriangulateFace(face));
        Assert.Equal(25, g.LightSamples(face));
        Assert.Equal("DEV/DEV_MEASUREGENERIC01", g.TexDatas[0].Name);
        Assert.Equal(new Vector3(0, 0, 1), g.Planes[face.PlaneNum].Normal);
        Assert.True(g.IsDrawn(face));
    }

    [Fact]
    public void ValidateReportsBrokenReferences()
    {
        var bytes = QuadBsp(20);
        var g = BspGeometry.Read(BspFile.Read(new MemoryStream(bytes)));
        var broken = new BspGeometry
        {
            Version = g.Version, Planes = g.Planes, Vertices = g.Vertices, Edges = g.Edges, SurfEdges = [1, 2, -3, 9], Faces = g.Faces,
            FacesHdr = [], OriginalFaces = g.OriginalFaces, TexInfos = [g.TexInfos[0] with { TexData = 5 }], TexDatas = g.TexDatas,
            Models = g.Models, Brushes = g.Brushes, BrushSides = g.BrushSides, Primitives = [], PrimIndices = [], DispInfoCount = 0,
            LightingLdr = g.LightingLdr with { Data = new byte[8] }, LightingHdr = g.LightingHdr, Strides = g.Strides,
        };
        var problems = broken.Validate();
        Assert.Contains(problems, p => p.StartsWith("face → edge"));
        Assert.Contains(problems, p => p.StartsWith("surfedge → edge"));
        Assert.Contains(problems, p => p.StartsWith("texinfo → texdata"));
        Assert.Contains(problems, p => p.StartsWith("face light offset outside lump 8"));
    }

    // Done criterion: one map per branch loads with consistent cross-references; strides picked per file from lump versions.
    [Theory]
    [InlineData("Half-Life 2/hl2", "hl2", "maps/intro.bsp", 19, 5218, 0, 56, 4, 8, 0, true, false)]
    [InlineData("Half-Life 2/hl2", "hl2", "maps/background01.bsp", 20, 1811, 146, 56, 4, 8, 10, true, true)]
    [InlineData("Left 4 Dead 2/left4dead2", "l4d2", "maps/c1m1_hotel.bsp", 21, 10840, 1027, 56, 4, 8, 10, false, true)] // version-first lump_t
    [InlineData("Portal 2/portal2", "portal2", "maps/sp_a2_laser_intro.bsp", 21, 2342, 184, 56, 4, 8, 10, false, true)]
    [InlineData("Portal 2 Community Edition/p2ce", "p2ce", "maps/sp_a2_laser_intro.bsp", 21, 2342, 184, 56, 4, 8, 10, false, true)] // every lump LZMA
    [InlineData("infra/infra", "infra", "maps/infra_c1_m1_office.bsp", 22, 22769, 2676, 56, 4, 8, 16, false, true)] // 16-byte dprimitive_t
    [InlineData("infra/infra", "infra", "maps/infra_ee_cubes.bsp", 21, 32, 0, 56, 4, 8, 0, false, true)]
    [InlineData("Portal Revolution/revolution", "revolution", "maps/menu_act2.bsp", 25, 1361, 206, 72, 8, 16, 20, false, true)]
    public void LoadsSampleMaps(string gameDir, string key, string map, int version, int faces, int withPrims,
        int faceStride, int edgeStride, int sideStride, int primStride, bool ldr, bool hdr)
    {
        using var fs = Mount(gameDir, key);
        if (fs is null) return;
        var bsp = BspFile.Load(fs, map)!;
        var g = BspGeometry.Read(bsp);
        Assert.Equal(version, bsp.Version);
        Assert.Empty(g.Validate());
        Assert.Equal((faces, withPrims), (g.Faces.Length, g.Faces.Count(f => f.NumPrims > 0)));
        Assert.Equal((faceStride, edgeStride, sideStride, primStride),
            (g.Strides[BspLumpId.Faces], g.Strides[BspLumpId.Edges], g.Strides[BspLumpId.BrushSides], g.Strides.GetValueOrDefault(BspLumpId.Primitives)));
        Assert.Equal((ldr, hdr), (!g.LightingLdr.IsEmpty, !g.LightingHdr.IsEmpty));
        Assert.Equal(g.Models.Count, BspModels.Load(fs, map)!.Count);
        // Every primitive triangulates the face's own vertices; fans cover the rest.
        foreach (var f in g.Faces)
        {
            var tris = g.TriangulateFace(f);
            Assert.Equal(0, tris.Length % 3);
            Assert.All(tris, i => Assert.InRange(i, 0, f.NumEdges - 1));
        }
        var (litFaces, lighting) = g.LitFaces();
        Assert.Equal(hdr ? g.LightingHdr : g.LightingLdr, lighting);
        Assert.Equal(g.Faces.Length, litFaces.Length);
    }

    [Fact]
    public void EveryInfraMapLoads()
    {
        using var fs = Mount("infra/infra", "infra");
        if (fs is null) return;
        var maps = fs.Enumerate("maps", "bsp").ToList();
        Assert.Equal(49, maps.Count);
        var (faces, unlit) = (0, new List<string>());
        foreach (var map in maps) // one at a time: all of them together take 7 GB
        {
            var bsp = BspFile.Load(fs, map)!;
            var geometry = BspGeometry.Read(bsp);
            Assert.Empty(geometry.Validate());
            Assert.True(geometry.LightingLdr.IsEmpty, map); // HDR only
            faces += geometry.Faces.Length;
            if (geometry.LightingHdr.IsEmpty) unlit.Add(map);
            // v22's only layout change: 16-byte primitives (32-bit index ranges; office has 66,618 prim indices).
            if (geometry.Primitives.Length > 0) Assert.Equal((22, 16), (bsp.Version, geometry.Strides[BspLumpId.Primitives]));
        }
        Assert.Equal(709205, faces);
        Assert.Equal(["maps/infra_ee_binary.bsp"], unlit); // no lighting at all
    }

    [Fact]
    public void EveryRevolutionMapLoads()
    {
        using var fs = Mount("Portal Revolution/revolution", "revolution");
        if (fs is null) return;
        var (maps, faces, fixedUp) = (0, 0, 0);
        foreach (var map in fs.Enumerate("maps", "bsp")) // one at a time, for the memory
        {
            var geometry = BspGeometry.Read(BspFile.Load(fs, map)!);
            Assert.Empty(geometry.Validate());
            maps++;
            faces += geometry.Faces.Length;
            fixedUp += geometry.Faces.Count(f => f.NumPrims > 0);
        }
        Assert.Equal((46, 203971, 20621), (maps, faces, fixedUp));
    }

    [Fact]
    public void L4d2BrushLumpFileReplacesTheBspLump()
    {
        using var fs = Mount("Left 4 Dead 2/left4dead2", "l4d2");
        if (fs is null) return;
        var bsp = BspFile.Load(fs, "maps/c11m3_garage.bsp")!;
        Assert.Equal("maps/c11m3_garage_l_1.lmp", bsp.LumpFiles[BspLumpId.Brushes].Path);
        var g = BspGeometry.Read(bsp);
        Assert.Equal(3826, g.Brushes.Length);
        Assert.Empty(g.Validate());
    }

    // Spot-check export goes to a temp dir only and is deleted again (never committed).
    [Fact]
    public void WritesSpotCheckObj()
    {
        using var fs = Mount("Half-Life 2/hl2", "hl2");
        if (fs is null) return;
        var g = BspGeometry.Read(BspFile.Load(fs, "maps/background01.bsp")!);
        var path = Path.Combine(Path.GetTempPath(), $"bsp-{Guid.NewGuid():N}.obj");
        try
        {
            using (var w = new StreamWriter(path)) g.WriteObj(w);
            var lines = File.ReadAllLines(path);
            Assert.Equal(g.Vertices.Length, lines.Count(l => l.StartsWith("v ")));
            Assert.Equal(g.Models.Count, lines.Count(l => l.StartsWith("o ")));
            var drawn = Enumerable.Range(0, g.Models.Count).SelectMany(m => Enumerable.Range(g.Models[m].FirstFace, g.Models[m].NumFaces)).Where(i => g.IsDrawn(g.Faces[i]));
            Assert.Equal(drawn.Sum(i => g.TriangulateFace(g.Faces[i]).Length / 3), lines.Count(l => l.StartsWith("f ")));
        }
        finally { File.Delete(path); }
    }
}
