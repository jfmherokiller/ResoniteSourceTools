namespace SourceEntities;

/// <summary>The balls of point_energy_ball_launcher. The converter puts one on the map for each launcher, which is taken away at the start and comes back with each launch.</summary>
public static class Pellets
{
    public const string ClassName = "prop_energy_ball";
    public static string Name(int launcher) => $"source pellet {launcher}";

    public static IEnumerable<Entity> PatternsOf(EntityLump lump, int next)
    {
        foreach (var e in lump.Entities)
            if (e.ClassName.Equals("point_energy_ball_launcher", StringComparison.OrdinalIgnoreCase))
                yield return new(next++, [new("classname", ClassName), new("targetname", Name(e.Index)), new("model", "models/effects/combineball.mdl"), new("origin", e.Get("origin") ?? "0 0 0"), new("solid", "0")]);
    }
}
