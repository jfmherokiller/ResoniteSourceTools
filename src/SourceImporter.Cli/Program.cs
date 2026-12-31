using SourceFormats;
using SourceFormats.Materials;
using SourceFormats.Textures;
using SourceFs;

// Usage:
//   probe <gameinfo.txt> [base dir]   mount a game and report search paths + content format versions
//   find  <gameinfo.txt> <path>       show which mount serves a file (--all: every mount holding it, first wins)
//   ls    <gameinfo.txt> <dir> [ext]  list files under a dir with the mount serving each
//   get   <gameinfo.txt> <path> [out] copy a file out of the game (loose or packed) into the current folder, or to out; for your own study, don't share it
//   sound <gameinfo.txt> <name>...    where a soundscript entry or sound file comes from, and whether it can be read
//   material <gameinfo.txt> <name>    expand a VMT (patch/fallbacks) and list its textures with the mount and VTF header of each
//   look  <gameinfo.txt> <models/x.mdl|material>...  why something looks wrong: its materials as the game has them, and what becomes of them here; text to paste into a bug report
//   vtf   <gameinfo.txt> <path>       VTF header (version, format, size, mips, frames, faces) via vtfpp
//   mdl   <gameinfo.txt> <path> [out.obj]  studio model summary (bones, bodygroups, materials, sequences); writes a spot-check OBJ
//   mdl   <gameinfo.txt> --scan [dir]      decode every .mdl under dir (default models) and report versions and failures
//   entities <gameinfo.txt> <map>      entity lump summary: class counts, connections, unresolved I/O targets (map = x, maps/x.bsp or a .bsp on disk)
//   entities <gameinfo.txt> --scan [dir] parse every map under dir (default maps) and report totals, warnings and failures
//   bsp   <gameinfo.txt> <map> [out.obj]  geometry + displacement lumps (versions, strides, counts, cross-reference problems); writes a spot-check OBJ
//   bsp   <gameinfo.txt> --scan [dir]  read every map's geometry under dir (default maps) and report layouts, problems and failures
//   props <gameinfo.txt> <map>        static (sprp) and detail (dprp) prop game lumps: versions, strides, model counts, cross-reference problems
//   props <gameinfo.txt> --scan [dir] read every map's prop lumps under dir (default maps) and report layouts, problems and failures
//   packs <gameinfo.txt> <map>         unhandled-class report: which classes the active game packs handle (FGD file per class)
//   packs <gameinfo.txt> --scan [dir]  the same report merged over every map under dir (default maps)
//   packgen <gameinfo.txt> <x.fgd> <out.cs>  handler stubs + schemas for the classes defined in x.fgd (first defined there; --redefined adds classes it redefines, --used keeps only classes the maps use)
//                                     --merge-fgd <root> (repeatable) unions another branch's FGD chain into the schemas and class list,
//                                     --used-in <gameinfo> (repeatable, implies --used) also counts that game's maps
//   coverage <gameinfo.txt> [dir]      every map under dir (default maps) through mount → geometry → displacements → props → models →
//                                     materials (VTF decode) → entities → packs → logic; --title <t> --out <x.md> writes the markdown section,
//                                     --own keeps maps served from the game's own dir, --no-decode parses textures without decoding, --logic-seconds <s> (default 30, 0 skips)
//   export <gameinfo.txt> <map|models/x.mdl> <out.glb>  glTF binary for Resonite's stock importer (drag the .glb into Resonite). Maps: world,
//                                     displacements, brush entities, static props, model entities. Models: skinned with their skeleton.
//                                     --max-texture <n> (default 1024), --no-props, --no-entities, --no-normals, --static, --skin <n>, --bodygroup <n>,
//                                     --sequence <label> (repeatable; "*" = all supported) adds sampled skeletal animations (docs/animation.md),
//                                     --blend <x>,<y> picks the blend grid cell of blended sequences (default: middle cell),
//                                     --bind-pose keeps a non-Z-up bind pose as stored (default: posed upright like sequence 0, e.g. SFM TF2 players),
//                                     --flexes adds the model's flexes as named morph targets, --lights adds a map's light entities,
//                                     --sky adds the 2D sky box and full-size 3D sky, --collision adds player collision meshes
//                                     (--solid-doors includes doors), --split <units> splits the world on a grid,
//                                     --lighting none|vertex|atlas bakes vrad light into maps (default none; docs/lighting.md), --light-styles
//                                     initial|static|all, --light-scale <x>, --srgb-colors, --atlas-density <texels per luxel> (4), --atlas-size <n> (4096), --ldr
//   anim  <gameinfo.txt> <models/x.mdl>  sequences of the model and its $includemodels with frames, fps, flags and export support
//   anim  <gameinfo.txt> --scan [dir]  decode every animation under dir (default models): layouts, track flags, unsupported and bad data
//   drop  <x.bsp|x.mdl|x.vpk>         what the mod does with a dropped file: find its game, convert to a cached .glb and print the path
//                                     (--default-game <gameinfo|appid> for files outside a game, --cache <dir>, plus the export options)
//   profiles                          list built-in game profiles
// Options: --profile <key> forces a game profile, --dialect Sdk2013|Modern forces the gameinfo dialect,
//          --language <name> mounts that language's dirs (default english), --no-addons skips addon VPKs,
//          --mounts <cfg> mounts other games below this one (default: MountConfig.DefaultPath if it exists), --no-mounts skips it,
//          --steam-root <dir> is the Steam install whose libraries the config's AppIds are looked up in,
//          --lump-tag <c> picks lump files maps/<map>_<c>_N.lmp for `entities` (default l; L4D2 also ships s = scavenge, h = survival),
//          --map <maps/x.bsp> mounts that map's pakfile first (cubemap patch materials), --ldr / --dxlevel <n> pick VMT fallbacks,
//          --packs <dir> loads game packs from dir (default packs/ next to the CLI), --fgd <path> (repeatable) replaces the
//          FGD roots found in <game>/bin, --namespace <ns> names the packgen namespace.
string? profileKey = null; GameInfoDialect? dialectOverride = null;
string? mountsPath = null, steamRoot = null; var noMounts = false;
var options = MountOptions.Default; var all = false;
string? mapPath = null; var lumpTag = "l"; var materialOptions = MaterialOptions.Default;
string? packDir = null, stubNamespace = null; var fgdPaths = new List<string>(); var mergeFgds = new List<string>(); var usedIn = new List<string>(); var usedOnly = false; var redefinitions = false;
string defaultGame = "", cacheDir = SourceImport.DropImporter.DefaultCacheDirectory;
string? title = null, outPath = null; var decode = true; var own = false; var logicSeconds = 30.0;
var gltf = new SourceGltf.GltfExportOptions();
var rest = new List<string>();
for (var i = 0; i < args.Length; i++)
{
    if (args[i] == "--profile" && i + 1 < args.Length) profileKey = args[++i];
    else if (args[i] == "--language" && i + 1 < args.Length) options = options with { Language = args[++i] };
    else if (args[i] == "--no-addons") options = options with { Addons = false };
    else if (args[i] == "--default-game" && i + 1 < args.Length) defaultGame = args[++i];
    else if (args[i] == "--cache" && i + 1 < args.Length) cacheDir = args[++i];
    else if (args[i] == "--all") all = true;
    else if (args[i] == "--mounts" && i + 1 < args.Length) mountsPath = args[++i];
    else if (args[i] == "--no-mounts") noMounts = true;
    else if (args[i] == "--steam-root" && i + 1 < args.Length) steamRoot = args[++i];
    else if (args[i] == "--map" && i + 1 < args.Length) mapPath = args[++i];
    else if (args[i] == "--lump-tag" && i + 1 < args.Length) lumpTag = args[++i];
    else if (args[i] == "--packs" && i + 1 < args.Length) packDir = args[++i];
    else if (args[i] == "--fgd" && i + 1 < args.Length) fgdPaths.Add(args[++i]);
    else if (args[i] == "--namespace" && i + 1 < args.Length) stubNamespace = args[++i];
    else if (args[i] == "--merge-fgd" && i + 1 < args.Length) mergeFgds.Add(args[++i]);
    else if (args[i] == "--used-in" && i + 1 < args.Length) { usedIn.Add(args[++i]); usedOnly = true; }
    else if (args[i] == "--used") usedOnly = true;
    else if (args[i] == "--redefined") redefinitions = true;
    else if (args[i] == "--title" && i + 1 < args.Length) title = args[++i];
    else if (args[i] == "--out" && i + 1 < args.Length) outPath = args[++i];
    else if (args[i] == "--no-decode") decode = false;
    else if (args[i] == "--max-texture" && i + 1 < args.Length && int.TryParse(args[i + 1], out var mt)) { gltf = gltf with { MaxTextureSize = mt }; i++; }
    else if (args[i] == "--no-props") gltf = gltf with { StaticProps = false };
    else if (args[i] == "--no-entities") gltf = gltf with { ModelEntities = false, BrushEntities = false };
    else if (args[i] == "--no-normals") gltf = gltf with { NormalMaps = false };
    else if (args[i] == "--flexes") gltf = gltf with { Flexes = true };
    else if (args[i] == "--lights") gltf = gltf with { Lights = true };
    else if (args[i] == "--sky") gltf = gltf with { Skybox = true };
    else if (args[i] == "--collision") gltf = gltf with { Collision = true };
    else if (args[i] == "--solid-doors") gltf = gltf with { SolidDoors = true };
    else if (args[i] == "--split" && i + 1 < args.Length && int.TryParse(args[i + 1], out var splitArg)) { gltf = gltf with { SplitUnits = splitArg }; i++; }
    else if (args[i] == "--static") gltf = gltf with { Skinning = false };
    else if (args[i] == "--bind-pose") gltf = gltf with { EnginePose = false };
    else if (args[i] == "--skin" && i + 1 < args.Length && int.TryParse(args[i + 1], out var skinArg)) { gltf = gltf with { Skin = skinArg }; i++; }
    else if (args[i] == "--bodygroup" && i + 1 < args.Length && int.TryParse(args[i + 1], out var bgArg)) { gltf = gltf with { Bodygroup = bgArg }; i++; }
    else if (args[i] == "--sequence" && i + 1 < args.Length) gltf = gltf with { Sequences = [.. gltf.Sequences, args[++i]] };
    else if (args[i] == "--blend" && i + 1 < args.Length && args[i + 1].Split(',') is [var bx, var by] && int.TryParse(bx, out var blendX) && int.TryParse(by, out var blendY))
    { gltf = gltf with { BlendCell = (blendX, blendY) }; i++; }
    else if (args[i] == "--own") own = true;
    else if (args[i] == "--logic-seconds" && i + 1 < args.Length && double.TryParse(args[i + 1], System.Globalization.CultureInfo.InvariantCulture, out var ls)) { logicSeconds = ls; i++; }
    else if (args[i] == "--ldr") { materialOptions = materialOptions with { Hdr = false }; gltf = gltf with { LightingHdr = false }; }
    else if (args[i] == "--lighting" && i + 1 < args.Length)
    {
        var mode = args[++i].ToLowerInvariant() switch { "none" => SourceGltf.BakedLighting.None, "vertex" => SourceGltf.BakedLighting.VertexColors, "atlas" => SourceGltf.BakedLighting.Atlas, _ => (SourceGltf.BakedLighting?)null };
        if (mode is null) { Console.Error.WriteLine($"unknown lighting mode '{args[i]}' (none, vertex, atlas)"); return 1; }
        gltf = gltf with { Lighting = mode.Value };
    }
    else if (args[i] == "--light-styles" && i + 1 < args.Length)
    {
        if (!Enum.TryParse<SourceGltf.LightStyleSelection>(args[++i], true, out var sel)) { Console.Error.WriteLine($"unknown light style selection '{args[i]}' (initial, static, all)"); return 1; }
        gltf = gltf with { LightStyles = sel };
    }
    else if (args[i] == "--light-scale" && i + 1 < args.Length && float.TryParse(args[i + 1], System.Globalization.CultureInfo.InvariantCulture, out var lsc)) { gltf = gltf with { LightingScale = lsc }; i++; }
    else if (args[i] == "--srgb-colors") gltf = gltf with { VertexColorsSrgb = true };
    else if (args[i] == "--atlas-density" && i + 1 < args.Length && int.TryParse(args[i + 1], out var ad) && ad > 0) { gltf = gltf with { AtlasTexelsPerLuxel = ad }; i++; }
    else if (args[i] == "--atlas-size" && i + 1 < args.Length && int.TryParse(args[i + 1], out var asz) && asz >= 64) { gltf = gltf with { AtlasSize = asz }; i++; }
    else if (args[i] == "--dxlevel" && i + 1 < args.Length && int.TryParse(args[i + 1], out var dx)) { materialOptions = materialOptions with { DxLevel = dx }; i++; }
    else if (args[i] == "--dialect" && i + 1 < args.Length)
    {
        if (!Enum.TryParse<GameInfoDialect>(args[++i], true, out var d)) { Console.Error.WriteLine($"unknown dialect '{args[i]}'"); return 1; }
        dialectOverride = d;
    }
    else rest.Add(args[i]);
}

