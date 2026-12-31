using System.Globalization;
using SourceFormats.Materials;
using SourceFs;

namespace SourceFormats.Audio;

/// <summary>A value picked anew each time, "low,high" in scripts.</summary>
public readonly record struct SoundRange(float Low, float High)
{
    public static implicit operator SoundRange(float v) => new(v, v);
}

/// <summary>A named sound: one of <paramref name="Waves"/> (paths under sound/) at random. Pitch 100 = as recorded; Level in dB, 0 = the same everywhere.</summary>
public sealed record SoundScript(string Name, IReadOnlyList<string> Waves, SoundRange Volume, SoundRange Pitch, SoundRange Level);

/// <summary>One sound of a soundscape, with nested soundscapes already unrolled.</summary>
/// <param name="Position">Index of the env_soundscape's "positionN" entity, or <see cref="Ambient"/> / <see cref="Random"/>.</param>
/// <param name="Every">Seconds between plays; null = it loops.</param>
public sealed record ScapeSound(IReadOnlyList<string> Waves, SoundRange Volume, SoundRange Pitch, SoundRange Level, int Position, SoundRange? Every)
{
    /// <summary>All around the listener / somewhere next to them.</summary>
    public const int Ambient = -1, Random = -2;
}

/// <summary>
/// scripts/game_sounds_manifest.txt and scripts/soundscapes_manifest.txt with everything they list, plus the map's own maps/&lt;map&gt;_level_sounds.txt and
/// scripts/soundscapes_&lt;map&gt;.txt. Keys and constants per SDK 2013 (SoundParametersInternal, c_soundscape.cpp, soundflags.h).
/// </summary>
public sealed class SoundScripts
{
    const float NormalLevel = 75;
    const int MaxDepth = 8; // MAX_SOUNDSCAPE_RECURSION

    readonly Dictionary<string, KvNode> sounds = new(StringComparer.OrdinalIgnoreCase), scapes = new(StringComparer.OrdinalIgnoreCase);
    readonly List<string> warnings = [];

    public IReadOnlyCollection<string> Sounds => sounds.Keys;
    public IReadOnlyCollection<string> Soundscapes => scapes.Keys;
    public IReadOnlyList<string> Warnings => warnings;

    public static SoundScripts Load(MountedFileSystem files, string? map = null)
    {
        var s = new SoundScripts();
        // The first definition of a name wins, and a map's own come before the game's.
        if (map is not null) s.Add(s.sounds, files, $"maps/{map}_level_sounds.txt", false);
        foreach (var f in s.Manifest(files, "scripts/game_sounds_manifest.txt")) s.Add(s.sounds, files, f, true);
        foreach (var f in s.Manifest(files, "scripts/soundscapes_manifest.txt")) s.Add(s.scapes, files, f, true);
        if (map is not null) s.Add(s.scapes, files, $"scripts/soundscapes_{map}.txt", false);
        return s;
    }

    static List<KvNode>? Read(MountedFileSystem files, string path)
    {
        using var stream = files.Open(SourcePath.Normalize(path));
        if (stream is null) return null;
        using var reader = new StreamReader(stream);
        return KeyValuesText.Parse(reader.ReadToEnd());
    }

    IEnumerable<string> Manifest(MountedFileSystem files, string path)
    {
        if (Read(files, path) is { } nodes) return nodes.SelectMany(n => n.Children).Where(n => n.Key.EndsWith("file", StringComparison.OrdinalIgnoreCase) && n.Value is { Length: > 0 }).Select(n => n.Value!);
        warnings.Add($"{path}: not found");
        return [];
    }

    void Add(Dictionary<string, KvNode> to, MountedFileSystem files, string path, bool expected)
    {
        if (Read(files, path) is not { } nodes) { if (expected) warnings.Add($"{path}: not found"); return; }
        foreach (var n in nodes) if (n.Children.Count > 0) to.TryAdd(n.Key, n);
    }

    public SoundScript? Find(string name)
    {
        if (!sounds.TryGetValue(name, out var n)) return null;
        var waves = new List<string>();
        SoundRange volume = 1, pitch = 100, level = NormalLevel;
        foreach (var k in n.Children)
            switch (k.Key.ToLowerInvariant())
            {
                case "wave": Wave(waves, k.Value); break;
                case "rndwave": foreach (var w in k.Children) Wave(waves, w.Value); break;
                case "volume": volume = Range(k.Value, volume); break;
                case "pitch": pitch = Range(k.Value, pitch); break;
                case "soundlevel": level = Range(k.Value, level); break;
                case "attenuation": level = Attenuation(k.Value, level); break;
            }
        return new(name, waves, volume, pitch, level);
    }

    /// <summary>The soundscape's sounds, or null when no such soundscape exists.</summary>
    public IReadOnlyList<ScapeSound>? Soundscape(string name)
    {
        if (!scapes.ContainsKey(name)) return null;
        var found = new List<ScapeSound>();
        Unroll(name, found, 1, 0, -1, -1, 0);
        return found;
    }

