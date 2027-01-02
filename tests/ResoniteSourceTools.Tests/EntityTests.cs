using System.Text;
using SharpCompress.Compressors.LZMA;
using SourceEntities;
using SourceFormats;
using SourceFs;

/// <summary>Entity lump parsing and the I/O graph; installed-game cases return early when the game is missing.</summary>
public class EntityTests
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

    const char Esc = EntityConnection.Escape;

    [Fact]
    public void KeepsDuplicateKeysInOrder()
    {
        var lump = EntityLump.Parse("""
            {
            "classname" "worldspawn"
            }
            // comment line
            {
            "targetname" "relay1"
            "OnTrigger" "door1,Open,,0,-1"
            "OnTrigger" "door1,Close,,5,1"
            "Speed" "10"
            "speed" "20"
            "classname" "logic_relay"
            }
            """);
        Assert.Empty(lump.Warnings);
        Assert.Equal(2, lump.Entities.Count);
        var relay = lump.Entities[1];
        Assert.Equal(["targetname", "OnTrigger", "OnTrigger", "Speed", "speed", "classname"], relay.KeyValues.Select(k => k.Key));
        Assert.Equal("20", relay.Get("SPEED")); // last wins, case-insensitive
        Assert.Equal(["10", "20"], relay.GetAll("speed"));
        Assert.Equal(["Open", "Close"], relay.Outputs.Select(o => o.Input));
        Assert.Equal((5f, 1), (relay.Outputs[1].Delay, relay.Outputs[1].TimesToFire));
        Assert.True(relay.Outputs[1].FiresOnce);
    }

    [Fact]
    public void TokenizesLikeTheEngine()
    {
        // Unquoted tokens, braces glued to tokens, trailing spaces in key names, a value holding "//".
        var lump = EntityLump.Parse("{classname info_target\n\"origin \" \"1 2 3\"\"url\" \"http://x\"}{\"classname\" \"a\"}");
        Assert.Equal(2, lump.Entities.Count);
        var e = lump.Entities[0];
        Assert.Equal("info_target", e.ClassName);
        Assert.True(e.TryGetVector("origin", out var o));
        Assert.Equal(new System.Numerics.Vector3(1, 2, 3), o);
        Assert.Equal("http://x", e.Get("url"));
    }

    [Fact]
    public void ToleratesWhatTheEngineTolerates()
    {
        var lump = EntityLump.Parse("{\"classname\" \"a\"}\n{\"classname\" \"b\"\n\"x\" ");
        Assert.Equal(["a", "b"], lump.Entities.Select(e => e.ClassName));
        Assert.Contains(lump.Warnings, w => w.Contains("EOF without closing brace"));
        Assert.Throws<InvalidDataException>(() => EntityLump.Parse("{\"classname\" \"a\"} junk"));
    }

    [Fact]
    public void ParsesBothSeparators()
    {
        var lump = EntityLump.Parse(
            "{\"classname\" \"logic_relay\"\n" +
            $"\"OnTrigger\" \"tgt{Esc}RunScriptCode{Esc}Foo(1, 2){Esc}0.5{Esc}0\"\n" +
            "\"OnTrigger\" \"tgt,,,,\"\n" +
            "\"_OnTrigger\" \"disabled,Kill,,0,-1\"\n" +
            "\"//OnTrigger\" \"disabled,Kill,,0,-1\"\n" +
            "\"OnUser1\" \"short,Color,1\"\n" +
            "\"model\" \"a,b\"\n}");
        var outs = lump.Entities[0].Outputs;
        Assert.Equal(3, outs.Count);
        Assert.Equal(("tgt", "RunScriptCode", "Foo(1, 2)", 0.5f, EntityConnection.FireAlways, Esc),
            (outs[0].Target, outs[0].Input, outs[0].Parameter, outs[0].Delay, outs[0].TimesToFire, outs[0].Separator));
        Assert.Equal(("Use", 0f, -1, ','), (outs[1].Input, outs[1].Delay, outs[1].TimesToFire, outs[1].Separator)); // engine defaults
        Assert.Equal(("short", "Color", "1"), (outs[2].Target, outs[2].Input, outs[2].Parameter));
        Assert.Single(lump.Warnings, w => w.Contains("OnUser1"));
    }

    [Theory]
    [InlineData("", TargetKind.Empty)]
    [InlineData("door1", TargetKind.Name)]
    [InlineData("door*", TargetKind.Wildcard)]
    [InlineData("!activator", TargetKind.Activator)]
    [InlineData("!Activator", TargetKind.Activator)] // FStrEq is stricmp
    [InlineData("!caller", TargetKind.Caller)]
    [InlineData("!self", TargetKind.Self)]
    [InlineData("!player", TargetKind.Player)]
    [InlineData("!player_blue", TargetKind.Player)]
    [InlineData("!zoey", TargetKind.Player)]
    [InlineData("!picker", TargetKind.Picker)]
    [InlineData("!speechtarget", TargetKind.Context)]
    [InlineData("!npc_human_grunt", TargetKind.UnknownProcedural)]
    public void ClassifiesTargets(string target, TargetKind kind) => Assert.Equal(kind, EntityTarget.Classify(target).Kind);

    [Theory]
    [InlineData("door*", "Door_1", true)]
    [InlineData("door*", "doo", false)]
    [InlineData("a*b", "axyz", true)] // only the prefix before the first '*' counts
    [InlineData("DOOR1", "door1", true)]
    [InlineData("door1", "door12", false)]
    [InlineData("*", null, true)]
    [InlineData("x", null, false)]
    public void MatchesNamesLikeTheEngine(string query, string? name, bool match) => Assert.Equal(match, EntityTarget.NamesMatch(query, name));

    [Fact]
    public void ResolvesTargetsByNameWildcardAndClassname()
    {
        var lump = EntityLump.Parse(
            "{\"classname\" \"worldspawn\"}\n" +
            "{\"classname\" \"func_door\"\"targetname\" \"door_a\"}\n" +
            "{\"classname\" \"func_door\"\"targetname\" \"Door_b\"}\n" +
            "{\"classname\" \"ambient_generic\"}\n" +
            "{\"classname\" \"logic_relay\"\"targetname\" \"r\"\n" +
            "\"OnTrigger\" \"door*,Open,,0,-1\"\n\"OnTrigger\" \"ambient_generic,PlaySound,,0,-1\"\n\"OnTrigger\" \"!self,Disable,,0,1\"\n" +
            "\"OnTrigger\" \"!activator,Kill,,0,-1\"\n\"OnTrigger\" \"player,SetHealth,1,0,-1\"\n\"OnTrigger\" \"gone,Open,,0,-1\"\n\"OnTrigger\" \"DOOR_A,Close,,1,-1\"}");
        var graph = new IoGraph(lump);
        var e = graph.Edges;
        Assert.Equal(7, e.Count);
        Assert.Equal((TargetResolution.ByName, 2), (e[0].Resolution, e[0].Targets.Count));
        Assert.Equal((TargetResolution.ByClassname, "ambient_generic"), (e[1].Resolution, e[1].Targets.Single().ClassName));
        Assert.Equal((TargetResolution.Self, "r"), (e[2].Resolution, e[2].Targets.Single().TargetName));
        Assert.Equal(TargetResolution.Runtime, e[3].Resolution);
        Assert.Equal(TargetResolution.Runtime, e[4].Resolution); // "player" classname exists only at runtime
        Assert.Equal(TargetResolution.Unresolved, e[5].Resolution);
        Assert.Equal("door_a", e[6].Targets.Single().TargetName);
        Assert.Equal("gone", graph.Unresolved.Single().Connection.Target);
        var doorA = lump.Entities[1];
        Assert.Equal(["Open", "Close"], graph.Incoming(doorA).Select(x => x.Connection.Input));
        Assert.Equal(7, graph.Outgoing(lump.Entities[4]).Count);
    }

    // A minimal VBSP: header, then the entity lump at 1036.
    static byte[] Bsp(byte[] lump0, int version, bool versionFirst, int fourCC = 0)
    {
        var ms = new MemoryStream();
        var w = new BinaryWriter(ms);
        w.Write("VBSP"u8);
        w.Write(version);
        for (var i = 0; i < BspProbe.LumpCount; i++)
        {
            int ofs = i == 0 ? 1036 : 0, len = i == 0 ? lump0.Length : 0;
            if (versionFirst) { w.Write(0); w.Write(ofs); w.Write(len); }
            else { w.Write(ofs); w.Write(len); w.Write(0); }
            w.Write(i == 0 ? fourCC : 0);
        }
        w.Write(1); // map revision
        w.Write(lump0);
        return ms.ToArray();
    }

    const string TwoEntities = "{\n\"classname\" \"worldspawn\"\n}\n{\n\"classname\" \"info_target\"\n\"targetname\" \"t\"\n}\n\0";

    [Theory]
    [InlineData(20, false)]
    [InlineData(21, true)] // L4D2 version-first lump_t
    [InlineData(25, false)]
    public void ReadsTheLumpForEachLayout(int version, bool versionFirst)
    {
        using var s = new MemoryStream(Bsp(Encoding.ASCII.GetBytes(TwoEntities), version, versionFirst));
        var lump = EntityLump.Read(s);
        Assert.Equal(versionFirst ? BspLumpLayout.VersionFirst : BspLumpLayout.Standard, lump.Bsp!.Layout);
        Assert.Equal(["worldspawn", "info_target"], lump.Entities.Select(e => e.ClassName));
    }

    [Fact]
    public void DecompressesValveLzmaLumps()
    {
        var text = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat(TwoEntities.TrimEnd('\0'), 50)) + "\0");
        var packed = new MemoryStream();
        byte[] props;
        using (var enc = LzmaStream.Create(new LzmaEncoderProperties(), false, packed))
        {
            props = enc.Properties;
            enc.Write(text);
        }
        var body = packed.ToArray();
        var lump = new MemoryStream();
        var w = new BinaryWriter(lump);
        w.Write("LZMA"u8); w.Write(text.Length); w.Write(body.Length); w.Write(props); w.Write(body);
        using var s = new MemoryStream(Bsp(lump.ToArray(), 21, false, fourCC: text.Length));
        Assert.Equal(100, EntityLump.Read(s).Entities.Count);
        Assert.Throws<InvalidDataException>(() => BspLumps.Decompress(lump.ToArray().AsSpan(0, 10), text.Length));
    }

    // Done criterion of the SourceEntities task: every INFRA map in pak02_dir.vpk parses cleanly (docs/infra-port.md inventory).
    [Fact]
    public void ParsesEveryInfraMap()
    {
        using var fs = Mount("infra/infra", "infra");
        if (fs is null) return;
        var maps = fs.Enumerate("maps", "bsp").ToList();
        Assert.Equal(49, maps.Count);
        Assert.All(maps, m => Assert.EndsWith("pak02_dir.vpk", fs.Find(m)!.Provider.Name));
        var lumps = maps.Select(m => EntityLump.Load(fs, m)!).ToList();
        Assert.All(lumps, l => Assert.Empty(l.Warnings));
        Assert.Equal(76512, lumps.Sum(l => l.Entities.Count));
        Assert.Equal(161, lumps.SelectMany(l => l.Entities).Select(e => e.Get("classname")).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        var graphs = lumps.Select(l => new IoGraph(l)).ToList();
        Assert.Equal(39618, graphs.Sum(g => g.Edges.Count));
        Assert.All(graphs.SelectMany(g => g.Edges), e => Assert.Equal(Esc, e.Connection.Separator));
        Assert.Equal(612, graphs.Sum(g => g.Unresolved.Count()));
        Assert.Equal(48, lumps.Count(l => l.Bsp!.Version == 22));
    }

    // One map per branch: separator, lump_t layout, LZMA and lump-file overrides.
    [Theory]
    [InlineData("Half-Life 2/hl2", "hl2", "maps/d1_trainstation_01.bsp", 20, 1375, 743, ',', null)]
    [InlineData("Half-Life 2/ep2", "ep2", "maps/ep1_citadel_01.bsp", 20, 1668, 1086, ',', "maps/ep1_citadel_01_l_0.lmp")] // lump file in ep1_pak
    [InlineData("Portal 2/portal2", "portal2", "maps/sp_a2_laser_intro.bsp", 21, 376, 319, Esc, null)]
    [InlineData("Left 4 Dead 2/left4dead2", "l4d2", "maps/c1m1_hotel.bsp", 21, 1894, 1697, Esc, "maps/c1m1_hotel_l_0.lmp")] // version-first, update/ lump file
    [InlineData("Portal 2 Community Edition/p2ce", "p2ce", "maps/sp_a2_laser_intro.bsp", 21, 376, 319, Esc, null)] // LZMA lump, same content as Portal 2
    [InlineData("Portal Revolution/revolution", "revolution", "maps/menu_act1.bsp", 25, 49, 29, Esc, null)]
    [InlineData("infra/infra", "infra", "maps/infra_c1_m1_office.bsp", 22, 3919, 1316, Esc, null)]
    public void ParsesSampleMaps(string gameDir, string key, string map, int version, int entities, int connections, char separator, string? lumpFile)
    {
        using var fs = Mount(gameDir, key);
        if (fs is null) return;
        var lump = EntityLump.Load(fs, map)!;
        Assert.Equal((version, entities, connections), (lump.Bsp!.Version, lump.Entities.Count, lump.Connections.Count()));
        Assert.Equal("worldspawn", lump.Entities[0].ClassName);
        Assert.All(lump.Connections, c => Assert.Equal(separator, c.Separator));
        Assert.Equal(lumpFile, lump.LumpFile?.Path);
        var graph = new IoGraph(lump);
        Assert.True(graph.Edges.Count(e => e.Resolution is TargetResolution.ByName or TargetResolution.ByClassname or TargetResolution.Self) > connections * 0.85);
    }

    [Fact]
    public void P2ceCompressesTheEntityLump()
    {
        using var fs = Mount("Portal 2 Community Edition/p2ce", "p2ce");
        if (fs is null) return;
        using var s = fs.Open("maps/sp_a2_laser_intro.bsp")!;
        var info = BspProbe.Read(s);
        Assert.NotEqual(0, info.Lumps[0].FourCC);
        Assert.Equal(info.Lumps[0].FourCC, BspLumps.Read(s, info, 0).Length);
    }

    [Fact]
    public void L4d2ModeLumpFiles()
    {
        using var fs = Mount("Left 4 Dead 2/left4dead2", "l4d2");
        if (fs is null) return;
        // c1m4_atrium ships _l_ (all modes), _s_ (scavenge) and _h_ (survival) entity lumps in update/maps.
        foreach (var tag in new[] { "l", "s", "h" })
        {
            var lump = EntityLump.Load(fs, "maps/c1m4_atrium.bsp", tag)!;
            Assert.Equal($"maps/c1m4_atrium_{tag}_0.lmp", lump.LumpFile!.Path);
            Assert.Empty(lump.Warnings);
        }
    }

    [Fact]
    public void Ep1TruncatedLumpFilesStillParse()
    {
        using var fs = Mount("Half-Life 2/ep2", "ep2");
        if (fs is null) return;
        // Header length is one byte (the NUL) longer than the file.
        Assert.Contains(EntityLump.Load(fs, "maps/ep1_c17_00.bsp")!.Warnings, w => w.Contains("header says"));
        // Header length cuts the last entity's hammerid; the engine keeps the entity, so do we.
        var cut = EntityLump.Load(fs, "maps/ep1_citadel_01.bsp")!;
        Assert.Contains(cut.Warnings, w => w.Contains("EOF without closing brace"));
        Assert.Equal("info_particle_system", cut.Entities[^1].ClassName);
    }
}
