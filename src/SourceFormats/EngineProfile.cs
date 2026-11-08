namespace SourceFormats;

using SourceFs;

/// <summary>
/// Format versions expected on an engine branch, for UI defaults and validation only.
/// Readers branch on the version in each file; see docs/engine-branches.md for the observed matrix.
/// </summary>
public sealed record EngineProfile(
    string Name,
    EngineBranch Branch,
    IReadOnlySet<int> BspVersions,
    IReadOnlySet<int> MdlVersions,
    int MaxVtfMinor)
{
    public static readonly EngineProfile Sdk2013 = new("SDK 2013 / Orange Box", EngineBranch.Sdk2013, Set(19, 20), Set(44, 45, 46, 47, 48), 5);
    public static readonly EngineProfile Portal2Branch = new("Portal 2 / L4D2 / CS:GO / SFM", EngineBranch.Portal2, Set(21, 22), Set(48, 49), 5);
    public static readonly EngineProfile Strata = new("Strata (P2CE, Revolution)", EngineBranch.Strata, Set(21, 25), Set(44, 46, 48, 49), 6);

    public static EngineProfile For(EngineBranch branch) => branch switch
    {
        EngineBranch.Sdk2013 => Sdk2013,
        EngineBranch.Portal2 => Portal2Branch,
        EngineBranch.Strata => Strata,
        _ => throw new ArgumentOutOfRangeException(nameof(branch)),
    };

    public static EngineProfile For(GameProfile game) => For(game.Branch);

    static IReadOnlySet<int> Set(params int[] v) => v.ToHashSet();
}
