using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SourceEntities;
using SourceFormats;
using SourceFs;
using SourceGltf;
using SourcePack.HalfLife2;
using SourcePack.Portal2;
using SourcePacks;
using SourcePacks.Logic;

namespace SourceImport;

/// <summary>One converted item: <see cref="File"/> is a cached .glb in meters, Y-up.</summary>
public sealed record DropItem(string Name, bool IsMap, string File, bool Cached, int Triangles, int Animations, int MorphTargets, IReadOnlyList<string> Warnings,
    int CollisionTriangles = 0, MapSpawn? Spawn = null, float? Bottom = null, string? Logic = null, int Characters = 0)
{
    /// <summary>The converter version that wrote it; entries of others are never read again and get deleted.</summary>
    public int Version { get; init; }
    /// <summary>Light sprites and beams for the host to draw.</summary>
    public IReadOnlyList<Glow> Glows { get; init; } = [];
    /// <summary>Water, floors and mirrors for the host to draw reflections on.</summary>
    public IReadOnlyList<WaterMirror> Waters { get; init; } = [];
    /// <summary>What materials do by themselves, for the host to play.</summary>
    public IReadOnlyList<MaterialMotion> Motions { get; init; } = [];
    /// <summary>What became of the game's node graph, for the log.</summary>
    public string? Navigation { get; init; }
    /// <summary>What reflects, and what it reflects. Pictures are in the same folder as <see cref="Sounds"/>.</summary>
    public IReadOnlyList<MaterialShine> Shines { get; init; } = [];
    /// <summary>What lights up when it can be used.</summary>
    public IReadOnlyList<MaterialHighlight> Highlights { get; init; } = [];
    public IReadOnlyList<Reflection> Reflections { get; init; } = [];
    /// <summary>Its files in the shared sound folder.</summary>
    public string[] Sounds { get; init; } = [];
    /// <summary>Where the time of a conversion went.</summary>
    public string Stages { get; init; } = "";
    /// <summary>How large the textures are, and how many MaxTextureSize made smaller.</summary>
    public string Textures { get; init; } = "";
    /// <summary>For <see cref="CoverageLog"/>, also when the item comes out of the cache.</summary>
    public IReadOnlyList<Gap> Gaps { get; init; } = [];
}

/// <param name="Landmark">See <see cref="DropOptions.Landmark"/>: its place in Source units; null = the map has none of that name.</param>
public sealed record DropResult(string? Game, IReadOnlyList<DropItem> Items, IReadOnlyList<string> Notes, float[]? Landmark = null);

/// <summary>Dropped file → .glb files in the user's cache. Never writes next to the source; the cache is local game content (don't share it).</summary>
public static class DropImporter
{
    /// <summary>Raise when the exporter's output changes, so old cache entries are ignored.</summary>
    const int CacheVersion = 114;

