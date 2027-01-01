namespace SourceEntities;

/// <summary>What env_shooter throws. The converter puts one loose prop on the map for each, which is taken away at the start and is what gets copied.</summary>
public static class Gibs
{
    public static string Name(int shooter) => $"source gib {shooter}";
    /// <summary>Null = no shooter, or it throws a sprite.</summary>
    public static string? ModelOf(Entity e) => e.ClassName.Equals("env_shooter", StringComparison.OrdinalIgnoreCase) && e.Get("shootmodel") is { } m && m.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase) ? m : null;
}
