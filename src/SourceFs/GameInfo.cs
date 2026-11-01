using ValveKeyValue;

namespace SourceFs;

/// <summary>A gameinfo.txt FileSystem/SearchPaths entry. Keys like "game+mod" split into path IDs.</summary>
public sealed record SearchPathEntry(IReadOnlyList<string> PathIds, string RawValue);

public sealed class GameInfo
{
    public required string GameInfoDirectory { get; init; }
    public string? Game { get; init; }
    public int? SteamAppId { get; init; }
    public int? ToolsAppId { get; init; }
    public IReadOnlyList<SearchPathEntry> SearchPaths { get; init; } = [];

    public static GameInfo Load(string gameInfoPath)
    {
        using var stream = File.OpenRead(gameInfoPath);
        var root = (KVObject)KVSerializer.Create(KVSerializationFormat.KeyValues1Text).Deserialize(stream);
        var fs = Child(root, "FileSystem");
        var paths = new List<SearchPathEntry>();
        if (fs is not null && Child(fs, "SearchPaths") is { } sp)
            foreach (var (key, value) in sp.Children)
                paths.Add(new(key!.ToLowerInvariant().Split('+', StringSplitOptions.RemoveEmptyEntries), value.ToString() ?? ""));

        return new GameInfo
        {
            GameInfoDirectory = Path.GetDirectoryName(Path.GetFullPath(gameInfoPath))!,
            Game = Child(root, "game")?.ToString(),
            SteamAppId = ParseInt(fs is null ? null : Child(fs, "SteamAppId")),
            ToolsAppId = ParseInt(fs is null ? null : Child(fs, "ToolsAppId")),
            SearchPaths = paths,
        };
    }

    // Keys are case-insensitive in the engine ("Game" vs "game").
    static KVObject? Child(KVObject o, string key) =>
        o.Children.FirstOrDefault(c => string.Equals(c.Key, key, StringComparison.OrdinalIgnoreCase)).Value;

    static int? ParseInt(KVObject? o) => int.TryParse(o?.ToString(), out var v) ? v : null;
}
