using SourceEntities;
using SourceFormats.Audio;
using SourceFormats.Choreo;
using SourceFormats.Models;
using SourceFs;
using SourceFormats;
using SourceGltf;
using SourcePack.HalfLife2;
using SourcePacks;
using SourcePacks.Logic;

namespace SourceImport;

/// <summary>
/// Faces in a map's scenes, worked out beforehand: expressions, the curves of "flexanimation" and lips that follow the speech, as C_BaseFlex adds them up
/// (c_baseflex.cpp), through the model's flex rules to the weights of its shapes. One clip per scene, role and model; the host plays it along with the scene.
/// </summary>
public sealed record MapFaces
{
    /// <param name="Scene">Normalized path.</param>
    /// <param name="Actor">As the scene calls them ("!target1").</param>
    /// <param name="Shapes">Names of morph targets.</param>
    /// <param name="Keys">Per shape: time, weight, ...; straight lines between.</param>
    public sealed record Clip(string Scene, string Actor, string Model, float Duration, string[] Shapes, byte[][] Keys);

    public Clip[] Clips { get; init; } = [];

    const float Step = 1 / 30f, Tolerance = 0.006f;
    /// <summary>The face goes back to rest after the end.</summary>
    const float After = 0.5f;

    static string? ModelOf(Entity e) => (e.Get("model") is { Length: > 0 } m ? m : MapLogicData.DefaultModel(e)) is { } model ? SourcePath.Normalize(model) : null;

    /// <summary>What the exporter has to give this character's face.</summary>
    public IReadOnlySet<string>? ShapesOf(Entity e) => ModelOf(e) is { } model && Clips.Where(c => c.Model == model).SelectMany(c => c.Shapes).ToHashSet(StringComparer.Ordinal) is { Count: > 0 } shapes ? shapes : null;

    public static MapFaces Read(EntityLump lump, PackSet packs, MapScenes scenes, MountedFileSystem fs, string map, GapList? gaps = null)
    {
        var world = new LogicWorld(lump, packs, new LogicOptions { Scene = scenes.Find }); // never started: only for names
        var clips = new Dictionary<(string, string, string), Clip?>();
        var rigs = new Dictionary<string, FaceRig?>(StringComparer.Ordinal);
        Voices? voices = null;
        foreach (var logic in world.Entities.Select(e => e.Logic).OfType<SceneLogic>())
        {
            if (logic.File is not { } file || !scenes.Whole.TryGetValue(file, out var scene)) continue;
            foreach (var role in scene.Events.Where(Moves).Select(e => e.Actor).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (logic.Actor(role)?.Self.Source is not { } who || ModelOf(who) is not { } model || clips.ContainsKey((file, role, model))) continue;
                if (!rigs.TryGetValue(model, out var rig)) rigs[model] = rig = Rig(fs, model);
                clips[(file, role, model)] = rig is null ? null : Make(file, role, model, scene, rig, voices ??= new(fs, map, gaps));
            }
        }
        return new() { Clips = [.. clips.Values.OfType<Clip>()] };
    }

    static bool Moves(ChoreoEvent e) => e.Actor.Length > 0 && (e.Type is "speak" or "expression" || e.Tracks.Length > 0);

    static FaceRig? Rig(MountedFileSystem fs, string model)
    {
        try
        {
            using var s = fs.Open(model);
            return s is null ? null : new FaceRig(StudioModel.Load(s)) is { Shapes.Count: > 0, Sliders.Count: > 0 } rig ? rig : null;
        }
        catch (InvalidDataException) { return null; } // the exporter reports it
    }

    /// <summary>What the game says and how it looks.</summary>
    sealed class Voices(MountedFileSystem fs, string map, GapList? gaps)
    {
        readonly SoundScripts scripts = SoundScripts.Load(fs, map);
        readonly Dictionary<string, (LipSync, float)?> waves = new(StringComparer.Ordinal);
        readonly Dictionary<string, ExpressionFile?> files = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>FindSceneFile: "phonemes" is expressions/phonemes.vfe.</summary>
        public ExpressionFile? Expressions(string name)
        {
            if (files.TryGetValue(name, out var known)) return known;
            try
            {
                var path = SourcePath.Normalize(name);
                if (Path.HasExtension(path)) path = path[..^Path.GetExtension(path).Length];
                using var s = fs.Open($"expressions/{path}.vfe");
                if (s is not null)
                {
                    using var m = new MemoryStream();
                    s.CopyTo(m);
                    return files[name] = ExpressionFile.Read(m.ToArray());
                }
                if (!name.StartsWith("phonemes_", StringComparison.Ordinal)) gaps?.Add("expressions", name, "not found");
            }
            catch (InvalidDataException e) { gaps?.Add("expressions", name, e.Message); }
            return files[name] = null;
        }

