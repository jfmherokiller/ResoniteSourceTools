using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using SourceEntities;
using SourceFormats;
using SourceFormats.Audio;
using SourceFormats.Choreo;
using SourceFormats.Models;
using SourceGltf;
using SourceImport;
using SourcePack.HalfLife2;

/// <summary>Faces and lips in scenes: a scene, a spoken .wav with lip sync, the game's phoneme expressions and a model with sliders become clips of morph target weights.</summary>
public class FaceTests
{
    static byte[] Bytes(params object[] parts)
    {
        var b = new List<byte>();
        foreach (var p in parts)
            switch (p)
            {
                case int i: b.AddRange(BitConverter.GetBytes(i)); break;
                case float f: b.AddRange(BitConverter.GetBytes(f)); break;
                case string s: b.AddRange(Encoding.ASCII.GetBytes(s)); break;
                case byte[] raw: b.AddRange(raw); break;
            }
        return [.. b];
    }

    /// <summary>The synthetic quad ("smile", "left", "right", "lid") with sliders jaw_drop, left_x, right_x (-1 to 1) and rules that move its flexes.</summary>
    static byte[] Face(byte[] mdl)
    {
        var b = mdl.ToList();
        while (b.Count % 4 != 0) b.Add(0);
        int I32(int at) => BitConverter.ToInt32([.. b.GetRange(at, 4)]);
        void Set(int at, int v) { var x = BitConverter.GetBytes(v); for (var i = 0; i < 4; i++) b[at + i] = x[i]; }
        Assert.Equal(4, I32(260));
        string[] names = ["jaw_drop", "left_x", "right_x"];
        var sliders = b.Count;
        for (var i = 0; i < 3; i++) b.AddRange(Bytes(0, 0, -1, i == 0 ? 0f : -1f, 1f));
        for (var i = 0; i < 3; i++)
        {
            Set(sliders + 20 * i, b.Count - (sliders + 20 * i));
            Set(sliders + 20 * i + 4, b.Count - (sliders + 20 * i));
            b.AddRange(Bytes(names[i], new byte[1]));
        }
        while (b.Count % 4 != 0) b.Add(0);
        // smile = min(jaw_drop, 0.75); left = left_x; right = right_x * (1 - smile)
        (int, float)[][] rules = [[(2, 0), (1, 0.75f), (14, 0)], [(2, 1)], [(2, 2), (1, 1), (3, 0), (5, 0), (6, 0)]];
        var at = b.Count;
        for (var i = 0; i < 3; i++) b.AddRange(Bytes(i, rules[i].Length, 0));
        for (var i = 0; i < 3; i++)
        {
            Set(at + 12 * i + 8, b.Count - (at + 12 * i));
            foreach (var (op, v) in rules[i]) b.AddRange(op == 1 ? Bytes(op, v) : Bytes(op, (int)v));
        }
        Set(268, 3); Set(272, sliders); Set(276, 3); Set(280, at);
        return [.. b];
    }

    /// <summary>A .vfe with one expression per (name, phoneme code).</summary>
    static byte[] Expressions(params (string Name, int Code, string Slider, float Weight)[] all)
    {
        const int Header = 108;
        var codes = all.Max(a => a.Code) + 1;
        var b = new List<byte>(new byte[Header + 24 * all.Length + 12 * all.Length + 4 * codes + 4 * all.Length]);
        void Set(int at, object v) { var x = Bytes(v); for (var i = 0; i < x.Length; i++) b[at + i] = x[i]; }
        int weights = Header + 24 * all.Length, index = weights + 12 * all.Length, keys = index + 4 * codes;
        for (var i = 0; i < codes; i++) Set(index + 4 * i, -1);
        for (var i = 0; i < all.Length; i++)
        {
            var s = Header + 24 * i;
            Set(s, b.Count - s); b.AddRange(Bytes(all[i].Name, new byte[1]));
            Set(s + 8, 1); Set(s + 20, weights + 12 * i - s);
            Set(weights + 12 * i, i); Set(weights + 12 * i + 4, all[i].Weight); Set(weights + 12 * i + 8, 1f);
            Set(index + 4 * all[i].Code, i);
            Set(keys + 4 * i, b.Count); b.AddRange(Bytes(all[i].Slider, new byte[1]));
        }
        Set(0, 'V' << 16 | 'F' << 8 | 'E');
        Set(76, all.Length); Set(80, Header); Set(88, codes); Set(92, index); Set(96, all.Length); Set(100, keys);
        return [.. b];
    }

