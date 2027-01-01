using SourceEntities;
using SourceFormats;
using SourceFormats.Audio;
using SourceFormats.Materials;
using SourceFormats.Models;
using SourceFs;
using SourceGltf;
using SourcePack.Base;
using SourcePacks.Logic;

namespace SourceImport;

/// <summary>The sounds a map's entities can make, converted to plain .wav files next to its .glb; saved with the logic data.</summary>
public sealed record MapSounds
{
    /// <param name="Name">What the game calls it, for the log.</param>
    /// <param name="Stored">File in the sound folder, named after its content: every map that uses a sound shares one copy.</param>
    public sealed record File(string Name, float Seconds, bool Loops, string Stored);
    /// <param name="Files">One is picked each time.</param>
    /// <param name="Script">False for a plain file: then the entity decides volume, pitch and level.</param>
    public sealed record Entry(int[] Files, float[] Volume, float[] Pitch, float[] Level, bool Script);
    /// <param name="Position">See <see cref="ScapeSound.Position"/>.</param>
    /// <param name="Every">Seconds between plays (low, high); null = loops.</param>
    public sealed record Scape(Entry Sound, int Position, float[]? Every);

    /// <summary>Folder of the .wav files, set when the data is opened.</summary>
    public string Folder { get; init; } = "";
    public File[] Files { get; init; } = [];
    /// <summary>Added to a name in <see cref="Entries"/>: how women say it.</summary>
    public const string Female = "@female";
    /// <summary>Lower-case name as entities use it → sound.</summary>
    public Dictionary<string, Entry> Entries { get; init; } = [];
    public Dictionary<string, Scape[]> Scapes { get; init; } = [];
    /// <summary>Names that lead nowhere, and files that couldn't be read.</summary>
    public string[] Missing { get; init; } = [];

    /// <summary>Adds the sounds to <paramref name="data"/> and writes them to <paramref name="folder"/>, which is only made when there are any.</summary>
    public static MapLogicData Add(MapLogicData data, MountedFileSystem fs, string map, string folder)
    {
        var scripts = SoundScripts.Load(fs, map);
        data = data with { Entities = [.. DoorSounds(data.Entities, fs)] };
        var world = new LogicWorld(data.Lump(), MapLogicData.PacksOf(data.Packs), new LogicOptions { Scene = n => MapScenes.Find(data.Scenes, n), Rules = n => MapResponses.Find(data.Responses, n), MapName = map }); // never started: only for behaviours
        var files = new List<File>();
        var known = new Dictionary<string, int>(StringComparer.Ordinal);
        var missing = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
        var scapes = new Dictionary<string, Scape[]>(StringComparer.Ordinal);

        int? Convert(string wave)
        {
            if (known.TryGetValue(wave, out var index)) return index < 0 ? null : index;
            try
            {
                if (Open(fs, wave) is { } bytes && SoundWave.Read(bytes) is var sound)
                {
                    // Resonite repeats whole files, so a loop starts at its loop point.
                    var from = sound.LoopStart ?? 0;
                    files.Add(new(wave, (float)(sound.Frames - from) / sound.Rate, sound.LoopStart is not null, Store(sound, from, folder)));
                    return known[wave] = files.Count - 1;
                }
                missing.Add($"sound/{wave}");
            }
            catch (InvalidDataException e) { missing.Add($"sound/{wave} ({e.Message})"); }
            known[wave] = -1;
            return null;
        }
        Entry? Of(IEnumerable<string> waves, SoundRange volume, SoundRange pitch, SoundRange level, bool script) =>
            waves.Select(Convert).OfType<int>().ToArray() is { Length: > 0 } found ? new(found, [volume.Low, volume.High], [pitch.Low, pitch.High], [level.Low, level.High], script) : null;

        foreach (var name in world.Entities.Select(e => e.Logic).OfType<ISoundLogic>().SelectMany(l => l.Sounds).OfType<string>()
            .Concat(data.Scenes.Values.SelectMany(s => s).Where(c => c.Type == "speak").Select(c => c.Param)) // also of scenes that scripts make
            .Concat(world.Entities.Any(e => e.Source?.Outputs.Any(c => Burning.Is(c.Input)) == true) ? [Burning.ThingSound, Burning.PersonSound] : [])
            .Concat(MapScripts.Sounds(data.Scripts.Values)).Concat(data.Lengths.SelectMany(l => l.Cues).Where(c => c.Kind == AnimationCue.Sound).Select(c => c.What)).Where(n => !SoundRequest.IsSilent(n)).Select(Key).Distinct())
        {
            Entry? entry;
            if (SoundScripts.IsFile(name)) entry = SoundScripts.WavePath(name) is { } wave ? Of([wave], 1, 100, SoundRequest.NormalLevel, false) : null;
            else if (scripts.Find(name) is { } s)
            {
                // "vo/npc/$gender01/pain04.wav": by the speaker's model (GenderExpandString).
                IEnumerable<string> As(string gender) => s.Waves.Select(w => w.Replace("$gender", gender, StringComparison.OrdinalIgnoreCase));
                entry = Of(As("male"), s.Volume, s.Pitch, s.Level, true);
                if (s.Waves.Any(w => w.Contains("$gender", StringComparison.OrdinalIgnoreCase)) && Of(As("female"), s.Volume, s.Pitch, s.Level, true) is { } hers) entries[name + Female] = hers;
            }
            else { missing.Add(name); continue; }
            if (entry is not null) entries[name] = entry;
        }
        foreach (var name in world.Entities.Select(e => e.Logic).OfType<SoundscapeLogic>().Select(s => s.Soundscape).OfType<string>().Select(Key).Distinct())
            if (scripts.Soundscape(name) is { } parts)
                scapes[name] = [.. parts.Select(p => Of(p.Waves, p.Volume, p.Pitch, p.Level, true) is { } e ? new Scape(e, p.Position, p.Every is { } t ? [t.Low, t.High] : null) : null).OfType<Scape>()];
            else missing.Add($"soundscape {name}");

        return data with { Sounds = new() { Files = [.. files], Entries = entries, Scapes = scapes, Missing = [.. missing] } };
    }

