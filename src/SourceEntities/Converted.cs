namespace SourceEntities;

/// <summary>What phys_convert makes fall: the converter puts a loose copy of each model it names on the map. Brushes, trains and things on a parent aren't done.</summary>
public static class Converted
{
    public static string Name(int converter, int thing) => $"source loose {converter} {thing}";

    public static IEnumerable<Entity> CopiesOf(EntityLump lump, int next)
    {
        foreach (var e in lump.Entities)
        {
            if (!e.ClassName.Equals("phys_convert", StringComparison.OrdinalIgnoreCase) || e.Get("target") is not { Length: > 0 } target) continue;
            foreach (var t in lump.Entities)
            {
                if (t.TargetName is not { } name || !EntityTarget.NamesMatch(target, name) || t.Get("model") is not { } model || !model.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase)
                    || t.ClassName.StartsWith("prop_physics", StringComparison.OrdinalIgnoreCase) || t.ClassName.StartsWith("npc_", StringComparison.OrdinalIgnoreCase)) continue;
                List<KeyValuePair<string, string>> keys = [new("classname", "prop_physics"), new("targetname", Name(e.Index, t.Index)), new("model", model), new("origin", t.Get("origin") ?? "0 0 0"), new("angles", t.Get("angles") ?? "0 0 0"), new("spawnflags", "0")];
                foreach (var k in new[] { "skin", "rendercolor", "modelscale" }) if (t.Get(k) is { Length: > 0 } v) keys.Add(new(k, v));
                yield return new(next++, keys);
            }
        }
    }
}
