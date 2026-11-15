using System.Text;
using System.Text.RegularExpressions;
using SourceFormats;
using SourceFormats.Fgd;
using SourceFs;

public class FgdTests
{
    static readonly string Common = Environment.GetEnvironmentVariable("SOURCE_GAMES_DIR")
        ?? (OperatingSystem.IsWindows() ? @"E:\SteamLibrary\steamapps\common" : "/mnt/steamdrive/SteamLibrary/steamapps/common");

    // In-memory files keyed by full path, so include resolution runs through the real path logic.
    static Func<string, string?> Files(params (string Name, string Text)[] files)
    {
        var root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "fgdtest"));
        var map = files.ToDictionary(f => Path.GetFullPath(Path.Combine(root, f.Name)), f => f.Text, StringComparer.OrdinalIgnoreCase);
        return p => map.GetValueOrDefault(p);
    }

    static string Root(string name) => Path.GetFullPath(Path.Combine(Path.GetTempPath(), "fgdtest", name));

    [Fact]
    public void ParsesClassHeaderMembersAndChoices()
    {
        const string text = """
            @mapsize(-16384, 16384)
            // comment
            @PointClass base(Targetname, Angles) studio("models/a.mdl") size(-8 -8 -8, 8 8 8) halfgridsnap
                color(255 0 0) = my_ent : "First " +
                "second"
            [
                range(float) readonly : "Range" : 0 : "Max range " + "in units."
                type(choices) : "Type" : "a" : "Pick one" =
                [
                    "a" : "Alpha"
                    "b" : "Beta"
                ]
                spawnflags(flags) =
                [
                    1 : "One" : 0
                    512: "Big" : 1
                ]
                model(studio) report : "World Model"
                empty(string) : "Empty" : : "No default"
                input Enable(void) : "Turn on."
                output OnFoo(integer) : "Fired."
            ]
            @MaterialExclusion [ "tools" "dev" ]
            @SolidClass = my_brush []
            """;
        var p = FgdParser.Parse(text);
        Assert.Empty(p.Diagnostics);
        Assert.Equal((-16384, 16384), p.MapSize);
        Assert.Equal(2, p.Classes.Count);
        var c = p.Classes[0];
        Assert.Equal((FgdClassKind.Point, "my_ent", "First second"), (c.Kind, c.Name, c.Description));
        Assert.Equal(["Targetname", "Angles"], c.Bases);
        Assert.Equal(["studio", "size", "halfgridsnap", "color"], c.Helpers.Select(h => h.Name));
        Assert.Equal(["-8 -8 -8", "8 8 8"], c.HelpersNamed("size").Single().Args);
        Assert.Equal(["models/a.mdl"], c.HelpersNamed("studio").Single().Args);
        Assert.Empty(c.HelpersNamed("halfgridsnap").Single().Args);

        var range = c.KeyValues[0];
        Assert.Equal(("range", "float", "Range", "0", "Max range in units.", true), (range.Name, range.Type, range.DisplayName, range.Default, range.Description, range.ReadOnly));
        Assert.Equal(["a", "b"], c.KeyValues[1].Choices.Select(x => x.Value));
        Assert.Equal("a", c.KeyValues[1].Default);
        var flags = c.KeyValues[2];
        Assert.True(flags.IsFlags);
        Assert.Equal([("1", false), ("512", true)], flags.Choices.Select(x => (x.Value, x.DefaultOn!.Value)));
        Assert.True(c.KeyValues[3].Report);
        Assert.Equal(("Empty", null, "No default"), (c.KeyValues[4].DisplayName, c.KeyValues[4].Default, c.KeyValues[4].Description));
        Assert.Equal(("Enable", "void"), (c.Inputs.Single().Name, c.Inputs.Single().ParamType));
        Assert.Equal(("OnFoo", "integer"), (c.Outputs.Single().Name, c.Outputs.Single().ParamType));
        Assert.Equal(FgdClassKind.Solid, p.Classes[1].Kind);
    }

    [Fact]
    public void BadClassIsReportedAndParsingContinues()
    {
        var p = FgdParser.Parse("@PointClass = broken [ key(string : \"x\" ]\n@PointClass = fine []");
        Assert.Single(p.Diagnostics);
        Assert.Equal("fine", Assert.Single(p.Classes).Name);
    }

    [Fact]
    public void InheritanceFlattensBasesInOrderAndOwnMembersWin()
    {
        const string text = """
            @BaseClass = Targetname [ targetname(target_source) : "Name" input Kill(void) : "base kill" output OnUser1(void) : "" ]
            @BaseClass = A [ shared(string) : "From A" : "a" spawnflags(flags) = [ 1 : "A one" : 0 2 : "A two" : 0 ] ]
            @BaseClass = B [ shared(string) : "From B" : "b" onlyb(integer) : "B" : 3 ]
            @BaseClass base(Targetname, A) = Mid [ spawnflags(flags) = [ 2 : "Mid two" : 1 4 : "Mid four" : 0 ] ]
            @PointClass base(Mid, B, Nope) iconsprite("x.vmt") = leaf [ input Kill(void) : "leaf kill" onlyb(integer) : "Leaf" : 7 ]
            """;
        var s = FgdSchema.Load(Root("a.fgd"), Files(("a.fgd", text)));
        var r = s.Resolve("LEAF")!; // lookups are case-insensitive like the engine's classname table
        Assert.Equal(["Targetname", "A", "Mid", "B"], r.Ancestors.Select(a => a.Name));
        Assert.Equal(["Nope"], r.MissingBases);
        Assert.True(r.InheritsFrom("targetname"));
        Assert.Equal("From A", r.KeyValue("shared")!.DisplayName); // first base wins
        Assert.Equal("7", r.KeyValue("onlyb")!.Default);          // own member wins
        Assert.Equal("leaf kill", r.Input("Kill")!.Description);
        Assert.NotNull(r.Output("OnUser1"));
        var flags = r.KeyValue("spawnflags")!;
        Assert.Equal([("1", "A one"), ("2", "Mid two"), ("4", "Mid four")], flags.Choices.Select(c => (c.Value, c.Display)));
        Assert.Equal(["targetname", "shared", "spawnflags", "onlyb"], r.KeyValues.Select(k => k.Name));
    }

    [Fact]
    public void BasesBindAtDefinitionTime()
    {
        // base.fgd: "@BaseClass = Light" then "@PointClass base(Targetname, Light) = light" (same name, case-insensitive).
        var s = FgdSchema.Load(Root("c.fgd"), Files(("c.fgd",
            "@PointClass base(Later) = early []\n@BaseClass = Light [ _light(color255) : \"Brightness\" ]\n" +
            "@PointClass base(Light) = light [ style(integer) : \"Style\" ]\n@BaseClass = Later []")));
        var light = s.Resolve("light")!;
        Assert.Equal(FgdClassKind.Point, light.Class.Kind);
        Assert.Equal("Light", Assert.Single(light.Ancestors).Name);
        Assert.Equal(["_light", "style"], light.KeyValues.Select(k => k.Name));
        Assert.Equal("light", Assert.Single(s.Overrides).Name);
        Assert.Equal(["Later"], s.Resolve("early")!.MissingBases); // forward reference, as in Hammer
    }

    [Fact]
    public void IncludesResolveRelativeOnceInOrderAndLaterDefinitionsWin()
    {
        // Mirrors portal2.fgd: base, portal (-> halflife2 -> base), halflife2 again.
        var read = Files(
            ("bin/base.fgd", "@BaseClass = Targetname [ targetname(target_source) : \"Name\" ]\n@PointClass base(Targetname) = info_target : \"base\" []"),
            ("bin/halflife2.fgd", "@include \"base.fgd\"\n@PointClass base(Targetname) = info_target : \"hl2\" []\n@PointClass = item_hl2 []"),
            ("bin/portal.fgd", "@include \"halflife2.fgd\"\n@PointClass = item_portal []"),
            ("bin/portal2.fgd", "@include \"base.fgd\"\n@include \"portal.fgd\"\n@include \"halflife2.fgd\"\n@PointClass = item_p2 []"),
            ("bin/sub/game.fgd", "@include \"../portal2.fgd\"\n@include \"missing.fgd\"\n@PointClass base(Targetname) = info_target : \"game\" []"));
        var s = FgdSchema.Load(Root("bin/sub/game.fgd"), read);
        Assert.Equal(["base.fgd", "halflife2.fgd", "portal.fgd", "portal2.fgd", "game.fgd"], s.Files.Select(Path.GetFileName));
        Assert.Equal(Root("bin/sub/missing.fgd"), Assert.Single(s.MissingIncludes));
        Assert.Equal("game", s.Find("info_target")!.Description);
        Assert.Equal(["halflife2.fgd", "game.fgd"], s.Overrides.Where(o => o.Name == "info_target").Select(o => Path.GetFileName(o.File)));
        Assert.Equal(5, s.Classes.Count);
        var cov = s.Coverage(["info_target", "ITEM_P2", "Targetname", "worldspawn_x", "info_target"]);
        Assert.Equal(["info_target", "ITEM_P2"], cov.Resolved);
        Assert.Equal(["worldspawn_x"], cov.Missing);
        Assert.Equal(["Targetname"], cov.BaseOnly);
    }

    [Fact]
    public void IncludeCycleTerminates()
    {
        var s = FgdSchema.Load(Root("x.fgd"), Files(("x.fgd", "@include \"y.fgd\"\n@PointClass = a []"), ("y.fgd", "@include \"x.fgd\"\n@PointClass = b []")));
        Assert.Equal(["y.fgd", "x.fgd"], s.Files.Select(Path.GetFileName));
        Assert.Equal(2, s.Classes.Count);
    }

    // ---- installed games ----

    [Theory]
    [InlineData("Half-Life 2/bin/halflife2.fgd", 2)]
    [InlineData("Source SDK Base 2013 Singleplayer/bin/halflife2.fgd", 2)]
    [InlineData("Source SDK Base 2013 Multiplayer/bin/halflife2.fgd", 2)]
    [InlineData("Portal 2/bin/portal2.fgd", 4)]
    [InlineData("infra/bin/INFRA.fgd", 5)]
    public void InstalledFgdChainsLoadCleanly(string relative, int files)
    {
        var path = Path.Combine(Common, relative);
        if (!File.Exists(path)) return;
        var s = FgdSchema.Load(path);
        Assert.Empty(s.Diagnostics);
        Assert.Empty(s.MissingIncludes);
        Assert.Equal(files, s.Files.Count);
        Assert.Equal("base.fgd", Path.GetFileName(s.Files[0]));
        Assert.Equal((-16384, 16384), s.MapSize);
        foreach (var c in s.Classes.Values)
            Assert.Empty(s.Resolve(c.Name)!.MissingBases);
        var door = s.Resolve("prop_door_rotating")!;
        Assert.NotNull(door.Input("Open"));
        Assert.NotNull(door.Output("OnFullyOpen"));
        Assert.NotNull(door.KeyValue("targetname"));
        Assert.Contains(door.Helpers, h => h.Name == "studioprop" || h.Name == "studio");
    }

    [Fact]
    public void InfraChainOrderAndInfraClasses()
    {
        var path = Path.Combine(Common, "infra/bin/INFRA.fgd");
        if (!File.Exists(path)) return;
        var s = FgdSchema.Load(path);
        Assert.Equal(["base.fgd", "halflife2.fgd", "portal.fgd", "portal2.fgd", "INFRA.fgd"], s.Files.Select(Path.GetFileName));
        var own = s.Classes.Values.Where(c => Path.GetFileName(c.SourceFile) == "INFRA.fgd").ToList();
        Assert.Equal(27, own.Count);
        var target = s.Resolve("infra_camera_target")!;
        Assert.Equal(["generic", "waterleak", "electrichazard", "blockedpath", "crackedconcrete", "extensivedamage", "closecall", "silent"],
            target.KeyValue("type")!.Choices.Select(c => c.Value));
        Assert.Equal("generic", target.KeyValue("type")!.Default);
        Assert.NotNull(target.Output("OnPictureTaken"));
        Assert.NotNull(target.Input("Enable")); // from EnableDisable
        Assert.Equal(["range"], target.Class.HelpersNamed("sphere").Single().Args);
        Assert.True(s.Resolve("infra_button")!.InheritsFrom("Targetname"));
    }

    // Every classname in INFRA's 49 maps (entity lumps from pak02) either resolves or is in the documented missing list.
    [Fact]
    public void InfraMapClassnamesResolveOrAreListedMissing()
    {
        var gi = Path.Combine(Common, "infra", "infra", "gameinfo.txt");
        var fgd = Path.Combine(Common, "infra/bin/INFRA.fgd");
        if (!File.Exists(gi) || !File.Exists(fgd)) return;
        using var fs = SearchPathResolver.Mount(GameInfo.Load(gi), Path.Combine(Common, "infra"), GameProfiles.ByKey("infra"));
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var maps = fs.Enumerate("maps", "bsp").ToList();
        Assert.Equal(49, maps.Count);
        foreach (var m in maps)
            foreach (var n in EntityClassnames(fs, m)) names.Add(n);
        var cov = FgdSchema.Load(fgd).Coverage(names);
        Assert.Equal(161, names.Count);
        Assert.Empty(cov.BaseOnly);
        Assert.Equal(InfraMissing.Order(StringComparer.OrdinalIgnoreCase), cov.Missing);
    }

    // Classnames placed in INFRA maps but absent from its FGD chain (see docs/engine-branches.md, "FGD").
    // info_overlay_accessor is spawned by vbsp for named overlays, never placed in Hammer.
    static readonly string[] InfraMissing = ["info_overlay_accessor"];

    static IEnumerable<string> EntityClassnames(MountedFileSystem fs, string map)
    {
        using var raw = fs.Open(map)!;
        Stream s = raw;
        if (!raw.CanSeek) { s = new MemoryStream(); raw.CopyTo(s); s.Position = 0; }
        var info = BspProbe.Read(s);
        var lump = info.Lumps[0];
        Assert.Equal(0, lump.FourCC); // uncompressed entity lump
        var buf = new byte[lump.Length];
        s.Position = lump.Offset;
        s.ReadExactly(buf);
        var text = Encoding.Latin1.GetString(buf);
        return Regex.Matches(text, "\"classname\"\\s+\"([^\"]+)\"").Select(x => x.Groups[1].Value);
    }
}