    static byte[] Spoken(string sentence)
    {
        var audio = new byte[2 * 22050]; // two seconds
        byte[] Chunk(string id, byte[] body) => Bytes(id, body.Length, body, new byte[body.Length & 1]);
        var body = Bytes("WAVE", Chunk("fmt ", Bytes(1 | 1 << 16, 11025, 22050, 2 | 16 << 16)), Chunk("data", audio), Chunk("VDAT", Encoding.ASCII.GetBytes(sentence)));
        return Bytes("RIFF", body.Length, body);
    }

    const string Sentence = "VERSION 1.0\nPLAINTEXT\n{\nah  WORDS \n}\nWORDS\n{\nWORD uh oh 0.5 1.5\n{\n652 ah 0.500 1.000 1\n109 m 1.000 1.500 1\n}\n}\nEMPHASIS\n{\n}\nCLOSECAPTION\n{\n}\nOPTIONS\n{\nvoice_duck 0\n}\n";

    const string Scene = """
        // Choreo version 1
        actor "joe"
        {
          channel "talk"
          {
            event speak "hi"
            {
              time 1.0 3.0
              param "vo/hi.wav"
            }
            event flexanimation "look"
            {
              time 4.0 6.0
              flexanimations samples_use_time
              {
                "x" combo range -1 1
                {
                  0.5 1.0 "curve_linear_interp_to_curve_linear_interp"
                  1.5 1.0 "curve_linear_interp_to_curve_linear_interp"
                }
                {
                  0.0 1.0 "curve_hold_to_curve_hold"
                  2.0 1.0
                }
                "jaw_drop" disabled
                {
                  1.0 1.0
                }
              }
            }
            event expression "grin"
            {
              time 7.0 8.0
              param "looks"
              param2 "Grin"
            }
          }
        }
        """;

    static (MapFaces Faces, EntityLump Lump, MapScenes Scenes, Dictionary<string, byte[]> Files) Read()
    {
        var files = SyntheticModel.Files("models/synth/quad", 2);
        files["models/synth/quad.mdl"] = Face(files["models/synth/quad.mdl"]);
        files["scenes/s.vcd"] = Encoding.UTF8.GetBytes(Scene.ReplaceLineEndings("\n"));
        files["sound/vo/hi.wav"] = Spoken(Sentence);
        files["expressions/phonemes.vfe"] = Expressions(("ah", 652, "jaw_drop", 0.5f), ("m", 109, "left_x", 0.3f));
        files["expressions/looks.vfe"] = Expressions(("grin", 1, "jaw_drop", 1));
        files["maps/w.bsp"] = MapWorldTests.World(MapWorldTests.Worldspawn + """
            { "classname" "generic_actor" "targetname" "joe" "model" "models/synth/quad.mdl" }
            { "classname" "logic_choreographed_scene" "targetname" "talk" "SceneFile" "Scenes\s.vcd" }
            """);
        using var fs = ModelTests.MountMemory(files);
        var lump = EntityLump.Load(fs, "maps/w.bsp")!;
        var scenes = MapScenes.Read(lump, fs);
        return (MapFaces.Read(lump, MapLogicData.PacksOf(["hl2"]), scenes, fs, "w"), lump, scenes, files);
    }

    static float At(MapFaces.Clip c, string shape, float t)
    {
        var k = MemoryMarshal.Cast<byte, float>(c.Keys[Array.IndexOf(c.Shapes, shape)]);
        for (var i = 0; i + 3 < k.Length; i += 2) if (t <= k[i + 2]) return k[i + 1] + (k[i + 3] - k[i + 1]) * (t - k[i]) / (k[i + 2] - k[i]);
        return k[^1];
    }