if (rest is ["profiles", ..])
{
    foreach (var p in GameProfiles.All)
        Console.WriteLine($"{p.Key,-12} {p.Dialect,-8} {p.Branch,-8} appid={string.Join(',', p.AppIds)}  {p.Name}");
    return 0;
}
if (rest.Count < 2) { Console.Error.WriteLine("usage: probe|find <gameinfo.txt> [args] [--profile key] [--dialect Sdk2013|Modern] [--language name] [--no-addons] [--all] [--mounts cfg|--no-mounts] [--steam-root dir] [--map maps/x.bsp] [--ldr] [--dxlevel n] | material|vtf|mdl <gameinfo.txt> <name> | mdl <gameinfo.txt> --scan [dir] | entities <gameinfo.txt> <map>|--scan [dir] | bsp <gameinfo.txt> <map> [out.obj]|--scan [dir] | props <gameinfo.txt> <map>|--scan [dir] | packs <gameinfo.txt> <map>|--scan [dir] [--packs dir] [--fgd x.fgd] | packgen <gameinfo.txt> <x.fgd> <out.cs> [--namespace ns] [--used] [--redefined] | profiles"); return 1; }

// Same path as the mod's drag-and-drop: no gameinfo needed, the game is found from the file.
if (rest[0] == "drop")
{
    try
    {
        var dropped = SourceImport.DropImporter.Convert(rest[1], new SourceImport.DropOptions
        {
            MaxTextureSize = gltf.MaxTextureSize, Lighting = gltf.Lighting, VertexColorsSrgb = gltf.VertexColorsSrgb, Lights = gltf.Lights, Flexes = gltf.Flexes, SolidDoors = gltf.SolidDoors,
            StaticProps = gltf.StaticProps, Sequences = gltf.Sequences, SteamRoot = steamRoot, Mounts = noMounts ? "" : mountsPath, DefaultGame = defaultGame, CacheDirectory = cacheDir,
        });
        Console.WriteLine($"game: {dropped.Game ?? "none"}");
        foreach (var n in dropped.Notes) Console.Error.WriteLine($"note: {n}");
        foreach (var i in dropped.Items)
        {
            Console.WriteLine($"{i.Name}: {i.File} ({(i.IsMap ? "map" : "model")}, {i.Triangles} triangles, {i.Animations} animations, {i.MorphTargets} morph targets{(i.Cached ? ", cached" : "")})");
            foreach (var w in i.Warnings.Take(40)) Console.Error.WriteLine($"warning: {w}");
        }
        return 0;
    }
    catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { Console.Error.WriteLine($"{rest[1]}: {e.Message}"); return 1; }
}

