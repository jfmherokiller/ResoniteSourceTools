using System.Runtime.InteropServices;
using Elements.Assets;
using Elements.Core;
using FrooxEngine;

namespace SourceImporter.Mod;

/// <summary>SourceImport.MapFaces.Clip and MapLogic.Face as JSON.</summary>
sealed record FaceClip(string Scene, string Actor, string Model, float Duration, string[] Shapes, byte[][] Keys);
sealed record Face(int E, int Clip, float From, float Rate);

/// <summary>
/// Faces and lips in scenes: clips on the blend shapes of the "source face" meshes, played by Resonite's own Animator, so everyone in the session works them out themselves and
/// only starts and stops are synced.
/// </summary>
sealed class Faces
{
    sealed class Person
    {
        public required Slot Slot;
        public Animator? Animator;
        public SkinnedMeshRenderer[]? Parts;
        public List<IField<float>> Driven = [];
        public (Face Face, System.Diagnostics.Stopwatch Since)? Pending;
        public float End = float.PositiveInfinity;
    }

    sealed class Ready
    {
        public required IAssetProvider<Animation> Provider;
        /// <summary>What track n moves: a part of the face and its shape.</summary>
        public required (int Part, string Shape)[] Tracks;
    }

    const string FaceNode = "source face ";
    // Past its end a clip may show zeros or its last pose; both are a face at rest. It's paused there.
    const float Hold = 10;

    readonly string name;
    readonly Slot home;
    readonly FaceClip[] clips;
    readonly Ready?[] ready;
    readonly bool[] tried;
    readonly Dictionary<int, Person> people = [];
    bool told;

    public Faces(Slot map, string name, FaceClip[] clips, Dictionary<int, string> faced, Func<int, Slot?> entity)
    {
        this.name = name;
        this.clips = clips;
        ready = new Ready?[clips.Length];
        tried = new bool[clips.Length];
        home = map.AddSlot("source faces");
        foreach (var e in faced.Keys) if (entity(e) is { } slot) people[e] = new() { Slot = slot };
        if (clips.Length == 0) return;
        Plugin.Log.LogInfo($"{name}: {clips.Length} face clips for {people.Count} people");
        // Ahead of time, or the first words would pass before the clip is there.
        var models = faced.Where(f => people.ContainsKey(f.Key)).GroupBy(f => f.Value).ToDictionary(g => g.Key, g => people[g.First().Key]);
        home.StartTask(async () =>
        {
            for (var i = 0; i < clips.Length && !home.IsRemoved; i++) if (models.TryGetValue(clips[i].Model, out var someone)) await Build(i, someone);
            var done = ready.Count(r => r is not null);
            if (done < clips.Length) Plugin.Log.LogWarning($"{name}: CHECK: {clips.Length - done} of {clips.Length} face clips found no blend shapes to move");
        });
    }

    /// <summary>Null until the meshes are loaded.</summary>
    SkinnedMeshRenderer[]? Parts(Person p)
    {
        if (p.Parts is not null) return p.Parts;
        var found = p.Slot.GetComponentsInChildren<SkinnedMeshRenderer>(r => (r.Slot.Name?.Contains(FaceNode, StringComparison.Ordinal) ?? false) || (r.Slot.Parent?.Name?.Contains(FaceNode, StringComparison.Ordinal) ?? false));
        if (found.Any(r => r.Mesh.Asset is null)) return null;
        foreach (var r in found) if (r.BlendShapeWeights.Count < r.MeshBlendshapeCount) r.SetupBlendShapes();
        // The same order for everyone with this model.
        return p.Parts = [.. found.OrderBy(r => r.Slot.Name, StringComparer.Ordinal).ThenBy(r => r.MeshBlendshapeCount)];
    }

