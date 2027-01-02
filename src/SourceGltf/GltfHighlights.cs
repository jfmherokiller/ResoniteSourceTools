using System.Globalization;
using SharpGLTF.Materials;
using SourceFormats.Materials;

namespace SourceGltf;

/// <summary>A surface that lights up while someone who can use the thing is near (INFRA's UseHighlight proxy). The host draws it.</summary>
/// <param name="Material">Name of the material in the .glb.</param>
/// <param name="Mask">File: where it lights up, such as only the handle of a door. Null: everywhere.</param>
/// <param name="Strength">How much of the surface's own brightness is added at most.</param>
public sealed record MaterialHighlight(string Material, string? Mask, float Strength);

public sealed partial class GltfMaterials
{
    readonly List<(MaterialHighlight Highlight, ImageBuilder? Mask)> highlights = [];

    /// <summary><paramref name="material"/> is its final name.</summary>
    void Highlight(string material, VmtMaterial vmt)
    {
        if (vmt.Block("Proxies")?.Children.FirstOrDefault(p => p.Key.Equals("UseHighlight", StringComparison.OrdinalIgnoreCase)) is not { } proxy) return;
        var strength = float.TryParse(proxy.Find("strength")?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var s) && float.IsFinite(s) ? s : 1;
        if (strength <= 0) return;
        ImageBuilder? map = null;
        // "white" and "vgui/white" are everywhere. Without a mask it's the alpha of the base texture (the shader: lerp(base.a, mask, has a mask)).
        var own = vmt["$usehighlightmask"] is not { Length: > 0 };
        if ((own ? vmt["$basetexture"] : vmt["$usehighlightmask"]) is { Length: > 0 } mask && !mask.Replace('\\', '/').Split('/')[^1].Equals("white", StringComparison.OrdinalIgnoreCase)
            && loader.Resolve(own ? "$basetexture" : "$usehighlightmask", mask) is { Path: not null } r)
        {
            var (f, limit) = (frame, sizeLimit);
            (frame, sizeLimit) = (0, 256);
            try
            {
                if (Decode(r) is var (px, w, h) && !(own && Opaque(px)))
                    map = Pictures.Add(new byte[w * h * 4], w, h, $"{Path.GetFileName(mask)} highlight", to =>
                    {
                        for (var i = 0; i + 3 < to.Length; i += 4)
                        {
                            if (own) to.AsSpan(i, 3).Fill(px[i + 3]); else px.AsSpan(i, 3).CopyTo(to.AsSpan(i));
                            to[i + 3] = 255;
                        }
                        return true;
                    });
            }
            finally { (frame, sizeLimit) = (f, limit); }
        }
        highlights.Add((new(material, null, strength), map));
    }

    static bool Opaque(byte[] px)
    {
        for (var i = 3; i < px.Length; i += 4) if (px[i] < 250) return false;
        return true;
    }

    internal IReadOnlyList<MaterialHighlight> Highlights(Func<byte[], string, string> store)
    {
        Pictures.Finish();
        return [.. highlights.Select(h => h.Mask is null ? h.Highlight : h.Highlight with { Mask = store(h.Mask.Content.Content.ToArray(), ".png") })];
    }
}
