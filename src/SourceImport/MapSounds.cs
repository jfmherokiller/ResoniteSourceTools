using System.Runtime.InteropServices;
using SourceEntities;
using SourceFormats;
using SourceFormats.Audio;
using SourceFormats.Materials;
using SourceFormats.Models;
using SourceFs;
using SourcePack.Base;
using SourcePacks.Logic;

namespace SourceImport;

/// <summary>The sounds a map's entities can make, converted to plain .wav files next to its .glb; saved with the logic data.</summary>
public sealed record MapSounds
{
    /// <param name="Name">File in the map's sound folder.</param>
    public sealed record File(string Name, float Seconds, bool Loops);
    /// <param name="Files">One is picked each time.</param>
    /// <param name="Script">False for a plain file: then the entity decides volume, pitch and level.</param>
    public sealed record Entry(int[] Files, float[] Volume, float[] Pitch, float[] Level, bool Script);
    /// <param name="Position">See <see cref="ScapeSound.Position"/>.</param>
    /// <param name="Every">Seconds between plays (low, high); null = loops.</param>
    public sealed record Scape(Entry Sound, int Position, float[]? Every);

    /// <summary>Folder of the .wav files, set when the data is opened.</summary>
    public string Folder { get; init; } = "";
    public File[] Files { get; init; } = [];
    /// <summary>Lower-case name as entities use it → sound.</summary>
    public Dictionary<string, Entry> Entries { get; init; } = [];
    public Dictionary<string, Scape[]> Scapes { get; init; } = [];
    /// <summary>The world's BSP nodes (normal, distance, front, back; -1 = open, -2 = solid): soundscapes only reach players they can see.</summary>
    public byte[] Nodes { get; init; } = [];

    /// <summary>Names that lead nowhere, and files that couldn't be read.</summary>
    public string[] Missing { get; init; } = [];

    [StructLayout(LayoutKind.Sequential)]
    readonly record struct Node(float X, float Y, float Z, float Distance, int Front, int Back);

    /// <summary>Adds the sounds to <paramref name="data"/> and writes them to <paramref name="folder"/>, which is only made when there are any.</summary>
    public static MapLogicData Add(MapLogicData data, MountedFileSystem fs, BspFile bsp, string map, string folder)
    {
        var scripts = SoundScripts.Load(fs, map);
        data = data with { Entities = [.. DoorSounds(data.Entities, fs)] };
        var world = new LogicWorld(data.Lump(), MapLogicData.PacksOf(data.Packs), new LogicOptions()); // never started: only for behaviours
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
                    Directory.CreateDirectory(folder);
                    var name = $"{files.Count:000}-{string.Concat(Path.GetFileNameWithoutExtension(wave).Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_'))}.wav";
                    using (var s = System.IO.File.Create(Path.Combine(folder, name))) sound.Write(s, from);
                    files.Add(new(name, (float)(sound.Frames - from) / sound.Rate, sound.LoopStart is not null));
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

        foreach (var name in world.Entities.Select(e => e.Logic).OfType<ISoundLogic>().SelectMany(l => l.Sounds).OfType<string>().Where(n => !SoundRequest.IsSilent(n)).Select(Key).Distinct())
        {
            Entry? entry;
            if (SoundScripts.IsFile(name)) entry = SoundScripts.WavePath(name) is { } wave ? Of([wave], 1, 100, SoundRequest.NormalLevel, false) : null;
            else if (scripts.Find(name) is { } s) entry = Of(s.Waves, s.Volume, s.Pitch, s.Level, true);
            else { missing.Add(name); continue; }
            if (entry is not null) entries[name] = entry;
        }
        foreach (var name in world.Entities.Select(e => e.Logic).OfType<SoundscapeLogic>().Select(s => s.Soundscape).OfType<string>().Select(Key).Distinct())
            if (scripts.Soundscape(name) is { } parts)
                scapes[name] = [.. parts.Select(p => Of(p.Waves, p.Volume, p.Pitch, p.Level, true) is { } e ? new Scape(e, p.Position, p.Every is { } t ? [t.Low, t.High] : null) : null).OfType<Scape>()];
            else missing.Add($"soundscape {name}");

        var nodes = Array.Empty<byte>();
        if (scapes.Count > 0)
            try
            {
                var tree = BspTree.Read(bsp, BspGeometry.Read(bsp));
                int Child(int n) => n >= 0 ? n : -(n + 1) < tree.Leaves.Length && tree.Leaves[-(n + 1)].IsSolid ? -2 : -1;
                nodes = MemoryMarshal.AsBytes<Node>(tree.Nodes.Select(n => (uint)n.PlaneNum < (uint)tree.Planes.Length && tree.Planes[n.PlaneNum] is var p
                    ? new Node(p.Normal.X, p.Normal.Y, p.Normal.Z, p.Distance, Child(n.Front), Child(n.Back)) : new Node(1, 0, 0, 0, -1, -1)).ToArray()).ToArray();
            }
            catch (InvalidDataException) { } // then walls don't stop them
        return data with { Sounds = new() { Files = [.. files], Entries = entries, Scapes = scapes, Nodes = nodes, Missing = [.. missing] } };
    }

    public static string Key(string name) => name.Trim().Replace('\\', '/').ToLowerInvariant();

    /// <summary>The engine also finds an .mp3 where a script says .wav, and the other way round.</summary>
    static byte[]? Open(MountedFileSystem fs, string wave)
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

    /// <summary>The saved nodes as a tree that can only tell whether something solid is in the way; null = not known.</summary>
    internal BspTree? Walls()
    {
        if (Nodes.Length == 0) return null;
        var nodes = MemoryMarshal.Cast<byte, Node>(Nodes).ToArray();
        BspLeaf Leaf(int contents) => new(contents, 0, 0, default, default, 0, 0);
        return new()
        {
            Planes = [.. nodes.Select(n => new BspPlane(new(n.X, n.Y, n.Z), n.Distance, 0))], Nodes = [.. nodes.Select((n, i) => new BspNode(i, n.Front, n.Back))],
            Leaves = [Leaf(0), Leaf(BspLeaf.ContentsSolid)], LeafBrushes = [], Lights = [], Ambient = [], SkyFaces = [],
        };
    }
}
