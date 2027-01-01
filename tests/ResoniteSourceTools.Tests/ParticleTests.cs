using System.Numerics;
using System.Text;
using System.Text.Json;
using SourceFormats.Particles;
using SourceFormats.Textures;
using SourceGltf;
using SourceImport;

/// <summary>Particle files, their textures, and effects that entities and animations start. Everything here is made up.</summary>
public sealed class ParticleTests : IDisposable
{
    readonly string root = Directory.CreateTempSubdirectory("rst-particles-").FullName;
    public void Dispose() => Directory.Delete(root, true);
    void Write(string path, byte[] data) { path = Path.Combine(root, path); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllBytes(path, data); }
    void Write(string path, string text) => Write(path, Encoding.UTF8.GetBytes(text));

    sealed record Color(byte R, byte G, byte B, byte A);
    sealed record Node(string Type, string Name, params (string Name, object Value)[] Values);

    static Node Op(string function, params (string, object)[] values) => new("DmeParticleOperator", function, [("functionName", function), .. values]);
    static Node System(string name, params (string, object)[] values) => new("DmeParticleSystemDefinition", name, values);

    /// <summary>Binary DMX as docs/particles.md describes it.</summary>
    static byte[] Pcf(int version, params Node[] systems)
    {
        var all = new List<Node>();
        void Collect(Node n)
        {
            if (all.Contains(n)) return;
            all.Add(n);
            foreach (var (_, v) in n.Values) if (v is Node one) Collect(one); else if (v is Node[] many) foreach (var m in many) Collect(m);
        }
        Collect(new("DmElement", "root", ("particleSystemDefinitions", systems)));
        var names = all.SelectMany(n => n.Values.Select(v => v.Name).Append(n.Type).Concat(version >= 4 ? n.Values.Select(v => v.Value).OfType<string>().Append(n.Name) : [])).Distinct().ToList();
        var ms = new MemoryStream();
        var w = new BinaryWriter(ms);
        void Text(string s) { w.Write(Encoding.UTF8.GetBytes(s)); w.Write((byte)0); }
        void Name(string s) { if (version >= 5) w.Write(names.IndexOf(s)); else w.Write((ushort)names.IndexOf(s)); }
        void Own(string s) { if (version >= 4) Name(s); else Text(s); }
        Text($"<!-- dmx encoding binary {version} format pcf 1 -->\n");
        if (version >= 4) w.Write(names.Count); else w.Write((ushort)names.Count);
        foreach (var n in names) Text(n);
        w.Write(all.Count);
        foreach (var n in all) { Name(n.Type); Own(n.Name); w.Write(new byte[16]); }
        foreach (var n in all)
        {
            w.Write(n.Values.Length);
            foreach (var (name, value) in n.Values)
            {
                Name(name);
                switch (value)
                {
                    case Node one: w.Write((byte)1); w.Write(all.IndexOf(one)); break;
                    case int i: w.Write((byte)2); w.Write(i); break;
                    case float f: w.Write((byte)3); w.Write(f); break;
                    case bool b: w.Write((byte)4); w.Write(b); break;
                    case string s: w.Write((byte)5); Own(s); break;
                    case Color c: w.Write((byte)8); w.Write([c.R, c.G, c.B, c.A]); break;
                    case Vector3 v: w.Write((byte)10); w.Write(v.X); w.Write(v.Y); w.Write(v.Z); break;
                    case Node[] many: w.Write((byte)15); w.Write(many.Length); foreach (var m in many) w.Write(all.IndexOf(m)); break;
                    default: throw new NotSupportedException();
                }
            }
        }
        return ms.ToArray();
    }

    static Node Child(Node system, float delay) => new("DmeParticleChild", "child", ("child", system), ("delay", delay));