    async Task Build(int index, Person someone)
    {
        if (tried[index]) return;
        tried[index] = true;
        var clip = clips[index];
        SkinnedMeshRenderer[]? parts = null;
        for (var wait = 0; wait < 3600 && !someone.Slot.IsRemoved && (parts = Parts(someone)) is null; wait++) await default(NextUpdate);
        if (someone.Slot.IsRemoved) return;
        if (parts is null or { Length: 0 }) { Tell($"{someone.Slot.Name} has no '{FaceNode}' mesh{(parts is null ? " yet" : "")}"); return; }
        var tracks = parts.SelectMany((r, part) => clip.Shapes.Where(r.HasBlendshape).Select(s => (part, s))).ToArray();
        if (tracks.Length == 0)
        {
            Tell($"the mesh of {someone.Slot.Name} has none of its {clip.Shapes.Length} shapes ({string.Join(", ", clip.Shapes.Take(5))}), but {parts.Sum(r => r.MeshBlendshapeCount)}: "
                + string.Join(", ", parts.SelectMany(r => Enumerable.Range(0, Math.Min(5, r.MeshBlendshapeCount)).Select(r.BlendShapeName))));
            return;
        }
        var db = home.Engine.LocalDB;
        await default(ToBackground);
        Uri? url = null;
        try
        {
            var anim = new AnimX(clip.Duration + Hold, $"{clip.Scene} {clip.Actor}");
            foreach (var (part, shape) in tracks)
            {
                var track = anim.AddTrack<CurveFloatAnimationTrack>();
                (track.Node, track.Property) = ($"{FaceNode}{part}", shape);
                var k = MemoryMarshal.Cast<byte, float>(clip.Keys[Array.IndexOf(clip.Shapes, shape)]);
                for (var i = 0; i + 1 < k.Length; i += 2) track.InsertKeyFrame(k[i + 1], k[i], KeyframeInterpolation.Linear);
                track.InsertKeyFrame(0, clip.Duration + 2 * Hold, KeyframeInterpolation.Linear);
            }
            url = await db.SaveAssetAsync(anim, AnimX.Encoding.LZ4).ConfigureAwait(false);
        }
        catch (Exception e) { Plugin.Log.LogWarning($"{name}: face clip '{clip.Scene}' couldn't be saved: {e.Message}"); }
        await default(ToWorld);
        if (url is null || home.IsRemoved) return;
        var slot = home.AddSlot($"{clip.Scene} {clip.Actor}");
        var provider = slot.AttachComponent<StaticAnimationProvider>();
        provider.URL.Value = url;
        slot.AttachComponent<AssetLoader<Animation>>().Asset.Target = provider;
        ready[index] = new() { Provider = provider, Tracks = tracks };
    }

    void Tell(string what) { if (!told) Plugin.Log.LogWarning($"{name}: CHECK: faces: {what}"); told = true; }

    public void Play(Face f) { if (people.TryGetValue(f.E, out var p)) p.Pending = (f, System.Diagnostics.Stopwatch.StartNew()); }

    public void Update()
    {
        foreach (var p in people.Values)
        {
            if (p.Slot.IsRemoved || p.Animator is { IsRemoved: true }) continue;
            if (p.Pending is not { } next)
            {
                if (p.Animator is { IsPlaying: true } running && running.Position > p.End + 0.2f) running.Pause();
                continue;
            }
            var (f, since) = next;
            if (f.Clip < 0)
            {
                p.Pending = null;
                if (p.Animator is not null) { p.Animator.Position = p.End; p.Animator.Pause(); }
                continue;
            }
            if (ready[f.Clip] is not { Provider.IsAssetAvailable: true } clip || Parts(p) is not { } parts)
            {
                if (since.Elapsed.TotalSeconds > clips[f.Clip].Duration) p.Pending = null; // it's over by now
                continue;
            }
            p.Pending = null;
            var first = p.Animator is null;
            var animator = p.Animator ??= p.Slot.AttachComponent<Animator>();
            if (first || animator.Clip.Target != clip.Provider)
            {
                animator.Pause();
                animator.Fields.Clear();
                foreach (var field in p.Driven) if (!field.IsRemoved && !field.IsDriven) field.Value = 0; // what the last clip moved and this one doesn't
                p.Driven = [.. clip.Tracks.Select(t => t.Part < parts.Length ? parts[t.Part].TryGetBlendShape(t.Shape) : null).OfType<IField<float>>()];
                if (p.Driven.Count != clip.Tracks.Length) { Tell($"{p.Slot.Name} looks different from others with its model"); p.Driven = []; continue; }
                animator.Clip.Target = clip.Provider;
                foreach (var field in p.Driven) animator.Fields.Add().Target = field;
            }
            p.End = clips[f.Clip].Duration;
            animator.Loop = false;
            animator.Speed = 1;
            animator.Play();
            animator.Position = Math.Clamp(f.From + (float)since.Elapsed.TotalSeconds * f.Rate, 0, p.End);
            if (f.Rate == 0) animator.Pause();
            if (first) Plugin.Log.LogInfo($"{name}: the face of {p.Slot.Name} plays '{clips[f.Clip].Scene}' from {f.From:0.0} s, {clip.Tracks.Length} shapes on {parts.Length} parts");
        }
    }
}
