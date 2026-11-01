namespace SourceFormats;

using SourceFs;

/// <summary>
/// What a mounted game needs from each reader. Detected from the files rather than hardcoded by game,
/// so unknown mods on a known branch still work. See docs/engine-branches.md for the observed matrix.
/// </summary>
public sealed record EngineProfile(
    string Name,
    GameInfoDialect Dialect,
    IReadOnlySet<int> BspVersions,
    IReadOnlySet<int> MdlVersions,
    int MaxVtfMinor)
{
    public static readonly EngineProfile Sdk2013 = new("SDK 2013 / Orange Box", GameInfoDialect.Sdk2013, Set(19, 20), Set(44, 45, 46, 47, 48), 5);
    public static readonly EngineProfile Portal2Branch = new("Portal 2 / L4D2 / CS:GO / SFM", GameInfoDialect.Modern, Set(21, 22), Set(48, 49), 5);
    public static readonly EngineProfile Strata = new("Strata (P2CE, Revolution)", GameInfoDialect.Modern, Set(21, 25), Set(44, 46, 48, 49), 6);

    static IReadOnlySet<int> Set(params int[] v) => v.ToHashSet();
}
