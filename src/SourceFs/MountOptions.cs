namespace SourceFs;

/// <summary>Search paths a branch's filesystem adds without gameinfo listing them (decoded from each game's filesystem_stdio.dll).</summary>
[Flags]
public enum ImplicitMounts
{
    None = 0,
    /// <summary>Sibling <c>update/</c> (+ its pakNN) ahead of each content dir (Portal 2, INFRA).</summary>
    Update = 1,
    /// <summary>Sibling <c>&lt;content&gt;_dlcN</c> dirs, highest N first, ahead of the content dir (Portal 2, INFRA).</summary>
    Dlc = 2,
    /// <summary>Language search paths use <c>&lt;content&gt;_dlcN_&lt;language&gt;</c> DLC dirs (Portal 2 only).</summary>
    LanguageDlc = 4,
    /// <summary><c>addons/*.vpk</c> and <c>addons/workshop/*.vpk</c> in the mod dir, honouring addonlist.txt (L4D2 engine.dll).</summary>
    Addons = 8,
}

/// <summary>User choices that change which implicit search paths mount.</summary>
public sealed record MountOptions
{
    public static readonly MountOptions Default = new();

    /// <summary>Steam language name ("german", "russian"...). Mounts <c>&lt;dir&gt;_&lt;language&gt;</c> (Modern) or swaps <c>_english</c> (Sdk2013).</summary>
    public string Language { get; init; } = English;
    public const string English = "english";

    /// <summary>Mount user addon VPKs on games that load them (the game does; Hammer and other tools don't).</summary>
    public bool Addons { get; init; } = true;

    /// <summary>Match search-path dirs and VPK names case-insensitively (<see cref="PhysicalPath"/>); null = everywhere but Windows.</summary>
    public bool? CaseFolding { get; init; }
}