var info = GameInfo.Load(rest[1]);
var baseDir = rest.Count > 2 && rest[0] == "probe" ? rest[2] : Path.GetDirectoryName(info.GameInfoDirectory)!;
GameProfile profile;
try { profile = GameProfiles.Resolve(info, profileKey, dialectOverride); }
catch (ArgumentException e) { Console.Error.WriteLine(e.Message); return 1; }
using var fs = SearchPathResolver.Mount(info, baseDir, profile, options);
foreach (var w in fs.Warnings) Console.Error.WriteLine($"mount warning: {w}");

// Cross-game mounts: problems are reported, never fatal (a missing app just doesn't mount).
var mountReport = new List<string>();
if (!noMounts && (mountsPath ?? (File.Exists(MountConfig.DefaultPath) ? MountConfig.DefaultPath : null)) is { } cfgPath)
{
    try
    {
        var cfg = MountConfig.Load(cfgPath);
        mountReport.AddRange(cfg.Warnings.Select(w => $"warning: {w}"));
        mountReport.AddRange(cfg.Apply(fs, steamRoot, options).Select(r => r.ToString()));
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException or ValveKeyValue.KeyValueException)
    { mountReport.Add($"mount config {cfgPath}: {e.Message}"); }
    foreach (var line in mountReport) Console.Error.WriteLine($"mount {line}");
}

