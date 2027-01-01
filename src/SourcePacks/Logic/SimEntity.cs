using System.Globalization;
using System.Numerics;
using SourceEntities;

namespace SourcePacks.Logic;

/// <summary>An output connection as the running entity holds it: AddOutput appends, and finite <see cref="TimesLeft"/> counts down.</summary>
public sealed class SimConnection(string output, string target, string input, string parameter, float delay, int timesLeft)
{
    public string Output { get; } = output;
    public string Target { get; } = target;
    public string Input { get; } = input;
    public string Parameter { get; } = parameter;
    public float Delay { get; } = delay;
    /// <summary>-1 fires forever (EVENT_FIRE_ALWAYS); the connection is dropped when this reaches 0.</summary>
    public int TimesLeft { get; internal set; } = timesLeft;

    public static SimConnection From(EntityConnection c) => new(c.Output, c.Target, c.Input, c.Parameter, c.Delay, c.TimesToFire);
    public override string ToString() => $"{Output} -> {Target}.{Input}({Parameter}) +{Delay.ToString(CultureInfo.InvariantCulture)}s";
}

/// <summary>
/// One entity inside a <see cref="LogicWorld"/>: a lump entity (or a runtime one such as the player or a template copy) with mutable
/// keyvalues and outputs, plus the <see cref="EntityLogic"/> its handler provided, if any.
/// </summary>
public sealed class SimEntity
{
    readonly Dictionary<string, string> keyValues = new(StringComparer.OrdinalIgnoreCase);

    internal SimEntity(int id, Entity? source, string className, IEnumerable<KeyValuePair<string, string>> keyValues)
    {
        Id = id;
        Source = source;
        ClassName = className;
        foreach (var (k, v) in keyValues) this.keyValues[k] = v; // last value wins, like CBaseEntity::KeyValue applied in order
        Name = Get("targetname") is { Length: > 0 } n ? n : null;
    }

    public int Id { get; }
    /// <summary>The lump entity, or null for runtime entities (the player).</summary>
    public Entity? Source { get; }
    public string ClassName { get; }
    public string? Name { get; internal set { field = value; Renamed?.Invoke(); } }
    internal Action? Renamed { get; set; }
    public IReadOnlyDictionary<string, string> KeyValues => keyValues;
    public List<SimConnection> Connections { get; } = [];
    public EntityHandler? Handler { get; internal set; }
    public EntityLogic? Logic { get; internal set; }
    /// <summary>Killed or removed (UTIL_Remove); it no longer receives inputs or thinks.</summary>
    public bool Removed { get; internal set; }

    /// <summary>DisableDraw/EnableDraw: an undrawn entity is still there and still solid.</summary>
    public bool Drawn { get; internal set; } = true;
    /// <summary>Which of the looks the converter made of it is shown, for things that have some without a logic of their own.</summary>
    public int Look { get; set; }
    /// <summary>"r g b" that the input Color gave it; null = as the map has it.</summary>
    public string? Paint { get; internal set; }

    public string? Get(string key) => keyValues.GetValueOrDefault(key);
    public void Set(string key, string value)
    {
        keyValues[key] = value;
        if (key.Equals("targetname", StringComparison.OrdinalIgnoreCase)) Name = value.Length > 0 ? value : null;
    }

    public float Float(string key, float fallback = 0) => Get(key) is { } s ? (float)IoValue.Atof(s) : fallback;
    public int Int(string key, int fallback = 0) => Get(key) is { } s ? IoValue.Atoi(s) : fallback;
    public bool HasSpawnFlag(int bit) => (Int("spawnflags") & bit) != 0;

    /// <summary>A "x y z" keyvalue; missing components are 0, like sscanf into a zeroed vector.</summary>
    public Vector3 Vector(string key)
    {
        var p = (Get(key) ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        float C(int i) => i < p.Length ? (float)IoValue.Atof(p[i]) : 0;
        return new(C(0), C(1), C(2));
    }

    public override string ToString() => Name is { } n ? $"{ClassName} '{n}'" : Source?.ToString() ?? ClassName;
}
