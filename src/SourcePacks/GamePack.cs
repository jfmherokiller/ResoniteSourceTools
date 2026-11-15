using SourceFs;

namespace SourcePacks;

/// <summary>
/// A game pack (docs/architecture.md): a DLL that registers classname handlers, shared inputs, per-player state and prefabs for one game
/// or engine layer. Packs mirror the FGD chain (Base ≈ base.fgd, HL2 ≈ halflife2.fgd, INFRA ≈ INFRA.fgd); dependencies register first,
/// so a pack's handlers override those of the packs it depends on.
/// </summary>
public interface IGamePack
{
    /// <summary>Stable id other packs depend on ("base", "hl2", "infra").</summary>
    string Id { get; }
    string Name { get; }
    IReadOnlyList<string> DependsOn { get; }
    GameDetection Detection { get; }
    void Register(PackRegistrar registrar);
}

public enum PackMatchKind { Always, SteamAppId, GameName, SearchPath, Dependency, Explicit }

/// <summary>
/// Which games a pack serves: gameinfo SteamAppId, <c>game</c> name, or a search-path signature (a dir name such as "ep2", or a path
/// suffix such as "hl2/hl2_misc.vpk"; the gameinfo's own folder counts too). Mods resolve through their base AppId, so a pack that
/// lists 243730 covers SDK 2013 SP mods.
/// </summary>
public sealed record GameDetection(IReadOnlyList<int> AppIds, IReadOnlyList<string> GameNames, IReadOnlyList<string> SearchPaths, bool Always = false)
{
    /// <summary>Serves every game (the Base pack).</summary>
    public static readonly GameDetection Any = new([], [], [], true);
    /// <summary>Only loads as a dependency or when selected explicitly.</summary>
    public static readonly GameDetection None = new([], [], []);

    public PackMatchKind? Match(GameInfo info)
    {
        if (Always) return PackMatchKind.Always;
        if (info.SteamAppId is { } id && AppIds.Contains(id)) return PackMatchKind.SteamAppId;
        if (info.Game is { } g && GameNames.Any(n => n.Equals(g.Trim(), StringComparison.OrdinalIgnoreCase))) return PackMatchKind.GameName;
        if (SearchPaths.Count == 0) return null;
        // The mod's own dir is "|gameinfo_path|.", so its folder name stands in for it.
        var paths = info.SearchPaths.Select(p => Normalize(p.RawValue)).Append(Normalize(Path.GetFileName(info.GameInfoDirectory))).ToList();
        foreach (var sig in SearchPaths.Select(Normalize))
            if (sig.Length > 0 && paths.Any(p => ("/" + p + "/").Contains("/" + sig + "/", StringComparison.OrdinalIgnoreCase)))
                return PackMatchKind.SearchPath;
        return null;
    }

    // Drops |tokens|, trailing wildcards and slashes: "|all_source_engine_paths|hl2/hl2_misc.vpk" -> "hl2/hl2_misc.vpk".
    static string Normalize(string raw)
    {
        var s = raw.Replace('\\', '/');
        while (s.StartsWith('|') && s.IndexOf('|', 1) is var end and > 0) s = s[(end + 1)..];
        s = s.TrimEnd('*').Trim('/');
        return s == "." ? "" : s;
    }
}

/// <summary>A per-player value a pack tracks (INFRA stats/batteries, HL2 health/suit/ammo).</summary>
public sealed record PlayerStateDeclaration(string Name, string Type, string? Default = null, bool PersistsAcrossMaps = true, string? Description = null);

/// <summary>A gameplay item or prefab a pack provides (INFRA camera, HL2 HEV suit).</summary>
public sealed record PrefabDeclaration(string Name, StateScope Scope, string? Description = null);

/// <summary>A handler bound to a classname; <see cref="Overridden"/> is the registration it replaced (from a dependency or earlier in the pack).</summary>
public sealed record HandlerRegistration(string ClassName, EntityHandler Handler, IGamePack Pack, HandlerRegistration? Overridden);

/// <summary>Passed to <see cref="IGamePack.Register"/>; later registrations win.</summary>
public sealed class PackRegistrar
{
    readonly PackSet set;

    internal PackRegistrar(IGamePack pack, PackSet set)
    {
        Pack = pack;
        this.set = set;
    }

    public IGamePack Pack { get; }

    public PackRegistrar Handle(string className, EntityHandler handler)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(className);
        ArgumentNullException.ThrowIfNull(handler);
        set.AddHandler(new HandlerRegistration(className, handler, Pack, set.Find(className)));
        return this;
    }

    public PackRegistrar Handle(IEnumerable<string> classNames, EntityHandler handler)
    {
        foreach (var c in classNames) Handle(c, handler);
        return this;
    }

    /// <summary>Inputs every entity accepts (CBaseEntity: Kill, AddOutput, FireUser1, ...), so they aren't reported as undeclared.</summary>
    public PackRegistrar CommonInputs(params IoPort[] inputs)
    {
        set.AddCommonInputs(inputs);
        return this;
    }

    public PackRegistrar PlayerState(PlayerStateDeclaration state)
    {
        set.AddPlayerState(Pack, state);
        return this;
    }

    public PackRegistrar Prefab(PrefabDeclaration prefab)
    {
        set.AddPrefab(Pack, prefab);
        return this;
    }
}