    static string Store(SoundWave sound, int from, string folder)
    {
        using var m = new MemoryStream();
        sound.Write(m, from);
        return Store(m.ToArray(), ".wav", folder);
    }

    /// <summary>Writes a file once, however many maps use it, and returns its name.</summary>
    internal static string Store(byte[] bytes, string extension, string folder)
    {
        var name = System.Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))[..32].ToLowerInvariant() + extension;
        var path = Path.Combine(folder, name);
        if (System.IO.File.Exists(path) && new FileInfo(path).Length == bytes.Length)
        {
            System.IO.File.SetLastWriteTimeUtc(path, DateTime.UtcNow); // in use again, so another window's clean-up leaves it
            return name;
        }
        Directory.CreateDirectory(folder);
        // Never half a file under its final name.
        var temp = Path.Combine(folder, $"{Guid.NewGuid():N}.tmp");
        try { System.IO.File.WriteAllBytes(temp, bytes); System.IO.File.Move(temp, path, overwrite: true); }
        finally { System.IO.File.Delete(temp); }
        return name;
    }

    public static string Key(string name) => name.Trim().Replace('\\', '/').ToLowerInvariant();

    /// <summary>The engine also finds an .mp3 where a script says .wav, and the other way round.</summary>
    internal static byte[]? Open(MountedFileSystem fs, string wave)
    {
        foreach (var path in new[] { wave, Path.ChangeExtension(wave, wave.EndsWith(".mp3", StringComparison.Ordinal) ? ".wav" : ".mp3") })
        {
            using var s = fs.Open($"sound/{path}");
            if (s is null) continue;
            using var m = new MemoryStream();
            s.CopyTo(m);
            return m.ToArray();
        }
        return null;
    }

    /// <summary>CBasePropDoor::CalcDoorSounds: doors take what the map leaves open from their model's "door_options", by skin and hardware.</summary>
    static IEnumerable<string[]> DoorSounds(string[][] entities, MountedFileSystem fs)
    {
        var models = new Dictionary<string, KvNode?>(StringComparer.Ordinal);
        foreach (var e in entities)
        {
            string? Get(string key) { for (var i = 0; i + 1 < e.Length; i += 2) if (e[i].Equals(key, StringComparison.OrdinalIgnoreCase)) return e[i + 1]; return null; }
            if (Get("classname") is not { } c || !c.Equals("prop_door_rotating", StringComparison.OrdinalIgnoreCase) || Get("model") is not { Length: > 0 } model) { yield return e; continue; }
            model = SourcePath.Normalize(model);
            if (!models.TryGetValue(model, out var options)) models[model] = options = Options(fs, model);
            if (options is null) { yield return e; continue; }
            var all = new List<string>();
            for (var i = 0; i + 1 < e.Length; i += 2) if (e[i + 1].Length > 0) all.AddRange([e[i], e[i + 1]]);
            void Fill(string key, string block, string name)
            {
                if (Get(key) is { Length: > 0 }) return; // even "0", which means no sound
                if ((options.Find(block)?.Find(name)?.Value is { Length: > 0 } v ? v : options.Find("defaults")?.Find(name)?.Value) is { Length: > 0 } sound) all.AddRange([key, sound]);
            }
            string skin = $"skin{Number(Get("skin"))}", hardware = $"hardware{Number(Get("hardware"))}";
            Fill("soundopenoverride", skin, "open");
            Fill("soundcloseoverride", skin, "close");
            Fill("soundmoveoverride", skin, "move");
            Fill("soundlockedoverride", hardware, "locked");
            Fill("soundunlockedoverride", hardware, "unlocked");
            yield return [.. all];
        }
        static int Number(string? s) => int.TryParse(s, out var n) ? n : 0;
    }

    static KvNode? Options(MountedFileSystem fs, string model)
    {
        try
        {
            using var s = fs.Open(model);
            if (s is null || StudioModel.Load(s).KeyValues is not { Length: > 0 } text) return null;
            var nodes = KeyValuesText.Parse(text);
            return nodes.Concat(nodes.SelectMany(n => n.Children)).FirstOrDefault(n => n.Key.Equals("door_options", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception e) when (e is InvalidDataException or ArgumentOutOfRangeException or IndexOutOfRangeException) { return null; } // the exporter reports broken models
    }
}
