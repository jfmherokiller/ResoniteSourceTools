using System.Globalization;
using System.Numerics;
using SharpGLTF.Geometry;
using SharpGLTF.Geometry.VertexTypes;
using SharpGLTF.Materials;
using SharpGLTF.Memory;
using SharpGLTF.Scenes;
using SourceEntities;
using SourceFormats;

namespace SourceGltf;

/// <summary>
/// Glows that are switched together and drawn as one mesh of points that always face the viewer. glTF has no such thing, so the file only holds a speck with the
/// right material under <see cref="Node"/>; the importer makes the points.
/// </summary>
/// <param name="Lead">Entity whose state is that of all of them.</param>
/// <param name="Points">x, y, z in Source units on the map, where it put them.</param>
/// <param name="Sizes">Width and height, Source units.</param>
/// <param name="Colors">sRGB, 0-1, brightness included.</param>
public sealed record Glow(string Node, int Lead, bool On, bool Additive, float[] Points, float[] Sizes, float[] Colors);

public sealed partial class GltfExporter
{
    public const string GlowNode = "source glow ";
    const string SpotlightSprite = "sprites/light_glow03"; // point_spotlight's halo
    readonly List<Glow> glows = [];
    /// <summary>Light sprites and spotlight beams of the maps added so far.</summary>
    public IReadOnlyList<Glow> Glows => glows;

    sealed class GlowGroup { public required Entity Lead; public required MaterialBuilder Material; public required bool On, Additive; public readonly List<float> Points = [], Sizes = [], Colors = []; }

