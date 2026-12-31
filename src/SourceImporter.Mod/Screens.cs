using Elements.Assets;
using Elements.Core;
using FrooxEngine;
using Renderite.Shared;

namespace SourceImporter.Mod;

/// <summary>SourceImport.MapLogic.Film as JSON.</summary>
sealed record Film(int E, float[] At, float[] Forward, float[] Up, float Fov);

/// <summary>
/// Screens that show what a camera on the map films: Resonite's own Camera filming into a RenderTexture, and an UnlitMaterial per kind of screen that shows it, so guests see it
/// without the mod. The logic says when somebody is near enough for it to be worth filming.
/// </summary>
sealed class Screens
{
    const string ScreenNode = "source screen", LightScreenNode = "source screen additive";
    const int Size = 512;

    readonly string name;
    readonly Slot home;
    readonly Dictionary<int, (FrooxEngine.Camera Camera, RenderTextureProvider Picture)> films = [];
    readonly Dictionary<int, List<(MeshRenderer Renderer, int Part, UnlitMaterial Look, bool Light)>> screens = [];
    readonly Dictionary<(IWorldElement Look, int Camera), UnlitMaterial> made = [];

    /// <param name="place">From Source units to the world.</param>
    public Screens(Slot map, string name, Func<float[], float3> place, Func<int, Slot?> entity, Film[] cameras, int[][] shows)
    {
        this.name = name;
        home = map.AddSlot("source screens");
        var used = 0;
        foreach (var s in map.GetAllChildren())
        {
            if (s.Name?.StartsWith(ScreenNode, StringComparison.Ordinal) != true || s == home) continue;
            var light = s.Name.StartsWith(LightScreenNode, StringComparison.Ordinal);
            var owner = shows.Select(x => x[0]).FirstOrDefault(e => entity(e) is { } on && (s == on || s.IsChildOf(on)), -1);
            foreach (var r in s.GetComponentsInChildren<MeshRenderer>())
                for (var i = 0; i < r.Materials.Count; i++)
                {
                    if (r.Materials[i] is not UnlitMaterial look) continue;
                    if (!screens.TryGetValue(owner, out var list)) screens[owner] = list = [];
                    list.Add((r, i, look, light));
                    used++;
                }
        }
        foreach (var c in cameras)
        {
            var slot = home.AddSlot($"source camera #{c.E}");
            var at = place(c.At);
            slot.GlobalPosition = at;
            slot.GlobalRotation = floatQ.LookRotation(place([.. c.At.Zip(c.Forward, (p, d) => p + 100 * d)]) - at, place([.. c.At.Zip(c.Up, (p, d) => p + 100 * d)]) - at);
            var picture = slot.AttachComponent<RenderTextureProvider>();
            picture.Size.Value = new int2(Size, Size);
            // Maps lay the picture out in tiles, and curved screens go on over their edges.
            (picture.WrapModeU.Value, picture.WrapModeV.Value) = (TextureWrapMode.Repeat, TextureWrapMode.Repeat);
            var camera = slot.AttachComponent<FrooxEngine.Camera>();
            camera.FieldOfView.Value = MathX.Clamp(c.Fov, 10, 140);
            (camera.NearClipping.Value, camera.FarClipping.Value) = (0.05f, 250);
            camera.Clear.Value = CameraClearMode.Color;
            camera.ClearColor.Value = colorX.Black;
            camera.Postprocessing.Value = false;
            camera.RenderShadows.Value = false;
            camera.DoubleBuffered.Value = true; // a screen may be in its own picture
            camera.RenderTexture.Target = picture;
            camera.Enabled = false;
            films[c.E] = (camera, picture);
        }
        // Screens nobody has a camera for (models with the same material) stay dark.
        foreach (var owner in screens.Keys) Show(owner, shows.FirstOrDefault(x => x[0] == owner)?[1] ?? -1);
        if (cameras.Length + used > 0) Plugin.Log.LogInfo($"{name}: {cameras.Length} cameras, {used} pieces of screen on {screens.Keys.Count(k => k >= 0)} of {shows.Length} monitors");
        if (shows.Length > 0 && screens.Keys.All(k => k < 0)) Plugin.Log.LogWarning($"{name}: CHECK: the importer dropped the '{ScreenNode}' nodes, so the monitors stay dark");
    }

    public void Show(int screen, int camera)
    {
        if (!screens.TryGetValue(screen, out var pieces)) return;
        var picture = films.TryGetValue(camera, out var film) ? film.Picture : null;
        foreach (var (renderer, part, look, light) in pieces)
        {
            if (renderer.IsRemoved || look.IsRemoved) continue;
            if (!made.TryGetValue((look, camera), out var material))
            {
                made[(look, camera)] = material = home.DuplicateComponent(look);
                material.Texture.Target = picture;
                if (picture is null) material.TintColor.Value = colorX.Black;
                material.BlendMode.Value = light ? BlendMode.Additive : BlendMode.Opaque;
                material.Sidedness.Value = Sidedness.Front; // the back of a pane is another surface
                if (light) material.ZWrite.Value = ZWrite.Off;
                (material.OffsetFactor.Value, material.OffsetUnits.Value) = (-1, -1);
            }
            renderer.Materials[part] = material;
        }
    }

    public void Shoot(int camera, float fov)
    {
        if (!films.TryGetValue(camera, out var film) || film.Camera.IsRemoved) return;
        if (fov > 0) film.Camera.FieldOfView.Value = MathX.Clamp(fov, 10, 140);
        film.Camera.Enabled = fov > 0;
    }
}
