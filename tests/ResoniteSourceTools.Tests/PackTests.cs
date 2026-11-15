using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using SourceEntities;
using SourceFormats.Fgd;
using SourceFs;
using SourcePacks;

/// <summary>Pack contract: override order, detection, generic fallback, the class report, the folder loader and generated stubs.</summary>
public class PackTests
{
    static readonly string Common = Environment.GetEnvironmentVariable("SOURCE_GAMES_DIR")
        ?? (OperatingSystem.IsWindows() ? @"E:\SteamLibrary\steamapps\common" : "/mnt/steamdrive/SteamLibrary/steamapps/common");

    static readonly string TestPackDir = Path.Combine(AppContext.BaseDirectory, "testpacks");

    const string SampleMap = """
        {
        "classname" "worldspawn"
        }
        {
        "classname" "func_door"
        "targetname" "door"
        "model" "*1"
        "origin" "10 20 30"
        "speed" "100"
        "OnFullyOpen" "relay,Trigger,,0,-1"
        }
        {
        "classname" "logic_relay"
        "targetname" "relay"
        "origin" "0 0 0"
        "angle" "-1"
        "OnTrigger" "door,Open,,0,-1"
        "OnTrigger" "door,Close,,2,1"
        "OnTrigger" "door,Kill,,5,1"
        }
        {
        "classname" "prop_dynamic"
        "model" "models\props\crate.mdl"
        "angles" "0 90 0"
        }
        """;

    sealed class Pack(string id, string[] deps, GameDetection? detection, Action<PackRegistrar> register) : IGamePack
    {
        public string Id => id;
        public string Name => id;
        public IReadOnlyList<string> DependsOn => deps;
        public GameDetection Detection => detection ?? GameDetection.None;
        public void Register(PackRegistrar registrar) => register(registrar);
    }

    sealed class FeatureHandler(string feature, bool callBase = false, IoPort[]? inputs = null, StateScope scope = StateScope.World) : EntityHandler
    {
        public override IReadOnlyList<IoPort> Inputs => inputs ?? [];
        public override StateScope Scope => scope;
        public override SceneEntity Convert(HandlerContext context)
        {
            var s = callBase ? context.Base() : context.Generic();
            s.Features.Add(new SceneFeature(feature));
            return s;
        }
    }

    sealed class ThrowingHandler : EntityHandler
    {
        public override SceneEntity Convert(HandlerContext context) => throw new InvalidOperationException("boom");
    }

    static GameInfo Info(int? appId = null, string? game = null, string dir = "/games/mod", params string[] searchPaths) => new()
    {
        GameInfoDirectory = dir, SteamAppId = appId, Game = game,
        SearchPaths = [.. searchPaths.Select(p => new SearchPathEntry(["game"], p))],
    };

    [Fact]
    public void GenericFallbackKeepsModelTransformKeyvaluesAndIo()
    {
        var conv = MapConverter.Convert(EntityLump.Parse(SampleMap), PackSet.Empty);
        Assert.Equal(4, conv.Entities.Count);
        Assert.All(conv.Entities, e => Assert.Null(e.HandledBy));
        var door = conv.Entities[1];
        Assert.Equal(new ModelRef(ModelKind.Brush, "*1", 1), door.Model);
        Assert.Equal(new System.Numerics.Vector3(10, 20, 30), door.Origin);
        Assert.Equal("100", door.KeyValues.Single(k => k.Key == "speed").Value);
        Assert.Equal("relay", Assert.Single(door.Outputs).Targets.Single().TargetName);
        var relay = conv.Entities[2];
        Assert.Equal(3, relay.Outputs.Count);
        Assert.Equal(new System.Numerics.Vector3(-90, 0, 0), relay.Angles); // angle -1 = up
        var prop = conv.Entities[3];
        Assert.Equal((ModelKind.Studio, "models/props/crate.mdl"), (prop.Model!.Kind, prop.Model.Path));
        Assert.Equal(new System.Numerics.Vector3(0, 90, 0), prop.Angles);

        var r = conv.Report;
        Assert.Empty(r.Handled);
        Assert.Equal(["func_door", "logic_relay", "prop_dynamic", "worldspawn"], r.Unhandled.Select(c => c.ClassName).Order());
        Assert.Equal(1, r["func_door"]!.BrushEntities);
        Assert.Empty(r["func_door"]!.UndeclaredInputs); // only reported for handled classes
    }

