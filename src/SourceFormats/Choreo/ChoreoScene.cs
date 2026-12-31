using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using SourceFs;

namespace SourceFormats.Choreo;

/// <summary>One thing an actor does. Times in seconds from the scene's start; <see cref="End"/> below 0 = it has none.</summary>
/// <param name="Resume">The scene waits at the end of this event until it's really done.</param>
/// <param name="Loops">For "loop": times to go back to the second in <paramref name="Param"/>; -1 = for ever.</param>
/// <param name="Distance">For "moveto": how far from the target they stop.</param>
public sealed record ChoreoEvent(string Actor, string Type, float Start, float End, string Param, string Param2, bool Resume = false, int Loops = 0, float Distance = 0)
{
    /// <summary>How much of it shows: (seconds from its start, 0-1), ...; empty = all of it.</summary>
    public float[] Ramp { get; init; } = [];
    /// <summary>Gestures: at this share of the event, that share of the animation: (event, animation), ...; empty = the same.</summary>
    public float[] Marks { get; init; } = [];
    /// <summary>Where the animation is (0-1) at a share of the event.</summary>
    public float Cycle(float share)
    {
        var (x, y) = (0f, 0f);
        for (var i = 0; i <= Marks.Length; i += 2)
        {
            var (toX, toY) = i < Marks.Length ? (Marks[i], Marks[i + 1]) : (1, 1);
            if (share <= toX) return toX - x < 1e-6f ? toY : y + (toY - y) * Math.Clamp((share - x) / (toX - x), 0, 1);
            (x, y) = (toX, toY);
        }
        return 1;
    }

    /// <summary>"flexanimation": the sliders of a face it moves.</summary>
    public ChoreoTrack[] Tracks { get; init; } = [];
}

/// <summary>
/// A choreographed scene: text .vcd files, or the compiled ones games pack into scenes/scenes.image. Layouts from SDK 2013 choreoscene.cpp, choreoevent.cpp and
/// SceneImageFile.h. Switched-off events are left out; so are face curves and the other tags, which nothing uses yet.
/// </summary>
public sealed class ChoreoScene
{
    static readonly string[] Types =
        ["unspecified", "section", "expression", "lookat", "moveto", "speak", "gesture", "sequence", "face", "firetrigger", "flexanimation", "subscene", "loop", "interrupt", "stoppoint", "permitresponses", "generic"];

    public required IReadOnlyList<ChoreoEvent> Events { get; init; }

    // ---- text ----

