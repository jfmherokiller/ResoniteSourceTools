using System.Globalization;
using System.Numerics;

namespace SourceEntities;

/// <summary>
/// One entity from the entity lump: keyvalues in file order (duplicates kept, e.g. several OnTrigger outputs) plus the
/// keys that parsed as output connections. Key lookups are case-insensitive like the engine's (stricmp in CBaseEntity::KeyValue).
/// </summary>
public sealed class Entity
{
    readonly List<KeyValuePair<string, string>> keyValues;
    readonly List<EntityConnection> outputs = [];

    public Entity(int index, IEnumerable<KeyValuePair<string, string>> keyValues)
    {
        Index = index;
        this.keyValues = [.. keyValues];
    }

    /// <summary>Position in the lump; 0 is worldspawn.</summary>
    public int Index { get; }
    public IReadOnlyList<KeyValuePair<string, string>> KeyValues => keyValues;
    /// <summary>Keyvalues that parsed as output connections, in file order.</summary>
    public IReadOnlyList<EntityConnection> Outputs => outputs;

    /// <summary>The class. Other names for the same code in the engine come out as the usual one (<see cref="Get"/> has what the map says).</summary>
    public string ClassName => Get("classname") is { } c ? SameClass.GetValueOrDefault(c, c) : "";

    /// <summary>LINK_ENTITY_TO_CLASS with one C++ class for several names, or with one that only differs in games between players.</summary>
    static readonly Dictionary<string, string> SameClass = new(StringComparer.OrdinalIgnoreCase)
    {
        ["dynamic_prop"] = "prop_dynamic", ["physics_prop"] = "prop_physics", ["prop_physics_multiplayer"] = "prop_physics", ["prop_physics_respawnable"] = "prop_physics",
        ["physics_prop_ragdoll"] = "prop_ragdoll", ["func_physbox_multiplayer"] = "func_physbox", ["env_steamjet"] = "env_steam", ["light_glspot"] = "light_spot",
        ["scripted_scene"] = "logic_choreographed_scene", ["momentary_door"] = "func_movelinear", ["vgui_screen_team"] = "vgui_screen", ["prop_sphere"] = "prop_physics", ["func_pushable"] = "func_physbox",
        // Black Mesa's crates break and fall like any prop, and its props that can be stretched do everything a prop_dynamic does.
        ["item_crate"] = "prop_physics", ["prop_scalable"] = "prop_dynamic",
    };
    public string? TargetName => Get("targetname") is { Length: > 0 } n ? n : null;

    /// <summary>The last value for <paramref name="key"/> (the engine applies keyvalues in order, so the last one wins).</summary>
    public string? Get(string key)
    {
        for (var i = keyValues.Count - 1; i >= 0; i--)
            if (string.Equals(keyValues[i].Key, key, StringComparison.OrdinalIgnoreCase)) return keyValues[i].Value;
        return null;
    }

    /// <summary>Every value for <paramref name="key"/> in file order.</summary>
    public IEnumerable<string> GetAll(string key) =>
        keyValues.Where(kv => string.Equals(kv.Key, key, StringComparison.OrdinalIgnoreCase)).Select(kv => kv.Value);

    public bool TryGetVector(string key, out Vector3 value)
    {
        value = default;
        if (Get(key) is not { } s) return false;
        var parts = s.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 3) return false;
        if (!float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var x) ||
            !float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y) ||
            !float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var z)) return false;
        value = new Vector3(x, y, z);
        return true;
    }

    internal void AddOutput(EntityConnection c) => outputs.Add(c);

    public override string ToString() => TargetName is { } n ? $"#{Index} {ClassName} '{n}'" : $"#{Index} {ClassName}";
}