        public (LipSync Lips, float Seconds)? Lips(string sound, bool female)
        {
            var name = MapSounds.Key(sound);
            var wave = SoundScripts.IsFile(name) ? SoundScripts.WavePath(name) : scripts.Find(name)?.Waves.FirstOrDefault()?.Replace("$gender", female ? "female" : "male", StringComparison.OrdinalIgnoreCase);
            if (wave is null) return null;
            if (waves.TryGetValue(wave, out var known)) return known;
            (LipSync, float)? found = null;
            if (MapSounds.Open(fs, wave) is { } bytes)
            {
                try { if (LipSync.Read(bytes) is { } lips) found = (lips, (float)SoundWave.Read(bytes).Seconds); }
                catch (InvalidDataException) { } // reported with the sounds
                if (found is null) gaps?.Add("speech without lip sync", wave, "");
            }
            return waves[wave] = found;
        }
    }

    static Clip? Make(string file, string role, string model, ChoreoScene scene, FaceRig rig, Voices voices)
    {
        var mine = scene.Events.Where(e => e.Actor.Equals(role, StringComparison.OrdinalIgnoreCase)).ToList();
        var curves = mine.Where(e => e.Tracks.Length > 0 && e.End > e.Start).Select(e => (Event: e, Tracks: e.Tracks.Select(t => (Track: t, Right: rig.Slider(t.Balance is null ? t.Name : "right_" + t.Name),
            Left: t.Balance is null ? -1 : rig.Slider("left_" + t.Name))).ToList())).ToList();
        var looks = mine.Where(e => e.Type == "expression" && e.End > e.Start).Select(e => (Event: e, Settings: voices.Expressions(e.Param)?.Find(e.Param2) ?? [])).Where(l => l.Settings.Length > 0).ToList();
        var female = model.Contains("female", StringComparison.OrdinalIgnoreCase);
        var speech = mine.Where(e => e.Type == "speak" && !SoundRequest.IsSilent(e.Param)).Select(e => (e.Start, Lips: voices.Lips(e.Param, female))).Where(s => s.Lips is not null).Select(s => (s.Start, s.Lips!.Value.Lips, s.Lips.Value.Seconds)).ToList();
        if (curves.Count + looks.Count + speech.Count == 0) return null;
        var length = scene.Events.Select(e => Math.Max(e.Start, e.End)).Concat(speech.Select(s => s.Start + s.Seconds)).Max() + After;
        if (length > 1200) return null;

        ExpressionFile? normal = null, weak = null, strong = null;
        if (speech.Count > 0) (normal, weak, strong) = (voices.Expressions("phonemes"), voices.Expressions("phonemes_weak"), voices.Expressions("phonemes_strong"));
        var blink = rig.Slider("blink");
        // The same every time, so that a map converts to the same file.
        var chance = new Random($"{file} {role}".Aggregate(17, (h, c) => unchecked(h * 31 + c)));
        double nextBlink = chance.NextDouble() * 3;
        var kept = new float[rig.Sliders.Count]; // m_flexWeight: goes back to rest by itself
        var now = new float[kept.Length];
        var frames = (int)MathF.Ceiling(length / Step) + 1;
        var weights = new float[rig.Shapes.Count][];
        for (var i = 0; i < weights.Length; i++) weights[i] = new float[frames];
        for (var f = 0; f < frames; f++)
        {
            var t = f * Step;
            for (var i = 0; i < kept.Length; i++) kept[i] *= 0.9f; // 0.95 per frame, at the engine's 60
            foreach (var (e, tracks) in curves)
            {
                if (t < e.Start || t > e.End) continue;
                float at = t - e.Start, duration = e.End - e.Start, share = ChoreoTrack.Intensity(e.Ramp, at, duration);
                foreach (var (track, right, left) in tracks)
                {
                    Set(right, track.At(at, duration, 0));
                    Set(left, track.At(at, duration, 1));
                }
                void Set(int slider, float to)
                {
                    if (slider < 0) return;
                    var s = rig.Sliders[slider];
                    kept[slider] = Math.Clamp(kept[slider] * (1 - share) + to * share, Math.Min(s.Min, s.Max), Math.Max(s.Min, s.Max));
                }
            }
            kept.CopyTo(now, 0);
            foreach (var (e, settings) in looks)
            {
                if (t < e.Start || t > e.End) continue;
                var share = ChoreoTrack.Intensity(e.Ramp, t - e.Start, e.End - e.Start);
                foreach (var s in settings)
                    if (rig.Slider(s.Slider) is >= 0 and var slider && Math.Clamp(share * s.Influence, 0, 1) is var by) now[slider] = now[slider] * (1 - by) + s.Weight * by;
            }
            if (blink >= 0)
            {
                // CNPC_BaseActor blinks every 1.5 to 4.5 s, for 0.2 s.
                const double Blink = 0.2;
                if (t > nextBlink + Blink) nextBlink = t + 1.5 + 3 * chance.NextDouble();
                if (t >= nextBlink)
                {
                    var c = MathF.Sqrt(MathF.Max(0, MathF.Cos((float)(nextBlink + Blink - t) * MathF.PI * 0.5f / (float)Blink))) * 2;
                    now[blink] = Math.Clamp(now[blink] + (c > 1 ? 2 - c : c), 0, 1);
                }
            }
            foreach (var (start, lips, seconds) in speech) if (t >= start && t < start + seconds + 0.1f) Say(lips, t - start, seconds);
            var shapes = rig.Weights(now);
            for (var i = 0; i < shapes.Length; i++) weights[i][f] = f == frames - 1 ? 0 : shapes[i];

            // AddVisemesForSentence, with the crossfade that near faces get.
            void Say(LipSync lips, float at, float seconds)
            {
                if (normal is null) return;
                var strength = lips.Strength(at, seconds);
                var width = 0.08f; // phonemefilter
                for (var k = 0; k < lips.Phonemes.Length; k++)
                {
                    var p = lips.Phonemes[k];
                    if (at > p.Start && at < p.End)
                        width = MathF.Max(width, k + 1 < lips.Phonemes.Length && lips.Phonemes[k + 1] is var next ? MathF.Min((next.Start == p.End ? next.End : next.Start) - at, p.End - p.Start) : 0);
                    float from = (p.Start - at) / width, to = (p.End - at) / width;
                    if (from < 1 && to > 0) Shape(p.Code, strength, MathF.Min(to, 1) - MathF.Max(from, 0));
                }
            }
            // ComputeBlendedSetting: quiet speech goes over to the "weak" faces, loud to the "strong" ones.
            void Shape(int code, float strength, float scale)
            {
                if (normal!.Find(code) is not { } plain) return;
                const float Loud = 0.6f, Quiet = 0.4f;
                float usual;
                if (strength > Loud && strong?.Find(code) is { } s)
                {
                    var left = (1 - strength) / (1 - Loud);
                    usual = left * 2 * Loud;
                    Add(s, 1 - left);
                }
                else if (strength < Quiet && weak?.Find(code) is { } w)
                {
                    var over = (Quiet - strength) / Quiet;
                    usual = (1 - over) * 2 * Quiet;
                    Add(w, over);
                }
                else usual = 2 * Math.Clamp(strength, Quiet, Loud);
                Add(plain, usual);
                void Add(ExpressionFile.Setting[] settings, float amount) { foreach (var x in settings) if (rig.Slider(x.Slider) is >= 0 and var slider) now[slider] += amount * scale * x.Weight; }
            }
        }
        var used = Enumerable.Range(0, weights.Length).Where(i => weights[i].Any(w => w > 0.01f)).ToArray();
        return used.Length == 0 ? null : new(file, role, model, (frames - 1) * Step, [.. used.Select(i => rig.NameOf(i))], [.. used.Select(i => MapLogicData.Bytes(Thin(weights[i])))]);
    }

    /// <summary>Only the keys a straight line can't do without.</summary>
    static float[] Thin(float[] values)
    {
        var keys = new List<float> { 0, values[0] };
        for (var from = 0; from < values.Length - 1;)
        {
            // As far as one line stays near everything it passes.
            float low = float.NegativeInfinity, high = float.PositiveInfinity;
            var to = from + 1;
            for (var i = from + 1; i < values.Length; i++)
            {
                var slope = (values[i] - values[from]) / (i - from);
                if (slope < low || slope > high) break;
                to = i;
                low = MathF.Max(low, (values[i] - Tolerance - values[from]) / (i - from));
                high = MathF.Min(high, (values[i] + Tolerance - values[from]) / (i - from));
            }
            keys.AddRange([to * Step, values[to]]);
            from = to;
        }
        return [.. keys];
    }
}
