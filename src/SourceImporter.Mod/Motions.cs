using System.Runtime.CompilerServices;
using Elements.Assets;
using Elements.Core;
using FrooxEngine;
using FrooxEngine.Store;
using Renderite.Shared;

namespace SourceImporter.Mod;

/// <summary>SourceGltf.TextureMotion and MaterialMotion as JSON.</summary>
sealed record TextureMotion(float[] Scale, float[] Offset, float[]? Speed, float[]? Keys);
sealed record MaterialMotion(string Material, TextureMotion? Texture, string? Picture, string? Mask, TextureMotion? MaskTexture, float[] MaskTint, string[] Frames, float FramesPerSecond, float[]? Low, float[]? High, float[]? Pulse);

/// <summary>
/// Materials that move by themselves, with Resonite's own components on the material's slot: Panner2D for what drifts, TimeIntDriver and AssetMultiplexer for frames, an Animator for what
/// jumps about or flickers. Each computer works them out for itself, so nothing is sent and guests see it without the mod.
/// </summary>
sealed class Motions
{
    const string Home = "source assets";
    const float Step = 1 / 30f;

    sealed class Ready
    {
        public required MaterialMotion Motion;
        public required Motions Owner;
        public IAssetProvider<Animation>? Clip;
        public StaticTexture2D? Picture, Mask;
        public StaticTexture2D[] Frames = [];
    }

    sealed record Flicker(ValueGradientDriver<colorX> Driver, float[] Low, float[] High) { public colorX Middle; }

    /// <summary>What a material does, also for its copies.</summary>
    static readonly ConditionalWeakTable<UnlitMaterial, Ready> moving = [];
    /// <summary>The driver that flickers a material's tint, with its darkest and brightest relative to the middle.</summary>
    static readonly ConditionalWeakTable<UnlitMaterial, Flicker> pulses = [];

    readonly string name;
    int failed;

    Motions(string name) => this.name = name;