    /// <summary>%LOCALAPPDATA%/ResoniteSourceTools/cache, ~/.local/share/ResoniteSourceTools/cache on Linux.</summary>
    public static string DefaultCacheDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.Create), "ResoniteSourceTools", "cache");

    /// <summary>Entry point for the mod: only strings and a delegate cross the load context. Returns a <see cref="DropResult"/> as JSON.</summary>
    public static string ConvertJson(string path, string? optionsJson, Action<float, string>? progress) =>
        JsonSerializer.Serialize(Convert(path, DropOptions.Parse(optionsJson), progress));

    public static DropResult Convert(string path, DropOptions options, Action<float, string>? progress = null)
    {
        progress?.Invoke(0, "Finding the game");
        using var content = DropContent.Open(path, options);
        var cache = options.CacheDirectory ?? DefaultCacheDirectory;
        Directory.CreateDirectory(cache);
        var items = new List<DropItem>();
        for (var i = 0; i < content.Items.Count; i++)
        {
            var item = content.Items[i];
            progress?.Invoke((float)i / content.Items.Count, item);
            items.Add(Export(content, item, options, cache));
        }
        Prune(cache, options.CacheLimitMegabytes * 1024 * 1024, items.Select(i => i.File).ToHashSet(StringComparer.Ordinal));
        progress?.Invoke(1, "Converted");
        return new(content.Game, items, content.Notes, options.Landmark.Length > 0 ? Landmark(content, options.Landmark) : null);
    }

    static float[]? Landmark(DropContent content, string name)
    {
        try
        {
            return EntityLump.Load(content.Files, content.Items[0])?.Entities.FirstOrDefault(e => name == PointChangeLevelLogic.Entry ? e.ClassName.Equals(name, StringComparison.OrdinalIgnoreCase) : e.ClassName.Equals("info_landmark", StringComparison.OrdinalIgnoreCase) && name.Equals(e.TargetName, StringComparison.OrdinalIgnoreCase)) is { } mark
                && mark.TryGetVector("origin", out var at) ? [at.X, at.Y, at.Z] : null;
        }
        catch (InvalidDataException) { return null; }
    }

    static DropItem Export(DropContent content, string item, DropOptions options, string cache)
    {
        var isMap = item.EndsWith(".bsp", StringComparison.Ordinal);
        var name = Path.GetFileNameWithoutExtension(item);
        var file = Path.Combine(cache, $"{Safe(name)}-{Key(content, item, options)}.glb");
        var meta = file + ".json";
        if (File.Exists(file) && File.Exists(meta))
            try
            {
                if (JsonSerializer.Deserialize<DropItem>(File.ReadAllText(meta)) is { } hit && hit.Sounds.All(s => File.Exists(Path.Combine(cache, SoundFolder, s))))
                {
                    File.SetLastWriteTimeUtc(file, DateTime.UtcNow); // recently used, for Prune
                    CoverageLog.Add(CoverageLog.FolderFor(cache), Label(content, name), hit.Gaps, content.Files);
                    return hit with { File = file, Cached = true, Logic = File.Exists(LogicFile(file)) ? LogicFile(file) : null };
                }
            }
            catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { }

        var gaps = new GapList();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        double Lap() { var s = clock.Elapsed.TotalSeconds; clock.Restart(); return s; }
        var panels = isMap && options.Logic ? Panels(content, item, options, gaps) : null;
        var (sequences, scenes, acts, faces) = isMap && options.Logic ? Sequences(content, item, options, gaps) : default;
        var script = Lap();
        var exporter = new GltfExporter(content.Files, new GltfExportOptions
        {
            MaxTextureSize = options.MaxTextureSize, Lighting = options.Lighting, LightingHdr = options.Hdr, LightingScale = options.Exposure, LightHeadroom = options.LightHeadroom, VertexColorsSrgb = options.VertexColorsSrgb, Lights = options.Lights,
            StaticProps = options.StaticProps, Skybox = options.Skybox, Collision = options.Collision, SolidDoors = options.SolidDoors, EntityNodes = options.Logic, EntitySequences = sequences is null ? null : sequences.Of, Scenes = sequences is null ? null : sequences.Scene, EntityFaces = faces is { Clips.Length: > 0 } ? faces.ShapesOf : null, AttachmentNames = sequences?.Attachments ?? [], EntitySkins = sequences is null ? null : sequences.SkinsOf, EntityFrames = sequences is null ? null : sequences.FramesOf, Panels = panels is null ? null : panels.Of, EntityLooks = sequences is null ? null : sequences.LooksOf, Recolored = sequences is null ? null : sequences.Recolors, DefaultModel = MapLogicData.DefaultModel, DefaultSkin = e => Portal2Pack.Skins(e)?.Plain, IsCharacter = MapLogicData.IsCharacter, SkinnedCharacters = options.Characters, SplitUnits = 2048, MergeTriangles = 1_500_000,
            SplitTransparent = true, Decals = options.Decals, Glows = options.Glows, WaterMirrors = options.WaterMirrors, Screens = options.Screens && options.Logic, Motions = options.Motions && isMap && options.Lighting != BakedLighting.None, Shine = options.Shine && isMap && options.Logic && options.Lighting != BakedLighting.None, SharpShine = options.SharpShine, Physics = options.Physics && options.Logic, Fall = Ragdolls.Fall, Falling = Ragdolls.Falling, LooseStatics = options.Loosened, TerrainLayers = true, Flexes = options.Flexes, Sequences = options.Sequences,
        });
        // Write to a private name first: a crash or a second drop of the same file never leaves a half-written cache entry.
        var temp = Path.Combine(cache, $"{Guid.NewGuid():N}.tmp.glb");
        try
        {
            if (!(isMap ? exporter.AddMap(item) : exporter.AddModel(item)))
                throw new InvalidDataException($"{item}: nothing to import ({string.Join("; ", exporter.PendingWarnings.Take(3))})");
            var scene = Lap();
            var r = exporter.Save(temp);
            Lap();
            var result = new DropItem(name, isMap, file, false, r.Triangles, r.Animations, r.MorphTargets, r.Warnings, r.CollisionTriangles, r.Spawn, r.Bottom, Characters: exporter.Characters) { Version = CacheVersion, Glows = exporter.Glows, Waters = exporter.Waters };
            if (isMap && options.Logic && SaveLogic(content, item, exporter, scenes, acts ?? [], faces, LogicFile(file), options, gaps, out var stored, out var graph) is var problem) result = result with { Warnings = problem is null ? result.Warnings : [.. result.Warnings, problem], Sounds = stored, Navigation = graph };
            if (isMap && exporter.Motions((bytes, extension) => MapSounds.Store(bytes, extension, MapLogic.SoundFolder(file))) is { Count: > 0 } motions)
                result = result with { Motions = motions, Sounds = [.. result.Sounds.Concat(motions.SelectMany(m => m.Frames.Append(m.Picture).Append(m.Mask)).OfType<string>()).Distinct()] };
            if (isMap && exporter.Shines((bytes, extension) => MapSounds.Store(bytes, extension, MapLogic.SoundFolder(file))) is { Count: > 0 } all && (exporter.Reflections.Count > 0 ? all : [.. all.Where(s => s.Bend != 0)]) is { Count: > 0 } shines)
                result = result with { Shines = shines, Reflections = exporter.Reflections, Sounds = [.. result.Sounds.Concat(shines.Select(m => m.Map).OfType<string>()).Distinct()] };
            if (isMap && options.Logic && exporter.Highlights((bytes, extension) => MapSounds.Store(bytes, extension, MapLogic.SoundFolder(file))) is { Count: > 0 } highlights)
                result = result with { Highlights = highlights, Sounds = [.. result.Sounds.Concat(highlights.Select(m => m.Mask).OfType<string>()).Distinct()] };
            if (File.Exists(LogicFile(file))) result = result with { Logic = LogicFile(file) };
            if (isMap) Entities(content, item, gaps);
            result = result with { Textures = exporter.TextureSizes, Stages = FormattableString.Invariant($"scenes and animations {script:0.0} s, geometry and light {scene:0.0} s, {exporter.Stages}, logic and sounds {Lap():0.0} s{(result.Navigation is null ? "" : $"; {result.Navigation}")}") };
            foreach (var w in result.Warnings) gaps.AddWarning(w);
            result = result with { Gaps = [.. exporter.Gaps.All, .. gaps.All] };
            CoverageLog.Add(CoverageLog.FolderFor(cache), Label(content, name), result.Gaps, content.Files);
            File.Move(temp, file, overwrite: true);
            File.WriteAllText(meta, JsonSerializer.Serialize(result));
            return result;
        }
        finally { File.Delete(temp); }
    }

    static string[] Packs(DropContent content) =>
        content.GameInfoPath is { } gi ? [.. PackSet.ForGame(MapLogicData.KnownPacks, GameInfo.Load(gi)).Packs.Select(p => p.Id)] : ["base"];

    static string Label(DropContent content, string name) => $"{(content.GameInfoPath is { } g ? Path.GetFileName(Path.GetDirectoryName(g)) : "no game")}/{name}".ToLowerInvariant();

    static void Entities(DropContent content, string item, GapList gaps)
    {
        try { if (EntityLump.Load(content.Files, item) is { } lump) MapGaps.Note(gaps, lump, MapLogicData.PacksOf(Packs(content)), content.Files); }
        catch (InvalidDataException) { } // the exporter reports it
    }

    static (MapSequences?, MapScenes?, BusyAct[]?, MapFaces?) Sequences(DropContent content, string item, DropOptions options, GapList gaps)
    {
        try
        {
            if (LooseStatics.Load(content.Files, item, options.Loosened) is not { } lump) return default;
            var packs = MapLogicData.PacksOf(Packs(content));
            var scenes = MapScenes.Read(lump, content.Files, gaps, MapScripts.Scenes(lump, packs, content.Files, Path.GetFileNameWithoutExtension(item), gaps)
                .Concat(MapResponses.Scenes(MapResponses.Read(lump, content.Files, Path.GetFileNameWithoutExtension(item), null))));
            var acts = MapActs.Read(lump, content.Files);
            return (MapSequences.Read(lump, packs, scenes, acts), scenes, acts, options.Faces ? MapFaces.Read(lump, packs, scenes, content.Files, Path.GetFileNameWithoutExtension(item), gaps) : null);
        }
        catch (InvalidDataException) { return default; } // the exporter reports it
    }

    static MapPanels? Panels(DropContent content, string item, DropOptions options, GapList? gaps)
    {
        try { return LooseStatics.Load(content.Files, item, options.Loosened) is { } lump ? MapPanels.Read(lump, content.Files, Path.GetFileNameWithoutExtension(item), gaps) : null; }
        catch (InvalidDataException) { return null; } // the exporter reports it
    }

    static string LogicFile(string glb) => glb + MapLogic.FileSuffix;

    /// <summary>Writes what <see cref="MapLogic"/> needs; returns why when it can't. The map still imports without it.</summary>
    static string? SaveLogic(DropContent content, string item, GltfExporter exporter, MapScenes? scenes, BusyAct[] acts, MapFaces? faces, string file, DropOptions options, GapList gaps, out string[] stored, out string? graph)
    {
        (stored, graph) = ([], null);
        try
        {
            if (BspFile.Load(content.Files, item) is not { } bsp || LooseStatics.Load(content.Files, item, options.Loosened) is not { } lump) return $"{item}: no entities, so no logic";
            var data = MapLogicData.Create(bsp, lump, Packs(content), exporter.ModelCentre).With(exporter) with { Scenes = scenes?.Scenes ?? [], Acts = acts, Faces = faces ?? new(), Graph = MapGraph.Read(content.Files, Path.GetFileNameWithoutExtension(item), bsp.Info.MapRevision, gaps, out var note) };
            data = data with { Grades = MapGrades.Read(lump, content.Files, Path.GetFileNameWithoutExtension(item), MapLogic.SoundFolder(file), gaps), Texts = MapTexts.Read(lump, content.Files, Path.GetFileNameWithoutExtension(item), gaps, options.Tongue),
                Lenses = MapLenses.Read(lump, content.Files, Path.GetFileNameWithoutExtension(item), MapLogic.SoundFolder(file), gaps) };
            data = data with { Pictures = MapPictures.Read(lump, content.Files, Path.GetFileNameWithoutExtension(item), MapLogic.SoundFolder(file), options.MaxTextureSize, gaps) };
            data = data with { Ways = MapLogic.MakeWays(data, MapLogicData.Marks(lump)) };
            graph = note + $"; {data.Ways.Places.Length / 12} places and {data.Ways.Links.Length / 8} ways made from the floors";
            data = data with { Responses = MapResponses.Read(lump, content.Files, Path.GetFileNameWithoutExtension(item), gaps) };
            data = data with { Map = Path.GetFileNameWithoutExtension(item), Scripts = MapScripts.Read(lump, content.Files, gaps, out var unread) };
            data = data with { Entities = MapVehicles.Fill(Panels(content, item, options, null)?.Fill(data.Entities, lump) ?? data.Entities, content.Files, Path.GetFileNameWithoutExtension(item), gaps) };
            data = data with { Entities = MapProps.Fill(data.Entities, content.Files) };
            if (options.Sounds) data = MapSounds.Add(data, content.Files, Path.GetFileNameWithoutExtension(item), MapLogic.SoundFolder(file));
            if (options.Sounds) data = data with { Texts = data.Texts with { Subtitles = MapSubtitles.Read(content.Files, data.Sounds.Entries.Keys, options.Tongue) } };
            if (options.Particles) data = data with { Particles = MapParticles.Read(MapParticles.Wanted(data), content.Files, Path.GetFileNameWithoutExtension(item), MapLogic.SoundFolder(file), options.MaxTextureSize, gaps) };
            File.WriteAllText(file, JsonSerializer.Serialize(data));
            stored = [.. data.Sounds.Files.Select(f => f.Stored).Concat(data.Particles.Systems.Select(p => p.Texture).OfType<string>()).Concat(data.Grades.Files).Concat(data.Lenses.Of.Values.SelectMany(l => l.Select(p => p.File))).Concat(data.Pictures.Of.Values.Select(p => p.File)).Distinct()];
            string?[] problems = [Missing("sounds", data.Sounds.Missing), Missing("scenes", scenes?.Missing ?? []), Missing("scripts", unread)];
            return problems.Any(p => p is not null) ? string.Join("; ", problems.OfType<string>()) : null;
        }
        catch (Exception e) when (e is InvalidDataException or IOException) { File.Delete(file); return $"{item}: logic not available ({e.Message})"; }
    }

    static string? Missing(string what, IReadOnlyList<string> names) =>
        names.Count > 0 ? $"{names.Count} {what} not found or not readable: {string.Join(", ", names.Take(10))}{(names.Count > 10 ? ", ..." : "")}" : null;

    static string Safe(string name) => string.Concat(name.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_'));

    /// <summary>Identity of an export: its bytes (and model companions), the game it resolved against and every setting that shapes the output.</summary>
    static string Key(DropContent content, string item, DropOptions o)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        void Text(string s) => hash.AppendData(Encoding.UTF8.GetBytes(s + "\n"));
        var stem = item[..^4];
        foreach (var path in item.EndsWith(".mdl", StringComparison.Ordinal) ? [item, stem + ".vvd", stem + ".dx90.vtx", stem + ".vtx"] : new[] { item })
        {
            using var s = content.Files.Open(path);
            Text($"{path} {s is not null}");
            if (s is null) continue;
            var buffer = new byte[1 << 16];
            for (int n; (n = s.Read(buffer)) > 0;) hash.AppendData(buffer, 0, n);
        }
        Text(FormattableString.Invariant($"{CacheVersion} {content.GameInfoPath} {o.MaxTextureSize} {o.Lighting} {o.VertexColorsSrgb} {o.Exposure} {o.LightHeadroom} {o.Hdr} {o.Lights} {o.StaticProps} {o.Skybox} {o.Collision} {o.SolidDoors} {o.Logic} {o.SharpShine} {o.Sounds} {o.Characters} {o.Decals} {o.Glows} {o.WaterMirrors} {o.Motions} {o.Shine} {o.Screens} {o.Particles} {o.Physics} {o.Flexes} {o.Faces} {o.Tongue}"));
        // Only models have them in the file: what is chosen for models doesn't change a map.
        if (item.EndsWith(".mdl", StringComparison.Ordinal)) foreach (var s in o.Sequences) Text(s);
        foreach (var s in o.Loosened) Text($"loose {s}");
        // Which mounts are present decides which materials resolve.
        foreach (var m in content.Files.Mounts) Text(m.Provider.Name);
        return System.Convert.ToHexString(hash.GetHashAndReset())[..16].ToLowerInvariant();
    }

    /// <summary>Drops the least recently used exports above the limit; files just returned are kept.</summary>
    static void Prune(string cache, long limit, HashSet<string> keep)
    {
        RemoveUnreadable(cache, keep);
        var files = new DirectoryInfo(cache).EnumerateFiles("*.glb").OrderByDescending(f => f.LastWriteTimeUtc).ToList();
        var sounds = new DirectoryInfo(Path.Combine(cache, SoundFolder));
        long total = sounds.Exists ? sounds.EnumerateFiles().Sum(s => s.Length) : 0;
        foreach (var f in files)
        {
            total += f.Length;
            if (total <= limit || keep.Contains(f.FullName)) continue;
            Remove(f.FullName);
        }
        RemoveUnusedSounds(cache);
    }

    const string SoundFolder = "sounds";

    static DropItem? Meta(string glb)
    {
        try { return JsonSerializer.Deserialize<DropItem>(File.ReadAllText(glb + ".json")); }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    // A conversion in another window may have written some of its files but not yet the rest.
    static bool Settled(string path) => DateTime.UtcNow - Directory.GetLastWriteTimeUtc(path) > TimeSpan.FromHours(1);

    static void RemoveUnusedSounds(string cache)
    {
        var folder = Path.Combine(cache, SoundFolder);
        if (!Directory.Exists(folder)) return;
        var used = Directory.GetFiles(cache, "*.glb").SelectMany(g => Meta(g)?.Sounds ?? []).ToHashSet(StringComparer.Ordinal);
        foreach (var path in Directory.GetFiles(folder))
            if (!used.Contains(Path.GetFileName(path)) && Settled(path))
                try { File.Delete(path); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    static void Remove(string glb)
    {
        try
        {
            File.Delete(glb);
            File.Delete(glb + ".json");
            File.Delete(LogicFile(glb));
            if (Directory.Exists(glb + ".sounds")) Directory.Delete(glb + ".sounds", true); // up to version 20 each map had its own
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Exports of other converter versions, and what crashes left behind: nothing would ever read them again.</summary>
    static void RemoveUnreadable(string cache, HashSet<string> keep)
    {
        foreach (var glb in Directory.GetFiles(cache, "*.glb"))
            if (!keep.Contains(glb) && Meta(glb)?.Version != CacheVersion && (File.Exists(glb + ".json") || Settled(glb))) Remove(glb);
        foreach (var path in Directory.GetFiles(cache, "*.glb.*").Concat(Directory.GetDirectories(cache, "*.glb.sounds")))
            if (path[..(path.LastIndexOf(".glb.", StringComparison.Ordinal) + 4)] is var glb && !File.Exists(glb) && Settled(path)) Remove(glb);
    }
}
