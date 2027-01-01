namespace SourceEntities;

/// <summary>
/// Whom an npc_maker makes. Maps name only a class there, so the converter puts one person of that class on the map for each, as a pattern (spawnflag 2048) that nobody sees until it is made, like
/// those npc_template_maker has by itself.
/// </summary>
public static class Makers
{
    /// <summary>On the pattern: the number of its maker.</summary>
    public const string Key = "source maker";
    public const int Pattern = 2048;

    /// <summary>Black Mesa's portals have the same keys.</summary>
    public static bool Makes(string className) => className.ToLowerInvariant() is "npc_maker" or "env_xen_portal";

    public static IEnumerable<Entity> PatternsOf(EntityLump lump, int next)
    {
        foreach (var e in lump.Entities)
        {
            if (!Makes(e.ClassName) || e.Get("NPCType") is not { Length: > 0 } type) continue;
            List<KeyValuePair<string, string>> keys = [new("classname", type.Trim()), new(Key, $"{e.Index}"), new("origin", e.Get("origin") ?? "0 0 0"), new("angles", e.Get("angles") ?? "0 0 0"), new("spawnflags", $"{Pattern}")];
            void Take(string from, string to) { if (e.Get(from) is { Length: > 0 } v && v != "0") keys.Add(new(to, v)); }
            Take("NPCTargetname", "targetname"); Take("NPCSquadName", "squadname"); Take("NPCHintGroup", "hintgroup"); Take("additionalequipment", "additionalequipment");
            yield return new(next++, keys);
        }
    }
}