    /// <summary>A leak: drops thrown forward that fall, with a burst of dust half a second later.</summary>
    static Node Leak(string material = "particle/drop.vmt") => System("Leak",
        ("max_particles", 50), ("material", material),
        ("renderers", new[] { Op("render_animated_sprites", ("animation rate", 0.5f)) }),
        ("emitters", new[] { Op("emit_continuously", ("emission_rate", 20f)) }),
        ("initializers", new[]
        {
            Op("Lifetime Random", ("lifetime_min", 1f), ("lifetime_max", 3f)), Op("Radius Random", ("radius_min", 2f), ("radius_max", 4f)),
            Op("Position Within Sphere Random", ("speed_in_local_coordinate_system_min", new Vector3(100, 0, 0)), ("speed_in_local_coordinate_system_max", new Vector3(100, 0, 0))),
            Op("Color Random", ("color1", new Color(255, 0, 0, 255)), ("color2", new Color(0, 0, 255, 255))), Op("Alpha Random", ("alpha_min", 51), ("alpha_max", 102)), Op("Sequence Random", ("sequence_min", 0), ("sequence_max", 1)),
        }),
        ("operators", new[]
        {
            Op("Movement Basic", ("gravity", new Vector3(0, 0, -400)), ("drag", 0.05f)), Op("Lifespan Decay"),
            Op("alpha_fade_in_random", ("fade_in_time_min", 0.2f), ("fade in time max", 0.2f)), Op("Radius Scale", ("radius_start_scale", 1f), ("radius_end_scale", 3f)), Op("spin the world"),
        }),
        ("children", new[] { Child(Dust, 0.5f) }));