using var mapPak = mapPath is null ? null : BspPakfileProvider.MountMap(fs, mapPath);
if (mapPath is not null && mapPak is null) Console.Error.WriteLine($"map {mapPath} not found or has no pakfile");

switch (rest[0])
{
    case "probe":
        Console.WriteLine($"{info.Game} appid={info.SteamAppId} profile={profile.Key} ({profile.MatchedBy}) dialect={profile.Dialect} engine={EngineProfile.For(profile).Name}");
        foreach (var m in fs.Mounts) Console.WriteLine($"  [{string.Join('+', m.PathIds)}] {m.Provider.Name}");
        var bsps = fs.Enumerate("maps", "bsp").Take(50).ToList();
        // Bad files (e.g. a 0-byte loose map) count as "unreadable" instead of aborting the probe.
        foreach (var g in bsps.Select(b =>
                     {
                         using var s = fs.Open(b)!; using var ms = new MemoryStream(); s.CopyTo(ms); ms.Position = 0;
                         try { var i = BspProbe.Read(ms); return $"v{i.Version} {i.Layout} sprp={i.StaticPropVersion}"; }
                         catch (Exception e) when (e is InvalidDataException or EndOfStreamException) { return "unreadable"; }
                     })
                     .GroupBy(k => k))
            Console.WriteLine($"  bsp {g.Key}: {g.Count()}");
        foreach (var g in fs.Enumerate("models", "mdl").Take(200).Select(p => { using var s = fs.Open(p)!; var h = new byte[8]; s.ReadExactly(h); return HeaderProbes.MdlVersion(h); }).GroupBy(v => v))
            Console.WriteLine($"  mdl v{g.Key}: {g.Count()}");
        return 0;
    case "ls" when rest.Count > 2:
        foreach (var f in fs.Enumerate(rest[2], rest.Count > 3 ? rest[3] : null))
            Console.WriteLine($"{f}\t{fs.Find(f)?.Provider.Name}");
        return 0;
    case "find" when rest.Count > 2 && all:
        var holders = fs.Mounts.Where(m => m.Provider.Exists(rest[2])).ToList();
        foreach (var m in holders) Console.WriteLine($"{m.Provider.Name} ({m.Origin})");
        return holders.Count == 0 ? 2 : 0;
    case "find" when rest.Count > 2:
        var hit = fs.Find(rest[2]);
        Console.WriteLine(hit is null ? "not found" : $"{hit.Provider.Name} ({hit.Origin})");
        return hit is null ? 2 : 0;
    case "get" when rest.Count > 2:
    {
        using var source = fs.Open(SourcePath.Normalize(rest[2]));
        if (source is null) { Console.Error.WriteLine($"{rest[2]}: not found"); return 1; }
        var to = rest.Count > 3 ? rest[3] : Path.GetFileName(SourcePath.Normalize(rest[2]));
        if (File.Exists(to)) { Console.Error.WriteLine($"{to} is there already"); return 1; }
        using (var copy = File.Create(to)) source.CopyTo(copy);
        Console.WriteLine($"{Path.GetFullPath(to)} ({new FileInfo(to).Length} bytes, from {fs.Find(SourcePath.Normalize(rest[2]))!.Provider.Name})");
        return 0;
    }
    case "sound" when rest.Count > 2:
    {
        var scripts = SourceFormats.Audio.SoundScripts.Load(fs);
        Console.WriteLine($"{scripts.Sounds.Count} soundscript entries");
        foreach (var w in scripts.Warnings) Console.WriteLine($"  {w}");
        foreach (var name in rest.Skip(2))
        {
            var script = SourceFormats.Audio.SoundScripts.IsFile(name) ? null : scripts.Find(name);
            if (script is null && !SourceFormats.Audio.SoundScripts.IsFile(name)) { Console.WriteLine($"{name}: no such entry"); continue; }
            Console.WriteLine(script is null ? name : $"{name}: volume {script.Volume}, pitch {script.Pitch}, level {script.Level}, {script.Waves.Count} file(s)");
            foreach (var wave in script?.Waves ?? [SourceFormats.Audio.SoundScripts.WavePath(name) ?? name])
            {
                var found = new[] { wave, Path.ChangeExtension(wave, ".mp3"), Path.ChangeExtension(wave, ".wav") }.Select(w => $"sound/{w}").FirstOrDefault(w => fs.Find(w) is not null);
                if (found is null) { Console.WriteLine($"  sound/{wave}: not found"); continue; }
                using var s = fs.Open(found)!;
                using var m = new MemoryStream();
                s.CopyTo(m);
                try { var a = SourceFormats.Audio.SoundWave.Read(m.ToArray()); Console.WriteLine($"  {found}: {a.Seconds:0.0} s, {a.Channels} channel(s), {a.Rate} Hz{(a.LoopStart is null ? "" : ", loops")} [{fs.Find(found)!.Provider.Name}]"); }
                catch (InvalidDataException e) { Console.WriteLine($"  {found}: can't be read: {e.Message}"); }
            }
        }
        return 0;
    }
    case "material" when rest.Count > 2:
    {
        var loader = new MaterialLoader(fs, materialOptions);
        VmtMaterial? mat;
        try { mat = loader.Load(rest[2]); }
        catch (InvalidDataException e) { Console.Error.WriteLine($"{Vmt.MaterialPath(rest[2])}: {e.Message}"); return 1; }
        if (mat is null) { Console.Error.WriteLine($"{Vmt.MaterialPath(rest[2])}: not found"); return 2; }
        Console.WriteLine($"{Vmt.MaterialPath(rest[2])} ({fs.Find(Vmt.MaterialPath(rest[2]))?.Provider.Name})");
        Console.WriteLine($"  shader {mat.Shader}");
        foreach (var inc in mat.Includes) Console.WriteLine($"  include {inc} ({fs.Find(inc)?.Provider.Name})");
        if (mat.AppliedBlocks.Count > 0) Console.WriteLine($"  applied {string.Join(", ", mat.AppliedBlocks)}");
        if (mat.SkippedBlocks.Count > 0) Console.WriteLine($"  skipped {string.Join(", ", mat.SkippedBlocks)}");
        foreach (var w in mat.Warnings) Console.WriteLine($"  warning {w}");
        foreach (var (k, v) in mat.Parameters.OrderBy(p => p.Key, StringComparer.Ordinal)) Console.WriteLine($"  {k} = {v}");
        foreach (var b in mat.Blocks) Console.WriteLine($"  block {b.Key} ({b.Children.Count} entries)");
        var textures = loader.ResolveTextures(mat);
        foreach (var t in textures)
        {
            var detail = t.Resolution switch
            {
                TextureResolution.File => $"{t.Path} ({t.Origin})",
                _ => t.Resolution.ToString(),
            };
            Console.WriteLine($"  texture {t.Parameter} \"{t.Value}\" -> {detail}");
            if (t.Resolution != TextureResolution.File) continue;
            try { using var vtf = loader.OpenTexture(t); Console.WriteLine($"          {vtf}"); }
            catch (InvalidDataException e) { Console.WriteLine($"          unreadable: {e.Message}"); }
        }
        return textures.Any(t => t.Resolution == TextureResolution.Missing) ? 3 : 0;
    }
    case "look" when rest.Count > 2:
    {
        var look = new SourceGltf.GltfMaterials(fs, new SourceGltf.GltfExportOptions { MaxTextureSize = 1024 });
        foreach (var what in rest.Skip(2))
        {
            if (!what.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase)) { foreach (var line in look.Explain(what)) Console.WriteLine(line); continue; }
            SourceFormats.Models.SourceModel? model;
            try { model = SourceFormats.Models.SourceModel.Load(fs, SourcePath.Normalize(what)); }
            catch (InvalidDataException e) { Console.WriteLine($"{what}: {e.Message}"); continue; }
            if (model is null) { Console.WriteLine($"{what}: not found"); continue; }
            Console.WriteLine($"== {what}");
            foreach (var name in model.ResolveMaterials(fs).Distinct()) foreach (var line in look.Explain(name)) Console.WriteLine(line);
        }
        return 0;
    }
    case "vtf" when rest.Count > 2:
    {
        using var s = fs.Open(rest[2]);
        if (s is null) { Console.Error.WriteLine($"{rest[2]}: not found"); return 2; }
        try
        {
            using var vtf = VtfTexture.Load(s, rest[2]);
            Console.WriteLine($"{rest[2]} ({fs.Find(rest[2])?.Provider.Name})");
            Console.WriteLine($"  {vtf}");
            Console.WriteLine($"  flags {vtf.Flags} reflectivity {vtf.Reflectivity}");
            return 0;
        }
        catch (InvalidDataException e) { Console.Error.WriteLine($"{rest[2]}: {e.Message}"); return 1; }
    }
    case "mdl" when rest.Count > 2 && rest[2] == "--scan":
        return ModelCommands.Scan(fs, rest.Count > 3 ? rest[3] : "models");
    case "mdl" when rest.Count > 2:
        return ModelCommands.Show(fs, rest[2], rest.Count > 3 ? rest[3] : null);
    case "anim" when rest.Count > 2 && rest[2] == "--scan":
        return AnimCommands.Scan(fs, rest.Count > 3 ? rest[3] : "models");
    case "anim" when rest.Count > 2:
        return AnimCommands.Show(fs, rest[2]);
    case "bsp" when rest.Count > 2 && rest[2] == "--scan":
        return BspCommands.Scan(fs, rest.Count > 3 ? rest[3] : "maps", lumpTag);
    case "bsp" when rest.Count > 2:
        return BspCommands.Show(fs, rest[2], rest.Count > 3 ? rest[3] : null, lumpTag);
    case "props" when rest.Count > 2 && rest[2] == "--scan":
        return PropCommands.Scan(fs, rest.Count > 3 ? rest[3] : "maps", lumpTag);
    case "props" when rest.Count > 2:
        return PropCommands.Show(fs, rest[2], lumpTag);
    case "entities" when rest.Count > 2 && rest[2] == "--scan":
        return EntityCommands.Scan(fs, rest.Count > 3 ? rest[3] : "maps", lumpTag);
    case "entities" when rest.Count > 2:
        return EntityCommands.Show(fs, rest[2], lumpTag);
    case "packs" when rest.Count > 2:
    {
        var packs = PackCommands.LoadPacks(info, packDir, Console.Error);
        var fgd = PackCommands.LoadFgd(baseDir, fgdPaths, Console.Error);
        return rest[2] == "--scan"
            ? PackCommands.Scan(fs, packs, fgd, rest.Count > 3 ? rest[3] : "maps", lumpTag)
            : PackCommands.Report(fs, packs, fgd, rest[2], lumpTag);
    }
    case "coverage":
    {
        var packs = PackCommands.LoadPacks(info, packDir, Console.Error);
        var fgd = PackCommands.LoadFgd(baseDir, fgdPaths, Console.Error);
        return CoverageCommands.Run(fs, packs, fgd, rest.Count > 2 ? rest[2] : "maps", title, outPath, materialOptions, lumpTag, decode, logicSeconds, own ? info.GameInfoDirectory : null);
    }
    case "export" when rest.Count > 3:
    {
        var exporter = new SourceGltf.GltfExporter(fs, gltf);
        var isModel = rest[2].EndsWith(".mdl", StringComparison.OrdinalIgnoreCase);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            if (!(isModel ? exporter.AddModel(rest[2]) : exporter.AddMap(EntityCommands.MapPath(rest[2]))))
            { Console.Error.WriteLine($"{rest[2]}: nothing exported"); return 2; }
            var r = exporter.Save(rest[3]);
            Console.WriteLine($"{rest[3]}: {new FileInfo(rest[3]).Length / 1048576.0:F1} MB, {r.Triangles} triangles, {r.Meshes} meshes, {r.Instances} instances, {r.Materials} materials, {r.Textures} textures, {r.Animations} animations, {r.MorphTargets} morph targets, {r.Lights} lights in {sw.Elapsed.TotalSeconds:F1}s");
            foreach (var l in r.Lighting ?? [])
                Console.WriteLine($"lighting ({gltf.Lighting}, {gltf.LightStyles} styles, {l.Lump}): {l.Vertices} vertex samples ({l.ClippedVertices} clipped above 1)" +
                    (gltf.Lighting == SourceGltf.BakedLighting.Atlas ? $", {l.AtlasFaces} atlas faces ({l.FallbackFaces} vertex-colour fallbacks), {l.AtlasPages} page(s), {l.AtlasTexels / 1e6:F1} Mtexels, {l.AtlasBytes / 1048576.0:F1} MB JPEG" : ""));
            foreach (var w in r.Warnings.Take(40)) Console.Error.WriteLine($"warning: {w}");
            if (r.Warnings.Count > 40) Console.Error.WriteLine($"... {r.Warnings.Count - 40} more warnings");
            return 0;
        }
        catch (InvalidDataException e) { Console.Error.WriteLine($"{rest[2]}: {e.Message}"); return 1; }
    }
    case "packgen" when rest.Count > 3:
    {
        var fgd = PackCommands.LoadFgd(baseDir, fgdPaths, Console.Error);
        var merged = mergeFgds.Select(m => PackCommands.LoadFgd(baseDir, [m], Console.Error)!).ToList();
        return PackCommands.Generate(fs, fgd, merged, rest[2], rest[3], stubNamespace, usedOnly, redefinitions, lumpTag, usedIn);
    }
    default:
        Console.Error.WriteLine("unknown command"); return 1;
}
