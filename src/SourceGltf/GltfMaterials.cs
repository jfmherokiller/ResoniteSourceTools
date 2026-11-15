using System.Globalization;
using System.Numerics;
using SharpGLTF.Materials;
using SharpGLTF.Memory;
using SourceFormats.Materials;
using SourceFs;
using StbImageWriteSharp;

namespace SourceGltf;

/// <summary>VMT → glTF PBR material, with VTFs re-encoded as JPEG (opaque) or PNG (alpha). One instance caches per material name and VTF.</summary>
public sealed partial class GltfMaterials(MountedFileSystem fs, GltfExportOptions options)
{
    readonly MaterialLoader loader = new(fs);
    readonly Dictionary<string, MaterialBuilder?> materials = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, ImageBuilder?> images = new(StringComparer.OrdinalIgnoreCase);

    [System.Text.RegularExpressions.GeneratedRegex(@"^maps/[^/]+/(.+)_-?\d+_-?\d+_-?\d+$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex CubemapPatch();

    public List<string> Warnings { get; } = [];
    public int TextureCount => images.Values.Count(i => i is not null);

    /// <summary>Tool textures (nodraw, clip, trigger, skybox...) are never drawn by the engine.</summary>
    public static bool IsToolMaterial(string name) => name.Replace('\\', '/').TrimStart('/').StartsWith("tools/", StringComparison.OrdinalIgnoreCase);

    /// <summary>The glTF material for `materials/&lt;name&gt;.vmt`; null when it shouldn't be drawn.</summary>
    public MaterialBuilder? Get(string name)
    {
        if (materials.TryGetValue(name, out var cached)) return cached;
        // vbsp's per-cubemap patches (maps/<map>/<material>_<x>_<y>_<z>) only swap $envmap: share the original material.
        var patch = CubemapPatch().Match(name.Replace('\\', '/'));
        if (patch.Success && fs.Find(Vmt.MaterialPath(patch.Groups[1].Value)) is not null)
            return materials[name] = Get(patch.Groups[1].Value);
        return materials[name] = Build(name);
    }

    MaterialBuilder? Build(string name)
    {
        if (IsToolMaterial(name)) return null;
        var mat = new MaterialBuilder(name).WithMetallicRoughnessShader().WithMetallicRoughness(0f, 0.9f);
        VmtMaterial? vmt = null;
        try { vmt = loader.Load(name); }
        catch (Exception e) when (e is InvalidDataException or FormatException) { Warnings.Add($"{name}: {e.Message}"); }
        if (vmt is null)
        {
            Warnings.Add($"{name}: material not found");
            return mat.WithBaseColor(new Vector4(0.5f, 0.5f, 0.5f, 1));
        }
        if (vmt.GetBool("$no_draw") || vmt.GetBool("%compilenodraw")) return null;

        var translucent = vmt.GetBool("$translucent") || vmt.GetBool("$additive") || vmt.Shader.Equals("water", StringComparison.OrdinalIgnoreCase)
            || vmt.Shader.Equals("refract", StringComparison.OrdinalIgnoreCase);
        var alphaTest = vmt.GetBool("$alphatest");
        var color = ParseColor(vmt["$color2"] ?? vmt["$color"]) ?? Vector3.One;
        var alpha = vmt.TryGetFloat("$alpha", out var a) ? Math.Clamp(a, 0, 1) : 1f;

        var baseName = vmt["$basetexture"];
        var image = baseName is null ? null : Image(baseName, "$basetexture", keepAlpha: translucent || alphaTest, flipGreen: false);
        if (image is not null) mat.WithChannelImage(KnownChannel.BaseColor, image);
        else if (vmt.Shader.Equals("water", StringComparison.OrdinalIgnoreCase)) { color = new Vector3(0.15f, 0.25f, 0.3f); alpha = 0.7f; }
        else if (baseName is null && vmt.Shader.Equals("refract", StringComparison.OrdinalIgnoreCase)) alpha = 0.2f;
        mat.WithBaseColor(new Vector4(color, alpha));

        // Self-shadowed bump maps aren't tangent-space normals; skip them.
        if (options.NormalMaps && vmt["$bumpmap"] is { } bump && !vmt.GetBool("$ssbump") && Image(bump, "$bumpmap", keepAlpha: false, flipGreen: true) is { } normal)
            mat.WithChannelImage(KnownChannel.Normal, normal);

        if (alphaTest) mat.WithAlpha(AlphaMode.MASK, vmt.TryGetFloat("$alphatestreference", out var r) && r > 0 ? r : 0.5f);
        else if (translucent || alpha < 1) mat.WithAlpha(AlphaMode.BLEND);
        if (vmt.GetBool("$nocull")) mat.WithDoubleSide(true);
        return mat;
    }

    ImageBuilder? Image(string value, string parameter, bool keepAlpha, bool flipGreen)
    {
        var resolved = loader.Resolve(parameter, value);
        if (resolved.Path is null) { Warnings.Add($"texture {value}: {resolved.Resolution}"); return null; }
        var key = $"{resolved.Path}|{keepAlpha}|{flipGreen}";
        if (images.TryGetValue(key, out var cached)) return cached;
        ImageBuilder? result = null;
        try
        {
            using var vtf = loader.OpenTexture(resolved);
            if (vtf is not null && vtf.HasImageData)
            {
                var mip = 0;
                while (mip + 1 < vtf.MipCount && Math.Max(vtf.MipWidth(mip), vtf.MipHeight(mip)) > options.MaxTextureSize) mip++;
                int w = vtf.MipWidth(mip), h = vtf.MipHeight(mip);
                var rgba = vtf.DecodeRgba8(mip);
                var hasAlpha = false;
                for (var i = 0; i < rgba.Length; i += 4)
                {
                    if (flipGreen) rgba[i + 1] = (byte)(255 - rgba[i + 1]); // Source normal maps are DirectX-style (Y down)
                    if (!keepAlpha) rgba[i + 3] = 255; else if (rgba[i + 3] != 255) hasAlpha = true;
                }
                using var ms = new MemoryStream();
                var writer = new ImageWriter();
                if (hasAlpha) writer.WritePng(rgba, w, h, ColorComponents.RedGreenBlueAlpha, ms);
                else writer.WriteJpg(rgba, w, h, ColorComponents.RedGreenBlueAlpha, ms, options.JpegQuality);
                result = ImageBuilder.From(new MemoryImage(ms.ToArray()), Path.GetFileNameWithoutExtension(resolved.Path));
            }
        }
        catch (Exception e) when (e is InvalidDataException or IOException or OverflowException or ArgumentException)
        { Warnings.Add($"texture {resolved.Path}: {e.Message}"); }
        return images[key] = result;
    }

    // "[r g b]" floats 0-1 or "{r g b}" bytes 0-255.
    static Vector3? ParseColor(string? value)
    {
        if (value is null) return null;
        var t = value.Trim();
        var bytes = t.StartsWith('{');
        var parts = t.Trim('[', ']', '{', '}', ' ').Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var f = new float[3];
        if (parts.Length == 1 && float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var single)) f[0] = f[1] = f[2] = single;
        else if (parts.Length < 3) return null;
        else for (var i = 0; i < 3; i++)
            if (!float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out f[i])) return null;
        var v = new Vector3(f[0], f[1], f[2]);
        if (bytes) v /= 255f;
        return Vector3.Clamp(v, Vector3.Zero, Vector3.One);
    }
}
