using SourceEntities;
using SourceFormats;
using SourceFormats.Choreo;
using SourceFs;
using SourcePacks.Logic;

namespace SourceImport;

/// <summary>The choreographed scenes a map's entities name, by normalized path, and those that couldn't be had.</summary>
public sealed record MapScenes(Dictionary<string, SceneCue[]> Scenes, IReadOnlyList<string> Missing)
{
    /// <summary>With the curves of the faces, which only <see cref="MapFaces"/> needs.</summary>
    public Dictionary<string, ChoreoScene> Whole { get; init; } = [];

    /// <summary>What a running scene does something with; the rest needn't be saved.</summary>
    static readonly HashSet<string> Used = ["speak", "moveto", "face", "sequence", "gesture", "firetrigger", "loop", "interrupt", "section"];

    public static MapScenes Read(EntityLump lump, MountedFileSystem fs, GapList? gaps = null, IEnumerable<string>? more = null)
    {
        var files = new SceneFiles(fs);
        var scenes = new Dictionary<string, SceneCue[]>(StringComparer.Ordinal);
        var whole = new Dictionary<string, ChoreoScene>(StringComparer.Ordinal);
        var missing = new List<string>();
        foreach (var name in lump.Entities.Where(e => e.ClassName.Equals("logic_choreographed_scene", StringComparison.OrdinalIgnoreCase)).Select(e => e.Get("SceneFile")).OfType<string>().Concat(more ?? []).Where(n => n.Length > 0).Select(SourcePath.Normalize).Distinct())
            try
            {
                if (files.Load(name) is not { } scene) { missing.Add(name); continue; }
                if (gaps is not null) MapGaps.Note(gaps, name, scene, t => Used.Contains(t) || t is "flexanimation" or "expression");
                whole[name] = scene;
                var end = scene.Events.Select(e => Math.Max(e.Start, e.End)).DefaultIfEmpty(0).Max();
                scenes[name] = [.. scene.Events.Where(e => Used.Contains(e.Type)).Select(e => new SceneCue(e.Actor, e.Type, e.Start, e.End, e.Param, e.Param2, e.Resume, e.Loops, e.Distance) { Ramp = e.Type == "gesture" ? e.Ramp : [], Marks = e.Type == "gesture" ? e.Marks : [] }),
                    new("", "end", end, end, "", "", false, 0)]; // faces and looks can outlast everything else
            }
            catch (InvalidDataException e) { missing.Add($"{name} ({e.Message})"); }
        return new(scenes, missing) { Whole = whole };
    }

    public IReadOnlyList<SceneCue>? Find(string name) => Find(Scenes, name);
    public static IReadOnlyList<SceneCue>? Find(Dictionary<string, SceneCue[]> scenes, string name) => scenes.GetValueOrDefault(SourcePath.Normalize(name));
}
