using System.Collections.Concurrent;
using System.Diagnostics;
using Elements.Assets;
using Elements.Core;
using FrooxEngine;
using Renderite.Shared;

namespace SourceImporter.Mod;

// As SourceGltf writes them.
sealed record MaterialShine(string Material, string? Map, float[] Color, float Smoothness)
{
    public float Bend { get; init; }
}
sealed record Reflection(string Node, float[] Size, int Side, byte[] Light);

/// <summary>
/// What reflects: a stock PBS_Specular that is black but for its reflection, drawn over the surface as an extra part of the same mesh, and stock reflection probes with the pictures that
/// come inside the map (env_cubemap). Those reach only as far as the map used them. What bends the view (glass, force fields) is a stock RefractMaterial in the same way.
/// </summary>
sealed class Shines(string name, MaterialShine[] shines, Reflection[] reflections)
{
    const string Home = "source reflections";
    const int Queue = 2900; // over what is solid, under everything see-through

    readonly Dictionary<string, MaterialShine> looks = shines.GroupBy(s => s.Material, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
    readonly List<(MeshRenderer Renderer, string[] Materials)> parts = [];

    public bool Covers(string material) => looks.ContainsKey(material);

    /// <summary>The mesh of this one has an extra part for each of these, after its others.</summary>
    public void Add(MeshRenderer renderer, IEnumerable<string> materials) => parts.Add((renderer, [.. materials]));

    /// <summary>As bright as the rest of the map is shown.</summary>
    public static void Expose(Slot map, float by)
    {
        if (map.Children.FirstOrDefault(c => c.Name == Home) is not { } home) return;
        foreach (var p in home.GetComponentsInChildren<ReflectionProbe>()) p.Intensity.Value = by;
    }

    public async Task Setup(Slot map, string folder)
    {
        try { await Make(map, folder); }
        catch (Exception e)
        {
            await default(ToWorld);
            Plugin.Log.LogWarning($"{name}: CHECK: nothing reflects: {e}");
        }
    }

    async Task Make(Slot map, string folder)
    {
        var clock = Stopwatch.StartNew();
        if (parts.Count == 0) return;
        // Which way the map's axes point here.
        if (MapLogicRunner.Place(map, [0, 0, 0]) is not { } zero || MapLogicRunner.Place(map, [1, 0, 0]) is not { } px || MapLogicRunner.Place(map, [0, 1, 0]) is not { } py || MapLogicRunner.Place(map, [0, 0, 1]) is not { } pz)
        {
            Plugin.Log.LogWarning($"{name}: CHECK: nothing reflects, because the map's axes weren't found");
            return;
        }
        var unit = (px - zero).Magnitude;
        float3 east = (px - zero) / unit, north = (py - zero) / unit, up = (pz - zero) / unit;
        System.Numerics.Vector3 ToMap(float3 d) => new(MathX.Dot(d, east), MathX.Dot(d, north), MathX.Dot(d, up));

        var db = map.Engine.LocalDB;
        var pictures = new ConcurrentDictionary<string, Uri>();
        var cubes = new Uri?[reflections.Length];
        var work = Task.Run(async () =>
        {
            var all = new ParallelOptions { MaxDegreeOfParallelism = Math.Max(2, Environment.ProcessorCount - 2) };
            await Parallel.ForEachAsync(looks.Values.Select(l => l.Map).OfType<string>().Distinct(), all, async (f, _) =>
            {
                if (await db.ImportLocalAssetAsync(Path.Combine(folder, f), FrooxEngine.Store.LocalDB.ImportLocation.Copy).ConfigureAwait(false) is { } url) pictures[f] = url;
            }).ConfigureAwait(false);
            await Parallel.ForEachAsync(Enumerable.Range(0, cubes.Length), all, async (i, _) => cubes[i] = await db.SaveAssetAsync(Cube(new CubeReader(reflections[i].Light, reflections[i].Side), ToMap)).ConfigureAwait(false)).ConfigureAwait(false);
        });
        while (!work.IsCompleted) await default(NextUpdate);
        await work;
        if (map.IsRemoved) return;

        var home = map.AddSlot(Home);
        var nodes = map.GetAllChildren().Where(s => s.Name?.StartsWith("source reflection ", StringComparison.Ordinal) == true).GroupBy(s => s.Name).ToDictionary(g => g.Key!, g => g.First());
        var probes = 0;
        for (var i = 0; i < reflections.Length; i++)
        {
            if (cubes[i] is not { } url || !nodes.TryGetValue(reflections[i].Node, out var node)) continue;
            var slot = home.AddSlot($"reflection {i}");
            slot.GlobalPosition = node.GlobalPosition;
            var picture = slot.AttachComponent<StaticCubemap>();
            picture.URL.Value = url;
            var probe = slot.AttachComponent<ReflectionProbe>();
            probe.ProbeType.Value = ReflectionProbeType.Baked;
            probe.HDR.Value = true;
            var s = reflections[i].Size;
            probe.BoxSize.Value = (Abs(east) * s[0] + Abs(north) * s[1] + Abs(up) * s[2]) * unit;
            probe.BlendDistance.Value = 0.5f;
            probe.BakedCubemap.Target = picture;
            probes++;
        }
        if (probes == 0 && looks.Values.Any(l => l.Bend == 0)) Plugin.Log.LogWarning($"{name}: CHECK: nothing reflects, because none of {reflections.Length} pictures of the surroundings could be placed");

        var shelf = home.AddSlot("materials");
        var textures = new Dictionary<string, StaticTexture2D>();
        var made = new Dictionary<string, PBS_Specular>();
        var bent = new Dictionary<string, RefractMaterial>();
        var turn = Stopwatch.StartNew();
        var (count, lost) = (0, 0);
        foreach (var (renderer, materials) in parts)
        {
            if (renderer.IsRemoved) continue;
            foreach (var m in materials)
            {
                if (looks[m] is { Bend: not 0 } glass)
                {
                    if (!bent.TryGetValue(m, out var view))
                    {
                        bent[m] = view = shelf.AttachComponent<RefractMaterial>();
                        view.RefractionStrength.Value = glass.Bend;
                        view.Sidedness.Value = Sidedness.Double;
                        view.ZWrite.Value = ZWrite.Off; // or smoke behind it would be gone
                        view.RenderQueue.Value = Queue + 50; // what reflects is bent too
                        if (glass.Map is { } normals && pictures.TryGetValue(normals, out var from))
                        {
                            var texture = shelf.AttachComponent<StaticTexture2D>();
                            texture.IsNormalMap.Value = true;
                            texture.URL.Value = from;
                            view.NormalMap.Target = texture;
                        }
                        else lost++;
                    }
                    renderer.Materials.Add(view);
                    count++;
                    continue;
                }
                // The mesh has a part for it, so there has to be a material; black reflects nothing.
                if (!made.TryGetValue(m, out var material))
                {
                    var look = looks[m];
                    made[m] = material = shelf.AttachComponent<PBS_Specular>();
                    material.AlbedoColor.Value = new colorX(0, 0, 0, 0, ColorProfile.sRGB);
                    // Transparent, not Alpha: that keeps the reflection at full strength over a surface that is see-through all over.
                    material.BlendMode.Value = BlendMode.Transparent;
                    material.RenderQueue.Value = Queue;
                    (material.OffsetFactor.Value, material.OffsetUnits.Value) = (-1, -1);
                    material.SpecularColor.Value = new colorX(look.Color[0], look.Color[1], look.Color[2], look.Smoothness, ColorProfile.Linear);
                    if (look.Map is { } file)
                    {
                        if (!textures.TryGetValue(file, out var texture) && pictures.TryGetValue(file, out var url))
                        {
                            textures[file] = texture = shelf.AttachComponent<StaticTexture2D>();
                            texture.URL.Value = url;
                        }
                        if (texture is null) { lost++; material.SpecularColor.Value = new colorX(0, 0, 0, 0, ColorProfile.Linear); }
                        else material.SpecularMap.Target = texture;
                    }
                }
                if (probes == 0) (material.SpecularColor.Value, material.SpecularMap.Target) = (new colorX(0, 0, 0, 0, ColorProfile.Linear), null!);
                renderer.Materials.Add(material);
                count++;
            }
            if (turn.ElapsedMilliseconds >= 8) { await default(NextUpdate); if (map.IsRemoved) return; turn.Restart(); }
        }
        Plugin.Log.LogInfo(FormattableString.Invariant($"{name}: {made.Count} reflecting and {bent.Count} bending materials on {count} parts of {parts.Count} meshes, {textures.Count} masks, {probes} pictures of the surroundings, {clock.Elapsed.TotalSeconds:F1} s"));
        if (lost > 0) Plugin.Log.LogWarning($"{name}: CHECK: {lost} masks or normal maps are missing");
    }

    static float3 Abs(float3 v) => new(MathF.Abs(v.x), MathF.Abs(v.y), MathF.Abs(v.z));

    static BitmapCube Cube(CubeReader light, Func<float3, System.Numerics.Vector3> toMap)
    {
        var cube = new BitmapCube(light.Side, light.Side, TextureFormat.RGBAHalf, true, ColorProfile.Linear);
        for (var level = 0; level < light.Levels; level++)
        {
            var n = light.Side >> level;
            // Resonite knows which way each texel looks; it only says so for the first level.
            var one = level == 0 ? cube : new BitmapCube(n, n, TextureFormat.RGBAHalf, false, ColorProfile.Linear);
            var l = level;
            one.ForeachPixelDirection(d => { var c = light.Look(toMap(d), l); return new color(c.X, c.Y, c.Z, 1); });
            if (level == 0) continue;
            foreach (var face in Enum.GetValues<BitmapCube.Face>())
                for (var y = 0; y < n; y++)
                    for (var x = 0; x < n; x++) cube.SetPixel(x, y, face, one.GetPixel(x, y, face), level);
        }
        return cube;
    }
}
