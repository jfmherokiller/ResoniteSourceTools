using System.Diagnostics;
using SourceEntities;
using SourceFormats;
using SourceFormats.Fgd;
using SourceFormats.Materials;
using SourceFormats.Models;
using SourceFormats.Textures;
using SourceFs;
using SourcePacks.Logic;

namespace SourcePacks.Coverage;

/// <summary>Ok; Failed = the reader rejected bad data (InvalidData/EndOfStream/NotSupported); Crashed = any other exception (a bug).</summary>
public enum StageOutcome { Ok, Failed, Crashed }

public sealed record StageResult(string Stage, StageOutcome Outcome, string? Error, double Seconds);

/// <summary>One map's pass through every Resonite-free stage.</summary>
public sealed class MapResult(string map)
{
    public string Map { get; } = map;
    public List<StageResult> Stages { get; } = [];
    /// <summary>Validation findings (cross-reference problems); the map still converts.</summary>
    public List<string> Problems { get; } = [];
    public Dictionary<string, long> Counts { get; } = new(StringComparer.Ordinal);
    public bool Crashed => Stages.Any(s => s.Outcome == StageOutcome.Crashed);
    public bool Failed => Stages.Any(s => s.Outcome != StageOutcome.Ok);
    public ClassReport? Classes { get; set; }
    public long this[string counter] { get => Counts.GetValueOrDefault(counter); set => Counts[counter] = value; }
}

/// <summary>Stages <see cref="MapPipeline"/> runs; each one catches its own exceptions so a crash is reported, never fatal.</summary>
public static class PipelineStages
{
    public const string Load = "load", Geometry = "geometry", Displacements = "displacements", Props = "props", Models = "models",
        Materials = "materials", Entities = "entities", Pakfile = "pakfile", Packs = "packs", Logic = "logic";
    public static readonly string[] All = [Load, Geometry, Displacements, Props, Entities, Pakfile, Models, Materials, Packs, Logic];
}

public sealed record PipelineOptions
{
    /// <summary>Decode mip 0 of every texture (else only parse it).</summary>
    public bool DecodeTextures { get; init; } = true;
    /// <summary>Simulated seconds of map logic after spawn (0 skips the logic stage).</summary>
    public double LogicSeconds { get; init; } = 30;
    public MaterialOptions Materials { get; init; } = MaterialOptions.Default;
    public string LumpFileTag { get; init; } = "l";
}

/// <summary>
/// The whole Resonite-free pipeline over one game's maps: BSP → geometry (+ triangulation) → displacements (+ tessellation) → static/detail
/// props → models (MDL/VVD/VTX + geometry) → materials (VMT + VTF decode, map pakfile mounted) → entity lump + I/O graph → pack conversion
/// → logic simulation. Models, materials and textures are cached across maps by (path, serving mount).
/// </summary>
public sealed class MapPipeline(MountedFileSystem fs, PackSet packs, FgdSchema? fgd, PipelineOptions? options = null)
{
    public PipelineOptions Options { get; } = options ?? new();

    /// <summary>Format versions seen: category → value → count (maps for map-level formats, unique files for models/materials/textures).</summary>
    public SortedDictionary<string, SortedDictionary<string, int>> Versions { get; } = new(StringComparer.Ordinal);
    /// <summary>Missing references: kind (material, texture, model) → path → maps referencing it.</summary>
    public SortedDictionary<string, SortedDictionary<string, int>> Missing { get; } = new(StringComparer.Ordinal);
    /// <summary>Unique-asset failures (path → reason), reported once even when many maps use the asset.</summary>
    public SortedDictionary<string, string> AssetFailures { get; } = new(StringComparer.Ordinal);
    public SortedDictionary<string, string> AssetCrashes { get; } = new(StringComparer.Ordinal);
    public List<MapResult> Results { get; } = [];

    readonly Dictionary<string, AssetState> models = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, AssetState> materials = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, AssetState> textures = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>For models, <see cref="Families"/> holds the resolved materials of each skin family.</summary>
    sealed record AssetState(bool Ok, IReadOnlyList<IReadOnlyList<string>> Families);

    void Count(string category, string value) =>
        (Versions.TryGetValue(category, out var d) ? d : Versions[category] = new(StringComparer.Ordinal))[value] = (d?.GetValueOrDefault(value) ?? 0) + 1;

    void CountMissing(string kind, string path)
    {
        if (!Missing.TryGetValue(kind, out var d)) Missing[kind] = d = new(StringComparer.Ordinal);
        d[path] = d.GetValueOrDefault(path) + 1;
    }

