using System.Numerics;
using SourceEntities;

namespace SourcePacks;

/// <summary>Who owns an entity's runtime state: one copy for the session, or one per player (stats, ammo, batteries).</summary>
public enum StateScope { World, PerPlayer }

public enum ModelKind { Brush, Studio, Sprite, Other }

/// <summary>The entity's <c>model</c> keyvalue: <c>*N</c> is brush model N of the BSP, <c>.mdl</c> a studio model, <c>.vmt</c>/<c>.spr</c> a sprite.</summary>
public sealed record ModelRef(ModelKind Kind, string Path, int BrushIndex = -1)
{
    public static ModelRef? Parse(string? model)
    {
        if (string.IsNullOrWhiteSpace(model)) return null;
        model = model.Trim();
        if (model[0] == '*') return int.TryParse(model.AsSpan(1), out var i) && i >= 0 ? new(ModelKind.Brush, model, i) : new(ModelKind.Other, model);
        var ext = System.IO.Path.GetExtension(model).ToLowerInvariant();
        return new(ext switch { ".mdl" => ModelKind.Studio, ".vmt" or ".spr" => ModelKind.Sprite, _ => ModelKind.Other }, model.Replace('\\', '/'));
    }
}

/// <summary>An abstract behaviour a handler attaches (e.g. "door" with speed/distance); SourceToResonite maps these to components.</summary>
public sealed record SceneFeature(string Name, IReadOnlyDictionary<string, string> Properties)
{
    public SceneFeature(string name) : this(name, new Dictionary<string, string>()) { }
}

/// <summary>
/// Resonite-free description of one converted entity. The generic fallback fills transform, model, keyvalues and raw I/O; handlers add
/// features, declared ports and a state scope. SourceToResonite consumes this later.
/// </summary>
public sealed class SceneEntity(Entity source)
{
    public Entity Source { get; } = source;
    public string ClassName => Source.ClassName;
    public string? Name => Source.TargetName;
    /// <summary>Source units and axes (Z-up, inches); conversion happens in SourceToResonite.</summary>
    public Vector3 Origin { get; set; }
    /// <summary>Pitch, yaw, roll in degrees (QAngle order).</summary>
    public Vector3 Angles { get; set; }
    public ModelRef? Model { get; set; }
    /// <summary>All keyvalues in file order, duplicates kept.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> KeyValues => Source.KeyValues;
    /// <summary>Raw output connections with their resolved targets.</summary>
    public IReadOnlyList<IoEdge> Outputs { get; set; } = [];
    public StateScope Scope { get; set; }
    /// <summary>Id of the pack whose handler produced this, or null for the generic fallback.</summary>
    public string? HandledBy { get; set; }
    public IReadOnlyList<IoPort> DeclaredInputs { get; set; } = [];
    public IReadOnlyList<IoPort> DeclaredOutputs { get; set; } = [];
    public List<SceneFeature> Features { get; } = [];
    /// <summary>Set by a handler that compiles the entity away (e.g. into its parent); the report still counts it.</summary>
    public string? OmitReason { get; set; }

    public override string ToString() => $"{Source}{(HandledBy is null ? " [generic]" : $" [{HandledBy}]")}";
}
