using System.Numerics;
using SharpGLTF.Geometry.VertexTypes;
using SourceEntities;

namespace SourceGltf;

/// <summary>A screen the game's code draws with its panels (vgui_screen): one list of pictures, back to front, for each look.</summary>
/// <param name="Wide">Of the picture, in its own pixels.</param>
public sealed record ScreenPanels(float Wide, float High, IReadOnlyList<IReadOnlyList<ScreenPanels.Part>> Looks)
{
    /// <param name="Material">Without "materials/"; x and y from the upper left corner.</param>
    /// <param name="Color">Red, green, blue, alpha; 0 to 1, sRGB.</param>
    public sealed record Part(string Material, float X, float Y, float W, float H, Vector4 Color);
}

public sealed partial class GltfExporter
{
    /// <summary>CVGuiScreen::KeyValue turns "angles" so that, in the entity's own axes, its front is +x, right +y and up +z, and its place is the lower left corner.</summary>
    void AddPanels(EntityLump lump)
    {
        if (!options.EntityNodes || options.Panels is not { } panels) return;
        foreach (var e in lump.Entities)
        {
            if (panels(e) is not { Wide: > 0, High: > 0 } screen) continue;
            float Size(string key) => float.TryParse(e.Get(key), System.Globalization.CultureInfo.InvariantCulture, out var v) && v > 0 ? v : 10;
            float x = Size("width") / screen.Wide, y = Size("height") / screen.High;
            for (var look = 0; look < screen.Looks.Count; look++)
            {
                var mesh = new MeshParts<VertexColor1Texture1>($"screen {e.Index} {look}", materials, options.SplitTransparent);
                var (layer, any) = (0, false);
                foreach (var p in screen.Looks[look])
                {
                    // Nothing sticks out over the screen's edge.
                    float l = Math.Clamp(p.X, 0, screen.Wide), r = Math.Clamp(p.X + p.W, 0, screen.Wide), t = Math.Clamp(p.Y, 0, screen.High), b = Math.Clamp(p.Y + p.H, 0, screen.High);
                    if (r - l < 0.01f || b - t < 0.01f || materials.GetBaked(p.Material) is not { } mat) continue;
                    var lift = 0.05f * ++layer;
                    var color = new Vector4(GltfMaterials.Linear(new(p.Color.X, p.Color.Y, p.Color.Z)), p.Color.W);
                    SharpGLTF.Geometry.VertexBuilder<VertexPositionNormal, VertexColor1Texture1, VertexEmpty> At(float px, float py) =>
                        V<VertexColor1Texture1>(Pos(new(lift, px * x, (screen.High - py) * y)), Dir(Vector3.UnitX), new((px - p.X) / p.W, (py - p.Y) / p.H), color);
                    var prim = mesh.UsePrimitive(mat);
                    prim.AddTriangle(At(l, b), At(r, b), At(r, t));
                    prim.AddTriangle(At(l, b), At(r, t), At(l, t));
                    triangles += 2;
                    any = true;
                }
                if (any) AddLook(e, look.ToString(System.Globalization.CultureInfo.InvariantCulture), mesh, null);
            }
        }
    }
}
