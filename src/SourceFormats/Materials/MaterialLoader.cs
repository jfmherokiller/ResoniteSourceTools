using SourceFormats.Textures;
using SourceFs;

namespace SourceFormats.Materials;

public enum TextureResolution
{
    /// <summary>Found in the mounted filesystem.</summary>
    File,
    /// <summary>Not found (missing content, or a game not mounted).</summary>
    Missing,
    /// <summary>`env_cubemap`: the nearest map cubemap, written into a patch VMT by vbsp (materials/maps/&lt;map&gt;/...).</summary>
    EnvCubemap,
    /// <summary>`_rt_*` render target, produced at runtime.</summary>
    RenderTarget,
}

/// <summary>A texture parameter of a material and where it resolved. <see cref="Path"/> is set for <see cref="TextureResolution.File"/>.</summary>
public sealed record ResolvedTexture(string Parameter, string Value, TextureResolution Resolution, string? Path, string? Origin);

/// <summary>Loads VMTs and their VTFs through a <see cref="MountedFileSystem"/> (first mount wins, like IMaterialSystem::FindMaterial).</summary>
public sealed class MaterialLoader(MountedFileSystem fs, MaterialOptions? options = null)
{
    public MaterialOptions Options { get; } = options ?? MaterialOptions.Default;

    /// <summary>Texture parameters of the stock SDK 2013/Portal 2 shaders; any other parameter counts if its value resolves to a VTF.</summary>
    public static readonly IReadOnlySet<string> KnownTextureParameters = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "$basetexture", "$basetexture2", "$basetexture3", "$basetexture4", "$bumpmap", "$bumpmap2", "$bumpmask", "$normalmap", "$normalmap2",
        "$detail", "$detail2", "$envmap", "$envmapmask", "$envmapmask2", "$phongexponenttexture", "$phongwarptexture", "$lightwarptexture",
        "$selfillummask", "$selfillumtexture", "$blendmodulatetexture", "$texture2", "$iris", "$corneatexture", "$ambientoccltexture",
        "$dudvmap", "$refracttexture", "$refracttinttexture", "$flowmap", "$flow_noise_texture", "$tintmasktexture", "$emissiveblendtexture",
        "$emissiveblendbasetexture", "$emissiveblendflowtexture", "$fleshinteriortexture", "$fleshbordertexture1d", "$fleshnormaltexture",
        "$fleshsubsurfacetexture", "$fleshcubetexture", "$hdrbasetexture", "$hdrcompressedtexture", "$hdrcompressedtexture0",
        "$hdrcompressedtexture1", "$hdrcompressedtexture2", "$reflecttexture", "$masks1", "$masks2", "$mraotexture", "$emissiontexture",
        "%tooltexture",
    };

    readonly Dictionary<string, string> made = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A material that no file has: another one with some parameters replaced. Returns its name.</summary>
    public string Vary(string name, IReadOnlyDictionary<string, string> parameters)
    {
        var varied = $"{name}#{string.Join('+', parameters.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key.TrimStart('$')}={p.Value.Split('/')[^1]}"))}".ToLowerInvariant();
        made[Vmt.MaterialPath(varied)] = $"patch {{ include \"{Vmt.MaterialPath(name)}\" insert {{ {string.Join(' ', parameters.Select(p => $"\"{p.Key}\" \"{p.Value}\""))} }} }}";
        return varied;
    }

    public string? ReadText(string path)
    {
        if (made.TryGetValue(path, out var text)) return text;
        using var s = fs.Open(path);
        if (s is null) return null;
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    /// <summary>Loads `materials/&lt;name&gt;.vmt`; null if no mount has it.</summary>
    public VmtMaterial? Load(string name)
    {
        var text = ReadText(Vmt.MaterialPath(name));
        return text is null ? null : Vmt.Parse(text, ReadText, Options);
    }

    public IReadOnlyList<ResolvedTexture> ResolveTextures(VmtMaterial material)
    {
        var list = new List<ResolvedTexture>();
        foreach (var (key, value) in material.Parameters.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var known = KnownTextureParameters.Contains(key);
            if (!known && !LooksLikePath(value)) continue;
            var r = Resolve(key, value);
            if (known || r.Resolution == TextureResolution.File) list.Add(r);
        }
        return list;
    }

    public ResolvedTexture Resolve(string parameter, string value)
    {
        var v = value.Trim();
        if (v.Equals("env_cubemap", StringComparison.OrdinalIgnoreCase)) return new(parameter, value, TextureResolution.EnvCubemap, null, null);
        if (v.StartsWith("_rt_", StringComparison.OrdinalIgnoreCase)) return new(parameter, value, TextureResolution.RenderTarget, null, null);
        // HDR clients load `<name>.hdr.vtf` cubemaps first (vbsp writes both for env_cubemap).
        string[] candidates = Options.Hdr && parameter.Equals("$envmap", StringComparison.OrdinalIgnoreCase)
            ? [Vmt.TexturePath(v, hdr: true), Vmt.TexturePath(v)]
            : [Vmt.TexturePath(v)];
        foreach (var c in candidates)
            if (fs.Find(c) is { } m) return new(parameter, value, TextureResolution.File, c, m.Provider.Name);
        return new(parameter, value, TextureResolution.Missing, null, null);
    }

    /// <summary>Opens a resolved VTF; null when it isn't a file or no longer resolves.</summary>
    public VtfTexture? OpenTexture(ResolvedTexture texture)
    {
        if (texture.Path is null || fs.Open(texture.Path) is not { } s) return null;
        using (s) return VtfTexture.Load(s, texture.Path);
    }

    /// <summary>The bytes of a resolved VTF; null when it isn't a file or no longer resolves.</summary>
    public byte[]? ReadTexture(ResolvedTexture texture)
    {
        if (texture.Path is null || fs.Open(texture.Path) is not { } s) return null;
        using (s)
        {
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            return ms.ToArray();
        }
    }

    // Numbers, vectors ("[1 1 1]", "{255 255 255}") and booleans aren't texture names.
    static bool LooksLikePath(string v)
    {
        var t = v.Trim();
        if (t.Length == 0 || t[0] is '[' or '{' || t.Contains(' ')) return false;
        return !float.TryParse(t, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _);
    }
}