    static StageOutcome Classify(Exception e) =>
        e is InvalidDataException or EndOfStreamException or NotSupportedException ? StageOutcome.Failed : StageOutcome.Crashed;

    static string Describe(Exception e)
    {
        var frame = new StackTrace(e, false).GetFrames().FirstOrDefault(f => f.GetMethod()?.DeclaringType?.Namespace?.StartsWith("System", StringComparison.Ordinal) == false);
        var at = frame?.GetMethod() is { } m ? $" at {m.DeclaringType?.Name}.{m.Name}" : "";
        return $"{e.GetType().Name}: {e.Message}{at}";
    }

    /// <summary>Runs a stage; returns false when it threw (later stages that need its output are skipped).</summary>
    static bool Stage(MapResult r, string name, Action body)
    {
        var sw = Stopwatch.StartNew();
        try { body(); r.Stages.Add(new(name, StageOutcome.Ok, null, sw.Elapsed.TotalSeconds)); return true; }
        catch (Exception e) { r.Stages.Add(new(name, Classify(e), Describe(e), sw.Elapsed.TotalSeconds)); return false; }
    }

    public IEnumerable<string> Maps(string dir = "maps") => fs.Enumerate(dir, "bsp").Order(StringComparer.Ordinal);

    public MapResult Run(string mapPath)
    {
        var r = new MapResult(mapPath);
        Results.Add(r);
        BspFile? bsp = null;
        BspGeometry? g = null;
        var mats = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Model → skin families the map uses (unused families often name materials that never shipped).
        var mdls = new Dictionary<string, HashSet<int>>(StringComparer.OrdinalIgnoreCase);
        void UseModel(string name, int skin) { if (!mdls.TryGetValue(name, out var s)) mdls[name] = s = []; s.Add(skin); }

        if (!Stage(r, PipelineStages.Load, () =>
            {
                bsp = BspFile.Load(fs, mapPath, Options.LumpFileTag) ?? throw new FileNotFoundException($"{mapPath} not mounted");
                Count("BSP version/lump_t layout", $"v{bsp.Version} {bsp.Info.Layout}");
            })) return r;

        Stage(r, PipelineStages.Geometry, () =>
        {
            g = BspGeometry.Read(bsp!);
            r.Problems.AddRange(g.Validate());
            Count("Faces lump (version/stride)", $"v{bsp!.LumpVersion(BspLumpId.Faces)}/{g.Strides[BspLumpId.Faces]}");
            Count("Primitives lump stride", g.Strides.GetValueOrDefault(BspLumpId.Primitives).ToString());
            Count("Lighting (LDR/HDR)", $"ldr {(g.LightingLdr.IsEmpty ? "empty" : "yes")}, hdr {(g.LightingHdr.IsEmpty ? "empty" : "yes")}");
            long tris = 0, drawn = 0;
            foreach (var f in g.Faces)
            {
                if (!g.IsDrawn(f) || f.DispInfo >= 0) continue;
                var idx = g.TriangulateFace(f);
                if (idx.Any(i => (uint)i >= (uint)g.Vertices.Length)) throw new InvalidDataException($"face triangulation index out of range");
                drawn++; tris += idx.Length / 3;
                if (FaceMaterial(g, f) is { } m) mats.Add(m);
            }
            r["drawn faces"] = drawn; r["brush triangles"] = tris; r["brush models"] = g.Models.Count;
        });

        if (g is not null)
            Stage(r, PipelineStages.Displacements, () =>
            {
                var d = BspDisplacements.Read(bsp!);
                r.Problems.AddRange(d.Validate(g).Select(p => $"displacement {p}"));
                if (d.Infos.Length > 0) Count("Displacement info (version/stride)", $"v{bsp!.LumpVersion(BspLumpId.DispInfo)}/{d.Strides[BspLumpId.DispInfo]}");
                long tris = 0;
                for (var i = 0; i < d.Infos.Length; i++)
                {
                    var s = d.Tessellate(g, i);
                    tris += s.Indices.Length / 3;
                    if (FaceMaterial(g, g.Faces[s.Info.MapFace]) is { } m) mats.Add(m);
                }
                r["displacements"] = d.Infos.Length; r["displacement triangles"] = tris;
            });

        Stage(r, PipelineStages.Props, () =>
        {
            var lumps = GameLumps.Read(bsp!);
            var sprp = StaticPropLump.Read(lumps);
            var dprp = DetailPropLump.Read(lumps);
            Count("Static props (sprp version/stride)", sprp is null ? "none" : $"v{sprp.Version}/{sprp.Stride}{(sprp.KnownLayout ? "" : " unknown layout")}");
            Count("Detail props (dprp)", dprp is null ? "none" : $"v{dprp.Version}");
            if (lumps.Entries.Any(e => e.Compressed)) Count("Game lump compression", "LZMA");
            var leafCount = StaticPropLump.BspLeafCount(bsp!);
            var world = g?.Models.Count > 0 ? (g.Models[0].Mins, g.Models[0].Maxs) : ((System.Numerics.Vector3, System.Numerics.Vector3)?)null;
            if (sprp is not null)
            {
                r.Problems.AddRange(sprp.Validate(leafCount, world).Select(p => $"sprp {p}"));
                foreach (var p in sprp.Props) if (sprp.ModelName(p) is { Length: > 0 } n) UseModel(n, p.Skin);
                r["static props"] = sprp.Props.Length;
            }
            if (dprp is not null)
            {
                r.Problems.AddRange(dprp.Validate(leafCount).Select(p => $"dprp {p}"));
                foreach (var n in dprp.Models) if (n.Length > 0) UseModel(n, 0);
                r["detail objects"] = dprp.Objects.Length;
            }
        });

        EntityLump? lump = null;
        Stage(r, PipelineStages.Entities, () =>
        {
            lump = EntityLump.Load(fs, mapPath, Options.LumpFileTag) ?? throw new FileNotFoundException(mapPath);
            Count("Entity lump source", lump.LumpFile is not null ? "lump file" : lump.Bsp!.Lumps[0].FourCC != 0 ? "LZMA in BSP" : "in BSP");
            var graph = new IoGraph(lump);
            r["entities"] = lump.Entities.Count; r["connections"] = graph.Edges.Count; r["unresolved connections"] = graph.Unresolved.Count();
            foreach (var e in lump.Entities)
                if (e.Get("model") is { } v && v.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase))
                    UseModel(SourcePath.Normalize(v), int.TryParse(e.Get("skin"), out var skin) ? skin : 0);
        });