    [Fact]
    public void ScenesMoveFacesAndLips()
    {
        var c = Assert.Single(Read().Faces.Clips);
        Assert.Equal(("scenes/s.vcd", "joe", "models/synth/quad.mdl"), (c.Scene, c.Actor, c.Model));
        Assert.Equal(["smile", "left"], c.Shapes); // only what is used
        // "ah" from 0.5 to 1 s of a line that begins at 1 s; ordinary speech is the expression as it is.
        Assert.Equal(0, At(c, "smile", 1.2f), 0.01f);
        Assert.Equal(0.45f, At(c, "smile", 1.55f), 0.03f); // it already leans to the next one
        Assert.InRange(At(c, "smile", 1.9f), 0.02f, 0.48f); // on its way over to "m"
        Assert.InRange(At(c, "left", 1.9f), 0.02f, 0.28f);
        Assert.Equal(0.3f, At(c, "left", 2.2f), 0.05f);
        Assert.Equal(0, At(c, "left", 2.8f), 0.01f);
        // The curve, all on the left side; -1 to 1 and nothing at the ends.
        Assert.Equal(1, At(c, "left", 5), 0.03f);
        Assert.Equal(0.5f, At(c, "left", 4.25f), 0.05f);
        // The expression, as far as the model's rule lets it.
        Assert.Equal(0.75f, At(c, "smile", 7.5f), 0.01f);
        foreach (var shape in c.Shapes) Assert.Equal(0, At(c, shape, c.Duration), 0.001f);
    }

    static Dictionary<string, byte[]> Clothes() => new Dictionary<string, string>
    {
        ["groups/people.txt"] = """
            #base "bases/all.txt"
            "people"
            {
                "models" { "models\synth\quad.mdl" {} }
                "randomize_model_flexes" { "base_faces" "faces" }
                "randomize_eye_color" {}
                "randomize_skin_texture" { "materials" { "skin" "synth/quad" "other" "synth/other" } }
                "randomize_model_hairstyle_flexes" { "hairstyles" "hair" }
            }
            """,
        ["groups/bases/all.txt"] = """
            "anything"
            {
                "randomize_secondary_color" { "material" "synth/quad" "colors" "formal_shirts" }
                "randomize_model_parts"
                {
                    "chest" { "bodygroup" "body" "disabled_by_customizations" "1" "quad.smd" { enable "trousers" enable "hat" } }
                    "chest_plain" { "bodygroup" "body" "enabled" "0" "enabled_by_customizations" { "plain" "1" } "shirt.smd" { "disables_hairstyle_flexes" "1" } }
                    "trousers" { "bodygroup" "legs" "enabled" "0" "a\some_pants.smd" { "odds" "0" } "a\some_jeans.smd" { "randomize_color" { "material" "synth/quad" "colors" "formal_jeans" } } }
                    "hat" { "bodygroup" "hat" "enabled" "0" "blank" {} }
                    "never" { "bodygroup" "nothing" "enabled" "0" "x.smd" {} }
                }
            }
            """,
        ["colors/formal_shirts.txt"] = """ "formal_shirts" { "green" { "color" "{0 255 0}" } "red" { "color" "{255 0 0}" "odds" "0" } } """,
        ["colors/formal_jeans.txt"] = """ "formal_jeans" { "blue" { "color" "{0 0 255}" } } """,
        ["flexes/faces.txt"] = """ "faces" { "smile" { "eyes" "common" "skin" "pale" } } """,
        ["flexes/hair.txt"] = """ "hair" { "left" 1 } """,
        ["eyes/common.txt"] = """ "common" { "green" { "left" "eyes\green_l" "right" "eyes\green_r" } } """,
        ["textures/skin/pale.txt"] = """ "pale" { "1" { "$basetexture" "synth/everyone" "synth/quad" { "$basetexture" "synth\pale" } } } """,
    }.ToDictionary(f => "scripts/npc_appearances/" + f.Key, f => Encoding.UTF8.GetBytes(f.Value));

