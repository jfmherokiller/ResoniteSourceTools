using SourceFormats.Materials;
using SourceFormats.Models;
using SourceFs;
using SourcePack.Base;

namespace SourceImport;

/// <summary>Puts what a prop's model says about breaking (its prop_data, CPropData::ParsePropFromKV) into the entity's own keys, where <see cref="BreakingProp"/> reads them.</summary>
static class MapProps
{
    static readonly (string Model, string Key)[] Wanted = [("health", BreakingProp.HealthKey), ("explosive_damage", BreakingProp.DamageKey), ("explosive_radius", BreakingProp.RadiusKey), ("dmg.club", BreakingProp.ClubKey), ("damage_table", BreakingProp.TableKey)];

    public static string[][] Fill(string[][] entities, MountedFileSystem fs)
    {
        Dictionary<string, KvNode>? shared = null, surfaces = null;
        var known = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        return [.. entities.Select(e =>
        {
            string? Get(string key) { for (var i = 0; i + 1 < e.Length; i += 2) if (e[i].Equals(key, StringComparison.OrdinalIgnoreCase)) return e[i + 1]; return null; }
            // The _override classes go by the map alone.
            if (Get("classname")?.ToLowerInvariant() is not ("prop_physics" or "prop_physics_multiplayer" or "prop_dynamic") || Get("model") is not { Length: > 0 } model) return e;
            if (!known.TryGetValue(model, out var more)) known[model] = more = Read(fs, model, shared ??= Shared(fs, "scripts/propdata.txt"), surfaces ??= Shared(fs, "scripts/surfaceproperties_manifest.txt"));
            return more.Length == 0 ? e : [.. e, .. more];
        })];
    }

    static string[] Read(MountedFileSystem fs, string model, Dictionary<string, KvNode> shared, Dictionary<string, KvNode> surfaces)
    {
        try
        {
            using var s = fs.Open(SourcePath.Normalize(model));
            if (s is null || StudioModel.Load(s) is not { KeyValues: { Length: > 0 } text } studio) return [];
            var nodes = KeyValuesText.Parse(text);
            var data = nodes.Concat(nodes.SelectMany(n => n.Children)).FirstOrDefault(n => n.IsBlock && n.Key.Equals("prop_data", StringComparison.OrdinalIgnoreCase));
            if (data is null) return [];
            var sound = surfaces.GetValueOrDefault(studio.SurfaceProp) is { } surface ? Of(surface, "break", surfaces) : null;
            return [.. Wanted.SelectMany(w => Of(data, w.Model, shared) is { Length: > 0 } v ? new[] { w.Key, v } : []), .. sound is { Length: > 0 } ? new[] { BreakingProp.SoundKey, sound } : []];
        }
        catch (Exception e) when (e is InvalidDataException or ArgumentOutOfRangeException or IndexOutOfRangeException or FormatException) { return []; } // the exporter reports broken models

        // "base" names a kind of thing in scripts/propdata.txt, which may have one itself.
        string? Of(KvNode node, string key, Dictionary<string, KvNode> shared)
        {
            for (var (n, depth) = ((KvNode?)node, 0); n is not null && depth < 10; depth++, n = n.Find("base")?.Value is { } b ? shared.GetValueOrDefault(b) : null)
                if (n.Find(key)?.Value is { } value) return value;
            return null;
        }
    }

    /// <summary>Blocks by name. A manifest names files whose blocks have no list around them.</summary>
    static Dictionary<string, KvNode> Shared(MountedFileSystem fs, string file)
    {
        var found = new Dictionary<string, KvNode>(StringComparer.OrdinalIgnoreCase);
        IReadOnlyList<KvNode> Nodes(string path)
        {
            using var s = fs.Open(path);
            if (s is null) return [];
            try { return [.. KeyValuesText.Parse(new StreamReader(s).ReadToEnd())]; }
            catch (Exception e) when (e is InvalidDataException or FormatException) { return []; }
        }
        var inside = Nodes(file).SelectMany(r => r.Children).ToList();
        foreach (var n in file.Contains("manifest") ? inside.Where(n => n.Value is not null).SelectMany(n => Nodes(SourcePath.Normalize(n.Value!))) : inside) if (n.IsBlock) found.TryAdd(n.Key, n);
        return found;
    }
}