    [Fact]
    public void DependentPackOverridesAndCanCallTheBaseHandler()
    {
        var basePack = new Pack("base", [], GameDetection.Any, r => r.Handle("func_door", new FeatureHandler("door")).Handle("logic_relay", new FeatureHandler("relay")));
        var mod = new Pack("mod", ["base"], null, r => r.Handle("func_door", new FeatureHandler("mod_door", callBase: true)));
        // Input order must not matter: dependencies register first.
        var set = PackSet.Create([mod], [mod, basePack]);
        Assert.Empty(set.Diagnostics);
        Assert.Equal(["base", "mod"], set.Packs.Select(p => p.Id));
        Assert.Equal(PackMatchKind.Dependency, set.Matches["base"]);
        Assert.Equal(PackMatchKind.Explicit, set.Matches["mod"]);
        var reg = set.Find("FUNC_DOOR")!; // classnames are case-insensitive
        Assert.Equal(("mod", "base"), (reg.Pack.Id, reg.Overridden!.Pack.Id));

        var conv = MapConverter.Convert(EntityLump.Parse(SampleMap), set);
        var door = conv.Entities[1];
        Assert.Equal("mod", door.HandledBy);
        Assert.Equal(["door", "mod_door"], door.Features.Select(f => f.Name));
        Assert.Equal("base", conv.Entities[2].HandledBy);
        Assert.Equal("mod", conv.Report["func_door"]!.HandledBy);
        Assert.Equal(2, conv.Report.Handled.Count());
    }

    [Fact]
    public void DetectsGamesBySteamAppIdGameNameAndSearchPath()
    {
        var hl2 = new GameDetection([220, 243730], [], []);
        var ep2 = new GameDetection([420], [], ["ep2"]);
        var infra = new GameDetection([], ["INFRA"], []);
        var misc = new GameDetection([], [], ["hl2/hl2_misc.vpk"]);

        Assert.Equal(PackMatchKind.SteamAppId, hl2.Match(Info(243730))); // an SDK 2013 SP mod resolves through its base AppId
        Assert.Null(hl2.Match(Info(420)));
        Assert.Equal(PackMatchKind.SearchPath, ep2.Match(Info(220, null, "/x/mod", "|all_source_engine_paths|ep2/ep2_pak.vpk", "|gameinfo_path|.")));
        Assert.Equal(PackMatchKind.SearchPath, ep2.Match(Info(null, null, "/x/ep2"))); // the gameinfo's own folder
        Assert.Null(ep2.Match(Info(220, null, "/x/hl2", "hl2")));
        Assert.Equal(PackMatchKind.GameName, infra.Match(Info(null, " infra ")));
        Assert.Equal(PackMatchKind.SearchPath, misc.Match(Info(null, null, "/x/mod", @"|all_source_engine_paths|hl2\hl2_misc.vpk")));
        Assert.Equal(PackMatchKind.Always, GameDetection.Any.Match(Info()));
        Assert.Null(GameDetection.None.Match(Info(220)));

        var packs = new IGamePack[]
        {
            new Pack("infra", ["hl2"], infra, _ => { }),
            new Pack("hl2", ["base"], hl2, _ => { }),
            new Pack("base", [], GameDetection.Any, _ => { }),
            new Pack("ep2", ["hl2"], ep2, _ => { }),
        };
        var forInfra = PackSet.ForGame(packs, Info(251110, "INFRA"));
        Assert.Equal(["base", "hl2", "infra"], forInfra.Packs.Select(p => p.Id));
        Assert.Equal([PackMatchKind.Always, PackMatchKind.Dependency, PackMatchKind.GameName], forInfra.Packs.Select(p => forInfra.Matches[p.Id]));
        Assert.Equal(["base", "hl2"], PackSet.ForGame(packs, Info(243730)).Packs.Select(p => p.Id));
        Assert.Equal(["base", "hl2", "ep2"], PackSet.ForGame(packs, Info(420)).Packs.Select(p => p.Id));
    }

