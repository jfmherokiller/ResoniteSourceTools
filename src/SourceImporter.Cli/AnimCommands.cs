using SourceFormats.Models;
using SourceFs;

/// <summary>CLI `anim`: virtual-model sequence list with support status, and a decode-every-animation scan of layouts and flags.</summary>
static class AnimCommands
{
    public static int Show(MountedFileSystem fs, string path)
    {
        SourceModel? model;
        try { model = SourceModel.Load(fs, path); }
        catch (InvalidDataException e) { Console.Error.WriteLine($"{path}: {e.Message}"); return 1; }
        if (model is null) { Console.Error.WriteLine($"{path}: not found"); return 2; }
        var set = ModelAnimations.Load(fs, model.Mdl, path);
        Console.WriteLine($"{path}: {set.Root.Bones.Count} bones, {set.Groups.Count} model(s) [{string.Join(", ", set.Groups.Select(g => g.Path))}], {set.Sequences.Count} sequences");
        if (set.Root.AnimBlockName.Length > 0) Console.WriteLine($"  animblocks {set.Root.AnimBlocks.Count} in {set.Root.AnimBlockName}");
        foreach (var w in set.Warnings) Console.WriteLine($"  warning {w}");
        foreach (var vs in set.Sequences)
        {
            var s = vs.Sequence;
            string status;
            try
            {
                var sampled = set.Sample(vs);
                status = $"ok {sampled.FrameCount} frames @ {sampled.Fps:0.##} fps, anim '{sampled.AnimationName}'{(sampled.Notes.Count > 0 ? "; " + string.Join("; ", sampled.Notes) : "")}";
            }
            catch (Exception e) when (e is InvalidDataException or UnsupportedAnimationException) { status = $"{(e is UnsupportedAnimationException ? "unsupported" : "BAD")}: {e.Message}"; }
            Console.WriteLine($"  [{vs.Index}] {vs.Name} group {vs.Group} flags 0x{s.Flags:x}{(s.Looping ? " loop" : "")} blend {s.BlendWidth}x{s.BlendHeight} activity {s.Activity}: {status}");
        }
        return 0;
    }

    public static int Scan(MountedFileSystem fs, string dir)
    {
        var cache = new Dictionary<string, byte[]?>();
        byte[]? Open(string p)
        {
            if (cache.TryGetValue(p, out var b)) return b;
            using var s = fs.Open(p);
            if (s is null) return cache[p] = null;
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            return cache[p] = ms.ToArray();
        }
        int models = 0, unreadable = 0, anims = 0, decoded = 0, sequences = 0, sequencesOk = 0, sectioned = 0, external = 0, frameMajor = 0, blends = 0, withIncludes = 0;
        long frames = 0;
        var trackFlags = new SortedDictionary<int, int>();
        var frameFlags = new SortedDictionary<int, int>();
        var descFlags = new SortedDictionary<int, int>();
        var problems = new Dictionary<string, List<string>>();
        void Problem(string key, string where) => (problems.TryGetValue(key, out var l) ? l : problems[key] = []).Add(where);
        static string Key(Exception e) => e.Message.LastIndexOf(": ", StringComparison.Ordinal) is var i and >= 0 ? e.Message[(i + 2)..] : e.Message;

        foreach (var path in fs.Enumerate(dir, "mdl"))
        {
            StudioModel mdl;
            byte[]? bytes;
            using (var st = fs.Open(path)) { if (st is null) continue; using var ms = new MemoryStream(); st.CopyTo(ms); bytes = ms.ToArray(); }
            try { mdl = StudioModel.Load(bytes, path); }
            catch (InvalidDataException) { unreadable++; continue; }
            models++;
            var set = ModelAnimations.Build(mdl, path, Open);
            if (set.Groups.Count > 1) withIncludes++;
            foreach (var w in set.Warnings) Problem($"include: {(w.Contains("not found") ? "not found" : w.Contains("parent") ? "bone parent mismatch" : w[(w.IndexOf(": ", StringComparison.Ordinal) + 2)..])}", w);
            // Every local animation of this file once (includes are scanned as their own files).
            for (var i = 0; i < mdl.Animations.Count; i++)
            {
                var d = mdl.Animations[i];
                anims++;
                descFlags[d.Flags] = descFlags.GetValueOrDefault(d.Flags) + 1;
                try
                {
                    var a = set.Decode(0, i);
                    decoded++;
                    frames += a.Frames.Length;
                    if (a.Sections > 0) sectioned++;
                    if (a.ExternalBlocks > 0) external++;
                    if (a.Desc.FrameAnim) frameMajor++;
                    if (a.NonFinitePoses > 0) Problem("note: frame-major animation with non-finite poses (held)", $"{path} '{d.Name}' ({a.NonFinitePoses})");
                    foreach (var f in a.FrameFlags) frameFlags[f] = frameFlags.GetValueOrDefault(f) + 1;
                    foreach (var f in a.TrackFlags) trackFlags[f] = trackFlags.GetValueOrDefault(f) + 1;
                }
                catch (UnsupportedAnimationException e) { Problem($"unsupported: {Key(e)}", $"{path} '{d.Name}'"); }
                catch (InvalidDataException e) { Problem($"BAD animation: {Key(e)}", $"{path} '{d.Name}'"); }
            }
            // Local sequences: range-check their references through the virtual model (no sampling).
            foreach (var vs in set.Sequences.Where(v => v.Group == 0))
            {
                sequences++;
                var s = vs.Sequence;
                if (s.BlendWidth * s.BlendHeight > 1) blends++;
                try
                {
                    for (var y = 0; y < s.BlendHeight; y++)
                        for (var x = 0; x < s.BlendWidth; x++) set.ResolveAnimation(vs, x, y);
                    sequencesOk++;
                }
                catch (InvalidDataException e) { Problem($"BAD sequence: {Key(e)}", $"{path} '{vs.Name}'"); }
            }
        }
        Console.WriteLine($"  models {models} ({unreadable} unreadable, {withIncludes} with includes), animations {anims}, decoded {decoded} ({frames} frames; sectioned {sectioned}, external .ani {external}, frame-major {frameMajor})");
        Console.WriteLine($"  local sequences {sequences}, references in range {sequencesOk}, blend grids {blends}");
        Console.WriteLine($"  animdesc flags: {string.Join(", ", descFlags.Select(p => $"0x{p.Key:x}={p.Value}"))}");
        Console.WriteLine($"  track flags (animations using each): {string.Join(", ", trackFlags.Select(p => $"0x{p.Key:x2}={p.Value}"))}");
        if (frameFlags.Count > 0) Console.WriteLine($"  frame-major bone flags (animations using each): {string.Join(", ", frameFlags.Select(p => $"0x{p.Key:x2}={p.Value}"))}");
        foreach (var (k, l) in problems.OrderByDescending(p => p.Value.Count))
            Console.WriteLine($"  x{l.Count} {k}: {string.Join(" | ", l.Take(3))}");
        return problems.Keys.Any(k => k.StartsWith("BAD", StringComparison.Ordinal)) ? 3 : 0;
    }
}