    /// <summary>Call it once tints and blend modes are final.</summary>
    public static async Task Setup(Slot map, string name, MaterialMotion[] motions, string folder)
    {
        if (motions.Length == 0) return;
        if (map.Children.FirstOrDefault(c => c.Name == Home) is not { } home) { Plugin.Log.LogInfo($"{name}: {motions.Length} moving materials stand still: they need Import.FastImport"); return; }
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var owner = new Motions(name);
        var known = home.Children.GroupBy(c => c.Name ?? "").ToDictionary(g => g.Key, g => g.First().GetComponent<UnlitMaterial>());
        var db = map.Engine.LocalDB;
        var files = motions.SelectMany(m => m.Frames.Append(m.Picture).Append(m.Mask)).OfType<string>().Distinct().ToArray();
        var urls = new System.Collections.Concurrent.ConcurrentDictionary<string, Uri>();
        var clips = new Uri?[motions.Length];
        // Polled, not awaited: see FastImport.
        var work = Task.Run(async () =>
        {
            await Parallel.ForEachAsync(files, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount - 2) }, async (f, _) =>
            {
                if (await db.ImportLocalAssetAsync(Path.Combine(folder, f), LocalDB.ImportLocation.Copy).ConfigureAwait(false) is { } url) urls[f] = url;
            }).ConfigureAwait(false);
            for (var i = 0; i < clips.Length; i++) if (Clip(motions[i]) is { } anim) clips[i] = await db.SaveAssetAsync(anim, AnimX.Encoding.LZ4).ConfigureAwait(false);
        });
        while (!work.IsCompleted) await default(NextUpdate);
        await work;
        if (map.IsRemoved) return;

        var shelf = home.AddSlot("moving textures");
        var textures = new Dictionary<string, StaticTexture2D>();
        StaticTexture2D? Texture(string? file)
        {
            if (file is null || !urls.TryGetValue(file, out var url)) return null;
            if (textures.TryGetValue(file, out var t)) return t;
            textures[file] = t = shelf.AttachComponent<StaticTexture2D>();
            t.URL.Value = url;
            return t;
        }
        var (drift, flicker, films, layers, lost) = (0, 0, 0, 0, 0);
        for (var i = 0; i < motions.Length; i++)
        {
            var m = motions[i];
            if (!known.TryGetValue(m.Material.Replace('#', ' '), out var material) || material is null) { lost++; continue; }
            var ready = new Ready { Motion = m, Owner = owner, Picture = Texture(m.Picture), Mask = Texture(m.Mask), Frames = [.. m.Frames.Select(Texture).OfType<StaticTexture2D>()] };
            if (clips[i] is { } url)
            {
                var provider = material.Slot.AttachComponent<StaticAnimationProvider>();
                provider.URL.Value = url;
                material.Slot.AttachComponent<AssetLoader<Animation>>().Asset.Target = provider;
                ready.Clip = provider;
            }
            moving.AddOrUpdate(material, ready);
            owner.Attach(material, ready, copy: false);
            if (m.Texture is not null) drift++;
            if (m.Pulse is not null) flicker++;
            if (m.Frames.Length > 1) films++;
            if (m.Mask is not null) layers++;
        }
        Plugin.Log.LogInfo($"{name}: {motions.Length - lost} moving materials after {clock.Elapsed.TotalSeconds:0.0} s: {drift} textures drift, {flicker} flicker, {films} play frames, {layers} have a second texture moving over them; {textures.Count} textures");
        if (lost + owner.failed > 0) Plugin.Log.LogWarning($"{name}: CHECK: {lost} moving materials weren't found and {owner.failed} couldn't be set up");
    }

    /// <summary>A copy of a material does the same.</summary>
    public static void Copy(UnlitMaterial from, UnlitMaterial to)
    {
        if (from == to || !moving.TryGetValue(from, out var ready)) return;
        moving.AddOrUpdate(to, ready);
        to.TintColor.Value = Tint(from);
        ready.Owner.Attach(to, ready, copy: true);
    }

    /// <summary>Sets the tint, also of a material whose tint flickers.</summary>
    public static void Tint(UnlitMaterial material, colorX tint)
    {
        if (!pulses.TryGetValue(material, out var p) || p.Driver.IsRemoved || p.Driver.Points.Count < 2) { material.TintColor.Value = tint; return; }
        p.Middle = tint;
        p.Driver.Points[0].Value.Value = Times(tint, p.Low);
        p.Driver.Points[1].Value.Value = Times(tint, p.High);
    }

    /// <summary>The tint without its flicker.</summary>
    public static colorX Tint(UnlitMaterial material) => pulses.TryGetValue(material, out var p) ? p.Middle : material.TintColor.Value;

    /// <summary>Light times light; tints are sRGB and may be above 1.</summary>
    static colorX Times(colorX tint, float[] by)
    {
        if (tint.profile != ColorProfile.sRGB) { var v = tint.ToProfile(ColorProfile.sRGB); tint = new colorX(v.r, v.g, v.b, v.a, ColorProfile.sRGB); }
        var c = tint;
        return new colorX(Srgb(Linear(c.r) * by[0]), Srgb(Linear(c.g) * by[1]), Srgb(Linear(c.b) * by[2]), c.a * (by.Length > 3 ? by[3] : 1), ColorProfile.sRGB);
    }

    static float Srgb(float c) => c <= 0.0031308f ? c * 12.92f : 1.055f * MathF.Pow(c, 1 / 2.4f) - 0.055f;
    static float Linear(float c) => c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);

    static AnimX? Clip(MaterialMotion m)
    {
        var length = Math.Max(m.Texture?.Keys?.Length / 2 ?? 0, Math.Max(m.MaskTexture?.Keys?.Length / 2 ?? 0, m.Pulse?.Length ?? 0));
        if (length < 2) return null;
        var anim = new AnimX((length - 1) * Step, m.Material);
        void Place(string what, float[]? keys)
        {
            if (keys is null) return;
            var track = anim.AddTrack<CurveFloat2AnimationTrack>();
            (track.Node, track.Property) = ("material", what);
            for (var i = 0; i * 2 + 1 < keys.Length; i++) track.InsertKeyFrame(new float2(keys[i * 2], keys[i * 2 + 1]), i * Step, KeyframeInterpolation.Linear);
        }
        // The order of Attach's fields.
        Place("texture", m.Texture?.Keys);
        Place("mask", m.MaskTexture?.Keys);
        if (m.Pulse is { } pulse)
        {
            var track = anim.AddTrack<CurveFloatAnimationTrack>();
            (track.Node, track.Property) = ("material", "pulse");
            for (var i = 0; i < pulse.Length; i++) track.InsertKeyFrame(pulse[i], i * Step, KeyframeInterpolation.Linear);
        }
        return anim;
    }

    void Attach(UnlitMaterial material, Ready ready, bool copy)
    {
        try
        {
            var (m, slot, fields) = (ready.Motion, material.Slot, new List<IField>());
            // A screen shows what a camera films, whatever its copy began with.
            if (ready.Picture is not null) material.Texture.Target = ready.Picture;
            if (ready.Frames.Length > 1)
            {
                var film = slot.AttachComponent<AssetMultiplexer<ITexture2D>>();
                foreach (var f in ready.Frames) film.Assets.Add(f);
                film.Target.Target = material.Texture;
                var clock = slot.AttachComponent<TimeIntDriver>();
                clock.Scale.Value = m.FramesPerSecond;
                clock.Repeat.Value = ready.Frames.Length;
                clock.Target.Target = film.Index;
            }
            if (m.Texture is { } over) Move(over, material.TextureScale, material.TextureOffset);
            if (m.MaskTexture is { } drift && ready.Mask is not null)
            {
                material.MaskTexture.Target = ready.Mask;
                material.MaskMode.Value = MaskTextureMode.MultiplyAlpha;
                Move(drift, material.MaskScale, material.MaskOffset);
                if (!copy) material.TintColor.Value = Times(material.TintColor.Value, m.MaskTint);
            }
            if (m is { Pulse: not null, Low: { } low, High: { } high } && ready.Clip is not null)
            {
                var pulse = slot.AttachComponent<ValueGradientDriver<colorX>>();
                pulse.AddPoint(0, Times(material.TintColor.Value, low));
                pulse.AddPoint(1, Times(material.TintColor.Value, high));
                pulse.Progress.Value = 0.5f;
                pulses.AddOrUpdate(material, new(pulse, low, high) { Middle = material.TintColor.Value });
                pulse.Target.Target = material.TintColor;
                fields.Add(pulse.Progress);
            }
            if (fields.Count == 0 || ready.Clip is not { } clip) return;
            slot.StartTask(async () =>
            {
                // An Animator without a loaded clip holds its fields at zero.
                while (!clip.IsAssetAvailable) { await default(NextUpdate); if (slot.IsRemoved || material.IsRemoved) return; }
                var animator = slot.AttachComponent<Animator>();
                animator.Clip.Target = clip;
                animator.Loop = true;
                animator.Play();
                foreach (var f in fields) animator.Fields.Add().Target = f;
            });

            void Move(TextureMotion t, Sync<float2> scale, Sync<float2> offset)
            {
                scale.Value = new float2(t.Scale[0], t.Scale[1]);
                offset.Value = new float2(t.Offset[0], t.Offset[1]);
                if (t.Keys is not null) { fields.Add(offset); return; }
                if (t.Speed is not { } speed) return;
                var pan = slot.AttachComponent<Panner2D>();
                pan.Speed = new float2(speed[0], speed[1]);
                pan.Offset = offset.Value;
                pan.Repeat = float2.One; // a whole texture further looks the same
                pan.Target = offset;
            }
        }
        catch (Exception e) { if (failed++ == 0) Plugin.Log.LogWarning($"{name}: CHECK: '{ready.Motion.Material}' can't move: {e}"); }
    }
}
