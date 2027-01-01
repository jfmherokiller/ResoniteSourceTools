using System.Text.Json;

namespace SourceImporter.Mod;

/// <summary>SourceImport.MapLogic.NextMap. A file of its own, so the tests can send the real thing through it.</summary>
sealed record NextMap(string Map, string Landmark, float[]? Mark, int Player, float[]? Offset, string? Vehicle, float[]? Seat, Dictionary<string, float[]>? Carried)
{
    /// <summary>Whatever else the logic says goes on to the next map as it is: people who come along were forgotten here once.</summary>
    [System.Text.Json.Serialization.JsonExtensionData] public Dictionary<string, JsonElement>? More { get; set; }
}