    [Fact]
    public void BrokenPacksAreSkippedWithDiagnostics()
    {
        var ok = new Pack("ok", [], null, r => r.Handle("logic_relay", new FeatureHandler("relay")));
        var missing = new Pack("needs", ["nope"], null, r => r.Handle("func_door", new FeatureHandler("x")));
        var a = new Pack("a", ["b"], null, _ => { });
        var b = new Pack("b", ["a"], null, _ => { });
        var throws = new Pack("throws", ["ok"], null, r => { r.Handle("logic_relay", new FeatureHandler("bad")).Handle("func_door", new FeatureHandler("bad")); throw new InvalidOperationException("half done"); });
        var set = PackSet.Create([ok, missing, a, b, throws]);
        Assert.Equal(["ok"], set.Packs.Select(p => p.Id));
        Assert.Contains(set.Diagnostics, d => d.Contains("missing pack 'nope'"));
        Assert.Contains(set.Diagnostics, d => d.Contains("dependency cycle"));
        Assert.Contains(set.Diagnostics, d => d.Contains("'throws' failed to register") && d.Contains("half done"));
        // The throwing pack's registrations were rolled back to the previous handler.
        Assert.Equal("ok", set.Find("logic_relay")!.Pack.Id);
        Assert.Null(set.Find("func_door"));

        // A throwing handler keeps the entity generic and reports it.
        var crash = PackSet.Create([new Pack("crash", [], null, r => r.Handle("func_door", new ThrowingHandler()))]);
        var conv = MapConverter.Convert(EntityLump.Parse(SampleMap), crash);
        Assert.Equal(4, conv.Entities.Count);
        Assert.Null(conv.Entities[1].HandledBy);
        Assert.Contains(conv.Report.Diagnostics, d => d.Contains("boom"));
    }

    [Fact]
    public void ReportsUndeclaredInputsAndPerPlayerState()
    {
        var pack = new Pack("p", [], null, r => r
            .Handle("func_door", new FeatureHandler("door", inputs: [new("Open")]))
            .Handle("logic_relay", new FeatureHandler("relay", inputs: [new("Trigger")]))
            .Handle("item_battery", new FeatureHandler("battery", scope: StateScope.PerPlayer))
            .CommonInputs(new IoPort("Kill"))
            .PlayerState(new PlayerStateDeclaration("batteries", "integer", "0"))
            .Prefab(new PrefabDeclaration("camera", StateScope.PerPlayer)));
        var set = PackSet.Create([pack]);
        var conv = MapConverter.Convert(EntityLump.Parse(SampleMap + "{\n\"classname\" \"item_battery\"\n}\n"), set);
        Assert.Equal([new InputUse("Close", 1)], conv.Report["func_door"]!.UndeclaredInputs);
        Assert.Empty(conv.Report["logic_relay"]!.UndeclaredInputs);
        Assert.Equal(StateScope.PerPlayer, conv.Entities.Single(e => e.ClassName == "item_battery").Scope);
        Assert.Equal([new IoPort("Open")], conv.Entities[1].DeclaredInputs);
        Assert.Equal("batteries", Assert.Single(set.PlayerState).State.Name);
        Assert.Equal("camera", Assert.Single(set.Prefabs).Prefab.Name);

        var text = new StringWriter();
        conv.Report.Write(text);
        Assert.Contains("undeclared inputs: Close x1", text.ToString());
    }

    [Fact]
    public void MergedReportSumsMapsAndEntities()
    {
        var a = MapConverter.Convert(EntityLump.Parse(SampleMap), PackSet.Empty, map: "a").Report;
        var b = MapConverter.Convert(EntityLump.Parse("{\n\"classname\" \"worldspawn\"\n}\n"), PackSet.Empty, map: "b").Report;
        var m = ClassReport.Merge([a, b]);
        Assert.Equal(["a", "b"], m.Maps);
        Assert.Equal((2, 2), (m["worldspawn"]!.Entities, m["worldspawn"]!.Maps));
        Assert.Equal((1, 1), (m["func_door"]!.Entities, m["func_door"]!.Maps));
    }

    // Acceptance (part 2): the empty test pack DLL loads from a folder and moves exactly one class to handled.
    [Fact]
    public void LoadsTheTestPackFromAFolder()
    {
        var result = PackLoader.LoadFolder(TestPackDir);
        Assert.Empty(result.Diagnostics);
        var pack = Assert.Single(result.Packs);
        Assert.Equal("test", pack.Id);
        // It lives in its own load context but shares the host's contract assembly.
        Assert.NotSame(AssemblyLoadContext.Default, AssemblyLoadContext.GetLoadContext(pack.GetType().Assembly));
        Assert.Same(typeof(IGamePack).Assembly, pack.GetType().GetInterfaces().Single(i => i.Name == nameof(IGamePack)).Assembly);

        var set = PackSet.ForGame(result.Packs, Info(251110, "INFRA"));
        var report = MapConverter.Convert(EntityLump.Parse(SampleMap), set).Report;
        Assert.Equal(["worldspawn"], report.Handled.Select(c => c.ClassName));
        Assert.Equal("test", report["worldspawn"]!.HandledBy);
        Assert.Equal(3, report.Unhandled.Count());

        Assert.Single(PackLoader.LoadFolder(TestPackDir + "-missing").Diagnostics);
    }

