namespace SourceEntities;

public enum TargetKind
{
    /// <summary>No target; the engine fires nothing.</summary>
    Empty,
    /// <summary>A targetname (or, failing that, a classname) matched exactly, case-insensitively.</summary>
    Name,
    /// <summary>Contains '*': the engine matches the prefix before the first '*' (only trailing wildcards are supported).</summary>
    Wildcard,
    Activator,
    Caller,
    Self,
    /// <summary>!player (player 1, or every player via NameMatchesComplex), !pvsplayer, and branch player/character names
    /// (Portal 2 co-op !player_blue/!player_orange, L4D2 survivors !bill...!zoey).</summary>
    Player,
    /// <summary>!picker: the entity under player 1's crosshair.</summary>
    Picker,
    /// <summary>Other names the game resolves from runtime context (!speechtarget, !friend, !enemy on the Portal 2 branch).</summary>
    Context,
    /// <summary>A '!' name none of the surveyed server.dlls handle (Warning "Invalid entity search name").</summary>
    UnknownProcedural,
}

/// <summary>Classifies an output target the way CGlobalEntityList::FindEntityByName/FindEntityProcedural do (game/server/entitylist.cpp).</summary>
public readonly record struct EntityTarget(TargetKind Kind, string Text)
{
    public static EntityTarget Classify(string target) => new(target switch
    {
        "" => TargetKind.Empty,
        _ when target[0] == '!' => Procedural.GetValueOrDefault(target[1..], TargetKind.UnknownProcedural),
        _ when target.Contains('*') => TargetKind.Wildcard,
        _ => TargetKind.Name,
    }, target);

    /// <summary>
    /// FindEntityProcedural names (compared with FStrEq, which is case-insensitive: "!Activator" works). Base set from
    /// entitylist.cpp; the rest are strings in the installed server.dlls (Portal 2/INFRA/P2CE/Revolution, L4D2).
    /// </summary>
    public static readonly IReadOnlyDictionary<string, TargetKind> Procedural = new Dictionary<string, TargetKind>(StringComparer.OrdinalIgnoreCase)
    {
        ["activator"] = TargetKind.Activator, ["caller"] = TargetKind.Caller, ["self"] = TargetKind.Self,
        ["player"] = TargetKind.Player, ["pvsplayer"] = TargetKind.Player, ["picker"] = TargetKind.Picker,
        ["player_blue"] = TargetKind.Player, ["player_orange"] = TargetKind.Player,
        ["bill"] = TargetKind.Player, ["francis"] = TargetKind.Player, ["louis"] = TargetKind.Player, ["zoey"] = TargetKind.Player,
        ["coach"] = TargetKind.Player, ["ellis"] = TargetKind.Player, ["nick"] = TargetKind.Player, ["rochelle"] = TargetKind.Player,
        ["speechtarget"] = TargetKind.Context, ["friend"] = TargetKind.Context, ["enemy"] = TargetKind.Context,
    };

    /// <summary>Resolved only at runtime from the firing context (activator, caller, players, crosshair, AI context).</summary>
    public bool IsDynamic => Kind is TargetKind.Activator or TargetKind.Caller or TargetKind.Player or TargetKind.Picker or TargetKind.Context;

    /// <summary>
    /// baseentity.cpp NamesMatch/EntityNamesMatch: case-insensitive compare that succeeds when both strings end together or the
    /// query reaches a '*'. An unnamed entity matches only "" or a query starting with '*'.
    /// </summary>
    public static bool NamesMatch(string query, string? name)
    {
        if (string.IsNullOrEmpty(name)) return query.Length == 0 || query[0] == '*';
        var i = 0;
        while (i < name.Length && i < query.Length && char.ToLowerInvariant(name[i]) == char.ToLowerInvariant(query[i])) i++;
        if (i == query.Length && i == name.Length) return true;
        return i < query.Length && query[i] == '*';
    }
}
