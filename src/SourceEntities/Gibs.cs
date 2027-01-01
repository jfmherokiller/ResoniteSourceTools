namespace SourceEntities;

/// <summary>What env_shooter throws. The converter puts one loose prop on the map for each, which is taken away at the start and is what gets copied.</summary>
public static class Gibs
{
    public static string Name(int shooter) => $"source gib {shooter}";
    /// <summary>Null = no shooter, or it throws a sprite.</summary>
    public static string? ModelOf(Entity e) => e.ClassName.ToLowerInvariant() switch
    {
        "env_shooter" or "env_rotorshooter" => e.Get("shootmodel") is { } m && m.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase) ? m : null,
        "gibshooter" => "models/gibs/hgibs.mdl",
        _ => null,
    };
}