        // The map pakfile goes first while the map's assets load (cubemap patch materials, custom content). A broken pakfile is a stage
        // failure; models and materials still load from the game mounts.
        IDisposable? pak = null;
        Stage(r, PipelineStages.Pakfile, () =>
        {
            pak = BspPakfileProvider.MountMap(fs, mapPath);
            Count("Pakfile (lump 40)", pak is null ? "none" : "zip");
        });
        using (pak)
        {
            Stage(r, PipelineStages.Models, () =>
            {
                long ok = 0;
                foreach (var (m, skins) in mdls.OrderBy(m => m.Key, StringComparer.OrdinalIgnoreCase))
                {
                    var (good, families) = LoadModel(m);
                    if (good) ok++;
                    // Out-of-range skins fall back to family 0, like CStudioHdr::pSkinref.
                    foreach (var s in skins)
                        if (families.Count > 0) mats.UnionWith(families[(uint)s < (uint)families.Count ? s : 0]);
                }
                r["models"] = mdls.Count; r["models loaded"] = ok;
            });
            Stage(r, PipelineStages.Materials, () =>
            {
                long ok = 0;
                foreach (var m in mats.Order(StringComparer.OrdinalIgnoreCase)) if (LoadMaterial(r, m)) ok++;
                r["materials"] = mats.Count; r["materials loaded"] = ok;
            });
        }

