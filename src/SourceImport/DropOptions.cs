using System.Text.Json;
using System.Text.Json.Serialization;
using SourceGltf;

namespace SourceImport;

/// <summary>Import settings; the mod passes them as JSON (<see cref="Parse"/>) so no types cross its load context.</summary>
public sealed record DropOptions
{
    public int MaxTextureSize { get; init; } = 1024;
    public BakedLighting Lighting { get; init; } = BakedLighting.VertexColors;
    /// <summary>sRGB COLOR_0, which Resonite's importer expects (docs/lighting.md).</summary>
    public bool VertexColorsSrgb { get; init; } = true;
    /// <summary>Brightness of baked light.</summary>
    public float Exposure { get; init; } = 1;
    /// <summary><see cref="GltfExportOptions.LightHeadroom"/>; the mod multiplies the materials back.</summary>
    public float LightHeadroom { get; init; } = 1;
    /// <summary>Use the HDR light, which expects the engine's automatic exposure. Off: the light made for fixed exposure, when the map has it.</summary>
    public bool Hdr { get; init; }
    public bool Lights { get; init; }
    public bool StaticProps { get; init; } = true;
    /// <summary>2D sky box and full-size 3D sky.</summary>
    public bool Skybox { get; init; } = true;
    /// <summary>Collision meshes under <see cref="GltfExporter.CollisionNode"/> for the mod to turn into colliders.</summary>
    public bool Collision { get; init; } = true;
    public bool SolidDoors { get; init; }
    /// <summary>Entities as movable nodes, and the data <see cref="MapLogic"/> runs them with.</summary>
    public bool Logic { get; init; } = true;
    /// <summary>With <see cref="Logic"/>: the sounds its entities make.</summary>
    public bool Sounds { get; init; } = true;
    /// <summary>With <see cref="Logic"/>: people and creatures animate and follow scripts; off = statues.</summary>
    public bool Characters { get; init; } = true;
    /// <summary>Overlays, decals and ropes.</summary>
    public bool Decals { get; init; } = true;
    /// <summary>Light sprites and spotlight beams (<see cref="DropItem.Glows"/>).</summary>
    public bool Glows { get; init; } = true;
    /// <summary>Water that reflects comes ready for mirrors (<see cref="DropItem.Waters"/>).</summary>
    public bool WaterMirrors { get; init; } = true;
    /// <summary>Maps: textures scroll, flicker and play frames (<see cref="DropItem.Motions"/>).</summary>
    public bool Motions { get; init; } = true;
    /// <summary>Maps with baked light: metal, glass, polished floors and skin reflect their surroundings (<see cref="DropItem.Shines"/>).</summary>
    public bool Shine { get; init; } = true;
    /// <summary>The world's sun is off while the map is there.</summary>
    public bool SharpShine { get; init; }
    /// <summary>With <see cref="Logic"/>: screens come ready to show what a camera on the map films.</summary>
    public bool Screens { get; init; } = true;
    /// <summary>With <see cref="Logic"/>: smoke, steam, sparks and splashes, from the game's particle files.</summary>
    public bool Particles { get; init; } = true;
    /// <summary>With <see cref="Logic"/>: loose props fall, get pushed and can be picked up.</summary>
    public bool Physics { get; init; } = true;
    /// <summary>With <see cref="Physics"/>: models of static props that give way too, though the map bolts them down.</summary>
    public IReadOnlyList<string> LooseStatics { get; init; } = [];
    internal IReadOnlyList<string> Loosened => !Logic ? [] : !Physics ? [SourceGltf.LooseStatics.Makers] : [SourceGltf.LooseStatics.Gibs, SourceGltf.LooseStatics.Makers, .. StaticProps ? LooseStatics : []];
    public bool Flexes { get; init; } = true;
    /// <summary>Maps with logic: faces and lips move in scenes.</summary>
    public bool Faces { get; init; } = true;
    /// <summary>Sequence labels to import with models; "*" = all, empty = none.</summary>
    public IReadOnlyList<string> Sequences { get; init; } = [];
    /// <summary>Game for files outside any game folder: a gameinfo.txt path or a Steam AppId. Empty = guess from installed games.</summary>
    public string DefaultGame { get; init; } = "";
    /// <summary>Steam's name of the language texts and signs are in ("russian"), as the games' own -language; empty = English. What a game doesn't have in it stays English.</summary>
    public string Language { get; init; } = "";
    internal string Tongue => Language.Trim().ToLowerInvariant() is { Length: > 0 } l && l.All(char.IsAsciiLetter) ? l : SourceFs.MountOptions.English;
    /// <summary>Convert this map ("d1_trainstation_02") of the dropped file's folder or game instead of the file itself.</summary>
    public string Map { get; init; } = "";
    /// <summary>With <see cref="Map"/>: its info_landmark to report in <see cref="DropResult.Landmark"/>.</summary>
    public string Landmark { get; init; } = "";
    public string? SteamRoot { get; init; }
    /// <summary>User mount config; null = <see cref="SourceFs.MountConfig.DefaultPath"/> when it exists, "" = none.</summary>
    public string? Mounts { get; init; }
    public string? CacheDirectory { get; init; }
    public long CacheLimitMegabytes { get; init; } = 4096;
    /// <summary>Most models taken from one dropped VPK.</summary>
    public int MaxArchiveModels { get; init; } = 8;

    static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true, Converters = { new JsonStringEnumConverter() } };

    public static DropOptions Parse(string? json) => string.IsNullOrWhiteSpace(json) ? new() : JsonSerializer.Deserialize<DropOptions>(json, Json) ?? new();
}