    // Acceptance: the report on an INFRA map lists every class as unhandled with no packs; the test pack moves one class to handled.
    [Fact]
    public void InfraReportWithoutPacksAndWithTheTestPack()
    {
        var gi = Path.Combine(Common, "infra", "infra", "gameinfo.txt");
        if (!File.Exists(gi)) return;
        var info = GameInfo.Load(gi);
        using var fs = SearchPathResolver.Mount(info, Path.GetDirectoryName(info.GameInfoDirectory)!, GameProfiles.ByKey("infra"));
        var roots = FgdSchema.FindRoots(Path.Combine(Common, "infra", "bin"));
        Assert.Equal(["INFRA.fgd"], roots.Select(Path.GetFileName));
        var fgd = FgdSchema.Load(roots);
        var lump = EntityLump.Load(fs, "maps/infra_c1_m1_office.bsp")!;

        var none = MapConverter.Convert(lump, PackSet.Empty, fgd, "maps/infra_c1_m1_office.bsp").Report;
        Assert.Equal(81, none.Classes.Count);
        Assert.Empty(none.Handled);
        Assert.Equal(3919, none.Unhandled.Sum(c => c.Entities));
        Assert.All(none.Classes, c => Assert.NotNull(c.FgdFile)); // every class in this map is in the INFRA FGD chain
        Assert.Equal(12, none.Unhandled.Count(c => c.FgdFile == "INFRA.fgd"));
        // portal2.fgd redefines worldspawn; its layer is still base.fgd (the Base pack's).
        Assert.Equal(("portal2.fgd", "base.fgd"), (none["worldspawn"]!.FgdFile, none["worldspawn"]!.Layer));

        var packs = PackSet.ForGame(PackLoader.LoadFolder(TestPackDir).Packs, info);
        var with = MapConverter.Convert(lump, packs, fgd, "maps/infra_c1_m1_office.bsp").Report;
        Assert.Equal(["worldspawn"], with.Handled.Select(c => c.ClassName));
        Assert.Equal(80, with.Unhandled.Count());
    }