        if (lump is null) return r;
        Stage(r, PipelineStages.Packs, () =>
        {
            var conv = MapConverter.Convert(lump, packs, fgd, mapPath);
            r.Classes = conv.Report;
            var threw = conv.Report.Diagnostics.Where(d => d.Contains(" threw ", StringComparison.Ordinal)).ToList();
            if (threw.Count > 0) throw new InvalidOperationException($"{threw.Count} handler exceptions, first: {threw[0]}");
        });
        if (Options.LogicSeconds > 0)
            Stage(r, PipelineStages.Logic, () =>
            {
                var models = g?.Models;
                var world = new LogicWorld(lump, packs, new LogicOptions { BrushBounds = i => models is not null && (uint)i < (uint)models.Count ? (models[i].Mins, models[i].Maxs) : null });
                world.RunFor(Options.LogicSeconds);
                r["logic trace entries"] = world.Trace.Count;
            });
        return r;
    }

    static string? FaceMaterial(BspGeometry g, in BspFace f) =>
        (uint)f.TexInfo < (uint)g.TexInfos.Length && g.TexInfos[f.TexInfo].TexData is var td && (uint)td < (uint)g.TexDatas.Length ? g.TexDatas[td].Name : null;

    string Key(string path) => $"{path}|{fs.Find(path)?.Provider.Name}";

    (bool Ok, IReadOnlyList<IReadOnlyList<string>> Families) LoadModel(string path)
    {
        var key = Key(path);
        if (models.TryGetValue(key, out var cached)) { if (!cached.Ok && fs.Find(path) is null) CountMissing("model", path); return (cached.Ok, cached.Families); }
        var families = new List<IReadOnlyList<string>>();
        var ok = Asset(models, key, path, () =>
        {
            var model = SourceModel.Load(fs, path);
            if (model is null) { CountMissing("model", path); return false; }
            Count("MDL version", $"v{model.Mdl.Version}");
            // Animation/include-only models ($includemodel targets) have no vertices and ship no VVD/VTX.
            if (model.Mdl.BodyParts.SelectMany(b => b.Models).Sum(m => m.VertexCount) == 0) { Count("MDL kind", "no vertices (animation/include only)"); return true; }
            if (!model.HasGeometry) { AssetFailures[path] = $"no usable geometry: {string.Join("; ", model.Warnings.DefaultIfEmpty("VVD/VTX missing"))}"; return false; }
            var geometry = model.BuildGeometry();
            foreach (var mg in geometry)
                foreach (var mesh in mg.Meshes)
                    if (mesh.Indices.Any(i => (uint)i >= (uint)mg.Vertices.Count)) throw new InvalidDataException("triangle index out of range");
            // Only skin references some mesh uses: the skin table often has spare columns naming materials that never shipped.
            var used = model.Mdl.BodyParts.SelectMany(b => b.Models).SelectMany(m => m.Meshes).Select(m => m.Material).ToHashSet();
            for (var family = 0; family < Math.Max(1, model.Mdl.SkinFamilies.Count); family++)
            {
                var resolved = model.ResolveMaterials(fs, family);
                families.Add([.. used.Where(i => (uint)i < (uint)resolved.Count).Order().Select(i => resolved[i])]);
            }
            foreach (var inc in model.Mdl.IncludeModels)
                if (inc.Name.Length > 0) LoadModel(SourcePath.Normalize(inc.Name));
            return true;
        }, families);
        return (ok, families);
    }

    bool LoadMaterial(MapResult r, string name)
    {
        var path = Vmt.MaterialPath(name);
        var key = Key(path);
        if (materials.TryGetValue(key, out var cached)) { if (!cached.Ok && fs.Find(path) is null) CountMissing("material", path); return cached.Ok; }
        var loader = new MaterialLoader(fs, Options.Materials);
        return Asset(materials, key, path, () =>
        {
            var mat = loader.Load(name);
            if (mat is null) { CountMissing("material", path); return false; }
            Count("VMT shader", mat.Shader.ToLowerInvariant());
            var ok = true;
            foreach (var t in loader.ResolveTextures(mat))
            {
                if (t.Resolution == TextureResolution.Missing) { CountMissing("texture", Vmt.TexturePath(t.Value)); continue; }
                if (t.Resolution == TextureResolution.File) ok &= LoadTexture(loader, t);
            }
            return ok;
        }, []);
    }

    bool LoadTexture(MaterialLoader loader, ResolvedTexture t)
    {
        var key = Key(t.Path!);
        if (textures.TryGetValue(key, out var cached)) return cached.Ok;
        return Asset(textures, key, t.Path!, () =>
        {
            using var vtf = loader.OpenTexture(t) ?? throw new FileNotFoundException(t.Path);
            Count("VTF version", $"7.{vtf.MinorVersion}");
            if (Options.DecodeTextures && vtf.HasImageData)
            {
                if (vtf.IsHdr) _ = vtf.DecodeRgbaFloat(); else _ = vtf.DecodeRgba8();
            }
            return true;
        }, []);
    }

    bool Asset(Dictionary<string, AssetState> cache, string key, string path, Func<bool> load, IReadOnlyList<IReadOnlyList<string>> families)
    {
        bool ok;
        try { ok = load(); }
        catch (Exception e)
        {
            ok = false;
            (Classify(e) == StageOutcome.Crashed ? AssetCrashes : AssetFailures)[path] = Describe(e);
        }
        cache[key] = new AssetState(ok, families);
        return ok;
    }
}