    [Fact]
    public void INFRAs_people_get_dressed()
    {
        using var fs = ModelTests.MountMemory(Clothes());
        var w = new Wardrobe(fs);
        Assert.Null(w.For("models/synth/else.mdl", null, 1));
        var o = w.For("models\\synth\\quad.mdl", null, 1)!;
        Assert.Equal([("body", "quad.smd"), ("hat", ""), ("legs", "a/some_jeans.smd")], o.Parts.OrderBy(p => p.Key).Select(p => (p.Key, p.Value)));
        Assert.Equal(["left", "smile"], o.Face.Keys.Order());
        Assert.Equal("synth/pale", o.Materials["synth/quad"]["$basetexture"]);
        Assert.Equal("synth/everyone", o.Materials["synth/other"]["$basetexture"]);
        Assert.Equal("eyes/green_l", o.Materials["eye left"]["$iris"]);
        Assert.Equal(Vector3.UnitZ, Wardrobe.ColourOf(o, "synth\\quad", "a/some_jeans.smd"));
        Assert.Equal(Vector3.UnitY, Wardrobe.ColourOf(o, "synth/quad", "a\\collarshirt_sleeves.smd"));
        Assert.Null(Wardrobe.ColourOf(o, "synth/quad", "a/some_hair.smd"));
        Assert.Null(Wardrobe.ColourOf(o, "synth/other", "a/some_jeans.smd"));
        var plain = w.For("models/synth/quad.mdl", "plain", 1)!;
        Assert.Equal(["shirt.smd"], plain.Parts.Values);
        Assert.Equal(["smile"], plain.Face.Keys);
    }

    static byte[] Including(byte[] mdl, string other)
    {
        var at = mdl.Length;
        byte[] all = [.. mdl, .. BitConverter.GetBytes(8), .. BitConverter.GetBytes(8), .. Encoding.ASCII.GetBytes(other), 0];
        BitConverter.GetBytes(1).CopyTo(all, 336);
        BitConverter.GetBytes(at).CopyTo(all, 340);
        return all;
    }

    /// <summary>"*": everything a model can do, unless that is too much; what doesn't move takes two keys, and the length stays.</summary>
    [Fact]
    public void AllAnimationsComeAlongWithinReason()
    {
        var files = SyntheticModel.Files("models/synth/quad");
        files["models/synth/quad.mdl"] = Including(files["models/synth/quad.mdl"], "models/synth/idle.mdl");
        files["models/synth/idle.mdl"] = SyntheticMdl.Build([("bone0", -1), ("bone1", 0)]).Data;
        using var fs = ModelTests.MountMemory(files);
        var model = SourceModel.Load(fs, "models/synth/quad.mdl")!;
        var set = ModelAnimations.Load(fs, model.Mdl, "models/synth/quad.mdl");
        var move = set.Sample(set.Find("move")!);
        SharpGLTF.Schema2.ModelRoot Export(out GltfExportResult result)
        {
            var exporter = new GltfExporter(fs, new() { Sequences = ["*"] });
            Assert.True(exporter.AddModel("models/synth/quad.mdl"));
            var path = Path.Combine(Path.GetTempPath(), $"rst-{Guid.NewGuid():N}.glb");
            try { result = exporter.Save(path); return SharpGLTF.Schema2.ModelRoot.Load(path); }
            finally { File.Delete(path); }
        }
        var gltf = Export(out var r);
        Assert.True(r.Animations >= 2);
        var made = gltf.LogicalAnimations.Single(a => a.Name == "move");
        Assert.Equal(move.Duration, made.Duration, 1e-4f);
        var still = false;
        for (var b = 0; b < 2; b++)
        {
            var node = gltf.LogicalNodes.Single(n => n.Name == $"bone{b}");
            var (at, turn) = (made.FindTranslationChannel(node).GetTranslationSampler(), made.FindRotationChannel(node).GetRotationSampler());
            still |= at.GetLinearKeys().Count() == 2 || turn.GetLinearKeys().Count() == 2;
            for (var f = 0; f < move.FrameCount; f++)
            {
                Assert.True(Vector3.Distance(move.Frames[f][b].Position, at.CreateCurveSampler().GetPoint(f / move.Fps)) < 1e-4f);
                Assert.True(MathF.Abs(Quaternion.Dot(move.Frames[f][b].Rotation, turn.CreateCurveSampler().GetPoint(f / move.Fps))) > 0.9999f);
            }
        }
        Assert.True(still);

        var most = GltfExporter.MostKeys;
        try
        {
            GltfExporter.MostKeys = 12; // enough for one of them
            Export(out r);
            Assert.Equal(1, r.Animations);
            Assert.Contains(r.Warnings, w => w.Contains("left out"));
        }
        finally { GltfExporter.MostKeys = most; }
    }

