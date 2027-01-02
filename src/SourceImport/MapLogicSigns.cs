using SourcePack.Base;

namespace SourceImport;

// Texts that stand in the map.
public sealed partial class MapLogic
{
    /// <summary>A text on an entity's own slot, which faces its X axis and starts there: <paramref name="Across"/> units to its Y and as many up.</summary>
    /// <param name="Text">Null = nothing there any more.</param>
    /// <param name="Tall">Units a line is high.</param>
    /// <param name="Alignment">0 to 8, row by row from the top left.</param>
    /// <param name="Color">sRGB and opacity.</param>
    public sealed record Sign(int E, string? Text, float Across, float Tall, int Alignment, float[] Color);

    readonly Dictionary<Tracked, Sign> signs = [];

    void UpdateSigns(Output o)
    {
        foreach (var (t, was) in signs.ToList())
        {
            var logic = (WorldTextLogic)t.Sim.Logic!;
            var words = (logic.Message.StartsWith('#') ? world.Options.Words?.Invoke(logic.Message) : null) ?? logic.Message;
            var c = logic.Color;
            var now = t.Sim.Removed || !logic.On || string.IsNullOrWhiteSpace(words) || logic.Across <= 0 ? new Sign(t.Sim.Source!.Index, null, 0, 0, 0, [])
                : new(t.Sim.Source!.Index, words.Replace("\\n", "\n"), logic.Across, logic.Across * data.Texts.Tall(logic.Font) / Math.Max(1, logic.Resolution), logic.Alignment, [c.X, c.Y, c.Z, logic.Alpha]);
            if (now with { Color = was.Color } == was && now.Color.SequenceEqual(was.Color)) continue;
            signs[t] = now;
            o.Signs.Add(now);
            if (now.Text is { } text) o.Log.Add($"{t.Sim.Source} reads: {(text.Length > 80 ? text[..80] + "..." : text).Replace('\n', ' ')}");
        }
    }
}
