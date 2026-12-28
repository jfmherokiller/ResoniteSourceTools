namespace SourceFs;

/// <summary>Engine branch a game ships on. SourceFormats maps it to format expectations (EngineProfile).</summary>
public enum EngineBranch
{
    /// <summary>Orange Box / SDK 2013 (HL2, Portal, GMod, Black Mesa).</summary>
    Sdk2013,
    /// <summary>Portal 2 / L4D2 / CS:GO / SFM (also INFRA).</summary>
    Portal2,
    /// <summary>Strata (P2CE, Portal Revolution).</summary>
    Strata,
}

/// <summary>How a profile was chosen, for diagnostics.</summary>
public enum ProfileMatch { SteamAppId, GameName, Heuristic, Override }

/// <summary>A known game: how to read its gameinfo and which engine branch it ships on.</summary>
public sealed record GameProfile(
    string Key,
    string Name,
    GameInfoDialect Dialect,
    EngineBranch Branch,
    IReadOnlyList<int> AppIds,
    IReadOnlyList<string> GameNames)
{
    public ProfileMatch MatchedBy { get; init; } = ProfileMatch.Override;

    /// <summary>Unlisted search paths this game's filesystem adds (see <see cref="ImplicitMounts"/>).</summary>
    public ImplicitMounts Implicit { get; init; }

    /// <summary>Dir name the filesystem keys update/DLC mounting on; Portal 2 and INFRA hardcode "portal2"/"infra".</summary>
    public string? ContentName { get; init; }
}

/// <summary>Built-in game profiles; detection is SteamAppId, then gameinfo `game` name, then a search-path heuristic.</summary>
public static class GameProfiles
{
    // AppIds are the gameinfo FileSystem/SteamAppId values seen in local installs (docs/engine-branches.md).
    public static readonly IReadOnlyList<GameProfile> All =
    [
        new("sdk2013sp", "Source SDK Base 2013 Singleplayer", GameInfoDialect.Sdk2013, EngineBranch.Sdk2013, [243730], []),
        new("sdk2013mp", "Source SDK Base 2013 Multiplayer", GameInfoDialect.Sdk2013, EngineBranch.Sdk2013, [243750], []),
        new("hl2", "Half-Life 2", GameInfoDialect.Sdk2013, EngineBranch.Sdk2013, [220], ["HALF-LIFE 2", "Half-Life 2: Lost Coast"]),
        new("ep1", "Half-Life 2: Episode One", GameInfoDialect.Sdk2013, EngineBranch.Sdk2013, [380], []),
        new("ep2", "Half-Life 2: Episode Two", GameInfoDialect.Sdk2013, EngineBranch.Sdk2013, [420], []),
        new("portal", "Portal", GameInfoDialect.Sdk2013, EngineBranch.Sdk2013, [400], ["Portal"]),
        new("portal2", "Portal 2", GameInfoDialect.Modern, EngineBranch.Portal2, [620], ["PORTAL 2"])
            { Implicit = ImplicitMounts.Update | ImplicitMounts.Dlc | ImplicitMounts.LanguageDlc, ContentName = "portal2" },
        // L4D2 lists update/ and its DLC dirs in gameinfo; only addons are implicit.
        new("l4d2", "Left 4 Dead 2", GameInfoDialect.Modern, EngineBranch.Portal2, [550], ["Left 4 Dead 2"]) { Implicit = ImplicitMounts.Addons },
        new("gmod", "Garry's Mod", GameInfoDialect.Sdk2013, EngineBranch.Sdk2013, [4000], ["Garry's Mod"]),
        new("bms", "Black Mesa", GameInfoDialect.Sdk2013, EngineBranch.Sdk2013, [362890], ["Black Mesa"]),
        new("infra", "INFRA", GameInfoDialect.Modern, EngineBranch.Portal2, [251110], ["INFRA"])
            { Implicit = ImplicitMounts.Update | ImplicitMounts.Dlc, ContentName = "infra" },
        // Every SFM gameinfo (usermod, tf, tf_movies, hl2, left4dead2_movies) says 1840; filesystem_stdio.dll has pak%02d but no update/DLC strings.
        new("sfm", "Source Filmmaker", GameInfoDialect.Modern, EngineBranch.Portal2, [1840], ["Source Filmmaker [Beta]"]),
        new("p2ce", "Portal 2: Community Edition", GameInfoDialect.Modern, EngineBranch.Strata, [440000], ["Portal 2: Community Edition"]),
        new("revolution", "Portal: Revolution", GameInfoDialect.Modern, EngineBranch.Strata, [601360], ["Portal: Revolution"]),
    ];

    public static GameProfile? ByKey(string key) =>
        All.FirstOrDefault(p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase));

    /// <summary>Picks a profile for a gameinfo. Unknown games get a heuristic profile keyed "unknown".</summary>
    public static GameProfile Detect(GameInfo info)
    {
        if (info.SteamAppId is { } id && All.FirstOrDefault(p => p.AppIds.Contains(id)) is { } byId)
            return byId with { MatchedBy = ProfileMatch.SteamAppId };
        if (info.Game is { } game && All.FirstOrDefault(p => p.GameNames.Contains(game.Trim(), StringComparer.OrdinalIgnoreCase)) is { } byName)
            return byName with { MatchedBy = ProfileMatch.GameName };
        var dialect = GuessDialect(info);
        return new("unknown", info.Game ?? "unknown", dialect, dialect == GameInfoDialect.Sdk2013 ? EngineBranch.Sdk2013 : EngineBranch.Portal2, [], [])
        { MatchedBy = ProfileMatch.Heuristic };
    }

    /// <summary>Detects, then applies user overrides: a profile key replaces detection, a dialect replaces the profile's dialect.</summary>
    public static GameProfile Resolve(GameInfo info, string? profileKey = null, GameInfoDialect? dialect = null)
    {
        var profile = profileKey is null ? Detect(info)
            : (ByKey(profileKey) ?? throw new ArgumentException($"unknown game profile '{profileKey}'", nameof(profileKey))) with { MatchedBy = ProfileMatch.Override };
        return dialect is { } d && d != profile.Dialect ? profile with { Dialect = d, MatchedBy = ProfileMatch.Override } : profile;
    }

    /// <summary>
    /// Fallback for mods: SDK 2013 tokens mean Sdk2013; a pak01 next to gameinfo means Modern;
    /// explicitly listed VPKs mean Sdk2013; plain Game dirs mean Modern.
    /// </summary>
    public static GameInfoDialect GuessDialect(GameInfo info)
    {
        if (info.SearchPaths.Any(p => p.RawValue.Contains("|all_source_engine_paths|", StringComparison.OrdinalIgnoreCase)))
            return GameInfoDialect.Sdk2013;
        if (File.Exists(Path.Combine(info.GameInfoDirectory, "pak01_dir.vpk")))
            return GameInfoDialect.Modern;
        return info.SearchPaths.Any(p => p.RawValue.EndsWith(".vpk", StringComparison.OrdinalIgnoreCase))
            ? GameInfoDialect.Sdk2013 : GameInfoDialect.Modern;
    }
}