    /// <param name="all">Position every positioned sound of this part comes from, or -1.</param>
    /// <param name="ambient">Position its ambient sounds come from, or -1.</param>
    void Unroll(string name, List<ScapeSound> found, float master, int first, int all, int ambient, int depth)
    {
        if (depth > MaxDepth || !scapes.TryGetValue(name, out var scape)) return;
        foreach (var part in scape.Children)
        {
            var kind = part.Key.ToLowerInvariant();
            if (kind == "playsoundscape")
            {
                float volume = 1;
                int start = first, allOf = all, ambientOf = ambient;
                string? of = null;
                foreach (var k in part.Children)
                    switch (k.Key.ToLowerInvariant())
                    {
                        case "name": of = k.Value; break;
                        case "volume": volume = Range(k.Value, 1) is var v ? (v.Low + v.High) / 2 : 1; break;
                        case "position": start = first + Int(k.Value); break;
                        case "positionoverride" when all < 0: allOf = ambientOf = first + Int(k.Value); break;
                        case "ambientpositionoverride" when ambient < 0: ambientOf = first + Int(k.Value); break;
                    }
                if (of is not null) Unroll(of, found, master * volume, start, allOf, ambientOf, depth + 1);
            }
            if (kind is not ("playlooping" or "playrandom")) continue;
            var random = kind == "playrandom";
            var waves = new List<string>();
            SoundRange loud = random ? 1 : 0, pitch = 100, level = NormalLevel, every = 10;
            int position = -1;
            var anywhere = false;
            foreach (var k in part.Children)
                switch (k.Key.ToLowerInvariant())
                {
                    case "volume": loud = Range(k.Value, loud); break;
                    case "pitch": pitch = Range(k.Value, pitch); break;
                    case "soundlevel": level = Range(k.Value, level); break;
                    case "attenuation": level = Attenuation(k.Value, level); break;
                    case "time": every = Range(k.Value, every); break;
                    case "wave" when !random: Wave(waves, k.Value); break;
                    case "rndwave" when random: foreach (var w in k.Children) Wave(waves, w.Value); break;
                    case "position" when random && string.Equals(k.Value, "random", StringComparison.OrdinalIgnoreCase): anywhere = true; break;
                    case "position": position = first + Int(k.Value); break;
                }
            if (waves.Count == 0 || loud.High <= 0) continue;
            if (position < 0) { position = ambient; if (position < 0 && anywhere) position = ScapeSound.Random; }
            else if (all >= 0) position = all;
            if (anywhere && all >= 0) position = all;
            found.Add(new(waves, new(loud.Low * master, loud.High * master), pitch, level, position, random ? every : null));
        }
    }

    /// <summary>Drops the characters that tell the mixer how to play a file (soundchars.h) and "common/null.wav", which is silence.</summary>
    public static string? WavePath(string? wave)
    {
        var path = SourcePath.Normalize((wave ?? "").TrimStart('*', '?', '!', '#', '>', '<', '^', '@', ')', '}', '$', '~', '`', '+', '(', '%', '&', ' '));
        return path.Length == 0 || path.EndsWith("common/null.wav", StringComparison.Ordinal) ? null : path;
    }

    /// <summary>Whether an entity names a file rather than a script entry.</summary>
    public static bool IsFile(string name) => name.EndsWith(".wav", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase);

    static void Wave(List<string> to, string? wave) { if (WavePath(wave) is { } w) to.Add(w); }

    static int Int(string? s) => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? (int)v : 0;

    static SoundRange Range(string? text, SoundRange fallback)
    {
        var parts = (text ?? "").Split(',', StringSplitOptions.TrimEntries);
        if (Number(parts[0]) is not { } a) return fallback;
        return parts.Length > 1 && Number(parts[1]) is { } b ? new SoundRange(Math.Min(a, b), Math.Max(a, b)) : a;
    }

    static float? Number(string s) => s.ToUpperInvariant() switch
    {
        "VOL_NORM" => 1, "PITCH_NORM" => 100, "PITCH_LOW" => 95, "PITCH_HIGH" => 120,
        "SNDLVL_NONE" => 0, "SNDLVL_IDLE" => 60, "SNDLVL_STATIC" => 66, "SNDLVL_NORM" => NormalLevel, "SNDLVL_TALKING" => 80, "SNDLVL_GUNFIRE" => 140,
        "ATTN_NONE" => 0, "ATTN_NORM" => 0.8f, "ATTN_IDLE" => 2, "ATTN_STATIC" => 1.25f, "ATTN_RICOCHET" => 1.5f, "ATTN_GUNFIRE" => 0.27f,
        ['S', 'N', 'D', 'L', 'V', 'L', '_', .. var level, 'D', 'B'] when int.TryParse(level, out var v) => v,
        var other => float.TryParse(other, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && float.IsFinite(v) ? v : null,
    };

    /// <summary>ATTN_TO_SNDLVL.</summary>
    static SoundRange Attenuation(string? text, SoundRange fallback)
    {
        static float Level(float a) => a > 0 ? (int)(50 + 20 / a) : 0;
        return Range(text, new(-1, -1)) is { Low: >= 0 } a ? new SoundRange(Level(a.High), Level(a.Low)) : fallback;
    }
}
