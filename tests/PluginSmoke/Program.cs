using System.Runtime.Loader;
using System.Text;
using System.Text.Json;
using SourceImporter.Mod;

// Usage: PluginSmoke <plugin dir>. Exit 0 = the packaged converter works in its own load context (textures included when vtfpp's native library loads).
var plugin = args.Length > 0 ? args[0] : throw new ArgumentException("pass the staged plugin directory");
var root = Directory.CreateTempSubdirectory("rst-smoke-").FullName;
var failures = 0;
void Check(bool ok, string what) { Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}"); if (!ok) failures++; }
try
{
    var game = Directory.CreateDirectory(Path.Combine(root, "hl2")).FullName;
    void Write(string path, byte[] data) { var p = Path.Combine(game, path); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllBytes(p, data); }
    Write("gameinfo.txt", "\"GameInfo\"\n{\n game \"Smoke\"\n FileSystem\n {\n  SteamAppId 220\n  SearchPaths\n  {\n   game |gameinfo_path|.\n  }\n }\n}\n"u8.ToArray());
    foreach (var (path, data) in SyntheticModel.Files("models/synth/quad")) Write(path, data);
    Write("materials/synth/quad.vmt", "\"VertexLitGeneric\"\n{\n \"$basetexture\" \"synth/quad\"\n}\n"u8.ToArray());
    Write("materials/synth/quad.vtf", Vtf(8, 8));

    var model = Path.Combine(game, "models/synth/quad.mdl");
    Check(SourceImport.DropSniffer.Classify(model) == SourceImport.DropKind.Model, "the mod recognises the dropped model");
    var steps = new List<string>();
    var converter = new Converter(Path.Combine(Path.GetFullPath(plugin), "pipeline"));
    var json = converter.Convert(model, JsonSerializer.Serialize(new { CacheDirectory = Path.Combine(root, "cache"), Lighting = "VertexColors", Mounts = "", Flexes = true }), (_, s) => steps.Add(s));
    Console.WriteLine($"     {json}");
    var result = JsonDocument.Parse(json).RootElement;
    var item = result.GetProperty("Items")[0];
    var glb = item.GetProperty("File").GetString()!;
    var warnings = item.GetProperty("Warnings").EnumerateArray().Select(w => w.GetString()!).ToList();
    Check(result.GetProperty("Game").GetString() == "Smoke", "game found from the dropped path");
    Check(File.Exists(glb) && File.ReadAllBytes(glb).AsSpan(0, 4).SequenceEqual("glTF"u8), "wrote a .glb");
    Check(item.GetProperty("Triangles").GetInt32() == 2 && item.GetProperty("MorphTargets").GetInt32() == 4, "geometry and flexes");
    Check(steps.Count > 0, "progress reaches the caller");
    Check(AssemblyLoadContext.Default.Assemblies.All(a => a.GetName().Name is not ("SourceImport" or "SharpCompress" or "ValvePak")), "libraries stay out of the default load context");
    // Logic: a door that opens when used, straight from saved data, in the converter's own load context.
    var logicFile = Path.Combine(root, "map.logic.json");
    File.WriteAllText(logicFile, """
        {"Packs":["base"],"Brushes":{"1":{"Mins":[0,0,0],"Maxs":[64,4,128],"Hulls":[]}},"LeftHinged":[],
         "Entities":[["classname","worldspawn"],["classname","func_door","model","*1","movedir","-90 0 0","speed","100","wait","-1","spawnflags","256"]]}
        """);
    var logic = converter.OpenLogic(logicFile);
    Check(logic("").Contains("\"Usable\":[1]"), "map logic starts");
    var moved = logic("""{"Dt":0.1,"Players":[[1,0,0,0]],"Uses":[[1,1]]}""");
    Check(moved.Contains("\"E\":1") && moved.Contains("\"T\":[0,0,10]") | moved.Contains("-0,10]"), $"a used door moves {moved}");
    // Physics: a box in the air falls. Its engine must be the converter's own copy, not Resonite's.
    static string Box(float x, float y, float low, float high) => Convert.ToBase64String(Enumerable.Range(0, 8).SelectMany(i => new[] { (i & 1) == 0 ? -x : x, (i & 2) == 0 ? -y : y, (i & 4) == 0 ? low : high }).SelectMany(BitConverter.GetBytes).ToArray());
    File.WriteAllText(logicFile, "{\"Packs\":[\"base\"],\"Brushes\":{},\"LeftHinged\":[],\"Entities\":[[\"classname\",\"worldspawn\"],[\"classname\",\"prop_physics\",\"model\",\"models/a.mdl\",\"origin\",\"0 0 50\"]],"
        + $"\"Physics\":{{\"World\":[\"{Box(500, 500, -50, 0)}\"],\"Terrain\":\"\",\"Shapes\":[{{\"Hulls\":[\"{Box(8, 8, -8, 8)}\"],\"Mass\":10}}],\"Entities\":{{\"1\":0}}}}}}");
    logic = converter.OpenLogic(logicFile);
    var grabs = logic("").Contains("\"Grabs\":[[1,1]]");
    var falls = logic("""{"Dt":0.05,"Players":[],"Uses":[]}""");
    Check(grabs && falls.Contains("\"Moves\":[{\"E\":1") && AssemblyLoadContext.Default.Assemblies.All(a => a.GetName().Name != "BepuPhysics"), $"physics runs {falls}");
    // A map that can't be read is kept for the report.
    Write("maps/broken.bsp", "VBSP but nothing else"u8.ToArray());
    var kept = converter.KeepMap(Path.Combine(game, "maps/broken.bsp"), JsonSerializer.Serialize(new { CacheDirectory = Path.Combine(root, "cache"), Mounts = "" }), "smoke test");
    Check(kept.StartsWith("kept ") && Directory.GetFiles(Path.Combine(root, "logs/samples/failed-maps"), "*.bsp.gz").Length == 1, $"a broken map is kept for the report ({kept})");
    // An image inside the GLB means a VTF decoder ran: vtfpp's native one, or the managed fallback with its warning.
    var gltf = Encoding.UTF8.GetString(File.ReadAllBytes(glb));
    Check(gltf.Contains("image/jpeg") || gltf.Contains("image/png"), "texture decoded");
    Check(warnings.All(w => w.Contains("built-in decoder")), $"no unexpected warnings ({(warnings.Count == 0 ? "native" : "managed")} texture decoder)");
}
finally { Directory.Delete(root, true); }
return failures == 0 ? 0 : 1;

// VTF 7.2, BGRA8888, one mip, no thumbnail: a solid colour.
static byte[] Vtf(ushort width, ushort height)
{
    var ms = new MemoryStream();
    var w = new BinaryWriter(ms);
    w.Write("VTF\0"u8); w.Write(7); w.Write(2); w.Write(80);
    w.Write(width); w.Write(height); w.Write(0); w.Write((ushort)1); w.Write((ushort)0); w.Write(0);
    w.Write(1f); w.Write(1f); w.Write(1f); w.Write(0); w.Write(1f); // reflectivity, padding, bump scale
    w.Write(12); w.Write((byte)1);                                   // IMAGE_FORMAT_BGRA8888, mips
    w.Write(-1); w.Write((byte)0); w.Write((byte)0); w.Write((ushort)1); // no low-res image, depth 1
    w.Write(new byte[80 - ms.Length]);
    for (var i = 0; i < width * height; i++) w.Write([20, 40, 200, 255]);
    return ms.ToArray();
}
