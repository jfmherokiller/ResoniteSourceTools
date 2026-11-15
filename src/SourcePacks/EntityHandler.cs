using System.Globalization;
using SourceEntities;

namespace SourcePacks;

/// <summary>
/// Converts one classname. The defaults keep the generic fallback but mark the class as handled, so an empty subclass (or a generated
/// stub) already moves a class off the unhandled report. Override <see cref="Convert"/> to add features.
/// </summary>
public abstract class EntityHandler
{
    /// <summary>The class schema, usually a generated FGD table (see <see cref="HandlerStubGenerator"/>).</summary>
    public virtual EntitySchema? Schema => null;
    /// <summary>Inputs this handler implements, for the I/O compiler; the report lists map inputs missing from it.</summary>
    public virtual IReadOnlyList<IoPort> Inputs => Schema?.Inputs ?? [];
    /// <summary>Outputs this handler can fire.</summary>
    public virtual IReadOnlyList<IoPort> Outputs => Schema?.Outputs ?? [];
    public virtual StateScope Scope => StateScope.World;

    public virtual SceneEntity Convert(HandlerContext context) => context.Generic();

    /// <summary>
    /// Runtime behaviour for <see cref="Logic.LogicWorld"/> (the executable reference for the I/O compiler); null when the class has none
    /// to simulate, in which case inputs it receives are traced as unhandled.
    /// </summary>
    public virtual Logic.EntityLogic? CreateLogic(Logic.SimEntity entity) => null;
}

/// <summary>What a handler sees: the entity, the map's I/O graph, the FGD schema (when one is loaded) and the handler it overrides.</summary>
public sealed class HandlerContext
{
    internal HandlerContext(Entity entity, IoGraph graph, HandlerRegistration registration, EntitySchema? fgdSchema)
    {
        Entity = entity;
        Graph = graph;
        Registration = registration;
        FgdSchema = fgdSchema;
    }

    public Entity Entity { get; }
    public IoGraph Graph { get; }
    public HandlerRegistration Registration { get; }
    /// <summary>The class schema from the game's FGD chain, if one was loaded for this conversion.</summary>
    public EntitySchema? FgdSchema { get; }

    /// <summary>The generic description with this handler's ports and scope applied.</summary>
    public SceneEntity Generic() => Apply(GenericEntity.Describe(Entity, Graph));

    /// <summary>
    /// Runs the handler this one overrides (a mod's func_door over Base's), or <see cref="Generic"/> when there is none. The result carries
    /// this handler's pack, scope and ports: an overriding handler declares its full I/O (subclass the base handler to inherit it).
    /// </summary>
    public SceneEntity Base() =>
        Registration.Overridden is { } prev ? Apply(prev.Handler.Convert(new HandlerContext(Entity, Graph, prev, FgdSchema))) : Generic();

    /// <summary>
    /// <see cref="Base"/> plus a <see cref="SceneFeature"/> carrying <paramref name="keys"/>: the entity's value, else the schema default
    /// (the handler's own schema first, then the loaded FGD), so SourceToResonite reads one normalised set of properties.
    /// </summary>
    public SceneEntity WithFeature(string feature, params string[] keys)
    {
        var s = Base();
        var schema = Registration.Handler.Schema ?? FgdSchema;
        var props = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var k in keys)
            if ((Entity.Get(k) ?? schema?.KeyValue(k)?.Default) is { } v) props[k] = v;
        s.Features.Add(new SceneFeature(feature, props));
        return s;
    }

    SceneEntity Apply(SceneEntity s)
    {
        var h = Registration.Handler;
        s.Scope = h.Scope;
        s.DeclaredInputs = h.Inputs;
        s.DeclaredOutputs = h.Outputs;
        s.HandledBy = Registration.Pack.Id;
        return s;
    }
}

/// <summary>The fallback for classes no pack handles: model/brush, transform, keyvalues and raw I/O, nothing dropped.</summary>
public static class GenericEntity
{
    public static SceneEntity Describe(Entity e, IoGraph graph)
    {
        var s = new SceneEntity(e) { Model = ModelRef.Parse(e.Get("model")), Outputs = graph.Outgoing(e) };
        if (e.TryGetVector("origin", out var o)) s.Origin = o;
        if (e.TryGetVector("angles", out var a)) s.Angles = a;
        else if (e.Get("angle") is { } yaw && float.TryParse(yaw, NumberStyles.Float, CultureInfo.InvariantCulture, out var y))
            // Legacy "angle" is a yaw; -1 means up and -2 down (SetMovedir in game/server/subs.cpp).
            s.Angles = y switch { -1 => new(-90, 0, 0), -2 => new(90, 0, 0), _ => new(0, y, 0) };
        return s;
    }
}