    [Fact]
    public void FindsRootFgds()
    {
        var dir = Directory.CreateTempSubdirectory("fgdroots").FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, "base.fgd"), "@PointClass = a []");
            File.WriteAllText(Path.Combine(dir, "halflife2.fgd"), "@include \"Base.fgd\"\n@PointClass = b []");
            File.WriteAllText(Path.Combine(dir, "mod.fgd"), "@include \"halflife2.fgd\"\n@PointClass = c []");
            File.WriteAllText(Path.Combine(dir, "extra.fgd"), "@include \"base.fgd\"");
            Assert.Equal(["extra.fgd", "mod.fgd"], FgdSchema.FindRoots(dir).Select(Path.GetFileName));
        }
        finally { Directory.Delete(dir, true); }
        Assert.Empty(FgdSchema.FindRoots(dir));

        // Installed games: the top of each shipped chain (HL2 ships no FGDs; SDK 2013 SP's portal.fgd includes halflife2.fgd).
        foreach (var (game, root) in new[] { ("Source SDK Base 2013 Singleplayer", "portal.fgd"), ("Portal 2", "portal2.fgd"), ("Black Mesa", "bms.fgd"), ("GarrysMod", "garrysmod.fgd") })
            if (Directory.Exists(Path.Combine(Common, game, "bin")) && FgdSchema.FindRoots(Path.Combine(Common, game, "bin")) is { Count: > 0 } found)
                Assert.Equal([root], found.Select(Path.GetFileName));
    }

    [Fact]
    public void GeneratedStubsCompileRegisterAndDeclareTheFgdIo()
    {
        const string fgdText = """
            @BaseClass = Targetname [ targetname(target_source) : "Name" input Kill(void) : "" ]
            @PointClass base(Targetname) = my_ent : "Has \ a <tag> & " +
                " more"
            [
                spawnflags(flags) = [ 1 : "One" : 1  4 : "Four" : 1  8 : "Eight" : 0 ]
                mode(choices) : "Mode" : 2 = [ 1 : "a"  2 : "b" ]
                path(string) : "Path" : "C:\dir\x" : "back\slashes"
                input Open(void) : ""
                output OnOpen(void) : ""
            ]
            @SolidClass base(Targetname) = 3d_brush []
            @SolidClass = 3d_brush_ []
            """;
        var schema = FgdSchema.Load("/virtual/my.fgd", p => p.EndsWith("my.fgd") ? fgdText : null);
        Assert.Empty(schema.Diagnostics);
        Assert.Equal(["3d_brush", "3d_brush_", "my_ent"], HandlerStubGenerator.ClassesDefinedIn(schema, "my.fgd"));
        var code = HandlerStubGenerator.Generate(schema, [.. HandlerStubGenerator.ClassesDefinedIn(schema, "my.fgd"), "Targetname", "not_there"],
            new StubOptions("Gen.Test", Source: "my.fgd"));
        Assert.Contains("Not in the FGD (write these by hand): not_there, Targetname", code);
        Assert.Equal("_3dBrushHandler", HandlerStubGenerator.TypeName("3d_brush"));

        const string pack = """
            using SourcePacks;
            namespace Gen.Test;
            public sealed class GenPack : IGamePack
            {
                public string Id => "gen";
                public string Name => "Generated";
                public IReadOnlyList<string> DependsOn => [];
                public GameDetection Detection => GameDetection.Any;
                public void Register(PackRegistrar r) => GeneratedHandlers.Register(r);
            }
            """;
        var asm = Compile("GenPack", code, pack);
        var set = PackSet.Create(PackLoader.Instantiate(asm));
        Assert.Equal(["3d_brush", "3d_brush_", "my_ent"], set.Handlers.Keys.Order(StringComparer.Ordinal));
        var h = set.Find("my_ent")!.Handler;
        Assert.Equal(["Kill", "Open"], h.Inputs.Select(i => i.Name));
        Assert.Equal(["OnOpen"], h.Outputs.Select(i => i.Name));
        Assert.Equal("5", h.Schema!.KeyValue("spawnflags")!.Default); // OR of the default-on flag bits
        Assert.Equal(["1", "2"], h.Schema.KeyValue("mode")!.Choices!);
        Assert.Equal(@"C:\dir\x", h.Schema.KeyValue("path")!.Default);
        Assert.Equal(FgdClassKind.Solid, set.Find("3d_brush")!.Handler.Schema!.Kind);
    }

    // Every entity class in the installed INFRA chain (5 FGDs) generates stubs that compile.
    [Fact]
    public void InfraChainStubsCompile()
    {
        var path = Path.Combine(Common, "infra/bin/INFRA.fgd");
        if (!File.Exists(path)) return;
        var schema = FgdSchema.Load(path);
        // Classes belong to the file that first defined them; portal2.fgd only redefines worldspawn.
        Assert.Equal(27, HandlerStubGenerator.ClassesDefinedIn(schema, "INFRA.fgd").Count);
        Assert.Contains("worldspawn", HandlerStubGenerator.ClassesDefinedIn(schema, "base.fgd"));
        Assert.DoesNotContain("worldspawn", HandlerStubGenerator.ClassesDefinedIn(schema, "portal2.fgd"));
        Assert.Contains("worldspawn", HandlerStubGenerator.ClassesDefinedIn(schema, "portal2.fgd", redefinitions: true));
        var all = schema.EntityClasses.Select(c => c.Name).ToList();
        var asm = Compile("InfraStubs", HandlerStubGenerator.Generate(schema, all, new StubOptions("Gen.Infra")));
        var register = asm.GetType("Gen.Infra.GeneratedHandlers")!.GetMethod("Register")!;
        var set = PackSet.Create([new Pack("infra", [], null, r => register.Invoke(null, [r]))]);
        Assert.Equal(all.Count, set.Handlers.Count);
        Assert.Equal(EntitySchema.FromFgd(schema.Resolve("infra_camera_target")!).Inputs, set.Find("infra_camera_target")!.Handler.Inputs);
    }

    static Assembly Compile(string name, params string[] sources)
    {
        var refs = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator)
            .Where(p => p.Length > 0).Select(p => MetadataReference.CreateFromFile(p));
        var options = new CSharpParseOptions(LanguageVersion.Preview);
        var trees = sources.Append("global using System; global using System.Collections.Generic; global using System.Linq;")
            .Select(s => CSharpSyntaxTree.ParseText(s, options));
        var comp = CSharpCompilation.Create(name, trees, refs, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        using var ms = new MemoryStream();
        var emit = comp.Emit(ms);
        var errors = emit.Diagnostics.Where(d => d.Severity >= DiagnosticSeverity.Warning).Select(d => d.ToString()).Take(10).ToList();
        Assert.True(emit.Success && errors.Count == 0, string.Join("\n", errors));
        return Assembly.Load(ms.ToArray());
    }
}
