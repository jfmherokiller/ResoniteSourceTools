using System.Numerics;
using SourcePacks.Logic;

namespace SourceImport;

// What is said, in writing, for everyone who can hear it.
public sealed partial class MapLogic
{
    /// <summary>Starts the <see cref="Caption.Channel"/> of these, so that a host can leave them out.</summary>
    public const string SubtitleChannel = "subtitle";
    const float SubtitleSize = 0.04f, SubtitleLinger = 1; // cc_linger_time
    const int SubtitleWidth = 60, SubtitleRows = 9;
    /// <summary>Hints are written at 0.8 of the picture's height.</summary>
    const float HintTop = 0.79f, HintBottom = 0.86f, Lowest = 0.98f;

    readonly List<(double At, MapSubtitles.Line Line, double Until, int[] Hearers)> unsaid = [];
    readonly Dictionary<(int Player, int Number), (float Top, float Bottom, double Until, string Text)> written = [];
    readonly Dictionary<string, double> quiet = [];

    void Subtitle(string sound, float seconds, Vector3 from, float level, Input input)
    {
        if (!data.Texts.Subtitles.TryGetValue(sound, out var caption) || quiet.TryGetValue(sound, out var until) && world.Time < until) return;
        // CPASAttenuationFilter: who is further away than this isn't told.
        var reach = level <= 0 ? float.MaxValue : level <= 50 ? 500 : 2000 * (level - 50) / 20;
        int[] hearers = [.. input.Players.Where(p => Vector3.Distance(new(p[1], p[2], p[3]), from) < reach).Select(p => (int)p[0])];
        if (hearers.Length == 0) return;
        var lines = MapSubtitles.Lines(caption, out var pause);
        if (pause > 0) quiet[sound] = world.Time + pause;
        for (var i = 0; i < lines.Count; i++)
        {
            var l = lines[i];
            // A line goes when the next part of it comes.
            var end = l.Length is { } own ? l.After + own : i + 1 < lines.Count ? lines[i + 1].After : Math.Max(seconds, l.After + 1) + SubtitleLinger;
            unsaid.Add((world.Time + l.After, l, world.Time + end, hearers));
        }
    }

    void UpdateSubtitles(Output o)
    {
        foreach (var gone in written.Where(s => s.Value.Until <= world.Time).Select(s => s.Key).ToList()) written.Remove(gone);
        foreach (var now in unsaid.Where(u => u.At <= world.Time).ToList())
        {
            unsaid.Remove(now);
            var hold = (float)(now.Until - world.Time);
            if (hold <= 0) continue;
            var text = MapSubtitles.Wrap(now.Line.Text, SubtitleWidth);
            var high = (text.Count(c => c == '\n') + 1) * SubtitleSize * 1.2f;
            foreach (var player in now.Hearers)
            {
                if (written.Any(s => s.Key.Player == player && s.Value.Text == text)) continue; // one voice from several loudspeakers
                // The lowest place that is free, above whoever else is talking.
                var taken = written.Where(s => s.Key.Player == player).Select(s => (s.Value.Top, s.Value.Bottom)).Append((Top: HintTop, Bottom: HintBottom)).ToList();
                var bottom = Lowest;
                while (taken.Where(t => bottom - high < t.Bottom - 1e-4f && bottom > t.Top + 1e-4f).Select(t => (float?)t.Top).Min() is { } above) bottom = above;
                var number = Enumerable.Range(0, SubtitleRows).FirstOrDefault(n => !written.ContainsKey((player, n)), -1);
                if (number < 0 || bottom - high < 0) continue;
                written[(player, number)] = (bottom - high, bottom, now.Until + 0.3, text);
                o.Captions.Add(new(player, $"{SubtitleChannel} {number}", new(text, -1, bottom - high, now.Line.Color, now.Line.Color, 0, 0.1f, 0.3f, Math.Max(hold - 0.1f, 0.1f), 0, SubtitleSize)));
            }
        }
    }
}
