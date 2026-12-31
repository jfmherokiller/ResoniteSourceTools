using System.Globalization;
using System.Numerics;
using SharpGLTF.Geometry;
using SharpGLTF.Geometry.VertexTypes;
using SharpGLTF.Materials;
using SharpGLTF.Scenes;
using SourceEntities;

namespace SourceGltf;

public sealed partial class GltfExporter
{
    /// <summary>
    /// env_sun (sun.cpp, c_sun.cpp, glow_overlay.cpp): a bright sheet in one direction, "size" wide at 50 units, and a fainter glow six times as wide round it. The engine draws them on
    /// the screen when nothing hides that direction. Here they hang inside the sky box, so buildings cover them by themselves, and like the painted sky they stay where they are.
    /// </summary>
    void AddSuns(EntityLump lump, Vector3 centre, float half, NodeBuilder root)
    {
        const string Usual = "sprites/light_glow02_add_noz";
        const float GlowSize = 6;
        // The engine's glow goes from 3/4 in the middle of the view to nothing at 26 degrees beside it. A sheet can't do that; this is about the mean.
        const float GlowStrength = 0.45f;
        foreach (var e in lump.Entities)
        {
            if (!e.ClassName.Equals("env_sun", StringComparison.OrdinalIgnoreCase)) continue;
            float Number(string key, float otherwise) => float.TryParse(e.Get(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && float.IsFinite(v) ? v : otherwise;
            Vector3 Colour(string key) => e.TryGetVector(key, out var c) ? Vector3.Clamp(c / 255, Vector3.Zero, Vector3.One) : Vector3.Zero;
            var to = Toward(e, lump);
            var size = Math.Clamp(Number("size", 16), 0, 100);
            var wide = Number("overlaysize", -1) is >= 0 and var own ? Math.Min(own, 100) : size;
            // Only the hue counts, or the core would let the sky through.
            var main = Colour("rendercolor") is var c && MathF.Max(c.X, MathF.Max(c.Y, c.Z)) is > 0 and var most ? c / most : Vector3.One;
            var around = Colour("overlaycolor") is var o && o != Vector3.Zero ? o : main;
            var sheets = new[] { (Sprite: e.Get("overlaymaterial"), Half: wide * GlowSize / 100, Color: Dimmed(around, GlowStrength)), (Sprite: e.Get("material"), Half: size / 100, Color: main) };
            // Far enough for what stands in the 3D sky to be in front, near enough for the whole sheet to be inside the box.
            var reach = sheets.Max(s => s.Half);
            var far = half * 0.98f / MathF.Sqrt(1 + reach * reach);
            if (!options.EntityNodes && glows.Count == 0) AddAxes(root);
            foreach (var (sprite, wideness, color) in sheets)
            {
                if (wideness <= 0) continue;
                var name = sprite is { Length: > 0 } ? SpriteMaterial(sprite) : Usual;
                if ((materials.Glow(name, true) ?? materials.Glow(Usual, true)) is not { } mat) continue;
                var at = centre + to * far;
                AddGlowNode(e.Index, mat, e.Get("StartDisabled") != "1", true, [at.X, at.Y, at.Z], [2 * wideness * far, 2 * wideness * far], [color.X, color.Y, color.Z], root);
            }
        }
    }

    /// <summary>CSun::Activate and SetupLightNormalFromProps: where the sun stands.</summary>
    static Vector3 Toward(Entity e, EntityLump lump)
    {
        float Number(string key) => float.TryParse(e.Get(key), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && float.IsFinite(v) ? v : 0;
        if (Number("use_angles") == 0)
            return e.Get("target") is { Length: > 0 } name && lump.Entities.FirstOrDefault(t => name.Equals(t.TargetName, StringComparison.OrdinalIgnoreCase)) is { } target && target.TryGetVector("origin", out var there)
                && e.TryGetVector("origin", out var here) && here != there ? Vector3.Normalize(here - there) : Vector3.UnitZ;
        float yaw = Number("angle"), pitch = Number("pitch");
        if (yaw == -1) return -Vector3.UnitZ; // the light goes up
        if (yaw == -2) return Vector3.UnitZ;
        e.TryGetVector("angles", out var angles);
        if (yaw == 0) yaw = angles.Y;
        if (pitch == 0) pitch = angles.X;
        var (sy, cy) = MathF.SinCos(yaw * MathF.PI / 180);
        var (sp, cp) = MathF.SinCos(pitch * MathF.PI / 180);
        return -new Vector3(cy * cp, sy * cp, sp);
    }

    void AddGlowNode(int lead, MaterialBuilder material, bool on, bool additive, float[] points, float[] sizes, float[] colors, NodeBuilder parent)
    {
        var name = $"{GlowNode}{glows.Count}";
        var speck = new MeshBuilder<VertexPosition, VertexTexture1, VertexEmpty>(name);
        VertexBuilder<VertexPosition, VertexTexture1, VertexEmpty> Corner(float x, float y) => new(new VertexPosition(x, y, 0), new VertexTexture1(new Vector2(x * 1000, y * 1000)));
        speck.UsePrimitive(material).AddTriangle(Corner(0, 0), Corner(0.001f, 0), Corner(0, 0.001f));
        scene.AddRigidMesh(speck, parent.CreateNode(name));
        glows.Add(new(name, lead, on, additive, points, sizes, colors));
    }
}
