using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using SourceFormats;
using SourceFs;

/// <summary>Static (sprp v4-13) and detail (dprp v4) prop game lumps; installed-game cases return early when the game is missing.</summary>
public class StaticPropTests
{
    static readonly string Common = Environment.GetEnvironmentVariable("SOURCE_GAMES_DIR")
        ?? (OperatingSystem.IsWindows() ? @"E:\SteamLibrary\steamapps\common" : "/mnt/steamdrive/SteamLibrary/steamapps/common");

    static MountedFileSystem? Mount(string gameDir, string key)
    {
        var gi = Path.Combine(Common, gameDir, "gameinfo.txt");
        if (!File.Exists(gi)) return null;
        var info = GameInfo.Load(gi);
        return SearchPathResolver.Mount(info, Path.GetDirectoryName(info.GameInfoDirectory)!, GameProfiles.ByKey(key));
    }

    // Two models, three leaves, two props: prop 1 uses model 1, leaves 1..2, skin 3, flags 0x11 (fades + no shadow).
    static byte[] Sprp(int version, int stride)
    {
        var ms = new MemoryStream(); var w = new BinaryWriter(ms);
        w.Write(2);
        foreach (var name in new[] { "models/a.mdl", "models/props/b.mdl" }) { var b = new byte[128]; Encoding.ASCII.GetBytes(name).CopyTo(b, 0); w.Write(b); }
        w.Write(3);
        foreach (var leaf in new[] { 7, 8, 9 }) { if (version >= 12) w.Write(leaf); else w.Write((ushort)leaf); }
        w.Write(2);
        for (var i = 0; i < 2; i++)
        {
            var p = new byte[stride];
            var s = p.AsSpan();
            BinaryPrimitives.WriteSingleLittleEndian(s, 10f * i); BinaryPrimitives.WriteSingleLittleEndian(s[4..], 20f); BinaryPrimitives.WriteSingleLittleEndian(s[8..], 30f);
            BinaryPrimitives.WriteSingleLittleEndian(s[16..], 90f);                  // yaw
            BinaryPrimitives.WriteUInt16LittleEndian(s[24..], (ushort)i);            // model
            BinaryPrimitives.WriteUInt16LittleEndian(s[26..], (ushort)i);            // first leaf
            BinaryPrimitives.WriteUInt16LittleEndian(s[28..], (ushort)(i + 1));      // leaf count
            p[30] = 6;                                                               // SOLID_VPHYSICS
            if (version is 10 or 11) { p[31] = 0xBF; BinaryPrimitives.WriteUInt32LittleEndian(s[64..], 0x11); } // byte 31 is padding there
            else p[31] = 0x11;
            BinaryPrimitives.WriteInt32LittleEndian(s[32..], 3 * i);
            BinaryPrimitives.WriteSingleLittleEndian(s[40..], 1500f);
            if (version >= 5) BinaryPrimitives.WriteSingleLittleEndian(s[56..], 0.5f);
            if (version is 8 or 9 or 13) p[62] = 2;                                  // min GPU level
            if (version is 6 or 10 or 11) BinaryPrimitives.WriteUInt16LittleEndian(s[62..], 95); // max DX level
            var colorAt = version switch { 7 or 8 or 9 or 13 => 64, 11 => 72, _ => -1 };
            if (colorAt >= 0) BinaryPrimitives.WriteUInt32LittleEndian(s[colorAt..], 0xFF8040C0);
            if (version == 13)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(s[72..], 4);
                for (var k = 0; k < 3; k++) BinaryPrimitives.WriteSingleLittleEndian(s[(76 + 4 * k)..], 2f);
            }
            w.Write(p);
        }
        return ms.ToArray();
    }

    [Theory]
    [InlineData(4, 56)]
    [InlineData(5, 60)]
    [InlineData(6, 64)]
    [InlineData(7, 68)]
    [InlineData(8, 68)]
    [InlineData(9, 72)]
    [InlineData(10, 72)]
    [InlineData(11, 80)]
    [InlineData(13, 88)]
    public void ReadsEachPropLayout(int version, int stride)
    {
        var lump = StaticPropLump.Parse(Sprp(version, stride), version);
        Assert.Equal((stride, true), (lump.Stride, lump.KnownLayout));
        Assert.Equal(["models/a.mdl", "models/props/b.mdl"], lump.Models);
        Assert.Equal([7, 8, 9], lump.Leaves);
        var p = lump.Props[1];
        Assert.Equal("models/props/b.mdl", lump.ModelName(p));
        Assert.Equal((new Vector3(10, 20, 30), new Vector3(0, 90, 0)), (p.Origin, p.Angles));
        Assert.Equal((1, 2, StaticProp.SolidVPhysics, 0x11u, 3, 1500f), (p.FirstLeaf, p.LeafCount, p.Solid, p.Flags, p.Skin, p.FadeMaxDist));
        Assert.Equal(version >= 5 ? 0.5f : 1f, p.ForcedFadeScale);
        Assert.Equal(version is 6 or 10 or 11 ? (ushort)95 : (ushort)0, p.MaxDxLevel);
        Assert.Equal(version is 8 or 9 or 13 ? (byte)2 : (byte)0, p.MinGpuLevel);
        Assert.Equal(version is 7 or 8 or 9 or 11 or 13 ? ((byte)0xC0, (byte)0x40, (byte)0x80, (byte)0xFF) : ((byte)255, (byte)255, (byte)255, (byte)255), p.Color);
        Assert.Equal(version == 13 ? (new Vector3(2), 4u) : (Vector3.One, 0u), (p.Scale, p.FlagsEx));
        Assert.Empty(lump.Validate(bspLeafCount: 10, worldBounds: (new Vector3(-100), new Vector3(100))));
    }

    [Fact]
    public void StrideMustMatchTheVersion()
    {
        var e = Assert.Throws<InvalidDataException>(() => StaticPropLump.Parse(Sprp(9, 68), 9));
        Assert.Contains("version 9 should be 72", e.Message);
        Assert.Throws<InvalidDataException>(() => StaticPropLump.Parse(Sprp(9, 72)[..^1], 9)); // doesn't divide
    }

    [Fact]
    public void UnknownVersionKeepsTheSharedPrefix()
    {
        // A future version: stride derived from the lump (96), only the v4 prefix decoded, later fields left at defaults.
        var v14 = StaticPropLump.Parse(Sprp(13, 96), 14);
        Assert.Equal((96, false), (v14.Stride, v14.KnownLayout));
        Assert.Equal((new Vector3(10, 20, 30), 1, Vector3.One, 1f), (v14.Props[1].Origin, v14.Props[1].ModelIndex, v14.Props[1].Scale, v14.Props[1].ForcedFadeScale));
    }

    [Fact]
    public void ValidateReportsBrokenReferences()
    {
        var lump = StaticPropLump.Parse(Sprp(6, 64), 6);
        var broken = new StaticPropLump
        {
            Version = 6, Stride = 64, KnownLayout = true, Models = lump.Models, Leaves = lump.Leaves,
            Props = [lump.Props[0] with { ModelIndex = 5 }, lump.Props[1] with { FirstLeaf = 2, Origin = new Vector3(5000, 0, 0) },
                     lump.Props[1] with { LeafCount = 0, Origin = new Vector3(5000, 0, 0) }, lump.Props[1] with { Origin = new Vector3(0, 0, 40000) }],
        };
        var problems = broken.Validate(bspLeafCount: 8, worldBounds: (new Vector3(-100), new Vector3(100)));
        Assert.Contains(problems, p => p.StartsWith("prop 0: model 5 >= 2"));
        Assert.Contains(problems, p => p.StartsWith("prop 1: leaves 2+2 > 3"));
        Assert.DoesNotContain(problems, p => p.StartsWith("prop 1 (")); // outside the world but in leaves: allowed
        Assert.Contains(problems, p => p.StartsWith("prop 2 (") && p.Contains("outside the world bounds"));
        Assert.Contains(problems, p => p.StartsWith("prop 3 (") && p.Contains("past"));
        Assert.Contains(problems, p => p.StartsWith("leaf list 2: leaf 9 >= 8"));
    }

    [Fact]
    public void GameLumpDirectoryUsesFileOffsets()
    {
        var sprp = Sprp(6, 64);
        var dprp = Detail();
        const int lumpAt = 1000; // where the BSP would hold lump 35
        var dir = 4 + 2 * GameLumps.EntrySize;
        var data = new byte[dir + sprp.Length + dprp.Length];
        BinaryPrimitives.WriteInt32LittleEndian(data, 2);
        void Entry(int i, int id, int version, int at, int length)
        {
            var e = data.AsSpan(4 + i * GameLumps.EntrySize);
            BinaryPrimitives.WriteInt32LittleEndian(e, id); BinaryPrimitives.WriteUInt16LittleEndian(e[6..], (ushort)version);
            BinaryPrimitives.WriteInt32LittleEndian(e[8..], lumpAt + at); BinaryPrimitives.WriteInt32LittleEndian(e[12..], length);
        }
        Entry(0, GameLumps.StaticProps, 6, dir, sprp.Length);
        Entry(1, GameLumps.DetailProps, 4, dir + sprp.Length, dprp.Length);
        sprp.CopyTo(data, dir); dprp.CopyTo(data, dir + sprp.Length);

        var lumps = GameLumps.Parse(data, [lumpAt, 0]);
        Assert.Equal(["sprp", "dprp"], lumps.Entries.Select(e => e.Tag));
        Assert.Equal(lumpAt, lumps.BaseOffset);
        Assert.Equal(2, StaticPropLump.Read(lumps)!.Props.Length);
        var detail = DetailPropLump.Read(lumps)!;
        Assert.Equal((1, 1, 2), (detail.Models.Length, detail.Sprites.Length, detail.Objects.Length));
        Assert.Equal((0, 1, 1, 0.25f), (detail.Objects[1].DetailModel, detail.Objects[1].Type, detail.Objects[1].Leaf, detail.Objects[1].Scale));
        Assert.Empty(detail.Validate(bspLeafCount: 2));
        Assert.Throws<InvalidDataException>(() => GameLumps.Parse(data, [lumpAt + 4096]));
    }

    static byte[] Detail()
    {
        var ms = new MemoryStream(); var w = new BinaryWriter(ms);
        w.Write(1); var name = new byte[128]; Encoding.ASCII.GetBytes("models/grass.mdl").CopyTo(name, 0); w.Write(name);
        w.Write(1); for (var i = 0; i < 8; i++) w.Write(i * 0.125f);
        w.Write(2);
        for (var i = 0; i < 2; i++)
        {
            var o = new byte[DetailPropLump.ObjectStride];
            BinaryPrimitives.WriteUInt16LittleEndian(o.AsSpan(26), (ushort)i);
            o[44] = (byte)i;
            BinaryPrimitives.WriteSingleLittleEndian(o.AsSpan(48), 0.25f);
            w.Write(o);
        }
        return ms.ToArray();
    }

    // Done criterion: one map per sprp version decodes with every model index, leaf run and origin valid.
    [Theory]
    [InlineData("Half-Life 2/hl2", "hl2", "maps/intro.bsp", 19, 4, 56, 147, 49)]
    [InlineData("Half-Life 2/hl2", "hl2", "maps/d3_c17_02_camera.bsp", 20, 5, 60, 119, 51)]
    [InlineData("Half-Life 2/hl2", "hl2", "maps/background01.bsp", 20, 6, 64, 118, 33)]
    [InlineData("Half-Life 2/ep2", "ep2", "maps/ep2_outland_03.bsp", 20, 5, 60, 369, 72)] // track_1664_01 origin outside the world, in leaves
    [InlineData("Left 4 Dead 2/left4dead2", "l4d2", "maps/c5m1_waterfront_sndscape.bsp", 21, 8, 68, 2901, 361)]
    [InlineData("Left 4 Dead 2/left4dead2", "l4d2", "maps/c10m1_caves.bsp", 21, 9, 72, 648, 135)] // version-first lump_t
    [InlineData("Portal 2 Community Edition/p2ce", "p2ce", "maps/e1912.bsp", 21, 9, 72, 328, 44)] // LZMA game lumps
    [InlineData("infra/infra", "infra", "maps/infra_c10_m1_npp.bsp", 22, 9, 72, 5065, 661)]
    [InlineData("Black Mesa/bms", "bms", "maps/background01.bsp", 20, 11, 80, 157, 31)]
    [InlineData("Portal Revolution/revolution", "revolution", "maps/menu_act1.bsp", 25, 13, 88, 28, 19)]
    public void ReadsInstalledPropLumps(string gameDir, string profile, string map, int bspVersion, int sprpVersion, int stride, int props, int models)
    {
        using var fs = Mount(gameDir, profile);
        if (fs is null) return;
        var bsp = BspFile.Load(fs, map)!;
        Assert.Equal(bspVersion, bsp.Version);
        var lumps = GameLumps.Read(bsp);
        var sprp = StaticPropLump.Read(lumps)!;
        Assert.Equal((sprpVersion, stride, props, models), (sprp.Version, sprp.Stride, sprp.Props.Length, sprp.Models.Length));
        var world = BspModels.Parse(bsp.Lump(BspLumpId.Models))[0];
        Assert.Empty(sprp.Validate(StaticPropLump.BspLeafCount(bsp), (world.Mins, world.Maxs)));
        var dprp = DetailPropLump.Read(lumps);
        if (dprp is not null) Assert.Empty(dprp.Validate(StaticPropLump.BspLeafCount(bsp)));
    }

    // Done criterion: every map of these games parses with valid references. HL2's d2_coast_02.bsp ships as a 0-byte file.
    [Theory]
    [InlineData("infra/infra", "infra", 49, "9", "")]
    [InlineData("Portal Revolution/revolution", "revolution", 46, "13", "")]
    [InlineData("Black Mesa/bms", "bms", 110, "11", "")]
    [InlineData("Left 4 Dead 2/left4dead2", "l4d2", 62, "8,9", "")]
    [InlineData("Half-Life 2/hl2", "hl2", 79, "4,5,6", "maps/d2_coast_02.bsp")]
    public void EveryMapsPropsValidate(string gameDir, string profile, int maps, string sprpVersions, string skip)
    {
        using var fs = Mount(gameDir, profile);
        if (fs is null) return;
        var paths = fs.Enumerate("maps", "bsp").ToList();
        Assert.Equal(maps, paths.Count);
        var versions = sprpVersions.Split(',').Select(int.Parse).ToHashSet();
        foreach (var path in paths.Where(p => p != skip))
        {
            var bsp = BspFile.Load(fs, path)!;
            var lumps = GameLumps.Read(bsp);
            var sprp = StaticPropLump.Read(lumps)!;
            Assert.True(versions.Contains(sprp.Version), $"{path}: sprp v{sprp.Version}");
            var world = BspModels.Parse(bsp.Lump(BspLumpId.Models))[0];
            var leaves = StaticPropLump.BspLeafCount(bsp);
            Assert.NotNull(leaves);
            Assert.True(sprp.Validate(leaves, (world.Mins, world.Maxs)).Count == 0, path);
            Assert.True(DetailPropLump.Read(lumps)?.Validate(leaves) is null or { Count: 0 }, path);
        }
    }
}
