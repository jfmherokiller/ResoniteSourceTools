using FrooxEngine;

namespace SourceImporter.Mod;

/// <summary>
/// Resonite's own graphics settings. They are the user's, so they are only read: what stands there goes into the log with every import and whenever it changes,
/// so that a dark or blurry map can be told from a changed setting.
/// </summary>
static class Graphics
{
    static bool watching;
    static string textures = "", lights = "", effects = "";

    /// <summary>On the world's thread.</summary>
    public static void Report(string name)
    {
        Try(() =>
        {
            if (FrooxEngine.Settings.GetActiveSetting<TextureQualitySettings>() is { } t) textures = Textures(t);
            if (FrooxEngine.Settings.GetActiveSetting<RenderingQualitySettings>() is { } r) lights = Lights(r);
            if (FrooxEngine.Settings.GetActiveSetting<PostProcessingSettings>() is { } p) effects = Effects(p);
            Plugin.Log.LogInfo($"{name}: Resonite's graphics settings: {string.Join("; ", new[] { textures, lights, effects }.Where(s => s.Length > 0))}");
            if (FrooxEngine.Settings.GetActiveSetting<TextureQualitySettings>() is { } own) Warn(own);
        });
        if (watching) return;
        watching = true;
        Try(() =>
        {
            FrooxEngine.Settings.RegisterComponentChanges<TextureQualitySettings>(t => Try(() => { if (Changed(ref textures, Textures(t))) Warn(t); }));
            FrooxEngine.Settings.RegisterComponentChanges<RenderingQualitySettings>(r => Try(() => Changed(ref lights, Lights(r))));
            FrooxEngine.Settings.RegisterComponentChanges<PostProcessingSettings>(p => Try(() => Changed(ref effects, Effects(p))));
        });
    }

    static void Warn(TextureQualitySettings t)
    {
        if (t.TextureSizeRatio.Value == TextureSizeRatio.FullSize && !(t.GetMaxSize(4096) < Plugin.Settings.MaxTextureSize.Value)) return;
        Plugin.Log.LogWarning($"Resonite shows textures smaller than they are ({Textures(t)}): raising Import.MaxTextureSize ({Plugin.Settings.MaxTextureSize.Value}) changes little. "
            + (Plugin.Settings.Lighting.Value == MapLighting.Atlas ? "Maps.Lighting is Atlas, so the light is in those textures too and can run from one surface into the next" + (Plugin.Settings.FastImport.Value ? "; its pages ask to stay at full size." : ".") : "The maps' baked light isn't in textures, so it stays as it is."));
    }

    static string Textures(TextureQualitySettings t) => $"texture size {t.TextureSizeRatio.Value}, limit {t.TextureSizeLimit.Value}, never below {t.MinimumTextureSize.Value}";
    static string Lights(RenderingQualitySettings r) => $"{r.PerPixelLights.Value} lights per pixel, shadows {r.ShadowResolution.Value} to {r.ShadowDistance.Value:0} m";
    static string Effects(PostProcessingSettings p) => $"bloom {p.BloomIntensity.Value:0.##}, ambient occlusion {p.AmbientOcclusionIntensity.Value:0.##}, screen reflections {(p.ScreenSpaceReflections.Value ? "on" : "off")}";

    static bool Changed(ref string was, string now)
    {
        if (was == now) return false;
        Plugin.Log.LogInfo($"Resonite's graphics settings changed: {(was.Length > 0 ? was : "unknown")} -> {now}");
        was = now;
        return true;
    }

    static void Try(Action what)
    {
        try { what(); }
        catch (Exception e) { Plugin.Log.LogInfo($"Resonite's graphics settings can't be read: {e.Message}"); }
    }
}