    void AddGlows(EntityLump lump, BspTree? tree, SkyRoom? sky, NodeBuilder root, StaticPropLump? statics)
    {
        List<Hider>? hiders = null;
        // Whatever changes together: same name, same carrier, same look.
        var groups = new Dictionary<(string Name, string Parent, MaterialBuilder Material), GlowGroup>();
        var skipped = 0;
        void Add(Entity e, string sprite, bool additive, bool on, Vector3 at, Vector2 size, Vector3 color, bool alone = false)
        {
            if (materials.Glow(sprite, additive) is not { } mat) return;
            var key = (alone ? $"\n{e.Index}" : (e.TargetName ?? "").ToLowerInvariant(), (e.Get("parentname") ?? "").Split(',')[0].ToLowerInvariant(), mat);
            if (!groups.TryGetValue(key, out var g)) groups[key] = g = new() { Lead = e, Material = mat, On = on, Additive = additive };
            g.Points.AddRange([at.X, at.Y, at.Z]);
            g.Sizes.AddRange([size.X, size.Y]);
            g.Colors.AddRange([color.X, color.Y, color.Z]);
        }
        foreach (var e in lump.Entities)
        {
            float Number(string key, float otherwise) => float.TryParse(e.Get(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && float.IsFinite(v) ? v : otherwise;
            var kind = e.ClassName.ToLowerInvariant();
            if (kind is not ("env_sprite" or "env_glow" or "env_sprite_clientside" or "point_spotlight" or "env_lightglow") || !e.TryGetVector("origin", out var origin)) continue;
            if (sky?.Contains(origin) == true) { skipped++; continue; }
            var tint = e.TryGetVector("rendercolor", out var c) ? Vector3.Clamp(c / 255, Vector3.Zero, Vector3.One) : Vector3.One;
            var flags = (int)Number("spawnflags", 0);
            if (kind == "point_spotlight") { Beam(e, origin, tint, (flags & 1) != 0); continue; }

            if (kind == "env_lightglow")
            {
                // c_lightglow.cpp draws it over everything, always as big as this is at 100 units; the logic keeps it so, and fades it (MapLogicWeather.cs).
                const string Flare = "sprites/light_glow02_add_noz";
                Vector2 wide = new(2 * Number("HorizontalGlowSize", 30), 2 * Number("VerticalGlowSize", 30));
                if (wide.X <= 0 || wide.Y <= 0) continue;
                if (MathF.Max(wide.X, wide.Y) is > 96 and var big) wide *= 96 / big;
                Add(e, Flare, true, false, origin, wide, Dimmed(tint, MathF.Max(LeastGlow, Seen(origin, Math.Clamp(Number("GlowProxySize", 2), 0.5f, 64), hiders ??= Hiders(lump, statics), tree))), alone: true);
                continue;
            }

            if (e.Get("model") is not { Length: > 0 } model) continue;
            var sprite = SpriteMaterial(model);
            var mode = (int)Number("rendermode", 0);
            if (mode == 10 || materials.TextureSize(sprite) is not { } texels) continue;
            var scale = Number("scale", 1) is var s and > 0 ? MathF.Min(s, 64) : 1; // MAX_SPRITE_SCALE
            // The engine draws glows over everything once it knows their middle is in sight. Here they are sheets that walls cut off in hard lines, and big ones overlap into
            // a haze that fills the room (the owner's screenshots of bm_c0a0a, 2026-12-30). So they stay halos round their lamps, whatever the map asks for.
            const float LargestOnScreen = 48, Largest = 96; // units
            var size = texels * scale;
            // kRenderGlow keeps its size on the screen, "scale" being for 200 units away. Points can't do that, so they get the size it has at 50.
            if (mode == 3) size /= 4;
            if (mode is 3 or 5 or 9 && MathF.Max(size.X, size.Y) is var side && (mode == 3 ? LargestOnScreen : Largest) is var most && side > most) size *= most / side;
            var additive = mode is 3 or 5 or 7 or 9 || materials.Parameter(sprite, "$additive") is { } a && a.Trim() is not ("0" or "");
            // Without a size nothing says how much of it should be seen: the lamps along Black Mesa's tram ride.
            var seen = mode is 3 or 9 && Number("GlowProxySize", 2) > 0 ? MathF.Max(LeastGlow, Seen(origin, Math.Clamp(Number("GlowProxySize", 2), 0.5f, 64), hiders ??= Hiders(lump, statics), tree)) : 1;
            Add(e, sprite, additive, (flags & 1) != 0 || e.TargetName is null, origin, size, Dimmed(tint, Math.Clamp(Number("renderamt", 255) / 255, 0, 1) * (mode == 3 ? 0.5f : 1) * seen));
        }

        // CPointSpotlight: a beam as wide as 'spotlightwidth' that fades out over its length, and a halo at the lamp. As a row of soft glows it looks the same from every side.
        void Beam(Entity e, Vector3 origin, Vector3 tint, bool on)
        {
            float Number(string key, float otherwise) => float.TryParse(e.Get(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && v > 0 ? v : otherwise;
            float width = MathF.Min(Number("spotlightwidth", 10), 102.3f), length = Number("spotlightlength", 500);
            e.TryGetVector("angles", out var angles);
            var along = Rotate(angles, Vector3.UnitX);
            var reach = tree is null ? 1 : tree.Trace(origin + along * 4, origin + along * length);
            var count = Math.Clamp((int)MathF.Ceiling(length / (width / 3)), 4, 24);
            var brightness = Math.Clamp(Number("renderamt", 255) / 255, 0, 1);
            for (var i = 0; i < count; i++)
            {
                var share = (i + 0.5f) / count;
                if (share > reach) break;
                Add(e, SpotlightSprite, true, on, origin + along * length * share, new(width * 1.5f), Dimmed(tint, brightness * 0.12f * (1 - share)));
            }
            Add(e, SpotlightSprite, true, on, origin, new(60), Dimmed(tint, brightness * 0.35f));
        }

        if (skipped > 0) warnings.Add($"{skipped} glow(s) in the 3D sky, skipped");
        if (groups.Count == 0) return;
        if (!options.EntityNodes) AddAxes(root);
        var named = lump.Entities.Where(e => e.TargetName is not null).GroupBy(e => e.TargetName!, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var all = root.CreateNode("glows");
        foreach (var ((_, parent, _), g) in groups)
        {
            AddGlowNode(g.Lead.Index, g.Material, g.On, g.Additive, [.. g.Points], [.. g.Sizes], [.. g.Colors], options.EntityNodes && named.TryGetValue(parent, out var carrier) ? EntityNode(carrier) : all);
        }
    }

    /// <summary>"sprites/glow01.spr" and "materials/sprites/glow.vmt" → the material's name.</summary>
    internal static string SpriteMaterial(string model)
    {
        var name = model.Replace('\\', '/').TrimStart('/').ToLowerInvariant();
        if (name.StartsWith("materials/", StringComparison.Ordinal)) name = name["materials/".Length..];
        return Path.ChangeExtension(name, null);
    }

    /// <summary>The engine adds colour x brightness in linear light.</summary>
    static Vector3 Dimmed(Vector3 srgb, float by)
    {
        if (by >= 1) return srgb;
        static float Linear(float v) => v <= 0.04045f ? v / 12.92f : MathF.Pow((v + 0.055f) / 1.055f, 2.4f);
        static float Srgb(float v) => v <= 0.0031308f ? v * 12.92f : 1.055f * MathF.Pow(v, 1 / 2.4f) - 0.055f;
        return new(Srgb(Linear(srgb.X) * by), Srgb(Linear(srgb.Y) * by), Srgb(Linear(srgb.Z) * by));
    }

    void AddAxes(NodeBuilder root)
    {
        foreach (var (axis, at) in new[] { ("o", Vector3.Zero), ("x", Vector3.UnitX), ("y", Vector3.UnitY), ("z", Vector3.UnitZ) })
            scene.AddNode(Placed(root, AxisNode + axis, Matrix4x4.CreateTranslation(Dir(at))));
    }
}

public sealed partial class GltfMaterials
{
    readonly Dictionary<string, MaterialBuilder?> glows = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// A sprite's texture on an unlit material. Adding ones have their opacity multiplied in: whether an additive material looks at it differs between renderers.
    /// </summary>
    internal MaterialBuilder? Glow(string name, bool adds)
    {
        var key = $"{name} {adds}";
        if (glows.TryGetValue(key, out var known)) return known;
        MaterialBuilder? made = null;
        if (LoadVmt(name)?["$basetexture"] is { } texture && loader.Resolve("$basetexture", texture) is { Path: not null } resolved && Decode(resolved) is var (rgba, w, h))
        {
            made = new MaterialBuilder($"{name} (glow{(adds ? "" : ", see-through")})").WithUnlitShader().WithBaseColor(Vector4.One).WithDoubleSide(true);
            made.WithChannelImage(KnownChannel.BaseColor, Pictures.Add(rgba, w, h, Path.GetFileNameWithoutExtension(resolved.Path), pixels =>
            {
                var see = false;
                for (var i = 0; i < pixels.Length; i += 4)
                    if (adds)
                    {
                        var a = pixels[i + 3] / 255f;
                        if (a < 1) for (var c = 0; c < 3; c++) pixels[i + c] = (byte)MathF.Round(pixels[i + c] * MathF.Pow(a, 1 / 2.2f)); // light is added in linear space
                        pixels[i + 3] = 255;
                    }
                    else see |= pixels[i + 3] != 255;
                return see;
            }));
            Clamp(made);
        }
        else Warnings.Add($"{name}: no texture for this glow");
        return glows[key] = made;
    }
}