    /// <summary>Another skin and a face for good, in the file.</summary>
    [Fact]
    public void WhatPeopleWearIsInTheFile()
    {
        (string[] Materials, Vector3[] Places) Export(bool dressed)
        {
            var (_, _, _, files) = Read();
            if (dressed) foreach (var (name, bytes) in Clothes()) files[name] = bytes;
            // The model gets an idle animation, or it would be a statue.
            files["models/synth/quad.mdl"] = Including(files["models/synth/quad.mdl"], "models/synth/idle.mdl");
            files["models/synth/idle.mdl"] = Encoding.Latin1.GetBytes(Encoding.Latin1.GetString(SyntheticMdl.Build([("bone0", -1), ("bone1", 0)], prefix: "some").Data).Replace("somemove", "ACT_IDLE"));
            files["materials/synth/quad.vmt"] = Encoding.UTF8.GetBytes("VertexLitGeneric { $basetexture synth/quad }");
            foreach (var t in new[] { "quad", "pale" }) files[$"materials/synth/{t}.vtf"] = ManagedVtfTests.Vtf(2, 12, 4, 4, 1, (_, _) => [.. Enumerable.Repeat(new byte[] { 40, 80, t == "pale" ? (byte)250 : (byte)10, 255 }, 16).SelectMany(x => x)]);
            using var fs = ModelTests.MountMemory(files);
            var exporter = new GltfExporter(fs, new() { EntityNodes = true, SkinnedCharacters = true, IsCharacter = e => e.ClassName == "generic_actor", EntitySequences = _ => ["ACT_IDLE"] });
            Assert.True(exporter.AddMap("maps/w.bsp"));
            Assert.Equal(1, exporter.Characters);
            var path = Path.Combine(Path.GetTempPath(), $"rst-{Guid.NewGuid():N}.glb");
            try
            {
                exporter.Save(path);
                var node = SharpGLTF.Schema2.ModelRoot.Load(path).LogicalNodes.Single(n => n.Name?.StartsWith(GltfExporter.CharacterNode, StringComparison.Ordinal) == true);
                var prim = Assert.Single(node.Mesh.Primitives);
                return ([prim.Material.Name], [.. prim.GetVertexAccessor("POSITION").AsVector3Array()]);
            }
            finally { File.Delete(path); }
        }
        var (plain, dressed) = (Export(false), Export(true));
        Assert.DoesNotContain("pale", plain.Materials[0]);
        Assert.Contains("pale", dressed.Materials[0]);
        var moved = plain.Places.Where(p => !dressed.Places.Any(d => Vector3.Distance(p, d) < 1e-4f)).Count();
        Assert.Equal(3, moved); // the smile moves two corners, the hair one
    }

    [Fact]
    public void FacesGetTheirShapesAndPlayAlong()
    {
        var (faces, lump, scenes, files) = Read();
        using var fs = ModelTests.MountMemory(files);
        var exporter = new GltfExporter(fs, new() { EntityNodes = true, SkinnedCharacters = true, IsCharacter = e => e.ClassName == "generic_actor", EntitySequences = _ => ["ACT_IDLE"], EntityFaces = faces.ShapesOf });
        Assert.True(exporter.AddMap("maps/w.bsp"));
        var path = Path.Combine(Path.GetTempPath(), $"rst-{Guid.NewGuid():N}.glb");
        try
        {
            var r = exporter.Save(path);
            Assert.True(r.MorphTargets > 0 || exporter.Characters == 0, "a character without its face");
            if (r.MorphTargets > 0)
            {
                var node = SharpGLTF.Schema2.ModelRoot.Load(path).LogicalNodes.Single(n => n.Name?.StartsWith(GltfExporter.FaceNode, StringComparison.Ordinal) == true);
                Assert.Equal(["smile", "left"], node.Mesh.Extras["targetNames"]!.AsArray().Select(n => n!.GetValue<string>()));
            }
        }
        finally { File.Delete(path); }

        var l = new MapLogic(MapLogicData.Create(BspFile.Load(fs, "maps/w.bsp")!, lump, ["hl2"], _ => null) with { Scenes = scenes.Scenes, Faces = faces });
        Assert.Equal(["models/synth/quad.mdl"], l.Describe().Faced.Values);
        List<MapLogic.Face> Run(double seconds)
        {
            var all = new List<MapLogic.Face>();
            for (var t = 0.0; t < seconds - 1e-9; t += 0.02) all.AddRange(l.Step(new(0.02, [], [])).Faces);
            return all;
        }
        Assert.Empty(Run(0.1));
        l.World.Input("talk", "Start");
        var one = Assert.Single(Run(2));
        Assert.Equal((0, 1f), (one.Clip, one.Rate));
        Assert.InRange(one.From, 0, 0.05f);
        l.World.Input("talk", "Pause");
        Assert.Equal(0, Assert.Single(Run(1)).Rate);
        l.World.Input("talk", "Resume");
        one = Assert.Single(Run(1));
        Assert.Equal(1, one.Rate);
        Assert.InRange(one.From, 1.9f, 2.1f);
        l.World.Input("talk", "Cancel");
        Assert.Equal(-1, Assert.Single(Run(1)).Clip);
    }

