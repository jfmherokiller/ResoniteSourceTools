using SourceFs;
using SourcePack.HalfLife2;

namespace SourceImport;

// Faces: every scene with something to say to them plays its clip along (MapFaces).
public sealed partial class MapLogic
{
    /// <summary>Play a clip (index into <see cref="Setup.Faces"/>) on this person's face from a second on; <paramref name="Rate"/> 0 = hold it there, <paramref name="Clip"/> -1 = back to rest.</summary>
    public sealed record Face(int E, int Clip, float From, float Rate);

    sealed class Showing { public required SceneLogic Scene; public int Starts, Clip; public double At, Since; public bool Held; }

    readonly Dictionary<int, Showing> faces = [];
    (SceneLogic Scene, string File, string[] Roles)[]? talks;

    Dictionary<int, string> Faced()
    {
        var models = data.Faces.Clips.Select(c => c.Model).ToHashSet(StringComparer.Ordinal);
        // Somebody made from a template before the map is shown has the template's number, which is still on the list as gone (bm_c1a0a's guard, who comes along from the tram).
        return models.Count == 0 ? [] : world.Entities.Where(e => e.Logic is CharacterLogic && e.Source is not null).Select(e => (e.Source!.Index, Model: ModelOf(e))).Where(e => e.Model is not null && models.Contains(e.Model)).DistinctBy(e => e.Index).ToDictionary(e => e.Index, e => e.Model!);
    }

    void UpdateFaces(Output o)
    {
        if (data.Faces.Clips.Length == 0) return;
        talks ??= [.. world.Entities.Select(e => e.Logic).OfType<SceneLogic>().Where(s => s.File is not null).Select(s => (s, File: SourcePath.Normalize(s.File!)))
            .Select(s => (s.s, s.File, data.Faces.Clips.Where(c => c.Scene == s.File).Select(c => c.Actor).Distinct().ToArray())).Where(s => s.Item3.Length > 0)];
        foreach (var (scene, file, roles) in talks)
        {
            if (!scene.Playing || scene.Self.Removed) continue;
            foreach (var role in roles)
            {
                if (scene.Actor(role)?.Self is not { Source: { } source } who) continue;
                var shown = faces.GetValueOrDefault(source.Index);
                if (shown is null || shown.Scene != scene || shown.Starts != scene.Starts)
                {
                    // The scene that began last has the face; this one had its turn.
                    if (shown is not null && shown.Scene != scene && shown.Scene.Playing && begun.GetValueOrDefault(scene) == scene.Starts) continue;
                    var model = ModelOf(who);
                    var clip = Array.FindIndex(data.Faces.Clips, c => c.Scene == file && c.Actor == role && c.Model == model);
                    if (clip < 0) continue;
                    faces[source.Index] = shown = new() { Scene = scene, Starts = scene.Starts, Clip = clip };
                }
                else if (shown.Held == scene.Paused && Math.Abs(scene.Time - (shown.At + (shown.Held ? 0 : world.Time - shown.Since))) < 0.1) continue;
                (shown.At, shown.Since, shown.Held) = (scene.Time, world.Time, scene.Paused);
                o.Faces.Add(new(source.Index, shown.Clip, (float)scene.Time, scene.Paused ? 0 : 1));
            }
            begun[scene] = scene.Starts;
        }
        foreach (var (e, shown) in faces.Where(f => !f.Value.Scene.Playing || f.Value.Scene.Self.Removed).ToList())
        {
            faces.Remove(e);
            o.Faces.Add(new(e, -1, 0, 1));
        }
    }

    readonly Dictionary<SceneLogic, int> begun = [];
}