    static readonly Node Dust = System("Dust", ("material", "particle/dust.vmt"), ("renderers", new[] { Op("render_animated_sprites") }), ("emitters", new[] { Op("emit_instantaneously", ("num_to_emit", 7)) }),
        ("initializers", new[] { Op("Position Within Sphere Random", ("distance_max", 16f), ("speed_min", 5f), ("speed_max", 10f)) }), ("operators", new[] { Op("Movement Basic"), Op("Alpha Fade and Decay") }));

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(5)]
    public void SystemsBecomeRangesAndCurves(int version)
    {
        var read = ParticleFile.Read(Pcf(version, Leak()));
        Assert.Equal(["Dust", "Leak"], read.Select(d => d.Name).Order());
        var d = read.Single(d => d.Name == "Leak");
        Assert.Equal([("Dust", 0.5f)], d.Children);
        var cannot = new List<string>();
        var r = ParticleRecipe.Read(d, cannot.Add)!;
        Assert.Equal(["'spin the world'"], cannot);
        Assert.Equal((50, 20f, 0, null), (r.Most, r.Rate, r.Burst[1], r.For));
        Assert.Equal([1, 3], r.Life);
        Assert.Equal([4, 8], r.Size); // across, not from the middle
        Assert.Equal([1, 3], r.Grow);
        Assert.Equal([1, 0, 0, 0.2f], r.ColorA);
        Assert.Equal([0, 0, 1, 0.4f], r.ColorB);
        Assert.Equal([0, 0, -400], r.Gravity);
        // All of them the same way at the same speed.
        Assert.Equal(1, r.Direction[0], 0.001f);
        Assert.Equal(0, r.Chance, 0.001f);
        Assert.Equal([100, 100], r.Speed.Select(s => MathF.Round(s)));
        Assert.Equal([0, 0.2f, 1], r.Alpha.Select(a => a[0]));
        Assert.Equal([0, 1, 1], r.Alpha.Select(a => a[1]));
        Assert.Equal(1, r.Cycles, 0.001f); // half a run per second, two seconds on average

        var dust = ParticleRecipe.Read(read.Single(d => d.Name == "Dust"), cannot.Add)!;
        Assert.Equal((0f, 7, 0f), (dust.Rate, dust.Burst[0], dust.For));
        Assert.True(dust is { Outward: true, Radius: 16 });
    }

    [Fact]
    public void ThingsThatNeverDieStayAtTheirLastLook()
    {
        var splat = System("splat", ("renderers", new[] { Op("render_animated_sprites") }), ("emitters", new[] { Op("emit_instantaneously", ("num_to_emit", 3)) }),
            ("initializers", new[] { Op("Lifetime Random", ("lifetime_min", 2f), ("lifetime_max", 2f)), Op("Radius Random", ("radius_min", 5f), ("radius_max", 5f)) }), ("operators", new[] { Op("Radius Scale", ("radius_end_scale", 2f)) }));
        var r = ParticleRecipe.Read(ParticleFile.Read(Pcf(2, splat))[0], _ => { })!;
        Assert.Equal(ParticleRecipe.Forever, r.Life[0]);
        Assert.Equal([20, 20], r.Size);
        Assert.Equal([1, 1], r.Grow);
        Assert.Equal([0, 0], r.Speed); // nothing moves them
    }

    [Fact]
    public void DamagedFilesAreRefused()
    {
        var good = Pcf(2, Leak());
        for (var n = 0; n < good.Length; n += 3) Assert.Throws<InvalidDataException>(() => ParticleFile.Read(good.AsSpan(0, n)));
        var random = new Random(5);
        for (var i = 0; i < 2000; i++)
        {
            var bad = good.ToArray();
            for (var k = 0; k < 3; k++) bad[random.Next(50, bad.Length)] = (byte)random.Next(256);
            try { foreach (var d in ParticleFile.Read(bad)) ParticleRecipe.Read(d, _ => { }); }
            catch (InvalidDataException) { }
        }
        Assert.Contains("keyvalues2", Assert.Throws<InvalidDataException>(() => ParticleFile.Read("<!-- dmx encoding keyvalues2 1 format pcf 1 -->\n\0"u8)).Message);
    }

    /// <summary>8 x 4 texels: the left half red over green, the right half blue. Sequence 0 = red then green, sequence 1 = blue.</summary>
    static byte[] SheetTexture(int version = 1)
    {
        byte[] pixels = [.. Enumerable.Range(0, 32).SelectMany(i => (i % 8 >= 4 ? new byte[] { 0, 0, 255, 255 } : i / 8 < 2 ? [255, 0, 0, 255] : [0, 255, 0, 255]))];
        var plain = ManagedVtfTests.Vtf(3, 0, 8, 4, 1, (_, _) => pixels);
        var sheet = new List<byte>();
        void I(int v) => sheet.AddRange(BitConverter.GetBytes(v));
        void F(params float[] v) { foreach (var x in v) sheet.AddRange(BitConverter.GetBytes(x)); }
        void Frame(params float[] rect) { F(1); for (var i = 0; i < (version == 0 ? 1 : 4); i++) F(rect); }
        I(version); I(2);
        I(0); I(1); I(2); F(2); Frame(0, 0, 0.5f, 0.5f); Frame(0, 0.5f, 0.5f, 1);
        I(1); I(1); I(1); F(1); Frame(0.5f, 0, 1, 1);
        // One more resource: everything after the header moves down by its entry.
        BitConverter.GetBytes(96).CopyTo(plain, 12);
        BitConverter.GetBytes(2).CopyTo(plain, 68);
        return [.. plain[..80], 0x10, 0, 0, 0, .. BitConverter.GetBytes(plain.Length + 8), 0x30, 0, 0, 0, .. BitConverter.GetBytes(96), .. plain[88..], .. BitConverter.GetBytes(sheet.Count), .. sheet];
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void SheetsAreLaidOutAgainAsAGrid(int version)
    {
        var vtf = SheetTexture(version);
        var sheet = ParticleSheet.Read(vtf)!;
        Assert.Equal([(0, 2), (1, 1)], sheet.Select(s => (s.Number, s.Frames.Count)));
        var (rgba, w, h) = ManagedVtf.Decode(vtf, 64);
        var (grid, gw, gh, columns, rows) = ParticleTexture.Grid(rgba, w, h, sheet, 64);
        Assert.Equal((8, 8, 2, 2), (gw, gh, columns, rows)); // cells as large as the largest frame
        string At(int x, int y) => string.Join(' ', grid[((y * gw + x) * 4)..((y * gw + x) * 4 + 3)]);
        Assert.All(new[] { (0, 0), (3, 3) }, p => Assert.Equal("255 0 0", At(p.Item1, p.Item2)));
        Assert.All(new[] { (4, 0), (7, 3) }, p => Assert.Equal("0 255 0", At(p.Item1, p.Item2)));
        Assert.All(new[] { (0, 4), (3, 7), (4, 4), (7, 7) }, p => Assert.Equal("0 0 255", At(p.Item1, p.Item2))); // held to the end
        Assert.Null(ParticleSheet.Read(ManagedVtfTests.Vtf(3, 0, 8, 4, 1, (n, _) => new byte[n])));
        Assert.Throws<InvalidDataException>(() => ParticleSheet.Read(vtf.AsSpan(0, vtf.Length - 4)));
    }

    /// <summary>MapLogicTests' swinging model whose "open" (3 frames at 30 per second) also does things by itself.</summary>
    static Dictionary<string, byte[]> Model(params (float Cycle, string Name, string Options)[] events)
    {
        var files = MapWorldTests.SwingingModel();
        var mdl = files["models/synth/quad.mdl"].ToList();
        var seq = BitConverter.ToInt32([.. mdl.Skip(192).Take(4)]) + 212;
        void Set(int o, byte[] d) { for (var i = 0; i < d.Length; i++) mdl[o + i] = d[i]; }
        var at = mdl.Count;
        mdl.AddRange(new byte[80 * events.Length]);
        for (var i = 0; i < events.Length; i++)
        {
            var o = at + 80 * i;
            Set(o, BitConverter.GetBytes(events[i].Cycle));
            var old = int.TryParse(events[i].Name, out var number);
            Set(o + 4, BitConverter.GetBytes(number));
            Set(o + 8, BitConverter.GetBytes(old ? 0 : 1 << 10));
            Set(o + 12, Encoding.ASCII.GetBytes(events[i].Options));
            var name = mdl.Count;
            if (!old) mdl.AddRange(Encoding.ASCII.GetBytes(events[i].Name + "\0"));
            Set(o + 76, BitConverter.GetBytes(old ? 0 : name - o));
        }
        Set(seq + 24, BitConverter.GetBytes(events.Length));
        Set(seq + 28, BitConverter.GetBytes(at - seq));
        files["models/synth/quad.mdl"] = [.. mdl];
        return files;
    }

    DropItem Import(string entities, Dictionary<string, byte[]> files)
    {
        Write("game/gameinfo.txt", "\"GameInfo\"\n{\n game \"T\"\n FileSystem\n {\n  SteamAppId 220\n  SearchPaths\n  {\n   game |gameinfo_path|.\n  }\n }\n}\n");
        foreach (var (p, d) in files) Write("game/" + p, d);
        Write("game/particles/other.pcf", Pcf(2, System("unused")));
        Write("game/particles/leaks.pcf", Pcf(2, Leak()));
        Write("game/materials/particle/drop.vmt", "\"SpriteCard\"\n{\n \"$basetexture\" \"particle/drop\"\n \"$additive\" \"1\"\n \"$overbrightfactor\" \"2\"\n}\n");
        Write("game/materials/particle/dust.vmt", "\"SpriteCard\"\n{\n \"$basetexture\" \"particle/drop\"\n}\n");
        Write("game/materials/particle/drop.vtf", SheetTexture());
        Write("game/maps/synth.bsp", MapWorldTests.World(MapWorldTests.Worldspawn + entities));
        return Assert.Single(DropImporter.Convert(Path.Combine(root, "game/maps/synth.bsp"), new() { CacheDirectory = Path.Combine(root, "cache"), SteamRoot = Path.Combine(root, "none"), Mounts = "" }).Items);
    }

    sealed class Run(Func<string, string> logic)
    {
        public readonly List<(double At, MapLogic.Effect Effect)> Effects = [];
        public readonly List<string> Log = [];
        double now;
        public Run For(double seconds)
        {
            for (var end = now + seconds; now < end; now += 0.02)
                if (logic(JsonSerializer.Serialize(new MapLogic.Input(0.02, [], []))) is { Length: > 0 } json && JsonSerializer.Deserialize<MapLogic.Output>(json) is { } o)
                {
                    Effects.AddRange(o.Effects.Select(e => (now, e)));
                    Log.AddRange(o.Log);
                }
            return this;
        }
    }

    [Fact]
    public void EntitiesStartAndStopTheirEffects()
    {
        var item = Import("""
            { "classname" "info_particle_system" "targetname" "p" "effect_name" "LEAK" "origin" "10 20 30" "angles" "0 90 0" "start_active" "1" }
            { "classname" "logic_auto" "OnMapSpawn" "p,Stop,,0.5,-1" }
            { "classname" "info_particle_system" "effect_name" "gone" "start_active" "1" }
            """, []);
        var logic = MapLogic.Open(item.Logic!);
        var setup = JsonSerializer.Deserialize<MapLogic.Setup>(logic(""))!;
        Assert.Equal(["Leak", "Dust"], setup.Particles.Select(p => p.Name));
        var leak = setup.Particles[0];
        Assert.True(leak is { Additive: true, Columns: 2, Rows: 2 });
        Assert.Equal(2, leak.ColorA[0]); // $overbrightfactor
        Assert.False(setup.Particles[1].Additive);
        Assert.True(File.Exists(Path.Combine(setup.SoundFolder, leak.Texture!)));
        Assert.Contains(leak.Texture!, item.Sounds); // or the cache would throw it away

        var run = new Run(logic).For(1);
        var started = run.Effects.Where(e => e.Effect.Start).ToList();
        Assert.Equal([(0, 0f), (1, 0.5f)], started.Select(e => (e.Effect.System, e.Effect.Delay)));
        var first = started[0].Effect;
        Assert.Equal(-1, first.E);
        Assert.Equal([10, 20, 30], first.Map);
        Assert.Equal(1, Vector3.Transform(Vector3.UnitX, new Quaternion(first.MapTurn[0], first.MapTurn[1], first.MapTurn[2], first.MapTurn[3])).Y, 0.001f);
        // The dust is over by itself; the leak has to be told.
        var (at, stop) = Assert.Single(run.Effects, e => !e.Effect.Start);
        Assert.Equal((first.Id, false), (stop.Id, stop.AtOnce));
        Assert.InRange(at, 0.6, 0.8);
        Assert.Contains(run.Log, l => l.Contains("'gone'"));
        Assert.Contains(item.Gaps, g => g is { Kind: "particle part", Name: "'spin the world'" } && g.Files.Contains("particles/leaks.pcf"));
    }

    [Fact]
    public void SparksSteamAndExplosionsAreDrawnLikeTheEngineDoes()
    {
        Write("game/materials/effects/spark.vmt", "\"UnlitGeneric\"\n{\n \"$basetexture\" \"particle/drop\"\n \"$additive\" \"1\"\n}\n");
        Write("game/materials/particle/particle_smokegrenade.vmt", "\"UnlitGeneric\"\n{\n \"$basetexture\" \"particle/drop\"\n \"$translucent\" \"1\"\n}\n");
        var item = Import("""
            { "classname" "env_spark" "targetname" "s" "Magnitude" "2" "TrailLength" "1" "origin" "0 0 50" }
            { "classname" "env_steam" "targetname" "j" "Speed" "100" "JetLength" "50" "Rate" "10" "StartSize" "4" "EndSize" "12" "InitialState" "1" }
            { "classname" "env_explosion" "targetname" "x" "iMagnitude" "100" }
            { "classname" "logic_auto" "OnMapSpawn" "s,SparkOnce,,0.5,-1" "OnMapSpawn" "j,TurnOff,,1,-1" "OnMapSpawn" "x,Explode,,0.5,-1" }
            """, []);
        var logic = MapLogic.Open(item.Logic!);
        var setup = JsonSerializer.Deserialize<MapLogic.Setup>(logic(""))!;
        MapLogic.Effect[] shown = [];
        var log = new List<string>();
        for (var i = 0; i < 100; i++)
            if (logic(JsonSerializer.Serialize(new MapLogic.Input(0.02, [[1, 0, 0, 0]], []))) is { Length: > 0 } json && JsonSerializer.Deserialize<MapLogic.Output>(json) is { } o) { shown = [.. shown, .. o.Effects]; log.AddRange(o.Log); }
        ParticleRecipe Of(MapLogic.Effect e) => setup.Particles[e.System];
        var steam = Assert.Single(shown, e => e.Start && Of(e).Name.StartsWith("env_steam"));
        Assert.Equal([0.5f, 0.5f], Of(steam).Life);
        Assert.Equal([1, 3], Of(steam).Grow);
        Assert.Single(shown, e => !e.Start && e.Id == steam.Id);
        Assert.Equal(2, shown.Count(e => Of(e).Name.StartsWith("env_spark"))); // the flash's texture isn't in this game
        Assert.Contains(item.Gaps, g => g.Name.Contains("effects/yellowflare"));
        Assert.DoesNotContain(log, l => l.Contains("not done yet"));
    }

    /// <summary>env_particlescript (d1_canals_01's scanners): a picture on a moving point, until the animation or another one takes it away.</summary>
    [Fact]
    public void AnimationsPutPicturesOnPoints()
    {
        Write("game/materials/sprites/scanner.vmt", "\"UnlitGeneric\"\n{\n \"$basetexture\" \"particle/drop\"\n \"$additive\" \"1\"\n \"$spritesize\" \"30\"\n}\n");
        var item = Import("""
            { "classname" "env_particlescript" "targetname" "swarm" "model" "models/synth/quad.mdl" "origin" "100 0 0" }
            { "classname" "logic_auto" "OnMapSpawn" "swarm,SetSequence,open,1,-1" }
            """, Model((0.25f, "6002", "Hook sprites/scanner"), (0.75f, "6003", "Hook")));
        var logic = MapLogic.Open(item.Logic!);
        var setup = JsonSerializer.Deserialize<MapLogic.Setup>(logic(""))!;
        Assert.Equal([60, 60], Assert.Single(setup.Particles).Size);
        var run = new Run(logic).For(3);
        Assert.Equal(2, run.Effects.Count);
        var (on, off) = (run.Effects[0], run.Effects[1]);
        Assert.Equal((true, 1, "hook", false), (on.Effect.Start, on.Effect.E, on.Effect.Point, on.Effect.Stays));
        Assert.Equal((false, on.Effect.Id, true), (off.Effect.Start, off.Effect.Id, off.Effect.AtOnce));
        Assert.InRange(off.At - on.At, 0.02, 1);
        Assert.DoesNotContain(run.Log, l => l.Contains("not done yet"));
    }

    /// <summary>ep1_citadel_00's blackout.mdl, which carries the player's eyes, and the arms of d3_breen_01: npc_furniture without an idle animation, and some are nothing but bones.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FurnitureWithoutAnIdleOrAMeshCarriesThings(bool bare)
    {
        var files = Model((0.75f, "1003", "1"));
        if (bare) foreach (var f in files.Keys.Where(k => k.EndsWith(".vvd") || k.EndsWith(".vtx")).ToList()) files.Remove(f);
        var item = Import("""
            { "classname" "npc_furniture" "targetname" "blackout" "model" "models/synth/quad.mdl" "origin" "100 0 0" }
            { "classname" "prop_vehicle_choreo_generic" "targetname" "seat" "model" "models/none.mdl" "origin" "100 0 0" }
            { "classname" "scripted_sequence" "targetname" "script" "m_iszEntity" "blackout" "m_iszPlay" "open" "m_fMoveTo" "0" "spawnflags" "224" "OnScriptEvent01" "seat,ExitVehicle,,0,-1" }
            { "classname" "logic_auto" "OnMapSpawn" "seat,SetParent,blackout,0,-1" "OnMapSpawn" "seat,SetParentAttachment,Hook,0.1,-1" "OnMapSpawn" "seat,EnterVehicle,,0.2,-1" "OnMapSpawn" "script,BeginSequence,,0.3,-1" }
            """, files);
        var nodes = SharpGLTF.Schema2.ModelRoot.Load(item.File).LogicalNodes.Select(n => n.Name ?? "").ToList();
        Assert.Contains(nodes, n => n.StartsWith(GltfExporter.BoneNode));
        Assert.Contains(nodes, n => n.StartsWith(GltfExporter.AttachmentNode + "hook", StringComparison.OrdinalIgnoreCase));
        var l = new MapLogic(JsonSerializer.Deserialize<MapLogicData>(File.ReadAllText(item.Logic!))!);
        l.Describe();
        var log = new List<string>();
        for (var i = 0; i < 100; i++) log.AddRange(l.Step(new(0.05, [[7, 0, 0, 0]], [])).Log);
        Assert.Contains(log, l => l.Contains("sees through #2"));
        Assert.Contains(log, l => l.Contains("their own eyes again"));
        Assert.DoesNotContain(l.World.Trace, t => t.ToString().Contains("halfway")); // the animation says when
    }

    [Fact]
    public void AnimationsStartEffectsAndSoundsByThemselves()
    {
        var files = Model((0.5f, "AE_CL_CREATE_PARTICLE_EFFECT", "Leak follow_attachment Hook"), (0f, "5004", "synth.ding"), (0f, "AE_MADE_UP", "x y"));
        files["scripts/game_sounds_manifest.txt"] = "\"game_sounds_manifest\"\n{\n \"precache_file\" \"scripts/s.txt\"\n}\n"u8.ToArray();
        files["scripts/s.txt"] = "\"synth.ding\"\n{\n \"wave\" \"ding.wav\"\n}\n"u8.ToArray();
        var item = Import("""
            { "classname" "prop_dynamic" "targetname" "oven" "model" "models/synth/quad.mdl" "origin" "100 0 0" }
            { "classname" "logic_auto" "OnMapSpawn" "oven,SetAnimation,open,1,-1" }
            """, files);
        var logic = MapLogic.Open(item.Logic!);
        logic("");
        var run = new Run(logic).For(2.5);
        var started = run.Effects.Where(e => e.Effect.Start).ToList();
        Assert.Equal(2, started.Count); // the leak and its dust, once
        var (at, e) = started[0];
        Assert.InRange(at, 1.15, 1.35);
        Assert.Equal((1, "hook", false), (e.E, e.Point, e.Stays));
        Assert.Equal(10, new Vector3(e.At[0], e.At[1], e.At[2]).Length(), 0.01f);
        Assert.Contains(run.Log, l => l.Contains("particles 'Leak' at"));
        // The attachment is in the file, though no entity asked for it.
        Assert.Contains(SharpGLTF.Schema2.ModelRoot.Load(item.File).LogicalNodes, n => n.Name == GltfExporter.AttachmentNode + "hook");
        Assert.Contains(item.Gaps, g => g is { Kind: "animation event", Name: "ae_made_up" } && g.Files.Contains("models/synth/quad.mdl"));
        // No such file here, but it was looked for.
        Assert.Contains(item.Warnings, w => w.Contains("ding.wav"));
    }
}