    [Fact]
    public void LipSyncIsReadPastWhatElseTheFileHolds()
    {
        var lips = LipSync.Read(Spoken(Sentence.Replace("EMPHASIS\n{\n", "EMPHASIS\n{\n0.5 1.0\n")))!;
        Assert.Equal([new(652, 0.5f, 1), new(109, 1, 1.5f)], lips.Phonemes);
        Assert.Equal(1, lips.Strength(0.5f, 2), 0.01f);
        Assert.Equal(0.5f, lips.Strength(2, 2), 0.01f);
        Assert.Null(LipSync.Read(Spoken("VERSION 1.0\n")));
        Assert.Null(LipSync.Read([1, 2, 3]));
        Assert.Throws<InvalidDataException>(() => ExpressionFile.Read([0, 0]));
    }

    /// <summary>Alyx, when Half-Life 2 is installed: nothing moves at rest, and a blink shuts both eyes all the way.</summary>
    [Fact]
    public void InstalledFacesRestAndBlink()
    {
        using var fs = BspGeometryTests.Mount("Half-Life 2/hl2", "hl2");
        if (fs is null) return;
        var rig = new FaceRig(SourceModel.Load(fs, "models/alyx.mdl")!.Mdl);
        var sliders = new float[rig.Sliders.Count];
        Assert.All(rig.Weights(sliders), w => Assert.Equal(0, w, 0.01f));
        sliders[rig.Slider("blink")] = 1;
        var shut = rig.Weights(sliders).Select((w, i) => (w, Name: rig.NameOf(i))).Where(s => s.w > 0.01f).ToList();
        Assert.Equal(2, shut.Count);
        Assert.All(shut, s => { Assert.StartsWith("upper_", s.Name); Assert.Equal(1, s.w, 0.02f); });
        using var phonemes = fs.Open("expressions/phonemes.vfe");
        Assert.NotNull(phonemes);
        // On someone in a map: the face is a mesh of its own, with only the shapes asked for.
        var files = new Dictionary<string, byte[]> { ["maps/w.bsp"] = MapWorldTests.World(MapWorldTests.Worldspawn + "{ \"classname\" \"npc_alyx\" \"model\" \"models/alyx.mdl\" }\n") };
        foreach (var name in fs.Enumerate("models").Where(f => f.StartsWith("models/alyx", StringComparison.Ordinal)))
        {
            using var s = fs.Open(name)!;
            using var copy = new MemoryStream();
            s.CopyTo(copy);
            files[name] = copy.ToArray();
        }
        using var small = ModelTests.MountMemory(files);
        var exporter = new GltfExporter(small, new() { EntityNodes = true, SkinnedCharacters = true, IsCharacter = _ => true, EntitySequences = _ => ["ACT_IDLE"], EntityFaces = _ => shut.Select(s => s.Name).ToHashSet() });
        Assert.True(exporter.AddMap("maps/w.bsp"));
        var path = Path.Combine(Path.GetTempPath(), $"rst-{Guid.NewGuid():N}.glb");
        try
        {
            Assert.Equal(2, exporter.Save(path).MorphTargets);
            var node = SharpGLTF.Schema2.ModelRoot.Load(path).LogicalNodes.Single(n => n.Name?.StartsWith(GltfExporter.FaceNode, StringComparison.Ordinal) == true);
            Assert.All(node.Mesh.Primitives, p => Assert.Equal(2, p.MorphTargetsCount));
        }
        finally { File.Delete(path); }
        using var m = new MemoryStream();
        phonemes.CopyTo(m);
        Assert.NotNull(ExpressionFile.Read(m.ToArray()).Find('m'));
    }
}