    public static ChoreoScene Parse(string text)
    {
        var tokens = Tokens(text);
        var at = 0;
        var events = new List<ChoreoEvent>();
        string Next() => at < tokens.Count ? tokens[at++].Text : throw new InvalidDataException("scene ends in the middle");
        bool Is(string word) => at < tokens.Count && !tokens[at].Quoted && tokens[at].Text.Equals(word, StringComparison.OrdinalIgnoreCase);
        void SkipBlock() { var depth = 1; while (depth > 0) { var q = tokens.ElementAtOrDefault(at).Quoted; var t = Next(); if (!q) depth += t == "{" ? 1 : t == "}" ? -1 : 0; } }
        // Everything in a { } belongs to the word before it; a switched-off actor or channel takes its events along.
        bool Off(int from, Action<string> other)
        {
            if (Next() != "{") throw new InvalidDataException("scene: expected {");
            var off = false;
            while (!Is("}"))
            {
                var quoted = at < tokens.Count && tokens[at].Quoted;
                var word = Next().ToLowerInvariant();
                if (!quoted && word == "{") SkipBlock();
                else if (word == "active") off = Next() == "0";
                else other(word);
            }
            at++;
            if (off) events.RemoveRange(from, events.Count - from);
            return off;
        }
        void Event(string actor)
        {
            string type = Next().ToLowerInvariant(), param = "", param2 = "";
            Next(); // its label
            float start = 0, end = -1;
            var resume = false;
            var loops = 0;
            float distance = 0;
            List<float> ramp = [], played = [], original = [];
            List<ChoreoTrack> tracks = [];
            // Lines of a { }: the first two numbers of each, after a name if it has one.
            List<(float, float)> Lines()
            {
                var lines = new List<(float, float)>();
                if (!Is("{")) return lines;
                at++;
                while (!Is("}"))
                {
                    var line = new List<float>();
                    do { if (float.TryParse(Next(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && float.IsFinite(v)) line.Add(v); } while (at < tokens.Count && !tokens[at].FirstOnLine && !Is("}"));
                    if (line.Count > 0) lines.Add((line[0], line.ElementAtOrDefault(1)));
                }
                at++;
                return lines;
            }
            // CChoreoScene::ParseFlexAnimations: "name" [disabled] [combo] [range low high] { time value [curve] ... } and the balance in a second { } for "combo".
            void Tracks()
            {
                var real = false;
                while (!Is("{")) real |= Next().Equals("samples_use_time", StringComparison.OrdinalIgnoreCase);
                at++;
                while (!Is("}"))
                {
                    var name = Next();
                    bool off = false, combo = false;
                    float low = 0, high = 1;
                    while (!Is("{"))
                        switch (Next().ToLowerInvariant())
                        {
                            case "disabled": off = true; break;
                            case "combo": combo = true; break;
                            case "range": low = Number(Next()); high = Number(Next()); break;
                        }
                    var sides = new ChoreoSample[combo ? 2 : 1][];
                    for (var side = 0; side < sides.Length; side++)
                    {
                        if (Next() != "{") throw new InvalidDataException("scene: expected {");
                        var samples = new List<ChoreoSample>();
                        while (!Is("}"))
                        {
                            float t = Number(Next()), v = Number(Next());
                            var curve = at < tokens.Count && !tokens[at].FirstOnLine && !Is("}") ? ChoreoTrack.Curve(Next()) : 0;
                            samples.Add(new(real || end < start ? t : t * (end - start), v, curve));
                        }
                        at++;
                        sides[side] = [.. samples.OrderBy(s => s.Time)];
                    }
                    if (!off) tracks.Add(new(name, low, high, sides[0], combo ? sides[1] : null));
                }
                at++;
            }
            var from = events.Count;
            if (Off(from, word =>
            {
                switch (word)
                {
                    case "time":
                        start = Number(Next());
                        end = at < tokens.Count && !tokens[at].FirstOnLine ? Number(Next()) : 1;
                        break;
                    case "param": param = Next(); break;
                    case "param2": param2 = Next(); break;
                    case "loopcount": loops = (int)Number(Next()); break;
                    case "resumecondition": resume = true; break;
                    case "event_ramp": foreach (var (t, v) in Lines()) ramp.AddRange([t, v]); break;
                    case "absolutetags":
                        var into = Next().Equals("playback_time", StringComparison.OrdinalIgnoreCase) ? played : original;
                        into.AddRange(Lines().Select(l => l.Item1));
                        break;
                    case "flexanimations": Tracks(); break;
                    case "distancetotarget": distance = Number(Next()); break;
                }
            })) return;
            events.Add(new(actor, type, start, end, param, param2, resume, loops, distance) { Ramp = [.. ramp], Marks = Pairs(played, original), Tracks = [.. tracks] });
        }
        while (at < tokens.Count)
            switch (Next().ToLowerInvariant())
            {
                case "event": Event(""); break;
                case "{": SkipBlock(); break;
                case "actor":
                    var actor = Next();
                    Off(events.Count, word =>
                    {
                        if (word != "channel") return;
                        Next();
                        Off(events.Count, w => { if (w == "event") Event(actor); });
                    });
                    break;
            }
        return new() { Events = events };
    }

    /// <summary>GetOriginalPercentageFromPlaybackPercentage: marks only count when both sets have as many.</summary>
    static float[] Pairs(List<float> played, List<float> original) => played.Count != original.Count ? [] : [.. played.Zip(original).SelectMany(p => new[] { p.First, p.Second })];

    static float Number(string s) => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && float.IsFinite(v) ? v : 0;

    static List<(string Text, bool Quoted, bool FirstOnLine)> Tokens(string s)
    {
        var found = new List<(string, bool, bool)>();
        var first = true;
        for (var i = 0; i < s.Length;)
        {
            var c = s[i];
            if (c == '\n') { first = true; i++; continue; }
            if (char.IsWhiteSpace(c) || c == '\uFEFF') { i++; continue; }
            if (c == '/' && i + 1 < s.Length && s[i + 1] == '/') { while (i < s.Length && s[i] != '\n') i++; continue; }
            var from = i;
            if (c == '"')
            {
                i = s.IndexOf('"', i + 1);
                if (i < 0) i = s.Length;
                found.Add((s[(from + 1)..i], true, first));
                i++;
            }
            else
            {
                if (c is '{' or '}') i++;
                else while (i < s.Length && !char.IsWhiteSpace(s[i]) && s[i] is not ('{' or '}' or '"')) i++;
                found.Add((s[from..i], false, first));
            }
            first = false;
        }
        return found;
    }

    // ---- compiled ----

    /// <summary>One scene out of a scenes.image; null when it isn't in there.</summary>
    public static ChoreoScene? FromImage(byte[] image, string name)
    {
        var d = new Reader(image);
        if (d.I32() != 0x46495356 || d.I32() != 2) throw new InvalidDataException("scenes.image: not a version 2 scene image"); // "VSIF"
        int scenes = d.I32(), strings = d.I32(), entries = d.I32();
        var crc = Crc32(Encoding.ASCII.GetBytes(name.Replace('/', '\\').ToLowerInvariant()));
        for (var i = 0; i < scenes; i++)
        {
            d.At = entries + i * 16;
            if ((uint)d.I32() != crc) continue;
            int offset = d.I32(), length = d.I32();
            string String(short n)
            {
                if (n < 0 || n >= strings) throw new InvalidDataException($"scenes.image: string {n} of {strings}");
                var at = BinaryPrimitives.ReadInt32LittleEndian(d.Span(20 + n * 4, 4));
                if (at < 0 || at >= image.Length) throw new InvalidDataException("scenes.image: string outside the file");
                var end = Array.IndexOf(image, (byte)0, at);
                return Encoding.UTF8.GetString(image, at, (end < 0 ? image.Length : end) - at);
            }
            var data = d.Span(offset, length);
            // Packed the way BSP lumps are.
            return Decode(length > 8 && data[..4].SequenceEqual("LZMA"u8) ? BspLumps.Decompress(data, BinaryPrimitives.ReadInt32LittleEndian(data[4..]), name) : data.ToArray(), String);
        }
        return null;
    }

    static ChoreoScene Decode(byte[] data, Func<short, string> text)
    {
        var d = new Reader(data);
        if (d.I32() != 0x64637662 || d.U8() != 4) throw new InvalidDataException("compiled scene: not version 4"); // "bvcd"
        d.I32(); // CRC of the text
        var events = new List<ChoreoEvent>();
        string S() => text(d.I16());
        float[] Ramp() { var r = new float[d.U8() * 2]; for (var i = 0; i < r.Length; i += 2) (r[i], r[i + 1]) = (d.F32(), d.U8() / 255f); return r; }
        void Event(string actor)
        {
            var type = d.U8();
            if (type >= Types.Length) throw new InvalidDataException($"compiled scene: event type {type}");
            S();
            float start = d.F32(), end = d.F32();
            string param = S(), param2 = S();
            S();
            var ramp = Ramp();
            int flags = d.U8(), loops = 0;
            var distance = d.F32();
            for (int n = d.U8(); n > 0; n--) { S(); d.U8(); } // relative tags
            for (int n = d.U8(); n > 0; n--) { S(); d.U8(); } // timing tags
            var marks = new List<float>[] { [], [] };
            for (var kind = 0; kind < 2; kind++) for (int n = d.U8(); n > 0; n--) { S(); marks[kind].Add((ushort)d.I16() / 4096f); } // absolute tags
            if (Types[type] == "gesture") d.F32();
            if (d.U8() == 1) { S(); S(); }
            var tracks = new List<ChoreoTrack>();
            for (int left = d.U8(); left > 0; left--)
            {
                var name = S();
                var how = d.U8();
                float low = d.F32(), high = d.F32();
                var sides = new ChoreoSample[(how & 2) != 0 ? 2 : 1][];
                for (var side = 0; side < sides.Length; side++)
                {
                    sides[side] = new ChoreoSample[(ushort)d.I16()];
                    for (var n = 0; n < sides[side].Length; n++) sides[side][n] = new(d.F32(), d.U8() / 255f, (ushort)d.I16());
                }
                if ((how & 1) != 0) tracks.Add(new(name, low, high, sides[0], sides.Length > 1 ? sides[1] : null));
            }
            if (Types[type] == "loop") loops = (sbyte)d.U8();
            if (Types[type] == "speak") { d.U8(); S(); d.U8(); }
            if ((flags & 8) != 0) events.Add(new(actor, Types[type], start, end, param, param2, (flags & 1) != 0, loops, distance) { Ramp = ramp, Marks = Pairs(marks[0], marks[1]), Tracks = [.. tracks] });
        }
        for (int n = d.U8(); n > 0; n--) Event("");
        for (int actors = d.U8(); actors > 0; actors--)
        {
            var actor = S();
            var mine = events.Count;
            for (int channels = d.U8(); channels > 0; channels--)
            {
                S();
                var first = events.Count;
                for (int n = d.U8(); n > 0; n--) Event(actor);
                if (d.U8() != 1) events.RemoveRange(first, events.Count - first);
            }
            if (d.U8() != 1) events.RemoveRange(mine, events.Count - mine);
        }
        return new() { Events = events };
    }

    sealed class Reader(byte[] data)
    {
        public int At;
        public ReadOnlySpan<byte> Span(int at, int n) => at >= 0 && n >= 0 && at <= data.Length - n ? data.AsSpan(at, n) : throw new InvalidDataException("scene data ends early");
        ReadOnlySpan<byte> Take(int n) { var s = Span(At, n); At += n; return s; }
        public byte U8() => Take(1)[0];
        public short I16() => BinaryPrimitives.ReadInt16LittleEndian(Take(2));
        public int I32() => BinaryPrimitives.ReadInt32LittleEndian(Take(4));
        public float F32() => BinaryPrimitives.ReadSingleLittleEndian(Take(4));
    }

    /// <summary>checksum_crc.cpp: the usual CRC-32.</summary>
    internal static uint Crc32(ReadOnlySpan<byte> data)
    {
        var crc = ~0u;
        foreach (var b in data)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++) crc = (crc & 1) != 0 ? crc >> 1 ^ 0xEDB88320 : crc >> 1;
        }
        return ~crc;
    }
}

/// <summary>Finds scenes by the name entities use ("scenes/x.vcd"), loose or compiled. Keeps the compiled files in memory, since every scene is in the same one.</summary>
public sealed class SceneFiles(MountedFileSystem fs)
{
    byte[][]? images;

    /// <summary>Null = there is no such scene.</summary>
    public ChoreoScene? Load(string name)
    {
        var path = SourcePath.Normalize(name);
        if (Bytes(fs.Open(path)) is { } text) return ChoreoScene.Parse(Encoding.UTF8.GetString(text));
        images ??= [.. fs.Mounts.Select(m => Bytes(m.Provider.Open("scenes/scenes.image"))).OfType<byte[]>()];
        foreach (var image in images) if (ChoreoScene.FromImage(image, path) is { } found) return found;
        return null;
    }

    static byte[]? Bytes(Stream? s)
    {
        if (s is null) return null;
        using (s)
        {
            using var m = new MemoryStream();
            s.CopyTo(m);
            return m.ToArray();
        }
    }
}
